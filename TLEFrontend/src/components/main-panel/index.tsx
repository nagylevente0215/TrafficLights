import { useCallback, useEffect, useMemo, useState } from 'react';
import styled from 'styled-components';

import engine from 'cohtml/cohtml';
import { bindValue, useValue } from 'cs2/api';

import { MainPanelState } from '@/constants';

import Header from './header';
import Content from './content';
import TrafficPanel from '@/components/traffic-panel';

import FloatingButton from '@/components/common/floating-button';
import CustomPhaseMainPanel from '@/components/custom-phase-tool/main-panel';
import FunctionSelection from '@/components/function-selection';
import JunctionSelection from '@/components/junction-selection';
import GreenWavePanel from '@/components/custom-phase-tool/main-panel/GreenWavePanel';
import MobilityHubPanel from '@/components/mobility-hub';
import TransitOperationsPanel from '@/components/transit-operations';
import DepotZonesPanel from '@/components/depot-zones';

// Import TTE icon - webpack resolves to actual path
import tteIconPath from '@/assets/tte-icon.svg';

const defaultPanel = {
  title: "",
  image: "",
  position: {top: -999999, left: -999999},
  showPanel: false,
  showFloatingButton: false,
  state: 0,
  items: []
};

// V402.3.1 FE-C1: bindValue() auf Module-Ebene — verhindert Memory Leak durch neue Subscription pro Render
const mainPanel$ = bindValue<string>("C2VM.TLE", "GetMainPanel", "{}");

const useMainPanel = () => {
  const [panel, setPanel] = useState<MainPanel>(defaultPanel);

  const result = useValue(mainPanel$);

  useEffect(() => {
    const newPanel = JSON.parse(result);
    setPanel({
      title: newPanel.title ?? defaultPanel.title,
      image: newPanel.image ?? defaultPanel.image,
      position: newPanel.position ?? defaultPanel.position,
      showPanel: newPanel.showPanel ?? defaultPanel.showPanel,
      showFloatingButton: newPanel.showFloatingButton ?? defaultPanel.showFloatingButton,
      state: newPanel.state ?? defaultPanel.state,
      items: newPanel.items ?? defaultPanel.items
    });
  }, [result]);

  return panel;
};

// Wrapper für Side-by-Side Layout (Phase Editor + GreenWave)
const ToolWrapper = styled.div`
  position: absolute;
  top: 50rem; /* V402.3.1 FE-C4: calc() nicht CS2-kompatibel — 10rem + ~40rem floatingToggleSize */
  left: 0rem;
  display: flex;
  flex-direction: row;
  gap: 8rem;
  margin: -10rem 0 0 -10rem;
  padding: 10rem 10rem 6rem 10rem;
`;

// Container für das Haupt-Panel (Phase Editor)
const MainContainer = styled.div`
  border-radius: 4rem;
  overflow: hidden;
`;

// Container für das GreenWave Panel
const GreenWaveContainer = styled.div`
  border-radius: 4rem;
  overflow: hidden;
  max-height: 100%;
`;

// V401.76: Game Load Counter — reagiert auf Save/Load Events
const gameLoadedCounter$ = bindValue<number>('C2VM.TLE', 'tle.gameLoadedCounter', 0);

export default function MainPanel() {
  const [showFloatingButton, setShowFloatingButton] = useState(false);
  const [showPanel, setShowPanel] = useState(false);
  const [showGreenWavePanel, setShowGreenWavePanel] = useState(false);
  const [showMobilityHubPanel, setShowMobilityHubPanel] = useState(false);
  const [showTransitPanel, setShowTransitPanel] = useState(false);

  // V400.35: Depot Zones Panel state
  const [showDepotZonesPanel, setShowDepotZonesPanel] = useState(false);
  const [depotZonesLineId, setDepotZonesLineId] = useState<number | null>(null);
  const [depotZonesLineName, setDepotZonesLineName] = useState<string>('');
  // V400.59: Track when Transit Panel should be hidden (drawing OR zones tab)
  const [hideTransitPanel, setHideTransitPanel] = useState(false);
  // V400.59: Remember expanded line when Transit Panel is temporarily hidden
  // V418.59: Multi-Expand — mehrere Karten gleichzeitig offen
  const [transitExpandedLines, setTransitExpandedLines] = useState<Set<number>>(new Set());

  // V401.76: Track game loads to reset UI state
  const gameLoadedCounter = useValue(gameLoadedCounter$);

  // V401.76: Reset all panel states when game is loaded
  // Verhindert stale entity references nach Save/Load
  useEffect(() => {
    // Skip initial mount (counter starts at 0, first load sets it to 1)
    if (gameLoadedCounter === 0) return;

    // Reset Depot Zones Panel
    setShowDepotZonesPanel(false);
    setDepotZonesLineId(null);
    setDepotZonesLineName('');
    setHideTransitPanel(false);

    // Reset Transit Panel
    setShowTransitPanel(false);
    setTransitExpandedLines(new Set());

    // Reset andere Panels
    setShowGreenWavePanel(false);
    setShowMobilityHubPanel(false);

    // Dragging state auch resetten
    setDragging(false);
  }, [gameLoadedCounter]);

  const [top, setTop] = useState(-999999);
  const [left, setLeft] = useState(-999999);
  const [dragging, setDragging] = useState(false);
  const [recalc, setRecalc] = useState({});

  const [container, setContainer] = useState<Element | null>(null);
  const [toolSideColumn, setToolSideColumn] = useState<Element | null>(null);

  const panel = useMainPanel();

  const containerRef = useCallback((el: Element | null) => setContainer(el), []);

  useEffect(() => {
    setShowPanel(panel.showPanel);
    setShowFloatingButton(panel.showFloatingButton);
    if (!dragging) {
      setTop(panel.position.top);
      setLeft(panel.position.left);
    }
  }, [panel.showPanel, panel.showFloatingButton, panel.position.top, panel.position.left, dragging]);

  // Close GreenWavePanel when main panel closes or state changes away from CustomPhase
  useEffect(() => {
    if (!panel.showPanel || panel.state !== MainPanelState.CustomPhase) {
      setShowGreenWavePanel(false);
    }
  }, [panel.showPanel, panel.state]);

  // V419.28: Schließe Sub-Panels bei State-Wechsel zu Empty/CustomPhase/Hidden
  // Verhindert dass Transit/DepotZones Panel neben JunctionSelection angezeigt wird
  useEffect(() => {
    if (panel.state === MainPanelState.Empty ||
        panel.state === MainPanelState.CustomPhase ||
        panel.state === MainPanelState.Hidden) {
      setShowTransitPanel(false);
      setShowDepotZonesPanel(false);
      setDepotZonesLineId(null);
      setDepotZonesLineName('');
      setHideTransitPanel(false);
      setShowMobilityHubPanel(false);
    }
  }, [panel.state]);

  // Save everything when the panel is closed
  useEffect(() => {
    return () => {
      engine.call("C2VM.TLE.CallMainPanelSave", "{}");
    };
  }, []);

  useEffect(() => {
    setToolSideColumn(document.querySelector(".tool-side-column_l9i"));
    if (container && showPanel) {
      const resizeObserver = new ResizeObserver(() => setRecalc({}));
      resizeObserver.observe(container);
      resizeObserver.observe(document.body);
      return () => resizeObserver.disconnect();
    }
  }, [container, showPanel]);

  const floatingButtonClickHandler = useCallback(() => {
    if (panel.showPanel) {
      engine.call("C2VM.TLE.CallSetMainPanelState", JSON.stringify({value: `${MainPanelState.Hidden}`}));
    } else {
      engine.call("C2VM.TLE.CallSetMainPanelState", JSON.stringify({value: `${MainPanelState.FunctionSelection}`}));
    }
  }, [panel.showPanel]);

  const mouseDownHandler = useCallback((_event: React.MouseEvent<HTMLElement>) => {
    if (container) {
      const rect = container.getBoundingClientRect();
      setTop(rect.top);
      setLeft(rect.left);
      setDragging(true);
    }
  }, [container]);
  const mouseUpHandler = useCallback((_event: MouseEvent) => {
    if (container) {
      const rect = container.getBoundingClientRect();
      engine.call("C2VM.TLE.CallMainPanelUpdatePosition", JSON.stringify({top: Math.floor(rect.top), left: Math.floor(rect.left)}));
    }
    setDragging(false);
  }, [container]);
  const mouseMoveHandler = useCallback((event: MouseEvent) => {
    setTop((prev) => prev + event.movementY);
    setLeft((prev) => prev + event.movementX);
  }, []);

  useEffect(() => {
    if (dragging) {
      document.body.addEventListener("mouseup", mouseUpHandler);
      document.body.addEventListener("mousemove", mouseMoveHandler);
      return () => {
        document.body.removeEventListener("mouseup", mouseUpHandler);
        document.body.removeEventListener("mousemove", mouseMoveHandler);
      };
    }
  }, [dragging, mouseUpHandler, mouseMoveHandler]);

  const style: React.CSSProperties = useMemo(() => {
    const result: React.CSSProperties = {
      display: showPanel ? "flex" : "none"
    };
    if (container && toolSideColumn) {
      const containerRect = container.getBoundingClientRect();
      const toolSideColumnRect = toolSideColumn.getBoundingClientRect();
      result.maxHeight = Math.max(200, toolSideColumnRect.top - containerRect.top);
      if (top > -999999 && left > -999999) {
        result.top = Math.min(top, toolSideColumnRect.top - 200);
        result.left = Math.min(left, document.body.clientWidth - containerRect.width);
        result.top = Math.max(result.top, 0);
        result.left = Math.max(result.left, 0);
      }
    }
    return result;
  }, [showPanel, top, left, container, toolSideColumn, recalc, panel]);

  // Handlers für GreenWavePanel
  const handleOpenGreenWave = useCallback(() => setShowGreenWavePanel(true), []);
  const handleCloseGreenWave = useCallback(() => setShowGreenWavePanel(false), []);
  // V380: TCZ frozen - MobilityHub panel disabled
  const handleOpenMobilityHub = useCallback(() => {}, []); // V380: disabled
  const handleCloseMobilityHub = useCallback(() => setShowMobilityHubPanel(false), []);
  // V383: Transit Operations Dashboard
  const handleOpenTransitOps = useCallback(() => setShowTransitPanel(true), []);
  const handleCloseTransitOps = useCallback(() => setShowTransitPanel(false), []);

  // V400.35: Depot Zones handlers
  const handleOpenDepotZones = useCallback((lineId?: number, lineName?: string) => {
    setDepotZonesLineId(lineId ?? null);
    setDepotZonesLineName(lineName ?? '');
    setShowDepotZonesPanel(true);
  }, []);
  const handleCloseDepotZones = useCallback(() => {
    // V400.47: Reset drawing state when panel closes
    setHideTransitPanel(false);
    setShowDepotZonesPanel(false);
    setDepotZonesLineId(null);
    setDepotZonesLineName('');
  }, []);
  // V400.59: Called by DepotZonesPanel when transit panel should be hidden/shown
  const handleHideTransitPanel = useCallback((hide: boolean) => {
    setHideTransitPanel(hide);
  }, []);

  return (
    <>
      <FloatingButton
        show={showFloatingButton}
        src={tteIconPath}
        tooltip={panel.title}
        onClick={floatingButtonClickHandler}
      />
      <ToolWrapper
        ref={containerRef}
        style={style}
      >
        {/* MAIN CONTAINER - Phase Editor */}
        <MainContainer>
          {/* V420.3: Header nur für IntersectionMonitor — TrafficPanel hat eigenen Header */}
          {panel.state == MainPanelState.IntersectionMonitor && <Header title={panel.title} image={tteIconPath} onMouseDown={mouseDownHandler} />}

          {/* FUNCTION SELECTION */}
          {panel.state == MainPanelState.FunctionSelection && <FunctionSelection onOpenMobilityHub={handleOpenMobilityHub} onOpenTransitOps={handleOpenTransitOps} />}

          {/* V419.27: JUNCTION SELECTION - Neues Panel für Empty State */}
          {panel.state == MainPanelState.Empty && <JunctionSelection />}

          {/* V420.3: TRAFFIC PANEL - Neues Design für Main State */}
          {panel.state == MainPanelState.Main && (
            <TrafficPanel
              items={panel.items}
              onOpenGreenWave={handleOpenGreenWave}
            />
          )}

          {/* CONTENT - Legacy für IntersectionMonitor State */}
          {panel.state == MainPanelState.IntersectionMonitor && (
            <Content items={panel.items} onOpenGreenWave={handleOpenGreenWave} />
          )}
          {/* CUSTOM PHASE EDITOR */}
          {panel.state == MainPanelState.CustomPhase && (
            <CustomPhaseMainPanel 
              items={panel.items} 
              onOpenGreenWave={handleOpenGreenWave}
              isGreenWavePanelOpen={showGreenWavePanel}
            />
          )}
        </MainContainer>
        
        {/* GREENWAVE CONTAINER - Available in Main, IntersectionMonitor and CustomPhase states */}
        {(panel.state == MainPanelState.Main || panel.state == MainPanelState.IntersectionMonitor || panel.state == MainPanelState.CustomPhase) && showGreenWavePanel && (
          <GreenWaveContainer>
            <GreenWavePanel onClose={handleCloseGreenWave} />
          </GreenWaveContainer>
        )}
      
        
        {/* MOBILITY HUB PANEL - V307 */}
        {showMobilityHubPanel && (
          <GreenWaveContainer>
            <MobilityHubPanel onClose={handleCloseMobilityHub} />
          </GreenWaveContainer>
        )}

        {/* TRANSIT OPERATIONS DASHBOARD - V383 (V400.59: hide during zones tab or drawing) */}
        {showTransitPanel && !hideTransitPanel && (
          <GreenWaveContainer>
            <TransitOperationsPanel
              onClose={handleCloseTransitOps}
              onOpenDepotZones={handleOpenDepotZones}
              expandedLines={transitExpandedLines}
              onExpandedLinesChange={setTransitExpandedLines}
            />
          </GreenWaveContainer>
        )}

        {/* V400.35: DEPOT ZONES PANEL */}
        {showDepotZonesPanel && (
          <GreenWaveContainer>
            <DepotZonesPanel
              onClose={handleCloseDepotZones}
              selectedLineId={depotZonesLineId}
              selectedLineName={depotZonesLineName}
              onHideTransitPanel={handleHideTransitPanel}
            />
          </GreenWaveContainer>
        )}
      </ToolWrapper>
    </>
  );
}
