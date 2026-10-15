// V427.7: VehicleSampleSystem — gesliced Fahrzeug-Sampling fuer Flow Rivers (Guide §6½-Bauplan).
// Liefert pro Edge: Gesamt-Fahrzeuge + Durchgangsverkehr-Anteil (Ziel-District != Edge-Districts),
// plus Ziel-Positions-Cluster (64m-Grid) fuer die Hotspot-Anzeige.
// ARCHITEKTUR: 1/16-UpdateFrame-Slicing (Vanilla-Muster CarNavigationSystem), Accumulate-then-Publish
// Double-Buffer (Publish nach jedem Vollzyklus = 16 Sim-Ticks) — Leser (FlowRiversSystem) greifen NUR
// auf die Published-Maps zu, via Reader/Writer-Handle-API nach SearchSystem-Muster.
// Read-only auf Vanilla-Daten, NULL Serialisierung, kein Save-Impact.
// Trailer-sicher per All=Game.Vehicles.Car (Trailer tragen kein Car; Guide §6½ E-2).
using Colossal.Serialization.Entities;   // Purpose
using Game;                              // GameSystemBase, GameMode
using Game.Areas;                        // CurrentDistrict, BorderDistrict
using Game.Common;                       // Owner, Deleted, Target
using Game.Net;                          // Road
using Game.Objects;                      // TripSource, OutsideConnection, Transform
using Game.Pathfind;                     // (nur Namespace-Konsistenz; PathElemente braucht dieses System nicht)
using Game.Simulation;                   // SimulationSystem, SimulationUtils, UpdateFrame
using Game.Vehicles;                     // Car, CarCurrentLane, ParkedCar
using Unity.Burst;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class VehicleSampleSystem : GameSystemBase
{
    private const int SLICE_COUNT = 16;        // Vanilla-Slicing (CarNavigationSystem: frameIndex % 16)
    public const float DEST_CELL_SIZE = 64f;  // Meter — Ziel-Cluster-Rasterung (V442.24: public — AggregateJob tastet das Umfeld-Fenster im selben Raster ab)
    // V442.19 (Zessons Testrunde 7 [3], "warum divergieren die Werte so oft?"): Der Publish war
    // ein ROHER 16-Tick-Schnappschuss — auf schwach befahrenen Edges springt der Durchgangs-
    // Anteil dann zwischen Zyklen wild (2 Fahrzeuge = 0%/50%/100%). Jetzt klingt die vorige
    // Published-Generation exponentiell nach (Zaehler UND Nenner gleichermassen — der Anteil
    // bleibt ein ehrlicher, nur zeitlich breiterer Quotient). Effektive Stichprobe ~x2, Edges
    // ohne Verkehr fallen in wenigen Zyklen unter die 0.5-Neutral-Schwelle (ThroughGoodnessOf).
    // Gilt fuer EdgeStats UND DestGrid (die Hotspots litten am selben Zyklus-Flackern).
    private const float PUBLISH_DECAY = 0.5f;
    private const float PUBLISH_EPSILON = 0.25f; // abgeklungene Reste unterhalb: Eintrag faellt raus (Map-Wachstums-Bremse)
    // V442.27 [T11-2]: EIGENER, traegerer Decay fuer das DestGrid. Hotspots beantworten "wo enden
    // Fahrten ueber die letzten Minuten" — Traegheit ist hier RICHTIG: die Cluster-Bildung ist
    // ein diskretes Verfahren (wer gruendet, wer tritt bei), und Stichproben-Rauschen zwischen
    // Zyklen kippte Cluster-Grenzen sichtbar (Zessons Testrunde 11: Fern-/Nah-Bild Sekunden
    // auseinander verschieden). 0.75 => effektive Stichprobe ~x4 (statt x2), Einschwingen ~4
    // Zyklen auf 68% (bei ~16 Sim-Ticks/Zyklus wenige Sekunden — und dank Warm-Sampling
    // s. FlowRiversSystem.UpdateSampleSystemEnabled ist das Grid beim Toggle laengst warm).
    // EdgeStats bleiben bei 0.5 (Modus 3 soll auf Verkehrs-Aenderungen reagieren).
    private const float GRID_DECAY = 0.75f;
    private const float GRID_EPSILON = 0.25f;
    // V442.19 (Zessons Testrunde 7 [3], Semantik-Luecke): Der District-Vergleich hat OHNE
    // gezeichnete Stadtteile keine Aussage (Ziel-District Null == Edge-Districts Null -> alles
    // "Zielverkehr", der Modus war in districtlosen Staedten strukturell gruen). Fallback:
    // Luftlinie Fahrzeug->Ziel — wer sein Ziel weiter als diese Schwelle entfernt hat, faehrt
    // hier mit hoher Wahrscheinlichkeit nur durch. [ANNAHME] 600m (~4-6 Bloecke) als Startwert;
    // kalibrierbar, sobald Zessons-Feedback aus dem Ingame-Bild vorliegt.
    private const float THROUGH_DEST_FAR = 600f;

    private SimulationSystem m_SimulationSystem;

    private ComponentLookup<CarCurrentLane> m_CarCurrentLaneLookup;
    private ComponentLookup<Owner> m_OwnerLookup;
    private ComponentLookup<Road> m_RoadLookup;
    private ComponentLookup<Target> m_TargetLookup;
    private ComponentLookup<CurrentDistrict> m_CurrentDistrictLookup;
    private ComponentLookup<BorderDistrict> m_BorderDistrictLookup;
    private ComponentLookup<Game.Objects.OutsideConnection> m_OutsideConnectionLookup;
    private ComponentLookup<Game.Objects.Transform> m_TransformLookup;
    // V442.25 [T9-3] (Zessons Testrunde 9 [3], Kern-Fund [SICHER]): Wirtschafts-Ziele
    // (Liefer-LKW, Kunden) zeigen auf die COMPANY-Entity — den MIETER im Gebaeude, ohne
    // Transform und ohne CurrentDistrict. Vanilla loest genau dafuer via PropertyRenter
    // auf das Gebaeude auf (Decomp CarNavigationSystem.cs:1257-1259, ebenso Human/Water/
    // Aircraft-Navigation). Ohne diese Aufloesung fehlte das GESAMTE Industrie-/Gewerbe-
    // Zielaufkommen im DestGrid (Testrunde-9-Bild: Gueterbahnhof markiert, das umtriebige
    // Industriegebiet daneben leer) und der Durchgangs-District-Vergleich lief unnoetig
    // in den Distanz-Fallback.
    private ComponentLookup<Game.Buildings.PropertyRenter> m_PropertyRenterLookup;

    private EntityQuery m_VehicleQuery;

    // Accumulate-Maps (werden ueber einen 16-Slice-Zyklus befuellt) + Published-Maps (Leser-Sicht).
    // EdgeStats: x = Fahrzeuge gesamt, y = davon Durchgangsverkehr.
    // DestGrid pro 64m-Zelle: x = Ziel-Zaehler, y = Summe der Ziel-Hoehen (y-Welt), z/w = Summe
    // der Ziel-Positionen RELATIV ZUR ZELLMITTE (Welt-x / Welt-z minus CellToWorldXZ(cell)).
    // Leser rechnet Zellmitte + zw/x = mittlere Position (echte Terrain-Hoehe statt geratenem
    // y=0; V442.27: exakter Schwerpunkt statt 64m-Zellmitte — vorher sass der Kern eines Assets
    // am Zellrand bis ~30m neben dem Asset).
    // V442.29 (Audit E1, FLOAT-PRAEZISION): vorher wurden ABSOLUTE Welt-Koordinaten summiert —
    // bei ~8000 Zielen/Zelle (Decay-Steady-State) x 7000m Kartenrand = 57M, jenseits der
    // 24-Bit-Mantisse (16.7M): jede Addition rundete auf ganze Meter. Zell-relative Offsets
    // liegen in [-32, 32] => Summen bleiben unter 300k, volle Praezision. Einziger Leser ist
    // der Hotspot-Block des AggregateJob (jede .zw-Lesestelle des Job-Felds m_DestGrid liegt
    // dort — Grep + Lesen); er rechnet die Zellmitte via DestCellPos wieder dazu — beidseitig
    // atomar umgestellt.
    private NativeParallelHashMap<Entity, float2> m_EdgeStatsAccum;
    private NativeParallelHashMap<Entity, float2> m_EdgeStatsPublished;
    private NativeParallelHashMap<int2, float4> m_DestGridAccum;
    private NativeParallelHashMap<int2, float4> m_DestGridPublished;
    // V442.26 [T10-1] (MESSEN STATT RATEN): Sample-Diagnose-Zaehler. Slots 0..2 = Accum
    // (0=Fahrzeuge mit Ziel, 1=davon ins DestGrid geschrieben, 2=davon via Mieter->Gebaeude
    // aufgeloest), Slots 3..5 = Published-Kopie des letzten VOLLZYKLUS (roh, bewusst OHNE
    // Decay — Beweiszahl, kein Anzeigewert). Testrunde 10 zeigte: ohne diese Zahlen ist
    // "die Aufloesung greift" ein Glaubenssatz — am Bild allein ist 'greift nicht' von
    // 'greift, wird aber spaeter gefiltert' nicht zu unterscheiden. Leser: AggregateJob
    // (Slots 102..104), racefrei ueber dieselbe Writer-Chain wie die Published-Maps.
    // V442.29 (finaler Run): Slot 6 = Accum OC-Ziele (Aussenverbindung), Slot 7 = Published-
    // Kopie — macht die Luecke Ziele-Grid deutbar (Rest = Ziele ohne Transform: Strassen-/
    // Knoten-Ziele von Wartungs-/Patrouillen-Fahrzeugen, korrekt nicht im Grid). Leser Slot 112.
    private NativeArray<float> m_SampleDiag;
    private const int SAMPLE_DIAG_SLOTS = 8;

    private JobHandle m_JobChain;   // deckt Sample-/Publish-Writer UND registrierte Leser
    private int m_LastSlice = -1;

    protected override void OnCreate()
    {
        base.OnCreate();

        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>();

        m_CarCurrentLaneLookup = GetComponentLookup<CarCurrentLane>(true);
        m_OwnerLookup = GetComponentLookup<Owner>(true);
        m_RoadLookup = GetComponentLookup<Road>(true);
        m_TargetLookup = GetComponentLookup<Target>(true);
        m_CurrentDistrictLookup = GetComponentLookup<CurrentDistrict>(true);
        m_BorderDistrictLookup = GetComponentLookup<BorderDistrict>(true);
        m_OutsideConnectionLookup = GetComponentLookup<Game.Objects.OutsideConnection>(true);
        m_TransformLookup = GetComponentLookup<Game.Objects.Transform>(true);
        m_PropertyRenterLookup = GetComponentLookup<Game.Buildings.PropertyRenter>(true); // V442.25 [T9-3]

        // Guide §6½ (E-6, Vanilla-Vorbild CarNavigationSystem): All=Car schliesst Trailer+Schienenfahrzeuge aus;
        // CarCurrentLane nur im Moving-Archetyp (impliziter Moving-Filter); TripSource = frisch gespawnt.
        m_VehicleQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new ComponentType[]
            {
                ComponentType.ReadOnly<Car>(),
                ComponentType.ReadOnly<CarCurrentLane>(),
                ComponentType.ReadOnly<UpdateFrame>(),
            },
            None = new ComponentType[]
            {
                ComponentType.ReadOnly<ParkedCar>(),
                ComponentType.ReadOnly<Deleted>(),
                ComponentType.ReadOnly<Game.Tools.Temp>(),
                ComponentType.ReadOnly<TripSource>(),
            },
        });

        m_EdgeStatsAccum = new NativeParallelHashMap<Entity, float2>(1024, Allocator.Persistent);
        m_EdgeStatsPublished = new NativeParallelHashMap<Entity, float2>(1024, Allocator.Persistent);
        m_DestGridAccum = new NativeParallelHashMap<int2, float4>(1024, Allocator.Persistent);
        m_DestGridPublished = new NativeParallelHashMap<int2, float4>(1024, Allocator.Persistent);
        m_SampleDiag = new NativeArray<float>(SAMPLE_DIAG_SLOTS, Allocator.Persistent); // V442.26 [T10-1]; V442.29: 8 Slots (OC-Zaehler)

        Enabled = false; // wird von FlowRiversSystem geschaltet (nur noetig bei ColorMode Durchgang / Hotspots)
    }

    // ================= Reader-API (SearchSystem-Muster: GetX(out deps) + AddReader) =================
    // Leser MUESSEN deps in ihren Schedule kombinieren UND ihren Handle via AddStatsReader zurueckmelden,
    // sonst racen die naechsten Sample-/Publish-Writer mit dem lesenden Job.

    public NativeParallelHashMap<Entity, float2> GetEdgeStats(out JobHandle dependencies)
    {
        dependencies = m_JobChain;
        return m_EdgeStatsPublished;
    }

    public NativeParallelHashMap<int2, float4> GetDestGrid(out JobHandle dependencies)
    {
        dependencies = m_JobChain;
        return m_DestGridPublished;
    }

    // V442.26 [T10-1]: Diagnose-Zaehler (Slots 3..5 = letzter Vollzyklus, s. Feld-Kommentar).
    // Gleiche Leser-Pflichten wie die Maps: deps kombinieren + AddStatsReader zurueckmelden.
    public NativeArray<float> GetSampleDiag(out JobHandle dependencies)
    {
        dependencies = m_JobChain;
        return m_SampleDiag;
    }

    public void AddStatsReader(JobHandle handle)
    {
        m_JobChain = JobHandle.CombineDependencies(m_JobChain, handle);
    }

    public static float2 CellToWorldXZ(int2 cell)
    {
        return (new float2(cell) + 0.5f) * DEST_CELL_SIZE;
    }

    // V442.29 (Audit E1): EINE Formel-Quelle fuer die exakte Ziel-Position einer Grid-Zelle —
    // Zellmitte + zell-relativer Mittelwert der Positions-Summen (Schreiber: SampleSliceJob).
    // Nenner = echter Zaehler (Published-Zellen tragen x >= GRID_EPSILON, nie 0; der Schutz
    // ist nur formal). [SELBSTKORREKTUR beim Pruef-Lauf V442.29]: der erste Wurf teilte durch
    // max(1, x) — bei DECAYTEN Zellen (x < 1) staucht das den Offset zur Zellmitte; im alten
    // Modell mit ABSOLUTEN Summen haette dieselbe Formel sogar eine halbierte Weltkoordinate
    // geliefert (nur unsichtbar, weil solche Zellen unter der 12%-Beitritts-Schwelle bleiben).
    public static float2 DestCellPos(int2 cell, float4 dest)
    {
        return CellToWorldXZ(cell) + dest.zw / math.max(1e-3f, dest.x);
    }

    // V442.29 (Audit C1): PUBLISH-GENERATION — zaehlt jeden abgeschlossenen Sample-Vollzyklus
    // (Main-Thread, VOR dem Schedule des PublishJob inkrementiert => racefrei lesbar). Leser
    // (FlowRiversSystem) rechnet die Ziel-Hotspots nur neu, wenn seit dem letzten Lauf eine
    // NEUE Generation publiziert wurde — Kamera-/Zoom-Rebuilds ohne neue Daten kopieren den
    // vorigen Hotspot-Stand (kein Springen der Wolken beim Zoomen).
    public int PublishGeneration => m_PublishGeneration;
    private int m_PublishGeneration;

    // ================= Lifecycle (Guide Schritt 6 / P2-Load-Matrix) =================

    // V457.1.5: Cleanup ergaenzt — Job-Completion bei jedem Purpose (E1-1 Crash-Klasse).
    protected override void OnGamePreload(Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        {
            m_JobChain.Complete();
            if (m_EdgeStatsAccum.IsCreated) m_EdgeStatsAccum.Clear();
            if (m_EdgeStatsPublished.IsCreated) m_EdgeStatsPublished.Clear();
            if (m_DestGridAccum.IsCreated) m_DestGridAccum.Clear();
            if (m_DestGridPublished.IsCreated) m_DestGridPublished.Clear();
            if (m_SampleDiag.IsCreated) for (int i = 0; i < SAMPLE_DIAG_SLOTS; i++) m_SampleDiag[i] = 0f; // V442.26
            m_LastSlice = -1;
            m_PublishGeneration++; // V442.29: geleerte Maps = neue Datenlage fuer die Leser
        }
    }

    protected override void OnStopRunning()
    {
        base.OnStopRunning();
        // Enable-Toggle-Hygiene: halber Accum-Zyklus + alte Published-Daten wuerden beim Re-Enable
        // als veralteter Zustand aufblitzen — alles verwerfen, naechster Vollzyklus liefert frisch.
        // Leser (FlowRiversSystem, ColorMode Durchgang/Hotspots) muessen leere Maps eh vertragen.
        m_JobChain.Complete();
        if (m_EdgeStatsAccum.IsCreated) m_EdgeStatsAccum.Clear();
        if (m_EdgeStatsPublished.IsCreated) m_EdgeStatsPublished.Clear();
        if (m_DestGridAccum.IsCreated) m_DestGridAccum.Clear();
        if (m_DestGridPublished.IsCreated) m_DestGridPublished.Clear();
        if (m_SampleDiag.IsCreated) for (int i = 0; i < SAMPLE_DIAG_SLOTS; i++) m_SampleDiag[i] = 0f; // V442.26
        m_LastSlice = -1;
        m_PublishGeneration++; // V442.29: s. OnGamePreload
    }

    protected override void OnDestroy()
    {
        m_JobChain.Complete();
        if (m_EdgeStatsAccum.IsCreated) m_EdgeStatsAccum.Dispose();
        if (m_EdgeStatsPublished.IsCreated) m_EdgeStatsPublished.Dispose();
        if (m_DestGridAccum.IsCreated) m_DestGridAccum.Dispose();
        if (m_DestGridPublished.IsCreated) m_DestGridPublished.Dispose();
        if (m_SampleDiag.IsCreated) m_SampleDiag.Dispose(); // V442.26
        base.OnDestroy();
    }

    protected override void OnUpdate()
    {
        // Ein Slice pro Sim-Tick (bei Pause rueckt frameIndex nicht vor -> gleicher Slice wuerde doppelt
        // gezaehlt werden; deshalb Slice-Wechsel-Gate — Sampling friert bei Pause automatisch ein, P1-konform).
        int slice = (int)(m_SimulationSystem.frameIndex % SLICE_COUNT);
        if (slice == m_LastSlice)
            return;
        // V441.33 (WRAP-FESTER PUBLISH-TRIGGER, ersetzt "ist es der letzte Slice?"):
        // Der Publish haing bisher an slice == SLICE_COUNT-1. Das setzt voraus, dass JEDER Slice
        // genau einmal gesehen wird — was nicht garantiert ist: laeuft die Simulation schneller
        // als der Renderer (hohe Spielgeschwindigkeit, Framedrop), springt frameIndex um mehr als
        // eins und Slices werden UEBERSPRUNGEN. Erwischt es den letzten, faellt der Publish ganz
        // aus: die Leser sehen weiter die alten Werte, und der Accumulator sammelt ueber MEHRERE
        // Zyklen weiter, statt einen sauberen Zyklus abzubilden.
        // Jetzt wird nicht auf einen bestimmten Slice geprueft, sondern auf den UMLAUF des
        // Zaehlers — der ist unabhaengig davon, welche und wie viele Slices dazwischen fehlen:
        //   normal   15 -> 0 : 0 < 15  -> Publish
        //   Sprung   13 -> 2 : 2 < 13  -> Publish (14, 15, 0, 1 uebersprungen)
        //   Erstlauf -1      : kein Publish (es gab noch keinen Zyklus)
        // Der Datenverlust der uebersprungenen Slices bleibt (er ist unvermeidbar, wenn die Sim
        // vorlaeuft), aber er verfaelscht nur noch die Stichprobe EINES Zyklus statt die
        // Zyklus-Grenze selbst zu zerstoeren — und die Leser konsumieren ohnehin Verhaeltnisse.
        bool cycleDone = m_LastSlice >= 0 && slice < m_LastSlice;
        m_LastSlice = slice;

        m_VehicleQuery.ResetFilter();
        m_VehicleQuery.SetSharedComponentFilter(new UpdateFrame((uint)slice));
        NativeArray<Entity> vehicles = m_VehicleQuery.ToEntityArray(Allocator.TempJob);
        // Der Leerlauf-Ausstieg muss denselben Trigger benutzen: ist der Umlauf-Slice zufaellig
        // leer, darf er den Publish NICHT verschlucken (sonst waere der Fix an dieser Stelle
        // wieder ausgehebelt).
        if (vehicles.Length == 0 && !cycleDone)
        {
            vehicles.Dispose();
            return;
        }

        // H1: Lookups vor JEDEM Schedule refreshen (zieht Sim-Write-Dependencies in base.Dependency)
        m_CarCurrentLaneLookup.Update(ref CheckedStateRef);
        m_OwnerLookup.Update(ref CheckedStateRef);
        m_RoadLookup.Update(ref CheckedStateRef);
        m_TargetLookup.Update(ref CheckedStateRef);
        m_CurrentDistrictLookup.Update(ref CheckedStateRef);
        m_BorderDistrictLookup.Update(ref CheckedStateRef);
        m_OutsideConnectionLookup.Update(ref CheckedStateRef);
        m_TransformLookup.Update(ref CheckedStateRef);
        m_PropertyRenterLookup.Update(ref CheckedStateRef); // V442.25 [T9-3]

        JobHandle sampleHandle = new SampleSliceJob
        {
            m_Vehicles = vehicles,
            m_CarCurrentLaneLookup = m_CarCurrentLaneLookup,
            m_OwnerLookup = m_OwnerLookup,
            m_RoadLookup = m_RoadLookup,
            m_TargetLookup = m_TargetLookup,
            m_CurrentDistrictLookup = m_CurrentDistrictLookup,
            m_BorderDistrictLookup = m_BorderDistrictLookup,
            m_OutsideConnectionLookup = m_OutsideConnectionLookup,
            m_TransformLookup = m_TransformLookup,
            m_PropertyRenterLookup = m_PropertyRenterLookup, // V442.25 [T9-3]
            m_EdgeStatsAccum = m_EdgeStatsAccum,
            m_DestGridAccum = m_DestGridAccum,
            m_SampleDiag = m_SampleDiag, // V442.26 [T10-1]
        }.Schedule(JobHandle.CombineDependencies(base.Dependency, m_JobChain)); // m_JobChain: wartet auf Leser!

        JobHandle chainEnd = sampleHandle;

        // Vollzyklus abgeschlossen -> publizieren (Swap per Copy, dann Accum leeren)
        // V441.33: wrap-fest statt slice-spezifisch (Herleitung s. oben)
        if (cycleDone)
        {
            m_PublishGeneration++; // V442.29: neue Generation (Main-Thread, vor dem Schedule)
            chainEnd = new PublishJob
            {
                m_EdgeStatsAccum = m_EdgeStatsAccum,
                m_EdgeStatsPublished = m_EdgeStatsPublished,
                m_DestGridAccum = m_DestGridAccum,
                m_DestGridPublished = m_DestGridPublished,
                m_SampleDiag = m_SampleDiag, // V442.26 [T10-1]
            }.Schedule(sampleHandle);
        }

        base.Dependency = chainEnd;
        m_JobChain = chainEnd;
    }

    // ================= Jobs =================

    // V442.29 (finaler Run, SEMANTIK BEWUSST FESTGEHALTEN — was das DestGrid misst):
    //  * Gezaehlt wird jedes FAHRENDE Car mit Target (Query: Car + CarCurrentLane, ohne
    //    ParkedCar/TripSource) einmal je Vollzyklus (16 Sim-Ticks). Ein Ziel sammelt damit
    //    FAHRZEUG-ZYKLEN: eine lange Fahrt zaehlt ueber mehr Zyklen als eine kurze — das Grid
    //    misst "erzeugte Netzlast je Ziel" (Aufkommen x Fahrzeit), nicht Ankuenfte je Stunde.
    //    Fuer ein Verkehrs-Tool ist das die ehrlichere Groesse (ein Ziel, das lange Fahrten
    //    erzeugt, belastet das Netz mehr); Absicht, kein Zufall.
    //  * "Ziel" = Target.m_Target des Fahrzeugs: PersonalCar traegt das Cim-Ziel (Gebaeude,
    //    Decomp PersonalCarAISystem.cs:604), Liefer-LKW/Kunden die Company (-> PropertyRenter ->
    //    Gebaeude, V442.25), Service-Fahrzeuge ihr Einsatz-Gebaeude, Depot-Rueckfahrten das
    //    DEPOT (Bus-/Muell-/Taxi-Depots erscheinen damit ehrlich als Ziel-Magnete — dort enden
    //    viele Fahrten), Linien-Busse den Waypoint (kein Transform -> nicht im Grid, korrekt).
    //  * NICHT im Grid: Aussenverbindungen (Kartenrand-Ausreise, s. V442.19-Polish [B]) und
    //    Ziele ohne Transform (Strassen-/Knoten-Ziele von Patrouille/Wartung — verteiltes
    //    Rauschen, kein Magnet). Beweiszahlen je Zyklus: Ziele/Grid/OC/Mieter (m_SampleDiag).
    //  * ZUKUNFTSOPTIONEN (notiert, nicht gebaut): QUELL-Hotspots ueber TripSource-Entities beim
    //    Spawn (der Feature-Zwilling "wo starten die Fahrten"); Grid-Historie in den Vanilla-
    //    Zeitfenstern (dann faellt das Rueckschau-Gate); Hover-Tooltip je Wolke (Raycast ->
    //    Binding) — alles eigene Runden nach 3.1.
    [BurstCompile]
    private struct SampleSliceJob : IJob
    {
        [ReadOnly][DeallocateOnJobCompletion] public NativeArray<Entity> m_Vehicles;
        [ReadOnly] public ComponentLookup<CarCurrentLane> m_CarCurrentLaneLookup;
        [ReadOnly] public ComponentLookup<Owner> m_OwnerLookup;
        [ReadOnly] public ComponentLookup<Road> m_RoadLookup;
        [ReadOnly] public ComponentLookup<Target> m_TargetLookup;
        [ReadOnly] public ComponentLookup<CurrentDistrict> m_CurrentDistrictLookup;
        [ReadOnly] public ComponentLookup<BorderDistrict> m_BorderDistrictLookup;
        [ReadOnly] public ComponentLookup<Game.Objects.OutsideConnection> m_OutsideConnectionLookup;
        [ReadOnly] public ComponentLookup<Game.Objects.Transform> m_TransformLookup;
        [ReadOnly] public ComponentLookup<Game.Buildings.PropertyRenter> m_PropertyRenterLookup; // V442.25 [T9-3]

        public NativeParallelHashMap<Entity, float2> m_EdgeStatsAccum;
        public NativeParallelHashMap<int2, float4> m_DestGridAccum;
        public NativeArray<float> m_SampleDiag; // V442.26 [T10-1]: Accum-Zaehler Slots 0..2

        public void Execute()
        {
            for (int i = 0; i < m_Vehicles.Length; i++)
            {
                Entity vehicle = m_Vehicles[i];
                if (!m_CarCurrentLaneLookup.TryGetComponent(vehicle, out CarCurrentLane currentLane))
                    continue;
                if (!m_OwnerLookup.TryGetComponent(currentLane.m_Lane, out Owner laneOwner))
                    continue;
                Entity edge = laneOwner.m_Owner;
                if (!m_RoadLookup.HasComponent(edge))
                    continue; // nur STRASSEN-Owner (Road-Komponente): Gleise/Wege/Zaeune raus.
                // V442.30 (Kommentar-Korrektur, Kommentar != Code): die alte Zeile "Node-Lanes nicht
                // doppelt zaehlen — nur Strassen-Edges" war falsch — Road-NODES tragen ebenfalls Road
                // (RiverIterator.Iterate: HasComponent<Road> && HasComponent<Node> => ProcessNode),
                // ein Fahrzeug im Kreuzungsinneren zaehlt also auf den NODE (jedes Fahrzeug genau
                // einmal, Edge ODER Node — die Absicht "nicht doppelt" stimmt, "nur Edges" nicht).
                // Konsumenten: Modus 3 liest EdgeStats je EDGE (Node-Eintraege ungelesen, harmlos);
                // der Bulge-Vorfilter (AggregateJob) filtert Nodes am fehlenden Curve-Lookup.

                // Durchgangsverkehr: Ziel-District vs. Edge-Districts (BorderDistrict links/rechts).
                // Kein Target -> als Zielverkehr zaehlen (konservativ; selten). OutsideConnection-Ziel -> Durchgang.
                // V442.19 (Semantik-Doku, Zessons' "was ist ueberhaupt gemeint?"): Der Modus zeigt
                // ZIEL-FREMDEN Verkehr — Fahrzeuge, deren Ziel NICHT am befahrenen Ort liegt. Die
                // QUELLE ist bei fahrenden Autos nicht mehr verfuegbar (TripSource nur beim Spawn,
                // wird im Query excluded) — "echter" Durchgang (weder Quelle noch Ziel) ist damit
                // prinzipiell nicht messbar; Ziel-fremd ist die ehrliche Naeherung.
                float through = 0f;
                if (m_TargetLookup.TryGetComponent(vehicle, out Target target) && target.m_Target != Entity.Null)
                {
                    m_SampleDiag[0] += 1f; // V442.26: Fahrzeuge mit Ziel (Zyklus-Grundgesamtheit)
                    // V442.25 [T9-3]: MIETER->GEBAEUDE-Aufloesung, EINE Stufe wie Vanilla
                    // (CarNavigationSystem.cs:1257-1259) — alle Konsumenten darunter (OC-Check,
                    // District-Vergleich, Distanz-Fallback, DestGrid) lesen das aufgeloeste Ziel.
                    // OutsideConnections sind nie PropertyRenter -> dort bleibt destEntity identisch.
                    Entity destEntity = target.m_Target;
                    if (m_PropertyRenterLookup.TryGetComponent(destEntity, out Game.Buildings.PropertyRenter renter)
                        && renter.m_Property != Entity.Null)
                    {
                        destEntity = renter.m_Property;
                        m_SampleDiag[2] += 1f; // V442.26: via Mieter->Gebaeude aufgeloest
                    }
                    if (m_OutsideConnectionLookup.HasComponent(destEntity))
                    {
                        through = 1f;
                        m_SampleDiag[6] += 1f; // V442.29: OC-Ziel (Aussenverbindung) — Beweiszahl fuer die Grid-Luecke
                    }
                    // V427.8 (Review-F1): NUR werten, wenn das Ziel eine CurrentDistrict-Komponente TRAEGT.
                    // Gebaeude AUSSERHALB jedes Districts tragen die Komponente mit m_District=Null und
                    // laufen weiter durch den Vergleich.
                    // V442.19: Hat der District-Vergleich KEINE Aussage (Ziel districtlos UND Edge
                    // districtlos — der Normalfall in Staedten ohne gezeichnete Stadtteile, der Modus
                    // war dort strukturell komplett gruen), entscheidet die Luftlinie Fahrzeug->Ziel
                    // (THROUGH_DEST_FAR). Ziele ohne CurrentDistrict-Komponente (Lane-/Node-Ziele,
                    // V427.8 liess sie konservativ bei 0) laufen jetzt ebenfalls in den Distanz-
                    // Fallback — Transform vorausgesetzt, sonst weiter konservativ 0.
                    else
                    {
                        bool hasCd = m_CurrentDistrictLookup.TryGetComponent(destEntity, out CurrentDistrict cd); // V442.25: aufgeloestes Ziel — Companies tragen kein CurrentDistrict, ihr Gebaeude schon
                        Entity left = Entity.Null, right = Entity.Null;
                        if (m_BorderDistrictLookup.TryGetComponent(edge, out BorderDistrict bd))
                        {
                            left = bd.m_Left;
                            right = bd.m_Right;
                        }
                        bool districtVerdictExists = hasCd && (cd.m_District != Entity.Null || left != Entity.Null || right != Entity.Null);
                        if (districtVerdictExists)
                        {
                            through = (cd.m_District != left && cd.m_District != right) ? 1f : 0f;
                        }
                        else if (m_TransformLookup.TryGetComponent(destEntity, out Game.Objects.Transform destT) // V442.25: aufgeloestes Ziel
                            && m_TransformLookup.TryGetComponent(vehicle, out Game.Objects.Transform vehT)
                            && math.all(math.isfinite(destT.m_Position)) && math.all(math.isfinite(vehT.m_Position)))
                        {
                            through = math.distance(destT.m_Position.xz, vehT.m_Position.xz) > THROUGH_DEST_FAR ? 1f : 0f;
                        }
                    }

                    // Ziel-Hotspot-Cluster (64m-Grid) — nur wenn das Ziel eine ENDLICHE Position hat
                    // (V427.10: NaN/Inf aus gemoddeten Objekten wuerde als int.MinValue-Zelle das Grid vergiften).
                    // V442.19-Polish [B] (Zessons' Skalierungs-Pruefstand): OutsideConnection-Ziele
                    // NICHT ins Grid — die Autobahn-Ausgaenge am Kartenrand sammeln sonst den
                    // gesamten Ausreise-Verkehr, dominieren maxMass und druecken alle ECHTEN
                    // innerstaedtischen Magnete unter die Relativ-Schwellen ("Hotspot Stadtausgang"
                    // ist trivial — fuer Aussenverkehr gibt es den Durchgangs-Modus).
                    // V442.25 [T9-3]: destEntity statt target.m_Target — erst die Mieter->Gebaeude-
                    // Aufloesung bringt Industrie-/Gewerbe-Ziele (Company-Entities ohne Transform)
                    // ueberhaupt ins Grid; vorher fehlte dieses Aufkommen KOMPLETT.
                    if (!m_OutsideConnectionLookup.HasComponent(destEntity)
                        && m_TransformLookup.TryGetComponent(destEntity, out Game.Objects.Transform transform)
                        && math.all(math.isfinite(transform.m_Position)))
                    {
                        int2 cell = (int2)math.floor(transform.m_Position.xz / DEST_CELL_SIZE);
                        m_DestGridAccum.TryGetValue(cell, out float4 dest);
                        // Indexer-Setter: Vanilla-Beleg HouseholdFindPropertySystem.cs:638
                        // V442.27: + exakte Positions-Summen fuer den Schwerpunkt
                        // V442.29 (Audit E1): ZELL-RELATIV (Offset zur Zellmitte, s. Feld-Kommentar) —
                        // Leser rechnet CellToWorldXZ(cell) + zw/x (DestCellPos).
                        float2 rel = transform.m_Position.xz - CellToWorldXZ(cell);
                        m_DestGridAccum[cell] = dest + new float4(1f, transform.m_Position.y, rel.x, rel.y);
                        m_SampleDiag[1] += 1f; // V442.26: im DestGrid gelandet (Luecke zu Slot 0 = OC-Ziele [Slot 6] + Ziele ohne Transform: Strassen-/Knoten-Ziele von Wartungs-/Patrouillen-Fahrzeugen — Parkplaetze sind es NICHT, PersonalCar traegt das Cim-Ziel, Decomp PersonalCarAISystem.cs:604)
                    }
                }

                m_EdgeStatsAccum.TryGetValue(edge, out float2 stats);
                m_EdgeStatsAccum[edge] = stats + new float2(1f, through);
            }
        }
    }

    [BurstCompile]
    private struct PublishJob : IJob
    {
        public NativeParallelHashMap<Entity, float2> m_EdgeStatsAccum;
        public NativeParallelHashMap<Entity, float2> m_EdgeStatsPublished;
        public NativeParallelHashMap<int2, float4> m_DestGridAccum;
        public NativeParallelHashMap<int2, float4> m_DestGridPublished;
        public NativeArray<float> m_SampleDiag; // V442.26 [T10-1]

        public void Execute()
        {
            // V442.19 (Anti-Divergenz, Herleitung an PUBLISH_DECAY): neue Generation = frischer
            // Zyklus + exponentiell nachklingende Vor-Generation. Zaehler und Nenner klingen
            // GLEICH ab — der Durchgangs-Anteil bleibt ein unverzerrter (nur zeitlich breiterer)
            // Quotient; Reste unter PUBLISH_EPSILON fallen raus (Neutral-Schwelle 0.5 in
            // ThroughGoodnessOf uebernimmt den Rest).
            NativeKeyValueArrays<Entity, float2> oldEdge = m_EdgeStatsPublished.GetKeyValueArrays(Allocator.Temp);
            m_EdgeStatsPublished.Clear();
            NativeKeyValueArrays<Entity, float2> edgePairs = m_EdgeStatsAccum.GetKeyValueArrays(Allocator.Temp);
            for (int i = 0; i < edgePairs.Length; i++)
                m_EdgeStatsPublished.TryAdd(edgePairs.Keys[i], edgePairs.Values[i]);
            edgePairs.Dispose();
            for (int i = 0; i < oldEdge.Length; i++)
            {
                float2 decayed = oldEdge.Values[i] * PUBLISH_DECAY;
                if (decayed.x < PUBLISH_EPSILON)
                    continue;
                if (m_EdgeStatsPublished.TryGetValue(oldEdge.Keys[i], out float2 cur))
                    m_EdgeStatsPublished[oldEdge.Keys[i]] = cur + decayed;
                else
                    m_EdgeStatsPublished.TryAdd(oldEdge.Keys[i], decayed);
            }
            oldEdge.Dispose();
            m_EdgeStatsAccum.Clear();

            // V442.27: eigener, traegerer Decay (GRID_DECAY, Herleitung an der Konstante) — alle
            // vier Komponenten (Zaehler + drei Positions-Summen) klingen GLEICH ab => Mittelwerte
            // (yzw/x) bleiben unverzerrt, nur zeitlich breiter.
            NativeKeyValueArrays<int2, float4> oldGrid = m_DestGridPublished.GetKeyValueArrays(Allocator.Temp);
            m_DestGridPublished.Clear();
            NativeKeyValueArrays<int2, float4> gridPairs = m_DestGridAccum.GetKeyValueArrays(Allocator.Temp);
            for (int i = 0; i < gridPairs.Length; i++)
                m_DestGridPublished.TryAdd(gridPairs.Keys[i], gridPairs.Values[i]);
            gridPairs.Dispose();
            for (int i = 0; i < oldGrid.Length; i++)
            {
                float4 decayed = oldGrid.Values[i] * GRID_DECAY;
                if (decayed.x < GRID_EPSILON)
                    continue;
                if (m_DestGridPublished.TryGetValue(oldGrid.Keys[i], out float4 cur))
                    m_DestGridPublished[oldGrid.Keys[i]] = cur + decayed;
                else
                    m_DestGridPublished.TryAdd(oldGrid.Keys[i], decayed);
            }
            oldGrid.Dispose();
            m_DestGridAccum.Clear();

            // V442.26 [T10-1]: Zaehler-Publish — roher Vollzyklus-Stand (bewusst OHNE Decay,
            // Beweiszahl), danach Accum nullen fuer den naechsten Zyklus.
            m_SampleDiag[3] = m_SampleDiag[0];
            m_SampleDiag[4] = m_SampleDiag[1];
            m_SampleDiag[5] = m_SampleDiag[2];
            m_SampleDiag[7] = m_SampleDiag[6]; // V442.29: OC-Ziele
            m_SampleDiag[0] = 0f;
            m_SampleDiag[1] = 0f;
            m_SampleDiag[2] = 0f;
            m_SampleDiag[6] = 0f;
        }
    }
}
