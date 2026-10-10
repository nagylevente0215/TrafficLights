using System;
using Unity.Entities;
using Unity.Collections;
using Game;
using Game.Common;
using Game.Vehicles;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Colossal.Entities;  // V418.45: For EntitiesExtensions (TryGetBuffer)
using Colossal.Serialization.Entities;  // V418.85: For Purpose in OnGameLoadingComplete
using Game.Buildings;     // V418.45: For BuildingUtils, Efficiency
using Game.Net;           // V418.48: For Road, Edge, NetCondition
using Unity.Burst;
using Unity.Burst.Intrinsics; // V443.39 (B-3): v128 in IJobChunk.Execute (TrafficFlowSumJob)
using Unity.Jobs;
using Unity.Mathematics;  // V418.48: For float2 in NetCondition.m_Wear
using C2VM.TrafficToolEssentials.Components;  // V418.51: For VehicleStatsHistoryComponent

namespace C2VM.TrafficToolEssentials.Systems.Transit
{
    /// <summary>
    /// V418.32: Raw data collected by Burst job.
    /// Blittable struct — no managed types!
    /// </summary>
    public struct VehicleStatsRawData
    {
        public int PassengerCount;
        public int CargoAmount;
        public byte VehicleType;    // 0=PKW, 1=LKW, 2=Taxi
        public byte IsImport;       // V418.43: 1=Owner is OutsideConnection
        public byte IsExport;       // 1=Target is OutsideConnection
        public byte IsTrailer;      // 1=has CarTrailer
    }

    /// <summary>
    /// V418.32: Burst-compiled job for vehicle stats collection.
    /// </summary>
    [BurstCompile]
    public struct CollectVehicleStatsJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Entity> VehicleEntities;

        [ReadOnly] public ComponentLookup<Game.Vehicles.PersonalCar> PersonalCarLookup;
        [ReadOnly] public ComponentLookup<Game.Vehicles.Taxi> TaxiLookup;
        [ReadOnly] public ComponentLookup<Game.Vehicles.DeliveryTruck> DeliveryTruckLookup;
        [ReadOnly] public ComponentLookup<Game.Vehicles.CarTrailer> CarTrailerLookup;
        [ReadOnly] public ComponentLookup<Game.Common.Target> TargetLookup;
        [ReadOnly] public ComponentLookup<Game.Common.Owner> OwnerLookup;  // V418.43: Für Import/Export
        [ReadOnly] public ComponentLookup<Game.Objects.OutsideConnection> OutsideConnectionLookup;

        [ReadOnly] public BufferLookup<Game.Vehicles.Passenger> PassengerLookup;
        // V443.22: ResourcesLookup ENTFERNT (write-only, nie in Execute gelesen — CS0414 schweigt bei non-const)

        [WriteOnly] public NativeArray<VehicleStatsRawData> Results;

        public void Execute(int index)
        {
            var entity = VehicleEntities[index];
            var result = new VehicleStatsRawData();

            bool isPKW = PersonalCarLookup.HasComponent(entity);
            bool isTaxi = TaxiLookup.HasComponent(entity);
            // V418.44: TryGetComponent statt HasComponent - spart redundanten Lookup später
            bool isTruck = DeliveryTruckLookup.TryGetComponent(entity, out var deliveryTruck);
            bool isTrailer = CarTrailerLookup.HasComponent(entity);

            if (isTrailer)
            {
                result.IsTrailer = 1;
                Results[index] = result;
                return;
            }

            if (isPKW) result.VehicleType = 0;
            else if (isTruck) result.VehicleType = 1;
            else if (isTaxi) result.VehicleType = 2;
            else
            {
                Results[index] = result;
                return;
            }

            if ((isPKW || isTaxi) && PassengerLookup.TryGetBuffer(entity, out var passengers))
            {
                result.PassengerCount = passengers.Length;
            }

            if (isTruck)
            {
                // V418.44: deliveryTruck bereits aus TryGetComponent oben verfügbar
                result.CargoAmount = deliveryTruck.m_Amount;

                // V418.43: Korrekte Import/Export Logik
                // Import: Owner ist OutsideConnection (LKW kommt von außen)
                // Export: Target ist OutsideConnection (LKW fährt nach außen)
                bool isImport = false;
                bool isExport = false;

                if (OwnerLookup.TryGetComponent(entity, out var owner) &&
                    owner.m_Owner != Entity.Null &&
                    OutsideConnectionLookup.HasComponent(owner.m_Owner))
                {
                    isImport = true;
                }

                if (TargetLookup.TryGetComponent(entity, out var target) &&
                    target.m_Target != Entity.Null &&
                    OutsideConnectionLookup.HasComponent(target.m_Target))
                {
                    isExport = true;
                }

                if (isImport) result.IsImport = 1;
                if (isExport) result.IsExport = 1;
            }

            Results[index] = result;
        }
    }

    /// <summary>
    /// V443.39 (B-3 Perf): Burst-Chunk-Job fuer das Traffic-Flow-Tagesmittel — ersetzt die managed Schleife
    /// (ToEntityArray + ComponentLookup.TryGetComponent je Road; ~30k Roads = 3-5 ms alle 10 s) durch einen
    /// linearen Chunk-Scan ueber Game.Net.Road. Laeuft synchron im 10-s-Pfad von UpdateTrafficFlow
    /// (Schedule(base.Dependency).Complete(), Muster CollectVehicleStatsJob/V418.35).
    /// Formel unveraendert zur bisherigen Schleife und zur Formel-Quelle (Decomp NetUtils.cs:757-762):
    ///   dur = dur0 + dur1; dist = dist0 + dist1; w = csum(dist) (Strassen ohne Fahrleistung fallen raus);
    ///   flowSpeed = select(0, saturate(dist / dur), dur > 0.001); avgFlow = csum(flowSpeed) / 4;
    ///   Sigma(avgFlow * w) und Sigma(w) als double — Chunk fuer Chunk in Query-Reihenfolge, also dieselbe
    ///   Additionsfolge wie die alte ToEntityArray-Schleife. (Bit-Gleichheit Burst-vs-Mono gilt im Rahmen
    ///   des Burst-Default-FloatMode = Strict; das Endergebnis ist ein gerundeter 0..100-Prozentwert.)
    /// Bewusst single-threaded (IJobChunk.Schedule, nicht ScheduleParallel): zwei Akkumulatoren in EINEM
    /// NativeArray, kein Merge, keine Atomics — der Scan ist auch so um Groessenordnungen schneller.
    /// </summary>
    [BurstCompile]
    public struct TrafficFlowSumJob : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<Road> m_RoadType;

        /// <summary>[0] = Sigma(avgFlow * w), [1] = Sigma(w); vom Aufrufer genullt, Laenge 2.</summary>
        public NativeArray<double> m_Sums;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<Road> roads = chunk.GetNativeArray(ref m_RoadType);
            double sumWeightedFlow = m_Sums[0];
            double sumWeight = m_Sums[1];
            for (int i = 0; i < roads.Length; i++)
            {
                Road road = roads[i];

                // Decomp NetUtils.cs:757: dur = dur0 + dur1, dist = dist0 + dist1
                float4 dur = road.m_TrafficFlowDuration0 + road.m_TrafficFlowDuration1;
                float4 dist = road.m_TrafficFlowDistance0 + road.m_TrafficFlowDistance1;

                // Gewicht = tageskumulierte Fahrleistung (leere Strassen fallen raus)
                float w = math.csum(dist);
                if (w < 0.001f) continue;

                // Decomp NetUtils.cs:760-762: flowSpeed = saturate(dist / dur)
                // Guard: dur <= 0 => flowSpeed = 0 (kein Verkehr = kein Fluss)
                float4 flowSpeed = math.select(float4.zero, math.saturate(dist / dur), dur > 0.001f);

                // Tagesmittel (csum / 4 Buckets)
                float avgFlow = math.csum(flowSpeed) / 4f;
                sumWeightedFlow += avgFlow * w;
                sumWeight += w;
            }
            m_Sums[0] = sumWeightedFlow;
            m_Sums[1] = sumWeight;
        }
    }

    /// <summary>
    /// V418.34: Burst-compiled aggregation job.
    /// Runs synchronously via .Run() but with Burst optimization (~10x faster).
    /// CompileSynchronously ensures Burst compilation before first use (no managed fallback).
    /// </summary>
    [BurstCompile(CompileSynchronously = true)]
    public struct AggregateVehicleStatsJob : IJob
    {
        [ReadOnly] public NativeArray<VehicleStatsRawData> Results;
        [WriteOnly] public NativeArray<int> Aggregates;  // Length = 8

        // Index mapping:
        // 0 = personalCars, 1 = taxis, 2 = trucks
        // 3 = trucksImport, 4 = trucksExport, 5 = trucksIntern
        // 6 = passengersEnRoute, 7 = cargoLoad (raw, before /1000)

        public void Execute()
        {
            int personalCars = 0, taxis = 0, trucks = 0;
            int trucksImport = 0, trucksExport = 0, trucksIntern = 0;
            int passengersEnRoute = 0, cargoLoad = 0;

            for (int i = 0; i < Results.Length; i++)
            {
                var r = Results[i];

                if (r.IsTrailer == 1) continue;

                switch (r.VehicleType)
                {
                    case 0: // PKW
                        personalCars++;
                        // V418.36: +1 für Fahrer, da Passenger Buffer nur Mitfahrer enthält
                        passengersEnRoute += 1 + r.PassengerCount;
                        break;

                    case 1: // LKW
                        trucks++;
                        cargoLoad += r.CargoAmount;

                        // V418.43: Korrekte Import/Export/Intern Zählung
                        if (r.IsImport == 1)
                            trucksImport++;
                        else if (r.IsExport == 1)
                            trucksExport++;
                        else
                            trucksIntern++;
                        break;

                    case 2: // Taxi
                        taxis++;
                        // V418.36: +1 für Fahrer
                        passengersEnRoute += 1 + r.PassengerCount;
                        break;
                }
            }

            Aggregates[0] = personalCars;
            Aggregates[1] = taxis;
            Aggregates[2] = trucks;
            Aggregates[3] = trucksImport;
            Aggregates[4] = trucksExport;
            Aggregates[5] = trucksIntern;
            Aggregates[6] = passengersEnRoute;
            Aggregates[7] = cargoLoad;
        }
    }

    /// <summary>
    /// V381/V397: Vehicle Stats System - Tracks active vehicles by type
    /// V397: Added service vehicle queries, per-category history, trend calculation
    /// </summary>
    [UpdateInGroup(typeof(SimulationSystemGroup))]
    public partial class VehicleStatsSystem : GameSystemBase
    {
        // V442.41 (Logging-Clean-up): eigener "Mod"-Logger (Logs/Mod.log) entfernt — alles ueber Mod.Log* (s. TransitOperationsSystem).

        // Queries
        private EntityQuery m_PersonalCarQuery;
        private EntityQuery m_TaxiQuery;
        private EntityQuery m_DeliveryTruckQuery;

        // V397: Service vehicle queries
        private EntityQuery m_AmbulanceQuery;
        private EntityQuery m_HearseQuery;
        private EntityQuery m_GarbageTruckQuery;
        private EntityQuery m_MaintenanceVehicleQuery;
        private EntityQuery m_PoliceCarQuery;
        private EntityQuery m_FireEngineQuery;

        // V414.0: Additional vehicle queries
        private EntityQuery m_PostVanQuery;
        private bool m_PostVanQueryValid = false;

        // V418.93: Bicycle + E-Scooter Query
        private EntityQuery m_BicycleQuery;
        private bool m_BicycleQueryValid = false;

        // V418.45: Service Building Queries for Fleet Size
        private EntityQuery m_HospitalBuildingQuery;
        private EntityQuery m_DeathcareBuildingQuery;
        private EntityQuery m_PoliceBuildingQuery;
        private EntityQuery m_FireBuildingQuery;
        private EntityQuery m_GarbageBuildingQuery;
        private EntityQuery m_MaintenanceBuildingQuery;
        private EntityQuery m_PostBuildingQuery;
        private bool m_FleetQueriesValid = false;
        private bool m_FleetDebugLogged = false; // V426.112 DEBUG

        // V422.27: m_*Fleet Felder, FLEET_UPDATE_INTERVAL, m_FleetUpdatePhase entfernt
        // Fleet-Berechnung läuft jetzt über CountOwnedVehiclesForBuildings (V422.25)

        // V416.0: Parked vehicles query
        private EntityQuery m_ParkedCarQuery;
        private EntityQuery m_ParkedPersonalCarQuery;  // V418.36: Nur geparkte PKW
        private EntityQuery m_CarTrailerQuery;  // V418.39: Trailer für Cargo

        // V418.32: Burst job lookups
        private ComponentLookup<Game.Vehicles.PersonalCar> m_PersonalCarLookup;
        private ComponentLookup<Game.Vehicles.Taxi> m_TaxiLookup;
        private ComponentLookup<Game.Vehicles.DeliveryTruck> m_DeliveryTruckLookup;
        private ComponentLookup<Game.Vehicles.CarTrailer> m_CarTrailerLookup;
        private ComponentLookup<Game.Common.Target> m_TargetLookup;
        private ComponentLookup<Game.Common.Owner> m_OwnerLookup;  // V418.43
        private ComponentLookup<Game.Objects.OutsideConnection> m_OutsideConnectionLookup;
        private BufferLookup<Game.Vehicles.Passenger> m_PassengerLookup;
        // V422.25b: OwnedVehicle/Car Lookups entfernt

        // V418.32: Combined query for all active vehicles (PKW + LKW + Taxi)
        private EntityQuery m_AllActiveVehiclesQuery;

        // V418.48/49: Road Condition (Round Robin)
        private EntityQuery m_RoadConditionQuery;
        private float m_LastRoadConditionTime = 0f;
        private int m_CachedRoadCondition = 100;
        private ComponentLookup<NetCondition> m_NetConditionLookup;
        // V418.49: Round Robin state
        private NativeArray<Entity> m_RoadConditionEntities;
        private int m_RoadConditionBatchIndex = 0;
        private double m_RoadConditionPartialWear = 0;
        private int m_RoadConditionPartialCount = 0;
        private bool m_RoadConditionInProgress = false;

        // V443.18: Traffic Flow (gewichtetes Tagesmittel ueber alle Roads)
        private EntityQuery m_TrafficFlowQuery;
        private float m_LastTrafficFlowTime = 0f;
        private int m_CachedTrafficFlow = -1; // -1 = keine Daten (ehrlicher No-Data-Zustand)
        // V443.39 (B-3): Chunk-TypeHandle + persistente Akkumulatoren (Laenge 2) fuer TrafficFlowSumJob —
        // ersetzt m_RoadLookup + ToEntityArray der managed Schleife. Dispose in OnDestroy.
        private ComponentTypeHandle<Road> m_RoadTypeHandle;
        private NativeArray<double> m_TrafficFlowSums;
        // V443.18: Prefab-basierte Schwellen (aus InfoviewNetStatusData, wie FlowRiversSystem)
        private EntityQuery m_NetStatusQuery;
        private float m_TrafficFlowRangeMin = -1f; // -1 = noch nicht geladen
        private float m_TrafficFlowRangeMax = -1f;

        // V418.35: Removed Two-Phase fields (caused memory leak with TempJob + 2s interval)
        // Now using Schedule().Complete() in same frame - Burst makes this fast enough

        // V418.34: Persistent array for aggregation results (avoids per-frame allocation)
        private NativeArray<int> m_AggregateResults;

        // V397: Track which service queries are valid (some may not compile with certain game versions)
        private bool m_ServiceQueriesValid = false;

        // Cached stats
        private VehicleStats m_Stats = new VehicleStats();
        private float m_LastUpdateTime = 0f;
        private const float UPDATE_INTERVAL = 2.0f; // Update every 2 seconds
        private float m_LastFleetUpdateTime = 0f; // V443.22: Fleet-Drossel (Gebaeude-Queries alle ~10s statt 2s)

        // V418.49: Road Condition Round Robin
        private const int ROAD_CONDITION_BATCH_SIZE = 2000;

        // V399.18: Only update when UI is visible
        private bool m_PanelVisible = false;
        public void SetPanelVisible(bool visible)
        {
            bool wasHidden = !m_PanelVisible;
            m_PanelVisible = visible;

            if (visible && wasHidden)
            {
                // V418.32: Force immediate job schedule by resetting last update time
                // Next OnUpdate() will schedule the job
                m_LastUpdateTime = 0f;
                m_FleetDebugLogged = false; // V426.112 DEBUG: re-log on next panel open
            }
        }

        // V397: History for 24h charts — total + per-category
        // V418.51: History jetzt in ECS-Komponente (persistent)
        private EntityQuery m_HistoryQuery;
        private Entity m_HistoryEntity = Entity.Null;
        private TimeSystem m_TimeSystem;

        // Cached arrays für Frontend (vermeidet Allokation pro Frame)
        private int[] m_CachedTotalHistory = System.Array.Empty<int>();
        private int[] m_CachedCarHistory = System.Array.Empty<int>();
        private int[] m_CachedTruckHistory = System.Array.Empty<int>();
        private int[] m_CachedTaxiHistory = System.Array.Empty<int>();
        private int[] m_CachedServiceHistory = System.Array.Empty<int>();

        // V418.52: Cache-Invalidation — nur ToIntArray wenn Count sich ändert
        private byte m_LastHistoryCount = 0;

        protected override void OnCreate()
        {
            base.OnCreate();

            // Personal cars (exclude parked)
            m_PersonalCarQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Car>(),
                    ComponentType.ReadOnly<Game.Vehicles.PersonalCar>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
                }
            });

            // Taxis (exclude parked)
            m_TaxiQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Car>(),
                    ComponentType.ReadOnly<Game.Vehicles.Taxi>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
                }
            });

            // Delivery trucks
            m_DeliveryTruckQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Car>(),
                    ComponentType.ReadOnly<Game.Vehicles.DeliveryTruck>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            // V397: Service vehicle queries — wrapped in try-catch in case types aren't available
            try
            {
                // V445.1 (P-6): None = Helicopter — Helikopter tragen dieselbe Fahrzeug-Komponente
                // (Decomp HospitalAISystem.cs:259), aber die Flotte (UpdateFleetSizes) summiert NUR
                // m_AmbulanceCapacity — Helikopter haben eigene Kapazitaetsfelder. Ohne den Ausschluss
                // kann die Kachel aktiv/Flotte > 100 % zeigen, sobald ein Helikopter fliegt.
                m_AmbulanceQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.Ambulance>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Game.Vehicles.Helicopter>() }
                });

                m_HearseQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.Hearse>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
                });

                m_GarbageTruckQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.GarbageTruck>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
                });

                m_MaintenanceVehicleQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.MaintenanceVehicle>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
                });

                // V445.1 (P-6): None = Helicopter (Decomp PoliceStationAISystem.cs:213, s. Ambulance-Kommentar oben)
                m_PoliceCarQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.PoliceCar>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Game.Vehicles.Helicopter>() }
                });

                // V445.1 (P-6): None = Helicopter (Decomp FireStationAISystem.cs:194, s. Ambulance-Kommentar oben)
                m_FireEngineQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.FireEngine>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Game.Vehicles.Helicopter>() }
                });

                m_ServiceQueriesValid = true;
                Mod.LogDebug("[VehicleStats] Service vehicle queries created");
            }
            catch (Exception ex)
            {
                m_ServiceQueriesValid = false;
                Mod.LogWarn($"[VehicleStats] V397: Service vehicle queries failed (game version issue?): {ex.Message}");
            }

            // V414.0: PostVan query (separate try-catch)
            try
            {
                m_PostVanQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.PostVan>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
                });
                m_PostVanQueryValid = true;
                Mod.LogDebug("[VehicleStats] PostVan query created");
            }
            catch (Exception ex)
            {
                m_PostVanQueryValid = false;
                Mod.LogWarn($"[VehicleStats] V414.0: PostVan query failed: {ex.Message}");
            }

            // V418.93: Bicycle + E-Scooter query (requires Bike Patch 1.4.2f1+)
            try
            {
                m_BicycleQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Vehicles.Bicycle>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>() }
                });
                m_BicycleQueryValid = true;
                Mod.LogDebug("[VehicleStats] Bicycle query created");
            }
            catch (Exception ex)
            {
                m_BicycleQueryValid = false;
                Mod.LogWarn($"[VehicleStats] V418.93: Bicycle query failed (pre-Bike-Patch savegame?): {ex.Message}");
            }

            // V418.45: Service Building Queries for Fleet Size calculation
            try
            {
                // V426.118: Owner-Exclude filtert Upgrade/Extension-Entities (wie DepotZoneSystem:175)
                m_HospitalBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.Hospital>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_DeathcareBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.DeathcareFacility>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_PoliceBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.PoliceStation>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_FireBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.FireStation>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_GarbageBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.GarbageFacility>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_MaintenanceBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.MaintenanceDepot>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_PostBuildingQuery = GetEntityQuery(new EntityQueryDesc
                {
                    All = new ComponentType[] { ComponentType.ReadOnly<Game.Buildings.PostFacility>(), ComponentType.ReadOnly<PrefabRef>() },
                    None = new ComponentType[] { ComponentType.ReadOnly<Deleted>(), ComponentType.ReadOnly<Temp>(), ComponentType.ReadOnly<Owner>() }
                });

                m_FleetQueriesValid = true;
                Mod.LogDebug("[VehicleStats] Service building queries for Fleet Size created");
            }
            catch (Exception ex)
            {
                m_FleetQueriesValid = false;
                Mod.LogWarn($"[VehicleStats] V418.45: Service building queries failed: {ex.Message}");
            }

            // V416.0: Parked vehicles (alle geparkten Autos)
            m_ParkedCarQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Car>(),
                    ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            Mod.LogDebug("[VehicleStats] ParkedCar query created");

            // V418.36: Query nur für geparkte PKW (für korrekte PKW-Card Anzeige)
            m_ParkedPersonalCarQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Car>(),
                    ComponentType.ReadOnly<Game.Vehicles.ParkedCar>(),
                    ComponentType.ReadOnly<Game.Vehicles.PersonalCar>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });
            Mod.LogDebug("[VehicleStats] ParkedPersonalCar query created");

            // V418.39: Separate query for trailers (they carry the cargo, not the trucks!)
            m_CarTrailerQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.CarTrailer>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            // V418.32: Combined query for Burst job (all active vehicles)
            m_AllActiveVehiclesQuery = GetEntityQuery(new EntityQueryDesc
            {
                Any = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.PersonalCar>(),
                    ComponentType.ReadOnly<Game.Vehicles.DeliveryTruck>(),
                    ComponentType.ReadOnly<Game.Vehicles.Taxi>()
                },
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Game.Vehicles.Car>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
                }
            });

            // V418.48: Debug - Road Condition Query
            m_RoadConditionQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Road>(),
                    ComponentType.ReadOnly<Edge>(),
                    ComponentType.ReadOnly<NetCondition>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>()
                }
            });

            // V418.48: Initialize lookup
            m_NetConditionLookup = GetComponentLookup<NetCondition>(true);

            // V443.18: Traffic Flow Query — Road + Edge + Aggregated, Exclude Native/Deleted/Temp
            // Native-Ausschluss haelt Map-Rand-Autobahnen raus (gleiche Grundgesamtheit wie Vanilla)
            m_TrafficFlowQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[]
                {
                    ComponentType.ReadOnly<Road>(),
                    ComponentType.ReadOnly<Edge>(),
                    ComponentType.ReadOnly<Game.Net.Aggregated>()
                },
                None = new ComponentType[]
                {
                    ComponentType.ReadOnly<Deleted>(),
                    ComponentType.ReadOnly<Temp>(),
                    ComponentType.ReadOnly<Game.Common.Native>()
                }
            });
            m_RoadTypeHandle = GetComponentTypeHandle<Road>(true); // V443.39 (B-3): Chunk-Scan statt Lookup

            // V443.18: Prefab-Query fuer Traffic Flow Schwellen (InfoviewNetStatusData)
            m_NetStatusQuery = GetEntityQuery(ComponentType.ReadOnly<Game.Prefabs.InfoviewNetStatusData>());

            // V418.51: History-Komponente Query + TimeSystem
            m_HistoryQuery = GetEntityQuery(ComponentType.ReadWrite<VehicleStatsHistoryComponent>());
            m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();

            // V418.32: Initialize job lookups
            m_PersonalCarLookup = GetComponentLookup<Game.Vehicles.PersonalCar>(true);
            m_TaxiLookup = GetComponentLookup<Game.Vehicles.Taxi>(true);
            m_DeliveryTruckLookup = GetComponentLookup<Game.Vehicles.DeliveryTruck>(true);
            m_CarTrailerLookup = GetComponentLookup<Game.Vehicles.CarTrailer>(true);
            m_TargetLookup = GetComponentLookup<Game.Common.Target>(true);
            m_OwnerLookup = GetComponentLookup<Game.Common.Owner>(true);  // V418.43
            m_OutsideConnectionLookup = GetComponentLookup<Game.Objects.OutsideConnection>(true);
            m_PassengerLookup = GetBufferLookup<Game.Vehicles.Passenger>(true);
            // V422.25b: OwnedVehicle/Car Init entfernt

            // V418.34: Persistent array for Burst aggregation (8 counters)
            m_AggregateResults = new NativeArray<int>(8, Allocator.Persistent);

            Mod.LogDebug("[VehicleStats] Burst job lookups + aggregation array initialized");

            Mod.LogDebug("[VehicleStats] V397: VehicleStatsSystem created"); // V442.41: Boot-Spur = DEBUG
        }

        /// <summary>
        /// V418.90: Reset cached state when a different savegame is loaded.
        ///
        /// WICHTIG: m_FleetQueriesValid/m_ServiceQueriesValid werden NICHT zurückgesetzt!
        /// Diese Flags bedeuten "Query wurde in OnCreate erstellt" — sie auf false setzen
        /// würde die Queries permanent deaktivieren bis zum Spielneustart!
        /// </summary>

        // V422.15: Entity-Cleanup VOR dem Laden — verhindert ChunkStore-Overflow bei Doppel-Laden
        protected override void OnGamePreload(Purpose purpose, GameMode mode)
        {
            base.OnGamePreload(purpose, mode);

            if (purpose == Purpose.LoadGame || purpose == Purpose.NewGame)
            {
                if (m_HistoryEntity != Entity.Null && EntityManager.Exists(m_HistoryEntity))
                {
                    EntityManager.DestroyEntity(m_HistoryEntity);
                    Mod.LogDebug("[VehicleStats] V422.15: Destroyed history entity in OnGamePreload");
                }
                m_HistoryEntity = Entity.Null;
            }
        }

        protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
        {
            base.OnGameLoadingComplete(purpose, mode);

            // ═══════════════════════════════════════════════════════════════
            // CRITICAL: Dispose NativeArrays BEFORE reset to prevent memory leak!
            // ═══════════════════════════════════════════════════════════════
            if (m_RoadConditionEntities.IsCreated)
                m_RoadConditionEntities.Dispose();

            // ═══════════════════════════════════════════════════════════════
            // Road Condition Round Robin State — MUST reset to prevent stale entity access
            // ═══════════════════════════════════════════════════════════════
            m_RoadConditionInProgress = false;
            m_RoadConditionBatchIndex = 0;
            m_RoadConditionPartialWear = 0;
            m_RoadConditionPartialCount = 0;
            m_LastRoadConditionTime = 0f;  // Allow immediate recalc
            m_CachedRoadCondition = 100;   // Safe default

            // V443.18: Traffic Flow reset
            m_LastTrafficFlowTime = 0f;
            m_CachedTrafficFlow = -1;
            m_TrafficFlowRangeMin = -1f; // erzwingt Neuladen der Prefab-Schwellen
            m_TrafficFlowRangeMax = -1f;

            // ═══════════════════════════════════════════════════════════════
            // Fleet Update State — Reset timers only, NOT validity flags!
            // V418.90: m_FleetQueriesValid/m_ServiceQueriesValid NICHT resetten!
            // ═══════════════════════════════════════════════════════════════
            // V422.27: m_FleetUpdatePhase entfernt (V422.25)
            m_LastFleetUpdateTime = 0f; // V443.22: Fleet-Drossel nach Load sofort ausfuehren

            // ═══════════════════════════════════════════════════════════════
            // History Entity — DESTROY old entity to prevent bleeding between saves!
            //
            // V418.92 FIX: Die alte Entity muss zerstört werden, nicht nur die Referenz nullen.
            // Sonst findet die Query in EnsureHistoryEntity() die alte Entity wieder
            // und zeigt Daten vom vorherigen Spielstand an.
            //
            // ARCHITEKTUR-SICHERHEIT:
            // - m_HistoryEntity enthält die ALTE Entity-ID (Index+Version)
            // - Die deserialisierte Entity (falls vorhanden) hat eine ANDERE Entity-ID
            // - EntityManager.Exists() prüft BEIDE Felder (Index UND Version)
            // - Selbst bei Index-Recycling: Version ist unterschiedlich → Exists() = false
            //
            // Gleiches Pattern wie SyncGroupSystem.ResetForNewGame() (Zeilen 198-203)
            // ═══════════════════════════════════════════════════════════════
            if (m_HistoryEntity != Entity.Null && EntityManager.Exists(m_HistoryEntity))
            {
                EntityManager.DestroyEntity(m_HistoryEntity);
                Mod.LogDebug("[VehicleStats] V418.92: Destroyed old history entity to prevent data bleeding");
            }
            m_HistoryEntity = Entity.Null;
            m_LastHistoryCount = 0;

            // V443.35 (M-3, Persistierungs-Audit): ZOMBIE-SELF-HEALING fuer die History-Singleton-Entity —
            // dieselbe Klasse wie der V442.96-Manager-Fund ("8 manager entities found"): Saves aus der Zeit
            // VOR dem V422.15-Preload-Destroy koennen je Session eine weitere History-Entity akkumuliert
            // haben; Preload (:654) und der V418.92-Block oben raeumen nur die EIGENE Runtime-Referenz ab,
            // nie deserialisierte Alt-Bestaende. EnsureHistoryEntity nimmt entities[0] — Query-Reihenfolge-
            // abhaengig, d.h. der Chart konnte zwischen Loads zwischen verschiedenen Historien springen.
            // Zeitpunkt bewusst HIER und nicht im Preload: onGamePreload feuert VOR dem Deserialize (Decomp
            // GameManager.cs:1023, dort existieren die Zombies noch nicht), onGameLoadingComplete danach (:1126);
            // die Runtime-Referenz ist hier bereits Entity.Null, EnsureHistoryEntity findet danach nur den
            // Ueberlebenden. Kein Schema-Bump (reine Runtime-Bereinigung, Save wird beim naechsten Speichern sauber).
            HealHistoryZombies();

            // Reset cached history arrays
            m_CachedTotalHistory = System.Array.Empty<int>();
            m_CachedCarHistory = System.Array.Empty<int>();
            m_CachedTruckHistory = System.Array.Empty<int>();
            m_CachedTaxiHistory = System.Array.Empty<int>();
            m_CachedServiceHistory = System.Array.Empty<int>();

            // ═══════════════════════════════════════════════════════════════
            // General State
            // ═══════════════════════════════════════════════════════════════
            m_Stats = new VehicleStats();
            m_Stats.RoadCondition = m_CachedRoadCondition; // V443.22: Cached Default (100) sofort uebernehmen — sonst zeigt Frontend 0% rot bis zur ersten FinalizeRoadCondition
            m_Stats.TrafficFlow = -1; // V443.18: -1 = "keine Daten" (sonst zeigt Frontend 0% statt --)
            m_LastUpdateTime = 0f;

            Mod.LogDebug($"[VehicleStats] V418.90: State reset for savegame load (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)
        }

        /// <summary>
        /// V418.32: Cleanup pending job on system destruction.
        /// </summary>
        protected override void OnDestroy()
        {
            // V418.35: Only persistent array needs cleanup (no more Two-Phase)
            if (m_AggregateResults.IsCreated) m_AggregateResults.Dispose();
            // V443.39 (B-3): Akkumulatoren des TrafficFlowSumJob (der Job laeuft immer synchron zu Ende —
            // kein Complete-vor-Dispose noetig, der Handle ist nach UpdateTrafficFlow stets complete).
            if (m_TrafficFlowSums.IsCreated) m_TrafficFlowSums.Dispose();

            // V418.49: Dispose Road Condition entities if still allocated
            if (m_RoadConditionEntities.IsCreated)
                m_RoadConditionEntities.Dispose();

            base.OnDestroy();
        }

        protected override void OnUpdate()
        {
            float currentTime = (float)SystemAPI.Time.ElapsedTime;

            // V418.35: Simple interval check - no Two-Phase needed
            if (currentTime - m_LastUpdateTime < UPDATE_INTERVAL)
                return;

            m_LastUpdateTime = currentTime;

            // V442.80 (H-1, Sprint-6-Befund endlich umgesetzt): Bei GESCHLOSSENEM Panel nur
            // aggregieren, wenn die persistente 30-Spielminuten-History ein Sample braucht —
            // vorher liefen ToEntityArray ueber ALLE Fahrzeuge + synchroner Burst-Job +
            // 7 Service-Query-Scans alle 2s komplett ins Leere (m_PanelVisible war seit
            // V399.18 deklariert, wurde hier aber nie geprueft). FAIL-OPEN: bei fehlender
            // History-Entity oder unklarer Spielzeit wird aggregiert (History kann nie
            // verhungern). Panel offen: volle 2s-Kadenz fuer Live-Stats.
            // NACH dem m_LastUpdateTime-Stempel: der Gate-Check selbst laeuft so hoechstens
            // alle UPDATE_INTERVAL (2s), nie pro Frame; das 30-min-Sample verschiebt sich
            // dadurch um maximal 2s — irrelevant.
            if (!m_PanelVisible && !IsHistorySampleDue())
                return;

            // Update all lookups
            m_PersonalCarLookup.Update(this);
            m_TaxiLookup.Update(this);
            m_DeliveryTruckLookup.Update(this);
            m_CarTrailerLookup.Update(this);
            m_TargetLookup.Update(this);
            m_OwnerLookup.Update(this);  // V418.43
            m_OutsideConnectionLookup.Update(this);
            m_PassengerLookup.Update(this);
            // V422.25b: OwnedVehicle/Car Update entfernt

            // V418.35: Single-frame execution - Schedule().Complete() with immediate Dispose
            // Burst-compiled job is fast enough (~0.05ms for 50k vehicles)
            NativeArray<Entity> entities = default;
            NativeArray<VehicleStatsRawData> results = default;

            try
            {
                entities = m_AllActiveVehiclesQuery.ToEntityArray(Allocator.TempJob);

                if (entities.Length == 0)
                {
                    UpdateServiceVehiclesAndHistory(0, 0, 0, 0, 0, 0, 0, 0);
                    return;
                }

                results = new NativeArray<VehicleStatsRawData>(entities.Length, Allocator.TempJob);

                var job = new CollectVehicleStatsJob
                {
                    VehicleEntities = entities,
                    PersonalCarLookup = m_PersonalCarLookup,
                    TaxiLookup = m_TaxiLookup,
                    DeliveryTruckLookup = m_DeliveryTruckLookup,
                    CarTrailerLookup = m_CarTrailerLookup,
                    TargetLookup = m_TargetLookup,
                    OwnerLookup = m_OwnerLookup,  // V418.43
                    OutsideConnectionLookup = m_OutsideConnectionLookup,
                    PassengerLookup = m_PassengerLookup,
                    Results = results
                };

                // V418.35: Schedule AND Complete in same frame - no memory leak possible!
                // V443.56 (R1): base.Dependency sichert gegen parallele Vanilla-Writer auf
                // BufferLookup<Passenger> (Race-Klasse V443.44).
                job.Schedule(entities.Length, 64, base.Dependency).Complete();

                // V422.20: UpdateFleetSizesRoundRobin entfernt — Fleet-Werte werden jetzt direkt
                // per CalculateEntityCount() in AggregateAndUpdateStats berechnet (V422.19)

                // Aggregate and update
                AggregateAndUpdateStats(results);

                // V418.49: Update Road Condition (Round Robin)
                UpdateRoadConditionRoundRobin(currentTime);

                // V443.18: Update Traffic Flow (10s-Kadenz; V443.39 (B-3): Burst-Chunk-Job statt managed Schleife)
                UpdateTrafficFlow(currentTime);
            }
            catch (Exception ex)
            {
                Mod.LogError($"[VehicleStats] V418.35: Job error: {ex.Message}");
            }
            finally
            {
                // V418.35: Always dispose in finally - guaranteed cleanup
                if (entities.IsCreated) entities.Dispose();
                if (results.IsCreated) results.Dispose();
            }
        }

        /// <summary>
        /// V442.80 (H-1): Cheap pre-check whether the persistent history needs a sample —
        /// gates the full aggregation while the panel is closed. FAIL-OPEN by design:
        /// missing entity (must be created by the aggregation path) or unusable game time
        /// returns true/false in the direction that keeps the history healthy.
        /// </summary>
        private bool IsHistorySampleDue()
        {
            if (m_HistoryEntity == Entity.Null || !EntityManager.Exists(m_HistoryEntity))
                return true; // entity not created yet — let the aggregation path create it

            float normalizedTime = 0f;
            if (m_TimeSystem != null)
            {
                try { normalizedTime = m_TimeSystem.normalizedTime; }
                catch { /* TimeSystem noch nicht ready */ }
            }
            if (!(normalizedTime > 0f && normalizedTime <= 1f))
                return false; // UpdateVehicleHistory could not sample either (canSample false)

            var histComp = EntityManager.GetComponentData<VehicleStatsHistoryComponent>(m_HistoryEntity);
            return histComp.ShouldSample(normalizedTime);
        }

        // V426.109: Fleet-Berechnung mit verifizierten Feld-Namen aus Game.dll AISystem-Pattern
        private void UpdateFleetSizes()
        {
            if (!m_FleetQueriesValid) return;
            // V443.22: Drossel — Fleet-Werte aendern sich nur bei Gebaeudebau/-upgrade,
            // 7x ToEntityArray + rekursive TryGetCombinedComponent alle 2s war unnoetig.
            float currentTime = (float)SystemAPI.Time.ElapsedTime;
            if (currentTime - m_LastFleetUpdateTime < 10f) return;
            m_LastFleetUpdateTime = currentTime;

            try
            {
                var em = EntityManager;

                m_Stats.AmbulanceFleet = CalculateFleetSize<HospitalData>(
                    m_HospitalBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_AmbulanceCapacity));

                m_Stats.HearseFleet = CalculateFleetSize<DeathcareFacilityData>(
                    m_DeathcareBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_HearseCapacity));

                m_Stats.PoliceFleet = CalculateFleetSize<PoliceStationData>(
                    m_PoliceBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_PatrolCarCapacity));

                m_Stats.FireFleet = CalculateFleetSize<FireStationData>(
                    m_FireBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_FireEngineCapacity));

                m_Stats.GarbageFleet = CalculateFleetSize<GarbageFacilityData>(
                    m_GarbageBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_VehicleCapacity));

                m_Stats.MaintenanceFleet = CalculateFleetSize<MaintenanceDepotData>(
                    m_MaintenanceBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_VehicleCapacity));

                m_Stats.PostFleet = CalculateFleetSize<PostFacilityData>(
                    m_PostBuildingQuery, em,
                    (d, e) => BuildingUtils.GetVehicleCapacity(e, d.m_PostVanCapacity)
                            + BuildingUtils.GetVehicleCapacity(e, d.m_PostTruckCapacity));
                // V426.112 DEBUG: einmalig pro Panel-Oeffnung
                if (!m_FleetDebugLogged)
                {
                    m_FleetDebugLogged = true;
                    LogFleetDebugDetails("Ambulance", m_HospitalBuildingQuery, em,
                        (HospitalData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_AmbulanceCapacity), m_Stats.AmbulanceFleet);
                    LogFleetDebugDetails("Hearse", m_DeathcareBuildingQuery, em,
                        (DeathcareFacilityData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_HearseCapacity), m_Stats.HearseFleet);
                    LogFleetDebugDetails("Police", m_PoliceBuildingQuery, em,
                        (PoliceStationData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_PatrolCarCapacity), m_Stats.PoliceFleet);
                    LogFleetDebugDetails("Fire", m_FireBuildingQuery, em,
                        (FireStationData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_FireEngineCapacity), m_Stats.FireFleet);
                    LogFleetDebugDetails("Garbage", m_GarbageBuildingQuery, em,
                        (GarbageFacilityData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_VehicleCapacity), m_Stats.GarbageFleet);
                    LogFleetDebugDetails("Maintenance", m_MaintenanceBuildingQuery, em,
                        (MaintenanceDepotData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_VehicleCapacity), m_Stats.MaintenanceFleet);
                    LogFleetDebugDetails("Post", m_PostBuildingQuery, em,
                        (PostFacilityData d, float e) => BuildingUtils.GetVehicleCapacity(e, d.m_PostVanCapacity)
                            + BuildingUtils.GetVehicleCapacity(e, d.m_PostTruckCapacity), m_Stats.PostFleet);
                }
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[VehicleStats] V426.109: Fleet calculation failed: {ex.Message}");
            }
        }

        // V426.112 DEBUG: Log building count, first 3 details, total per fleet category
        private void LogFleetDebugDetails<T>(string category, EntityQuery query, EntityManager em,
            Func<T, float, int> capacityCalculator, int total)
            where T : unmanaged, IComponentData, Game.Prefabs.ICombineData<T>
        {
            if (!Mod.IsDebugLoggingEnabled) return; // V426.117: Skip heavy work when debug OFF
            var entities = query.ToEntityArray(Allocator.Temp);
            try
            {
                var sb = new System.Text.StringBuilder();
                sb.Append($"[V426.112] FLEET {category}: {entities.Length} buildings, ");
                int shown = Math.Min(3, entities.Length);
                if (shown > 0) sb.Append("first3=[");
                for (int i = 0; i < shown; i++)
                {
                    float eff = 1.0f;
                    float immEff = 1.0f;
                    if (em.TryGetBuffer<Efficiency>(entities[i], true, out var effBuf))
                    {
                        eff = BuildingUtils.GetEfficiency(effBuf);
                        immEff = BuildingUtils.GetImmediateEfficiency(effBuf);
                    }
                    float finalEff = math.min(eff, immEff);
                    int result = 0;
                    if (em.TryGetComponent<PrefabRef>(entities[i], out var prefabRef) &&
                        Game.Prefabs.UpgradeUtils.TryGetCombinedComponent<T>(em, entities[i], prefabRef.m_Prefab, out var data))
                    {
                        result = capacityCalculator(data, finalEff);
                    }
                    if (i > 0) sb.Append(", ");
                    sb.Append($"eff={finalEff:F2},res={result},prefab={prefabRef.m_Prefab.Index}");
                }
                if (shown > 0) sb.Append("], ");
                sb.Append($"total={total}");
                Mod.LogDebug(sb.ToString()); // V426.114: LogInfo->LogDebug
            }
            finally
            {
                entities.Dispose();
            }
        }

        // V418.76/V426.109: Generic fleet calculation — managed, runs every ~10s
        // (V443.22: 10s-Drossel in UpdateFleetSizes, da Fleet-Werte sich nur bei Gebaeudebau aendern)
        private int CalculateFleetSize<T>(EntityQuery query, EntityManager em, Func<T, float, int> capacityCalculator)
            where T : unmanaged, IComponentData, Game.Prefabs.ICombineData<T>
        {
            int total = 0;
            var entities = query.ToEntityArray(Allocator.Temp);

            try
            {
                foreach (var entity in entities)
                {
                    // V426.109: Efficiency — exakt wie Vanilla AISystem-Pattern
                    float efficiency = 1.0f;
                    if (em.TryGetBuffer<Efficiency>(entity, true, out var effBuffer))
                    {
                        efficiency = math.min(
                            BuildingUtils.GetEfficiency(effBuffer),
                            BuildingUtils.GetImmediateEfficiency(effBuffer));
                    }

                    // Get prefab and combined component data (includes upgrades)
                    if (!em.TryGetComponent<PrefabRef>(entity, out var prefabRef)) continue;

                    if (Game.Prefabs.UpgradeUtils.TryGetCombinedComponent<T>(em, entity, prefabRef.m_Prefab, out var data))
                    {
                        // V418.76: Lambda berechnet direkt die skalierte Summe
                        total += capacityCalculator(data, efficiency);
                    }
                }
            }
            finally
            {
                entities.Dispose();
            }

            return total;
        }

        /// <summary>
        /// V418.34: Aggregate Burst job results using Burst-compiled IJob.
        /// .Run() executes synchronously on main thread but with Burst optimization (~10x faster).
        /// </summary>
        private void AggregateAndUpdateStats(NativeArray<VehicleStatsRawData> results)
        {
            // Run Burst-compiled aggregation (synchronous but ~10x faster than managed)
            var aggregateJob = new AggregateVehicleStatsJob
            {
                Results = results,
                Aggregates = m_AggregateResults
            };
            aggregateJob.Run();

            // Read results from persistent array
            int personalCars = m_AggregateResults[0];
            int taxis = m_AggregateResults[1];
            int trucks = m_AggregateResults[2];
            int trucksImport = m_AggregateResults[3];
            int trucksExport = m_AggregateResults[4];
            int trucksIntern = m_AggregateResults[5];
            int passengersEnRoute = m_AggregateResults[6];
            int cargoLoad = m_AggregateResults[7] / 1000;  // Convert to tons (from trucks, usually 0)

            // V418.42: Trailer-Cargo-Logik entfernt - CarTrailer ist nur ein leeres Tag-Component
            // Die Cargo-Menge ist bereits korrekt im DeliveryTruck.m_Amount erfasst (im Job)

            UpdateServiceVehiclesAndHistory(personalCars, taxis, trucks, trucksImport, trucksExport, trucksIntern, passengersEnRoute, cargoLoad);
        }

        /// <summary>
        /// <summary>
        /// V419.21: Zählt nur Service-Fahrzeuge die tatsächlich IM EINSATZ sind.
        /// Fahrzeuge im Depot haben kein gültiges Target (m_Target == Entity.Null).
        /// </summary>
        private int CountActiveServiceVehicles(EntityQuery query)
        {
            int count = 0;
            var entities = query.ToEntityArray(Allocator.Temp);
            try
            {
                for (int i = 0; i < entities.Length; i++)
                {
                    // Fahrzeug ist "aktiv" wenn es ein gültiges Ziel hat
                    if (m_TargetLookup.TryGetComponent(entities[i], out var target) &&
                        target.m_Target != Entity.Null)
                    {
                        count++;
                    }
                }
            }
            finally
            {
                entities.Dispose();
            }
            return count;
        }

        /// V418.32: Update service vehicles and history (runs after job aggregation)
        /// </summary>
        private void UpdateServiceVehiclesAndHistory(int personalCars, int taxis, int trucks, int trucksImport, int trucksExport, int trucksIntern, int passengersEnRoute, int cargoLoad)
        {
            // Service vehicles (unchanged from original)
            int ambulances = 0, hearses = 0, garbageTrucks = 0;
            int maintenanceVehicles = 0, policeCars = 0, fireEngines = 0;
            int serviceVehicles = 0;

            if (m_ServiceQueriesValid)
            {
                try
                {
                    // V419.21: Nur Fahrzeuge IM EINSATZ zählen (mit gültigem Target)
                    ambulances = CountActiveServiceVehicles(m_AmbulanceQuery);
                    hearses = CountActiveServiceVehicles(m_HearseQuery);
                    garbageTrucks = CountActiveServiceVehicles(m_GarbageTruckQuery);
                    maintenanceVehicles = CountActiveServiceVehicles(m_MaintenanceVehicleQuery);
                    policeCars = CountActiveServiceVehicles(m_PoliceCarQuery);
                    fireEngines = CountActiveServiceVehicles(m_FireEngineQuery);
                    serviceVehicles = ambulances + hearses + garbageTrucks +
                        maintenanceVehicles + policeCars + fireEngines;
                }
                catch
                {
                    serviceVehicles = 0;
                }
            }

            int postVans = 0;
            if (m_PostVanQueryValid)
            {
                try { postVans = CountActiveServiceVehicles(m_PostVanQuery); }  // V419.21: Target-Check
                catch { postVans = 0; }
            }

            // V418.46: Post gehört zu Service-Fahrzeugen
            serviceVehicles += postVans;

            // V418.93: Bicycle + E-Scooter count
            int activeBicycles = 0;
            if (m_BicycleQueryValid)
            {
                try { activeBicycles = m_BicycleQuery.CalculateEntityCount(); }
                catch { activeBicycles = 0; }
            }

            int parkedVehicles = m_ParkedCarQuery.CalculateEntityCount();
            int parkedPersonalCars = m_ParkedPersonalCarQuery.CalculateEntityCount();  // V418.36

            // V418.46: postVans bereits in serviceVehicles enthalten
            int totalActive = personalCars + taxis + trucks + serviceVehicles;

            // V418.52: History ZUERST updaten, DANN Trends berechnen
            UpdateVehicleHistory(totalActive, personalCars, trucks, taxis, serviceVehicles);

            // Trends basieren jetzt auf aktuellen Cache-Daten
            float totalTrend = 0f, carTrend = 0f, truckTrend = 0f;
            // V418.51: Nutze cached arrays statt Lists
            if (m_CachedTotalHistory.Length >= 4)
            {
                int compareIndex = Math.Max(0, m_CachedTotalHistory.Length - 4);
                int oldVal = m_CachedTotalHistory[compareIndex];
                totalTrend = oldVal > 0 ? ((float)(totalActive - oldVal) / oldVal) * 100f : 0f;
            }
            if (m_CachedCarHistory.Length >= 4)
            {
                int compareIndex = Math.Max(0, m_CachedCarHistory.Length - 4);
                int oldVal = m_CachedCarHistory[compareIndex];
                carTrend = oldVal > 0 ? ((float)(personalCars - oldVal) / oldVal) * 100f : 0f;
            }
            if (m_CachedTruckHistory.Length >= 4)
            {
                int compareIndex = Math.Max(0, m_CachedTruckHistory.Length - 4);
                int oldVal = m_CachedTruckHistory[compareIndex];
                truckTrend = oldVal > 0 ? ((float)(trucks - oldVal) / oldVal) * 100f : 0f;
            }

            float taxiTrend = 0f, serviceTrend = 0f;
            if (m_CachedTaxiHistory.Length >= 4)
            {
                int compareIndex = Math.Max(0, m_CachedTaxiHistory.Length - 4);
                int oldVal = m_CachedTaxiHistory[compareIndex];
                taxiTrend = oldVal > 0 ? ((float)(taxis - oldVal) / oldVal) * 100f : 0f;
            }
            if (m_CachedServiceHistory.Length >= 4)
            {
                int compareIndex = Math.Max(0, m_CachedServiceHistory.Length - 4);
                int oldVal = m_CachedServiceHistory[compareIndex];
                serviceTrend = oldVal > 0 ? ((float)(serviceVehicles - oldVal) / oldVal) * 100f : 0f;
            }

            // Update stats
            m_Stats.PersonalCars = personalCars;
            m_Stats.Taxis = taxis;
            m_Stats.Trucks = trucks;
            m_Stats.ServiceVehicles = serviceVehicles;
            m_Stats.TotalActive = totalActive;
            m_Stats.PersonalCarTrend = carTrend;
            m_Stats.TruckTrend = truckTrend;
            m_Stats.TotalTrend = totalTrend;
            m_Stats.Ambulances = ambulances;
            m_Stats.Hearses = hearses;
            m_Stats.GarbageTrucks = garbageTrucks;
            m_Stats.MaintenanceVehicles = maintenanceVehicles;
            m_Stats.PoliceCars = policeCars;
            m_Stats.FireEngines = fireEngines;
            m_Stats.PostVans = postVans;
            m_Stats.TaxiTrend = taxiTrend;
            m_Stats.ServiceTrend = serviceTrend;
            m_Stats.ParkedVehicles = parkedVehicles;
            m_Stats.ParkedPersonalCars = parkedPersonalCars;  // V418.36: Nur geparkte PKW
            m_Stats.ActiveBicycles = activeBicycles;  // V418.93

            // V418.32: New metrics
            m_Stats.TrucksImport = trucksImport;
            m_Stats.TrucksExport = trucksExport;
            m_Stats.TrucksIntern = trucksIntern;
            m_Stats.PassengersEnRoute = passengersEnRoute;
            m_Stats.CargoLoad = cargoLoad;

            // V426.109: Fleet-Berechnung — verifiziert an Game.dll AISystem-Pattern
            UpdateFleetSizes();
        }

        // V418.33: UpdateVehicleStats() entfernt — ersetzt durch Burst Job + AggregateAndUpdateStats()

        /// <summary>
        /// V418.51: Findet oder erstellt die Singleton-Entity für History-Daten.
        /// Pattern wie SyncGroupManager.
        /// </summary>
        private void EnsureHistoryEntity()
        {
            if (m_HistoryEntity != Entity.Null && EntityManager.Exists(m_HistoryEntity))
                return;

            // Versuche existierende Entity zu finden (z.B. aus Savegame)
            if (!m_HistoryQuery.IsEmpty)
            {
                using var entities = m_HistoryQuery.ToEntityArray(Allocator.Temp);
                if (entities.Length > 0)
                {
                    // V443.35: Nach HealHistoryZombies (OnGameLoadingComplete) ist hoechstens EINE Entity in
                    // der Query — entities[0] ist damit eindeutig, nicht mehr Query-Reihenfolge-abhaengig.
                    m_HistoryEntity = entities[0];

                    // V418.91: Stelle sicher dass auch der Marker-Buffer existiert
                    // (für Savegames die vor V418.91 erstellt wurden)
                    if (!EntityManager.HasBuffer<VehicleStatsHistoryMarker>(m_HistoryEntity))
                    {
                        EntityManager.AddBuffer<VehicleStatsHistoryMarker>(m_HistoryEntity);
                    }
                    return;
                }
            }

            // V418.91: Neue Entity mit Component + Buffer erstellen (stabiler Archetyp)
            // WICHTIG: Beide müssen ISerializable sein, sonst crasht der Serializer!
            m_HistoryEntity = EntityManager.CreateEntity();
            EntityManager.AddComponentData(m_HistoryEntity, new VehicleStatsHistoryComponent());
            EntityManager.AddBuffer<VehicleStatsHistoryMarker>(m_HistoryEntity);
            Mod.LogDebug("[VehicleStats] Created history entity with marker buffer");
        }

        /// <summary>
        /// V443.35 (M-3): Self-Healing nach dem V442.96-Muster (SyncGroupSystem.CreateOrFindManagerEntity):
        /// tragen Alt-Saves mehrere History-Entities, ueberlebt die mit den MEISTEN Samples (Count), alle
        /// anderen werden zerstoert — einmalig, danach ist der Save dauerhaft sauber. Aufruf s. OnGameLoadingComplete.
        /// Die Temp-Kopie der Query ist von den DestroyEntity-Strukturaenderungen unabhaengig (V442.96-Praezedenz).
        /// </summary>
        private void HealHistoryZombies()
        {
            if (m_HistoryQuery.IsEmpty)
                return;

            using var entities = m_HistoryQuery.ToEntityArray(Allocator.Temp);
            if (entities.Length <= 1)
                return;

            Entity survivor = Entity.Null;
            int bestCount = -1;
            foreach (var candidate in entities)
            {
                int count = EntityManager.GetComponentData<VehicleStatsHistoryComponent>(candidate).Count;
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

            Mod.LogWarn($"[VehicleStats] {entities.Length} history entities found (legacy accumulation) — kept Index={survivor.Index} ({bestCount} sample(s)), destroyed {destroyed} zombie history entities");
        }

        /// <summary>
        /// V418.51: Aktualisiert History-Komponente basierend auf Spielzeit.
        /// Nur alle 30 Spielminuten wird ein neues Sample hinzugefügt.
        /// </summary>
        private void UpdateVehicleHistory(int total, int personalCars, int trucks, int taxis, int service)
        {
            EnsureHistoryEntity();

            if (m_HistoryEntity == Entity.Null || !EntityManager.Exists(m_HistoryEntity))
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

                // Fallback: Wenn TimeSystem nicht verfügbar, skip sampling aber update caches trotzdem
                // Wir können ohne echte Spielzeit keine korrekten Samples nehmen
                bool canSample = normalizedTime > 0f && normalizedTime <= 1f;

                var histComp = EntityManager.GetComponentData<VehicleStatsHistoryComponent>(m_HistoryEntity);

                // Prüfe ob Sample-Zeit erreicht (30 Spielminuten)
                bool sampleAdded = false;
                if (canSample && histComp.ShouldSample(normalizedTime))
                {
                    histComp.AddSamples(total, personalCars, trucks, taxis, service, normalizedTime);
                    EntityManager.SetComponentData(m_HistoryEntity, histComp);
                    sampleAdded = true;
                }

                // V418.52: Nur ToIntArray wenn Count sich geändert hat (Cache-Invalidation)
                // Spart ~99% der Iterationen im Steady-State
                if (sampleAdded || histComp.Count != m_LastHistoryCount)
                {
                    m_LastHistoryCount = histComp.Count;

                    m_CachedTotalHistory = histComp.ToIntArray(ref histComp.TotalHistory, ref m_CachedTotalHistory);
                    m_CachedCarHistory = histComp.ToIntArray(ref histComp.PersonalCarHistory, ref m_CachedCarHistory);
                    m_CachedTruckHistory = histComp.ToIntArray(ref histComp.TruckHistory, ref m_CachedTruckHistory);
                    m_CachedTaxiHistory = histComp.ToIntArray(ref histComp.TaxiHistory, ref m_CachedTaxiHistory);
                    m_CachedServiceHistory = histComp.ToIntArray(ref histComp.ServiceHistory, ref m_CachedServiceHistory);
                }

                // Stats IMMER zuweisen — verhindert null-Referenzen im ersten Frame
                // (nur 5 Referenz-Kopien, vernachlässigbar)
                m_Stats.History = m_CachedTotalHistory;
                m_Stats.PersonalCarHistory = m_CachedCarHistory;
                m_Stats.TruckHistory = m_CachedTruckHistory;
                m_Stats.TaxiHistory = m_CachedTaxiHistory;
                m_Stats.ServiceHistory = m_CachedServiceHistory;
            }
            catch (Exception ex)
            {
                // Entity könnte zwischen Exists-Check und GetComponentData gelöscht worden sein
                Mod.LogError($"[VehicleStats] History update failed: {ex.Message}");
            }
        }

        // V418.49: Road Condition mit Round Robin
        // Verarbeitet ~12.000 Entities in Batches a 2000, ein Batch pro 2s-Aggregationszyklus
        private void UpdateRoadConditionRoundRobin(float currentTime)
        {
            // === Phase 1: Keine Berechnung läuft — prüfe ob Zeit für neue Runde ===
            if (!m_RoadConditionInProgress)
            {
                if (currentTime - m_LastRoadConditionTime < 10f) return;

                // V418.77: Timer-Reset erfolgt jetzt in FinalizeRoadCondition()
                // Starte neue Runde

                try
                {
                    m_RoadConditionEntities = m_RoadConditionQuery.ToEntityArray(Allocator.Persistent);

                    if (m_RoadConditionEntities.Length == 0)
                    {
                        m_CachedRoadCondition = 100;
                        m_Stats.RoadCondition = m_CachedRoadCondition;
                        m_RoadConditionEntities.Dispose();
                        m_LastRoadConditionTime = currentTime;  // V418.77b: Timer auch bei leerem Query
                        return;
                    }

                    // Reset Round Robin state
                    m_RoadConditionBatchIndex = 0;
                    m_RoadConditionPartialWear = 0;
                    m_RoadConditionPartialCount = 0;
                    m_RoadConditionInProgress = true;
                    // Fällt direkt durch zu Phase 2 → erster Batch im selben Frame
                }
                catch (Exception ex)
                {
                    Mod.LogError($"[RoadCondition] Failed to start round: {ex.Message}");
                    m_CachedRoadCondition = 100;
                    m_Stats.RoadCondition = m_CachedRoadCondition;
                    if (m_RoadConditionEntities.IsCreated)
                        m_RoadConditionEntities.Dispose();
                    m_LastRoadConditionTime = currentTime;  // V418.77b: Timer auch bei Exception
                    return;
                }
            }

            // === Phase 2: Berechnung läuft — verarbeite nächsten Batch ===
            if (m_RoadConditionInProgress)
            {
                // Safety check: Array muss noch valid sein
                if (!m_RoadConditionEntities.IsCreated)
                {
                    Mod.LogError("[RoadCondition] Entity array was disposed unexpectedly");
                    m_RoadConditionInProgress = false;
                    m_LastRoadConditionTime = currentTime;  // V418.77b: Timer auch bei unerwartetem Dispose
                    return;
                }

                try
                {
                    // KRITISCH: Lookup JEDES Frame aktualisieren!
                    // ECS kann Chunks zwischen Frames verschieben
                    m_NetConditionLookup.Update(this);

                    int totalCount = m_RoadConditionEntities.Length;
                    int endIndex = math.min(m_RoadConditionBatchIndex + ROAD_CONDITION_BATCH_SIZE, totalCount);

                    // Verarbeite Batch
                    for (int i = m_RoadConditionBatchIndex; i < endIndex; i++)
                    {
                        var entity = m_RoadConditionEntities[i];

                        // Entity könnte zwischen Frames gelöscht worden sein
                        if (m_NetConditionLookup.TryGetComponent(entity, out var condition))
                        {
                            float avgWear = (condition.m_Wear.x + condition.m_Wear.y) / 2f;

                            // Skip NaN/Infinity (defensive)
                            if (float.IsNaN(avgWear) || float.IsInfinity(avgWear))
                                continue;

                            m_RoadConditionPartialWear += avgWear;
                            m_RoadConditionPartialCount++;
                        }
                    }

                    m_RoadConditionBatchIndex = endIndex;

                    // === Phase 3: Alle Batches fertig — Finalisieren ===
                    if (m_RoadConditionBatchIndex >= totalCount)
                    {
                        FinalizeRoadCondition(currentTime);
                    }
                }
                catch (Exception ex)
                {
                    Mod.LogError($"[RoadCondition] Batch processing failed: {ex.Message}");
                    FinalizeRoadCondition(currentTime);  // V418.77: Finalize mit was wir haben
                }
            }
        }

        /// <summary>
        /// V418.49: Finalize Round Robin — berechne Ergebnis und cleanup
        /// V418.77: Timer am Ende zurücksetzen für Ruhephase zwischen Runden
        /// </summary>
        private void FinalizeRoadCondition(float currentTime)
        {
            if (m_RoadConditionPartialCount == 0)
            {
                m_CachedRoadCondition = 100;
            }
            else
            {
                // V443.17: Wear in Condition% umrechnen — Decomp-belegt:
                // NetDeteriorationSystem clampt m_Wear auf [0, 10] (math.min(..., 10f)),
                // Vanilla GetMaintenancePriority normalisiert via cmax(wear) / 10f * 100f.
                // Alte Formel (100 - wear*25) skalierte auf [0,4] statt [0,10] und clampte
                // alles ab wear>=4 auf 0% — die oberen 60% des Bereichs waren unsichtbar.
                float avgWearTotal = (float)(m_RoadConditionPartialWear / m_RoadConditionPartialCount);
                float conditionPercent = 100f * (1f - avgWearTotal / 10f);
                m_CachedRoadCondition = (int)math.clamp(conditionPercent, 0f, 100f);
            }

            m_Stats.RoadCondition = m_CachedRoadCondition;

            // Cleanup
            if (m_RoadConditionEntities.IsCreated)
                m_RoadConditionEntities.Dispose();

            // V418.77: Timer am ENDE zurücksetzen — garantiert 10s Pause nach jeder Runde
            m_LastRoadConditionTime = currentTime;
            m_RoadConditionInProgress = false;
        }

        /// <summary>
        /// V443.18: Laedt die Vanilla Traffic-Flow-Schwellen aus dem Prefab (einmalig).
        /// Muster: FlowRiversSystem.EnsureVanillaVolumeNorm (Decomp-belegt).
        /// </summary>
        private void EnsureTrafficFlowRange()
        {
            if (m_TrafficFlowRangeMin >= 0f) return; // bereits geladen
            if (m_NetStatusQuery.IsEmptyIgnoreFilter) return; // Prefabs noch nicht da

            m_TrafficFlowRangeMin = 0f;
            m_TrafficFlowRangeMax = 1f; // Fallback
            var stats = m_NetStatusQuery.ToComponentDataArray<Game.Prefabs.InfoviewNetStatusData>(Unity.Collections.Allocator.Temp);
            for (int i = 0; i < stats.Length; i++)
            {
                if (stats[i].m_Type != Game.Prefabs.NetStatusType.TrafficFlow)
                    continue;
                float rMin = stats[i].m_Range.min;
                float rMax = stats[i].m_Range.max;
                if (math.isfinite(rMin) && math.isfinite(rMax) && rMax > rMin + 0.001f)
                {
                    m_TrafficFlowRangeMin = rMin;
                    m_TrafficFlowRangeMax = rMax;
                    Mod.LogDebug($"[TrafficFlow] Vanilla range loaded: [{rMin:F3}, {rMax:F3}]");
                }
                break;
            }
            stats.Dispose();

            // Ans Frontend geben (fuer Farbschwellen-Kalibrierung)
            m_Stats.TrafficFlowRangeMin = m_TrafficFlowRangeMin;
            m_Stats.TrafficFlowRangeMax = m_TrafficFlowRangeMax;
        }

        /// <summary>
        /// V443.18: Traffic Flow — gewichtetes Tagesmittel ueber alle Roads.
        /// Formel: Sigma(flowSpeed_i * weight_i) / Sigma(weight_i) * 100.
        /// flowSpeed = saturate((dist0+dist1) / (dur0+dur1)) per Road (Decomp NetUtils.cs:760-762).
        /// weight = csum(dist0+dist1) = tageskumulierte Fahrleistung.
        /// Ergebnis: 0-100% (100 = alle Fahrzeuge am Tempolimit), -1 = keine Daten.
        /// V443.39 (B-3): Die Summen rechnet der Burst-Chunk-Job TrafficFlowSumJob (Formel-Quelle dort,
        /// unveraendert); hier bleiben Drossel, Prefab-Range, Job-Aufruf und die Prozent-Rundung.
        /// </summary>
        private void UpdateTrafficFlow(float currentTime)
        {
            if (currentTime - m_LastTrafficFlowTime < 10f) return;
            m_LastTrafficFlowTime = currentTime;

            // V443.18: Prefab-Schwellen einmalig laden
            EnsureTrafficFlowRange();

            try
            {
                // V443.39 (B-3 Perf): Burst-Chunk-Job statt managed Schleife — kein ToEntityArray ueber ~30k
                // Roads, kein Lookup je Entity. Synchron wie CollectVehicleStatsJob (V418.35): Schedule an
                // base.Dependency (enthaelt die Road-Writer-Jobs — dieses System ist ueber m_TrafficFlowQuery
                // und m_RoadTypeHandle als Road-Reader registriert) + Complete() im selben Frame.
                // 0 Roads => sumWeight bleibt 0 => -1 (identisch zum frueheren Early-Return).
                if (!m_TrafficFlowSums.IsCreated)
                    m_TrafficFlowSums = new NativeArray<double>(2, Allocator.Persistent);
                m_TrafficFlowSums[0] = 0.0;
                m_TrafficFlowSums[1] = 0.0;
                m_RoadTypeHandle.Update(this);
                JobChunkExtensions.Schedule(new TrafficFlowSumJob
                {
                    m_RoadType = m_RoadTypeHandle,
                    m_Sums = m_TrafficFlowSums
                }, m_TrafficFlowQuery, base.Dependency).Complete();

                double sumWeightedFlow = m_TrafficFlowSums[0];
                double sumWeight = m_TrafficFlowSums[1];

                if (sumWeight > 0.001)
                    m_CachedTrafficFlow = (int)math.round((float)(sumWeightedFlow / sumWeight) * 100f);
                else
                    m_CachedTrafficFlow = -1;

                m_Stats.TrafficFlow = m_CachedTrafficFlow;
            }
            catch (Exception ex)
            {
                Mod.LogError($"[TrafficFlow] Calculation failed: {ex.Message}");
                m_CachedTrafficFlow = -1;
                m_Stats.TrafficFlow = m_CachedTrafficFlow;
            }
        }

        // Public API
        public VehicleStats GetStats() => m_Stats;
    }

    public class VehicleStats
    {
        public int TotalActive;
        public int PersonalCars;
        public int Taxis;
        public int Trucks;
        public int ServiceVehicles;

        // V414.0: Individual service vehicle counts
        public int Ambulances;
        public int Hearses;
        public int GarbageTrucks;
        public int MaintenanceVehicles;
        public int PoliceCars;
        public int FireEngines;
        public int PostVans;

        // V418.45: Fleet Sizes (echte Kapazitäten aus Service-Gebäuden)
        public int AmbulanceFleet;
        public int HearseFleet;
        public int PoliceFleet;
        public int FireFleet;
        public int GarbageFleet;
        public int MaintenanceFleet;
        public int PostFleet;

        // V416.0: Parked vs Active
        public int ParkedVehicles;
        public int ParkedPersonalCars;  // V418.36: Nur geparkte PKW

        // V418.93: Bicycles + E-Scooters (active only, parked is route-based)
        public int ActiveBicycles;

        // V416.0: LKW Split (Import/Export/Intern)
        public int TrucksImport;
        public int TrucksExport;
        public int TrucksIntern;

        // V418.32: Passengers and Cargo
        public int PassengersEnRoute;
        public int CargoLoad;  // In tons

        // V418.48: Road Condition (0-100%)
        public int RoadCondition;

        // V443.18: Traffic Flow (0-100%, -1 = keine Daten)
        public int TrafficFlow;
        public float TrafficFlowRangeMin;
        public float TrafficFlowRangeMax;

        // V397: Per-category history for separate charts
        public int[] History;
        public int[] PersonalCarHistory;
        public int[] TruckHistory;
        // V414.0: Additional histories
        public int[] TaxiHistory;
        public int[] ServiceHistory;

        // V397: Trend percentages (vs ~1 hour ago)
        public float PersonalCarTrend;
        public float TruckTrend;
        public float TotalTrend;
        // V414.0: Additional trends
        public float TaxiTrend;
        public float ServiceTrend;

        // Percentages for distribution bars
        public float PersonalCarPercent => TotalActive > 0 ? PersonalCars * 100f / TotalActive : 0;
        public float TaxiPercent => TotalActive > 0 ? Taxis * 100f / TotalActive : 0;
        public float TruckPercent => TotalActive > 0 ? Trucks * 100f / TotalActive : 0;
        public float ServicePercent => TotalActive > 0 ? ServiceVehicles * 100f / TotalActive : 0;
        // V414.0: PostVan percentage
        public float PostVanPercent => TotalActive > 0 ? PostVans * 100f / TotalActive : 0;
    }
}
