/**
 * SimSettingsPanel — V442.55
 *
 * Simulationseinstellungen: 4 Pathfinding-Kosten-Slider (0-500%, Default 100% = Vanilla).
 * Vorbild: Flow Rivers Panel (Slider-Drag-Mechanik, ToggleTile-Optik, Info-Banner).
 * Jeder Slider: SVG-Icon, Label, Wert-Badge, Beschreibung, Drag-Track.
 * Reset-Button setzt alle auf 100%. 1:1 Sync mit Options-Menue (Backend-Binding).
 *
 * CS2-UI Regeln: kein calc(), rem-Einheiten, keine Emojis, styled-components,
 * trigger()/bindValue()/useValue() aus cs2/api, kein gap/inline-flex/position:fixed.
 */

import { useContext, useCallback, useEffect, useMemo, useRef, useState, CSSProperties } from 'react';
import styled from 'styled-components';
import { bindValue, useValue, trigger } from 'cs2/api';

import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import Info from '@/components/common/icons/info';

// =============================================================================
// FARB-KONSTANTEN (TTE-Konvention, aus GreenWavePanel/FlowRivers uebernommen)
// =============================================================================

const WERDER_GREEN = 'rgba(30, 144, 83, 1)';
const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.7)';
const TEXT_DIM = 'rgba(255, 255, 255, 0.35)';
const BORDER = 'rgba(255, 255, 255, 0.08)';
const BG_DARK = 'rgba(0, 0, 0, 0.15)';
const AMBER = 'rgba(245, 158, 11, 1)';

// =============================================================================
// BINDING (Module-Ebene — kein Memory-Leak, Muster V402.3.1 FE-C1)
// =============================================================================

const simSettingsState$ = bindValue<string>('C2VM.TLE', 'tle.simSettingsState', '{}');

// =============================================================================
// STYLED COMPONENTS
// =============================================================================

// V442.55 Polish: Abgleich gegen Flow-Rivers-Panel (End-to-End-Trace, Jens-Auftrag):
// 400rem Breite (wie FR), font-size 14rem (TTE-Standard), var(--textColor) statt fester Wert,
// border-radius: 0 explizit, kein max-height/border-left.
const PanelContainer = styled.div`
  width: 400rem;
  display: flex;
  flex-direction: column;
  background-color: var(--ttePanelBg);
  backdrop-filter: var(--ttePanelBlur);
  border-radius: 0;
  box-shadow: 0 8rem 32rem rgba(0, 0, 0, 0.6), 0 0 1rem rgba(255, 255, 255, 0.05);
  border: 1rem solid ${BORDER};
  color: var(--textColor);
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

// V442.55: overflow/ellipsis/nowrap wie Flow-Rivers PanelTitle (Schutz bei langen Uebersetzungen)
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

// V442.55 Polish: transition hinzugefuegt (flow-rivers/function-selection Konvention)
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

// V442.55 Layout-Fix: KEIN flex:1/overflow-y/min-height — PanelContainer hat keine feste Hoehe,
// daher gibt es keinen "freien Platz" den flex-grow verteilen koennte; flex-basis:0 plus
// overflow-y:auto liess den Content auf Hoehe 0 kollabieren (Ingame: nur Header+Banner sichtbar).
// Content waechst jetzt einfach mit seinen Kindern (4 Cards + Reset passen auf jeden Screen).
// V442.55: Padding wie Flow-Rivers Content (14/16/16/16)
const Content = styled.div`
  padding: 14rem 16rem 16rem 16rem;
  display: flex;
  flex-direction: column;
`;

// V442.55 Polish: EXAKT die Flow-Rivers/GWP-Konvention (V442.2 Flacker-Fix):
// FESTE height 52rem (nicht min-height!), overflow hidden, gruener TTE-Ton,
// Icon 20rem/0.7, Text 12rem/0.85. min-height war genau die Flacker-Ursache.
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

const InfoBannerIcon: CSSProperties = {
  width: '20rem',
  height: '20rem',
  marginRight: '10rem',
  flexShrink: 0,
  opacity: 0.7,
};

// V442.55: font-size NICHT hier — wird inline dynamisch gesetzt (bannerFontSize),
// damit lange Uebersetzungen in die feste 52rem-Hoehe passen (TTE-Muster traffic-panel:2439).
const InfoBannerText = styled.div`
  line-height: 1.3;
  color: rgba(255, 255, 255, 0.85);
  flex: 1 1 0%;
  min-width: 0;
`;

// V442.56: Warn-Banner fuer Mod-Konflikt-Erkennung (Amber-Ton, TTE-Konvention).
// KEIN border-left (V442.55 AI-Pattern-Verbot) — uniform border wie alle TTE-Panels.
// KEINE feste Hoehe — waechst mit dem Text (variable Laenge je nach Mod-Name/Sprache).
const ConflictBanner = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 8rem 12rem;
  border-bottom: 1rem solid rgba(245, 158, 11, 0.2);
  background: rgba(245, 158, 11, 0.08);
  flex-shrink: 0;
`;

// V442.56: Warnsymbol-Icon (Dreieck mit Ausrufezeichen, Amber)
const ConflictIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none" style={{ marginRight: '10rem', flexShrink: 0 }}>
    <path d="M12 2L1 21h22L12 2z" stroke="rgba(245,158,11,0.85)" strokeWidth="2" strokeLinejoin="round" fill="none"/>
    <line x1="12" y1="10" x2="12" y2="15" stroke="rgba(245,158,11,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <circle cx="12" cy="18" r="1" fill="rgba(245,158,11,0.85)"/>
  </svg>
);

// --- SLIDER CARD ---

const SliderCard = styled.div`
  padding: 12rem;
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid ${BORDER};
  margin-bottom: 8rem;
  flex-shrink: 0;
`;

const CardHeader = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  margin-bottom: 8rem;
`;

const CardIconBox = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.25);
  margin-right: 10rem;
  flex-shrink: 0;
`;

const CardLabel = styled.div`
  flex: 1 1 0%;
  min-width: 0;
  font-size: 12rem;
  font-weight: 600;
  color: ${TEXT_PRIMARY};
`;

const CardDesc = styled.div`
  font-size: 10rem;
  color: ${TEXT_DIM};
  line-height: 1.35;
  margin-bottom: 8rem;
`;

const SliderRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
`;

const SliderTrack = styled.div`
  flex: 1 1 0%;
  height: 6rem;
  background: rgba(255, 255, 255, 0.15);
  position: relative;
  cursor: pointer;
`;

// V443.34 (M2): $percent aus styled-props entfernt (CSS-Leak-Bugklasse V443.19 P1/P2).
const SliderFill = styled.div`
  position: absolute;
  top: 0;
  left: 0;
  height: 100%;
  background: ${WERDER_GREEN};
`;

const SliderThumb = styled.div`
  position: absolute;
  top: -5rem;
  width: 16rem;
  height: 16rem;
  margin-left: -8rem;
  background: ${WERDER_GREEN_LIGHT};
  cursor: grab;
  &:hover {
    background: white;
  }
`;

// V442.55: Wert-Badge rechts vom Label — Default (100) = dezent, abweichend = Farb-Akzent
const ValueBadge = styled.div<{ $isDefault: boolean }>`
  font-size: 11rem;
  font-weight: 700;
  padding: 2rem 8rem;
  margin-left: 8rem;
  flex-shrink: 0;
  color: ${p => p.$isDefault ? TEXT_SECONDARY : 'white'};
  background: ${p => p.$isDefault ? 'rgba(255, 255, 255, 0.06)' : 'rgba(30, 144, 83, 0.3)'};
  border: 1rem solid ${p => p.$isDefault ? BORDER : 'rgba(30, 144, 83, 0.5)'};
`;

// --- RESET BUTTON ---

const ResetButton = styled.div<{ $disabled: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: center;
  padding: 10rem 16rem;
  margin-top: 4rem;
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  background: ${p => p.$disabled ? 'rgba(0, 0, 0, 0.08)' : 'rgba(245, 158, 11, 0.12)'};
  border: 1rem solid ${p => p.$disabled ? BORDER : 'rgba(245, 158, 11, 0.35)'};
  color: ${p => p.$disabled ? TEXT_DIM : AMBER};
  font-size: 12rem;
  font-weight: 600;
  opacity: ${p => p.$disabled ? 0.5 : 1};
  &:hover {
    background: ${p => p.$disabled ? 'rgba(0, 0, 0, 0.08)' : 'rgba(245, 158, 11, 0.2)'};
  }
`;

// =============================================================================
// SVG ICONS
// =============================================================================

// V442.55 Opus-5-Design: Fussgaenger-Piktogramm (Kopf + Rumpf + Arme + V-Beine)
const CrosswalkIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <circle cx="12" cy="4.5" r="2.2" fill="rgba(255,255,255,0.85)"/>
    <line x1="12" y1="7" x2="12" y2="14" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="8" y1="10.5" x2="16" y2="10.5" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="12" y1="14" x2="8" y2="21" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="12" y1="14" x2="16" y2="21" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
  </svg>
);

// V442.55 Opus-5-Design: U-Turn (Halbkreis-Bogen nach unten + Chevron oben rechts)
const UTurnIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M7 5v10a5 5 0 0 0 10 0V5" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/>
    <polyline points="14,8 17,5 20,8" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" fill="none"/>
  </svg>
);

// V442.55 Opus-5-Design: Abbiegen (90-Grad-Kurve von unten nach rechts + Chevron)
const TurningIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M6 20V11a3 3 0 0 1 3-3h9" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/>
    <polyline points="15,5 18,8 15,11" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" fill="none"/>
  </svg>
);

// V442.55 Opus-5-Design: Spurwechsel (halbtransparente Spurlinien + diagonaler Pfeil)
const LaneChangeIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <line x1="6" y1="4" x2="6" y2="20" stroke="rgba(255,255,255,0.35)" strokeWidth="1.5" strokeLinecap="round"/>
    <line x1="18" y1="4" x2="18" y2="20" stroke="rgba(255,255,255,0.35)" strokeWidth="1.5" strokeLinecap="round"/>
    <path d="M9 17l6-10" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <polyline points="12,5 15,7 17.5,5" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" fill="none"/>
  </svg>
);

// V443.56: Extra Clear Time Icon — 1:1 proportional zu tte-icon.svg:27-30.
// Koerper: 12×20, rx=3 (25%). Rot+Gruen als GRAUE Lampen (aus), Gelb VOLL leuchtend + Glow.
// Kommuniziert sofort: "hier geht es nur um die Gelbphase".
const ExtraClearTimeIcon = () => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <rect x="6" y="2" width="12" height="20" rx="3" fill="rgba(255,255,255,0.9)"/>
    <circle cx="12" cy="7" r="2.5" fill="rgba(180,180,180,0.4)"/>
    <circle cx="12" cy="12" r="4" fill="rgba(245,158,11,0.2)"/>
    <circle cx="12" cy="12" r="2.5" fill="#F59E0B"/>
    <circle cx="12" cy="17" r="2.5" fill="rgba(180,180,180,0.4)"/>
  </svg>
);

// V442.55 Opus-5-Design: Equalizer/3-Regler, 26x26 fuer 36rem-HeaderIconBox
// (Flow-Rivers-Konvention: 26px in 36rem = ~72% Fuellung). Versetzte Knopf-
// Positionen (15/8/13) kommunizieren "verschiedene Einstellungen".
const SimSettingsHeaderIcon = () => (
  <svg width="26" height="26" viewBox="0 0 24 24" fill="none">
    <line x1="4" y1="7" x2="20" y2="7" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="4" y1="12" x2="20" y2="12" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="4" y1="17" x2="20" y2="17" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <circle cx="15" cy="7" r="2.2" fill="rgba(255,255,255,0.85)"/>
    <circle cx="8" cy="12" r="2.2" fill="rgba(255,255,255,0.85)"/>
    <circle cx="13" cy="17" r="2.2" fill="rgba(255,255,255,0.85)"/>
  </svg>
);

// V442.55 Opus-5-Design: Reset (270-Grad-Bogen + L-Pfeilhaken). Fester Amber-Wert
// (currentColor funktioniert in Cohtml NICHT, V419.24). Disabled via Parent-opacity.
const ResetIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none">
    <path d="M21 12a9 9 0 1 1-3-6.7" stroke="rgba(245,158,11,1)" strokeWidth="2.5" strokeLinecap="round" strokeLinejoin="round"/>
    <polyline points="21,3 21,9 15,9" stroke="rgba(245,158,11,1)" strokeWidth="2.5" strokeLinecap="round" strokeLinejoin="round" fill="none"/>
  </svg>
);

const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// =============================================================================
// SLIDER CONFIG
// =============================================================================

const SLIDER_MIN = 0;
const SLIDER_MAX = 500;
const SLIDER_STEP = 10;

interface SliderConfig {
  key: string;           // State-Key im JSON
  triggerName: string;   // Backend-Trigger-Name
  labelKey: string;      // Loca-Key fuer Label
  labelFallback: string; // Fallback
  descKey: string;       // Loca-Key fuer Beschreibung
  descFallback: string;  // Fallback
  icon: () => JSX.Element;
}

const SLIDERS: SliderConfig[] = [
  {
    key: 'crosswalkCost',
    triggerName: 'tle.setSimCrosswalkCost',
    labelKey: 'SIM_CrosswalkLabel',
    labelFallback: 'Unsignalized crossing',
    descKey: 'SIM_CrosswalkDesc',
    descFallback: 'Penalty for crossing streets without traffic signals. Affects all unmarked crossings city-wide. 300% = strong detours to reach a signal.',
    icon: CrosswalkIcon,
  },
  {
    key: 'uturnCost',
    triggerName: 'tle.setSimUturnCost',
    labelKey: 'SIM_UturnLabel',
    labelFallback: 'U-turns',
    descKey: 'SIM_UturnDesc',
    descFallback: 'Penalty for U-turns at intersections. 300% = longer routes preferred over turning around. 0% = free U-turns.',
    icon: UTurnIcon,
  },
  {
    key: 'turningCost',
    triggerName: 'tle.setSimTurningCost',
    labelKey: 'SIM_TurningLabel',
    labelFallback: 'Turning',
    descKey: 'SIM_TurningDesc',
    descFallback: 'Cost for turning at intersections (affects all route planning city-wide). 300% = vehicles prefer straighter routes even if slightly longer.',
    icon: TurningIcon,
  },
  {
    key: 'laneCrossCost',
    triggerName: 'tle.setSimLaneCrossCost',
    labelKey: 'SIM_LaneCrossLabel',
    labelFallback: 'Lane changes',
    descKey: 'SIM_LaneCrossDesc',
    descFallback: 'Cost for each lane change along the entire route, not just at intersections. 300% = earlier lane commitment, fewer last-second merges.',
    icon: LaneChangeIcon,
  },
];

// =============================================================================
// COMPONENT
// =============================================================================

interface SimSettingsPanelProps {
  onClose: () => void;
}

export default function SimSettingsPanel({ onClose }: SimSettingsPanelProps) {
  const locale = useContext(LocaleContext);
  const t = (key: string, fallback?: string) => getString(locale, key) || fallback || key;

  // State vom Backend
  const rawState = useValue(simSettingsState$);
  const state = useMemo(() => {
    try { return JSON.parse(rawState); }
    catch { return {}; }
  }, [rawState]);

  // V442.61: Backend meldet disabled=true wenn Fremd-Mod aktiv → Slider ausgrauen
  const isDisabled = !!state.disabled;

  // Mount-Push (V426.92-Muster: async-Trigger-Race beim Panel-Mount)
  useEffect(() => {
    trigger('C2VM.TLE', 'tle.setSimSettingsPanelVisible', true);
    return () => {
      // V442.60 L4: Offenen Drag bei Unmount committen — sonst geht der letzte Wert verloren
      // wenn der User waehrend eines Slider-Drags ESC drueckt oder den Tab wechselt.
      // Refs statt State, weil useEffect-Cleanup den State des LETZTEN Renders sieht.
      if (activeDragRef.current != null && lastDragValueRef.current != null) {
        // V443.48: Extra Clear Time Slider hat eigenen Trigger-Namen
        if (activeDragRef.current === 'extraClearTime') {
          trigger('C2VM.TLE', 'tle.setExtraClearTimeTicks', lastDragValueRef.current);
        } else {
          const cfg = SLIDERS.find(s => s.key === activeDragRef.current);
          if (cfg) {
            trigger('C2VM.TLE', cfg.triggerName, lastDragValueRef.current);
          }
        }
      }
      trigger('C2VM.TLE', 'tle.setSimSettingsPanelVisible', false);
    };
  }, []);

  // --- SLIDER DRAG (je Slider unabhaengiger State) ---
  // Key: slider config key → lokaler Drag-Wert
  const [dragState, setDragState] = useState<Record<string, number | null>>({});
  const [activeDrag, setActiveDrag] = useState<string | null>(null);
  // V442.60 L4: Refs parallel zum State — useEffect-Cleanup sieht State vom letzten Render,
  // nicht vom Unmount-Zeitpunkt. Refs sind immer aktuell → Cleanup kann den letzten Drag-Wert committen.
  const activeDragRef = useRef<string | null>(null);
  const lastDragValueRef = useRef<number | null>(null);
  const trackRefs = useRef<Record<string, HTMLDivElement | null>>({});

  const calculateValue = useCallback((clientX: number, key: string): number => {
    const track = trackRefs.current[key];
    if (!track) return -1;
    const rect = track.getBoundingClientRect();
    if (!(rect.width > 0)) return -1;
    const percent = Math.max(0, Math.min(1, (clientX - rect.left) / rect.width));
    const raw = SLIDER_MIN + percent * (SLIDER_MAX - SLIDER_MIN);
    return Math.max(SLIDER_MIN, Math.min(SLIDER_MAX, Math.round(raw / SLIDER_STEP) * SLIDER_STEP));
  }, []);

  const handleMouseDown = useCallback((e: React.MouseEvent<HTMLDivElement>, cfg: SliderConfig) => {
    e.preventDefault();
    e.stopPropagation();
    if (isDisabled) return; // V442.61: Slider bei Fremd-Mod komplett deaktiviert
    const v = calculateValue(e.clientX, cfg.key);
    if (v < 0) return;
    activeDragRef.current = cfg.key;       // V442.60 L4
    lastDragValueRef.current = v;           // V442.60 L4
    setActiveDrag(cfg.key);
    setDragState(prev => ({ ...prev, [cfg.key]: v }));
  }, [calculateValue, isDisabled]); // V443.22: isDisabled in deps (Fable M5 — stale Closure)

  const handleMouseMove = useCallback((e: MouseEvent) => {
    if (!activeDrag) return;
    // V443.48: Extra Clear Time Slider hat eigenes Range (1-5 statt 0-500)
    if (activeDrag === 'extraClearTime') {
      const track = trackRefs.current['extraClearTime'];
      if (!track) return;
      const rect = track.getBoundingClientRect();
      if (!(rect.width > 0)) return;
      const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      const v = Math.max(0, Math.min(5, Math.round(pct * 5)));
      lastDragValueRef.current = v;
      setDragState(prev => ({ ...prev, extraClearTime: v }));
      return;
    }
    const v = calculateValue(e.clientX, activeDrag);
    if (v >= 0) {
      lastDragValueRef.current = v;         // V442.60 L4
      setDragState(prev => ({ ...prev, [activeDrag]: v }));
    }
  }, [activeDrag, calculateValue]);

  const handleMouseUp = useCallback((e: MouseEvent) => {
    if (!activeDrag) return;
    // V443.48: Extra Clear Time Slider — eigener Commit-Pfad
    if (activeDrag === 'extraClearTime') {
      const track = trackRefs.current['extraClearTime'];
      activeDragRef.current = null;
      lastDragValueRef.current = null;
      setActiveDrag(null);
      if (!track) return;
      const rect = track.getBoundingClientRect();
      if (!(rect.width > 0)) return;
      const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
      const v = Math.max(0, Math.min(5, Math.round(pct * 5)));
      setDragState(prev => ({ ...prev, extraClearTime: v }));
      trigger('C2VM.TLE', 'tle.setExtraClearTimeTicks', v);
      return;
    }
    const cfg = SLIDERS.find(s => s.key === activeDrag);
    const v = calculateValue(e.clientX, activeDrag);
    activeDragRef.current = null;            // V442.60 L4
    lastDragValueRef.current = null;         // V442.60 L4
    setActiveDrag(null);
    if (v < 0 || !cfg) return;
    setDragState(prev => ({ ...prev, [activeDrag]: v }));
    // EIN Trigger on-release — ApplyAndSave laeuft backend-seitig (sicher, nicht im Drag-Pfad)
    trigger('C2VM.TLE', cfg.triggerName, v);
  }, [activeDrag, calculateValue]);

  useEffect(() => {
    if (activeDrag) {
      document.body.addEventListener('mousemove', handleMouseMove);
      document.body.addEventListener('mouseup', handleMouseUp);
      return () => {
        document.body.removeEventListener('mousemove', handleMouseMove);
        document.body.removeEventListener('mouseup', handleMouseUp);
      };
    }
  }, [activeDrag, handleMouseMove, handleMouseUp]);

  // Backend-Sync: wenn nicht gerade gedraggt, lokalen State nachziehen
  useEffect(() => {
    if (!activeDrag) {
      setDragState({});
    }
  }, [rawState, activeDrag]);

  const handleReset = useCallback(() => {
    if (state.isDefault || isDisabled) return; // V442.61: bei Fremd-Mod kein Reset
    trigger('C2VM.TLE', 'tle.resetSimSettings');
  }, [state.isDefault, isDisabled]);

  // --- RENDER ---

  return (
    <PanelContainer>
      {/* HEADER */}
      <Header>
        <HeaderLeft>
          <HeaderIconBox>
            <SimSettingsHeaderIcon />
          </HeaderIconBox>
          <HeaderTitle>{t('SIM_Title', 'Simulation')}</HeaderTitle>
        </HeaderLeft>
        <CloseButton onClick={onClose}>
          <CloseIcon />
        </CloseButton>
      </Header>

      {/* INFO-BANNER — Warnhinweis */}
      {(() => {
        // V442.55 Dynamische Font-Size (TTE-Muster traffic-panel:2439):
        // Bei langen Uebersetzungen Schrift stufenweise verkleinern, damit der
        // Text in die feste 52rem-Hoehe passt. 3 Stufen fuer internationale Locales.
        const bannerText = t('SIM_InfoBanner', 'Scales pathfinding costs. 100% = vanilla. Changes affect new routes; existing vehicles keep their path.');
        const bannerFontSize = bannerText.length > 120 ? '10rem' : bannerText.length > 80 ? '11rem' : '12rem';
        return (
          <InfoBanner>
            <Info style={InfoBannerIcon} />
            <InfoBannerText style={{ fontSize: bannerFontSize }}>
              {bannerText}
            </InfoBannerText>
          </InfoBanner>
        );
      })()}

      {/* V442.56/61: Mod-Konflikt-Warnung — nur sichtbar wenn Backend einen Konflikt meldet.
          V442.61: TTE komplett deaktiviert bei Fremd-Mod → Text angepasst. */}
      {state.conflictMods && (
        <ConflictBanner>
          <ConflictIcon />
          <InfoBannerText style={{ fontSize: '11rem', color: 'rgba(245, 158, 11, 0.9)' }}>
            {`${t('SIM_ConflictWarning', 'Another pathfinding mod detected')}: ${state.conflictMods}. ${t('SIM_ConflictDisabled', 'TTE pathfinding costs are fully disabled. Uninstall the conflicting mod to use these settings.')}`}
          </InfoBannerText>
        </ConflictBanner>
      )}

      {/* CONTENT */}
      <Content>
        {SLIDERS.map((cfg) => {
          const backendValue = state[cfg.key] ?? 100;
          // V443.43 (M-6): dragState bleibt als Pending-Wert stehen bis der Backend-Push den
          // neuen Wert liefert — verhindert visuelles Zurueckspringen nach mouseUp. Sobald der
          // Backend-Wert den Drag-Wert erreicht, wird der Pending-Wert irrelevant (gleicher Wert).
          const displayValue = dragState[cfg.key] != null
            ? dragState[cfg.key]!
            : backendValue;
          const percent = ((displayValue - SLIDER_MIN) / (SLIDER_MAX - SLIDER_MIN)) * 100;
          const isDefault = displayValue === 100;
          const IconComponent = cfg.icon;

          return (
            <SliderCard key={cfg.key} style={isDisabled ? { opacity: 0.4 } : undefined}>
              <CardHeader>
                <CardIconBox>
                  <IconComponent />
                </CardIconBox>
                <CardLabel>{t(cfg.labelKey, cfg.labelFallback)}</CardLabel>
                <ValueBadge $isDefault={isDefault}>{`${displayValue}%`}</ValueBadge>
              </CardHeader>
              <CardDesc>{t(cfg.descKey, cfg.descFallback)}</CardDesc>
              <SliderRow>
                <SliderTrack
                  ref={(el) => { trackRefs.current[cfg.key] = el; }}
                  onMouseDown={(e) => handleMouseDown(e, cfg)}
                  style={isDisabled ? { cursor: 'not-allowed' } : undefined}
                >
                  <SliderFill style={{ width: `${percent}%` }} />
                  <SliderThumb style={{ left: `${percent}%` }} />
                </SliderTrack>
              </SliderRow>
            </SliderCard>
          );
        })}

        {/* V443.48: EXTRA CLEAR TIME — Trenner + Checkbox + Slider */}
        {/* Kategorischer Trenner (analog zu GW-Dashboard Legende unter Buttons) */}
        <div style={{ display: 'flex', flexDirection: 'row', alignItems: 'center', margin: '10rem 0 8rem 0' }}>
          <div style={{ flex: '1 1 0%', height: '1rem', background: BORDER }} />
          <div style={{ padding: '0 10rem', fontSize: '10rem', fontWeight: 700, color: TEXT_DIM, textTransform: 'uppercase', letterSpacing: '0.5rem', whiteSpace: 'nowrap' }}>
            {t('SIM_ExtraClearSeparator', 'Intersection clear time')}
          </div>
          <div style={{ flex: '1 1 0%', height: '1rem', background: BORDER }} />
        </div>

        {/* V443.49: Extra Clear Time Tile — GLEICHE Hoehe wie Pathfinding-Tiles.
            Layout: Header (Icon + Label + ValueBadge + Checkbox) → Desc → Slider.
            Slider IMMER sichtbar, bei deaktivierter Checkbox ausgegraut (opacity). */}
        {(() => {
          const ectEnabled = !!state.extraClearTimeEnabled;
          const ectBackend = state.extraClearTimeTicks ?? 1;
          const ectDisplay = dragState['extraClearTime'] != null ? dragState['extraClearTime']! : ectBackend;
          const ectPercent = (ectDisplay / 5) * 100;
          return (
            <SliderCard style={!ectEnabled ? { opacity: 0.5 } : undefined}>
              <CardHeader style={{ cursor: 'pointer', background: 'transparent', transition: 'background 0.15s' }}
                onMouseEnter={(e) => { (e.currentTarget as HTMLElement).style.background = 'rgba(255,255,255,0.04)'; }}
                onMouseLeave={(e) => { (e.currentTarget as HTMLElement).style.background = 'transparent'; }}
                onClick={() => trigger('C2VM.TLE', 'tle.setExtraClearTimeEnabled', !ectEnabled)}
              >
                <CardIconBox>
                  <ExtraClearTimeIcon />
                </CardIconBox>
                <CardLabel>{t('SIM_ExtraClearEnabledLabel', 'Intersection clear time')}</CardLabel>
                <ValueBadge $isDefault={!ectEnabled}>{ectEnabled ? `+${ectDisplay}` : t('SIM_Off', 'off')}</ValueBadge>
                {/* Checkbox (TTE-Muster: eckig, keine nativen Inputs) */}
                <div style={{
                  width: '18rem', height: '18rem', flexShrink: 0, marginLeft: '6rem',
                  border: `2rem solid ${ectEnabled ? WERDER_GREEN_LIGHT : 'rgba(255,255,255,0.3)'}`,
                  background: ectEnabled ? 'rgba(30, 144, 83, 0.3)' : 'transparent',
                  display: 'flex', alignItems: 'center', justifyContent: 'center',
                }}>
                  {ectEnabled && (
                    <svg width="12" height="12" viewBox="0 0 12 12" fill="none">
                      <path d="M2 6l3 3 5-6" stroke="rgba(50,180,110,1)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"/>
                    </svg>
                  )}
                </div>
              </CardHeader>
              <CardDesc>{t('SIM_ExtraClearTicksDesc', 'Each point adds approx. 1 second of yellow per signal change.')}</CardDesc>
              <SliderRow>
                <SliderTrack
                  ref={(el) => { trackRefs.current['extraClearTime'] = el; }}
                  onMouseDown={(e) => {
                    if (!ectEnabled) return;
                    e.preventDefault();
                    e.stopPropagation();
                    const track = trackRefs.current['extraClearTime'];
                    if (!track) return;
                    const rect = track.getBoundingClientRect();
                    if (!(rect.width > 0)) return;
                    const pct = Math.max(0, Math.min(1, (e.clientX - rect.left) / rect.width));
                    const v = Math.max(0, Math.min(5, Math.round(pct * 5)));
                    activeDragRef.current = 'extraClearTime';
                    lastDragValueRef.current = v;
                    setActiveDrag('extraClearTime');
                    setDragState(prev => ({ ...prev, extraClearTime: v }));
                  }}
                  style={!ectEnabled ? { cursor: 'not-allowed' } : undefined}
                >
                  <SliderFill style={{ width: `${ectPercent}%` }} />
                  <SliderThumb style={{ left: `${ectPercent}%` }} />
                </SliderTrack>
              </SliderRow>
            </SliderCard>
          );
        })()}

        {/* RESET BUTTON */}
        <ResetButton $disabled={!!state.isDefault || isDisabled} onClick={handleReset}>
          <ResetIcon />
          <span style={{ marginLeft: '8rem' }}>
            {t('SIM_Reset', 'Reset to defaults')}
          </span>
        </ResetButton>
      </Content>
    </PanelContainer>
  );
}

// V442.55 Polish: SimSettingsIcon-Export ENTFERNT (toter Code — function-selection
// definiert ein eigenes lokales Equalizer-Icon, importiert nicht von hier).
