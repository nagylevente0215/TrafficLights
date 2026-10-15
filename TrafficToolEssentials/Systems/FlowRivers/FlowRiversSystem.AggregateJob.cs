// V441.10 (PARTIAL-SPLIT, workspace/2026-07-23/Monolith_Review_Report.md §E): AGGREGATION —
// AggregateFlowJob (Pass 2 Node-Mittel / 2.5 Dominanz / 3 Instanzen / Hotspots) + Farb-/
// Glaettungs-Helper (SmoothValue, GradientColor, ComputeMouth-/ExitDrawn, WeaveCurve).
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
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;                       // Color (nur als blittables Feld; Time.* NIE im Job)

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRiversSystem
{
    [BurstCompile]
    private struct AggregateFlowJob : IJob
    {
        public NativeList<FlowRiverInstance> m_Cache;                         // OHNE [ReadOnly] — wird beschrieben
        public NativeList<HotspotInstance> m_HotspotCache;                    // V427.7: OHNE [ReadOnly] — wird beschrieben
        public NativeList<GwSegment> m_GwSegments;                            // V442.32: GW-Wellenlinie (Back) — OHNE [ReadOnly], wird beschrieben
        [ReadOnly] public NativeList<HotspotInstance> m_HotspotPrev;          // V442.29 (Audit C1): voriger FRONT-Stand — Hysterese-Referenz; Kopier-Quelle, wenn m_HotspotRecompute=false
        public bool m_HotspotRecompute;                                       // V442.29 (Audit C1): false = Ziel-Hotspots nicht neu clustern, Prev -> Cache kopieren (Kamera-/Zoom-Rebuild ohne neue Sample-Generation)
        public NativeArray<int> m_DiagStats;                                  // V427.22 (P4): Diagnose-Netz-Ausgabe, OHNE [ReadOnly]
        // V441.47 (PRODUCTION-SAFETY): schaltet die RECHENINTENSIVEN Erhebungen (s. Iterator-
        // Feld m_DiagVerbose). Reine Zaehler laufen weiter unbedingt — nur was echte Arbeit
        // kostet, haengt hieran. Blittables bool, vom System aus Mod.IsDebugLoggingEnabled.
        public bool m_DiagVerbose;

        // V442.37 (AGG-SPLIT): Pass 1 laeuft nicht mehr hier (kein Tree-Walk mehr in diesem Job) — die Eingaben
        // sind die Kandidatenliste (Fokus-sortiert, gedeckelt) und der Ergebnis-Stream des parallelen
        // FlowIterateJob (je Item: nBands, RawBand..., nGw, GwSegment...) + die Pass-1-Diag-Segmente.
        // Design/Beweis: workspace/2026-08-19/V442_37_Agg_Split_Design.md.
        [ReadOnly] public NativeList<FlowCandidate> m_Candidates;
        [ReadOnly] public NativeStream m_Pass1;
        [ReadOnly] public NativeArray<int> m_Pass1DiagInt;
        [ReadOnly] public NativeArray<float> m_Pass1DiagFlt;
        [ReadOnly] public NativeParallelHashMap<Entity, float2> m_EdgeStats;  // V427.7: x=gesamt, y=Durchgang (VehicleSampleSystem)
        [ReadOnly] public NativeParallelHashMap<int2, float4> m_DestGrid;     // V427.7: x=Ziel-Zaehler, y=Hoehen-Summe; V442.27: z/w=Positions-Summe (exakter Schwerpunkt) — V442.29: ZELL-RELATIV, Leser via VehicleSampleSystem.DestCellPos
        [ReadOnly] public NativeArray<float> m_SampleDiag;                    // V442.26 [T10-1]: Slots 3..5 = Ziele/Grid/Mieter, V442.29: Slot 7 = OC-Ziele des letzten Sample-Zyklus (Beweiskette in die Hotspot-Logzeile)
        // (m_CullBounds: V442.37 entfallen — der Cull liegt im CandidateCollectJob; hier speiste das Feld nur den Iterator-Init.)
        [ReadOnly] public float4 m_TimeFactors;
        [ReadOnly] public FlowRiversOptions m_Options;   // V427.1
        // V443.56 (H1 Stufe 1): 19 tote Lookups ENTFERNT — Relikte des Pre-V442.37-Designs, als der
        // RiverIterator noch im AggregateJob lief. Seit dem AGG-SPLIT (V442.37) liest der Iterate-Job
        // (FlowIterateJob) die ECS-Daten; der Merge braucht nur noch Deleted/Temp/Curve fuer den
        // Hotspot-Bulge-Vorfilter (Z1529-1530). Compiler-Beweis: Build 0/0 nach Entfernung.
        [ReadOnly] public ComponentLookup<Curve> m_CurveLookup;
        [ReadOnly] public ComponentLookup<Deleted> m_DeletedLookup;
        [ReadOnly] public ComponentLookup<Temp> m_TempLookup;
        // V441.5 (ADAPTIVE POLLUTION-NORM): State-Slot [0] (persistent, Muster m_DiagStats) +
        // by-value-Input des VORIGEN Laufs (Main-Thread liest ihn beim Schedule — sicher, s. Feld).
        public NativeArray<float> m_PollutionNormState;
        public float m_PollutionNormIn;
        // V441.29: die adaptive Volumen-Norm (V441.25 Option C) ist ERSATZLOS entfallen — sie war
        // die Ursache der Verzerrung in Zessons-Test 5 (s. BlendSpeedVolume). Geblieben ist der feste
        // Anker; er braucht keinen persistenten Zustand, kein NormIn und keinen Reset-Pfad.
        public float m_VolumeCapacity; // V441.26/29: s. Iterator-Feld

        public void Execute()
        {
            m_Cache.Clear();                                                  // ERSTE Zeile (ECS-4: sonst Duplikat-Akkumulation)
            m_HotspotCache.Clear();                                           // V427.7: immer leeren — Toggle-Off raeumt so automatisch auf
            m_GwSegments.Clear();                                             // V442.32: dito — Option aus => keine Segmente
            // V427.26 (Verify-Nebenbefund): der alte Teil-Reset von m_DiagStats[0..2] entfiel — die
            // Job-Kopie am Ende von Execute() ueberschreibt ohnehin ALLE 8 Slots vollstaendig.

            // V427.6: DREI-PASS-Aggregation. Pass 1 sammelt gerichtete Roh-Baender (per-Lane);
            // Pass 2 mittelt Farbwert/Volumen an den Knoten; Pass 3 baut entity-freie Instanzen
            // mit node-geglaetteten Start/End-Werten (fliessende Uebergaenge ohne Edge-Spruenge).
            // Temp-Container leben NUR im Job (Allocator.Temp) — der persistente Cache bleibt entity-frei.
            // V427.10: auf MAX_INSTANCES vordimensioniert — EINE Temp-Allokation statt Grow-Kette
            // (Temp-Grow im Job = mehrere uebergrosse Bloecke; Vanilla-Praezedenz fuer grosse dynamische
            // Temp-Container: CriminalSystem.cs:669).
            NativeList<RawBand> rawBands = new NativeList<RawBand>(MAX_INSTANCES, Allocator.Temp);
            // ======================= V442.37 (AGG-SPLIT): MERGE DES PARALLELEN PASS 1 =======================
            // Bis V442.36 lief hier der RiverIterator selbst ueber den Quadtree (Pass 1a Nahfeld-Drittel, Pass 1b
            // Aussenring; Budgets im Iterator). Jetzt: CandidateCollectJob hat die Entities im Cull FOKUS-SORTIERT
            // und gedeckelt, FlowIterateJob hat jede PARALLEL verarbeitet und je Item in den Stream geschrieben.
            // Hier werden die Items IN FOKUS-ORDNUNG eingesammelt — das ist die Nahfeld-zuerst-Semantik von
            // V427.13, nur feiner (Distanz statt Drittel-Rechteck) — und die Budgets "ganz oder gar nicht" je Entity
            // angewendet, exakt wie die Guards im Iterator es taten:
            //   Edge : Length >= EDGE_INSTANCE_BUDGET (V427.22, Slots fuer Kreuzungen frei halten)
            //          oder Length + n > MAX_INSTANCES  => verworfen, DiagEdgeBudgetDrop++
            //   Node : Length + n > MAX_INSTANCES       => uebersprungen, DiagNodesSkippedBudget++ (C2-Guard)
            // GW-Segmente werden IMMER uebernommen (bisher fehlten hinter dem harten Deckel Baender UND Linie).
            // Der lokale RiverIterator 'iter' ist ab hier NUR noch Zaehler-Traeger (default, keine Container):
            // er sammelt die Pass-1-Diag-Summen (ImportDiagAdd) + die Merge-Zaehler, damit der Rest von Execute()
            // wortgleich bleiben kann.
            RiverIterator iter = default;
            NativeStream.Reader pass1 = m_Pass1.AsReader();
            int candCount = m_Candidates.Length;
            int bandsProduced = 0; // V442.41 (Hygiene): gwProduced entfernt — war exakt m_GwSegments.Length (kein Budget-Skip auf GW), Slot nie gelesen
            for (int ci = 0; ci < candCount; ci++)
            {
                int items = pass1.BeginForEachIndex(ci);
                if (items <= 0)
                {
                    pass1.EndForEachIndex();
                    continue;
                }
                int nb = pass1.Read<int>();
                bandsProduced += nb;
                bool isNode = m_Candidates[ci].m_IsNode != 0;
                bool take = true;
                if (!isNode)
                {
                    if (rawBands.Length >= EDGE_INSTANCE_BUDGET || rawBands.Length + nb > MAX_INSTANCES)
                    {
                        take = false;
                        iter.m_DiagEdgeBudgetDrop++;
                    }
                }
                else if (rawBands.Length + nb > MAX_INSTANCES)
                {
                    take = false;
                    iter.m_DiagNodesSkippedBudget++;
                }
                for (int k = 0; k < nb; k++)
                {
                    RawBand b = pass1.Read<RawBand>();
                    if (take)
                        rawBands.Add(b);
                }
                int ng = pass1.Read<int>();
                for (int k = 0; k < ng; k++)
                    m_GwSegments.Add(pass1.Read<GwSegment>());
                pass1.EndForEachIndex();
            }
            // Pass-1-Diag: Segmente liegen je Batch am Index des ERSTEN Items; alle anderen Segmente sind 0
            // (CandidateCollectJob nullt die Arrays) — Summe ueber alle Item-Segmente ist damit exakt.
            for (int ci = 0; ci < candCount; ci++)
                iter.ImportDiagAdd(m_Pass1DiagInt, m_Pass1DiagFlt, ci);
            m_DiagStats[DIAG_BANDS_PRODUCED] = bandsProduced; // vor Budget (Ausbeute-Kennzahl, s. System: adaptiver Cap)
            AssignGreenWaveAnchors(); // V442.32: Phase der GW-Wellenlinie kettenkontinuierlich (Segmente stehen jetzt fest)
            // V441.5 (ADAPTIVE POLLUTION-NORM): State nur im Pollution-Modus updaten (in anderen
            // Modi ist pollutionPerMeter konstant 0 und wuerde die Referenz zerstoeren). EMA 0.25
            // daempft Kamera-Schwenk-Spruenge (anderer Bildausschnitt = anderes Maximum);
            // Erstlauf (State 0) setzt direkt. seen==0 (Ansicht ganz ohne Pollution) laesst den
            // State stehen — die alte Referenz bleibt die beste bekannte Skala.
            // V441.13 (Schnittstellen-Audit S9): isfinite-Guard — ein Inf-Ausreisser waere PERMANENT
            // (lerp(Inf, x, a) bleibt Inf, die EMA koennte nie wieder heilen); dazu Anstiegs-Deckel
            // POLLUTION_NORM_RISE_CAP gegen endliche Mod-Ausreisser. Der Erstlauf bleibt bewusst
            // ungedeckelt (keine Referenz vorhanden, kein Skala-Raten) — Load resettet den State eh.
            float pollutionMaxSeen = iter.m_PollutionMaxSeen;
            if (m_Options.m_ColorMode == 2 && pollutionMaxSeen > 1e-6f && math.isfinite(pollutionMaxSeen))
            {
                float normState = m_PollutionNormState[0];
                if (normState > 1e-6f)
                    pollutionMaxSeen = math.min(pollutionMaxSeen, normState * POLLUTION_NORM_RISE_CAP);
                m_PollutionNormState[0] = normState <= 1e-6f
                    ? pollutionMaxSeen
                    : math.lerp(normState, pollutionMaxSeen, 0.25f);
            }
            // V441.29: Hier stand der EMA-Block der adaptiven Volumen-Norm (V441.25 Option C).
            // Er ist ERSATZLOS entfallen — nicht wegen eines Implementierungsfehlers, sondern
            // weil das Prinzip nicht tragen kann: er normierte auf das MAXIMUM einer nach oben
            // unbegrenzten Groesse (m_Duration waechst im Stau ohne Schranke). Ein einzelner
            // verstopfter Knoten streckte damit die Skala der ganzen Stadt (Test 5: NormEff 1651
            // bei Anker 100 -> 76% aller Baender im gruenen Anschlag). Die log-Kennlinie loest
            // das ohne globalen Bezug, also gibt es hier nichts mehr zu glaetten.
            // Der Pollution-EMA oben BLEIBT: pollutionPerMeter ist beschraenkt (Akkumulation je
            // Meter), hat keinen Vanilla-Anker zum Anhaengen, und dieselbe Ausreisser-Analyse
            // trifft auf ihn nicht zu — die Modi sind hier bewusst NICHT symmetrisch.
            // V427.22 (P4): Diagnose-Netz-Zaehler aus dem Execute()-lokalen Iterator in den persistenten
            // Job-Output kopieren (RiverIterator selbst ueberlebt den Job-Schedule-Uebergang nicht).
            m_DiagStats[0] = iter.m_DiagNodesSkippedBudget;
            m_DiagStats[1] = iter.m_DiagConnectorArmMiss;
            m_DiagStats[2] = iter.m_DiagUTurnGuardDropped;
            m_DiagStats[3] = iter.m_DiagTrimmExtreme;      // V427.23b
            m_DiagStats[7] = iter.m_DiagEdgeBudgetDrop;     // V427.23b
            m_DiagStats[8] = iter.m_DiagSplitLaneDirs;      // V441.21 (g)
            m_DiagStats[9] = iter.m_DiagPhantomLanes100;    // V441.21 (h)
            m_DiagStats[16] = iter.m_DiagLaneCurveUsed;     // V441.23 (j)
            m_DiagStats[17] = iter.m_DiagLaneCurveFallback; // V441.23 (j)
            m_DiagStats[20] = iter.m_DiagLoadSaturated;     // V441.25 (l)
            m_DiagStats[21] = iter.m_DiagLoadTotal;         // V441.25 (l)
            m_DiagStats[22] = iter.m_DiagLoadMax100;        // V441.25 (l)
            // V441.29: MITTLERE Last relativ zur Kapazitaet (x1000). Erst hier geteilt, weil
            // Summe und Zaehler beide im Iterator liegen — so kann kein Aufrufer die Bezugsgroesse
            // verwechseln. x1000 statt x100: bei ~17k Baendern und Deckel 1000 bleibt die ROHE
            // Summe sonst nahe int.MaxValue; nach der Division ist der Wertebereich harmlos.
            m_DiagStats[23] = (int)(iter.m_DiagLoadRelSum / math.max(1, iter.m_DiagLoadTotal) * 1000f);
            m_DiagStats[24] = iter.m_DiagLaneCurveSampled;  // V441.29: Teilstueck-Fit-Pfad
            // V442.20: Slot 98 war bis hierher ein Write HINTER das Array-Ende (Groesse war 98 =>
            // Indizes 0..97) — im Burst-AOT ohne Bounds-Check ein stiller Fremdspeicher-Write.
            // Array ist seit V442.31 144 gross (Allokation FlowRiversSystem.OnCreate; V451.0-Korrektur, Polish
            // B-3: hier stand stale "104" = der V442.26-Stand). Neue Slots
            // IMMER gegen die Allokationsgroesse pruefen, nicht nur gegen die Slot-Belegung.
            m_DiagStats[98] = iter.m_DiagFitResidMaxCm;     // V442.15: Fit-Residuum max (cm)
            m_DiagStats[99] = iter.m_DiagFitResidSumCm;     // V442.20: Summe (cm) fuer das Mittel
            m_DiagStats[100] = iter.m_DiagFitResidN;        // V442.20: Grundgesamtheit der Fits
            m_DiagStats[41] = iter.m_DiagLaneVisits;       // V441.39: Arbeitsmenge (Edge-Lanes)
            m_DiagStats[42] = iter.m_DiagArmLaneVisits;    // V441.41 (#4): Arbeitsmenge (Arm-Lanes/Connector-Seite)
            // V441.41 (#5): Mund/Arm ueber die UNGEFILTERTE Menge — Gegenzahl zu Slot 30.
            // V441.41 (#6): Sankey-Spreizung als MITTEL + Grundgesamtheit (Slot 29 bleibt das Max).
            // V441.41 (#1): Faecher-Sehnen-Abweichung (Max/Mittel/n) — Beleg fuer den Konsistenz-Fix.
            // V441.30: mittlere Last je Spurzahl-Klasse (x1000, wie Slot 23 — erst teilen, dann
            // skalieren, damit der Wertebereich unabhaengig von der Bandzahl harmlos bleibt).
            // Klasse ohne Baender liefert 0 und ist im Log als "-" erkennbar.
            for (int lc = 0; lc < 4; lc++)
            {
                m_DiagStats[25 + lc] = iter.m_DiagLoadCountByLanes[lc] > 0
                    ? (int)(iter.m_DiagLoadRelByLanes[lc] / iter.m_DiagLoadCountByLanes[lc] * 1000f)
                    : -1;
                // V441.41 (#2): die GRUNDGESAMTHEIT je Klasse. Sie lag bisher im Iterator und
                // wurde nie geloggt — ohne sie ist das gemessene Gefaelle (1,11/1,43/2,05/2,25)
                // nicht deutbar: besteht Klasse "4+" aus drei Autobahn-Baendern, ist ihr Mittel
                // Rauschen und kein Befund. Genau die Regel "Ein Maximum/Mittel ohne
                // Grundgesamtheit ist nicht deutbar" (CLAUDE.md), hier auf die Klassen angewandt.
                m_DiagStats[49 + lc] = iter.m_DiagLoadCountByLanes[lc];
            }
            // V441.21: Rampen-Histogramm (5 Stopps) — gefuellt in Pass 3, s. GradientColor-Aufruf.
            NativeArray<int> histo = new NativeArray<int>(9, Allocator.Temp); // V441.37: 5 -> 9 Stopps
            int aderMaxHits = 0; // V441.34: Edge-Baender am BAUZEIT-Breitendeckel (s. ADER_MAX)
            // V441.46 [WIRKUNGSNACHWEIS zu FINDING 4]: Wie weit weicht das ENDBEZOGENE Volumen
            // vom bisherigen Band-Volumen ab? Ohne diese Zahl ist nach dem Test nicht
            // entscheidbar, ob V441.43 ueberhaupt etwas bewegt hat oder ob die beiden Lane-Mengen
            // in dieser Stadt praktisch immer gleich sind (dann waere der Fix korrekt, aber
            // wirkungslos — auch das ist ein Ergebnis, nur ein anderes). x1000 wie die
            // Last-Werte; Max UND Mittel, weil ein Einzelausreisser nichts ueber die Stadt sagt.
            int fillDeltaSum = 0, fillDeltaMax = 0, fillDeltaN = 0;
            // V441.53: WIRKUNGSNACHWEIS der Zwei-Enden-Bilanz. Gemessen wird target/widthStart
            // je Joiner, x1000 — der VERJUENGUNGSFAKTOR vom eigenen Mund auf den Ziel-Anteil.
            // 1000 = das Band trug am Mund schon exakt seinen Exit-Anteil (Bilanz ausgeglichen),
            // 500 = es war am Mund doppelt so breit wie sein Anteil am Ziel-Arm.
            // V442.13 (RUECKBAU 2B): exitBal*/sideVor*/exitStufe*/colCap* entfernt — sie massen
            // ausschliesslich die geloeschten Sankey-Zweige (Bilanz/Seiten-Vorhalte/Exit-Stufe/
            // Collector-Deckel). exitMap/mouthMap-Quoten LEBEN (der Loft-Breiten-Patch liest
            // beide Maps); der V441.91-ULP-Fang (exitMissNachbar) sitzt jetzt im Loft-Miss-Zweig.
            int exitMapHit = 0, exitMapMiss = 0;
            int exitMissNachbar = 0; // V441.91: Miss-Ursachen-Fang (s. Loft-Exit-Miss-Zweig)
            int mouthMapHit = 0, mouthMapMiss = 0; // V441.95: Mouth-Map-Quote (Loft-Quell-Mund)

            // Pass 2: Node-Mittel (x = goodness-Summe, y = volume01-Summe, z = Gewicht,
            // w = WidthBasis-Summe — V427.16: Breiten-Ueberblendung an Spurzahl-Wechseln).
            // V427.9: NUR Edge-Baender speisen das Mittel — Connector-Baender wuerden doppelt zaehlen.
            NativeParallelHashMap<Entity, float4> nodeAgg =
                new NativeParallelHashMap<Entity, float4>(math.max(16, rawBands.Length * 2), Allocator.Temp);
            // V441.88: Exit-Naht-Map (Herleitung an ExitTargetDrawnWidth) — jede Edge-Richtung
            // registriert an ihrem ABFAHRTS-Anker (Curve.a; RawBands laufen in Fahrtrichtung,
            // m_StartNode ist der Abfahrts-Node) die Inputs, die Pass 3 fuer IHRE Startbreite
            // wirklich konsumiert: x = m_EndBasisStart, y = m_EndVol01Start (-1 = Sentinel),
            // z = m_Volume01 (dessen Fallback). BEWUSST im selben Loop, aber VOR dem
            // Neutral-Skip: neutrale Edges haben trotzdem Breite und Naht (Neutral betrifft
            // Farbe/Node-Mittel, nicht die Geometrie). Nur EndBasis-Faelle — ohne beruehrende
            // Lane-Enden existiert auch kein Anker, und ein SeamBasis-Ende (2-Arm-WELD-Stoss)
            // repraesentiert nicht die gezeichnete Breite -> ausgeschlossen. (V442.3: 2-Arm-
            // LOFT-Enden setzen kein seamBasis mehr und registrieren damit korrekt — genau die
            // gewuenschte Semantik: Mund-Naht ja, Weld-Stoss nein.) TryAdd = first-wins, deterministisch
            // (rawBands-Reihenfolge ist stabil); Anker verschiedener Richtungen liegen
            // fahrbahnbreit auseinander, Kollisionen sind praktisch ausgeschlossen.
            NativeParallelHashMap<int3, float3> exitEdge =
                new NativeParallelHashMap<int3, float3>(math.max(16, rawBands.Length), Allocator.Temp);
            // V441.98: arrivalW-HashMap entfernt (V441.92-Aufblaehung abgeschafft —
            // der Collector verjuengt sich jetzt selbst, keine Edge-Aufweitung mehr).
            // V441.95 [MOUTH-MAP — der V441.88-Spiegel fuer die EINLAUF-Naht]: Die ANKOMMENDE
            // Edge registriert an ihrem Ankunfts-Anker (Curve.d; RawBands laufen in Fahrt-
            // richtung) die Inputs ihrer Endbreite (m_EndBasisEnd/m_EndVol01End/m_Volume01-
            // Fallback). ComputeMouthDrawnScale konsumiert sie — der Mund rechnet damit ueber
            // EXAKT die Edge-Quelle statt der parallelen Arm-Rekonstruktion (deren Rest-
            // Divergenz das Log als FillDelta max 0,57 auswies: Arm-Scan-Volumen + Knoten-
            // Mittel-Neutral-Ebene vs. endbezogenes Edge-Volumen). Miss -> alter Weg, nie
            // schlechter (die Anker-Bitgleichheit ist hier NICHT formal bewiesen wie am Exit —
            // die MouthMap-Quote im Log macht sie messbar).
            NativeParallelHashMap<int3, float3> mouthEdge =
                new NativeParallelHashMap<int3, float3>(math.max(16, rawBands.Length), Allocator.Temp);
            for (int i = 0; i < rawBands.Length; i++)
            {
                RawBand band = rawBands[i];
                if (band.m_IsNode)
                    continue;
                if (band.m_EndBasisStart > 0.5f && band.m_SeamBasisStart <= 0.5f)
                    exitEdge.TryAdd((int3)math.round(band.m_Curve.a * 4f),
                        new float3(band.m_EndBasisStart, band.m_EndVol01Start, band.m_Volume01));
                if (band.m_EndBasisEnd > 0.5f && band.m_SeamBasisEnd <= 0.5f)
                    mouthEdge.TryAdd((int3)math.round(band.m_Curve.d * 4f),
                        new float3(band.m_EndBasisEnd, band.m_EndVol01End, band.m_Volume01)); // V441.95
                // V427.11: Neutral-Baender (keine echten Daten) duerfen die Node-Mittel nicht verwaessern
                if (band.m_IsNeutral)
                    continue;
                AddNodeSample(nodeAgg, band.m_StartNode, band.m_Goodness, band.m_Volume01, band.m_WidthBasis, band.m_SampleWeight);
                AddNodeSample(nodeAgg, band.m_EndNode, band.m_Goodness, band.m_Volume01, band.m_WidthBasis, band.m_SampleWeight);
            }

            // V427.13 Pass 2.5: Top-2-Connectors je Kreuzung markieren — sie tragen den Fluss auf
            // Planungszoom optisch DURCH die Kreuzung (schliesst die Luecke, die das Ausblenden aller
            // Connectors ab CONNECTOR_LOD_HEIGHT sonst reissen wuerde).
            NativeParallelHashMap<Entity, float2> domVol =
                new NativeParallelHashMap<Entity, float2>(64, Allocator.Temp);
            NativeParallelHashMap<Entity, int2> domIdx =
                new NativeParallelHashMap<Entity, int2>(64, Allocator.Temp);
            for (int i = 0; i < rawBands.Length; i++)
            {
                RawBand band = rawBands[i];
                if (!band.m_IsNode)
                    continue;
                // V442.13 (RUECKBAU PHASE 2B): Der V430.1/V432.0-Branch-/Joiner-Ausschluss ist
                // entfallen — seit V442.1 existieren keine Peel-/Join-Baender mehr (Loft-Baender
                // ERREICHEN beide Muender per Konstruktion), das Gate war konstant offen.
                // V427.20 (B1): Neutral-Connector-Baender tragen hier noch das Platzhalter-Volumen 0.07
                // (die Bruecken-Interpolation laeuft erst in Pass 3) — die Top-2-Auswahl waere an frisch
                // gebauten Kreuzungen willkuerlich. Fix: fuer Neutral-Baender den VERGLEICHSWERT aus dem
                // Knoten-Mittel (nodeAgg, ab Pass 2 befuellt) ziehen statt aus dem Platzhalter-Volumen.
                // RawBand.m_Volume01 selbst bleibt unveraendert (Pass 3 brueckt weiterhin selbst).
                float rankVol = band.m_IsNeutral && nodeAgg.TryGetValue(band.m_StartNode, out float4 agg)
                    ? agg.y / math.max(1f, agg.z)
                    : band.m_Volume01;
                float2 best = domVol.TryGetValue(band.m_StartNode, out float2 v) ? v : new float2(-1f, -1f);
                int2 bestIdx = domIdx.TryGetValue(band.m_StartNode, out int2 ix) ? ix : new int2(-1, -1);
                if (rankVol > best.x)
                {
                    best = new float2(rankVol, best.x);
                    bestIdx = new int2(i, bestIdx.x);
                }
                else if (rankVol > best.y)
                {
                    best.y = rankVol;
                    bestIdx.y = i;
                }
                domVol[band.m_StartNode] = best;
                domIdx[band.m_StartNode] = bestIdx;
            }
            NativeArray<int2> domWinners = domIdx.GetValueArray(Allocator.Temp);
            for (int i = 0; i < domWinners.Length; i++)
            {
                int2 ix = domWinners[i];
                if (ix.x >= 0) { RawBand b = rawBands[ix.x]; b.m_IsDominant = true; rawBands[ix.x] = b; }
                if (ix.y >= 0) { RawBand b = rawBands[ix.y]; b.m_IsDominant = true; rawBands[ix.y] = b; }
            }
            domWinners.Dispose();
            domVol.Dispose();
            domIdx.Dispose();

            // Pass 3: Instanzen mit geglaetteten Start/End-Werten
            // V442.13 (RUECKBAU PHASE 2B): rawToCache-Map entfernt — sie uebersetzte NUR die
            // Mate-Referenzen (m_PulseMateIdx/m_JoinMateIdx) der Sankey-Branches; beide Felder
            // sind mit dem Treiber gefallen.
            for (int i = 0; i < rawBands.Length && m_Cache.Length < MAX_INSTANCES; i++)
            {
                RawBand band = rawBands[i];
                float goodnessStart, goodnessEnd, volumeStart, volumeEnd;
                bool fadeStart = false, fadeEnd = false;
                if (band.m_IsNode)
                {
                    // V427.9: Connector nur zeichnen, wenn mindestens ein sichtbares Edge-Band den Node
                    // beruehrt (verhindert frei schwebende Kreuzungs-Innereien bei Tunnel/HideEmpty/Cull).
                    if (!nodeAgg.TryGetValue(band.m_StartNode, out float4 agg))
                        continue;
                    float nodeMean = agg.x / math.max(1f, agg.z);
                    if (band.m_IsNeutral)
                    {
                        // V427.15 Bruecke (Connector): Null-Daten-Abzweig (frisch gebakte Node-Lanes)
                        // erbt das Knoten-Mittel der Nachbarn statt grau — die Kreuzung bleibt EIN Fluss.
                        goodnessStart = goodnessEnd = nodeMean;
                        volumeStart = volumeEnd = agg.y / math.max(1f, agg.z);
                        band.m_IsNeutral = false;
                        band.m_Volume01 = volumeStart;
                        if (m_Options.m_ColorMode == 0)
                            band.m_Speed = math.saturate(nodeMean);
                        // V427.15: nachgeholter Filter mit den UEBERBRUECKTEN Werten (s. TryAddBand)
                        if (m_Options.m_HideEmpty && band.m_Volume01 < EMPTY_THRESHOLD)
                            continue;
                        if (m_Options.m_ProblemsOnly && band.m_Speed > PROBLEM_THRESHOLD)
                            continue;
                    }
                    else if (m_Options.m_ColorMode >= 2)
                    {
                        // Modi 2/3: V442.6 SCHLIESST den hier lange dokumentierten Naht-Step
                        // (V440.0/V441.1 "bewusst getragen — es GIBT keinen Eigenwert zum
                        // Gewichten"): Der Eigenwert existiert jetzt — der ProcessNode-Arm-Scan
                        // erhebt die Arm-EDGE-Metrik durch dieselben Formel-Quellen wie das
                        // andockende Edge-Band (PollutionGoodness/ThroughGoodnessOf) und traegt
                        // sie via m_SourceGoodness (Quell-Arm) / m_MouthSpdEnd (Ziel-Arm,
                        // EmitLoftBands: Ziel == Quelle, Metrik ungerichtet). Die smoothstep-
                        // Rampe des Bandes faehrt damit Quell-Arm-Wert -> Ziel-Arm-Wert.
                        // Sentinel -1 (keine Arm-Curve) -> Knoten-Mittel wie bisher (ehrlich).
                        goodnessStart = band.m_SourceGoodness >= 0f ? band.m_SourceGoodness : nodeMean;
                        goodnessEnd = band.m_MouthSpdEnd >= 0f ? band.m_MouthSpdEnd : nodeMean;
                        volumeStart = volumeEnd = band.m_Volume01;
                    }
                    else
                    {
                        // V427.15: fliessender Uebergang Edge -> Abzweig (Zessons: "harte Edge-Grenze
                        // ueberwinden") — der Einlauf mischt sich aus dem Knoten-Mittel, der Auslauf
                        // traegt die eigenen Abzweig-Daten. Der Strang teilt sich sichtbar im Verlauf.
                        // V427.22 (P2, H6): mit echtem Quell-Wert (m_SourceGoodness >= 0, aus dem
                        // Quell-Arm-Scan in ProcessNode) startet der Einlauf mit der TATSAECHLICHEN
                        // Herkunftsfarbe des Quell-Arms statt dem GESAMT-Kreuzungsmittel — an
                        // Kreuzungen mit stark unterschiedlichen Armen (Hauptstrasse+Nebenstrasse)
                        // faerbte das bisher faelschlich mit dem Mittel aller Arme (Trace H6). Kein
                        // Quell-Wert (-1, z.B. Einschwingphase oder ColorMode Pollution/Durchgang) ->
                        // bisheriger Knoten-Mittel-Mix bleibt unveraendert Fallback.
                        // V427.26 (W3-U3, Farbnaht-Fix): Der Quell-Arm-Wert wird jetzt EBENSO mit dem
                        // Knoten-Mittel geglaettet wie das Edge-Bandende, das an dieser Connector-Start-
                        // Naht andockt. Das Edge-Band zeigt am Node goodnessEnd = SmoothValue = (own +
                        // nodeAvg)/2 (Pass-3 SmoothValue-Aufrufe -> SmoothValue()); m_SourceGoodness ist bit-genau dieses 'own' des
                        // Quell-Arms (identischer Lane-Filter + BlendSpeedVolume). Also
                        // (sourceGoodness + nodeMean)*0.5 == der geglaettete Edge-Bandwert -> die Farbe
                        // laeuft ohne Sprung ueber die Naht (vorher: roh vs. geglaettet = sichtbarer
                        // Sprung an Haupt-/Nebenstrassen-Kreuzungen). nodeMean == nodeAvg (agg.z >= 1 an
                        // jedem realen Node, max(1,agg.z) = agg.z). Kein Quell-Wert (-1) -> bisheriger
                        // Knoten-Mittel-Mix bleibt Fallback.
                        goodnessStart = band.m_SourceGoodness >= 0f
                            ? math.lerp(nodeMean, band.m_SourceGoodness, MOUTH_COLOR_OWN_W)  // V440.0 (F4): OWN_W-Eigengewicht (V441.1: 1.0), W3-U3-identisch
                            : math.lerp(nodeMean, band.m_Goodness, MOUTH_COLOR_OWN_W);
                        goodnessEnd = band.m_Goodness;
                        // V437.0 (V435.0-VERVOLLSTAENDIGUNG, [SICHER] am Code belegt): m_MouthSpdEnd
                        // wurde in Phase C geschrieben und hier NIE gelesen — der im Feld-Kommentar
                        // versprochene Konsument fehlte komplett. Collector-Enden trugen dadurch ihre
                        // rohe Beziehungs-Goodness = der harte Farb-Cut am Exit-Mund (Zessons SS2
                        // V436.1, gruener Trunk stoesst auf orange Ader). Jetzt: Ziel-Arm-Wert,
                        // W3-U3-GESPIEGELT ((out + nodeMean)/2 — exakt die Glaettungsform der
                        // Startformel oben). Der Wert kommt MODE-AWARE aus ComputeArmSourceGoodness
                        // (Set-Punkt Phase C) — dieselbe Formel-Quelle wie m_SourceGoodness. Naht-
                        // NAEHERUNG, keine Bit-Identitaet: er misst dieselbe Verkehrsmasse wie das
                        // andockende Edge-Band, nur ueber die Beziehungs-Lanes statt die Edge-Lanes.
                        // Nur Collectors tragen >=0; Joiner/Mismatch-Trunks sind disjunkt (DstMate unten).
                        if (band.m_MouthSpdEnd >= 0f)
                            goodnessEnd = math.lerp(nodeMean, band.m_MouthSpdEnd, MOUTH_COLOR_OWN_W); // V440.0 (F4)
                        volumeStart = volumeEnd = band.m_Volume01;
                        // V442.13 (RUECKBAU PHASE 2B): Die V432.1/V437.0-MATE-KONTINUITAET
                        // (Branch-Startfarbe = Trunk-Farbe am Peel-Punkt, Joiner-Endfarbe =
                        // Collector-Farbe am Join) ist entfallen — m_SrcMateIdx/m_DstMateIdx
                        // blieben seit V442.1 auf -1 (nur der Sankey-Treiber patchte sie), beide
                        // Zweige waren beweisbar unerreichbar. Die Loft-Naht-Farbe laeuft
                        // vollstaendig ueber m_SourceGoodness/m_MouthSpdEnd (Arm-Werte, oben).
                    }
                }
                else
                {
                    if (band.m_IsNeutral)
                    {
                        // V427.15 BRUECKEN-INTERPOLATION (Zessons-Direktive "keine Workarounds"): eine
                        // datenlose Richtung (frisch gebakte Lanes, V427.14) wird aus den NACHBAR-
                        // Mitteln ihrer Endknoten ueberbrueckt — rot|Luecke|rot wird nahtlos rot;
                        // einseitige Nachbardaten laufen durch. Grau bleibt NUR, wenn KEIN Ende
                        // Nachbardaten hat (isoliertes Neubau-Netz) — dort ist grau die Wahrheit.
                        bool hasS = nodeAgg.TryGetValue(band.m_StartNode, out float4 aggS);
                        bool hasE = nodeAgg.TryGetValue(band.m_EndNode, out float4 aggE);
                        if (hasS || hasE)
                        {
                            float gS = hasS ? aggS.x / math.max(1f, aggS.z) : aggE.x / math.max(1f, aggE.z);
                            float gE = hasE ? aggE.x / math.max(1f, aggE.z) : gS;
                            float vS = hasS ? aggS.y / math.max(1f, aggS.z) : aggE.y / math.max(1f, aggE.z);
                            float vE = hasE ? aggE.y / math.max(1f, aggE.z) : vS;
                            goodnessStart = gS; goodnessEnd = gE;
                            volumeStart = vS; volumeEnd = vE;
                            band.m_IsNeutral = false; // Bruecke = vollwertiges Band (Farbe, Webe, Pulse)
                            band.m_Volume01 = (vS + vE) * 0.5f;
                            if (m_Options.m_ColorMode == 0)
                                band.m_Speed = math.saturate((gS + gE) * 0.5f);
                            // V427.15: nachgeholter Filter mit den UEBERBRUECKTEN Werten (s. TryAddBand)
                            if (m_Options.m_HideEmpty && band.m_Volume01 < EMPTY_THRESHOLD)
                                continue;
                            if (m_Options.m_ProblemsOnly && band.m_Speed > PROBLEM_THRESHOLD)
                                continue;
                        }
                        else
                        {
                            // Kein Nachbar mit Daten: Filter wie V427.11 (0.07 leer / 0.5 kein Problem)
                            if (m_Options.m_HideEmpty || m_Options.m_ProblemsOnly)
                                continue;
                            goodnessStart = goodnessEnd = band.m_Goodness;
                            volumeStart = volumeEnd = band.m_Volume01;
                        }
                    }
                    else
                    {
                        // V441.61 [JENS-BEFUND "Farbueberblendung am Bandende mal super, mal
                        // kantig" — die FARBE hatte den V441.43-Fix nie bekommen]:
                        // Im Verkehrsmenge-Modus ist der Farbwert 1 - volume01 (s. TryAddBand).
                        // Die EDGE speiste ihn aus m_Goodness = ueber ALLE Lanes der Richtung,
                        // der Connector-Mund dagegen aus m_SourceGoodness = ComputeArmSourceGoodness
                        // ueber die KNOTENBERUEHRENDEN Lanes. Zwei Mengen, ein Naht-Punkt.
                        // GENAU DIESELBE BUGKLASSE, die V441.43 fuer die BREITE geschlossen hat
                        // (dort: m_EndVol01* statt m_Volume01) — nur blieb die Farbe damals sitzen,
                        // weil sie ueber ein anderes Feld laeuft.
                        // WARUM ES MAL AUFFAELLT UND MAL NICHT (Zessons' Beobachtung, am Log belegt):
                        // FillDelta misst exakt diese Divergenz und steht bei 0,013 im MITTEL, aber
                        // max 0,541. Ohne Abbiegespuren sind beide Mengen identisch und der Sprung
                        // ist NULL; mit Teilstueck-Lanes laufen sie auseinander — bei 0,54 sind das
                        // rund fuenf Stufen der 9-stufigen Skala, also ein klar sichtbarer Farbcut.
                        // SplitLaneDirs (Log) zeigt, wie viele Richtungen betroffen sein koennen.
                        // Der endbezogene Wert existiert bereits, er wurde fuer die Farbe nur nie
                        // benutzt. Sentinel -1 faellt ehrlich auf den alten Wert zurueck.
                        // GRENZE, bewusst benannt statt kaschiert: Das gilt fuer den Verkehrsmenge-
                        // Modus (ColorMode 1), wo der Farbwert aus volume01 ABLEITBAR ist. Modus 0
                        // (Geschwindigkeit) braeuchte ein endbezogenes SPEED — der Aufrufer verwirft
                        // es heute (`out _` in BlendSpeedVolume). Das ist ein eigener, groesserer
                        // Schritt; die Modi 2/3 sind edge-global und von der Lane-Menge unabhaengig.
                        // V442.5 [SCHLIESST die oben benannte V441.61-GRENZE — Zessons-Befund
                        // Testrunde 3 "harte Farbkanten im Geschwindigkeits-Modus"]: Die End-
                        // Farbe kommt jetzt fuer BEIDE Hauptmodi aus m_EndGood01* — erhoben via
                        // ComputeArmSourceGoodness ueber die END-BERUEHRENDEN Lane-Summen, also
                        // BITGLEICH der Formel+Lane-Menge des andockenden Mund-m_SourceGoodness.
                        // Fuer Modus 1 ist das aequivalent zum bisherigen 1-m_EndVol01*-Ast
                        // (ComputeArmSourceGoodness gibt exakt 1-volume01 aus derselben
                        // BlendSpeedVolume-Kette); einzige gewollte Differenz: der Neutral-Fall
                        // ("Flow-Komponente da, Werte ~0") faellt jetzt ehrlich auf m_Goodness
                        // zurueck statt den 0.07-Platzhalter als Messwert zu lesen. Modi 2/3
                        // tragen Sentinel -1 -> m_Goodness wie bisher.
                        float gStart = band.m_EndGood01Start >= 0f ? band.m_EndGood01Start : band.m_Goodness;
                        float gEnd = band.m_EndGood01End >= 0f ? band.m_EndGood01End : band.m_Goodness;
                        goodnessStart = SmoothValue(nodeAgg, band.m_StartNode, gStart, 0);
                        goodnessEnd = SmoothValue(nodeAgg, band.m_EndNode, gEnd, 0);
                        // V428.1b [SELBSTKORREKTUR, Verifikationsrun]: Die V428.1-Voll-Adoption des
                        // Knoten-Mittels an Seams ist REVERTIERT — nodeAgg ist richtungs-GEMISCHT
                        // (beide Fahrtrichtungen speisen denselben Knoten): Rush-Hour-Fall Stau
                        // stadteinwaerts (0.1) + frei stadtauswaerts (0.9) -> Mittel 0.5 -> ein voll
                        // gestautes Segment zwischen zwei 2-Arm-Naehten haette 0.5->0.5 interpoliert
                        // = NEUTRALGELB statt Rot. Farbe darf nie luegen; 50/50 (SmoothValue) traegt
                        // denselben Mix nur zur Haelfte und bleibt der ehrliche Stand. KORREKTE
                        // nahtexakte Loesung (naechster Run, mit LOD): MATE-MATCHING — nur die beiden
                        // Naht-Partner desselben STROMS mitteln (richtungsrein), auffindbar per
                        // Positions-Hash (Weg-b-Anker sind an Durchlauf-Naehten BITGLEICH) +
                        // Tangenten-Vorzeichen als Strom-Diskriminator.
                        // V441.43 [FINDING 4]: Fill-Quelle ist jetzt das ENDBEZOGENE Volumen —
                        // dieselbe Lane-Menge, aus der auch die Basis daneben stammt und aus der
                        // der Connector-Mund seinen armVol01 bildet. Damit rechnen beide
                        // Nahtseiten ueber dieselben Lanes, und der letzte Fill-Rest der Naht
                        // schliesst per Konstruktion statt per Glaettung. Die SmoothValue-Huelle
                        // bleibt unveraendert (der damalige Sankey-Mund fuehrte m_MouthVol01 durch exakt
                        // dieselbe Funktion mit component 1 — V442.41-Hinweis: Feld und Mund-Pfad sind mit
                        // V442.13 entfallen; die Loft-Seite liest heute m_EndGood01*/m_MouthSpd*, s.
                        // RiverIterator.Loft.cs) — es wechselt ausschliesslich der EINGANG.
                        // Sentinel -1 (keine beruehrenden Lanes oder keine Flow-Daten) faellt
                        // ehrlich auf den bisherigen Wert zurueck, kein stiller Ersatzwert.
                        volumeStart = SmoothValue(nodeAgg, band.m_StartNode,
                            band.m_EndVol01Start >= 0f ? band.m_EndVol01Start : band.m_Volume01, 1);
                        volumeEnd = SmoothValue(nodeAgg, band.m_EndNode,
                            band.m_EndVol01End >= 0f ? band.m_EndVol01End : band.m_Volume01, 1);
                        // V441.46: Wirkungsnachweis — Abstand des endbezogenen Werts zum alten
                        // Band-Volumen. 0 heisst "beide Lane-Mengen identisch" (Strasse ohne
                        // Teilstuecke), grosse Werte markieren genau die Faelle, fuer die
                        // FINDING 4 gebaut wurde.
                        // V441.47: ebenfalls hinter dem Gate. Zwar deutlich billiger als FanSkew,
                        // aber es ist reine Beleg-Arbeit fuer unseren Fix — im Normalbetrieb hat
                        // sie nichts verloren. Einheitliche Regel schlaegt Einzelfall-Abwaegung.
                        if (m_DiagVerbose && band.m_EndVol01Start >= 0f)
                        {
                            int d = (int)(math.abs(band.m_EndVol01Start - band.m_Volume01) * 1000f);
                            fillDeltaSum += d; fillDeltaN++;
                            if (d > fillDeltaMax) fillDeltaMax = d;
                        }
                        if (m_DiagVerbose && band.m_EndVol01End >= 0f)
                        {
                            int d = (int)(math.abs(band.m_EndVol01End - band.m_Volume01) * 1000f);
                            fillDeltaSum += d; fillDeltaN++;
                            if (d > fillDeltaMax) fillDeltaMax = d;
                        }
                        // V428.1b [SELBSTKORREKTUR]: Volumen-Voll-Adoption ebenfalls revertiert —
                        // gleiche Richtungs-Misch-Luege wie bei goodness (Kommentar oben); Breiten-
                        // Basis bleibt seam-exakt (SeamBasis ist per Weg-b-Partner-Scan richtungsREIN).
                    }
                    // V427.20 (B2): strukturelles Fade-Signal aus der Arm-Zahl (RawBand.m_FadeStart/m_FadeEnd,
                    // von TryAddBand aus armsStart/armsEnd < 2 gesetzt) statt aus nodeAgg — Neutral-Baender
                    // speisen nodeAgg nicht, an einer frischen Kreuzung war nodeAgg leer und ALLE Enden
                    // fadeten faelschlich wie Sackgassen (V427.9-Fehlklassifikation, hier behoben).
                    fadeStart = band.m_FadeStart;
                    fadeEnd = band.m_FadeEnd;
                }

                // V427.11: Proportional-Breiten (Ader = 30-45% der Richtungs-Fahrbahn) + Neutral-Farbe
                float widthStart, widthEnd;
                // V442.13 (RUECKBAU PHASE 2B): IsNode => IsLoft — seit V442.1 erzeugt NUR noch
                // EmitLoftBands Node-Baender (TryAddBand-Kartierung: 3 Aufrufer, allein der Loft
                // uebergibt isNode=true). Die alten Sankey-Zweige (MouthBasis-Trunk, Branch-
                // Basispfad, MouthBasisEnd-Collector, DstMate-Gore-Blend) hingen an Feldern,
                // die seit dem V442.1-Treiber-Rueckbau auf ihren TryAddBand-Defaults bleiben
                // (m_MouthBasis 0, m_SrcMateIdx/-DstMateIdx -1, m_PeelBranch/m_JoinBranch false)
                // — beweisbar unerreichbar, ERSATZLOS entfernt.
                if (band.m_IsLoft)
                {
                    // ===== V442.0 (MOUTH-LOFT): Mundbreiten aus den Naht-Maps =====
                    // Bitgleiche Edge-Inputs — exakt die Ketten des Mouth-Map-Zweigs von
                    // ComputeMouthDrawnScale (Quelle) bzw. ExitTargetDrawnWidth (Ziel):
                    // endbezogenes Volumen (Sentinel -1 -> bandweites), SmoothValue am
                    // gemeinsamen Node, AderWidthRaw + Ader-Klemme. Ein Map-Miss laesst den
                    // Bauzeit-Fallback (Summe sichtbarer connWidthPre) ehrlich stehen.
                    // Die SLOT-Anteile bleiben unveraendert gueltig (relativ zur Mundbreite);
                    // alle Baender desselben Munds lesen denselben Anker-Key -> dieselbe
                    // Breite -> die Partition schliesst weiterhin exakt.
                    if (mouthEdge.TryGetValue((int3)math.round(band.m_LoftSrcAnchor * 4f), out float3 loftEmS))
                    {
                        float loftVolS = SmoothValue(nodeAgg, band.m_StartNode, loftEmS.y >= 0f ? loftEmS.y : loftEmS.z, 1);
                        band.m_LoftSrcWidth = math.clamp(AderWidthRaw(loftEmS.x, loftVolS), ADER_MIN, ADER_MAX);
                        mouthMapHit++;
                    }
                    else
                        mouthMapMiss++;
                    if (exitEdge.TryGetValue((int3)math.round(band.m_LoftDstAnchor * 4f), out float3 loftEmE))
                    {
                        float loftVolE = SmoothValue(nodeAgg, band.m_EndNode, loftEmE.y >= 0f ? loftEmE.y : loftEmE.z, 1);
                        band.m_LoftDstWidth = math.clamp(AderWidthRaw(loftEmE.x, loftVolE), ADER_MIN, ADER_MAX);
                        exitMapHit++;
                    }
                    else
                    {
                        exitMapMiss++;
                        // V441.91 [MISS-URSACHEN-FANG, in V442.13 vom geloeschten Collector-Zweig
                        // hierher verlegt — die Frage gilt fuer Loft-Anker identisch]: Ein Miss ist
                        // entweder (a) Zellgrenzen-Kipp (+-1-ULP-Anker im 0.25m-Raster anders
                        // gerundet) oder (b) eine nie registrierte Edge (EndBasis <= 0.5). NUR
                        // ZAEHLEN, NICHT NUTZEN — ein blinder Nachbar-Lookup koennte an dichten
                        // Geometrien die Breite einer FREMDEN Edge holen.
                        if (m_DiagVerbose)
                        {
                            int3 mk = (int3)math.round(band.m_LoftDstAnchor * 4f);
                            bool nachbar = false;
                            for (int dxi = -1; dxi <= 1 && !nachbar; dxi++)
                                for (int dyi = -1; dyi <= 1 && !nachbar; dyi++)
                                    for (int dzi = -1; dzi <= 1 && !nachbar; dzi++)
                                    {
                                        if (dxi == 0 && dyi == 0 && dzi == 0) continue;
                                        if (exitEdge.ContainsKey(mk + new int3(dxi, dyi, dzi))) nachbar = true;
                                    }
                            if (nachbar) exitMissNachbar++;
                        }
                    }
                    // Band-Breiten (fuer Strich-Fallback/Pulse/Malerordnung): die Slot-Spannen.
                    // Das MESH liest sie nicht — EmitLoftRibbon partitioniert die Mundbreiten
                    // selbst (zoomrichtig), damit die Buendigkeit nie an einer Einzelband-
                    // Klemme bricht.
                    widthStart = (band.m_LoftSrcSlot.y - band.m_LoftSrcSlot.x) * band.m_LoftSrcWidth;
                    widthEnd = (band.m_LoftDstSlot.y - band.m_LoftDstSlot.x) * band.m_LoftDstWidth;
                }
                else
                {
                    // V427.16 Breiten-UEBERBLENDUNG (Zessons): Spurzahl-Basis am Knoten zum Nachbar-
                    // Mittel mischen — Breitenspruenge an Edge-Grenzen blenden weich ueber.
                    // V427.31b: an 2-Arm-Seams gewinnt die GEMEINSAME Seam-Basis aus dem Weg-b-
                    // Partner-Scan (beide Naht-Seiten identisch -> Breite stetig, richtungs-REIN
                    // statt des fwd/bwd-gemischten nodeAgg-Mittels). Volumen-Faktor bleibt eigen —
                    // an einem Durchlauf-Stoss ist der Verkehr aber derselbe Strom, die Volumen
                    // beider Seiten liegen natuerlich beieinander (Erhaltung), Rest-Delta minimal.
                    // V441.29(b): DREISTUFIGE Prioritaet statt zwei.
                    //   1. Seam-Basis (2-Arm-Stoss): Partner-gemittelt, beide Naht-Seiten identisch.
                    //   2. End-Basis (V441.29): die echte Spurzahl AN DIESEM ENDE. Sie stammt aus
                    //      derselben Lane-Menge wie widthIn des Connector-Munds (identischer
                    //      EDGE_DELTA_TOUCH-Filter) -> die Breite an der Kreuzung passt per
                    //      Konstruktion, statt per Glaettung nachkorrigiert zu werden.
                    //   3. SmoothWidthBasis: nur noch echter Fallback (kein Lane-Ende beruehrt den
                    //      Node). Warum nicht mehr der Regelfall: die Glaettung zieht (eigene +
                    //      Knotenmittel)/2, aber NUR auf der Edge-Seite — der Mund rechnet roh
                    //      weiter. Bei ungleich breiten Armen ERZEUGT sie damit den Sprung, den
                    //      sie zu schliessen scheint (4-spurig an 2x 2-spurig: 13,3m gegen 16m).
                    float basisStart = band.m_SeamBasisStart > 0.5f
                        ? band.m_SeamBasisStart
                        : (band.m_EndBasisStart > 0.5f
                            ? band.m_EndBasisStart
                            : SmoothWidthBasis(nodeAgg, band.m_StartNode, band.m_WidthBasis));
                    float basisEnd = band.m_SeamBasisEnd > 0.5f
                        ? band.m_SeamBasisEnd
                        : (band.m_EndBasisEnd > 0.5f
                            ? band.m_EndBasisEnd
                            : SmoothWidthBasis(nodeAgg, band.m_EndNode, band.m_WidthBasis));
                    // V441.34: Roh-Breiten VOR dem Clamp erheben — der Bauzeit-Deckel war bisher
                    // voellig unbeobachtet. Die vorhandenen Zahlen WClampMin/WClampMax messen die
                    // GEZEICHNETEN Clamps und konnten diesen per Konstruktion nie sehen; dadurch
                    // blieb unsichtbar, dass ADER_MAX ab 4 Spuren jede Strasse gleich breit machte.
                    // V441.88: geteilte Formel-Quelle AderWidthRaw — bit-identisch zum bisherigen
                    // Inline-Ausdruck; die Exit-Naht-Map (ExitTargetDrawnWidth) rechnet die
                    // Collector-Seite mit DERSELBEN Funktion.
                    float rawStart = AderWidthRaw(basisStart, volumeStart);
                    float rawEnd = AderWidthRaw(basisEnd, volumeEnd);
                    if (rawStart > ADER_MAX || rawEnd > ADER_MAX) aderMaxHits++;
                    widthStart = math.clamp(rawStart, ADER_MIN, ADER_MAX);
                    widthEnd = math.clamp(rawEnd, ADER_MIN, ADER_MAX);
                    // V441.29b / V441.42 (VERBLEIBENDER REST DER NAHT — Ursache jetzt korrekt
                    // benannt): Die BASIS passt seit V441.29/V441.40 bitgleich zum Connector-Mund.
                    // Der FILL-Faktor nicht.
                    // [KOMMENTAR-KORREKTUR, am Code nachgeprueft] Hier stand, der Unterschied sei
                    // "geglaettet vs. roh": Edge nutze SmoothValue, "am Mund dagegen der rohe
                    // Arm-Wert armVol01". Das ist FALSCH. ComputeMouthDrawnScale fuehrte
                    // m_MouthVol01 EBENFALLS durch SmoothValue(..., 1) — beide Seiten waren
                    // (V442.41-Hinweis: beides seit dem Sankey-Rueckbau V442.13 Geschichte; der
                    // Absatz bleibt als Beleg der Symmetrie-Analyse — die Lehre "LANE-MENGE" gilt)
                    // identisch geglaettet (50/50, component 1). Wer dem alten Text folgt, sucht
                    // an einer Asymmetrie, die es nicht gibt, und dreht am falschen Ende.
                    // DIE ECHTE ASYMMETRIE IST DIE LANE-MENGE — exakt dieselbe Klasse, die
                    // V441.40 bei der BASIS geschlossen hat, nur eine Ebene tiefer:
                    //   Mund: armVol01 = aus den Arm-Lanes, gefiltert mit EDGE_DELTA_TOUCH
                    //         (nur Lanes, die den Knoten wirklich beruehren).
                    //   Edge: band.m_Volume01 = ueber ALLE Lanes der Edge-Richtung.
                    // Ohne Teilstuecke sind beide Mengen identisch und der Sprung ist exakt NULL.
                    // Mit Teilstueck-Lanes divergieren sie — und laut Log betrifft das einen
                    // erheblichen Teil des Netzes (Fit=152 von ~431 Richtungen).
                    // V441.87 [KOMMENTAR-KORREKTUR — hier stand "ROBUSTE LOESUNG (bewusst noch
                    // nicht gebaut)"; das war eine aktive Falle]: Die Loesung IST seit
                    // V441.43/V441.46 gebaut — m_EndVol01Start/End (endbezogenes Volumen der
                    // end-beruehrenden Lanes, FINDING 4) wird unten in volumeStart/volumeEnd
                    // konsumiert (SmoothValue-Zweig weiter unten in dieser Methode). Beide
                    // Nahtseiten rechnen damit ueber dieselbe Lane-Menge; FillDelta misst den
                    // verbleibenden Rest. Wer hier eine offene Baustelle liest und sie "endlich
                    // baut", baut sie DOPPELT.
                }
                Color colorStart, colorEnd;
                if (band.m_IsNeutral)
                {
                    colorStart = colorEnd = NEUTRAL_DATA_COLOR;
                }
                else
                {
                    colorStart = GradientColor(goodnessStart, m_Options.m_Colorblind);
                    colorEnd = GradientColor(goodnessEnd, m_Options.m_Colorblind);
                    // V441.21 (MESSEN STATT WAHRNEHMEN — Zessons' Frage "brauchen wir mehr Farbstufen?"):
                    // Histogramm der FINALEN Rampen-Position (genau der Wert, den GradientColor
                    // gerade konsumiert hat — nicht der Rohwert aus TryAddBand, der die Pass-3-
                    // Glaettung/Mate-Ketten noch nicht kennt). 5 Faecher = die 5 Rampen-Stopps
                    // c0..c4. Die Frage ist damit deterministisch entscheidbar: klebt alles in
                    // 1-2 Faechern, ist NICHT die Stopp-Zahl das Problem, sondern die VERTEILUNG
                    // (dann hilft nur eine andere Norm/Kennlinie, kein zusaetzlicher Stopp);
                    // liegt es breit verteilt, ist die Rampe gesund und feinere Stufung lohnt.
                    // Start- UND End-Wert zaehlen (ein Band traegt zwei Rampen-Positionen).
                    // Einteilung = NAECHSTGELEGENER Stopp (+0.5 vor dem Cast), nicht Fuenftel:
                    // GradientColor spannt die 5 Stopps ueber g*4, die Stopps liegen also bei
                    // 0/0.25/0.5/0.75/1. Nur mit dieser Rundung heisst "Fach c2" wirklich
                    // "sieht aus wie der gelbe Stopp" — eine Fuenftel-Einteilung waere gegen
                    // die Beschriftung der Zeile verschoben und wuerde sie leise luegen.
                    // V441.37: 9 Stopps -> g*8, Einteilung weiter nach NAECHSTGELEGENEM Stopp
                    // (+0.5 vor dem Cast). Nur so heisst "Fach c_k" wirklich "sieht aus wie Stopp k";
                    // eine Neuntel-Einteilung waere gegen die Rampe verschoben und wuerde die
                    // Beschriftung der Log-Zeile leise zur Luege machen.
                    histo[math.clamp((int)(math.saturate(goodnessStart) * 8f + 0.5f), 0, 8)]++;
                    histo[math.clamp((int)(math.saturate(goodnessEnd) * 8f + 0.5f), 0, 8)]++;
                }

                // V427.12: Webe-Kurven — EINMAL hier berechnet (statisch), animiert werden nur Schnitte.
                // Nur echte Edge-Baender flechten; Connectors/Becken/Neutral bleiben auf der Mittelbahn.
                Bezier4x3 weaveL = band.m_Curve, weaveR = band.m_Curve;
                if (!band.m_IsNode && !band.m_IsNeutral)
                {
                    float weaveOffset = math.min(WEAVE_OFFSET_MAX, (widthStart + widthEnd) * 0.5f * WEAVE_OFFSET_FACTOR);
                    weaveL = WeaveCurve(band.m_Curve, weaveOffset, false);
                    weaveR = WeaveCurve(band.m_Curve, weaveOffset, true);
                }

                m_Cache.Add(new FlowRiverInstance
                {
                    m_Curve = band.m_Curve,
                    m_Length = band.m_Length,
                    m_Speed = band.m_Speed,
                    m_Volume01 = band.m_Volume01,
                    m_ColorStart = colorStart,
                    m_ColorEnd = colorEnd,
                    m_WidthStart = widthStart,
                    m_WidthEnd = widthEnd,
                    m_Style = band.m_Style,
                    m_GreenWave = band.m_GreenWave,
                    m_FadeStart = fadeStart,
                    m_FadeEnd = fadeEnd,
                    m_IsConnector = band.m_IsNode,
                    m_IsDominant = band.m_IsDominant,
                    m_WeaveL = weaveL,
                    m_WeaveR = weaveR,
                    m_RoundStart = band.m_RoundStart, // V427.18 (P3)
                    m_RoundEnd = band.m_RoundEnd,
                    m_WarpShiftStart = band.m_WarpShiftStart, // V429.0
                    m_WarpShiftEnd = band.m_WarpShiftEnd,
                    m_SeamBasisStart = band.m_SeamBasisStart,
                    m_SeamBasisEnd = band.m_SeamBasisEnd,
                    // V442.13 (RUECKBAU PHASE 2B): Peel-/Join-/SlotMask-/Mate-/Collector-/GoreWidth-
                    // Kopien entfernt — die Felder existieren nicht mehr (Kartierung s. IsLoft-Block).
                    // V441.93: Sentinel-Bedingung IDENTISCH zum colorStart-Zweig oben (Bruecken-
                    // Baender haben m_IsNeutral bereits auf false und echte goodness).
                    m_GoodnessSE = band.m_IsNeutral ? new float2(-1f, -1f) : new float2(goodnessStart, goodnessEnd),
                    // V442.0 (MOUTH-LOFT): Loft-Zweig 1:1 durchreichen (Breiten oben ggf. per
                    // Naht-Map ersetzt — band ist die lokale, gepatchte Kopie).
                    m_IsLoft = band.m_IsLoft,
                    m_LoftSrcAnchor = band.m_LoftSrcAnchor,
                    m_LoftDstAnchor = band.m_LoftDstAnchor,
                    m_LoftSrcTan = band.m_LoftSrcTan,
                    m_LoftDstTan = band.m_LoftDstTan,
                    m_LoftSrcWidth = band.m_LoftSrcWidth,
                    m_LoftDstWidth = band.m_LoftDstWidth,
                    m_LoftSrcSlot = band.m_LoftSrcSlot,
                    m_LoftDstSlot = band.m_LoftDstSlot,
                });
            }
            // V441.94 [G-WELD ZUR BAUZEIT — ersetzt den V441.93-Uebergang "Weld-Baender auf
            // altem RGB-Pfad"]: Die Rampen-Fahrt (m_GoodnessSE) brauchte an Edge<->Edge-
            // Naehten einen gemeinsamen goodness-Wert, sonst zeichnen beide Partner
            // verschiedene Rampen-Farben. Die Renderzeit-Weld-Map konnte das nicht tragen
            // (float4x2 voll; und ein Mesh-seitiger Sonderpfad haette Band und Boot
            // auseinanderlaufen lassen — der PulseJob kennt keinen Weld). ROBUSTE Loesung:
            // Angleich HIER zur Bauzeit — beide Jobs lesen danach dieselbe angeglichene
            // Instanz, der SeamBasis-Ausschluss im Mesh-Farb-Gate entfaellt ersatzlos.
            // Sammeln (x = gSum, y = Registranten, z = davon mit goodness), dann im
            // bestehenden Nachlauf anwenden: alle Partner mit goodness -> beide Enden auf
            // das Mittel (Naht bitgleich); Misch-Naht (Neutral-Partner ohne g) -> das
            // goodness-Band faellt per Sentinel auf den alten Farb-Weld-Pfad zurueck
            // (heutiges Verhalten, kein neuer Sprung an Neutral-Naehten); Solo-Eintrag
            // (Partner ausserhalb des Agg-Culls, count < 1.5) -> eigener Wert bleibt
            // (Spiegel des graceful-Miss im Renderzeit-Weld). Key = EXAKT der
            // RegisterWeld-Schluessel (Anker + WarpShift, 0.25m-Raster).
            NativeParallelHashMap<int3, float3> seamG =
                new NativeParallelHashMap<int3, float3>(math.max(16, m_Cache.Length), Allocator.Temp);
            for (int ci = 0; ci < m_Cache.Length; ci++)
            {
                FlowRiverInstance inst = m_Cache[ci];
                if (inst.m_IsConnector)
                    continue; // Seams existieren nur an Edge-Baendern (RegisterWeld-Spiegel)
                if (inst.m_SeamBasisStart > 0.5f)
                    SeamGoodnessAdd(seamG, inst.m_Curve.a + inst.m_WarpShiftStart, inst.m_GoodnessSE.x);
                if (inst.m_SeamBasisEnd > 0.5f)
                    SeamGoodnessAdd(seamG, inst.m_Curve.d + inst.m_WarpShiftEnd, inst.m_GoodnessSE.y);
            }
            for (int ci = 0; ci < m_Cache.Length; ci++)
            {
                FlowRiverInstance inst = m_Cache[ci];
                bool changed = false;
                // V441.94: Seam-goodness anwenden (Herleitung oben). Reihenfolge: erst Start,
                // dann Ende — kippt der Start das Band auf Sentinel, ist das Ende obsolet.
                if (!inst.m_IsConnector && inst.m_GoodnessSE.x >= 0f && inst.m_SeamBasisStart > 0.5f
                    && seamG.TryGetValue((int3)math.round((inst.m_Curve.a + inst.m_WarpShiftStart) * 4f), out float3 sgS)
                    && sgS.y >= 1.5f)
                {
                    if (sgS.z >= sgS.y - 0.5f) inst.m_GoodnessSE.x = sgS.x / sgS.z;
                    else inst.m_GoodnessSE = new float2(-1f, -1f);
                    changed = true;
                }
                if (!inst.m_IsConnector && inst.m_GoodnessSE.x >= 0f && inst.m_SeamBasisEnd > 0.5f
                    && seamG.TryGetValue((int3)math.round((inst.m_Curve.d + inst.m_WarpShiftEnd) * 4f), out float3 sgE)
                    && sgE.y >= 1.5f)
                {
                    if (sgE.z >= sgE.y - 0.5f) inst.m_GoodnessSE.y = sgE.x / sgE.z;
                    else inst.m_GoodnessSE = new float2(-1f, -1f);
                    changed = true;
                }
                // V442.13 (RUECKBAU PHASE 2B): JoinMateIdx-Uebersetzung entfallen (Feld weg).
                if (changed)
                    m_Cache[ci] = inst;
            }
            seamG.Dispose();    // V441.94: nach dem Nachlauf — er liest die Map
            // V441.21: Histogramm in den persistenten Diag-Output (Slots 11..15 = Rampenstopps
            // c0 "Stillstand" .. c4 "frei"). NACH der Pass-3-Schleife, davor ist es unvollstaendig.
            // V441.37: 9 Faecher. Slots 11..15 waren belegt, 16..19 gehoeren LaneCurve/FitCurve —
            // deshalb ein neuer zusammenhaengender Block ab 32 statt einer Umnummerierung
            // (die haette jede bestehende Slot-Referenz angefasst, fuer null Gewinn).
            for (int h = 0; h < 9; h++)
                m_DiagStats[32 + h] = histo[h];
            histo.Dispose();
            m_DiagStats[31] = aderMaxHits; // V441.34: Edge-Baender am Bauzeit-Breitendeckel
            // V441.46: Wirkungsnachweis FINDING 4 (Mittel/Max/n, x1000).
            m_DiagStats[54] = fillDeltaN > 0 ? fillDeltaSum / fillDeltaN : -1;
            m_DiagStats[55] = fillDeltaMax;
            m_DiagStats[56] = fillDeltaN;
            // V441.53 (Zwei-Enden-Bilanz): Mittel / staerkste Korrektur / Grundgesamtheit.
            // Min statt Max, weil die Bilanz Joiner VERSCHMAELERT — der interessante Extremfall
            // V442.13 (RUECKBAU 2B): Slots 58/59/60 (Exit-Bilanz), 78 (Seiten-Vorhalte),
            // 81/82/83 (Exit-Stufe), 85/86 (Collector-Deckel) entfallen — sie massen die
            // geloeschten Sankey-Zweige. Slots bleiben unbelegt (KEINE Umnummerierung —
            // Log-Historie-Vergleichbarkeit schlaegt Lueckenlosigkeit).
            m_DiagStats[79] = exitMapHit;      // V441.88: Exit-Naht-Map Treffer (Loft-Ziel-Mund)
            m_DiagStats[80] = exitMapMiss;     // V441.88: Fallback auf Bauzeit-Mundbreite
            m_DiagStats[84] = exitMissNachbar; // V441.91: davon mit belegter Nachbar-Zelle (= ULP-Kipp-Kandidat)
            m_DiagStats[87] = mouthMapHit;     // V441.95: Mouth-Map Treffer (Loft-Quell-Mund)
            m_DiagStats[88] = mouthMapMiss;    // V441.95: Fallback auf Bauzeit-Mundbreite
            m_DiagStats[93] = iter.m_DiagLaneDevSum;    // V441.104: Lane-Abweichung Summe cm
            m_DiagStats[4] = iter.m_DiagPassLoftSeen;   // V442.6 [1b]: Pass-Through-Loft-Quote
            m_DiagStats[5] = iter.m_DiagPassLoftHit;
            m_DiagStats[94] = iter.m_DiagLaneDevN;      // V441.104: Lane-Abweichung Zaehler
            m_DiagStats[95] = iter.m_DiagLoftDegen;     // V442.8 [2]: degenerierte Anker-Sehnen (Gerade statt Bogen)
            m_DiagStats[96] = iter.m_DiagLoftBands;     // V442.8 [2]: Grundgesamtheit (Bau-VERSUCHE vor TryAddBand, s. Feld-Kommentar)
            // V442.12 (Logging-Vollstaendigkeit): GW-Band-Zahl — der V442.9-Mesh-Umbau und die
            // V442.6-Ketten-Korridore brauchen ein x/y im Log ("wie viele Baender sind gold?");
            // ohne Grundgesamtheit waere die Korridor-Deutung blind (Max-ohne-Basis-Bugklasse).
            int gwBands = 0;
            for (int gi = 0; gi < m_Cache.Length; gi++)
                if (m_Cache[gi].m_GreenWave) gwBands++;
            m_DiagStats[97] = gwBands;

            rawBands.Dispose();
            nodeAgg.Dispose();
            exitEdge.Dispose(); // V441.88
            mouthEdge.Dispose(); // V441.95

            // V442.29 (Struktur, finaler Run): die Ziel-Hotspot-Clusterung lebt seit V427.7 als
            // Anhang dieser Methode — jetzt in BuildHotspots() ausgelagert (reine Verschiebung,
            // Verhalten identisch; liest nur Job-Felder). Execute() = Band-Aggregation, dann Hotspots.
            BuildHotspots();
        }

        // ======================= V442.32: GW-WELLENLINIE — PHASEN-ANKER (Ketten-Traversal) =======================
        // Die Welle ist phi(s) = k*(anchor + dir*s) - omega*t je Segment. Damit Phase UND Laufrichtung an jedem
        // gemeinsamen Endpunkt zweier Segmente stetig sind (Edge-Mitte, Node-Grenze, Node-Mitte — alle Punkte
        // werden bit-identisch aus denselben Formeln erzeugt), werden die Segmente ueber ihre Endpunkte
        // verkettet und per Tiefensuche belegt: Nachbar j am Punkt P von Segment i erbt
        //   dir_j = dir_i * (P ist i.d ? +1 : -1) * (P ist j.a ? +1 : -1)
        //   anchor_j = phi_i(P) - dir_j * s_j(P)          (s_j(P) = 0 bzw. len_j)
        // Verzweigung: gleiche Phase am Knoten (Baum => eindeutig, reihenfolge-unabhaengig); Ring: eine Naht.
        // V442.33 (Selbst-Review, zwei Befunde am Code):
        //   (a) WELT-STABILE WURZEL. Vorher war die Wurzel jeder Komponente das erste unbesuchte Segment der
        //       LISTE — und die Liste entsteht in Quadtree-Reihenfolge mit Pass 1a = KAMERAZENTRIERTES Nahfeld
        //       (V442.37: jetzt Fokus-sortiert — weiterhin kamerazentriert, der Grund besteht unveraendert):
        //       jeder Kamera-Rebuild konnte eine andere Wurzel waehlen => Phasen-Nullpunkt UND Laufrichtung der
        //       ganzen Kette kippten sichtbar (dieselbe Klasse wie das V442.5-Boot-Flackern am Cache-Index).
        //       Jetzt: erst Komponente einsammeln, dann Wurzel = Segment mit dem lexikografisch kleinsten
        //       Endpunkt-Paar (0.5 m-Raster, welt-fest), Laufrichtung vom kleineren zum groesseren Endpunkt,
        //       Nullpunkt am kleineren. Kippt nur noch, wenn ein noch "kleineres" Stueck neu in den Cull kommt.
        //   (b) TOLERANZ-VERKETTUNG: Nachbarn in den 3x3 Nachbarzellen mit Endpunkt-Abstand <= GW_ANCHOR_TOL
        //       statt exakt derselben Zelle — ein Punkt an einer Zellgrenze oder ein verworfenes Stummelstueck
        //       (< 0.5 m, AddGwSegment) trennt die Kette nicht mehr.
        // V443.38 (RICHTUNGSANZEIGE): Die welt-stabile Wurzel-Richtung aus (a) gilt nur noch OHNE Richtungs-
        //   Hints (0s-Korridore). Tragen Segmente einen Hint aus den Sync-Offsets (m_DirHint), bestimmt er
        //   Wurzel und Laufrichtung, und widersprechende Nachbarn bilden Teil-Ketten (s. Block (2)/(3)).
        // Kosten O(9n) fuer beide Traversals, n = Segmente (Hunderte bis wenige Tausend).
        private void AssignGreenWaveAnchors()
        {
            int n = m_GwSegments.Length;
            if (n == 0)
                return;
            float tol2 = GW_ANCHOR_TOL * GW_ANCHOR_TOL;
            NativeParallelMultiHashMap<int2, int> byPoint = new NativeParallelMultiHashMap<int2, int>(n * 2, Allocator.Temp);
            for (int i = 0; i < n; i++)
            {
                GwSegment s = m_GwSegments[i];
                byPoint.Add(GwSnap(s.m_Curve.a), i);
                byPoint.Add(GwSnap(s.m_Curve.d), i);
            }
            NativeArray<bool> seen = new NativeArray<bool>(n, Allocator.Temp);     // Komponenten-Sammlung
            NativeArray<bool> assigned = new NativeArray<bool>(n, Allocator.Temp); // Anker-Traversal
            NativeList<int> stack = new NativeList<int>(n, Allocator.Temp);
            NativeList<int> members = new NativeList<int>(n, Allocator.Temp);
            for (int s0 = 0; s0 < n; s0++)
            {
                if (seen[s0])
                    continue;
                // (1) Komponente einsammeln (nur Zusammenhang)
                members.Clear();
                seen[s0] = true;
                stack.Add(s0);
                while (stack.Length > 0)
                {
                    int i = stack[stack.Length - 1];
                    stack.RemoveAt(stack.Length - 1);
                    members.Add(i);
                    GwSegment si = m_GwSegments[i];
                    for (int end = 0; end < 2; end++)
                    {
                        float3 pt = end == 0 ? si.m_Curve.a : si.m_Curve.d;
                        int2 c0 = GwSnap(pt);
                        for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (!byPoint.TryGetFirstValue(c0 + new int2(dx, dz), out int j, out NativeParallelMultiHashMapIterator<int2> it))
                                continue;
                            do
                            {
                                if (seen[j])
                                    continue;
                                GwSegment sj = m_GwSegments[j];
                                if (math.distancesq(sj.m_Curve.a, pt) > tol2 && math.distancesq(sj.m_Curve.d, pt) > tol2)
                                    continue;
                                seen[j] = true;
                                stack.Add(j);
                            } while (byPoint.TryGetNextValue(out j, ref it));
                        }
                    }
                }
                // (2) Wurzel(n) + (3) Anker-Traversal.
                // V443.38 (RICHTUNGSANZEIGE, GW-Dashboard): Segmente tragen einen Richtungs-Hint aus den
                // Sync-Offsets (m_DirHint, RiverIterator.GwEdgeGroup) — die Welle soll von der Referenz
                // (0 s) zu steigenden Offsets laufen. Zwei Aenderungen gegenueber V442.33, beide OHNE Hints
                // bit-identisch zum bisherigen Verhalten (dann laeuft genau EINE Runde mit der alten Wurzel):
                //   (a) WURZEL-VORRANG: unter den noch unbelegten Mitgliedern zuerst die MIT Hint (welt-
                //       stabil kleinstes Endpunkt-Paar), sonst wie bisher das kleinste Paar. Richtung = Hint;
                //       ohne Hint vom kleineren zum groesseren Endpunkt. Nullpunkt am Laufrichtungs-Start
                //       (= am kleineren Endpunkt, wenn kein Hint — exakt die alte Formel).
                //   (b) TEIL-KETTEN: ein Nachbar, dessen Hint der VERERBTEN Richtung widerspricht (nicht-
                //       monotone Offsets, z.B. die Kreuzung mit dem hoechsten Offset in der Mitte), wird
                //       NICHT angeschlossen und bekommt in der naechsten Runde eine eigene Wurzel — dort
                //       kehrt die Welle physikalisch um; ein Phasensprung an genau dieser Stelle ist die
                //       ehrliche Darstellung. Die Schleife laeuft, bis jedes Mitglied belegt ist.
                // Nachgerechnet (A 0 s - N ampellos - B 10 s): Edge-Segmente beider Edges Hint +1 in
                // Fahrtrichtung A->B, Node-Link-Segmente am N erben widerspruchsfrei (p_e1->Mitte +1,
                // p_e2->Mitte -1 = Mitte->p_e2 in Laufrichtung); am Ampel-Node A laeuft Mitte->p_e1.
                while (true)
                {
                    int root = -1;
                    bool rootHasHint = false;
                    int2 rootLo = default, rootHi = default;
                    bool rootAIsLo = false;
                    for (int m = 0; m < members.Length; m++)
                    {
                        int cand = members[m];
                        if (assigned[cand])
                            continue;
                        bool candHint = m_GwSegments[cand].m_DirHint != 0f;
                        GwSegKey(m_GwSegments[cand], out int2 lo, out int2 hi, out bool aIsLo);
                        bool better = root < 0
                            || (candHint && !rootHasHint)
                            || (candHint == rootHasHint && (GwKeyLess(lo, rootLo) || (lo.Equals(rootLo) && GwKeyLess(hi, rootHi))));
                        if (better)
                        {
                            root = cand; rootHasHint = candHint; rootLo = lo; rootHi = hi; rootAIsLo = aIsLo;
                        }
                    }
                    if (root < 0)
                        break; // alle Mitglieder belegt
                    GwSegment r = m_GwSegments[root];
                    r.m_Dir = rootHasHint ? r.m_DirHint : (rootAIsLo ? 1f : -1f); // Hint gewinnt; sonst kleiner -> groesser Endpunkt
                    r.m_Anchor = r.m_Dir > 0f ? 0f : r.m_Length;                  // Nullpunkt am Laufrichtungs-Start
                    m_GwSegments[root] = r;
                    assigned[root] = true;
                    stack.Add(root);
                    while (stack.Length > 0)
                    {
                        int i = stack[stack.Length - 1];
                        stack.RemoveAt(stack.Length - 1);
                        GwSegment si = m_GwSegments[i];
                        for (int end = 0; end < 2; end++)
                        {
                            float3 pt = end == 0 ? si.m_Curve.a : si.m_Curve.d;
                            float phiAt = end == 0 ? si.m_Anchor : si.m_Anchor + si.m_Dir * si.m_Length;
                            float endSign = end == 0 ? -1f : 1f;
                            int2 c0 = GwSnap(pt);
                            for (int dz = -1; dz <= 1; dz++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if (!byPoint.TryGetFirstValue(c0 + new int2(dx, dz), out int j, out NativeParallelMultiHashMapIterator<int2> it))
                                    continue;
                                do
                                {
                                    if (assigned[j])
                                        continue;
                                    GwSegment sj = m_GwSegments[j];
                                    float dA = math.distancesq(sj.m_Curve.a, pt), dD = math.distancesq(sj.m_Curve.d, pt);
                                    if (dA > tol2 && dD > tol2)
                                        continue;
                                    bool jAtA = dA <= dD;
                                    float dirJ = si.m_Dir * endSign * (jAtA ? 1f : -1f);
                                    if (sj.m_DirHint != 0f && sj.m_DirHint != dirJ)
                                        continue; // V443.38 (b): Hint-Konflikt — eigene Wurzel in der naechsten Runde
                                    float sJ = jAtA ? 0f : sj.m_Length;
                                    sj.m_Dir = dirJ;
                                    sj.m_Anchor = phiAt - dirJ * sJ;
                                    m_GwSegments[j] = sj;
                                    assigned[j] = true;
                                    stack.Add(j);
                                } while (byPoint.TryGetNextValue(out j, ref it));
                            }
                        }
                    }
                }
            }
            members.Dispose();
            stack.Dispose();
            assigned.Dispose();
            seen.Dispose();
            byPoint.Dispose();
        }

        // V442.33: lexikografische Ordnung auf dem 0.5 m-Raster (x, dann z) — welt-fest, rebuild-stabil.
        private static bool GwKeyLess(int2 a, int2 b)
        {
            return a.x < b.x || (a.x == b.x && a.y < b.y);
        }

        // V442.33: Endpunkt-Paar eines Segments geordnet (lo <= hi); aIsLo = Kurvenanfang ist der kleinere Punkt.
        private static void GwSegKey(in GwSegment s, out int2 lo, out int2 hi, out bool aIsLo)
        {
            int2 ka = GwSnap(s.m_Curve.a), kd = GwSnap(s.m_Curve.d);
            aIsLo = !GwKeyLess(kd, ka);
            lo = aIsLo ? ka : kd;
            hi = aIsLo ? kd : ka;
        }

        private static int2 GwSnap(float3 p)
        {
            return (int2)math.floor(p.xz * GW_ANCHOR_SNAP);
        }

        // V442.29 (Struktur): ZIEL-HOTSPOTS — Watershed-Clusterung aus dem DestGrid des
        // VehicleSampleSystem, Huellen, Union-Kennzahlen; schreibt m_HotspotCache (Back) und die
        // Diag-Slots 102..106/108/112/140 (V442.31: Kalib-/Beweiszahl-Slots ausgebaut, s. Nullungsblock).
        // Ohne m_HotspotRecompute wird der vorige Front-Stand kopiert.
        // V442.30: liest KEIN Band mehr (Beulen aus EdgeStats + Edge-Kurve, kamera-frei) — die
        // Reihenfolge nach der Band-Aggregation ist damit nur noch Struktur, keine Datenabhaengigkeit.
        private void BuildHotspots()
        {
            // V427.7 (Option C): Ziel-Hotspots aus dem DestGrid. Kein Bounds-Cull: Ziele liegen
            // oft ausserhalb des aktuellen Sichtfelds.
            // V442.19 (Zessons Testrunde 7 [5]): CLUSTER statt Einzelzellen — ein Industriegebiet
            // wird EINE Flaeche statt vieler 64m-Spots; ein Punkt-Magnet bleibt kompakt.
            // (V442.27: Cluster = zusammenhaengende Bebauung per Flood-Fill — V442.29: per
            // WATERSHED, s. Block unten; der greedy Schwerpunkt-Kreis von V442.19 ist Geschichte.)
            // V442.26 [T10-1] (Zessons Testrunde 10 [1], FLAECHEN-FAIRE KANDIDATEN): Der
            // Top-48-EINZELZELL-Schnitt ist RAUS — er war der wahre Grund fuer "nur
            // Einzel-Assets bekommen Wolken" (Testrunden 8-10, drei Anlaeufe): ein Asset
            // buendelt sein GESAMTES Aufkommen auf 1 Pivot = 1 Zelle (immer Top-K), ein
            // zoned-Gebiet verteilt dieselbe Masse auf zig Gebaeude-Pivots in je eigene
            // 64m-Zellen — jede einzeln zu schwach, solange stadtweit 48 staerkere
            // Punkt-Zellen existieren. BEIDE V442.25-Fixes griffen deshalb ins Leere: die
            // Mieter-Aufloesung brachte die Masse ins GRID (richtig und noetig), aber nie
            // in die CLUSTER; die flaechen-faire Signifikanz sass eine Ebene ZU SPAET
            // (sie urteilte nur ueber Schnitt-Ueberlebende). Jetzt:
            //   (1) ALLE belegten Zellen sind Kandidaten (kein Mengen-Schnitt mehr);
            //   (2) sie werden in absteigender 3x3-KERNEL-Score-Ordnung (Zelle + 8 Nachbarn)
            //       verarbeitet: ein Gebietskern tritt mit seinem OERTLICHEN Aufkommen gegen
            //       die Asset-Zelle an, nicht mit seiner Einzelzelle (Bias-Faktor ~16 -> ~2);
            //       (V442.29: die Ordnung ist jetzt die WATERSHED-Reihenfolge, nicht mehr die
            //       Konkurrenz um 24 Gruendungs-Plaetze — Cluster sind unbegrenzt.)
            //   (3) Cluster-MASSE/-Schwerpunkt speisen sich weiter aus ROH-Zellmassen
            //       (der Kernel bestimmt nur die Reihenfolge — sonst zaehlte Nachbar-
            //       masse mehrfach). Signifikanz, Relativ-Filter und weight01 urteilen damit
            //       erstmals ueber die VOLLE Gebietsmasse.
            // Kosten (V442.29): 8 Grid-Lookups je belegte Zelle (Kernel) + Sort (n log n) +
            // Watershed 8 Rang-Lookups je Zelle + Pass 2 O(n) + Huelle 24 Sektoren x Member
            // je gezeichneter Wolke + Bulge-Vorfilter O(Baender) + Overlap O(24²) — einstellige
            // ms auch bei grossen Staedten, async im Rebuild-Job und NUR bei m_HotspotRecompute
            // (Recompute-Gate, s. FlowRiversSystem: neue Sample-Generation UND >= 2s).
            if (m_Options.m_ShowHotspots && m_HotspotRecompute)
            {
                // Beweiskette + Zaehler-Hygiene VOR dem Grid-Gate: auch bei leerem Grid
                // zeigt die Logzeile dann ehrliche Nullen statt Stale-Werten des Vorlaufs.
                // (V442.29: nur bei ECHTEM Lauf — ein Kopier-Lauf laesst die Zahlen des
                // letzten echten Laufs stehen, sie beschreiben ja genau den kopierten Stand.)
                m_DiagStats[102] = (int)m_SampleDiag[3]; // Fahrzeuge mit Ziel (letzter Sample-Vollzyklus)
                m_DiagStats[103] = (int)m_SampleDiag[4]; // davon ins DestGrid geschrieben
                m_DiagStats[104] = (int)m_SampleDiag[5]; // davon via Mieter->Gebaeude aufgeloest
                m_DiagStats[112] = (int)m_SampleDiag[7]; // V442.29: davon OC-Ziele (112 < Allokation 144)
                m_DiagStats[DIAG_HOTSPOT_CELLS] = 0;    // 105: belegte Grid-Zellen (setzt der Block unten; PRODUKTIV: Badge-State 3 "keine Haeufung")
                m_DiagStats[106] = 0; // Gesamt-Zielmasse (setzt der Block unten)
                m_DiagStats[108] = 0; // Peaks = Watershed-Cluster nach Absorption (setzt der Block unten)
                m_DiagStats[DIAG_HOTSPOT_ACCEPTED] = 0; // 140: akzeptierte Cluster vor dem Zeichen-Deckel (setzt der Block unten; PRODUKTIV: Badge "n+", V442.31)
                // V442.31 LOG-RUECKBAU (Zessons: "nur behalten, was in Production als Debug-Log nuetzt"):
                // die Kalib-Slots 115..142 (ausser 140) und die Beweiszahlen 101/107/109/110/111/113/114
                // (Overlap/Rausch/Form/Absorbiert/Zugeordnet/Ketten/Capped) sind mit dem Testrunde-14-Log
                // ABGESCHLOSSEN — jede Konstante ist dort mit Zahl belegt (workspace/2026-08-19/
                // V442_30_Testrunde14_Auswertung.md). Bleibt: die Sample-Kette (102-104/112), Zellen/
                // Masse/Peaks/Akzeptiert (Trichter "warum sehe ich nichts?") — das, was ein Forum-Log
                // beantworten muss.
            }
            // V442.28 (Eigen-Runde, SEMANTIK-LUECKE RUECKSCHAU): Ziel-Hotspots kennen nur LIVE-
            // Daten (DestGrid = letzte Minuten). Im Rueckschau-Modus (TimeMode != 0: Slider-
            // Stunde oder Vanilla-Bucket) zeigen die Baender eine ANDERE Tageszeit — Live-Wolken
            // darueber waeren eine falsch beschriftete Aussage ("um 8 Uhr wollen alle hierhin",
            // gemessen jetzt). Deshalb nur im Live-Modus gebaut; das Panel dimmt die Kachel und
            // erklaert es (FR_TT_HotspotsRetro). Zukunftsoption: DestGrid-Historie in den
            // Vanilla-Zeitfenstern (dann faellt dieses Gate).
            if (m_Options.m_ShowHotspots && m_Options.m_TimeMode == 0 && !m_HotspotRecompute)
            {
                // V442.29 (Audit C1): KEIN neuer Cluster-Lauf — der vorige Front-Stand wird
                // 1:1 uebernommen (Kamera-/Zoom-Rebuild ohne neue Sample-Generation, oder
                // < RECOMPUTE_S seit dem letzten Lauf). Wolken stehen still, waehrend die
                // Baender neu gebacken werden. (V442.30: auch die Beulen sind jetzt kamera-frei —
                // die Kopie ist in jeder Hinsicht derselbe Stand, s. BULGE_DENS_FULL.)
                for (int h = 0; h < m_HotspotPrev.Length; h++)
                    m_HotspotCache.Add(m_HotspotPrev[h]);
            }
            else if (m_Options.m_ShowHotspots && m_Options.m_TimeMode == 0 && !m_DestGrid.IsEmpty)
            {
                NativeKeyValueArrays<int2, float4> cells = m_DestGrid.GetKeyValueArrays(Allocator.Temp);
                // V442.26: Kandidaten-Liste (Index + Roh-Masse + Kernel-Score). Das Stadtmittel
                // (Signifikanz-Nenner) laeuft in derselben Schleife mit.
                NativeArray<HotspotRankEntry> cand = new NativeArray<HotspotRankEntry>(cells.Length, Allocator.Temp);
                int candCount = 0;
                float totalMass = 0f;
                for (int i = 0; i < cells.Length; i++)
                {
                    float count = cells.Values[i].x;
                    if (count <= 0f)
                        continue;
                    totalMass += count;
                    int2 key = cells.Keys[i];
                    float score = count;
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0)
                                continue;
                            if (m_DestGrid.TryGetValue(key + new int2(dx, dz), out float4 nb))
                                score += nb.x;
                        }
                    cand[candCount++] = new HotspotRankEntry { m_Index = i, m_Mass = count, m_Key = score };
                }
                int occupiedCells = candCount;
                m_DiagStats[DIAG_HOTSPOT_CELLS] = occupiedCells;
                m_DiagStats[106] = (int)totalMass;
                // Voll-Sortierung absteigend nach Kernel-Score (Comparer-Struct in Burst-IJobs =
                // Vanilla-Muster, z.B. NaturalResourceSystem.cs:203). Unbelegte Default-Eintraege
                // (Score 0) sortieren hinter jede echte Zelle (Score > 0) — die Watershed-Schleife
                // unten laeuft deshalb schlicht bis candCount. V442.29: Sekundaerschluessel
                // Zell-Index (deterministische Reihenfolge auch bei Score-Gleichstand).
                cand.Sort(new HotspotRankComparer());

                // ============ V442.29 (Audit A1-A3): WATERSHED-CLUSTERUNG ============
                // (Herleitung an HOTSPOT_REACH / HOTSPOT_PROMINENCE / MAX_HOTSPOTS.)
                // Rang-Map: Zelle -> Rang im sortierten cand (Rang r ist "hoeher" als jeder
                // Rang > r). Zellen werden in Rang-Ordnung verarbeitet; alle bereits
                // zugeordneten Nachbarn haben damit einen Score >= dem eigenen.
                NativeParallelHashMap<int2, int> rank = new NativeParallelHashMap<int2, int>(math.max(1, candCount), Allocator.Temp);
                for (int r = 0; r < candCount; r++)
                    rank.TryAdd(cells.Keys[cand[r].m_Index], r);
                // Cluster-Arrays: Obergrenze candCount (jede Zelle koennte ein Peak sein).
                NativeArray<int> cellCluster = new NativeArray<int>(math.max(1, candCount), Allocator.Temp);      // Rang -> Cluster (vor Absorption)
                NativeArray<float2> clPeakXZ = new NativeArray<float2>(math.max(1, candCount), Allocator.Temp);   // Peak-Zellmitte
                NativeArray<float> clPeakScore = new NativeArray<float>(math.max(1, candCount), Allocator.Temp);  // Kernel-Score des Peaks
                NativeArray<float> clBestSaddle = new NativeArray<float>(math.max(1, candCount), Allocator.Temp); // hoechster Sattel zu einem STAERKEREN Nachbar-Peak in ABSORB_DIST
                NativeArray<int> clBestNb = new NativeArray<int>(math.max(1, candCount), Allocator.Temp);         // ... und wer das ist (-1 = keiner)
                NativeArray<int> clParent = new NativeArray<int>(math.max(1, candCount), Allocator.Temp);         // Union-Find (Absorption)
                int clusterCount = 0;
                for (int r = 0; r < candCount; r++)
                {
                    int2 cell = cells.Keys[cand[r].m_Index];
                    float score = cand[r].m_Key;
                    float2 cellXZ = VehicleSampleSystem.CellToWorldXZ(cell);
                    // (a) Steilster Anstieg unter den ERREICHBAREN Nachbarn: der bereits zugeordnete
                    //     Nachbar mit dem hoechsten Score, dessen Cluster-Peak <= HOTSPOT_REACH liegt.
                    int best = -1;
                    float bestScore = -1f;
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0)
                                continue;
                            if (!rank.TryGetValue(cell + new int2(dx, dz), out int rn) || rn >= r)
                                continue; // unbelegt oder noch nicht zugeordnet (niedriger)
                            int c = cellCluster[rn];
                            if (math.distance(cellXZ, clPeakXZ[c]) > HOTSPOT_REACH)
                                continue; // Peak ausser Reichweite: kein Beitritt (Ketten-Wache)
                            float ns = cand[rn].m_Key;
                            if (ns > bestScore || (ns == bestScore && c < best))
                            {
                                bestScore = ns;
                                best = c;
                            }
                        }
                    int k;
                    if (best >= 0)
                        k = best;
                    else
                    {
                        // Lokales Maximum (kein hoeherer Nachbar) ODER alle hoeheren Nachbarn
                        // gehoeren zu Peaks ausser Reichweite (Sekundaer-Peak = naechste Kachel
                        // eines grossen Gebiets).
                        k = clusterCount++;
                        clPeakXZ[k] = cellXZ;
                        clPeakScore[k] = score;
                        clBestSaddle[k] = -1f;
                        clBestNb[k] = -1;
                        clParent[k] = k;
                    }
                    cellCluster[r] = k;
                    // (b) Sattel-Tracking fuer die Prominenz-Absorption: jede Kante zu einem
                    //     zugeordneten Nachbarn eines ANDEREN Clusters hat die Sattelhoehe dieser
                    //     (niedrigeren) Zelle; in Rang-Ordnung ist die erste gesehene Kante die
                    //     hoechste — bestSaddle = max ohne Extra-Vergleich. Fuer den SCHWAECHEREN
                    //     der beiden Peaks (kleinerer Score, bei Gleichstand hoeherer Cluster-
                    //     Index) — und nur bei Peak-Abstand <= ABSORB_DIST (Rausch-Peak am Hang).
                    for (int dz = -1; dz <= 1; dz++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            if (dx == 0 && dz == 0)
                                continue;
                            if (!rank.TryGetValue(cell + new int2(dx, dz), out int rn) || rn >= r)
                                continue;
                            int j = cellCluster[rn];
                            if (j == k)
                                continue;
                            bool jWeaker = clPeakScore[j] < clPeakScore[k] || (clPeakScore[j] == clPeakScore[k] && j > k);
                            int weak = jWeaker ? j : k;
                            int strong = jWeaker ? k : j;
                            if (math.distance(clPeakXZ[weak], clPeakXZ[strong]) > HOTSPOT_ABSORB_DIST)
                                continue;
                            if (score > clBestSaddle[weak])
                            {
                                clBestSaddle[weak] = score;
                                clBestNb[weak] = strong;
                            }
                        }
                }
                // (c) Absorption: Prominenz = Peak - Sattel < PROMINENCE x Peak => in den staerkeren
                //     Nachbarn (Union-Find; die Relation ist azyklisch: strong hat strikt hoeheren
                //     Score oder gleichen Score mit kleinerem Index).
                // V442.30 (Pre-Test-Selbstpruefung, KETTEN-WACHE): Cluster-Indizes sind in Gruendungs-
                //     reihenfolge = absteigender Peak-Score vergeben (die Gruendungszelle wird in Rang-
                //     Ordnung verarbeitet); strong hat damit IMMER den kleineren Index als weak und ist
                //     in dieser aufsteigenden Schleife schon entschieden => FindRoot(strong) ist final.
                //     Die Distanz-Wache gilt jetzt gegen den ROOT-Peak (nicht nur gegen den direkten
                //     Aufnehmer): eine Kette A<-B<-C bleibt erlaubt, solange C's Peak innerhalb
                //     ABSORB_DIST von A liegt — damit liegen ALLE Zellen eines finalen Clusters per
                //     Konstruktion <= REACH + ABSORB_DIST vom Root-Peak (das ist die Herleitung von
                //     HOTSPOT_RADIUS_MAX; ohne diese Wache waere sie bei Ketten falsch gewesen), und
                //     ein Innenstadt-Plateau kann nicht zu EINEM Riesencluster durchwachsen (bleibt
                //     in Kacheln <= 2x ABSORB_DIST, Union-Rendering fuegt sie im Bild zusammen).
                //     (Beweiszahl Ketten= — Absorptionen ueber einen selbst absorbierten Aufnehmer — war
                //     in Testrunde 14 durchgehend 0 und ist seit V442.31 ausgebaut; KettenAbgelehnt 1-6/Lauf
                //     zeigte, dass die Root-Wache real greift.)
                // (V442.31: die Beweiszahlen Absorbiert/Ketten/Prominenz-Histogramm/KettenAbgelehnt sind
                //  mit dem Testrunde-14-Log abgeschlossen — Absorbiert 27-34, Ketten 0, P=0.35 an keiner
                //  Kante (78% der Kandidaten < 0.20) — und ausgebaut; die Schleife ist unveraendert.)
                for (int c = 0; c < clusterCount; c++)
                {
                    if (clBestNb[c] < 0)
                        continue;
                    if (clPeakScore[c] - clBestSaddle[c] >= HOTSPOT_PROMINENCE * clPeakScore[c])
                        continue; // prominent genug: eigener Peak
                    int strong = clBestNb[c];
                    int root = FindRoot(clParent, strong);
                    if (math.distance(clPeakXZ[c], clPeakXZ[root]) > HOTSPOT_ABSORB_DIST)
                        continue; // Root ausser Reichweite: Kette wuerde die Huellen-Wache sprengen
                    clParent[c] = root;
                }
                // (d) Finale, kompakte Cluster-IDs (Roots) + Counting-Sort der Zellen nach Cluster.
                NativeArray<int> clFinal = new NativeArray<int>(math.max(1, clusterCount), Allocator.Temp);
                int finalCount = 0;
                for (int c = 0; c < clusterCount; c++)
                    clFinal[c] = -1;
                for (int c = 0; c < clusterCount; c++)
                    if (FindRoot(clParent, c) == c)
                        clFinal[c] = finalCount++;
                for (int c = 0; c < clusterCount; c++)
                    clFinal[c] = clFinal[FindRoot(clParent, c)];
                m_DiagStats[108] = finalCount; // Peaks= (Log; 108 < Allokation 144)
                NativeArray<int> fcStart = new NativeArray<int>(math.max(1, finalCount + 1), Allocator.Temp);
                for (int r = 0; r < candCount; r++)
                    fcStart[clFinal[cellCluster[r]] + 1]++;
                for (int c = 0; c < finalCount; c++)
                    fcStart[c + 1] += fcStart[c];
                NativeArray<int> fcFill = new NativeArray<int>(math.max(1, finalCount), Allocator.Temp);
                for (int c = 0; c < finalCount; c++)
                    fcFill[c] = fcStart[c];
                NativeArray<int> memberRank = new NativeArray<int>(math.max(1, candCount), Allocator.Temp);
                NativeArray<float> fcAnchor = new NativeArray<float>(math.max(1, finalCount), Allocator.Temp); // staerkste Member-Zellmasse (V442.24-Review)
                for (int r = 0; r < candCount; r++)
                {
                    int fc = clFinal[cellCluster[r]];
                    memberRank[fcFill[fc]++] = r;
                    fcAnchor[fc] = math.max(fcAnchor[fc], cand[r].m_Mass);
                }

                // PASS 2: Akkus aus den Membern >= HOTSPOT_NEIGHBOR_MIN x Anker (Rausch-Zellen
                // sind Bruecken im Watershed, verduennen aber weder Dichte noch Kern).
                // V442.28 (KERN-PLATZIERUNG — Zessons' Frage "wo ist der Kern in jedem Fall?"):
                // der KERN ist der MASSE²-gewichtete Schwerpunkt. Der lineare Schwerpunkt zog
                // den Kern eines Assets mit Umfeld sichtbar neben das Asset (Bahnhof 100 + 5
                // Nachbarzellen a 15: ~40% des Umfeld-Abstands verschoben); mit m² dominieren
                // starke Zellen (~10%), waehrend gleichmaessige Gebiete exakt mittig bleiben.
                // Zellen tragen Summen (count, ySum, zell-relative xz-Summen): m²-Gewicht x
                // Zellmittel = count² x Mittel (Mittel via DestCellPos), Nenner = Summe count².
                NativeArray<float> fcMass = new NativeArray<float>(math.max(1, finalCount), Allocator.Temp);
                NativeArray<int> fcCells = new NativeArray<int>(math.max(1, finalCount), Allocator.Temp);
                NativeArray<float3> fcCore = new NativeArray<float3>(math.max(1, finalCount), Allocator.Temp);
                for (int c = 0; c < finalCount; c++)
                {
                    float thresh = fcAnchor[c] * HOTSPOT_NEIGHBOR_MIN;
                    float mass = 0f;
                    int cnt = 0;
                    float3 acc2 = float3.zero;
                    float w2 = 0f;
                    for (int m = fcStart[c]; m < fcStart[c + 1]; m++)
                    {
                        HotspotRankEntry cc = cand[memberRank[m]];
                        float4 cell = cells.Values[cc.m_Index];
                        if (cell.x < thresh)
                            continue; // Rausch-Zelle im Einzugsgebiet (V442.31: Zaehler Rausch= ausgebaut)
                        float2 pos = VehicleSampleSystem.DestCellPos(cells.Keys[cc.m_Index], cell);
                        float meanY = cell.y / cell.x;
                        mass += cell.x;
                        cnt++;
                        acc2 += cell.x * cell.x * new float3(pos.x, meanY, pos.y);
                        w2 += cell.x * cell.x;
                    }
                    fcMass[c] = mass;
                    fcCells[c] = cnt;
                    fcCore[c] = acc2 / math.max(1e-3f, w2);
                }

                // V442.29 (Audit C1, HYSTERESE): Referenz auf den vorigen Front-Stand — ein Cluster,
                // dessen Kern in einer vorigen Wolke liegt (dist < HYST_NEAR x deren Radius), ist "schon
                // da": weichere Schwellen + Kern-Gleiten (Herleitung an HOTSPOT_HYST_*).
                NativeArray<int> fcPrev = new NativeArray<int>(math.max(1, finalCount), Allocator.Temp);
                for (int c = 0; c < finalCount; c++)
                {
                    fcPrev[c] = -1;
                    float bestD = float.MaxValue;
                    for (int h = 0; h < m_HotspotPrev.Length; h++)
                    {
                        float d = math.distance(fcCore[c].xz, m_HotspotPrev[h].m_Position.xz);
                        if (d < m_HotspotPrev[h].m_Radius * HOTSPOT_HYST_NEAR && d < bestD)
                        {
                            bestD = d;
                            fcPrev[c] = h;
                        }
                    }
                }

                // V442.19-Polish [B] (Skalierungs-Pruefstand): SIGNIFIKANZ gegen das Stadt-
                // mittel — der Cluster muss je Zelle HOTSPOT_SIGNIFICANCE-mal dichter sein
                // als der Durchschnitt aller belegten Zellen. Uniforme Riesenstadt (jeder
                // Ort ist irgendwem Ziel): Top-Zellen ~ Mittel => KEIN Cluster erscheint
                // (ehrlich: es gibt keine Anomalie); echter Magnet (Bahnhof, Stadion):
                // weit drueber => erscheint. Der Relativ-Filter darunter (HOTSPOT_MIN_WEIGHT,
                // V442.26: 5% statt 15% — Zwei-Deckel-Aufloesung, s. Konstante) faengt nur
                // noch Winzlinge unter den Signifikanten.
                // V442.24-Review (Norm-Verzerrungs-Fix): Signifikanz als VORPASS, maxMass nur
                // ueber die BESTANDENEN — vorher normierte ein insignifikanter Riesen-Klumpen
                // alle echten Hotspots herunter. Die Referenz einer Relativ-Norm darf nur
                // sein, was selbst die Aufnahme-Kriterien erfuellt.
                // V442.25 [T9-3b] (FLAECHEN-FAIRE SIGNIFIKANZ): Faktor faellt linear von 3
                // (Einzelzelle) auf den Floor 1.5 (ab ~11 Zellen) — ausgedehnte
                // zusammenhaengende Gebiete beweisen sich auch durch ihre Ausdehnung.
                // [ANNAHME] Kennlinie, kalibrierbar.
                float maxMass = 0f;
                float avgCellMass = totalMass / math.max(1, occupiedCells);
                NativeArray<bool> fcSig = new NativeArray<bool>(math.max(1, finalCount), Allocator.Temp);
                for (int c = 0; c < finalCount; c++)
                {
                    float sigFactor = math.max(1.5f, HOTSPOT_SIGNIFICANCE - 0.15f * (fcCells[c] - 1));
                    if (fcPrev[c] >= 0)
                        sigFactor *= HOTSPOT_HYST_SIG;
                    bool significant = fcCells[c] > 0 && fcMass[c] >= avgCellMass * fcCells[c] * sigFactor;
                    fcSig[c] = significant;
                    if (significant)
                        maxMass = math.max(maxMass, fcMass[c]);
                }
                // Relativ-Filter + ZEICHEN-Deckel: die Bestandenen absteigend nach Masse
                // (Hysterese-Bonus HYST_RANK fuer "schon da"), die ersten MAX_HOTSPOTS werden
                // gezeichnet. Cache-Reihenfolge = diese Ordnung (Index 0 = staerkste Wolke;
                // der Union-Test im PulseJob nutzt sie nicht, die Kerne bleiben alle sichtbar).
                NativeList<HotspotRankEntry> accepted = new NativeList<HotspotRankEntry>(math.max(1, finalCount), Allocator.Temp);
                for (int c = 0; c < finalCount; c++)
                {
                    if (!fcSig[c])
                        continue;
                    float weight01 = fcMass[c] / math.max(1f, maxMass);
                    float minW = fcPrev[c] >= 0 ? HOTSPOT_MIN_WEIGHT * HOTSPOT_HYST_MIN : HOTSPOT_MIN_WEIGHT;
                    if (weight01 < minW)
                        continue;
                    // Zeichen-Auswahl-Eintrag: m_Index = Cluster, m_Mass = Masse, m_Key = Rang-
                    // Schluessel (Comparer sortiert absteigend nach m_Key, dann aufsteigend nach m_Index).
                    accepted.Add(new HotspotRankEntry
                    {
                        m_Index = c,
                        m_Mass = fcMass[c],
                        m_Key = fcMass[c] * (fcPrev[c] >= 0 ? HOTSPOT_HYST_RANK : 1f),
                    });
                }
                accepted.Sort(new HotspotRankComparer());
                // V442.31: Zeichen-Deckel = User-Slider (1..MAX_HOTSPOTS, Snapshot by-value; der Clamp
                // hier ist die zweite Wache — der Setter clampt bereits). MAX_HOTSPOTS bleibt die harte
                // Bitmasken-Grenze des Union-Renderings.
                int drawnCount = math.min(accepted.Length, math.clamp(m_Options.m_HotspotLimit, 1, MAX_HOTSPOTS));
                m_DiagStats[DIAG_HOTSPOT_ACCEPTED] = accepted.Length; // 140: Akzeptiert= (Log) + PRODUKTIV (V442.31): Deckel-Flag des Kachel-Badges "n+" (FlowRiversSystem Swap-Block liest ihn); < Allokation 144
                NativeArray<bool> fcDrawn = new NativeArray<bool>(math.max(1, finalCount), Allocator.Temp);
                for (int i = 0; i < drawnCount; i++)
                    fcDrawn[accepted[i].m_Index] = true;

                // V442.29 (Audit D1): BULGE-VORFILTER — Mitten/Enden der belasteten Strassen
                // EINMAL je Lauf (statt Bezier-Eval x Strassen x Hotspots).
                // V442.30 (KAMERA-FREI, Herleitung an BULGE_DENS_FULL): Quelle ist m_EdgeStats
                // (VehicleSampleSystem, alle Fahrzeuge, kein Cull, kein Budget) + die Edge-Kurve
                // aus dem Lookup — nicht mehr m_Cache (gecullt UND budget-gedeckelt, Log-Beweis
                // EdgeBudgetDrops bei Weit-Zoom). Reihenfolge der Wachen nach Kosten: Absolut-
                // Filter (kein Lookup) -> Bounds-Vorfilter gegen die gezeichneten Kerne -> Deleted/
                // Temp/Curve-Lookup -> Dichte-Kennlinie -> NaN-Wache. EdgeStats-Keys sind Entities
                // vergangener Zyklen (Decay-Nachklang): eine inzwischen geloeschte oder umgebaute
                // Edge faellt am Deleted-/Curve-Lookup raus — Entity traegt Index UND Version, ein
                // Nachfolger auf demselben Index ist eine ANDERE Entity und wird nie verwechselt.
                // Node-Eintraege (Road-Nodes zaehlen ebenfalls, s. SampleSliceJob) haben keine
                // Curve => raus.
                // V442.30: gezeichnete Kerne EINMAL vorberechnen (inkl. Hysterese-Gleiten, V442.29
                // HYST_CORE) — Formel-Quelle fuer den Bounds-Vorfilter hier UND die Huellen-Schleife
                // unten (vorher stand der Lerp nur dort; ein Vorfilter am ungelerpten Kern haette
                // am aeussersten Fensterrand Kandidaten verlieren koennen).
                NativeArray<float3> drawnCore = new NativeArray<float3>(math.max(1, drawnCount), Allocator.Temp);
                for (int i = 0; i < drawnCount; i++)
                {
                    int c = accepted[i].m_Index;
                    float3 core = fcCore[c]; // V442.28: m²-Kern (x, Hoehe, z)
                    if (fcPrev[c] >= 0)
                        core = math.lerp(m_HotspotPrev[fcPrev[c]].m_Position, core, HOTSPOT_HYST_CORE); // V442.29: Kern gleitet
                    drawnCore[i] = core;
                }
                NativeList<BulgeBand> bulgeBands = new NativeList<BulgeBand>(256, Allocator.Temp);
                float2 bulgeMin = new float2(float.MaxValue), bulgeMax = new float2(float.MinValue);
                for (int i = 0; i < drawnCount; i++)
                {
                    float2 k = drawnCore[i].xz;
                    bulgeMin = math.min(bulgeMin, k);
                    bulgeMax = math.max(bulgeMax, k);
                }
                float bulgeWindow = HOTSPOT_RADIUS_MAX * BULGE_REACH; // groesstes Suchfenster einer Wolke
                bulgeMin -= bulgeWindow;
                bulgeMax += bulgeWindow;
                if (drawnCount > 0)
                {
                    // (V442.31: der Kalib-Trichter Edges/>=Abs/Fenster/>=Last + Roh-Dichte-Histogramm ist
                    //  mit dem Testrunde-14-Log abgeschlossen — >=Last 22% der Fenster-Strassen, Saettigung
                    //  3%, maxDens ~2x DENS_FULL, Amp avg 58-81% — und ausgebaut; die Schleife ist unveraendert.)
                    NativeKeyValueArrays<Entity, float2> edgeStats = m_EdgeStats.GetKeyValueArrays(Allocator.Temp);
                    for (int e = 0; e < edgeStats.Length; e++)
                    {
                        float cycles = edgeStats.Values[e].x;
                        if (cycles < BULGE_MIN_ABS)
                            continue; // ~1 Fahrzeug: kann keine belastete Strasse sein — kein Lookup
                        Entity edge = edgeStats.Keys[e];
                        if (m_DeletedLookup.HasComponent(edge) || m_TempLookup.HasComponent(edge)
                            || !m_CurveLookup.TryGetComponent(edge, out Curve ec))
                            continue;
                        float2 mid = MathUtils.Position(ec.m_Bezier, 0.5f).xz;
                        if (!math.all(math.isfinite(mid)) || math.any(mid < bulgeMin) || math.any(mid > bulgeMax))
                            continue; // NaN-Wache + ausserhalb jedes Suchfensters
                        float dens = cycles / math.max(BULGE_LEN_FLOOR, ec.m_Length); // Zyklen/m (roh)
                        float load01 = math.saturate(dens / BULGE_DENS_FULL);
                        if (load01 < BULGE_MIN_LOAD)
                            continue;
                        float2 pa = ec.m_Bezier.a.xz, pd = ec.m_Bezier.d.xz;
                        if (!math.all(math.isfinite(pa)) || !math.all(math.isfinite(pd)))
                            continue; // NaN-Wache (V442.24) einmal hier statt je Hotspot — Mitte UND Enden
                        bulgeBands.Add(new BulgeBand { m_Mid = mid, m_A = pa, m_D = pd, m_Load01 = load01 });
                    }
                    edgeStats.Dispose();
                }
                // V442.29 (Audit D2): Sektor-Richtungen einmal (kein Trig je Zelle in AddCellToProfile).
                NativeArray<float2> sectorDir = new NativeArray<float2>(HOTSPOT_SECTORS, Allocator.Temp);
                for (int s = 0; s < HOTSPOT_SECTORS; s++)
                {
                    float ang = (s + 0.5f) * (2f * math.PI / HOTSPOT_SECTORS);
                    sectorDir[s] = new float2(math.cos(ang), math.sin(ang));
                }

                for (int i = 0; i < drawnCount; i++)
                {
                    int c = accepted[i].m_Index;
                    float weight01 = fcMass[c] / math.max(1f, maxMass);
                    float3 core = drawnCore[i]; // V442.28 m²-Kern + V442.29 Hysterese-Gleiten (V442.30: einmal oben berechnet)
                    float thresh = fcAnchor[c] * HOTSPOT_NEIGHBOR_MIN;
                    // V442.28 GEBIETS-HUELLE (Herleitung an HOTSPOT_SECTORS): Radialprofil um den
                    // Kern aus (a) den Member-Zellen >= Schwelle und (b) Zellen im 7x7-Fenster
                    // innerhalb der Reichweite, die KEINER GEZEICHNETEN Fremd-Wolke gehoeren —
                    // V442.29 (Audit A2): die Wache greift nur noch gegen gezeichnete Fremd-
                    // Cluster (jenseits des Flusses, eigenes Gebiet); Zellen VERWORFENER Cluster
                    // (Rand-Splitter, insignifikante Nachbarn) sind Bebauung dieses Gebiets und
                    // duerfen die Huelle tragen — vorher endete die Wolke abrupt an ihnen.
                    FixedList128Bytes<float> prof = default;
                    prof.Length = HOTSPOT_SECTORS;
                    for (int m = fcStart[c]; m < fcStart[c + 1]; m++)
                    {
                        HotspotRankEntry cc = cand[memberRank[m]];
                        float4 cell = cells.Values[cc.m_Index];
                        if (cell.x < thresh)
                            continue;
                        AddCellToProfile(ref prof, core.xz, VehicleSampleSystem.DestCellPos(cells.Keys[cc.m_Index], cell), sectorDir);
                    }
                    int2 ccell = (int2)math.floor(core.xz / VehicleSampleSystem.DEST_CELL_SIZE);
                    for (int dz = -3; dz <= 3; dz++)
                        for (int dx = -3; dx <= 3; dx++)
                        {
                            int2 cellIdx = ccell + new int2(dx, dz);
                            if (!rank.TryGetValue(cellIdx, out int rn))
                                continue; // unbelegt
                            int fc = clFinal[cellCluster[rn]];
                            if (fc == c || fcDrawn[fc])
                                continue; // Member (schon drin) oder gezeichnete Fremd-Wolke (bleibt draussen)
                            float4 wc = cells.Values[cand[rn].m_Index];
                            if (wc.x < thresh)
                                continue;
                            float2 wp = VehicleSampleSystem.DestCellPos(cellIdx, wc);
                            if (math.distance(wp, core.xz) > HOTSPOT_REACH)
                                continue;
                            AddCellToProfile(ref prof, core.xz, wp, sectorDir);
                        }
                    // Glaettung 1: Einzel-Einbrueche zwischen zwei Sektoren schliessen (eine
                    // konkave Zacke der Breite EINES Sektors ist Raster-Artefakt, keine Form).
                    FixedList128Bytes<float> profRaw = prof;
                    for (int s = 0; s < HOTSPOT_SECTORS; s++)
                    {
                        float l = profRaw[(s + HOTSPOT_SECTORS - 1) % HOTSPOT_SECTORS];
                        float rr = profRaw[(s + 1) % HOTSPOT_SECTORS];
                        prof[s] = math.max(profRaw[s], math.min(l, rr));
                    }
                    // Glaettung 2 (V442.29, Audit B4): Steigungs-Lipschitz nach oben (Herleitung
                    // an HOTSPOT_SLOPE_KEEP) — Nadeln werden Schultern, Deckung bleibt.
                    for (int round = 0; round < HOTSPOT_SECTORS; round++)
                    {
                        bool changed = false;
                        for (int s = 0; s < HOTSPOT_SECTORS; s++)
                        {
                            float l = prof[(s + HOTSPOT_SECTORS - 1) % HOTSPOT_SECTORS];
                            float rr = prof[(s + 1) % HOTSPOT_SECTORS];
                            float v = math.max(prof[s], HOTSPOT_SLOPE_KEEP * math.max(l, rr));
                            if (v > prof[s])
                            {
                                prof[s] = v;
                                changed = true;
                            }
                        }
                        if (!changed)
                            break;
                    }
                    // Radius je Sektor (V442.29, Audit B3): Bebauungs-Reichweite + Saum x Masse-
                    // Wachstum (V442.24: R ~ sqrt(Masse) — jetzt nur auf den Saum), gedeckelt.
                    // m_Radius = Maximum (Bulge-Fenster, Hysterese-Referenz, Log).
                    float massGain = 0.75f + 0.75f * math.sqrt(weight01);
                    float radius = 0f;
                    for (int s = 0; s < HOTSPOT_SECTORS; s++)
                    {
                        // (V442.31: Capped=/Form= ausgebaut — T14: Capped 0/n in jeder Zeile, maxR 354-394 < 492.)
                        float rs = math.min(prof[s] + HOTSPOT_RADIUS_BASE * massGain, HOTSPOT_RADIUS_MAX);
                        prof[s] = rs;
                        radius = math.max(radius, rs);
                    }
                    // V442.24 (Zessons-Idee): Zufahrts-Beulen zu den staerksten belasteten
                    // Baendern im Umfeld — aus dem Vorfilter oben, keine neue Erhebung.
                    FindHotspotBulges(core.xz, radius, bulgeBands, out float4 bulgeA, out float4 bulgeB);
                    m_HotspotCache.Add(new HotspotInstance
                    {
                        m_Position = core,
                        m_Weight01 = weight01,
                        m_Radius = radius,
                        m_Profile = prof,
                        m_BulgeA = bulgeA,
                        m_BulgeB = bulgeB,
                    });
                }
                // (V442.31: Form%/Zugeordnet/Overlap-Zaehlung ausgebaut — reine Beweiszahlen der Testrunden
                //  9-14; das Union-Rendering im PulseJob hat seine eigene Nachbar-Maske und ist unbetroffen.)

                sectorDir.Dispose();
                bulgeBands.Dispose();
                drawnCore.Dispose(); // V442.30
                fcDrawn.Dispose();
                accepted.Dispose();
                fcSig.Dispose();
                fcPrev.Dispose();
                fcCore.Dispose();
                fcCells.Dispose();
                fcMass.Dispose();
                fcAnchor.Dispose();
                memberRank.Dispose();
                fcFill.Dispose();
                fcStart.Dispose();
                clFinal.Dispose();
                clParent.Dispose();
                clBestNb.Dispose();
                clBestSaddle.Dispose();
                clPeakScore.Dispose();
                clPeakXZ.Dispose();
                cellCluster.Dispose();
                rank.Dispose();
                cand.Dispose();
                cells.Dispose();
            }
        }

        // V442.29 (Audit A3): Union-Find-Wurzel mit Pfad-Halbierung (Absorptions-Kette
        // Cluster -> staerkerer Nachbar -> ...; azyklisch per Konstruktion, s. Watershed-Block).
        private static int FindRoot(NativeArray<int> parent, int c)
        {
            while (parent[c] != c)
            {
                parent[c] = parent[parent[c]];
                c = parent[c];
            }
            return c;
        }

        // V442.28 (GEBIETS-HUELLE): eine Zellscheibe (Radius HOTSPOT_CELL_R um den exakten Zell-
        // Schwerpunkt) in das Radialprofil um den Kern eintragen — je Sektor die Reichweite des
        // Strahls (Kern -> Sektor-Mitte) bis zum FERNEN Schnittpunkt mit der Scheibe:
        // t = along + sqrt(R² - perp²), nur wenn |perp| < R (Strahl trifft) und t > 0 (Scheibe
        // liegt vorwaerts; die Kernzelle selbst (dist < R) traegt in ALLE Richtungen). Exakt und
        // billig: HOTSPOT_SECTORS x Member je Cluster.
        // V442.29 (Audit D2): along/perp als Skalar-/Kreuzprodukt mit den VORBERECHNETEN Sektor-
        // Richtungen (dirs) — identische Zahlen wie dist*cos/sin(delta), ohne Trig je Zelle.
        private static void AddCellToProfile(ref FixedList128Bytes<float> prof, float2 core, float2 cellPos, NativeArray<float2> dirs)
        {
            float2 rel = cellPos - core;
            for (int s = 0; s < HOTSPOT_SECTORS; s++)
            {
                float2 d = dirs[s];
                float along = rel.x * d.x + rel.y * d.y;
                float perp = rel.x * d.y - rel.y * d.x;
                float d2 = HOTSPOT_CELL_R * HOTSPOT_CELL_R - perp * perp;
                if (d2 <= 0f)
                    continue;
                float t = along + math.sqrt(d2);
                if (t > prof[s])
                    prof[s] = t;
            }
        }

        // (V442.24 HotspotNeighborhoodSpread — 7x7-Umfeld-Fenster als SKALARER Spread — ist in
        // V442.28 in die richtungstreue Huellen-Berechnung im Hotspot-Block aufgegangen: gleiche
        // Schwelle (HOTSPOT_NEIGHBOR_MIN x eigene staerkste Member-Zelle), gleiches Distanz-Gate,
        // zusaetzlich die Wache gegen gezeichnete Fremd-Cluster-Zellen.)

        // V442.24 (Zessons-Idee, Zoom-Schrumpf-Fix Teil 2): bis zu 2 ZUFAHRTS-BEULEN —
        // die staerksten belasteten Strassen im Ring [0.3, BULGE_REACH] x Radius.
        // score = Last x Naehe; Winkel-Dedup (dot > 0.85 = dieselbe Zufahrt -> nur die
        // staerkere Beule; faengt auch Parallel-Edges derselben Strasse). Richtung =
        // Zentrum -> Strassen-MITTE (die Beule zeigt "die Strasse runter"); Strassen mit Mitte
        // < 0.3xRadius woelben nicht — sie liegen IM Gebiet. Naehe als 3-Punkt-Probe
        // (a / Mitte / d) statt echter Kurven-Distanz: fuer ein Suchfenster dieser
        // Groesse ausreichend, und O(1) statt Kurven-Projektion.
        // (V442.24-Review "BEWUSSTE GRENZE: m_Cache ist kamera-gecullt, nur am Cull-Rand" — in
        // Testrunde 13 als UNTERSCHAETZT widerlegt, s. BULGE_DENS_FULL: die Liste ist seit V442.30
        // kamera-frei aus EdgeStats + Edge-Kurve; diese Funktion selbst ist unveraendert.)
        // V442.29 (Audit D1): liest die VORGEFILTERTE Liste (Last-Gate + Bezier-Mitte einmal je
        // Lauf im Hotspot-Block) — ~x5-10 weniger Arbeit als ein Loop je Hotspot x Strasse.
        private static void FindHotspotBulges(float2 centerXZ, float radius, NativeList<BulgeBand> bands, out float4 bulgeA, out float4 bulgeB)
        {
            bulgeA = float4.zero;
            bulgeB = float4.zero;
            float scoreA = 0f, scoreB = 0f;
            float2 dirA = default, dirB = default;
            float reach = radius * BULGE_REACH;
            for (int b = 0; b < bands.Length; b++)
            {
                BulgeBand band = bands[b];
                float midDist = math.distance(band.m_Mid, centerXZ);
                if (midDist < radius * 0.3f)
                    continue; // Band liegt im Gebiet — nichts zum Auswoelben
                float near = math.min(math.distance(band.m_A, centerXZ),
                             math.min(midDist, math.distance(band.m_D, centerXZ)));
                if (near > reach)
                    continue;
                float score = band.m_Load01 * math.saturate(1f - near / reach); // V442.30: Last statt Band-Volumen
                if (score <= math.min(scoreA, scoreB))
                    continue; // schlaegt keinen der beiden Slots — frueh raus
                float2 dir = (band.m_Mid - centerXZ) / midDist;
                if (scoreA > 0f && math.dot(dir, dirA) > 0.85f)
                {
                    if (score > scoreA) { scoreA = score; dirA = dir; }
                    continue;
                }
                if (scoreB > 0f && math.dot(dir, dirB) > 0.85f)
                {
                    if (score > scoreB) { scoreB = score; dirB = dir; }
                    continue;
                }
                if (score > scoreA) { scoreB = scoreA; dirB = dirA; scoreA = score; dirA = dir; }
                else if (score > scoreB) { scoreB = score; dirB = dir; }
            }
            // Amplitude: score = Last x Naehe in [0..1]; x1.6 gesaettigt => volle Beule ab
            // score ~0.62 (Last 0.8 nahe am Gebiet). [ANNAHME] Kennlinie — kalibrierbar.
            if (scoreA > 0f) bulgeA = new float4(dirA.x, dirA.y, BULGE_AMP_MAX * math.saturate(scoreA * 1.6f), 0f);
            if (scoreB > 0f) bulgeB = new float4(dirB.x, dirB.y, BULGE_AMP_MAX * math.saturate(scoreB * 1.6f), 0f);
        }

        // V427.9 Review-Fix: gewichtete Samples (Einbahn-Band = 2) — goodness/volume MIT-gewichten,
        // damit die Mittelwerte (x/z, y/z) korrekt bleiben. V427.16: + WidthBasis (w/z).
        private static void AddNodeSample(NativeParallelHashMap<Entity, float4> map, Entity node, float goodness, float volume, float widthBasis, float weight)
        {
            if (node == Entity.Null)
                return;
            float4 sample = new float4(goodness * weight, volume * weight, weight, widthBasis * weight);
            if (map.TryGetValue(node, out float4 current))
                map[node] = current + sample;
            else
                map.Add(node, sample);
        }

        // V427.12: statische S-Verwebung — Kontrollpunkte abwechselnd quer zur Kurve versetzen.
        // flip spiegelt die Welle -> L/R kreuzen sich 2-3x pro Band (Flecht-Look). Enden nur halb
        // versetzt (0.5x), damit Baender an Edge-Grenzen optisch andocken. NaN-sicher via normalizesafe.
        private static Bezier4x3 WeaveCurve(Bezier4x3 c, float offset, bool flip)
        {
            float2 dir0 = math.normalizesafe((c.b - c.a).xz, new float2(0f, 1f));
            float2 dir1 = math.normalizesafe((c.d - c.c).xz, dir0);
            float3 n0 = new float3(-dir0.y, 0f, dir0.x);
            float3 n1 = new float3(-dir1.y, 0f, dir1.x);
            float s = flip ? -offset : offset;
            return new Bezier4x3(
                c.a + n0 * (s * 0.5f),
                c.b - n0 * s,
                c.c + n1 * s,
                c.d - n1 * (s * 0.5f));
        }

        // Glaettung: Mittel aus Band-eigenem Wert und Node-Durchschnitt — weiche Uebergaenge,
        // ohne per-Edge-Detail komplett wegzumitteln. component: 0 = goodness (x), 1 = volume (y).
        private static float SmoothValue(NativeParallelHashMap<Entity, float4> map, Entity node, float ownValue, int component)
        {
            // V441.59 [TOTER REST AUS ALTER MECHANIK — Zessons-Auftrag "Dinge, die nur bei alter
            // Code-Mechanik sinnvoll waren"]: Beide Eigengewichte stehen inzwischen auf 1.0
            // (MOUTH_COLOR_OWN_W seit V441.1, MOUTH_VOLUME_OWN_W seit V441.44). lerp(a, b, 1)
            // ist b — diese Funktion liefert also IMMER ownValue zurueck. Der Rumpf darunter
            // rechnete das Knoten-Mittel trotzdem aus: ein NativeParallelHashMap-Lookup plus
            // Division plus lerp, deren Ergebnis verworfen wird. Bei 9 Aufrufstellen in der
            // Pass-3-Schleife ueber JEDES Band sind das zehntausende Lookups je Rebuild fuer
            // ein Ergebnis, das feststeht.
            // Der Vergleich ist ein Konstanten-Vergleich, den Burst zur Compile-Zeit aufloest —
            // der Lookup verschwindet vollstaendig aus dem generierten Code. Dreht jemand ein
            // Gewicht wieder unter 1.0 (die Konstanten stehen ausdruecklich als Tuning-Knopf da),
            // greift automatisch wieder der volle Pfad. Kein Verhalten geht verloren.
            // EHRLICH ZUR GENAUIGKEIT: nicht bit-identisch, sondern identisch bis auf hoechstens
            // 1 ULP — math.lerp(a, b, 1f) rechnet a + 1*(b-a), was fuer Werte in [0,1] praktisch
            // immer exakt b ergibt, aber nicht per IEEE garantiert ist. Sichtbar ist das nicht
            // (Farb- und Fuellwerte, keine Positionen).
            if (component == 0 ? MOUTH_COLOR_OWN_W >= 1f : MOUTH_VOLUME_OWN_W >= 1f)
                return ownValue;
            if (node == Entity.Null || !map.TryGetValue(node, out float4 agg) || agg.z < 0.5f)
                return ownValue;
            float nodeAvg = (component == 0 ? agg.x : agg.y) / agg.z;
            // V440.0 (F4): FARBE (component 0) mit OWN_W-Eigengewicht (s. MOUTH_COLOR_OWN_W).
            // V441.44 [KORREKTUR]: Hier stand "VOLUMEN (component 1) bleibt 50/50 — Breiten-
            // Kontinuitaet (V431) haengt daran." Der zweite Halbsatz war ungenau und haette den
            // Wechsel blockiert: die V431-Mund-Kontinuitaet haengt daran, dass Mund und Edge
            // DIESELBE Formel benutzen — nicht an deren Gewicht. Ein beidseitig geaendertes
            // Gewicht laesst sie unberuehrt (nachgerechnet: der gemeinsame nodeAvg-Term hebt
            // sich vorher auf und entfaellt nachher beidseitig).
            // V441.1 (BEWUSST, Opus-Pruefer F2 als Design bestaetigt): OWN_W=1.0 macht den
            // Farb-Zweig zur Identitaet — die Node-FARB-Glaettung ist damit fuer ALLE Baender
            // aus (nicht nur am Connector-Mund). Gewollt: Farbe = ehrlicher Datenwert des Arms
            // bis zur Naht; die Mischung traegt der smoothstep-Verlauf der Connectors, an
            // 2-Arm-Stoessen mittelt weiterhin der WELD. Kein toter Code-Ausbau: die Konstante
            // ist der eine Tuning-Knopf, der Zweig bleibt der Revert-Pfad.
            // V441.44: Volumen jetzt ebenfalls ueber eine benannte Konstante statt fester 50/50
            // (Herleitung s. MOUTH_VOLUME_OWN_W). Bei OWN_W=1 ist der lerp die Identitaet, die
            // Node-Glaettung ist damit fuer Farbe UND Breite aus — beide Groessen haengen nur
            // noch am eigenen, endbezogenen Datenwert und sind cull-unabhaengig.
            return component == 0
                ? math.lerp(nodeAvg, ownValue, MOUTH_COLOR_OWN_W)
                : math.lerp(nodeAvg, ownValue, MOUTH_VOLUME_OWN_W);
        }

        // V427.16: Breiten-Basis-Glaettung (agg.w) — Spurzahl-Spruenge an Edge-Grenzen blenden
        // weich zum Knoten-Mittel ueber (Zessons: "dynamisch sich ausrichtende Baender").
        private static float SmoothWidthBasis(NativeParallelHashMap<Entity, float4> map, Entity node, float ownBasis)
        {
            if (node == Entity.Null || !map.TryGetValue(node, out float4 agg) || agg.z < 0.5f)
                return ownBasis;
            return (ownBasis + agg.w / agg.z) * 0.5f;
        }

        // V442.13 (RUECKBAU 2B): ComputeMouthDrawnScale (V435.1), ComputeExitDrawnWidth (V436.0)
        // und ExitTargetDrawnWidth (V441.88) sind ENTFERNT — ihre einzigen Aufrufer waren die
        // geloeschten Sankey-Zweige. Ihre KETTE lebt weiter: der Loft-Breiten-Patch liest
        // mouthEdge/exitEdge INLINE mit exakt derselben Formel-Folge (Map-Lookup -> SmoothValue
        // am gemeinsamen Node -> AderWidthRaw -> Ader-Klemme); AderWidthRaw bleibt die geteilte
        // Formel-Quelle beider Nahtseiten.

        // V441.88: DIE Ader-Breiten-Formel als EINE Quelle — wortgleich zu den bisherigen
        // Inline-Kopien (Edge-Pass-3 rawStart/rawEnd + Loft-Breiten-Patch). Ungeclampt, damit
        // die Edge-Seite ihre aderMaxHits-Diagnose auf dem Rohwert behalten kann; der Aufrufer
        // clampt auf ADER_MIN..ADER_MAX. Wer diese Formel aendert, aendert BEIDE Nahtseiten
        // synchron — genau der Zweck.
        private static float AderWidthRaw(float basis, float vol)
        {
            return basis * math.lerp(ADER_FILL_MIN, ADER_FILL_MAX, vol);
        }

        // Farbe RAW-sRGB (N9 — API linearisiert intern!).
        // V427.9: 5-Stopp-Rampe auf Basis ColorBrewer RdYlGn (perzeptions-getunt, Cynthia Brewer) +
        // 4. Warnstufe "Stillstand" = Dunkelrot (#A50026; Google/Apple-Maps- und TomTom-Lehre: User wollen
        // "zaeh" von "steht komplett" unterscheiden). Piecewise-linear zwischen den Stopps: FLIESSENDE
        // Uebergaenge, aber klar lesbare Stufen (Zessons: "deutlicher unterscheidbar"). Colorblind: Okabe-Ito
        // (Blau -> Himmelblau -> Gelb -> Orange -> dunkles Vermillion — Blau/Gelb-Achse bleibt bei
        // Deuteranopie/Protanopie erhalten).
        // V441.94: Seam-goodness-Akkumulator (Spiegel der RegisterWeld-Packung, nur fuer die
        // Bauzeit-Angleiche der Rampen-Fahrt — Herleitung am seamG-Block im Nachlauf).
        // x = goodness-Summe (nur Registranten mit g >= 0), y = Registranten, z = davon mit g.
        private static void SeamGoodnessAdd(NativeParallelHashMap<int3, float3> map, float3 pos, float g)
        {
            int3 key = (int3)math.round(pos * 4f); // 0.25m-Raster, RegisterWeld-Konvention
            float3 v = map.TryGetValue(key, out float3 e) ? e : float3.zero;
            v.y += 1f;
            if (g >= 0f) { v.x += g; v.z += 1f; }
            map[key] = v;
        }

        // V441.93: private -> internal — die Mesh-Jobs (Sibling-Nested-Structs) rufen die
        // Rampe qualifiziert fuer die per-Querschnitt-Farbfahrt; private Sibling-Zugriff
        // erlaubt C# nicht (CS0122, im Build bewiesen). EINE Formel-Quelle bleibt gewahrt.
        internal static Color GradientColor(float goodness, bool colorblind)
        {
            // V441.3 (VOLL-OPAK-WURZEL, Perf/Optik-Gesamtreview): 0.52 -> 1.0 — das Basis-Alpha
            // der Palette stammte aus der STRICH-Aera (duenne Overlay-Linien durften nicht
            // erschlagen); im Mesh-U-Bahn-Plan war es der uebersehene Rest-Faktor: steady=1
            // (V441.1) hob nur den MULTIPLIKATOR, die Baender renderten weiter mit ~52% —
            // deshalb blieben Ueberlappungs-Kanten sichtbar. Erst mit a=1.0 gilt der
            // V438.0-Saturierungs-Beweis wirklich (Overdraw gleicher Farbe unsichtbar).
            // UNBERUEHRT: Boote (Alpha eigenstaendig STREAK_ALPHA), [Ghost: seit V442.7 entfallen],
            // Neutral (NEUTRAL_DATA_COLOR 0.55, bewusst dezent), GOLD/Hotspots (eigene Werte),
            // Netz-Enden-Fade (fadeMul). Der +0.10-Stillstand-Zuschlag saturiert bei 1.0
            // (Aussage "Stillstand noch deckender" ist im Opak-Modell gegenstandslos).
            const float a = 1.0f;
            Color c4, c3, c2, c1, c0; // c4 = g=1 (frei) ... c0 = g=0 (Stillstand)
            if (colorblind)
            {
                c4 = new Color(0.00f, 0.45f, 0.70f, a);          // #0072B2 Blau
                c3 = new Color(0.34f, 0.71f, 0.91f, a);          // #56B4E9 Himmelblau
                c2 = new Color(0.94f, 0.89f, 0.26f, a);          // #F0E442 Gelb
                c1 = new Color(0.90f, 0.62f, 0.00f, a);          // #E69F00 Orange
                c0 = new Color(0.55f, 0.24f, 0.00f, math.min(1f, a + 0.10f));  // dunkles Vermillion; V441.3b: geclampt (Pruefer A-1 — kein >1-Alpha in Nebenpfade)
            }
            else
            {
                // V441.23 (TTE-EIGENE RAMPE, Zessons-Test 3: "zu plain, nicht einzigartig TTE-artig").
                // Die alten Werte waren ColorBrewer RdYlGn PUR, also exakt die Standard-Ampel, die
                // jede Infoview-Mod zeigt. Neu ist die Fluss-Achse PETROL-JADE -> BLATTGRUEN ->
                // SANDGOLD -> KORALLE -> KARMIN: kuehleres Gruen (deutlich mehr Blauanteil),
                // waermeres Rot mit Rosastich statt reinem Orange. Das passt zum Feature-Namen und
                // setzt sich klar von der Vanilla-Infoview ab, ohne die SEMANTIK anzutasten
                // (gruen = frei, rot = dicht ist Konvention und darf nicht brechen).
                //
                // [SELBSTKORREKTUR V441.23b] Der erste Entwurf mischte jeden Stopp zu ~14% mit
                // Weiss ("milchig") — mit der Begruendung, der gleiche Mix lasse die Abstaende
                // untereinander unveraendert. Das ist FALSCH: ein Mix zum Weisspunkt ist eine
                // KONTRAKTION, er verkleinert jeden Abstand. Nachgerechnet (gewichteter RGB-
                // Abstand 2/4/3, grobe Perzeptions-Naeherung) verlor die Rampe 23-31% Kontrast —
                // das genaue Gegenteil von Zessons' Kernwunsch nach besserer Differenzierung.
                // Milch ist daher raus, der eigene FARBTON bleibt (er war das Gewuenschte).
                //
                // DABEI AUFGEFALLEN — der eigentliche Differenzierungs-Engpass: schon die ALTE
                // Rampe hatte ihren mit Abstand SCHWAECHSTEN Schritt zwischen c3 und c2
                // (0.547 gegen 0.981/1.032/0.984 = nur 53% der anderen) — und genau dort liegen
                // laut V441.22-Log 71% aller Werte (c3=42%, c2=29%). Der schwaechste Farbkontrast
                // sass also exakt auf der Datenmasse. Die neuen Stopps sind darauf ausgelegt:
                //   alt: 0.981 / 0.547 / 1.032 / 0.984   (max/min = 1.89)
                //   neu: 0.818 / 0.787 / 0.844 / 1.025   (max/min = 1.30)
                // Gesamtspreizung praktisch unveraendert (3.47 vs 3.54), aber gleichmaessig
                // verteilt — und der kritische Schritt c3->c2 um 44% verstaerkt. Der Stillstand-
                // Schritt (c1->c0) ist bewusst der groesste: die wichtigste Warnstufe muss knallen.
                // ACHTUNG BEI AENDERUNGEN: die Panel-Legende zeigt DIESELBEN fuenf Werte als
                // Hex-Strings (V441.17-Lehre: eine erfundene Legendenfarbe kostete eine Testrunde).
                // Beide Listen MUESSEN zusammen gepflegt werden — flow-rivers/index.tsx.
                c4 = new Color(0.02f, 0.52f, 0.38f, a);          // #058561 Petrol-Jade (frei)
                c3 = new Color(0.46f, 0.78f, 0.44f, a);          // #75C770 Blattgruen
                // V441.24 [SELBSTKORREKTUR aus dem Deep-Dive]: c2 war als #FFDB61 "Sandgold"
                // entworfen und kollidierte damit mit GOLD (1.00, 0.84, 0.30), der Markierung
                // der Gruenen Welle: gewichteter Abstand nur 0.144 gegen 0.787 als kleinsten
                // Rampen-Schritt — also 7x enger als zwei benachbarte Rampenstufen und damit
                // praktisch ununterscheidbar. Die ALTE Rampe hatte hier 0.44 Abstand; der
                // Entwurf hatte die Verwechslungsgefahr also verdreifacht. Jetzt Sandbeige:
                // Abstand zu GOLD wieder 0.442 (Altniveau), Preis sind 5% Kontrast zu c3
                // (0.787 -> 0.747) — der richtige Tausch, weil eine goldene Korridor-Markierung
                // ihre Signalwirkung komplett verliert, wenn die halbe Stadt so aussieht.
                c2 = new Color(0.97f, 0.80f, 0.55f, a);          // #F7CC8C Sandbeige
                c1 = new Color(0.97f, 0.44f, 0.34f, a);          // #F77057 Koralle
                c0 = new Color(0.55f, 0.04f, 0.20f, math.min(1f, a + 0.10f));  // #8C0A33 Karmin (Stillstand); V441.3b: geclampt (Pruefer A-1)
            }
            // V441.37 (JENS: "7 waeren angebracht, vielleicht sogar 9" — es sind 9 geworden):
            // Die fuenf Stopps oben bleiben unveraendert die ANKER der Achse; dazwischen liegt
            // jetzt je ein weiterer. WARUM DAS UEBERHAUPT ETWAS BRINGT: laege ein Zwischenstopp
            // exakt auf der linearen Mitte seiner Nachbarn, waere das Ergebnis BITGLEICH zu
            // vorher (piecewise-linear durch den Mittelpunkt ist dieselbe Gerade). Der Gewinn
            // entsteht erst dadurch, dass die Zwischentoene BEWUSST daneben liegen — gesaettigter
            // gewaehlt, weil lineare RGB-Interpolation zur Mitte hin ausgraut.
            // JENS' KERNWUNSCH ("Strassen die belastet, aber nicht UEBERLASTET sind — da etwas
            // Dramatik rausnehmen") sitzt in s1: das Ziegelrot zwischen Koralle und Karmin ist
            // heller als die lineare Mitte und macht den bisher haertesten Sprung der Rampe
            // lesbar, statt ihn als Kante zu zeigen. Umgekehrt bleibt der Stillstand-Stopp s0
            // der Endpunkt und behaelt seine Signalwirkung.
            // ERST JETZT SINNVOLL: bis V441.28 klebten 76% aller Werte in einem Fach — feinere
            // Stufen haetten dort nichts aufgeloest, was nicht da war. Mit der log-Skala und der
            // gemessenen Verteilung (10/20/28/17/22) tragen die Daten die feinere Staffelung.
            // GOLD-ABSTAND NACHGERECHNET (gewichtet 2/4/3, wie bei der V441.24-Kollision):
            // s5 = 0.478, s4 = 0.442, s3 = 0.438 — alle ueber dem Altniveau, keine neue
            // Verwechslungsgefahr mit der Gruene-Welle-Markierung.
            // ACHTUNG: die Panel-Legende zeigt DIESELBEN Werte (V441.17-Lehre) — flow-rivers/index.tsx.
            Color s7, s5, s3, s1;
            if (colorblind)
            {
                s7 = new Color(0.17f, 0.58f, 0.81f, a);          // #2B93CE
                s5 = new Color(0.65f, 0.80f, 0.57f, a);          // #A5CC91 (Blau->Gelb ueber helles Gruen)
                s3 = new Color(0.93f, 0.76f, 0.13f, a);          // #EDC121
                s1 = new Color(0.70f, 0.43f, 0.00f, a);          // #B36E00
            }
            else
            {
                s7 = new Color(0.18f, 0.60f, 0.41f, a);          // #2E9A68 Jade
                s5 = new Color(0.72f, 0.81f, 0.45f, a);          // #B8CE72 Lind
                s3 = new Color(0.96f, 0.66f, 0.44f, a);          // #F5A870 Apricot
                s1 = new Color(0.84f, 0.24f, 0.29f, a);          // #D63E4A Ziegel (entschaerft den Karmin-Sprung)
            }
            // Achse (g=1 frei -> g=0 Stillstand): c4 s7 c3 s5 c2 s3 c1 s1 c0
            float g = math.saturate(goodness) * 8f;
            if (g >= 7f) return Color.Lerp(s7, c4, g - 7f);
            if (g >= 6f) return Color.Lerp(c3, s7, g - 6f);
            if (g >= 5f) return Color.Lerp(s5, c3, g - 5f);
            if (g >= 4f) return Color.Lerp(c2, s5, g - 4f);
            if (g >= 3f) return Color.Lerp(s3, c2, g - 3f);
            if (g >= 2f) return Color.Lerp(c1, s3, g - 2f);
            if (g >= 1f) return Color.Lerp(s1, c1, g - 1f);
            return Color.Lerp(c0, s1, g);
        }
    }

    // V442.26 [T10-1]: Sortier-Eintrag der Hotspot-Cluster-Bildung. AUF KLASSENEBENE
    // (nicht im Job-Struct genestet): der init-checker liest alle m_-Felder im Struct-
    // Scope des Jobs als Job-Felder — pure Daten-Structs gehoeren deshalb nach draussen.
    // V442.29 (Review): neutral benannt (vorher "HotspotCellCand" mit m_CellIndex/m_Score),
    // weil es ZWEI ehrliche Verwendungen hat: (1) Kandidaten-Zellen — m_Index = Index in die
    // GetKeyValueArrays des DestGrid, m_Mass = Roh-Zellmasse, m_Key = 3x3-Kernel-Score
    // (Watershed-Reihenfolge); (2) Zeichen-Auswahl — m_Index = Cluster-ID, m_Mass = Cluster-
    // Masse, m_Key = Rang-Schluessel (Masse x Hysterese-Bonus).
    internal struct HotspotRankEntry
    {
        public int m_Index;
        public float m_Mass;
        public float m_Key;
    }

    // V442.29 (Audit D1): vorgefilterte belastete Strasse fuer FindHotspotBulges — Bezier-Mitte
    // + Endpunkte + Last einmal je Cluster-Lauf statt je Hotspot x Strasse. Auf Klassenebene
    // aus demselben Grund wie HotspotRankEntry (init-checker-Scope).
    // V442.30: Quelle ist die Edge-KURVE + EdgeStats (kamera-frei), nicht mehr das gecullte
    // Band; m_Load01 = Belastung 0..1 nach der BULGE_DENS_FULL-Kennlinie (vorher m_Volume01
    // des Bandes).
    internal struct BulgeBand
    {
        public float2 m_Mid;
        public float2 m_A;
        public float2 m_D;
        public float m_Load01;
    }

    // Absteigend nach m_Key; Comparer-Struct in Burst-IJobs = Vanilla-Muster
    // (NaturalResourceSystem.cs:203, ObsoleteChirpSystem.cs:35).
    // V442.29 (Audit E2): Sekundaerschluessel m_Index AUFSTEIGEND — bei Key-Gleichstand ist
    // die Reihenfolge damit deterministisch (Sort ist nicht stabil; die Watershed-Zuordnung
    // haengt an der Rang-Ordnung, ein Gleichstand darf keine zufaellige Cluster-Zerlegung
    // erzeugen).
    internal struct HotspotRankComparer : System.Collections.Generic.IComparer<HotspotRankEntry>
    {
        public int Compare(HotspotRankEntry a, HotspotRankEntry b)
        {
            // Expliziter Vergleich statt float.CompareTo — kein mscorlib-API-Risiko im
            // Burst-Pfad (NaN kommt hier nicht vor: Keys sind Summen endlicher Publish-
            // Massen).
            if (b.m_Key < a.m_Key) return -1;
            if (b.m_Key > a.m_Key) return 1;
            if (a.m_Index < b.m_Index) return -1;
            if (a.m_Index > b.m_Index) return 1;
            return 0;
        }
    }

}

