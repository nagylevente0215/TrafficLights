// ============================================================================================
// V442.0 (MOUTH-LOFT) — Der neue Kreuzungs-Layer. Architektur-Entscheid + Herleitung:
// workspace/2026-08-10/V442_0_Mouth_Loft_Architektur.md (Zessons-GO 2026-08-10).
//
// GRUNDSATZ: Kreuzungsbaender beruehren einander NUR an den Mund-Kanten (Haltelinien) der
// Arme. Dort ist Buendigkeit eine EIGENSCHAFT DER PARTITION (Slots als Anteile [f0,f1] der
// Mundbreite, lueckenlos, ueberlappungsfrei, Summe == Mundbreite) — keine Naht-Mechanik,
// keine Host-Kopplung, keine Rampen-Zonen. Zwischen den Muendern ist jedes Band freie
// Geometrie (zwei eigenstaendige Kanten-Kurven, gebaut in EmitLoftRibbon zur Renderzeit).
//
// Dieser Treiber ERSETZT fuer >=3-Arm-Nodes den kompletten V430-V441-Sankey-Treiber
// (Phase B Trunk/Branch, Phase C Joiner/Collector, Faecher-Slots, Naht-Vererbung) —
// s. LOFT_JUNCTIONS-Schalter in ProcessNode. Er KONSUMIERT unveraendert die Phase-A-
// Datenerhebung (Arm-Anker/Tangenten/Breiten), die ConnGroup-Buendelung und die
// sharePre/connWidthPre-Kette inkl. SANKEY_GAMMA + Renormierung.
//
// KEINE METER-KONSTANTE in diesem Pfad: alle Laengen kommen aus der tatsaechlichen
// Geometrie (FitCurve-Handles ~ Distanz), der Farbverlauf laeuft ueber t — enge Kreuzungen
// bekommen denselben vollstaendigen Verlauf, nur raeumlich kuerzer (Auftrags-Punkt [6]).
// ============================================================================================
using Colossal.Mathematics;              // Bezier4x3, MathUtils
using Game.Common;                       // QuadTreeBoundsXZ (partial-Kontext)
using Game.Net;                          // NetUtils.FitCurve (Vanillas Node-Lane-Kurvenbau, V441.24-Beleg)
using Game.Rendering;                    // OverlayRenderSystem.StyleFlags
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRiversSystem
{
    private partial struct RiverIterator
    {
        // V442.0: Loft-Emission fuer EINEN >=3-Arm-Node. Aufruf aus ProcessNode NACH der
        // connWidthPre-Renormierung (alle Inputs final), ANSTELLE des alten Sankey-Treibers.
        // Alle uebergebenen Container gehoeren dem Aufrufer (kein Dispose hier); eigene
        // Temp-Container werden lokal disposed.
        private void EmitLoftBands(Entity node, int armCount,
            NativeArray<ConnGroup> groups, NativeArray<float> connWidthPre,
            NativeArray<float> sourceGoodnessPerArm,
            NativeArray<float3> anchorIn, NativeArray<float3> anchorOut, NativeArray<float3> tanToNode,
            NativeArray<float3> laneTanIn, NativeArray<float3> laneTanOut, // V442.16: Buendel-Tangenten (primaere Geometrie-Quelle, s. 2b)
            NativeArray<int> countIn, NativeArray<int> countOut,
            NativeArray<float4> durationOutArm, NativeArray<float4> distanceOutArm,
            OverlayRenderSystem.StyleFlags style, bool greenWave)
        {
            int cellCount = armCount * armCount;

            // ---- 1) SICHTBARKEIT je Beziehung — exakt die TryAddBand-Filter-Identitaet
            // (V430.1-Disziplin: die Entscheidung existiert genau einmal; IsBandFilteredOut
            // mit denselben Inputs liefert deterministisch dasselbe Ergebnis wie die
            // Emission unten). U-Turns (ia == oa) bleiben wie im Bestand ungezeichnet.
            NativeArray<bool> vis = new NativeArray<bool>(cellCount, Allocator.Temp);
            for (int ia = 0; ia < armCount; ia++)
            {
                if (countIn[ia] == 0)
                    continue;
                for (int oa = 0; oa < armCount; oa++)
                {
                    if (oa == ia || countOut[oa] == 0)
                        continue;
                    int k = ia * armCount + oa;
                    if (groups[k].m_Count == 0)
                        continue;
                    if (IsBandFilteredOut(groups[k].m_HasFlow, groups[k].m_Duration, groups[k].m_Distance,
                        math.max(1f, groups[k].m_Count), out _, out _, out _))
                        continue;
                    vis[k] = true;
                }
            }

            // ---- 2) ZIEL-ARM-GOODNESS — dieselbe Formel-Quelle wie m_SourceGoodness
            // (ComputeArmSourceGoodness), nur ueber die ABFAHRENDE Seite (V441.67-Felder).
            // Konsument ist der bestehende m_MouthSpdEnd-Pfad in Pass 3 (V437.0):
            // goodnessEnd = lerp(nodeMean, wert, MOUTH_COLOR_OWN_W) — das Band endet in der
            // Ziel-Arm-Farbe, die Rampenfahrt (m_GoodnessSE) traegt den Verlauf pro Querschnitt.
            NativeArray<float> targetGoodnessPerArm = new NativeArray<float>(armCount, Allocator.Temp);
            for (int a = 0; a < armCount; a++)
                targetGoodnessPerArm[a] = m_Options.m_ColorMode >= 2
                    ? sourceGoodnessPerArm[a] // V442.6: Modi 2/3 sind UNGERICHTETE Arm-Edge-Metriken — Ziel == Quelle desselben Arms
                    : ComputeArmSourceGoodness(durationOutArm[a], distanceOutArm[a], countOut[a]);

            // ---- 2b) ARM-KONSTANTE MUND-RAHMEN (V442.0-Review-Fix, Sonnet-Befund selbst
            // nachgerechnet und verschaerft): Tangente + Rechts-Achse jedes Munds werden EINMAL
            // pro Arm festgelegt — die EINE Formel-Quelle fuer Partition, Bauzeit-Mittellinie
            // UND die gespeicherten m_Loft*Tan-Felder (Mesh). Die Erstfassung ersetzte eine
            // degenerierte Tangente PRO BEZIEHUNG durch deren Sehnenrichtung: (a) die Partition
            // sortierte dann weiter auf der unkorrigierten Achse, (b) nach der ersten Ersetzung
            // war lengthsq~1 und alle Folge-Ziele desselben Arms ERBTEN die Sehne des ersten —
            // verschiedene Baender eines Munds truegen verschiedene Mund-Linien, die Buendigkeit
            // (I1/I2) zerfiele exakt im Fall, den der Fallback retten soll. Jetzt: Ersatz =
            // mittlere Sehnenrichtung ueber die SICHTBAREN Partner des Arms (deterministisch,
            // arm-konstant); letzte Wache fuer vertikale Tangenten bleibt die X-Achse — dann
            // aber konsistent ueberall.
            NativeArray<float3> armTanIn = new NativeArray<float3>(armCount, Allocator.Temp);
            NativeArray<float3> armTanAway = new NativeArray<float3>(armCount, Allocator.Temp);
            NativeArray<float3> armRightIn = new NativeArray<float3>(armCount, Allocator.Temp);
            NativeArray<float3> armRightOut = new NativeArray<float3>(armCount, Allocator.Temp);
            for (int a = 0; a < armCount; a++)
            {
                // V442.16 (Zessons Testrunde 6, [1]): primaere Geometrie-Quelle sind die
                // BUENDEL-Tangenten der anker-beruehrenden Lanes (laneTanIn/Out, Herleitung an
                // der ProcessNode-Deklaration) — sie gelten an der NODE-GRENZE, wo die Anker
                // liegen, und sind bitgleich zu den Edge-Band-Tangenten der Gegenseite (Naht C1).
                // Fallback-Staffel: Buendel leer/degeneriert -> Curve-Tangente (tanToNode, alte
                // Quelle, gilt an der Node-Mitte) -> mittlere Sehnenrichtung (arm-konstant, s.o.).
                float3 tIn = math.normalizesafe(laneTanIn[a], float3.zero);
                if (math.lengthsq(tIn) < 0.5f)
                    tIn = math.normalizesafe(tanToNode[a], float3.zero);
                if (math.lengthsq(tIn) < 0.5f)
                {
                    float3 acc = float3.zero;
                    for (int oa = 0; oa < armCount; oa++)
                        if (vis[a * armCount + oa])
                            acc += anchorOut[oa] - anchorIn[a];
                    tIn = math.normalizesafe(acc, new float3(0f, 0f, 1f));
                }
                float3 tAway = math.normalizesafe(laneTanOut[a], float3.zero); // V442.16: Akku zeigt bereits VOM Node weg
                if (math.lengthsq(tAway) < 0.5f)
                    tAway = math.normalizesafe(-tanToNode[a], float3.zero);
                if (math.lengthsq(tAway) < 0.5f)
                {
                    float3 acc = float3.zero;
                    for (int ia = 0; ia < armCount; ia++)
                        if (vis[ia * armCount + a])
                            acc += anchorOut[a] - anchorIn[ia];
                    tAway = math.normalizesafe(acc, new float3(0f, 0f, 1f));
                }
                armTanIn[a] = tIn;
                armTanAway[a] = tAway;
                armRightIn[a] = math.normalizesafe(RightNormalXZ(tIn), new float3(1f, 0f, 0f));
                armRightOut[a] = math.normalizesafe(RightNormalXZ(tAway), new float3(1f, 0f, 0f));
            }

            // ---- 3) PARTITIONEN beider Mund-Seiten.
            // QUELLE: sichtbare Beziehungen eines Einlauf-Arms, sortiert nach Abbiege-Richtung
            // (Quer-Komponente des Ziel-Ankers im Quell-Rahmen; aufsteigend = links -> rechts).
            // Baender desselben Quell-Arms koennen sich damit strukturell NIE untereinander
            // kreuzen. ZIEL: Spiegel — Zufluesse eines Auslauf-Arms, sortiert nach Herkunfts-
            // Richtung im Ziel-Rahmen (Vorzeichen-Probe s. Architektur-Doc §2.2: Herkunft
            // rechts der Auslauf-Achse => Fahrzeuge muenden von rechts => rechter Slot).
            // Slot-Anteile ∝ connWidthPre (fertig renormierte Sankey-Kette inkl. Gamma):
            // an der Quelle IST das der Verkehrsanteil; am Ziel minimiert die Proportionalitaet
            // zu den ANKOMMENDEN Bandbreiten die Breitenspruenge entlang der Baender.
            // Anteile werden auf die SICHTBARE Summe normiert (volle Mundfuellung; gefilterte
            // Beziehungen fuellen den Arm nicht — V441.33-Linie, dokumentierte Entscheidung).
            NativeArray<float2> srcSlot = new NativeArray<float2>(cellCount, Allocator.Temp);
            NativeArray<float2> dstSlot = new NativeArray<float2>(cellCount, Allocator.Temp);
            NativeArray<float> srcMouthW = new NativeArray<float>(armCount, Allocator.Temp);
            NativeArray<float> dstMouthW = new NativeArray<float>(armCount, Allocator.Temp);
            // Sortier-Puffer (Insertion-Sort — max. armCount-1 Eintraege, armCount <= MAX_NODE_ARMS).
            NativeArray<int> order = new NativeArray<int>(armCount, Allocator.Temp);
            NativeArray<float> orderKey = new NativeArray<float>(armCount, Allocator.Temp);

            for (int ia = 0; ia < armCount; ia++)
            {
                if (countIn[ia] == 0)
                    continue;
                float3 rightIn = armRightIn[ia]; // V442.0-Review-Fix: EINE Mund-Rahmen-Quelle (2b)
                int n = 0;
                float wSum = 0f;
                for (int oa = 0; oa < armCount; oa++)
                {
                    int k = ia * armCount + oa;
                    if (!vis[k])
                        continue;
                    float side = math.dot(math.normalizesafe((anchorOut[oa] - anchorIn[ia]).xz, float2.zero), rightIn.xz);
                    int pos = n;
                    while (pos > 0 && orderKey[pos - 1] > side)
                    {
                        order[pos] = order[pos - 1];
                        orderKey[pos] = orderKey[pos - 1];
                        pos--;
                    }
                    order[pos] = oa;
                    orderKey[pos] = side;
                    n++;
                    wSum += connWidthPre[k];
                }
                srcMouthW[ia] = wSum;
                if (n == 0 || wSum <= 1e-4f)
                    continue;
                float cum = 0f;
                float invSum = 1f / wSum;
                for (int i = 0; i < n; i++)
                {
                    int k = ia * armCount + order[i];
                    float f0 = cum * invSum;
                    cum += connWidthPre[k];
                    // Letzter Slot exakt auf 1 (Summations-Rundung darf keine Restfuge lassen).
                    srcSlot[k] = new float2(f0, i == n - 1 ? 1f : cum * invSum);
                }
            }

            for (int oa = 0; oa < armCount; oa++)
            {
                if (countOut[oa] == 0)
                    continue;
                // Fahrtrichtung am Ziel-Mund ist AUS dem Node (armTanAway = Abfahrts-Buendel-
                // Tangente, V442.16; Fallback -tanToNode + Sehnen-Ersatz, s. 2b).
                float3 rightOut = armRightOut[oa]; // V442.0-Review-Fix: EINE Mund-Rahmen-Quelle (2b)
                int n = 0;
                float wSum = 0f;
                for (int ia = 0; ia < armCount; ia++)
                {
                    int k = ia * armCount + oa;
                    if (!vis[k])
                        continue;
                    float side = math.dot(math.normalizesafe((anchorIn[ia] - anchorOut[oa]).xz, float2.zero), rightOut.xz);
                    int pos = n;
                    while (pos > 0 && orderKey[pos - 1] > side)
                    {
                        order[pos] = order[pos - 1];
                        orderKey[pos] = orderKey[pos - 1];
                        pos--;
                    }
                    order[pos] = ia;
                    orderKey[pos] = side;
                    n++;
                    wSum += connWidthPre[k];
                }
                dstMouthW[oa] = wSum;
                if (n == 0 || wSum <= 1e-4f)
                    continue;
                float cum = 0f;
                float invSum = 1f / wSum;
                for (int i = 0; i < n; i++)
                {
                    int k = order[i] * armCount + oa;
                    float f0 = cum * invSum;
                    cum += connWidthPre[k];
                    dstSlot[k] = new float2(f0, i == n - 1 ? 1f : cum * invSum);
                }
            }

            // ---- 4) EMISSION je sichtbarer Beziehung: TryAddBand (volle NaN-/Budget-/Filter-
            // Ruestung + Farb-Kette unveraendert) + Loft-Patch per Last-Index-Write
            // (V431.0-Muster "Mund-Kanal nachtragen").
            // Die Mittellinie (m_Curve) dient NUR Laenge/Strich-Fallback/Malerordnung/Culling/
            // PULS-PHASE (Welt-Raster-Anker) — die gezeichneten KANTEN baut BuildLoftEdges zur
            // Renderzeit aus den Loft-Feldern (zoomrichtig), und seit V442.1 fahren auch die
            // BOOTE auf deren Kontrollpunkt-Mittel (Testrunde-1-Befund B1: die Bauzeit-
            // Mittellinie liegt auf WELT-Slot-Offsets und wich im Nahzoom sichtbar vom
            // gezeichneten Band ab).
            // LaneDev-Diagnose (V441.104) bleibt aktiv: misst die Abweichung der synthetischen
            // FitCurve von der GEMITTELTEN ECHTEN Lane-Kurve (g.m_A..D). Faellt sie gross aus,
            // wird die Kantenquelle in einer Folgerunde auf die formerhaltend verschobene
            // Lane-Kurve umgestellt (Muster: laneMean-Fallback des frueheren
            // TryBuildConnectionCurve, s. Zessons-Backup V441.104 — die Methode selbst ist
            // seit dem V442.1-Rueckbau entfernt) — bewusst NICHT in Runde 1 (erst die
            // Partition beweisen, dann die Kurvenquelle verfeinern).
            for (int ia = 0; ia < armCount; ia++)
            {
                if (countIn[ia] == 0 || srcMouthW[ia] <= 1e-4f)
                    continue;
                // V442.0-Review-Fix (2b): Mund-Rahmen aus der EINEN arm-konstanten Quelle —
                // der fruehere per-Beziehung-Sehnen-Fallback ist ersatzlos entfallen (er haette
                // verschiedenen Baendern desselben Munds verschiedene Mund-Linien gegeben).
                float3 tanIn = armTanIn[ia];
                float3 rightIn = armRightIn[ia];
                for (int oa = 0; oa < armCount; oa++)
                {
                    int k = ia * armCount + oa;
                    if (!vis[k] || dstMouthW[oa] <= 1e-4f)
                        continue;
                    float3 tanAway = armTanAway[oa];
                    float3 rightOut = armRightOut[oa];
                    // Bauzeit-Mittellinie zwischen den Welt-Slot-Mitten (Naeherung fuer Laenge/
                    // Pulse; die Renderzeit rechnet mit den gezeichneten Mundbreiten neu).
                    float srcMid = (0.5f * (srcSlot[k].x + srcSlot[k].y) - 0.5f) * srcMouthW[ia];
                    float dstMid = (0.5f * (dstSlot[k].x + dstSlot[k].y) - 0.5f) * dstMouthW[oa];
                    float3 a = anchorIn[ia] + rightIn * srcMid;
                    float3 d = anchorOut[oa] + rightOut * dstMid;
                    // V442.8 (Zessons [2], Zickzack-Fang): Entscheidung auf den ARM-Ankern —
                    // bitgleich zu BuildLoftEdges (das die Instanz-Felder = exakt diese Werte
                    // liest); Mittellinie, Kanten und Boote kippen deterministisch GEMEINSAM.
                    bool chordDegen = LoftChordDegenerate(anchorIn[ia], anchorOut[oa], tanIn, tanAway);
                    if (chordDegen) m_DiagLoftDegen++;
                    m_DiagLoftBands++;
                    Bezier4x3 curve = chordDegen ? LoftLine(a, d) : NetUtils.FitCurve(a, tanIn, tanAway, d);
                    // Laengen-Naeherung wie der Bestand (Sehne * 1.1, V441.41-Klasse).
                    float curveLen = math.max(1f, math.distance(a, d) * 1.1f);
                    // LaneDev (V441.104, read-only): Loft-Mittellinie vs. echte gemittelte Lane-Kurve.
                    if (groups[k].m_Count > 0)
                    {
                        float invLane = 1f / groups[k].m_Count;
                        Bezier4x3 laneMean = new Bezier4x3(groups[k].m_A * invLane, groups[k].m_B * invLane,
                            groups[k].m_C * invLane, groups[k].m_D * invLane);
                        float laneDev = math.distance(MathUtils.Position(curve, 0.5f).xz, MathUtils.Position(laneMean, 0.5f).xz);
                        m_DiagLaneDevSum += (int)(laneDev * 100f);
                        m_DiagLaneDevN++;
                    }
                    if (!TryAddBand(curve, curveLen, groups[k].m_Duration, groups[k].m_Distance, 0f, 1f, node, node,
                        style, greenWave, connWidthPre[k], true, groups[k].m_Count, groups[k].m_HasFlow, false, false,
                        false, false,
                        sourceGoodnessPerArm[ia],
                        0f, 0f, float3.zero, float3.zero))
                        continue;
                    RawBand lb = m_RawBands[m_RawBands.Length - 1];
                    lb.m_IsLoft = true;
                    lb.m_LoftSrcAnchor = anchorIn[ia];
                    lb.m_LoftDstAnchor = anchorOut[oa];
                    lb.m_LoftSrcTan = tanIn;
                    lb.m_LoftDstTan = tanAway;
                    lb.m_LoftSrcWidth = srcMouthW[ia]; // Bauzeit-Fallback; Pass 3 ersetzt via Mouth-Map (Edge-bitgleich)
                    lb.m_LoftDstWidth = dstMouthW[oa]; // dito via Exit-Map
                    lb.m_LoftSrcSlot = srcSlot[k];
                    lb.m_LoftDstSlot = dstSlot[k];
                    lb.m_MouthSpdEnd = targetGoodnessPerArm[oa]; // Ziel-Arm-Farbe (Pass-3-Konsument V437.0)
                    m_RawBands[m_RawBands.Length - 1] = lb;
                }
            }

            vis.Dispose();
            targetGoodnessPerArm.Dispose();
            armTanIn.Dispose();     // V442.0-Review-Fix (2b)
            armTanAway.Dispose();
            armRightIn.Dispose();
            armRightOut.Dispose();
            srcSlot.Dispose();
            dstSlot.Dispose();
            srcMouthW.Dispose();
            dstMouthW.Dispose();
            order.Dispose();
            orderKey.Dispose();
        }
    }
}
