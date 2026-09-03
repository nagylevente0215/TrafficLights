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
using Game.Rendering;
using Game.SceneFlow;
using Game.Simulation;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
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

        // V443.18: Panel-Transparenz Binding (Settings → Frontend)
        m_PanelTransparencyBinding = new GetterValueBinding<int>("C2VM.TLE", "tle.panelTransparency",
            () => Mod.m_Settings?.m_PanelTransparencyOption ?? 0);
        AddBinding(m_PanelTransparencyBinding);

        SetupKeyBindings();
        UpdateLocale();

        GameManager.instance.localizationManager.onActiveDictionaryChanged += UpdateLocale;
    }

    protected override void OnUpdate()
    {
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
                }
            }
        }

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
                m_IntersectionOverviewBinding.Update();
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
                var dynQuery = GetEntityQuery(ComponentType.ReadOnly<CustomTrafficLights>());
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
        // V441.11: m_IsFlowRiversPanelOpen-Reset entfernt (Feld war toter Code, s. UISystem.FlowRiversBindings.cs-Kopf)
        m_FlowRiversStateBinding?.Update(); // V427.1: Frontend-State nach Load synchronisieren (event-getrieben, N24)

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

    public void SimulationUpdate()
    {
        // Post-load refresh: Update binding after SyncGroupSystem has had time to load groups
        if (m_PostLoadRefreshCounter > 0)
        {
            m_PostLoadRefreshCounter--;
            if (m_PostLoadRefreshCounter == 0)
            {
                m_MainPanelBinding.Update();
                Mod.LogDebug("[UISystem] Post-load refresh: Updated MainPanelBinding for sync groups");
            }
        }
        
        if (m_MainPanelState == MainPanelState.CustomPhase)
        {
            m_MainPanelBinding.Update();
        }
        RedrawGizmo();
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
        // V443.23 DIAG ENTFERNT (V443.24): E2 bestaetigt und gefixt (Middle-Anker-Stufe).
        // Bei Bedarf reaktivierbar — managed Kontext, kein Burst-Kontakt.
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
                // ReconstructGroupsFromIntersections sogar gelöschte Gruppen wiedererweckt. Diese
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
        }
    }
}
