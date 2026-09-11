// V426.09: Intersection Overview Tab
// Styled components copied verbatim from transit-operations/index.tsx (Cohtml-tested patterns)
import React, { useState, useMemo, useCallback, useRef, useEffect } from 'react';
import styled from 'styled-components';
import { bindValue, useValue, trigger } from 'cs2/api';

// ========================================
// Constants (copied from transit-operations/index.tsx)
// ========================================

const CHART_GREEN = 'rgba(100, 210, 160, 0.9)';
// V426.41: CHART_GREEN_GLOW entfernt (Glow-Linie eliminiert, IV-Convention)
const GW_GREEN = '#4ade80';  // V426.33: Established Green Wave accent color

// V426.94 (B4-1): Inkrementelle Paginierung statt Voll-Render aller Kreuzungen.
// Begründung gegen echtes Windowing: die Zeilen haben VARIABLE Höhe (kollabiert vs. expandiert,
// siehe IntersectionDetails) → Fixed-Height-Windowing würde die Scroll-/Offset-Mathematik verfälschen
// (sichtbarer Bug). Korrektes Variable-Height-Windowing bräuchte Laufzeit-Höhenmessung (offsetHeight/
// onScroll), deren Zuverlässigkeit in Cohtml/Gameface unsicher ist und hier nicht testbar war.
// Paginierung kappt die DOM-Knoten zuverlässig (300 → max IO_PAGE_SIZE) OHNE Cohtml-Annahmen und
// erhält Sortierung/Klick/Hover/Nickname/Expand vollständig.
const IO_PAGE_SIZE = 50;

// V426.52: GWDot entfernt — GW-Status jetzt als dezenter Hintergrund-Tint auf IntersectionItem

// V426.57: Padding 3rem 5rem → bündig mit NameTile, Map-Pins in Flucht
const IdTile = styled.span`
  display: flex;
  flex-direction: row;
  align-items: center;
  width: 100%;
  padding: 3rem 5rem;
  background: rgba(255, 255, 255, 0.05);
  cursor: pointer;
  overflow: hidden;
  white-space: nowrap;
  &:hover { background: rgba(255, 255, 255, 0.10); }
`;

// V426.55: Map-Pin Icon (ersetzt Fadenkreuz — konsistenter mit "Ort")
const IconMapPin12 = ({ color = 'rgba(255,255,255,0.6)' }: { color?: string }) => (
  <svg width="12" height="14" viewBox="0 0 12 16" fill="none" xmlns="http://www.w3.org/2000/svg" style={{ flexShrink: 0, marginRight: '3rem' }}>
    <path d="M6 0C2.7 0 0 2.7 0 6c0 4.5 6 10 6 10s6-5.5 6-10c0-3.3-2.7-6-6-6zm0 8a2 2 0 110-4 2 2 0 010 4z" fill={color} stroke="none"/>
  </svg>
);
const OPS_AMBER_LIGHT = 'rgba(255, 190, 80, 1)';
const OPS_AMBER = 'rgba(255, 160, 50, 1)';

// V426.58: cursor + hover auf GANZEM Feld (nicht nur auf Text)
const NameTile = styled.span`
  display: flex;
  flex-direction: row;
  align-items: center;
  width: 100%;
  padding: 3rem 5rem;
  margin-top: 2rem;
  background: rgba(0, 0, 0, 0.08);
  min-height: 16rem;
  cursor: pointer;
  &:hover { background: rgba(0, 0, 0, 0.03); }
`;

// V426.58: text-overflow:ellipsis bei langen Namen + flex:1/min-width:0 für Schrumpfung
// V426.72: font-style: italic ENTFERNT — Cohtml rendert Non-Latin (Kyrillisch, CJK, Hangul)
// bei kleinen Größen + italic als Tofu-Boxes. Placeholder nur über Opazität unterschieden.
const NicknameText = styled.span<{ $placeholder?: boolean }>`
  font-size: 9rem;
  color: ${(p: { $placeholder?: boolean }) => p.$placeholder ? 'rgba(255, 255, 255, 0.20)' : 'rgba(255, 255, 255, 0.70)'};
  cursor: pointer;
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
  flex: 1;
  min-width: 0;
  &:hover { color: rgba(255, 255, 255, 0.85); }
`;

// V426.53: Nickname-Input (Inline-Edit)
const NicknameInput = styled.input`
  font-size: 8rem;
  color: rgba(255, 255, 255, 0.9);
  background: rgba(0, 0, 0, 0.4);
  border: 1rem solid ${OPS_AMBER};
  padding: 1rem 4rem;
  outline: none;
  width: 100%;
`;

// V400.23: Extended spacing system (copied from transit-operations)
const SP = {
  xs: '4rem',
  sm: '8rem',
  md: '12rem',
  lg: '16rem',
  xl: '24rem',
  xxl: '32rem',
};

// V426.40: Breite optimiert — Panel fast voll gefüllt (wie ÖPNV)
// Divider: nur margin-right (12rem) ist outside (border-box: padding inside width)
// Total: 832rem + 2×12 Divider-Margin = 856rem
// + Row padding (36rem) + List padding (32rem) = 924rem von 930rem Panel (6rem Gap)
const COL_IO = {
  id: 85,          // V426.51: Teleport-Button + Entity-ID (war 75)
  vph: 90,         // "18,673"
  phases: 55,      // "4"
  arms: 55,        // "3"
  flow: 96,        // "Hoch" / "Normal" / "Niedrig" (extra 6rem = Spacing zum Chart)
  chart: 300,      // V426.51: MiniBarChart (kompensiert Teleport-Button in ID)
  trend: 85,       // "▲ 55%"
  expand: 32,      // [+]/[-] button
};

// ========================================
// Binding (V426.08 backend)
// ========================================

const intersectionData$ = bindValue<string>('C2VM.TLE', 'GetIntersectionOverview', '[]');

// ========================================
// Types & Helpers (copied from transit-operations/index.tsx)
// ========================================

type TrendDir = 'up' | 'down' | 'stable';

// V426.69: Schwelle auf ±5% erhöht — unter 5% ist normales Rauschen, kein Trend
const getTrendDir = (trendPercent: number): TrendDir => {
  if (trendPercent > 5) return 'up';
  if (trendPercent < -5) return 'down';
  return 'stable';
};

const getTrendArrow = (d: TrendDir): string => {
  if (d === 'up') return '▲';
  if (d === 'down') return '▼';
  return '●';
};

const getTrendColor = (d: TrendDir): string => {
  if (d === 'up') return '#22C55E';
  if (d === 'down') return '#EF4444';
  return '#6B7280';
};

// Flow color helper (from traffic-panel FlowIndicator palette)
// V426.76: Natural Sort — funktioniert ohne Intl.Collator (Cohtml hat kein Intl)
// Splittet Strings in numerische/nicht-numerische Teile und vergleicht separat.
// "Bus 2" < "Bus 10", "A1c" < "A9c" < "D9c", case-insensitive.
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

const getFlowColor = (fs: string): string => {
  if (fs === 'high') return 'rgba(200, 60, 60, 0.8)';
  if (fs === 'medium') return 'rgba(200, 160, 40, 0.8)';
  return 'rgba(60, 160, 80, 0.8)';
};

// V426.72: Dynamische Toggle-Schriftgröße für lange Locale-Labels (Pattern: getServiceLabelFontSize)
// Container: 60rem, Default: 8rem. Stufen: ≤8 Zeichen → 8rem, ≤10 → 7rem, >10 → 6rem.
const getToggleFontSize = (text: string): string | undefined => {
  const len = text.length;
  if (len <= 8) return undefined; // Default 8rem aus styled-component
  if (len <= 10) return '7rem';
  return '6rem';
};

// V426.43: Dynamische Font-Reduktion für Header (Pattern: getHeroLabelFontSize)
const getHeaderFontSize = (text: string, colWidth: number): string | undefined => {
  const estWidth = text.length * 6.5 + Math.max(0, text.length - 1) * 0.5;
  if (estWidth <= colWidth * 0.85) return undefined;
  if (estWidth <= colWidth) return '9rem';
  return '8rem';
};

// ========================================
// Data type (matches V426.08 JSON keys)
// ========================================

interface IntersectionEntry {
  ei: number;   // Entity index
  ev: number;   // V426.51: Entity version (for camera navigation)
  il?: string;  // V426.53: Intersection label (nickname)
  vph: number;  // Current VPH
  pc: number;   // Phase count
  ac: number;   // Arm count
  fs: string;   // Flow status
  tp: number;   // Trend percent
  hd: number[]; // 48-sample history
  wv: number;   // V426.48: Waiting vehicles on incoming lanes
  gw: boolean;  // V426.33: Green Wave membership
  gn?: string;  // V426.33: GW group name (only if gw=true)
  go?: number;  // V426.33: GW offset seconds (only if gw=true)
  dp?: number;  // V442.75: DynPhase mode (1=Coarse, 2=Standard, 3=Precise; absent/0 = off)
}

// ========================================
// Styled Components
// Copied verbatim from transit-operations/index.tsx — DO NOT REDESIGN
// ========================================

// V426.43: $gwActive entfernt — GW-Indikator jetzt als GWDot in ID-Zelle
// V426.52: $gwActive steuert dezenten grünen Hintergrund-Tint für Green-Wave-Kreuzungen
const IntersectionItem = styled.div<{ $borderColor?: string; $gwActive?: boolean }>`
  background: ${(p: { $gwActive?: boolean }) => p.$gwActive
    ? 'linear-gradient(90deg, rgba(74, 222, 128, 0.08), rgba(74, 222, 128, 0.04))'
    : 'linear-gradient(90deg, rgba(0, 0, 0, 0.3), rgba(0, 0, 0, 0.2))'};
  border-radius: 0;
  border: 1rem solid rgba(255, 255, 255, 0.04);
  border-left: 3rem solid ${(p: { $borderColor?: string }) => p.$borderColor || 'rgba(60, 160, 80, 0.8)'};
  border-top: 3rem solid ${(p: { $borderColor?: string }) => p.$borderColor || 'rgba(60, 160, 80, 0.8)'};
  border-right: 1rem solid rgba(255, 255, 255, 0.04);
  margin-bottom: ${SP.xs};
  &:last-child {
    border-bottom: none;
    margin-bottom: 0;
  }
`;

// LineRow → IntersectionRow (identical CSS)
const IntersectionRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 12rem 18rem;
  cursor: pointer;
  &:hover {
    background: rgba(255, 255, 255, 0.04);
  }
`;

// ValueCell (identical)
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

// ExpandIcon (identical)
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

// V426.31: Äußerer Container — begrenzt Gesamthöhe, fixiert Header
// Pattern: identisch mit LineListWrapper im ÖPNV-Tab
const IOContainer = styled.div`
  display: flex;
  flex-direction: column;
  max-height: 520rem;
`;

// V426.32: Scrollbare Liste — Padding wie ÖPNV LineList
// V426.40: Asymmetrisches Padding — mehr Abstand oben (Header→Items), kompakt unten
const IntersectionList = styled.div`
  display: flex;
  flex-direction: column;
  flex: 1;
  overflow-y: auto;
  padding: ${SP.md} ${SP.lg} ${SP.sm} ${SP.lg};
`;

// V426.94 (B4-1): "Weitere laden"-Leiste am Listenende (Cohtml-sicher: kein gap/border-radius/fixed)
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
  border-radius: 0;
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

// V426.32: Column header — identisch mit ÖPNV LineListHeader
// padding-left 21rem kompensiert IntersectionItem border-left (3rem)
// margin: 0 16rem = IntersectionList horizontal padding
// V426.37: Font-Properties nach HeaderCell verschoben (Sort-Interaktion)
const HeaderRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 10rem 18rem 10rem 21rem;
  margin: 0 ${SP.lg};
  background: linear-gradient(90deg, rgba(0, 0, 0, 0.5), rgba(0, 0, 0, 0.35));
  border-radius: 0;
  border-bottom: 1rem solid rgba(255, 255, 255, 0.1);
  flex-shrink: 0;
`;

// V426.37: HeaderCell — sortierbare Spaltenüberschrift (Pattern: ÖPNV HeaderCell)
const HeaderCell = styled.div<{ $width: number; $align?: string; $divider?: boolean; $sortable?: boolean; $active?: boolean }>`
  width: ${(p: { $width: number }) => p.$width}rem;
  flex-shrink: 0;
  padding-right: ${(p: { $divider?: boolean }) => p.$divider ? '12rem' : '0'};
  margin-right: ${(p: { $divider?: boolean }) => p.$divider ? '12rem' : '0'};
  border-right: ${(p: { $divider?: boolean }) => p.$divider ? '1rem solid rgba(255, 255, 255, 0.12)' : 'none'};
  cursor: ${(p: { $sortable?: boolean }) => p.$sortable ? 'pointer' : 'default'};
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: ${(p: { $align?: string }) => p.$align === 'center' ? 'center' : 'flex-start'};
  font-size: 10rem;
  font-weight: 700;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  color: ${(p: { $active?: boolean }) => p.$active ? OPS_AMBER_LIGHT : 'rgba(255, 255, 255, 0.5)'};
  &:hover {
    color: ${(p: { $sortable?: boolean }) => p.$sortable ? 'rgba(255, 255, 255, 0.8)' : 'rgba(255, 255, 255, 0.5)'};
  }
`;

// V426.68: SVG Sort Icon (Material Design chevron paths, Apache 2.0)
// Feste 8×8rem → kein Layout-Shift, font-unabhängig
// V443.19: marginRight ersetzt gap:5rem auf HeaderCell (Cohtml-gap-Fix)
const SortIcon = ({ active, asc }: { active?: boolean; asc?: boolean }) => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill="none" style={{ flexShrink: 0, marginRight: '5rem' }}>
    <path d={asc ? "M7.41,15.41L12,10.83L16.59,15.41L18,14L12,8L6,14L7.41,15.41Z" : "M7.41,8.58L12,13.17L16.59,8.58L18,10L12,16L6,10L7.41,8.58Z"} fill={active ? OPS_AMBER : 'rgba(255, 255, 255, 0.35)'} />
  </svg>
);

// V426.38: Padding komprimiert (SP.xl→SP.md, spart 24rem)
const IntersectionDetails = styled.div`
  padding: ${SP.md};
  background: linear-gradient(180deg, rgba(30, 40, 55, 0.6), rgba(25, 35, 50, 0.5));
  border-top: 1rem solid rgba(255, 255, 255, 0.08);
  margin-top: ${SP.xs};
`;

// V426.38: Padding + Margin komprimiert (spart 20rem)
const ChartContainer = styled.div`
  background: linear-gradient(180deg, rgba(0, 0, 0, 0.2), rgba(0, 0, 0, 0.1));
  border-radius: 0;
  padding: ${SP.lg};
  margin-top: ${SP.sm};
  border: 1rem solid rgba(255, 255, 255, 0.06);
`;

// V426.43: margin-bottom für Abstand zur HeaderRow
// V443.19: gap entfernt (Cohtml). Kinder haben flex:1 → Padding genuegt.
const StatsRow = styled.div`
  display: flex;
  padding: ${SP.xs} ${SP.md};
  margin-bottom: ${SP.sm};
  background: rgba(0, 0, 0, 0.12);
`;

// MiniStat (identical)
const MiniStat = styled.div`
  flex: 1;
  text-align: center;
  padding: ${SP.xs};
`;

// MiniStatVal (identical)
const MiniStatVal = styled.div<{ $color?: string }>`
  font-size: 1.1em;
  font-weight: 700;
  color: ${(p: { $color?: string }) => p.$color || OPS_AMBER_LIGHT};
`;

// MiniStatLbl (identical)
const MiniStatLbl = styled.div`
  font-size: 0.6em;
  color: rgba(255, 255, 255, 0.7); /* V426.96: 0.4 → 0.7 — die 3 Hero-Stat-Labels waren bei 40% schlecht lesbar */
  text-transform: uppercase;
`;

// TrendBadge (identical)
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

// V426.32: Fixed-width wrapper für TrendBadge in der kompakten Zeile
// Pattern: identisch mit ÖPNV OccWrap (transit-operations/index.tsx)
const TrendCell = styled.div`
  width: ${COL_IO.trend}rem;
  flex-shrink: 0;
  display: flex;
  align-items: center;
  justify-content: center;
`;

// ========================================
// V426.33: Detail Tile Icons (16×16, copied from transit-operations — license-safe)
// ========================================

const IconCar16 = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M19 17h2c.6 0 1-.4 1-1v-3c0-.9-.7-1.7-1.5-1.9L18 10l-2.5-4.5A2 2 0 0013.8 4H10a2 2 0 00-1.7 1L6 9l-2.5 1.1A2 2 0 002 12v4c0 .6.4 1 1 1h2"/>
    <circle cx="7" cy="17" r="2"/>
    <circle cx="17" cy="17" r="2"/>
  </svg>
);

const IconChart16 = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M3 3v18h18"/>
    <path d="M18 17V9"/>
    <path d="M13 17V5"/>
    <path d="M8 17v-3"/>
  </svg>
);

const IconTrafficLight16 = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="1.5">
    <rect x="6" y="2" width="12" height="20"/>
    <circle cx="12" cy="7" r="2" fill="#ef4444"/>
    <circle cx="12" cy="12" r="2" fill="#fbbf24"/>
    <circle cx="12" cy="17" r="2" fill={GW_GREEN}/>
  </svg>
);

// V426.48: IconIntersection16 entfernt (ersetzt durch IconHourglass16)
const IconGauge16 = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M12 2a10 10 0 1 0 10 10"/>
    <path d="M12 12l4-4"/>
    <circle cx="12" cy="12" r="2" fill={color}/>
  </svg>
);
// V426.48: Hourglass icon for waiting vehicles
const IconHourglass16 = ({ color = '#ffffff' }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M5 22h14"/>
    <path d="M5 2h14"/>
    <path d="M17 22v-4.172a2 2 0 00-.586-1.414L12 12l-4.414 4.414A2 2 0 007 17.828V22"/>
    <path d="M7 2v4.172a2 2 0 00.586 1.414L12 12l4.414-4.414A2 2 0 0017 6.172V2"/>
  </svg>
);

// V443.15 B: Einheitliches GW-Icon (18er-viewBox, Welle + 3 Punkte).
const IconGreenWave16 = ({ color = GW_GREEN }: { color?: string }) => (
  <svg width="16" height="16" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
    <path d="M2 9 C 4.4 4.4, 6.6 4.4, 9 9 C 11.4 13.6, 13.6 13.6, 16 9"
      stroke={color} strokeWidth="1.5" strokeLinecap="round" fill="none" />
    <circle cx="2" cy="9" r="1.5" fill={color} />
    <circle cx="9" cy="9" r="1.5" fill={color} />
    <circle cx="16" cy="9" r="1.5" fill={color} />
  </svg>
);

// V442.75: DynPhase-Indikator "Adaptive Equalizer" — drei Balken verschiedener Höhe
// (= Phasenlängen, dynamisch) + Bogen-Pfeil (= Regelkreis/Selbstjustierung)
const IconDynPhase12 = ({ color = OPS_AMBER_LIGHT }: { color?: string }) => (
  <svg width="12" height="12" viewBox="0 0 16 16" fill="none" xmlns="http://www.w3.org/2000/svg" style={{ flexShrink: 0, marginLeft: '4rem' }}>
    <path d="M3 3.5 C3 1 13 1 13 3.5" stroke={color} strokeWidth="1.2" fill="none" strokeLinecap="round" opacity="0.5"/>
    <path d="M11.5 2 L13 3.5 L11.5 4.8" stroke={color} strokeWidth="1" fill="none" strokeLinecap="round" strokeLinejoin="round" opacity="0.5"/>
    <rect x="1.5" y="7.5" width="3" height="7" fill={color} opacity="0.85"/>
    <rect x="6.5" y="5" width="3" height="9.5" fill={color}/>
    <rect x="11.5" y="10" width="3" height="4.5" fill={color} opacity="0.7"/>
  </svg>
);

// ========================================
// V426.33: Detail Tile Styled Components (Pattern: OV_StatTile aus transit-operations)
// ========================================

// V426.38: margin-bottom komprimiert (SP.md→SP.sm, spart 4rem)
const DetailTileContainer = styled.div`
  display: flex;
  flex-direction: row;
  background: linear-gradient(135deg, rgba(0, 0, 0, 0.15), rgba(0, 0, 0, 0.08));
  border: 1rem solid rgba(100, 210, 160, 0.2);
  margin-bottom: ${SP.sm};
`;

const DetailTile = styled.div<{ $isLast?: boolean }>`
  flex: 1;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: ${SP.sm} ${SP.xs};
  border-right: ${(p: { $isLast?: boolean }) => p.$isLast ? 'none' : '1rem solid rgba(255, 255, 255, 0.06)'};
`;

const DetailTileIcon = styled.div`
  margin-bottom: ${SP.xs};
  opacity: 0.8;
`;

const DetailTileValue = styled.div<{ $color?: string }>`
  font-size: 1.1em;
  font-weight: 700;
  color: ${(p: { $color?: string }) => p.$color || OPS_AMBER_LIGHT};
  margin-bottom: 2rem;
`;

const DetailTileLabel = styled.div`
  font-size: 0.55em;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.3rem;
`;

// V426.33: GW Info Row (nur wenn gw === true, zwischen Tiles und Chart)
// V426.40: margin-bottom entfernt → symmetrisches Spacing (8rem oben + 8rem unten via ChartContainer margin-top)
const GWInfoRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: ${SP.sm} ${SP.md};
  background: rgba(74, 222, 128, 0.06);
  border-left: 3rem solid ${GW_GREEN};
`;

const GWInfoText = styled.span`
  font-size: 0.85em;
  color: rgba(255, 255, 255, 0.7);
  margin-left: ${SP.sm};
`;

const GWInfoValue = styled.span`
  font-size: 0.85em;
  font-weight: 600;
  color: ${GW_GREEN};
  margin-left: ${SP.xs};
`;

// EmptyState (identical)
const EmptyState = styled.div`
  text-align: center;
  padding: 32rem 16rem;
  color: var(--textColorDim);
  font-size: 0.85em;
`;

// V426.32: Breite an COL_IO.flow angepasst
// V426.52: Feste Badge-Breite (~85% der flow-Spalte) + Ellipsis bei Overflow
const FlowBadge = styled.span<{ $status: string }>`
  font-size: 10rem;
  font-weight: 700;
  padding: 2rem 6rem;
  text-align: center;
  width: ${COL_IO.flow - 14}rem;
  flex-shrink: 0;
  overflow: hidden;
  white-space: nowrap;
  color: ${(p: { $status: string }) => getFlowColor(p.$status)};
  background: ${(p: { $status: string }) => {
    if (p.$status === 'high') return 'rgba(200, 60, 60, 0.15)';
    if (p.$status === 'medium') return 'rgba(200, 160, 40, 0.15)';
    return 'rgba(60, 160, 80, 0.15)';
  }};
  border: 1rem solid ${(p: { $status: string }) => getFlowColor(p.$status)};
`;

// AreaChart supporting components (copied from transit-operations/index.tsx)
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
  min-width: 48rem;
`;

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

const ChartDivider = styled.div<{ $pos: number }>`
  position: absolute;
  left: ${p => p.$pos}%;
  top: 0;
  bottom: 0;
  width: 1rem;
  background: rgba(255, 255, 255, 0.15);
`;

// ========================================
// V426.36: MiniBarChart — 1:1 ÖPNV Pattern (transit-operations/index.tsx)
// Styled Components + React Component
// ========================================

const MiniBarWrapper = styled.div`
  width: ${COL_IO.chart}rem;
  flex-shrink: 0;
  height: 40rem;
  display: flex;
  flex-direction: row;
  background: rgba(0, 0, 0, 0.25);
  border-radius: 0;
  padding: 0;
  border: 1rem solid rgba(255, 255, 255, 0.08);
`;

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

const MiniBarChartArea = styled.div`
  flex: 1;
  display: flex;
  flex-direction: row;
  align-items: flex-end;
  padding: 2rem;
  border-left: 1rem solid rgba(255, 255, 255, 0.08);
  background:
    linear-gradient(rgba(255,255,255,0.04) 1px, transparent 1px),
    linear-gradient(90deg, rgba(255,255,255,0.04) 1px, transparent 1px);
  background-size: 25% 50%, 25% 50%;
`;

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

// V443.19 (P1-Leak-Fix): identisch zu transit-operations — inline-style statt styled-prop.
// V443.19 (P1-Leak-Fix): inline-style statt styled-prop. Bars kleben (kein margin — gewollt).
// V443.23: Hybrid — statische Props als CSS-Klasse, dynamische als inline-style (kein Leak).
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

// V426.36: MiniBarChart Component (adapted from ÖPNV transit-operations)
// Shows last 8 history samples (4h) + 1 live value = 9 bars
const MiniBarChart = React.memo(function MiniBarChart({
  data,
  currentValue,
  color = CHART_GREEN,
}: {
  data: number[];
  currentValue?: number;
  color?: string;
}) {
  if (!data || data.length < 2) {
    return (
      <MiniBarWrapper>
        <MiniBarEmpty>
          {data && data.length === 1 ? '...' : '--'}
        </MiniBarEmpty>
      </MiniBarWrapper>
    );
  }

  const liveValue = currentValue ?? 0;
  const allData = [...data, liveValue];
  const displayData = allData.slice(-9);

  const hasData = displayData.some(v => v > 0);

  if (!hasData) {
    return (
      <MiniBarWrapper>
        <MiniBarEmpty>{'--'}</MiniBarEmpty>
      </MiniBarWrapper>
    );
  }

  const maxVal = Math.max(...displayData, 1);
  let chartMax: number;
  if (maxVal <= 10) {
    chartMax = Math.ceil(maxVal / 5) * 5 || 5;
  } else if (maxVal <= 50) {
    chartMax = Math.ceil(maxVal / 10) * 10 || 10;
  } else if (maxVal <= 200) {
    chartMax = Math.ceil(maxVal / 25) * 25 || 25;
  } else if (maxVal <= 1000) {
    chartMax = Math.ceil(maxVal / 50) * 50 || 50;
  } else if (maxVal <= 5000) {
    chartMax = Math.ceil(maxVal / 100) * 100 || 100;
  } else {
    chartMax = Math.ceil(maxVal / 500) * 500 || 500;
  }

  return (
    <MiniBarWrapper>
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
// V426.66: Chart Smoothing Toggle (Pattern 1:1 aus traffic-panel/index.tsx)
// ========================================
const IOChartToggleWrapper = styled.div`
  display: flex;
  align-items: center;
  cursor: pointer;
`;

// V426.72: text-transform entfernt (Locale-Werte bereits korrekt formatiert).
// overflow als Sicherheitsnetz. Schriftgröße wird dynamisch per inline-style gesetzt.
const IOChartToggleOption = styled.div<{ $active: boolean }>`
  display: flex;
  align-items: center;
  justify-content: center;
  height: 18rem;
  width: 60rem;
  font-size: 8rem;
  font-weight: 600;
  letter-spacing: 0.3rem;
  overflow: hidden;
  white-space: nowrap;
  color: ${p => p.$active ? 'rgba(255, 255, 255, 0.95)' : 'rgba(255, 255, 255, 0.35)'};
  background: ${p => p.$active ? 'rgba(30, 144, 83, 0.4)' : 'rgba(255, 255, 255, 0.05)'};
  border: 1rem solid ${p => p.$active ? 'rgba(30, 144, 83, 0.6)' : 'rgba(255, 255, 255, 0.08)'};
  transition: background 0.2s, border-color 0.2s, color 0.2s;
`;

const IOChartToggleTrack = styled.div<{ $active: boolean }>`
  position: relative;
  width: 32rem;
  height: 18rem;
  margin-left: 6rem;
  background: ${p => p.$active ? 'rgba(30, 144, 83, 0.6)' : 'rgba(0, 0, 0, 0.3)'};
  border: 1rem solid ${p => p.$active ? 'rgba(30, 144, 83, 0.8)' : 'rgba(255, 255, 255, 0.15)'};
  flex-shrink: 0;
  transition: background 0.2s, border-color 0.2s;
`;

const IOChartToggleKnob = styled.div<{ $active: boolean }>`
  position: absolute;
  top: 2rem;
  left: ${p => p.$active ? '16rem' : '2rem'};
  width: 12rem;
  height: 12rem;
  background: ${p => p.$active ? '#ffffff' : 'rgba(255, 255, 255, 0.8)'};
  transition: left 0.2s, background 0.2s;
`;

// V426.66: Per-intersection smoothing state (session-persistent, module-level)
const perIOSmoothing = new Map<number, boolean>();

// V426.66: Header-Zeile über dem Chart (Title links, Toggle rechts)
const IOChartHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: flex-end;
  margin-bottom: 4rem;
  padding: 0 8rem;
`;

// ========================================
// IntersectionChart — AreaChart adapted: flash logic removed, 48-slot scale
// ========================================

interface IntersectionChartProps {
  data: number[];
  height?: number;
  t?: (key: string, fallback?: string) => string;
  smoothed?: boolean; // V426.66
}

const IntersectionChart = React.memo(function IntersectionChart({
  data,
  height = 100,
  t,
  smoothed = true, // V426.66: Default geglättet
}: IntersectionChartProps) {
  const color = CHART_GREEN;

  // 48-slot scale for 24h × 30min history
  const TOTAL_SLOTS = 48;

  const validData = data && data.length > 0 ? data : [];
  const displayData = validData.length > TOTAL_SLOTS
    ? validData.slice(-TOTAL_SLOTS)
    : validData;
  const dataStartSlot = Math.max(0, TOTAL_SLOTS - displayData.length);

  const hasData = displayData.length > 0 && displayData.some(v => v > 0);

  const width = 640;
  const chartHeight = height;

  const maxVal = Math.max(...(hasData ? displayData.filter(v => v >= 0) : [100]), 1);
  let chartMax: number;
  if (maxVal <= 10) {
    chartMax = Math.ceil(maxVal / 5) * 5 || 5;
  } else if (maxVal <= 50) {
    chartMax = Math.ceil(maxVal / 10) * 10 || 10;
  } else if (maxVal <= 200) {
    chartMax = Math.ceil(maxVal / 25) * 25 || 25;
  } else if (maxVal <= 1000) {
    chartMax = Math.ceil(maxVal / 50) * 50 || 50;
  } else if (maxVal <= 5000) {
    chartMax = Math.ceil(maxVal / 100) * 100 || 100;
  } else {
    chartMax = Math.ceil(maxVal / 500) * 500 || 500;
  }
  const chartMid = Math.round(chartMax / 2);

  let points = '';
  if (hasData && displayData.length >= 1) {
    // V426.66: Smoothing via MAX-Window (step=4 bei geglättet, step=1 bei Rohdaten)
    // Pattern 1:1 aus Sparkline in traffic-panel/index.tsx
    const step = smoothed ? 4 : 1;
    const ptArray: string[] = [];
    for (let i = 0; i < displayData.length; i += step) {
      let maxVal = displayData[i];
      if (step > 1) {
        const windowEnd = Math.min(i + step, displayData.length);
        for (let j = i + 1; j < windowEnd; j++) {
          if (displayData[j] > maxVal) maxVal = displayData[j];
        }
      }
      const slot = dataStartSlot + i;
      const x = (slot / (TOTAL_SLOTS - 1)) * width;
      const y = chartHeight - (maxVal / chartMax) * chartHeight;
      ptArray.push(`${x},${y}`);
    }
    // Letzten Datenpunkt immer einschließen (aktuellster Wert)
    if (step > 1 && displayData.length > 0 && (displayData.length - 1) % step !== 0) {
      const lastIdx = displayData.length - 1;
      const lastSlot = dataStartSlot + lastIdx;
      const lastX = (lastSlot / (TOTAL_SLOTS - 1)) * width;
      const lastY = chartHeight - (displayData[lastIdx] / chartMax) * chartHeight;
      ptArray.push(`${lastX},${lastY}`);
    }
    points = ptArray.join(' ');

    if (displayData.length === 1) {
      const y = chartHeight - (displayData[0] / chartMax) * chartHeight;
      const x1 = ((TOTAL_SLOTS - 2) / (TOTAL_SLOTS - 1)) * width;
      const x2 = width;
      points = `${x1},${y} ${x2},${y}`;
    }
  }

  // V426.20: Area fill — X-Koordinaten aus points extrahieren (funktioniert für alle Fälle)
  let areaPoints = '';
  if (hasData && points) {
    const ptArray = points.split(' ');
    const firstPtX = parseFloat(ptArray[0].split(',')[0]);
    const lastPtX = parseFloat(ptArray[ptArray.length - 1].split(',')[0]);
    areaPoints = `${points} ${lastPtX},${chartHeight} ${firstPtX},${chartHeight}`;
  }

  return (
    <div>
      <AreaChartWrapper>
        <AreaYAxis>
          <span>{chartMax}</span>
          <span>{chartMid}</span>
          <span>0</span>
        </AreaYAxis>
        <AreaChartArea style={{ height: `${chartHeight}rem` }}>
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
            <defs>
              <linearGradient id="ioChartGrad" x1="0%" y1="0%" x2="0%" y2="100%">
                <stop offset="0%" stopColor={color} stopOpacity={0.2} />
                <stop offset="100%" stopColor={color} stopOpacity={0.01} />
              </linearGradient>
            </defs>
            {hasData && areaPoints && (
              <polygon points={areaPoints} fill="url(#ioChartGrad)" />
            )}
            {/* V426.41: Single line (kein Glow) + Now-Indikator (IV-Convention) */}
            {hasData && points && (
              <>
                <polyline
                  points={points}
                  fill="none"
                  stroke={color}
                  strokeWidth="2"
                  strokeLinecap="round"
                  strokeLinejoin="round"
                />
                {(() => {
                  const ptArr = points.split(' ');
                  const lastPt = ptArr[ptArr.length - 1].split(',');
                  return (
                    <rect
                      x={parseFloat(lastPt[0]) - 4}
                      y={parseFloat(lastPt[1]) - 4}
                      width="8"
                      height="8"
                      fill={color}
                      stroke="rgba(0,0,0,0.3)"
                      strokeWidth="2"
                    />
                  );
                })()}
              </>
            )}
          </svg>
        </AreaChartArea>
      </AreaChartWrapper>
      <AreaXAxis>
        <AreaXLabel $pos={0}>-24h</AreaXLabel>
        <AreaXLabel $pos={50} style={{ fontWeight: 600 }}>-12h</AreaXLabel>
        <AreaXLabel $pos={100}>{t ? t('IO_Now', 'now') : 'now'}</AreaXLabel>
      </AreaXAxis>
    </div>
  );
});

// ========================================
// Props
// ========================================

interface IntersectionOverviewProps {
  t: (key: string, fallback?: string) => string;
}

// ========================================
// Component
// ========================================

export default function IntersectionOverview({ t }: IntersectionOverviewProps) {
  const json = useValue(intersectionData$);
  const [expandedIntersections, setExpandedIntersections] = useState<Set<number>>(new Set());
  const [editingLabelId, setEditingLabelId] = useState<number | null>(null);
  const [editLabelValue, setEditLabelValue] = useState('');
  const labelInputRef = useRef<HTMLInputElement>(null);
  const [labelOverrides, setLabelOverrides] = useState<Record<number, string>>({});
  const [, setSmoothingTick] = useState(0); // V426.66: Force re-render bei Chart-Toggle (Pattern aus traffic-panel)
  const [visibleCount, setVisibleCount] = useState(IO_PAGE_SIZE); // V426.94 (B4-1): Paginierung — wie viele Zeilen aktuell gerendert

  // V426.37: Sort state (default: VPH absteigend)
  const [sortColumn, setSortColumn] = useState<string | null>('id'); // V426.70: Default nach ID → stabile Reihenfolge
  const [sortDirection, setSortDirection] = useState<'asc' | 'desc'>('asc'); // V426.70: Alphabetisch aufsteigend

  const handleSort = useCallback((column: string) => {
    // V426.76: Gleiche Spalte → Toggle. Neue Spalte → sinnvoller Default.
    if (sortColumn === column || (sortColumn === null && column === 'vph')) {
      setSortDirection(prev => prev === 'asc' ? 'desc' : 'asc');
    } else {
      setSortColumn(column);
      // V426.76: ID/Name startet ASC (alphabetisch), numerische Spalten starten DESC (höchste zuerst)
      setSortDirection(column === 'id' ? 'asc' : 'desc');
    }
  }, [sortColumn]);

  // V426.39: Parse und Sort getrennt — Parse nur bei json-Änderung (2Hz),
  // Sort bei Spalten-Klick ohne Re-Parse → Entry-Referenzen bleiben stabil → React.memo wirkt
  const parsedEntries: IntersectionEntry[] = useMemo(() => {
    try {
      const parsed = JSON.parse(json);
      return Array.isArray(parsed) ? parsed : [];
    } catch {
      return [];
    }
  }, [json]);

  const intersections: IntersectionEntry[] = useMemo(() => {
    if (parsedEntries.length === 0) return parsedEntries;
    const col = sortColumn || 'vph';
    return [...parsedEntries].sort((a: IntersectionEntry, b: IntersectionEntry) => {
      let aVal: number, bVal: number;
      if (col === 'fs') {
        const flowOrder: Record<string, number> = { high: 3, medium: 2, low: 1 };
        aVal = flowOrder[a.fs] || 0;
        bVal = flowOrder[b.fs] || 0;
      } else if (col === 'id') {
        // V426.76: Zwei-Stufen-Sort — Named first (naturalCompare), Unnamed by numeric ID
        // !== undefined statt || damit leere Strings ('') korrekt als "kein Name" behandelt werden
        const aName = (labelOverrides[a.ei] !== undefined ? labelOverrides[a.ei] : a.il) || '';
        const bName = (labelOverrides[b.ei] !== undefined ? labelOverrides[b.ei] : b.il) || '';
        const aHasName = aName.length > 0;
        const bHasName = bName.length > 0;

        // Stufe 1: Named vs Unnamed trennen (ASC: Named zuerst, DESC: Unnamed zuerst)
        if (aHasName && !bHasName) return sortDirection === 'asc' ? -1 : 1;
        if (!aHasName && bHasName) return sortDirection === 'asc' ? 1 : -1;

        // Stufe 2a: Beide Named → naturalCompare (case-insensitive, numerisch korrekt)
        if (aHasName && bHasName) {
          const cmp = naturalCompare(aName, bName);
          return sortDirection === 'asc' ? cmp : -cmp;
        }

        // Stufe 2b: Beide Unnamed → numerisch nach Entity-ID
        return sortDirection === 'asc' ? a.ei - b.ei : b.ei - a.ei;
      } else {
        aVal = (a as any)[col] || 0;
        bVal = (b as any)[col] || 0;
      }
      return sortDirection === 'asc' ? aVal - bVal : bVal - aVal;
    });
  }, [parsedEntries, sortColumn, sortDirection, labelOverrides]); // V426.67: labelOverrides für ID-Sort

  // V426.54: labelOverrides in deps (Stale-Closure-Fix: sonst wird beim Re-Edit der alte Wert geladen)
  const startLabelEdit = useCallback((e: any, entry: IntersectionEntry) => {
    e.stopPropagation();
    setEditingLabelId(entry.ei);
    setEditLabelValue((labelOverrides[entry.ei] !== undefined ? labelOverrides[entry.ei] : entry.il) || '');
  }, [labelOverrides]);

  const saveLabelEdit = useCallback(() => {
    if (editingLabelId === null) return;
    const trimmed = Array.from(editLabelValue.trim()).slice(0, 20).join(''); // V443.37: codepoint-safe
    // V426.54: Optimistic update — sofort im UI anzeigen, bevor Backend-Refresh (5s)
    setLabelOverrides(prev => ({ ...prev, [editingLabelId]: trimmed }));
    trigger("C2VM.TLE", "SetIntersectionLabel", `${editingLabelId}|${trimmed}`);
    setEditingLabelId(null);
  }, [editingLabelId, editLabelValue]);

  const cancelLabelEdit = useCallback(() => {
    setEditingLabelId(null);
    setEditLabelValue('');
  }, []);

  const handleLabelKeyDown = useCallback((e: any) => {
    e.stopPropagation();
    if (e.key === 'Enter') saveLabelEdit();
    else if (e.key === 'Escape') cancelLabelEdit();
  }, [saveLabelEdit, cancelLabelEdit]);

  // V426.53: Auto-focus label input
  useEffect(() => {
    if (editingLabelId !== null && labelInputRef.current) {
      labelInputRef.current.focus();
      labelInputRef.current.select();
    }
  }, [editingLabelId]);

  // V426.54: Optimistic overrides löschen wenn Backend-JSON refresht (Source of Truth)
  // V443.19: nur bei tatsaechlich vorhandenen Overrides clearen (vermeidet Doppel-Render
  // durch neue {}-Referenz bei jedem JSON-Push)
  useEffect(() => {
    setLabelOverrides(prev => Object.keys(prev).length ? {} : prev);
  }, [json]);

  // V426.92 (B7-1): Backend nur arbeiten lassen, wenn der IO-Tab tatsächlich sichtbar ist.
  // Diese Komponente wird im Eltern-Panel via `activeTab === 'intersections' && <IntersectionOverview/>`
  // gerendert → Mount = Tab offen (true), Unmount = Tab-Wechsel ODER Panel-Close (false).
  // Das Backend (GetIntersectionOverviewJson) überspringt sonst nutzlos den Voll-Scan aller Kreuzungen.
  useEffect(() => {
    trigger("C2VM.TLE", "tle.setIntersectionOverviewVisible", true);
    return () => { trigger("C2VM.TLE", "tle.setIntersectionOverviewVisible", false); };
  }, []);

  const toggleIntersection = useCallback((ei: number) => {
    setExpandedIntersections(prev => {
      const next = new Set(prev);
      next.has(ei) ? next.delete(ei) : next.add(ei);
      return next;
    });
  }, []);

  const avgVPH = intersections.length > 0
    ? Math.round(intersections.reduce((sum, e) => sum + e.vph, 0) / intersections.length).toLocaleString()
    : '0';
  const totalWaiting = intersections.reduce((sum, e) => sum + (e.wv || 0), 0);

  if (intersections.length === 0) {
    return <EmptyState>{t('IO_NoIntersections', 'No intersections with TTE configuration found.')}</EmptyState>;
  }

  return (
    <IOContainer>
      <StatsRow>
        <MiniStat>
          <MiniStatVal>{intersections.length}</MiniStatVal>
          <MiniStatLbl>{t('IO_TotalIntersections', 'Intersections')}</MiniStatLbl>
        </MiniStat>
        <MiniStat>
          <MiniStatVal>{avgVPH}</MiniStatVal>
          <MiniStatLbl>{t('IO_AverageVPH', 'Veh/h')}</MiniStatLbl>
        </MiniStat>
        <MiniStat>
          <MiniStatVal>{totalWaiting.toLocaleString()}</MiniStatVal>
          <MiniStatLbl>{t('IO_WaitingVehicles', 'Waiting Veh')}</MiniStatLbl>
        </MiniStat>
      </StatsRow>

      {intersections.length > 0 && (
        <HeaderRow>
          <HeaderCell $width={COL_IO.id} $divider $sortable $active={sortColumn === 'id'} onClick={() => handleSort('id')}>
            <SortIcon active={sortColumn === 'id'} asc={sortColumn === 'id' && sortDirection === 'asc'} />{t('IO_NodeId', '#')}
          </HeaderCell>
          <HeaderCell $width={COL_IO.vph} $align="center" $divider $sortable $active={sortColumn === 'vph' || sortColumn === null} onClick={() => handleSort('vph')} style={{ fontSize: getHeaderFontSize(t('IO_VPH', 'Veh/h'), COL_IO.vph) }}>
            <SortIcon active={sortColumn === 'vph' || sortColumn === null} asc={(sortColumn === 'vph' || sortColumn === null) && sortDirection === 'asc'} />{t('IO_VPH', 'Veh/h')}
          </HeaderCell>
          <HeaderCell $width={COL_IO.phases} $align="center" $divider $sortable $active={sortColumn === 'pc'} onClick={() => handleSort('pc')} style={{ fontSize: getHeaderFontSize(t('IO_Phases', 'Ph.'), COL_IO.phases) }}>
            <SortIcon active={sortColumn === 'pc'} asc={sortColumn === 'pc' && sortDirection === 'asc'} />{t('IO_Phases', 'Ph.')}
          </HeaderCell>
          <HeaderCell $width={COL_IO.arms} $align="center" $divider $sortable $active={sortColumn === 'ac'} onClick={() => handleSort('ac')} style={{ fontSize: getHeaderFontSize(t('IO_Arms', 'Arms'), COL_IO.arms) }}>
            <SortIcon active={sortColumn === 'ac'} asc={sortColumn === 'ac' && sortDirection === 'asc'} />{t('IO_Arms', 'Arms')}
          </HeaderCell>
          <HeaderCell $width={COL_IO.flow} $align="center" $divider $sortable $active={sortColumn === 'fs'} onClick={() => handleSort('fs')} style={{ fontSize: getHeaderFontSize(t('IO_FlowStatus', 'Flow'), COL_IO.flow) }}>
            <SortIcon active={sortColumn === 'fs'} asc={sortColumn === 'fs' && sortDirection === 'asc'} />{t('IO_FlowStatus', 'Flow')}
          </HeaderCell>
          <HeaderCell $width={COL_IO.chart}>{t('IO_ChartHeader', 'FHZ/H (4H)')}</HeaderCell>
          <HeaderCell $width={COL_IO.trend} $align="center" $sortable $active={sortColumn === 'tp'} onClick={() => handleSort('tp')} style={{ fontSize: getHeaderFontSize(t('IO_Trend', 'Trend'), COL_IO.trend) }}>
            <SortIcon active={sortColumn === 'tp'} asc={sortColumn === 'tp' && sortDirection === 'asc'} />{t('IO_Trend', 'Trend')}
          </HeaderCell>
          <HeaderCell $width={COL_IO.expand}></HeaderCell>
        </HeaderRow>
      )}
      <IntersectionList>
      {intersections.slice(0, visibleCount).map((entry) => {
        const trendDir = getTrendDir(entry.tp);
        const flowText = entry.fs === 'high' ? t('IO_FlowHigh', 'High')
          : entry.fs === 'medium' ? t('IO_FlowMedium', 'Normal')
          : t('IO_FlowLow', 'Low');
        const peakVPH = entry.hd.length > 0
          ? Math.round(Math.max(...entry.hd)).toLocaleString()
          : '0';

        return (
          <IntersectionItem key={entry.ei} $borderColor={getFlowColor(entry.fs)} $gwActive={entry.gw}>
            <IntersectionRow onClick={() => toggleIntersection(entry.ei)}>
              <ValueCell $width={COL_IO.id} $divider>
                <IdTile onClick={(e: any) => { e.stopPropagation(); trigger("C2VM.TLE", "NavigateToIntersection", { index: entry.ei, version: entry.ev }); }}>
                  <IconMapPin12 />
                  {entry.ei}
                </IdTile>
                <NameTile onClick={(e: any) => { if (editingLabelId !== entry.ei) startLabelEdit(e, entry); }}>
                  {editingLabelId === entry.ei ? (
                    <NicknameInput
                      ref={labelInputRef}
                      value={editLabelValue}
                      onChange={(e: any) => { const clean = e.target.value.replace(/[\x00-\x1f\x7f]/g, ''); setEditLabelValue(Array.from(clean).slice(0, 20).join('')); }}
                      onKeyDown={handleLabelKeyDown}
                      onBlur={saveLabelEdit}
                      onClick={(e: any) => e.stopPropagation()}
                    />
                  ) : (
                    <NicknameText
                      $placeholder={!((labelOverrides[entry.ei] !== undefined ? labelOverrides[entry.ei] : entry.il))}
                      title={(labelOverrides[entry.ei] !== undefined ? labelOverrides[entry.ei] : entry.il) || ''}
                    >
                      {(labelOverrides[entry.ei] !== undefined ? labelOverrides[entry.ei] : entry.il) || t('IO_NamePlaceholder', 'Name...')}
                    </NicknameText>
                  )}
                  {entry.dp != null && entry.dp > 0 && <IconDynPhase12 />}
                </NameTile>
              </ValueCell>
              <ValueCell $width={COL_IO.vph} $divider>{Math.round(entry.vph).toLocaleString()}</ValueCell>
              <ValueCell $width={COL_IO.phases} $divider>{entry.pc}</ValueCell>
              <ValueCell $width={COL_IO.arms} $divider>{entry.ac}</ValueCell>
              <ValueCell $width={COL_IO.flow} $divider>
                <FlowBadge $status={entry.fs} style={{ fontSize: getHeaderFontSize(flowText, COL_IO.flow - 14) }}>
                  {flowText}
                </FlowBadge>
              </ValueCell>
              <MiniBarChart data={entry.hd} currentValue={Math.round(entry.vph)} color={CHART_GREEN} />
              <TrendCell>
                <TrendBadge $dir={trendDir}>{getTrendArrow(trendDir)} {Math.abs(entry.tp).toFixed(0)}%</TrendBadge>
              </TrendCell>
              <ExpandIcon>{expandedIntersections.has(entry.ei) ? '[-]' : '[+]'}</ExpandIcon>
            </IntersectionRow>
            {expandedIntersections.has(entry.ei) && (
              <IntersectionDetails>
                <DetailTileContainer>
                  <DetailTile>
                    <DetailTileIcon><IconCar16 color={OPS_AMBER_LIGHT} /></DetailTileIcon>
                    <DetailTileValue>{Math.round(entry.vph).toLocaleString()}</DetailTileValue>
                    <DetailTileLabel>{t('IO_VPH', 'Veh/h')}</DetailTileLabel>
                  </DetailTile>
                  <DetailTile>
                    <DetailTileIcon><IconChart16 color="#fbbf24" /></DetailTileIcon>
                    <DetailTileValue $color="#fbbf24">{peakVPH}</DetailTileValue>
                    <DetailTileLabel>{t('IO_PeakVPH', 'Peak')}</DetailTileLabel>
                  </DetailTile>
                  <DetailTile>
                    <DetailTileIcon><IconTrafficLight16 color="#fbbf24" /></DetailTileIcon>
                    <DetailTileValue>{entry.pc}</DetailTileValue>
                    <DetailTileLabel>{t('IO_Phases', 'Phases')}</DetailTileLabel>
                  </DetailTile>
                  <DetailTile>
                    <DetailTileIcon><IconHourglass16 color="#a78bfa" /></DetailTileIcon>
                    <DetailTileValue $color="#a78bfa">{(entry.wv || 0).toLocaleString()}</DetailTileValue>
                    <DetailTileLabel>{t('IO_WaitingVehicles', 'Waiting Veh')}</DetailTileLabel>
                  </DetailTile>
                  <DetailTile>
                    <DetailTileIcon><IconGauge16 color={getFlowColor(entry.fs)} /></DetailTileIcon>
                    <DetailTileValue $color={getFlowColor(entry.fs)}>
                      {entry.fs === 'high' ? t('IO_FlowHigh', 'High')
                      : entry.fs === 'medium' ? t('IO_FlowMedium', 'Normal')
                      : t('IO_FlowLow', 'Low')}
                    </DetailTileValue>
                    <DetailTileLabel>{t('IO_FlowStatus', 'Flow')}</DetailTileLabel>
                  </DetailTile>
                  <DetailTile $isLast>
                    <DetailTileIcon><IconChart16 color={getTrendColor(trendDir)} /></DetailTileIcon>
                    <TrendBadge $dir={trendDir}>
                      {getTrendArrow(trendDir)} {Math.abs(entry.tp).toFixed(0)}%
                    </TrendBadge>
                    <DetailTileLabel>{t('IO_Trend', 'Trend')}</DetailTileLabel>
                  </DetailTile>
                </DetailTileContainer>
                {entry.gw && (
                  <GWInfoRow>
                    <IconGreenWave16 />
                    <GWInfoText>{t('IO_GWGroup', 'Green Wave')}:</GWInfoText>
                    <GWInfoValue>{entry.gn || '—'}</GWInfoValue>
                    <GWInfoText style={{ marginLeft: '16rem' }}>{t('IO_GWOffset', 'Offset')}:</GWInfoText>
                    <GWInfoValue>{entry.go || 0}s</GWInfoValue>
                  </GWInfoRow>
                )}
                <IOChartHeader>
                  <IOChartToggleWrapper onClick={() => {
                    const current = perIOSmoothing.get(entry.ei) ?? true;
                    perIOSmoothing.set(entry.ei, !current);
                    setSmoothingTick(t => t + 1); // V426.66: Force re-render (Pattern aus traffic-panel)
                  }}>
                    <IOChartToggleOption $active={!(perIOSmoothing.get(entry.ei) ?? true)} style={{ fontSize: getToggleFontSize(t('ChartRaw', 'RAW')) }}>
                      {t('ChartRaw', 'RAW')}
                    </IOChartToggleOption>
                    <IOChartToggleOption $active={perIOSmoothing.get(entry.ei) ?? true} style={{ fontSize: getToggleFontSize(t('ChartSmooth', 'SMOOTH')) }}>
                      {t('ChartSmooth', 'SMOOTH')}
                    </IOChartToggleOption>
                    <IOChartToggleTrack $active={perIOSmoothing.get(entry.ei) ?? true}>
                      <IOChartToggleKnob $active={perIOSmoothing.get(entry.ei) ?? true} />
                    </IOChartToggleTrack>
                  </IOChartToggleWrapper>
                </IOChartHeader>
                <ChartContainer>
                  <IntersectionChart data={entry.hd} height={80} t={t} smoothed={perIOSmoothing.get(entry.ei) ?? true} />
                </ChartContainer>
              </IntersectionDetails>
            )}
          </IntersectionItem>
        );
      })}
      {intersections.length > visibleCount && (
        <LoadMoreRow onClick={() => setVisibleCount(c => Math.min(c + IO_PAGE_SIZE, intersections.length))}>
          {t('IO_ShowMore', 'Show more')} ({intersections.length - visibleCount})
        </LoadMoreRow>
      )}
      </IntersectionList>
    </IOContainer>
  );
}
