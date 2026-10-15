using System;
using System.Collections.Generic;
using Unity.Entities;
using Unity.Collections;
using Unity.Mathematics;
using Game;
using Game.Common;
using Game.Routes;
using Game.UI;
using Game.Vehicles;
using Game.Citizens;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Burst;
// V418.88: Colossal.Serialization.Entities used via fully-qualified names (Purpose conflicts with Game.Citizens.Purpose)
using Unity.Jobs;
using System.Threading; // V400.19: Fuer Thread.MemoryBarrier()
using C2VM.TrafficToolEssentials.Components;

namespace C2VM.TrafficToolEssentials.Systems.Transit
{
    /// <summary>
    /// V400.2: Burst-compiled job for collecting transit line data.
    /// Runs on worker threads, collects only numeric data.
    /// </summary>
    [BurstCompile]
    public struct CollectTransitDataJob : IJobParallelFor
    {
        // Input: Line entities to process
        [ReadOnly] public NativeArray<Entity> LineEntities;

        // Lookups (read-only)
        [ReadOnly] public ComponentLookup<Game.Routes.TransportLine> TransportLineLookup;
        [ReadOnly] public ComponentLookup<Game.Routes.Color> ColorLookup;
        [ReadOnly] public ComponentLookup<Game.Routes.RouteNumber> RouteNumberLookup;
        [ReadOnly] public ComponentLookup<Game.Routes.Connected> ConnectedLookup;
        [ReadOnly] public ComponentLookup<Game.Routes.WaitingPassengers> WaitingLookup;
        [ReadOnly] public ComponentLookup<Game.Prefabs.PrefabRef> PrefabRefLookup;
        [ReadOnly] public ComponentLookup<Game.Prefabs.TransportLineData> TransportLineDataLookup;
        [ReadOnly] public ComponentLookup<Game.Prefabs.PublicTransportVehicleData> VehicleDataLookup;
        [ReadOnly] public BufferLookup<Game.Routes.RouteWaypoint> WaypointLookup;
        [ReadOnly] public BufferLookup<Game.Vehicles.Passenger> PassengerLookup;
        [ReadOnly] public BufferLookup<Game.Routes.RouteVehicle> RouteVehicleLookup;
        // V400.6: LayoutElement Buffer for train/subway/tram carriages
        [ReadOnly] public BufferLookup<Game.Vehicles.LayoutElement> LayoutElementLookup;
        // V400.8: ConnectedRoute Buffer for stop-based WaitingPassengers lookup
        [ReadOnly] public BufferLookup<Game.Routes.ConnectedRoute> ConnectedRouteLookup;

        // History component (read-write)
        [NativeDisableParallelForRestriction]
        public ComponentLookup<TransitHistoryComponent> HistoryLookup;

        // V400.32: Depot Zone Assignment lookup (read-only)
        [ReadOnly] public ComponentLookup<LineDepotZoneAssignment> DepotZoneLookup;

        // Time for history capture
        public float NormalizedTime;
        public float MiniCaptureInterval;
        public float HistoryCaptureInterval;
        public int MiniHistorySize;
        public int HistorySize;

        // Output
        [WriteOnly] public NativeArray<TransitLineRawData> Results;

        public void Execute(int index)
        {
            var lineEntity = LineEntities[index];
            var result = new TransitLineRawData { Entity = lineEntity, IsValid = false };

            // Check if valid transport line
            if (!TransportLineLookup.HasComponent(lineEntity))
            {
                Results[index] = result;
                return;
            }

            // V442.70: Map Game's TransportType to our TransitType
            // Game enum (Decomp TransportType.cs):
            //   None=-1, Bus=0, Train=1, Taxi=2, Tram=3, Ship=4, Post=5,
            //   Helicopter=6, Airplane=7, Subway=8, Rocket=9, Work=10, Ferry=11, Bicycle=12
            // Our enum:  Bus=0, Tram=1, Subway=2, Train=3, (Ship=4 unused), Airplane=5
            int transitTypeId = -1; // V442.70: -1 = skip (no Bus fallback for unknown types)
            uint lineColor = 0xFFFFFF; // Default white

            if (PrefabRefLookup.TryGetComponent(lineEntity, out var prefabRef))
            {
                if (TransportLineDataLookup.TryGetComponent(prefabRef.m_Prefab, out var lineData))
                {
                    // V442.70: Güterrouten aus ÖPNV-Erhebung ausschließen
                    // (Güterzüge, Güterflugzeuge etc. — m_CargoTransport auf dem Prefab)
                    if (lineData.m_CargoTransport)
                    {
                        Results[index] = result; // IsValid = false
                        return;
                    }

                    int gameType = (int)lineData.m_TransportType;
                    transitTypeId = gameType switch
                    {
                        0 => 0,  // Bus -> Bus
                        1 => 3,  // Train -> Train (Game=1, Ours=3)
                        3 => 1,  // Tram -> Tram (Game=3, Ours=1)
                        7 => 5,  // Airplane -> Airplane (Game=7, Ours=5)
                        8 => 2,  // Subway -> Subway (Game=8, Ours=2)
                        _ => -1  // Ship/Post/Helicopter/Taxi/etc. -> skip
                    };
                }
            }

            // V442.70: Unknown or excluded transport type -> skip
            if (transitTypeId < 0)
            {
                Results[index] = result; // IsValid = false
                return;
            }

            if (ColorLookup.TryGetComponent(lineEntity, out var color))
            {
                // V418.73: Game.Routes.Color.m_Color enthält bereits Byte-Werte 0-255,
                // NICHT Floats 0.0-1.0! Daher KEIN * 255 nötig.
                lineColor = (uint)(((byte)color.m_Color.r << 16) |
                            ((byte)color.m_Color.g << 8) |
                            (byte)color.m_Color.b);
            }

            // Count vehicles, passengers, capacity
            int vehicleCount = 0;
            int totalPassengers = 0;
            int totalCapacity = 0;
            // V400.6: Safety limit to prevent infinite loops (max 50 carriages per vehicle)
            const int MAX_CARRIAGES_PER_VEHICLE = 50;

            if (RouteVehicleLookup.TryGetBuffer(lineEntity, out var vehicles))
            {
                vehicleCount = vehicles.Length;
                foreach (var routeVehicle in vehicles)
                {
                    var vehEntity = routeVehicle.m_Vehicle;

                    // V400.6: Skip invalid entities
                    if (vehEntity == Entity.Null)
                        continue;

                    // V400.6: Count passengers in main vehicle (controller/locomotive)
                    if (PassengerLookup.TryGetBuffer(vehEntity, out var passengers))
                    {
                        totalPassengers += passengers.Length;
                    }

                    // V400.6: Get main vehicle capacity
                    int mainVehicleCapacity = 0;
                    if (PrefabRefLookup.TryGetComponent(vehEntity, out var vehPrefabRef))
                    {
                        if (VehicleDataLookup.TryGetComponent(vehPrefabRef.m_Prefab, out var vehData))
                        {
                            mainVehicleCapacity = vehData.m_PassengerCapacity;
                        }
                    }
                    totalCapacity += mainVehicleCapacity;

                    // V400.6: Count passengers in all carriages (LayoutElements)
                    // Trains, Subways, and Trams have multiple carriages with passengers
                    if (LayoutElementLookup.TryGetBuffer(vehEntity, out var layoutElements))
                    {
                        int carriageCount = 0;
                        foreach (var layoutElement in layoutElements)
                        {
                            // V400.6: Safety limit to prevent runaway loops
                            if (++carriageCount > MAX_CARRIAGES_PER_VEHICLE)
                                break;

                            var carriageEntity = layoutElement.m_Vehicle;

                            // V400.6: Skip invalid entities and self-references (prevent infinite loop)
                            if (carriageEntity == Entity.Null || carriageEntity == vehEntity)
                                continue;

                            // Count passengers in this carriage
                            if (PassengerLookup.TryGetBuffer(carriageEntity, out var carriagePassengers))
                            {
                                totalPassengers += carriagePassengers.Length;
                            }

                            // Add carriage capacity
                            if (PrefabRefLookup.TryGetComponent(carriageEntity, out var carriagePrefabRef))
                            {
                                if (VehicleDataLookup.TryGetComponent(carriagePrefabRef.m_Prefab, out var carriageVehData))
                                {
                                    totalCapacity += carriageVehData.m_PassengerCapacity;
                                }
                            }
                        }
                        // NOTE: We intentionally do NOT recursively check LayoutElements of carriages
                        // to prevent potential infinite loops. Only one level deep.
                    }
                }
            }

            // ============================================
            // V400.8: Count stops and waiting passengers
            // Three strategies: direct on waypoint, via Connected.m_Connected, via ConnectedRoute
            // ============================================
            int stopCount = 0;
            int waitingPassengers = 0;

            if (WaypointLookup.TryGetBuffer(lineEntity, out var waypoints))
            {
                foreach (var waypoint in waypoints)
                {
                    var wpEntity = waypoint.m_Waypoint;
                    if (wpEntity == Entity.Null)
                        continue;

                    bool foundWaiting = false;
                    bool isStop = false;

                    // === STRATEGIE 1: WaitingPassengers direkt auf Waypoint ===
                    if (WaitingLookup.TryGetComponent(wpEntity, out var w1))
                    {
                        waitingPassengers += w1.m_Count;
                        foundWaiting = true;
                        isStop = true;
                    }

                    // === STRATEGIE 2: Via Connected.m_Connected ===
                    if (!foundWaiting && ConnectedLookup.TryGetComponent(wpEntity, out var connected))
                    {
                        isStop = true; // Hat Connected = ist eine Haltestelle

                        if (connected.m_Connected != Entity.Null)
                        {
                            if (WaitingLookup.TryGetComponent(connected.m_Connected, out var w2))
                            {
                                waitingPassengers += w2.m_Count;
                                foundWaiting = true;
                            }
                        }
                    }

                    // === STRATEGIE 3: Via ConnectedRoute Buffer (Stop -> Line Verknuepfung) ===
                    if (!foundWaiting && ConnectedRouteLookup.TryGetBuffer(wpEntity, out var connectedRoutes))
                    {
                        isStop = true;
                        // ConnectedRoute buffer exists — waypoint is a stop
                        // WaitingPassengers might be on a different entity in the route graph
                    }

                    if (isStop)
                        stopCount++;
                }

                // Fallback: Wenn keine Stops gefunden, nutze Waypoint-Anzahl
                if (stopCount == 0)
                    stopCount = waypoints.Length;
            }

            // Get line number
            int lineNumber = lineEntity.Index;
            if (RouteNumberLookup.TryGetComponent(lineEntity, out var routeNum))
            {
                lineNumber = routeNum.m_Number;
            }

            // Update history component
            int cachedMax48h = 0;
            int miniLen = 0;
            int waitMiniLen = 0;
            int hist48Len = 0;
            float oneHourTrend = 0f;

            // V400.3: TryGetComponent for safe access (avoids HasComponent + index double-lookup)
            if (HistoryLookup.TryGetComponent(lineEntity, out var histComp))
            {
                bool needsUpdate = false;

                // V400.3: FixedList capacity constants (actual byte limits)
                const int MAX_MINI_CAPACITY = 15;   // FixedList64Bytes<int> max
                const int MAX_48H_CAPACITY = 31;    // FixedList128Bytes<int> max

                // =====================================================
                // V400.9: Migration fuer alte Savegames
                // WaitingMiniHistory existierte in aelteren Versionen nicht.
                // Synchronisiere auf gleiche Laenge wie PassengerMiniHistory.
                // =====================================================
                if (histComp.Initialized == 1 &&
                    histComp.WaitingMiniHistory.Length == 0 &&
                    histComp.PassengerMiniHistory.Length > 0)
                {
                    // Defensive Kapazitaetspruefung
                    int targetLen = histComp.PassengerMiniHistory.Length;
                    int available = MAX_MINI_CAPACITY - histComp.WaitingMiniHistory.Length;
                    int fillCount = math.min(targetLen, available);

                    // Fuelle mit aktuellem Wert (historische Werte nicht rekonstruierbar)
                    for (int f = 0; f < fillCount; f++)
                    {
                        histComp.WaitingMiniHistory.Add(waitingPassengers);
                    }
                    needsUpdate = true;
                }

                if (histComp.Initialized == 0)
                {
                    histComp.PassengerMiniHistory.Add(totalPassengers);
                    histComp.WaitingMiniHistory.Add(waitingPassengers);
                    histComp.PassengerHistory48h.Add(totalPassengers);
                    histComp.LastMiniCaptureTime = NormalizedTime;
                    histComp.Last48hCaptureTime = NormalizedTime;
                    histComp.CachedMax48h = totalPassengers;
                    histComp.Initialized = 1;
                    needsUpdate = true;
                }
                else
                {
                    // Mini history
                    float miniElapsed = NormalizedTime - histComp.LastMiniCaptureTime;
                    if (miniElapsed < 0) miniElapsed += 1.0f;

                    if (miniElapsed >= MiniCaptureInterval)
                    {
                        // V400.3: while loop — ensure under capacity before Add
                        while (histComp.PassengerMiniHistory.Length >= math.min(MiniHistorySize, MAX_MINI_CAPACITY))
                            histComp.PassengerMiniHistory.RemoveAt(0);
                        histComp.PassengerMiniHistory.Add(totalPassengers);

                        while (histComp.WaitingMiniHistory.Length >= math.min(MiniHistorySize, MAX_MINI_CAPACITY))
                            histComp.WaitingMiniHistory.RemoveAt(0);
                        histComp.WaitingMiniHistory.Add(waitingPassengers);

                        histComp.LastMiniCaptureTime = NormalizedTime;
                        needsUpdate = true;
                    }

                    // 48h history
                    float hist48Elapsed = NormalizedTime - histComp.Last48hCaptureTime;
                    if (hist48Elapsed < 0) hist48Elapsed += 1.0f;

                    if (hist48Elapsed >= HistoryCaptureInterval)
                    {
                        if (totalPassengers > histComp.CachedMax48h)
                            histComp.CachedMax48h = totalPassengers;

                        // V400.3: while loop — ensure under capacity before Add
                        while (histComp.PassengerHistory48h.Length >= math.min(HistorySize, MAX_48H_CAPACITY))
                        {
                            int removed = histComp.PassengerHistory48h[0];
                            histComp.PassengerHistory48h.RemoveAt(0);

                            if (removed >= histComp.CachedMax48h)
                            {
                                int newMax = 0;
                                for (int i = 0; i < histComp.PassengerHistory48h.Length; i++)
                                    if (histComp.PassengerHistory48h[i] > newMax)
                                        newMax = histComp.PassengerHistory48h[i];
                                histComp.CachedMax48h = newMax > totalPassengers ? newMax : totalPassengers;
                            }
                        }

                        histComp.PassengerHistory48h.Add(totalPassengers);
                        histComp.Last48hCaptureTime = NormalizedTime;
                        needsUpdate = true;
                    }
                }

                // V400.3: Guard write-back — entity could be destroyed between read and write
                if (needsUpdate && HistoryLookup.HasComponent(lineEntity))
                    HistoryLookup[lineEntity] = histComp;

                // Extract values for result
                cachedMax48h = histComp.CachedMax48h;
                miniLen = histComp.PassengerMiniHistory.Length;
                waitMiniLen = histComp.WaitingMiniHistory.Length;
                hist48Len = histComp.PassengerHistory48h.Length;

                // 1-hour trend (V400.3: defensive with clamp)
                if (histComp.PassengerMiniHistory.Length >= 2)
                {
                    int oldVal = histComp.PassengerMiniHistory[0];
                    if (oldVal > 0)
                        oneHourTrend = math.clamp(((float)(totalPassengers - oldVal) / oldVal) * 100f, -999f, 999f);
                }
            }

            // Build result
            result.IsValid = true;
            result.TransitTypeId = transitTypeId;
            result.LineColor = lineColor;
            result.VehicleCount = vehicleCount;
            result.TotalPassengers = totalPassengers;
            result.WaitingPassengers = waitingPassengers;
            result.TotalCapacity = totalCapacity;
            result.StopCount = stopCount;
            result.LineNumber = lineNumber;
            result.CachedMax48h = cachedMax48h;
            result.MiniHistoryLength = miniLen;
            result.WaitingMiniHistoryLength = waitMiniLen;
            result.History48hLength = hist48Len;
            result.OneHourTrend = oneHourTrend;

            // V400.32: Read depot zone assignment if present
            if (DepotZoneLookup.HasComponent(lineEntity))
            {
                var assignment = DepotZoneLookup[lineEntity];
                result.AssignedDepotZoneId = assignment.m_AssignedZoneId;
                result.IsDepotZoneEnabled = assignment.m_IsEnabled;  // V400.56
            }
            else
            {
                result.AssignedDepotZoneId = 0;
                result.IsDepotZoneEnabled = true;  // V400.56: Default enabled
            }

            Results[index] = result;
        }
    }

    /// <summary>
    /// V381/V397: Transit Operations System - Collects data for OEPNV Dashboard
    /// V393: O(n) vehicle lookup, cached max, orphan cleanup, no debug logs
    /// V397: NameSystem for real line names, per-line passenger trend
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class TransitOperationsSystem : GameSystemBase
    {
        // V442.41 (Logging-Clean-up): eigener Logger entfernt — er schrieb unter dem Namen "Mod" in eine
        // FREMDE Datei (Logs/Mod.log), in der kein Support je sucht. Alles laeuft jetzt ueber Mod.Log*
        // (TrafficToolEssentials.log, eine Quelle fuer alle TTE-Zeilen).

        // Queries
        private EntityQuery m_TransportLineQuery;

        // V400: Query for lines that need history component
        private EntityQuery m_LinesWithoutHistoryQuery;

        // V397: NameSystem for real line names (may not be available in all game versions)
        private NameSystem m_NameSystem;
        private bool m_NameSystemValid = false;

        // V399.26: Cached ComponentLookups for performance (avoid EntityManager calls in loops)
        private ComponentLookup<Game.Routes.Connected> m_ConnectedLookup;
        private ComponentLookup<Game.Routes.WaitingPassengers> m_WaitingLookup;
        private ComponentLookup<Game.Routes.RouteNumber> m_RouteNumberLookup;
        // V400.1: ComponentLookup for history component
        private ComponentLookup<TransitHistoryComponent> m_HistoryLookup;

        // V400.2: Additional lookups for job
        private ComponentLookup<Game.Routes.TransportLine> m_TransportLineLookup;
        private ComponentLookup<Game.Routes.Color> m_ColorLookup;
        private ComponentLookup<Game.Prefabs.PrefabRef> m_PrefabRefLookup;
        private ComponentLookup<Game.Prefabs.TransportLineData> m_TransportLineDataLookup;
        private ComponentLookup<Game.Prefabs.PublicTransportVehicleData> m_VehicleDataLookup;

        // V400.32: Depot Zone Assignment lookup
        private ComponentLookup<LineDepotZoneAssignment> m_DepotZoneAssignmentLookup;
        // V413.5: Custom line label lookup (read-only, für Loop-Performance)
        private ComponentLookup<LineCustomLabel> m_LineCustomLabelLookup;
        private BufferLookup<Game.Routes.RouteWaypoint> m_WaypointLookup;
        private BufferLookup<Game.Vehicles.Passenger> m_PassengerLookup;
        private BufferLookup<Game.Routes.RouteVehicle> m_RouteVehicleLookup;
        // V400.6: LayoutElement for carriage passengers
        private BufferLookup<Game.Vehicles.LayoutElement> m_LayoutElementLookup;
        // V400.8: ConnectedRoute buffer for stop-based WaitingPassengers lookup
        private BufferLookup<Game.Routes.ConnectedRoute> m_ConnectedRouteLookup;

        // Cached data (updated periodically)
        private Dictionary<Entity, TransitLineData> m_LineDataCache = new Dictionary<Entity, TransitLineData>();
        // V443.39 (B-5): Lauf-Stempel fuer das In-Place-Update (s. TransitLineData.SeenGeneration); monoton,
        // kein Reset noetig (ein Clear des Caches macht alte Stempel ohnehin gegenstandslos).
        private uint m_ProcessGeneration = 0;
        private TransitSummary m_Summary = new TransitSummary();

        // V418.95: History für aggregierte ÖPNV-Daten (Pattern wie VehicleStatsSystem)
        private EntityQuery m_TransitHistoryQuery;
        private Entity m_TransitHistoryEntity = Entity.Null;
        private int[] m_CachedPassengerHistory = System.Array.Empty<int>();
        private int[] m_CachedVehicleHistory = System.Array.Empty<int>();
        private byte m_LastTransitHistoryCount = 0;
        private float m_LastUpdateTime = 0f;
        // V399.17: Reduced update frequency (was 1.0f) — dashboard data doesn't need per-second updates
        private const float UPDATE_INTERVAL = 3.0f;

        // V399.26: Self-healing mechanism
        private int m_ErrorCount = 0;
        private const int MAX_ERRORS_BEFORE_DISABLE = 10;
        private float m_DisabledUntilTime = 0f;

        // V400: History constants (used by ECS TransitHistoryComponent)
        private const int HISTORY_SIZE = 25;
        private const int MINI_HISTORY_SIZE = 12; // 12 intervals = 60 minutes at 5-min each
        private const float MINI_CAPTURE_INTERVAL = 5f / 1440f; // 5 game-minutes in normalizedTime (0..1 = 24h)
        private const float HISTORY_CAPTURE_INTERVAL = 115.2f / 1440f; // ~115min in normalizedTime (48h / 25 slots)

        // V442.80 (H-2): normalizedTime of the last aggregation that ran while the panel
        // was CLOSED — gates the hidden-panel cadence to the shortest capture interval
        // (MINI_CAPTURE_INTERVAL, 5 game-minutes). -1 = no hidden run yet (first passes).
        private float m_LastHiddenAggNormTime = -1f;

        // V399.8: TimeSystem for capture timing
        private TimeSystem m_TimeSystem;

        // V400.4: HashSet for O(1) Contains checks in cleanup
        private HashSet<Entity> m_KeysToRemoveCache = new HashSet<Entity>();

        // V413.5: m_CustomLineNumbers entfernt — ersetzt durch LineCustomLabel ECS Component

        // V400.1: Cached arrays for JSON serialization (avoid allocation in CollectLineData)
        private Dictionary<Entity, int[]> m_CachedMiniArrays = new Dictionary<Entity, int[]>();
        private Dictionary<Entity, int[]> m_CachedWaitingMiniArrays = new Dictionary<Entity, int[]>();
        private Dictionary<Entity, int[]> m_CachedHistoryArrays = new Dictionary<Entity, int[]>();
        private static readonly int[] s_EmptyIntArray = new int[0]; // Shared empty array

        // V399.9: Cached lines by type — avoid iteration on every UI call
        private Dictionary<TransitType, List<TransitLineData>> m_LinesByTypeCache =
            new Dictionary<TransitType, List<TransitLineData>>();

        // V400.55: Global depot zones toggle — persisted via Mod.m_Settings
        public bool IsDepotZonesEnabled() => Mod.m_Settings?.m_DepotZonesEnabled ?? false;

        public void SetDepotZonesEnabled(bool enabled)
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_DepotZonesEnabled = enabled;
                Mod.m_Settings.ApplyAndSave();
            }
            Mod.LogInfo($"[TransitOps] V400.55: Depot zones {(enabled ? "enabled" : "disabled")} (persisted)"); // V442.41: Options-Aenderung mit Persistenz = INFO
        }

        // V399.18: Only update when UI is visible (set by UISystem)
        private bool m_PanelVisible = false;

        // V418.37: Removed Two-Phase fields (caused memory leak with TempJob + 3s interval)
        // Now using Schedule().Complete() in same frame - Burst makes this fast enough

        public void SetPanelVisible(bool visible)
        {
            bool wasHidden = !m_PanelVisible;
            m_PanelVisible = visible;

            if (visible && wasHidden)
            {
                // V413.12c: Data collection happens in OnUpdate via delayed job completion.
                // RebuildLinesByTypeCache is safe (only reads m_LineDataCache).
                if (m_LineDataCache.Count > 0)
                {
                    RebuildLinesByTypeCache();
                }
                else
                {
                    // V400.4: Force immediate update at next OnUpdate
                    m_LastUpdateTime = 0f;
                }
            }
        }

        public bool IsPanelVisible => m_PanelVisible;

        protected override void OnCreate()
        {
            base.OnCreate();

            // Query for transport lines (Bus, Tram, Subway, Train, Ship, Airplane)
            m_TransportLineQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Routes.TransportLine>(),
                    ComponentType.ReadOnly<Game.Routes.RouteWaypoint>(),
                    ComponentType.ReadOnly<PrefabRef>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            // V400.4: Must exclude Deleted and Temp to match m_TransportLineQuery
            // V446.0 (Audit K9/K14): ReadOnly statt typeof (= ReadWrite) — die Query dient nur AddComponent;
            // als ReadWrite registrierte sie dieses System als TransportLine-WRITER und zog damit jeden
            // TransportLine-Leser-Job der Vanilla hinter unseren Dependency-Handle.
            m_LinesWithoutHistoryQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[] { ComponentType.ReadOnly<Game.Routes.TransportLine>() },
                None = new ComponentType[] {
                    ComponentType.ReadOnly<TransitHistoryComponent>(),
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            // V398.8: TimeSystem for mini history capture timing
            m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();

            // V418.95: Transit History Query
            m_TransitHistoryQuery = GetEntityQuery(ComponentType.ReadWrite<TransitStatsHistoryComponent>());

            // V397: Cache NameSystem for real line names
            try
            {
                m_NameSystem = World.GetOrCreateSystemManaged<NameSystem>();
                m_NameSystemValid = m_NameSystem != null;
                if (m_NameSystemValid)
                    Mod.LogDebug("[TransitOps] NameSystem cached successfully");
            }
            catch (Exception ex)
            {
                m_NameSystemValid = false;
                Mod.LogWarn($"[TransitOps] V397: NameSystem not available: {ex.Message}");
            }

            // V399.26: Initialize ComponentLookups (much faster than EntityManager in loops)
            m_ConnectedLookup = GetComponentLookup<Game.Routes.Connected>(true);
            m_WaitingLookup = GetComponentLookup<Game.Routes.WaitingPassengers>(true);
            m_RouteNumberLookup = GetComponentLookup<Game.Routes.RouteNumber>(true);
            m_HistoryLookup = GetComponentLookup<TransitHistoryComponent>(false); // false = read-write

            // V400.2: Lookups for job
            m_TransportLineLookup = GetComponentLookup<Game.Routes.TransportLine>(true);
            m_ColorLookup = GetComponentLookup<Game.Routes.Color>(true);
            m_PrefabRefLookup = GetComponentLookup<Game.Prefabs.PrefabRef>(true);
            m_TransportLineDataLookup = GetComponentLookup<Game.Prefabs.TransportLineData>(true);
            m_VehicleDataLookup = GetComponentLookup<Game.Prefabs.PublicTransportVehicleData>(true);

            // V400.32: Depot Zone lookup (read-only)
            m_DepotZoneAssignmentLookup = GetComponentLookup<LineDepotZoneAssignment>(true);
            // V413.5: Custom line label lookup (read-only)
            m_LineCustomLabelLookup = GetComponentLookup<LineCustomLabel>(true);

            m_WaypointLookup = GetBufferLookup<Game.Routes.RouteWaypoint>(true);
            m_PassengerLookup = GetBufferLookup<Game.Vehicles.Passenger>(true);
            m_RouteVehicleLookup = GetBufferLookup<Game.Routes.RouteVehicle>(true);
            // V400.6: LayoutElement for carriage passengers
            m_LayoutElementLookup = GetBufferLookup<Game.Vehicles.LayoutElement>(true);
            // V400.8: ConnectedRoute for stop-based WaitingPassengers
            m_ConnectedRouteLookup = GetBufferLookup<Game.Routes.ConnectedRoute>(true);

            Mod.LogDebug("[TransitOps] V397: TransitOperationsSystem created"); // V442.41: Boot-Spur = DEBUG
        }

        /// <summary>
        /// V413.12: Cleanup pending job on system destruction.
        /// </summary>
        protected override void OnDestroy()
        {
            // V418.37: No Two-Phase cleanup needed - arrays are local and disposed in finally
            base.OnDestroy();
        }

        // V422.15: Entity-Cleanup VOR dem Laden — verhindert ChunkStore-Overflow bei Doppel-Laden
        // V457.1.1: Entity-Destroy UNBEDINGT bei jedem Purpose (V457.0-Klasse: Cleanup war nicht
        // behandelt → Zombie bei Load→Menu→Load).
        protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);

            if (m_TransitHistoryEntity != Entity.Null && EntityManager.Exists(m_TransitHistoryEntity))
            {
                EntityManager.DestroyEntity(m_TransitHistoryEntity);
                Mod.LogDebug($"[TransitOps] V457.1.1: Destroyed transit history entity in OnGamePreload (purpose={purpose})");
            }
            m_TransitHistoryEntity = Entity.Null;
        }

        /// <summary>
        /// V418.88: Reset ALL cached state when a different savegame is loaded.
        /// Without this, Entity-keyed dictionaries contain stale keys that could
        /// match recycled Entity IDs, causing wrong line data to be displayed.
        /// </summary>
        protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);

            // Entity-keyed caches — ALL keys invalid after savegame switch!
            m_LineDataCache.Clear();
            m_CachedMiniArrays.Clear();
            m_LastHiddenAggNormTime = -1f; // V442.80 (H-2): anderer Save = andere Uhr; fail-open
            m_CachedWaitingMiniArrays.Clear();
            m_CachedHistoryArrays.Clear();
            m_KeysToRemoveCache.Clear();

            // Type-keyed cache contains TransitLineData with Entity references
            m_LinesByTypeCache.Clear();

            // Aggregated state — must be recalculated for new savegame
            m_Summary = new TransitSummary();

            // V418.95: Destroy old Transit History Entity to prevent bleeding between saves
            // Pattern: Identisch zu VehicleStatsSystem.OnGameLoadingComplete
            if (m_TransitHistoryEntity != Entity.Null && EntityManager.Exists(m_TransitHistoryEntity))
            {
                EntityManager.DestroyEntity(m_TransitHistoryEntity);
            }
            m_TransitHistoryEntity = Entity.Null;
            m_LastTransitHistoryCount = 0;

            // V443.35 (M-3, Persistierungs-Audit): Zombie-Self-Healing fuer die Transit-History-Singleton-Entity —
            // Muster und Begruendung identisch zu VehicleStatsSystem.OnGameLoadingComplete (V442.96-Klasse:
            // Alt-Saves aus der Zeit vor dem V422.15-Preload-Destroy koennen mehrere History-Entities tragen;
            // entities[0] in EnsureTransitHistoryEntity war Query-Reihenfolge-abhaengig). Zeitpunkt HIER, weil
            // onGamePreload VOR dem Deserialize feuert (Decomp GameManager.cs:1023 vs. :1126). Kein Schema-Bump.
            HealTransitHistoryZombies();

            m_CachedPassengerHistory = System.Array.Empty<int>();
            m_CachedVehicleHistory = System.Array.Empty<int>();

            // Timers and counters — prevent timing drift from old session
            m_LastUpdateTime = 0f;
            m_ErrorCount = 0;
            m_DisabledUntilTime = 0f;

            Mod.LogDebug($"[TransitOps] V418.88: State reset for savegame load (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)
        }

        /// <summary>
        /// V400: Ensure all transport lines have the history component.
        /// </summary>
        private void EnsureHistoryComponents()
        {
            if (m_LinesWithoutHistoryQuery.IsEmptyIgnoreFilter)
                return;

            // V400.4: Batch add (single structural change instead of N)
            int count = m_LinesWithoutHistoryQuery.CalculateEntityCount();
            if (count == 0) return;

            EntityManager.AddComponent<TransitHistoryComponent>(m_LinesWithoutHistoryQuery);

            // Component is default-initialized (zeros), which is correct:
            // - FixedLists start empty
            // - Initialized = 0 triggers first-time setup in job

            if (count > 0)
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[TransitOps] Batch-added TransitHistoryComponent to {count} lines"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }

        protected override void OnUpdate()
        {
            float currentTime = (float)SystemAPI.Time.ElapsedTime;

            // V399.26: Self-healing — skip if temporarily disabled due to errors
            if (currentTime < m_DisabledUntilTime)
                return;

            // V418.37: Single-frame pattern - check interval
            if (currentTime - m_LastUpdateTime < UPDATE_INTERVAL)
                return;

            m_LastUpdateTime = currentTime;

            // V442.80 (H-2, Sprint-6-Befund endlich umgesetzt): Bei GESCHLOSSENEM Panel die
            // Voll-Aggregation (ToEntityArray ueber alle Linien + synchroner Burst-Job, der
            // auch die per-Line-Histories sampelt) auf den KUERZESTEN Capture-Takt drosseln
            // (MINI_CAPTURE_INTERVAL = 5 Spielminuten) statt alle 3s. Die Histories bleiben
            // lueckenlos: Samples werden ohnehin nur genommen, wenn ihr Intervall abgelaufen
            // ist — seltenere Laeufe verschieben den Takt hoechstens minimal. FAIL-OPEN:
            // ohne verwertbare Spielzeit (TimeSystem not ready) wird aggregiert.
            // Panel offen: volle 3s-Kadenz fuer Live-Stats.
            if (!m_PanelVisible)
            {
                float gateTime = 0f;
                if (m_TimeSystem != null)
                {
                    try { gateTime = m_TimeSystem.normalizedTime; }
                    catch { }
                }
                if (gateTime > 0f && gateTime <= 1f && m_LastHiddenAggNormTime >= 0f)
                {
                    float delta = gateTime - m_LastHiddenAggNormTime;
                    if (delta < 0f) delta += 1f; // day wrap
                    if (delta < MINI_CAPTURE_INTERVAL)
                        return;
                }
                if (gateTime > 0f && gateTime <= 1f)
                    m_LastHiddenAggNormTime = gateTime;
            }

            // V418.37: Local arrays instead of fields - disposed in finally
            NativeArray<Entity> entities = default;
            NativeArray<TransitLineRawData> results = default;

            try
            {
                // V446.0 (Audit K14, Dev-Build-Falle-Klasse V445.7-3.6): die STRUKTURELLE Aenderung (AddComponent ueber die
                // Query in EnsureHistoryComponents) VOR den Lookup-Updates. Ein ComponentLookup, der VOR einer strukturellen
                // Aenderung geholt wurde, traegt im Safety-Build (ENABLE_UNITY_COLLECTIONS_CHECKS) einen invalidierten
                // AtomicSafetyHandle ("has been invalidated by a structural change"); im Release-Build liest er ueber den
                // EntityComponentStore zwar korrekt — die alte Reihenfolge war nur deshalb unauffaellig. Vorher stand der
                // Aufruf NACH den 16 Updates.
                // V400: Ensure all lines have history component
                EnsureHistoryComponents();

                // V413.8: Lookups nur updaten wenn wir tatsächlich Daten sammeln
                m_ConnectedLookup.Update(this);
                m_WaitingLookup.Update(this);
                m_RouteNumberLookup.Update(this);
                m_HistoryLookup.Update(this);

                // V400.2: Job lookups
                m_TransportLineLookup.Update(this);
                m_ColorLookup.Update(this);
                m_PrefabRefLookup.Update(this);
                m_TransportLineDataLookup.Update(this);
                m_VehicleDataLookup.Update(this);
                m_WaypointLookup.Update(this);
                m_PassengerLookup.Update(this);
                m_RouteVehicleLookup.Update(this);
                m_LayoutElementLookup.Update(this);
                m_ConnectedRouteLookup.Update(this);

                // V400.32: Depot Zone lookup
                m_DepotZoneAssignmentLookup.Update(this);
                // V413.5: Custom line label lookup
                m_LineCustomLabelLookup.Update(this);

                // Get entities for job
                entities = m_TransportLineQuery.ToEntityArray(Allocator.TempJob);

                if (entities.Length == 0)
                {
                    // V418.95: Keine Linien — ALLE Summary-Werte auf 0 setzen!
                    m_LineDataCache.Clear();
                    m_Summary.TotalLines = 0;
                    m_Summary.TotalVehicles = 0;
                    m_Summary.TotalPassengers = 0;
                    m_Summary.TotalCapacity = 0;
                    m_Summary.BusLines = 0;
                    m_Summary.TramLines = 0;
                    m_Summary.SubwayLines = 0;
                    m_Summary.TrainLines = 0;
                    m_Summary.ShipLines = 0;
                    m_Summary.AirLines = 0;

                    // V418.95: History auch bei 0 Linien aktualisieren (sampelt 0-Werte)
                    UpdateTransitHistory();

                    RebuildLinesByTypeCache();
                    return;
                }

                results = new NativeArray<TransitLineRawData>(entities.Length, Allocator.TempJob);

                // V400.10: Get normalized time from TimeSystem
                float normalizedTime = 0f;
                if (m_TimeSystem != null)
                {
                    try { normalizedTime = m_TimeSystem.normalizedTime; }
                    catch { }
                }
                if (normalizedTime == 0f)
                {
                    normalizedTime = ((float)SystemAPI.Time.ElapsedTime / 3600f) % 1f;
                }

                // V400.2: Create parallel job
                var job = new CollectTransitDataJob
                {
                    LineEntities = entities,
                    TransportLineLookup = m_TransportLineLookup,
                    ColorLookup = m_ColorLookup,
                    RouteNumberLookup = m_RouteNumberLookup,
                    ConnectedLookup = m_ConnectedLookup,
                    WaitingLookup = m_WaitingLookup,
                    PrefabRefLookup = m_PrefabRefLookup,
                    TransportLineDataLookup = m_TransportLineDataLookup,
                    VehicleDataLookup = m_VehicleDataLookup,
                    WaypointLookup = m_WaypointLookup,
                    PassengerLookup = m_PassengerLookup,
                    RouteVehicleLookup = m_RouteVehicleLookup,
                    LayoutElementLookup = m_LayoutElementLookup,
                    ConnectedRouteLookup = m_ConnectedRouteLookup,
                    HistoryLookup = m_HistoryLookup,
                    DepotZoneLookup = m_DepotZoneAssignmentLookup,
                    NormalizedTime = normalizedTime,
                    MiniCaptureInterval = MINI_CAPTURE_INTERVAL,
                    HistoryCaptureInterval = HISTORY_CAPTURE_INTERVAL,
                    MiniHistorySize = MINI_HISTORY_SIZE,
                    HistorySize = HISTORY_SIZE,
                    Results = results
                };

                // V418.37: Schedule AND Complete in same frame - no memory leak possible!
                // V443.56 (R1): base.Dependency sichert gegen parallele Vanilla-Writer auf
                // BufferLookup<Passenger>/RouteVehicle/LayoutElement (Race-Klasse V443.44).
                job.Schedule(entities.Length, 4, base.Dependency).Complete();

                // V400.17: CRITICAL! ComponentLookup KOMPLETT NEU HOLEN nach Job Write-Back
                m_HistoryLookup = GetComponentLookup<TransitHistoryComponent>(false);

                // V400.19: Memory Barrier für CPU-Cache-Synchronisation
                Thread.MemoryBarrier();

                // V443.39 (B-5): KEIN m_LineDataCache.Clear() mehr — ProcessJobResults aktualisiert die
                // Eintraege in-place und entfernt verschwundene Linien per Generation-Stempel. Die
                // Summary wird weiterhin von null aufsummiert (UpdateSummary je Linie).
                m_Summary.TotalLines = 0;
                m_Summary.TotalVehicles = 0;
                m_Summary.TotalPassengers = 0;
                m_Summary.TotalCapacity = 0;
                m_Summary.BusLines = 0;
                m_Summary.TramLines = 0;
                m_Summary.SubwayLines = 0;
                m_Summary.TrainLines = 0;
                m_Summary.ShipLines = 0;
                m_Summary.AirLines = 0;

                // Process results
                ProcessJobResults(results);

                m_Summary.TotalLines = m_LineDataCache.Count;

                // V418.95: Update aggregierte ÖPNV-History
                UpdateTransitHistory();

                // V442.41 (Logging-Clean-up): zwei #if-DEBUG-Diagnoseblöcke entfernt (V400.5 Typ-Verteilung
                // "Uncomment to debug" + V400.16 30-s-Zeile je Linie in Logs/Mod.log) — Entwicklungsrelikte,
                // im Release-Build ohnehin tot, im Debug-Build Spam in eine fremde Datei.

                // V400.14: IMMER rebuilden
                RebuildLinesByTypeCache();

                // Cleanup orphaned data
                CleanupOrphanedData();

                // V399.26: Reset error count on successful update
                if (m_ErrorCount > 0) m_ErrorCount = 0;
            }
            catch (Exception ex)
            {
                m_ErrorCount++;
                Mod.LogError($"[TransitOps] V418.37: Job error ({m_ErrorCount}/{MAX_ERRORS_BEFORE_DISABLE}): {ex.Message}");

                m_LineDataCache.Clear();
                m_LinesByTypeCache.Clear();

                if (m_ErrorCount >= MAX_ERRORS_BEFORE_DISABLE)
                {
                    m_DisabledUntilTime = currentTime + 30f;
                    Mod.LogError($"[TransitOps] V418.37: TransitOperations temporarily disabled for 30 seconds");
                    m_ErrorCount = 0;
                }
            }
            finally
            {
                // V418.37: IMMER dispose, auch bei Fehler oder early return
                if (entities.IsCreated) entities.Dispose();
                if (results.IsCreated) results.Dispose();
            }
        }

        /// <summary>
        /// V399.9: Rebuild the by-type cache after updating line data
        /// </summary>
        private void RebuildLinesByTypeCache()
        {
            // Clear existing lists (reuse allocations)
            foreach (var list in m_LinesByTypeCache.Values)
                list.Clear();

            // Populate from main cache
            foreach (var line in m_LineDataCache.Values)
            {
                if (!m_LinesByTypeCache.TryGetValue(line.Type, out var list))
                {
                    list = new List<TransitLineData>(20);
                    m_LinesByTypeCache[line.Type] = list;
                }
                list.Add(line);
            }
        }

        /// <summary>
        /// V413.12: Process job results and fill cache.
        /// Extracted from UpdateTransitData for delayed completion.
        /// V413.12b: Removed unused lineEntities parameter (Entity comes from raw.Entity)
        /// </summary>
        private void ProcessJobResults(NativeArray<TransitLineRawData> results)
        {
            // V443.39 (B-5 Perf): IN-PLACE-UPDATE statt "Clear + new TransitLineData je Linie" alle 3 s
            // (~60 KB GC je Lauf bei vielen Linien). Bestehende Eintraege werden wiederverwendet, nur
            // neue Linien allokieren ein Objekt; Strings (Name/CustomLineNumber) entstehen nur bei
            // Aenderung. Linien, die in diesem Lauf fehlen (geloescht oder !IsValid), werden am Ende ueber
            // den Generation-Stempel entfernt — das ersetzt das fruehere m_LineDataCache.Clear() im Aufrufer.
            // Die Dictionary-Enumerationsreihenfolge (GetAllLines/GetLinesByType) ist anzeige-irrelevant:
            // das Frontend sortiert selbst (transit-operations/index.tsx:4063, naturalCompare), und alle
            // Binding-Hashes sind werte-basiert (UISystem.TransitOperationsBindings.cs:586-617).
            m_ProcessGeneration++;
            for (int i = 0; i < results.Length; i++)
            {
                var raw = results[i];
                if (!raw.IsValid) continue;

                var lineEntity = raw.Entity;
                var transitType = (TransitType)raw.TransitTypeId;

                if (!m_LineDataCache.TryGetValue(lineEntity, out var lineData))
                {
                    lineData = new TransitLineData { Entity = lineEntity };
                    m_LineDataCache[lineEntity] = lineData;
                }
                lineData.SeenGeneration = m_ProcessGeneration;

                // Get line name (must be on main thread — uses managed NameSystem)
                // V443.12: GetRenderedLabelName is the WRONG method for TransportLines —
                // it calls GetId() which returns the PREFAB loca key (e.g. "Passenger Train
                // Route Tool") instead of the route name. GetName() returns a Name struct
                // with the correct GetRouteName() path, but there is no public string render.
                // Fix: try CustomName first (user-defined), fall back to line number.
                // The CustomName check matches GetRenderedLabelName's first path (Decomp
                // NameSystem.cs:245-248) without hitting the GetId() fallback.
                // V443.39 (B-5): Custom-Name nur bei Inhaltswechsel zuweisen; LineNumber.ToString() nur,
                // wenn der Fallback-Name fehlt, die Nummer wechselte oder ein Setter ihn entwertet hat.
                string customName = null;
                if (m_NameSystemValid)
                {
                    try
                    {
                        if (m_NameSystem.TryGetCustomName(lineEntity, out string cn)
                            && !string.IsNullOrEmpty(cn))
                        {
                            customName = cn;
                        }
                        // else: keep line number (e.g. "42") — better than the prefab tool name
                    }
                    catch { }
                }
                if (customName != null)
                {
                    if (!string.Equals(lineData.Name, customName, StringComparison.Ordinal))
                        lineData.Name = customName;
                    lineData.NameIsLineNumber = false;
                }
                else if (!lineData.NameIsLineNumber || lineData.LineNumber != raw.LineNumber || lineData.Name == null)
                {
                    lineData.Name = raw.LineNumber.ToString();
                    lineData.NameIsLineNumber = true;
                }

                // Get history arrays from ECS component
                int[] cachedMiniArray = s_EmptyIntArray;
                int[] cachedWaitingMiniArray = s_EmptyIntArray;
                int[] cachedHistoryArray = s_EmptyIntArray;

                if (m_HistoryLookup.HasComponent(lineEntity))
                {
                    var histComp = m_HistoryLookup[lineEntity];

                    // Mini history array
                    int miniLen = histComp.PassengerMiniHistory.Length;
                    if (!m_CachedMiniArrays.TryGetValue(lineEntity, out cachedMiniArray) || cachedMiniArray.Length != miniLen)
                    {
                        cachedMiniArray = new int[miniLen];
                        m_CachedMiniArrays[lineEntity] = cachedMiniArray;
                    }
                    for (int j = 0; j < miniLen; j++)
                        cachedMiniArray[j] = histComp.PassengerMiniHistory[j];

                    // Waiting mini history array
                    int waitLen = histComp.WaitingMiniHistory.Length;
                    if (!m_CachedWaitingMiniArrays.TryGetValue(lineEntity, out cachedWaitingMiniArray) || cachedWaitingMiniArray.Length != waitLen)
                    {
                        cachedWaitingMiniArray = new int[waitLen];
                        m_CachedWaitingMiniArrays[lineEntity] = cachedWaitingMiniArray;
                    }
                    for (int j = 0; j < waitLen; j++)
                        cachedWaitingMiniArray[j] = histComp.WaitingMiniHistory[j];

                    // 48h history array
                    int histLen = histComp.PassengerHistory48h.Length;
                    if (!m_CachedHistoryArrays.TryGetValue(lineEntity, out cachedHistoryArray) || cachedHistoryArray.Length != histLen)
                    {
                        cachedHistoryArray = new int[histLen];
                        m_CachedHistoryArrays[lineEntity] = cachedHistoryArray;
                    }
                    for (int j = 0; j < histLen; j++)
                        cachedHistoryArray[j] = histComp.PassengerHistory48h[j];
                }

                // Calculate derived values
                float occupancyPercent = raw.TotalCapacity > 0
                    ? (float)raw.TotalPassengers / raw.TotalCapacity * 100f
                    : 0f;

                // V400.3: Defensive trend with clamp
                float passengerTrend = 0f;
                if (cachedHistoryArray.Length >= 6)
                {
                    int oldVal = cachedHistoryArray[0];
                    if (oldVal > 0)
                        passengerTrend = math.clamp(((float)(raw.TotalPassengers - oldVal) / oldVal) * 100f, -999f, 999f);
                }

                // V443.39 (B-5): CustomLineNumber — FixedString-Rohwert vergleichen (kein Alloc); GetLabel()
                // (= ToString) nur bei Aenderung. Ergebnis identisch zu GetCustomLineNumber(lineEntity).
                if (m_LineCustomLabelLookup.TryGetComponent(lineEntity, out var customLabel))
                {
                    if (!lineData.HasCustomLabelRaw || !customLabel.m_Label.Equals(lineData.CustomLabelRaw))
                    {
                        lineData.CustomLabelRaw = customLabel.m_Label;
                        lineData.HasCustomLabelRaw = true;
                        lineData.CustomLineNumber = customLabel.GetLabel();
                    }
                }
                else if (lineData.HasCustomLabelRaw || lineData.CustomLineNumber != null)
                {
                    lineData.HasCustomLabelRaw = false;
                    lineData.CustomLabelRaw = default;
                    lineData.CustomLineNumber = null;
                }

                // V443.39 (B-5): restliche Felder in-place (billige Wert-/Referenz-Zuweisungen; die drei
                // History-Arrays sind die oben wiederverwendeten Cache-Arrays, wie bisher).
                lineData.LineNumber = raw.LineNumber;
                lineData.Type = transitType;
                lineData.Color = raw.LineColor;
                lineData.VehicleCount = raw.VehicleCount;
                lineData.CurrentPassengers = raw.TotalPassengers;
                lineData.WaitingPassengers = raw.WaitingPassengers;
                lineData.Capacity = raw.TotalCapacity;
                lineData.OccupancyPercent = occupancyPercent;
                lineData.MaxOccupancy24h = raw.CachedMax48h;
                lineData.StopCount = raw.StopCount;
                lineData.PassengerHistory = cachedHistoryArray;
                lineData.PassengerTrend = passengerTrend;
                lineData.OneHourTrend = raw.OneHourTrend;
                lineData.MiniHistory = cachedMiniArray;
                lineData.WaitingMiniHistory = cachedWaitingMiniArray;
                lineData.AssignedDepotZoneId = raw.AssignedDepotZoneId;
                lineData.IsDepotZoneEnabled = raw.IsDepotZoneEnabled;

                UpdateSummary(lineData);
            }

            // V443.39 (B-5): verschwundene Linien entfernen (ersetzt das fruehere Clear vor dem Lauf).
            // m_KeysToRemoveCache wird von CleanupOrphanedData (laeuft danach) ohnehin zuerst geleert.
            m_KeysToRemoveCache.Clear();
            foreach (var kv in m_LineDataCache)
            {
                if (kv.Value.SeenGeneration != m_ProcessGeneration)
                    m_KeysToRemoveCache.Add(kv.Key);
            }
            foreach (var staleKey in m_KeysToRemoveCache)
                m_LineDataCache.Remove(staleKey);
            m_KeysToRemoveCache.Clear();
        }

        /// <summary>
        /// V400.3: Cleanup ALL orphaned caches for entities no longer in line data.
        /// Must iterate every cache dictionary — not just CustomLineNumbers.
        /// ECS handles history component cleanup automatically.
        /// </summary>
        private void CleanupOrphanedData()
        {
            m_KeysToRemoveCache.Clear();

            // V400.3: Collect orphaned entities from ALL caches
            foreach (var entity in m_CachedMiniArrays.Keys)
            {
                if (!m_LineDataCache.ContainsKey(entity))
                    m_KeysToRemoveCache.Add(entity);
            }
            foreach (var entity in m_CachedWaitingMiniArrays.Keys)
            {
                if (!m_LineDataCache.ContainsKey(entity) && !m_KeysToRemoveCache.Contains(entity))
                    m_KeysToRemoveCache.Add(entity);
            }
            foreach (var entity in m_CachedHistoryArrays.Keys)
            {
                if (!m_LineDataCache.ContainsKey(entity) && !m_KeysToRemoveCache.Contains(entity))
                    m_KeysToRemoveCache.Add(entity);
            }
            // V413.5: CustomLineNumbers entfernt — ECS Component wird automatisch mit Entity gelöscht

            // Remove from all caches
            foreach (var key in m_KeysToRemoveCache)
            {
                m_CachedMiniArrays.Remove(key);
                m_CachedWaitingMiniArrays.Remove(key);
                m_CachedHistoryArrays.Remove(key);
                // V413.5: m_CustomLineNumbers.Remove entfernt — ECS managed
            }
        }

        // V400.2: GetTransitType removed — job uses TransportLineData.m_TransportType directly

        // ===================================================================
        // V418.95: Transit History (Pattern wie VehicleStatsSystem)
        // ===================================================================

        /// <summary>
        /// V418.95: Findet oder erstellt die Singleton-Entity für Transit-History.
        /// Pattern: Identisch zu VehicleStatsSystem.EnsureHistoryEntity()
        /// </summary>
        private void EnsureTransitHistoryEntity()
        {
            if (m_TransitHistoryEntity != Entity.Null && EntityManager.Exists(m_TransitHistoryEntity))
                return;

            // Versuche existierende Entity zu finden (z.B. aus Savegame)
            if (!m_TransitHistoryQuery.IsEmpty)
            {
                using var entities = m_TransitHistoryQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
                if (entities.Length > 0)
                {
                    // V443.35: Nach HealTransitHistoryZombies (OnGameLoadingComplete) ist hoechstens EINE Entity
                    // in der Query — entities[0] ist damit eindeutig, nicht mehr Query-Reihenfolge-abhaengig.
                    m_TransitHistoryEntity = entities[0];

                    // Stelle sicher dass auch der Marker-Buffer existiert
                    // (für Savegames die vor V418.95 erstellt wurden)
                    if (!EntityManager.HasBuffer<TransitStatsHistoryMarker>(m_TransitHistoryEntity))
                    {
                        EntityManager.AddBuffer<TransitStatsHistoryMarker>(m_TransitHistoryEntity);
                    }
                    return;
                }
            }

            // Neue Entity mit Component + Buffer erstellen
            m_TransitHistoryEntity = EntityManager.CreateEntity();
            EntityManager.AddComponentData(m_TransitHistoryEntity, new TransitStatsHistoryComponent());
            EntityManager.AddBuffer<TransitStatsHistoryMarker>(m_TransitHistoryEntity);
            Mod.LogDebug("[TransitOps] Created transit history entity");
        }

        /// <summary>
        /// V443.35 (M-3): Self-Healing nach dem V442.96-Muster (SyncGroupSystem.CreateOrFindManagerEntity),
        /// identisch zu VehicleStatsSystem.HealHistoryZombies: die Entity mit den MEISTEN Samples (Count)
        /// ueberlebt, alle anderen werden zerstoert — einmalig. Aufruf s. OnGameLoadingComplete.
        /// </summary>
        private void HealTransitHistoryZombies()
        {
            if (m_TransitHistoryQuery.IsEmpty)
                return;

            using var entities = m_TransitHistoryQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
            if (entities.Length <= 1)
                return;

            Entity survivor = Entity.Null;
            int bestCount = -1;
            foreach (var candidate in entities)
            {
                int count = EntityManager.GetComponentData<TransitStatsHistoryComponent>(candidate).Count;
                if (count > bestCount)
                {
                    bestCount = count;
                    survivor = candidate;
                }
            }

            int destroyed = 0;
            foreach (var candidate in entities)
            {
                if (candidate != survivor)
                {
                    EntityManager.DestroyEntity(candidate);
                    destroyed++;
                }
            }

            Mod.LogWarn($"[TransitOps] {entities.Length} transit history entities found (legacy accumulation) — kept Index={survivor.Index} ({bestCount} sample(s)), destroyed {destroyed} zombie history entities");
        }

        /// <summary>
        /// V418.95: Aktualisiert Transit-History basierend auf Spielzeit.
        /// Nur alle 30 Spielminuten wird ein neues Sample hinzugefügt.
        /// </summary>
        private void UpdateTransitHistory()
        {
            EnsureTransitHistoryEntity();

            if (m_TransitHistoryEntity == Entity.Null || !EntityManager.Exists(m_TransitHistoryEntity))
                return;

            try
            {
                // Get normalizedTime (0..1 = 24h Spielzeit)
                float normalizedTime = 0f;
                if (m_TimeSystem != null)
                {
                    try { normalizedTime = m_TimeSystem.normalizedTime; }
                    catch { /* TimeSystem noch nicht ready */ }
                }

                // Fallback: Wenn TimeSystem nicht verfügbar, skip sampling
                bool canSample = normalizedTime > 0f && normalizedTime <= 1f;

                var histComp = EntityManager.GetComponentData<TransitStatsHistoryComponent>(m_TransitHistoryEntity);

                // Prüfe ob Sample-Zeit erreicht (30 Spielminuten)
                bool sampleAdded = false;
                if (canSample && histComp.ShouldSample(normalizedTime))
                {
                    histComp.AddSamples(m_Summary.TotalPassengers, m_Summary.TotalVehicles, normalizedTime);
                    EntityManager.SetComponentData(m_TransitHistoryEntity, histComp);
                    sampleAdded = true;
                }

                // Cache nur aktualisieren wenn nötig (Count geändert oder Sample hinzugefügt)
                if (sampleAdded || histComp.Count != m_LastTransitHistoryCount)
                {
                    m_LastTransitHistoryCount = histComp.Count;
                    m_CachedPassengerHistory = histComp.ToIntArray(ref histComp.PassengerHistory, ref m_CachedPassengerHistory);
                    m_CachedVehicleHistory = histComp.ToIntArray(ref histComp.VehicleHistory, ref m_CachedVehicleHistory);
                }

                // Summary IMMER aktualisieren — verhindert null-Referenzen
                m_Summary.PassengerHistory = m_CachedPassengerHistory;
                m_Summary.VehicleHistory = m_CachedVehicleHistory;
            }
            catch (Exception ex)
            {
                // Entity könnte zwischen Exists-Check und GetComponentData gelöscht worden sein
                Mod.LogError($"[TransitOps] V418.95: Transit history update failed: {ex.Message}");
            }
        }

        private void UpdateSummary(TransitLineData lineData)
        {
            m_Summary.TotalVehicles += lineData.VehicleCount;
            m_Summary.TotalPassengers += lineData.CurrentPassengers;
            m_Summary.TotalCapacity += lineData.Capacity;

            switch (lineData.Type)
            {
                case TransitType.Bus:
                    m_Summary.BusLines++;
                    break;
                case TransitType.Tram:
                    m_Summary.TramLines++;
                    break;
                case TransitType.Subway:
                    m_Summary.SubwayLines++;
                    break;
                case TransitType.Train:
                    m_Summary.TrainLines++;
                    break;
                case TransitType.Ship:
                    m_Summary.ShipLines++;
                    break;
                case TransitType.Airplane:
                    m_Summary.AirLines++;
                    break;
            }
        }

        // V400.2: PackColor removed — job packs color inline

        // Public API for UI Bindings
        public TransitSummary GetSummary() => m_Summary;

        public IEnumerable<TransitLineData> GetAllLines() => m_LineDataCache.Values;

        // V399.9: O(1) lookup from pre-built cache instead of iterating all lines
        public IReadOnlyList<TransitLineData> GetLinesByType(TransitType type)
        {
            // V399.20: On-demand rebuild if cache empty but data exists
            if (m_LinesByTypeCache.Count == 0 && m_LineDataCache.Count > 0)
            {
                RebuildLinesByTypeCache();
            }

            if (m_LinesByTypeCache.TryGetValue(type, out var list))
                return list;
            return Array.Empty<TransitLineData>();
        }

        public TransitLineData GetLine(Entity lineEntity)
        {
            return m_LineDataCache.TryGetValue(lineEntity, out var data) ? data : null;
        }

        /// <summary>
        /// V418.67: Update depot zone fields in cache immediately.
        /// Called from UISystem after ECS component update to avoid 3s stale window.
        /// </summary>
        public void UpdateLineDepotZoneInCache(Entity lineEntity, int zoneId, bool enabled)
        {
            if (m_LineDataCache.TryGetValue(lineEntity, out var lineData))
            {
                lineData.AssignedDepotZoneId = zoneId;
                lineData.IsDepotZoneEnabled = enabled;
                RebuildLinesByTypeCache();
            }
        }

        /// <summary>
        /// V413.5: Set custom line label (persisted in savegame via ECS Component)
        /// </summary>
        public void SetCustomLineNumber(Entity lineEntity, string customNumber)
        {
            // V451.1 (Polish B-9b): Mauer fuer JEDEN Aufrufer mit stale Entity (oeffentliche API) — das AddComponentData
            // unten schreibt im Player-Build ungeprueft in den Chunk-Slot der Entity (Beweis am Entities-Decomp s.
            // UISystem.TransitOperationsBindings.SetLineNumber, der TTE-Aufrufer liest seitdem die Live-Query).
            if (!EntityManager.Exists(lineEntity)) return;
            // V413.5: ECS Component statt Dictionary für Savegame-Persistenz
            if (string.IsNullOrWhiteSpace(customNumber))
            {
                // Leer → Component entfernen (nicht mit leerem String lassen)
                if (EntityManager.HasComponent<LineCustomLabel>(lineEntity))
                {
                    EntityManager.RemoveComponent<LineCustomLabel>(lineEntity);
                }
            }
            else
            {
                var label = new LineCustomLabel(customNumber.Trim());
                if (EntityManager.HasComponent<LineCustomLabel>(lineEntity))
                {
                    EntityManager.SetComponentData(lineEntity, label);
                }
                else
                {
                    EntityManager.AddComponentData(lineEntity, label);
                }
            }

            // V418.67: Update cache entry immediately to avoid 3s stale data
            if (m_LineDataCache.TryGetValue(lineEntity, out var lineData))
            {
                lineData.CustomLineNumber = string.IsNullOrWhiteSpace(customNumber) ? null : customNumber.Trim();
                lineData.HasCustomLabelRaw = false; // V443.39 (B-5): Rohwert beim naechsten Lauf vom Entity nachziehen
                RebuildLinesByTypeCache();
            }
        }

        /// <summary>
        /// V413.5: Get custom line label, or null if not set (uses cached Lookup for performance)
        /// V443.39 (B-5): Seit dem In-Place-Update ohne Aufrufer im 3-s-Lauf (ProcessJobResults vergleicht
        /// den FixedString-Rohwert und ruft GetLabel() nur bei Aenderung). Bleibt als Referenz-Semantik
        /// dieses Vergleichs und als oeffentlicher Einzel-Abruf erhalten.
        /// </summary>
        public string GetCustomLineNumber(Entity lineEntity)
        {
            // V413.5: ECS Component statt Dictionary — verwendet cached Lookup für Performance
            if (m_LineCustomLabelLookup.TryGetComponent(lineEntity, out var label))
            {
                return label.GetLabel();
            }
            return null;
        }

        /// <summary>
        /// V399.11: Set custom line name via game's NameSystem
        /// </summary>
        public bool SetLineName(Entity lineEntity, string newName)
        {
            if (!m_NameSystemValid || m_NameSystem == null)
                return false;
            if (!EntityManager.Exists(lineEntity)) return false; // V451.1 (Polish B-9b): s. SetCustomLineNumber

            try
            {
                m_NameSystem.SetCustomName(lineEntity, newName?.Trim() ?? "");

                // V418.67: Update cache entry immediately to avoid 3s stale data
                if (m_LineDataCache.TryGetValue(lineEntity, out var lineData))
                {
                    lineData.Name = newName?.Trim() ?? "";
                    // V443.39 (B-5): Fallback-Marker entwerten — der naechste Lauf entscheidet neu zwischen
                    // Custom-Name und LineNumber-Fallback (ein leerer Name faellt so wie bisher nach <=3 s
                    // auf die Liniennummer zurueck).
                    lineData.NameIsLineNumber = false;
                    RebuildLinesByTypeCache();
                }

                return true;
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[TransitOps] V399.11: Failed to set line name: {ex.Message}");
                return false;
            }
        }
    }

    // Data structures

    public enum TransitType
    {
        Bus = 0,
        Tram = 1,
        Subway = 2,
        Train = 3,
        Ship = 4,
        Airplane = 5
    }

    // V400: LineHistoryData and MiniHistoryData removed — replaced by TransitHistoryComponent (ECS)

    public class TransitLineData
    {
        public Entity Entity;
        public string Name;
        public int LineNumber; // V392: The actual route number
        public string CustomLineNumber; // V399.11: TTE custom number (null = use LineNumber)
        public TransitType Type;
        public uint Color;
        public int VehicleCount;
        public int CurrentPassengers;
        public int WaitingPassengers; // V399.11: Waiting at stops
        public int Capacity;
        public float OccupancyPercent;
        public int MaxOccupancy24h;
        public int StopCount;
        public int[] PassengerHistory;
        public float PassengerTrend; // V397: Trend % vs oldest history entry
        public float OneHourTrend; // V399: Trend % vs 60 minutes ago (from miniHistory)
        public int[] MiniHistory; // V398.8: 60-minute mini history (5-min intervals)
        public int[] WaitingMiniHistory; // V399.11: Waiting passengers mini history
        public int AssignedDepotZoneId; // V400.32: Depot zone assignment (0 = none)
        public bool IsDepotZoneEnabled; // V400.56: Per-line depot zone toggle

        // V443.39 (B-5 Perf): Buchhaltung fuer das In-Place-Update in TransitOperationsSystem.ProcessJobResults
        // (nur dort und in den Setter-Pfaden SetLineName/SetCustomLineNumber geschrieben, nie ins JSON).
        // SeenGeneration: Stempel des letzten ProcessJobResults-Laufs, der die Linie gesehen hat — Eintraege
        //   mit aelterem Stempel sind verschwundene/ungueltige Linien und werden nach dem Lauf entfernt.
        // NameIsLineNumber: Name ist der LineNumber.ToString()-Fallback (kein Custom-Name) — der String wird
        //   dann nur bei Nummernwechsel neu allokiert. Setter-Pfade setzen false (naechster Lauf entscheidet neu).
        // CustomLabelRaw/HasCustomLabelRaw: FixedString-Rohwert hinter CustomLineNumber — Vergleich ohne
        //   Allokation, GetLabel() (= ToString) nur bei Aenderung.
        internal uint SeenGeneration;
        internal bool NameIsLineNumber;
        internal FixedString64Bytes CustomLabelRaw;
        internal bool HasCustomLabelRaw;
    }

    public class TransitSummary
    {
        public int TotalLines;
        public int TotalVehicles;
        public int TotalPassengers;
        public int TotalCapacity;
        public int BusLines;
        public int TramLines;
        public int SubwayLines;
        public int TrainLines;
        public int ShipLines;
        public int AirLines;

        // V418.95: History Arrays für Übersicht-Tab
        public int[] PassengerHistory = System.Array.Empty<int>();
        public int[] VehicleHistory = System.Array.Empty<int>();

        public float TotalOccupancyPercent => TotalCapacity > 0
            ? (float)TotalPassengers / TotalCapacity * 100f
            : 0f;
    }
}
