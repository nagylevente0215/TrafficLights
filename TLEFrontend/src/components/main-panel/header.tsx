/**
 * Header Component - V419.29
 *
 * Modernisiert fuer Konsistenz mit FunctionSelection/JunctionSelection:
 * - IconBox mit C6a Radar Icon (inline SVG)
 * - Close-Button rechts
 * - Werder Green Akzent
 * - Cohtml-kompatibel (keine border-radius)
 */

import { MouseEventHandler } from 'react';
import styled from 'styled-components';
import engine from 'cohtml/cohtml';

import { MainPanelState } from '@/constants';

// =============================================================================
// COLORS — Konsistent mit FunctionSelection
// =============================================================================

const WERDER_GREEN_LIGHT = 'rgba(50, 180, 110, 1)';
const TEXT_SECONDARY = 'rgba(255, 255, 255, 0.5)';
const BORDER = 'rgba(255, 255, 255, 0.08)';
const BG_DARK = 'rgba(0, 0, 0, 0.15)';
const CLOSE_HOVER = 'rgba(239, 68, 68, 0.25)';

// =============================================================================
// STYLED COMPONENTS
// =============================================================================

const Container = styled.div`
  display: flex;
  align-items: center;
  justify-content: space-between;
  padding: 12rem 16rem;
  border-bottom: 1rem solid ${BORDER};
  background: ${BG_DARK};
  backdrop-filter: var(--ttePanelBlur);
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
  border-radius: 0;
  margin-left: 12rem;
  flex-shrink: 0;
  transition: background 0.15s, color 0.15s, border-color 0.15s;
  &:hover {
    color: white;
    background: ${CLOSE_HOVER};
    border: 1rem solid rgba(239, 68, 68, 0.4);
  }
`;

// =============================================================================
// ICONS
// =============================================================================

// TTE Logo — C6a Radar Design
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

// =============================================================================
// COMPONENT
// =============================================================================

interface HeaderProps {
  title: string;
  image?: string;  // Nicht mehr verwendet, aber fuer Rueckwaertskompatibilitaet behalten
  onMouseDown?: MouseEventHandler<HTMLDivElement>;
  onClose?: () => void;
}

export default function Header({ title, onMouseDown, onClose }: HeaderProps) {
  const handleClose = () => {
    if (onClose) {
      onClose();
    } else {
      // Default: Zurueck zum Hauptmenue
      engine.call('C2VM.TLE.CallSetMainPanelState', JSON.stringify({ value: `${MainPanelState.FunctionSelection}` }));
    }
  };

  return (
    <Container onMouseDown={onMouseDown}>
      <HeaderLeft>
        <HeaderIconBox>
          <TTEIcon />
        </HeaderIconBox>
        <HeaderTitle>{title}</HeaderTitle>
      </HeaderLeft>
      <CloseButton
        onMouseDown={(e) => e.stopPropagation()}
        onClick={handleClose}
      >
        <CloseIcon />
      </CloseButton>
    </Container>
  );
}
