import { useContext, useCallback, useEffect, useMemo, useRef, useState, CSSProperties } from "react";
import styled from "styled-components";
import { bindValue, call, trigger, useValue } from "cs2/api";
import { LocaleContext } from "@/context";
import { getString } from "@/localisations";

// V421.00: CSS Keyframes for waiting pulse animation
const waitingPulseKeyframes = `
  @keyframes waitingPulse {
    0%, 100% { opacity: 0.4; }
    50% { opacity: 0.8; }
  }
`;
// Inject keyframes into document (only once)
if (typeof document !== 'undefined') {
  const styleId = 'tte-gw-pulse-keyframes';
  if (!document.getElementById(styleId)) {
    const style = document.createElement('style');
    style.id = styleId;
    style.textContent = waitingPulseKeyframes;
    document.head.appendChild(style);
  }
}
// V420.76: Common Checkbox entfernt — eigene SyncCheckbox (Cohtml-kompatibel, kein border-radius)
// V420.76: Icons für Sync Info Kacheln (wie StatBox in TrafficPanel)
import Clock from "@/components/common/icons/clock";
import SignIntersection from "@/components/common/icons/sign-intersection";
import Layers from "@/components/common/icons/layers";
// V420.75: Scrollable entfernt — nativer Scroll via overflowY: 'auto'
import ChevronDown from "@/components/common/icons/chevron-down";
import ChevronUp from "@/components/common/icons/chevron-up";
import Info from "@/components/common/icons/info";
import Edit from "@/components/common/icons/edit";
import Delete from "@/components/common/icons/delete";
import Magnify from "@/components/common/icons/magnify";

// Style-Merge Helper (wie in TrafficPanel)
const m = (...styles: (CSSProperties | undefined | false)[]): CSSProperties =>
  Object.assign({}, ...styles.filter(Boolean));

// =============================================================================
// FARB-KONSTANTEN
// =============================================================================

const WERDER_GREEN = 'rgba(30, 144, 83, 1)';
const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
// WERDER_GREEN_DARK für Tab 2 vorbereitet: 'rgba(20, 120, 70, 1)'

const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.7)';
const TEXT_DIM = 'rgba(255, 255, 255, 0.5)';

const BG_DARK = 'rgba(0, 0, 0, 0.2)';
const BORDER = 'rgba(255, 255, 255, 0.08)';

// V420.74: Custom OffsetSlider (eckig wie PhaseSlider im TrafficPanel)
const OffsetSliderTrack = styled.div`
  height: 6rem;
  background: rgba(255, 255, 255, 0.15);
  position: relative;
  cursor: pointer;
`;

// V443.34 (M2): $percent aus styled-props entfernt (CSS-Leak-Bugklasse V443.19 P1/P2).
const OffsetSliderFill = styled.div`
  position: absolute;
  top: 0;
  left: 0;
  height: 100%;
  background: ${WERDER_GREEN};
`;

const OffsetSliderThumb = styled.div`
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

// =============================================================================
// TYPES (1:1 beibehalten)
// =============================================================================

interface SyncSettings {
  syncGroupId: number;
  useSyncedCycle: boolean;
  cycleOffsetSeconds: number;
  syncPhaseIndex: number;
  totalCycleDuration: number;
  phaseCount: number;
  selectedEntityIndex?: number;
  dynamicPhaseMode?: number; // V442.96: harte Exklusivitaet — Zuweisung sperren bei aktiver Selbstjustierung
}

interface IntersectionInfo {
  index: number;
  entity: number;
  offset: number;
  syncPhase: number;
  isSynced: boolean;
  cycleDuration: number;
  phaseCount: number;
  progress: number;
  currentPhase: number;
  isSyncPhaseActive: boolean;
  isWaiting?: boolean;  // V421.00: Phase minimum reached, waiting for switch
  isReference?: boolean;
  position?: number;
  // V443.40 (N-5): pos (V443.38 entfernt), edgeCount, totalLanes, leftLanes, straightLanes,
  // rightLanes, pedestrianLanes (V443.39 entfernt) — alle aus dem Interface entfernt.
  // pos: Overlay-Ringe laufen ueber GwDashboardBindings.DrawGroupPhaseOverlay, nicht ueber Screen-Badges.
  // Lane-Stats: V15-Vorsatz, Backend befuellte sie nie (IntersectionInfo-Felder nie zugewiesen).
}

interface SyncGroup {
  groupId: number;
  groupName: string;
  baseCycleDuration: number;
  intersectionCount: number;
  groupTimer?: number;
  intersections?: IntersectionInfo[];
  alwaysActive?: boolean;
  timeWindow1Start?: number;
  timeWindow1End?: number;
  timeWindow2Start?: number;
  timeWindow2End?: number;
  timeWindow3Start?: number;
  timeWindow3End?: number;
  hasWarning?: boolean;  // V426.91 (C-9): >10% Zyklus-Mismatch in dieser Gruppe (Backend HasCycleWarnings)
}

interface MainPanelData {
  syncSettings: SyncSettings | null;
  syncGroups: SyncGroup[];
}

// V443.38: Karten-Zustand des Dashboards (Backend UISystem.GwDashboardBindings.cs, event-getrieben gepusht).
// waveState = FlowRiversSystem.GreenWaveState: 0 aus, 1 rechnet, 2 Korridore im Ausschnitt, 3 keine.
interface GwDashboardState {
  dashboardActive: boolean;
  phaseOverlay: boolean;
  waveStandalone: boolean;
  waveState: number;
  flowRiversOn: boolean;
}

const defaultGwDashboardState: GwDashboardState = {
  dashboardActive: false,
  phaseOverlay: true,
  waveStandalone: false,
  waveState: 0,
  flowRiversOn: false,
};

interface GreenWavePanelProps {
  onClose: () => void;
}

// =============================================================================
// STYLED COMPONENTS (nur für :hover / dynamische Props)
// =============================================================================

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
  margin-left: 12rem;
  flex-shrink: 0;
  &:hover {
    color: white;
    background: rgba(239, 68, 68, 0.25);
    border-color: rgba(239, 68, 68, 0.4);
  }
`;

const TabButton = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  padding: 10rem 8rem;
  text-align: center;
  font-size: 10rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  cursor: pointer;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
  color: ${p => p.$active ? WERDER_GREEN_LIGHT : TEXT_SECONDARY};
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.1)' : 'transparent'};
  border-bottom: 2rem solid ${p => p.$active ? WERDER_GREEN_LIGHT : 'transparent'};
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.15)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const DropdownItem = styled.div<{ $selected?: boolean; $isNoGroup?: boolean }>`
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 8rem 12rem;
  cursor: pointer;
  background: ${p => p.$selected ? 'rgba(50, 180, 110, 0.15)' : 'transparent'};
  color: ${p => p.$isNoGroup ? TEXT_DIM : TEXT_PRIMARY};
  &:hover {
    background: ${p => p.$selected ? 'rgba(50, 180, 110, 0.2)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const ActionButton = styled.div<{ $variant?: 'primary' | 'secondary' | 'danger' }>`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 8rem 16rem;
  font-size: 11rem;
  font-weight: 600;
  cursor: pointer;
  flex-shrink: 0;
  background: ${p => p.$variant === 'danger' ? 'rgba(239, 68, 68, 0.2)' : p.$variant === 'secondary' ? 'rgba(255, 255, 255, 0.1)' : 'rgba(50, 180, 110, 0.2)'};
  color: ${p => p.$variant === 'danger' ? 'rgba(252, 165, 165, 1)' : p.$variant === 'secondary' ? TEXT_SECONDARY : WERDER_GREEN_LIGHT};
  border: 1rem solid ${p => p.$variant === 'danger' ? 'rgba(239, 68, 68, 0.3)' : p.$variant === 'secondary' ? BORDER : 'rgba(50, 180, 110, 0.3)'};
  &:hover {
    background: ${p => p.$variant === 'danger' ? 'rgba(239, 68, 68, 0.3)' : p.$variant === 'secondary' ? 'rgba(255, 255, 255, 0.15)' : 'rgba(50, 180, 110, 0.3)'};
  }
`;

const SettingRow = styled.div`
  display: flex;
  align-items: center;
  padding: 10rem 12rem;
  background: rgba(0, 0, 0, 0.15);
  cursor: pointer;
  &:hover {
    background: rgba(0, 0, 0, 0.2);
  }
`;

// V420.76: Eigene Checkbox wie PhaseCheckbox in TrafficPanel (kein border-radius für Cohtml)
const SyncCheckbox = styled.div<{ $checked: boolean }>`
  width: 18rem;
  height: 18rem;
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: center;
  flex-shrink: 0;
  background: ${p => p.$checked ? 'rgba(50, 180, 110, 0.4)' : 'transparent'};
  border: 2rem solid ${p => p.$checked ? 'rgba(50, 200, 120, 0.8)' : 'rgba(255, 255, 255, 0.4)'};
`;

const SyncCheckmark = () => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill={WERDER_GREEN_LIGHT}>
    <path d="M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41L9 16.17z"/>
  </svg>
);

// V420.76: Numeric/Hash Icon für Sync-Phase Kachel
const NumericIcon = () => (
  <svg width="100%" height="100%" viewBox="0 0 24 24" fill="rgba(255, 255, 255, 0.9)">
    <path d="M5.41,21L6.12,17H2.12L2.47,15H6.47L7.53,9H3.53L3.88,7H7.88L8.59,3H10.59L9.88,7H15.88L16.59,3H18.59L17.88,7H21.88L21.53,9H17.53L16.47,15H20.47L20.12,17H16.12L15.41,21H13.41L14.12,17H8.12L7.41,21H5.41M9.47,9L8.47,15H14.47L15.47,9H9.47Z"/>
  </svg>
);

// V420.77: Dynamische Schriftgröße für Gruppennamen (längere Namen → kleiner)
const getGroupFontSize = (name: string): string => {
  if (!name) return '14rem';
  if (name.length <= 6) return '14rem';
  if (name.length <= 10) return '11rem';
  return '9rem';
};

// V420.87: Dynamische Schriftgröße für Info-Tile Werte
const getValueFontSize = (value: string | number): string => {
  const len = String(value).length;
  if (len <= 3) return '12rem';
  if (len <= 5) return '10rem';
  return '9rem';
};

// V420.82: Styled Component für Action Buttons (Cohtml braucht :hover in styled-components)
const GroupActionButton = styled.div<{ $danger?: boolean; $disabled?: boolean }>`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 28rem;
  height: 28rem;
  margin-left: 4rem;
  background: rgba(255, 255, 255, 0.05);
  border: 1rem solid ${p => p.$disabled ? 'rgba(100, 100, 100, 0.3)' : p.$danger ? 'rgba(239, 68, 68, 0.3)' : BORDER};
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  color: ${p => p.$disabled ? 'rgba(150, 150, 150, 0.5)' : p.$danger ? 'rgba(252, 165, 165, 1)' : TEXT_SECONDARY};
  opacity: ${p => p.$disabled ? 0.5 : 1};
  &:hover {
    background: ${p => p.$disabled ? 'rgba(255, 255, 255, 0.05)' : p.$danger ? 'rgba(239, 68, 68, 0.2)' : 'rgba(255, 255, 255, 0.1)'};
    color: ${p => p.$disabled ? 'rgba(150, 150, 150, 0.5)' : p.$danger ? 'rgba(252, 165, 165, 1)' : 'white'};
  }
`;

// V420.84: Plus-Icon für Add Button
const PlusIcon = () => (
  <svg width="12" height="12" viewBox="0 0 12 12" fill="none" stroke="white" strokeWidth="2" strokeLinecap="square">
    <path d="M6 1v10M1 6h10" />
  </svg>
);

// V420.84: Add Group Button (wie AddZoneButton aus Depot Zones, aber WERDER_GREEN)
const AddGroupButton = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 10rem 16rem;
  background: ${WERDER_GREEN};
  font-size: 11rem;
  font-weight: 700;
  color: white;
  cursor: pointer;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  &:hover {
    background: rgba(50, 200, 120, 1);
  }
`;

// V442.65: Mini-Icons fuer InfoTiles — schlank, TTE-Designsprache (keine schweren Linien)
const PhasesIcon = ({ size = 8 }: { size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 10 10" fill="none" xmlns="http://www.w3.org/2000/svg" style={{ marginRight: '3rem', flexShrink: 0 }}>
    <rect x="1" y="1" width="8" height="2" rx="0.5" fill={TEXT_DIM} />
    <rect x="1" y="4" width="8" height="2" rx="0.5" fill={TEXT_DIM} />
    <rect x="1" y="7" width="8" height="2" rx="0.5" fill={TEXT_DIM} />
  </svg>
);

const CycleIcon = ({ size = 8 }: { size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 10 10" fill="none" xmlns="http://www.w3.org/2000/svg" style={{ marginRight: '3rem', flexShrink: 0 }}>
    <path d="M5 1.5A3.5 3.5 0 118.5 5" stroke={TEXT_DIM} strokeWidth="1.2" fill="none" />
    <path d="M8.5 3L8.5 5.2L6.5 5" stroke={TEXT_DIM} strokeWidth="1" fill="none" strokeLinejoin="round" />
  </svg>
);

// V420.87: Info-Tile als Styled Component (für :last-child ohne Margin)
// V442.73: $isRef Prop entfernt (war seit V442.65 tot — REF-Kachel entfernt, kein Nutzer mehr)
const InfoTile = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  flex: 1 1 0%;
  min-width: 0;
  height: 28rem;
  padding: 0 8rem;
  margin-right: 6rem;
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid ${BORDER};
  &:last-child {
    margin-right: 0;
  }
`;

// =============================================================================
// V443.38: KARTEN-SEKTION im Dashboard — Toggle-Kacheln nach Flow-Rivers-Konvention
// (flow-rivers/index.tsx ToggleTile/TileIconBox/TileLabel/TileBadge/TileHint: Icon-Box
// links, Label flex, Checkmark rechts als zweites Aktiv-Signal). Inline hier gebaut, KEIN
// Import aus dem Flow-Rivers-Panel (Panels halten ihre Styled Components je Datei).
// =============================================================================

const MapTile = styled.div<{ $active: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 7rem 10rem;
  margin-bottom: 6rem;
  cursor: pointer;
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.16)' : 'rgba(0, 0, 0, 0.15)'};
  border: 1rem solid ${p => p.$active ? 'rgba(50, 180, 110, 0.45)' : BORDER};
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.22)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const MapTileIconBox = styled.div`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(0, 0, 0, 0.25);
  margin-right: 10rem;
  flex-shrink: 0;
`;

const MapTileLabel = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  font-size: 12rem;
  font-weight: 500;
  line-height: 1.2;
  color: ${p => p.$active ? 'rgba(220, 255, 235, 0.95)' : TEXT_PRIMARY};
`;

// Zustands-Badge (Flow-Rivers TileBadge-Toene): warm = rechnet, live = im Bild, none = Hinweis/grau
const MapTileBadge = styled.div<{ $tone: 'warm' | 'live' | 'none' }>`
  font-size: 9rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.4rem;
  padding: 3rem 7rem;
  margin-left: 8rem;
  margin-right: 6rem;
  flex-shrink: 0;
  white-space: nowrap;
  color: ${p => p.$tone === 'live' ? 'rgba(120, 230, 170, 1)' : p.$tone === 'warm' ? 'rgba(240, 190, 90, 1)' : TEXT_SECONDARY};
  background: ${p => p.$tone === 'live' ? 'rgba(50, 180, 110, 0.15)' : p.$tone === 'warm' ? 'rgba(240, 190, 90, 0.12)' : 'rgba(255, 255, 255, 0.06)'};
  border: 1rem solid ${p => p.$tone === 'live' ? 'rgba(50, 180, 110, 0.4)' : p.$tone === 'warm' ? 'rgba(240, 190, 90, 0.35)' : BORDER};
`;

const MapHint = styled.div`
  font-size: 10rem;
  line-height: 1.35;
  color: ${TEXT_SECONDARY};
  padding: 0 4rem;
  margin-top: 2rem;
  margin-bottom: 6rem;
`;

// Legende: EINE Zeile je Element (Container explizit ROW — Cohtml-Default ist column, V442.31-Lehre)
// V443.46: Legende poliert — dezenter Trenner zwischen Ring- und Lane-Zeile,
// leicht mehr Padding, feinere Typografie fuer bessere Lesbarkeit im Panel.
const MapLegendRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  padding: 3rem 0;
  &:first-child {
    padding-bottom: 4rem;
    border-bottom: 1rem solid rgba(255, 255, 255, 0.06);
    margin-bottom: 2rem;
  }
`;

const MapLegendItem = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  flex: 1 1 0%;
  min-width: 0;
  margin-right: 6rem;
  font-size: 9.5rem;
  color: ${TEXT_SECONDARY};
  white-space: nowrap;
  overflow: hidden;
  text-overflow: ellipsis;
`;

// Karten-Farben — Formel-Quelle mit dem Backend-Overlay (UISystem.GwDashboardBindings.cs GW_RING_*/GW_LANE_*)
// und den Index-Badges dieses Panels (dbCardIndex/-Ref/-Sync).
const MAP_RING_SELECTED = 'rgba(255, 255, 255, 0.95)';
const MAP_RING_REF = 'rgba(255, 180, 0, 0.95)';
const MAP_RING_SYNC = 'rgba(80, 160, 255, 0.95)';
const MAP_RING_MEMBER = WERDER_GREEN_LIGHT;
// V443.46: MAP_RING_BREAK entfernt — 1-Hop-Erkennung markierte Segment-Schnittstellen faelschlich.
// Bruchstellen-Indikator braucht einen vollen Chain-Walk (eigener Feature-Bau).
const MAP_LANE_GREEN = WERDER_GREEN_LIGHT;
// V443.46: Amber-Gold — Ampel-Metapher (Gruen=Sync, Gold=Andere). Distinct vom Unzugewiesen-Orange
// (gedimmt, 30% Opacity) durch hoehere Deckkraft und gelblicheren Ton.
const MAP_LANE_OTHER = 'rgba(225, 186, 51, 0.95)';

// Ring-Swatch (Kontur) fuer Kreuzungs-Marker, Balken-Swatch fuer Lane-Farben
const MapRingSwatch = ({ c }: { c: string }) => (
  <svg width="12" height="12" viewBox="0 0 12 12" fill="none" style={{ marginRight: '5rem', flexShrink: 0 }}>
    <circle cx="6" cy="6" r="4.2" stroke={c} strokeWidth="2" />
  </svg>
);

const MapLaneSwatch = ({ c }: { c: string }) => (
  <svg width="12" height="12" viewBox="0 0 12 12" fill="none" style={{ marginRight: '5rem', flexShrink: 0 }}>
    <rect x="1" y="4.5" width="10" height="3" fill={c} />
  </svg>
);

// Kachel-Icons (18er-Familie, schlanke Strokes — TTE-Designsprache)
const IconPhasesMap = ({ c }: { c: string }) => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M12 3v7M12 14v7M3 12h7M14 12h7" stroke={c} strokeWidth="2" strokeLinecap="round" />
    <circle cx="12" cy="12" r="2.2" stroke={c} strokeWidth="1.8" />
    <circle cx="5" cy="5" r="1.5" fill={c} />
    <circle cx="19" cy="19" r="1.5" fill={c} />
  </svg>
);

const IconWaveMap = ({ c }: { c: string }) => (
  <svg width="18" height="18" viewBox="0 0 24 24" fill="none">
    <path d="M2 12 C 5 6, 8 6, 11 12 S 17 18, 22 12" stroke={c} strokeWidth="2" strokeLinecap="round" />
    <circle cx="2.8" cy="12" r="1.8" fill={c} />
    <circle cx="11.5" cy="12" r="1.8" fill={c} />
    <circle cx="21" cy="12" r="1.8" fill={c} />
  </svg>
);

const MAP_ICON_DIM = 'rgba(255, 255, 255, 0.55)';

// =============================================================================
// STYLE-OBJEKT (Cohtml-konform)
// =============================================================================

const S: Record<string, CSSProperties> = {
  // --- PANEL ---
  // V442.49: position: relative damit Toast (position: absolute) innerhalb des Panels bleibt
  panel: {
    width: '420rem',
    maxHeight: '85vh',
    backgroundColor: 'var(--ttePanelBg)',
    backdropFilter: 'var(--ttePanelBlur)',
    // V442.65: Uniform border (TTE-Konvention, keine farbigen Seitenraender — V442.55-Lehre)
    border: `1rem solid ${BORDER}`,
    color: TEXT_PRIMARY,
    fontSize: '12rem',
    display: 'flex',
    flexDirection: 'column',
    position: 'relative',
  },

  // --- HEADER ---
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '12rem 16rem',
    borderBottom: `1rem solid ${BORDER}`,
    background: BG_DARK,
    flexShrink: 0,
  },
  headerLeft: {
    display: 'flex',
    alignItems: 'center',
    flex: '1 1 0%',
    minWidth: 0,
  },
  headerIcon: {
    // V442.49: 36rem/12rem = TTE-Haupt-Panel-Konvention (Flow Rivers HeaderIconBox)
    width: '36rem',
    height: '36rem',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    background: 'rgba(0, 0, 0, 0.25)',
    marginRight: '12rem',
    flexShrink: 0,
  },
  headerTitle: {
    fontSize: '13rem',
    fontWeight: 700,
    color: WERDER_GREEN_LIGHT,
    letterSpacing: '0.5rem',
    textTransform: 'uppercase',
  },

  // --- TAB BAR ---
  tabBar: {
    display: 'flex',
    borderBottom: `1rem solid ${BORDER}`,
    background: 'rgba(0, 0, 0, 0.1)',
    flexShrink: 0,
  },

  // --- INFO BANNER ---
  infoBanner: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    padding: '8rem 12rem',
    height: '52rem',
    background: 'rgba(50, 180, 110, 0.08)',
    borderBottom: `1rem solid rgba(50, 180, 110, 0.2)`,
    flexShrink: 0,
  },
  infoBannerIcon: {
    width: '20rem',
    height: '20rem',
    marginRight: '10rem',
    opacity: 0.7,
    flexShrink: 0,
  },
  infoBannerText: {
    fontSize: '12rem',
    lineHeight: 1.3,
    color: 'rgba(255, 255, 255, 0.85)',
    flex: '1 1 0%',
    minWidth: 0,
  },

  // --- WARNING BANNER (V426.91 C-9: Cycle-Diff) — Stil identisch zum Kreuzungsmenü-Banner ---
  warningBanner: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    padding: '8rem 12rem',
    background: 'rgba(220, 160, 60, 0.1)',
    borderBottom: '1rem solid rgba(220, 160, 60, 0.3)',
    flexShrink: 0,
  },
  warningBannerIcon: {
    width: '20rem',
    height: '20rem',
    marginRight: '10rem',
    opacity: 0.7,
    flexShrink: 0,
  },
  warningBannerText: {
    fontSize: '12rem',
    lineHeight: 1.3,
    color: 'rgba(220, 160, 60, 0.9)',
    flex: '1 1 0%',
    minWidth: 0,
  },

  // --- CONTENT (V420.75: Nativer Scroll) ---
  // V442.55: minHeight:0 — CSS-Flexbox: Flex-Items haben default min-height:auto,
  // was sie daran hindert kleiner als ihr Content zu werden. Ohne 0 scrollt
  // der Container bei vielen Dashboard-Cards nicht vollständig (Cohtml-Scroll-Bug).
  content: {
    padding: '16rem',
    paddingBottom: 0,  // V442.55: via Scroll-Spacer am Content-Ende (Cohtml ignoriert padding-bottom im overflow:auto)
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    minHeight: 0,
    overflowY: 'auto',
  },

  // --- SECTIONS ---
  section: {
    marginBottom: '16rem',
  },
  sectionTitle: {
    fontSize: '10rem',
    fontWeight: 600,
    color: WERDER_GREEN_LIGHT,
    textTransform: 'uppercase',
    letterSpacing: '0.6rem',
    marginBottom: '8rem',
  },
  sectionDivider: {
    height: '1rem',
    background: BORDER,
    marginBottom: '16rem',
  },

  // --- SYNC STATUS BOX ---
  syncStatusBox: {
    position: 'relative',
    padding: '12rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
    borderTop: `3rem solid ${WERDER_GREEN}`,
    marginBottom: '16rem',
  },
  // V420.77: Node ID Badge — absolute top-right im syncStatusBox
  // V442.65: whiteSpace nowrap verhindert Zeilenumbruch bei langen Entity-IDs
  nodeIdBadge: {
    position: 'absolute',
    top: '6rem',
    right: '8rem',
    fontSize: '9rem',
    color: TEXT_DIM,
    opacity: 0.7,
    whiteSpace: 'nowrap',
  },
  syncStatusHeader: {
    display: 'flex',
    alignItems: 'center',
    marginBottom: '8rem',
  },
  syncStatusDot: {
    width: '8rem',
    height: '8rem',
    background: TEXT_DIM,
    marginRight: '8rem',
    flexShrink: 0,
  },
  syncStatusText: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_SECONDARY,
  },
  syncInfoGrid: {
    display: 'flex',
    flexDirection: 'row',
  },
  syncInfoItem: {
    flex: '1 1 0%',
    minWidth: 0,
    height: '64rem',
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '8rem 6rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
    borderTop: `3rem solid ${BORDER}`,
    marginRight: '6rem',
  },
  // V420.77: Disabled state für Hero Cards wenn nicht synchronisiert
  syncInfoItemDisabled: {
    opacity: 0.4,
  },
  syncInfoIcon: {
    width: '14rem',
    height: '14rem',
    marginBottom: '3rem',
    opacity: 0.7,
  },
  syncInfoItemAccent1: {
    borderTopColor: WERDER_GREEN,
  },
  syncInfoItemAccent2: {
    borderTopColor: 'rgba(100, 180, 255, 0.8)',
  },
  syncInfoItemAccent3: {
    borderTopColor: 'rgba(180, 130, 255, 0.8)',
  },
  syncInfoLabel: {
    fontSize: '8rem',
    color: TEXT_SECONDARY,
    textTransform: 'uppercase',
    letterSpacing: '0.3rem',
    textAlign: 'center',
  },
  syncInfoValue: {
    fontSize: '14rem',
    fontWeight: 700,
    color: TEXT_PRIMARY,
    whiteSpace: 'nowrap',
    textAlign: 'center',
    minWidth: '32rem',
  },

  // --- NODE ID BOX ---
  nodeIdBox: {
    display: 'flex',
    justifyContent: 'center',
    marginBottom: '12rem',
  },
  nodeIdCard: {
    padding: '8rem 16rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
    textAlign: 'center',
  },
  nodeIdLabel: {
    fontSize: '9rem',
    color: TEXT_DIM,
    textTransform: 'uppercase',
    marginBottom: '4rem',
  },
  nodeIdValue: {
    fontSize: '16rem',
    fontWeight: 700,
    color: TEXT_PRIMARY,
  },

  // --- DROPDOWN ---
  dropdownContainer: {
    position: 'relative',
    marginBottom: '12rem',
  },
  dropdownTrigger: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '10rem 12rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
    cursor: 'pointer',
  },
  dropdownTriggerOpen: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '10rem 12rem',
    background: 'rgba(0, 0, 0, 0.3)',
    border: `1rem solid rgba(50, 180, 110, 0.4)`,
    cursor: 'pointer',
  },
  dropdownTriggerText: {
    fontSize: '12rem',
    color: TEXT_SECONDARY,
  },
  dropdownTriggerTextSelected: {
    fontSize: '12rem',
    color: TEXT_PRIMARY,
    fontWeight: 600,
  },
  dropdownArrow: {
    display: 'flex',
    alignItems: 'center',
    color: TEXT_DIM,
    marginLeft: '8rem',
    flexShrink: 0,
  },
  // V422.09: Flow-Layout statt Absolute — Cohtml clippt absolute Elemente bei Parent overflow
  dropdownContent: {
    background: 'rgba(30, 30, 35, 0.98)',
    border: `1rem solid ${BORDER}`,
    borderTop: 'none',
    maxHeight: '200rem',
    overflowY: 'auto',
  },
  // V422.09: Overlay entfernt — position: fixed funktioniert nicht in Cohtml
  // Dropdown schließt via Trigger-Click, Escape, oder Item-Auswahl
  dropdownOverlay: {},
  dropdownSearch: {
    width: '100%',
    padding: '8rem 12rem',
    background: 'rgba(0, 0, 0, 0.3)',
    border: 'none',
    borderBottom: `1rem solid ${BORDER}`,
    color: TEXT_PRIMARY,
    fontSize: '11rem',
    outline: 'none',
  },
  dropdownBadge: {
    fontSize: '10rem',
    padding: '2rem 6rem',
    background: 'rgba(255, 255, 255, 0.1)',
    color: TEXT_DIM,
    marginRight: '8rem',
  },

  // --- BUTTON ROW ---
  buttonRow: {
    display: 'flex',
    flexDirection: 'row',
  },
  buttonRowItem: {
    flex: '1 1 0%',
    marginRight: '8rem',
  },
  buttonRowItemLast: {
    flex: '0 0 auto',
    marginRight: 0,
  },

  // --- RENAME INPUT ---
  renameContainer: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    marginTop: '10rem',
  },
  renameInput: {
    flex: '1 1 0%',
    padding: '8rem 12rem',
    background: 'rgba(0, 0, 0, 0.3)',
    border: `1rem solid ${BORDER}`,
    color: TEXT_PRIMARY,
    fontSize: '12rem',
    marginRight: '8rem',
    outline: 'none',
  },

  // --- SETTING ROW ---
  settingLabel: {
    flex: '1 1 0%',
    fontSize: '12rem',
    color: TEXT_PRIMARY,
  },

  // --- SLIDER ---
  sliderContainer: {
    padding: '12rem',
    background: 'rgba(0, 0, 0, 0.15)',
    marginTop: '8rem',
  },
  sliderHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '8rem',
  },
  sliderLabel: {
    display: 'flex',
    alignItems: 'center',
    fontSize: '11rem',
    color: TEXT_SECONDARY,
  },
  sliderValue: {
    fontSize: '14rem',
    fontWeight: 700,
    color: WERDER_GREEN_LIGHT,
    minWidth: '48rem',
    textAlign: 'right',
    whiteSpace: 'nowrap',
  },

  // V420.78: Calculator, InfoCard, AutoSave Styles entfernt

  // --- SLIDER HINT ---
  sliderHint: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginTop: '8rem',
    padding: '6rem 10rem',
    background: 'rgba(0, 0, 0, 0.15)',
    fontSize: '10rem',
    color: TEXT_DIM,
  },
  sliderHintCycle: {
    color: TEXT_SECONDARY,
  },

  // V420.80: Tab 2 Gruppen-Styles
  groupList: {
    display: 'flex',
    flexDirection: 'column',
  },
  groupListItem: {
    display: 'flex',
    alignItems: 'center',
    padding: '12rem',
    marginBottom: '8rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
  },
  groupListItemActive: {
    background: 'rgba(50, 180, 110, 0.1)',
    borderColor: 'rgba(50, 180, 110, 0.3)',
  },
  groupListName: {
    flex: '1 1 0%',
    minWidth: 0,
    fontSize: '13rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
  },
  groupListBadges: {
    display: 'flex',
    alignItems: 'center',
    marginRight: '12rem',
    flexShrink: 0,
  },
  groupListBadge: {
    display: 'flex',
    alignItems: 'center',
    padding: '4rem 8rem',
    marginLeft: '6rem',
    background: 'rgba(0, 0, 0, 0.3)',
    border: `1rem solid ${BORDER}`,
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    whiteSpace: 'nowrap',
  },
  groupListBadgeIcon: {
    width: '12rem',
    height: '12rem',
    marginRight: '4rem',
    color: TEXT_DIM,
  },
  groupListActions: {
    display: 'flex',
    alignItems: 'center',
    flexShrink: 0,
  },
  // V420.82: groupListActionBtn + groupListActionBtnDanger → GroupActionButton styled component
  // emptyState, emptyStateIcon, emptyStateText bereits in --- EMPTY STATE --- definiert
  groupsHint: {
    display: 'flex',
    alignItems: 'flex-start',
    padding: '10rem 12rem',
    marginTop: '12rem',
    background: 'rgba(0, 0, 0, 0.15)',
    fontSize: '10rem',
    color: TEXT_DIM,
  },
  groupsHintIcon: {
    width: '14rem',
    height: '14rem',
    marginRight: '8rem',
    flexShrink: 0,
    color: TEXT_SECONDARY,
  },

  // V420.84: Gruppen-Tab Redesign
  groupsDivider: {
    height: '1rem',
    background: BORDER,
    marginTop: '12rem',
    marginBottom: '12rem',
  },
  groupsAddBtnIcon: {
    marginRight: '8rem',
    display: 'flex',
  },
  groupsSearchContainer: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    padding: '8rem 10rem',
    marginBottom: '8rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
  },
  groupsSearchIcon: {
    width: '16rem',
    height: '16rem',
    marginRight: '8rem',
    color: TEXT_DIM,
    flexShrink: 0,
  },
  groupsSearchInput: {
    flex: '1 1 0%',
    minWidth: 0,
    background: 'transparent',
    border: 'none',
    outline: 'none',
    fontSize: '11rem',
    color: TEXT_PRIMARY,
  },
  groupsListContainer: {
    display: 'flex',
    flexDirection: 'column',
    maxHeight: '280rem',
    overflowY: 'auto',
    background: 'rgba(0, 0, 0, 0.1)',
    border: `1rem solid ${BORDER}`,
    padding: '8rem',
  },

  // V420.81: Tab 3 Dashboard-Styles
  dbHeader: {
    display: 'flex',
    alignItems: 'center',
    padding: '12rem',
    marginBottom: '12rem',
    background: WERDER_GREEN,
  },
  // V442.50: LIVE-Badge (Punkt + Text)
  dbLiveBadge: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    padding: '2rem 8rem',
    marginRight: '10rem',
    background: 'rgba(255, 255, 255, 0.2)',
    fontSize: '9rem',
    fontWeight: 700,
    color: '#ffffff',
    letterSpacing: '0.5rem',
    flexShrink: 0,
  },
  dbLiveIndicator: {
    width: '7rem',
    height: '7rem',
    marginRight: '5rem',
    background: '#ffffff',
    boxShadow: '0 0 6rem rgba(255, 255, 255, 0.9)',
    flexShrink: 0,
  },
  dbGroupName: {
    flex: '1 1 0%',
    minWidth: 0,
    fontSize: '14rem',
    fontWeight: 700,
    color: '#ffffff',
  },
  dbHeaderBadges: {
    display: 'flex',
    alignItems: 'center',
    flexShrink: 0,
  },
  dbHeaderBadge: {
    display: 'flex',
    alignItems: 'center',
    padding: '4rem 10rem',
    marginLeft: '8rem',
    background: 'rgba(255, 255, 255, 0.2)',
    fontSize: '11rem',
    fontWeight: 600,
    color: '#ffffff',
    whiteSpace: 'nowrap',
  },
  dbCard: {
    display: 'flex',
    flexDirection: 'column',
    padding: '12rem',
    marginBottom: '10rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
  },
  dbCardActive: {
    background: 'rgba(50, 180, 110, 0.15)',
    borderColor: 'rgba(50, 180, 110, 0.4)',
  },
  dbCardTop: {
    display: 'flex',
    alignItems: 'center',
    marginBottom: '8rem',
  },
  dbCardIndex: {
    display: 'flex',
    flexDirection: 'row', // V442.50: explizit row (Cohtml-Default ist column) — Icon + "#1"
    alignItems: 'center',
    justifyContent: 'center',
    width: '48rem', // V442.50: 42→48 fuer Icon + Index
    height: '28rem',
    marginRight: '10rem',
    background: WERDER_GREEN,
    fontSize: '11rem',
    fontWeight: 700,
    color: '#ffffff',
    flexShrink: 0,
  },
  dbCardIndexRef: {
    background: 'rgba(255, 180, 0, 0.9)',
  },
  // V442.73: Dritter State — alle Kreuzungen bilden definitiven Sync (Offset 0)
  dbCardIndexSync: {
    background: 'rgba(80, 160, 255, 0.9)',
  },
  // V420.86: Card Info als Mini-Kacheln-Grid
  dbCardInfoGrid: {
    display: 'flex',
    flexDirection: 'row',
    flex: '1 1 0%',
    minWidth: 0,
  },
  // V420.87: dbCardInfoTile + dbCardInfoTileRef → InfoTile Styled Component
  dbCardInfoLabel: {
    fontSize: '9rem',
    color: TEXT_DIM,
    textTransform: 'uppercase',
    whiteSpace: 'nowrap',
    flexShrink: 0,
  },
  dbCardInfoValue: {
    fontWeight: 700,
    color: TEXT_PRIMARY,
    whiteSpace: 'nowrap',
    textAlign: 'right',
  },
  dbCardBadges: {
    display: 'flex',
    alignItems: 'center',
    flexShrink: 0,
  },
  dbBadgeSync: {
    padding: '3rem 8rem',
    marginLeft: '6rem',
    fontSize: '9rem',
    fontWeight: 700,
    background: WERDER_GREEN,
    color: '#ffffff',
    whiteSpace: 'nowrap',
  },
  dbBadgeSyncOff: {
    background: 'rgba(100, 100, 100, 0.5)',
    color: 'rgba(255, 255, 255, 0.5)',
  },
  dbBadgePhase: {
    padding: '3rem 8rem',
    marginLeft: '6rem',
    fontSize: '9rem',
    fontWeight: 700,
    background: 'rgba(255, 165, 0, 0.3)',
    color: 'rgba(255, 200, 100, 1)',
    whiteSpace: 'nowrap',
  },
  dbBadgeGreen: {
    background: 'rgba(50, 180, 110, 0.3)',
    color: WERDER_GREEN_LIGHT,
  },
  dbProgressSection: {
    marginBottom: '8rem',
  },
  dbProgressHeader: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    marginBottom: '4rem',
  },
  dbProgressLabel: {
    fontSize: '10rem',
    color: TEXT_DIM,
  },
  dbProgressValue: {
    fontSize: '10rem',
    fontWeight: 600,
    color: TEXT_SECONDARY,
  },
  dbProgressValueGreen: {
    color: WERDER_GREEN_LIGHT,
  },
  dbProgressBar: {
    height: '8rem',
    background: 'rgba(0, 0, 0, 0.3)',
    overflow: 'hidden',
  },
  dbProgressFill: {
    height: '100%',
    background: 'rgba(255, 165, 0, 0.7)',
  },
  dbProgressFillGreen: {
    background: WERDER_GREEN,
  },
  // V421.00: Pulsierender Bereich wenn Phase wartet
  dbProgressWaiting: {
    position: 'absolute' as const,
    right: 0,
    top: 0,
    bottom: 0,
    width: '30%',
    background: 'linear-gradient(90deg, transparent, rgba(255, 200, 100, 0.5))',
    animation: 'waitingPulse 1.5s ease-in-out infinite',
  },
  // V442.50: Phase-Dots — visuelle Phasen-Indikatoren unter dem Fortschrittsbalken
  dbPhaseDots: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '6rem 0 4rem 0',
  },
  dbPhaseDot: {
    width: '8rem',
    height: '8rem',
    marginRight: '5rem',
    background: 'rgba(255, 255, 255, 0.15)',
    flexShrink: 0,
  },
  dbPhaseDotActive: {
    background: 'rgba(255, 165, 0, 0.8)',
    boxShadow: '0 0 4rem rgba(255, 165, 0, 0.5)',
  },
  dbPhaseDotSync: {
    border: `2rem solid ${WERDER_GREEN}`,
    background: 'transparent',
  },
  dbPhaseDotSyncActive: {
    background: WERDER_GREEN,
    boxShadow: `0 0 4rem rgba(50, 180, 110, 0.5)`,
  },
  dbStats: {
    display: 'flex',
    flexDirection: 'row',
  },
  dbStatItem: {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'space-between',
    flex: '1 1 0%',
    minWidth: 0,
    padding: '6rem 10rem',
    background: 'rgba(0, 0, 0, 0.2)',
    border: `1rem solid ${BORDER}`,
  },
  dbStatItemMargin: {
    marginRight: '6rem',
  },
  // V442.50: dbStatIcon reaktiviert (Row-Layout)
  dbStatIcon: {
    width: '14rem',
    height: '14rem',
    marginRight: '6rem',
    color: TEXT_DIM,
    flexShrink: 0,
    display: 'flex',
    alignItems: 'center',
  },
  dbStatValue: {
    fontSize: '13rem',
    fontWeight: 700,
    color: TEXT_PRIMARY,
    whiteSpace: 'nowrap',
  },
  dbStatLabel: {
    fontSize: '9rem',
    color: TEXT_DIM,
    textTransform: 'uppercase',
    whiteSpace: 'nowrap',
    marginRight: '8rem',
  },
  dbSummary: {
    display: 'flex',
    flexDirection: 'row', // V442.50: explizit row (Cohtml-Default ist column — Multi-Node-Falle!)
    alignItems: 'center',
    justifyContent: 'center',
    padding: '10rem',
    marginTop: '8rem',
    background: 'rgba(0, 0, 0, 0.15)',
    fontSize: '11rem',
    color: TEXT_SECONDARY,
  },
  dbSummaryHighlight: {
    fontWeight: 700,
    color: WERDER_GREEN_LIGHT,
    marginLeft: '4rem',
    marginRight: '4rem',
  },

  // --- TOAST ---
  // V442.62: pointerEvents 'none' — Toast ist rein informativ und darf keine Klicks fangen.
  // Ohne dies blockierte der unsichtbare (opacity:0) Toast nach Fade-Out die Tab-Buttons.
  toast: {
    position: 'absolute',
    top: '60rem',
    left: '16rem',
    right: '16rem',
    padding: '10rem 14rem',
    color: 'white',
    fontSize: '11rem',
    fontWeight: 600,
    display: 'flex',
    alignItems: 'center',
    zIndex: 200,
    opacity: 0,
    pointerEvents: 'none',
    transition: 'opacity 0.2s',
  },
  toastVisible: {
    opacity: 1,
  },
  toastSuccess: {
    background: 'rgba(50, 180, 110, 0.95)',
  },
  toastInfo: {
    background: 'rgba(59, 130, 246, 0.95)',
  },
  toastWarning: {
    background: 'rgba(245, 158, 11, 0.95)',
  },
  toastIcon: {
    marginRight: '8rem',
  },

  // --- EMPTY STATE ---
  emptyState: {
    display: 'flex',
    flexDirection: 'column',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '48rem 16rem',
    textAlign: 'center',
  },
  emptyStateIcon: {
    width: '48rem',
    height: '48rem',
    marginBottom: '16rem',
    color: TEXT_DIM,
  },
  emptyStateText: {
    fontSize: '12rem',
    color: TEXT_SECONDARY,
    marginBottom: '16rem',
  },

  // --- PLACEHOLDER (Tab 2+3) ---
  placeholder: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    padding: '48rem 16rem',
    fontSize: '12rem',
    color: TEXT_DIM,
  },

  // --- UTILITY ---
  flexRowCenter: {
    display: 'flex',
    alignItems: 'center',
  },
  spacer8: {
    width: '8rem',
  },
  groupCycleLabel: {
    fontSize: '10rem',
    color: TEXT_DIM,
  },
};

// =============================================================================
// SVG ICONS
// =============================================================================

// V443.15 B: Einheitliches GW-Icon (Welle + 3 Punkte AUF den Nulldurchgaengen).
// Ersetzt die alte 100er-viewBox-Variante (mittlerer Punkt schwebte frei ueberm
// Wellental) durch die 18er-Familie die in allen TTE-Panels konsistent ist.
const GreenWaveIcon = ({ size = 26, color = WERDER_GREEN_LIGHT }: { size?: number; color?: string }) => (
  <svg width={size} height={size} viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
    <path d="M2 9 C 4.4 4.4, 6.6 4.4, 9 9 C 11.4 13.6, 13.6 13.6, 16 9"
      stroke={color} strokeWidth="1.5" strokeLinecap="round" fill="none" />
    <circle cx="2" cy="9" r="1.5" fill={color} />
    <circle cx="9" cy="9" r="1.5" fill={color} />
    <circle cx="16" cy="9" r="1.5" fill={color} />
  </svg>
);

const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="white" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// V420.75: InfoIcon entfernt — verwendet jetzt Info aus @/components/common/icons/info

const CheckIcon = () => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill="none" stroke={WERDER_GREEN_LIGHT} strokeWidth="3">
    <path d="M5 12l5 5L20 7"/>
  </svg>
);

// V442.50: Dashboard-Icons fuer Stats-Leiste
const SyncIcon = ({ size = 14, color = TEXT_DIM }: { size?: number; color?: string }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="2.2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M4 12a8 8 0 0 1 14.3-4.8"/>
    <polyline points="18 2 18 7.5 12.5 7.5"/>
    <path d="M20 12a8 8 0 0 1-14.3 4.8"/>
    <polyline points="6 22 6 16.5 11.5 16.5"/>
  </svg>
);

const OffsetIcon = ({ size = 14, color = TEXT_DIM }: { size?: number; color?: string }) => (
  <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke={color} strokeWidth="2" strokeLinecap="round">
    <circle cx="12" cy="12" r="9"/>
    <path d="M12 7v5l3 3"/>
  </svg>
);

// =============================================================================
// BINDING
// =============================================================================

const mainPanel$ = bindValue<string>("C2VM.TLE", "GetMainPanel", "{}");
// V443.38: Karten-Zustand des Dashboards (Phasen-Overlay / Standalone-Welle / Wellen-Status)
const gwDashboardState$ = bindValue<string>("C2VM.TLE", "tle.gwDashboardState", "{}");

// =============================================================================
// COMPONENT
// =============================================================================

export default function GreenWavePanel({ onClose }: GreenWavePanelProps) {
  const locale = useContext(LocaleContext);
  const t = (key: string, fallback: string) => getString(locale, key) || fallback;

  // --- STATE ---
  const [activeTab, setActiveTab] = useState<'intersection' | 'groups' | 'dashboard'>('intersection');
  const [isRenaming, setIsRenaming] = useState(false);
  const [renameValue, setRenameValue] = useState("");
  const [renamingGroupId, setRenamingGroupId] = useState<number | null>(null);
  const [groupSearchTerm, setGroupSearchTerm] = useState('');
  // V420.78: Offset-Rechner State entfernt (calcDistance, calcSpeed)
  const [isDropdownOpen, setIsDropdownOpen] = useState(false);
  const [groupSearchQuery, setGroupSearchQuery] = useState("");
  const [localOffsetValue, setLocalOffsetValue] = useState<number | null>(null);
  const [hoveredInfo, setHoveredInfo] = useState<string | null>(null);
  const [toast, setToast] = useState<{ message: string; type: 'success' | 'info' | 'warning'; visible: boolean }>({
    message: '', type: 'success', visible: false
  });

  const toastTimeoutRef = useRef<ReturnType<typeof setTimeout> | null>(null);

  // V420.74.1: Slider State und Ref für korrektes Event Listener Cleanup
  const [isSliderDragging, setIsSliderDragging] = useState(false);
  const sliderTrackRef = useRef<HTMLDivElement>(null);

  // --- EFFECTS ---
  useEffect(() => {
    return () => {
      if (toastTimeoutRef.current) clearTimeout(toastTimeoutRef.current);
      // V443.49: Karten-Visualisierungen bei Panel-Close abschalten (Jens-Feedback:
      // permanente Welle soll dem Verkehrsfluss vorbehalten sein). Tab-Wechsel INNERHALB
      // des Panels behaelt die Welle — nur das Panel-Unmount raeumt ab.
      trigger('C2VM.TLE', 'tle.setGwWaveStandalone', false);
      trigger('C2VM.TLE', 'tle.setGwPhaseOverlay', false);
    };
  }, []);

  useEffect(() => {
    const isDashboardActive = activeTab === 'dashboard';
    trigger("C2VM.TLE", "SetDashboardActive", isDashboardActive);
    return () => { trigger("C2VM.TLE", "SetDashboardActive", false); };
  }, [activeTab]);

  // --- DATA ---
  const mainPanelJson = useValue(mainPanel$);
  const mainPanelData = useMemo<MainPanelData | null>(() => {
    try {
      return JSON.parse(mainPanelJson || "{}");
    } catch { return null; }
  }, [mainPanelJson]);

  const syncSettings = mainPanelData?.syncSettings ?? null;
  const syncGroups = mainPanelData?.syncGroups ?? [];

  // V443.38: Karten-Zustand (Parse nur bei echter Binding-Aenderung — Flow-Rivers-Muster V441.14)
  const gwDashboardJson = useValue(gwDashboardState$);
  const mapState: GwDashboardState = useMemo(() => {
    try {
      const parsed = JSON.parse(gwDashboardJson || '{}');
      return {
        dashboardActive: parsed.dashboardActive ?? defaultGwDashboardState.dashboardActive,
        phaseOverlay: parsed.phaseOverlay ?? defaultGwDashboardState.phaseOverlay,
        waveStandalone: parsed.waveStandalone ?? defaultGwDashboardState.waveStandalone,
        waveState: parsed.waveState ?? defaultGwDashboardState.waveState,
        flowRiversOn: parsed.flowRiversOn ?? defaultGwDashboardState.flowRiversOn,
      };
    } catch { return defaultGwDashboardState; }
  }, [gwDashboardJson]);

  const currentGroup = useMemo(() => {
    if (!syncSettings || syncSettings.syncGroupId <= 0) return null;
    return syncGroups.find(g => g.groupId === syncSettings.syncGroupId) || null;
  }, [syncSettings, syncGroups]);

  const maxOffset = useMemo(() => {
    // V420.76: Max 90s — höhere Werte erzeugen zu viele Edge Cases
    const raw = currentGroup?.baseCycleDuration ?? syncSettings?.totalCycleDuration ?? 60;
    const capped = raw > 0 ? raw : 60;
    return Math.min(capped, 90);
  }, [currentGroup, syncSettings]);

  // V442.73: Prüfe ob ALLE Kreuzungen in der Gruppe Offset 0 haben (definitiver Sync)
  const allZeroOffset = useMemo(() => {
    if (!currentGroup?.intersections || currentGroup.intersections.length === 0) return false;
    return currentGroup.intersections.every((i: IntersectionInfo) => i.offset === 0);
  }, [currentGroup]);

  // V420.78: calculatedOffset useMemo entfernt (Offset-Rechner entfernt)

  const filteredGroups = useMemo(() => {
    if (!groupSearchQuery) return syncGroups;
    const q = groupSearchQuery.toLowerCase();
    return syncGroups.filter(g => g.groupName.toLowerCase().includes(q));
  }, [syncGroups, groupSearchQuery]);

  // BUG FIX: Zeigt "Sync aktiv" nur wenn Gruppe auch existiert
  const isSyncing = syncSettings?.useSyncedCycle && syncSettings?.syncGroupId > 0 && currentGroup !== null;

  // V420.84: Gefilterte Gruppen für Tab 2 Suchfunktion
  const filteredSyncGroups = useMemo(() => {
    if (!groupSearchTerm.trim()) return syncGroups;
    const term = groupSearchTerm.toLowerCase();
    return syncGroups.filter(g => g.groupName.toLowerCase().includes(term));
  }, [syncGroups, groupSearchTerm]);

  // --- HANDLERS ---
  const showToast = useCallback((message: string, type: 'success' | 'info' | 'warning' = 'success') => {
    if (toastTimeoutRef.current) clearTimeout(toastTimeoutRef.current);
    setToast({ message, type, visible: true });
    toastTimeoutRef.current = setTimeout(() => {
      setToast(prev => ({ ...prev, visible: false }));
    }, 2500);
  }, []);

  // V442.96 (Zessons [6]): Beitritt sperren, solange die Selbstjustierung dieser
  // Kreuzung aktiv ist (harte Exklusivitaet V442.92). Nur der BEITRITT — eine
  // bestehende Mitgliedschaft (Alt-Zwitter-Save) bleibt verlassbar.
  const joinBlockedByDynPhase = (syncSettings?.dynamicPhaseMode ?? 0) > 0 && (syncSettings?.syncGroupId ?? 0) <= 0;
  useEffect(() => {
    // Aktiviert der User die Automatik bei OFFENEM Dropdown, schliesst es sich mit.
    if (joinBlockedByDynPhase && isDropdownOpen) setIsDropdownOpen(false);
  }, [joinBlockedByDynPhase, isDropdownOpen]);

  const handleSelectGroup = useCallback((groupId: number) => {
    if (!syncSettings) return;
    const shouldSync = groupId > 0;
    // V442.96: Guard gegen den offenen-Dropdown-Race — Beitritt abfangen, Austritt (0) erlauben.
    if (shouldSync && (syncSettings.dynamicPhaseMode ?? 0) > 0 && syncSettings.syncGroupId <= 0) {
      setIsDropdownOpen(false);
      return;
    }
    call("C2VM.TLE", "CallUpdateSyncSettings", JSON.stringify({
      syncGroupId: groupId, useSyncedCycle: shouldSync,
      cycleOffsetSeconds: syncSettings.cycleOffsetSeconds, syncPhaseIndex: 0
    }));
    const groupName = syncGroups.find(g => g.groupId === groupId)?.groupName || t("GWP_Group", "Group");
    showToast(groupId === 0 ? t("GWP_RemovedFromGroup", "Removed from group") : `${t("GWP_AddedToGroup", "Added to")} "${groupName}"`, 'success');
    setIsDropdownOpen(false);
    setGroupSearchQuery("");
  }, [syncSettings, syncGroups, showToast, t]);

  const handleToggleSynced = useCallback(() => {
    if (!syncSettings) return;
    const newState = !syncSettings.useSyncedCycle;
    call("C2VM.TLE", "CallUpdateSyncSettings", JSON.stringify({
      syncGroupId: syncSettings.syncGroupId, useSyncedCycle: newState,
      cycleOffsetSeconds: syncSettings.cycleOffsetSeconds, syncPhaseIndex: 0
    }));
    showToast(newState ? t("GWP_SyncEnabled", "Sync enabled!") : t("GWP_SyncDisabled", "Sync disabled"), newState ? 'success' : 'info');
  }, [syncSettings, showToast, t]);

  const handleOffsetChange = useCallback((newOffset: number) => {
    setLocalOffsetValue(Math.round(newOffset));
  }, []);

  const handleOffsetChangeComplete = useCallback((newOffset: number) => {
    if (!syncSettings) return;
    call("C2VM.TLE", "CallUpdateSyncSettings", JSON.stringify({
      syncGroupId: syncSettings.syncGroupId, useSyncedCycle: syncSettings.useSyncedCycle,
      cycleOffsetSeconds: Math.round(newOffset), syncPhaseIndex: 0
    }));
    setLocalOffsetValue(null);
  }, [syncSettings]);

  // V420.74.1: Slider Callbacks mit frischem rect (wie PhaseSlider Pattern)
  const calculateSliderValue = useCallback((clientX: number): number => {
    if (!sliderTrackRef.current) return 0;
    const rect = sliderTrackRef.current.getBoundingClientRect();
    const percent = Math.max(0, Math.min(100, ((clientX - rect.left) / rect.width) * 100));
    return Math.round((percent / 100) * maxOffset);
  }, [maxOffset]);

  const handleSliderMouseDown = useCallback((e: React.MouseEvent<HTMLDivElement>) => {
    e.preventDefault();
    setIsSliderDragging(true);
    const newValue = calculateSliderValue(e.clientX);
    handleOffsetChange(newValue);
  }, [calculateSliderValue, handleOffsetChange]);

  const handleSliderMouseMove = useCallback((e: MouseEvent) => {
    if (!isSliderDragging) return;
    const newValue = calculateSliderValue(e.clientX);
    handleOffsetChange(newValue);
  }, [isSliderDragging, calculateSliderValue, handleOffsetChange]);

  const handleSliderMouseUp = useCallback((e: MouseEvent) => {
    if (!isSliderDragging) return;
    const newValue = calculateSliderValue(e.clientX);
    setIsSliderDragging(false);
    handleOffsetChangeComplete(newValue);
  }, [isSliderDragging, calculateSliderValue, handleOffsetChangeComplete]);

  // V420.74.1: Slider Event Listener mit korrektem Cleanup (wie PhaseSlider)
  useEffect(() => {
    if (isSliderDragging) {
      document.body.addEventListener('mousemove', handleSliderMouseMove);
      document.body.addEventListener('mouseup', handleSliderMouseUp);
      return () => {
        document.body.removeEventListener('mousemove', handleSliderMouseMove);
        document.body.removeEventListener('mouseup', handleSliderMouseUp);
      };
    }
  }, [isSliderDragging, handleSliderMouseMove, handleSliderMouseUp]);

  // V420.78: handleApplyCalculatedOffset Callback entfernt (Offset-Rechner entfernt)

  const handleCreateGroup = useCallback(() => {
    call("C2VM.TLE", "CallCreateSyncGroup", JSON.stringify({ groupName: t("NewGroupName", "New Group") }));
    showToast(t("GWP_NewGroupCreated", "New group created!"), 'success');
  }, [showToast, t]);

  const handleConfirmRename = useCallback(() => {
    if (!renamingGroupId || !renameValue.trim()) return;
    call("C2VM.TLE", "CallRenameSyncGroup", JSON.stringify({ groupId: renamingGroupId, newName: renameValue.trim() }));
    showToast(t("GWP_GroupRenamed", "Group renamed"), 'success');
    setIsRenaming(false);
    setRenamingGroupId(null);
  }, [renamingGroupId, renameValue, showToast, t]);

  // V420.80: Handler für Tab 2 (Gruppen)
  const handleStartRename = useCallback((groupId: number, currentName: string) => {
    setRenamingGroupId(groupId);
    setRenameValue(currentName);
    setIsRenaming(true);
  }, []);

  const handleDeleteGroup = useCallback((groupId: number) => {
    call("C2VM.TLE", "CallDeleteSyncGroup", JSON.stringify({ groupId }));
    showToast(t("GWP_GroupDeleted", "Group deleted"), 'info');
  }, [showToast, t]);

  const handleInfoHover = useCallback((text: string) => setHoveredInfo(text), []);
  const handleInfoLeave = useCallback(() => setHoveredInfo(null), []);

  // --- GUARD ---
  if (!syncSettings) {
    return (
      <div style={S.panel}>
        <div style={S.header}>
          <div style={S.headerLeft}>
            <div style={S.headerIcon}><GreenWaveIcon /></div>
            <div style={S.headerTitle}>{t("GreenWave", "Green Wave")}</div>
          </div>
          <CloseButton onClick={onClose}><CloseIcon /></CloseButton>
        </div>
        <div style={S.emptyState}>
          <div style={S.emptyStateText}>{t("GWP_NoIntersection", "Select an intersection with custom phases")}</div>
        </div>
      </div>
    );
  }

  // --- RENDER ---
  return (
    <div style={S.panel}>
      {/* Toast */}
      {toast.message && (
        <div style={m(S.toast, toast.type === 'success' ? S.toastSuccess : toast.type === 'info' ? S.toastInfo : S.toastWarning, toast.visible && S.toastVisible)}>
          <span style={S.toastIcon}><CheckIcon /></span>
          {toast.message}
        </div>
      )}

      {/* Header */}
      <div style={S.header}>
        <div style={S.headerLeft}>
          <div style={S.headerIcon}><GreenWaveIcon /></div>
          <div style={S.headerTitle}>{t("GreenWave", "Green Wave")}</div>
        </div>
        <CloseButton onClick={onClose}><CloseIcon /></CloseButton>
      </div>

      {/* Tab Bar */}
      <div style={S.tabBar}>
        <TabButton $active={activeTab === 'intersection'} onClick={() => { setActiveTab('intersection'); setIsDropdownOpen(false); setIsRenaming(false); setRenamingGroupId(null); }}>
          {t("GWP_TabIntersection", "Intersection")}
        </TabButton>
        <TabButton $active={activeTab === 'groups'} onClick={() => { setActiveTab('groups'); setIsDropdownOpen(false); setIsRenaming(false); setRenamingGroupId(null); }}>
          {t("GWP_TabGroups", "Groups")}
        </TabButton>
        <TabButton $active={activeTab === 'dashboard'} onClick={() => { setActiveTab('dashboard'); setIsDropdownOpen(false); setIsRenaming(false); setRenamingGroupId(null); }}>
          {t("GWP_TabDashboard", "Dashboard")}
        </TabButton>
      </div>

      {/* Info Banner — V442.49: tab-spezifischer Default statt generischem Hover-Hint */}
      <div style={S.infoBanner}>
        <Info style={S.infoBannerIcon} />
        <div style={S.infoBannerText}>
          {hoveredInfo || (
            activeTab === 'intersection' ? t("GWP_InfoBannerIntersection", "Assign this intersection to a sync group and adjust its offset for green wave timing.")
            : activeTab === 'groups' ? t("GWP_InfoBannerGroups", "Manage sync groups. Intersections in the same group share one base cycle.")
            : activeTab === 'dashboard' && allZeroOffset
              ? t("GWP_InfoBannerDashboardSync", "0s corridor — all intersections switch simultaneously, no wave direction.")
              : t("GWP_InfoBannerDashboard", "Live overview. Wave direction: from the reference (0s) towards rising offsets.")
          )}
        </div>
      </div>

      {/* V426.91 (C-9): Cycle-Diff Warning Banner — nur wenn die aktive Gruppe (= Gruppe der
          selektierten Kreuzung) einen >10% Zyklus-Mismatch hat. Backend: HasCycleWarnings. */}
      {currentGroup?.hasWarning && (
        <div style={S.warningBanner}>
          <svg viewBox="0 0 24 24" fill="none" stroke="rgba(220, 160, 60, 0.9)" strokeWidth="2" style={S.warningBannerIcon}>
            <circle cx="12" cy="12" r="10" />
            <line x1="12" y1="8" x2="12" y2="13" />
            <circle cx="12" cy="16" r="1" fill="rgba(220, 160, 60, 0.9)" />
          </svg>
          <div style={S.warningBannerText}>
            {t("GWP_CycleMismatchWarning", "Cycle-time mismatch in this group — for an optimal green wave all intersections should have similar cycle lengths.")}
          </div>
        </div>
      )}

      {/* Content */}
      <div style={S.content}>

        {/* === TAB 1: INTERSECTION === */}
        {activeTab === 'intersection' && (
          <>
            {/* V420.77: Node ID als Badge im syncStatusBox — kein eigener Container mehr */}

            {/* Sync Status */}
            <div style={m(S.syncStatusBox, isSyncing && { background: 'rgba(50, 180, 110, 0.1)', border: '1rem solid rgba(50, 180, 110, 0.3)' })}>
              {/* V420.77: Node ID Badge — absolute top-right */}
              {syncSettings.selectedEntityIndex !== undefined && (
                <div style={S.nodeIdBadge}>#{syncSettings.selectedEntityIndex}</div>
              )}
              <div style={S.syncStatusHeader}>
                <div style={m(S.syncStatusDot, isSyncing && { background: WERDER_GREEN_LIGHT, boxShadow: `0 0 8rem ${WERDER_GREEN}` })} />
                <div style={m(S.syncStatusText, isSyncing && { color: WERDER_GREEN_LIGHT })}>
                  {isSyncing ? t("GWP_SyncActive", "Synchronization active") : t("GWP_NotSynced", "Not synchronized")}
                </div>
              </div>
              {/* V420.77: Hero Cards immer sichtbar — disabled state wenn nicht synchronisiert */}
              <div style={S.syncInfoGrid}>
                {/* V442.66: Hover-Infotexte auf Hero Cards */}
                <div style={m(S.syncInfoItem, S.syncInfoItemAccent1, !isSyncing && S.syncInfoItemDisabled)}
                  onMouseEnter={() => handleInfoHover(t("GWP_TT_Group", "The sync group this intersection belongs to."))}
                  onMouseLeave={handleInfoLeave}
                >
                  <Layers style={S.syncInfoIcon} />
                  <div style={m(S.syncInfoValue, { fontSize: isSyncing && currentGroup ? getGroupFontSize(currentGroup.groupName) : '14rem' })}>
                    {isSyncing && currentGroup ? currentGroup.groupName : '--'}
                  </div>
                  <div style={S.syncInfoLabel}>{t("GWP_Group", "Group")}</div>
                </div>
                <div style={m(S.syncInfoItem, S.syncInfoItemAccent2, !isSyncing && S.syncInfoItemDisabled)}
                  onMouseEnter={() => handleInfoHover(t("GWP_TT_Offset", "Time delay relative to the reference intersection. Offset 0 means this IS the reference — all other offsets refer to it."))}
                  onMouseLeave={handleInfoLeave}
                >
                  <Clock style={S.syncInfoIcon} />
                  <div style={S.syncInfoValue}>
                    {isSyncing ? `${syncSettings.cycleOffsetSeconds}s` : '--'}
                  </div>
                  <div style={S.syncInfoLabel}>{t("GWP_Offset", "Offset")}</div>
                </div>
                <div style={m(S.syncInfoItem, S.syncInfoItemAccent3, !isSyncing && S.syncInfoItemDisabled, { marginRight: 0 })}
                  onMouseEnter={() => handleInfoHover(t("GWP_TT_SyncPhase", "The traffic light phase that is synchronized across all intersections in the group."))}
                  onMouseLeave={handleInfoLeave}
                >
                  <div style={S.syncInfoIcon}><NumericIcon /></div>
                  <div style={S.syncInfoValue}>
                    {isSyncing ? `${syncSettings.syncPhaseIndex + 1}` : '--'}
                  </div>
                  <div style={S.syncInfoLabel}>{t("SyncPhase", "Sync Phase")}</div>
                </div>
              </div>
            </div>

            <div style={S.sectionDivider} />

            {/* Section: Assign Group */}
            <div style={S.section}>
              <div style={S.sectionTitle}>{t("GWP_AssignSyncGroup", "Assign Sync Group")}</div>

              {/* V442.96 (Zessons [6]): Das Panel kann offen bleiben, waehrend der User an
                  DERSELBEN Kreuzung die Selbstjustierung aktiviert — bisher blieb die
                  Zuweisung hier klickbar und lief erst in den Backend-Reject. Jetzt graut
                  der Block im selben Moment aus (Binding-getrieben) und erklaert warum.
                  Nur der BEITRITT ist gesperrt; eine bestehende Mitgliedschaft
                  (Alt-Zwitter) bleibt verlassbar — syncGroupId > 0 sperrt nie. */}
              {joinBlockedByDynPhase && (
                <div style={{
                  display: 'flex', flexDirection: 'row' as const, alignItems: 'center',
                  padding: '8rem 10rem', marginBottom: '8rem',
                  background: 'rgba(245, 158, 11, 0.08)',
                  border: '1rem solid rgba(245, 158, 11, 0.25)',
                  color: 'rgba(245, 180, 60, 0.95)', fontSize: '10.5rem', lineHeight: 1.35
                }}>
                  {t('GreenWaveBlockedDynPhaseTooltip', 'Not available: self-adjusting phases are active. Green Wave and self-adjusting phases are mutually exclusive — deactivate self-adjustment first.')}
                </div>
              )}

              {/* Dropdown */}
              <div style={joinBlockedByDynPhase ? { ...S.dropdownContainer, opacity: 0.45 } : S.dropdownContainer}>
                <div
                  style={isDropdownOpen ? S.dropdownTriggerOpen : (joinBlockedByDynPhase ? { ...S.dropdownTrigger, cursor: 'not-allowed' as const } : S.dropdownTrigger)}
                  onClick={() => !joinBlockedByDynPhase && setIsDropdownOpen(!isDropdownOpen)}
                >
                  <div style={currentGroup ? S.dropdownTriggerTextSelected : S.dropdownTriggerText}>
                    {currentGroup ? currentGroup.groupName : t("GWP_NoGroupSelected", "No group selected")}
                  </div>
                  <div style={S.flexRowCenter}>
                    {currentGroup && (
                      <div style={S.dropdownBadge}>{currentGroup.intersectionCount}</div>
                    )}
                    <div style={S.dropdownArrow}>
                      {isDropdownOpen
                        ? <ChevronUp style={{ width: '14rem', height: '14rem' }} />
                        : <ChevronDown style={{ width: '14rem', height: '14rem' }} />
                      }
                    </div>
                  </div>
                </div>

                {isDropdownOpen && (
                  <>
                    <div style={S.dropdownContent}>
                      <input
                        style={S.dropdownSearch}
                        placeholder={t("GWP_SearchGroups", "Search groups...")}
                        value={groupSearchQuery}
                        onChange={(e) => setGroupSearchQuery(e.target.value)}
                        onKeyDown={(e) => {
                          if (e.key === 'Escape') { setIsDropdownOpen(false); setGroupSearchQuery(''); }
                        }}
                        autoFocus
                      />
                      <DropdownItem
                        $selected={syncSettings.syncGroupId === 0}
                        $isNoGroup
                        onClick={() => handleSelectGroup(0)}
                      >
                        {t("GWP_NoGroup", "No Group")}
                      </DropdownItem>
                      {filteredGroups.map(group => (
                        <DropdownItem
                          key={group.groupId}
                          $selected={group.groupId === syncSettings.syncGroupId}
                          onClick={() => handleSelectGroup(group.groupId)}
                        >
                          <span>{group.groupName}</span>
                          <div style={S.flexRowCenter}>
                            <div style={S.dropdownBadge}>{group.intersectionCount}</div>
                            <span style={S.groupCycleLabel}>{`${group.baseCycleDuration}s`}</span>
                          </div>
                        </DropdownItem>
                      ))}
                    </div>
                  </>
                )}
              </div>

              {/* Buttons */}
              <div style={joinBlockedByDynPhase ? { ...S.buttonRow, opacity: 0.45 } : S.buttonRow}>
                {/* V443.34: marginRight nur wenn Rename-Button daneben steht (sonst
                    ist der Neue-Gruppe-Button rechts 8rem eingerueckt vs. das Dropdown). */}
                <div style={currentGroup && !isRenaming ? S.buttonRowItem : { flex: '1 1 0%' }}>
                  {/* V442.96 (Zessons [6]): Neue-Gruppe-Flow endet bei aktiver
                      Selbstjustierung ohnehin im Backend-Reject — hier direkt sperren. */}
                  <ActionButton onClick={() => { if (!joinBlockedByDynPhase) handleCreateGroup(); }}>{t("GWP_NewGroup", "+ New Group")}</ActionButton>
                </div>
                {currentGroup && !isRenaming && (
                  <div style={S.buttonRowItemLast}>
                    <ActionButton $variant="secondary" onClick={() => { setRenamingGroupId(currentGroup.groupId); setRenameValue(currentGroup.groupName); setIsRenaming(true); }}>
                      {t("GWP_Rename", "Rename")}
                    </ActionButton>
                  </div>
                )}
              </div>

              {/* Rename Input */}
              {isRenaming && currentGroup && renamingGroupId === currentGroup.groupId && (
                <div style={S.renameContainer}>
                  {/* V442.49: maxLength=60 als Frontend-Guard (Backend FixedString64Bytes = max 61 UTF-8-Bytes, SER-1 Guard) */}
                  <input
                    style={S.renameInput}
                    value={renameValue}
                    onChange={(e) => setRenameValue(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') handleConfirmRename();
                      if (e.key === 'Escape') { setIsRenaming(false); setRenamingGroupId(null); }
                    }}
                    maxLength={60}
                    autoFocus
                  />
                  <ActionButton onClick={handleConfirmRename}>OK</ActionButton>
                  <div style={S.spacer8} />
                  <ActionButton $variant="secondary" onClick={() => { setIsRenaming(false); setRenamingGroupId(null); }}>X</ActionButton>
                </div>
              )}
            </div>

            {/* Section: Sync Settings (nur wenn Gruppe ausgewählt) */}
            {syncSettings.syncGroupId > 0 && (
              <>
                <div style={S.sectionDivider} />
                <div style={S.section}>
                  <div style={S.sectionTitle}>{t("SyncSettings", "Sync Settings")}</div>

                  <SettingRow
                    onClick={handleToggleSynced}
                    onMouseEnter={() => handleInfoHover(t("GWP_TT_EnableSync", "Enables synchronization of this intersection with the group."))}
                    onMouseLeave={handleInfoLeave}
                  >
                    <div style={S.settingLabel}>{t("GWP_EnableSync", "Enable Sync")}</div>
                    <SyncCheckbox $checked={syncSettings.useSyncedCycle}>
                      {syncSettings.useSyncedCycle && <SyncCheckmark />}
                    </SyncCheckbox>
                  </SettingRow>

                  <div
                    style={S.sliderContainer}
                    onMouseEnter={() => handleInfoHover(t("GWP_TT_TimeDelay", "Seconds after the reference intersection (offset 0) switches to phase 1. Use 0 to make this intersection the reference."))}
                    onMouseLeave={handleInfoLeave}
                  >
                    <div style={S.sliderHeader}>
                      <div style={S.sliderLabel}>{t("GWP_TimeDelay", "Time Delay")}</div>
                      <div style={S.sliderValue}>{`${localOffsetValue !== null ? localOffsetValue : Math.min(syncSettings.cycleOffsetSeconds, maxOffset)}s`}</div>
                    </div>
                    <OffsetSliderTrack
                      ref={sliderTrackRef}
                      onMouseDown={handleSliderMouseDown}
                    >
                      <OffsetSliderFill style={{ width: `${maxOffset > 0 ? ((localOffsetValue !== null ? localOffsetValue : Math.min(syncSettings.cycleOffsetSeconds, maxOffset)) / maxOffset) * 100 : 0}%` }} />
                      <OffsetSliderThumb style={{ left: `${maxOffset > 0 ? ((localOffsetValue !== null ? localOffsetValue : Math.min(syncSettings.cycleOffsetSeconds, maxOffset)) / maxOffset) * 100 : 0}%` }} />
                    </OffsetSliderTrack>
                  </div>
                  {/* V420.78: Hint line under slider with cycle info */}
                  <div style={S.sliderHint}>
                    <span>{t("GWP_TimeDelayHint", "Seconds after reference (0)")}</span>
                    <span style={S.sliderHintCycle}>{`${t("OwnCycle", "Own Cycle")}: ${syncSettings.totalCycleDuration}s`}</span>
                  </div>
                </div>
              </>
            )}
          </>
        )}

        {/* === TAB 2: GROUPS (V420.84 Redesign) === */}
        {activeTab === 'groups' && (
          <>
            {/* V420.86: Section Title + Divider entfernt — nur Button + Liste */}

            {/* Add Button (im Depot Zone Stil) */}
            <AddGroupButton onClick={handleCreateGroup}>
              <span style={S.groupsAddBtnIcon}><PlusIcon /></span>
              {t("GWP_NewGroup_Add", "New Group")}
            </AddGroupButton>

            {/* Divider */}
            <div style={S.groupsDivider} />

            {/* Search + List Container */}
            {syncGroups.length === 0 ? (
              <div style={S.emptyState}>
                <div style={S.emptyStateIcon}><Layers /></div>
                <div style={S.emptyStateText}>{t("NoGroupsYet", "No groups created yet")}</div>
              </div>
            ) : (
              <>
                {/* Suchleiste */}
                <div style={S.groupsSearchContainer}>
                  <Magnify style={S.groupsSearchIcon} />
                  <input
                    style={S.groupsSearchInput}
                    placeholder={t("GWP_SearchGroups", "Search groups...")}
                    value={groupSearchTerm}
                    onChange={(e) => setGroupSearchTerm(e.target.value)}
                  />
                </div>

                {/* Scrollbare Gruppenliste */}
                <div style={S.groupsListContainer}>
                  {filteredSyncGroups.length === 0 ? (
                    <div style={{ padding: '16rem', textAlign: 'center', color: TEXT_DIM, fontSize: '11rem' }}>
                      {t("GWP_NoGroupsFound", "No groups found")}
                    </div>
                  ) : (
                    <div style={S.groupList}>
                      {filteredSyncGroups.map(group => (
                        <div
                          key={group.groupId}
                          style={m(S.groupListItem, currentGroup?.groupId === group.groupId && S.groupListItemActive)}
                        >
                          {/* Name oder Rename-Input */}
                          {isRenaming && renamingGroupId === group.groupId ? (
                            <div style={{ display: 'flex', flex: '1 1 0%', minWidth: 0 }}>
                              {/* V442.49: maxLength=60 — siehe Tab 1 Rename */}
                              <input
                                style={S.renameInput}
                                value={renameValue}
                                onChange={(e) => setRenameValue(e.target.value)}
                                onKeyDown={(e) => {
                                  if (e.key === 'Enter') handleConfirmRename();
                                  if (e.key === 'Escape') { setIsRenaming(false); setRenamingGroupId(null); }
                                }}
                                maxLength={60}
                                autoFocus
                              />
                              <ActionButton onClick={handleConfirmRename} style={{ marginLeft: '6rem' }}>OK</ActionButton>
                              <ActionButton $variant="secondary" onClick={() => { setIsRenaming(false); setRenamingGroupId(null); }} style={{ marginLeft: '4rem' }}>X</ActionButton>
                            </div>
                          ) : (
                            <>
                              <div style={S.groupListName}>{group.groupName}</div>

                              {/* Badges */}
                              <div style={S.groupListBadges}>
                                <div style={S.groupListBadge}>
                                  <div style={S.groupListBadgeIcon}><SignIntersection /></div>
                                  {group.intersectionCount}
                                </div>
                                <div style={S.groupListBadge}>
                                  <div style={S.groupListBadgeIcon}><Clock /></div>
                                  {`${group.baseCycleDuration}s`}
                                </div>
                              </div>

                              {/* Actions */}
                              <div style={S.groupListActions}>
                                <GroupActionButton
                                  onClick={() => handleStartRename(group.groupId, group.groupName)}
                                  onMouseEnter={() => handleInfoHover(t("GWP_Rename", "Rename"))}
                                  onMouseLeave={handleInfoLeave}
                                >
                                  <Edit />
                                </GroupActionButton>
                                <GroupActionButton
                                  $danger={group.intersectionCount === 0}
                                  $disabled={group.intersectionCount > 0}
                                  onClick={() => group.intersectionCount === 0 && handleDeleteGroup(group.groupId)}
                                  onMouseEnter={() => handleInfoHover(
                                    group.intersectionCount === 0
                                      ? t("GWP_DeleteGroup", "Delete group")
                                      : t("GWP_DeleteGroupDisabled", "Remove all intersections first")
                                  )}
                                  onMouseLeave={handleInfoLeave}
                                >
                                  <Delete />
                                </GroupActionButton>
                              </div>
                            </>
                          )}
                        </div>
                      ))}
                    </div>
                  )}
                </div>
              </>
            )}
          </>
        )}

        {/* === TAB 3: DASHBOARD (V420.81) === */}
        {activeTab === 'dashboard' && (
          <>
            {/* Empty State: Keine Gruppen */}
            {syncGroups.length === 0 ? (
              <div style={S.emptyState}>
                <div style={S.emptyStateIcon}><Layers /></div>
                <div style={S.emptyStateText}>{t("NoGroupsYet", "No groups created yet")}</div>
                <ActionButton onClick={handleCreateGroup}>{t("GWP_NewGroup", "+ New Group")}</ActionButton>
              </div>
            ) : !currentGroup ? (
              /* Empty State: Keine Gruppe ausgewählt */
              <div style={S.emptyState}>
                <div style={S.emptyStateIcon}><Layers /></div>
                <div style={S.emptyStateText}>{t("GWP_SelectGroupHint", "Select a group in the 'Intersection' tab to see details.")}</div>
              </div>
            ) : currentGroup.intersectionCount === 0 ? (
              /* Empty State: Gruppe ohne Kreuzungen — V442.50: LIVE-Badge */
              <>
                <div style={S.dbHeader}>
                  <div style={S.dbLiveBadge}>
                    <div style={S.dbLiveIndicator} />
                    {`LIVE`}
                  </div>
                  <div style={S.dbGroupName}>{currentGroup.groupName}</div>
                  <div style={S.dbHeaderBadges}>
                    <div style={S.dbHeaderBadge}>{t("GWP_NoIntersections", "No intersections")}</div>
                  </div>
                </div>
                <div style={S.groupsHint}>
                  <div style={S.groupsHintIcon}><Info /></div>
                  <span>{t("GWP_AddIntersectionsHint", "This group has no intersections yet. Go to the 'Intersection' tab and add intersections!")}</span>
                </div>
              </>
            ) : (
              /* Dashboard mit Kreuzungen */
              <>
                {/* Header — V442.50: LIVE-Badge statt nacktem Punkt */}
                <div style={S.dbHeader}>
                  <div style={S.dbLiveBadge}>
                    <div style={S.dbLiveIndicator} />
                    {`LIVE`}
                  </div>
                  <div style={S.dbGroupName}>{currentGroup.groupName}</div>
                  <div style={S.dbHeaderBadges}>
                    <div style={S.dbHeaderBadge}>
                      <SignIntersection style={{ width: '12rem', height: '12rem', marginRight: '4rem' }} />
                      {currentGroup.intersectionCount}
                    </div>
                    <div style={S.dbHeaderBadge}>
                      <Clock style={{ width: '12rem', height: '12rem', marginRight: '4rem' }} />
                      {`${currentGroup.baseCycleDuration}s`}
                    </div>
                  </div>
                </div>

                {/* V443.38: KARTE — Phasen-Overlay aller Gruppen-Kreuzungen + Standalone-Welle
                    (Backend: UISystem.GwDashboardBindings.cs / FlowRiversSystem.SetGreenWaveStandalone).
                    Kacheln nach Flow-Rivers-Konvention; Legende erklaert Ring- und Lane-Farben der Karte. */}
                {(() => {
                  const phaseLabel = t('GWP_MAP_PhaseOverlay', 'Phases of all intersections');
                  // V443.49: "visualisieren" ergaenzt (Jens-Feedback); Badge "Im Blickfeld" ENTFERNT
                  // (AI-typisch, nicht praktisch — Checkbox-Haken + aktiver/inaktiver State reichen).
                  const waveLabel = t('GWP_MAP_WaveVis', 'Visualize green wave on the map');
                  // V443.49: Nur noch die WARN-Badges behalten (Berechnung/nicht sichtbar/FlowActive),
                  // der "in view"-Badge (tone='live') ist entfernt.
                  const waveBadge: { tone: 'warm' | 'none'; text: string } | null =
                    mapState.waveStandalone
                      ? (mapState.waveState === 3
                          ? { tone: 'none', text: t('GWP_MAP_WaveNone', 'not in view') }
                          : mapState.waveState < 2
                            ? { tone: 'warm', text: t('GWP_MAP_WaveCalc', 'calculating…') }
                            : null)
                      : mapState.flowRiversOn
                        ? { tone: 'none', text: t('GWP_MAP_WaveFlowOn', 'Traffic Flow active') }
                        : null;
                  // V443.38 (M-6): waveState > 0 statt flowRiversOn — Hint nur wenn tatsaechlich eine Welle sichtbar ist.
                  const waveVisible = mapState.waveStandalone || mapState.waveState > 0;
                  return (
                    <div style={S.section}>
                      {/* V443.49: "Karte" → "Kartenansicht" (Jens: "Karte" allein wenig intuitiv) */}
                      <div style={S.sectionTitle}>{t('GWP_MAP_Section', 'Map view')}</div>
                      {/* V443.46: Beide Toggles ZUERST, Legende DARUNTER permanent (Jens-Feedback Testrunde).
                          Vorher: Legende eingeklappt hinter Phase-Toggle → Einschalten verschob den Wave-Button nach unten.
                          Jetzt: Toggles stabil, Legende permanent sobald mindestens ein Overlay aktiv. User erkennt
                          die Farbbedeutung sofort ohne erst den Toggle anzuklicken. */}
                      <MapTile
                        $active={mapState.phaseOverlay}
                        onClick={() => trigger('C2VM.TLE', 'tle.setGwPhaseOverlay', !mapState.phaseOverlay)}
                        onMouseEnter={() => handleInfoHover(t('GWP_MAP_TT_PhaseOverlay', 'Shows each group intersection\'s active phase on the map: green = sync phase (the wave is there), orange = other phase. Rings mark selection, reference and 0s corridor.'))}
                        onMouseLeave={handleInfoLeave}
                      >
                        <MapTileIconBox><IconPhasesMap c={mapState.phaseOverlay ? WERDER_GREEN_LIGHT : MAP_ICON_DIM} /></MapTileIconBox>
                        <MapTileLabel $active={mapState.phaseOverlay}>{phaseLabel}</MapTileLabel>
                        {mapState.phaseOverlay && <SyncCheckmark />}
                      </MapTile>
                      <MapTile
                        $active={mapState.waveStandalone}
                        onClick={() => trigger('C2VM.TLE', 'tle.setGwWaveStandalone', !mapState.waveStandalone)}
                        onMouseEnter={() => handleInfoHover(t('GWP_MAP_TT_Wave', 'Wave line along the group corridor — from the reference (0s) towards rising offsets, without the full traffic ribbons.'))}
                        onMouseLeave={handleInfoLeave}
                      >
                        <MapTileIconBox><IconWaveMap c={mapState.waveStandalone ? WERDER_GREEN_LIGHT : MAP_ICON_DIM} /></MapTileIconBox>
                        <MapTileLabel $active={mapState.waveStandalone}>{waveLabel}</MapTileLabel>
                        {waveBadge && <MapTileBadge $tone={waveBadge.tone}>{waveBadge.text}</MapTileBadge>}
                        {mapState.waveStandalone && <SyncCheckmark />}
                      </MapTile>
                      {/* Permanente Legende — sichtbar sobald Phase-Overlay ODER Wave aktiv */}
                      {(mapState.phaseOverlay || waveVisible) && (
                        <div style={{ marginTop: '6rem', padding: '0 4rem' }}>
                          {/* V443.49: Legende symmetrisch — Zeile 1: links/center/rechts, Zeile 2: links/rechts (Jens-Feedback) */}
                          <MapLegendRow>
                            <MapLegendItem><MapRingSwatch c={MAP_RING_SELECTED} />{t('GWP_MAP_LegendSelected', 'Selected')}</MapLegendItem>
                            <MapLegendItem style={{ justifyContent: 'center' }}><MapRingSwatch c={MAP_RING_REF} />{t('GWP_MAP_LegendRef', 'Reference')}</MapLegendItem>
                            <MapLegendItem style={{ justifyContent: 'flex-end', marginRight: 0 }}>
                              <MapRingSwatch c={allZeroOffset ? MAP_RING_SYNC : MAP_RING_MEMBER} />
                              {allZeroOffset ? t('GWP_MAP_LegendSync', '0s corridor') : t('GWP_MAP_LegendMember', 'Member')}
                            </MapLegendItem>
                          </MapLegendRow>
                          <MapLegendRow>
                            <MapLegendItem><MapLaneSwatch c={MAP_LANE_GREEN} />{t('GWP_MAP_LegendGreen', 'Sync phase active')}</MapLegendItem>
                            <MapLegendItem style={{ justifyContent: 'flex-end', marginRight: 0 }}><MapLaneSwatch c={MAP_LANE_OTHER} />{t('GWP_MAP_LegendOther', 'other phase')}</MapLegendItem>
                          </MapLegendRow>
                          {/* V443.49: Wellenrichtungs-Text ENTFERNT (Jens-Feedback: lebt im Info-Header).
                              0s-Korridor-Erkennung bleibt ueber allZeroOffset im Info-Header-Text. */}
                          {mapState.waveStandalone && mapState.waveState === 3 && (
                            <MapHint>{t('GWP_MAP_WaveNoneHint', 'No corridor of this group lies in the current map view — zoom closer to the intersections.')}</MapHint>
                          )}
                        </div>
                      )}
                    </div>
                  );
                })()}

                {/* Kreuzungs-Cards */}
                {currentGroup.intersections && currentGroup.intersections.map((intersection) => (
                  <div
                    key={intersection.entity}
                    style={m(S.dbCard, intersection.isSyncPhaseActive && S.dbCardActive)}
                  >
                    {/* Top Row: Icon + Index + Mini-Kacheln + Status Badges — V442.50, V442.73: offset-basierte Farbe */}
                    <div style={S.dbCardTop}>
                      <div
                        style={m(S.dbCardIndex,
                          allZeroOffset ? S.dbCardIndexSync
                          : intersection.offset === 0 && S.dbCardIndexRef
                        )}
                        onMouseEnter={() => handleInfoHover(
                          allZeroOffset
                            ? t('GWP_TT_IndexSync', 'All intersections form a definitive sync without offset — they switch simultaneously.')
                            : intersection.offset === 0
                              ? t('GWP_TT_IndexRef', 'This intersection has 0s offset and serves as a reference for the group.')
                              : t('GWP_TT_IndexNormal', 'This intersection has a time offset and synchronizes with a delay to the reference.')
                        )}
                        onMouseLeave={handleInfoLeave}
                      >
                        <SignIntersection style={{ width: '12rem', height: '12rem', marginRight: '4rem', flexShrink: 0 }} />
                        {`#${intersection.index}`}
                      </div>
                      <div style={S.dbCardInfoGrid}>
                        <InfoTile>
                          <div style={m(S.dbCardInfoLabel, { display: 'flex', flexDirection: 'row', alignItems: 'center' })}><PhasesIcon />{t("GWP_DB_Phases", "PHASES")}</div>
                          <div style={m(S.dbCardInfoValue, { fontSize: getValueFontSize(intersection.phaseCount) })}>
                            {intersection.phaseCount}
                          </div>
                        </InfoTile>
                        <InfoTile>
                          <div style={m(S.dbCardInfoLabel, { display: 'flex', flexDirection: 'row', alignItems: 'center' })}><CycleIcon />{t("GWP_DB_Cycle", "CYCLE")}</div>
                          <div style={m(S.dbCardInfoValue, { fontSize: getValueFontSize(intersection.cycleDuration + 's') })}>
                            {`${intersection.cycleDuration}s`}
                          </div>
                        </InfoTile>
                        {/* V442.65: REF-Kachel entfernt. V442.73: Index-Badge hat 3 Farben (gruen/orange/blau je Offset-Konstellation) */}
                      </div>
                      <div style={S.dbCardBadges}>
                        <div style={m(S.dbBadgeSync, !intersection.isSynced && S.dbBadgeSyncOff)}>
                          {intersection.isSynced ? t("GWP_DB_SyncOn", "SYNC") : t("GWP_DB_SyncOff", "OFF")}
                        </div>
                        <div style={m(S.dbBadgePhase, intersection.isSyncPhaseActive && S.dbBadgeGreen)}>
                          {intersection.isSyncPhaseActive
                            ? t("GWP_DB_Green", "GREEN")
                            : `P${intersection.currentPhase + 1}`}
                        </div>
                      </div>
                    </div>

                    {/* Progress Bar */}
                    <div style={S.dbProgressSection}>
                      <div style={S.dbProgressHeader}>
                        <span style={S.dbProgressLabel}>
                          {t("GWP_DB_PhaseXofY", "Phase {0} of {1}")
                            .replace("{0}", String(intersection.currentPhase + 1))
                            .replace("{1}", String(intersection.phaseCount))}
                        </span>
                        <span style={m(S.dbProgressValue, intersection.isSyncPhaseActive && S.dbProgressValueGreen)}>
                          {intersection.isSyncPhaseActive
                            ? t("GWP_DB_GreenWaveActive", "Green Wave active!")
                            : `${Math.round(intersection.progress)}%`}
                        </span>
                      </div>
                      <div style={m(S.dbProgressBar, { position: 'relative' as const })}>
                        <div
                          style={m(
                            S.dbProgressFill,
                            intersection.isSyncPhaseActive && S.dbProgressFillGreen,
                            { width: `${Math.min(100, Math.max(0, intersection.progress))}%` }
                          )}
                        />
                        {/* V421.00: Pulsierender Puffer wenn Phase auf Wechsel wartet */}
                        {intersection.isWaiting && !intersection.isSyncPhaseActive && (
                          <div style={S.dbProgressWaiting} />
                        )}
                      </div>
                      {/* V442.50: Phase-Dots — visueller Phasen-Indikator */}
                      <div style={S.dbPhaseDots}>
                        {Array.from({ length: intersection.phaseCount }, (_, i) => {
                          const phaseNum = i + 1; // 1-basiert
                          const syncPhaseNum = intersection.syncPhase + 1;
                          const isCurrent = intersection.currentPhase === i;
                          const isSyncPhase = phaseNum === syncPhaseNum;
                          return (
                            <div
                              key={i}
                              style={m(
                                S.dbPhaseDot,
                                isSyncPhase && !isCurrent && S.dbPhaseDotSync,
                                isSyncPhase && isCurrent && S.dbPhaseDotSyncActive,
                                !isSyncPhase && isCurrent && S.dbPhaseDotActive,
                                i === intersection.phaseCount - 1 && { marginRight: 0 }
                              )}
                            />
                          );
                        })}
                      </div>
                    </div>

                    {/* Stats — V442.50: Icons + OFFSET + SYNC PHASE */}
                    <div style={S.dbStats}>
                      <div style={m(S.dbStatItem, S.dbStatItemMargin)}>
                        <div style={S.dbStatIcon}><OffsetIcon /></div>
                        <div style={S.dbStatLabel}>{t("GWP_DB_Offset", "OFFSET")}</div>
                        <div style={S.dbStatValue}>{`${intersection.offset}s`}</div>
                      </div>
                      <div style={S.dbStatItem}>
                        <div style={S.dbStatIcon}><SyncIcon /></div>
                        <div style={S.dbStatLabel}>{t("GWP_DB_SyncPhase", "SYNC PHASE")}</div>
                        <div style={S.dbStatValue}>{`P${intersection.syncPhase + 1}`}</div>
                      </div>
                    </div>
                  </div>
                ))}

                {/* Summary — V442.50: Icon + Single-Node-Text (Cohtml Multi-Node-Falle vermeiden) */}
                <div style={S.dbSummary}>
                  <GreenWaveIcon size={18} />
                  <span style={{ marginLeft: '8rem' }}>{`${t("GWP_DB_BaseCycle", "Base Cycle")}:`}</span>
                  <span style={S.dbSummaryHighlight}>{`${currentGroup.baseCycleDuration}s`}</span>
                  <span>{`· ${t("GWP_DB_GreenWaveLabel", "Green Wave")}:`}</span>
                  <span style={S.dbSummaryHighlight}>
                    {`${currentGroup.intersections?.filter(i => i.isSyncPhaseActive).length || 0}/${currentGroup.intersections?.length || 0}`}
                  </span>
                </div>
              </>
            )}
          </>
        )}

        {/* V442.55: Scroll-Spacer — Cohtml ignoriert padding-bottom auf overflow:auto-Containern,
            letztes Dashboard-Element war deshalb am Panel-Ende abgeschnitten (Jens-Befund [1]) */}
        <div style={{ height: '32rem', flexShrink: 0 }} />
      </div>
    </div>
  );
}
