import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import styled from 'styled-components';

import engine from 'cohtml/cohtml';
import { bindValue, useValue } from 'cs2/api';
import { getModule } from 'cs2/modding';

import { MainPanelState } from '@/constants';
import { buttonPosition$ } from '../../index';

import Header from './header';
import Content from './content';
import TrafficPanel from '@/components/traffic-panel';

import FloatingButton from '@/components/common/floating-button';
import CustomPhaseMainPanel from '@/components/custom-phase-tool/main-panel';
import FunctionSelection from '@/components/function-selection';
import JunctionSelection from '@/components/junction-selection';
import GreenWavePanel from '@/components/custom-phase-tool/main-panel/GreenWavePanel';
import MobilityHubPanel from '@/components/mobility-hub';
import TransitOperationsPanel, { isTransitTab } from '@/components/transit-operations';
import type { TransitTab } from '@/components/transit-operations'; // V443.31: Reiter-Typ fuer den Hotkey-Kommandokanal
import DepotZonesPanel from '@/components/depot-zones';
import FlowRiversPanel from '@/components/flow-rivers'; // V427.1: Flow Rivers
import SimSettingsPanel from '@/components/sim-settings'; // V442.55: Simulationseinstellungen
import TrafficRulesPanel from '@/components/traffic-rules'; // V444.0: Traffic Rules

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

// V442.19 [ESC-Support]: Vanilla-Binding des aktiven Infoviews (InfoviewsUISystem.BindActiveInfoview,
// liefert {entity, id, icon, ...} oder null; id = Prefab-Name). Wir beobachten damit, wann UNSER
// Grau-Infoview "TTEFlowRivers" aktiv wird — s. escAttachKey-Kommentar unten.
const activeInfoview$ = bindValue<any>("infoviews", "activeInfoview", null);

// V442.17 [ESC-Support]: Vanilla-Baustein fuer UI-Input-Actions (game-ui Bundle, Modul
// "input-action-consumer.tsx"). Mit ignoreFocusState laeuft er als AlwaysActive im
// UI-Input-Stack und VERBRAUCHT die "Close"-Action (ESC) — das Pause-Menue bleibt dann zu,
// exakt die Mechanik der Vanilla-Panels (CloseConsumer = dieselbe Komponente mit action
// "Close"). DEFENSIV aufgeloest: zieht das Spiel das Modul in einem Patch um,
// entfaellt nur der ESC-Support — die Panels selbst laufen unveraendert weiter.
// V442.19 (Testrunde 7: "ESC tut nichts" — Ursache am Bundle belegt): Der UI-Input-Stack
// wird bei jedem Rebuild in ATTACH-REIHENFOLGE neu aufgebaut, und Vanilla-InputActionBarrier
// (input-action-barrier.tsx) RAEUMEN dabei per removeWhere alle frueher gepushten Eintraege
// weg (Textfelder raeumen z.B. fast alles, Screens/Selectables gezielt). Ein PERMANENT beim
// App-Boot gemounteter AlwaysActive-Consumer (der V442.17-Einbau) attacht VOR jedem spaeter
// gemounteten Barrier und verliert deshalb IMMER — still, ohne Fehler. Vanillas eigene
// AlwaysActive-Nutzung (Elevation-Toolbar) funktioniert nur, weil sie erst BEIM
// Tool-Aktivieren mountet (= spaet attacht). Fix s. escAttachKey unten: mounten erst wenn
// ein TTE-Panel offen ist + Re-Attach bei jeder Konstellations-Aenderung.
let VanillaInputActionConsumer: any = null;
try {
  VanillaInputActionConsumer = getModule("game-ui/common/input-events/input-action-consumer.tsx", "InputActionConsumer");
} catch {
  VanillaInputActionConsumer = null;
}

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
  /* V443.34 (N2): gap entfernt — Cohtml ignoriert gap, Ist-Zustand war 0 Abstand.
     Falls Abstand gewuenscht: margin-left: 8rem auf GreenWaveContainer */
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

// V443.31: Hotkey-Kommandokanal Backend -> Frontend. Formel-Quelle der kind/arg-Strings ist
// UISystem.KeyBindings.cs (kPanelCommand*). Wert = {seq, kind, arg, state}: seq = laufende Nummer
// (0 = noch kein Kommando, ein leeres kind = Reset beim Game-Load), state = der Hauptfenster-State,
// den das Backend beim Push gesetzt hatte — der Effekt in MainPanel wartet darauf (s. dort).
const panelCommand$ = bindValue<string>('C2VM.TLE', 'tle.panelCommand', '{}');

type TransitTabRequest = { tab: TransitTab; seq: number } | null;

export default function MainPanel() {
  const [showFloatingButton, setShowFloatingButton] = useState(false);
  const btnPositionMode = useValue(buttonPosition$); // V445.3: 0=Toolbar, 1=UMM
  const [showPanel, setShowPanel] = useState(false);
  const [showGreenWavePanel, setShowGreenWavePanel] = useState(false);
  const [showMobilityHubPanel, setShowMobilityHubPanel] = useState(false);
  const [showTransitPanel, setShowTransitPanel] = useState(false);
  // V427.1: Flow Rivers Panel state
  const [showFlowRiversPanel, setShowFlowRiversPanel] = useState(false);
  // V442.55: Simulationseinstellungen Panel state
  const [showSimSettingsPanel, setShowSimSettingsPanel] = useState(false);
  const [showTrafficRulesPanel, setShowTrafficRulesPanel] = useState(false); // V444.0
  // V443.31: Reiter-Anforderung per Hotkey fuer die Verkehrsleitzentrale (neues Objekt je Kommando,
  // null sobald das Fenster schliesst — ein spaeteres manuelles Oeffnen startet wieder auf "Übersicht")
  const [transitTabRequest, setTransitTabRequest] = useState<TransitTabRequest>(null);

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
    setTransitTabRequest(null); // V443.31

    // Reset andere Panels
    setShowGreenWavePanel(false);
    setShowMobilityHubPanel(false);
    setShowFlowRiversPanel(false); // V427.1
    setShowSimSettingsPanel(false); // V442.55
    setShowTrafficRulesPanel(false); // V444.0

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
      setTransitTabRequest(null); // V443.31
      setShowDepotZonesPanel(false);
      setDepotZonesLineId(null);
      setDepotZonesLineName('');
      setHideTransitPanel(false);
      setShowMobilityHubPanel(false);
      setShowFlowRiversPanel(false); // V427.1
      setShowSimSettingsPanel(false); // V442.55
      setShowTrafficRulesPanel(false); // V444.0
    }
  }, [panel.state]);

  // Save everything when the panel is closed
  useEffect(() => {
    return () => {
      engine.call("C2VM.TLE.CallMainPanelSave", "{}");
    };
  }, []);

  // V442.73: Debug-Logging für Legacy-States (Deaktivierungs-Kandidaten)
  // Beim Ingame-Test prüfen: erscheint eine dieser Warnungen? Wenn nein → States auskommentierbar.
  useEffect(() => {
    if (panel.state === MainPanelState.CustomPhase) {
      console.warn('[TTE-DEBUG] Legacy State 4 (CustomPhase) gerendert — dieser Code-Pfad sollte nicht mehr erreichbar sein.');
    }
    if (panel.state === MainPanelState.IntersectionMonitor) {
      console.warn('[TTE-DEBUG] Legacy State 5 (IntersectionMonitor) gerendert — dieser Code-Pfad sollte nicht mehr erreichbar sein.');
    }
  }, [panel.state]);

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
  const handleCloseTransitOps = useCallback(() => { setShowTransitPanel(false); setTransitTabRequest(null); }, []); // V443.31: Reiter-Anforderung mit verwerfen
  // V427.1: Flow Rivers handlers
  const handleOpenFlowRivers = useCallback(() => setShowFlowRiversPanel(true), []);
  const handleCloseFlowRivers = useCallback(() => setShowFlowRiversPanel(false), []);
  // V442.55: Sim Settings handlers
  const handleOpenSimSettings = useCallback(() => setShowSimSettingsPanel(true), []);
  const handleCloseSimSettings = useCallback(() => setShowSimSettingsPanel(false), []);
  const handleOpenTrafficRules = useCallback(() => setShowTrafficRulesPanel(true), []); // V444.0
  const handleCloseTrafficRules = useCallback(() => setShowTrafficRulesPanel(false), []); // V444.0

  // V443.31: Hotkey-Kommandos ausfuehren (Backend: UISystem.KeyBindings.cs, PushPanelCommand).
  // Regeln, in dieser Reihenfolge:
  //  - Ohne `seq` ist es der Binding-Default '{}' (noch kein Backend-Wert) -> ignorieren.
  //  - Der ERSTE echte Backend-Wert ist nur die Baseline (nie ausfuehren): so wiederholt ein UI-Neu-Mount
  //    nie das letzte Kommando der laufenden Sitzung.
  //  - Dieselbe seq wie zuletzt -> bereits erledigt (der Effekt laeuft auch bei jedem panel.state-Wechsel).
  //  - Leeres kind = Reset-Push beim Game-Load -> nur die Sequenz uebernehmen.
  //  - Das Kommando wartet, bis panel.state den vom Backend mitgesendeten Ziel-State zeigt: das Backend
  //    stellt das Hauptfenster VOR dem Push (z.B. FunctionSelection), und die beiden Pushes (GetMainPanel,
  //    panelCommand) duerfen in beliebiger Reihenfolge ankommen. Der V419.28-Effekt oben schliesst bei
  //    Empty/CustomPhase/Hidden alle Sub-Fenster — weil wir erst im Ziel-State handeln, kann er ein per
  //    Hotkey geoeffnetes Fenster nicht mehr "hinterher" schliessen.
  const panelCommandJson = useValue(panelCommand$);
  const lastPanelCommandSeqRef = useRef<number | null>(null);
  useEffect(() => {
    let cmd: { seq?: number; kind?: string; arg?: string; state?: number };
    try { cmd = JSON.parse(panelCommandJson || '{}'); } catch { return; }
    if (typeof cmd.seq !== 'number') return;
    if (lastPanelCommandSeqRef.current === null) { lastPanelCommandSeqRef.current = cmd.seq; return; }
    if (cmd.seq === lastPanelCommandSeqRef.current) return;
    if (!cmd.kind) { lastPanelCommandSeqRef.current = cmd.seq; return; }
    if (panel.state !== cmd.state) return;
    lastPanelCommandSeqRef.current = cmd.seq;
    switch (cmd.kind) {
      case 'trafficCenter': {
        // Fenster auf (falls zu) + Reiter setzen (immer). Bei aktivem Depot-Zonen-Zeichenmodus bleibt das
        // Fenster ausgeblendet (hideTransitPanel) und uebernimmt den Reiter beim Wieder-Einblenden.
        const tab: TransitTab = isTransitTab(cmd.arg) ? cmd.arg : 'overview';
        setShowTransitPanel(true);
        setTransitTabRequest({ tab, seq: cmd.seq });
        break;
      }
      case 'flowRivers':
        setShowFlowRiversPanel(cmd.arg === 'open');
        break;
      case 'simSettings':
        setShowSimSettingsPanel(prev => !prev);
        break;
      default:
        console.warn(`[TTE] Unbekanntes panelCommand: ${cmd.kind}`);
    }
  }, [panelCommandJson, panel.state]);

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

  // V442.17 [ESC-Support, Zessons Testrunde 6 [4]]: ESC schliesst die TTE-Panels von
  // RECHTS nach LINKS. Die DOM-Reihenfolge im ToolWrapper (flex-row) IST die
  // Bildschirm-Reihenfolge links->rechts — "das rechteste zuerst" ist also exakt die
  // UMGEKEHRTE Render-Reihenfolge, deterministisch ohne Positions-Mathe.
  // Die Sichtbarkeits-Bedingungen sind 1:1 die Render-Bedingungen unten (den
  // GEZEICHNETEN Zustand messen — ein nur logisch offenes, aber nicht gerendertes
  // Panel darf keinen ESC-Druck verschlucken).
  // DEFENSIVE: Das Haupt-Panel wird im CustomPhase-State (Phasen-Editor mit aktivem
  // Werkzeug) bewusst NICHT per ESC geschlossen — dessen Lebenszyklus gehoert dem
  // Tool; ist sonst nichts offen, ist der Consumer NICHT GEMOUNTET (V442.19) und
  // ESC laeuft unverbraucht weiter, Vanilla entscheidet.
  const greenWaveVisible = (panel.state == MainPanelState.Main || panel.state == MainPanelState.IntersectionMonitor || panel.state == MainPanelState.CustomPhase) && showGreenWavePanel;
  const transitVisible = showTransitPanel && !hideTransitPanel;
  const mainCloseable = showPanel && panel.state != MainPanelState.CustomPhase;
  const escClosable = showTrafficRulesPanel || showSimSettingsPanel || showFlowRiversPanel || showDepotZonesPanel
    || transitVisible || showMobilityHubPanel || greenWaveVisible || mainCloseable;

  const escCloseHandler = useCallback(() => {
    // V442.55: SimSettings ist das rechteste Panel nach Flow Rivers — ESC schliesst rechts->links
    if (showTrafficRulesPanel) { handleCloseTrafficRules(); return; } // V444.0: rechtestes Panel
    if (showSimSettingsPanel) { handleCloseSimSettings(); return; }
    if (showFlowRiversPanel) { handleCloseFlowRivers(); return; }
    if (showDepotZonesPanel) { handleCloseDepotZones(); return; }
    if (showTransitPanel && !hideTransitPanel) { handleCloseTransitOps(); return; }
    if (showMobilityHubPanel) { handleCloseMobilityHub(); return; }
    if (greenWaveVisible) { handleCloseGreenWave(); return; }
    if (showPanel && panel.state != MainPanelState.CustomPhase) {
      // identisch zum FloatingButton-Klick bei offenem Panel (eine Formel-Quelle des Schliessens)
      engine.call("C2VM.TLE.CallSetMainPanelState", JSON.stringify({value: `${MainPanelState.Hidden}`}));
    }
  }, [showTrafficRulesPanel, showSimSettingsPanel, showFlowRiversPanel, showDepotZonesPanel, showTransitPanel, hideTransitPanel,
      showMobilityHubPanel, greenWaveVisible, showPanel, panel.state,
      handleCloseTrafficRules, handleCloseSimSettings, handleCloseFlowRivers, handleCloseDepotZones, handleCloseTransitOps,
      handleCloseMobilityHub, handleCloseGreenWave]);

  // Objekt-Identitaet stabil halten — der Consumer vergleicht actions shallow (React.memo)
  const escActions = useMemo(() => ({ Close: escCloseHandler }), [escCloseHandler]);

  // V442.19 [ESC-Support, Attach-Ordnung]: Im UI-Input-Stack gewinnt der ZULETZT attachte
  // Handler (dispatch laeuft von hinten). Der Consumer wird deshalb (a) erst gemountet,
  // wenn ueberhaupt ein TTE-Panel offen ist, und (b) ueber diesen key bei JEDER Aenderung
  // der Panel-Konstellation neu gemountet -> detach+attach ans Stack-ENDE. Damit schlaegt
  // das juengst geoeffnete TTE-Panel aeltere Vanilla-Panels, waehrend ein NACH uns
  // geoeffnetes Vanilla-Panel korrekt zuerst schliesst (Vanilla-Intuition bleibt).
  // escEpoch: Wird UNSER Grau-Infoview aktiv (Fensterchen links oben mountet seinen
  // eigenen focus-basierten CloseConsumer), bumpen wir den key einen Render-Zyklus
  // SPAETER -> wir attachen garantiert NACH dem Fensterchen -> ESC schliesst erst die
  // TTE-Panels rechts->links und das Grau-Fensterchen als LETZTES (Zessons-Wunsch [1]);
  // erst wenn kein TTE-Panel mehr offen ist, faellt ESC ans Fensterchen/Vanilla durch.
  // FREMDE Infoviews bumpen bewusst NICHT: oeffnet der User z.B. die Stromansicht,
  // schliesst ESC diese zuerst — sie ist das juengste Panel, das ist Vanilla-korrekt.
  const activeInfoview = useValue(activeInfoview$);
  const tteInfoviewActive = activeInfoview?.id === "TTEFlowRivers";
  const [escEpoch, setEscEpoch] = useState(0);
  useEffect(() => {
    if (tteInfoviewActive) setEscEpoch(e => e + 1);
  }, [tteInfoviewActive]);
  const escAttachKey = `${escEpoch}|${showTrafficRulesPanel ? 1 : 0}${showSimSettingsPanel ? 1 : 0}${showFlowRiversPanel ? 1 : 0}${showDepotZonesPanel ? 1 : 0}${transitVisible ? 1 : 0}${showMobilityHubPanel ? 1 : 0}${greenWaveVisible ? 1 : 0}${mainCloseable ? 1 : 0}`;

  return (
    <>
      {/* V442.19 [ESC-Support]: rendert bei ignoreFocusState nur ein Fragment (kein DOM).
          Mount NUR bei offenem TTE-Panel + key-Remount fuer die Attach-Ordnung (s.o.) —
          ohne offene Panels ist ESC 100% vanilla (Consumer komplett detacht). */}
      {VanillaInputActionConsumer && escClosable && (
        <VanillaInputActionConsumer key={escAttachKey} actions={escActions} ignoreFocusState={true} />
      )}
      {/* V445.3: FloatingButton versteckt sich im UMM-Modus (Button ist dann im UMM-Panel) */}
      <FloatingButton
        show={showFloatingButton && btnPositionMode !== 1}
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
          {panel.state == MainPanelState.FunctionSelection && <FunctionSelection onOpenMobilityHub={handleOpenMobilityHub} onOpenTransitOps={handleOpenTransitOps} onOpenFlowRivers={handleOpenFlowRivers} onOpenSimSettings={handleOpenSimSettings} onOpenTrafficRules={handleOpenTrafficRules} />}

          {/* V419.27: JUNCTION SELECTION - Neues Panel für Empty State */}
          {panel.state == MainPanelState.Empty && <JunctionSelection />}

          {/* V420.3: TRAFFIC PANEL - Neues Design für Main State */}
          {panel.state == MainPanelState.Main && (
            <TrafficPanel
              items={panel.items}
              onOpenGreenWave={handleOpenGreenWave}
            />
          )}

          {/* CONTENT - Legacy für IntersectionMonitor State — V442.73: Debug-Logging (Deaktivierungs-Kandidat) */}
          {panel.state == MainPanelState.IntersectionMonitor && (
            <Content items={panel.items} onOpenGreenWave={handleOpenGreenWave} />
          )}
          {/* CUSTOM PHASE EDITOR — V442.73: Debug-Logging (Deaktivierungs-Kandidat) */}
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
              tabRequest={transitTabRequest}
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

        {/* V427.1: FLOW RIVERS PANEL */}
        {showFlowRiversPanel && (
          <GreenWaveContainer>
            <FlowRiversPanel onClose={handleCloseFlowRivers} />
          </GreenWaveContainer>
        )}

        {/* V442.55: SIMULATIONSEINSTELLUNGEN PANEL */}
        {showSimSettingsPanel && (
          <GreenWaveContainer>
            <SimSettingsPanel onClose={handleCloseSimSettings} />
          </GreenWaveContainer>
        )}
        {showTrafficRulesPanel && (
          <GreenWaveContainer>
            <TrafficRulesPanel onClose={handleCloseTrafficRules} />
          </GreenWaveContainer>
        )}
      </ToolWrapper>
    </>
  );
}
