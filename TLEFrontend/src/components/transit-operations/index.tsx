// V397: Transit Operations Dashboard — Complete Redesign
// Clean, data-dense layout. No glassmorphism, professional traffic control center aesthetic.
import React, { useContext, useEffect, useLayoutEffect, useState, useMemo, useCallback, useRef } from 'react';
import styled from 'styled-components';
import engine from 'cohtml/cohtml';
import { bindValue, useValue, trigger } from 'cs2/api'; // V426.113: trigger hinzugefuegt
import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import Scrollable from '@/components/common/scrollable';
import Info from '@/components/common/icons/info';
import IntersectionOverview from '@/components/intersection-overview';
import {
  OPS_AMBER, OPS_AMBER_LIGHT,
  OPS_TEAL, OPS_TEAL_LIGHT
} from './colors';
// V443.18: Zentrale TTE-Farbpalette (warm, frisch, dezent)
import {
  CAR_BLUE, TRUCK_ORANGE, TAXI_SAFFRON, SERVICE_LAVENDER,
  PAX_SAGE, CARGO_TERRA, BIKE_GREEN, PARKED_GRAY,
  IMPORT_BLUE, EXPORT_PLUM, INTERN_ORANGE,
  SVC_AMBULANCE, SVC_POLICE, SVC_FIRE, SVC_GARBAGE,
  SVC_MAINTENANCE, SVC_POST, SVC_HEARSE,
  TREND_UP, TREND_DOWN, GRID_LINE,
} from '@/palette';

// V443.31: Reiter-Ids der Verkehrsleitzentrale — auch vom Hotkey-Kommandokanal genutzt
// (main-panel/index.tsx panelCommand-Effekt; Backend-Spiegel UISystem.KeyBindings.cs kTrafficCenterTab*).
export const TRANSIT_TABS = ['overview', 'transit', 'individual', 'intersections'] as const;
export type TransitTab = typeof TRANSIT_TABS[number];
export const isTransitTab = (value: unknown): value is TransitTab =>
  typeof value === 'string' && (TRANSIT_TABS as readonly string[]).includes(value);

// V400.29: EXAKT wie Traffic Light Tool Sparkline
const CHART_GREEN = 'rgba(100, 210, 160, 0.9)';  // Mint-Gruen wie Traffic Light Tool
// V426.41: CHART_GREEN_GLOW entfernt (Glow-Linie eliminiert, IV-Convention)

// V416.1: Individualverkehr Farben
// V443.18: IV_COLORS auf zentrale TTE-Palette umgestellt (warm, frisch, dezent)
const IV_COLORS = {
  pkw: CAR_BLUE,              // Stahlblau (Auto-Metallic)
  lkw: TRUCK_ORANGE,          // Logistik-Orange
  taxi: TAXI_SAFFRON,         // Safrangelb
  service: SERVICE_LAVENDER,  // Warmes Lavendel (statt kaltes Lila)
  passengers: PAX_SAGE,       // Warmes Salbei-Grün (statt #4ade80)
  cargo: CARGO_TERRA,         // Terrakotta (statt Pink!)
  // LKW Split
  import: IMPORT_BLUE,        // Warmes Ozeanblau
  export: EXPORT_PLUM,        // Warmes Pflaume
  intern: INTERN_ORANGE,      // = Logistik-Orange
  // Status
  active: CAR_BLUE,
  parked: PARKED_GRAY,
  bicycle: BIKE_GREEN,        // Frisches Grasgrün
  positive: TREND_UP,
  negative: TREND_DOWN,
  // Chart
  gridLine: GRID_LINE,
};

// ========================================
// V400.22: CSS Keyframes for subtle animations
// ========================================
// Note: COHTML supports @keyframes but we keep it simple for performance
const pulseKeyframes = `
  @keyframes subtlePulse {
    0%, 100% { opacity: 0.7; }
    50% { opacity: 1; }
  }
  @keyframes chartFlash {
    0% { opacity: 1; }
    50% { opacity: 0.7; }
    100% { opacity: 1; }
  }
`;
// Inject keyframes into document (only once)
if (typeof document !== 'undefined') {
  const styleId = 'tte-pulse-keyframes';
  if (!document.getElementById(styleId)) {
    const style = document.createElement('style');
    style.id = styleId;
    style.textContent = pulseKeyframes;
    document.head.appendChild(style);
  }
}

// ========================================
// Helpers
// ========================================

const formatNumber = (num: number): string => {
  if (num >= 1000) return num.toString().replace(/\B(?=(\d{3})+(?!\d))/g, '.');
  return num.toString();
};

// V445.0: Fahrzeug-Bedarf (vehicleStats.*Need aus ServiceDemandSystem): -1 = noch keine Daten (nach Load bis zum
// ersten Zyklus bzw. ohne persistierten Ring eine Spielstunde), undefined = altes/fehlendes Binding -> Gedankenstrich.
// V445.1 ZWEI-ZUSTANDS-KONZEPT: Die Bedarfsleiste zeigt nicht "42 nötig", sondern die DIFFERENZ zur Flotte der Kachel:
//   delta = bedarf - flotte.  delta > 0 = BEDARF ("+12" fehlen; Amber, Rot ab +50 % der Flotte oder ganz ohne Flotte),
//   delta <= 0 = GEDECKT ("−5" Reserve, "0" exakt gedeckt; Grün). Icon und Farbe wechseln mit dem Zustand.
//   measured = needMeasured-Bit des Backends: 0 = Fallback-Modell (keine Flotte, kein Einsatz im Fenster) -> "≈"-Präfix.
//   Die Bedarfszahl ist das HINTERGRUNDRAUSCHEN der Stadt (Median-Peak / EMA-Stau, V445.1) — akute Spitzen verreißen
//   sie nicht; Reserve-Entscheidungen (wie viel Versicherung gegen Großbrände) bleiben beim Spieler.
type NeedState = 'none' | 'short' | 'critical' | 'covered';
interface NeedView { state: NeedState; text: string; color: string; }
const NEED_COLORS = {
  short: '#F59E0B',                     // TTE-Amber: fehlende Fahrzeuge
  critical: '#EF4444',                  // TTE-Rot: mehr als +50 % der Flotte fehlen oder keine Flotte
  covered: '#22C55E',                   // TTE-Grün: gedeckt / Reserve
  none: 'rgba(255, 255, 255, 0.35)',    // keine Daten
};
const needView = (need: unknown, fleet: unknown, measured: boolean): NeedView => {
  if (typeof need !== 'number' || need < 0) return { state: 'none', text: '—', color: NEED_COLORS.none };
  const f = (typeof fleet === 'number' && fleet > 0) ? fleet : 0;
  const delta = need - f;
  const approx = measured ? '' : '≈';
  if (delta > 0) {
    const critical = f === 0 || delta * 2 > f;
    return {
      state: critical ? 'critical' : 'short',
      text: `${approx}+${formatNumber(delta)}`,
      color: critical ? NEED_COLORS.critical : NEED_COLORS.short,
    };
  }
  return {
    state: 'covered',
    text: delta === 0 ? `${approx}0` : `${approx}−${formatNumber(-delta)}`,
    color: NEED_COLORS.covered,
  };
};

// V397: Trend from backend percentage value
type TrendDir = 'up' | 'down' | 'stable';
const getTrendDir = (trendPercent: number): TrendDir => {
  if (trendPercent > 0.5) return 'up';
  if (trendPercent < -0.5) return 'down';
  return 'stable';
};

const getTrendArrow = (d: TrendDir): string => {
  if (d === 'up') return '\u25B2';
  if (d === 'down') return '\u25BC';
  return '\u25CF';
};

const getTrendColor = (d: TrendDir): string => {
  if (d === 'up') return '#22C55E';
  if (d === 'down') return '#EF4444';
  return '#6B7280';
};

type StatusLevel = 'critical' | 'warning' | 'normal' | 'good';
const getOccupancyStatus = (p: number): StatusLevel => {
  if (p > 90) return 'critical';
  if (p > 75) return 'warning';
  if (p > 50) return 'normal';
  return 'good';
};

const statusColor = (s: StatusLevel): string => {
  switch (s) {
    case 'critical': return '#EF4444';
    case 'warning': return '#F59E0B';
    case 'good': return '#22C55E';
    default: return '#6B7280';
  }
};

// V416.6: Dynamische Label-Schriftgröße für lange Wörter (i18n)
const getServiceLabelFontSize = (text: string): string => {
  const len = text.length;
  if (len > 14) return '6rem';
  if (len > 11) return '7rem';
  if (len > 8) return '8rem';
  return '9rem';
};

// V418.30: Dynamische Schriftgröße für Hero Card Labels (uppercase berücksichtigt)
const getHeroLabelFontSize = (text: string): string => {
  const len = text.length;
  if (len > 20) return '7rem';
  if (len > 15) return '8rem';
  if (len > 10) return '9rem';
  return '10rem'; // Standard
};

// V426.46: Dynamische Font-Reduktion für Header (IO-Convention)
// V426.76: Natural Sort — funktioniert ohne Intl.Collator (Cohtml hat kein Intl)
const naturalCompare = (a: string, b: string): number => {
  const aParts = a.toLowerCase().split(/(\d+)/);
  const bParts = b.toLowerCase().split(/(\d+)/);
  for (let i = 0; i < Math.min(aParts.length, bParts.length); i++) {
    const aNum = parseInt(aParts[i], 10);
    const bNum = parseInt(bParts[i], 10);
    if (!isNaN(aNum) && !isNaN(bNum)) {
      if (aNum !== bNum) return aNum - bNum;
    } else {
      if (aParts[i] < bParts[i]) return -1;
      if (aParts[i] > bParts[i]) return 1;
    }
  }
  return a.length - b.length;
};

const getHeaderFontSize = (text: string, colWidth: number): string | undefined => {
  const estWidth = text.length * 6.5 + Math.max(0, text.length - 1) * 0.5;
  if (estWidth <= colWidth * 0.85) return undefined;
  if (estWidth <= colWidth) return '9rem';
  return '8rem';
};

// ========================================
// Spacing
// ========================================

// V400.23: Extended spacing system for better visual hierarchy
const SP = {
  xs: '4rem',
  sm: '8rem',
  md: '12rem',
  lg: '16rem',
  xl: '24rem',
  xxl: '32rem',  // V400.23: For major section gaps
};

// V400.24: Enlarged column width constants for better readability
// Änderungen hier wirken sich auf Header UND LineRow aus
const COL = {
  badge: 55,       // Line number badge + edit icon
  name: 180,       // Line name field (was 130)
  vehicles: 55,    // Vehicle count (was 45)
  pax: 65,         // Current passengers (was 55)
  paxChart: 118,   // V426.49: PAX (1H) mini chart (kompensiert Divider auf vehicles+pax+waiting)
  waiting: 65,     // Waiting passengers (was 55)
  waitChart: 118,  // V426.49: WARTEN (1H) mini chart (kompensiert Divider)
  occupancy: 98,   // V426.49: Occupancy (kompensiert Divider)
  expand: 32,      // Expand/collapse icon (was 28)
};
// Total width calculation for min-width
// eslint-disable-next-line @typescript-eslint/no-unused-vars
const TOTAL_ROW_WIDTH = Object.values(COL).reduce((a, b) => a + b, 0) + 8 * 12; // + gaps
void TOTAL_ROW_WIDTH; // V400.21: Used in future column migration

// ========================================
// Shell
// ========================================

// V416.11: Panel ist 930rem breit — overflow-x: hidden ist KRITISCH!
// Cohtml default flex-shrink:0 bedeutet Inhalte schrumpfen nicht automatisch.
// Ohne overflow-x: hidden können Inhalte horizontal aus dem Panel rausschauen.
// NIEMALS entfernen! Alle Tab-Inhalte müssen sich an diese 930rem Grenze halten.
const PanelContainer = styled.div`
  width: 930rem;
  max-height: 85vh;
  overflow-x: hidden;
  overflow-y: auto;
  background-color: var(--ttePanelBg);
  backdrop-filter: var(--ttePanelBlur);
  border-radius: 0;
  box-shadow: 0 8rem 32rem rgba(0, 0, 0, 0.6), 0 0 1rem rgba(255, 255, 255, 0.05);
  border: 1rem solid rgba(255, 255, 255, 0.1);
  color: var(--textColor);
  font-size: 14rem;
`;

// V400.23: More breathing room in header
const PanelHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: ${SP.lg} ${SP.xl};
  border-bottom: 1rem solid rgba(255, 255, 255, 0.08);
  background: rgba(0, 0, 0, 0.15);
`;

const PanelTitle = styled.div`
  font-size: 1em;
  font-weight: 700;
  color: ${OPS_AMBER_LIGHT};
  letter-spacing: 0.5rem;
  text-transform: uppercase;
`;

// V413.31: Header right now only contains close button
const HeaderRight = styled.div`
  display: flex;
  align-items: center;
`;

// V418.7: Kein border-radius (Cohtml), quadratisch ist OK
const LiveDot = styled.span`
  width: 8rem;
  height: 8rem;
  background: #22C55E;
  box-shadow: 0 0 8rem rgba(34, 197, 94, 0.6);
  flex-shrink: 0;
  animation: subtlePulse 2s ease-in-out infinite;
`;

// V413.31: Compact live text for badge
const LiveText = styled.span`
  font-size: 0.7em;
  color: #22C55E;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  margin-left: ${SP.sm};
`;

// V413.31: LIVE badge container (left of title with divider)
const LiveBadge = styled.div`
  display: flex;
  align-items: center;
  padding: ${SP.xs} ${SP.sm};
  background: rgba(34, 197, 94, 0.1);
  border: 1rem solid rgba(34, 197, 94, 0.3);
  border-radius: 0;
`;

// V413.31: Vertical divider between badge and title
const HeaderDivider = styled.div`
  width: 1rem;
  height: 20rem;
  background: rgba(255, 255, 255, 0.15);
  margin: 0 ${SP.md};
  flex-shrink: 0;
`;

// V413.31: Left section of header (badge + divider + title)
const HeaderLeft = styled.div`
  display: flex;
  align-items: center;
`;

// V413.28: Close button with SVG icon (matches depot-zones style)
const CloseBtn = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 0;
  cursor: pointer;
  background: transparent;
  border: 1rem solid rgba(255, 255, 255, 0.08);
  transition: background 0.15s, border-color 0.15s;
  &:hover {
    background: rgba(239, 68, 68, 0.25);
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

// ========================================
// Tabs
// ========================================

// V413.30: No horizontal padding — dividers via border-right on tabs
const TabBar = styled.div`
  display: flex;
  padding: ${SP.xs} 0;
  background: rgba(0, 0, 0, 0.2);
  border-bottom: 1rem solid rgba(255, 255, 255, 0.06);
`;

// V426.11: Tabs with equal width (232.5rem = 930/4), text adapts via font-size scaling
const Tab = styled.div<{ $active?: boolean; $isLast?: boolean; $length?: number }>`
  width: 232.5rem;
  padding: ${SP.md} ${SP.sm};
  text-align: center;
  font-size: ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => {
    const len = p.$length || 0;
    // V426.96: Schwellwerte angehoben — die längsten Labels (bis 24 Zeichen, z.B. ru
    // "Индивидуальный транспорт") bleiben gut lesbar. Tab-Breite 232.5rem hat reichlich Platz
    // (24 Zeichen × ~0.6 × 10rem ≈ 144rem < 216.5rem nutzbar). "Individualverkehr" (de, 17) → 11rem.
    if (len <= 11) return '12rem';
    if (len <= 18) return '11rem';
    if (len <= 24) return '10rem';
    return '9rem';
  }};
  font-weight: 600;
  cursor: pointer;
  border-radius: 0;
  overflow: hidden;
  white-space: nowrap;
  color: ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => p.$active ? OPS_AMBER_LIGHT : 'var(--textColorDim)'};
  background: ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => p.$active ? 'rgba(0, 0, 0, 0.2)' : 'transparent'};
  border-bottom: 2rem solid ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => p.$active ? OPS_AMBER : 'transparent'};
  border-right: ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => p.$isLast ? 'none' : '1rem solid rgba(255, 255, 255, 0.08)'};
  &:hover {
    color: ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => p.$active ? OPS_AMBER_LIGHT : 'var(--textColor)'};
    background: ${(p: { $active?: boolean; $isLast?: boolean; $length?: number }) => p.$active ? 'rgba(0, 0, 0, 0.2)' : 'rgba(255, 255, 255, 0.04)'};
  }
`;

// V445.1: InfoBanner (Vorbild traffic-rules/index.tsx V444.0, identische Masse/Farben/Verhalten).
// Feste Hoehe 52rem + overflow hidden, dynamische Schriftgroesse fuer lange Uebersetzungen.
// Liegt ZWISCHEN TabBar und Scrollable — scrollt nicht mit.
const TransitInfoBanner = styled.div`
  height: 52rem;
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 8rem 12rem;
  border-bottom: 1rem solid rgba(50, 180, 110, 0.2);
  background: rgba(50, 180, 110, 0.08);
  flex-shrink: 0;
  overflow: hidden;
`;

const transitInfoIconStyle: React.CSSProperties = {
  width: '20rem',
  height: '20rem',
  marginRight: '10rem',
  flexShrink: 0,
  opacity: 0.7,
};

const TransitInfoText = styled.div`
  line-height: 1.3;
  color: rgba(255, 255, 255, 0.85);
  flex: 1 1 0%;
  min-width: 0;
  font-size: 11rem;
`;

// ============================================
// TRANSPORT ICONS - V413.25
// Copied from depot-zones/index.tsx
// ============================================

// V443.18: TTE-eigene OEPNV Icons (ersetzen MDI/Iconoir/Lucide/Tabler-Fremdicons)
// V443.23: Bus+Tram von Fable 5.1 (Jens-Entscheid). Alle rects mit rx durch path+Q ersetzt
// (Cohtml ignoriert rx auf rect). viewBox 64x64 (Original-Raum), skaliert via width/height.
// Metro: Fable R2; Train: Fable R2 ICE; Plane: Fable R2; Ship: Fable R2 (NEU).

// V443.23: Bus FRONTAL — Fable-5.1-Design (gerundete Karosserie, Spiegel-Halbkreise,
// Rad-Halbkreise, Zielschild, grosse Frontscheibe, Scheinwerfer-Dots).
const BusIcon = ({ color = '#ffffff', size = 16 }: { color?: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 64 64" fill="none"
    stroke={color} strokeWidth="4" strokeLinecap="round" strokeLinejoin="round"
    style={{ flexShrink: 0 }}>
    {/* Karosserie (rx=9 als Q-Kurven) */}
    <path d="M21 6 L43 6 Q52 6 52 15 L52 41 Q52 50 43 50 L21 50 Q12 50 12 41 L12 15 Q12 6 21 6 Z" />
    {/* Zielanzeige */}
    <path d="M26 12 H38" />
    {/* Frontscheibe (rx=3 als Q-Kurven) */}
    <path d="M22 17 L42 17 Q45 17 45 20 L45 29 Q45 32 42 32 L22 32 Q19 32 19 29 L19 20 Q19 17 22 17 Z" />
    {/* Scheinwerfer */}
    <circle cx="21" cy="41" r="2" fill={color} stroke="none" />
    <circle cx="43" cy="41" r="2" fill={color} stroke="none" />
    {/* Spiegel (Halbkreise) */}
    <path d="M12 21 a4 4 0 0 0 0 8" />
    <path d="M52 21 a4 4 0 0 1 0 8" />
    {/* Raeder (Halbkreise) */}
    <path d="M16 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
    <path d="M39 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
  </svg>
);

// V443.23: Tram FRONTAL — Fable-5.1-Design (Schleifleiste mit Q-Kurven,
// Pantograph-Rahmen, gerundeter Wagenkasten, Frontscheibe, Scheinwerfer, V-Fahrwerk).
const TramIcon = ({ color = '#ffffff', size = 16 }: { color?: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 64 64" fill="none"
    stroke={color} strokeWidth="4" strokeLinecap="round" strokeLinejoin="round"
    style={{ flexShrink: 0 }}>
    {/* Schleifleiste */}
    <path d="M20 14 Q22 9 27 9 H37 Q42 9 44 14" />
    {/* Pantograph-Rahmen */}
    <path d="M28 9 H36 L35 18 H29 Z" />
    {/* Wagenkasten (rx=9 als Q-Kurven) */}
    <path d="M24 18 L40 18 Q49 18 49 27 L49 45 Q49 54 40 54 L24 54 Q15 54 15 45 L15 27 Q15 18 24 18 Z" />
    {/* Frontscheibe (rx=3 als Q-Kurven) */}
    <path d="M25 25 L39 25 Q42 25 42 28 L42 35 Q42 38 39 38 L25 38 Q22 38 22 35 L22 28 Q22 25 25 25 Z" />
    {/* Scheinwerfer */}
    <circle cx="23" cy="46" r="2" fill={color} stroke="none" />
    <circle cx="41" cy="46" r="2" fill={color} stroke="none" />
    {/* Fahrwerk */}
    <path d="M22 54 L18 61" />
    <path d="M42 54 L46 61" />
  </svg>
);

const MetroIcon = ({ color = '#ffffff', size = 16 }: { color?: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 18 18" fill="none">
    <path d="M2 14.5 L2 9 C2 4.8 5 2.5 9 2.5 C13 2.5 16 4.8 16 9 L16 14.5" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.4" />
    <path d="M4.8 14.2 L4.8 7.8 C4.8 5.8 6.4 4.8 9 4.8 C11.6 4.8 13.2 5.8 13.2 7.8 L13.2 14.2" stroke={color} strokeWidth="1.35" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M5.4 9 L12.6 9" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M7.6 5 L7.6 9" stroke={color} strokeWidth="0.85" strokeLinecap="round" opacity="0.35" />
    <path d="M10.4 5 L10.4 9" stroke={color} strokeWidth="0.85" strokeLinecap="round" opacity="0.35" />
    <circle cx={6.6} cy={11.5} r={1} fill={color} />
    <circle cx={11.4} cy={11.5} r={1} fill={color} />
    <path d="M8.3 14.2 L8.3 15 M9.7 14.2 L9.7 15" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M7.8 15 L10.2 15" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M2.5 16 L15.5 16" stroke={color} strokeWidth="1.0" strokeLinecap="round" />
    <path d="M4 15.4 L4 16.6 M7 15.4 L7 16.6 M10 15.4 L10 16.6 M13 15.4 L13 16.6" stroke={color} strokeWidth="0.9" strokeLinecap="round" opacity="0.5" />
  </svg>
);

const TrainIcon = ({ color = '#ffffff', size = 16 }: { color?: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.2 L2.2 6.5 C2.2 5.8 2.7 5.4 3.4 5.4 L8.2 5.4 C11.4 5.4 14.2 6.9 15.7 9.9 C16.05 10.6 16.1 11.4 15.9 12.2" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M3.6 7.2 L10.4 7.2" stroke={color} strokeWidth="1.2" strokeLinecap="round" />
    <circle cx={3.8} cy={13.1} r={1} stroke={color} strokeWidth="1.15" />
    <circle cx={6.7} cy={13.1} r={1} stroke={color} strokeWidth="1.15" />
    <circle cx={10.7} cy={13.1} r={1} stroke={color} strokeWidth="1.15" />
    <circle cx={13.6} cy={13.1} r={1} stroke={color} strokeWidth="1.15" />
    <path d="M2 15.1 L16 15.1" stroke={color} strokeWidth="1.2" strokeLinecap="round" opacity="0.6" />
  </svg>
);

const AirplaneIcon = ({ color = '#ffffff', size = 16 }: { color?: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 18 18" fill="none">
    <path d="M2.6 5 L4.9 9.2 L12.4 9.2 C13.8 9.2 15.1 9.7 15.9 10.5 C15 11.4 13.5 11.9 11.9 11.9 L4.6 11.9 C3.5 11.9 2.6 11.4 2.1 10.7 L2.6 5 Z" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M8.8 11.9 L7.2 14.8 L11 11.9" stroke={color} strokeWidth="1.3" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M5 10.3 L12.8 10.3" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.5" />
  </svg>
);

// V443.18: Faehre/Schiff (NEU — schliesst Luecke typeId 4, Fable R2)
const ShipIcon = ({ color = '#ffffff', size = 16 }: { color?: string; size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 18 18" fill="none">
    <path d="M2 10.6 L16 10.6 L14.4 13.6 C14.2 13.9 13.9 14.1 13.5 14.1 L4.5 14.1 C4.1 14.1 3.8 13.9 3.6 13.6 L2 10.6 Z" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M4.8 10.6 L4.8 7.2 L13.2 7.2 L13.2 10.6" stroke={color} strokeWidth="1.3" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M6.6 7.2 L6.6 5.2 L11.4 5.2 L11.4 7.2" stroke={color} strokeWidth="1.2" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M6 8.9 L12 8.9" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.55" />
    <path d="M1.6 15.6 C2.6 14.9 3.6 14.9 4.6 15.6" stroke={color} strokeWidth="1.2" strokeLinecap="round" opacity="0.6" />
    <path d="M13.2 15.6 C14.2 14.9 15.2 14.9 16.2 15.6" stroke={color} strokeWidth="1.2" strokeLinecap="round" opacity="0.6" />
  </svg>
);

// V413.28: Close icon SVG (X) for panel header
const TransitCloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// Transport type ID to icon mapping
// V443.18: 0: Bus, 1: Tram, 2: Subway/Metro, 3: Train, 4: Ship (NEU), 5: Airplane
// V443.19: size-Parameter (Jens [2]: Icons in SubTabs zu klein bei 16px)
const getTransitIcon = (typeId: number, size?: number) => {
  switch (typeId) {
    case 0: return <BusIcon size={size} />;
    case 1: return <TramIcon size={size} />;
    case 2: return <MetroIcon size={size} />;
    case 3: return <TrainIcon size={size} />;
    case 4: return <ShipIcon size={size} />;
    case 5: return <AirplaneIcon size={size} />;
    default: return null;
  }
};

// V400.23: Modern pill-style sub-tab container
const SubTabBar = styled.div`
  display: flex;
  gap: 0; /* V426.92 (A1-1): Cohtml ignoriert gap → Abstand via margin-right auf SubTab ($isLast) */
  padding: ${SP.sm};
  background: rgba(0, 0, 0, 0.25);
  border-radius: 0;
  margin: ${SP.md} ${SP.lg};
  border: 1rem solid rgba(255, 255, 255, 0.05);
`;

// V413.27: More subtle inactive background, removed lift effect
const SubTab = styled.div<{ $active?: boolean; $isLast?: boolean }>`
  flex: 1;
  /* V426.92 (A1-1): ersetzt das von Cohtml ignorierte gap der SubTabBar */
  margin-right: ${(p: { $isLast?: boolean }) => p.$isLast ? '0' : SP.sm};
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: flex-start;
  padding: ${SP.sm} ${SP.md};
  font-size: 0.75em;
  font-weight: 600;
  cursor: pointer;
  border-radius: 0;
  white-space: nowrap;
  background: ${(p: { $active?: boolean }) => p.$active
    ? 'rgba(75, 180, 175, 0.12)'
    : 'rgba(255, 255, 255, 0.03)'};
  color: ${(p: { $active?: boolean }) => p.$active ? OPS_TEAL_LIGHT : 'var(--textColorDim)'};
  border: 1rem solid ${(p: { $active?: boolean }) => p.$active
    ? OPS_TEAL_LIGHT
    : 'rgba(255, 255, 255, 0.08)'};
  // V443.18: box-shadow (Glow) ENTFERNT — war AI-Dashboard-Deko
  &:hover {
    background: ${(p: { $active?: boolean }) => p.$active
      ? 'rgba(75, 180, 175, 0.12)'
      : 'rgba(255, 255, 255, 0.06)'};
    color: ${(p: { $active?: boolean }) => p.$active ? OPS_TEAL_LIGHT : 'var(--textColor)'};
    border-color: ${(p: { $active?: boolean }) => p.$active
      ? OPS_TEAL_LIGHT
      : 'rgba(255, 255, 255, 0.15)'};
  }
`;

// V413.25: Icon container (fixed width, left-aligned)
// V443.19→V443.23: 16->20->24rem (Jens: nochmal etwas groesser)
const SubTabIcon = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 24rem;
  height: 24rem;
  flex-shrink: 0;
`;

// V413.26: Divider color changes based on active state
const SubTabDivider = styled.div<{ $active?: boolean }>`
  width: 1rem;
  height: 12rem;
  background: ${(p: { $active?: boolean }) => p.$active
    ? 'rgba(75, 180, 175, 0.4)'
    : 'rgba(255, 255, 255, 0.1)'};
  margin: 0 ${SP.sm};
  flex-shrink: 0;
`;

// V413.33: Dynamic font size based on text length
const SubTabText = styled.div<{ $length?: number }>`
  flex: 1;
  text-align: center;
  font-size: ${(p: { $length?: number }) => {
    const len = p.$length || 0;
    // V426.96+V442.67: 5 Untertabs flex:1 (Bus/Tram/Subway/Train/Airplane). Laengster Tab ueber
    // alle 15 Sprachen: "Strassenbahn" (de, 12 Z) und "Vliegtuig" (nl, 9 Z). Min 0.85em.
    if (len <= 6) return '1em';
    if (len <= 9) return '0.92em';
    return '0.85em';
  }};
`;

// V443.18: Service-Fahrzeuge Icons (TTE-eigen, alle als Fahrzeug-Profile, Fable R2)
// Alle 18x18 viewBox. SERVICE_COLORS tragen die Unterscheidung.

// V443.19→V443.23: Service-Icons 20->24->28px (Jens: nochmal etwas groesser)
const SvcAmbulanceIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 6.3 C2.2 5.7 2.7 5.3 3.3 5.3 L10.6 5.3 L10.6 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M10.6 8 L12.9 8 C13.5 8 14 8.3 14.3 8.8 L15.4 10.5 C15.7 10.9 15.8 11.2 15.8 11.6 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M6.4 7.4 L6.4 10.2 M5 8.8 L7.8 8.8" stroke={color} strokeWidth="1.4" strokeLinecap="round" />
    <circle cx="5" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <circle cx="13.2" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <path d="M6.5 12.4 L11.7 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

const SvcPoliceIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <rect x="8.5" y="5" width="2.6" height="1.3" fill={color} />
    <path d="M2.2 12.4 L2.2 10.7 C2.2 10 2.7 9.5 3.4 9.3 L5.6 9 L7.3 7.2 C7.6 6.8 8.1 6.6 8.6 6.6 L11 6.6 C11.5 6.6 12 6.8 12.3 7.2 L14 9 L15 9.3 C15.5 9.5 15.8 9.9 15.8 10.4 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M7.4 10.8 L10.6 10.8" stroke={color} strokeWidth="1.2" strokeLinecap="round" opacity="0.55" />
    <circle cx="5.3" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <circle cx="12.7" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <path d="M6.9 12.4 L11.1 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

const SvcFireIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 6.2 L10.3 4.0 M1.9 4.0 L10.0 1.8" stroke={color} strokeWidth="1.2" strokeLinecap="round" />
    <path d="M5.0 5.4 L4.8 3.2 M7.5 4.8 L7.3 2.6" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M2.2 12.4 L2.2 8.1 L10.7 8.1" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M10.7 12.4 L10.7 6.6 C10.7 6.1 11.1 5.7 11.6 5.7 L13.7 5.7 C14.4 5.7 15 6.1 15.3 6.8 L15.8 8.2 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="4.9" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <circle cx="13.2" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <path d="M6.4 12.4 L11.7 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

const SvcGarbageIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 9.6 L3.8 6.3 L10.7 6.3 L10.7 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M3.4 8.4 L10.7 8.4" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.5" />
    <path d="M10.7 12.4 L10.7 7.3 C10.7 6.8 11.1 6.4 11.6 6.4 L13.8 6.4 C14.4 6.4 14.9 6.7 15.2 7.3 L15.8 8.5 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <circle cx="13.2" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <path d="M6.5 12.4 L11.7 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

const SvcMaintenanceIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M10.0 3.4 L10.8 4.3 M13.6 3.4 L12.8 4.3" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M10.7 5.8 A1.1 1.1 0 0 1 12.9 5.8 Z" fill={color} />
    <path d="M2.37 5.62 A1.05 1.05 0 1 0 3.4 4.75" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
    <path d="M4.15 6.55 L7.0 8.9" stroke={color} strokeWidth="1.2" strokeLinecap="round" />
    <path d="M2.2 12.4 L2.2 9.2 L9.6 9.2 L9.6 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M9.6 12.4 L9.6 6.7 C9.6 6.2 10 5.8 10.5 5.8 L13.5 5.8 C14.1 5.8 14.7 6.1 15 6.7 L15.8 8.3 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="4.7" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <circle cx="12.9" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <path d="M6.2 12.4 L11.4 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

const SvcHearseIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 8.6 C2.2 7.9 2.6 7.5 3.3 7.4 L11.4 7.4 L13.2 9.1 L14.9 9.3 C15.4 9.4 15.8 9.8 15.8 10.3 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M3.6 9.2 L10.4 9.2" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.5" />
    <circle cx="4.6" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <circle cx="12.9" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <path d="M6.2 12.4 L11.3 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

const SvcPostIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 6.5 C2.2 5.9 2.7 5.5 3.3 5.5 L10.3 5.5 L10.3 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M10.3 8.1 L12.5 8.1 C13.1 8.1 13.6 8.4 13.9 8.9 L15.3 10.7 C15.6 11 15.8 11.4 15.8 11.8 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M3.05 6.4 L6.25 9.0 L9.45 6.4" stroke={color} strokeWidth="1.0" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <circle cx="13" cy="12.4" r="1.5" stroke={color} strokeWidth="1.3" />
    <path d="M6.5 12.4 L11.5 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// ========================================
// V443.18: Individualverkehr Icons (TTE-eigen, ersetzen Lucide/Tabler-Fremdicons)
// Alle 18x18 viewBox, stroke-basiert, Fable R2 Fahrzeug-Familie.
// ========================================

// V443.18: PKW — Seitenansicht, C1-Fahrzeug-Hand
const IvCarIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 10.6 C2.2 9.9 2.7 9.3 3.4 9.2 L5.6 8.9 L7.3 6.7 C7.6 6.3 8.1 6.1 8.6 6.1 L11 6.1 C11.5 6.1 12 6.3 12.3 6.7 L14 8.9 L15 9.2 C15.5 9.4 15.8 9.8 15.8 10.3 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5.3" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <circle cx="12.7" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <path d="M6.9 12.4 L11.1 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V443.18: LKW — Sattelzug MAN TGX (Fable R2)
const IvTruckIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <rect x="2" y="5.2" width="9" height="5.2" stroke={color} strokeWidth="1.4" />
    <path d="M4.9 6.4 L4.9 9.1 M7.9 6.4 L7.9 9.1" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.4" />
    <path d="M12.9 12.4 L12.9 6.7 C12.9 6.2 13.3 5.8 13.8 5.8 L14.9 5.8 C15.4 5.8 15.8 6.2 15.8 6.7 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M13.1 8.0 L15.6 8.0" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.55" />
    <circle cx="3.3" cy="12.4" r="1.25" stroke={color} strokeWidth="1.2" />
    <circle cx="7.1" cy="12.4" r="1.25" stroke={color} strokeWidth="1.2" />
    <circle cx="13.9" cy="12.4" r="1.25" stroke={color} strokeWidth="1.2" />
    <path d="M9.5 12.4 L11.5 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V443.18: Taxi — PKW mit Dachschild (Fable R2)
const IvTaxiIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <rect x="8.35" y="3.8" width="2.6" height="1.7" fill={color} />
    <path d="M2.2 12.4 L2.2 10.7 C2.2 10 2.7 9.5 3.4 9.3 L5.5 9 L7.1 7 C7.4 6.6 7.9 6.4 8.4 6.4 L10.9 6.4 C11.4 6.4 11.9 6.6 12.2 7 L13.9 9 L15 9.3 C15.5 9.5 15.8 9.9 15.8 10.4 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5.3" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <circle cx="12.7" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <path d="M6.9 12.4 L11.1 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V443.18: Fahrrad — Doppeldreieck (Fable R2)
const IvBicycleIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <circle cx="4.8" cy="11.9" r="3" stroke={color} strokeWidth="1.3" />
    <circle cx="13.2" cy="11.9" r="3" stroke={color} strokeWidth="1.3" />
    <path d="M4.8 11.9 L7.7 6.5 L11.9 6.5 L9.1 11.9 Z" stroke={color} strokeWidth="1.3" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M11.9 6.5 L13.2 11.9" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
    <path d="M11.9 6.5 L12.3 4.7 M11.2 4.7 L13.4 4.7" stroke={color} strokeWidth="1.2" strokeLinecap="round" />
    <path d="M7.7 6.5 L7.4 5.2 M6.5 5.2 L8.5 5.2" stroke={color} strokeWidth="1.2" strokeLinecap="round" />
  </svg>
);

// V443.18: Service-Fahrzeuge Sammelicon — Zahnrad (Fable R2 Bonus)
const IvServiceIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <circle cx="9" cy="9" r="3" stroke={color} strokeWidth="1.3" />
    <path d="M9 1.5 L9 3.5 M9 14.5 L9 16.5 M1.5 9 L3.5 9 M14.5 9 L16.5 9 M3.7 3.7 L5.1 5.1 M12.9 12.9 L14.3 14.3 M14.3 3.7 L12.9 5.1 M5.1 12.9 L3.7 14.3" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V443.18: Personen — Tiefenstaffelung (Fable R2)
const IvPassengersIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <circle cx="6.4" cy="5.3" r="2.1" stroke={color} strokeWidth="1.4" />
    <path d="M3.1 14.5 L3.1 13 C3.1 10.7 4.5 9.3 6.4 9.3 C8.3 9.3 9.7 10.7 9.7 13 L9.7 14.5" stroke={color} strokeWidth="1.4" strokeLinecap="round" />
    <circle cx="12.7" cy="6.1" r="1.8" stroke={color} strokeWidth="1.3" opacity="0.55" />
    <path d="M10.5 14.5 L10.5 13.3 C10.5 11.4 11.6 10.2 13 10.2 C14.4 10.2 15.5 11.4 15.5 13.3 L15.5 14.5" stroke={color} strokeWidth="1.3" strokeLinecap="round" opacity="0.55" />
  </svg>
);

// V443.18: Cargo — abgestellter Trailer (Fable R2, ersetzt AI-Package)
const IvCargoIcon = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="20" height="20" viewBox="0 0 18 18" fill="none">
    <rect x="2.2" y="4.8" width="13.2" height="5.8" stroke={color} strokeWidth="1.4" />
    <path d="M3.9 5.6 L3.9 9.8" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.55" />
    <path d="M7.7 5.9 L7.7 9.5 M11.5 5.9 L11.5 9.5" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.4" />
    <circle cx="4.0" cy="11.9" r="1.05" stroke={color} strokeWidth="1.15" />
    <circle cx="7.4" cy="11.9" r="1.05" stroke={color} strokeWidth="1.15" />
    <path d="M13.6 11.0 L13.6 12.7 M12.9 12.7 L14.3 12.7" stroke={color} strokeWidth="1.2" strokeLinecap="round" />
  </svg>
);

// V445.1: Icons der Bedarfsleiste (18×18 viewBox, Farbe über Prop, strokeWidth 1.5, round caps — TTE-Icon-Konvention).
// BEDARF-Zustand: Gauge mit Nadel oben rechts (V444.20-Entwurf B, bisher inline).
// GEDECKT-Zustand: drei Entwürfe. AKTIV ist Entwurf C (NeedCoveredGaugeCheckIcon): derselbe Gauge-Bogen wie im
// Bedarf-Zustand, Haken statt Nadel — "dasselbe Messgerät, andere Aussage", der Blick springt beim Zustandswechsel
// nicht auf eine fremde Form. Entwurf A (Haken im Kreis) und B (Gauge, Nadel unten links) bleiben als Komponenten
// für den Entscheid; Wechsel = eine Zeile in der Bedarfsleiste (siehe `view.state === 'covered' ? ... : ...`).
const NeedGaugeIcon = ({ color }: { color: string }) => (
  <svg width="14" height="14" viewBox="0 0 18 18" fill="none" stroke={color} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" style={{ flexShrink: 0 }}>
    <path d="M2 14.5 A7 7 0 0 1 16 14.5" />
    <line x1="1.5" y1="14.5" x2="16.5" y2="14.5" strokeWidth="1.2" />
    <line x1="9" y1="14.5" x2="12.5" y2="6" />
    <circle cx="9" cy="14.5" r="1.3" fill={color} stroke="none" />
  </svg>
);
// Entwurf A: Haken im Kreis ("erledigt / gedeckt")
const NeedCoveredCheckIcon = ({ color }: { color: string }) => (
  <svg width="14" height="14" viewBox="0 0 18 18" fill="none" stroke={color} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" style={{ flexShrink: 0 }}>
    <circle cx="9" cy="9" r="7" />
    <path d="M5.5 9.2 L8 11.7 L12.8 6.6" />
  </svg>
);
// Entwurf B: Gauge mit Nadel unten links (invertierter Bedarf — Zeiger im Ruhebereich)
const NeedCoveredGaugeLowIcon = ({ color }: { color: string }) => (
  <svg width="14" height="14" viewBox="0 0 18 18" fill="none" stroke={color} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" style={{ flexShrink: 0 }}>
    <path d="M2 14.5 A7 7 0 0 1 16 14.5" />
    <line x1="1.5" y1="14.5" x2="16.5" y2="14.5" strokeWidth="1.2" />
    <line x1="9" y1="14.5" x2="4.6" y2="11.2" />
    <circle cx="9" cy="14.5" r="1.3" fill={color} stroke="none" />
  </svg>
);
// Entwurf C (aktiv): Gauge-Bogen + Haken statt Nadel (Haken liegt vollständig innerhalb des Bogens, r = 7 um (9, 14.5))
const NeedCoveredGaugeCheckIcon = ({ color }: { color: string }) => (
  <svg width="14" height="14" viewBox="0 0 18 18" fill="none" stroke={color} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" style={{ flexShrink: 0 }}>
    <path d="M2 14.5 A7 7 0 0 1 16 14.5" />
    <line x1="1.5" y1="14.5" x2="16.5" y2="14.5" strokeWidth="1.2" />
    <path d="M6.2 10.6 L8.4 12.8 L11.8 8.4" />
  </svg>
);

// V445.2: Timer-Icon fuer den None-State (Entwurf C — Kreis mit Zeigern + Ticks, "Messung laeuft").
// Ersetzt den bisherigen Strich "—" waehrend das System Daten sammelt. Zessons-Entscheid.
const NeedTimerIcon = ({ color }: { color: string }) => (
  <svg width="14" height="14" viewBox="0 0 18 18" fill="none" stroke={color} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" style={{ flexShrink: 0 }}>
    <circle cx="9" cy="9" r="7" />
    <line x1="9" y1="9" x2="6.5" y2="5.5" />
    <line x1="9" y1="9" x2="13" y2="6" />
    <circle cx="9" cy="9" r="1" fill={color} stroke="none" />
    <line x1="9" y1="2.5" x2="9" y2="3.8" strokeWidth="1.2" />
    <line x1="9" y1="14.2" x2="9" y2="15.5" strokeWidth="1.2" />
  </svg>
);

// V443.18: Service-Farben auf TTE-Palette umgestellt (alle wärmer)
const SERVICE_COLORS = {
  ambulance: SVC_AMBULANCE,     // Rettungs-Rot (weicher)
  police: SVC_POLICE,           // Polizei-Blau (wärmer)
  fire: SVC_FIRE,               // Feuerwehr-Orange
  garbage: SVC_GARBAGE,         // Müllabfuhr-Grün (wärmer)
  maintenance: SVC_MAINTENANCE, // Wartung-Lila (wärmer)
  post: SVC_POST,               // Post-Gelb/Orange
  hearse: SVC_HEARSE,           // Bestatter-Grau (wärmer)
};

// V416.14: Service Row — wird durch ServiceSection (align-items: center) zentriert
const ServiceRow = styled.div`
  display: flex;
  margin-bottom: ${SP.sm};
`;

// V416.10: Service Cards mit festem Abstand (kein space-between!)
// V419.20: Kacheln vergrößert (112 → 119rem) für bessere Container-Ausfüllung
// Berechnung: 7 × 119rem + 6 × 8rem = 881rem (Container: 882rem)
// V445.2: cursor:pointer + active-Feedback (Klick oeffnet Vanilla-Baumenue)
const ServiceCardCompact = styled.div`
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  width: 119rem;
  height: 119rem;
  padding: ${SP.sm};
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  margin-right: ${SP.sm};
  &:hover {
    background: rgba(0, 0, 0, 0.35);
  }
  &:last-child {
    margin-right: 0;
  }
`;

// V418.4: Größeres Icon
const ServiceIconCompact = styled.div`
  width: 32rem;
  height: 32rem;
  display: flex;
  align-items: center;
  justify-content: center;
  margin-bottom: ${SP.xs};
`;

// V418.5: Container für XX/XXX Format
const ServiceCountCompact = styled.div`
  display: flex;
  align-items: flex-end;
  justify-content: center;
  line-height: 1;
  margin-bottom: ${SP.xs};
`;

// V418.6: Aktive Zahl grau, feste Größe
const ServiceCountActive = styled.span`
  font-size: 16rem;
  font-weight: 700;
  color: rgba(255, 255, 255, 0.5);
`;

// V418.6: Gesamt weiß, gleiche Größe wie aktiv
const ServiceCountTotal = styled.span`
  font-size: 16rem;
  font-weight: 700;
  color: var(--textColor);
  margin-left: 1rem;
`;

// V416.6: Label mit dynamischer Schriftgröße (via inline style)
const ServiceLabelCompact = styled.div`
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  text-align: center;
  margin-top: ${SP.xs};
  white-space: nowrap;
`;

// V418.5: Progress Bar Container mit Skala
const ServiceProgressWrap = styled.div`
  width: 100%;
  margin-top: ${SP.xs};
`;

const ServiceProgressScale = styled.div`
  display: flex;
  justify-content: space-between;
  font-size: 6rem;
  color: rgba(255, 255, 255, 0.3);
  margin-bottom: 2rem;
`;

const ServiceProgressBar = styled.div`
  position: relative;
  width: 100%;
  height: 10rem;
  background: rgba(255, 255, 255, 0.1);
  overflow: hidden;
`;

// V443.19 (Kuer): inline-style — $width ist Math.round (ungeclampt, Overflow
// wird vom Parent ServiceProgressBar via overflow:hidden geclipt).
const ServiceProgressFill = ({ $width, $color }: { $width: number; $color: string }) => (
  <div style={{ width: `${$width}%`, height: '100%', background: $color }} />
);

const ServiceProgressLabel = styled.div`
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  height: 100%;
  display: flex;
  align-items: center;
  justify-content: center;
  font-size: 7rem;
  font-weight: 600;
  color: white;
`;

// V422.29: Wenn fleet <= 0, nur Active Count zeigen (kein Denominator, kein Balken)
// Fleet korrekt implementieren → 3.1.0
const ServiceCardContent: React.FC<{
  active: number;
  fleet: number;
  color: string;
}> = ({ active, fleet, color }) => {
  if (fleet <= 0) {
    // V422.29: Nur Active Count — Fleet nicht verfügbar
    return (
      <>
        <ServiceCountCompact>
          <ServiceCountActive>
            {formatNumber(active)}
          </ServiceCountActive>
        </ServiceCountCompact>
      </>
    );
  }

  // Fleet verfügbar — normales X/Y mit Balken (für 3.1.0)
  const total = fleet;
  const pct = total > 0 ? Math.round((active / total) * 100) : 0;

  return (
    <>
      <ServiceCountCompact>
        <ServiceCountActive>
          {formatNumber(active)}
        </ServiceCountActive>
        <ServiceCountTotal>/{formatNumber(total)}</ServiceCountTotal>
      </ServiceCountCompact>
      <ServiceProgressWrap>
        <ServiceProgressScale>
          <span>0%</span>
          <span>100%</span>
        </ServiceProgressScale>
        <ServiceProgressBar>
          <ServiceProgressFill $width={pct} $color={color} />
          <ServiceProgressLabel>{pct}%</ServiceProgressLabel>
        </ServiceProgressBar>
      </ServiceProgressWrap>
    </>
  );
};

// ========================================
// V416.1: Parking Ratio Bar
// ========================================

// V418: IV_ContentWrapper entfernt — jede Komponente hat eigene Margins (wie ÖPNV Tab)

// V418.2: IV_SectionHeader + IV_SectionTitle entfernt — ersetzt durch IV_ServiceHeader + IV_ServiceTitle

// V417: Grid für Service Cards — Parent zentriert die ServiceRow
const IV_ServiceGrid = styled.div`
  display: flex;
  flex-direction: column;
  align-items: center;
`;

// ========================================
// V418.18: Hero Cards Row
// ========================================

// V418.18: Breite angepasst — 260+260+174+174 + 3×12 = 904rem
const IV_HeroRow = styled.div`
  display: flex;
  flex-direction: row;
  width: 904rem;
  margin: ${SP.md};
`;

// V443.18: Breite Card (PKW, LKW) — V442.55: Akzent-Borders ENTFERNT, uniforme Border
const IV_HeroCardWide = styled.div`
  width: 260rem;
  display: flex;
  flex-direction: column;
  padding: 6rem 10rem;
  background-color: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  margin-right: ${SP.md};
`;

// V418.18: Stacked Column Container
const IV_StackedColumn = styled.div`
  width: 174rem;
  display: flex;
  flex-direction: column;
  margin-right: ${SP.md};
  &:last-child { margin-right: 0; }
`;

// V443.18: Halbe Card (Stacks) — V442.55: 4-Props-Akzent-Ornament ENTFERNT, uniforme Border
const IV_HeroCardHalf = styled.div`
  width: 100%;
  display: flex;
  flex-direction: column;
  padding: 6rem 10rem;
  background-color: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  margin-bottom: ${SP.sm};
  &:last-child { margin-bottom: 0; }
`;

// V418.18: Kompakterer Header für halbe Cards
const IV_HeroHeaderCompact = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 2rem;
`;

// V418.18: Kleinerer Value für halbe Cards
const IV_HeroValueCompact = styled.div`
  color: var(--textColor);
  font-size: 20rem;
  font-weight: 700;
  line-height: 1;
`;

// V418.18: Unit im Label (für Cargo)
const IV_HeroLabelUnit = styled.span`
  font-size: 8rem;
  text-transform: none;
  opacity: 0.7;
`;

// V418.16: Noch kompakterer Header
const IV_HeroHeader = styled.div`
  display: flex;
  align-items: center;
  margin-bottom: 2rem;
`;

// V418.16: Mehr Abstand zum Label
const IV_HeroIcon = styled.span`
  font-size: 14rem;
  margin-right: 6rem;
`;

// V418.16: Etwas kleinere Schrift
// V426.77: Overflow-Schutz (Sicherheitsnetz für Card-Titel)
const IV_HeroLabel = styled.span`
  color: rgba(255, 255, 255, 0.6);
  font-size: 10rem;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
`;

// V418.16: Kleinere Schrift + mehr Abstand zum Badge
const IV_HeroValue = styled.div`
  color: var(--textColor);
  font-size: 24rem;
  font-weight: 700;
  line-height: 1;
  margin-bottom: 6rem;
`;

// ========================================
// V416.1: LKW Stacked Bar
// ========================================

const IV_LKWBar = styled.div`
  display: flex;
  height: 8rem;
  overflow: hidden;
  margin-bottom: ${SP.sm};
  margin-top: ${SP.sm};
`;

// V443.19 (Fable F1): inline style statt styled-prop — $width ist ein Float
// der pro Render neue CSS-Klassen erzeugt und das Stylesheet wachsen laesst.
const IV_LKWSegment = ({ $width, $color }: { $width: number; $color: string }) => (
  <div style={{ width: `${$width}%`, height: '100%', backgroundColor: $color }} />
);

// V418.1: Kein wrap — Items sollen nebeneinander bleiben
const IV_LKWLegend = styled.div`
  display: flex;
  justify-content: flex-start;
`;

// V426.77: flex-shrink + min-width:0 damit Items bei langen Labels schrumpfen
const IV_LKWItem = styled.div`
  display: flex;
  align-items: center;
  flex-shrink: 1;
  min-width: 0;
  margin-right: ${SP.sm};
  &:last-child { margin-right: 0; }
`;

const IV_LKWValue = styled.span<{ $color: string }>`
  color: ${p => p.$color};
  font-size: 12rem;
  font-weight: 600;
  margin-right: 4rem;
`;

// V426.77: Overflow-Schutz für Legenden-Labels (Sicherheitsnetz nach Locale-Kürzung)
const IV_LKWLabel = styled.span`
  color: rgba(255, 255, 255, 0.5);
  font-size: 10rem;
  flex: 1;
  min-width: 0;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
`;

// V418.18: Info Cards entfernt — Passagiere + Cargo jetzt in Stacked Columns

// ========================================
// V418.8: Chart + Stats Layout
// ========================================

// V418.9: Angepasste Farbgrenzen für Straßenzustand
const GAUGE_COLORS = {
  bad: '#EF4444',      // Rot (0-40%)
  medium: '#F59E0B',   // Orange (40-80%)
  good: '#22C55E',     // Grün (80-100%)
};

// V418.9: Farbgrenzen angepasst — ab 80% grün, ab 40% orange, darunter rot
const getGaugeColor = (value: number): string => {
  if (value >= 80) return GAUGE_COLORS.good;
  if (value >= 40) return GAUGE_COLORS.medium;
  return GAUGE_COLORS.bad;
};

// V418.8: Row für Chart + Stats nebeneinander
const IV_ChartStatsRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
`;

// V418.14: overflow hidden für SVG-Containment
const IV_ChartContainer = styled.div`
  width: 578rem;
  height: 185rem;
  margin-right: ${SP.md};
  overflow: hidden;
  display: flex;
  flex-direction: column;
  justify-content: center;
`;

// V418.22: Chart mit HTML-Labels (nicht verzerrt)
const IV_ChartWrapper = styled.div`
  position: relative;
  width: 100%;
`;

const IV_ChartYAxis = styled.div`
  position: absolute;
  left: 0;
  top: 15rem;
  bottom: 20rem;
  width: 38rem;
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  align-items: flex-end;
  padding-right: 4rem;
`;

const IV_ChartYLabel = styled.span`
  font-size: 10rem;
  font-weight: 500;
  color: rgba(255, 255, 255, 0.6);
  line-height: 1;
`;

const IV_ChartXAxis = styled.div`
  position: absolute;
  left: 38rem;
  right: 8rem;
  bottom: 0;
  height: 20rem;
  display: flex;
  flex-direction: row;
  justify-content: space-between;
  align-items: center;
`;

const IV_ChartXLabel = styled.span<{ $highlight?: boolean }>`
  font-size: 11rem;
  font-weight: ${p => p.$highlight ? '600' : '500'};
  color: ${p => p.$highlight ? IV_COLORS.active : 'rgba(255, 255, 255, 0.6)'};
  text-align: center;
`;

const IV_ChartSVGWrap = styled.div`
  position: absolute;
  left: 38rem;
  right: 8rem;
  top: 15rem;
  bottom: 20rem;
`;

// V418.9: Gleiche Höhe wie Chart, zentrierter Inhalt
const IV_StatsContainer = styled.div`
  width: 282rem;
  height: 185rem;
  display: flex;
  flex-direction: column;
  justify-content: center;
  align-items: stretch;
`;

// V418.9: Kein flex: 1 mehr (nur 1 Gauge), zentrierter Inhalt
const IV_GaugeCard = styled.div`
  display: flex;
  flex-direction: column;
  justify-content: center;
  padding: ${SP.md};
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid rgba(255, 255, 255, 0.08);
`;

// V418.10: Deutlichere Schrift
const IV_GaugeTitle = styled.div`
  font-size: 11rem;
  font-weight: 600;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  margin-bottom: ${SP.sm};
  text-align: center;
`;

// V418.9: Zahl und % nebeneinander, größer
const IV_GaugeValue = styled.div`
  display: flex;
  align-items: flex-end;
  justify-content: center;
  font-size: 32rem;
  font-weight: 700;
  margin-top: ${SP.sm};
`;

const IV_GaugePercent = styled.span`
  font-size: 18rem;
  font-weight: 600;
  margin-left: 2rem;
`;

// V418.9: Gradient-Bar mit fließenden Farbübergängen
const IV_GaugeBarWrap = styled.div`
  width: 100%;
  height: 20rem;
  position: relative;
  margin-bottom: ${SP.sm};
  background: linear-gradient(
    to right,
    ${GAUGE_COLORS.bad} 0%,
    ${GAUGE_COLORS.bad} 35%,
    ${GAUGE_COLORS.medium} 45%,
    ${GAUGE_COLORS.medium} 75%,
    ${GAUGE_COLORS.good} 85%,
    ${GAUGE_COLORS.good} 100%
  );
`;

// V418.9: IV_GaugeSegment entfernt — Gradient ersetzt Segmente

// Marker für aktuellen Wert
const IV_GaugeMarker = styled.div<{ $position: number }>`
  position: absolute;
  left: ${p => p.$position}%;
  top: -4rem;
  bottom: -4rem;
  width: 3rem;
  background: white;
  box-shadow: 0 0 4rem rgba(255, 255, 255, 0.5);
`;

// Skala unter dem Gauge
const IV_GaugeScale = styled.div`
  display: flex;
  flex-direction: row;
  justify-content: space-between;
  font-size: 9rem;
  color: rgba(255, 255, 255, 0.5);
`;

// ========================================
// V418.2: Service Section Header
// ========================================

const IV_ServiceHeader = styled.div`
  display: flex;
  justify-content: space-between;
  align-items: center;
  width: 100%;
  margin-bottom: ${SP.md};
`;

const IV_ServiceTitle = styled.span`
  font-size: 11rem;
  font-weight: 600;
  color: rgba(255, 255, 255, 0.4);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
`;

// V418.6: IV_ServiceStats, IV_ServiceStat, IV_ServiceDot entfernt — redundant mit Service Cards

// V418.2: ServiceActiveLabel entfernt — nicht benötigt ohne Active-Count-Daten

// ========================================
// V416.1: Chart Wrapper
// ========================================

// V418.1: Explizite Breite
const IV_ChartWrap = styled.div`
  width: 906rem;
  background-color: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  padding: ${SP.lg};
  margin: 0 ${SP.md} ${SP.md} ${SP.md};
`;

// ========================================
// V416.1: 24h Chart mit Grid-Linien
// ========================================

interface IV_Chart24hProps {
  data: number[];
  color?: string;
  height?: number;
  width?: number;
  nowLabel?: string;
}

// V418.28: Reduzierte Höhe für besseres Alignment mit Gauge
const IV_Chart24h: React.FC<IV_Chart24hProps> = ({
  data,
  color = IV_COLORS.active,
  height = 160,
  width = 578,
  nowLabel = 'Now',
}) => {
  if (!data || data.length === 0) return null;

  // V418.53: Feste 48 Slots für 24h (alle 30 Spielminuten ein Sample)
  const TOTAL_SLOTS = 48;

  // Padding für SVG-Inhalt (Grid + Kurve)
  const chartWidth = width - 38 - 8;   // 532
  const chartHeight = height - 15 - 20; // 125 (bei height=160)

  const max = Math.max(...data);
  const min = Math.min(...data);
  const range = max - min || 1;

  // V418.53: Rechts-ausgerichtet — neueste Daten bei "Jetzt"
  // Bei 3 Datenpunkten: dataStartSlot = 45 → Slots 45, 46, 47
  const dataStartSlot = Math.max(0, TOTAL_SLOTS - data.length);

  // Kurven-Punkte (rechts-ausgerichtet)
  const points = data.map((val, i) => {
    const slot = dataStartSlot + i;
    const x = (slot / (TOTAL_SLOTS - 1)) * chartWidth;
    const y = chartHeight - ((val - min) / range) * chartHeight;
    return `${x},${y}`;
  }).join(' ');

  // V418.53: Area-Fill von erstem Datenpunkt bis zum Ende
  const firstX = (dataStartSlot / (TOTAL_SLOTS - 1)) * chartWidth;
  const areaPoints = `${firstX},${chartHeight} ${points} ${chartWidth},${chartHeight}`;

  // Y-Achsen-Werte (5 Stufen: 0%, 25%, 50%, 75%, 100%)
  const yLabels = [1, 0.75, 0.5, 0.25, 0].map(pct => Math.round(min + range * pct));

  // X-Achsen-Labels
  const xLabels = ['-24h', '-18h', '-12h', '-6h', nowLabel];

  // V418.1: Dynamische Präzision basierend auf Range
  const formatY = (val: number): string => {
    if (val >= 1000) {
      let decimals = 1;
      if (range < 50) decimals = 3;
      else if (range < 500) decimals = 2;
      return `${(val / 1000).toFixed(decimals)}k`;
    }
    return val.toString();
  };

  const currentY = chartHeight - ((data[data.length - 1] - min) / range) * chartHeight;
  const currentValue = data[data.length - 1];

  // Grid-Linien Y-Positionen (für SVG)
  const gridYs = [0, 0.25, 0.5, 0.75, 1].map(pct => chartHeight * (1 - pct));
  // Grid-Linien X-Positionen (für SVG)
  const gridXs = [0, 0.25, 0.5, 0.75, 1].map(pct => pct * chartWidth);

  return (
    <IV_ChartWrapper style={{ height: `${height}rem` }}>
      {/* Y-Achse (HTML) */}
      <IV_ChartYAxis>
        {yLabels.map((val, i) => (
          <IV_ChartYLabel key={i}>{formatY(val)}</IV_ChartYLabel>
        ))}
      </IV_ChartYAxis>

      {/* SVG: Nur Grid + Kurve */}
      <IV_ChartSVGWrap>
        <svg
          width="100%"
          height="100%"
          viewBox={`0 0 ${chartWidth} ${chartHeight}`}
          preserveAspectRatio="none"
          style={{ display: 'block' }}
        >
          <defs>
            <linearGradient id="ivChartGrad" x1="0%" y1="0%" x2="0%" y2="100%">
              <stop offset="0%" stopColor={color} stopOpacity="0.25" />
              <stop offset="100%" stopColor={color} stopOpacity="0.02" />
            </linearGradient>
          </defs>

          {/* Horizontale Grid-Linien */}
          {gridYs.map((y, i) => (
            <line
              key={`h-${i}`}
              x1={0}
              y1={y}
              x2={chartWidth}
              y2={y}
              stroke={IV_COLORS.gridLine}
              strokeWidth="1"
              strokeDasharray="4,4"
            />
          ))}

          {/* Vertikale Grid-Linien */}
          {gridXs.map((x, i) => {
            const isNow = i === gridXs.length - 1;
            return (
              <line
                key={`v-${i}`}
                x1={x}
                y1={0}
                x2={x}
                y2={chartHeight}
                stroke={isNow ? color : IV_COLORS.gridLine}
                strokeWidth={isNow ? 2 : 1}
                strokeDasharray={isNow ? '0' : '4,4'}
              />
            );
          })}

          {/* Area Fill */}
          <polygon points={areaPoints} fill="url(#ivChartGrad)" />

          {/* Line */}
          <polyline
            points={points}
            fill="none"
            stroke={color}
            strokeWidth="2"
            strokeLinecap="round"
            strokeLinejoin="round"
          />

          {/* V426: Current value indicator (square — Cohtml distorts circles) */}
          <rect
            x={chartWidth - 4}
            y={currentY - 4}
            width="8"
            height="8"
            fill={color}
            stroke="rgba(0,0,0,0.3)"
            strokeWidth="2"
          />
        </svg>
      </IV_ChartSVGWrap>

      {/* X-Achse (HTML) */}
      <IV_ChartXAxis>
        {xLabels.map((label, i) => (
          <IV_ChartXLabel key={i} $highlight={i === xLabels.length - 1}>
            {label}
          </IV_ChartXLabel>
        ))}
      </IV_ChartXAxis>

      {/* Current Value Label (HTML, über dem Dot) */}
      <div style={{
        position: 'absolute',
        right: '8rem',
        top: `${15 + Math.max(currentY - 18, 0)}rem`,
        color: color,
        fontSize: '10rem',
        fontWeight: '600',
        textAlign: 'center',
      }}>
        {formatY(currentValue)}
      </div>
    </IV_ChartWrapper>
  );
};

// ========================================
// Section / Card primitives
// ========================================

const Section = styled.div`
  padding: ${SP.md};
`;

const SectionTitle = styled.div<{ $color?: string }>`
  font-size: 0.7em;
  font-weight: 600;
  color: ${(p: { $color?: string }) => p.$color || 'rgba(255, 255, 255, 0.4)'};
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  margin-bottom: ${SP.sm};
`;

const Row = styled.div<{ $gap?: string }>`
  display: flex;
  gap: ${(p: { $gap?: string }) => p.$gap || SP.sm};
`;

// ========================================
// KPI Boxes (Overview)
// ========================================

// V400.23: More generous spacing for KPI cards
// V426.92 (A1-1): HINWEIS — KpiRow/KpiBox/KpiValue/KpiLabel sind aktuell TOTER Code
// (nur via `void`-Statement referenziert, nie gerendert). Pattern hier trotzdem Cohtml-korrekt
// gehalten, falls reaktiviert. Kandidat für Löschung in einem separaten Cleanup.
const KpiRow = styled.div`
  display: flex;
  gap: 0; /* V426.92 (A1-1): Cohtml ignoriert gap → Abstand via margin-right auf KpiBox */
  padding: ${SP.md} ${SP.lg};
  margin-bottom: ${SP.md};
`;

// V400.23: Softer KPI boxes with gradient background
const KpiBox = styled.div<{ $accent?: string }>`
  flex: 1;
  /* V426.92 (A1-1): ersetzt das von Cohtml ignorierte gap der KpiRow */
  margin-right: ${SP.md};
  &:last-child { margin-right: 0; }
  // V442.68: Gradient→flat, border-left→uniform (V442.55-Konvention)
  background: rgba(0, 0, 0, 0.2);
  border-radius: 0;
  padding: ${SP.lg} ${SP.xl};
  border: 1rem solid rgba(255, 255, 255, 0.08);
  display: flex;
  flex-direction: column;
  justify-content: center;
  min-height: 76rem;
`;

const KpiValue = styled.div<{ $color?: string }>`
  font-size: 1.6em;
  font-weight: 700;
  color: ${(p: { $color?: string }) => p.$color || OPS_AMBER_LIGHT};
  line-height: 1.1;
`;

const KpiLabel = styled.div`
  font-size: 0.65em;
  color: rgba(255, 255, 255, 0.45);
  text-transform: uppercase;
  letter-spacing: 0.3rem;
`;

// ========================================
// Horizontal Bar (Vehicle Distribution)
// ========================================

const DistRow = styled.div`
  display: flex;
  align-items: center;
  gap: ${SP.sm};
  padding: 3rem 0;
`;

const DistLabel = styled.div`
  width: 80rem;
  font-size: 0.75em;
  color: rgba(255, 255, 255, 0.6);
  text-align: right;
  flex-shrink: 0;
`;

const DistBarOuter = styled.div`
  flex: 1;
  height: 12rem;
  background: rgba(0, 0, 0, 0.25);
  border-radius: 3rem;
  overflow: hidden;
  position: relative;
`;

const DistBarFill = styled.div<{ $pct: number; $color: string }>`
  position: absolute;
  left: 0;
  top: 0;
  height: 100%;
  width: ${(p: { $pct: number }) => Math.min(100, Math.max(1, p.$pct))}%;
  background: ${(p: { $color: string }) => p.$color};
  border-radius: 3rem;
`;

const DistValue = styled.div`
  width: 70rem;
  font-size: 0.75em;
  font-weight: 600;
  color: var(--textColor);
  text-align: right;
  flex-shrink: 0;
`;

const DistPct = styled.div`
  width: 36rem;
  font-size: 0.7em;
  color: rgba(255, 255, 255, 0.4);
  text-align: right;
  flex-shrink: 0;
`;

// ========================================
// Trend Badge
// ========================================

const TrendBadge = styled.span<{ $dir: TrendDir }>`
  font-size: 0.7em;
  font-weight: 600;
  padding: 1rem 5rem;
  border-radius: 0;
  color: ${(p: { $dir: TrendDir }) => getTrendColor(p.$dir)};
  background: ${(p: { $dir: TrendDir }) => {
    if (p.$dir === 'up') return 'rgba(34, 197, 94, 0.12)';
    if (p.$dir === 'down') return 'rgba(239, 68, 68, 0.12)';
    return 'rgba(107, 114, 128, 0.12)';
  }};
`;

// ========================================
// Transit Lines (Compact)
// ========================================

// V443.19: gap entfernt (Cohtml). Kinder haben flex:1, Abstand via Padding.
const StatsRow = styled.div`
  display: flex;
  padding: ${SP.xs} ${SP.md};
  background: rgba(0, 0, 0, 0.12);
`;

const MiniStat = styled.div`
  flex: 1;
  text-align: center;
  padding: ${SP.xs};
`;

const MiniStatVal = styled.div<{ $color?: string }>`
  font-size: 1.1em;
  font-weight: 700;
  color: ${(p: { $color?: string }) => p.$color || OPS_AMBER_LIGHT};
`;

const MiniStatLbl = styled.div`
  font-size: 0.6em;
  color: rgba(255, 255, 255, 0.4);
  text-transform: uppercase;
`;

// V400.23: Taller list for better overview
const LineListWrapper = styled.div`
  display: flex;
  flex-direction: column;
  max-height: 520rem;
  margin-top: ${SP.sm};
`;

// V400.23: More breathing room between line items
// V443.19 (P3): gap entfernt (Cohtml ignoriert gap → Items klebten).
// Abstand via margin-bottom auf LineItem (last-child-Regel existiert dort).
const LineList = styled.div`
  display: flex;
  flex-direction: column;
  padding: ${SP.md} ${SP.lg};
  flex: 1;
  overflow-y: auto;
`;

// V400.28: Header aligned mit LineList padding + LineItem border
// LineList hat padding: 12rem 16rem (SP.md SP.lg)
// LineItem hat border-left: 3rem
// LineRow hat padding: 12rem 18rem
// Also: Header margin horizontal = LineList padding = 16rem
// Header padding-left = LineRow padding (18rem) + LineItem border-left (3rem) = 21rem
const LineListHeader = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 10rem 18rem 10rem 21rem;
  margin: 0 ${SP.lg};  /* 16rem horizontal = LineList padding */
  background: linear-gradient(90deg, rgba(0, 0, 0, 0.5), rgba(0, 0, 0, 0.35));
  border-radius: 0;
  border-bottom: 1rem solid rgba(255, 255, 255, 0.1);
  flex-shrink: 0;
`;
// V400.30: Header cell - OHNE negative Margins, sauberes Layout
const HeaderCell = styled.div<{ $width: number; $align?: string; $divider?: boolean; $sortable?: boolean; $active?: boolean }>`
  width: ${(p) => p.$width}rem;
  flex-shrink: 0;
  padding-right: ${(p) => p.$divider ? '12rem' : '0'};
  margin-right: ${(p) => p.$divider ? '12rem' : '0'};
  border-right: ${(p) => p.$divider ? '1rem solid rgba(255, 255, 255, 0.12)' : 'none'};
  cursor: ${(p) => p.$sortable ? 'pointer' : 'default'};
  display: flex;
  align-items: center;
  justify-content: ${(p) => p.$align === 'center' ? 'center' : 'flex-start'};
  font-size: 10rem;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  color: ${(p) => p.$active ? OPS_AMBER_LIGHT : 'rgba(255, 255, 255, 0.5)'};
  &:hover {
    color: ${(p) => p.$sortable ? 'rgba(255, 255, 255, 0.8)' : 'rgba(255, 255, 255, 0.5)'};
  }
`;
// V443.18: Sort Icon (TTE-eigen, Fable R2 — Drop-in mit active/asc Props)
// V443.19: marginRight ersetzt gap:5rem auf HeaderCell (Cohtml-gap-Fix)
const SortIcon = ({ active, asc }: { active?: boolean; asc?: boolean }) => (
  <svg width="12" height="12" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0, marginRight: '5rem' }}>
    {active ? (
      asc
        ? <path d="M4.6 11.4 L9 6.8 L13.4 11.4" stroke={OPS_AMBER} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" />
        : <path d="M4.6 6.8 L9 11.4 L13.4 6.8" stroke={OPS_AMBER} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" />
    ) : (
      <>
        <path d="M5.4 7.6 L9 4.2 L12.6 7.6" stroke="rgba(255,255,255,0.35)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
        <path d="M5.4 10.4 L9 13.8 L12.6 10.4" stroke="rgba(255,255,255,0.35)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
      </>
    )}
  </svg>
);

// V413.18: Kein cursor/hover hier - nur auf LineRow (damit Details nicht klickbar sind)
// V443.19 (P4/R1): "Mehr laden"-Button nach IO-Vorbild (mit Hover-Effekt).
// Statisches styled-component = 1 Klasse, kein CSS-Leak-Risiko.
const LoadMoreRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: center;
  padding: 10rem 18rem;
  margin-top: ${SP.xs};
  cursor: pointer;
  background: linear-gradient(90deg, rgba(0, 0, 0, 0.3), rgba(0, 0, 0, 0.2));
  border: 1rem solid rgba(255, 255, 255, 0.08);
  font-size: 11rem;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  color: ${OPS_AMBER_LIGHT};
  flex-shrink: 0;
  &:hover {
    background: rgba(255, 255, 255, 0.06);
    color: #ffffff;
  }
`;

// V443.19: gap auf LineList entfernt (Cohtml ignorierte es → Cards klebten, das war GEWOLLT).
// KEIN margin-bottom — Cards kleben intentionell aneinander (Jens-Direktive [C]).
const LineItem = styled.div<{ $borderColor?: string }>`
  background: linear-gradient(90deg, rgba(0, 0, 0, 0.3), rgba(0, 0, 0, 0.2));
  border-radius: 0;
  border: 1rem solid rgba(255, 255, 255, 0.04);
  border-left: 3rem solid ${(p: { $borderColor?: string }) => p.$borderColor || OPS_AMBER};
  border-top: 3rem solid ${(p: { $borderColor?: string }) => p.$borderColor || OPS_AMBER};
  &:last-child {
    border-bottom: none;
  }
`;

// V413.18: Hover/Cursor hier statt auf LineItem (damit nur Header klickbar ist)
const LineRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  gap: 0;
  padding: 12rem 18rem;
  cursor: pointer;
  &:hover {
    background: rgba(255, 255, 255, 0.04);
  }
`;

type BadgeShape = 'rect' | 'rounded' | 'pill';
const LineBadge = styled.div<{ $color: string; $shape: BadgeShape; $len: number }>`
  width: 28rem;
  height: 28rem;
  min-width: 28rem;
  min-height: 28rem;
  margin-right: ${SP.sm};
  padding: 0;
  display: flex;
  align-items: center;
  justify-content: center;
  overflow: hidden;
  white-space: nowrap;
  font-size: ${(p) => {
    if (p.$len <= 1) return '0.95em';
    if (p.$len === 2) return '0.8em';
    if (p.$len === 3) return '0.65em';
    return '0.55em';
  }};
  font-weight: 700;
  color: white;
  text-shadow: 0 1rem 2rem rgba(0, 0, 0, 0.5);
  flex-shrink: 0;
  background: ${(p: { $color: string }) => p.$color};
  border-radius: ${(p: { $shape: BadgeShape }) => {
    switch (p.$shape) {
      case 'pill': return '50%';
      case 'rounded': return '0';
      default: return '0';
    }
  }};
`;

// V399.14: LineName removed — replaced by NameFieldText in grid layout

// ========================================
// V399.14: Inline Edit Components (refactored)
// ========================================

// V443.18: Stift (TTE-eigen, Fable R2 — ersetzt Bootstrap-Pencil)
const PencilIcon = () => (
  <svg width="100%" height="100%" viewBox="0 0 18 18" fill="none">
    <path d="M3 15 L3.4 12.3 L11.9 3.8 L14.2 6.1 L5.7 14.6 L3 15 Z" stroke="rgba(255,255,255,0.7)" strokeWidth="1.3" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M4.5 11.4 L6.6 13.5" stroke="rgba(255,255,255,0.7)" strokeWidth="1.1" strokeLinecap="round" />
  </svg>
);

// V443.18: Fahrplan — Uhr + Zeilen (TTE-eigen, Fable R2)
const TimetableIcon = ({ color = 'currentColor' }: { color?: string }) => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <circle cx="7.2" cy="9.8" r="5.4" stroke={color} strokeWidth="1.4" />
    <path d="M7.2 7 L7.2 9.8 L9.3 11.1" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <path d="M13.6 3.6 L16.1 3.6 M13.6 6.2 L16.1 6.2 M13.6 8.8 L16.1 8.8" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V443.18: Depot — Halle mit Giebeldach + 2 Tore (TTE-eigen, Fable R2)
const DepotIcon = ({ color = 'currentColor' }: { color?: string }) => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <path d="M2.4 7.3 L9 3.1 L15.6 7.3 L15.6 14.8 L2.4 14.8 Z" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <rect x="5.2" y="10.6" width="2.7" height="4.2" fill={color} />
    <rect x="10.1" y="10.6" width="2.7" height="4.2" fill={color} />
  </svg>
);

// V443.18: Tag/Label — eckig mit Öse (TTE-eigen, Fable R2)
const TagIcon = () => (
  <svg width="100%" height="100%" viewBox="0 0 18 18" fill="none">
    <path d="M2.8 2.8 L9.3 2.8 L15.5 9 L9.4 15.1 L3.2 8.9 L2.8 2.8 Z" stroke="rgba(255,255,255,0.5)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5.9" cy="5.9" r="1.15" stroke="rgba(255,255,255,0.5)" strokeWidth="1.2" />
  </svg>
);

// ========================================
// V418.97: Overview Tab Icons
// ========================================

// V443.15 B: Einheitliches GW-Icon (Welle + 3 Punkte, 18er-viewBox-Familie).
// Ersetzt die alte reine Sinuswelle mit falschem Gruen (#4ade80).
const OV_GreenWaveIcon = ({ color = 'rgba(50, 180, 110, 1)' }: { color?: string }) => (
  <svg width="24" height="24" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
    <path d="M2 9 C 4.4 4.4, 6.6 4.4, 9 9 C 11.4 13.6, 13.6 13.6, 16 9"
      stroke={color} strokeWidth="1.5" strokeLinecap="round" fill="none" />
    <circle cx="2" cy="9" r="1.5" fill={color} />
    <circle cx="9" cy="9" r="1.5" fill={color} />
    <circle cx="16" cy="9" r="1.5" fill={color} />
  </svg>
);

// Depot Zone Icon — Depot-Haus (größer als bestehendes DepotIcon)
const OV_DepotZoneIcon = ({ color = '#fbbf24' }: { color?: string }) => (
  <svg width="24" height="24" viewBox="0 0 16 16" fill="none">
    <path d="M2 6l6-4 6 4v8H2V6z" stroke={color} strokeWidth="1.5" fill="none"/>
    <rect x="5" y="10" width="2.5" height="4" fill={color}/>
    <rect x="8.5" y="10" width="2.5" height="4" fill={color}/>
  </svg>
);

// Traffic Control Zone Icon — Schild mit Plus
const OV_TrafficControlIcon = ({ color = '#6b7280' }: { color?: string }) => (
  <svg width="24" height="24" viewBox="0 0 24 24" fill="none">
    <path
       d="M12 3L4 7v6c0 5.5 3.4 10.3 8 12 4.6-1.7 8-6.5 8-12V7l-8-4z"
       stroke={color}
       strokeWidth="1.5"
       fill="none"
    />
    <path d="M9 12h6M12 9v6" stroke={color} strokeWidth="1.5" strokeLinecap="round"/>
  </svg>
);

// V419.14: Intersection Icon — 4-Wege-Kreuzung von oben
const OV_IntersectionIcon = ({ color = '#a78bfa' }: { color?: string }) => (
  <svg width="24" height="24" viewBox="0 0 24 24" fill="none">
    <path d="M12 2v6M12 16v6M2 12h6M16 12h6" stroke={color} strokeWidth="2.5" strokeLinecap="round"/>
    <rect x="9" y="9" width="6" height="6" fill={color} opacity="0.3"/>
  </svg>
);

// TTE Logo Icon (Ampel)
// V443.18: TTE Logo — Ampel mit Mast+Fuss, echte TTE-Farben (Bestand tte-icon.svg vereinfacht)
const OV_TTELogoIcon = () => (
  <svg width="18" height="18" viewBox="0 0 18 18" fill="none">
    <rect x="6" y="1.5" width="6" height="11" stroke="rgba(255,255,255,0.65)" strokeWidth="1.3" />
    <path d="M9 12.5v3.5M6.5 16h5" stroke="rgba(255,255,255,0.65)" strokeWidth="1.3" strokeLinecap="round" />
    <circle cx="9" cy="4" r="1.25" fill="#EF4444" />
    <circle cx="9" cy="7" r="1.25" fill="#F59E0B" />
    <circle cx="9" cy="10" r="1.25" fill="#22C55E" />
  </svg>
);

// V443.18: OV-Icons — Wrapper um die neuen TTE-Icons (vermeidet SVG-Duplikation)
const OV_BusIcon24 = ({ color = 'rgba(100,152,220,1)' }: { color?: string }) => <BusIcon color={color} size={24} />;
// V443.18: OV_CarIcon24 nutzt IvCarIcon inline mit size 24 (IvCarIcon hat keinen size-Prop)
const OV_CarIcon24 = ({ color = '#a78bfa' }: { color?: string }) => (
  <svg width="24" height="24" viewBox="0 0 18 18" fill="none">
    <path d="M2.2 12.4 L2.2 10.6 C2.2 9.9 2.7 9.3 3.4 9.2 L5.6 8.9 L7.3 6.7 C7.6 6.3 8.1 6.1 8.6 6.1 L11 6.1 C11.5 6.1 12 6.3 12.3 6.7 L14 8.9 L15 9.2 C15.5 9.4 15.8 9.8 15.8 10.3 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="5.3" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <circle cx="12.7" cy="12.4" r="1.6" stroke={color} strokeWidth="1.3" />
    <path d="M6.9 12.4 L11.1 12.4" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
  </svg>
);

// V443.18: Ampel fuer Verkehrsfluss-Gauge — jetzt Fable R2 (18x18)
const OV_TrafficLightIcon = ({ color = '#fbbf24' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <rect x="6" y="1.5" width="6" height="11" stroke={color} strokeWidth="1.3" />
    <path d="M9 12.5v3.5M6.5 16h5" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
    <circle cx="9" cy="4" r="1.25" fill="#EF4444" />
    <circle cx="9" cy="7" r="1.25" fill="#F59E0B" />
    <circle cx="9" cy="10" r="1.25" fill="#22C55E" />
  </svg>
);

// V443.18: Strasse — perspektivisch (Fable R2)
const OV_RoadIcon = ({ color = '#8b9099' }: { color?: string }) => (
  <svg width="28" height="28" viewBox="0 0 18 18" fill="none">
    <path d="M3.2 15.6 L7.5 2.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" />
    <path d="M14.8 15.6 L10.5 2.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" />
    <path d="M9 13.6 L9 11.8" stroke={color} strokeWidth="1.5" strokeLinecap="round" />
    <path d="M9 9.6 L9 8.2" stroke={color} strokeWidth="1.3" strokeLinecap="round" />
    <path d="M9 6.2 L9 5.2" stroke={color} strokeWidth="1.1" strokeLinecap="round" />
  </svg>
);

// V443.18: Tachometer (Fable R2 TteIconGauge)
const OV_AvgIcon = ({ color = 'rgba(255,255,255,0.5)' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 18 18" fill="none">
    <path d="M2.4 12.5 A6.6 6.6 0 0 1 15.6 12.5" stroke={color} strokeWidth="1.4" strokeLinecap="round" />
    <path d="M4.5 12.5 L4.5 12" stroke={color} strokeWidth="1.0" strokeLinecap="round" opacity="0.5" />
    <path d="M13.5 12.5 L13.5 12" stroke={color} strokeWidth="1.0" strokeLinecap="round" opacity="0.5" />
    <path d="M9 5.9 L9 6.4" stroke={color} strokeWidth="1.0" strokeLinecap="round" opacity="0.5" />
    <path d="M9 12.5 L11.4 8.2" stroke={color} strokeWidth="1.4" strokeLinecap="round" />
    <circle cx="9" cy="12.5" r="1" fill={color} />
  </svg>
);

// V443.18: Cargo — Trailer (Fable R2, ersetzt AI-Package)
// V443.18: OV_PackageIcon zeigt Cargo-Trailer bei 20px (IvCargoIcon Standardgroesse = OK fuer 20px Kontext)
const OV_PackageIcon = ({ color = '#f97316' }: { color?: string }) => <IvCargoIcon color={color} />;

// V443.18: Fahrzeug 16px — inline mit width=16 (IvTruckIcon hat keinen size-Prop)
const OV_VehicleIcon16 = ({ color = '#e8e8e8' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 18 18" fill="none">
    <rect x="2" y="5.2" width="9" height="5.2" stroke={color} strokeWidth="1.4" />
    <path d="M4.9 6.4 L4.9 9.1 M7.9 6.4 L7.9 9.1" stroke={color} strokeWidth="1.1" strokeLinecap="round" opacity="0.4" />
    <path d="M12.9 12.4 L12.9 6.7 C12.9 6.2 13.3 5.8 13.8 5.8 L14.9 5.8 C15.4 5.8 15.8 6.2 15.8 6.7 L15.8 12.4" stroke={color} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
    <circle cx="3.3" cy="12.4" r="1.25" stroke={color} strokeWidth="1.2" />
    <circle cx="7.1" cy="12.4" r="1.25" stroke={color} strokeWidth="1.2" />
    <circle cx="13.9" cy="12.4" r="1.25" stroke={color} strokeWidth="1.2" />
  </svg>
);
const OV_BusIcon16 = ({ color = '#e8e8e8' }: { color?: string }) => <BusIcon color={color} size={16} />;

// V443.18: Chart-Balken (Fable R2 TteIconChart)
const OV_ChartIcon16 = ({ color = '#fbbf24' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 18 18" fill="none">
    <path d="M2.5 15.5 L2.5 2.5" stroke={color} strokeWidth="1.3" strokeLinecap="round" opacity="0.45" />
    <path d="M2.5 15.5 L15.5 15.5" stroke={color} strokeWidth="1.3" strokeLinecap="round" opacity="0.45" />
    <rect x="4.5" y="10" width="2.2" height="5" stroke={color} strokeWidth="1.1" />
    <rect x="8" y="6" width="2.2" height="9" stroke={color} strokeWidth="1.1" />
    <rect x="11.5" y="8.5" width="2.2" height="6.5" stroke={color} strokeWidth="1.1" />
  </svg>
);

// V443.18→V443.23: Mini OEPNV Icons fuer Uebersicht-Kacheln (24->28px)
const OV_MiniBusIcon = ({ color = 'rgba(100,152,220,1)' }: { color?: string }) => <BusIcon color={color} size={28} />;
const OV_MiniTramIcon = ({ color = 'rgba(100,152,220,1)' }: { color?: string }) => <TramIcon color={color} size={28} />;
const OV_MiniMetroIcon = ({ color = 'rgba(100,152,220,1)' }: { color?: string }) => <MetroIcon color={color} size={28} />;
const OV_MiniTrainIcon = ({ color = 'rgba(100,152,220,1)' }: { color?: string }) => <TrainIcon color={color} size={28} />;

// V413.7: Icon Container für Header (konsistent mit FeatureIcon/BadgeEditIcon Pattern)
const HeaderTagIcon = styled.span`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 12rem;
  height: 12rem;
`;

// V400.24: Uses COL.badge for consistent column width
const BadgeFieldContainer = styled.div`
  display: flex;
  align-items: center;
  width: ${COL.badge}rem;
  flex-shrink: 0;
`;

// V443.19: marginLeft ersetzt gap:4rem auf BadgeFieldContainer (Cohtml-gap-Fix)
const BadgeEditIcon = styled.span`
  width: 16rem;
  height: 16rem;
  display: flex;
  align-items: center;
  justify-content: center;
  margin-left: 4rem;
  cursor: pointer;
  opacity: 0.3;
  color: rgba(255, 255, 255, 0.5);
  border-radius: 0;
  &:hover {
    opacity: 1;
    color: ${OPS_AMBER};
    background: rgba(255, 255, 255, 0.1);
  }
`;

// V400.25: Name field with right divider
const NameFieldContainer = styled.div`
  display: flex;
  align-items: center;
  background: rgba(0, 0, 0, 0.25);
  border-radius: 0;
  padding: 6rem 8rem;
  width: ${COL.name}rem;
  flex-shrink: 0;
  height: 28rem;
  position: relative;
  overflow: hidden;
  padding-right: 12rem;
  margin-right: 12rem;
  border-right: 1rem solid rgba(255, 255, 255, 0.06);
`;

const NameFieldText = styled.div`
  font-weight: 500;
  font-size: 0.8em;
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  flex: 1;
  min-width: 0;
`;

const NameFieldEditIcon = styled.span`
  width: 16rem;
  height: 16rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  opacity: 0.3;
  color: rgba(255, 255, 255, 0.5);
  border-radius: 0;
  flex-shrink: 0;
  &:hover {
    opacity: 1;
    color: ${OPS_AMBER};
    background: rgba(255, 255, 255, 0.1);
  }
`;

const InlineInput = styled.input`
  background: rgba(0, 0, 0, 0.5);
  border: 1rem solid ${OPS_AMBER};
  border-radius: 0;
  color: white;
  padding: 4rem 8rem;
  font-size: 12rem;
  font-family: Arial, sans-serif;
  outline: none;
`;

const BadgeInput = styled(InlineInput)`
  width: 36rem;
  text-align: center;
  padding: 4rem;
  font-weight: 700;
`;

// V400.24: Match NameFieldContainer width (COL.name)
const NameInput = styled.input`
  width: ${COL.name}rem;
  background: rgba(0, 0, 0, 0.5);
  border: 1rem solid ${OPS_AMBER};
  border-radius: 0;
  color: white;
  padding: 4rem 8rem;
  font-size: 0.8em;
  font-family: Arial, sans-serif;
  font-weight: 500;
  outline: none;
  height: 28rem;
`;

// V400.25: Value cell with optional right border as divider
const ValueCell = styled.div<{ $width: number; $color?: string; $divider?: boolean }>`
  width: ${(p) => p.$width}rem;
  flex-shrink: 0;
  text-align: center;
  font-size: 12rem;
  font-weight: 600;
  color: ${(p) => p.$color || 'var(--textColor)'};
  padding-right: ${(p) => p.$divider ? '12rem' : '0'};
  margin-right: ${(p) => p.$divider ? '12rem' : '0'};
  border-right: ${(p) => p.$divider ? '1rem solid rgba(255, 255, 255, 0.06)' : 'none'};
`;

// V399.21: LineStats, LineStat, LineStatV, LineStatL removed — replaced by ValueCell

// V400.25: Occupancy with left padding for spacing from divider
// V443.19: gap entfernt (Cohtml). OccLabel hat genug min-width + padding-left.
const OccWrap = styled.div`
  display: flex;
  align-items: center;
  width: ${COL.occupancy}rem;
  flex-shrink: 0;
  padding-left: 8rem;
`;

const OccBarOuter = styled.div`
  flex: 1;
  height: 14rem;
  background: rgba(0, 0, 0, 0.35);
  border-radius: 7rem;
  overflow: hidden;
  position: relative;
  border: 1rem solid rgba(255, 255, 255, 0.06);
`;

// V443.19 (P2-Leak-Fix): OccBarFill als Funktionskomponente mit inline-style.
// $pct kam F1-gerundet vom Backend (~1001 moegliche Werte) — jeder mit eigenem
// Gradient+box-shadow als styled-Klasse. Jetzt: width inline, Gradient/Shadow
// als 5-Stufen-Lookup (nur 5 moegliche Kombinationen, kein Wachstum).
const OCC_STYLES: Array<{ bg: string; shadow: string }> = [
  { bg: 'linear-gradient(90deg, #22C55E, #4ADE80)', shadow: '0 0 6rem rgba(34, 197, 94, 0.5)' },
  { bg: 'linear-gradient(90deg, #84CC16, #A3E635)', shadow: '0 0 6rem rgba(132, 204, 22, 0.5)' },
  { bg: 'linear-gradient(90deg, #EAB308, #FACC15)', shadow: '0 0 6rem rgba(234, 179, 8, 0.5)' },
  { bg: 'linear-gradient(90deg, #F97316, #FB923C)', shadow: '0 0 6rem rgba(249, 115, 22, 0.5)' },
  { bg: 'linear-gradient(90deg, #DC2626, #EF4444)', shadow: '0 0 8rem rgba(220, 38, 38, 0.6)' },
];
const OccBarFill = ({ $pct }: { $pct: number }) => {
  const clamped = Math.min(100, Math.max(0, $pct));
  const tier = clamped <= 20 ? 0 : clamped <= 40 ? 1 : clamped <= 60 ? 2 : clamped <= 80 ? 3 : 4;
  return (
    <div style={{
      position: 'absolute', left: 0, top: 0, height: '100%',
      width: `${clamped}%`,
      borderRadius: '7rem',
      background: OCC_STYLES[tier].bg,
      boxShadow: OCC_STYLES[tier].shadow,
    }} />
  );
};

// V443.19: marginLeft ersetzt gap:8rem auf OccWrap (Cohtml-gap-Fix)
const OccLabel = styled.span<{ $pct: number }>`
  font-size: 0.8em;
  font-weight: 600;
  min-width: 36rem;
  margin-left: 8rem;
  text-align: right;
  color: ${(p: { $pct: number }) => {
    const pct = p.$pct;
    if (pct <= 30) return 'rgba(255, 255, 255, 0.7)';
    if (pct <= 70) return '#EAB308';
    return '#DC2626';
  }};
`;

// V400.22: Improved expand icon with hover effect
const ExpandIcon = styled.span`
  font-size: 0.75em;
  color: rgba(255, 255, 255, 0.4);
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  border-radius: 0;
  background: rgba(255, 255, 255, 0.05);
  cursor: pointer;
  flex-shrink: 0;

  &:hover {
    background: rgba(255, 255, 255, 0.1);
    color: rgba(255, 255, 255, 0.7);
  }
`;

// V413.18: Hellerer Hintergrund (nicht mehr "void") - wie CS2 Panels
// V426.42: Padding komprimiert (IO-Convention: SP.xl→SP.md)
const LineDetails = styled.div`
  padding: ${SP.md};
  background: linear-gradient(180deg, rgba(30, 40, 55, 0.6), rgba(25, 35, 50, 0.5));
  border-top: 1rem solid rgba(255, 255, 255, 0.08);
  margin-top: ${SP.xs};
`;

// V426.42: Margins komprimiert (weniger Abstand zum Chart darüber)
const ToolCardsGrid = styled.div`
  display: flex;
  flex-direction: column;
  margin-top: ${SP.sm};
  padding-top: ${SP.sm};
  border-top: 1rem solid rgba(255, 255, 255, 0.06);
`;

// V413.13: Row für 2 Cards nebeneinander
const ToolCardsRow = styled.div`
  display: flex;
  flex-direction: row;
  margin-bottom: 8rem;
  &:last-child {
    margin-bottom: 0;
  }
`;

// V413.17: flex: 1 1 0 für gleiche Breite unabhängig vom Content
const ToolCard = styled.div<{ $disabled?: boolean; $active?: boolean }>`
  flex: 1 1 0;
  min-width: 0;
  height: 70rem;
  padding: 10rem 12rem;
  margin-right: 8rem;
  // V442.68: Gradients→flat (V442.55-Konvention), Teal milchig
  background: ${p => {
    if (p.$disabled) return 'rgba(30, 35, 45, 0.6)';
    if (p.$active) return 'rgba(75, 180, 175, 0.15)';
    return 'rgba(40, 50, 65, 0.8)';
  }};
  border: 1rem solid ${p => {
    if (p.$disabled) return 'rgba(255, 255, 255, 0.04)';
    if (p.$active) return 'rgba(110, 200, 195, 0.5)';
    return 'rgba(255, 255, 255, 0.12)';
  }};
  cursor: ${p => p.$disabled ? 'default' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.5 : 1};
  display: flex;
  flex-direction: column;
  transition: background 0.2s, border-color 0.2s;
  &:last-child {
    margin-right: 0;
  }
  &:hover {
    background: ${p => {
      if (p.$disabled) return 'rgba(30, 35, 45, 0.6)';
      if (p.$active) return 'rgba(75, 180, 175, 0.2)';
      return 'rgba(50, 58, 72, 0.9)';
    }};
    border-color: ${p => {
      if (p.$disabled) return 'rgba(255, 255, 255, 0.04)';
      if (p.$active) return 'rgba(110, 200, 195, 0.7)';
      return 'rgba(255, 255, 255, 0.25)';
    }};
  }
`;

// V413.16: Mehr Spacing für bessere visuelle Balance
const ToolCardHeader = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  margin-bottom: 8rem;
`;

// V413.16: Icon-Container mit subtlem Hintergrund
const ToolCardIcon = styled.span`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 22rem;
  height: 22rem;
  margin-right: 8rem;
  flex-shrink: 0;
  background: rgba(75, 180, 175, 0.1);
`;

// V413.16: Größere, lesbarere Schrift
const ToolCardTitle = styled.span<{ $disabled?: boolean }>`
  font-size: 11rem;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.4rem;
  color: ${p => p.$disabled ? 'rgba(255, 255, 255, 0.35)' : 'rgba(255, 255, 255, 0.95)'};
`;

// V413.13: Card Body (Toggle + Status + Arrow)
const ToolCardBody = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
`;

// V413.16: Lebendiger Toggle mit Border
const ToolToggle = styled.div<{ $on?: boolean; $disabled?: boolean }>`
  position: relative;
  width: 36rem;
  height: 20rem;
  margin-right: 10rem;
  background: ${p => {
    if (p.$disabled) return 'rgba(255, 255, 255, 0.06)';
    return p.$on ? 'rgba(75, 180, 175, 0.6)' : 'rgba(0, 0, 0, 0.3)';
  }};
  border: 1rem solid ${p => {
    if (p.$disabled) return 'rgba(255, 255, 255, 0.06)';
    return p.$on ? 'rgba(110, 200, 195, 0.8)' : 'rgba(255, 255, 255, 0.15)';
  }};
  cursor: ${p => p.$disabled ? 'default' : 'pointer'};
  flex-shrink: 0;
  transition: background 0.2s, border-color 0.2s;
`;

// V413.16: Angepasst für Border (top: 3rem statt 4rem)
const ToolToggleKnob = styled.div<{ $on?: boolean; $disabled?: boolean }>`
  position: absolute;
  top: 3rem;
  left: ${p => p.$on && !p.$disabled ? '19rem' : '3rem'};
  width: 12rem;
  height: 12rem;
  background: ${p => {
    if (p.$disabled) return 'rgba(255, 255, 255, 0.25)';
    return p.$on ? '#ffffff' : 'rgba(255, 255, 255, 0.8)';
  }};
  transition: left 0.2s, background 0.2s;
`;

// V413.16: Lebendiger Badge mit Border
const ToolStatusBadge = styled.span<{ $type?: 'active' | 'disabled' | 'soon' }>`
  flex: 1;
  font-size: 9rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  padding: 4rem 10rem;
  // V442.68: Teal milchig, Amber gedeckter
  background: ${p => {
    if (p.$type === 'active') return 'rgba(75, 180, 175, 0.15)';
    if (p.$type === 'soon') return 'rgba(240, 168, 60, 0.12)';
    return 'rgba(0, 0, 0, 0.2)';
  }};
  border: 1rem solid ${p => {
    if (p.$type === 'active') return 'rgba(110, 200, 195, 0.4)';
    if (p.$type === 'soon') return 'rgba(240, 168, 60, 0.35)';
    return 'rgba(255, 255, 255, 0.08)';
  }};
  color: ${p => {
    if (p.$type === 'active') return 'rgba(140, 215, 210, 1)';
    if (p.$type === 'soon') return 'rgba(245, 195, 120, 1)';
    return 'rgba(255, 255, 255, 0.45)';
  }};
  text-align: center;
`;

// V413.16: Arrow mit Hintergrund
const ToolArrowButton = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 22rem;
  height: 22rem;
  margin-left: 8rem;
  font-size: 12rem;
  color: rgba(255, 255, 255, 0.7);
  background: rgba(75, 180, 175, 0.15);
  border: 1rem solid rgba(110, 200, 195, 0.3);
  flex-shrink: 0;
`;

// V413.16: Subtilere Placeholder-Striche
const PlaceholderLines = styled.div`
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  flex: 1;
`;

const PlaceholderLine = styled.div`
  width: 45rem;
  height: 2rem;
  background: rgba(255, 255, 255, 0.08);
  margin-bottom: 5rem;
  &:last-child {
    margin-bottom: 0;
    width: 30rem;
  }
`;



// V400.23: Chart container with gradient background
// V426.42: Padding + Margin komprimiert (IO-Convention)
const ChartContainer = styled.div`
  background: linear-gradient(180deg, rgba(0, 0, 0, 0.2), rgba(0, 0, 0, 0.1));
  border-radius: 0;
  padding: ${SP.lg};
  margin-top: ${SP.sm};
  border: 1rem solid rgba(255, 255, 255, 0.06);
`;

// V400.23: Softer stats row with gradient
// V426.42: margin-bottom komprimiert (IO-Convention: SP.md→SP.sm)
const DetailStatsRow = styled.div`
  display: flex;
  align-items: stretch;
  background: linear-gradient(135deg, rgba(255, 255, 255, 0.06), rgba(255, 255, 255, 0.03));
  border-radius: 0;
  border: 1rem solid rgba(255, 255, 255, 0.06);
  overflow: hidden;
  margin-bottom: ${SP.sm};
`;

const DetailStatCell = styled.div<{ $isLast?: boolean }>`
  flex: 1;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: ${SP.sm} ${SP.xs};
  text-align: center;
  border-right: ${(p: { $isLast?: boolean }) => p.$isLast ? 'none' : '1rem solid rgba(255, 255, 255, 0.08)'};
`;

// V426.44: IO-Convention (1.1em, 2rem margin) + nowrap für % Symbol
const DetailStatValue = styled.div<{ $color?: string }>`
  font-size: 1.1em;
  font-weight: 700;
  white-space: nowrap;
  color: ${(p: { $color?: string }) => p.$color || OPS_AMBER_LIGHT};
  margin-bottom: 2rem;
`;

const DetailStatLabel = styled.div`
  font-size: 0.55em;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.3rem;
`;

// Empty state
const EmptyState = styled.div`
  text-align: center;
  padding: 32rem 16rem;
  color: var(--textColorDim);
  font-size: 0.85em;
`;

// ========================================
// Individual Tab: Distribution + Legend
// ========================================

const DistSection = styled.div`
  padding: ${SP.md};
  background: rgba(0, 0, 0, 0.1);
  border-radius: 0;
  margin: 0 ${SP.md} ${SP.sm} ${SP.md};
`;

// V418.1: Explizite Breite + align-items: center für Service Cards Zentrierung
const ServiceSection = styled.div`
  display: flex;
  flex-direction: column;
  align-items: center;
  width: 906rem;
  padding: ${SP.md};
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  margin: 0 ${SP.md} ${SP.md} ${SP.md};
`;

// V417: ServiceSectionTitle entfernt — ersetzt durch IV_SectionHeader + IV_SectionTitle

// V418.4: ServiceSectionTotalBar entfernt — redundant mit Service Header Stats

// ========================================
// Chart: Area Chart with gradient fill
// ========================================

const ChartWrap = styled.div`
  margin: 0 ${SP.md} ${SP.md} ${SP.md};
  background: rgba(0, 0, 0, 0.15);
  border-radius: 0;
  padding: ${SP.md};
`;

// ========================================
// V399.6: Chart styled components — Clean rewrite following TrafficHistoryChart pattern
// ========================================

// V400.25: MiniBarWrapper with optional right divider
const MiniBarWrapper = styled.div<{ $divider?: boolean }>`
  position: relative;
  width: ${COL.paxChart}rem;
  flex-shrink: 0;
  height: 40rem;
  display: flex;
  flex-direction: row;
  background: rgba(0, 0, 0, 0.25);
  border-radius: 0;
  padding: 0;
  border: 1rem solid rgba(255, 255, 255, 0.08);
  margin-right: ${(p) => p.$divider ? '12rem' : '0'};
  border-right: ${(p) => p.$divider ? '1rem solid rgba(255, 255, 255, 0.06)' : '1rem solid rgba(255, 255, 255, 0.08)'};
`;

// V399.16: Empty state for mini chart
const MiniBarEmpty = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 100%;
  height: 100%;
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.3);
  font-style: italic;
`;

// V400.24: Chart area with grid background and border-left separator
const MiniBarChartArea = styled.div`
  flex: 1;
  display: flex;
  align-items: flex-end;
  padding: 2rem;
  border-left: 1rem solid rgba(255, 255, 255, 0.08);
  background:
    linear-gradient(rgba(255,255,255,0.04) 1px, transparent 1px),
    linear-gradient(90deg, rgba(255,255,255,0.04) 1px, transparent 1px);
  background-size: 25% 50%, 25% 50%;
`;

// V400.24: Y-axis column in MiniBarWrapper (replaces absolute MiniBarYLabel)
const MiniBarYAxis = styled.div`
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  align-items: flex-end;
  padding: 2rem 3rem 2rem 2rem;
  min-width: 22rem;
  flex-shrink: 0;
`;

const MiniBarYMax = styled.div`
  font-size: 8rem;
  font-weight: 600;
  color: rgba(255, 255, 255, 0.7);
  line-height: 1;
`;

const MiniBarYMin = styled.div`
  font-size: 8rem;
  font-weight: 600;
  color: rgba(255, 255, 255, 0.4);
  line-height: 1;
`;

// V443.19 (P1-Leak-Fix): MiniBar als Funktionskomponente mit inline-style.
// $height ist ein voller JS-Float — als styled-prop erzeugte JEDER einzigartige
// Wert eine neue, nie geloeschte CSS-Klasse (Session-Leak ~500 Klassen/Minute
// bei 20 offenen Linien). Inline-style setzt DOM-Attribute direkt, kein Leak.
// V443.23: Hybrid-Ansatz — statische Props (flex/minWidth) als CSS-Klasse (Cohtml-bewiesen),
// dynamische Props (height/background/opacity) als inline-style (kein CSS-Leak).
// Cohtml-Grund: flex-Shorthand in inline-styles wird moeglicherweise nicht korrekt expandiert.
const MiniBarBase = styled.div`
  flex: 1;
  min-width: 2rem;
`;
const MiniBar = ({ $height, $color, $isLive }: { $height: number; $color: string; $isLive?: boolean }) => (
  <MiniBarBase style={{
    height: `${$height}%`,
    background: $color,
    opacity: $isLive ? 1 : 0.55,
  }} />
);

const ChartHeader = styled.div`
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: ${SP.sm};
`;

// V418.7: Konsistente rem-Einheit
const ChartTitle = styled.div`
  font-size: 11rem;
  font-weight: 600;
  color: rgba(255, 255, 255, 0.4);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
`;

// V399.6: AreaChart styled components
const AreaChartWrapper = styled.div`
  display: flex;
  width: 100%;
`;

const AreaYAxis = styled.div`
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  padding-right: 8rem;
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.6);
  text-align: right;
  min-width: 48rem;  /* V399.6.1: Match AreaXAxis padding-left */
`;

// V400.30: Chart area - KEIN Padding, Edge-to-Edge
const AreaChartArea = styled.div<{ $flash?: boolean }>`
  flex: 1;
  position: relative;
  background:
    linear-gradient(rgba(255,255,255,0.04) 1px, transparent 1px),
    linear-gradient(90deg, rgba(255,255,255,0.04) 1px, transparent 1px),
    rgba(0, 0, 0, 0.2);
  background-size: 20% 25%, 20% 25%, 100% 100%;
  border-radius: 0;
  border: 1rem solid rgba(100, 210, 160, 0.12);
  padding: 0;
  overflow: hidden;
  animation: ${(p) => p.$flash ? 'chartFlash 0.5s ease-out' : 'none'};
`;

// V399.10: Relative positioning for precise label placement at slot positions
const AreaXAxis = styled.div`
  position: relative;
  height: 16rem;
  margin-left: 48rem;
  margin-top: 6rem;
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.5);
`;

const AreaXLabel = styled.span<{ $pos: number }>`
  position: absolute;
  left: ${p => p.$pos}%;
  margin-left: -12rem;
  white-space: nowrap;
`;

// V399.14: Vertical divider line at 24h mark in 48h chart
const ChartDivider = styled.div<{ $pos: number }>`
  position: absolute;
  left: ${p => p.$pos}%;
  top: 0;
  bottom: 0;
  width: 1rem;
  background: rgba(255, 255, 255, 0.15);
`;

// ========================================
// V418.97: Overview Tab Styled Components
// ========================================

// Row container für 3-column layout
const OV_Row = styled.div`
  display: flex;
  flex-direction: row;
  width: 904rem;
  margin: ${SP.md};
`;

// V443.18: Hero Card — V442.55: Akzent-Borders ENTFERNT, uniforme Border
const OV_HeroCard = styled.div`
  width: 293rem;
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  padding: 6rem 10rem;
  margin-right: ${SP.md};
  display: flex;
  flex-direction: column;
  &:last-child { margin-right: 0; }
`;

// Hero Card Header
const OV_HeroHeader = styled.div`
  display: flex;
  justify-content: space-between;
  align-items: flex-start;
`;

const OV_HeroTitle = styled.div`
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
`;

const OV_HeroValueRow = styled.div`
  display: flex;
  align-items: flex-end;
  margin-top: 2rem;
`;

const OV_HeroValue = styled.span<{ $color?: string }>`
  font-size: 26rem;
  font-weight: 600;
  color: ${p => p.$color || '#e8e8e8'};
`;

const OV_HeroTrend = styled.span<{ $positive?: boolean }>`
  font-size: 13rem;
  color: ${p => p.$positive ? '#4ade80' : '#ef4444'};
  margin-left: 8rem;
  margin-bottom: 5rem;
`;

const OV_HeroIcon = styled.div`
  font-size: 28rem;
  opacity: 0.9;
`;

// V419.1: Container für Sparkline + Labels (am unteren Rand der Card)
const OV_SparklineSection = styled.div`
  margin-top: auto;
  width: 100%;
`;

// V419.3: Row Container für Y-Achse + Chart
const OV_SparklineRow = styled.div`
  display: flex;
  width: 100%;
`;

// V419.3: Y-Achse Labels
const OV_SparklineYAxis = styled.div`
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  width: 40rem;
  padding-right: 6rem;
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.5);
  text-align: right;
`;

// Sparkline Container
const OV_SparklineWrap = styled.div`
  flex: 1;
  height: 64rem;
`;

const OV_SparklineLabels = styled.div`
  display: flex;
  justify-content: space-between;
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.5);
  margin-top: 4rem;
  margin-left: 40rem;
`;

// V443.18: Gauge Panel — V442.55: Akzent-Borders ENTFERNT, uniforme Border
const OV_GaugePanel = styled.div`
  width: 446rem;
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  padding: 8rem 10rem;
  margin-right: ${SP.md};
  &:last-child { margin-right: 0; }
`;

const OV_GaugeHeader = styled.div<{ $alignRight?: boolean }>`
  display: flex;
  justify-content: ${({ $alignRight }) => $alignRight ? 'flex-end' : 'space-between'};
  align-items: center;
  margin-bottom: ${SP.md};
`;

const OV_GaugeHeaderLeft = styled.div`
  display: flex;
  align-items: center;
`;

const OV_GaugeIcon = styled.span`
  font-size: 20rem;
  margin-right: 8rem;
`;

const OV_GaugeTitle = styled.span`
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
`;

const OV_GaugeSubtitle = styled.span`
  font-size: 12rem;
  color: rgba(255, 255, 255, 0.5);
`;

// V419.12: Title group für Titel + (value) + icon
const OV_GaugeTitleGroup = styled.div`
  display: flex;
  align-items: center;
`;

// V443.18: OV_GaugeTitleSuffix ENTFERNT (km/h-Suffix aus dem Traffic Flow Badge gestrichen)

const OV_GaugeContent = styled.div`
  display: flex;
  align-items: center;
`;

const OV_GaugeBarWrap = styled.div`
  flex: 1;
  margin-left: ${SP.lg};
  margin-right: ${SP.lg};
`;

// V443.18: border-radius ENTFERNT (CS2-konform, eckig)
const OV_GaugeBarOuter = styled.div`
  position: relative;
  height: 14rem;
  background: rgba(0, 0, 0, 0.35);
  overflow: hidden;
  border: 1rem solid rgba(255, 255, 255, 0.06);
`;

const OV_GaugeBarFill = styled.div<{ $pct: number }>`
  position: absolute;
  left: 0;
  top: 0;
  width: ${p => p.$pct}%;
  height: 100%;
  // V443.18: border-radius ENTFERNT (CS2-konform)
  background: linear-gradient(90deg, #ef4444 0%, #fbbf24 50%, #4ade80 100%);
`;

const OV_GaugeBarLabels = styled.div`
  display: flex;
  justify-content: space-between;
  margin-top: 6rem;
`;

const OV_GaugeBarLabel = styled.span<{ $color?: string }>`
  font-size: 10rem;
  color: ${p => p.$color || 'rgba(255, 255, 255, 0.35)'};
`;

const OV_GaugeValueWrap = styled.div`
  text-align: center;
  min-width: 80rem;
`;

const OV_GaugeValue = styled.span<{ $color?: string }>`
  font-size: 28rem;
  font-weight: 600;
  color: ${p => p.$color || '#4ade80'};
`;

const OV_GaugeValueLabel = styled.div`
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.5);
`;

// V419.11: Icon wrapper für Gauge Content
const OV_GaugeIconWrap = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  min-width: 40rem;
`;

// TTE Status Panel
const OV_TTEPanel = styled.div`
  width: 595rem;
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  padding: 8rem 10rem;
  margin-right: ${SP.md};
`;

const OV_TTEHeader = styled.div`
  display: flex;
  align-items: center;
  margin-bottom: 14rem;
`;

const OV_TTETitle = styled.span`
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  margin-left: 8rem;
`;

// 3-column grid für TTE badges
const OV_TTEGrid = styled.div`
  display: flex;
  flex-direction: row;
`;

// V443.18: TTE-Status Aktiv-Logik — $on bei count>0 = Werder-Grün-Tönung
const OV_TTEBadge = styled.div<{ $disabled?: boolean; $on?: boolean }>`
  flex: 1;
  background: ${p => p.$on ? 'rgba(50, 180, 110, 0.10)' : 'rgba(0, 0, 0, 0.25)'};
  border: 1rem solid ${p => p.$on ? 'rgba(50, 180, 110, 0.30)' : 'rgba(255, 255, 255, 0.08)'};
  padding: ${SP.sm};
  margin-right: ${SP.sm};
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
  opacity: ${p => p.$disabled ? 0.5 : 1};
  &:last-child { margin-right: 0; }
`;

const OV_TTEBadgeIcon = styled.div`
  margin-bottom: 8rem;
`;

const OV_TTEBadgeValue = styled.span<{ $color?: string }>`
  font-size: 18rem;
  font-weight: 600;
  color: ${p => p.$color || '#e8e8e8'};
`;

const OV_TTEBadgeLabel = styled.span<{ $color?: string }>`
  font-size: 11rem;
  color: ${p => p.$color || 'rgba(255, 255, 255, 0.5)'};
  margin-top: 2rem;
`;

// Cargo Panel
const OV_CargoPanel = styled.div`
  width: 297rem;
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid rgba(255, 255, 255, 0.08);
  padding: 12rem 16rem;
  display: flex;
  flex-direction: column;
  justify-content: center;
  align-items: center;
`;

const OV_CargoHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  margin-bottom: 4rem;
`;

const OV_CargoIcon = styled.span`
  font-size: 20rem;
  margin-right: 8rem;
`;

const OV_CargoTitle = styled.span`
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
`;

const OV_CargoValueRow = styled.div`
  display: flex;
  align-items: flex-end;
  justify-content: center;
`;

const OV_CargoValue = styled.span`
  font-size: 32rem;
  font-weight: 600;
  color: #f97316;
`;

const OV_CargoUnit = styled.span`
  font-size: 13rem;
  color: rgba(255, 255, 255, 0.5);
  margin-left: 6rem;
`;



// V419.5: Transport-Kacheln für ÖPNV Netzwerk
const OV_TransportTileRow = styled.div`
  display: flex;
  width: 100%;
  margin-bottom: ${SP.sm};
`;

const OV_TransportTile = styled.div`
  width: 65rem;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: ${SP.sm} ${SP.xs};
  background: rgba(255, 255, 255, 0.04);
  margin-right: ${SP.xs};
  &:last-child { margin-right: 0; }
`;

const OV_TransportCount = styled.span<{ $digits?: number }>`
  font-size: ${({ $digits }) => ($digits && $digits >= 3) ? '14rem' : '18rem'};
  font-weight: 600;
  color: #64b4ff;
  margin-top: ${SP.xs};
`;

// V419.5: Stat-Kacheln für Fahrzeuge/Auslastung
const OV_StatTileRow = styled.div`
  display: flex;
  width: 100%;
  margin-top: auto;
`;

const OV_StatTile = styled.div`
  width: 132rem;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: ${SP.sm};
  background: rgba(255, 255, 255, 0.04);
  margin-right: ${SP.sm};
  &:last-child { margin-right: 0; }
`;

const OV_StatTileValue = styled.div`
  display: flex;
  align-items: center;
  margin-bottom: ${SP.xs};
`;

const OV_StatTileNumber = styled.span<{ $color?: string }>`
  font-size: 18rem;
  font-weight: 600;
  color: ${({ $color }) => $color || '#ffffff'};
  margin-left: ${SP.sm};
`;

const OV_StatTileLabel = styled.span`
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
`;

// V418.97: Overview Sparkline (SVG-basiert)
interface OV_SparklineProps {
  data: number[];
  color: string;
  gradientId: string;
  height?: number;
  maxValue?: number;
}

const OV_Sparkline: React.FC<OV_SparklineProps> = ({ data, color, gradientId, height = 64, maxValue }) => {
  const safeData = data.length > 0 ? data : [0];
  const max = maxValue ?? Math.max(...safeData, 1);
  const width = 260;
  const padX = 2;
  const padY = 2;

  const points = safeData.map((val, i) => {
    const x = (i / (safeData.length - 1 || 1)) * (width - padX * 2) + padX;
    const y = height - padY - (val / max) * (height - padY * 2);
    return `${x},${y}`;
  });

  const linePath = `M${points.join(' L')}`;
  const areaPath = `${linePath} L${width - padX},${height - padY} L${padX},${height - padY} Z`;

  // Grid lines: 3 vertical at 25%, 50%, 75% (= -18h, -12h, -6h)
  const gridLines: React.ReactNode[] = [];
  for (let i = 1; i <= 3; i++) {
    const gx = (width * i) / 4;
    gridLines.push(<line key={`v${i}`} x1={gx} y1={0} x2={gx} y2={height} stroke="rgba(255,255,255,0.08)" strokeWidth={0.5}/>);
  }
  // 1 horizontal center line at 50%
  gridLines.push(<line key="h1" x1={0} y1={height/2} x2={width} y2={height/2} stroke="rgba(255,255,255,0.08)" strokeWidth={0.5}/>);
  // V419.9: Axis lines (L-shape frame)
  gridLines.push(<line key="yAxis" x1={0} y1={0} x2={0} y2={height} stroke="rgba(255,255,255,0.2)" strokeWidth={1}/>);
  gridLines.push(<line key="xAxis" x1={0} y1={height} x2={width} y2={height} stroke="rgba(255,255,255,0.2)" strokeWidth={1}/>);

  return (
    <svg viewBox={`0 0 ${width} ${height}`} style={{ width: '100%', height: `${height}rem` }}>
      <defs>
        <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={color} stopOpacity={0.25}/>
          <stop offset="100%" stopColor={color} stopOpacity={0.02}/>
        </linearGradient>
      </defs>
      {gridLines}
      <path d={areaPath} fill={`url(#${gradientId})`}/>
      <path d={linePath} fill="none" stroke={color} strokeWidth={1.5}/>
    </svg>
  );
};

// V400.29: Interface - color entfernt, immer CHART_GREEN
interface AreaChartProps {
  data: number[];
  currentValue?: number;
  height?: number;
  gradientId?: string;
  t?: (key: string, fallback?: string) => string;  // V418.69: Localization
  capacity?: number;  // V426.116: Linien-Kapazitaet als Y-Referenz
}

const AreaChart = React.memo(function AreaChart({
  data,
  currentValue,
  height = 100,
  t,  // V418.69: Localization
  capacity,  // V426.116
}: AreaChartProps) {
  // V400.29: Einheitliche Farbe wie Traffic Light Tool
  const color = CHART_GREEN;
  // V400.26: Flash detection - flash when data length changes
  const prevDataLengthRef = useRef(data?.length || 0);
  const [isFlashing, setIsFlashing] = useState(false);

  useEffect(() => {
    const currentLength = data?.length || 0;
    if (currentLength > prevDataLengthRef.current && prevDataLengthRef.current > 0) {
      // New data point added - trigger flash
      setIsFlashing(true);
      const timer = setTimeout(() => setIsFlashing(false), 500);
      return () => clearTimeout(timer);
    }
    prevDataLengthRef.current = currentLength;
  }, [data?.length]);

  // V399.14: Fixed 48h scale with 25 slots
  const TOTAL_SLOTS = 25;

  // V399.7: Assemble display data — append live value (don't slice!)
  const validData = data && data.length > 0 ? data : [];
  const liveValue = currentValue ?? 0;
  const rawDisplayData = validData.length > 0 ? [...validData, liveValue] : [liveValue];
  // Limit to max TOTAL_SLOTS entries (take most recent if overflow)
  const displayData = rawDisplayData.length > TOTAL_SLOTS
    ? rawDisplayData.slice(-TOTAL_SLOTS)
    : rawDisplayData;
  const dataStartSlot = Math.max(0, TOTAL_SLOTS - displayData.length);

  const hasData = displayData.length > 0 && displayData.some(v => v > 0);

  // V400.30: Chart dimensions - KEIN Padding, Edge-to-Edge
  const width = 640;
  const chartHeight = height;

  // V426.116: Capacity-based Y-axis
  const OVERCROWDING_THRESHOLD = 1.05;

  const maxVal = Math.max(...(hasData ? displayData.filter(v => v >= 0) : [0]), 1);
  const hasCapacity = capacity != null && capacity > 0;

  let chartMax: number;
  let showCapacityLine = false;

  if (hasCapacity) {
    if (maxVal <= capacity! * OVERCROWDING_THRESHOLD) {
      // Modus A: Normal — Kapazitaet ist der obere Rand
      chartMax = capacity!;
    } else {
      // Modus B: Ueberlastet — expandierte Y-Achse mit Kapazitaetslinie
      showCapacityLine = true;
      if (maxVal <= 10) { chartMax = Math.ceil(maxVal / 5) * 5 || 5; }
      else if (maxVal <= 50) { chartMax = Math.ceil(maxVal / 10) * 10 || 10; }
      else if (maxVal <= 200) { chartMax = Math.ceil(maxVal / 25) * 25 || 25; }
      else if (maxVal <= 1000) { chartMax = Math.ceil(maxVal / 50) * 50 || 50; }
      else if (maxVal <= 5000) { chartMax = Math.ceil(maxVal / 100) * 100 || 100; }
      else { chartMax = Math.ceil(maxVal / 500) * 500 || 500; }
    }
  } else {
    // Fallback: Altes Verhalten (kein Capacity-Wert)
    if (maxVal <= 10) { chartMax = Math.ceil(maxVal / 5) * 5 || 5; }
    else if (maxVal <= 50) { chartMax = Math.ceil(maxVal / 10) * 10 || 10; }
    else if (maxVal <= 200) { chartMax = Math.ceil(maxVal / 25) * 25 || 25; }
    else if (maxVal <= 1000) { chartMax = Math.ceil(maxVal / 50) * 50 || 50; }
    else if (maxVal <= 5000) { chartMax = Math.ceil(maxVal / 100) * 100 || 100; }
    else { chartMax = Math.ceil(maxVal / 500) * 500 || 500; }
  }

  const chartMid = Math.round(chartMax / 2);

  // V400.30: Full width/height ohne Padding
  const effectiveWidth = width;
  const effectiveHeight = chartHeight;

  // V400.30: Punkte ohne Padding - Edge-to-Edge
  let points = '';
  if (hasData && displayData.length >= 1) {
    points = displayData.map((value, index) => {
      const slot = dataStartSlot + index;
      const x = (slot / (TOTAL_SLOTS - 1)) * effectiveWidth;
      const y = effectiveHeight - (Math.min(value, chartMax) / chartMax) * effectiveHeight;
      return `${x},${y}`;
    }).join(' ');

    // V400.30: If only 1 point, duplicate to make line visible
    if (displayData.length === 1) {
      const y = effectiveHeight - (Math.min(displayData[0], chartMax) / chartMax) * effectiveHeight;
      const x1 = ((TOTAL_SLOTS - 2) / (TOTAL_SLOTS - 1)) * effectiveWidth;
      const x2 = effectiveWidth;  // Rechter Rand
      points = `${x1},${y} ${x2},${y}`;
    }
  }

  // V400.30: Current value position - rechter Rand
  const lastX = effectiveWidth;  // Ganz rechts
  const lastY = hasData
    ? effectiveHeight - (Math.min(liveValue, chartMax) / chartMax) * effectiveHeight
    : effectiveHeight / 2;

  return (
    <div>
      <AreaChartWrapper>
        <AreaYAxis>
          <span>{chartMax}</span>
          <span>{chartMid}</span>
          <span>0</span>
        </AreaYAxis>
        <AreaChartArea $flash={isFlashing} style={{ height: `${chartHeight}rem` }}>
          {/* V413.34: Vertical grid lines at 12h intervals */}
          <ChartDivider $pos={25} style={{ background: 'rgba(255, 255, 255, 0.06)' }} />
          <ChartDivider $pos={50} />
          <ChartDivider $pos={75} style={{ background: 'rgba(255, 255, 255, 0.06)' }} />
          <svg width="100%" height="100%" viewBox={`0 0 ${width} ${chartHeight}`} preserveAspectRatio="none">
            {/* V426.41: Dashed grid (IV-Convention) */}
            <line x1={0} y1={0} x2={width} y2={0}
              stroke="rgba(255,255,255,0.1)" strokeWidth="1" strokeDasharray="4,4" />
            <line x1={0} y1={chartHeight / 2} x2={width} y2={chartHeight / 2}
              stroke="rgba(255,255,255,0.1)" strokeWidth="1" strokeDasharray="4,4" />
            <line x1={0} y1={chartHeight} x2={width} y2={chartHeight}
              stroke="rgba(255,255,255,0.1)" strokeWidth="1" strokeDasharray="4,4" />

            {/* V426.116: Capacity reference line (only when overcrowded) */}
            {showCapacityLine && (
              <line
                x1={0}
                y1={effectiveHeight - (capacity! / chartMax) * effectiveHeight}
                x2={width}
                y2={effectiveHeight - (capacity! / chartMax) * effectiveHeight}
                stroke="rgba(245, 158, 11, 0.4)"
                strokeWidth="1.5"
                strokeDasharray="6,3"
              />
            )}

            {/* V426.41: Single line (kein Glow) + Rect-Indikator (IV-Convention) */}
            {hasData && points && (
              <polyline
                points={points}
                fill="none"
                stroke={color}
                strokeWidth="2"
                strokeLinecap="round"
                strokeLinejoin="round"
              />
            )}

            {/* V426.41: Now-Indikator (Quadrat — Cohtml verzerrt Kreise) */}
            {hasData && (
              <rect
                x={lastX - 4}
                y={lastY - 4}
                width="8"
                height="8"
                fill={color}
                stroke="rgba(0,0,0,0.3)"
                strokeWidth="2"
              />
            )}
          </svg>
        </AreaChartArea>
      </AreaChartWrapper>
      {/* V399.19: Gleichmaessige 12h-Intervalle */}
      <AreaXAxis>
        <AreaXLabel $pos={0}>-48h</AreaXLabel>
        <AreaXLabel $pos={25}>-36h</AreaXLabel>
        <AreaXLabel $pos={50} style={{ fontWeight: 600 }}>-24h</AreaXLabel>
        <AreaXLabel $pos={75}>-12h</AreaXLabel>
        <AreaXLabel $pos={100}>{t ? t('TRANSIT_Now') : 'now'}</AreaXLabel>
      </AreaXAxis>
    </div>
  );
});

// ========================================
// V399.8: Mini Bar Chart — 1h trend with 12 bars (5-min intervals)
// ========================================

const MiniBarChart = React.memo(function MiniBarChart({
  data,
  currentValue,
  color = OPS_AMBER,
  divider = false,
}: {
  data: number[];
  currentValue?: number;
  color?: string;
  divider?: boolean;
}) {
  // V399.16: Show "collecting..." if less than 2 data points
  if (!data || data.length < 2) {
    return (
      <MiniBarWrapper $divider={divider}>
        <MiniBarEmpty>
          {data && data.length === 1 ? '...' : '--'}
        </MiniBarEmpty>
      </MiniBarWrapper>
    );
  }

  // V399.8: Assemble display data — append live value
  const validData = data && data.length > 0 ? data : [];
  const liveValue = currentValue ?? 0;

  // Combine history + live value, limit to 12 bars
  const allData = [...validData, liveValue];
  const displayData = allData.slice(-12);

  const hasData = displayData.some(v => v > 0);

  if (!hasData) {
    return (
      <MiniBarWrapper $divider={divider}>
        <MiniBarEmpty>{'--'}</MiniBarEmpty>
      </MiniBarWrapper>
    );
  }

  // V400.25: Y-Achsen Skalierung OHNE Aufschlag
  // Nur auf schoene Zahlen aufrunden, kein Extra-Headroom
  const maxVal = Math.max(...displayData, 1);
  let chartMax: number;
  if (maxVal <= 10) {
    chartMax = Math.ceil(maxVal / 5) * 5 || 5;           // 5, 10
  } else if (maxVal <= 50) {
    chartMax = Math.ceil(maxVal / 10) * 10 || 10;        // 10, 20, 30, 40, 50
  } else if (maxVal <= 200) {
    chartMax = Math.ceil(maxVal / 25) * 25 || 25;        // 25, 50, 75, ...
  } else if (maxVal <= 1000) {
    chartMax = Math.ceil(maxVal / 50) * 50 || 50;        // 50, 100, 150, ...
  } else if (maxVal <= 5000) {
    chartMax = Math.ceil(maxVal / 100) * 100 || 100;     // 100, 200, ...
  } else {
    chartMax = Math.ceil(maxVal / 500) * 500 || 500;     // 500, 1000, ...
  }

  return (
    <MiniBarWrapper $divider={divider}>
      {/* V400.24: Y-axis as flex column (no absolute positioning) */}
      <MiniBarYAxis>
        <MiniBarYMax>{chartMax}</MiniBarYMax>
        <MiniBarYMin>0</MiniBarYMin>
      </MiniBarYAxis>

      <MiniBarChartArea>
        {displayData.map((value, index) => {
          const heightPercent = (value / chartMax) * 100;
          const isLive = index === displayData.length - 1;
          return (
            <MiniBar
              key={index}
              $height={Math.max(heightPercent, 2)}
              $color={color}
              $isLive={isLive}
            />
          );
        })}
      </MiniBarChartArea>
    </MiniBarWrapper>
  );
});

// ========================================
// Transit Type Config
// ========================================

// V442.67: Airplane wiederhergestellt (Jens: Gueter-/Passagierfluglinien raus aus Bus)
// Ship (id: 4) bleibt draussen — CS2 hat keine aktiven Schiffslinien im OEPNV-Sinne.
const TRANSIT_TYPE_KEYS: { id: number; locKey: string }[] = [
  { id: 0, locKey: 'TRANSIT_Bus' },
  { id: 1, locKey: 'TRANSIT_Tram' },
  { id: 2, locKey: 'TRANSIT_Subway' },
  { id: 3, locKey: 'TRANSIT_Train' },
  { id: 5, locKey: 'TRANSIT_Airplane' },
];

// V442.67: Airplane (5) wiederhergestellt — pill-Form wie Metro (luftig)
const getLineShape = (typeId: number): BadgeShape => {
  switch (typeId) {
    case 0: return 'rect';
    case 1: return 'rounded';
    case 2: return 'pill';
    case 3: return 'rect';
    case 5: return 'pill';
    default: return 'rect';
  }
};

// V397: Vehicle categories for distribution
interface VehicleCategory {
  key: string;
  locKey: string;
  color: string;
}

const VEHICLE_CATEGORIES: VehicleCategory[] = [
  { key: 'personalCars', locKey: 'TRANSIT_PersonalCars', color: OPS_AMBER },
  { key: 'trucks', locKey: 'TRANSIT_Trucks', color: '#8B5CF6' },
  { key: 'taxis', locKey: 'TRANSIT_Taxis', color: OPS_TEAL },
  { key: 'postVans', locKey: 'TRANSIT_PostVans', color: '#F59E0B' },
  { key: 'serviceVehicles', locKey: 'TRANSIT_ServiceVehicles', color: '#EC4899' },
];

// ========================================
// V443.21: Referenz-stabiler Linien-Merge
// ========================================

// V443.21: Vollstaendiger Daten-Vergleich zweier Linien-Objekte aus dem transitLines-JSON.
// GENERISCH ueber Object.keys statt harter Feldliste: das Backend-JSON
// (UISystem.TransitOperationsBindings.cs, GetTransitLinesByTypeJson) traegt Stand heute
// 17 Skalar-Felder + 3 flache number-Arrays (history/miniHistory/waitingMiniHistory) —
// eine hartkodierte Liste wuerde bei jedem kuenftigen Backend-Feld STILL stale werden
// (Bugklasse "vergessene Felder", vgl. V442.79 CopyDynPhaseRuntimeFrom). Der generische
// Vergleich deckt neue Felder automatisch mit ab; ein etwaiger kuenftiger Nicht-Array-
// Objektwert gilt per !== immer als "geaendert" (fail-safe Richtung Re-Render, nie
// Richtung stale). customLineNumber ist im JSON optional -> Key-Anzahl-Check faengt
// Erscheinen/Verschwinden des Felds.
const transitLineEquals = (a: any, b: any): boolean => {
  const aKeys = Object.keys(a);
  const bKeys = Object.keys(b);
  if (aKeys.length !== bKeys.length) return false;
  for (const key of aKeys) {
    const av = a[key];
    const bv = b[key];
    if (av === bv) continue;
    if (Array.isArray(av) && Array.isArray(bv)) {
      if (av.length !== bv.length) return false;
      for (let i = 0; i < av.length; i++) {
        if (av[i] !== bv[i]) return false;
      }
      continue;
    }
    return false;
  }
  return true;
};

// V443.21: Behaelt fuer inhaltlich unveraenderte Linien die ALTE Objekt-Referenz bei —
// JSON.parse erzeugt alle 3s komplett neue Referenzen, wodurch React.memo auf den
// Kindern (MiniBarChart/AreaChart/EditableBadge/EditableName) nie greifen konnte.
// Liefert bei komplett unveraenderter Liste (Inhalt UND Reihenfolge) die prev-Referenz
// selbst zurueck: React bailt dann fuer DIESEN setState aus, d.h. der Fetch kostet
// keinen zusaetzlichen Render mehr. (Der 3s-Parent-Render ueber den tick-State bleibt
// davon unberuehrt — der Gewinn dort ist, dass in ihm die memo-Kinder mit stabilen
// line-Referenzen aus dem Re-Render aussteigen.)
// Echte Aenderungen ergeben ein neues Objekt/Array und kommen sofort durch.
// Match per id (Entity.Index), nicht per Index: robust gegen Reihenfolge-Aenderungen
// der Backend-Liste; recycelte Entity-Indizes faengt der Daten-Vergleich mit ab.
const mergeTransitLines = (prev: any[], next: any[]): any[] => {
  const prevById = new Map<number, any>();
  for (const p of prev) prevById.set(p.id, p);
  const merged = next.map((line: any) => {
    const old = prevById.get(line.id);
    return (old !== undefined && transitLineEquals(old, line)) ? old : line;
  });
  if (merged.length === prev.length) {
    let identical = true;
    for (let i = 0; i < merged.length; i++) {
      if (merged[i] !== prev[i]) { identical = false; break; }
    }
    if (identical) return prev;
  }
  return merged;
};

// ========================================
// Bindings (stable refs outside component)
// ========================================

const transitData$ = bindValue<string>('C2VM.TLE', 'tle.transitData', '{}');
const vehicleStats$ = bindValue<string>('C2VM.TLE', 'tle.vehicleStats', '{}');

// ========================================
// Main Component
// ========================================

// ========================================
// V399.11: Inline Edit Hook
// ========================================

const useInlineEdit = (
  initialValue: string,
  onSave: (value: string) => Promise<boolean>
) => {
  const [isEditing, setIsEditing] = useState(false);
  const [editValue, setEditValue] = useState(initialValue);
  const inputRef = useRef<HTMLInputElement>(null);
  const mountedRef = useRef(true);

  // Track mount state
  useEffect(() => {
    mountedRef.current = true;
    return () => { mountedRef.current = false; };
  }, []);

  // Sync editValue when initialValue changes (e.g. after save)
  useEffect(() => {
    if (!isEditing) {
      setEditValue(initialValue);
    }
  }, [initialValue, isEditing]);

  const startEdit = useCallback((e: React.MouseEvent) => {
    e.stopPropagation();
    setEditValue(initialValue);
    setIsEditing(true);
  }, [initialValue]);

  const cancelEdit = useCallback(() => {
    setEditValue(initialValue);
    setIsEditing(false);
  }, [initialValue]);

  const saveEdit = useCallback(async () => {
    const trimmed = editValue.trim();
    if (trimmed === initialValue) {
      if (mountedRef.current) setIsEditing(false);
      return;
    }
    const success = await onSave(trimmed);
    if (mountedRef.current && success) {
      setIsEditing(false);
    }
  }, [editValue, initialValue, onSave]);

  const handleKeyDown = useCallback((e: React.KeyboardEvent) => {
    e.stopPropagation();
    if (e.key === 'Enter') {
      saveEdit();
    } else if (e.key === 'Escape') {
      cancelEdit();
    }
  }, [saveEdit, cancelEdit]);

  const handleBlur = useCallback(() => {
    saveEdit();
  }, [saveEdit]);

  useEffect(() => {
    if (isEditing && inputRef.current) {
      inputRef.current.focus();
      inputRef.current.select();
    }
  }, [isEditing]);

  return {
    isEditing,
    editValue,
    setEditValue,
    startEdit,
    cancelEdit,
    handleKeyDown,
    handleBlur,
    inputRef
  };
};

// ========================================
// V399.11: Editable Badge Component
// ========================================

// V399.14: Refactored with BadgeFieldContainer
const EditableBadge = React.memo(function EditableBadge({
  lineId,
  displayNumber,
  color,
  shape,
  onSave
}: {
  lineId: number;
  displayNumber: string;
  color: string;
  shape: BadgeShape;
  onSave: (lineId: number, value: string) => Promise<boolean>;
}) {
  const saveCallback = useCallback((val: string) => onSave(lineId, val), [onSave, lineId]);
  const edit = useInlineEdit(displayNumber, saveCallback);

  if (edit.isEditing) {
    return (
      <BadgeInput
        ref={edit.inputRef}
        value={edit.editValue}
        onChange={(e: any) => edit.setEditValue(e.target.value)}
        onKeyDown={edit.handleKeyDown}
        onBlur={edit.handleBlur}
        onClick={(e: any) => e.stopPropagation()}
        maxLength={4}
        style={{ background: color }}
      />
    );
  }

  return (
    <BadgeFieldContainer>
      <LineBadge $color={color} $shape={shape} $len={displayNumber.length}>
        {displayNumber}
      </LineBadge>
      <BadgeEditIcon onClick={edit.startEdit}>
        <PencilIcon />
      </BadgeEditIcon>
    </BadgeFieldContainer>
  );
});

// ========================================
// V399.11: Editable Name Component
// ========================================

// V399.14: Refactored with NameFieldContainer
const EditableName = React.memo(function EditableName({
  lineId,
  displayName,
  onSave
}: {
  lineId: number;
  displayName: string;
  onSave: (lineId: number, value: string) => Promise<boolean>;
}) {
  const saveCallback = useCallback((val: string) => onSave(lineId, val), [onSave, lineId]);
  const edit = useInlineEdit(displayName, saveCallback);

  if (edit.isEditing) {
    return (
      <NameInput
        ref={edit.inputRef}
        value={edit.editValue}
        onChange={(e: any) => edit.setEditValue(e.target.value)}
        onKeyDown={edit.handleKeyDown}
        onBlur={edit.handleBlur}
        onClick={(e: any) => e.stopPropagation()}
        maxLength={50}
      />
    );
  }

  return (
    <NameFieldContainer>
      <NameFieldText>{displayName}</NameFieldText>
      <NameFieldEditIcon onClick={edit.startEdit}>
        <PencilIcon />
      </NameFieldEditIcon>
    </NameFieldContainer>
  );
});

interface TransitOperationsPanelProps {
  onClose: () => void;
  onOpenDepotZones?: (lineId?: number, lineName?: string) => void;
  // V418.59: Multi-Expand — mehrere Karten gleichzeitig offen
  expandedLines?: Set<number>;
  // Akzeptiert Functional Update für Race-Condition-Safety
  onExpandedLinesChange?: React.Dispatch<React.SetStateAction<Set<number>>>;
  // V443.31: Reiter-Anforderung per Hotkey — neues Objekt je Anforderung (seq), damit derselbe Reiter auch
  // zweimal hintereinander angefordert werden kann. Wirkt beim Mount (Initialwert) UND bei offenem Panel (Effekt).
  tabRequest?: { tab: TransitTab; seq: number } | null;
}

export default function TransitOperationsPanel({ onClose, onOpenDepotZones, expandedLines: controlledExpandedLines, onExpandedLinesChange, tabRequest }: TransitOperationsPanelProps) {
  const locale = useContext(LocaleContext);

  // V443.31: Initialwert aus der Hotkey-Anforderung — kein Ein-Frame-Flackern von "Übersicht" beim Mount
  const [activeTab, setActiveTab] = useState<TransitTab>(tabRequest?.tab ?? 'overview');
  useEffect(() => {
    if (tabRequest) setActiveTab(tabRequest.tab);
  }, [tabRequest]);
  const [activeTransitType, setActiveTransitType] = useState(0);
  const [transitLines, setTransitLines] = useState<any[]>([]);
  // V443.19 (P4): Paginierung nach IO-Muster (B4-1) — DOM-Nodes drastisch reduziert
  const LINES_PAGE_SIZE = 20;
  const [visibleLineCount, setVisibleLineCount] = useState(LINES_PAGE_SIZE);
  // V418.59: Multi-Expand — Support both controlled and uncontrolled modes
  const [localExpandedLines, setLocalExpandedLines] = useState<Set<number>>(new Set());
  const expandedLines = controlledExpandedLines !== undefined ? controlledExpandedLines : localExpandedLines;

  // V418.59: Toggle handler for multi-expand (Functional Update Pattern)
  const handleToggleLine = useCallback((lineId: number) => {
    const toggle = (prev: Set<number>) => {
      const next = new Set(prev);
      if (next.has(lineId)) {
        next.delete(lineId);
      } else {
        next.add(lineId);
      }
      return next;
    };

    if (onExpandedLinesChange) {
      // Controlled mode: Functional Update an Parent übergeben
      onExpandedLinesChange(toggle);
    } else {
      // Uncontrolled mode: Functional Update lokal
      setLocalExpandedLines(toggle);
    }
  }, [onExpandedLinesChange]);

  // V400.26: Sorting state
  const [sortColumn, setSortColumn] = useState<string | null>('name'); // V426.70: Default nach Linienname → stabile Reihenfolge
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>('asc'); // V426.70: Alphabetisch aufsteigend

  // V400.26: Sort handler
  const handleSort = useCallback((column: string) => {
    if (sortColumn === column) {
      setSortDirection(prev => prev === 'asc' ? 'desc' : 'asc');
    } else {
      setSortColumn(column);
      // V426.76: Name startet ASC (alphabetisch), numerische Spalten starten DESC
      setSortDirection(column === 'name' ? 'asc' : 'desc');
    }
  }, [sortColumn]);

  // V445.1: Hover-Info fuer das InfoBanner (Flow-Rivers-Pattern: onMouseEnter setzt Text, onMouseLeave zurueck)
  const [hoveredInfo, setHoveredInfo] = useState<string | null>(null);
  const handleInfoHover = useCallback((text: string) => setHoveredInfo(text), []);
  const handleInfoLeave = useCallback(() => setHoveredInfo(null), []);

  // V445.2: Service Tile Click — oeffnet Vanilla-Baumenue fuer den jeweiligen Service-Typ.
  // Ablauf: (1) Panel schliessen via onClose(), (2) Backend-Trigger fuer Baumenue.
  // Das Panel-Close feuert den Cleanup-Effect (tle.setTransitPanelVisible=false),
  // der Backend-Trigger oeffnet danach das Vanilla-Toolbar-Menue.
  // Debounce: useRef-Timestamp verhindert Doppelklick-Trigger (500ms Cooldown).
  const lastServiceClickRef = useRef<number>(0);
  const handleServiceTileClick = useCallback((serviceType: string) => {
    const now = Date.now();
    if (now - lastServiceClickRef.current < 500) return; // Debounce
    lastServiceClickRef.current = now;
    // 1. Transit-Panel schliessen (React-Unmount -> Cleanup-Effect)
    onClose();
    // 2. Backend-Trigger: Vanilla-Baumenue oeffnen (schliesst auch Main/TrafficRules-Panels backend-seitig)
    trigger('C2VM.TLE', 'tle.openServiceBuildMenu', serviceType);
  }, [onClose]);

  // V399.17: Auto-refresh every 3 seconds (was 10s — backend now throttles at 3s)
  const [tick, setTick] = useState(0);



  const tickRef = useRef<number | null>(null);
  const mountedRef = useRef(true);
  const requestIdRef = useRef(0); // V399.9: Race condition protection
  // V413.36: Track pending toggle values to prevent fetch override
  const pendingToggleRef = useRef<Map<number, boolean>>(new Map());
  // V418.61: Track pending edits with original values for correct rollback
  const pendingEditsRef = useRef<Map<number, {
    name?: string;
    customLineNumber?: string | null;
    originalName?: string;           // Original VOR erstem Edit
    originalNumber?: string | null;  // Original VOR erstem Edit
  }>>(new Map());

  // V418.71: Ref für stabilen Zugriff auf transitLines in Callbacks
  // Wird via useLayoutEffect synchron aktualisiert (kein Stale-Bug bei sofortigem Edit)
  const transitLinesRef = useRef<any[]>([]);

  useEffect(() => {
    mountedRef.current = true;

    // V399.18: Notify backend that panel is visible — enables ECS systems
    // V426.113: trigger aus cs2/api statt engine.trigger (Root-Cause Fix)
    trigger('C2VM.TLE', 'tle.setTransitPanelVisible', true);

    tickRef.current = window.setInterval(() => {
      if (mountedRef.current) setTick((t: number) => t + 1);
    }, 3000);

    return () => {
      mountedRef.current = false;
      if (tickRef.current) clearInterval(tickRef.current);
      // V399.18: Notify backend that panel is closed — disables ECS systems
      // V426.113: trigger aus cs2/api statt engine.trigger (Root-Cause Fix)
      trigger('C2VM.TLE', 'tle.setTransitPanelVisible', false);
    };
  }, []);

  // Bindings
  const transitDataJson = useValue(transitData$);
  const vehicleStatsJson = useValue(vehicleStats$);

  const transitData = useMemo(() => {
    try { return JSON.parse(transitDataJson || '{}'); }
    catch { return {}; }
  }, [transitDataJson]);

  const vehicleStats = useMemo(() => {
    try { return JSON.parse(vehicleStatsJson || '{}'); }
    catch { return {}; }
  }, [vehicleStatsJson]);

  // Callbacks
  const handleTabChange = useCallback((tab: TransitTab) => {
    setActiveTab(tab);
  }, []);

  // V418.71: KEIN eigener Fetch mehr — verhindert doppelte Requests!
  // Der Polling-Effect ("Fetch transit lines" weiter unten) hat activeTransitType als
  // Dependency und feuert automatisch wenn sich activeTransitType ändert.
  // Er hat bereits perfekte Race Condition Protection mit requestIdRef.
  // (V443.21: tote Zeilenangabe "Zeile 3073" durch stabile Referenz ersetzt)
  const handleTransitTypeChange = useCallback((typeId: number) => {
    setActiveTransitType(typeId);
    setVisibleLineCount(LINES_PAGE_SIZE); // V443.34: Reset bei Typ-Wechsel (N7)
    // Polling-Effect wird automatisch getriggert (activeTransitType Dependency)
  }, []);

  const handleClose = useCallback(() => onClose(), [onClose]);

  const toggleLine = useCallback((lineId: number) => {
    handleToggleLine(lineId);
  }, [handleToggleLine]);

  // V399.11: Edit handlers
  // V413.6: Optimistic Update — lokalen State sofort aktualisieren statt Backend-Refresh
  // V418.71: Stabiler Callback mit transitLinesRef + mountedRef Guards
  const handleSetLineNumber = useCallback(async (lineId: number, newNumber: string): Promise<boolean> => {
    // V418.71: transitLinesRef statt transitLines — kein Stale-Closure-Problem
    const currentLine = transitLinesRef.current.find((l: any) => l.id === lineId);
    const currentValue = currentLine?.customLineNumber ?? null;
    const trimmedNew = newNumber.trim() || null;

    // Original nur beim ERSTEN Edit speichern (für korrekten Multi-Edit Rollback)
    const existing = pendingEditsRef.current.get(lineId);
    const originalNumber = existing?.originalNumber !== undefined
      ? existing.originalNumber  // Behalten
      : currentValue;            // Erstes Edit - jetzt speichern

    pendingEditsRef.current.set(lineId, {
      ...existing,
      customLineNumber: trimmedNew,
      originalNumber
    });

    // Optimistic UI update SOFORT
    setTransitLines((prev: any[]) => prev.map((line: any) =>
      line.id === lineId ? { ...line, customLineNumber: trimmedNew } : line
    ));

    try {
      const result = await engine.call('C2VM.TLE.tle.setLineNumber', lineId, newNumber);

      // V418.71: mountedRef Guard nach await — verhindert setState auf unmounted Component
      if (!mountedRef.current) return false;

      if (!result) {
        // Backend rejected - Rollback auf ORIGINAL (nicht auf letzten Wert!)
        setTransitLines((prev: any[]) => prev.map((line: any) =>
          line.id === lineId ? { ...line, customLineNumber: originalNumber } : line
        ));
        // Clear pending bei Fehler
        const current = pendingEditsRef.current.get(lineId);
        if (current) {
          delete current.customLineNumber;
          delete current.originalNumber;
          if (!current.name) pendingEditsRef.current.delete(lineId);
        }
        return false;
      }
      return true;
    } catch {
      // V418.71: mountedRef Guard nach await
      if (!mountedRef.current) return false;

      // Error - Rollback auf ORIGINAL
      setTransitLines((prev: any[]) => prev.map((line: any) =>
        line.id === lineId ? { ...line, customLineNumber: originalNumber } : line
      ));
      const current = pendingEditsRef.current.get(lineId);
      if (current) {
        delete current.customLineNumber;
        delete current.originalNumber;
        if (!current.name) pendingEditsRef.current.delete(lineId);
      }
      return false;
    } finally {
      // Clear pending nach Delay - aber nur wenn noch DIESER Wert pending ist
      // V418.71: mountedRef Guard im setTimeout
      const pendingValue = trimmedNew;
      setTimeout(() => {
        if (!mountedRef.current) return;
        const current = pendingEditsRef.current.get(lineId);
        if (current?.customLineNumber === pendingValue) {
          delete current.customLineNumber;
          delete current.originalNumber;
          if (!current.name) pendingEditsRef.current.delete(lineId);
        }
      }, 1000);
    }
  }, []);  // V418.71: Leere Dependency — verwendet transitLinesRef

  // V418.71: Stabiler Callback mit transitLinesRef + mountedRef Guards
  const handleSetLineName = useCallback(async (lineId: number, newName: string): Promise<boolean> => {
    // V418.71: transitLinesRef statt transitLines — kein Stale-Closure-Problem
    const currentLine = transitLinesRef.current.find((l: any) => l.id === lineId);
    const currentValue = currentLine?.name ?? '';
    const trimmedNew = newName.trim();

    // Original nur beim ERSTEN Edit speichern (für korrekten Multi-Edit Rollback)
    const existing = pendingEditsRef.current.get(lineId);
    const originalName = existing?.originalName !== undefined
      ? existing.originalName  // Behalten
      : currentValue;          // Erstes Edit - jetzt speichern

    pendingEditsRef.current.set(lineId, {
      ...existing,
      name: trimmedNew,
      originalName
    });

    // Optimistic UI update SOFORT
    setTransitLines((prev: any[]) => prev.map((line: any) =>
      line.id === lineId ? { ...line, name: trimmedNew } : line
    ));

    try {
      const result = await engine.call('C2VM.TLE.tle.setLineName', lineId, newName);

      // V418.71: mountedRef Guard nach await — verhindert setState auf unmounted Component
      if (!mountedRef.current) return false;

      if (!result) {
        // Backend rejected - Rollback auf ORIGINAL (nicht auf letzten Wert!)
        setTransitLines((prev: any[]) => prev.map((line: any) =>
          line.id === lineId ? { ...line, name: originalName } : line
        ));
        // Clear pending bei Fehler
        const current = pendingEditsRef.current.get(lineId);
        if (current) {
          delete current.name;
          delete current.originalName;
          if (!current.customLineNumber) pendingEditsRef.current.delete(lineId);
        }
        return false;
      }
      return true;
    } catch {
      // V418.71: mountedRef Guard nach await
      if (!mountedRef.current) return false;

      // Error - Rollback auf ORIGINAL
      setTransitLines((prev: any[]) => prev.map((line: any) =>
        line.id === lineId ? { ...line, name: originalName } : line
      ));
      const current = pendingEditsRef.current.get(lineId);
      if (current) {
        delete current.name;
        delete current.originalName;
        if (!current.customLineNumber) pendingEditsRef.current.delete(lineId);
      }
      return false;
    } finally {
      // Clear pending nach Delay - aber nur wenn noch DIESER Wert pending ist
      // V418.71: mountedRef Guard im setTimeout
      const pendingValue = trimmedNew;
      setTimeout(() => {
        if (!mountedRef.current) return;
        const current = pendingEditsRef.current.get(lineId);
        if (current?.name === pendingValue) {
          delete current.name;
          delete current.originalName;
          if (!current.customLineNumber) pendingEditsRef.current.delete(lineId);
        }
      }, 1000);
    }
  }, []);  // V418.71: Leere Dependency — verwendet transitLinesRef

  // V400.35: Open Depot Zones Panel for a specific line
  const handleOpenDepotZonesForLine = useCallback((lineId: number, lineName: string) => {
    if (onOpenDepotZones) {
      onOpenDepotZones(lineId, lineName);
    }
  }, [onOpenDepotZones]);

  // V413.36: Race-condition-proof toggle with pending state tracking
  const handleToggleLineDepotZone = useCallback((lineId: number, currentEnabled: boolean) => {
    // Guard: Bereits ein Toggle in Progress für diese Linie?
    if (pendingToggleRef.current.has(lineId)) return;

    const newEnabled = !currentEnabled;

    // Mark as pending BEFORE updating state
    pendingToggleRef.current.set(lineId, newEnabled);

    // Optimistic UI update
    setTransitLines((prev: any[]) => prev.map((line: any) =>
      line.id === lineId
        ? { ...line, depotZoneEnabled: newEnabled }
        : line
    ));

    engine.call('C2VM.TLE.tle.setLineDepotZoneEnabled', lineId, newEnabled)
      .then((result: boolean) => {
        if (!result) {
          // Backend rejected - revert
          setTransitLines((prev: any[]) => prev.map((line: any) =>
            line.id === lineId
              ? { ...line, depotZoneEnabled: currentEnabled }
              : line
          ));
        }
      })
      .catch(() => {
        // Error - revert
        setTransitLines((prev: any[]) => prev.map((line: any) =>
          line.id === lineId
            ? { ...line, depotZoneEnabled: currentEnabled }
            : line
        ));
      })
      .finally(() => {
        // Clear pending after delay (allows backend state to propagate)
        setTimeout(() => {
          pendingToggleRef.current.delete(lineId);
        }, 1000); // 1 Sekunde - genug Zeit für Backend-Sync
      });
  }, []);

  // Fetch transit lines
  useEffect(() => {
    if (activeTab !== 'transit') return;

    const currentRequestId = ++requestIdRef.current;

    engine.call('C2VM.TLE.tle.transitLines', activeTransitType)
      .then((result: string) => {
        // V399.9: Ignore stale responses
        if (!mountedRef.current || requestIdRef.current !== currentRequestId) return;
        try {
          const newLines = JSON.parse(result || '[]');
          // V413.36 + V418.61: Preserve pending toggle AND edit values
          // V443.21: Overlay-Mapping inhaltlich UNVERAENDERT — nur vom setState
          // entkoppelt, damit beide Zweige durch den Referenz-Merge unten laufen.
          const hasTogglePending = pendingToggleRef.current.size > 0;
          const hasEditPending = pendingEditsRef.current.size > 0;
          const processedLines = (hasTogglePending || hasEditPending)
            ? newLines.map((line: any) => {
                let updated = line;
                // Preserve pending toggle
                if (pendingToggleRef.current.has(line.id)) {
                  updated = { ...updated, depotZoneEnabled: pendingToggleRef.current.get(line.id) };
                }
                // Preserve pending edits (name/number)
                const pendingEdit = pendingEditsRef.current.get(line.id);
                if (pendingEdit) {
                  if (pendingEdit.name !== undefined) updated = { ...updated, name: pendingEdit.name };
                  if (pendingEdit.customLineNumber !== undefined) updated = { ...updated, customLineNumber: pendingEdit.customLineNumber };
                }
                return updated;
              })
            : newLines;
          // V443.21: Referenz-stabiler Merge (s. mergeTransitLines oben) — unveraenderte
          // Linien behalten ihre alte Referenz (React.memo-Kinder bailen aus), komplett
          // unveraenderte Listen geben prev zurueck (kein zusaetzlicher Render durch den
          // Fetch; der 3s-tick-Render des Parents bleibt, s. Helfer-Kommentar). Echte
          // Aenderungen kommen unveraendert sofort durch — der Daten-Vergleich laeuft
          // NACH dem Pending-Overlay, verschluckt also auch keine optimistischen Werte.
          setTransitLines((prev: any[]) => mergeTransitLines(prev, processedLines));
        }
        catch { setTransitLines([]); }
      })
      .catch(() => {
        if (mountedRef.current && requestIdRef.current === currentRequestId)
          setTransitLines([]);
      });
  }, [activeTab, activeTransitType, tick]);

  // V418.71: Sync transitLinesRef SYNCHRON nach jedem Render
  // useLayoutEffect statt useEffect: Verhindert Stale-Bug bei sofortigem Edit
  // (useEffect würde asynchron laufen → transitLinesRef könnte noch [] sein)
  useLayoutEffect(() => {
    transitLinesRef.current = transitLines;
  }, [transitLines]);

  // Transit tab summary
  const transitLineSummary = useMemo(() => ({
    count: transitLines.length,
    vehicles: transitLines.reduce((s: number, l: any) => s + (l.vehicles || 0), 0),
    passengers: transitLines.reduce((s: number, l: any) => s + (l.passengers || 0), 0),
  }), [transitLines]);

  // V418.97: These were used by old Overview design, kept to avoid breaking future use
  void getOccupancyStatus; void statusColor;
  void Section; void SectionTitle; void Row; void KpiRow; void KpiBox; void KpiValue; void KpiLabel;
  void DistRow; void DistLabel; void DistBarOuter; void DistBarFill; void DistValue; void DistPct; void DistSection;
  void ChartWrap; void OV_HeroIcon; void OV_GaugeIcon; void OV_CargoIcon; void OV_VehicleIcon16; void OV_GaugeHeaderLeft; void OV_GaugeSubtitle; void OV_GaugeIconWrap;
  void VEHICLE_CATEGORIES;
  // V445.1: Alternative GEDECKT-Icons der Bedarfsleiste (Entwürfe A/B) — bleiben für den Design-Entscheid im Code
  void NeedCoveredCheckIcon; void NeedCoveredGaugeLowIcon;

  // V418.62: Memoize sorted lines to avoid sort on every render
  const sortedTransitLines = useMemo(() => {
    if (!sortColumn) return transitLines;
    return [...transitLines].sort((a: any, b: any) => {
      // V426.67: String-Sort für Linienname, numerisch für alles andere
      // V426.76: naturalCompare statt localeCompare (Cohtml hat kein Intl.Collator)
      if (sortColumn === 'name') {
        const aName = a.name || '';
        const bName = b.name || '';
        const cmp = naturalCompare(aName, bName);
        return sortDirection === 'asc' ? cmp : -cmp;
      }
      const aVal = a[sortColumn] || 0;
      const bVal = b[sortColumn] || 0;
      return sortDirection === 'asc' ? aVal - bVal : bVal - aVal;
    });
  }, [transitLines, sortColumn, sortDirection]);

  // V418.62: Pre-create toggle handlers to avoid inline functions in render
  const lineToggleHandlers = useMemo(() => {
    const handlers = new Map<number, () => void>();
    sortedTransitLines.forEach((line: any) => {
      handlers.set(line.id, () => toggleLine(line.id));
    });
    return handlers;
  }, [sortedTransitLines, toggleLine]);

  // Localization helper
  const t = useCallback((key: string, fallback?: string) =>
    getString(locale, key) || fallback || key, [locale]);

  // V445.1: Info-Banner mit Hover-Wechsel (Vorbild traffic-rules V444.0 / Flow-Rivers)
  const defaultBannerText = activeTab === 'overview'
    ? t('TRANSIT_InfoOverview', 'Overview of vehicles, traffic volume and key metrics for your city.')
    : activeTab === 'transit'
    ? t('TRANSIT_InfoTransit', 'Public transit lines with utilization, passenger counts and operational metrics.')
    : activeTab === 'individual'
    ? t('TRANSIT_InfoIndividual', 'City service vehicle fleets at a glance. Fleet recommendation shows if your capacity is sufficient.')
    : t('TRANSIT_InfoIntersections', 'Intersection overview with signal control, traffic load and configuration options.');
  const infoBannerText = hoveredInfo || defaultBannerText;
  // V445.2: Dynamische Schriftgroesse — skaliert in BEIDE Richtungen: kurzer Text wird groesser, langer kleiner.
  // 52rem Bannerhoehe bei line-height 1.3 und 16rem Padding = ~36rem fuer Text → max ~2 Zeilen bei 13rem.
  const infoBannerFontSize = infoBannerText.length > 150 ? '9rem'
    : infoBannerText.length > 120 ? '10rem'
    : infoBannerText.length > 80 ? '11rem'
    : infoBannerText.length > 50 ? '12rem'
    : '13rem';

  return (
    <PanelContainer>
      <PanelHeader>
        <HeaderLeft>
          <LiveBadge onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Live'))} onMouseLeave={handleInfoLeave}>
            <LiveDot />
            <LiveText>{t('TRANSIT_Live')}</LiveText>
          </LiveBadge>
          <HeaderDivider />
          <PanelTitle>{t('TRANSIT_PanelTitle')}</PanelTitle>
        </HeaderLeft>
        <HeaderRight>
          <CloseBtn onClick={handleClose}>
            <TransitCloseIcon />
          </CloseBtn>
        </HeaderRight>
      </PanelHeader>

      <TabBar>
        <Tab $active={activeTab === 'overview'} $length={t('TRANSIT_Overview').length} onClick={() => handleTabChange('overview')}>
          {t('TRANSIT_Overview')}
        </Tab>
        <Tab $active={activeTab === 'transit'} $length={t('TRANSIT_PublicTransit').length} onClick={() => handleTabChange('transit')}>
          {t('TRANSIT_PublicTransit')}
        </Tab>
        <Tab $active={activeTab === 'individual'} $length={t('TRANSIT_IndividualTraffic').length} onClick={() => handleTabChange('individual')}>
          {t('TRANSIT_IndividualTraffic')}
        </Tab>
        <Tab $active={activeTab === 'intersections'} $isLast $length={t('TRANSIT_Intersections').length} onClick={() => handleTabChange('intersections')}>
          {t('TRANSIT_Intersections')}
        </Tab>
      </TabBar>

      {/* V445.1: Info-Banner — fester Header je Tab, scrollt nicht mit (Vorbild traffic-rules V444.0) */}
      <TransitInfoBanner>
        <div style={transitInfoIconStyle}><Info /></div>
        <TransitInfoText style={{ fontSize: infoBannerFontSize }}>
          {infoBannerText}
        </TransitInfoText>
      </TransitInfoBanner>

      {/* V445.2b: TLE-Fork-Warnung — Vorbild traffic-panel UnassignedLanesWarning (amber, SVG-Ausrufezeichen) */}
      {vehicleStats.legacyFork && (
        <div style={{
          display: 'flex', flexDirection: 'row' as const, alignItems: 'center',
          padding: '8rem 12rem',
          background: 'rgba(220, 160, 60, 0.1)',
          borderBottom: '1rem solid rgba(220, 160, 60, 0.3)',
          flexShrink: 0,
        }}>
          <svg viewBox="0 0 24 24" fill="none" stroke="rgba(220, 160, 60, 0.9)" strokeWidth="2" style={{ width: '20rem', height: '20rem', marginRight: '10rem', opacity: 0.7, flexShrink: 0 }}>
            <circle cx="12" cy="12" r="10" />
            <line x1="12" y1="8" x2="12" y2="13" />
            <circle cx="12" cy="16" r="1" fill="rgba(220, 160, 60, 0.9)" />
          </svg>
          <div style={{ fontSize: '11rem', lineHeight: 1.3, color: 'rgba(220, 160, 60, 0.9)' }}>
            {t('TRANSIT_LegacyForkWarning', 'An incompatible mod was detected. Please disable it to avoid issues.')}
          </div>
        </div>
      )}

      <Scrollable>
        {/* ============ OVERVIEW ============ */}
        {/* V418.83 → V426.94 (B3-1): display:none ersetzt durch &&-Gating. Versteckte Tabs wurden
            sonst bei jedem ~2s-Tick mit-reconciled (Charts/Listen/Gauges); jetzt echtes Unmount → keine
            Hintergrund-Arbeit. Trade-off ggü. V418.83 (instant Tab-Wechsel): kurzer Re-Mount + transiente
            Sub-State-Resets (AreaChart-Flash; unbestätigter Inline-Edit verworfen). Nach B4-1 (IO-
            Paginierung) ist der Re-Mount-Aufwand vernachlässigbar. */}
        {activeTab === 'overview' && (
        <div style={{ display: 'flex', flexDirection: 'column', paddingTop: '16rem' }}>

            {/* Row 1: Hero Cards */}
          <OV_Row>
            {/* ÖPNV Fahrgäste — V443.18: Kornblumen-Hauch-Tönung */}
            <OV_HeroCard style={{ background: 'rgba(100,152,220,0.06)', borderColor: 'rgba(100,152,220,0.18)' }}
              onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Passengers'))} onMouseLeave={handleInfoLeave}>
              <OV_HeroHeader>
                <div>
                  <OV_HeroTitle>{t('TRANSIT_Passengers')}</OV_HeroTitle>
                  <OV_HeroValueRow>
                    <OV_HeroValue $color="rgba(100,152,220,1)">
                      {formatNumber(transitData.totalPassengers || 0)}
                    </OV_HeroValue>
                  </OV_HeroValueRow>
                </div>
                <OV_BusIcon24 color="rgba(100,152,220,1)" />
              </OV_HeroHeader>
              <OV_SparklineSection>
                <OV_SparklineRow>
                  <OV_SparklineYAxis>
                    <span>{formatNumber(Math.max(...(transitData.passengerHistory || [0]), 1))}</span>
                    <span>0</span>
                  </OV_SparklineYAxis>
                  <OV_SparklineWrap>
                    <OV_Sparkline
                       data={transitData.passengerHistory || []}
                       color="rgba(100,152,220,1)"
                       gradientId="ov_transit_spark"
                       maxValue={Math.max(...(transitData.passengerHistory || [0]), 1)}
                    />
                  </OV_SparklineWrap>
                </OV_SparklineRow>
                <OV_SparklineLabels>
                  <span>-24h</span>
                  <span>-18h</span>
                  <span>-12h</span>
                  <span>-6h</span>
                  <span>{t('TRANSIT_Now')}</span>
                </OV_SparklineLabels>
              </OV_SparklineSection>
            </OV_HeroCard>

            {/* ÖPNV Netzwerk Summary */}
            <OV_HeroCard onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Network'))} onMouseLeave={handleInfoLeave}>
              <OV_HeroTitle style={{ textAlign: 'center' }}>{t('TRANSIT_Network')}</OV_HeroTitle>
              <OV_TransportTileRow onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_TransportTile'))} onMouseLeave={handleInfoLeave}>
                <OV_TransportTile>
                  <OV_MiniBusIcon />
                  <OV_TransportCount $digits={String(transitData.busLines || 0).length}>
                    {transitData.busLines || 0}
                  </OV_TransportCount>
                </OV_TransportTile>
                <OV_TransportTile>
                  <OV_MiniTramIcon />
                  <OV_TransportCount $digits={String(transitData.tramLines || 0).length}>
                    {transitData.tramLines || 0}
                  </OV_TransportCount>
                </OV_TransportTile>
                <OV_TransportTile>
                  <OV_MiniMetroIcon />
                  <OV_TransportCount $digits={String(transitData.subwayLines || 0).length}>
                    {transitData.subwayLines || 0}
                  </OV_TransportCount>
                </OV_TransportTile>
                <OV_TransportTile>
                  <OV_MiniTrainIcon />
                  <OV_TransportCount $digits={String(transitData.trainLines || 0).length}>
                    {transitData.trainLines || 0}
                  </OV_TransportCount>
                </OV_TransportTile>
              </OV_TransportTileRow>
              <OV_StatTileRow>
                <OV_StatTile onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Vehicles'))} onMouseLeave={handleInfoLeave}>
                  <OV_StatTileValue>
                    <OV_BusIcon16 color="#e8e8e8" />
                    <OV_StatTileNumber>{transitData.totalVehicles || 0}</OV_StatTileNumber>
                  </OV_StatTileValue>
                  <OV_StatTileLabel>{t('TRANSIT_Vehicles')}</OV_StatTileLabel>
                </OV_StatTile>
                <OV_StatTile onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Occupancy'))} onMouseLeave={handleInfoLeave}>
                  <OV_StatTileValue>
                    <OV_ChartIcon16 color="#fbbf24" />
                    <OV_StatTileNumber $color="#fbbf24">
                      {(transitData.occupancyPercent || 0).toFixed(0)}%
                    </OV_StatTileNumber>
                  </OV_StatTileValue>
                  <OV_StatTileLabel>{t('TRANSIT_Occupancy')}</OV_StatTileLabel>
                </OV_StatTile>
              </OV_StatTileRow>
            </OV_HeroCard>

            {/* Individualverkehr — V443.18: Kupfer-Hauch-Tönung */}
            <OV_HeroCard style={{ background: 'rgba(205,158,88,0.06)', borderColor: 'rgba(205,158,88,0.18)' }}
              onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Individual'))} onMouseLeave={handleInfoLeave}>
              <OV_HeroHeader>
                <OV_CarIcon24 color="rgba(205,158,88,1)" />
                <div style={{ textAlign: 'right' }}>
                  <OV_HeroTitle>{t('TRANSIT_IndividualTraffic')}</OV_HeroTitle>
                  <OV_HeroValueRow style={{ justifyContent: 'flex-end' }}>
                    <OV_HeroValue $color="rgba(205,158,88,1)">
                      {formatNumber(vehicleStats.totalActive || 0)}
                    </OV_HeroValue>
                    {Math.abs(vehicleStats.totalTrend || 0) > 0.5 && (
                      <OV_HeroTrend $positive={(vehicleStats.totalTrend || 0) > 0}>
                        {(vehicleStats.totalTrend || 0) > 0 ? '+' : ''}{Math.abs(vehicleStats.totalTrend || 0).toFixed(0)}%
                      </OV_HeroTrend>
                    )}
                  </OV_HeroValueRow>
                </div>
              </OV_HeroHeader>
              <OV_SparklineSection>
                <OV_SparklineRow>
                  <OV_SparklineYAxis>
                    <span>{formatNumber(Math.max(...(vehicleStats.history || [0]), 1))}</span>
                    <span>0</span>
                  </OV_SparklineYAxis>
                  <OV_SparklineWrap>
                    <OV_Sparkline
                       data={vehicleStats.history || []}
                       color="rgba(205,158,88,1)"
                       gradientId="ov_iv_spark"
                       maxValue={Math.max(...(vehicleStats.history || [0]), 1)}
                    />
                  </OV_SparklineWrap>
                </OV_SparklineRow>
                <OV_SparklineLabels>
                  <span>-24h</span>
                  <span>-18h</span>
                  <span>-12h</span>
                  <span>-6h</span>
                  <span>{t('TRANSIT_Now')}</span>
                </OV_SparklineLabels>
              </OV_SparklineSection>
            </OV_HeroCard>
          </OV_Row>

            {/* Row 2: Gauges */}
          <OV_Row>
            {/* V443.18: Verkehrsfluss — LIVE mit Prefab-basierten Schwellen */}
            {(() => {
              const flow = vehicleStats.trafficFlow ?? -1;
              const noData = flow < 0;
              // V443.18: Vanilla-kalibrierte Farbschwellen aus InfoviewNetStatusData.m_Range
              // Formel: t = saturate((flow/100 - min) / (max - min)); t >= 2/3 = gruen, >= 1/3 = amber
              const rMin = vehicleStats.trafficFlowRangeMin ?? 0;
              const rMax = vehicleStats.trafficFlowRangeMax ?? 1;
              const range = Math.max(rMax - rMin, 0.001);
              const flowT = noData ? 0 : Math.max(0, Math.min(1, (flow / 100 - rMin) / range));
              const flowColor = noData ? 'rgba(255,255,255,0.25)' :
                flowT >= 0.667 ? '#4ade80' : flowT >= 0.333 ? '#fbbf24' : '#ef4444';
              return (
              <OV_GaugePanel onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_TrafficFlow'))} onMouseLeave={handleInfoLeave}>
                <OV_GaugeHeader>
                  <OV_GaugeTitleGroup>
                    <OV_GaugeTitle>{t('TRANSIT_TrafficFlow')}</OV_GaugeTitle>
                    <OV_AvgIcon />
                  </OV_GaugeTitleGroup>
                  <OV_TrafficLightIcon color={flowColor} />
                </OV_GaugeHeader>
                <OV_GaugeContent>
                  <OV_GaugeBarWrap>
                    <OV_GaugeBarOuter>
                      <OV_GaugeBarFill $pct={noData ? 0 : flow} />
                    </OV_GaugeBarOuter>
                    <OV_GaugeBarLabels>
                      <OV_GaugeBarLabel $color="#ef4444">{t('TRANSIT_Congestion')}</OV_GaugeBarLabel>
                      <OV_GaugeBarLabel $color="#4ade80">{t('TRANSIT_Free')}</OV_GaugeBarLabel>
                    </OV_GaugeBarLabels>
                  </OV_GaugeBarWrap>
                  <OV_GaugeValueWrap>
                    <OV_GaugeValue $color={noData ? 'rgba(255,255,255,0.35)' : flowColor}>
                      {noData ? '--' : flow}
                    </OV_GaugeValue>
                    <OV_GaugeValueLabel>%</OV_GaugeValueLabel>
                  </OV_GaugeValueWrap>
                </OV_GaugeContent>
              </OV_GaugePanel>
              );
            })()}

            {/* Straßenzustand */}
            <OV_GaugePanel onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_RoadCondition'))} onMouseLeave={handleInfoLeave}>
              <OV_GaugeHeader>
                <OV_RoadIcon color="#8b9099" />
                <OV_GaugeTitle>{t('TRANSIT_RoadCondition')}</OV_GaugeTitle>
              </OV_GaugeHeader>
              <OV_GaugeContent>
                <OV_GaugeValueWrap>
                  <OV_GaugeValue $color={
                    (vehicleStats.roadCondition ?? 100) >= 70 ? '#4ade80' :
                    (vehicleStats.roadCondition ?? 100) >= 40 ? '#fbbf24' : '#ef4444'
                  }>
                    {vehicleStats.roadCondition ?? 100}
                  </OV_GaugeValue>
                  <OV_GaugeValueLabel>%</OV_GaugeValueLabel>
                </OV_GaugeValueWrap>
                <OV_GaugeBarWrap>
                  <OV_GaugeBarOuter>
                    <OV_GaugeBarFill $pct={vehicleStats.roadCondition ?? 100} />
                  </OV_GaugeBarOuter>
                  <OV_GaugeBarLabels>
                    <OV_GaugeBarLabel $color="#ef4444">{t('TRANSIT_Poor')}</OV_GaugeBarLabel>
                    <OV_GaugeBarLabel $color="#4ade80">{t('TRANSIT_Good')}</OV_GaugeBarLabel>
                  </OV_GaugeBarLabels>
                </OV_GaugeBarWrap>
              </OV_GaugeContent>
            </OV_GaugePanel>
          </OV_Row>

            {/* Row 3: TTE Status + Cargo */}
          <OV_Row>
            {/* TTE Status */}
            <OV_TTEPanel>
              <OV_TTEHeader>
                <OV_TTELogoIcon />
                <OV_TTETitle>TTE Status</OV_TTETitle>
              </OV_TTEHeader>
              <OV_TTEGrid>
                {/* V443.18: Intersections — $on bei count>0 = Werder-Grün */}
                <OV_TTEBadge $on={(transitData.tteIntersections ?? 0) > 0}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_TTEIntersections'))} onMouseLeave={handleInfoLeave}>
                  <OV_TTEBadgeIcon>
                    <OV_IntersectionIcon color="#a78bfa" />
                  </OV_TTEBadgeIcon>
                  <OV_TTEBadgeValue $color="#a78bfa">{transitData.tteIntersections ?? 0}</OV_TTEBadgeValue>
                  <OV_TTEBadgeLabel>{t('TRANSIT_OV_Intersections', 'Kreuzungen')}</OV_TTEBadgeLabel>
                </OV_TTEBadge>

                {/* V443.18: Green Wave — $on bei count>0 */}
                <OV_TTEBadge $on={(transitData.greenWaveGroups ?? 0) > 0}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_TTEGreenWave'))} onMouseLeave={handleInfoLeave}>
                  <OV_TTEBadgeIcon>
                    <OV_GreenWaveIcon color="#4ade80" />
                  </OV_TTEBadgeIcon>
                  <OV_TTEBadgeValue $color="#4ade80">{transitData.greenWaveGroups ?? 0}</OV_TTEBadgeValue>
                  <OV_TTEBadgeLabel>{t('TRANSIT_OV_GreenWave', 'Grüne Welle')}</OV_TTEBadgeLabel>
                </OV_TTEBadge>

                {/* V443.18: Depot Zones — $on bei count>0 */}
                <OV_TTEBadge $on={(transitData.depotZones ?? 0) > 0}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_TTEDepotZones'))} onMouseLeave={handleInfoLeave}>
                  <OV_TTEBadgeIcon>
                    <OV_DepotZoneIcon color="#fbbf24" />
                  </OV_TTEBadgeIcon>
                  <OV_TTEBadgeValue $color="#fbbf24">{transitData.depotZones ?? 0}</OV_TTEBadgeValue>
                  <OV_TTEBadgeLabel>{t('TRANSIT_OV_DepotZones', 'Depot-Zonen')}</OV_TTEBadgeLabel>
                </OV_TTEBadge>

                {/* Traffic Control Zones — DUMMY */}
                <OV_TTEBadge $disabled
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_TTEControlZones'))} onMouseLeave={handleInfoLeave}>
                  <OV_TTEBadgeIcon>
                    <OV_TrafficControlIcon color="#6b7280" />
                  </OV_TTEBadgeIcon>
                  <OV_TTEBadgeValue $color="#6b7280">0</OV_TTEBadgeValue>
                  <OV_TTEBadgeLabel $color="#6b7280">{t('TRANSIT_OV_ControlZones', 'Control Zones')}</OV_TTEBadgeLabel>
                </OV_TTEBadge>
              </OV_TTEGrid>
            </OV_TTEPanel>

            {/* Cargo */}
            <OV_CargoPanel onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Cargo'))} onMouseLeave={handleInfoLeave}>
              <OV_CargoHeader>
                <OV_PackageIcon color="#f97316" />
                <OV_CargoTitle style={{ marginLeft: '6rem' }}>{t('TRANSIT_CargoLoad')}</OV_CargoTitle>
              </OV_CargoHeader>
              <OV_CargoValueRow>
                <OV_CargoValue>{formatNumber(vehicleStats.cargoLoad || 0)}</OV_CargoValue>
                <OV_CargoUnit>{t('TRANSIT_Tons')}</OV_CargoUnit>
              </OV_CargoValueRow>
            </OV_CargoPanel>
          </OV_Row>

        </div>
        )}

        {/* ============ TRANSIT TAB ============ */}
        {/* V418.83 → V426.94 (B3-1): display:none → &&-Gating (Begründung siehe Overview-Tab oben). */}
        {activeTab === 'transit' && (
        <div style={{ display: 'flex', flexDirection: 'column' }}>
            <SubTabBar>
              {TRANSIT_TYPE_KEYS.map((type, index) => (
                <SubTab key={type.id}
                  $active={activeTransitType === type.id}
                  $isLast={index === TRANSIT_TYPE_KEYS.length - 1}
                  onClick={() => handleTransitTypeChange(type.id)}>
                  <SubTabIcon>{getTransitIcon(type.id, 24)}</SubTabIcon>
                  <SubTabDivider $active={activeTransitType === type.id} />
                  <SubTabText $length={t(type.locKey).length}>{t(type.locKey)}</SubTabText>
                </SubTab>
              ))}
            </SubTabBar>

            <StatsRow onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Summary'))} onMouseLeave={handleInfoLeave}>
              <MiniStat>
                <MiniStatVal>{transitLineSummary.count}</MiniStatVal>
                <MiniStatLbl>{t('TRANSIT_Lines')}</MiniStatLbl>
              </MiniStat>
              <MiniStat>
                <MiniStatVal>{transitLineSummary.vehicles}</MiniStatVal>
                <MiniStatLbl>{t('TRANSIT_Vehicles')}</MiniStatLbl>
              </MiniStat>
              <MiniStat>
                <MiniStatVal>{formatNumber(transitLineSummary.passengers)}</MiniStatVal>
                <MiniStatLbl>{t('TRANSIT_Passengers')}</MiniStatLbl>
              </MiniStat>
            </StatsRow>

            <LineListWrapper>
              {/* V400.71: Header mit Localization Keys */}
              <LineListHeader>
                <HeaderCell $width={COL.badge}><HeaderTagIcon><TagIcon /></HeaderTagIcon></HeaderCell>
                <HeaderCell $width={COL.name} $divider $sortable $active={sortColumn === 'name'} onClick={() => handleSort('name')}>
                  <SortIcon active={sortColumn === 'name'} asc={sortColumn === 'name' && sortDirection === 'asc'} />{t('TRANSIT_HeaderLine')}
                </HeaderCell>
                <HeaderCell $width={COL.vehicles} $align="center" $divider $sortable onClick={() => handleSort('vehicles')} style={{ fontSize: getHeaderFontSize(t('TRANSIT_HeaderVehicles', 'Veh'), COL.vehicles) }}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_ColVehicles'))} onMouseLeave={handleInfoLeave}>
                  <SortIcon active={sortColumn === 'vehicles'} asc={sortColumn === 'vehicles' && sortDirection === 'asc'} />{t('TRANSIT_HeaderVehicles')}
                </HeaderCell>
                <HeaderCell $width={COL.pax} $align="center" $divider $sortable onClick={() => handleSort('passengers')} style={{ fontSize: getHeaderFontSize(t('TRANSIT_HeaderPax', 'Pax'), COL.pax) }}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_ColPax'))} onMouseLeave={handleInfoLeave}>
                  <SortIcon active={sortColumn === 'passengers'} asc={sortColumn === 'passengers' && sortDirection === 'asc'} />{t('TRANSIT_HeaderPax')}
                </HeaderCell>
                <HeaderCell $width={COL.paxChart} $align="center" $divider
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Pax1h'))} onMouseLeave={handleInfoLeave}>{t('TRANSIT_HeaderPax1h')}</HeaderCell>
                <HeaderCell $width={COL.waiting} $align="center" $divider $sortable onClick={() => handleSort('waitingPassengers')} style={{ fontSize: getHeaderFontSize(t('TRANSIT_HeaderWaiting', 'Wait'), COL.waiting) }}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Waiting1h'))} onMouseLeave={handleInfoLeave}>
                  <SortIcon active={sortColumn === 'waitingPassengers'} asc={sortColumn === 'waitingPassengers' && sortDirection === 'asc'} />{t('TRANSIT_HeaderWaiting')}
                </HeaderCell>
                <HeaderCell $width={COL.waitChart} $align="center" $divider>{t('TRANSIT_HeaderWaiting1h')}</HeaderCell>
                <HeaderCell $width={COL.occupancy} $align="center" $sortable onClick={() => handleSort('occupancy')} style={{ fontSize: getHeaderFontSize(t('TRANSIT_HeaderOccupancy', 'Occ'), COL.occupancy) }}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_OccupancyBar'))} onMouseLeave={handleInfoLeave}>
                  <SortIcon active={sortColumn === 'occupancy'} asc={sortColumn === 'occupancy' && sortDirection === 'asc'} />{t('TRANSIT_HeaderOccupancy')}
                </HeaderCell>
                <HeaderCell $width={COL.expand}></HeaderCell>
              </LineListHeader>
              <LineList>
              {transitLines.length === 0 ? (
                <EmptyState>{t('TRANSIT_NoLines')}</EmptyState>
              ) : (
                // V443.19 (P4): .slice(0, visibleLineCount) — IO-Paginierungs-Muster
                sortedTransitLines.slice(0, visibleLineCount).map((line: any) => {
                  const displayNumber = line.customLineNumber || '—';
                  const displayName = line.name || `${t('TRANSIT_LineDefault')} ${line.lineNumber || line.id}`;
                  return (
                  <LineItem key={line.id}
                    $borderColor={line.color || OPS_AMBER}>
                    <LineRow onClick={lineToggleHandlers.get(line.id)}>
                      {/* Col 1: Badge (COL.badge) */}
                      <EditableBadge
                        lineId={line.id}
                        displayNumber={displayNumber}
                        color={line.color || OPS_AMBER}
                        shape={getLineShape(line.type)}
                        onSave={handleSetLineNumber}
                      />
                      {/* Col 2: Name (COL.name) - has border-right via NameFieldContainer */}
                      <EditableName
                        lineId={line.id}
                        displayName={displayName}
                        onSave={handleSetLineName}
                      />
                      {/* Col 3: Vehicles (COL.vehicles) */}
                      <ValueCell $width={COL.vehicles} $divider>
                        {line.vehicles || 0}
                      </ValueCell>
                      {/* Col 4: Passengers (COL.pax) */}
                      <ValueCell $width={COL.pax} $divider>
                        {formatNumber(line.passengers || 0)}
                      </ValueCell>
                      {/* Col 5: Pax Trend Chart (COL.paxChart) - with divider */}
                      <MiniBarChart
                        data={line.miniHistory || []}
                        currentValue={line.passengers}
                        color={line.color || OPS_AMBER}
                        divider
                      />
                      {/* Col 6: Waiting (COL.waiting) */}
                      <ValueCell $width={COL.waiting} $color={OPS_TEAL} $divider>
                        {formatNumber(line.waitingPassengers || 0)}
                      </ValueCell>
                      {/* Col 7: Waiting Trend Chart (COL.waitChart) - with divider */}
                      <MiniBarChart
                        data={line.waitingMiniHistory || []}
                        currentValue={line.waitingPassengers || 0}
                        color={OPS_TEAL}
                        divider
                      />
                      {/* Col 8: Occupancy (COL.occupancy) */}
                      <OccWrap>
                        <OccBarOuter>
                          <OccBarFill $pct={line.occupancy || 0} />
                        </OccBarOuter>
                        <OccLabel $pct={line.occupancy || 0}>
                          {`${Math.round(line.occupancy || 0)}%`}
                        </OccLabel>
                      </OccWrap>
                      {/* Col 9: Expand (COL.expand) */}
                      <ExpandIcon onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Expand'))} onMouseLeave={handleInfoLeave}>
                        {expandedLines.has(line.id) ? '[-]' : '[+]'}
                      </ExpandIcon>
                    </LineRow>

                    {expandedLines.has(line.id) && (
                      <LineDetails>
                        <DetailStatsRow>
                          <DetailStatCell onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Stops'))} onMouseLeave={handleInfoLeave}>
                            <DetailStatValue>{line.stops || '?'}</DetailStatValue>
                            <DetailStatLabel>{t('TRANSIT_Stops')}</DetailStatLabel>
                          </DetailStatCell>
                          <DetailStatCell>
                            <DetailStatValue>{formatNumber(line.passengers || 0)}</DetailStatValue>
                            <DetailStatLabel>{t('TRANSIT_Passengers')}</DetailStatLabel>
                          </DetailStatCell>
                          <DetailStatCell onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Capacity'))} onMouseLeave={handleInfoLeave}>
                            <DetailStatValue>{formatNumber(line.capacity || 0)}</DetailStatValue>
                            <DetailStatLabel>{t('TRANSIT_Capacity')}</DetailStatLabel>
                          </DetailStatCell>
                          <DetailStatCell>
                            <DetailStatValue $color={
                              (line.occupancy || 0) > 90 ? '#EF4444'
                              : (line.occupancy || 0) > 75 ? '#F59E0B'
                              : '#22C55E'
                            }>
                              {`${Math.round(line.occupancy || 0)}%`}
                            </DetailStatValue>
                            <DetailStatLabel>{t('TRANSIT_Occupancy')}</DetailStatLabel>
                          </DetailStatCell>
                          <DetailStatCell onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Max24h'))} onMouseLeave={handleInfoLeave}>
                            <DetailStatValue>{formatNumber(line.maxOccupancy24h || 0)}</DetailStatValue>
                            <DetailStatLabel>{t('TRANSIT_Max24h')}</DetailStatLabel>
                          </DetailStatCell>
                          <DetailStatCell $isLast onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Trend1h'))} onMouseLeave={handleInfoLeave}>
                            <TrendBadge $dir={getTrendDir(line.oneHourTrend || 0)}>
                              {getTrendArrow(getTrendDir(line.oneHourTrend || 0))}
                              {' '}
                              {Math.abs(line.oneHourTrend || 0).toFixed(0)}%
                            </TrendBadge>
                            <DetailStatLabel>{t('TRANSIT_Trend1h')}</DetailStatLabel>
                          </DetailStatCell>
                        </DetailStatsRow>

                        {/* 48h chart */}
                        <ChartContainer onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Chart48h'))} onMouseLeave={handleInfoLeave}>
                          <AreaChart
                            data={line.history || []}
                            currentValue={line.passengers}
                            capacity={line.capacity}
                            height={80}
                            gradientId={`ln24_${line.id}`}
                            t={t}
                          />
                        </ChartContainer>
                        {/* V413.13: Tool Cards 2x2 Grid */}
                        <ToolCardsGrid>
                          {/* Row 1: Depot Zonen + Fahrplan */}
                          <ToolCardsRow>
                            {/* Depot Zonen Card */}
                            {/* V413.14: Hover via CSS, nicht JS State */}
                            <ToolCard
                              $active={(line.depotZoneId ?? 0) > 0 && line.depotZoneEnabled !== false}
                              onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_DepotToggle'))} onMouseLeave={handleInfoLeave}
                              onClick={(e: React.MouseEvent) => {
                                e.stopPropagation();
                                handleOpenDepotZonesForLine(line.id, line.name || `${t('TRANSIT_LineDefault')} ${line.lineNumber}`);
                              }}
                            >
                              <ToolCardHeader>
                                <ToolCardIcon><DepotIcon color={OPS_TEAL_LIGHT} /></ToolCardIcon>
                                <ToolCardTitle>{t('TRANSIT_DepotZones')}</ToolCardTitle>
                              </ToolCardHeader>
                              <ToolCardBody>
                                <ToolToggle
                                  $on={(line.depotZoneId ?? 0) > 0 && line.depotZoneEnabled !== false}
                                  $disabled={(line.depotZoneId ?? 0) === 0}
                                  onClick={(e: React.MouseEvent) => {
                                    e.stopPropagation();
                                    if ((line.depotZoneId ?? 0) > 0) {
                                      handleToggleLineDepotZone(line.id, line.depotZoneEnabled !== false);
                                    }
                                  }}
                                >
                                  <ToolToggleKnob
                                    $on={(line.depotZoneId ?? 0) > 0 && line.depotZoneEnabled !== false}
                                    $disabled={(line.depotZoneId ?? 0) === 0}
                                  />
                                </ToolToggle>
                                <ToolStatusBadge $type={
                                  (line.depotZoneId ?? 0) > 0
                                    ? (line.depotZoneEnabled !== false ? 'active' : 'disabled')
                                    : 'disabled'
                                }>
                                  {(line.depotZoneId ?? 0) > 0
                                    ? (line.depotZoneEnabled !== false
                                        ? t('TRANSIT_DepotZonesActive')
                                        : t('TRANSIT_ToolDisabled'))
                                    : t('TRANSIT_ToolNotConfigured')
                                  }
                                </ToolStatusBadge>
                                <ToolArrowButton>{t('TRANSIT_ToolOpen')}</ToolArrowButton>
                              </ToolCardBody>
                            </ToolCard>

                            {/* Fahrplan Card (Coming Soon) */}
                            <ToolCard $disabled onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Timetable'))} onMouseLeave={handleInfoLeave}>
                              <ToolCardHeader>
                                <ToolCardIcon><TimetableIcon color="rgba(255, 255, 255, 0.4)" /></ToolCardIcon>
                                <ToolCardTitle $disabled>{t('TRANSIT_Timetable')}</ToolCardTitle>
                              </ToolCardHeader>
                              <ToolCardBody>
                                <ToolStatusBadge $type="soon">{t('TRANSIT_ToolComingSoon')}</ToolStatusBadge>
                              </ToolCardBody>
                            </ToolCard>
                          </ToolCardsRow>

                          {/* Row 2: Platzhalter */}
                          <ToolCardsRow>
                            <ToolCard $disabled>
                              <PlaceholderLines>
                                <PlaceholderLine />
                                <PlaceholderLine />
                                <PlaceholderLine />
                              </PlaceholderLines>
                            </ToolCard>
                            <ToolCard $disabled>
                              <PlaceholderLines>
                                <PlaceholderLine />
                                <PlaceholderLine />
                                <PlaceholderLine />
                              </PlaceholderLines>
                            </ToolCard>
                          </ToolCardsRow>
                        </ToolCardsGrid>
                      </LineDetails>
                    )}
                  </LineItem>
                  );
                })
              )}
              {/* V443.19 (P4): "Mehr laden" nach IO-Muster (LoadMoreRow mit Hover) */}
              {sortedTransitLines.length > visibleLineCount && (
                <LoadMoreRow onClick={() => setVisibleLineCount(c => Math.min(c + LINES_PAGE_SIZE, sortedTransitLines.length))}
                  onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_LoadMore'))} onMouseLeave={handleInfoLeave}>
                  {t('IO_ShowMore', 'Show more')} ({sortedTransitLines.length - visibleLineCount})
                </LoadMoreRow>
              )}
              </LineList>
            </LineListWrapper>
        </div>
        )}

        {/* ============ INDIVIDUAL TAB ============ */}
        {/* V418.83 → V426.94 (B3-1): display:none → &&-Gating (Begründung siehe Overview-Tab oben). */}
        {activeTab === 'individual' && (
        <div style={{ display: 'flex', flexDirection: 'column' }}>
            {/* V418.29: Hero Cards Row — jetzt oben */}
            <IV_HeroRow>
              {/* ===== PKW + Fahrraeder (breit, mit Bar) ===== */}
              <IV_HeroCardWide onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_HeroCar'))} onMouseLeave={handleInfoLeave}>
                {/* V418.93: Header mit Flexbox space-between fuer PKW links, Fahrraeder rechts */}
                <div style={{ display: 'flex', alignItems: 'center', justifyContent: 'space-between', marginBottom: '2rem' }}>
                  <div style={{ display: 'flex', alignItems: 'center' }}>
                    <IV_HeroIcon style={{ display: 'flex' }}><IvCarIcon color={IV_COLORS.pkw} /></IV_HeroIcon>
                    <IV_HeroLabel style={{ fontSize: getHeroLabelFontSize(t('TRANSIT_PersonalCars')) }}>{t('TRANSIT_PersonalCars')}</IV_HeroLabel>
                  </div>
                  {/* V418.93: Fahrraeder Badge rechts */}
                  <div style={{ display: 'flex', alignItems: 'center' }}>
                    <IvBicycleIcon color={IV_COLORS.bicycle} />
                    <span style={{ color: IV_COLORS.bicycle, fontWeight: 600, marginLeft: '4rem', fontSize: '12rem' }}>{formatNumber(vehicleStats.activeBicycles || 0)}</span>
                  </div>
                </div>
                <IV_HeroValue>{formatNumber(vehicleStats.personalCars || 0)}</IV_HeroValue>

                {/* V418.93: Erweiterte Bar mit Fahrrad-Segment */}
                {(() => {
                  const activeCars = vehicleStats.personalCars || 0;
                  const parkedCars = vehicleStats.parkedPersonalCars || 0;
                  const activeBikes = vehicleStats.activeBicycles || 0;
                  const total = activeCars + parkedCars + activeBikes || 1;
                  const activeCarsPct = (activeCars / total) * 100;
                  const parkedCarsPct = (parkedCars / total) * 100;
                  const activeBikesPct = (activeBikes / total) * 100;
                  return (
                    <>
                      <IV_LKWBar>
                        <IV_LKWSegment $width={activeCarsPct} $color={IV_COLORS.active} />
                        <IV_LKWSegment $width={parkedCarsPct} $color={IV_COLORS.parked} />
                        <IV_LKWSegment $width={activeBikesPct} $color={IV_COLORS.bicycle} />
                      </IV_LKWBar>
                      <IV_LKWLegend>
                        <IV_LKWItem>
                          <IV_LKWValue $color={IV_COLORS.active}>{formatNumber(activeCars)}</IV_LKWValue>
                          <IV_LKWLabel>{t('TRANSIT_Active')}</IV_LKWLabel>
                        </IV_LKWItem>
                        <IV_LKWItem>
                          <IV_LKWValue $color={IV_COLORS.parked}>{formatNumber(parkedCars)}</IV_LKWValue>
                          <IV_LKWLabel>{t('TRANSIT_Parked')}</IV_LKWLabel>
                        </IV_LKWItem>
                        <IV_LKWItem>
                          <IV_LKWValue $color={IV_COLORS.bicycle}>{formatNumber(activeBikes)}</IV_LKWValue>
                          <IV_LKWLabel>{t('TRANSIT_Bicycles')}</IV_LKWLabel>
                        </IV_LKWItem>
                      </IV_LKWLegend>
                    </>
                  );
                })()}
              </IV_HeroCardWide>

              {/* ===== LKW (breit, mit Bar) ===== */}
              <IV_HeroCardWide onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_HeroTruck'))} onMouseLeave={handleInfoLeave}>
                <IV_HeroHeader>
                  <IV_HeroIcon style={{ display: 'flex' }}><IvTruckIcon color={IV_COLORS.lkw} /></IV_HeroIcon>
                  <IV_HeroLabel style={{ fontSize: getHeroLabelFontSize(t('TRANSIT_Trucks')) }}>{t('TRANSIT_Trucks')}</IV_HeroLabel>
                </IV_HeroHeader>
                <IV_HeroValue>{formatNumber(vehicleStats.trucks || 0)}</IV_HeroValue>

                {/* LKW Bar: Import/Export/Intern */}
                {(() => {
                  const total = vehicleStats.trucks || 1;
                  const imp = vehicleStats.trucksImport || 0;
                  const exp = vehicleStats.trucksExport || 0;
                  const intern = vehicleStats.trucksIntern || 0;
                  const impPct = (imp / total) * 100;
                  const expPct = (exp / total) * 100;
                  const intPct = (intern / total) * 100;
                  return (
                    <>
                      <IV_LKWBar>
                        <IV_LKWSegment $width={impPct} $color={IV_COLORS.import} />
                        <IV_LKWSegment $width={expPct} $color={IV_COLORS.export} />
                        <IV_LKWSegment $width={intPct} $color={IV_COLORS.intern} />
                      </IV_LKWBar>
                      <IV_LKWLegend>
                        <IV_LKWItem>
                          <IV_LKWValue $color={IV_COLORS.import}>{imp}</IV_LKWValue>
                          <IV_LKWLabel>{t('TRANSIT_Import')}</IV_LKWLabel>
                        </IV_LKWItem>
                        <IV_LKWItem>
                          <IV_LKWValue $color={IV_COLORS.export}>{exp}</IV_LKWValue>
                          <IV_LKWLabel>{t('TRANSIT_Export')}</IV_LKWLabel>
                        </IV_LKWItem>
                        <IV_LKWItem>
                          <IV_LKWValue $color={IV_COLORS.intern}>{intern}</IV_LKWValue>
                          <IV_LKWLabel>{t('TRANSIT_Intern')}</IV_LKWLabel>
                        </IV_LKWItem>
                      </IV_LKWLegend>
                    </>
                  );
                })()}
              </IV_HeroCardWide>

              {/* ===== Service + Taxis (gestapelt) ===== */}
              <IV_StackedColumn>
                <IV_HeroCardHalf onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_HeroService'))} onMouseLeave={handleInfoLeave}>
                  <IV_HeroHeaderCompact>
                    <IV_HeroIcon style={{ display: 'flex' }}><IvServiceIcon color={IV_COLORS.service} /></IV_HeroIcon>
                    <IV_HeroLabel style={{ fontSize: getHeroLabelFontSize(t('TRANSIT_Service')) }}>{t('TRANSIT_Service')}</IV_HeroLabel>
                  </IV_HeroHeaderCompact>
                  <IV_HeroValueCompact>{formatNumber(vehicleStats.serviceVehicles || 0)}</IV_HeroValueCompact>
                </IV_HeroCardHalf>

                <IV_HeroCardHalf onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_HeroTaxi'))} onMouseLeave={handleInfoLeave}>
                  <IV_HeroHeaderCompact>
                    <IV_HeroIcon style={{ display: 'flex' }}><IvTaxiIcon color={IV_COLORS.taxi} /></IV_HeroIcon>
                    <IV_HeroLabel style={{ fontSize: getHeroLabelFontSize(t('TRANSIT_Taxis')) }}>{t('TRANSIT_Taxis')}</IV_HeroLabel>
                  </IV_HeroHeaderCompact>
                  <IV_HeroValueCompact>{formatNumber(vehicleStats.taxis || 0)}</IV_HeroValueCompact>
                </IV_HeroCardHalf>
              </IV_StackedColumn>

              {/* ===== Passagiere + Cargo (gestapelt) ===== */}
              <IV_StackedColumn>
                <IV_HeroCardHalf onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_HeroPassengers'))} onMouseLeave={handleInfoLeave}>
                  <IV_HeroHeaderCompact>
                    <div style={{ display: 'flex', alignItems: 'center' }}>
                      <IV_HeroIcon style={{ display: 'flex' }}><IvPassengersIcon color={IV_COLORS.passengers} /></IV_HeroIcon>
                      <IV_HeroLabel style={{ fontSize: getHeroLabelFontSize(t('TRANSIT_PassengersEnRoute')) }}>{t('TRANSIT_PassengersEnRoute')}</IV_HeroLabel>
                    </div>
                  </IV_HeroHeaderCompact>
                  <IV_HeroValueCompact>{formatNumber(vehicleStats.passengersEnRoute || 0)}</IV_HeroValueCompact>
                </IV_HeroCardHalf>

                <IV_HeroCardHalf onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_HeroCargo'))} onMouseLeave={handleInfoLeave}>
                  <IV_HeroHeaderCompact>
                    <div style={{ display: 'flex', alignItems: 'center' }}>
                      <IV_HeroIcon style={{ display: 'flex' }}><IvCargoIcon color={IV_COLORS.cargo} /></IV_HeroIcon>
                      <IV_HeroLabel style={{ fontSize: getHeroLabelFontSize(t('TRANSIT_CargoLoad')) }}>{t('TRANSIT_CargoLoad')}<IV_HeroLabelUnit> (t)</IV_HeroLabelUnit></IV_HeroLabel>
                    </div>
                  </IV_HeroHeaderCompact>
                  <IV_HeroValueCompact>{formatNumber(vehicleStats.cargoLoad || 0)}</IV_HeroValueCompact>
                </IV_HeroCardHalf>
              </IV_StackedColumn>
            </IV_HeroRow>

            {/* V417: Service Vehicles Section — ServiceSection + IV_ServiceGrid für Zentrierung */}
            <ServiceSection>
              <IV_ServiceHeader>
                <IV_ServiceTitle>{t('TRANSIT_ServiceVehicles')}</IV_ServiceTitle>
              </IV_ServiceHeader>
              <IV_ServiceGrid>
              {/* V445.2: onClick auf jeder ServiceCard -> oeffnet Vanilla-Baumenue fuer den Service-Typ.
                  onMouseEnter bleibt auf der Row (Hover-Info), onClick auf den einzelnen Karten. */}
              <ServiceRow onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_ServiceTile'))} onMouseLeave={handleInfoLeave}>
                <ServiceCardCompact onClick={() => handleServiceTileClick('ambulance')}>
                  <ServiceIconCompact><SvcAmbulanceIcon color={SERVICE_COLORS.ambulance} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.ambulances || 0} fleet={vehicleStats.ambulanceFleet || 0} color={SERVICE_COLORS.ambulance} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_Ambulances')) }}>{t('TRANSIT_Ambulances')}</ServiceLabelCompact>
                </ServiceCardCompact>
                <ServiceCardCompact onClick={() => handleServiceTileClick('police')}>
                  <ServiceIconCompact><SvcPoliceIcon color={SERVICE_COLORS.police} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.policeCars || 0} fleet={vehicleStats.policeFleet || 0} color={SERVICE_COLORS.police} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_PoliceCars')) }}>{t('TRANSIT_PoliceCars')}</ServiceLabelCompact>
                </ServiceCardCompact>
                <ServiceCardCompact onClick={() => handleServiceTileClick('fire')}>
                  <ServiceIconCompact><SvcFireIcon color={SERVICE_COLORS.fire} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.fireEngines || 0} fleet={vehicleStats.fireFleet || 0} color={SERVICE_COLORS.fire} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_FireEngines')) }}>{t('TRANSIT_FireEngines')}</ServiceLabelCompact>
                </ServiceCardCompact>
                <ServiceCardCompact onClick={() => handleServiceTileClick('garbage')}>
                  <ServiceIconCompact><SvcGarbageIcon color={SERVICE_COLORS.garbage} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.garbageTrucks || 0} fleet={vehicleStats.garbageFleet || 0} color={SERVICE_COLORS.garbage} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_GarbageTrucks')) }}>{t('TRANSIT_GarbageTrucks')}</ServiceLabelCompact>
                </ServiceCardCompact>
                <ServiceCardCompact onClick={() => handleServiceTileClick('maintenance')}>
                  <ServiceIconCompact><SvcMaintenanceIcon color={SERVICE_COLORS.maintenance} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.maintenanceVehicles || 0} fleet={vehicleStats.maintenanceFleet || 0} color={SERVICE_COLORS.maintenance} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_MaintenanceVehicles')) }}>{t('TRANSIT_MaintenanceVehicles')}</ServiceLabelCompact>
                </ServiceCardCompact>
                <ServiceCardCompact onClick={() => handleServiceTileClick('post')}>
                  <ServiceIconCompact><SvcPostIcon color={SERVICE_COLORS.post} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.postVans || 0} fleet={vehicleStats.postFleet || 0} color={SERVICE_COLORS.post} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_PostVans')) }}>{t('TRANSIT_PostVans')}</ServiceLabelCompact>
                </ServiceCardCompact>
                <ServiceCardCompact onClick={() => handleServiceTileClick('hearse')}>
                  <ServiceIconCompact><SvcHearseIcon color={SERVICE_COLORS.hearse} /></ServiceIconCompact>
                  <ServiceCardContent active={vehicleStats.hearses || 0} fleet={vehicleStats.hearseFleet || 0} color={SERVICE_COLORS.hearse} />
                  <ServiceLabelCompact style={{ fontSize: getServiceLabelFontSize(t('TRANSIT_Hearses')) }}>{t('TRANSIT_Hearses')}</ServiceLabelCompact>
                </ServiceCardCompact>
              </ServiceRow>
              {/* V444.20: Fahrzeug-Bedarfsleiste — "Wie viele Fahrzeuge braucht die Stadt?" — V445.0: echte Daten (vehicleStats.*Need)
                  V445.1: Zwei-Zustands-Konzept — Delta zur Flotte der Kachel (needView), Icon + Farbe wechseln:
                  BEDARF = Gauge (Amber/Rot, "+N"), GEDECKT = Gauge mit Haken (Grün, "−N" Reserve / "0").
                  Zuordnung zur Kachel über die Spaltenposition (gleiche Breite 119rem, gleiche Reihenfolge). */}
              {/* V445.2: Titel linksbündig, schlicht — Legende kommt UNTER die Zahlen-Row */}
              <div onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_FleetNeed'))} onMouseLeave={handleInfoLeave} style={{
                fontSize: '8rem', fontWeight: 600, color: 'rgba(255, 255, 255, 0.35)',
                textTransform: 'uppercase', letterSpacing: '0.5rem',
                marginTop: '8rem', marginBottom: '2rem',
                alignSelf: 'flex-start',
              }}>
                {t('TRANSIT_FleetNeed', 'Fleet Recommendation')}
              </div>
              <div style={{
                display: 'flex', flexDirection: 'row',
              }}>
                {[
                  { key: 'ambulance', bit: 0, need: vehicleStats.ambulanceNeed, fleet: vehicleStats.ambulanceFleet },
                  { key: 'police', bit: 1, need: vehicleStats.policeNeed, fleet: vehicleStats.policeFleet },
                  { key: 'fire', bit: 2, need: vehicleStats.fireNeed, fleet: vehicleStats.fireFleet },
                  { key: 'garbage', bit: 3, need: vehicleStats.garbageNeed, fleet: vehicleStats.garbageFleet },
                  { key: 'maintenance', bit: 4, need: vehicleStats.maintenanceNeed, fleet: vehicleStats.maintenanceFleet },
                  { key: 'post', bit: 5, need: vehicleStats.postNeed, fleet: vehicleStats.postFleet },
                  { key: 'hearse', bit: 6, need: vehicleStats.hearseNeed, fleet: vehicleStats.hearseFleet },
                ].map((svc, idx, arr) => {
                  // needMeasured: Bit i (SVC_*-Index = Kachel-Reihenfolge) = Modell gemessen; 0 = Fallback -> "≈"
                  const measured = (((vehicleStats.needMeasured || 0) >> svc.bit) & 1) === 1;
                  const view = needView(svc.need, svc.fleet, measured);
                  const dynFont = view.text.length > 4 ? '10rem' : '12rem';
                  const tileHover = view.state === 'none'
                    ? t('TRANSIT_HH_NeedLoading', 'Data is being collected. The demand analysis needs about one in-game hour.')
                    : t('TRANSIT_HH_FleetNeed');
                  return (
                    <div key={svc.key}
                      onMouseEnter={() => handleInfoHover(tileHover)} onMouseLeave={handleInfoLeave}
                      style={{
                      display: 'flex', flexDirection: 'column', alignItems: 'center', justifyContent: 'center',
                      width: '119rem', height: '44rem',
                      background: 'rgba(0, 0, 0, 0.15)',
                      border: '1rem solid rgba(255, 255, 255, 0.06)',
                      marginRight: idx < arr.length - 1 ? '8rem' : '0rem',
                      padding: '3rem 0',
                    }}>
                      {view.state === 'none'
                        ? <NeedTimerIcon color={view.color} />
                        : view.state === 'covered'
                        ? <NeedCoveredGaugeCheckIcon color={view.color} />
                        : <NeedGaugeIcon color={view.color} />}
                      {view.state !== 'none' && (
                        <span style={{ fontSize: dynFont, fontWeight: 700, color: view.color, marginTop: '2rem' }}>
                          {view.text}
                        </span>
                      )}
                    </div>
                  );
                })}
              </div>
              {/* V445.2: Farblegende unter der Bedarfsleiste — quadratische Indikatoren (TTE Live-Dot-Muster, eckig) */}
              <div style={{ display: 'flex', flexDirection: 'row', alignItems: 'center', alignSelf: 'flex-start', marginTop: '4rem', marginBottom: '4rem' }}>
                <div style={{ width: '6rem', height: '6rem', background: NEED_COLORS.covered, marginRight: '4rem', flexShrink: 0 }} />
                <span style={{ fontSize: '8rem', color: 'rgba(255, 255, 255, 0.45)', marginRight: '12rem' }}>{t('TRANSIT_NeedCovered', 'Covered')}</span>
                <div style={{ width: '6rem', height: '6rem', background: NEED_COLORS.short, marginRight: '4rem', flexShrink: 0 }} />
                <span style={{ fontSize: '8rem', color: 'rgba(255, 255, 255, 0.45)', marginRight: '12rem' }}>{t('TRANSIT_NeedShort', 'Shortage')}</span>
                <div style={{ width: '6rem', height: '6rem', background: NEED_COLORS.critical, marginRight: '4rem', flexShrink: 0 }} />
                <span style={{ fontSize: '8rem', color: 'rgba(255, 255, 255, 0.45)' }}>{t('TRANSIT_NeedCritical', 'Critical')}</span>
              </div>
              </IV_ServiceGrid>
            </ServiceSection>

            {/* V418.2: 24h Chart — nach unten verschoben */}
            <IV_ChartWrap>
              <IV_ChartStatsRow>
                {/* Chart links */}
                <IV_ChartContainer onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_Chart24h'))} onMouseLeave={handleInfoLeave}>
                  <ChartHeader>
                    <ChartTitle>{t('TRANSIT_24hTrendAll')}</ChartTitle>
                  </ChartHeader>
                  <IV_Chart24h
                    data={vehicleStats.history || []}
                    color={IV_COLORS.active}
                    height={160}
                    width={578}
                    nowLabel={t('TRANSIT_Now')}
                  />
                </IV_ChartContainer>

                {/* Stats rechts */}
                <IV_StatsContainer>
                  {/* V418.9: Nur Straßenzustand, vereinfacht */}
                  {(() => {
                    // V426.92 (G-2): Backend-Default ist 100 (m_CachedRoadCondition, VehicleStatsSystem)
                    // → konsistenter Fallback bei noch fehlenden Daten (Panel gerade geöffnet) statt Magic-87.
                    const roadCondition = vehicleStats.roadCondition ?? 100;
                    return (
                      <IV_GaugeCard onMouseEnter={() => handleInfoHover(t('TRANSIT_HH_RoadCondition'))} onMouseLeave={handleInfoLeave}>
                        <IV_GaugeTitle>{t('TRANSIT_RoadCondition')}</IV_GaugeTitle>
                        <IV_GaugeBarWrap>
                          <IV_GaugeMarker $position={roadCondition} />
                        </IV_GaugeBarWrap>
                        <IV_GaugeScale>
                          <span>0%</span>
                          <span>50%</span>
                          <span>100%</span>
                        </IV_GaugeScale>
                        <IV_GaugeValue style={{ color: getGaugeColor(roadCondition) }}>
                          {roadCondition}<IV_GaugePercent>%</IV_GaugePercent>
                        </IV_GaugeValue>
                      </IV_GaugeCard>
                    );
                  })()}
                </IV_StatsContainer>
              </IV_ChartStatsRow>
            </IV_ChartWrap>
        </div>
        )}

        {/* ============ INTERSECTIONS TAB ============ */}
        {activeTab === 'intersections' && (
          <IntersectionOverview t={t} />
        )}
      </Scrollable>
    </PanelContainer>
  );
}

export { TransitOperationsPanel };
