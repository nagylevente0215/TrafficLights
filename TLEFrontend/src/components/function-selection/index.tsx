/**
 * Function Selection Component - V419.23
 *
 * Redesigned with Depot Zones style:
 * - Werder Green as warm primary color
 * - Header with TTE icon box and close button
 * - Modern button cards
 * - Cohtml compatible (no gap, no border-radius)
 */

import { useContext } from 'react';
import styled from 'styled-components';
import engine from 'cohtml/cohtml';

import { LocaleContext } from '@/context';
import { TrafficRulesIcon } from '@/components/traffic-rules/icons'; // V444.0
import { getString } from '@/localisations';
import { MainPanelState } from '@/constants';

// =============================================================================
// COLORS — Werder Green Edition
// =============================================================================

const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const AMBER = 'rgba(245, 158, 11, 1)';
const AMBER_BG = 'rgba(245, 158, 11, 0.15)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.5)';
const TEXT_DIM = 'rgba(255, 255, 255, 0.35)';
const BORDER = 'rgba(255, 255, 255, 0.08)';
const BG_DARK = 'rgba(0, 0, 0, 0.15)';
const CLOSE_HOVER = 'rgba(239, 68, 68, 0.25)';

// =============================================================================
// STYLED COMPONENTS
// =============================================================================

const Panel = styled.div`
  width: 340rem;
  background-color: var(--ttePanelBg);
  backdrop-filter: var(--ttePanelBlur);
  border-radius: 0;
  border: 1rem solid ${BORDER};
  color: ${TEXT_PRIMARY};
  font-size: 12rem;
  overflow: hidden;
`;

const Header = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12rem 16rem;
  border-bottom: 1rem solid ${BORDER};
  background: ${BG_DARK};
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
  border-radius: 0;
  margin-right: 12rem;
  flex-shrink: 0;
`;

const HeaderTitle = styled.div`
  font-size: 13rem;
  font-weight: 700;
  color: ${WERDER_GREEN_LIGHT};
  letter-spacing: 0.5rem;
  text-transform: uppercase;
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
  border-radius: 0;
  transition: background 0.15s, color 0.15s, border-color 0.15s;
  &:hover {
    color: white;
    background: ${CLOSE_HOVER};
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

const Content = styled.div`
  padding: 16rem;
  display: flex;
  flex-direction: column;
`;

const Description = styled.div`
  color: ${TEXT_SECONDARY};
  font-size: 11rem;
  line-height: 1.5;
  margin-bottom: 16rem;
`;

const ButtonList = styled.div`
  display: flex;
  flex-direction: column;
`;

// V419.24: font-size 12->14rem
const FunctionButtonPrimary = styled.div`
  display: flex;
  align-items: center;
  padding: 14rem 16rem;
  border-radius: 0;
  border: 1rem solid rgba(30, 144, 83, 0.5);
  background: linear-gradient(135deg, rgba(30, 144, 83, 0.25) 0%, rgba(20, 120, 70, 0.2) 100%);
  color: ${TEXT_PRIMARY};
  font-size: 14rem;
  font-weight: 600;
  cursor: pointer;
  margin-bottom: 8rem;
  transition: background 0.15s, border-color 0.15s, box-shadow 0.15s;
  &:hover {
    background: linear-gradient(135deg, rgba(30, 144, 83, 0.4) 0%, rgba(20, 120, 70, 0.35) 100%);
    border-color: rgba(50, 180, 110, 0.7);
    box-shadow: 0 2rem 12rem rgba(30, 144, 83, 0.25);
  }
  &:active {
    background: linear-gradient(135deg, rgba(20, 120, 70, 0.35) 0%, rgba(15, 100, 60, 0.3) 100%);
  }
`;

// V419.24: Teal-Akzent (matt) + font-size 12->14rem
const FunctionButton = styled.div`
  display: flex;
  align-items: center;
  padding: 14rem 16rem;
  border-radius: 0;
  border: 1rem solid rgba(0, 180, 180, 0.3);
  background: rgba(0, 180, 180, 0.08);
  color: ${TEXT_PRIMARY};
  font-size: 14rem;
  font-weight: 500;
  cursor: pointer;
  margin-bottom: 8rem;
  transition: background 0.15s, border-color 0.15s;
  &:hover {
    background: rgba(0, 180, 180, 0.15);
    border-color: rgba(0, 180, 180, 0.5);
  }
  &:active {
    background: rgba(0, 180, 180, 0.12);
  }
`;

// V419.24: font-size 12->14rem
const FunctionButtonDisabled = styled.div`
  display: flex;
  align-items: center;
  padding: 14rem 16rem;
  border-radius: 0;
  border: 1rem solid ${BORDER};
  background: rgba(0, 0, 0, 0.08);
  color: ${TEXT_DIM};
  font-size: 14rem;
  font-weight: 500;
  cursor: not-allowed;
  opacity: 0.6;
  margin-bottom: 0rem;
`;

// V419.24: IconBox 32->36rem (+12%)
const IconBox = styled.div`
  width: 36rem;
  height: 36rem;
  display: flex;
  align-items: center;
  justify-content: center;
  background: rgba(255, 255, 255, 0.06);
  border-radius: 0;
  margin-right: 14rem;
  flex-shrink: 0;
`;

const ButtonText = styled.div`
  flex: 1 1 0%;
  min-width: 0;
`;

// Amber Badge for "Coming Soon"
const Badge = styled.span`
  font-size: 9rem;
  font-weight: 600;
  padding: 4rem 8rem;
  border-radius: 0;
  background: ${AMBER_BG};
  color: ${AMBER};
  text-transform: uppercase;
  letter-spacing: 0.3rem;
  margin-left: 8rem;
  flex-shrink: 0;
`;

// =============================================================================
// ICONS
// =============================================================================

// TTE Logo — C6a Radar Design (V419.27)
const TTEIcon = () => (
  <svg width="36" height="36" viewBox="0 0 100 100" fill="none">
    {/* Radar-Ring */}
    <circle cx="50" cy="50" r="44" fill="none" stroke="rgba(255,255,255,0.3)" strokeWidth="1.5"/>
    {/* Tick-Marks */}
    <line x1="50" y1="6" x2="50" y2="12" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="94" y1="50" x2="88" y2="50" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="50" y1="94" x2="50" y2="88" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    <line x1="6" y1="50" x2="12" y2="50" stroke="rgba(255,255,255,0.5)" strokeWidth="2"/>
    {/* Netzwerk-Linien */}
    <line x1="50" y1="45" x2="22" y2="22" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <line x1="50" y1="45" x2="78" y2="22" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <line x1="50" y1="55" x2="22" y2="78" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    <line x1="50" y1="55" x2="78" y2="78" stroke="rgba(255,255,255,0.9)" strokeWidth="4" strokeLinecap="round"/>
    {/* Netzwerk-Nodes */}
    <circle cx="22" cy="22" r="7" fill="rgba(255,255,255,1)"/>
    <circle cx="78" cy="22" r="7" fill="rgba(255,255,255,1)"/>
    <circle cx="22" cy="78" r="7" fill="rgba(255,255,255,1)"/>
    <circle cx="78" cy="78" r="7" fill="rgba(255,255,255,1)"/>
    {/* Zentrale Ampel */}
    <rect x="38" y="30" width="24" height="40" rx="6" fill="rgba(255,255,255,1)"/>
    <circle cx="50" cy="40" r="5" fill="#EF4444"/>
    <circle cx="50" cy="50" r="5" fill="#F59E0B"/>
    <circle cx="50" cy="60" r="5" fill="#22C55E"/>
  </svg>
);

// V419.24: Fester Farbwert (currentColor funktioniert nicht in Cohtml)
const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// V419.24: Icon 18->20 (passend zu IconBox 36rem)
const EditIcon = () => (
  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M4 20h4l10.5 -10.5a2.828 2.828 0 1 0 -4 -4l-10.5 10.5v4" />
    <path d="M13.5 6.5l4 4" />
  </svg>
);

// V419.24: Icon 18->20 (passend zu IconBox 36rem)
const DashboardIcon = () => (
  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M4 4h6v8h-6z" />
    <path d="M4 16h6v4h-6z" />
    <path d="M14 12h6v8h-6z" />
    <path d="M14 4h6v4h-6z" />
  </svg>
);

// V419.24: Icon 18->20 (passend zu IconBox 36rem)
const ZoneIcon = () => (
  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M3 7l6 -3l6 3l6 -3v13l-6 3l-6 -3l-6 3v-13" />
    <path d="M9 4v13" />
    <path d="M15 7v13" />
  </svg>
);

// V427.1: Flow Rivers Icon — 3 horizontale Wellenlinien (Fluss)
const RiversIcon = () => (
  <svg width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round">
    <path d="M3 8c3-2 6 2 9 0s6-2 9 0" />
    <path d="M3 13c3-2 6 2 9 0s6-2 9 0" />
    <path d="M3 18c3-2 6 2 9 0s6-2 9 0" />
  </svg>
);

// V442.55 Opus-5-Design: Equalizer/3-Regler fuer Menue-Button (20x20).
// Versetzte Knopf-Positionen (15/8/13) — identisches Motiv wie SimSettingsHeaderIcon.
const SimSettingsIcon = () => (
  <svg width="20" height="20" viewBox="0 0 24 24" fill="none">
    <line x1="4" y1="7" x2="20" y2="7" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="4" y1="12" x2="20" y2="12" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <line x1="4" y1="17" x2="20" y2="17" stroke="rgba(255,255,255,0.85)" strokeWidth="2" strokeLinecap="round"/>
    <circle cx="15" cy="7" r="2.2" fill="rgba(255,255,255,0.85)"/>
    <circle cx="8" cy="12" r="2.2" fill="rgba(255,255,255,0.85)"/>
    <circle cx="13" cy="17" r="2.2" fill="rgba(255,255,255,0.85)"/>
  </svg>
);

// =============================================================================
// COMPONENT
// =============================================================================

interface FunctionSelectionProps {
  onOpenMobilityHub?: () => void;  // Fuer zukuenftige Verwendung
  onOpenTransitOps?: () => void;
  onOpenFlowRivers?: () => void;  // V427.1: Flow Rivers
  onOpenSimSettings?: () => void;  // V442.55: Simulationseinstellungen
  onOpenTrafficRules?: () => void;  // V444.0: Traffic Rules (Service Time Windows)
  onClose?: () => void;
}

export default function FunctionSelection({ onOpenTransitOps, onOpenFlowRivers, onOpenSimSettings, onOpenTrafficRules, onClose }: FunctionSelectionProps) {
  const locale = useContext(LocaleContext);

  // Helper fuer lokalisierte Strings
  const t = (key: string, fallback?: string) => getString(locale, key) || fallback || key;

  const handleEditClick = () => {
    engine.call('C2VM.TLE.CallSetMainPanelState', JSON.stringify({ value: `${MainPanelState.Empty}` }));
  };

  const handleClose = () => {
    if (onClose) {
      onClose();
    } else {
      // Fallback: Panel schliessen via Backend
      engine.call('C2VM.TLE.CallSetMainPanelState', JSON.stringify({ value: `${MainPanelState.Hidden}` }));
    }
  };

  return (
    <Panel>
      {/* ---- HEADER ---- */}
      <Header>
        <HeaderLeft>
          <HeaderIconBox>
            <TTEIcon />
          </HeaderIconBox>
          <HeaderTitle>{t('TTE_Title', 'Traffic Tool Essentials')}</HeaderTitle>
        </HeaderLeft>
        <CloseButton onClick={handleClose}>
          <CloseIcon />
        </CloseButton>
      </Header>

      {/* ---- CONTENT ---- */}
      <Content>
        <Description>
          {t('SelectFunctionDescription', 'Waehle eine Funktion, um dein Verkehrsnetzwerk zu konfigurieren.')}
        </Description>

        <ButtonList>
          {/* Button 1: Edit Intersection Phases — Primary Action */}
          <FunctionButtonPrimary onClick={handleEditClick}>
            <IconBox>
              <EditIcon />
            </IconBox>
            <ButtonText>{t('EditIntersectionPhases', 'Kreuzungsphasen bearbeiten')}</ButtonText>
          </FunctionButtonPrimary>

          {/* Button 2: Traffic Operations Center */}
          <FunctionButton onClick={onOpenTransitOps ?? (() => {})}>
            <IconBox>
              <DashboardIcon />
            </IconBox>
            <ButtonText>{t('TRANSIT_MenuButton', 'Verkehrsleitzentrale')}</ButtonText>
          </FunctionButton>

          {/* V427.1: Flow Rivers Button */}
          <FunctionButton onClick={onOpenFlowRivers ?? (() => {})}>
            <IconBox>
              <RiversIcon />
            </IconBox>
            <ButtonText>{t('FR_MenuButton', 'Verkehrsfluss')}</ButtonText>
          </FunctionButton>

          {/* V442.55: Simulationseinstellungen */}
          <FunctionButton onClick={onOpenSimSettings ?? (() => {})}>
            <IconBox>
              <SimSettingsIcon />
            </IconBox>
            <ButtonText>{t('SIM_MenuButton', 'Simulationseinstellungen')}</ButtonText>
          </FunctionButton>

          {/* V444.0: Traffic Rules (Service Time Windows) */}
          <FunctionButton onClick={onOpenTrafficRules ?? (() => {})}>
            <IconBox>
              <TrafficRulesIcon />
            </IconBox>
            <ButtonText>{t('TR_MenuButton', 'Traffic Rules')}</ButtonText>
          </FunctionButton>

          {/* Button 3: Traffic Control Zones — Coming Soon */}
          <FunctionButtonDisabled>
            <IconBox>
              <ZoneIcon />
            </IconBox>
            <ButtonText>{t('TCZ_MenuButton', 'Verkehrskontrollzonen')}</ButtonText>
            <Badge>{t('MH_ComingSoon', 'Coming Soon')}</Badge>
          </FunctionButtonDisabled>
        </ButtonList>
      </Content>
    </Panel>
  );
}
