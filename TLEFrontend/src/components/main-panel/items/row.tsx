import styled, { CSSProperties } from 'styled-components';
import { engineCall } from '@/engine';

const Container = styled.div<{hoverEffect?: boolean}>`
  padding: 0.25em 0.5em;
  width: 100%;
  display: flex;
  align-items: center;
  &:hover {
    background: ${props => props.hoverEffect ? "rgba(255, 255, 255, 0.08)" : "transparent"};
  }
`;

export default function Row(props: {data?: MainPanelItem, children: React.ReactNode, hoverEffect?: boolean, style?: CSSProperties}) {
  const clickHandler = () => {
    if (props.data && "engineEventName" in props.data && props.data.engineEventName) {
      engineCall(props.data.engineEventName, JSON.stringify(props.data));
    }
  };

  return (
    <Container onClick={clickHandler} style={props.style} hoverEffect={props.hoverEffect}>
      {props.children}
    </Container>
  );
}