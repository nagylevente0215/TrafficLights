using C2VM.TrafficToolEssentials.Components;
using Game;
using Game.Simulation;
using Unity.Collections;
using Unity.Entities;
using System.Collections.Generic;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation;

/// <summary>
/// V91 COORDINATED SYNC - State machine for green wave synchronization.
/// </summary>
public enum SyncState
{
    /// <summary>BARRIER: Block P1 for everyone until all are out of P1 (initial alignment)</summary>
    BARRIER = 0,
    
    /// <summary>Not yet synchronized - needs initial sync</summary>
    UNSYNCED = 1,
    
    /// <summary>Reference intersection: Waiting in current phase for others to be ready</summary>
    WAITING_FOR_OTHERS = 2,
    
    /// <summary>Non-reference: Rushing through phases to reach P1</summary>
    RUSHING_TO_P1 = 3,
    
    /// <summary>Ready and waiting at last phase before P1, waiting for GO signal</summary>
    READY_FOR_SYNC = 4,
    
    /// <summary>Synchronized! Running freely, no interventions</summary>
    SYNCED = 5
}

// V445.4 (Audit N-3): GreenWaveTimeConstants (TlTicksToRealSeconds/RealSecondsToTlTicks, V443.54 K8)
// ENTFERNT — einzige Konsumenten waren der tote IntersectionInfo.OffsetRealSeconds-Wert (vom Frontend nie
// gelesen, Vollgrep TLEFrontend/src 2026-10-12: 0 Treffer) und die tote SetIntersectionOffsetRealSeconds
// (kein Aufrufer seit V422.28). Einheiten-Wahrheit bleibt dokumentiert: CycleOffset/Durations sind TL-Ticks
// (1 Tick = 64 Sim-Frames ~ 1,07 s real bei 1x, s. SIM_FRAMES_PER_TL_TICK unten).

/// <summary>
/// Manages sync groups for green wave synchronization.
/// 
/// V91 COORDINATED SYNC APPROACH:
/// ==============================
/// 
/// The Problem:
/// - Each intersection runs its own internal cycle (P1→P2→P3→P4→P1...)
/// - We can only control WHEN P1 is allowed, not WHEN it's reached
/// - Pure AVOID can block but not synchronize
/// 
/// The Solution - Coordinated Start:
/// 1. Reference waits in its CURRENT phase (not P1!) until all others are ready
/// 2. Others "rush" to reach P1 by skipping non-P1 phases
/// 3. When all are ready (waiting just before P1): GO! Everyone enters P1
/// 4. After sync: NO MORE INTERVENTIONS - everyone runs freely!
/// 
/// Why this works:
/// - Reference waits in current phase → no P1 "sticking", other phases get time
/// - Others rush only during initial sync → temporary, not permanent
/// - After sync with equal cycle lengths → they stay synchronized naturally
/// - Self-healing: cycle length change triggers re-sync
/// </summary>
// V445.7 (Audit N-2): "[UpdateInGroup(typeof(SimulationSystemGroup))]" und "[UpdateBefore(typeof(PatchedTrafficLightSystem))]"
// ENTFERNT. CS2 ordnet Systeme ausschliesslich ueber UpdateSystem.UpdateAt/UpdateBefore (Mod.SystemSetup) und ignoriert
// diese Attribute (CLAUDE.md, ECS-Checkliste 2); dieses System ist dort BEWUSST an keiner Phase registriert — Mod.OnLoad
// erzeugt es nur. Sein OnUpdate ist leer; die Arbeit laeuft in UpdateSync(), gerufen aus PatchedTrafficLightSystem.OnUpdate
// VOR dem Job-Schedule (V422.30). Die Attribute suggerierten eine Ordnung, die nie existierte.
public partial class SyncGroupSystem : GameSystemBase
{
    private Entity m_ManagerEntity;
    private SimulationSystem m_SimulationSystem;
    private TimeSystem m_TimeSystem;
    // V445.4 (Audit M-1): Bucket-Moves (EnforceBucketInvariant) gehen per ECB ueber denselben Barrier, den
    // PatchedTrafficLightSystem fuer seine Job-Writes nutzt — Playback am Anfang des naechsten MainLoop.
    private EndFrameBarrier m_EndFrameBarrier;

    // V443.55: TEMP-DIAG LaneSignal-Lookups RUECKGEBAUT (Heisenbug widerlegt, SafeStop=594x bewiesen)

    // V443.53 (Option D): Bucket-Sync — Non-REF-Entities in Bucket (REF+1)%16 setzen.
    // Zusammen mit A2-Zusatz (rein reaktive Offset-0-GO-Freigabe) ergibt das deterministisch
    // +1 Slot (67ms) Versatz bei JEDER Phasengrenze — unabhaengig vom Save. Ohne Bucket-Sync
    // variiert der Versatz zwischen 0 (gleicher Bucket = Zufall) und 16 Slots (1,07s).
    private bool m_BucketSyncDirty;
    private EntityQuery m_SyncedIntersectionsQuery;
    // V445.7 (Opus N-2): uint ohne Wrap-Guard ist beabsichtigt — zaehlt UpdateSync-AUFRUFE (alle 4 Sim-Frames = ~15/s bei
    // 1x => Ueberlauf erst nach ~79.000 h Spielzeit; der Opus-Report hatte sich mit "~430 h" verrechnet). Alle Konsumenten
    // sind Modulo-Vergleiche (% 150, % 300, % CYCLE_WARNINGS_FALLBACK_INTERVAL), die ueber den Wrap hinweg korrekt bleiben.
    private uint m_FrameCounter = 0;
    private bool m_Initialized = false;
    
    // V229: Cached EntityQueries to prevent memory leaks!
    // GetEntityQuery() allocates memory every call if not cached!
    private EntityQuery m_ReadOnlyTrafficLightsQuery;
    private EntityQuery m_SyncGroupManagerQuery;
    
    // V91: Coordinated Sync Tracking
    private Dictionary<Entity, SyncState> m_SyncStates = new Dictionary<Entity, SyncState>();
    // V422.23: Pending re-sync requests from UI (offset changes, user actions)
    private HashSet<uint> m_PendingResyncGroups = new HashSet<uint>();
    private Dictionary<Entity, uint> m_LastCycleDurations = new Dictionary<Entity, uint>();
    private Dictionary<uint, Entity> m_GroupReferences = new Dictionary<uint, Entity>(); // GroupId -> Reference Entity
    private HashSet<uint> m_PhaseWarningsIssued = new HashSet<uint>(); // V112: Track groups that have been warned about phase count differences
    private HashSet<Entity> m_OffsetWarningsIssued = new HashSet<Entity>(); // V419.19: Track entities warned about offset clamping
    private HashSet<Entity> m_CycleDiffWarningsIssued = new HashSet<Entity>(); // V420.92: Track entities warned about cycle differences

    // V420.92: Group warnings for UI display
    private Dictionary<uint, HashSet<string>> m_GroupWarnings = new Dictionary<uint, HashSet<string>>();

    // V426.91 (C-9): Separate Dictionary für LIVE Cycle-Mismatch-Warnungen.
    // Grund für die Trennung: m_GroupWarnings enthält ZWEI Warn-Kategorien mit
    // UNTERSCHIEDLICHEM Lebenszyklus:
    //   (a) Phase-Count-Mismatch (ValidateGroupPhaseCountsAndWarn) — WARN-ONCE, durch
    //       m_PhaseWarningsIssued gegated, nur bei Gruppen-Komposition zurückgesetzt.
    //   (b) Cycle-Mismatch (>10%) — sollte LIVE sein und verschwinden sobald der User
    //       die Durations angleicht.
    // Würde man (wie ursprünglich angedacht) m_GroupWarnings pro Sync-Zyklus komplett
    // clearen, würde (a) PERMANENT zerstört (der Gate verhindert das Re-Add) → bestehende
    // Funktionalität bricht. Deshalb leben die Cycle-Warnungen hier separat und werden pro
    // Zyklus neu aufgebaut (HashSets werden wiederverwendet, keine Allokation pro Zyklus).
    // V443.39 (C-1 perf): Struct statt String — eliminiert pro-Frame String-Allokation.
    // String-Formatierung NUR noch in GetGroupWarnings (UI-Abruf, selten).
    private Dictionary<uint, HashSet<CycleMismatchKey>> m_CycleWarnings = new();

    // V443.41 (A-4 Perf): Dirty-Gate fuer ComputeCycleWarnings. Der Mismatch ist eine STATISCHE
    // Konfigurations-Eigenschaft (haengt nur von Mitgliedschaft + Phasen-Durations/-Anzahl ab, s.
    // ComputeCycleWarnings) — bis V443.40 wurde er trotzdem in JEDEM UpdateSync (alle 4 Sim-Frames) ueber
    // Gruppen x Entities mit Lookups + Buffer-Iteration neu berechnet. Jetzt event-getrieben:
    //   - Trigger (alle setzen dieses Flag): ForceGroupResync/TriggerGroupResync (jede Resync-Ursache),
    //     Self-Healing-Zyklusaenderung (deckt auch Sim-seitige Duration-Schreiber wie das GW-Healing in
    //     CustomStateMachine), CreateGroup/DeleteGroup/RemoveIntersectionFromGroup, ResetForNewGame,
    //     UIBindings: Duration-Slider-Commit + Lock-Toggle (CallUpdateCustomPhaseData), Beitritt/Austritt/
    //     Sync-Toggle (CallUpdateSyncSettings) — Letzteres NOETIG, weil "Sync aus, Gruppe bleibt" keinen
    //     ForceGroupResync ausloest.
    //   - Entity-Count-Vergleich in ApplySyncToIntersections: Abriss/Neubau einer CTL-Entity hat KEINEN
    //     Event-Pfad — eine abgerissene abweichende Kreuzung muss den Banner trotzdem raeumen.
    //   - Fallback-Takt (Defense-in-Depth, Muster DepotZoneDispatch ZONE_CACHE_FORCE_REFRESH): jeder
    //     CYCLE_WARNINGS_FALLBACK_INTERVAL-te UpdateSync (256 x 4 Sim-Frames ~ 17 s bei 1x) rechnet
    //     unbedingt neu. Deckt die Auslassungsliste: Legacy-Hybrid-Save-Healing in gerade INAKTIVER
    //     Gruppe (Self-Healing-Zeile liegt hinter dem Time-Window-continue), Abriss+Neubau im selben Tick,
    //     kuenftige unbekannte Schreiber. Kosten des Fallbacks: 1/256 der bisherigen.
    // DeleteGroup's m_CycleWarnings.Remove(groupId) bleibt bewusst AUSSERHALB des Gates (kein Recompute
    // noetig, nur ein Remove — die Restgruppen recomputen ueber das Flag).
    private bool m_CycleWarningsDirty = true;
    private int m_LastCycleWarningsEntityCount = -1;
    private const uint CYCLE_WARNINGS_FALLBACK_INTERVAL = 256;

    /// <summary>
    /// V443.39 (C-1 perf): Struct-Key fuer Cycle-Mismatch-Warnungen. Ersetzt die per-Frame
    /// String-Interpolation ($"Cycle mismatch: {own} vs {max} ({diff:P0})") durch einen
    /// allokationsfreien Struct. ToWarningString() formatiert NUR wenn die UI es anfragt.
    /// Dedup per Equals (own+max), da identische Zahlenkombinationen denselben Text ergeben.
    /// </summary>
    private readonly struct CycleMismatchKey : System.IEquatable<CycleMismatchKey>
    {
        public readonly uint OwnCycle;
        public readonly uint MaxCycle;
        public readonly float Diff;

        public CycleMismatchKey(uint own, uint max, float diff)
        {
            OwnCycle = own;
            MaxCycle = max;
            Diff = diff;
        }

        public bool Equals(CycleMismatchKey other)
            => OwnCycle == other.OwnCycle && MaxCycle == other.MaxCycle;

        public override bool Equals(object obj)
            => obj is CycleMismatchKey k && Equals(k);

        public override int GetHashCode()
            => System.HashCode.Combine(OwnCycle, MaxCycle);

        public string ToWarningString()
            => $"Cycle mismatch: {OwnCycle} vs {MaxCycle} ({Diff:P0})";
    }
    
    // V266: Safety timeout tracking - prevents intersections from being stuck forever
    // V445.4 (Audit N-3): m_BlockedSinceTimer ENTFERNT — seit V426.85 nie befuellt (die Detektion laeuft ueber
    // ctl.m_Timer, s. SAFETY NET in ApplySyncToIntersections; Vollgrep "m_BlockedSinceTimer[" / ".Add(" /
    // ".TryAdd(" = 0 Treffer), die neun Remove/Clear-Stellen waren No-ops auf einem leeren Dictionary.
    private Dictionary<Entity, uint> m_ForceReleaseGraceUntil = new Dictionary<Entity, uint>(); // V420.96: Grace period after FORCE RELEASE
    // V442.46: Verhindert doppelten TriggerGroupResync im selben Frame. Wenn mehrere Entities
    // derselben Gruppe gleichzeitig timeouten, wuerde jede TriggerGroupResync aufrufen und die
    // Grace der vorherigen Entity loeschen (TriggerGroupResync leert ForceReleaseGraceUntil).
    // Mit diesem Guard: erster Timeout triggert den Resync, weitere setzen nur ihre eigene Grace.
    private HashSet<uint> m_GroupsResyncedThisFrame = new HashSet<uint>();
    // V443.52 (C2): SAFETY_TIMEOUT_MULTIPLIER (war 3) ENTFERNT — Timeout ist jetzt 1.5x + Margin.
    private const uint SAFETY_TIMEOUT_MIN_TICKS = 90;  // V426.85 (B-1): Mindest-Timeout (~96s real bei 1×) gegen False-Positives bei sehr kurzen Zyklen
    // V443.52 (Paket C2): Absoluter Deckel ENTFERNT — Timeout ist jetzt relativ (1.5x + Margin).
    // Vorher 300 TL-Ticks (~5 min). Bei Default-Config (min=2, max=300) war maxCycle = 604
    // (aus (min+max)/2) → Timeout 1812 → Deckel griff. Mit der ehrlichen Zyklusformel (C1,
    // min+4) ist maxCycle korrekt → Deckel unnoetig. Lange Zyklen (4×164) synchronisieren jetzt.
    private const uint SAFETY_TIMEOUT_MARGIN_TICKS = 20; // V443.52: Puffer fuer Resync-Latenz

    // V443.55 (ECT fuer GW): EINZIGE Formel-Quelle fuer die reale GW-Phasendauer.
    // Gruen = Min+1 (A1 Festzeit), Uebergang = Ending(2+ECT) + Changing(1) + Beginning(1).
    // ECT = Extra Clear Time (Settings-Slider 0-5, global, ExtraData.m_ExtraClearTicks).
    // V443.52 hatte die Konstante 3 (GW-Bypass: 1+1+1). V443.55 entfernt den Bypass:
    // GW-Kreuzungen nutzen jetzt die Vanilla-Ending-Basis (2 Ticks) + ECT wie alle anderen.
    // Bei ECT=0: Uebergang = 4 Ticks (statt 3 mit Bypass) = +1 Tick pro Phase (Vanilla-konform).
    // Konsumenten: ownCycleDuration, maxCycleDuration, CycleWarnings, UpdateGroupBaseCycle,
    // Dashboard TotalCycleDuration. NICHT: GetReferenceP1Duration (nur Gruen-Dauer Min+1).
    // FORMEL-SPIEGEL: UISystem.UIBindings.cs:~328 (dort Inline — bei Aenderung mitziehen!).
    private uint m_GwTransitionTicks = 4; // Default: Ending(2) + Changing(1) + Beginning(1), ECT=0
    private uint GwPhaseTicks(in CustomPhaseData p) => (uint)p.m_MinimumDuration + 1 + m_GwTransitionTicks;

    // V422.21: GroupTimer läuft jetzt in TL-Ticks (Simulation/64), nicht mehr in Display-Frames
    // Keine Konvertierung mehr nötig — alle Einheiten sind TL-Ticks
    // SIM_FRAMES_PER_TL_TICK = GetUpdateInterval(4) × UpdateFrame-Buckets(16) = 64
    private const uint SIM_FRAMES_PER_TL_TICK = 64;
    private uint m_LastSimFrame = 0;
    private uint m_SimFrameAccumulator = 0;

    // V283: IsDebugLoggingEnabled moved to Mod.cs - use Mod.IsDebugLoggingEnabled or Mod.LogDebug()

    // V396 M2: Cached collections for CleanupOrphanedDictionaryEntries (avoids allocations per call)
    private HashSet<Entity> m_ValidEntitiesCache = new HashSet<Entity>();
    private List<Entity> m_ToRemoveStatesCache = new List<Entity>();
    private List<Entity> m_ToRemoveCyclesCache = new List<Entity>();
    private List<uint> m_ToRemoveRefsCache = new List<uint>();
    private HashSet<uint> m_ActiveGroupIdsCache = new HashSet<uint>();
    private List<uint> m_ToRemoveWarningsCache = new List<uint>();
    private List<Entity> m_ToRemoveBlockedCache = new List<Entity>();

    // V420.95: Cached lists for ValidateGroupPhaseCountsAndWarn (reused, no per-call allocation)
    private List<(Entity entity, int phases)> m_ValidateMembersCache = new List<(Entity, int)>();
    private List<Entity> m_ValidateSinglePhaseCache = new List<Entity>();

    // V443.56 (H2): Gruppen-Index — einmal pro ApplySyncToIntersections gebaut (1 Pass ueber
    // allEntities), dann von ALLEN Helfer-Methoden genutzt. Eliminiert O(G×E)-Scans.
    // Key = m_SyncGroupId, Value = Liste der aktiven Mitglieder (m_UseSyncedCycle == true).
    // Listen werden wiederverwendet (Clear statt New — Pool-Pattern wie m_ValidateMembersCache).
    private readonly Dictionary<uint, List<Entity>> m_GroupMembersIndex = new();
    private readonly List<List<Entity>> m_GroupMembersPool = new(); // freie Listen fuer Wiederverwendung

    // === V420.93 PERFORMANCE: ComponentLookup statt EntityManager ===
    private ComponentLookup<CustomTrafficLights> m_CustomTrafficLightsLookup;
    private ComponentLookup<Game.Net.TrafficLights> m_TrafficLightsLookup;
    private ComponentLookup<SyncGroupManager> m_SyncGroupManagerLookup;
    private BufferLookup<CustomPhaseData> m_CustomPhaseDataLookup;
    private BufferLookup<SyncGroup> m_SyncGroupLookup;

    // === V420.94 PERFORMANCE: Pre-computed group states ===
    /// <summary>
    /// Cached group state to avoid O(n²) iterations.
    /// Computed once per frame in PreComputeGroupStates().
    /// </summary>
    private struct GroupStateCache
    {
        /// <summary>True if all non-reference entities are "ready" (for AreAllOthersReady)</summary>
        public bool AllNonRefReady;

        /// <summary>
        /// Smallest offset whose entity is NOT in syncPhase.
        /// If all are in P1, this is ushort.MaxValue.
        /// Used for AreAllSmallerOffsetsInSyncPhase: return (myOffset >= minOffsetNotInP1)
        /// </summary>
        public ushort MinOffsetNotInP1;

        /// <summary>Number of active members in this group (for debugging)</summary>
        public int MemberCount;

        /// <summary>
        /// V422.24b: True wenn REF an phaseBeforeSync steht.
        /// Zusammen mit AllNonRefReady: REF wird P1 betreten → Non-REF Offset=0 sofort releasen.
        /// </summary>
        public bool RefAtPhaseBeforeSync;

        /// <summary>
        /// V426.101: True wenn ALLE relative-Offset-0 Entities (inkl. REF) wechselbereit sind —
        /// d.h. an phaseBeforeSync stehen UND ihre Mindestdauer abgelaufen ist, ODER bereits in
        /// syncPhase (P1) sind.
        ///
        /// Problem das dies löst: AllNonRefReady prüft NUR die Phasen-POSITION. Eine Offset-0-
        /// Kreuzung die phaseBeforeSync gerade erst betreten hat (Mindestdauer läuft noch) zählt
        /// als "ready" → alle Offset-0 bekommen avoid=0, schnellere Geschwister (kürzere Min)
        /// wechseln zuerst, langsamere (längere Min) hängen nach (beobachtet: K2 in P4@94%
        /// während K1/K3 schon in P1).
        ///
        /// SCOPE: NUR relative-Offset-0 (absOffset &lt;= refOffset). Offset&gt;0 Entities haben
        /// Offset-Puffer und laufen über den offsetReached-Pfad — sie werden hier NICHT geprüft,
        /// sonst würde der REF unnötig auf deren Mindestdauer warten (Mixed-Offset-Regress).
        /// </summary>
        public bool AllSameOffsetMinReady;
    }

    // V420.94: Group state cache - reused each frame, no allocations
    private Dictionary<uint, GroupStateCache> m_GroupStateCache;

    // V420.94: Cached group data (refP1Duration, maxCycleDuration, refOffset) - reused each frame
    private Dictionary<uint, (uint refP1Duration, uint maxCycleDuration, ushort refOffset)> m_GroupDataCache;

    protected override void OnCreate()
    {
        base.OnCreate();
        // V420.93: Lookup-Initialisierung
        m_CustomTrafficLightsLookup = GetComponentLookup<CustomTrafficLights>(false); // RW
        m_TrafficLightsLookup = GetComponentLookup<Game.Net.TrafficLights>(true);      // V443.14: ReadOnly — seit V426.82 nur noch Lesepfade (Direct-Phase-Copy entfernt)
        m_SyncGroupManagerLookup = GetComponentLookup<SyncGroupManager>(false);        // RW
        m_CustomPhaseDataLookup = GetBufferLookup<CustomPhaseData>(true);              // RO
        m_SyncGroupLookup = GetBufferLookup<SyncGroup>(false);                         // V422.31: RW — Buffer wird an 5 Stellen beschrieben (Timer, GoTimestamp, Rename, Settings)
        // V443.55: TEMP-DIAG Lookups RUECKGEBAUT (s. Feld-Kommentar)
        // V420.94: Initialize group state caches (reused each frame)
        m_GroupStateCache = new Dictionary<uint, GroupStateCache>();
        m_GroupDataCache = new Dictionary<uint, (uint, uint, ushort)>();
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
        m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();
        m_EndFrameBarrier = World.GetOrCreateSystemManaged<EndFrameBarrier>(); // V445.4 (M-1)
        m_ManagerEntity = Entity.Null;
        m_SyncedIntersectionsQuery = default;

        Mod.LogDebug("[SyncGroupSystem] OnCreate completed");
    }

    /// <summary>
    /// V229: SAFE lazy initialization for ReadOnly CustomTrafficLights query.
    /// Prevents memory leak from GetEntityQuery() allocating on every call!
    /// V445.4 (Audit M-2): Exclude Deleted/Destroyed/Temp (Vorbild PatchedTrafficLightSystem.OnCreate-Query).
    /// Das Deleted-Tag lebt bis zum CleanUpSystem am Frame-Ende — ohne Exclude zaehlten Merge/Count/
    /// GetIntersectionsInGroup/UpdateGroupBaseCycle abgerissene Kreuzungen noch einen Frame lang mit;
    /// Temp-Previews (Hover mit Upgrade-Tool) duerfen nie in die GW-Logik.
    /// </summary>
    private EntityQuery GetOrCreateReadOnlyTrafficLightsQuery()
    {
        if (m_ReadOnlyTrafficLightsQuery == default)
        {
            m_ReadOnlyTrafficLightsQuery = GetEntityQuery(
                ComponentType.ReadOnly<CustomTrafficLights>(),
                ComponentType.Exclude<Game.Common.Deleted>(),
                ComponentType.Exclude<Game.Common.Destroyed>(),
                ComponentType.Exclude<Game.Tools.Temp>());
        }
        return m_ReadOnlyTrafficLightsQuery;
    }

    /// <summary>
    /// V445.4 (Audit M-2 + N-3): EINE Lazy-Init fuer die ReadWrite-Query statt dreier identischer Inline-Bloecke
    /// (ApplySyncToIntersections, ClearIntersectionReferencesToGroup, PropagateGroupSettingsToIntersections) —
    /// mit Exclude Deleted/Destroyed/Temp (Vorbild PatchedTrafficLightSystem.OnCreate-Query). Vorher lief die
    /// GW-Logik (avoid-Writes, EnforceBucketInvariant-Moves, Gruppen-Index) auch ueber Deleted-Entities.
    /// </summary>
    private EntityQuery GetOrCreateSyncedIntersectionsQuery()
    {
        if (m_SyncedIntersectionsQuery == default)
        {
            m_SyncedIntersectionsQuery = GetEntityQuery(
                ComponentType.ReadWrite<CustomTrafficLights>(),
                ComponentType.Exclude<Game.Common.Deleted>(),
                ComponentType.Exclude<Game.Common.Destroyed>(),
                ComponentType.Exclude<Game.Tools.Temp>());
            Mod.LogDebug("[SyncGroupSystem] Created m_SyncedIntersectionsQuery on-demand");
        }
        return m_SyncedIntersectionsQuery;
    }
    
    /// <summary>
    /// V229: SAFE lazy initialization for SyncGroupManager query.
    /// V445.6 (Opus-Audit N-1 "nie benutzt" WIDERLEGT — NICHT entfernt): Aufrufer ist CreateOrFindManagerEntity
    /// (Manager-Lookup nach Load / bei verlorener Referenz). Der Audit-Grep suchte nur den FELDNAMEN, der
    /// ausserhalb dieser Methode tatsaechlich nicht vorkommt; die METHODE wird gerufen (Grep auf den
    /// Methodennamen, Treffer lesen — DOKTRIN "Grep ist ein Indiz").
    /// </summary>
    private EntityQuery GetOrCreateSyncGroupManagerQuery()
    {
        if (m_SyncGroupManagerQuery == default)
        {
            m_SyncGroupManagerQuery = GetEntityQuery(ComponentType.ReadOnly<SyncGroupManager>());
        }
        return m_SyncGroupManagerQuery;
    }
    
    /// <summary>
    /// Initialize the system - creates manager entity and sets up RequireForUpdate.
    /// Called from EnsureGroupsLoaded or first OnUpdate.
    /// V442.44: Ruft nach CreateOrFindManagerEntity IMMER MergeGroupsFromIntersections
    /// auf — rekonstruiert Gruppen aus Kreuzungsdaten, falls der Buffer leer ist (Entity
    /// nicht serialisiert oder Buffer verloren). Bei gefuelltem Buffer ist der Merge ein
    /// No-Op. KERN-FIX fuer die GW-Persistierung (User-Report dg8882_: Gruppen gehen
    /// beim Save/Load verloren).
    /// </summary>
    private void Initialize()
    {
        if (m_Initialized) return;

        CreateOrFindManagerEntity();

        if (m_ManagerEntity != Entity.Null)
        {
            // V442.44: Lookups refreshen — CreateOrFindManagerEntity kann eine neue Entity
            // erstellt haben (Strukturaenderung invalidiert Member-Lookups, V426.87 C-4 Muster).
            // Bei gefundener Entity ist der Refresh ein guenstiger No-Op.
            m_SyncGroupLookup = GetBufferLookup<SyncGroup>(false);
            m_CustomTrafficLightsLookup = GetComponentLookup<CustomTrafficLights>(false);
            m_SyncGroupManagerLookup = GetComponentLookup<SyncGroupManager>(false);

            // V442.44: IMMER nach CreateOrFindManagerEntity mergen — Gruppen aus den
            // Kreuzungsdaten rekonstruieren, falls der Buffer leer/teilweise ist.
            // MergeGroupsFromIntersections ist nicht-destruktiv: vorhandene Gruppen
            // werden NIE ueberschrieben/geloescht; nur fehlende, auf Kreuzungen
            // referenzierte Gruppen werden ergaenzt. Bei korrekt deserialisiertem
            // Buffer ist der Merge ein No-Op (alle Ids in 'existing').
            MergeGroupsFromIntersections();
            m_BucketSyncDirty = true; // V443.53: Bucket-Sync nach Load/Init

            var buffer = m_SyncGroupLookup[m_ManagerEntity];
            // V442.44: INFO statt DEBUG — im User-Log sichtbar, Diagnose fuer Persistierungsfragen
            Mod.LogInfo($"[SyncGroupSystem] Initialized: Entity.Index={m_ManagerEntity.Index}, {buffer.Length} group(s) after merge");

            m_Initialized = true;
        }
    }
    
    // V422.15: Entity-Cleanup VOR dem Laden — verhindert ChunkStore-Overflow bei Doppel-Laden
    // V457.0: UNBEDINGT bei JEDEM Purpose — Cleanup (Hauptmenue-Rueckkehr) war nicht behandelt;
    // ResetForNewGame nullte die Referenz ohne die Entity zu zerstoeren, LoadGame-Preload fand
    // m_ManagerEntity==Null und ueberging den Destroy → Zombie-Akkumulation bei Load→Menu→Load.
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGamePreload(purpose, mode);

        if (m_ManagerEntity != Entity.Null && EntityManager.Exists(m_ManagerEntity))
        {
            EntityManager.DestroyEntity(m_ManagerEntity);
            Mod.LogDebug($"[SyncGroupSystem] V457.0: Destroyed manager entity in OnGamePreload (purpose={purpose})");
        }
        m_ManagerEntity = Entity.Null;
        m_Initialized = false;
    }

    /// <summary>
    /// V422.16: Resets system state when a new game is loaded.
    /// Entity-Destruction passiert in OnGamePreload (V422.15), NICHT hier.
    /// Hier nur State/Caches resetten — Entity bleibt erhalten.
    /// </summary>
    public void ResetForNewGame()
    {
        Mod.LogDebug("[SyncGroupSystem] ResetForNewGame called");

        // V422.16: Entity-Destruction ENTFERNT — passiert in OnGamePreload (V457.0: bei JEDEM Purpose).
        // V457.0: m_ManagerEntity ist hier immer Null (OnGamePreload hat es zerstoert+genullt).
        // Initialize findet die deserialisierte Entity spaeter per Query (CreateOrFindManagerEntity).
        // Hier nur State/Caches resetten.

        // Reset references — Entity wird NICHT zerstört, nur Referenz genullt
        // Initialize/EnsureGroupsLoaded findet die deserialisierte Entity per Query
        m_ManagerEntity = Entity.Null;
        m_Initialized = false;
        m_LastSimFrame = m_SimulationSystem?.frameIndex ?? 0; // V422.21: Auf aktuelle Sim-Frame initialisieren (nicht 0!)
        m_SimFrameAccumulator = 0;
        m_FrameCounter = 0;
        
        // V91: Clear all sync tracking for fresh start
        m_PendingResyncGroups.Clear(); // V422.31: Fehlte! Stale Resyncs bei Spielstandwechsel verhindern
        m_SyncStates.Clear();
        m_LastCycleDurations.Clear();
        m_GroupReferences.Clear();
        m_PhaseWarningsIssued.Clear(); // V112: Reset warnings for new game
        m_OffsetWarningsIssued.Clear(); // V419.19: Reset offset warnings
        m_ForceReleaseGraceUntil.Clear(); // V420.96: Reset grace period tracking
        m_CycleDiffWarningsIssued.Clear(); // V420.92: Reset cycle diff warnings
        m_GroupWarnings.Clear(); // V420.92: Reset group warnings
        m_CycleWarnings.Clear(); // V426.91 (C-9): Reset live cycle-mismatch warnings
        m_CycleWarningsDirty = true;            // V443.41: neue Stadt => Warnungen beim ersten UpdateSync neu aufbauen
        m_LastCycleWarningsEntityCount = -1;    // V443.41: Count-Vergleich neu ankern
        m_GroupStateCache.Clear(); // V442.44 GW-A1: Defensiv — werden pro Frame in PreComputeGroupStates geleert,
        m_GroupDataCache.Clear();  // aber zwischen Load und erstem UpdateSync koennten stale Referenzen stehen
        m_GroupsResyncedThisFrame.Clear(); // V442.46: Defensiv — wird pro Frame in ApplySyncToIntersections geleert
        m_GroupMemberCountCache.Clear(); // V443.40 (N-1): Defensiv — Entities aendern sich bei Load

        // V396 M2: Clear cached cleanup collections
        m_ValidEntitiesCache.Clear();
        m_ToRemoveStatesCache.Clear();
        m_ToRemoveCyclesCache.Clear();
        m_ToRemoveRefsCache.Clear();
        m_ActiveGroupIdsCache.Clear();
        m_ToRemoveWarningsCache.Clear();
        m_ToRemoveBlockedCache.Clear();

        Mod.LogDebug("[SyncGroupSystem] V91 sync tracking cleared");
    }

    /// <summary>
    /// V422.23: Queues a re-sync for the specified group.
    /// Called from UIBindings when user changes offset or sync settings.
    /// Actual BARRIER reset happens in next UpdateSync (when lookups are fresh).
    /// </summary>
    public void ForceGroupResync(uint groupId)
    {
        if (groupId > 0)
        {
            m_PendingResyncGroups.Add(groupId);
            m_CycleWarningsDirty = true; // V443.41: jede Resync-Ursache (Topologie, Beitritt, Austritt) kann den Mismatch aendern
            m_BucketSyncDirty = true; // V443.53: Bucket-Sync bei Beitritt/Austritt/Offset-Aenderung
            Mod.LogDebug($"[SyncGroupSystem] V422.23: Re-sync queued for Group[{groupId}]"); // V442.41: DEBUG (Mechanik-Spur je User-Aenderung)
        }
    }

    /// <summary>
    /// V443.41 (A-4 Perf): Externer Trigger fuer den Cycle-Warnungs-Recompute (s. m_CycleWarningsDirty).
    /// Aufrufer: UISystem.UIBindings — Duration-Slider/Lock-Toggle (CallUpdateCustomPhaseData) und
    /// Sync-Einstellungen (CallUpdateSyncSettings). Wirkt beim naechsten UpdateSync; billig (ein bool).
    /// </summary>
    public void SetCycleWarningsDirty()
    {
        m_CycleWarningsDirty = true;
    }

    /// <summary>
    /// V443.56 (H2): Gruppen-Index bauen — EIN Pass ueber allEntities. Danach liefert
    /// GetGroupMembers(groupId) die Mitglieder-Liste in O(1) statt O(E)-Scan.
    /// Listen werden per Pool wiederverwendet (kein GC-Druck bei wiederholtem Aufruf).
    /// </summary>
    private void BuildGroupMembersIndex(NativeArray<Entity> allEntities)
    {
        // Alte Listen zurueck in den Pool (Clear, nicht Dispose — Kapazitaet ueberlebt)
        foreach (var kvp in m_GroupMembersIndex)
        {
            kvp.Value.Clear();
            m_GroupMembersPool.Add(kvp.Value);
        }
        m_GroupMembersIndex.Clear();

        for (int i = 0; i < allEntities.Length; i++)
        {
            Entity entity = allEntities[i];
            if (!m_CustomTrafficLightsLookup.HasComponent(entity)) continue;
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (!ctl.IsGreenWaveMember()) continue; // V447.0 (O-1): Formel-Quelle, bit-identisch zu "Id == 0 || !UseSynced"

            if (!m_GroupMembersIndex.TryGetValue(ctl.m_SyncGroupId, out var list))
            {
                // Liste aus dem Pool nehmen oder neu erstellen
                if (m_GroupMembersPool.Count > 0)
                {
                    list = m_GroupMembersPool[m_GroupMembersPool.Count - 1];
                    m_GroupMembersPool.RemoveAt(m_GroupMembersPool.Count - 1);
                }
                else
                {
                    list = new List<Entity>(16);
                }
                m_GroupMembersIndex[ctl.m_SyncGroupId] = list;
            }
            list.Add(entity);
        }
    }

    /// <summary>
    /// V443.56 (H2): Mitglieder einer Gruppe aus dem Index holen. Leer wenn Gruppe nicht existiert.
    /// </summary>
    private List<Entity> GetGroupMembers(uint groupId)
    {
        return m_GroupMembersIndex.TryGetValue(groupId, out var list) ? list : s_EmptyEntityList;
    }
    private static readonly List<Entity> s_EmptyEntityList = new();

    /// <summary>
    /// V118/V396 M2: Removes entries from dictionaries for entities that no longer exist
    /// or are no longer part of any sync group.
    /// Called periodically to prevent memory leaks and stale data.
    /// V396: Uses cached collections to avoid allocations per call.
    /// </summary>
    private void CleanupOrphanedDictionaryEntries(NativeArray<Entity> currentEntities)
    {
        // V396 M2: Clear and reuse cached collections instead of allocating new ones
        m_ValidEntitiesCache.Clear();
        m_ToRemoveStatesCache.Clear();
        m_ToRemoveCyclesCache.Clear();
        m_ToRemoveRefsCache.Clear();
        m_ActiveGroupIdsCache.Clear();
        m_ToRemoveWarningsCache.Clear();
        m_ToRemoveBlockedCache.Clear();

        // Build HashSet of valid entities for fast lookup
        // V445.7: aktive Gruppen-Ids im SELBEN Pass sammeln — die fruehere zweite Schleife (V119.7) iterierte
        // m_ValidEntitiesCache erneut mit denselben zwei Lookups je Entity und derselben Bedingung. Ergebnis identisch.
        for (int i = 0; i < currentEntities.Length; i++)
        {
            var entity = currentEntities[i];
            if (m_CustomTrafficLightsLookup.HasComponent(entity))
            {
                var ctl = m_CustomTrafficLightsLookup[entity];
                if (ctl.IsGreenWaveMember()) // V447.0 (O-1): Formel-Quelle
                {
                    m_ValidEntitiesCache.Add(entity);
                    m_ActiveGroupIdsCache.Add(ctl.m_SyncGroupId); // V119.7-Semantik, jetzt inline
                }
            }
        }

        // Clean m_SyncStates
        foreach (var kvp in m_SyncStates)
        {
            if (!m_ValidEntitiesCache.Contains(kvp.Key))
                m_ToRemoveStatesCache.Add(kvp.Key);
        }
        foreach (var entity in m_ToRemoveStatesCache)
            m_SyncStates.Remove(entity);

        // Clean m_LastCycleDurations
        foreach (var kvp in m_LastCycleDurations)
        {
            if (!m_ValidEntitiesCache.Contains(kvp.Key))
                m_ToRemoveCyclesCache.Add(kvp.Key);
        }
        foreach (var entity in m_ToRemoveCyclesCache)
            m_LastCycleDurations.Remove(entity);

        // Clean m_GroupReferences - remove refs to entities that don't exist anymore
        foreach (var kvp in m_GroupReferences)
        {
            if (!m_ValidEntitiesCache.Contains(kvp.Value))
                m_ToRemoveRefsCache.Add(kvp.Key);
        }
        foreach (var groupId in m_ToRemoveRefsCache)
            m_GroupReferences.Remove(groupId);

        // V119.7: Clean m_PhaseWarningsIssued for groups that no longer exist
        // (V445.7: m_ActiveGroupIdsCache wird im ersten Pass oben befuellt — die zweite Schleife darueber entfiel.)
        foreach (var groupId in m_PhaseWarningsIssued)
        {
            if (!m_ActiveGroupIdsCache.Contains(groupId))
                m_ToRemoveWarningsCache.Add(groupId);
        }
        foreach (var groupId in m_ToRemoveWarningsCache)
            m_PhaseWarningsIssued.Remove(groupId);

        // V445.4: m_BlockedSinceTimer-Cleanup entfernt (Feld entfernt, s. Felddeklaration).
        // V420.96: Clean m_ForceReleaseGraceUntil for entities no longer in sync groups
        m_ToRemoveBlockedCache.Clear();
        foreach (var kvp in m_ForceReleaseGraceUntil)
        {
            if (!m_ValidEntitiesCache.Contains(kvp.Key))
                m_ToRemoveBlockedCache.Add(kvp.Key);
        }
        foreach (var entity in m_ToRemoveBlockedCache)
            m_ForceReleaseGraceUntil.Remove(entity);

        // V419.19: Clean m_OffsetWarningsIssued for entities that no longer exist
        m_ToRemoveBlockedCache.Clear(); // Reuse cache for entities
        foreach (var entity in m_OffsetWarningsIssued)
        {
            if (!m_ValidEntitiesCache.Contains(entity))
                m_ToRemoveBlockedCache.Add(entity);
        }
        foreach (var entity in m_ToRemoveBlockedCache)
            m_OffsetWarningsIssued.Remove(entity);

        // V420.92: Clean m_CycleDiffWarningsIssued
        m_ToRemoveBlockedCache.Clear(); // Reuse cache
        foreach (var entity in m_CycleDiffWarningsIssued)
        {
            if (!m_ValidEntitiesCache.Contains(entity))
                m_ToRemoveBlockedCache.Add(entity);
        }
        foreach (var entity in m_ToRemoveBlockedCache)
            m_CycleDiffWarningsIssued.Remove(entity);

        if (m_ToRemoveStatesCache.Count > 0 || m_ToRemoveCyclesCache.Count > 0 || m_ToRemoveRefsCache.Count > 0 || m_ToRemoveWarningsCache.Count > 0 || m_ToRemoveBlockedCache.Count > 0)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-DEBUG] V118/V119/V266: Cleanup removed {m_ToRemoveStatesCache.Count} states, {m_ToRemoveCyclesCache.Count} cycles, {m_ToRemoveRefsCache.Count} refs, {m_ToRemoveWarningsCache.Count} warnings, {m_ToRemoveBlockedCache.Count} blocked"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }
    
    protected override void OnStartRunning()
    {
        base.OnStartRunning();
        Mod.LogDebug("[SyncGroupSystem] OnStartRunning called");
    }
    
    protected override void OnStopRunning()
    {
        base.OnStopRunning();
        Mod.LogDebug("[SyncGroupSystem] OnStopRunning called");
    }
    
    /// <summary>
    /// Public method called from UISystem.OnUpdate() every frame.
    /// This bypasses the ECS query requirements that prevent OnUpdate from running.
    /// </summary>
    public void UpdateSync()
    {
        m_FrameCounter++;

        // V443.55: ECT-Wert fuer GW-Zyklusformel — einmal pro UpdateSync aus Settings lesen.
        // Global (nicht pro Kreuzung), identisch zur ExtraData-Befuellung in PTLS.OnUpdate.
        {
            var s = Mod.m_Settings;
            int ect = (s != null && s.m_ExtraClearTimeEnabled)
                ? System.Math.Clamp(s.m_ExtraClearTimeTicks, 0, 5) : 0;
            m_GwTransitionTicks = (uint)(2 + ect + 2); // Ending(2+ECT) + Changing(1) + Beginning(1)
        }

        // V422.30: GetComponentLookup statt Update(this) — bekanntes ECS Heisenbug Pattern!
        // Update(this) kann nach Job-Write-Back stale Daten liefern wenn die Dependency-Chain
        // zwischen verschiedenen SystemGroups nicht korrekt aufgelöst wird.
        // GetComponentLookup erzwingt einen frischen Lookup der garantiert aktuelle Chunk-Daten liest.
        // V443.54 (N-2): Kein explizites CompleteDependency noetig — der vorherige PTLS-Job
        // ist ueber EndFrameBarrier.OnUpdate (Decomp EndFrameBarrier.cs:39, producerHandle.Complete())
        // GARANTIERT fertig bevor der naechste RENDER-Frame beginnt. PTLS.OnUpdate ruft UpdateSync VOR dem
        // Job-Schedule auf (V449.0: Zeilen-Ref "PTLS:930 vor :940" war stale — der Aufruf steht im try-Block
        // direkt vor ResetFilter/Schedule, s. PatchedTrafficLightSystem.OnUpdate) → die Lookups hier lesen
        // IMMER den letzten Job-Output.
        // V450.0-KORREKTUR (Heisenbug-Audit P-3): "bevor der naechste Frame beginnt" galt nur fuer RENDER-Frames.
        // Innerhalb EINES Render-Frames laufen bis zu 2 x Speed SIM-Frames (Decomp SimulationSystem.cs:255-257,
        // :277-288); ab der 5. Sim-Iteration ruft UpdateSystem.Update fuer PTLS ResetDependency (UpdateSystem.cs:
        // 247-250, Intervall 4 <= iterationIndex), womit auch Vanillas Self-Complete in SystemState.BeforeOnUpdate
        // (Entities-Decomp SystemState.cs:403-408) entfaellt — der PTLS-Job von vor 4 Sim-Frames kann dann HIER noch in
        // Flight sein, und die Lookups synchronisieren nicht (ComponentLookup.cs:23-41 Indexer ohne Complete;
        // SystemState.cs:456-462 AddReaderWriter completet nur beim ersten Registrieren eines Typs). Geschlossen in
        // PatchedTrafficLightSystem.OnUpdate: m_LastJobHandle.Complete() VOR diesem Aufruf (Kennzahl syncJobWait=x/y).
        // Dieser Absatz bleibt als Beweis-Kette; die Lookups hier bleiben unveraendert.
        m_CustomTrafficLightsLookup = GetComponentLookup<CustomTrafficLights>(false);
        m_TrafficLightsLookup = GetComponentLookup<Game.Net.TrafficLights>(true); // V443.14: ReadOnly
        m_SyncGroupManagerLookup = GetComponentLookup<SyncGroupManager>(false);
        m_CustomPhaseDataLookup = GetBufferLookup<CustomPhaseData>(true);
        m_SyncGroupLookup = GetBufferLookup<SyncGroup>(false); // V422.31: RW
        // V443.55: TEMP-DIAG Refresh RUECKGEBAUT

        try
        {
            // Initialize if needed
            if (!m_Initialized)
            {
                Initialize();
            }
            
            // Ensure manager entity exists (will find deserialized entity or create new one)
            if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            {
                CreateOrFindManagerEntity();
                // V445.4 (Audit M-3): Lookups refreshen — der dritte Aufrufer von CreateOrFindManagerEntity
                // tat es als einziger nicht (Initialize und EnsureGroupsLoaded refreshen seit V442.44/V426.87).
                // CreateEntity/DestroyEntity (Zombie-Heilung V442.96) sind Structural Changes; direkt darunter
                // liest m_SyncGroupLookup.HasBuffer(m_ManagerEntity). Alle fuenf, weil ApplySyncToIntersections
                // danach jeden davon benutzt.
                m_CustomTrafficLightsLookup = GetComponentLookup<CustomTrafficLights>(false);
                m_TrafficLightsLookup = GetComponentLookup<Game.Net.TrafficLights>(true);
                m_SyncGroupManagerLookup = GetComponentLookup<SyncGroupManager>(false);
                m_CustomPhaseDataLookup = GetBufferLookup<CustomPhaseData>(true);
                m_SyncGroupLookup = GetBufferLookup<SyncGroup>(false);
            }

            // Update all group timers and apply sync
            if (m_ManagerEntity != Entity.Null && m_SyncGroupLookup.HasBuffer(m_ManagerEntity))
            {
                var buffer = m_SyncGroupLookup[m_ManagerEntity];
                
                // Debug log every 300 frames (~5 seconds)
                if (m_FrameCounter % 300 == 1 && buffer.Length > 0)
                {
                    if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] UpdateSync: frame {m_FrameCounter}, {buffer.Length} groups, timer={buffer[0].m_GroupTimer}"); // V426.115: Guards gegen String-Interpolation GC-Druck
                }
                
                // V422.21: Compute TL-tick delta from simulation frames
                // GroupTimer now advances at TL-timer rate (sim/64), not display FPS
                uint currentSimFrame = m_SimulationSystem.frameIndex;
                uint simDelta = (currentSimFrame >= m_LastSimFrame)
                    ? currentSimFrame - m_LastSimFrame
                    : currentSimFrame + 1; // Wrap-around or first frame
                m_LastSimFrame = currentSimFrame;

                m_SimFrameAccumulator += simDelta;
                uint tlTicksDelta = m_SimFrameAccumulator / SIM_FRAMES_PER_TL_TICK;
                m_SimFrameAccumulator %= SIM_FRAMES_PER_TL_TICK;

                // Update timers — now in TL-ticks
                bool timerWasReset = false; // V420.97: Track if any timer was reset
                for (int i = 0; i < buffer.Length; i++)
                {
                    var group = buffer[i];
                    group.m_GroupTimer += tlTicksDelta;
                    if (group.m_GroupTimer > 1000000)
                    {
                        group.m_GroupTimer = 0;

                        // V121: Reset GoTimestamp for this group to prevent underflow
                        // Problem: timeSinceRefP1 = Timer - GoTimestamp würde bei Timer-Reset
                        // zu uint Underflow führen (z.B. 10 - 999990 = ~4 Milliarden!)
                        group.m_GoTimestamp = 0;
                        timerWasReset = true; // V420.97: Mark that reset occurred
                        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-DEBUG] V121: Timer reset for Group[{group.m_GroupId}] - GoTimestamp also reset to prevent underflow");
                    }
                    buffer[i] = group;
                }

                // V420.97: Clear timer-based dictionaries after wrap-around
                // Problem: m_ForceReleaseGraceUntil würde "ewig" aktiv bleiben (0 < 1000190 = true)
                // (V445.4: m_BlockedSinceTimer entfernt — war nie befuellt, s. Felddeklaration.)
                if (timerWasReset)
                {
                    m_ForceReleaseGraceUntil.Clear();
                    Mod.LogDebug("[GW-V420.97] Timer wrap-around: Cleared ForceReleaseGraceUntil to prevent overflow issues");
                }

                // Apply synchronization
                ApplySyncToIntersections(buffer);
            }
        }
        catch (System.Exception e)
        {
            // V445.4 (Audit M-5): Frame-Gate "1 von 300" ENTFERNT — Mod.LogError filtert seit V442.41 selbst
            // (3 gleichlautende Zeilen je 30 s + Zaehler); das Gate verschluckte 299 von 300 Fehlern und damit
            // genau die Zeile, die Support-Faelle brauchen. Volle Exception (Typ+Message+Stacktrace) statt Message.
            // Main-Thread-Kontext (Aufruf aus PatchedTrafficLightSystem.OnUpdate), kein Burst.
            Mod.LogError($"[SyncGroupSystem] UpdateSync error: {e}");
        }
    }
    
    /// <summary>
    /// Safety-Net: Stellt sicher, dass die Manager-Entity existiert und der Merge gelaufen ist.
    /// V442.44: Der primaere Rekonstruktionspfad ist jetzt Initialize() (laeuft beim ersten
    /// UpdateSync-Frame). EnsureGroupsLoaded greift nur noch als Fallback, wenn Initialize
    /// noch nicht lief (Spiel auf PAUSE geladen, kein UpdateSync vor Panel-Open).
    /// Aufrufer: UISystem.UIBindings (Panel-Open).
    /// </summary>
    public void EnsureGroupsLoaded()
    {
        // Ensure manager entity exists
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            CreateOrFindManagerEntity();
            
            if (m_ManagerEntity != Entity.Null)
            {
                // V426.87 (C-4): Lookups defensiv refreshen. CreateOrFindManagerEntity kann die Manager-
                // Entity NEU erzeugt haben (Strukturänderung → invalidiert die Member-Lookups), und
                // EnsureGroupsLoaded kann laufen, wenn UpdateSync noch nicht lief (Load/Pause, keine Ampeln).
                m_SyncGroupLookup = GetBufferLookup<SyncGroup>(false);
                m_CustomTrafficLightsLookup = GetComponentLookup<CustomTrafficLights>(false);
                m_SyncGroupManagerLookup = GetComponentLookup<SyncGroupManager>(false);

                // V426.103 (A2): NICHT-destruktive Merge statt der destruktiven ReconstructGroupsFromIntersections
                // (V445.4: die destruktive Variante ist als toter Code entfernt).
                // V442.44: Dieser Pfad ist jetzt ein FALLBACK — der primaere Merge laeuft in Initialize().
                // Greift nur, wenn Initialize noch nicht lief (Panel-Open VOR erstem UpdateSync-Frame,
                // z.B. bei Pause-Laden oder Spiel ohne Ampeln).
                MergeGroupsFromIntersections();
                
                var buffer = m_SyncGroupLookup[m_ManagerEntity];
                // V426.103 (A2): nicht-destruktiver Merge — Log-Text entsprechend (kein „Reconstructed" mehr).
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] EnsureGroupsLoaded: Buffer hat jetzt {buffer.Length} Gruppen (nach nicht-destruktivem Merge)"); // V426.115: Guards gegen String-Interpolation GC-Druck
            }
        }
    }
    
    // V445.4 (Audit N-3): ReconstructGroupsFromIntersections ENTFERNT — destruktiv (buffer.Clear), seit
    // V426.103 ohne Aufrufer (Vollgrep 2026-10-12: nur Definition + Kommentare). Ersatz ist der
    // nicht-destruktive MergeGroupsFromIntersections darunter.

    /// <summary>
    /// V426.103 (A2): NICHT-destruktive Variante der frueheren ReconstructGroupsFromIntersections (V445.4 entfernt).
    /// Ergänzt NUR Gruppen, die von Kreuzungen referenziert werden (m_SyncGroupId != 0), aber im
    /// (deserialisierten) SyncGroup-Buffer FEHLEN. Sie ruft NIE buffer.Clear()/RemoveAt:
    ///  - bereits vorhandene Gruppen bleiben unangetastet → laufende m_GroupTimer/m_GoTimestamp überleben
    ///    (kein Green-Wave-Flicker/Re-Sync beim Panel-Open, anders als bei der destruktiven Reconstruct);
    ///  - vom User angelegte, noch leere Gruppen (0 Mitglieder) gehen NICHT verloren.
    /// Korrekt gelöschte Gruppen tragen auf ihren Ex-Mitgliedern m_SyncGroupId == 0
    /// (DeleteGroup → ClearIntersectionReferencesToGroup bzw. RemoveIntersectionFromGroup rufen SetSyncGroupId(0),
    /// seit V449.0 ueber die Formel-Quelle CustomTrafficLights.ClearSyncMembership)
    /// → werden vom id-Guard übersprungen, also nicht ergänzt.  // V426.104: Methodennamen statt veralteter Zeilen-Refs
    /// Bei mehreren Mitgliedern derselben Id: deterministischer Tiebreak (niedrigster Entity.Index gewinnt),
    /// damit dieselbe Save jedes Mal identisch rekonstruiert (statt query-/chunk-reihenfolge-abhängig).
    /// m_NextGroupId wird NIE gesenkt (Id-Reuse vermeiden).
    /// </summary>
    private void MergeGroupsFromIntersections()
    {
        if (m_ManagerEntity == Entity.Null) return;

        var buffer = m_SyncGroupLookup[m_ManagerEntity];

        // Bereits vorhandene Gruppen-Ids erfassen — diese NIE überschreiben/löschen.
        var existing = new HashSet<uint>();
        uint maxGroupId = 0;
        for (int i = 0; i < buffer.Length; i++)
        {
            uint id = buffer[i].m_GroupId;
            existing.Add(id);
            if (id > maxGroupId) maxGroupId = id;
        }

        // Pro FEHLENDER Id den deterministischen Gewinner (niedrigster Entity.Index) ermitteln.
        var winnerEntity = new Dictionary<uint, Entity>();
        var winnerCtl = new Dictionary<uint, CustomTrafficLights>();
        var divergent = new HashSet<uint>();

        // V229: gecachte Query gegen Memory-Leak.
        int syncedIntersections = 0; // V442.44: Kreuzungen mit m_SyncGroupId > 0 (Diagnose)
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        NativeArray<Entity> entities = default;
        try
        {
            entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
            foreach (var entity in entities)
            {
                var ctl = m_CustomTrafficLightsLookup[entity];
                uint id = ctl.m_SyncGroupId;
                if (id == 0) continue;                       // nicht in einer Gruppe (inkl. gelöschte → id 0)
                syncedIntersections++;                        // V442.44: zaehlen
                if (id > maxGroupId) maxGroupId = id;
                if (existing.Contains(id)) continue;          // vorhandene Buffer-Gruppe NICHT anfassen

                if (!winnerEntity.TryGetValue(id, out var curWinner))
                {
                    winnerEntity[id] = entity;
                    winnerCtl[id] = ctl;
                }
                else
                {
                    // Divergenz-Erkennung (Normalfall: identische Defs via PropagateGroupSettingsToIntersections).
                    var w = winnerCtl[id];
                    bool same = w.m_SyncGroupName.Equals(ctl.m_SyncGroupName)
                        && w.m_SyncGroupBaseCycle == ctl.m_SyncGroupBaseCycle
                        && w.m_SyncGroupAlwaysActive == ctl.m_SyncGroupAlwaysActive
                        && w.m_SyncGroupTW1Start == ctl.m_SyncGroupTW1Start && w.m_SyncGroupTW1End == ctl.m_SyncGroupTW1End
                        && w.m_SyncGroupTW2Start == ctl.m_SyncGroupTW2Start && w.m_SyncGroupTW2End == ctl.m_SyncGroupTW2End
                        && w.m_SyncGroupTW3Start == ctl.m_SyncGroupTW3Start && w.m_SyncGroupTW3End == ctl.m_SyncGroupTW3End;
                    if (!same) divergent.Add(id);
                    // Niedrigster Entity.Index gewinnt (deterministisch).
                    if (entity.Index < curWinner.Index ||
                        (entity.Index == curWinner.Index && entity.Version < curWinner.Version))
                    {
                        winnerEntity[id] = entity;
                        winnerCtl[id] = ctl;
                    }
                }
            }
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }

        // Fehlende Gruppen aus dem jeweiligen Gewinner ergänzen — Feld-Kopie aus den eingebetteten
        // CTL-Gruppendaten (SyncGroup-Ctor + TimeWindows), nur additiv.  // V445.4: Verweis auf die entfernte Reconstruct-Methode ersetzt
        foreach (var kv in winnerEntity)
        {
            uint id = kv.Key;
            var ctl = winnerCtl[id];
            var group = new SyncGroup(
                id,
                ctl.m_SyncGroupName.ToString(),
                ctl.m_SyncGroupBaseCycle
            );
            group.m_AlwaysActive = ctl.m_SyncGroupAlwaysActive;
            group.m_TimeWindow1Start = ctl.m_SyncGroupTW1Start;
            group.m_TimeWindow1End = ctl.m_SyncGroupTW1End;
            group.m_TimeWindow2Start = ctl.m_SyncGroupTW2Start;
            group.m_TimeWindow2End = ctl.m_SyncGroupTW2End;
            group.m_TimeWindow3Start = ctl.m_SyncGroupTW3Start;
            group.m_TimeWindow3End = ctl.m_SyncGroupTW3End;
            buffer.Add(group);

            if (divergent.Contains(id))
            {
                Mod.LogInfo($"[SyncGroupSystem] MergeGroups: divergierende Def-Kopien für Gruppe ID={id} — deterministischer Gewinner Entity.Index={kv.Value.Index} ('{group.GetName()}').");
            }
            else
            {
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] MergeGroups: Gruppe ID={id} ('{group.GetName()}') aus Kreuzungsdaten ergänzt."); // V426.115: Guards gegen String-Interpolation GC-Druck
            }
        }

        // NextGroupId nie senken (Id-Reuse vermeiden); nur anheben, falls eine höhere Id existiert.
        var manager = m_SyncGroupManagerLookup[m_ManagerEntity];
        uint candidate = maxGroupId + 1;
        if (candidate > manager.m_NextGroupId)
        {
            manager.m_NextGroupId = candidate;
            m_SyncGroupManagerLookup[m_ManagerEntity] = manager;
        }

        // V442.44: INFO statt DEBUG — Kreuzungs-Inventar sagt ob Kreuzungs-Seite korrekt persistiert wurde.
        // reconstructed = Gruppen die fehlten und aus Kreuzungsdaten ergaenzt wurden.
        Mod.LogInfo($"[SyncGroupSystem] MergeGroups complete: {syncedIntersections} synced intersection(s), {winnerEntity.Count} group(s) reconstructed, {buffer.Length} total, NextGroupId={manager.m_NextGroupId}");
    }

    // V445.6 (Qualitaets-Pass, toter Code): UpdateAllGroupBaseCycles ENTFERNT — "Called after loading" stand im
    // Kommentar, ein Aufrufer existierte nicht (Skript find_dead_members + Grep "UpdateAllGroupBaseCycles(" =
    // nur Definition). UpdateGroupBaseCycle (Einzelgruppe) bleibt: vier Aufrufer in UISystem.UIBindings.

    protected override void OnUpdate()
    {
        // V422.30: OnUpdate is intentionally empty.
        // UpdateSync() is called from PatchedTrafficLightSystem.OnUpdate() to ensure
        // correct execution order: sync writes m_AvoidSignalGroup BEFORE the traffic
        // light job reads it. This prevents the write-after-write hazard that occurred
        // when UpdateSync ran from UISystem (different SystemGroup, wrong timing).
    }

    /// <summary>
    /// Applies synchronization to all intersections in sync groups.
    /// 
    /// GREEN WAVE SYNC STRATEGY:
    /// Instead of controlling every phase, we only control WHEN Phase 1 starts.
    /// 
    /// For each intersection:
    /// 1. Let phases run normally through their min/max durations
    /// 2. When the intersection would naturally switch to Phase 1:
    ///    - Check if it's the right time (based on GroupTimer + Offset)
    ///    - If YES: Allow Phase 1 to start
    ///    - If NO: Extend the current phase (or repeat a non-Phase-1 phase) to wait
    /// 
    /// This way:
    /// - Short-cycle intersections wait by repeating phases
    /// - Long-cycle intersections run normally
    /// - All intersections START Phase 1 at synchronized times
    /// </summary>
    private void ApplySyncToIntersections(DynamicBuffer<SyncGroup> groups)
    {
        if (groups.Length == 0) return;

        // V216: SAFE try-finally pattern (like UIBIndings)
        // Variable MUSS vor try deklariert werden!
        NativeArray<Entity> entities = default;
        try
        {
        entities = GetOrCreateSyncedIntersectionsQuery().ToEntityArray(Allocator.Temp); // V445.4 (M-2): mit Exclude Deleted/Destroyed/Temp

        // V118: Periodic cleanup of orphaned dictionary entries
        // V443.43: m_FrameCounter statt m_GroupTimer (V422.21: Timer in TL-Ticks, nicht Frames —
        // alte Bedingung `% 600` traf ~16 Aufrufe am Stueck alle ~640 s statt 1x alle ~10 s).
        // m_FrameCounter zaehlt UpdateSync-Aufrufe (PTLS-Intervall 4 = alle 4 Sim-Frames).
        // 150 Aufrufe × 4 Sim-Frames = 600 Sim-Frames ≈ 10 s bei 1x Speed.
        if (m_FrameCounter % 150 == 0)
        {
            CleanupOrphanedDictionaryEntries(entities);
        }
        
        // V443.56 (H2): Gruppen-Index bauen — EIN Pass ueber allEntities, danach nutzen ALLE
        // Helfer-Methoden den Index statt eigene O(E)-Scans. Eliminiert O(G×E) → O(G×M).
        BuildGroupMembersIndex(entities);

        // === GW DEBUG LOGGING (throttled, only with debug setting) ===
        uint frameForLog = groups.Length > 0 ? groups[0].m_GroupTimer : 0;
        bool shouldLogDetailed = Mod.IsDebugLoggingEnabled && (frameForLog % 300 == 0);  // V422.23: Throttle — every 300 ticks statt every tick
        // V420.95: Only log summary if debug logging is enabled
        bool shouldLogSummary = Mod.IsDebugLoggingEnabled && (frameForLog % 300 == 0);
        
        int syncedCount = 0;
        int skippedNoGroup = 0;  // Misconfigurations: sync enabled but no group, or orphaned
        int skippedNoPhases = 0;
        int skippedTimeWindow = 0;
        int phasesForced = 0;
        int phasesHeld = 0;
        int phasesReleased = 0;
        int standaloneCount = 0;  // Normal standalone intersections (not in any group)
        
        // Get current game time for logging
        int currentGameHour = GetCurrentGameHour();
        
        if (shouldLogSummary)
        {
            // V442.41: Marker + Kennzahlen in EINER Zeile (ein reiner Marker ohne Zahlen waere fuer den
            // Wiederholungs-Filter in Mod.LogDebug gleichlautend und wuerde zusammengefasst).
            Mod.LogDebug($"[GW-DEBUG] ========== SYNC CYCLE START ========== GameHour={currentGameHour}, Groups={groups.Length}, Entities={entities.Length}");
            for (int g = 0; g < groups.Length; g++)
            {
                var grp = groups[g];
                bool isActive = grp.IsActiveAtHour(currentGameHour);
                Mod.LogDebug($"[GW-DEBUG] Group[{grp.m_GroupId}] '{grp.GetName()}': Timer={grp.m_GroupTimer}, BaseCycle={grp.m_BaseCycleDuration}, AlwaysActive={grp.m_AlwaysActive}, ActiveNow={isActive}");
                if (!grp.m_AlwaysActive)
                {
                    Mod.LogDebug($"[GW-DEBUG]   TimeWindows: W1={grp.m_TimeWindow1Start}-{grp.m_TimeWindow1End}, W2={grp.m_TimeWindow2Start}-{grp.m_TimeWindow2End}, W3={grp.m_TimeWindow3Start}-{grp.m_TimeWindow3End}");
                }
            }
        }
        
        // V422.23: Process pending re-syncs BEFORE reference update
        if (m_PendingResyncGroups.Count > 0)
        {
            foreach (uint resyncGroupId in m_PendingResyncGroups)
            {
                // V443.56 (H2): Gruppen-Index statt allEntities — O(M) statt O(E)
                var resyncMembers = GetGroupMembers(resyncGroupId);
                for (int i = 0; i < resyncMembers.Count; i++)
                {
                    var entity = resyncMembers[i];
                    if (m_SyncStates.ContainsKey(entity))
                    {
                        m_SyncStates[entity] = SyncState.BARRIER;
                    }
                    // V422.31: Clear safety timers to prevent premature force-release after resync
                    m_ForceReleaseGraceUntil.Remove(entity);
                }
                SetGroupGoTimestamp(resyncGroupId, 0);
                Mod.LogDebug($"[SyncGroupSystem] V422.23: Group[{resyncGroupId}] forced to BARRIER (user changed settings)"); // V442.41: DEBUG (Mechanik-Spur je User-Aenderung)
            }
            m_PendingResyncGroups.Clear();
        }

        // V211: PRE-PASS - Update group references based on LOWEST OFFSET
        // This ensures the entity with offset=0 (or lowest offset) is always the reference
        // Previously, reference was "first entity encountered" which was arbitrary
        UpdateGroupReferencesBasedOnOffset(groups); // V443.56 (H2): nutzt Index statt entities

        // V420.94: Pre-compute group states for O(1) lookups
        // V442.45: currentGameHour fuer Zeitfenster-Filter (inaktive Gruppen ausschliessen)
        PreComputeGroupStates(entities, groups, currentGameHour);

        // V443.53 (Option D): Bucket-Sync — Non-REFs in Bucket (REF+1)%16 setzen.
        // NACH UpdateGroupReferences + PreCompute (m_GroupReferences muss befuellt sein),
        // VOR der Entity-Schleife. V445.4 (M-1): Die Moves sind ECB-deferred (EndFrameBarrier) —
        // kein Structural Change und kein Lookup-Refresh mehr in diesem Frame; der PreCompute-Cache
        // bleibt gueltig (Bucket-Wechsel aendert nur UpdateFrame, nicht CTL/TL/Phase-Daten).
        if (m_BucketSyncDirty || m_FrameCounter % 150 == 1) // Fallback versetzt zum Cleanup (%150==0)
        {
            EnforceBucketInvariant(groups, currentGameHour); // V443.56 (H2); V445.7: Stunde durchgereicht (s. dort)
            m_BucketSyncDirty = false;
        }

        // V426.91 (C-9): LIVE Cycle-Warnungen leeren, damit behobene Mismatches (User gleicht
        // Phasen-Durations an) verschwinden statt bis zum Spielneustart stehen zu bleiben. HashSets
        // werden GELEERT statt verworfen (Wiederverwendung → keine GC-Allokation pro Zyklus).
        // WICHTIG: m_GroupWarnings (Phase-Count, warn-once) bleibt BEWUSST unberührt.
        // V443.41 (A-4 Perf): NICHT mehr in jedem Sync-Zyklus, sondern nur bei gesetztem Dirty-Flag
        // (event-getrieben, s. Feld-Kommentar m_CycleWarningsDirty) — plus zwei Netze darunter.
        if (entities.Length != m_LastCycleWarningsEntityCount)
        {
            // Abriss/Neubau einer CustomTrafficLights-Entity hat keinen Event-Pfad (Netz 1)
            m_LastCycleWarningsEntityCount = entities.Length;
            m_CycleWarningsDirty = true;
        }
        if (m_FrameCounter % CYCLE_WARNINGS_FALLBACK_INTERVAL == 0)
        {
            m_CycleWarningsDirty = true; // Defense-in-Depth-Takt (Netz 2, s. Feld-Kommentar)
        }
        if (m_CycleWarningsDirty)
        {
            foreach (var kvp in m_CycleWarnings)
                kvp.Value.Clear();

            // V426.91 (C-9, Red-Team-Fix): Cycle-Warnungen für ALLE Gruppen neu berechnen — bewusst
            // ZEITFENSTER-UNABHÄNGIG (siehe ComputeCycleWarnings). Muss NACH dem Value-Clear laufen.
            // Früher wurde die Warnung inline im Entity-Loop UNTERHALB des Time-Window-`continue`
            // hinzugefügt → bei gerade inaktiver Gruppe (!AlwaysActive, außerhalb Fenster) wurde der
            // Banner fälschlich versteckt, obwohl der Mismatch eine statische, dauerhafte
            // Fehlkonfiguration ist. Dieser separate NUR-LESENDE Pass entkoppelt Warnung von Sync.
            // m_GroupDataCache ist frisch (PreComputeGroupStates lief direkt zuvor in diesem Aufruf).
            ComputeCycleWarnings(groups);
            m_CycleWarningsDirty = false; // NACH dem Compute: wirft er (UpdateSync-catch), bleibt Dirty => Retry
        }

        // V442.46: Doppel-Resync-Guard leeren — pro Frame wird jede Gruppe hoechstens einmal
        // via TriggerGroupResync zurueckgesetzt (verhindert Grace-Loeschung bei Multi-Timeout).
        m_GroupsResyncedThisFrame.Clear();

        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];

            // V119.5: Wrap entire entity processing in try-catch
            // A single bad entity should not crash the entire sync system
            try
            {
            
            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;
            
            var ctl = m_CustomTrafficLightsLookup[entity];
            
            // Skip if not using synced cycle or no group assigned
            // These are NOT errors - they're intersections that were edited but not added to sync groups
            if (!ctl.IsGreenWaveMember()) // V447.0 (O-1): Formel-Quelle (ctl ist eine lokale Kopie, kein ref)
            {
                // V118: CRITICAL - Clear any leftover avoid signal!
                // If entity was removed from sync group or sync disabled, 
                // we MUST clear avoidPhase or traffic will be stuck!
                if (ctl.m_AvoidSignalGroup != 0 || ctl.m_ManualSignalGroup != 0)
                {
                    ctl.m_AvoidSignalGroup = 0;
                    ctl.SetManualSignalGroup(0);
                    m_CustomTrafficLightsLookup[entity] = ctl;
                    if (shouldLogDetailed)
                    {
                        Mod.LogDebug($"[GW-DEBUG] V118: Cleared leftover overrides for Entity[{entity.Index}] (not in sync group)");
                    }
                }
                
                // Only count as "skipped" if UseSyncedCycle is true but no group (actual misconfiguration)
                // Entities with UseSyncedCycle=false are just standalone intersections, not problems
                if (ctl.m_UseSyncedCycle && ctl.m_SyncGroupId == 0)
                {
                    skippedNoGroup++; // This is a real problem - sync enabled but no group
                }
                else
                {
                    standaloneCount++; // Normal - just not part of any sync group
                }
                continue;
            }
            
            // Find the group
            SyncGroup? foundGroup = null;
            for (int g = 0; g < groups.Length; g++)
            {
                if (groups[g].m_GroupId == ctl.m_SyncGroupId)
                {
                    foundGroup = groups[g];
                    break;
                }
            }
            
            if (!foundGroup.HasValue)
            {
                // V118: Intersection has a group ID but group doesn't exist - orphaned!
                // Clear any leftover avoid signal to prevent stuck traffic!
                if (ctl.m_AvoidSignalGroup != 0 || ctl.m_ManualSignalGroup != 0)
                {
                    ctl.m_AvoidSignalGroup = 0;
                    ctl.SetManualSignalGroup(0);
                    m_CustomTrafficLightsLookup[entity] = ctl;
                    // V442.44: INFO statt DEBUG — nach dem Merge-in-Initialize-Fix sollten
                    // Orphans nicht mehr auftreten. Wenn doch, ist das ein Warnsignal.
                    Mod.LogInfo($"[SyncGroupSystem] V118: Cleared overrides for ORPHAN Entity[{entity.Index}] (group {ctl.m_SyncGroupId} not found in buffer)");
                }
                skippedNoGroup++;
                continue;
            }
            
            var group = foundGroup.Value;
            
            // === CHECK TIME WINDOWS ===
            if (!group.IsActiveAtHour(currentGameHour))
            {
                if (ctl.m_ManualSignalGroup != 0 || ctl.m_AvoidSignalGroup != 0)
                {
                    ctl.SetManualSignalGroup(0);
                    ctl.m_AvoidSignalGroup = 0;
                    m_CustomTrafficLightsLookup[entity] = ctl;
                    if (shouldLogDetailed)
                    {
                        Mod.LogDebug($"[GW-DEBUG] Entity[{entity.Index}]: Cleared overrides (group inactive at hour {currentGameHour})");
                    }
                }
                skippedTimeWindow++;
                continue;
            }
            
            // Get phase buffer
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
            {
                // V426.86 (C-2): stale avoid clearen — eine Kreuzung ohne Phasen-Buffer kann nicht
                // syncen; ein alter avoid würde sonst permanent P1 blockieren (vgl. V118-Pattern).
                if (ctl.m_AvoidSignalGroup != 0 || ctl.m_ManualSignalGroup != 0)
                {
                    ctl.m_AvoidSignalGroup = 0;
                    ctl.SetManualSignalGroup(0);
                    m_CustomTrafficLightsLookup[entity] = ctl;
                }
                skippedNoPhases++;
                continue;
            }
            
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            
            if (phaseBuffer.Length == 0)
            {
                // V426.86 (C-2): stale avoid clearen (leerer Phasen-Buffer → kann nicht syncen)
                if (ctl.m_AvoidSignalGroup != 0 || ctl.m_ManualSignalGroup != 0)
                {
                    ctl.m_AvoidSignalGroup = 0;
                    ctl.SetManualSignalGroup(0);
                    m_CustomTrafficLightsLookup[entity] = ctl;
                }
                skippedNoPhases++;
                continue;
            }
            
            // === V119: EDGE CASE PROTECTION ===
            // Protect against configurations that could cause issues
            
            // V119.1: Skip 1-phase intersections - they can't sync properly
            // (phaseBeforeSync would equal syncPhase, causing logic conflicts)
            if (phaseBuffer.Length < 2)
            {
                if (shouldLogDetailed)
                {
                    Mod.LogDebug($"[GW-DEBUG] V119: Entity[{entity.Index}] has only {phaseBuffer.Length} phase(s) - skipping sync (minimum 2 required)");
                }
                // V426.86 (C-2): stale avoid clearen — 1-Phasen-Kreuzung kann nicht syncen; ohne dies
                // blockiert ein alter avoid=1 permanent P1.
                if (ctl.m_AvoidSignalGroup != 0 || ctl.m_ManualSignalGroup != 0)
                {
                    ctl.m_AvoidSignalGroup = 0;
                    ctl.SetManualSignalGroup(0);
                    m_CustomTrafficLightsLookup[entity] = ctl;
                }
                skippedNoPhases++;
                continue;
            }
            
            // V119.2: Validate offset doesn't exceed reasonable bounds
            // Max offset should be less than the longest cycle in the group
            ushort entityOffset = ctl.m_CycleOffsetSeconds;
            
            // Get the longest cycle duration in this group (for sync period)
            // V426.106 (Sprint-7 B-1): Cache-Read statt O(E)-Recompute pro Entity (war O(E²)/Tick).
            // m_GroupDataCache wurde am Anfang DESSELBEN ApplySyncToIntersections-Aufrufs in
            // PreComputeGroupStates PASS 1 (V445.4: Zeilen-Ref entfernt) via DEMSELBEN GetMaxCycleDurationInGroup befüllt; die Inputs
            // (m_SyncGroupId/m_UseSyncedCycle/Phasen-Durations) sind innerhalb eines Ticks eingefroren →
            // Cache == Recompute (verhaltensidentisch; Safety-Scan: kein Write dieser Felder im Sync-Pfad).
            // TryGetValue + Recompute-Fallback (provably unreachable, rein defensiv) + UNVERÄNDERTER ==0→600.
            uint maxCycleDuration = m_GroupDataCache.TryGetValue(group.m_GroupId, out var gdB1)
                ? gdB1.maxCycleDuration
                : GetMaxCycleDurationInGroup(group.m_GroupId); // V443.56 (H2)
            if (maxCycleDuration == 0)
                maxCycleDuration = 600; // Fallback: ~10 seconds
            
            // V263 FIX: Duration values are already in consistent units (timer-ticks = game-seconds)
            // The slider shows "30s" and stores 30 - the timer increments ~1x per game-second.
            // NO /60 conversion needed! Previously this was dividing by 60, causing:
            //   maxCycleDuration=469 / 60 = 7
            //   offset 35 % 7 = 0 (WRONG!)
            // Now: offset 35 < 469, no modulo needed (CORRECT!)
            if (entityOffset > 0 && maxCycleDuration > 0 && entityOffset >= maxCycleDuration)
            {
                // V120: Modulo-Reduktion - großer Offset wird auf äquivalenten kleineren Wert reduziert
                // Beispiel: 500s Offset bei 469s Zykluszeit → 500 mod 469 = 31s
                ushort originalOffset = entityOffset;
                entityOffset = (ushort)(entityOffset % maxCycleDuration);
                
                // Einmalige Info-Nachricht pro Session (nicht jeden Frame!)
                if (shouldLogDetailed)
                {
                    Mod.LogDebug($"[GW-INFO] V263: Entity[{entity.Index}] offset optimized: " +
                        $"{originalOffset}s → {entityOffset}s (modulo {maxCycleDuration}s cycle). " +
                        $"Green Wave effect identical, but no unnecessary waiting!");
                }
            }
            
            // Get sync phase index (the phase we want to synchronize — always Phase 1)
            // V443.13: GetEffectiveSyncPhase gibt hardcoded 1 zurueck (m_SyncPhaseIndex war
            // die Ursache des GW-Deadlocks — verfolgte Phasen-INHALT statt POSITION; nach
            // Swap/Delete zeigte er auf die falsche Phase, andere Kreuzungen warteten ewig).
            // Der alte V426.83-Clamp ist damit obsolet, die Funktion bleibt als Single Source.
            
            // Calculate own cycle duration — V443.52 (C1): GW-Festzeit-Formel statt (Min+Max)/2
            uint ownCycleDuration = 0;
            for (int p = 0; p < phaseBuffer.Length; p++)
            {
                ownCycleDuration += GwPhaseTicks(phaseBuffer[p]);
            }
            
            if (ownCycleDuration == 0)
                continue;
            
            // === CYCLE LENGTH DRIFT WARNING ===
            // V420.92: Warn ALWAYS, not just in debug mode!
            // Users need to see this warning to fix their configuration.
            if (maxCycleDuration > 0)
            {
                float cycleDiff = (float)System.Math.Abs((int)ownCycleDuration - (int)maxCycleDuration) / maxCycleDuration;
                if (cycleDiff > 0.25f) // V443.54: 10%→25% — verschiedene Phasenlaengen sind ein GW-Feature (laengere P1 nach REF fuer Nachlauf)
                {
                    // V420.92: Use LogWarn instead of LogDebug, and only warn once per entity
                    if (!m_CycleDiffWarningsIssued.Contains(entity))
                    {
                        m_CycleDiffWarningsIssued.Add(entity);
                        // V422.25c: LogInfo statt LogWarn (informationell, kein Stack Trace nötig)
                        Mod.LogInfo($"[GW-V420.92] Entity[{entity.Index}] Group[{group.m_GroupId}]: " +
                            $"Cycle length {ownCycleDuration} differs from group max {maxCycleDuration} by {cycleDiff:P0}! " +
                            $"For optimal sync, match cycle lengths within 25%."); // V443.54: 10→25%
                    }

                    // V426.91 (C-9, Red-Team-Fix): Die UI-Warnung (m_CycleWarnings) wird NICHT mehr
                    // hier hinzugefügt, sondern im separaten ComputeCycleWarnings-Pass — zeitfenster-
                    // UNABHÄNGIG. Sonst blieb der Banner bei einer gerade inaktiven Gruppe
                    // (!AlwaysActive, außerhalb Fenster) versteckt, obwohl der Mismatch real & dauerhaft
                    // ist (der Time-Window-`continue` weiter oben überspringt diesen Pfad komplett).
                    // Dieser Log-Pfad bleibt erhalten (nur aktive Mismatches, warn-once per Entity).
                }
            }
            
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseBuffer.Length); // V426.83: zentraler Clamp
            int phaseCount = phaseBuffer.Length;
            
            // Get current phase
            byte currentPhase = 1;
            if (m_TrafficLightsLookup.HasComponent(entity))
            {
                var trafficLights = m_TrafficLightsLookup[entity];
                currentPhase = trafficLights.m_CurrentSignalGroup;
                // V443.55: TEMP-DIAG RUECKGEBAUT — ECT-Gelb bei GW bewiesen (SafeStop 594x im Log,
                // Heisenbug widerlegt durch Opus-Analyse). shouldLogDetailed-Zeilen reichen.
            }

            // V119.3: Validate currentPhase is within bounds
            if (currentPhase == 0 || currentPhase > phaseCount)
            {
                if (shouldLogDetailed)
                {
                    Mod.LogDebug($"[GW-WARNING] V119: Entity[{entity.Index}] has invalid currentPhase={currentPhase} (phaseCount={phaseCount}) - resetting to P1");
                }
                currentPhase = 1;
            }
            
            // === V91 COORDINATED SYNC ===
            //
            // State Machine:
            // - SYNCED: Running freely, no interventions needed
            // - UNSYNCED: Needs initial sync
            //   - Reference: Wait in current phase until others are READY
            //   - Others: Rush to P1 by skipping phases
            // - READY_FOR_SYNC: At last phase before P1, waiting for GO
            //
            // Self-Healing: If cycle duration changes, trigger re-sync
            
            // Initialize state if not tracked yet - start with BARRIER!
            if (!m_SyncStates.ContainsKey(entity))
            {
                m_SyncStates[entity] = SyncState.BARRIER;
            }
            
            SyncState currentState = m_SyncStates[entity];
            
            // === SELF-HEALING: Detect cycle duration changes ===
            uint lastKnownCycle = 0;
            m_LastCycleDurations.TryGetValue(entity, out lastKnownCycle);
            
            if (lastKnownCycle != 0 && lastKnownCycle != ownCycleDuration)
            {
                // V443.41: Zyklusaenderung an der QUELLE erkannt — unabhaengig vom Sync-State (unten wird
                // TriggerGroupResync nur bei SYNCED gerufen). Deckt jeden Duration-Schreiber, der durch diese
                // Schleife laeuft: UI-Slider, Paste, Sim-seitiges GW-Healing (CustomStateMachine restauriert
                // Min/Max eines Legacy-Hybrid-Saves), Migration.
                m_CycleWarningsDirty = true;

                // Cycle duration changed! Trigger re-sync for entire group
                if (currentState == SyncState.SYNCED)
                {
                    TriggerGroupResync(group.m_GroupId);
                    if (shouldLogDetailed)
                    {
                        Mod.LogDebug($"[GW-DEBUG] >>> RESYNC TRIGGERED: Entity[{entity.Index}] cycle changed {lastKnownCycle} -> {ownCycleDuration}");
                    }
                }
                currentState = SyncState.BARRIER; // Go back to BARRIER, not UNSYNCED!
                m_SyncStates[entity] = currentState;
            }
            m_LastCycleDurations[entity] = ownCycleDuration;
            
            // === DETERMINE REFERENCE ===
            // V211: Reference is now set by Pre-Pass based on LOWEST OFFSET
            // Here we just check if this entity is the reference
            bool isReference = false;
            
            if (m_GroupReferences.ContainsKey(group.m_GroupId))
            {
                Entity storedRef = m_GroupReferences[group.m_GroupId];
                
                if (storedRef == entity)
                {
                    isReference = true;
                }
                else if (!EntityManager.Exists(storedRef) || 
                         !m_CustomTrafficLightsLookup.HasComponent(storedRef))
                {
                    // V119.4: Stored reference no longer valid - fallback to this entity
                    // (Shouldn't happen often since Pre-Pass updates references each frame)
                    m_GroupReferences[group.m_GroupId] = entity;
                    isReference = true;
                    if (shouldLogDetailed)
                    {
                        Mod.LogDebug($"[GW-DEBUG] V119: Group[{group.m_GroupId}] reference was invalid - Entity[{entity.Index}] is now REF (fallback)");
                    }
                }
            }
            else
            {
                // No reference yet (Pre-Pass didn't find any valid entity?) - use this one
                m_GroupReferences[group.m_GroupId] = entity;
                isReference = true;
            }
            
            // Calculate which phase comes before syncPhase
            // V119: phaseCount >= 2 is guaranteed by V119.1 check above
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
            bool isAtPhaseBeforeSync = (currentPhase == phaseBeforeSync);
            bool isInSyncPhase = (currentPhase == syncPhase);
            
            // Calculate next phase (for rushing)
            // V119: Safe modulo since phaseCount >= 2
            byte nextPhase = (byte)((currentPhase % phaseCount) + 1);
            
            string decisionReason = "";
            byte avoidPhase = 0;
            // V426.82: copyRefPhase entfernt — Direct-Phase-Copy (V422.24b) ausgebaut, siehe Kommentar vor APPLY AVOID

            // === V91 CONTINUOUS COORDINATED SYNC ===
            //
            // Key insight: Don't just sync ONCE, sync EVERY cycle!
            // This compensates for slight cycle length differences.
            //
            // Even in SYNCED state, we still coordinate at the phase before P1.
            // This keeps intersections aligned even if they drift slightly.
            //
            // BARRIER Phase: Block P1 for everyone until all are out of P1!
            // This "aligns" all intersections before the real sync begins.
            
            // === STATE MACHINE ===
            
            if (currentState == SyncState.BARRIER)
            {
                // === BARRIER: Block P1 until all are aligned ===
                // This is the "Einnorden" phase - get everyone out of P1 first!

                // V420.96: Check grace period after FORCE RELEASE
                bool inGracePeriod = false;
                if (m_ForceReleaseGraceUntil.TryGetValue(entity, out uint graceUntil))
                {
                    if (group.m_GroupTimer < graceUntil)
                    {
                        // Still in grace period - don't block!
                        inGracePeriod = true;
                        avoidPhase = 0;
                        decisionReason = "BARRIER_GRACE_PERIOD";
                    }
                    else
                    {
                        // Grace period expired - remove tracking
                        m_ForceReleaseGraceUntil.Remove(entity);
                    }
                }

                if (!inGracePeriod)
                {
                    avoidPhase = syncPhase; // Block P1 for everyone!
                }

                if (inGracePeriod)
                {
                    // V420.96: In grace period after FORCE RELEASE - let entity move freely
                    // decisionReason already set to "BARRIER_GRACE_PERIOD"
                    phasesReleased++;

                    // Clear grace when entering P1 (mission accomplished!)
                    if (isInSyncPhase)
                    {
                        m_ForceReleaseGraceUntil.Remove(entity);
                    }
                }
                else if (isInSyncPhase)
                {
                    // Still in P1 - let it finish, then we'll be blocked from re-entering
                    decisionReason = "BARRIER_EXITING_P1";
                    phasesHeld++;
                }
                else
                {
                    // Not in P1 - check if ALL in group are out of P1
                    bool allOutOfP1 = AreAllOutOfSyncPhase(group.m_GroupId, syncPhase);

                    if (allOutOfP1)
                    {
                        // Everyone is out of P1! Transition to UNSYNCED to begin real sync
                        m_SyncStates[entity] = SyncState.UNSYNCED;
                        decisionReason = "BARRIER_COMPLETE";

                        // V443.51 (D2): BARRIER COMPLETE ungedrosselt (1x je Ereignis)
                        if (Mod.IsDebugLoggingEnabled)
                        {
                            Mod.LogDebug($"[GW-SYNC] >>> BARRIER COMPLETE: Entity[{entity.Index}] Group[{group.m_GroupId}] - all aligned, starting sync! GT={group.m_GroupTimer}");
                        }
                    }
                    else
                    {
                        // Still waiting for others to exit P1
                        decisionReason = "BARRIER_WAITING";
                    }
                    phasesReleased++;
                }
            }
            else if (currentState == SyncState.SYNCED)
            {
                // === SYNCED: Still coordinate at phase before P1! ===
                // This is the key to handling slight cycle differences!
                
                if (isInSyncPhase)
                {
                    // In P1 - V114: Control P1 EXIT as well as entry!
                    // Non-REF entities should NOT leave P1 before REF does!
                    if (!isReference)
                    {
                        // V114: Check if REF is still in P1
                        bool refStillInP1 = IsReferenceInSyncPhase(group.m_GroupId);
                        
                        if (refStillInP1)
                        {
                            // REF is still in P1 - block our exit!
                            // avoid = phase after sync (P2 for syncPhase=P1)
                            byte phaseAfterSync = (byte)(syncPhase == phaseCount ? 1 : syncPhase + 1);
                            avoidPhase = phaseAfterSync;
                            decisionReason = "SYNCED_IN_P1_WAIT_REF_EXIT";
                            phasesHeld++;
                        }
                        else
                        {
                            // V420.92 FIX: REF left P1 before us - but that's NORMAL
                            // if we have a longer P1 duration than REF!
                            //
                            // OLD BUG (V242): Assumed "REF left before us" = out of sync
                            // NEW FIX: Check if we're within our normal P1 duration
                            //
                            // Only RESYNC if we've been in P1 for way too long (stuck)

                            // Get our P1 MaxDuration (in TL-Ticks, same unit as m_Timer)
                            int syncPhaseIndex = syncPhase - 1;
                            uint ourP1MaxDuration = 0;
                            if (syncPhaseIndex >= 0 && syncPhaseIndex < phaseBuffer.Length)
                            {
                                ourP1MaxDuration = (uint)phaseBuffer[syncPhaseIndex].m_MaximumDuration;
                            }

                            // V420.92: How long have we been in this phase?
                            // Note: ctl.m_Timer is in TL-Ticks (~1/sec, 1 Tick = 64 Sim-Frames, V442.81)
                            uint timeInPhase = ctl.m_Timer;

                            // Allow 150% of MaxDuration before considering it "stuck"
                            // This tolerates REF having shorter P1 than us
                            uint stuckThreshold = ourP1MaxDuration + (ourP1MaxDuration / 2);
                            if (stuckThreshold < 30) stuckThreshold = 30; // Minimum 30 TL-Ticks ≈ 32 Sekunden (V442.81)

                            if (timeInPhase <= stuckThreshold)
                            {
                                // V420.92: Normal case - REF left early, we're still in our P1
                                // This is expected when REF has shorter P1 than us!
                                avoidPhase = 0; // Allow normal exit when our P1 ends
                                decisionReason = "SYNCED_IN_P1_REF_LEFT_OK";
                                phasesReleased++;
                            }
                            else
                            {
                                // V420.92: Abnormal - we've been in P1 WAY too long!
                                // This indicates a real sync problem, trigger RESYNC
                                m_SyncStates[entity] = SyncState.BARRIER;
                                avoidPhase = syncPhase; // Block P1 re-entry after we exit
                                decisionReason = "SYNCED_IN_P1_STUCK_RESYNC";
                                phasesReleased++;

                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V420.92] Entity[{entity.Index}] stuck in P1 for {timeInPhase} TL-ticks " +
                                    $"(threshold: {stuckThreshold}, P1 max: {ourP1MaxDuration}) - triggering RESYNC!");
                            }
                        }
                    }
                    else
                    {
                        // Reference in P1 - THIS is when we set GoTimestamp!
                        // V107: Set GoTimestamp when REF actually ENTERS P1, not when GO is given
                        // V264: ALWAYS update, not just when == 0 (same fix as UNSYNCED state)
                        uint currentGoTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                        
                        // V264: Check if this is a NEW P1 entry
                        bool isNewCycleEntry = (currentGoTimestamp == 0) || 
                            (group.m_GroupTimer > currentGoTimestamp && 
                             (group.m_GroupTimer - currentGoTimestamp) > maxCycleDuration / 2);
                        
                        if (isNewCycleEntry)
                        {
                            SetGroupGoTimestamp(group.m_GroupId, group.m_GroupTimer);
                            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V264] SYNCED: Set GoTimestamp={group.m_GroupTimer} for Group[{group.m_GroupId}] (old={currentGoTimestamp})");
                        }
                        avoidPhase = 0;
                        decisionReason = "SYNCED_REF_IN_P1";
                        phasesHeld++;
                    }
                }
                else if (isAtPhaseBeforeSync)
                {
                    // At phase before P1 - COORDINATE!
                    if (isReference)
                    {
                        // V443.52 (Paket B-i): goTimestamp beim REF-COMMIT setzen — Uebergangs-
                        // Ticks frueher als beim Ongoing-Eintritt. Der REF committed den Wechsel
                        // nach P1 und braucht m_GwTransitionTicks (4+ECT, V443.55) bis Ongoing.
                        // Offset-Non-REFs brauchen dieselben Ticks → Differenz = Offset ± 1.
                        // Ohne dies: goTimestamp = REF-Gruen → Non-REF-Gruen bei Offset + 3.
                        // Fallback: der bestehende Set im Zweig SYNCED_REF_IN_P1 (oben, V445.4: Zeilen-Ref
                        // entfernt) greift, falls der Commit-Set hier nicht laeuft (z.B. REF war nie an Pn).
                        if (IsCommittedToPhase(entity, syncPhase))
                        {
                            uint currentGoTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                            bool isNewCycleEntry = (currentGoTimestamp == 0) ||
                                (group.m_GroupTimer > currentGoTimestamp &&
                                 (group.m_GroupTimer - currentGoTimestamp) > maxCycleDuration / 2);
                            if (isNewCycleEntry)
                            {
                                SetGroupGoTimestamp(group.m_GroupId, group.m_GroupTimer);
                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V443.52] SYNCED: GoTimestamp={group.m_GroupTimer} at REF COMMIT for Group[{group.m_GroupId}] (old={currentGoTimestamp})");
                            }
                        }

                        // Reference: Check if all others are ready
                        bool allReady = AreAllOthersReady(group.m_GroupId);

                        // V426.101: REF wartet zusätzlich bis alle Offset-0 (inkl. REF selbst)
                        // wechselbereit sind (Min abgelaufen) — sonst betritt der REF P1 bevor eine
                        // langsamere Same-Offset-Kreuzung (längere Min) mitziehen kann. Fail-open bei
                        // Cache-Miss. Berührt NICHT AllNonRefReady (Position) → kein Mixed-Offset-Regress.
                        bool sameOffsetMinReady = !m_GroupStateCache.TryGetValue(group.m_GroupId, out var cacheRefS)
                            || cacheRefS.AllSameOffsetMinReady;

                        if (allReady && sameOffsetMinReady)
                        {
                            // All ready - proceed to P1!
                            // V107: GoTimestamp is set when REF enters P1 (SYNCED_REF_IN_P1), not here!
                            avoidPhase = 0;
                            decisionReason = "SYNCED_REF_GO";
                            phasesForced++;
                        }
                        else
                        {
                            // Others not ready - wait (avoid P1)
                            // V279 FIX: REMOVED SetGroupGoTimestamp(0)!
                            // 
                            // The old code (V107) reset goTimestamp to 0 here, thinking
                            // "we're starting a new GO cycle". BUT this caused a deadlock:
                            //
                            // 1. K2 at phaseBeforeSync, waiting for goTimestamp != 0
                            // 2. REF arrives at phaseBeforeSync
                            // 3. K3 not ready yet → AreAllOthersReady() = false
                            // 4. REF sets goTimestamp = 0 ← THE BUG!
                            // 5. K2 still waiting for goTimestamp != 0... forever!
                            // 6. Timeout → FORCE RELEASE → K2 in P1 before REF!
                            //
                            // The fix: Don't reset goTimestamp here!
                            // goTimestamp is properly reset by V116/V261 when:
                            // - REF leaves P1 AND
                            // - All offset entities have entered P1
                            //
                            // This way, K2 can still use the PREVIOUS goTimestamp to calculate
                            // its offset, and will enter P1 correctly after REF does!
                            avoidPhase = syncPhase;
                            decisionReason = "SYNCED_REF_WAIT";
                            phasesHeld++;
                        }
                    }
                    else
                    {
                        // Non-reference: Check if reference is ready
                        // V259 FIX: REMOVED allSiblingsReady check!
                        // Each intersection should wait ONLY for the reference + its own offset,
                        // NOT for all other siblings to be ready!
                        // 
                        // The bug was: If intersection #2 (offset 6s) was ready but #3 (offset 12s) wasn't,
                        // #2 would wait for #3, losing its offset timing completely!
                        bool refReady = IsReferenceReady(group.m_GroupId);
                        
                        if (refReady)
                        {
                            // Reference ready - check offset!
                            // V211: Calculate RELATIVE offset (my offset - reference offset)
                            // This ensures the reference effectively has offset=0, and others
                            // wait their offset relative to the reference
                            ushort myAbsoluteOffset = ctl.m_CycleOffsetSeconds;
                            ushort refOffset = GetReferenceOffset(group.m_GroupId);
                            
                            // V211: Relative offset = my offset minus reference offset
                            // If my offset <= reference offset, I go with the reference (offset=0)
                            ushort myOffsetSeconds = (myAbsoluteOffset > refOffset) 
                                ? (ushort)(myAbsoluteOffset - refOffset) 
                                : (ushort)0;
                            
                            // V120/V263: Apply modulo reduction to prevent excessive wait times
                            // Only if offset >= cycle duration (units are consistent)
                            if (myOffsetSeconds > 0 && maxCycleDuration > 0 && myOffsetSeconds >= maxCycleDuration)
                            {
                                myOffsetSeconds = (ushort)(myOffsetSeconds % maxCycleDuration);
                            }
                            
                            // V268: IDIOT-PROOF - Clamp offset to REF's P1 duration!
                            // If offset > P1 duration, the intersection will NEVER enter P1 in time
                            // because REF leaves P1 before the offset time is reached.
                            // This causes endless waiting until Safety Timeout kicks in!
                            if (myOffsetSeconds > 0)
                            {
                                uint refP1Duration = GetReferenceP1Duration(group.m_GroupId);
                                // V422.21: Beide Seiten in TL-Ticks (GroupTimer ist jetzt TL-Tick-basiert)
                                uint safeMaxOffset = refP1Duration * 80 / 100;
                                if (safeMaxOffset < 5) safeMaxOffset = 5; // Minimum 5 TL-Ticks

                                if (myOffsetSeconds > safeMaxOffset)
                                {
                                    ushort clampedOffset = (ushort)safeMaxOffset;
                                    if (!m_OffsetWarningsIssued.Contains(entity))
                                    {
                                        m_OffsetWarningsIssued.Add(entity);
                                        Mod.LogWarn($"[GW-V268] Entity[{entity.Index}] Offset {myOffsetSeconds} > REF P1 safe max {safeMaxOffset} (80% of {refP1Duration}) - clamping to {clampedOffset}");
                                    }
                                    myOffsetSeconds = clampedOffset;
                                }
                            }
                            
                            if (myOffsetSeconds == 0)
                            {
                                // V443.53 (A2-Zusatz + Option D): Offset-0-GO rein REAKTIV.
                                // Alt: goTimestamp != 0 || refCommitted. refCommitted (V422.24b) ist ein
                                // Cache-basierter Fast-Path, der die Non-REF freigab BEVOR der REF committed
                                // hatte → bei Bucket d=1 lief die Non-REF 15 Slots VORAUS (B2-Fall, Fable-
                                // Validierung §3.2). Jetzt: Freigabe NUR wenn der REF tatsaechlich in P1 ist
                                // (IsOngoingInPhase) ODER den Wechsel committed hat (IsCommittedToPhase).
                                // Zusammen mit Bucket-Sync (d=1): deterministisch +1 Slot bei JEDEM GO.
                                // goTimestamp bleibt fuer Offset > 0 Entities relevant (else-Zweig darunter,
                                // SYNCED_OTHER_WAIT_OFFSET/-GO — V445.4: Zeilen-Ref entfernt).
                                Entity refEntity = m_GroupReferences.ContainsKey(group.m_GroupId)
                                    ? m_GroupReferences[group.m_GroupId] : Entity.Null;
                                // V443.54: syncPhase direkt 1 (V443.13 Design-Entscheidung).
                                // Vorher GetEffectiveSyncPhase(ctl,...) — konzeptionell falsch
                                // (ctl = Non-REF, syncPhase ist Gruppen-Eigenschaft). Funktional
                                // identisch da return 1, aber korrekt fuer den Fall einer Aenderung.
                                bool refInP1OrCommitted = refEntity != Entity.Null
                                    && (IsOngoingInPhase(refEntity, syncPhase)
                                        || IsCommittedToPhase(refEntity, syncPhase));

                                // V426.101: Same-Offset-Min-Gate (unveraendert)
                                bool gotCacheS = m_GroupStateCache.TryGetValue(group.m_GroupId, out var cacheS);
                                bool sameOffsetMinReady = !gotCacheS || cacheS.AllSameOffsetMinReady;

                                if (refInP1OrCommitted && sameOffsetMinReady)
                                {
                                    // REF is in P1 or committed to P1 — go!
                                    avoidPhase = 0;
                                    decisionReason = "SYNCED_OTHER_GO";
                                    phasesForced++;
                                }
                                else
                                {
                                    // REF hasn't committed yet OR a same-offset sibling not min-ready - wait!
                                    avoidPhase = syncPhase;
                                    decisionReason = "SYNCED_OTHER_WAIT_REF_ENTER_P1";
                                    phasesHeld++;
                                }
                            }
                            else
                            {
                                // Has offset - check if enough time has passed since REF ENTERED P1
                                // V107: GoTimestamp is only set when REF is in P1!
                                uint goTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                                
                                if (goTimestamp == 0)
                                {
                                    // REF hasn't entered P1 yet - wait for REF to enter P1 first!
                                    avoidPhase = syncPhase;
                                    decisionReason = "SYNCED_OTHER_WAIT_REF_P1";
                                    phasesHeld++;
                                }
                                else
                                {
                                    // REF is in P1 - check if our offset time has passed
                                    uint timeSinceRefP1 = group.m_GroupTimer - goTimestamp;
                                    // V422.21: Beide in TL-Ticks (GroupTimer ist jetzt TL-Tick-basiert)
                                    uint offsetTicks = myOffsetSeconds;
                                    
                                    // V272: Anti-Bunching - check TWO conditions:
                                    // 1. Our offset time has been reached
                                    // 2. All SYNCED intersections with SMALLER offsets are already in P1
                                    bool offsetReached = (timeSinceRefP1 >= offsetTicks);
                                    bool smallerOffsetsInP1 = AreAllSmallerOffsetsInSyncPhase(group.m_GroupId, myOffsetSeconds, entity);
                                    
                                    if (shouldLogDetailed) Mod.LogDebug($"[GW-V272] Entity[{entity.Index}] offset={myOffsetSeconds}, elapsed={timeSinceRefP1}, offsetReached={offsetReached}, smallerInP1={smallerOffsetsInP1}"); // V426.87 (D-3): String-Interpolation im Hot-Path nur wenn Debug an
                                    
                                    if (offsetReached && smallerOffsetsInP1)
                                    {
                                        // Offset time reached AND all smaller SYNCED offsets in P1 - GO!
                                        avoidPhase = 0;
                                        decisionReason = "SYNCED_OTHER_GO";
                                        phasesForced++;
                                    }
                                    else if (!offsetReached)
                                    {
                                        // Offset time not reached yet - wait
                                        avoidPhase = syncPhase;
                                        decisionReason = "SYNCED_OTHER_WAIT_OFFSET";
                                        phasesHeld++;
                                    }
                                    else
                                    {
                                        // Offset reached but smaller SYNCED offsets not in P1 yet - wait!
                                        avoidPhase = syncPhase;
                                        decisionReason = "SYNCED_OTHER_WAIT_SMALLER";
                                        phasesHeld++;
                                    }
                                }
                            }
                        }
                        else
                        {
                            // Reference not ready - wait (avoid P1)
                            avoidPhase = syncPhase;
                            decisionReason = "SYNCED_OTHER_WAIT";
                            phasesHeld++;
                        }
                    }
                }
                else
                {
                    // Not at our phaseBeforeSync yet
                    if (isReference)
                    {
                        // V116: Only reset GoTimestamp if ALL entities with offset have entered P1!
                        // Otherwise offset entities get stranded waiting for a timestamp that was reset!
                        uint currentGoTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                        if (currentGoTimestamp != 0)
                        {
                            // Check if safe to reset
                            bool allOffsetEntitiesInP1 = HaveAllOffsetEntitiesEnteredP1OrPastP1(group.m_GroupId);
                            
                            if (allOffsetEntitiesInP1)
                            {
                                SetGroupGoTimestamp(group.m_GroupId, 0);
                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-DEBUG] V116: Reset GoTimestamp for Group[{group.m_GroupId}] - REF left P1, all offset entities entered P1"); // V426.87 (D-3): per-Tick-REF-Gate
                            }
                            else
                            {
                                // Don't reset yet - some offset entities haven't entered P1!
                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-DEBUG] V116: KEEPING GoTimestamp for Group[{group.m_GroupId}] - offset entities still waiting to enter P1"); // V426.87 (D-3): per-Tick-REF-Gate
                            }
                        }
                        
                        // REF: Check if any OTHER is already waiting at their phaseBeforeSync!
                        bool anyOtherWaiting = AreAnyOthersAtPhaseBeforeSync(group.m_GroupId, entity);
                        
                        if (anyOtherWaiting)
                        {
                            // Others are waiting! Rush to our phaseBeforeSync!
                            avoidPhase = syncPhase; // Block P1 so we stop at phaseBeforeSync
                            decisionReason = "SYNCED_REF_RUSH_OTHERS_WAITING";
                            phasesHeld++;
                        }
                        else
                        {
                            // No one waiting yet - run freely
                            avoidPhase = 0;
                            decisionReason = "SYNCED_FREE";
                            phasesReleased++;
                        }
                    }
                    else
                    {
                        // Non-REF: Not at phaseBeforeSync yet
                        // V238 FIX: ALWAYS block syncPhase to prevent premature entry!
                        // Non-REF can run freely between P2, P3, P4 etc, but must NEVER
                        // enter syncPhase (P1) without coordination at phaseBeforeSync!
                        avoidPhase = syncPhase;
                        
                        bool refAtWaitPoint = IsReferenceAtPhaseBeforeSync(group.m_GroupId);
                        
                        if (refAtWaitPoint)
                        {
                            // REF is waiting - rush to our phaseBeforeSync!
                            decisionReason = "SYNCED_RUSH_REF_WAITING";
                            phasesHeld++;
                        }
                        else
                        {
                            // REF not waiting yet - run freely BUT still block P1!
                            decisionReason = "SYNCED_FREE_AVOID_P1";
                            phasesReleased++;
                        }
                    }
                }
            }
            else if (currentState == SyncState.UNSYNCED || currentState == SyncState.RUSHING_TO_P1 || 
                     currentState == SyncState.WAITING_FOR_OTHERS || currentState == SyncState.READY_FOR_SYNC)
            {
                if (isReference)
                {
                    // === REFERENCE LOGIC ===
                    
                    if (isInSyncPhase)
                    {
                        // V261/V264 FIX: Set GoTimestamp when REF enters P1, REGARDLESS of state!
                        // V264: ALWAYS update GoTimestamp, not just when == 0!
                        // In the second cycle, goTimestamp still has the old value, causing
                        // timeSinceRefP1 to be huge and all intersections to go immediately!
                        uint currentGoTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                        
                        // V264: Check if this is a NEW P1 entry (we just arrived from phaseBeforeSync)
                        // We need to track if we were at phaseBeforeSync last frame
                        // For now, use simpler logic: if timer - goTimestamp > cycle duration, it's a new cycle!
                        bool isNewCycleEntry = (currentGoTimestamp == 0) || 
                            (group.m_GroupTimer > currentGoTimestamp && 
                             (group.m_GroupTimer - currentGoTimestamp) > maxCycleDuration / 2);
                        
                        if (isNewCycleEntry)
                        {
                            SetGroupGoTimestamp(group.m_GroupId, group.m_GroupTimer);
                            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V264] Set GoTimestamp={group.m_GroupTimer} for Group[{group.m_GroupId}] - REF entered P1 (new cycle, old={currentGoTimestamp})"); // V426.115: Guards gegen String-Interpolation GC-Druck
                        }

                        // Already in sync phase - check if all others are ALSO in sync phase!
                        // Not just "ready" - they must actually BE in P1!
                        bool allInSyncPhase = AreAllOthersInSyncPhase(group.m_GroupId, entity);
                        
                        if (allInSyncPhase)
                        {
                            // GO! Everyone is in P1 together!
                            SetGroupSynced(group.m_GroupId);
                            avoidPhase = 0;
                            decisionReason = "REF_GO_ALL_SYNCED";
                            // V443.51 (D2): SYNC COMPLETE ungedrosselt — 1x je Ereignis, nicht
                            // alle 300 Ticks. Damit ist im Log der Zeitpunkt sichtbar, ab dem
                            // exitLag/entryLag gemessen werden duerfen.
                            if (Mod.IsDebugLoggingEnabled)
                            {
                                Mod.LogDebug($"[GW-SYNC] >>> SYNC COMPLETE! Group[{group.m_GroupId}] all intersections synchronized! GT={group.m_GroupTimer}");
                            }
                        }
                        else
                        {
                            // In P1 but others not in P1 yet - wait for them
                            avoidPhase = 0;
                            decisionReason = "REF_IN_P1_WAITING";
                        }
                        phasesHeld++;
                    }
                    else if (isAtPhaseBeforeSync)
                    {
                        // V443.52 (Paket B-i): goTimestamp beim REF-COMMIT (UNSYNCED-Pfad)
                        // Gleiche Logik wie im SYNCED-Pfad — m_GwTransitionTicks (4+ECT) vor Ongoing.
                        if (IsCommittedToPhase(entity, syncPhase))
                        {
                            uint currentGoTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                            bool isNewCycleEntry = (currentGoTimestamp == 0) ||
                                (group.m_GroupTimer > currentGoTimestamp &&
                                 (group.m_GroupTimer - currentGoTimestamp) > maxCycleDuration / 2);
                            if (isNewCycleEntry)
                            {
                                SetGroupGoTimestamp(group.m_GroupId, group.m_GroupTimer);
                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V443.52] UNSYNCED: GoTimestamp={group.m_GroupTimer} at REF COMMIT for Group[{group.m_GroupId}] (old={currentGoTimestamp})");
                            }
                        }

                        if (currentState == SyncState.READY_FOR_SYNC)
                        {
                            // V422.24b: Bereits COMMITTED — nicht erneut prüfen!
                            // REF hat avoidPhase=0 gesetzt, wartet auf Spielverarbeitung.
                            avoidPhase = 0;
                            decisionReason = "REF_READY_COMMITTED";
                            phasesForced++;
                        }
                        else
                        {
                            // At phase before P1 - check if all others are ready
                            bool allReady = AreAllOthersReady(group.m_GroupId);

                            // V426.101: REF wartet zusätzlich bis alle Offset-0 (inkl. REF selbst)
                            // wechselbereit sind (Min abgelaufen). Fail-open bei Cache-Miss.
                            bool sameOffsetMinReady = !m_GroupStateCache.TryGetValue(group.m_GroupId, out var cacheRefU)
                                || cacheRefU.AllSameOffsetMinReady;

                            if (allReady && sameOffsetMinReady)
                            {
                                // All ready! Allow P1!
                                avoidPhase = 0;
                                m_SyncStates[entity] = SyncState.READY_FOR_SYNC;
                                decisionReason = "REF_ALL_READY_GO";
                                phasesForced++;
                            }
                            else
                            {
                                // Others not ready - WAIT in current phase (avoid P1)
                                avoidPhase = syncPhase;
                                m_SyncStates[entity] = SyncState.WAITING_FOR_OTHERS;
                                decisionReason = "REF_WAITING";
                                phasesHeld++;
                            }
                        }
                    }
                    else if (currentState == SyncState.WAITING_FOR_OTHERS)
                    {
                        // CRITICAL: We were waiting but moved to a different phase!
                        // This means we somehow left phaseBeforeSync - need to rush back!
                        // Block P1 until we get back to phaseBeforeSync
                        avoidPhase = syncPhase;
                        decisionReason = "REF_RUSHING_TO_WAIT";
                        phasesHeld++;
                    }
                    else
                    {
                        // Not at phase before P1 yet
                        
                        // V261 FIX: Reset GoTimestamp if all offset entities have entered P1!
                        // This mirrors the V116 logic in SYNCED state.
                        // Without this, GoTimestamp never resets in UNSYNCED state,
                        // causing offset calculations to use stale timestamps.
                        uint currentGoTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                        if (currentGoTimestamp != 0)
                        {
                            bool allOffsetEntitiesInP1 = HaveAllOffsetEntitiesEnteredP1OrPastP1(group.m_GroupId);
                            
                            if (allOffsetEntitiesInP1)
                            {
                                SetGroupGoTimestamp(group.m_GroupId, 0);
                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V261] Reset GoTimestamp for Group[{group.m_GroupId}] - all offset entities entered P1 (UNSYNCED state)"); // V426.87 (D-3): per-Tick-REF-Gate
                            }
                        }
                        
                        // CHECK: Are any others already waiting at their phaseBeforeSync?
                        // If so, we should hurry to our own phaseBeforeSync!
                        // V422.27: anyOthersWaiting entfernt (unused seit V422.24 — REF nutzt jetzt WAITING_FOR_OTHERS)
                        
                        // V422.24: IMMER in WAITING_FOR_OTHERS wechseln statt weiterlaufen!
                        // AreAllOthersReady (via AllNonRefReady) prüft jetzt korrekt ob
                        // Non-REF in UNSYNCED/RUSHING_TO_P1 noch unterwegs ist.
                        {
                            avoidPhase = syncPhase;
                            m_SyncStates[entity] = SyncState.WAITING_FOR_OTHERS;
                            decisionReason = "REF_WAITING_FOR_ALL";
                            phasesHeld++;
                        }
                    }
                }
                else
                {
                    // === NON-REFERENCE LOGIC ===
                    
                    if (isInSyncPhase)
                    {
                        // V242 FIX: Already in P1 - but is REF also in P1?
                        // If REF is NOT in P1, we should NOT stay here!
                        bool refInP1 = IsReferenceInSyncPhase(group.m_GroupId);
                        
                        if (refInP1)
                        {
                            // REF is also in P1 - we're good!
                            // V443.54 (N-1): Wenn REF SYNCED → Entity direkt auf SYNCED promoten,
                            // damit im naechsten UpdateSync der P1-Exit-Hold (SYNCED_IN_P1_WAIT_REF_EXIT)
                            // greift. Ohne dies: READY_FOR_SYNC hat keinen Exit-Hold → Entity verlaesst
                            // P1 frei → Versatz bis zum naechsten Pn-Sammelpunkt (Fable N-1).
                            Entity refEntityN1 = m_GroupReferences.ContainsKey(group.m_GroupId)
                                ? m_GroupReferences[group.m_GroupId] : Entity.Null;
                            bool refIsSynced = refEntityN1 != Entity.Null
                                && m_SyncStates.ContainsKey(refEntityN1)
                                && m_SyncStates[refEntityN1] == SyncState.SYNCED;
                            m_SyncStates[entity] = refIsSynced ? SyncState.SYNCED : SyncState.READY_FOR_SYNC;
                            avoidPhase = 0;
                            decisionReason = refIsSynced ? "OTHER_IN_P1_PROMOTED_SYNCED" : "OTHER_IN_P1_WITH_REF";
                            phasesHeld++;
                        }
                        else
                        {
                            // V420.92 FIX: Same fix as SYNCED state above
                            // REF left P1 before us - check if we're within normal P1 duration

                            // Note: Both m_Timer and m_MaximumDuration are in TL-Ticks (~1/sec, V442.81)
                            int syncPhaseIndex = syncPhase - 1;
                            uint ourP1MaxDuration = 0;
                            if (syncPhaseIndex >= 0 && syncPhaseIndex < phaseBuffer.Length)
                            {
                                ourP1MaxDuration = (uint)phaseBuffer[syncPhaseIndex].m_MaximumDuration;
                            }

                            uint timeInPhase = ctl.m_Timer;
                            uint stuckThreshold = ourP1MaxDuration + (ourP1MaxDuration / 2);
                            if (stuckThreshold < 30) stuckThreshold = 30; // Minimum 30 TL-Ticks ≈ 32 Sekunden (V442.81)

                            if (timeInPhase <= stuckThreshold)
                            {
                                // V420.92: Normal - REF has shorter P1, we're still in ours
                                // Transition to READY_FOR_SYNC since we're properly in P1
                                m_SyncStates[entity] = SyncState.READY_FOR_SYNC;
                                avoidPhase = 0;
                                decisionReason = "OTHER_IN_P1_REF_LEFT_OK";
                                phasesReleased++;
                            }
                            else
                            {
                                // V420.92: Stuck too long - RESYNC
                                m_SyncStates[entity] = SyncState.BARRIER;
                                avoidPhase = syncPhase;
                                decisionReason = "OTHER_IN_P1_STUCK_RESYNC";
                                phasesReleased++;

                                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V420.92] Entity[{entity.Index}] (UNSYNCED) stuck in P1 for {timeInPhase} TL-ticks " +
                                    $"(threshold: {stuckThreshold}) - triggering RESYNC!");
                            }
                        }
                    }
                    else if (isAtPhaseBeforeSync)
                    {
                        // At phase before P1 - we're READY!
                        m_SyncStates[entity] = SyncState.READY_FOR_SYNC;
                        
                        // V259 FIX: Only check if REF is ready, not siblings!
                        // Each intersection tracks its own offset independently.
                        bool refReady = IsReferenceReady(group.m_GroupId);
                        
                        if (refReady)
                        {
                            // V259 FIX: Add offset check ALSO during initial sync!
                            // Previously, all non-REF went to P1 immediately when REF entered P1,
                            // ignoring their offset values completely!
                            
                            // Calculate relative offset
                            ushort myAbsoluteOffset = ctl.m_CycleOffsetSeconds;
                            ushort refOffset = GetReferenceOffset(group.m_GroupId);
                            ushort myOffsetSeconds = (myAbsoluteOffset > refOffset) 
                                ? (ushort)(myAbsoluteOffset - refOffset) 
                                : (ushort)0;
                            
                            // V263: Apply modulo if offset exceeds cycle (units are consistent)
                            if (myOffsetSeconds > 0 && maxCycleDuration > 0 && myOffsetSeconds >= maxCycleDuration)
                            {
                                myOffsetSeconds = (ushort)(myOffsetSeconds % maxCycleDuration);
                            }
                            
                            // V268: IDIOT-PROOF - Clamp offset to REF's P1 duration (same as SYNCED state)
                            // V456.0: V420.89-Kommentar "TL-Ticks zu Frames konvertieren" entfernt (stale seit V422.21)
                            if (myOffsetSeconds > 0)
                            {
                                uint refP1Duration = GetReferenceP1Duration(group.m_GroupId);
                                // V422.21: Beide Seiten in TL-Ticks
                                uint safeMaxOffset = refP1Duration * 80 / 100;
                                if (safeMaxOffset < 5) safeMaxOffset = 5;

                                if (myOffsetSeconds > safeMaxOffset)
                                {
                                    ushort clampedOffset = (ushort)safeMaxOffset;
                                    if (!m_OffsetWarningsIssued.Contains(entity))
                                    {
                                        m_OffsetWarningsIssued.Add(entity);
                                        Mod.LogWarn($"[GW-V268] Entity[{entity.Index}] (UNSYNCED-READY) Offset {myOffsetSeconds} > safe max {safeMaxOffset} - clamping");
                                    }
                                    myOffsetSeconds = clampedOffset;
                                }
                            }
                            
                            if (myOffsetSeconds == 0)
                            {
                                // V443.53 (A2-Zusatz): Rein reaktive Offset-0-GO-Freigabe (UNSYNCED-Pfad).
                                // Spiegel der SYNCED-Stelle (SYNCED_OTHER_GO / SYNCED_OTHER_WAIT_REF_ENTER_P1 —
                                // V445.4: Zeilen-Ref entfernt). Siehe dort fuer Begruendung.
                                Entity refEntityU = m_GroupReferences.ContainsKey(group.m_GroupId)
                                    ? m_GroupReferences[group.m_GroupId] : Entity.Null;
                                // V443.54: syncPhase direkt (Spiegel SYNCED-Stelle, s. Kommentar dort)
                                bool refInP1OrCommittedU = refEntityU != Entity.Null
                                    && (IsOngoingInPhase(refEntityU, syncPhase)
                                        || IsCommittedToPhase(refEntityU, syncPhase));

                                bool gotCacheU = m_GroupStateCache.TryGetValue(group.m_GroupId, out var cacheU);
                                bool sameOffsetMinReady = !gotCacheU || cacheU.AllSameOffsetMinReady;

                                if (refInP1OrCommittedU && sameOffsetMinReady)
                                {
                                    avoidPhase = 0;
                                    decisionReason = "OTHER_READY_GO_WITH_REF";
                                }
                                else
                                {
                                    avoidPhase = syncPhase;
                                    decisionReason = "OTHER_READY_WAIT_REF_P1";
                                }
                            }
                            else
                            {
                                // Has offset - must wait for GoTimestamp + offset time!
                                uint goTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                                
                                if (goTimestamp == 0)
                                {
                                    // REF hasn't entered P1 yet
                                    avoidPhase = syncPhase;
                                    decisionReason = "OTHER_READY_WAIT_REF_ENTER_P1";
                                }
                                else
                                {
                                    // REF is in P1 - check if our offset time has passed
                                    uint timeSinceRefP1 = group.m_GroupTimer - goTimestamp;
                                    // V422.21: Beide in TL-Ticks (GroupTimer ist jetzt TL-Tick-basiert)
                                    uint offsetTicks = myOffsetSeconds;
                                    
                                    // V272: Anti-Bunching (same as SYNCED state)
                                    // V442.41 (Logging-Clean-up): die Zwischenrechnungs-Zeile unten haengt jetzt an derselben 300-Tick-Drossel
                                    // wie der Decision-Trace (shouldLogDetailed, V422.23) — sie war dort uebersehen worden und feuerte JEDEN Tick
                                    // je wartender Entity (T18-Log: 2600 Zeilen in 12 min; die Entscheidung selbst steht im Decision-Trace).
                                    bool offsetReached = (timeSinceRefP1 >= offsetTicks);
                                    bool smallerOffsetsInP1 = AreAllSmallerOffsetsInSyncPhase(group.m_GroupId, myOffsetSeconds, entity);
                                    
                                    if (shouldLogDetailed) Mod.LogDebug($"[GW-V272-INIT] Entity[{entity.Index}] offset={myOffsetSeconds}, elapsed={timeSinceRefP1}, offsetReached={offsetReached}, smallerInP1={smallerOffsetsInP1}"); // V426.87 (D-3): Hot-Path-Gate
                                    
                                    if (offsetReached && smallerOffsetsInP1)
                                    {
                                        avoidPhase = 0;
                                        decisionReason = "OTHER_READY_GO_OFFSET";
                                    }
                                    else if (!offsetReached)
                                    {
                                        avoidPhase = syncPhase;
                                        decisionReason = "OTHER_READY_WAIT_OFFSET";
                                    }
                                    else
                                    {
                                        avoidPhase = syncPhase;
                                        decisionReason = "OTHER_READY_WAIT_SMALLER";
                                    }
                                }
                            }
                        }
                        else
                        {
                            // REF not ready - wait
                            avoidPhase = syncPhase;
                            decisionReason = "OTHER_READY_WAIT_REF";
                        }
                        // V426.87 (D-5): akkurat zählen — dieser Branch deckt GO (avoid=0) UND mehrere
                        // WAIT-Fälle (avoid=syncPhase) ab; das frühere unbedingte phasesForced++ machte
                        // die Debug-Statistik irreführend ("forced=" enthielt Holds).
                        if (avoidPhase == 0) phasesForced++; else phasesHeld++;
                    }
                    else
                    {
                        // Not at phase before P1 - RUSH to get there!
                        m_SyncStates[entity] = SyncState.RUSHING_TO_P1;
                        
                        // Calculate phase after next (to check if we'd skip past the waiting point)
                        byte phaseAfterNext = (byte)((nextPhase % phaseCount) + 1);
                        
                        if (nextPhase == syncPhase)
                        {
                            // Next phase IS P1 - check if we should enter based on offset!
                            // V259 FIX: Only check REF, not siblings. Add offset check!
                            bool refReady = IsReferenceReady(group.m_GroupId);
                            
                            if (refReady)
                            {
                                // Calculate relative offset
                                ushort myAbsoluteOffset = ctl.m_CycleOffsetSeconds;
                                ushort refOffset = GetReferenceOffset(group.m_GroupId);
                                ushort myOffsetSeconds = (myAbsoluteOffset > refOffset) 
                                    ? (ushort)(myAbsoluteOffset - refOffset) 
                                    : (ushort)0;
                                
                                // V263: Apply modulo if offset exceeds cycle (units are consistent)
                                if (myOffsetSeconds > 0 && maxCycleDuration > 0 && myOffsetSeconds >= maxCycleDuration)
                                {
                                    myOffsetSeconds = (ushort)(myOffsetSeconds % maxCycleDuration);
                                }
                                
                                // V268: IDIOT-PROOF - Clamp offset to REF's P1 duration (same as other locations)
                                // V456.0: V420.89-Kommentar "TL-Ticks zu Frames konvertieren" entfernt (stale seit V422.21)
                                if (myOffsetSeconds > 0)
                                {
                                    uint refP1Duration = GetReferenceP1Duration(group.m_GroupId);
                                    // V422.21: Beide Seiten in TL-Ticks
                                    uint safeMaxOffset = refP1Duration * 80 / 100;
                                    if (safeMaxOffset < 5) safeMaxOffset = 5;

                                    if (myOffsetSeconds > safeMaxOffset)
                                    {
                                        ushort clampedOffset = (ushort)safeMaxOffset;
                                        if (!m_OffsetWarningsIssued.Contains(entity))
                                        {
                                            m_OffsetWarningsIssued.Add(entity);
                                            Mod.LogWarn($"[GW-V268] Entity[{entity.Index}] (UNSYNCED-P1NEXT) Offset {myOffsetSeconds} > safe max {safeMaxOffset} - clamping");
                                        }
                                        myOffsetSeconds = clampedOffset;
                                    }
                                }
                                
                                if (myOffsetSeconds == 0)
                                {
                                    // No offset - go with REF
                                    bool refInP1 = IsReferenceInSyncPhase(group.m_GroupId);
                                    uint goTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                                    
                                    if (refInP1 && goTimestamp != 0)
                                    {
                                        avoidPhase = 0;
                                        decisionReason = "OTHER_P1_NEXT_GO_WITH_REF";
                                    }
                                    else
                                    {
                                        avoidPhase = syncPhase;
                                        decisionReason = "OTHER_P1_NEXT_WAIT_REF";
                                    }
                                }
                                else
                                {
                                    // Has offset - check timing
                                    uint goTimestamp = GetGroupGoTimestamp(group.m_GroupId);
                                    
                                    if (goTimestamp == 0)
                                    {
                                        avoidPhase = syncPhase;
                                        decisionReason = "OTHER_P1_NEXT_WAIT_REF_ENTER";
                                    }
                                    else
                                    {
                                        uint timeSinceRefP1 = group.m_GroupTimer - goTimestamp;
                                        // V422.21: Beide in TL-Ticks
                                        uint offsetTicks = myOffsetSeconds;
                                        
                                        // V272: Anti-Bunching (same as other locations)
                                        bool offsetReached = (timeSinceRefP1 >= offsetTicks);
                                        bool smallerOffsetsInP1 = AreAllSmallerOffsetsInSyncPhase(group.m_GroupId, myOffsetSeconds, entity);
                                        
                                        if (offsetReached && smallerOffsetsInP1)
                                        {
                                            avoidPhase = 0;
                                            decisionReason = "OTHER_P1_NEXT_GO_OFFSET";
                                        }
                                        else if (!offsetReached)
                                        {
                                            avoidPhase = syncPhase;
                                            decisionReason = "OTHER_P1_NEXT_WAIT_OFFSET";
                                        }
                                        else
                                        {
                                            avoidPhase = syncPhase;
                                            decisionReason = "OTHER_P1_NEXT_WAIT_SMALLER";
                                        }
                                    }
                                }
                            }
                            else
                            {
                                avoidPhase = syncPhase;
                                decisionReason = "OTHER_P1_NEXT_WAIT_REF";
                            }
                        }
                        else if (nextPhase == phaseBeforeSync)
                        {
                            // Next phase is the phase BEFORE P1 - go there and WAIT!
                            // Block P1 so we stay at phaseBeforeSync!
                            avoidPhase = syncPhase; // Block P1 = wait at phaseBeforeSync!
                            decisionReason = "OTHER_RUSH_ARRIVE"; // V443.56 (N1): konstant (nextPhase steht im Log-Output)
                        }
                        else if (phaseAfterNext == syncPhase)
                        {
                            // After next phase would be P1 - so nextPhase IS phaseBeforeSync
                            // Go there and wait!
                            avoidPhase = syncPhase; // Block P1 = wait!
                            decisionReason = "OTHER_RUSH_STOP_BEFORE_P1";
                        }
                        else
                        {
                            // V241 FIX: ALWAYS block P1, even when rushing through other phases!
                            // Non-REF must NEVER enter P1 without coordination!
                            // The old code (avoidPhase = 0) allowed non-REF to enter P1 freely!
                            avoidPhase = syncPhase;
                            decisionReason = "OTHER_RUSH_RUNNING_AVOID_P1";
                        }
                        phasesReleased++;
                    }
                }
            }
            
            // === DETAILED LOGGING ===
            if (shouldLogDetailed)
            {
                string stateStr = currentState.ToString();
                string refStr = isReference ? "REF" : "   ";
                
                Mod.LogDebug($"[GW-DEBUG] Entity[{entity.Index}] Group[{group.m_GroupId}] [{stateStr}] {refStr}: " +
                    $"own={ownCycleDuration}, current=P{currentPhase}, syncPhase=P{syncPhase}, " +
                    $"decision={decisionReason}, avoid={avoidPhase}");
            }
            
            // === V426.85: SAFETY NET REDESIGN (Audit B-1) ===
            // Letztes Sicherheitsnetz gegen festhängende Kreuzungen — greift bei KÜNFTIGEN
            // unbekannten Bugs (die bekannten Deadlocks A-1..A-4 / B-2 / B-3 / B-5 sind an der
            // Quelle gefixt).
            //
            // Defekt 1 (Gate): Das alte Gate trackte NUR Entities exakt an phaseBeforeSync. Eine
            // Entity, die auf einer ANDEREN Phase mit avoid!=0 feststeckt (genau der A-1-Fall:
            // 5-Phasen-Entity auf P4, phaseBeforeSync=P5), wurde NIE getrackt → Timeout feuerte nie.
            // Neues Gate: JEDE blockierte Entity (avoid!=0). Fortschritts-Diskriminator ist
            // ctl.m_Timer = Zeit in der AKTUELLEN Phase — die State Machine inkrementiert ihn in
            // Ongoing und NULLT ihn bei jedem Phasenwechsel. Eine frei laufende Entity (avoid!=0,
            // aber zyklend P2→P3→P4) nullt m_Timer pro Phase → trippt NIE (keine False-Positives bei
            // funktionierenden Gruppen). Nur eine auf DERSELBEN Phase festhängende Entity akkumuliert.
            //
            // Defekt 2 (Skala): Basis jetzt maxCycleDuration (längster Zyklus der GRUPPE — eine
            // Non-REF wartet legitim bis zu ~1 REF-Zyklus) statt ownCycleDuration, Multiplikator 5→3,
            // plus SAFETY_TIMEOUT_MIN_TICKS-Floor gegen False-Positives bei sehr kurzen Zyklen.
            //
            // Defekt 3 (Livelock): Force-Release setzt eine Grace-Period (1 Zyklus, in der BARRIER
            // NICHT blockiert, siehe BARRIER-State) — die Entity fährt frei und ihr m_Timer wird beim
            // Phasenwechsel genullt → kein sofortiges Re-Trip. State→BARRIER triggert sauberen Neu-Sync.
            //
            // Hinweis: m_BlockedSinceTimer wurde ab V426.85 nicht mehr gefüttert (Detektion via
            // ctl.m_Timer); V445.4: Feld und alle Remove/Clear-No-ops entfernt (Audit N-3).
            if (avoidPhase != 0)
            {
                // V443.52 (C2): Relativer Timeout statt absoluter 300er-Deckel. Mit der ehrlichen
                // Zyklusformel (C1, GwPhaseTicks) ist maxCycleDuration exakt — der alte Deckel
                // war gegen die (Min+Max)/2-Ueberschaetzung bei Default-Config noetig (604 Ticks
                // → 1812 → Deckel bei 300 → 4×164-Gruppen konnten NIE synchronisieren).
                // Jetzt: 1.5× + Margin. Beispiele: 4×14=56 → 104; 4×168=672 → 1028 (~18 min).
                uint safetyTimeout = maxCycleDuration + SAFETY_TIMEOUT_MARGIN_TICKS;
                if (safetyTimeout < SAFETY_TIMEOUT_MIN_TICKS)
                    safetyTimeout = SAFETY_TIMEOUT_MIN_TICKS;

                if (ctl.m_Timer > safetyTimeout)
                {
                    Mod.LogWarn($"[GW-V426.85-SAFETY] Entity[{entity.Index}] FORCE RELEASED — " +
                        $"{ctl.m_Timer} Ticks auf Phase {currentPhase} blockiert (timeout={safetyTimeout}, " +
                        $"maxCycle={maxCycleDuration}). State={currentState}, Decision war={decisionReason}.");

                    avoidPhase = 0; // sofort freigeben — Verkehr fließt JETZT
                    decisionReason = "SAFETY_TIMEOUT_RELEASE";

                    // V442.45: Gruppen-weiter Resync — ALLE Entities der Gruppe auf BARRIER.
                    // Ohne dies wartet jede andere Entity bis zu ihrem EIGENEN Safety Timeout
                    // (kaskadierende Einzel-Timeouts). V443.52: Timeout jetzt relativ (1.5x+Margin).
                    // V442.46: NUR einmal pro Gruppe pro Frame — TriggerGroupResync loescht
                    // ForceReleaseGraceUntil fuer ALLE Entities. Ohne diesen Guard wuerde die
                    // zweite getimeouttete Entity den Resync nochmal triggern und dabei die Grace
                    // der ersten Entity loeschen (Trace: A setzt Grace, B resynced nochmal → A's
                    // Grace weg → A konvergiert ~1 Zyklus langsamer).
                    if (!m_GroupsResyncedThisFrame.Contains(group.m_GroupId))
                    {
                        TriggerGroupResync(group.m_GroupId);
                        m_GroupsResyncedThisFrame.Add(group.m_GroupId);
                    }

                    // Grace = 1 laengster Zyklus: NACH dem (ggf. schon erfolgten) Resync.
                    // JEDE getimeouttete Entity bekommt ihre eigene Grace, damit sie frei laeuft.
                    // State ist bereits BARRIER (vom Resync oder vom erneuten Durchlauf).
                    m_ForceReleaseGraceUntil[entity] = group.m_GroupTimer + maxCycleDuration;
                    // m_SyncStates[entity] bereits durch TriggerGroupResync auf BARRIER gesetzt
                }
            }
            
            // === V426.82: DIRECT PHASE COPY (V422.24b) ENTFERNT — Audit-Findings A-1 + A-2 ===
            //
            // Die Copy schrieb für Offset-0 Non-REFs in SYNCED jedes UpdateSync (alle 4 Sim-
            // Frames) REFs m_CurrentSignalGroup/m_NextSignalGroup/m_State/m_Timer hart auf die
            // Entity und setzte avoidPhase=0. Zwei fatale Folgen:
            //
            // A-1 (Gruppen-Deadlock): Der Guard "refTL.m_CurrentSignalGroup <= phaseCount"
            // prüfte nur, ob REFs Phase in unseren Bereich passt — NICHT Phasenzahl-Gleichheit.
            // Nach einem Phasen-Edit (REF 4 Phasen, Non-REF 5) passierte 4 <= 5 den Guard:
            // Die Non-REF wurde permanent auf REFs P4 gepinnt, ihre eigene phaseBeforeSync (P5)
            // war nie erreichbar → AllNonRefReady nie true → REF wartete ewig in
            // SYNCED_REF_WAIT → Deadlock der ganzen Gruppe. Der Safety-Timeout feuerte nie,
            // weil die gepinnte Entity nie an ihrer phaseBeforeSync stand (Z. isActuallyWaiting).
            //
            // A-2 (Fahrzeuge stehen bei "Grün"): Auch bei GLEICHER Phasenzahl defekt. Wird REF
            // an phaseBeforeSync gehalten, ist sein Timer per Definition >= MaxDuration. Die
            // Copy übertrug diesen Timer + avoid=0. Der eigene Job-Tick der Non-REF sah dann
            // Ongoing + preferChange + kein avoid → committete ENDING → UpdateLaneSignals
            // setzte alle Lanes auf Stop/SafeStop. Die Copy resettete vor dem nächsten Job-Tick
            // zurück auf Ongoing OHNE LaneSignals zu committen (UpdateLaneSignals läuft nur bei
            // State-Commit im Job) → Ongoing↔Ending-Oszillation, Lanes dauerhaft rot, Panel
            // zeigt die Phase "grün". Externe TrafficLights-Writes umgehen die Commit-Disziplin
            // der State Machine zwangsläufig — es gibt keinen sicheren Copy-Pfad vom Main-Thread.
            //
            // Offset-0 Non-REFs laufen stattdessen wieder vollständig über den bewährten
            // avoid-Mechanismus (Verhalten vor V422.24b): P1-Eintritt via goTimestamp bzw.
            // refCommitted-Fast-Path (der V422.24b-Cache RefAtPhaseBeforeSync bleibt erhalten),
            // P1-Exit via SYNCED_IN_P1_WAIT_REF_EXIT, sonst V238 avoid=syncPhase. Das
            // synchronisiert die Grüne-Welle-Phase pro Zyklus exakt; Mid-Cycle-Drift wird wie
            // designed an jeder phaseBeforeSync neu ausgeglichen (V91 Continuous Coordinated
            // Sync). Der Mid-Cycle-Lockstep der Copy war ohnehin illusorisch: Nur die
            // Komponentendaten (Panel-Anzeige) folgten REF, die echten LaneSignals nicht.

            // === APPLY AVOID ===
            byte previousAvoidGroup = ctl.m_AvoidSignalGroup;
            bool manualCleared = ctl.m_ManualSignalGroup != 0; // V445.7: Teil der Write-Bedingung unten

            // Ensure manual is always 0 (clear any legacy state)
            if (manualCleared)
            {
                ctl.SetManualSignalGroup(0);
            }

            // Apply avoid signal group
            ctl.m_AvoidSignalGroup = avoidPhase;

            // Log significant changes
            if (shouldLogDetailed)
            {
                if (previousAvoidGroup != avoidPhase)
                {
                    Mod.LogDebug($"[GW-DEBUG] >>> AVOID CHANGE: Entity[{entity.Index}] Avoid: {previousAvoidGroup} -> {avoidPhase}");
                }
            }

            // V445.7 (Audit N-5): nur zurueckschreiben, wenn sich etwas geaendert hat. Vorher kostete JEDER UpdateSync
            // (alle 4 Sim-Frames) fuer JEDE synchronisierte Kreuzung eine Komponenten-Kopie plus Chunk-Change-Version-Bump
            // auf CustomTrafficLights — auch im eingeschwungenen Zustand (avoid stabil). Sicher, weil ctl seit dem Lesen
            // am Schleifenkopf in diesem Durchlauf sonst nicht veraendert wurde (alle frueheren Schreiber stehen vor einem
            // continue) und kein TTE-System einen Change-Version-Filter auf CTL nutzt (Grep V445.7).
            if (previousAvoidGroup != avoidPhase || manualCleared)
            {
                m_CustomTrafficLightsLookup[entity] = ctl;
            }
            syncedCount++;
            
            } // end try
            catch (System.Exception ex)
            {
                // V119.5: Log error but continue processing other entities
                // V445.4 (Audit M-5, gleiche Klasse): volle Exception mit Stacktrace statt nur Message.
                Mod.LogError($"[GW-ERROR] V119: Exception processing Entity[{entity.Index}]: {ex}");
                // V426.86 (C-3): Defensiv avoid clearen (fail-open zu normalem, unkoordiniertem
                // Ampelbetrieb). Sonst konserviert eine WIEDERKEHRENDE Exception den avoid des
                // vorherigen Ticks → Kreuzung permanent blockiert. Best-effort (eigener try-catch,
                // falls der Lookup selbst die Ursache ist). ctl ist hier nicht in Scope → frisch lesen.
                try
                {
                    if (m_CustomTrafficLightsLookup.HasComponent(entity))
                    {
                        var ctlErr = m_CustomTrafficLightsLookup[entity];
                        if (ctlErr.m_AvoidSignalGroup != 0 || ctlErr.m_ManualSignalGroup != 0)
                        {
                            ctlErr.m_AvoidSignalGroup = 0;
                            ctlErr.SetManualSignalGroup(0);
                            m_CustomTrafficLightsLookup[entity] = ctlErr;
                        }
                    }
                }
                catch { /* best-effort; Lookup evtl. selbst defekt */ }
                // Don't re-throw - continue with next entity
            }
        }
        
        // === SUMMARY LOG ===
        if (shouldLogSummary)
        {
            Mod.LogDebug($"[GW-DEBUG] ========== SYNC CYCLE END ========== STATS: synced={syncedCount}, standalone={standaloneCount}, orphaned={skippedNoGroup}, noPhases={skippedNoPhases}, timeWindowSkip={skippedTimeWindow}"); // V442.41: Marker+STATS eine Zeile (s. START)
            Mod.LogDebug($"[GW-DEBUG] DECISIONS: forced={phasesForced}, held={phasesHeld}, released={phasesReleased}");
        }
        
        } // end try
        finally
        {
            // V216: CRITICAL - IsCreated check prevents crash!
            if (entities.IsCreated)
                entities.Dispose();
        }
    }
    
    /// <summary>
    /// V420.92: Helper to add warnings for UI display
    /// </summary>
    private void AddGroupWarning(uint groupId, string warning)
    {
        if (!m_GroupWarnings.ContainsKey(groupId))
        {
            m_GroupWarnings[groupId] = new HashSet<string>();
        }
        m_GroupWarnings[groupId].Add(warning);
    }

    /// <summary>
    /// V426.91 (C-9): Fügt eine LIVE Cycle-Mismatch-Warnung hinzu. Allokiert ein HashSet
    /// nur beim ALLERERSTEN Mismatch einer Gruppe; danach wird es pro Zyklus geleert &amp;
    /// wiederverwendet (siehe Clear-Schleife in ApplySyncToIntersections).
    /// V443.39 (C-1 perf): Struct statt String — keine String-Allokation im Tick-Pfad.
    /// </summary>
    private void AddCycleMismatch(uint groupId, CycleMismatchKey key)
    {
        if (!m_CycleWarnings.TryGetValue(groupId, out var set))
        {
            set = new HashSet<CycleMismatchKey>();
            m_CycleWarnings[groupId] = set;
        }
        set.Add(key);
    }

    /// <summary>
    /// V420.92: Get all warnings for a group (for UI display)
    /// </summary>
    // V420.95: Return read-only view instead of allocating new list
    // V426.91 (C-9): Merge BEIDER Kategorien (Phase-Count + Live-Cycle), damit der bisherige
    // Vertrag erhalten bleibt (vor der Trennung enthielt diese Methode auch Cycle-Warnungen).
    public IReadOnlyCollection<string> GetGroupWarnings(uint groupId)
    {
        bool hasPhase = m_GroupWarnings.TryGetValue(groupId, out var phaseWarnings) && phaseWarnings.Count > 0;
        bool hasCycle = m_CycleWarnings.TryGetValue(groupId, out var cycleWarnings) && cycleWarnings.Count > 0;

        if (hasPhase && hasCycle)
        {
            // Nur in diesem (seltenen) Fall allokieren — beide Kategorien gleichzeitig aktiv.
            // V443.39 (C-1 perf): Cycle-Warnungen werden HIER lazy formatiert (UI-Abruf, selten).
            var combined = new List<string>(phaseWarnings.Count + cycleWarnings.Count);
            combined.AddRange(phaseWarnings);
            foreach (var mismatch in cycleWarnings)
                combined.Add(mismatch.ToWarningString());
            return combined;
        }
        if (hasPhase) return phaseWarnings; // No allocation - return existing collection
        if (hasCycle)
        {
            // V443.39 (C-1 perf): Strings NUR hier erzeugen (UI-Request, nicht im Tick-Pfad)
            var result = new List<string>(cycleWarnings.Count);
            foreach (var mismatch in cycleWarnings)
                result.Add(mismatch.ToWarningString());
            return result;
        }
        return System.Array.Empty<string>(); // Cached empty array, no allocation
    }

    // V445.6 (Qualitaets-Pass, toter Code): HasGroupWarnings (V420.92, Phase-Count ODER Live-Cycle) ENTFERNT —
    // 0 Aufrufer in Backend und TLEFrontend/src (Skript find_dead_members + Grep "HasGroupWarnings("). Die UI
    // nutzt HasCycleWarnings (Banner) und GetGroupWarnings (Texte).

    /// <summary>
    /// V426.91 (C-9): Check ob eine Gruppe AKTUELL eine Cycle-Mismatch-Warnung hat
    /// (Schwelle >25% seit V443.54, vorher 10% — V445.4: Kommentar nachgezogen, Formel-Quelle ComputeCycleWarnings).
    /// Genau diese Semantik braucht der Green-Wave-Panel-Banner — nicht die Phase-Count-
    /// Warnung, die einen anderen Lebenszyklus hat.
    /// </summary>
    public bool HasCycleWarnings(uint groupId)
    {
        return m_CycleWarnings.TryGetValue(groupId, out var cycleWarnings) && cycleWarnings.Count > 0;
    }

    // V445.4 (Audit N-3): ClearGroupWarnings (V420.92/V426.91/V443.41) ENTFERNT — kein Aufrufer in Backend
    // oder Frontend (Vollgrep 2026-10-12, bereits 2026-09-06 so dokumentiert). Warnungen werden ueber
    // DeleteGroup (Remove) und das Dirty-Gate (ComputeCycleWarnings) gepflegt.

    /// <summary>
    /// V420.94: Pre-compute group states to avoid O(n²) iterations.
    /// Called once at the start of ApplySyncToIntersections() - results valid for entire frame.
    ///
    /// CRITICAL: Offset clamping must match original AreAllSmallerOffsetsInSyncPhase exactly!
    /// - V268: Clamp to 80% of REF P1 duration (TL-Ticks since V422.21)
    /// - NO modulo clamping here - the CALLER applies modulo before calling, both sides then
    ///   only need V268 clamping for consistent comparison.
    /// </summary>
    private void PreComputeGroupStates(NativeArray<Entity> allEntities, DynamicBuffer<SyncGroup> groups, int currentGameHour)
    {
        // Clear caches (reuse dictionaries, no new allocations)
        m_GroupStateCache.Clear();
        m_GroupDataCache.Clear();

        // === PASS 1: Cache per-group data (refP1Duration, maxCycleDuration, refOffset) ===
        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;

            // V442.45: Zeitfenster-inaktive Gruppen NICHT cachen. Ihre Entities werden in der
            // Hauptschleife uebersprungen (Z. 1101-1114 continue), aber ohne diesen Guard
            // zaehlt PASS 2 sie bei AllNonRefReady mit — eine inaktive Entity in Phase P2
            // blockiert AllNonRefReady DAUERHAFT fuer alle aktiven Entities der Gruppe.
            // Indem die Gruppe nicht im Cache steht, ueberspringt PASS 2 ihre Entities
            // automatisch (m_GroupStateCache.TryGetValue → false → continue).
            if (!groups[g].IsActiveAtHour(currentGameHour))
                continue;

            uint refP1Duration = GetReferenceP1Duration(groupId);
            uint maxCycleDuration = GetMaxCycleDurationInGroup(groupId); // V443.56 (H2)
            ushort refOffset = GetReferenceOffset(groupId);

            m_GroupDataCache[groupId] = (refP1Duration, maxCycleDuration, refOffset);

            m_GroupStateCache[groupId] = new GroupStateCache
            {
                AllNonRefReady = true,        // Assume true, set false if any not ready
                MinOffsetNotInP1 = ushort.MaxValue, // Assume all in P1
                MemberCount = 0,
                RefAtPhaseBeforeSync = false,  // V422.24b
                AllSameOffsetMinReady = true   // V426.101: Assume true, set false if any same-offset entity not min-ready
            };
        }

        // === PASS 2: Single pass over all entities ===
        for (int i = 0; i < allEntities.Length; i++)
        {
            Entity entity = allEntities[i];

            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;

            var ctl = m_CustomTrafficLightsLookup[entity];

            if (!ctl.IsGreenWaveMember()) // V447.0 (O-1): Formel-Quelle
                continue;

            uint groupId = ctl.m_SyncGroupId;

            if (!m_GroupStateCache.TryGetValue(groupId, out var cache))
                continue;

            cache.MemberCount++;

            bool isReference = m_GroupReferences.ContainsKey(groupId) &&
                               m_GroupReferences[groupId] == entity;

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
            {
                m_GroupStateCache[groupId] = cache;
                continue;
            }

            if (!m_SyncStates.TryGetValue(entity, out SyncState state))
            {
                m_GroupStateCache[groupId] = cache;
                continue;
            }

            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount);
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);

            // V422.24b: Track ob REF an phaseBeforeSync steht
            if (isReference && currentPhase == phaseBeforeSync)
            {
                cache.RefAtPhaseBeforeSync = true;
                m_GroupStateCache[groupId] = cache;
            }

            // === AllNonRefReady check (for AreAllOthersReady) ===
            // V422.24: AUCH UNSYNCED/RUSHING_TO_P1/BARRIER Entities zählen als "nicht bereit"!
            // Ohne dies ignoriert AllNonRefReady Entities die noch zu phaseBeforeSync rennen,
            // und REF läuft allein in P1 bevor Non-REF ankommt.
            if (!isReference)
            {
                if (state == SyncState.BARRIER || state == SyncState.UNSYNCED || state == SyncState.RUSHING_TO_P1)
                {
                    // Noch unterwegs oder im Alignment → definitiv nicht bereit
                    cache.AllNonRefReady = false;
                }
                else if (state == SyncState.SYNCED || state == SyncState.READY_FOR_SYNC)
                {
                    // V443.51 (A2 Stelle 2/5): IsOngoingInPhase statt CSG-only fuer syncPhase-
                    // Check — eine Entity im Uebergang AUS P1 (CSG noch == syncPhase, State !=
                    // Ongoing) zaehlt nicht mehr als "in P1 = bereit".
                    bool isReady = (currentPhase == phaseBeforeSync || IsOngoingInPhase(entity, syncPhase));
                    if (!isReady)
                    {
                        cache.AllNonRefReady = false;
                    }
                }
            }

            // === V426.101: AllSameOffsetMinReady check (Same-Offset Min-Duration-Gate) ===
            // Erweitert die reine Positions-Prüfung von AllNonRefReady um den Mindestdauer-Check —
            // aber NUR für relative-Offset-0 Entities (inkl. REF). Eine Offset-0-Kreuzung gilt erst
            // als "wechselbereit" wenn sie an phaseBeforeSync steht UND ihre Mindestdauer abgelaufen
            // ist (ctl.m_Timer >= min) ODER bereits in syncPhase ist. So werden schnelle Geschwister
            // an phaseBeforeSync gehalten bis die langsamste Offset-0-Kreuzung (längste Min) auch
            // wechselbereit ist → gemeinsamer P1-Eintritt (innerhalb des ~1-Bucket-Bodens).
            //
            // WICHTIG (Mixed-Offset): Offset>0 Entities sind hier AUSGESCHLOSSEN. Sie haben Offset-
            // Puffer und laufen über den offsetReached-Pfad (SYNCED_OTHER_WAIT_OFFSET/-GO in
            // ApplySyncToIntersections — V445.4: Zeilen-Ref entfernt). Würden wir sie einbeziehen,
            // wartete der REF auf deren Mindestdauer obwohl sie ohnehin noch 12-16s Offset halten →
            // unnötig später P1-Eintritt für die ganze Kette.
            {
                var groupDataMin = m_GroupDataCache[groupId];
                bool isSameOffsetAsRef = ctl.m_CycleOffsetSeconds <= groupDataMin.refOffset; // rel. Offset 0
                if (isSameOffsetAsRef)
                {
                    if (state == SyncState.BARRIER || state == SyncState.UNSYNCED || state == SyncState.RUSHING_TO_P1)
                    {
                        // Noch im Alignment/Realignment → definitiv nicht wechselbereit (spiegelt AllNonRefReady)
                        cache.AllSameOffsetMinReady = false;
                    }
                    else
                    {
                        bool minReady;
                        // V443.51 (A2 Stelle 3/5): IsOngoingInPhase — Kommentar "Wirklich in P1
                        // (Ongoing)" war FALSCH (CSG-only, Entity konnte im Uebergang sein).
                        // Jetzt WAHR: nur Ongoing zaehlt.
                        if (IsOngoingInPhase(entity, syncPhase))
                        {
                            minReady = true;
                        }
                        else if (currentPhase == phaseBeforeSync && phaseBeforeSync >= 1 && phaseBeforeSync <= phaseCount)
                        {
                            // m_Timer = Zeit in aktueller Phase (State Machine inkrementiert in Ongoing,
                            // nullt bei Phasenwechsel — derselbe Wert wie Safety-Timeout & Dashboard).
                            // m_MinimumDuration == 0 → m_Timer >= 0 immer true → kein Hold (kein Regress).
                            ushort minDur = phaseBuffer[phaseBeforeSync - 1].m_MinimumDuration;
                            minReady = ctl.m_Timer >= minDur;
                        }
                        else
                        {
                            // Weder an phaseBeforeSync noch in syncPhase → noch unterwegs, nicht bereit
                            minReady = false;
                        }
                        if (!minReady)
                            cache.AllSameOffsetMinReady = false;
                    }
                }
            }

            // === MinOffsetNotInP1 check (for AreAllSmallerOffsetsInSyncPhase) ===
            // V420.91: Check SYNCED, READY_FOR_SYNC, and RUSHING_TO_P1
            if (!isReference &&
                (state == SyncState.SYNCED || state == SyncState.READY_FOR_SYNC || state == SyncState.RUSHING_TO_P1))
            {
                // V443.54 (B-iii): Entity im Uebergang NACH P1 (committed, State!=Ongoing,
                // Next==syncPhase) zaehlt als "in P1 oder unterwegs" → blockiert NICHT die
                // naechste Offset-Stufe. Ohne dies wartet die groessere Stufe bis zu
                // m_GwTransitionTicks (V443.55: 4+ECT) auf die kleinere. Mit Bucket-Sync
                // (+1 Slot) reduziert sich das auf 4 Frames statt einem vollen Uebergang.
                if (currentPhase != syncPhase && !IsCommittedToPhase(entity, syncPhase))
                {
                    var groupData = m_GroupDataCache[groupId];

                    ushort entityAbsOffset = ctl.m_CycleOffsetSeconds;
                    ushort entityRelOffset = (entityAbsOffset > groupData.refOffset)
                        ? (ushort)(entityAbsOffset - groupData.refOffset)
                        : (ushort)0;

                    // V268: Clamp to 80% of REF P1 duration (TL-Ticks since V422.21)
                    if (entityRelOffset > 0 && groupData.refP1Duration > 0)
                    {
                        // V422.21: Beide Seiten in TL-Ticks
                        uint safeMaxOffset = groupData.refP1Duration * 80 / 100;
                        if (safeMaxOffset < 5)
                            safeMaxOffset = 5;

                        if (entityRelOffset > safeMaxOffset)
                            entityRelOffset = (ushort)safeMaxOffset;
                    }

                    if (entityRelOffset < cache.MinOffsetNotInP1)
                        cache.MinOffsetNotInP1 = entityRelOffset;
                }
            }

            m_GroupStateCache[groupId] = cache;
        }
    }

    /// <summary>
    /// Gets the maximum cycle duration among all intersections in a group.
    /// This is used as the sync period - all intersections sync to this.
    /// </summary>
    private uint GetMaxCycleDurationInGroup(uint groupId)
    {
        // V443.56 (H2): Gruppen-Index statt allEntities — O(M) statt O(E).
        uint maxDuration = 0;
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            uint cycleDuration = 0;
            for (int p = 0; p < phaseBuffer.Length; p++)
            {
                cycleDuration += GwPhaseTicks(phaseBuffer[p]); // V443.52 (C1)
            }
            if (cycleDuration > maxDuration)
                maxDuration = cycleDuration;
        }
        return maxDuration;
    }

    /// <summary>
    /// V426.91 (C-9, Red-Team-Fix): Berechnet die Cycle-Mismatch-Warnungen (>10%) für ALLE Gruppen,
    /// UNABHÄNGIG vom Zeitfenster. Der Mismatch ist eine STATISCHE Konfigurations-Eigenschaft (hängt nur
    /// von den Phasen-Durations der Mitglieder ab, NICHT von der Uhrzeit). Die ursprüngliche Inline-
    /// Berechnung saß HINTER dem Time-Window-`continue` in ApplySyncToIntersections → bei gerade inaktiver
    /// Gruppe (!m_AlwaysActive, Uhrzeit außerhalb aller Fenster) wurde sie nie erreicht und der Banner
    /// fälschlich versteckt. Dieser separate NUR-LESENDE Pass entkoppelt die Warnung von der Sync-
    /// Ausführung (Green-Wave-Logik unberührt) und füllt m_CycleWarnings frisch pro Sync-Zyklus.
    /// Semantik identisch zur Inline-Berechnung in ApplySyncToIntersections (V445.4: Kommentar nachgezogen —
    /// hier stand noch "(min+max)/2-Summe" und ">10%"): gleiche Zyklusformel GwPhaseTicks (V443.52 C1,
    /// Min+1+Uebergang), gleiches GetMaxCycleDurationInGroup, gleicher >25%-Schwellwert (V443.54), gleicher
    /// Warntext, gleiche &gt;=2-Phasen-Voraussetzung (V119.1).
    /// </summary>
    private void ComputeCycleWarnings(DynamicBuffer<SyncGroup> groups) // V443.56 (H2)
    {
        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;
            uint maxCycleDuration = m_GroupDataCache.TryGetValue(groupId, out var gdR2)
                ? gdR2.maxCycleDuration
                : GetMaxCycleDurationInGroup(groupId);
            if (maxCycleDuration == 0) continue;

            var members = GetGroupMembers(groupId);
            for (int i = 0; i < members.Count; i++)
            {
                var entity = members[i];
                if (!m_CustomPhaseDataLookup.HasBuffer(entity)) continue;

                var phaseBuffer = m_CustomPhaseDataLookup[entity];
                if (phaseBuffer.Length < 2) continue;

                uint ownCycleDuration = 0;
                for (int p = 0; p < phaseBuffer.Length; p++)
                    ownCycleDuration += GwPhaseTicks(phaseBuffer[p]);
                if (ownCycleDuration == 0) continue;

                float cycleDiff = (float)System.Math.Abs((int)ownCycleDuration - (int)maxCycleDuration) / maxCycleDuration;
                if (cycleDiff > 0.25f)
                    AddCycleMismatch(groupId, new CycleMismatchKey(ownCycleDuration, maxCycleDuration, cycleDiff));
            }
        }
    }

    // ==================== V91 COORDINATED SYNC HELPERS ====================
    
    /// <summary>
    /// Triggers a re-sync for all entities in a group.
    /// Called when cycle duration changes (self-healing).
    /// Goes back to BARRIER to ensure proper alignment.
    /// </summary>
    private void TriggerGroupResync(uint groupId) // V443.56 (H2): Index statt allEntities
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            m_SyncStates[entity] = SyncState.BARRIER;
            m_ForceReleaseGraceUntil.Remove(entity);
        }

        // V422.31: GoTimestamp resetten — ohne dies nutzt Non-REF mit Offset den alten
        // Timestamp und berechnet timeSinceRefP1 als riesigen Wert → sofortiger P1-Eintritt
        // ohne auf REF zu warten. ForceGroupResync tat dies bereits, TriggerGroupResync fehlte.
        SetGroupGoTimestamp(groupId, 0);

        m_CycleWarningsDirty = true; // V443.41: Resync-Ursachen (Zyklusaenderung, Safety-Timeout) => Warnungen neu

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-DEBUG] Group[{groupId}] re-sync triggered - all entities set to BARRIER"); // V426.115: Guards gegen String-Interpolation GC-Druck
    }

    /// <summary>
    /// Checks if all entities in a group are OUT of the sync phase (P1).
    /// Used in BARRIER state to ensure everyone is aligned before starting sync.
    /// </summary>
    private bool AreAllOutOfSyncPhase(uint groupId, byte syncPhase) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (m_TrafficLightsLookup.HasComponent(entity))
            {
                var trafficLights = m_TrafficLightsLookup[entity];
                if (trafficLights.m_CurrentSignalGroup == syncPhase)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// V443.53 (Option D): Setzt Non-REF-Entities auf Bucket (REF+1)%16.
    /// Laeuft auf dem Main-Thread in UpdateSync, VOR dem PTLS-Job-Schedule.
    /// V445.4 (Audit M-1): Die Moves gehen per EntityCommandBuffer ueber den EndFrameBarrier statt per
    /// EntityManager.SetSharedComponent. Der direkte Aufruf war ein Structural Change MITTEN in der
    /// GameSimulation-Phase und erzwang das Complete ALLER in Flight befindlichen Sim-Jobs (Sync-Point) —
    /// bei jedem Dirty-Trigger (Beitritt/Austritt/Offset/REF-Wechsel/Load) und zusaetzlich alle 150
    /// UpdateSyncs, sobald ein Mitglied nicht im Zielbucket stand. Der V443.53-Kommentar begruendete die
    /// Sicherheit nur mit dem PTLS-Job (EndFrameBarrier-Complete), nicht mit den uebrigen Sim-Jobs.
    /// Vanilla setzt UpdateFrame selbst per ECB (Decomp UpdateGroupSystem.cs:358/446,
    /// m_CommandBuffer.SetSharedComponent). Playback hier: EndFrameBarrier.OnUpdate am ANFANG des naechsten
    /// MainLoop (SystemOrder.cs:49 UpdateBefore&lt;EndFrameBarrier&gt;(MainLoop)) nach producerHandle.Complete()
    /// — dort liegt der Sync-Point ohnehin. Zwischen diesem Aufruf (LateUpdate/Sim-Tick) und dem Playback
    /// laeuft kein CleanUpSystem (Cleanup-Phase liegt VOR dem LateUpdate: GameManager.Update =&gt; MainLoop,
    /// UI, Cleanup; GameManager.LateUpdate =&gt; Simulation), eine hier gesehene Entity wird also vorher nicht
    /// zerstoert; Deleted/Destroyed/Temp sind seit V445.4 (M-2) aus der Query ausgeschlossen. ECB-Erzeugung
    /// ist in diesem Kontext erlaubt: AllowBarrier&lt;EndFrameBarrier&gt; (MainLoop, nach den Modification-
    /// Phasen) gibt den SafeCommandBufferSystem frei, gesperrt wird er erst wieder in seinem eigenen OnUpdate.
    /// 1 Frame Latenz ist fuer den 64-Frame-Takt irrelevant; m_BucketSyncDirty ist nach dem Aufruf false,
    /// der 150er-Fallback sieht den Move beim naechsten Mal vollzogen (und ein doppelter Set ist idempotent).
    /// Lookup-Refresh und die Zwei-Phasen-Liste entfallen — kein Structural Change mehr in diesem Frame.
    /// Der geaenderte Bucket wird im Save persistiert (UpdateFrame : ISerializable).
    /// Vanilla (UpdateGroupSystem) fasst den Wert danach NIE an (Query nur Created-Chunks).
    /// </summary>
    private void EnforceBucketInvariant(DynamicBuffer<SyncGroup> groups, int currentGameHour) // V443.56 (H2); V445.7: Stunde als Parameter
    {
        int queuedMoves = 0;
        bool hasCommandBuffer = false;
        EntityCommandBuffer commandBuffer = default;

        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;
            // V445.7: currentGameHour kommt vom Aufrufer (ApplySyncToIntersections hat sie bereits) statt je Gruppe neu
            // aus dem TimeSystem — dieselbe Stunde fuer alle Gruppen eines Laufs (Muster PreComputeGroupStates).
            if (!groups[g].IsActiveAtHour(currentGameHour))
                continue;

            if (!m_GroupReferences.ContainsKey(groupId))
                continue;

            Entity refEntity = m_GroupReferences[groupId];
            if (!EntityManager.HasComponent<Game.Simulation.UpdateFrame>(refEntity))
                continue;

            uint refBucket = EntityManager.GetSharedComponent<Game.Simulation.UpdateFrame>(refEntity).m_Index;
            uint targetBucket = (refBucket + 1) % 16;

            var members = GetGroupMembers(groupId);
            for (int i = 0; i < members.Count; i++)
            {
                Entity entity = members[i];
                if (entity == refEntity) continue;
                if (!EntityManager.HasComponent<Game.Simulation.UpdateFrame>(entity)) continue;

                uint currentBucket = EntityManager.GetSharedComponent<Game.Simulation.UpdateFrame>(entity).m_Index;
                if (currentBucket != targetBucket)
                {
                    if (!hasCommandBuffer)
                    {
                        commandBuffer = m_EndFrameBarrier.CreateCommandBuffer();
                        hasCommandBuffer = true;
                    }
                    commandBuffer.SetSharedComponent(entity, new Game.Simulation.UpdateFrame(targetBucket));
                    queuedMoves++;
                }
            }
        }

        if (queuedMoves > 0 && Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[GW-V443.53] Bucket-Sync: {queuedMoves} entities queued for REF+1 bucket (ECB, playback next frame — V445.4)");
    }

    /// <summary>
    /// V119.3b: Safely gets the current phase of an entity with bounds checking.
    /// Returns 1 if phase is invalid (0 or > phaseCount).
    /// This prevents issues when phases are deleted while sync is active.
    /// </summary>
    private byte GetSafeCurrentPhase(Entity entity, int phaseCount)
    {
        if (!m_TrafficLightsLookup.HasComponent(entity))
            return 1;
        
        var trafficLights = m_TrafficLightsLookup[entity];
        byte phase = trafficLights.m_CurrentSignalGroup;
        
        // Validate bounds
        if (phase == 0 || phase > phaseCount)
        {
            return 1; // Reset to P1 if invalid
        }

        return phase;
    }

    /// <summary>
    /// V443.51: "Gruen in Phase p" = CSG == p UND State == Ongoing. CSG bleibt waehrend
    /// Ending+Changing+Beginning (m_GwTransitionTicks, V443.55: 4+ECT) auf der ALTEN Phase,
    /// obwohl die Lanes seit dem Ending-Commit rot/gelb sind. CSG-only-Reads hielten
    /// Offset-0-Non-REFs die gesamte Spanne laenger in P1 (Log 2026-09-08: 3,4/4,3 Ticks
    /// P1-Exit-Versatz) und zaehlten eine Kreuzung im Uebergang AUS P1 als "bereit fuer P1"
    /// (n=2-Gegenphase). NUR fuer "in P1"-Reads an den 5 markierten Stellen.
    /// Zweig-Einstiege (isInSyncPhase/isAtPhaseBeforeSync) und phaseBeforeSync-Reads
    /// bleiben CSG-basiert: Uebergang AUS Pn = committed nach P1 = GO-Signal.
    /// </summary>
    private bool IsOngoingInPhase(Entity e, byte phase)
    {
        if (!m_TrafficLightsLookup.HasComponent(e))
            return false;
        var tl = m_TrafficLightsLookup[e];
        return tl.m_CurrentSignalGroup == phase
            && tl.m_State == Game.Net.TrafficLightState.Ongoing;
    }

    /// <summary>
    /// V443.52 (Paket B-i): "Wechsel NACH Phase p ist committed" — State != Ongoing
    /// und NextSignalGroup == p. Ab Ending ist der Wechsel unumkehrbar (CSM Beginning-
    /// Zweig fragt GetNextSignalGroup nicht mehr ab). Wird fuer goTimestamp genutzt:
    /// der Commit-Zeitpunkt ist m_GwTransitionTicks (V443.55: 4+ECT) VOR dem Ongoing-
    /// Eintritt. Offset-Non-REFs brauchen dieselben Ticks → Differenz = Offset ± 1
    /// statt Offset + 3.
    /// </summary>
    private bool IsCommittedToPhase(Entity e, byte phase)
    {
        if (!m_TrafficLightsLookup.HasComponent(e))
            return false;
        var tl = m_TrafficLightsLookup[e];
        return tl.m_State != Game.Net.TrafficLightState.Ongoing
            && tl.m_NextSignalGroup == phase;
    }

    /// <summary>
    /// V426.83 (Audit A-3): Zentrale Ableitung der Sync-Phase (1-basiert).
    /// V443.13 DESIGN-ENTSCHEIDUNG (vormals Hotfix, jetzt vollstaendige Loesung):
    /// Sync-Phase ist IMMER Phase 1. m_SyncPhaseIndex hat keinen legitimen Use-Case
    /// ausser 0: keine UI zum Aendern, Setter SetSyncPhaseIndex wird an allen 5 Stellen
    /// mit 0 aufgerufen (Grep 2026-09-09), Deserialize heilt non-zero auf 0, die alten
    /// V426.83-Swap/Delete-Remaps (die den Deadlock erzeugten) sind entfernt.
    /// Dreifach gesichert: (1) kein Setter erzeugt non-zero, (2) Deserialize heilt,
    /// (3) dieser Hardcode ignoriert den Wert selbst bei Korruption.
    /// </summary>
    private static byte GetEffectiveSyncPhase(in CustomTrafficLights ctl, int phaseCount)
    {
        // V443.13: ALWAYS P1 — the sync phase is positional, not content-bound.
        // phaseCount parameter kept for signature compatibility (callers pass it).
        return 1;
    }
    
    /// <summary>
    /// Checks if all non-reference entities in a group are ready for sync.
    /// "Ready" means they are at phaseBeforeSync (waiting to enter P1).
    /// NOT just the state - we check ACTUAL PHASE!
    /// </summary>
    private bool AreAllOthersReady(uint groupId) // V443.56 (H2): toter Parameter entfernt
    {
        // V420.94: Use pre-computed cache instead of iterating all entities
        if (m_GroupStateCache.TryGetValue(groupId, out var cache))
        {
            return cache.AllNonRefReady;
        }

        // Fallback: Group not in cache (shouldn't happen)
        return true;
    }
    
    /// <summary>
    /// Checks if all non-reference entities are currently IN the sync phase (P1).
    /// Used to verify SYNC COMPLETE - everyone must actually BE in P1!
    /// </summary>
    private bool AreAllOthersInSyncPhase(uint groupId, Entity referenceEntity) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (entity == referenceEntity) continue;

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
                return false;

            var ctl = m_CustomTrafficLightsLookup[entity];
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount);
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount);

            if (currentPhase != syncPhase)
                return false;
        }
        return true;
    }
    
    // V422.28: AreAnyOthersWaiting entfernt (unused seit V422.24)

    /// <summary>
    /// Checks if any OTHER entity (non-reference) is currently at their phaseBeforeSync.
    /// Used by REF in SYNCED mode to know if it should rush to its own phaseBeforeSync.
    /// This checks ACTUAL PHASE, not just state - works for SYNCED entities!
    /// </summary>
    private bool AreAnyOthersAtPhaseBeforeSync(uint groupId, Entity referenceEntity) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (entity == referenceEntity) continue;

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            var ctl = m_CustomTrafficLightsLookup[entity];
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount);
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount);

            // V278 FIX: Check BOTH phaseBeforeSync AND syncPhase!
            // V443.51 (A2 Stelle 4/5): IsOngoingInPhase fuer syncPhase
            if (currentPhase == phaseBeforeSync || IsOngoingInPhase(entity, syncPhase))
                return true;
        }
        return false;
    }
    
    // V451.1 (Polish): verwaistes zweites <summary> ("Checks if all OTHER non-reference entities ... siblings are ready")
    // entfernt — es beschrieb den Sibling-Ready-Check, der mit V259 aus dem Sync-Pfad fiel (s. "V259 FIX: REMOVED
    // allSiblingsReady check" in ApplySyncToIntersections); die Methode dazu gibt es nicht mehr.
    /// <summary>
    /// Checks if the reference entity for a group is ready (waiting for others).
    /// </summary>
    private bool IsReferenceReady(uint groupId) // V443.56 (H2): toter Parameter entfernt
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return false;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_SyncStates.ContainsKey(refEntity))
            return false;
        
        SyncState state = m_SyncStates[refEntity];
        
        // Reference is ready if it's waiting or at ready state
        // OR if it's SYNCED and currently at phase before P1 (continuous sync)
        if (state == SyncState.WAITING_FOR_OTHERS || state == SyncState.READY_FOR_SYNC)
            return true;
        
        if (state == SyncState.SYNCED)
        {
            // In SYNCED mode, check if reference is at phase before P1
            if (m_TrafficLightsLookup.HasComponent(refEntity) &&
                m_CustomPhaseDataLookup.HasBuffer(refEntity))
            {
                var ctl = m_CustomTrafficLightsLookup[refEntity];
                var phaseBuffer = m_CustomPhaseDataLookup[refEntity];
                
                int phaseCount = phaseBuffer.Length;
                byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
                byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
                byte currentPhase = GetSafeCurrentPhase(refEntity, phaseCount); // V119.3b: Safe access
                
                // V110: Ready if:
                // 1. At phaseBeforeSync (waiting)
                // 2. Truly in syncPhase/P1 (Ongoing, not transitioning out)
                // 3. Already PAST P1 (P2, P3, etc.) — V274 below
                // V443.51 (A2 Stelle 5/5): IsOngoingInPhase — Kommentar "Truly ... Ongoing,
                // not transitioning out" war FALSCH (CSG-only). Jetzt WAHR.
                if (currentPhase == phaseBeforeSync || IsOngoingInPhase(refEntity, syncPhase))
                {
                    return true;
                }
                
                // V274 FIX: Check if past syncPhase - handle wrap-around
                if (syncPhase < phaseBeforeSync)
                {
                    // Normal case
                    if (currentPhase > syncPhase && currentPhase < phaseBeforeSync)
                    {
                        return true;
                    }
                }
                else
                {
                    // Wrap-around case
                    if (currentPhase > syncPhase || currentPhase < phaseBeforeSync)
                    {
                        return true;
                    }
                }
            }
        }
        
        return false;
    }
    
    /// <summary>
    /// Checks if the reference entity is currently AT its phaseBeforeSync (waiting point).
    /// Used by non-reference entities to know if they should rush to their own waiting point.
    /// This is specifically checking if REF is WAITING, not just "ready".
    /// </summary>
    private bool IsReferenceAtPhaseBeforeSync(uint groupId) // V443.56 (H2): toter Parameter entfernt
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return false;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_TrafficLightsLookup.HasComponent(refEntity) ||
            !m_CustomPhaseDataLookup.HasBuffer(refEntity) ||
            !m_CustomTrafficLightsLookup.HasComponent(refEntity))
            return false;
        
        var ctl = m_CustomTrafficLightsLookup[refEntity];
        var phaseBuffer = m_CustomPhaseDataLookup[refEntity];
        
        int phaseCount = phaseBuffer.Length;
        byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
        byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
        byte currentPhase = GetSafeCurrentPhase(refEntity, phaseCount); // V119.3b: Safe access
        
        // REF is at waiting point if at phaseBeforeSync
        return currentPhase == phaseBeforeSync;
    }
    
    /// <summary>
    /// V114: Checks if the reference entity is currently IN the sync phase (P1).
    /// Used to coordinate P1 exit - non-REF entities should not leave P1 before REF does!
    /// V443.51 (A2 Stelle 1/5): IsOngoingInPhase statt CSG-only — CSG bleibt waehrend des
    /// gesamten Uebergangs (m_GwTransitionTicks, V443.55: 4+ECT) auf der alten Phase;
    /// CSG-only hielt Non-REFs die volle Spanne ueber den REF-Exit hinaus in P1.
    /// </summary>
    private bool IsReferenceInSyncPhase(uint groupId)
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return false;

        Entity refEntity = m_GroupReferences[groupId];

        if (!m_CustomTrafficLightsLookup.HasComponent(refEntity) ||
            !m_CustomPhaseDataLookup.HasBuffer(refEntity))
            return false;

        var ctl = m_CustomTrafficLightsLookup[refEntity];
        var phaseBuffer = m_CustomPhaseDataLookup[refEntity];

        int phaseCount = phaseBuffer.Length;
        byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)

        // V443.51: CSG == syncPhase UND State == Ongoing (nicht im Uebergang)
        return IsOngoingInPhase(refEntity, syncPhase);
    }
    
    /// <summary>
    /// V211: Updates group references to always use the entity with the LOWEST OFFSET.
    /// This replaces the old "first entity encountered" logic which was arbitrary.
    /// 
    /// Benefits:
    /// - Entity with offset=0 automatically becomes reference
    /// - Changing offset automatically changes who is reference
    /// - No need for manual up/down arrows to reorder
    /// - UI and backend now agree on who is reference
    /// V449.0: Nur Mitglieder mit >= 2 Phasen sind Kandidaten (Spiegel des V119.1-Gates der Hauptschleife;
    /// Begruendung in der Schleife). Eine phasenlose Referenz blockierte die gesamte Gruppe.
    /// </summary>
    private void UpdateGroupReferencesBasedOnOffset(DynamicBuffer<SyncGroup> groups)
    {
        // V443.56 (H2): Gruppen-Index statt allEntities — O(G×M) statt O(G×E).
        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;
            Entity bestCandidate = Entity.Null;
            ushort lowestOffset = ushort.MaxValue;
            int lowestEntityIndex = int.MaxValue; // Tie-breaker for same offset

            var members = GetGroupMembers(groupId);
            for (int i = 0; i < members.Count; i++)
            {
                var entity = members[i];

                // V449.0 (User-Report 2026-10 "Ampeln verschwinden bei GW"; Analyse workspace/2026-10-13/
                // GW_0Phase_Collision_Analysis.md): Mitglieder mit < 2 Phasen sind KEIN Referenz-Kandidat —
                // Spiegel des V119.1-Gates der Hauptschleife (ApplySyncToIntersections: Length == 0 / < 2 =>
                // skippedNoPhases, continue). Vorher gewann eine 0-Phasen-Kreuzung (CustomPhase gesetzt, GW
                // beigetreten, noch keine Phase angelegt — oder alle Phasen geloescht) mit Default-Offset 0 die
                // Wahl. Folge [SICHER]: Die Referenz wird in der Hauptschleife uebersprungen und landet nie in
                // m_SyncStates (IsReferenceReady immer false); ihr phaseBeforeSync ist 0 und damit nie ein
                // CurrentSignalGroup (IsReferenceAtPhaseBeforeSync immer false); AreAllOutOfSyncPhase und
                // IsOngoingInPhase lesen TrafficLights.m_CurrentSignalGroup — den Vanilla-Signaltakt, mit dem
                // eine phasenlose Kreuzung weiterlaeuft. Die Non-REFs haengen je nach Pfad in BARRIER/UNSYNCED
                // fest oder koppeln sich an diesen Fremd-Takt: keine Synchronisation. Sind ALLE Mitglieder unter
                // 2 Phasen, bleibt bestCandidate Entity.Null (Guard unten) und die bisherige Referenz stehen —
                // wie bei einer leeren Gruppe; die Hauptschleife synct dann ohnehin niemanden. Fuer Gruppen, deren
                // Mitglieder alle >= 2 Phasen haben, bit-identisch. Der Lookup ist hier frisch (Refresh in
                // UpdateSync vor ApplySyncToIntersections, kein Structural Change dazwischen — dieselbe Lookup
                // traegt die Hauptschleife direkt danach).
                if (!m_CustomPhaseDataLookup.HasBuffer(entity) || m_CustomPhaseDataLookup[entity].Length < 2)
                    continue;

                var ctl = m_CustomTrafficLightsLookup[entity];

                if (ctl.m_CycleOffsetSeconds < lowestOffset ||
                    (ctl.m_CycleOffsetSeconds == lowestOffset && entity.Index < lowestEntityIndex))
                {
                    lowestOffset = ctl.m_CycleOffsetSeconds;
                    lowestEntityIndex = entity.Index;
                    bestCandidate = entity;
                }
            }

            if (bestCandidate != Entity.Null)
            {
                Entity currentRef = m_GroupReferences.ContainsKey(groupId) ? m_GroupReferences[groupId] : Entity.Null;

                if (currentRef != bestCandidate)
                {
                    m_GroupReferences[groupId] = bestCandidate;

                    // V211: Reference changed! Reset all entities in this group to BARRIER
                    for (int i = 0; i < members.Count; i++)
                    {
                        var entity = members[i];
                        if (m_SyncStates.ContainsKey(entity))
                        {
                            m_SyncStates[entity] = SyncState.BARRIER;
                        }
                        m_ForceReleaseGraceUntil.Remove(entity);
                    }

                    // Also reset GoTimestamp
                    SetGroupGoTimestamp(groupId, 0);
                    m_BucketSyncDirty = true; // V443.53: neuer REF → neue Buckets

                    if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V211] Group[{groupId}] reference changed: Entity[{(currentRef != Entity.Null ? currentRef.Index.ToString() : "none")}] -> Entity[{bestCandidate.Index}] (offset={lowestOffset}s) - TRIGGERING RE-SYNC!"); // V426.115: Guards gegen String-Interpolation GC-Druck
                }
            }
        }
    }

    /// <summary>
    /// V211: Gets the offset of the reference entity for a group.
    /// Used to calculate relative offsets.
    /// </summary>
    private ushort GetReferenceOffset(uint groupId)
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return 0;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_CustomTrafficLightsLookup.HasComponent(refEntity))
            return 0;
        
        var refCtl = m_CustomTrafficLightsLookup[refEntity];
        return refCtl.m_CycleOffsetSeconds;
    }
    
    /// <summary>
    /// V268: Gets the duration of the Reference's sync phase (P1).
    /// Used to clamp offsets that would exceed P1 duration.
    /// </summary>
    private uint GetReferenceP1Duration(uint groupId)
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return 0;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_CustomTrafficLightsLookup.HasComponent(refEntity) ||
            !m_CustomPhaseDataLookup.HasBuffer(refEntity))
            return 0;
        
        var refCtl = m_CustomTrafficLightsLookup[refEntity];
        var phaseBuffer = m_CustomPhaseDataLookup[refEntity];
        
        // Get the sync phase (P1)
        // V426.83 (Audit A-3): geklemmt statt return 0 — konsistent mit der Hauptschleife,
        // die bei ungültigem Index effektiv Phase 1 synct. Vorher lieferte ein staler Index
        // Duration 0 → der Offset-Clamp fiel fälschlich auf das 5-Tick-Minimum zurück.
        if (phaseBuffer.Length == 0)
            return 0;
        int syncPhaseIndex = GetEffectiveSyncPhase(refCtl, phaseBuffer.Length) - 1; // 0-indexed
        
        // V443.52 (C1): Reale P1-Gruen-Dauer = Min+1 (Festzeit A1). Fuer den Offset-Clamp
        // (80% von P1-Gruen) — die alte (Min+Max)/2 erlaubte bei Default-Max=300 absurde Offsets.
        var p1Phase = phaseBuffer[syncPhaseIndex];
        uint p1Duration = (uint)p1Phase.m_MinimumDuration + 1;
        
        return p1Duration;
    }
    
    /// <summary>
    /// V272: Anti-Bunching - Checks if all SYNCED intersections with SMALLER offset are already in P1.
    /// 
    /// This prevents "bunching" where all intersections go into P1 simultaneously when their
    /// offset time is reached, ignoring the staggered timing that offsets are meant to provide.
    /// 
    /// KEY IMPROVEMENT over V267/V270:
    /// - Only checks SYNCED intersections!
    /// - BARRIER/UNSYNCED/RUSHING intersections are IGNORED
    /// - This prevents deadlocks where we wait for intersections that can't enter P1 yet
    /// 
    /// Example without this fix:
    /// - REF enters P1 at tick 0
    /// - At tick 30: K2 (offset 5), K3 (offset 10), K4 (offset 15) ALL have offset reached
    /// - Without anti-bunching: All go simultaneously!
    /// - With anti-bunching: K2 goes first, then K3, then K4
    /// </summary>
    private bool AreAllSmallerOffsetsInSyncPhase(uint groupId, ushort myRelativeOffset, Entity callingEntity) // V443.56 (H2): toter Parameter entfernt
    {
        // V420.94: Use pre-computed cache instead of iterating all entities
        //
        // Logic: minOffsetNotInP1 is the smallest offset whose entity is NOT in P1.
        // If myRelativeOffset >= minOffsetNotInP1, then there exists an entity with
        // smaller offset that is not in P1 → return false.
        // If myRelativeOffset < minOffsetNotInP1, all smaller offsets are in P1 → return true.
        // If minOffsetNotInP1 == ushort.MaxValue, all entities are in P1 → return true.

        if (myRelativeOffset == 0)
            return true;

        if (m_GroupStateCache.TryGetValue(groupId, out var cache))
        {
            // All smaller offsets in P1 if: no entity with smaller offset is outside P1
            // This is true when: minOffsetNotInP1 >= myRelativeOffset
            return cache.MinOffsetNotInP1 >= myRelativeOffset;
        }

        // Fallback: Group not in cache (shouldn't happen)
        return true;
    }
    
    /// <summary>
    /// V116: Checks if all entities with offset > 0 have entered P1 in this cycle.
    /// Used to prevent premature GoTimestamp reset that would strand offset entities.
    /// </summary>
    private bool HaveAllOffsetEntitiesEnteredP1OrPastP1(uint groupId) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            // Skip reference
            if (m_GroupReferences.ContainsKey(groupId) && m_GroupReferences[groupId] == entity)
                continue;

            var ctl = m_CustomTrafficLightsLookup[entity];

            // V211: Check if this entity has a RELATIVE offset (not absolute!)
            // Entities with same offset as reference should go with reference, not wait
            ushort absoluteOffset = ctl.m_CycleOffsetSeconds;
            ushort refOffset = GetReferenceOffset(groupId);
            ushort relativeOffset = (absoluteOffset > refOffset) 
                ? (ushort)(absoluteOffset - refOffset) 
                : (ushort)0;
            
            if (relativeOffset == 0)
                continue; // No relative offset - goes with reference, doesn't need tracking
            
            // Entity HAS relative offset - check if they've entered P1 or are past P1
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount); // V119.3b: Safe access
            
            // Are they still at phaseBeforeSync? (waiting to enter P1)
            if (currentPhase == phaseBeforeSync)
            {
                // This entity with offset hasn't entered P1 yet!
                return false;
            }
            
            // They're either in P1 or past P1 - that's fine
        }
        
        // All offset entities have entered P1 (or there are none with offset)
        return true;
    }
    
    /// <summary>
    /// Sets all entities in a group to SYNCED state.
    /// Called when all are ready and sync is complete.
    /// </summary>
    private void SetGroupSynced(uint groupId) // V443.56 (H2)
    {
        ValidateGroupPhaseCountsAndWarn(groupId);
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            m_SyncStates[members[i]] = SyncState.SYNCED;
        }
    }
    
    // ==================== END V91 HELPERS ====================
    
    /// <summary>
    /// Gets the current game hour (0-23) from the TimeSystem.
    /// </summary>
    private int GetCurrentGameHour()
    {
        if (m_TimeSystem == null)
            return 12; // Default to noon if time system not available
        
        // normalizedTime is 0.0 to 1.0 representing a full day
        // 0.0 = midnight, 0.5 = noon, 1.0 = midnight
        float normalizedTime = m_TimeSystem.normalizedTime;
        int hour = (int)(normalizedTime * 24f) % 24;
        return hour;
    }
    
    /// <summary>
    /// Updates the BaseCycleDuration for a group based on its intersections.
    /// Should be called whenever intersections are added or removed from a group.
    /// </summary>
    public void UpdateGroupBaseCycle(uint groupId)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return;
        
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        
        // V229: Use cached query to prevent memory leak!
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        uint maxCycleDuration = 0;
        int intersectionCount = 0;
        try
        {
        entities = query.ToEntityArray(Allocator.Temp);
        
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;
            
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (ctl.m_SyncGroupId != groupId || !ctl.m_UseSyncedCycle)
                continue;
            
            intersectionCount++;
            
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;
            
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            
            uint cycleDuration = 0;
            for (int p = 0; p < phaseBuffer.Length; p++)
            {
                cycleDuration += GwPhaseTicks(phaseBuffer[p]); // V443.52 (C1)
            }
            
            if (cycleDuration > maxCycleDuration)
                maxCycleDuration = cycleDuration;
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        // V263: Update the group's BaseCycleDuration
        // The duration values are already in consistent units (timer-ticks = ~seconds)
        // Previously divided by 60, causing incorrect values
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                ushort baseCycleDuration = (ushort)System.Math.Min(maxCycleDuration, 65535);
                if (baseCycleDuration < 10) baseCycleDuration = 10; // Minimum 10
                group.m_BaseCycleDuration = baseCycleDuration;
                buffer[i] = group;
                
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] V263: Updated Group[{groupId}] BaseCycle to {baseCycleDuration} (maxCycleDuration={maxCycleDuration}), {intersectionCount} intersections"); // V426.115: Guards gegen String-Interpolation GC-Druck
                break;
            }
        }
    }

    /// <summary>
    /// V106: Sets the GoTimestamp for a group (used for offset calculation).
    /// </summary>
    private void SetGroupGoTimestamp(uint groupId, uint timestamp)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return;
            
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                group.m_GoTimestamp = timestamp;
                buffer[i] = group;
                break;
            }
        }
    }
    
    /// <summary>
    /// V106: Gets the GoTimestamp for a group.
    /// </summary>
    private uint GetGroupGoTimestamp(uint groupId)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return 0;
            
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                return buffer[i].m_GoTimestamp;
            }
        }
        return 0;
    }

    /// <summary>
    /// V112: Validates phase count differences in a group.
    /// Warns (once per group) if any intersection has more than 2 phases difference from others.
    /// V119: Also warns about 1-phase intersections and empty groups.
    /// This doesn't prevent sync but informs users about potential issues.
    /// </summary>
    private void ValidateGroupPhaseCountsAndWarn(uint groupId) // V443.56 (H2)
    {
        if (m_PhaseWarningsIssued.Contains(groupId))
            return;

        int minPhases = int.MaxValue;
        int maxPhases = 0;
        m_ValidateMembersCache.Clear();
        m_ValidateSinglePhaseCache.Clear();
        var validateMembers = m_ValidateMembersCache;
        var singlePhaseEntities = m_ValidateSinglePhaseCache;

        var groupMembers = GetGroupMembers(groupId);
        for (int i = 0; i < groupMembers.Count; i++)
        {
            var entity = groupMembers[i];
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;

            validateMembers.Add((entity, phaseCount));
            if (phaseCount < 2)
                singlePhaseEntities.Add(entity);
            if (phaseCount < minPhases) minPhases = phaseCount;
            if (phaseCount > maxPhases) maxPhases = phaseCount;
        }
        
        bool hasWarning = false;
        
        // V119.6: Warn about empty groups
        if (validateMembers.Count == 0)
        {
            m_PhaseWarningsIssued.Add(groupId);
            Mod.LogWarn($"[GW-WARNING] V119: Group[{groupId}] has NO active members! Consider removing the group.");
            return;
        }
        
        // V119.6: Warn about single-member groups
        if (validateMembers.Count == 1)
        {
            hasWarning = true;
            Mod.LogWarn($"[GW-WARNING] V119: Group[{groupId}] has only 1 member - sync requires at least 2 intersections.");
        }
        
        // V119.6: Warn about 1-phase intersections (they can't sync properly)
        if (singlePhaseEntities.Count > 0)
        {
            hasWarning = true;
            Mod.LogWarn($"[GW-WARNING] V119: Group[{groupId}] contains {singlePhaseEntities.Count} intersection(s) with only 1 phase!");
            Mod.LogWarn($"[GW-WARNING]   1-phase intersections CANNOT be synchronized (minimum 2 phases required).");
            foreach (var entity in singlePhaseEntities)
            {
                Mod.LogWarn($"[GW-WARNING]     Entity[{entity.Index}]: 1 phase (EXCLUDED from sync)");
            }
        }
        
        // Check if difference is > 2
        int difference = maxPhases - minPhases;
        if (difference > 2 && validateMembers.Count >= 2)
        {
            hasWarning = true;
            Mod.LogWarn($"[GW-WARNING] Group[{groupId}] has intersections with very different phase counts!");
            Mod.LogWarn($"[GW-WARNING]   Min phases: {minPhases}, Max phases: {maxPhases} (difference: {difference})");
            Mod.LogWarn($"[GW-WARNING]   For best synchronization, intersections should have similar phase counts (within ±2).");
            Mod.LogWarn($"[GW-WARNING]   The sync will still work, but timing may not be optimal.");

            // V420.92: Track for UI
            AddGroupWarning(groupId, $"Phase count mismatch: {minPhases} to {maxPhases} phases (diff: {difference})");

            foreach (var (entity, phases) in validateMembers)
            {
                Mod.LogWarn($"[GW-WARNING]     Entity[{entity.Index}]: {phases} phases");
            }
        }
        
        if (hasWarning)
        {
            m_PhaseWarningsIssued.Add(groupId);
        }
    }
    
    /// <summary>
    /// V112: Resets the warning for a group (call when group composition changes).
    /// </summary>
    private void ResetPhaseWarningForGroup(uint groupId)
    {
        m_PhaseWarningsIssued.Remove(groupId);
    }

    /// <summary>
    /// Creates or finds the singleton manager entity.
    /// V442.44: Logging auf INFO angehoben — ob die Entity deserialisiert wurde oder neu
    /// erstellt werden musste, ist diagnostisch entscheidend fuer GW-Persistierung.
    /// </summary>
    private void CreateOrFindManagerEntity()
    {
        // V229: Use cached query to prevent memory leak!
        var query = GetOrCreateSyncGroupManagerQuery();
        if (!query.IsEmpty)
        {
            // V218: SAFE try-finally pattern
            NativeArray<Entity> entities = default;
            try
            {
                entities = query.ToEntityArray(Allocator.Temp);
                if (entities.Length > 0)
                {
                    m_ManagerEntity = entities[0];
                    // V442.96 (Testrunden-Befund "8 manager entities found"): Alt-Saves aus
                    // der Zeit VOR dem V422.15-OnGamePreload-Destroy tragen akkumulierte
                    // Manager-Zombies fuer immer mit — das Preload raeumt nur die EIGENE
                    // Runtime-Referenz ab, nie deserialisierte Alt-Bestaende. Riskant, weil
                    // entities[0] Query-Reihenfolge-abhaengig ist: kippt die Reihenfolge,
                    // wechseln Gruppen-Buffer und NextGroupId still. Self-Healing nach dem
                    // STALE-ZONE-1-Muster: die Entity mit dem GROESSTEN SyncGroup-Buffer
                    // ueberlebt (die Kreuzungs-Wahrheit merged MergeGroupsFromIntersections
                    // gleich danach hinein), NextGroupId = Maximum ueber ALLE Manager
                    // (verhindert ID-Kollisionen mit Gruppen, die nur der Verlierer kannte),
                    // die restlichen Zombies werden ZERSTOERT — einmalig, danach ist der
                    // Save dauerhaft sauber.
                    if (entities.Length > 1)
                    {
                        var zombieBufferLookup = GetBufferLookup<SyncGroup>(true);
                        int bestLen = -1;
                        uint maxNextGroupId = 0;
                        foreach (var candidate in entities)
                        {
                            int len = zombieBufferLookup.HasBuffer(candidate) ? zombieBufferLookup[candidate].Length : -1;
                            if (len > bestLen)
                            {
                                bestLen = len;
                                m_ManagerEntity = candidate;
                            }
                            if (EntityManager.HasComponent<SyncGroupManager>(candidate))
                            {
                                uint next = EntityManager.GetComponentData<SyncGroupManager>(candidate).m_NextGroupId;
                                if (next > maxNextGroupId) maxNextGroupId = next;
                            }
                        }
                        int destroyed = 0;
                        foreach (var candidate in entities)
                        {
                            if (candidate != m_ManagerEntity)
                            {
                                EntityManager.DestroyEntity(candidate);
                                destroyed++;
                            }
                        }
                        if (EntityManager.HasComponent<SyncGroupManager>(m_ManagerEntity))
                        {
                            var survivorManager = EntityManager.GetComponentData<SyncGroupManager>(m_ManagerEntity);
                            if (maxNextGroupId > survivorManager.m_NextGroupId)
                            {
                                survivorManager.m_NextGroupId = maxNextGroupId;
                                EntityManager.SetComponentData(m_ManagerEntity, survivorManager);
                            }
                        }
                        Mod.LogWarn($"[SyncGroupSystem] {entities.Length} manager entities found (legacy accumulation) — kept Index={m_ManagerEntity.Index} (largest buffer, {bestLen} group(s)), destroyed {destroyed} zombie(s), NextGroupId>={maxNextGroupId}");
                    }
                    // V442.44: INFO — Entity existiert (deserialisiert oder aus vorherigem Runtime).
                    // Buffer-Laenge sagt, ob die Gruppen mitgekommen sind.
                    var bufferLookup = GetBufferLookup<SyncGroup>(true);
                    int bufLen = bufferLookup.HasBuffer(m_ManagerEntity) ? bufferLookup[m_ManagerEntity].Length : -1;
                    Mod.LogInfo($"[SyncGroupSystem] Found existing manager entity Index={m_ManagerEntity.Index}, buffer={bufLen} group(s)");
                }
            }
            finally
            {
                if (entities.IsCreated)
                    entities.Dispose();
            }
            return;
        }

        // Create new manager entity — kein Save-Daten vorhanden oder Entity nicht serialisiert
        m_ManagerEntity = EntityManager.CreateEntity();
        EntityManager.AddComponentData(m_ManagerEntity, new SyncGroupManager());
        EntityManager.AddBuffer<SyncGroup>(m_ManagerEntity);

        // V442.44: INFO (nicht DEBUG) — das ist ein WARNSIGNAL: wenn dies nach einem Load
        // erscheint, wurde die Manager-Entity nicht serialisiert und die Gruppen muessen
        // aus den Kreuzungsdaten rekonstruiert werden (MergeGroupsFromIntersections).
        Mod.LogInfo("[SyncGroupSystem] Created NEW manager entity (no existing found) — groups will be reconstructed from intersections");
    }

    /// <summary>
    /// Creates a new sync group with the given name and cycle duration.
    /// Returns the new group's ID.
    /// </summary>
    public uint CreateGroup(string name, ushort cycleDuration)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            CreateOrFindManagerEntity();
        }

        // Get next ID
        var manager = m_SyncGroupManagerLookup[m_ManagerEntity];
        uint newId = manager.m_NextGroupId;
        manager.m_NextGroupId++;
        m_SyncGroupManagerLookup[m_ManagerEntity] = manager;

        // Add new group to buffer
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        buffer.Add(new SyncGroup(newId, name, cycleDuration));

        m_CycleWarningsDirty = true; // V443.41: Gruppenmenge geaendert (ComputeCycleWarnings iteriert Gruppen)

        Mod.LogInfo($"[SyncGroupSystem] Created group '{name}' with ID {newId}, cycle {cycleDuration}s");
        
        return newId;
    }

    /// <summary>
    /// Deletes a sync group by ID.
    /// Also clears any intersection references to this group.
    /// Returns true if the group was found and deleted.
    /// </summary>
    public bool DeleteGroup(uint groupId)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return false;
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                buffer.RemoveAt(i);
                Mod.LogInfo($"[SyncGroupSystem] Deleted group {groupId}");
                
                // Clear references from any intersections that were in this group
                ClearIntersectionReferencesToGroup(groupId);

                // V426.87 (D-1): Group-Warnungen miträumen — sonst bleiben Einträge für gelöschte
                // Group-IDs im Dictionary (Memory + stale UI-Warnung bei Group-ID-Wiederverwendung).
                m_GroupWarnings.Remove(groupId);
                m_CycleWarnings.Remove(groupId); // V426.91 (C-9): auch Live-Cycle-Warnungen entfernen
                // V443.41: Das Remove oben bleibt bewusst AUSSERHALB des Dirty-Gates (geloeschte Gruppe braucht
                // keinen Recompute). Dirty trotzdem: ClearIntersectionReferencesToGroup hat Mitgliedschaften
                // geaendert, und der naechste Compute soll fuer die Restgruppen auf frischem Stand laufen.
                m_CycleWarningsDirty = true;

                return true;
            }
        }
        return false;
    }
    
    /// <summary>
    /// Clears sync group references from all intersections that reference the given group ID.
    /// </summary>
    private void ClearIntersectionReferencesToGroup(uint groupId)
    {
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        int clearedCount = 0;
        try
        {
        entities = GetOrCreateSyncedIntersectionsQuery().ToEntityArray(Allocator.Temp); // V445.4 (M-2/N-3): gemeinsame Lazy-Init mit Exclude
        
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;
            
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (ctl.m_SyncGroupId == groupId)
            {
                // V449.0: Formel-Quelle CustomTrafficLights.ClearSyncMembership — die acht Zuweisungen (V422.01
                // Sync-Felder, V445.7 ClearSyncGroupDefinition, V426.84 avoid/manual) standen hier und in
                // RemoveIntersectionFromGroup inline; die Begruendungen stehen jetzt woertlich an der Quelle.
                // Bit-identisch (gleiche Reihenfolge, gleiche Werte).
                ctl.ClearSyncMembership();
                m_CustomTrafficLightsLookup[entity] = ctl;
                clearedCount++;
            }
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        if (clearedCount > 0)
        {
            // V427.5 (F2): Flow-Rivers-Green-Wave-Overlay invalidieren (Node-Schreiber ohne Updated-Tag)
            World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRiversSystem>().Invalidate();
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] Cleared {clearedCount} intersection references to deleted group {groupId}"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }

    // V445.6 (Qualitaets-Pass, toter Code): GetGroupTimer (0 Aufrufer) und GetGroup (einziger Aufrufer war
    // GetGroupTimer) ENTFERNT — als Kette, damit keine neue tote Wurzel entsteht (V445.4-Lehre). Beweis: Skript
    // find_dead_members + Grep "\bGetGroup(" / "GetGroupTimer(" ueber Backend und TLEFrontend/src = nur Definitionen.
    // Gruppen-Lookups im Betrieb laufen ueber den SyncGroup-Buffer direkt (GetAllGroups / Buffer-Schleifen).

    // V422.18: Leichtgewichtiger Group-Count ohne NativeArray-Allokation
    public int GetGroupCount()
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return 0;
        if (!m_SyncGroupLookup.HasBuffer(m_ManagerEntity))
            return 0;
        return m_SyncGroupLookup[m_ManagerEntity].Length;
    }

    /// <summary>
    /// Gets all sync groups.
    /// Caller must dispose the returned array!
    /// </summary>
    public NativeArray<SyncGroup> GetAllGroups(Allocator allocator)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return new NativeArray<SyncGroup>(0, allocator);
        }

        if (!m_SyncGroupLookup.HasBuffer(m_ManagerEntity))
        {
            return new NativeArray<SyncGroup>(0, allocator);
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        var result = new NativeArray<SyncGroup>(buffer.Length, allocator);
        for (int i = 0; i < buffer.Length; i++)
        {
            result[i] = buffer[i];
        }
        return result;
    }

    /// <summary>
    /// Renames a sync group.
    /// Returns true if the group was found and renamed.
    /// </summary>
    public bool RenameGroup(uint groupId, string newName)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return false;
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                group.SetName(newName);
                buffer[i] = group;
                Mod.LogInfo($"[SyncGroupSystem] Renamed group {groupId} to '{newName}'");
                
                // Propagate to all intersections in this group
                PropagateGroupSettingsToIntersections(groupId);
                
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Sets time windows for when a sync group should be active.
    /// Returns true if the group was found and updated.
    /// </summary>
    public bool SetGroupTimeWindows(uint groupId, bool alwaysActive,
        byte tw1Start, byte tw1End,
        byte tw2Start, byte tw2End,
        byte tw3Start, byte tw3End)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return false;
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                group.m_AlwaysActive = alwaysActive;
                group.m_TimeWindow1Start = tw1Start;
                group.m_TimeWindow1End = tw1End;
                group.m_TimeWindow2Start = tw2Start;
                group.m_TimeWindow2End = tw2End;
                group.m_TimeWindow3Start = tw3Start;
                group.m_TimeWindow3End = tw3End;
                buffer[i] = group;
                
                if (Mod.IsDebugLoggingEnabled) // V426.115: Guards gegen String-Interpolation GC-Druck
                {
                    if (alwaysActive)
                    {
                        Mod.LogDebug($"[SyncGroupSystem] Group {groupId} set to always active");
                    }
                    else
                    {
                        Mod.LogDebug($"[SyncGroupSystem] Group {groupId} time windows: {tw1Start}-{tw1End}, {tw2Start}-{tw2End}, {tw3Start}-{tw3End}");
                    }
                }
                
                // Propagate to all intersections in this group
                PropagateGroupSettingsToIntersections(groupId);
                
                return true;
            }
        }
        return false;
    }
    
    /// <summary>
    /// Propagates group settings (name, time windows, etc.) to all intersections in the group.
    /// This ensures the embedded group data in each intersection is kept in sync.
    /// </summary>
    private void PropagateGroupSettingsToIntersections(uint groupId)
    {
        if (groupId == 0) return;
        
        // Get the group settings
        var groupBuffer = m_SyncGroupLookup[m_ManagerEntity];
        SyncGroup? foundGroup = null;
        
        for (int i = 0; i < groupBuffer.Length; i++)
        {
            if (groupBuffer[i].m_GroupId == groupId)
            {
                foundGroup = groupBuffer[i];
                break;
            }
        }
        
        if (!foundGroup.HasValue) return;
        var group = foundGroup.Value;

        // V229: Use cached query to prevent memory leak! V445.4 (M-2/N-3): gemeinsame Lazy-Init mit Exclude.
        var query = GetOrCreateSyncedIntersectionsQuery();
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        int updateCount = 0;
        try
        {
        entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
        
        foreach (var entity in entities)
        {
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (ctl.m_SyncGroupId == groupId)
            {
                ctl.SetSyncGroupName(group.GetName());
                ctl.SetSyncGroupBaseCycle(group.m_BaseCycleDuration);
                ctl.SetSyncGroupAlwaysActive(group.m_AlwaysActive);
                ctl.SetSyncGroupTimeWindows(
                    group.m_TimeWindow1Start, group.m_TimeWindow1End,
                    group.m_TimeWindow2Start, group.m_TimeWindow2End,
                    group.m_TimeWindow3Start, group.m_TimeWindow3End
                );
                m_CustomTrafficLightsLookup[entity] = ctl;
                updateCount++;
            }
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        if (updateCount > 0)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] Propagated group {groupId} settings to {updateCount} intersections"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }

    // V445.6 (Qualitaets-Pass, toter Code): CountIntersectionsInGroup (Einzelgruppen-Scan ueber alle CTL-Entities)
    // ENTFERNT — seit V443.40 (CountAllGroupMembers, EIN Scan fuer alle Gruppen) ohne Aufrufer (Skript
    // find_dead_members + Grep "CountIntersectionsInGroup(" ueber Backend und TLEFrontend/src = nur Definition).

    // V443.40 (N-1 Perf): Alle Gruppen-Mitgliederzahlen in EINEM Scan statt G separaten CountIntersectionsInGroup-
    // Aufrufen (Methode V445.6 entfernt) (je ToEntityArray + Loop ueber ALLE CTL-Entities). Bei G=10 Gruppen und 200 Entities: 9 redundante
    // ToEntityArray-Allokationen (~29 KB/s GC) + 1800 redundante Iterationen/s eliminiert. Gecachtes Dictionary
    // wird wiederverwendet (Clear statt new). Aufrufer: UISystem.UIBindings.GetMainPanel (einziger).
    // V443.42 (N-6 Audit): Gibt den internen Cache als Referenz zurueck — NUR bis zum naechsten Aufruf gueltig.
    // Der Aufrufer muss die Werte sofort konsumieren (nicht speichern). Bei Bedarf: IReadOnlyDictionary.
    private Dictionary<uint, int> m_GroupMemberCountCache = new();
    public Dictionary<uint, int> CountAllGroupMembers()
    {
        m_GroupMemberCountCache.Clear();
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        using var entities = query.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < entities.Length; i++)
        {
            uint gid = m_CustomTrafficLightsLookup[entities[i]].m_SyncGroupId;
            if (gid > 0)
            {
                m_GroupMemberCountCache.TryGetValue(gid, out int c);
                m_GroupMemberCountCache[gid] = c + 1;
            }
        }
        return m_GroupMemberCountCache;
    }

    /// <summary>
    /// Data structure for intersection details in a sync group
    /// </summary>
    public struct IntersectionInfo
    {
        public Entity Entity;
        public int Index;              // Display index (1-based)
        public ushort CycleOffset;     // Offset in TL-Ticks (internal; V445.4: "frames" war stale seit V422.21)
        // V445.4 (N-3): OffsetRealSeconds ENTFERNT — vom Frontend nie gelesen (Vollgrep TLEFrontend/src: 0 Treffer).
        public byte SyncPhaseIndex;
        public bool UseSyncedCycle;
        public uint TotalCycleDuration;
        public int PhaseCount;
        public uint CurrentPhaseProgress; // How far into current cycle (0-100%)
        public int CurrentPhaseIndex;     // Which phase is currently active (0-based)
        public bool IsSyncPhaseActive;    // Is the sync phase (green wave phase) currently active?
        public bool IsWaiting;            // V421.00: Phase minimum reached, waiting for switch
        public bool IsReference;          // Is this the reference intersection (position 0)?
        public int Position;              // Position in group for ordering (0 = first/reference)
        
        // V443.40 (N-4): Extended stats (V15) ENTFERNT — 6 Felder (EdgeCount/TotalLaneCount/
        // LeftLaneCount/StraightLaneCount/RightLaneCount/PedestrianLaneCount) wurden seit V15 NIE
        // befuellt (GetIntersectionsInGroup Z4318 setzt sie nicht) und NIE gelesen (0 Konsumenten
        // im Vollgrep). Geplantes Feature das nie fertig gebaut wurde (C2VM-Legacy-Vorsatz).
    }
    
    /// <summary>
    /// Gets detailed information about all intersections in a specific group.
    /// Returns a list sorted by offset (lowest first = start of green wave).
    /// </summary>
    public List<IntersectionInfo> GetIntersectionsInGroup(uint groupId)
    {
        var result = new List<IntersectionInfo>();
        if (groupId == 0) return result;
        
        // V229: Use cached query to prevent memory leak!
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        try
        {
        entities = query.ToEntityArray(Allocator.Temp);
        
        int index = 1;
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            var ctl = m_CustomTrafficLightsLookup[entity];
            
            if (ctl.m_SyncGroupId == groupId)
            {
                // Calculate total cycle duration from phases
                uint totalCycle = 0;
                int phaseCount = 0;
                // V443.56 (N10): phaseMaxDurations ENTFERNT — war Relikt der alten (Min+Max)/2-Formel,
                // seit V443.52 durch GwPhaseTicks ersetzt. Befuellt, nie gelesen (Vollgrep: 0 Leser).
                // V445.7 (Audit N-18): phaseMinDurations-Liste ENTFERNT — je Mitglied und Aufruf eine new List<uint>(),
                // gelesen wurde daraus genau EIN Element (Min-Dauer der aktuellen Phase); jetzt direkt aus dem Phasen-
                // Buffer unten. Die Aufrufer (GetMainPanel, GW-Overlay-Refresh) rufen diese Methode wiederholt. Der
                // Buffer-Handle bleibt bis zur Nutzung gueltig (Main-Thread, kein Structural Change in dieser Methode).
                bool hasPhaseBuffer = m_CustomPhaseDataLookup.HasBuffer(entity);
                DynamicBuffer<CustomPhaseData> phaseBuffer = default;
                if (hasPhaseBuffer)
                {
                    phaseBuffer = m_CustomPhaseDataLookup[entity];
                    phaseCount = phaseBuffer.Length;
                    for (int p = 0; p < phaseBuffer.Length; p++)
                    {
                        // V443.52 (C1): GW-Festzeit-Formel
                        totalCycle += GwPhaseTicks(phaseBuffer[p]);
                    }
                }
                
                // === READ REAL TRAFFIC LIGHT STATE ===
                int currentPhaseIndex = 0;
                uint currentPhaseProgress = 0;
                bool isSyncPhaseActive = false;
                bool isWaiting = false;  // V421.00: Phase minimum reached, waiting
                
                // Get actual current phase from Game.Net.TrafficLights
                if (m_TrafficLightsLookup.HasComponent(entity))
                {
                    var trafficLights = m_TrafficLightsLookup[entity];
                    // m_CurrentSignalGroup is 1-indexed, convert to 0-indexed
                    currentPhaseIndex = trafficLights.m_CurrentSignalGroup > 0 
                        ? trafficLights.m_CurrentSignalGroup - 1 
                        : 0;
                    
                    // Check if sync phase is currently active
                    // V426.83 (Audit A-3): geklemmter Index — Anzeige konsistent mit Sync-Logik
                    isSyncPhaseActive = (currentPhaseIndex == GetEffectiveSyncPhase(ctl, phaseCount) - 1);
                    
                    // Calculate progress within current phase using CustomTrafficLights.m_Timer
                    // Progress: 0-50% = towards minimum, 50+ = past minimum (overflow/ready to switch)
                    if (hasPhaseBuffer && currentPhaseIndex < phaseCount) // V445.7: direkt aus dem Buffer (s.o.); ohne Buffer ist phaseCount 0 wie vorher
                    {
                        uint minDur = phaseBuffer[currentPhaseIndex].m_MinimumDuration;
                        uint timer = ctl.m_Timer;
                        
                        if (timer >= minDur)
                        {
                            // V421.00: Past minimum - 100% + waiting flag for pulse animation
                            currentPhaseProgress = 100;
                            isWaiting = true;
                        }
                        else
                        {
                            // V421.00: 0-100% progress toward minimum
                            currentPhaseProgress = minDur > 0 ? (timer * 100) / minDur : 0;
                        }
                    }
                }
                
                result.Add(new IntersectionInfo
                {
                    Entity = entity,
                    Index = index++,
                    CycleOffset = ctl.m_CycleOffsetSeconds,
                    SyncPhaseIndex = 0, // V443.13: ALWAYS P1 (display consistent with GetEffectiveSyncPhase)
                    UseSyncedCycle = ctl.m_UseSyncedCycle,
                    TotalCycleDuration = totalCycle,
                    PhaseCount = phaseCount,
                    CurrentPhaseProgress = currentPhaseProgress,
                    CurrentPhaseIndex = currentPhaseIndex,
                    IsSyncPhaseActive = isSyncPhaseActive,
                    IsWaiting = isWaiting,  // V421.00
                    IsReference = false, // Will be set after sorting
                    Position = 0         // Will be set after sorting
                });
            }
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        // V122: Stable sort by offset (ascending), then by Entity.Index for consistency
        // This ensures the order is deterministic even when multiple intersections have the same offset
        result.Sort((a, b) => {
            int offsetCompare = a.CycleOffset.CompareTo(b.CycleOffset);
            if (offsetCompare != 0) return offsetCompare;
            // Same offset: sort by Entity.Index for stable, reproducible ordering
            return a.Entity.Index.CompareTo(b.Entity.Index);
        });
        
        // Re-index after sorting and set Position/IsReference
        // V426.87 (D-6 Teil-Fix): IsReference = ERSTES Mitglied mit aktiviertem Sync, NICHT bedingungslos
        // i==0. Die Simulation wählt die REF als niedrigsten Offset MIT m_UseSyncedCycle
        // (UpdateGroupReferencesBasedOnOffset); da die Liste offset-asc + Entity.Index-sortiert ist (gleicher
        // Tie-Break), entspricht das erste synchronisierte Element der Sim-REF. Verhindert, dass die UI bei
        // einem sync-deaktivierten Offset-0-Mitglied eine falsche REF + verzerrte relative Offsets anzeigt.
        // (Hinweis: KEINE Zeilen werden versteckt — der UX-Teil von D-6 bleibt bewusst unangetastet.)
        // V449.0: ... UND >= 2 Phasen — Spiegel des Referenz-Guards in UpdateGroupReferencesBasedOnOffset (die Sim
        // ueberspringt Kandidaten ohne Buffer oder mit < 2 Phasen; PhaseCount ist hier 0 ohne Buffer). Ohne diesen
        // Spiegel zeigten Panel und Dashboard (relative Offsets, GwDashboardBindings) eine 0-Phasen-Kreuzung als
        // REF, waehrend die Sim das naechste Mitglied nimmt. Bit-identisch, wenn alle Mitglieder >= 2 Phasen haben.
        int refIndex = -1;
        for (int i = 0; i < result.Count; i++)
        {
            if (result[i].UseSyncedCycle && result[i].PhaseCount >= 2) { refIndex = i; break; }
        }
        for (int i = 0; i < result.Count; i++)
        {
            var info = result[i];
            info.Index = i + 1;
            info.Position = i;
            info.IsReference = (i == refIndex); // refIndex == -1 (kein Mitglied synct) → keine REF, wie die Sim
            result[i] = info;
        }
        
        return result;
    }
    
    // V445.4 (Audit N-3): Tote 3.1.0-Infrastruktur ENTFERNT (Vollgrep Backend + TLEFrontend/src 2026-10-12, je 0
    // Aufrufer; die Frontend-Bindings CallMoveIntersectionUp/Down + CallSetIntersectionOffset waren schon seit
    // V422.28 weg): MoveIntersectionUp, MoveIntersectionDown, SetIntersectionOffset (nur von den beiden und von
    // SetIntersectionOffsetRealSeconds gerufen), RefreshGroupReferenceAfterOffsetChange (nur von
    // SetIntersectionOffset gerufen) und SetIntersectionOffsetRealSeconds (V443.54 K8 als tot dokumentiert).
    // Offset-Aenderungen laufen ueber UISystem.UIBindings.CallUpdateSyncSettings; die REF-Neuwahl nach einem
    // Offset-Wechsel macht UpdateGroupReferencesBasedOnOffset (Pre-Pass in ApplySyncToIntersections) jeden Tick.

    /// <summary>
    /// Removes an intersection from its sync group and resets it to standalone operation.
    /// </summary>
    /// <param name="entity">The intersection entity to remove</param>
    /// <returns>True if successful</returns>
    public bool RemoveIntersectionFromGroup(Entity entity)
    {
        if (!m_CustomTrafficLightsLookup.HasComponent(entity)) return false;
        
        var ctl = m_CustomTrafficLightsLookup[entity];
        uint oldGroupId = ctl.m_SyncGroupId;
        
        // V112: Reset phase warning for this group so it can be re-evaluated
        ResetPhaseWarningForGroup(oldGroupId);
        
        // V449.0: Formel-Quelle CustomTrafficLights.ClearSyncMembership — die acht Zuweisungen (V422.01
        // Sync-Felder + Sequential, V445.7 ClearSyncGroupDefinition, V426.84 avoid/manual) standen hier und in
        // ClearIntersectionReferencesToGroup inline; die Begruendungen stehen jetzt woertlich an der Quelle.
        // Dritter Konsument: der Load-Heal in PatchedTrafficLightInitializationSystem (GW-Mitglied ohne Phasen).
        // Bit-identisch (gleiche Reihenfolge, gleiche Werte).
        ctl.ClearSyncMembership();

        m_CustomTrafficLightsLookup[entity] = ctl;

        m_CycleWarningsDirty = true; // V443.41: Mitgliedschaft geaendert (Entity faellt aus der Gruppenrechnung)

        // V427.5 (F2): Flow-Rivers-Green-Wave-Overlay invalidieren (Node-Schreiber ohne Updated-Tag)
        World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRiversSystem>().Invalidate();

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] Removed intersection {entity.Index} from group {oldGroupId}"); // V426.115: Guards gegen String-Interpolation GC-Druck
        return true;
    }
}                // V453.0: A blocked signal may legitimately wait for one full reference cycle while
                // the group aligns. Add a small resync margin, then release it; the former extra
                // half-cycle kept a held phase (often the last phase before P1) stuck longer than
                // necessary. maxCycleDuration already includes pedestrian phases and clear time.
                uint safetyTimeout = maxCycleDuration + SAFETY_TIMEOUT_MARGIN_TICKS;
                if (safetyTimeout < SAFETY_TIMEOUT_MIN_TICKS)
                    safetyTimeout = SAFETY_TIMEOUT_MIN_TICKS;

                if (ctl.m_Timer > safetyTimeout)
                {
                    Mod.LogWarn($"[GW-V426.85-SAFETY] Entity[{entity.Index}] FORCE RELEASED — " +
                        $"{ctl.m_Timer} Ticks auf Phase {currentPhase} blockiert (timeout={safetyTimeout}, " +
                        $"maxCycle={maxCycleDuration}). State={currentState}, Decision war={decisionReason}.");

                    avoidPhase = 0; // sofort freigeben — Verkehr fließt JETZT
                    decisionReason = "SAFETY_TIMEOUT_RELEASE";

                    // V442.45: Gruppen-weiter Resync — ALLE Entities der Gruppe auf BARRIER.
                    // Ohne dies wartet jede andere Entity bis zu ihrem EIGENEN Safety Timeout
                    // (kaskadierende Einzel-Timeouts). V443.52: Timeout jetzt relativ (1.5x+Margin).
                    // V442.46: NUR einmal pro Gruppe pro Frame — TriggerGroupResync loescht
                    // ForceReleaseGraceUntil fuer ALLE Entities. Ohne diesen Guard wuerde die
                    // zweite getimeouttete Entity den Resync nochmal triggern und dabei die Grace
                    // der ersten Entity loeschen (Trace: A setzt Grace, B resynced nochmal → A's
                    // Grace weg → A konvergiert ~1 Zyklus langsamer).
                    if (!m_GroupsResyncedThisFrame.Contains(group.m_GroupId))
                    {
                        TriggerGroupResync(group.m_GroupId);
                        m_GroupsResyncedThisFrame.Add(group.m_GroupId);
                    }

                    // Grace = 1 laengster Zyklus: NACH dem (ggf. schon erfolgten) Resync.
                    // JEDE getimeouttete Entity bekommt ihre eigene Grace, damit sie frei laeuft.
                    // State ist bereits BARRIER (vom Resync oder vom erneuten Durchlauf).
                    m_ForceReleaseGraceUntil[entity] = group.m_GroupTimer + maxCycleDuration;
                    // m_SyncStates[entity] bereits durch TriggerGroupResync auf BARRIER gesetzt
                }
            }
            
            // === V426.82: DIRECT PHASE COPY (V422.24b) ENTFERNT — Audit-Findings A-1 + A-2 ===
            //
            // Die Copy schrieb für Offset-0 Non-REFs in SYNCED jedes UpdateSync (alle 4 Sim-
            // Frames) REFs m_CurrentSignalGroup/m_NextSignalGroup/m_State/m_Timer hart auf die
            // Entity und setzte avoidPhase=0. Zwei fatale Folgen:
            //
            // A-1 (Gruppen-Deadlock): Der Guard "refTL.m_CurrentSignalGroup <= phaseCount"
            // prüfte nur, ob REFs Phase in unseren Bereich passt — NICHT Phasenzahl-Gleichheit.
            // Nach einem Phasen-Edit (REF 4 Phasen, Non-REF 5) passierte 4 <= 5 den Guard:
            // Die Non-REF wurde permanent auf REFs P4 gepinnt, ihre eigene phaseBeforeSync (P5)
            // war nie erreichbar → AllNonRefReady nie true → REF wartete ewig in
            // SYNCED_REF_WAIT → Deadlock der ganzen Gruppe. Der Safety-Timeout feuerte nie,
            // weil die gepinnte Entity nie an ihrer phaseBeforeSync stand (Z. isActuallyWaiting).
            //
            // A-2 (Fahrzeuge stehen bei "Grün"): Auch bei GLEICHER Phasenzahl defekt. Wird REF
            // an phaseBeforeSync gehalten, ist sein Timer per Definition >= MaxDuration. Die
            // Copy übertrug diesen Timer + avoid=0. Der eigene Job-Tick der Non-REF sah dann
            // Ongoing + preferChange + kein avoid → committete ENDING → UpdateLaneSignals
            // setzte alle Lanes auf Stop/SafeStop. Die Copy resettete vor dem nächsten Job-Tick
            // zurück auf Ongoing OHNE LaneSignals zu committen (UpdateLaneSignals läuft nur bei
            // State-Commit im Job) → Ongoing↔Ending-Oszillation, Lanes dauerhaft rot, Panel
            // zeigt die Phase "grün". Externe TrafficLights-Writes umgehen die Commit-Disziplin
            // der State Machine zwangsläufig — es gibt keinen sicheren Copy-Pfad vom Main-Thread.
            //
            // Offset-0 Non-REFs laufen stattdessen wieder vollständig über den bewährten
            // avoid-Mechanismus (Verhalten vor V422.24b): P1-Eintritt via goTimestamp bzw.
            // refCommitted-Fast-Path (der V422.24b-Cache RefAtPhaseBeforeSync bleibt erhalten),
            // P1-Exit via SYNCED_IN_P1_WAIT_REF_EXIT, sonst V238 avoid=syncPhase. Das
            // synchronisiert die Grüne-Welle-Phase pro Zyklus exakt; Mid-Cycle-Drift wird wie
            // designed an jeder phaseBeforeSync neu ausgeglichen (V91 Continuous Coordinated
            // Sync). Der Mid-Cycle-Lockstep der Copy war ohnehin illusorisch: Nur die
            // Komponentendaten (Panel-Anzeige) folgten REF, die echten LaneSignals nicht.

            // === APPLY AVOID ===
            byte previousAvoidGroup = ctl.m_AvoidSignalGroup;
            bool manualCleared = ctl.m_ManualSignalGroup != 0; // V445.7: Teil der Write-Bedingung unten

            // Ensure manual is always 0 (clear any legacy state)
            if (manualCleared)
            {
                ctl.SetManualSignalGroup(0);
            }

            // Apply avoid signal group
            ctl.m_AvoidSignalGroup = avoidPhase;

            // Log significant changes
            if (shouldLogDetailed)
            {
                if (previousAvoidGroup != avoidPhase)
                {
                    Mod.LogDebug($"[GW-DEBUG] >>> AVOID CHANGE: Entity[{entity.Index}] Avoid: {previousAvoidGroup} -> {avoidPhase}");
                }
            }

            // V445.7 (Audit N-5): nur zurueckschreiben, wenn sich etwas geaendert hat. Vorher kostete JEDER UpdateSync
            // (alle 4 Sim-Frames) fuer JEDE synchronisierte Kreuzung eine Komponenten-Kopie plus Chunk-Change-Version-Bump
            // auf CustomTrafficLights — auch im eingeschwungenen Zustand (avoid stabil). Sicher, weil ctl seit dem Lesen
            // am Schleifenkopf in diesem Durchlauf sonst nicht veraendert wurde (alle frueheren Schreiber stehen vor einem
            // continue) und kein TTE-System einen Change-Version-Filter auf CTL nutzt (Grep V445.7).
            if (previousAvoidGroup != avoidPhase || manualCleared)
            {
                m_CustomTrafficLightsLookup[entity] = ctl;
            }
            syncedCount++;
            
            } // end try
            catch (System.Exception ex)
            {
                // V119.5: Log error but continue processing other entities
                // V445.4 (Audit M-5, gleiche Klasse): volle Exception mit Stacktrace statt nur Message.
                Mod.LogError($"[GW-ERROR] V119: Exception processing Entity[{entity.Index}]: {ex}");
                // V426.86 (C-3): Defensiv avoid clearen (fail-open zu normalem, unkoordiniertem
                // Ampelbetrieb). Sonst konserviert eine WIEDERKEHRENDE Exception den avoid des
                // vorherigen Ticks → Kreuzung permanent blockiert. Best-effort (eigener try-catch,
                // falls der Lookup selbst die Ursache ist). ctl ist hier nicht in Scope → frisch lesen.
                try
                {
                    if (m_CustomTrafficLightsLookup.HasComponent(entity))
                    {
                        var ctlErr = m_CustomTrafficLightsLookup[entity];
                        if (ctlErr.m_AvoidSignalGroup != 0 || ctlErr.m_ManualSignalGroup != 0)
                        {
                            ctlErr.m_AvoidSignalGroup = 0;
                            ctlErr.SetManualSignalGroup(0);
                            m_CustomTrafficLightsLookup[entity] = ctlErr;
                        }
                    }
                }
                catch { /* best-effort; Lookup evtl. selbst defekt */ }
                // Don't re-throw - continue with next entity
            }
        }
        
        // === SUMMARY LOG ===
        if (shouldLogSummary)
        {
            Mod.LogDebug($"[GW-DEBUG] ========== SYNC CYCLE END ========== STATS: synced={syncedCount}, standalone={standaloneCount}, orphaned={skippedNoGroup}, noPhases={skippedNoPhases}, timeWindowSkip={skippedTimeWindow}"); // V442.41: Marker+STATS eine Zeile (s. START)
            Mod.LogDebug($"[GW-DEBUG] DECISIONS: forced={phasesForced}, held={phasesHeld}, released={phasesReleased}");
        }
        
        } // end try
        finally
        {
            // V216: CRITICAL - IsCreated check prevents crash!
            if (entities.IsCreated)
                entities.Dispose();
        }
    }
    
    /// <summary>
    /// V420.92: Helper to add warnings for UI display
    /// </summary>
    private void AddGroupWarning(uint groupId, string warning)
    {
        if (!m_GroupWarnings.ContainsKey(groupId))
        {
            m_GroupWarnings[groupId] = new HashSet<string>();
        }
        m_GroupWarnings[groupId].Add(warning);
    }

    /// <summary>
    /// V426.91 (C-9): Fügt eine LIVE Cycle-Mismatch-Warnung hinzu. Allokiert ein HashSet
    /// nur beim ALLERERSTEN Mismatch einer Gruppe; danach wird es pro Zyklus geleert &amp;
    /// wiederverwendet (siehe Clear-Schleife in ApplySyncToIntersections).
    /// V443.39 (C-1 perf): Struct statt String — keine String-Allokation im Tick-Pfad.
    /// </summary>
    private void AddCycleMismatch(uint groupId, CycleMismatchKey key)
    {
        if (!m_CycleWarnings.TryGetValue(groupId, out var set))
        {
            set = new HashSet<CycleMismatchKey>();
            m_CycleWarnings[groupId] = set;
        }
        set.Add(key);
    }

    /// <summary>
    /// V420.92: Get all warnings for a group (for UI display)
    /// </summary>
    // V420.95: Return read-only view instead of allocating new list
    // V426.91 (C-9): Merge BEIDER Kategorien (Phase-Count + Live-Cycle), damit der bisherige
    // Vertrag erhalten bleibt (vor der Trennung enthielt diese Methode auch Cycle-Warnungen).
    public IReadOnlyCollection<string> GetGroupWarnings(uint groupId)
    {
        bool hasPhase = m_GroupWarnings.TryGetValue(groupId, out var phaseWarnings) && phaseWarnings.Count > 0;
        bool hasCycle = m_CycleWarnings.TryGetValue(groupId, out var cycleWarnings) && cycleWarnings.Count > 0;

        if (hasPhase && hasCycle)
        {
            // Nur in diesem (seltenen) Fall allokieren — beide Kategorien gleichzeitig aktiv.
            // V443.39 (C-1 perf): Cycle-Warnungen werden HIER lazy formatiert (UI-Abruf, selten).
            var combined = new List<string>(phaseWarnings.Count + cycleWarnings.Count);
            combined.AddRange(phaseWarnings);
            foreach (var mismatch in cycleWarnings)
                combined.Add(mismatch.ToWarningString());
            return combined;
        }
        if (hasPhase) return phaseWarnings; // No allocation - return existing collection
        if (hasCycle)
        {
            // V443.39 (C-1 perf): Strings NUR hier erzeugen (UI-Request, nicht im Tick-Pfad)
            var result = new List<string>(cycleWarnings.Count);
            foreach (var mismatch in cycleWarnings)
                result.Add(mismatch.ToWarningString());
            return result;
        }
        return System.Array.Empty<string>(); // Cached empty array, no allocation
    }

    // V445.6 (Qualitaets-Pass, toter Code): HasGroupWarnings (V420.92, Phase-Count ODER Live-Cycle) ENTFERNT —
    // 0 Aufrufer in Backend und TLEFrontend/src (Skript find_dead_members + Grep "HasGroupWarnings("). Die UI
    // nutzt HasCycleWarnings (Banner) und GetGroupWarnings (Texte).

    /// <summary>
    /// V426.91 (C-9): Check ob eine Gruppe AKTUELL eine Cycle-Mismatch-Warnung hat
    /// (Schwelle >25% seit V443.54, vorher 10% — V445.4: Kommentar nachgezogen, Formel-Quelle ComputeCycleWarnings).
    /// Genau diese Semantik braucht der Green-Wave-Panel-Banner — nicht die Phase-Count-
    /// Warnung, die einen anderen Lebenszyklus hat.
    /// </summary>
    public bool HasCycleWarnings(uint groupId)
    {
        return m_CycleWarnings.TryGetValue(groupId, out var cycleWarnings) && cycleWarnings.Count > 0;
    }

    // V445.4 (Audit N-3): ClearGroupWarnings (V420.92/V426.91/V443.41) ENTFERNT — kein Aufrufer in Backend
    // oder Frontend (Vollgrep 2026-10-12, bereits 2026-09-06 so dokumentiert). Warnungen werden ueber
    // DeleteGroup (Remove) und das Dirty-Gate (ComputeCycleWarnings) gepflegt.

    /// <summary>
    /// V420.94: Pre-compute group states to avoid O(n²) iterations.
    /// Called once at the start of ApplySyncToIntersections() - results valid for entire frame.
    ///
    /// CRITICAL: Offset clamping must match original AreAllSmallerOffsetsInSyncPhase exactly!
    /// - V268: Clamp to 80% of REF P1 duration (TL-Ticks since V422.21)
    /// - NO modulo clamping here - the CALLER applies modulo before calling, both sides then
    ///   only need V268 clamping for consistent comparison.
    /// </summary>
    private void PreComputeGroupStates(NativeArray<Entity> allEntities, DynamicBuffer<SyncGroup> groups, int currentGameHour)
    {
        // Clear caches (reuse dictionaries, no new allocations)
        m_GroupStateCache.Clear();
        m_GroupDataCache.Clear();

        // === PASS 1: Cache per-group data (refP1Duration, maxCycleDuration, refOffset) ===
        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;

            // V442.45: Zeitfenster-inaktive Gruppen NICHT cachen. Ihre Entities werden in der
            // Hauptschleife uebersprungen (Z. 1101-1114 continue), aber ohne diesen Guard
            // zaehlt PASS 2 sie bei AllNonRefReady mit — eine inaktive Entity in Phase P2
            // blockiert AllNonRefReady DAUERHAFT fuer alle aktiven Entities der Gruppe.
            // Indem die Gruppe nicht im Cache steht, ueberspringt PASS 2 ihre Entities
            // automatisch (m_GroupStateCache.TryGetValue → false → continue).
            if (!groups[g].IsActiveAtHour(currentGameHour))
                continue;

            uint refP1Duration = GetReferenceP1Duration(groupId);
            uint maxCycleDuration = GetMaxCycleDurationInGroup(groupId); // V443.56 (H2)
            ushort refOffset = GetReferenceOffset(groupId);

            m_GroupDataCache[groupId] = (refP1Duration, maxCycleDuration, refOffset);

            m_GroupStateCache[groupId] = new GroupStateCache
            {
                AllNonRefReady = true,        // Assume true, set false if any not ready
                MinOffsetNotInP1 = ushort.MaxValue, // Assume all in P1
                MemberCount = 0,
                RefAtPhaseBeforeSync = false,  // V422.24b
                AllSameOffsetMinReady = true   // V426.101: Assume true, set false if any same-offset entity not min-ready
            };
        }

        // === PASS 2: Single pass over all entities ===
        for (int i = 0; i < allEntities.Length; i++)
        {
            Entity entity = allEntities[i];

            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;

            var ctl = m_CustomTrafficLightsLookup[entity];

            if (!ctl.IsGreenWaveMember()) // V447.0 (O-1): Formel-Quelle
                continue;

            uint groupId = ctl.m_SyncGroupId;

            if (!m_GroupStateCache.TryGetValue(groupId, out var cache))
                continue;

            cache.MemberCount++;

            bool isReference = m_GroupReferences.ContainsKey(groupId) &&
                               m_GroupReferences[groupId] == entity;

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
            {
                m_GroupStateCache[groupId] = cache;
                continue;
            }

            if (!m_SyncStates.TryGetValue(entity, out SyncState state))
            {
                m_GroupStateCache[groupId] = cache;
                continue;
            }

            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount);
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);

            // V422.24b: Track ob REF an phaseBeforeSync steht
            if (isReference && currentPhase == phaseBeforeSync)
            {
                cache.RefAtPhaseBeforeSync = true;
                m_GroupStateCache[groupId] = cache;
            }

            // === AllNonRefReady check (for AreAllOthersReady) ===
            // V422.24: AUCH UNSYNCED/RUSHING_TO_P1/BARRIER Entities zählen als "nicht bereit"!
            // Ohne dies ignoriert AllNonRefReady Entities die noch zu phaseBeforeSync rennen,
            // und REF läuft allein in P1 bevor Non-REF ankommt.
            if (!isReference)
            {
                if (state == SyncState.BARRIER || state == SyncState.UNSYNCED || state == SyncState.RUSHING_TO_P1)
                {
                    // Noch unterwegs oder im Alignment → definitiv nicht bereit
                    cache.AllNonRefReady = false;
                }
                else if (state == SyncState.SYNCED || state == SyncState.READY_FOR_SYNC)
                {
                    // V443.51 (A2 Stelle 2/5): IsOngoingInPhase statt CSG-only fuer syncPhase-
                    // Check — eine Entity im Uebergang AUS P1 (CSG noch == syncPhase, State !=
                    // Ongoing) zaehlt nicht mehr als "in P1 = bereit".
                    bool isReady = (currentPhase == phaseBeforeSync || IsOngoingInPhase(entity, syncPhase));
                    if (!isReady)
                    {
                        cache.AllNonRefReady = false;
                    }
                }
            }

            // === V426.101: AllSameOffsetMinReady check (Same-Offset Min-Duration-Gate) ===
            // Erweitert die reine Positions-Prüfung von AllNonRefReady um den Mindestdauer-Check —
            // aber NUR für relative-Offset-0 Entities (inkl. REF). Eine Offset-0-Kreuzung gilt erst
            // als "wechselbereit" wenn sie an phaseBeforeSync steht UND ihre Mindestdauer abgelaufen
            // ist (ctl.m_Timer >= min) ODER bereits in syncPhase ist. So werden schnelle Geschwister
            // an phaseBeforeSync gehalten bis die langsamste Offset-0-Kreuzung (längste Min) auch
            // wechselbereit ist → gemeinsamer P1-Eintritt (innerhalb des ~1-Bucket-Bodens).
            //
            // WICHTIG (Mixed-Offset): Offset>0 Entities sind hier AUSGESCHLOSSEN. Sie haben Offset-
            // Puffer und laufen über den offsetReached-Pfad (SYNCED_OTHER_WAIT_OFFSET/-GO in
            // ApplySyncToIntersections — V445.4: Zeilen-Ref entfernt). Würden wir sie einbeziehen,
            // wartete der REF auf deren Mindestdauer obwohl sie ohnehin noch 12-16s Offset halten →
            // unnötig später P1-Eintritt für die ganze Kette.
            {
                var groupDataMin = m_GroupDataCache[groupId];
                bool isSameOffsetAsRef = ctl.m_CycleOffsetSeconds <= groupDataMin.refOffset; // rel. Offset 0
                if (isSameOffsetAsRef)
                {
                    if (state == SyncState.BARRIER || state == SyncState.UNSYNCED || state == SyncState.RUSHING_TO_P1)
                    {
                        // Noch im Alignment/Realignment → definitiv nicht wechselbereit (spiegelt AllNonRefReady)
                        cache.AllSameOffsetMinReady = false;
                    }
                    else
                    {
                        bool minReady;
                        // V443.51 (A2 Stelle 3/5): IsOngoingInPhase — Kommentar "Wirklich in P1
                        // (Ongoing)" war FALSCH (CSG-only, Entity konnte im Uebergang sein).
                        // Jetzt WAHR: nur Ongoing zaehlt.
                        if (IsOngoingInPhase(entity, syncPhase))
                        {
                            minReady = true;
                        }
                        else if (currentPhase == phaseBeforeSync && phaseBeforeSync >= 1 && phaseBeforeSync <= phaseCount)
                        {
                            // m_Timer = Zeit in aktueller Phase (State Machine inkrementiert in Ongoing,
                            // nullt bei Phasenwechsel — derselbe Wert wie Safety-Timeout & Dashboard).
                            // m_MinimumDuration == 0 → m_Timer >= 0 immer true → kein Hold (kein Regress).
                            ushort minDur = phaseBuffer[phaseBeforeSync - 1].m_MinimumDuration;
                            minReady = ctl.m_Timer >= minDur;
                        }
                        else
                        {
                            // Weder an phaseBeforeSync noch in syncPhase → noch unterwegs, nicht bereit
                            minReady = false;
                        }
                        if (!minReady)
                            cache.AllSameOffsetMinReady = false;
                    }
                }
            }

            // === MinOffsetNotInP1 check (for AreAllSmallerOffsetsInSyncPhase) ===
            // V420.91: Check SYNCED, READY_FOR_SYNC, and RUSHING_TO_P1
            if (!isReference &&
                (state == SyncState.SYNCED || state == SyncState.READY_FOR_SYNC || state == SyncState.RUSHING_TO_P1))
            {
                // V443.54 (B-iii): Entity im Uebergang NACH P1 (committed, State!=Ongoing,
                // Next==syncPhase) zaehlt als "in P1 oder unterwegs" → blockiert NICHT die
                // naechste Offset-Stufe. Ohne dies wartet die groessere Stufe bis zu
                // m_GwTransitionTicks (V443.55: 4+ECT) auf die kleinere. Mit Bucket-Sync
                // (+1 Slot) reduziert sich das auf 4 Frames statt einem vollen Uebergang.
                if (currentPhase != syncPhase && !IsCommittedToPhase(entity, syncPhase))
                {
                    var groupData = m_GroupDataCache[groupId];

                    ushort entityAbsOffset = ctl.m_CycleOffsetSeconds;
                    ushort entityRelOffset = (entityAbsOffset > groupData.refOffset)
                        ? (ushort)(entityAbsOffset - groupData.refOffset)
                        : (ushort)0;

                    // V268: Clamp to 80% of REF P1 duration (TL-Ticks since V422.21)
                    if (entityRelOffset > 0 && groupData.refP1Duration > 0)
                    {
                        // V422.21: Beide Seiten in TL-Ticks
                        uint safeMaxOffset = groupData.refP1Duration * 80 / 100;
                        if (safeMaxOffset < 5)
                            safeMaxOffset = 5;

                        if (entityRelOffset > safeMaxOffset)
                            entityRelOffset = (ushort)safeMaxOffset;
                    }

                    if (entityRelOffset < cache.MinOffsetNotInP1)
                        cache.MinOffsetNotInP1 = entityRelOffset;
                }
            }

            m_GroupStateCache[groupId] = cache;
        }
    }

    /// <summary>
    /// Gets the maximum cycle duration among all intersections in a group.
    /// This is used as the sync period - all intersections sync to this.
    /// </summary>
    private uint GetMaxCycleDurationInGroup(uint groupId)
    {
        // V443.56 (H2): Gruppen-Index statt allEntities — O(M) statt O(E).
        uint maxDuration = 0;
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            uint cycleDuration = 0;
            for (int p = 0; p < phaseBuffer.Length; p++)
            {
                cycleDuration += GwPhaseTicks(phaseBuffer[p]); // V443.52 (C1)
            }
            if (cycleDuration > maxDuration)
                maxDuration = cycleDuration;
        }
        return maxDuration;
    }

    /// <summary>
    /// V426.91 (C-9, Red-Team-Fix): Berechnet die Cycle-Mismatch-Warnungen (>10%) für ALLE Gruppen,
    /// UNABHÄNGIG vom Zeitfenster. Der Mismatch ist eine STATISCHE Konfigurations-Eigenschaft (hängt nur
    /// von den Phasen-Durations der Mitglieder ab, NICHT von der Uhrzeit). Die ursprüngliche Inline-
    /// Berechnung saß HINTER dem Time-Window-`continue` in ApplySyncToIntersections → bei gerade inaktiver
    /// Gruppe (!m_AlwaysActive, Uhrzeit außerhalb aller Fenster) wurde sie nie erreicht und der Banner
    /// fälschlich versteckt. Dieser separate NUR-LESENDE Pass entkoppelt die Warnung von der Sync-
    /// Ausführung (Green-Wave-Logik unberührt) und füllt m_CycleWarnings frisch pro Sync-Zyklus.
    /// Semantik identisch zur Inline-Berechnung in ApplySyncToIntersections (V445.4: Kommentar nachgezogen —
    /// hier stand noch "(min+max)/2-Summe" und ">10%"): gleiche Zyklusformel GwPhaseTicks (V443.52 C1,
    /// Min+1+Uebergang), gleiches GetMaxCycleDurationInGroup, gleicher >25%-Schwellwert (V443.54), gleicher
    /// Warntext, gleiche &gt;=2-Phasen-Voraussetzung (V119.1).
    /// </summary>
    private void ComputeCycleWarnings(DynamicBuffer<SyncGroup> groups) // V443.56 (H2)
    {
        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;
            uint maxCycleDuration = m_GroupDataCache.TryGetValue(groupId, out var gdR2)
                ? gdR2.maxCycleDuration
                : GetMaxCycleDurationInGroup(groupId);
            if (maxCycleDuration == 0) continue;

            var members = GetGroupMembers(groupId);
            for (int i = 0; i < members.Count; i++)
            {
                var entity = members[i];
                if (!m_CustomPhaseDataLookup.HasBuffer(entity)) continue;

                var phaseBuffer = m_CustomPhaseDataLookup[entity];
                if (phaseBuffer.Length < 2) continue;

                uint ownCycleDuration = 0;
                for (int p = 0; p < phaseBuffer.Length; p++)
                    ownCycleDuration += GwPhaseTicks(phaseBuffer[p]);
                if (ownCycleDuration == 0) continue;

                float cycleDiff = (float)System.Math.Abs((int)ownCycleDuration - (int)maxCycleDuration) / maxCycleDuration;
                if (cycleDiff > 0.25f)
                    AddCycleMismatch(groupId, new CycleMismatchKey(ownCycleDuration, maxCycleDuration, cycleDiff));
            }
        }
    }

    // ==================== V91 COORDINATED SYNC HELPERS ====================
    
    /// <summary>
    /// Triggers a re-sync for all entities in a group.
    /// Called when cycle duration changes (self-healing).
    /// Goes back to BARRIER to ensure proper alignment.
    /// </summary>
    private void TriggerGroupResync(uint groupId) // V443.56 (H2): Index statt allEntities
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            m_SyncStates[entity] = SyncState.BARRIER;
            m_ForceReleaseGraceUntil.Remove(entity);
        }

        // V422.31: GoTimestamp resetten — ohne dies nutzt Non-REF mit Offset den alten
        // Timestamp und berechnet timeSinceRefP1 als riesigen Wert → sofortiger P1-Eintritt
        // ohne auf REF zu warten. ForceGroupResync tat dies bereits, TriggerGroupResync fehlte.
        SetGroupGoTimestamp(groupId, 0);

        m_CycleWarningsDirty = true; // V443.41: Resync-Ursachen (Zyklusaenderung, Safety-Timeout) => Warnungen neu

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-DEBUG] Group[{groupId}] re-sync triggered - all entities set to BARRIER"); // V426.115: Guards gegen String-Interpolation GC-Druck
    }

    /// <summary>
    /// Checks if all entities in a group are OUT of the sync phase (P1).
    /// Used in BARRIER state to ensure everyone is aligned before starting sync.
    /// </summary>
    private bool AreAllOutOfSyncPhase(uint groupId, byte syncPhase) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (m_TrafficLightsLookup.HasComponent(entity))
            {
                var trafficLights = m_TrafficLightsLookup[entity];
                if (trafficLights.m_CurrentSignalGroup == syncPhase)
                    return false;
            }
        }
        return true;
    }

    /// <summary>
    /// V443.53 (Option D): Setzt Non-REF-Entities auf Bucket (REF+1)%16.
    /// Laeuft auf dem Main-Thread in UpdateSync, VOR dem PTLS-Job-Schedule.
    /// V445.4 (Audit M-1): Die Moves gehen per EntityCommandBuffer ueber den EndFrameBarrier statt per
    /// EntityManager.SetSharedComponent. Der direkte Aufruf war ein Structural Change MITTEN in der
    /// GameSimulation-Phase und erzwang das Complete ALLER in Flight befindlichen Sim-Jobs (Sync-Point) —
    /// bei jedem Dirty-Trigger (Beitritt/Austritt/Offset/REF-Wechsel/Load) und zusaetzlich alle 150
    /// UpdateSyncs, sobald ein Mitglied nicht im Zielbucket stand. Der V443.53-Kommentar begruendete die
    /// Sicherheit nur mit dem PTLS-Job (EndFrameBarrier-Complete), nicht mit den uebrigen Sim-Jobs.
    /// Vanilla setzt UpdateFrame selbst per ECB (Decomp UpdateGroupSystem.cs:358/446,
    /// m_CommandBuffer.SetSharedComponent). Playback hier: EndFrameBarrier.OnUpdate am ANFANG des naechsten
    /// MainLoop (SystemOrder.cs:49 UpdateBefore&lt;EndFrameBarrier&gt;(MainLoop)) nach producerHandle.Complete()
    /// — dort liegt der Sync-Point ohnehin. Zwischen diesem Aufruf (LateUpdate/Sim-Tick) und dem Playback
    /// laeuft kein CleanUpSystem (Cleanup-Phase liegt VOR dem LateUpdate: GameManager.Update =&gt; MainLoop,
    /// UI, Cleanup; GameManager.LateUpdate =&gt; Simulation), eine hier gesehene Entity wird also vorher nicht
    /// zerstoert; Deleted/Destroyed/Temp sind seit V445.4 (M-2) aus der Query ausgeschlossen. ECB-Erzeugung
    /// ist in diesem Kontext erlaubt: AllowBarrier&lt;EndFrameBarrier&gt; (MainLoop, nach den Modification-
    /// Phasen) gibt den SafeCommandBufferSystem frei, gesperrt wird er erst wieder in seinem eigenen OnUpdate.
    /// 1 Frame Latenz ist fuer den 64-Frame-Takt irrelevant; m_BucketSyncDirty ist nach dem Aufruf false,
    /// der 150er-Fallback sieht den Move beim naechsten Mal vollzogen (und ein doppelter Set ist idempotent).
    /// Lookup-Refresh und die Zwei-Phasen-Liste entfallen — kein Structural Change mehr in diesem Frame.
    /// Der geaenderte Bucket wird im Save persistiert (UpdateFrame : ISerializable).
    /// Vanilla (UpdateGroupSystem) fasst den Wert danach NIE an (Query nur Created-Chunks).
    /// </summary>
    private void EnforceBucketInvariant(DynamicBuffer<SyncGroup> groups, int currentGameHour) // V443.56 (H2); V445.7: Stunde als Parameter
    {
        int queuedMoves = 0;
        bool hasCommandBuffer = false;
        EntityCommandBuffer commandBuffer = default;

        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;
            // V445.7: currentGameHour kommt vom Aufrufer (ApplySyncToIntersections hat sie bereits) statt je Gruppe neu
            // aus dem TimeSystem — dieselbe Stunde fuer alle Gruppen eines Laufs (Muster PreComputeGroupStates).
            if (!groups[g].IsActiveAtHour(currentGameHour))
                continue;

            if (!m_GroupReferences.ContainsKey(groupId))
                continue;

            Entity refEntity = m_GroupReferences[groupId];
            if (!EntityManager.HasComponent<Game.Simulation.UpdateFrame>(refEntity))
                continue;

            uint refBucket = EntityManager.GetSharedComponent<Game.Simulation.UpdateFrame>(refEntity).m_Index;
            uint targetBucket = (refBucket + 1) % 16;

            var members = GetGroupMembers(groupId);
            for (int i = 0; i < members.Count; i++)
            {
                Entity entity = members[i];
                if (entity == refEntity) continue;
                if (!EntityManager.HasComponent<Game.Simulation.UpdateFrame>(entity)) continue;

                uint currentBucket = EntityManager.GetSharedComponent<Game.Simulation.UpdateFrame>(entity).m_Index;
                if (currentBucket != targetBucket)
                {
                    if (!hasCommandBuffer)
                    {
                        commandBuffer = m_EndFrameBarrier.CreateCommandBuffer();
                        hasCommandBuffer = true;
                    }
                    commandBuffer.SetSharedComponent(entity, new Game.Simulation.UpdateFrame(targetBucket));
                    queuedMoves++;
                }
            }
        }

        if (queuedMoves > 0 && Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[GW-V443.53] Bucket-Sync: {queuedMoves} entities queued for REF+1 bucket (ECB, playback next frame — V445.4)");
    }

    /// <summary>
    /// V119.3b: Safely gets the current phase of an entity with bounds checking.
    /// Returns 1 if phase is invalid (0 or > phaseCount).
    /// This prevents issues when phases are deleted while sync is active.
    /// </summary>
    private byte GetSafeCurrentPhase(Entity entity, int phaseCount)
    {
        if (!m_TrafficLightsLookup.HasComponent(entity))
            return 1;
        
        var trafficLights = m_TrafficLightsLookup[entity];
        byte phase = trafficLights.m_CurrentSignalGroup;
        
        // Validate bounds
        if (phase == 0 || phase > phaseCount)
        {
            return 1; // Reset to P1 if invalid
        }

        return phase;
    }

    /// <summary>
    /// V443.51: "Gruen in Phase p" = CSG == p UND State == Ongoing. CSG bleibt waehrend
    /// Ending+Changing+Beginning (m_GwTransitionTicks, V443.55: 4+ECT) auf der ALTEN Phase,
    /// obwohl die Lanes seit dem Ending-Commit rot/gelb sind. CSG-only-Reads hielten
    /// Offset-0-Non-REFs die gesamte Spanne laenger in P1 (Log 2026-09-08: 3,4/4,3 Ticks
    /// P1-Exit-Versatz) und zaehlten eine Kreuzung im Uebergang AUS P1 als "bereit fuer P1"
    /// (n=2-Gegenphase). NUR fuer "in P1"-Reads an den 5 markierten Stellen.
    /// Zweig-Einstiege (isInSyncPhase/isAtPhaseBeforeSync) und phaseBeforeSync-Reads
    /// bleiben CSG-basiert: Uebergang AUS Pn = committed nach P1 = GO-Signal.
    /// </summary>
    private bool IsOngoingInPhase(Entity e, byte phase)
    {
        if (!m_TrafficLightsLookup.HasComponent(e))
            return false;
        var tl = m_TrafficLightsLookup[e];
        return tl.m_CurrentSignalGroup == phase
            && tl.m_State == Game.Net.TrafficLightState.Ongoing;
    }

    /// <summary>
    /// V443.52 (Paket B-i): "Wechsel NACH Phase p ist committed" — State != Ongoing
    /// und NextSignalGroup == p. Ab Ending ist der Wechsel unumkehrbar (CSM Beginning-
    /// Zweig fragt GetNextSignalGroup nicht mehr ab). Wird fuer goTimestamp genutzt:
    /// der Commit-Zeitpunkt ist m_GwTransitionTicks (V443.55: 4+ECT) VOR dem Ongoing-
    /// Eintritt. Offset-Non-REFs brauchen dieselben Ticks → Differenz = Offset ± 1
    /// statt Offset + 3.
    /// </summary>
    private bool IsCommittedToPhase(Entity e, byte phase)
    {
        if (!m_TrafficLightsLookup.HasComponent(e))
            return false;
        var tl = m_TrafficLightsLookup[e];
        return tl.m_State != Game.Net.TrafficLightState.Ongoing
            && tl.m_NextSignalGroup == phase;
    }

    /// <summary>
    /// V426.83 (Audit A-3): Zentrale Ableitung der Sync-Phase (1-basiert).
    /// V443.13 DESIGN-ENTSCHEIDUNG (vormals Hotfix, jetzt vollstaendige Loesung):
    /// Sync-Phase ist IMMER Phase 1. m_SyncPhaseIndex hat keinen legitimen Use-Case
    /// ausser 0: keine UI zum Aendern, Setter SetSyncPhaseIndex wird an allen 5 Stellen
    /// mit 0 aufgerufen (Grep 2026-09-09), Deserialize heilt non-zero auf 0, die alten
    /// V426.83-Swap/Delete-Remaps (die den Deadlock erzeugten) sind entfernt.
    /// Dreifach gesichert: (1) kein Setter erzeugt non-zero, (2) Deserialize heilt,
    /// (3) dieser Hardcode ignoriert den Wert selbst bei Korruption.
    /// </summary>
    private static byte GetEffectiveSyncPhase(in CustomTrafficLights ctl, int phaseCount)
    {
        // V443.13: ALWAYS P1 — the sync phase is positional, not content-bound.
        // phaseCount parameter kept for signature compatibility (callers pass it).
        return 1;
    }
    
    /// <summary>
    /// Checks if all non-reference entities in a group are ready for sync.
    /// "Ready" means they are at phaseBeforeSync (waiting to enter P1).
    /// NOT just the state - we check ACTUAL PHASE!
    /// </summary>
    private bool AreAllOthersReady(uint groupId) // V443.56 (H2): toter Parameter entfernt
    {
        // V420.94: Use pre-computed cache instead of iterating all entities
        if (m_GroupStateCache.TryGetValue(groupId, out var cache))
        {
            return cache.AllNonRefReady;
        }

        // Fallback: Group not in cache (shouldn't happen)
        return true;
    }
    
    /// <summary>
    /// Checks if all non-reference entities are currently IN the sync phase (P1).
    /// Used to verify SYNC COMPLETE - everyone must actually BE in P1!
    /// </summary>
    private bool AreAllOthersInSyncPhase(uint groupId, Entity referenceEntity) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (entity == referenceEntity) continue;

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
                return false;

            var ctl = m_CustomTrafficLightsLookup[entity];
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount);
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount);

            if (currentPhase != syncPhase)
                return false;
        }
        return true;
    }
    
    // V422.28: AreAnyOthersWaiting entfernt (unused seit V422.24)

    /// <summary>
    /// Checks if any OTHER entity (non-reference) is currently at their phaseBeforeSync.
    /// Used by REF in SYNCED mode to know if it should rush to its own phaseBeforeSync.
    /// This checks ACTUAL PHASE, not just state - works for SYNCED entities!
    /// </summary>
    private bool AreAnyOthersAtPhaseBeforeSync(uint groupId, Entity referenceEntity) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];
            if (entity == referenceEntity) continue;

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            var ctl = m_CustomTrafficLightsLookup[entity];
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount);
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount);

            // V278 FIX: Check BOTH phaseBeforeSync AND syncPhase!
            // V443.51 (A2 Stelle 4/5): IsOngoingInPhase fuer syncPhase
            if (currentPhase == phaseBeforeSync || IsOngoingInPhase(entity, syncPhase))
                return true;
        }
        return false;
    }
    
    // V451.1 (Polish): verwaistes zweites <summary> ("Checks if all OTHER non-reference entities ... siblings are ready")
    // entfernt — es beschrieb den Sibling-Ready-Check, der mit V259 aus dem Sync-Pfad fiel (s. "V259 FIX: REMOVED
    // allSiblingsReady check" in ApplySyncToIntersections); die Methode dazu gibt es nicht mehr.
    /// <summary>
    /// Checks if the reference entity for a group is ready (waiting for others).
    /// </summary>
    private bool IsReferenceReady(uint groupId) // V443.56 (H2): toter Parameter entfernt
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return false;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_SyncStates.ContainsKey(refEntity))
            return false;
        
        SyncState state = m_SyncStates[refEntity];
        
        // Reference is ready if it's waiting or at ready state
        // OR if it's SYNCED and currently at phase before P1 (continuous sync)
        if (state == SyncState.WAITING_FOR_OTHERS || state == SyncState.READY_FOR_SYNC)
            return true;
        
        if (state == SyncState.SYNCED)
        {
            // In SYNCED mode, check if reference is at phase before P1
            if (m_TrafficLightsLookup.HasComponent(refEntity) &&
                m_CustomPhaseDataLookup.HasBuffer(refEntity))
            {
                var ctl = m_CustomTrafficLightsLookup[refEntity];
                var phaseBuffer = m_CustomPhaseDataLookup[refEntity];
                
                int phaseCount = phaseBuffer.Length;
                byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
                byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
                byte currentPhase = GetSafeCurrentPhase(refEntity, phaseCount); // V119.3b: Safe access
                
                // V110: Ready if:
                // 1. At phaseBeforeSync (waiting)
                // 2. Truly in syncPhase/P1 (Ongoing, not transitioning out)
                // 3. Already PAST P1 (P2, P3, etc.) — V274 below
                // V443.51 (A2 Stelle 5/5): IsOngoingInPhase — Kommentar "Truly ... Ongoing,
                // not transitioning out" war FALSCH (CSG-only). Jetzt WAHR.
                if (currentPhase == phaseBeforeSync || IsOngoingInPhase(refEntity, syncPhase))
                {
                    return true;
                }
                
                // V274 FIX: Check if past syncPhase - handle wrap-around
                if (syncPhase < phaseBeforeSync)
                {
                    // Normal case
                    if (currentPhase > syncPhase && currentPhase < phaseBeforeSync)
                    {
                        return true;
                    }
                }
                else
                {
                    // Wrap-around case
                    if (currentPhase > syncPhase || currentPhase < phaseBeforeSync)
                    {
                        return true;
                    }
                }
            }
        }
        
        return false;
    }
    
    /// <summary>
    /// Checks if the reference entity is currently AT its phaseBeforeSync (waiting point).
    /// Used by non-reference entities to know if they should rush to their own waiting point.
    /// This is specifically checking if REF is WAITING, not just "ready".
    /// </summary>
    private bool IsReferenceAtPhaseBeforeSync(uint groupId) // V443.56 (H2): toter Parameter entfernt
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return false;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_TrafficLightsLookup.HasComponent(refEntity) ||
            !m_CustomPhaseDataLookup.HasBuffer(refEntity) ||
            !m_CustomTrafficLightsLookup.HasComponent(refEntity))
            return false;
        
        var ctl = m_CustomTrafficLightsLookup[refEntity];
        var phaseBuffer = m_CustomPhaseDataLookup[refEntity];
        
        int phaseCount = phaseBuffer.Length;
        byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
        byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
        byte currentPhase = GetSafeCurrentPhase(refEntity, phaseCount); // V119.3b: Safe access
        
        // REF is at waiting point if at phaseBeforeSync
        return currentPhase == phaseBeforeSync;
    }
    
    /// <summary>
    /// V114: Checks if the reference entity is currently IN the sync phase (P1).
    /// Used to coordinate P1 exit - non-REF entities should not leave P1 before REF does!
    /// V443.51 (A2 Stelle 1/5): IsOngoingInPhase statt CSG-only — CSG bleibt waehrend des
    /// gesamten Uebergangs (m_GwTransitionTicks, V443.55: 4+ECT) auf der alten Phase;
    /// CSG-only hielt Non-REFs die volle Spanne ueber den REF-Exit hinaus in P1.
    /// </summary>
    private bool IsReferenceInSyncPhase(uint groupId)
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return false;

        Entity refEntity = m_GroupReferences[groupId];

        if (!m_CustomTrafficLightsLookup.HasComponent(refEntity) ||
            !m_CustomPhaseDataLookup.HasBuffer(refEntity))
            return false;

        var ctl = m_CustomTrafficLightsLookup[refEntity];
        var phaseBuffer = m_CustomPhaseDataLookup[refEntity];

        int phaseCount = phaseBuffer.Length;
        byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)

        // V443.51: CSG == syncPhase UND State == Ongoing (nicht im Uebergang)
        return IsOngoingInPhase(refEntity, syncPhase);
    }
    
    /// <summary>
    /// V211: Updates group references to always use the entity with the LOWEST OFFSET.
    /// This replaces the old "first entity encountered" logic which was arbitrary.
    /// 
    /// Benefits:
    /// - Entity with offset=0 automatically becomes reference
    /// - Changing offset automatically changes who is reference
    /// - No need for manual up/down arrows to reorder
    /// - UI and backend now agree on who is reference
    /// V449.0: Nur Mitglieder mit >= 2 Phasen sind Kandidaten (Spiegel des V119.1-Gates der Hauptschleife;
    /// Begruendung in der Schleife). Eine phasenlose Referenz blockierte die gesamte Gruppe.
    /// </summary>
    private void UpdateGroupReferencesBasedOnOffset(DynamicBuffer<SyncGroup> groups)
    {
        // V443.56 (H2): Gruppen-Index statt allEntities — O(G×M) statt O(G×E).
        for (int g = 0; g < groups.Length; g++)
        {
            uint groupId = groups[g].m_GroupId;
            Entity bestCandidate = Entity.Null;
            ushort lowestOffset = ushort.MaxValue;
            int lowestEntityIndex = int.MaxValue; // Tie-breaker for same offset

            var members = GetGroupMembers(groupId);
            for (int i = 0; i < members.Count; i++)
            {
                var entity = members[i];

                // V449.0 (User-Report 2026-10 "Ampeln verschwinden bei GW"; Analyse workspace/2026-10-13/
                // GW_0Phase_Collision_Analysis.md): Mitglieder mit < 2 Phasen sind KEIN Referenz-Kandidat —
                // Spiegel des V119.1-Gates der Hauptschleife (ApplySyncToIntersections: Length == 0 / < 2 =>
                // skippedNoPhases, continue). Vorher gewann eine 0-Phasen-Kreuzung (CustomPhase gesetzt, GW
                // beigetreten, noch keine Phase angelegt — oder alle Phasen geloescht) mit Default-Offset 0 die
                // Wahl. Folge [SICHER]: Die Referenz wird in der Hauptschleife uebersprungen und landet nie in
                // m_SyncStates (IsReferenceReady immer false); ihr phaseBeforeSync ist 0 und damit nie ein
                // CurrentSignalGroup (IsReferenceAtPhaseBeforeSync immer false); AreAllOutOfSyncPhase und
                // IsOngoingInPhase lesen TrafficLights.m_CurrentSignalGroup — den Vanilla-Signaltakt, mit dem
                // eine phasenlose Kreuzung weiterlaeuft. Die Non-REFs haengen je nach Pfad in BARRIER/UNSYNCED
                // fest oder koppeln sich an diesen Fremd-Takt: keine Synchronisation. Sind ALLE Mitglieder unter
                // 2 Phasen, bleibt bestCandidate Entity.Null (Guard unten) und die bisherige Referenz stehen —
                // wie bei einer leeren Gruppe; die Hauptschleife synct dann ohnehin niemanden. Fuer Gruppen, deren
                // Mitglieder alle >= 2 Phasen haben, bit-identisch. Der Lookup ist hier frisch (Refresh in
                // UpdateSync vor ApplySyncToIntersections, kein Structural Change dazwischen — dieselbe Lookup
                // traegt die Hauptschleife direkt danach).
                if (!m_CustomPhaseDataLookup.HasBuffer(entity) || m_CustomPhaseDataLookup[entity].Length < 2)
                    continue;

                var ctl = m_CustomTrafficLightsLookup[entity];

                if (ctl.m_CycleOffsetSeconds < lowestOffset ||
                    (ctl.m_CycleOffsetSeconds == lowestOffset && entity.Index < lowestEntityIndex))
                {
                    lowestOffset = ctl.m_CycleOffsetSeconds;
                    lowestEntityIndex = entity.Index;
                    bestCandidate = entity;
                }
            }

            if (bestCandidate != Entity.Null)
            {
                Entity currentRef = m_GroupReferences.ContainsKey(groupId) ? m_GroupReferences[groupId] : Entity.Null;

                if (currentRef != bestCandidate)
                {
                    m_GroupReferences[groupId] = bestCandidate;

                    // V211: Reference changed! Reset all entities in this group to BARRIER
                    for (int i = 0; i < members.Count; i++)
                    {
                        var entity = members[i];
                        if (m_SyncStates.ContainsKey(entity))
                        {
                            m_SyncStates[entity] = SyncState.BARRIER;
                        }
                        m_ForceReleaseGraceUntil.Remove(entity);
                    }

                    // Also reset GoTimestamp
                    SetGroupGoTimestamp(groupId, 0);
                    m_BucketSyncDirty = true; // V443.53: neuer REF → neue Buckets

                    if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-V211] Group[{groupId}] reference changed: Entity[{(currentRef != Entity.Null ? currentRef.Index.ToString() : "none")}] -> Entity[{bestCandidate.Index}] (offset={lowestOffset}s) - TRIGGERING RE-SYNC!"); // V426.115: Guards gegen String-Interpolation GC-Druck
                }
            }
        }
    }

    /// <summary>
    /// V211: Gets the offset of the reference entity for a group.
    /// Used to calculate relative offsets.
    /// </summary>
    private ushort GetReferenceOffset(uint groupId)
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return 0;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_CustomTrafficLightsLookup.HasComponent(refEntity))
            return 0;
        
        var refCtl = m_CustomTrafficLightsLookup[refEntity];
        return refCtl.m_CycleOffsetSeconds;
    }
    
    /// <summary>
    /// V268: Gets the duration of the Reference's sync phase (P1).
    /// Used to clamp offsets that would exceed P1 duration.
    /// </summary>
    private uint GetReferenceP1Duration(uint groupId)
    {
        if (!m_GroupReferences.ContainsKey(groupId))
            return 0;
        
        Entity refEntity = m_GroupReferences[groupId];
        
        if (!m_CustomTrafficLightsLookup.HasComponent(refEntity) ||
            !m_CustomPhaseDataLookup.HasBuffer(refEntity))
            return 0;
        
        var refCtl = m_CustomTrafficLightsLookup[refEntity];
        var phaseBuffer = m_CustomPhaseDataLookup[refEntity];
        
        // Get the sync phase (P1)
        // V426.83 (Audit A-3): geklemmt statt return 0 — konsistent mit der Hauptschleife,
        // die bei ungültigem Index effektiv Phase 1 synct. Vorher lieferte ein staler Index
        // Duration 0 → der Offset-Clamp fiel fälschlich auf das 5-Tick-Minimum zurück.
        if (phaseBuffer.Length == 0)
            return 0;
        int syncPhaseIndex = GetEffectiveSyncPhase(refCtl, phaseBuffer.Length) - 1; // 0-indexed
        
        // V443.52 (C1): Reale P1-Gruen-Dauer = Min+1 (Festzeit A1). Fuer den Offset-Clamp
        // (80% von P1-Gruen) — die alte (Min+Max)/2 erlaubte bei Default-Max=300 absurde Offsets.
        var p1Phase = phaseBuffer[syncPhaseIndex];
        uint p1Duration = (uint)p1Phase.m_MinimumDuration + 1;
        
        return p1Duration;
    }
    
    /// <summary>
    /// V272: Anti-Bunching - Checks if all SYNCED intersections with SMALLER offset are already in P1.
    /// 
    /// This prevents "bunching" where all intersections go into P1 simultaneously when their
    /// offset time is reached, ignoring the staggered timing that offsets are meant to provide.
    /// 
    /// KEY IMPROVEMENT over V267/V270:
    /// - Only checks SYNCED intersections!
    /// - BARRIER/UNSYNCED/RUSHING intersections are IGNORED
    /// - This prevents deadlocks where we wait for intersections that can't enter P1 yet
    /// 
    /// Example without this fix:
    /// - REF enters P1 at tick 0
    /// - At tick 30: K2 (offset 5), K3 (offset 10), K4 (offset 15) ALL have offset reached
    /// - Without anti-bunching: All go simultaneously!
    /// - With anti-bunching: K2 goes first, then K3, then K4
    /// </summary>
    private bool AreAllSmallerOffsetsInSyncPhase(uint groupId, ushort myRelativeOffset, Entity callingEntity) // V443.56 (H2): toter Parameter entfernt
    {
        // V420.94: Use pre-computed cache instead of iterating all entities
        //
        // Logic: minOffsetNotInP1 is the smallest offset whose entity is NOT in P1.
        // If myRelativeOffset >= minOffsetNotInP1, then there exists an entity with
        // smaller offset that is not in P1 → return false.
        // If myRelativeOffset < minOffsetNotInP1, all smaller offsets are in P1 → return true.
        // If minOffsetNotInP1 == ushort.MaxValue, all entities are in P1 → return true.

        if (myRelativeOffset == 0)
            return true;

        if (m_GroupStateCache.TryGetValue(groupId, out var cache))
        {
            // All smaller offsets in P1 if: no entity with smaller offset is outside P1
            // This is true when: minOffsetNotInP1 >= myRelativeOffset
            return cache.MinOffsetNotInP1 >= myRelativeOffset;
        }

        // Fallback: Group not in cache (shouldn't happen)
        return true;
    }
    
    /// <summary>
    /// V116: Checks if all entities with offset > 0 have entered P1 in this cycle.
    /// Used to prevent premature GoTimestamp reset that would strand offset entities.
    /// </summary>
    private bool HaveAllOffsetEntitiesEnteredP1OrPastP1(uint groupId) // V443.56 (H2)
    {
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            var entity = members[i];

            if (!m_TrafficLightsLookup.HasComponent(entity) ||
                !m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            // Skip reference
            if (m_GroupReferences.ContainsKey(groupId) && m_GroupReferences[groupId] == entity)
                continue;

            var ctl = m_CustomTrafficLightsLookup[entity];

            // V211: Check if this entity has a RELATIVE offset (not absolute!)
            // Entities with same offset as reference should go with reference, not wait
            ushort absoluteOffset = ctl.m_CycleOffsetSeconds;
            ushort refOffset = GetReferenceOffset(groupId);
            ushort relativeOffset = (absoluteOffset > refOffset) 
                ? (ushort)(absoluteOffset - refOffset) 
                : (ushort)0;
            
            if (relativeOffset == 0)
                continue; // No relative offset - goes with reference, doesn't need tracking
            
            // Entity HAS relative offset - check if they've entered P1 or are past P1
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            
            int phaseCount = phaseBuffer.Length;
            byte syncPhase = GetEffectiveSyncPhase(ctl, phaseCount); // V426.83: geklemmt (Audit A-3)
            byte phaseBeforeSync = (byte)(syncPhase == 1 ? phaseCount : syncPhase - 1);
            byte currentPhase = GetSafeCurrentPhase(entity, phaseCount); // V119.3b: Safe access
            
            // Are they still at phaseBeforeSync? (waiting to enter P1)
            if (currentPhase == phaseBeforeSync)
            {
                // This entity with offset hasn't entered P1 yet!
                return false;
            }
            
            // They're either in P1 or past P1 - that's fine
        }
        
        // All offset entities have entered P1 (or there are none with offset)
        return true;
    }
    
    /// <summary>
    /// Sets all entities in a group to SYNCED state.
    /// Called when all are ready and sync is complete.
    /// </summary>
    private void SetGroupSynced(uint groupId) // V443.56 (H2)
    {
        ValidateGroupPhaseCountsAndWarn(groupId);
        var members = GetGroupMembers(groupId);
        for (int i = 0; i < members.Count; i++)
        {
            m_SyncStates[members[i]] = SyncState.SYNCED;
        }
    }
    
    // ==================== END V91 HELPERS ====================
    
    /// <summary>
    /// Gets the current game hour (0-23) from the TimeSystem.
    /// </summary>
    private int GetCurrentGameHour()
    {
        if (m_TimeSystem == null)
            return 12; // Default to noon if time system not available
        
        // normalizedTime is 0.0 to 1.0 representing a full day
        // 0.0 = midnight, 0.5 = noon, 1.0 = midnight
        float normalizedTime = m_TimeSystem.normalizedTime;
        int hour = (int)(normalizedTime * 24f) % 24;
        return hour;
    }
    
    /// <summary>
    /// Updates the BaseCycleDuration for a group based on its intersections.
    /// Should be called whenever intersections are added or removed from a group.
    /// </summary>
    public void UpdateGroupBaseCycle(uint groupId)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return;
        
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        
        // V229: Use cached query to prevent memory leak!
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        uint maxCycleDuration = 0;
        int intersectionCount = 0;
        try
        {
        entities = query.ToEntityArray(Allocator.Temp);
        
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;
            
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (ctl.m_SyncGroupId != groupId || !ctl.m_UseSyncedCycle)
                continue;
            
            intersectionCount++;
            
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;
            
            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            
            uint cycleDuration = 0;
            for (int p = 0; p < phaseBuffer.Length; p++)
            {
                cycleDuration += GwPhaseTicks(phaseBuffer[p]); // V443.52 (C1)
            }
            
            if (cycleDuration > maxCycleDuration)
                maxCycleDuration = cycleDuration;
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        // V263: Update the group's BaseCycleDuration
        // The duration values are already in consistent units (timer-ticks = ~seconds)
        // Previously divided by 60, causing incorrect values
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                ushort baseCycleDuration = (ushort)System.Math.Min(maxCycleDuration, 65535);
                if (baseCycleDuration < 10) baseCycleDuration = 10; // Minimum 10
                group.m_BaseCycleDuration = baseCycleDuration;
                buffer[i] = group;
                
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] V263: Updated Group[{groupId}] BaseCycle to {baseCycleDuration} (maxCycleDuration={maxCycleDuration}), {intersectionCount} intersections"); // V426.115: Guards gegen String-Interpolation GC-Druck
                break;
            }
        }
    }

    /// <summary>
    /// V106: Sets the GoTimestamp for a group (used for offset calculation).
    /// </summary>
    private void SetGroupGoTimestamp(uint groupId, uint timestamp)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return;
            
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                group.m_GoTimestamp = timestamp;
                buffer[i] = group;
                break;
            }
        }
    }
    
    /// <summary>
    /// V106: Gets the GoTimestamp for a group.
    /// </summary>
    private uint GetGroupGoTimestamp(uint groupId)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return 0;
            
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                return buffer[i].m_GoTimestamp;
            }
        }
        return 0;
    }

    /// <summary>
    /// V112: Validates phase count differences in a group.
    /// Warns (once per group) if any intersection has more than 2 phases difference from others.
    /// V119: Also warns about 1-phase intersections and empty groups.
    /// This doesn't prevent sync but informs users about potential issues.
    /// </summary>
    private void ValidateGroupPhaseCountsAndWarn(uint groupId) // V443.56 (H2)
    {
        if (m_PhaseWarningsIssued.Contains(groupId))
            return;

        int minPhases = int.MaxValue;
        int maxPhases = 0;
        m_ValidateMembersCache.Clear();
        m_ValidateSinglePhaseCache.Clear();
        var validateMembers = m_ValidateMembersCache;
        var singlePhaseEntities = m_ValidateSinglePhaseCache;

        var groupMembers = GetGroupMembers(groupId);
        for (int i = 0; i < groupMembers.Count; i++)
        {
            var entity = groupMembers[i];
            if (!m_CustomPhaseDataLookup.HasBuffer(entity))
                continue;

            var phaseBuffer = m_CustomPhaseDataLookup[entity];
            int phaseCount = phaseBuffer.Length;

            validateMembers.Add((entity, phaseCount));
            if (phaseCount < 2)
                singlePhaseEntities.Add(entity);
            if (phaseCount < minPhases) minPhases = phaseCount;
            if (phaseCount > maxPhases) maxPhases = phaseCount;
        }
        
        bool hasWarning = false;
        
        // V119.6: Warn about empty groups
        if (validateMembers.Count == 0)
        {
            m_PhaseWarningsIssued.Add(groupId);
            Mod.LogWarn($"[GW-WARNING] V119: Group[{groupId}] has NO active members! Consider removing the group.");
            return;
        }
        
        // V119.6: Warn about single-member groups
        if (validateMembers.Count == 1)
        {
            hasWarning = true;
            Mod.LogWarn($"[GW-WARNING] V119: Group[{groupId}] has only 1 member - sync requires at least 2 intersections.");
        }
        
        // V119.6: Warn about 1-phase intersections (they can't sync properly)
        if (singlePhaseEntities.Count > 0)
        {
            hasWarning = true;
            Mod.LogWarn($"[GW-WARNING] V119: Group[{groupId}] contains {singlePhaseEntities.Count} intersection(s) with only 1 phase!");
            Mod.LogWarn($"[GW-WARNING]   1-phase intersections CANNOT be synchronized (minimum 2 phases required).");
            foreach (var entity in singlePhaseEntities)
            {
                Mod.LogWarn($"[GW-WARNING]     Entity[{entity.Index}]: 1 phase (EXCLUDED from sync)");
            }
        }
        
        // Check if difference is > 2
        int difference = maxPhases - minPhases;
        if (difference > 2 && validateMembers.Count >= 2)
        {
            hasWarning = true;
            Mod.LogWarn($"[GW-WARNING] Group[{groupId}] has intersections with very different phase counts!");
            Mod.LogWarn($"[GW-WARNING]   Min phases: {minPhases}, Max phases: {maxPhases} (difference: {difference})");
            Mod.LogWarn($"[GW-WARNING]   For best synchronization, intersections should have similar phase counts (within ±2).");
            Mod.LogWarn($"[GW-WARNING]   The sync will still work, but timing may not be optimal.");

            // V420.92: Track for UI
            AddGroupWarning(groupId, $"Phase count mismatch: {minPhases} to {maxPhases} phases (diff: {difference})");

            foreach (var (entity, phases) in validateMembers)
            {
                Mod.LogWarn($"[GW-WARNING]     Entity[{entity.Index}]: {phases} phases");
            }
        }
        
        if (hasWarning)
        {
            m_PhaseWarningsIssued.Add(groupId);
        }
    }
    
    /// <summary>
    /// V112: Resets the warning for a group (call when group composition changes).
    /// </summary>
    private void ResetPhaseWarningForGroup(uint groupId)
    {
        m_PhaseWarningsIssued.Remove(groupId);
    }

    /// <summary>
    /// Creates or finds the singleton manager entity.
    /// V442.44: Logging auf INFO angehoben — ob die Entity deserialisiert wurde oder neu
    /// erstellt werden musste, ist diagnostisch entscheidend fuer GW-Persistierung.
    /// </summary>
    private void CreateOrFindManagerEntity()
    {
        // V229: Use cached query to prevent memory leak!
        var query = GetOrCreateSyncGroupManagerQuery();
        if (!query.IsEmpty)
        {
            // V218: SAFE try-finally pattern
            NativeArray<Entity> entities = default;
            try
            {
                entities = query.ToEntityArray(Allocator.Temp);
                if (entities.Length > 0)
                {
                    m_ManagerEntity = entities[0];
                    // V442.96 (Testrunden-Befund "8 manager entities found"): Alt-Saves aus
                    // der Zeit VOR dem V422.15-OnGamePreload-Destroy tragen akkumulierte
                    // Manager-Zombies fuer immer mit — das Preload raeumt nur die EIGENE
                    // Runtime-Referenz ab, nie deserialisierte Alt-Bestaende. Riskant, weil
                    // entities[0] Query-Reihenfolge-abhaengig ist: kippt die Reihenfolge,
                    // wechseln Gruppen-Buffer und NextGroupId still. Self-Healing nach dem
                    // STALE-ZONE-1-Muster: die Entity mit dem GROESSTEN SyncGroup-Buffer
                    // ueberlebt (die Kreuzungs-Wahrheit merged MergeGroupsFromIntersections
                    // gleich danach hinein), NextGroupId = Maximum ueber ALLE Manager
                    // (verhindert ID-Kollisionen mit Gruppen, die nur der Verlierer kannte),
                    // die restlichen Zombies werden ZERSTOERT — einmalig, danach ist der
                    // Save dauerhaft sauber.
                    if (entities.Length > 1)
                    {
                        var zombieBufferLookup = GetBufferLookup<SyncGroup>(true);
                        int bestLen = -1;
                        uint maxNextGroupId = 0;
                        foreach (var candidate in entities)
                        {
                            int len = zombieBufferLookup.HasBuffer(candidate) ? zombieBufferLookup[candidate].Length : -1;
                            if (len > bestLen)
                            {
                                bestLen = len;
                                m_ManagerEntity = candidate;
                            }
                            if (EntityManager.HasComponent<SyncGroupManager>(candidate))
                            {
                                uint next = EntityManager.GetComponentData<SyncGroupManager>(candidate).m_NextGroupId;
                                if (next > maxNextGroupId) maxNextGroupId = next;
                            }
                        }
                        int destroyed = 0;
                        foreach (var candidate in entities)
                        {
                            if (candidate != m_ManagerEntity)
                            {
                                EntityManager.DestroyEntity(candidate);
                                destroyed++;
                            }
                        }
                        if (EntityManager.HasComponent<SyncGroupManager>(m_ManagerEntity))
                        {
                            var survivorManager = EntityManager.GetComponentData<SyncGroupManager>(m_ManagerEntity);
                            if (maxNextGroupId > survivorManager.m_NextGroupId)
                            {
                                survivorManager.m_NextGroupId = maxNextGroupId;
                                EntityManager.SetComponentData(m_ManagerEntity, survivorManager);
                            }
                        }
                        Mod.LogWarn($"[SyncGroupSystem] {entities.Length} manager entities found (legacy accumulation) — kept Index={m_ManagerEntity.Index} (largest buffer, {bestLen} group(s)), destroyed {destroyed} zombie(s), NextGroupId>={maxNextGroupId}");
                    }
                    // V442.44: INFO — Entity existiert (deserialisiert oder aus vorherigem Runtime).
                    // Buffer-Laenge sagt, ob die Gruppen mitgekommen sind.
                    var bufferLookup = GetBufferLookup<SyncGroup>(true);
                    int bufLen = bufferLookup.HasBuffer(m_ManagerEntity) ? bufferLookup[m_ManagerEntity].Length : -1;
                    Mod.LogInfo($"[SyncGroupSystem] Found existing manager entity Index={m_ManagerEntity.Index}, buffer={bufLen} group(s)");
                }
            }
            finally
            {
                if (entities.IsCreated)
                    entities.Dispose();
            }
            return;
        }

        // Create new manager entity — kein Save-Daten vorhanden oder Entity nicht serialisiert
        m_ManagerEntity = EntityManager.CreateEntity();
        EntityManager.AddComponentData(m_ManagerEntity, new SyncGroupManager());
        EntityManager.AddBuffer<SyncGroup>(m_ManagerEntity);

        // V442.44: INFO (nicht DEBUG) — das ist ein WARNSIGNAL: wenn dies nach einem Load
        // erscheint, wurde die Manager-Entity nicht serialisiert und die Gruppen muessen
        // aus den Kreuzungsdaten rekonstruiert werden (MergeGroupsFromIntersections).
        Mod.LogInfo("[SyncGroupSystem] Created NEW manager entity (no existing found) — groups will be reconstructed from intersections");
    }

    /// <summary>
    /// Creates a new sync group with the given name and cycle duration.
    /// Returns the new group's ID.
    /// </summary>
    public uint CreateGroup(string name, ushort cycleDuration)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            CreateOrFindManagerEntity();
        }

        // Get next ID
        var manager = m_SyncGroupManagerLookup[m_ManagerEntity];
        uint newId = manager.m_NextGroupId;
        manager.m_NextGroupId++;
        m_SyncGroupManagerLookup[m_ManagerEntity] = manager;

        // Add new group to buffer
        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        buffer.Add(new SyncGroup(newId, name, cycleDuration));

        m_CycleWarningsDirty = true; // V443.41: Gruppenmenge geaendert (ComputeCycleWarnings iteriert Gruppen)

        Mod.LogInfo($"[SyncGroupSystem] Created group '{name}' with ID {newId}, cycle {cycleDuration}s");
        
        return newId;
    }

    /// <summary>
    /// Deletes a sync group by ID.
    /// Also clears any intersection references to this group.
    /// Returns true if the group was found and deleted.
    /// </summary>
    public bool DeleteGroup(uint groupId)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return false;
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                buffer.RemoveAt(i);
                Mod.LogInfo($"[SyncGroupSystem] Deleted group {groupId}");
                
                // Clear references from any intersections that were in this group
                ClearIntersectionReferencesToGroup(groupId);

                // V426.87 (D-1): Group-Warnungen miträumen — sonst bleiben Einträge für gelöschte
                // Group-IDs im Dictionary (Memory + stale UI-Warnung bei Group-ID-Wiederverwendung).
                m_GroupWarnings.Remove(groupId);
                m_CycleWarnings.Remove(groupId); // V426.91 (C-9): auch Live-Cycle-Warnungen entfernen
                // V443.41: Das Remove oben bleibt bewusst AUSSERHALB des Dirty-Gates (geloeschte Gruppe braucht
                // keinen Recompute). Dirty trotzdem: ClearIntersectionReferencesToGroup hat Mitgliedschaften
                // geaendert, und der naechste Compute soll fuer die Restgruppen auf frischem Stand laufen.
                m_CycleWarningsDirty = true;

                return true;
            }
        }
        return false;
    }
    
    /// <summary>
    /// Clears sync group references from all intersections that reference the given group ID.
    /// </summary>
    private void ClearIntersectionReferencesToGroup(uint groupId)
    {
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        int clearedCount = 0;
        try
        {
        entities = GetOrCreateSyncedIntersectionsQuery().ToEntityArray(Allocator.Temp); // V445.4 (M-2/N-3): gemeinsame Lazy-Init mit Exclude
        
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            if (!m_CustomTrafficLightsLookup.HasComponent(entity))
                continue;
            
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (ctl.m_SyncGroupId == groupId)
            {
                // V449.0: Formel-Quelle CustomTrafficLights.ClearSyncMembership — die acht Zuweisungen (V422.01
                // Sync-Felder, V445.7 ClearSyncGroupDefinition, V426.84 avoid/manual) standen hier und in
                // RemoveIntersectionFromGroup inline; die Begruendungen stehen jetzt woertlich an der Quelle.
                // Bit-identisch (gleiche Reihenfolge, gleiche Werte).
                ctl.ClearSyncMembership();
                m_CustomTrafficLightsLookup[entity] = ctl;
                clearedCount++;
            }
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        if (clearedCount > 0)
        {
            // V427.5 (F2): Flow-Rivers-Green-Wave-Overlay invalidieren (Node-Schreiber ohne Updated-Tag)
            World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRiversSystem>().Invalidate();
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] Cleared {clearedCount} intersection references to deleted group {groupId}"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }

    // V445.6 (Qualitaets-Pass, toter Code): GetGroupTimer (0 Aufrufer) und GetGroup (einziger Aufrufer war
    // GetGroupTimer) ENTFERNT — als Kette, damit keine neue tote Wurzel entsteht (V445.4-Lehre). Beweis: Skript
    // find_dead_members + Grep "\bGetGroup(" / "GetGroupTimer(" ueber Backend und TLEFrontend/src = nur Definitionen.
    // Gruppen-Lookups im Betrieb laufen ueber den SyncGroup-Buffer direkt (GetAllGroups / Buffer-Schleifen).

    // V422.18: Leichtgewichtiger Group-Count ohne NativeArray-Allokation
    public int GetGroupCount()
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
            return 0;
        if (!m_SyncGroupLookup.HasBuffer(m_ManagerEntity))
            return 0;
        return m_SyncGroupLookup[m_ManagerEntity].Length;
    }

    /// <summary>
    /// Gets all sync groups.
    /// Caller must dispose the returned array!
    /// </summary>
    public NativeArray<SyncGroup> GetAllGroups(Allocator allocator)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return new NativeArray<SyncGroup>(0, allocator);
        }

        if (!m_SyncGroupLookup.HasBuffer(m_ManagerEntity))
        {
            return new NativeArray<SyncGroup>(0, allocator);
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        var result = new NativeArray<SyncGroup>(buffer.Length, allocator);
        for (int i = 0; i < buffer.Length; i++)
        {
            result[i] = buffer[i];
        }
        return result;
    }

    /// <summary>
    /// Renames a sync group.
    /// Returns true if the group was found and renamed.
    /// </summary>
    public bool RenameGroup(uint groupId, string newName)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return false;
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                group.SetName(newName);
                buffer[i] = group;
                Mod.LogInfo($"[SyncGroupSystem] Renamed group {groupId} to '{newName}'");
                
                // Propagate to all intersections in this group
                PropagateGroupSettingsToIntersections(groupId);
                
                return true;
            }
        }
        return false;
    }

    /// <summary>
    /// Sets time windows for when a sync group should be active.
    /// Returns true if the group was found and updated.
    /// </summary>
    public bool SetGroupTimeWindows(uint groupId, bool alwaysActive,
        byte tw1Start, byte tw1End,
        byte tw2Start, byte tw2End,
        byte tw3Start, byte tw3End)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            return false;
        }

        var buffer = m_SyncGroupLookup[m_ManagerEntity];
        for (int i = 0; i < buffer.Length; i++)
        {
            if (buffer[i].m_GroupId == groupId)
            {
                var group = buffer[i];
                group.m_AlwaysActive = alwaysActive;
                group.m_TimeWindow1Start = tw1Start;
                group.m_TimeWindow1End = tw1End;
                group.m_TimeWindow2Start = tw2Start;
                group.m_TimeWindow2End = tw2End;
                group.m_TimeWindow3Start = tw3Start;
                group.m_TimeWindow3End = tw3End;
                buffer[i] = group;
                
                if (Mod.IsDebugLoggingEnabled) // V426.115: Guards gegen String-Interpolation GC-Druck
                {
                    if (alwaysActive)
                    {
                        Mod.LogDebug($"[SyncGroupSystem] Group {groupId} set to always active");
                    }
                    else
                    {
                        Mod.LogDebug($"[SyncGroupSystem] Group {groupId} time windows: {tw1Start}-{tw1End}, {tw2Start}-{tw2End}, {tw3Start}-{tw3End}");
                    }
                }
                
                // Propagate to all intersections in this group
                PropagateGroupSettingsToIntersections(groupId);
                
                return true;
            }
        }
        return false;
    }
    
    /// <summary>
    /// Propagates group settings (name, time windows, etc.) to all intersections in the group.
    /// This ensures the embedded group data in each intersection is kept in sync.
    /// </summary>
    private void PropagateGroupSettingsToIntersections(uint groupId)
    {
        if (groupId == 0) return;
        
        // Get the group settings
        var groupBuffer = m_SyncGroupLookup[m_ManagerEntity];
        SyncGroup? foundGroup = null;
        
        for (int i = 0; i < groupBuffer.Length; i++)
        {
            if (groupBuffer[i].m_GroupId == groupId)
            {
                foundGroup = groupBuffer[i];
                break;
            }
        }
        
        if (!foundGroup.HasValue) return;
        var group = foundGroup.Value;

        // V229: Use cached query to prevent memory leak! V445.4 (M-2/N-3): gemeinsame Lazy-Init mit Exclude.
        var query = GetOrCreateSyncedIntersectionsQuery();
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        int updateCount = 0;
        try
        {
        entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);
        
        foreach (var entity in entities)
        {
            var ctl = m_CustomTrafficLightsLookup[entity];
            if (ctl.m_SyncGroupId == groupId)
            {
                ctl.SetSyncGroupName(group.GetName());
                ctl.SetSyncGroupBaseCycle(group.m_BaseCycleDuration);
                ctl.SetSyncGroupAlwaysActive(group.m_AlwaysActive);
                ctl.SetSyncGroupTimeWindows(
                    group.m_TimeWindow1Start, group.m_TimeWindow1End,
                    group.m_TimeWindow2Start, group.m_TimeWindow2End,
                    group.m_TimeWindow3Start, group.m_TimeWindow3End
                );
                m_CustomTrafficLightsLookup[entity] = ctl;
                updateCount++;
            }
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        if (updateCount > 0)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] Propagated group {groupId} settings to {updateCount} intersections"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }

    // V445.6 (Qualitaets-Pass, toter Code): CountIntersectionsInGroup (Einzelgruppen-Scan ueber alle CTL-Entities)
    // ENTFERNT — seit V443.40 (CountAllGroupMembers, EIN Scan fuer alle Gruppen) ohne Aufrufer (Skript
    // find_dead_members + Grep "CountIntersectionsInGroup(" ueber Backend und TLEFrontend/src = nur Definition).

    // V443.40 (N-1 Perf): Alle Gruppen-Mitgliederzahlen in EINEM Scan statt G separaten CountIntersectionsInGroup-
    // Aufrufen (Methode V445.6 entfernt) (je ToEntityArray + Loop ueber ALLE CTL-Entities). Bei G=10 Gruppen und 200 Entities: 9 redundante
    // ToEntityArray-Allokationen (~29 KB/s GC) + 1800 redundante Iterationen/s eliminiert. Gecachtes Dictionary
    // wird wiederverwendet (Clear statt new). Aufrufer: UISystem.UIBindings.GetMainPanel (einziger).
    // V443.42 (N-6 Audit): Gibt den internen Cache als Referenz zurueck — NUR bis zum naechsten Aufruf gueltig.
    // Der Aufrufer muss die Werte sofort konsumieren (nicht speichern). Bei Bedarf: IReadOnlyDictionary.
    private Dictionary<uint, int> m_GroupMemberCountCache = new();
    public Dictionary<uint, int> CountAllGroupMembers()
    {
        m_GroupMemberCountCache.Clear();
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        using var entities = query.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < entities.Length; i++)
        {
            uint gid = m_CustomTrafficLightsLookup[entities[i]].m_SyncGroupId;
            if (gid > 0)
            {
                m_GroupMemberCountCache.TryGetValue(gid, out int c);
                m_GroupMemberCountCache[gid] = c + 1;
            }
        }
        return m_GroupMemberCountCache;
    }

    /// <summary>
    /// Data structure for intersection details in a sync group
    /// </summary>
    public struct IntersectionInfo
    {
        public Entity Entity;
        public int Index;              // Display index (1-based)
        public ushort CycleOffset;     // Offset in TL-Ticks (internal; V445.4: "frames" war stale seit V422.21)
        // V445.4 (N-3): OffsetRealSeconds ENTFERNT — vom Frontend nie gelesen (Vollgrep TLEFrontend/src: 0 Treffer).
        public byte SyncPhaseIndex;
        public bool UseSyncedCycle;
        public uint TotalCycleDuration;
        public int PhaseCount;
        public uint CurrentPhaseProgress; // How far into current cycle (0-100%)
        public int CurrentPhaseIndex;     // Which phase is currently active (0-based)
        public bool IsSyncPhaseActive;    // Is the sync phase (green wave phase) currently active?
        public bool IsWaiting;            // V421.00: Phase minimum reached, waiting for switch
        public bool IsReference;          // Is this the reference intersection (position 0)?
        public int Position;              // Position in group for ordering (0 = first/reference)
        
        // V443.40 (N-4): Extended stats (V15) ENTFERNT — 6 Felder (EdgeCount/TotalLaneCount/
        // LeftLaneCount/StraightLaneCount/RightLaneCount/PedestrianLaneCount) wurden seit V15 NIE
        // befuellt (GetIntersectionsInGroup Z4318 setzt sie nicht) und NIE gelesen (0 Konsumenten
        // im Vollgrep). Geplantes Feature das nie fertig gebaut wurde (C2VM-Legacy-Vorsatz).
    }
    
    /// <summary>
    /// Gets detailed information about all intersections in a specific group.
    /// Returns a list sorted by offset (lowest first = start of green wave).
    /// </summary>
    public List<IntersectionInfo> GetIntersectionsInGroup(uint groupId)
    {
        var result = new List<IntersectionInfo>();
        if (groupId == 0) return result;
        
        // V229: Use cached query to prevent memory leak!
        var query = GetOrCreateReadOnlyTrafficLightsQuery();
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entities = default;
        try
        {
        entities = query.ToEntityArray(Allocator.Temp);
        
        int index = 1;
        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            var ctl = m_CustomTrafficLightsLookup[entity];
            
            if (ctl.m_SyncGroupId == groupId)
            {
                // Calculate total cycle duration from phases
                uint totalCycle = 0;
                int phaseCount = 0;
                // V443.56 (N10): phaseMaxDurations ENTFERNT — war Relikt der alten (Min+Max)/2-Formel,
                // seit V443.52 durch GwPhaseTicks ersetzt. Befuellt, nie gelesen (Vollgrep: 0 Leser).
                // V445.7 (Audit N-18): phaseMinDurations-Liste ENTFERNT — je Mitglied und Aufruf eine new List<uint>(),
                // gelesen wurde daraus genau EIN Element (Min-Dauer der aktuellen Phase); jetzt direkt aus dem Phasen-
                // Buffer unten. Die Aufrufer (GetMainPanel, GW-Overlay-Refresh) rufen diese Methode wiederholt. Der
                // Buffer-Handle bleibt bis zur Nutzung gueltig (Main-Thread, kein Structural Change in dieser Methode).
                bool hasPhaseBuffer = m_CustomPhaseDataLookup.HasBuffer(entity);
                DynamicBuffer<CustomPhaseData> phaseBuffer = default;
                if (hasPhaseBuffer)
                {
                    phaseBuffer = m_CustomPhaseDataLookup[entity];
                    phaseCount = phaseBuffer.Length;
                    for (int p = 0; p < phaseBuffer.Length; p++)
                    {
                        // V443.52 (C1): GW-Festzeit-Formel
                        totalCycle += GwPhaseTicks(phaseBuffer[p]);
                    }
                }
                
                // === READ REAL TRAFFIC LIGHT STATE ===
                int currentPhaseIndex = 0;
                uint currentPhaseProgress = 0;
                bool isSyncPhaseActive = false;
                bool isWaiting = false;  // V421.00: Phase minimum reached, waiting
                
                // Get actual current phase from Game.Net.TrafficLights
                if (m_TrafficLightsLookup.HasComponent(entity))
                {
                    var trafficLights = m_TrafficLightsLookup[entity];
                    // m_CurrentSignalGroup is 1-indexed, convert to 0-indexed
                    currentPhaseIndex = trafficLights.m_CurrentSignalGroup > 0 
                        ? trafficLights.m_CurrentSignalGroup - 1 
                        : 0;
                    
                    // Check if sync phase is currently active
                    // V426.83 (Audit A-3): geklemmter Index — Anzeige konsistent mit Sync-Logik
                    isSyncPhaseActive = (currentPhaseIndex == GetEffectiveSyncPhase(ctl, phaseCount) - 1);
                    
                    // Calculate progress within current phase using CustomTrafficLights.m_Timer
                    // Progress: 0-50% = towards minimum, 50+ = past minimum (overflow/ready to switch)
                    if (hasPhaseBuffer && currentPhaseIndex < phaseCount) // V445.7: direkt aus dem Buffer (s.o.); ohne Buffer ist phaseCount 0 wie vorher
                    {
                        uint minDur = phaseBuffer[currentPhaseIndex].m_MinimumDuration;
                        uint timer = ctl.m_Timer;
                        
                        if (timer >= minDur)
                        {
                            // V421.00: Past minimum - 100% + waiting flag for pulse animation
                            currentPhaseProgress = 100;
                            isWaiting = true;
                        }
                        else
                        {
                            // V421.00: 0-100% progress toward minimum
                            currentPhaseProgress = minDur > 0 ? (timer * 100) / minDur : 0;
                        }
                    }
                }
                
                result.Add(new IntersectionInfo
                {
                    Entity = entity,
                    Index = index++,
                    CycleOffset = ctl.m_CycleOffsetSeconds,
                    SyncPhaseIndex = 0, // V443.13: ALWAYS P1 (display consistent with GetEffectiveSyncPhase)
                    UseSyncedCycle = ctl.m_UseSyncedCycle,
                    TotalCycleDuration = totalCycle,
                    PhaseCount = phaseCount,
                    CurrentPhaseProgress = currentPhaseProgress,
                    CurrentPhaseIndex = currentPhaseIndex,
                    IsSyncPhaseActive = isSyncPhaseActive,
                    IsWaiting = isWaiting,  // V421.00
                    IsReference = false, // Will be set after sorting
                    Position = 0         // Will be set after sorting
                });
            }
        }
        
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }
        
        // V122: Stable sort by offset (ascending), then by Entity.Index for consistency
        // This ensures the order is deterministic even when multiple intersections have the same offset
        result.Sort((a, b) => {
            int offsetCompare = a.CycleOffset.CompareTo(b.CycleOffset);
            if (offsetCompare != 0) return offsetCompare;
            // Same offset: sort by Entity.Index for stable, reproducible ordering
            return a.Entity.Index.CompareTo(b.Entity.Index);
        });
        
        // Re-index after sorting and set Position/IsReference
        // V426.87 (D-6 Teil-Fix): IsReference = ERSTES Mitglied mit aktiviertem Sync, NICHT bedingungslos
        // i==0. Die Simulation wählt die REF als niedrigsten Offset MIT m_UseSyncedCycle
        // (UpdateGroupReferencesBasedOnOffset); da die Liste offset-asc + Entity.Index-sortiert ist (gleicher
        // Tie-Break), entspricht das erste synchronisierte Element der Sim-REF. Verhindert, dass die UI bei
        // einem sync-deaktivierten Offset-0-Mitglied eine falsche REF + verzerrte relative Offsets anzeigt.
        // (Hinweis: KEINE Zeilen werden versteckt — der UX-Teil von D-6 bleibt bewusst unangetastet.)
        // V449.0: ... UND >= 2 Phasen — Spiegel des Referenz-Guards in UpdateGroupReferencesBasedOnOffset (die Sim
        // ueberspringt Kandidaten ohne Buffer oder mit < 2 Phasen; PhaseCount ist hier 0 ohne Buffer). Ohne diesen
        // Spiegel zeigten Panel und Dashboard (relative Offsets, GwDashboardBindings) eine 0-Phasen-Kreuzung als
        // REF, waehrend die Sim das naechste Mitglied nimmt. Bit-identisch, wenn alle Mitglieder >= 2 Phasen haben.
        int refIndex = -1;
        for (int i = 0; i < result.Count; i++)
        {
            if (result[i].UseSyncedCycle && result[i].PhaseCount >= 2) { refIndex = i; break; }
        }
        for (int i = 0; i < result.Count; i++)
        {
            var info = result[i];
            info.Index = i + 1;
            info.Position = i;
            info.IsReference = (i == refIndex); // refIndex == -1 (kein Mitglied synct) → keine REF, wie die Sim
            result[i] = info;
        }
        
        return result;
    }
    
    // V445.4 (Audit N-3): Tote 3.1.0-Infrastruktur ENTFERNT (Vollgrep Backend + TLEFrontend/src 2026-10-12, je 0
    // Aufrufer; die Frontend-Bindings CallMoveIntersectionUp/Down + CallSetIntersectionOffset waren schon seit
    // V422.28 weg): MoveIntersectionUp, MoveIntersectionDown, SetIntersectionOffset (nur von den beiden und von
    // SetIntersectionOffsetRealSeconds gerufen), RefreshGroupReferenceAfterOffsetChange (nur von
    // SetIntersectionOffset gerufen) und SetIntersectionOffsetRealSeconds (V443.54 K8 als tot dokumentiert).
    // Offset-Aenderungen laufen ueber UISystem.UIBindings.CallUpdateSyncSettings; die REF-Neuwahl nach einem
    // Offset-Wechsel macht UpdateGroupReferencesBasedOnOffset (Pre-Pass in ApplySyncToIntersections) jeden Tick.

    /// <summary>
    /// Removes an intersection from its sync group and resets it to standalone operation.
    /// </summary>
    /// <param name="entity">The intersection entity to remove</param>
    /// <returns>True if successful</returns>
    public bool RemoveIntersectionFromGroup(Entity entity)
    {
        if (!m_CustomTrafficLightsLookup.HasComponent(entity)) return false;
        
        var ctl = m_CustomTrafficLightsLookup[entity];
        uint oldGroupId = ctl.m_SyncGroupId;
        
        // V112: Reset phase warning for this group so it can be re-evaluated
        ResetPhaseWarningForGroup(oldGroupId);
        
        // V449.0: Formel-Quelle CustomTrafficLights.ClearSyncMembership — die acht Zuweisungen (V422.01
        // Sync-Felder + Sequential, V445.7 ClearSyncGroupDefinition, V426.84 avoid/manual) standen hier und in
        // ClearIntersectionReferencesToGroup inline; die Begruendungen stehen jetzt woertlich an der Quelle.
        // Dritter Konsument: der Load-Heal in PatchedTrafficLightInitializationSystem (GW-Mitglied ohne Phasen).
        // Bit-identisch (gleiche Reihenfolge, gleiche Werte).
        ctl.ClearSyncMembership();

        m_CustomTrafficLightsLookup[entity] = ctl;

        m_CycleWarningsDirty = true; // V443.41: Mitgliedschaft geaendert (Entity faellt aus der Gruppenrechnung)

        // V427.5 (F2): Flow-Rivers-Green-Wave-Overlay invalidieren (Node-Schreiber ohne Updated-Tag)
        World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRiversSystem>().Invalidate();

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SyncGroupSystem] Removed intersection {entity.Index} from group {oldGroupId}"); // V426.115: Guards gegen String-Interpolation GC-Druck
        return true;
    }
}
