/**
 * V420.48 Tooltip Component (uses global context)
 *
 * COHTML-KRITISCH:
 * - Cohtml default: display:flex, flex-direction:column, flex-shrink:0
 * - Ein div ohne explizite Styles schrumpft auf 0!
 * - Container MUSS immer flex-row sein für korrektes Layout
 *
 * Features:
 * - delay prop: 0 für Icons, 300-400ms für Kacheln
 * - Rendert über globalen Context (kein overflow-Problem)
 * - TTE Snowdrop Design
 */

import { CSSProperties, useCallback, useEffect, useRef, useState } from "react";
import { useTooltip } from "@/tooltip-context";

type Position = "bottom" | "bottom-start" | "right-start" | "right" | "top" | "top-start" | "left" | "left-start";

interface TooltipProps {
  position: Position;
  tooltip: React.ReactNode;
  delay?: number;
  tooltipStyle?: CSSProperties;
  containerStyle?: CSSProperties;
  children?: React.ReactNode;
}

export default function Tooltip({ position, tooltip, delay = 0, tooltipStyle, containerStyle, children }: TooltipProps) {
  const containerRef = useRef<HTMLDivElement>(null);
  const timeoutRef = useRef<ReturnType<typeof setTimeout> | null>(null);
  const [isHovering, setIsHovering] = useState(false);
  const { show, hide } = useTooltip();

  const showTooltip = useCallback(() => {
    setIsHovering(true);
    if (containerRef.current) {
      const rect = containerRef.current.getBoundingClientRect();

      if (delay > 0) {
        timeoutRef.current = setTimeout(() => {
          show(tooltip, rect, position, tooltipStyle);
        }, delay);
      } else {
        show(tooltip, rect, position, tooltipStyle);
      }
    }
  }, [tooltip, position, tooltipStyle, delay, show]);

  const hideTooltip = useCallback(() => {
    setIsHovering(false);
    if (timeoutRef.current) {
      clearTimeout(timeoutRef.current);
      timeoutRef.current = null;
    }
    hide();
  }, [hide]);

  // Cleanup on unmount
  useEffect(() => {
    return () => {
      if (timeoutRef.current) {
        clearTimeout(timeoutRef.current);
      }
      hide();
    };
  }, [hide]);

  // Mouseleave fallback - nur wenn hovering
  useEffect(() => {
    if (!isHovering) return;

    const mouseMoveHandler = (e: MouseEvent) => {
      if (containerRef.current) {
        const rect = containerRef.current.getBoundingClientRect();
        if (e.clientX < rect.left || e.clientX > rect.right || e.clientY < rect.top || e.clientY > rect.bottom) {
          hideTooltip();
        }
      }
    };
    document.body.addEventListener("mousemove", mouseMoveHandler);
    return () => document.body.removeEventListener("mousemove", mouseMoveHandler);
  }, [isHovering, hideTooltip]);

  // V420.49: Minimaler Container — übernimmt Kind-Größe
  const baseStyle: CSSProperties = {
    display: 'flex',
    flexDirection: 'row',
    alignItems: 'center',
    justifyContent: 'center',
  };

  // containerStyle überschreibt baseStyle
  const finalStyle: CSSProperties = {
    ...baseStyle,
    ...containerStyle,
  };

  return (
    <div
      ref={containerRef}
      style={finalStyle}
      onMouseEnter={showTooltip}
      onMouseLeave={hideTooltip}
    >
      {children}
    </div>
  );
}
