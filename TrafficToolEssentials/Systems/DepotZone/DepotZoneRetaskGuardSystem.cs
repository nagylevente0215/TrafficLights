using System.Diagnostics;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Transit;
using Game;
using Game.Common;
using Game.Routes;
using Game.Simulation;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V459.4 (DZA-5): Re-Tasking-Guard — haelt die Zonen-Exklusivitaet auf Vanillas ZWEITER Dispatch-Strecke ein.
///
/// WAS PASSIERT [SICHER am Decomp, Details: DepotZoneDispatchSystem.Retask.cs]: Vanillas Pfadsuche waehlt fuer eine Linien-Request
/// bevorzugt ein bereits fahrendes, nicht ausgelastetes Fahrzeug (Kostenbonus, TransportPathfindSetup.cs:104-188) statt eines Depots.
/// TransportVehicleDispatchSystem (TVDS) schreibt die Request dann in den ServiceDispatch-Buffer dieses FAHRZEUGS
/// (DispatchVehiclesJob :546-562), und die Fahrzeug-AI setzt daraus CurrentRoute. Der Depot-Filter dieses Mods sieht nur Depot-Buffer.
///
/// WARUM EIN EIGENES SYSTEM IM TVDS-FRAME (Fensterbeweis, [SICHER] SystemOrder.cs + Decomp-Intervalle):
///  - TVDS: Intervall 16, Offset engine-verteilt (TransportVehicleDispatchSystem.cs:683-686); SystemOrder-Position 557.
///  - Fahrzeug-AIs (Car/Train/Watercraft/Aircraft): Intervall 16 (TransportCarAISystem.cs:1634-1642 mit Offset 1; die anderen
///    engine-verteilt), SystemOrder-Position 317-327 — also VOR TVDS im Frame. Jede AI verarbeitet ALLE ihre Fahrzeuge in einem Frame je 16.
///    DepotZoneDispatchSystem: Intervall 4, SystemOrder-Position 524 — NACH den AIs, VOR TVDS.
///  => Ein TVDS-Write in Frame f erreicht eine AI fruehestens in Frame f+1 (die AIs dieses Frames liefen schon) und spaetestens in f+16;
///     der naechste Lauf des DepotZoneDispatchSystem folgt 1-4 Frames nach f. Faellt der AI-Tick auf einen Frame <= diesen Lauf (die AI
///     liegt im Frame davor), liest sie den Eintrag ZUERST — ein Filter im Takt des DepotZoneDispatchSystem kaeme zu spaet. Das ist KEIN
///     Zufall je Ereignis, sondern haengt an den engine-verteilten Offsets (Mod-/System-Zusammenstellung): in der Simulation leckt es in
///     160 von 1024 Offset-Lagen, und in einer betroffenen Lage leckt JEDER Dispatch dieses Fahrzeugtyps.
///     Der Guard laeuft stattdessen mit UpdateAfter&lt;Guard, TVDS&gt; im SELBEN Frame direkt nach TVDS: UpdateSystem vererbt dem
///     After-Eintrag bei gleichem Intervall den Offset des Referenzsystems (UpdateSystem.cs:406-410/431-436, derselbe Mechanismus, auf dem
///     ServiceTimeWindowSystem seit V444.14 laeuft). Damit ist jeder TVDS-Write gefiltert, bevor irgendeine AI ihn lesen kann —
///     unabhaengig von allen Offsets (Beweis-Simulation: workspace/2026-10-14/DZA5_Tests/timeline_sim.py, 0 von 1024 Lecks).
///
/// WAS ER TUT: Fuer jedes Transport-Fahrzeug (PublicTransport/CargoTransport) mit Eintraegen im ServiceDispatch-Buffer: Eintraege, die
/// eine TransportVehicleRequest fuer eine Linie sind, werden gegen DepotZoneRules.IsLineAllowedForDepot (Eigentuemer-Depot des
/// Fahrzeugs, Zone/offen laut Karte des DepotZoneDispatchSystem) geprueft. Gueltiges Umwidmen bleibt unberuehrt — Vanillas Optimierung
/// (Heimkehrer wiederverwenden) bleibt erhalten, solange das Fahrzeug zur Zone der Linie passt. Ein unzulaessiger Eintrag wird entfernt
/// (RemoveAt + m_RequestCount nachfuehren, s. DepotZoneRules.RequestCountAfterRemoval) und dem DepotZoneDispatchSystem uebergeben
/// (ReportStrippedVehicleDispatch -> Blocking -> Ersatz-Request zu einem gueltigen Depot). Das Fahrzeug bleibt, was es war: ein
/// Heimkehrer auf dem Weg ins Depot.
///
/// WAS ER NICHT TUT: keine Jobs (kein Dependency-Handle, kein Frame-Stall durch eigene Arbeit), keine strukturellen Aenderungen, keine
/// Eingriffe in Requests (Dispatched/PathInformation bleiben — der Blocking-Pfad ersetzt die Request, DZA-1), keine Taxi-/Evakuierungs-/
/// Gefangenentransport-Eintraege (keine TransportVehicleRequest), keine Fahrzeuge, die keinem TransportDepot gehoeren.
///
/// V459.4.2: KEIN LEBENSZEICHEN, KEIN RUECKRUF. Der Guard meldete sich bis V459.4.1 bei jedem Lauf per NoteGuardRun, damit der Reconcile-
/// Rueckruf im DepotZoneDispatchSystem nur bei lebendem Guard lief. Der Reconcile ist entfernt (Begruendung: Klassenkommentar in
/// DepotZoneDispatchSystem.Retask.cs), NoteGuardRun mit ihm — der Guard (Strippen + Uebergabe an den Blocking-Pfad) arbeitete immer unabhaengig davon.
///
/// REGISTRIERUNG: GENAU EIN Eintrag: Mod.SystemSetup UpdateAfter&lt;DepotZoneRetaskGuardSystem, TransportVehicleDispatchSystem&gt;
/// (KEIN zusaetzliches UpdateAt — V451.0/V444.14: jeder weitere Eintrag ist ein weiterer Lauf je Zyklus). GetUpdateOffset bleibt der
/// Default (-1), sonst greift die Offset-Vererbung nicht.
///
/// V459.6: AUFWAND. Kosten je Lauf (alle 16 Frames): ToEntityArray + ein Lookup-Zugriff je aktivem Transport-Fahrzeug, dazu die Wartezeit des
/// CompleteDependency (Hub-Typ ServiceDispatch). Durchgerechnet im Report V459_6_PerfSafety_Report (5 000 Fahrzeuge ~ 0,07-0,5 ms je Lauf, hoechstens
/// ~0,2 % Kernlast bei Speed 1, ~0,6 % bei Speed 3; Annahmeband, nicht gemessen) und im Debug-Betrieb als Zeile "V459.6 perf" NACHMESSBAR. Ein Umbau (Chunk-Iteration, Request-getriebene
/// Iteration) ist bewusst erst nach dieser Messung vorgesehen (Schwellen im Report: scan avg > 500 us oder CompleteDependency max > 2 ms).
/// </summary>
[UpdateInGroup(typeof(SimulationSystemGroup))]
public partial class DepotZoneRetaskGuardSystem : GameSystemBase
{
    // ═══════════════════════════════════════════════════════════════
    // SYSTEM REFERENCES / QUERIES / LOOKUPS
    // ═══════════════════════════════════════════════════════════════

    private DepotZoneDispatchSystem m_Dispatch;
    private TransitOperationsSystem m_TransitOperationsSystem;
    private SimulationSystem m_SimulationSystem;

    /// <summary>Gate wie im DepotZoneDispatchSystem: der Guard laeuft nur, solange mindestens eine Linie eine Zonen-Zuweisung traegt.</summary>
    private EntityQuery m_ZoneRestrictedLineQuery;

    /// <summary>Transport-Fahrzeuge mit ServiceDispatch-Buffer und Eigentuemer (geparkte sind ausgenommen: TVDS mappt geparkte Urspruenge aufs Depot).</summary>
    private EntityQuery m_VehicleQuery;

    private ComponentLookup<TransportVehicleRequest> m_RequestLookup;
    private ComponentLookup<TransportLine> m_LineLookup;
    private ComponentLookup<LineDepotZoneAssignment> m_AssignmentLookup;
    private ComponentLookup<Owner> m_OwnerLookup;
    private ComponentLookup<Game.Buildings.TransportDepot> m_DepotLookup;
    private BufferLookup<ServiceDispatch> m_DispatchLookup;                           // RW: Eintrag entfernen
    // PublicTransport/CargoTransport (m_RequestCount nachfuehren) laufen BEWUSST ueber den EntityManager statt ueber RW-Lookups, s.
    // ReleaseRequestCount: ein RW-Lookup meldete die Typen dauerhaft an und liesse CompleteDependency() auf jeden Job warten, der sie
    // schreibt — fuer eine Nachfuehrung, die nur beim (seltenen) Strippen eines schon angenommenen Eintrags noetig wird.

    // ═══════════════════════════════════════════════════════════════
    // KENNZAHLEN (Debug)
    // ═══════════════════════════════════════════════════════════════

    private static bool IsDebugLogging => Mod.IsDebugLoggingEnabled;

    private bool m_FirstRunLogged;
    private int m_RunsSinceLog;
    private int m_WindowVehicles;   // Fahrzeuge mit nicht leerem Dispatch-Buffer im Fenster
    private int m_WindowEntries;    // darin gepruefte Linien-Request-Eintraege (Grundgesamtheit von m_WindowStripped)
    private int m_WindowStripped;
    private long m_TotalEntries;    // seit dem Laden
    private long m_TotalStripped;

    // V459.6: AUFWANDS-KENNZAHLEN (nur bei Debug-Logging gemessen — ohne Debug kein einziger Stopwatch-Aufruf). Sie machen die Aufwandsrechnung im
    // Report V459_6_PerfSafety_Report (Fahrzeuge x Zugriffe x Frequenz) im Ingame-Test NACHMESSBAR statt [ANNAHME]. Jede Zahl hat ihre Grundgesamtheit:
    // Summe / m_WindowPerfRuns = Mittelwert je Lauf (Max daneben), Zeiten in Stopwatch-Ticks (-> us ueber Stopwatch.Frequency). ALLE Summen laufen
    // seit der letzten Perf-Zeile (PERF_LOG_EVERY_WINDOWS Fenster), nicht nur seit dem letzten Fenster der Eintrags-Zeile.
    private int m_WindowPerfRuns;            // gemessene Laeufe seit der letzten Perf-Zeile (= Nenner aller Mittelwerte)
    private long m_WindowCompleteTicks;      // CompleteDependency() (Wartezeit auf offene Jobs) — Summe
    private long m_WindowCompleteMaxTicks;
    private long m_WindowScanTicks;          // 6 Lookup-Updates + ToEntityArray + Schleife ueber alle Fahrzeuge — Summe
    private long m_WindowScanMaxTicks;
    private long m_WindowScannedSum;         // gescannte Fahrzeuge (vehicles.Length) — Summe
    private int m_WindowScannedMax;
    private int m_PerfWindows;               // Fenster seit der letzten Perf-Zeile

    /// <summary>Wie viele Laeufe (Intervall 16 => ~320 Frames) zwischen zwei Zusammenfassungs-Zeilen liegen.</summary>
    private const int LOG_WINDOW_RUNS = 20;

    /// <summary>V459.6: Die Perf-Zeile erscheint (bei Debug-Logging) nur jedes n-te Fenster — 6 x 20 Laeufe x 16 Frames ~ 1920 Frames ~ 32 s Spielzeit; auch ohne Eintraege.</summary>
    private const int PERF_LOG_EVERY_WINDOWS = 6;

    // ═══════════════════════════════════════════════════════════════
    // LIFECYCLE
    // ═══════════════════════════════════════════════════════════════

    protected override void OnCreate()
    {
        base.OnCreate();

        m_Dispatch = World.GetOrCreateSystemManaged<DepotZoneDispatchSystem>();
        m_TransitOperationsSystem = World.GetOrCreateSystemManaged<TransitOperationsSystem>();
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();

        m_ZoneRestrictedLineQuery = GetEntityQuery(
            ComponentType.ReadOnly<TransportLine>(),
            ComponentType.ReadOnly<LineDepotZoneAssignment>(),
            ComponentType.Exclude<Temp>(),
            ComponentType.Exclude<Deleted>()
        );

        m_VehicleQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new ComponentType[]
            {
                ComponentType.ReadOnly<ServiceDispatch>(),
                ComponentType.ReadOnly<Owner>()
            },
            Any = new ComponentType[]
            {
                ComponentType.ReadOnly<Game.Vehicles.PublicTransport>(),
                ComponentType.ReadOnly<Game.Vehicles.CargoTransport>()
            },
            None = new ComponentType[]
            {
                ComponentType.ReadOnly<Deleted>(),
                ComponentType.ReadOnly<Temp>(),
                ComponentType.ReadOnly<Game.Vehicles.ParkedCar>(),
                ComponentType.ReadOnly<Game.Vehicles.ParkedTrain>()
            }
        });

        RequireForUpdate(m_ZoneRestrictedLineQuery);

        // Lookups einmal anlegen (Anmeldung der Typen beim System; AddReaderWriter schliesst dabei die laufenden Abhaengigkeiten ab,
        // entities_proj SystemState.cs:456-462/599/613) und pro Lauf nur .Update(this)
        m_RequestLookup = GetComponentLookup<TransportVehicleRequest>(true);
        m_LineLookup = GetComponentLookup<TransportLine>(true);
        m_AssignmentLookup = GetComponentLookup<LineDepotZoneAssignment>(true);
        m_OwnerLookup = GetComponentLookup<Owner>(true);
        m_DepotLookup = GetComponentLookup<Game.Buildings.TransportDepot>(true);
        m_DispatchLookup = GetBufferLookup<ServiceDispatch>(false);

        Mod.LogDebug($"[DepotZoneRetaskGuard] V459.4: System created, update interval={GetUpdateInterval(SystemUpdatePhase.GameSimulation)} (inherited offset after TransportVehicleDispatchSystem)"); // DEBUG (Boot-Spur)
    }

    /// <summary>
    /// Intervall UND damit der geerbte Offset des Referenzsystems: UpdateSystem vererbt einem After-Eintrag den Offset von TVDS nur bei
    /// GLEICHEM Intervall (UpdateSystem.cs:406-410/431-436). Das Intervall wird deshalb aus dem ECHTEN TVDS gelesen (Muster V443.41), damit
    /// ein CS2-Patch, der es aendert, den Guard mitzieht statt ihn still aus dem TVDS-Frame zu schieben. Zweierpotenz-Pflicht erfuellt
    /// automatisch, weil das Vanilla-Intervall sie erfuellen muss (UpdateSystem.cs:303-306).
    /// GetUpdateOffset wird bewusst NICHT ueberschrieben (Default -1 = "erben").
    /// </summary>
    public override int GetUpdateInterval(SystemUpdatePhase phase)
    {
        return World.GetOrCreateSystemManaged<TransportVehicleDispatchSystem>().GetUpdateInterval(phase);
    }

    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGamePreload(purpose, mode);

        if (purpose == Colossal.Serialization.Entities.Purpose.LoadGame ||
            purpose == Colossal.Serialization.Entities.Purpose.NewGame)
        {
            // Der Guard haelt keinen Zustand ausser Kennzahlen (Entity-Referenzen werden nie gespeichert)
            m_FirstRunLogged = false;
            m_RunsSinceLog = 0;
            m_WindowVehicles = 0;
            m_WindowEntries = 0;
            m_WindowStripped = 0;
            m_TotalEntries = 0;
            m_TotalStripped = 0;
            ResetPerfWindow(); // V459.6
            m_PerfWindows = 0;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // UPDATE
    // ═══════════════════════════════════════════════════════════════

    protected override void OnUpdate()
    {
        uint frame = m_SimulationSystem.frameIndex;

        if (!m_Dispatch.Enabled || !m_Dispatch.HasActiveZones)
            return;

        // Globaler Schalter wie im DepotZoneDispatchSystem (OnUpdate-Anfang)
        if (m_TransitOperationsSystem != null && !m_TransitOperationsSystem.IsDepotZonesEnabled())
            return;

        if (!m_FirstRunLogged)
        {
            m_FirstRunLogged = true;
            // Beweiszeile fuer den Ingame-Test: frame & 15 muss in JEDEM Guard-Lauf und in jeder Strip-Zeile derselbe Wert sein (= die TVDS-Frames)
            Mod.LogDebug($"[DepotZoneRetaskGuard] V459.4: first active run at frame {frame} (frame & {GetUpdateInterval(SystemUpdatePhase.GameSimulation) - 1} = {frame & (uint)(GetUpdateInterval(SystemUpdatePhase.GameSimulation) - 1)})");
        }

        // V443.44-Muster: Job-Fences der registrierten Typen schliessen, BEVOR main-thread ueber Lookups auf ihre Daten gegangen wird.
        // TVDS' DispatchVehiclesJob (IJob, RW-BufferLookup<ServiceDispatch>) wurde in diesem Frame gerade geplant und fuellt die
        // Buffer, die wir jetzt lesen/umbauen — ohne Complete waere das im Player ein stilles Race, im Editor eine Safety-Exception.
        // V459.6: WAIT-SET [SICHER, Decomp SystemState.CompleteDependency :336-349 + CalculateReaderWriterDependency.Add/AddWriterTypeIndex + EntityQueryManager.
        // CalculateRequiredComponentsFromQuery/InitializeReaderWriter :716-760]: CompleteDependency() wartet auf die Typen, die dieses System als Reader (Write-
        // Fences) bzw. Writer (Read+Write-Fences) angemeldet hat. Aus einer Query zaehlen NUR All/Disabled/Present-Typen (und enableable None); Any- und
        // None-Typen — hier PublicTransport/CargoTransport und Deleted/Temp/ParkedCar/ParkedTrain — melden sich NICHT an. Angemeldet sind damit: Reader =
        // TransportLine, LineDepotZoneAssignment, Owner, TransportVehicleRequest, TransportDepot; Writer = ServiceDispatch (in der Query RO, im Lookup RW =>
        // Writer, der Writer-Eintrag ersetzt den Reader-Eintrag). Die Fahrzeug-Typen PublicTransport/CargoTransport sind damit NICHT angemeldet (die V459.4-
        // Absicht, s. DepotZoneDispatchSystem "BEWUSST KEINE Lookups fuer Fahrzeug-Typen", gilt auch hier). ServiceDispatch ist dagegen ein HUB-Typ:
        // jedes Dispatch-Fahrzeug und -Gebaeude der Stadt traegt ihn (Decomp-Grep BufferLookup/BufferTypeHandle<ServiceDispatch>: 53 Vanilla-Systeme halten ihn
        // in Jobs — Transport-, Taxi-, Polizei-, Feuer-, Rettungs-, Muell-, Post-, Wartungs-AIs, TDAI, alle Dispatch-/Pathfind-Setup-Systeme). Die Wartezeit
        // ist also die Restlaufzeit ALLER gerade offenen Jobs auf ServiceDispatch sowie der TVDS-eigenen Jobs auf TransportLine/TransportDepot [ANNAHME:
        // meist laengst fertig — die AIs werden bei SystemOrder :317-327 und weiteren Positionen VOR TVDS :557 geplant; NICHT gemessen]. Kein Umbau noetig/
        // moeglich (der Guard muss die gerade geschriebenen Buffer sehen); die Zahl liefert die Perf-Zeile (CompleteDependency avg/max) — Aufwandsrechnung:
        // Report V459_6_PerfSafety_Report.
        bool perf = IsDebugLogging;
        long tStart = perf ? Stopwatch.GetTimestamp() : 0;
        CompleteDependency();
        long tCompleted = perf ? Stopwatch.GetTimestamp() : 0;

        m_RequestLookup.Update(this);
        m_LineLookup.Update(this);
        m_AssignmentLookup.Update(this);
        m_OwnerLookup.Update(this);
        m_DepotLookup.Update(this);
        m_DispatchLookup.Update(this);

        using var vehicles = m_VehicleQuery.ToEntityArray(Allocator.Temp);

        int vehiclesWithDispatch = 0;
        int entries = 0;
        int stripped = 0;

        for (int v = 0; v < vehicles.Length; v++)
        {
            Entity vehicle = vehicles[v];

            if (!m_DispatchLookup.TryGetBuffer(vehicle, out var buffer) || buffer.Length == 0)
                continue;
            vehiclesWithDispatch++;

            // Nur Fahrzeuge, die einem TRANSPORT-DEPOT gehoeren (Evakuierungs-/Gefangenentransporter gehoeren Notunterkunft/Gefaengnis)
            if (!m_OwnerLookup.TryGetComponent(vehicle, out var owner))
                continue;
            Entity depot = owner.m_Owner;
            if (!m_DepotLookup.HasComponent(depot))
                continue;

            m_Dispatch.TryGetDepotZoneId(depot, out int depotZoneId);
            bool depotOpen = m_Dispatch.IsDepotOpenForUnrestricted(depot);

            // Rueckwaerts: RemoveAt verschiebt die nachfolgenden Eintraege
            for (int i = buffer.Length - 1; i >= 0; i--)
            {
                Entity request = buffer[i].m_Request;

                // Keine Linien-Request (Evakuierung/Gefangenentransport/...): nicht unser Thema, nicht anfassen
                if (!m_RequestLookup.TryGetComponent(request, out var transportRequest))
                    continue;
                entries++;

                // m_Route ist die Linie. Eine reversed Request traegt dort das Fahrzeug/Depot (landet nie in einem Dispatch-Buffer,
                // Wache wie in FilterServiceDispatches) — und eine geloeschte Linie ist Vanillas Sache.
                Entity line = transportRequest.m_Route;
                if (!m_LineLookup.HasComponent(line))
                    continue;

                bool lineRestricted = m_AssignmentLookup.TryGetComponent(line, out var assignment) && assignment.IsRestrictionActive;
                int lineZoneId = lineRestricted ? assignment.m_AssignedZoneId : 0;

                if (DepotZoneRules.IsLineAllowedForDepot(lineRestricted, lineZoneId, depotZoneId, depotOpen))
                    continue;

                // Verstoss: der Eintrag darf die Fahrzeug-AI nicht erreichen
                buffer.RemoveAt(i);
                ReleaseRequestCount(vehicle, i);
                m_Dispatch.ReportStrippedVehicleDispatch(line, request);
                stripped++;

                if (IsDebugLogging) Mod.LogDebug($"[DepotZoneRetaskGuard] STRIP frame {frame} (&15={frame & 15}): vehicle {vehicle.Index} of depot {depot.Index} " +
                                                 $"(zone {depotZoneId}, open={depotOpen}) must not take line {line.Index} " +
                                                 $"({(lineRestricted ? $"restricted to zone {lineZoneId}" : "unrestricted")}), request {request.Index}");
            }
        }

        if (perf)
        {
            RecordPerf(tCompleted - tStart, Stopwatch.GetTimestamp() - tCompleted, vehicles.Length);
        }

        m_TotalEntries += entries;
        m_TotalStripped += stripped;
        m_WindowVehicles += vehiclesWithDispatch;
        m_WindowEntries += entries;
        m_WindowStripped += stripped;

        // Zusammenfassung je Fenster, nur wenn etwas zu sehen war (kein Dauer-Spam). Grundgesamtheit: stripped/entries.
        if (++m_RunsSinceLog >= LOG_WINDOW_RUNS)
        {
            if (IsDebugLogging && m_WindowEntries > 0)
            {
                Mod.LogDebug($"[DepotZoneRetaskGuard] frame {frame}: {m_WindowVehicles} vehicle(s) with dispatch, stripped {m_WindowStripped}/{m_WindowEntries} line-request entries " +
                             $"in the last {m_RunsSinceLog} runs (since load: {m_TotalStripped}/{m_TotalEntries})");
            }
            // V459.6: Perf-Zeile alle PERF_LOG_EVERY_WINDOWS Fenster, UNABHAENGIG von Eintraegen (der Normalfall "nichts zu strippen" ist genau der, dessen
            // Grundkosten interessieren). Grundgesamtheit: Laeufe im Fenster (m_RunsSinceLog) und Fahrzeuge je Lauf.
            if (IsDebugLogging && ++m_PerfWindows >= PERF_LOG_EVERY_WINDOWS)
            {
                m_PerfWindows = 0;
                LogPerf(frame);
                ResetPerfWindow(); // die Summen laufen ZWISCHEN den Perf-Zeilen weiter (PERF_LOG_EVERY_WINDOWS Fenster je Zeile)
            }
            m_RunsSinceLog = 0;
            m_WindowVehicles = 0;
            m_WindowEntries = 0;
            m_WindowStripped = 0;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // V459.6: AUFWANDS-KENNZAHLEN (nur Debug)
    // ═══════════════════════════════════════════════════════════════

    private void RecordPerf(long completeTicks, long scanTicks, int scanned)
    {
        m_WindowPerfRuns++;
        m_WindowCompleteTicks += completeTicks;
        if (completeTicks > m_WindowCompleteMaxTicks)
            m_WindowCompleteMaxTicks = completeTicks;
        m_WindowScanTicks += scanTicks;
        if (scanTicks > m_WindowScanMaxTicks)
            m_WindowScanMaxTicks = scanTicks;
        m_WindowScannedSum += scanned;
        if (scanned > m_WindowScannedMax)
            m_WindowScannedMax = scanned;
    }

    private void ResetPerfWindow()
    {
        m_WindowPerfRuns = 0;
        m_WindowCompleteTicks = 0;
        m_WindowCompleteMaxTicks = 0;
        m_WindowScanTicks = 0;
        m_WindowScanMaxTicks = 0;
        m_WindowScannedSum = 0;
        m_WindowScannedMax = 0;
    }

    private void LogPerf(uint frame)
    {
        // Grundgesamtheit = tatsaechlich GEMESSENE Laeufe (nicht LOG_WINDOW_RUNS * PERF_LOG_EVERY_WINDOWS: Debug-Logging kann mittendrin umgeschaltet werden)
        int runs = m_WindowPerfRuns;
        if (runs == 0)
            return;
        double toUs = 1_000_000.0 / Stopwatch.Frequency;
        double scannedAvg = (double)m_WindowScannedSum / runs;
        // Lesehilfe: complete = Wartezeit auf offene Jobs der angemeldeten Typen (s. OnUpdate), scan = 6 Lookup-Updates + ToEntityArray + Schleife ueber
        // alle Fahrzeuge. Frame-Budget bei 60 fps = 16667 us; der Guard laeuft nur alle 16 Frames. Max-Werte daneben, weil Mittelwerte Ausreisser verstecken.
        Mod.LogDebug($"[DepotZoneRetaskGuard] V459.6 perf frame {frame}: over {runs} runs: scanned {scannedAvg:F0} vehicles/run (max {m_WindowScannedMax}); " +
                     $"CompleteDependency avg {m_WindowCompleteTicks * toUs / runs:F0} us / max {m_WindowCompleteMaxTicks * toUs:F0} us; " +
                     $"scan avg {m_WindowScanTicks * toUs / runs:F0} us / max {m_WindowScanMaxTicks * toUs:F0} us");
    }

    /// <summary>
    /// Fuehrt PublicTransport/CargoTransport.m_RequestCount nach, wenn der Eintrag an <paramref name="removedIndex"/> entfernt wurde
    /// (DepotZoneRules.RequestCountAfterRemoval). Im Normalfall (frisch von TVDS angehaengter, noch nicht angenommener Eintrag) aendert
    /// sich nichts; nur ein bereits angenommener Eintrag senkt den Zaehler. Ohne diese Nachfuehrung bliebe der Zustand "Zaehler 1, Buffer
    /// leer" stehen: Vanillas Pfadsuche schliesst Fahrzeuge mit m_RequestCount &gt; 0 als Ursprung aus (TransportPathfindSetup.cs:145-160)
    /// und TVDS verwirft deren eigene reversed Request (ValidateReversed, TransportVehicleDispatchSystem.cs:268-273) — das Fahrzeug
    /// bekaeme bis zum Parken kein neues Umwidmen mehr. Der Modelltest (DZA5_Tests/RulesTest) zeigt die Verletzung der Invariante
    /// 0 &lt;= Zaehler &lt;= Eintraege ohne die Nachfuehrung.
    /// </summary>
    private void ReleaseRequestCount(Entity vehicle, int removedIndex)
    {
        // EntityManager statt Lookup: schliesst nur beim tatsaechlichen Zugriff die Jobs des Typs ab (EntityDataAccess.GetComponentData/
        // SetComponentData) und meldet nichts dauerhaft an. Im Normalfall (Zaehler unveraendert) bleibt es beim Lesen.
        // V459.6 (Kosten ehrlich): auch das LESEN wartet die Write-Fence von PublicTransport/CargoTransport ab (= Restlaufzeit offener Fahrzeug-AI-Jobs auf
        // diesem Typ, [ANNAHME: meist schon fertig]) — das passiert pro gestripptem Eintrag, nicht pro Lauf; SetComponentData wartet zusaetzlich die Read-Fences.
        if (EntityManager.HasComponent<Game.Vehicles.PublicTransport>(vehicle))
        {
            var publicTransport = EntityManager.GetComponentData<Game.Vehicles.PublicTransport>(vehicle);
            int updated = DepotZoneRules.RequestCountAfterRemoval(publicTransport.m_RequestCount, removedIndex);
            if (updated != publicTransport.m_RequestCount)
            {
                publicTransport.m_RequestCount = updated;
                EntityManager.SetComponentData(vehicle, publicTransport);
            }
        }

        if (EntityManager.HasComponent<Game.Vehicles.CargoTransport>(vehicle))
        {
            var cargoTransport = EntityManager.GetComponentData<Game.Vehicles.CargoTransport>(vehicle);
            int updated = DepotZoneRules.RequestCountAfterRemoval(cargoTransport.m_RequestCount, removedIndex);
            if (updated != cargoTransport.m_RequestCount)
            {
                cargoTransport.m_RequestCount = updated;
                EntityManager.SetComponentData(vehicle, cargoTransport);
            }
        }
    }
}
