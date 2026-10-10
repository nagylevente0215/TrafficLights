/**
 * TrafficRulesPanel — V444.4
 *
 * Service Vehicle Time Windows: pro Service-Typ (Muell, Post, Wartung, Polizeistreife)
 * ein Mode-Toggle (Aus/Adaptiv/Manuell) + Zeitfenster-Slider (nur bei Manuell).
 * V444.1: Live-Dashboard (24h-Zeitleiste, Status-Dot, Blocked-Counter).
 * V444.4: 24h Activity Chart (Ampelsteuerungs-Referenz) mit Service-Typ-Filter.
 * V444.5: Rush-Fortschrittsbalken, Wartend-Badge (Pause-Icon), Glow-Marker.
 * Vorbild: SimSettingsPanel (Slider-Mechanik, Header, InfoBanner, Close-Button).
 * Konvention: Flow-Rivers-Panel (MasterCard, eckig, Werder-Gruen, rem-Units).
 *
 * CS2-UI Regeln: kein calc(), rem-Einheiten, keine Emojis, styled-components,
 * trigger()/bindValue()/useValue() aus cs2/api, kein gap/inline-flex/position:fixed.
 */

import { useContext, useCallback, useEffect, useMemo, useRef, useState, CSSProperties } from 'react';
import styled from 'styled-components';
import { bindValue, useValue } from 'cs2/api';
import engine from 'cohtml/cohtml';

import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import Info from '@/components/common/icons/info';
import { TrafficRulesHeaderIcon, SvcGarbageIcon18, SvcPostIcon18, SvcMaintenanceIcon18, SvcPoliceIcon18, ModeOffIcon, ModeAdaptiveIcon, ModeManualIcon, WaitPauseIcon, DispatchPlayIcon } from './icons';

// =============================================================================
// FARB-KONSTANTEN (TTE-Konvention)
// =============================================================================

const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.7)';
const TEXT_DIM = 'rgba(255, 255, 255, 0.35)';
const BORDER = 'rgba(255, 255, 255, 0.08)';
const BG_DARK = 'rgba(0, 0, 0, 0.15)';
// V444.1: Dashboard-Feature-Farben
const AMBER = 'rgba(245, 158, 11, 1)';

// =============================================================================
// BINDING (Module-Ebene — kein Memory-Leak, Muster V402.3.1 FE-C1)
// =============================================================================

// V444.1: EIGENES Binding — jedes Panel sein eigenes (TTE-Konvention: flowRiversState, gwDashboardState).
// Zwei bindValue()-Aufrufe auf denselben Namen in verschiedenen Modulen → zweites Modul bekommt nie Updates.
const trafficRulesState$ = bindValue<string>('C2VM.TLE', 'tle.trafficRulesState', '{}');

// =============================================================================
// STYLED COMPONENTS (SimSettings-Panel-Konvention, V442.55)
// =============================================================================

// V444.6: Puls-Animation fuer Status-Dots (DynPhase-Pattern: manuelle Style-Injection,
// da styled-components Keyframe-Namen hashen kann → inline-Style matcht dann nicht).
const tteRulesPulseKeyframes = `
  @keyframes tteRulesPulse {
    0%, 100% { opacity: 1; }
    50% { opacity: 0.4; }
  }
`;
if (typeof document !== 'undefined') {
  const styleId = 'tte-rules-keyframes';
  if (!document.getElementById(styleId)) {
    const style = document.createElement('style');
    style.id = styleId;
    style.textContent = tteRulesPulseKeyframes;
    document.head.appendChild(style);
  }
}

// V444.12: max-height OHNE overflow — Header+Tabs bleiben fest, NUR Content scrollt.
const PanelContainer = styled.div`
  width: 400rem;
  max-height: 900rem;
  display: flex;
  flex-direction: column;
  background-color: var(--ttePanelBg);
  backdrop-filter: var(--ttePanelBlur);
  border-radius: 0;
  box-shadow: 0 8rem 32rem rgba(0, 0, 0, 0.6), 0 0 1rem rgba(255, 255, 255, 0.05);
  border: 1rem solid ${BORDER};
  color: var(--textColor);
  overflow: hidden;
  font-size: 14rem;
`;

const Header = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12rem 16rem;
  border-bottom: 1rem solid ${BORDER};
  background: ${BG_DARK};
  flex-shrink: 0;
`;

const HeaderLeft = styled.div`
  display: flex;
  align-items: center;
  min-width: 0;
  flex: 1 1 0%;
`;

const HeaderIconBox = styled.div`
  width: 36rem;
  height: 36rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.25);
  margin-right: 12rem;
  flex-shrink: 0;
`;

const HeaderTitle = styled.div`
  font-size: 13rem;
  font-weight: 700;
  color: ${WERDER_GREEN_LIGHT};
  letter-spacing: 0.5rem;
  text-transform: uppercase;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
`;

const CloseButton = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  color: ${TEXT_SECONDARY};
  background: transparent;
  border: 1rem solid ${BORDER};
  transition: background 0.15s, border-color 0.15s;
  &:hover {
    color: white;
    background: rgba(239, 68, 68, 0.25);
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

const Content = styled.div`
  padding: 14rem 16rem 16rem 16rem;
  display: flex;
  flex-direction: column;
`;

// V444.0: Feste height 52rem + overflow hidden (TTE-Konvention: Flow-Rivers/SimSettings).
// Dynamische bannerFontSize loest das Problem langer Uebersetzungen im Hover.
const InfoBanner = styled.div`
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

const infoBannerIconStyle: CSSProperties = {
  width: '20rem',
  height: '20rem',
  marginRight: '10rem',
  flexShrink: 0,
  opacity: 0.7,
};

const InfoBannerText = styled.div`
  line-height: 1.3;
  color: rgba(255, 255, 255, 0.85);
  flex: 1 1 0%;
  min-width: 0;
  font-size: 11rem;
`;

// V444.0: ServiceRow — eine Zeile pro Service-Typ (Name + Mode-Buttons + Hour-Slider)
const ServiceCard = styled.div`
  display: flex;
  flex-direction: column;
  padding: 10rem 12rem;
  background: ${BG_DARK};
  border: 1rem solid ${BORDER};
  margin-bottom: 10rem;
`;

// V444.0 Polish: Name links, Mode-Buttons rechts in EINER Zeile (kompakter)
const ServiceHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
`;

const ServiceName = styled.div`
  font-size: 12rem;
  font-weight: 600;
  color: ${TEXT_PRIMARY};
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
  min-width: 0;
`;

const ModeRow = styled.div`
  display: flex;
  flex-direction: row;
  margin-top: 6rem;
`;

// V444.0: Mode-Button — gleiche Breite per flex (symmetrisch), Ampelsteuerung-Konvention
// V444.3: Mode-Button mit Icon UEBER Text (flex-column, wie OptionTile in der Ampelsteuerung)
const ModeButton = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 5rem 0;
  font-size: 8rem;
  font-weight: 600;
  text-align: center;
  cursor: pointer;
  white-space: nowrap;
  color: ${(p) => p.$active ? 'white' : TEXT_DIM};
  background: ${(p) => p.$active ? 'rgba(50, 180, 110, 0.3)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${(p) => p.$active ? 'rgba(50, 180, 110, 0.5)' : BORDER};
  margin-right: 4rem;
  &:hover {
    background: ${(p) => p.$active ? 'rgba(50, 180, 110, 0.4)' : 'rgba(255, 255, 255, 0.06)'};
  }
`;

// V444.0: Tab-Leiste — Konsens-Pattern aus GW/DepotZones/Ampelsteuerung:
// 11rem, 600, uppercase, 0.3rem spacing, overflow/ellipsis, 2rem border-bottom active.
const TabBar = styled.div`
  display: flex;
  flex-direction: row;
  flex-shrink: 0;
`;

const Tab = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  padding: 10rem 8rem;
  text-align: center;
  font-size: 11rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  cursor: pointer;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: ${(p) => p.$active ? WERDER_GREEN_LIGHT : TEXT_SECONDARY};
  background: ${(p) => p.$active ? 'rgba(50, 180, 110, 0.1)' : 'transparent'};
  border-bottom: 2rem solid ${(p) => p.$active ? WERDER_GREEN_LIGHT : 'transparent'};
  &:hover {
    color: ${(p) => p.$active ? WERDER_GREEN_LIGHT : TEXT_PRIMARY};
    background: ${(p) => p.$active ? 'rgba(50, 180, 110, 0.15)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

// =============================================================================
// V444.1: STABILE INLINE-STYLE-REFERENZEN FUER DASHBOARD-FEATURES (F-11)
// Alle const-Objekte AUSSERHALB der Komponente — kein neues Objekt pro Render.
// =============================================================================

// V444.0: existierende stabile Referenzen
const svcIconContainerStyle: CSSProperties = { marginRight: '8rem', flexShrink: 0, display: 'flex' };
const svcNameRowStyle: CSSProperties = { display: 'flex', flexDirection: 'row', alignItems: 'center', minWidth: 0 };

// V444.1: Status-Dot — 6rem eckiges Quadrat (TTE-Konvention), links neben Service-Icon.
// 2 feste Objekte statt dynamischem styled-component Prop (F-11).
// V444.6: Status-Dot mit Puls-Animation (DynPhase-Pattern: 2s ease-in-out infinite)
const dotAllowedStyle: CSSProperties = {
  width: '6rem',
  height: '6rem',
  background: 'rgba(50, 180, 110, 0.9)',
  marginRight: '6rem',
  flexShrink: 0,
  animation: 'tteRulesPulse 2s ease-in-out infinite',
};

const dotBlockedStyle: CSSProperties = {
  width: '6rem',
  height: '6rem',
  background: 'rgba(239, 68, 68, 0.9)',
  animation: 'tteRulesPulse 1.5s ease-in-out infinite',
  marginRight: '6rem',
  flexShrink: 0,
};

// V444.5: Wartend-Badge — feste Kachel rechts oben in jeder ServiceCard.
// Zwei Varianten: blockiert (rot, Pause-Icon) und aktiv (teal, nur Zahl).
const waitBadgeIconStyle: CSSProperties = { marginRight: '4rem', display: 'flex', flexShrink: 0 };
// V444.7: Feste Mindestbreite 50rem + gleiches Padding fuer symmetrisches Erscheinungsbild
const waitBadgeBlockedStyle: CSSProperties = {
  display: 'flex', flexDirection: 'row', alignItems: 'center', justifyContent: 'center',
  height: '22rem', minWidth: '50rem', paddingLeft: '6rem', paddingRight: '6rem',
  background: 'rgba(239, 68, 68, 0.12)',
  border: '1rem solid rgba(239, 68, 68, 0.25)',
  fontSize: '10rem', fontWeight: 600,
  color: AMBER, whiteSpace: 'nowrap', flexShrink: 0,
};
const waitBadgeActiveStyle: CSSProperties = {
  display: 'flex', flexDirection: 'row', alignItems: 'center', justifyContent: 'center',
  height: '22rem', minWidth: '50rem', paddingLeft: '6rem', paddingRight: '6rem',
  background: 'rgba(50, 180, 110, 0.08)',
  border: '1rem solid rgba(50, 180, 110, 0.15)',
  fontSize: '10rem', fontWeight: 600,
  color: 'rgba(0, 200, 180, 0.7)', whiteSpace: 'nowrap', flexShrink: 0,
};

// V444.8: Rush-Bar im Card-Stil (Border + Padding + duenner Track unten)
const rushCardStyle: CSSProperties = {
  background: BG_DARK, border: `1rem solid ${BORDER}`,
  padding: '8rem 12rem', marginLeft: '16rem', marginRight: '16rem', marginTop: '4rem',
};
const rushCardHeaderStyle: CSSProperties = {
  display: 'flex', flexDirection: 'row', alignItems: 'center',
  justifyContent: 'space-between', marginBottom: '6rem',
};
const rushCardLabelStyle: CSSProperties = {
  fontSize: '9rem', fontWeight: 600, letterSpacing: '0.3rem',
  textTransform: 'uppercase',
};
const rushCardValueStyle: CSSProperties = {
  fontSize: '9rem', fontWeight: 600, letterSpacing: '0.3rem',
  color: 'rgba(255, 255, 255, 0.5)',
};
// V444.8: Track-Hoehe 6rem + hellerer Hintergrund (GW PhaseSliderTrack-Vorbild)
const rushTrackStyle: CSSProperties = {
  height: '6rem', background: 'rgba(255, 255, 255, 0.15)', overflow: 'hidden',
  position: 'relative',
};
const rushTrackFillBase: CSSProperties = {
  height: '6rem',
};

// V444.4: Activity Chart — Ampelsteuerungs-Referenz (Y-Achse, X-Labels, Gradient-Fill, Grid, Live-Dot)
const chartSectionStyle: CSSProperties = { padding: '0 16rem 14rem 16rem' };
const chartCardStyle: CSSProperties = { background: BG_DARK, border: `1rem solid ${BORDER}`, padding: '10rem 12rem' };
// V444.12: chartHeaderStyle entfernt (Titel und Buttons in separaten Rows)
const chartTitleStyle: CSSProperties = { fontSize: '9rem', fontWeight: 600, color: TEXT_DIM, textTransform: 'uppercase', letterSpacing: '0.3rem', marginBottom: '6rem' };
const chartRowStyle: CSSProperties = { display: 'flex', width: '100%' };
const chartYAxisStyle: CSSProperties = {
  display: 'flex', flexDirection: 'column', justifyContent: 'space-between',
  width: '36rem', paddingRight: '6rem', fontSize: '10rem',
  color: 'rgba(255, 255, 255, 0.5)', textAlign: 'right',
};
const chartYAxisMidStyle: CSSProperties = { opacity: 0.6 };
const chartWrapStyle: CSSProperties = { flex: '1 1 0%', minWidth: 0, height: '64rem' };
const chartSvgStyle: CSSProperties = { display: 'block', width: '100%', height: '64rem' };
const chartLabelsStyle: CSSProperties = {
  display: 'flex', justifyContent: 'space-between',
  fontSize: '9rem', color: 'rgba(255, 255, 255, 0.5)',
  marginTop: '4rem', marginLeft: '36rem',
};

// V444.1: 24h-Zeitleiste — duenner Balken (8rem hoch, volle Card-Breite), unter ServiceHeader.
// Gruen = erlaubt (Hintergrund), rote Segmente = blockiert (absolut positioniert).
// V444.1: GW-Dashboard-Konvention (dbProgressBar): dunkler Track, 8rem, overflow hidden
const timelineContainerStyle: CSSProperties = {
  position: 'relative',
  height: '8rem',
  width: '100%',
  background: 'rgba(50, 180, 110, 0.35)',  // V444.3: Gruen = erlaubt (rot = blockiert)
  marginTop: '6rem',
  overflow: 'hidden',
};

// V444.1: Rotes Segment in der Zeitleiste (position:absolute in relative Container — Cohtml OK)
// V444.1: GW-Dashboard-Konvention: kraeftiger Fill auf dunklem Track
const timelineRedBase: CSSProperties = {
  position: 'absolute',
  top: 0,
  height: '8rem',
  background: 'rgba(239, 68, 68, 0.7)',
};

// V444.6: Orange Puffer-Segment (vor Rush-Bloecken, "Vorlaufzeit aktiv")
const timelineBufferBase: CSSProperties = {
  position: 'absolute',
  top: 0,
  height: '8rem',
  background: 'rgba(245, 158, 11, 0.45)',
};

// V444.5: Weisser Strich mit Glow — aktuelle Uhrzeit (3rem breit + boxShadow fuer Leuchteffekt)
const timelineMarkerBase: CSSProperties = {
  position: 'absolute',
  top: 0,
  width: '3rem',
  height: '8rem',
  background: 'rgba(255, 255, 255, 0.95)',
  marginLeft: '-1rem',
  boxShadow: '0 0 4rem 1rem rgba(255, 255, 255, 0.4)',
};

// V444.4: Chart-Filter-Buttons (Gesamt / per Service-Typ)
// V444.12: chartFilterRowStyle entfernt (Buttons jetzt mit flex:1 + marginRight in eigenem Row)
// V444.12: flex: '1 1 0%' wird im JSX per Spread hinzugefuegt (gleiche Breite erzwungen).
const chartFilterBtnActive: CSSProperties = {
  display: 'flex', flexDirection: 'row', alignItems: 'center', justifyContent: 'center',
  height: '22rem',
  fontSize: '9rem', fontWeight: 600,
  cursor: 'pointer', overflow: 'hidden', whiteSpace: 'nowrap',
  color: 'rgba(255, 255, 255, 0.95)',
  background: 'rgba(30, 144, 83, 0.4)',
  border: '1rem solid rgba(30, 144, 83, 0.6)',
};
const chartFilterBtnInactive: CSSProperties = {
  display: 'flex', flexDirection: 'row', alignItems: 'center', justifyContent: 'center',
  height: '22rem',
  fontSize: '9rem', fontWeight: 600,
  cursor: 'pointer', overflow: 'hidden', whiteSpace: 'nowrap',
  color: 'rgba(255, 255, 255, 0.35)',
  background: 'rgba(255, 255, 255, 0.05)',
  border: '1rem solid rgba(255, 255, 255, 0.08)',
};

const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// =============================================================================
// SERVICE CONFIG
// =============================================================================

interface ServiceConfig {
  key: string;
  blkKey: string;      // V444.1: State-Key fuer blockiert-Status (boolean)
  waitKey: string;     // V444.3: State-Key fuer Live-Counter (aktuell wartende Requests)
  labelKey: string;
  labelFallback: string;
  descKey: string;
  descFallback: string;
  icon: () => JSX.Element;
}

const SERVICES: ServiceConfig[] = [
  {
    key: 'garbage',
    blkKey: 'gBlk',
    waitKey: 'gWait',
    labelKey: 'TR_GarbageLabel',
    labelFallback: 'Garbage collection',
    descKey: 'TR_GarbageDesc',
    descFallback: 'When garbage trucks may be dispatched',
    icon: SvcGarbageIcon18,
  },
  {
    key: 'post',
    blkKey: 'pBlk',
    waitKey: 'pWait',
    labelKey: 'TR_PostLabel',
    labelFallback: 'Mail delivery',
    descKey: 'TR_PostDesc',
    descFallback: 'When mail delivery vehicles may be dispatched',
    icon: SvcPostIcon18,
  },
  {
    key: 'maintenance',
    blkKey: 'mBlk',
    waitKey: 'mWait',
    labelKey: 'TR_MaintenanceLabel',
    labelFallback: 'Road maintenance',
    descKey: 'TR_MaintenanceDesc',
    descFallback: 'When road maintenance vehicles may be dispatched',
    icon: SvcMaintenanceIcon18,
  },
  {
    key: 'policePatrol',
    blkKey: 'ppBlk',
    waitKey: 'ppWait',
    labelKey: 'TR_PolicePatrolLabel',
    labelFallback: 'Police patrols',
    descKey: 'TR_PolicePatrolDesc',
    descFallback: 'When patrol cars may be dispatched',
    icon: SvcPoliceIcon18,
  },
];

const MODE_LABELS = ['TR_ModeOff', 'TR_ModeAdaptive', 'TR_ModeManual'] as const;
const MODE_FALLBACKS = ['Off', 'Adaptive', 'Manual'] as const;
// V444.3: Mode-Button Icons (Schloss/Puls/Equalizer)
const MODE_ICONS = [ModeOffIcon, ModeAdaptiveIcon, ModeManualIcon] as const;

// V444.0: Hover-Beschreibungen fuer die Mode-Buttons (erscheinen im InfoBanner)
const MODE_HOVER_KEYS = ['TR_ModeOffHover', 'TR_ModeAdaptiveHover', 'TR_ModeManualHover'] as const;
const MODE_HOVER_FALLBACKS = [
  'No restriction — vehicles dispatch at any time.',
  'Automatically blocked during rush hours (morning + evening).',
  'Vehicles are held back during the configured time window.',
] as const;

// =============================================================================
// V444.1: HELPER-FUNKTIONEN (Modul-Ebene, keine Render-Abhaengigkeit)
// =============================================================================

/** V444.6: Rush-Fortschritt — zwei Pfade: Bitmaske (kalibriert) oder Heuristik (Kaltstart). */
function rushProgressFromMask(curHour: number, mask: number): { inRush: boolean; pct: number; hoursLeft: number } {
  const h = Math.max(0, Math.min(23, Math.floor(curHour)));
  if ((mask >>> h) & 1) return { inRush: true, pct: 100, hoursLeft: 0 };
  if (mask === 0) return { inRush: false, pct: 0, hoursLeft: 24 };
  let minDist = 25;
  for (let d = 1; d < 24; d++) { if ((mask >>> ((h + d) % 24)) & 1) { minDist = d; break; } }
  let sinceEnd = 25;
  for (let d = 1; d < 24; d++) { if ((mask >>> ((h - d + 24) % 24)) & 1) { sinceEnd = d; break; } }
  if (minDist >= 25) return { inRush: false, pct: 0, hoursLeft: 24 };
  const gap = (sinceEnd < 25 ? sinceEnd : 0) + minDist;
  const pct = gap > 0 ? ((sinceEnd < 25 ? sinceEnd : 0) / gap) * 100 : 0;
  const frac = curHour - Math.floor(curHour);
  return { inRush: false, pct: Math.min(100, Math.max(0, pct)), hoursLeft: Math.max(0, minDist - frac) };
}

/** V444.14: Stunde (0-23) aus der Mausposition relativ zu einem Slider-Track; -1 bei unbrauchbarem Rect. */
function hourFromClientX(el: HTMLDivElement, clientX: number): number {
  const rect = el.getBoundingClientRect();
  if (rect.width <= 0) return -1;
  const pct = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
  return Math.min(23, Math.max(0, Math.round(pct * 24)));
}

/** V444.6: Konvertiert 24-Bit Rush-Maske in [start, end] Segment-Paare (0-24). */
function maskToSegments(mask: number): Array<[number, number]> {
  const segs: Array<[number, number]> = [];
  let start = -1;
  for (let h = 0; h < 24; h++) {
    if ((mask >>> h) & 1) {
      if (start < 0) start = h;
    } else {
      if (start >= 0) { segs.push([start, h]); start = -1; }
    }
  }
  if (start >= 0) segs.push([start, 24]);
  return segs;
}

/**
 * V444.6: Berechnet rote (blockierte) Segmente als [start, end] Paare (0-24).
 * V444.16: Adaptiv = Bitmaske (oder leer bei < 3 Tagen). Manuell = Sperrzeit [from, to).
 */
function computeRedSegments(
  mode: number,
  from: number, to: number,
  adaptMask: number,
): Array<[number, number]> {
  if (mode === 0) return [];

  if (mode === 1) {
    // V444.16: Maske ist die einzige Wahrheit. Kein Heuristik-Fallback (Zessons-Entscheid).
    if (adaptMask !== 0) return maskToSegments(adaptMask);
    return []; // mask=0: Datenerhebung laeuft oder Gate fand keine Struktur → keine roten Segmente
  }

  // V444.12: Sperrzeit-Semantik — ROT INNERHALB [from, to) (das Fenster ist GESPERRT).
  if (mode === 2) {
    if (from === to) return [];
    if (from < to) return [[from, to]];
    // Wrap ueber Mitternacht: z.B. 22-06 = [[22,24],[0,6]]
    const segs: Array<[number, number]> = [[from, 24]];
    if (to > 0) segs.push([0, to]);
    return segs;
  }

  return [];
}

// =============================================================================
// COMPONENT
// =============================================================================

interface TrafficRulesPanelProps {
  onClose: () => void;
}

export default function TrafficRulesPanel({ onClose }: TrafficRulesPanelProps) {
  const locale = useContext(LocaleContext);
  const t = (key: string, fallback?: string) => getString(locale, key) || fallback || key;

  const rawState = useValue(trafficRulesState$);
  const state = useMemo(() => {
    try { return JSON.parse(rawState); }
    catch { return {}; }
  }, [rawState]);

  // V444.1: engine.call (Ampelsteuerungs-Pattern, bewaehrter Cohtml-Kanal)
  const setServiceValue = useCallback((field: string, value: number) => {
    engine.call('C2VM.TLE.CallSetServiceTimeWindow', JSON.stringify({ field, value }));
  }, []);

  // V444.6: Buffer-Slider — Puffer-Vorlaufzeit setzen (engine.call Pattern)
  const setBuffer = useCallback((value: number) => {
    engine.call('C2VM.TLE.CallSetTrafficRulesBuffer', value);
  }, []);

  // V444.12: Buffer-Slider Drag (Flow-Rivers-Pattern: lokaler Wert waehrend Drag, Trigger on-release)
  const [isBufDragging, setIsBufDragging] = useState(false);
  const [localBufValue, setLocalBufValue] = useState(0);
  const bufTrackRef = useRef<HTMLDivElement>(null);

  // V444.12: Buffer-Slider Drag-Mechanik (Flow-Rivers-Pattern: Drag + Snap-on-Release)
  const calcBufFromX = useCallback((clientX: number): number => {
    const track = bufTrackRef.current;
    if (!track) return -1;
    const rect = track.getBoundingClientRect();
    if (rect.width <= 0) return -1;
    const pct = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    return Math.round(pct * 6) * 10; // 10er-Schritte (0-60)
  }, []);

  const handleBufMouseDown = useCallback((e: any) => {
    e.preventDefault();
    const v = calcBufFromX(e.clientX || e.pageX);
    if (v < 0) return;
    setIsBufDragging(true);
    setLocalBufValue(v);
  }, [calcBufFromX]);

  const handleBufMouseMove = useCallback((e: MouseEvent) => {
    if (!isBufDragging) return;
    const track = bufTrackRef.current;
    if (!track) return;
    const rect = track.getBoundingClientRect();
    if (rect.width <= 0) return;
    const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
    setLocalBufValue(Math.round(pct * 6) * 10);
  }, [isBufDragging]);

  const handleBufMouseUp = useCallback((e: MouseEvent) => {
    if (!isBufDragging) return;
    setIsBufDragging(false);
    const v = calcBufFromX(e.clientX);
    if (v >= 0) setBuffer(v);
  }, [isBufDragging, calcBufFromX, setBuffer]);

  useEffect(() => {
    if (isBufDragging) {
      document.body.addEventListener('mousemove', handleBufMouseMove);
      document.body.addEventListener('mouseup', handleBufMouseUp);
      return () => {
        document.body.removeEventListener('mousemove', handleBufMouseMove);
        document.body.removeEventListener('mouseup', handleBufMouseUp);
      };
    }
  }, [isBufDragging, handleBufMouseMove, handleBufMouseUp]);

  // V444.12: Von/Bis-Stunden-Slider (gegenlaeufig: Von links→rechts, Bis rechts→links — Fill = Slider-WERT,
  // die Sperr-Semantik traegt die Zeitleiste darueber).
  // Kein shared ref — jeder Slider speichert sein EIGENES Element im Drag-Ref (4 Cards = 8 Slider).
  // V444.14 (Audit N-8): Drag-Metadaten (Element, Gegenwert, Startwert, letzter gueltiger Wert) im useRef — der
  // State traegt nur {field, value} fuers Rendering. Die Handler haengen damit nicht mehr am Drag-State, und der
  // Listener-Effect registriert die body-Listener EINMAL pro Drag statt bei jedem mousemove (Listener-Churn).
  // V444.14 (Audit N-4): Constraint von "from < to" auf "from !== to" gelockert — Nachtsperre ueber Mitternacht
  // (22-06) ist jetzt einstellbar (Backend IsInBlockedWindow unterstuetzt den Wrap). from == to waere im Backend
  // "nie gesperrt", deshalb wird der Gegenwert beim Ziehen uebersprungen und nie gesendet.
  const hourDragRef = useRef<{ field: string; el: HTMLDivElement; other: number; start: number; value: number } | null>(null);
  const [hourDrag, setHourDrag] = useState<{ field: string; value: number } | null>(null);
  const isHourDragging = hourDrag !== null;

  const handleHourMouseDown = useCallback((field: string, current: number, other: number, e: any) => {
    e.preventDefault();
    e.stopPropagation();
    const el = e.currentTarget as HTMLDivElement;
    let v = hourFromClientX(el, e.clientX || e.pageX);
    if (v < 0) return;
    // V444.14: Gegenseitige Begrenzung (mind. 1h Abstand)
    if (current <= other) v = Math.min(v, other - 1); // Von: max = other-1
    else                  v = Math.max(v, other + 1); // Bis: min = other+1
    if (v < 0 || v > 23) v = current;
    hourDragRef.current = { field, el, other, start: current, value: v };
    setHourDrag({ field, value: v });
  }, []);

  const handleHourMouseMove = useCallback((e: MouseEvent) => {
    const d = hourDragRef.current;
    if (!d) return;
    let v = hourFromClientX(d.el, e.clientX);
    if (v < 0) return;
    // V444.14: Gegenseitige Begrenzung — Von max other-1, Bis min other+1 (mind. 1h Abstand).
    // "other" ist der Wert des ANDEREN Sliders (bei Von = toHour, bei Bis = fromHour).
    // Ob Von oder Bis: Von-Aufruf hat start < other (from < to initial), Bis umgekehrt.
    if (d.start <= d.other) v = Math.min(v, d.other - 1); // Von-Slider: max = other-1
    else                    v = Math.max(v, d.other + 1); // Bis-Slider: min = other+1
    if (v < 0 || v > 23 || v === d.value) return;
    d.value = v;
    setHourDrag({ field: d.field, value: v });
  }, []);

  const handleHourMouseUp = useCallback(() => {
    const d = hourDragRef.current;
    if (!d) return;
    hourDragRef.current = null;
    setHourDrag(null);
    if (d.value !== d.start) setServiceValue(d.field, d.value); // letzter gueltiger Drag-Wert, nie === other
  }, [setServiceValue]);

  useEffect(() => {
    if (!isHourDragging) return;
    document.body.addEventListener('mousemove', handleHourMouseMove);
    document.body.addEventListener('mouseup', handleHourMouseUp);
    return () => {
      document.body.removeEventListener('mousemove', handleHourMouseMove);
      document.body.removeEventListener('mouseup', handleHourMouseUp);
    };
  }, [isHourDragging, handleHourMouseMove, handleHourMouseUp]);

  // V444.1: Visibility-Trigger fuer periodischen Live-Push (HOCH-1 Audit-Fix)
  useEffect(() => {
    // V444.1: Visibility-Trigger fuer periodischen Live-Push (engine.call Pattern)
    engine.call('C2VM.TLE.SetTrafficRulesPanelVisible', true);
    return () => { engine.call('C2VM.TLE.SetTrafficRulesPanelVisible', false); };
  }, []);

  // V444.0: Tabs — aktuell nur Tab 0 aktiv, 1+2 sind Coming Soon
  const [activeTab, setActiveTab] = useState(0);
  // V444.4: Chart-Filter — 'all' (Gesamt) oder per Service-Typ
  const [chartFilter, setChartFilter] = useState<string>('all');
  // V444.15: Visueller Hover-State fuer Filter-Buttons (N-9)
  const [hoveredFilterBtn, setHoveredFilterBtn] = useState<string | null>(null);

  // V444.0: Hover-Info-Banner (TrafficPanel-Pattern: hoveredInfo || defaultText)
  const [hoveredInfo, setHoveredInfo] = useState<string | null>(null);
  const defaultBannerText = activeTab === 0
    ? t('TR_InfoBanner', 'Control when service vehicles are dispatched. Emergency services are never affected.')
    : activeTab === 1
    ? t('TR_Tab2Info', 'New traffic rules will be added in future updates.')
    : t('TR_Tab3Info', 'New traffic rules will be added in future updates.');
  const bannerText = hoveredInfo || defaultBannerText;
  const bannerFontSize = bannerText.length > 150 ? '9rem' : bannerText.length > 100 ? '10rem' : '11rem';

  // =========================================================================
  // V444.1: Live-Dashboard-Daten aus dem JSON-State
  // =========================================================================

  const curHour: number = Math.max(0, Math.min(24, state.curHour ?? 0));
  // V444.16: rmS/rmE/reS/reE (Heuristik-Rush-Grenzen) nicht mehr im Frontend benutzt — entfernt.
  // V444.6/V444.16: Adaptive-Profil-Daten (Ring-Buffer-Modus)
  const adaptMask: number = state.adaptMask ?? 0;
  const adaptCalibrated: boolean = !!state.adaptCal;
  const adaptDays: number = state.adaptDays ?? 0;
  const adaptDaysMin: number = state.adaptDaysMin ?? 3;
  const adaptDaysMax: number = state.adaptDaysMax ?? 5;
  const adaptWipHours: number = state.adaptWipH ?? 0;
  const adaptSph: number = state.adaptSph ?? 6;
  const adaptBuffer: number = state.adaptBuf ?? 30;
  const adaptPeak: number = state.adaptPeak ?? -1;
  const hoursUnit: string = t('TR_HoursUnit', 'h');
  const minutesUnit: string = t('TR_MinutesUnit', 'min');

  return (
    <PanelContainer>
      <Header>
        <HeaderLeft>
          <HeaderIconBox>
            <TrafficRulesHeaderIcon />
          </HeaderIconBox>
          <HeaderTitle>{t('TR_Title', 'Traffic Rules')}</HeaderTitle>
        </HeaderLeft>
        <CloseButton onClick={onClose}>
          <CloseIcon />
        </CloseButton>
      </Header>

      {/* V444.0: Tab-Leiste (Konsens-Pattern: 11rem, uppercase, 0.3rem spacing, overflow/ellipsis) */}
      <TabBar>
        <Tab $active={activeTab === 0} onClick={() => setActiveTab(0)}>
          {t('TR_Tab1', 'Dispatch')}
        </Tab>
        {/* V445.2b: Tabs generisch "Demnächst" via TR_Soon — zukünftige Features stehen noch nicht fest */}
        <Tab $active={activeTab === 1} onClick={() => setActiveTab(1)}>
          {t('TR_Soon', 'SOON')}
        </Tab>
        <Tab $active={activeTab === 2} onClick={() => setActiveTab(2)}>
          {t('TR_Soon', 'SOON')}
        </Tab>
      </TabBar>

      {/* V444.0: Info-Banner mit Hover-Wechsel (TrafficPanel-Pattern) */}
      <InfoBanner>
        <div style={infoBannerIconStyle}><Info /></div>
        <InfoBannerText style={{ fontSize: bannerFontSize }}>
          {bannerText}
        </InfoBannerText>
      </InfoBanner>

      {/* V445.2b: TLE-Fork-Warnung (kurze Version, Vorbild traffic-panel UnassignedLanesWarning) */}
      {state.legacyFork && (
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
            {t('TRANSIT_LegacyForkWarningShort', 'TLE conflict detected. Please disable TLE or its forks.')}
          </div>
        </div>
      )}

      {/* V444.12: Scrollbarer Tab-Content — Header/Tabs/InfoBanner bleiben fest */}
      <div style={{ overflowY: 'auto', flexShrink: 1 }}>

      {/* V444.6: Rush-Fortschrittsbalken — Kalibrierung oder Rush-Countdown */}
      {activeTab === 0 && (() => {
        const hasAdaptive = SERVICES.some(svc => (state[`${svc.key}Mode`] ?? 0) === 1);
        if (!hasAdaptive) return null;

        // V444.16: Maske ist die Wahrheit — Countdown nur bei Maske, sonst Erhebungs-Status.
        // Kein Heuristik-Fallback: bei < 3 Tagen fahren Fahrzeuge normal (Zessons-Entscheid).
        const rush = adaptMask !== 0
          ? rushProgressFromMask(curHour, adaptMask)
          : { inRush: false, pct: 0, hoursLeft: 0 };
        let rH = Math.floor(rush.hoursLeft);
        let rM = Math.round((rush.hoursLeft - rH) * 60);
        if (rM >= 60) { rH += 1; rM = 0; } // V444.17 M-4: Rundung 59.5..59.99 → naechste volle Stunde

        const rushFillColor = rush.inRush
          ? 'rgba(239, 68, 68, 0.5)'
          : rush.pct > 70 ? 'rgba(245, 158, 11, 0.5)'
          : 'rgba(50, 180, 110, 0.3)';
        return (
          <div style={rushCardStyle}
            onMouseEnter={() => setHoveredInfo(
              t(adaptCalibrated ? 'TR_RushBarHover' : 'TR_CalibratingHover',
                adaptCalibrated ? 'Progress towards the next rush hour. Median of the last in-game days (up to {max}).'
                  : 'Collecting traffic data: {s} samples per in-game hour. Active after {min} complete days.')
              .replace('{s}', String(adaptSph)).replace('{min}', String(adaptDaysMin)).replace('{max}', String(adaptDaysMax)))}
            onMouseLeave={() => setHoveredInfo(null)}>
            <div style={rushCardHeaderStyle}>
              <div style={{ ...rushCardLabelStyle, display: 'flex', flexDirection: 'row', alignItems: 'center',
                color: rush.inRush ? 'rgba(239, 68, 68, 0.8)'
                  : adaptCalibrated ? 'rgba(50, 180, 110, 0.6)' : 'rgba(245, 158, 11, 0.7)' }}>
                {adaptCalibrated && (
                  <div style={{ width: '6rem', height: '6rem', background: 'rgba(50, 180, 110, 0.8)', marginRight: '6rem', flexShrink: 0, animation: 'tteRulesPulse 2s ease-in-out infinite' }} />
                )}
                {rush.inRush ? t('TR_RushActive', 'RUSH HOUR')
                  : adaptCalibrated ? t('TR_RushNext', 'NEXT RUSH')
                  : t('TR_Calibrating', 'TRAFFIC ANALYSIS')}
              </div>
              <div style={rushCardValueStyle}>
                {rush.inRush ? ''
                  : !adaptCalibrated
                    ? `${adaptDays}/${adaptDaysMin} ${t('TR_DaysUnit', 'days')} · ${adaptWipHours}/24 ${hoursUnit}`
                  : adaptMask === 0
                    ? (adaptPeak >= 0 ? `~${String(adaptPeak).padStart(2, '0')}:00 (${t('TR_NoRushEst', 'est.')})` : t('TR_NoRush', 'no rush detected'))
                  : `${rH}${hoursUnit} ${rM}${minutesUnit}`}
              </div>
            </div>
            {adaptCalibrated ? (
              <div style={rushTrackStyle}>
                <div style={{
                  ...rushTrackFillBase,
                  width: `${rush.pct}%`,
                  background: rushFillColor,
                }} />
              </div>
            ) : (
              <div style={{ display: 'flex', flexDirection: 'row', marginTop: '4rem' }}>
                {Array.from({ length: adaptDaysMin }, (_, i) => {
                  const done = i < adaptDays;
                  const running = i === adaptDays;
                  const fillPct = done ? 100 : running ? Math.min(100, (adaptWipHours / 24) * 100) : 0;
                  return (
                    <div key={i} style={{
                      flex: '1 1 0%', height: '4rem',
                      marginRight: i < adaptDaysMin - 1 ? '2rem' : '0rem',
                      background: 'rgba(255, 255, 255, 0.06)', position: 'relative',
                    }}>
                      <div style={{ position: 'absolute', left: '0rem', top: '0rem', height: '100%',
                        width: `${fillPct}%`, background: 'rgba(245, 158, 11, 0.6)' }} />
                    </div>
                  );
                })}
              </div>
            )}
          </div>
        );
      })()}

      {/* V444.12: Buffer-Slider mit Drag + Snap-on-Release (Flow-Rivers-Pattern) */}
      {activeTab === 0 && (() => {
        const hasAdaptive = SERVICES.some(svc => (state[`${svc.key}Mode`] ?? 0) === 1);
        if (!hasAdaptive) return null;
        const displayBuf = isBufDragging ? localBufValue : adaptBuffer;
        const bufPct = Math.min(100, (displayBuf / 60) * 100);
        return (
          <div style={{ padding: '6rem 16rem 8rem 16rem' }}
            onMouseEnter={() => setHoveredInfo(t('TR_BufferHover', 'Lead time before rush hour. Active tours are recalled.'))}
            onMouseLeave={() => setHoveredInfo(null)}>
            <div style={{ display: 'flex', flexDirection: 'row', alignItems: 'center', justifyContent: 'space-between', marginBottom: '6rem' }}>
              <div style={{ fontSize: '10rem', color: TEXT_SECONDARY }}>
                {t('TR_BufferLabel', 'Lead time')}
              </div>
              <div style={{ fontSize: '11rem', fontWeight: 600, color: TEXT_PRIMARY }}>
                {`${displayBuf} ${minutesUnit}`}
              </div>
            </div>
            <div ref={bufTrackRef}
              style={{ height: '16rem', position: 'relative', cursor: 'pointer' }}
              onMouseDown={handleBufMouseDown}>
              {/* Track-Hintergrund (duenn, zentriert) */}
              <div style={{ position: 'absolute', top: '6rem', left: 0, right: 0, height: '4rem', background: 'rgba(255, 255, 255, 0.15)' }} />
              {/* Fill links vom Knob */}
              <div style={{ position: 'absolute', top: '6rem', left: 0, height: '4rem', width: `${bufPct}%`, background: WERDER_GREEN_LIGHT }} />
              {/* Knob */}
              <div style={{
                position: 'absolute', top: '1rem',
                left: `${bufPct}%`, marginLeft: '-7rem',
                width: '14rem', height: '14rem',
                background: isBufDragging ? 'white' : WERDER_GREEN_LIGHT,
                cursor: isBufDragging ? 'grabbing' : 'grab',
                border: `2rem solid ${WERDER_GREEN_LIGHT}`,
              }} />
            </div>
          </div>
        );
      })()}

      {activeTab === 0 && (
      <Content>
        {SERVICES.map((svc) => {
          const mode: number = state[`${svc.key}Mode`] ?? 0;
          const fromHour: number = state[`${svc.key}From`] ?? 6;  // V444.12: Sperrzeit-Default 6-10
          const toHour: number = state[`${svc.key}To`] ?? 10;
          const isBlocked: boolean = !!state[svc.blkKey];
          const waiting: number = state[svc.waitKey] ?? 0;

          // V444.1: Rote Segmente fuer die 24h-Zeitleiste berechnen
          const redSegments = computeRedSegments(mode, fromHour, toHour, adaptMask);
          // V444.1: Zeitmarker-Position (Prozent der 24h-Leiste)
          const markerPct = (curHour / 24) * 100;

          return (
            <ServiceCard key={svc.key}
              onMouseEnter={() => setHoveredInfo(t(svc.descKey, svc.descFallback))}
              onMouseLeave={() => setHoveredInfo(null)}
            >
              <ServiceHeader>
                <div style={svcNameRowStyle}>
                  {mode !== 0 && (
                    <div style={isBlocked ? dotBlockedStyle : dotAllowedStyle} />
                  )}
                  <div style={svcIconContainerStyle}><svc.icon /></div>
                  <ServiceName>{t(svc.labelKey, svc.labelFallback)}</ServiceName>
                </div>
                {mode !== 0 && waiting > 0 && (
                  <div style={isBlocked ? waitBadgeBlockedStyle : waitBadgeActiveStyle}
                    onMouseEnter={() => setHoveredInfo(t(isBlocked ? 'TR_BadgeBlockedHover' : 'TR_BadgeActiveHover',
                      isBlocked ? 'Estimated vehicle tours backlogged.' : 'Estimated pending vehicle tours.'))}
                    onMouseLeave={() => setHoveredInfo(null)}>
                    <div style={waitBadgeIconStyle}>
                      {isBlocked ? <WaitPauseIcon /> : <DispatchPlayIcon />}
                    </div>
                    {`${waiting}`}
                  </div>
                )}
              </ServiceHeader>
              <ModeRow>
                {[0, 1, 2].map((m) => (
                  <ModeButton
                    key={m}
                    $active={mode === m}
                    onClick={() => setServiceValue(`${svc.key}Mode`, m)}
                    onMouseEnter={() => setHoveredInfo(t(MODE_HOVER_KEYS[m], MODE_HOVER_FALLBACKS[m]))}
                    onMouseLeave={() => setHoveredInfo(null)}
                  >
                    {(() => { const Icon = MODE_ICONS[m]; return <Icon />; })()}
                    <div style={{ marginTop: '2rem' }}>{t(MODE_LABELS[m], MODE_FALLBACKS[m])}</div>
                  </ModeButton>
                ))}
              </ModeRow>

              {/* V444.1: 24h-Zeitleiste — duenner Balken unter dem ServiceHeader.
                  Gruen (erlaubt) = Hintergrund, rote Segmente = blockiert,
                  weisser Strich = aktuelle Uhrzeit. Nur sichtbar wenn mode !== 0. */}
              {mode !== 0 && (
                <div style={timelineContainerStyle}
                  onMouseEnter={() => setHoveredInfo(t('TR_TimelineHover', 'Green = vehicles may dispatch. Red = restricted time.'))}
                  onMouseLeave={() => setHoveredInfo(null)}>
                  {/* V444.6/V444.18: Orange Puffer-Segmente VOR Sperr-Bloecken (Adaptiv kalibriert + Manuell) */}
                  {((mode === 1 && adaptCalibrated) || mode === 2) && adaptBuffer > 0 && redSegments.flatMap((seg, i) => {
                    const bufHours = adaptBuffer / 60;
                    const rawStart = seg[0] - bufHours;
                    if (rawStart >= 0) {
                      return [<div key={`b${i}`} style={{ ...timelineBufferBase, left: `${(rawStart / 24) * 100}%`, width: `${(bufHours / 24) * 100}%` }} />];
                    }
                    // Wrap: Puffer ragt ueber Mitternacht → zwei Segmente
                    return [
                      <div key={`b${i}a`} style={{ ...timelineBufferBase, left: `${((24 + rawStart) / 24) * 100}%`, width: `${((-rawStart) / 24) * 100}%` }} />,
                      <div key={`b${i}b`} style={{ ...timelineBufferBase, left: '0%', width: `${(seg[0] / 24) * 100}%` }} />,
                    ];
                  })}
                  {redSegments.map((seg, i) => (
                    <div key={`r${i}`} style={{
                      ...timelineRedBase,
                      left: `${(seg[0] / 24) * 100}%`,
                      width: `${((seg[1] - seg[0]) / 24) * 100}%`,
                    }} />
                  ))}
                  <div style={{
                    ...timelineMarkerBase,
                    left: `${markerPct}%`,
                  }} />
                </div>
              )}

              {mode === 2 && (() => {
                const fromField = `${svc.key}From`;
                const toField = `${svc.key}To`;
                // V444.14 (N-4): Wrap erlaubt (from > to = Sperre ueber Mitternacht); einzige Grenze from !== to (Drag-Handler)
                const dispFrom = hourDrag?.field === fromField ? hourDrag.value : fromHour;
                const dispTo = hourDrag?.field === toField ? hourDrag.value : toHour;
                const fromPct = (Math.max(0, Math.min(23, dispFrom)) / 24) * 100;
                const toPct = (Math.max(0, Math.min(23, dispTo)) / 24) * 100;
                return (
                <>
                {/* Key-Name TR_Allowed ist historisch (Erlaubt-Fenster bis V444.11); traegt seit V444.12 den
                    Sperrzeit-Text in 15 Sprachen — bewusst nicht umbenannt (V444.14, Audit N-6) */}
                <div style={{ marginTop: '8rem', fontSize: '9rem', color: 'rgba(255, 255, 255, 0.5)', textTransform: 'uppercase', letterSpacing: '0.3rem', marginBottom: '4rem' }}
                  onMouseEnter={() => setHoveredInfo(t('TR_HourHover', 'During this time window, no vehicles will be dispatched for this service.'))}
                  onMouseLeave={() => setHoveredInfo(null)}
                >{t('TR_Allowed', 'Blocked hours')}</div>
                {/* Von-Slider: links nach rechts */}
                <div style={{ display: 'flex', flexDirection: 'row', alignItems: 'center', marginBottom: '6rem' }}>
                  <div style={{ fontSize: '10rem', color: TEXT_SECONDARY, width: '36rem' }}>{t('TR_FromHour', 'From')}</div>
                  <div style={{ position: 'relative', height: '16rem', flex: '1', cursor: 'pointer' }}
                    onMouseDown={(e) => handleHourMouseDown(fromField, fromHour, toHour, e)}>
                    <div style={{ position: 'absolute', top: '6rem', left: 0, right: 0, height: '4rem', background: 'rgba(255, 255, 255, 0.15)' }} />
                    <div style={{ position: 'absolute', top: '6rem', left: 0, height: '4rem', width: `${fromPct}%`, background: WERDER_GREEN_LIGHT }} />
                    <div style={{
                      position: 'absolute', top: '1rem', left: `${fromPct}%`, marginLeft: '-7rem',
                      width: '14rem', height: '14rem',
                      background: hourDrag?.field === fromField ? 'white' : WERDER_GREEN_LIGHT,
                      cursor: hourDrag?.field === fromField ? 'grabbing' : 'grab',
                      border: `2rem solid ${WERDER_GREEN_LIGHT}`,
                    }} />
                  </div>
                  <div style={{ fontSize: '11rem', fontWeight: 600, color: TEXT_PRIMARY, width: '44rem', textAlign: 'right' }}>{`${String(dispFrom).padStart(2, '0')}:00`}</div>
                </div>
                {/* Bis-Slider: rechts nach links (Fill von rechts) */}
                <div style={{ display: 'flex', flexDirection: 'row', alignItems: 'center' }}>
                  <div style={{ fontSize: '10rem', color: TEXT_SECONDARY, width: '36rem' }}>{t('TR_ToHour', 'To')}</div>
                  <div style={{ position: 'relative', height: '16rem', flex: '1', cursor: 'pointer' }}
                    onMouseDown={(e) => handleHourMouseDown(toField, toHour, fromHour, e)}>
                    <div style={{ position: 'absolute', top: '6rem', left: 0, right: 0, height: '4rem', background: 'rgba(255, 255, 255, 0.15)' }} />
                    <div style={{ position: 'absolute', top: '6rem', right: 0, height: '4rem', width: `${100 - toPct}%`, background: WERDER_GREEN_LIGHT }} />
                    <div style={{
                      position: 'absolute', top: '1rem', left: `${toPct}%`, marginLeft: '-7rem',
                      width: '14rem', height: '14rem',
                      background: hourDrag?.field === toField ? 'white' : WERDER_GREEN_LIGHT,
                      cursor: hourDrag?.field === toField ? 'grabbing' : 'grab',
                      border: `2rem solid ${WERDER_GREEN_LIGHT}`,
                    }} />
                  </div>
                  <div style={{ fontSize: '11rem', fontWeight: 600, color: TEXT_PRIMARY, width: '44rem', textAlign: 'right' }}>{`${String(dispTo).padStart(2, '0')}:00`}</div>
                </div>
                </>
                );
              })()}
            </ServiceCard>
          );
        })}
      </Content>
      )}

      {/* V444.4: 24h Activity Chart mit Service-Typ-Filter (Ampelsteuerungs-Referenz) */}
      {activeTab === 0 && (() => {
        // V444.4: Daten-Array je nach Filter waehlen
        const sparkSrc: number[] = chartFilter === 'garbage' ? (state.sparkG ?? [])
          : chartFilter === 'post' ? (state.sparkP ?? [])
          : chartFilter === 'maintenance' ? (state.sparkM ?? [])
          : chartFilter === 'policePatrol' ? (state.sparkPP ?? [])
          : (state.sparkAll ?? []);
        if (sparkSrc.length !== 24) return null;

        // Ring-Buffer rotieren: currentHour rechts (neueste), -24h links (aelteste)
        const currentHourInt = Math.max(0, Math.min(23, Math.floor(curHour)));
        const rotated: number[] = [];
        for (let i = 0; i < 24; i++) {
          rotated.push(sparkSrc[(currentHourInt + 1 + i) % 24]);
        }

        // Y-Achse: auf naechste "schoene" Zahl aufrunden
        const maxRaw = Math.max(...rotated, 1);
        const niceMax = maxRaw <= 10 ? 10
          : maxRaw <= 50 ? Math.ceil(maxRaw / 10) * 10
          : maxRaw <= 200 ? Math.ceil(maxRaw / 50) * 50
          : maxRaw <= 1000 ? Math.ceil(maxRaw / 100) * 100
          : maxRaw <= 5000 ? Math.ceil(maxRaw / 500) * 500
          : Math.ceil(maxRaw / 1000) * 1000;

        // SVG-Koordinaten (Ampelsteuerungs-Vorbild: 320x64, padX/padY=2)
        const W = 320; const H = 64; const PX = 2; const PY = 2;
        const points: string[] = [];
        for (let i = 0; i < 24; i++) {
          const x = (i / 23) * (W - PX * 2) + PX;
          const y = H - PY - (rotated[i] / niceMax) * (H - PY * 2);
          points.push(`${x},${y}`);
        }

        const linePath = `M${points.join(' L')}`;
        const areaPath = `${linePath} L${W - PX},${H - PY} L${PX},${H - PY} Z`;

        // Live-Dot am rechten Rand (neuester Datenpunkt)
        const dotX = W - PX;
        const dotY = H - PY - (rotated[23] / niceMax) * (H - PY * 2);

        return (
          <div style={chartSectionStyle}>
            <div style={chartCardStyle}
              onMouseEnter={() => setHoveredInfo(t('TR_ChartHover', '24-hour history of estimated pending tours.'))}
              onMouseLeave={() => setHoveredInfo(null)}>
              {/* V444.12: Titel in eigener Zeile, Buttons darunter symmetrisch */}
              <div style={chartTitleStyle}>
                {t('TR_SparkTitle', 'Est. Pending Tours (24h)')}
              </div>
              <div style={{ display: 'flex', flexDirection: 'row', marginBottom: '8rem' }}>
                  {[
                    { key: 'all', filter: 'all', hoverKey: 'TR_FilterAllHover', hoverFb: 'Shows all service types combined.', label: t('TR_FilterAll', 'ALL'), icon: null },
                    { key: 'garbage', filter: 'garbage', hoverKey: 'TR_GarbageLabel', hoverFb: 'Garbage collection', label: t('TR_FilterGarbage', 'Garb.'), icon: SvcGarbageIcon18 },
                    { key: 'post', filter: 'post', hoverKey: 'TR_PostLabel', hoverFb: 'Mail delivery', label: t('TR_FilterPost', 'Mail'), icon: SvcPostIcon18 },
                    { key: 'maint', filter: 'maintenance', hoverKey: 'TR_MaintenanceLabel', hoverFb: 'Road maintenance', label: t('TR_FilterMaint', 'Maint.'), icon: SvcMaintenanceIcon18 },
                    { key: 'police', filter: 'policePatrol', hoverKey: 'TR_PolicePatrolLabel', hoverFb: 'Police patrols', label: t('TR_FilterPolice', 'Police'), icon: SvcPoliceIcon18 },
                  ].map((btn, idx, arr) => {
                    const Icon = btn.icon;
                    const dynFont = btn.label.length > 7 ? '8rem' : '9rem';
                    const isActive = chartFilter === btn.filter;
                    const isHovered = hoveredFilterBtn === btn.key;
                    return (
                      <div key={btn.key} style={{
                        ...(isActive ? chartFilterBtnActive : chartFilterBtnInactive),
                        flex: '1 1 0%',
                        fontSize: dynFont,
                        marginRight: idx < arr.length - 1 ? '4rem' : '0',
                        ...(!isActive && isHovered ? { background: 'rgba(255, 255, 255, 0.10)', color: 'rgba(255, 255, 255, 0.6)' } : {}),
                      }}
                        onClick={() => setChartFilter(btn.filter)}
                        onMouseEnter={() => { setHoveredFilterBtn(btn.key); setHoveredInfo(t(btn.hoverKey, btn.hoverFb)); }}
                        onMouseLeave={() => { setHoveredFilterBtn(null); setHoveredInfo(null); }}>
                        {Icon && <Icon />}
                        {Icon && <span style={{ marginLeft: '3rem' }}>{btn.label}</span>}
                        {!Icon && btn.label}
                      </div>
                    );
                  })}
              </div>
              <div style={chartRowStyle}>
                <div style={chartYAxisStyle}>
                  <span>{niceMax}</span>
                  <span style={chartYAxisMidStyle}>{Math.round(niceMax / 2)}</span>
                  <span>0</span>
                </div>
                <div style={chartWrapStyle}>
                  <svg viewBox={`0 0 ${W} ${H}`} style={chartSvgStyle}>
                    <defs>
                      <linearGradient id="trSparkGrad" x1="0" y1="0" x2="0" y2="1">
                        <stop offset="0%" stopColor={WERDER_GREEN_LIGHT} stopOpacity={0.3}/>
                        <stop offset="100%" stopColor={WERDER_GREEN_LIGHT} stopOpacity={0.02}/>
                      </linearGradient>
                    </defs>
                    {/* Grid: Rahmen */}
                    <rect x={PX} y={PY} width={W - PX * 2} height={H - PY * 2}
                      fill="none" stroke="rgba(255,255,255,0.10)" strokeWidth={0.5} />
                    {/* Grid: vertikale 6h-Linien (Positionen 6, 12, 18 im rotierten Array) */}
                    {[6, 12, 18].map((slot) => {
                      const gx = (slot / 23) * (W - PX * 2) + PX;
                      return <line key={slot} x1={gx} y1={PY} x2={gx} y2={H - PY}
                        stroke="rgba(255,255,255,0.06)" strokeWidth={0.5} />;
                    })}
                    {/* Grid: horizontale Hilfslinien bei 25/50/75% */}
                    {[0.25, 0.5, 0.75].map((frac) => {
                      const gy = PY + frac * (H - PY * 2);
                      return <line key={frac} x1={PX} y1={gy} x2={W - PX} y2={gy}
                        stroke={frac === 0.5 ? 'rgba(255,255,255,0.08)' : 'rgba(255,255,255,0.04)'}
                        strokeWidth={0.5} />;
                    })}
                    {/* Gradient-Fill unter der Linie */}
                    <path d={areaPath} fill="url(#trSparkGrad)"/>
                    {/* Datenlinie */}
                    <path d={linePath} fill="none" stroke={WERDER_GREEN_LIGHT} strokeWidth={1.5}/>
                    {/* Live-Indikator am rechten Rand (eckig, Cohtml-safe) */}
                    {rotated[23] > 0 && (
                      <>
                        <rect x={dotX - 4} y={dotY - 4} width={8} height={8} fill="rgba(50,180,110,0.4)" />
                        <rect x={dotX - 3} y={dotY - 3} width={6} height={6} fill={WERDER_GREEN_LIGHT} />
                      </>
                    )}
                  </svg>
                </div>
              </div>
              <div style={chartLabelsStyle}>
                <span>-24h</span>
                <span>-18h</span>
                <span>-12h</span>
                <span>-6h</span>
                <span>{t('Now', 'Now')}</span>
              </div>
            </div>
          </div>
        );
      })()}

      {/* V444.20: Coming-Soon-Tabs — Feature-Vorschau mit Beschreibung */}
      {(activeTab === 1 || activeTab === 2) && (
        <Content>
          <div style={{
            display: 'flex', flexDirection: 'column', alignItems: 'center',
            padding: '32rem 16rem', marginTop: '8rem',
          }}>
            <div style={{
              display: 'flex', flexDirection: 'row', alignItems: 'center', justifyContent: 'center',
              padding: '8rem 16rem', marginBottom: '12rem',
              background: 'rgba(245, 158, 11, 0.08)',
              border: '1rem solid rgba(245, 158, 11, 0.2)',
            }}>
              <svg width="14" height="14" viewBox="0 0 14 14" fill="none" style={{ marginRight: '6rem', flexShrink: 0 }}>
                <circle cx="7" cy="7" r="6" stroke="rgba(245, 158, 11, 0.6)" strokeWidth="1.5" />
                <path d="M7 4v3.5M7 9.5v.5" stroke="rgba(245, 158, 11, 0.6)" strokeWidth="1.5" strokeLinecap="round" />
              </svg>
              <span style={{ fontSize: '10rem', fontWeight: 600, color: 'rgba(245, 158, 11, 0.8)' }}>
                {t('TR_ComingSoon', 'This feature is in development.')}
              </span>
            </div>
            <div style={{ fontSize: '11rem', color: TEXT_SECONDARY, textAlign: 'center', maxWidth: '280rem' }}>
              {activeTab === 1
                ? t('TR_Tab2Info', 'Coming soon: Allow right turns at red for selected intersections.')
                : t('TR_Tab3Info', 'Coming soon: Reduced signal cycles during nighttime hours.')}
            </div>
          </div>
        </Content>
      )}

      </div>{/* Ende scrollbarer Tab-Content */}
    </PanelContainer>
  );
}
