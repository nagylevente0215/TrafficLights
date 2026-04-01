/**
 * V420.42 Global Tooltip Context
 *
 * Löst das Cohtml overflow-Problem:
 * - Tooltip wird auf App-Ebene gerendert (außerhalb aller Panels)
 * - Kein createPortal nötig (crasht Cohtml!)
 * - setTimeout statt requestAnimationFrame (Cohtml-sicher)
 * - Delay-Support für Kacheln vs Icons
 *
 * COHTML-KONFORM: Keine verbotenen CSS-Properties
 */

import { createContext, CSSProperties, ReactNode, useCallback, useContext, useRef, useState } from "react";

// TTE Snowdrop Design
const tooltipStyle: CSSProperties = {
  position: 'fixed',
  display: 'block',            // V420.47: KRITISCH! Cohtml-Default ist flex — wir brauchen block!
  fontSize: '11rem',
  color: 'rgba(255, 255, 255, 0.9)',
  background: 'rgba(15, 25, 35, 0.95)',
  border: '1rem solid rgba(50, 180, 110, 0.35)',
  padding: '8rem 12rem',
  margin: 0,
  textAlign: 'left',
  zIndex: 9999999,
  maxWidth: '260rem',
  minWidth: '80rem',           // V420.46: Mindestbreite
  whiteSpace: 'normal',        // V420.46: KRITISCH! Verhindert Wort-für-Wort-Umbruch
  wordWrap: 'break-word',      // V420.46: Lange Wörter umbrechen
  lineHeight: 1.4,
  pointerEvents: 'none',
};

const OFFSET = 6;
const EDGE_PADDING = 12;

type Position = "bottom" | "bottom-start" | "right-start" | "right" | "top" | "top-start" | "left" | "left-start";

interface TooltipState {
  content: ReactNode;
  left: number;
  top: number;
  visible: boolean;
}

interface TooltipContextValue {
  show: (content: ReactNode, rect: DOMRect, position: Position, customStyle?: CSSProperties) => void;
  hide: () => void;
}

const TooltipContext = createContext<TooltipContextValue | null>(null);

export function useTooltip() {
  const ctx = useContext(TooltipContext);
  if (!ctx) throw new Error("useTooltip must be used within TooltipProvider");
  return ctx;
}

export function TooltipProvider({ children }: { children: ReactNode }) {
  const [state, setState] = useState<TooltipState>({ content: null, left: 0, top: 0, visible: false });
  const [customStyle, setCustomStyle] = useState<CSSProperties>({});
  const measureRef = useRef<HTMLDivElement>(null);

  const show = useCallback((content: ReactNode, rect: DOMRect, position: Position, style?: CSSProperties) => {
    setCustomStyle(style || {});
    // First render invisible to measure
    setState({ content, left: 0, top: 0, visible: false });

    // After render, calculate position (setTimeout statt requestAnimationFrame - Cohtml-sicher)
    setTimeout(() => {
      if (measureRef.current) {
        const tooltipRect = measureRef.current.getBoundingClientRect();
        const screenWidth = window.innerWidth;
        const screenHeight = window.innerHeight;

        let pos: Position = position;
        let newLeft = 0;
        let newTop = 0;

        // Check available space
        const spaceBelow = screenHeight - rect.bottom - EDGE_PADDING;
        const spaceAbove = rect.top - EDGE_PADDING;
        const spaceRight = screenWidth - rect.right - EDGE_PADDING;
        const spaceLeft = rect.left - EDGE_PADDING;

        // Auto-flip vertical
        if ((pos === "bottom" || pos === "bottom-start") && spaceBelow < tooltipRect.height && spaceAbove > spaceBelow) {
          pos = pos === "bottom" ? "top" : "top-start";
        }
        if ((pos === "top" || pos === "top-start") && spaceAbove < tooltipRect.height && spaceBelow > spaceAbove) {
          pos = pos === "top" ? "bottom" : "bottom-start";
        }

        // Auto-flip horizontal
        if ((pos === "right" || pos === "right-start") && spaceRight < tooltipRect.width && spaceLeft > spaceRight) {
          pos = pos === "right" ? "left" : "left-start";
        }
        if ((pos === "left" || pos === "left-start") && spaceLeft < tooltipRect.width && spaceRight > spaceLeft) {
          pos = pos === "left" ? "right" : "right-start";
        }

        // Calculate position
        switch (pos) {
          case "bottom":
            newLeft = rect.left + rect.width / 2 - tooltipRect.width / 2;
            newTop = rect.bottom + OFFSET;
            break;
          case "bottom-start":
            newLeft = rect.left;
            newTop = rect.bottom + OFFSET;
            break;
          case "top":
            newLeft = rect.left + rect.width / 2 - tooltipRect.width / 2;
            newTop = rect.top - tooltipRect.height - OFFSET;
            break;
          case "top-start":
            newLeft = rect.left;
            newTop = rect.top - tooltipRect.height - OFFSET;
            break;
          case "right":
            newLeft = rect.right + OFFSET;
            newTop = rect.top + rect.height / 2 - tooltipRect.height / 2;
            break;
          case "right-start":
            newLeft = rect.right + OFFSET;
            newTop = rect.top;
            break;
          case "left":
            newLeft = rect.left - tooltipRect.width - OFFSET;
            newTop = rect.top + rect.height / 2 - tooltipRect.height / 2;
            break;
          case "left-start":
            newLeft = rect.left - tooltipRect.width - OFFSET;
            newTop = rect.top;
            break;
        }

        // Boundary clamp
        newLeft = Math.max(EDGE_PADDING, Math.min(newLeft, screenWidth - tooltipRect.width - EDGE_PADDING));
        newTop = Math.max(EDGE_PADDING, Math.min(newTop, screenHeight - tooltipRect.height - EDGE_PADDING));

        setState({ content, left: newLeft, top: newTop, visible: true });
      }
    }, 0);
  }, []);

  const hide = useCallback(() => {
    setState(prev => ({ ...prev, visible: false, content: null }));
  }, []);

  return (
    <TooltipContext.Provider value={{ show, hide }}>
      {children}
      {/* Tooltip Renderer - außerhalb aller Panels! */}
      {state.content && (
        <div
          ref={measureRef}
          style={{
            ...tooltipStyle,
            left: state.left,
            top: state.top,
            opacity: state.visible ? 1 : 0,
            ...customStyle
          }}
        >
          {state.content}
        </div>
      )}
    </TooltipContext.Provider>
  );
}
