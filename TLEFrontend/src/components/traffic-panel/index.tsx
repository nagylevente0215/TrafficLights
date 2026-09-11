/**
 * TrafficPanel.tsx - V420.0
 *
 * Ampelsteuerungs-Panel im Depot Zones Stil.
 * Tab 1: Uebersicht (Stats, Flow, Options, Buttons)
 * Tab 2: Phasen (Platzhalter fuer V420.1)
 *
 * CS2-UI Regeln: kein calc(), nur rem, keine Emojis, kein gap, kein border-radius
 */
import React, { useContext, useState, useEffect, useCallback, useRef, useMemo, CSSProperties } from 'react';
import styled from 'styled-components';
import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import { engineCall } from '@/engine';
import { bindValue, useValue, trigger, call } from 'cs2/api';
import Tooltip from '@/components/common/tooltip';

import Info from '@/components/common/icons/info';
import Signpost from '@/components/common/icons/signpost';
import SignIntersection from '@/components/common/icons/sign-intersection';
import Clock from '@/components/common/icons/clock';
import HumanMale from '@/components/common/icons/human-male';
import Car from '@/components/common/icons/car';
import Tune from '@/components/common/icons/tune';
import ChevronDown from '@/components/common/icons/chevron-down';
import ChevronUp from '@/components/common/icons/chevron-up';
import Delete from '@/components/common/icons/delete';
import LinkVariant from '@/components/common/icons/link-variant';
import LinkVariantOff from '@/components/common/icons/link-variant-off';
// V420.33: Separates Timer-Binding (1x/Sek) — unabhängig vom langsamen Stats-Binding
const phaseTimer$ = bindValue<string>("C2VM.TLE", "GetPhaseTimer", "{}");
// V442.72: DynPhase — mainPanel-Binding fuer dynamicPhaseMode (statt Legacy-Import)
const mainPanelDynPhase$ = bindValue<string>("C2VM.TLE", "GetMainPanel", "{}");

// V426.02: Per-intersection chart smoothing preference (session-persistent)
const perIntersectionSmoothing = new Map<number, boolean>();
let lastSessionCounter = -1;

// V420.33: Timer-Daten Interface
interface PhaseTimerData {
  phaseTimer: number;
  currentPhaseIndex: number;
  phaseCount: number;
  phaseTimers: number[] | null;
}

// =============================================================================
// COLORS
// =============================================================================

const WERDER_GREEN = 'rgba(30, 144, 83, 1)';
const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const WERDER_GREEN_GLOW = 'rgba(100, 210, 140, 0.35)';  // V420.35: Für Live-Dot Glow
// WERDER_GREEN_DARK reserved for V420.1

const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.5)';
const TEXT_DIM = 'rgba(255, 255, 255, 0.35)';
const BORDER = 'rgba(255, 255, 255, 0.08)';

// V442.96: Status-Dot-Puls der Selbstjustierungs-Kachel — bewährtes Muster aus
// transit-operations (V400.22: "COHTML supports @keyframes but we keep it simple
// for performance"); eigener Style-Block mit eigener ID, damit die Injektion nicht
// von der Modul-Ladereihenfolge anderer Panels abhängt.
const dynPhasePulseKeyframes = `
  @keyframes tteDynPhasePulse {
    0%, 100% { opacity: 0.55; }
    50% { opacity: 1; }
  }
`;
if (typeof document !== 'undefined') {
  const styleId = 'tte-dynphase-keyframes';
  if (!document.getElementById(styleId)) {
    const style = document.createElement('style');
    style.id = styleId;
    style.textContent = dynPhasePulseKeyframes;
    document.head.appendChild(style);
  }
}
const BG_DARK = 'rgba(0, 0, 0, 0.15)';
const CLOSE_HOVER = 'rgba(239, 68, 68, 0.25)';

// V420.7: Farben aus Individualverkehr Tab fuer Konsistenz
const ACCENT_BLUE = '#4a9eff';    // IV_COLORS.pkw — Fahrzeuge
const ACCENT_ORANGE = '#ff9f43';  // IV_COLORS.lkw — Wege/Zufahrten
const ACCENT_PURPLE = '#6c5ce7';  // IV_COLORS.service — Infrastruktur

// V420.9: Flow Stats Akzentfarbe (dezentes Werder Green)
const FLOW_ACCENT = 'rgba(50, 180, 110, 0.6)';

const FLOW_LOW = 'rgba(80, 220, 120, 1)';
const FLOW_MEDIUM = 'rgba(255, 200, 60, 1)';
const FLOW_HIGH = 'rgba(255, 80, 80, 1)';

// =============================================================================
// STYLED COMPONENTS (nur fuer :hover / dynamische Props)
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
    background: ${CLOSE_HOVER};
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

const TabButton = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  padding: 10rem 0;
  text-align: center;
  font-size: 11rem;
  font-weight: 600;
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  cursor: pointer;
  color: ${p => p.$active ? WERDER_GREEN_LIGHT : TEXT_SECONDARY};
  border-bottom: ${p => p.$active ? `2rem solid ${WERDER_GREEN_LIGHT}` : '2rem solid transparent'};
  background: ${p => p.$active ? 'rgba(30, 144, 83, 0.1)' : 'transparent'};
  &:hover {
    color: ${p => p.$active ? WERDER_GREEN_LIGHT : TEXT_PRIMARY};
    background: ${p => p.$active ? 'rgba(30, 144, 83, 0.1)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const StatBox = styled.div<{ $accentColor?: string }>`
  flex: 1 1 0%;
  min-width: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 6rem 4rem 5rem 4rem;
  background: rgba(0, 0, 0, 0.2);
  border: 1rem solid ${BORDER};
  border-top: 3rem solid ${p => p.$accentColor || BORDER};
  margin-right: 6rem;
  position: relative;
  transition: background 0.15s ease, border-color 0.15s ease;
  &:last-child { margin-right: 0; }
  &:hover {
    background: rgba(0, 0, 0, 0.3);
    border-color: rgba(255, 255, 255, 0.2);
    border-top-color: ${p => p.$accentColor || 'rgba(255, 255, 255, 0.2)'};
  }
`;


const OptionTile = styled.div<{ $isActive: boolean; $disabled?: boolean }>`
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  width: 80rem;
  height: 65rem;
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  margin: 0 4rem 6rem 4rem;
  position: relative;
  background: ${p => p.$isActive
    ? 'rgba(30, 144, 83, 0.2)'
    : 'rgba(255, 255, 255, 0.05)'};
  border: 2rem solid ${p => p.$isActive
    ? 'rgba(30, 144, 83, 0.6)'
    : 'rgba(255, 255, 255, 0.12)'};
  transition: background 0.15s ease, border-color 0.15s ease;
  &:hover {
    background: ${p => p.$isActive
      ? 'rgba(30, 144, 83, 0.3)'
      : 'rgba(255, 255, 255, 0.1)'};
  }
  opacity: ${p => p.$disabled ? 0.4 : 1};
`;

const GWButton = styled.div<{ $disabled?: boolean }>`
  position: relative;  /* V420.53: Für TooltipInfoIcon */
  width: 100%;
  padding: 10rem 12rem;
  text-align: center;
  font-weight: 600;
  font-size: 12rem;
  letter-spacing: 0.5rem;
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.5 : 1};
  color: ${p => p.$disabled ? TEXT_DIM : 'rgba(255, 255, 255, 1)'};
  background: ${p => p.$disabled ? 'rgba(50, 60, 70, 0.7)' : WERDER_GREEN};
  border: 2rem solid ${p => p.$disabled ? 'rgba(100, 110, 120, 0.4)' : 'rgba(60, 200, 120, 0.9)'};
  margin-bottom: 6rem;
  &:hover {
    background: ${p => p.$disabled ? 'rgba(50, 60, 70, 0.7)' : 'rgba(40, 170, 95, 0.95)'};
    border-color: ${p => p.$disabled ? 'rgba(100, 110, 120, 0.4)' : 'rgba(100, 230, 150, 1)'};
  }
`;

const SaveButton = styled.div`
  padding: 12rem 14rem;
  text-align: center;
  font-weight: 600;
  font-size: 13rem;
  letter-spacing: 0.5rem;
  cursor: pointer;
  color: ${TEXT_PRIMARY};
  background: rgba(0, 0, 0, 0.25);
  border: 1rem solid ${BORDER};
  &:hover {
    background: rgba(0, 0, 0, 0.35);
    border-color: rgba(255, 255, 255, 0.2);
  }
`;

const FlowIndicator = styled.div<{ $status: string }>`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 8rem 12rem;
  margin-top: 8rem;
  font-size: 12rem;
  font-weight: 600;
  background: ${p => {
    switch (p.$status) {
      case 'high': return 'rgba(200, 60, 60, 0.35)';
      case 'medium': return 'rgba(200, 160, 40, 0.35)';
      default: return 'rgba(60, 160, 80, 0.35)';
    }
  }};
  border: 2rem solid ${p => {
    switch (p.$status) {
      case 'high': return 'rgba(255, 100, 100, 0.6)';
      case 'medium': return 'rgba(255, 200, 80, 0.6)';
      default: return 'rgba(100, 220, 130, 0.6)';
    }
  }};
  color: ${p => {
    switch (p.$status) {
      case 'high': return 'rgba(255, 140, 140, 1)';
      case 'medium': return 'rgba(255, 230, 120, 1)';
      default: return 'rgba(140, 240, 160, 1)';
    }
  }};
`;

const FlowStatBox = styled.div<{ $disabled?: boolean; $position?: 'first' | 'middle' | 'last' }>`
  position: relative;  /* V420.49: Für absolut positioniertes Info-Icon */
  flex: 1 1 0%;
  min-width: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 8rem 4rem;
  background: ${p => p.$disabled ? 'rgba(0, 0, 0, 0.15)' : 'rgba(0, 0, 0, 0.2)'};
  margin-right: 0;
  opacity: ${p => p.$disabled ? 0.4 : 1};
  border-top: 2rem solid ${FLOW_ACCENT};
  border-bottom: 2rem solid ${FLOW_ACCENT};
  border-left: ${p => p.$position === 'first' ? `2rem solid ${FLOW_ACCENT}` : `1rem solid rgba(255, 255, 255, 0.05)`};
  border-right: ${p => p.$position === 'last' ? `2rem solid ${FLOW_ACCENT}` : `1rem solid rgba(255, 255, 255, 0.05)`};
`;

const OptionsGrid = styled.div`
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
`;

// V420.19: Phase Editor Styled Components
const PhaseCard = styled.div<{ $isActive: boolean; $isEditing: boolean }>`
  position: relative;
  padding: 10rem 12rem;
  background: ${p => p.$isEditing
    ? 'rgba(30, 144, 83, 0.15)'
    : p.$isActive
      ? 'rgba(80, 160, 220, 0.12)'
      : 'rgba(0, 0, 0, 0.15)'};
  border: 2rem solid ${p => p.$isEditing
    ? 'rgba(30, 144, 83, 0.5)'
    : p.$isActive
      ? 'rgba(80, 160, 220, 0.4)'
      : BORDER};
  /* V443.15: border-left ENTFERNT (V442.55 Konventionsfehler: farbige Seitenraender sind
     das bekannteste AI-UI-Muster und in TTE verboten). Zustandsfarbe wandert ins C4-Nummern-Badge
     im PhaseHeader — sichtbar auch bei zugeklappter Karte, zentriert statt am Rand. */
  margin-bottom: 8rem;
  cursor: pointer;
  &:hover {
    background: ${p => p.$isEditing
      ? 'rgba(30, 144, 83, 0.2)'
      : p.$isActive
        ? 'rgba(80, 160, 220, 0.18)'
        : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const PhaseHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
`;

// V443.15 C3: Timer-Badge mit fester Breite (kein Breiten-Zappeln mehr bei
// wechselnden Sekundenwerten) + Stoppuhr-SVG. Monospace fuer stabile Ziffern.
// V443.16 [1b]: Icon LINKS fixiert (flexShrink:0), Text RECHTS (marginLeft:auto).
// V443.19: space-between — Icon links, Zeiten rechts. Ersetzt flex-start + marginLeft:auto
// (Cohtml ignorierte das auto-Margin, beides klebte links; Jens-Befund [3]).
const TimerBadge = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: space-between;
  width: 96rem;
  padding: 4rem 8rem;
  background: rgba(0, 0, 0, 0.25);
  font-size: 10.5rem;
  font-family: monospace;
  color: ${TEXT_SECONDARY};
  font-weight: 500;
  white-space: nowrap;
  flex-shrink: 0;
`;

const TimerBadgeActive = styled(TimerBadge)`
  background: rgba(80, 160, 220, 0.2);
  color: rgba(180, 220, 255, 1);
`;

// V442.87: DynPhase-Trend als eigenstaendiger WERT-Chip zwischen Phasen-Titel und
// Timer-Badge (ersetzt den V442.76-SVG-Pfeil IM Badge — der weitete die Badges und
// machte die Kacheln asymmetrisch, Zessons-Befund). PhaseTitle traegt flex:1, der
// Chip sitzt daher fix links neben dem Badge; alle Badges bleiben identisch breit
// und rechtsbuendig. Zeigt den WERT der letzten Anpassung ("+25s"/"-8s") in
// Trend-Farbe — informativer als eine reine Richtung, ein Text-Node (Cohtml-Regel).
const TrendChip = styled.div<{ $up: boolean }>`
  flex-shrink: 0;
  margin-right: 6rem;
  font-size: 9.5rem;
  font-weight: 600;
  white-space: nowrap;
  color: ${p => p.$up ? 'rgba(120, 230, 170, 0.9)' : 'rgba(245, 158, 11, 0.9)'};
`;

const PhaseActions = styled.div`
  display: flex;
  align-items: center;
  margin-top: 8rem;
  padding-top: 8rem;
  border-top: 1rem solid ${BORDER};
`;

const ActionButton = styled.div<{ $danger?: boolean; $disabled?: boolean }>`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: ${p => p.$disabled ? 'default' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.3 : 1};
  pointer-events: ${p => p.$disabled ? 'none' : 'auto'};
  margin-right: 6rem;
  background: ${p => p.$danger ? 'rgba(200, 60, 60, 0.15)' : 'rgba(255, 255, 255, 0.05)'};
  border: 1rem solid ${p => p.$danger ? 'rgba(200, 60, 60, 0.3)' : BORDER};
  color: ${p => p.$danger ? 'rgba(255, 120, 120, 1)' : TEXT_SECONDARY};
  &:hover {
    background: ${p => p.$danger ? 'rgba(200, 60, 60, 0.25)' : 'rgba(255, 255, 255, 0.1)'};
    color: white;
  }
`;

const AddPhaseButton = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 10rem;
  background: rgba(30, 144, 83, 0.15);
  border: 2rem solid rgba(30, 144, 83, 0.4);
  color: ${WERDER_GREEN_LIGHT};
  font-size: 12rem;
  font-weight: 600;
  cursor: pointer;
  margin-top: 4rem;
  &:hover {
    background: rgba(30, 144, 83, 0.25);
    border-color: rgba(30, 144, 83, 0.6);
  }
`;

// V420.27: Copy/Paste Toolbar
const PhaseToolbar = styled.div`
  display: flex;
  align-items: center;
  padding: 8rem;
  margin-bottom: 8rem;
  background: rgba(0, 0, 0, 0.15);
  border: 1rem solid ${BORDER};
`;

const ToolbarDivider = styled.div`
  height: 1rem;
  background: ${BORDER};
  margin-top: 4rem;
  margin-bottom: 4rem;
`;

// V443.19 (F7): Hover ergaenzt
const ToolbarCheckbox = styled.div<{ $checked: boolean; $indeterminate?: boolean }>`
  width: 18rem;
  height: 18rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  background: ${p => p.$checked ? 'rgba(80, 160, 220, 0.4)' : 'transparent'};
  border: 2rem solid ${p => p.$checked || p.$indeterminate ? 'rgba(80, 170, 220, 0.8)' : 'rgba(255, 255, 255, 0.5)'};
  margin-right: 8rem;
  &:hover {
    border-color: rgba(80, 170, 220, 1);
    background: ${p => p.$checked ? 'rgba(80, 160, 220, 0.5)' : 'rgba(80, 160, 220, 0.12)'};
  }
`;

const ToolbarLabel = styled.div`
  color: ${TEXT_SECONDARY};
  font-size: 11rem;
  flex: 1 1 0%;
  min-width: 0;
`;

const ToolbarSeparator = styled.div`
  width: 1rem;
  height: 20rem;
  background: ${BORDER};
  margin-left: 8rem;
  margin-right: 8rem;
`;

const ToolbarButton = styled.div<{ $disabled?: boolean; $danger?: boolean }>`
  width: 28rem;
  height: 28rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: ${p => p.$disabled ? 'default' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.35 : 1};
  pointer-events: ${p => p.$disabled ? 'none' : 'auto'};
  margin-right: 6rem;
  background: ${p => p.$danger ? 'rgba(200, 60, 60, 0.15)' : 'rgba(255, 255, 255, 0.08)'};
  border: 1rem solid ${p => p.$danger ? 'rgba(200, 60, 60, 0.3)' : BORDER};
  color: ${p => p.$danger ? 'rgba(255, 120, 120, 1)' : TEXT_SECONDARY};
  &:hover {
    background: ${p => p.$danger ? 'rgba(200, 60, 60, 0.25)' : 'rgba(255, 255, 255, 0.15)'};
    color: white;
  }
  &:last-child { margin-right: 0; }
`;

const ClipboardBadge = styled.div`
  background: rgba(80, 160, 220, 0.3);
  color: ${TEXT_PRIMARY};
  padding: 2rem 8rem;
  font-size: 10rem;
  margin-left: 8rem;
  white-space: nowrap;
`;

// V443.19 (F3): Hover ergaenzt
const PhaseCheckbox = styled.div<{ $checked: boolean }>`
  width: 16rem;
  height: 16rem;
  display: flex;
  flex-direction: row;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  flex-shrink: 0;
  background: ${p => p.$checked ? 'rgba(80, 160, 220, 0.4)' : 'transparent'};
  border: 2rem solid ${p => p.$checked ? 'rgba(80, 170, 220, 0.8)' : 'rgba(255, 255, 255, 0.4)'};
  margin-right: 8rem;
  &:hover {
    border-color: rgba(80, 170, 220, 1);
    background: ${p => p.$checked ? 'rgba(80, 160, 220, 0.5)' : 'rgba(80, 160, 220, 0.12)'};
  }
`;

// V443.15: PhaseTitle ENTFERNT — durch C4-Nummern-Badge ersetzt (sprachneutral, Zustandsfarbe).


const BulkDeleteOverlay = styled.div`
  position: absolute;
  top: 0;
  left: 0;
  right: 0;
  bottom: 0;
  background: rgba(0, 0, 0, 0.6);
  display: flex;
  align-items: center;
  justify-content: center;
  z-index: 9999;
`;

// V421.22: Bessere visuelle Abgrenzung mit Warning-Akzent
const BulkDeleteDialog = styled.div`
  background: rgba(25, 30, 40, 0.98);
  border: 2rem solid rgba(255, 255, 255, 0.12);
  border-top: 3rem solid rgba(220, 160, 60, 0.9);
  padding: 20rem;
  min-width: 300rem;
  max-width: 360rem;
  box-shadow: 0 8rem 32rem rgba(0, 0, 0, 0.5);
`;

// V421.22: Größer, Warning-Akzent-Farbe
const BulkDeleteTitle = styled.div`
  color: rgba(255, 200, 100, 1);
  font-size: 15rem;
  font-weight: 600;
  margin-bottom: 14rem;
  display: flex;
  align-items: center;
`;

const BulkDeleteMessage = styled.div`
  color: ${TEXT_SECONDARY};
  font-size: 12rem;
  margin-bottom: 16rem;
  line-height: 1.4;
`;

const BulkDeleteButtons = styled.div`
  display: flex;
  justify-content: flex-end;
`;

// V421.22: Deutlichere Buttons mit besserem Kontrast
const BulkDeleteBtn = styled.div<{ $danger?: boolean }>`
  padding: 10rem 20rem;
  font-size: 12rem;
  font-weight: 500;
  cursor: pointer;
  margin-left: 10rem;
  background: ${p => p.$danger ? 'rgba(200, 60, 60, 0.85)' : 'rgba(80, 90, 100, 0.6)'};
  border: 2rem solid ${p => p.$danger ? 'rgba(220, 80, 80, 0.9)' : 'rgba(255, 255, 255, 0.15)'};
  color: ${TEXT_PRIMARY};
  &:hover {
    background: ${p => p.$danger ? 'rgba(220, 70, 70, 1)' : 'rgba(100, 110, 120, 0.8)'};
  }
`;

// V420.27: Icons
const CopyIcon = () => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
    <rect x="9" y="9" width="12" height="12" />
    <path d="M5 15V4h10" />
  </svg>
);

const PasteIcon = () => (
  <svg width="16" height="16" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2">
    <rect x="5" y="4" width="14" height="18" />
    <rect x="8" y="2" width="8" height="4" />
  </svg>
);

const CheckmarkIcon = () => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill="rgba(80, 170, 220, 1)">
    <path d="M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41L9 16.17z"/>
  </svg>
);

const MinusIcon = () => (
  <svg width="12" height="12" viewBox="0 0 24 24" fill="rgba(80, 170, 220, 1)">
    <path d="M19 13H5v-2h14v2z"/>
  </svg>
);

// V421.22: Warning-Farbe (Orange/Gelb) für bessere Sichtbarkeit
const WarningIcon = () => (
  <svg width="22" height="22" viewBox="0 0 24 24" fill="none" stroke="rgba(220, 160, 60, 1)" strokeWidth="2">
    <path d="M12 3L2 20h20L12 3z" />
    <line x1="12" y1="10" x2="12" y2="14" />
    <circle cx="12" cy="17" r="1" fill="rgba(220, 160, 60, 1)" />
  </svg>
);

// V420.27.12: Icons fuer PhaseStatsRow
const ClockIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="rgba(255, 255, 255, 0.35)" strokeWidth="2">
    <circle cx="12" cy="12" r="10" />
    <path d="M12 6v6l4 2" />
  </svg>
);

const LayersIcon = () => (
  <svg width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="rgba(255, 255, 255, 0.35)" strokeWidth="2">
    <path d="M12 2L2 7l10 5 10-5-10-5z" />
    <path d="M2 17l10 5 10-5" />
    <path d="M2 12l10 5 10-5" />
  </svg>
);

// V420.37: Info-Icon für Grüne Welle Hinweis (Ketten-Symbol = verlinkt)
// V443.15 B: Einheitliches GW-Icon (Welle + 3 Punkte auf den Nulldurchgaengen =
// Kreuzungen die die Welle synchron passiert). Ersetzt das alte Ketten-Glied-Motiv
// und vereinheitlicht mit den GW-Icons in GreenWavePanel/flow-rivers/transit-ops.
const GreenWaveInfoIcon = ({ size = 16, color = 'rgba(255, 255, 255, 0.9)' }: { size?: number; color?: string }) => (
  <svg width={size} height={size} viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
    <path d="M2 9 C 4.4 4.4, 6.6 4.4, 9 9 C 11.4 13.6, 13.6 13.6, 16 9"
      stroke={color} strokeWidth="1.5" strokeLinecap="round" fill="none" />
    <circle cx="2" cy="9" r="1.5" fill={color} />
    <circle cx="9" cy="9" r="1.5" fill={color} />
    <circle cx="16" cy="9" r="1.5" fill={color} />
  </svg>
);

// V443.15 C2: PhaseStats/Stat/Divider/Value/Label ENTFERNT, durch Chip-Reihe ersetzt.
// V443.32: DynPhase-Diagnose-Reihe (Rate/Demand/Change) ebenfalls entfernt.

const NoPhaseHint = styled.div`
  padding: 20rem;
  text-align: center;
  color: ${TEXT_DIM};
  font-size: 11rem;
`;

const LaneAssignmentHint = styled.div`
  padding: 10rem 12rem;
  background: rgba(30, 144, 83, 0.1);
  border: 1rem solid rgba(30, 144, 83, 0.3);
  color: ${WERDER_GREEN_LIGHT};
  font-size: 11rem;
  margin-bottom: 12rem;
  display: flex;
  align-items: center;
`;

const DeleteConfirmRow = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(220, 80, 80, 0.12);
  border: 1rem solid rgba(220, 80, 80, 0.3);
  padding: 8rem 12rem;
  margin-top: 8rem;
`;

const DeleteConfirmText = styled.span`
  font-size: 11rem;
  color: rgba(255, 255, 255, 0.9);
  margin-right: 12rem;
`;

const DeleteConfirmButton = styled.div<{ $danger?: boolean }>`
  padding: 6rem 12rem;
  font-size: 11rem;
  cursor: pointer;
  background: ${p => p.$danger
    ? 'rgba(220, 80, 80, 0.8)'
    : 'rgba(255, 255, 255, 0.15)'};
  color: white;
  font-weight: 500;
  margin-left: 6rem;
  &:hover {
    background: ${p => p.$danger
      ? 'rgba(220, 80, 80, 1)'
      : 'rgba(255, 255, 255, 0.25)'};
  }
`;

// =============================================================================
// V420.24: PHASE CONTROLS (Slider + Checkbox)
// =============================================================================

const PhaseControlsSection = styled.div`
  margin-top: 12rem;
  padding-top: 12rem;
  border-top: 1rem solid ${BORDER};
`;

const PhaseControlsTitle = styled.div`
  font-size: 9rem;
  font-weight: 600;
  color: ${TEXT_SECONDARY};
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  margin-bottom: 10rem;
`;

// V443.15: PhaseCheckboxRow/Box/Check/Label ENTFERNT — die Priority-Optionen sind
// jetzt 3 Radio-Kacheln mit SVG-Icons (C1, Semantik-Fix: Radio statt Checkbox).

const PhaseSliderRow = styled.div`
  padding: 8rem 0;
`;

const PhaseSliderHeader = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  margin-bottom: 6rem;
`;

const PhaseSliderLabelRow = styled.div`
  display: flex;
  flex-direction: row;
  align-items: center;
`;

const PhaseSliderLabel = styled.div`
  font-size: 10rem;
  color: ${TEXT_SECONDARY};
`;

const PhaseSliderValue = styled.div`
  font-size: 11rem;
  font-weight: 600;
  color: ${TEXT_PRIMARY};
  white-space: nowrap;
  text-align: right;
  cursor: pointer;
  padding: 2rem 4rem;
  margin: -2rem -4rem;
  &:hover {
    background: rgba(255, 255, 255, 0.1);
  }
`;

// V443.16: Lock toggle with hover effect
const PhaseLockToggle = styled.div<{ $locked: boolean }>`
  width: 20rem;
  height: 20rem;
  display: flex;
  align-items: center;
  justify-content: center;
  cursor: pointer;
  flex-shrink: 0;
  margin-right: 6rem;
  background: ${p => p.$locked ? 'rgba(245, 158, 11, 0.12)' : 'rgba(255, 255, 255, 0.04)'};
  border: 1rem solid ${p => p.$locked ? 'rgba(245, 158, 11, 0.35)' : 'rgba(255, 255, 255, 0.10)'};
  &:hover {
    background: ${p => p.$locked ? 'rgba(245, 158, 11, 0.22)' : 'rgba(255, 255, 255, 0.10)'};
    border-color: ${p => p.$locked ? 'rgba(245, 158, 11, 0.55)' : 'rgba(255, 255, 255, 0.25)'};
  }
`;

// V443.19: Priority radio tile — visuell aufgewertet (Jens-Befund [2b]: "matschig").
// Groesseres Padding, kraeftigerer aktiver Zustand, deutlicherer Inaktiv-Rahmen.
const PrioRadioTile = styled.div<{ $active: boolean }>`
  flex: 1 1 0%;
  display: flex;
  align-items: center;
  justify-content: center;
  padding: 8rem 6rem;
  cursor: pointer;
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.20)' : 'rgba(0, 0, 0, 0.18)'};
  border: 1rem solid ${p => p.$active ? 'rgba(50, 180, 110, 0.55)' : 'rgba(255, 255, 255, 0.12)'};
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.30)' : 'rgba(255, 255, 255, 0.10)'};
    border-color: ${p => p.$active ? 'rgba(50, 180, 110, 0.7)' : 'rgba(255, 255, 255, 0.25)'};
  }
`;

// V421.04: Input für numerische Eingabe (Cohtml-safe: kein :focus)
const PhaseSliderInput = styled.input`
  font-size: 11rem;
  font-weight: 600;
  color: ${TEXT_PRIMARY};
  background: rgba(0, 0, 0, 0.3);
  border: 1rem solid ${WERDER_GREEN_LIGHT};
  padding: 2rem 4rem;
  width: 50rem;
  text-align: right;
  outline: none;
`;

const PhaseSliderTrack = styled.div`
  height: 6rem;
  background: rgba(255, 255, 255, 0.15);
  position: relative;
  cursor: pointer;
`;

// V443.34 (M2): $percent aus styled-props entfernt (CSS-Leak-Bugklasse V443.19 P1/P2).
// Dynamische Position als inline-style, statische Eigenschaften als CSS-Klasse (1 Klasse statt ~500).
const PhaseSliderFill = styled.div`
  position: absolute;
  top: 0;
  left: 0;
  height: 100%;
  background: ${WERDER_GREEN};
`;

const PhaseSliderThumb = styled.div`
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

const PatternTile = styled.div<{ $isActive: boolean }>`
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 8rem 6rem;
  height: 50rem;
  cursor: pointer;
  margin-right: 8rem;
  margin-bottom: 8rem;
  position: relative;
  background: ${p => p.$isActive
    ? 'rgba(30, 144, 83, 0.25)'
    : 'rgba(255, 255, 255, 0.05)'};
  border: 2rem solid ${p => p.$isActive
    ? 'rgba(30, 144, 83, 0.7)'
    : 'rgba(255, 255, 255, 0.15)'};
  transition: background 0.15s ease, border-color 0.15s ease;
  &:hover {
    background: ${p => p.$isActive
      ? 'rgba(30, 144, 83, 0.35)'
      : 'rgba(255, 255, 255, 0.12)'};
    border-color: ${p => p.$isActive
      ? 'rgba(30, 144, 83, 0.9)'
      : 'rgba(255, 255, 255, 0.3)'};
  }
`;

// =============================================================================
// V442.72: DYNPHASE — Styled Components (Flow-Rivers-Konvention, eckig, Werder-Gruen)
// =============================================================================

// V443.19 (F1): Hover ergaenzt — Vorbilder FlowRivers MasterCard + depot FeatureCard
const DynPhaseMasterCard = styled.div<{ $active: boolean; $disabled: boolean }>`
  display: flex;
  flex-direction: column;
  padding: 12rem 14rem;
  background: ${p => p.$disabled
    ? 'rgba(0, 0, 0, 0.15)'
    : p.$active ? 'rgba(50, 180, 110, 0.12)' : 'rgba(0, 0, 0, 0.2)'};
  border: 1rem solid ${p => p.$active && !p.$disabled ? 'rgba(50, 180, 110, 0.3)' : BORDER};
  margin-bottom: 10rem;
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.5 : 1};
  transition: background 0.15s, border-color 0.15s;
  &:hover {
    background: ${p => p.$disabled
      ? 'rgba(0, 0, 0, 0.15)'
      : p.$active ? 'rgba(50, 180, 110, 0.18)' : 'rgba(255, 255, 255, 0.06)'};
    border-color: ${p => p.$disabled ? BORDER
      : p.$active ? 'rgba(50, 180, 110, 0.45)' : 'rgba(255, 255, 255, 0.2)'};
  }
`;

// V443.19 (F2): Transitions ergaenzt — Knob GLEITET jetzt wie alle anderen Toggles
// (FlowRivers MasterToggle, depot FeatureToggle, ToolToggle, IOChartToggle)
const DynPhaseToggleTrack = styled.div<{ $active: boolean }>`
  width: 44rem;
  height: 24rem;
  position: relative;
  flex-shrink: 0;
  margin-right: 12rem;
  background: ${p => p.$active ? 'rgba(30, 144, 83, 1)' : 'rgba(255, 255, 255, 0.12)'};
  transition: background 0.2s;
`;

const DynPhaseToggleKnob = styled.div<{ $active: boolean }>`
  position: absolute;
  top: 3rem;
  left: ${p => p.$active ? '23rem' : '3rem'};
  width: 18rem;
  height: 18rem;
  background: ${p => p.$active ? 'white' : 'rgba(255, 255, 255, 0.9)'};
  transition: left 0.2s, background 0.2s;
`;

// V442.74: Mode-Button für 3-nebeneinander-Layout (33.3% Breite, Jens-Anforderung [1])
const DynPhaseModeBtn = styled.div<{ $active: boolean }>`
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  flex: 1 1 0%;
  padding: 8rem 4rem;
  cursor: pointer;
  background: ${p => p.$active ? 'rgba(50, 180, 110, 0.16)' : 'rgba(0, 0, 0, 0.15)'};
  border: 1rem solid ${p => p.$active ? 'rgba(50, 180, 110, 0.45)' : BORDER};
  &:hover {
    background: ${p => p.$active ? 'rgba(50, 180, 110, 0.22)' : 'rgba(255, 255, 255, 0.05)'};
  }
`;

const CustomPhaseButton = styled.div<{ $isActive: boolean }>`
  width: 100%;
  display: flex;
  align-items: center;
  padding: 10rem 12rem;
  cursor: pointer;
  position: relative;
  background: ${p => p.$isActive
    ? 'rgba(30, 144, 83, 0.25)'
    : 'rgba(255, 255, 255, 0.05)'};
  border: 2rem solid ${p => p.$isActive
    ? 'rgba(30, 144, 83, 0.7)'
    : 'rgba(255, 255, 255, 0.15)'};
  transition: background 0.15s ease, border-color 0.15s ease;
  &:hover {
    background: ${p => p.$isActive
      ? 'rgba(30, 144, 83, 0.35)'
      : 'rgba(255, 255, 255, 0.12)'};
    border-color: ${p => p.$isActive
      ? 'rgba(30, 144, 83, 0.9)'
      : 'rgba(255, 255, 255, 0.3)'};
  }
`;

// V420.15: Phase Stats Hero Card
const PhaseStatsCard = styled.div`
  background: rgba(0, 0, 0, 0.2);
  border: 3rem solid ${WERDER_GREEN};
  padding: 8rem 10rem;
  margin-bottom: 6rem;
`;

const PhaseStatsHeader = styled.div`
  display: flex;
  justify-content: space-between;
  align-items: center;
  margin-bottom: 8rem;
`;

const PhaseStatsTitle = styled.div`
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.5);
  text-transform: uppercase;
  letter-spacing: 0.5rem;
  white-space: nowrap;
`;

// V420.27.11: Zwei symmetrische Container fuer Timer und Phase-Indikator
const PhaseStatsRow = styled.div`
  display: flex;
  flex-direction: row;
  margin-bottom: 8rem;
`;


const PhaseStatTileRow = styled.div`
  display: flex;
  margin-bottom: 4rem;
`;

const PhaseStatTile = styled.div<{ $disabled?: boolean }>`
  flex: 1 1 0%;
  min-width: 0;
  display: flex;
  flex-direction: column;
  align-items: center;
  justify-content: center;
  padding: 4rem 3rem;
  background: rgba(255, 255, 255, 0.04);
  margin-right: 6rem;
  opacity: ${p => p.$disabled ? 0.4 : 1};
  &:last-child { margin-right: 0; }
`;

const PhaseStatTileValue = styled.div`
  font-size: 14rem;
  font-weight: 600;
  color: ${TEXT_PRIMARY};
  margin-bottom: 2rem;
  font-family: monospace;
  white-space: nowrap;
`;


// V420.16: Sparkline Chart Components
const SparklineSection = styled.div`
  width: 100%;
  margin-top: 8rem;
`;

const SparklineRow = styled.div`
  display: flex;
  width: 100%;
`;

const SparklineYAxis = styled.div`
  display: flex;
  flex-direction: column;
  justify-content: space-between;
  width: 36rem;
  padding-right: 6rem;
  font-size: 10rem;
  color: rgba(255, 255, 255, 0.5);
  text-align: right;
`;

const SparklineWrap = styled.div`
  flex: 1 1 0%;
  min-width: 0;
  height: 64rem;
`;

// V420.72: Zentriert unten statt rechts unten
const PhaseLinkIcon = styled.div<{ $linked: boolean; $disabled: boolean }>`
  position: absolute;
  bottom: 4rem;
  left: 50%;
  transform: translateX(-50%);
  display: flex;
  align-items: center;
  justify-content: center;
  width: 14rem;
  height: 14rem;
  cursor: ${p => p.$disabled ? 'not-allowed' : 'pointer'};
  opacity: ${p => p.$disabled ? 0.2 : (p.$linked ? 0.7 : 0.4)};
  color: ${p => p.$linked ? WERDER_GREEN_LIGHT : TEXT_SECONDARY};
  &:hover {
    opacity: ${p => p.$disabled ? 0.2 : 1};
  }
`;

const SparklineLabels = styled.div`
  display: flex;
  justify-content: space-between;
  font-size: 9rem;
  color: rgba(255, 255, 255, 0.5);
  margin-top: 4rem;
  margin-left: 36rem;
`;

// V426.12: Switch Toggle für Chart-Glättung (Pattern: ToolToggle aus transit-operations)
const ChartToggleWrapper = styled.div`
  display: flex;
  align-items: center;
  cursor: pointer;
`;

// Label-Box: gleiche Höhe wie Track (18rem), gleiche Breite für beide
// V426.72: text-transform entfernt, overflow-Schutz, dynamische Schriftgröße per inline-style.
const ChartToggleOption = styled.div<{ $active: boolean }>`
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

// V426.72: Dynamische Toggle-Schriftgröße (gleiche Funktion wie IO Tab)
const getToggleFontSize = (text: string): string | undefined => {
  const len = text.length;
  if (len <= 8) return undefined;
  if (len <= 10) return '7rem';
  return '6rem';
};

const ChartToggleTrack = styled.div<{ $active: boolean }>`
  position: relative;
  width: 32rem;
  height: 18rem;
  margin-left: 6rem;
  background: ${p => p.$active ? 'rgba(30, 144, 83, 0.6)' : 'rgba(0, 0, 0, 0.3)'};
  border: 1rem solid ${p => p.$active ? 'rgba(30, 144, 83, 0.8)' : 'rgba(255, 255, 255, 0.15)'};
  flex-shrink: 0;
  transition: background 0.2s, border-color 0.2s;
`;

const ChartToggleKnob = styled.div<{ $active: boolean }>`
  position: absolute;
  top: 2rem;
  left: ${p => p.$active ? '16rem' : '2rem'};
  width: 12rem;
  height: 12rem;
  background: ${p => p.$active ? '#ffffff' : 'rgba(255, 255, 255, 0.8)'};
  transition: left 0.2s, background 0.2s;
`;

// V426.13: Savitzky-Golay Filter (Fenster=5, Polynom-Ordnung=2)
// Industriestandard für Peak-bewahrende Glättung (TradingView, Signal-Processing)
// Koeffizienten: [-3, 12, 17, 12, -3] / 35 — fest, kein Tuning nötig
// Reduziert Rauschen/Zacken, bewahrt aber Peaks (~3% Verlust statt ~38% bei Moving Avg)
// Array-Länge bleibt identisch (48 Punkte, Chart X-Positionierung unverändert)
// V420.16: SVG Sparkline Component
interface SparklineProps {
  data: number[];
  color: string;
  gradientId: string;
  height?: number;
  maxValue?: number;
  liveValue?: number;  // V420.35: Aktueller Wert für Live-Dot
  smoothed?: boolean; // V426.16: Wenn true, verbinde nur jeden 4. Punkt (MAX-Window)
}

const Sparkline: React.FC<SparklineProps> = ({ data, color, gradientId, height = 64, maxValue, liveValue, smoothed }) => {
  // V420.31: Feste 48 Slots für 24h (alle 30 Spielminuten ein Sample)
  const TOTAL_SLOTS = 48;
  const safeData = data.length > 0 ? data : [0];
  // V420.31: Rechts-ausgerichtet — neueste Daten bei "Jetzt"
  const dataStartSlot = Math.max(0, TOTAL_SLOTS - safeData.length);
  const max = maxValue ?? Math.max(...safeData, 1);
  const width = 320;
  const padX = 2;
  const padY = 2;

  // V426.16: Smooth-Modus verbindet nur jeden 4. Punkt (MAX-Window)
  // Peaks bleiben 1:1 erhalten — kein mathematischer Verlust!
  const step = smoothed ? 4 : 1;
  const points: string[] = [];
  for (let i = 0; i < safeData.length; i += step) {
    // MAX aus dem Fenster → bewahrt Peaks perfekt
    let maxVal = safeData[i];
    if (step > 1) {
      const windowEnd = Math.min(i + step, safeData.length);
      for (let j = i + 1; j < windowEnd; j++) {
        if (safeData[j] > maxVal) maxVal = safeData[j];
      }
    }
    const slot = dataStartSlot + i;
    const x = (slot / (TOTAL_SLOTS - 1)) * (width - padX * 2) + padX;
    const y = height - padY - (maxVal / max) * (height - padY * 2);
    points.push(`${x},${y}`);
  }
  // Letzten Datenpunkt immer einschließen (aktuellster Wert)
  if (step > 1 && safeData.length > 0 && (safeData.length - 1) % step !== 0) {
    const lastIdx = safeData.length - 1;
    const lastSlot = dataStartSlot + lastIdx;
    const lastX = (lastSlot / (TOTAL_SLOTS - 1)) * (width - padX * 2) + padX;
    const lastY = height - padY - (safeData[lastIdx] / max) * (height - padY * 2);
    points.push(`${lastX},${lastY}`);
  }

  const linePath = `M${points.join(' L')}`;
  // V420.31: Area-Fill nur ab erstem Datenpunkt (nicht von ganz links)
  const firstX = (dataStartSlot / (TOTAL_SLOTS - 1)) * (width - padX * 2) + padX;
  const areaPath = `${linePath} L${width - padX},${height - padY} L${firstX},${height - padY} Z`;

  // V420.35: Live-Dot Position am rechten Rand
  const hasData = safeData.length > 0 && safeData.some(v => v > 0);
  const dotX = width - padX;
  const dotY = hasData && liveValue !== undefined
    ? height - padY - (Math.min(liveValue, max) / max) * (height - padY * 2)
    : height / 2;

  // V426.24: Chart Grid — 6h Hauptlinien + 3h Sublinien + Rahmen
  const slotToX = (slot: number) => (slot / (TOTAL_SLOTS - 1)) * (width - padX * 2) + padX;
  const gridLines: React.ReactNode[] = [];

  // Rahmen um den Chart-Bereich (ersetzt separate Achsenlinien)
  gridLines.push(<rect key="frame" x={padX} y={padY} width={width - padX * 2} height={height - padY * 2}
    fill="none" stroke="rgba(255,255,255,0.10)" strokeWidth={0.5} />);

  // Vertikale Linien: 6h-Hauptmarker (kräftiger) + 3h-Submarker (subtiler)
  [6, 12, 18, 24, 30, 36, 42].forEach((slot, i) => {
    const gx = slotToX(slot);
    const isMajor = slot % 12 === 0; // 12, 24, 36 = 6h-Marker
    gridLines.push(<line key={`v${i}`} x1={gx} y1={padY} x2={gx} y2={height - padY}
      stroke={isMajor ? 'rgba(255,255,255,0.08)' : 'rgba(255,255,255,0.04)'}
      strokeWidth={0.5} />);
  });

  // Horizontale Hilfslinien bei 25%, 50%, 75%
  [0.25, 0.5, 0.75].forEach((frac, i) => {
    const gy = padY + frac * (height - padY * 2);
    gridLines.push(<line key={`h${i}`} x1={padX} y1={gy} x2={width - padX} y2={gy}
      stroke={frac === 0.5 ? 'rgba(255,255,255,0.08)' : 'rgba(255,255,255,0.04)'}
      strokeWidth={0.5} />);
  });

  return (
    <svg viewBox={`0 0 ${width} ${height}`} style={{ width: '100%', height: `${height}rem` }}>
      <defs>
        <linearGradient id={gradientId} x1="0" y1="0" x2="0" y2="1">
          <stop offset="0%" stopColor={color} stopOpacity={0.3}/>
          <stop offset="100%" stopColor={color} stopOpacity={0.02}/>
        </linearGradient>
      </defs>
      {gridLines}
      <path d={areaPath} fill={`url(#${gradientId})`}/>
      <path d={linePath} fill="none" stroke={color} strokeWidth={1.5}/>
      {/* V426: Live indicator (square — Cohtml distorts circles with preserveAspectRatio="none") */}
      {hasData && liveValue !== undefined && (
        <>
          <rect x={dotX - 4} y={dotY - 4} width={8} height={8} fill={WERDER_GREEN_GLOW} />
          <rect x={dotX - 3} y={dotY - 3} width={6} height={6} fill={color} />
        </>
      )}
    </svg>
  );
};

// =============================================================================
// S OBJECT
// =============================================================================

const m = (...styles: (CSSProperties | false | undefined)[]): CSSProperties =>
  Object.assign({}, ...styles.filter(Boolean));

// V426.79b: Sanfte Schriftreduktion für lange Titel (ru: 21 Zeichen → 10rem statt 13rem)
const getHeaderTitleFontSize = (text: string): string => {
  const len = text.length;
  if (len > 20) return '10rem';  // ru-RU "Управление светофором" (21)
  if (len > 18) return '11rem';  // pt-BR "Controle de tráfego" (19)
  if (len > 15) return '12rem';  // nl/pl/es/fr/it (16-18)
  return '13rem';                 // de/en/CJK (≤15)
};

const S: Record<string, CSSProperties> = {
  // --- PANEL SHELL ---
  panel: {
    position: 'relative',
    width: '420rem',
    maxHeight: '800rem',
    backgroundColor: 'var(--ttePanelBg)',
    backdropFilter: 'var(--ttePanelBlur)',
    border: `1rem solid ${BORDER}`,
    color: TEXT_PRIMARY,
    fontSize: '12rem',
  },
  inner: {
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    overflow: 'visible',  // V420.65: War 'hidden' — schnitt Tooltips ab
  },

  // --- HEADER ---
  header: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    padding: '12rem 16rem',
    borderBottom: `1rem solid ${BORDER}`,
    background: BG_DARK,
  },
  headerLeft: {
    display: 'flex',
    alignItems: 'center',
    minWidth: 0,
    flex: '1 1 0%',
  },
  headerIconBox: {
    width: '36rem',   // V421.22: Konsistent mit main-panel/junction-selection/function-selection
    height: '36rem',  // V421.22: Konsistent mit anderen Headern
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
    overflow: 'hidden',
    whiteSpace: 'nowrap' as const,
  },

  // --- TAB BAR ---
  tabBar: {
    display: 'flex',
    borderBottom: `1rem solid ${BORDER}`,
    background: 'rgba(0, 0, 0, 0.1)',
  },

  // --- INFO BANNER (V420.67) ---
  infoBanner: {
    display: 'flex',
    flexDirection: 'row' as const,
    alignItems: 'center',
    padding: '8rem 12rem',
    // V443.4 (Zessons-Testrunde): FESTE Höhe statt minHeight — das V442.96-Mitwachsen
    // ließ den Banner beim Hovern langer Texte springen (hover/non-hover = zwei
    // Höhen = Flackern). Die Höhe ist jetzt invariant; überlange Texte fallen in
    // die 9rem-Stufe unten (Sicherheitsnetz), die Hover-Texte selbst wurden auf
    // ≤~135 Zeichen gekürzt (de als Master, alle 15 Sprachen).
    height: '52rem',
    overflow: 'hidden',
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
    lineHeight: 1.3,
    color: 'rgba(255, 255, 255, 0.85)',
    flex: '1 1 0%',
    minWidth: 0,
  },

  // --- CONTENT ---
  content: {
    padding: '16rem',
    display: 'flex',
    flexDirection: 'column',
    flex: 1,
    overflowY: 'auto',
  },

  // --- STATS ROW ---
  statsRow: {
    display: 'flex',
    marginBottom: '8rem',
  },
  statValue: {
    fontSize: '15rem',
    fontWeight: 700,
    color: TEXT_PRIMARY,
    whiteSpace: 'nowrap' as const,
  },
  statValueSmall: {
    fontSize: '13rem',
  },
  statLabel: {
    fontSize: '8rem',
    color: TEXT_SECONDARY,
    textTransform: 'uppercase' as const,
    letterSpacing: '0.3rem',
  },
  statIcon: {
    width: '14rem',
    height: '14rem',
    marginBottom: '3rem',
    opacity: 0.7,
  },

  // --- TRAFFIC FLOW CARD ---
  card: {
    padding: '10rem 12rem',
    background: 'rgba(0, 0, 0, 0.15)',
    border: `1rem solid ${BORDER}`,
    marginBottom: '10rem',
  },
  cardHeader: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'space-between',
    marginBottom: '10rem',
  },
  cardTitle: {
    fontSize: '11rem',
    fontWeight: 600,
    color: WERDER_GREEN_LIGHT,
    textTransform: 'uppercase',
    letterSpacing: '0.5rem',
    marginBottom: '12rem',
  },
  flowBadge: {
    fontSize: '10rem',
    fontWeight: 600,
    padding: '3rem 8rem',
  },
  statRow: {
    display: 'flex',
    justifyContent: 'space-between',
    alignItems: 'center',
    fontSize: '11rem',
    padding: '4rem 0',
  },
  statRowLabel: {
    color: TEXT_SECONDARY,
    fontWeight: 400,
  },
  statRowValue: {
    color: TEXT_PRIMARY,
    fontWeight: 500,
  },
  statRowValueHighlight: {
    color: 'rgba(100, 220, 160, 0.95)',
    fontWeight: 600,
  },
  divider: {
    height: '1rem',
    background: 'rgba(255, 255, 255, 0.08)',
    margin: '6rem 0',
  },

  // --- FLOW DOT ---
  flowDotContainer: {
    width: '10rem',
    height: '10rem',
    flexShrink: 0,
    marginRight: '8rem',
  },

  // --- OPTIONS ---
  optionsSection: {
    marginTop: '10rem',
    paddingTop: '10rem',
    borderTop: '1rem solid rgba(255, 255, 255, 0.1)',
    marginBottom: '10rem',
  },
  optionsContainer: {
    display: 'flex',
    justifyContent: 'center',
    width: '100%',
  },
  sectionTitle: {
    color: WERDER_GREEN_LIGHT,
    fontSize: '10rem',
    fontWeight: 600,
    textTransform: 'uppercase' as const,
    letterSpacing: '0.6rem',
    marginBottom: '8rem',
  },
  optionIcon: {
    width: '20rem',
    height: '20rem',
    marginBottom: '4rem',
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
  },
  optionIconActive: {
    color: 'rgba(140, 240, 160, 1)',
  },
  optionLabel: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    textAlign: 'center' as const,
    lineHeight: 1.15,
  },
  optionLabelActive: {
    color: 'rgba(180, 255, 200, 1)',
  },

  // --- PATTERN SECTION ---
  patternSection: {
    marginBottom: '10rem',
  },
  patternGrid: {
    display: 'flex',
    flexWrap: 'nowrap' as const,
    marginRight: '-8rem',
    marginBottom: '-8rem',
  },
  patternLabel: {
    fontSize: '11rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    textAlign: 'center' as const,
    whiteSpace: 'normal' as const,
    lineHeight: 1.2,
  },
  patternLabelActive: {
    color: WERDER_GREEN_LIGHT,
  },
  patternIndicator: {
    position: 'absolute' as const,
    bottom: '4rem',
    right: '4rem',
    width: '6rem',
    height: '6rem',
    background: WERDER_GREEN_LIGHT,
  },
  customPhaseWrapper: {
    marginTop: '4rem',
  },
  customPhaseIcon: {
    width: '20rem',
    height: '20rem',
    marginRight: '10rem',
    color: TEXT_SECONDARY,
    flexShrink: 0,
  },
  customPhaseIconActive: {
    color: WERDER_GREEN_LIGHT,
  },
  customPhaseContent: {
    flex: 1,
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column' as const,
  },
  customPhaseTitle: {
    fontSize: '12rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
  },
  customPhaseTitleActive: {
    color: WERDER_GREEN_LIGHT,
  },
  customPhaseSubtitle: {
    fontSize: '9rem',
    color: TEXT_SECONDARY,
    marginTop: '2rem',
  },
  customPhaseInfo: {
    fontSize: '10rem',
    color: TEXT_SECONDARY,
    marginLeft: '8rem',
    flexShrink: 0,
  },
  customPhaseInfoActive: {
    color: WERDER_GREEN_LIGHT,
  },

  // --- CHART PLACEHOLDER ---
  flowStatsRow: {
    display: 'flex',
    flexDirection: 'row' as const,
    marginTop: '8rem',
    marginBottom: '8rem',
  },
  flowStatValue: {
    fontSize: '16rem',
    fontWeight: 700,
    color: TEXT_PRIMARY,
    marginBottom: '2rem',
  },
  flowStatValueDisabled: {
    color: TEXT_DIM,
  },
  flowStatLabel: {
    fontSize: '9rem',
    color: TEXT_SECONDARY,
    textTransform: 'uppercase' as const,
    letterSpacing: '0.3rem',
    textAlign: 'center' as const,
  },
  flowStatLabelSmall: {
    fontSize: '7rem',
  },
  flowStatIcon: {
    width: '14rem',
    height: '14rem',
    marginBottom: '3rem',
    opacity: 0.7,
  },
  flowStatIconDisabled: {
    opacity: 0.3,
  },
  flowStatIconWide: {
    width: '24rem',
    height: '12rem',
    marginBottom: '5rem',
    opacity: 0.7,
  },
  flowStatIconWideDisabled: {
    opacity: 0.3,
  },
  laneBarContainer: {
    width: '90%',
    height: '6rem',
    marginBottom: '4rem',
  },
  // V420.27.13: PhaseStatsRow Box Styles (inline statt styled-components)
  phaseStatBox: {
    position: 'relative' as const,
    flex: '1 1 0%',
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column' as const,
    alignItems: 'center',
    justifyContent: 'center',
    padding: '8rem 6rem',
    backgroundColor: 'rgba(255, 255, 255, 0.04)',
  },
  phaseStatBoxLeft: {
    position: 'relative' as const,
    flex: '1 1 0%',
    minWidth: 0,
    display: 'flex',
    flexDirection: 'column' as const,
    alignItems: 'center',
    justifyContent: 'center',
    padding: '8rem 6rem',
    backgroundColor: 'rgba(255, 255, 255, 0.04)',
    marginRight: '6rem',
  },
  phaseStatBoxValue: {
    fontSize: '18rem',
    fontWeight: 600,
    color: TEXT_PRIMARY,
    fontFamily: 'monospace',
    whiteSpace: 'nowrap' as const,
    marginBottom: '4rem',
  },
  phaseStatBoxValueSmall: {
    fontSize: '16rem',
  },
  phaseStatBoxLabel: {
    fontSize: '9rem',
    color: 'rgba(255, 255, 255, 0.5)',
    textTransform: 'uppercase' as const,
    whiteSpace: 'nowrap' as const,
  },
  phaseStatBoxIcon: {
    position: 'absolute' as const,
    top: '6rem',
    left: '6rem',
  },
  // V420.27.14: Dynamische Tile-Label Styles
  phaseStatTileLabel: {
    fontSize: '8rem',
    color: 'rgba(255, 255, 255, 0.5)',
    textTransform: 'uppercase' as const,
    textAlign: 'center' as const,
    whiteSpace: 'nowrap' as const,
  },
  phaseStatTileLabelSmall: {
    fontSize: '7rem',
  },
  phaseStatTileLabelTiny: {
    fontSize: '6rem',
  },
  // --- ACTIVITY CHART ---
  chartDisabled: {
    display: 'flex',
    alignItems: 'center',
    justifyContent: 'center',
    height: '80rem',
    background: 'rgba(0, 0, 0, 0.1)',
  },
  chartDisabledText: {
    fontSize: '10rem',
    color: TEXT_DIM,
    textAlign: 'center' as const,
  },
};

// =============================================================================
// SVG ICONS
// =============================================================================

const TTEIcon = () => (
  <svg width="36" height="36" viewBox="0 0 100 100" fill="none">
    <circle cx="50" cy="50" r="44" fill="none" stroke="rgba(255,255,255,0.3)" strokeWidth="1.5"/>
    <line x1="50" y1="6" x2="50" y2="12" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="94" y1="50" x2="88" y2="50" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="50" y1="94" x2="50" y2="88" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="6" y1="50" x2="12" y2="50" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="50" y1="45" x2="22" y2="22" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <line x1="50" y1="45" x2="78" y2="22" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <line x1="50" y1="55" x2="22" y2="78" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <line x1="50" y1="55" x2="78" y2="78" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <circle cx="22" cy="22" r="7" fill="rgba(255,255,255,1)"/>
    <circle cx="78" cy="22" r="7" fill="rgba(255,255,255,1)"/>
    <circle cx="22" cy="78" r="7" fill="rgba(255,255,255,1)"/>
    <circle cx="78" cy="78" r="7" fill="rgba(255,255,255,1)"/>
    <rect x="38" y="30" width="24" height="40" fill="rgba(255,255,255,1)"/>
    <circle cx="50" cy="40" r="5" fill="#EF4444"/>
    <circle cx="50" cy="50" r="5" fill="#F59E0B"/>
    <circle cx="50" cy="60" r="5" fill="#22C55E"/>
  </svg>
);

const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255,255,255,0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

function FlowDot({ $status }: { $status: string }) {
  const fill = (() => {
    switch ($status) {
      case 'high': return FLOW_HIGH;
      case 'medium': return FLOW_MEDIUM;
      case 'disabled': return 'rgba(100, 100, 100, 0.6)';
      default: return FLOW_LOW;
    }
  })();
  return (
    <div style={S.flowDotContainer}>
      <svg width="100%" height="100%" viewBox="0 0 10 10">
        <circle cx="5" cy="5" r="4" fill={fill} stroke="rgba(255,255,255,0.3)" strokeWidth="1" />
      </svg>
    </div>
  );
}

// Inline SVG Icons for Options
const TurnRightIcon = () => (
  <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 24 24">
    <path fill="rgba(255, 255, 255, 0.9)" d="M4 11v2h12l-5.5 5.5 1.42 1.42L19.84 12l-7.92-7.92L10.5 5.5 16 11H4z"/>
  </svg>
);

const GiveWayIcon = () => (
  <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 24 24">
    <path fill="rgba(255, 255, 255, 0.9)" d="M21 9l-4-4v3h-7v2h7v3M7 11l-4 4l4 4v-3h7v-2H7v-3z"/>
  </svg>
);

const CarQueueIcon = () => (
  <svg xmlns="http://www.w3.org/2000/svg" width="100%" height="100%" viewBox="0 0 32 16">
    <g opacity="0.5" transform="translate(0, 2) scale(0.7)">
      <path fill="rgba(255, 255, 255, 0.9)" d="M2,8L3,5H9L10,8M9,10.5A1,1 0 0,1 8,9.5A1,1 0 0,1 9,8.5A1,1 0 0,1 10,9.5A1,1 0 0,1 9,10.5M3,10.5A1,1 0 0,1 2,9.5A1,1 0 0,1 3,8.5A1,1 0 0,1 4,9.5A1,1 0 0,1 3,10.5M9.5,4H2.5L1,8V13H2V12H10V13H11V8L9.5,4Z"/>
    </g>
    <g transform="translate(14, 0)">
      <path fill="rgba(255, 255, 255, 0.9)" d="M3,11L4.5,6.5H13.5L15,11M13.5,14A1.5,1.5 0 0,1 12,12.5A1.5,1.5 0 0,1 13.5,11A1.5,1.5 0 0,1 15,12.5A1.5,1.5 0 0,1 13.5,14M4.5,14A1.5,1.5 0 0,1 3,12.5A1.5,1.5 0 0,1 4.5,11A1.5,1.5 0 0,1 6,12.5A1.5,1.5 0 0,1 4.5,14M14.92,6C14.72,5.42 14.16,5 13.5,5H4.5C3.84,5 3.28,5.42 3.08,6L1,11V17H2V16H16V17H17V11L14.92,6Z"/>
    </g>
  </svg>
);

const LaneBar = ({ occupied, total, disabled }: { occupied: number; total: number; disabled: boolean }) => {
  // V420.28.4: Clamp values and use integer viewBox units to avoid sub-pixel issues
  const safeTotal = Math.max(total, 1);
  const safeOccupied = Math.max(0, Math.min(occupied, safeTotal));

  // Use integer units: each segment is 10 units wide with 2 unit gap
  const segmentWidth = 10;
  const gap = 2;
  const viewBoxWidth = safeTotal * segmentWidth;

  const segments = [];
  for (let i = 0; i < safeTotal; i++) {
    const isFilled = i < safeOccupied;
    const x = i * segmentWidth + 1;
    const width = segmentWidth - gap;

    segments.push(
      <rect
        key={i}
        x={x}
        y={1}
        width={width}
        height={8}
        fill={disabled ? 'rgba(100, 100, 100, 0.4)' : (isFilled ? 'rgba(100, 220, 140, 0.9)' : 'rgba(255, 255, 255, 0.15)')}
      />
    );
  }

  return (
    <svg
      width="100%"
      height="100%"
      viewBox={`0 0 ${viewBoxWidth} 10`}
      preserveAspectRatio="none"
      style={{ display: 'block' }}
    >
      {segments}
    </svg>
  );
};

function getOptionIcon(label: string): JSX.Element | null {
  switch (label) {
    case 'AllowTurningOnRed': return <TurnRightIcon />;
    case 'GiveWayToOncomingVehicles': return <GiveWayIcon />;
    case 'ExclusivePedestrianPhase': return <HumanMale style={{ width: '18rem', height: '18rem' }} />;
    default: return null;
  }
}

function getOptionShortLabel(label: string, getStr: (l: string, k: string) => string, loc: string): string {
  const shortKey = label + 'Short';
  const shortLabel = getStr(loc, shortKey);
  return shortLabel !== shortKey ? shortLabel : getStr(loc, label);
}

// =============================================================================
// HELPERS
// =============================================================================

function getFlowLabel(status: string, t: (k: string, f?: string) => string): string {
  switch (status) {
    case 'high': return t('FlowHigh', 'High Flow');
    case 'medium': return t('FlowMedium', 'Normal Flow');
    default: return t('FlowLow', 'Low Flow');
  }
}

// V426.04: Flow status tooltip — explains what the indicator means (relative per intersection)
function getFlowTooltip(status: string, t: (k: string, f?: string) => string): string {
  switch (status) {
    case 'high': return t('FlowHighTooltip', 'Throughput or lane occupancy is above 70% — high load relative to this intersection\'s observed capacity.');
    case 'medium': return t('FlowMediumTooltip', 'Throughput or lane occupancy is between 40-70% — moderate load relative to this intersection\'s observed capacity.');
    case 'disabled': return t('FlowDisabledTooltip', 'Flow status requires custom phases. Switch to custom phase mode to enable traffic measurement.');
    default: return t('FlowLowTooltip', 'Throughput and lane occupancy are below 40% — traffic is flowing freely at this intersection.');
  }
}

function getFlowBadgeStyle(status: string): CSSProperties {
  switch (status) {
    case 'high': return { background: 'rgba(255, 80, 80, 0.2)', color: FLOW_HIGH, border: `1rem solid rgba(255, 80, 80, 0.4)` };
    case 'medium': return { background: 'rgba(255, 200, 60, 0.2)', color: FLOW_MEDIUM, border: `1rem solid rgba(255, 200, 60, 0.4)` };
    default: return { background: 'rgba(80, 220, 120, 0.2)', color: FLOW_LOW, border: `1rem solid rgba(80, 220, 120, 0.4)` };
  }
}

function computePeakHour(historyData: number[], currentGameTime: number): string {
  if (!historyData || historyData.length === 0) return '--:--';
  const maxVal = Math.max(...historyData);
  if (maxVal <= 0) return '--:--';
  // V426.62: lastIndexOf → neuester Peak-Zeitpunkt bei Duplikaten → stabil bei Ring-Rotation
  const peakIndex = historyData.lastIndexOf(maxVal);
  // V426.62: Slot-basiert statt float-Arithmetik → kein Drift durch currentGameTime
  // nowSlot (floor) ändert sich nur alle 30 Spielminuten → Peak-Zeit absolut stabil
  const slotsFromEnd = historyData.length - 1 - peakIndex;
  const nowSlot = Math.floor(currentGameTime * 48); // 48 Slots/Tag (24h / 30min)
  const peakSlot = ((nowSlot - slotsFromEnd) % 48 + 48) % 48; // Wrap auf 0-47
  const totalMinutes = peakSlot * 30;
  const hours = Math.floor(totalMinutes / 60) % 24;
  const minutes = totalMinutes % 60;
  return `${hours.toString().padStart(2, '0')}:${minutes.toString().padStart(2, '0')}`;
}

// =============================================================================
// COMPONENT
// =============================================================================

const getPatternFontSize = (label: string, patternCount: number): string => {
  const textLength = label.length;
  if (patternCount >= 3) {
    if (textLength > 20) return '8rem';
    if (textLength > 12) return '9rem';
    return '10rem';
  }
  if (textLength > 20) return '10rem';
  if (textLength > 12) return '11rem';
  return '12rem';
};

// V420.43: Tooltip-Key für Pattern
const getPatternTooltipKey = (label: string): string => {
  return `${label}Tooltip`;
};

const getOptionFontSize = (label: string): string => {
  const textLength = label.length;
  if (textLength > 12) return '9rem';
  if (textLength > 8) return '10rem';
  return '11rem';
};

// V420.27: Clipboard Binding
const clipboardCount$ = bindValue<number>('C2VM.TLE', 'GetClipboardCount', 0);

interface TrafficPanelProps {
  items: MainPanelItem[];
  onOpenGreenWave?: () => void;
}

// =============================================================================
// V420.25: PhaseSlider Component with Drag Support
// =============================================================================
interface PhaseSliderProps {
  index: number;
  label: string;
  value: number;
  min: number;
  max: number;
  step: number;
  keyName: string;
  suffix?: string;
  tooltip?: string;  // V420.54: Tooltip-Text für Info-Icon
  onChange: (index: number, key: string, value: number) => void;
  t: (key: string, fallback: string) => string;
  disabled?: boolean;              // V422.04: Slider deaktiviert (GW oder Sequential)
  disabledReason?: string;         // V422.04: Grund-Text für Tooltip
  onInfoHover?: (text: string) => void;   // V420.66: InfoBanner
  onInfoLeave?: () => void;               // V420.66: InfoBanner
}

function PhaseSlider({ index, label, value, min, max, step, keyName, suffix = '', tooltip, onChange, t, disabled = false, disabledReason, onInfoHover, onInfoLeave }: PhaseSliderProps) {
  const [dragging, setDragging] = useState(false);
  const [localValue, setLocalValue] = useState(value);
  const [isEditing, setIsEditing] = useState(false);  // V421.04: Numerische Eingabe
  const [editValue, setEditValue] = useState('');     // V421.04: Input-Wert
  const trackRef = useRef<HTMLDivElement>(null);
  const inputRef = useRef<HTMLInputElement>(null);    // V421.04: Input-Ref für Focus

  useEffect(() => {
    if (!dragging && !isEditing) {
      setLocalValue(value);
    }
  }, [value, dragging, isEditing]);

  // V421.04: Focus Input wenn Edit-Modus startet
  useEffect(() => {
    if (isEditing && inputRef.current) {
      inputRef.current.focus();
      inputRef.current.select();
    }
  }, [isEditing]);

  const calculateValue = useCallback((clientX: number): number => {
    if (!trackRef.current) return min;
    const rect = trackRef.current.getBoundingClientRect();
    const percent = Math.max(0, Math.min(100, ((clientX - rect.left) / rect.width) * 100));
    const rawValue = min + (percent / 100) * (max - min);
    const snappedValue = Math.round(rawValue / step) * step;
    const decimals = step < 1 ? 1 : 0;
    return Math.max(min, Math.min(max, Number(snappedValue.toFixed(decimals))));
  }, [min, max, step]);

  const handleMouseDown = useCallback((e: React.MouseEvent<HTMLDivElement>) => {
    e.preventDefault();
    // V422.04: Keine Interaktion wenn Slider deaktiviert
    if (disabled) return;
    // V421.08: Input schließen bei Slider-Interaktion (verhindert Konflikt)
    if (isEditing) {
      setIsEditing(false);
    }
    setDragging(true);
    const newValue = calculateValue(e.clientX);
    setLocalValue(newValue);
  }, [calculateValue, isEditing, disabled]);

  const handleMouseMove = useCallback((e: MouseEvent) => {
    if (!dragging) return;
    const newValue = calculateValue(e.clientX);
    setLocalValue(newValue);
  }, [dragging, calculateValue]);

  const handleMouseUp = useCallback((e: MouseEvent) => {
    if (!dragging) return;
    const newValue = calculateValue(e.clientX);
    setDragging(false);
    setLocalValue(newValue);
    onChange(index, keyName, newValue);
  }, [dragging, calculateValue, onChange, index, keyName]);

  useEffect(() => {
    if (dragging) {
      document.body.addEventListener('mousemove', handleMouseMove);
      document.body.addEventListener('mouseup', handleMouseUp);
      return () => {
        document.body.removeEventListener('mousemove', handleMouseMove);
        document.body.removeEventListener('mouseup', handleMouseUp);
      };
    }
  }, [dragging, handleMouseMove, handleMouseUp]);

  // V421.04: Numerische Eingabe - Klick auf Wert öffnet Input
  const handleValueClick = useCallback(() => {
    if (disabled) return;  // V422.04: Keine Eingabe wenn deaktiviert
    setEditValue(String(step < 1 ? localValue.toFixed(1) : Math.round(localValue)));
    setIsEditing(true);
  }, [localValue, step, disabled]);

  // V421.04: Input-Änderung
  const handleInputChange = useCallback((e: React.ChangeEvent<HTMLInputElement>) => {
    // Nur Zahlen, Punkt und Minus erlauben
    const val = e.target.value.replace(/[^0-9.\-]/g, '');
    setEditValue(val);
  }, []);

  // V421.04: Input bestätigen (Enter oder Blur)
  const handleInputConfirm = useCallback(() => {
    const parsed = parseFloat(editValue);
    if (!isNaN(parsed)) {
      const clamped = Math.max(min, Math.min(max, parsed));
      const snapped = Math.round(clamped / step) * step;
      const decimals = step < 1 ? 1 : 0;
      const finalValue = Number(snapped.toFixed(decimals));
      setLocalValue(finalValue);
      onChange(index, keyName, finalValue);
    }
    setIsEditing(false);
  }, [editValue, min, max, step, onChange, index, keyName]);

  // V421.04: Input abbrechen (Escape)
  const handleInputKeyDown = useCallback((e: React.KeyboardEvent) => {
    if (e.key === 'Enter') {
      handleInputConfirm();
    } else if (e.key === 'Escape') {
      setIsEditing(false);
    }
  }, [handleInputConfirm]);

  const percent = ((localValue - min) / (max - min)) * 100;
  const displayValue = step < 1 ? localValue.toFixed(1) : Math.round(localValue);

  // V422.04: Tooltip mit Disabled-Grund (GW oder Sequential)
  const tooltipContent = tooltip ? (
    disabledReason
      ? `${tooltip} — ${disabledReason}`
      : tooltip
  ) : null;

  // V422.04: Disabled State — reduzierte Opacity, kein Cursor-Interaktion
  const disabledStyle = disabled ? { opacity: 0.4, cursor: 'not-allowed' } : undefined;

  // V443.16: Hover auf dem GANZEN Slider-Bereich statt nur dem Label —
  // so erscheint der Info-Text auch beim Anfassen des Slider-Buttons (Zessons [2c]).
  return (
    <PhaseSliderRow style={disabledStyle}
      onMouseEnter={() => tooltipContent && onInfoHover?.(tooltipContent)}
      onMouseLeave={() => onInfoLeave?.()}>
      <PhaseSliderHeader>
        <PhaseSliderLabelRow>
          <PhaseSliderLabel>{t(label, label)}</PhaseSliderLabel>
        </PhaseSliderLabelRow>
        {/* V421.04: Klickbarer Wert oder Input-Feld */}
        {isEditing ? (
          <PhaseSliderInput
            ref={inputRef}
            type="text"
            value={editValue}
            onChange={handleInputChange}
            onBlur={handleInputConfirm}
            onKeyDown={handleInputKeyDown}
          />
        ) : (
          <PhaseSliderValue onClick={handleValueClick}>
            {`${displayValue}${suffix}`}
          </PhaseSliderValue>
        )}
      </PhaseSliderHeader>
      <PhaseSliderTrack ref={trackRef} onMouseDown={handleMouseDown}>
        <PhaseSliderFill style={{ width: `${percent}%` }} />
        <PhaseSliderThumb style={{ left: `${percent}%` }} />
      </PhaseSliderTrack>
    </PhaseSliderRow>
  );
}

export default function TrafficPanel({ items, onOpenGreenWave }: TrafficPanelProps) {
  const locale = useContext(LocaleContext);
  const t = useCallback((key: string, fallback?: string) => {
    const result = getString(locale, key);
    return result === key ? (fallback ?? key) : result;
  }, [locale]);

  const [activeTab, setActiveTab] = useState<'settings' | 'statistics' | 'phases'>('settings');
  const [, setRefreshTick] = useState(0);
  const [, setSmoothingTick] = useState(0);  // V426.02: Force re-render on chart toggle
  const toggleCooldownRef = useRef(false);  // V426.01: 300ms Debounce

  useEffect(() => {
    const interval = setInterval(() => setRefreshTick(tk => tk + 1), 2500);
    return () => clearInterval(interval);
  }, []);

  // --- Extract data from items ---
  const trafficSummary = items.find(i => i.itemType === 'trafficSummary') as MainPanelItemTrafficSummary | undefined;

  // V420.33: Timer aus separatem schnellem Binding (1x/Sek)
  const timerJson = useValue(phaseTimer$);
  const timerData: PhaseTimerData = React.useMemo(() => {
    try { return JSON.parse(timerJson); }
    catch { return { phaseTimer: 0, currentPhaseIndex: -1, phaseCount: 0, phaseTimers: null }; }
  }, [timerJson]);

  // V426.02: Per-intersection smoothing with Settings default + session guard
  const chartSmoothedDefault = trafficSummary?.chartSmoothedDefault ?? true;
  const entityIndex = trafficSummary?.entityIndex ?? -1;
  const sessionCounter = trafficSummary?.sessionCounter ?? 0;

  // Clear stale Map on game reload (session counter changes on every load)
  if (sessionCounter !== lastSessionCounter) {
    perIntersectionSmoothing.clear();
    lastSessionCounter = sessionCounter;
  }

  const savedSmoothing = entityIndex >= 0 ? perIntersectionSmoothing.get(entityIndex) : undefined;
  const effectiveSmoothed = savedSmoothing ?? chartSmoothedDefault;

  // V426.02: Toggle saves to per-intersection Map
  const handleChartToggle = useCallback(() => {
    if (toggleCooldownRef.current || entityIndex < 0) return;
    toggleCooldownRef.current = true;
    const newValue = !effectiveSmoothed;
    perIntersectionSmoothing.set(entityIndex, newValue);
    setSmoothingTick(tick => tick + 1); // Trigger re-render
    setTimeout(() => { toggleCooldownRef.current = false; }, 300);
  }, [entityIndex, effectiveSmoothed]);

  const checkboxItems = items.filter(i => i.itemType === 'checkbox') as MainPanelItemCheckbox[];
  const greenWaveBtn = items.find(i => i.itemType === 'button' && (i as MainPanelItemButton).label === 'GreenWaveButton') as MainPanelItemButton | undefined;
  const dropdownItem = items.find(i => i.itemType === 'dropdown') as MainPanelItemDropdown | undefined;
  const patternOptions = dropdownItem?.options ?? [];
  const selectedPattern = dropdownItem?.selectedValue ?? '';
  const standardPatterns = patternOptions.filter(opt => opt.label !== 'CustomPhase');
  const customPhaseOption = patternOptions.find(opt => opt.label === 'CustomPhase');

  // --- Derived values ---
  const isCustomPhase = trafficSummary?.isCustomPhase ?? false;
  const vph = trafficSummary?.vehiclesPerHour ?? 0;
  const vphRounded = Math.round(vph / 10) * 10;
  const vphDisplay = (!isCustomPhase || !trafficSummary?.hasFlowData) ? `~${vphRounded}` : `${vphRounded}`;
  const historyData = trafficSummary?.historyData ?? [];
  // V426.22: maxVPH inkludiert currentVPH (ÖPNV-Pattern — Y-Achse wächst dynamisch)
  // HINWEIS: trafficSummary?.currentVPH statt currentVPH Variable, da currentVPH
  // erst nach dem throttledRef Block deklariert wird (Zeile ~2029)
  const maxVPH = historyData.length > 0
    ? Math.max(...historyData, trafficSummary?.currentVPH ?? 0)
    : Math.max(trafficSummary?.currentVPH ?? 0, 1);
  const peakHourLabel = computePeakHour(historyData, trafficSummary?.currentGameTime ?? 0);
  // V426.16: Smoothing jetzt im Chart-Rendering (step=4), nicht in Daten
  // displayHistoryData und displayMaxVPH sind identisch mit den Rohwerten
  const displayHistoryData = historyData;
  // V426.62: Stepping → Y-Achse springt nur an breiten Schwellen → kein "Atmen"
  // Steps breiter als IntersectionChart: VPH schwankt stärker → braucht mehr Puffer
  let displayMaxVPH: number;
  if (maxVPH <= 200) {
    displayMaxVPH = Math.ceil(maxVPH / 25) * 25 || 25;
  } else if (maxVPH <= 1000) {
    displayMaxVPH = Math.ceil(maxVPH / 100) * 100 || 100;
  } else if (maxVPH <= 5000) {
    displayMaxVPH = Math.ceil(maxVPH / 250) * 250 || 250;
  } else if (maxVPH <= 20000) {
    displayMaxVPH = Math.ceil(maxVPH / 1000) * 1000 || 1000;
  } else {
    displayMaxVPH = Math.ceil(maxVPH / 2000) * 2000 || 2000;
  }
  // V420.15: Current phase stats
  const currentPhaseIndex = trafficSummary?.currentPhaseIndex ?? -1;
  const phaseCount = trafficSummary?.phaseCount ?? 0;
  // V420.33: Timer aus schnellem Binding
  const phaseTimer = timerData.phaseTimer ?? 0;
  const phaseTargetDuration = trafficSummary?.phaseTargetDuration ?? 0;
  const phaseMinDuration = trafficSummary?.phaseMinDuration ?? 0;
  const phaseMaxDuration = trafficSummary?.phaseMaxDuration ?? 0;
  const hasPhaseData = isCustomPhase && currentPhaseIndex >= 0;

  // V426.17: Stats-Throttle — nur alle 2.5s aktualisieren (visuelles Flackern vermeiden)
  // Timer (phaseTimer) und Phase-Zähler bleiben LIVE
  const throttledRef = useRef<{
    currentVPH: number;
    flowStatus: string;
    phasePriority: number;
    phaseTurnsSinceLastRun: number;
    phaseCarFlow: number;
    phaseWeightedWaiting: number;
    waitingVehicles: number;
    occupiedLanes: number;
    incomingLanes: number;
    ts: number; // Timestamp
  } | null>(null);

  {
    const now = Date.now();
    if (!throttledRef.current || now - throttledRef.current.ts >= 2500) {
      throttledRef.current = {
        currentVPH: trafficSummary?.currentVPH ?? 0,
        flowStatus: isCustomPhase ? (trafficSummary?.flowStatus ?? 'low') : 'disabled',
        phasePriority: trafficSummary?.phasePriority ?? 0,
        phaseTurnsSinceLastRun: trafficSummary?.phaseTurnsSinceLastRun ?? 0,
        phaseCarFlow: trafficSummary?.phaseCarFlow ?? 0,
        phaseWeightedWaiting: trafficSummary?.phaseWeightedWaiting ?? 0,
        waitingVehicles: trafficSummary?.waitingVehicles ?? 0,
        occupiedLanes: trafficSummary?.occupiedLanes ?? 0,
        incomingLanes: trafficSummary?.incomingLanes ?? 0,
        ts: now,
      };
    }
  }
  const ts = throttledRef.current!;

  // V426.17: Throttled stat values (aktualisieren alle 2.5s)
  const currentVPH = ts.currentVPH;
  const flowStatus = ts.flowStatus;
  const phasePriority = ts.phasePriority;
  const phaseTurnsSinceLastRun = ts.phaseTurnsSinceLastRun;
  const phaseCarFlow = ts.phaseCarFlow;
  const phaseWeightedWaiting = ts.phaseWeightedWaiting;

  // V420.19: Phase editor data
  const customPhases = trafficSummary?.customPhases ?? [];
  // V420.29: Phase Mode
  const useSequentialPhases = trafficSummary?.useSequentialPhases ?? false;
  const useSyncedCycle = trafficSummary?.useSyncedCycle ?? false;
  const syncGroupId = trafficSummary?.syncGroupId ?? 0;
  const isGreenWaveForced = useSyncedCycle && syncGroupId > 0;

  // V442.85: DynPhase — cycle-window data hooks (mode + round + window progress).
  // The backend window counts PHASE STARTS: a calculation runs once
  // phaseCount x cyclesPerWindow starts were observed (CustomStateMachine
  // DynPhaseCyclesPerWindow is the shared formula source, exported per binding).
  const mainPanelDynPhaseJson = useValue(mainPanelDynPhase$);
  const dynPhaseData = useMemo(() => {
    try {
      const parsed = JSON.parse(mainPanelDynPhaseJson || "{}");
      const ss = parsed.syncSettings;
      // V443.1 [2]: Chip-Historie kommt jetzt KOMPLETT aus dem Backend
      // (CTL.m_DynPhaseChipLog via syncSettings.dynPhaseChips) — die alte Frontend-
      // State-Historie (V442.96-Tracker) verlor strukturell Runden: die Delta-Quelle
      // (trafficSummary-Item) existierte nur im Main-State, Runden im Editor-State
      // wurden leer konsumiert, andere Panel-States resetteten alles. syncSettings
      // liegt in Main UND CustomPhase — und die Sim schreibt JEDE Runde, egal was
      // das UI gerade tut. r=Runde, i=Phasen-Index (255 = ruhige Runde), d=Sekunden.
      const chips = Array.isArray(ss?.dynPhaseChips)
        ? ss.dynPhaseChips
            .map((c: any) => ({ r: (c?.r ?? 0) as number, i: (c?.i ?? 0) as number, d: (c?.d ?? 0) as number }))
        : [];
      return {
        mode: ss?.dynamicPhaseMode ?? 0,
        round: ss?.dynPhaseRound ?? 0,
        windowChanges: ss?.dynPhaseWindowChanges ?? 0,
        cyclesPerWindow: ss?.dynPhaseCyclesPerWindow ?? 0,
        phaseCount: ss?.phaseCount ?? 0,
        calibrationRounds: ss?.dynPhaseCalibrationRounds ?? 2, // V443.7: mode-dependent
        allClamped: ss?.dynPhaseAllClamped ?? false, // V442.89: "no room" hint
        entityIndex: ss?.selectedEntityIndex ?? -1,
        chips: chips as { r: number; i: number; d: number }[],
      };
    } catch {
      return { mode: 0, round: 0, windowChanges: 0, cyclesPerWindow: 0, phaseCount: 0, calibrationRounds: 2, allClamped: false, entityIndex: -1, chips: [] as { r: number; i: number; d: number }[] };
    }
  }, [mainPanelDynPhaseJson]);
  const dynamicPhaseMode = dynPhaseData.mode;
  const isDynPhaseActive = dynamicPhaseMode > 0;
  const isDynPhaseDisabled = !isCustomPhase || customPhases.length === 0 || isGreenWaveForced;
  const isDynPhaseToggleOn = isDynPhaseActive && !isDynPhaseDisabled;
  // V443.7: Calibration duration is now MODE-DEPENDENT (Praezise 1, Standard 2,
  // Grob 3) — the formula source is CustomStateMachine.DynPhaseCalibrationRounds,
  // delivered per binding so the UI always matches the sim.
  const dynPhaseCalibrated = dynPhaseData.round >= dynPhaseData.calibrationRounds;
  // V442.85: Live window progress — moves with EVERY phase change, so the user SEES
  // the function working. currentCycle counts the cycle being observed right now.
  const dynPhaseWindow = useMemo(() => {
    const pc = dynPhaseData.phaseCount;
    const cycles = dynPhaseData.cyclesPerWindow;
    if (!isDynPhaseToggleOn || pc <= 0 || cycles <= 0) {
      return { changes: 0, changesNeeded: 0, currentCycle: 0, cycles: 0 };
    }
    const changesNeeded = pc * cycles;
    const changes = Math.min(dynPhaseData.windowChanges, changesNeeded);
    const currentCycle = Math.min(Math.floor(changes / pc) + 1, cycles);
    return { changes, changesNeeded, currentCycle, cycles };
  }, [isDynPhaseToggleOn, dynPhaseData.windowChanges, dynPhaseData.cyclesPerWindow, dynPhaseData.phaseCount]);

  // V443.1 [2]: "Letzte Anpassung"-Kachel-Historie als REINE Ableitung aus dem
  // Backend-Chip-Log — kein useState/useRef-Tracker mehr (V442.96-Konstruktion war
  // strukturell lückenhaft, s. dynPhaseData-Kommentar). Das Backend liefert die
  // Einträge in Log-Reihenfolge (älteste zuerst; innerhalb einer Runde kleinste
  // zuerst) — reverse() ergibt: neueste Runde links, größtes Delta zuerst. age =
  // Runden-Abstand zur neuesten Runde (Verblassen). i===255 = ruhige Runde (die
  // Berechnung lief, keine Phase bewegte sich um ≥1s — wichtig für Grob/Standard).
  const dynPhaseChipHistory = useMemo(() => {
    if (!isDynPhaseToggleOn || dynPhaseData.chips.length === 0) {
      return [] as { key: string; idx: number; delta: number; age: number; quiet: boolean }[];
    }
    const newestRound = dynPhaseData.chips[dynPhaseData.chips.length - 1].r;
    return dynPhaseData.chips
      .slice()
      .reverse()
      .slice(0, 8)
      .map((c, k) => ({
        key: `${c.r}-${c.i}-${k}`,
        idx: c.i,
        delta: c.d,
        age: Math.max(0, newestRound - c.r),
        quiet: c.i === 255,
      }));
  }, [isDynPhaseToggleOn, dynPhaseData.chips]);

  // V442.96 (Zessons [7]): "Neue Erhebung starten" — wischt Learned-State + Kalibrierung.
  // V443.1 [2]: kein lokaler Historie-Reset mehr nötig — das Backend leert das Chip-Log
  // (DynPhaseRestartLearning), die Anzeige folgt mit dem nächsten Binding-Update.
  const handleDynPhaseResetLearning = useCallback(() => {
    if (!isDynPhaseToggleOn) return;
    call("C2VM.TLE", "CallResetDynPhaseLearning", JSON.stringify({}));
  }, [isDynPhaseToggleOn]);

  const handleDynPhaseToggle = useCallback(() => {
    // V442.92: Die Sperre blockt nur das AKTIVIEREN. Ausschalten geht IMMER,
    // solange mode>0 — sonst saesse ein Legacy-Zwitter (GW + mode>0) oder eine
    // Pattern-gewechselte Kreuzung im Deadlock (Werte-Restore unerreichbar).
    if (isDynPhaseDisabled && !isDynPhaseActive) return;
    const newMode = isDynPhaseActive ? 0 : 2; // Default: Standard
    call("C2VM.TLE", "CallSetDynamicPhaseMode", JSON.stringify({ mode: newMode }));
  }, [isDynPhaseActive, isDynPhaseDisabled]);

  const handleDynPhaseSetMode = useCallback((mode: number) => {
    if (isDynPhaseDisabled || !isDynPhaseActive) return;
    // V442.99: Klick auf die bereits aktive Kachel = No-op — spart den Backend-Call.
    // (Seit V443.4 waere er auch backend-seitig harmlos: ein reiner Modus-Wechsel
    // laesst das laufende Messfenster in Ruhe, nur AN/AUS resettet es.)
    if (mode === dynamicPhaseMode) return;
    call("C2VM.TLE", "CallSetDynamicPhaseMode", JSON.stringify({ mode }));
  }, [isDynPhaseActive, isDynPhaseDisabled, dynamicPhaseMode]);

  const activeEditingIndex = customPhases.length > 0 ? (customPhases[0]?.activeIndex ?? -1) : -1;

  // V420.19: Delete confirmation state
  const [deleteConfirmIndex, setDeleteConfirmIndex] = useState<number>(-1);

  // V420.19C: Reset deleteConfirmIndex when activeEditingIndex changes
  useEffect(() => {
    setDeleteConfirmIndex(-1);
  }, [activeEditingIndex]);

  // V420.27: Copy/Paste State
  const [selectedPhases, setSelectedPhases] = useState<Set<number>>(new Set());
  const [showBulkDeleteConfirm, setShowBulkDeleteConfirm] = useState(false);
  // V420.66: InfoBanner State
  const [hoveredInfo, setHoveredInfo] = useState<string | null>(null);

  // V426.81: Name-Editing im Header (Pattern: IO-Tab NicknameInput)
  const [editingHeaderName, setEditingHeaderName] = useState(false);
  const [editHeaderNameValue, setEditHeaderNameValue] = useState('');
  const headerNameInputRef = useRef<HTMLInputElement>(null);

  // V426.81: Auto-focus (autoFocus ist in Cohtml nicht zuverlässig — V400.85)
  useEffect(() => {
    if (editingHeaderName && headerNameInputRef.current) {
      headerNameInputRef.current.focus();
      headerNameInputRef.current.select();
    }
  }, [editingHeaderName]);

  // V426.81b: Reset editing wenn User eine andere Kreuzung anklickt
  // TrafficPanel hat kein key= Prop → bleibt gemountet → State muss manuell resettet werden
  useEffect(() => {
    setEditingHeaderName(false);
  }, [entityIndex]);

  const startHeaderNameEdit = useCallback(() => {
    if (!trafficSummary || entityIndex < 0) return;
    setEditingHeaderName(true);
    setEditHeaderNameValue(trafficSummary.intersectionLabel || '');
  }, [trafficSummary, entityIndex]);

  const saveHeaderNameEdit = useCallback(() => {
    if (!editingHeaderName || entityIndex < 0) return;
    const trimmed = Array.from(editHeaderNameValue.trim()).slice(0, 20).join(''); // V443.37: codepoint-safe
    trigger("C2VM.TLE", "SetIntersectionLabel", `${entityIndex}|${trimmed}`);
    setEditingHeaderName(false);
  }, [editingHeaderName, editHeaderNameValue, entityIndex]);

  const cancelHeaderNameEdit = useCallback(() => {
    setEditingHeaderName(false);
    setEditHeaderNameValue('');
  }, []);

  const handleHeaderNameKeyDown = useCallback((e: any) => {
    e.stopPropagation();
    if (e.key === 'Enter') saveHeaderNameEdit();
    else if (e.key === 'Escape') cancelHeaderNameEdit();
  }, [saveHeaderNameEdit, cancelHeaderNameEdit]);
  const handleInfoHover = (text: string) => setHoveredInfo(text);
  const handleInfoLeave = () => setHoveredInfo(null);
  const clipboardCount = useValue(clipboardCount$) ?? 0;

  // V420.27.1: Reset selection on intersection change OR phase count change
  // V420.27.3: Stable key for intersection identity (doesn't change on timer updates)
  const intersectionKey = trafficSummary
    ? `${trafficSummary.approaches}-${trafficSummary.incomingLanes}-${trafficSummary.isCustomPhase}`
    : '';
  const customPhaseCount = customPhases.length;
  useEffect(() => {
    setSelectedPhases(new Set());
    setShowBulkDeleteConfirm(false);
  }, [intersectionKey, customPhaseCount]);

  // V442.85: m_TargetDuration ist in BEIDEN Modi der gelebte Endwert (ein Konsum-
  // Faktor hebelte frueher den 90s-Deckel aus, Zessons-Befund Testrunde V442.84).
  // V442.90: Im DynPhase-Modus haelt der Takeover Min/Max/Mult auf dem Automatik-
  // Band (8/90/1.0) — das Target liegt konstruktiv im Clamp; im Vanilla-Modus
  // steckt der Multiplikator bereits im zurueckgeschriebenen Wert (10*flow*mult).
  const effectiveTargetDuration = Math.min(Math.max(phaseTargetDuration, phaseMinDuration), phaseMaxDuration);
  const gwDisabled = greenWaveBtn?.value === 'disabled';
  // V442.92 HARD EXCLUSIVITY (Zessons): GW-Zugang gesperrt, solange die
  // Selbstjustierung aktiv ARBEITET. Bei einem Legacy-Zwitter (mode>0 UND schon
  // in einer Gruppe, nur aus Alt-Saves moeglich) bleibt der Zugang bewusst OFFEN,
  // damit der Austritt aus der Gruppe immer moeglich ist — kein Deadlock; die
  // Sim loest den Zwitter ohnehin am ersten Tick auf (CustomStateMachine-Heilung).
  const gwBlockedByDynPhase = isDynPhaseActive && !isGreenWaveForced;

  const vphFontStyle = vphDisplay.length > 5 ? S.statValueSmall : {};

  // V420.27.13: Dynamische Schriftgroessen fuer PhaseStatBox
  const timerText = `${phaseTimer} / ${Math.round(effectiveTargetDuration)}s`;
  const timerFontStyle = timerText.length > 9 ? S.phaseStatBoxValueSmall : {};
  const phaseText = `${currentPhaseIndex + 1} / ${phaseCount}`;
  const phaseFontStyle = phaseText.length > 5 ? S.phaseStatBoxValueSmall : {};

  // V420.27.14: Dynamische Label-Groessen
  const priorityLabel = t('Priority', 'Priority');
  const priorityLabelStyle = priorityLabel.length > 12 ? S.phaseStatTileLabelTiny : priorityLabel.length > 8 ? S.phaseStatTileLabelSmall : {};
  const lastRunLabel = t('LastRun', 'Last Run');
  const lastRunLabelStyle = lastRunLabel.length > 12 ? S.phaseStatTileLabelTiny : lastRunLabel.length > 8 ? S.phaseStatTileLabelSmall : {};
  const carFlowLabel = t('CarFlow', 'Car Flow');
  const carFlowLabelStyle = carFlowLabel.length > 12 ? S.phaseStatTileLabelTiny : carFlowLabel.length > 8 ? S.phaseStatTileLabelSmall : {};
  const weightedWaitingLabel = t('WeightedWaiting', 'Weighted Waiting');
  const weightedWaitingLabelStyle = weightedWaitingLabel.length > 12 ? S.phaseStatTileLabelTiny : weightedWaitingLabel.length > 8 ? S.phaseStatTileLabelSmall : {};

  // V420.34: Dynamische Schriftgröße für FlowStatBox Labels
  const waitingLabel = t('WaitingShort', 'Waiting');
  const peakLabel = t('PeakShort', 'Peak');
  const maxVphLabel = t('MaxVPHShort', 'Max/h');
  const occupiedLabel = t('OccupiedShort', 'Lanes\nOcc.');

  const getLongestLine = (text: string) => Math.max(...text.split('\n').map(l => l.length));

  const waitingLabelStyle = getLongestLine(waitingLabel) > 7 ? S.flowStatLabelSmall : {};
  const peakLabelStyle = getLongestLine(peakLabel) > 7 ? S.flowStatLabelSmall : {};
  const maxVphLabelStyle = getLongestLine(maxVphLabel) > 7 ? S.flowStatLabelSmall : {};
  const occupiedLabelStyle = getLongestLine(occupiedLabel) > 7 ? S.flowStatLabelSmall : {};

  const handleClose = () => {
    engineCall('C2VM.TLE.CallSetMainPanelState', JSON.stringify({ value: '1' }));
  };

  const handleSave = () => {
    engineCall('C2VM.TLE.CallMainPanelSave', '{}');
  };

  // V420.19: Phase editor handlers
  const handleAddPhase = useCallback(() => {
    engineCall('C2VM.TLE.CallAddCustomPhase', '{}');
  }, []);

  const handleRemovePhase = useCallback((index: number) => {
    engineCall('C2VM.TLE.CallRemoveCustomPhase', JSON.stringify({ index }));
    setDeleteConfirmIndex(-1);
    // V420.27.1: Clear selection — indices shift after delete
    setSelectedPhases(new Set());
  }, []);

  const handleSwapPhase = useCallback((index1: number, index2: number) => {
    if (index1 < 0 || index2 < 0 || index1 >= customPhases.length || index2 >= customPhases.length) return;
    engineCall('C2VM.TLE.CallSwapCustomPhase', JSON.stringify({ index1, index2 }));
    setDeleteConfirmIndex(-1);
    // V420.27.1: Clear selection — swap changes indices
    setSelectedPhases(new Set());
  }, [customPhases.length]);

  // V420.24: Phase parameter update handler
  const handlePhaseParameterChange = useCallback((index: number, key: string, value: number) => {
    engineCall('C2VM.TLE.CallUpdateCustomPhaseData', JSON.stringify({ index, key, value }));
  }, []);

  // V420.24: Phase option toggle handler
  const handlePhaseOptionToggle = useCallback((index: number, key: string) => {
    engineCall('C2VM.TLE.CallUpdateCustomPhaseData', JSON.stringify({ index, key }));
  }, []);

  // V420.71: Link Phase Toggle
  const handleToggleLinkPhase = useCallback((index: number) => {
    if (useSequentialPhases) return;
    if (index >= customPhases.length - 1) return;
    engineCall('C2VM.TLE.CallUpdateCustomPhaseData', JSON.stringify({ index, key: 'LinkedWithNextPhase' }));
  }, [useSequentialPhases, customPhases.length]);

  // V420.27: Copy/Paste/Delete Handlers
  const handleTogglePhaseSelect = useCallback((index: number, e: React.MouseEvent) => {
    e.stopPropagation();
    setSelectedPhases(prev => {
      const next = new Set(prev);
      if (next.has(index)) { next.delete(index); } else { next.add(index); }
      return next;
    });
  }, []);

  const handleSelectAllPhases = useCallback(() => {
    if (selectedPhases.size === customPhaseCount) {
      setSelectedPhases(new Set());
    } else {
      setSelectedPhases(new Set(customPhases.map((_, i) => i)));
    }
  }, [selectedPhases.size, customPhaseCount, customPhases]);

  const handleCopyPhases = useCallback(() => {
    if (selectedPhases.size === 0) return;
    engineCall('C2VM.TLE.CallCopyPhases', JSON.stringify({ indices: Array.from(selectedPhases).sort((a, b) => a - b) }));
  }, [selectedPhases]);

  const handlePastePhases = useCallback(() => {
    if (clipboardCount <= 0) return;
    engineCall('C2VM.TLE.CallPastePhases', JSON.stringify({}));
  }, [clipboardCount]);

  const handleBulkDeleteClick = useCallback(() => {
    if (selectedPhases.size === 0) return;
    setShowBulkDeleteConfirm(true);
  }, [selectedPhases.size]);

  const handleBulkDeleteConfirm = useCallback(() => {
    const indices = Array.from(selectedPhases).sort((a, b) => b - a);
    engineCall('C2VM.TLE.CallDeletePhases', JSON.stringify({ indices }));
    setSelectedPhases(new Set());
    setShowBulkDeleteConfirm(false);
  }, [selectedPhases]);

  const handleBulkDeleteCancel = useCallback(() => {
    setShowBulkDeleteConfirm(false);
  }, []);

  const allPhasesSelected = customPhaseCount > 0 && selectedPhases.size === customPhaseCount;
  const somePhasesSelected = selectedPhases.size > 0 && selectedPhases.size < customPhaseCount;
  const noPhasesSelected = selectedPhases.size === 0;

  const handleEditPhase = useCallback((index: number) => {
    const newIndex = activeEditingIndex === index ? -1 : index;
    engineCall('C2VM.TLE.CallSetActiveCustomPhaseIndex', JSON.stringify({
      key: 'ActiveEditingCustomPhaseIndex',
      value: newIndex
    }));
    setDeleteConfirmIndex(-1);
  }, [activeEditingIndex]);

  const handleOptionToggle = (item: MainPanelItemCheckbox) => {
    if (item.engineEventName) {
      engineCall(item.engineEventName, JSON.stringify(item));
    }
  };

  // V420.29: Phase Mode Toggle Handler
  // V443.1 [1]: Aktive Selbstjustierung friert den Phasen-Modus ein — sie erzwingt
  // Sequential zur Laufzeit, ein Umschalten änderte nur still, was NACH der
  // Deaktivierung gilt. Backend-Guard in CallSetPhaseMode spiegelt das.
  const handlePhaseModeChange = useCallback((useSequential: boolean) => {
    if (isGreenWaveForced || isDynPhaseActive) return;
    engineCall('C2VM.TLE.CallSetPhaseMode', JSON.stringify({
      useSequentialPhases: useSequential
    }));
  }, [isGreenWaveForced, isDynPhaseActive]);

  const handlePatternSelect = useCallback((value: string) => {
    if (dropdownItem?.engineEventName) {
      engineCall(dropdownItem.engineEventName, JSON.stringify({
        key: dropdownItem.key,
        value: value
      }));
    }
  }, [dropdownItem]);

  return (
    <div style={S.panel}>
      <div style={S.inner}>
        {/* === HEADER === */}
        <div style={S.header}>
          <div style={S.headerLeft}>
            <div style={S.headerIconBox}><TTEIcon /></div>
            <div style={{...S.headerTitle, fontSize: getHeaderTitleFontSize(t('TrafficControl', 'Traffic Control'))}}>{t('TrafficControl', 'Traffic Control')}</div>
          </div>
          {/* V426.71: ID + Name Badges im Header (rechts neben Titel, vor Close) */}
          {trafficSummary && (() => {
            const idText = `#${trafficSummary.entityIndex}`;
            const nameText = trafficSummary.intersectionLabel || t('IO_NamePlaceholder', 'Name...');
            const hasName = !!trafficSummary.intersectionLabel;
            const badgeFontSize = (text: string) => text.length > 12 ? '7rem' : text.length > 8 ? '8rem' : '9rem';
            return (
              <div style={{
                display: 'flex',
                flexDirection: 'row' as const,
                alignItems: 'center',
                flexShrink: 0,
                marginRight: '4rem', // V426.79: Abstand zum Close-Button halbiert (war 8rem)
              }}>
                <div style={{
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'center',
                  width: '80rem', // V426.80: zurück auf Original (gleich groß wie Name Badge)
                  height: '20rem',
                  fontSize: badgeFontSize(idText),
                  fontWeight: 600,
                  letterSpacing: '0.3rem',
                  color: 'rgba(255, 255, 255, 0.95)',
                  background: 'rgba(30, 144, 83, 0.5)',
                  border: '1rem solid rgba(30, 144, 83, 0.7)',
                  overflow: 'hidden',
                }}>
                  {idText}
                </div>
                <div style={{
                  display: 'flex',
                  alignItems: 'center',
                  justifyContent: 'flex-start',
                  paddingLeft: '6rem',
                  paddingRight: '6rem',
                  width: '80rem',
                  height: '20rem',
                  fontSize: editingHeaderName ? '8rem' : badgeFontSize(nameText),
                  fontWeight: 600,
                  letterSpacing: '0.3rem',
                  color: hasName ? 'rgba(255, 255, 255, 0.85)' : 'rgba(255, 255, 255, 0.25)',
                  background: editingHeaderName ? 'rgba(0, 0, 0, 0.4)' : 'rgba(255, 255, 255, 0.06)',
                  border: editingHeaderName ? '1rem solid rgba(50, 180, 110, 0.7)' : '1rem solid rgba(255, 255, 255, 0.10)',
                  overflow: 'hidden',
                  whiteSpace: 'nowrap' as const,
                  textOverflow: 'ellipsis',
                  cursor: editingHeaderName ? 'text' : 'pointer',
                }}
                  onMouseEnter={() => { if (!editingHeaderName && hasName) setHoveredInfo(trafficSummary.intersectionLabel ?? null); }}
                  onMouseLeave={() => setHoveredInfo(null)}
                  onClick={(e: any) => { e.stopPropagation(); if (!editingHeaderName) startHeaderNameEdit(); }}
                >
                  {editingHeaderName ? (
                    <input style={{
                      width: '100%',
                      height: '100%',
                      background: 'transparent',
                      border: 'none',
                      outline: 'none',
                      color: 'rgba(255, 255, 255, 0.9)',
                      fontSize: '8rem',
                      fontWeight: 600,
                      padding: 0,
                    }}
                      value={editHeaderNameValue}
                      onChange={(e: any) => { const clean = e.target.value.replace(/[\x00-\x1f\x7f]/g, ''); setEditHeaderNameValue(Array.from(clean).slice(0, 20).join('')); }}
                      onKeyDown={handleHeaderNameKeyDown}
                      onBlur={saveHeaderNameEdit}
                      ref={headerNameInputRef}
                    />
                  ) : nameText}
                </div>
              </div>
            );
          })()}
          <CloseButton onClick={handleClose}><CloseIcon /></CloseButton>
        </div>

        {/* === TAB BAR === */}
        <div style={S.tabBar}>
          <TabButton $active={activeTab === 'settings'} onClick={() => { setActiveTab('settings'); setDeleteConfirmIndex(-1); }}>
            {t('TabSettings', 'Settings')}
          </TabButton>
          <TabButton $active={activeTab === 'statistics'} onClick={() => { setActiveTab('statistics'); setDeleteConfirmIndex(-1); }}>
            {t('TabStatistics', 'Statistics')}
          </TabButton>
          <TabButton $active={activeTab === 'phases'} onClick={() => { setActiveTab('phases'); setDeleteConfirmIndex(-1); }}>
            {t('TabPhases', 'Phases')}
          </TabButton>
        </div>

        {/* === INFO BANNER (V420.66) === */}
        {/* === INFO BANNER (V420.67) === */}
        <div style={S.infoBanner}>
          <Info style={S.infoBannerIcon} />
          {/* V443.4 (Zessons-Testrunde): vier Größenstufen bei FESTER Banner-Höhe —
              9rem ist das Sicherheitsnetz für Alt-Texte >190 Zeichen (~3 Zeilen in
              36rem Innenhöhe); die DynPhase-/GW-Hover sind auf ≤~135 gekürzt und
              landen bei 10-11rem. Kein Mitwachsen mehr = kein Hover-Flackern. */}
          <div style={m(S.infoBannerText, {
            fontSize: (hoveredInfo || t('InfoBannerDefault', 'Hover over elements for descriptions.')).length > 190 ? '9rem'
              : (hoveredInfo || t('InfoBannerDefault', 'Hover over elements for descriptions.')).length > 130 ? '10rem'
              : (hoveredInfo || t('InfoBannerDefault', 'Hover over elements for descriptions.')).length > 80 ? '11rem' : '13rem'
          })}>
            {hoveredInfo || t('InfoBannerDefault', 'Hover over elements for descriptions.')}
          </div>
        </div>

        {/* === V422.17: UNASSIGNED LANES WARNING === */}
        {activeTab === 'phases' && (trafficSummary?.unassignedLaneCount ?? 0) > 0 && (
          <div style={{
            display: 'flex',
            flexDirection: 'row' as const,
            alignItems: 'center',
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
            <div style={{ fontSize: '13rem', lineHeight: 1.3, color: 'rgba(220, 160, 60, 0.9)' }}>
              {t('UnassignedLanesWarning', '{0} lane(s) / crosswalk(s) not assigned to any phase — always red.').replace('{0}', String(trafficSummary?.unassignedLaneCount ?? 0))}
            </div>
          </div>
        )}

        {/* === CONTENT === */}
        <div style={S.content}>

            {/* ======== TAB: SETTINGS ======== */}
            {activeTab === 'settings' && trafficSummary && (
              <>
                {/* 1. STATS ROW */}
                <div style={S.statsRow}>
                  <StatBox $accentColor={ACCENT_BLUE}>
                    <Car style={S.statIcon} />
                    <div style={m(S.statValue, vphFontStyle)}>{vphDisplay}</div>
                    <div style={S.statLabel}>{t('VPHShort', 'VPH')}</div>
                  </StatBox>
                  <StatBox $accentColor={ACCENT_ORANGE}>
                    <Signpost style={S.statIcon} />
                    <div style={S.statValue}>{trafficSummary.approaches}</div>
                    <div style={S.statLabel}>{t('Approaches', 'Approaches')}</div>
                  </StatBox>
                  <StatBox $accentColor={ACCENT_PURPLE}>
                    <SignIntersection style={S.statIcon} />
                    <div style={S.statValue}>{trafficSummary.incomingLanes}</div>
                    <div style={S.statLabel}>{t('LanesShort', 'Lanes')}</div>
                  </StatBox>
                </div>

                {/* 2. PHASENMUSTER SEKTION */}
                {dropdownItem && patternOptions.length > 0 && (
                  <div style={S.patternSection}>
                    <div style={S.sectionTitle}>{t('PhasePattern', 'Phase Pattern')}</div>
                    <div style={S.patternGrid}>
                      {standardPatterns.map((opt) => {
                      const labelText = t(opt.label, opt.label);
                      const fontSize = getPatternFontSize(labelText, standardPatterns.length);
                      const tooltipKey = getPatternTooltipKey(opt.label);
                      const tooltipText = t(tooltipKey, '');
                      return (
                        <PatternTile
                          key={opt.value}
                          $isActive={selectedPattern === opt.value}
                          onClick={() => handlePatternSelect(opt.value)}
                          onMouseEnter={() => tooltipText && handleInfoHover(tooltipText)}
                          onMouseLeave={handleInfoLeave}
                          style={{ flex: '1 1 0%', minWidth: 0 }}
                        >
                          <span style={m(S.patternLabel, { fontSize }, selectedPattern === opt.value && S.patternLabelActive)}>
                            {labelText}
                          </span>
                          {selectedPattern === opt.value && <div style={S.patternIndicator} />}
                        </PatternTile>
                      );
                    })}
                    </div>
                    {customPhaseOption && (
                      <div style={S.customPhaseWrapper}>
                        <CustomPhaseButton
                          $isActive={selectedPattern === customPhaseOption.value}
                          onClick={() => handlePatternSelect(customPhaseOption.value)}
                        >
                          <div style={m(
                            S.customPhaseIcon,
                            selectedPattern === customPhaseOption.value && S.customPhaseIconActive
                          )}>
                            <Tune />
                          </div>
                          <div style={S.customPhaseContent}>
                            <span style={m(
                              S.customPhaseTitle,
                              selectedPattern === customPhaseOption.value && S.customPhaseTitleActive
                            )}>
                              {t('CustomPhaseEditor', 'Edit Custom Phases')}
                            </span>
                            <span style={S.customPhaseSubtitle}>
                              {t('CustomPhaseDesc', 'Full manual control')}
                            </span>
                          </div>
                          {selectedPattern === customPhaseOption.value && (
                            <div style={S.customPhaseInfoActive} />
                          )}
                          {selectedPattern === customPhaseOption.value && (
                            <div style={S.patternIndicator} />
                          )}
                        </CustomPhaseButton>
                      </div>
                    )}
                  </div>
                )}

                {/* V420.29: PHASEN-REIHENFOLGE SEKTION
                    V443.1 [1]: Bei aktiver Selbstjustierung sind BEIDE Kacheln gesperrt
                    (analog GW) — die Automatik erzwingt Sequential zur Laufzeit, der
                    gespeicherte User-Flag ist eingefroren und gilt erst nach der
                    Deaktivierung wieder. Banner darunter erklärt das. */}
                {isCustomPhase && (
                  <div style={S.patternSection}>
                    <div style={S.sectionTitle}>{t('PhaseMode', 'Phase Mode')}</div>
                    <div style={S.patternGrid}>
                      <PatternTile
                        $isActive={!useSequentialPhases}
                        onClick={() => !isGreenWaveForced && !isDynPhaseActive && handlePhaseModeChange(false)}
                        onMouseEnter={() => handleInfoHover(isDynPhaseActive && !isGreenWaveForced
                          /* V443.1 [1]-Nachzug (Zessons): der gesperrte Zustand erklärt sich
                             selbst — WARUM Standard hier nicht geht (Messfenster brauchen
                             feste Reihenfolge) statt nur des normalen Modus-Tooltips. */
                          ? t('DynPhase_StandardLockedHover', 'Not selectable: the automation needs a fixed phase order for clean measurements. Your saved choice applies again after deactivation.')
                          : t('LegacyModeTooltip', 'Phases switch based on priority - waiting vehicles and pedestrians determine the next phase.'))}
                        onMouseLeave={handleInfoLeave}
                        style={m({ flex: '1 1 0%', minWidth: 0 }, (isGreenWaveForced || isDynPhaseActive) && { opacity: 0.5, cursor: 'not-allowed' })}
                      >
                        {/* V443.15 A1: Standard-Icon — Verzweigung mit gewaehltem Ast */}
                        <svg width="24" height="24" viewBox="0 0 18 18" fill="none" style={{ marginBottom: '3rem' }}>
                          <path d="M2 9.5 L6.5 9.5" stroke={!useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.5" strokeLinecap="round" />
                          <path d="M6.5 9.5 C 9 9.5, 9.5 5, 12 5 L13.6 5" stroke={!useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.5" strokeLinecap="round" />
                          <path d="M12 3.4 L14.2 5 L12 6.6" stroke={!useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round" />
                          <path d="M6.5 9.5 L11.5 9.5" stroke={!useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.3" strokeLinecap="round" opacity="0.4" />
                          <path d="M6.5 9.5 C 9 9.5, 9.5 14, 12 14" stroke={!useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.3" strokeLinecap="round" opacity="0.4" />
                        </svg>
                        <span style={m(S.patternLabel, { fontSize: '9rem', fontWeight: 500 }, !useSequentialPhases && S.patternLabelActive)}>
                          {t('PhaseModeStandard', 'Standard')}
                        </span>
                        {!useSequentialPhases && <div style={S.patternIndicator} />}
                      </PatternTile>
                      <PatternTile
                        $isActive={useSequentialPhases}
                        onClick={() => !isGreenWaveForced && !isDynPhaseActive && handlePhaseModeChange(true)}
                        onMouseEnter={() => handleInfoHover(t('SequentialModeTooltip', 'Phases run in order: 1 > 2 > 3 > 4 > 1... Required for Green Wave.'))}
                        onMouseLeave={handleInfoLeave}
                        style={m({ flex: '1 1 0%', minWidth: 0 }, (isGreenWaveForced || isDynPhaseActive) && { opacity: 0.5, cursor: 'not-allowed' })}
                      >
                        {/* V443.15 A2: Sequential-Icon — Ring mit 4 Stationen */}
                        <svg width="24" height="24" viewBox="0 0 18 18" fill="none" style={{ marginBottom: '3rem' }}>
                          <path d="M11.25 3.44 A 6 6 0 0 1 14.56 6.75" stroke={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.4" strokeLinecap="round" />
                          <path d="M14.56 11.25 A 6 6 0 0 1 11.25 14.56" stroke={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.4" strokeLinecap="round" />
                          <path d="M6.75 14.56 A 6 6 0 0 1 3.44 11.25" stroke={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.4" strokeLinecap="round" />
                          <path d="M3.44 6.75 A 6 6 0 0 1 6.75 3.44" stroke={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.4" strokeLinecap="round" />
                          <path d="M5.33 5.31 L6.75 3.44 L4.45 3.07" stroke={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
                          <circle cx="9" cy="3" r="1.3" fill={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} />
                          <circle cx="15" cy="9" r="1.3" fill={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} />
                          <circle cx="9" cy="15" r="1.3" fill={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} />
                          <circle cx="3" cy="9" r="1.3" fill={useSequentialPhases ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.6)'} />
                        </svg>
                        <span style={m(S.patternLabel, { fontSize: '9rem', fontWeight: 500 }, useSequentialPhases && S.patternLabelActive)}>
                          {t('PhaseModeSequential', 'Sequential')}
                        </span>
                        {useSequentialPhases && <div style={S.patternIndicator} />}
                      </PatternTile>
                    </div>
                    {isGreenWaveForced && (
                      <div style={{
                        marginTop: '10rem',
                        padding: '10rem 12rem',
                        background: 'rgba(50, 180, 110, 0.12)',
                        border: '1rem solid rgba(50, 180, 110, 0.3)',
                        color: 'rgba(50, 180, 110, 1)',
                        fontSize: '12rem',
                        fontWeight: 500,
                        display: 'flex',
                        flexDirection: 'row' as const,
                        alignItems: 'center'
                      }}>
                        <div style={{ width: '16rem', height: '16rem', marginRight: '10rem', flexShrink: 0 }}>
                          <GreenWaveInfoIcon />
                        </div>
                        <span>{t('GreenWaveForcesSequential', 'Green Wave requires sequential mode')}</span>
                      </div>
                    )}
                    {/* V442.96 (Zessons [5]): Aktive Selbstjustierung erzwingt zur Laufzeit
                        die sequenzielle Reihenfolge (CustomStateMachine.GetNextSignalGroup)
                        — die User-Wahl bleibt gespeichert und gilt nach Deaktivierung
                        wieder. Banner analog zum GW-Hinweis darüber.
                        V443.1 [1]: Banner IMMER bei aktiver Automatik (auch wenn der
                        User-Flag bereits Sequential ist) — er begründet jetzt zusätzlich
                        die gesperrten Kacheln darüber. */}
                    {!isGreenWaveForced && isDynPhaseActive && (
                      <div style={{
                        marginTop: '10rem',
                        padding: '10rem 12rem',
                        background: 'rgba(50, 180, 110, 0.12)',
                        border: '1rem solid rgba(50, 180, 110, 0.3)',
                        color: 'rgba(50, 180, 110, 1)',
                        fontSize: '12rem',
                        fontWeight: 500,
                        display: 'flex',
                        flexDirection: 'row' as const,
                        alignItems: 'center'
                      }}>
                        <div style={{ width: '16rem', height: '16rem', marginRight: '10rem', flexShrink: 0 }}>
                          <GreenWaveInfoIcon />
                        </div>
                        <span>{t('DynPhaseForcesSequential', 'Self-adjusting phases run in sequential order while active')}</span>
                      </div>
                    )}
                  </div>
                )}

                {/* 3. KREUZUNGSOPTIONEN */}
                {checkboxItems.length > 0 && (
                  <div style={S.optionsSection}>
                    <div style={S.sectionTitle}>{t('Options', 'Options')}</div>
                    <div style={S.optionsContainer}>
                    <OptionsGrid>
                      {checkboxItems.map((item, idx) => {
                        const shortLabel = getOptionShortLabel(item.label, getString, locale);
                        const optionFontSize = getOptionFontSize(shortLabel);
                        return (
                          <OptionTile
                            key={idx}
                            $isActive={item.isChecked}
                            onClick={() => handleOptionToggle(item)}
                            onMouseEnter={() => handleInfoHover(t(item.label))}
                            onMouseLeave={handleInfoLeave}
                          >
                            <div style={m(S.optionIcon, item.isChecked && S.optionIconActive)}>
                              {getOptionIcon(item.label)}
                            </div>
                            <span style={m(S.optionLabel, { fontSize: optionFontSize }, item.isChecked && S.optionLabelActive)}>
                              {shortLabel}
                            </span>
                          </OptionTile>
                        );
                      })}
                    </OptionsGrid>
                    </div>
                  </div>
                )}

                {/* 6. GRUENE WELLE BUTTON — V442.92: zusaetzlich gesperrt bei aktiver
                    Selbstjustierung (harte Exklusivitaet, eigener Hover-Text erklaert
                    warum). gwBlockedByDynPhase VOR gwDisabled prueft: das Backend
                    liefert im DynPhase-Fall ebenfalls value="disabled" (zentrales
                    Gate fuer alle Button-Instanzen) — der spezifische Grund-Text
                    muss den generischen Pattern-Text trotzdem gewinnen. */}
                {greenWaveBtn && (
                  <GWButton
                    $disabled={gwDisabled || gwBlockedByDynPhase}
                    onClick={() => !gwDisabled && !gwBlockedByDynPhase && onOpenGreenWave?.()}
                    onMouseEnter={() => handleInfoHover(gwBlockedByDynPhase
                      ? t('GreenWaveBlockedDynPhaseTooltip', 'Not available: self-adjusting phases are active. Deactivate the automation first.')
                      : gwDisabled
                        ? t('GreenWaveDisabledTooltip', 'Only available with custom phases')
                        : t('GreenWaveTooltip', 'Configure green wave')
                    )}
                    onMouseLeave={handleInfoLeave}
                  >
                    {t('GreenWaveButton', 'Green Wave')}
                  </GWButton>
                )}

                {/* 7. SPEICHERN BUTTON */}
                <SaveButton onClick={handleSave}>
                  {t('Save', 'Save')}
                </SaveButton>
              </>
            )}

            {/* ======== TAB: STATISTICS ======== */}
            {activeTab === 'statistics' && trafficSummary && (
              <>
            {/* V420.15: Current Phase Stats Card */}
            <PhaseStatsCard>
              <PhaseStatsHeader>
                <PhaseStatsTitle>{t('CurrentPhase', 'Current Phase')}</PhaseStatsTitle>
              </PhaseStatsHeader>

              {hasPhaseData ? (
                <>
                  <PhaseStatsRow>
                    <div style={m(S.phaseStatBoxLeft, { cursor: 'help' })}
                      onMouseEnter={() => handleInfoHover(t('TimerTooltip', 'Elapsed time / target duration of the current phase.'))}
                      onMouseLeave={handleInfoLeave}>
                      <div style={S.phaseStatBoxIcon}><ClockIcon /></div>
                      <div style={m(S.phaseStatBoxValue, timerFontStyle)}>
                        {timerText}
                      </div>
                      <div style={S.phaseStatBoxLabel}>{t('Timer', 'Timer')}</div>
                    </div>
                    <div style={m(S.phaseStatBox, { cursor: 'help' })}
                      onMouseEnter={() => handleInfoHover(t('PhaseTooltip', 'Currently active phase number / total configured phases.'))}
                      onMouseLeave={handleInfoLeave}>
                      <div style={S.phaseStatBoxIcon}><LayersIcon /></div>
                      <div style={m(S.phaseStatBoxValue, phaseFontStyle)}>
                        {phaseText}
                      </div>
                      <div style={S.phaseStatBoxLabel}>{t('Phase', 'Phase')}</div>
                    </div>
                  </PhaseStatsRow>

                  <PhaseStatTileRow>
                    <PhaseStatTile style={{ cursor: 'help' }}
                      onMouseEnter={() => handleInfoHover(t('PhasePriorityTooltip', 'Highest signal priority waiting for this phase (0/100/104/110).'))}
                      onMouseLeave={handleInfoLeave}>
                      <PhaseStatTileValue>{phasePriority}</PhaseStatTileValue>
                      <span style={m(S.phaseStatTileLabel, priorityLabelStyle)}>{priorityLabel}</span>
                    </PhaseStatTile>
                    <PhaseStatTile style={{ cursor: 'help' }}
                      onMouseEnter={() => handleInfoHover(t('PhaseLastRunTooltip', 'Phase switches since this phase was last active.'))}
                      onMouseLeave={handleInfoLeave}>
                      <PhaseStatTileValue>{phaseTurnsSinceLastRun}</PhaseStatTileValue>
                      <span style={m(S.phaseStatTileLabel, lastRunLabelStyle)}>{lastRunLabel}</span>
                    </PhaseStatTile>
                    <PhaseStatTile style={{ cursor: 'help' }}
                      onMouseEnter={() => handleInfoHover(t('PhaseCarFlowTooltip', 'Average traffic flow over the last 3 green cycles.'))}
                      onMouseLeave={handleInfoLeave}>
                      <PhaseStatTileValue>{(Math.round(phaseCarFlow * 100) / 100).toFixed(2)}</PhaseStatTileValue>
                      <span style={m(S.phaseStatTileLabel, carFlowLabelStyle)}>{carFlowLabel}</span>
                    </PhaseStatTile>
                    <PhaseStatTile style={{ cursor: 'help' }}
                      onMouseEnter={() => handleInfoHover(t('PhaseWeightedWaitingTooltip', 'Scheduling urgency for Standard mode phase selection.'))}
                      onMouseLeave={handleInfoLeave}>
                      <PhaseStatTileValue>{(Math.round(phaseWeightedWaiting * 100) / 100).toFixed(2)}</PhaseStatTileValue>
                      <span style={m(S.phaseStatTileLabel, weightedWaitingLabelStyle)}>{weightedWaitingLabel}</span>
                    </PhaseStatTile>
                  </PhaseStatTileRow>

                </>
              ) : (
                <div style={S.chartDisabled}>
                  <div style={S.chartDisabledText}>
                    {t('ChartRequiresCustomPhase', 'Only available with custom phases')}
                  </div>
                </div>
              )}
            </PhaseStatsCard>

                {/* Verkehrsfluss Card */}
                <div style={S.card}>
                  <div style={S.cardHeader}>
                    <div style={S.cardTitle}>{t('TrafficFlow', 'Traffic Flow')}</div>
                    <div style={m(S.flowBadge, getFlowBadgeStyle(flowStatus))}>
                      {flowStatus === 'disabled' ? '--' : flowStatus.toUpperCase()}
                    </div>
                  </div>

                  <div style={S.flowStatsRow}>
                    <FlowStatBox $disabled={!isCustomPhase} $position="first"
                      onMouseEnter={() => handleInfoHover(t('OnApproachTooltip', 'Vehicles on approach roads'))}
                      onMouseLeave={handleInfoLeave} style={{ cursor: 'help' }}>
                      <div style={m(S.flowStatIconWide, !isCustomPhase && S.flowStatIconWideDisabled)}>
                        <CarQueueIcon />
                      </div>
                      <div style={m(S.flowStatValue, !isCustomPhase && S.flowStatValueDisabled)}>
                        {isCustomPhase ? ts.waitingVehicles : '--'}
                      </div>
                      <div style={m(S.flowStatLabel, waitingLabelStyle)}>{waitingLabel}</div>
                    </FlowStatBox>
                    <FlowStatBox $disabled={!isCustomPhase} $position="middle"
                      onMouseEnter={() => handleInfoHover(t('PeakHourTooltip', 'Hour with highest throughput (24h)'))}
                      onMouseLeave={handleInfoLeave} style={{ cursor: 'help' }}>
                      <Clock style={m(S.flowStatIcon, !isCustomPhase && S.flowStatIconDisabled)} />
                      <div style={m(S.flowStatValue, !isCustomPhase && S.flowStatValueDisabled)}>
                        {isCustomPhase ? peakHourLabel : '--:--'}
                      </div>
                      <div style={m(S.flowStatLabel, peakLabelStyle)}>{peakLabel}</div>
                    </FlowStatBox>
                    <FlowStatBox $disabled={!isCustomPhase} $position="middle"
                      onMouseEnter={() => handleInfoHover(t('MaxVPHTooltip', 'Maximum throughput in 24h'))}
                      onMouseLeave={handleInfoLeave} style={{ cursor: 'help' }}>
                      <Car style={m(S.flowStatIcon, !isCustomPhase && S.flowStatIconDisabled)} />
                      <div style={m(S.flowStatValue, !isCustomPhase && S.flowStatValueDisabled)}>
                        {isCustomPhase && maxVPH > 0 ? Math.round(maxVPH).toLocaleString() : '--'}
                      </div>
                      <div style={m(S.flowStatLabel, maxVphLabelStyle)}>{maxVphLabel}</div>
                    </FlowStatBox>
                    <FlowStatBox $disabled={!isCustomPhase} $position="last"
                      onMouseEnter={() => handleInfoHover(t('OccupiedLanesTooltip', 'Occupied / Total incoming lanes'))}
                      onMouseLeave={handleInfoLeave} style={{ cursor: 'help' }}>
                      <div style={S.laneBarContainer}>
                        <LaneBar
                          occupied={isCustomPhase ? ts.occupiedLanes : 0}
                          total={ts.incomingLanes}
                          disabled={!isCustomPhase}
                        />
                      </div>
                      <div style={m(S.flowStatValue, !isCustomPhase && S.flowStatValueDisabled)}>
                        {isCustomPhase ? `${ts.occupiedLanes}/${ts.incomingLanes}` : '--'}
                      </div>
                      <div style={m(S.flowStatLabel, occupiedLabelStyle)}>{occupiedLabel}</div>
                    </FlowStatBox>
                  </div>

                  <FlowIndicator
                    $status={flowStatus === 'disabled' ? 'low' : flowStatus}
                    onMouseEnter={() => handleInfoHover(getFlowTooltip(flowStatus, t))}
                    onMouseLeave={handleInfoLeave}
                    style={{ cursor: 'help' }}
                  >
                    <FlowDot $status={flowStatus} />
                    <span>{flowStatus === 'disabled' ? t('NoData', 'No Data') : getFlowLabel(flowStatus, t)}</span>
                  </FlowIndicator>
                </div>

                {/* 24h Activity Chart — Sparkline */}
                <div style={S.card}>
                  <div style={S.cardHeader}>
                    <div style={S.cardTitle}>{t('Activity24h', '24h Activity')}</div>
                    {/* V426.01: Raw/Smooth Toggle — nur sichtbar wenn Daten vorhanden */}
                    {isCustomPhase && historyData.length > 0 && (
                      <ChartToggleWrapper onClick={handleChartToggle}
                        onMouseEnter={() => handleInfoHover(t('ChartToggleTooltip', 'Toggle between raw and smoothed chart view.'))}
                        onMouseLeave={handleInfoLeave}>
                        <ChartToggleOption $active={!effectiveSmoothed} style={{ fontSize: getToggleFontSize(t('ChartRaw', 'RAW')) }}>
                          {t('ChartRaw', 'RAW')}
                        </ChartToggleOption>
                        <ChartToggleOption $active={effectiveSmoothed} style={{ fontSize: getToggleFontSize(t('ChartSmooth', 'SMOOTH')) }}>
                          {t('ChartSmooth', 'SMOOTH')}
                        </ChartToggleOption>
                        <ChartToggleTrack $active={effectiveSmoothed}>
                          <ChartToggleKnob $active={effectiveSmoothed} />
                        </ChartToggleTrack>
                      </ChartToggleWrapper>
                    )}
                  </div>

                  {isCustomPhase && historyData.length > 0 ? (
                    <SparklineSection>
                      <SparklineRow>
                        <SparklineYAxis>
                          <span>{displayMaxVPH}</span>
                          <span style={{ opacity: 0.6 }}>{Math.round(displayMaxVPH / 2)}</span>
                          <span>0</span>
                        </SparklineYAxis>
                        <SparklineWrap>
                          <Sparkline
                            data={displayHistoryData.length > 0 ? [...displayHistoryData, currentVPH].slice(-48) : [currentVPH]}
                            smoothed={effectiveSmoothed}
                            color={WERDER_GREEN_LIGHT}
                            gradientId="traffic_24h_spark"
                            maxValue={displayMaxVPH > 0 ? displayMaxVPH : 1}
                            liveValue={currentVPH}
                          />
                        </SparklineWrap>
                      </SparklineRow>
                      <SparklineLabels>
                        <span>-24h</span>
                        <span>-18h</span>
                        <span>-12h</span>
                        <span>-6h</span>
                        <span>{t('Now', 'Now')}</span>
                      </SparklineLabels>
                    </SparklineSection>
                  ) : (
                    <div style={S.chartDisabled}>
                      <div style={S.chartDisabledText}>
                        {t('ChartRequiresCustomPhase', 'Only available with custom phases')}
                      </div>
                    </div>
                  )}
                </div>
              </>
            )}

            {/* ======== TAB: PHASES ======== */}
            {activeTab === 'phases' && (
              <>
                {/* V420.27.3: Hilfetext immer sichtbar, ueber dem Editor */}
                {isCustomPhase && (
                  <LaneAssignmentHint style={{ marginBottom: '12rem' }}>
                    <Tune style={{ width: '14rem', height: '14rem', marginRight: '8rem' }} />
                    {t('PhasesHelpText', 'Select a phase and click the direction arrows to assign lanes.')}
                  </LaneAssignmentHint>
                )}

                {/* V442.74: Selbstjustierende Phasen — REDESIGNED (Zessons-Anforderungen [1]-[3E])
                    V442.88: Eigener Sektions-Header statt DynPhase_ModeLabel — der Key benennt
                    (korrekt, s. Legacy-DynamicPhaseSection) das Label UEBER DEN MODUS-KACHELN;
                    hier steht der Header ueber der GESAMTEN Sektion inkl. Feature-Toggle. */}
                <div style={S.patternSection}>
                  <div style={S.sectionTitle}>{t('DynPhase_SectionTitle', 'Automatic Phase Durations')}</div>

                  {/* MasterCard: Feature-Toggle (eckig, Werder-Gruen).
                      V442.92: $disabled nur, wenn wirklich nichts bedienbar ist (das
                      AUSSCHALTEN bleibt bei mode>0 immer moeglich, s. Handler). Der
                      Hover erklaert im GW-gesperrten Zustand die harte Exklusivitaet
                      (neuer State DynPhase_HoverBlockedGW, Zessons [1]). */}
                  <DynPhaseMasterCard $active={isDynPhaseToggleOn} $disabled={isDynPhaseDisabled && !isDynPhaseActive}
                    onClick={handleDynPhaseToggle}
                    onMouseEnter={() => handleInfoHover(isGreenWaveForced && !isDynPhaseActive
                      ? t('DynPhase_HoverBlockedGW', 'Not available: this intersection is part of a green wave. Remove it from its sync group first.')
                      : t('DynPhase_HoverInfo',
                        'Adjusts phase durations automatically to measured traffic (8-90s). Your slider values are saved and restored on deactivation.'))}
                    onMouseLeave={handleInfoLeave}>
                    <div style={{ display: 'flex', flexDirection: 'row' as const, alignItems: 'center' }}>
                      <DynPhaseToggleTrack $active={isDynPhaseToggleOn}>
                        <DynPhaseToggleKnob $active={isDynPhaseToggleOn} />
                      </DynPhaseToggleTrack>
                      <div style={{ flex: '1 1 0%', minWidth: 0 }}>
                        <div style={{
                          fontSize: '12.5rem', fontWeight: 600, marginBottom: '3rem',
                          color: isDynPhaseToggleOn ? 'rgba(120, 230, 170, 1)' : TEXT_PRIMARY
                        }}>
                          {`${t('DynPhase_Title', 'Self-Adjusting Phases')} (Beta)`}
                        </div>
                        <div style={{ fontSize: '10rem', color: TEXT_SECONDARY, lineHeight: 1.35 }}>
                          {t('DynPhase_ActiveHint', 'Phase durations are automatically adjusted based on traffic conditions.')}
                        </div>
                      </div>
                      <div style={{
                        fontSize: '9rem', fontWeight: 600, textTransform: 'uppercase' as const,
                        letterSpacing: '0.5rem', padding: '4rem 8rem', marginLeft: '12rem', flexShrink: 0,
                        color: isDynPhaseToggleOn ? 'rgba(120, 230, 170, 1)' : TEXT_SECONDARY,
                        background: isDynPhaseToggleOn ? 'rgba(50, 180, 110, 0.15)' : 'rgba(255, 255, 255, 0.06)'
                      }}>
                        {isDynPhaseToggleOn ? t('DynPhase_On', 'ON') : t('DynPhase_Off', 'OFF')}
                      </div>
                    </div>
                  </DynPhaseMasterCard>

                  {/* Disabled-Hinweis — V443.4 (Zessons): der GW-Fall zeigt KEINEN
                      statischen Text mehr (brach nur die UI; die Erklärung liefert
                      der Master-Card-Hover DynPhase_HoverBlockedGW im Info-Header).
                      Der Pattern-Fall bleibt: ohne eigene Phasen gibt es keinen
                      Hover-Kontext, der die Sperre sonst erklären würde. */}
                  {(!isCustomPhase || customPhases.length === 0) && (
                    <div style={{ fontSize: '10rem', color: TEXT_DIM, padding: '6rem 14rem', marginBottom: '10rem' }}>
                      {t('DynPhase_DisabledPattern', 'Only available with custom phases.')}
                    </div>
                  )}

                  {/* V442.74: Mode-Buttons NEBENEINANDER (33.3% Breite, Jens [1]) */}
                  {isDynPhaseActive && !isDynPhaseDisabled && (
                    <>
                      <div style={{ display: 'flex', flexDirection: 'row' as const, marginBottom: '8rem' }}>
                        <DynPhaseModeBtn $active={dynamicPhaseMode === 1}
                          onClick={() => handleDynPhaseSetMode(1)}
                          onMouseEnter={() => handleInfoHover(t('DynPhase_CoarseHover',
                            'Calm adaptation: adjusts every 4 signal cycles. Ideal for stable traffic patterns.'))}
                          onMouseLeave={handleInfoLeave}>
                          {/* V442.96 (Zessons [3]): Reaktionsfrequenz-Welle — EIN weiter Bogen
                              = ruhige, seltene Anpassung (die Tacho-Nadeln lasen sich nicht
                              als Tempo-Stufen). Formsprache: schlanke Linie, TTE-Konvention. */}
                          <svg width="16" height="16" viewBox="0 0 18 18" fill="none" style={{ marginBottom: '4rem' } as React.CSSProperties}>
                            <path d="M2 11 Q 9 3.5, 16 11" stroke={dynamicPhaseMode === 1 ? 'rgba(120,230,170,1)' : 'rgba(255,255,255,0.6)'} strokeWidth="1.5" fill="none" strokeLinecap="round" />
                          </svg>
                          <div style={{
                            fontSize: '10rem', fontWeight: 600,
                            color: dynamicPhaseMode === 1 ? 'rgba(220, 255, 235, 0.95)' : TEXT_PRIMARY
                          }}>
                            {t('DynPhase_Coarse', 'Coarse')}
                          </div>
                        </DynPhaseModeBtn>
                        <div style={{ width: '4rem', flexShrink: 0 }} />
                        <DynPhaseModeBtn $active={dynamicPhaseMode === 2}
                          onClick={() => handleDynPhaseSetMode(2)}
                          onMouseEnter={() => handleInfoHover(t('DynPhase_StandardHover',
                            'Balanced adaptation: adjusts every 3 signal cycles. Recommended for most intersections.'))}
                          onMouseLeave={handleInfoLeave}>
                          {/* V442.96: Reaktionsfrequenz-Welle — eine volle Periode = ausgewogen */}
                          <svg width="16" height="16" viewBox="0 0 18 18" fill="none" style={{ marginBottom: '4rem' } as React.CSSProperties}>
                            <path d="M2 9 Q 5.5 3.5, 9 9 Q 12.5 14.5, 16 9" stroke={dynamicPhaseMode === 2 ? 'rgba(120,230,170,1)' : 'rgba(255,255,255,0.6)'} strokeWidth="1.5" fill="none" strokeLinecap="round" />
                          </svg>
                          <div style={{
                            fontSize: '10rem', fontWeight: 600,
                            color: dynamicPhaseMode === 2 ? 'rgba(220, 255, 235, 0.95)' : TEXT_PRIMARY
                          }}>
                            {t('DynPhase_Standard', 'Standard')}
                          </div>
                        </DynPhaseModeBtn>
                        <div style={{ width: '4rem', flexShrink: 0 }} />
                        <DynPhaseModeBtn $active={dynamicPhaseMode === 3}
                          onClick={() => handleDynPhaseSetMode(3)}
                          onMouseEnter={() => handleInfoHover(t('DynPhase_PreciseHover',
                            'Reactive adaptation: adjusts after every signal cycle. For intersections with rapidly changing traffic.'))}
                          onMouseLeave={handleInfoLeave}>
                          {/* V442.96: Reaktionsfrequenz-Welle — zwei enge Perioden = reaktiv */}
                          <svg width="16" height="16" viewBox="0 0 18 18" fill="none" style={{ marginBottom: '4rem' } as React.CSSProperties}>
                            <path d="M2 9 Q 3.75 4.5, 5.5 9 Q 7.25 13.5, 9 9 Q 10.75 4.5, 12.5 9 Q 14.25 13.5, 16 9" stroke={dynamicPhaseMode === 3 ? 'rgba(120,230,170,1)' : 'rgba(255,255,255,0.6)'} strokeWidth="1.5" fill="none" strokeLinecap="round" />
                          </svg>
                          <div style={{
                            fontSize: '10rem', fontWeight: 600,
                            color: dynamicPhaseMode === 3 ? 'rgba(220, 255, 235, 0.95)' : TEXT_PRIMARY
                          }}>
                            {t('DynPhase_Precise', 'Precise')}
                          </div>
                        </DynPhaseModeBtn>
                      </div>

                      {/* V442.96 (Zessons [3]): Status-Karte NEU — Auge-Icon statt
                          "Beobachtet"-Text, Reset-Button oben rechts (Zessons [7]),
                          "Letzte Anpassung" als Kachel-Historie (neue links, ältere
                          verblassen nach rechts), Status als eigene pulsierende Kachel
                          unten rechts; die Erklärtexte wandern in die Info-Header-Hover.
                          TTE-Konvention: flat, uniform border, eckig. */}
                      <div style={{
                        display: 'flex', flexDirection: 'column' as const,
                        border: '1rem solid rgba(255,255,255,0.08)',
                        padding: '8rem 10rem', marginBottom: '6rem',
                      }}>
                        {/* V443.5 (Zessons-Testrunde): Kopfzeile UMGEBAUT —
                            Status-Kachel (Aktiv/Kalibrierung) wandert in die Kopfzeile LINKS neben
                            den Zyklus-Zaehler (dort ist sie immer sichtbar und erklaert den Zustand
                            unmittelbar). Reset-Button wandert nach unten rechts (s.u.) und bekommt
                            Hover-/Click-Indikatoren (vorher starr). */}
                        {dynPhaseWindow.changesNeeded > 0 && (
                          <>
                            <div style={{
                              display: 'flex', flexDirection: 'row' as const, alignItems: 'center',
                              marginBottom: '4rem', fontSize: '9.5rem', color: TEXT_SECONDARY
                            }}>
                              {/* Status-Kachel (vorher unten rechts) — jetzt in der Kopfzeile */}
                              <div style={{
                                display: 'flex', flexDirection: 'row' as const, alignItems: 'center',
                                padding: '3rem 7rem', marginRight: '8rem', flexShrink: 0,
                                background: dynPhaseCalibrated ? 'rgba(50, 180, 110, 0.12)' : 'rgba(245, 158, 11, 0.10)',
                                border: `1rem solid ${dynPhaseCalibrated ? 'rgba(50, 180, 110, 0.35)' : 'rgba(245, 158, 11, 0.30)'}`
                              }}
                                onMouseEnter={() => handleInfoHover(dynPhaseCalibrated
                                  ? t('DynPhase_ActiveDetail', 'Adjusts the phase durations after every completed observation window.')
                                  : t('DynPhase_CalibrationHover', 'Calibration: the first 3 rounds observe one cycle each and adjust quickly — after that the chosen mode sets the pace.'))}
                                onMouseLeave={handleInfoLeave}>
                                <div style={{
                                  width: '6rem', height: '6rem', flexShrink: 0, marginRight: '5rem',
                                  background: dynPhaseCalibrated ? 'rgba(80, 200, 140, 1)' : 'rgba(245, 158, 11, 1)',
                                  animation: 'tteDynPhasePulse 2s ease-in-out infinite'
                                } as React.CSSProperties} />
                                <div style={{
                                  fontSize: '9rem', fontWeight: 600, letterSpacing: '0.3rem',
                                  color: dynPhaseCalibrated ? 'rgba(120, 230, 170, 1)' : 'rgba(245, 180, 60, 1)'
                                }}>
                                  {dynPhaseCalibrated
                                    ? t('DynPhase_Active', 'Active')
                                    : `${t('DynPhase_Progress', 'Calibration')} ${Math.min(dynPhaseData.round + 1, dynPhaseData.calibrationRounds)}/${dynPhaseData.calibrationRounds}`}
                                </div>
                              </div>
                              {/* V443.16 [6]: Auge+Zyklus-Text nach unten links verschoben — hier nur Spacer */}
                              <div style={{ flex: '1 1 0%' }} />
                              <div style={{ flexShrink: 0, fontSize: '9rem', color: TEXT_DIM }}>
                                {`${dynPhaseWindow.changes}/${dynPhaseWindow.changesNeeded}`}
                              </div>
                            </div>
                            <div style={{ display: 'flex', flexDirection: 'row' as const, marginBottom: '6rem' }}>
                              {Array.from({ length: dynPhaseWindow.changesNeeded }, (_, i) => (
                                <div key={i} style={{
                                  flex: '1 1 0%',
                                  height: '3rem',
                                  marginRight: i < dynPhaseWindow.changesNeeded - 1
                                    ? (dynPhaseWindow.changesNeeded > 20 ? '1rem' : '2rem') : '0rem',
                                  background: i < dynPhaseWindow.changes
                                    ? (dynPhaseCalibrated ? WERDER_GREEN : 'rgba(50, 180, 110, 0.6)')
                                    : 'rgba(255, 255, 255, 0.06)',
                                }} />
                              ))}
                            </div>
                          </>
                        )}

                        {/* V442.89: Kein-Spielraum-Hinweis — die letzte Berechnung fand ALLE
                            Phasen an ihren Min/Max-Grenzen geclampt. Seit dem V442.90-Takeover
                            (Automatik-Band 8/90) praktisch nur noch Regressions-Netz: User-Minima
                            koennen das Budget nicht mehr fressen; keine Handlungsanweisung im
                            Text, die Slider sind waehrend aktiv gesperrt (V442.91 Fallback-Fix).
                            Ehrliche Degradation sichtbar machen, statt dass die Automatik "tot"
                            wirkt. Ein Text-Node (Cohtml-Regel). */}
                        {/* V443.15: AllClamped-Hint differenziert — drei Ursachen:
                            (a) All phases locked (flexCount==0) — die Automatik hat nichts zu verteilen
                            (b) PED_FLOOR bindet bei wenig Verkehr (I-2) — alle auf Mindestdauer
                            (c) User-Limits binden (Bestand) — Band-Grenzen erreicht
                            Das Frontend kann (a) erkennen (excludeFromDynPhase pro Phase). (b)/(c) sind
                            am Backend unterscheidbar, aber das Flag ist ein einzelnes bool — generischer
                            Text fuer (b)+(c) ist ehrlicher als ein Spezialfall ohne Backend-Signal. */}
                        {dynPhaseData.allClamped && (() => {
                          const lockedCount = isDynPhaseActive
                            ? customPhases.filter(p => (p as any).excludeFromDynPhase).length : 0;
                          const allLocked = lockedCount === customPhases.length && customPhases.length > 0;
                          // V443.15 F-A FIX (Fable-Audit): eigener Key fuer All-Locked —
                          // AllOnFloorHint existiert in allen 15 Sprachen, der Fallback-Text
                          // "All phases excluded" wurde nie angezeigt (t() findet den Key).
                          const hint = allLocked
                            ? t('DynPhase_AllLockedHint', 'All phases excluded — the automation has nothing left to adjust.')
                            : lockedCount > 0
                              ? t('DynPhase_LimitedHint', 'No room to adjust: the remaining phases sit at the automation band limits.')
                              : t('DynPhase_AllOnFloorHint', 'All phases at minimum duration — the automation distributes evenly at low traffic.');
                          return (
                            <div style={{
                              marginBottom: '6rem', fontSize: '9.5rem', lineHeight: 1.35,
                              color: 'rgba(245, 158, 11, 0.9)'
                            }}>
                              {hint}
                            </div>
                          );
                        })()}

                        {/* V442.96 (Zessons [3]): Anpassungs-HISTORIE als Kachel-Reihe — feste
                            Kachelgröße, neue Runden schieben links hinein, ältere verblassen
                            nach rechts (opacity nach Runden-Alter) und laufen aus der Reihe.
                            Impuls-Icon statt "Letzte Anpassung:"-Text; Erklärung im Hover.
                            V443.1 [2]: Daten kommen aus dem Backend-Chip-Log (lückenlos,
                            Panel-State-fest); neutrale "±0s"-Kachel = Runde lief ohne
                            nennenswerte Änderung (quiet-Marker). Delta ist backend-seitig
                            bereits ganzzahlig gerundet (Kriterium ≠0 = eine Formelquelle).
                            Template-String = EIN Text-Node je Kachel (Cohtml-Regel). */}
                        {dynPhaseChipHistory.length > 0 && (
                          <div style={{
                            display: 'flex', flexDirection: 'row' as const, alignItems: 'center',
                            marginBottom: '6rem', overflow: 'hidden'
                          }}
                            onMouseEnter={() => handleInfoHover(t('DynPhase_ActivityHover', 'Recent adjustments, newest on the left. Green = phase extended, amber = shortened, grey = round without change.'))}
                            onMouseLeave={handleInfoLeave}>
                            {/* V443.16: Impuls-SVG ENTFERNT (Zessons: verschiebt nur visuell,
                                Chips sollen bündig an der Kante stehen wie die anderen Elemente). */}
                            {dynPhaseChipHistory.map((c) => (
                              <div key={c.key} style={{
                                flexShrink: 0, width: '52rem', marginRight: '4rem',
                                padding: '3rem 0', textAlign: 'center' as const,
                                fontSize: '9.5rem', fontWeight: 600,
                                opacity: Math.max(0.35, 1 - c.age * 0.18),
                                color: c.quiet ? 'rgba(255, 255, 255, 0.45)' : c.delta > 0 ? 'rgba(120, 230, 170, 0.95)' : 'rgba(245, 158, 11, 0.95)',
                                background: c.quiet ? 'rgba(255, 255, 255, 0.04)' : c.delta > 0 ? 'rgba(50, 180, 110, 0.10)' : 'rgba(245, 158, 11, 0.08)',
                                border: `1rem solid ${c.quiet ? 'rgba(255, 255, 255, 0.10)' : c.delta > 0 ? 'rgba(50, 180, 110, 0.30)' : 'rgba(245, 158, 11, 0.25)'}`
                              }}>
                                {/* V442.86: abs VOR round — Math.round(-0.5) ist 0, ergab "-0s" */}
                                {c.quiet ? '±0s' : `P${c.idx + 1} ${c.delta > 0 ? '+' : '-'}${Math.round(Math.abs(c.delta))}s`}
                              </div>
                            ))}
                          </div>
                        )}

                        {/* V443.5 (Zessons): Reset-Button nach UNTEN RECHTS (vorher oben
                            rechts in der Kopfzeile — dort war er eingequetscht und starr).
                            Jetzt mit Hover-Indikator (hellerer Hintergrund + Icon-Farbe)
                            und Click-Indikator (opacity-Absenkung). Kein CSS-transition
                            (Cohtml-Konvention). TTE-Konvention: eckig, uniform border. */}
                        <div style={{ display: 'flex', flexDirection: 'row' as const, justifyContent: 'space-between', alignItems: 'center' }}>
                          {/* V443.16 [6]+[6b]: Justier-Icon + "Feinjustierung läuft" unten links */}
                          <div style={{ display: 'flex', flexDirection: 'row' as const, alignItems: 'center', minWidth: 0 }}
                            onMouseEnter={() => handleInfoHover(t('DynPhase_WindowHover', 'The observation window: each segment is one phase start. Once every phase completed its cycles, the durations are adjusted.'))}
                            onMouseLeave={handleInfoLeave}>
                            {/* Justier-Slider Icon (3 Bahnen + Werder-Punkte) */}
                            <svg width="20" height="20" viewBox="0 0 18 18" fill="none" style={{ marginRight: '6rem', flexShrink: 0 }}>
                              <path d="M2.5 4.5 L15.5 4.5" stroke="rgba(255,255,255,0.35)" strokeWidth="1.3" strokeLinecap="round" />
                              <path d="M2.5 9 L15.5 9" stroke="rgba(255,255,255,0.35)" strokeWidth="1.3" strokeLinecap="round" />
                              <path d="M2.5 13.5 L15.5 13.5" stroke="rgba(255,255,255,0.35)" strokeWidth="1.3" strokeLinecap="round" />
                              <circle cx="11.5" cy="4.5" r="2" fill="rgba(120,230,170,1)" />
                              <circle cx="5.5" cy="9" r="2" fill="rgba(120,230,170,1)" />
                              <circle cx="12.5" cy="13.5" r="2" fill="rgba(120,230,170,1)" />
                            </svg>
                            <div style={{ fontSize: '9.5rem', color: TEXT_SECONDARY, whiteSpace: 'nowrap' as const }}>
                              {dynPhaseWindow.cycles > 1
                                ? `${t('DynPhase_Cycle', 'Zyklus')} ${dynPhaseWindow.currentCycle}/${dynPhaseWindow.cycles}`
                                : (dynPhaseCalibrated
                                    ? t('DynPhase_Tuning', 'Feinjustierung läuft')
                                    : `${t('DynPhase_Cycle', 'Zyklus')} ${dynPhaseWindow.currentCycle}/${dynPhaseWindow.cycles}`)}
                            </div>
                          </div>
                          <div style={{
                            display: 'flex', flexDirection: 'row' as const, alignItems: 'center',
                            padding: '4rem 10rem', flexShrink: 0, cursor: 'pointer',
                            background: 'rgba(255,255,255,0.05)',
                            border: '1rem solid rgba(255,255,255,0.10)'
                          }}
                            onClick={handleDynPhaseResetLearning}
                            onMouseEnter={(e: any) => {
                              handleInfoHover(t('DynPhase_ResetHover', 'Start a fresh measurement: discards the learned durations and calibration of this intersection and observes from scratch.'));
                              if (e.currentTarget) { e.currentTarget.style.background = 'rgba(255,255,255,0.12)'; }
                            }}
                            onMouseLeave={(e: any) => {
                              handleInfoLeave();
                              if (e.currentTarget) { e.currentTarget.style.background = 'rgba(255,255,255,0.05)'; }
                            }}
                            onMouseDown={(e: any) => { if (e.currentTarget) e.currentTarget.style.opacity = '0.7'; }}
                            onMouseUp={(e: any) => { if (e.currentTarget) e.currentTarget.style.opacity = '1'; }}>
                            <svg width="12" height="12" viewBox="0 0 18 18" fill="none" style={{ marginRight: '6rem', flexShrink: 0 } as React.CSSProperties}>
                              <path d="M14.6 9 A 5.6 5.6 0 1 1 12.6 4.7" stroke="rgba(255,255,255,0.7)" strokeWidth="1.5" fill="none" strokeLinecap="round" />
                              <path d="M12.6 1.6 L12.6 4.9 L15.9 4.9" stroke="rgba(255,255,255,0.7)" strokeWidth="1.5" fill="none" strokeLinecap="round" />
                            </svg>
                            <div style={{ fontSize: '9rem', fontWeight: 600, letterSpacing: '0.3rem', color: 'rgba(255,255,255,0.7)' }}>
                              {t('DynPhase_ResetShort', 'Reset')}
                            </div>
                          </div>
                        </div>
                      </div>
                    </>
                  )}
                </div>

              <div style={S.card}>
                <div style={S.cardTitle}>{t('PhasesEditor', 'Phases Editor')}</div>

                {/* V420.27: Copy/Paste Toolbar — V421.03: Immer sichtbar für Paste-Funktion */}
                {isCustomPhase && (
                  <PhaseToolbar>
                    <ToolbarCheckbox $checked={allPhasesSelected} $indeterminate={somePhasesSelected} onClick={handleSelectAllPhases}
                      onMouseEnter={() => handleInfoHover(t('SelectAllHover', 'Select or deselect all phases for copy/delete.'))}
                      onMouseLeave={handleInfoLeave}>
                      {allPhasesSelected && <CheckmarkIcon />}
                      {somePhasesSelected && <MinusIcon />}
                    </ToolbarCheckbox>
                    <ToolbarLabel>
                      {selectedPhases.size > 0
                        ? t('PhasesSelected', '{0} selected').replace('{0}', String(selectedPhases.size))
                        : t('SelectPhases', 'Select phases')}
                    </ToolbarLabel>
                    <ToolbarSeparator />
                    <Tooltip position="bottom" tooltip={t('CopyPhasesTooltip', 'Copy selected phases')}>
                      <ToolbarButton $disabled={noPhasesSelected} onClick={handleCopyPhases}>
                        <CopyIcon />
                      </ToolbarButton>
                    </Tooltip>
                    <Tooltip position="bottom" tooltip={t('PastePhasesTooltip', 'Paste phases')}>
                      <ToolbarButton $disabled={clipboardCount <= 0} onClick={handlePastePhases}>
                        <PasteIcon />
                      </ToolbarButton>
                    </Tooltip>
                    <Tooltip position="bottom" tooltip={t('DeleteSelectedPhasesTooltip', 'Delete selected phases')}>
                      <ToolbarButton $disabled={noPhasesSelected} $danger onClick={handleBulkDeleteClick}>
                        <Delete style={{ width: '16rem', height: '16rem' }} />
                      </ToolbarButton>
                    </Tooltip>
                    {clipboardCount > 0 && (
                      <ClipboardBadge>
                        {t('ClipboardCount', '{0} in clipboard').replace('{0}', String(clipboardCount))}
                      </ClipboardBadge>
                    )}
                  </PhaseToolbar>
                )}

                {/* V420.27.3: Trenner nach Toolbar — V421.03: Immer sichtbar */}
                {isCustomPhase && (
                  <ToolbarDivider />
                )}

                {!isCustomPhase && (
                  <NoPhaseHint>
                    {t('PhasesRequireCustomPhase', 'Phase editor only available with custom phases')}
                  </NoPhaseHint>
                )}

                {isCustomPhase && customPhases.length === 0 && (
                  <NoPhaseHint>
                    {t('NoPhasesYet', 'No phases defined yet')}
                  </NoPhaseHint>
                )}

                {isCustomPhase && customPhases.map((phase, idx) => {
                  const isActive = phase.currentSignalGroup === idx + 1;
                  const isEditing = activeEditingIndex === idx;
                  const isExpanded = isEditing;
                  // V442.85: targetDuration ist in beiden Modi bereits der GELEBTE
                  // Endwert (kein Faktor danach — sonst wuerde der 90s-Deckel umgangen).
                  // V442.90: Waehrend aktiv liegt er im Automatik-Band [8, 90], die
                  // Anzeige-Clamp darunter ist dann ein No-op; im Vanilla-Modus steckt
                  // der Multiplikator schon im Wert.
                  const dynAwareTarget = phase.targetDuration;
                  const effectiveTarget = Math.min(Math.max(dynAwareTarget, phase.minimumDuration), phase.maximumDuration);
                  // V442.76: DynPhase trend since the last calculation round (>= 1s to show)
                  // V442.87: rendered as a standalone value chip left of the badge (abs
                  // BEFORE round — Math.round(-0.5) is 0, would read "-0s").
                  const phaseTrend = isDynPhaseToggleOn ? ((phase as any).targetDelta ?? 0) : 0;
                  const isPhaseLockedFromDynPhase = isDynPhaseActive && ((phase as any).excludeFromDynPhase ?? false);
                  // V443.15: locked phases have no automation trend — showing a stale delta
                  // from before the lock would be misleading (V-3 ghost chip prevention).
                  const trendChip = !isPhaseLockedFromDynPhase && Math.abs(phaseTrend) >= 1
                    ? <TrendChip $up={phaseTrend > 0}>{`${phaseTrend > 0 ? '+' : '-'}${Math.round(Math.abs(phaseTrend))}s`}</TrendChip>
                    : null;

                  return (
                    <PhaseCard
                      key={idx}
                      $isActive={isActive}
                      $isEditing={isEditing}
                      onClick={() => handleEditPhase(idx)}
                    >
                      <PhaseHeader>
                        <PhaseCheckbox
                          $checked={selectedPhases.has(idx)}
                          onClick={(e) => handleTogglePhaseSelect(idx, e)}
                        >
                          {selectedPhases.has(idx) && <CheckmarkIcon />}
                        </PhaseCheckbox>
                        {/* V443.15 C4: Phase-Nummer als eckiges farbiges Badge statt "Phase #X" Text.
                            Traegt die Zustandsfarbe die vorher am verbotenen border-left hing (C5.1).
                            Sprachneutral (nur Zahl), stabil bei #10-#16, sichtbar auch zugeklappt. */}
                        <div style={{
                          width: '22rem', height: '22rem', display: 'flex', alignItems: 'center',
                          justifyContent: 'center', flexShrink: 0, marginRight: '8rem',
                          fontSize: '11rem', fontWeight: 700,
                          background: isEditing ? 'rgba(30, 144, 83, 0.3)' : isActive ? 'rgba(80, 160, 220, 0.25)' : 'rgba(255, 255, 255, 0.06)',
                          border: `1rem solid ${isEditing ? 'rgba(50, 180, 110, 0.7)' : isActive ? 'rgba(100, 180, 240, 0.6)' : 'rgba(255, 255, 255, 0.15)'}`,
                          color: isEditing ? 'rgba(120, 230, 170, 1)' : isActive ? 'rgba(180, 220, 255, 1)' : 'rgba(255, 255, 255, 0.9)',
                        }}>{idx + 1}</div>
                        {/* V443.15: Lock toggle — visible only when DynPhase is active. Sits between
                            title and trend/badge group (V442.87-konform: badges stay right-aligned).
                            Amber = TTE tone for deliberate automation special state. */}
                        {isDynPhaseActive && (
                          <PhaseLockToggle
                            $locked={isPhaseLockedFromDynPhase}
                            onClick={(e) => { e.stopPropagation(); handlePhaseParameterChange(idx, 'ExcludeFromDynPhase', 0); }}
                            onMouseEnter={() => handleInfoHover(isPhaseLockedFromDynPhase
                              ? t('DynPhase_UnlockHover', 'Hand this phase back to the automation.')
                              : t('DynPhase_LockHover', 'Exclude this phase: your min/max/target stay active, automation skips it.'))}
                            onMouseLeave={handleInfoLeave}
                          >
                            {isPhaseLockedFromDynPhase ? (
                              <svg width="13" height="13" viewBox="0 0 18 18" fill="none">
                                <rect x="3.5" y="8" width="11" height="7.5" stroke="rgba(245, 180, 60, 1)" strokeWidth="1.5" fill="none" />
                                <path d="M6 8 V5.5 A3 3 0 0 1 12 5.5 V8" stroke="rgba(245, 180, 60, 1)" strokeWidth="1.5" fill="none" strokeLinecap="round" />
                                <circle cx="9" cy="11.7" r="1.3" fill="rgba(245, 180, 60, 1)" />
                              </svg>
                            ) : (
                              <svg width="13" height="13" viewBox="0 0 18 18" fill="none">
                                <rect x="3.5" y="8" width="11" height="7.5" stroke="rgba(255, 255, 255, 0.40)" strokeWidth="1.5" fill="none" />
                                <path d="M6 8 V4.5 A3 3 0 0 1 12 4.5 V5.6" stroke="rgba(255, 255, 255, 0.40)" strokeWidth="1.5" fill="none" strokeLinecap="round" />
                              </svg>
                            )}
                          </PhaseLockToggle>
                        )}
                        {/* V443.15: Spacer — PhaseTitle (flex:1) ist weg, ohne Spacer verteilt
                            space-between die Elemente ueber die volle Breite mit Luecken. */}
                        <div style={{ flex: '1 1 0%' }} />
                        {trendChip}
                        {/* V443.15 C3: Stoppuhr-SVG + monospace Text, feste Badge-Breite */}
                        {isActive ? (
                          <TimerBadgeActive>
                            <svg width="15" height="15" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
                              <circle cx="9" cy="10" r="5.6" stroke="rgba(180, 220, 255, 1)" strokeWidth="1.4" />
                              <path d="M9 7 L9 10 L11.4 11.4" stroke="rgba(180, 220, 255, 1)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
                              <path d="M7.2 2.2 L10.8 2.2" stroke="rgba(180, 220, 255, 1)" strokeWidth="1.4" strokeLinecap="round" />
                              <path d="M9 2.2 L9 4.4" stroke="rgba(180, 220, 255, 1)" strokeWidth="1.4" strokeLinecap="round" />
                            </svg>
                            <div>{`${timerData.phaseTimers?.[idx] ?? 0}s / ${Math.round(effectiveTarget)}s`}</div>
                          </TimerBadgeActive>
                        ) : (
                          <TimerBadge>
                            <svg width="15" height="15" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
                              <circle cx="9" cy="10" r="5.6" stroke="rgba(255, 255, 255, 0.45)" strokeWidth="1.4" />
                              <path d="M9 7 L9 10 L11.4 11.4" stroke="rgba(255, 255, 255, 0.45)" strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
                              <path d="M7.2 2.2 L10.8 2.2" stroke="rgba(255, 255, 255, 0.45)" strokeWidth="1.4" strokeLinecap="round" />
                              <path d="M9 2.2 L9 4.4" stroke="rgba(255, 255, 255, 0.45)" strokeWidth="1.4" strokeLinecap="round" />
                            </svg>
                            <div>{`-- / ${Math.round(effectiveTarget)}s`}</div>
                          </TimerBadge>
                        )}
                      </PhaseHeader>

                      {isExpanded && (
                        <>
                          {/* V443.15 C2: Stats als kompakte 4-Spalten-Chip-Reihe (Label ueber Wert).
                              ZWEI div-Kinder pro Chip (Cohtml V442.31-Regel: kein Misch-Text).
                              V443.32: DynPhase-Diagnose-Reihe 2 entfernt (Zessons-Befund). */}
                          <div style={{ display: 'flex', flexDirection: 'row',
                            marginTop: '8rem', paddingTop: '8rem', borderTop: `1rem solid ${BORDER}` }}>
                            {[
                              { label: t('PriorityShort', 'Prio'), value: String(phase.priority) },
                              { label: t('SkippedShort', 'Skip'), value: String(phase.turnsSinceLastRun) },
                              { label: t('FlowShort', 'Flow'), value: phase.carFlow.toFixed(1) },
                              { label: t('OccupiedShort', 'Lanes'), value: String(phase.carLaneOccupied) },
                            ].map((chip, ci) => (
                              <div key={ci} style={{ flex: '1 1 0%', minWidth: 0, display: 'flex', flexDirection: 'column' as const,
                                alignItems: 'center', padding: '4rem 3rem', marginRight: ci < 3 ? '4rem' : '0rem',
                                background: 'rgba(255, 255, 255, 0.04)', border: `1rem solid ${BORDER}` }}>
                                <div style={{ fontSize: '8rem', textTransform: 'uppercase' as const, letterSpacing: '0.3rem',
                                  color: 'rgba(255, 255, 255, 0.35)', whiteSpace: 'nowrap' as const }}>{chip.label}</div>
                                <div style={{ fontSize: '10.5rem', fontWeight: 600, fontFamily: 'monospace',
                                  color: 'rgba(255, 255, 255, 0.9)', marginTop: '2rem' }}>{chip.value}</div>
                              </div>
                            ))}
                          </div>
                          {/* Lock-Hint für gelockte Phasen */}
                          {isDynPhaseToggleOn && isPhaseLockedFromDynPhase && (
                            <div style={{ marginTop: '4rem', padding: '6rem 8rem',
                              fontSize: '9.5rem', lineHeight: 1.35,
                              color: 'rgba(245, 180, 60, 0.9)',
                              background: 'rgba(245, 158, 11, 0.06)',
                              border: `1rem solid rgba(245, 158, 11, 0.15)` }}>
                              {t('DynPhase_PhaseLockedHint', 'Excluded from automation — your min/max/target values apply.')}
                            </div>
                          )}
                          {/* V443.32: DynPhase-Diagnose-Reihe (Rate/Demand/Change) ENTFERNT
                              (Zessons-Ingame-Befund: Diagnose-Werte gehoeren nicht in die
                              ausgeklappte Phase; hoechstes der Gefuehle bei aktiver Automatik
                              ist das Lock-Banner oben). Backend-Felder (m_LastFlowRate etc.)
                              bleiben — sie speisen das Debug-Log und die Sim-Berechnung. */}

                          {/* V443.15 C1: Priority als 3 Radio-Kacheln mit SVG-Icons (Semantik-Fix:
                              die 3 Flags sind mutually exclusive im Backend — Radio statt Checkbox
                              macht die Semantik erstmals sichtbar). Nur Icons, Hover erklaert. */}
                          <PhaseControlsSection onClick={e => e.stopPropagation()}>
                            <PhaseControlsTitle>{t('PriorityFor', 'Priority for')}</PhaseControlsTitle>
                            <div style={{ display: 'flex', flexDirection: 'row' }}>
                              {/* V443.19: Prio-Icons 16->22px (Jens [2]: "winzig und unkenntlich").
                                  Bus-rect ohne rx (Cohtml). Farb-Shortcut ueber Variablen. */}
                              {/* Auto/Standard */}
                              <PrioRadioTile $active={phase.prioritiseTrack}
                                style={{ marginRight: '4rem' }}
                                onClick={() => handlePhaseOptionToggle(idx, 'PrioritiseTrack')}
                                 onMouseEnter={() => handleInfoHover(t('PrioritiseTrackTooltip', 'Default: Normal road traffic. Trams keep their standard elevated priority. No effect in sequential mode.'))}
                                 onMouseLeave={handleInfoLeave}>
                                <svg width="22" height="22" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
                                  <path d="M2.2 12 L2.2 10.2 C2.2 9.5 2.7 8.9 3.4 8.8 L5.6 8.5 L7.3 6.3 C7.6 5.9 8.1 5.7 8.6 5.7 L11 5.7 C11.5 5.7 12 5.9 12.3 6.3 L14 8.5 L15 8.8 C15.5 9 15.8 9.4 15.8 9.9 L15.8 12"
                                    stroke={phase.prioritiseTrack ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
                                  <circle cx="5.3" cy="12" r="1.6" stroke={phase.prioritiseTrack ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.3" />
                                  <circle cx="12.7" cy="12" r="1.6" stroke={phase.prioritiseTrack ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.3" />
                                  <path d="M6.9 12 L11.1 12" stroke={phase.prioritiseTrack ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.3" strokeLinecap="round" />
                                </svg>
                              </PrioRadioTile>
                              {/* OEPNV */}
                              <PrioRadioTile $active={phase.prioritisePublicCar}
                                style={{ marginRight: '4rem' }}
                                onClick={() => handlePhaseOptionToggle(idx, 'PrioritisePublicCar')}
                                 onMouseEnter={() => handleInfoHover(t('PrioritisePublicCarTooltip', 'Transit bus lanes get elevated priority for phase selection. No effect in sequential mode.'))}
                                 onMouseLeave={handleInfoLeave}>
                                {/* V443.23: Fable-5.1-Bus (konsistent mit transit-operations BusIcon) */}
                                <svg width="22" height="22" viewBox="0 0 64 64" fill="none"
                                  stroke={phase.prioritisePublicCar ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'}
                                  strokeWidth="4" strokeLinecap="round" strokeLinejoin="round" style={{ flexShrink: 0 }}>
                                  <path d="M21 6 L43 6 Q52 6 52 15 L52 41 Q52 50 43 50 L21 50 Q12 50 12 41 L12 15 Q12 6 21 6 Z" />
                                  <path d="M26 12 H38" />
                                  <path d="M22 17 L42 17 Q45 17 45 20 L45 29 Q45 32 42 32 L22 32 Q19 32 19 29 L19 20 Q19 17 22 17 Z" />
                                  <circle cx="21" cy="41" r="2" fill={phase.prioritisePublicCar ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} stroke="none" />
                                  <circle cx="43" cy="41" r="2" fill={phase.prioritisePublicCar ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} stroke="none" />
                                  <path d="M12 21 a4 4 0 0 0 0 8" />
                                  <path d="M52 21 a4 4 0 0 1 0 8" />
                                  <path d="M16 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
                                  <path d="M39 50 v3 a4.5 4.5 0 0 0 9 0 v-3" />
                                </svg>
                              </PrioRadioTile>
                              {/* Fussgaenger */}
                              <PrioRadioTile $active={phase.prioritisePedestrian}
                                onClick={() => handlePhaseOptionToggle(idx, 'PrioritisePedestrian')}
                                 onMouseEnter={() => handleInfoHover(t('PrioritisePedestrianTooltip', 'Pedestrian crosswalks get elevated priority for phase selection. No effect in sequential mode.'))}
                                 onMouseLeave={handleInfoLeave}>
                                <svg width="22" height="22" viewBox="0 0 18 18" fill="none" style={{ flexShrink: 0 }}>
                                  <circle cx="9.6" cy="3.4" r="1.6" stroke={phase.prioritisePedestrian ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.3" />
                                  <path d="M9.3 5.6 L8.7 9.6" stroke={phase.prioritisePedestrian ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.4" strokeLinecap="round" />
                                  <path d="M8.7 9.6 L6.6 14.4" stroke={phase.prioritisePedestrian ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.4" strokeLinecap="round" />
                                  <path d="M8.7 9.6 L10.6 12.4 L10.9 14.6" stroke={phase.prioritisePedestrian ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.4" strokeLinecap="round" strokeLinejoin="round" />
                                  <path d="M9.2 6.4 L6.6 8.4" stroke={phase.prioritisePedestrian ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.3" strokeLinecap="round" />
                                  <path d="M9.2 6.4 L11.8 8" stroke={phase.prioritisePedestrian ? 'rgba(120, 230, 170, 1)' : 'rgba(255, 255, 255, 0.55)'} strokeWidth="1.3" strokeLinecap="round" />
                                </svg>
                              </PrioRadioTile>
                            </div>
                          </PhaseControlsSection>

                          {/* V420.24: ADJUSTMENTS */}
                          <PhaseControlsSection onClick={e => e.stopPropagation()}>
                            <PhaseControlsTitle>{t('Adjustments', 'Adjustments')}</PhaseControlsTitle>

                            {/* V420.57b: Min/Max haben KEIN greenWaveAffected - diese werden nicht ersetzt */}
                            {/* V442.90 AUTOMATIC TAKEOVER (Zessons "entweder Slider ODER Automatik"):
                                Bei aktiven selbstjustierenden Phasen sind Min/Max/Multiplikator
                                GESPERRT (inkl. Zahlen-Klick-Edit — handleValueClick prueft disabled).
                                Die Automatik hat die Werte uebernommen (8s/90s/1.0x, Snapshot im
                                Backend); beim Deaktivieren werden die User-Werte wiederhergestellt.
                                disabledReason haengt die Erklaerung an den Vanilla-Tooltip an.
                                Die Auswahl-Slider (LaneOccupied/IntervalExponent) bleiben frei —
                                sie steuern die Phasen-REIHENFOLGE, die die Automatik nicht verwaltet.
                                Sperr-Bedingung ist isDynPhaseActive (mode>0), NICHT ToggleOn:
                                deckungsgleich mit dem Backend-Guard in CallUpdateCustomPhaseData —
                                sonst waeren die Slider bei GW-pausierter DynPhase bedienbar,
                                aber das Backend lehnte still ab. */}
                            {/* V443.15: Locked phases get their sliders BACK (the lock IS the exception).
                                N-2: deckungsgleich mit dem Backend-Guard (CallUpdateCustomPhaseData). */}
                            <PhaseSlider index={idx} label="MinimumDuration" value={phase.minimumDuration} min={0} max={90} step={1} keyName="MinimumDuration" suffix="s" tooltip={t('MinimumDurationTooltip', '')} onChange={handlePhaseParameterChange} t={t} disabled={isDynPhaseActive && !isPhaseLockedFromDynPhase} disabledReason={(isDynPhaseActive && !isPhaseLockedFromDynPhase) ? t('DynPhase_SlidersManaged', 'Self-adjusting phases active — the automation manages this value (your setting is restored when you deactivate).') : undefined} onInfoHover={handleInfoHover} onInfoLeave={handleInfoLeave} />
                            <PhaseSlider index={idx} label="MaximumDuration" value={phase.maximumDuration} min={5} max={300} step={5} keyName="MaximumDuration" suffix="s" tooltip={t('MaximumDurationTooltip', '')} onChange={handlePhaseParameterChange} t={t} disabled={isDynPhaseActive && !isPhaseLockedFromDynPhase} disabledReason={(isDynPhaseActive && !isPhaseLockedFromDynPhase) ? t('DynPhase_SlidersManaged', 'Self-adjusting phases active — the automation manages this value (your setting is restored when you deactivate).') : undefined} onInfoHover={handleInfoHover} onInfoLeave={handleInfoLeave} />
                            {/* V420.57b: Diese 3 Slider werden von GreenWave überschrieben */}
                            <PhaseSlider index={idx} label="TargetDurationMultiplier" value={phase.targetDurationMultiplier} min={0.1} max={10} step={0.1} keyName="TargetDurationMultiplier" suffix="x" tooltip={t('TargetDurationMultiplierTooltip', '')} onChange={handlePhaseParameterChange} t={t} disabled={isGreenWaveForced || (isDynPhaseActive && !isPhaseLockedFromDynPhase)} disabledReason={isGreenWaveForced ? t('GreenWaveSlidersIgnored', 'With Green Wave active, this value is replaced by defaults.') : (isDynPhaseActive && !isPhaseLockedFromDynPhase) ? t('DynPhase_SlidersManaged', 'Self-adjusting phases active — the automation manages this value (your setting is restored when you deactivate).') : undefined} onInfoHover={handleInfoHover} onInfoLeave={handleInfoLeave} />
                            <PhaseSlider index={idx} label="LaneOccupiedMultiplier" value={phase.laneOccupiedMultiplier} min={0.1} max={10} step={0.1} keyName="LaneOccupiedMultiplier" suffix="x" tooltip={t('LaneOccupiedMultiplierTooltip', '')} onChange={handlePhaseParameterChange} t={t} disabled={isGreenWaveForced || useSequentialPhases} disabledReason={isGreenWaveForced ? t('GreenWaveSlidersIgnored', 'With Green Wave active, this value is replaced by defaults.') : useSequentialPhases ? t('SequentialSlidersIgnored', 'In Sequential mode, phase order is fixed — this setting only affects phase selection.') : undefined} onInfoHover={handleInfoHover} onInfoLeave={handleInfoLeave} />
                            <PhaseSlider index={idx} label="IntervalExponent" value={phase.intervalExponent} min={0.1} max={10} step={0.1} keyName="IntervalExponent" suffix="" tooltip={t('IntervalExponentTooltip', '')} onChange={handlePhaseParameterChange} t={t} disabled={isGreenWaveForced || useSequentialPhases} disabledReason={isGreenWaveForced ? t('GreenWaveSlidersIgnored', 'With Green Wave active, this value is replaced by defaults.') : useSequentialPhases ? t('SequentialSlidersIgnored', 'In Sequential mode, phase order is fixed — this setting only affects phase selection.') : undefined} onInfoHover={handleInfoHover} onInfoLeave={handleInfoLeave} />
                          </PhaseControlsSection>

                          <PhaseActions onClick={e => e.stopPropagation()}>
                            <ActionButton
                              $disabled={idx === 0}
                              onClick={() => handleSwapPhase(idx, idx - 1)}
                            >
                              <ChevronUp style={{ width: '14rem', height: '14rem' }} />
                            </ActionButton>
                            <ActionButton
                              $disabled={idx >= customPhases.length - 1}
                              onClick={() => handleSwapPhase(idx, idx + 1)}
                            >
                              <ChevronDown style={{ width: '14rem', height: '14rem' }} />
                            </ActionButton>
                            <div style={{ flex: '1 1 0%' }} />
                            <ActionButton
                              $danger
                              onClick={() => setDeleteConfirmIndex(idx)}
                            >
                              <Delete style={{ width: '14rem', height: '14rem' }} />
                            </ActionButton>
                          </PhaseActions>

                          {deleteConfirmIndex === idx && (
                            <DeleteConfirmRow onClick={e => e.stopPropagation()}>
                              <DeleteConfirmText>{t('DeletePhaseConfirmShort', 'Delete phase?')}</DeleteConfirmText>
                              <DeleteConfirmButton onClick={() => setDeleteConfirmIndex(-1)}>
                                {t('Cancel', 'Cancel')}
                              </DeleteConfirmButton>
                              <DeleteConfirmButton $danger onClick={() => handleRemovePhase(idx)}>
                                {t('Delete', 'Delete')}
                              </DeleteConfirmButton>
                            </DeleteConfirmRow>
                          )}
                        </>
                      )}
                      {/* V420.71: Link Phase Icon (nicht für letzte Phase) */}
                      {idx < customPhases.length - 1 && (
                        <PhaseLinkIcon
                          $linked={phase.linkedWithNextPhase}
                          $disabled={useSequentialPhases}
                          onClick={(e) => {
                            e.stopPropagation();
                            handleToggleLinkPhase(idx);
                          }}
                          onMouseEnter={() => {
                            const text = useSequentialPhases
                              ? t('LinkPhaseDisabledTooltip', 'Phase linking only works in Standard mode')
                              : (phase.linkedWithNextPhase
                                  ? t('UnlinkPhaseTooltip', 'Unlink from next phase')
                                  : t('LinkPhaseTooltip', 'Link with next phase'));
                            handleInfoHover(text);
                          }}
                          onMouseLeave={handleInfoLeave}
                        >
                          {phase.linkedWithNextPhase
                            ? <LinkVariantOff style={{ width: '14rem', height: '14rem' }} />
                            : <LinkVariant style={{ width: '14rem', height: '14rem' }} />
                          }
                        </PhaseLinkIcon>
                      )}
                    </PhaseCard>
                  );
                })}

                {/* V442.94: Button verschwindet am 16-Phasen-Limit (GroupMask = ushort,
                    16 Bit) — vorher blockte nur das Backend still (LogWarn), der Klick
                    wirkte fuer den User kaputt. */}
                {isCustomPhase && customPhases.length < 16 && (
                  <AddPhaseButton onClick={handleAddPhase}
                    onMouseEnter={() => handleInfoHover(t('AddPhaseHover', 'Add a new phase (max. 16 per intersection).'))}
                    onMouseLeave={handleInfoLeave}>
                    {/* V443.15 C5.2: SVG-Plus statt Text-"+" — letzter Icon-Fremdkoerper */}
                    <svg width="14" height="14" viewBox="0 0 18 18" fill="none" style={{ marginRight: '6rem', flexShrink: 0 }}>
                      <path d="M9 3.5 L9 14.5" stroke="rgba(255, 255, 255, 0.9)" strokeWidth="1.5" strokeLinecap="round" />
                      <path d="M3.5 9 L14.5 9" stroke="rgba(255, 255, 255, 0.9)" strokeWidth="1.5" strokeLinecap="round" />
                    </svg>
                    {t('AddPhase', 'Add Phase')}
                  </AddPhaseButton>
                )}
              </div>
              </>
            )}

          </div>
      </div>

      {showBulkDeleteConfirm && (
        <BulkDeleteOverlay onClick={handleBulkDeleteCancel}>
          <BulkDeleteDialog onClick={(e) => e.stopPropagation()}>
            <BulkDeleteTitle>
              <WarningIcon />
              <span style={{ marginLeft: '8rem' }}>{t('DeletePhaseConfirmTitle', 'Delete phases?')}</span>
            </BulkDeleteTitle>
            <BulkDeleteMessage>
              {t('DeletePhaseConfirmMessage', '{0} phase(s) will be permanently removed.').replace('{0}', String(selectedPhases.size))}
            </BulkDeleteMessage>
            <BulkDeleteButtons>
              <BulkDeleteBtn onClick={handleBulkDeleteCancel}>
                {t('CancelButton', 'Cancel')}
              </BulkDeleteBtn>
              <BulkDeleteBtn $danger onClick={handleBulkDeleteConfirm}>
                {t('DeletePhaseConfirmButton', 'Delete')}
              </BulkDeleteBtn>
            </BulkDeleteButtons>
          </BulkDeleteDialog>
        </BulkDeleteOverlay>
      )}
    </div>
  );
}
