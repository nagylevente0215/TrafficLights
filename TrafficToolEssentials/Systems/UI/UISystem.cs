using System.Collections.Generic;
using System.Globalization;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using C2VM.TrafficToolEssentials.Systems.Update;
using C2VM.TrafficToolEssentials.Utils;
using Colossal.UI.Binding;
using Game;
using Game.Common;
using Game.Rendering;
using Game.SceneFlow;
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
    private const int DASHBOARD_UPDATE_INTERVAL = 30; // V422.22: 120→30 (~4x per second at 60fps, flüssigeres Dashboard)

    // V420.33: Timer-Update jede Sekunde (schnell für Sekunden-Anzeige)
    private int m_TimerUpdateCounter = 0;
    private const int TIMER_UPDATE_INTERVAL = 60; // Update every 60 frames (~1x per second at 60fps)
    public bool m_GreenWaveDashboardActive { get; set; } = false;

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
        // V420.33: Stats every ~4 seconds
        if (m_MainPanelState != MainPanelState.Hidden && m_MainPanelBinding != null)
        {
            m_DashboardUpdateCounter++;
            if (m_DashboardUpdateCounter >= DASHBOARD_UPDATE_INTERVAL)
            {
                m_DashboardUpdateCounter = 0;
                m_MainPanelBinding.Update();
            }
        }

        // V420.33: Timer-Binding jede Sekunde (unabhängig von Stats)
        if (m_MainPanelState != MainPanelState.Hidden && m_PhaseTimerBinding != null)
        {
            m_TimerUpdateCounter++;
            if (m_TimerUpdateCounter >= TIMER_UPDATE_INTERVAL)
            {
                m_TimerUpdateCounter = 0;
                m_PhaseTimerBinding.Update();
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

        // Unsubscribe keybindings
        if (m_MainPanelToggleKeyboardBinding != null)
        {
            m_MainPanelToggleKeyboardBinding.onInteraction -= MainPanelToggle;
        }
        if (m_IntersectionToolKeyboardBinding != null)
        {
            m_IntersectionToolKeyboardBinding.onInteraction -= IntersectionToolToggle;
        }

        ClearEdgeInfo();
    }

    private int m_PostLoadRefreshCounter = 0;
    private const int POST_LOAD_REFRESH_FRAMES = 60; // Refresh binding after 60 frames (~1 second)
    
    protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        // V400.78: Reset Main Panel State — "selbstheilend" bei jedem Load
        // WICHTIG: Nur im Game-Mode! Bei MainMenu (Purpose=Cleanup) NICHT resetten.
        if (mode == GameMode.Game)
        {
            SetMainPanelState(MainPanelState.Hidden);
            Mod.LogDebug("[UISystem] V400.78: Main panel reset for game load");
        }

        // V400.77: Reset UI states to match freshly loaded frontend
        // Diese States müssen IMMER resettet werden (auch bei MainMenu)
        m_IsDepotZonesPanelOpen = false;
        m_IsZonesTabActive = false;
        m_ShowNotificationUnsaved = false;

        // V402.3.1 MOD-H1: Reset selected entity — alte Entity existiert nicht mehr nach Load
        m_SelectedEntity = Entity.Null;

        Mod.LogDebug($"[UISystem] V400.77: UI states reset (Mode={mode})");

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

        // V421.02: Reset UIBindings caches (History, EMA stats)
        ResetUIBindingsCaches();

        // V401.76: Notify frontend about game load
        // Frontend reagiert auf Counter-Aenderung und schliesst alle Panels
        m_GameLoadedCounter++;
        m_GameLoadedCounterBinding?.Update();
        Mod.LogDebug($"[UISystem] V401.76: Game loaded, counter={m_GameLoadedCounter}");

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
        UpdateEntity();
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

    public void UpdateEdgeInfo(Entity node)
    {
        if (node == Entity.Null)
        {
            return;
        }
        if (m_EdgeInfoDictionary.ContainsKey(node))
        {
            NodeUtils.Dispose(m_EdgeInfoDictionary[node]);
        }
        m_EdgeInfoDictionary[node] = NodeUtils.GetEdgeInfoList(Allocator.Persistent, node, this).AsArray();
        m_EdgeInfoBinding.Update();
        m_MainPanelBinding.Update();
    }

    public void ClearEdgeInfo()
    {
        foreach (var kV in m_EdgeInfoDictionary)
        {
            NodeUtils.Dispose(kV.Value);
        }
        m_EdgeInfoDictionary.Clear();
    }

    public void SaveSelectedEntity()
    {
        UpdateEntity();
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
                if (keepTimer)
                {
                    var customTrafficLights = EntityManager.GetComponentData<CustomTrafficLights>(m_SelectedEntity);
                    m_CustomTrafficLights.m_Timer = customTrafficLights.m_Timer;
                }
                EntityManager.SetComponentData<CustomTrafficLights>(m_SelectedEntity, m_CustomTrafficLights);
            }

            if (!EntityManager.HasComponent<Game.Net.TrafficLights>(m_SelectedEntity))
            {
                EntityManager.RemoveComponent<CustomTrafficLights>(m_SelectedEntity);
            }
            else if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.ModDefault)
            {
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
