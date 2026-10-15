using System;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Transit;
using Colossal.Mathematics;
using Game;
using Game.Buildings;
using Game.Common;
using Game.Net;
using Game.Pathfind;
using Game.Prefabs;
using Game.Routes;
using Game.Simulation;
using Game.Tools;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V401.11: Eigenes Dispatch-System für Zone-restricted Lines.
///
/// FIXES:
/// - V401.1: Initial implementation
/// - V401.2: Timing fix (EntityManager statt ECB), Heisenbug fix (Lookup refresh)
/// - V401.3: Depot Query fix (Exclude Owner), Multi-Line-Same-Depot fix,
///           Entity validity check, Priority calculation
/// - V401.4: EnqueuePathfinding error handling (revert on failure)
/// - V401.5: Debug logging for first ingame test
/// - V401.8: Blocking requests - block native system even without depot
/// - V401.9: Edge case hardening, self-healing, performance (depot check interval)
/// - V401.10: Cached depot (PendingActivation), single queue, MAX_BLOCKING_REQUESTS
/// - V401.11: Save/Load lifecycle, depot collision check, zone cache force refresh, feature toggle
/// - V401.12: System null-checks, RenderSystem guards (ToolSystem + OverlaySystem)
/// - V401.13: Single depot array per frame, reuse NativeHashSet in ProcessBlockingRequests
/// - V401.14: Zone-depot cache integration (300x faster depot lookup)
/// - V401.15: Deferred entity destruction (Heisenbug fix), SetZoneActive cache invalidation
/// - V401.16: Complete deferred destruction (Phase C + ApplyDispatches)
/// - V401.17: Robust fixes (timeout renews, per-line toggle check, zone reassignment check)
/// - V401.18: Infinite loop fix (check limit in Collect), zone boundary validation in Phase C
/// - V401.19: Deferred renewal (NativeHashMap foreach fix)
/// - V401.20: Phase D staleness fix (RefreshAllLookups after destruction)
/// - V401.31: CRITICAL FIX - System ordering changed to UpdateAfter(TransportDepotAISystem)
///            Protection now works because requests exist when we check them!
/// - V401.32: Performance - Deferred destruction in ProtectZoneDepots, ProtectZoneLines,
///            and ApplyDispatches (Collect→Clean→Destroy, no per-iteration lookup refresh)
/// - V401.32b: CRITICAL FIX - RefreshAllLookups between ProtectZoneDepots and ProtectZoneLines
///             (batch destroy made lookups stale for second protection function)
/// - V401.33: Audit fixes — unrestricted lines allowed on zone-depots, Phase C reversed request
///            handling, event-based zone cache invalidation (replaces force-refresh workaround)
/// - V401.34: FindDepotInZoneFallback — full takeover logic (reversed requests, zone-line priority)
///            consistent with cached path behavior
/// - V401.35: Code quality — Exclude Temp/Deleted on zone query, conditional ProtectZoneLines
///            refresh, Exists() in BuildDepotToZoneLookup
/// - V401.36: CRITICAL FIX — Zone-Depots exklusiv für Zone-Lines (unrestricted blocked),
///            Cached Path IsRestrictionActive check (consistent with Fallback path)
/// - V401.37: ARCHITECTURAL FIX — Filter ServiceDispatch buffer instead of m_TargetRequest.
///            Runs AFTER TransportVehicleDispatchSystem when m_Route is the actual Line.
///            Prevents zone-depots from spawning vehicles for non-zone-lines.
/// - V401.38: Edge case fixes — ApplyDispatches ServiceDispatch cleanup,
///            ProtectZoneLines buffer scan for multi-dispatch scenarios.
/// - V401.39: CRITICAL FIX — ECB migration for entity destruction.
///            EntityManager.DestroyEntity conflicts with other systems' pending ECB commands.
///            All destruction now deferred to EndFrameBarrier for correct ordering.
/// - V401.40: ARCHITECTURAL FIX — Request Redirect statt Request Destroy.
///            FilterServiceDispatches + ProtectZoneLines leiten Requests in die Blocking Queue um
///            statt sie zu zerstören. Verhindert Endlosschleife durch natives System.
///            ZoneId=-1 Konvention für "unrestricted line, needs non-zone depot".
///            FindNonZoneDepot() als Gegenstück zu FindDepotInZone().
/// - V401.41: Performance — Removed verbose per-frame logging.
///            RequireVehicles check in Phase A (early cleanup of disabled lines).
/// - V401.43: AllowUnrestrictedLines support.
///            m_DepotsAllowingUnrestricted tracks zone-depots that allow
///            unrestricted lines. Three critical code locations updated:
///            1. FilterServiceDispatches: Don't filter unrestricted lines from open zones
///            2. ProcessBlockingRequests: Allow activation to open zone-depots
///            3. FindNonZoneDepot: Include open zone-depots in search
///            Zone-stealing is still prevented: assigned lines can't use other zones!
/// - V401.44: Stale cache fix — clear m_DepotToZoneId and m_DepotsAllowingUnrestricted
///            when all zones are deleted. Prevents unrestricted lines from being
///            incorrectly blocked by depots that were in now-deleted zones.
/// - V443.41: Performance (A-2) — Update-Takt auf alle UPDATE_INTERVAL Sim-Frames (Offset aus
///            TransportDepotAISystem BERECHNET, s. GetUpdateOffset) + Early-Return ohne Zonen/
///            Blocking-Requests. Frame-Modulo-Checks auf Fenster-Formel umgestellt.
/// - V443.44: Risiko-Audit — CompleteDependency() vor jedem main-thread Lookup-Zugriff (OnUpdate).
///            Die Vanilla-Dispatch-Jobs (TVDS/Taxi/TDAI) schreiben den ServiceDispatch-Buffer in
///            derselben Phase; ohne Complete war FilterServiceDispatches im Player-Build ein Race.
/// - V459.1:  Dispatch-Audit (workspace/2026-10-14/DepotZone_Dispatch_Audit.md). DZA-1: die Blocking-Aktivierung
///            ERSETZT die umgeleitete Vanilla-Request durch eine eigene, dispatchbare (die alte trug ein stale
///            Dispatched und wurde von TVDS nie erneut dispatcht). DZA-2: Filter-Praedikat prueft die AKTIVE
///            Beschraenkung statt "Komponente vorhanden". DZA-3: In-Flight-Guard (DispatchedRequest-Buffer) plus
///            Karenz bis zum naechsten Linien-Tick nach dem Tod einer eigenen Request. DZA-6: TTE-private
///            Depot-Reservierung statt depot.m_TargetRequest (TDAI zerstoert das Feld bei jedem Spawn).
///            DZA-10/14: Kommentar-Korrekturen. Details: workspace/2026-10-14/V459_DepotZone_Fix_Report.md
/// - V459.4:  DZA-5 Re-Tasking-Absicherung (Partial DepotZoneDispatchSystem.Retask.cs + DepotZoneRetaskGuardSystem +
///            DepotZoneRules). Vanilla widmet Returning-/idle Fahrzeuge DIREKT um (TransportPathfindSetup.cs:104-188: Fahrzeuge
///            mit Kostenbonus als Pfadsuche-Ursprung -> TVDS schreibt den Eintrag in den ServiceDispatch-Buffer des FAHRZEUGS,
///            nicht des Depots) — ein Weg, den der Depot-Filter nie sah. (1) Guard direkt NACH TVDS im selben Frame filtert die
///            Fahrzeug-Buffer, BEVOR die Fahrzeug-AI sie konsumiert; der abgefangene Eintrag kommt ueber den Blocking-Pfad
///            (Drain, s. u.) zu einem gueltigen Depot. (2) Reconcile (alle 32 Frames; V459.4.1: DEAKTIVIERT, s. u.) ruft Fahrzeuge
///            zurueck, die trotzdem auf einer unzulaessigen Linie fahren (Alt-Flotte, Zuweisung nachtraeglich geaendert), per
///            Vanilla-AbandonRoute. Details: workspace/2026-10-14/V459_DZA5_Fix_Report.md
/// - V459.4.1: Reconcile (2) im Release DEAKTIVIERT (Zessons-Entscheidung: AbandonRoute auf lebende Fahrzeuge ist zu invasiv, Wettlauf
///            mit Vanillas CancelAbandon, fuer die Exklusivitaet nicht noetig). Der Aufruf in OnUpdate ist auskommentiert, der Code bleibt
///            kompiliert (dormant); eine Alt-Flotte baut sich ueber den normalen Umlauf der Fahrzeuge ab. Begruendung vollstaendig im
///            Klassenkommentar von DepotZoneDispatchSystem.Retask.cs.
/// - V459.4.2: Reconcile ersatzlos ENTFERNT (toter Code seit V459.4.1): ReconcileZoneVehicles samt Helfern in DepotZoneDispatchSystem.Retask.cs,
///            die Lebenszeichen-Felder m_GuardLastRunFrame / m_GuardFirstRunFrame / m_GuardAliveMaxAgeFrames samt NoteGuardRun (und dessen Aufruf im
///            Guard), RECONCILE_*, m_ReconcileFlaggedTotal und die Kennzahl "Recalled" der FRAME-Zeile. Guard, Depot-Filter, Blocking-Pfad und
///            DepotZoneRules sind unberuehrt; die Gruende gegen einen Rueckruf stehen weiter im Klassenkommentar von DepotZoneDispatchSystem.Retask.cs.
/// </summary>
[UpdateInGroup(typeof(SimulationSystemGroup))]
// V401.37 trug hier [UpdateAfter(typeof(TransportVehicleDispatchSystem))]. V443.41-Hinweis: CS2 IGNORIERT dieses
// Attribut — die reale Reihenfolge kommt aus Mod.SystemSetup. V451.0 (Polish B-1): dort steht NUR noch
// UpdateBefore<DepotZoneDispatchSystem, TransportDepotAISystem> => wir laufen direkt VOR TDAI (SystemOrder.cs:524)
// und damit VOR TVDS (:557) und Taxi (:561) im selben Frame; das bis V450 zusaetzlich registrierte UpdateAt war
// ein ZWEITER Eintrag derselben Phase (Doppel-Lauf je Dispatch-Frame, Log-Beweis s. Mod.cs). Das Attribut sagte
// damit das Gegenteil der Wahrheit ("nach TVDS") und ist entfernt — ein wirkungsloses, falsches Attribut ist eine
// Kommentar-Luege (DOKTRIN: Kommentare sind keine Wahrheit).
public partial class DepotZoneDispatchSystem : GameSystemBase
{
    // ═══════════════════════════════════════════════════════════════
    // SYSTEM REFERENCES
    // ═══════════════════════════════════════════════════════════════

    private PathfindSetupSystem m_PathfindSetupSystem;
    private DepotZoneSystem m_DepotZoneSystem;
    private SimulationSystem m_SimulationSystem;
    private TransitOperationsSystem m_TransitOperationsSystem;  // V401.11: Feature toggle
    private EndFrameBarrier m_EndFrameBarrier;  // V401.39: For deferred entity destruction via ECB

    // ═══════════════════════════════════════════════════════════════
    // ARCHETYPES
    // ═══════════════════════════════════════════════════════════════

    private EntityArchetype m_TransportVehicleRequestArchetype;

    // ═══════════════════════════════════════════════════════════════
    // QUERIES
    // ═══════════════════════════════════════════════════════════════

    private EntityQuery m_ZoneRestrictedLineQuery;
    private EntityQuery m_DepotQuery;
    private EntityQuery m_ZoneQuery;

    // ═══════════════════════════════════════════════════════════════
    // COMPONENT LOOKUPS
    // ═══════════════════════════════════════════════════════════════

    private ComponentLookup<TransportLine> m_TransportLineLookup;
    private ComponentLookup<LineDepotZoneAssignment> m_LineZoneLookup;
    private ComponentLookup<PrefabRef> m_PrefabRefLookup;
    private ComponentLookup<RouteConnectionData> m_RouteConnectionLookup;
    private ComponentLookup<Game.Buildings.TransportDepot> m_TransportDepotLookup;
    private ComponentLookup<TransportDepotData> m_TransportDepotDataLookup;
    private ComponentLookup<DepotZoneData> m_DepotZoneDataLookup;
    private ComponentLookup<TransportVehicleRequest> m_TransportVehicleRequestLookup;

    // V401.37: Buffer lookup for ServiceDispatch filtering
    private BufferLookup<ServiceDispatch> m_ServiceDispatchLookup;

    // V459.1.3 (DZA-3): Vanillas "Fahrzeug unterwegs"-Buchhaltung je Linie (RO). TransportLineSystem zaehlt
    // requests.Length dieses Buffers mit (Decomp TransportLineSystem.cs:223) und raeumt ihn bei jedem Linien-Tick
    // von Eintraegen ohne ServiceRequest auf (CheckRequests :530-539).
    private BufferLookup<DispatchedRequest> m_DispatchedRequestLookup;

    // V459.4 (DZA-5) BEWUSST KEINE Lookups fuer Fahrzeug-Typen (PublicTransport, CargoTransport, CurrentRoute, Owner, OwnedVehicle,
    // RouteVehicle) in diesem System: ein hier angelegter Lookup meldet seinen Typ DAUERHAFT bei diesem System an, und das
    // CompleteDependency() am Anfang von OnUpdate (alle UPDATE_INTERVAL Frames) wartete danach auf jeden Job, der diese Typen
    // liest/schreibt — die Fahrzeug-AIs, Boarding-, Statistik- und Anzeige-Jobs. Wer Fahrzeug-Daten braucht (so fuehrt der Guard
    // m_RequestCount nach), geht ueber den EntityManager, der NUR die Jobs des gerade angefassten Typs abschliesst und nichts dauerhaft anmeldet
    // (entities_proj EntityDataAccess.cs: GetComponentData :716-724 und GetBuffer(isReadOnly) :1494-1511 = CompleteWriteDependency(typeIndex),
    // SetComponentData :748-757 = CompleteReadAndWriteDependency(typeIndex)). V459.4.2: der fruehere Nutzer in diesem System
    // (der Reconcile-Durchlauf) ist entfernt; die Regel gilt unveraendert.

    // ═══════════════════════════════════════════════════════════════
    // CACHES
    // ═══════════════════════════════════════════════════════════════

    private NativeHashMap<int, Entity> m_ZoneIdToEntity;
    private int m_LastZoneCount = -1;

    // V401.24: Reverse lookup for O(1) zone membership check
    private NativeHashMap<Entity, int> m_DepotToZoneId;

    // V401.43: Cache which zone-depots allow unrestricted lines
    private NativeHashSet<Entity> m_DepotsAllowingUnrestricted;

    // V401.27: Dirty flag for depot-to-zone lookup (avoid rebuild every frame)
    private bool m_DepotToZoneIdDirty = true;

    // ═══════════════════════════════════════════════════════════════
    // V459.1: BUCHHALTUNG DER EIGENEN REQUESTS (DZA-3 In-Flight/Karenz, DZA-6 Depot-Reservierung)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V459.1.3/V459.1.6: Buchhaltung ueber die EINE dispatchbare Request, die TTE je Linie erzeugt hat
    /// (geschrieben nur in ApplyDispatches). Lebt NUR im Speicher: Entity-Referenzen werden nie serialisiert,
    /// OnGamePreload leert die Map.
    /// </summary>
    private struct TteRequestRecord
    {
        public Entity Request;        // lebende TTE-Request; Entity.Null = verbraucht/tot (dann zaehlt nur NotBeforeFrame)
        public Entity Depot;          // fuer diese Request reserviertes Depot (nur solange Request lebt)
        public uint CreatedFrame;     // Erzeugungs-Frame (Alter der Reservierung)
        public uint NotBeforeFrame;   // fruehester Frame, ab dem diese Linie wieder eine TTE-Request bekommen darf (Karenz)
        public uint DiagKey;          // V459.7: letzter geloggter Request-Zustand (nur Debug-Logging, 0 = noch nichts)
    }

    /// <summary>Key = Linie. Wird in RefreshRequestTracking je Update gepflegt (Tod erkennen, Karenz setzen, aufraeumen).</summary>
    private NativeHashMap<Entity, TteRequestRecord> m_TteRequests;

    /// <summary>
    /// V459.1.6 (DZA-6): Key = Depot, Value = reservierende Linie. Wird in RefreshRequestTracking jedes Update NEU aus
    /// m_TteRequests abgeleitet — die Reservierung verfaellt dadurch zwangslaeufig mit dem Tod der Request und kann
    /// nie "haengen bleiben" (kein zweiter Lebenszyklus neben dem der Request).
    /// </summary>
    private NativeHashMap<Entity, Entity> m_DepotReservations;

    // V459.1: aus den ECHTEN Vanilla-Systemen gelesen (OnCreate), damit ein CS2-Patch uns mitzieht (Muster V443.41).
    // Die Startwerte sind die Decomp-Werte (gueltige Werte, keine Sentinels — DOKTRIN F-4).
    private uint m_LineTickInterval = 256;          // TransportLineSystem.GetUpdateInterval (Decomp :790-793)
    private uint m_ReservationMaxAgeFrames = 1024;  // 4 x TDAI-Intervall: spaetestens dann ist jede gesunde Request gespawnt

    /// <summary>
    /// V459.1.3: Sicherheitsabstand (2 eigene Update-Takte) auf die Linien-Tick-Karenz — der Tod einer Request wird
    /// bis zu UPDATE_INTERVAL-1 Frames nach dem Ereignis bemerkt.
    /// </summary>
    private const uint LINE_TICK_KARENZ_MARGIN = 2 * UPDATE_INTERVAL;

    // ═══════════════════════════════════════════════════════════════
    // V459.4 (DZA-5): RE-TASKING-ABSICHERUNG (Methoden: DepotZoneDispatchSystem.Retask.cs)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V459.4: Ein vom DepotZoneRetaskGuardSystem aus dem ServiceDispatch-Buffer eines FAHRZEUGS entfernter Vanilla-Dispatch.
    /// Der Guard laeuft im TVDS-Frame (andere Frame-Position als dieses System) und reicht nur diese zwei Entities weiter; die
    /// Blocking-Registrierung (Policy, Lookups) bleibt hier. Lebt NUR im Speicher (Entity-Referenzen werden nie serialisiert).
    /// </summary>
    private struct StrippedVehicleDispatch
    {
        public Entity Line;
        public Entity Request;
    }

    private NativeList<StrippedVehicleDispatch> m_StrippedVehicleDispatches;

    /// <summary>
    /// V459.4: Obergrenze der Uebergabe-Queue. Je TVDS-Lauf entstehen hoechstens so viele Eintraege wie Linien mit offener Request
    /// (<= MAX_BLOCKING_REQUESTS); wir leeren alle UPDATE_INTERVAL Frames. Ueberlauf wird gezaehlt, nicht still verschluckt.
    /// </summary>
    private const int STRIPPED_QUEUE_MAX = 512;

    // V459.4: Kennzahlen seit dem Laden (Debug-FRAME-Zeile; Grundgesamtheit steht jeweils im Log neben der Zahl)
    private int m_StrippedTotal;
    private int m_StrippedOverflow;

    // ═══════════════════════════════════════════════════════════════
    // UPDATE-TAKT (V443.41, A-2 Perf)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V443.41: OnUpdate laeuft nur noch alle UPDATE_INTERVAL Sim-Frames (Engine-Regel: Zweierpotenz,
    /// Decomp UpdateSystem.cs:303). Der einzige Konsument der Depot-ServiceDispatch-Buffer ist
    /// TransportDepotAISystem mit Intervall 256 (Decomp TransportDepotAISystem.cs:1048-1050) — wir
    /// filtern also weiterhin 64x je TDAI-Zyklus. WICHTIG: Jede Frame-Modulo-Bedingung in diesem
    /// System MUSS ueber IsFirstUpdateInWindow laufen — ein rohes `frameIndex % N == 0` ist bei
    /// unserem Offset (s. GetUpdateOffset) NIE wahr.
    /// </summary>
    private const uint UPDATE_INTERVAL = 4;

    // V401.33: Force refresh as defense-in-depth only (event-based invalidation handles normal cases)
    // V443.41: Zaehlt OnUpdate-AUFRUFE, nicht Frames — mit UPDATE_INTERVAL 4 entsprechen 75 Aufrufe den
    // bisherigen 300 Sim-Frames (gleiche Wandzeit; mechanisch gekoppelt statt per Kommentar).
    private int m_ZoneCacheForceRefreshCounter = 0;
    private const int ZONE_CACHE_FORCE_REFRESH_INTERVAL = 300 / (int)UPDATE_INTERVAL;  // Was 60, now backup only

    // ═══════════════════════════════════════════════════════════════
    // STATS
    // ═══════════════════════════════════════════════════════════════

    private int m_RequestsCreatedThisFrame = 0;

    // ═══════════════════════════════════════════════════════════════
    // DEBUG
    // ═══════════════════════════════════════════════════════════════

    // V401.56: Use global debug setting from Mod.Settings
    private static bool IsDebugLogging => Mod.IsDebugLoggingEnabled;

    private void DebugLog(string message)
    {
        if (IsDebugLogging)
            Mod.LogDebug(message);
    }

    // V442.41: Handler-Overload - jeder DebugLog($"...")-Aufruf baut bei Debug AUS keinen String mehr
    // (s. Utils/DebugLogHandler.cs); die vorhandenen if-(IsDebugLogging)-Guards bleiben harmlos stehen.
    private void DebugLog(ref DebugLogHandler message)
    {
        Mod.LogDebug(ref message);
    }

    // ═══════════════════════════════════════════════════════════════
    // BLOCKING REQUESTS (V401.8)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V401.8: Tracks "blocking" requests that wait for a depot to become available.
    /// Key = Line Entity, Value = BlockingRequestInfo
    /// </summary>
    private NativeHashMap<Entity, BlockingRequestInfo> m_BlockingRequests;

    /// <summary>
    /// V401.8: Info about a blocking request waiting for a depot.
    /// </summary>
    private struct BlockingRequestInfo
    {
        public Entity RequestEntity;
        public int ZoneId;
        public uint CreatedFrame;
    }

    /// <summary>
    /// V401.10: Cached depot for activation - avoids double FindDepotInZone call.
    /// </summary>
    private struct PendingActivation
    {
        public Entity LineEntity;
        public Entity DepotEntity;
        public Entity RequestEntity;
        public int ZoneId;
    }

    /// <summary>
    /// V401.40: Zone update for deferred application (cannot modify map during foreach).
    /// </summary>
    private struct ZoneRenewal
    {
        public Entity LineEntity;
        public int NewZoneId;
    }

    /// <summary>
    /// V401.8: How many frames before a blocking request times out and is deleted.
    /// 300 frames = ~5 seconds at 60fps. Allows retry with fresh state.
    /// </summary>
    private const uint BLOCKING_REQUEST_TIMEOUT_FRAMES = 300;

    /// <summary>
    /// V401.9: Only check for available depots every N frames (performance optimization).
    /// 8 frames = ~133ms at 60fps. Fast enough for responsive feel, slow enough to save CPU.
    /// V443.41: Muss ein Vielfaches von UPDATE_INTERVAL bleiben (Konsument: IsFirstUpdateInWindow) —
    /// 8 Frames = jeder 2. OnUpdate-Aufruf.
    /// </summary>
    private const uint BLOCKING_DEPOT_CHECK_INTERVAL = 8;

    /// <summary>
    /// V401.10: Maximum number of concurrent blocking requests.
    /// Safety limit to prevent unbounded memory growth if many lines have no depot.
    /// </summary>
    private const int MAX_BLOCKING_REQUESTS = 500;  // V401.17: Realistic limit for large cities

    // ═══════════════════════════════════════════════════════════════
    // TEMP STRUCT für Collect Phase
    // ═══════════════════════════════════════════════════════════════

    private struct PendingDispatch
    {
        public Entity LineEntity;
        public Entity DepotEntity;  // V401.8: Entity.Null for blocking requests!
        public int ZoneId;
        public float Priority;

        // V459.1.1 (DZA-1): Die von einer Blocking-AKTIVIERUNG abgeloeste (umgeleitete Vanilla- oder Blocking-)Request.
        // Entity.Null bei normalen Collect-Dispatches. ApplyDispatches zerstoert sie, sobald die Ersatz-Request steht.
        public Entity ReplacedRequest;

        // V401.8: True if this is a blocking request (no depot found)
        public bool IsBlocking => DepotEntity == Entity.Null;
    }

    // ═══════════════════════════════════════════════════════════════
    // LIFECYCLE
    // ═══════════════════════════════════════════════════════════════

    protected override void OnCreate()
    {
        base.OnCreate();

        // System references
        m_PathfindSetupSystem = World.GetOrCreateSystemManaged<PathfindSetupSystem>();
        m_DepotZoneSystem = World.GetOrCreateSystemManaged<DepotZoneSystem>();
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
        m_TransitOperationsSystem = World.GetOrCreateSystemManaged<TransitOperationsSystem>();  // V401.11
        m_EndFrameBarrier = World.GetOrCreateSystemManaged<EndFrameBarrier>();  // V401.39

        // Archetype
        m_TransportVehicleRequestArchetype = EntityManager.CreateArchetype(
            ComponentType.ReadWrite<ServiceRequest>(),
            ComponentType.ReadWrite<TransportVehicleRequest>(),
            ComponentType.ReadWrite<RequestGroup>()
        );

        // Queries
        m_ZoneRestrictedLineQuery = GetEntityQuery(
            ComponentType.ReadOnly<TransportLine>(),
            ComponentType.ReadOnly<LineDepotZoneAssignment>(),
            ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.Exclude<Temp>(),
            ComponentType.Exclude<Deleted>()
        );

        // V401.3 FIX: Exclude<Owner> hinzugefügt - konsistent mit DepotZoneSystem!
        // Owner markiert Upgrade-Gebäude (Garagen, Wartungshallen) die zum Hauptdepot gehören
        m_DepotQuery = GetEntityQuery(
            ComponentType.ReadOnly<Game.Buildings.TransportDepot>(),
            ComponentType.ReadOnly<Building>(),
            ComponentType.ReadOnly<PrefabRef>(),
            ComponentType.Exclude<Temp>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Owner>()  // V401.3: Keine Upgrade-Gebäude!
        );

        m_ZoneQuery = GetEntityQuery(
            ComponentType.ReadOnly<DepotZoneData>(),
            ComponentType.Exclude<Temp>(),      // V401.35: Konsistenz mit anderen Queries
            ComponentType.Exclude<Deleted>()    // V401.35: Konsistenz mit anderen Queries
        );

        // V401.27: Realistic initial capacities for large cities
        m_ZoneIdToEntity = new NativeHashMap<int, Entity>(64, Allocator.Persistent);  // ~64 zones
        m_BlockingRequests = new NativeHashMap<Entity, BlockingRequestInfo>(MAX_BLOCKING_REQUESTS, Allocator.Persistent);  // 500
        m_DepotToZoneId = new NativeHashMap<Entity, int>(256, Allocator.Persistent);  // ~256 depots in zones
        m_DepotsAllowingUnrestricted = new NativeHashSet<Entity>(64, Allocator.Persistent);  // V401.43

        // V459.1: Buchhaltung der eigenen Requests (hoechstens ein Eintrag je Linie, hoechstens eine Reservierung je Depot)
        m_TteRequests = new NativeHashMap<Entity, TteRequestRecord>(64, Allocator.Persistent);
        m_DepotReservations = new NativeHashMap<Entity, Entity>(64, Allocator.Persistent);

        // V459.4 (DZA-5): Uebergabe-Queue des Re-Tasking-Guards (Persistent, wird in OnUpdate geleert)
        m_StrippedVehicleDispatches = new NativeList<StrippedVehicleDispatch>(32, Allocator.Persistent);

        RequireForUpdate(m_ZoneRestrictedLineQuery);

        // V401.12: Verify critical system references (should never fail, but defensive)
        if (m_PathfindSetupSystem == null || m_DepotZoneSystem == null || m_SimulationSystem == null)
        {
            Mod.LogError("[DepotZoneDispatch] V401.12: CRITICAL - System reference is null, disabling!");
            Enabled = false;
            return;
        }

        // V443.41: Praemissen-Wache fuer den Update-Takt (DOKTRIN §6 Watchdog-Muster). Unsere Filter-
        // Garantie setzt voraus, dass TDAI NICHT oefter liest als wir laufen. Bricht ein CS2-Patch das
        // (Intervall < UPDATE_INTERVAL), erscheint diese Zeile EINMAL beim Boot — statt still eine
        // Filter-Luecke zu oeffnen. Die Zahlen sind zugleich die Beweiszahl fuer den Ingame-Test.
        var tdai = World.GetOrCreateSystemManaged<TransportDepotAISystem>();
        int tdaiInterval = tdai.GetUpdateInterval(SystemUpdatePhase.GameSimulation);
        int tdaiOffset = tdai.GetUpdateOffset(SystemUpdatePhase.GameSimulation);
        if (tdaiInterval < (int)UPDATE_INTERVAL)
        {
            Mod.LogWarn($"[DepotZoneDispatch] V443.41: TransportDepotAISystem interval {tdaiInterval} < our UPDATE_INTERVAL {UPDATE_INTERVAL} — filter window premise broken, check GetUpdateOffset derivation!");
        }
        // V459.1.3/V459.1.6: Intervalle der beiden Vanilla-Konsumenten aus den ECHTEN Systemen lesen (Muster oben):
        // - Reservierungs-Hoechstalter = 4 TDAI-Zyklen (TVDS-Dispatch <= ~1 Zyklus + TDAI-Spawn <= 1 Zyklus + Reserve),
        // - Karenz nach dem Tod einer eigenen Request = 1 Linien-Tick (TransportLineSystem, Decomp :790-793).
        m_ReservationMaxAgeFrames = 4u * (uint)math.max(1, tdaiInterval);
        m_LineTickInterval = (uint)math.max(1, World.GetOrCreateSystemManaged<TransportLineSystem>().GetUpdateInterval(SystemUpdatePhase.GameSimulation));

        Mod.LogDebug($"[DepotZoneDispatch] V443.41: System created (ECB destruction), update interval={UPDATE_INTERVAL} offset={GetUpdateOffset(SystemUpdatePhase.GameSimulation)} (TDAI interval={tdaiInterval} offset={tdaiOffset}, line tick interval={m_LineTickInterval}, reservation max age={m_ReservationMaxAgeFrames})"); // V442.41: DEBUG (Boot-Spur)
    }

    // ═══════════════════════════════════════════════════════════════
    // UPDATE-TAKT (V443.41, A-2 Perf)
    // ═══════════════════════════════════════════════════════════════

    public override int GetUpdateInterval(SystemUpdatePhase phase)
    {
        return (int)UPDATE_INTERVAL;
    }

    /// <summary>
    /// V443.41: Offset BERECHNET, nicht der Engine-Verteilung ueberlassen. Herleitung [SICHER am Decomp]:
    /// Ein System laeuft bei `(frameIndex &amp; (interval-1)) == offset` (UpdateSystem.cs:241); bei
    /// Default-Offset -1 verteilt Refresh() die Offsets unter allen Systemen gleichen Intervalls
    /// (UpdateSystem.cs:343-368) — fuer uns also unvorhersehbar 0..3. TransportVehicleDispatchSystem
    /// (Intervall 16, verteilter Offset) SCHREIBT den Depot-Buffer, TransportDepotAISystem (Intervall 256,
    /// Offset 32, TransportDepotAISystem.cs:1053-1055) KONSUMIERT ihn. Mit Intervall 1 (bis V443.40)
    /// lief unser Filter in JEDEM Frame nach TVDS, also garantiert vor jedem TDAI-Read. Diese Garantie
    /// bleibt exakt erhalten, wenn wir im Frame DIREKT VOR jedem TDAI-Lauf laufen: dann ist jeder TVDS-Write
    /// gefiltert, BEVOR TDAI ihn liest (Fensterbeweis: V451.0-Absatz unten).
    /// V444.0 FIX (Durchrutscher-Root-Cause K-1): Die alte Formel (tdaiOffset-1)&3 = 3 liess TTE bei
    /// Frame 31 laufen, aber TDAI laeuft bei Frame 32 — und in Frame 32 konnte TVDS NEUE Dispatches
    /// schreiben die TTE nie sah (TTE lief dort nicht). Ergebnis: Zone-Depot spawnte fuer fremde Linien.
    /// Fix: SELBER Frame wie TDAI (tdaiOffset & 3 = 0) + UpdateBefore in Mod.cs => TTE laeuft in Frame 32
    /// DIREKT VOR TDAI und filtert alles, was bis dahin geschrieben wurde.
    /// V451.0-Korrektur (Polish B-1, SystemOrder.cs gegengelesen): TVDS (:557) und Taxi (:561) sind NACH TDAI
    /// (:524) registriert — die Frame-32-Reihenfolge ist TTE → TDAI → TVDS/Taxi, NICHT "TVDS → TTE → TDAI".
    /// Die Garantie bleibt: Writes aus Frame 32 selbst erreichen erst TDAI@288 und sind bei TTE@36 gefiltert;
    /// jeder fruehere Write ist spaetestens 4 Frames spaeter und in jedem TDAI-Frame VOR TDAI gefiltert.
    /// Seit V451.0 ist das UpdateBefore der EINZIGE Eintrag (das zusaetzliche UpdateAt = Doppel-Lauf ist raus).
    /// Aus dem ECHTEN TDAI-System gelesen, damit ein CS2-Patch uns mitzieht (Decomp :1053-1056).
    /// </summary>
    public override int GetUpdateOffset(SystemUpdatePhase phase)
    {
        int tdaiOffset = World.GetOrCreateSystemManaged<TransportDepotAISystem>().GetUpdateOffset(phase);
        return tdaiOffset & ((int)UPDATE_INTERVAL - 1);
    }

    /// <summary>
    /// V443.41: Genau EIN OnUpdate-Aufruf je windowFrames-Fenster — unabhaengig vom Offset. Beweis: Wir
    /// laufen bei Frames F = o + k*UPDATE_INTERVAL; fuer windowFrames = m*UPDATE_INTERVAL nimmt F % windowFrames
    /// der Reihe nach o, o+4, ..., o+windowFrames-4 an — genau ein Wert (o) liegt unter UPDATE_INTERVAL.
    /// Ersetzt die bisherigen `frameIndex % N == 0`-Checks (bei Offset 3 nie wahr). VORAUSSETZUNG:
    /// windowFrames ist ein Vielfaches von UPDATE_INTERVAL (8 und 300 sind es).
    /// </summary>
    private static bool IsFirstUpdateInWindow(uint frame, uint windowFrames)
    {
        return (frame % windowFrames) < UPDATE_INTERVAL;
    }

    protected override void OnDestroy()
    {
        if (m_ZoneIdToEntity.IsCreated)
            m_ZoneIdToEntity.Dispose();

        // V401.8: Dispose blocking requests map
        if (m_BlockingRequests.IsCreated)
            m_BlockingRequests.Dispose();

        if (m_DepotToZoneId.IsCreated)
            m_DepotToZoneId.Dispose();

        // V401.43: Dispose unrestricted depots set
        if (m_DepotsAllowingUnrestricted.IsCreated)
            m_DepotsAllowingUnrestricted.Dispose();

        // V459.1: Buchhaltung der eigenen Requests
        if (m_TteRequests.IsCreated)
            m_TteRequests.Dispose();
        if (m_DepotReservations.IsCreated)
            m_DepotReservations.Dispose();

        // V459.4 (DZA-5): Uebergabe-Queue des Re-Tasking-Guards
        if (m_StrippedVehicleDispatches.IsCreated)
            m_StrippedVehicleDispatches.Dispose();

        base.OnDestroy();
    }

    // ═══════════════════════════════════════════════════════════════
    // SAVE/LOAD LIFECYCLE (V401.11)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V401.11: CRITICAL - Clear blocking requests BEFORE loading new savegame.
    /// Otherwise m_BlockingRequests contains stale Entity references from previous session.
    /// </summary>
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGamePreload(purpose, mode);

        if (IsDebugLogging) Mod.LogDebug($"[DepotZoneDispatch] OnGamePreload (Purpose={purpose}, Mode={mode})"); // V426.115

        // Clear on LoadGame AND NewGame
        if (purpose == Colossal.Serialization.Entities.Purpose.LoadGame ||
            purpose == Colossal.Serialization.Entities.Purpose.NewGame)
        {
            ClearAllBlockingRequests();

            // Reset zone cache to force rebuild
            m_LastZoneCount = -1;
            m_ZoneIdToEntity.Clear();
            m_DepotToZoneIdDirty = true;  // V401.27: Force rebuild after load
            m_ZoneCacheForceRefreshCounter = 0;  // V444.0 K-3: sofortiger Force-Refresh nach Load

            // V418.88: Clear NativeHash containers to prevent stale Entity keys
            // (dirty-flag alone doesn't clear existing entries before rebuild)
            m_DepotToZoneId.Clear();
            m_DepotsAllowingUnrestricted.Clear();

            // V459.1: Entity-Referenzen der eigenen Requests sind nach dem Load ungueltig (nie serialisiert)
            m_TteRequests.Clear();
            m_DepotReservations.Clear();

            // V459.4 (DZA-5): dasselbe fuer die Uebergabe-Queue des Guards; die Kennzahlen seit dem Laden beginnen neu
            m_StrippedVehicleDispatches.Clear();
            m_StrippedTotal = 0;
            m_StrippedOverflow = 0;
        }
    }

    /// <summary>
    /// V459.1.2 (DZA-2): DZDS laeuft nur, solange mindestens eine Linie eine LineDepotZoneAssignment-Komponente
    /// traegt (RequireForUpdate). Seit die UI "keine Zone" durch ENTFERNEN der Komponente ausdrueckt, kann die
    /// letzte Zuweisung verschwinden — dann haelt die Engine uns an. Unsere Blocking-Eintraege und die
    /// Request-Buchhaltung duerfen den Stopp nicht ueberleben: Die Blocking-Requests selbst gehen dabei NICHT
    /// verloren, sie liegen weiter im Slot ihrer Linie und werden von Vanillas TVDS wie jede andere Request
    /// uebernommen (leere PathInformation -> Reset -> frisch -> FindVehicleSource, TVDS.cs:236-243). Gezielt NUR
    /// Maps leeren und weder Barrier noch Entities anfassen: der Pfad bleibt dadurch unabhaengig von der
    /// Abbau-Reihenfolge der Systeme (ob die Engine OnStopRunning beim Weltabbau ruft, ist hier nicht belegt).
    /// </summary>
    protected override void OnStopRunning()
    {
        base.OnStopRunning();

        if (m_BlockingRequests.IsCreated && m_BlockingRequests.Count > 0)
        {
            Mod.LogDebug($"[DepotZoneDispatch] V459.1.2: stopped (no zone-restricted line left), dropping {m_BlockingRequests.Count} blocking entrie(s) - the requests continue as vanilla requests"); // V442.41: DEBUG
            m_BlockingRequests.Clear();
        }
        if (m_TteRequests.IsCreated)
            m_TteRequests.Clear();
        if (m_DepotReservations.IsCreated)
            m_DepotReservations.Clear();
        // V459.4 (DZA-5): eine uebergebene, aber noch nicht registrierte Request laeuft als Vanilla-Request weiter (TVDS-Reset)
        if (m_StrippedVehicleDispatches.IsCreated)
            m_StrippedVehicleDispatches.Clear();
    }

    /// <summary>
    /// V401.11: Cleanup after loading complete - defensive reset.
    /// </summary>
    protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        // Ensure clean state
        m_RequestsCreatedThisFrame = 0;

        Mod.LogDebug($"[DepotZoneDispatch] V401.11: OnGameLoadingComplete (Purpose={purpose}, Mode={mode}), Blocking={m_BlockingRequests.Count}"); // V442.41: DEBUG (Load-Spur)
    }

    /// <summary>
    /// V401.11: Clear all blocking requests - used on Save/Load transitions.
    /// Does NOT destroy request entities (they're saved/loaded by the game).
    /// Just clears our tracking map.
    /// </summary>
    private void ClearAllBlockingRequests()
    {
        int count = m_BlockingRequests.Count;
        m_BlockingRequests.Clear();

        if (count > 0)
        {
            if (IsDebugLogging) Mod.LogDebug($"[DepotZoneDispatch] Cleared {count} blocking request(s) before load"); // V426.115
        }
    }

    /// <summary>
    /// V401.15: Clear blocking requests AND release lines to native system.
    /// Used when feature is disabled globally.
    /// V401.15 FIX: DestroyEntity deferred to after foreach (avoids stale lookups).
    /// </summary>
    private void ClearBlockingRequestsAndRelease()
    {
        // V418.64: CRITICAL FIX — All changes via ECB to avoid mixing direct writes with deferred commands
        // Direct ComponentLookup writes + ECB DestroyEntity in same frame caused native crash in EndFrameBarrier
        if (m_BlockingRequests.Count == 0)
            return;

        var ecb = m_EndFrameBarrier.CreateCommandBuffer();
        int clearedLines = 0;
        int destroyedRequests = 0;

        foreach (var kvp in m_BlockingRequests)
        {
            Entity lineEntity = kvp.Key;
            var info = kvp.Value;

            // Clear line's vehicle request via ECB (not direct write!)
            if (EntityManager.Exists(lineEntity) && m_TransportLineLookup.HasComponent(lineEntity))
            {
                var transportLine = m_TransportLineLookup[lineEntity];
                transportLine.m_VehicleRequest = Entity.Null;
                ecb.SetComponent(lineEntity, transportLine);
                clearedLines++;
            }

            // Destroy request entity via ECB
            if (EntityManager.Exists(info.RequestEntity))
            {
                ecb.DestroyEntity(info.RequestEntity);
                destroyedRequests++;
            }
        }

        m_BlockingRequests.Clear();

        if (clearedLines > 0 || destroyedRequests > 0)
        {
            Mod.LogInfo($"[DepotZoneDispatch] V418.64: Feature disabled, released {clearedLines} line(s), destroyed {destroyedRequests} request(s) via ECB");
        }
    }

    protected override void OnUpdate()
    {
        // V401.22: Log only every ~300 frames (~5 sec at 60fps) to reduce spam
        // V443.41: Fenster-Formel statt `% 300 == 0` (bei unserem Offset nie wahr)
        if (IsDebugLogging && IsFirstUpdateInWindow(m_SimulationSystem.frameIndex, 300))
        {
            int debugLineCount = m_ZoneRestrictedLineQuery.CalculateEntityCount();
            Mod.LogDebug($"[DepotZoneDispatch] V401.22 DEBUG: Lines={debugLineCount}, ActiveZones={m_ZoneIdToEntity.Count}, Blocking={m_BlockingRequests.Count}");
        }

        // V401.11: Skip if feature is globally disabled
        if (m_TransitOperationsSystem != null && !m_TransitOperationsSystem.IsDepotZonesEnabled())
        {
            // Feature disabled - cleanup any existing blocking requests
            if (m_BlockingRequests.Count > 0)
            {
                // V443.44: auch dieser Pfad liest TransportLine main-thread (ClearBlockingRequestsAndRelease),
                // waehrend der TVDS-Job sie noch schreiben kann — s. Beweis-Kommentar unten.
                CompleteDependency();
                RefreshAllLookups();
                ClearBlockingRequestsAndRelease();
            }
            // V459.4 (DZA-5): Uebergabe-Queue des Guards verwerfen (der Guard laeuft bei ausgeschaltetem Feature ohnehin nicht;
            // ein Rest aus der Zeit davor wuerde sonst beim Wiedereinschalten auf laengst veraenderte Requests zeigen)
            if (m_StrippedVehicleDispatches.Length > 0)
                m_StrippedVehicleDispatches.Clear();
            return;
        }

        m_RequestsCreatedThisFrame = 0;

        // V443.44 (Risiko-Audit): Job-Fences der registrierten Typen abschliessen, BEVOR wir main-thread ueber
        // Lookups auf ihre Daten gehen. Der ServiceDispatch-Buffer der Depots wird von Vanilla-JOBS geschrieben:
        // TransportVehicleDispatchSystem (DispatchVehiclesJob, RW-BufferLookup, Decomp :742, Intervall 16),
        // TaxiDispatchSystem (analog :599, Intervall 16) und TransportDepotAISystem (RW-BufferTypeHandle :1158,
        // Intervall 256) — alle in DERSELBEN Phase. V451.0 (Polish B-1): wir laufen per UpdateBefore DIREKT VOR
        // TDAI (SystemOrder.cs:524); TVDS (:557) und Taxi (:561) folgen im selben Frame NACH uns, ihre Jobs eines
        // FRUEHEREN Frames koennen beim Betreten unseres OnUpdate aber noch offen sein (kein Vollsync innerhalb
        // der Phase), waehrend der Vollsync der EndFrameBarrier erst in MainLoop liegt
        // (SystemOrder.cs:49/62). FilterServiceDispatches macht TryGetBuffer + RemoveAt ueber
        // m_ServiceDispatchLookup — ein BufferLookup completet NICHTS (entities_proj BufferLookup.cs:50-67 ist
        // reiner Store-Zugriff; nur EntityManager-Zugriffe syncen). Faellt unser Frame mit einem TVDS-/Taxi-Frame
        // zusammen, baut der Main-Thread den Buffer um, den der Job gerade fuellt: Editor = Safety-Exception,
        // Player-Build (keine Checks) = stilles Race. CompleteDependency() (entities_proj SystemState.cs:336-349)
        // completet via CompleteDependenciesNoChecks fuer jeden RO-Typ die Write-Fence und fuer jeden RW-Typ
        // Write- UND Read-Fences (ComponentDependencyManager.cs:169-172/198-237) — unsere Lookup-Typen (V459.1: 10,
        // inkl. DispatchedRequest) sind seit dem ersten RefreshAllLookups registriert (AddReaderWriter, SystemState.cs:456-462/613-617; der
        // ALLERERSTE OnUpdate war dadurch implizit geschuetzt, jeder weitere nicht). Kosten: Restlaufzeit der
        // Sim-Jobs auf TransportLine/TransportDepot/ServiceDispatch, nur bei aktivem Feature (Early-Return oben)
        // und nur alle UPDATE_INTERVAL Frames; der Vollpfad zahlt in CreateAllRequests (CreateEntity = Vollsync)
        // ohnehin mehr. Reihenfolge VOR RefreshAllLookups wie im UI-Vorbild (UISystem.IntersectionOverviewBindings.cs:144).
        CompleteDependency();

        // PHASE 1: Refresh all lookups
        RefreshAllLookups();

        // PHASE 2: Refresh zone cache
        RefreshZoneCacheIfNeeded();

        // V401.14: Ensure zone-depot cache is valid
        m_DepotZoneSystem.EnsureZoneDepotCacheValid();

        // V401.37: FILTER PHASE — runs AFTER TransportVehicleDispatchSystem filled ServiceDispatch buffers
        // (V451.0: "after" im Datenfluss — im Frame laufen wir VOR TVDS, die Buffer stammen aus dessen frueheren
        // Laeufen; Frame-Reihenfolge s. Klassenkommentar und GetUpdateOffset)
        // 1. BuildDepotToZoneLookup: Create reverse lookup depot→zoneId
        // 2. FilterServiceDispatches: Remove dispatches for non-zone-lines from zone-depot buffers
        //    (m_Route is now the actual Line after pathfinding!)
        if (m_ZoneIdToEntity.Count > 0)
        {
            BuildDepotToZoneLookup();

            if (FilterServiceDispatches())
                RefreshAllLookups();
        }
        else if (m_DepotToZoneIdDirty)
        {
            // V401.44: Clear caches when all zones are deleted
            // Without this, unrestricted lines would still be blocked by
            // depots that WERE in restrictive zones before deletion.
            m_DepotToZoneId.Clear();
            m_DepotsAllowingUnrestricted.Clear();
            m_DepotToZoneIdDirty = false;

            if (IsDebugLogging)
                DebugLog("[DepotZoneDispatch] V401.44: All zones deleted, caches cleared");
        }

        // V459.4 (DZA-5): Vom Re-Tasking-Guard abgefangene Vanilla-Dispatches (Eintraege aus den ServiceDispatch-Buffern von
        // FAHRZEUGEN) als Blocking-Requests uebernehmen. Position: NACH dem Filter (der ggf. dieselbe Linie schon registriert hat)
        // und VOR dem Early-Return darunter — ein frisch uebernommener Eintrag wird so im selben Lauf von ProcessBlockingRequests bedient.
        DrainStrippedVehicleDispatches();

        // V443.41 (A-2 Perf): Ohne aktive Zonen und ohne ausstehende Blocking Requests hat das System
        // NICHTS zu tun — alles darunter ist dann beweisbar ein No-op (ProcessBlockingRequests returnt bei
        // Count 0, ProtectZoneLines laeuft nur bei Zonen, CollectPendingDispatches findet ohne Zone-Eintrag
        // fuer keine Linie einen Treffer => pendingDispatches leer). Gespart werden nur die KOSTEN dieses
        // No-ops: PathfindQueue-Reservierung, ToEntityArray ueber ALLE Depots und ALLE Linien mit Assignment
        // samt Lookups. Greift NACH dem V401.44-Cleanup (der muss beim Loeschen der letzten Zone einmal
        // laufen) und NACH RefreshZoneCacheIfNeeded (das befuellt m_ZoneIdToEntity wieder, sobald der User
        // eine Zone anlegt => naechster Aufruf nimmt wieder den vollen Pfad). Verwaiste Assignments auf
        // Linien sind harmlos (kein Zone-Match moeglich). Geltungsbereich: Staedte MIT Assignment-Komponenten
        // aber OHNE aktive Zone; ohne jedes Assignment blockt bereits RequireForUpdate.
        if (m_ZoneIdToEntity.Count == 0 && m_BlockingRequests.Count == 0)
            return;

        // V459.1.3/V459.1.6: Buchhaltung der eigenen Requests auffrischen (Tod erkennen + Karenz setzen, Reservierungen
        // fuer DIESEN Lauf ableiten). Muss VOR den Depot-Suchen (Phase C, Collect) stehen, die die Reservierungen lesen.
        RefreshRequestTracking();

        // V401.10: Single queue acquisition for entire frame (avoids multiple GetQueue calls)
        var pathfindQueue = m_PathfindSetupSystem.GetQueue(this, 64);

        // V401.13: Single depot array for entire frame (avoids duplicate ToEntityArray)
        using var depots = m_DepotQuery.ToEntityArray(Allocator.Temp);

        // V459.1.1 (DZA-1): Die Dispatch-Liste entsteht jetzt VOR den Blocking-Aktivierungen, weil eine Aktivierung eine
        // Ersatz-Request anfordert (PendingDispatch.ReplacedRequest) und denselben CREATE/APPLY-Pfad nimmt wie jede
        // Collect-Request (vorher: Vanilla-Request in-place anpfaden -> blieb wegen stale Dispatched ohne Wirkung).
        using var pendingDispatches = new NativeList<PendingDispatch>(Allocator.Temp);

        // V401.8 PHASE 3: Process blocking requests FIRST (may free up lines)
        ProcessBlockingRequests(pendingDispatches, depots);

        // V401.37: ProtectZoneLines — protects zone-lines from being served by non-zone depots
        // Still needed! Native system may dispatch zone-lines to normal depots.
        if (m_ZoneIdToEntity.Count > 0)
        {
            if (ProtectZoneLines(depots))
                RefreshAllLookups();
        }

        // V401.24: Debug logging (every 300 frames to reduce spam)
        // V443.41: Fenster-Formel statt `% 300 == 0` (bei unserem Offset nie wahr)
        if (IsDebugLogging && IsFirstUpdateInWindow(m_SimulationSystem.frameIndex, 300))
        {
            int lineCount = m_ZoneRestrictedLineQuery.CalculateEntityCount();
            int zoneCount = m_ZoneIdToEntity.Count;
            int blockingCount = m_BlockingRequests.Count;
            // V459.1: Tracked = Linien mit Eintrag in der Buchhaltung eigener Requests (lebend ODER in Karenz), Reserved =
            // davon aktuell reservierte Depots (Reserved <= Depots; Reserved > Tracked ist unmoeglich) — Messgroessen fuer
            // die Ingame-Pruefung von DZA-3/DZA-6.
            // V459.4: Stripped = vom Guard abgefangene Re-Tasking-Dispatches seit dem Laden (Ueberlauf der Queue in Klammern). Die
            // Grundgesamtheit (Eintraege/Fahrzeuge je Lauf) steht in den Zeilen "[DepotZoneRetaskGuard]". V459.4.2: die Kennzahl
            // "Recalled" (Reconcile) ist mit dem Reconcile entfernt.
            Mod.LogDebug($"[DepotZoneDispatch] === FRAME {m_SimulationSystem.frameIndex} === Lines:{lineCount} Depots:{depots.Length} ActiveZones:{zoneCount} Blocking:{blockingCount} Tracked:{m_TteRequests.Count} Reserved:{m_DepotReservations.Count} Stripped:{m_StrippedTotal} (overflow {m_StrippedOverflow})");
        }

        // PHASE 4: COLLECT (now includes blocking requests; V459.1.1: haengt an die Aktivierungs-Dispatches aus Phase 3 an)
        CollectPendingDispatches(pendingDispatches, depots);

        if (pendingDispatches.Length == 0)
            return;

        // PHASE 5: CREATE
        using var createdRequests = new NativeArray<Entity>(pendingDispatches.Length, Allocator.Temp);
        CreateAllRequests(pendingDispatches, createdRequests);

        // PHASE 6: REFRESH (Heisenbug fix)
        RefreshAllLookups();

        // PHASE 7: APPLY (reuses same pathfindQueue from above)
        ApplyDispatches(pendingDispatches, createdRequests, pathfindQueue);

        // Stats
        if (m_RequestsCreatedThisFrame > 0 && IsDebugLogging) // V426.115
        {
            DebugLog($"[DepotZoneDispatch] Created {m_RequestsCreatedThisFrame} zone-restricted dispatch request(s)");
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // V401.8: BLOCKING REQUEST PROCESSING
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V401.16: Process blocking requests with 4-phase structure.
    /// PHASE A: Collect — no structural changes, lookups remain valid.
    /// PHASE B: Destroy + RefreshAllLookups — deferred entity destruction.
    /// PHASE C: Activate — uses fresh lookups after Phase B.
    /// PHASE D: Final cleanup — destroy entities from Phase C.
    ///
    /// V401.15 FIX: DestroyEntity during foreach invalidates ComponentLookups.
    /// V401.16 FIX: Phase C also uses deferred destruction.
    /// V459.1.1 (DZA-1): Phase C pfadet die Blocking-Request nicht mehr selbst, sondern reiht eine Ersatz-Anforderung
    /// (PendingDispatch mit ReplacedRequest) in <paramref name="pendingDispatches"/> ein; CREATE/APPLY des Aufrufers
    /// erzeugen die frische Request, zerstoeren die abgeloeste und starten die Pfadsuche.
    /// </summary>
    private void ProcessBlockingRequests(NativeList<PendingDispatch> pendingDispatches, NativeArray<Entity> depots)
    {
        if (m_BlockingRequests.Count == 0)
            return;

        uint currentFrame = m_SimulationSystem.frameIndex;
        // V443.41: Fenster-Formel statt `% 8 == 0` — mit Offset 3 waere die alte Bedingung NIE wahr
        // gewesen => Blocking Requests waeren nie aktiviert worden (Linien in Zonen ohne Fahrzeuge).
        bool shouldCheckDepots = IsFirstUpdateInWindow(currentFrame, BLOCKING_DEPOT_CHECK_INTERVAL);

        // ═══════════════════════════════════════════════════════════════
        // PHASE A: COLLECT — no structural changes (no DestroyEntity!)
        // All lookups remain valid throughout this phase.
        // ═══════════════════════════════════════════════════════════════

        using var toRemove = new NativeList<Entity>(Allocator.Temp);          // Lines to remove from map
        using var toDestroy = new NativeList<Entity>(Allocator.Temp);         // Request entities to destroy AFTER foreach
        using var toActivate = new NativeList<PendingActivation>(Allocator.Temp);
        using var reusableDepotSet = new NativeHashSet<Entity>(8, Allocator.Temp);
        using var toDestroyInPhaseC = new NativeList<Entity>(Allocator.Temp);  // V401.16: Deferred destruction for Phase C
        // V401.19: Deferred renewals to avoid NativeHashMap modification during foreach
        using var toRenew = new NativeList<Entity>(Allocator.Temp);
        // V401.40: Deferred zone updates (cannot modify map during foreach)
        using var toRenewWithNewZone = new NativeList<ZoneRenewal>(Allocator.Temp);

        foreach (var kvp in m_BlockingRequests)
        {
            Entity lineEntity = kvp.Key;
            var info = kvp.Value;

            // Check 1: Line still exists?
            if (!EntityManager.Exists(lineEntity) ||
                !m_TransportLineLookup.HasComponent(lineEntity))
            {
                toRemove.Add(lineEntity);
                if (EntityManager.Exists(info.RequestEntity))
                    toDestroy.Add(info.RequestEntity);
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking removed: Line {lineEntity.Index} deleted");
                continue;
            }

            // V401.40: Zone-specific checks depend on entry type
            if (info.ZoneId != -1)
            {
                // ZONE-TARGETING ENTRY: Checks 2, 3, 4

                // Check 2: Zone still exists?
                if (!m_ZoneIdToEntity.ContainsKey(info.ZoneId))
                {
                    var transportLine = m_TransportLineLookup[lineEntity];
                    transportLine.m_VehicleRequest = Entity.Null;
                    m_TransportLineLookup[lineEntity] = transportLine;

                    toRemove.Add(lineEntity);
                    if (EntityManager.Exists(info.RequestEntity))
                        toDestroy.Add(info.RequestEntity);
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking removed: Zone {info.ZoneId} deleted, Line {lineEntity.Index} released");
                    continue;
                }

                // Check 3: Per-Line restriction still enabled?
                if (!m_LineZoneLookup.TryGetComponent(lineEntity, out var currentAssignment) ||
                    !currentAssignment.IsRestrictionActive)
                {
                    // V401.40: Restriction disabled → release to native
                    var transportLine = m_TransportLineLookup[lineEntity];
                    transportLine.m_VehicleRequest = Entity.Null;
                    m_TransportLineLookup[lineEntity] = transportLine;

                    toRemove.Add(lineEntity);
                    if (EntityManager.Exists(info.RequestEntity))
                        toDestroy.Add(info.RequestEntity);
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40: Line {lineEntity.Index} restriction disabled, released to native");
                    continue;
                }

                // Check 4: Zone assignment still matches?
                if (currentAssignment.m_AssignedZoneId != info.ZoneId)
                {
                    // V401.40: Zone changed → update instead of destroy
                    toRenewWithNewZone.Add(new ZoneRenewal
                    {
                        LineEntity = lineEntity,
                        NewZoneId = currentAssignment.m_AssignedZoneId
                    });
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40: Line {lineEntity.Index} zone changed from {info.ZoneId} to {currentAssignment.m_AssignedZoneId}");
                    continue;
                }
            }
            else
            {
                // NON-ZONE ENTRY (ZoneId == -1): Check for newly assigned zone
                if (m_LineZoneLookup.TryGetComponent(lineEntity, out var currentAssignment) &&
                    currentAssignment.IsRestrictionActive)
                {
                    // V401.40: Line got zone-assigned while in non-zone blocking
                    toRenewWithNewZone.Add(new ZoneRenewal
                    {
                        LineEntity = lineEntity,
                        NewZoneId = currentAssignment.m_AssignedZoneId
                    });
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40: Line {lineEntity.Index} now zone-restricted, switching to zone {currentAssignment.m_AssignedZoneId}");
                    continue;
                }
                // Otherwise: still unrestricted, keep searching for non-zone depot
            }

            // Check 5: Consistency - is our request still THE request?
            var currentLine = m_TransportLineLookup[lineEntity];
            if (currentLine.m_VehicleRequest != info.RequestEntity)
            {
                toRemove.Add(lineEntity);
                if (EntityManager.Exists(info.RequestEntity))
                    toDestroy.Add(info.RequestEntity);
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking orphaned: Line {lineEntity.Index} has different request");
                continue;
            }

            // V401.41 Check 5b: Does line still need vehicles?
            // Disabled lines should be removed early, not wait until Phase C activation.
            if ((currentLine.m_Flags & TransportLineFlags.RequireVehicles) == 0)
            {
                currentLine.m_VehicleRequest = Entity.Null;
                m_TransportLineLookup[lineEntity] = currentLine;

                toRemove.Add(lineEntity);
                if (EntityManager.Exists(info.RequestEntity))
                    toDestroy.Add(info.RequestEntity);
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.41: Blocking removed - Line {lineEntity.Index} disabled (RequireVehicles=0)");
                continue;
            }

            // V401.19 Check 6: Timeout? → Queue for renewal (no modification during foreach!)
            // User expects line to stay blocked, not get wrong depot!
            if (currentFrame - info.CreatedFrame > BLOCKING_REQUEST_TIMEOUT_FRAMES)
            {
                toRenew.Add(lineEntity);
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking RENEWAL QUEUED: Line {lineEntity.Index}, Zone {info.ZoneId}");
                continue;
            }

            // Depot search (only every N frames for performance)
            if (shouldCheckDepots)
            {
                reusableDepotSet.Clear();
                // V401.40: Different search for zone vs non-zone entries
                Entity depotEntity;
                if (info.ZoneId == -1)
                    depotEntity = FindNonZoneDepot(lineEntity, depots, reusableDepotSet);
                else
                    depotEntity = FindDepotInZone(lineEntity, info.ZoneId, depots, reusableDepotSet);

                if (depotEntity != Entity.Null)
                {
                    toActivate.Add(new PendingActivation
                    {
                        LineEntity = lineEntity,
                        DepotEntity = depotEntity,
                        RequestEntity = info.RequestEntity,
                        ZoneId = info.ZoneId
                    });
                }
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // PHASE A.5: APPLY RENEWALS — modify map AFTER foreach completes
        // V401.19: NativeHashMap cannot be modified during foreach iteration
        // ═══════════════════════════════════════════════════════════════

        for (int i = 0; i < toRenew.Length; i++)
        {
            Entity lineEntity = toRenew[i];
            if (m_BlockingRequests.TryGetValue(lineEntity, out var existingInfo))
            {
                existingInfo.CreatedFrame = currentFrame;
                m_BlockingRequests[lineEntity] = existingInfo;
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking RENEWED: Line {lineEntity.Index}, Zone {existingInfo.ZoneId}");
            }
        }

        // V401.40: Zone updates (line reassigned to different zone or became unrestricted)
        for (int i = 0; i < toRenewWithNewZone.Length; i++)
        {
            var renewal = toRenewWithNewZone[i];
            if (m_BlockingRequests.TryGetValue(renewal.LineEntity, out var existingInfo))
            {
                existingInfo.ZoneId = renewal.NewZoneId;
                existingInfo.CreatedFrame = currentFrame;
                m_BlockingRequests[renewal.LineEntity] = existingInfo;
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40: Line {renewal.LineEntity.Index} zone updated to " +
                         $"{(renewal.NewZoneId == -1 ? "non-zone" : $"zone {renewal.NewZoneId}")}");
            }
        }

        // ═══════════════════════════════════════════════════════════════
        // PHASE B: STRUCTURAL CHANGES — destroy collected entities.
        // After DestroyEntity, all ComponentLookups become STALE!
        // ═══════════════════════════════════════════════════════════════

        // V401.39: Deferred destruction via ECB
        if (toDestroy.Length > 0)
        {
            var ecb = m_EndFrameBarrier.CreateCommandBuffer();
            for (int i = 0; i < toDestroy.Length; i++)
            {
                if (EntityManager.Exists(toDestroy[i]))
                    ecb.DestroyEntity(toDestroy[i]);
            }
        }

        // Remove invalidated entries from blocking map
        for (int i = 0; i < toRemove.Length; i++)
        {
            m_BlockingRequests.Remove(toRemove[i]);
        }

        // V401.15→V401.39: Refresh lookups (ECB defers destruction, but retained for defense-in-depth)
        if (toDestroy.Length > 0)
            RefreshAllLookups();

        // ═══════════════════════════════════════════════════════════════
        // PHASE C: ACTIVATION — uses fresh lookups from Phase B.
        // ═══════════════════════════════════════════════════════════════

        // V459.1.6: Depots, die in DIESEM Lauf bereits an eine Aktivierung vergeben wurden (s. u.)
        using var activatedDepots = new NativeHashSet<Entity>(8, Allocator.Temp);

        for (int i = 0; i < toActivate.Length; i++)
        {
            var activation = toActivate[i];

            // Already removed in Phase B?
            if (!m_BlockingRequests.ContainsKey(activation.LineEntity))
                continue;

            // Verify request entity still exists
            if (!EntityManager.Exists(activation.RequestEntity))
            {
                if (m_TransportLineLookup.TryGetComponent(activation.LineEntity, out var tl))
                {
                    tl.m_VehicleRequest = Entity.Null;
                    m_TransportLineLookup[activation.LineEntity] = tl;
                }
                m_BlockingRequests.Remove(activation.LineEntity);
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking orphaned: Line {activation.LineEntity.Index}, request externally deleted");
                continue;
            }

            // Does line still need a vehicle?
            if (!m_TransportLineLookup.TryGetComponent(activation.LineEntity, out var line))
                continue;

            if ((line.m_Flags & TransportLineFlags.RequireVehicles) == 0)
            {
                line.m_VehicleRequest = Entity.Null;
                m_TransportLineLookup[activation.LineEntity] = line;

                // V401.16: Deferred destruction (no DestroyEntity during for-loop!)
                if (EntityManager.Exists(activation.RequestEntity))
                    toDestroyInPhaseC.Add(activation.RequestEntity);

                m_BlockingRequests.Remove(activation.LineEntity);
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking removed: Line {activation.LineEntity.Index} no longer needs vehicle");
                continue;
            }

            // Quick validity check on cached depot
            if (!EntityManager.Exists(activation.DepotEntity) ||
                !m_TransportDepotLookup.TryGetComponent(activation.DepotEntity, out var transportDepot))
                continue; // Depot gone, keep waiting

            // V401.40: Verify depot placement is still correct
            if (activation.ZoneId == -1)
            {
                // Non-zone entry: depot must NOT be in a restrictive zone
                if (m_DepotToZoneId.ContainsKey(activation.DepotEntity))
                {
                    // V401.43: Check if this zone-depot allows unrestricted lines
                    if (!m_DepotsAllowingUnrestricted.Contains(activation.DepotEntity))
                    {
                        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.43: Depot {activation.DepotEntity.Index} in restrictive zone, keep waiting");
                        continue;
                    }
                    // V401.43: Zone allows unrestricted - proceed with activation
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.43: Depot {activation.DepotEntity.Index} in open zone, activation allowed");
                }
            }
            else
            {
                // Zone entry: depot must be in the correct zone
                if (!m_ZoneIdToEntity.TryGetValue(activation.ZoneId, out Entity currentZoneEntity) ||
                    !m_DepotZoneSystem.IsDepotInZone(activation.DepotEntity, currentZoneEntity))
                {
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking: Depot {activation.DepotEntity.Index} no longer in zone {activation.ZoneId}, keep waiting");
                    continue;
                }
            }

            // V401.11: Check if depot is still available (not claimed by someone else)
            // V459.1.6 (DZA-6): "belegt" kommt aus der TTE-eigenen Reservierung (Depot -> Linie, aus der Buchhaltung der
            // eigenen Requests abgeleitet), NICHT mehr aus depot.m_TargetRequest. Das Vanilla-Feld gehoert der
            // depot-eigenen reversed Request; TDAI completet es bei JEDEM Spawn (TDAI.cs:725-729) und zerstoerte dabei
            // eine dort geparkte TTE-Request kollateral. Die reversed Request des Depots bleibt dadurch unangetastet.
            if (m_DepotReservations.TryGetValue(activation.DepotEntity, out Entity reservingLine) &&
                reservingLine != activation.LineEntity)
            {
                continue; // Depot von einer anderen TTE-Linie reserviert — keep waiting
            }

            // V459.1.6: Die Reservierung entsteht erst in ApplyDispatches (nach CREATE) — zwei Aktivierungen desselben
            // Laufs duerfen deshalb nicht dasselbe Depot waehlen (frueher verhinderte das der m_TargetRequest-Schreibzugriff).
            if (!activatedDepots.Add(activation.DepotEntity))
                continue;

            // Activate!
            // V459.1.1 (DZA-1) [SICHER, Decomp TransportVehicleDispatchSystem.cs:171-246]: Eine von Vanilla bereits
            // dispatchte (und danach von uns umgeleitete) Request traegt Dispatched(altes Depot) + PathInformation
            // (origin = altes Depot). TVDS ruft DispatchVehicle NUR im Zweig OHNE Dispatched auf; im Dispatched-Zweig
            // kehrt es zurueck, resettet die Request erst nach 2 Zyklen (m_FailCount++, exponentielles Backoff,
            // SimulationUtils.cs:168-172) und Vanilla waehlt dann wieder dasselbe geschlossene Zonen-Depot — Livelock
            // (Log 2026-10-14, nachgezaehlt: 188 sichtbare Aktivierungen EINER Linie in 73 min; "Available" der Ziel-
            // Depots in allen 187 FOUND-Zeilen unveraendert 12/15/1 => kein einziger Spawn).
            // Die Request in place "dispatchbar zu machen" hiesse, Vanillas Request-Zustandsmaschine mitzusteuern
            // (Dispatched, PathInformation, PathElement, m_FailCount/m_Cooldown, ein evtl. gerade laufender Vanilla-Pfad,
            // dessen spaeteres Ergebnis den unseren ueberschreiben wuerde). Deshalb ERSETZEN wir sie: der Eintrag geht als
            // PendingDispatch in denselben CREATE/APPLY-Pfad wie jede Zonen-Linien-Request (frische Request mit sauberem
            // Zustand + Pfadsuche zum gewaehlten Depot, die laut Log funktioniert); ApplyDispatches zerstoert die abgeloeste.
            pendingDispatches.Add(new PendingDispatch
            {
                LineEntity = activation.LineEntity,
                DepotEntity = activation.DepotEntity,
                ZoneId = activation.ZoneId,
                Priority = ComputeDepotPriority(transportDepot),
                ReplacedRequest = activation.RequestEntity
            });
            m_BlockingRequests.Remove(activation.LineEntity);
            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking ACTIVATED: Line {activation.LineEntity.Index} -> Depot {activation.DepotEntity.Index}, Zone {activation.ZoneId} (replacing request {activation.RequestEntity.Index})");
        }

        // ═══════════════════════════════════════════════════════════════
        // PHASE D: FINAL CLEANUP — destroy entities collected in Phase C.
        // ═══════════════════════════════════════════════════════════════

        // V401.39: Deferred destruction via ECB
        if (toDestroyInPhaseC.Length > 0)
        {
            var ecb = m_EndFrameBarrier.CreateCommandBuffer();
            for (int i = 0; i < toDestroyInPhaseC.Length; i++)
            {
                if (EntityManager.Exists(toDestroyInPhaseC[i]))
                    ecb.DestroyEntity(toDestroyInPhaseC[i]);
            }
        }

        // V401.20→V401.39: Refresh lookups (ECB defers destruction, but retained for defense-in-depth)
        if (toDestroyInPhaseC.Length > 0)
            RefreshAllLookups();
    }

    // ═══════════════════════════════════════════════════════════════
    // V401.24: ZONE-DEPOT PROTECTION ("Türsteher-Modus")
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V401.27: Build reverse lookup (depot → zoneId) from forward lookup.
    /// Only rebuilds when dirty flag is set (zone created/deleted, depot built/demolished).
    /// TIMING: Called AFTER EnsureZoneDepotCacheValid(), so zone-depot cache is always fresh.
    /// </summary>
    private void BuildDepotToZoneLookup()
    {
        // V401.27: Skip rebuild if not dirty
        if (!m_DepotToZoneIdDirty)
            return;

        m_DepotToZoneId.Clear();
        m_DepotsAllowingUnrestricted.Clear();  // V401.43: Clear unrestricted cache

        var zoneIds = m_ZoneIdToEntity.GetKeyArray(Allocator.Temp);

        try
        {
            foreach (var zoneId in zoneIds)
            {
                // V401.43: Check if this zone allows unrestricted lines
                Entity zoneEntity = m_ZoneIdToEntity[zoneId];
                bool allowUnrestricted = false;
                if (m_DepotZoneDataLookup.TryGetComponent(zoneEntity, out var zoneData))
                {
                    allowUnrestricted = zoneData.m_AllowUnrestrictedLines;
                }

                if (m_DepotZoneSystem.TryGetCachedDepotsInZone(zoneId, out var depots) && depots.IsCreated)
                {
                    foreach (var depot in depots)
                    {
                        // V401.35: Defensive check - depot might have been destroyed since cache rebuild
                        if (EntityManager.Exists(depot))
                        {
                            m_DepotToZoneId.TryAdd(depot, zoneId);

                            // V401.43: Track depots that allow unrestricted lines
                            if (allowUnrestricted)
                            {
                                m_DepotsAllowingUnrestricted.Add(depot);
                            }
                        }
                    }
                }
            }
        }
        finally
        {
            zoneIds.Dispose();
        }

        m_DepotToZoneIdDirty = false;  // V401.27: Mark as clean

        if (IsDebugLogging)
            DebugLog($"[DepotZoneDispatch] V401.43: DepotToZoneId rebuilt ({m_DepotToZoneId.Count} entries, {m_DepotsAllowingUnrestricted.Count} allow unrestricted)");
    }

    /// <summary>
    /// V401.27: Called by DepotZoneSystem when zone-depot cache is rebuilt.
    /// Forces rebuild of depot-to-zone lookup on next access.
    /// </summary>
    public void InvalidateDepotToZoneLookup()
    {
        m_DepotToZoneIdDirty = true;
    }

    /// <summary>
    /// V401.33: Called by DepotZoneSystem when zone active state changes.
    /// Forces rebuild of zone cache on next frame.
    /// </summary>
    public void InvalidateZoneCache()
    {
        m_LastZoneCount = -1;  // Force rebuild
        m_DepotToZoneIdDirty = true;
        DebugLog("[DepotZoneDispatch] V401.33: Zone cache invalidated (external notification)");
    }

    /// <summary>
    /// V401.37: Filter ServiceDispatch buffers on zone-depots.
    /// Removes dispatch entries for lines that don't belong to the depot's zone.
    /// Runs AFTER TransportVehicleDispatchSystem (m_Route is now the actual Line) — im Datenfluss; im Frame laufen
    /// wir seit V451.0 VOR TVDS und sehen dessen Writes aus frueheren Frames (s. GetUpdateOffset).
    /// Returns true if any entities were destroyed via fallback (caller must RefreshAllLookups!).
    ///
    /// V401.40: REDIRECT PATTERN — Requests werden in die Blocking Queue umgeleitet statt zerstört.
    /// Fallback (destroy) nur bei voller Queue oder verwaisten Requests.
    /// Phase 1: ITERATE buffers, RemoveAt invalid entries, REDIRECT to blocking queue
    /// Phase 2: CLEAN references — only for fallback entries
    /// Phase 3: DESTROY batch — only for fallback entries
    ///
    /// V459.1.2 (DZA-2): Praedikat "gueltig fuer diese Zone" = AKTIVE Beschraenkung an diese Zone ODER (keine aktive
    /// Beschraenkung UND offenes Depot) — nicht mehr "Komponente vorhanden".
    /// V459.1.6 (DZA-6): Die `depot.m_TargetRequest`-Aufraeumschritte in Filter/Protect (Duplikat-Zweig, Redirect, Phase 2) sind seit
    /// V459.1.6 reine LEGACY-Mauern: TTE schreibt das Vanilla-Feld nicht mehr, ein Treffer ist nur aus Alt-Saves moeglich.
    /// </summary>
    private bool FilterServiceDispatches()
    {
        if (m_ZoneIdToEntity.Count == 0)
            return false;

        var zoneIds = m_ZoneIdToEntity.GetKeyArray(Allocator.Temp);
        int totalFiltered = 0;

        // Deferred destruction lists (V401.32 pattern)
        using var requestsToDestroy = new NativeList<Entity>(Allocator.Temp);
        using var depotsToClean = new NativeList<Entity>(Allocator.Temp);
        using var linesToClean = new NativeList<Entity>(Allocator.Temp);

        try
        {
            // ── Phase 1: ITERATE zone-depot buffers, RemoveAt invalid entries ──
            foreach (var zoneId in zoneIds)
            {
                if (!m_DepotZoneSystem.TryGetCachedDepotsInZone(zoneId, out var depots) || !depots.IsCreated)
                    continue;

                foreach (var depot in depots)
                {
                    if (!EntityManager.Exists(depot))
                        continue;

                    if (!m_ServiceDispatchLookup.TryGetBuffer(depot, out var dispatchBuffer))
                        continue;

                    if (dispatchBuffer.Length == 0)
                        continue;

                    // Reverse iterate for safe RemoveAt
                    for (int i = dispatchBuffer.Length - 1; i >= 0; i--)
                    {
                        Entity requestEntity = dispatchBuffer[i].m_Request;

                        if (!m_TransportVehicleRequestLookup.TryGetComponent(requestEntity, out var request))
                        {
                            // V442.63: NOT a TransportVehicleRequest — skip, don't remove!
                            // TaxiDispatchSystem writes TaxiRequests into the same ServiceDispatch
                            // buffer. Removing them breaks taxi dispatch from zone-depots.
                            // Only entries that fail EntityManager.Exists are truly stale.
                            if (!EntityManager.Exists(requestEntity))
                            {
                                dispatchBuffer.RemoveAt(i);
                                totalFiltered++;
                            }
                            continue;
                        }

                        Entity lineEntity = request.m_Route;

                        // Reversed requests (m_Route = Depot) are OK — skip
                        if (!m_TransportLineLookup.HasComponent(lineEntity))
                            continue;

                        // Check if line belongs to this zone
                        // V459.1.2 (DZA-2): "unzugewiesen" heisst KEINE AKTIVE Beschraenkung — nicht "keine Komponente".
                        // Frueher stand hier `TryGetComponent ? (aktiv && gleiche Zone) : offene Zone`: eine Linie mit
                        // Komponente aber ohne aktive Beschraenkung (ZoneId 0 nach "keine Zone"/Zonen-Loeschung/-Deaktivierung,
                        // oder m_IsEnabled=false) fiel in den ersten Zweig und war fuer JEDES Zonen-Depot ungueltig — auch
                        // fuer offene ("Fuer nicht zugewiesene Linien oeffnen" wirkte nur fuer Linien, die NIE eine Zuweisung
                        // hatten). Alle uebrigen Stellen (ShouldCreateRequestForLine, ProtectZoneLines, FindDepotInZone,
                        // FindNonZoneDepot, Redirect-Ziel unten) nutzen bereits IsRestrictionActive — jetzt auch dieses Praedikat.
                        // V459.4: FORMEL-QUELLE-SPIEGEL — dieselbe Entscheidung trifft DepotZoneRules.IsLineAllowedForDepot (Guard fuer die
                        // Fahrzeug-Buffer; V459.4.2: der Reconcile als zweiter Nutzer ist entfernt). Wer dieses Praedikat aendert, aendert
                        // DepotZoneRules und ProtectZoneLines 1A/1B im selben Schritt.
                        bool lineRestricted = m_LineZoneLookup.TryGetComponent(lineEntity, out var lineZone) && lineZone.IsRestrictionActive;
                        bool isValidForZone = lineRestricted
                            // V401.43: aktive Zuweisung an eine ANDERE Zone → NOT valid, auch wenn diese Zone offen ist
                            // (kein Zone-Stealing!)
                            ? lineZone.m_AssignedZoneId == zoneId
                            // V401.43: unzugewiesene (oder deaktivierte) Linie → nur Depots offener Zonen
                            : m_DepotsAllowingUnrestricted.Contains(depot);

                        if (isValidForZone)
                            continue;

                        // V401.40: REDIRECT PATTERN — Request umleiten statt zerstören
                        dispatchBuffer.RemoveAt(i);
                        totalFiltered++;

                        // Check: Blocking Queue Kapazität
                        if (m_BlockingRequests.Count >= MAX_BLOCKING_REQUESTS)
                        {
                            // Fallback: Release to native (nicht ideal, aber besser als Absturz)
                            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40 WARNING: Blocking queue full, " +
                                     $"line {lineEntity.Index} released to native system");
                            requestsToDestroy.Add(requestEntity);
                            depotsToClean.Add(depot);
                            linesToClean.Add(lineEntity);
                            continue;
                        }

                        // Check: Line bereits in Blocking? (verhindert Duplikate)
                        if (m_BlockingRequests.ContainsKey(lineEntity))
                        {
                            var existingBlockInfo = m_BlockingRequests[lineEntity];

                            // Clean depot.m_TargetRequest
                            if (m_TransportDepotLookup.TryGetComponent(depot, out var tdDup))
                            {
                                if (tdDup.m_TargetRequest == requestEntity)
                                {
                                    tdDup.m_TargetRequest = Entity.Null;
                                    m_TransportDepotLookup[depot] = tdDup;
                                }
                            }

                            // Orphaned request? (different from blocking entry)
                            if (existingBlockInfo.RequestEntity != requestEntity)
                            {
                                // Destroy orphaned request via fallback
                                // Phase 2 m_VehicleRequest check protects: tl.m_VehicleRequest != requestEntity
                                requestsToDestroy.Add(requestEntity);
                                depotsToClean.Add(depot);
                                linesToClean.Add(lineEntity);
                            }

                            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40: Line {lineEntity.Index} already in blocking, " +
                                     $"cleaned zone-depot {depot.Index}");
                            continue;
                        }

                        // Bestimme Ziel-Zone
                        int targetZoneId;
                        if (m_LineZoneLookup.TryGetComponent(lineEntity, out var lineAssignment) &&
                            lineAssignment.IsRestrictionActive)
                        {
                            // Line hat Zone-Assignment, aber nicht für DIESES Depot
                            targetZoneId = lineAssignment.m_AssignedZoneId;
                        }
                        else
                        {
                            // Unrestricted Line → Redirect zu Non-Zone-Depot
                            targetZoneId = -1;
                        }

                        // Clean depot.m_TargetRequest (gibt Depot frei)
                        // V459.1.6: LEGACY-Mauer — TTE schreibt das Vanilla-Feld seit V459.1.6 nicht mehr (Reservierung ist
                        // TTE-privat); ein Treffer ist nur noch aus Alt-Saves/Vorgaengerstaenden moeglich (Request ueberlebt im Save).
                        if (m_TransportDepotLookup.TryGetComponent(depot, out var tdRedirect))
                        {
                            if (tdRedirect.m_TargetRequest == requestEntity)
                            {
                                tdRedirect.m_TargetRequest = Entity.Null;
                                m_TransportDepotLookup[depot] = tdRedirect;
                            }
                        }

                        // WICHTIG: line.m_VehicleRequest NICHT clearen! Blockiert natives System.

                        // In Blocking Queue aufnehmen
                        m_BlockingRequests[lineEntity] = new BlockingRequestInfo
                        {
                            RequestEntity = requestEntity,
                            ZoneId = targetZoneId,
                            CreatedFrame = m_SimulationSystem.frameIndex
                        };

                        // V459.1.6: War das eine EIGENE Request, gilt ihre Depot-Reservierung ab jetzt nicht mehr (die Request
                        // ist zum Blocking-Halter geworden und wird bei der Aktivierung ersetzt).
                        ForgetTteRequest(lineEntity, requestEntity);

                        // V459.1.2 (DZA-2): lineAssign= macht den Unterschied none/cleared/disabled/zoneN im Log sichtbar
                        // (vorher war "target: non-zone" fuer alle Faelle gleich und die Fehlerklasse nicht zu erkennen).
                        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40 REDIRECT: Line {lineEntity.Index} " +
                                 $"from zone-depot {depot.Index} (zone {zoneId}) to blocking " +
                                 $"(target: {(targetZoneId == -1 ? "non-zone" : $"zone {targetZoneId}")}, lineAssign={DescribeLineAssignment(lineEntity)})");

                    }
                }
            }
        }
        finally
        {
            zoneIds.Dispose();
        }

        // ── Phase 2: CLEAN references — V401.40: Only for fallback entries (queue full / orphaned) ──
        for (int i = 0; i < requestsToDestroy.Length; i++)
        {
            // Clear depot.m_TargetRequest if it references the deleted request
            if (m_TransportDepotLookup.TryGetComponent(depotsToClean[i], out var td))
            {
                if (td.m_TargetRequest == requestsToDestroy[i])
                {
                    td.m_TargetRequest = Entity.Null;
                    m_TransportDepotLookup[depotsToClean[i]] = td;
                }
            }

            // Clear line.m_VehicleRequest (only if it matches — protects blocking entries)
            if (m_TransportLineLookup.TryGetComponent(linesToClean[i], out var tl))
            {
                if (tl.m_VehicleRequest == requestsToDestroy[i])
                {
                    tl.m_VehicleRequest = Entity.Null;
                    m_TransportLineLookup[linesToClean[i]] = tl;
                }
            }
        }

        // ── Phase 3: DESTROY batch — V401.40: Only for fallback entries ──
        if (requestsToDestroy.Length > 0)
        {
            var ecb = m_EndFrameBarrier.CreateCommandBuffer();
            for (int i = 0; i < requestsToDestroy.Length; i++)
            {
                if (EntityManager.Exists(requestsToDestroy[i]))
                    ecb.DestroyEntity(requestsToDestroy[i]);
            }
        }

        if (totalFiltered > 0 && IsDebugLogging) // V426.115
        {
            DebugLog($"[DepotZoneDispatch] V401.37: Filtered {totalFiltered} invalid dispatch(es) from zone-depot buffers");
        }

        return requestsToDestroy.Length > 0;
    }

    /// <summary>
    /// V401.37: Protect zone-lines from non-zone depots.
    /// V401.38: Also scans ServiceDispatch buffer for additional zone-line requests.
    /// V401.40: REDIRECT PATTERN — Requests werden in die Blocking Queue umgeleitet statt zerstört.
    /// Fallback (destroy) nur bei voller Queue oder verwaisten Requests.
    /// Returns true if any entities were destroyed via fallback (caller must RefreshAllLookups!).
    /// </summary>
    private bool ProtectZoneLines(NativeArray<Entity> allDepots)
    {
        int protectedCount = 0;

        // V401.32→V401.40: Fallback-only destruction lists
        using var requestsToDelete = new NativeList<Entity>(Allocator.Temp);
        using var depotsToClean = new NativeList<Entity>(Allocator.Temp);
        using var linesToClean = new NativeList<Entity>(Allocator.Temp);

        // ── Phase 1: COLLECT + REDIRECT ──
        foreach (var depot in allDepots)
        {
            // Skip if this depot IS in a zone (handled by FilterServiceDispatches)
            if (m_DepotToZoneId.ContainsKey(depot))
                continue;

            // This depot is NOT in any zone

            // 1A: Check m_TargetRequest (V401.37 original logic)
            // V459.1.6: LEGACY-Mauer — seit V459.1.6 schreibt TTE depot.m_TargetRequest nicht mehr (Reservierung ist TTE-privat);
            // eine Zonen-Linien-Request in diesem Feld eines Nicht-Zonen-Depots kann nur noch aus einem Alt-Save/Vorgaengerstand
            // stammen (die Request ueberlebt im Save, das Feld ist serialisiert). Sie bleibt als Absicherung stehen.
            if (m_TransportDepotLookup.TryGetComponent(depot, out var transportDepot) &&
                transportDepot.m_TargetRequest != Entity.Null)
            {
                // V459.3.4 (DZA-16): Drei Faelle fuer m_TargetRequest:
                //   (a) Entity existiert nicht mehr → stale, loeschen (wie bisher).
                //   (b) Entity existiert, ist KEINE TransportVehicleRequest → NICHT ANFASSEN (TaxiRequest,
                //       CargoTransportRequest etc. gehoeren anderen Dispatch-Systemen; vorher wurde jede Nicht-TVR
                //       als "stale" gewertet → Loesch-/Neuerzeugungs-Endlosschleife bei Taxi-Depots).
                //   (c) Entity existiert, IST TransportVehicleRequest → Zonen-Logik pruefen (wie bisher).
                if (!EntityManager.Exists(transportDepot.m_TargetRequest))
                {
                    // (a) Entity geloescht — echte Stale-Referenz
                    transportDepot.m_TargetRequest = Entity.Null;
                    m_TransportDepotLookup[depot] = transportDepot;
                }
                else if (m_TransportVehicleRequestLookup.HasComponent(transportDepot.m_TargetRequest))
                {
                    // (c) Zonen-Logik: pruefe ob eine Zonen-Linien-Request im falschen Depot liegt
                    var request = m_TransportVehicleRequestLookup[transportDepot.m_TargetRequest];

                    if (m_TransportLineLookup.HasComponent(request.m_Route) &&
                        m_LineZoneLookup.TryGetComponent(request.m_Route, out var lineZone) &&
                        lineZone.IsRestrictionActive)
                    {
                        Entity reqEntity = transportDepot.m_TargetRequest;
                        Entity lineEntity = request.m_Route;

                        // V401.40: Redirect instead of destroy
                        if (m_BlockingRequests.Count < MAX_BLOCKING_REQUESTS &&
                            !m_BlockingRequests.ContainsKey(lineEntity))
                        {
                            // Redirect to blocking queue
                            m_BlockingRequests[lineEntity] = new BlockingRequestInfo
                            {
                                RequestEntity = reqEntity,
                                ZoneId = lineZone.m_AssignedZoneId,
                                CreatedFrame = m_SimulationSystem.frameIndex
                            };
                            ForgetTteRequest(lineEntity, reqEntity); // V459.1.6: Request ist jetzt Blocking-Halter, keine Reservierung mehr

                            // Clear depot.m_TargetRequest (free depot)
                            transportDepot.m_TargetRequest = Entity.Null;
                            m_TransportDepotLookup[depot] = transportDepot;

                            // Remove from ServiceDispatch buffer
                            if (m_ServiceDispatchLookup.TryGetBuffer(depot, out var sdBuf))
                            {
                                for (int k = sdBuf.Length - 1; k >= 0; k--)
                                {
                                    if (sdBuf[k].m_Request == reqEntity)
                                    {
                                        sdBuf.RemoveAt(k);
                                        break;
                                    }
                                }
                            }

                            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40 REDIRECT: Zone-line {lineEntity.Index} " +
                                     $"from non-zone depot {depot.Index} to blocking (target: zone {lineZone.m_AssignedZoneId})");
                            protectedCount++;
                        }
                        else
                        {
                            // Fallback: legacy destroy path
                            requestsToDelete.Add(reqEntity);
                            depotsToClean.Add(depot);
                            linesToClean.Add(lineEntity);
                            protectedCount++;

                            if (IsDebugLogging) // V426.115
                            {
                                if (m_BlockingRequests.ContainsKey(lineEntity))
                                {
                                    DebugLog($"[DepotZoneDispatch] V401.40: Zone-line {lineEntity.Index} already in blocking, " +
                                             $"fallback destroy from non-zone depot {depot.Index}");
                                }
                                else
                                {
                                    DebugLog($"[DepotZoneDispatch] V401.40 WARNING: Blocking queue full, " +
                                             $"zone-line {lineEntity.Index} fallback destroy from non-zone depot {depot.Index}");
                                }
                            }
                        }
                    }
                }
            }

            // V459.4: FORMEL-QUELLE-SPIEGEL — "aktiv beschraenkte Linie auf einem Nicht-Zonen-Depot = Verstoss" (1A oben, 1B ab hier) ist
            // der Nicht-Zonen-Zweig von DepotZoneRules.IsLineAllowedForDepot (`!lineRestricted`); Aenderungen immer zusammen mit
            // FilterServiceDispatches und DepotZoneRules.
            // 1B: V401.38→V401.40 — Scan ServiceDispatch buffer for additional zone-line requests
            if (m_ServiceDispatchLookup.TryGetBuffer(depot, out var dispatchBuffer))
            {
                for (int j = dispatchBuffer.Length - 1; j >= 0; j--)
                {
                    Entity reqEntity = dispatchBuffer[j].m_Request;

                    // Skip if already in fallback list (Phase 1A fallback)
                    bool alreadyInFallback = false;
                    for (int k = 0; k < requestsToDelete.Length; k++)
                    {
                        if (requestsToDelete[k] == reqEntity)
                        {
                            alreadyInFallback = true;
                            break;
                        }
                    }
                    if (alreadyInFallback)
                    {
                        dispatchBuffer.RemoveAt(j);
                        continue;
                    }

                    if (!m_TransportVehicleRequestLookup.TryGetComponent(reqEntity, out var req))
                    {
                        // V442.63: NOT a TransportVehicleRequest (could be TaxiRequest etc.)
                        // — skip, don't remove! Only remove truly dead entities.
                        if (!EntityManager.Exists(reqEntity))
                            dispatchBuffer.RemoveAt(j);
                        continue;
                    }

                    if (!m_TransportLineLookup.HasComponent(req.m_Route))
                        continue;  // Reversed request - OK

                    if (!m_LineZoneLookup.TryGetComponent(req.m_Route, out var lz))
                        continue;  // No zone assignment - OK on non-zone depot

                    if (!lz.IsRestrictionActive)
                        continue;  // Restriction disabled - OK

                    Entity bufLineEntity = req.m_Route;

                    // V401.40: Check if already redirected (Phase 1A redirect or previous iteration)
                    if (m_BlockingRequests.ContainsKey(bufLineEntity))
                    {
                        // Already in blocking — just clean buffer + depot
                        dispatchBuffer.RemoveAt(j);
                        if (m_TransportDepotLookup.TryGetComponent(depot, out var tdAlready))
                        {
                            if (tdAlready.m_TargetRequest == reqEntity)
                            {
                                tdAlready.m_TargetRequest = Entity.Null;
                                m_TransportDepotLookup[depot] = tdAlready;
                            }
                        }
                        continue;
                    }

                    // V401.40: Redirect instead of destroy
                    dispatchBuffer.RemoveAt(j);

                    if (m_BlockingRequests.Count < MAX_BLOCKING_REQUESTS)
                    {
                        // Redirect to blocking queue
                        m_BlockingRequests[bufLineEntity] = new BlockingRequestInfo
                        {
                            RequestEntity = reqEntity,
                            ZoneId = lz.m_AssignedZoneId,
                            CreatedFrame = m_SimulationSystem.frameIndex
                        };
                        ForgetTteRequest(bufLineEntity, reqEntity); // V459.1.6: Request ist jetzt Blocking-Halter, keine Reservierung mehr

                        // Clean depot.m_TargetRequest if it matches
                        if (m_TransportDepotLookup.TryGetComponent(depot, out var td1B))
                        {
                            if (td1B.m_TargetRequest == reqEntity)
                            {
                                td1B.m_TargetRequest = Entity.Null;
                                m_TransportDepotLookup[depot] = td1B;
                            }
                        }

                        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40 REDIRECT: Zone-line {bufLineEntity.Index} buffer " +
                                 $"from non-zone depot {depot.Index} to blocking (target: zone {lz.m_AssignedZoneId})");
                        protectedCount++;
                    }
                    else
                    {
                        // Fallback: legacy destroy path
                        requestsToDelete.Add(reqEntity);
                        depotsToClean.Add(depot);
                        linesToClean.Add(bufLineEntity);
                        protectedCount++;
                        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40 WARNING: Blocking queue full, " +
                                 $"zone-line {bufLineEntity.Index} buffer fallback destroy");
                    }
                }
            }
        }

        // ── Phase 2: CLEAN references — V401.40: Only for fallback entries ──
        for (int i = 0; i < requestsToDelete.Length; i++)
        {
            // Clear depot.m_TargetRequest if it matches (fallback entries only)
            if (m_TransportDepotLookup.TryGetComponent(depotsToClean[i], out var td))
            {
                if (td.m_TargetRequest == requestsToDelete[i])
                {
                    td.m_TargetRequest = Entity.Null;
                    m_TransportDepotLookup[depotsToClean[i]] = td;
                }
            }

            // Clear line.m_VehicleRequest (only if matches — protects blocking entries)
            if (m_TransportLineLookup.TryGetComponent(linesToClean[i], out var tl))
            {
                if (tl.m_VehicleRequest == requestsToDelete[i])
                {
                    tl.m_VehicleRequest = Entity.Null;
                    m_TransportLineLookup[linesToClean[i]] = tl;
                }
            }

            // Remove from ServiceDispatch buffer (fallback entries)
            if (m_ServiceDispatchLookup.TryGetBuffer(depotsToClean[i], out var dispatchBuffer2))
            {
                for (int j = dispatchBuffer2.Length - 1; j >= 0; j--)
                {
                    if (dispatchBuffer2[j].m_Request == requestsToDelete[i])
                    {
                        dispatchBuffer2.RemoveAt(j);
                        break;
                    }
                }
            }
        }

        // ── Phase 3: DESTROY batch — V401.40: Only for fallback entries ──
        if (requestsToDelete.Length > 0)
        {
            var ecb = m_EndFrameBarrier.CreateCommandBuffer();
            for (int i = 0; i < requestsToDelete.Length; i++)
            {
                if (EntityManager.Exists(requestsToDelete[i]))
                    ecb.DestroyEntity(requestsToDelete[i]);
            }
        }

        if (protectedCount > 0 && IsDebugLogging) // V426.115
        {
            DebugLog($"[DepotZoneDispatch] V401.40: Protected {protectedCount} zone-line(s) from non-zone depots");
        }

        return requestsToDelete.Length > 0;
    }

    // ═══════════════════════════════════════════════════════════════
    // HELPER: Refresh all lookups
    // ═══════════════════════════════════════════════════════════════

    private void RefreshAllLookups()
    {
        m_TransportLineLookup = GetComponentLookup<TransportLine>(false);
        m_LineZoneLookup = GetComponentLookup<LineDepotZoneAssignment>(true);
        m_PrefabRefLookup = GetComponentLookup<PrefabRef>(true);
        m_RouteConnectionLookup = GetComponentLookup<RouteConnectionData>(true);
        m_TransportDepotLookup = GetComponentLookup<Game.Buildings.TransportDepot>(false);
        m_TransportDepotDataLookup = GetComponentLookup<TransportDepotData>(true);
        m_DepotZoneDataLookup = GetComponentLookup<DepotZoneData>(true);
        m_TransportVehicleRequestLookup = GetComponentLookup<TransportVehicleRequest>(true);
        m_ServiceDispatchLookup = GetBufferLookup<ServiceDispatch>(false);  // V401.37: Read-Write!
        m_DispatchedRequestLookup = GetBufferLookup<DispatchedRequest>(true);  // V459.1.3: nur lesen (Vanilla pflegt den Buffer)
    }

    // ═══════════════════════════════════════════════════════════════
    // V459.1: BUCHHALTUNG DER EIGENEN REQUESTS (DZA-3 Karenz, DZA-6 Depot-Reservierung)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V459.1.3/V459.1.6: Haelt m_TteRequests aktuell und leitet daraus die Depot-Reservierungen dieses Laufs ab:
    /// - Linie weg                       => Eintrag entfernen.
    /// - Request lebt                    => Depot reserviert (hoechstens m_ReservationMaxAgeFrames lang).
    /// - Request tot (Spawn/Zerstoerung) => Eintrag wird zum reinen Karenz-Eintrag (NotBeforeFrame), Reservierung faellt.
    /// - Karenz abgelaufen               => Eintrag entfernen.
    ///
    /// Karenz-Herleitung (DZA-3) [SICHER, Decomp TransportLineSystem.cs:206-232]: TransportLine.RequireVehicles heisst nur
    /// "Fahrzeuge der Linie &lt; Soll" und wird AUSSCHLIESSLICH im Linien-Tick geschrieben (alle m_LineTickInterval Frames).
    /// Stirbt unsere Request, weil das Depot gespawnt hat, kennt das Flag das neue Fahrzeug erst nach dem naechsten
    /// Linien-Tick — wer davor eine neue Request erzeugt, baut ein Ueberschuss-Fahrzeug. Der Linien-Tick-Frame ist von
    /// aussen nicht lesbar (Vanilla verteilt die Offsets in UpdateSystem.Refresh, UpdateSystem.cs:343-368), also warten wir
    /// konservativ EIN volles Tick-Intervall plus Sicherheitsabstand. Steht die tote Request noch als Ghost im
    /// DispatchedRequest-Buffer der Linie, entfaellt die Karenz: ShouldCreateRequestForLine sperrt dann ohnehin, bis Vanilla
    /// den Ghost im naechsten Tick selbst entfernt (CheckRequests :532-539) — und derselbe Tick rechnet das Flag neu.
    /// </summary>
    private void RefreshRequestTracking()
    {
        m_DepotReservations.Clear();
        if (m_TteRequests.Count == 0)
            return;

        uint now = m_SimulationSystem.frameIndex;
        using var lines = m_TteRequests.GetKeyArray(Allocator.Temp);

        for (int i = 0; i < lines.Length; i++)
        {
            Entity line = lines[i];
            TteRequestRecord record = m_TteRequests[line];

            if (!EntityManager.Exists(line) || !m_TransportLineLookup.HasComponent(line))
            {
                m_TteRequests.Remove(line);
                continue;
            }

            if (record.Request != Entity.Null)
            {
                if (EntityManager.Exists(record.Request) && m_TransportVehicleRequestLookup.HasComponent(record.Request))
                {
                    // V459.7 PATH-DIAG: Zustandswechsel der eigenen Request protokollieren (Debug-Logging, nur Lesezugriffe).
                    if (IsDebugLogging)
                    {
                        uint diagKey = DescribeRequestState(record.Request, out byte diagCooldown);
                        if (diagKey != record.DiagKey)
                        {
                            record.DiagKey = diagKey;
                            m_TteRequests[line] = record;
                            DebugLog($"[DepotZoneDispatch] V459.7 PATH-DIAG: Line {line.Index} -> Depot {record.Depot.Index} (Request {record.Request.Index}, Alter {now - record.CreatedFrame} Frames): {DescribeRequestKey(diagKey)} cooldown={diagCooldown}");
                        }
                    }

                    // Request lebt: Depot reserviert — hoechstens m_ReservationMaxAgeFrames lang. Eine haengende Request
                    // (z. B. in Vanillas Backoff) soll das Depot nicht ewig fuer andere Linien sperren; die Request selbst
                    // bleibt unangetastet.
                    if (record.Depot != Entity.Null &&
                        now - record.CreatedFrame <= m_ReservationMaxAgeFrames &&
                        EntityManager.Exists(record.Depot))
                    {
                        m_DepotReservations.TryAdd(record.Depot, line);
                    }
                    continue;
                }

                // V459.7 PATH-DIAG: Ende der eigenen Request mit dem zuletzt beobachteten Stand (Debug-Logging).
                if (IsDebugLogging && record.DiagKey != 0)
                    DebugLog($"[DepotZoneDispatch] V459.7 PATH-DIAG: Line {line.Index} Request {record.Request.Index} beendet nach {now - record.CreatedFrame} Frames (gespawnt oder zerstoert), letzter Stand: {DescribeRequestKey(record.DiagKey)}");

                // Request ist tot (gespawnt oder zerstoert): Reservierung faellt, Karenz beginnt — ausser die tote Request
                // steht als Ghost im DispatchedRequest-Buffer (dann traegt dessen Guard die Sperre bis zum Linien-Tick).
                record.NotBeforeFrame = IsListedInFlight(line, record.Request)
                    ? now
                    : now + m_LineTickInterval + LINE_TICK_KARENZ_MARGIN;
                record.Request = Entity.Null;
                record.Depot = Entity.Null;
                record.DiagKey = 0;
                m_TteRequests[line] = record;
            }

            // Karenz-Eintrag (keine lebende Request): nach Ablauf entfernen. (int)-Differenz = wrap-sicher.
            if ((int)(now - record.NotBeforeFrame) >= 0)
                m_TteRequests.Remove(line);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // V459.7: PATH-DIAG — Ausgang jeder EIGENEN Request (NUR bei Debug-Logging)
    // ═══════════════════════════════════════════════════════════════
    // Anlass (Log 2026-10-14, 185 FOUND-Zeilen): An zonenlosen Depots blieb `Available` ueber 100 bzw. 62 Aktivierungen
    // konstant (955215: 1, 955219: 12), an offenen Zonen-Depots fiel sie (955220: 14 -> 2) — gleicher Code-Pfad. Ob die
    // Pfadsuche Depot -> Linie scheitert, ist aus dem Log nicht ableitbar [ANNAHME]. Diese Diagnose protokolliert je
    // eigener Request die Zustandswechsel:
    //   pathInfo   keine | laeuft | ok | FEHLGESCHLAGEN | leer (Ursprung null OHNE Pending/Failed-Flag: Pfadsuche noch
    //              nicht angenommen ODER Ergebnis ohne Ursprung — nicht unterscheidbar)
    //   dispatched ja = TVDS hat den Dispatch am Depot eingereiht (TVDS.cs:236-239 DispatchVehicle)
    //   failCount  TVDS verbucht eine gescheiterte Pfadsuche (ResetFailedRequest: failCount+1, Backoff 2^n-1,
    //              SimulationUtils.cs:168-172, TVDS.cs:240-243)
    // Deutung: ok + dispatched=ja = Vorgang gesund (das Fahrzeug entsteht in der naechsten Depot-Tick). failCount>0 ohne
    // dispatched = Pfad Depot -> Linie scheitert; Vanilla sucht danach selbst (FindVehicleSource) und waehlt dann
    // typischerweise wieder das geschlossene Zonen-Depot — das waere der beobachtete Kreislauf [ANNAHME, durch diese
    // Diagnose zu pruefen].
    // Reine Lesezugriffe ueber EntityManager (es wird kein Lookup-Typ dauerhaft angemeldet).
    private const uint REQUEST_DIAG_VALID = 0x80000000u;

    private uint DescribeRequestState(Entity request, out byte cooldown)
    {
        uint key = REQUEST_DIAG_VALID;
        cooldown = 0;

        if (EntityManager.HasComponent<PathInformation>(request))
        {
            PathInformation info = EntityManager.GetComponentData<PathInformation>(request);
            key |= 1u;
            if (info.m_Origin == Entity.Null) key |= 2u;
            if ((info.m_State & PathFlags.Pending) != 0) key |= 4u;
            if ((info.m_State & PathFlags.Failed) != 0) key |= 8u;
        }

        if (EntityManager.HasComponent<Dispatched>(request))
            key |= 16u;

        if (EntityManager.HasComponent<ServiceRequest>(request))
        {
            ServiceRequest serviceRequest = EntityManager.GetComponentData<ServiceRequest>(request);
            key |= (uint)serviceRequest.m_FailCount << 8;
            cooldown = serviceRequest.m_Cooldown;
        }

        return key;
    }

    private static string DescribeRequestKey(uint key)
    {
        string path;
        if ((key & 1u) == 0) path = "keine";
        else if ((key & 2u) == 0) path = "ok";
        else if ((key & 4u) != 0) path = "laeuft";
        else if ((key & 8u) != 0) path = "FEHLGESCHLAGEN";
        else path = "leer";

        return $"pathInfo={path} dispatched={((key & 16u) != 0 ? "ja" : "nein")} failCount={(key >> 8) & 0xFFu}";
    }

    /// <summary>V459.1.3: Steht die Request (lebend ODER als Ghost) im DispatchedRequest-Buffer der Linie?</summary>
    private bool IsListedInFlight(Entity line, Entity request)
    {
        if (!m_DispatchedRequestLookup.TryGetBuffer(line, out var inFlight))
            return false;

        for (int i = 0; i < inFlight.Length; i++)
        {
            if (inFlight[i].m_VehicleRequest == request)
                return true;
        }
        return false;
    }

    /// <summary>
    /// V459.1.6: TTE verwaltet diese eigene Request nicht mehr (z. B. zum Blocking-Halter umgeleitet) — ihre Depot-
    /// Reservierung und Karenz-Buchhaltung entfallen. Nur wenn der Eintrag noch auf genau DIESE Request zeigt.
    /// </summary>
    private void ForgetTteRequest(Entity line, Entity request)
    {
        if (m_TteRequests.TryGetValue(line, out var record) && record.Request == request)
            m_TteRequests.Remove(line);
    }

    /// <summary>
    /// V459.1.6 (DZA-6): Verdraengt die Reservierung einer ANDEREN Linie am Depot (V401.23-Semantik: Zonen-Linien haben
    /// Vorrang vor unzugewiesenen/deaktivierten Linien an einem offenen Depot). Die verdraengte Request wird (deferred) zerstoert,
    /// der Slot ihrer Linie freigegeben und ein evtl. schon dispatchter ServiceDispatch-Eintrag am Depot entfernt. Die verdraengte
    /// Linie darf sofort neu anfragen (sie wurde verdraengt, nicht bedient => kein Karenz-Eintrag).
    /// </summary>
    private void TakeOverDepotReservation(Entity depot, Entity newLine, NativeList<Entity> requestsToDestroy)
    {
        if (!m_DepotReservations.TryGetValue(depot, out Entity oldLine) || oldLine == newLine)
            return;

        if (!m_TteRequests.TryGetValue(oldLine, out var oldRecord) ||
            oldRecord.Depot != depot ||
            oldRecord.Request == Entity.Null)
            return;

        Entity oldRequest = oldRecord.Request;
        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch]   V459.1.6: Taking over depot {depot.Index} from line {oldLine.Index} (request {oldRequest.Index})");

        // Slot der verdraengten Linie freigeben (nur wenn er noch auf diese Request zeigt)
        if (m_TransportLineLookup.TryGetComponent(oldLine, out var oldLineData) &&
            oldLineData.m_VehicleRequest == oldRequest)
        {
            oldLineData.m_VehicleRequest = Entity.Null;
            m_TransportLineLookup[oldLine] = oldLineData;
        }

        // V401.38: ServiceDispatch-Eintrag der alten Request am Depot entfernen (falls TVDS sie schon dispatcht hat)
        if (m_ServiceDispatchLookup.TryGetBuffer(depot, out var dispatchBuf))
        {
            for (int j = dispatchBuf.Length - 1; j >= 0; j--)
            {
                if (dispatchBuf[j].m_Request == oldRequest)
                {
                    dispatchBuf.RemoveAt(j);
                    break;
                }
            }
        }

        requestsToDestroy.Add(oldRequest);
        m_TteRequests.Remove(oldLine);
        m_DepotReservations.Remove(depot);
    }

    /// <summary>
    /// V401.8-Prioritaet fuer eine Request an diesem Depot (V459.1.1: aus CollectPendingDispatches herausgezogen, weil die
    /// Blocking-Aktivierung dieselbe Formel braucht): freie Slots / 10, ohne freie Slots 0.1.
    /// </summary>
    private static float ComputeDepotPriority(Game.Buildings.TransportDepot depot)
    {
        return depot.m_AvailableVehicles > 0
            ? (float)depot.m_AvailableVehicles / 10f
            : 0.1f;
    }

    /// <summary>
    /// V459.1.6 (DZA-6): Ist das Depot fuer <paramref name="lineEntity"/> durch die Request einer ANDEREN TTE-Linie belegt?
    /// - zoneId &gt; 0 (Zonen-Suche, FindDepotInZone): belegt NUR, wenn die reservierende Linie eine Zonen-Linie DERSELBEN Zone
    ///   ist. Reserviert eine unzugewiesene/deaktivierte Linie das (offene) Depot, haben Zonen-Linien Vorrang (V401.23) —
    ///   ApplyDispatches verdraengt sie dann per TakeOverDepotReservation.
    /// - zoneId == -1 (Nicht-Zonen-Suche, FindNonZoneDepot): belegt bei JEDER fremden Reservierung (nicht stehlen).
    /// Die reversed Request des Depots (Vanilla) taucht hier nie auf: sie gehoert nicht zur Buchhaltung eigener Requests.
    /// </summary>
    private bool IsDepotBlockedByReservation(Entity depot, Entity lineEntity, int zoneId, out Entity reservingLine)
    {
        if (!m_DepotReservations.TryGetValue(depot, out reservingLine) || reservingLine == lineEntity)
            return false;

        if (zoneId == -1)
            return true;

        return m_LineZoneLookup.TryGetComponent(reservingLine, out var reservingAssignment) &&
               reservingAssignment.IsRestrictionActive &&
               reservingAssignment.m_AssignedZoneId == zoneId;
    }

    /// <summary>V459.1.2: Nur fuer Debug-Logs — none (keine Komponente) | cleared (ZoneId 0) | disabled (m_IsEnabled aus) | zoneN.</summary>
    private string DescribeLineAssignment(Entity line)
    {
        if (!m_LineZoneLookup.TryGetComponent(line, out var assignment))
            return "none";
        if (assignment.m_AssignedZoneId <= 0)
            return "cleared";
        if (!assignment.m_IsEnabled)
            return "disabled";
        return "zone" + assignment.m_AssignedZoneId;
    }

    // ═══════════════════════════════════════════════════════════════
    // PHASE 3: COLLECT
    // ═══════════════════════════════════════════════════════════════

    private void CollectPendingDispatches(NativeList<PendingDispatch> pendingDispatches, NativeArray<Entity> depots)
    {
        using var lines = m_ZoneRestrictedLineQuery.ToEntityArray(Allocator.Temp);
        using var assignedDepotsThisFrame = new NativeHashSet<Entity>(8, Allocator.Temp);

        // V459.1.1: Depots, die eine Blocking-AKTIVIERUNG dieses Laufs schon belegt hat (pendingDispatches enthaelt hier
        // bereits die Eintraege aus ProcessBlockingRequests) — Collect darf sie nicht ein zweites Mal vergeben.
        for (int i = 0; i < pendingDispatches.Length; i++)
        {
            if (pendingDispatches[i].DepotEntity != Entity.Null)
                assignedDepotsThisFrame.Add(pendingDispatches[i].DepotEntity);
        }

        for (int i = 0; i < lines.Length; i++)
        {
            Entity lineEntity = lines[i];

            if (!ShouldCreateRequestForLine(lineEntity, out var assignment, out _))
                continue;

            // V401.8: Skip if this line already has a blocking request
            if (m_BlockingRequests.ContainsKey(lineEntity))
                continue;

            Entity depotEntity = FindDepotInZone(
                lineEntity,
                assignment.m_AssignedZoneId,
                depots,
                assignedDepotsThisFrame
            );

            // V401.18: Check blocking limit BEFORE creating dispatch to prevent infinite loop!
            // Without this, lines at limit would: create request → destroy → retry next frame → forever
            if (depotEntity == Entity.Null && m_BlockingRequests.Count >= MAX_BLOCKING_REQUESTS)
            {
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking limit reached ({MAX_BLOCKING_REQUESTS}), Line {lineEntity.Index} skipped (will retry when slot frees)");
                continue;
            }

            // V401.8: Even if no depot found, create a blocking request!
            float priority = 0.5f;
            if (depotEntity != Entity.Null)
            {
                assignedDepotsThisFrame.Add(depotEntity);

                if (m_TransportDepotLookup.TryGetComponent(depotEntity, out var depotComp))
                {
                    priority = ComputeDepotPriority(depotComp);
                }
            }

            pendingDispatches.Add(new PendingDispatch
            {
                LineEntity = lineEntity,
                DepotEntity = depotEntity,  // V401.8: May be Entity.Null!
                ZoneId = assignment.m_AssignedZoneId,
                Priority = priority
            });
        }
    }

    private bool ShouldCreateRequestForLine(
        Entity lineEntity,
        out LineDepotZoneAssignment assignment,
        out TransportLine transportLine)
    {
        assignment = default;
        transportLine = default;

        if (!m_LineZoneLookup.TryGetComponent(lineEntity, out assignment))
        {
            // Kein Zone-Assignment - normal, nicht loggen
            return false;
        }

        if (!assignment.IsRestrictionActive)
        {
            // V401.41: Removed verbose log (fires every frame for every unrestricted line)
            return false;
        }

        if (!m_ZoneIdToEntity.ContainsKey(assignment.m_AssignedZoneId))
        {
            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Line {lineEntity.Index}: Zone {assignment.m_AssignedZoneId} not found/inactive");
            return false;
        }

        if (!m_TransportLineLookup.TryGetComponent(lineEntity, out transportLine))
        {
            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Line {lineEntity.Index}: No TransportLine component");
            return false;
        }

        if ((transportLine.m_Flags & TransportLineFlags.RequireVehicles) == 0)
        {
            // Line braucht kein Fahrzeug - normal, nicht loggen (würde spammen)
            return false;
        }

        if (transportLine.m_VehicleRequest != Entity.Null)
        {
            if (m_TransportVehicleRequestLookup.HasComponent(transportLine.m_VehicleRequest))
            {
                // V401.41: Removed verbose log (fires every frame for every line with active request)
                return false;
            }
        }

        // V459.1.3 (DZA-3) [SICHER, Decomp TransportLineSystem.cs:206-232]: RequireVehicles heisst NUR "Fahrzeuge der Linie
        // < Soll" — Vanilla erzeugt eine Request erst, wenn auch mit den Fahrzeugen UNTERWEGS (requests.Length des
        // DispatchedRequest-Buffers, :223) noch Bedarf bleibt, und schreibt das Flag nur im Linien-Tick. TTE sah bisher nur
        // das Flag und erzeugte in zwei Faellen ein Ueberschuss-Fahrzeug: (a) das letzte fehlende Fahrzeug ist als Request
        // unterwegs (Slot frei, Flag noch wahr), (b) das Depot hat gerade gespawnt und das Flag ist noch alt.
        //
        // (a) Fahrzeug unterwegs: der Buffer ist Vanillas eigene Buchhaltung dafuer. Er enthaelt auch Ghosts (Request schon
        //     gespawnt/zerstoert) bis zum naechsten Linien-Tick — genau das Fenster, in dem das Flag veraltet ist; Vanilla
        //     raeumt sie im selben Tick und rechnet das Flag neu.
        if (m_DispatchedRequestLookup.TryGetBuffer(lineEntity, out var inFlight) && inFlight.Length > 0)
            return false;

        // (b) Eigene Request: lebt sie noch, ist die Linie versorgt; ist sie vor kurzem gestorben (Spawn VOR dem ersten
        //     Linien-Tick, also nie im Buffer), wartet der Eintrag die Karenz bis zum naechsten Linien-Tick ab
        //     (s. RefreshRequestTracking). Ohne Eintrag (nie Request erzeugt / Karenz um) laeuft alles wie bisher.
        if (m_TteRequests.TryGetValue(lineEntity, out var trackedRequest))
        {
            if (trackedRequest.Request != Entity.Null)
                return false;
            if ((int)(m_SimulationSystem.frameIndex - trackedRequest.NotBeforeFrame) < 0)
                return false;
        }

        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Line {lineEntity.Index}: Needs vehicle, Zone {assignment.m_AssignedZoneId}"); // V426.115
        return true;
    }

    // V401.14: Uses cached depot list instead of iterating all depots
    private Entity FindDepotInZone(
        Entity lineEntity,
        int zoneId,
        NativeArray<Entity> allDepots,  // V401.14: Fallback if cache miss
        NativeHashSet<Entity> assignedDepotsThisFrame)
    {
        if (!m_ZoneIdToEntity.TryGetValue(zoneId, out Entity zoneEntity))
            return Entity.Null;

        if (!m_PrefabRefLookup.TryGetComponent(lineEntity, out var linePrefabRef))
            return Entity.Null;

        if (!m_RouteConnectionLookup.TryGetComponent(linePrefabRef.m_Prefab, out var routeConnection))
            return Entity.Null;

        TransportType requiredType = GetTransportTypeFromRouteConnection(routeConnection);
        // V401.41: Removed verbose "Searching depot" log (fires every frame per blocking entry)

        // V401.14: Try to use cached depot list first
        if (m_DepotZoneSystem.TryGetCachedDepotsInZone(zoneId, out var cachedDepots) && cachedDepots.IsCreated)
        {

            for (int i = 0; i < cachedDepots.Length; i++)
            {
                Entity depot = cachedDepots[i];

                // V401.3 FIX: Skip wenn bereits in diesem Frame zugewiesen
                if (assignedDepotsThisFrame.Contains(depot))
                {
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch]   Depot {depot.Index}: Skip (already assigned this frame)");
                    continue;
                }

                // Entity validation (could be destroyed since cache was built)
                if (!EntityManager.Exists(depot))
                    continue;

                if (!m_TransportDepotLookup.TryGetComponent(depot, out var transportDepot))
                    continue;

                if ((transportDepot.m_Flags & TransportDepotFlags.HasAvailableVehicles) == 0)
                {
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch]   Depot {depot.Index}: Skip (no available vehicles)");
                    continue;
                }

                // V401.23: Zone-Lines get PRIORITY for their zone-depots!
                // V459.1.6 (DZA-6): Belegung aus der TTE-eigenen Reservierung statt aus depot.m_TargetRequest (dort stand
                // zuletzt TTEs eigene Request, die TDAI bei jedem Spawn kollateral zerstoerte). Semantik unveraendert:
                // Zonen-Linie DERSELBEN Zone belegt => skip; unzugewiesene/deaktivierte Linie belegt => wir verdraengen sie
                // (ApplyDispatches -> TakeOverDepotReservation); die reversed Request des Depots (Vanilla) zaehlt nie als Belegung.
                if (IsDepotBlockedByReservation(depot, lineEntity, zoneId, out Entity reservingLine))
                {
                    // Another zone-line already has this depot - skip
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch]   Depot {depot.Index}: Skip (zone-line {reservingLine.Index} already using)");
                    continue;
                }

                if (!m_PrefabRefLookup.TryGetComponent(depot, out var depotPrefabRef))
                    continue;

                if (!m_TransportDepotDataLookup.TryGetComponent(depotPrefabRef.m_Prefab, out var depotData))
                    continue;

                if (depotData.m_TransportType != requiredType)
                {
                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch]   Depot {depot.Index}: Skip (type {depotData.m_TransportType} != {requiredType})");
                    continue;
                }

                // Non-zone-line or disabled restriction on this depot - we take priority (the takeover itself happens in ApplyDispatches)
                if (IsDebugLogging && m_DepotReservations.TryGetValue(depot, out Entity takenFrom) && takenFrom != lineEntity)
                    DebugLog($"[DepotZoneDispatch]   Depot {depot.Index}: Taking over from non-zone line {takenFrom.Index}");

                // V401.14: No IsDepotInZone check needed - cache guarantees depot is in zone!
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch]   Depot {depot.Index}: FOUND! Available={transportDepot.m_AvailableVehicles}");
                return depot;
            }

            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] No available depot in zone {zoneId} (checked {cachedDepots.Length} cached depots)");
            return Entity.Null;
        }

        // V401.14: Fallback to old method if cache miss (should be rare)
        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Cache miss for zone {zoneId}, using fallback"); // V426.115
        return FindDepotInZoneFallback(lineEntity, zoneId, zoneEntity, requiredType, allDepots, assignedDepotsThisFrame);
    }

    /// <summary>
    /// V401.34: Fallback method when cache miss occurs. Uses old O(depots × polygon) approach.
    /// Now includes full takeover logic (reversed requests, zone-line priority) matching cached path.
    /// V459.1.6: "Takeover" laeuft ueber die TTE-eigene Reservierung (IsDepotBlockedByReservation) statt ueber depot.m_TargetRequest.
    /// </summary>
    private Entity FindDepotInZoneFallback(
        Entity lineEntity,
        int zoneId,
        Entity zoneEntity,
        TransportType requiredType,
        NativeArray<Entity> depots,
        NativeHashSet<Entity> assignedDepotsThisFrame)
    {
        int checkedCount = 0;
        for (int i = 0; i < depots.Length; i++)
        {
            Entity depot = depots[i];
            checkedCount++;

            if (assignedDepotsThisFrame.Contains(depot))
                continue;

            if (!m_TransportDepotLookup.TryGetComponent(depot, out var transportDepot))
                continue;

            if ((transportDepot.m_Flags & TransportDepotFlags.HasAvailableVehicles) == 0)
                continue;

            // V401.34: Full takeover logic (same as cached path)
            // V459.1.6 (DZA-6): Belegung aus der TTE-eigenen Reservierung (s. FindDepotInZone) — gleiche Semantik wie der Cache-Pfad.
            if (IsDepotBlockedByReservation(depot, lineEntity, zoneId, out Entity reservingLine))
            {
                // Another zone-line of THIS zone already has this depot - skip
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Fallback: Depot {depot.Index} occupied by zone-line {reservingLine.Index}");
                continue;
            }

            if (!m_PrefabRefLookup.TryGetComponent(depot, out var depotPrefabRef))
                continue;

            if (!m_TransportDepotDataLookup.TryGetComponent(depotPrefabRef.m_Prefab, out var depotData))
                continue;

            if (depotData.m_TransportType != requiredType)
                continue;

            if (!m_DepotZoneSystem.IsDepotInZone(depot, zoneEntity))
                continue;

            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Fallback: Depot {depot.Index} FOUND!"); // V426.115
            return depot;
        }

        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Fallback: No depot found (checked {checkedCount})");
        return Entity.Null;
    }

    /// <summary>
    /// V401.40: Find a depot that is NOT in any zone.
    /// Inverse logic to FindDepotInZone() — searches for non-zone depot for unrestricted lines.
    /// </summary>
    private Entity FindNonZoneDepot(
        Entity lineEntity,
        NativeArray<Entity> allDepots,
        NativeHashSet<Entity> assignedDepotsThisFrame)
    {
        if (!m_PrefabRefLookup.TryGetComponent(lineEntity, out var linePrefabRef))
            return Entity.Null;

        if (!m_RouteConnectionLookup.TryGetComponent(linePrefabRef.m_Prefab, out var routeConnection))
            return Entity.Null;

        TransportType requiredType = GetTransportTypeFromRouteConnection(routeConnection);
        // V401.41: Removed verbose "Searching" log (fires every frame per blocking entry)

        int checkedCount = 0;
        for (int i = 0; i < allDepots.Length; i++)
        {
            Entity depot = allDepots[i];
            checkedCount++;

            // V401.43: Check if depot is in a zone
            if (m_DepotToZoneId.ContainsKey(depot))
            {
                // Depot is in a zone - check if zone allows unrestricted lines
                if (!m_DepotsAllowingUnrestricted.Contains(depot))
                    continue;  // Skip restrictive zone-depot
                // V401.43: Zone allows unrestricted - this depot is available!
            }

            // Skip if already assigned this frame
            if (assignedDepotsThisFrame.Contains(depot))
                continue;

            if (!EntityManager.Exists(depot))
                continue;

            if (!m_TransportDepotLookup.TryGetComponent(depot, out var transportDepot))
                continue;

            if ((transportDepot.m_Flags & TransportDepotFlags.HasAvailableVehicles) == 0)
                continue;

            // Availability check
            // V459.1.6 (DZA-6): Reservierung einer ANDEREN TTE-Linie => skip (nicht stehlen); die reversed Request des
            // Depots (Vanilla, depot.m_TargetRequest) zaehlt wie bisher nie als Belegung.
            if (IsDepotBlockedByReservation(depot, lineEntity, -1, out _))
                continue;

            // Type check
            if (!m_PrefabRefLookup.TryGetComponent(depot, out var depotPrefabRef))
                continue;

            if (!m_TransportDepotDataLookup.TryGetComponent(depotPrefabRef.m_Prefab, out var depotData))
                continue;

            if (depotData.m_TransportType != requiredType)
                continue;

            // V401.43: Log differently for zone-depots that allow unrestricted
            if (IsDebugLogging) // V426.115
            {
                bool isOpenZoneDepot = m_DepotToZoneId.ContainsKey(depot);
                if (isOpenZoneDepot)
                {
                    DebugLog($"[DepotZoneDispatch] V401.43: Open zone-depot {depot.Index} FOUND! Available={transportDepot.m_AvailableVehicles}");
                }
                else
                {
                    DebugLog($"[DepotZoneDispatch] V401.40: Non-zone depot {depot.Index} FOUND! Available={transportDepot.m_AvailableVehicles}");
                }
            }
            return depot;
        }

        if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V401.40: No non-zone depot found (checked {checkedCount})");
        return Entity.Null;
    }

    // ═══════════════════════════════════════════════════════════════
    // PHASE 4: CREATE
    // ═══════════════════════════════════════════════════════════════

    private void CreateAllRequests(
        NativeList<PendingDispatch> pendingDispatches,
        NativeArray<Entity> createdRequests)
    {
        // V459.1.10 (DZA-10): Hier stand ein UpdateFrame-Bucket "(frame >> 4 & 7) + 4 ... to avoid collision with native
        // system's current bucket" samt AddSharedComponent(UpdateFrame). Der Offset war wirkungslos: RequestGroup(8) ist Vanillas
        // Signal "bitte einen Bucket zuweisen" — ServiceRequestSystem.UpdateRequestGroupJob entfernt RequestGroup und setzt fuer
        // JEDE Entity mit RequestGroup einen ZUFAELLIGEN UpdateFrame(random(groupCount)) (Decomp ServiceRequestSystem.cs:36-43,
        // ModificationEnd, SystemOrder.cs:270). Unser Wert lebte hoechstens bis zum naechsten Lauf. Die Zeile ist entfernt:
        // unsere Requests entstehen jetzt exakt wie Vanillas eigene (TransportLineSystem/TDAI: nur RequestGroup, UpdateFrame
        // kommt vom ServiceRequestSystem). Bis dahin ist die Request fuer TVDS unsichtbar (dessen Query verlangt UpdateFrame).
        for (int i = 0; i < pendingDispatches.Length; i++)
        {
            Entity request = EntityManager.CreateEntity(m_TransportVehicleRequestArchetype);

            EntityManager.SetComponentData(request, new ServiceRequest(reversed: false));

            // V401.3: Priority wurde bereits in Collect-Phase berechnet (Heisenbug-Fix!)
            // Dort waren die Lookups noch gültig, hier sind sie nach CreateEntity stale.
            EntityManager.SetComponentData(request, new TransportVehicleRequest(
                pendingDispatches[i].LineEntity,
                pendingDispatches[i].Priority
            ));

            // RequestGroup(8u) = "process in 8 update frames" — matches native system's group size (TVDS-Buckets 0..7)
            EntityManager.SetComponentData(request, new RequestGroup(8u));

            EntityManager.AddComponent<PathInformation>(request);
            EntityManager.AddBuffer<PathElement>(request);

            createdRequests[i] = request;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // PHASE 6: APPLY
    // ═══════════════════════════════════════════════════════════════

    private void ApplyDispatches(
        NativeList<PendingDispatch> pendingDispatches,
        NativeArray<Entity> createdRequests,
        NativeQueue<SetupQueueItem> pathfindQueue)
    {
        uint currentFrame = m_SimulationSystem.frameIndex;

        // V401.16: Deferred destruction — collect entities to destroy after loop
        using var toDestroy = new NativeList<Entity>(Allocator.Temp);

        // V401.32: Deferred destruction for old takeover requests
        using var oldRequestsToDestroy = new NativeList<Entity>(Allocator.Temp);

        for (int i = 0; i < pendingDispatches.Length; i++)
        {
            var dispatch = pendingDispatches[i];
            Entity request = createdRequests[i];

            // V459.1.1 (DZA-1): Eine Blocking-AKTIVIERUNG ersetzt die umgeleitete Vanilla-/Blocking-Request durch die frisch
            // erzeugte `request`. Die abgeloeste wird in JEDEM der folgenden Pfade zerstoert (deferred) — auch wenn die
            // Ersatz-Request selbst scheitert und zum Blocking-Halter wird: der Halter ist ab hier die neue Entity, die alte
            // darf nie als zweiter Zombie in Vanillas Request-Maschine (stale Dispatched, Backoff) weiterleben.
            if (dispatch.ReplacedRequest != Entity.Null && EntityManager.Exists(dispatch.ReplacedRequest))
                oldRequestsToDestroy.Add(dispatch.ReplacedRequest);

            // Entity validity check
            if (!EntityManager.Exists(dispatch.LineEntity))
            {
                // V401.16: Deferred destruction
                if (EntityManager.Exists(request))
                    toDestroy.Add(request);
                continue;
            }

            if (!m_TransportLineLookup.HasComponent(dispatch.LineEntity))
            {
                // V401.16: Deferred destruction
                if (EntityManager.Exists(request))
                    toDestroy.Add(request);
                continue;
            }

            // Set Line.m_VehicleRequest (ALWAYS - blocks native system!)
            var transportLine = m_TransportLineLookup[dispatch.LineEntity];
            transportLine.m_VehicleRequest = request;
            m_TransportLineLookup[dispatch.LineEntity] = transportLine;

            // V401.8: Handle blocking request (no depot)
            if (dispatch.IsBlocking)
            {
                // V401.10: Safety limit — don't create unbounded blocking requests
                // V401.18: This should NEVER happen now (checked in CollectPendingDispatches)
                if (m_BlockingRequests.Count >= MAX_BLOCKING_REQUESTS)
                {
                    // V401.18: Safety net only — CollectPendingDispatches should prevent this
                    Mod.LogWarn($"[DepotZoneDispatch] V401.18 WARNING: Unexpected blocking limit reached in ApplyDispatches for Line {dispatch.LineEntity.Index}!");
                    transportLine.m_VehicleRequest = Entity.Null;
                    m_TransportLineLookup[dispatch.LineEntity] = transportLine;

                    // V401.16: Deferred destruction
                    if (EntityManager.Exists(request))
                        toDestroy.Add(request);

                    if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking limit reached ({MAX_BLOCKING_REQUESTS}), Line {dispatch.LineEntity.Index} released to native");
                    continue;
                }

                // Store in blocking requests map for later processing
                m_BlockingRequests[dispatch.LineEntity] = new BlockingRequestInfo
                {
                    RequestEntity = request,
                    ZoneId = dispatch.ZoneId,
                    CreatedFrame = currentFrame
                };

                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Blocking request created: Line {dispatch.LineEntity.Index}, Zone {dispatch.ZoneId} (waiting for depot)");
                m_RequestsCreatedThisFrame++;
                continue;
            }

            // Normal request with depot
            if (!EntityManager.Exists(dispatch.DepotEntity) ||
                !m_TransportDepotLookup.HasComponent(dispatch.DepotEntity))
            {
                // Depot gone - convert to blocking request
                m_BlockingRequests[dispatch.LineEntity] = new BlockingRequestInfo
                {
                    RequestEntity = request,
                    ZoneId = dispatch.ZoneId,
                    CreatedFrame = currentFrame
                };
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Depot disappeared, converted to blocking: Line {dispatch.LineEntity.Index}");
                m_RequestsCreatedThisFrame++;
                continue;
            }

            // Pathfinding
            // V459.1.6 (DZA-6): Die Depot-Belegung ist eine TTE-eigene Reservierung (m_TteRequests/m_DepotReservations), das
            // Vanilla-Feld depot.m_TargetRequest wird NICHT mehr beschrieben — es gehoert der depot-eigenen reversed Request, die
            // TDAI bei JEDEM Spawn completet (TDAI.cs:725-729, [SICHER] am Decomp) und dabei eine dort geparkte TTE-Request
            // kollateral zerstoerte, wenn das Depot fuer eine ANDERE Request spawnte. (Das Log 2026-10-14 10:52:30 -> 10:52:31 zeigt
            // zwei Requests in 1,6 s fuer dieselbe Linie bei Available 3 -> 2 — es unterscheidet NICHT zwischen diesem Kollateralfall und
            // "eigener Spawn + veraltetes RequireVehicles", s. DZA-3.) Reihenfolge: erst Pfadsuche anmelden, DANN erst fremde
            // Reservierung verdraengen — scheitert die Anmeldung, bleibt der bisherige Halter intakt.
            if (!EnqueuePathfinding(pathfindQueue, request, dispatch.LineEntity, dispatch.DepotEntity))
            {
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Pathfinding FAILED - converting to blocking request");

                // Convert to blocking request
                m_BlockingRequests[dispatch.LineEntity] = new BlockingRequestInfo
                {
                    RequestEntity = request,
                    ZoneId = dispatch.ZoneId,
                    CreatedFrame = currentFrame
                };
            }
            else
            {
                // V401.32: Take over depot, cleaning up any existing non-zone request (DEFERRED)
                TakeOverDepotReservation(dispatch.DepotEntity, dispatch.LineEntity, oldRequestsToDestroy);

                // V459.1.3/V459.1.6: Request in die Buchhaltung aufnehmen (Reservierung + spaeter Karenz). Ein evtl. alter
                // Eintrag dieser Linie (tote/ersetzte Request) wird dabei bewusst ueberschrieben.
                m_TteRequests[dispatch.LineEntity] = new TteRequestRecord
                {
                    Request = request,
                    Depot = dispatch.DepotEntity,
                    CreatedFrame = currentFrame,
                    NotBeforeFrame = currentFrame
                };
                m_DepotReservations[dispatch.DepotEntity] = dispatch.LineEntity;

                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] Request {i}: Line {dispatch.LineEntity.Index} -> Depot {dispatch.DepotEntity.Index}, Zone {dispatch.ZoneId}"); // V426.115
                m_RequestsCreatedThisFrame++;
            }
        }

        // V401.39: Deferred destruction via ECB
        if (toDestroy.Length > 0 || oldRequestsToDestroy.Length > 0)
        {
            var ecb = m_EndFrameBarrier.CreateCommandBuffer();

            // V401.16: Destroy all collected entities AFTER the loop
            for (int j = 0; j < toDestroy.Length; j++)
            {
                if (EntityManager.Exists(toDestroy[j]))
                    ecb.DestroyEntity(toDestroy[j]);
            }

            // V401.32: Destroy old takeover requests AFTER the loop
            for (int j = 0; j < oldRequestsToDestroy.Length; j++)
            {
                if (EntityManager.Exists(oldRequestsToDestroy[j]))
                    ecb.DestroyEntity(oldRequestsToDestroy[j]);
            }
        }
    }

    private bool EnqueuePathfinding(
        NativeQueue<SetupQueueItem> pathfindQueue,
        Entity request,
        Entity lineEntity,
        Entity depotEntity)
    {
        if (!m_PrefabRefLookup.TryGetComponent(lineEntity, out var linePrefabRef))
            return false;

        if (!m_RouteConnectionLookup.TryGetComponent(linePrefabRef.m_Prefab, out var routeConnection))
            return false;

        PathMethod pathMethods = RouteUtils.GetPathMethods(
            routeConnection.m_RouteConnectionType,
            RouteType.TransportLine,
            routeConnection.m_RouteTrackType,
            routeConnection.m_RouteRoadType,
            routeConnection.m_RouteSizeClass
        );

        PathfindParameters parameters = new PathfindParameters
        {
            m_MaxSpeed = new float2(277.77777f, 277.77777f),
            m_WalkSpeed = new float2(5.555556f, 5.555556f),
            m_Weights = new PathfindWeights(1f, 1f, 1f, 1f),
            m_Methods = pathMethods,
            m_IgnoredRules = RuleFlags.ForbidCombustionEngines |
                             RuleFlags.ForbidHeavyTraffic |
                             RuleFlags.ForbidPrivateTraffic |
                             RuleFlags.ForbidSlowTraffic |
                             RuleFlags.AvoidBicycles,
            m_PathfindFlags = PathfindFlags.IgnoreExtraEndAccessRequirements
        };

        SetupQueueTarget origin = new SetupQueueTarget
        {
            m_Type = SetupTargetType.CurrentLocation,
            m_Methods = pathMethods,
            m_TrackTypes = routeConnection.m_RouteTrackType,
            m_RoadTypes = routeConnection.m_RouteRoadType,
            m_Entity = depotEntity
        };

        SetupQueueTarget destination = new SetupQueueTarget
        {
            m_Type = SetupTargetType.RouteWaypoints,
            m_Methods = pathMethods,
            m_TrackTypes = routeConnection.m_RouteTrackType,
            m_RoadTypes = routeConnection.m_RouteRoadType,
            m_Entity = lineEntity
        };

        pathfindQueue.Enqueue(new SetupQueueItem(request, parameters, origin, destination));

        return true;
    }

    // ═══════════════════════════════════════════════════════════════
    // HELPERS
    // ═══════════════════════════════════════════════════════════════

    private TransportType GetTransportTypeFromRouteConnection(RouteConnectionData routeConnection)
    {
        if (routeConnection.m_RouteTrackType == TrackTypes.Train)
            return TransportType.Train;
        if (routeConnection.m_RouteTrackType == TrackTypes.Tram)
            return TransportType.Tram;
        if (routeConnection.m_RouteTrackType == TrackTypes.Subway)
            return TransportType.Subway;
        if (routeConnection.m_RouteRoadType == RoadTypes.Watercraft)
            return TransportType.Ship;
        if (routeConnection.m_RouteRoadType == RoadTypes.Airplane)
            return TransportType.Airplane;
        if (routeConnection.m_RouteRoadType == RoadTypes.Helicopter)
            return TransportType.Helicopter;

        return TransportType.Bus;
    }

    private void RefreshZoneCacheIfNeeded()
    {
        int currentCount = m_ZoneQuery.CalculateEntityCount();

        // V401.11: Force refresh periodically to catch edge cases (e.g. zone deleted while paused)
        m_ZoneCacheForceRefreshCounter++;
        bool forceRefresh = m_ZoneCacheForceRefreshCounter >= ZONE_CACHE_FORCE_REFRESH_INTERVAL;

        if (currentCount == m_LastZoneCount && !forceRefresh)
            return;

        if (forceRefresh)
            m_ZoneCacheForceRefreshCounter = 0;

        m_LastZoneCount = currentCount;
        m_ZoneIdToEntity.Clear();
        m_DepotToZoneIdDirty = true;  // V401.27: Invalidate depot lookup when zone cache changes

        if (currentCount == 0)
            return;

        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < zones.Length; i++)
        {
            Entity zone = zones[i];

            if (m_DepotZoneDataLookup.TryGetComponent(zone, out var data) && data.m_IsActive)
            {
                m_ZoneIdToEntity[data.m_ZoneId] = zone;
            }
        }
    }
}
