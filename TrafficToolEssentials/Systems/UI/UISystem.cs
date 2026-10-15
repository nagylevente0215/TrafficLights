using System;
using System.Collections.Generic;
using System.Globalization;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using C2VM.TrafficToolEssentials.Systems.Update;
using C2VM.TrafficToolEssentials.Utils;
using Colossal.Entities; // V442.93: TryGetBuffer-Extension (Snapshot-Restore vor CTL-Remove)
using Colossal.UI.Binding;
using Game;
using Game.Common;
using Game.Net; // V443.39 (B-6): TrafficLights fuer ComputeGizmoSignature
using Game.Rendering;
using Game.SceneFlow;
using Game.Simulation;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem : UISystemBase
{
    public enum MainPanelState : int
    {
        Hidden = 0,
        FunctionSelection = 1,
        Empty = 2,
        Main = 3,
        CustomPhase = 4,
        IntersectionMonitor = 5,
    }

    private bool m_ShowNotificationUnsaved;

    public MainPanelState m_MainPanelState { get; private set; }

    public Entity m_SelectedEntity { get; private set; }

    private CustomTrafficLights m_CustomTrafficLights;

    private Game.City.CityConfigurationSystem m_CityConfigurationSystem;

    // V172: TimeSystem for current game time
    private Game.Simulation.TimeSystem m_TimeSystem;

    private RenderSystem m_RenderSystem;

    private Tool.ToolSystem m_ToolSystem;

    private Update.ModificationUpdateSystem m_ModificationUpdateSystem;

    private SimulationUpdateSystem m_SimulationUpdateSystem;

    // Green Wave Sync System
    internal TrafficLightSystems.Simulation.SyncGroupSystem m_SyncGroupSystem;
#if TCZ_ENABLED
    // V372: TrafficControlZoneSystem (replaces ParkAndRideZoneSystem)
    internal MobilityHub.TrafficControlZoneSystem m_TrafficControlZoneSystem;
    // V369: Mobility Hub Selection System (Observer Pattern statt Tool)
    internal MobilityHub.MobilityHubSelectionSystem m_MobilityHubSelectionSystem;
    // V369-FIX: Zone Overlay System (für Enabled-Steuerung bei Panel open/close)
    internal MobilityHub.ZoneOverlaySystem m_ZoneOverlaySystem;
#endif

    // V400.43: Depot Zone Systems (EIGENSTAENDIG — kein TCZ-Bezug!)
    internal DepotZone.DepotZoneSystem m_DepotZoneSystem;
    internal DepotZone.DepotZoneToolSystem m_DepotZoneToolSystem;  // V400.70
    internal DepotZone.DepotZoneOverlaySystem m_DepotZoneOverlaySystem;

    // V444.0: Service Time Windows — Live-Dashboard-Felder (gecached, nicht pro JSON-Aufruf lookupen)
    internal ServiceTimeWindow.ServiceTimeWindowSystem m_ServiceTimeWindowSystem;
    // V445.0: Service-Fahrzeug-Bedarf (m_Need[] je Service, -1 = keine Daten) — ins VehicleStats-JSON (IV-Tab Bedarfsleiste)
    internal ServiceTimeWindow.ServiceDemandSystem m_ServiceDemandSystem;
    // V444.1: Periodischer Push fuer Live-Dashboard (nur bei sichtbarem Panel)
    internal bool m_TrafficRulesPanelVisible;
    private int m_TrafficRulesLiveCounter;

    // V427.1: Flow Rivers (System-Referenz gehoert in die Haupt-Datei — partial class Pattern)
    internal FlowRivers.FlowRiversSystem m_FlowRiversSystem;

    // V442.7 (Zessons [7]): m_FlowTraceSystem entfernt (Fluss-Spur-Rueckbau).

    private Camera m_Camera;

    private int m_ScreenHeight;

    private CameraUpdateSystem m_CameraUpdateSystem;

    // V422.27: m_CameraPosition entfernt (V422.26 updatet ScreenPoints jeden Frame, kein Position-Tracking nötig)

    private List<UITypes.WorldPosition> m_WorldPositionList;

    private Dictionary<Entity, NativeArray<NodeUtils.EdgeInfo>> m_EdgeInfoDictionary;

    private int m_DebugDisplayGroup;

    // Delayed redraw after paste (500ms)
    private float m_PendingRedrawTime = -1f;

    // V450.1 (F-05-Vorbedingung, Debug-only): Hitch-Messung des Vanilla-Node-Rebuilds nach einem Updated-Edit.
    // F-05 (TTEReinit statt Updated, workspace/2026-10-12/F05_TTEReinit_Entwurf.md) ist zurueckgestellt, bis der Hitch
    // beziffert ist — der Entwurf nennt das selbst als Vorbedingung (< ~15 ms = Komfort, darueber Pflicht). Messung:
    // OnUpdate (UIUpdate, MainLoop) stempelt jeden Frame; UpdateEntity(addUpdated) laeuft in GameManager.UpdateUI NACH
    // dem OnUpdate desselben Frames N, der Vanilla-Rebuild in den Modification-Phasen des MainLoop von Frame N+1 VOR
    // dessen OnUpdate => das Delta OnUpdate(N+1) - OnUpdate(N) enthaelt den Rebuild genau einmal (plus Render/Sim des
    // Frames N wie jedes andere Delta). Baseline = EMA der Deltas ohne Rebuild; "Rebuild-Hitch" = Delta - Baseline.
    // Zwei Frames werden geloggt (ModificationEnd/Pathfind/Batches koennen in den Folgeframe reichen). Deutbar nur bei
    // PAUSE und ruhender Kamera (Sim-/Render-Rauschen minimal). Kein Sim-Einfluss, nur bei Debug-Logging aktiv.
    private long m_HitchFrameStamp;        // Stopwatch-Ticks des letzten OnUpdate (0 = kein Vorframe / Messung aus)
    private double m_HitchBaselineMs;      // EMA der Frame-Deltas ohne Rebuild (0 = noch keine Baseline)
    private int m_HitchPendingFrames;      // > 0: die naechsten Deltas sind Rebuild-Frames und werden geloggt

    // V443.39 (B-6 perf): Gizmo-Signatur-Gate — SimulationUpdate ruft RedrawGizmo 4x pro 64 Sim-Frames
    // (UpdateFrame-Bucket trifft 4 aufeinanderfolgende Frames). Zwischen den 4 Aufrufen aendert sich
    // NICHTS (gleiche Phase, gleiche Selektion). Signatur-Vergleich spart 3 von 4 Rebuilds.
    // Alle event-getriebenen RedrawGizmo-Aufrufe (Klick, Paste, Toggle, ModificationUpdate)
    // updaten die Signatur am Ende von RedrawGizmo selbst.
    private int m_LastGizmoSignature = int.MinValue;
    
    // V421.00: Stats-Update alle 2 Sekunden (schneller für Live-Dashboard)
    private int m_DashboardUpdateCounter = 0;
    private uint m_LastDashboardSimFrame = 0; // V426.113: Sim-Frame-basiert
    private int m_IntersectionOverviewCounter = 0;
    private SimulationSystem m_SimulationSystem;      // V426.56: Pause-Detection via frameIndex
    private uint m_LastSimFrameIndex = 0;             // V426.56: Letzter bekannter Simulation-Frame
    private const int DASHBOARD_UPDATE_INTERVAL = 60; // 60 Sim-Frames ~ 1s bei 1x Speed

    // V420.33: Timer-Update jede Sekunde (schnell für Sekunden-Anzeige)
    private int m_TimerUpdateCounter = 0;
    private uint m_LastTimerSimFrame = 0; // V426.113: Sim-Frame-basiert
    private const int TIMER_UPDATE_INTERVAL = 60; // 60 Sim-Frames ~ 1s bei 1x Speed

    // V443.41 (Perf, CustomPhase-Throttle): SimulationUpdate feuert 4x je 64 Sim-Frames (SimulationUpdateSystem:
    // Bucket (frameIndex/4)&15 trifft 4 aufeinanderfolgende Frames, Decomp SimulationUtils.cs:155) und pushte im
    // CustomPhase-State jedes Mal das MainPanelBinding (GetMainPanel => Newtonsoft ~1-3 ms). Jeder 2. Aufruf
    // wird ausgelassen => 2x je 64 Frames. Nur Occupancy-/Flow-Zahlen betroffen; der Timer hat sein eigenes
    // Binding (m_PhaseTimerBinding), Editing-Klicks rufen m_MainPanelBinding.Update() direkt.
    // V443.42 (N-2 Audit): Counter laeuft frei (kein Reset bei Panel-Wechsel). Erster Push nach Oeffnen
    // ist NICHT durch den Counter garantiert — aber durch SetMainPanelState (:564, m_MainPanelBinding.Update()).
    private int m_CustomPhasePanelUpdateCounter = 0;
    public bool m_GreenWaveDashboardActive { get; set; } = false;

    // V443.18: Panel-Transparenz Binding (static fuer Settings-Setter-Zugriff)
    internal static GetterValueBinding<int> m_PanelTransparencyBinding;

    // V401.76: Counter der bei jedem Game Load inkrementiert wird
    // Frontend reagiert auf Aenderungen und resettet UI-State
    private int m_GameLoadedCounter = 0;
    private GetterValueBinding<int> m_GameLoadedCounterBinding;

    private UITypes.ScreenPoint m_MainPanelPosition;

    // V228: Cached EntityQuery for RedrawIcon - LAZY INIT to avoid null during game load!
    private EntityQuery m_IconQuery;
    
    // V231: Cached EntityQuery for UIBindings operations (RemoveFromGroup, SetOffset, etc.)
    // This query is ONLY CustomTrafficLights (no Node component)
    private EntityQuery m_TrafficLightsQuery;

    public TypeHandle m_TypeHandle;
    
    /// <summary>
    /// V228: SAFE lazy initialization for m_IconQuery.
    /// This prevents crashes when RedrawIcon is called BEFORE OnCreate completes!
    /// The old V219 approach crashed because m_IconQuery was null during game load.
    /// </summary>
    private EntityQuery GetOrCreateIconQuery()
    {
        if (m_IconQuery == default)
        {
            m_IconQuery = GetEntityQuery(
                ComponentType.ReadOnly<Game.Net.Node>(), 
                ComponentType.ReadOnly<CustomTrafficLights>()
            );
        }
        return m_IconQuery;
    }
    
    /// <summary>
    /// V231: SAFE lazy initialization for m_TrafficLightsQuery.
    /// Used by UIBindings for intersection operations (RemoveFromGroup, SetOffset).
    /// Prevents memory leak from GetEntityQuery() allocating on every call!
    /// </summary>
    internal EntityQuery GetOrCreateTrafficLightsQuery()
    {
        if (m_TrafficLightsQuery == default)
        {
            m_TrafficLightsQuery = GetEntityQuery(
                ComponentType.ReadOnly<CustomTrafficLights>()
            );
        }
        return m_TrafficLightsQuery;
    }

    protected override void OnCreate()
    {
        base.OnCreate();
        m_TypeHandle.AssignHandles(ref base.CheckedStateRef);

        m_Camera = Camera.main;
        m_ScreenHeight = Screen.height;
        m_MainPanelPosition = new(-999999, -999999);

        m_WorldPositionList = [];
        m_EdgeInfoDictionary = [];

        m_DebugDisplayGroup = -1;

        m_CameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
        m_CityConfigurationSystem = World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>();
        m_TimeSystem = World.GetOrCreateSystemManaged<Game.Simulation.TimeSystem>();  // V172
        m_RenderSystem = World.GetOrCreateSystemManaged<RenderSystem>();
        m_ToolSystem = World.GetOrCreateSystemManaged<Tool.ToolSystem>();
        m_ModificationUpdateSystem = World.GetOrCreateSystemManaged<Update.ModificationUpdateSystem>();
        m_SimulationUpdateSystem = World.GetOrCreateSystemManaged<SimulationUpdateSystem>();
        m_SyncGroupSystem = World.GetOrCreateSystemManaged<TrafficLightSystems.Simulation.SyncGroupSystem>();
#if TCZ_ENABLED
        // V372: TrafficControlZoneSystem (replaces ParkAndRideZoneSystem + MobilityHubSystem)
        m_TrafficControlZoneSystem = World.GetOrCreateSystemManaged<MobilityHub.TrafficControlZoneSystem>();
        // V369: Mobility Hub Selection System (Observer Pattern)
        m_MobilityHubSelectionSystem = World.GetOrCreateSystemManaged<MobilityHub.MobilityHubSelectionSystem>();
        // V369-FIX: Zone Overlay System (für Enabled-Steuerung)
        m_ZoneOverlaySystem = World.GetOrCreateSystemManaged<MobilityHub.ZoneOverlaySystem>();
#endif

        // V400.43: Depot Zone Systems (EIGENSTAENDIG)
        m_ServiceTimeWindowSystem = World.GetOrCreateSystemManaged<ServiceTimeWindow.ServiceTimeWindowSystem>(); // V444.0
        m_ServiceDemandSystem = World.GetOrCreateSystemManaged<ServiceTimeWindow.ServiceDemandSystem>(); // V445.0
        m_DepotZoneSystem = World.GetOrCreateSystemManaged<DepotZone.DepotZoneSystem>();
        m_DepotZoneToolSystem = World.GetOrCreateSystemManaged<DepotZone.DepotZoneToolSystem>();  // V400.70
        m_DepotZoneOverlaySystem = World.GetOrCreateSystemManaged<DepotZone.DepotZoneOverlaySystem>();

        // V427.1: Flow Rivers (V442.7: FlowTraceSystem-Referenz entfernt, Fluss-Spur-Rueckbau)
        m_FlowRiversSystem = World.GetOrCreateSystemManaged<FlowRivers.FlowRiversSystem>();

        // V382: Initialize transit bindings
        InitializeTransitBindings();

        m_ModificationUpdateSystem.Enabled = false;
        m_SimulationUpdateSystem.Enabled = false;

        AddUIBindings();
        // V382: Transit Operations bindings
        AddTransitBindings();
#if TCZ_ENABLED
        AddMobilityHubBindings();
#endif
        // V400.43: Depot Zone Bindings (EIGENSTAENDIG)
        AddDepotZoneBindings();
        // V426.08: Intersection Overview bindings
        AddIntersectionOverviewBindings();
        // V427.1: Flow Rivers bindings
        AddFlowRiversBindings();
        // V442.55: Simulationseinstellungen bindings
        AddSimSettingsBindings();
        // V443.38: GW-Dashboard Phasen-Overlay bindings (UISystem.GwDashboardBindings.cs)
        AddGwDashboardBindings();

        // V443.18: Panel-Transparenz Binding (Settings → Frontend)
        m_PanelTransparencyBinding = new GetterValueBinding<int>("C2VM.TLE", "tle.panelTransparency",
            () => Mod.m_Settings?.m_PanelTransparencyOption ?? 0);
        AddBinding(m_PanelTransparencyBinding);

        // V445.3: Button-Position (0 = Toolbar, 1 = UniversalModMenu).
        // GetterValueBinding: Getter wird beim OnCreate ausgewertet und beim Spielstart gepusht.
        // Aenderung im Options-Menue wirkt nach NEUSTART (kein manueller .Update()-Aufruf,
        // weil base.OnUpdate nie laeuft — CLAUDE.md: "AddUpdateBinding funktioniert nicht").
        AddBinding(new GetterValueBinding<int>("C2VM.TLE", "tle.buttonPosition",
            () => (int)(Mod.m_Settings?.m_ButtonPosition ?? TrafficToolEssentialsSettings.ButtonPositionMode.Toolbar)));

        SetupKeyBindings();
        UpdateLocale();

        GameManager.instance.localizationManager.onActiveDictionaryChanged += UpdateLocale;
    }

    protected override void OnUpdate()
    {
        // V450.1 (F-05-Vorbedingung): Frame-Delta-Messung — Begruendung an m_HitchFrameStamp.
        if (Mod.IsDebugLoggingEnabled)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            if (m_HitchFrameStamp != 0)
            {
                double deltaMs = (now - m_HitchFrameStamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                if (m_HitchPendingFrames > 0)
                {
                    m_HitchPendingFrames--;
                    Mod.LogDebug($"[V450.1 F05-DIAG] Frame +{2 - m_HitchPendingFrames} nach Updated-Edit: {deltaMs:F1} ms (Baseline {m_HitchBaselineMs:F1} ms, Rebuild-Hitch ~{deltaMs - m_HitchBaselineMs:F1} ms) — Vanilla-Node-Rebuild der Modification-Phasen; nur bei PAUSE + ruhender Kamera deutbar");
                }
                else
                {
                    m_HitchBaselineMs = m_HitchBaselineMs <= 0 ? deltaMs : m_HitchBaselineMs * 0.9 + deltaMs * 0.1;
                }
            }
            m_HitchFrameStamp = now;
        }
        else if (m_HitchFrameStamp != 0)
        {
            m_HitchFrameStamp = 0;
            m_HitchBaselineMs = 0;
            m_HitchPendingFrames = 0;
        }

        // V422.26: JEDEN Frame updaten wenn Panels sichtbar sind (nicht nur bei Position-Änderung)
        // Kamera-Rotation ändert m_CameraUpdateSystem.position NICHT (Pivot bleibt gleich),
        // aber WorldToScreenPoint() gibt andere Koordinaten → Panels driften sonst bei Rotation.
        if (m_WorldPositionList.Count > 0)
        {
            m_ScreenPointBinding.Update();
        }
        
        // Check for pending delayed redraw
        if (m_PendingRedrawTime > 0 && UnityEngine.Time.time >= m_PendingRedrawTime)
        {
            m_PendingRedrawTime = -1f;
            RedrawGizmo();
            Mod.LogDebug("[DelayedRedraw] Gizmo redrawn after paste");
        }

        // V443.45 (M-2 Fix): Post-Load-Refresh aus SimulationUpdate hierher verschoben.
        // SimulationUpdate laeuft NUR mit selektierter Entity (SimulationUpdateSystem:23) —
        // nach Load ist m_SelectedEntity = Null → Counter tickte dort NIE herunter → Push
        // feuerte nie. In OnUpdate laeuft der Counter unabhaengig von der Selektion.
        // Der Push ist ein Sicherheitsnetz: SyncGroupSystem laedt Gruppen asynchron nach dem
        // Load, der Push ~1 Sekunde spaeter stellt sicher dass das MainPanel frische Gruppen-
        // Daten hat. Bei Hidden-Panel ist der Push ein No-op (Frontend ignoriert ihn).
        if (m_PostLoadRefreshCounter > 0)
        {
            m_PostLoadRefreshCounter--;
            if (m_PostLoadRefreshCounter == 0)
            {
                m_MainPanelBinding.Update();
                Mod.LogDebug("[UISystem] Post-load refresh: Updated MainPanelBinding for sync groups");
            }
        }

        // V444.1: Traffic Rules Live-Dashboard — periodischer Push (~1/Sek, nur bei sichtbarem Panel).
        // Steuert Spielzeit-Anzeige, Status-Dots, Blocked-Counter, Rush-Countdown, 24h-Zeitleiste.
        if (m_TrafficRulesPanelVisible && m_SimSettingsStateBinding != null)
        {
            m_TrafficRulesLiveCounter++;
            if (m_TrafficRulesLiveCounter >= 60) // ~1/Sek bei 60fps
            {
                m_TrafficRulesLiveCounter = 0;
                m_SimSettingsStateBinding.Update();
                m_TrafficRulesStateBinding?.Update();
            }
        }

        // === GREEN WAVE SYNC ===
        // V422.30: UpdateSync is now called from PatchedTrafficLightSystem.OnUpdate()
        // to ensure correct execution order (sync BEFORE traffic light job).
        // Previously running here (UI SystemGroup) caused a write-after-write hazard
        // because UI systems execute AFTER SimulationSystemGroup.
        
        // V145: Live update for Main Panel (Traffic Summary, Flow Status, etc.)
        // V426.113: Sim-Frame-basierter Counter (FPS-unabhaengig)
        if (m_MainPanelState != MainPanelState.Hidden && m_MainPanelBinding != null)
        {
            uint dashSimFrame = m_SimulationSystem.frameIndex;
            if (dashSimFrame != m_LastDashboardSimFrame)
            {
                m_LastDashboardSimFrame = dashSimFrame;
                m_DashboardUpdateCounter++;
                if (m_DashboardUpdateCounter >= DASHBOARD_UPDATE_INTERVAL)
                {
                    m_DashboardUpdateCounter = 0;
                    m_MainPanelBinding.Update();
                    LogGwOverlayStats(); // V443.38: Debug-Kennzahl des Gruppen-Overlays (1 Zeile je ~5 s)
                }
            }
        }
        // V443.38: Gruppen-Phasen-Overlay des GW-Dashboards — Gizmo-Rebuild NUR bei Toggle/Tab-Wechsel oder
        // Phasenwechsel eines Mitglieds (Signatur-Vergleich, jeden Frame billig; s. UISystem.GwDashboardBindings.cs).
        UpdateGwDashboardOverlay();

        // V420.33: Timer-Binding jede Sekunde (unabhängig von Stats)
        // V426.113: Sim-Frame-basierter Counter (FPS-unabhaengig)
        if (m_MainPanelState != MainPanelState.Hidden && m_PhaseTimerBinding != null)
        {
            uint timerSimFrame = m_SimulationSystem.frameIndex;
            if (timerSimFrame != m_LastTimerSimFrame)
            {
                m_LastTimerSimFrame = timerSimFrame;
                m_TimerUpdateCounter++;
                if (m_TimerUpdateCounter >= TIMER_UPDATE_INTERVAL)
                {
                    m_TimerUpdateCounter = 0;
                    m_PhaseTimerBinding.Update();
                }
            }
        }

        // V382: Update transit bindings (GetterValueBindings auto-update)
        UpdateTransitBindings();

#if TCZ_ENABLED
        // V340: Update MobilityHub Panel Binding (für Selection-Updates)
        if (m_MobilityHubPanelBinding != null)
        {
            m_MobilityHubPanelBinding.Update();
        }
#endif

        // V443.39 (B-2): Erzwungener IO-Refresh (Tab geoeffnet / Label geaendert / Getter ausserhalb OnUpdate
        // angefragt) laeuft HIER, weil der Aufbau Sim-geschriebene Komponenten ueber Lookups liest und dafuer
        // CompleteDependency() im OnUpdate-Kontext braucht (s. UISystem.IntersectionOverviewBindings.cs).
        // Bewusst VOR dem Sim-Frame-Gate: funktioniert auch bei Pause (V426.92-Vertrag).
        RunPendingIntersectionOverviewRefresh();

        // V426.56: IO-Refresh nur wenn Simulation läuft (frameIndex rückt vor)
        // Bei Pause: Counter eingefroren, kein unnötiger Refresh mit identischen Daten
        uint currentSimFrame = m_SimulationSystem.frameIndex;
        if (currentSimFrame != m_LastSimFrameIndex)
        {
            m_LastSimFrameIndex = currentSimFrame;
            m_IntersectionOverviewCounter++;
            if (m_IntersectionOverviewCounter >= 300)
            {
                m_IntersectionOverviewCounter = 0;
                RefreshIntersectionOverviewBinding(); // V443.39 (B-2): Build-Fenster oeffnen (Getter baut sonst nicht)
            }
        }

        // V400.43: Update Depot Zone Bindings (Drawing State + Zone Count)
        UpdateDepotZoneBindings();
    }
    
    public void ScheduleDelayedRedraw(float delaySeconds = 0.5f)
    {
        m_PendingRedrawTime = UnityEngine.Time.time + delaySeconds;
    }

    protected override void OnDestroy()
    {
        // V396 H2: Unsubscribe from all events (prevents delegate leaks)
        if (GameManager.instance?.localizationManager != null)
        {
            GameManager.instance.localizationManager.onActiveDictionaryChanged -= UpdateLocale;
        }

        // Unsubscribe keybindings — V443.31: alle 8 Hotkeys, Formel-Quelle UISystem.KeyBindings.cs
        TeardownKeyBindings();

        ClearEdgeInfo();

        // V449.0 (Audit B-1): base.OnDestroy() fehlte — als EINZIGES TTE-System. UISystemBase.OnDestroy (Decomp
        // Game.UI/UISystemBase.cs:30-37) entfernt jedes per AddBinding registrierte Binding aus
        // GameManager.instance.userInterface.bindings und ruft GameSystemBase.OnDestroy (GameSystemBase.cs:46-58:
        // onWorldReady/onGamePreload/onGameLoadingComplete/LoadGameSystem/focusChanged deregistrieren). Ohne den
        // Aufruf blieben alle TTE-Bindings und fuenf Event-Handler auf dem zerstoerten System stehen — genau die
        // Delegate-Leak-Klasse, die V396 H2 oben adressieren wollte. Muster: alle anderen OnDestroy im Projekt
        // (zuletzt als Eigenes, s. FlowRiversSystem "deregistriert GameManager-Events — nicht weglassen").
        base.OnDestroy();
    }

    private int m_PostLoadRefreshCounter = 0;
    private const int POST_LOAD_REFRESH_FRAMES = 60; // Refresh binding after 60 frames (~1 second)

    /// <summary>
    /// V442.85: Reset BEFORE deserialization (Zessons-Befund [5], Cross-Save-Haertung).
    /// OnGameLoadingComplete alone left a window between world teardown/deserialization
    /// and the reset in which m_SelectedEntity and the m_CustomTrafficLights cache still
    /// carried the PREVIOUS save's state — save COPIES can reproduce entity ids, so any
    /// UpdateEntity call in that window could materialize old-save data (incl. an active
    /// DynPhase mode) onto the freshly loaded world. Closing the window here makes the
    /// order irrelevant. Fields only — no panel/tool calls during preload.
    /// </summary>
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        m_SelectedEntity = Entity.Null;
        m_CustomTrafficLights = new CustomTrafficLights(CustomTrafficLights.Patterns.Vanilla);
        // V444.6: Traffic Rules Panel-Visibility reset (Audit D4-1: React-Cleanup
        // ist beim Ladevorgang nicht garantiert, periodischer Push lief sonst weiter).
        m_TrafficRulesPanelVisible = false;
        m_TrafficRulesLiveCounter = 0;
    }

    protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        // V400.78: Reset Main Panel State — "selbstheilend" bei jedem Load
        // WICHTIG: Nur im Game-Mode! Bei MainMenu (Purpose=Cleanup) NICHT resetten.
        if (mode == GameMode.Game)
        {
            SetMainPanelState(MainPanelState.Hidden);
            Mod.LogDebug("[UISystem] V400.78: Main panel reset for game load");

            // V442.85: Load-Inventar (Zessons-Befund [5], Beweis-Messung) — genau EINE
            // Zeile pro Load: Wie viele Kreuzungen kommen mit aktiver Selbstjustierung
            // AUS DER SAVE-DATEI? n>0 direkt nach Load = der Zustand steht im Save;
            // n==0 und spaeter trotzdem aktiv = er entsteht zur LAUFZEIT (Leak). Damit
            // ist das Cross-Save-Szenario in einer Logzeile diagnostizierbar.
            try
            {
                // V446.0 (Audit K4): die bereits gecachte CTL-Query (GetOrCreateTrafficLightsQuery, identische Signatur)
                // statt eines zweiten GetEntityQuery-Aufrufs je Load.
                var dynQuery = GetOrCreateTrafficLightsQuery();
                using (var ctlArray = dynQuery.ToComponentDataArray<CustomTrafficLights>(Allocator.Temp))
                {
                    int dynActive = 0;
                    for (int i = 0; i < ctlArray.Length; i++)
                    {
                        if (ctlArray[i].m_DynamicPhaseMode > 0) dynActive++;
                    }
                    Mod.LogInfo($"[DynPhase] Load-Inventar: {dynActive}/{ctlArray.Length} TTE-Kreuzungen mit aktiver Selbstjustierung im geladenen Spielstand");
                }
            }
            catch (System.Exception e)
            {
                Mod.LogError($"[UISystem] V442.85: Load-Inventar failed: {e.Message}");
            }
        }

        // V400.77: Reset UI states to match freshly loaded frontend
        // Diese States müssen IMMER resettet werden (auch bei MainMenu)
        m_IsDepotZonesPanelOpen = false;
        m_IsZonesTabActive = false;
        m_ShowNotificationUnsaved = false;
        // V449.0 (Audit B-2): Depot-Zonen-Aenderungserkennung neu ankern. UpdateDepotZoneBindings refresht die
        // Zonen-Liste nur, wenn sich Zonen- ODER Depot-Anzahl gegenueber dem letzten Tick aendert — nach einem
        // Load mit denselben Zahlen (Save-Kopie, zweite Stadt mit gleicher Depot-Zahl) blieb die gepushte Liste
        // (Entities/Namen des ALTEN Saves) bis zur naechsten Zahl-Aenderung oder bis zum Panel-Open-Throttle
        // stehen. -1 ist kein gueltiger Count (DOKTRIN F-4) => der naechste Throttle-Tick refresht sicher.
        m_LastKnownZoneCount = -1;
        m_LastKnownDepotCount = -1;
        // V441.11: m_IsFlowRiversPanelOpen-Reset entfernt (Feld war toter Code, s. UISystem.FlowRiversBindings.cs-Kopf)
        m_FlowRiversStateBinding?.Update(); // V427.1: Frontend-State nach Load synchronisieren (event-getrieben, N24)
        // V443.38: GW-Dashboard-Overlay-State — das Panel schliesst beim Load (gameLoadedCounter), die
        // Mitgliederliste traegt Entities des alten Saves. Flag + Cache hart zuruecksetzen, Binding pushen.
        m_GreenWaveDashboardActive = false;
        m_GwOverlayMembers.Clear();
        m_GwOverlayGroupId = 0;
        m_GwOverlayDrawn = false;
        m_GwOverlayPhaseSig = int.MinValue;
        // V443.38 Perf: Geometrie-Cache hart zuruecksetzen (alte Save-Positionen duerfen nie replayed werden)
        m_GwCachedRings.Clear();
        m_GwCachedLanes.Clear();
        m_GwCacheDirty = true;
        m_GwCacheSelectedEntity = Entity.Null;
        m_GwDashboardStateBinding?.Update();

        // V443.39 (B-6 perf): Gizmo-Signatur invalidieren — alter Zustand nach Load ungueltig
        m_LastGizmoSignature = int.MinValue;

        // V402.3.1 MOD-H1: Reset selected entity — alte Entity existiert nicht mehr nach Load
        m_SelectedEntity = Entity.Null;

        // V426.02: Increment session counter — signals frontend to clear per-intersection preferences
        m_SessionCounter++;

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] V400.77: UI states reset (Mode={mode})"); // V426.115: Guards gegen String-Interpolation GC-Druck

        // Reset sync groups for new savegame - this will reload groups for the current city
        if (m_SyncGroupSystem != null)
        {
            m_SyncGroupSystem.ResetForNewGame();
        }
        
        // V150: TrafficFlowHistory now uses ISerializable with proper schema versioning
        // No need to clear - data persists correctly across save/load
        
        m_MainPanelBinding.Update();
        m_CityConfigurationBinding.Update();

        // V418.60: Reset Transit caches — alte Farben/Daten invalidieren
        ResetTransitCaches();

        // V421.02: Reset EdgeInfo cache — Entity-Keys werden ungültig nach Load
        // WICHTIG: ClearEdgeInfo() disposed NativeArrays korrekt vor Clear!
        ClearEdgeInfo();
        Mod.LogDebug("[UISystem] V421.02: EdgeInfo cache cleared for savegame hot reload");

        // V426.08: Reset Intersection Overview caches
        ResetIntersectionOverviewCaches();

        // V421.02: Reset UIBindings caches (History, EMA stats)
        ResetUIBindingsCaches();

        // V426.108 (CLIP-1): Clear phase clipboard — entity refs from previous save are stale
        m_PhaseClipboard?.Clear();
        m_ClipboardCountBinding?.Update(0); // V457.0.1: Badge nach Load zuruecksetzen (Clipboard war leer, UI zeigte alten Stand)

        // V401.76: Notify frontend about game load
        // Frontend reagiert auf Counter-Aenderung und schliesst alle Panels
        m_GameLoadedCounter++;
        m_GameLoadedCounterBinding?.Update();
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] V401.76: Game loaded, counter={m_GameLoadedCounter}"); // V426.115
        ResetPanelCommand(); // V443.31: wartendes Hotkey-Kommando verwerfen (s. UISystem.KeyBindings.cs)

        // Start counter to refresh bindings after SyncGroupSystem has loaded
        m_PostLoadRefreshCounter = POST_LOAD_REFRESH_FRAMES;
        Mod.LogDebug("[UISystem] Game loading complete, starting post-load refresh counter");
    }

    /// <summary>
    /// V443.44: Die Panel-States, die das Kreuzungs-Gizmo tragen — Main (TrafficPanel) und CustomPhase
    /// (Legacy-Editor). Formel-Quelle fuer die beiden zyklischen Gizmo-Aufrufer (SimulationUpdate und
    /// ModificationUpdateSystem); die ereignisgetriebenen RedrawGizmo-Aufrufer laufen ohnehin nur dort.
    /// </summary>
    internal bool IsGizmoPanelState => m_MainPanelState == MainPanelState.Main || m_MainPanelState == MainPanelState.CustomPhase;

    public void SimulationUpdate()
    {
        // V443.45: Post-Load-Refresh hierher verschoben → s. OnUpdate (laeuft unabhaengig von Selektion)

        if (m_MainPanelState == MainPanelState.CustomPhase)
        {
            // V443.41: jeden 2. Aufruf auslassen (s. Feld-Kommentar m_CustomPhasePanelUpdateCounter)
            if ((m_CustomPhasePanelUpdateCounter++ & 1) == 0)
            {
                m_MainPanelBinding.Update();
            }
        }
        // V443.44 (Risiko-Audit): Gizmo NUR in den Gizmo-States. Bestand: m_SelectedEntity ueberlebte den
        // Wechsel nach FunctionSelection (X im TrafficPanel => CallSetMainPanelState(1)), SimulationUpdate
        // zeichnete dort das Gizmo der geparkten Kreuzung bei jedem Signaturwechsel (Phasenwechsel) neu,
        // und das Depot-Tool (ClearLineMesh, DepotZoneToolSystem) loeschte es wieder — Flackern ins
        // Zonen-Overlay. Die Wurzel (Selektion blieb stehen) ist in SetMainPanelState(FunctionSelection)
        // behoben; dieses Gate ist der Waechter fuer die uebrigen States (Empty/IntersectionMonitor) und
        // kuenftige Pfade. Post-Load-Refresh und CustomPhase-Binding oben laufen bewusst weiterhin.
        if (!IsGizmoPanelState)
        {
            return;
        }
        // V443.39 (B-6 perf): Signatur-Gate — SimulationUpdate feuert 4x pro 64 Sim-Frames
        // (UpdateFrame-Bucket mit interval=4, buckets=16). Zwischen den 4 aufeinanderfolgenden
        // Aufrufen aendert sich das Gizmo NICHT (gleiche Phase, gleiche Selektion, gleicher
        // Overlay-State). Signatur erfasst alle Gizmo-bestimmenden Zustaende mit je einem ECS-Lookup;
        // Signatur-Match → Skip spart ClearLineMesh + SubLane-Schleife + AddBezier + BuildLineMesh.
        // Event-getriebene Aufrufe (Editing-Klick, Paste, ModificationUpdate, Dashboard-Toggle)
        // rufen RedrawGizmo DIREKT — dort wird die Signatur am Ende automatisch nachgezogen.
        int gizmoSig = ComputeGizmoSignature();
        if (gizmoSig != m_LastGizmoSignature)
        {
            RedrawGizmo();
            // Signatur wird am Ende von RedrawGizmo gesetzt (auch fuer event-getriebene Aufrufe)
        }
    }

    /// <summary>
    /// V443.39 (B-6 perf): Leichtgewichtige Signatur ueber den Gizmo-bestimmenden Zustand.
    /// Kosten: 2 TryGetComponent + 4 HashCode.Combine = ~0.001ms.
    /// Aenderung der Signatur → Gizmo muss neu gezeichnet werden.
    /// </summary>
    private int ComputeGizmoSignature()
    {
        int sig = HashCode.Combine(
            m_SelectedEntity,
            m_ActiveEditingCustomPhaseIndexBinding?.value ?? -1,
            m_ActiveViewingCustomPhaseIndexBinding?.value ?? -1,
            m_DebugDisplayGroup
        );
        if (m_SelectedEntity != Entity.Null)
        {
            if (EntityManager.TryGetComponent<TrafficLights>(m_SelectedEntity, out var tl))
            {
                sig = HashCode.Combine(sig, tl.m_CurrentSignalGroup);
            }
            if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                sig = HashCode.Combine(sig, ctl.m_ManualSignalGroup);
            }
        }
        // GW-Dashboard-Overlay beeinflusst das Gizmo-Mesh (DrawGroupPhaseOverlay in RedrawGizmo).
        // m_GwCacheDirty MUSS in der Signatur sein: UpdateGwDashboardOverlay (OnUpdate) setzt es
        // auf true bei Phasenwechsel eines Mitglieds, aber m_GwOverlayPhaseSig wird erst INNERHALB
        // von RedrawGizmo aktualisiert — ohne Dirty-Flag wuerde SimulationUpdate den Wechsel nicht sehen.
        sig = HashCode.Combine(sig, m_GwOverlayPhaseSig, m_GwOverlayDrawn ? 1 : 0, m_GwCacheSelectedEntity, m_GwCacheDirty ? 1 : 0);
        // V443.42 (N-3 Audit): Sentinel-Guard — HashCode.Combine KANN int.MinValue liefern (2^-32).
        // Ohne Guard waere die Signatur gleich dem Sentinel → SimulationUpdate rebuildet JEDEN Aufruf
        // (Zustand vor V443.39, nur Perf, kein Crash). Gleicher Guard wie ComputeGwOverlaySignature.
        if (sig == int.MinValue) sig++;
        return sig;
    }

    public void SetMainPanelState(MainPanelState state)
    {
        // V425.05: Panel-State-Wechsel triggert keine Re-Init — nur UI-State ändert sich
        UpdateEntity(addUpdated: false);
        m_MainPanelState = state;
        m_MainPanelBinding.Update();
        RedrawIcon();
        UpdateManualSignalGroup(0);
        if (m_MainPanelState != MainPanelState.CustomPhase)
        {
            UpdateActiveEditingCustomPhaseIndex(-1);
            UpdateActiveViewingCustomPhaseIndex(-1);
        }
        if (m_MainPanelState == MainPanelState.Hidden)
        {
            SaveSelectedEntity();
            m_ToolSystem.Disable();

            // V400.81: Depot Zone Cleanup mit korrekter Reihenfolge und Exception Safety
            // 1. Erst CancelZoneDrawing (setzt intern Enabled=true)
            // 2. Dann Enabled=false (überschreibt das true)
            // 3. Try-Finally garantiert Enabled=false auch bei Exception
            try
            {
                // V402.2.2: Auch Pending-State abbrechen wenn Panel geschlossen wird
                if (m_DepotZoneToolSystem != null && m_DepotZoneToolSystem.IsDrawingZone)
                {
                    m_DepotZoneToolSystem.CancelZoneDrawing();
                }
            }
            finally
            {
                // IMMER ausführen, auch bei Exception
                if (m_DepotZoneOverlaySystem != null)
                {
                    m_DepotZoneOverlaySystem.Enabled = false;
                }
            }
        }
        else if (m_MainPanelState == MainPanelState.FunctionSelection)
        {
            m_ToolSystem.Disable();
            // V443.44 (Risiko-Audit, Nebenfund): Selektion FREIGEBEN — wie im Hidden-Pfad (SaveSelectedEntity),
            // nur ohne dessen ChangeSelectedEntity(Null), das ausserhalb von Hidden auf Empty umschaltet
            // (dort: `else if (m_MainPanelState != MainPanelState.Hidden) SetMainPanelState(Empty)`).
            // Bestand liess m_SelectedEntity stehen: X im TrafficPanel => FunctionSelection => "Ampeln
            // bearbeiten" (Empty) => Klick auf DIESELBE Kreuzung war ein No-op (ChangeSelectedEntity
            // `entity != m_SelectedEntity`), Klick auf eine ANDERE setzte nur m_ShowNotificationUnsaved, das
            // der Empty-State gar nicht rendert (Notification-Item nur im Main-Zweig von GetMainPanel) — die
            // Kreuzungsauswahl war bis ESC/Hidden tot. Gespeichert ist die Kreuzung bereits (UpdateEntity und
            // UpdateManualSignalGroup(0) oben, identisch zum Hidden-Pfad); ClearLineMesh + Signatur folgen unten.
            if (m_SelectedEntity != Entity.Null)
            {
                m_SelectedEntity = Entity.Null;
                m_ShowNotificationUnsaved = false;
                ClearEdgeInfo();
            }
        }
        else if (m_MainPanelState == MainPanelState.Empty)
        {
            m_ToolSystem.Enable();
        }
        else if (m_MainPanelState == MainPanelState.IntersectionMonitor)
        {
            m_ToolSystem.Disable();
        }
        else
        {
            // V403.5: Nicht suspenden wenn Zone Editing aktiv!
            if (m_DepotZoneToolSystem == null || !m_DepotZoneToolSystem.IsEditingZone)
            {
                m_ToolSystem.Suspend();
            }
        }
        m_ModificationUpdateSystem.Enabled = m_MainPanelState != MainPanelState.Hidden;
        m_SimulationUpdateSystem.Enabled = m_MainPanelState != MainPanelState.Hidden;
        // V403.5: Nicht löschen wenn Zone Drawing ODER Editing aktiv!
        if (m_DepotZoneToolSystem == null ||
            (!m_DepotZoneToolSystem.IsDrawingZone && !m_DepotZoneToolSystem.IsEditingZone))
        {
            m_RenderSystem.ClearLineMesh();
            // V443.42 (H-1 Audit-Fix): Signatur invalidieren — ClearLineMesh entfernt das Mesh
            // sofort (GPU-wirksam), aber ohne Signatur-Reset wuerde SimulationUpdate bei
            // Re-Selektion derselben Kreuzung den identischen Hash sehen und den Redraw skippen
            // → Gizmo bleibt leer. Zwei-Deckel-Klasse: B-6 Signatur-Gate (V443.39) deckte
            // diesen Fall auf, vorher verdeckte der unbedingte Redraw alle ≤16 Frames ihn.
            m_LastGizmoSignature = int.MinValue;
        }
    }

    // V426.02: Increments on each game load — signals frontend to clear per-intersection preferences
    public static int m_SessionCounter { get; private set; } = 0;

    public static string GetLocaleCode()
    {
        string locale = Utils.LocalisationUtils.GetAutoLocale(GameManager.instance.localizationManager.activeLocaleId, CultureInfo.CurrentCulture.Name);
        if (Mod.m_Settings != null && Mod.m_Settings.m_Locale != "auto")
        {
            locale = Mod.m_Settings.m_Locale;
        }
        return locale;
    }

    public static void UpdateLocale()
    {
        LocalisationUtils localisationsHelper = new LocalisationUtils(GetLocaleCode());
        localisationsHelper.AddToDictionary(GameManager.instance.localizationManager.activeDictionary);
        localisationsHelper.UpdateActiveDictionary();

        if (m_LocaleBinding != null)
        {
            m_LocaleBinding.Update();
        }
    }

    // V443.27 (E3-Fix): Managed Track-Overlap-Check fuer Overlay und UIBindings.
    // Prueft ob eine Ped-Lane eine LaneOverlap mit einer TrackLane hat.
    // Formelquelle = NodeUtils.HasTrackOverlapInline (gleiche Semantik, managed Kontext).
    private bool HasTrackOverlapManaged(Entity subLaneEntity)
    {
        if (!EntityManager.HasBuffer<Game.Net.LaneOverlap>(subLaneEntity)) return false;
        var overlaps = EntityManager.GetBuffer<Game.Net.LaneOverlap>(subLaneEntity, true);
        for (int i = 0; i < overlaps.Length; i++)
        {
            if (EntityManager.HasComponent<Game.Net.TrackLane>(overlaps[i].m_Other)) return true;
        }
        return false;
    }

    public void UpdateEdgeInfo(Entity node)
    {
        if (node == Entity.Null)
        {
            return;
        }
        if (m_EdgeInfoDictionary.ContainsKey(node))
        {
            // V426.102 (D1): NodeUtils.Dispose(NativeArray) gibt nur die inneren m_SubLaneInfoList frei,
            // NICHT das äußere Array (bewusst — der Overload war für .AsArray()-Views gedacht). Da wir jetzt
            // ein EIGENES (owned) Array speichern, den äußeren Buffer hier explizit freigeben.
            NodeUtils.Dispose(m_EdgeInfoDictionary[node]);
            m_EdgeInfoDictionary[node].Dispose();
        }
        // V426.102 (D1): Leak-Fix. GetEdgeInfoList liefert eine NativeList<EdgeInfo>(Persistent); .AsArray() war
        // nur eine View (Allocator.None) → der Listen-Buffer wurde NIE freigegeben (Persistent-Leak pro Re-Init,
        // erhöht den Druck auf den Save-Allokator). Stattdessen in ein eigenes NativeArray(Persistent) kopieren
        // (Muster wie NodeUtils.cs:197) und die QUELL-Liste freigeben — aber NUR ihren äußeren Container via
        // NativeList.Dispose(), NICHT NodeUtils.Dispose(list): die inneren m_SubLaneInfoList-Handles teilt sich
        // die Kopie; sie werden erst beim Dispose des Dict-Eintrags (oben/ClearEdgeInfo) freigegeben.
        var edgeInfoList = NodeUtils.GetEdgeInfoList(Allocator.Persistent, node, this);
        // V443.47 (N8): Die Testrunden-Diagnosen V443.37 (CW-DIAG je Edge) und V443.46 (LogSubLaneDiag, Vollbild
        // der Node) sind hier ersatzlos zurueckgebaut — sie feuerten bei JEDER Selektion. Produktives Logging
        // stand in diesem Block nicht.
        m_EdgeInfoDictionary[node] = new NativeArray<NodeUtils.EdgeInfo>(edgeInfoList.AsArray(), Allocator.Persistent);
        edgeInfoList.Dispose();
        m_EdgeInfoBinding.Update();
        m_MainPanelBinding.Update();
    }

    public void ClearEdgeInfo()
    {
        foreach (var kV in m_EdgeInfoDictionary)
        {
            // V426.102 (D1): erst die inneren m_SubLaneInfoList freigeben, dann das eigene äußere NativeArray.
            NodeUtils.Dispose(kV.Value);
            kV.Value.Dispose();
        }
        m_EdgeInfoDictionary.Clear();
    }

    public void SaveSelectedEntity()
    {
        // V425.05: Keine redundante Re-Init beim Deselektieren — re-init passiert bereits bei jeder echten Änderung
        UpdateEntity(addUpdated: false);
        ChangeSelectedEntity(Entity.Null);
        m_MainPanelBinding.Update();
    }

    public void UpdateEntity(bool keepTimer = true, bool addUpdated = true)
    {
        if (m_SelectedEntity != Entity.Null)
        {
            // V402.3.1 RS-C1: Guard gegen geloeschte Entity
            if (!EntityManager.Exists(m_SelectedEntity))
            {
                m_SelectedEntity = Entity.Null;
                return;
            }

            if (!EntityManager.HasComponent<CustomTrafficLights>(m_SelectedEntity))
            {
                EntityManager.AddComponentData(m_SelectedEntity, m_CustomTrafficLights);
            }
            else
            {
                // V426.85 (Audit B-4): Sync-MITGLIEDSCHAFTS-Felder IMMER frisch vom Entity übernehmen,
                // statt den (potenziell stale) UI-Cache zurückzuschreiben. Sonst reanimiert ein
                // Phasen-/Pattern-Edit nach "Aus Gruppe entfernen" die alte SyncGroupId
                // (Zombie-Membership), die im Savegame persistiert und von
                // MergeGroupsFromIntersections (V445.4: Name aktualisiert — die destruktive
                // ReconstructGroupsFromIntersections ist entfernt; der nicht-destruktive Merge ergaenzt
                // eine auf Kreuzungen referenzierte, im Buffer fehlende Id genauso) sogar gelöschte
                // Gruppen wiedererweckt. Diese
                // Felder setzen ausschließlich die Sync-Bindings (CallUpdateSyncSettings/
                // CallSetPhaseMode) — die schreiben direkt aufs Entity UND refreshen den Cache,
                // verlassen sich also NIE auf UpdateEntity. BEWUSST aus dem Cache bleiben:
                // m_SyncPhaseIndex (V443.13: immer 0/P1, Remaps entfernt) sowie Pattern/Pedestrian-Felder
                // (werden im Panel editiert); m_Timer wie bisher via keepTimer.
                var liveCtl = EntityManager.GetComponentData<CustomTrafficLights>(m_SelectedEntity);
                if (keepTimer)
                {
                    m_CustomTrafficLights.m_Timer = liveCtl.m_Timer;
                }
                m_CustomTrafficLights.SetSyncGroupId(liveCtl.m_SyncGroupId);
                m_CustomTrafficLights.SetUseSyncedCycle(liveCtl.m_UseSyncedCycle);
                m_CustomTrafficLights.SetCycleOffsetSeconds(liveCtl.m_CycleOffsetSeconds);
                m_CustomTrafficLights.SetUseSequentialPhases(liveCtl.m_UseSequentialPhases);
                m_CustomTrafficLights.CopySyncGroupDefinitionFrom(liveCtl); // eingebettete Gruppendaten (Name/BaseCycle/TimeWindows)
                // V426.90 (B1-1): m_AvoidSignalGroup ist ein reines Runtime-Feld (nicht serialisiert, nie
                // user-editiert) — das SyncGroupSystem schreibt es jeden Tick aufs Entity. Frisch lesen,
                // damit der stale Selektionszeit-Cache-Wert den aktuellen Sync-Stand nicht für ~1 Frame
                // überschreibt. m_ManualSignalGroup bleibt BEWUSST aus dem Cache: UpdateManualSignalGroup
                // setzt es via Cache + UpdateEntity(addUpdated:false) — fresh-read würde die manuelle
                // User-Phasenwahl zerstören.
                m_CustomTrafficLights.m_AvoidSignalGroup = liveCtl.m_AvoidSignalGroup;
                // V450.0 (Heisenbug-Audit, Stale-Cache-Klasse B1-1): m_PedestrianPhaseGroupMask ist SIM-EIGENTUM —
                // einzige Schreiber sind der Init-Job (PatchedTrafficLightInitializationSystem.Execute
                // SetPedestrianPhaseGroupMask(0) + PredefinedPatternsProcessor.AddExclusivePedestrianPhase; Vollgrep
                // V450.0), nie das Panel. Der Cache traegt den Wert vom Selektionszeitpunkt; nach einem Pattern-Wechsel
                // (Re-Init rechnet die Maske neu in den Chunk, der Cache bleibt stehen) schrieb jedes
                // addUpdated:false-UpdateEntity (UpdateManualSignalGroup, Panel schliessen via SaveSelectedEntity/
                // SetMainPanelState) die ALTE Maske zurueck — ohne Re-Init stand sie bis zum naechsten Strassenbau
                // oder Load, und der Vanilla-Pfad (PatchedTrafficLightSystem, Ongoing-Zweig) verlor den Fussgaenger-
                // Multiplikator fuer die Ped-Phase (ExclusivePedestrian). Frisch lesen wie avoid; bit-identisch,
                // wenn Cache und Chunk uebereinstimmen.
                m_CustomTrafficLights.SetPedestrianPhaseGroupMask(liveCtl.m_PedestrianPhaseGroupMask);
                // V442.79: DynPhase-Runtime-Felder IMMER frisch vom Entity (B1-1/B-4-Muster).
                // Die Simulation besitzt Fensterzaehler/Round (schreibt jeden Tick);
                // der Setter (CallSetDynamicPhaseMode) schreibt direkt aufs Entity + refresht
                // den Cache und verlaesst sich nie auf UpdateEntity. Ohne Fresh-Read spulte
                // jeder Panel-Edit (Slider, Phasen-Option, ...) das Messfenster auf den
                // Selektionszeitpunkt zurueck, waehrend die Demand-Akkus im Phasen-Buffer
                // weiterliefen -> Fenster-Desync, verfaelschte Mittelwerte (V422.30-Klasse).
                m_CustomTrafficLights.CopyDynPhaseRuntimeFrom(liveCtl);
                EntityManager.SetComponentData<CustomTrafficLights>(m_SelectedEntity, m_CustomTrafficLights);
            }

            // V442.93: Both remove paths dissolve a dangling automation snapshot FIRST
            // (same reasoning as ToolSystem's right-click reset): removing the component
            // also removes m_DynamicPhaseMode, but the phase buffer survives — without a
            // restore it would keep neutralized 8/90/1.0 values plus the snapshot bit,
            // which a later takeover skips and a later restore revives over user edits.
            // Buffer op BEFORE RemoveComponent (structural change invalidates the handle);
            // restore is idempotent (bit-gated), harmless when no snapshot exists.
            // V442.96: Discard-Kopie in beiden Zweigen — die CTL-Komponente (und mit ihr
            // der Learned-Fingerprint) wird direkt danach entfernt; das Capture der
            // Restore-Signatur laeuft hier bewusst ins Leere.
            if (!EntityManager.HasComponent<Game.Net.TrafficLights>(m_SelectedEntity))
            {
                if (EntityManager.TryGetBuffer(m_SelectedEntity, false, out DynamicBuffer<CustomPhaseData> orphanPhases))
                {
                    var discardCtl = EntityManager.GetComponentData<CustomTrafficLights>(m_SelectedEntity);
                    TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestorePhases(ref discardCtl, orphanPhases);
                }
                EntityManager.RemoveComponent<CustomTrafficLights>(m_SelectedEntity);
            }
            else if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.ModDefault)
            {
                if (EntityManager.TryGetBuffer(m_SelectedEntity, false, out DynamicBuffer<CustomPhaseData> orphanPhases))
                {
                    var discardCtl = EntityManager.GetComponentData<CustomTrafficLights>(m_SelectedEntity);
                    TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestorePhases(ref discardCtl, orphanPhases);
                }
                EntityManager.RemoveComponent<CustomTrafficLights>(m_SelectedEntity);
            }

            if (addUpdated)
            {
                EntityManager.AddComponentData(m_SelectedEntity, default(Updated));
                // V450.1 (F-05-Vorbedingung): die naechsten zwei Frame-Deltas als Rebuild-Frames loggen (s. m_HitchFrameStamp).
                if (Mod.IsDebugLoggingEnabled)
                {
                    m_HitchPendingFrames = 2;
                }
            }
        }
    }

    public void ChangeSelectedEntity(Entity entity)
    {
        UpdateManualSignalGroup(0);

        if (entity != m_SelectedEntity && entity != Entity.Null && m_SelectedEntity != Entity.Null)
        {
            m_ShowNotificationUnsaved = true;
            m_MainPanelBinding.Update();
            return;
        }

        if (entity != m_SelectedEntity)
        {
            m_ShowNotificationUnsaved = false;
            // V403.5: Nicht löschen wenn Zone Drawing ODER Editing aktiv!
            if (m_DepotZoneToolSystem == null ||
                (!m_DepotZoneToolSystem.IsDrawingZone && !m_DepotZoneToolSystem.IsEditingZone))
            {
                m_RenderSystem.ClearLineMesh();
                m_LastGizmoSignature = int.MinValue; // V443.42 (H-1): s. SetMainPanelState
            }
            ClearEdgeInfo();

            if (!entity.Equals(Entity.Null))
            {
                UpdateEdgeInfo(entity);
                SetMainPanelState(MainPanelState.Main);

                if (EntityManager.HasComponent<CustomTrafficLights>(entity))
                {
                    m_CustomTrafficLights = EntityManager.GetComponentData<CustomTrafficLights>(entity);
                }
                else
                {
                    m_CustomTrafficLights = new CustomTrafficLights(CustomTrafficLights.Patterns.Vanilla);
                }
            }
            else if (m_MainPanelState != MainPanelState.Hidden)
            {
                SetMainPanelState(MainPanelState.Empty);
            }

            m_SelectedEntity = entity;

            // V443.56: Binding + Gizmo SOFORT nach Selektion. Ohne den Vanilla-Apply
            // (GetAllowApply V443.56) fehlt Updated → ModificationUpdateSystem sieht nichts →
            // Panel-Daten + Gizmo kaemen erst im naechsten SimulationUpdate-Bucket (bis zu 2-3s).
            // (a) m_MainPanelBinding: SetMainPanelState (oben) pusht mit m_SelectedEntity = Null
            //     (alter Wert) → Frontend bekommt leeren JSON. Hier nochmal mit der ECHTEN Entity.
            // (b) RedrawGizmo: zeichnet die farbigen Lanes auf der Karte. Ohne Updated kein
            //     ModificationUpdate-Trigger → Gizmo erst nach ~1s. Hier sofort.
            if (entity != Entity.Null)
            {
                m_MainPanelBinding.Update();
                if (IsGizmoPanelState)
                {
                    RedrawGizmo();
                }
            }
        }
    }
}
