using C2VM.TrafficToolEssentials.Components;
using Colossal.Collections;   // V445.0: NativeAccumulator<T> / IAccumulable<T> (Vanilla-Muster CountVehicleDataSystem, STW V444.13)
using Game;
using Game.Simulation;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow;

/// <summary>
/// V445.0/V445.1: Service-Fahrzeug-BEDARF — "Wie viele Fahrzeuge braucht die Stadt?" fuer die 7 Service-Kacheln im
/// IV-Tab der Verkehrsleitzentrale (transit-operations/index.tsx, Bedarfsleiste V444.20). Pro Typ EINE Zahl; das
/// Frontend zeigt seit V445.1 die DIFFERENZ zur Flotte (Bedarf - Flotte: "+12" fehlen / "-5" Reserve).
/// Herleitung: workspace/2026-10-09/Service_Bedarf_Architektur.md; V445.1-Umbau: V445_1_Fixes_Fable.md.
///
/// VANILLA HAT KEINE BEDARFSFORMEL [SICHER, Entwurf §1]: es gibt Flotten-Kapazitaet je Gebaeude, Auftraege
/// (ServiceRequests) und Dispatch-Matching — ob "genug" Fahrzeuge da sind, entscheidet CS2 nirgends. Die Zahl
/// hier entsteht deshalb aus MESSUNG im eigenen Betrieb (Daten-Hierarchie Stufe 4), nicht aus Prefab-Konstanten.
///
/// MESSGROESSEN je Zyklus (64 Frames), alle aus CS2-Daten:
///   F  = fahrende BODEN-Fahrzeuge des Typs (CalculateEntityCount, strukturell, kein Fence — STW-Muster V444.14 M-2).
///        V445.1 (O-2): OHNE Helikopter (Game.Vehicles.Helicopter) bei Rettung/Polizei/Feuer — die "Flotte" der
///        Kacheln (VehicleStatsSystem.UpdateFleetSizes) summiert NUR m_AmbulanceCapacity/m_PatrolCarCapacity/
///        m_FireEngineCapacity; Helikopter haben eigene Kapazitaetsfelder (HospitalAISystem.cs:242 u.a.). Das Delta
///        Bedarf - Flotte muss gleiche Grundmengen vergleichen.
///   D  = Auftraege MIT zugewiesenem Fahrzeug (Chunk traegt Dispatched), ohne Reversed
///   W  = Auftraege OHNE Fahrzeug (inkl. laufender Pfadsuche), ohne Reversed
///   S  = BEGONNENE EINSAETZE seit dem Vorzyklus (V445.1, O-1): Dispatched-Request, der im Vorzyklus NICHT Dispatched
///        war — Entity-Set-Diff (NativeParallelHashSet<Entity>, prev/cur, Swap je Zyklus). Vollstaendig, weil
///        ServiceRequestSystem.cs:113-123 Dispatched auch fuer Reversed-Zuweisungen setzt (Entwurf §1.1 Nr. 5).
///   dt = Spielstunden seit dem Vorzyklus (TimeSystem.normalizedTime * 24, Mitternachts-Wrap)
/// D/W/S kommen aus zwei kleinen Burst-Jobs (RequestCountJob x6, HealthcareCountJob): Reversed ist ein FLAG auf
/// ServiceRequest (kein Komponententyp) und Ambulance/Hearse teilen sich EINE Komponente (HealthcareRequest.m_Type)
/// — beides ist per Query nicht trennbar. EIN Set-Paar fuer alle 7 Typen (Entities sind global eindeutig); die Jobs
/// sind deshalb SEQUENZIELL verkettet (gemeinsamer ParallelWriter, Dependency-sauber; jeder Job ist intern parallel).
///
/// MODELL V445.1:
///   Stunden-Ring (24 Slots, Index = Spielstunde) je Lane: Fahrzeugstunden VH = Σ F·dt, Auftragsstunden DH = Σ D·dt,
///   Starts S, Peak. Fenster = laufende Stunde + lueckenlos valide Slots rueckwaerts (max. 24 h).
///   PEAK  (Rettung/Feuer/Bestattung):  N = OBERER MEDIAN ueber die AKTIVEN Stunden-Slots (Peak > 0) der 10-min-Mittel
///         von (F + W). V445.1 (O-6): Median statt Maximum — ein einzelner Grossbrand/Massenunfall verreisst die Zahl
///         nicht mehr (Hintergrundrauschen der Stadt). NUR aktive Stunden: ein Notdienst mit 3 Einsatz-Stunden je Tag
///         haette sonst Median 0 ("du brauchst keine Feuerwehr") — der Median ueber die aktiven Stunden sagt "WENN
///         etwas passiert, wie gross ist es typisch". Oberer Median (bei gerader Anzahl der hoehere Wert) = konservativ
///         fuer einen Notdienst. Laufende Stunde inkl. laufendem Sub-Slot (O-3: kein 10-min-Verzug mehr).
///         F statt D: Rueckfahrer sind fuer Minuten nicht verfuegbar, bei Grossbraenden arbeiten mehrere Fahrzeuge an
///         EINEM Request (Entwurf §2.3). Diagnose loggt pk (Median) UND pkMax nebeneinander (Beweiszahl fuer den Entscheid).
///   FLOW  (Muell/Post/Wartung/Streife): N = ceil( F24 · 24 / T_free  +  EMA( W · W_eff / T_free ) )
///         F24    = VH / H            mittlere aktive Flotte im Fenster
///         T_free = 24 - Sperrstunden  (Rush-Sperre des STW, §3 — bitgleich BlockedMinutesPerDay/Manual-Fenster)
///         W_eff  = VH / S            GEMESSENE Fahrzeugstunden je begonnenem Einsatz (V445.1, O-1 — ersetzt den
///                                    Momentan-Quotienten u = DH/VH aus V445.0, der fuer Tour-Dienste mit vielen Stopps je
///                                    Fahrt den Stau-Term 3-10x ueberschaetzte: er setzte "1 Auftrag = 1 Fahrzeugstunde")
///         Term 1 = Flotte, die das Tagespensum in den freien Stunden schafft (Little's Law VH/T_free).
///         Term 2 = Stau-Abbau: wartende Auftraege x gemessene Einsatzzeit / freie Stunden — EMA-geglaettet (O-6):
///                  tau = STAU_EMA_TAU_HOURS Spielstunden, speed-invariant; eine Zacke (Minuten) < 10 %, ein Rush-Stau
///                  (3-5 h) > 78 %, Dauerstau 100 %. Ein einzelner Stau-Spike verreisst die Zahl nicht.
///         Fallback S = 0 bei W > 0 (im ganzen Fenster kein Einsatz begonnen = keine Flotte): "1 offener Auftrag = 1
///         Fahrzeug" [ANNAHME Stufe 5], needMeasured-Bit 0. Mit Flotte gibt es nach 1 h immer Starts.
///         Bewusste Vereinfachung gegenueber Entwurf §2.2: Term 1 nutzt VH direkt statt A24·W_eff (A = S + ΔW) — die
///         Schlangen-Dynamik steckt im EMA-Stau-Term; keine WaitAtStart-Persistenz noetig.
///   POLIZEI = max( FLOW(Streife gesperrt + Notfall nie gesperrt, Fahrzeugstunden anteilig, W_eff gemeinsam), PEAK(D_e + W_e) ).
///
/// JOB-REGIME (STW V444.14 M-2): KEIN Main-Thread-Sync. Ergebnisse werden im NAECHSTEN Zyklus gelesen (64 Frames
/// Latenz, UI pusht alle 300 Frames); m_JobHandle.Complete() am Zyklus-Anfang ist dann ein No-Op (Kennzahl own=).
/// NativeAccumulator hat KEINEN Safety-Handle — Clear/GetResult NUR zwischen Complete und Schedule (Bugklasse E1-1);
/// die Sets werden ebenso nur dort geswappt/geleert/dimensioniert.
/// WARMUP nach Reset (Entwurf A-12): das erste Set-Diff nach leerem Prev-Set zaehlt JEDEN bestehenden Dispatched als
/// Start — dieser eine Zyklus wird verworfen (m_DiscardStarts). W/D sind in demselben Zyklus bereits echt.
/// ZEITBASIS: Spielstunden — speed-invariant; PAUSE = kein OnUpdate = kein Sample.
/// PERSISTENZ (V445.1, O-4): Ring + Stau-EMA liegen in ServiceDemandData auf der STW-Manager-Entity — geladen im
/// ersten Lauf nach Load (Bedarfszahlen nach 64 Frames statt nach einer Spielstunde), geschrieben je Stundenwechsel
/// (STW-Sparkline-Muster). Bestands-Saves ohne Komponente starten wie V445.0 mit leerem Ring.
/// </summary>
[UpdateInGroup(typeof(SimulationSystemGroup))]
public partial class ServiceDemandSystem : GameSystemBase
{
    public const int SERVICE_COUNT = 7;
    // Index-Reihenfolge = Kachel-Reihenfolge im IV-Tab (transit-operations/index.tsx Bedarfsleiste) = Bit-Reihenfolge needMeasured.
    public const int SVC_AMBULANCE = 0, SVC_POLICE = 1, SVC_FIRE = 2, SVC_GARBAGE = 3,
                     SVC_MAINTENANCE = 4, SVC_POST = 5, SVC_HEARSE = 6;
    // Ring-Lane 7: Polizei-NOTFALL getrennt (nie gesperrt; Peak = D_e + W_e). Lanes 0-6 = Services.
    private const int LANE_POLICE_EMERGENCY = 7;
    private const int LANE_COUNT = 8;

    private const int RING_HOURS = 24;
    // 10-Minuten-Mittel fuer den Peak (6 Sub-Slots je Stunde): eine Sekunden-Zacke (Pathfinding am Sperruebergang)
    // faellt aus dem Max heraus, ein Minuten-Peak bleibt. Bewusst EIGENE Konstante (STW.SUB_SAMPLES_PER_HOUR hat
    // dieselbe Zahl, aber eine andere Aufgabe — eine STW-Aenderung soll den Peak nicht mitziehen).
    private const int PEAK_SUB_SLOTS_PER_HOUR = 6;
    private const float MIN_WINDOW_HOURS = 1f;   // vorher keine Zahl (-1 = "—" im Panel)
    private const int NEED_CAP = 9999;           // Castle: T_free -> 1 h / absurde Stau-Werte
    private const uint UPDATE_INTERVAL = 64u;
    private const uint LOG_WINDOW_FRAMES = 1024u; // Diagnose-Zeile alle 16 Zyklen (nur Debug-Logging)
    // V445.1 (O-6): Zeitkonstante der Stau-EMA in SPIELSTUNDEN. [ANNAHME Stufe 3, Rechnung:] alpha je Zyklus =
    // 1 - exp(-dt/tau); Reaktion auf einen Dauerstau nach 1 h = 39 %, 3 h = 78 %, 5 h = 92 %; eine Zacke von 2 Zyklen
    // (~1 Spielminute) bleibt < 1 %. Rush-Staus dauern 3-5 h (Sperre + Abbau) und werden damit sichtbar, Zacken nicht.
    private const float STAU_EMA_TAU_HOURS = 2f;
    // V445.1 (O-1): Set-Kapazitaet = Dispatched-Zahl beim Schedule + Reserve fuer Dispatches, die zwischen Zaehlung und
    // Job-Lauf (wenige Frames) hinzukommen. ParallelWriter.Add kann nicht wachsen — Castle: Verdopplung bei Bedarf,
    // Ueberlaeufe werden gezaehlt (Kennzahl ovf=; Erwartung 0).
    private const int SET_CAPACITY_RESERVE = 64;
    // V445.1: Defensiver Deckel fuer W_eff = VH / S. Im Normalbetrieb liegt W_eff bei 0.05-0.8 (viele Starts/h);
    // der Clamp greift nur beim theoretischen Grenzfall S = 1 bei hohem VH (z.B. nach langer Nacht ohne neue
    // Auftraege) und verhindert, dass der Stau-Term den Bedarf um Tausende verreisst.
    private const float MAX_WEFF = 2f;

    // ─── Ergebnisse (gelesen von UISystem.TransitOperationsBindings.GetVehicleStatsJson — UI-Phase laeuft NACH Sim,
    //     atomare ints, kein Threading-Problem; gleiches Regime wie die STW-Dashboard-Felder) ───
    internal readonly int[] m_Need = new int[SERVICE_COUNT];   // -1 = keine Daten
    internal int m_NeedMeasured;                                // Bit i = Modell gemessen (V445.1: alle, ausser FLOW-Fallback S=0 bei W>0)

    // ─── Stunden-Ring (managed, nur Main-Thread) ───
    private struct HourSlot
    {
        public float m_VehicleHours;     // Σ F * dt
        public float m_DispatchedHours;  // Σ D * dt
        public float m_Hours;            // Σ dt (≈ 1.0; erste Stunde nach Load kuerzer)
        public int m_Peak;               // max der Sub-Slot-Mittel von (F + W) bzw. (D_e + W_e)
        public int m_Starts;             // V445.1: begonnene Einsaetze in der Stunde (Set-Diff)
        public bool m_Valid;
    }
    private readonly HourSlot[,] m_Ring = new HourSlot[LANE_COUNT, RING_HOURS];
    private readonly HourSlot[] m_Cur = new HourSlot[LANE_COUNT];    // laufende Stunde
    private readonly long[] m_SubAccum = new long[LANE_COUNT];       // Σ Peak-Sample im laufenden Sub-Slot
    private int m_SubCount;                                          // Samples im laufenden Sub-Slot
    private int m_LastSubSlot = -1;
    private int m_PrevHour = -1;                                     // -1 = Stunde noch nicht begonnen
    private float m_LastHours = -1f;                                 // -1 = keine Zeitbasis (erster Lauf -> dt = 0)

    // ─── Letzte Messwerte (vom VORIGEN Zyklus, s. Job-Regime); Index = Lane ───
    private readonly int[] m_WaitNow = new int[LANE_COUNT];
    private readonly int[] m_DispNow = new int[LANE_COUNT];
    private readonly int[] m_VehNow = new int[LANE_COUNT];
    private readonly int[] m_StartsNow = new int[LANE_COUNT];        // V445.1
    private int m_SetOverflowNow;                                    // V445.1: Set-Adds, die an der Kapazitaet scheiterten (Erwartung 0)

    // ─── Fenster-Summen je Lane (von ComputeNeeds befuellt, von der Diagnose gelesen — kein Alloc je Log) ───
    private readonly float[] m_WinVH = new float[LANE_COUNT];
    private readonly float[] m_WinDH = new float[LANE_COUNT];
    private readonly float[] m_WinHours = new float[LANE_COUNT];
    private readonly int[] m_WinStarts = new int[LANE_COUNT];        // V445.1
    private readonly int[] m_WinPeak = new int[LANE_COUNT];          // V445.1: oberer Median der aktiven Stunden-Peaks (inkl. live)
    private readonly int[] m_WinPeakMax = new int[LANE_COUNT];       // V445.1: Maximum (nur Diagnose — Vergleich zum Median)
    private readonly int[] m_PeakSort = new int[RING_HOURS];         // V445.1: Sortierpuffer fuer den Median (kein Alloc je Lauf)
    // V445.1 (O-6): Stau-EMA je Service (Spielzeit-Zeitkonstante, s. STAU_EMA_TAU_HOURS). Startet bei 0 und kriecht
    // ueber ~2h (tau) zum Steady-State hoch — bewusst NICHT auf den ersten Messwert initialisiert, weil der erste
    // Zyklus nach einem Bestands-Load einen Load-Spike einfaengt (V445.1b). Persistiert in ServiceDemandData.
    private readonly float[] m_StauEma = new float[SERVICE_COUNT];
    private bool m_StauEmaInit;
    private readonly float[] m_DiagTFree = new float[SERVICE_COUNT];
    private readonly float[] m_DiagWeff = new float[SERVICE_COUNT];
    private readonly float[] m_DiagBase = new float[SERVICE_COUNT];
    private readonly float[] m_DiagStauRaw = new float[SERVICE_COUNT];

    // ─── ECS ───
    private SimulationSystem m_SimulationSystem;
    private TimeSystem m_TimeSystem;
    private ServiceTimeWindowSystem m_Stw;

    // Request-Queries: ALLE Requests des Typs (RO; Dispatched chunk-weise per chunk.Has, Reversed per Flag im Job —
    // Vanilla-Muster PostVanDispatchSystem.cs:103, STW m_*RequestQueryAll V444.13).
    private EntityQuery m_HealthcareRequestQuery;   // Ambulance + Hearse (Type-Split im Job)
    private EntityQuery m_PatrolRequestQuery;
    private EntityQuery m_EmergencyRequestQuery;
    private EntityQuery m_FireRequestQuery;
    private EntityQuery m_GarbageRequestQuery;
    private EntityQuery m_MaintenanceRequestQuery;
    private EntityQuery m_PostRequestQuery;
    // V445.1: ALLE Dispatched-ServiceRequests (strukturelle Zaehlung) — nur fuer die Set-Kapazitaet (Obergrenze).
    private EntityQuery m_DispatchedCountQuery;
    // Fahrzeug-Queries (fahrend): All Fahrzeug-Komponente, None Deleted/Temp/ParkedCar (STW-Recall-Muster);
    // Rettung/Polizei/Feuer zusaetzlich None Helicopter (V445.1 O-2, s. Kopfkommentar).
    private readonly EntityQuery[] m_VehicleQuery = new EntityQuery[SERVICE_COUNT];

    // ─── Summen-Container (Persistent in OnCreate; Clear VOR Schedule, GetResult NACH Complete; Dispose in OnDestroy) ───
    private NativeAccumulator<HealthcareCount> m_HealthcareAcc;
    private NativeAccumulator<RequestCount> m_PatrolAcc;
    private NativeAccumulator<RequestCount> m_EmergencyAcc;
    private NativeAccumulator<RequestCount> m_FireAcc;
    private NativeAccumulator<RequestCount> m_GarbageAcc;
    private NativeAccumulator<RequestCount> m_MaintenanceAcc;
    private NativeAccumulator<RequestCount> m_PostAcc;
    // V445.1 (O-1): Dispatched-Entity-Sets. m_PrevDispatched = Stand des vorigen Zyklus (RO im Job, Contains),
    // m_CurDispatched = wird im Job befuellt (ParallelWriter). Swap/Clear/Capacity NUR nach Complete (ScheduleJobs).
    private NativeParallelHashSet<Entity> m_PrevDispatched;
    private NativeParallelHashSet<Entity> m_CurDispatched;

    // Handle ALLER eigenen Jobs seit dem letzten Zyklus-Anfang (STW V444.14-Muster).
    private Unity.Jobs.JobHandle m_JobHandle;
    // Nach Load: Ring + Container im ERSTEN Lauf leeren (NACH Complete — ein Job des alten Spielstands koennte laufen).
    private bool m_ResetPending = true;
    // V445.1: Erstes Set-Diff nach einem Reset verwerfen (Initialfuellung des leeren Prev-Sets, s. Kopfkommentar WARMUP).
    private bool m_DiscardStarts;
    // Castle (STW V444.14 CYCLE-GUARD): nie zweimal im selben 64er-Zyklus arbeiten — ein Mehrfachlauf je Frame wuerde
    // Peak-Samples doppelt zaehlen und die Container zweimal leeren/schedulen. Sentinel uint.MaxValue (frameIndex >> 6
    // ist hoechstens 2^26 - 1, erreicht ihn nie); Reset in OnGamePreload (frameIndex springt beim Laden zurueck).
    private uint m_LastCycle = uint.MaxValue;

    private readonly System.Text.StringBuilder m_LogBuilder = new System.Text.StringBuilder(1536);
    private static bool IsDebugLogging => Mod.IsDebugLoggingEnabled;

    // 4 Dispatch-Zyklen; 2er-Potenz (Checkliste 3). frameIndex ist in jedem Lauf ein Vielfaches von 64.
    public override int GetUpdateInterval(SystemUpdatePhase phase) => (int)UPDATE_INTERVAL;

    protected override void OnCreate()
    {
        base.OnCreate();
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();
        m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();
        m_Stw = World.GetOrCreateSystemManaged<ServiceTimeWindowSystem>();

        m_HealthcareRequestQuery = GetEntityQuery(ComponentType.ReadOnly<HealthcareRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_PatrolRequestQuery = GetEntityQuery(ComponentType.ReadOnly<PolicePatrolRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_EmergencyRequestQuery = GetEntityQuery(ComponentType.ReadOnly<PoliceEmergencyRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_FireRequestQuery = GetEntityQuery(ComponentType.ReadOnly<FireRescueRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_GarbageRequestQuery = GetEntityQuery(ComponentType.ReadOnly<GarbageCollectionRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_MaintenanceRequestQuery = GetEntityQuery(ComponentType.ReadOnly<MaintenanceRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_PostRequestQuery = GetEntityQuery(ComponentType.ReadOnly<PostVanRequest>(), ComponentType.ReadOnly<ServiceRequest>());
        m_DispatchedCountQuery = GetEntityQuery(ComponentType.ReadOnly<ServiceRequest>(), ComponentType.ReadOnly<Dispatched>());

        var none = new ComponentType[] {
            ComponentType.ReadOnly<Game.Common.Deleted>(),
            ComponentType.ReadOnly<Game.Tools.Temp>(),
            ComponentType.ReadOnly<Game.Vehicles.ParkedCar>()
        };
        // V445.1 (O-2): Boden-Fahrzeuge der Typen mit Helikopter-Variante (Decomp HospitalAISystem.cs:259,
        // PoliceStationAISystem.cs:213, FireStationAISystem.cs:194: dieselbe Fahrzeug-Komponente + Helicopter-Tag).
        var noneGround = new ComponentType[] {
            ComponentType.ReadOnly<Game.Common.Deleted>(),
            ComponentType.ReadOnly<Game.Tools.Temp>(),
            ComponentType.ReadOnly<Game.Vehicles.ParkedCar>(),
            ComponentType.ReadOnly<Game.Vehicles.Helicopter>()
        };
        m_VehicleQuery[SVC_AMBULANCE]   = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.Ambulance>() }, None = noneGround });
        m_VehicleQuery[SVC_POLICE]      = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.PoliceCar>() }, None = noneGround });
        m_VehicleQuery[SVC_FIRE]        = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.FireEngine>() }, None = noneGround });
        m_VehicleQuery[SVC_GARBAGE]     = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.GarbageTruck>() }, None = none });
        m_VehicleQuery[SVC_MAINTENANCE] = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.MaintenanceVehicle>() }, None = none });
        m_VehicleQuery[SVC_POST]        = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.PostVan>() }, None = none });
        m_VehicleQuery[SVC_HEARSE]      = GetEntityQuery(new EntityQueryDesc { All = new[] { ComponentType.ReadOnly<Game.Vehicles.Hearse>() }, None = none });

        m_HealthcareAcc = new NativeAccumulator<HealthcareCount>(Allocator.Persistent);
        m_PatrolAcc = new NativeAccumulator<RequestCount>(Allocator.Persistent);
        m_EmergencyAcc = new NativeAccumulator<RequestCount>(Allocator.Persistent);
        m_FireAcc = new NativeAccumulator<RequestCount>(Allocator.Persistent);
        m_GarbageAcc = new NativeAccumulator<RequestCount>(Allocator.Persistent);
        m_MaintenanceAcc = new NativeAccumulator<RequestCount>(Allocator.Persistent);
        m_PostAcc = new NativeAccumulator<RequestCount>(Allocator.Persistent);
        // Vanilla-Muster ResourceAvailabilitySystem.cs:1212 (Konstruktor capacity + Allocator; AsParallelWriter im Job).
        m_PrevDispatched = new NativeParallelHashSet<Entity>(256, Allocator.Persistent);
        m_CurDispatched = new NativeParallelHashSet<Entity>(256, Allocator.Persistent);

        for (int i = 0; i < SERVICE_COUNT; i++) m_Need[i] = -1;
    }

    // Complete VOR Dispose (Bugklasse E1-1); IsCreated-Guard = Castle gegen OnDestroy ohne vollstaendiges OnCreate.
    protected override void OnDestroy()
    {
        m_JobHandle.Complete();
        if (m_HealthcareAcc.IsCreated) m_HealthcareAcc.Dispose();
        if (m_PatrolAcc.IsCreated) m_PatrolAcc.Dispose();
        if (m_EmergencyAcc.IsCreated) m_EmergencyAcc.Dispose();
        if (m_FireAcc.IsCreated) m_FireAcc.Dispose();
        if (m_GarbageAcc.IsCreated) m_GarbageAcc.Dispose();
        if (m_MaintenanceAcc.IsCreated) m_MaintenanceAcc.Dispose();
        if (m_PostAcc.IsCreated) m_PostAcc.Dispose();
        if (m_PrevDispatched.IsCreated) m_PrevDispatched.Dispose();
        if (m_CurDispatched.IsCreated) m_CurDispatched.Dispose();
        base.OnDestroy();
    }

    // Reset nur VORMERKEN — ein Job des alten Spielstands koennte noch laufen (Container ohne Safety-Handle).
    // m_Need sofort auf -1: das Panel darf nach dem Laden nicht den Bedarf des alten Saves zeigen.
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        if (purpose == Colossal.Serialization.Entities.Purpose.LoadGame ||
            purpose == Colossal.Serialization.Entities.Purpose.NewGame)
        {
            m_ResetPending = true;
            m_LastCycle = uint.MaxValue;
            for (int i = 0; i < SERVICE_COUNT; i++) m_Need[i] = -1;
            m_NeedMeasured = 0;
        }
    }

    protected override void OnUpdate()
    {
        uint frame = m_SimulationSystem.frameIndex;
        uint cycle = frame >> 6;                                  // 64 = 2^6 (UPDATE_INTERVAL)
        if (cycle == m_LastCycle) return;                         // Cycle-Guard (s. Felddoku)
        m_LastCycle = cycle;
        long t0 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        m_JobHandle.Complete();                                   // nach 64 Frames ein No-Op (Kennzahl own=)
        long t1 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        if (m_ResetPending)
        {
            // Erster Lauf nach Load/NewGame: Ring + Sets + Container leeren (NACH Complete), persistierten Ring laden
            // (V445.1), erste Zaehlung anstossen — ihr Ergebnis liegt im naechsten Zyklus vor (Starts dort verworfen,
            // s. WARMUP). Keine Zeitbasis setzen: der naechste Lauf startet mit dt = 0 und rechnet mit dem Ring sofort.
            ResetAll();
            LoadFromEntity();
            m_ResetPending = false;
            m_DiscardStarts = true;
            ScheduleJobs();
            return;
        }

        // (1) Ergebnisse des VORIGEN Zyklus einsammeln (Container danach frei fuer den naechsten Schedule)
        HealthcareCount hc = m_HealthcareAcc.GetResult();
        RequestCount pp = m_PatrolAcc.GetResult();
        RequestCount pe = m_EmergencyAcc.GetResult();
        RequestCount fi = m_FireAcc.GetResult();
        RequestCount ga = m_GarbageAcc.GetResult();
        RequestCount ma = m_MaintenanceAcc.GetResult();
        RequestCount po = m_PostAcc.GetResult();
        TakeResult(SVC_AMBULANCE, hc.m_Ambulance);
        TakeResult(SVC_HEARSE, hc.m_Hearse);
        TakeResult(SVC_POLICE, pp);                               // Streife
        TakeResult(LANE_POLICE_EMERGENCY, pe);
        TakeResult(SVC_FIRE, fi);
        TakeResult(SVC_GARBAGE, ga);
        TakeResult(SVC_MAINTENANCE, ma);
        TakeResult(SVC_POST, po);
        m_SetOverflowNow = hc.m_Ambulance.m_SetOverflow + hc.m_Hearse.m_SetOverflow + pp.m_SetOverflow + pe.m_SetOverflow
                         + fi.m_SetOverflow + ga.m_SetOverflow + ma.m_SetOverflow + po.m_SetOverflow;
        if (m_DiscardStarts)
        {
            // WARMUP: Prev-Set war leer -> jeder bestehende Dispatched zaehlte als Start. Nur die Starts verwerfen.
            for (int lane = 0; lane < LANE_COUNT; lane++) m_StartsNow[lane] = 0;
            m_DiscardStarts = false;
        }

        // (2) Fahrzeuge JETZT (strukturelle Zaehlung, kein Fence) + Spielzeit
        for (int i = 0; i < SERVICE_COUNT; i++) m_VehNow[i] = m_VehicleQuery[i].CalculateEntityCount();
        m_VehNow[LANE_POLICE_EMERGENCY] = 0;                     // Notfall-Lane hat keine eigene Flotte (Peak = D_e + W_e)
        float hours = m_TimeSystem.normalizedTime * 24f;
        float dt = m_LastHours < 0f ? 0f : hours - m_LastHours;
        if (dt < 0f) dt += 24f;                                   // Mitternacht
        if (dt > 1f) { ResetRing(); dt = 0f; }                   // Zeitsprung (sollte nach OnGamePreload nie eintreten) — Fenster neu
        m_LastHours = hours;

        // (3) Ring fortschreiben: Stundenwechsel -> Slot abschliessen (+ persistieren); Sub-Slot-Wechsel -> Peak-Mittel
        int hourSlot = math.clamp((int)hours, 0, 23);
        if (m_PrevHour >= 0 && hourSlot != m_PrevHour) CommitHour();
        if (m_PrevHour < 0) BeginHour();
        m_PrevHour = hourSlot;
        for (int lane = 0; lane < LANE_COUNT; lane++)
        {
            m_Cur[lane].m_VehicleHours += m_VehNow[lane] * dt;
            m_Cur[lane].m_DispatchedHours += m_DispNow[lane] * dt;
            m_Cur[lane].m_Hours += dt;
            m_Cur[lane].m_Starts += m_StartsNow[lane];
        }
        int subSlot = hourSlot * PEAK_SUB_SLOTS_PER_HOUR
            + math.clamp((int)((hours - hourSlot) * PEAK_SUB_SLOTS_PER_HOUR), 0, PEAK_SUB_SLOTS_PER_HOUR - 1);
        if (subSlot != m_LastSubSlot) { CommitSubSlot(); m_LastSubSlot = subSlot; }
        for (int lane = 0; lane < LANE_COUNT; lane++) m_SubAccum[lane] += PeakSample(lane);
        m_SubCount++;

        // (4) Bedarf rechnen (billig, jeden Zyklus; dt fuer die Stau-EMA)
        ComputeNeeds(dt);

        // (5) Container leeren, Sets swappen, Jobs schedulen — Ergebnis im naechsten Zyklus
        long t2 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;
        ScheduleJobs();
        long t3 = IsDebugLogging ? System.Diagnostics.Stopwatch.GetTimestamp() : 0L;

        if (IsDebugLogging && (frame % LOG_WINDOW_FRAMES) < UPDATE_INTERVAL)
            LogDiagnostics(t1 - t0, t3 - t2);
    }

    private void TakeResult(int lane, RequestCount r)
    {
        m_WaitNow[lane] = r.m_Waiting;
        m_DispNow[lane] = r.m_Dispatched;
        m_StartsNow[lane] = r.m_Starts;
    }

    // Peak-Sample je Lane: Services = fahrende Fahrzeuge + Wartende; Polizei-Notfall = Dispatched + Wartende.
    private int PeakSample(int lane)
    {
        return lane == LANE_POLICE_EMERGENCY
            ? m_DispNow[lane] + m_WaitNow[lane]
            : m_VehNow[lane] + m_WaitNow[lane];
    }

    // ─── Ring-Verwaltung ───
    private void BeginHour()
    {
        for (int lane = 0; lane < LANE_COUNT; lane++) { m_Cur[lane] = default; m_SubAccum[lane] = 0; }
        m_SubCount = 0;
    }

    private void CommitHour()
    {
        CommitSubSlot();
        int slot = m_PrevHour;
        for (int lane = 0; lane < LANE_COUNT; lane++)
        {
            m_Cur[lane].m_Valid = true;
            m_Ring[lane, slot] = m_Cur[lane];
        }
        BeginHour();
        SaveToEntity();                                           // V445.1 (O-4): je Stundenwechsel, STW-Sparkline-Muster
    }

    private void CommitSubSlot()
    {
        if (m_SubCount <= 0) return;
        for (int lane = 0; lane < LANE_COUNT; lane++)
        {
            int mean = (int)(m_SubAccum[lane] / m_SubCount);
            if (mean > m_Cur[lane].m_Peak) m_Cur[lane].m_Peak = mean;
            m_SubAccum[lane] = 0;
        }
        m_SubCount = 0;
    }

    private void ResetRing()
    {
        System.Array.Clear(m_Ring, 0, m_Ring.Length);
        for (int lane = 0; lane < LANE_COUNT; lane++) { m_Cur[lane] = default; m_SubAccum[lane] = 0; }
        m_SubCount = 0;
        m_PrevHour = -1;
        m_LastSubSlot = -1;
    }

    // NUR nach m_JobHandle.Complete() aufrufen (Container/Sets ohne Safety-Handle).
    private void ResetAll()
    {
        ResetRing();
        m_LastHours = -1f;
        for (int lane = 0; lane < LANE_COUNT; lane++) { m_WaitNow[lane] = 0; m_DispNow[lane] = 0; m_VehNow[lane] = 0; m_StartsNow[lane] = 0; }
        m_SetOverflowNow = 0;
        for (int i = 0; i < SERVICE_COUNT; i++) { m_Need[i] = -1; m_StauEma[i] = 0f; }
        m_StauEmaInit = false;
        m_NeedMeasured = 0;
        ClearAccumulators();
        m_PrevDispatched.Clear();
        m_CurDispatched.Clear();
    }

    private void ClearAccumulators()
    {
        m_HealthcareAcc.Clear();
        m_PatrolAcc.Clear();
        m_EmergencyAcc.Clear();
        m_FireAcc.Clear();
        m_GarbageAcc.Clear();
        m_MaintenanceAcc.Clear();
        m_PostAcc.Clear();
    }

    // ─── Persistenz (V445.1, O-4) — ServiceDemandData auf der STW-Manager-Entity ───

    /// <summary>Ring + Stau-EMA aus der Manager-Entity in den Runtime-Ring laden. Nur nach ResetAll (Ring leer).
    /// Lesepfad: allowCreate false (STW N-11). Bestands-Saves ohne Komponente: nichts zu laden.</summary>
    private void LoadFromEntity()
    {
        Entity manager = m_Stw.GetManagerEntity(allowCreate: false);
        if (manager == Entity.Null || !EntityManager.HasComponent<ServiceDemandData>(manager)) return;
        ServiceDemandData data = EntityManager.GetComponentData<ServiceDemandData>(manager);
        if (!data.IsIntact)
        {
            Mod.LogWarn("[ServiceDemand] V445.1: ServiceDemandData not intact — starting with empty ring");
            return;
        }
        int loadedHours = 0;
        for (int hour = 0; hour < RING_HOURS; hour++)
        {
            if (!data.IsHourValid(hour)) continue;
            loadedHours++;
            for (int lane = 0; lane < LANE_COUNT; lane++)
            {
                data.ReadSlot(lane, hour, out float vh, out float dh, out float h, out int peak, out int starts);
                m_Ring[lane, hour] = new HourSlot
                {
                    m_VehicleHours = vh, m_DispatchedHours = dh, m_Hours = h, m_Peak = peak, m_Starts = starts, m_Valid = true
                };
            }
        }
        m_StauEmaInit = data.EmaInitialized;
        for (int i = 0; i < SERVICE_COUNT; i++) m_StauEma[i] = m_StauEmaInit ? data.GetStauEma(i) : 0f;
        if (IsDebugLogging)
            Mod.LogDebug($"[ServiceDemand] V445.1 LOAD hours={loadedHours}/{RING_HOURS} mask=0x{data.m_ValidMask:X6} emaInit={m_StauEmaInit}");
    }

    /// <summary>Runtime-Ring + Stau-EMA auf die Manager-Entity schreiben (je Stundenwechsel). Schreibpfad: allowCreate
    /// true (STW N-11 — die Entity wird mit TrafficRulesConfig + Profil + Marker-Buffer angelegt, stabiler Archetyp).
    /// Fehlt die Komponente (Bestands-Save), wird sie einmalig nachgeruestet (AddComponentData, STW-V444.6-Muster).
    /// Die Gueltigkeits-Maske wird KOMPLETT aus dem Ring neu aufgebaut (robust gegen vorherige Resets).</summary>
    private void SaveToEntity()
    {
        Entity manager = m_Stw.GetManagerEntity(allowCreate: true);
        if (manager == Entity.Null) return;
        ServiceDemandData data;
        bool hasComponent = EntityManager.HasComponent<ServiceDemandData>(manager);
        data = hasComponent ? EntityManager.GetComponentData<ServiceDemandData>(manager) : ServiceDemandData.CreateDefault();
        if (!data.IsIntact) data = ServiceDemandData.CreateDefault();

        uint mask = 0u;
        for (int hour = 0; hour < RING_HOURS; hour++)
        {
            bool valid = m_Ring[0, hour].m_Valid;                 // alle Lanes werden gemeinsam committed
            if (valid) mask |= 1u << hour;
            for (int lane = 0; lane < LANE_COUNT; lane++)
            {
                HourSlot s = valid ? m_Ring[lane, hour] : default;
                data.WriteSlot(lane, hour, s.m_VehicleHours, s.m_DispatchedHours, s.m_Hours, s.m_Peak, s.m_Starts);
            }
        }
        data.m_ValidMask = mask;
        for (int i = 0; i < SERVICE_COUNT; i++) data.SetStauEma(i, m_StauEma[i]);
        data.EmaInitialized = m_StauEmaInit;

        if (hasComponent)
            EntityManager.SetComponentData(manager, data);
        else
        {
            EntityManager.AddComponentData(manager, data);
            Mod.LogInfo("[ServiceDemand] V445.1: Added ServiceDemandData to manager entity (first hour commit)");
        }
    }

    // ─── Fenster ───

    // Fenster-Summen einer Lane: laufende Stunde + alle lueckenlos validen Ring-Slots rueckwaerts (max. 23).
    // Peak (V445.1): OBERER MEDIAN der AKTIVEN Stunden-Peaks (> 0); die laufende Stunde geht mit dem Maximum aus ihrem
    // bisherigen Peak und dem Mittel des LAUFENDEN Sub-Slots ein (O-3: kein 10-min-Verzug mehr — die Zacken-Gefahr eines
    // frischen Sub-Slots mit wenigen Samples faengt jetzt der Median ueber die Stunden ab, nicht mehr der Verzug).
    // m_WinPeakMax = Maximum derselben Werte (nur Diagnose).
    private void SumWindow(int lane)
    {
        float vh = m_Cur[lane].m_VehicleHours, dh = m_Cur[lane].m_DispatchedHours, h = m_Cur[lane].m_Hours;
        int starts = m_Cur[lane].m_Starts;
        int n = 0, max = 0;
        int curPeak = m_Cur[lane].m_Peak;
        if (m_SubCount > 0) curPeak = math.max(curPeak, (int)(m_SubAccum[lane] / m_SubCount));
        if (curPeak > 0) { m_PeakSort[n++] = curPeak; max = curPeak; }
        for (int k = 1; k < RING_HOURS; k++)
        {
            int slot = (m_PrevHour - k + RING_HOURS) % RING_HOURS;
            if (!m_Ring[lane, slot].m_Valid) break;
            HourSlot s = m_Ring[lane, slot];
            vh += s.m_VehicleHours; dh += s.m_DispatchedHours; h += s.m_Hours; starts += s.m_Starts;
            if (s.m_Peak > 0) { m_PeakSort[n++] = s.m_Peak; if (s.m_Peak > max) max = s.m_Peak; }
        }
        m_WinVH[lane] = vh; m_WinDH[lane] = dh; m_WinHours[lane] = h; m_WinStarts[lane] = starts;
        m_WinPeakMax[lane] = max;
        m_WinPeak[lane] = UpperMedian(m_PeakSort, n);
    }

    // Oberer Median von n Werten (n <= 24): Insertion-Sort im Puffer, Element n/2 (bei geradem n der hoehere der
    // beiden mittleren Werte — konservativ fuer einen Notdienst). n == 0 -> 0 (keine aktive Stunde im Fenster).
    private static int UpperMedian(int[] buf, int n)
    {
        if (n <= 0) return 0;
        for (int i = 1; i < n; i++)
        {
            int key = buf[i];
            int j = i - 1;
            while (j >= 0 && buf[j] > key) { buf[j + 1] = buf[j]; j--; }
            buf[j + 1] = key;
        }
        return buf[n / 2];
    }

    // ─── Bedarf ───
    private void ComputeNeeds(float dt)
    {
        m_NeedMeasured = 0;
        for (int lane = 0; lane < LANE_COUNT; lane++) SumWindow(lane);

        // Sperr-Konfiguration EINMAL je Lauf lesen (Manager-Entity, Main-Thread; STW schreibt sie nur Main-Thread).
        TrafficRulesConfig cfg = m_Stw.GetConfig();
        int bufferMinutes = 30;                  // Default (TrafficDensityProfile.CreateDefault), wie STW
        uint rushMask = 0u;
        bool calibrated = false;
        Entity manager = m_Stw.GetManagerEntity(allowCreate: false);
        if (manager != Entity.Null && EntityManager.HasComponent<TrafficDensityProfile>(manager))
        {
            TrafficDensityProfile p = EntityManager.GetComponentData<TrafficDensityProfile>(manager);
            bufferMinutes = p.m_BufferMinutes;
            rushMask = p.m_RushMask;
            calibrated = p.m_FilledDays >= TrafficDensityProfile.MIN_DAYS_FOR_ANALYSIS && rushMask != 0u;
        }

        // Stau-EMA: alpha = 1 - exp(-dt/tau), dt in Spielstunden (PAUSE/Load-Tick: dt = 0 -> kein Update).
        float alpha = dt > 0f ? 1f - math.exp(-dt / STAU_EMA_TAU_HOURS) : 0f;
        bool anyFlow = false;

        for (int i = 0; i < SERVICE_COUNT; i++)
        {
            m_DiagTFree[i] = 24f; m_DiagWeff[i] = 0f; m_DiagBase[i] = 0f; m_DiagStauRaw[i] = 0f;
            if (m_WinHours[i] < MIN_WINDOW_HOURS) { m_Need[i] = -1; continue; }

            bool peakModel = i == SVC_AMBULANCE || i == SVC_FIRE || i == SVC_HEARSE;
            if (peakModel)
            {
                m_Need[i] = math.min(m_WinPeak[i], NEED_CAP);
                m_NeedMeasured |= 1 << i;
                continue;
            }

            // FLOW (V445.1): base aus Fahrzeugstunden, Stau aus gemessenem W_eff, EMA-geglaettet (s. Kopfkommentar)
            anyFlow = true;
            float tFree = math.max(1f, 24f - BlockedHoursPerDay(i, cfg, calibrated, rushMask, bufferMinutes));
            float vh = m_WinVH[i];
            float f24 = vh / m_WinHours[i];                                   // mittlere aktive Flotte
            float baseNeed, stauRaw, wEff = 0f;
            bool measured;
            int wait = m_WaitNow[i];
            if (i == SVC_POLICE)
            {
                // Streife (gesperrt) + Notfall (nie gesperrt): gemeinsame Flotte, Fahrzeugstunden anteilig nach
                // Auftragsstunden; W_eff ueber ALLE Starts (gemeinsame Fahrzeugstunden); Stau-Term je Anteil mit
                // seinem eigenen Nenner. Peak der Notfall-Lane als Minimum (unten).
                float dhPatrol = m_WinDH[i];
                float dhEmerg = m_WinDH[LANE_POLICE_EMERGENCY];
                float dhTotal = dhPatrol + dhEmerg;
                float patrolShare = dhTotal > 0f ? dhPatrol / dhTotal : 1f;
                int waitEmerg = m_WaitNow[LANE_POLICE_EMERGENCY];
                int starts = m_WinStarts[i] + m_WinStarts[LANE_POLICE_EMERGENCY];
                baseNeed = f24 * (patrolShare * 24f / tFree + (1f - patrolShare));
                if (starts > 0)
                {
                    wEff = math.min(vh / starts, MAX_WEFF);
                    stauRaw = wait * wEff / tFree + waitEmerg * wEff / 24f;
                    measured = true;
                }
                else
                {
                    stauRaw = wait + waitEmerg;                               // Fallback: 1 Auftrag = 1 Fahrzeug (Stufe 5)
                    measured = wait + waitEmerg == 0;
                }
            }
            else
            {
                int starts = m_WinStarts[i];
                baseNeed = f24 * 24f / tFree;
                if (starts > 0)
                {
                    wEff = math.min(vh / starts, MAX_WEFF);                   // Fz·h je begonnenem Einsatz (gemessen, gedeckelt)
                    stauRaw = wait * wEff / tFree;
                    measured = true;
                }
                else
                {
                    stauRaw = wait;                                           // Fallback: 1 Auftrag = 1 Fahrzeug (Stufe 5)
                    measured = wait == 0;
                }
            }

            // V445.1b: EMA startet bei 0 (aus ResetAll), NICHT beim ersten Messwert — der erste Zyklus
            // nach einem Bestands-Load hat kuenstlich hohes W (Request-Backlog bevor Fahrzeuge losfahren)
            // und wuerde die EMA auf einen Spike initialisieren, der 6+ Spielstunden zum Abklingen braucht.
            // Hochkriechen von 0 dauert ~2h (tau), zeigt aber realistische "+5" statt absurde "+176".
            if (alpha > 0f) m_StauEma[i] += alpha * (stauRaw - m_StauEma[i]);

            float need = baseNeed + m_StauEma[i];
            if (i == SVC_POLICE) need = math.max(need, (float)m_WinPeak[LANE_POLICE_EMERGENCY]);
            m_Need[i] = math.min((int)math.ceil(need), NEED_CAP);
            if (measured) m_NeedMeasured |= 1 << i;
            m_DiagTFree[i] = tFree; m_DiagWeff[i] = wEff; m_DiagBase[i] = baseNeed; m_DiagStauRaw[i] = stauRaw;
        }
        // Alle Lanes teilen m_WinHours (gemeinsamer dt/Commit): entweder haben alle FLOW-Dienste gerechnet oder keiner.
        if (anyFlow) m_StauEmaInit = true;
    }

    /// <summary>
    /// Sperrstunden je Spieltag — bitgleich zur Sperr-Logik des STW (IsBlocked / IsInBlockedWindow / BlockedMinutesPerDay):
    /// Off = 0; Adaptive = nur bei kalibrierter Maske (sonst sperrt das STW auch nicht); Manual = Fensterlaenge + Vorlauf.
    /// </summary>
    private static float BlockedHoursPerDay(int service, TrafficRulesConfig cfg, bool calibrated, uint rushMask, int bufferMinutes)
    {
        byte mode, from, to;
        switch (service)
        {
            case SVC_GARBAGE:     mode = cfg.m_GarbageMode;      from = cfg.m_GarbageFromHour;      to = cfg.m_GarbageToHour;      break;
            case SVC_POST:        mode = cfg.m_PostMode;         from = cfg.m_PostFromHour;         to = cfg.m_PostToHour;         break;
            case SVC_MAINTENANCE: mode = cfg.m_MaintenanceMode;  from = cfg.m_MaintenanceFromHour;  to = cfg.m_MaintenanceToHour;  break;
            case SVC_POLICE:      mode = cfg.m_PolicePatrolMode; from = cfg.m_PolicePatrolFromHour; to = cfg.m_PolicePatrolToHour; break;
            default: return 0f;
        }
        switch ((TrafficToolEssentialsSettings.ServiceTimeWindowMode)mode)
        {
            case TrafficToolEssentialsSettings.ServiceTimeWindowMode.Adaptive:
                return calibrated ? ServiceTimeWindowSystem.BlockedMinutesPerDay(rushMask, bufferMinutes) / 60f : 0f;
            case TrafficToolEssentialsSettings.ServiceTimeWindowMode.Manual:
                if (from == to) return 0f;                                   // leeres Fenster = nie gesperrt (STW V444.12)
                return ((to - from + 24) % 24) + bufferMinutes / 60f;        // Fensterlaenge + ein Vorlauf je Tag (STW V444.18)
            default:
                return 0f;
        }
    }

    // ─── Jobs ───
    private void ScheduleJobs()
    {
        ClearAccumulators();                                                  // VOR dem Schedule (Container ohne Safety-Handle)

        // V445.1 (O-1): Set-Swap — das eben befuellte Cur wird Prev (RO im Job); das alte Prev wird geleert und als Cur
        // neu befuellt. Kapazitaet VOR dem Schedule sichern (ParallelWriter kann nicht wachsen; Capacity-Setter wie
        // Vanilla GeometrySystem.cs:1463 auf NativeParallelHashMap — dieselbe Collections-Familie).
        var swap = m_PrevDispatched; m_PrevDispatched = m_CurDispatched; m_CurDispatched = swap;
        m_CurDispatched.Clear();
        int capacityNeed = m_DispatchedCountQuery.CalculateEntityCount() + SET_CAPACITY_RESERVE;
        if (m_CurDispatched.Capacity < capacityNeed) m_CurDispatched.Capacity = capacityNeed * 2;

        var entityType = GetEntityTypeHandle();
        var serviceRO = GetComponentTypeHandle<ServiceRequest>(true);
        var dispatchedRO = GetComponentTypeHandle<Dispatched>(true);
        var prev = m_PrevDispatched;
        var cur = m_CurDispatched.AsParallelWriter();

        // SEQUENZIELL verkettet (gemeinsamer Set-Writer; jeder Job intern parallel ueber seine Chunks). Der erste Job
        // haengt an Dependency (Vanilla-Writer auf ServiceRequest/Dispatched), alle weiteren transitiv.
        Unity.Jobs.JobHandle handle = Dependency;
        bool any = false;
        if (!m_HealthcareRequestQuery.IsEmptyIgnoreFilter)
        {
            handle = new HealthcareCountJob
            {
                m_EntityType = entityType,
                m_RequestType = GetComponentTypeHandle<HealthcareRequest>(true),
                m_ServiceRequestType = serviceRO,
                m_DispatchedType = dispatchedRO,
                m_PrevDispatched = prev,
                m_CurDispatched = cur,
                m_Result = m_HealthcareAcc.AsParallelWriter()
            }.ScheduleParallel(m_HealthcareRequestQuery, handle);
            any = true;
        }
        any |= ScheduleCount(m_PatrolRequestQuery, m_PatrolAcc, entityType, serviceRO, dispatchedRO, prev, cur, ref handle);
        any |= ScheduleCount(m_EmergencyRequestQuery, m_EmergencyAcc, entityType, serviceRO, dispatchedRO, prev, cur, ref handle);
        any |= ScheduleCount(m_FireRequestQuery, m_FireAcc, entityType, serviceRO, dispatchedRO, prev, cur, ref handle);
        any |= ScheduleCount(m_GarbageRequestQuery, m_GarbageAcc, entityType, serviceRO, dispatchedRO, prev, cur, ref handle);
        any |= ScheduleCount(m_MaintenanceRequestQuery, m_MaintenanceAcc, entityType, serviceRO, dispatchedRO, prev, cur, ref handle);
        any |= ScheduleCount(m_PostRequestQuery, m_PostAcc, entityType, serviceRO, dispatchedRO, prev, cur, ref handle);

        // KEIN Complete (STW V444.14 M-2): letzter Handle der Kette ans Entities-Dependency-System (die Dispatch-Writer
        // auf ServiceRequest/Dispatched erben ihn automatisch) und in m_JobHandle fuer den Zyklus-Anfang.
        // Ohne Jobs bleibt Dependency unveraendert und m_JobHandle leer (kein Complete auf fremde Handles).
        if (any)
        {
            Dependency = handle;
            m_JobHandle = handle;
        }
        else
        {
            m_JobHandle = default;
        }
    }

    // Die Request-Komponente steht nur in der QUERY (Archetyp-Filter), der Job braucht sie nicht — ein Job-Struct
    // fuer sechs Typen, nicht generisch (TTE-Konvention: ausgeschrieben, Burst-AOT-sicher).
    private static bool ScheduleCount(EntityQuery query, NativeAccumulator<RequestCount> acc, EntityTypeHandle entityType,
        ComponentTypeHandle<ServiceRequest> serviceRO, ComponentTypeHandle<Dispatched> dispatchedRO,
        NativeParallelHashSet<Entity> prev, NativeParallelHashSet<Entity>.ParallelWriter cur, ref Unity.Jobs.JobHandle handle)
    {
        if (query.IsEmptyIgnoreFilter) return false;
        handle = new RequestCountJob
        {
            m_EntityType = entityType,
            m_ServiceRequestType = serviceRO,
            m_DispatchedType = dispatchedRO,
            m_PrevDispatched = prev,
            m_CurDispatched = cur,
            m_Result = acc.AsParallelWriter()
        }.ScheduleParallel(query, handle);
        return true;
    }

    // ─── Diagnose (nur Debug-Logging, alle LOG_WINDOW_FRAMES) ───
    // Felder je Lane: w wartend, d dispatched, F fahrende Boden-Fahrzeuge, S Starts im Fenster, pk Median-Peak /
    // pkMax Maximum (PEAK-Dienste + Polizei-Notfall); FLOW zusaetzlich VH/h (= mittlere aktive Flotte), Weff
    // (Fz·h je Einsatz, gemessen), Tfree, base, stau (roh) / ema (geglaettet), N. win = Fensterlaenge in Stunden.
    // Beweiszahlen: own= muss 0.00 ms sein (Job nach 64 Frames fertig); ovf= muss 0 sein (Set-Kapazitaet reicht);
    // N(FLOW) ≈ VH/h im Gleichgewicht ohne Sperre und ohne Stau; mit Sperre N ≈ VH/h * 24/Tfree; Weff muss ueber den
    // Tag STABIL sein (Stadtgeometrie) — Weff(Muell) ~0.05-0.3 Fz·h je Auftrag erwartet (viele Stopps je Tour);
    // pk <= pkMax, Differenz = das, was der Median an Spitzen herausnimmt.
    private void LogDiagnostics(long ownTicks, long schedTicks)
    {
        var sb = m_LogBuilder;
        sb.Clear();
        sb.Append("[ServiceDemand] V445.1 win=").Append(m_WinHours[SVC_GARBAGE].ToString("F1")).Append('h');
        AppendLane(sb, "A", SVC_AMBULANCE);
        AppendLane(sb, "PP", SVC_POLICE);
        sb.Append(" e(w=").Append(m_WaitNow[LANE_POLICE_EMERGENCY])
          .Append(" d=").Append(m_DispNow[LANE_POLICE_EMERGENCY])
          .Append(" S=").Append(m_WinStarts[LANE_POLICE_EMERGENCY])
          .Append(" pk=").Append(m_WinPeak[LANE_POLICE_EMERGENCY])
          .Append(" pkMax=").Append(m_WinPeakMax[LANE_POLICE_EMERGENCY]).Append(')');
        AppendLane(sb, "F", SVC_FIRE);
        AppendLane(sb, "G", SVC_GARBAGE);
        AppendLane(sb, "M", SVC_MAINTENANCE);
        AppendLane(sb, "P", SVC_POST);
        AppendLane(sb, "H", SVC_HEARSE);
        sb.Append(" | sets=").Append(m_PrevDispatched.Count()).Append('/').Append(m_PrevDispatched.Capacity)
          .Append(" ovf=").Append(m_SetOverflowNow)
          .Append(" own=").Append(TicksToMs(ownTicks).ToString("F2")).Append("ms")
          .Append(" sched=").Append(TicksToMs(schedTicks).ToString("F2")).Append("ms")
          .Append(" measured=0x").Append(m_NeedMeasured.ToString("X2"));
        Mod.LogDebug(sb.ToString());
    }

    private void AppendLane(System.Text.StringBuilder sb, string tag, int i)
    {
        sb.Append(" | ").Append(tag).Append(": w=").Append(m_WaitNow[i]).Append(" d=").Append(m_DispNow[i])
          .Append(" F=").Append(m_VehNow[i]).Append(" S=").Append(m_WinStarts[i]);
        bool peakModel = i == SVC_AMBULANCE || i == SVC_FIRE || i == SVC_HEARSE;
        if (peakModel)
        {
            sb.Append(" pk=").Append(m_WinPeak[i]).Append(" pkMax=").Append(m_WinPeakMax[i]);
        }
        else
        {
            float vhPerHour = m_WinHours[i] > 0f ? m_WinVH[i] / m_WinHours[i] : 0f;
            sb.Append(" VH/h=").Append(vhPerHour.ToString("F1"))
              .Append(" Weff=").Append(m_DiagWeff[i].ToString("F3"))
              .Append(" Tfree=").Append(m_DiagTFree[i].ToString("F1"))
              .Append(" base=").Append(m_DiagBase[i].ToString("F1"))
              .Append(" stau=").Append(m_DiagStauRaw[i].ToString("F1"))
              .Append(" ema=").Append(m_StauEma[i].ToString("F1"));
        }
        sb.Append(" N=").Append(m_Need[i]);
    }

    private static double TicksToMs(long ticks) => ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    // ─── Accumulator-Structs ───
    private struct RequestCount : IAccumulable<RequestCount>
    {
        public int m_Waiting;      // ohne Dispatched, ohne Reversed (MIT PathInformation — Auftrag ist offen)
        public int m_Dispatched;   // mit Dispatched, ohne Reversed
        public int m_Starts;       // V445.1: Dispatched, aber im Vorzyklus-Set nicht enthalten = begonnener Einsatz
        public int m_SetOverflow;  // V445.1: Set.Add fehlgeschlagen (Kapazitaet) — Diagnose, Erwartung 0

        public void Accumulate(RequestCount other)
        {
            m_Waiting += other.m_Waiting;
            m_Dispatched += other.m_Dispatched;
            m_Starts += other.m_Starts;
            m_SetOverflow += other.m_SetOverflow;
        }
    }

    private struct HealthcareCount : IAccumulable<HealthcareCount>
    {
        public RequestCount m_Ambulance;
        public RequestCount m_Hearse;

        public void Accumulate(HealthcareCount other)
        {
            m_Ambulance.Accumulate(other.m_Ambulance);
            m_Hearse.Accumulate(other.m_Hearse);
        }
    }

    /// <summary>Zaehlt Wartende/Dispatched/Starts eines Request-Typs (Typ steht in der Query). Reversed-Requests
    /// (Facility/Fahrzeug sucht Arbeit, ServiceRequestFlags.Reversed) sind keine Auftraege und werden uebersprungen —
    /// Muster STW PostWaitingVolumeJob (V444.13). Set-Diff (V445.1): Dispatched-Entity ins Cur-Set; nicht im Prev-Set
    /// = Start. Add liefert false NUR bei voller Kapazitaet (eine Entity liegt in genau einem Chunk — kein Duplikat).</summary>
    [BurstCompile]
    private struct RequestCountJob : IJobChunk
    {
        [ReadOnly] public EntityTypeHandle m_EntityType;
        [ReadOnly] public ComponentTypeHandle<ServiceRequest> m_ServiceRequestType;
        [ReadOnly] public ComponentTypeHandle<Dispatched> m_DispatchedType;   // nur fuer chunk.Has — Typ steht nicht in der Query
        [ReadOnly] public NativeParallelHashSet<Entity> m_PrevDispatched;
        public NativeParallelHashSet<Entity>.ParallelWriter m_CurDispatched;
        public NativeAccumulator<RequestCount>.ParallelWriter m_Result;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<ServiceRequest> service = chunk.GetNativeArray(ref m_ServiceRequestType);
            bool dispatched = chunk.Has(ref m_DispatchedType);
            RequestCount acc = default;
            if (dispatched)
            {
                NativeArray<Entity> entities = chunk.GetNativeArray(m_EntityType);
                for (int i = 0; i < service.Length; i++)
                {
                    if ((service[i].m_Flags & ServiceRequestFlags.Reversed) != 0)
                        continue;
                    acc.m_Dispatched++;
                    Entity e = entities[i];
                    if (!m_CurDispatched.Add(e)) acc.m_SetOverflow++;
                    if (!m_PrevDispatched.Contains(e)) acc.m_Starts++;
                }
            }
            else
            {
                for (int i = 0; i < service.Length; i++)
                {
                    if ((service[i].m_Flags & ServiceRequestFlags.Reversed) != 0)
                        continue;
                    acc.m_Waiting++;
                }
            }
            m_Result.Accumulate(acc);
        }
    }

    /// <summary>Wie RequestCountJob, mit Type-Split Ambulance/Hearse (HealthcareRequest.m_Type, Decomp HealthcareRequestType.cs).</summary>
    [BurstCompile]
    private struct HealthcareCountJob : IJobChunk
    {
        [ReadOnly] public EntityTypeHandle m_EntityType;
        [ReadOnly] public ComponentTypeHandle<HealthcareRequest> m_RequestType;
        [ReadOnly] public ComponentTypeHandle<ServiceRequest> m_ServiceRequestType;
        [ReadOnly] public ComponentTypeHandle<Dispatched> m_DispatchedType;
        [ReadOnly] public NativeParallelHashSet<Entity> m_PrevDispatched;
        public NativeParallelHashSet<Entity>.ParallelWriter m_CurDispatched;
        public NativeAccumulator<HealthcareCount>.ParallelWriter m_Result;

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            NativeArray<HealthcareRequest> requests = chunk.GetNativeArray(ref m_RequestType);
            NativeArray<ServiceRequest> service = chunk.GetNativeArray(ref m_ServiceRequestType);
            bool dispatched = chunk.Has(ref m_DispatchedType);
            HealthcareCount acc = default;
            if (dispatched)
            {
                NativeArray<Entity> entities = chunk.GetNativeArray(m_EntityType);
                for (int i = 0; i < requests.Length; i++)
                {
                    if ((service[i].m_Flags & ServiceRequestFlags.Reversed) != 0)
                        continue;
                    Entity e = entities[i];
                    bool overflow = !m_CurDispatched.Add(e);
                    bool started = !m_PrevDispatched.Contains(e);
                    if (requests[i].m_Type == HealthcareRequestType.Hearse)
                    {
                        acc.m_Hearse.m_Dispatched++;
                        if (overflow) acc.m_Hearse.m_SetOverflow++;
                        if (started) acc.m_Hearse.m_Starts++;
                    }
                    else
                    {
                        acc.m_Ambulance.m_Dispatched++;
                        if (overflow) acc.m_Ambulance.m_SetOverflow++;
                        if (started) acc.m_Ambulance.m_Starts++;
                    }
                }
            }
            else
            {
                for (int i = 0; i < requests.Length; i++)
                {
                    if ((service[i].m_Flags & ServiceRequestFlags.Reversed) != 0)
                        continue;
                    if (requests[i].m_Type == HealthcareRequestType.Hearse) acc.m_Hearse.m_Waiting++;
                    else acc.m_Ambulance.m_Waiting++;
                }
            }
            m_Result.Accumulate(acc);
        }
    }
}
