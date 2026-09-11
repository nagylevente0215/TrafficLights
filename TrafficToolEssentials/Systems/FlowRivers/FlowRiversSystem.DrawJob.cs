// V441.10 (PARTIAL-SPLIT, workspace/2026-07-23/Monolith_Review_Report.md §E): OVERLAY-NOTNAGEL —
// DrawFlowJob (Hotspots + GW-Wellenlinie NUR als Overlay-Fallbacks seit V442.19/V442.32, Strich-Fallback-Hierarchie V441.4).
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
    // V441.4 (STRICH-AERA-AUDIT, Rollen-Deklaration): Dieser Job ist der letzte Traeger der
    // alten Strich-Grammatik (DrawCurve/Halo/Casing/Segmente). Seine Rolle ist FESTGESCHRIEBEN:
    //   (1) OVERLAY-FEATURES (bewusst, kein Fallback): Ziel-Hotspots — im Vollbetrieb der
    //       einzige Draw. (V442.32: GreenWave ist eine eigenstaendige WELLENLINIE im Puls-Mesh;
    //       das Overlay traegt sie nur als statische DrawCurve, wenn das Puls-Mesh inaktiv ist —
    //       alle GW-Band-Sonderpfade (Herzschlag/Chase/Gold-Casing) sind ausgebaut.)
    //   (2) PULS-NOTNAGEL: Overlay-Streaks, wenn das Puls-Mesh leer/inaktiv ist.
    //   (3) VOLL-NOTNAGEL (allerletzte Instanz, Loch-Verbot): kompletter Strich-Koerper, wenn
    //       das Ribbon-Mesh ausfaellt (Material null, NaN-Bounds-Netz V441.4, erste Frames
    //       nach Aktivierung). (V442.7: Ghost-Faelle entfielen mit dem Vergleich-Rueckbau.)
    // Der Pfad darf NIE mit dem Mesh doppelt zeichnen (ribbonBody-/m_PulseMeshActive-Gates,
    // exaktes Spiegelbild der Mesh-Filter) und NIE zuerst gefragt werden — Aenderungen am
    // Mesh-Look muessen hier NICHT gespiegelt werden (Notnagel-Optik ist Alt-Look, akzeptiert).
    [BurstCompile]
    private struct DrawFlowJob : IJob
    {
        [ReadOnly] public NativeList<FlowRiverInstance> m_Cache;
        public OverlayRenderSystem.Buffer m_Buffer;                            // OHNE [ReadOnly] (Vorbild AreaBorderRenderJob)
        [ReadOnly] public NativeList<HotspotInstance> m_HotspotCache;          // V427.7: Option C (leer wenn Toggle aus)
        [ReadOnly] public NativeList<GwSegment> m_GwSegments;                  // V442.32: GW-Wellenlinie (Front) — nur Overlay-FALLBACK
        public uint m_GwFilterGroupId; // V443.55: 0 = alle, >0 = nur diese Gruppe
        // V442.7 (Zessons [7]): m_GhostCache/m_GhostActive entfernt (Vergleich-Rueckbau).

        public float m_ScrollTime; // V427.6: Sekunden (main-thread akkumuliert — N16: Time.* NIE im Job)
        // V427.13: BLICKDISTANZ statt Kamerahoehe — Pixelgroesse haengt an der Entfernung zum Blickpunkt
        // (Kippwinkel verlaengert sie korrekt); V427.13b: terrain-relativ + stetig (Dev-Review B1).
        public float m_ViewDistance;
        public bool m_ShowConnectorDetail; // V427.13b (B4): LOD via Main-Thread-Hysterese, nicht Roh-Schwelle
        public bool m_ShowStreaks;
        // V428.0 (RIBBON Stufe 1) / V428.1 (Stufe 2): Bandkoerper UND Connector-Fasern liegen im
        // FlowRibbon-Mesh — der Overlay-Pfad zeichnet fuer sie NUR noch Pulse/Streaks; auf dem
        // Overlay bleiben GW-Gold-Animation (V442.9) und der Kartenzoom-Fallback.
        // Main-Thread-konsistent zur Mesh-Sichtbarkeit gesetzt (ribbonActive), nie geraten.
        public bool m_RibbonActive;
        // V428.0b (Governor E7, Pruefer-Fund Tier-1-Leerlauf): Stufe >=1 duennt die PULSE aus
        // (streakThin-Aufschlag) — damit wirkt schon die ERSTE Eskalation nach 3s spuerbar;
        // Stufe >=2 streckt zusaetzlich den Ribbon-Abtastschritt (im Build-Job).
        public int m_GovernorTier;
        // V429.1: Kometen liegen im Puls-Mesh (Overlay zeichnet sie nur noch im Fallback;
        // V442.19: auch fuer GreenWave — die GW-Ausnahme fiel, Gold lebt im Puls-Mesh).
        // (V442.7: m_GhostInMesh entfiel mit dem Vergleich-Rueckbau.)
        public bool m_PulseMeshActive;

        public void Execute()
        {
            // V427.9: Draw-Call-Budget — bei extremem Zoom-out fallen Baender auf EINE durchgezogene
            // Linie zurueck statt Loecher zu erzeugen; Budget teilt sich Ghost + Live.
            int budget = MAX_DRAWS_TOTAL;

            // V427.12 (Konzept-A-Zutat): Hash-Ausduennung der Schlieren-Schicht statt raeumlicher
            // Budget-Abschneidung — bei Ueberlast wird GLEICHMAESSIG ueber die Stadt duenner gezeichnet
            // (Basisband bleibt IMMER vollstaendig; nur jede n-te Band-Schliere faellt weg).
            // V427.22 (P4, H5): estimatedDraws ignorierte bisher komplett die Streak-Schicht (bis zu
            // MAX_PULSES_PER_BAND=12 zusaetzliche Draws/Band im Nahzoom) -> streakThin griff zu spaet
            // (Trace H5). Herleitung Nahzoom (m_ShowStreaks): Basisband real max. 4 Draws/Band (2 Segmente
            // x [Halo+Fill] bei langen Live-Baendern, DrawRiver Segment-Schleife), hier weiterhin mit 6 veranschlagt
            // (bestehende Headroom-Konstante von V427.15 unangetastet); Streak-Schicht konservativ mit der
            // HAELFTE des harten Deckels (MAX_PULSES_PER_BAND/2=6) statt 0 oder dem vollen Deckel — wegen
            // PULSE_SPACING_MIN=20m braucht ein Band > 240m Laenge fuer volle 12 Schlieren, ein voller
            // Deckel wuerde die Ausduennung staedteweit ueberpessimistisch treiben. Fernzoom (kein
            // m_ShowStreaks): kein Halo, keine Streaks, segCount immer 1 -> real 1 Draw/Band; 4 als
            // Sicherheitsmarge belassen (streakThin wirkt hier ohnehin nicht — der fruehe m_ShowStreaks-
            // Return in DrawRiver macht die Streak-Schleife fern unerreichbar, reine Formel-Symmetrie).
            // V429.2: Die 8er-Herleitung stammt aus der Taper-Aera (V427.34, +2 Ministuecke —
            // entfernt); 8 bleibt als bewusst KONSERVATIVE Fallback-Schaetzung stehen (greift nur
            // noch, wenn das Ribbon-Mesh ausfaellt — dort ist Vorsicht billiger als Praezision).
            // V428.0 (RIBBON): Liegen die Bandkoerper im Mesh, kostet ein Band im Overlay nur noch
            // ~2 Draws (Connector-Segmente; Edge-Baender fast nichts) — die alte 8er-Schaetzung
            // haette streakThin unnoetig hochgetrieben und die PULSE ausgeduennt (das Leben der
            // Visualisierung, UX-Fund der Pre-Test-Review).
            // V441.4 (STRICH-AERA-AUDIT, Zessons "altes darf dem Neuen nicht im Weg stehen"): Die
            // Draw-Schaetzung stammt aus der Overlay-Vollzeit (jedes Band = Strich-Draws). Im
            // Mesh-Normalfall zeichnet das Overlay aber nur noch GreenWave-Baender — die alte
            // Cache-Pauschale (8192 Baender -> streakThin ~6) duennte die Gold-Chase-Pulse der
            // Gruenen Welle grundlos auf 1/6 aus. Jetzt zaehlen nur ECHTE Overlay-Kandidaten
            // (exakter Vorpass, Burst-billig); in jedem Fallback-Fall bleibt die konservative
            // Voll-Cache-Schaetzung unveraendert (dort zeichnet das Overlay wirklich alles).
            int overlayBands = m_Cache.Length;
            if (m_RibbonActive && m_PulseMeshActive)
            {
                // V442.19 (Zessons Testrunde 7 [4]): GW-Gold lebt jetzt komplett im Puls-Mesh —
                // im Vollbetrieb zeichnet das Overlay nur noch Hotspots (+ Fernzoom-Herzschlaege,
                // wenige Draws, der budget-Waechter deckt sie); die alte GW-Zaehlung trieb
                // streakThin grundlos hoch.
                overlayBands = 0;
            }
            // V442.7 (Zessons [7]): der V441.33-Ghost-Anteil der Schaetzung entfiel mit dem
            // Vergleich-Rueckbau — overlayBands zaehlt nur noch den Live-Cache.
            int estimatedDraws = m_ShowStreaks
                ? overlayBands * (m_RibbonActive ? 2 : 8) + overlayBands * (MAX_PULSES_PER_BAND / 2)
                : overlayBands * 4;
            // V428.0b (Governor E7): Stufe >=1 = Puls-Ausduennung (+1 ab Tier 1, +2 ab Tier 2,
            // gedeckelt) — erste spuerbare Entlastung sofort nach dem ersten Dwell, nicht erst
            // nach zweien (Pruefer-Fund Tier-1-Leerlauf).
            int streakThin = 1 + estimatedDraws / math.max(1, MAX_DRAWS_TOTAL) + math.min(2, math.max(0, m_GovernorTier));

            // V442.7 (Zessons [7]): Ghost-Vorlauf entfernt — nur noch der Live-Cache.
            for (int i = 0; i < m_Cache.Length; i++)
                DrawRiver(m_Cache[i], ref budget, i, streakThin);

            // V427.7 (Option C): Ziel-Hotspots — pulsierende Kreise (max. 24, kein Budget-Abzug).
            // Puls aus m_ScrollTime (N16-konform, main-thread akkumuliert), Phasen-Offset
            // pro Index, damit nicht alle Kreise synchron atmen. DrawCircle-Signatur: OverlayRenderSystem.cs:138;
            // neutrale direction (0,1) wie Vanilla GuideLinesSystem.cs:684.
            // V442.19 (Zessons Testrunde 7 [5], "gehen visuell unter"): Das Overlay rendert
            // UNTER dem Band-Mesh — die Kreise wurden von den Baendern uebermalt. Im Normal-
            // betrieb zeichnet jetzt das PULS-MESH die Hotspots als weiche Vertex-Scheiben
            // OBEN (EmitHotspot); dieser Overlay-Pfad bleibt reiner Fallback. Der Radius
            // nutzt im Fallback weiter die alte Gewichts-Formel (m_Radius waere hier ohne
            // Welt-Konstanz-Deckel irrefuehrend gross im Nahzoom — Alt-Look ist akzeptiert).
            // V442.32: GW-WELLENLINIE — Overlay-FALLBACK (Puls-Mesh inaktiv): statische duenne gruene
            // Kurve je Segment (die Welle selbst lebt nur im Vertex-Pfad; hier zaehlt Sichtbarkeit).
            if (!m_PulseMeshActive)
            {
                for (int g = 0; g < m_GwSegments.Length; g++)
                {
                    GwSegment gs = m_GwSegments[g];
                    if (m_GwFilterGroupId > 0 && gs.m_GroupId != m_GwFilterGroupId) continue; // V443.55
                    m_Buffer.DrawCurve(GW_LINE_EDGE, GW_LINE_CORE, 0.6f, OverlayRenderSystem.StyleFlags.Projected,
                        gs.m_Curve, 1.6f, new float2(1f, 1f));
                }
            }
            if (!m_PulseMeshActive)
            {
                for (int i = 0; i < m_HotspotCache.Length; i++)
                {
                    HotspotInstance hotspot = m_HotspotCache[i];
                    float pulse = 1f + 0.10f * math.sin(m_ScrollTime * 2.5f + i * 0.7f);
                    float diameter = (32f + 72f * hotspot.m_Weight01) * pulse;
                    Color fill = HOTSPOT_FILL;
                    fill.a = 0.18f + 0.22f * hotspot.m_Weight01;
                    m_Buffer.DrawCircle(HOTSPOT_OUTLINE, fill, 2f, OverlayRenderSystem.StyleFlags.Projected,
                        new float2(0f, 1f), hotspot.m_Position, diameter);
                }
            }
        }

        // V427.9: DER FLUSS v3 — durchgehendes Basisband (Gradient-Segmente, KEINE Luecken) + darueber
        // laufende Puls-Kometen. Puls-TEMPO = Geschwindigkeit (die Pulse sind die Autos), Puls-DICHTE =
        // Verkehrsmenge, Stau = langsame UND dicht aufgerueckte Pulse. (Gruene Welle: bis V442.31 Gold-
        // Kontur + Gold-Chase-Pulse hier — seit V442.32 eigenstaendige Wellenlinie, s. Execute-Fallback.)
        private void DrawRiver(in FlowRiverInstance band, ref int budget, int index, int streakThin)
        {
            // V441.20 (JEDEN-FRAME-PFAD, Perf): "Nichts zu tun"-Frueh-Ausstieg GANZ nach vorn.
            // Im Regelfall (Mesh traegt Koerper UND Boote) hatte dieser Job pro Band trotzdem
            // die volle Struct-KOPIE (FlowRiverInstance ~320 Byte: 3x Bezier4x3 + 4x float4 +
            // 2x Color + ...), eine Zoom-Skala und zwei Clamps zu zahlen, bevor er beim
            // identischen Return unten (s. "m_PulseMeshActive && ribbonBody") ankam — bei
            // Zessons' geloggten 7160 Baendern sind das ~2.3MB Kopien pro Frame fuer nichts.
            // Jetzt: Parameter per 'in' (die Methode schreibt band NIE — am Code geprueft) und
            // Ausstieg vor jeder Rechnung. (V442.7: ghost entfernt. V442.19: der Satz "GW-Gold
            // lebt im Overlay" aus diesem Kommentar ist Geschichte — GW-Baender returnen im
            // Vollbetrieb jetzt ebenfalls frueh, s. gwOverlayGold-Block unten.)
            // V442.19 (Zessons Testrunde 7 [4]): GreenWave lebt im Normalbetrieb KOMPLETT im
            // Vertex-Pfad (Koerper im Ribbon-Mesh seit V442.9; Gold-Ader, Gold-Wellen UND Boote
            // seit V442.19 im Puls-Mesh — das Overlay renderte UNTER dem Band-Mesh und riss als
            // Band-lokale Strich-Zeichnung an jeder Segmentgrenze Fugen, Testrunde-7-Befund).
            // Das Overlay traegt GW-Gold nur noch in ZWEI Fallbacks:
            //   (a) Puls-Mesh fehlt          -> Herzschlag + Chase-Pulse (Boote-Ersatz-Notbetrieb);
            //   (b) Fernzoom (!m_ShowStreaks) -> nur Herzschlag (das Puls-Mesh ist dort aus,
            //       der Korridor braucht trotzdem seine Markierung).
            // m_RibbonActive false bleibt der Voll-Fallback: kompletter Alt-Strich-Koerper
            // inkl. Gold-Casing, unveraendert.
            // V442.32: KEINE GW-Sonderpfade mehr — Baender auf Korridoren sind normale Baender; die
            // Wellenlinie lebt im Puls-Mesh (EmitGreenWaveLine) bzw. im Fallback unten (Execute).
            bool ribbonBody = m_RibbonActive;
            if (ribbonBody && (m_PulseMeshActive || !m_ShowStreaks))
                return;
            // V427.13 KARTOGRAFIE-GRAMMATIK: bildschirm-konstante Breite — Welt-Breite skaliert mit der
            // Kamerahoehe, die Linie bleibt auf JEDER Zoomstufe ~3-5px schlank (Karten-App-Prinzip;
            // die Erkenntnis nach 3 Optik-Runden: Welt-Meter sind auf jeder Zoomstufe falsch).
            float zoomScale = ComputeZoomScale(m_ViewDistance); // V429.2: eine Formel-Quelle
            float widthStart = math.clamp(band.m_WidthStart * zoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
            float widthEnd = math.clamp(band.m_WidthEnd * zoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);

            // Planungszoom: Kreuzungs-Delta ausblenden — ABER die Top-2-Stroeme jeder Kreuzung bleiben
            // (V427.13: sie tragen die Linie optisch DURCH die Kreuzung; ohne sie riesse das Ausblenden
            // an jeder Kreuzung eine sichtbare Luecke). Volle Abbiege-Details erst im Nahzoom.
            // V427.13b (B4): Hysterese-Bool statt Roh-Schwelle (kein Ploppen beim Durchzoomen).
            // V434.3 (Ganzbase-Scan HIGH-2): GOLD-Ausnahme — GW-Connectors verschwanden ab
            // CONNECTOR_LOD komplett, wenn nicht Top-2-dominant -> Gold-Korridore rissen auf
            // Planungszoom an jeder Kreuzung. (V442.19: GW erreicht diese Zeile nur noch in den
            // Overlay-FALLBACKS — dort haelt die Ausnahme den Fallback-Korridor weiter zusammen;
            // die alte "SkipForRibbon"-Begruendung fiel mit V442.9.) Kosten vernachlaessigbar.
            if (band.m_IsConnector && !m_ShowConnectorDetail && !band.m_IsDominant)
                return; // V442.32: GW-Ausnahme entfaellt (kein Fallback-Korridor mehr im Overlay)

            // V428.0 (RIBBON Stufe 1): Liegt der Koerper dieses Bandes im FlowRibbon-Mesh, zeichnet
            // das Overlay hier NUR noch die Pulse darueber — Main-Thread-konsistentes
            // m_RibbonActive, dadurch nie doppelt gezeichnet und nie ein Loch (Mesh leer/
            // Fernzoom -> m_RibbonActive false -> Overlay uebernimmt wie bisher).
            // V428.1 (Stufe 2): auch Connector-Fasern liegen im Mesh. V428.2: das Mesh traegt
            // MEHR als das Overlay je zeichnen wuerde (alle Fasern statt nur Dominante ab 700m) —
            // Doppelzeichnung bleibt unmoeglich: nicht-dominante Connectors verlassen diese
            // Methode schon im LOD-Return oben.
            // V442.9 (Zessons [3]): AUCH GreenWave-Koerper liegen jetzt im Mesh (SkipForRibbon
            // entfernt). Bei aktivem Mesh zeichnet das Overlay fuer GW-Baender KEINEN Koerper
            // mehr, sondern nur die Gold-ANIMATION (Herzschlag-Linie unten + Chase-Pulse) —
            // der Alt-Strich-Koerper bleibt allein der Voll-Fallback (Mesh aus/leer).
            if (!ribbonBody)
            { // V428.0: Klammer umfasst den kompletten Koerper-Pfad (Fallback+Segmente; Taper V429.2 entfernt)

            // Budget-Waechter (V427.12): reicht es nicht mehr fuer ein volles Band, sofort auf die
            // durchgezogene Linie ausweichen — verhindert halb gezeichnete Baender (Loch-Verbot).
            if (budget < 3)
            {
                Color fallback = Color.Lerp(band.m_ColorStart, band.m_ColorEnd, 0.5f);
                m_Buffer.DrawCurve(fallback, fallback, 0f, band.m_Style, band.m_Curve,
                    (widthStart + widthEnd) * 0.5f, new float2(1f, 1f));
                budget--;
                return;
            }

            // ---- Basisband (V427.11): nur noch 1-2 Gradient-Segmente — die Node-Glaettung traegt die
            // weichen Nachbarschafts-Uebergaenge; Intra-Band-Gradient lohnt nur nah + auf laengeren Baendern ----
            // V427.26 (W3-U3): Connector-Boegen mit eigener, niedrigerer Split-Schwelle -> ihr kurzer
            // Bogen zeigt den Start->End-Farbverlauf statt einer einzigen Mittelfarbe.
            float segSplitLen = band.m_IsConnector ? CONNECTOR_SEGMENT_SPLIT_LENGTH : SEGMENT_SPLIT_LENGTH;
            int segCount = (band.m_Length > segSplitLen && m_ShowStreaks) ? 2 : 1;
            // V429.2 (Fensterkurbel-Ausbau): die V427.34-Taper-Ministufen sind entfernt — nach
            // der Mesh-Migration lief dieser Block nur noch im (praktisch nie aktiven) Nahzoom-
            // Fallback und stufte dort, was das Ribbon laengst stetig kann.
            for (int i = 0; i < segCount && budget > 0; i++)
            {
                float ta = (float)i / segCount;
                float tb = (float)(i + 1) / segCount;
                float tm = (ta + tb) * 0.5f;
                Color color = Color.Lerp(band.m_ColorStart, band.m_ColorEnd, tm);
                float width = math.lerp(widthStart, widthEnd, tm);
                // V427.13: Connectors im Nahzoom leicht zurueckgenommen (Delta bleibt lesbar, dominiert nicht)
                if (band.m_IsConnector)
                    color.a *= CONNECTOR_ALPHA_MUL;
                // Sackgassen-Fade: erstes/letztes Segment laeuft in Alpha aus (elegantes Netz-Ende).
                // V427.10 (Audit LOW-1): EINMAL anwenden — bei segCount==1 treffen sonst FadeStart UND
                // FadeEnd dieselbe Iteration (0.6*0.6 = zu dunkel fuer isolierte Kurz-Stummel).
                if ((band.m_FadeStart && i == 0) || (band.m_FadeEnd && i == segCount - 1))
                    color.a *= segCount > 1 ? 0.45f : 0.6f;
                // V427.15 HALO: im Nahzoom traegt ein breiter, stark transparenter Unterzug den weichen
                // Aussensaum (Zessons: "nach aussen ausfadend" — Quer-Fading kann DrawCurve nicht; der
                // Unterzug simuliert es). Das dunkle Casing uebernimmt erst auf Kartenzoom (knackige Linie).
                // V427.17 RUNDE KAPPEN (Recherche-Fund: DrawCurve-roundness-Overload, OverlayRenderSystem.cs:245/:251;
                // Traffic-Praezedenz OverlayRenderingHelpers.cs:37): AUSSEN-Enden runden.
                // V427.18 (P3-Fugen-Fix): NUR an echten Enden (Sackgasse/Kreuzung, m_RoundStart/End) —
                // an Durchlauf-Stoessen stumpf, sonst frisst die Rundung an jeder Edge-Grenze Deckkraft
                // (Perlenketten-Fugen; Kappen-Geometrie-Beleg GuideLinesSystem.cs:3137-3139).
                // [SICHER] roundness.x=Kurvenstart(a)/.y=Kurvenende(d) — V427.21 (C4): belegt ueber
                // Vanilla GuideLinesSystem.cs:670-674 (Decomp): MathUtils.Divide(input, out output,
                // out output2, t) teilt eine Bezier bei t; die START-Haelfte "output" ([0,t], echtes
                // Aussenende = input.a) wird mit roundness=(1,0) gezeichnet, die END-Haelfte "output2"
                // ([t,1], echtes Aussenende = input.d) mit (0,1) — echtes Aussenende=1, interne
                // Schnittstelle (der gemeinsame Trennpunkt)=0. Cross-verifiziert an den Divide-Ausgabe-
                // Zuordnungen in Game.Zones.BlockSystem.cs:358-398 (out-Reihenfolge = [0,t]/[t,1] in
                // beiden Trimm-Richtungen) und Game.Tools.NodeReductionSystem.cs:504-525.
                float rS = band.m_RoundStart ? 1f : 0f;
                float rE = band.m_RoundEnd ? 1f : 0f;
                float2 segRoundness = segCount == 1
                    ? new float2(rS, rE)
                    : (i == 0 ? new float2(rS, 0f) : new float2(0f, rE));
                Bezier4x3 cutCurve = MathUtils.Cut(band.m_Curve, new float2(ta, tb)); // V427.28: einmal schneiden statt zweimal
                // V427.22 (P4, H5): Halo NICHT auf Connector-Baendern — Connectors sind ohnehin schon per
                // CONNECTOR_ALPHA_MUL gedimmt UND schmal (Mund-Slot-Breite; die alte Konstante CONNECTOR_WIDTH ist seit V442.13 Geschichte); ein zusaetzlicher HALO_WIDTH_FACTOR
                // =1.9x breiter Unterzug traegt dort kaum sichtbaren Mehrwert, stapelt aber an einer 4-Arm-
                // Kreuzung mit bis zu 12 ueberlappenden Connector-Baendern massiven, raeumlich konzentrierten
                // Overdraw genau an der teuersten Stelle (Trace H5: bis zu ~168 Draws/Kreuzung).
                if (m_ShowStreaks && !band.m_IsConnector && budget > 1)
                {
                    Color halo = color;
                    halo.a *= HALO_ALPHA_FACTOR;
                    m_Buffer.DrawCurve(halo, halo, 0f, band.m_Style,
                        cutCurve, width * HALO_WIDTH_FACTOR, segRoundness);
                    budget--;
                }
                // V427.13 CASING: dunkle Kontur = kartografisch knackige Linie auf jedem Untergrund;
                // Gruene Welle ersetzt das Casing durch den goldenen HERZSCHLAG (2s-Sinus, korridorsynchron).
                Color outline;
                float outlineWidth;
                // V427.13b (B3): KEINE Meter-Boeden mehr — der fixe 0.2m-Rand frass auf duennen Linien
                // bis zu 45% der Fuellung (Vanilla-Konvention: Outline stets winzig ggue. width).
                // Subpixel-Casing degradiert stattdessen einfach unsichtbar.
                if (m_ShowStreaks) // V442.32: GW-Gold-Casing entfaellt
                {
                    // V427.15: Nahzoom ohne Casing — der Halo definiert die Kante weich statt hart
                    outline = color;
                    outlineWidth = 0f;
                }
                else
                {
                    outline = CASING_COLOR;
                    outline.a = color.a;
                    outlineWidth = width * CASING_WIDTH_FACTOR;
                }
                m_Buffer.DrawCurve(outline, color, outlineWidth, band.m_Style,
                    cutCurve, width, segRoundness);
                budget--;
            }

            } // V428.0: Ende Koerper-Pfad (ribbonBody-Baender springen direkt zu den Pulsen)

            // V442.32: Gold-Herzschlag (V442.9) entfaellt — GW ist eine eigenstaendige Wellenlinie.

            // V427.10/13b Zoom-LOD: oberhalb der Schwelle sind Schlieren subpixelig — komplett skippen
            // (Farbe/Breite des Basisbands tragen die Information aus der Distanz; Hysterese-Bool B4)
            if (!m_ShowStreaks)
                return;
            // V429.1: Kometen liegen im Puls-Mesh — das Overlay zeichnet Pulse nur noch im
            // Fallback (Puls-Mesh leer/inaktiv). V442.19: GW-Baender erreichen diese Zeile im
            // Vollbetrieb gar nicht mehr (frueher Return oben); im gwOverlayGold-Fallback (a)
            // laufen ihre Chase-Pulse hier als Boote-Ersatz weiter.
            if (m_PulseMeshActive && ribbonBody)
                return;

            // ---- Pulse: helle Kometen UEBER dem Band ----
            // Stau-Signal: unter ~30% Relativtempo ruecken die Pulse dicht auf (Stossstange-an-Stossstange)
            // und werden kuerzer — dichte, kriechende Punkte = unuebersehbare Warteschlange.
            // ---- V427.12: GEFLOCHTENE STROEMUNG — Schlieren gleiten abwechselnd auf Mitte/L-Webe/R-Webe.
            // Hash-Ausduennung bei Ueberlast (gleichmaessig statt raeumlich abgeschnitten). Bei Stau
            // (Speed < COLLAPSE_SPEED) STRUKTUR-KOLLAPS: alle Schlieren ziehen auf die Mittelbahn
            // (Konzept-B-Signatur) + Gerinnen (dicht/kurz) aus dem bestehenden Jam-Mechanismus. ----
            if (streakThin > 1 && ((uint)(index * 2654435761u) % (uint)streakThin) != 0u)
                return;

            bool collapsed = band.m_Speed < COLLAPSE_SPEED;
            // V427.13b (B6): Umbenennung jam -> freeFlow — die Variable ist 1 bei FREIER Fahrt
            // (der alte Name log jeden Leser an; Verhalten unveraendert).
            float freeFlow = math.saturate(band.m_Speed / 0.3f);
            float spacing = math.lerp(PULSE_SPACING_MAX, PULSE_SPACING_MIN, band.m_Volume01)
                * math.lerp(0.45f, 1f, freeFlow);
            // V427.22 (P4, H5): Connector-Baender bekommen nur die HALBE Puls-Kappe (lokale Variable,
            // keine neue Konstante) — an einer 4-Arm-Kreuzung koennen bis zu 12 Connector-Baender
            // uebereinanderliegen (Trace H5), jedes mit vollen 12 Streaks waere massiver, raeumlich
            // konzentrierter Overdraw genau an Kreuzungen; Connectors sind ohnehin per
            // CONNECTOR_ALPHA_MUL gedimmt, weniger Streaks fallen optisch kaum auf.
            int maxPulses = band.m_IsConnector ? MAX_PULSES_PER_BAND / 2 : MAX_PULSES_PER_BAND;
            // V427.13b (B5): lange Edges — spacing strecken statt nach maxPulses Schlieren abzureissen
            // (640m-Autobahn-Edge bekam sonst nur aufs erste Drittel Stroemung).
            if (band.m_Length > maxPulses * spacing)
                spacing = band.m_Length / maxPulses;
            float streakLength = math.lerp(PULSE_LEN_JAM, PULSE_LEN_FREE, freeFlow);
            // V427.25b (Zessons: "Boote fahren so ein, wie sie ausfahren"): Puls-Kette WELT-verankert
            // statt band-lokal — an Durchlauf-Stoessen (eine Strasse, mehrere Edges) fuhr die naechste
            // Kette sonst mit zufaelligem Versatz an (Bandlaenge mod spacing = Sprung an jeder Naht).
            // Anker = Projektion des Band-Anfangs auf die lokale Fahrtrichtung: an kollinearen Stoessen
            // ist der Anker stetig -> die Kometen laufen nahtlos ueber die Segmentgrenze, solange
            // Tempo/Dichte der Nachbarn aehnlich sind (gleiche Strasse). Tempo-Wechsel (Stau-Beginn)
            // bricht weiterhin sichtbar — das ist Information, kein Fehler.
            float2 travelDir = math.normalizesafe((band.m_Curve.b - band.m_Curve.a).xz, new float2(0f, 1f));
            float worldAnchor = math.dot(band.m_Curve.a.xz, travelDir);
            float phase = math.fmod(m_ScrollTime * SCROLL_BASE * (0.25f + 1.75f * band.m_Speed) - worldAnchor, spacing);
            if (phase < 0f)
                phase += spacing; // fmod erbt das Vorzeichen des Dividenden — Kette braucht [0, spacing)
            int streakCount = 0;
            for (float d = phase - spacing; d < band.m_Length && streakCount < maxPulses && budget > 0; d += spacing)
            {
                float t0 = math.saturate(d / band.m_Length);
                float t1 = math.saturate((d + streakLength) / band.m_Length);
                if (t1 - t0 < 1e-4f)
                    continue;
                float tm = (t0 + t1) * 0.5f;
                // Wasser-Reflex statt Boot: subtil aufgehellt, halbtransparent (v4-Klotz-Lehre)
                Color streak = StreakTint(Color.Lerp(band.m_ColorStart, band.m_ColorEnd, tm)); // V441.31: dieselbe Quelle wie der Mesh-Pfad
                streak.a = STREAK_ALPHA;
                // V427.16: absoluter Puls-Deckel — auf breiten Verkehrsmenge-Baendern wurden die Pulse
                // sonst wieder zu Platten (v4-Klotz-Lehre: Lichter tragen Bewegung, nicht Flaeche).
                float width = math.min(math.lerp(widthStart, widthEnd, tm) * 0.7f, PULSE_MAX_WIDTH);
                // Bahn-Wahl: rotierend Mitte -> L-Webe -> R-Webe; Connectors bleiben mittig;
                // KOLLAPS zwingt alles auf die Mitte (die Floechtung "faellt zusammen")
                Bezier4x3 path = band.m_Curve;
                if (!collapsed && !band.m_IsConnector)
                {
                    int lane = streakCount % 3;
                    if (lane == 1) path = band.m_WeaveL;
                    else if (lane == 2) path = band.m_WeaveR;
                }
                // V427.17: beidseitig runde Kappen — aus den Klotz-Pulsen werden Pillen/Kometen
                m_Buffer.DrawCurve(streak, streak, 0f, band.m_Style,
                    MathUtils.Cut(path, new float2(t0, t1)), width, new float2(1f, 1f));
                streakCount++;
                budget--;
            }
        }

    }
}
