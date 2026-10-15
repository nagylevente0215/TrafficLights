using C2VM.TrafficToolEssentials.Components;
using Colossal.Collections;   // V444.13: NativeAccumulator<T> / IAccumulable<T> (Vanilla-Muster CountVehicleDataSystem)
using Game;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow;

/// <summary>
/// V444.0: Service Vehicle Time Windows — blockiert Service-Dispatch ausserhalb konfigurierter Zeitfenster.
///
/// MECHANISMUS [SICHER am Decomp]:
/// SimulationUtils.TickServiceRequest (SimulationUtils.cs:180-186) returned false wenn
/// m_Cooldown > 0 UND SkipCooldown NICHT gesetzt. Wir setzen m_Cooldown=2 + loeschen SkipCooldown
/// auf ServiceRequests BEVOR die Vanilla-Dispatch-Jobs laufen.
///
/// Cooldown=2 statt 1: TickServiceRequest prueft m_Cooldown==0 VOR dem Dekrement (Z182), DANN
/// dekrementiert (Z183: m_Cooldown = max(0, m_Cooldown-1)). Mit Wert 2: Vanilla sieht 2!=0
/// (result=false, kein Dispatch), dekrementiert auf 1. Naechster Dispatch-Frame (16 Frames
/// spaeter): unser System setzt wieder auf 2. [SELBSTKORREKTUR: Check ist VOR Dekrement.]
///
/// ORDERING: UpdateAt + 4x UpdateBefore gegen die Dispatch-Systeme (registriert in Mod.SystemSetup).
/// UPDATE-TAKT: 16 Frames (identisch zu den Dispatch-Systemen, Decomp GarbageCollectorDispatchSystem.cs:507).
/// V444.14 [SICHER am Decomp UpdateSystem.cs:382-455 + 484-489]: JEDES UpdateBefore erzeugt einen EIGENEN Eintrag in
/// der Update-Liste direkt vor seinem Referenz-System und ERBT dessen Frame-Offset; UpdateAt erzeugt einen fuenften
/// Eintrag mit eigenem Spread-Offset. OnUpdate wird deshalb bis zu 5x je 16 Frames aufgerufen (Log 2026-10-04:
/// drei gleichlautende Zeilen innerhalb von 250 ms — der Logger-Dedup kappt bei 3, es koennen mehr gewesen sein).
/// CYCLE-GUARD (V444.14): Die schwere Arbeit (Zeit, Dichteprofil, Sperr-Berechnung, Recall-/Mengen-Jobs, Diagnose)
/// laeuft NUR im ERSTEN Lauf eines 16er-Zyklus (frameIndex >> 4, m_LastHeavyCycle). Jeder weitere Lauf legt nur den
/// Cooldown-Nachschlag (ScheduleBlockJobs) direkt vor "seinem" Dispatch-System nach — das schliesst Requests, die
/// mit Cooldown 0 zwischen zwei Laeufen entstanden sind. Kennzahl runs=/offs= in der Diagnose-Zeile.
///
/// DICHTIGKEIT (V444.14-Analyse, korrigiert Audit-Befund N-2): Bestands-Requests sind per Cooldown=2 zu 100 %
/// dicht (TickServiceRequest prueft vor dem Dekrement). Neue Requests (Cooldown 0) sieht der Block-Job des Laufs
/// unmittelbar VOR dem jeweiligen Dispatch-System (Before-Eintrag, gleicher Frame) — kein Frame-Offset-Leck.
/// Verbleibende, GEWOLLTE Luecke: Requests mit PathInformation (Fahrzeugsuche lief vor Sperrbeginn an) sind aus
/// der Block-Query ausgenommen und koennen noch dispatchen; das Fahrzeug wird im naechsten Zyklus per Disabled
/// zurueckgerufen. Beweiszahl recallMiss=x/y (Fahrzeuge ohne Disabled im stationaeren Sperrzustand, s. Recall-Jobs).
///
/// TAGESZEIT: TimeSystem.normalizedTime (float 0.0-1.0, 0.0=Mitternacht, 0.5=Mittag, Decomp TimeSystem.cs:36).
/// RUSH HOUR: Median-Maske (TrafficDensityProfile.m_RushMask) aus dem 5-Tage-Ring — seit V444.16 ohne WorkDay-Heuristik.
///
/// SAVEGAME: V444.2 — Config liegt auf einer Manager-Entity (TrafficRulesConfig + TrafficRulesMarker,
/// Components/TrafficRulesConfig.cs). Pro Savegame persistiert, SyncGroupSystem-Pattern.
/// m_Cooldown (byte) auf ServiceRequest wird nur zur Laufzeit injiziert (Cooldown=2), zerfaellt
/// in 2 Ticks = 32 Frames (&lt;0.5s) wenn Mod entfernt wird (ServiceRequest.cs:25-26).
///
/// PERFORMANCE: IJobChunk + ScheduleParallel. Cooldown-Jobs auf ServiceRequest (RW),
/// Recall-Jobs auf Fahrzeug-Komponenten (GarbageTruck/PostVan/MaintenanceVehicle/PoliceCar RW). ~0.01ms.
/// V444.13: Mengen-Jobs fuer Post/Muell (4x ReadOnly, ScheduleParallel). Die WaitingVolume-Jobs iterieren
/// Request-ENTITIES (O(Requests), Burst-parallel) — bei 100k Requests geschaetzt deutlich unter 1 ms je
/// 16 Frames [ANNAHME, per Diagnose-Zeile messen].
/// V444.14 (Audit M-2): KEIN Main-Thread-Sync mehr. Vanilla-Muster CountVehicleDataSystem.cs:404-414 — die
/// Ergebnisse der Mengen-/Recall-Jobs werden im NAECHSTEN Zyklus gelesen (16 Frames Latenz; UI pusht 1/s),
/// alle Jobs haengen ueber Dependency am Entities-Dependency-System (die Dispatch-Systeme erben den Handle fuer
/// ServiceRequest automatisch), m_JobHandle.Complete() am Zyklus-Anfang ist nach 16 Frames ein No-Op (Kennzahl
/// own=). CompleteDependency() entfaellt: CalculateEntityCount braucht keinen Fence — Entities-Decomp
/// EntityQueryImpl.cs:180-184 ruft nur SyncFilterTypes(), das AUSSCHLIESSLICH fuer Change-Filter (:854-861) und
/// IEnableableComponent-Typen (:863-871) CompleteWriteDependency ausloest; die gezaehlten Queries (Request-/Vehicle-/
/// PKW-Queries, 17 Typen) haben weder Filter noch Enableable-Typen (Decomp-Grep V444.14). Die Prefab-Queries mit
/// Locked=IEnableable werden nie gezaehlt, nur per IsEmptyIgnoreFilter/ToComponentDataArray gelesen (synchronisiert selbst).
/// Bei allen Modi = Off: fruehes Return, nahezu null Kosten (nur das Leeren der fuenf Summen-Container).
/// </summary>
[UpdateInGroup(typeof(SimulationSystemGroup))]
public partial class ServiceTimeWindowSystem : GameSystemBase
{
    // V444.17 M-5: HOUR + 4 RUSH_-Konstanten ENTFERNT (toter Heuristik-Pfad, seit V444.16 ohne Aufrufer).
    // Rush-Erkennung laeuft ausschliesslich ueber die Median-Maske (TrafficDensityProfile.m_RushMask).

    // V444.2: Manager-Entity fuer per-Savegame TrafficRulesConfig (SyncGroupSystem-Pattern).
    // Ersetzt die globale .coc-Datei — jede Stadt hat eigene Rush Hours.
    private Entity m_ManagerEntity;
    private EntityQuery m_TrafficRulesConfigQuery;

    private SimulationSystem m_SimulationSystem;
    private TimeSystem m_TimeSystem;
    // V444.17 M-5: m_EconomyParameterQuery ENTFERNT (WorkDay-Heuristik toter Pfad seit V444.16).

    private EntityQuery m_GarbageRequestQuery;
    private EntityQuery m_PostRequestQuery;
    private EntityQuery m_MaintenanceRequestQuery;
    private EntityQuery m_PolicePatrolRequestQuery;

    // V444.13 Post/Muell Total-Request-Queries: Iterations-Query der WaitingVolumeJobs — ALLE Requests,
    // Dispatched wird im Job chunk-weise sortiert, Reversed per ServiceRequest-Flag ausgeschlossen.
    private EntityQuery m_GarbageRequestQueryAll;
    private EntityQuery m_PostRequestQueryAll;
    // V444.17: m_MaintenanceRequestQueryAll + m_PolicePatrolRequestQueryAll ENTFERNT (CalcPendingTrips braucht totalQuery nicht mehr).

    // V444.6: PKW-Zaehlung fuer datengetriebenen Adaptiv-Modus.
    private EntityQuery m_ActivePersonalCarQuery;

    // V444.9: Recall-Queries — fahrende Fahrzeuge pro Typ (Exclude ParkedCar/Deleted/Temp).
    // RW auf die Fahrzeug-Komponente (Disabled-Flag setzen/loeschen).
    // V444.13: Post/Muell zusaetzlich RO-Iteration der FleetCapacityJobs (PrefabRef + Prefab-Lookup).
    // PrefabRef steht NICHT in der Query — GetNativeArray liefert fuer Chunks ohne den Typ ein leeres
    // Array (Entities ArchetypeChunk.GetNativeArray -> GetOptionalComponentData -> null -> Length 0).
    private EntityQuery m_GarbageVehicleQuery;
    private EntityQuery m_PostVehicleQuery;
    private EntityQuery m_MaintenanceVehicleQuery;
    private EntityQuery m_PoliceVehicleQuery;

    // V444.7: Query fuer VehicleStatsHistory-Bootstrap (ReadOnly — wir lesen nur die
    // PKW-Historie, die Entity gehoert dem VehicleStatsSystem).
    private EntityQuery m_VehicleStatsHistoryQuery;

    // V444.0: Debug-Logging (TTE-Pattern: Mod.IsDebugLoggingEnabled)
    private static bool IsDebugLogging => Mod.IsDebugLoggingEnabled;

    // ═══════════════════════════════════════════════════════════════
    // V444.0: Live-Dashboard-Felder — gecacht fuer UISystem-Zugriff
    // Geschrieben in OnUpdate (GameSimulation), gelesen in GetSimSettingsStateJson (UI).
    // Kein Threading-Problem: UI liest NACH Sim (SystemOrder), und die Werte sind atomare Typen.
    // ═══════════════════════════════════════════════════════════════
    internal float m_CurrentHour;           // 0-24, aktuelle Spielzeit
    internal bool m_GarbageBlocked;
    internal bool m_PostBlocked;
    internal bool m_MaintenanceBlocked;
    internal bool m_PolicePatrolBlocked;
    // V444.3: Live-Counter — momentane Anzahl ausstehender Requests (Wartung/Polizei: CalculateEntityCount der
    // Waiting-Query). Leser: CalcPendingTrips (V444.17: waiting/vehicles). Nicht die Sparkline-Groesse (die zeigt PendingTrips).
    internal int m_MaintenanceCurrentWaiting;
    internal int m_PolicePatrolCurrentWaiting;
    // V444.12/V444.13/V444.17/V444.18: Ausstehende Auftraege — fuer Badges + Sparkline.
    // Post + Muell (V444.13, MENGEN-Modell): ceil(Summe wartender Menge / mittlere Fahrzeugkapazitaet).
    // Wartung + Polizei (V444.18): waiting / max(1, lastVehicles) — Auftraege je Fahrzeug.
    internal int m_GarbagePendingTrips;
    internal int m_PostPendingTrips;
    internal int m_MaintenancePendingTrips;
    internal int m_PolicePatrolPendingTrips;
    // V444.18 F-2: Letzter bekannter Fahrzeugstand (fuer Badges waehrend der Sperre, wenn vehicles=0).
    private int m_LastMaintenanceVehicles;
    private int m_LastPoliceVehicles;
    // V444.17 M-5: m_Rush*Hour ENTFERNT (WorkDay-Heuristik toter Pfad).

    // V444.13: Mittlere Fahrzeugkapazitaet der FAHRENDEN Flotte in Mengen-Einheiten (Mail bzw. Garbage je Fahrzeug).
    // Quelle: Prefab-Daten der fahrenden Fahrzeuge (FleetCapacityJob), gewichtet nach Fahrzeugzahl.
    // Haelt den letzten bekannten Wert, wenn gerade kein Fahrzeug faehrt (z.B. waehrend einer Sperre).
    // 0 = unbekannt (seit Load kein Fahrzeug gesehen) -> Prefab-Mittel wird geladen (Update*AvgCapacity).
    // ACHTUNG fuer Konsumenten (geplantes TCC-Fleet-Feature): das ist "Menge je Fahrzeug", NICHT "Requests je Tour".
    private float m_PostAvgCapacity;
    private float m_GarbageAvgCapacity;

    // V444.13: Prefab-Queries fuer den Kapazitaets-Fallback. Vanilla-Muster PostVanSelectData.GetEntityQueryDesc /
    // GarbageTruckSelectData.GetEntityQueryDesc (PrefabData + Exclude Locked; CarData/ObjectData dort nur fuer den
    // Spawn-Archetyp, hier nicht noetig). Locked = Prefab noch nicht freigeschaltet -> kann nicht fahren.
    private EntityQuery m_PostVanPrefabQuery;
    private EntityQuery m_GarbageTruckPrefabQuery;

    // V444.13: Summen-Container (Colossal NativeAccumulator: thread-lokale Slots, kein Atomic; Vanilla-Muster
    // CountVehicleDataSystem.cs:288/353/404-414). Einmal Persistent in OnCreate, Clear() VOR jedem Schedule,
    // GetResult() NACH Complete, Dispose in OnDestroy. ACHTUNG: NativeAccumulator hat KEINEN AtomicSafetyHandle
    // (Decompilat Colossal.Collections.dll: alle Check*-Methoden sind leere [Conditional]-Huellen) —
    // Clear/GetResult sind NUR durch diese Reihenfolge geschuetzt (Bugklasse E1-1 gilt hier doppelt).
    private NativeAccumulator<FleetCapacity> m_PostFleetAcc;
    private NativeAccumulator<FleetCapacity> m_GarbageFleetAcc;
    private NativeAccumulator<WaitingVolume> m_PostVolumeAcc;
    private NativeAccumulator<WaitingVolume> m_GarbageVolumeAcc;
    // V444.14: Beweiszahl recallMiss — die Recall-Jobs zaehlen im STATIONAEREN Sperrzustand (m_CountMiss), wie viele
    // fahrende Fahrzeuge das Disabled-Flag NICHT trugen (= Vanilla-Clear im Facility-Tick + Nachlaeufer). Gleiches
    // Lebenszyklus-Regime wie die Mengen-Container (Clear vor Schedule, GetResult im naechsten Zyklus).
    private NativeAccumulator<RecallStats> m_RecallStatsAcc;

    // V444.14 (Audit M-2): Handle ALLER eigenen Jobs seit dem letzten Zyklus-Anfang. Wird am Anfang jedes
    // schweren Laufs completed (nach 16 Frames ein No-Op — Kennzahl own=), danach sind GetResult()/Clear() auf den
    // Summen-Containern sicher (sie haben keinen Safety-Handle, s. oben). In OnDestroy Complete VOR Dispose.
    private Unity.Jobs.JobHandle m_JobHandle;

    // V444.14 CYCLE-GUARD (s. Kopfkommentar): OnUpdate laeuft bis zu 5x je 16 Frames (UpdateAt + 4x UpdateBefore).
    // Nur der erste Lauf eines Zyklus (frameIndex >> 4) macht die schwere Arbeit; die weiteren legen den Cooldown
    // nach. Sentinel uint.MaxValue (F-4: Zyklus 0 ist ein gueltiger Wert; frameIndex >> 4 ist hoechstens 2^28 - 1,
    // erreicht den Sentinel also nie).
    private uint m_LastHeavyCycle = uint.MaxValue;
    // Diagnose: Laeufe im letzten Zyklus + Bitmaske der Frame-Offsets (Bit = frameIndex & 15) — Beweiszahl fuer die
    // Mehrfachlauf-These (Erwartung runs=5, offs mit bis zu 5 gesetzten Bits; Kollisionen zeigen weniger Bits).
    private int m_RunsThisCycle;
    private uint m_RunOffsetMask;

    // V444.14 (Audit M-1): Nach Load einmalig Disabled auf allen fahrenden Fahrzeugen nicht gesperrter Typen
    // abraeumen. Serialisiertes Disabled (m_State wird von Vanilla gespeichert) aus einer Sperre zum Save-Zeitpunkt
    // waere sonst bis zum naechsten Facility-Tick (256 Frames) wirksam, wenn der User die Config vor dem ersten
    // Sim-Tick aendert (Pause-Start ist CS2-Standard beim Laden). Vorher erledigte das der Dauer-Clear jeden Tick.
    private bool m_NeedsRecallClearAfterLoad = true;

    // V444.3: Sparkline-Daten — 24-Slot Ring-Buffer (1 Slot = 1 Spielstunde), Runtime-Cache.
    // Pro OnUpdate wird der aktuelle Stunden-Slot ueberschrieben — seit V444.12 mit m_*PendingTrips
    // (geschaetzte Fahrten), nicht mehr mit dem rohen Request-Count (V444.13-Kommentarkorrektur).
    // V444.8: Persistiert auf TrafficDensityProfile (Manager-Entity). Bei Load aus Entity geladen,
    // pro Stundenwechsel auf die Entity zurueckgeschrieben (in UpdateTrafficDensity).
    internal int[] m_SparklineGarbage = new int[24];
    internal int[] m_SparklinePost = new int[24];
    internal int[] m_SparklineMaintenance = new int[24];
    internal int[] m_SparklinePolicePatrol = new int[24];
    private int m_PrevHour = -1;  // Stundenwechsel-Erkennung (-1 = noch nie gesetzt)
    private bool m_SparklineNeedLoad = true; // V444.8: einmalig nach Load aus Entity laden
    // V444.15/V446.0: einmalige LOAD-PROFILE-Diagnosezeile nach Load. Hiess m_NeedsRushReanalyze — der Name beschrieb
    // den V444.17-N-1 ENTFERNTEN Reanalyse-Pfad (die Maske ist serialisiert; eine erneute Analyse ohne neuen Tag waere
    // wegen Hysterese nicht bit-identisch). Was uebrig ist, ist nur das Log.
    private bool m_LogProfileAfterLoad = true;

    // V444.16: Sub-Stunden-Akkumulator (RUNTIME, nicht serialisiert; Reset in OnGamePreload).
    // 6 Samples je Spielstunde: Sub-Slot aus hourSlot + Stundenfraktion (frame-/speed-unabhaengig).
    private long m_HourAccum;
    private int m_HourSampleCount;
    private int m_LastSubSlot = -1;
    internal const int SUB_SAMPLES_PER_HOUR = 6;

    public override int GetUpdateInterval(SystemUpdatePhase phase) => 16;

    // V444.0/V444.2: Reset bei Load/NewGame — Counter, PrevHour, Manager-Entity zuruecksetzen.
    // V444.2: Entity-Cleanup VOR dem Laden (SyncGroupSystem V422.15-Muster) — verhindert
    // Doppel-Entities bei wiederholtem Laden innerhalb derselben Session.
    // V457.0: Entity-Destroy UNBEDINGT bei jedem Purpose (SGS-Zombie-Fix: Cleanup war nicht
    // behandelt, ResetForNewGame nullte Referenz ohne Destroy → Zombie bei Load→Menu→Load).
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGamePreload(purpose, mode);

        // V457.0: Entity-Destroy unabhaengig vom Purpose — Cleanup-Luecke schliessen
        if (m_ManagerEntity != Entity.Null && EntityManager.Exists(m_ManagerEntity))
        {
            EntityManager.DestroyEntity(m_ManagerEntity);
            Mod.LogDebug($"[ServiceTimeWindow] V457.0: Destroyed manager entity in OnGamePreload (purpose={purpose})");
        }
        m_ManagerEntity = Entity.Null;

        if (purpose == Colossal.Serialization.Entities.Purpose.LoadGame ||
            purpose == Colossal.Serialization.Entities.Purpose.NewGame)
        {

            m_MaintenanceCurrentWaiting = 0;
            m_PolicePatrolCurrentWaiting = 0;
            m_GarbagePendingTrips = 0;
            m_PostPendingTrips = 0;
            m_MaintenancePendingTrips = 0;
            m_PolicePatrolPendingTrips = 0;
            // V444.18 F-2: Fahrzeugstand-Cache fuer Badges waehrend Sperre
            m_LastMaintenanceVehicles = 0;
            m_LastPoliceVehicles = 0;
            // V444.13: Kapazitaets-Mittel zuruecksetzen -> Prefab-Mittel wird beim ersten aktiven Tick neu geladen.
            // Die NativeAccumulators brauchen keinen Reset: Clear() laeuft VOR jedem Schedule, GetResult() nur danach.
            m_PostAvgCapacity = 0f;
            m_GarbageAvgCapacity = 0f;
            m_GarbageBlocked = false;
            m_PostBlocked = false;
            m_MaintenanceBlocked = false;
            m_PolicePatrolBlocked = false;
            // V444.3: Sparklines zuruecksetzen (V444.8: werden im ersten OnUpdate aus Entity geladen)
            System.Array.Clear(m_SparklineGarbage, 0, 24);
            System.Array.Clear(m_SparklinePost, 0, 24);
            System.Array.Clear(m_SparklineMaintenance, 0, 24);
            System.Array.Clear(m_SparklinePolicePatrol, 0, 24);
            m_PrevHour = -1;
            m_CurrentHour = 0f; // V444.17 N-9: Panel zeigt sonst die Uhrzeit des alten Saves bei Pause nach Load
            m_SparklineNeedLoad = true; // V444.8: einmalig aus Entity laden sobald verfuegbar
            m_LogProfileAfterLoad = true; // V444.15/V446.0: LOAD-PROFILE-Diagnosezeile nach Load (s. Felddoku)
            // V444.16: Sub-Stunden-Akkumulator leeren
            m_HourAccum = 0;
            m_HourSampleCount = 0;
            m_LastSubSlot = -1;
            // V444.14: Cycle-Guard zuruecksetzen — frameIndex kann beim Laden eines anderen Saves zurueckspringen
            // und zufaellig denselben Zyklus treffen; Run-Zaehler neu; Post-Load-Clear anfordern (M-1).
            m_LastHeavyCycle = uint.MaxValue;
            m_RunsThisCycle = 0;
            m_RunOffsetMask = 0u;
            m_NeedsRecallClearAfterLoad = true;
            // Die Summen-Container werden im ersten Lauf nach Load geleert (nach m_JobHandle.Complete()) —
            // hier NICHT clearen: ein Job des alten Spielstands koennte noch laufen (kein Safety-Handle).
        }
    }

    protected override void OnCreate()
    {
        base.OnCreate();

        m_ManagerEntity = Entity.Null;
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
        m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();
        // V444.2/V446.0: Manager-Query hier statt lazy in CreateOrFindManagerEntity (Checkliste: Queries in OnCreate; der
        // Lazy-Init war das V229-Muster gegen "GetEntityQuery je Aufruf", nicht gegen eine Reihenfolge — OnCreate laeuft
        // IMMER vor den UI-Lesepfaden, UISystem.OnCreate holt dieses System per GetOrCreateSystemManaged).
        m_TrafficRulesConfigQuery = GetEntityQuery(ComponentType.ReadOnly<TrafficRulesConfig>());
        // V444.17 M-5: m_EconomyParameterQuery ENTFERNT (OnCreate, WorkDay-Heuristik toter Pfad).

        // V444.0: Eine Query pro Service-Typ (Decomp-Pattern: GarbageCollectorDispatchSystem.cs:518)
        m_GarbageRequestQuery = GetEntityQuery(
            ComponentType.ReadOnly<GarbageCollectionRequest>(),
            ComponentType.ReadOnly<UpdateFrame>(),
            ComponentType.ReadWrite<ServiceRequest>(),
            ComponentType.Exclude<Dispatched>(),
            ComponentType.Exclude<PathInformation>()
        );
        m_PostRequestQuery = GetEntityQuery(
            ComponentType.ReadOnly<PostVanRequest>(),
            ComponentType.ReadOnly<UpdateFrame>(),
            ComponentType.ReadWrite<ServiceRequest>(),
            ComponentType.Exclude<Dispatched>(),
            ComponentType.Exclude<PathInformation>()
        );
        m_MaintenanceRequestQuery = GetEntityQuery(
            ComponentType.ReadOnly<MaintenanceRequest>(),
            ComponentType.ReadOnly<UpdateFrame>(),
            ComponentType.ReadWrite<ServiceRequest>(),
            ComponentType.Exclude<Dispatched>(),
            ComponentType.Exclude<PathInformation>()
        );
        m_PolicePatrolRequestQuery = GetEntityQuery(
            ComponentType.ReadOnly<PolicePatrolRequest>(),
            ComponentType.ReadOnly<UpdateFrame>(),
            ComponentType.ReadWrite<ServiceRequest>(),
            ComponentType.Exclude<Dispatched>(),
            ComponentType.Exclude<PathInformation>()
        );

        // V444.12: Total-Request-Queries (ReadOnly, OHNE Exclude<Dispatched>) — fuer Fahrten-Umrechnung.
        // Wartung/Polizei: dispatched = total - waiting liefert die Requests die GERADE von Fahrzeugen bedient werden.
        // V444.13 Post/Muell: Iterations-Query der WaitingVolumeJobs (RO-Handles auf Request + ServiceRequest;
        // Dispatched chunk-weise per chunk.Has, Vanilla-Muster PostVanDispatchSystem.cs:103).
        m_GarbageRequestQueryAll = GetEntityQuery(
            ComponentType.ReadOnly<GarbageCollectionRequest>(),
            ComponentType.ReadOnly<ServiceRequest>()
        );
        m_PostRequestQueryAll = GetEntityQuery(
            ComponentType.ReadOnly<PostVanRequest>(),
            ComponentType.ReadOnly<ServiceRequest>()
        );
        // V444.17: m_MaintenanceRequestQueryAll + m_PolicePatrolRequestQueryAll ENTFERNT (OnCreate).

        // V444.6: PKW-Query fuer Rush-Hour-Erkennung (Decomp PersonalCar.cs:6, VehicleStatsSystem.cs:386-399)
        m_ActivePersonalCarQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new ComponentType[]
            {
                ComponentType.ReadOnly<Game.Vehicles.Car>(),
                ComponentType.ReadOnly<Game.Vehicles.PersonalCar>()
            },
            None = new ComponentType[]
            {
                ComponentType.ReadOnly<Game.Common.Deleted>(),
                ComponentType.ReadOnly<Game.Tools.Temp>(),
                ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
            }
        });

        // V444.7: VehicleStatsHistory-Query fuer DATA-BOOTSTRAP (ReadOnly — wir lesen nur).
        m_VehicleStatsHistoryQuery = GetEntityQuery(ComponentType.ReadOnly<VehicleStatsHistoryComponent>());

        // V444.9: Recall-Queries — fahrende Fahrzeuge pro Typ (RW auf Fahrzeug-Komponente).
        // Exclude ParkedCar: nur AKTIVE (fahrende) Fahrzeuge, nicht geparkte im Depot.
        // Decomp-belegt: GarbageTruckFlags.Disabled, MaintenanceVehicleFlags.Disabled, etc.
        // V444.13: Post/Muell-Query wird zusaetzlich von den FleetCapacityJobs (RO) iteriert — Query unveraendert.
        var recallExclude = new ComponentType[] {
            ComponentType.ReadOnly<Game.Common.Deleted>(),
            ComponentType.ReadOnly<Game.Tools.Temp>(),
            ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
        };
        m_GarbageVehicleQuery = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadWrite<Game.Vehicles.GarbageTruck>() },
            None = recallExclude
        });
        m_PostVehicleQuery = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadWrite<Game.Vehicles.PostVan>() },
            None = recallExclude
        });
        m_MaintenanceVehicleQuery = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadWrite<Game.Vehicles.MaintenanceVehicle>() },
            None = recallExclude
        });
        m_PoliceVehicleQuery = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadWrite<Game.Vehicles.PoliceCar>() },
            None = recallExclude
        });

        // V444.13: Prefab-Queries fuer den Kapazitaets-Fallback (Vanilla-Muster PostVanSelectData.cs:25-37,
        // GarbageTruckSelectData.cs:25-37 — PrefabData + Exclude Locked; beide sind IEnableableComponent,
        // die Query-Semantik ist damit identisch zu Vanillas Fahrzeug-Auswahl).
        m_PostVanPrefabQuery = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadOnly<PostVanData>(), ComponentType.ReadOnly<PrefabData>() },
            None = new[] { ComponentType.ReadOnly<Locked>() }
        });
        m_GarbageTruckPrefabQuery = GetEntityQuery(new EntityQueryDesc {
            All = new[] { ComponentType.ReadOnly<GarbageTruckData>(), ComponentType.ReadOnly<PrefabData>() },
            None = new[] { ComponentType.ReadOnly<Locked>() }
        });

        // V444.13: Summen-Container einmalig (Persistent, Ctor MemClear't) — Clear pro Tick, Dispose in OnDestroy
        // (Vanilla-Muster CountVehicleDataSystem.cs:353/360).
        m_PostFleetAcc = new NativeAccumulator<FleetCapacity>(Allocator.Persistent);
        m_GarbageFleetAcc = new NativeAccumulator<FleetCapacity>(Allocator.Persistent);
        m_PostVolumeAcc = new NativeAccumulator<WaitingVolume>(Allocator.Persistent);
        m_GarbageVolumeAcc = new NativeAccumulator<WaitingVolume>(Allocator.Persistent);
        m_RecallStatsAcc = new NativeAccumulator<RecallStats>(Allocator.Persistent); // V444.14
    }

    // V444.13: Persistente Summen-Container freigeben. V444.14 (Audit M-2): Die Jobs werden NICHT mehr im selben
    // Tick completed (Dependency-Chaining, Ergebnis im naechsten Zyklus) — deshalb Complete-vor-Dispose auf dem
    // eigenen Handle (Bugklasse E1-1). IsCreated-Guard: Castle-Prinzip gegen OnDestroy ohne vollstaendig
    // durchlaufenes OnCreate.
    protected override void OnDestroy()
    {
        m_JobHandle.Complete();
        if (m_PostFleetAcc.IsCreated) m_PostFleetAcc.Dispose();
        if (m_GarbageFleetAcc.IsCreated) m_GarbageFleetAcc.Dispose();
        if (m_PostVolumeAcc.IsCreated) m_PostVolumeAcc.Dispose();
        if (m_GarbageVolumeAcc.IsCreated) m_GarbageVolumeAcc.Dispose();
        if (m_RecallStatsAcc.IsCreated) m_RecallStatsAcc.Dispose();
        base.OnDestroy();
    }

    /// <summary>
    /// V444.14: Alle fuenf Summen-Container leeren. NUR nach m_JobHandle.Complete() aufrufen — NativeAccumulator
    /// hat keinen Safety-Handle, ein laufender Job wuerde in den geleerten Speicher schreiben (Bugklasse E1-1).
    /// </summary>
    private void ClearAccumulators()
    {
        m_PostFleetAcc.Clear();
        m_GarbageFleetAcc.Clear();
        m_PostVolumeAcc.Clear();
        m_GarbageVolumeAcc.Clear();
        m_RecallStatsAcc.Clear();
    }

    protected override void OnUpdate()
    {
        // V444.14 CYCLE-GUARD (s. Kopfkommentar): bis zu 5 Laeufe je 16 Frames (UpdateAt + 4x UpdateBefore). Nur der
        // ERSTE Lauf eines Zyklus macht die schwere Arbeit; jeder weitere legt nur den Cooldown-Nachschlag direkt
        // vor "seinem" Dispatch-System nach (ScheduleBlockJobs liest die m_*Blocked-Felder dieses Zyklus).
        uint frame = m_SimulationSystem.frameIndex;
        uint cycle = frame >> 4;
        if (cycle == m_LastHeavyCycle)
        {
            m_RunsThisCycle++;
            m_RunOffsetMask |= 1u << (int)(frame & 15u);
            ScheduleBlockJobs();
            return;
        }
        int lastRuns = m_RunsThisCycle;      // Diagnose: Laeufe + Frame-Offsets des VORIGEN Zyklus
        uint lastOffsets = m_RunOffsetMask;
        m_LastHeavyCycle = cycle;
        m_RunsThisCycle = 1;
        m_RunOffsetMask = 1u << (int)(frame & 15u);

        // V444.14 (Audit M-2): NUR den eigenen Handle completen — nach 16 Frames ein No-Op (Kennzahl own=). Danach
        // sind GetResult()/Clear() auf den Summen-Containern sicher. Kein CompleteDependency() mehr (Kopfkommentar).
        long tOwn0 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        m_JobHandle.Complete();
        long tOwn1 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        // V444.2: Config von der Manager-Entity lesen (pro Savegame), nicht aus Settings (.coc global).
        // EnsureManagerEntity findet die deserialisierte oder erstellt eine neue Entity (nur HIER darf erstellt
        // werden — V444.14 Audit N-11, UI-Pfade finden nur).
        EnsureManagerEntity(allowCreate: true);
        if (m_ManagerEntity == Entity.Null) return; // Sollte nie eintreten, aber defensiv (Castle-Prinzip)

        // V444.8: Sparkline-Daten einmalig aus dem Entity laden (nach Load/NewGame).
        // Muss VOR dem Stundenwechsel-Check laufen, damit UpdateTrafficDensity die
        // geladenen Werte sieht und nicht Nullen zurueckschreibt.
        if (m_SparklineNeedLoad)
        {
            LoadSparklineFromEntity();
            m_SparklineNeedLoad = false;
        }

        // V444.17 N-1: Nach Load NUR Diagnose — keine Reanalyse. Die Maske ist serialisiert und stammt
        // vom selben Algorithmus (Schema 3); erneute Analyse ohne neuen Tag waere wegen Hysterese
        // (hadRush/oldMask) nicht garantiert bit-identisch. Algorithmus-Wechsel -> Schema-Bump + Masken-Reset.
        // V446.0: EIN Block statt zweier if-Bloecke auf demselben Flag (Flag umbenannt, s. Felddoku).
        if (m_LogProfileAfterLoad)
        {
            m_LogProfileAfterLoad = false;
            if (IsDebugLogging && EntityManager.HasComponent<TrafficDensityProfile>(m_ManagerEntity))
            {
                var reProfile = EntityManager.GetComponentData<TrafficDensityProfile>(m_ManagerEntity);
                Mod.LogDebug($"[ServiceTimeWindow] LOAD-PROFILE days={reProfile.m_FilledDays}/{TrafficDensityProfile.RING_DAYS} wip={math.countbits(reProfile.m_WipHourMask)}h mask=0x{reProfile.m_RushMask:X6} thresh={reProfile.m_Threshold}");
            }
        }

        var config = EntityManager.GetComponentData<TrafficRulesConfig>(m_ManagerEntity);

        // V444.6/V444.16: Tageszeit + Dichte-Erhebung IMMER (auch bei All-Off) — PKW-Dichte wird ab dem
        // ersten Load gemessen. Kosten: 6× CalculateEntityCount je Spielstunde (144/Tag, je ~0.001ms).
        // V444.16: UpdateTrafficDensity verwaltet m_PrevHour selbst (Load-Tick, Stundenwechsel, Mitternacht).
        float normalizedTime = m_TimeSystem.normalizedTime;
        float currentHour = normalizedTime * 24f;
        m_CurrentHour = currentHour;
        int hourSlot = math.clamp((int)currentHour, 0, 23);
        UpdateTrafficDensity(hourSlot, currentHour);

        // V444.0/V444.2: Fruehes Return wenn alle 4 Service-Typen = Off
        var garbageMode = (TrafficToolEssentialsSettings.ServiceTimeWindowMode)config.m_GarbageMode;
        var postMode = (TrafficToolEssentialsSettings.ServiceTimeWindowMode)config.m_PostMode;
        var maintenanceMode = (TrafficToolEssentialsSettings.ServiceTimeWindowMode)config.m_MaintenanceMode;
        var policePatrolMode = (TrafficToolEssentialsSettings.ServiceTimeWindowMode)config.m_PolicePatrolMode;

        if (garbageMode == TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off &&
            postMode == TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off &&
            maintenanceMode == TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off &&
            policePatrolMode == TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off)
        {
            // V444.14 (M-2-Latenzmodell): Summen-Container leeren — sonst laese der erste aktive Zyklus nach einem
            // All-Off den Stand des letzten aktiven Zyklus. m_JobHandle ist oben completed, Clear ist sicher;
            // VOR ClearAllRecallFlags (das scheduled Jobs, die den Stats-Writer halten).
            ClearAccumulators();
            // V444.9 A-1 Fix: Disabled auf fahrenden Fahrzeugen clearen damit kein
            // unnuetiger Depot-Trip bei All-Off-Wechsel passiert.
            // V444.12: Transition-Guard — NUR beim Uebergang aktiv→Off, nicht jeden Tick.
            // Ohne Guard: 4 Burst-Jobs pro Tick (No-Op-Write, dirtied Chunks). Perf-Anmerkung Opus-Audit.
            // V444.14 (Audit M-1): zusaetzlich einmalig nach Load (serialisiertes Disabled abraeumen, s. Felddoku).
            if (m_GarbageBlocked || m_PostBlocked || m_MaintenanceBlocked || m_PolicePatrolBlocked
                || m_NeedsRecallClearAfterLoad)
                ClearAllRecallFlags();
            m_NeedsRecallClearAfterLoad = false;
            m_GarbageBlocked = false;
            m_PostBlocked = false;
            m_MaintenanceBlocked = false;
            m_PolicePatrolBlocked = false;
            m_MaintenanceCurrentWaiting = 0;
            m_PolicePatrolCurrentWaiting = 0;
            m_GarbagePendingTrips = 0;
            m_PostPendingTrips = 0;
            m_MaintenancePendingTrips = 0;
            m_PolicePatrolPendingTrips = 0;
            // V444.13 M-4 Fix: Sparkline-Slots nullen, sonst zeigt der Chart alte Werte bei All-Off.
            m_SparklineGarbage[hourSlot] = 0;
            m_SparklinePost[hourSlot] = 0;
            m_SparklineMaintenance[hourSlot] = 0;
            m_SparklinePolicePatrol[hourSlot] = 0;
            return;
        }

        // V444.17 M-5: workDayStart/End + m_EconomyParameterQuery ENTFERNT (toter Heuristik-Pfad).
        // Rush-Erkennung laeuft ausschliesslich ueber die Median-Maske.

        // V444.16: Adaptiv-Modus — Rush-Status EINMAL berechnen (alle 4 Services nutzen denselben).
        // Die Maske ist die einzige Wahrheit: gesetzt hat sie nur eine Median-Analyse mit genug Ring-Tagen.
        // Zessons-Entscheid: KEIN Heuristik-Fallback bei unkalibrierten Daten — Fahrzeuge fahren normal
        // bis 3 Ring-Tage voll sind. Keine Rush-Blockierung aus fehlerhaften/alten Daten.
        bool adaptiveBlocked = false;
        int bufferMinutes = 30; // Default (TrafficDensityProfile.CreateDefault)
        bool hasProfile = EntityManager.HasComponent<TrafficDensityProfile>(m_ManagerEntity);
        if (hasProfile)
        {
            var profile = EntityManager.GetComponentData<TrafficDensityProfile>(m_ManagerEntity);
            bufferMinutes = profile.m_BufferMinutes;
            if (profile.m_FilledDays >= TrafficDensityProfile.MIN_DAYS_FOR_ANALYSIS && profile.m_RushMask != 0)
            {
                // V444.16: Median-Analyse hat Rush-Stunden gefunden → Bitmaske + Puffer
                int h = math.clamp((int)currentHour, 0, 23);
                adaptiveBlocked = ((profile.m_RushMask >> h) & 1) != 0;
                if (!adaptiveBlocked && bufferMinutes > 0)
                {
                    int nextH = (h + 1) % 24;
                    if (((profile.m_RushMask >> nextH) & 1) != 0)
                    {
                        float minInHour = (currentHour - h) * 60f;
                        adaptiveBlocked = minInHour >= (60f - bufferMinutes);
                    }
                }
            }
        }

        // V444.0/V444.2/V444.18: Pro Service-Typ berechnen ob aktuell blockiert
        // V444.18: bufferMinutes wird auch an IsBlocked weitergegeben (Vorlauf im manuellen Modus)
        bool garbageBlocked = IsBlocked(garbageMode, currentHour,
            config.m_GarbageFromHour, config.m_GarbageToHour, adaptiveBlocked, bufferMinutes);
        bool postBlocked = IsBlocked(postMode, currentHour,
            config.m_PostFromHour, config.m_PostToHour, adaptiveBlocked, bufferMinutes);
        bool maintenanceBlocked = IsBlocked(maintenanceMode, currentHour,
            config.m_MaintenanceFromHour, config.m_MaintenanceToHour, adaptiveBlocked, bufferMinutes);
        bool policePatrolBlocked = IsBlocked(policePatrolMode, currentHour,
            config.m_PolicePatrolFromHour, config.m_PolicePatrolToHour, adaptiveBlocked, bufferMinutes);

        // V444.3/V444.12/V444.13: Live-Counter + Fahrten-Umrechnung (Badges + Sparkline).
        // V444.14 (Audit M-2): KEIN CompleteDependency() mehr — CalculateEntityCount ist eine strukturelle Zaehlung
        // ohne Komponentendaten, und keine Query-Komponente ist IEnableableComponent (s. Kopfkommentar). Der alte
        // Fence war eine Attrappe (F-2) mit realen Wartekosten auf PersonalCarAI + 14 Dispatch-Writer je Lauf.
        // V444.13: Wartung + Polizei bleiben beim Verhaeltnis-Modell (Count der Waiting-Query hier);
        // Post + Muell bekommen Count UND Menge aus den Mengen-Jobs — seit V444.14 das Ergebnis des VORIGEN Zyklus
        // (unten eingesammelt, BEVOR die Container fuer den neuen Schedule geleert werden).
        m_MaintenanceCurrentWaiting = (maintenanceMode != TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off)
            ? m_MaintenanceRequestQuery.CalculateEntityCount() : 0;
        m_PolicePatrolCurrentWaiting = (policePatrolMode != TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off)
            ? m_PolicePatrolRequestQuery.CalculateEntityCount() : 0;

        // V444.14 (Audit M-1): Vorzustand sichern — der Recall-Job eines Typs laeuft nur bei Sperre (Set jeden
        // Zyklus) oder beim Uebergang gesperrt->frei (einmaliger Clear), nicht mehr jeden Zyklus.
        bool gWas = m_GarbageBlocked;
        bool pWas = m_PostBlocked;
        bool mWas = m_MaintenanceBlocked;
        bool ppWas = m_PolicePatrolBlocked;
        m_GarbageBlocked = garbageBlocked;
        m_PostBlocked = postBlocked;
        m_MaintenanceBlocked = maintenanceBlocked;
        m_PolicePatrolBlocked = policePatrolBlocked;
        // V444.17 M-5: m_Rush*Hour-Zuweisungen ENTFERNT (toter Heuristik-Pfad).

        // V444.9/V444.13/V444.14: Recall-Jobs + Mengen-Jobs — OHNE Sync-Punkt (Audit M-2).
        // Reihenfolge je Zyklus: (1) Ergebnisse des VORIGEN Zyklus einsammeln (m_JobHandle ist oben completed),
        // (2) Container leeren, (3) Jobs schedulen, (4) Dependency = m_JobHandle = Kombination — Complete erst im
        // naechsten Zyklus. 16 Frames Latenz sind fuer UI (1 Push/s) und Badge-Berechnung irrelevant.
        // Recall (Audit M-1): NUR bei Sperre (Set — noetig, weil Vanilla Disabled im Facility-Tick loescht), beim
        // Uebergang gesperrt->frei (einmaliger Clear) oder einmalig nach Load. Im Normalbetrieb ohne Sperre laeuft
        // KEIN Recall-Job mehr — vorher ueberschrieb der Dauer-Clear Vanillas eigenen Kapazitaets-Recall
        // (GarbageFacilityAISystem.cs:434-437: Disabled = Ueberzahl-Fahrzeug bei Budget-/Effizienz-Kuerzung, wird von
        // Vanilla selbst wieder geloescht, sobald die Kapazitaet reicht). Der Uebergangs-Clear loescht Vanillas
        // Disabled einmalig mit; Vanilla setzt es im naechsten Facility-Tick (<= 256 Frames) erneut — akzeptiert.
        // Mengen (nur Post/Muell, nur bei Modus != Off): Flotten-Kapazitaet (RO PrefabRef + RO Prefab-Lookup,
        // parallel zum Recall-Job DERSELBEN Query — disjunkte Handles, kein Konflikt) und wartende Menge
        // (RO ueber die All-Request-Query).
        bool postActive = postMode != TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off;
        bool garbageActive = garbageMode != TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off;
        // (1) Ergebnisse des vorigen Zyklus. Bei Modus Off bzw. leerer Query war der Container geleert und ohne
        //     Job -> alles 0; direkt nach Load bzw. All-Off ebenso (ClearAccumulators dort).
        FleetCapacity postFleet = m_PostFleetAcc.GetResult();
        FleetCapacity garbageFleet = m_GarbageFleetAcc.GetResult();
        WaitingVolume postWaiting = m_PostVolumeAcc.GetResult();
        WaitingVolume garbageWaiting = m_GarbageVolumeAcc.GetResult();
        RecallStats recallStats = m_RecallStatsAcc.GetResult();
        long tJobs0 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        {
            // (2) Container leeren — VOR dem Schedule (kein Safety-Handle, s. Felddoku).
            ClearAccumulators();
            var recallStatsWriter = m_RecallStatsAcc.AsParallelWriter();

            var garbageHandle = GetComponentTypeHandle<Game.Vehicles.GarbageTruck>(false);
            var postHandle = GetComponentTypeHandle<Game.Vehicles.PostVan>(false);
            var maintenanceHandle = GetComponentTypeHandle<Game.Vehicles.MaintenanceVehicle>(false);
            var policeHandle = GetComponentTypeHandle<Game.Vehicles.PoliceCar>(false);

            var recallHandles = new Unity.Collections.NativeList<Unity.Jobs.JobHandle>(8, Unity.Collections.Allocator.Temp);

            // (3a) Recall — m_CountMiss nur im STATIONAEREN Sperrzustand (Set-Tick nach einem Set-Tick): dann misst
            //      recallMiss das echte Leck; der Uebergangs-Tick frei->gesperrt haette trivial 100 %.
            bool afterLoad = m_NeedsRecallClearAfterLoad;
            m_NeedsRecallClearAfterLoad = false;
            if ((garbageBlocked || gWas || afterLoad) && !m_GarbageVehicleQuery.IsEmptyIgnoreFilter)
                recallHandles.Add(new RecallGarbageJob { m_Type = garbageHandle, m_Blocked = garbageBlocked,
                        m_CountMiss = garbageBlocked && gWas, m_Stats = recallStatsWriter }
                    .ScheduleParallel(m_GarbageVehicleQuery, Dependency));
            if ((postBlocked || pWas || afterLoad) && !m_PostVehicleQuery.IsEmptyIgnoreFilter)
                recallHandles.Add(new RecallPostJob { m_Type = postHandle, m_Blocked = postBlocked,
                        m_CountMiss = postBlocked && pWas, m_Stats = recallStatsWriter }
                    .ScheduleParallel(m_PostVehicleQuery, Dependency));
            if ((maintenanceBlocked || mWas || afterLoad) && !m_MaintenanceVehicleQuery.IsEmptyIgnoreFilter)
                recallHandles.Add(new RecallMaintenanceJob { m_Type = maintenanceHandle, m_Blocked = maintenanceBlocked,
                        m_CountMiss = maintenanceBlocked && mWas, m_Stats = recallStatsWriter }
                    .ScheduleParallel(m_MaintenanceVehicleQuery, Dependency));
            if ((policePatrolBlocked || ppWas || afterLoad) && !m_PoliceVehicleQuery.IsEmptyIgnoreFilter)
                recallHandles.Add(new RecallPoliceJob { m_Type = policeHandle, m_Blocked = policePatrolBlocked,
                        m_CountMiss = policePatrolBlocked && ppWas, m_Stats = recallStatsWriter }
                    .ScheduleParallel(m_PoliceVehicleQuery, Dependency));

            // (3b) V444.13: Mengen-Jobs (Container oben geleert).
            var prefabRefHandle = GetComponentTypeHandle<PrefabRef>(true);
            var serviceRequestRO = GetComponentTypeHandle<ServiceRequest>(true);
            var dispatchedHandle = GetComponentTypeHandle<Dispatched>(true);

            if (postActive && !m_PostVehicleQuery.IsEmptyIgnoreFilter)
                recallHandles.Add(new PostFleetCapacityJob {
                    m_PrefabRefType = prefabRefHandle,
                    m_PrefabPostVanData = GetComponentLookup<PostVanData>(true),
                    m_Result = m_PostFleetAcc.AsParallelWriter()
                }.ScheduleParallel(m_PostVehicleQuery, Dependency));

            if (garbageActive && !m_GarbageVehicleQuery.IsEmptyIgnoreFilter)
                recallHandles.Add(new GarbageFleetCapacityJob {
                    m_PrefabRefType = prefabRefHandle,
                    m_PrefabGarbageTruckData = GetComponentLookup<GarbageTruckData>(true),
                    m_Result = m_GarbageFleetAcc.AsParallelWriter()
                }.ScheduleParallel(m_GarbageVehicleQuery, Dependency));

            if (postActive && !m_PostRequestQueryAll.IsEmptyIgnoreFilter)
                recallHandles.Add(new PostWaitingVolumeJob {
                    m_RequestType = GetComponentTypeHandle<PostVanRequest>(true),
                    m_ServiceRequestType = serviceRequestRO,
                    m_DispatchedType = dispatchedHandle,
                    m_Result = m_PostVolumeAcc.AsParallelWriter()
                }.ScheduleParallel(m_PostRequestQueryAll, Dependency));

            if (garbageActive && !m_GarbageRequestQueryAll.IsEmptyIgnoreFilter)
                recallHandles.Add(new GarbageWaitingVolumeJob {
                    m_RequestType = GetComponentTypeHandle<GarbageCollectionRequest>(true),
                    m_ServiceRequestType = serviceRequestRO,
                    m_DispatchedType = dispatchedHandle,
                    m_Result = m_GarbageVolumeAcc.AsParallelWriter()
                }.ScheduleParallel(m_GarbageRequestQueryAll, Dependency));

            // (4) KEIN Complete (Audit M-2, Vanilla-Muster base.Dependency = jobHandle): Der kombinierte Handle geht
            //     ans Entities-Dependency-System (jeder Job hatte Dependency als Input, die Kombination enthaelt es
            //     transitiv) und in m_JobHandle fuer den Zyklus-Anfang. Ohne Jobs bleibt Dependency unveraendert.
            if (recallHandles.Length > 0)
            {
                var combined = Unity.Jobs.JobHandle.CombineDependencies(recallHandles.AsArray());
                Dependency = combined;
                m_JobHandle = combined;
            }
            else
            {
                m_JobHandle = default;
            }
            recallHandles.Dispose();
        }
        long tJobs1 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        // V444.13: Kapazitaets-Mittel nachfuehren (Live -> letzter Wert -> Prefab-Mittel) — nur fuer aktive Services;
        // bei Off bleibt der letzte Wert stehen (0 nach Load) und wird nicht gebraucht. V444.14: Werte vom vorigen
        // Zyklus; im ersten aktiven Zyklus nach Load/Off ist die Flotte 0 -> Prefab-Mittel bzw. letzter Wert.
        if (postActive)
            UpdatePostAvgCapacity(postFleet);
        if (garbageActive)
            UpdateGarbageAvgCapacity(garbageFleet);

        // V444.12/V444.13: Ausstehende Fahrten. Post/Muell: bereinigter Count (ohne Reversed, ohne Dispatched, mit
        // PathInformation) + Menge direkt aus WaitingVolume (V444.14: ohne Zwischenfelder, Audit N-1).
        // Post + Muell: MENGEN-Modell ceil(Menge / Kapazitaet). Wartung + Polizei: waiting/vehicles (V444.17).
        m_PostPendingTrips = CalcPendingTripsByVolume(postWaiting.m_Count, postWaiting.m_Volume, m_PostAvgCapacity);
        m_GarbagePendingTrips = CalcPendingTripsByVolume(garbageWaiting.m_Count, garbageWaiting.m_Volume, m_GarbageAvgCapacity);
        // V444.17: Auftraege pro Fahrzeug (nicht mehr capacityEma/totalQuery — cap war ≈ 1, Ergebnis = rohe Requests)
        m_MaintenancePendingTrips = CalcPendingTrips(
            m_MaintenanceCurrentWaiting, m_MaintenanceVehicleQuery, maintenanceMode, ref m_LastMaintenanceVehicles);
        m_PolicePatrolPendingTrips = CalcPendingTrips(
            m_PolicePatrolCurrentWaiting, m_PoliceVehicleQuery, policePatrolMode, ref m_LastPoliceVehicles);

        // V444.12: Sparkline zeigt geschaetzte ausstehende Fahrten (PendingTrips).
        m_SparklineGarbage[hourSlot] = m_GarbagePendingTrips;
        m_SparklinePost[hourSlot] = m_PostPendingTrips;
        m_SparklineMaintenance[hourSlot] = m_MaintenancePendingTrips;
        m_SparklinePolicePatrol[hourSlot] = m_PolicePatrolPendingTrips;

        // V444.13/V444.14: Diagnose-Zeile fuer die Testrunde — jede Zahl ist nachrechenbar: trips = ceil(vol / cap).
        // vol/wait = mittlere Snapshot-Menge je Auftrag (Vergleich: m_MailAccumulationTolerance / m_RequestGarbageLimit);
        // disp = echte Auftraege MIT Fahrzeug (Chunk traegt Dispatched); veh = fahrende Fahrzeuge mit Prefab-Kapazitaet
        // (alle Job-Werte stammen aus dem VORIGEN Zyklus, 16 Frames alt).
        // own = Dauer von m_JobHandle.Complete() — Erwartung 0,00 ms, sonst war ein eigener Job nach 16 Frames nicht
        // fertig; sched = Schedule-Block ohne Complete. runs/offs = Laeufe des vorigen Zyklus + Bitmaske der
        // Frame-Offsets (Erwartung 5 / bis zu 5 Bits; weniger Bits = Offset-Kollision). recallMiss = Fahrzeuge OHNE
        // Disabled im stationaeren Sperrzustand je Typ (x/y; y=0 wenn der Typ nicht stationaer gesperrt war) —
        // Erwartung deutlich unter 5 % (Vanilla-Clear im Facility-Tick + Nachlaeufer).
        if (IsDebugLogging && IsFirstUpdateInWindow(frame, 300))
        {
            Mod.LogDebug($"[ServiceTimeWindow] V444.14 volume — P: wait={postWaiting.m_Count} vol={postWaiting.m_Volume} disp={postWaiting.m_Dispatched} veh={postFleet.m_Vehicles} cap={m_PostAvgCapacity:F0} trips={m_PostPendingTrips}"
                + $" | G: wait={garbageWaiting.m_Count} vol={garbageWaiting.m_Volume} disp={garbageWaiting.m_Dispatched} veh={garbageFleet.m_Vehicles} cap={m_GarbageAvgCapacity:F0} trips={m_GarbagePendingTrips}"
                + $" | own={TicksToMs(tOwn1 - tOwn0):F2}ms sched={TicksToMs(tJobs1 - tJobs0):F2}ms runs={lastRuns} offs=0x{lastOffsets:X4}"
                + $" | recallMiss G={recallStats.m_GarbageMiss}/{recallStats.m_GarbageTotal} P={recallStats.m_PostMiss}/{recallStats.m_PostTotal}"
                + $" M={recallStats.m_MaintenanceMiss}/{recallStats.m_MaintenanceTotal} PP={recallStats.m_PoliceMiss}/{recallStats.m_PoliceTotal}");
        }

        // V444.0: Nichts blockiert → kein Cooldown-Job noetig (V444.14: ein Recall-Clear lief oben nur beim Uebergang)
        if (!garbageBlocked && !postBlocked && !maintenanceBlocked && !policePatrolBlocked)
        {
            if (IsDebugLogging && IsFirstUpdateInWindow(frame, 300))
                Mod.LogDebug($"[ServiceTimeWindow] t={currentHour:F1}h — all services allowed");
            return;
        }

        ScheduleBlockJobs();

        if (IsDebugLogging && IsFirstUpdateInWindow(frame, 300))
        {
            Mod.LogDebug($"[ServiceTimeWindow] t={currentHour:F1}h — G={BoolStr(garbageBlocked)} P={BoolStr(postBlocked)} M={BoolStr(maintenanceBlocked)} PP={BoolStr(policePatrolBlocked)}");
        }
    }

    /// <summary>
    /// V444.9/V444.13 M-3 Fix: Pre-Dispatch Cooldown — SEQUENZIELL gekettet (nicht parallel), weil alle Jobs
    /// denselben RW ServiceRequest-Handle teilen (ECS-Safety-Violation bei Parallel). Disjunkte Archetypen →
    /// faktisch korrekt, aber Kette ist ECS-konform und genauso schnell.
    /// V444.14: Eigene Methode — laeuft im schweren Lauf UND in jedem Folge-Lauf des Zyklus (Cycle-Guard: direkt vor
    /// dem jeweiligen Dispatch-System, s. Kopfkommentar) und liest die m_*Blocked-Felder (im Folge-Lauf gibt es
    /// keine Neuberechnung). Kein Complete (Audit M-2): Dependency uebergibt den Handle ans Entities-Dependency-
    /// System — das Dispatch-System erbt ihn fuer ServiceRequest RW, die Sequenz Block->Dispatch ist damit garantiert;
    /// m_JobHandle sammelt ihn fuer den Zyklus-Anfang. Input ist Dependency, das nach dem Recall-Block die
    /// Mengen-Jobs (ServiceRequest RO) enthaelt — RW nach RO, korrekt sequenziert.
    /// </summary>
    private void ScheduleBlockJobs()
    {
        if (!m_GarbageBlocked && !m_PostBlocked && !m_MaintenanceBlocked && !m_PolicePatrolBlocked)
            return;
        var serviceRequestHandle = GetComponentTypeHandle<ServiceRequest>(false);
        var blockHandle = Dependency;
        bool any = false;
        if (m_GarbageBlocked && !m_GarbageRequestQuery.IsEmptyIgnoreFilter)
        {
            blockHandle = new BlockServiceRequestJob { m_ServiceRequestType = serviceRequestHandle }
                .ScheduleParallel(m_GarbageRequestQuery, blockHandle);
            any = true;
        }
        if (m_PostBlocked && !m_PostRequestQuery.IsEmptyIgnoreFilter)
        {
            blockHandle = new BlockServiceRequestJob { m_ServiceRequestType = serviceRequestHandle }
                .ScheduleParallel(m_PostRequestQuery, blockHandle);
            any = true;
        }
        if (m_MaintenanceBlocked && !m_MaintenanceRequestQuery.IsEmptyIgnoreFilter)
        {
            blockHandle = new BlockServiceRequestJob { m_ServiceRequestType = serviceRequestHandle }
                .ScheduleParallel(m_MaintenanceRequestQuery, blockHandle);
            any = true;
        }
        if (m_PolicePatrolBlocked && !m_PolicePatrolRequestQuery.IsEmptyIgnoreFilter)
        {
            blockHandle = new BlockServiceRequestJob { m_ServiceRequestType = serviceRequestHandle }
                .ScheduleParallel(m_PolicePatrolRequestQuery, blockHandle);
            any = true;
        }
        if (any)
        {
            Dependency = blockHandle;
            m_JobHandle = Unity.Jobs.JobHandle.CombineDependencies(m_JobHandle, blockHandle);
        }
    }

    /// <summary>
    /// V444.6: Berechnet ob ein Service-Typ aktuell blockiert ist.
    /// adaptiveBlocked wird EINMAL pro Lauf aus der Rush-Maske vorberechnet (0 = nicht blockiert).
    /// </summary>
    private static bool IsBlocked(
        TrafficToolEssentialsSettings.ServiceTimeWindowMode mode,
        float currentHour,
        int fromHour, int toHour,
        bool adaptiveBlocked,
        int bufferMinutes)
    {
        switch (mode)
        {
            case TrafficToolEssentialsSettings.ServiceTimeWindowMode.Adaptive:
                return adaptiveBlocked; // Puffer bereits in adaptiveBlocked enthalten

            case TrafficToolEssentialsSettings.ServiceTimeWindowMode.Manual:
                // V444.12: Sperrzeit-Semantik (fromHour/toHour = gesperrtes Fenster, blockiert INNERHALB)
                if (IsInBlockedWindow(currentHour, fromHour, toHour))
                    return true;
                // V444.18: Vorlauf-Puffer auch im manuellen Modus — identische Logik wie Adaptiv
                if (bufferMinutes > 0 && fromHour != toHour)
                {
                    int h = math.clamp((int)currentHour, 0, 23);
                    int nextH = (h + 1) % 24;
                    if (nextH == fromHour)
                    {
                        float minInHour = (currentHour - h) * 60f;
                        if (minInHour >= (60f - bufferMinutes))
                            return true;
                    }
                }
                return false;

            default: // Off
                return false;
        }
    }

    // V444.17 M-5: IsInRushHour + IsInNormalizedWindow ENTFERNT (toter Heuristik-Pfad seit V444.16).
    // Rush laeuft ausschliesslich ueber die Median-Maske (m_RushMask).

    /// <summary>
    /// V444.12: Prueft ob die aktuelle Stunde im GESPERRTEN Fenster [fromHour, toHour) liegt.
    /// Sperrzeit-Semantik: Fahrzeuge werden INNERHALB des Fensters blockiert.
    /// Mitternacht-Wrap: fromHour > toHour (z.B. 22-06): gesperrt = (hour >= from || hour &lt; to).
    /// </summary>
    private static bool IsInBlockedWindow(float currentHour, int fromHour, int toHour)
    {
        // V444.12: from==to = KEINE Sperrzeit (Castle-Prinzip: leeres Fenster = nie blockiert)
        if (fromHour == toHour)
            return false;
        if (fromHour < toHour)
            return currentHour >= fromHour && currentHour < toHour;
        else // Wrap ueber Mitternacht (z.B. 22:00 - 06:00)
            return currentHour >= fromHour || currentHour < toHour;
    }

    /// <summary>
    /// V444.0: Fenster-basierter Debug-Log-Gate (Muster: DepotZoneDispatchSystem.IsFirstUpdateInWindow).
    /// </summary>
    private static bool IsFirstUpdateInWindow(uint frame, uint windowFrames)
    {
        return (frame % windowFrames) < 16; // UPDATE_INTERVAL = 16
    }

    /// <summary>
    /// V444.17/V444.18: Auftraege pro Fahrzeug — Wartung + Polizei.
    /// waiting / max(1, vehicles) — misst die LAST pro Fahrzeug, nicht die rohen Requests.
    /// V444.18 F-2: Waehrend einer Sperre kehren alle Fahrzeuge zurueck → vehicles=0. Ohne Cache
    /// wuerde das Badge auf die rohen Requests (5459!) springen. lastVehicles haelt den letzten
    /// Nicht-Null-Stand (Muster m_PostAvgCapacity-Kaskade). Reset bei Load (OnGamePreload).
    /// </summary>
    private int CalcPendingTrips(
        int waiting,
        EntityQuery vehicleQuery,
        TrafficToolEssentialsSettings.ServiceTimeWindowMode mode,
        ref int lastVehicles)
    {
        if (mode == TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off || waiting <= 0)
            return 0;

        int vehicles = vehicleQuery.CalculateEntityCount();
        if (vehicles > 0)
            lastVehicles = vehicles; // Nicht-Null-Stand cachen

        int divisor = lastVehicles > 0 ? lastVehicles : 1;
        return (int)math.ceil((float)waiting / divisor);
    }

    /// <summary>
    /// V444.13: Ausstehende Fahrten im MENGEN-Modell (Post + Muell).
    /// trips = ceil(Summe wartender Menge / mittlere Fahrzeugkapazitaet) — "mindestens so viele volle Ladungen
    /// stehen aus". Groessenordnungs-Schaetzung in Vanillas eigenen Einheiten, keine Prognose:
    ///   - m_Priority ist ein SNAPSHOT beim Erzeugen des Requests (Decomp MailAccumulationSystem.cs:241,
    ///     GarbageAccumulationSystem.cs:211); die Menge am Gebaeude waechst danach weiter -> Untergrenze.
    ///   - unterwegs bediente Gebaeude unter der Toleranz (Waypoint-Bedienung, PostVanAISystem.TryHandleBuildings)
    ///     fuellen die Tour zusaetzlich, zaehlen hier aber nicht -> Untergrenze.
    ///   - Summe max(sending, receiving) je Gebaeude ueberschaetzt gegenueber einer Tour, die liefert UND sammelt
    ///     (Faktor hoechstens 2) -> leichte Ueberschaetzung gegen das Optimum.
    /// Fallback bei unbekannter Kapazitaet (&lt; 1): 1 Auftrag = 1 Fahrt (konservativ, wie V444.12).
    /// Mindestens 1 Fahrt, sobald etwas wartet: Mauer gegen Priority 0 — Vanilla castet in
    /// MailAccumulationSystem.cs:241 OHNE Deckel auf ushort (ab 65536 Mail wrappt der Wert; MailBoxSystem.cs:61
    /// deckelt, MailAccumulation nicht) und Fremd-Mods koennen Requests mit 0 erzeugen.
    /// double statt float: bei Volumen &gt; 2^24 waere die float-Division um +-1 Fahrt ungenau.
    /// </summary>
    private static int CalcPendingTripsByVolume(int waitingCount, long waitingVolume, float avgCapacity)
    {
        if (waitingCount <= 0)
            return 0;
        if (avgCapacity < 1f)
            return waitingCount;
        double trips = math.ceil((double)waitingVolume / avgCapacity);
        return (int)math.clamp(trips, 1.0, int.MaxValue);
    }

    /// <summary>
    /// V444.13: Kapazitaets-Mittel der fahrenden Post-Flotte nachfuehren.
    /// Live-Wert aus dem FleetCapacityJob, wenn Fahrzeuge fahren; sonst letzten Wert halten; ist noch gar
    /// kein Wert bekannt (nach Load), Prefab-Mittel laden (Daten-Hierarchie Stufe 1: CS2 fuehrt die Kapazitaet
    /// im Prefab). Muster: VehicleStatsSystem.EnsureTrafficFlowRange (ToComponentDataArray auf Prefab-Query, Temp).
    /// Die Prefab-Query ist bei fruehen Spielstaenden (alle Post-Prefabs Locked) leer -> naechster Tick erneut
    /// (ein IsEmptyIgnoreFilter-Check je 16 Frames); Post-Requests gibt es dann aber auch nicht -> trips = 0.
    /// Nur Kapazitaet &gt; 0 zaehlt (wie im FleetCapacityJob): Fremd-Prefabs mit 0 wuerden das Mittel verfaelschen.
    /// </summary>
    private void UpdatePostAvgCapacity(FleetCapacity fleet)
    {
        if (fleet.m_Vehicles > 0)
        {
            m_PostAvgCapacity = (float)fleet.m_Capacity / fleet.m_Vehicles;
            return;
        }
        if (m_PostAvgCapacity > 0f || m_PostVanPrefabQuery.IsEmptyIgnoreFilter)
            return;

        NativeArray<PostVanData> prefabs = m_PostVanPrefabQuery.ToComponentDataArray<PostVanData>(Allocator.Temp);
        long sum = 0;
        int n = 0;
        for (int i = 0; i < prefabs.Length; i++)
        {
            if (prefabs[i].m_MailCapacity > 0)
            {
                sum += prefabs[i].m_MailCapacity;
                n++;
            }
        }
        prefabs.Dispose();
        if (n > 0)
        {
            m_PostAvgCapacity = (float)sum / n;
            if (IsDebugLogging)
                Mod.LogDebug($"[ServiceTimeWindow] V444.13: Post capacity from prefabs = {m_PostAvgCapacity:F0} ({n} prefabs)");
        }
    }

    /// <summary>V444.13: Wie UpdatePostAvgCapacity, fuer die Muell-Flotte (GarbageTruckData.m_GarbageCapacity).
    /// Bewusst ausgeschrieben statt generisch (Delegate wuerde pro Tick allokieren, bool-Schalter kostet Lesbarkeit).</summary>
    private void UpdateGarbageAvgCapacity(FleetCapacity fleet)
    {
        if (fleet.m_Vehicles > 0)
        {
            m_GarbageAvgCapacity = (float)fleet.m_Capacity / fleet.m_Vehicles;
            return;
        }
        if (m_GarbageAvgCapacity > 0f || m_GarbageTruckPrefabQuery.IsEmptyIgnoreFilter)
            return;

        NativeArray<GarbageTruckData> prefabs = m_GarbageTruckPrefabQuery.ToComponentDataArray<GarbageTruckData>(Allocator.Temp);
        long sum = 0;
        int n = 0;
        for (int i = 0; i < prefabs.Length; i++)
        {
            if (prefabs[i].m_GarbageCapacity > 0)
            {
                sum += prefabs[i].m_GarbageCapacity;
                n++;
            }
        }
        prefabs.Dispose();
        if (n > 0)
        {
            m_GarbageAvgCapacity = (float)sum / n;
            if (IsDebugLogging)
                Mod.LogDebug($"[ServiceTimeWindow] V444.13: Garbage capacity from prefabs = {m_GarbageAvgCapacity:F0} ({n} prefabs)");
        }
    }

    private static string BoolStr(bool v) => v ? "BLOCKED" : "ok";

    // V444.13: Stopwatch-Ticks -> Millisekunden (nur Diagnose-Zeile, Frequency ist plattformabhaengig).
    private static double TicksToMs(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    // ═══════════════════════════════════════════════════════════════
    // V444.16: 5-Tage-Ring-Buffer — Datenerhebung + Rush-Analyse
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V444.16: Dichte-Erhebung — jeden schweren Lauf (alle 16 Frames) aufgerufen. Drei Ereignisse:
    ///   LOAD-TICK (m_PrevHour == -1): Bootstrap bei jungfraeulichem Profil; WIP aus Save fortgefuehrt.
    ///   STUNDENWECHSEL: Mittelwert der Sub-Samples der VORIGEN Stunde -> WIP[prevHour].
    ///   MITTERNACHT (hourSlot &lt; m_PrevHour): WIP -> Ring (wenn >= 12h valide), Median neu, Rush-Analyse ab 3 Tagen.
    /// Danach: Sub-Sample der laufenden Stunde, falls ein neuer Sub-Slot begonnen hat.
    /// Main-Thread, ohne Fence (V444.14 M-2: CalculateEntityCount ist strukturell).
    /// </summary>
    private void UpdateTrafficDensity(int hourSlot, float currentHour)
    {
        if (!EntityManager.HasComponent<TrafficDensityProfile>(m_ManagerEntity))
            return;

        if (m_PrevHour < 0)
        {
            // LOAD-TICK
            var p0 = EntityManager.GetComponentData<TrafficDensityProfile>(m_ManagerEntity);
            if (p0.IsIntact && p0.m_FilledDays == 0 && p0.m_WipHourMask == 0u
                && TryBootstrapFromVehicleHistory(ref p0))
            {
                EntityManager.SetComponentData(m_ManagerEntity, p0);
            }
            if (IsDebugLogging)
                Mod.LogDebug($"[ServiceTimeWindow] V444.16 LOAD-TICK h={hourSlot} days={p0.m_FilledDays}/{TrafficDensityProfile.RING_DAYS} wip=0x{p0.m_WipHourMask:X6} ({math.countbits(p0.m_WipHourMask)}h) mask=0x{p0.m_RushMask:X6}");
            m_PrevHour = hourSlot;
            m_HourAccum = 0;
            m_HourSampleCount = 0;
            m_LastSubSlot = -1;
        }
        else if (hourSlot != m_PrevHour)
        {
            // STUNDENWECHSEL (ggf. MITTERNACHT)
            var p = EntityManager.GetComponentData<TrafficDensityProfile>(m_ManagerEntity);
            if (p.IsIntact)
            {
                CommitHour(ref p, m_PrevHour);
                if (hourSlot < m_PrevHour)
                    CommitDay(ref p);
                CopySparklineToProfile(ref p);
                EntityManager.SetComponentData(m_ManagerEntity, p);
            }
            else
            {
                m_HourAccum = 0;
                m_HourSampleCount = 0;
            }
            m_PrevHour = hourSlot;
        }

        // SUB-SAMPLE der laufenden Stunde
        int subInHour = math.clamp((int)((currentHour - hourSlot) * SUB_SAMPLES_PER_HOUR), 0, SUB_SAMPLES_PER_HOUR - 1);
        int subSlot = hourSlot * SUB_SAMPLES_PER_HOUR + subInHour;
        if (subSlot != m_LastSubSlot)
        {
            m_HourAccum += m_ActivePersonalCarQuery.CalculateEntityCount();
            m_HourSampleCount++;
            m_LastSubSlot = subSlot;
        }
    }

    /// <summary>
    /// V444.16: Stunde abschliessen — Mittelwert der Sub-Samples in den WIP-Tag. Ohne Samples
    /// bleibt das Stunden-Bit ungesetzt, der Median ignoriert die Stunde fuer diesen Tag.
    /// </summary>
    private void CommitHour(ref TrafficDensityProfile p, int hour)
    {
        long mean = -1;
        if (m_HourSampleCount > 0)
        {
            mean = m_HourAccum / m_HourSampleCount;
            p.m_WipDensity[hour] = (uint)mean; // V444.20: uint, kein Deckel bei 65535 mehr
            p.m_WipHourMask |= 1u << hour;
        }
        if (IsDebugLogging)
            Mod.LogDebug($"[ServiceTimeWindow] V444.16 HOUR h={hour} mean={mean} samples={m_HourSampleCount} wip=0x{p.m_WipHourMask:X6} ({math.countbits(p.m_WipHourMask)}h) days={p.m_FilledDays}");
        m_HourAccum = 0;
        m_HourSampleCount = 0;
    }

    /// <summary>
    /// V444.16: Tag abschliessen (Mitternacht). WIP -> Ring wenn >= MIN_HOURS_PER_DAY Stunden;
    /// sonst verwerfen. Danach Median neu und — ab MIN_DAYS_FOR_ANALYSIS — Rush-Analyse.
    /// </summary>
    private void CommitDay(ref TrafficDensityProfile p)
    {
        int validHours = math.countbits(p.m_WipHourMask);
        bool pushed = validHours >= TrafficDensityProfile.MIN_HOURS_PER_DAY;
        uint medianMask = 0u;
        bool analyzed = false;
        var rushDiag = default(RushDiag);
        int head = p.m_RingHead;

        if (pushed)
        {
            p.PushDayToRing(p.m_WipDensity, p.m_WipHourMask);
            if (p.m_CompletedDays < byte.MaxValue)
                p.m_CompletedDays++;
            medianMask = p.RebuildMedianProfile();
            if (p.m_FilledDays >= TrafficDensityProfile.MIN_DAYS_FOR_ANALYSIS)
            {
                AnalyzeRushHours(ref p, out rushDiag);
                analyzed = true;
            }
        }
        p.ClearWip();

        if (IsDebugLogging)
        {
            var sb = new System.Text.StringBuilder(400);
            sb.Append("[ServiceTimeWindow] V444.19 DAY ").Append(pushed ? "pushed" : "DISCARDED")
              .Append(" hours=").Append(validHours).Append("/24")
              .Append(" slot=").Append(head)
              .Append(" days=").Append(p.m_FilledDays).Append('/').Append(TrafficDensityProfile.RING_DAYS)
              .Append(" total=").Append(p.m_CompletedDays)
              .Append(" medianHours=").Append(math.countbits(medianMask)).Append("/24")
              .Append(" analyzed=").Append(analyzed);
            if (analyzed)
                sb.Append(" base=").Append((int)rushDiag.m_Base).Append(" top=").Append((int)rushDiag.m_Top)
                  .Append(" hub=").Append((int)rushDiag.m_Hub)
                  .Append(" ratio=").Append(rushDiag.m_Ratio.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))
                  .Append(" gate=").Append(GateLabel(rushDiag.m_GateFail))
                  .Append(" tv=").Append(rushDiag.m_TV)
                  .Append(" cand=").Append(rushDiag.m_CandidatesBeforeErosion)
                  .Append(" split=").Append(rushDiag.m_Splits)
                  .Append(" blocks=").Append(rushDiag.m_Blocks)
                  .Append(" ero=").Append(rushDiag.m_ErodedBlock).Append('/').Append(rushDiag.m_ErodedTotal);
            sb.Append(" mask=0x").Append(p.m_RushMask.ToString("X6"))
              .Append(" thresh=").Append(p.m_Threshold)
              .Append(" blockedH=").Append((BlockedMinutesPerDay(p.m_RushMask, p.m_BufferMinutes) / 60f)
                  .ToString("F1", System.Globalization.CultureInfo.InvariantCulture))
              .Append(" median=[");
            for (int di = 0; di < TrafficDensityProfile.DENSITY_SIZE; di++)
            {
                if (di > 0) sb.Append(',');
                sb.Append(p.m_Density[di]);
            }
            sb.Append(']');
            Mod.LogDebug(sb.ToString());
        }
    }

    /// <summary>
    /// V444.7/V444.16: DATA-BOOTSTRAP — initialisiert RING-TAG 0 aus der PKW-Historie
    /// (VehicleStatsHistoryComponent, 48 Samples a 30 Spielminuten = bis zu 24h).
    /// V444.16: Nur Stunden MIT Samples werden als valide markiert (hourMask); Fill fehlender
    /// Stunden uebernimmt zentral RebuildMedianProfile. KEINE Rush-Analyse (1 Tag &lt; MIN_DAYS_FOR_ANALYSIS).
    /// Einmaligkeit: nur bei FilledDays == 0 UND WipHourMask == 0 (Load-Tick).
    /// </summary>
    private bool TryBootstrapFromVehicleHistory(ref TrafficDensityProfile profile)
    {
        if (m_VehicleStatsHistoryQuery.IsEmpty)
            return false;

        Entity histEntity;
        using (var entities = m_VehicleStatsHistoryQuery.ToEntityArray(Unity.Collections.Allocator.Temp))
        {
            if (entities.Length == 0)
                return false;
            histEntity = entities[0];
        }

        var hist = EntityManager.GetComponentData<VehicleStatsHistoryComponent>(histEntity);

        if (hist.Count < 2)
            return false;
        if (hist.PersonalCarHistory.Length == 0)
            return false;

        int readStart = (hist.WriteIndex - hist.Count + VehicleStatsHistoryComponent.HISTORY_SIZE)
                        % VehicleStatsHistoryComponent.HISTORY_SIZE;

        var accumulator = new int[TrafficDensityProfile.DENSITY_SIZE];
        var counter = new int[TrafficDensityProfile.DENSITY_SIZE];
        var clamped = new bool[TrafficDensityProfile.DENSITY_SIZE]; // V444.20: Deckel-Guard

        float sampleInterval = VehicleStatsHistoryComponent.SAMPLE_INTERVAL;
        for (int i = 0; i < hist.Count; i++)
        {
            int bufIdx = (readStart + i) % VehicleStatsHistoryComponent.HISTORY_SIZE;
            if (bufIdx >= hist.PersonalCarHistory.Length)
                continue;

            ushort value = hist.PersonalCarHistory[bufIdx];
            float sampleTime = hist.LastSampleTime - (hist.Count - 1 - i) * sampleInterval;
            sampleTime = sampleTime - math.floor(sampleTime);
            int hour = math.clamp((int)(sampleTime * 24f), 0, 23);
            accumulator[hour] += value;
            counter[hour]++;
            if (value == ushort.MaxValue) // V444.20: VSHC-Deckel
                clamped[hour] = true;
        }

        // V444.16/V444.20: Tag aus History — Stunden MIT Samples markieren (V444.20: OHNE Deckel-Sample)
        var day = new FixedList128Bytes<uint>(); // V444.20: uint
        uint hourMask = 0u;
        int filledCount = 0;
        int clampedCount = 0;
        for (int h = 0; h < TrafficDensityProfile.DENSITY_SIZE; h++)
        {
            if (counter[h] > 0 && !clamped[h])
            {
                int avg = accumulator[h] / counter[h];
                day.Add((uint)avg);
                hourMask |= 1u << h;
                filledCount++;
            }
            else
            {
                if (clamped[h]) clampedCount++;
                day.Add(0u);
            }
        }

        if (filledCount < TrafficDensityProfile.MIN_HOURS_PER_DAY)
            return false;

        // V444.16: In den Ring schieben (Tag 0), Median berechnen (1 Tag = Tag selbst)
        profile.PushDayToRing(day, hourMask);
        if (profile.m_CompletedDays < byte.MaxValue)
            profile.m_CompletedDays++;
        profile.ClearWip(); // Castle: Aufruf-Bedingung ist WipHourMask==0, aber defensiv explizit leeren
        uint medianMask = profile.RebuildMedianProfile();

        if (IsDebugLogging)
        {
            var sb = new System.Text.StringBuilder(256);
            sb.Append("[ServiceTimeWindow] V444.20 BOOTSTRAP(RING) hours=").Append(filledCount).Append("/24")
              .Append(" clamped=").Append(clampedCount)
              .Append(" medianHours=").Append(math.countbits(medianMask)).Append("/24")
              .Append(" days=").Append(profile.m_FilledDays).Append('/').Append(TrafficDensityProfile.RING_DAYS)
              .Append(" (no analysis before ").Append(TrafficDensityProfile.MIN_DAYS_FOR_ANALYSIS).Append(" days)")
              .Append(" samplesPerHour=[");
            for (int h2 = 0; h2 < TrafficDensityProfile.DENSITY_SIZE; h2++)
            {
                if (h2 > 0) sb.Append(',');
                sb.Append(counter[h2]);
            }
            sb.Append(']');
            Mod.LogDebug(sb.ToString());
        }
        return true;
    }

    /// <summary>
    /// V444.8: Laedt persistierte Sparkline-Daten aus dem TrafficDensityProfile in die Runtime-int[].
    /// Aufgerufen einmalig nach Load/NewGame, sobald die Manager-Entity existiert.
    /// Defensive Length-Checks: bei korruptem/kurzem Profil bleiben die int[] bei 0 (Clear in OnGamePreload).
    /// </summary>
    private void LoadSparklineFromEntity()
    {
        if (!EntityManager.HasComponent<TrafficDensityProfile>(m_ManagerEntity))
            return;
        var profile = EntityManager.GetComponentData<TrafficDensityProfile>(m_ManagerEntity);
        for (int i = 0; i < 24; i++)
        {
            m_SparklineGarbage[i] = (i < profile.m_SparkGarbage.Length) ? profile.m_SparkGarbage[i] : 0;
            m_SparklinePost[i] = (i < profile.m_SparkPost.Length) ? profile.m_SparkPost[i] : 0;
            m_SparklineMaintenance[i] = (i < profile.m_SparkMaintenance.Length) ? profile.m_SparkMaintenance[i] : 0;
            m_SparklinePolicePatrol[i] = (i < profile.m_SparkPolicePatrol.Length) ? profile.m_SparkPolicePatrol[i] : 0;
        }
        if (IsDebugLogging)
            Mod.LogDebug("[ServiceTimeWindow] V444.8: Loaded sparkline data from entity");
    }

    /// <summary>
    /// V444.8: Kopiert die Runtime-int[] Sparklines in das TrafficDensityProfile (fuer Persistierung).
    /// Aufgerufen pro Stundenwechsel in UpdateTrafficDensity — piggybackt auf dem ohnehin
    /// stattfindenden SetComponentData (kein zusaetzlicher Entity-Write).
    /// int → ushort: math.min gegen 65535 (PendingTrips = geschaetzte Fahrten, realistisch &lt;5000, Castle-Prinzip).
    /// </summary>
    private void CopySparklineToProfile(ref TrafficDensityProfile profile)
    {
        for (int i = 0; i < 24; i++)
        {
            if (i < profile.m_SparkGarbage.Length)
                profile.m_SparkGarbage[i] = (ushort)math.min(m_SparklineGarbage[i], 65535);
            if (i < profile.m_SparkPost.Length)
                profile.m_SparkPost[i] = (ushort)math.min(m_SparklinePost[i], 65535);
            if (i < profile.m_SparkMaintenance.Length)
                profile.m_SparkMaintenance[i] = (ushort)math.min(m_SparklineMaintenance[i], 65535);
            if (i < profile.m_SparkPolicePatrol.Length)
                profile.m_SparkPolicePatrol[i] = (ushort)math.min(m_SparklinePolicePatrol[i], 65535);
        }
    }

    /// <summary>V444.17/V444.18/V444.19: Beweiszahlen einer Analyse (Gate-Ursache, TV, Tal-Spaltungen, Doppel-Peak).</summary>
    private struct RushDiag
    {
        public const byte FAIL_ABS = 1, FAIL_REL = 2, FAIL_TV = 3;
        public float m_Base, m_Top, m_Hub, m_Ratio;
        public byte m_GateFail;    // V444.19: 0 = pass, sonst FAIL_*
        public int m_TV;           // V444.19 F-4: Totalvariation des normierten Profils
        public int m_CandidatesBeforeErosion;
        public int m_Splits;       // V444.19 F-1: Phase-1a Tal-Spaltungen
        public int m_Blocks;
        public int m_ErodedBlock;
        public int m_ErodedTotal;
    }

    /// <summary>
    /// V444.15/V444.16/V444.18: Hub-normierte Rang-Erosion auf dem 5-Tage-Median — sockel- und skaleninvariant.
    ///
    /// ALGORITHMUS:
    ///   base = Mittel der 3 niedrigsten Werte (Nacht-Tief = Sockel + Minimum)
    ///   top  = Mittel der 2 hoechsten Werte (Peak)
    ///   hub  = top - base  (der NUTZBARE Variationsbereich, sockelunabhaengig)
    ///   n[h] = (density[h] - base) / hub  (normalisiert auf ~0..1)
    ///   Gate: hub &lt; 200 ABS ODER hub/base &lt; 0.06 REL → kein Rush (V444.16/V444.17)
    ///   Struktur-Gate (V444.19): TV = Σ|n100[h]-n100[h-1]| &gt; 600 (bestehende Maske: 800) → kein Rush
    ///   Kandidaten: n ≥ 0.60  (Hysterese: Bit alt → n ≥ 0.50) — V444.18 von 0.75/0.65
    ///   Erosion in DREI Stufen (V444.18/V444.19):
    ///     Phase 1a (V444.19): Tal-Spaltung (2h-Tal, VALLEY_PROM=20) VOR der Rand-Erosion
    ///     Phase 1: Block-Deckel K_BLOCK=5 (kein Block laenger als 5; Ein-Peak bitidentisch)
    ///     Phase 2: Gesamt-Deckel K_TOTAL=8 mit Block-Schutz (zwei Perioden 5+3 / 4+4)
    ///   Score = n + 0.10 * bitAlt + 0.10 * max(0, n[h] - n[h-1])  (Gradient-Bonus)
    /// </summary>
    private static void AnalyzeRushHours(ref TrafficDensityProfile profile, out RushDiag diag)
    {
        diag = default;
        const int N = TrafficDensityProfile.DENSITY_SIZE; // 24
        const int BASE_K = 3;
        const int TOP_K = 2;
        // V444.18: 0.75/0.65 → 0.60/0.50 (Hysterese-Abstand 0.10 unveraendert). Herleitung: Jens' Abend-Huegel
        // 0.61-0.74 ueber drei Datenstaende; Sweep 0.55/0.60/0.65: 0.65 verfehlt Tag-3-Stand (h18=0.64),
        // 0.55 verdoppelt Fantasie-Abende bei Grenzfall-Staedten. [Stufe 4, Abloesung: cand=/blocks=]
        const float THETA_ON = 0.60f;
        const float THETA_OFF = 0.50f;
        // V444.16 Gate-Konstanten. Herleitung (Grundsatzanalyse 2026-10-06, Fable-Entwurf §3.6):
        // ABS 200: Unter 200 Fz Variation ist keine Rush definierbar (Kleinstadt-Rauschen).
        // REL 0.06/0.04: Grossstadt-Rauschen bei base 50.000: Poisson σ ≈ 224 einer Momentaufnahme,
        //   nach 6-Sample-Mittel ≈ 91, nach 5-Tage-Median ≈ 65; Spread top2-base3 ueber 24 Werte
        //   ≈ 3-4 σ = 200-260 Fz → ABS allein offen, REL schliesst (260/50.000 = 0.005 ≪ 0.06).
        //   Gegenfall +25.000-Sockel: 3091/32.045 = 0.0965 → fiel unter dem alten 0.10 durch, ueber 0.06 → pass.
        //   [ANNAHME 0.06/0.04 — Abloesung: Log-Kennzahl ratio= ueber Testrunden]
        const float GATE_HUB_ABS_MIN = 200f;
        const float GATE_REL_ON = 0.06f;
        const float GATE_REL_OFF = 0.04f;
        // V444.18: K_MAX → K_BLOCK (je Periode, = altes K_MAX: Ein-Peak bitidentisch) + K_TOTAL (zwei Perioden).
        const int K_BLOCK = 5;
        const int K_TOTAL = 8;
        // V444.19 F-1: Tal-Spaltung (Phase 1a). ZWEI benachbarte interne Stunden, beide >= VALLEY_PROM unter
        // dem Block-Maximum links UND rechts → Block spaltet sich am tieferen Tal-Bit.
        // [ANNAHME 20, Stufe 4 — Abloesung: Log-Kennzahl split=]
        const int VALLEY_PROM = 20;
        // V444.19 F-4: Struktur-Gate (Totalvariation). Zufall hat TV > 660 (Median 856), echte Profile < 504.
        // [ANNAHME 600/800 — Abloesung: Log-Kennzahl tv=]
        const int TV_MAX_ON = 600;
        const int TV_MAX_OFF = 800;

        if (profile.m_Density.Length < N)
            return;

        // Schritt 1: Sortierte Kopie (Insertion Sort, N=24, FixedList = Stack)
        // V444.20: uint (FixedList128Bytes, Kapazitaet 31 >= 24; 64B haetten fuer uint nur 15)
        var sorted = new Unity.Collections.FixedList128Bytes<uint>();
        for (int i = 0; i < N; i++)
            sorted.Add(profile.m_Density[i]);
        for (int i = 1; i < N; i++)
        {
            uint key = sorted[i];
            int j = i - 1;
            while (j >= 0 && sorted[j] > key)
            {
                sorted[j + 1] = sorted[j];
                j--;
            }
            sorted[j + 1] = key;
        }

        // Schritt 2: base (Nacht-Tief) und top (Peak-Mittel)
        float baseSum = 0f;
        for (int i = 0; i < BASE_K; i++) baseSum += sorted[i];
        float baseMean = baseSum / BASE_K;

        float topSum = 0f;
        for (int i = N - TOP_K; i < N; i++) topSum += sorted[i];
        float topMean = topSum / TOP_K;

        float hub = topMean - baseMean;
        diag.m_Base = baseMean; diag.m_Top = topMean; diag.m_Hub = hub;
        diag.m_Ratio = baseMean >= 1f ? hub / baseMean : float.PositiveInfinity;

        // Schritt 3: Gate — ABS und REL muessen BEIDE passen (V444.16)
        // V444.17 M-1: baseMean < 1 ist KEIN Gate-Fail — bei base < 1: REL trivial erfuellt, nur ABS entscheidet.
        bool hadRush = profile.m_RushMask != 0;
        float gateRel = hadRush ? GATE_REL_OFF : GATE_REL_ON;
        bool relFail = baseMean >= 1f && (hub / baseMean) < gateRel;
        if (hub < GATE_HUB_ABS_MIN || relFail)
        {
            diag.m_GateFail = hub < GATE_HUB_ABS_MIN ? RushDiag.FAIL_ABS : RushDiag.FAIL_REL;
            profile.m_Threshold = 0;
            profile.m_RushMask = 0u;
            return;
        }

        // Schritt 4: Normalisierung + Kandidaten
        // n[h] = (density[h] - base) / hub — sockel- und skaleninvariant
        uint oldMask = profile.m_RushMask;
        uint candidates = 0u;
        int candidateCount = 0;
        // n-Werte als FixedList (int × 100 fuer Praezision ohne float-Array)
        var n100 = new Unity.Collections.FixedList128Bytes<int>();
        for (int h = 0; h < N; h++)
        {
            int nVal = (int)((profile.m_Density[h] - baseMean) / hub * 100f);
            n100.Add(nVal);
            float theta = ((oldMask >> h) & 1) != 0 ? THETA_OFF : THETA_ON;
            if (nVal >= (int)(theta * 100f))
            {
                candidates |= (1u << h);
                candidateCount++;
            }
        }
        diag.m_CandidatesBeforeErosion = candidateCount;

        // Schritt 4b (V444.19 F-4): Struktur-Gate — Totalvariation (Herleitung bei TV_MAX_*).
        int tv = 0;
        for (int h = 0; h < N; h++)
        {
            int d = n100[h] - n100[(h + N - 1) % N];
            tv += d < 0 ? -d : d;
        }
        diag.m_TV = tv;
        if (tv > (hadRush ? TV_MAX_OFF : TV_MAX_ON))
        {
            diag.m_GateFail = RushDiag.FAIL_TV;
            profile.m_Threshold = 0;
            profile.m_RushMask = 0u;
            return;
        }

        // Schritt 5 (V444.18/V444.19): Erosion in drei Stufen.
        // Phase 1a (V444.19 F-1) — Tal-Spaltung VOR der Rand-Erosion: ueberlanger Block mit 2h-Tal wird gespalten.
        while (true)
        {
            int valleyH = -1;
            int valleyN = int.MaxValue;
            for (int h = 0; h < N; h++)
            {
                if (((candidates >> h) & 1) == 0 || ((candidates >> ((h + N - 1) % N)) & 1) != 0) continue;
                int len = BlockLength(candidates, h);
                if (len <= K_BLOCK) continue;
                for (int i = 1; i < len - 2; i++)
                {
                    int m0 = (h + i) % N, m1 = (h + i + 1) % N;
                    int low = math.min(n100[m0], n100[m1]);
                    if (low >= valleyN) continue;
                    int leftMax = int.MinValue, rightMax = int.MinValue;
                    for (int j = 0; j < i; j++) leftMax = math.max(leftMax, n100[(h + j) % N]);
                    for (int j = i + 2; j < len; j++) rightMax = math.max(rightMax, n100[(h + j) % N]);
                    int lid = math.min(leftMax, rightMax) - VALLEY_PROM;
                    if (n100[m0] <= lid && n100[m1] <= lid)
                    {
                        valleyN = low;
                        valleyH = n100[m0] <= n100[m1] ? m0 : m1;
                    }
                }
            }
            if (valleyH < 0) break;
            candidates &= ~(1u << valleyH);
            candidateCount--;
            diag.m_Splits++;
        }

        // Phase 1 — Block-Deckel: kein zusammenhaengender Block laenger als K_BLOCK.
        while (true)
        {
            int worstH = -1;
            int worstScore = int.MaxValue;
            for (int h = 0; h < N; h++)
            {
                if (((candidates >> h) & 1) == 0) continue;
                if (!IsEdge(candidates, h)) continue;
                if (BlockLength(candidates, h) <= K_BLOCK) continue;
                int score = EdgeScore(in n100, oldMask, h);
                if (score < worstScore) { worstScore = score; worstH = h; }
            }
            if (worstH < 0) break;
            candidates &= ~(1u << worstH);
            candidateCount--;
            diag.m_ErodedBlock++;
        }

        // Phase 2 — Gesamt-Deckel K_TOTAL mit zweistufigem Block-Schutz (V444.16):
        // Stufe 1: isoliertes Bit (letzter Rest einer Periode) wird geschuetzt.
        // Stufe 2: wenn NUR noch isolierte Bits uebrig und > K_TOTAL → Schutz faellt.
        bool protectBlocks = true;
        while (candidateCount > K_TOTAL)
        {
            int worstH = -1;
            int worstScore = int.MaxValue;
            for (int h = 0; h < N; h++)
            {
                if (((candidates >> h) & 1) == 0) continue;
                if (!IsEdge(candidates, h)) continue;
                if (protectBlocks && IsIsolated(candidates, h)) continue;
                int score = EdgeScore(in n100, oldMask, h);
                if (score < worstScore) { worstScore = score; worstH = h; }
            }
            if (worstH < 0)
            {
                if (protectBlocks) { protectBlocks = false; continue; }
                break;
            }
            candidates &= ~(1u << worstH);
            candidateCount--;
            diag.m_ErodedTotal++;
        }

        // V444.18: Bloecke zaehlen (Bit gesetzt, Vorgaenger nicht — zyklisch)
        for (int h = 0; h < N; h++)
            if (((candidates >> h) & 1) != 0 && ((candidates >> ((h + N - 1) % N)) & 1) == 0)
                diag.m_Blocks++;

        // Schritt 6: Threshold fuer Diagnose (base + THETA_ON * hub = Kandidaten-Schwelle in Fahrzeugen)
        // V444.20: uint. Double statt float: (float)uint.MaxValue rundet auf 2^32, Cast waere undefiniert.
        profile.m_Threshold = (uint)math.clamp((double)(baseMean + THETA_ON * hub), 0.0, 4294967295.0);
        profile.m_RushMask = candidates & 0x00FFFFFFu;
    }

    /// <summary>V444.18: Rand einer Kandidaten-Periode (Vorgaenger ODER Nachfolger nicht gesetzt, zyklisch).</summary>
    private static bool IsEdge(uint c, int h)
    {
        const int N = TrafficDensityProfile.DENSITY_SIZE;
        return ((c >> ((h + N - 1) % N)) & 1) == 0 || ((c >> ((h + 1) % N)) & 1) == 0;
    }

    /// <summary>V444.18: Isoliertes Bit (links UND rechts kein Kandidat) — letzter Rest einer Periode.</summary>
    private static bool IsIsolated(uint c, int h)
    {
        const int N = TrafficDensityProfile.DENSITY_SIZE;
        return ((c >> ((h + N - 1) % N)) & 1) == 0 && ((c >> ((h + 1) % N)) & 1) == 0;
    }

    /// <summary>V444.18: Laenge des zusammenhaengenden Blocks, der Stunde h enthaelt (zyklisch, max N).</summary>
    private static int BlockLength(uint c, int h)
    {
        const int N = TrafficDensityProfile.DENSITY_SIZE;
        int len = 1;
        int k = (h + N - 1) % N;
        while (len < N && ((c >> k) & 1) != 0) { len++; k = (k + N - 1) % N; }
        k = (h + 1) % N;
        while (len < N && ((c >> k) & 1) != 0) { len++; k = (k + 1) % N; }
        return len;
    }

    /// <summary>V444.18: Erosions-Score einer Rand-Stunde — V444.15-Formel (n + Gradient-Bonus + Bestands-Bonus).</summary>
    private static int EdgeScore(in Unity.Collections.FixedList128Bytes<int> n100, uint oldMask, int h)
    {
        const int N = TrafficDensityProfile.DENSITY_SIZE;
        const float GAMMA = 0.10f;
        int prevH = (h + N - 1) % N;
        int gradientBonus = (int)(GAMMA * 100f * math.max(0, n100[h] - n100[prevH]) / 100f);
        int altBonus = ((oldMask >> h) & 1) != 0 ? 10 : 0;
        return n100[h] + gradientBonus + altBonus;
    }

    /// <summary>V444.19 F-10: Sperrdauer je Spieltag in Minuten = Rush-Stunden × 60 + je Block-Anfang ein Puffer.
    /// V445.0: internal — ServiceDemandSystem rechnet damit T_free = 24 h - Sperrstunden (bitgleich zur Sperre).</summary>
    internal static int BlockedMinutesPerDay(uint mask, int bufferMinutes)
    {
        const int N = TrafficDensityProfile.DENSITY_SIZE;
        int minutes = math.countbits(mask & 0x00FFFFFFu) * 60;
        for (int h = 0; h < N; h++)
            if (((mask >> h) & 1) != 0 && ((mask >> ((h + N - 1) % N)) & 1) == 0)
                minutes += bufferMinutes;
        return minutes;
    }

    /// <summary>V444.19: Gate-Ergebnis fuers DAY-Log.</summary>
    private static string GateLabel(byte gateFail)
    {
        switch (gateFail)
        {
            case RushDiag.FAIL_ABS: return "FAIL-ABS";
            case RushDiag.FAIL_REL: return "FAIL-REL";
            case RushDiag.FAIL_TV: return "FAIL-TV";
            default: return "pass";
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // V444.2: Manager-Entity Lifecycle (SyncGroupSystem-Pattern)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V444.9 A-1: Cleared Disabled auf allen fahrenden Fahrzeugen (All-Off-Cleanup).
    /// Verhindert unnuetigen Depot-Trip wenn ALLE Modi gleichzeitig auf Off geschaltet werden.
    /// V444.14 (Audit M-1/M-2): uebernimmt im All-Off-Pfad auch den einmaligen Post-Load-Clear; kein Complete mehr —
    /// Handle ans Dependency-System und nach m_JobHandle (am Zyklus-Anfang completed). m_Stats ist Pflicht-Feld
    /// (Init-Checker, Castle gegen Default-Writer), zaehlt bei m_CountMiss=false nichts.
    /// </summary>
    private void ClearAllRecallFlags()
    {
        var gH = GetComponentTypeHandle<Game.Vehicles.GarbageTruck>(false);
        var pH = GetComponentTypeHandle<Game.Vehicles.PostVan>(false);
        var mH = GetComponentTypeHandle<Game.Vehicles.MaintenanceVehicle>(false);
        var pPH = GetComponentTypeHandle<Game.Vehicles.PoliceCar>(false);
        var stats = m_RecallStatsAcc.AsParallelWriter();
        var handles = new Unity.Collections.NativeList<Unity.Jobs.JobHandle>(4, Unity.Collections.Allocator.Temp);
        if (!m_GarbageVehicleQuery.IsEmptyIgnoreFilter)
            handles.Add(new RecallGarbageJob { m_Type = gH, m_Blocked = false, m_CountMiss = false, m_Stats = stats }
                .ScheduleParallel(m_GarbageVehicleQuery, Dependency));
        if (!m_PostVehicleQuery.IsEmptyIgnoreFilter)
            handles.Add(new RecallPostJob { m_Type = pH, m_Blocked = false, m_CountMiss = false, m_Stats = stats }
                .ScheduleParallel(m_PostVehicleQuery, Dependency));
        if (!m_MaintenanceVehicleQuery.IsEmptyIgnoreFilter)
            handles.Add(new RecallMaintenanceJob { m_Type = mH, m_Blocked = false, m_CountMiss = false, m_Stats = stats }
                .ScheduleParallel(m_MaintenanceVehicleQuery, Dependency));
        if (!m_PoliceVehicleQuery.IsEmptyIgnoreFilter)
            handles.Add(new RecallPoliceJob { m_Type = pPH, m_Blocked = false, m_CountMiss = false, m_Stats = stats }
                .ScheduleParallel(m_PoliceVehicleQuery, Dependency));
        if (handles.Length > 0)
        {
            var combined = Unity.Jobs.JobHandle.CombineDependencies(handles.AsArray());
            Dependency = combined;
            m_JobHandle = combined;   // der vorige m_JobHandle ist am Zyklus-Anfang completed
        }
        handles.Dispose();
    }

    /// <summary>
    /// V444.2: Stellt sicher, dass die Manager-Entity existiert.
    /// Aufgerufen aus OnUpdate (Sim-Phase) und aus GetConfig/SetConfig/GetManagerEntity (UI-Phase).
    /// V444.14 (Audit N-11): allowCreate=false fuer UI-LESEpfade — sie duerfen die Entity nur finden. Erstellt wird
    /// in OnUpdate und in den UI-SCHREIBpfaden (SetConfig, Buffer-Slider; ein Klick vor dem ersten Sim-Tick —
    /// Pause-Start ist CS2-Standard beim Laden — darf nicht verloren gehen). Schliesst das Zombie-Fenster zwischen
    /// OnGamePreload (m_ManagerEntity = Null) und Deserialisierungsende: ein Lesepfad dort erzeugt keine zweite
    /// Entity mehr, die der Zombie-Cleanup spaeter gegen die deserialisierte ausspielen muesste.
    /// </summary>
    private void EnsureManagerEntity(bool allowCreate)
    {
        if (m_ManagerEntity == Entity.Null || !EntityManager.Exists(m_ManagerEntity))
        {
            CreateOrFindManagerEntity(allowCreate);
        }
    }

    /// <summary>
    /// V444.2: Findet die deserialisierte Manager-Entity oder erstellt eine neue (V444.14: nur bei allowCreate).
    /// Pattern: SyncGroupSystem.CreateOrFindManagerEntity (SyncGroup.cs / SyncGroupSystem.cs:3950+).
    /// Zombie-Handling: bei >1 Entity den ersten behalten, Rest zerstoeren (defensiv fuer
    /// hypothetische Alt-Saves — Feature ist brandneu, aber die Mauer ist echt).
    /// </summary>
    private void CreateOrFindManagerEntity(bool allowCreate)
    {
        // V444.2: Cached Query — V446.0: in OnCreate erzeugt (s. dort), kein Lazy-Init mehr.
        if (!m_TrafficRulesConfigQuery.IsEmpty)
        {
            NativeArray<Entity> entities = default;
            try
            {
                entities = m_TrafficRulesConfigQuery.ToEntityArray(Allocator.Temp);
                if (entities.Length > 0)
                {
                    m_ManagerEntity = entities[0];

                    // V444.2: Zombie-Cleanup (SyncGroupSystem V442.96-Muster).
                    // Sollte bei einem brandneuen Feature nie auftreten, aber defensiv.
                    if (entities.Length > 1)
                    {
                        int destroyed = 0;
                        for (int i = 1; i < entities.Length; i++)
                        {
                            EntityManager.DestroyEntity(entities[i]);
                            destroyed++;
                        }
                        Mod.LogWarn($"[ServiceTimeWindow] V444.2: {entities.Length} manager entities found — kept Index={m_ManagerEntity.Index}, destroyed {destroyed} zombie(s)");
                    }

                    Mod.LogInfo($"[ServiceTimeWindow] V444.2: Found existing manager entity Index={m_ManagerEntity.Index}");

                    // V444.6: TrafficDensityProfile nachruesten auf alten Entities (Schema-Migration).
                    // Alte Saves haben TrafficRulesConfig, aber KEIN TrafficDensityProfile.
                    // AddComponentData = einmaliger Chunk-Move, kein Hot Path. Decomp-belegt sicher.
                    if (!EntityManager.HasComponent<TrafficDensityProfile>(m_ManagerEntity))
                    {
                        EntityManager.AddComponentData(m_ManagerEntity, TrafficDensityProfile.CreateDefault());
                        Mod.LogInfo("[ServiceTimeWindow] V444.6: Added TrafficDensityProfile to existing manager entity (schema migration)");
                    }
                }
            }
            finally
            {
                if (entities.IsCreated)
                    entities.Dispose();
            }
            return;
        }

        // V444.14 (Audit N-11): Lesepfade erstellen nicht — m_ManagerEntity bleibt Null, Aufrufer liefern Defaults.
        if (!allowCreate)
            return;

        // V444.2: Keine Entity gefunden — neue erstellen mit Defaults.
        // TrafficRulesConfig (IComponentData) + TrafficRulesMarker (IBufferElementData)
        // = stabiler Archetyp (V418.91-Muster: Entity mit NUR IComponentData crasht Serializer).
        m_ManagerEntity = EntityManager.CreateEntity();
        EntityManager.AddComponentData(m_ManagerEntity, TrafficRulesConfig.CreateDefault());
        EntityManager.AddComponentData(m_ManagerEntity, TrafficDensityProfile.CreateDefault());
        EntityManager.AddBuffer<TrafficRulesMarker>(m_ManagerEntity);

        Mod.LogInfo("[ServiceTimeWindow] V444.6: Created NEW manager entity with TrafficRulesConfig + TrafficDensityProfile");
    }

    /// <summary>
    /// V444.2: Liest die aktuelle TrafficRulesConfig von der Manager-Entity.
    /// Aufgerufen aus UISystem.SimSettingsBindings (GetSimSettingsStateJson).
    /// Thread-sicher: UI-Tick laeuft NACH Sim, keine laufenden Jobs auf TrafficRulesConfig.
    /// </summary>
    // V444.6: Accessor fuer UISystem (JSON-Serialisierung + Buffer-Slider).
    // V444.14 (Audit N-11): allowCreate — Lesepfad (JSON-State) false, Schreibpfad (Buffer-Slider) true.
    // Liefert Entity.Null, wenn nichts gefunden und nicht erstellt wurde — Aufrufer MUESSEN guarden.
    internal Entity GetManagerEntity(bool allowCreate)
    {
        EnsureManagerEntity(allowCreate);
        return m_ManagerEntity;
    }

    internal TrafficRulesConfig GetConfig()
    {
        EnsureManagerEntity(allowCreate: false);   // V444.14 N-11: Lesepfad — nur finden, Default wenn keine Entity
        if (m_ManagerEntity == Entity.Null)
            return TrafficRulesConfig.CreateDefault();
        return EntityManager.GetComponentData<TrafficRulesConfig>(m_ManagerEntity);
    }

    /// <summary>
    /// V444.2: Schreibt die TrafficRulesConfig auf die Manager-Entity.
    /// Aufgerufen aus UISystem.SimSettingsBindings (CallSetServiceTimeWindow).
    /// User-Klick-Pfad, kein Hot Path — EntityManager-Zugriff akzeptabel.
    /// V444.14 N-11: Schreibpfad darf erstellen (Klick vor dem ersten Sim-Tick geht sonst verloren).
    /// </summary>
    internal void SetConfig(TrafficRulesConfig config)
    {
        EnsureManagerEntity(allowCreate: true);
        if (m_ManagerEntity == Entity.Null) return;
        EntityManager.SetComponentData(m_ManagerEntity, config);
    }

    // ═══════════════════════════════════════════════════════════════
    // JOB: BlockServiceRequestJob
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V444.0: Setzt m_Cooldown=2 und loescht SkipCooldown auf allen ServiceRequests im Chunk.
    /// Dispatched/PathInformation-Entities sind per Query AUSGESCHLOSSEN (kein Chunk-Check noetig).
    ///
    /// Burst-kompiliert, ScheduleParallel — jeder Chunk ist unabhaengig, kein shared state.
    /// Einziger RW-Zugriff: ServiceRequest (8 Bytes pro Entity).
    /// </summary>
    [BurstCompile]
    private struct BlockServiceRequestJob : IJobChunk
    {
        public ComponentTypeHandle<ServiceRequest> m_ServiceRequestType;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<ServiceRequest> requests = chunk.GetNativeArray(ref m_ServiceRequestType);
            for (int i = 0; i < requests.Length; i++)
            {
                ServiceRequest req = requests[i];
                req.m_Cooldown = 2;
                req.m_Flags &= ~ServiceRequestFlags.SkipCooldown;
                requests[i] = req;
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // V444.9: RECALL-JOBS — Disabled-Flag auf fahrenden Fahrzeugen
    //
    // Setzt Disabled wenn blockiert (Vanilla-AI triggert ReturnToDepot im naechsten Frame).
    // Loescht Disabled wenn nicht blockiert (Fahrzeuge wieder einsatzbereit).
    // Ordering-Schutz: Wir laufen NACH Depot-AI → unser Disabled "gewinnt" (gilt im Frame des Facility-Ticks;
    // in den uebrigen 15 Zyklen je 256 Frames setzt unser Zyklus-Set es ohnehin neu).
    // Cooldown-Schutz: m_Cooldown=2 auf ServiceRequests blockiert neue Dispatches.
    // Returning-Vorrang: Z386 — einmal Returning, ist Disabled irrelevant.
    //
    // V444.14 (Audit M-1) — WANN der Job laeuft: NUR bei Sperre (Set jeden Zyklus), beim Uebergang gesperrt->frei
    // (einmaliger Clear) und einmalig nach Load. KEIN Dauer-Clear mehr: Vanilla nutzt Disabled SELBST als
    // Kapazitaets-Recall (GarbageFacilityAISystem.cs:405-437: num9 = GetVehicleCapacity(immediateEfficiency) —
    // Ueberzahl-Fahrzeuge bei Budget-/Effizienz-/Strom-Kuerzung werden per Disabled zurueckgerufen und wieder
    // freigegeben, sobald die Kapazitaet reicht; analog Post/Maintenance/Police). Der fruehere Clear alle 16 Frames
    // loeschte dieses Vanilla-Disabled, bevor die Fahrzeug-AI (16-Frame-Takt) es sah -> Budget-Rueckrufe im Mittel
    // um Faktor ~16 verzoegert = stille Vanilla-Balance-Aenderung. Der einmalige Uebergangs-/Load-Clear loescht
    // Vanillas Disabled mit; Vanilla setzt es im naechsten Facility-Tick (<= 256 Frames) wieder — akzeptiert.
    // Beweiszahl: m_CountMiss/m_Stats zaehlen im STATIONAEREN Sperrzustand die Fahrzeuge ohne Disabled vor dem Set
    // (recallMiss=x/y in der Diagnose-Zeile).
    // V459.6 Einordnung (Ingame 2026-10-14, 122 Stichproben): Muell/Post/Polizei durchgehend 0/N; bei Wartung
    // zeigen ~6 % der Stichproben M=N/N (7/122) — dann trug in EINER Stichprobe jedes gesperrte Fahrzeug kein
    // Disabled. Das Muster passt zu einem Batch-Clear im 256-Frame-Facility-Tick: genau EIN unserer 16 Recall-
    // Laeufe je Facility-Tick sieht den frisch gecleartten Zustand (1/16 = 6,25 %) [ANNAHME zur Ursache, nicht
    // am Decomp einzeln belegt]. Folge: hoechstens ein 16-Frame-Fenster je 256 Frames ohne Disabled — der naechste
    // Recall-Lauf setzt es wieder, es ist kein Dauerzustand. Neue Dispatches bleiben unabhaengig davon durch den
    // ServiceRequest-Cooldown und die Reihenfolge STW vor *DispatchSystem (Mod.cs, UpdateBefore) gesperrt.
    // Die fruehere Erwartung "deutlich unter 5 %" war zu knapp gegriffen.
    //
    // V454.0 Maintenance-Spezialfall: TryWork wird GESETZT, Working+ClearingDebris gecleart.
    // MVAIS Z.305 (TryWork|Working)!=TryWork → false → faellt durch zu Dispatching → Cooldown
    // blockiert → SelectNextDispatch false → ReturnToDepot (Z.331/915) raeumt TryWork.
    // Emergency-Polizei: Ignoriert Disabled (Decomp PoliceCarAISystem.cs:372) — Notfaelle
    // werden NIE unterbrochen, wie im UI-Text versprochen ("Emergencies are never affected").
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V444.14: Chunk-Teilsumme der Beweiszahl recallMiss — je Typ: Fahrzeuge im stationaeren Sperrzustand (Total)
    /// und davon OHNE Disabled vor dem Set (Miss = Vanilla-Clear im Facility-Tick + Nachlaeufer). EIN Struct fuer alle
    /// vier Typen: jeder Recall-Job schreibt nur sein Feldpaar, Accumulate addiert alle (die uebrigen sind 0).
    /// </summary>
    private struct RecallStats : IAccumulable<RecallStats>
    {
        public int m_GarbageTotal;
        public int m_GarbageMiss;
        public int m_PostTotal;
        public int m_PostMiss;
        public int m_MaintenanceTotal;
        public int m_MaintenanceMiss;
        public int m_PoliceTotal;
        public int m_PoliceMiss;

        public void Accumulate(RecallStats other)
        {
            m_GarbageTotal += other.m_GarbageTotal;
            m_GarbageMiss += other.m_GarbageMiss;
            m_PostTotal += other.m_PostTotal;
            m_PostMiss += other.m_PostMiss;
            m_MaintenanceTotal += other.m_MaintenanceTotal;
            m_MaintenanceMiss += other.m_MaintenanceMiss;
            m_PoliceTotal += other.m_PoliceTotal;
            m_PoliceMiss += other.m_PoliceMiss;
        }
    }

    [BurstCompile]
    private struct RecallGarbageJob : IJobChunk
    {
        public ComponentTypeHandle<Game.Vehicles.GarbageTruck> m_Type;
        public bool m_Blocked;
        public bool m_CountMiss;   // V444.14: nur im stationaeren Sperrzustand zaehlen (Schedule-Stelle entscheidet)
        public NativeAccumulator<RecallStats>.ParallelWriter m_Stats;
        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var arr = chunk.GetNativeArray(ref m_Type);
            RecallStats acc = default;
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (m_Blocked)
                {
                    if (m_CountMiss)
                    {
                        acc.m_GarbageTotal++;
                        if ((v.m_State & Game.Vehicles.GarbageTruckFlags.Disabled) == 0) acc.m_GarbageMiss++;
                    }
                    v.m_State |= Game.Vehicles.GarbageTruckFlags.Disabled;
                }
                else v.m_State &= ~Game.Vehicles.GarbageTruckFlags.Disabled;
                arr[i] = v;
            }
            if (m_CountMiss) m_Stats.Accumulate(acc);
        }
    }

    [BurstCompile]
    private struct RecallPostJob : IJobChunk
    {
        public ComponentTypeHandle<Game.Vehicles.PostVan> m_Type;
        public bool m_Blocked;
        public bool m_CountMiss;
        public NativeAccumulator<RecallStats>.ParallelWriter m_Stats;
        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var arr = chunk.GetNativeArray(ref m_Type);
            RecallStats acc = default;
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (m_Blocked)
                {
                    if (m_CountMiss)
                    {
                        acc.m_PostTotal++;
                        if ((v.m_State & Game.Vehicles.PostVanFlags.Disabled) == 0) acc.m_PostMiss++;
                    }
                    v.m_State |= Game.Vehicles.PostVanFlags.Disabled;
                }
                else v.m_State &= ~Game.Vehicles.PostVanFlags.Disabled;
                arr[i] = v;
            }
            if (m_CountMiss) m_Stats.Accumulate(acc);
        }
    }

    [BurstCompile]
    private struct RecallMaintenanceJob : IJobChunk
    {
        public ComponentTypeHandle<Game.Vehicles.MaintenanceVehicle> m_Type;
        public bool m_Blocked;
        public bool m_CountMiss;
        public NativeAccumulator<RecallStats>.ParallelWriter m_Stats;
        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var arr = chunk.GetNativeArray(ref m_Type);
            RecallStats acc = default;
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (m_Blocked)
                {
                    if (m_CountMiss)
                    {
                        acc.m_MaintenanceTotal++;
                        if ((v.m_State & Game.Vehicles.MaintenanceVehicleFlags.Disabled) == 0) acc.m_MaintenanceMiss++;
                    }
                    v.m_State |= Game.Vehicles.MaintenanceVehicleFlags.Disabled;
                    // V454.0 (Ingame-Befund 2026-10-14, Root Cause am Decomp): TryWork SETZEN, nicht clearen.
                    // Die V444.9-Logik clearete TryWork+Working+ClearingDebris — das fuehrte dazu, dass
                    // Vanilla's MaintenanceVehicleAISystem.Tick (Decomp Z.305) den Working-Block betrat
                    // ((TryWork|Working) != TryWork → 0 != 8 → true), der sofort TryMaintain rief und
                    // TryWork zuruecksetzte → return, BEVOR der Disabled-Check (Z.386-393) erreicht wurde.
                    // Endlosschleife: Recall cleart TryWork → MVAIS setzt TryWork → Recall cleart → ...
                    // Fix: TryWork SETZEN + Working/ClearingDebris clearen. Dann ist
                    // (TryWork|Working) != TryWork → 8 != 8 → false → faellt durch zum Dispatching-Block
                    // (Z.328). SelectNextDispatch findet keine Auftraege (unser Cooldown m_Cooldown=2 blockiert),
                    // gibt false zurueck (Z.906) → ReturnToDepot (Z.331/915) raeumt TryWork.
                    // Danach Z.386: Disabled=true, TryWork=false → ReturnToDepot.
                    // SELF-HEALING: wirkt sofort auf bestehende Saves (RecallJob laeuft jeden 16-Frame-Zyklus).
                    v.m_State |= Game.Vehicles.MaintenanceVehicleFlags.TryWork;
                    v.m_State &= ~(Game.Vehicles.MaintenanceVehicleFlags.Working
                                 | Game.Vehicles.MaintenanceVehicleFlags.ClearingDebris);
                }
                else
                {
                    v.m_State &= ~Game.Vehicles.MaintenanceVehicleFlags.Disabled;
                }
                arr[i] = v;
            }
            if (m_CountMiss) m_Stats.Accumulate(acc);
        }
    }

    [BurstCompile]
    private struct RecallPoliceJob : IJobChunk
    {
        public ComponentTypeHandle<Game.Vehicles.PoliceCar> m_Type;
        public bool m_Blocked;
        public bool m_CountMiss;
        public NativeAccumulator<RecallStats>.ParallelWriter m_Stats;
        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            var arr = chunk.GetNativeArray(ref m_Type);
            RecallStats acc = default;
            for (int i = 0; i < arr.Length; i++)
            {
                var v = arr[i];
                if (m_Blocked)
                {
                    if (m_CountMiss)
                    {
                        acc.m_PoliceTotal++;
                        if ((v.m_State & Game.Vehicles.PoliceCarFlags.Disabled) == 0) acc.m_PoliceMiss++;
                    }
                    v.m_State |= Game.Vehicles.PoliceCarFlags.Disabled;
                }
                else v.m_State &= ~Game.Vehicles.PoliceCarFlags.Disabled;
                arr[i] = v;
            }
            if (m_CountMiss) m_Stats.Accumulate(acc);
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // V444.13: MENGEN-MODELL (Post + Muell) — Summen-Structs + Jobs
    //
    // Laufen im Recall-Block. V444.14 (Audit M-2): OHNE Sync-Punkt — das Ergebnis wird im NAECHSTEN Zyklus gelesen,
    // nachdem m_JobHandle.Complete() am Zyklus-Anfang die Jobs garantiert abgeschlossen hat.
    // FleetCapacity-Jobs iterieren DIESELBE Query wie die Recall-Jobs, aber mit disjunkten Handles
    // (RO PrefabRef + RO Prefab-Lookup; PostVan/GarbageTruck werden nicht beruehrt) -> parallel ohne Konflikt.
    // PrefabRef steht nicht in der Vehicle-Query: GetNativeArray liefert fuer Chunks ohne den Typ ein leeres
    // Array (Entities ArchetypeChunk.GetNativeArray -> GetOptionalComponentData -> null -> Length 0), die
    // Schleife ueber prefabs.Length ist damit inhaerent sicher; Vanilla-Fahrzeuge tragen PrefabRef immer
    // (Archetyp: PrefabBase.GetArchetypeComponents; Decomp PostFacilityAISystem.cs:242 indiziert ohne TryGet).
    // WaitingVolume-Jobs iterieren die All-Request-Queries und sortieren chunk-weise:
    //   - Chunk traegt Dispatched (Archetyp-Eigenschaft, chunk.Has wie Decomp PostVanDispatchSystem.cs:103)
    //     -> Auftrag hat ein Fahrzeug -> nur Diagnose-Zaehler.
    //   - sonst wartend. PathInformation-Requests (Fahrzeug-Suche laeuft, 64 Frames je Versuch) zaehlen MIT —
    //     anders als die Waiting-Queries der Block-Jobs: die Menge aendert sich durch die Suche nicht, und die
    //     Zahl bleibt so immun gegen die Pathfinding-Zacke am Rush-Uebergang (Recherche 2026-10-04 §2 (D)).
    //   - Reversed (ServiceRequestFlags.Reversed = "Fahrzeug/Facility sucht Arbeit"; fuer Post-/Muell-Requests
    //     gesetzt NUR in PostVanAISystem.cs:555, PostFacilityAISystem.cs:793, GarbageTruckAISystem.cs:552,
    //     GarbageFacilityAISystem.cs:745 — die Gebaeude-/Briefkasten-Erzeuger setzen ServiceRequest nie)
    //     ist kein Auftrag und faellt raus (Priority dort 1 bzw. Fahrzeugzahl).
    // Burst: alle Felder blittable (Handles, Lookup, ParallelWriter mit [NativeSetThreadIndex]); TryGetComponent
    // und chunk.Has(ref) nutzt Vanilla selbst in Burst-Jobs (CountVehicleDataSystem.cs:95, PostVanDispatchSystem.cs:103).
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// V444.13: Chunk-Teilsumme der fahrenden Flotte (Prefab-Kapazitaet in Mengen-Einheiten).
    /// IAccumulable: NativeAccumulator fuehrt die Thread-Slots in GetResult() ueber Accumulate zusammen.
    /// </summary>
    private struct FleetCapacity : IAccumulable<FleetCapacity>
    {
        public int m_Vehicles;    // fahrende Fahrzeuge mit bekannter Prefab-Kapazitaet (> 0)
        public long m_Capacity;   // Summe der Prefab-Kapazitaeten (Mail- bzw. Garbage-Einheiten)

        public void Accumulate(FleetCapacity other)
        {
            m_Vehicles += other.m_Vehicles;
            m_Capacity += other.m_Capacity;
        }
    }

    /// <summary>
    /// V444.13: Chunk-Teilsumme wartender Service-Auftraege (Mengen-Modell).
    /// m_Volume als long: 65535 (ushort-Max) x 32k Requests wuerde int sprengen; Garbage-Priority ist int.
    /// </summary>
    private struct WaitingVolume : IAccumulable<WaitingVolume>
    {
        public int m_Count;        // echte wartende Auftraege (ohne Reversed, ohne Dispatched)
        public long m_Volume;      // Summe m_Priority = Mail- bzw. Garbage-Menge beim Erzeugen (Snapshot)
        public int m_Dispatched;   // Diagnose: echte Auftraege mit zugewiesenem Fahrzeug (Chunk traegt Dispatched)

        public void Accumulate(WaitingVolume other)
        {
            m_Count += other.m_Count;
            m_Volume += other.m_Volume;
            m_Dispatched += other.m_Dispatched;
        }
    }

    [BurstCompile]
    private struct PostFleetCapacityJob : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<PrefabRef> m_PrefabRefType;
        [ReadOnly] public ComponentLookup<PostVanData> m_PrefabPostVanData;   // Decomp PostFacilityAISystem.cs:243-246 (Flotten-Summe)
        public NativeAccumulator<FleetCapacity>.ParallelWriter m_Result;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<PrefabRef> prefabs = chunk.GetNativeArray(ref m_PrefabRefType);
            FleetCapacity acc = default;
            for (int i = 0; i < prefabs.Length; i++)
            {
                // TryGet + Kapazitaet > 0: Mauer gegen Fremd-Prefabs ohne/mit Null-Kapazitaet (wuerden das Mittel verfaelschen).
                if (m_PrefabPostVanData.TryGetComponent(prefabs[i].m_Prefab, out PostVanData data) && data.m_MailCapacity > 0)
                {
                    acc.m_Vehicles++;
                    acc.m_Capacity += data.m_MailCapacity;
                }
            }
            m_Result.Accumulate(acc);
        }
    }

    [BurstCompile]
    private struct GarbageFleetCapacityJob : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<PrefabRef> m_PrefabRefType;
        [ReadOnly] public ComponentLookup<GarbageTruckData> m_PrefabGarbageTruckData;   // Decomp GarbageTruckAISystem.cs:321 (Tour-Ende bei Kapazitaet)
        public NativeAccumulator<FleetCapacity>.ParallelWriter m_Result;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<PrefabRef> prefabs = chunk.GetNativeArray(ref m_PrefabRefType);
            FleetCapacity acc = default;
            for (int i = 0; i < prefabs.Length; i++)
            {
                if (m_PrefabGarbageTruckData.TryGetComponent(prefabs[i].m_Prefab, out GarbageTruckData data) && data.m_GarbageCapacity > 0)
                {
                    acc.m_Vehicles++;
                    acc.m_Capacity += data.m_GarbageCapacity;
                }
            }
            m_Result.Accumulate(acc);
        }
    }

    [BurstCompile]
    private struct PostWaitingVolumeJob : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<PostVanRequest> m_RequestType;
        [ReadOnly] public ComponentTypeHandle<ServiceRequest> m_ServiceRequestType;
        [ReadOnly] public ComponentTypeHandle<Dispatched> m_DispatchedType;   // nur fuer chunk.Has — Typ steht nicht in der Query
        public NativeAccumulator<WaitingVolume>.ParallelWriter m_Result;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<PostVanRequest> requests = chunk.GetNativeArray(ref m_RequestType);
            NativeArray<ServiceRequest> service = chunk.GetNativeArray(ref m_ServiceRequestType);
            bool dispatched = chunk.Has(ref m_DispatchedType);
            WaitingVolume acc = default;
            for (int i = 0; i < requests.Length; i++)
            {
                if ((service[i].m_Flags & ServiceRequestFlags.Reversed) != 0)
                    continue;
                if (dispatched)
                {
                    acc.m_Dispatched++;
                    continue;
                }
                acc.m_Count++;
                acc.m_Volume += requests[i].m_Priority;   // ushort -> long
            }
            m_Result.Accumulate(acc);
        }
    }

    [BurstCompile]
    private struct GarbageWaitingVolumeJob : IJobChunk
    {
        [ReadOnly] public ComponentTypeHandle<GarbageCollectionRequest> m_RequestType;
        [ReadOnly] public ComponentTypeHandle<ServiceRequest> m_ServiceRequestType;
        [ReadOnly] public ComponentTypeHandle<Dispatched> m_DispatchedType;
        public NativeAccumulator<WaitingVolume>.ParallelWriter m_Result;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<GarbageCollectionRequest> requests = chunk.GetNativeArray(ref m_RequestType);
            NativeArray<ServiceRequest> service = chunk.GetNativeArray(ref m_ServiceRequestType);
            bool dispatched = chunk.Has(ref m_DispatchedType);
            WaitingVolume acc = default;
            for (int i = 0; i < requests.Length; i++)
            {
                if ((service[i].m_Flags & ServiceRequestFlags.Reversed) != 0)
                    continue;
                if (dispatched)
                {
                    acc.m_Dispatched++;
                    continue;
                }
                acc.m_Count++;
                acc.m_Volume += requests[i].m_Priority;   // int -> long
            }
            m_Result.Accumulate(acc);
        }
    }
}
