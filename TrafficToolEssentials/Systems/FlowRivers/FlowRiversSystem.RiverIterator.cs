// V441.10 (PARTIAL-SPLIT, workspace/2026-07-23/Monolith_Review_Report.md §E): QUELLE —
// RiverIterator (Pass 1 — bis V442.36 als Quadtree-Pass 1a/1b, seit V442.37 parallel je Kandidat: Edge-Baender, ProcessNode-Datenerhebung Phase A +
// ConnGroup-Buendelung + sharePre/connWidthPre-Kette, TryAddBand, BlendSpeedVolume).
// V442.1 (RUECKBAU Phase 1/2a): Der V430-V441-Sankey-Treiber (Faecher-Slots, Phase B/C,
// TryBuildConnectionCurve, AssignFanSlots + verwaiste Shift-Helfer) ist nach dem Ingame-
// Beweis des Mouth-Loft-Layers (Testrunde 1) ENTFERNT — die Kreuzungs-Emission liegt in
// FlowRiversSystem.RiverIterator.Loft.cs (EmitLoftBands). Referenz des alten Pfads:
// Zessons-Backup V441.104.
// REINE VERSCHIEBUNG aus FlowRiversSystem.cs (V441.9-Stand), byte-identisch inkl. aller
// den Beweis-Kommentaren; Formel-Quellen/Konstanten/Structs liegen in FlowRiversSystem.cs
// (partial class — Sichtbarkeit unveraendert). Schnitt-Beweis: Byte-Partition + Build 0/0.
using C2VM.TrafficToolEssentials.Components; // V427.4: CustomTrafficLights (Feature 3 — Green-Wave-Overlay)
using Colossal.Mathematics;              // Bezier4x3, Bounds2, MathUtils
using Game;                              // GameSystemBase, GameMode
using Game.Common;                       // QuadTreeBoundsXZ (!), Updated, Deleted
using Game.Net;                          // Road, Curve, Composition, Edge, SearchSystem
using Game.Prefabs;                      // NetCompositionData, CompositionFlags
using Game.Rendering;                    // OverlayRenderSystem, CameraUpdateSystem
using Game.Simulation;                   // TimeSystem, SimulationSystem
using Game.Tools;                        // Temp
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRiversSystem
{
    // (Bis V442.36: BEIDE Tree-Iterator-Interfaces wie alle Vanilla-Iteratoren, GAP-03.)
    // V442.37 (AGG-SPLIT, Zessons: "Kamerabewegung darf das System nicht unter Beschuss nehmen"):
    // Der Iterator laeuft NICHT mehr ueber den Quadtree. Den Tree-Walk macht CandidateCollectJob
    // (leicht: Cull/Filter/Fokus-Sortierung), die Arbeit je Entity laeuft PARALLEL in FlowIterateJob
    // (IJobParallelForBatch, eine Iterator-Kopie je Batch mit batch-lokalen Temp-Containern) ueber
    // IterateEntity(); den Merge der Ergebnisse (Budgets in Fokus-Ordnung) macht AggregateFlowJob.
    // Beide Tree-Interfaces, Intersect() und die Nahfeld/Skip-Felder sind damit entfallen
    // (Compiler-Beweis). Design: workspace/2026-08-19/V442_37_Agg_Split_Design.md.
    // V442.0: partial — der Mouth-Loft-Treiber (EmitLoftBands) lebt in einer eigenen Datei
    // (FlowRiversSystem.RiverIterator.Loft.cs), damit der neue Kreuzungs-Layer klar vom
    // V441-Bestand getrennt bleibt (Rueckbau-Runde loescht dann Bestand, nicht Vermischtes).
    private partial struct RiverIterator
    {
        public float4 m_TimeFactors;
        public FlowRiversOptions m_Options;   // V427.1
        public NativeList<RawBand> m_RawBands; // V427.6: Roh-Baender; V442.37: BATCH-lokal (FlowIterateJob, Allocator.Temp), je Item geleert und in den Pass-1-Stream geschrieben
        public ComponentLookup<Road> m_RoadLookup;
        public ComponentLookup<Curve> m_CurveLookup;
        public ComponentLookup<Composition> m_CompositionLookup;
        public ComponentLookup<NetCompositionData> m_PrefabCompositionData;
        public ComponentLookup<Game.Prefabs.PrefabRef> m_PrefabRefLookup;     // V441.36
        public ComponentLookup<Game.Prefabs.NetLaneData> m_NetLaneDataLookup; // V441.36
        public ComponentLookup<Deleted> m_DeletedLookup;
        public ComponentLookup<Temp> m_TempLookup;
        public ComponentLookup<Game.Net.Pollution> m_PollutionLookup; // V427.4
        public ComponentLookup<Edge> m_EdgeLookup; // V427.4: Feature 3
        public ComponentLookup<Game.Net.EdgeGeometry> m_EdgeGeometryLookup; // V442.32: GW-Wellenlinie
        public NativeList<GwSegment> m_GwOut; // V442.32: GW-Wellenlinien-Segmente (Back-Puffer des Agg-Jobs)
        // V442.33: Korridor-Gruppe je Edge (0 = kein Korridor), Job-lokal (Temp, s. AggregateFlowJob.Execute) —
        // Edge-Pfad UND Node-Uebergaenge fragen dieselbe Zelle: jede Edge wird genau EINMAL durch die Ketten
        // gewalkt (vorher zusaetzlich 2 Walks je Arm je Node = ~3x die Kosten, jeder Walk bis 16 Segmente).
        // V443.38: uint2 — x = Gruppe, y = Richtungs-Hint + 1 (0/1/2 fuer -1/0/+1, s. GwEdgeGroup).
        public NativeParallelHashMap<Entity, uint2> m_GwEdgeGroupCache;
        public ComponentLookup<CustomTrafficLights> m_CustomTrafficLightsLookup; // V427.4: Feature 3
        // V427.6: per-Lane-Aggregation
        public BufferLookup<Game.Net.SubLane> m_SubLaneLookup;
        public ComponentLookup<EdgeLane> m_EdgeLaneLookup;
        public ComponentLookup<MasterLane> m_MasterLaneLookup;
        public ComponentLookup<LaneFlow> m_LaneFlowLookup;
        public NativeParallelHashMap<Entity, float2> m_EdgeStats; // V427.7: x=gesamt, y=Durchgang
        // (V427.13 Nahfeld-zuerst-Zweipass m_SkipBounds/m_UseSkip: V442.37 entfallen — die Fokus-Ordnung
        // kommt jetzt aus der Kandidaten-Sortierung in CandidateCollectJob.)
        // V427.9: Kreuzungs-Split
        public ComponentLookup<Game.Net.Node> m_NodeLookup;
        public ComponentLookup<Game.Net.NodeLane> m_NodeLaneLookup;
        public ComponentLookup<Game.Net.Elevation> m_ElevationLookup;
        public ComponentLookup<Game.Net.CarLane> m_CarLaneLookup; // V427.11
        public BufferLookup<Game.Net.ConnectedEdge> m_ConnectedEdgeLookup; // V427.16
        public ComponentLookup<Game.Net.Lane> m_LaneLookup; // V427.19
        // V427.21 (C1): RoadArmCount()-Cache — lief bisher 2x/Edge (Start+End) UND je gemeinsamem Node
        // einmal pro anliegender Edge komplett neu (ConnectedEdge-Walk + Lookups). Job-lokal (Temp);
        // V442.37: BATCH-lokal — FlowIterateJob erzeugt ihn je Batch und disposed ihn am Batch-Ende
        // (Cache-Treffer nur innerhalb eines Batches; die Fokus-Sortierung haelt raeumliche Nachbarn zusammen).
        public NativeParallelHashMap<Entity, int> m_ArmCountCache;
        // V427.22 (P4): Diagnose-Netz (debug-gated Log, Mod.IsDebugLoggingEnabled, s. FlowRiversSystem.
        // OnUpdate-Stats-Log) — zaehlt drei ProcessNode-Ausschlussgruende, die RunGapDiagnostics() (reine
        // Edge-Ebene) nicht abdeckt (Trace H4(d1)). V442.37: die Zaehler leben je Batch-Kopie — ExportDiag
        // (Batch-Ende) -> ImportDiagAdd (Merge in AggregateFlowJob) -> persistenter Job-Output m_DiagStats.
        public int m_DiagNodesSkippedBudget;   // (a) Node komplett uebersprungen: C2-Budget-Guard
        public int m_DiagConnectorArmMiss;     // (b) Connector-Lane ohne Arm-Zuordnung (Exact+Fallback beide fehlgeschlagen)
        public int m_DiagUTurnGuardDropped;    // (c) Fahrtbeziehung durch U-Turn-Guard (Quelle==Ziel-Arm) verworfen
        // V427.23b: Telemetrie der NEUEN Degradationspfade dieser Runde (Sweep W5-3) — macht die
        // [ANNAHME]-Haeufigkeiten (Extremfall-Quote, Fallback-Quote, W3-Relevanz) im Test messbar.
        public int m_DiagTrimmExtreme;         // (d) Edge-Band im Extremfall als gerades Anker-Stueck gezeichnet
        // V427.26 (P3): m_DiagHermiteFallback in die drei ECHTEN Degenerationsgruende aufgespalten —
        // die align<-0.5-Guards entfielen mit P1, es bleibt nur noch echte Degeneration.
        public int m_DiagEdgeBudgetDrop;       // (f) Edge wegen EDGE_INSTANCE_BUDGET verworfen (W3-Indikator)
        // V441.21 (MESSEN STATT WAHRNEHMEN, Zessons-Direktive): drei Erhebungen, die je eine
        // bisher NUR VERMUTETE Frage deterministisch entscheiden.
        // (g) Der V441.20-[ANNAHME]-Punkt: zaehlt eine Edge-Richtung, deren Lane-ZAHL echt ueber
        // der Summe der EdgeDelta-SPANNEN liegt — dann traegt die Edge Lane-TEILSTUECKE, und
        // nFwd/nBwd ueberschaetzt die Spurzahl (betrifft Ader-BREITE und, seit Option C, die
        // Volumen-Norm). 0 in echten Staedten => Annahme widerlegt, Punkt erledigt statt latent.
        public int m_DiagSplitLaneDirs;
        // (h) Quantifizierung dazu: Summe der "Phantom-Spuren" (n - Spannen-Summe) x100 ueber
        // alle Richtungen. Zusammen mit (g) ergibt das den mittleren Fehler PRO betroffener
        // Richtung — erst der sagt, ob ein Fix die Breiten spuerbar verschoebe.
        public int m_DiagPhantomLanes100;
        // V442.1 (RUECKBAU-Logpflege): Die Degradations-/Faecherwachen-Zaehler (SankeyDegraded,
        // FanSanityBound u.a.) sind mit dem Sankey-Treiber entfallen (write-never seit Phase 1).
        // V441.47 [PRODUCTION-SAFETY, Zessons-Direktive]: Gate fuer die TEUREN Erhebungen.
        // Reine Zaehler-Inkremente sind gratis und laufen weiter unbedingt — sie kosten ein
        // add und stehen sofort bereit, wenn jemand das Log einschaltet. Zwei Erhebungen sind
        // aber KEINE Inkremente, sondern echte Rechenarbeit, und die lief bisher auch bei jedem
        // Spieler OHNE aktiviertes Debug-Logging:
        //   - FanSkew: ein zusaetzliches normalizesafe + dot PRO Connector-Kurve (~450/Rebuild)
        //   - nearMiss: bis zu 26 Hashmap-Lookups PRO Naht-Miss
        // Beides existiert ausschliesslich, um unsere eigenen Fixes zu belegen. Bei ~200k Usern
        // gehoert so etwas hinter ein Gate, nicht in den Normalbetrieb. Das Flag kommt als
        // blittables bool aus dem System (Mod.IsDebugLoggingEnabled) — managed Zugriff waere in
        // Burst ohnehin unmoeglich (Settings-Muster, s. CLAUDE.md ECS-Checkliste 5).
        public bool m_DiagVerbose;
        // V441.23 (j): Wie viele Edge-Richtungen zeichnen auf der ECHTEN gemittelten Lane-Geometrie
        // (SS3-Fix) und wie viele fallen auf den alten Skalar-Offset zurueck (keine Voll-Span-Lane)?
        // Ohne diese Zahl waere nach dem Test nicht unterscheidbar, ob der Fix nicht greift oder
        // nicht wirkt — genau die Verwechslung, die eine ganze Testrunde kosten kann.
        public int m_DiagLaneCurveUsed;
        public int m_DiagLaneCurveFallback;
        // V441.25 (l) — DIE fehlende Zahl fuer die Norm-Kalibrierung (Zessons-Test 4: "eine Strasse
        // mit 200 Fz/h ist genauso knallrot wie die L1 mit 1000 Fz/h"). Das Rampen-Histogramm
        // kann das NICHT beantworten: seine unterste Klasse c0 umfasst alles ab loadRel 0.838
        // bis unendlich — ob ein Band knapp darunter oder zehnfach gesaettigt ist, sieht man
        // dort nicht. Genau diese Unterscheidung IST aber Zessons' Befund.
        // Erhoben wird deshalb die ROHE Last: wie viele Baender clampen (loadRel >= 1), und wie
        // weit reicht der groesste Wert. maxLoad sagt direkt, um welchen FAKTOR die Norm zu
        // niedrig steht — damit ist die Kalibrierung eine Rechnung statt einer Schaetzung.
        // V441.29: Richtungen, die ihre Geometrie ueber den TEILSTUECK-FIT bekommen haben (der
        // dritte Pfad neben Voll-Span-Mittelung und Skalar-Offset). Trennt "Fit greift nicht"
        // von "Fit wirkt nicht" — dieselbe Diagnose-Disziplin wie bei LaneGeo/Offset.
        public int m_DiagLaneCurveSampled;
        // V442.15: max. Stuetzstellen-Residuum (cm) des tangenten-gebundenen Fits ueber alle
        // Fit-Baender des Laufs (Slot 98). Misst ehrlich, wo die C1-treue Kurvenfamilie die
        // Buendelmitte am schlechtesten trifft — gross heisst "Tangenten-Bindung kostet Form",
        // klein heisst "die Haken-Ursache war reine Winkel-Freiheit" (Testrunde-5-Beweiszahl).
        public int m_DiagFitResidMaxCm;
        // V442.20 [Diagnose-Ehrlichkeit, Doktrin "Max ohne Grundgesamtheit"]: Das MAX allein ist
        // nicht deutbar — bei >1500 Fit-Baendern kann EIN pathologisches Band 4m liefern,
        // waehrend alle anderen unter 0,5m liegen (Testrunde-7-Log: FitResid=4,04m bei
        // Fit=1561, visuell aber "alle Trunks folgen korrekt" — genau diese Zweideutigkeit).
        // Summe + n liefern das Mittel daneben: Mittel klein + Max gross = Einzelfall
        // (kein Handlungsbedarf); Mittel gross = die Tangenten-Bindung kostet wirklich Form.
        public int m_DiagFitResidSumCm;
        public int m_DiagFitResidN;
        // V441.39 (ARBEITSMENGE statt Schaetzung): Zahl der besuchten Lanes im Edge-Durchlauf.
        // Das ist die Kostentreiberin des Agg-Jobs — pro Lane laufen 4x SampleLaneAt (je 2 fwd/bwd)
        // plus die Lookups. Bisher war nur das ERGEBNIS sichtbar (Baender=N), nie die dafuer
        // geleistete Arbeit; jede Aussage ueber "was kostet der Agg-Job" war damit hochgerechnet
        // statt gemessen. Mit dieser Zahl wird die Geometrie-Cache-Rechnung belastbar.
        public int m_DiagLaneVisits;
        // V441.41 [#4 — KORREKTUR AN DER EIGENEN V441.39-DIAGNOSE]: m_DiagLaneVisits zaehlt NUR
        // die Edge-Lane-Schleife. LaneWidth() wird aber an DREI Stellen gerufen — zusaetzlich im
        // Arm-Scan von ProcessNode (zulaufend/abfahrend, je genau einmal pro Arm-Lane). Die Zahl
        // war damit eine Untergrenze, und ich habe aus ihr trotzdem geschlossen, die Agg-
        // Arbeitsmenge sei "winzig" — exakt die F-1-Klasse (eine Kennzahl misst nicht, was sie
        // zu messen vorgibt, und steuert die Entscheidung in die Irre). Jetzt GETRENNT statt
        // zusammengezaehlt: die Aufteilung Edge- gegen Connector-Seite ist die interessantere
        // Aussage — sie liefert die Zerlegung der Agg-Arbeit, die die ms-Messung bei
        // Rebuild-Spanne 1F gar nicht aufloesen kann (s. Agg=/Rebuild=-Artefakt).
        public int m_DiagArmLaneVisits;
        // V442.1 (RUECKBAU-Logpflege): ExitArm-/Dock-/SlotMask-Zaehler entfallen (Sankey-Treiber).
        // V441.104 (LANE-DIAGNOSE, read-only): Abweichung synthetische FitCurve <-> echte
        // gemittelte Lane-Kurve (Zessons' Bezier-Intuition, empirisch gemessen). Summe cm + Zaehler.
        public int m_DiagLaneDevSum;
        // V442.6 [1b]: PASS-THROUGH-LOFT-Quote — validiert die 15-Grad-Schwelle mit x/y
        // (jede Max-/Zaehler-Diagnose braucht ihre Grundgesamtheit, V441-Bugklassen-Regel).
        public int m_DiagPassLoftSeen; // 2-Arm-Nodes am Gate gesehen
        public int m_DiagPassLoftHit;  // davon Loft gezuendet (Biegung > ~15 Grad)
        // V442.8 [2]: Zickzack-Fang-Quote — degenerierte Anker-Sehnen (LoftChordDegenerate,
        // Gerade statt FitCurve) gegen die Grundgesamtheit aller Loft-Band-BAU-VERSUCHE
        // (gezaehlt VOR der TryAddBand-Ruestung — y kann minimal ueber der gezeichneten
        // Band-Zahl liegen; fuer die Quote irrelevant, fuer die Deutung benannt).
        public int m_DiagLoftDegen;
        public int m_DiagLoftBands;
        // V442.12: Die V442.8-Nudge-Diagnose ist ENTFERNT — die Pfad-Wahl (Voll-Span nur bei
        // nFull == n, sonst LSQ) hat den Nudge strukturell abgeschafft; es gibt nichts mehr
        // zu messen (Hypothese B an der Wurzel geschlossen statt beobachtet).
        public int m_DiagLaneDevN;
        public int m_DiagLoadSaturated;
        public int m_DiagLoadTotal;
        public int m_DiagLoadMax100;
        // V441.29: Summe der loadRel (gedeckelt) -> MITTELWERT. Das Maximum allein war die
        // FALSCHE Diagnose-Groesse: es sagt nichts ueber die Verteilung, und genau die
        // Verteilung entscheidet, ob eine Skala traegt (V441.28-Lehre — maxLast=1,0x sah
        // "kalibriert" aus, waehrend 76% der Baender im gruenen Anschlag klebten).
        public float m_DiagLoadRelSum;
        // V441.30 (JENS-FRAGE "hauen die Faktoren je STRASSE hin?"): Last-Mittelwert AUFGESCHLUESSELT
        // nach Spurzahl (Klassen 1 / 2 / 3 / 4+). Das ist die Zahl, die der bisherige Gesamt-
        // Mittelwert NICHT liefern kann: er wirft alle Strassentypen in einen Topf, und genau
        // deren Verhaeltnis ZUEINANDER ist die Frage. Die Pro-Spur-Normierung behauptet, dass eine
        // volle 1-spurige Wohnstrasse und eine volle 4-spurige Hauptstrasse denselben Wert liefern
        // — steht in diesen vier Zahlen ein Gefaelle (z.B. 0,5 / 0,3 / 0,2 / 0,15), ist die
        // Normierung nachweislich NICHT spurzahl-neutral, und zwar mit dem Faktor direkt ablesbar.
        // Ohne diese Trennung waere das aus keinem Screenshot und keiner anderen Zahl entscheidbar.
        public float4 m_DiagLoadRelByLanes;
        public int4 m_DiagLoadCountByLanes;
        // V442.1 (RUECKBAU-Logpflege): Die Sankey-Spreizungs-/MundReserve-/FaecherSchraeg-Zaehler
        // sind mit dem Sankey-Treiber entfallen (write-never seit Phase 1). Ihre LEHREN leben in
        // CLAUDE.md weiter ("Maximum ohne Grundgesamtheit", Reserve- vs. Naht-Messung).
        // V441.5 (ADAPTIVE POLLUTION-NORM): Max-Akkumulator dieses Laufs (Job kopiert am Ende,
        // Muster Diag-Zaehler) + Norm-Input des vorigen Laufs (0 = unkalibriert -> gruen).
        public float m_PollutionMaxSeen;
        public float m_PollutionNormIn;
        // V441.29b [SELBSTKORREKTUR, Grep-Befund der Nachpruefung]: m_VolumeMaxSeen ist ENTFALLEN.
        // Mit dem adaptiven Norm-Kanal fiel seine einzige Lesestelle weg (der EMA-Block im
        // AggregateJob) — es wurde nur noch geschrieben. Mein eigener Kommentar behauptete
        // "reine Diagnose (Log maxLast)", aber das Log liest m_DiagStats[22] = m_DiagLoadMax100.
        // Genau die Bugklasse, vor der CLAUDE.md warnt: CS0414 schweigt bei nicht-konstanten
        // Zuweisungen, ein write-only-Feld findet nur ein Grep. Ersatzlos, weil redundant: aus
        // dem geloggten loadRel-Maximum und der geloggten Kapazitaet ist die absolute Last
        // jederzeit zurueckrechenbar (maxAbsolut = maxRel * Kapazitaet).
        // V441.29: Kapazitaet je Spur = der FESTE Anker der Skala (frueher "Boden"). Kommt aus
        // Vanillas eigener TrafficVolume-Saettigung, wenn sie lesbar und plausibel war, sonst
        // aus unserer Konstante. Als FELD statt Konstante, weil die Quelle erst zur Laufzeit
        // feststeht. Umbenannt von m_VolumeFloor: "Boden" war die Rolle in der Hybrid-Norm
        // (Untergrenze eines Maximums), jetzt ist es der Bezugspunkt selbst.
        public float m_VolumeCapacity;

        // ======================= V442.37: PASS-1-DIAG-TRANSPORT (Batch -> Merge) =======================
        // Die Zaehler dieses Structs leben je Batch-Kopie; FlowIterateJob exportiert sie am Batch-Ende in
        // ein NativeArray-Segment, AggregateFlowJob (Merge) importiert sie ADDIEREND (bzw. als MAX fuer die
        // drei Maximal-Werte) in einen lokalen Zaehler-Traeger. Export und Import stehen BEWUSST direkt
        // untereinander mit derselben Slot-Liste — ein Slot-Versatz faellt so beim Lesen auf.
        // Slot-Zahl gegen die Allokation pruefen (DOKTRIN 6): INT 28 genutzt < DIAG_INT_N, FLT 6 < DIAG_FLT_N.
        public const int DIAG_INT_N = 32;
        public const int DIAG_FLT_N = 8;

        public void ExportDiag(NativeArray<int> di, NativeArray<float> df, int batch)
        {
            int o = batch * DIAG_INT_N;
            di[o + 0] = m_DiagNodesSkippedBudget;
            di[o + 1] = m_DiagConnectorArmMiss;
            di[o + 2] = m_DiagUTurnGuardDropped;
            di[o + 3] = m_DiagTrimmExtreme;
            di[o + 4] = m_DiagEdgeBudgetDrop;
            di[o + 5] = m_DiagSplitLaneDirs;
            di[o + 6] = m_DiagPhantomLanes100;
            di[o + 7] = m_DiagLaneCurveUsed;
            di[o + 8] = m_DiagLaneCurveFallback;
            di[o + 9] = m_DiagLaneCurveSampled;
            di[o + 10] = m_DiagFitResidMaxCm;   // MAX
            di[o + 11] = m_DiagFitResidSumCm;
            di[o + 12] = m_DiagFitResidN;
            di[o + 13] = m_DiagLaneVisits;
            di[o + 14] = m_DiagArmLaneVisits;
            di[o + 15] = m_DiagLaneDevSum;
            di[o + 16] = m_DiagPassLoftSeen;
            di[o + 17] = m_DiagPassLoftHit;
            di[o + 18] = m_DiagLoftDegen;
            di[o + 19] = m_DiagLoftBands;
            di[o + 20] = m_DiagLaneDevN;
            di[o + 21] = m_DiagLoadSaturated;
            di[o + 22] = m_DiagLoadTotal;
            di[o + 23] = m_DiagLoadMax100;      // MAX
            di[o + 24] = m_DiagLoadCountByLanes.x;
            di[o + 25] = m_DiagLoadCountByLanes.y;
            di[o + 26] = m_DiagLoadCountByLanes.z;
            di[o + 27] = m_DiagLoadCountByLanes.w;
            int f = batch * DIAG_FLT_N;
            df[f + 0] = m_PollutionMaxSeen;     // MAX
            df[f + 1] = m_DiagLoadRelSum;
            df[f + 2] = m_DiagLoadRelByLanes.x;
            df[f + 3] = m_DiagLoadRelByLanes.y;
            df[f + 4] = m_DiagLoadRelByLanes.z;
            df[f + 5] = m_DiagLoadRelByLanes.w;
        }

        public void ImportDiagAdd(NativeArray<int> di, NativeArray<float> df, int batch)
        {
            int o = batch * DIAG_INT_N;
            m_DiagNodesSkippedBudget += di[o + 0];
            m_DiagConnectorArmMiss += di[o + 1];
            m_DiagUTurnGuardDropped += di[o + 2];
            m_DiagTrimmExtreme += di[o + 3];
            m_DiagEdgeBudgetDrop += di[o + 4];
            m_DiagSplitLaneDirs += di[o + 5];
            m_DiagPhantomLanes100 += di[o + 6];
            m_DiagLaneCurveUsed += di[o + 7];
            m_DiagLaneCurveFallback += di[o + 8];
            m_DiagLaneCurveSampled += di[o + 9];
            m_DiagFitResidMaxCm = math.max(m_DiagFitResidMaxCm, di[o + 10]);   // MAX
            m_DiagFitResidSumCm += di[o + 11];
            m_DiagFitResidN += di[o + 12];
            m_DiagLaneVisits += di[o + 13];
            m_DiagArmLaneVisits += di[o + 14];
            m_DiagLaneDevSum += di[o + 15];
            m_DiagPassLoftSeen += di[o + 16];
            m_DiagPassLoftHit += di[o + 17];
            m_DiagLoftDegen += di[o + 18];
            m_DiagLoftBands += di[o + 19];
            m_DiagLaneDevN += di[o + 20];
            m_DiagLoadSaturated += di[o + 21];
            m_DiagLoadTotal += di[o + 22];
            m_DiagLoadMax100 = math.max(m_DiagLoadMax100, di[o + 23]);        // MAX
            m_DiagLoadCountByLanes += new int4(di[o + 24], di[o + 25], di[o + 26], di[o + 27]);
            int f = batch * DIAG_FLT_N;
            m_PollutionMaxSeen = math.max(m_PollutionMaxSeen, df[f + 0]);     // MAX
            m_DiagLoadRelSum += df[f + 1];
            m_DiagLoadRelByLanes += new float4(df[f + 2], df[f + 3], df[f + 4], df[f + 5]);
        }

        // V442.37: Arbeit je Entity (Edge ODER Road-Node). Bis V442.36 war das Iterate(bounds, entity) des
        // Tree-Walks — Cull-Recheck, Nahfeld-Skip und der harte MAX_INSTANCES-Deckel lagen hier. Cull und
        // Fokus-Ordnung liefert jetzt CandidateCollectJob, die Budgets (MAX_INSTANCES / EDGE_INSTANCE_BUDGET,
        // "ganz oder gar nicht" je Entity) wendet der Merge in AggregateFlowJob an. m_RawBands/m_GwOut sind
        // hier die BATCH-lokalen, je Item geleerten Listen — die Budget-Guards weiter unten (Length >=
        // MAX_INSTANCES in ProcessNode/TryAddBand) koennen deshalb nie greifen; sie bleiben als Wache stehen.
        public void IterateEntity(Entity entity)
        {
            // Der Net-Tree mischt Edges/Nodes/Orphans/Zaeune/Gleise (M2/N17) — hart filtern (der Collector
            // hat dieselben Filter; hier defensiv, die Lookups sind billig):
            if (m_DeletedLookup.HasComponent(entity) || m_TempLookup.HasComponent(entity))
                return;
            // V427.9: KREUZUNGS-SPLIT — Road-NODES (RoadPrefab.cs:78-86 gibt auch Node-Archetypes Road)
            // bekommen eigene Connector-Baender: der Fluss teilt sich sichtbar pro Abzweig auf.
            // Edges haben Road+Curve; Nodes haben Road aber KEINE Curve -> sauberes Unterscheidungsmerkmal.
            if (!m_RoadLookup.HasComponent(entity) || !m_CurveLookup.HasComponent(entity))
            {
                if (m_RoadLookup.HasComponent(entity) && m_NodeLookup.HasComponent(entity))
                    ProcessNode(entity);
                return;
            }
            // V442.32 (GW-WELLENLINIE): Korridor-Erhebung VOR dem Edge-Budget — die Wellenlinie ist
            // unabhaengig von den Baendern und darf nicht mit deren Budget verschwinden. Das Ergebnis
            // ist zugleich das Band-Flag m_GreenWave (Kennzahl GW=n; identisches Kriterium wie bisher).
            // (V442.33-Praezisierung: gemeint ist EDGE_INSTANCE_BUDGET; der harte MAX_INSTANCES-Deckel ganz
            // oben gilt weiter fuer ALLES — dort fehlen dann Baender UND Linie gemeinsam.)
            bool gwEdge = false;
            if (m_Options.m_ShowGreenWave && m_EdgeLookup.TryGetComponent(entity, out Edge gwEdgeData))
                gwEdge = TryEmitGreenWaveEdge(entity, gwEdgeData);
            // V443.38 (GW-DASHBOARD "Welle einzeln"): Nur-Welle-Modus — die Baender entfallen komplett
            // (Edge-Pfad hier, Node-Pfad in ProcessNode); der Iterator ist damit fuer Nicht-Korridor-
            // Edges nach zwei gecachten Ketten-Walks fertig.
            if (m_Options.m_GreenWaveOnly)
                return;
            // V427.22 (P4, H4/H5): ab hier ist die Entity sicher eine EDGE (der Node-Zweig ist oben schon
            // returned). Edge-Baender bremsen 1024 Slots VOR dem harten MAX_INSTANCES-Deckel — sonst
            // fuellt die schiere Masse an Edge-Baendern den Cap, bevor an dicht bebauten Kreuzungen
            // Connector-Boegen (ProcessNode, bleibt bei MAX_INSTANCES + C2-Guard)
            // an der Reihe sind (Trace H4(d1)). "Ganz oder gar nicht" pro Entity, wie der Rest des Jobs.
            if (m_RawBands.Length >= EDGE_INSTANCE_BUDGET)
            {
                m_DiagEdgeBudgetDrop++; // V427.23b: W3-Indikator — bleibt das 0, ist W3 praktisch irrelevant
                return;
            }
            // G4b: Composition via TryGetComponent (kein Archetyp-Garant im Lookup-Pfad)
            if (!m_CompositionLookup.TryGetComponent(entity, out Composition composition))
                return;
            if (!m_PrefabCompositionData.TryGetComponent(composition.m_Edge, out NetCompositionData compositionData))
                return;
            // EC-2: Tunnel im MVP nicht zeichnen (Projected wuerde auf die Oberflaeche darueber projizieren)
            if ((compositionData.m_Flags.m_General & CompositionFlags.General.Tunnel) != 0)
                return;

            // V427.6: SubLane-Buffer ist Pflicht fuer die per-Lane-Aggregation
            if (!m_SubLaneLookup.TryGetBuffer(entity, out DynamicBuffer<Game.Net.SubLane> subLanes))
                return;

            // Edge-Nodes (Node-Glaettung) + Green-Wave (V427.4/V427.5: Gold = AKTIV gesynct)
            Entity startNode = Entity.Null, endNode = Entity.Null;
            bool greenWave = false;
            if (m_EdgeLookup.TryGetComponent(entity, out Edge edgeData))
            {
                startNode = edgeData.m_Start;
                endNode = edgeData.m_End;
                // V442.6: Sync-Gruppe durch 2-Arm-Ketten propagiert (s. TryGetSyncGroupThroughChain).
                // V442.32: das Kriterium sitzt jetzt in TryEmitGreenWaveEdge (oben, vor dem Budget) —
                // hier nur noch die Uebernahme des Flags (Kennzahl GW=n; kein Render-Sonderpfad mehr).
                greenWave = gwEdge;
            }

            // V427.6: PER-LANE-Aggregation nach FAHRTRICHTUNG (R3-1: Road.*0/1 ist raeumlich, NICHT Richtung!).
            // Richtung aus der EdgeDelta-ORDNUNG (x<y = vorwaerts, Guide §6½); MasterLanes ueberspringen
            // (Duplikate der Slave-Gruppen); nur Lanes MIT LaneFlow (= Kfz-Lanes, Bikes/Fusswege raus).
            // V427.15 STRANG-GEOMETRIE (Zessons: "gaenzlicher Strang, unabhaengig von einzelnen Lanes"):
            // Die Lane-Kurven-Mittelung (V427.9) sprang an Spurwechseln/Abbiegespuren — das "Ausfransen".
            // Jetzt traegt die STRASSEN-Kurve selbst den Strang (glatt, kontinuierlich ueber Edge-Grenzen);
            // aus den Lanes wird nur noch der MITTLERE SEITENVERSATZ der Richtung gemessen — damit stimmen
            // Median-Boulevards, asymmetrische Strassen und Linksverkehr automatisch AUS DEN DATEN.
            Curve edgeCurve = m_CurveLookup[entity];
            float3 edgeMid = MathUtils.Position(edgeCurve.m_Bezier, 0.5f);
            float2 edgeDir = math.normalizesafe(
                (MathUtils.Position(edgeCurve.m_Bezier, 0.55f) - MathUtils.Position(edgeCurve.m_Bezier, 0.45f)).xz,
                new float2(0f, 1f));
            float2 rightN = new float2(edgeDir.y, -edgeDir.x); // rechts der Edge-Richtung (XZ)
            float4 durationFwd = float4.zero, distanceFwd = float4.zero;
            float4 durationBwd = float4.zero, distanceBwd = float4.zero;
            float latFwd = 0f, latBwd = 0f;
            // V427.18 (P2): Lane-Anschluss-Mittel je Richtung — Band-Enden werden an Kreuzungen
            // auf den KREUZUNGSRAND getrimmt (dorthin, wo die Lanes physisch enden und die
            // Konfluenz-Boegen ansetzen), statt bis ins Node-Zentrum durchzulaufen.
            float3 startSumFwd = float3.zero, endSumFwd = float3.zero;
            float3 startSumBwd = float3.zero, endSumBwd = float3.zero;
            int nFwd = 0, nBwd = 0;
            // V441.36: ECHTE Breiten-Summen parallel zu den Zaehlern. Die Zaehler bleiben, weil sie
            // eine ANDERE Frage beantworten (Divisor der Last-Mittelung, s. laneCount in
            // TryAddBand) — genau die Doppelrolle, die bis hierher in einer einzigen Groesse steckte
            // und den Wechsel auf echte Breiten blockiert hat. Jetzt getrennt: Breite ist Breite,
            // Anzahl ist Anzahl.
            float wSumFwd = 0f, wSumBwd = 0f;                 // alle Lanes der Richtung
            float wStartFwd = 0f, wEndFwd = 0f;               // nur end-BERUEHRENDE (Naht-Basis)
            float wStartBwd = 0f, wEndBwd = 0f;
            float spanFwd = 0f, spanBwd = 0f; // V441.21 (Diagnose g/h): echte EdgeDelta-Abdeckung je Richtung
            // V427.34: getrennte Zaehler fuer die Anker-Mittel — nur Lanes, deren Endpunkt das
            // jeweilige Edge-Ende BERUEHRT (Teilstueck-Filter, s. EDGE_DELTA_TOUCH-Kommentar).
            int nStartFwd = 0, nEndFwd = 0, nStartBwd = 0, nEndBwd = 0;
            bool flowFwd = false, flowBwd = false; // V427.11: hat die Richtung ECHTE LaneFlow-Daten?
            // V441.23 (SS3-WURZEL, Zessons-Test 3 "folgen der Strecke nicht"): Bis hierher wurde aus
            // jeder Lane nur EIN Skalar gezogen (lat = Seitenversatz bei t=0.5) und die Edge-
            // Mittellinie dann um diesen KONSTANTEN Betrag versetzt. Ein konstanter Versatz kann
            // aber nur dort stimmen, wo die Lanes ueber die ganze Edge parallel zur Mittellinie
            // laufen — genau nicht an Aufweitungen (Abbiegespuren!), Verengungen und Rampen, wo
            // der echte Abstand ueber t stark variiert. Dort lief das Band sichtbar neben der
            // Fahrbahn. Die ECHTEN Lane-Kurven liegen hier bereits vor (laneCurve) und wurden
            // schlicht weggeworfen. Jetzt werden ihre Kontrollpunkte gemittelt: Bezier-Punkte
            // sind LINEAR, also ist die gemittelte Kurve exakt die Mittellinie des Lane-Buendels
            // und folgt der echten Geometrie ueber die ganze Laenge (dasselbe Prinzip, nach dem
            // das Spiel seine OePNV-Linien auf Lane-Kurven zeichnet — Zessons' Hinweis).
            // NUR VOLL-SPAN-LANES: Teilstuecke (EdgeDelta z.B. 0..0.5, laut V441.22-Log real
            // vorhanden) parametrisieren nur ein Stueck der Edge — sie mitzumitteln wuerde die
            // Kurve verzerren. Reicht die Zahl nicht, bleibt der bisherige Offset-Weg als
            // ehrlicher Fallback (kein Verstecken: die Diagnose zaehlt beide Faelle).
            // [HISTORIE V441.23b -> V442.12] Die V441.23b-Fassung loeste das "Band laege auf der
            // einen durchgehenden Spur"-Problem (Richtung mit Teilstuecken, Voll-Span-Mittel
            // verschoben) ueber einen konstanten Lage-NUDGE auf die inneren Kontrollpunkte.
            // V442.12 ersetzt das durch PFAD-WAHL: das Kontrollpunkt-Mittel gilt nur noch fuer
            // REINE Voll-Span-Richtungen (nFull == n — dort ist es exakt die Buendelmitte, der
            // Nudge waere exakt 0); Richtungen mit Teilstuecken gehen in den LSQ-Fit, dessen
            // Stuetzstellen die Buendelmitte LOKAL dort treffen, wo jede Spur wirklich existiert
            // (ein konstanter Bauch fuer eine abschnittsweise Spur war auch inhaltlich falsch
            // und der Struktur-Kandidat fuer die V442-Testrunde-4-Wellen).
            float3 fullAF = float3.zero, fullBF = float3.zero, fullCF = float3.zero, fullDF = float3.zero;
            float3 fullAB = float3.zero, fullBB = float3.zero, fullCB = float3.zero, fullDB = float3.zero;
            float fullLenF = 0f, fullLenB = 0f;
            // V442.12: latFullF/latFullB (Voll-Span-Seitenversatz) ENTFERNT — sie speisten nur
            // den abgeschafften Lage-Nudge (write-only-Falle vermieden, CLAUDE.md-Lehre).
            int nFullFwd = 0, nFullBwd = 0;
            // V441.29 (TEILSTUECK-GEOMETRIE — die 49%, die den SS3-Fix nie bekommen haben).
            // Das V441.28-Log zeigt `LaneGeo=2211 Offset=2108`, und `SplitLaneDirs=2108` ist ueber
            // JEDE Log-Zeile punktgenau die Fallback-Zahl (2108/2108, 2111/2111, 2067/2067, ...).
            // Das ist kein Zufall, sondern strukturell: eine Richtung mit Lane-Teilstuecken hat
            // KEINE Voll-Span-Lane, faellt also immer auf den Skalar-Offset zurueck — genau den
            // Weg, den V441.23 als untauglich nachgewiesen hat. Fast die HAELFTE des Netzes lief
            // damit weiter auf der alten, nachweislich falschen Geometrie.
            //
            // WARUM KONTROLLPUNKT-MITTELUNG HIER NICHT GEHT: Teilstuecke parametrisieren
            // verschiedene ABSCHNITTE der Edge — ihre Bezier-Punkte liegen nicht "uebereinander"
            // und lassen sich nicht mitteln (das war der Grund fuer den Voll-Span-Filter).
            // LOESUNG: nicht die Kontrollpunkte mitteln, sondern die MITTELLINIE ABTASTEN. Jede
            // Lane traegt an genau den Stellen bei, die sie ueberhaupt abdeckt (u aus ihrem
            // EdgeDelta-Intervall zurueckgerechnet); danach wird durch die Mittelwerte eine Bezier
            // analytisch DURCHGELEGT. Das erfasst auch Aufweitungen, deren wandernde Buendelmitte
            // eine Konstant-Verschiebung prinzipiell nicht abbilden kann.
            //
            // INNERE STUETZSTELLEN: die Endpunkte liegen als startSum/endSum bereits vor (Mittel
            // der end-BERUEHRENDEN Lanes). Sie mitzusampeln waere nicht nur doppelte Arbeit,
            // sondern gefaehrlich — es sind die NAHT-ANKER, und ein zweiter Rechenweg dafuer
            // waere genau die Drift-Falle, die V441.25 schon einmal 1,7% Naht-Quote gekostet hat.
            // Gefittet wird also mit P0/P3 = den vorhandenen Ankern, die inneren Punkte frisch abgetastet.
            // V442.8 (Zessons Testrunde 4, [1] "stufig/kantig/komisch geschwungen"): DREI innere
            // Stuetzstellen (Band-t 0.25/0.5/0.75) + LEAST-SQUARES statt der 2-Punkt-INTERPOLATION
            // (t=1/3, 2/3). Die Interpolation MUSSTE durch jeden Stuetzpunkt — eine einzelne
            // Sample-Stoerung (disjunkte Lane-Gruppen an Aufweitungen/Fahrbahn-Verschiebungen)
            // ging mit Faktor 3 in den Handle (b = (-5p0+18p1-9p2+2p3)/6) und verbog die ganze
            // Kurve zu den gemeldeten Wellen. LSQ verteilt Residuen statt sie zu erzwingen,
            // und die Mitte-Stuetze stabilisiert genau den Bauch, den der Fit vorher frei
            // interpolierte. Perfekte Daten (alle Punkte auf einer Kubik) reproduziert LSQ exakt.
            // PERF-ABWAEGUNG (bewusst so, nicht uebersehen): abgetastet wird IMMER, auch wenn der
            // Voll-Span-Pfad danach gewinnt und die Samples verwirft (~51% der Faelle). Kosten:
            // 3 MathUtils.Position je Lane (~84k Auswertungen) = grob 0,75ms auf einen Rebuild von
            // ~60ms, der ASYNCHRON laeuft und nicht jeden Frame. Die naheliegende Optimierung waere
            // ein zweiter, bedingter Durchlauf ueber subLanes — der muesste aber die komplette
            // Lane-Filterkette (Master-Skip, LaneFlow-oder-CarLane, EdgeLane nicht degeneriert,
            // Curve) DUPLIZIEREN. Genau diese Art Duplikat hat in diesem Feature schon zweimal
            // Bugs erzeugt (V435.9, V441.3) — Drift-Risiko ist teurer als 0,25ms Nebenlauf.
            float3 sampF25 = float3.zero, sampF50 = float3.zero, sampF75 = float3.zero;
            float3 sampB25 = float3.zero, sampB50 = float3.zero, sampB75 = float3.zero;
            int nSampF25 = 0, nSampF50 = 0, nSampF75 = 0;
            int nSampB25 = 0, nSampB50 = 0, nSampB75 = 0;
            float laneLenSumF = 0f, laneLenSumB = 0f; // fuer die span-gewichtete Voll-Laenge
            // V441.43 [FINDING 4 — ENDBEZOGENES VOLUMEN, schliesst den letzten Naht-Rest]:
            // Die BASIS beider Nahtseiten stammt seit V441.29b/V441.40 aus derselben Lane-Menge
            // (die end-BERUEHRENDEN Lanes, EDGE_DELTA_TOUCH). Der FILL-Faktor nicht: er kam auf
            // der Edge-Seite aus m_Volume01 = ALLE Lanes der Richtung, am Mund dagegen aus
            // armVol01 = nur die beruehrenden. Ohne Teilstuecke sind beide Mengen gleich und der
            // Sprung ist null; mit Teilstuecken divergieren sie (laut Log Fit=152 von ~431
            // Richtungen). Das ist exakt dieselbe Klasse, die V441.40 bei der Basis geschlossen
            // hat — und der bisherige Zustand war ein WORKAROUND-Muster: die Knoten-Glaettung
            // verwischte nachtraeglich, was per Konstruktion passen muss.
            // Hier werden deshalb die Flow-Summen der beruehrenden Lanes GETRENNT mitgefuehrt,
            // in denselben vier Zweigen, die schon die Anker und die Breiten sammeln — keine
            // zweite Filterkette, kein Duplikat (die V435.9/V441.3-Falle).
            float4 durStartF = float4.zero, distStartF = float4.zero;
            float4 durEndF = float4.zero, distEndF = float4.zero;
            float4 durStartB = float4.zero, distStartB = float4.zero;
            float4 durEndB = float4.zero, distEndB = float4.zero;
            bool flowStartF = false, flowEndF = false, flowStartB = false, flowEndB = false;
            // V442.16 (Zessons Testrunde 6, [1] "Trunk folgt der Spur nicht an Kreuzungszufahrten"):
            // BUENDEL-TANGENTEN an den Ankern. Die Anker (Lane-Anschluss-Mittel) liegen auf der
            // FAHRBAHN-Geometrie (Lane-Kurven entstehen aus EdgeGeometry-Segmenten, Decomp
            // LaneSystem.cs:4110 "MathUtils.Lerp(segment.m_Left, segment.m_Right, t)") — die enden
            // an der NODE-GRENZE. Die Edge-CURVE-Endtangente (b-a/d-c) gilt dagegen an der
            // NODE-MITTE, zig Meter weiter: an breiten Kreuzungen + gekruemmten Edges zeigt sie
            // spuerbar woandershin, und der tangenten-gebundene Fit (V442.15) zwang die Baender
            // exakt in diese falsche Richtung (Testrunde-6-Screenshots: S-Schlaege an Zufahrten).
            // Der Voll-Span-Pfad hat das Problem strukturell NICHT (seine Endtangenten sind per
            // Konstruktion die Lane-Mittel-Richtung) — deshalb hakten nur LSQ-Pfad und Lofts.
            // Summe der UNNORMALISIERTEN Endtangenten-Vektoren der beruehrenden Lanes: per
            // Linearitaet exakt die Endtangenten-Richtung der Kontrollpunkt-Mittel-Kurve
            // (Richtungs-konsistent zum Voll-Span-Pfad). Lane-Kurven laufen IMMER in Fahrtrichtung
            // (bwd invertiert gespeichert, s. V441.23) -> einheitlich: Abfahrt b-a, Ankunft d-c.
            // Gleiche Zweige wie Anker/Breiten -> Naht-Bitgleichheit zur Loft-Seite (dort sammelt
            // der Arm-Scan dieselben Summen ueber dieselbe Lane-Menge, s. ProcessNode).
            float3 tanStartF = float3.zero, tanEndF = float3.zero;
            float3 tanStartB = float3.zero, tanEndB = float3.zero;
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity subLane = subLanes[i].m_SubLane;
                // Master ZUERST skippen (Master tragen CarLane aber NIE LaneFlow — CarLane.cs:52-55;
                // sonst wuerde der V427.11-Fallback Master-Duplikate als "neutral" zeichnen)
                if (m_MasterLaneLookup.HasComponent(subLane))
                    continue;
                bool hasFlow = m_LaneFlowLookup.TryGetComponent(subLane, out LaneFlow laneFlow);
                if (!hasFlow)
                {
                    // V427.11 Luecken-Fallback: Kfz-Lane ohne LaneFlow (TrackTrafficFlow=false gebacken
                    // oder Fremd-Prefab) zaehlt fuer Geometrie/Breite mit — Daten bleiben leer -> Band
                    // wird ggf. "neutral". ParkingLanes tragen KEIN Game.Net.CarLane (ParkingLane.cs:27-30).
                    if (!m_CarLaneLookup.HasComponent(subLane))
                        continue;
                    laneFlow = default;
                }
                if (!m_EdgeLaneLookup.TryGetComponent(subLane, out EdgeLane edgeLane))
                    continue;
                if (edgeLane.m_EdgeDelta.x == edgeLane.m_EdgeDelta.y)
                    continue;
                if (!m_CurveLookup.TryGetComponent(subLane, out Curve laneCurve))
                    continue;
                // V427.15: seitlicher Versatz der Lane-Mitte zur Edge-Kurve (im Edge-Frame gemessen)
                float lat = math.dot((MathUtils.Position(laneCurve.m_Bezier, 0.5f) - edgeMid).xz, rightN);
                // V441.21 (Diagnose g/h): abgedeckter Edge-ANTEIL dieser Lane. Eine Lane, die nur
                // ein Teilstueck belegt (EdgeDelta z.B. 0..0.5), zaehlt in nFwd/nBwd trotzdem als
                // volle Spur — hier wird der echte Anteil parallel mitsummiert, damit die Differenz
                // messbar wird statt Annahme zu bleiben. Reine Erhebung, KEIN Verhaltenseingriff.
                float laneSpan = math.abs(edgeLane.m_EdgeDelta.y - edgeLane.m_EdgeDelta.x);
                // V441.38 [PERF-SELBSTKORREKTUR an V441.36]: EINMAL pro Lane statt bis zu dreimal.
                // LaneWidth() macht ZWEI ComponentLookups (Lane->PrefabRef->NetLaneData), und die
                // frische Fassung rief es je Lane bis zu 3x auf (Summe + Start-Beruehrung +
                // End-Beruehrung) — bei ~7000 Edges mit ~4 Lanes waren das bis zu 168.000
                // Hash-Lookups pro Rebuild statt 56.000. Der Wert ist pro Lane KONSTANT (er haengt
                // nur am Prefab), also gehoert er einmal in eine lokale Variable. Klassischer Fall
                // von "beim Bauen an Korrektheit gedacht, nicht an die Schleife drumherum".
                float laneW = LaneWidth(subLane);
                m_DiagLaneVisits++; // V441.39: Arbeitsmenge des Agg-Jobs messen (s. Feld)
                if (edgeLane.m_EdgeDelta.x < edgeLane.m_EdgeDelta.y)
                {
                    spanFwd += laneSpan;
                    wSumFwd += laneW; // V441.36: echte Spurbreite
                    // V441.29: Abtastung fuer den Teilstueck-Fit (s. Deklarationen). Edge-Position
                    // == Band-Position, weil fwd-Baender in Edge-Richtung laufen. V442.8: 3 Stellen.
                    laneLenSumF += laneCurve.m_Length;
                    SampleLaneAt(laneCurve.m_Bezier, edgeLane.m_EdgeDelta, 0.25f, ref sampF25, ref nSampF25);
                    SampleLaneAt(laneCurve.m_Bezier, edgeLane.m_EdgeDelta, 0.50f, ref sampF50, ref nSampF50);
                    SampleLaneAt(laneCurve.m_Bezier, edgeLane.m_EdgeDelta, 0.75f, ref sampF75, ref nSampF75);
                    durationFwd += laneFlow.m_Duration; distanceFwd += laneFlow.m_Distance;
                    latFwd += lat; nFwd++; flowFwd |= hasFlow;
                    // V427.34: Anker-Mittel nur aus END-BERUEHRENDEN Lanes (fwd: .a bei Delta x~0
                    // am Edge-Start, .d bei Delta y~1 am Edge-Ende) — Teilstuecke, die mitten auf
                    // der Edge enden/beginnen, verfaelschen die Anker nicht mehr.
                    // V441.43 (FINDING 4): Flow der beruehrenden Lanes mitsummieren — gleiche
                    // Bedingung, gleiche Schleife wie Anker und Breite (eine Filterquelle).
                    if (edgeLane.m_EdgeDelta.x <= EDGE_DELTA_TOUCH)
                    {
                        startSumFwd += laneCurve.m_Bezier.a; nStartFwd++; wStartFwd += laneW;
                        durStartF += laneFlow.m_Duration; distStartF += laneFlow.m_Distance; flowStartF |= hasFlow;
                        tanStartF += laneCurve.m_Bezier.b - laneCurve.m_Bezier.a; // V442.16: Abfahrts-Buendeltangente
                    }
                    if (edgeLane.m_EdgeDelta.y >= 1f - EDGE_DELTA_TOUCH)
                    {
                        endSumFwd += laneCurve.m_Bezier.d; nEndFwd++; wEndFwd += laneW;
                        durEndF += laneFlow.m_Duration; distEndF += laneFlow.m_Distance; flowEndF |= hasFlow;
                        tanEndF += laneCurve.m_Bezier.d - laneCurve.m_Bezier.c; // V442.16: Ankunfts-Buendeltangente
                    }
                    // V441.23: Voll-Span-Lane (beruehrt BEIDE Edge-Enden) -> taugt zur Kurven-Mittelung.
                    if (edgeLane.m_EdgeDelta.x <= EDGE_DELTA_TOUCH && edgeLane.m_EdgeDelta.y >= 1f - EDGE_DELTA_TOUCH)
                    {
                        fullAF += laneCurve.m_Bezier.a; fullBF += laneCurve.m_Bezier.b;
                        fullCF += laneCurve.m_Bezier.c; fullDF += laneCurve.m_Bezier.d;
                        fullLenF += laneCurve.m_Length; nFullFwd++;
                    }
                }
                else
                {
                    spanBwd += laneSpan; // V441.21 (Diagnose g/h)
                    wSumBwd += laneW; // V441.36/38: echte Spurbreite, einmal pro Lane geholt
                    // V441.29: gespiegelt — ein bwd-Band laeuft GEGEN die Edge-Richtung, also ist
                    // Band-t = 1 - EdgePosition. Band-t 0.25 liegt damit bei EdgePosition 0.75 und
                    // umgekehrt. (Probe an einer Voll-Span-bwd-Lane, EdgeDelta = (1,0):
                    // u = (e-1)/(0-1) = 1-e, bei e=0.75 also u=0.25 — genau Band-t 0.25. Die
                    // Lane-Parametrisierung laeuft bei bwd bereits in Fahrtrichtung, s. V441.23-
                    // Kommentar beim fullAB-Block, deshalb ist hier KEIN weiteres Umdrehen noetig.)
                    // V442.8: 3 Stellen (LSQ, s. Deklarations-Kommentar).
                    laneLenSumB += laneCurve.m_Length;
                    SampleLaneAt(laneCurve.m_Bezier, edgeLane.m_EdgeDelta, 0.75f, ref sampB25, ref nSampB25);
                    SampleLaneAt(laneCurve.m_Bezier, edgeLane.m_EdgeDelta, 0.50f, ref sampB50, ref nSampB50);
                    SampleLaneAt(laneCurve.m_Bezier, edgeLane.m_EdgeDelta, 0.25f, ref sampB75, ref nSampB75);
                    durationBwd += laneFlow.m_Duration; distanceBwd += laneFlow.m_Distance;
                    latBwd += lat; nBwd++; flowBwd |= hasFlow;
                    // V427.34: bwd-Lanes laufen Ende->Start (.a bei Delta x~1 am Edge-ENDE,
                    // .d bei Delta y~0 am Edge-START) — gleiche Beruehrungs-Logik gespiegelt.
                    // V441.43 (FINDING 4): gespiegelt zum Fwd-Zweig.
                    if (edgeLane.m_EdgeDelta.x >= 1f - EDGE_DELTA_TOUCH)
                    {
                        startSumBwd += laneCurve.m_Bezier.a; nStartBwd++; wStartBwd += laneW;
                        durStartB += laneFlow.m_Duration; distStartB += laneFlow.m_Distance; flowStartB |= hasFlow;
                        tanStartB += laneCurve.m_Bezier.b - laneCurve.m_Bezier.a; // V442.16: Abfahrt (bwd laeuft in Fahrtrichtung)
                    }
                    if (edgeLane.m_EdgeDelta.y <= EDGE_DELTA_TOUCH)
                    {
                        endSumBwd += laneCurve.m_Bezier.d; nEndBwd++; wEndBwd += laneW;
                        durEndB += laneFlow.m_Duration; distEndB += laneFlow.m_Distance; flowEndB |= hasFlow;
                        tanEndB += laneCurve.m_Bezier.d - laneCurve.m_Bezier.c; // V442.16: Ankunft (bwd laeuft in Fahrtrichtung)
                    }
                    // V441.23: gespiegelt — bwd-Lanes laufen Edge-ENDE (.a, Delta x~1) -> Edge-START
                    // (.d, Delta y~0). Die gemittelte Kurve laeuft damit BEREITS in Fahrtrichtung,
                    // das ReverseCurve des Offset-Wegs entfaellt fuer sie (s. Nutzungsstelle).
                    if (edgeLane.m_EdgeDelta.x >= 1f - EDGE_DELTA_TOUCH && edgeLane.m_EdgeDelta.y <= EDGE_DELTA_TOUCH)
                    {
                        fullAB += laneCurve.m_Bezier.a; fullBB += laneCurve.m_Bezier.b;
                        fullCB += laneCurve.m_Bezier.c; fullDB += laneCurve.m_Bezier.d;
                        fullLenB += laneCurve.m_Length; nFullBwd++;
                    }
                }
            }

            // V441.21 (Diagnose g/h): Spurzahl-Ueberschaetzung durch Lane-TEILSTUECKE messen.
            // Toleranz 0.05 gegen float-Rundung der Delta-Werte (echte Werte sind 0/0.5/1).
            // Reine Zaehlung — die Breiten-/Norm-Formeln bleiben unangetastet, bis die Zahlen
            // sagen, ob ueberhaupt etwas zu fixen ist (V441.20-Punkt 5).
            if (nFwd > 0 && spanFwd < nFwd - 0.05f)
            {
                m_DiagSplitLaneDirs++;
                m_DiagPhantomLanes100 += (int)((nFwd - spanFwd) * 100f);
            }
            if (nBwd > 0 && spanBwd < nBwd - 0.05f)
            {
                m_DiagSplitLaneDirs++;
                m_DiagPhantomLanes100 += (int)((nBwd - spanBwd) * 100f);
            }

            // Pollution einmal pro Edge (beide Baender identisch; V427.5 F1: m_Accumulation laengennormiert)
            float pollutionPerMeter = 0f;
            if (m_Options.m_ColorMode == 2)
            {
                if (m_PollutionLookup.TryGetComponent(entity, out Game.Net.Pollution pol))
                    pollutionPerMeter = math.csum(pol.m_Accumulation) / math.max(0.1f, edgeCurve.m_Length);
                // V441.5 (ADAPTIVE POLLUTION-NORM): Anzeige-Maximum sammeln (NaN-sicher: ein
                // NaN-Akkumulator verliert den max-Vergleich und vergiftet die Referenz nicht).
                if (pollutionPerMeter > m_PollutionMaxSeen)
                    m_PollutionMaxSeen = pollutionPerMeter;
            }

            // V427.7 (Option B): Durchgangsverkehr einmal pro Edge (Sampling ist edge-, nicht richtungs-aufgeloest).
            // Viel Durchgang = "schlecht" (rot). Ohne Sample-Daten (Einschwingphase/leere Edge) neutral-gruen —
            // keine Fahrzeuge heisst auch kein Durchgangsverkehr.
            float throughGoodness = 1f;
            if (m_Options.m_ColorMode == 3 && m_EdgeStats.TryGetValue(entity, out float2 edgeStats))
            {
                throughGoodness = ThroughGoodnessOf(edgeStats); // V442.6: geteilte Formel-Quelle (x<0.5 -> 1, bit-identisch)
            }

            // V427.18 (P4 Hoehen-Fix): Das Composition-Elevated-Flag kippt erst, wenn BEIDE Enden ueber
            // 2x ElevationLimit liegen (NetCompositionHelpers.cs:1717) — Rampen/Anschluesse blieben
            // Projected und klebten auf dem Terrain unter der Fahrbahn. Jetzt entscheidet zusaetzlich
            // die ECHTE End-Node-Elevation (Vanilla-Muster BuildingLotRenderSystem.cs:189); absolute
            // Baender bekommen DepthFadeBelow (GuideLinesSystem.cs:293) statt hart zu clippen.
            bool offGround = (compositionData.m_Flags.m_General & CompositionFlags.General.Elevated) != 0;
            if (m_ElevationLookup.TryGetComponent(startNode, out Game.Net.Elevation elevS)
                && math.cmax(elevS.m_Elevation) > OFF_GROUND_THRESHOLD)
                offGround = true;
            if (m_ElevationLookup.TryGetComponent(endNode, out Game.Net.Elevation elevE)
                && math.cmax(elevE.m_Elevation) > OFF_GROUND_THRESHOLD)
                offGround = true;
            OverlayRenderSystem.StyleFlags style = offGround
                ? OverlayRenderSystem.StyleFlags.DepthFadeBelow
                : OverlayRenderSystem.StyleFlags.Projected;
            // V427.11: PROPORTIONALE Breiten-Basis (Zessons-Modell) — LaneZahl der Richtung x Nominalbreite;
            // die Staffelung 2x2/2x3/asymmetrisch ergibt sich automatisch aus nFwd/nBwd.
            // V427.15: Strang = Edge-Kurve, seitlich auf das gemessene Lane-Mittel versetzt. Die Kurve
            // der RUECKWAERTS-Richtung wird nach dem Versatz UMGEDREHT (laeuft dann in Fahrtrichtung,
            // Guide §5.3) -> Start/End-Nodes fuer die Glaettung entsprechend GESWAPPT uebergeben.
            // V427.9 Review-Fix: Einbahn erzeugt nur EIN Band -> am Node mit Gewicht 2 zaehlen (voller
            // Edge-Beitrag), sonst faellt eine Einbahn-zu-Einbahn-Kreuzung (agg.z=2) unter die
            // Sackgassen-Schwelle (<2.5) und wuerde faelschlich gefadet.
            float sampleWeight = (nFwd == 0 || nBwd == 0) ? 2f : 1f;
            // V427.18 (P2/P3): Arm-Zahl beider Enden entscheidet Trimm UND Kappen-Rundung.
            // 2 Arme = Durchlauf-Stoss (stumpf, kein Trimm — Baender stossen buendig);
            // 1 Arm = Sackgasse (rund + Fade); >=3 = Kreuzung (rund + Trimm auf den Kreuzungsrand,
            // exakt dorthin, wo die Lanes enden und die Konfluenz-Boegen ansetzen — Zessons' Modell:
            // "das Band splittet ab einem guenstigen Punkt").
            int armsStart = RoadArmCount(startNode);
            int armsEnd = RoadArmCount(endNode);
            // V427.22 (P1): rund nur an echten Sackgassen (arms < 2) statt an jeder Nicht-2-Arm-Stelle —
            // vorher rundeten auch arms>=3-Kreuzungen ihr Edge-Bandende, was zusammen mit den seit je
            // hart runden Connector-Boegen (s.u.) die Kapsel-/Perlenketten-Optik an Dock-Stellen erzeugte
            // (Trace H1, V427_21_Trace.md). arms==0 (Untergrund/keine SubLanes, RoadArmCount) faellt wie
            // zuvor unter "rund" (0 < 2 wie zuvor 0 != 2 — kein Verhaltensunterschied fuer diesen Fall).
            bool roundAtStart = armsStart < 2;
            bool roundAtEnd = armsEnd < 2;
            // V442.3 (PASS-THROUGH-LOFT — ersetzt die C3-Kink-Rundung V427.21/V427.32, Doku beim
            // Praedikat PASSTHROUGH_LOFT_MIN_DOT): 2-Arm-Nodes mit Kurswechsel > ~15 Grad bekommen
            // echte Loft-Boegen aus ProcessNode. Das Edge-Band trimmt dort wie an Kreuzungen auf
            // sein EIGENES Lane-Anschluss-Mittel (= Loft-Anker, bitgleiche V427.23-Kette) und
            // bleibt STUMPF — der Bogen schliesst buendig ueber die Mouth-/Exit-Map-Naht. Die
            // fruehere Kink-Rundung ist gegenstandslos: jeder Winkel, der IsSharpKink (>53 Grad)
            // zuendete, zuendet erst recht das Loft-Praedikat. roundAtStart/End bleiben damit
            // allein die Sackgassen-Kappen (arms < 2).
            bool loftAtStart = armsStart == 2
                && TryGetOtherArmTangentToNode(startNode, entity, out float3 otherTanToStart)
                && PassThroughLoft(EdgeTangentToNode(edgeCurve.m_Bezier, false), otherTanToStart);
            bool loftAtEnd = armsEnd == 2
                && TryGetOtherArmTangentToNode(endNode, entity, out float3 otherTanToEnd)
                && PassThroughLoft(EdgeTangentToNode(edgeCurve.m_Bezier, true), otherTanToEnd);
            if (nFwd > 0)
            {
                // V441.23 (SS3): echte Lane-Geometrie schlaegt den Skalar-Offset (Herleitung bei
                // den fullXF-Deklarationen). Fallback bleibt bit-identisch zum bisherigen Weg.
                Bezier4x3 strand; float len;
                // V442.12 (Abrundungs-Review, ersetzt den V441.25-NUDGE strukturell): Der
                // Voll-Span-Pfad gilt nur noch fuer REINE Voll-Span-Richtungen (nFullFwd == nFwd)
                // — dort ist das Kontrollpunkt-Mittel exakt die Buendelmitte und der fruehere
                // Lage-Nudge waere exakt 0 gewesen (latFwd und latFullF summieren dieselben
                // Lanes in derselben Reihenfolge). Richtungen MIT Teilstuecken gehen in den
                // V442.8-LSQ-Fit: der sampelt ALLE Lanes an den Stuetzstellen, an denen sie
                // wirklich existieren — die Buendelmitte wandert LOKAL zur Aufweitung, statt
                // dass ein KONSTANTER Bauch (der alte Nudge) die ganze Kurve fuer eine nur
                // abschnittsweise existierende Spur verschiebt. Genau dieser konstante Bauch
                // mit segmentweise wechselnder Seite war der strukturelle Kandidat fuer die
                // "Perlenketten"-Wellen (Zessons [1]); die Hypothese stirbt hier an der Wurzel
                // statt nur gemessen zu werden. Naht-Anker bleiben in BEIDEN Pfaden die
                // end-beruehrenden Mittel (V441.25-Garantie unveraendert).
                if (nFullFwd > 0 && nFullFwd == nFwd)
                {
                    float invF = 1f / nFullFwd;
                    Bezier4x3 laneMean = new Bezier4x3(fullAF * invF, fullBF * invF, fullCF * invF, fullDF * invF);
                    strand = laneMean;
                    len = fullLenF * invF;
                    m_DiagLaneCurveUsed++;
                }
                // V441.29: TEILSTUECK-FIT (s. Deklarations-Kommentar). Anker P0/P3 sind EXAKT die
                // Groessen, die der Trimm-Block unten ohnehin ansteuert — dadurch wird dessen
                // dAf/dDf hier zu 0 und die Naht-Anker sind per Konstruktion getroffen, statt
                // nachtraeglich korrigiert zu werden. Scheitert der Plausibilitaets-Guard, faellt
                // die Bedingung durch und der alte Offset-Weg greift (ehrlicher Fallback).
                // V442.15: TANGENTEN-GEBUNDEN (s. TryFitBezierLSQ-Kommentar). V442.16: Quelle
                // gewechselt von der Edge-CURVE-Endtangente (galt an der NODE-MITTE) auf die
                // BUENDEL-Tangente der anker-beruehrenden Lanes (gilt an der NODE-GRENZE, wo die
                // Anker wirklich liegen — Herleitung am Akku, s. tanStartF-Deklaration). Die
                // Loft-Gegenseite nutzt DIESELBE Summe ueber DIESELBE Lane-Menge (Arm-Scan in
                // ProcessNode) -> Naht C1 bleibt per Konstruktion; das PassThrough-GATE bleibt
                // bewusst auf der Curve-Quelle (reine Klassifikation, beidseitig bitgleich).
                else if (nStartFwd > 0 && nEndFwd > 0
                    && TryFitBezierLSQ(startSumFwd / nStartFwd, endSumFwd / nEndFwd,
                        math.normalizesafe(tanStartF, float3.zero),
                        math.normalizesafe(tanEndF, float3.zero),
                        sampF25, nSampF25, sampF50, nSampF50, sampF75, nSampF75,
                        out Bezier4x3 fitF, out float residF))
                {
                    strand = fitF;
                    m_DiagFitResidMaxCm = math.max(m_DiagFitResidMaxCm, (int)(residF * 100f)); // V442.15
                    m_DiagFitResidSumCm += (int)(residF * 100f); m_DiagFitResidN++;            // V442.20 (Mittel)
                    // Voll-Laenge aus den Teilstuecken: Summe der Lane-Laengen geteilt durch die
                    // Summe ihrer Edge-Anteile. Probe: 2 Voll-Lanes (100m, span 1) + 1 Halbe
                    // (50m, span 0.5) -> 250 / 2.5 = 100m, also die echte Edge-Laenge.
                    len = math.max(1f, laneLenSumF / math.max(1e-3f, spanFwd));
                    m_DiagLaneCurveSampled++;
                }
                else
                {
                    strand = OffsetCurve(edgeCurve.m_Bezier, latFwd / nFwd);
                    len = edgeCurve.m_Length;
                    m_DiagLaneCurveFallback++;
                }
                // Formerhaltender End-Trimm (a+b bzw. c+d gemeinsam verschieben -> Tangenten bleiben;
                // bei gekruemmten Edges Naeherung, bei geraden exakt). Laenge fuer Puls-Takt mitkuerzen.
                // Degenerations-Guard (Verifier-Fix, symmetrisch): BEIDE Deltas vorab gegen die
                // URSPRUENGLICHE Laenge pruefen — der sequenzielle Check trimmte auf kurzen Edges
                // nur das jeweils erste Ende (fwd/bwd gespiegelt = asymmetrische Bandenden).
                // V427.22 (P3, H3-Teilfix): Trimm-Gate von "arms>=3" auf "arms!=2" erweitert — Sackgassen
                // (arms<2) bekommen jetzt ebenfalls den Align auf das eigene Lane-Anschluss-Mittel (reiner
                // Geometrie-Genauigkeitsgewinn: strand.a/.d ist nur eine Skalar-Offset-Naeherung der Kurve,
                // startSumFwd/endSumFwd sind die ECHTEN Lane-Endpunkte; bei gekruemmten Edges weichen beide
                // voneinander ab, unabhaengig von der Node-Armzahl). arms==2 (Durchlauf-Stoss) bewusst NICHT
                // erweitert: die Praemisse "Lane-Anschluss-Mittel zweier Edges am selben Node fallen zusammen"
                // liess sich am Decomp NICHT bestaetigen (LaneSystem.cs FindAnchor ist pro Lane-PREFAB
                // authored/optional, deckt neu hinzukommende Lanes bei Spurzahl-Aenderung nicht ab) — siehe
                // Bericht V427_22_P3.md, Confession. Kein Blind-Bau dieses Teils.
                // V427.22 (P3, OPUS-Nachtrag): Auslassung von arms==2 BESTAETIGT (bewusst, kein Fix diese
                // Runde). Kernargument praezisiert und vom FindAnchor-Nebenpfad geloest: Weg a (Mini-Align auf
                // den EIGENEN Mittelwert) kann die beiden Band-Enden strukturell nie zur Deckung bringen —
                // endSumFwd/nFwd (Edge A) und startSumFwd/nFwd (Edge B) mitteln ueber UNTERSCHIEDLICHE
                // Lane-MENGEN, sobald nFwd differiert (genau der symmetrisch->asymmetrisch-Fall), und sind
                // dann i.A. ungleich SELBST bei perfekter Einzel-Lane-Kontinuitaet (reine Arithmetik, FindAnchor
                // irrelevant). Robust nur Weg b: EIN node-gemeinsamer Anker (z.B. (anchorIn[A]+anchorOut[B])/2)
                // auf BEIDE Baender — Pass-Umbau (Geometrie wird heute in Pass 1 gebacken, nodeAgg traegt
                // keine Positionen) + Wiederverwendung der Flow-Klassifikation aus ProcessNode
                // (laneFwd==nodeIsEnd in ProcessNode -> anchorIn/anchorOut-Zuweisung, das dort erst ab armCount>=3
                // laeuft). Braucht Build + Ingame-Validierung (Flip-Mapping-Risiko: falsche fwd/bwd-Paarung
                // = KREUZENDE Baender, schlimmer als der heutige Sprung), daher NICHT blind. Details + Spec:
                // V427_22_P3.md, Abschnitt OPUS-NACHTRAG.
                // V427.29 (Fix 1, REVERTIERT in V427.30): eigenes-Mittel-Trimm auch an arms==2 —
                // ingame widerlegt (Luecken an JEDEM Durchlauf-Stoss, weil sich jedes Band auf seine
                // EIGENEN Lane-Enden zurueckzog, + Sehnen-Ersatz kurzer Segmente durch den 0.7-Guard,
                // weil jetzt BEIDE Enden trimmen) — exakt die im OPUS-Nachtrag oben bewiesene
                // Fehlerklasse von Weg (a).
                // V427.30 (Weg b, Spec V427_22_P3.md §4): an 2-Arm-DURCHLAUF-Stoessen (kein SharpKink —
                // dort bleibt die C3-Rundung alleinige Korrektur, Spec §4 Punkt 4 "nicht doppelt
                // korrigieren") docken BEIDE Baender auf den node-gemeinsamen Anker (eigenes
                // Anschluss-Mittel + Partner-Mittel der anderen Edge)/2 — Koinzidenz per Konstruktion,
                // unabhaengig von der Spurzahl beiderseits (das eigene Mittel allein KANN die Naht nie
                // schliessen, s. Arithmetik-Beweis oben). Kein Partner gefunden (Einbahn-Gegenstoss,
                // fehlende Kfz-Lanes) -> Ende bleibt ungetrimmt wie V427.28 (ehrlicher Fallback statt
                // halber Korrektur). arms!=2 unveraendert V427.22/23.
                float3 dAf = float3.zero, dDf = float3.zero;
                // V429.0 (Stufe A): Naht-Schuebe laufen als WARP-Vektoren mit (end-lokal beim
                // Sampling angewendet) statt als dA/dD-Kontrollpunkt-Verschiebung — s. Konstanten.
                float3 warpAf = float3.zero, warpDf = float3.zero;
                // V427.31b: gemeinsame Seam-Breiten-Basis (0 = kein Seam) — beide Seiten der Naht
                // rechnen (nOwn+nPartner)/2*Nominal, also denselben Wert -> Breite am Stoss stetig.
                float seamBasisAf = 0f, seamBasisDf = 0f;
                // V441.29 (BREITEN-NAHT AN KREUZUNGEN — Zessons-Test 5, alle drei gruenen Kreise in
                // SS2). Das Feld traegt jetzt allgemein die ENDBEZOGENE Breiten-Basis; die
                // 2-Arm-Partnermittelung unten ueberschreibt sie fuer ihren Spezialfall.
                //
                // BEFUND: widthBasis war nFwd * Nominal, also die Zahl ALLER Fwd-Lane-Entities —
                // inklusive Teilstuecken. Eine Abbiegespur ueber EdgeDelta 0.7..1.0 macht aus einer
                // 2-spurigen Strasse nFwd=3, und das Band trug 12m ueber die GANZE Laenge, obwohl
                // es am anderen Ende physisch 8m ist. Der Connector-Mund dort rechnet aber
                // widthIn = cIn * Nominal aus den END-BERUEHRENDEN Lanes (=8m) -> 50% Sprung
                // genau an der Kreuzung. Das Log belegt die Haeufigkeit: 2108 von 4319 Richtungen
                // tragen Teilstuecke (49%), mit im Mittel 1,6 ueberzaehlten Spuren.
                // Abbiegespuren SITZEN an Kreuzungen — deshalb traf es genau die markierten Stellen.
                //
                // WARUM DAS PER KONSTRUKTION SCHLIESST: cIn benutzt [SICHER, Zeile ~1211 + eigener
                // Kommentar dort] denselben EDGE_DELTA_TOUCH-Filter wie nEndFwd/nStartFwd. Gleiche
                // Lane-Menge, gleiche Formel -> bitgleiche Breite auf beiden Naht-Seiten, ohne
                // Glaettung. (SmoothWidthBasis reparierte bisher nachtraeglich, was hier gar nicht
                // erst entsteht.)
                //
                // ZWEITER, GROESSERER BEFUND [SELBSTKORREKTUR: die erste Fassung dieses Kommentars
                // behauptete "bit-identisch fuer Strassen ohne Teilstuecke" — das ist FALSCH, und
                // beim Nachlesen von SmoothWidthBasis wurde daraus der eigentliche Fund]:
                // Ohne gesetzte seamBasis nahm Pass 3 SmoothWidthBasis = (eigeneBasis +
                // Knotenmittel)/2 (AggregateJob.cs:835). Diese Glaettung zieht aber NUR die
                // Edge-Seite der Naht — der Connector-Mund rechnet unveraendert widthIn = cIn *
                // Nominal. Rechenbeispiel: 4-spurige Hauptstrasse an einer Kreuzung mit zwei
                // 2-spurigen Nebenstrassen -> Knotenmittel ~10,7m, Edge-Band (16+10,7)/2 = 13,3m,
                // Mund 16m. Die Glaettung ERZEUGT also einen 20%-Sprung, statt einen zu schliessen.
                // Sie war fuer EDGE-GRENZEN gedacht (V427.16: Spurzahl-Wechsel weich ueberblenden),
                // und dort bleibt sie vollstaendig erhalten — an 2-Arm-Stoessen ueberschreibt der
                // Partner-Zweig unten diese Werte mit der gemeinsamen Basis. An echten Kreuzungen
                // war ihre Wirkung ein Nebeneffekt, kein Design-Ziel.
                // EHRLICH ZUM UMFANG: das ist damit KEINE auf 49% begrenzte Aenderung, sondern
                // wirkt an jeder Kreuzung mit ungleich breiten Armen. Sie ist trotzdem die
                // richtige — eine Breite, die nicht zur Nachbarbreite passt, ist genau der Befund.
                // Zaehler 0 (kein beruehrendes Lane-Ende) laesst das Feld auf 0, und Pass 3 faellt
                // per bestehendem "> 0.5f"-Guard auf den alten Weg zurueck.
                // [SELBSTKORREKTUR V441.29b] Der Wert geht in ein EIGENES Feld (endBasis*), NICHT
                // in seamBasis* — jenes ist zugleich der 2-Arm-Seam-Marker fuer den Weld in
                // MeshJobs, und ihn an Kreuzungen zu setzen war ein Regressions-Bug (s. RawBand).
                // V441.36: echte Breiten-Summe statt Anzahl x Nominal.
                float endBasisAf = nStartFwd > 0 ? wStartFwd : 0f;
                float endBasisDf = nEndFwd > 0 ? wEndFwd : 0f;
                // V441.43 (FINDING 4): endbezogenes VOLUMEN aus derselben Lane-Menge wie die
                // Basis daneben. Sentinel ist -1 (nicht 0 wie bei der Basis!) — eine leere
                // Strasse hat legitim volume01 == 0, ein 0-Guard wuerde sie mit "kein Wert"
                // verwechseln. Gleiche Konvention wie m_SourceGoodness/m_MouthVol01 (>= 0f).
                // OHNE Flow-Daten bewusst KEIN Wert: BlendSpeedVolume liefert dann den
                // Neutral-Platzhalter 0.07, und den als "gemessenes Volumen" weiterzureichen
                // waere eine Luege — Pass 3 faellt in dem Fall auf m_Volume01 zurueck.
                // diagLaneClass bleibt DEFAULT false: diese Aufrufe duerfen die Last/Spuren-
                // Statistik nicht mitfuellen, sonst zaehlte jedes Edge-Band dreifach.
                float endVolAf = -1f, endVolDf = -1f;
                if (nStartFwd > 0 && flowStartF)
                    BlendSpeedVolume(flowStartF, durStartF, distStartF, nStartFwd, out _, out endVolAf, out _);
                if (nEndFwd > 0 && flowEndF)
                    BlendSpeedVolume(flowEndF, durEndF, distEndF, nEndFwd, out _, out endVolDf, out _);
                // V442.5 (endbezogene FARB-Goodness, s. RawBand-Feld): DIESELBE Formel-Quelle
                // (ComputeArmSourceGoodness) und DIESELBEN beruehrenden Lane-Summen, aus denen
                // der Mund der Gegenseite seine m_SourceGoodness bildet — die Naht-Farbe
                // schliesst damit in Modus 0 UND 1 per Konstruktion (V441.61 schloss nur 1).
                // Neutral/Einschwingphase liefert -1 (KEIN 0.07-Platzhalter als Messwert —
                // exakt die V441.43-Ehrlichkeitslinie; der alte Modus-1-Weg las den
                // Platzhalter im Grenzfall "Flow-Komponente da, Werte ~0" noch mit).
                float endGoodAf = nStartFwd > 0 ? ComputeArmSourceGoodness(durStartF, distStartF, nStartFwd) : -1f;
                float endGoodDf = nEndFwd > 0 ? ComputeArmSourceGoodness(durEndF, distEndF, nEndFwd) : -1f;
                // V427.32 (ROUND-JOIN + EHRLICHE ENDEN, Zessons-Review): (1) Der gemeinsame Anker gilt
                // jetzt AUCH an SharpKink-Stoessen — beide Baender enden am SELBEN Punkt, und die
                // dort weiter aktiven runden Kappen BEIDER Seiten bilden um diesen Punkt zusammen
                // einen ROUND-JOIN (Vektorgrafik-Muster stroke-linejoin:round; gleiche Kappen-Radien
                // dank Seam-Basis). Vorher (V427.30-Gate "!roundAtStart") endeten Kink-Baender
                // ungetrimmt an ZWEI verschiedenen Roh-Offset-Punkten in zwei verschiedenen
                // Strassen-Rahmen ("Kante trifft Kante", willkuerliche End-/Startpunkte).
                // (2) Findet der Partner-Scan KEINEN Anschluss-Strom (Einbahn-Gegenstoss, Partner
                // ohne passende Kfz-Lanes), endet/beginnt der Strom dort FAKTISCH -> runde Kappe +
                // Fade statt harter Zufallskante (Overrides pro Strom-Ende, in TryAddBand gereicht).
                bool roundStartF = roundAtStart, roundEndF = roundAtEnd;
                bool fadeStartF = armsStart < 2, fadeEndF = armsEnd < 2;
                // V427.34: alle Anker-Mittel auf die END-BERUEHRENDEN Zaehler umgestellt (nStartFwd/
                // nEndFwd statt nFwd) — Teilstueck-Filter, s. EDGE_DELTA_TOUCH. Zaehler 0 (kein
                // beruehrendes Lane-Ende): an arms!=2 ehrlich UNGETRIMMT; an arms==2 = Strom endet
                // faktisch -> round/fade-Zweig (wie kein-Partner).
                if (armsStart != 2)
                {
                    if (nStartFwd > 0)
                        dAf = startSumFwd / nStartFwd - strand.a;
                }
                else if (nStartFwd > 0 && TryGetSeamPartnerMean(startNode, entity, true, out float3 pAf, out int nPAf))
                {
                    if (loftAtStart)
                    {
                        // V442.3 (PASS-THROUGH-LOFT): Der Node-Bogen kommt jetzt vom Loft-Band —
                        // aufs EIGENE Anschluss-Mittel trimmen (exakt der arms!=2-Weg; das Mittel
                        // IST der Loft-Anker, V427.23-Bitgleichheits-Kette). KEIN seamBasis: das
                        // Ende ist eine echte Mund-Naht statt eines Weld-Stosses — damit
                        // registriert es auch in die Exit-/Mouth-Map (deren Filter schliesst
                        // SeamBasis-Enden aus). TryGetSeamPartnerMean bleibt als EXISTENZ-Wache:
                        // ohne Partner-Strom zeichnet auch ProcessNode nichts (gleiche Lane-
                        // Filterkette) -> dann round/fade unten statt nacktem Stumpf.
                        dAf = startSumFwd / nStartFwd - strand.a;
                    }
                    else
                    {
                        // V429.0: Warp statt Kontrollpunkt-Schub (Kirschtal-Wurzelfix); Kink-Deckel
                        // entfaellt — der Warp KANN nicht scheren, die Ecke wird zum Bogen.
                        warpAf = (startSumFwd / nStartFwd + pAf) * 0.5f - strand.a; // fwd .a am startNode = ABFAHREND -> Partner ANKOMMEND
                        // V441.36: eigene Seite mit ECHTEN Breiten, Partner ueber seine Lane-ZAHL
                        // (TryGetSeamPartnerMean liefert nur sie). Die Naeherung betrifft damit nur
                        // noch die Partner-Haelfte und nur, wenn dessen Spuren von der Nominalbreite
                        // abweichen — vorher galt sie fuer beide Haelften.
                        seamBasisAf = (wStartFwd + nPAf * LANE_NOMINAL_WIDTH) * 0.5f;
                    }
                }
                else
                {
                    roundStartF = true; // V427.32: kein Anschluss-Strom -> ehrliches weiches Strom-Ende
                    fadeStartF = true;
                }
                if (armsEnd != 2)
                {
                    if (nEndFwd > 0)
                        dDf = endSumFwd / nEndFwd - strand.d;
                }
                else if (nEndFwd > 0 && TryGetSeamPartnerMean(endNode, entity, false, out float3 pDf, out int nPDf))
                {
                    if (loftAtEnd)
                    {
                        dDf = endSumFwd / nEndFwd - strand.d; // V442.3: Loft uebernimmt den Bogen (s. Start-Zweig)
                    }
                    else
                    {
                        warpDf = (endSumFwd / nEndFwd + pDf) * 0.5f - strand.d; // V429.0 Warp; fwd .d am endNode = ANKOMMEND -> Partner ABFAHREND
                        seamBasisDf = (wEndFwd + nPDf * LANE_NOMINAL_WIDTH) * 0.5f; // V441.36
                    }
                }
                else
                {
                    roundEndF = true;
                    fadeEndF = true;
                }
                // V427.23 (Dock-Exaktheit, Sweep W1; Formeln V427.34 nachgezogen): Die ENDPUNKTE des
                // Bandes werden IMMER voll auf die Lane-Anschluss-Anker gelegt (a -> startSumFwd/nStartFwd,
                // d -> endSumFwd/nEndFwd; seit V427.34 zaehlen NUR end-beruehrende Lanes) — exakt die
                // Punkte, die ProcessNode als anchorIn/anchorOut fuer die andockenden Connector-Boegen nutzt.
                // BEWEIS der Deckungsgleichheit: die Lane-Filterkette hier (Iterate Fwd-Block, Master/CarLane/
                // EdgeLane/nichtdegeneriert/Curve, PLUS V427.34-Touch-Bedingung) ist identisch zu der in
                // ProcessNodes Arm-Scan (dort dieselbe Touch-Bedingung gespiegelt);
                // fuer einen Arm E mit E.m_End==Node akkumuliert ProcessNode sumIn += armCurve.d exakt ueber
                // dieselben Fwd-Lanes -> anchorIn[E] == endSumFwd/nEndFwd BITGLEICH. Damit ist "Band-Ende ==
                // Bogen-Start" strukturell garantiert (nicht mehr nur im ungetrimmten Fall). Die fruehere
                // V427.22-Skalierung zog BEIDE Deltas herunter und damit die Enden VOM Anker weg -> genau die
                // beobachtete Dock-Luecke. Der Cusp-Schutz (Kurvenmitte laeuft bei sehr kurzen Bloecken mit
                // grossem Setback zurueck) bleibt erhalten, wirkt aber jetzt NUR auf die INNEREN Kontroll-
                // punkte (b/c): sie behalten den auf 0.7*len gedeckelten Shift, die Endpunkte docken exakt.
                // Regelfall (scaleF==1) bit-identisch zum bisherigen Verhalten (a+dAf, b+dAf, c+dDf, d+dDf).
                // V427.23b (Fable, Pruefer-Fund): Die Endpunkt-voll/innen-gedeckelt-Asymmetrie faltete
                // die Kurvenmitte im Extremfall unbegrenzt (B'(0.5)=0.75*[(c+d)-(a+b)] — dieselbe
                // Tangenten-Knick-Klasse wie das V427.18-0.35-Mitziehen). Elegant statt gedeckelt:
                // REGELFALL (Trimms < 70% der Laenge) = formerhaltende Voll-Verschiebung beider
                // Haelften (bit-identisch zu V427.22-scale==1, Dock exakt, Tangenten exakt).
                // EXTREMFALL = die Edge liegt praktisch komplett in den Kreuzungs-Vorfeldern ->
                // ehrliches GERADES Verbindungsstueck zwischen den Ankern (dockt exakt, faltungsfrei
                // per Konstruktion, Laenge = echte Distanz statt ungedeckelter Rohabzug).
                float sumF = math.length(dAf) + math.length(dDf);
                if (sumF < len * 0.7f)
                {
                    // V427.30b: Laengen-Anpassung PROJIZIERT statt pauschal len-sumF — der Betrags-
                    // Abzug behandelte JEDE Verschiebung als Kuerzung: an Weg-b-Naehten (arms==2)
                    // waechst das Band aber in den Node hinein (len muss STEIGEN), und laterale
                    // Anteile aendern die Bogenlaenge gar nicht. Projektion auf die End-Tangenten
                    // ist vorzeichenrichtig (Retraktion subtrahiert, Extension addiert); der
                    // 0.7-Form-Guard bleibt bewusst betragsbasiert (Form-Verzerrung kennt kein
                    // Vorzeichen). Wirkt nur auf den Puls-Takt (m_Length), nicht auf die Geometrie.
                    float3 tAf = math.normalizesafe(strand.b - strand.a, float3.zero);
                    float3 tDf = math.normalizesafe(strand.d - strand.c, float3.zero);
                    len = math.max(1f, len - math.dot(dAf, tAf) + math.dot(dDf, tDf));
                    strand = new Bezier4x3(strand.a + dAf, strand.b + dAf, strand.c + dDf, strand.d + dDf);
                }
                else
                {
                    m_DiagTrimmExtreme++; // V427.23b: Extremfall-Telemetrie
                    float3 na = strand.a + dAf;
                    float3 nd = strand.d + dDf;
                    // V427.33 (Testrunden-Fund Flurstrasse): die GERADE Sehne ersetzte auf kurzen
                    // KURVIGEN Segmenten die Strassenform durch eine Diagonale ("Knick, schlaegt
                    // woanders hin aus") — und seit Weg b trimmen mehr Enden, der Fall feuert oefter.
                    // Jetzt TANGENTEN-TREU: Hermite zwischen den exakten Ankern mit den ORIGINAL-
                    // End-Tangenten des Strands; Hebel dist/3, aber mit saturate(dot(tan,chord))
                    // skaliert -> zeigt eine Tangente von der Sehne weg/rueckwaerts, faellt ihr Hebel
                    // gegen 0 und die Kurve degeneriert kontrolliert zur alten Sehne (fold-sicher,
                    // Faltung braeuchte negative Chord-Projektion, die saturate ausschliesst).
                    // Dock-Punkte bleiben EXAKT na/nd, Laenge weiterhin ehrliche Distanz.
                    float distEf = math.distance(na, nd);
                    float3 chordF = math.normalizesafe(nd - na, float3.zero);
                    float3 tEAf = math.normalizesafe(strand.b - strand.a, float3.zero);
                    float3 tEDf = math.normalizesafe(strand.d - strand.c, float3.zero);
                    strand = new Bezier4x3(na,
                        na + tEAf * (distEf / 3f * math.saturate(math.dot(tEAf, chordF))),
                        nd - tEDf * (distEf / 3f * math.saturate(math.dot(tEDf, chordF))),
                        nd);
                    len = math.max(1f, distEf);
                }
                TryAddBand(strand, len,
                    durationFwd, distanceFwd, pollutionPerMeter, throughGoodness, startNode, endNode, style, greenWave,
                    wSumFwd, false, sampleWeight, flowFwd, roundStartF, roundEndF, // V441.36: echte Breiten-Summe
                    fadeStartF, fadeEndF, // V427.20 (B2) + V427.32: Arm-Zahl-Fade + Kein-Anschluss-Fade
                    -1f, // V427.22 (P2, H6): Edge-Baender haben keinen Quell-Arm-Wert (nur Connectors)
                    seamBasisAf, seamBasisDf, // V427.31b: Seam-Breiten-Basis (0 = kein 2-Arm-Seam)
                    warpAf, warpDf, // V429.0: end-lokaler Naht-Warp
                    endBasisAf, endBasisDf, // V441.29b: endbezogene Breite (getrennt vom Seam-Marker)
                    // V441.50 [KRITISCHER PARAMETER-VERSATZ, Zessons-Test V441.49 — DIE Ursache fast
                    // aller Optik-Befunde dieser Runde]. Hier stand POSITIONELL "nFwd, endVolAf,
                    // endVolDf" — die Signatur erwartet an diesen drei Stellen aber
                    // "endVol01Start, endVol01End, laneCountIn". Grund: V441.36 haengte laneCountIn
                    // ans Ende, V441.43 schob endVol01* DAVOR ein; die Aufrufer wurden nicht
                    // mitgezogen. Alle fuenf Parameter sind float -> der Compiler schweigt.
                    // WAS DAS ANRICHTETE (am Log belegt, FillDelta max 7,962 = |8 Spuren - 0,04|):
                    //   m_EndVol01Start bekam die SPURZAHL statt eines Volumens in [0,1]. Da der
                    //   Sentinel-Guard ">= 0f" gegen eine Spurzahl immer wahr ist, floss sie
                    //   ungebremst in lerp(ADER_FILL_MIN, ADER_FILL_MAX, v) und EXTRAPOLIERTE:
                    //   1 Spur -> 0,45 (Fill-Maximum, Volumensignal tot), 4 Spuren -> 0,90,
                    //   8 Spuren -> 1,50 = 3,3x zu breite Baender (Zessons: "ungewollte superdicke").
                    //   Zugleich rechnete der Kreuzungs-Mund korrekt mit m_MouthVol01 in [0,1] —
                    //   daher der harte Breiten-/Farbsprung an JEDER Naht (Zessons: "Kanten,
                    //   anknuepfpunkte, versetzte Straenge, kantige Uebergaenge").
                    //   Und laneCountIn bekam ein Volumen < 1, womit max(1f, laneCount) die
                    //   Spur-Normierung komplett abschaltete (Log-Fingerabdruck: "Last/Spuren
                    //   2=-(n=0)" — eine Spurzahl zwischen 2 und 3 kann ein Volumen nie liefern).
                    // BENANNTE ARGUMENTE ab jetzt: der Compiler bindet ueber den Namen, damit ist
                    // die Fehlerklasse strukturell geschlossen statt nur einmal korrigiert.
                    endVol01Start: endVolAf, endVol01End: endVolDf, // V441.43 (FINDING 4): endbezogenes Volumen, gleiche Lane-Menge wie die Basis
                    laneCountIn: nFwd,      // V441.36: Spurzahl explizit (nicht mehr aus der Breite rueckgerechnet)
                    endGood01Start: endGoodAf, endGood01End: endGoodDf); // V442.5: endbezogene Farb-Goodness
            }
            if (nBwd > 0)
            {
                // Bwd-Strang laeuft in Fahrtrichtung: sein .a liegt am endNode, sein .d am startNode;
                // bwd-Lanes beginnen (.a) am Edge-ENDE und enden (.d) am Edge-START.
                // V441.23 (SS3): wie im Fwd-Zweig. KEIN ReverseCurve auf dem Lane-Pfad — bwd-Lane-
                // Kurven laufen bereits Edge-Ende -> Edge-Start, also in Fahrtrichtung (s. dort).
                Bezier4x3 strand; float len;
                // V442.12: gespiegelte Pfad-Wahl (Herleitung im Fwd-Zweig) — reiner Voll-Span
                // nimmt das Kontrollpunkt-Mittel, Teilstueck-Richtungen den LSQ-Fit.
                if (nFullBwd > 0 && nFullBwd == nBwd)
                {
                    float invB = 1f / nFullBwd;
                    Bezier4x3 laneMeanB = new Bezier4x3(fullAB * invB, fullBB * invB, fullCB * invB, fullDB * invB);
                    strand = laneMeanB;
                    len = fullLenB * invB;
                    m_DiagLaneCurveUsed++;
                }
                // V441.29: gespiegelter Teilstueck-Fit. KEIN ReverseCurve — startSumBwd sammelt die
                // .a-Punkte am Edge-ENDE und endSumBwd die .d-Punkte am Edge-START, die Anker
                // liegen also bereits in Band-Reihenfolge (genau wie im Voll-Span-Pfad darueber,
                // der aus demselben Grund keins braucht). V442.15: TANGENTEN-GEBUNDEN, exakt
                // gespiegelt zum Fwd-Zweig. V442.16: Buendel-Tangenten statt Curve-Endtangenten
                // (Herleitung s. Fwd-Zweig/tanStartF-Deklaration); die bwd-Akkus laufen wie die
                // bwd-Lane-Kurven bereits in Fahrtrichtung — kein Vorzeichen-Dreher noetig.
                else if (nStartBwd > 0 && nEndBwd > 0
                    && TryFitBezierLSQ(startSumBwd / nStartBwd, endSumBwd / nEndBwd,
                        math.normalizesafe(tanStartB, float3.zero),
                        math.normalizesafe(tanEndB, float3.zero),
                        sampB25, nSampB25, sampB50, nSampB50, sampB75, nSampB75,
                        out Bezier4x3 fitB, out float residB))
                {
                    strand = fitB;
                    m_DiagFitResidMaxCm = math.max(m_DiagFitResidMaxCm, (int)(residB * 100f)); // V442.15
                    m_DiagFitResidSumCm += (int)(residB * 100f); m_DiagFitResidN++;            // V442.20 (Mittel)
                    len = math.max(1f, laneLenSumB / math.max(1e-3f, spanBwd));
                    m_DiagLaneCurveSampled++;
                }
                else
                {
                    strand = ReverseCurve(OffsetCurve(edgeCurve.m_Bezier, latBwd / nBwd));
                    len = edgeCurve.m_Length;
                    m_DiagLaneCurveFallback++;
                }
                // V427.29 (Fix 1, REVERTIERT in V427.30) / V427.30 (Weg b): identisch zum Fwd-Zweig
                // oben, Zuordnung GESWAPPT (dAb<->armsEnd, dDb<->armsStart): der bwd-Strang faehrt mit
                // .a am endNode AB (Partner dort ANKOMMEND) und kommt mit .d am startNode AN (Partner
                // dort ABFAHREND).
                float3 dAb = float3.zero, dDb = float3.zero;
                float3 warpAb = float3.zero, warpDb = float3.zero; // V429.0: wie Fwd-Zweig
                float seamBasisAb = 0f, seamBasisDb = 0f; // V427.31b: wie Fwd-Zweig
                // V441.29(b): endbezogene Breiten-Basis, exakt gespiegelt zum Fwd-Zweig (Herleitung
                // und Regressions-Argument dort). Zuordnung wie im uebrigen Bwd-Block: Band-.a
                // liegt am endNode -> nStartBwd, Band-.d am startNode -> nEndBwd.
                // V441.36: echte Breiten-Summe statt Anzahl x Nominal.
                float endBasisAb = nStartBwd > 0 ? wStartBwd : 0f;
                float endBasisDb = nEndBwd > 0 ? wEndBwd : 0f;
                // V441.43 (FINDING 4): gespiegelt, gleiche Band-Reihenfolge wie endBasisAb/Db.
                float endVolAb = -1f, endVolDb = -1f;
                if (nStartBwd > 0 && flowStartB)
                    BlendSpeedVolume(flowStartB, durStartB, distStartB, nStartBwd, out _, out endVolAb, out _);
                if (nEndBwd > 0 && flowEndB)
                    BlendSpeedVolume(flowEndB, durEndB, distEndB, nEndBwd, out _, out endVolDb, out _);
                // V442.5: endbezogene Farb-Goodness, gespiegelt zum Fwd-Zweig (Herleitung dort).
                float endGoodAb = nStartBwd > 0 ? ComputeArmSourceGoodness(durStartB, distStartB, nStartBwd) : -1f;
                float endGoodDb = nEndBwd > 0 ? ComputeArmSourceGoodness(durEndB, distEndB, nEndBwd) : -1f;
                // V427.32: Round-Join + ehrliche Enden wie im Fwd-Zweig; lokale Kappen-/Fade-Flags
                // in BAND-Reihenfolge (Band-.a liegt am endNode -> Start-Flags aus den End-Groessen).
                bool roundStartB = roundAtEnd, roundEndB = roundAtStart;
                bool fadeStartB = armsEnd < 2, fadeEndB = armsStart < 2;
                // V427.34: identischer Teilstueck-Filter wie im Fwd-Zweig (nStartBwd = .a am endNode,
                // nEndBwd = .d am startNode).
                if (armsEnd != 2)
                {
                    if (nStartBwd > 0)
                        dAb = startSumBwd / nStartBwd - strand.a;
                }
                else if (nStartBwd > 0 && TryGetSeamPartnerMean(endNode, entity, true, out float3 pAb, out int nPAb))
                {
                    if (loftAtEnd)
                    {
                        dAb = startSumBwd / nStartBwd - strand.a; // V442.3: Loft uebernimmt den Bogen (bwd .a am endNode)
                    }
                    else
                    {
                        warpAb = (startSumBwd / nStartBwd + pAb) * 0.5f - strand.a; // V429.0 Warp; bwd .a am endNode
                        // V451.0 (Polish B-2): wie der Fwd-Zweig seit V441.36 — eigene Seite mit ECHTEN Breiten
                        // (wStartBwd, gesammelt wie wStartFwd), Partner ueber seine Lane-Zahl. Der Bwd-Zweig war bei
                        // V441.36 nicht nachgezogen und rechnete beide Haelften mit der Nominalbreite; die Weld-Basis
                        // (RegisterWeld/TryGetWeld mittelt beide Partner) wich damit an jeder 2-Arm-Naht mit
                        // Bwd-Spuren != 4 m von der Fwd-Seite ab. Marker-Charakter (> 0.5f bei nStartBwd > 0) bleibt.
                        seamBasisAb = (wStartBwd + nPAb * LANE_NOMINAL_WIDTH) * 0.5f;
                    }
                }
                else
                {
                    roundStartB = true; // V427.32: kein Anschluss-Strom -> ehrliches weiches Strom-Ende
                    fadeStartB = true;
                }
                if (armsStart != 2)
                {
                    if (nEndBwd > 0)
                        dDb = endSumBwd / nEndBwd - strand.d;
                }
                else if (nEndBwd > 0 && TryGetSeamPartnerMean(startNode, entity, false, out float3 pDb, out int nPDb))
                {
                    if (loftAtStart)
                    {
                        dDb = endSumBwd / nEndBwd - strand.d; // V442.3: Loft uebernimmt den Bogen (bwd .d am startNode)
                    }
                    else
                    {
                        warpDb = (endSumBwd / nEndBwd + pDb) * 0.5f - strand.d; // V429.0 Warp; bwd .d am startNode
                        seamBasisDb = (wEndBwd + nPDb * LANE_NOMINAL_WIDTH) * 0.5f; // V451.0 (B-2), s. Start-Zweig
                    }
                }
                else
                {
                    roundEndB = true;
                    fadeEndB = true;
                }
                // V427.23 (Dock-Exaktheit, Sweep W1): identisch zum Fwd-Zweig — Endpunkte voll auf die
                // Anker (bwd-Strang: .a liegt am endNode == anchorOut dieses Arms dort, .d am startNode ==
                // anchorIn dieses Arms dort), nur die inneren Kontrollpunkte behalten den 0.7*len-Deckel.
                // Fwd/Bwd-Anker-Zuordnung (dAb<->armsEnd, dDb<->armsStart) UNVERAENDERT beibehalten.
                // V427.23b (Fable): identisch zum Fwd-Zweig — Regelfall formerhaltend voll,
                // Extremfall gerades Anker-Verbindungsstueck (Begruendung s.o.).
                float sumB = math.length(dAb) + math.length(dDb);
                if (sumB < len * 0.7f)
                {
                    // V427.30b: projizierte Laengen-Anpassung, identisch zum Fwd-Zweig oben.
                    float3 tAb = math.normalizesafe(strand.b - strand.a, float3.zero);
                    float3 tDb = math.normalizesafe(strand.d - strand.c, float3.zero);
                    len = math.max(1f, len - math.dot(dAb, tAb) + math.dot(dDb, tDb));
                    strand = new Bezier4x3(strand.a + dAb, strand.b + dAb, strand.c + dDb, strand.d + dDb);
                }
                else
                {
                    m_DiagTrimmExtreme++; // V427.23b: Extremfall-Telemetrie
                    // V427.33: tangenten-treuer Extremfall, identisch zum Fwd-Zweig oben.
                    float3 na = strand.a + dAb;
                    float3 nd = strand.d + dDb;
                    float distEb = math.distance(na, nd);
                    float3 chordB = math.normalizesafe(nd - na, float3.zero);
                    float3 tEAb = math.normalizesafe(strand.b - strand.a, float3.zero);
                    float3 tEDb = math.normalizesafe(strand.d - strand.c, float3.zero);
                    strand = new Bezier4x3(na,
                        na + tEAb * (distEb / 3f * math.saturate(math.dot(tEAb, chordB))),
                        nd - tEDb * (distEb / 3f * math.saturate(math.dot(tEDb, chordB))),
                        nd);
                    len = math.max(1f, distEb);
                }
                TryAddBand(strand, len,
                    durationBwd, distanceBwd, pollutionPerMeter, throughGoodness, endNode, startNode, style, greenWave,
                    wSumBwd, false, sampleWeight, flowBwd, roundStartB, roundEndB, // V441.36: echte Breiten-Summe
                    fadeStartB, fadeEndB, // V427.20 (B2) + V427.32: bereits in Band-Reihenfolge (geswappt initialisiert)
                    -1f, // V427.22 (P2, H6): Edge-Baender haben keinen Quell-Arm-Wert (nur Connectors)
                    seamBasisAb, seamBasisDb, // V427.31b: Band-.a liegt am endNode -> Ab zuerst (wie round/fade geswappt)
                    warpAb, warpDb, // V429.0: gleiche Band-Reihenfolge
                    endBasisAb, endBasisDb, // V441.29b: gleiche Band-Reihenfolge wie seamBasis
                    // V441.50: identischer Versatz wie im Fwd-Zweig (Herleitung dort) — beide
                    // Edge-Aufrufer waren betroffen, also JEDE Strasse in JEDER Richtung.
                    endVol01Start: endVolAb, endVol01End: endVolDb, // V441.43 (FINDING 4): gleiche Band-Reihenfolge
                    laneCountIn: nBwd,      // V441.36: Spurzahl explizit
                    endGood01Start: endGoodAb, endGood01End: endGoodDb); // V442.5: endbezogene Farb-Goodness
            }
        }

        // V427.15: parallele Versatz-Kurve — Kontrollpunkte quer zur lokalen Tangente verschoben
        // (WeaveCurve-Schema mit konstantem Vorzeichen); offset > 0 = rechts der Kurvenrichtung.
        // NaN-sicher via normalizesafe (degenerierte Kurzst-Edges).
        private static Bezier4x3 OffsetCurve(Bezier4x3 c, float offset)
        {
            // V441.16 (SS3-FIX, Ingame-Test 2): TILLER-HANSON/MITER — jede Kontrollpolygon-Ecke
            // wandert entlang IHRER Winkelhalbierenden, skaliert mit 1/cos(halber Eckwinkel).
            // Das ist exakt der Schnittpunkt der beiden PARALLEL verschobenen Polygonkanten
            // (Standardverfahren fuer Bezier-Offsets) und ersetzt die V427.24b-Mittenkompensation.
            // NACHGERECHNETER Max-Fehler gegen den echten Parallel-Offset (in % des Offsets):
            //   60 Grad 8.9->3.4 | 90 Grad 11.3->7.3 | 120 Grad 11.5->12.5 | 150 Grad 73.8->18.5 | 170 Grad 91.3->22.8
            // Der alte Ansatz war bei t=0.5 exakt, blendete aber ab ~120 Grad KOMPLETT aus
            // (smoothstep-Term) -> auf Schleifen/Auffahrten lief das Band bis ~3m neben der
            // Fahrbahn (genau der Effekt, den der alte Kommentar unten schon beschrieb).
            // INVARIANTEN, die das Verfahren geschenkt mitbringt:
            //  (a) ENDPUNKTE bit-identisch zur alten Formel (a+r0*offset, d+rEnd*offset) — alle
            //      Weld-Anker/Seam-Partner/Mate-Ketten sehen unveraenderte Positionen;
            //  (b) END-TANGENTEN exakt erhalten (parallel verschobene Kante => b'-a' || b-a; nur
            //      die Handle-LAENGE aendert sich) — darauf stuetzte sich die C3-Kink-Pruefung
            //      (IsSharpKink, V442.3 durch das PASS-THROUGH-LOFT-Praedikat ersetzt), und
            //      darauf stuetzt sich weiterhin, dass Tangenten-Konsumenten die ROHE und die
            //      versetzte Kurve austauschbar lesen duerfen;
            //  (c) GERADEN bit-identisch (alle Kanten-Normalen gleich -> Miter = r0, Skala 1).
            float2 dir0 = math.normalizesafe((c.b - c.a).xz, new float2(0f, 1f));
            float2 dirMid = math.normalizesafe((c.c - c.b).xz, dir0);
            float2 dir1 = math.normalizesafe((c.d - c.c).xz, dirMid);
            float3 r0 = new float3(dir0.y, 0f, -dir0.x);
            float3 rM2 = new float3(dirMid.y, 0f, -dirMid.x);
            float3 r1 = new float3(dir1.y, 0f, -dir1.x);
            return new Bezier4x3(
                c.a + r0 * offset,
                c.b + MiterShift(r0, rM2, offset),
                c.c + MiterShift(rM2, r1, offset),
                c.d + r1 * offset);
        }

        // V441.16: Eck-Versatz fuer OffsetCurve (s. dort). Winkelhalbierende der beiden
        // Kanten-Normalen, Laenge offset/cos(halber Eckwinkel) = Schnittpunkt der versetzten
        // Kanten. MITER-LIMIT deckelt echte Knicke (Haarnadel in EINER Bezier): ab ~120 Grad
        // Eckwinkel wuerde der exakte Schnittpunkt davonlaufen — dort lieber untersteuern als
        // einen Ausreisser zeichnen (normale Strassenboegen bleiben weit unter dem Limit).
        private const float OFFSET_MITER_LIMIT = 2f;

        private static float3 MiterShift(float3 nPrev, float3 nNext, float offset)
        {
            float3 m = math.normalizesafe(nPrev + nNext, nPrev);
            float scale = math.min(OFFSET_MITER_LIMIT, 1f / math.max(1e-3f, math.dot(m, nPrev)));
            return m * (offset * scale);
        }

        // HISTORIE der ersetzten Formel (V427.15 Endpunkt-Normalen + V427.24b Mitten-Kompensation
        // + V427.25 Ausblendung) — als Beleg erhalten, warum das Verfahren gewechselt wurde:
        //   V427.24b: "Reine Endpunkt-Normalen-Verschiebung UNTERSTEUERT auf gekruemmten Edges —
        //   B(0.5) erhaelt nur offset*cos(dTheta/2) statt offset (Bernstein: Mitten-Shift =
        //   (r0+r1)/2*offset); das Band wanderte am Kurven-Apex bis ~3m von der Fahrbahn ('neben
        //   der Strasse', wirkte wie ein Hoehen-Bug)." Kompensation war k = (4/3)*(1-cosHalf)*
        //   offset entlang der Mitten-Normale auf b UND c — hebt B(0.5) exakt auf den Soll-Offset.
        //   V427.25: Bei fast-antiparallelen Endtangenten (Haarnadel/S in EINEM Segment) waechst k
        //   gegen 1.33*offset waehrend rMid schlecht konditioniert ist -> Ausblendung per
        //   smoothstep(0.25, 0.5, cosHalf) = 120..151 Grad.
        // GENAU DIESE Ausblendung war der SS3-Befund: ab ~120 Grad blieb die volle Untersteuerung
        // uebrig (Max-Fehler 74-91% des Offsets). Das Miter-Verfahren braucht keine Fallunter-
        // scheidung — es ist ueber den ganzen Winkelbereich stabil (Zahlen s. OffsetCurve).

        // V441.36 (ECHTE SPURBREITE statt geratener Nominalbreite — Zessons-Direktive "erst schauen,
        // ob CS2 die Daten hat"): Lane -> PrefabRef -> NetLaneData.m_Width. Der Wert ist die VOLLE
        // Spurbreite in Metern [SICHER, drei Vanilla-Nutzungsstellen: LaneSystem.cs:763 rechnet
        // m_Width*0.5 als Radius, LaneOverlapSystem.cs:1167 *0.4, LaneSystem.cs:1964 *4/3].
        // WARUM DAS HIER MEHR IST ALS PRAEZISION: TTE laeuft neben RoadBuilder, wo Spurbreiten frei
        // definiert werden — eine feste Nominalbreite ist dort nicht ungenau, sondern falsch, und
        // zwar systematisch fuer jeden User dieser Mod. Vanilla allein deckt schon 3,0m (Gasse)
        // bis 3,75m (Autobahn) ab, das sind 25% Spanne auf einer Groesse, die JEDE Bandbreite und
        // die gesamte Sankey-Buchhaltung skaliert.
        // FALLBACK bleibt LANE_NOMINAL_WIDTH — er greift nur, wenn Prefab oder Komponente fehlen
        // (frisch gebakte Lanes, defekte Mod-Assets) oder die Breite unplausibel ist. Damit ist der
        // geratene Wert von der Regel zur Ausnahme geworden, statt umgekehrt.
        private float LaneWidth(Entity lane)
        {
            if (m_PrefabRefLookup.TryGetComponent(lane, out Game.Prefabs.PrefabRef pref)
                && m_NetLaneDataLookup.TryGetComponent(pref.m_Prefab, out Game.Prefabs.NetLaneData laneData)
                && laneData.m_Width > 0.1f && laneData.m_Width < 20f && math.isfinite(laneData.m_Width))
                return laneData.m_Width;
            return LANE_NOMINAL_WIDTH;
        }

        // V427.15: Kurve umdrehen (Rueckwaerts-Strang laeuft danach in Fahrtrichtung)
        private static Bezier4x3 ReverseCurve(Bezier4x3 c)
        {
            return new Bezier4x3(c.d, c.c, c.b, c.a);
        }

        // V441.29 (TEILSTUECK-GEOMETRIE, Teil 1 von 2): eine Lane an einer EDGE-Position abtasten.
        // Die Lane kennt nur ihre eigene Parametrisierung 0..1; welchen Abschnitt der Edge sie
        // dabei belegt, steht in EdgeDelta. Also wird die Edge-Position in die Lane-Position
        // zurueckgerechnet: u = (edgePos - delta.x) / (delta.y - delta.x). Das gilt vorzeichen-
        // richtig fuer BEIDE Richtungen, weil bei bwd-Lanes Zaehler und Nenner gemeinsam negativ
        // werden (delta.x > delta.y).
        // Deckt die Lane die Stelle nicht ab, traegt sie hier NICHTS bei — genau das macht den
        // Mittelwert korrekt: an einer Stelle, wo nur zwei von drei Spuren existieren, ist die
        // Buendelmitte das Mittel dieser ZWEI.
        private static void SampleLaneAt(in Bezier4x3 curve, float2 delta, float edgePos,
            ref float3 acc, ref int count)
        {
            float span = delta.y - delta.x;
            if (math.abs(span) < 1e-4f)
                return; // degenerierte Lane (wird oben ohnehin gefiltert; hier als Divisions-Schutz)
            float u = (edgePos - delta.x) / span;
            // Toleranz in LANE-Einheiten (nicht in Edge-Delta-Einheiten — bei einer Halb-Lane
            // entspraeche derselbe Edge-Betrag dem doppelten u). 0.02 laesst eine Lane, die
            // praktisch genau an der Abtaststelle endet, noch beitragen statt sie zu verlieren.
            if (u < -0.02f || u > 1.02f)
                return;
            acc += MathUtils.Position(curve, math.saturate(u));
            count++;
        }

        // V442.15 (Zessons Testrunde 5, [3] "Trunks schlagen weiter Haken" — ersetzt den
        // V442.8-FREI-LSQ): TANGENTEN-GEBUNDENER Least-Squares-Fit. Der V442.8-Fit loeste
        // b/c FREI in 3D — nur die Anker-POSITIONEN waren fest, die End-TANGENTEN nicht.
        // Die Naht-Gegenseite (Loft) startet aber mit der ECHTEN Edge-Tangente
        // (EdgeTangentToNode auf der Vanilla-Bezier): jede Winkelabweichung des freien Fits
        // wurde zum sichtbaren Naht-Knick, und Teilstueck-Richtungen (die einzigen im
        // LSQ-Pfad) entstehen genau an Kreuzungszufahrten (Abbiegespur-Aufweitungen) —
        // exakt die "Haken an Biegungs-Stellen". V442.8 hatte die Wellen der Interpolation
        // gegen freie Winkel getauscht; hier schliesst BEIDES in einer Familie:
        //   b = p0 + beta*tan0,  c = p3 - gamma*tan3   (tan0/tan3 = echte Edge-Tangenten,
        //   normiert; nur die HEBELLAENGEN beta/gamma >= 0 sind frei)
        // — das ist NetUtils.FitCurve-Prinzip (Anker + Richtungen fest, Handles vorwaerts
        // geklemmt, Decomp NetUtils.cs:107) plus Stuetzstellen-Kalibrierung der Hebel.
        // Die Kurve kommt damit PER KONSTRUKTION strassentreu an beiden Enden an (C1 zur
        // Vanilla-Geometrie — dasselbe Prinzip, mit dem das Spiel seine OePNV-Linien knick-
        // frei ueber Segmentgrenzen legt, Zessons' game.dll-Hinweis); ein Lane-Shift liegt
        // in den ANKERN (P0/P3 lateral versetzt) und wird als sanftes S abgebildet.
        // HERLEITUNG (Bernstein B1=3u(1-u)^2, B2=3u^2(1-u); R_i = S_i - (B0+B1)p0 - (B2+B3)p3):
        //   minimiere Sum_i |B1_i*beta*tan0 - B2_i*gamma*tan3 - R_i|^2
        //   Normalengleichungen mit F=Sum B1^2, G=Sum B2^2, H=Sum B1*B2, d=dot(tan0,tan3):
        //     [ F    -d*H ] [beta ]   [  Sum B1_i*(R_i.tan0) ]
        //     [-d*H    G  ] [gamma] = [ -Sum B2_i*(R_i.tan3) ]  -> Cramer (2x2).
        // DET-GUARD: det = F*G - d^2*H^2. Mit >=2 Stuetzstellen ist F*G > H^2 (Cauchy-
        // Schwarz strikt) — loesbar fuer JEDES d; mit EINER Stuetze ist det = H^2*(1-d^2),
        // loesbar solange die Tangenten nicht parallel sind (gerade Edge + 1 Stuetze ->
        // ehrlicher Fallback). 1e-4 trennt wie bisher sauber.
        // GEGENPROBE: Stuetzpunkte exakt auf einer Kubik MIT diesen Endtangenten ->
        // residuenfreie Reproduktion (LSQ trifft exakte Modelle exakt).
        // PLAUSIBILITAETS-NETZ (unveraendert V441.29): Handle-Limit gegen echte Entgleisungen
        // (degenerierte CS2-Geometrie); Halbkreis braucht Handle/Sehne 0.67, 2.0 laesst jede
        // reale Strassenform durch. NEGATIVE Hebel (Daten wollen rueckwaerts — die
        // LoftChordDegenerate-Klasse) werden wie bei FitCurve VORWAERTS geklemmt (1% Sehne);
        // der Rest landet ehrlich im Residuum (residMax, Diag-Slot 98).
        private const float FIT_HANDLE_LIMIT = 2f;

        private static void FitLsqAccum(float f, float g, float b0, float b3,
            float3 sample, float3 p0, float3 p3, float3 tan0, float3 tan3,
            ref float sff, ref float sfg, ref float sgg, ref float vf, ref float vg)
        {
            // R = Stuetzpunkt minus den FESTEN Kurvenanteil: b=p0+beta*tan0 traegt B1*p0,
            // c=p3-gamma*tan3 traegt B2*p3 — daher (B0+B1)p0 + (B2+B3)p3.
            float3 r = sample - (b0 + f) * p0 - (g + b3) * p3;
            sff += f * f; sfg += f * g; sgg += g * g;
            vf += f * math.dot(r, tan0); vg += g * math.dot(r, tan3);
        }

        private static bool TryFitBezierLSQ(float3 p0, float3 p3, float3 tan0, float3 tan3,
            float3 s25, int n25, float3 s50, int n50, float3 s75, int n75,
            out Bezier4x3 fit, out float residMax)
        {
            fit = default;
            residMax = 0f;
            // Degenerierte Edge-Tangenten (normalizesafe-Sentinel) -> kein Constraint moeglich,
            // ehrlicher Fallback auf den Offset-Weg (der ist per Konstruktion strassentreu).
            if (math.lengthsq(tan0) < 0.5f || math.lengthsq(tan3) < 0.5f)
                return false;
            float sff = 0f, sfg = 0f, sgg = 0f;
            float vf = 0f, vg = 0f;
            if (n25 > 0) FitLsqAccum(0.421875f, 0.140625f, 0.421875f, 0.015625f, s25 / n25, p0, p3, tan0, tan3, ref sff, ref sfg, ref sgg, ref vf, ref vg);
            if (n50 > 0) FitLsqAccum(0.375f, 0.375f, 0.125f, 0.125f, s50 / n50, p0, p3, tan0, tan3, ref sff, ref sfg, ref sgg, ref vf, ref vg);
            if (n75 > 0) FitLsqAccum(0.140625f, 0.421875f, 0.015625f, 0.421875f, s75 / n75, p0, p3, tan0, tan3, ref sff, ref sfg, ref sgg, ref vf, ref vg);
            float d = math.dot(tan0, tan3);
            float det = sff * sgg - d * d * sfg * sfg;
            if (det < 1e-4f)
                return false; // unterbestimmt (keine/eine parallele Stuetze) -> ehrlicher Fallback
            float invDet = 1f / det;
            float beta = (sgg * vf - d * sfg * vg) * invDet;
            float gamma = (d * sfg * vf - sff * vg) * invDet;
            if (!math.isfinite(beta) || !math.isfinite(gamma))
                return false;
            float chord = math.distance(p0, p3);
            // Vorwaerts-Klemme wie NetUtils.FitCurve (>= 1% Sehne, Decomp :107) — rueckwaerts
            // gerichtete Hebel-Wuensche sind die Degenerations-Klasse, nie eine Kurvenform.
            float hebelMin = 0.01f * chord;
            beta = math.max(beta, hebelMin);
            gamma = math.max(gamma, hebelMin);
            // Absolutboden 4m, damit sehr kurze Edges (Kreuzungs-Stummel) nicht am relativen
            // Limit scheitern, wo ein paar Meter Handle voellig normal sind.
            float lim = math.max(4f, chord * FIT_HANDLE_LIMIT);
            if (beta > lim || gamma > lim)
                return false; // Entgleisungs-Netz: ehrlicher Fallback statt hartem Clamp
            fit = new Bezier4x3(p0, p0 + beta * tan0, p3 - gamma * tan3, p3);
            // Ehrliches Guete-Mass des GEKLEMMTEN Modells: max. Abstand Stuetzpunkt <-> Kurve
            // an den Stuetz-Parametern (Diag-Slot 98) — zeigt, wo die Tangenten-Familie die
            // Buendelmitte schlecht trifft, statt es zu verstecken.
            if (n25 > 0) residMax = math.max(residMax, math.distance(s25 / n25, MathUtils.Position(fit, 0.25f)));
            if (n50 > 0) residMax = math.max(residMax, math.distance(s50 / n50, MathUtils.Position(fit, 0.5f)));
            if (n75 > 0) residMax = math.max(residMax, math.distance(s75 / n75, MathUtils.Position(fit, 0.75f)));
            return true;
        }

        // V427.24 (F2): rechts-Normale einer XZ-Tangente, IDENTISCHE Konvention wie OffsetCurve
        // (r0 = (dir.y, 0, -dir.x) fuer 3D-Punkte auf einer Kurve, hier direkt auf tan): fuer die
        // laterale Faecher-Versetzung der Konfluenz-Boegen (Quell-/Ziel-Arm-Querrichtung).
        private static float3 RightNormalXZ(float3 tan) => new float3(tan.z, 0f, -tan.x);

        // V427.31: LeverFactor (V427.24/26, winkelgedaempfter dist/3-Hebel) ENTFERNT — ersetzt durch
        // den Kreisbogen-Hebel direkt an der einzigen Nutzungsstelle in ProcessNode (Herleitung dort).
        // Die Daempfung bekaempfte Schlingen, indem sie Abbiegern den Hebel kuerzte — und erzeugte
        // damit genau die Eck-Knick-Optik, die Zessons' Delta-Vision widersprach.

        // V427.28 (P1): Dispose-Helper fuer die Arm-Container (Phase A; V442.13: skewOut ist mit
        // der Schraeg-Regression entfernt, es sind wieder 11), die VOR dem armCount-Gate
        // alloziert werden und an ALLEN 3 Exits (early-return, budget-skip, normal) freigegeben
        // werden muessen. Neue Container in Phase A: hier EINE Stelle statt 3 Exits pflegen —
        // NICHT hier verwaltete Nachzuegler (connWidthPre/armFill/armVol01/sourceGoodnessPerArm)
        // brauchen am Budget-Exit ihr EIGENES Dispose (V441.9-Fundklasse: armVol01 fehlte dort).
        private static void DisposeArmArrays(
            NativeArray<float3> anchorIn, NativeArray<float3> anchorOut,
            NativeArray<int> countIn, NativeArray<int> countOut,
            NativeArray<float> widthIn, NativeArray<float> widthOut, NativeArray<float> distIn, // V441.36
            NativeArray<float3> tanToNode,
            NativeArray<float4> durationInArm, NativeArray<float4> distanceInArm,
            NativeList<PathNodeArm> inNodes, NativeList<PathNodeArm> outNodes,
            // V441.67 [BEFUND D]: ANS ENDE angehaengt und von allen drei Aufrufstellen mit
            // BENANNTEN Argumenten befuellt. Grund ist die V441.50-Lehre: eine lange Liste
            // typgleicher Parameter (hier 4x NativeArray<float4>) laesst sich lautlos
            // vertauschen — der Compiler schweigt, weil die Typen passen.
            NativeArray<float4> durationOutArm, NativeArray<float4> distanceOutArm,
            NativeArray<bool> hasFlowOutArm,
            // V442.16: Buendel-Tangenten-Arrays — nach V441.67-Disziplin ANS ENDE angehaengt
            // und an allen drei Aufrufstellen mit BENANNTEN Argumenten befuellt.
            NativeArray<float3> laneTanIn, NativeArray<float3> laneTanOut)
        {
            anchorIn.Dispose(); anchorOut.Dispose(); countIn.Dispose(); countOut.Dispose();
            widthIn.Dispose(); widthOut.Dispose(); distIn.Dispose(); // V441.36
            tanToNode.Dispose(); durationInArm.Dispose(); distanceInArm.Dispose();
            durationOutArm.Dispose(); distanceOutArm.Dispose(); hasFlowOutArm.Dispose(); // V441.67
            laneTanIn.Dispose(); laneTanOut.Dispose(); // V442.16
            inNodes.Dispose(); outNodes.Dispose();
        }

        // V427.28 (P2): Zentrales Road-Arm-Praedikat — eine Edge gilt als gueltige Strassen-Edge an einem
        // Node genau dann, wenn: Edge-Komponente vorhanden, Road-Tag gesetzt, nicht Deleted, nicht Temp,
        // SubLane-Buffer vorhanden. Vorher 3x unabhaengig kopiert (RoadArmCount, IsSharpKink, ProcessNode);
        // Drift-Risiko bei Filter-Erweiterung eliminiert.
        private bool IsValidRoadArm(Entity edge, out Edge edgeData)
        {
            if (!m_EdgeLookup.TryGetComponent(edge, out edgeData))
                return false;
            if (!m_RoadLookup.HasComponent(edge))
                return false;
            if (m_DeletedLookup.HasComponent(edge) || m_TempLookup.HasComponent(edge))
                return false;
            if (!m_SubLaneLookup.HasBuffer(edge))
                return false;
            return true;
        }

        // ======================= V442.32: GRUENE WELLE ALS WELLENLINIE (Bauzeit-Erhebung) =======================
        // Konzept: workspace/2026-08-19/V442_32_GreenWave_Wellenlinie_Konzept.md. Zwei Quellen, beide Vanilla:
        //   (1) EDGE: die STRASSENMITTE aus EdgeGeometry (Mittel aus m_Left/m_Right je Start-/End-Segment) —
        //       liegt zwischen den beiden Trunks und endet exakt an der Node-GRENZE (dieselbe Erkenntnis wie
        //       V442.16 fuer die Lane-Tangenten; Decomp GeometrySystem.cs:340ff: m_Start.a am Start-Node,
        //       m_End.d am End-Node, beide in Edge-Richtung).
        //   (2) NODE: pro Kreuzung die Korridor-Arme paaren (jeder Arm -> Partner mit dem kleinsten
        //       Richtungswechsel, keine U-Turn-Paare) und je ARM EINE Kurve p_i -> KREUZUNGSMITTE
        //       (Node.m_Position) legen (STERN-Emission seit V442.34, s. EmitGreenWaveNodeLinks; die
        //       Fassung "je Paar zwei Hermite-Haelften" ist Geschichte — V443.47 (N6) Kommentar nachgezogen):
        //       End-Tangente aus dem Segment-Ende, Mitte-Tangente = normierte Summe aus Hinein-Tangente des
        //       Arms und Hinaus-Tangente des Partners (tans[i] - tans[best]) => symmetrische Paare treffen
        //       sich C1 in der Mitte, "ueber den Mittelpunkt der Kreuzung".
        // Korridor-Kriterium (Edge UND Arm identisch, V442.6-bewaehrt): beide Enden erreichen per
        // TryGetSyncGroupThroughChain dieselbe Sync-Gruppe. Tunnel werden wie bei den Baendern ausgelassen.
        // Segmente sind entity-frei; Phasen-Anker setzt AssignGreenWaveAnchors im Agg-Job.
        private bool TryEmitGreenWaveEdge(Entity edgeEntity, in Edge edgeData)
        {
            if (!GwEdgeGroup(edgeEntity, edgeData, out uint gwGroup, out int dirHint)) // V443.55: gwGroup
                return false;
            if (IsGwTunnel(edgeEntity))
                return true; // Korridor ja (Flag), Linie nein (unterirdisch)
            if (m_EdgeGeometryLookup.TryGetComponent(edgeEntity, out Game.Net.EdgeGeometry geo))
            {
                // V443.38: beide Segment-Kurven laufen in EDGE-Richtung (m_Start.a am Start-Node, m_End.d am
                // End-Node, s. Kopf) — der Edge-Hint (Start->End) ist damit direkt der Segment-Hint.
                AddGwMidline(geo.m_Start, dirHint, gwGroup); // V443.55: GroupId
                AddGwMidline(geo.m_End, dirHint, gwGroup);
            }
            return true;
        }

        // V442.33: DAS Korridor-Kriterium (Edge-Pfad und Node-Uebergaenge, eine Formel-Quelle), gecacht je Edge:
        // Korridor <=> beide Enden erreichen per TryGetSyncGroupThroughChain DIESELBE Sync-Gruppe.
        // group = Sync-Gruppe (nie 0, s. Walk) bzw. 0 = kein Korridor. TryAdd im Single-Thread-Iterator
        // (IJob) — die Map waechst bei Bedarf selbst (Muster m_ArmCountCache).
        // V443.38 (RICHTUNGSANZEIGE): + dirHint (-1/0/+1 in EDGE-Richtung Start->End) = Vorzeichen der
        // Offset-Differenz der beiden erreichten Ampeln (End minus Start): die gruene Welle laeuft von der
        // Referenz (0 s) zu steigenden Offsets, also vom kleineren zum groesseren Offset. Gleiche Offsets
        // (0s-Korridor) => 0 = Bestandsverhalten der Kette (welt-stabile Wurzel, V442.33). Cache als
        // uint2 (x = Gruppe, y = Hint+1) — die Map bleibt vorzeichenfrei.
        private bool GwEdgeGroup(Entity edgeEntity, in Edge edgeData, out uint group, out int dirHint)
        {
            if (m_GwEdgeGroupCache.TryGetValue(edgeEntity, out uint2 cached))
            {
                group = cached.x;
                dirHint = (int)cached.y - 1;
                return group != 0u;
            }
            group = 0u;
            dirHint = 0;
            if (TryGetSyncGroupThroughChain(edgeData.m_Start, edgeEntity, out uint gA, out ushort offA)
                && TryGetSyncGroupThroughChain(edgeData.m_End, edgeEntity, out uint gB, out ushort offB)
                && gA == gB)
            {
                group = gA;
                dirHint = offB > offA ? 1 : (offB < offA ? -1 : 0);
            }
            m_GwEdgeGroupCache.TryAdd(edgeEntity, new uint2(group, (uint)(dirHint + 1)));
            return group != 0u;
        }

        private bool IsGwTunnel(Entity edgeEntity)
        {
            return m_CompositionLookup.TryGetComponent(edgeEntity, out Composition comp)
                && m_PrefabCompositionData.TryGetComponent(comp.m_Edge, out NetCompositionData cd)
                && (cd.m_Flags.m_General & CompositionFlags.General.Tunnel) != 0;
        }

        private static float GwCurveLength(in Bezier4x3 c)
        {
            float len = 0f;
            float3 prev = c.a;
            for (int i = 1; i <= 8; i++)
            {
                float3 q = MathUtils.Position(c, i / 8f);
                len += math.distance(prev, q);
                prev = q;
            }
            return len;
        }

        private void AddGwMidline(in Game.Net.Segment seg, int dirHint, uint groupId = 0) // V443.55: groupId
        {
            Bezier4x3 mid = new Bezier4x3(
                (seg.m_Left.a + seg.m_Right.a) * 0.5f, (seg.m_Left.b + seg.m_Right.b) * 0.5f,
                (seg.m_Left.c + seg.m_Right.c) * 0.5f, (seg.m_Left.d + seg.m_Right.d) * 0.5f);
            float hw = (math.distance(seg.m_Left.a, seg.m_Right.a) + math.distance(seg.m_Left.d, seg.m_Right.d)) * 0.25f;
            AddGwSegment(mid, hw, dirHint, groupId);
        }

        // V443.38: dirHint = gewuenschte Laufrichtung relativ zur Kurve (a->d = +1), s. GwSegment.m_DirHint.
        // V443.46: isNodeLink = Stern-Segment (Arm→Center), EmitGreenWaveLine tapert die Amplitude.
        // V443.55: groupId = Sync-Gruppen-ID (fuer Dashboard-Filter).
        private void AddGwSegment(in Bezier4x3 curve, float halfWidth, int dirHint, uint groupId = 0, bool isNodeLink = false)
        {
            if (!math.all(math.isfinite(curve.a)) || !math.all(math.isfinite(curve.b))
                || !math.all(math.isfinite(curve.c)) || !math.all(math.isfinite(curve.d)))
                return; // NaN-Wache
            float len = GwCurveLength(curve);
            if (!(len > 0.5f))
                return; // Stummel/Punkt
            m_GwOut.Add(new GwSegment
            {
                m_Curve = curve,
                m_Length = len,
                m_HalfWidth = math.max(0.5f, halfWidth),
                m_Anchor = 0f,
                m_Dir = 1f,
                m_DirHint = math.clamp(dirHint, -1, 1), // V443.38
                m_IsNodeLink = isNodeLink, // V443.46
                m_GroupId = groupId, // V443.55: Dashboard-Filter
            });
        }

        // Kreuzungs-Uebergaenge: Korridor-Arme des Nodes paaren, je ARM EINE Kurve p_i -> Node-Mitte
        // (Stern-Emission, V442.34 — vorher je Paar zwei Hermite-Haelften, Herleitung im Block vor der
        // Emissions-Schleife; V443.47 (N6) Kopfkommentar nachgezogen). Sonderfall n == 2 mit kurzem Halbstueck:
        // eine direkte Hermite Arm -> Arm. Kapazitaet 10 Arme (FixedList128Bytes<float3> = 10 x 12 B);
        // mehr Arme = kein Korridor-Fall.
        private void EmitGreenWaveNodeLinks(Entity node)
        {
            if (!m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> ce))
                return;
            if (!m_NodeLookup.TryGetComponent(node, out Game.Net.Node nodeData))
                return;
            FixedList128Bytes<float3> pts = default;   // Endpunkt an der Node-Grenze
            FixedList128Bytes<float3> tans = default;  // Tangente IN den Node hinein (normiert)
            FixedList64Bytes<float> hws = default;     // Strassen-Halbbreite am Node
            FixedList64Bytes<uint> groups = default;   // Sync-Gruppe des Arms
            FixedList64Bytes<int> hints = default;     // V443.38: Richtungs-Hint des Arm-Segments p_i -> Mitte (s.u.)
            for (int i = 0; i < ce.Length && pts.Length < 10; i++)
            {
                Entity other = ce[i].m_Edge;
                if (other == Entity.Null || !IsValidRoadArm(other, out Edge oe))
                    continue;
                if (oe.m_Start != node && oe.m_End != node)
                    continue;
                if (!GwEdgeGroup(other, oe, out uint g1, out int edgeHint))
                    continue; // kein Korridor-Arm (V442.33: dieselbe gecachte Formel-Quelle wie TryEmitGreenWaveEdge)
                if (IsGwTunnel(other))
                    continue;
                if (!m_EdgeGeometryLookup.TryGetComponent(other, out Game.Net.EdgeGeometry geo))
                    continue;
                float3 p, pInner; float hw;
                if (oe.m_Start == node)
                {
                    p = (geo.m_Start.m_Left.a + geo.m_Start.m_Right.a) * 0.5f;
                    pInner = (geo.m_Start.m_Left.b + geo.m_Start.m_Right.b) * 0.5f;
                    hw = math.distance(geo.m_Start.m_Left.a, geo.m_Start.m_Right.a) * 0.5f;
                }
                else
                {
                    p = (geo.m_End.m_Left.d + geo.m_End.m_Right.d) * 0.5f;
                    pInner = (geo.m_End.m_Left.c + geo.m_End.m_Right.c) * 0.5f;
                    hw = math.distance(geo.m_End.m_Left.d, geo.m_End.m_Right.d) * 0.5f;
                }
                if (!math.all(math.isfinite(p)))
                    continue;
                // Tangente vom Segment-Inneren zum Node; V442.33: Fallback bei zusammenfallenden Kontroll-
                // punkten = Richtung zur Node-Mitte (statt Welt-Z, das die Kurve verdrehen wuerde).
                float3 tIn = math.normalizesafe(p - pInner, math.normalizesafe(nodeData.m_Position - p, new float3(0f, 0f, 1f)));
                // V443.38: Hint des Arm-Segments p_i -> Mitte aus dem EDGE-Hint (Start->End der Edge):
                //   node == Start: Edge laeuft vom Node WEG — Welle laeuft "Node -> fern" bei edgeHint +1,
                //                  am Segment p_i -> Mitte also GEGEN die Kurvenrichtung  => -edgeHint;
                //   node == End:   Edge laeuft AUF den Node zu — Welle "fern -> Node" bei edgeHint +1,
                //                  am Segment p_i -> Mitte IN Kurvenrichtung                 => +edgeHint.
                // Nachgerechnet an A(0s)-N-B(10s): beide Arme am ampellosen N liefern konsistente Hints
                // (von A zur Mitte hinein, von der Mitte Richtung B hinaus).
                int segHint = oe.m_Start == node ? -edgeHint : edgeHint;
                pts.Add(p); tans.Add(tIn); hws.Add(hw); groups.Add(g1); hints.Add(segHint);
            }
            int n = pts.Length;
            if (n < 2)
                return;
            float3 center = nodeData.m_Position;
            // V442.34 (Testrunde 15, Zessons "Andocken eines Seitenarms nochmal betrachten"): STERN statt Paar-
            // Halbstuecke. Vorher emittierte jedes Paar (i, best_i) ZWEI Halbstuecke p_i->Mitte->p_best; bei einer
            // Verzweigung (T: A-B gerade, C waehlt A) lagen zwischen Mitte und p_A dann ZWEI Kurven (die gerade
            // Haelfte des Paars A-B und die Bogen-Haelfte des Paars C-A) — sichtbar als Doppellinie/"Auge".
            // Jetzt: JEDER Korridor-Arm i emittiert genau EINE Kurve p_i -> Mitte, deren End-Tangente an der
            // Mitte tm(i, best_i) ist. Symmetrisches Paar (best_best = i): tm(best, i) = -tm(i, best) => die
            // beiden Kurven treffen sich C1 in der Mitte, geometrisch bit-gleich zu den alten Halbstuecken.
            // Verzweigung: der Seitenarm muendet mit seiner eigenen Tangente in die Mitte (Y-Einmuendung),
            // keine Doppel-Geometrie. Die Ketten-Verkettung (AssignGreenWaveAnchors) sieht alle Kurven an der
            // Mitte als EINEN Punkt => Phase dort fuer alle gleich.
            // KLEINER Node (n == 2, Halbstueck < GW_NODE_HALF_MIN — gerader 2-Arm-Durchlauf, Corner-Offset ~0):
            // EINE Hermite Arm->Arm (V442.33-Regel), sonst Kerbe/Ketten-Bruch (s. dort).
            if (n == 2)
            {
                float d0 = math.dot(tans[0], tans[1]);
                if (d0 < 0.3f && groups[0] == groups[1])
                {
                    float l1 = math.distance(pts[0], center), l2 = math.distance(center, pts[1]);
                    if (l1 < GW_NODE_HALF_MIN || l2 < GW_NODE_HALF_MIN)
                    {
                        float lDirect = math.distance(pts[0], pts[1]);
                        // V443.38: Kurve p0 -> p1 = Fortsetzung des Arm-0-Segments (p0 -> Mitte); Arm 1 liefert
                        // am 2-Arm-Node den Gegen-Hint — Fallback, falls Arm 0 keinen traegt.
                        int directHint = hints[0] != 0 ? hints[0] : -hints[1];
                        AddGwSegment(new Bezier4x3(pts[0], pts[0] + tans[0] * (lDirect / 3f), pts[1] + tans[1] * (lDirect / 3f), pts[1]),
                            (hws[0] + hws[1]) * 0.5f, directHint, groups[0]); // V443.55: GroupId
                        return;
                    }
                }
            }
            for (int i = 0; i < n; i++)
            {
                // Partner = kleinster dot der Hinein-Tangenten (gerade Fortsetzung: dot ~ -1); U-Turn (dot > 0.3) nie.
                // (V442.35-Gegenpruefung: der groups-Filter ist an EINEM Node praktisch redundant — der Chain-Walk
                // liefert fuer jeden Arm eines Ampel-Nodes dessen eigene Gruppe, und an ampellosen 2-Arm-Nodes
                // haengen beide Arme in derselben Kette; er bleibt als Defensive gegen kuenftige Kriteriums-
                // Aenderungen stehen. Gleichstand (T-Kreuzung: dot 0 zu beiden Hauptarmen) => kleinster Index,
                // deterministisch ueber die ConnectedEdge-Reihenfolge.)
                int best = -1; float bestDot = 0.3f;
                for (int j = 0; j < n; j++)
                {
                    if (j == i || groups[j] != groups[i])
                        continue;
                    float d = math.dot(tans[i], tans[j]);
                    if (d < bestDot) { bestDot = d; best = j; }
                }
                if (best < 0)
                    continue;
                float3 pi = pts[i];
                float3 tm = math.normalizesafe(tans[i] - tans[best], tans[i]); // Mitte-Tangente (hinein_i, hinaus_best = -tans[best])
                float l1 = math.distance(pi, center);
                float hw = (hws[i] + hws[best]) * 0.5f;
                // V443.55: Bei 2-Arm-Nodes (n==2) KEIN Taper (isNodeLink=false) — die Amplitude soll
                // durchlaufen, nicht auf 0 sinken. Der Taper ist fuer >=3-Arm-Kreuzungen designed
                // (dort wuerde die Welle auf andere Arme am Center prallen). Bei 2-Arm-Knuepfpunkten
                // erzeugt der Taper stattdessen ein falsches "Verschwinden" der Welle (Zessons-Befund).
                AddGwSegment(new Bezier4x3(pi, pi + tans[i] * (l1 / 3f), center - tm * (l1 / 3f), center), hw, hints[i], groups[i], isNodeLink: n > 2); // V443.55: GroupId + n==2 kein Taper
            }
        }

        // V427.18 (P3): Strassen-Arme am Node zaehlen — nutzt IsValidRoadArm (V427.28, vorher eigene Kopie
        // des Praedikats). Gleise/Fusswege zaehlen nicht.
        private int RoadArmCount(Entity node)
        {
            if (node == Entity.Null)
                return 0;
            // V427.21 (C1): Cache-Treffer — derselbe Node wird pro Edge 2x (Start+End) und je gemeinsamem
            // Node von JEDER anliegenden Edge erneut angefragt (IterateEntity() laeuft pro Edge). Miss faellt
            // durch auf die unveraenderte Originalrechnung, die dann NUR unten am Ende gecacht wird.
            if (m_ArmCountCache.TryGetValue(node, out int cachedCount))
                return cachedCount;
            if (!m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> ce))
            {
                m_ArmCountCache.TryAdd(node, 0);
                return 0;
            }
            // Node-Gates spiegeln (Verifier-Fund): Untergrund-Nodes und Nodes ohne SubLanes zeichnen
            // in ProcessNode NIE Connectors -> hier 0 melden (Band bleibt stumpf, kein brueckender Bogen).
            // V427.22-Entscheid (P3-Review-Item): Der End-TRIMM greift bei arms==0 inzwischen trotzdem
            // (Gate arms != 2) — harmlos-korrekt, er zieht nur auf das EIGENE Lane-Anschluss-Mittel.
            if (!m_SubLaneLookup.HasBuffer(node))
            {
                m_ArmCountCache.TryAdd(node, 0);
                return 0;
            }
            if (m_ElevationLookup.TryGetComponent(node, out Game.Net.Elevation nodeElev)
                && math.cmin(nodeElev.m_Elevation) < -0.5f)
            {
                m_ArmCountCache.TryAdd(node, 0);
                return 0;
            }
            int n = 0;
            for (int i = 0; i < ce.Length; i++)
            {
                Entity e = ce[i].m_Edge;
                if (!IsValidRoadArm(e, out Edge ed)) // V427.28: zentrales Praedikat (P3-Invariante)
                    continue;
                if (ed.m_Start == node || ed.m_End == node)
                    n++;
            }
            m_ArmCountCache.TryAdd(node, n); // V427.21 (C1)
            return n;
        }

        // V442.3 (PASS-THROUGH-LOFT, Zessons-Befund Testrunde 2 "Mesh-Baender folgen bestimmten
        // Strassenabschnitten nicht" — SS2/SS3-Sehnen-Knicke): 2-Arm-Durchlauf-Nodes mit echtem
        // Kurswechsel bekommen jetzt LOFT-BAENDER (ProcessNode laeuft ab armCount==2) — der Bogen
        // folgt der Biegung per FitCurve mit den Arm-Tangenten, exakt wie Vanillas Node-Lanes
        // gebaut sind. Das ERSETZT die fruehere C3-Kink-Rundung (IsSharpKink, V427.21 + V427.32-
        // Round-Join, hier V442.3 ausgebaut): die rundete nur die Kappen um den gemeinsamen
        // Anker, zeichnete aber KEINE Bogen-Geometrie — an Biegungs-Nodes schnitten die Baender
        // die Kurve als Sehne. Jeder Winkel, der frueher IsSharpKink (>53 Grad) zuendete, zuendet
        // erst recht das Loft-Praedikat (>~15 Grad); der 15-53-Grad-Bereich bekommt den Bogen,
        // den er vorher gar nicht hatte.
        // SCHWELLE: 3D-dot — auch reine HOEHEN-Knicke (Kuppen/Rampen-Stoesse) zaehlen als
        // Kurswechsel und bekommen den weichen 3D-Bogen.
        // EINE FORMEL-QUELLE: Edge-Trimm (Iterate) und Node-Gate (ProcessNode) werten EXAKT
        // dieses Praedikat mit EXAKT den EdgeTangentToNode-Vektoren aus — kippt ein Grenzfall,
        // kippen beide Seiten GEMEINSAM (sonst Luecke oder Doppel-Geometrie an der Naht).
        private const float PASSTHROUGH_LOFT_MIN_DOT = -0.966f; // Zum-Node-Tangenten: dot > -cos(15 Grad) => Biegung > ~15 Grad

        // Tangente der EDGE-Kurve am Node, Richtung ZUM Node — die EINE Formel-Quelle, die auch
        // ProcessNodes Arm-Scan fuer tanToNode nutzt (nodeIsEnd: Kurve endet mit .d am Node ->
        // d-c; sonst beginnt sie mit .a -> a-b). float3.zero = degeneriert (Validitaets-Sentinel).
        private static float3 EdgeTangentToNode(in Bezier4x3 bez, bool nodeIsEnd)
        {
            return math.normalizesafe(nodeIsEnd ? bez.d - bez.c : bez.a - bez.b, float3.zero);
        }

        // V442.3: Das Durchlauf-Loft-Praedikat (Doku bei PASSTHROUGH_LOFT_MIN_DOT).
        private static bool PassThroughLoft(float3 tanAToNode, float3 tanBToNode)
        {
            if (math.lengthsq(tanAToNode) < 0.5f || math.lengthsq(tanBToNode) < 0.5f)
                return false; // degenerierte Kurve -> kein Loft; beide Seiten entscheiden identisch
            return math.dot(tanAToNode, tanBToNode) > PASSTHROUGH_LOFT_MIN_DOT;
        }

        // V442.6 (Zessons: "zusammenhaengende Gruene-Welle-Korridore"): Sync-Gruppe durch
        // 2-Arm-KETTEN propagieren. Vorher galt Gold nur, wenn BEIDE direkten End-Nodes einer
        // Edge gesyncte Ampeln trugen — jeder ampellose Zwischen-Node (Biegungs-/Teilstuecke
        // zwischen zwei Ampeln) riss den Korridor optisch auf (vorbestehend, NICHT erst seit
        // V442.3). Der Walk laeuft vom Node die Durchlauf-Kette entlang bis zur naechsten
        // Ampel (Limit 16 Segmente): CTL mit aktivem Sync -> Gruppe; CTL ohne Sync ODER
        // Kreuzung/Sackgasse ohne CTL -> kein Korridor. Konsumenten: Edge-Gold (Iterate)
        // und 2-Arm-Loft-Gold (ProcessNode) — beide verlangen DIESELBE Gruppe an beiden
        // Ketten-Enden (exakt die alte Semantik, nur transitiv).
        // V443.38: + offset = Sync-Offset (CustomTrafficLights.m_CycleOffsetSeconds, interne Einheit) der
        // erreichten Ampel — Quelle des Richtungs-Hints der Wellenlinie (GwEdgeGroup). Nur die RELATION
        // zweier Offsets zaehlt, die Einheit ist deshalb egal.
        private bool TryGetSyncGroupThroughChain(Entity node, Entity cameFromEdge, out uint group, out ushort offset)
        {
            group = 0;
            offset = 0;
            for (int depth = 0; depth < 16; depth++)
            {
                if (node == Entity.Null)
                    return false;
                if (m_CustomTrafficLightsLookup.TryGetComponent(node, out var chainCtl))
                {
                    if (chainCtl.IsGreenWaveMember()) // V447.0 (O-1): Formel-Quelle CustomTrafficLights, bit-identisch
                    {
                        group = chainCtl.m_SyncGroupId;
                        offset = chainCtl.m_CycleOffsetSeconds; // V443.38
                        return true;
                    }
                    return false; // Ampel ohne aktiven Sync beendet den Korridor ehrlich
                }
                if (!m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> chainCe))
                    return false;
                Entity next = Entity.Null;
                Edge nextEdge = default;
                int arms = 0;
                for (int i = 0; i < chainCe.Length; i++)
                {
                    Entity other = chainCe[i].m_Edge;
                    if (other == Entity.Null)
                        continue;
                    if (!IsValidRoadArm(other, out Edge oe))
                        continue;
                    if (oe.m_End != node && oe.m_Start != node)
                        continue; // defensiv: fremder/stale Eintrag (Muster TryGetOtherArmTangentToNode)
                    arms++;
                    if (other != cameFromEdge)
                    {
                        next = other;
                        nextEdge = oe;
                    }
                }
                if (arms != 2 || next == Entity.Null)
                    return false; // ampellose Kreuzung/Sackgasse: kein Durchlauf-Korridor
                node = nextEdge.m_Start == node ? nextEdge.m_End : nextEdge.m_Start;
                cameFromEdge = next;
            }
            return false;
        }

        // V442.3: Zum-Node-Tangente der JEWEILS ANDEREN Road-Edge am 2-Arm-Node (ConnectedEdge-
        // Walk wie TryGetSeamPartnerMean/RoadArmCount, gleiche Road+SubLane+Deleted/Temp-Filter
        // via IsValidRoadArm). Erster valider Treffer entscheidet (arms==2: es gibt genau einen).
        private bool TryGetOtherArmTangentToNode(Entity node, Entity currentEdge, out float3 otherTanToNode)
        {
            otherTanToNode = float3.zero;
            if (node == Entity.Null || !m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> ce))
                return false;
            for (int i = 0; i < ce.Length; i++)
            {
                Entity other = ce[i].m_Edge;
                if (other == Entity.Null || other == currentEdge)
                    continue;
                if (!IsValidRoadArm(other, out Edge otherEdge)) // V427.28: zentrales Praedikat
                    continue;
                bool atEnd = otherEdge.m_End == node;
                if (!atEnd && otherEdge.m_Start != node)
                    continue; // defensiv: fremder/stale ConnectedEdge-Eintrag (Muster: ProcessNode-Arm-Sammelschleife)
                if (!m_CurveLookup.TryGetComponent(other, out Curve otherCurve))
                    continue;
                otherTanToNode = EdgeTangentToNode(otherCurve.m_Bezier, atEnd);
                return math.lengthsq(otherTanToNode) > 0.5f;
            }
            return false;
        }

        // V427.30 (Weg b, Spec V427_22_P3.md §4): node-gemeinsamer Seam-Anker an 2-Arm-Durchlauf-
        // Stoessen. Liefert das Lane-Anschluss-Mittel der ANDEREN Road-Edge am Node, klassifiziert
        // nach LANE-FLUSSRICHTUNG statt Edge-Orientierung: ein Lane-Ende ist am Node ANKOMMEND
        // (Kurve endet mit .d dort) genau wenn laneFwd == (edge.m_End == node) — dieselbe
        // Klassifikation wie ProcessNodes "laneFwd == nodeIsEnd". Damit ist der im OPUS-Nachtrag
        // (V427_22_P3.md §4 Punkt 2) dokumentierte FLIP-MAPPING-HAZARD (Serien- vs. gespiegelte
        // Edge-Paarung -> kreuzende Baender) strukturell eliminiert: BEIDE Seiten der Naht berechnen
        // (eigenes Mittel + Partner-Mittel)/2 ueber DIESELBEN zwei Punktmengen -> identischer Anker,
        // orientierungsunabhaengig, ohne Serien-Fall-Annahme. Lane-Filter EXAKT gespiegelt zur
        // eigenen Akkumulation in Iterate (Master-Skip, LaneFlow-oder-CarLane, EdgeLane nicht
        // degeneriert, Curve) — nur so ist das Partner-Mittel BITGLEICH zu dem, was die Nachbar-Edge
        // als IHR eigenes Anschluss-Mittel ansetzt. Kein Partner/keine passenden Lanes -> false
        // (Aufrufer laesst das Ende ungetrimmt = ehrliches V427.28-Verhalten, kein halber Fix).
        // V427.31b: liefert zusaetzlich die Partner-LANE-ZAHL (laneCount) — daraus bauen beide Seiten
        // die gemeinsame Seam-Breiten-Basis (nOwn+nPartner)/2*LANE_NOMINAL_WIDTH: Breite am Stoss
        // stetig per Konstruktion (Spurzahl-Wechsel 2->3 hatte sonst eine ~50%-Rest-Stufe, weil
        // SmoothWidthBasis nur 50/50 zum richtungs-gemischten Knoten-Mittel blendet).
        private bool TryGetSeamPartnerMean(Entity node, Entity currentEdge, bool wantArriving, out float3 mean, out int laneCount)
        {
            mean = float3.zero;
            laneCount = 0;
            if (node == Entity.Null || !m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> ce))
                return false;
            for (int i = 0; i < ce.Length; i++)
            {
                Entity other = ce[i].m_Edge;
                if (other == Entity.Null || other == currentEdge)
                    continue;
                if (!IsValidRoadArm(other, out Edge otherEdge))
                    continue;
                bool atEnd = otherEdge.m_End == node;
                if (!atEnd && otherEdge.m_Start != node)
                    continue; // defensiv: fremder/stale ConnectedEdge-Eintrag (Muster TryGetOtherArmTangentToNode)
                if (!m_SubLaneLookup.TryGetBuffer(other, out DynamicBuffer<Game.Net.SubLane> otherLanes))
                    continue;
                float3 sum = float3.zero;
                int n = 0;
                for (int j = 0; j < otherLanes.Length; j++)
                {
                    Entity lane = otherLanes[j].m_SubLane;
                    if (m_MasterLaneLookup.HasComponent(lane))
                        continue;
                    if (!m_LaneFlowLookup.HasComponent(lane) && !m_CarLaneLookup.HasComponent(lane))
                        continue;
                    if (!m_EdgeLaneLookup.TryGetComponent(lane, out EdgeLane el)
                        || el.m_EdgeDelta.x == el.m_EdgeDelta.y
                        || !m_CurveLookup.TryGetComponent(lane, out Curve lc))
                        continue;
                    bool laneFwd = el.m_EdgeDelta.x < el.m_EdgeDelta.y;
                    if ((laneFwd == atEnd) != wantArriving)
                        continue; // ankommend am Node: fwd endet (.d) am m_End, bwd endet (.d) am m_Start
                    // V427.34: Teilstueck-Filter spiegelgleich zu Iterate/ProcessNode — nur Lanes,
                    // deren Punkt (.d bei ankommend / .a bei abfahrend) den Node wirklich beruehrt.
                    float touchDelta = wantArriving ? el.m_EdgeDelta.y : el.m_EdgeDelta.x;
                    if (atEnd ? touchDelta < 1f - EDGE_DELTA_TOUCH : touchDelta > EDGE_DELTA_TOUCH)
                        continue;
                    sum += wantArriving ? lc.m_Bezier.d : lc.m_Bezier.a;
                    n++;
                }
                if (n == 0)
                    return false;
                mean = sum / n;
                laneCount = n; // V427.31b: fuer die gemeinsame Seam-Breiten-Basis
                return true; // arms==2: genau EINE andere Road-Edge am Node -> fertig
            }
            return false;
        }

        // V427.9: Kreuzungs-Connector-Baender (Recon [SICHER]: Node-Lanes tragen LaneFlow, NetLanePrefab.cs:55-88;
        // Vanilla-Jobs pflegen sie owner-agnostisch, TrafficFlowSystem.cs:285-298 + CarNavigationSystem.cs:2185).
        // V427.16 KONFLUENZ (Zessons-Modell "Muskelfasern"): Connector-Lanes werden nach FAHRTBEZIEHUNG
        // (Quell-Arm -> Ziel-Arm) GEBUENDELT — ein Band pro Beziehung statt eins pro Lane (2 Rechts-
        // abbieger = 1 Band). Breite = ANTEILIG an der Einlauf-Fahrbahn (Verkehrsanteil der Beziehung);
        // die Kurven-Enden werden auf die Lane-Anschluss-Mittel der Arme GESNAPPT -> das zulaufende
        // Band faechert nahtlos auf. U-Turn-Beziehungen (Quelle==Ziel) entfallen ueberall.
        // V442.3-KORREKTUR des V427.16-Stands "Durchlauf-Nodes (<3 Strassen) zeichnen GAR nichts":
        // 2-Arm-Nodes mit Kurswechsel > ~15 Grad emittieren jetzt Loft-Baender (PASS-THROUGH-
        // LOFT, s. Gate unten + Praedikat PASSTHROUGH_LOFT_MIN_DOT); nur gerade Durchlaeufe
        // und Stummel (<2) bleiben band-los. Die U-Turn-Kringel von damals bleiben durch den
        // bestIn==bestOut-Guard weiterhin ausgeschlossen.
        private void ProcessNode(Entity node)
        {
            // V442.32 (GW-WELLENLINIE): Kreuzungs-Uebergaenge VOR dem Band-Budget (unabhaengig von Lofts).
            if (m_Options.m_ShowGreenWave)
                EmitGreenWaveNodeLinks(node);
            if (m_Options.m_GreenWaveOnly)
                return; // V443.38: Nur-Welle-Modus — keine Kreuzungsbaender (Spiegel des Edge-Pfads in IterateEntity)
            if (m_RawBands.Length >= MAX_INSTANCES)
                return;
            // Unterirdische Nodes NICHT zeichnen (Projected wuerde an die Oberflaeche projizieren);
            // erhoehte Nodes absolut positionieren. Game.Net.Elevation: fehlend = ebenerdig
            // (Recon [SICHER], LaneSystem.cs:2149ff-Muster).
            OverlayRenderSystem.StyleFlags style = OverlayRenderSystem.StyleFlags.Projected;
            if (m_ElevationLookup.TryGetComponent(node, out Game.Net.Elevation elevation))
            {
                if (math.cmin(elevation.m_Elevation) < -0.5f)
                    return;
                if (math.cmax(elevation.m_Elevation) > OFF_GROUND_THRESHOLD)
                    style = OverlayRenderSystem.StyleFlags.DepthFadeBelow; // V427.18 (P4): absolut + weiches Ausblenden
                    // nach unten; GLEICHE Schwelle wie der Edge-Pfad (Verifier-Fund: 0.5 vs 1.5 haette an
                    // der frisch buendigen Band/Bogen-Naht einen bis zu 1.5m-Hoehensprung erzeugt)
            }
            // Orphan-Nodes defensiv per TryGetBuffer (Recon: SearchSystem.cs:157-171)
            if (!m_SubLaneLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.SubLane> subLanes))
                return;
            if (!m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> connectedEdges))
                return;

            // ---- Arm-Anker: pro angeschlossener Strasse die Kfz-Anschluss-Mittel bestimmen.
            // ZULAUFENDE Lanes enden mit .d am Node, AUSLAUFENDE beginnen mit .a (Lane-Kurven laufen
            // in Fahrtrichtung, Guide §5.3); Zuordnung via Edge.m_Start/m_End + EdgeDelta-Ordnung.
            // V427.18 (Fix B): Arme VORGEFILTERT und KOMPAKT einsammeln — der alte Index-Cap liess
            // Gleis-/Fussweg-Edges Slots fressen (ConnectedEdge ist typ-agnostisch, ReferencesSystem.cs:166)
            // und konnte an Bahn-Kreuzungen echte Strassen-Arme verdraengen -> fehlende Beziehungen. ----
            int armCap = math.min(connectedEdges.Length, MAX_NODE_ARMS);
            NativeArray<float3> anchorIn = new NativeArray<float3>(armCap, Allocator.Temp);
            NativeArray<float3> anchorOut = new NativeArray<float3>(armCap, Allocator.Temp);
            NativeArray<int> countIn = new NativeArray<int>(armCap, Allocator.Temp);
            NativeArray<int> countOut = new NativeArray<int>(armCap, Allocator.Temp);
            NativeArray<float> widthIn = new NativeArray<float>(armCap, Allocator.Temp);
            // V441.36: Spiegel fuer die ABFAHRENDE Seite. Die Faecher-Spreizung darf nur so breit
            // werden wie die Fahrbahn, in die sie muendet — bisher wurde die aus countOut x
            // Nominalbreite geschaetzt, was bei RoadBuilder-Strassen um bis zu ein Drittel daneben
            // liegt. Jetzt echte Summe aus derselben Quelle wie alle anderen Breiten (LaneWidth).
            NativeArray<float> widthOut = new NativeArray<float>(armCap, Allocator.Temp);
            NativeArray<float> distIn = new NativeArray<float>(armCap, Allocator.Temp);
            // V427.22 (P2, H2-HYBRID): normalisierte Tangente der ARM-EDGE-Kurve am Node-Ende,
            // Richtung ZUM Node. V442.18-Kommentarpflege: die "Hermite-Bogen-Konstruktion", deren
            // Grundlage das war, fiel mit dem Sankey-Rueckbau (V442.13) — heutige Konsumenten sind
            // NUR noch das PassThrough-GATE (bitgleich zur Edge-Seite) und die FALLBACK-Stufe der
            // Loft-Mund-Rahmen (primaer sind seit V442.16 die laneTan*-Buendel-Tangenten).
            // float3.zero = degeneriert/fehlende Curve (Validitaets-Sentinel, s.u.).
            NativeArray<float3> tanToNode = new NativeArray<float3>(armCap, Allocator.Temp);
            // V442.16 (Zessons Testrunde 6, [1]): BUENDEL-Tangenten der anker-beruehrenden Lanes
            // je Arm — UNNORMALISIERTE Summen (Herleitung an der Edge-Seite, tanStartF-Deklaration
            // in Iterate: Lane-Kurven leben auf der EdgeGeometry/NODE-GRENZE, die Curve-Tangente
            // in tanToNode gilt an der NODE-MITTE). laneTanIn zeigt in Fahrtrichtung ZUM Node
            // (Ankunft d-c), laneTanOut in Fahrtrichtung VOM Node WEG (Abfahrt b-a). Konsument:
            // EmitLoftBands-Mund-Rahmen (primaere Geometrie-Quelle; tanToNode bleibt Gate- und
            // Fallback-Quelle). Gesammelt in DENSELBEN Zweigen wie anchorIn/anchorOut ->
            // bitgleiche Lane-Menge wie die Edge-Band-Akkus (Naht C1 per Konstruktion).
            NativeArray<float3> laneTanIn = new NativeArray<float3>(armCap, Allocator.Temp);
            NativeArray<float3> laneTanOut = new NativeArray<float3>(armCap, Allocator.Temp);
            // V442.6: Arm-Umwelt-Goodness fuer Modi 2/3 (Sentinel -1; Befuellung im Arm-Scan,
            // Konsum via sourceGoodnessPerArm — Dispose an BEIDEN Methodenaustritten von Hand).
            NativeArray<float> armEnvGood = new NativeArray<float>(armCap, Allocator.Temp);
            // V427.35 (SCHRAEGE HALTELINIEN): pro Arm die Steigung d(laengs)/d(lateral) der echten
            // Lane-End-Verteilung (1D-Least-Squares im Arm-Rahmen tanToNode/RightNormal) — bei schraeg
            // gebauten Kreuzungen enden die Spuren einer Richtung GESTAFFELT; die Faser-Dock-Punkte
            // ruecken damit auf die echte schraege Haltelinie statt auf die Senkrechte zum Band.
            // Die LS-Gerade laeuft per Konstruktion durch den Anker (Mittel). 0 = keine/instabile
            // Schraege (1 Lane, kein Rahmen, laterale Streuung < 0.5m).
            // V427.22 (P2, H6): Duration/Distance-SUMMEN der ZULAUFENDEN Richtung je Arm (Vektor,
            // analog distIn, aber ungekuerzt fuer die TimeMode-Blend-Logik in BlendSpeedVolume) ->
            // Quell-Arm-Goodness fuer die Connector-Startfarbe.
            NativeArray<float4> durationInArm = new NativeArray<float4>(armCap, Allocator.Temp);
            NativeArray<float4> distanceInArm = new NativeArray<float4>(armCap, Allocator.Temp);
            // V441.67 [BEFUND D — SPIEGEL DER EINLAUF-SEITE]: Flow-Summen der ABGEHENDEN Lanes.
            // Warum es sie bisher nicht gab (zum Anfang zurueckverfolgt): V441.18 speiste die
            // Ziel-Arm-Norm aus den CONNECTOR-Gruppen ("outDur/outDist summieren alle Beziehungen
            // in diesen Arm"). Das war damals plausibel — die Frage "ueber WELCHE Lane-Menge?"
            // entstand erst mit V441.43, also 25 Versionen spaeter. Der Auslauf-Zweig des
            // Arm-Scans sammelt deshalb bis heute nur Geometrie (sumOut/cOut/wOut), obwohl
            // armFlow dort GELADEN vorliegt und der Einlauf-Zweig zwei Zeilen hoeher genau
            // dieselben Felder einsammelt. Kein bewusster Entscheid gegen die Edge-Lanes,
            // sondern ein historischer Rest.
            NativeArray<float4> durationOutArm = new NativeArray<float4>(armCap, Allocator.Temp);
            NativeArray<float4> distanceOutArm = new NativeArray<float4>(armCap, Allocator.Temp);
            // V441.67: hatte dieser Arm ueberhaupt Flow-Daten? Spiegel zu outHasFlow, aber aus
            // den LANES statt aus den Gruppen — sonst kippte ein Arm faelschlich auf "neutral".
            NativeArray<bool> hasFlowOutArm = new NativeArray<bool>(armCap, Allocator.Temp);
            // V427.19: echte Lane-Enden (PathNode) der Arm-Lanes -> primaere Connector-Zuordnung.
            // Kapazitaet 64 als Startwert; NativeList waechst bei Bedarf (Temp), die Summe der Arm-Lane-
            // Enden ist nicht vorab bekannt. IN = zulaufende Arme, OUT = auslaufende (je BEIDE Lane-
            // PathNodes, NodeUtils.cs:307-326 prueft beide Edge-Lane-Seiten). m_ArmIndex = armCount-Slot.
            NativeList<PathNodeArm> inNodes = new NativeList<PathNodeArm>(64, Allocator.Temp);
            NativeList<PathNodeArm> outNodes = new NativeList<PathNodeArm>(64, Allocator.Temp);
            int armCount = 0;
            for (int e = 0; e < connectedEdges.Length && armCount < armCap; e++)
            {
                Entity edgeEntity = connectedEdges[e].m_Edge;
                if (!IsValidRoadArm(edgeEntity, out Edge armEdge) // V427.28: zentrales Praedikat
                    || !m_SubLaneLookup.TryGetBuffer(edgeEntity, out DynamicBuffer<Game.Net.SubLane> armLanes))
                    continue;
                bool nodeIsEnd = armEdge.m_End == node;
                if (!nodeIsEnd && armEdge.m_Start != node)
                    continue; // defensiv: fremder/stale Buffer-Eintrag
                // V427.22 (P2, H2-HYBRID): Tangente der ARM-EDGE-Kurve selbst am Node-Ende,
                // Richtung ZUM Node (Konsumenten heute: Gate + Rahmen-Fallback, s. Deklaration —
                // V442.18-Kommentarpflege, die Hermite-Konstruktion fiel mit V442.13).
                // nodeIsEnd=true: Kurve endet mit .d am Node -> Tangente = normalize(d-c); sonst
                // beginnt sie mit .a am Node -> normalize(a-b). normalizesafe liefert bei
                // Degeneration (Punktkurve o.ae.) EXAKT float3.zero -> dient zugleich als
                // Validitaets-Sentinel (kein zusaetzliches bool-Array noetig).
                armEnvGood[armCount] = -1f; // V442.6: Sentinel (kein Arm-Umwelt-Wert -> nodeMean-Fallback)
                if (m_CurveLookup.TryGetComponent(edgeEntity, out Curve armFullCurve))
                {
                    // V442.3: geteilte Formel-Quelle EdgeTangentToNode — die Edge-Seite wertet
                    // damit das PASS-THROUGH-LOFT-Praedikat bitgleich aus (gleiche Vektoren).
                    tanToNode[armCount] = EdgeTangentToNode(armFullCurve.m_Bezier, nodeIsEnd);
                    // V442.6 (Zessons: "alle Darstellungsmodi fluessige Uebergaenge"): Modi 2/3
                    // sind EDGE-globale Metriken — der Arm-Wert ist die Metrik der ARM-EDGE
                    // durch DIESELBEN Formel-Quellen wie das andockende Edge-Band
                    // (PollutionGoodness/ThroughGoodnessOf). Der Mund zeigt damit exakt die
                    // Bandende-Farbe -> die Naht schliesst auch in den Sekundaer-Modi
                    // (vorher nodeMean = der V441.1-dokumentierte volle Naht-Step).
                    // m_PollutionMaxSeen sammelt weiterhin NUR der Edge-Pfad (dieselben Edges
                    // werden dort ohnehin besucht — kein Doppel-Zaehlen der Norm).
                    if (m_Options.m_ColorMode == 2)
                    {
                        float armPolPerM = 0f;
                        if (m_PollutionLookup.TryGetComponent(edgeEntity, out Game.Net.Pollution armPol))
                            armPolPerM = math.csum(armPol.m_Accumulation) / math.max(0.1f, armFullCurve.m_Length);
                        armEnvGood[armCount] = PollutionGoodness(armPolPerM);
                    }
                    else if (m_Options.m_ColorMode == 3)
                    {
                        m_EdgeStats.TryGetValue(edgeEntity, out float2 armEs); // Miss -> default(0,0) -> 1 (neutral-gruen)
                        armEnvGood[armCount] = ThroughGoodnessOf(armEs);
                    }
                }
                float3 sumIn = float3.zero, sumOut = float3.zero;
                float3 tanSumIn = float3.zero, tanSumOut = float3.zero; // V442.16: Buendel-Tangenten (s. laneTanIn-Deklaration)
                int cIn = 0, cOut = 0;
                float dSum = 0f;
                // V442.13 (RUECKBAU PHASE 2B): Die V427.35-Schraeg-Regression (skewOut, Least-
                // Squares-Momente) ist KOMPLETT entfernt — ihr letzter Konsument war die B6-
                // Schraeg-Korrektur der Sankey-Dock-Punkte; EmitLoftBands partitioniert Muender
                // ohne Schraeg-Korrektur (Slots als Anteile der Mundbreite). skewIn fiel bereits
                // in V432.1.
                // V427.22 (P2, H6): Vektor-Duration/Distance-Summen der ZULAUFENDEN Richtung dieses
                // Arms (parallel zu dSum, aber ungekuerzt fuer BlendSpeedVolume/TimeMode-Buckets).
                float4 durSumIn = float4.zero, distSumIn = float4.zero;
                float4 durSumOut = float4.zero, distSumOut = float4.zero; // V441.67
                bool flowOut = false;                                     // V441.67
                // V441.36: echte Breiten-Summe der ZULAUFENDEN Lanes dieses Arms. Muss aus
                // DERSELBEN Quelle kommen wie die endbezogene Basis des Edge-Bandes (LaneWidth),
                // sonst reisst die Breiten-Naht wieder auf — genau die Bitgleichheit, die V441.29
                // hergestellt hat (gleicher EDGE_DELTA_TOUCH-Filter, jetzt auch gleiche Breite).
                float wIn = 0f, wOut = 0f;
                for (int i = 0; i < armLanes.Length; i++)
                {
                    Entity armLane = armLanes[i].m_SubLane;
                    if (m_MasterLaneLookup.HasComponent(armLane))
                        continue;
                    bool hasFlow = m_LaneFlowLookup.TryGetComponent(armLane, out LaneFlow armFlow);
                    if (!hasFlow && !m_CarLaneLookup.HasComponent(armLane))
                        continue; // gleicher Kfz-Filter wie im Edge-Pfad (V427.11)
                    if (!m_EdgeLaneLookup.TryGetComponent(armLane, out EdgeLane armEdgeLane)
                        || armEdgeLane.m_EdgeDelta.x == armEdgeLane.m_EdgeDelta.y
                        || !m_CurveLookup.TryGetComponent(armLane, out Curve armCurve))
                        continue;
                    bool laneFwd = armEdgeLane.m_EdgeDelta.x < armEdgeLane.m_EdgeDelta.y;
                    // V427.19: echte Lane-Enden (Game.Net.Lane PathNodes) fuer die topologische Connector-
                    // Zuordnung sammeln — BEIDE m_StartNode/m_EndNode (NodeUtils.cs:307-326-Muster), armIndex
                    // = aktueller armCount-Slot (wird unten fuer diesen Arm belegt).
                    bool hasNetLane = m_LaneLookup.TryGetComponent(armLane, out Game.Net.Lane armNetLane);
                    if (laneFwd == nodeIsEnd) // zulaufend: fwd endet am m_End, bwd am m_Start
                    {
                        // V427.34: nur Lanes, deren ENDE (.d, bei Delta y) den Node beruehrt —
                        // Teilstuecke, die mitten auf der Edge enden, verfaelschen anchorIn nicht
                        // mehr. Bedingung SPIEGELGLEICH zu Iterates nEndFwd/nEndBwd-Filter, damit
                        // die Dock-Bitgleichheit (Band-Ende == anchorIn) erhalten bleibt.
                        if (nodeIsEnd ? armEdgeLane.m_EdgeDelta.y < 1f - EDGE_DELTA_TOUCH
                                      : armEdgeLane.m_EdgeDelta.y > EDGE_DELTA_TOUCH)
                            continue;
                        sumIn += armCurve.m_Bezier.d;
                        tanSumIn += armCurve.m_Bezier.d - armCurve.m_Bezier.c; // V442.16: Ankunfts-Buendeltangente (bitgleich tanEndF/B der Edge-Seite)
                        cIn++;
                        wIn += LaneWidth(armLane); // V441.36: echte Spurbreite (dieselbe Quelle wie das Edge-Band)
                        m_DiagArmLaneVisits++;     // V441.41 (#4): Connector-Seite der Arbeitsmenge
                        dSum += math.csum(math.max(float4.zero, armFlow.m_Distance));
                        durSumIn += armFlow.m_Duration; // V427.22 (P2, H6)
                        distSumIn += armFlow.m_Distance;
                        if (hasNetLane)
                        {
                            inNodes.Add(new PathNodeArm { m_PathNode = armNetLane.m_StartNode, m_ArmIndex = armCount });
                            inNodes.Add(new PathNodeArm { m_PathNode = armNetLane.m_EndNode, m_ArmIndex = armCount });
                        }
                    }
                    else
                    {
                        // V427.34: abfahrend — nur Lanes, deren ANFANG (.a, bei Delta x) den Node
                        // beruehrt (Spiegelbild zu Iterates nStartFwd/nStartBwd-Filter).
                        if (nodeIsEnd ? armEdgeLane.m_EdgeDelta.x < 1f - EDGE_DELTA_TOUCH
                                      : armEdgeLane.m_EdgeDelta.x > EDGE_DELTA_TOUCH)
                            continue;
                        sumOut += armCurve.m_Bezier.a;
                        tanSumOut += armCurve.m_Bezier.b - armCurve.m_Bezier.a; // V442.16: Abfahrts-Buendeltangente (bitgleich tanStartF/B der Edge-Seite)
                        cOut++;
                        wOut += LaneWidth(armLane); // V441.36: echte Spurbreite der abfahrenden Seite
                        // V441.67 [BEFUND D]: dieselben zwei Felder, die der Einlauf-Zweig oben
                        // sammelt. armFlow ist hier bereits geladen — es kostet zwei Additionen,
                        // keine zusaetzliche Iteration und keinen zweiten Lookup.
                        durSumOut += armFlow.m_Duration;
                        distSumOut += armFlow.m_Distance;
                        flowOut |= hasFlow;
                        m_DiagArmLaneVisits++;      // V441.41 (#4): Connector-Seite der Arbeitsmenge
                        if (hasNetLane)
                        {
                            outNodes.Add(new PathNodeArm { m_PathNode = armNetLane.m_StartNode, m_ArmIndex = armCount });
                            outNodes.Add(new PathNodeArm { m_PathNode = armNetLane.m_EndNode, m_ArmIndex = armCount });
                        }
                    }
                }
                if (cIn > 0)
                {
                    anchorIn[armCount] = sumIn / cIn;
                    widthIn[armCount] = wIn; // V441.36: echte Breiten-Summe statt Anzahl x Nominal
                    countIn[armCount] = cIn;
                    // V427.35: Schraeg-Steigung der zulaufenden Haltelinie (Least Squares:
                    // cov(lat,long)/var(lat)); mind. 2 Lanes + 0.5m laterale Streuung, Clamp +-1.5
                    // (~56 Grad) gegen pathologische Ausreisser. Sonst 0 = senkrecht (Altverhalten).
                    // V432.1: skewIn-Berechnung entfernt (s. Hygiene-Kommentar bei den Momenten oben).
                }
                if (cOut > 0)
                {
                    anchorOut[armCount] = sumOut / cOut;
                    countOut[armCount] = cOut;
                    widthOut[armCount] = wOut; // V441.36
                    // V441.67 [BEFUND D]: bewusst in DIESEM Block (cOut > 0), nicht im
                    // cIn-Block darueber — ein Arm kann rein abfahrend sein (Einbahn), dann
                    // ist cIn == 0 und die Werte waeren nie gesetzt worden.
                    durationOutArm[armCount] = durSumOut;
                    distanceOutArm[armCount] = distSumOut;
                    hasFlowOutArm[armCount] = flowOut;
                }
                distIn[armCount] = dSum;
                durationInArm[armCount] = durSumIn; // V427.22 (P2, H6)
                distanceInArm[armCount] = distSumIn;
                laneTanIn[armCount] = tanSumIn;   // V442.16: unnormalisiert (Konsum normalisiert —
                laneTanOut[armCount] = tanSumOut; // gleiche Operation wie der Edge-LSQ-Aufrufer)
                armCount++;
            }

            // V442.3 (PASS-THROUGH-LOFT): Durchlauf-Nodes (2 Arme) mit Kurswechsel > ~15 Grad
            // laufen jetzt durch DIESELBE Loft-Maschine wie Kreuzungen — EmitLoftBands ist fuer
            // armCount==2 der Trivialfall (eine Beziehung je Richtung, Slot [0,1], FitCurve mit
            // den Arm-Tangenten = Vanillas Node-Lane-Konstruktion folgt der Biegung). U-Turn-
            // Lanes am Node werden wie ueberall gedroppt (bestIn==bestOut-Guard). Gerade
            // Durchlaeufe (<= ~15 Grad) kehren unveraendert vorher um (Weg-b-Warp-Stoss der
            // Edge-Seite, kein Band — Vertex-Budget). Praedikat + Tangenten sind BITGLEICH die
            // der Edge-Seite (eine Formel-Quelle, s. PASSTHROUGH_LOFT_MIN_DOT).
            // V442.6 [1b]: Quote der Schwellen-Entscheidung erheben (einmal auswerten).
            bool passLoft2 = armCount == 2 && PassThroughLoft(tanToNode[0], tanToNode[1]);
            if (armCount == 2)
            {
                m_DiagPassLoftSeen++;
                if (passLoft2)
                    m_DiagPassLoftHit++;
            }
            if (armCount < 2 || (armCount == 2 && !passLoft2))
            {
                armEnvGood.Dispose(); // V442.6 (beide Austritte, s. Deklaration)
                DisposeArmArrays(anchorIn, anchorOut, countIn, countOut, widthIn, widthOut, distIn,
                    tanToNode, durationInArm, distanceInArm, inNodes, outNodes,
                    durationOutArm: durationOutArm, distanceOutArm: distanceOutArm,
                    hasFlowOutArm: hasFlowOutArm,
                    laneTanIn: laneTanIn, laneTanOut: laneTanOut); // V441.67/V442.16 (benannt, s. Signatur-Kommentar)
                return;
            }

            // Gruene Welle: bei gesyncter Kreuzung auch das Kreuzungsinnere gold markieren (Korridor-Kontinuitaet)
            bool greenWave = false;
            if (m_Options.m_ShowGreenWave)
            {
                if (m_CustomTrafficLightsLookup.TryGetComponent(node, out var ctl))
                {
                    greenWave = ctl.IsGreenWaveMember(); // V447.0 (O-1): Formel-Quelle CustomTrafficLights, bit-identisch
                }
                else if (armCount == 2 && m_ConnectedEdgeLookup.TryGetBuffer(node, out DynamicBuffer<Game.Net.ConnectedEdge> gwCe))
                {
                    // V442.6: ampelloser Durchlauf-Node (Pass-Through-Loft) — Korridor-Gold wie
                    // die Edge-Seite: beide Ketten-Richtungen muessen dieselbe Sync-Gruppe
                    // erreichen, sonst risse der goldene Korridor an jeder Biegung.
                    int found = 0;
                    uint gwG1 = 0, gwG2 = 0;
                    bool gwOk = true;
                    for (int i = 0; i < gwCe.Length && found < 2; i++)
                    {
                        Entity other = gwCe[i].m_Edge;
                        if (other == Entity.Null || !IsValidRoadArm(other, out Edge gwOe))
                            continue;
                        if (gwOe.m_End != node && gwOe.m_Start != node)
                            continue;
                        Entity far = gwOe.m_Start == node ? gwOe.m_End : gwOe.m_Start;
                        if (!TryGetSyncGroupThroughChain(far, other, out uint g, out _)) // V443.38: Offset hier ohne Belang (nur das Band-Flag)
                        {
                            gwOk = false;
                            break;
                        }
                        if (found == 0) gwG1 = g; else gwG2 = g;
                        found++;
                    }
                    greenWave = gwOk && found == 2 && gwG1 == gwG2;
                }
            }

            // ---- Buendelung: Connector-Lanes per naechstem Anker den Fahrtbeziehungen zuordnen ----
            int cellCount = armCount * armCount;
            NativeArray<ConnGroup> groups = new NativeArray<ConnGroup>(cellCount, Allocator.Temp);
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity subLane = subLanes[i].m_SubLane;
                // V427.18 (Refuter-Fund R1, "Setherenstrasse ohne Rechtsabbieger"): Node-Pfad bekommt
                // denselben Neutral-Fallback wie der Edge-Pfad (V427.11/14) — Kfz-Connector OHNE
                // LaneFlow-Daten wurde bisher STILL gedroppt. Master zuerst (tragen CarLane ohne
                // LaneFlow, CarLane.cs:52-55); CarLane ist Pflicht und haertet zugleich gegen Tram-/
                // Zug-Lanes mit LaneFlow (TrainNavigationSystem schreibt LaneFlow per TryGet).
                if (m_MasterLaneLookup.HasComponent(subLane))
                    continue;
                if (!m_CarLaneLookup.HasComponent(subLane))
                    continue;
                bool hasFlow = m_LaneFlowLookup.TryGetComponent(subLane, out LaneFlow laneFlow);
                if (!hasFlow)
                    laneFlow = default;
                // NodeLane = das EdgeLane-Pendant der Node-Lanes (NetLanePrefab.cs:56)
                if (!m_NodeLaneLookup.HasComponent(subLane))
                    continue;
                if (!m_CurveLookup.TryGetComponent(subLane, out Curve laneCurve))
                    continue;
                // Connector-Kurven laufen IN Fahrtrichtung (Recon [SICHER]: a=einmuendend, d=ausgehend,
                // LaneSystem.cs:6955/:7224) -> a matcht gegen Einlauf-Anker, d gegen Auslauf-Anker.
                // V427.18 (Fix A): naechster-Arm-GEWINNT — der harte 30m-Reject (ARM_SNAP_MAX_DISTSQ)
                // droppte an Riesen-Kreuzungen (Haltelinien-Rueckversatz) ganze Fahrtbeziehungen still.
                // V427.19 STRUKTUR: PRIMAER echte Lane-Topologie statt Zentroid-Raten. Die Connector-Lane
                // gehoert zum Quell-Arm, dessen zulaufende Edge-Lane connectorLane.m_StartNode matcht, und
                // zum Ziel-Arm ueber m_EndNode (NodeUtils.cs:307-326: BEIDE Edge-Lane-Seiten liegen in
                // inNodes/outNodes). Exact-Match via PathNode.Equals (blittabler SearchKey, Burst-safe).
                // Ein per PathNode gefundener Arm hat garantiert countIn/countOut>0 (nur befuellte Aeste
                // tragen PathNodes bei) -> anchorIn/anchorOut + groups-Index bleiben gueltig.
                int bestIn = -1, bestOut = -1;
                if (m_LaneLookup.TryGetComponent(subLane, out Game.Net.Lane connNetLane))
                {
                    for (int e = 0; e < inNodes.Length; e++)
                        if (inNodes[e].m_PathNode.Equals(connNetLane.m_StartNode)) { bestIn = inNodes[e].m_ArmIndex; break; }
                    for (int e = 0; e < outNodes.Length; e++)
                        if (outNodes[e].m_PathNode.Equals(connNetLane.m_EndNode)) { bestOut = outNodes[e].m_ArmIndex; break; }
                }
                // FALLBACK (nur wo KEIN Exact-Match): naechster-Anker wie V427.18 — Fremd-Prefabs mit
                // atypischem Lane-Baking duerfen nicht auf "kein Band" regressieren. Verhalten dort identisch
                // zum bisherigen Stand (nur die Richtung ohne Treffer faellt zurueck).
                if (bestIn < 0)
                {
                    float bestInDist = float.MaxValue;
                    for (int e = 0; e < armCount; e++)
                        if (countIn[e] > 0)
                        {
                            float d2 = math.lengthsq(laneCurve.m_Bezier.a - anchorIn[e]);
                            if (d2 < bestInDist) { bestInDist = d2; bestIn = e; }
                        }
                }
                if (bestOut < 0)
                {
                    float bestOutDist = float.MaxValue;
                    for (int e = 0; e < armCount; e++)
                        if (countOut[e] > 0)
                        {
                            float d2 = math.lengthsq(laneCurve.m_Bezier.d - anchorOut[e]);
                            if (d2 < bestOutDist) { bestOutDist = d2; bestOut = e; }
                        }
                }
                // V427.22 (P4): Diagnose-Netz — Original-Bedingung bit-identisch aufgespalten (jeder der
                // drei Faelle "continue"t weiterhin, keine Verhaltensaenderung), nur fuer zwei getrennt
                // gezaehlte Ausschlussgruende: (a) unzuordenbar (Exact+Fallback beide fehlgeschlagen),
                // (b) U-Turn-Guard (Quelle==Ziel-Arm, Zessons P3: pro forma aus) — Log-Grundlage fuer H4(d1).
                if (bestIn < 0 || bestOut < 0)
                {
                    m_DiagConnectorArmMiss++;
                    continue;
                }
                if (bestIn == bestOut)
                {
                    m_DiagUTurnGuardDropped++;
                    continue;
                }
                int key = bestIn * armCount + bestOut;
                ConnGroup g = groups[key];
                g.m_Duration += laneFlow.m_Duration;
                g.m_Distance += laneFlow.m_Distance;
                g.m_A += laneCurve.m_Bezier.a; g.m_B += laneCurve.m_Bezier.b;
                g.m_C += laneCurve.m_Bezier.c; g.m_D += laneCurve.m_Bezier.d;
                g.m_Length += laneCurve.m_Length;
                g.m_Count++;
                g.m_HasFlow |= hasFlow; // V427.18: Gruppe ohne jede echte LaneFlow-Daten -> Neutral-Bridge (Pass 3)
                groups[key] = g;
            }

            // V427.21 (C2): Budget NODE-WEISE statt mitten in der Schleife pruefen — der alte
            // "&& m_RawBands.Length < MAX_INSTANCES"-Abbruch liess Kreuzungen HALB gezeichnet (nur
            // die ersten paar Fahrtbeziehungen in Key-Reihenfolge), sobald der globale Cap waehrend
            // dieses Nodes voll lief. FIX: nicht-leere Gruppen VORAB zaehlen; passt der GANZE Node
            // nicht mehr ins Budget, wird er komplett uebersprungen — konsistent mit dem Rand-Luecken-
            // Verhalten sonst im Job (ganze Entities werden ausgelassen, nie ein halb gezeichnetes —
            // seit V442.37 sitzt genau diese "ganz oder gar nicht"-Entscheidung je Entity im Merge).
            // V427.25 (SLOT-MODELL): connWidthPre ueber cellCount VORBERECHNEN — EINE Formel-Quelle,
            // die spaeter sowohl die Slot-Aufteilung in Pass 1/2 als auch den finalen TryAddBand-Aufruf
            // speist (ersetzt die bisherige zweite Inline-Berechnung dort, keine Drift mehr moeglich).
            // In denselben Scan wie das bestehende nonEmptyGroups-Zaehlen gelegt (kein zusaetzlicher
            // cellCount-Durchlauf). Allokation VOR dem Budget-Skip-Return -> Dispose an BEIDEN
            // Methodenaustritten noetig (s.u. + Methodenende).
            NativeArray<float> connWidthPre = new NativeArray<float>(cellCount, Allocator.Temp);
            // V427.26 (W3-U4): Fuellungs-Faktor je Quell-Arm — datentragende Arme VOLUMENSKALIERT
            // (lerp ADER_FILL_MIN..MAX ueber das Arm-Volumen, EXAKT wie das volumenskalierte Edge-
            // Bandende, Pass-3-widthStart/widthEnd-Formel), statt der bisherigen FIX-Fuellung ADER_FILL_MAX. Das behob die ~43%-
            // Ueberbreite der Connector-Faser bei wenig Verkehr (Bruch am Einlauf-Ende der Naht).
            // Neutral-/Einschwing-Arme behalten ADER_FILL_MAX (altes Verhalten) — an Frisch-Netzen
            // ist die geglaettete Edge-Breite selbst noch nicht volumendefiniert, ein Volumen-Scale
            // hier wuerde nur einen NEUEN Bruch aufmachen. Das Arm-Volumen kommt aus BlendSpeedVolume
            // (bisher fuer die Connector-Breite verworfen); dieselbe Formel wie die Edge-Volumen-Basis.
            NativeArray<float> armFill = new NativeArray<float>(armCount, Allocator.Temp);
            // V431.0 (MUND-KONTINUITAET): Arm-Volumen zusaetzlich ROH aufheben (-1 = neutral/leer) —
            // Pass 3 braucht es als Input der Edge-identischen Trunk-Startbreiten-Formel.
            NativeArray<float> armVol01 = new NativeArray<float>(armCount, Allocator.Temp);
            for (int a = 0; a < armCount; a++)
            {
                armVol01[a] = -1f;
                if (countIn[a] == 0) { armFill[a] = ADER_FILL_MAX; continue; }
                // V441.18 (Option C): Arm-Norm pro ANKOMMENDER Spur — gleiche Skala wie das
                // Edge-Band desselben Arms (dort widthBasis/LANE_NOMINAL_WIDTH), damit die
                // W3-U3-Identitaet (Connector-Startfarbe == Edge-Bandende-Farbe) traegt.
                // V441.24 (Deep-Dive-Praezisierung, KEIN Verhaltenseingriff): Diese Identitaet
                // gilt exakt nur bei lueckenlosen Strassen. Das Edge-Band normiert ueber nFwd
                // (ALLE Fwd-Lanes, denn es summiert deren Flow ueber die ganze Edge), der
                // Arm-Scan hier ueber countIn (nur END-BERUEHRENDE, V427.34-Filter — er summiert
                // auch nur deren Flow). Endet eine Spur VOR dem Node (Spurreduzierung, laut
                // V441.22-Log real: SplitLaneDirs=2106), ist nFwd > countIn und die beiden
                // Farben weichen ab. BEIDE Seiten sind fuer sich KORREKT — jede normiert ueber
                // genau die Lanes, deren Flow sie aggregiert hat; die Abweichung ist sogar
                // physikalisch richtig (weniger Spuren am Node tragen mehr Last je Spur).
                // Ein "Fix" muesste eine der beiden Seiten bewusst falsch normieren, deshalb
                // bleibt es so — nur die Kommentar-Zusicherung war zu absolut formuliert.
                BlendSpeedVolume(true, durationInArm[a], distanceInArm[a], math.max(1f, countIn[a]), // V441.23: Spurzahl statt Norm
                    out float armSpeedIgn, out float armVol, out bool armNeutral);
                armFill[a] = armNeutral ? ADER_FILL_MAX : math.lerp(ADER_FILL_MIN, ADER_FILL_MAX, armVol);
                if (!armNeutral)
                    armVol01[a] = armVol;
            }
            // V427.27 (Q2): Quell-Arm-Goodness EINMAL pro Arm vorberechnen statt pro Fahrtbeziehung neu —
            // die Bau-Schleife unten braucht denselben Wert bis zu armCount-1 mal fuer denselben inArm
            // (ein Quell-Arm speist i.d.R. mehrere Ziel-Arme). ComputeArmSourceGoodness() ist deterministisch
            // und haengt NUR von durationInArm[a]/distanceInArm[a] + den waehrend ProcessNode() konstanten
            // Options ab -> bit-identisches Ergebnis, reiner Vorberechnungs-Cache analog armFill (auch fuer
            // Arme mit countIn[a]==0 unkritisch: BlendSpeedVolume liefert bei Null-Duration deterministisch
            // neutral=true -> -1f, wie der bisherige Re-Call es fuer nie erreichte inArm-Werte ohnehin taete).
            NativeArray<float> sourceGoodnessPerArm = new NativeArray<float>(armCount, Allocator.Temp);
            for (int a = 0; a < armCount; a++)
                sourceGoodnessPerArm[a] = m_Options.m_ColorMode >= 2
                    ? armEnvGood[a] // V442.6: Modi 2/3 = Arm-Edge-Metrik (ungerichtet; -1 -> nodeMean-Fallback in Pass 3)
                    : ComputeArmSourceGoodness(durationInArm[a], distanceInArm[a], countIn[a]); // V441.18: Spurzahl des ANKOMMENDEN Arms
            int nonEmptyGroups = 0;
            for (int key = 0; key < cellCount; key++)
            {
                ConnGroup gPre = groups[key];
                if (gPre.m_Count == 0)
                    continue;
                nonEmptyGroups++;
                int inArmPre = key / armCount;
                // ANTEILIGE Breite (Zessons-Modell): Verkehrsanteil der Beziehung am Einlauf-Arm.
                // V441.33 (KORREKTUR EINER FALSCHEN SELBSTBESCHREIBUNG): Hier stand, der 0,5-Zweig
                // sei ohne Einlauf-Daten ein "ehrlicher Mittelwert statt geratener Praezision".
                // Ehrlich ist er nur fuer GENAU ZWEI Abzweige — er ist ja kein Mittelwert, sondern
                // ein fester Anteil je Beziehung, und n davon summieren sich auf n/2 der Arm-Ader
                // (drei Abzweige = 150%, vier = 200%). Damit erzeugte ausgerechnet der
                // "ehrliche" Zweig den Breitensprung, den V441.32 an der Hauptquelle beseitigt hat.
                // Der Wert bleibt als Platzhalter stehen (ohne Daten IST die Aufteilung unbekannt),
                // aber die Summe wird unten strukturell auf die Arm-Ader zurueckgeholt — dadurch
                // wird aus n gleichen Platzhaltern exakt die Gleichverteilung 1/n, die hier
                // gemeint war. Wer diesen Zweig anfasst, muss die Renormierung mitdenken.
                // EXAKT dieselbe Formel wie zuvor inline in der Bau-Schleife (s.u., dort jetzt Read).
                // V441.29d [AUDIT-FUND F-E1 — geprueft, BEWUSST so, nicht "vergessen anzugleichen"]:
                // Hier steht m_DISTANCE, waehrend die FARBE seit V441.23 m_Duration nutzt. Das
                // sieht nach einer Inkonsistenz aus, ist aber der technisch einzig richtige Stand:
                // ein Sankey-Profil verlangt eine ERHALTUNGSGROESSE (was in den Knoten hineinfliesst,
                // muss ihn auch verlassen). m_Distance ist ein Fluss und erhalten; m_Duration ist
                // Dichte mal Zeit und NICHT erhalten — ein gestauter Arm akkumuliert Verweilzeit
                // ohne Obergrenze. Mit duration gerechnet wuerden sich die Anteile eines Knotens
                // nicht mehr zu 1 summieren, und die Masseerhaltung der Verjuengung (der Kern des
                // ganzen Sankey-Modells) waere gebrochen.
                // SICHTBARE FOLGE, bewusst getragen: eine voll gestaute Abbiegebeziehung wird
                // tiefrot (Belastung hoch) und zugleich duenn (Durchsatz gering). Das ist keine
                // Fehldarstellung, sondern die praezise Beschreibung eines Nadeloehrs — "hier will
                // viel durch, es kommt aber wenig durch". Wer Breite und Farbe hier auf dieselbe
                // Groesse zieht, gewinnt scheinbare Konsistenz und verliert die Aussage.
                float sharePre = distIn[inArmPre] > 1e-3f
                    ? math.saturate(math.csum(math.max(float4.zero, gPre.m_Distance)) / distIn[inArmPre])
                    : 0.5f;
                // V441.60 (JENS-ENTSCHEID "Sankey geht visuell unter"): KONTRAST-KURVE auf den
                // Verkehrsanteil. Die Breite war streng proportional zum Anteil — bei 50/25/25
                // ist der Hauptstrom doppelt so dick (gut sichtbar), bei 40/30/30 nur 1,33x
                // (geht unter, obwohl es stimmt). SANKEY_GAMMA spreizt die Anteile, die
                // Renormierung unten holt die Summe zurueck auf die Arm-Ader.
                // MASSEERHALTUNG BLEIBT: Sum(share^g)/Sum(share^g) = 1 per Konstruktion — der
                // Mund ist weiterhin exakt so breit wie sein Arm, die Naht schliesst unveraendert.
                // Was sich aendert, ist AUSSCHLIESSLICH die Aufteilung INNERHALB des Arms.
                // EHRLICHKEITS-PREIS, bewusst und hier benannt: Die Breiten sind danach nicht
                // mehr streng proportional zum Verkehr (aus 50/25/25 wird 59/21/21). Das ist eine
                // WAHRNEHMUNGS-Korrektur wie die log-Kennlinie bei der Farbe (V441.29) — dort
                // haben wir dieselbe Entscheidung schon einmal getroffen und aus demselben Grund:
                // eine mathematisch exakte Darstellung, die niemand ablesen kann, erfuellt ihren
                // Zweck nicht. Der Unterschied zur Farbe: dort war die Kennlinie ZWINGEND (6
                // Oktaven Streuung), hier ist sie eine bewusste Zuspitzung. Deshalb als Konstante
                // mit Neutralwert 1.0 — wer sie zurueckdreht, bekommt exakte Proportionen zurueck.
                if (SANKEY_GAMMA != 1f)
                    sharePre = math.pow(sharePre, SANKEY_GAMMA);
                // V427.26 (W3-U4): Fuellung volumenskaliert (armFill[inArmPre]) statt fix ADER_FILL_MAX.
                // V441.32 (JENS-TEST 6, ZWEI BEFUNDE MIT EINER WURZEL — der MINDEST-Clamp ist weg):
                // Hier stand clamp(..., CONNECTOR_WIDTH, ADER_MAX). Der untere Clamp wirkte auf die
                // EINZELNE Beziehung und hat damit gleich zwei Dinge kaputt gemacht, die Zessons beide
                // gemeldet hat. Rechenbeispiel (4-Arm-Kreuzung, 2-spurige Arme, Anteile 25/50/25):
                //   Arm-Ader = widthIn*armFill = 8m * 0,39 = 3,12m
                //   roh      = 0,78 / 1,56 / 0,78
                //   geklemmt = 1,40 / 1,56 / 1,40   (zwei von drei hochgezogen)
                // (1) SUMME: mouthWidth wird 4,36m gegen ein Edge-Band von 3,12m = +40% Sprung —
                //     exakt Zessons' "das summierte Element ist breiter als der aufnehmende Trunk".
                //     OHNE den Clamp gilt Sum(share) = 1, also Sum(Breiten) = widthIn*armFill =
                //     EXAKT die Edge-Band-Breite. Der Sprung verschwindet nicht durch Kaschieren,
                //     sondern weil die Masseerhaltung wieder aufgeht.
                // (2) PROPORTIONEN: aus 25/50/25 wurde 32/36/32 — der Hauptstrom sah fast aus wie
                //     die Nebenstroeme. Das ist der Grund, aus dem "Sankey nicht raussticht"
                //     (Zessons: "es sollte deutlicher erkennbar sein, in welche Richtung sich die
                //     meisten Fahrzeuge bewegen"). Roh ist der 50%-Strang jetzt exakt doppelt so
                //     breit wie die 25%-Straenge.
                // WARUM DER CLAMP TROTZDEM NICHT FEHLT: er sollte SICHTBARKEIT sichern ("Delta-Look
                // statt Alpha-Matsch"), stand dafuer aber am falschen Ort. Sichtbarkeit ist eine
                // RENDERZEIT-Frage und wird bereits im gezeichneten, bildschirmkonstanten Raum
                // geloest (EmitRibbon klemmt jede Breite auf DRAW_WIDTH_MIN, zoomrichtig). Ein
                // zweiter Mindestwert in Bauzeit-Metern war doppelt gemoppelt — und weil er VOR
                // der Summenbildung greift, bezahlte man ihn mit Masseerhaltung und Aussagekraft.
                // Der obere Deckel BLEIBT: er begrenzt einzelne Ausreisser, ohne die Summe
                // aufzublaehen (er kann sie nur verkleinern, nie vergroessern).
                connWidthPre[key] = math.min(widthIn[inArmPre] * armFill[inArmPre] * sharePre, ADER_MAX);
            }
            // V441.33 (WORKAROUND ERSETZT — "ehrlicher Mittelwert" war bei n != 2 schlicht falsch):
            // Der sharePre-Fallback fuer einen Arm OHNE Flussdaten setzt 0,5 je Beziehung. Das
            // summiert sich bei n Abzweigen auf n/2 der Arm-Ader (drei = 150%, vier = 200%) und
            // erzeugt damit genau den Breitensprung, den V441.32 an der Hauptquelle beseitigt hat.
            // ROBUSTE LOESUNG statt eines zweiten Sonderfall-Zweigs: die Summe je Einlauf-Arm wird
            // auf die Arm-Ader zurueckgeholt, sobald sie sie ueberschreitet. Das ist strukturell
            // dicht statt fall-spezifisch — Sum(share) <= 1 gilt fuer ECHTE Anteile immer, ein
            // Ueberschuss KANN also nur aus einem Ersatzwert stammen. Proportional, also wird aus
            // n gleichen Platzhaltern exakt die Gleichverteilung 1/n, die dort gemeint war.
            //
            // POSITION IST KRITISCH [SELBSTKORREKTUR: die erste Fassung stand ~130 Zeilen weiter
            // unten bei der Diagnose]: connWidthPre wird vom KONSUMENTEN dahinter fuer die
            // laterale Slot-Verteilung gelesen — seit V442.1 ist das die Loft-Partition
            // (EmitLoftBands, srcSlot/dstSlot-Anteile; vorher AssignFanSlots). Renormiert man
            // erst danach, ordnet die Partition die Baender nach Breiten an, die sie nachher
            // gar nicht mehr haben — die Slots saessen systematisch falsch. Die Renormierung
            // MUSS also vor JEDEM Konsumenten stehen.
            // Sie laeuft bewusst ueber ALLE Beziehungen (m_Count > 0), nicht nur die spaeter
            // sichtbaren: die Aufteilung eines Arms ist eine Eigenschaft des Arms, nicht der
            // Sichtbarkeit. Bei n gleichen Platzhaltern ergibt armAder/(n*0,5*armAder) genau den
            // Faktor, der jeden auf 1/n bringt; eine spaetere visKey-Filterung senkt die Summe
            // dann legitim (leere Beziehungen sollen den Arm auch nicht fuellen).
            for (int ra = 0; ra < armCount; ra++)
            {
                if (countIn[ra] == 0)
                    continue;
                float rSum = 0f;
                for (int rOut = 0; rOut < armCount; rOut++)
                {
                    int rk = ra * armCount + rOut;
                    if (groups[rk].m_Count > 0)
                        rSum += connWidthPre[rk];
                }
                float armAder = math.clamp(widthIn[ra] * armFill[ra], ADER_MIN, ADER_MAX);
                // V441.60: Mit aktiver Kontrast-Kurve muss IMMER normiert werden, nicht nur bei
                // Ueberschuss. Grund: fuer Anteile < 1 ist share^g < share, die Summe faellt also
                // SYSTEMATISCH unter die Arm-Ader (bei 50/25/25 und g=1,5 auf 60%). Der alte
                // Guard "nur bei Ueberschuss" haette hier nie gegriffen, und der Mund waere auf
                // 60% geschrumpft — die Renormierung IST bei Gamma der Mechanismus, der die
                // Masseerhaltung herstellt, nicht bloss eine Notbremse gegen Ersatzwerte.
                // (Die Optik haette es ueberlebt, weil ComputeMouthDrawnScale proportional wieder
                // aufblaest — aber MundReserve und die Faecher-Slots haetten mit Werten gerechnet,
                // die so nie gezeichnet werden. Genau die Klasse Fehler, die uns V441.29 gekostet
                // hat: eine Groesse, die etwas anderes misst als das Bild.)
                // Bei SANKEY_GAMMA == 1f bleibt das Verhalten BIT-IDENTISCH zu vorher.
                if (rSum <= 1e-3f || (SANKEY_GAMMA == 1f && rSum <= armAder))
                    continue;
                float ren = armAder / rSum;
                for (int rOut = 0; rOut < armCount; rOut++)
                {
                    int rk = ra * armCount + rOut;
                    if (groups[rk].m_Count > 0)
                        connWidthPre[rk] *= ren;
                }
            }
            if (m_RawBands.Length + nonEmptyGroups > MAX_INSTANCES)
            {
                m_DiagNodesSkippedBudget++; // V427.22 (P4): Diagnose-Netz — C2-Guard-Skip zaehlen (Trace H4(d1))
                groups.Dispose();
                connWidthPre.Dispose(); // V427.25
                armFill.Dispose(); // V427.26 (U4)
                armVol01.Dispose(); // V441.9 (Monolith-Review): fehlte auf DIESEM Exit seit V431.0 —
                                    // praktisch mild (Temp wird am Job-Ende bulk-befreit), aber die
                                    // Dispose-Disziplin dieses Pfads war sonst lueckenlos.
                sourceGoodnessPerArm.Dispose(); // V427.27 (Q2)
                DisposeArmArrays(anchorIn, anchorOut, countIn, countOut, widthIn, widthOut, distIn,
                    tanToNode, durationInArm, distanceInArm, inNodes, outNodes,
                    durationOutArm: durationOutArm, distanceOutArm: distanceOutArm,
                    hasFlowOutArm: hasFlowOutArm,
                    laneTanIn: laneTanIn, laneTanOut: laneTanOut); // V441.67/V442.16 (benannt, s. Signatur-Kommentar)
                return;
            }

            // ================= V442.0 (MOUTH-LOFT): KREUZUNGS-LAYER ================================
            // Ab hier uebernimmt der Loft-Treiber (EmitLoftBands, eigene Datei) — Partition der
            // Mund-Kanten + freie Loft-Baender zwischen zwei FitCurve-Kanten mit gemeinsamen
            // Arm-Tangenten (Architektur workspace/2026-08-10/V442_0_Mouth_Loft_Architektur.md).
            // V442.1 (RUECKBAU Phase 1, nach dem Ingame-Beweis der Testrunde 1): Der V430-V441-
            // Sankey-Treiber (Faecher-Slots, Phase B Trunk/Branch, Phase C Joiner/Collector,
            // Seiten-Pass, Nachlaeufe — ~1180 Zeilen), der hier per LOFT_JUNCTIONS/CS0162-Beweis
            // abgeklemmt stand, ist ENTFERNT. Referenz-Stand des alten Pfads: Zessons-Backup
            // vor V442.0 (V441.104).
            EmitLoftBands(node, armCount, groups, connWidthPre, sourceGoodnessPerArm,
                anchorIn, anchorOut, tanToNode, laneTanIn, laneTanOut, countIn, countOut,
                durationOutArm, distanceOutArm, style, greenWave);
            armEnvGood.Dispose(); // V442.6 (beide Austritte, s. Deklaration)
            groups.Dispose();
            connWidthPre.Dispose();
            armFill.Dispose();
            armVol01.Dispose();
            sourceGoodnessPerArm.Dispose();
            DisposeArmArrays(anchorIn, anchorOut, countIn, countOut, widthIn, widthOut, distIn,
                tanToNode, durationInArm, distanceInArm, inNodes, outNodes,
                durationOutArm: durationOutArm, distanceOutArm: distanceOutArm,
                hasFlowOutArm: hasFlowOutArm,
                laneTanIn: laneTanIn, laneTanOut: laneTanOut); // V442.16
        }

        // V427.6: baut EIN gerichtetes Roh-Band (Mathe identisch zur bisherigen Edge-Logik, nur pro Richtung).
        // V427.9: nimmt die GEMITTELTE Richtungs-Mittellinie (Bezier4x3-Ctor-Beleg: BlockSystem.cs:590)
        // statt einer Repraesentanten-Lane entgegen; isNode = Kreuzungs-Connector (Einzel-Lane-Normierung).
        // V430.1: Rueckgabe bool (Band tatsaechlich im Puffer?) — der Sankey-Treiber MUSS wissen,
        // ob sein Trunk gelandet ist (NaN-Ruestung/Kapazitaet skippen still), sonst schweben Gores.
        private bool TryAddBand(Bezier4x3 curve, float curveLength, float4 duration, float4 distance, float pollutionPerMeter, float throughGoodness,
            Entity curveStartNode, Entity curveEndNode, OverlayRenderSystem.StyleFlags style, bool greenWave, float widthBasis, bool isNode, float sampleWeight, bool hasFlowData,
            bool roundStart, bool roundEnd, // V427.18 (P3): runde Kappen nur an echten Enden
            bool fadeStart, bool fadeEnd, // V427.20 (B2): strukturelles Fade-Signal (Arm-Zahl < 2) statt nodeAgg-Herleitung in Pass 3
            float sourceGoodness, // V427.22 (P2, H6): Quell-Arm-Goodness (nur Connectors, sonst -1); Edge-Aufrufer uebergeben -1f
            float seamBasisStart, float seamBasisEnd, // V427.31b: gemeinsame 2-Arm-Seam-Breiten-Basis (0 = kein Seam)
            float3 warpShiftStart, float3 warpShiftEnd, // V429.0: end-lokaler Naht-Warp (zero = kein Seam)
            // V442.13 (RUECKBAU PHASE 2B): peelT/peelW/peelBranch-Parameter entfernt — alle drei
            // Aufrufer uebergaben die Defaults (zero/false), die RawBand-Felder sind gefallen.
            // V441.29b: endbezogene Breiten-Basis (s. RawBand-Feld). BEWUSST OPTIONAL und am Ende:
            // so bleiben die drei Connector-Aufrufstellen woertlich unveraendert. Nur die
            // beiden Edge-Aufrufer (fwd/bwd) uebergeben echte Werte.
            // V441.50 [KOMMENTAR-KORREKTUR — die alte Fassung war eine aktive Falle]: Hier stand,
            // es gebe "keine Gelegenheit, in einer 20-Parameter-Liste zwei float-Argumente zu
            // vertauschen". Genau das ist danach passiert und blieb zwei Versionen unentdeckt:
            // V441.36 haengte laneCountIn hinten an, V441.43 schob endVol01Start/End DAVOR ein,
            // ohne die beiden Aufrufer mitzuziehen. Weil alle fuenf Parameter float sind, gab es
            // keinen Compile-Fehler — die Spurzahl landete im Volumen und ein Volumen in der
            // Spurzahl (Wirkung s. Aufrufstelle ~924).
            // LEHRE: Eine lange typgleiche Parameterliste IST die Gefahr, das Anhaengen "am Ende"
            // schuetzt nicht davor — es verlagert sie nur auf die naechste Einfuegung in der Mitte.
            // Wer hier Parameter ergaenzt: NUR mit benannten Argumenten aufrufen (die Edge-Aufrufer
            // tun das seit V441.50) und die Reihenfolge NIE als Sicherheit betrachten.
            float endBasisStart = 0f, float endBasisEnd = 0f,
            // V441.43 (FINDING 4): endbezogenes Volumen, Sentinel -1 = "kein Wert" (s. Erhebung).
            // Wie endBasis* optional am Ende — die Connector-Aufrufer bleiben unveraendert.
            float endVol01Start = -1f, float endVol01End = -1f,
            // V441.36: EXPLIZITE Spurzahl fuer die Last-Mittelung. Bis hierher wurde sie aus
            // widthBasis/LANE_NOMINAL_WIDTH zurueckgerechnet — das funktionierte nur, solange die
            // Breite ein VIELFACHES der Nominalbreite war, und blockierte damit genau den Wechsel
            // auf echte Spurbreiten. Jetzt getrennt: widthBasis traegt Meter, laneCountIn traegt
            // eine Anzahl. 0 = nicht gesetzt -> alter Rueckrechnungs-Weg (Connectors nutzen
            // ohnehin sampleWeight).
            float laneCountIn = 0f,
            // V442.5: endbezogene Farb-Goodness (s. RawBand-Feld m_EndGood01Start) — optional
            // am Ende wie endVol01*, nur die beiden Edge-Aufrufer setzen sie (BENANNT, V441.50).
            float endGood01Start = -1f, float endGood01End = -1f)
        {
            if (m_RawBands.Length >= MAX_INSTANCES)
                return false;
            // V427.10: Ruestung gegen fehlerhafte Fremddaten — gemoddete Lane-Prefabs (Traffic, RoadBuilder
            // etc.) koennen degenerierte Kurven liefern; NaN/Inf-Geometrie wuerde spaeter DrawCurve nativ
            // fuettern. Nicht-endliche Baender werden hier (gated Aggregate-Pfad, billig) aussortiert.
            if (!math.isfinite(curveLength)
                || math.any(!math.isfinite(curve.a)) || math.any(!math.isfinite(curve.b))
                || math.any(!math.isfinite(curve.c)) || math.any(!math.isfinite(curve.d)))
                return false;
            // V427.16: Konfluenz-Buendel summieren n Lanes -> Norm skaliert mit; sampleWeight traegt
            // fuer Node-Baender die Gruppengroesse (fuer Edge-Baender das Node-Glaettungs-Gewicht).
            // V441.18 (OPTION C): EINE Norm pro Kfz-Spur fuer beide Bandtypen (s. Konstante). Die
            // Spurzahl steckt je nach Typ woanders: Node-Baender tragen sie in sampleWeight
            // (Gruppengroesse der Beziehung), Edge-Baender in widthBasis (= n * LANE_NOMINAL_WIDTH,
            // s. Aufrufer im Edge-Pfad) — beides hier auf dieselbe Groesse zurueckgefuehrt.
            float laneCount = isNode
                ? math.max(1f, sampleWeight)
                : math.max(1f, laneCountIn > 0f ? laneCountIn : widthBasis / LANE_NOMINAL_WIDTH);
            // V441.23: laneCount geht ROH weiter — die Normierung passiert in BlendSpeedVolume.
            // V441.29 (ROLLEN-KLARSTELLUNG, damit die naechste Runde nicht darueber stolpert):
            // Die Doppelrolle von widthBasis (Breite UND Spurzahl-Traeger) BLEIBT bewusst, weil
            // sie fuer diesen Zweck korrekt ist: durationFwd ist die ROHE Summe ueber nFwd Lanes,
            // also ist nFwd der richtige Divisor fuer den Mittelwert je Spur. Entscheidend dabei:
            // LaneFlow.m_Duration ist bereits PRO LANE laengennormiert (Decomp
            // CarNavigationSystem.cs:2171/2183 teilt durch die Laenge DER LANE) — zwei Lanes
            // gleicher Dichte liefern denselben Wert, egal ob 50m oder 100m lang. Ein
            // laengengewichteter Divisor (die Delta-Span-Summe) waere hier also FALSCH und wuerde
            // die Last um 40-80% ueberschaetzen; er ist nur fuer die BREITE das richtige Mass.
            // [SELBSTKORREKTUR: genau diesen Fehler hatte ich in der V441.29-Analyse zunaechst
            // eingeplant — die Rechnung dreht das Vorzeichen des Fixes.]
            // Die GEZEICHNETE Breite kommt seit V441.29 nicht mehr von hier, sondern aus den
            // endbezogenen seamBasis-Werten (s. Iterate); widthBasis ist fuer sie nur noch
            // Fallback. Deshalb ist die Doppelrolle unschaedlich, obwohl sie fortbesteht.

            // V430.1 (H6-Disziplin): Blend + Options-Filter leben jetzt in EINER geteilten Quelle
            // (IsBandFilteredOut) — der Sankey-Treiber muss die Sichtbarkeit VOR dem Topologie-
            // Aufbau kennen (weggefilterte Beziehungen duerfen weder als Peel das Trunk-Profil
            // duennen noch als fehlender Trunk Gores verwaisen lassen). Werte werden durchgereicht,
            // die Entscheidung existiert genau einmal.
            if (IsBandFilteredOut(hasFlowData, duration, distance, laneCount,
                out float speedValue, out float volume01, out bool neutral, !isNode)) // V441.31: nur Edges in die Spurzahl-Statistik
                return false;

            // Farbwert je ColorMode (0=Speed, 1=Volumen[+Bucket], 2=Pollution, 3=Durchgangsverkehr V427.7)
            float goodness;
            if (m_Options.m_ColorMode == 0)
            {
                goodness = speedValue;
            }
            else if (m_Options.m_ColorMode == 2)
            {
                goodness = PollutionGoodness(pollutionPerMeter); // V442.6: geteilte Formel-Quelle (bit-identisch, V441.5-Herleitung dort)
            }
            else if (m_Options.m_ColorMode == 3)
            {
                goodness = throughGoodness;
            }
            else
            {
                // V441.5: der Bucket-Override entfiel — BlendSpeedVolume liefert volume01 jetzt
                // selbst zeitgewichtet/bucket-selektiert (EINE Quelle, formelidentisch).
                goodness = 1f - volume01;
            }

            // KEIN Kreuzungs-Trim mehr noetig (V427.6): Edge-Lane-Kurven enden bereits am Kreuzungsrand
            // (Lane-Geometrie folgt der zurueckgeschnittenen EdgeGeometry) — die natuerliche Luecke ersetzt D-3.
            m_RawBands.Add(new RawBand
            {
                m_Curve = curve,
                m_Length = math.max(1f, curveLength),
                m_Speed = speedValue,
                m_Goodness = goodness,
                m_Volume01 = volume01,
                m_WidthBasis = widthBasis,
                m_StartNode = curveStartNode,
                m_EndNode = curveEndNode,
                m_Style = style,
                m_GreenWave = greenWave,
                m_IsNode = isNode,
                m_IsNeutral = neutral, // V427.14: auch Null-Daten-Richtungen (frisch gebakte Lanes) sind neutral
                m_IsDominant = false, // wird in Pass 2.5 fuer die Top-2 jeder Kreuzung gesetzt
                m_SampleWeight = sampleWeight,
                m_RoundStart = roundStart, // V427.18 (P3)
                m_RoundEnd = roundEnd,
                m_FadeStart = fadeStart, // V427.20 (B2)
                m_FadeEnd = fadeEnd,
                m_SourceGoodness = sourceGoodness, // V427.22 (P2, H6)
                m_SeamBasisStart = seamBasisStart, // V427.31b
                m_SeamBasisEnd = seamBasisEnd,
                m_EndBasisStart = endBasisStart,   // V441.29b
                m_EndBasisEnd = endBasisEnd,
                m_EndVol01Start = endVol01Start,   // V441.43 (FINDING 4)
                m_EndVol01End = endVol01End,
                m_EndGood01Start = endGood01Start, // V442.5: endbezogene Farb-Goodness
                m_EndGood01End = endGood01End,
                m_WarpShiftStart = warpShiftStart, // V429.0
                m_WarpShiftEnd = warpShiftEnd,
                // V442.13 (RUECKBAU PHASE 2B): der Sankey-Default-Block (Peel/Mouth/Join/SlotMask/
                // Mate) ist mit den Feldern gefallen — s. RawBand-Kommentar.
                m_MouthSpdEnd = -1f, // V435.0/V442.6: der LOFT-Treiber patcht die Ziel-Arm-Farbe (Last-Index-Write)
                // V442.0 (MOUTH-LOFT): Defaults — nur der Loft-Treiber (EmitLoftBands) patcht
                // diese Felder per Last-Index-Write nach erfolgreichem TryAddBand.
                m_IsLoft = false,
                m_LoftSrcAnchor = float3.zero,
                m_LoftDstAnchor = float3.zero,
                m_LoftSrcTan = float3.zero,
                m_LoftDstTan = float3.zero,
                m_LoftSrcWidth = 0f,
                m_LoftDstWidth = 0f,
                m_LoftSrcSlot = float2.zero,
                m_LoftDstSlot = float2.zero,
            });
            return true;
        }

        // V430.1 (Sankey-Folgefehler-Fix): Options-Filter (HideEmpty/ProblemsOnly) als GETEILTE
        // Entscheidung — TryAddBand wendet sie an, der Sankey-Treiber fragt sie VOR dem Topologie-
        // Aufbau ab (identische Inputs -> deterministisch identisches Ergebnis, kein Drift moeglich).
        // V427.15 bleibt gewahrt: NEUTRAL-Kandidaten werden NICHT gefiltert — erst die Bruecken-
        // Interpolation (Pass 3) traegt ihre echten Werte, sonst rissen die V427.14-Luecken wieder auf.
        private bool IsBandFilteredOut(bool hasFlowData, float4 duration, float4 distance, float laneCount,
            out float speedValue, out float volume01, out bool neutral, bool diagLaneClass = false)
        {
            BlendSpeedVolume(hasFlowData, duration, distance, laneCount, out speedValue, out volume01, out neutral, diagLaneClass);
            if (m_Options.m_HideEmpty && !neutral && volume01 < EMPTY_THRESHOLD)
                return true;
            if (m_Options.m_ProblemsOnly && !neutral && speedValue > PROBLEM_THRESHOLD)
                return true;
            return false;
        }

        // V427.22 (P2, H6): aus TryAddBand extrahiert (identische Logik, keine Verhaltensaenderung) —
        // gemeinsam genutzt von TryAddBand SELBST und ComputeArmSourceGoodness(), damit die Speed/
        // Volumen-Blend-Formel an GENAU EINER Stelle lebt (Trace-H6-Empfehlung: Drift-Vermeidung).
        // V441.23: letzter Parameter ist jetzt die SPURZAHL, nicht mehr eine vorberechnete Norm.
        // Grund: die Norm-Anwendung war der Bug (Spurzahl ausserhalb der Wurzel = quadratisch,
        // s. VOLUME_CAPACITY_FALLBACK, ehemals VOLUME_FULL_PER_LANE — Historie-Block im System). Mit der Spurzahl als Eingang lebt die gesamte Normierung an
        // GENAU EINER Stelle (unten) und kann von keinem Aufrufer mehr falsch zusammengesetzt
        // werden — derselbe Drift-Schutz, den H6 fuer die Blend-Formel etabliert hat.
        // V441.31: diagLaneClass = "zaehle dieses Band in die Last-je-Spurzahl-Statistik". Nur der
        // EDGE-Pfad von TryAddBand setzt es. Grund: bei Connectors traegt laneCount die
        // Gruppengroesse einer Beziehung, nicht die Spurzahl einer Strasse — beides in dieselben
        // Klassen zu werfen macht die Zahl unbrauchbar, weil Klasse 1 dann von Kreuzungs-
        // Einzelbeziehungen dominiert wird (deren Last naturgemaess unter der eines ganzen Arms
        // liegt) und systematisch zu niedrig meldet. Genau die Frage, die die Statistik
        // beantworten soll ("sind die Spurzahl-Klassen untereinander vergleichbar?"), waere damit
        // durch die Erhebung selbst verfaelscht.
        private void BlendSpeedVolume(bool hasFlowData, float4 duration, float4 distance, float laneCount,
            out float speedValue, out float volume01, out bool neutral, bool diagLaneClass = false)
        {
            neutral = !hasFlowData;
            if (!hasFlowData)
            {
                // V427.11 Luecken-Fallback: Richtung hat KEINE LaneFlow-Daten (TrackTrafficFlow=false
                // gebacken o.ae.) -> neutrales Band statt Netz-Loch. Farbe setzt Pass 3
                // (NEUTRAL_DATA_COLOR). V441.5b (Flaechencheck, Kommentar-Korrektur): die alte
                // Behauptung "faellt bei ProblemsOnly/HideEmpty raus" war seit V427.15/V430.1
                // FALSCH — IsBandFilteredOut schuetzt Neutral-Baender per !neutral-Guard bewusst
                // vor beiden Filtern (Neutral verstecken = wieder unerklaerliche Netz-Loecher).
                // Die 0.5/0.07-Werte sind damit reine Platzhalter fuer nachgelagerte Formeln.
                speedValue = 0.5f;
                volume01 = 0.07f;
                return;
            }
            // NaN-Guard (N10): nur Buckets mit Daten (Einschwingphase, frische Strassen)
            bool4 hasData = duration > 1e-6f;
            float4 speed4 = math.select(float4.zero, math.saturate(distance / duration), hasData);

            // Tageszeit: 0/5 = gewichteter Blend (Jetzt/Custom-Slider), 1-4 = Einzelbucket
            bool dataUsable;
            float blended = 0.5f;
            // V441.5 (MENGEN-ZEITGEWICHTUNG, Menue-Audit Doppel-Fund): volume01 war IMMER das
            // UNGEWICHTETE 4-Bucket-Tagesmittel (csum*0.25) — der Tageszeit-Slider/"Jetzt" wirkte
            // im Verkehrsmenge-Modus weder auf Farbe noch Breite (nur Speed war zeitgewichtet;
            // das dokumentierte "Rush-Hour-Ansicht"-Versprechen lief im Hauptmodus ins Leere).
            // Jetzt: dasselbe Dreiecksfenster-/Bucket-Gewicht wie Speed — EINE Zeitlogik fuer
            // beide Groessen. Nebeneffekt (gewollt): leere Buckets druecken das Mittel nicht
            // mehr (alt: /4 fix — frische Strassen "wuchsen" ueber Spieltage kuenstlich an).
            // V441.29d [AUDIT-FUND F-B3]: Der folgende Absatz beschreibt die V441.23-Fassung MIT
            // pow-Kompression. Die ist seit V441.29 ERSETZT (log-Kennlinie, s. unten) — der Teil
            // ueber "Wahrnehmungs-Kompression am Ende" gilt nicht mehr. Was WEITER GILT und der
            // Grund ist, warum der Absatz stehen bleibt: die Wahl der GROESSE (duration statt
            // distance) und die Begruendung dafuer.
            // V441.23 (GROESSEN-KORREKTUR, s. Kapazitaets-Herleitung in FlowRiversSystem.cs):
            // Belastung = DICHTE,
            // nicht Durchsatz. duration (= Verweilzeit * maxDriveSpeed / Lane-Laenge, Decomp
            // CarNavigationSystem.cs:2183) waechst mit der Fahrzeugzahl UND mit der Verlangsamung;
            // distance (= gefahrene Strecke / Lane-Laenge) ist der Fluss und faellt im Stau
            // wieder gegen 0. Bei freier Fahrt sind beide identisch, deshalb bleibt die Optik
            // unbelasteter Strassen unveraendert. ROH gehalten: die Wahrnehmungs-Kompression
            // sitzt jetzt GANZ AM ENDE auf der fertig gemittelten, spur-normierten Groesse
            // (vorher wurde pro Bucket komprimiert und DANN gemittelt = Mittel der Wurzeln;
            // physikalisch richtig ist erst mitteln, dann komprimieren).
            float4 load4 = math.max(float4.zero, duration) * TIME_BUCKET_FACTOR;
            float volume = 0f;
            if (m_Options.m_TimeMode == 0 || m_Options.m_TimeMode == 5)
            {
                float4 activeWeights = math.select(float4.zero, m_TimeFactors, hasData);
                float weightSum = math.csum(activeWeights);
                dataUsable = weightSum >= 1e-6f;
                if (dataUsable)
                {
                    blended = math.dot(speed4, activeWeights) / weightSum;
                    volume = math.dot(load4, activeWeights) / weightSum; // V441.5 (Zeitgewicht), V441.23 (Groesse)
                }
            }
            else
            {
                int bucket = m_Options.m_TimeMode - 1;
                dataUsable = hasData[bucket];
                if (dataUsable)
                {
                    blended = speed4[bucket];
                    // V441.5: Bucket-Modi konsistent — volume01 folgt dem Bucket. Ersetzt die zwei
                    // formelidentischen colorVolume01-Overrides (TryAddBand + ComputeArmSource-
                    // Goodness) durch EINE Quelle; zusaetzlich folgt jetzt auch die BREITE dem
                    // Bucket (Rush-Hour-Ansicht komplett statt nur Farbe).
                    volume = load4[bucket];
                }
            }

            if (!dataUsable)
            {
                // V427.14 — DIE LUECKEN-WURZEL (Zessons-Testrunden 3-6): LaneFlow EXISTIERT, aber alle
                // (relevanten) Buckets sind 0. Das ist der Normalzustand JEDER frisch erzeugten oder
                // NEU GEBAKTEN Lane: Strassen-Upgrade, RoadBuilder-Config-Update, Traffic-Mod-Lane-
                // Connection (deren Kompat-System erzwingt Re-Bakes!) — die neuen Lane-Entities
                // starten bei 0 und brauchen Spieltage EMA-Aufbau. Frueher: return -> unsichtbares
                // Loch, unsichtbar korreliert mit "kuerzlich angefasst" = wirkte unerklaerlich.
                // Jetzt: neutrales "Daten laufen ein"-Band — Loecher sind BY CONSTRUCTION unmoeglich.
                neutral = true;
                speedValue = 0.5f;
                volume01 = 0.07f;
                return;
            }
            speedValue = blended;
            // V441.23 — DIE EINZIGE Stelle, an der aus einer physikalischen Last ein Farbwert wird.
            // Zwei getrennte Schritte, jeder mit eigener Bedeutung (vorher in einem Ausdruck
            // vermischt, was den quadratischen Spurzahl-Fehler ueberhaupt erst ermoeglicht hat):
            //   1. loadRel = Last je Spur relativ zur vollen Spur — LINEAR in der Spurzahl.
            //   2. Wahrnehmungs-Kurve darauf (Exponent < 1 hebt schwache Lasten an, s. Konstante).
            // saturate NACH pow: loadRel > 1 (ueberlastet) landet sauber auf 1, und pow sieht
            // nie ein negatives Argument (load4 ist bereits auf >= 0 geklemmt).
            // V441.29 (SKALEN-WURZELFIX, Zessons-Test 5 "die Verkehrsmenge ist KOMPLETT verzerrt"):
            // Die Last je Spur gegen die FESTE Kapazitaet, danach LOGARITHMISCH auf die Rampe.
            //
            // WARUM DAS ADAPTIVE MAXIMUM (V441.25 Option C) WEG MUSSTE — am Log bewiesen:
            // `NormEff=1651(Boden 100=Vanilla)` + `maxLast=1,0x`. Ein einzelner Punkt (Zessons' "B1",
            // eine verstopfte Landstrassen-Kreuzung) lag 16,5x ueber Vanillas Saettigung und hat
            // die Skala der GANZEN Stadt gestreckt: alle normalen Strassen landeten bei
            // 100/1651 = 0,06 -> pow(0,06; 0,75) = 0,13 -> flaechig gruen (`Rampe% = 0/0/2/20/76`,
            // also 0% rot UND 0% orange bei 213k Einwohnern). `maxLast=1,0x` ist die Selbst-
            // bestaetigung der Falle: die Norm IST das Maximum, also ist das Maximum immer 1,0.
            //
            // DIE TIEFERE URSACHE IST DIE KENNLINIEN-FORM, NICHT DIE KALIBRIERUNG. m_Duration ist
            // nach oben UNBEGRENZT (Decomp CarNavigationSystem.cs:2183: Verweilzeit * maxDriveSpeed
            // / Lane-Laenge; bei freier Fahrt = Fahrzeug-ANZAHL, im Stau = Anzahl * Verzoegerungs-
            // faktor). Zwischen typischer Strasse und Ausreisser liegt damit Faktor ~165. Eine
            // LINEARE Rampe kann das nicht abbilden — sie muss entweder oben klemmen (V441.22:
            // "alles knallrot") oder unten kollabieren (V441.28: alles gruen). Option C hat nur
            // zwischen diesen beiden Uebeln gewechselt, nicht das Problem geloest.
            // Eine Groesse, die ueber GROESSENORDNUNGEN streut, braucht eine LOGARITHMISCHE
            // Skala — genau wie Dezibel, Richterskala oder Blendenstufen. "Doppelt so belastet"
            // ist hier die sinnvolle Einheit, nicht "100 mehr".
            //
            // JENS' VORGABE ("jede Strasse hat sich selbst als Referenz, aber als Hybrid") ist
            // damit erfuellt, ohne globale Kopplung:
            //   SELBST-REFERENZ: Last PRO SPUR gegen eine FESTE, aus Vanilla abgeleitete
            //                    Kapazitaet (m_VolumeCapacity). Kein Stadt-Maximum, kein EMA,
            //                    kein Zoom-Einfluss — von keinem Ausreisser kaperbar.
            //   HYBRID/KONTEXT:  die log-Skala loest 6 Oktaven auf statt einer linearen Spanne.
            //                    Eine Grossstadt saettigt nicht mehr flaechig, weil OBERHALB der
            //                    Kapazitaet noch zwei Verdopplungen Auflaesung liegen — genau
            //                    der Grund, aus dem Option C ueberhaupt gebaut wurde, entfaellt.
            float loadPerLane = volume / math.max(1f, laneCount);
            float loadRel = loadPerLane / math.max(1e-3f, m_VolumeCapacity);
            // V441.25 (l): Roh-Last VOR der Kurve erheben — s. Feld-Kommentar. Gezaehlt wird
            // jeder Blend-Aufruf (auch Filter-/Arm-Scans); fuer Saettigungsquote und Maximum
            // ist das unschaedlich, beide Groessen sind gegen Mehrfachzaehlung robust.
            m_DiagLoadTotal++;
            int load100 = (int)math.min(2000000f, loadRel * 100f);
            if (load100 > m_DiagLoadMax100) m_DiagLoadMax100 = load100;
            m_DiagLoadRelSum += math.min(1000f, loadRel); // V441.29: Mittelwert (Deckel gegen Ausreisser-Dominanz)
            // V441.30: dieselbe Groesse nach Spurzahl-Klasse getrennt (s. Feld). laneCount ist hier
            // die ROHE Spurzahl der Richtung; -1 macht daraus den 0-basierten Index, clamp faengt
            // 1-spurig (Index 0) und alles ab 4 Spuren (Index 3) ab.
            if (diagLaneClass)
            {
                int laneCls = (int)math.clamp(laneCount - 1f, 0f, 3f);
                m_DiagLoadRelByLanes[laneCls] += math.min(1000f, loadRel);
                m_DiagLoadCountByLanes[laneCls]++;
            }
            // Affine Abbildung im log2-Raum zwischen zwei Ankern (Konstanten VOLUME_LOG2_*):
            //   loadRel = 1/16 der Kapazitaet -> 0     = praktisch leer, sattes Gruen
            //   loadRel = 1    (Kapazitaet)   -> 0,667 = "viel Verkehr" (Koralle)
            //   loadRel = 4x   der Kapazitaet -> 1     = ueberlastet, Karmin
            // Nachrechenprobe der drei Stuetzstellen: (-4+4)/6 = 0, (0+4)/6 = 0,667, (2+4)/6 = 1.
            // Und Zessons' Ausreisser B1 (16,5x): (4,04+4)/6 = 1,34 -> geklemmt auf 1 = satt rot.
            // max(1e-4) statt eines isfinite-Guards: log2(0) waere -Inf, und saturate(-Inf) ist
            // zwar korrekt 0, aber ein NaN aus 0/0 waere es NICHT — der Klemmwert schliesst
            // beide Faelle strukturell aus, statt sie nachtraeglich abzufangen.
            volume01 = math.saturate((math.log2(math.max(1e-4f, loadRel)) - VOLUME_LOG2_LO) * VOLUME_LOG2_INV_SPAN);
            // V441.29: "am Anschlag" wird am ERGEBNIS gemessen, nicht an einer zweiten Konstante.
            // Sonst haetten Kennlinie und Diagnose zwei Quellen fuer dieselbe Schwelle — genau die
            // Drift-Falle, an der diese Codebasis schon mehrfach Testrunden verloren hat.
            if (volume01 >= 1f) m_DiagLoadSaturated++;
        }

        // V427.22 (P2, H6): Quell-Arm-Goodness aus der ZULAUFENDEN Richtung eines Arms (ProcessNode-
        // Arm-Scan) — dieselbe Speed/Volumen-Blend-Logik wie TryAddBand (ueber BlendSpeedVolume), damit
        // die Connector-Startfarbe garantiert dieselbe Formel nutzt wie die Farbe, die der Hauptstrang
        // an diesem Arm tatsaechlich zeigt. -1f = kein verwertbarer Quell-Wert (Null-Daten/Einschwing-
        // phase ODER ColorMode ohne Arm-Aequivalent — Pollution/Durchgang existieren nicht pro Arm,
        // exakt wie im bestehenden Node-Zweig fuer diese Modi (Pass 3, "else if (ColorMode >= 2)"-
        // Fall, Node-Mittel statt Arm-Wert). hasFlowData wird
        // IMMER true uebergeben: eine Richtung ganz ohne LaneFlow-Komponente reduziert sich in
        // BlendSpeedVolume ueber "duration~0 -> dataUsable=false" auf EXAKT dieselben neutral-Werte
        // (0.5/0.07) wie der hasFlowData=false-Pfad — beide Pfade sind fuer den Arm-Scan aequivalent,
        // ein zusaetzliches "hat irgendeine Lane LaneFlow" Flag ist dafuer nicht noetig.
        // V441.18 (Option C): laneCount kommt jetzt vom Aufrufer (countIn/countOut des Arms) — die
        // Norm MUSS dieselbe sein, die das Band dieses Arms in TryAddBand nutzt, sonst zerfaellt
        // die §B9-Invariante (Formel-Identitaet Arm-Scan == Band-Blend) und die Muendungsfarbe
        // driftet gegen das andockende Bandende.
        // V442.6 (Zessons: "alle Darstellungsmodi fluessige Uebergaenge"): Modi-2/3-Goodness als
        // EINE Formel-Quelle — Edge-Band-Erhebung, TryAddBand-Farbzweig UND der ProcessNode-
        // Arm-Scan rechnen woertlich dieselbe Funktion (V435.9-Drift-Disziplin). Vorher hatten
        // die Muender fuer Modi 2/3 KEINEN Eigenwert (nodeMean) — der V441.1-dokumentierte
        // volle Edge-vs-Knotenmittel-Naht-Step; jetzt ist der Arm-Wert die Metrik der ARM-EDGE.
        private float PollutionGoodness(float pollutionPerMeter)
        {
            // V441.5 (ADAPTIVE POLLUTION-NORM): relativ zum EMA-Anzeige-Maximum des vorigen
            // Laufs; unkalibriert (erster Lauf im Modus) -> gruen.
            return m_PollutionNormIn > 1e-6f ? 1f - math.saturate(pollutionPerMeter / m_PollutionNormIn) : 1f;
        }

        private static float ThroughGoodnessOf(float2 edgeStats)
        {
            // V427.7-Konvention: ohne Sample-Daten (x < 0.5, auch Map-Miss = default) neutral-
            // gruen — keine Fahrzeuge heisst auch kein Durchgangsverkehr.
            return edgeStats.x >= 0.5f ? 1f - math.saturate(edgeStats.y / edgeStats.x) : 1f;
        }

        private float ComputeArmSourceGoodness(float4 duration, float4 distance, float laneCount)
        {
            if (m_Options.m_ColorMode >= 2)
                return -1f;
            BlendSpeedVolume(true, duration, distance, math.max(1f, laneCount), out float speedValue, out float volume01, out bool neutral); // V441.23: Spurzahl statt Norm
            if (neutral)
                return -1f;
            if (m_Options.m_ColorMode == 0)
                return speedValue;
            // ColorMode 1 (Default-Zweig wie TryAddBand's Goodness-Switch, "else"-Fall).
            // V441.5: der Bucket-Override entfiel — volume01 kommt aus BlendSpeedVolume bereits
            // zeitgewichtet/bucket-selektiert (EINE Quelle, W3-U3-Identitaet zu TryAddBand bleibt).
            return 1f - volume01;
        }
    }

}
