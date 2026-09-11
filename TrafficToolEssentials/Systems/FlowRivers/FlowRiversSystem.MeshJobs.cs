// V441.10 (PARTIAL-SPLIT, workspace/2026-07-23/Monolith_Review_Report.md §E): MESH-PFAD —
// RibbonBuildJob (Weld/EmitRibbon) + PulseBuildJob (EmitPulses/EmitPill).
// V442.7 (Zessons [7]): SnapshotFlowJob + alle Ghost-Pfade entfernt (Vergleich-Rueckbau).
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
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;                       // Color (nur als blittables Feld; Time.* NIE im Job)

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRiversSystem
{
    // ================= Jobs =================

    // V442.7 (Zessons [7]): SnapshotFlowJob (V427.4 Feature 4) entfernt (Vergleich-Rueckbau).

    // V428.0 (RIBBON Stufe 1): baut aus dem fertigen Aggregations-Cache das Band-Koerper-Mesh —
    // Triangle-Strip entlang jeder Edge-Band-Kurve, Breite/Farbe/Alpha PRO VERTEX. Damit werden
    // Taille (stetige Breitenfunktion statt Taper-Stufen) und Strom-Enden-Fade (echte Alpha-Rampe
    // statt Segment-Abstufung) zu Eigenschaften der Geometrie. V428.1 (Stufe 2): Connector-Fasern
    // ebenfalls im Mesh. V442.9 (Zessons [3]): auch GreenWave-Koerper liegen im Mesh —
    // das Gold (Herzschlag + Chase) ist eine reine Overlay-ANIMATIONS-Schicht darueber.
    // Sampling per zentraler Differenz fuer die Quer-Normale (kein MathUtils-Tangent-API-Risiko);
    // Winding egal (Sprites/Default cullt nicht). Y = Kurvenhoehe + RIBBON_LIFT (E4: Bruecken
    // natuerlicherweise korrekt; Tunnel sind schon im Aggregations-Pfad geskippt).
    // V438.0 (TERRAIN-FOLLOW): Y zusaetzlich per max() gegen das CPU-Heightmap-Sample geklammert
    // — Hermite-Connectors interpolieren die Hoehe nur zwischen den Muendern; steigt die Fahrbahn
    // direkt hinter dem Node (Zessons SS1 V437.2: Steigungs-Strasse), haengt die Sehne im Asphalt
    // und wird vom Strassen-Mesh geclippt. max() hebt NUR Unter-Gelaende-Vertices; Bruecken
    // (Kurve > Terrain) bleiben bit-identisch, Tunnel existieren hier nicht (s.o., E4). Muster
    // CarNavigationSystem: GetHeightData()-Feld + AddCPUHeightReader(handle) nach dem Schedule.
    // [ANNAHME, deklariert — V438.1-Pruefer-Fund]: ZWISCHEN zwei Samples ist der Strip weiterhin
    // eine Sehne; ein Terrain-Buckel MITTEN im 4-8m-Fenster koennte sie theoretisch durchstossen
    // (Terrain-Kruemmung ist, anders als Strassen-Kruemmung R~30m, nicht gedeckelt). Praktisch
    // entschaerft: Baender liegen ueber STRASSEN, deren Footprint das Terrain glattzieht —
    // Restrisiko klein, aber unbewiesen; falls Ingame-Clipping auftaucht, hier ansetzen.
    [BurstCompile]
    private struct RibbonBuildJob : IJob
    {
        [ReadOnly] public NativeList<FlowRiverInstance> m_Cache;
        // V442.7 (Zessons [7]): m_GhostCache/m_GhostActive entfernt (Vergleich-Rueckbau).
        public NativeList<float3> m_Verts;
        public NativeList<int> m_Indices;
        public NativeList<Color32> m_Colors;
        public bool m_Build;       // false = jenseits RIBBON_LOD_HEIGHT -> Puffer leeren (Strich-Fallback)
        public float m_ZoomScale;  // beim Rebuild GEBACKEN (F1; Kamera- + Zoom-Delta-Trigger halten frisch)
        public float m_FeatherScale; // V441.1: UNGECLAMPTE Distanz-Skala NUR fuer den AA-Saum (s. RIBBON_FEATHER)
        public float m_SampleStep; // Governor-Konsument (E7): Basis 4m, bei Last gestreckt
        public float m_SampleStepMax; // V428.2: nah 8m (Kuppen-Schutz), fern zoom-skaliert (Durchhang subpixel)
        public float m_SegMinLen; // V441.20: Mindest-Segmentlaenge (Welt-m) fuer die Kruemmungs-Boeden; <=0 = kein Deckel (Nahzoom)
        [ReadOnly] public TerrainHeightData m_TerrainHeightData; // V438.0: Terrain-Follow (Oberflaechen-Klammer)
        public NativeArray<float3> m_BoundsOut; // V440.2 (P3): AABB [min,max] fuer den Mesh-Upload
        // V441.21 (MESSEN STATT WAHRNEHMEN): Mesh-seitige Erhebungen — Slot-Belegung s. die
        // Stats-Zeile in OnUpdate. Reine Zaehlung, kein Verhaltenseingriff; JEDES Inkrement
        // liegt pro BAND, nie in der Vertex-Schleife (der heisse Pfad bleibt unberuehrt).
        public NativeArray<int> m_DiagOut;
        // V441.47 (PRODUCTION-SAFETY): Gate fuer den Naht-Nachbarblock-Scan (bis 26 Lookups je
        // Miss). Zaehler-Inkremente laufen weiter unbedingt; nur echte Rechenarbeit haengt hier.
        public bool m_DiagVerbose;
        // V441.93 [RAMPEN-FAHRT]: Palette-Wahl fuer die per-Querschnitt-Rampenauswertung
        // (GradientColor liest sie; Herleitung am Instanz-Feld m_GoodnessSE).
        public bool m_Colorblind;

        public void Execute()
        {
            m_Verts.Clear();
            m_Indices.Clear();
            m_Colors.Clear();
            // V441.21: Erhebungen VOR dem m_Build-Return nullen — sonst zeigt die Stats-Zeile
            // jenseits des Ribbon-Tiers stale Zahlen des letzten Baus (die Falle, in die ein
            // "nur bei Bedarf zuruecksetzen" hier zwangslaeufig liefe).
            for (int d = 0; d < m_DiagOut.Length; d++)
                m_DiagOut[d] = 0;
            if (!m_Build)
                return;
            // V428.0c: Vertex-Budget-Gate — Vor-Pass summiert die Laengen der berechtigten
            // Baender; reisst die Schaetzung (2 Verts/Sample + 2 Rand-Samples/Band) das Budget,
            // wird der Abtastschritt GLOBAL gestreckt (gleichmaessig groeber statt Loecher).
            // Deckel RIBBON_SAMPLE_STEP_MAX schuetzt die Kuppen-Sehne (s. Konstanten-Kommentar);
            // im (seltenen) Konfliktfall gewinnt der Kuppen-Schutz und das Budget wird leicht
            // ueberschritten — Loecher und Clipping sind beide verboten, Upload-Groesse nicht.
            float totalLen = 0f;     // Edge-Laengen (Basis-Schritt)
            float totalLenConn = 0f; // V431.0c: Connector-Laengen (feinerer Schritt, Faktor unten)
            // V437.0 (1): Krummungs-Mindestsegmente der Connectors als SUMME einpreisen — sie
            // sind step-UNABHAENGIG (Boeden), duerfen also nicht im step-linearen effLen stecken.
            // Summe statt per-Band-max(lenSegs, floorSegs) = bewusste Ueberschaetzung (weniger
            // estVerts-Unterlauf, Stretch loest exakt) — dieselbe sichere Richtung wie V434.3.
            float totalConnFloorSegs = 0f;
            // V441.3 (EDGE-Kruemmungs-Floor, Zessons-Test V441 "Bezier teils kantig" — Restbefund):
            // Der Kruemmungs-Boden galt NUR fuer Connectors; stark gebogene kurze EDGES
            // (Kreisverkehr-Segmente, Kurven-Stummel — der SS2-Ring!) bekamen len/step
            // Segmente = sichtbare Polygone. Gleicher 5-Grad-Boden, gleiches Einpreisungs-
            // Prinzip (Summe, Ueberschaetzung = sichere Richtung). Gate 2x SEG-Winkel:
            // gerade Edges (Regelfall) zahlen keinen Floor und kein estVerts-Wachstum.
            float totalEdgeFloorSegs = 0f;
            int eligible = 0;
            for (int b = 0; b < m_Cache.Length; b++)
            {
                FlowRiverInstance band = m_Cache[b];
                // V442.9: kein GreenWave-Skip mehr — GW-Koerper liegen im Mesh (s. Kopf).
                // V441.20: Boeden ueber CurvatureFloorSegs — DIESELBE Quelle wie die Emission
                // (inkl. Pixel-Deckel); eine getrennte Formel hier waere die Drift-Falle, die
                // den Budget-Stretch gegen eine Phantom-Zahl aufloesen liesse.
                if (band.m_IsConnector)
                {
                    totalLenConn += math.max(1f, band.m_Length);
                    // V442.15: Lofts bemessen ihren Floor an den gezeichneten KANTEN (s.
                    // EmitLoftRibbon) — der Vorpass MUSS dieselbe Formel einpreisen, sonst
                    // loest der Budget-Stretch gegen eine zu kleine Zahl auf (V437.0-
                    // Disziplin). Scheitert BuildLoftEdges (NaN-Wache), emittiert das Band
                    // auch nicht — Mittellinien-turn als harmlose Ueberschaetzung des Nichts.
                    float connTurn = band.m_IsLoft
                        && BuildLoftEdges(band, m_ZoomScale, out Bezier4x3 preL, out Bezier4x3 preR)
                        ? math.max(ConnectorTurnAngle(preL), ConnectorTurnAngle(preR))
                        : ConnectorTurnAngle(band.m_Curve);
                    totalConnFloorSegs += CurvatureFloorSegs(connTurn,
                        math.max(1f, band.m_Length), m_SegMinLen, 6);
                }
                else
                {
                    totalLen += math.max(1f, band.m_Length);
                    float edgeTurn = ConnectorTurnAngle(band.m_Curve); // V441.3
                    if (edgeTurn > CONNECTOR_SEG_MAX_ANGLE * 2f)
                        totalEdgeFloorSegs += CurvatureFloorSegs(edgeTurn,
                            math.max(1f, band.m_Length), m_SegMinLen, 2);
                }
                eligible++;
            }
            // V442.7: der V429.2b-Ghost-Sonderfall (eligible==0 mit Snapshot-Bestand) entfiel mit
            // dem Vergleich-Rueckbau; das Budget-Gate greift wie bisher nur bei Live-Bestand.
            float step = math.min(m_SampleStep, m_SampleStepMax); // V428.2: dynamischer Deckel
            if (eligible > 0)
            {
                // V431.0c: Connector-Laengen zaehlen mit ihrem ECHTEN (feineren) Schritt in die
                // Schaetzung — effLen ist linear in step, der Stretch bleibt damit exakt.
                float effLen = totalLen + totalLenConn / CONNECTOR_STEP_FACTOR;
                // V437.0 (1): step-unabhaengige Krummungs-Boeden ADDITIV in Schaetzung und
                // Budget-Aufloesung (Herleitung s. Vorpass-Kommentar oben).
                float estVerts = 4f * (effLen / step + totalConnFloorSegs + totalEdgeFloorSegs + 2f * eligible); // V440.0: 4 Verts/Querschnitt (Feathering); V441.3: +Edge-Floors
                if (estVerts > RIBBON_MAX_VERTS)
                {
                    float budgetForLen = RIBBON_MAX_VERTS * 0.25f - 2f * eligible - totalConnFloorSegs - totalEdgeFloorSegs; // V440.0: /4 statt /2; V441.3: +Edge-Floors
                    if (budgetForLen > 1f)
                    {
                        // V441.21 (verifiziert den V441.20-Fix im Feld): WOLLTE das Gate weiter
                        // strecken, als der Deckel erlaubt? Genau diese Klemme war die Ursache
                        // der 349040 Verts (145% Budget) im Runde-2-Log. wanted vs. m_SampleStepMax
                        // macht sie sichtbar, statt sie nur am Ergebnis zu erraten.
                        float wanted = math.max(step, effLen / budgetForLen);
                        if (wanted > m_SampleStepMax + 0.01f)
                            m_DiagOut[2] = 1; // Deckel hat die noetige Streckung abgeschnitten
                        m_DiagOut[3] = (int)(wanted * 100f);
                        step = math.min(wanted, m_SampleStepMax);
                    }
                    else
                        m_DiagOut[2] = 2; // Boeden allein reissen das Budget — Stretch strukturell wirkungslos
                }
                m_DiagOut[0] = (int)(estVerts * 0.001f);       // geschaetzte Verts (Tausend) VOR dem Stretch
                m_DiagOut[1] = (int)(step * 100f);             // final wirksamer Abtastschritt
                m_DiagOut[4] = (int)(totalConnFloorSegs + totalEdgeFloorSegs); // step-UNABHAENGIGER Anteil
                // Den Deckel schreibt der JOB mit (nicht der Main-Thread aus dem aktuellen
                // focusDist): nur so stammen Step und Deckel garantiert aus DEMSELBEN Lauf —
                // beim Zoomen liegen sonst zwei Frames dazwischen und die Zeile luege leise.
                m_DiagOut[11] = (int)(m_SampleStepMax * 100f);
            }
            // V429.0 (WELD-Registrierung): Seam-Enden je Edge-Band unter ihrem (gewarpten) Anker
            // sammeln — beide Naht-Partner landen unter demselben int3-Schluessel (Anker bitgleich),
            // die Gegenrichtung liegt auf IHREM Anker = eigener Schluessel (richtungsrein).
            NativeParallelHashMap<int3, float4x2> weld = new NativeParallelHashMap<int3, float4x2>(math.max(1, eligible * 2), Allocator.Temp); // V429.2b: eligible kann 0 sein (leerer Cache)
            for (int b = 0; b < m_Cache.Length; b++)
            {
                FlowRiverInstance band = m_Cache[b];
                if (band.m_IsConnector)
                    continue; // Seams existieren nur an Edge-Baendern (V442.9: GW-Edges welden mit)
                if (band.m_SeamBasisStart > 0.5f)
                    RegisterWeld(weld, band.m_Curve.a + band.m_WarpShiftStart,
                        math.normalizesafe((band.m_Curve.b - band.m_Curve.a).xz, float2.zero),
                        math.clamp(band.m_WidthStart * m_ZoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX),
                        band.m_ColorStart);
                if (band.m_SeamBasisEnd > 0.5f)
                    RegisterWeld(weld, band.m_Curve.d + band.m_WarpShiftEnd,
                        math.normalizesafe((band.m_Curve.d - band.m_Curve.c).xz, float2.zero),
                        math.clamp(band.m_WidthEnd * m_ZoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX),
                        band.m_ColorEnd);
            }
            // V442.7 (Zessons [7]): Ghost-Vorlauf (V429.1) entfernt (Vergleich-Rueckbau).
            // V431.0 (KERN-BERUHIGUNG, deterministische Zeichenordnung): Index-Reihenfolge =
            // Zeichenreihenfolge im Mesh -> drei Paesse statt einem: Edge-Koerper zuunterst,
            // dann Trunks, Branches zuoberst (duenn ueber breit — die Abgaenge bleiben lesbar,
            // statt zufaellig unter fremden Trunks zu verschwinden; V430.1-Testrunde "Gewusel").
            // 3x Cache-Iteration ist gegen die Emissionskosten vernachlaessigbar.
            // V438.3 (DOMINANZ-MALERORDNUNG, Zessons + Fable einig nach V438.1-Screenshots):
            // INNERHALB der Connector-Paesse zeichnet der schwerste Strom ZULETZT (= oben) —
            // seine Farbe laeuft ungebrochen durch die Kreuzung, leichte Stroeme tauchen an
            // Querungen sichtbar unter (U-Bahn-Plan-Grammatik: der Misch-Fleck verfaelscht
            // nicht mehr die Dominanz-Info; Phasen entscheiden ohnehin, ob sich dort je
            // Fahrzeuge real begegnen — der Fleck war informationsloses Artefakt). Vorher war
            // die Reihenfolge Arm-Zufall. EMA-geglaettete Volumina -> stabile Ordnung, kein
            // Flackern. Sort-Key: Volumen 16bit hoch, Cache-Index tief (deterministischer
            // Tiebreak). Pass 0 (Edges) bleibt unsortiert (keine flaechigen Querungen auf
            // gleicher Hoehe; Welds sind reihenfolge-unabhaengig).
            // V442.5 [SELBSTKORREKTUR — Zessons-Rueckfrage bestaetigt, V442.3-Umkehr REVERTIERT]:
            // V442.3 drehte die Ordnung auf "leichtester Strom oben" gegen das "Andock"-Bild
            // konvergierender Zufluesse. Die Analyse der VERDECKUNG war korrekt (Andock-Punkte
            // auf verschiedenen Laengspositionen = Enden liefen verdeckt weiter), die
            // SCHLUSSFOLGERUNG nicht: haesslich war allein das STUMPFE Ende (Boden-Bug, s.
            // EmitLoftRibbon-Taper) — mit spitzem Auslauf ist das Untertauchen unter den
            // Hauptstrom die RICHTIGE Fluss-Metapher (Nebenfluss taucht ein, die Oberflaeche
            // des Hauptstroms bleibt oben). Die Umkehr haette dagegen an jeder Querung duenne
            // Farbstriemen UEBER die Hauptstroeme gelegt und die Dominanz-Lesbarkeit
            // (V438.3-Grammatik, mit Zessons abgestimmt und in Testrunde 1 bewiesen) geopfert.
            // Es gilt also weiter V438.3: schwerster Strom zuletzt (= oben).
            // V442.13 (RUECKBAU PHASE 2B): Der fruehere Pass 2 (V432.0 "Joiner oben") ist mit dem
            // Sankey-Treiber beweisbar leer — m_PeelBranch/m_JoinBranch blieben seit V442.1 auf
            // ihren TryAddBand-Defaults (false), bandPass war konstant 1. Emissions-REIHENFOLGE
            // damit unveraendert: Edges zuerst, dann alle Connectors/Lofts im V438.3-Volumen-Key.
            for (int b = 0; b < m_Cache.Length; b++)
            {
                FlowRiverInstance band = m_Cache[b];
                if (band.m_IsConnector)
                    continue; // V442.9: GW-Edges emittieren mit (Gold ist Overlay-Schicht)
                EmitRibbon(band, step, weld);
            }
            NativeList<ulong> passOrder = new NativeList<ulong>(64, Allocator.Temp);
            for (int b = 0; b < m_Cache.Length; b++)
            {
                FlowRiverInstance band = m_Cache[b];
                if (!band.m_IsConnector)
                    continue; // V442.9: GW-Connectors/Lofts emittieren mit
                passOrder.Add(((ulong)(math.saturate(band.m_Volume01) * 65535f) << 32) | (uint)b); // V442.5: V438.3-Key wiederhergestellt (s. Block oben)
            }
            passOrder.Sort();
            for (int i = 0; i < passOrder.Length; i++)
                EmitRibbon(m_Cache[(int)(passOrder[i] & 0xFFFFFFFFul)], step, weld);
            passOrder.Dispose();
            weld.Dispose();
            // V440.2 (P3): AABB im Burst statt RecalculateBounds auf dem Main-Thread. Bei
            // leerem Puffer bleiben stale/Extremwerte — der Upload-Guard (HasContent braucht
            // >=3 Verts) konsumiert sie dann nie.
            // V441.13 (Schnittstellen-Audit S9): NaN-Probe per Summation — math.min/max koennen
            // NaN im Vergleichsargument schlucken, die Bounds blieben dann ENDLICH und das
            // V441.4-Upload-Gate (isfinite auf den Bounds) schlug bei NaN-Verts nie an. Addition
            // propagiert NaN/Inf IEEE-garantiert und ist von der min/max-Semantik unabhaengig;
            // Overflow unmoeglich (|Koordinate| < 2e4, 240k Verts -> |Summe| << float.MaxValue).
            float3 bbMin = new float3(float.MaxValue), bbMax = new float3(float.MinValue);
            float nanProbe = 0f;
            for (int i = 0; i < m_Verts.Length; i++)
            {
                bbMin = math.min(bbMin, m_Verts[i]);
                bbMax = math.max(bbMax, m_Verts[i]);
                nanProbe += math.csum(m_Verts[i]);
            }
            if (!math.isfinite(nanProbe))
                bbMin = new float3(float.NaN); // Upload-Gate schlaegt an -> Overlay-Fallback + Einmal-Warnung
            m_BoundsOut[0] = bbMin;
            m_BoundsOut[1] = bbMax;
            // V442.17 (Zessons Testrunde 6, [3] Budget-Systematik): REALE Vertex-Zahl DIESES
            // Laufs neben die Schaetzung (Slot 0) — Testrunde-6-Log zeigte EstVerts=133k neben
            // RibbonVerts~184k aus VERSCHIEDENEN Laeufen; ob der "bewusste Ueberschaetzer"
            // real einer ist, war damit nicht beurteilbar (Max-ohne-Grundgesamtheit-Klasse).
            // Erst wenn Est/Real im SELBEN Lauf nebeneinander stehen, darf jemand am
            // RIBBON_MAX_VERTS-Budget drehen.
            m_DiagOut[5] = m_Verts.Length;
        }

        // V429.0: Seam-Querschnitt akkumulieren (Tangenten-Summe fuer die Winkelhalbierende,
        // Breiten-/Farb-Summe + Zaehler). float4x2-Packung: c0=(tanX,tanZ,widthSum,count), c1=RGBA-Summe.
        private static void RegisterWeld(NativeParallelHashMap<int3, float4x2> weld, float3 pos, float2 tan, float width, Color color)
        {
            int3 key = (int3)math.round(pos * 4f); // 0.25m-Raster; Anker sind bitgleich -> gleiche Zelle
            float4x2 v = weld.TryGetValue(key, out float4x2 existing) ? existing : default;
            v.c0 += new float4(tan.x, tan.y, width, 1f);
            v.c1 += new float4(color.r, color.g, color.b, color.a);
            weld[key] = v;
        }

        // V429.0b: Weld-Zielwerte lesen — beide Partner lesen dieselben Summen -> identischer
        // Querschnitt (wasserdicht). Nur eigener Eintrag vorhanden (Partner ausserhalb des
        // Cull-Radius o.ae.) -> false, eigener Querschnitt bleibt (graceful, kein halber Weld).
        // V441.45 [DEEP-DIVE-FUND: die Naht-MISS-Zahl trennt zwei voellig verschiedene Ursachen
        // nicht]. Der Kommentar oben nennt beide — "Partner ausserhalb des Cull-Radius" (harmlos
        // und strukturell unvermeidbar: am Rand des sichtbaren Bereichs fehlt der Gegenpart
        // immer) und "Anker nicht bitgleich" (echter Fehler). Aus "MISS 12" laesst sich nicht
        // ablesen, welcher Fall vorliegt, und das ist genau die Diagnose-Klasse, die diese
        // Session mehrfach in die Irre gefuehrt hat.
        // ES GIBT EINEN DRITTEN, BISHER UNBENANNTEN FALL: der Schluessel ist ein 0.25m-RASTER
        // (RegisterWeld). Ein Raster hat ZELLGRENZEN — zwei Anker, die nur Bruchteile eines
        // Millimeters auseinanderliegen, fallen in verschiedene Zellen, sobald sie zufaellig auf
        // einer Grenze sitzen (round(15.496)=15 gegen round(15.504)=16). Der Kommentar bei
        // RegisterWeld setzt "Anker sind bitgleich" voraus; trifft das zu, ist das Raster reine
        // Redundanz und der Fall kann nicht eintreten. Trifft es NICHT zu, ist das Raster ein
        // Workaround mit eingebautem Restfehler — und der waere unsichtbar.
        // nearMiss beantwortet das deterministisch: liegt im 3x3x3-Nachbarblock ein
        // welddfaehiger Eintrag, war der Partner DA und nur die Zellzuordnung hat sie getrennt.
        // BEWUSST NUR GEZAEHLT, NICHT GENUTZT: ein Nachbar-Eintrag kann auch ein ECHTER anderer
        // Strom 0.25m weiter sein — ihn zu verschweissen waere schlimmer als der Miss. Erst wenn
        // die Zahl zeigt, dass es Rastergrenzen sind, lohnt der Umbau auf einen exakten Key.
        // Kosten: bis zu 26 Lookups, aber NUR im Miss-Fall (laut Log ~12 pro Rebuild).
        private static bool TryGetWeld(NativeParallelHashMap<int3, float4x2> weld, float3 pos, out float2 right, out float w, out Color c, out bool nearMiss, bool verbose)
        {
            right = float2.zero;
            w = 0f;
            c = default;
            nearMiss = false;
            int3 key = (int3)math.round(pos * 4f);
            // V441.47 (PRODUCTION-SAFETY): Der Nachbarblock-Scan ist reine Beleg-Arbeit fuer
            // unsere Rastergrenzen-Frage und kostet bis zu 26 Hashmap-Lookups je Miss. Er laeuft
            // deshalb NUR mit aktiviertem Debug-Logging. Der eigentliche Weld darunter ist davon
            // unberuehrt — die Optik ist in beiden Faellen bitgleich.
            // EIN Lookup fuer beide Zwecke — die erste Fassung suchte den Schluessel zweimal.
            bool hit = weld.TryGetValue(key, out float4x2 v) && v.c0.w >= 1.5f;
            if (!hit && verbose)
            {
                for (int dx = -1; dx <= 1 && !nearMiss; dx++)
                for (int dy = -1; dy <= 1 && !nearMiss; dy++)
                for (int dz = -1; dz <= 1 && !nearMiss; dz++)
                {
                    if ((dx | dy | dz) == 0)
                        continue;
                    if (weld.TryGetValue(key + new int3(dx, dy, dz), out float4x2 nv) && nv.c0.w >= 1.5f)
                        nearMiss = true;
                }
            }
            if (!hit)
                return false;
            float2 dir = math.normalizesafe(v.c0.xy, float2.zero);
            right = new float2(dir.y, -dir.x); // Winkelhalbierende (Miter) — an Ecken der Gelenk-Querschnitt
            float inv = 1f / v.c0.w;
            w = v.c0.z * inv;
            c = new Color(v.c1.x * inv, v.c1.y * inv, v.c1.z * inv, v.c1.w * inv);
            return true;
        }

        // V442.9 (Zessons [3], "GW auf den Stand der Zeit"): SkipForRibbon ENTFERNT — sein
        // letzter Inhalt war der GreenWave-Ausschluss (V428.1 Stufe 4: "Gold bleibt Overlay").
        // GW-Baender rendern jetzt wie alle anderen als Mesh-Koerper in Modus-Farbe; die
        // GOLD-Hervorhebung (Herzschlag-Linie + Chase-Pulse) liegt als reine ANIMATIONS-
        // Schicht im Overlay darueber (DrawFlowJob). Mit den V442.6-Ketten-Korridoren waeren
        // sonst ganze Strassenzuege in den Alt-Strich-Look gefallen (Zessons' Screenshots 4/5).

        // ================= V442.0 (MOUTH-LOFT): Emission eines Loft-Kreuzungsbandes ==============
        // Das Band ist die Flaeche zwischen ZWEI eigenstaendigen Kanten-Kurven (FitCurve
        // Slot-Punkt -> Slot-Punkt, dieselbe Funktion, mit der CS2 seine Node-Lanes baut,
        // V441.24-Beleg). Die Slot-Punkte entstehen HIER zur Renderzeit aus den gezeichneten
        // Mundbreiten (zoomrichtig, DRAW_WIDTH-Klemme auf der MUNDBREITE, nie auf dem
        // Einzelband — Buendigkeit der Partition bleibt bei jedem Zoom exakt; Architektur
        // workspace/2026-08-10/V442_0_Mouth_Loft_Architektur.md §2.2/§2.3).
        // BEWUSST NICHT hier: Warp/Weld (Edge-Mechanik), Peel/Join/Naht-Apparat (existiert
        // im Loft-Modell nicht), Meter-Zonen (alle Verlaeufe laufen ueber t).
        private void EmitLoftRibbon(in FlowRiverInstance band, float step)
        {
            float len = math.max(1f, band.m_Length);
            step *= CONNECTOR_STEP_FACTOR; // Kreuzungsinneres: feinere Abtastung (Vorpass rechnet mit)
            // V442.1 (B1/B2): Kanten aus der GETEILTEN Formel-Quelle BuildLoftEdges (Haupt-.cs) —
            // Mundbreiten-Klemm-Kette (Edge-bitgleiche Welt-Breite aus Pass 3 via Mouth-/Exit-Map)
            // und NaN-Wache leben dort. Der PulseBuildJob liest dieselbe Funktion — Boote und
            // Bandkoerper sehen dieselbe Renderzeit-Geometrie (Testrunde-1-Befund B1: Boote
            // fuhren auf der Bauzeit-Mittellinie NEBEN dem Band).
            if (!BuildLoftEdges(band, m_ZoomScale, out Bezier4x3 edgeL, out Bezier4x3 edgeR))
                return;
            m_DiagOut[59]++; // V442.0: Grundgesamtheit der Loft-Baender (Fold-Quote braucht ein x/y)
            // V442.15 (Zessons Testrunde 5, [1] "duenne Kreuzungsbaender kantig"): Der Kruemmungs-
            // Floor bemass sich an der BAUZEIT-Mittellinie (band.m_Curve, Welt-Slot-Offsets) —
            // GEZEICHNET werden aber die Renderzeit-KANTEN. Die drehen bei zoomskalierten
            // Muendern und freien Loft-Formen mehr als die Mittellinie; ein kurzer enger
            // Abbieger blieb auf hardMin 6 haengen (= 15 Grad/Facette bei 90-Grad-Boegen).
            // Jetzt bemisst der Floor die staerker gedrehte der beiden ECHTEN Kanten — dieselbe
            // "gezeichneten Zustand messen"-Disziplin wie bei den Diagnosen; der Budget-Vorpass
            // rechnet mit derselben Formel (Einpreisungs-Disziplin V437.0).
            float turn = math.max(ConnectorTurnAngle(edgeL), ConnectorTurnAngle(edgeR));
            int segs = math.clamp((int)math.ceil(len / step), CurvatureFloorSegs(turn, len, m_SegMinLen, 6), 256);
            // V442.15: Facetten-Erhebung auch fuer Lofts (Slots 20-22/26, bitgleiche Formel wie
            // der Edge-Kern) — die Grad/Seg-Kennzahl war fuer Lofts BLIND und meldete "max 5
            // Grad", waehrend die Screenshots Loft-Facetten zeigten (Diagnose-am-Bild-vorbei-
            // Klasse). Ab jetzt speist jedes gezeichnete Band die Kennzahl.
            {
                int degSeg100 = (int)(math.degrees(turn) / math.max(1, segs) * 100f);
                if (degSeg100 > m_DiagOut[20]) m_DiagOut[20] = degSeg100;
                m_DiagOut[21] += degSeg100;
                m_DiagOut[22]++;
                if (degSeg100 > 1000) m_DiagOut[26]++;
            }
            // Naht-Feather-Regel (Z5): Innen-Kanten (Slot grenzt am Mund an einen Nachbar-Slot)
            // tragen dort KEINEN Alpha-Saum — die Teilbaender schliessen pixelbuendig und wirken
            // als EIN Band; der Saum blendet ueber die ersten/letzten 15% der BANDLAENGE ein
            // (t-Raum, keine Meter — enge Kreuzungen skalieren mit). Aussen-Kanten (Mund-Rand)
            // tragen vollen Saum, buendig zur Edge-Band-Optik.
            bool srcInnerL = band.m_LoftSrcSlot.x > 0.001f;
            bool srcInnerR = band.m_LoftSrcSlot.y < 0.999f;
            bool dstInnerL = band.m_LoftDstSlot.x > 0.001f;
            bool dstInnerR = band.m_LoftDstSlot.y < 0.999f;
            const float FEATHER_T = 0.15f;
            float featherWorld = RIBBON_FEATHER * m_FeatherScale;
            Color colS = band.m_ColorStart;
            Color colE = band.m_ColorEnd;
            int baseVert = m_Verts.Length;
            int foldHits = 0;
            for (int i = 0; i <= segs; i++)
            {
                float t = (float)i / segs;
                float3 pL = MathUtils.Position(edgeL, t);
                float3 pR = MathUtils.Position(edgeR, t);
                float3 p = (pL + pR) * 0.5f;
                float2 lat = (pR - pL).xz;
                float wLat = math.length(lat);
                // Fold-Diagnose (Architektur-Doc §5): Querschnitt kippt, wenn (pR-pL) entgegen
                // der Rechts-Richtung der Laufrichtung zeigt (Innenkante ueberholt die aeussere
                // bei extrem engen Radien). NUR messen — ein vorbeugender Deckel waere genau die
                // Mechanik-Klasse, die dieser Layer abschafft. Klemme unten haelt das Mesh zeichenbar.
                float2 dirMid = math.normalizesafe(
                    CurveDerivative(edgeL, t).xz + CurveDerivative(edgeR, t).xz, float2.zero);
                // Rechts von dir=(x,y) ist (dir.y,-dir.x) (Konvention wie EmitRibbon-right);
                // lat MUSS in +right zeigen — dot < 0 heisst: der Querschnitt ist gekippt.
                if (wLat > 1e-4f && math.dot(lat, new float2(dirMid.y, -dirMid.x)) < 0f)
                    foldHits++;
                float2 rightDir = wLat > 1e-4f ? lat / wLat : new float2(dirMid.y, -dirMid.x);
                // V442.3 (Zessons-Befund Testrunde 2, zweite Ursache des "Andockens"): Der
                // Sichtbarkeits-Boden war UNIFORM ueber t — ein boden-dominierter Winzling
                // (echte Slot-Spanne < Boden) konnte dadurch NIE spitz ein-/austauchen, er
                // endete stumpf mit konstanter Mindestbreite an der Mundlinie. Jetzt blendet
                // der Boden an beiden Band-Enden im t-Raum aus (keine Meter-Konstante — enge
                // Kreuzungen skalieren mit): das Ende laeuft auf die ECHTE Slot-Spanne zu, die
                // fuer Winzlinge sub-pixel-klein ist -> "bis auf den letzten Pixel" spitz,
                // exakt die vom Ausschaelen gelobte Optik. Baender oberhalb des Bodens sind
                // BIT-IDENTISCH (max() waehlt dort immer wLat). Der Boden traegt weiterhin
                // die Sichtbarkeit der Bandmitte.
                const float FLOOR_TAPER_T = 0.25f;
                float floorTaper = math.smoothstep(0f, FLOOR_TAPER_T, t) * (1f - math.smoothstep(1f - FLOOR_TAPER_T, 1f, t));
                float half = math.max(wLat, DRAW_WIDTH_MIN * 0.35f * floorTaper) * 0.5f; // Sichtbarkeits-Boden wie EmitRibbon, an den Enden ausgeblendet
                float tColor = math.smoothstep(0f, 1f, t); // Connector-Konvention (V436.0)
                Color c = band.m_GoodnessSE.x >= 0f
                    ? AggregateFlowJob.GradientColor(math.lerp(band.m_GoodnessSE.x, band.m_GoodnessSE.y, tColor), m_Colorblind)
                    : Color.Lerp(colS, colE, tColor);
                Color32 c32 = new Color32(
                    (byte)(math.saturate(SrgbToLinear(c.r)) * 255f + 0.5f),
                    (byte)(math.saturate(SrgbToLinear(c.g)) * 255f + 0.5f),
                    (byte)(math.saturate(SrgbToLinear(c.b)) * 255f + 0.5f),
                    (byte)(math.saturate(c.a) * 255f + 0.5f));
                float y = math.max(p.y, TerrainUtils.SampleHeight(ref m_TerrainHeightData, p)) + RIBBON_LIFT;
                float feather = math.min(featherWorld, half * RIBBON_FEATHER_MAX_FRAC);
                float mulL = (srcInnerL ? math.smoothstep(0f, FEATHER_T, t) : 1f)
                           * (dstInnerL ? 1f - math.smoothstep(1f - FEATHER_T, 1f, t) : 1f);
                float mulR = (srcInnerR ? math.smoothstep(0f, FEATHER_T, t) : 1f)
                           * (dstInnerR ? 1f - math.smoothstep(1f - FEATHER_T, 1f, t) : 1f);
                float featherL = feather * mulL;
                float featherR = feather * mulR;
                Color32 cEdge = new Color32(c32.r, c32.g, c32.b, 0);
                // Vertex-/Index-Muster identisch zu EmitRibbon (4 Verts, 3 Quer-Streifen):
                // [R aussen (A=0), R innen, L innen, L aussen (A=0)] — R = +rightDir.
                m_Verts.Add(new float3(p.x + rightDir.x * half, y, p.z + rightDir.y * half));
                m_Verts.Add(new float3(p.x + rightDir.x * (half - featherR), y, p.z + rightDir.y * (half - featherR)));
                m_Verts.Add(new float3(p.x - rightDir.x * (half - featherL), y, p.z - rightDir.y * (half - featherL)));
                m_Verts.Add(new float3(p.x - rightDir.x * half, y, p.z - rightDir.y * half));
                m_Colors.Add(cEdge);
                m_Colors.Add(c32);
                m_Colors.Add(c32);
                m_Colors.Add(cEdge);
                if (i > 0)
                {
                    int v = baseVert + i * 4;
                    for (int q = 0; q < 3; q++)
                    {
                        m_Indices.Add(v - 4 + q); m_Indices.Add(v - 3 + q); m_Indices.Add(v + q);
                        m_Indices.Add(v - 3 + q); m_Indices.Add(v + q + 1); m_Indices.Add(v + q);
                    }
                }
            }
            // V442.20 [Diagnose-Ehrlichkeit — Befund des Vermaechtnis-Experiments, von beiden
            // Opus-Probanden unabhaengig gefunden]: Slot 58 zaehlt STUETZSTELLEN, Slot 59 zaehlt
            // BAENDER — zusammen ergaben sie NIE ein deutbares x/y (der alte Log-Kommentar
            // behauptete es). Aus "Fold=5 / Loft=3369" war nicht ablesbar, ob EIN Band ueber 5
            // Querschnitte faltet (lokalisierte Geometrie-Klasse) oder 5 Baender je einmal
            // (Grenzfall-Rauschen) — verschiedene Ursachen, verschiedene Konsequenzen.
            // Jetzt: Slot 56 = Querschnitte GESAMT (echter Nenner), Slot 57 = betroffene BAENDER.
            m_DiagOut[56] += segs + 1;         // Grundgesamtheit: jedes Sample dieses Bandes
            if (foldHits > 0)
            {
                m_DiagOut[58] += foldHits;     // V442.0: gekippte Querschnitte (Soll 0; sonst Innenkanten-Fall §6.2)
                m_DiagOut[57]++;               // V442.20: ... und wie viele BAENDER betroffen sind
            }
        }

        private void EmitRibbon(in FlowRiverInstance band, float step, NativeParallelHashMap<int3, float4x2> weld)
        {
            // V442.0 (MOUTH-LOFT): Loft-Baender haben einen eigenen, kleinen Emissionspfad —
            // der gesamte Peel/Join/Naht/Profil-Apparat dieser Methode ist fuer sie gegenstandslos.
            if (band.m_IsLoft)
            {
                EmitLoftRibbon(band, step);
                return;
            }
            float len = math.max(1f, band.m_Length);
            // ============ V442.13 (RUECKBAU PHASE 2B): NUR NOCH DER EDGE-KERN ============
            // Der komplette Sankey-Spiegel-Apparat (Connector-Step/Gore-/Faecher-/Kehlen-
            // Zonen, Peel-/Join-Profil, Naht-Vererbung, Morphs, Exit-Flucht, trans-Deckkraft,
            // Breiten-Asymmetrie, Host-Saum) ist ENTFERNT: seit dem V442.1-Treiber-Rueckbau
            // erreichen NUR noch EDGE-Baender diese Methode (Loft-Baender nehmen den
            // EmitLoftRibbon-Fruehausstieg oben; die TryAddBand-Kartierung belegt, dass kein
            // Band mehr Peel-/Join-/Mate-/Collector-Daten traegt — alle Gates waren konstant
            // false). Was bleibt, ist bit-identisch der bisherige Edge-Pfad: kruemmungs-
            // adaptive Segmente, Warp+Weld an 2-Arm-Naehten, linearer Breitenverlauf,
            // Rampen-Farbfahrt, Sackgassen-Fade, Terrain-Follow, Kanten-Feathering.
            // V441.3 (EDGE-Kruemmungs-Floor): gebogene Edges bekommen den 5-Grad-Boden
            // (SS2-Ring-Kantigkeit); Gate 2x SEG-Winkel — gerade Edges bleiben bei minSegs=2.
            // V441.20: Boeden ueber CurvatureFloorSegs (Pixel-Deckel, Vorpass-identisch);
            // Deckel 256 = V434.3-Sanity-Wache gegen pathologische Laengen.
            float turn = ConnectorTurnAngle(band.m_Curve);
            int minSegs = turn > CONNECTOR_SEG_MAX_ANGLE * 2f ? CurvatureFloorSegs(turn, len, m_SegMinLen, 2) : 2;
            int segs = math.clamp((int)math.ceil(len / step), minSegs, 256);
            float featherWorld = RIBBON_FEATHER * m_FeatherScale; // Saum: job-, nicht bandabhaengig
            float wS = math.clamp(band.m_WidthStart * m_ZoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
            float wE = math.clamp(band.m_WidthEnd * m_ZoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
            // V441.21/V441.30 (MESSEN STATT WAHRNEHMEN) — die EDGE-Erhebungen bleiben:
            // Facetten-Grad je Segment (a), Saum-Anteil (b), gezeichnete Breite (c) und die
            // Breiten-Clamps. (V442.13: alle Sankey-Erhebungen — Morph-Quoten, Kehlen-/
            // Kanten-Amplituden, JoinFill/Swing, Verjuengung, Boot-Gleichmaessigkeit — sind
            // mit ihren Mechanismen gefallen.)
            {
                int degSeg100 = (int)(math.degrees(turn) / math.max(1, segs) * 100f);
                if (degSeg100 > m_DiagOut[20]) m_DiagOut[20] = degSeg100;
                m_DiagOut[21] += degSeg100;
                m_DiagOut[22]++;
                if (degSeg100 > 1000) m_DiagOut[26]++;
                float halfDiag = math.max(DRAW_WIDTH_MIN * 0.35f, wS) * 0.5f;
                int saumPct = (int)(math.min(featherWorld, halfDiag * RIBBON_FEATHER_MAX_FRAC) / math.max(0.01f, halfDiag) * 100f);
                if (saumPct > m_DiagOut[23]) m_DiagOut[23] = saumPct;
                int w100 = (int)(wS * 100f);
                m_DiagOut[24] += w100;
                if (m_DiagOut[25] == 0 || w100 < m_DiagOut[25]) m_DiagOut[25] = w100;
                if (band.m_WidthStart * m_ZoomScale < DRAW_WIDTH_MIN) m_DiagOut[7]++;
                else if (band.m_WidthStart * m_ZoomScale > DRAW_WIDTH_MAX) m_DiagOut[8]++;
            }
            float warpLen = math.min(RIBBON_WARP_LEN, len * 0.4f); // V429.0
            // V441.22 (PERF): zero-Shift ist der Regelfall und liefert exakt +0 — das Gate
            // ueberspringt einen No-op; jedes Band MIT Shift durchlaeuft denselben Code.
            bool hasWarp = math.any(band.m_WarpShiftStart != 0f) || math.any(band.m_WarpShiftEnd != 0f);
            // V429.0b (Politur): Weld-Zielwerte VOR der Schleife aufloesen — Breite und Farbe
            // laufen als GANZBAND-Gradient in den gemeinsamen Naht-Wert (statt komprimierter
            // Rampe im letzten Segment); beide Partner rampen von/zu DEMSELBEN Wert = stetig.
            // Vorab-Deklaration wegen Definite-Assignment (out in &&-Kurzschluss).
            // V441.87 [REICHWEITE, am Code bewiesen]: weldS/weldE koennen NUR an EDGE-Baendern
            // an 2-Arm-Stoessen true werden (TryGetWeld verlangt zwei Registrierungen; die
            // Kreuzungs-Naht Edge<->Loft laeuft ueber die bitgleichen Mouth-/Exit-Map-Quellen).
            float2 rightWs = float2.zero, rightWe = float2.zero;
            float wWs = 0f, wWe = 0f;
            Color cWs = default, cWe = default;
            // V441.45: nearMiss VOR dem &&-Kurzschluss deklariert — greift der Kurzschluss, wird
            // TryGetWeld nie gerufen und der Wert bleibt korrekt false.
            bool nearMissS = false, nearMissE = false;
            bool weldS = band.m_SeamBasisStart > 0.5f
                && TryGetWeld(weld, band.m_Curve.a + band.m_WarpShiftStart, out rightWs, out wWs, out cWs, out nearMissS, m_DiagVerbose);
            bool weldE = band.m_SeamBasisEnd > 0.5f
                && TryGetWeld(weld, band.m_Curve.d + band.m_WarpShiftEnd, out rightWe, out wWe, out cWe, out nearMissE, m_DiagVerbose);
            // V441.21 (3) NAHT-QUOTE + V441.45 Miss-Ursache (nearMiss = Rastergrenze,
            // sonst harmloser Cull-Rand-Fall).
            if (band.m_SeamBasisStart > 0.5f) { m_DiagOut[9]++; if (weldS) m_DiagOut[10]++; else if (nearMissS) m_DiagOut[27]++; }
            if (band.m_SeamBasisEnd > 0.5f) { m_DiagOut[9]++; if (weldE) m_DiagOut[10]++; else if (nearMissE) m_DiagOut[27]++; }
            Color colS = band.m_ColorStart, colE = band.m_ColorEnd;
            if (weldS) { wS = wWs; colS = cWs; }
            if (weldE) { wE = wWe; colE = cWe; }
            int baseVert = m_Verts.Length;
            for (int i = 0; i <= segs; i++)
            {
                float t = (float)i / segs;
                float s = t * len;        // Meter ab Bandanfang
                float e = (1f - t) * len; // Meter bis Bandende
                float3 p = MathUtils.Position(band.m_Curve, t);
                // V429.0 WARP: Naht-Schub end-lokal einblenden — die Kurve bleibt strassentreu
                // (kein Kontrollpunkt-Scheren), das Ende landet EXAKT auf dem gemeinsamen Anker;
                // an Ecken wird die Warp-Zone von selbst zum Bogen. zero-Shift = no-op.
                if (hasWarp) // V441.22: zero-Shift ist der Regelfall und liefert exakt +0 (s.o.)
                    p += band.m_WarpShiftStart * (1f - math.smoothstep(0f, 1f, math.min(1f, s / warpLen)))
                       + band.m_WarpShiftEnd * (1f - math.smoothstep(0f, 1f, math.min(1f, e / warpLen)));
                // Quer-Normale aus der EXAKTEN Ableitung (V440.1; bewusst unwarped — den
                // End-Querschnitt richtet der WELD, die Innenzone ist unkritisch).
                float2 dir = math.normalizesafe(CurveDerivative(band.m_Curve, t).xz, new float2(0f, 1f));
                float2 right = new float2(dir.y, -dir.x);
                // V442.13: linearer Breitenverlauf — der Edge-else-Zweig des frueheren
                // Profil-Blocks, jetzt der einzige Pfad (bit-identisch fuer Edges).
                float w = math.lerp(wS, wE, t);
                // Farbe: Edges lerpen LINEAR (der Connector-smoothstep entfiel mit den Lofts).
                // V441.93 [RAMPEN-FAHRT]: der Verlauf faehrt die kalibrierte 9-Stopp-Rampe
                // (goodness lerpen, DANN einfaerben); ENDWERTE bitgleich (GradientColor(gS)
                // == colS) -> Weld-Endwert-Garantien unberuehrt. V441.94: Seam-goodness wird
                // zur BAUZEIT angeglichen (seamG-Nachlauf); Misch-Naehte kommen als Sentinel
                // an und fallen hier natuerlich in den Farb-Weld-Pfad.
                Color c = band.m_GoodnessSE.x >= 0f
                    ? AggregateFlowJob.GradientColor(math.lerp(band.m_GoodnessSE.x, band.m_GoodnessSE.y, t), m_Colorblind)
                    : Color.Lerp(colS, colE, t); // V429.0b: rampen in die Weld-Zielfarben
                // ECHTE Fade-Rampe an Strom-Enden. V428.0b: min() statt Produkt (kurze
                // Doppel-Sackgassen-Stummel); V440.0: smoothstep statt saturate (C1).
                float fadeMul = 1f;
                if (band.m_FadeStart && s < RIBBON_FADE_LEN)
                    fadeMul = math.lerp(0.1f, 1f, math.smoothstep(0f, 1f, s / RIBBON_FADE_LEN));
                if (band.m_FadeEnd && e < RIBBON_FADE_LEN)
                    fadeMul = math.min(fadeMul, math.lerp(0.1f, 1f, math.smoothstep(0f, 1f, e / RIBBON_FADE_LEN)));
                c.a *= fadeMul;
                // V429.0b WELD: am End-Querschnitt richtet die WINKELHALBIERENDE die Normale
                // aus, damit beide Partner-Vertexpaare exakt aufeinanderliegen (wasserdicht).
                if (i == 0 && weldS)
                    right = rightWs;
                else if (i == segs && weldE)
                    right = rightWe;
                float half = math.max(DRAW_WIDTH_MIN * 0.35f, w) * 0.5f;
                // V441.69/70 [NADEL-DISKRIMINATOR]: gezeichnete End-/Startbreiten-Relation als
                // Minimum (100 = endet so breit wie es beginnt). V442.13: nur noch die
                // Edge-Rolle (Slot 33) — die Sankey-Rollen 34-37 sind mit ihren Baendern weg.
                if (i == segs)
                {
                    float wStartDrawn = math.clamp(band.m_WidthStart * m_ZoomScale,
                        DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
                    int r100 = (int)math.min(1000f, w / math.max(0.01f, wStartDrawn) * 100f);
                    if (m_DiagOut[33] == 0 || r100 < m_DiagOut[33])
                        m_DiagOut[33] = r100;
                }
                // Manuelle Color32-Wandlung (Burst-sicher). V441.15: RGB sRGB->Linear
                // (SrgbToLinear) — die Engine rendert linear; Alpha bleibt unkonvertiert.
                Color32 c32 = new Color32(
                    (byte)(math.saturate(SrgbToLinear(c.r)) * 255f + 0.5f),
                    (byte)(math.saturate(SrgbToLinear(c.g)) * 255f + 0.5f),
                    (byte)(math.saturate(SrgbToLinear(c.b)) * 255f + 0.5f),
                    (byte)(math.saturate(c.a) * 255f + 0.5f));
                // V438.0 (TERRAIN-FOLLOW): nie unter die Oberflaeche — max() hebt nur
                // Unter-Gelaende-Vertices, Bruecken bleiben exakt.
                float y = math.max(p.y, TerrainUtils.SampleHeight(ref m_TerrainHeightData, p)) + RIBBON_LIFT;
                // V440.0 (KANTEN-FEATHERING): 4 Vertices pro Querschnitt — Aussenkanten Alpha 0,
                // Kern voll; RIBBON_FEATHER x FeatherScale, Deckel RIBBON_FEATHER_MAX_FRAC
                // (V441.16: 0.25 — >=50% opaker Kern auch auf den duennsten Baendern).
                // V442.13: symmetrisch (die Profil-Asymmetrie und der Host-Saum fielen mit
                // dem Sankey-Apparat; fuer Edges war beides schon immer bit-identisch neutral).
                float feather = math.min(featherWorld, half * RIBBON_FEATHER_MAX_FRAC);
                float inner = half - feather;
                Color32 cEdge = new Color32(c32.r, c32.g, c32.b, 0);
                m_Verts.Add(new float3(p.x + right.x * half, y, p.z + right.y * half));
                m_Verts.Add(new float3(p.x + right.x * inner, y, p.z + right.y * inner));
                m_Verts.Add(new float3(p.x - right.x * inner, y, p.z - right.y * inner));
                m_Verts.Add(new float3(p.x - right.x * half, y, p.z - right.y * half));
                m_Colors.Add(cEdge);
                m_Colors.Add(c32);
                m_Colors.Add(c32);
                m_Colors.Add(cEdge);
                if (i > 0)
                {
                    int v = baseVert + i * 4;
                    for (int q = 0; q < 3; q++) // 3 Quer-Streifen: Saum R, Kern, Saum L
                    {
                        m_Indices.Add(v - 4 + q); m_Indices.Add(v - 3 + q); m_Indices.Add(v + q);
                        m_Indices.Add(v - 3 + q); m_Indices.Add(v + q + 1); m_Indices.Add(v + q);
                    }
                }
            }
        }
    }

    // V429.1 (BOOTE INS MESH): baut die Kometen als Mesh-Pillen — JEDEN Frame (Animation!),
    // Upload mit 1-Frame-Latenz (nie ein Main-Thread-Stall). Alle Formeln 1:1 aus dem
    // Overlay-Puls-Pfad portiert (Spacing/Kollaps/Welt-Anker/Webe-Bahnen; die damals mit-
    // portierte Hash-Ausduennung ist seit V442.14 entfernt — Herleitung am Feld-Kommentar).
    // NEU gegenueber Overlay: (a) Kometen reiten auf der GEWARPTEN Kurve (Eck-Drift tot),
    // (b) Per-Vertex-Alpha = echter Komet (heller Kopf, ausfadender Schweif) statt Uniform-Pille.
    // V442.19 (Zessons Testrunde 7 [4]): Die GreenWave-Ausnahme ist GEFALLEN — auf Korridoren
    // fahren jetzt dieselben Vertex-Boote wie ueberall (die Overlay-Chase-Striche wirkten wie
    // Fremdkoerper und lagen UNTER dem Band-Mesh). V442.19 legte die GW-Hervorhebung ZUSAETZLICH
    // hierher (Gold-Ader + Gold-Wellen); V442.32: die Gold-Schicht ist Geschichte — die Gruene
    // Welle ist eine eigenstaendige WELLENLINIE in der Strassenmitte (EmitGreenWaveLine, aus
    // m_GwSegments), das Overlay traegt sie nur als statischen Fallback (DrawFlowJob.Execute).
    [BurstCompile]
    private struct PulseBuildJob : IJob
    {
        [ReadOnly] public NativeList<FlowRiverInstance> m_Cache;
        public NativeList<float3> m_Verts;
        public NativeList<int> m_Indices;
        public NativeList<Color32> m_Colors;
        public bool m_Build;
        public float m_ScrollTime;
        public float m_ZoomScale;
        public float m_FeatherScale; // V441.1: ungeclampte Saum-Skala (Spiegel RibbonBuildJob)
        // V442.14 (Ursache 2 von 3, "Boote unzuverlaessig"): m_StreakThin (Hash-Ausduennung ab
        // Governor-Tier 1) ENTFERNT. Der V440.1-Kommentar dokumentierte selbst, dass sie am
        // Vert-Cap "nachweislich NICHT drosselt" (das Budget wird aus weniger Baendern trotzdem
        // erreicht) — sie sparte also keine Kosten, warf aber ab der MILDESTEN Drossel-Stufe
        // 50% der Baender per Hash raus: Nachbarstrassen zufaellig ohne Boote. Die echten
        // Kosten-Knoepfe bleiben: m_VertBudget (tier-responsiv) + Frequenz-Gate (pulseEvery)
        // + Feather-Abschaltung ab Tier 3. Der Overlay-FALLBACK behaelt seine eigene
        // Ausduennung (DrawJob) — dort gibt es kein Vert-Budget, sie wirkt echt auf Draw-Calls.
        [ReadOnly] public TerrainHeightData m_TerrainHeightData; // V438.0: Terrain-Follow (Spiegel RibbonBuildJob)
        public int m_VertBudget;  // V440.1 (P2-H3): tier-responsiver Vert-Deckel (80k/60k/40k)
        public bool m_Feather;    // V440.1 (P5): Saum an/aus — aus NUR gekoppelt mit gesenktem Budget
        public NativeArray<float3> m_BoundsOut; // V440.2 (P3): AABB [min,max] fuer den Mesh-Upload
        public bool m_Colorblind; // V441.93: Rampen-Fahrt-Spiegel (s. RibbonBuildJob)
        public float2 m_FocusXZ;  // V442.5: Blickpunkt (Distanz-Ordnung, s. Execute)
        public float m_EnableAge; // V442.5: Sekunden seit Boot-Sichtbarkeit (Staffel-Aufbau, s. EmitPulses)
        public float m_HotspotZoomScale; // V442.23: UNGECLAMPTE Zoom-Skala fuer Hotspots (0.30..6.0 statt 0.50..2.80)
        // V442.19 (Zessons Testrunde 7 [5]): Ziel-Hotspots als VERTEX-Scheiben — die Overlay-
        // Kreise (DrawCircle) lagen UNTER dem Band-Mesh und gingen dort unter; als Puls-Mesh-
        // Element liegen sie in derselben bewiesenen Ordnung wie die Boote OBEN. Front-Cache
        // wie m_Cache ([ReadOnly], Swap main-thread nach Complete — identisches Regime).
        [ReadOnly] public NativeList<HotspotInstance> m_HotspotCache;
        [ReadOnly] public NativeList<GwSegment> m_GwSegments; // V442.32: GW-Wellenlinie (Front)
        public uint m_GwFilterGroupId; // V443.55: 0 = alle Gruppen, >0 = nur diese Gruppe rendern

        public void Execute()
        {
            m_Verts.Clear();
            m_Indices.Clear();
            m_Colors.Clear();
            // V442.23 (Zessons Testrunde 8 [2], LOD-ENTKOPPLUNG): Hotspots aus dem Boot-LOD
            // entkoppelt — die Wolken-Scheiben bleiben bei JEDEM Zoomlevel sichtbar. Nur die
            // Boote sind an m_Build gebunden (= ribbonActive && m_LodStreaksVisible); vorher
            // schaltete !m_Build den GANZEN Job ab, der DrawJob-Overlay-Fallback zeigte stumpfe
            // Kreise statt der organischen Wolken (Zessons: "werden zu stumpfen Kreisen").
            if (m_Build)
            {
                // V442.5 (Zessons Testrunde 3, ZWEI Boot-Befunde mit EINER Auswahl-Wurzel):
                // (a) "Boote nur im unverhaeltnismaessig kleinen Umkreis / tauchen aus dem Nichts
                //     auf" — der Job lief in CACHE-Reihenfolge (Quadtree = raeumlich geclustert,
                //     aber NICHT kamera-bezogen) und brach am Vertex-Budget ab: bei vollem Budget
                //     bekamen die ersten Cache-Indizes Boote, raeumlich willkuerlich. Jetzt
                //     emittiert der Job in FOKUS-DISTANZ-Ordnung (passOrder-Muster) — das Budget
                //     schneidet am FERNEN Rand ab, die Boote wachsen konzentrisch um den Blick.
                // (b) AUFBAU-FLACKERN — die Governor-Ausduennung hashte den CACHE-INDEX b, und der
                //     wechselt mit jedem Rebuild (Kamera-Trigger!): nach jedem Rebuild waren ANDERE
                //     Baender ausgeduennt. Jetzt hasht sie die rebuild-stabile WELT-Identitaet
                //     (BandStableHash, 4m-Anker-Raster) — dieselben Baender bleiben ausgeduennt,
                //     egal wie der Cache gerade sortiert ist.
                NativeList<ulong> order = new NativeList<ulong>(math.max(16, m_Cache.Length), Allocator.Temp);
                for (int b = 0; b < m_Cache.Length; b++)
                {
                    FlowRiverInstance band = m_Cache[b];
                    // V442.19: GW-Baender laufen MIT — Boote + Gold-Ader + Gold-Wellen (s. EmitPulses).
                    uint dist = (uint)math.min(4e6f, math.distance(MathUtils.Position(band.m_Curve, 0.5f).xz, m_FocusXZ));
                    order.Add(((ulong)dist << 32) | (uint)b);
                }
                order.Sort();
                // V442.6 [1b]: BOOT-RADIUS-Diagnose — die Fokus-Distanz, an der das Vertex-Budget
                // abschneidet (= sichtbarer Boot-Radius in Metern; -1 = Budget hat gereicht).
                // DIE harte Zahl zu Zessons' "Boote nur im kleinen Umkreis" — vorher/nachher
                // vergleichbar statt visueller Eindruck. Transport via m_BoundsOut[2] (kein
                // neues Feld/Dispose; die AABB-Konsumenten lesen nur [0]/[1]).
                float breakDist = -1f;
                int emitted = 0;
                for (int i = 0; i < order.Length; i++)
                {
                    if (m_Verts.Length > m_VertBudget)
                    {
                        breakDist = (float)(order[i] >> 32);
                        break; // Deko-Deckel (Kometen duerfen ausduennen, Koerper nie); V440.1: tier-responsiv.
                               // V440.2: break statt return — die Job-AABB (WritePulseBounds) muss
                               // auch im Voll-Fall geschrieben werden, sonst cullt das volle Mesh falsch.
                    }
                    EmitPulses(m_Cache[(int)(order[i] & 0xFFFFFFFFul)]);
                    emitted++;
                }
                m_BoundsOut[2] = new float3(breakDist, emitted, order.Length);
                order.Dispose();
            }
            else
            {
                // V442.23: Keine Boote emittiert — Boot-Diagnose ehrlich auf Null
                m_BoundsOut[2] = new float3(-1f, 0f, 0f);
            }
            // V442.32: GW-WELLENLINIE — nach den Booten (ueber Band-Koerper und Booten), vor den Hotspot-
            // Scheiben; ausserhalb des Boot-Budgets. V442.33: Verts fern per LOD gedeckelt (Amplituden-Fade;
            // die damalige zoom-globale Raster-Streckung ist seit V442.34 durch das distanzadaptive Raster
            // ersetzt) und als Kennzahl gemessen (m_BoundsOut[3]) statt geschaetzt.
            // V442.34: ZWEIPASS — (a) Bedarf beim distanzadaptiven Raster zaehlen, (b) liegt er ueber
            // GW_MESH_MAX_VERTS, streckt EIN globaler Faktor das Raster aller Segmente (Ribbon-Muster:
            // nichts verschwindet, alles wird gleichmaessig groeber), (c) emittieren. m_BoundsOut[3] =
            // (Verts, Segmente, Stretch) fuer die Stats-Zeile.
            int gwVertsBefore = m_Verts.Length;
            float gwStretch = 1f;
            if (m_GwSegments.Length > 0)
            {
                float gwFocusDist = m_HotspotZoomScale * ZOOM_REF_HEIGHT; // ungeclampte Skala (0.30..6.0) => 270..5400 m
                int gwNeed = 0;
                for (int g = 0; g < m_GwSegments.Length; g++)
                {
                    // V443.55: nur selektierte Gruppe rendern (0 = alle)
                    if (m_GwFilterGroupId > 0 && m_GwSegments[g].m_GroupId != m_GwFilterGroupId) continue;
                    gwNeed += (GwSegCount(m_GwSegments[g], gwFocusDist, 1f) + 1) * 4;
                }
                if (gwNeed > GW_MESH_MAX_VERTS)
                    gwStretch = gwNeed / (float)GW_MESH_MAX_VERTS;
                for (int g = 0; g < m_GwSegments.Length; g++)
                {
                    if (m_GwFilterGroupId > 0 && m_GwSegments[g].m_GroupId != m_GwFilterGroupId) continue;
                    EmitGreenWaveLine(m_GwSegments[g], gwFocusDist, gwStretch);
                }
            }
            m_BoundsOut[3] = new float3(m_Verts.Length - gwVertsBefore, m_GwSegments.Length, gwStretch);
            // V442.19→V442.23: Hotspot-Scheiben IMMER (auch ohne Boote), NACH den Booten
            // (oberste Schicht im Mesh). Ausserhalb des Vert-Budgets — <=24 × ~161 Verts
            // ~ 3.9k (V442.29: SEG je Wolke 12..48 => worst case 24 x 241 = 5.8k; V442.31:
            // MAX_HOTSPOTS 32 => 7.7k, Buffer dynamisch + IndexFormat.UInt32), darf nie
            // dem Boot-LOD oder Deko-Deckel opfern. V442.39: radiale Zwischenringe (Terrain-
            // Konformitaet) — nah bis HOTSPOT_RINGS_MAX x SEG je Wolke (~2.3k), fern/ausserhalb
            // des Bildes bleibt das 5-Ring-Geruest (effZoom-Raster je Wolke, s. EmitHotspot).
            // V442.23: LOD-Parameter einmal fuer den Frame (haengen NUR an m_HotspotZoomScale,
            // nicht am einzelnen Hotspot — Berechnung pro Aufruf war redundant).
            // V442.29 (Audit B4): die Segment-Zahl kommt jetzt je Wolke aus ihrem BILDSCHIRM-
            // Umfang (EmitHotspot, HOTSPOT_SEG_*) — der frame-globale 32->12-Sprung entfaellt;
            // noiseFade bleibt frame-global (Kraeusel-Amplitude, keine Geometrie-Aufloesung).
            float hotspotLodT = math.saturate((m_HotspotZoomScale - 1.0f) / 4.0f);
            float hotspotNoiseFade = math.max(1.0f - hotspotLodT * 0.75f, 0.25f);
            // V442.29 (Audit B1/B2, UNION-RENDERING — Herleitung an HOTSPOT_UNION_INSIDE):
            // je Wolke eine Bitmaske der Nachbarn, deren Maximal-Radien sich mit ihrem
            // ueberschneiden koennen (Vorfilter O(n²) einmal je Frame, n <= MAX_HOTSPOTS <= 32).
            // Nur gegen diese Nachbarn testen die Rand-/Fuell-Ringpunkte "liege ich in einer
            // fremden Huelle?" — die Rand-Ringe verschwinden dort, ueberlappende Kacheln
            // lesen sich als EINE Wolke mit mehreren Kernen.
            int hn = math.min(m_HotspotCache.Length, 32);
            for (int h = 0; h < m_HotspotCache.Length; h++)
            {
                uint mask = 0u;
                if (h < 32)
                {
                    HotspotInstance ha = m_HotspotCache[h];
                    for (int b = 0; b < hn; b++)
                    {
                        if (b == h)
                            continue;
                        HotspotInstance hb = m_HotspotCache[b];
                        float dist = math.distance(ha.m_Position.xz, hb.m_Position.xz);
                        // Bildschirm-Mindestradius kann den Welt-Radius ueberdecken (fern):
                        // beide Deckel als obere Schranke der gezeichneten Reichweite.
                        float rA = HotspotSmoothMax(ha.m_Radius, ha.m_Weight01, m_HotspotZoomScale);
                        float rB = HotspotSmoothMax(hb.m_Radius, hb.m_Weight01, m_HotspotZoomScale);
                        if (dist < (rA + rB) * 1.5f) // 1.5 = Reserve fuer Noise-/Bulge-Verformung des Testpunkts (max +11%+3%+28% = 1.42)
                            mask |= 1u << b;
                    }
                }
                EmitHotspot(m_HotspotCache[h], h, mask, hotspotNoiseFade);
            }
            WritePulseBounds();
        }

        // V442.19 (Zessons Testrunde 7 [5]) + Polish-Redesign (Zessons-Review "aussagekraeftig,
        // intuitiv, elegant?"): DREI getrennte Ablese-Kanaele statt einer flachen Scheibe —
        //   (a) KERN ("Glut"): satte Mitte, Groesse UND Helligkeit = GEWICHT (wie viel Verkehr
        //       will hierhin). Nur der Kern ATMET — eine atmende Gebietsgrenze wuerde als
        //       wanderndes Gebiet fehlgelesen.
        //   (b) FUELLUNG: dezenter Schleier (Alpha ~0.13-0.15, V442.24 milchiger) = das
        //       ZIELGEBIET; Baender und Boote darunter bleiben voll lesbar.
        //   (c) RAND-RING: satte Gebietsgrenze in der helleren Outline-Farbe — die vertraute
        //       CS2-District-Optik (Rand + schwache Flaeche): liest sich als MARKIERUNG,
        //       nicht als Farbfleck.
        // Intuitions-Fix gegenueber der ersten Fassung: dort kodierte die GROESSE nur die
        // Cluster-AUSDEHNUNG und das Gewicht nur Alpha — ein kompakter Mega-Magnet (Bahnhof)
        // wirkte KLEINER als ein muedes Industriegebiet. Jetzt: Flaeche = Ausdehnung (ehrlich),
        // Kern = Gewicht (relativ zur Flaeche, 18%-40% — auf jeder Zoomstufe proportional).
        // V442.21 [LOD + Wolken-Rand, Zessons Testrunde 8 [6]]:
        // (A) SMOOTH-MAX LOD statt math.max-Sprung — polynomialer smooth-max
        //     (branch-free, Burst-tauglich): smooth_max(a,b) = (a+b+sqrt((a-b)^2+eps^2))/2.
        //     Bei a>>b: ~a (Welt-Radius), bei b>>a: ~b (Bildschirm-Minimum), bei a~b: sanfter
        //     Bogen statt Knick. Der Mindestradius skaliert mit weight01 (18..30 Einheiten) —
        //     Relationen bleiben in der Ferne proportional (staerkster Spot = groesster Kreis).
        // (B) WOLKEN-RAND — Simplex-Noise (noise.snoise, Burst-nativ) verformt die aeusseren
        //     Ringe (2-4) organisch. Der Noise wird auf einem GESCHLOSSENEN Ring im Noise-Raum
        //     abgetastet (cos/sin als Input) — nahtlose Kurve, kein Sprung bei k=0/SEG.
        //     Kern (Ring 0-1) bleibt perfekt rund (stabiler Identifikationspunkt).
        //     V442.22 ZWEI-OKTAVEN-NOISE (Audit-Verfeinerung): Oktave 1 (Radius 1.5, Amp 0.11)
        //     gibt ~3 grosse organische Beulen; Oktave 2 (Radius 3.0, Amp 0.03) ueberlagert
        //     ~6 feine Kraeusel. Die Schichten laufen mit verschiedenen Geschwindigkeiten
        //     (0.35/s vs 0.22/s) und Offsets (index*2.1 vs index*3.7) — das Ergebnis ist ein
        //     lebendig fliessendes Wolkenmuster statt eines statisch-blobbigen Randes.
        //     MONOTONIE-BEWEIS (V442.23, aktualisiert): noiseFade skaliert die Amplituden
        //     (1.0 Nah -> 0.25 Fern). Worst case bei noiseFade=1.0 (nv1=nv2=-1): Faktor 0.86.
        //     Ring 1 max (weight01=1, corePulse=1.1): outerR * 0.40*1.1*1.7 = 0.748*outerR.
        //     Ring 2 min: outerR * 0.88 * 0.86 = 0.757*outerR. 0.748 < 0.757: sicher (1.2%).
        //     Bei noiseFade=0.25 (Fernzoom): Faktor 0.965, Abstand 13.5% — viel sicherer.
        //     SEG 32 (Nah) -> 12 (Fern) via Distanz-LOD (V442.23); Verts: 3.9k (Nah) / 1.5k (Fern).
        //     V442.29: SEG je WOLKE aus dem Bildschirm-Umfang (12..48, HOTSPOT_SEG_*) statt
        //     frame-global; dazu UNION-RENDERING ueberlappender Wolken (Rand-Ring in fremder
        //     Huelle unsichtbar, Fuellung halbiert — HOTSPOT_UNION_INSIDE) statt Geometrie-Merge.
        // (C) Radius bleibt WELT-Meter (ehrliche Gebiets-Ausdehnung), Kern = Gewicht.
        //     V442.24: worldR kommt jetzt aus Umfeld-Spread + Masse-Wachstum (AggregateJob,
        //     Herleitung am Konstanten-Block) — die Nah-Wolke liegt damit in derselben
        //     Groessen-Klasse wie der screenMin-dominierte Fern-Look (Zoom-Schrumpf-Fix).
        //     V442.29: worldR je Sektor = Bebauungs-Reichweite + Saum x Masse-Wachstum (das
        //     Wachstum wirkt nur noch auf den Saum, s. HOTSPOT_RADIUS_MAX-Kommentar).
        // (D) ZUFAHRTS-BEULEN (V442.24, Zessons-Idee): m_BulgeA/B verformen die Wolken-Ringe
        //     gerichtet zu den staerksten belasteten Strassen im Umfeld (max(0,dot)^3-Keule,
        //     nur vergroessernd, ringgleich => Monotonie-Beweis unberuehrt; s. Noise-Block).
        //     V442.30: Quelle kamera-frei (EdgeStats + Edge-Kurve, s. BULGE_DENS_FULL) — die
        //     Beule ist Teil des stillstehenden Hotspot-Stands, kein Zoom-Effekt mehr.
        private void EmitHotspot(in HotspotInstance hotspot, int index, uint unionMask, float noiseFade)
        {
            // V442.23 (Zessons Testrunde 8 [2]+[3], DISTANZ-LOD): noiseFade kommt als Parameter
            // von Execute() — er haengt NUR an m_HotspotZoomScale (frame-global), nicht am
            // einzelnen Hotspot. noiseFade 1.0 -> 0.25.
            // MONOTONIE-BEWEIS: Bei noiseFade >= 0.25 gilt Ring1 max < Ring2 min (s. Methoden-Doku).
            const int RINGS = 5;
            // (A) Smooth-max LOD: gewichts-proportionaler Mindestradius, UNGECLAMPTE Zoom-Skala.
            // V442.28 (GEBIETS-HUELLE): der Welt-Radius ist RICHTUNGSABHAENGIG (m_Profile,
            // HotspotProfileAt) — die Wolken-Ringe 2-4 folgen der Huelle der Ziel-Bebauung.
            // Der KERN bleibt RUND und bemisst sich am Profil-MINIMUM: damit gilt der Monotonie-
            // Beweis (Ring 1 max = 0.748 x outerRMin <= 0.748 x outerR(ang) < 0.757 x outerR(ang)
            // = Ring 2 min) in JEDER Richtung — kein Selbstueberschneiden bei laenglichen Huellen.
            // Preis: bei sehr laenglichen Gebieten (min/max ~0.5) ist der Kern kleiner als bei
            // einem runden gleicher Flaeche; sein Alpha (Gewicht) bleibt identisch.
            // V442.29: Smooth-max ueber die geteilte Formel-Quelle (HotspotSmoothMax/HotspotOuterR
            // in FlowRiversSystem.cs) — der Union-Test unten und die Ringe rechnen bitgleich.
            float worldRMin = float.MaxValue;
            for (int s = 0; s < HOTSPOT_SECTORS; s++)
                worldRMin = math.min(worldRMin, hotspot.m_Profile[s]);
            float outerRMin = HotspotSmoothMax(worldRMin, hotspot.m_Weight01, m_HotspotZoomScale);
            // V442.29 (Audit B4, Herleitung an HOTSPOT_SEG_*): Segment-Zahl aus dem BILDSCHIRM-
            // Umfang der Wolke (Maximal-Radius / Zoom-Skala): fern (screenMin dominiert)
            // ~12, nah bei 300m-Huellen 48 — je Sektor (15°) fallen so nah >= 2 Ringpunkte.
            float outerRMax = HotspotSmoothMax(hotspot.m_Radius, hotspot.m_Weight01, m_HotspotZoomScale);
            int SEG = math.clamp((int)math.round(2f * math.PI * outerRMax / (m_HotspotZoomScale * HOTSPOT_SEG_CHORD)), HOTSPOT_SEG_MIN, HOTSPOT_SEG_MAX);
            float corePulse = 1f + 0.10f * math.sin(m_ScrollTime * 2.5f + index * 0.7f);
            float coreR = outerRMin * (0.18f + 0.22f * hotspot.m_Weight01) * corePulse;
            float aCore = 0.45f + 0.30f * hotspot.m_Weight01;
            byte fR = (byte)(math.saturate(SrgbToLinear(HOTSPOT_FILL.r)) * 255f + 0.5f);
            byte fG = (byte)(math.saturate(SrgbToLinear(HOTSPOT_FILL.g)) * 255f + 0.5f);
            byte fB = (byte)(math.saturate(SrgbToLinear(HOTSPOT_FILL.b)) * 255f + 0.5f);
            byte oR = (byte)(math.saturate(SrgbToLinear(HOTSPOT_OUTLINE.r)) * 255f + 0.5f);
            byte oG = (byte)(math.saturate(SrgbToLinear(HOTSPOT_OUTLINE.g)) * 255f + 0.5f);
            byte oB = (byte)(math.saturate(SrgbToLinear(HOTSPOT_OUTLINE.b)) * 255f + 0.5f);
            // V442.23: Noise-Amplituden skaliert mit Distanz-LOD (noiseFade 1.0->0.25)
            float amp1 = 0.11f * noiseFade;
            float amp2 = 0.03f * noiseFade;
            int baseVert = m_Verts.Length;
            float3 center = hotspot.m_Position;
            // V442.19-Polish [SELBSTKORREKTUR]: REINE Terrain-Hoehe statt max(Terrain, center.y).
            // center.y ist nur ein Hoehen-MITTEL der Ziel-Gebaeude (DestGrid y/x) — die
            // max-Klammer (Spiegel der Pillen-Logik, dort schuetzt sie BAND-Hoehen auf Bruecken)
            // haette am HANG alle Ring-Punkte unterhalb des Mittels auf eine schwebende Platte
            // geklemmt. Die Scheibe ist eine BODEN-Gebietsmarkierung: sie folgt dem Gelaende.
            float hCenter = TerrainUtils.SampleHeight(ref m_TerrainHeightData, center);
            m_Verts.Add(new float3(center.x, hCenter + RIBBON_LIFT + 0.06f, center.z));
            byte aCoreB = (byte)(math.saturate(aCore) * 255f + 0.5f);
            m_Colors.Add(new Color32(fR, fG, fB, aCoreB));
            // V442.39 (Zessons Testrunde 17 [3], TERRAIN-KONFORMITAET GROSSER WOLKEN — "zusammenwachsende
            // Zellen folgen dem Gelaende nicht"): Ursache [SICHER] waren die nur FUENF Farb-Ringe: jeder
            // Vertex sass zwar auf Terrain-Hoehe, aber zwischen den Ringen ueberbrueckte eine GERADE SEHNE das
            // Gelaende — bei kleinen Wolken (R 50-100 m) 10-30 m (folgt sichtbar), bei Cluster-Wolken (R bis
            // 492 m) zwischen Zentrum->Kern und Kern-Auslauf->Fuellung 100-280 m (haengt ueber Taelern, liegt
            // als Platte auf Haengen; der Crest-Schutz V442.25 hebt nur Kuppen per max, er verhindert
            // Durchstechen, nicht Schweben). Jetzt RADIALE VERDICHTUNG: zwischen den fuenf Farb-STATIONEN
            // liegen Zwischenringe im Welt-Raster HOTSPOT_RING_STEP (zoom-skaliert, Muster Pillen-Raster
            // 13-27 m / PULSE_FAR_SEG_DIST); jeder Zwischenpunkt liegt in der Draufsicht EXAKT auf der alten
            // Sehne (lineare Interpolation des Radius am selben Winkel), Farbe/Alpha/Union-Faktor werden linear
            // interpoliert — genau das, was die GPU bisher entlang der Sehne tat (Draufsicht visuell
            // aequivalent, Hoehe jetzt terrainkonform). Radialer Crest-Schutz bleibt (1 Mitten-Sample je
            // Sehne, die Sehne ist jetzt <= Raster). Ring-Ordnung/Monotonie-Beweis (Ring1 max < Ring2 min)
            // unveraendert: Zwischenringe liegen strikt zwischen ihren Stationen (t in (0,1)).
            //   Stationen: 0 Kern (coreR, rund, Fill aCore*0.85) | 1 Kern-Auslauf (coreR*1.7, rund, Fill 38)
            //              2 Fuellung aussen (0.88*outer(ang)*noise, Fill 33) | 3 Rand (0.93, Outline 128)
            //              4 Aussenkante (1.00, Outline 0). Zentrum = Station "-1" (r=0, Fill aCore).
            // Raster JE WOLKE: Bildschirmgroesse haengt an Fokus-Hoehe UND Abstand der Wolke vom Blickpunkt
            // (effZoom ~ Kamera-Distanz/900 m). Wolken ausserhalb des Bildes (effZoom >= 6 = ~5,4 km) behalten das
            // alte 5-Ring-Geruest (kein Zwischenring) — der Puls-Job baut ALLE Top-32-Wolken jeden Frame, nicht
            // nur die sichtbaren (Doktrin 6: Kamera-Beschuss — nichts Unsichtbares fein rastern).
            float wolkeDist = math.distance(center.xz, m_FocusXZ);
            float effZoom = math.sqrt(m_HotspotZoomScale * m_HotspotZoomScale + (wolkeDist / ZOOM_REF_HEIGHT) * (wolkeDist / ZOOM_REF_HEIGHT));
            float ringStep = effZoom >= 6f ? 1e9f : math.clamp(HOTSPOT_RING_STEP * effZoom, HOTSPOT_RING_STEP, HOTSPOT_RING_STEP_MAX);
            // Nominale Stations-Radien am MAXIMAL-Radius (Unterteilungs-Zahl je Stationspaar; am groessten
            // Radius gezaehlt => jede Richtung haelt das Raster ein).
            int totalRings = 0;
            // Unterteilungen je Station (1 = nur die Station selbst, kein Zwischenring).
            int sub0, sub1, sub2, sub3, sub4;
            {
                float n0 = coreR, n1 = coreR * 1.7f, n2 = outerRMax * 0.88f, n3 = outerRMax * 0.93f, n4 = outerRMax;
                sub0 = math.max(1, (int)math.ceil((n0 - 0f) / ringStep));
                sub1 = math.max(1, (int)math.ceil((n1 - n0) / ringStep));
                sub2 = math.max(1, (int)math.ceil((n2 - n1) / ringStep));
                sub3 = math.max(1, (int)math.ceil((n3 - n2) / ringStep));
                sub4 = math.max(1, (int)math.ceil((n4 - n3) / ringStep));
                // Deckel gegen Ausreisser (eine 492-m-Wolke bei 12-m-Raster ~41 Ringe x SEG 48 ~ 2k Verts;
                // HOTSPOT_RINGS_MAX haelt den worst case je Wolke beschraenkt, Ueberschuss wird gleichmaessig
                // grob — nie ein Abbruch).
                int subSum = sub0 + sub1 + sub2 + sub3 + sub4;
                if (subSum > HOTSPOT_RINGS_MAX)
                {
                    float k = (float)HOTSPOT_RINGS_MAX / subSum;
                    sub0 = math.max(1, (int)(sub0 * k)); sub1 = math.max(1, (int)(sub1 * k)); sub2 = math.max(1, (int)(sub2 * k));
                    sub3 = math.max(1, (int)(sub3 * k)); sub4 = math.max(1, (int)(sub4 * k));
                }
                totalRings = sub0 + sub1 + sub2 + sub3 + sub4;
            }
            // Farben der Stationen (Zentrum = -1).
            Color32 cCenter = new Color32(fR, fG, fB, aCoreB);
            Color32 c0 = new Color32(fR, fG, fB, (byte)(math.saturate(aCore * 0.85f) * 255f + 0.5f));
            Color32 c1 = new Color32(fR, fG, fB, 38);   // ~0.15 (V442.24: milchiger)
            Color32 c2 = new Color32(fR, fG, fB, 33);   // ~0.13 (V442.24: milchiger)
            Color32 c3 = new Color32(oR, oG, oB, 128);  // ~0.50 Gebietsgrenze
            Color32 c4 = new Color32(oR, oG, oB, 0);
            // Vorheriger Ring je Winkel (Radius) fuer den Crest-Schutz: beginnt am Zentrum (0).
            // Wir laufen Station fuer Station, Ring fuer Ring, Winkel fuer Winkel und halten den vorigen
            // Ring-Radius je Winkel in einer FixedList (kein Alloc; SEG <= HOTSPOT_SEG_MAX).
            FixedList512Bytes<float> prevR = new FixedList512Bytes<float>(); // SEG <= HOTSPOT_SEG_MAX (48) <= Capacity 127
            // V442.39: Huellen-Radius x Noise-/Bulge-Faktor JE WINKEL einmal (haengt nicht vom Ring ab — der alte
            // Code rechnete ihn je Ring 2-4 dreimal, jetzt liefe er je Zwischenring): outerNoise[k].
            FixedList512Bytes<float> outerNoise = new FixedList512Bytes<float>();
            for (int k = 0; k < SEG; k++)
            {
                prevR.Add(0f);
                float ang = (float)k / SEG * (2f * math.PI);
                float cosA = math.cos(ang);
                float sinA = math.sin(ang);
                // V442.28: Welt-Radius in dieser Richtung (Huelle) -> smooth-max mit dem
                // Bildschirm-Minimum (fern: Kreis; nah: Huelle der Bebauung).
                float outerR = HotspotOuterR(hotspot, ang, m_HotspotZoomScale); // V442.29: Formel-Quelle
                // (B) Wolken-Rand: ZWEI Noise-Oktaven auf geschlossenem Ring im Noise-Raum.
                // Oktave 1 (Radius 1.5, ~3 Beulen/Kreis, 0.35/s): organische Grundform.
                // Oktave 2 (Radius 3.0, ~6 Kraeusel/Kreis, 0.22/s): feine Textur.
                // Verschiedene Geschwindigkeiten/Offsets -> lebendig fliessendes Muster.
                float nv1 = noise.snoise(new float2(
                    cosA * 1.5f + index * 2.1f,
                    sinA * 1.5f + m_ScrollTime * 0.35f));
                float nv2 = noise.snoise(new float2(
                    cosA * 3.0f + index * 3.7f,
                    sinA * 3.0f + m_ScrollTime * 0.22f));
                // V442.24 (Zessons-Idee "organische Auswoelbung"): gerichtete Zufahrts-
                // Beulen — NUR vergroessernd (max(0,dot)^3 = schmale Keule, Halbwerts-
                // breite ~+-37°, bei SEG=12 noch von >=2 Ringpunkten gesampelt), gleicher
                // Faktor auf allen Wolken-Ringen (2-4) => Ring-Ordnung und der Ring1<Ring2-
                // Monotonie-Beweis oben bleiben unberuehrt. Statisch (keine Zeit-Animation),
                // daher bewusst OHNE noiseFade — die Beule ist Information, kein Zappeln.
                float dA = math.max(0f, cosA * hotspot.m_BulgeA.x + sinA * hotspot.m_BulgeA.y);
                float dB = math.max(0f, cosA * hotspot.m_BulgeB.x + sinA * hotspot.m_BulgeB.y);
                float lobes = hotspot.m_BulgeA.z * dA * dA * dA + hotspot.m_BulgeB.z * dB * dB * dB;
                outerNoise.Add(outerR * (1f + amp1 * nv1 + amp2 * nv2 + lobes));
            }
            for (int st = 0; st < RINGS; st++)
            {
                int sub = st == 0 ? sub0 : st == 1 ? sub1 : st == 2 ? sub2 : st == 3 ? sub3 : sub4;
                Color32 cA = st == 0 ? cCenter : st == 1 ? c0 : st == 2 ? c1 : st == 3 ? c2 : c3;
                Color32 cB = st == 0 ? c0 : st == 1 ? c1 : st == 2 ? c2 : st == 3 ? c3 : c4;
                // Union-Modus je Station: 0 = keiner, 1 = Fuellung halb (0.5+0.5f), 2 = Rand aus (f).
                int umA = st == 3 ? 1 : st == 4 ? 2 : 0;
                int umB = st == 2 ? 1 : st == 3 ? 2 : 0;
                for (int j = 1; j <= sub; j++)
                {
                    float t = (float)j / sub; // 1 = die Station selbst
                    float tA = 1f - t;
                    for (int k = 0; k < SEG; k++)
                    {
                        float ang = (float)k / SEG * (2f * math.PI);
                        float cosA = math.cos(ang);
                        float sinA = math.sin(ang);
                        // Stations-Radien AM WINKEL: Station A (innen) und B (aussen).
                        float rA, rB;
                        if (st <= 1)
                        {
                            rA = st == 0 ? 0f : coreR;
                            rB = st == 0 ? coreR : coreR * 1.7f;
                        }
                        else
                        {
                            // Station 2 grenzt innen an Ring 1 (rund, ohne Noise) — genau wie bisher;
                            // Ringe 2-4 = Faktor x outerNoise[k] (Huelle x Noise/Bulge am Winkel).
                            float on = outerNoise[k];
                            rA = st == 2 ? coreR * 1.7f : on * (st == 3 ? 0.88f : 0.93f);
                            rB = on * (st == 2 ? 0.88f : st == 3 ? 0.93f : 1f);
                        }
                        float rk = math.lerp(rA, rB, t); // Zwischenpunkt auf der alten Sehne (Draufsicht)
                        float3 pt = new float3(center.x + cosA * rk, 0f, center.z + sinA * rk);
                        float hP = TerrainUtils.SampleHeight(ref m_TerrainHeightData, pt);
                        // V442.25 [T9-2] (Zessons Testrunde 9 [2], RADIALER CREST-SCHUTZ), V442.39-Fassung: die Sehne
                        // zum vorigen Ring am selben Winkel ist jetzt <= ringStep; EIN Mitten-Sample hebt den
                        // Punkt per max() auf Kuppenhoehe (Pillen-Crest-Muster V440.1). [ANNAHME/Grenze wie
                        // V442.25]: TANGENTIAL (zwischen SEG-Punkten) bleibt die Sehne ungeschuetzt.
                        {
                            float rMid = 0.5f * (prevR[k] + rk);
                            float3 pMid = new float3(center.x + cosA * rMid, 0f, center.z + sinA * rMid);
                            hP = math.max(hP, TerrainUtils.SampleHeight(ref m_TerrainHeightData, pMid));
                        }
                        prevR[k] = rk;
                        pt.y = hP + RIBBON_LIFT + 0.06f;
                        m_Verts.Add(pt);
                        // Farbe: lineare Interpolation Station A -> B (= bisherige GPU-Interpolation entlang der Sehne).
                        // Alpha wird UNTEN gesetzt: je Station erst skaliert (Union), dann interpoliert — exakt die
                        // Reihenfolge, in der die GPU bisher die fertigen Stations-Alphas entlang der Sehne mischte.
                        Color32 cv = new Color32(
                            (byte)(cA.r * tA + cB.r * t + 0.5f), (byte)(cA.g * tA + cB.g * t + 0.5f),
                            (byte)(cA.b * tA + cB.b * t + 0.5f), 0);
                        float scaleA = 1f, scaleB = 1f;
                        // V442.29 (Audit B1/B2, UNION-RENDERING — Herleitung an HOTSPOT_UNION_INSIDE):
                        // Liegt dieser Punkt INNERHALB einer fremden Huelle (Nachbar aus der Maske; Test
                        // gegen dessen gezeichneten outerR in Richtung des Punkts), dann: Rand-Ring (3)
                        // unsichtbar, Fuell-Ring (2) halbes Alpha (zwei halbe Fuellungen in der Ueberlappung
                        // = eine). Kern-Ringe (0/1) und Aussenkante (4, Alpha 0 ohnehin) bleiben — die Kerne
                        // sind Information (mehrere Zentren einer Union).
                        // [SELBSTKORREKTUR Pruef-Lauf V442.29]: KONTINUIERLICHE Rampe ueber die Zone
                        // INSIDE..1.0 des fremden Radius: f = 1 am fremden Rand, 0 ab INSIDE-Tiefe. Mehrere
                        // Nachbarn: das Minimum zaehlt. V442.39: f am Punkt selbst; die Stations-Alphas werden je
                        // mit IHREM Modus skaliert und dann interpoliert (s.u.) — Station 4 (Alpha 0) bleibt 0.
                        if (unionMask != 0u && (umA != 0 || umB != 0))
                        {
                            float2 pxz = new float2(pt.x, pt.z);
                            float f = 1f;
                            uint m = unionMask;
                            while (m != 0u && f > 0f)
                            {
                                int b = math.tzcnt(m);
                                m &= m - 1u;
                                HotspotInstance hb = m_HotspotCache[b];
                                float2 dB2 = pxz - hb.m_Position.xz;
                                float distB = math.length(dB2);
                                if (distB < 1e-3f)
                                {
                                    f = 0f;
                                    break;
                                }
                                float outerB = HotspotOuterR(hb, math.atan2(dB2.y, dB2.x), m_HotspotZoomScale);
                                float fb = math.saturate((distB / outerB - HOTSPOT_UNION_INSIDE) / (1f - HOTSPOT_UNION_INSIDE));
                                f = math.min(f, fb);
                            }
                            scaleA = umA == 2 ? f : umA == 1 ? 0.5f + 0.5f * f : 1f;
                            scaleB = umB == 2 ? f : umB == 1 ? 0.5f + 0.5f * f : 1f;
                        }
                        cv.a = (byte)(math.saturate((cA.a * scaleA * tA + cB.a * scaleB * t) / 255f) * 255f + 0.5f);
                        m_Colors.Add(cv);
                    }
                }
            }
            // Indizes: Fan Zentrum<->Ring 0, dann Quad-Streifen Ring i<->Ring i+1 (ueber ALLE totalRings Ringe).
            for (int k = 0; k < SEG; k++)
            {
                int a = baseVert + 1 + k;
                int b = baseVert + 1 + (k + 1) % SEG;
                m_Indices.Add(baseVert); m_Indices.Add(a); m_Indices.Add(b);
            }
            for (int ring = 0; ring < totalRings - 1; ring++)
            {
                int r0 = baseVert + 1 + ring * SEG;
                int r1 = r0 + SEG;
                for (int k = 0; k < SEG; k++)
                {
                    int k1 = (k + 1) % SEG;
                    m_Indices.Add(r0 + k); m_Indices.Add(r1 + k); m_Indices.Add(r0 + k1);
                    m_Indices.Add(r1 + k); m_Indices.Add(r1 + k1); m_Indices.Add(r0 + k1);
                }
            }
        }

        // V442.5: rebuild-stabile Band-Identitaet — Welt-Anker im 4m-Raster (der Cache-Index
        // wechselt mit jedem Rebuild, die Weltposition nicht). Konsumenten: Governor-
        // Ausduennung (Execute) + Staffel-Versatz (EmitPulses).
        private static uint BandStableHash(in FlowRiverInstance band)
        {
            return math.hash((int3)math.round(band.m_Curve.a * 0.25f));
        }

        // V440.2 (P3): AABB im Burst (quasi gratis) statt RecalculateBounds ueber alle
        // Puls-Verts auf dem Main-Thread — JEDEN Frame. Leerer Puffer -> Werte ungenutzt
        // (Upload-Guard braucht >=3 Verts).
        private void WritePulseBounds()
        {
            // V441.13: NaN-Probe per Summation — Spiegel des Ribbon-Blocks (Execute-Ende, s. dort).
            float3 bbMin = new float3(float.MaxValue), bbMax = new float3(float.MinValue);
            float nanProbe = 0f;
            for (int i = 0; i < m_Verts.Length; i++)
            {
                bbMin = math.min(bbMin, m_Verts[i]);
                bbMax = math.max(bbMax, m_Verts[i]);
                nanProbe += math.csum(m_Verts[i]);
            }
            if (!math.isfinite(nanProbe))
                bbMin = new float3(float.NaN); // Upload-Gate schlaegt an -> Overlay-Streaks-Fallback + Einmal-Warnung
            m_BoundsOut[0] = bbMin;
            m_BoundsOut[1] = bbMax;
        }

        private void EmitPulses(in FlowRiverInstance band)
        {
            float wS = math.clamp(band.m_WidthStart * m_ZoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
            float wE = math.clamp(band.m_WidthEnd * m_ZoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
            // ============ V442.13 (RUECKBAU PHASE 2B): NUR NOCH DER EDGE-/LOFT-KERN ============
            // Der komplette Boot-Sankey-Spiegel (Mate-Uhr, Gore-/Faecher-Zonen, Profil,
            // Naht-Vererbung, Morphs, Exit-Flucht, Kanten-Shifts, centerShift) ist ENTFERNT —
            // dieselbe Kartierung wie EmitRibbon: kein Band traegt mehr Peel-/Join-/Mate-/
            // Collector-Daten, alle Gates waren konstant false. Der V437.1-Uebergabe-Ketten-
            // Kommentar reduziert sich damit auf sein lebendes Regime (3): WELT-RASTER —
            // phase = T*rate - dot(pos, dir) setzt Boote auf ein Weltgitter entlang der
            // Fahrtrichtung; anstossende Baender mit gleichen Daten tragen Boote an
            // IDENTISCHEN Weltpositionen = nahtlos ueber Segmentgrenzen. Springt die Naht,
            // springen die DATEN (ehrlich, informativ).
            // V442.1 (B1-Fix, Testrunde 1): Loft-Boote fahren auf der RENDERZEIT-Mesh-Mitte.
            // Die Bauzeit-Mittellinie (m_Curve) liegt auf WELT-Slot-Offsets; das Mesh baut seine
            // Kanten zur Renderzeit aus GEZEICHNETEN Mundbreiten (BuildLoftEdges — geteilte
            // Formel-Quelle mit EmitLoftRibbon). Béziers sind LINEAR in ihren Kontrollpunkten:
            // das Kontrollpunkt-Mittel ist EXAKT die gezeichnete Bandmitte. Die Puls-PHASE
            // bleibt bewusst auf m_Curve verankert (Welt-Raster-Regime — ein Renderzeit-Anker
            // liesse die Phase beim Zoomen scrollen).
            // V442.5 (Zessons-Idee "stufiges Aufbauen statt Hickup"): Beim Sichtbar-WERDEN der
            // Boote beginnt jedes Band zeitversetzt (Anker-Hash 0..1.2s) und blendet in 0.4s
            // ein — eine Welle ueber die Karte statt PUFF. Ab m_EnableAge ~1.6s ist der Faktor
            // ueberall 1: Rebuilds und Kamera-Bewegung erzeugen KEINEN neuen Fade.
            float enableFade = math.saturate((m_EnableAge - (BandStableHash(band) & 0xFFFFu) / 65535f * 1.2f) * 2.5f);
            if (enableFade <= 0f)
                return;
            bool loftGeom = false;
            Bezier4x3 loftMid = default, loftEdgeL = default, loftEdgeR = default;
            if (band.m_IsLoft)
            {
                if (!BuildLoftEdges(band, m_ZoomScale, out loftEdgeL, out loftEdgeR))
                    return; // Mesh verwirft dieses Band ebenfalls (NaN-Wache) — keine Geister-Boote
                loftMid = new Bezier4x3(
                    (loftEdgeL.a + loftEdgeR.a) * 0.5f, (loftEdgeL.b + loftEdgeR.b) * 0.5f,
                    (loftEdgeL.c + loftEdgeR.c) * 0.5f, (loftEdgeL.d + loftEdgeR.d) * 0.5f);
                loftGeom = true;
            }
            bool collapsed = band.m_Speed < COLLAPSE_SPEED;
            float freeFlow = math.saturate(band.m_Speed / 0.3f);
            float spacing = math.lerp(PULSE_SPACING_MAX, PULSE_SPACING_MIN, band.m_Volume01)
                * math.lerp(0.45f, 1f, freeFlow);
            int maxPulses = band.m_IsConnector ? MAX_PULSES_PER_BAND / 2 : MAX_PULSES_PER_BAND;
            if (band.m_Length > maxPulses * spacing)
                spacing = band.m_Length / maxPulses;
            float streakLength = math.lerp(PULSE_LEN_JAM, PULSE_LEN_FREE, freeFlow);
            float2 travelDir = math.normalizesafe((band.m_Curve.b - band.m_Curve.a).xz, new float2(0f, 1f));
            float worldAnchor = math.dot(band.m_Curve.a.xz, travelDir);
            float phase = math.fmod(m_ScrollTime * SCROLL_BASE * (0.25f + 1.75f * band.m_Speed) - worldAnchor, spacing);
            if (phase < 0f)
                phase += spacing;
            float len = math.max(1f, band.m_Length);
            float warpLen = math.min(RIBBON_WARP_LEN, len * 0.4f);
            // V442.1 (B4, Zessons "Boote wirken auf Boegen steif"): Drehwinkel EINMAL pro Band —
            // gerade Baender behalten PULSE_MESH_SEGMENTS (8); Boegen ab ~29 Grad (0.5 rad)
            // verdichten auf 12. Nur Boegen zahlen; m_VertBudget deckelt weiterhin.
            // Loft-Baender messen die RENDERZEIT-Mitte (loftMid — die ehrlichere Quelle).
            float bandTurn = ConnectorTurnAngle(loftGeom ? loftMid : band.m_Curve);
            int pillSegs = bandTurn > 0.5f ? PULSE_MESH_SEGMENTS + PULSE_MESH_SEGMENTS / 2 : PULSE_MESH_SEGMENTS;
            // V442.14: distanz-adaptive Halbierung (8->4, Boegen 12->6) — Herleitung an
            // PULSE_FAR_SEG_DIST. Dieselbe Bandmitte wie der Distanz-Ordnungs-Key in Execute;
            // eine Bezier-Eval pro BAND, nicht pro Pille.
            if (math.distance(MathUtils.Position(band.m_Curve, 0.5f).xz, m_FocusXZ) > PULSE_FAR_SEG_DIST)
                pillSegs /= 2;
            int streakCount = 0;
            // V438.4b (Review-Fund D): Webe-Gate EINMAL pro Band aus der konservativen
            // MINDEST-Breite — per-Band ist die Bahn-Wahl deterministisch stabil.
            float minBandW = math.min(wS, wE);
            bool weaveFits = minBandW * 0.5f >= WEAVE_OFFSET_MAX
                + math.min(minBandW * 0.7f, PULSE_MAX_WIDTH) * 0.5f;
            for (float d = phase - spacing; d < band.m_Length && streakCount < maxPulses; d += spacing)
            {
                float t0 = math.saturate(d / band.m_Length);
                float t1 = math.saturate((d + streakLength) / band.m_Length);
                if (t1 - t0 < 1e-4f)
                    continue;
                float tm = (t0 + t1) * 0.5f;
                // Farb-Parameter-Spiegel: Loft-Bandkoerper lerpen mit smoothstep(t)
                // (EmitLoftRibbon, V436.0-Konvention), Edges linear — Boote sampeln dieselbe
                // Kurve, sonst faehrt ein Boot in der Bandmitte in einem anderen Ton als sein Band.
                float tmColor = band.m_IsConnector ? math.smoothstep(0f, 1f, tm) : tm;
                // V441.93 [RAMPEN-FAHRT-SPIEGEL — Drift-Herd-Disziplin]: exakt das Band-Gate.
                Color bandCol = band.m_GoodnessSE.x >= 0f
                    ? AggregateFlowJob.GradientColor(math.lerp(band.m_GoodnessSE.x, band.m_GoodnessSE.y, tmColor), m_Colorblind)
                    : Color.Lerp(band.m_ColorStart, band.m_ColorEnd, tmColor);
                Color streak = StreakTint(bandCol); // V441.31: geteilte Quelle, luminanz-adaptiv
                // V442.19 [SELBSTKORREKTUR am V442.5-Fade]: `streak.a *= enableFade` war WIRKUNGSLOS —
                // EmitPill nutzte color nur fuer RGB und schrieb das Alpha fest aus STREAK_ALPHA.
                // Der 0.4s-Einblend-Fade der Staffel existierte also nie (nur die Staffelung selbst,
                // ueber den enableFade<=0-Return oben). Jetzt laeuft der Fade ehrlich ueber den
                // neuen alphaBase-Parameter am EmitPill-Aufruf unten.
                float bandW = math.lerp(wS, wE, tm);
                // V442.1 (B1): Loft — lokale GEZEICHNETE Bandbreite am Puls-Mittelpunkt statt
                // Welt-Slot-Spannen-Lerp (die Kanten klemmen auf der MUNDBREITE).
                if (loftGeom)
                    bandW = math.distance(MathUtils.Position(loftEdgeL, tm).xz, MathUtils.Position(loftEdgeR, tm).xz);
                float width = math.min(bandW * 0.7f, PULSE_MAX_WIDTH);
                // V442.1 (B1): Loft-Boote reiten auf der Renderzeit-Mesh-Mitte; alle anderen
                // unveraendert auf der Bauzeit-Kurve.
                Bezier4x3 path = loftGeom ? loftMid : band.m_Curve;
                if (!collapsed && !band.m_IsConnector)
                {
                    int lane = streakCount % 3;
                    // V438.4 (Sweep-Fund HOCH-1): Webe-Offset ist WELT-Meter, die gezeichnete
                    // Breite bildschirmkonstant — passt Boot + Offset nicht in die gezeichnete
                    // Halbbreite, kollabiert die Bahn auf die Mitte (weaveFits, per Band).
                    if (lane != 0 && !weaveFits)
                        lane = 0;
                    if (lane == 1) path = band.m_WeaveL;
                    else if (lane == 2) path = band.m_WeaveR;
                }
                EmitPill(band, path, t0, t1, width, streak, len, warpLen, pillSegs, STREAK_ALPHA * enableFade);
                streakCount++;
            }

            // V442.32: Die Gold-Schicht (Gold-Ader + Gold-Wellen ueber 85% der Bandbreite, V442.19) ist
            // ERSATZLOS raus — die Gruene Welle ist jetzt eine eigenstaendige Wellenlinie in der Strassen-
            // mitte (EmitGreenWaveLine, nach den Booten). Baender auf Korridoren = normale Baender.
        }

        // ======================= V442.32: GW-WELLENLINIE (Renderzeit) =======================
        // Eine wellig animierte Linie je GwSegment: Stuetzstellen entlang der Kurve, Querauslenkung amp*sin(phi)
        // mit phi = k*(anchor + dir*s) - omega*t (kettenkontinuierlich, s. AssignGreenWaveAnchors); Breite
        // bildschirmkonstant (~3 px; nah Zoom-Klemme, fern Meter-Deckel — V442.36), weicher Rand (Kern hell, Rand TTE-Gruen), Wellenberge etwas
        // heller (Alpha-Modulation). Terrain je Stuetzstelle (crest-sicher), hauchduenn ueber Band-Koerper und
        // Booten (+0.05 wie die Boote, +0.01 darueber).
        // V442.33 (Selbst-Review VOR Testrunde 15):
        //   (1) [SICHER] AUSLENKUNG IN KETTEN-RICHTUNG (off *= m_Dir): 'right' kommt aus der Kurven-Tangente des
        //       Segments; an einer Naht, an der die Kette die KURVENRICHTUNG wechselt (dir = -1: a-trifft-a /
        //       d-trifft-d — an praktisch jeder Kreuzung), gilt right_j = -right_i. Die Phase war per Anker
        //       stetig, die GEOMETRIE nicht: die Linie spraenge um 2*amp (bis 6 m) auf die Spiegelseite.
        //       Mit dem Faktor gilt dir_j*right_j = dir_i*right_i => stetig (a-d-Naht: dir_j = dir_i, right gleich).
        //   (2) FERN-LOD: Amplitude blendet zwischen GW_WAVE_FADE_ZOOM0..1 aus (fern eine glatte Mittellinie).
        //   (3) ZEITBASIS modulo Wellenperiode (lambda/v; V442.36: 3 s, vorher 2 s): omega*t bei t bis 86400 s hat
        //       nur ~0.03 rad Float-Aufloesung (0.13 m Auslenkungs-Jitter); 86400 ist ein Vielfaches der Periode
        //       => kein Sprung am Tages-Wrap. (Wer LAMBDA/SPEED aendert: 86400 / (LAMBDA/SPEED) muss ganzzahlig bleiben.)
        // V442.34 (Testrunde 15, Zessons "Staebe mit Gelenken"): Raster DISTANZ-ADAPTIV (~2 px je Stuetze,
        //   GwStep/GwSegCount — Herleitung an GW_STEP_PER_DIST) + globaler Budget-Stretch (Execute-Vorpass);
        //   Colorblind-Palette (GW_LINE_*_CB).
        private static float GwStep(in GwSegment seg, float focusDist, float2 focusXZ, float stretch)
        {
            float d = math.max(focusDist, math.distance(MathUtils.Position(seg.m_Curve, 0.5f).xz, focusXZ));
            return math.clamp(d * GW_STEP_PER_DIST, GW_LINE_STEP_MIN, GW_LINE_STEP_MAX) * stretch;
        }

        private int GwSegCount(in GwSegment seg, float focusDist, float stretch)
        {
            return (int)math.clamp(seg.m_Length / GwStep(seg, focusDist, m_FocusXZ, stretch), 2f, (float)GW_LINE_SEG_MAX);
        }

        private void EmitGreenWaveLine(in GwSegment seg, float focusDist, float stretch)
        {
            float zoomRaw = m_HotspotZoomScale;
            float waveFade = 1f - math.smoothstep(GW_WAVE_FADE_ZOOM0, GW_WAVE_FADE_ZOOM1, zoomRaw); // 1 nah .. 0 fern
            int segs = GwSegCount(seg, focusDist, stretch);
            // V442.36: Nah-Klemme in der Zoom-Skala (Pixel), Fern-Deckel in Welt-Metern (halber Trunk-Deckel) —
            // Herleitung + Pixel-Tabelle an GW_LINE_HALF_W.
            float zoom = math.max(zoomRaw, GW_LINE_ZOOM_MIN);
            float hw = math.min(GW_LINE_HALF_W * zoom, GW_LINE_HALF_W_MAX);
            float amp = math.clamp(seg.m_HalfWidth * GW_WAVE_AMP_FRAC, GW_WAVE_AMP_MIN, GW_WAVE_AMP_MAX) * waveFade;
            float kWave = 2f * math.PI / GW_WAVE_LAMBDA;
            float omega = kWave * GW_WAVE_SPEED;
            float tWave = math.fmod(m_ScrollTime, GW_WAVE_LAMBDA / GW_WAVE_SPEED);
            Color coreCol = m_Colorblind ? GW_LINE_CORE_CB : GW_LINE_CORE;
            Color edgeCol = m_Colorblind ? GW_LINE_EDGE_CB : GW_LINE_EDGE;
            byte cR = (byte)(math.saturate(SrgbToLinear(coreCol.r)) * 255f + 0.5f);
            byte cG = (byte)(math.saturate(SrgbToLinear(coreCol.g)) * 255f + 0.5f);
            byte cB = (byte)(math.saturate(SrgbToLinear(coreCol.b)) * 255f + 0.5f);
            byte eR = (byte)(math.saturate(SrgbToLinear(edgeCol.r)) * 255f + 0.5f);
            byte eG = (byte)(math.saturate(SrgbToLinear(edgeCol.g)) * 255f + 0.5f);
            byte eB = (byte)(math.saturate(SrgbToLinear(edgeCol.b)) * 255f + 0.5f);
            int baseVert = m_Verts.Length;
            for (int k = 0; k <= segs; k++)
            {
                float t = (float)k / segs;
                float s = t * seg.m_Length;
                float3 p = MathUtils.Position(seg.m_Curve, t);
                float2 dir = math.normalizesafe(CurveDerivative(seg.m_Curve, t).xz, new float2(0f, 1f));
                float2 right = new float2(dir.y, -dir.x);
                float phi = kWave * (seg.m_Anchor + seg.m_Dir * s) - omega * tWave;
                // V443.46: Amplituden-Taper fuer Stern-Segmente (Node-Link, >=3-Arm-Kreuzungen).
                // Das Segment laeuft von der Arm-Kante (t=0, volle Amplitude) zum Node-Center (t=1).
                // smoothstep(1, 0.4, t) = 1.0 bei t<=0.4, sanft auf 0 bei t=1 — die Welle "laeuft ein"
                // statt mit voller Auslenkung auf andere Arme am Center zu prallen.
                float taper = seg.m_IsNodeLink ? math.smoothstep(1f, 0.4f, t) : 1f;
                float off = amp * taper * math.sin(phi) * seg.m_Dir; // V442.33 (1): Ketten-Richtung, s. Kopf
                float2 q = p.xz + right * off;
                // V443.55: Terrain an der MITTELLINIE (p) statt der Wellen-versetzten Position (q) samplen.
                // Seitliche Versetzung (off) ist ~1-2m, Terrain aendert sich kaum lateral → Fehler
                // vernachlaessigbar. Aber: stabile Positionen = bessere Cache-Coherence im HeightData-
                // Textur-Lookup (kein sin-bedingter Wobble) + spart den float3-Konstruktor pro Vertex.
                float h = TerrainUtils.SampleHeight(ref m_TerrainHeightData, p);
                float y = math.max(p.y, h) + RIBBON_LIFT + 0.06f;
                float crest = 0.5f + 0.5f * math.cos(phi); // 1 am Wellenberg
                byte aCore = (byte)(math.saturate(GW_LINE_ALPHA * (1f - GW_LINE_PULSE + GW_LINE_PULSE * crest)) * 255f + 0.5f);
                Color32 core = new Color32(cR, cG, cB, aCore);
                Color32 outer = new Color32(eR, eG, eB, 0); // Rand blendet auf 0 aus (weiche Kante)
                float hwInner = hw * 0.45f;
                m_Verts.Add(new float3(q.x + right.x * hw, y, q.y + right.y * hw));
                m_Verts.Add(new float3(q.x + right.x * hwInner, y, q.y + right.y * hwInner));
                m_Verts.Add(new float3(q.x - right.x * hwInner, y, q.y - right.y * hwInner));
                m_Verts.Add(new float3(q.x - right.x * hw, y, q.y - right.y * hw));
                m_Colors.Add(outer);
                m_Colors.Add(core);
                m_Colors.Add(core);
                m_Colors.Add(outer);
                if (k > 0)
                {
                    int v = baseVert + k * 4;
                    for (int q2 = 0; q2 < 3; q2++)
                    {
                        m_Indices.Add(v - 4 + q2); m_Indices.Add(v - 3 + q2); m_Indices.Add(v + q2);
                        m_Indices.Add(v - 3 + q2); m_Indices.Add(v + q2 + 1); m_Indices.Add(v + q2);
                    }
                }
            }
        }

        // V442.1 (B4): pillSegs = kurvenadaptive Laengs-Segmentzahl (EmitPulses, einmal pro Band).
        // V442.13 (RUECKBAU PHASE 2B): centerShiftMid-Parameter entfernt — der V439.0-Kanten-Shift
        // war ein Sankey-Profil-Wert; der einzige Aufrufer uebergab nach dem Schnitt konstant 0f.
        // V442.19: alphaBase-Parameter — vorher stand STREAK_ALPHA hart im Alpha-Pfad (color.a
        // wurde IGNORIERT, der V442.5-Staffel-Fade war dadurch wirkungslos). Aufrufer: Boote
        // (STREAK_ALPHA * enableFade); der zweite Aufrufer von damals (Gold-Wellen) ist seit V442.32 Geschichte.
        private void EmitPill(in FlowRiverInstance band, in Bezier4x3 path, float t0, float t1,
            float width, Color color, float len, float warpLen, int pillSegs, float alphaBase)
        {
            int baseVert = m_Verts.Length;
            float half = width * 0.5f;
            // V441.22 (PERF, Spiegel EmitRibbon — hier der GROESSERE Hebel): dieser Job laeuft
            // JEDEN FRAME, und der Warp-Block sass gleich ZWEIMAL drin (Terrain-Stuetzstellen +
            // k-Schleife) = ~12 Auswertungen pro Pille. Boote laufen auf ALLEN Bandtypen, also
            // auch auf saemtlichen Connectors — und die tragen per Konstruktion zero-Shift.
            // Gleicher Bit-Identitaets-Beweis wie dort: 0*a + 0*b == 0.
            bool hasWarp = math.any(band.m_WarpShiftStart != 0f) || math.any(band.m_WarpShiftEnd != 0f);
            // V440.1 (P2-terrain, BEIDE Richter-Urteile versoehnt): Terrain nur an Stuetzstellen
            // im <=8m-Raster sampeln (RIBBON_SAMPLE_STEP_MAX-Rationale: Sehnen-Sag < RIBBON_LIFT
            // selbst auf R~30m-Kuppen — die reine 2-Endpunkt-Variante war fuer 14m-Pillen crest-
            // UNsicher, Sag ~0.8m) und dazwischen linear interpolieren: 2-3 statt 9 Samples je
            // Pille, JEDEN Frame. Stuetzstellen an den ECHTEN Vertex-Positionen (inkl. Warp,
            // Richter-Bedingung) -> Fehler bleibt rein intra-segment.
            float pillLen = (t1 - t0) * len;
            int terrSegs = pillLen > 8f ? 2 : 1;
            float terr0 = 0f, terrMid = 0f, terr1 = 0f;
            for (int ts = 0; ts <= terrSegs; ts++)
            {
                float fT = (float)ts / terrSegs;
                float tT = math.lerp(t0, t1, fT);
                float sT = tT * len;
                float eT = (1f - tT) * len;
                float3 pT = MathUtils.Position(path, tT);
                if (hasWarp) // V441.22
                    pT += band.m_WarpShiftStart * (1f - math.smoothstep(0f, 1f, math.min(1f, sT / warpLen)))
                        + band.m_WarpShiftEnd * (1f - math.smoothstep(0f, 1f, math.min(1f, eT / warpLen)));
                float h = TerrainUtils.SampleHeight(ref m_TerrainHeightData, pT);
                if (ts == 0) terr0 = h; else if (ts == terrSegs) terr1 = h; else terrMid = h;
            }
            // V441.15 (Eigenpruefung des sRGB-Fixes): RGB-Linearisierung EINMAL pro Pille statt je
            // Querschnitt — 'color' ist ueber die ganze k-Schleife KONSTANT (Parameter; nur aProf/Alpha
            // variiert). BIT-IDENTISCHES Ergebnis, spart 8/9 der pow-Aufrufe in einem Job, der JEDEN
            // Frame laeuft (bei 80k-Vert-Budget ~60k -> ~7k pow/Frame). Hoisting-Praezedenz V440.1.
            byte cR = (byte)(math.saturate(SrgbToLinear(color.r)) * 255f + 0.5f);
            byte cG = (byte)(math.saturate(SrgbToLinear(color.g)) * 255f + 0.5f);
            byte cB = (byte)(math.saturate(SrgbToLinear(color.b)) * 255f + 0.5f);
            for (int k = 0; k <= pillSegs; k++)
            {
                float f = (float)k / pillSegs;
                float t = math.lerp(t0, t1, f);
                float s = t * len;
                float e = (1f - t) * len;
                float3 p = MathUtils.Position(path, t);
                // Warp wie beim Bandkoerper — Kometen bleiben AUF dem gebogenen Band.
                // V436.0: goreShift entfallen (Zentral-Entspringen — die Kurve selbst liegt
                // wieder mittig). V438.0: auch das Gore-alphaMul entfallen (Naehte sind
                // Vollfarbe-Zonen, Begruendung am EmitPulses-Gore-Block).
                if (hasWarp) // V441.22
                    p += band.m_WarpShiftStart * (1f - math.smoothstep(0f, 1f, math.min(1f, s / warpLen)))
                       + band.m_WarpShiftEnd * (1f - math.smoothstep(0f, 1f, math.min(1f, e / warpLen)));
                // V440.1: analytische Ableitung statt 2 Position-Evals (groesster Frame-Hebel,
                // -2/3 der Puls-Bezier-Last; an t=0/1 exakter als die geklemmte Differenz).
                float2 dir = math.normalizesafe(CurveDerivative(path, t).xz, new float2(0f, 1f));
                float2 right = new float2(dir.y, -dir.x);
                // Komet-Profil: Schweif (f=0) blass -> Kopf (f=1) hell, Spitze leicht weich
                float aProf = math.lerp(0.15f, 1f, math.smoothstep(0f, 1f, f));
                if (k == pillSegs)
                    aProf *= 0.85f;
                Color32 c32 = new Color32(cR, cG, cB, // V441.15: linearisierte RGB aus dem Pillen-Vorpass (s. oben)
                    (byte)(math.saturate(alphaBase * aProf) * 255f + 0.5f)); // V442.19: alphaBase statt hartem STREAK_ALPHA (s. Signatur-Kommentar)
                // V438.0: Terrain-Klammer wie beim Bandkoerper — sonst saenken Boote unter ihr
                // (an Steigungs-Nodes) gehobenes Band. +0.05 hauchduenn ueber dem Koerper.
                // V440.1: interpolierte Stuetzstellen (<=8m-Raster, s. Vorpass) statt Sample/Querschnitt.
                float terrF = terrSegs == 2
                    ? (f < 0.5f ? math.lerp(terr0, terrMid, f * 2f) : math.lerp(terrMid, terr1, f * 2f - 1f))
                    : math.lerp(terr0, terr1, f);
                float y = math.max(p.y, terrF) + RIBBON_LIFT + 0.05f;
                // V434.1: Komet-SILHOUETTE — Schweif laeuft spitz zu (smoothstep 0..0.45), Kopf
                // rundet per sqrt-Kappe aus (letzte ~22%). Ersetzt das flache Brett-Rechteck.
                float wProf = math.smoothstep(0f, 0.45f, f)
                    * math.sqrt(math.saturate((1f - f) / 0.22f));
                float hw = half * wProf;
                // V440.0 (KANTEN-FEATHERING, Spiegel Bandkoerper): 4 Verts pro Querschnitt,
                // Saum-Alpha 0 — die Kometen bekommen weiche Raender statt Brett-Kanten.
                // Saum relativ zur lokalen Silhouette gedeckelt (50%): Schweif-/Kopfspitzen
                // (hw->0) bleiben spitz, der Saum kollabiert dort mit (kein Ueberstand).
                if (m_Feather)
                {
                    float featherP = math.min(RIBBON_FEATHER * 0.5f * m_FeatherScale, hw * 0.5f); // V441.1: ungeclampte Saum-Skala
                    float innerHw = hw - featherP;
                    Color32 cEdgeP = new Color32(c32.r, c32.g, c32.b, 0);
                    m_Verts.Add(new float3(p.x + right.x * hw, y, p.z + right.y * hw));
                    m_Verts.Add(new float3(p.x + right.x * innerHw, y, p.z + right.y * innerHw));
                    m_Verts.Add(new float3(p.x - right.x * innerHw, y, p.z - right.y * innerHw));
                    m_Verts.Add(new float3(p.x - right.x * hw, y, p.z - right.y * hw));
                    m_Colors.Add(cEdgeP);
                    m_Colors.Add(c32);
                    m_Colors.Add(c32);
                    m_Colors.Add(cEdgeP);
                    if (k > 0)
                    {
                        int v = baseVert + k * 4;
                        for (int q = 0; q < 3; q++) // 3 Quer-Streifen: Saum R, Kern, Saum L
                        {
                            m_Indices.Add(v - 4 + q); m_Indices.Add(v - 3 + q); m_Indices.Add(v + q);
                            m_Indices.Add(v - 3 + q); m_Indices.Add(v + q + 1); m_Indices.Add(v + q);
                        }
                    }
                }
                else
                {
                    // V440.1 (P5-FEATHER, Richter-akzeptiert): Tier>=3 — 2-Vert-Querschnitt
                    // (der bewaehrte V429-Pfad), PFLICHT-gekoppelt mit gesenktem m_VertBudget.
                    // Harter Kometen-Rand < Ruckeln auf Hardware, die ohnehin am Limit laeuft.
                    m_Verts.Add(new float3(p.x + right.x * hw, y, p.z + right.y * hw));
                    m_Verts.Add(new float3(p.x - right.x * hw, y, p.z - right.y * hw));
                    m_Colors.Add(c32);
                    m_Colors.Add(c32);
                    if (k > 0)
                    {
                        int v = baseVert + k * 2;
                        m_Indices.Add(v - 2); m_Indices.Add(v - 1); m_Indices.Add(v);
                        m_Indices.Add(v - 1); m_Indices.Add(v + 1); m_Indices.Add(v);
                    }
                }
            }
        }
    }

}
