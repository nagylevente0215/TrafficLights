/**
 * V420.66 TooltipInfoIcon — InfoBanner Callback System
 *
 * Statt eigene Tooltips zu rendern (die von CS2's UI-Layern abgeschnitten werden),
 * ruft diese Komponente Callbacks auf, die den Text im InfoBanner anzeigen.
 *
 * Zwei Modi:
 * - inline={false} (default): Absolut positioniert (FlowStatBox, OptionTile)
 * - inline={true}: Im Textfluss (PhaseSlider Labels)
 */

import { CSSProperties } from "react";
import styled from "styled-components";
import Info from "@/components/common/icons/info";

// V420.69: Absoluter Modus - Icons links OBEN
const AbsoluteWrapper = styled.div`
  position: absolute;
  top: 4rem;
  left: 4rem;
  display: flex;
  align-items: center;
  justify-content: center;
  width: 14rem;
  height: 14rem;
  cursor: help;
  opacity: 0.6;
  &:hover {
    opacity: 1;
  }
`;

// V420.66: Inline Modus (PhaseSlider Labels)
const InlineWrapper = styled.div`
  display: flex;
  align-items: center;
  justify-content: center;
  width: 14rem;
  height: 14rem;
  cursor: help;
  opacity: 0.6;
  flex-shrink: 0;
  &:hover {
    opacity: 1;
  }
`;

const iconStyle: CSSProperties = {
  width: '14rem',
  height: '14rem',
};

interface TooltipInfoIconProps {
  tooltip: string;
  inline?: boolean;
  style?: CSSProperties;
  onHoverStart?: (text: string) => void;
  onHoverEnd?: () => void;
}

export default function TooltipInfoIcon({
  tooltip,
  inline = false,
  style,
  onHoverStart,
  onHoverEnd
}: TooltipInfoIconProps) {
  const Wrapper = inline ? InlineWrapper : AbsoluteWrapper;

  const handleMouseEnter = () => {
    if (onHoverStart && tooltip) {
      onHoverStart(tooltip);
    }
  };

  const handleMouseLeave = () => {
    if (onHoverEnd) {
      onHoverEnd();
    }
  };

  return (
    <Wrapper
      style={style}
      onMouseEnter={handleMouseEnter}
      onMouseLeave={handleMouseLeave}
    >
      <Info style={iconStyle} />
    </Wrapper>
  );
}
