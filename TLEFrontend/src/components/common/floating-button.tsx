import { MouseEventHandler } from 'react';
import styled from 'styled-components';

import Tooltip from './tooltip';
import { floatingBtnRef } from '../../index';

// V445.3: Fallback-Container — nur wenn die Vanilla-Klasse nicht verfuegbar ist
// (aeltere Spielversionen ohne floating-icon-button.module.scss im Registry).
const FallbackContainer = styled.div`
  display: flex;
  justify-content: center;
  align-items: center;
  width: var(--floatingToggleSize);
  height: var(--floatingToggleSize);
  padding-top: var(--gap2);
  padding-right: var(--gap2);
  padding-bottom: var(--gap2);
  padding-left: var(--gap2);
  background-color: var(--panelColorNormal);
  border-top-left-radius: var(--floatingToggleBorderRadius);
  border-top-right-radius: var(--floatingToggleBorderRadius);
  border-bottom-left-radius: var(--floatingToggleBorderRadius);
  border-bottom-right-radius: var(--floatingToggleBorderRadius);
  margin-right: 6rem;
  margin-bottom: 6rem;
  &:hover {
    background-color: rgba(77, 100, 147, var(--panelOpacityNormal));
  }
`;

const FloatingButtonImage = styled.img`
  width: 100%;
  height: 100%;
`;

// V445.3: Inline-Styles fuer den Vanilla-Container — ZWEI const-Varianten (F-11: stabile Referenz, kein Spread pro Render).
const vanillaStyleShow = { marginRight: '6rem', marginBottom: '6rem', display: 'flex' } as const;
const vanillaStyleHide = { marginRight: '6rem', marginBottom: '6rem', display: 'none' } as const;

export default function FloatingButton(props: {show: boolean, src: string, tooltip: string, onClick?: MouseEventHandler<HTMLDivElement>}) {
  return (
    <Tooltip position="bottom-start" tooltip={props.tooltip} tooltipStyle={{marginTop: 0}}>
      {floatingBtnRef.className ? (
        // V445.3: Vanilla-Klasse — BetterButtons/Redesigned Top Buttons Override greift automatisch
        <div className={floatingBtnRef.className} onClick={props.onClick}
          style={props.show ? vanillaStyleShow : vanillaStyleHide}>
          <FloatingButtonImage src={props.src} />
        </div>
      ) : (
        // Fallback: eigener Container (aeltere Spielversionen)
        <FallbackContainer onClick={props.onClick} style={{ display: props.show ? 'flex' : 'none' }}>
          <FloatingButtonImage src={props.src} />
        </FallbackContainer>
      )}
    </Tooltip>
  );
}