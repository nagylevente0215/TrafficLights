/**
 * Junction Selection Panel - V419.27
 *
 * Angezeigt wenn "Kreuzungsphasen bearbeiten" aktiviert ist.
 * Gibt dem Nutzer Feedback und einen Close-Button.
 *
 * Design: Konsistent mit FunctionSelection und DepotZones
 */

import { useContext } from 'react';
import styled from 'styled-components';
import engine from 'cohtml/cohtml';

import { LocaleContext } from '@/context';
import { getString } from '@/localisations';
import { MainPanelState } from '@/constants';

// =============================================================================
// COLORS — Werder Green Edition (konsistent mit FunctionSelection)
// =============================================================================

const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const TEXT_PRIMARY = 'rgba(255, 255, 255, 0.9)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.5)';
const BORDER = 'rgba(255, 255, 255, 0.08)';
const BG_DARK = 'rgba(0, 0, 0, 0.15)';
const CLOSE_HOVER = 'rgba(239, 68, 68, 0.25)';

// =============================================================================
// STYLED COMPONENTS
// =============================================================================

const Panel = styled.div`
  width: 340rem;
  background-color: var(--panelColorNormal);
  backdrop-filter: var(--panelBlur);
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
  padding: 20rem 16rem;
  display: flex;
  flex-direction: column;
  align-items: center;
  text-align: center;
`;

const IconLarge = styled.div`
  width: 64rem;
  height: 64rem;
  display: flex;
  align-items: center;
  justify-content: center;
  margin-bottom: 16rem;
  opacity: 0.6;
`;

const InfoText = styled.div`
  color: ${TEXT_SECONDARY};
  font-size: 13rem;
  line-height: 1.6;
  margin-bottom: 8rem;
`;

const HintText = styled.div`
  color: ${TEXT_SECONDARY};
  font-size: 11rem;
  opacity: 0.7;
  margin-top: 12rem;
`;

// =============================================================================
// ICONS
// =============================================================================

// TTE Logo — C6a Radar Design
const TTEIcon = ({ size = 24 }: { size?: number }) => (
  <svg width={size} height={size} viewBox="0 0 100 100" fill="none">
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
    <rect x="38" y="30" width="24" height="40" rx="6" fill="rgba(255,255,255,1)"/>
    <circle cx="50" cy="40" r="5" fill="#EF4444"/>
    <circle cx="50" cy="50" r="5" fill="#F59E0B"/>
    <circle cx="50" cy="60" r="5" fill="#22C55E"/>
  </svg>
);

// Close Icon
const CloseIcon = () => (
  <svg width="10" height="10" viewBox="0 0 10 10" fill="none" stroke="rgba(255, 255, 255, 0.7)" strokeWidth="1.5">
    <path d="M1 1l8 8M9 1l-8 8" />
  </svg>
);

// Cursor/Click Icon
const CursorIcon = () => (
  <svg width="48" height="48" viewBox="0 0 24 24" fill="none" stroke="rgba(255,255,255,0.6)" strokeWidth="1.5" strokeLinecap="round" strokeLinejoin="round">
    <path d="M4 4l7.07 17 2.51-7.39L21 11.07z"/>
    <path d="M13.5 13.5L19 19"/>
  </svg>
);

// =============================================================================
// COMPONENT
// =============================================================================

interface JunctionSelectionProps {
  onClose?: () => void;
}

export default function JunctionSelection({ onClose }: JunctionSelectionProps) {
  const locale = useContext(LocaleContext);

  const t = (key: string, fallback?: string) => getString(locale, key) || fallback || key;

  const handleClose = () => {
    if (onClose) {
      onClose();
    } else {
      // Zurueck zum Hauptmenue
      engine.call('C2VM.TLE.CallSetMainPanelState', JSON.stringify({ value: `${MainPanelState.FunctionSelection}` }));
    }
  };

  return (
    <Panel>
      {/* ---- HEADER ---- */}
      <Header>
        <HeaderLeft>
          <HeaderIconBox>
            <TTEIcon size={24} />
          </HeaderIconBox>
          <HeaderTitle>{t('EditIntersectionPhases', 'Kreuzungsphasen bearbeiten')}</HeaderTitle>
        </HeaderLeft>
        <CloseButton onClick={handleClose}>
          <CloseIcon />
        </CloseButton>
      </Header>

      {/* ---- CONTENT ---- */}
      <Content>
        <IconLarge>
          <CursorIcon />
        </IconLarge>
        <InfoText>
          {t('JunctionSelectionInfo', 'Klicke auf eine Kreuzung in der Spielwelt, um deren Ampelphasen zu bearbeiten.')}
        </InfoText>
        <HintText>
          {t('JunctionSelectionHint', 'Tipp: Zoome naeher heran fuer bessere Auswahl.')}
        </HintText>
      </Content>
    </Panel>
  );
}
