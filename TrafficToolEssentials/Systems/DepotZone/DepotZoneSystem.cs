using System.Collections.Generic;
using System.Text;
using C2VM.TrafficToolEssentials.Components;
using Colossal.Serialization.Entities;
using Game;
using Game.Buildings;  // V400.74: TransportDepot, Building
using Game.Common;     // V400.93: Owner (für Ausschluss von Upgrade-Gebäuden)
using Game.Objects;    // V400.74: Transform (NICHT Unity.Transforms!)
using Game.Prefabs;    // V401.52: PrefabRef, TransportDepotData, InstalledUpgrade
using Game.Tools;      // V400.91: Temp (für Ausschluss temporärer Entities)
using Game.Vehicles;   // V401.46: OwnedVehicle buffer, V401.52: ParkedCar, ParkedTrain
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V400.94: Depot Zone System.
/// Manages zone entities for depot-based line assignment.
/// EIGENSTAENDIG — kein TCZ-Bezug!
///
/// V400.87: Fixed critical duplication bug on Save/Load.
///          OnGamePreload now clears all zones before deserialization.
/// V400.89: Added GetTotalDepotCount() for UI change detection.
/// V400.93: Fixed depot counting - Exclude<Owner> instead of Exclude<Extension>
///          Owner component marks upgrade buildings that belong to a main depot.
///          Note: Upgrades have vehicle capacity - separate query needed for vehicle counting!
/// V400.94: Changed ToEntityArray to using pattern for exception-safe disposal.
/// V401.14: Added zone-depot cache for O(1) depot lookups instead of O(depots × polygon).
/// V401.15: SetZoneActive invalidates zone-depot cache.
/// V401.35: Code quality — Exclude Temp/Deleted on zone query, pre-defined line assignment query.
/// V401.36: SetZoneActive(false) clears line assignments to prevent endless loop.
/// V401.41: Zone overlap prevention — CreateZone rejects overlapping zones.
///          DoesZoneOverlapWithExisting() for pre-check.
/// V401.42: Edge intersection check for cross-shaped overlaps.
///          GetZonePolygonPointsCopy() for safe multi-polygon comparison.
///          DoLineSegmentsIntersect() and DoPolygonEdgesIntersect() helpers.
/// V401.43: Added Set/GetZoneAllowUnrestrictedLines methods for UI binding.
/// V401.46: Vehicle stats (GetZoneVehicleStats) and activity history tracking.
///          TransportDepot + OwnedVehicle lookups, 12-bucket × 4h history.
/// V401.49: Fixed vehicle stats — uses Dispatched component instead of m_AvailableVehicles.
///          m_AvailableVehicles is capacity slots, not vehicles-in-depot.
/// V401.50: Added EntityManager.Exists() check for vehicle entities (prevent stale data).
///          Added vehicle stats cache with 1s TTL for performance optimization.
/// V401.51: Fixed cascading cache invalidation - RebuildZoneDepotCache() now clears
///          dependent VehicleStatsCache. Removed redundant Clear/Remove calls.
/// V401.52: Corrected vehicle stats — MAX from prefab TransportDepotData.m_VehicleCapacity
///          (with InstalledUpgrade support), ACTIVE via ParkedCar/ParkedTrain check.
///          Replaced Dispatched lookup with PrefabRef, TransportDepotData, InstalledUpgrade,
///          ParkedCar, ParkedTrain lookups. Matches native TransportDepotAISystem logic.
/// V401.53: Persistent activity history — moved from Dictionary to DepotZoneData component.
///          Ring buffer (12 buckets) with normalizedTime-based bucket detection.
/// </summary>
public partial class DepotZoneSystem : GameSystemBase
{

    // V401.56: Use global debug setting from Mod.Settings
    private static bool IsDebugLogging => Mod.IsDebugLoggingEnabled;

    // Queries
    private EntityQuery m_ZoneQuery;
    private EntityQuery m_TransportDepotQuery;  // V400.74: Für Depot-Erkennung
    private EntityQuery m_LineAssignmentQuery;  // V401.35: For ClearLineAssignmentsForZone

    private int m_NextZoneId = 1;
    private bool m_HasRecoveredAfterLoad = false;

    // V400.75: Reusable list to avoid allocations in GetZonePolygonPoints
    private readonly List<float3> m_TempPolygonPoints = new List<float3>(20);

    // V401.42: Reusable list for GetZonePolygonPointsCopy (safe multi-polygon comparison)
    private readonly List<float3> m_TempPolygonPointsCopy = new List<float3>(20);

    // V406: Separate temp list for overlap checking (prevents aliasing with m_TempPolygonPointsCopy)
    private List<float3> m_TempOverlapCheckPoints = new List<float3>();

    // V401.46: Zone vehicle activity tracking
    private ComponentLookup<Game.Buildings.TransportDepot> m_TransportDepotLookup;
    private BufferLookup<OwnedVehicle> m_OwnedVehicleLookup;
    // V401.52: Korrigierte Lookups für Vehicle Stats
    private ComponentLookup<PrefabRef> m_PrefabRefLookup;
    private ComponentLookup<TransportDepotData> m_TransportDepotDataLookup;  // Prefab-Daten
    private BufferLookup<InstalledUpgrade> m_InstalledUpgradeLookup;         // Für Upgrade-Kapazität
    private ComponentLookup<ParkedCar> m_ParkedCarLookup;                    // Geparkte Autos
    private ComponentLookup<ParkedTrain> m_ParkedTrainLookup;                // Geparkte Züge
    private ComponentLookup<Game.Vehicles.PublicTransport> m_PublicTransportLookup;  // V401.52b: DummyTraffic filter
    // V459.1.4 (DZA-4): Lookups fuer die Aufschluesselung "auf Zonen-Linien / Rueckkehr / andere" (alle RO, in OnCreate registriert
    // => das CompleteDependency() in GetZoneVehicleStats deckt sie mit ab, DZA-8)
    private ComponentLookup<Game.Vehicles.CargoTransport> m_CargoTransportLookup;     // Cargo-Flags (Returning/Abandon/Wartung/Dummy)
    private ComponentLookup<Game.Routes.CurrentRoute> m_CurrentRouteLookup;           // Linie, auf der das Fahrzeug faehrt
    private ComponentLookup<LineDepotZoneAssignment> m_LineAssignmentLookup;          // Zonen-Zuweisung dieser Linie

    // V401.53: Activity history constants moved to DepotZoneData (persisted in component)

    // V401.50: Vehicle stats cache to avoid per-frame recalculation
    // Key: zoneId, Value: (active, max, onLines, returning, other, timestamp)
    // V459.1.4 (DZA-4): active == onLines + returning + other (per Konstruktion in GetZoneVehicleStats, nie separat gezaehlt)
    private Dictionary<int, (int active, int max, int onLines, int returning, int other, float timestamp)> m_VehicleStatsCache
        = new Dictionary<int, (int, int, int, int, int, float)>();
    private const float VEHICLE_STATS_CACHE_TTL = 1.0f;  // 1 second real-time

    // =========================================================================
    // V401.14: ZONE-DEPOT-CACHE
    // Caches which depots are in which zone to avoid O(depots × polygon) per frame.
    // =========================================================================

    /// <summary>
    /// V401.14: Maps ZoneId → List of depot entities in that zone.
    /// </summary>
    private NativeHashMap<int, NativeList<Entity>> m_ZoneIdToDepots;

    /// <summary>
    /// V401.14: Cache is dirty and needs rebuild.
    /// </summary>
    private bool m_ZoneDepotCacheDirty = true;

    // V401.27: Fast zone lookup by ID (rebuilt lazily when dirty)
    private NativeHashMap<int, Entity> m_ZoneIdToEntityLookup;
    private bool m_ZoneIdLookupDirty = true;

    /// <summary>
    /// V401.14: Last known depot count for auto-invalidation.
    /// </summary>
    private int m_CachedDepotCount = -1;

    /// <summary>
    /// V401.14: Last known zone count for auto-invalidation.
    /// </summary>
    private int m_CachedZoneCount = -1;

    // V426.98 (E3-1): Periodischer Force-Refresh des Zone-Depot-Caches. Der count-basierte Dirty-Check
    // erkennt KEINE Depot-VERSCHIEBUNG (gleiche Entity, neue Position, unveränderter Count) → das Depot
    // bliebe sonst in der ALTEN Zone bis ein anderer Trigger invalidiert. Wir setzen das Dirty-Flag daher
    // zusätzlich alle CACHE_FORCE_REFRESH_INTERVAL Sim-Frames. Bleibt dirty-GATED (kein permanent-dirty).
    // (Günstige Alternative wäre ein Depot+Updated-Query — bewusst NICHT gewählt, da die Updated-Frequenz
    // von Depots unklar ist; das Intervall ist vorhersehbar.)
    // V443.41: FRAME-basiert statt Aufruf-Zaehler. Der alte Zaehler zaehlte Aufrufe von EnsureZoneDepotCacheValid
    // und setzte still voraus, dass DepotZoneDispatchSystem (einziger Sim-Taktgeber; die UI-Aufrufer sind
    // TTL-gedrosselt) JEDEN Sim-Frame ruft — seit dessen Update-Takt 4 (V443.41) haette sich die Erkennung
    // verschobener Depots stumm auf ~8 s vervierfacht. Jetzt haengt die Wandzeit am SimulationSystem-Frame
    // und ist vom Takt jedes Aufrufers unabhaengig. Bei PAUSE steht der Frame => kein Force-Refresh
    // (V443.42: frueher zaehlten UI-Aufrufe wie GetZoneVehicleStats mit => ~120 s Pause-Wartezeit
    // bis Refresh; jetzt NIE bei Pause, nach Unpause <= 120 Frames — sachlich sinnvoller: Sim steht
    // = Zuordnung steht, Move-It bei Pause ist ein Nischenfall). uint-Differenz ist wrap-sicher; nach Load ist die
    // Differenz gross => sofortiger Refresh (ohnehin faellig, ClearZoneDepotCache setzt Counts auf -1).
    private const uint CACHE_FORCE_REFRESH_INTERVAL = 120; // Sim-Frames, ~2s bei 60 Sim-fps (1x)
    private uint m_LastCacheForceRefreshFrame = 0;
    private Game.Simulation.SimulationSystem m_SimulationSystem; // V443.41: Frame-Quelle fuer den Force-Refresh

    /// <summary>
    /// V401.88: Monotonically increasing version counter for zone data changes.
    /// Used by DepotZoneOverlaySystem to detect when overlay mesh needs rebuilding.
    /// </summary>
    private int m_ZoneDataVersion = 0;

    // =========================================================================
    // LIFECYCLE
    // =========================================================================

    protected override void OnCreate()
    {
        base.OnCreate();

        m_SimulationSystem = World.GetOrCreateSystemManaged<Game.Simulation.SimulationSystem>(); // V443.41

        m_ZoneQuery = GetEntityQuery(
            ComponentType.ReadOnly<DepotZoneData>(),
            ComponentType.Exclude<Temp>(),      // V401.35: Konsistenz mit anderen Queries
            ComponentType.Exclude<Deleted>()    // V401.35: Konsistenz mit anderen Queries
        );

        // V401.35: Pre-defined query for ClearLineAssignmentsForZone
        m_LineAssignmentQuery = GetEntityQuery(
            ComponentType.ReadWrite<LineDepotZoneAssignment>()
        );

        // V400.93: Query für Transport-Depot HAUPTGEBÄUDE (für Depot-ZÄHLUNG)
        // - Building: nur echte Gebäude, keine Sub-Entities
        // - Exclude<Temp>: keine Preview/Ghost/Highlight-Entities beim Hovern
        // - Exclude<Owner>: keine Upgrade-Gebäude (Garagen, Wartungshalle, Elektrobus-Erweiterung)
        //   Upgrade-Gebäude haben einen Owner der auf das Hauptdepot zeigt!
        //   HINWEIS: Upgrades haben auch Fahrzeugkapazität! Für spätere Fahrzeug-Zählung
        //   wird eine SEPARATE Query ohne Exclude<Owner> benötigt.
        m_TransportDepotQuery = GetEntityQuery(
            ComponentType.ReadOnly<Game.Buildings.TransportDepot>(),
            ComponentType.ReadOnly<Building>(),
            ComponentType.ReadOnly<Game.Objects.Transform>(),
            ComponentType.Exclude<Temp>(),
            ComponentType.Exclude<Owner>()
        );

        // V401.14: Initialize zone-depot cache
        m_ZoneIdToDepots = new NativeHashMap<int, NativeList<Entity>>(16, Allocator.Persistent);

        // V401.27: Initialize zone ID lookup
        m_ZoneIdToEntityLookup = new NativeHashMap<int, Entity>(64, Allocator.Persistent);

        // V401.46: Lookups for vehicle stats
        m_TransportDepotLookup = GetComponentLookup<Game.Buildings.TransportDepot>(true);
        m_OwnedVehicleLookup = GetBufferLookup<OwnedVehicle>(true);
        // V401.52: Neue Lookups für korrekte Kapazität + Parked-Check
        m_PrefabRefLookup = GetComponentLookup<PrefabRef>(true);
        m_TransportDepotDataLookup = GetComponentLookup<TransportDepotData>(true);
        m_InstalledUpgradeLookup = GetBufferLookup<InstalledUpgrade>(true);
        m_ParkedCarLookup = GetComponentLookup<ParkedCar>(true);
        m_ParkedTrainLookup = GetComponentLookup<ParkedTrain>(true);
        m_PublicTransportLookup = GetComponentLookup<Game.Vehicles.PublicTransport>(true);  // V401.52b
        m_CargoTransportLookup = GetComponentLookup<Game.Vehicles.CargoTransport>(true);    // V459.1.4 (DZA-4)
        m_CurrentRouteLookup = GetComponentLookup<Game.Routes.CurrentRoute>(true);          // V459.1.4 (DZA-4)
        m_LineAssignmentLookup = GetComponentLookup<LineDepotZoneAssignment>(true);         // V459.1.4 (DZA-4)

        Mod.LogDebug("[DepotZoneSystem] V401.52: System created with zone-depot cache + activity tracking"); // V442.41: DEBUG (Boot-Spur)
    }

    protected override void OnUpdate()
    {
        // No automatic updates — zones are static until edited
    }

    protected override void OnDestroy()
    {
        // V401.14: Dispose all NativeLists in the cache
        if (m_ZoneIdToDepots.IsCreated)
        {
            foreach (var kvp in m_ZoneIdToDepots)
            {
                if (kvp.Value.IsCreated)
                    kvp.Value.Dispose();
            }
            m_ZoneIdToDepots.Dispose();
        }

        if (m_ZoneIdToEntityLookup.IsCreated)
            m_ZoneIdToEntityLookup.Dispose();

        base.OnDestroy();
    }

    /// <summary>
    /// V400.87: CRITICAL — Delete all existing zone entities BEFORE loading.
    /// This prevents duplication when loading a savegame while zones already exist in memory.
    /// OnGamePreload is called BEFORE deserialization, OnGameLoadingComplete is called AFTER.
    /// </summary>
    protected override void OnGamePreload(Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);

        // V400.87: Clear on LoadGame AND NewGame
        // NewGame case: User played, created zones, then started new game without saving
        if (purpose == Purpose.LoadGame || purpose == Purpose.NewGame)
        {
            ClearAllZonesBeforeLoad();
            m_ZoneDataVersion = 0;  // V401.88: Reset version counter on load

            // V401.14: Clear cache before load (old entity references become invalid!)
            ClearZoneDepotCache();
            m_ZoneIdLookupDirty = true;  // V401.27: Force rebuild after load
            // V401.53: Activity history now persisted in DepotZoneData component — no Dictionary to clear
        }
    }

    /// <summary>
    /// V400.87: Delete all existing DepotZone entities to prevent duplication on load.
    /// Uses batch deletion for safety and performance.
    /// </summary>
    private void ClearAllZonesBeforeLoad()
    {
        // WICHTIG: ToEntityArray MUSS vor DestroyEntity aufgerufen werden!
        // Die Query würde sich sonst während der Iteration ändern.
        // V400.94: using für automatisches Dispose (auch bei Exception)
        using var entities = m_ZoneQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
        int count = entities.Length;

        if (count > 0)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Clearing {count} existing zone(s) before load"); // V426.115: Guards gegen String-Interpolation GC-Druck

            // V400.87: Batch-Delete ist sicherer als Schleife mit einzelnen DestroyEntity calls
            EntityManager.DestroyEntity(entities);
        }

        // V400.94: Dispose entfernt — using handled das automatisch
        // Reset ID counter — wird in RecoverAfterLoad() nach dem Laden wiederhergestellt
        m_NextZoneId = 1;
    }

    protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        Mod.LogDebug($"[DepotZoneSystem] V400.87: OnGameLoadingComplete (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)

        m_HasRecoveredAfterLoad = false;
        RecoverAfterLoad();

        // V401.14: Mark cache dirty after load to force rebuild with new entities
        m_ZoneDepotCacheDirty = true;
    }

    // =========================================================================
    // ZONE COUNT (for UI change detection)
    // =========================================================================

    public int GetZoneCount() => m_ZoneQuery.CalculateEntityCount();

    /// <summary>
    /// V401.88: Returns current zone data version. Incremented on any zone mutation.
    /// </summary>
    public int GetZoneDataVersion() => m_ZoneDataVersion;

    /// <summary>
    /// V400.89: Returns total number of transport depots in the game.
    /// Used by UISystem for change detection (refresh when depots built/demolished).
    /// </summary>
    public int GetTotalDepotCount() => m_TransportDepotQuery.CalculateEntityCount();

    // =========================================================================
    // V401.14: ZONE-DEPOT-CACHE METHODS
    // =========================================================================

    /// <summary>
    /// V401.14/V401.50: Invalidate cache - call when zones or depots change.
    /// Also clears dependent VehicleStatsCache (V401.50).
    /// </summary>
    public void InvalidateZoneDepotCache()
    {
        m_ZoneDepotCacheDirty = true;
        m_VehicleStatsCache.Clear();  // V401.50: Depot-Zuordnung könnte sich ändern → Stats neu berechnen
    }

    /// <summary>
    /// V401.14: Clear cache completely - call before save/load.
    /// Disposes all NativeLists but keeps the HashMap allocated.
    /// </summary>
    private void ClearZoneDepotCache()
    {
        if (!m_ZoneIdToDepots.IsCreated)
            return;

        foreach (var kvp in m_ZoneIdToDepots)
        {
            if (kvp.Value.IsCreated)
                kvp.Value.Dispose();
        }
        m_ZoneIdToDepots.Clear();
        m_ZoneDepotCacheDirty = true;
        m_CachedDepotCount = -1;
        m_CachedZoneCount = -1;
        m_LastCacheForceRefreshFrame = 0; // V443.41: Force-Refresh-Anker mit den Counts zuruecksetzen
        m_VehicleStatsCache.Clear();  // V401.50
    }

    /// <summary>
    /// V401.14: Ensure cache is valid, rebuild if necessary.
    /// Call this before using TryGetCachedDepotsInZone.
    /// </summary>
    public void EnsureZoneDepotCacheValid()
    {
        // Auto-detect depot count changes (depot built/demolished)
        int currentDepotCount = m_TransportDepotQuery.CalculateEntityCount();
        int currentZoneCount = m_ZoneQuery.CalculateEntityCount();

        if (currentDepotCount != m_CachedDepotCount || currentZoneCount != m_CachedZoneCount)
        {
            m_ZoneDepotCacheDirty = true;
            m_CachedDepotCount = currentDepotCount;
            m_CachedZoneCount = currentZoneCount;
        }

        // V426.98 (E3-1): Periodischer Force-Refresh — fängt Depot-Verschiebungen ab, die der
        // count-basierte Check oben nicht sieht (gleiche Entity, neue Position).
        // V443.41: Sim-Frame-Differenz statt Aufruf-Zaehler (s. Feld-Kommentar CACHE_FORCE_REFRESH_INTERVAL).
        uint currentFrame = m_SimulationSystem.frameIndex;
        if (currentFrame - m_LastCacheForceRefreshFrame >= CACHE_FORCE_REFRESH_INTERVAL)
        {
            m_LastCacheForceRefreshFrame = currentFrame;
            m_ZoneDepotCacheDirty = true;
        }

        if (!m_ZoneDepotCacheDirty)
            return;

        RebuildZoneDepotCache();
        m_ZoneDepotCacheDirty = false;
    }

    /// <summary>
    /// V401.26: Rebuild the entire zone-depot cache.
    /// This is O(zones × depots × polygon_points) but only runs when cache is dirty.
    /// FIX: Prevents depot from being assigned to multiple zones ("first zone wins").
    /// </summary>
    private void RebuildZoneDepotCache()
    {
        // V401.51: Vehicle stats depend on depot-zone assignments - must invalidate when rebuilding
        m_VehicleStatsCache.Clear();

        // Clear existing cache
        foreach (var kvp in m_ZoneIdToDepots)
        {
            if (kvp.Value.IsCreated)
                kvp.Value.Dispose();
        }
        m_ZoneIdToDepots.Clear();

        // Get all zones and depots
        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);
        using var depots = m_TransportDepotQuery.ToEntityArray(Allocator.Temp);

        if (zones.Length == 0 || depots.Length == 0)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Cache rebuilt (empty: {zones.Length} zones, {depots.Length} depots)"); // V426.115: Guards gegen String-Interpolation GC-Druck
            return;
        }

        // Pre-fetch depot positions to avoid repeated GetComponentData calls
        // V426.98 (E2-1): BEWUSST kein `using` — depotPositions wird per Indexer beschrieben (Z.u.),
        // was bei einer readonly using-Variable CS1654 auslöst. Manueller Dispose unten ist hier der
        // korrekte (und einzige) Weg; Temp wird zudem am Frame-Ende auto-gecleant → kein echtes Leak.
        var depotPositions = new NativeArray<float3>(depots.Length, Allocator.Temp);
        for (int d = 0; d < depots.Length; d++)
        {
            if (EntityManager.HasComponent<Game.Objects.Transform>(depots[d]))
            {
                depotPositions[d] = EntityManager.GetComponentData<Game.Objects.Transform>(depots[d]).m_Position;
            }
            else
            {
                depotPositions[d] = new float3(float.NaN, float.NaN, float.NaN);  // Invalid marker
            }
        }

        // V401.26: Track which depots are already assigned to prevent multi-zone assignment
        var assignedDepots = new NativeHashSet<Entity>(depots.Length, Allocator.Temp);
        int overlapCount = 0;

        // V426.97 (G4-1): Deterministische Overlap-Auflösung. Bei überlappenden Zonen gewinnt ein
        // doppelt enthaltenes Depot bisher die ERSTE Zone in Chunk-Reihenfolge — diese ist aber nach
        // Save/Load NICHT stabil, sodass ein Depot die Zone wechseln konnte. Wir sortieren die Zonen
        // hier nach m_ZoneId aufsteigend (stabiler int, nicht Entity) → die KLEINSTE/älteste Zone-ID
        // gewinnt reproduzierbar. Läuft nur beim (dirty-gated) Cache-Rebuild, nicht pro Frame.
        var sortedZones = new List<Entity>(zones.Length);
        for (int z = 0; z < zones.Length; z++)
            sortedZones.Add(zones[z]);
        sortedZones.Sort((a, b) =>
        {
            int idA = EntityManager.HasComponent<DepotZoneData>(a) ? EntityManager.GetComponentData<DepotZoneData>(a).m_ZoneId : int.MaxValue;
            int idB = EntityManager.HasComponent<DepotZoneData>(b) ? EntityManager.GetComponentData<DepotZoneData>(b).m_ZoneId : int.MaxValue;
            return idA.CompareTo(idB);
        });

        // Build cache for each active zone
        int totalMappings = 0;
        for (int z = 0; z < sortedZones.Count; z++)
        {
            Entity zoneEntity = sortedZones[z];

            if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity))
                continue;

            var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);

            // Skip inactive zones
            if (!zoneData.m_IsActive)
                continue;

            // Get polygon points
            var polygon = GetZonePolygonPoints(zoneEntity);
            if (polygon.Count < 3)
                continue;

            // Create depot list for this zone
            var depotList = new NativeList<Entity>(8, Allocator.Persistent);

            // Check each depot
            for (int d = 0; d < depots.Length; d++)
            {
                // Skip depots with invalid position
                if (float.IsNaN(depotPositions[d].x))
                    continue;

                if (IsPointInPolygon(depotPositions[d], polygon))
                {
                    // V401.26: Check if depot is already assigned to another zone
                    if (assignedDepots.Contains(depots[d]))
                    {
                        // Depot already in another zone - skip. V442.41: Detail je Depot = DEBUG (Summe unten bleibt WARN;
                        // der Rebuild laeuft alle ~1-2 s per Force-Refresh, pro-Depot-WARN waere Dauerspam)
                        Mod.LogDebug($"[DepotZoneSystem] V401.26: Depot {depots[d].Index} already assigned to another zone, skipping for zone {zoneData.m_ZoneId} (overlapping zones?)");
                        overlapCount++;
                        continue;
                    }

                    // First zone wins - assign depot
                    assignedDepots.Add(depots[d]);
                    depotList.Add(depots[d]);
                    totalMappings++;
                }
            }

            // V449.0 (Audit B-4): Doppelte m_ZoneId (zwei Zone-Entities mit derselben Id) ueberschrieb die
            // Persistent-Liste der ersten Zone ohne Dispose => Leak je Rebuild (alle ~2 s per Force-Refresh).
            // Erreichbar: m_NextZoneId wird nicht serialisiert, sondern per RecoverNextZoneId rekonstruiert —
            // Saves aus Staenden vor dieser Recovery konnten nach Load + neuer Zone Duplikate anlegen. Die
            // Zuweisung selbst bleibt (zweite Zone gewinnt, wie bisher); nur die alte Liste wird freigegeben.
            if (m_ZoneIdToDepots.TryGetValue(zoneData.m_ZoneId, out var staleList) && staleList.IsCreated)
                staleList.Dispose();
            m_ZoneIdToDepots[zoneData.m_ZoneId] = depotList;
        }

        depotPositions.Dispose();
        assignedDepots.Dispose();

        if (overlapCount > 0)
        {
            Mod.LogWarn($"[DepotZoneSystem] V401.26: {overlapCount} depot(s) skipped due to zone overlap!"); // V442.41: gleichlautend => der Wiederholungs-Filter in Mod.LogWarn fasst Rebuild-Wiederholungen zusammen
        }

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Cache rebuilt ({zones.Length} zones, {depots.Length} depots, {totalMappings} mappings)"); // V426.115

        // V401.27: Notify dispatch system to rebuild its lookup (AFTER our cache is complete!)
        var dispatchSystem = World.GetExistingSystemManaged<DepotZoneDispatchSystem>();
        dispatchSystem?.InvalidateDepotToZoneLookup();
    }

    /// <summary>
    /// V401.14: Get cached depot list for a zone. Returns true if zone exists in cache.
    /// IMPORTANT: Call EnsureZoneDepotCacheValid() before this!
    /// The returned NativeList is READ-ONLY - do not modify!
    /// </summary>
    public bool TryGetCachedDepotsInZone(int zoneId, out NativeList<Entity> depots)
    {
        return m_ZoneIdToDepots.TryGetValue(zoneId, out depots);
    }

    // =========================================================================
    // ZONE CREATION
    // =========================================================================

    public Entity CreateZone(List<float3> points, uint color = 0)
    {
        if (points == null || points.Count < 3)
        {
            Mod.LogDebug("[DepotZoneSystem] CreateZone failed: Need at least 3 points"); // V442.41: DEBUG (Eingabe-Validierung, kein Anomaliefall)
            return Entity.Null;
        }

        if (points.Count > 20)
        {
            Mod.LogWarn("[DepotZoneSystem] CreateZone: Truncating to 20 points"); // V442.41: WARN (User-Daten werden gekappt = WARN)
            points = points.GetRange(0, 20);
        }

        // V401.41: Check for overlap with existing zones
        if (DoesZoneOverlapWithExisting(points, out int overlappingZoneId))
        {
            Mod.LogWarn($"[DepotZoneSystem] V401.41: CreateZone REJECTED - overlaps with zone {overlappingZoneId}");
            return Entity.Null;
        }

        // Create entity
        Entity zoneEntity = EntityManager.CreateEntity();

        // Calculate centroid
        float3 centroid = CalculateCentroid(points);

        // Add zone data
        int zoneId = m_NextZoneId++;
        var zoneData = DepotZoneData.Create(zoneId, color);
        zoneData.m_PointCount = (byte)points.Count;
        // V448.0: m_Centroid wird nicht mehr gesetzt (DZD Schema 4: nicht serialisiert, kein Leser — V447.0 O-DZD);
        // das lokale centroid dient nur noch dem Log unten.
        EntityManager.AddComponentData(zoneEntity, zoneData);

        // Add polygon points buffer
        var pointBuffer = EntityManager.AddBuffer<DepotZonePoint>(zoneEntity);
        for (int i = 0; i < points.Count; i++)
        {
            pointBuffer.Add(DepotZonePoint.Create(points[i], i));
        }

        Mod.LogInfo($"[DepotZoneSystem] V400.43: Created zone {zoneId} with {points.Count} points at centroid ({centroid.x:F0}, {centroid.z:F0})");

        // V400.74: Automatische Depot-Erkennung beim Erstellen
        int depotCount = CountDepotsInZone(zoneEntity);
        if (depotCount == 0)
        {
            Mod.LogWarn($"[DepotZoneSystem] V400.74: Zone {zoneId} contains NO depots!");
        }
        else
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Zone {zoneId} contains {depotCount} depot(s)"); // V426.115
        }

        // V401.14: Invalidate cache - new zone needs depot mapping
        InvalidateZoneDepotCache();
        m_ZoneIdLookupDirty = true;  // V401.27: Invalidate lookup

        m_ZoneDataVersion++;  // V401.88: Notify overlay system
        return zoneEntity;
    }

    // =========================================================================
    // ZONE DELETION
    // =========================================================================

    /// <summary>
    /// V401.26: Delete a zone and clean up all line assignments.
    /// </summary>
    public bool DeleteZone(Entity zoneEntity)
    {
        if (zoneEntity == Entity.Null || !EntityManager.Exists(zoneEntity))
            return false;

        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity))
            return false;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        int deletedZoneId = zoneData.m_ZoneId;

        Mod.LogInfo($"[DepotZoneSystem] V401.26: Deleting zone {deletedZoneId}");

        // V401.26: Clean up all line assignments for this zone BEFORE deleting
        int clearedLines = ClearLineAssignmentsForZone(deletedZoneId);
        if (clearedLines > 0)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Cleared {clearedLines} line assignment(s) for deleted zone {deletedZoneId}"); // V426.115
        }

        // V401.53: Activity history destroyed with entity (persisted in component)

        EntityManager.DestroyEntity(zoneEntity);

        // V401.14: Invalidate cache - zone removed
        InvalidateZoneDepotCache();
        m_ZoneIdLookupDirty = true;  // V401.27: Invalidate lookup

        m_ZoneDataVersion++;  // V401.88: Notify overlay system
        return true;
    }

    /// <summary>
    /// V401.26: Clear all line assignments for a specific zone ID.
    /// Called when a zone is deleted to prevent lines from being stuck.
    /// V459.1.2 (DZA-2): "Zuweisung loeschen" heisst jetzt die KOMPONENTE ENTFERNEN — die Linie ist danach genauso
    /// "nicht zugewiesen" wie eine, die nie eine Zuweisung hatte. Frueher blieb die Komponente mit ZoneId 0 stehen und das
    /// Filter-Praedikat behandelte "Komponente vorhanden" als "zugewiesen" (die Linie war fuer alle Zonen-Depots gesperrt,
    /// auch fuer offene). Dieselbe Entfernung macht die UI bei zoneId 0 (UISystem.SetLineDepotZone).
    /// </summary>
    private int ClearLineAssignmentsForZone(int zoneId)
    {
        // V401.35: Use pre-defined query from OnCreate
        using var entities = m_LineAssignmentQuery.ToEntityArray(Allocator.Temp);

        int clearedCount = 0;

        for (int i = 0; i < entities.Length; i++)
        {
            Entity lineEntity = entities[i];

            if (!EntityManager.HasComponent<LineDepotZoneAssignment>(lineEntity))
                continue;

            var assignment = EntityManager.GetComponentData<LineDepotZoneAssignment>(lineEntity);

            if (assignment.m_AssignedZoneId == zoneId)
            {
                // Clear the assignment (V459.1.2: Komponente entfernen; `entities` ist ein Snapshot, die Iteration bleibt gueltig)
                EntityManager.RemoveComponent<LineDepotZoneAssignment>(lineEntity);
                clearedCount++;

                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] V401.28: Cleared zone assignment for line {lineEntity.Index}"); // V426.115: Level+Konsistenz-Fix (IsDebugLogging/LogInfo -> Mod.IsDebugLoggingEnabled/LogDebug)
            }
        }

        return clearedCount;
    }

    // =========================================================================
    // ZONE QUERIES
    // =========================================================================

    public NativeList<Entity> GetAllZones(Allocator allocator = Allocator.Temp)
    {
        var result = new NativeList<Entity>(16, allocator);
        // V400.94: using für automatisches Dispose
        using var entities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < entities.Length; i++)
        {
            result.Add(entities[i]);
        }

        return result;
    }

    public Entity GetZoneById(int zoneId)
    {
        // V401.27: O(1) HashMap lookup instead of O(n) linear search
        // Lazy rebuild ensures data is always current
        RebuildZoneIdLookupIfNeeded();

        return m_ZoneIdToEntityLookup.TryGetValue(zoneId, out var entity) ? entity : Entity.Null;
    }

    /// <summary>
    /// V401.27: Rebuild zone ID lookup when dirty. Lazy evaluation - only rebuilds when accessed.
    /// </summary>
    private void RebuildZoneIdLookupIfNeeded()
    {
        if (!m_ZoneIdLookupDirty)
            return;

        m_ZoneIdToEntityLookup.Clear();

        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);
        foreach (var zone in zones)
        {
            if (EntityManager.HasComponent<DepotZoneData>(zone))
            {
                var data = EntityManager.GetComponentData<DepotZoneData>(zone);
                m_ZoneIdToEntityLookup.TryAdd(data.m_ZoneId, zone);
            }
        }

        m_ZoneIdLookupDirty = false;
    }

    // =========================================================================
    // DEPOT DETECTION (V400.74)
    // =========================================================================

    /// <summary>
    /// V400.74: Zählt Transport-Depots innerhalb einer Zone.
    /// V412.7: Zählt Depots in Zone (optimiert, keine List-Allokation).
    /// </summary>
    public int CountDepotsInZone(Entity zoneEntity)
    {
        // Validierung
        if (zoneEntity == Entity.Null || !EntityManager.Exists(zoneEntity))
            return 0;

        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
            return 0;

        var polygon = GetZonePolygonPoints(zoneEntity);
        if (polygon.Count < 3) return 0;

        int count = 0;

        using var depotEntities = m_TransportDepotQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < depotEntities.Length; i++)
        {
            Entity depot = depotEntities[i];
            if (!EntityManager.Exists(depot)) continue;

            if (!EntityManager.HasComponent<Game.Objects.Transform>(depot))
                continue;
            var transform = EntityManager.GetComponentData<Game.Objects.Transform>(depot);

            if (IsPointInPolygon(transform.m_Position, polygon))
            {
                count++;
            }
        }

        return count;
    }

    /// <summary>
    /// V400.74: Prüft ob ein bestimmtes Depot innerhalb einer Zone liegt.
    /// Optimiert für Einzelprüfungen (z.B. beim Vehicle Dispatch).
    /// </summary>
    public bool IsDepotInZone(Entity depotEntity, Entity zoneEntity)
    {
        // Validierung
        if (depotEntity == Entity.Null || zoneEntity == Entity.Null)
            return false;

        if (!EntityManager.Exists(depotEntity) || !EntityManager.Exists(zoneEntity))
            return false;

        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
            return false;

        // Depot muss TransportDepot sein
        if (!EntityManager.HasComponent<Game.Buildings.TransportDepot>(depotEntity))
            return false;

        // Position holen
        if (!EntityManager.HasComponent<Game.Objects.Transform>(depotEntity))
            return false;
        var transform = EntityManager.GetComponentData<Game.Objects.Transform>(depotEntity);

        // Polygon holen und prüfen
        var polygon = GetZonePolygonPoints(zoneEntity);
        if (polygon.Count < 3) return false;

        return IsPointInPolygon(transform.m_Position, polygon);
    }

    // =========================================================================
    // ZONE MODIFICATION
    // =========================================================================

    public bool SetZoneColor(Entity zoneEntity, uint color)
    {
        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        zoneData.m_Color = color;
        EntityManager.SetComponentData(zoneEntity, zoneData);
        m_ZoneDataVersion++;  // V401.88: Notify overlay system
        return true;
    }

    public bool SetZoneName(Entity zoneEntity, string name)
    {
        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        // V426.108 (DZD-1): UTF-8 truncation guard (FixedString64Bytes max 61 UTF-8 bytes)
        // V447.0: Formel-Quelle StringUtils.TruncateToFixedString64 (vorher die V443.43-Schleife inline)
        zoneData.m_ZoneName = new FixedString64Bytes(C2VM.TrafficToolEssentials.Utils.StringUtils.TruncateToFixedString64(name?.Trim()));
        EntityManager.SetComponentData(zoneEntity, zoneData);
        m_ZoneDataVersion++;  // V401.88: Notify overlay system
        return true;
    }

    public bool SetZoneActive(Entity zoneEntity, bool active)
    {
        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        zoneData.m_IsActive = active;
        EntityManager.SetComponentData(zoneEntity, zoneData);

        // V401.15: Active state affects which zones have depots in cache
        InvalidateZoneDepotCache();

        // V401.33: Notify dispatch system about active state change
        var dispatchSystem = World.GetExistingSystemManaged<DepotZoneDispatchSystem>();
        dispatchSystem?.InvalidateZoneCache();

        // V401.36: When DEACTIVATING, clear line assignments to prevent endless loop!
        // Lines would otherwise think they're zone-restricted but their zone doesn't exist
        // in the active cache → ProtectZoneLines kills every request → line gets NO vehicles.
        if (!active)
        {
            int cleared = ClearLineAssignmentsForZone(zoneData.m_ZoneId);
            if (cleared > 0)
            {
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Zone {zoneData.m_ZoneId} deactivated, cleared {cleared} line assignment(s)"); // V426.115
            }
        }

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] Zone {zoneData.m_ZoneId} active: {active}"); // V426.115
        m_ZoneDataVersion++;  // V401.88: Notify overlay system
        return true;
    }

    /// <summary>
    /// V401.43: Set whether unrestricted lines can use depots in this zone.
    /// </summary>
    public bool SetZoneAllowUnrestrictedLines(Entity zoneEntity, bool allow)
    {
        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        zoneData.m_AllowUnrestrictedLines = allow;
        EntityManager.SetComponentData(zoneEntity, zoneData);

        // Notify dispatch system to rebuild lookup
        var dispatchSystem = World.GetExistingSystemManaged<DepotZoneDispatchSystem>();
        dispatchSystem?.InvalidateDepotToZoneLookup();

        if (IsDebugLogging)
            Mod.LogDebug($"[DepotZoneSystem] Zone {zoneData.m_ZoneId} AllowUnrestrictedLines={allow}");

        m_ZoneDataVersion++;  // V401.88: Notify overlay system
        return true;
    }

    /// <summary>
    /// V401.43: Get whether unrestricted lines can use depots in this zone.
    /// </summary>
    public bool GetZoneAllowUnrestrictedLines(Entity zoneEntity)
    {
        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return false;
        return EntityManager.GetComponentData<DepotZoneData>(zoneEntity).m_AllowUnrestrictedLines;
    }

    // =========================================================================
    // V401.46: VEHICLE STATS + ACTIVITY HISTORY
    // =========================================================================

    /// <summary>
    /// V401.52: Get active + max vehicles for a zone.
    /// - MAX: From TransportDepotData.m_VehicleCapacity (combined with upgrades)
    /// - ACTIVE: Vehicles WITHOUT ParkedCar/ParkedTrain components (on route)
    /// Results are cached for 1 second to avoid per-frame recalculation.
    ///
    /// V459.1.4 (DZA-4): ACTIVE ist die Depot-Sicht (Slots "draussen", wie TransportDepotAISystem.cs:264-347 sie fuehrt) —
    /// NICHT "Fahrzeuge der Linien dieser Zone": es zaehlt jedes nicht geparkte Eigentums-Fahrzeug der Zonen-Depots, egal auf
    /// welcher Linie und in welchem Zustand. Damit die Differenz zu den Linien-Fahrzeugen kein Raetsel bleibt, wird ACTIVE
    /// aufgeschluesselt:
    /// - onLines:   faehrt auf einer Linie, die dieser Zone aktiv zugewiesen ist,
    /// - returning: Rueckkehr/Aufgabe der Linie/Wartung (PublicTransport- bzw. CargoTransport-Flags Returning|AbandonRoute|RequiresMaintenance),
    /// - other:     alles uebrige (Fremdlinie, keine Route, Re-Tasking, Depots anderen Typs im Polygon). V459.4 (DZA-5): Re-Tasking-Fremdlinien
    ///              entstehen nicht mehr neu (DepotZoneRetaskGuardSystem); bei geschlossenen Zonen ist "other" ein Abbau-Bestand (Alt-Flotte),
    ///              kein Dauerzustand. V459.4.2: Es gibt keinen aktiven Rueckruf (der Reconcile-Durchlauf des DepotZoneDispatchSystem ist
    ///              entfernt, Begruendung: Klassenkommentar DepotZoneDispatchSystem.Retask.cs) — der Abbau geschieht allein ueber den
    ///              normalen Umlauf der Fahrzeuge (sie verlassen ihre Linie z. B. bei Wartung), "other" sinkt also langsam statt sofort. Fahrzeuge einer OFFENEN Zone auf unzugewiesenen Linien sind erlaubt, zaehlen hier aber
    ///              (noch) als "other" (gemeldet, nicht Teil von DZA-5).
    /// active == onLines + returning + other gilt PER KONSTRUKTION (active wird nie separat gezaehlt).
    /// </summary>
    public (int active, int max, int onLines, int returning, int other) GetZoneVehicleStats(int zoneId)
    {
        // V401.50: Check cache first (1 second TTL)
        float now = UnityEngine.Time.realtimeSinceStartup;
        if (m_VehicleStatsCache.TryGetValue(zoneId, out var cached) &&
            (now - cached.timestamp) < VEHICLE_STATS_CACHE_TTL)
        {
            return (cached.active, cached.max, cached.onLines, cached.returning, cached.other);
        }

        EnsureZoneDepotCacheValid();

        // V459.1.8 (DZA-8): Job-Fences der von diesem System registrierten Lookup-Typen abschliessen, BEVOR wir main-thread
        // lesen. DepotZoneSystem.OnUpdate ist leer und das System steht nicht in der Update-Liste (Mod.cs) — es gab nie einen
        // Fence fuer diese Lookups, obwohl Vanilla-JOBS sie schreiben: Game.Vehicles.ReferencesSystem haelt einen RW-
        // BufferLookup<OwnedVehicle> in einem Job (ReferencesSystem.cs:265; Buffer-Umbau beim Spawn/Despawn), die Fahrzeug-AI-
        // Jobs schreiben PublicTransport.m_State. Ein Buffer-Realloc waehrend des Lesens ist im Editor eine Safety-Exception,
        // im Player ein stilles Race. Dieselbe Klasse und dasselbe Muster wie V443.44 in DepotZoneDispatchSystem.OnUpdate
        // (CompleteDependency VOR den Lookup-Zugriffen); alle Lookups sind in OnCreate registriert. Kosten: hoechstens einmal
        // pro Sekunde und Zone (der TTL-Cache oben faengt den Rest ab).
        CompleteDependency();

        // V401.52: Update all required lookups
        m_OwnedVehicleLookup.Update(this);
        m_PrefabRefLookup.Update(this);
        m_TransportDepotDataLookup.Update(this);
        m_InstalledUpgradeLookup.Update(this);
        m_ParkedCarLookup.Update(this);
        m_ParkedTrainLookup.Update(this);
        m_PublicTransportLookup.Update(this);
        m_CargoTransportLookup.Update(this);   // V459.1.4
        m_CurrentRouteLookup.Update(this);     // V459.1.4
        m_LineAssignmentLookup.Update(this);   // V459.1.4

        int totalMax = 0;
        int onLines = 0;
        int returning = 0;
        int other = 0;

        if (!TryGetCachedDepotsInZone(zoneId, out var depots) || !depots.IsCreated)
        {
            m_VehicleStatsCache[zoneId] = (0, 0, 0, 0, 0, now);
            return (0, 0, 0, 0, 0);
        }

        foreach (var depot in depots)
        {
            if (!EntityManager.Exists(depot)) continue;

            // V401.52: Get depot capacity from prefab (with upgrades combined)
            if (m_PrefabRefLookup.TryGetComponent(depot, out var prefabRef))
            {
                // Get base TransportDepotData from prefab
                if (m_TransportDepotDataLookup.TryGetComponent(prefabRef.m_Prefab, out var depotData))
                {
                    int depotCapacity = depotData.m_VehicleCapacity;

                    // V401.52: Add capacity from installed upgrades
                    if (m_InstalledUpgradeLookup.TryGetBuffer(depot, out var upgrades))
                    {
                        for (int i = 0; i < upgrades.Length; i++)
                        {
                            var upgradeEntity = upgrades[i].m_Upgrade;
                            if (!EntityManager.Exists(upgradeEntity)) continue;  // V401.52b: Validate entity
                            if (m_PrefabRefLookup.TryGetComponent(upgradeEntity, out var upgradePrefabRef) &&
                                m_TransportDepotDataLookup.TryGetComponent(upgradePrefabRef.m_Prefab, out var upgradeDepotData))
                            {
                                depotCapacity += upgradeDepotData.m_VehicleCapacity;
                            }
                        }
                    }

                    totalMax += depotCapacity;
                }
            }

            // V401.52: Count active vehicles (NOT parked = on route)
            if (m_OwnedVehicleLookup.TryGetBuffer(depot, out var ownedVehicles))
            {
                foreach (var owned in ownedVehicles)
                {
                    if (!EntityManager.Exists(owned.m_Vehicle)) continue;

                    switch (ClassifyDepotVehicle(owned.m_Vehicle, zoneId))
                    {
                        case VehicleBucket.OnZoneLines: onLines++; break;
                        case VehicleBucket.Returning:   returning++; break;
                        case VehicleBucket.Other:       other++; break;
                        // VehicleBucket.Skip: geparkt oder DummyTraffic => nicht aktiv
                    }
                }
            }
        }

        // V459.1.4: active wird NICHT separat gezaehlt, sondern aus den drei Eimern summiert (Invariante per Konstruktion)
        int totalActive = onLines + returning + other;

        // V401.50: Cache result
        m_VehicleStatsCache[zoneId] = (totalActive, totalMax, onLines, returning, other, now);
        return (totalActive, totalMax, onLines, returning, other);
    }

    /// <summary>V459.1.4 (DZA-4): Wohin ein Depot-Fahrzeug in GetZoneVehicleStats zaehlt. Skip = nicht aktiv (geparkt/DummyTraffic).</summary>
    private enum VehicleBucket { Skip, OnZoneLines, Returning, Other }

    /// <summary>
    /// V459.1.4 (DZA-4): Ordnet ein Eigentums-Fahrzeug eines Zonen-Depots genau EINEM Eimer zu. Reihenfolge:
    /// 1. DummyTraffic (Test-/Aussenverbindungs-Verkehr) => Skip. V401.52b kannte nur PublicTransport; TDAI ueberspringt es fuer
    ///    PublicTransport UND CargoTransport (TransportDepotAISystem.cs:271/279) — jetzt gleich.
    /// 2. geparkt (ParkedCar/ParkedTrain) => Skip (V401.52: "aktiv" = nicht geparkt).
    /// 3. Rueckkehr/Linie aufgegeben/Wartung => Returning (Fahrzeug faehrt zum Depot bzw. ist in Wartung, egal welche Linie).
    /// 4. faehrt auf einer Linie mit aktiver Zuweisung an DIESE Zone => OnZoneLines.
    /// 5. sonst => Other (Fremdlinie, Re-Tasking, keine Route, fremder Depot-Typ im Polygon; Details zum Abbau s. GetZoneVehicleStats).
    /// </summary>
    private VehicleBucket ClassifyDepotVehicle(Entity vehicle, int zoneId)
    {
        const Game.Vehicles.PublicTransportFlags ptLeaving =
            Game.Vehicles.PublicTransportFlags.Returning |
            Game.Vehicles.PublicTransportFlags.AbandonRoute |
            Game.Vehicles.PublicTransportFlags.RequiresMaintenance;
        const Game.Vehicles.CargoTransportFlags cargoLeaving =
            Game.Vehicles.CargoTransportFlags.Returning |
            Game.Vehicles.CargoTransportFlags.AbandonRoute |
            Game.Vehicles.CargoTransportFlags.RequiresMaintenance;

        bool leaving = false;
        if (m_PublicTransportLookup.TryGetComponent(vehicle, out var publicTransport))
        {
            if ((publicTransport.m_State & Game.Vehicles.PublicTransportFlags.DummyTraffic) != 0)
                return VehicleBucket.Skip;
            leaving = (publicTransport.m_State & ptLeaving) != 0;
        }
        else if (m_CargoTransportLookup.TryGetComponent(vehicle, out var cargoTransport))
        {
            if ((cargoTransport.m_State & Game.Vehicles.CargoTransportFlags.DummyTraffic) != 0)
                return VehicleBucket.Skip;
            leaving = (cargoTransport.m_State & cargoLeaving) != 0;
        }

        // V401.52: Vehicle is ACTIVE if it has NEITHER ParkedCar NOR ParkedTrain
        if (m_ParkedCarLookup.HasComponent(vehicle) || m_ParkedTrainLookup.HasComponent(vehicle))
            return VehicleBucket.Skip;

        if (leaving)
            return VehicleBucket.Returning;

        if (m_CurrentRouteLookup.TryGetComponent(vehicle, out var currentRoute) &&
            m_LineAssignmentLookup.TryGetComponent(currentRoute.m_Route, out var lineAssignment) &&
            lineAssignment.IsRestrictionActive &&
            lineAssignment.m_AssignedZoneId == zoneId)
        {
            return VehicleBucket.OnZoneLines;
        }

        return VehicleBucket.Other;
    }

    /// <summary>
    /// V401.53b: Write activity history directly to StringBuilder (GC-free).
    /// Use this instead of GetZoneActivityHistory() for JSON building.
    /// </summary>
    public void WriteZoneActivityHistoryTo(int zoneId, StringBuilder sb)
    {
        var zoneEntity = GetZoneById(zoneId);
        if (zoneEntity == Entity.Null) return;

        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        zoneData.WriteActivityHistoryTo(sb);
    }

    /// <summary>
    /// V401.53b: Update activity history in DepotZoneData components.
    /// Call from UISystem.UpdateDepotZoneBindings() with current normalizedTime.
    /// Uses ShouldCaptureActivity() for bucket detection and day-wrap handling.
    /// Handles edge cases: TimeSystem null, backwards time jumps, corrupted data.
    /// </summary>
    public void UpdateActivityHistory(float normalizedTime)
    {
        // V401.53b: Skip if normalizedTime is invalid (TimeSystem not ready, game loading)
        // V407: Use IsFinite to also catch Infinity
        if (normalizedTime <= 0f || normalizedTime > 1f || !float.IsFinite(normalizedTime))
            return;

        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        foreach (var zoneEntity in zones)
        {
            // V401.53b: Validate entity still exists (could be deleted mid-iteration)
            if (!EntityManager.Exists(zoneEntity)) continue;
            if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) continue;

            var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);

            // V401.53b: Check for backwards time jump and handle gracefully
            float timeDelta = normalizedTime - zoneData.m_ActLastNormTime;
            bool isBackwardsJump = (timeDelta < -0.167f && timeDelta > -0.8f);

            if (isBackwardsJump)
            {
                // Self-healing: Resync time tracking without adding corrupt sample
                zoneData.m_ActLastNormTime = normalizedTime;
                EntityManager.SetComponentData(zoneEntity, zoneData);
                continue;
            }

            if (zoneData.ShouldCaptureActivity(normalizedTime, out bool isNewDay))
            {
                // Get current active vehicles (uses cached stats)
                // V459.1.4: Die 48h-Historie speichert weiter die Depot-Sicht "active" (Semantik und Schema unveraendert)
                var (active, _, _, _, _) = GetZoneVehicleStats(zoneData.m_ZoneId);

                // Update day counter on day wrap
                if (isNewDay)
                {
                    zoneData.m_ActLastDayNum++;
                }

                // Add sample to ring buffer (sanitizes input internally)
                zoneData.AddActivitySample(active);
                zoneData.m_ActLastNormTime = normalizedTime;

                // Write back to entity
                EntityManager.SetComponentData(zoneEntity, zoneData);
            }
        }
    }

    // =========================================================================
    // POLYGON HELPERS
    // =========================================================================

    // =========================================================================
    // V403: ZONE EDITING — Vertex Manipulation
    // =========================================================================

    /// <summary>
    /// V403: Move a vertex of a zone to a new position.
    /// Returns false if the move would cause self-intersection or if the entity is invalid.
    /// </summary>
    public bool MoveZoneVertex(Entity zoneEntity, int vertexIndex, float3 newPosition)
    {
        // V405 DEBUG: Log entry
        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[V405] MoveZoneVertex: entity={zoneEntity.Index}, idx={vertexIndex}");

        // V403 KRITISCH: Entity-Validierung zuerst!
        if (zoneEntity == Entity.Null || !EntityManager.Exists(zoneEntity))
        {
            // V411a: Silent return - entity invalid
            return false;
        }
        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
        {
            // V411a: Silent return - no buffer
            return false;
        }

        var buffer = EntityManager.GetBuffer<DepotZonePoint>(zoneEntity);
        if (vertexIndex < 0 || vertexIndex >= buffer.Length)
        {
            // V411a: Silent return - index out of bounds
            return false;
        }

        // Validierung: Würde Self-Intersection entstehen?
        var tempPoints = GetZonePolygonPointsCopy(zoneEntity);
        tempPoints[vertexIndex] = newPosition;
        if (WouldCauseSelfIntersectionForEdit(tempPoints, vertexIndex))
        {
            // V411a: Silent return - would self-intersect
            return false;
        }

        // V403.2: Würde Overlap mit ANDERER Zone entstehen?
        if (WouldEditedZoneOverlapWithOthers(zoneEntity, tempPoints, out int overlappingZoneId))
        {
            // V411a: Silent return - would overlap
            return false;
        }

        // Update Buffer
        var point = buffer[vertexIndex];
        point.m_Position = newPosition;
        buffer[vertexIndex] = point;

        // PointCount synchron halten + Cache invalidieren (V448.0: kein Centroid mehr)
        SyncZonePointCount(zoneEntity);
        m_ZoneDataVersion++;
        InvalidateZoneDepotCache();  // V407: Zone geometry changed

        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug("[V405] MoveZoneVertex SUCCESS");
        return true;
    }

    /// <summary>
    /// V403: Insert a new vertex on an edge (after afterIndex).
    /// Returns false if the zone already has 20 points or if the entity is invalid.
    /// </summary>
    public bool InsertZoneVertex(Entity zoneEntity, int afterIndex, float3 position)
    {
        // V405 DEBUG
        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[V405] InsertZoneVertex: entity={zoneEntity.Index}, afterIdx={afterIndex}");

        // V403 KRITISCH: Entity-Validierung zuerst!
        if (zoneEntity == Entity.Null || !EntityManager.Exists(zoneEntity))
        {
            // V411a: Silent return
            return false;
        }
        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
        {
            // V411a: Silent return
            return false;
        }

        var buffer = EntityManager.GetBuffer<DepotZonePoint>(zoneEntity);

        // V403.1: Max 20 Punkte
        if (buffer.Length >= 20)
        {
            // V411a: Silent return - max points
            return false;
        }

        if (afterIndex < 0 || afterIndex >= buffer.Length)
        {
            // V411a: Silent return
            return false;
        }

        int insertIndex = afterIndex + 1;

        // V403.2: Overlap-Check BEVOR wir einfügen
        var tempPoints = GetZonePolygonPointsCopy(zoneEntity);
        tempPoints.Insert(insertIndex, position);

        // V407: Self-intersection check — prüft die zwei neuen Kanten am eingefügten Punkt
        if (WouldCauseSelfIntersectionForEdit(tempPoints, insertIndex))
        {
            // V411a: Silent return - would self-intersect
            return false;
        }

        if (WouldEditedZoneOverlapWithOthers(zoneEntity, tempPoints, out int overlappingZoneId))
        {
            // V411a: Silent return
            return false;
        }

        // Neuen Punkt erstellen
        var newPoint = DepotZonePoint.Create(position, insertIndex);

        // Buffer erweitern und Punkt einfügen
        buffer.Insert(insertIndex, newPoint);

        // Indices der nachfolgenden Punkte aktualisieren
        for (int i = insertIndex + 1; i < buffer.Length; i++)
        {
            var p = buffer[i];
            p.m_Index = (byte)i;
            buffer[i] = p;
        }

        SyncZonePointCount(zoneEntity); // V448.0: ex RecalculateCentroid
        m_ZoneDataVersion++;
        InvalidateZoneDepotCache();  // V407: Zone geometry changed

        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[V405] InsertZoneVertex SUCCESS, count={buffer.Length}");
        return true;
    }

    /// <summary>
    /// V403: Delete a vertex from a zone.
    /// Returns false if the zone would have fewer than 3 points or if the entity is invalid.
    /// </summary>
    public bool DeleteZoneVertex(Entity zoneEntity, int vertexIndex)
    {
        // V405 DEBUG
        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[V405] DeleteZoneVertex: entity={zoneEntity.Index}, idx={vertexIndex}");

        // V403 KRITISCH: Entity-Validierung zuerst!
        if (zoneEntity == Entity.Null || !EntityManager.Exists(zoneEntity))
        {
            // V411a: Silent return
            return false;
        }
        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
        {
            // V411a: Silent return
            return false;
        }

        var buffer = EntityManager.GetBuffer<DepotZonePoint>(zoneEntity);

        // V403.1: Min 3 Punkte
        if (buffer.Length <= 3)
        {
            // V411a: Silent return
            return false;
        }

        if (vertexIndex < 0 || vertexIndex >= buffer.Length)
        {
            // V411a: Silent return
            return false;
        }

        // V403.4: Validierung BEVOR wir löschen
        var tempPoints = GetZonePolygonPointsCopy(zoneEntity);
        tempPoints.RemoveAt(vertexIndex);

        // V408: Self-intersection check (die neue Kante zwischen den Nachbarn könnte andere schneiden)
        if (WouldPolygonSelfIntersect(tempPoints))
        {
            // V411a: Silent return - would self-intersect
            return false;
        }

        if (WouldEditedZoneOverlapWithOthers(zoneEntity, tempPoints, out int overlappingZoneId))
        {
            // V411a: Silent return
            return false;
        }

        // Punkt entfernen
        buffer.RemoveAt(vertexIndex);

        // Indices aktualisieren
        for (int i = vertexIndex; i < buffer.Length; i++)
        {
            var p = buffer[i];
            p.m_Index = (byte)i;
            buffer[i] = p;
        }

        SyncZonePointCount(zoneEntity); // V448.0: ex RecalculateCentroid
        m_ZoneDataVersion++;
        InvalidateZoneDepotCache();  // V407: Zone geometry changed

        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[V405] DeleteZoneVertex SUCCESS, count={buffer.Length}");
        return true;
    }

    /// <summary>
    /// V403: Check if moving a vertex would cause self-intersection.
    /// Tests the two edges connected to the moved vertex against all other edges.
    /// </summary>
    private bool WouldCauseSelfIntersectionForEdit(List<float3> points, int movedIndex)
    {
        int n = points.Count;
        if (n < 4) return false; // Triangle can't self-intersect

        // Die zwei Kanten die am bewegten Punkt hängen
        int prevIdx = (movedIndex - 1 + n) % n;
        int nextIdx = (movedIndex + 1) % n;

        float3 movedPoint = points[movedIndex];
        float3 prevPoint = points[prevIdx];
        float3 nextPoint = points[nextIdx];

        // Prüfe ob die neuen Kanten (prev→moved, moved→next) andere Kanten schneiden
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;

            // Überspringe Kanten die am bewegten Punkt hängen
            if (i == movedIndex || j == movedIndex || i == prevIdx || j == nextIdx)
                continue;

            if (DoLineSegmentsIntersect(prevPoint, movedPoint, points[i], points[j]))
                return true;
            if (DoLineSegmentsIntersect(movedPoint, nextPoint, points[i], points[j]))
                return true;
        }

        return false;
    }

    /// <summary>
    /// V408: Check if a polygon would self-intersect.
    /// Full O(n²) check - tests every edge against every non-adjacent edge.
    /// Used by DeleteZoneVertex where we can't use WouldCauseSelfIntersectionForEdit
    /// (which only checks edges around a specific moved vertex).
    /// </summary>
    private bool WouldPolygonSelfIntersect(List<float3> points)
    {
        int n = points.Count;
        if (n < 4) return false; // Triangle can't self-intersect

        // Check every edge against every non-adjacent edge
        for (int i = 0; i < n; i++)
        {
            int iNext = (i + 1) % n;

            // Start from i+2 to skip adjacent edge
            for (int j = i + 2; j < n; j++)
            {
                // Skip if last edge checking against first (they share vertex 0)
                if (i == 0 && j == n - 1)
                    continue;

                int jNext = (j + 1) % n;

                if (DoLineSegmentsIntersect(points[i], points[iNext], points[j], points[jNext]))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// V402.7.3: hiess RecalculateCentroid (shared temp list, zero GC). V448.0: umbenannt — DepotZoneData.m_Centroid
    /// wird nicht mehr geschrieben (Schema 4: nicht serialisiert, kein Leser, V447.0 O-DZD); uebrig bleibt der
    /// V426.97-PointCount-Sync, den alle drei Vertex-Pfade (Set/Insert/DeleteZoneVertex) hier zentral durchlaufen.
    /// Der alte Name haette gelogen (Doktrin: stale Namen sind aktive Fallen).
    /// </summary>
    public void SyncZonePointCount(Entity zoneEntity)
    {
        if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity)) return;
        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity)) return;

        // V402.7.3: Use shared m_TempPolygonPoints instead of allocating new List
        var points = GetZonePolygonPoints(zoneEntity);
        if (points == null || points.Count < 3) return;

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);
        // V426.97 (B1/H1-1): m_PointCount mit der echten Buffer-Länge synchron halten. Wird bei
        // CreateZone gesetzt, aber InsertZoneVertex/DeleteZoneVertex aktualisierten es bisher nicht →
        // staler Wert wandert in den Spielstand (serialisiert in DepotZoneData, Z.226). Hier zentral
        // (beide Vertex-Pfade laufen durch SyncZonePointCount); (byte)points.Count ist IMMER korrekt
        // (max 20 Punkte → kein Overflow). Kein Schema-Change nötig — nur der Wert wird akkurat.
        zoneData.m_PointCount = (byte)points.Count;
        EntityManager.SetComponentData(zoneEntity, zoneData);
    }

    /// <summary>
    /// V400.75: Get polygon points using shared temp list.
    /// WARNING: Returned list is SHARED and will be overwritten on next call!
    /// Use only for immediate consumption, not for storage or comparison with other polygons.
    /// For safe comparison of multiple polygons, use GetZonePolygonPointsCopy().
    /// </summary>
    public List<float3> GetZonePolygonPoints(Entity zoneEntity)
    {
        m_TempPolygonPoints.Clear();

        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
            return m_TempPolygonPoints;

        var buffer = EntityManager.GetBuffer<DepotZonePoint>(zoneEntity);
        for (int i = 0; i < buffer.Length; i++)
        {
            m_TempPolygonPoints.Add(buffer[i].m_Position);
        }

        return m_TempPolygonPoints;
    }

    /// <summary>
    /// V401.42: Get polygon points as a SAFE COPY.
    /// Use when you need to hold the polygon while calling GetZonePolygonPoints again,
    /// or when comparing multiple polygons simultaneously.
    /// </summary>
    public List<float3> GetZonePolygonPointsCopy(Entity zoneEntity)
    {
        m_TempPolygonPointsCopy.Clear();

        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
            return m_TempPolygonPointsCopy;

        var buffer = EntityManager.GetBuffer<DepotZonePoint>(zoneEntity);
        for (int i = 0; i < buffer.Length; i++)
        {
            m_TempPolygonPointsCopy.Add(buffer[i].m_Position);
        }

        return m_TempPolygonPointsCopy;
    }

    internal static float3 CalculateCentroid(List<float3> points)
    {
        if (points == null || points.Count == 0) return float3.zero;

        float3 sum = float3.zero;
        foreach (var p in points)
        {
            sum += p;
        }
        return sum / points.Count;
    }

    public static bool IsPointInPolygon(float3 point, List<float3> polygon)
    {
        if (polygon == null || polygon.Count < 3) return false;

        bool inside = false;
        int j = polygon.Count - 1;

        for (int i = 0; i < polygon.Count; i++)
        {
            float xi = polygon[i].x, zi = polygon[i].z;
            float xj = polygon[j].x, zj = polygon[j].z;

            if (((zi > point.z) != (zj > point.z)) &&
                (point.x < (xj - xi) * (point.z - zi) / (zj - zi) + xi))
            {
                inside = !inside;
            }

            j = i;
        }

        return inside;
    }

    /// <summary>
    /// V401.42: Check if two line segments intersect.
    /// Uses parametric representation and Cramer's rule.
    /// Returns true if segments have a proper intersection (not at endpoints).
    /// </summary>
    public static bool DoLineSegmentsIntersect(
        float3 p1, float3 p2,  // Segment 1: p1 to p2
        float3 p3, float3 p4)  // Segment 2: p3 to p4
    {
        // Direction vectors
        float d1x = p2.x - p1.x;
        float d1z = p2.z - p1.z;
        float d2x = p4.x - p3.x;
        float d2z = p4.z - p3.z;

        // Cross product of directions (determinant)
        float cross = d1x * d2z - d1z * d2x;

        // If cross is zero, lines are parallel
        if (math.abs(cross) < 1e-6f)
            return false;

        // Vector from p1 to p3
        float dx = p3.x - p1.x;
        float dz = p3.z - p1.z;

        // Parameters t and u for intersection point
        // P = p1 + t * (p2 - p1) = p3 + u * (p4 - p3)
        float t = (dx * d2z - dz * d2x) / cross;
        float u = (dx * d1z - dz * d1x) / cross;

        // Intersection exists if both parameters are in (0, 1)
        // Using open interval to exclude endpoint touches
        const float eps = 1e-6f;
        return t > eps && t < (1.0f - eps) && u > eps && u < (1.0f - eps);
    }

    /// <summary>
    /// V401.42: Check if any edge of polygon A intersects any edge of polygon B.
    /// O(n*m) complexity where n and m are edge counts.
    /// For our use case (max 20 points per zone, max ~10 zones), this is fine.
    /// </summary>
    private static bool DoPolygonEdgesIntersect(List<float3> polygonA, List<float3> polygonB)
    {
        int countA = polygonA.Count;
        int countB = polygonB.Count;

        for (int i = 0; i < countA; i++)
        {
            float3 a1 = polygonA[i];
            float3 a2 = polygonA[(i + 1) % countA];

            for (int j = 0; j < countB; j++)
            {
                float3 b1 = polygonB[j];
                float3 b2 = polygonB[(j + 1) % countB];

                if (DoLineSegmentsIntersect(a1, a2, b1, b2))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// V401.41: Check if a new zone polygon would overlap with any existing zone.
    /// V401.42: Extended with edge intersection check for cross-shaped overlaps.
    ///          Uses GetZonePolygonPointsCopy() for safe multi-polygon comparison.
    /// Check 1: Any vertex of new zone inside existing zone?
    /// Check 2: Any vertex of existing zone inside new zone?
    /// Check 3: Any edge of new zone intersects edge of existing zone? (cross-shaped)
    /// </summary>
    public bool DoesZoneOverlapWithExisting(List<float3> newZonePoints, out int overlappingZoneId)
    {
        overlappingZoneId = 0;

        if (newZonePoints == null || newZonePoints.Count < 3)
            return false;

        // Get all existing zones
        using var zoneEntities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < zoneEntities.Length; i++)
        {
            Entity existingZone = zoneEntities[i];
            if (!EntityManager.Exists(existingZone))
                continue;

            if (!EntityManager.HasComponent<DepotZoneData>(existingZone))
                continue;

            var existingZoneData = EntityManager.GetComponentData<DepotZoneData>(existingZone);

            // V407: Use separate temp list to avoid aliasing (same fix as WouldEditedZoneOverlapWithOthers)
            m_TempOverlapCheckPoints.Clear();
            if (EntityManager.HasBuffer<DepotZonePoint>(existingZone))
            {
                var buffer = EntityManager.GetBuffer<DepotZonePoint>(existingZone);
                for (int j = 0; j < buffer.Length; j++)
                {
                    m_TempOverlapCheckPoints.Add(buffer[j].m_Position);
                }
            }
            var existingPolygon = m_TempOverlapCheckPoints;

            if (existingPolygon.Count < 3)
                continue;

            // Check 1: Any point of NEW zone inside EXISTING zone?
            foreach (var newPoint in newZonePoints)
            {
                if (IsPointInPolygon(newPoint, existingPolygon))
                {
                    overlappingZoneId = existingZoneData.m_ZoneId;
                    return true;
                }
            }

            // Check 2: Any point of EXISTING zone inside NEW zone?
            foreach (var existingPoint in existingPolygon)
            {
                if (IsPointInPolygon(existingPoint, newZonePoints))
                {
                    overlappingZoneId = existingZoneData.m_ZoneId;
                    return true;
                }
            }

            // V401.42 Check 3: Any EDGE of NEW zone intersects EDGE of EXISTING zone?
            // This catches cross-shaped overlaps where no vertices are inside!
            if (DoPolygonEdgesIntersect(newZonePoints, existingPolygon))
            {
                overlappingZoneId = existingZoneData.m_ZoneId;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// V403.2: Check if an EDITED zone would overlap with OTHER zones.
    /// Like DoesZoneOverlapWithExisting, but skips the zone being edited.
    /// </summary>
    public bool WouldEditedZoneOverlapWithOthers(Entity editedZone, List<float3> editedPoints, out int overlappingZoneId)
    {
        overlappingZoneId = 0;

        if (editedPoints == null || editedPoints.Count < 3)
            return false;

        using var zoneEntities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < zoneEntities.Length; i++)
        {
            Entity existingZone = zoneEntities[i];

            // V403.2 KRITISCH: Skip the zone being edited!
            if (existingZone == editedZone)
                continue;

            if (!EntityManager.Exists(existingZone))
                continue;
            if (!EntityManager.HasComponent<DepotZoneData>(existingZone))
                continue;

            var existingZoneData = EntityManager.GetComponentData<DepotZoneData>(existingZone);
            // V406: Use separate temp list to avoid aliasing with editedPoints!
            m_TempOverlapCheckPoints.Clear();
            if (EntityManager.HasBuffer<DepotZonePoint>(existingZone))
            {
                var buffer = EntityManager.GetBuffer<DepotZonePoint>(existingZone);
                for (int j = 0; j < buffer.Length; j++)
                {
                    m_TempOverlapCheckPoints.Add(buffer[j].m_Position);
                }
            }
            var existingPolygon = m_TempOverlapCheckPoints;

            if (existingPolygon.Count < 3)
                continue;

            // Check 1: Any point of EDITED zone inside OTHER zone?
            foreach (var editedPoint in editedPoints)
            {
                if (IsPointInPolygon(editedPoint, existingPolygon))
                {
                    overlappingZoneId = existingZoneData.m_ZoneId;
                    return true;
                }
            }

            // Check 2: Any point of OTHER zone inside EDITED zone?
            foreach (var existingPoint in existingPolygon)
            {
                if (IsPointInPolygon(existingPoint, editedPoints))
                {
                    overlappingZoneId = existingZoneData.m_ZoneId;
                    return true;
                }
            }

            // Check 3: Edge intersection
            if (DoPolygonEdgesIntersect(editedPoints, existingPolygon))
            {
                overlappingZoneId = existingZoneData.m_ZoneId;
                return true;
            }
        }

        return false;
    }

    // =========================================================================
    // SAVE/LOAD RECOVERY
    // =========================================================================

    public void RecoverAfterLoad()
    {
        if (m_HasRecoveredAfterLoad) return;
        m_HasRecoveredAfterLoad = true;

        RecoverNextZoneId();
        CleanupOrphanedAssignments(); // V426.108 (STALE-ZONE-1)

        Mod.LogDebug("[DepotZoneSystem] V400.87: Recovery complete"); // V442.41: DEBUG (Recovery-Spur ohne Zahl)
    }

    // V426.108 (STALE-ZONE-1): Remove LineDepotZoneAssignments referencing deleted zones
    // V459.1.2 (DZA-2): "Zuweisung entfernen" = Komponente entfernen (s. ClearLineAssignmentsForZone). Zusaetzlich MIGRATION:
    // Bestands-Saves tragen Komponenten mit ZoneId 0 ("keine Zone" per UI / Zonen-Loeschung / -Deaktivierung hinterliess sie bis
    // V458 als Dauerzustand). Sie tragen keine Information (0 = keine Zuweisung), machten die Linie aber im Filter-Praedikat zu
    // einer "zugewiesenen" und hielten RequireForUpdate(DepotZoneDispatchSystem) wahr — die Zone blieb "tot" (Depots exklusiv
    // fuer niemanden), obwohl keine Linie mehr zugewiesen war. Verlustfrei und rueckwaertskompatibel (eine aeltere TTE-Version
    // behandelt eine fehlende Komponente wie "nicht zugewiesen"); der naechste Save enthaelt die Komponente nicht mehr.
    private void CleanupOrphanedAssignments()
    {
        using var zoneEntities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        var validZoneIds = new NativeHashSet<int>(zoneEntities.Length, Allocator.Temp);
        for (int i = 0; i < zoneEntities.Length; i++)
        {
            var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntities[i]);
            validZoneIds.Add(zoneData.m_ZoneId);
        }

        using var lineEntities = m_LineAssignmentQuery.ToEntityArray(Allocator.Temp);
        int cleaned = 0;
        int migrated = 0;

        for (int i = 0; i < lineEntities.Length; i++)
        {
            var assignment = EntityManager.GetComponentData<LineDepotZoneAssignment>(lineEntities[i]);
            if (assignment.m_AssignedZoneId > 0 && !validZoneIds.Contains(assignment.m_AssignedZoneId))
            {
                EntityManager.RemoveComponent<LineDepotZoneAssignment>(lineEntities[i]);
                cleaned++;
            }
            else if (assignment.m_AssignedZoneId <= 0)
            {
                EntityManager.RemoveComponent<LineDepotZoneAssignment>(lineEntities[i]);
                migrated++;
            }
        }

        validZoneIds.Dispose();

        if (cleaned > 0)
            Mod.LogInfo($"[DepotZoneSystem] V426.108 STALE-ZONE-1: Cleaned {cleaned} orphaned zone assignments");
        if (migrated > 0)
            Mod.LogInfo($"[DepotZoneSystem] V459.1.2 DZA-2: Removed {migrated} zone-less assignment component(s) (ZoneId 0) - lines count as unassigned now");
    }

    private void RecoverNextZoneId()
    {
        // V400.94: using für automatisches Dispose
        using var entities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        if (entities.Length == 0)
        {
            m_NextZoneId = 1;
            return;  // using disposed trotzdem!
        }

        int maxId = 0;
        for (int i = 0; i < entities.Length; i++)
        {
            var zoneData = EntityManager.GetComponentData<DepotZoneData>(entities[i]);
            if (zoneData.m_ZoneId > maxId) maxId = zoneData.m_ZoneId;
        }

        m_NextZoneId = maxId + 1;
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneSystem] NextZoneId={m_NextZoneId}"); // V426.115
    }
}
