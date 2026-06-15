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

const OffsetSliderFill = styled.div<{ $percent: number }>`
  position: absolute;
  top: 0;
  left: 0;
  height: 100%;
  width: ${p => p.$percent}%;
  background: ${WERDER_GREEN};
`;

const OffsetSliderThumb = styled.div<{ $percent: number }>`
  position: absolute;
  top: -5rem;
  left: ${p => p.$percent}%;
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
  edgeCount?: number;
  totalLanes?: number;
  leftLanes?: number;
  straightLanes?: number;
  rightLanes?: number;
  pedestrianLanes?: number;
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

// V420.87: Info-Tile als Styled Component (für :last-child ohne Margin)
const InfoTile = styled.div<{ $isRef?: boolean }>`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  flex: 1 1 0%;
  min-width: 0;
  height: 28rem;
  padding: 0 8rem;
  margin-right: 6rem;
  background: ${p => p.$isRef ? 'rgba(255, 180, 0, 0.15)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${p => p.$isRef ? 'rgba(255, 180, 0, 0.4)' : BORDER};
  &:last-child {
    margin-right: 0;
  }
`;

// =============================================================================
// STYLE-OBJEKT (Cohtml-konform)
// =============================================================================

const S: Record<string, CSSProperties> = {
  // --- PANEL ---
  panel: {
    width: '420rem',
    maxHeight: '85vh',
    backgroundColor: 'var(--panelColorNormal)',
    backdropFilter: 'var(--panelBlur)',
    border: `1rem solid ${BORDER}`,
    borderLeft: `4rem solid ${WERDER_GREEN}`,
    color: TEXT_PRIMARY,
    fontSize: '12rem',
    display: 'flex',
    flexDirection: 'column',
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
    width: '32rem',
    height: '32rem',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    background: 'rgba(0, 0, 0, 0.25)',
    marginRight: '10rem',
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
  content: {
    padding: '16rem',
    paddingBottom: '32rem',
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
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
  nodeIdBadge: {
    position: 'absolute',
    top: '6rem',
    right: '8rem',
    fontSize: '9rem',
    color: TEXT_DIM,
    opacity: 0.7,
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
  dbLiveIndicator: {
    width: '10rem',
    height: '10rem',
    marginRight: '10rem',
    background: '#ffffff',
    boxShadow: '0 0 8rem rgba(255, 255, 255, 0.8)',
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
    alignItems: 'center',
    justifyContent: 'center',
    width: '42rem',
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
  // V420.86: dbStatIcon nicht mehr verwendet
  dbStatIcon: {
    width: '14rem',
    height: '14rem',
    marginBottom: '4rem',
    color: TEXT_DIM,
    flexShrink: 0,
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

const GreenWaveIcon = () => (
  <svg width="32" height="32" viewBox="0 0 100 100" fill="none">
    <path d="M10 50 Q25 30 40 50 T70 50 T100 50" stroke={WERDER_GREEN_LIGHT} strokeWidth="6" fill="none" strokeLinecap="round"/>
    <circle cx="25" cy="40" r="8" fill={WERDER_GREEN_LIGHT}/>
    <circle cx="55" cy="40" r="8" fill={WERDER_GREEN_LIGHT}/>
    <circle cx="85" cy="40" r="8" fill={WERDER_GREEN_LIGHT}/>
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

// =============================================================================
// BINDING
// =============================================================================

const mainPanel$ = bindValue<string>("C2VM.TLE", "GetMainPanel", "{}");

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

  const handleSelectGroup = useCallback((groupId: number) => {
    if (!syncSettings) return;
    const shouldSync = groupId > 0;
    call("C2VM.TLE", "CallUpdateSyncSettings", JSON.stringify({
      syncGroupId: groupId, useSyncedCycle: shouldSync,
      cycleOffsetSeconds: syncSettings.cycleOffsetSeconds, syncPhaseIndex: syncSettings.syncPhaseIndex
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
      cycleOffsetSeconds: syncSettings.cycleOffsetSeconds, syncPhaseIndex: syncSettings.syncPhaseIndex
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
      cycleOffsetSeconds: Math.round(newOffset), syncPhaseIndex: syncSettings.syncPhaseIndex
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

      {/* Info Banner */}
      <div style={S.infoBanner}>
        <Info style={S.infoBannerIcon} />
        <div style={S.infoBannerText}>
          {hoveredInfo || t("GWP_InfoBannerDefault", "Hover over elements for detailed descriptions.")}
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
                <div style={m(S.syncInfoItem, S.syncInfoItemAccent1, !isSyncing && S.syncInfoItemDisabled)}>
                  <Layers style={S.syncInfoIcon} />
                  <div style={m(S.syncInfoValue, { fontSize: isSyncing && currentGroup ? getGroupFontSize(currentGroup.groupName) : '14rem' })}>
                    {isSyncing && currentGroup ? currentGroup.groupName : '--'}
                  </div>
                  <div style={S.syncInfoLabel}>{t("GWP_Group", "Group")}</div>
                </div>
                <div style={m(S.syncInfoItem, S.syncInfoItemAccent2, !isSyncing && S.syncInfoItemDisabled)}>
                  <Clock style={S.syncInfoIcon} />
                  <div style={S.syncInfoValue}>
                    {isSyncing ? `${syncSettings.cycleOffsetSeconds}s` : '--'}
                  </div>
                  <div style={S.syncInfoLabel}>{t("GWP_Offset", "Offset")}</div>
                </div>
                <div style={m(S.syncInfoItem, S.syncInfoItemAccent3, !isSyncing && S.syncInfoItemDisabled, { marginRight: 0 })}>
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

              {/* Dropdown */}
              <div style={S.dropdownContainer}>
                <div
                  style={isDropdownOpen ? S.dropdownTriggerOpen : S.dropdownTrigger}
                  onClick={() => setIsDropdownOpen(!isDropdownOpen)}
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
                            <span style={S.groupCycleLabel}>{group.baseCycleDuration}s</span>
                          </div>
                        </DropdownItem>
                      ))}
                    </div>
                  </>
                )}
              </div>

              {/* Buttons */}
              <div style={S.buttonRow}>
                <div style={S.buttonRowItem}>
                  <ActionButton onClick={handleCreateGroup}>{t("GWP_NewGroup", "+ New Group")}</ActionButton>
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
                  <input
                    style={S.renameInput}
                    value={renameValue}
                    onChange={(e) => setRenameValue(e.target.value)}
                    onKeyDown={(e) => {
                      if (e.key === 'Enter') handleConfirmRename();
                      if (e.key === 'Escape') { setIsRenaming(false); setRenamingGroupId(null); }
                    }}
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
                      <div style={S.sliderValue}>{localOffsetValue !== null ? localOffsetValue : Math.min(syncSettings.cycleOffsetSeconds, maxOffset)}s</div>
                    </div>
                    <OffsetSliderTrack
                      ref={sliderTrackRef}
                      onMouseDown={handleSliderMouseDown}
                    >
                      <OffsetSliderFill $percent={maxOffset > 0 ? ((localOffsetValue !== null ? localOffsetValue : Math.min(syncSettings.cycleOffsetSeconds, maxOffset)) / maxOffset) * 100 : 0} />
                      <OffsetSliderThumb $percent={maxOffset > 0 ? ((localOffsetValue !== null ? localOffsetValue : Math.min(syncSettings.cycleOffsetSeconds, maxOffset)) / maxOffset) * 100 : 0} />
                    </OffsetSliderTrack>
                  </div>
                  {/* V420.78: Hint line under slider with cycle info */}
                  <div style={S.sliderHint}>
                    <span>{t("GWP_TimeDelayHint", "Seconds after reference (0)")}</span>
                    <span style={S.sliderHintCycle}>{t("OwnCycle", "Own Cycle")}: {syncSettings.totalCycleDuration}s</span>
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
              {t("GWP_NewGroup_Add", "Neue Gruppe")}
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
                              <input
                                style={S.renameInput}
                                value={renameValue}
                                onChange={(e) => setRenameValue(e.target.value)}
                                onKeyDown={(e) => {
                                  if (e.key === 'Enter') handleConfirmRename();
                                  if (e.key === 'Escape') { setIsRenaming(false); setRenamingGroupId(null); }
                                }}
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
                                  {group.baseCycleDuration}s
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
              /* Empty State: Gruppe ohne Kreuzungen */
              <>
                <div style={S.dbHeader}>
                  <div style={S.dbLiveIndicator} />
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
                {/* Header */}
                <div style={S.dbHeader}>
                  <div style={S.dbLiveIndicator} />
                  <div style={S.dbGroupName}>{currentGroup.groupName}</div>
                  <div style={S.dbHeaderBadges}>
                    <div style={S.dbHeaderBadge}>
                      <SignIntersection style={{ width: '12rem', height: '12rem', marginRight: '4rem' }} />
                      {currentGroup.intersectionCount}
                    </div>
                    <div style={S.dbHeaderBadge}>
                      <Clock style={{ width: '12rem', height: '12rem', marginRight: '4rem' }} />
                      {currentGroup.baseCycleDuration}s
                    </div>
                  </div>
                </div>

                {/* Kreuzungs-Cards */}
                {currentGroup.intersections && currentGroup.intersections.map((intersection) => (
                  <div
                    key={intersection.entity}
                    style={m(S.dbCard, intersection.isSyncPhaseActive && S.dbCardActive)}
                  >
                    {/* Top Row: Index + Mini-Kacheln + Status Badges — V420.86 */}
                    <div style={S.dbCardTop}>
                      <div style={m(S.dbCardIndex, intersection.isReference && S.dbCardIndexRef)}>
                        #{intersection.index}
                      </div>
                      <div style={S.dbCardInfoGrid}>
                        <InfoTile>
                          <div style={S.dbCardInfoLabel}>{t("GWP_DB_Phases", "PHASES")}</div>
                          <div style={m(S.dbCardInfoValue, { fontSize: getValueFontSize(intersection.phaseCount) })}>
                            {intersection.phaseCount}
                          </div>
                        </InfoTile>
                        <InfoTile>
                          <div style={S.dbCardInfoLabel}>{t("GWP_DB_Cycle", "CYCLE")}</div>
                          <div style={m(S.dbCardInfoValue, { fontSize: getValueFontSize(intersection.cycleDuration + 's') })}>
                            {intersection.cycleDuration}s
                          </div>
                        </InfoTile>
                        {intersection.isReference && (
                          <InfoTile $isRef>
                            <div style={m(S.dbCardInfoValue, { fontSize: '11rem', width: '100%', textAlign: 'center' })}>
                              {t("GWP_DB_Ref", "REF")}
                            </div>
                          </InfoTile>
                        )}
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
                    </div>

                    {/* Stats — V420.86: Nur OFFSET + ZYKLUS, inline Layout */}
                    <div style={S.dbStats}>
                      <div style={m(S.dbStatItem, S.dbStatItemMargin)}>
                        <div style={S.dbStatLabel}>{t("GWP_DB_Offset", "OFFSET")}</div>
                        <div style={S.dbStatValue}>{intersection.offset}s</div>
                      </div>
                      <div style={S.dbStatItem}>
                        <div style={S.dbStatLabel}>{t("GWP_DB_Cycle", "CYCLE")}</div>
                        <div style={S.dbStatValue}>{intersection.cycleDuration}s</div>
                      </div>
                    </div>
                  </div>
                ))}

                {/* Summary */}
                <div style={S.dbSummary}>
                  {t("GWP_DB_BaseCycle", "Base Cycle")}:
                  <span style={S.dbSummaryHighlight}>{currentGroup.baseCycleDuration}s</span>
                  · {t("GWP_DB_GreenWaveLabel", "Green Wave")}:
                  <span style={S.dbSummaryHighlight}>
                    {currentGroup.intersections?.filter(i => i.isSyncPhaseActive).length || 0}/{currentGroup.intersections?.length || 0}
                  </span>
                </div>
              </>
            )}
          </>
        )}

      </div>
    </div>
  );
}
