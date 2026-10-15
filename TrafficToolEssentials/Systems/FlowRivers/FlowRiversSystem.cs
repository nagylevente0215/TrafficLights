// V427.0: Flow Rivers — Verkehrsfluss-Baender auf dem Strassennetz (TTE 3.1).
// VERBINDLICHE Referenzen: workspace/2026-07-06/Flow_Rivers_Implementation_Guide.md (NIEMALS N1-N28!)
// + workspace/2026-07-15/V429_Sankey_Kreuzung_Konzept.md (Quellseite §B1-B9)
// + workspace/2026-07-15/V432_StufeC_Empfangsseite_Konzept.md (Empfangsseite §C1-C9).
// ARCHITEKTUR (Kopf-Stand V442.1 — MOUTH-LOFT, ingame-bewiesen Testrunde 1; Architektur-Doc
// workspace/2026-08-10/V442_0_Mouth_Loft_Architektur.md, Befunde V442_1_Testrunde1_Befunde.md):
// DREI Saeulen —
// (1) AggregateFlowJob (Burst, gated: Netz/Timer/Kamera/Zoom-Delta) fuellt den persistenten Cache.
//     Kreuzungen (>=3-Arm-Nodes) = MOUTH-LOFT (EmitLoftBands, RiverIterator.Loft.cs): Quell- und
//     Ziel-Mund (Haltelinien) werden in SLOTS partitioniert (Anteile = sharePre/connWidthPre-
//     Sankey-Kette, Sortierung ueberkreuzungsfrei); jedes Band ist die Flaeche zwischen ZWEI
//     FitCurve-Kanten mit GEMEINSAMEN Arm-Tangenten — Buendigkeit/Masseerhalt sind Eigenschaften
//     der Partition, Kontakt zwischen Baendern existiert NUR an den Muendern, KEINE Meter-
//     Konstante im Pfad. Der V430-V441-Sankey-Treiber (Trunk/Peel/Collector, Faecher, Naht-
//     Vererbung, Mates) ist seit V442.1 ENTFERNT (Rueckbau Phase 1/2a; Referenz: Zessons-Backup
//     V441.104). Seine EmitRibbon-/EmitPulses-/Pass-3-Spiegelbloecke existieren noch und laufen
//     fuer Edges mit konstant-0-Flags durch — sie fallen mit Rueckbau Phase 2b.
// (2) MESH-Pfad (Standard auf ALLEN Zoomstufen seit V434.0): RibbonBuildJob (Bandkoerper,
//     Weld+Warp an Edge-Naehten, EmitLoftRibbon fuer Kreuzungsbaender, Vertex-Budget-Gate)
//     + PulseBuildJob (Kometen, per Frame; Loft-Boote seit V442.1 auf der Renderzeit-Mesh-Mitte
//     via BuildLoftEdges — geteilte Formel-Quelle mit dem Bandkoerper; V442.19: traegt auch
//     die komplette GreenWave-Gold-Schicht — statische Korridor-Ader + synchrone Gold-Wellen —
//     und die Boote fahren auf GW-Korridoren wie ueberall)
//     -> FlowRibbonRenderSystem (eigene Meshes, Per-Vertex-Breite/Farbe/Alpha, Pipeline-Hook).
// (3) OVERLAY-Pfad (DrawFlowJob, jeden Frame): Hotspot-Kreise, Loch-Verbot-Fallback (Mesh
//     leer/Material fehlt) und GW-Gold-FALLBACK (Fernzoom-Herzschlag bzw. Herzschlag+Chase,
//     wenn das Puls-Mesh fehlt — im Vollbetrieb zeichnet das Overlay fuer GW NICHTS, V442.19).
// Governor (E7): Render-Frame-EMA drosselt Puls-Dichte/Sample-Schritt bei Last.
// Read-only auf Vanilla-Daten, NULL Serialisierung, kein Save-Impact.
// LESEHINWEIS (~34% dieser Datei sind Kommentare, bewusst): Beweis-/Rationale-Kommentare
// ("NIEMALS", "REVERTIERT", Formel-Herleitungen) dokumentieren ingame-verifizierte Entscheide —
// sie sind Teil der Qualitaetssicherung dieses Systems und duerfen nicht entfernt werden.
using C2VM.TrafficToolEssentials.Components; // V427.4: CustomTrafficLights (Feature 3 — Green-Wave-Overlay)
using Colossal.Collections;              // NativeQuadTree<,>, INativeQuadTreeIterator<,>, IUnsafeQuadTreeIterator<,>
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
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe;        // V442.38: JobsUtility (Worker-Zahl, MaxJobThreadCount)
using Unity.Mathematics;
using UnityEngine;                       // Color (nur als blittables Feld; Time.* NIE im Job)

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRiversSystem : GameSystemBase
{
    // V427.0: Startwerte fuer die Schritt-8-Messung (Guide §6.4) — danach tunen.
    // V427.9: BASISBAND+PULS-REDESIGN (Zessons: "keine Luecken, deutlichere Farben, kein Ueberlappen").
    // Durchgehendes Farbband pro Richtung (Gradient-Segmente, LUECKENLOS) + darueber laufende helle
    // Puls-Kometen: Puls-TEMPO = Geschwindigkeit (die Pulse SIND die Autos), Puls-DICHTE = Verkehrsmenge,
    // Stau = Pulse werden langsam UND ruecken dicht auf (Stossstange-an-Stossstange, unuebersehbar).
    // Design-Vorbilder (Web-Recherche): Windy.com-Partikelstroeme, Google/Apple-4-Stufen-Ampel,
    // ColorBrewer-RdYlGn-Rampe; Richtungs-Baender liegen auf der GEMITTELTEN Lane-Mittellinie je
    // Richtung (kein Ueberlappen der Gegenrichtung).
    // V427.11 "Adern & Lichter" — PROPORTIONALE Breiten (Zessons-Modell): jede Strasse ist ihr eigener
    // Kontext. Die Staffelung 2x2/2x3/asymmetrisch/2x4 ergibt sich AUTOMATISCH aus den gezaehlten
    // Kfz-Lanes je Richtung (nFwd/nBwd): Basis = LaneZahl x Nominalbreite, Ader belegt 30-45% davon.
    private const float LANE_NOMINAL_WIDTH = 4f;     // m je Kfz-Spur (Richtungs-Fahrbahn-Basis)
    // V441.60 (JENS-ENTSCHEID, Sankey-Kontrast): Spreizung der Beziehungsanteile innerhalb eines
    // Arms. 1.0 = exakt proportional (Zustand bis V441.59), groesser = Hauptstrom betonter.
    // NACHGERECHNET an den beiden Faellen, um die es geht:
    //   50/25/25  ->  59/21/21   (Verhaeltnis Haupt/Neben 2,00 -> 2,83)
    //   40/30/30  ->  44/28/28   (Verhaeltnis 1,33 -> 1,54)  <- der Fall, der bisher unterging
    // 1.5 bewusst moderat: bei 2.0 wuerde aus 40/30/30 bereits 47/26/26, und ein abgelesener
    // Anteil laege 7 Punkte neben der Wahrheit. Die Kurve soll den Hauptstrom AUFFINDBAR machen,
    // nicht die Zahlen ersetzen.
    // WAS SIE NICHT ANTASTET: Masseerhaltung (die Renormierung holt die Summe exakt auf die
    // Arm-Ader zurueck), Naht, Mundbreite, Farbe. Sie wirkt AUSSCHLIESSLICH auf die Aufteilung
    // innerhalb eines Arms.
    // WAS SIE MITZIEHT (V442.13 nachgezogen — die alte Liste nannte Sankey-Konsumenten):
    // die Loft-Slot-Partition (Slots als Anteile der Mundbreite, EmitLoftBands) und die
    // Bauzeit-Fallback-Mundbreiten — connWidthPre ist seit dem Rueckbau die EINZIGE
    // Aufteilungs-Quelle je Arm. Monotonie bleibt: pow aendert keine Ordnung (a > b => a^g > b^g).
    private const float SANKEY_GAMMA = 1.5f;
    private const float ADER_FILL_MIN = 0.30f;       // Belegungsanteil bei Volumen 0
    private const float ADER_FILL_MAX = 0.45f;       // Belegungsanteil bei Volumen 1
    private const float ADER_MIN = 1.0f;             // harte Meter-Clamps
    // V441.34 (JENS: "Stellen, wo das visuelle Ergebnis GERATEN wird" — hier war eine):
    // ADER_MAX stand auf 5,0m, einer Zahl ohne Herleitung. Sie hat die STRASSEN-HIERARCHIE
    // ab 4 Spuren zerstoert: basis*fill ist n*4m*0,30..0,45, also n*1,2..1,8m —
    //   3-spurig  12m * 0,4 = 4,8m  -> geht durch
    //   4-spurig  16m * 0,4 = 6,4m  -> auf 5m geklemmt
    //   6-spurig  24m * 0,4 = 9,6m  -> auf 5m geklemmt
    // Eine 4-spurige Hauptstrasse und eine 8-spurige Autobahn wurden damit IDENTISCH breit
    // gezeichnet. Genau an den grossen Kreuzungen, die visuell am meisten hergeben sollen,
    // war die wichtigste Breiten-Aussage tot.
    // DIESELBE FEHLERKLASSE WIE DER V441.32-MINDEST-CLAMP: ein Bauzeit-Deckel fuer ein
    // Renderzeit-Problem. Und er war sogar doppelt gemoppelt UND bindend zugleich — der
    // gezeichnete Deckel DRAW_WIDTH_MAX (16m) kann bei ZOOM_SCALE_MAX 2,8 erst ab 5,7m
    // Weltbreite greifen, kam also NIE zum Zug, weil ADER_MAX vorher klemmte. Das erklaert
    // auch die bisher unauffaellige Log-Zahl `WClampMax=0`: nicht "kein Band ist zu breit",
    // sondern "kein Band kommt jemals dort an".
    // NEUER WERT ABGELEITET, NICHT GERATEN: die breiteste reale CS2-Richtung hat ~6 Kfz-Spuren
    // (Autobahn), also 6 * LANE_NOMINAL_WIDTH * ADER_FILL_MAX = 6*4*0,45 = 10,8m. 11m deckt
    // damit JEDE reale Strasse ab, ohne sie zu beschneiden; die Begrenzung uebernimmt wieder
    // DRAW_WIDTH_MAX — bildschirmkonstant und zoomrichtig, also am richtigen Ort. Der Clamp
    // bleibt als Sicherung gegen degenerierte Prefab-Daten (Mod-Strassen mit absurden
    // Spurzahlen) bestehen, ist aber im Normalbetrieb nicht mehr die bindende Groesse.
    // GEGENPROBE IM LOG: `AderMax` zaehlt ab jetzt, wie viele Baender den Deckel beruehren —
    // vorher war das voellig unbeobachtet (es gab nur die GEZEICHNETEN Clamps WClampMin/Max,
    // und die konnten den Bauzeit-Deckel per Konstruktion nicht sehen).
    private const float ADER_MAX = 11.0f;
    // (CONNECTOR_WIDTH 1.4f: V442.37 Polish — seit V442.13 ohne Leser [Compiler-Beweis], entfernt; Connector-Breiten kommen aus den Mund-Slots.)
    // Historisch (V428.1): konstanter Dimmer des Kreuzungsinneren ("Pulse tragen Bewegung").
    // V437.0: nur noch der BODEN der Mund-Alpha-Rampe im Mesh-Pfad (Bandmitte; an Arm-Muendern
    // laeuft die Deckkraft auf 1.0, s. EmitRibbon) — im Overlay-Fallback-Pfad weiterhin konstant.
    // V441.1 (VOLL-OPAK, Zessons-Test V441 Punkte 1+2 "Uebergaenge nicht kantenfrei / Schwummriges
    // verschlimmert Kanten"): 0.55 -> 1.0 — die NAEHTE waren seit V438.0 opak, aber der Band-
    // KOERPER stand auf 0.55: JEDE Ueberlappung kreuzender Baender erzeugte Helligkeitsstufen +
    // sichtbare Kanten des oberen Bands, und halbtransparente Zonen lasen sich als "schwummrig".
    // Mathematisch ist a=1.0 die exakte Loesung (Beweis wie V438.0-Naht: Overdraw saturiert,
    // Kanten gleichfarbiger Baender unsichtbar); die Schichtung regelt die Dominanz-Malerordnung
    // (V438.3, U-Bahn-Plan-Grammatik). Der V427.11-"Delta-Look" (transparentes Kreuzungsinnere)
    // ist damit BEWUSST beendet — der Naht-Look von V438.0 (ingame-bestaetigt) gilt jetzt ueberall.
    private const float CONNECTOR_ALPHA_MUL = 1.0f;
    private const float SEGMENT_SPLIT_LENGTH = 40f;  // nur laengere Baender bekommen nah 2 Gradient-Segmente (sonst 1)
    // V427.26 (W3-U3): Connector-Boegen sind kurz (curveLen ~ dist*1.1, meist 10-40m). Mit der 40m-
    // Edge-Schwelle bekamen sie fast immer nur 1 Segment -> der ganze Bogen in EINER Mittelfarbe
    // (Color.Lerp(start,end,0.5)), der node-geglaettete Start->eigener-End-Farbverlauf ging verloren.
    // Eigene, niedrigere Connector-Schwelle laesst den Bogen seinen Verlauf innerhalb kurzer Laenge zeigen.
    private const float CONNECTOR_SEGMENT_SPLIT_LENGTH = 12f;
    // V427.34 (WURZEL-FIX "Band schneidet Meter vor der Kreuzung ab", Zessons-Testrunde): Edges tragen
    // Lane-TEILSTUECKE, die mitten auf der Edge enden (EdgeDelta-Subranges; Decomp-Beweis EdgeLane.cs:
    // die Serialisierung hat EIGENE Kompressions-Codes fuer (0,0.5)/(0.5,1)/... — Halbstuecke sind
    // Regelfall, kein Exot). Deren .a/.d-Punkte zogen die Anker-Mittel systematisch VON der Kreuzung
    // weg (Band endet zu frueh, Connectors setzen zu frueh an, Bezier kaputt) und machten 2-Arm-
    // Seam-Anker schief (Flurstrassen-Knicke). In die Anker-Mittel zaehlen jetzt NUR Lanes, deren
    // Endpunkt das Edge-Ende am Node BERUEHRT (Delta <= 0.01 bzw. >= 0.99; echte Werte sind exakt
    // 0/0.5/1). Breite/Farbe/Volumen bleiben bewusst auf der VOLLEN Lane-Menge (V427.11-Semantik).
    private const float EDGE_DELTA_TOUCH = 0.01f;
    // V427.34 (Zessons Stufe 2 "Taille zu Bauch"): Kreuzungs-Muender verjuengen sich im Nahzoom auf den
    // letzten Metern zur Taille, aus der das (per FAN_SLOT_COMPRESS gebuendelte) Faser-Buendel
    // entspringt — Band und Faecher lesen sich als EIN Fluss-Koerper (Konfluenz statt harter Schnitt).
    // V429.2 (Fensterkurbel-Ausbau): TAPER_LEN/TAPER_MIN_BAND_LEN + Muendungs-Taille komplett
    // entfernt — die Overlay-Taper-Ministufen (V427.34) waren nach der Mesh-Migration toter
    // Fallback-Ballast, und die Verjuengung kommt in V430 ehrlich aus der Sankey-Masseerhaltung.
    // (V427.35 SKEW_DOCK_SHIFT_MAX 6f "schraege Haltelinien": V442.37 Polish — ohne Leser seit dem Sankey-Rueckbau
    // V442.1/V442.13 [Compiler-Beweis], entfernt.)
    // V428.0 (RIBBON Stufe 1): Band-Koerper als Triangle-Strip-Mesh (Per-Vertex-Breite/Farbe/Alpha)
    // statt DrawCurve-Striche — nur Nahzoom (E3-LOD-Split), Kartenzoom bleibt vorerst Strich-Pfad
    // (stirbt in Stufe 5). V441.4-STAND (Strich-Aera-Audit): Stufe 5 ist laengst vollzogen —
    // das Mesh traegt ALLE Zoomstufen (V434.0, RIBBON_LOD_HEIGHT=100000); der Strich-Pfad lebt
    // NUR noch als Notnagel-Hierarchie (s. DrawFlowJob-Kopf) + GreenWave/Hotspots. Konstanten:
    private const float RIBBON_SAMPLE_STEP = 4f;   // Basis-Abtastschritt (Welt-Meter; V442.15: Governor-unabhaengig, s. RibbonBuildJob-Init)
    // V428.0c (Kuppen-Analyse): Schritt-Obergrenze — der Strip ist zwischen Samples eine SEHNE;
    // auf Kuppen haengt sie unter der Fahrbahn (Durchhang ~ L^2/(8R), engste CS2-Rampe R~30m).
    // 8m => max ~0.27m Durchhang < RIBBON_LIFT 0.4m (sicher); 10m+ wuerde auf Extremkuppen clippen.
    private const float RIBBON_SAMPLE_STEP_MAX = 8f;
    // V428.0c (Vertex-Budget-Gate, Zessons-Perf-Auftrag): statt stillem Cap (=Loecher, verboten)
    // reguliert sich die DICHTE selbst — Vor-Pass summiert die Bandlaengen; wuerde das Budget
    // reissen, streckt der Job den Schritt GLOBAL (alle Baender bleiben, gleichmaessig groeber).
    // 180k Verts ~ 2.2MB Positionen + 0.7MB Farben + ~2MB Indices Upload-Spitze (~0.5s-Takt).
    // V440.0 (Feathering): 4 statt 2 Verts pro Querschnitt — Deckel auf 240k angehoben
    // (~3.8MB Pos + 1MB Farben + ~4.3MB Indices pro 0.5s-Takt; Governor + Budget-Gate
    // strecken bei Last weiter den Laengs-Schritt, die Quer-Aufloesung ist konstant).
    private const int RIBBON_MAX_VERTS = 240000;
    // V440.0 (KANTEN-FEATHERING): Saum-Breite in Welt-Metern beim Referenz-Zoom (~2px auf
    // der 1m~1px-Kartografie-Skala, s. ZOOM_REF_HEIGHT); Deckel = RIBBON_FEATHER_MAX_FRAC
    // der Halbbreite (V442.15-Kommentarpflege: hier stand "45%" — der Deckel wurde seither
    // zweimal gesenkt und steht als Konstante unten; Zahl hier raus, damit sie nie wieder luegt).
    // V441.1 (Zessons-Test V441 Punkt 2 "das Schwummrige"): 1.6 -> 1.0 UND eigene UNGECLAMPTE
    // Distanz-Skala (m_FeatherScale = focusDist/ZOOM_REF_HEIGHT ohne ZOOM_SCALE_MIN) statt
    // m_ZoomScale: der 0.5-Min-Clamp der BREITEN-Skala (dort richtig, B2-Beweis) machte den
    // Saum auf Nahzoom 4-8px breit statt ~2px — die Baender wirkten weich/glowy. Der Saum ist
    // ein reines Anti-Aliasing-Element und muss ECHT bildschirmkonstant sein; Breiten bleiben
    // auf m_ZoomScale (unveraendert).
    private const float RIBBON_FEATHER = 1.0f;
    // V441.31 (JENS-BEFUND "wie ein 720p-Video auf einem 2k-Schirm", jetzt GEMESSEN statt gedeutet):
    // Die V441.30-Diagnose hat den Befund eindeutig zugeordnet. Die Geometrie ist ENTLASTET
    // (`Grad/Seg=1,5-2,0`, `Facetten=0/1790` — die Kanten sind glatt, es sind keine Polygonzuege).
    // Auffaellig ist ausschliesslich `Saum=25%`, und zwar auf JEDER Zoomstufe: der Saum klebt
    // permanent am DECKEL. Das heisst zweierlei — (1) der opake Kern ist nur 50% der Bandbreite,
    // die andere Haelfte ist Verlauf, und genau so sieht ein hochskaliertes Bild aus; (2) der
    // Saum ist damit NICHT bildschirmkonstant (die V441.1-Design-Absicht), sondern proportional
    // zur Bandbreite — bindend ist nie featherWorld, sondern immer dieser Deckel.
    // Deshalb ist ER die Stellschraube, nicht RIBBON_FEATHER: an der bildschirmkonstanten Groesse
    // zu drehen bliebe wirkungslos, solange der Deckel darunter liegt. (V441.1 hat genau das
    // getan — 1.6 -> 1.0 — und der Eindruck blieb; im Nachhinein erklaert die Messung, warum.)
    // 0.25 -> 0.15 hebt den opaken Kern von 50% auf 70%, ohne den Saum abzuschaffen: er bleibt
    // als Anti-Aliasing-Rand erhalten, hoert aber auf, das Band zu dominieren. V441.16 hat
    // denselben Wert schon einmal von 0.45 auf 0.25 gedrueckt (Begruendung damals woertlich:
    // "duenne Fasern waren >50% Verlauf ohne opaken Kern") — die Richtung ist also belegt, der
    // Schritt war nur zu klein. GEGENPROBE IM NAECHSTEN LOG: steht `Saum` dann unter 15, bindet
    // endlich die bildschirmkonstante Groesse und der Deckel ist nur noch Sicherheitsnetz;
    // steht er exakt auf 15, bindet er weiter und der naechste Schritt waere RIBBON_FEATHER.
    private const float RIBBON_FEATHER_MAX_FRAC = 0.15f;
    // V428.2 (Stufe 5, Opus-LOD-Analyse gegengeprueft): Ribbon auf ALLEN praktischen Zoomstufen —
    // EIGENE Schwelle statt Puls-Tier (PULSE_LOD_HEIGHT=1000 war fuer Subpixel-Kometen kalibriert,
    // nicht fuer Bandkoerper; ueber focusDist starb das Ribbon bei 30-Grad-Kippung schon ab ~520m
    // Kamerahoehe — falsche Schwelle fuer den falschen Konsumenten). 4800m Blickdistanz deckt den
    // Planungs-/Kartenzoom; jenseits bleibt der Strich-Pfad reiner Loch-Verbot-Fallback (Linien
    // dort ohnehin Haarstriche). Wert ingame kalibrierbar; Totband breiter (Skala!).
    // V434.0 (Zessons-Entscheid nach V433-Test): Ribbon auf ALLEN Zoomstufen — der Strich-Pfad ist
    // "haesslich und unzulaenglich" (Zessons) und der Ferntest (SS4) beweist, dass das Mesh mit
    // dynamischem Sample-Step + Governor + Budget-Stretch auch weit draussen traegt. Der
    // Strich-Pfad bleibt NUR Loch-Verbot-Fallback (Mesh leer/Material fehlt) + GreenWave/Hotspots.
    private const float RIBBON_LOD_HEIGHT = 100000f;
    private const float RIBBON_LOD_HYST = 200f;
    // V428.2: Fern-Sicht darf groeber sampeln — der 8m-Kuppen-Deckel schuetzt NAHE Optik; auf
    // Distanz ist der Sehnen-Durchhang subpixel. Dynamischer Deckel 0.008*focusDist
    // (4800m -> ~38m-Schritt) haelt das Vertex-Budget stadtweit ohne Loecher.
    // V441.20 (INGAME-LOG-BEWEIS, Zessons' Zoom-Sweep): 0.008 -> 0.015. Der Deckel HEBELTE DAS
    // VERTEX-BUDGET AUS — bei Fokus=1031m ergab er max(8, 8.25) = 8.25m, der Schritt stand
    // (Governor 3) bereits auf 8m: das Budget-Gate konnte nur noch 3% strecken. Log: 349040
    // Verts gegen ein 240000er Budget (145%), rekonstruiert 347700 (0.4% Abweichung = Ursache
    // bewiesen) — das sind ~12MB Mesh-Upload je Rebuild auf dem Main-Thread und erklaert die
    // dort geloggten 43.7ms FrameEma. HERLEITUNG des neuen Werts (kein Raten): der Deckel
    // schuetzt den Sehnen-Durchhang sag = step^2/(8R); der 8m-Wert kam aus der ENGSTEN CS2-
    // Rampe (R~30m) gegen RIBBON_LIFT 0.4m. 15m ergeben dort sag=0.94m — auf ~1000m Blick-
    // distanz ~1.5px, und NUR auf R<=30m-Rampen (reale Strassen R>200m: sag=0.14m < LIFT,
    // also weiterhin folgenlos). Der absolute 8m-Boden bindet bis Fokus 533m => NAHZOOM
    // BIT-IDENTISCH; und da der Deckel nur eine OBERGRENZE der Budget-Streckung ist, aendert
    // sich ohne Budgetdruck ueberhaupt nichts.
    private const float RIBBON_STEP_MAX_PER_DIST = 0.015f;
    // V441.20 (zweite Budget-Luecke aus demselben Log): Die Kruemmungs-Mindestsegmente
    // (CONNECTOR_SEG_MAX_ANGLE) sind step-UNABHAENGIG — das Budget-Gate streckt nur den
    // Laengs-Schritt und kann sie deshalb NICHT einregeln. Bei Zessons' 6974 Baendern fraßen
    // Boeden + Rand-Samples zusammen ~31k der 60k Querschnitte = die halbe Budgetdecke.
    // Sie sind zudem ein reines NAHZOOM-Kriterium (5 Grad pro Segment, V441.1): auf Karten-
    // zoom ist ein 90-Grad-Bogen nur wenige Pixel lang und braucht keine 18 Querschnitte.
    // MINDESTLAENGE eines Segments in Weltmetern, LINEAR ab einer Freigrenze eingeblendet:
    //   minSegLen = max(0, (focusDist - FREE) * PER_DIST)
    // Der Nullwert unterhalb FREE ist der Punkt: dort ist der Deckel STRUKTURELL unwirksam
    // (Emission und Vorpass behandeln <=0 als "kein Deckel") — bis Fokus 500m ist die
    // Bogenaufloesung damit BIT-IDENTISCH zum V441.19-Stand, Zessons' V441.1-Verschaerfung
    // 7->5 Grad bleibt im Nahzoom vollstaendig erhalten. Ein reiner Pixel-Deckel OHNE
    // Freigrenze haette dagegen auch kurze Nahzoom-Boegen vergroebert (ein 10m-90-Grad-Bogen
    // braucht 18 Segmente = 0.55m/Segment, jeder sinnvolle Pixel-Deckel liegt darueber).
    // Steigung 0.004 = ~2 Pixel Segmentlaenge auf der 1m~1px-Kartografie-Skala
    // (ZOOM_REF_HEIGHT): Fokus 1031m -> 2.1m, Fokus 2855m -> 9.4m. Rest-Sagitta selbst bei
    // 30 Grad Drehung pro Segment: R*(1-cos15) = 3.4% des Radius, auf dieser Blickdistanz
    // weit unter einem Pixel.
    private const float RIBBON_SEG_FLOOR_FREE_DIST = 500f;
    private const float RIBBON_SEG_MIN_LEN_PER_DIST = 0.004f;
    // V431.0c (Audit-Fund "eckige Transitions"): Connectors sind kurz + stark gekruemmt — der fuer
    // lange, sanfte Edges kalibrierte Sample-Schritt (8m+, fern dynamisch groesser) gab einem
    // 20m-90-Grad-Trunk nur 3 Segmente (sichtbares Polygon, Zessons-Screenshots V430.1). Connectors
    // sampeln mit step*FACTOR — PROPORTIONAL, damit Governor-Streckung und Fern-Skalierung
    // weiterwirken; der Budget-Vorpass rechnet Connector-Laengen mit demselben Faktor (exakt).
    private const float CONNECTOR_STEP_FACTOR = 0.4f;
    // V428.1 (Kirschtal-Magnet-Fix): an SharpKink-Naehten wird der Anker-Schub pro Seite auf
    // 20% der Segmentlaenge begrenzt — kurze Eck-Segmente werden nicht mehr diagonal ueber die
    // Ecke gezogen; den Rest-Spalt decken die Round-Join-Kappen (V427.32). Durchlauf-Naehte
    // (kein Kink) bleiben EXAKT (dort ist die Koinzidenz die Seamless-Garantie).
    // V429.0 (Stufe A "WELD+WARP", Sankey-Konzept-Doc 2026-07-15; ersetzt den V428.1-Kink-Deckel,
    // V429.2 entfernt): 2-Arm-Naehte werden im MESH verschweisst statt in den KURVEN verschoben.
    // (1) WARP: der Naht-Schub wird erst beim Ribbon-Sampling end-lokal eingeblendet (letzte
    // WARP_LEN Meter, smoothstep) — die Kurve bleibt strassentreu (kein Kontrollpunkt-Scheren
    // mehr = Kirschtal-Wurzelfix), das Ende landet EXAKT auf dem gemeinsamen Anker; an 90-Grad-
    // Ecken wird die Warp-Zone von selbst zum Bogen. (2) WELD: beide Naht-Partner erhalten per
    // Positions-Hash (Anker sind bitgleich) denselben End-Querschnitt — Winkelhalbierende,
    // gemittelte Breite UND Farbe -> wasserdicht, und die NAHT-FARBE ist richtungsrein (der
    // Hash findet nur den eigenen Strom) = das gespecte Mate-Matching, geometrisch geloest.
    private const float RIBBON_WARP_LEN = 12f; // Warp-Zone (m; gedeckelt auf 40% Bandlaenge)
    // V429.1 (BOOTE INS MESH): Kometen als per-Frame-Mesh (Animation!) mit 1-Frame-Upload-Latenz.
    // Per-Vertex-Alpha = echter Komet (heller Kopf, ausfadender Schweif); Kometen reiten auf der
    // GEWARPTEN Kurve (Eck-Drift der Overlay-Aera tot). Deko-Deckel statt Loch-Garantie.
    // ============ V442.13 (RUECKBAU PHASE 2B): SANKEY-KONSTANTEN ENTFERNT ============
    // PEEL_RAMP_T/LEN, TRUNK_TAPER_LEN, SLOT_RELEASE_START, KEHLE_CAP_FRAC/PARENT,
    // GORE_MIN_FRAC(_JOIN), GORE_BUDGET_FRAC, MERGE_WIDEN_SLOPE, PEEL_T_MIN/MAX,
    // JOIN_T_MIN/MAX, PEEL_HUG_LEVER, RIBBON_BRANCH_ALPHA, CONNECTOR_MOUTH_ALPHA_LEN,
    // GORE_SHARP_FRAC, FAN_ZONE_FRAC/MAX, GORE_PARENT_WIDTH_CAP(_JOIN), FAN_SLOT_COMPRESS,
    // RIBBON_CONN_TAPER(_LEN), TRUNK_MIN_FRAC, RE_CENTER_FRAC: saemtliche Konsumenten
    // lagen in den V442.13-geschnittenen Sankey-Pfaden (Peel/Join/Gore/Faecher/Kehle/
    // Profil). Beweis: Umkehr-Grep + Vollbuild. Referenz-Stand des alten Modells:
    // Zessons-Backup vor V442.0 (V441.104) + workspace-Doku der V430-V441-Reihe.
    // V437.0 (1), einzig ueberlebende der vier Stellschrauben: kruemmungsadaptive Mindest-
    // segmente. Die Segmentzahl war rein LAENGEN-basiert (len/step) — ein kurzer oder fern
    // gesampelter 90-Grad-Bogen bekam nur die Mindestaufloesung = sichtbare Polygon-Knicke
    // (Zessons SS2/SS3 V436.1). Zusaetzlich deshalb Gesamt-Drehwinkel pro Segment als Boden
    // (ConnectorTurnAngle/CurvatureFloorSegs, zur Renderzeit aus der Kurve); der Budget-
    // Vorpass preist die Boeden als SUMME ein (Ueberschaetzung = sichere Richtung).
    private const float CONNECTOR_SEG_MAX_ANGLE = 0.0873f; // rad Kurven-Drehung pro Segment; V441.1: ~7 -> ~5 Grad (Zessons Punkt 3 "teils kantig"; Budget-Vorpass preist die Boeden ein, Rebuild ist seit V441.0 async)
    // V440.0 (Feathering): 4 statt 2 Verts pro Pillen-Querschnitt — Deko-Deckel moderat
    // angehoben. (V442.14: die frueher hier erwaehnte StreakThin-Ausduennung ist entfernt —
    // der Deckel selbst + Frequenz-Gate + distanz-adaptive Segmente tragen die Kosten.)
    private const int PULSE_MESH_MAX_VERTS = 80000;
    // V434.1 (Zessons: "Boote kantig"): 4->8 Segmente (5 Querschnitte waren auf Connector-Boegen
    // sichtbar polygonal) + Komet-SILHOUETTE in EmitPill (vorher konstante Breite mit flachen
    // 90-Grad-Enden = Brett-Optik). Kostendeckel: PULSE_MESH_MAX_VERTS (V442.14: StreakThin entfernt).
    private const int PULSE_MESH_SEGMENTS = 8;
    // V442.14 (Zessons "Boote lazy/unzuverlaessig", Ursache 3 von 3 — Boot-RADIUS): Der sichtbare
    // Radius haengt am Vert-Budget (BootRadius-Kennzahl), und jede Pille kostete distanz-UNABHAENGIG
    // 36+ Verts. Ein 5-14m-Streak zeigt jenseits ~350m Blickdistanz (Kartografie-Skala ~1m/px bei
    // ZOOM_REF_HEIGHT) Laengs-Facetten von unter 4px — 8 Segmente sind dort unsichtbare Aufloesung.
    // Ferne Boote halbieren deshalb ihre Segmente (8->4, Boegen 12->6): nahezu gleiche Optik,
    // deutlich groesserer Boot-Radius am selben Budget. Schwelle bewusst unter der Streak-LOD-
    // Grenze (PULSE_LOD_HEIGHT 1000m Fokus), EINMAL pro Band entschieden (kein Flackern je Pille).
    private const float PULSE_FAR_SEG_DIST = 350f;
    private const float RIBBON_LIFT = 0.4f;        // Hoehe ueber Kurven-Y gegen Z-Fighting (Tuning; Muster OVERLAY_HEIGHT)
    private const float RIBBON_FADE_LEN = 8f;      // echte Alpha-Rampe an Strom-Enden (ersetzt Segment-Alpha-Stufen)
    // V428.0 (GOVERNOR, Zessons E7): Render-Frame-Kostenregler — Datentakt bleibt SIM-Frames.
    private const float GOV_STEP_UP_MS = 40f;      // EMA-Frametime, ab der abgestuft werden DARF (~25 FPS; V442.43: nur noch zusammen mit GOV_OWN_SHARE_UP)
    private const float GOV_STEP_DOWN_MS = 25f;    // EMA, unter der wieder aufgestuft wird (~40 FPS; Hysterese; V442.43: ODER Eigenanteil < GOV_OWN_SHARE_DOWN)
    private const float GOV_DWELL_SECONDS = 3f;    // Mindest-Verweildauer pro Stufe ABWAERTS (kein Oszillieren)
    private const float GOV_DWELL_UP_SECONDS = 1f; // V440.1 (P4-GOVLAG): AUFWAERTS kuerzer — Drosselung greift frueher
    private const int GOV_MAX_TIER = 4;
    // V441.16 (Ingame-Test 2): EIGENLAST-DECKEL fuer den Governor (s. OnUpdate). Schwellen als
    // BAENDER-Zahl im Front-Cache — der einzige Lastproxy, den der Governor nicht selbst
    // beeinflusst (Aggregation ist tier-frei). Herleitung: ~50 Verts/Band, Ribbon-Budget 240k.
    // <400 Baender (~20k Verts, <10% Budget) = Flow Rivers kann die Frame-Zeit nicht dominieren
    // -> gar nicht drosseln (Zessons' Fall: 80-130 Baender bei 27-31ms Fremdlast).
    // <1200 (~60k Verts, 25%) = anteilig mitschuldig -> halbe Leiter. Darueber volle Leiter.
    private const int GOV_LOAD_LOW_BANDS = 400;
    private const int GOV_LOAD_MID_BANDS = 1200;
    // V442.43 (GOVERNOR AUF EIGENLAST, Zessons-Entscheid "Option B" nach T17-T19): Die Frame-EMA misst die
    // GESAMT-Frame-Zeit — Fremdlast (Sim/Verkehr/andere Mods) inklusive. In der 271k-Stadt (45 ms Fremdlast)
    // stand der Tier deshalb in 91-97 % der Frames auf 4, waehrend Flow Rivers selbst ~2 ms kostete: Boote
    // gebremst, Saum aus, Rebuild-Latenz 8 Frames — ohne dass wir die Ursache waren (T19-Beweis: MainThread
    // 0,08 ms ueber 1169 Frames bei Debug AUS). Ab jetzt entscheidet der EIGENLAST-ANTEIL am Frame:
    //   own = main (OnUpdate-Rumpf inkl. Uploads, HART gemessen) + stall (Worker-Verdraengung durch die Kette,
    //         GESCHAETZT als gepaarte NETTO-Differenz (Frame minus eigener Rumpf, sonst zaehlte der Upload doppelt)
    //         Kette-Frame minus letzter Frei-Frame GLEICHER Bewegungsklasse,
    //         mal Anteil Kette-Frames — die Bewegungsklasse bereinigt, dass Kette-Frames fast immer Schwenk-/
    //         Zoom-Frames sind, die fuer die Engine selbst teurer sind: T19 Kette 41,9 vs Frei 37,4 ms auf 31
    //         Workern war KEINE Verdraengung, das war Kamera).
    //   Aufstieg NUR wenn frameEma > STEP_UP (es gibt ueberhaupt ein Problem; bei 60 FPS zu drosseln waere
    //   "zu frueh gedeckelt") UND own/frame >= SHARE_UP (wir sind relevanter Teil davon). Abstieg wenn
    //   frameEma < STEP_DOWN ODER own/frame < SHARE_DOWN (wir sind irrelevant -> Optik zurueck, egal wie
    //   langsam das Spiel ist). Dwell unveraendert.
    //   Schwellen [ANNAHME, hergeleitet]: SHARE_UP 12 % — eine Stufe spart grob die Haelfte der Eigenlast (Takte
    //   halbiert/geviertelt), spuerbar erst ab ~10-12 % Frame-Anteil. SHARE_DOWN 3 % — NICHT frei gewaehlt: die
    //   Hysterese UP/DOWN muss den GROESSTEN Takt-Faktor zwischen zwei Nachbarstufen uebersteigen, sonst pumpt der
    //   Regler ueber seine eigene Rueckkopplung (Tier 2->1 vervierfacht rebuildMinFrames 4->1: bei 4 % @Tier 2
    //   waeren es bis zu ~16 % @Tier 1 => Aufstieg => Abstieg => ... mit ~4 s Periode, Feather/Puls-Takt flackern
    //   sichtbar). 12/3 = Faktor 4 deckt rebuild (x4) ab; der Puls-Takt (x2) liegt darunter. Kalibrierbar am Log:
    //   `Own[main stall share]` (Perf-Zeile).
    //   Rueckkopplung: drosselt der Takt, sinkt der Kette-Frame-Anteil und damit stall — der Regler
    //   pendelt in die Hysterese-Zone statt oben zu klemmen (Spanne-Frames als Signal haetten KEINE
    //   Rueckkopplung: die Kette-Dauer aendert sich durch den Takt nicht — deshalb verworfen).
    private const float GOV_OWN_SHARE_UP = 0.12f;    // Eigenlast-Anteil, ab dem (bei Frame-Druck) gedrosselt wird
    private const float GOV_OWN_SHARE_DOWN = 0.03f;  // Eigenlast-Anteil, unter dem entdrosselt wird (auch bei Frame-Druck); UP/DOWN > groesster Takt-Faktor (4)
    private const float GOV_OWN_DIFF_CLAMP_MS = 30f; // Deckel je gepaarter Differenz: ein Autosave-/Lade-Spike (1287 ms real) darf den Schaetzer nicht kippen
    private const float GOV_OWN_EMA_ALPHA = 1f / 32f;      // main/stall: ~32 Frames Gedaechtnis (~1,3 s bei 25 FPS)
    private const float GOV_OWN_FRAC_ALPHA = 1f / 64f;     // Kette-Frame-Anteil: traeger (~2,5 s), damit der Takt-Effekt sauber einlaeuft
    private const int GOV_OWN_PAIR_MAX_AGE_FRAMES = 300;   // Frei-Baseline aelter als ~5-12 s (Pause-Menue/Laden dazwischen) wird nicht mehr gepaart
    private const float GOV_CAM_MOVE_EPS_M = 0.1f;         // Bewegungsklasse: Blickpunkt/Hoehe/Fokus-Delta zum Vorframe ueber diesem Wert = "bewegt"
    // V427.12 "GEFLOCHTENE STROEMUNG" (Hybrid-Gewinner): Schlieren gleiten auf 3 Bahnen (Mitte +
    // zwei statisch verwobene S-Innen-Kurven) IM Band — das Wasser floechtet sichtbar. Die Webe-
    // Geometrie wird EINMAL pro Aggregation berechnet (B-pur-Perf-Falle "Geometrie pro Frame" bewusst
    // vermieden); animiert werden nur billige Schnitte. Stau = STRUKTURELLER KOLLAPS (Konzept-B-Signatur):
    // alle Schlieren ziehen auf die Mittelbahn zusammen + Gerinnen (dicht/kurz/langsam).
    private const float PULSE_LEN_JAM = 5f;          // Schlieren-Laenge bei Stau (kurz + dicht = Warteschlange)
    private const float PULSE_LEN_FREE = 14f;        // Schlieren-Laenge bei freiem Fluss (lange Stroemungszuege)
    private const float PULSE_SPACING_MIN = 20f;     // Schlieren-Abstand bei Volumen=1 (dicht)
    private const float PULSE_SPACING_MAX = 64f;     // Schlieren-Abstand bei Volumen=0 (vereinzelt)
    private const int MAX_PULSES_PER_BAND = 12;      // 3 Bahnen -> etwas mehr Schlieren erlaubt
    // V428.1 (Zessons Testrunde 1 Ribbon): Boote auf dem Mesh-Band brauchen MEHR Kontrast — der
    // Ribbon-Koerper ist satter/flaechiger als die alten Striche, 0.35 Weiss-Mix soff ab.
    // 0.55/0.9 = deutlich helle Kometen, die das Band aber nicht zudecken (Puls-Deckel bleibt).
    private const float STREAK_WHITE_MIX = 0.55f;
    // V441.31 (JENS-TEST 6, die eingekreisten hellen Flecken): Der Weiss-Mix war ABSOLUT — auf
    // jedem Band derselbe Anteil. Auf dunklem Karmin ergibt das ein sattes Hellrot (gewollt), auf
    // hellem Sandbeige/Koralle dagegen nahezu WEISS: der Puls verliert seinen Farbton und liest
    // sich als Klecks statt als Licht. Genau das zeigen alle drei Screenshots — die markierten
    // Flecken liegen AUSNAHMSLOS auf orangen/gelben Baendern, waehrend dieselben Pulse auf den
    // roten Baendern derselben Bilder voellig unauffaellig sind. (Der Punkt stand seit V441.1 als
    // "Boote auf hellen Baendern zu weiss" im Backlog; jetzt ist er am Bild belegt.)
    // FIX: der Weiss-Anteil sinkt mit der HELLIGKEIT des Bandes. Ein Puls braucht KONTRAST zu
    // seinem Untergrund, nicht Weiss — und auf einem hellen Untergrund entsteht Kontrast durch
    // weniger Aufhellung, nicht durch mehr. Bei DAMP=0.8 ergibt das ueber die TTE-Rampe:
    //   Karmin      (Luminanz 0.21) -> Mix 0.46   (fast unveraendert, der Kontrast bleibt)
    //   Petrol-Jade (0.36)          -> 0.39
    //   Koralle     (0.60)          -> 0.29
    //   Sandbeige   (0.82)          -> 0.19   (statt 0.55 = kein Weiss-Klecks mehr)
    // Luminanz nach Rec.601 und BEWUSST auf den sRGB-Werten: die Linearisierung passiert erst
    // beim Color32-Cast (V441.15), hier liegen noch Anzeige-Werte vor — und "wie hell wirkt das"
    // ist genau die Frage, die diese Gewichtung beantwortet.
    private const float STREAK_WHITE_DAMP = 0.8f;
    private const float STREAK_ALPHA = 0.90f;

    // V441.31: EINE Quelle fuer die Puls-Einfaerbung. Sie stand als identische Zeile in EmitPulses
    // (Mesh) UND im Overlay-Fallback (DrawJob) — exakt die Duplikat-Klasse, die in diesem Feature
    // schon zweimal zugeschlagen hat (V435.9, V441.3: "Formel im einen Job geaendert, im anderen
    // vergessen"). Nur der Farbton; die ALPHA bleibt beim Aufrufer, weil beide sie verschieden
    // behandeln (Mesh: Kometen-Laengsprofil, Overlay: fester Wert).
    internal static Color StreakTint(Color bandColor)
    {
        float lum = 0.299f * bandColor.r + 0.587f * bandColor.g + 0.114f * bandColor.b;
        return Color.Lerp(bandColor, Color.white,
            STREAK_WHITE_MIX * (1f - math.saturate(lum) * STREAK_WHITE_DAMP));
    }
    private const float WEAVE_OFFSET_FACTOR = 0.25f; // seitlicher S-Versatz der Innen-Kurven (x Aderbreite)
    private const float WEAVE_OFFSET_MAX = 0.5f;     // V427.13: Meter-Deckel runter — Webe bleibt IM schlanken Band
    private const float COLLAPSE_SPEED = 0.22f;      // darunter: Struktur-Kollaps auf die Mittelbahn (EMA-geglaettete
                                                     // Speed-Daten wirken als natuerliche Hysterese gegen Flackern)
    // V427.13 KARTOGRAFIE-GRAMMATIK: bildschirm-konstante Linienbreite (die Erkenntnis aus 3 Optik-Runden:
    // Welt-Meter sind auf JEDER Zoomstufe falsch — Karten-Apps zeichnen in Pixeln). Welt-Breite skaliert
    // mit der Kamerahoehe, sodass die Linie immer ~3-5px schlank bleibt.
    private const float ZOOM_REF_HEIGHT = 900f;      // bei dieser Hoehe gilt die gespeicherte Breite 1:1
    private const float ZOOM_SCALE_MIN = 0.50f;      // V427.13b (B2): 0.30 klemmte auf 1-2-Spur-Strassen
                                                     // im Normalzoom ALLE Breiten auf das Minimum —
                                                     // Volumen-Signal war dort tot; 0.50 laesst es leben
    private const float ZOOM_SCALE_MAX = 2.8f;
    private const float DRAW_WIDTH_MIN = 0.5f;       // Welt-Meter-Clamps nach Skalierung (V427.13b/B2: 0.8 -> 0.5)
    private const float DRAW_WIDTH_MAX = 16f;        // V442.7: zurueck auf private — der Fluss-Spur-Mitnutzer (V441.15) ist zurueckgebaut
    private const float CASING_WIDTH_FACTOR = 0.16f; // dunkle Kontur (Casing) macht die Linie kartografisch knackig
    private const float HALO_WIDTH_FACTOR = 1.9f;    // V427.15: weicher Aussensaum im Nahzoom — Breite des transparenten Unterzugs
    private const float HALO_ALPHA_FACTOR = 0.25f;   // V427.15: Unterzug-Alpha (simuliert das Quer-Fading, das DrawCurve nicht kann)
    // V442.7 (Zessons [7]): GHOST_ALPHA entfernt (Vergleich/Ghost-Rueckbau).
    private const int MAX_NODE_ARMS = 12;             // V427.16/18: max. STRASSEN-Arme pro Kreuzung (vorgefiltert — Gleise/
                                                      // Fusswege fressen keine Slots mehr; >12 echte Strassenarme gibt es nicht)
    // V427.23b (Q2-Bereinigung): SNAP_SHIFT_MAX (fruehere max. Snap-VERSCHIEBUNG Bogen-Ende -> Arm-
    // Anker) entfernt — der Fallback-Snap verschiebt jetzt formerhaltend VOLL auf die topologisch
    // vertrauenswuerdigen Anker (der gedeckelte Rest-Versatz war die letzte Quelle von Dock-Restluecken).
    private const float OFF_GROUND_THRESHOLD = 1.5f;  // V427.18 (P4): End-Node-Elevation ueber diesem Wert = Strasse verlaesst
                                                      // den Boden -> absolute Kurven-Y statt Terrain-Projektion (Vanilla-Muster
                                                      // BuildingLotRenderSystem.cs:189)
    private const float PULSE_MAX_WIDTH = 2.4f;       // V427.16: absoluter Puls-Deckel — Lichter, keine Platten (v4-Klotz-Lehre)
    private const float CONNECTOR_LOD_HEIGHT = 700f; // Planungszoom: Delta aus, Linien laufen ruhig durch; Details nah
    // V427.12: Gruene-Welle-HERZSCHLAG (Konzept A): der Korridor atmet golden im gemeinsamen 2s-Takt
    // (V427.13: Becken-Experiment ENTFERNT — Connector-Schwelle skalierte mit Spurzahl statt Komplexitaet
    // und setzte Teller auf gerade Strecken; Delta nah + Durchlauf fern ersetzt es vollstaendig)
    private const float SCROLL_BASE = 18f;       // m/s Puls-Tempo bei speed=1
    // V440.0 (F4, Zessons-Test V438.1 "Zungen blasser als die satte Ader"): Eigengewicht der
    // MUND-FARB-Glaettung 1/2 -> 2/3. Das Knoten-Mittel (nodeMean) ist RICHTUNGS-GEMISCHT
    // (V428.1b-Beweis: "Farbe darf nie luegen") — weniger Fremd-Mix ist im Sinne dieses
    // Beweises EHRLICHER und macht die Muender satter. GILT IDENTISCH an ALLEN Stellen der
    // W3-U3-Naht-Identitaet (SmoothValue mode 0 + alle Inline-Replikate der Connector-/
    // Mate-Ketten) — ein abweichendes Gewicht an EINER Stelle reisst die Mund-Farbnaht.
    // V441.44 [KORREKTUR]: Hier stand "NUR Farbe: die Volumen-/Breiten-Glaettung bleibt bei 1/2
    // (V431-Breiten-Kontinuitaet ist darauf bewiesen)". Das gilt so nicht mehr und war auch
    // vorher zu stark formuliert — bewiesen ist die FORMEL-IDENTITAET beider Nahtseiten, nicht
    // der Wert 1/2. Das Volumen hat seit V441.44 sein eigenes Gewicht (MOUTH_VOLUME_OWN_W,
    // ebenfalls 1.0). SmoothWidthBasis bleibt unveraendert bei 1/2 — sie ist seit V441.29b/
    // V441.40 nur noch der ECHTE Fallback, wenn kein Lane-Ende den Knoten beruehrt.
    // V441.1 (Zessons-Test V441 Punkt 2 "Trichter an den Enden furchtbar" — der helle Kopf war
    // z.T. der Mundfarben-CUT rote Ader -> blasse Zunge): 2/3 -> 1.0, die LETZTE Konsequenz
    // der V428.1b-Ehrlichkeitslinie: am Mund gilt exakt der EIGENE Arm-Wert, beide Naht-Seiten
    // treffen sich im selben Wert = Farb-Cut mathematisch NULL in den HAUPTMODI 0/1 (W3-U3-
    // Identitaet beidseitig). [SELBSTKORREKTUR] Modi 2/3 (Laerm/Durchgang): dort hat der
    // Connector KEINEN Eigenwert (bleibt nodeMean) — der vorbestehende, V440.0-akzeptierte
    // Naht-Step waechst mit OWN_W=1 auf den vollen Edge-vs-Knotenmittel-Abstand (Sekundaer-
    // Ansichten, bewusst getragen; echter Fix braeuchte einen per-Arm-Scan der Edge-Metriken).
    // Die Kreuzungs-Farbmischung tragen der smoothstep-Verlauf der Connectors (V436.0) und
    // an 2-Arm-Stoessen der WELD.
    // nodeMean bleibt als Fallback-Groesse im Code (W=1 macht die lerps zu Identitaeten).
    private const float MOUTH_COLOR_OWN_W = 1.0f;
    // V441.44 (JENS-EINWAND, und er hat recht): Eigengewicht der VOLUMEN-Glaettung — bisher als
    // feste 50/50 in SmoothValue verdrahtet, jetzt der Farb-Konstante nebenan gleichgestellt.
    // DREI GRUENDE, alle am Code belegt:
    // (1) NICHT-DETERMINISMUS: nodeAvg entsteht aus nodeAgg, und nodeAgg wird ausschliesslich aus
    //     den GECULLTEN Baendern gebildet (AggregateJob Pass 2 laeuft ueber rawBands). Ein
    //     Nachbar-Band, das aus dem Cull-Radius faellt, aendert damit das Knotenmittel — also
    //     die gezeichnete BREITE einer Strasse, ohne dass sich am Verkehr etwas geaendert hat.
    //     Bei Trigger[Zoom=176] ist das kein Randfall, sondern der Normalbetrieb. Genau diese
    //     Kopplung macht Ingame-Befunde unzuverlaessig: eine Breitenaenderung waere nicht mehr
    //     einer Code-Aenderung zuzuordnen, sondern koennte von der Kameraposition kommen.
    // (2) INKONSISTENZ IM MUND-PFAD (beim Nachrechnen des Einwands gefunden): armFill speist
    //     connWidthPre UND das Renormierungs-Ziel armAder und nutzt armVol ROH (ProcessNode);
    //     die gezeichnete Mundbreite lief dagegen ueber SmoothValue, also (armVol+nodeAvg)/2.
    //     Die Renormierung zielte damit auf einen Wert, der so nie gezeichnet wurde. Mit OWN_W=1
    //     fallen armAder und widthStart exakt zusammen — und die MundReserve-Diagnose misst
    //     endlich das Gezeichnete statt einer dritten Groesse.
    // (3) KONSISTENZ: die Farbe hat denselben Weg schon hinter sich (1/2 -> 2/3 -> 1.0, V440.0/
    //     V441.1) mit der Begruendung "Fremd-Mix ist unehrlich". Fuer die Breite galt das Argument
    //     immer genauso; sie blieb nur zurueck, weil V431 sie nie mitgezogen hat.
    // WARUM DAS DIE NAHT NICHT BRICHT: beide Nahtseiten fuehren ihren Wert durch DIESELBE
    // Funktion. Bisher hob sich der gemeinsame nodeAvg-Term auf, jetzt entfaellt er beidseitig —
    // die Naht schliesst in beiden Faellen, seit V441.43 sogar ueber bitgleiche Lane-Mengen.
    // WAS SICH AENDERT — praeziser als die erste Fassung dieses Kommentars (Zessons-Rueckfrage
    // "widerspricht das nicht dem 'wie aus einem Guss'?", am Weld-Pfad nachgeprueft):
    //   (1) 2-ARM-STOESSE (durchgehende Strasse, m_SeamBasis* gesetzt): NICHTS wird haerter.
    //       RegisterWeld sammelt dort die Breiten BEIDER Partner, TryGetWeld gibt den
    //       MITTELWERT zurueck, und BEIDE Seiten lesen denselben Wert (MeshJobs, Weld-Block).
    //       Vorher wurden geglaettete Werte gemittelt, jetzt rohe — die Naht ist in BEIDEN
    //       Faellen bitgleich stetig, nur der Zahlenwert des Mittels ist ein anderer. Die
    //       Node-Glaettung war hier also schlicht REDUNDANT. Praezedenz: die FARBE laeuft seit
    //       V441.1 genauso (OWN_W=1.0 + Weld-Mittelung) und hat keine harten Kanten erzeugt.
    //   (2) KREUZUNGEN: Edge->Mund schliesst ueber die Formel-Identitaet (beide Seiten dieselbe
    //       Funktion, seit V441.43 sogar ueber bitgleiche Lane-Mengen).
    //   (3) EINZIGER Rest: Naht-MISS-Faelle (Log: MISS 12 von 370). Dort greift der Weld nicht,
    //       und die Glaettung hatte die Differenz vorher halbiert. ABER: bei einem Miss ist die
    //       Naht laut Weld-Diagnose ohnehin "weder breiten- noch farbstetig" — der Fall war
    //       schon vorher defekt, er wird jetzt nur sichtbarer. Die richtige Antwort darauf ist,
    //       die MISS-Quote zu senken (s. Raster-Diagnose V441.45), nicht die Glaettung als
    //       Kosmetik darueber zu legen.
    // Die Fill-Spanne ist ohnehin nur 0.30..0.45, ein Volumen-Sprung von 0 auf 1 gibt also
    // hoechstens 50% Breitenaenderung.
    // Der Zweig bleibt als Tuning-/Revert-Knopf stehen (Muster MOUTH_COLOR_OWN_W).
    private const float MOUTH_VOLUME_OWN_W = 1.0f;
    // V441.18 (OPTION C, Zessons-Entscheid "kapazitaetsrelativ zur Spur"): EINE Volumen-Norm PRO
    // KFZ-SPUR fuer ALLE Bandtypen. Vorher zwei Skalen mit unterschiedlicher Semantik:
    //   VOLUME_NORM_DIR = 20 FIX je Richtung (unabhaengig von der Spurzahl!) und
    //   VOLUME_NORM_LANE = 6 je Beziehungs-Spur.
    // Dadurch bedeutete DIESELBE Farbe je nach Ort etwas anderes (pro Spur gerechnet):
    //   1-spurige Richtung 20/Spur vs. Connector 6/Spur = Faktor 3.3 -> gruene Strasse,
    //   gelbe Kreuzung (Zessons SS2); bei 4 Spuren kehrte sich das Verhaeltnis sogar um (5 vs 6).
    // Zusaetzlich wurden 1-spurige Wohnstrasse und 4-spurige Hauptstrasse identisch normiert,
    // obwohl die Breite die Kapazitaet laengst zeigt — Farbe und Breite sagten Widerspruechliches.
    // JETZT: volume01 = Auslastung PRO SPUR. Gleiche Farbe = gleiche Belastung, egal ob Edge,
    // Connector, Wohnstrasse oder Autobahn. Das macht auch die Farb-NAEHTE weich, weil die
    // Nachbarwerte einer Naht jetzt aus derselben Skala stammen (Zessons: "Kanten besser ueberblenden").
    // V441.23 (DREI-FEHLER-KORREKTUR an dieser Skala, Zessons-Test 3 "Mathematik komplett pruefen").
    // Die V441.18-Fassung (VOLUME_NORM_PER_LANE = 10, angewendet als sqrt(dist*F)/(10*n)) hatte
    // DREI unabhaengige Fehler, alle am Code + am Vanilla-Decomp belegt:
    //
    // (1) SPURZAHL WIRKTE QUADRATISCH. Die Norm stand AUSSERHALB der Wurzel: fuer volume01=1
    //     galt sqrt(x) = 10*n, also x = 100*n^2. Eine 3-spurige Richtung brauchte damit die
    //     NEUNfache Menge einer 1-spurigen statt der dreifachen. Der V441.18-Kommentar
    //     ("2 x 10 = die alten 20") belegt, dass linear GEMEINT war — der Effekt war es nie.
    //     Das ist Zessons' SS4/SS5-Befund: 3 volle Spuren, Farbe nur "mittel".
    //
    // (2) FALSCHE PHYSIKALISCHE GROESSE (die eigentliche Wurzel). Gemessen wurde LaneFlow.
    //     m_Distance. Decomp-Beweis (CarNavigationSystem.cs:1713/1717 + 2183): dort wird
    //     flow.y = gefahrene Strecke / Lane-Laenge akkumuliert, also DURCHSATZ (Fluss q).
    //     Der Fluss ist nach dem Fundamentaldiagramm NICHT monoton in der Belastung: er ist
    //     0 bei leerer Strasse UND ~0 im Stillstand (q = k*v, v->0). Eine verstopfte Strasse
    //     war damit farblich von einer leeren kaum zu unterscheiden — genau der Fall, den der
    //     Modus finden soll. JETZT: m_Duration (flow.x = Verweilzeit * maxDriveSpeed /
    //     Lane-Laenge) = Dichte-Aequivalent k = q/v. Es waechst mit der Fahrzeugzahl UND mit
    //     der Verlangsamung, ist also streng monoton in der Belastung. Bei freier Fahrt gilt
    //     duration == distance (v = maxDriveSpeed) — freie Strassen behalten ihre Optik exakt,
    //     nur Stau/Stockung laufen jetzt korrekt hoch. Speed (Modus 0) bleibt voellig unberuehrt:
    //     er ist distance/duration, also weiterhin die Vanilla-Formel NetUtils.GetTrafficFlowSpeed.
    //
    // ===== HISTORIE AB HIER (V441.29-Marker, damit dieser Block nicht mehr in die Irre fuehrt) ====
    // Die Punkte (1) und (2) OBEN GELTEN WEITER: die Spurzahl wirkt linear, und gemessen wird
    // m_Duration (Belastung), nicht m_Distance (Durchsatz). Alles AB HIER ist ueberholt:
    //   * der Kompressions-Exponent ist entfallen (die log-Kennlinie komprimiert selbst),
    //   * VOLUME_FULL_PER_LANE heisst jetzt VOLUME_CAPACITY_FALLBACK und bedeutet etwas ANDERES:
    //     die KAPAZITAET je Spur, nicht den volume01=1-Punkt. Die Kapazitaet liegt auf der neuen
    //     Skala bei volume01 = 0,667 ("viel Verkehr"), nicht bei 1 — wer die Zeile unten woertlich
    //     nimmt, liest die halbe Rampe falsch,
    //   * die adaptive Norm (Option C) ist ersatzlos entfallen; sie war die Ursache des
    //     Test-5-Befundes.
    // GUELTIGE Beschreibung der Kennlinie: BlendSpeedVolume in FlowRiversSystem.RiverIterator.cs.
    // Der Text bleibt als Herleitungs-Historie stehen (er dokumentiert, WARUM die Zwischenstufen
    // so aussahen und woran sie gescheitert sind — genau das hat den V441.29-Fund ermoeglicht).
    //
    // (3) ZU STARKE KOMPRESSION. Die sqrt stammt aus der Aera der ABSOLUTEN Menge (N19), wo die
    //     Verteilung ueber alle Strassentypen extrem rechtsschief war. Seit Option C wird PRO
    //     SPUR normiert — die Kapazitaet je Spur ist ueberall aehnlich, die Verteilung damit weit
    //     weniger schief, und sqrt spreizt den unteren Bereich zu stark: 10% Last ergaben
    //     sqrt(0.1)=0.32, also bereits Hellgruen/Gelb fuer eine fast leere Strasse. Das
    //     V441.22-Log bestaetigt die Klumpung (Rampe% = 3/10/29/42/14: 71% in nur zwei Klassen,
    //     nur 14% im satten Gruen und 3% im Rot). Zessons: "speziell auf VIEL und auf sehr WENIG
    //     belasteten Abschnitten". JETZT: Exponent als benannte Stellschraube, 0.75 statt 0.5.
    //
    // KALIBRIERUNG: VOLUME_FULL_PER_LANE ist die Last je Spur, die als "voll" gilt (volume01=1),
    // gemessen in DERSELBEN Einheit, die loadRel bildet — also inklusive TIME_BUCKET_FACTOR.
    // HERLEITUNG (nachrechenbar, nicht geraten):
    //   alt saettigte bei sqrt(d * F) = 10 * n  =>  d * F = 100 * n^2  =>  bei n=2: d*F = 400
    //   neu saettigt bei d * F = NORM * n       =>  bei n=2: 400 = 2 * NORM  =>  NORM = 200
    // Gegenprobe der LINEARITAET (genau der Fehler, der behoben wird): n=1 saettigt bei d*F=200,
    // n=3 bei d*F=600 — also exakt proportional zur Spurzahl statt quadratisch.
    // [SELBSTKORREKTUR V441.23b] Der erste Entwurf stand auf 75, weil "150 auf 2 Spuren" in
    // ROHEN duration-Einheiten gerechnet war, waehrend loadRel mit duration*F arbeitet — der
    // Faktor 8/3 fehlte. Wirkung waere gewesen: Saettigung schon bei ~37% der Referenzmenge,
    // also nahezu flaechendeckend Rot. Gefunden beim Nachrechnen der eigenen Aenderung.
    // Damit bleibt die Optik freier Strassen unveraendert, waehrend belastete Abschnitte
    // hochlaufen (eine Variable nach der anderen).
    // MIT-BETROFFEN (bewusst, V438.2-Praezedenz): volume01 speist auch Ader-BREITE (ADER_FILL)
    // und den "Leere Strassen ausblenden"-Filter (EMPTY_THRESHOLD) — beide folgen der neuen,
    // konsistenten Skala; Farbe, Breite und Filter teilen weiterhin EINE Wahrnehmungsskala.
    // (EMPTY_THRESHOLD 0.08 entspricht jetzt ~3.5% statt ~0.6% Spur-Last = der Filter meint
    // endlich "praktisch leer" statt "fast jede Strasse hat Daten".)
    // V441.25 (JENS-TEST 4: "eine Strasse mit 200 Fz/h ist genauso knallrot wie die L1 mit
    // 1000 Fz/h"): Das ist ein SAETTIGUNGS-Befund — beide Straszen liegen bei loadRel >= 1 und
    // landen im Clamp, wo jede Differenzierung tot ist. Die 200 waren zwar rechnerisch sauber
    // aus der alten Skala hergeleitet, aber die alte Skala mass DURCHSATZ; seit V441.23 messen
    // wir BELASTUNG (duration), und die liegt bei Stockung systematisch hoeher — der
    // Umrechnungsfaktor war unbekannt und ist genau das, was hier zu klein angesetzt war.
    // Das V441.24-Log stuetzt das: stadtweit 12% in c0 (vorher 3%), im Nahzoom sogar 28%.
    // 500 = Faktor 2.5. Begruendung: Zessons' Beobachtung impliziert, dass bereits die 200-Fz/h-
    // Strasse saettigt; damit sie auf ~0.4 (gelb) faellt und die L1 gerade den roten Bereich
    // erreicht, braucht es rund das 2.5-fache. BEWUSST NICHT weiter — ueberschiesst man, wird
    // die halbe Stadt gruen und die Aussage kippt in die andere Richtung.
    // Die V441.25-Diagnose (`Saturiert=x/y maxLast=Nx`) macht die naechste Justierung zu einer
    // RECHNUNG statt einer Schaetzung: maxLast sagt direkt, um welchen Faktor die Norm noch
    // danebenliegt, und die Saettigungsquote, wie viel Differenzierung aktuell verloren geht.
    // V441.29: FALLBACK-Kapazitaet je Spur, nur genutzt wenn Vanillas eigener Wert nicht lesbar
    // oder unplausibel ist. Auf 100 gesetzt = genau das, was die Vanilla-Ableitung im Test 5
    // geliefert hat (`Boden 100=Vanilla`, aus m_Range.max=20 ueber max^2/(2n) mit n=2). Der alte
    // Wert 500 war an der LINEAREN Rampe kalibriert und in der neuen Bedeutung ("Kapazitaet",
    // nicht "Saettigungspunkt einer Kennlinie") schlicht falsch — er haette den Fallback um
    // Faktor 5 gegen den echten Vanilla-Wert verschoben, also genau die Inkonsistenz erzeugt,
    // die eine Plausibilitaets-Pruefung verhindern soll.
    private const float VOLUME_CAPACITY_FALLBACK = 100f;
    // V441.29 (LOG-SKALA — die zwei Anker der Kennlinie, s. Herleitung in BlendSpeedVolume).
    // Beide sind MULTIPLIKATOREN der Kapazitaet, keine Absolutwerte — dadurch bleibt die
    // Kalibrierung gueltig, egal welchen Anker Vanilla liefert (das war bei den alten
    // Absolut-Konstanten nicht so: sie mussten bei jeder Anker-Aenderung mitgezogen werden).
    //   unteres Ende 1/16 der Kapazitaet -> volume01 = 0: eine Strasse mit 6% Auslastung ist
    //               "praktisch leer".
    //   oberes Ende 4x der Kapazitaet    -> volume01 = 1. Da m_Duration im Stau die VERZOEGERUNG
    //               mitzaehlt, heisst das "Fahrzeuge stehen 4x so lange wie bei freier Fahrt" —
    //               ein handfester, benennbarer Stau-Zustand, kein gewuerfelter Anschlag.
    // Die Kapazitaet selbst (loadRel = 1) landet damit bei log2(16)/log2(64) = 0,667, also im
    // Koralle-Bereich = "viel Verkehr". Das ist die semantisch richtige Stelle: Vanillas
    // TrafficVolume-Anschlag misst DURCHSATZ und kann die Kapazitaet nicht ueberschreiten,
    // waehrend unsere Groesse darueber hinaus weiterlaeuft — oberhalb bleibt also bewusst
    // Rampe uebrig, statt dort alles auf denselben Rotton zu klemmen.
    // Als log2-Werte gehalten, nicht als Multiplikatoren: math.log2 ist nicht const-faehig, und
    // ein static readonly waere im Burst-Job der schlechtere Tausch. Die Multiplikatoren stehen
    // dafuer im Kommentar oben — WER SIE AENDERT, MUSS BEIDE ZAHLEN HIER MITZIEHEN (dieselbe
    // Kopplungs-Warnung wie bei TIME_BUCKET_FACTOR). Gegenprobe der Spanne:
    // log2(4) - log2(1/16) = 2 - (-4) = 6, also INV_SPAN = 1/6.
    private const float VOLUME_LOG2_LO = -4f;              // log2(1/16)
    private const float VOLUME_LOG2_INV_SPAN = 1f / 6f;    // 1 / (log2(4) - log2(1/16))
    // V441.26: Plausibilitaets-Fenster fuer die aus Vanilla abgeleitete Norm (s. EnsureVanillaVolumeNorm).
    // Bewusst WEIT: es soll nur voellig absurde Werte abfangen (geaenderte Asset-Semantik, Mod-Overrides),
    // nicht eine legitime Abweichung von unserer eigenen Schaetzung verhindern — sonst waere die
    // Ableitung wertlos, weil sie nur bestaetigen duerfte, was wir ohnehin annehmen.
    private const float VOLUME_VANILLA_MIN = 50f;
    private const float VOLUME_VANILLA_MAX = 20000f;
    // V441.29: VOLUME_CURVE_EXP (0.75) entfiel — die Wahrnehmungs-Kompression steckt jetzt in
    // der log-Kennlinie selbst. Ein Exponent auf einer log-Skala waere doppelt komprimiert.
    // V427.28: TimeMode-Bucket-Skalierung (= 8/3, vorher Magic Number). Der Wert stammt
    // urspruenglich aus Vanilla.
    // V441.29d [AUDIT-FUND F-B2, Quellenangabe korrigiert]: Die 2.6666667f steht NICHT in
    // NetColorSystem, sondern in TrafficFlowSystem.cs:35 (ComputeCityTrafficAveragesJob, fuer
    // die Stadt-Mittelwerte). NetColorSystem nutzt fuer den TrafficVolume-Infoview 5.3333335f
    // (= 16/3, NetColorSystem.cs:456). Beide Faktoren sind real, sie gehoeren nur zu
    // verschiedenen Vanilla-Auswertungen — und die Kapazitaets-Herleitung unten haengt an der
    // 16/3-Variante. Wer die falsche Quelle nachschlaegt, rechnet mit dem halben Faktor.
    // V441.24 (ROBUSTHEITS-KLARSTELLUNG, Zessons-Frage "koennen sich Hintergrundwerte aendern
    // und hart kodierte Referenzen brechen?"): Diese Herkunft ist HISTORISCH, KEINE Kopplung.
    // Wir halten eine eigene Kopie, und in loadRel = volume * F / (Kapazitaet * n)
    // ist F nur noch ein SKALAR, der gemeinsam mit der Kapazitaet kalibriert ist —
    // aendert Vanilla seinen Faktor, aendert sich bei uns NICHTS und die Skala bleibt in
    // sich stimmig. Es ginge lediglich die Vergleichbarkeit mit Vanillas Anzeige verloren,
    // die wir nirgends nutzen (unsere Semantik weicht ohnehin bewusst ab: Vanilla zeigt
    // Durchsatz, wir Belastung). WER F AENDERT, MUSS DIE KAPAZITAET MITZIEHEN — nur ihr
    // VERHAELTNIS bestimmt, wo die Rampe sitzt. V441.29-Praezisierung: die Kapazitaet kommt
    // inzwischen aus Vanilla (EnsureVanillaVolumeNorm), und deren Herleitung enthaelt F selbst
    // (max^2/(2n) entsteht aus 3/16 * 8/3) — ein geaendertes F zieht den Anker also automatisch
    // mit, solange man BEIDE Stellen aus derselben Zahl speist. Genau deshalb steht die
    // Umrechnung dort und nicht als zweite Kopie hier.
    private const float TIME_BUCKET_FACTOR = 8f / 3f;
    private const int MAX_DRAWS_TOTAL = 12000;   // Draw-Call-Budget/Frame (V427.11: 30000 -> 12000, v4 braucht ~1/3); darueber durchgezogene Linie als Fallback
    // V427.9: Gruene-Welle-Chase — korridorweit SYNCHRON wandernde Gold-Pulse (Lichterketten-"Chase";
    // Phase haengt NUR an m_ScrollTime, nicht an speed -> alle Korridor-Edges schimmern im Takt).
    // V427.12: GW-Chase-Konstanten entfernt — ersetzt durch den korridorsynchronen Gold-HERZSCHLAG
    // (siehe Konstantenblock oben + DrawRiver; Konzept-A-Zutat: ruhiger und billiger als wandernde Pulse).
    // V427.10: Zoom-LOD fuer den Draw-Job (laeuft JEDEN Frame): oberhalb PULSE_LOD_HEIGHT sind
    // Pulse/Chase subpixelig -> weglassen (~2/3 der Draw-Calls gespart); Segmentlaenge waechst mit
    // der Kamerahoehe (Gradient-Aufloesung ist aus der Distanz irrelevant). Nahansicht unveraendert.
    private const float PULSE_LOD_HEIGHT = 1000f; // V427.13: Fliessen nur, wo Pixel dafuer da sind — Planungszoom bleibt kartografisch ruhig
    private const int MAX_INSTANCES = 8192;    // harter Cap (EC-6); V427.11: 6144 -> 8192 (durch Draw-Verschlankung bezahlbar)
    // V427.22 (P4, H4/H5): Edge-Baender bremsen 1024 Slots VOR dem harten Deckel — sonst fuellt die
    // schiere Masse an Edge-Baendern (IterateEntity(); seit V442.37 greift das Budget im Merge) den Cap, bevor Kreuzungs-Connector-Boegen (ProcessNode,
    // bleibt bei MAX_INSTANCES) an der Reihe sind (Trace H4(d1): Edge bis zum Kreuzungsrand getrimmt,
    // aber kein Bogen fuellt die Luecke). Kein Guide-Widerspruch, reine Budget-Prioritaet.
    private const int EDGE_INSTANCE_BUDGET = MAX_INSTANCES - 1024;
    // V442.37 (AGG-SPLIT): Kandidaten-Deckel des PARALLELEN Pass 1 (CandidateCollectJob sortiert die Entities im
    // Cull nach Fokus-Distanz und schneidet fokus-fern ab). Bis V442.36 bremste der Band-Cap den Tree-Walk
    // selbst (Intersect false ab MAX_INSTANCES); parallel gibt es diese Bremse nicht mehr — ohne Deckel wuerde
    // ein Weitzoom ALLE Entities der Karte verarbeiten, obwohl der Cache nur MAX_INSTANCES Baender aufnimmt
    // (auf 4-Kern-CPUs saehe man vom Gewinn wenig). Der Deckel ist ADAPTIV: Ausbeute = erzeugte Baender je
    // verarbeitetem Kandidaten (Slots DIAG_BANDS_PRODUCED/DIAG_CAND_USED, EMA 0,3), Cap = MAX_INSTANCES *
    // MARGIN / Ausbeute, geklemmt [MIN, MAX]. [ANNAHME] Startwert 6144 (Ausbeute ~1,5); Kennzahlen im Stats-Log:
    // Cand=total/used Yield= Cap=. Selbstheilend: zu wenig Baender (Cap abgeschnitten, Cache nicht voll) => Cap
    // steigt; Cache voll mit Verwurf im Merge => Cap sinkt.
    private const int CAND_CAP_MAX = MAX_INSTANCES;
    private const int CAND_CAP_MIN = 2048;
    private const int CAND_CAP_START = 6144;
    private const float CAND_YIELD_MARGIN = 1.15f;
    private const int CAND_BATCH = 32;           // Items je Batch des FlowIterateJob (256 Batches bei vollem Cap; je Batch eigene Temp-Caches)
    // V441.13 (Schnittstellen-Audit S9): Anstiegs-Deckel der adaptiven Pollution-Norm pro Agg-Lauf.
    // Ein einzelner endlicher (Mod-)Datenausreisser konnte die EMA-Referenz sonst in EINEM Lauf um
    // Groessenordnungen uebersteuern (alle Edges gruen; Heilung nur geometrisch ueber Minuten).
    // 8x/Lauf laesst echte Szenen-Wechsel (Vorort -> Autobahn) in 1-2 Laeufen durch.
    private const float POLLUTION_NORM_RISE_CAP = 8f;
    // V427.25b: Build-Tag im Stats-Log — beweist deterministisch, WELCHER Stand im Spiel laeuft
    // (CS2 laedt DLLs nur beim Spielstart; "laeuft die neue Version?" ist damit nie wieder Raterei).
    // Bei jeder Optik-Runde mitbumpen!
    private const string FLOW_BUILD_TAG = "V451.0"; // V451.0 (FINAL-POLISH: Bwd-Naht-Basis mit echten Spurbreiten wie der Fwd-Zweig seit V441.36 [B-2], Hotspot-Laeufe-Zaehler je Stadt [B-5]; bildwirksam nur an 2-Arm-Naehten, deren Bwd-Spuren von 4 m abweichen). V442.43 (GOVERNOR AUF EIGENLAST, Zessons "Option B": Aufstieg nur bei Frame-Druck UND Eigenanteil >= 12 %, Abstieg bei fluessig ODER Eigenanteil < 3 % (Hysterese > groesster Takt-Faktor 4 gegen Pumpen); own = Rumpf-EMA + kamerabereinigter Verdraengungs-Schaetzer x Kette-Anteil; Log Own[...] + FreiBew-Topf; Testrunde 20: GovTier% muss von 0/0/0/3/96 auf Tier-0-dominant, FrameMax/Sched duerfen nicht steigen). V442.42 (T19 BESTANDEN, Tag V442.41: Filter 0 Verstoesse/982 Texte, Stempel-Uebergang AUS->AN exakt gesehen, MainThread 0,08 ms ueber 1169 Frames bei Debug AUS, Mod.log still, Player.log fremd; Nachzieher: Filter-Suffix "seit der vorigen Ausgabe" statt "letzte 30 s" (T19: 3 Minuten alte +58 als "letzte 30 s"), Policy-Kommentar ohne Options-Aenderung). V442.41 (LOGGING-CLEAN-UP + HYGIENE, Zessons "clean up run"): Mod.LogDebug mit InterpolatedStringHandler (kein String-Bau bei Debug AUS, Compiler-Beweis), zentraler Wiederholungs-Filter fuer Warn/Error/Debug (30-s-Fenster, 3 frei, Zaehler), Fremd-Logger (Mod.log/DepotZone/TCZ) konsolidiert, 44 INFO->DEBUG (Logging-Policy an Mod.LogInfo), #if-DEBUG-Relikte + Console.WriteLine raus, Stempel-Jobs nur bei Debug in der Kette, Phasen-Wanduhr/Rumpf-Messung entfernt, GW-V272-Zeilen an die 300-Tick-Drossel, Slot 123 + 12 tote usings raus, stale Kommentare korrigiert. // V442.40 (Zessons [A], nach Testrunde 18): Farbmodus = SESSION-STATE, jede Session startet mit "Verkehrslage" (OnGameLoadingComplete setzt 0; keine Settings-Spiegelung mehr). T18-Befund: Stempel C=4,6/I-C=2,6/M-I=2,2/R-M=19,6 ms, Kette 29 ms, 0/121 ueber das naechste OnUpdate; Rumpf Log=8,0 ms vs Sched=0,13 ms (der T17-Sockel WAR das Debug-Logging). // V442.39 (Zessons Testrunde 17 [3]): ZIEL-HOTSPOTS TERRAIN-KONFORM — radiale Zwischenringe im Welt-Raster (HOTSPOT_RING_STEP x effZoom je Wolke), Draufsicht aequivalent, Hoehe folgt dem Gelaende auch bei Cluster-Wolken (R bis 492 m; vorher 100-280-m-Sehnen zwischen fuenf Farb-Ringen); Noise/Huelle je Winkel gecacht. Dazu Diagnose T17b: Phasen-STEMPEL (managed PhaseStampJob, echte C/I/M/R-Zeitpunkte + NextUpd) und Rumpf-Zerlegung Log/Sched. // V442.38 (DIAGNOSE-AUSBAU fuer Testrunde 17 — Zessons: "konkrete Zahlen statt Bilder und subjektive Eindruecke; meine Workstation ist kein Massstab"): KEIN Verhaltens-Code. (a) Frame-Dauern in drei Toepfen Sched/Kette/Frei je avg/max(n) — der Stall-Beweis als Zahl (Sched-max ~ Frei-max = entkoppelt); (b) Phasen Collect/Iterate/Merge als Wanduhr-ms (Merge-Dauer entscheidet P11); (c) Parallelitaets-Beweis im FlowIterateJob (Thread-Index-Histogramm: IterThreads=k/W, Batches, maxJeThread, T0=Main-Thread-Anteil); (d) Einmal-Zeile [FlowRivers-Env] Worker/CPU/GPU/RAM/Aufloesung zum Hochrechnen auf schwaechere Maschinen. Auswertung: scratchpad/log_t17.py. // V442.37 (AGG-SPLIT, Schiffsbau — Zessons: "Kamerabewegung darf das System nicht unter Beschuss nehmen"): Pass 1 des Aggregate-Jobs PARALLEL — CandidateCollectJob (Tree-Walk, Fokus-Sortierung, adaptiver Cap) -> FlowIterateJob (IJobParallelForBatch, RiverIterator-Kopie je Batch, NativeStream je Item) -> AggregateFlowJob = Merge in Fokus-Ordnung mit den Budgets + Pass 2/3 wie bisher. Kennzahlen: AggPhasen=c/i/mF, Cand=/Yield=/Cap=, FrameMax darf nicht mehr mit Agg korrelieren. Design: workspace/2026-08-19/V442_37_Agg_Split_Design.md. // V442.36 (Testrunde 16 BESTANDEN — Zessons: "optisch eine schoene Angelegenheit"; Abschlussrunde [1]-[3]): [2] LINIENBREITE PIXEL-KONSTANT ~3 px von ~270 m bis ~5 km (HALF_W 0.70 -> 1.45 je Zoom-Einheit; die Linie war von 540 m bis 3,6 km nur ~1,5 px und nur nah durch die 0,6-Klemme ~2,6 px => "wird duenn beim Rauszoomen"), Nah-Klemme 0.30 (Nah-Look unveraendert), Fern-Deckel in METERN = DRAW_WIDTH_MAX/2 (berechnet, nicht kommentiert — fern wie der Trunk-Deckel; GW_LINE_ZOOM_MAX entfiel) + Tempo 14 -> 10 m/s, Lambda 28 -> 30 m (Periode 3 s, 86400-teilbar; "nicht so hektisch"); [3] FR_TT_GreenWave in 15 Sprachen: Wellenlauf = reine Animation, keine Fahrtrichtung; [1] LOG-BEFUND (kein Code): jeder Rebuild ist ein FRAME-STALL in Agg-Laenge (AggF=1 in 193/194 Faellen bei Agg 80-175 ms, FrameMax ~ Agg+10..40 ms) — Ursache base.Dependency + Main-Thread-Writer auf gelesene Komponenten (CustomTrafficLights je Sim-Tick) => erzwungenes Complete; Agg ist ein Single-Thread-IJob. Loesung = eigene Runde "Agg-Split" (Doku workspace/2026-08-19/V442_34_35_GreenWave_Feinschliff.md §5). // V442.35 (Zessons: harte Gegenpruefung von V442.34 + Partner-Runde): am Code KEIN Befund in Logik/Lifecycle/Job-Safety; nur Kommentar-Wahrheit (groups-Filter redundant, Konzept-Doc U-Turn-Angabe) + Physik-Vorschlag "Wellenrichtung aus m_CycleOffsetSeconds" als Feature-Entscheid dokumentiert (NICHT gebaut). Doku: workspace/2026-08-19/V442_34_35_GreenWave_Feinschliff.md // V442.34 (Testrunde 15 = ERSTER INGAME-BLICK BESTANDEN, Zessons: "genau so gedacht, richtig super" — Feinschliff-Runde): [2] GLAETTE: Stuetzstellen distanzadaptiv (~2 px Bildschirm statt fix 3,5 m; nah 0,75 m = 37/Periode, fern bis 8 m), SEG_MAX 96->160, GW-VERT-BUDGET per Stretch-Vorpass (Ribbon-Muster: nichts verschwindet, wird nur groeber; Kennzahl Stretch=); [2] SEITENARM: Node-Uebergaenge als STERN (je Korridor-Arm EINE Kurve zur Kreuzungsmitte, End-Tangente = bester Partner) statt Paar-Halbstuecke — keine Doppel-Boegen am Abzweig; [3] Fern-Sichtbarkeit HALF_W 0,55->0,70 + Zoom-Klemme 4,0; Colorblind-Farbe (Okabe-Ito Purpur/Weiss); UX-State GW-Kachel (rechnet/Korridore/keine im Ausschnitt) mit Erklaerzeile, 15 Sprachen. // V442.33 (Selbst-Review VOR Testrunde 15, alle Befunde am Code): (1) [SICHER] Wellen-Auslenkung in KETTEN-Richtung (off *= m_Dir) — sonst 2*amp-Sprung an jeder Naht mit Kurvenrichtungs-Wechsel (a-a/d-d, praktisch jede Kreuzung); (2) welt-stabile Ketten-WURZEL (kleinstes Endpunkt-Paar je Komponente) statt Listen-Reihenfolge (Pass 1a = kamerazentriert => Phase/Laufrichtung kippten bei jedem Kamera-Rebuild); (3) Toleranz-Verkettung 3x3-Zellen + 0,5 m statt exakter Zelle; (4) kleine Nodes: EINE Hermite statt verworfener Halbstuecke; (5) Fern-LOD: Amplitude blendet aus + Raster streckt (Verts) + Kennzahl GwVerts; (6) Zeit modulo Wellenperiode; (7) Edge-Korridor-Cache (Node-Seite ohne Chain-Walks). // V442.32 (Zessons-Idee): GRUENE WELLE ALS EIGENSTAENDIGE WELLENLINIE (Strassenmitte + Kreuzungsmitte, EdgeGeometry-Quelle, kettenkontinuierliche Phase, Puls-Mesh) - Gold-Ader/Gold-Wellen/Overlay-Herzschlag/Chase RAUS, Baender auf Korridoren = normale Baender. // V442.31 (Testrunde 14 bestanden): // V442.31 (Testrunde 14 bestanden, Zessons-GO): MAX_HOTSPOTS 24 -> 32 (Bitmasken-Grenze; Log Akzeptiert=25-26 > 24), Slider "Anzahl Gebiete" 1..32 (Session-State, SetHotspotLimit), Badge "n+" bei Deckel (Slot 140 produktiv), Kalib-Log-Rueckbau folgt. // // V442.30 (Testrunde 13, Log-Auswertung + Robustheit): (A) Prominenz-Absorption war TOTER CODE (ABSORB_DIST 96 < kleinster Peak-Abstand 128/181m; Log Absorbiert=0 in 232 Zeilen, Peaks~250) -> = REACH; (B) Beulen KAMERA-FREI aus EdgeStats + Edge-Kurve statt gecullter/budget-gedeckelter Baender (Log bulged 23<->1 im Zoom-Takt, EdgeBudgetDrops bei Weit-Zoom); (C) RADIUS_MAX aus den Wachen abgeleitet (492) statt 320-Deckel, der ohne Absorption regulaer band (maxR=320 in jeder Zeile); Beweiszahlen Capped=x/n, Ketten=. // V442.29 finaler Run (Zessons "jetzt DICH hoeren"): Hotspot-Block aus Execute() in BuildHotspots() extrahiert (Struktur), OC-Zaehler (Sample-Slot 6/7 -> Diag 112, Allokation seinerzeit 120, seit der Kalib-Zeile 144), HotspotCellCand -> HotspotRankEntry (neutrale Sortier-Eintraege statt Zweckentfremdung), Semantik-Doku am SampleSliceJob (Fahrzeug-Zyklen, Depots, Ziele ohne Transform; Parkplatz-Vermutung am Decomp WIDERLEGT: PersonalCar traegt das Cim-Ziel), HOTSPOT_HYST_NEAR, Union-Rampe. // V442.29: VOLLAUDIT HOTSPOTS nach Testrunde 12 (Zessons "Feature abschliessen, jeden Ast") — WATERSHED-Cluster statt 192m-Ball (Deckel 24 nur noch Zeichen-Deckel; Log Cluster=24 immer = Peripherie leer; Ball-Splitter + assigned-Wache = abrupte Gebietsraender), Prominenz-Absorption, UNION-RENDERING statt Overlap-Merge (merged=0 immer + Coverage-Bug), Saum statt massGain-Aufblasen (Deckel-Konflikt 256), 24 Sektoren + Lipschitz + SEG aus Bildschirm-Umfang, RECOMPUTE-GATE (neue Sample-Generation UND >=2s, sonst Prev-Kopie: kein Springen beim Zoomen) + Hysterese, Bulge-Vorfilter, zell-relative Grid-Summen. Report workspace/2026-08-18/Hotspot_Audit_V442_29.md. // V442.28: EIGEN-RUNDE HOTSPOTS (Zessons "dein Projekt") — GEBIETS-HUELLE statt Kreis (16-Sektor-Radialprofil in HotspotInstance aus den Member-Zellscheiben + unzugeordneten signifikanten Fenster-Zellen; EmitHotspot interpoliert cosinus-weich, Kern rund am Profil-Minimum => Monotonie-Beweis in jeder Richtung; fern bleibt es der bewiesene Kreis), MASSE²-KERN (sitzt auf dem Asset, Gebiete mittig), RUECKSCHAU-GATE (Hotspots nur Live — TimeMode!=0 zeigt andere Tageszeit; Kachel gedimmt + Tooltip), Overlap-Merge RICHTUNGSABHAENGIG + Profil-Union, Log Form=. V442.27: HOTSPOT-VERFEINERUNG (Testrunde 11 [1][2]) — [2] WARM-SAMPLING (VehicleSampleSystem laeuft bei Feature an; Toggle = ein Rebuild aus eingeschwungenen Daten statt Kalt-Start ueber leeres Grid + 16 Ticks + AGG_INTERVAL + EMA-Einschwingen) + Grid-Decay 0.75 (Stichprobe x4, Cluster-Grenzen kippen nicht mehr zwischen Zyklen); [1] FLOOD-FILL-CLUSTER (Seed nach Kernel-Score, BFS ueber 8-Nachbarn belegter Zellen bis 192m zum Seed => Wolken folgen der Bebauung, Fluss/Wald trennen, Ketten hart begrenzt) + EXAKTER SCHWERPUNKT aus Ziel-Positions-Summen (DestGrid float4; Kern sitzt AUF dem Asset statt bis 30m daneben). V442.26: FLAECHEN-FAIRE HOTSPOT-KANDIDATEN (Testrunde 10 [1] — Kern-Fund [SICHER]: der Top-48-EINZELZELL-Schnitt war der wahre "nur Einzel-Assets"-Grund; Assets buendeln ihr Aufkommen auf 1 Zelle, zoned-Gebiete verteilen auf zig Pivots — jede einzeln zu schwach. Jetzt ALLE belegten Zellen Kandidaten, Gruendungs-Reihenfolge nach 3x3-Kernel-Score, Cluster-Masse weiter roh; Signifikanz-Floor 1.8->1.5 [Voll-Einzug bringt Randzellen]; Mess-Zaehler Ziele/Grid/Mieter aus dem SampleSliceJob in der Hotspot-Zeile, die jetzt auch bei n=0 druckt). V442.25: TESTRUNDE-9-RUNDE (Zessons [1][2][3]) — [T9-3] MIETER->GEBAEUDE-Aufloesung (Company-Ziele fehlten KOMPLETT im DestGrid, Vanilla-Muster CarNavigationSystem.cs:1257) + flaechen-faire Signifikanz (Faktor faellt 3->1.8 mit der Zellzahl), [T9-1] Ueberlapp-Merge (Radien wuchsen ueber die Schwerpunkt-Merge-Distanz hinaus), [T9-2] radialer Crest-Schutz (Huegel durchstachen die Ring-Sehnen); V442.24: HOTSPOT-GEBIETS-EHRLICHKEIT (Zessons Testrunde 8 [1][3]) — Radius aus Umfeld-Spread + Masse-Wachstum statt Asset-fixiertem 48m-Grundwert (Zoom-Schrumpf-Fix), gerichtete Zufahrts-Bulges (organische Auswoelbung zu belasteten Strassen), Farbe milchig-heller; V442.23: HOTSPOT-LOD-ENTKOPPLUNG + DISTANZ-LOD + FARBE (Zessons Testrunde 8 [1][2][3]) — Wolken aus dem Boot-LOD entkoppelt (IMMER sichtbar), SEG 32->12 stetig, noiseFade 1->0.25, ungeclampte Zoom-Skala 0.30..6.0 (statt 0.50..2.80), waermere Magenta-Farbe (Gruen von 0.30->0.50 sRGB, Linear 0.073->0.214). Davor V442.22: WOLKEN-RAND VERFEINERT (Audit) — SEG 24->32 (bessere Aufloesung), ZWEI Noise-Oktaven (0.11 Hauptform + 0.03 Fein-Kraeusel, Gesamt max 0.14, Monotonie-Beweis Ring1 0.748<Ring2 0.757 aktualisiert), cos/sin EINMAL berechnet. Davor V442.21: HOTSPOT-LOD + WOLKEN-RAND (Zessons Testrunde 8 [6]): (a) Smooth-max LOD statt math.max-Sprung (polynom. smooth_max(worldR, screenMinR), gewichts-proportionaler Mindestradius 18..30 Einheiten — Relationen in der Ferne proportional, Uebergang sanft statt Sprung); (b) Simplex-Noise Wolken-Rand auf den aeusseren Ringen (2-4), geschlossener Ring im Noise-Raum (cos/sin-Abtastung = nahtlose Kurve), Kern (Ring 0-1) stabil, Monotonie-Beweis: gleicher Faktor (1+0.12*nv) fuer alle betroffenen Ringe. Davor V442.20: KRITISCHER FIX + DIAGNOSE-EHRLICHKEIT (Opus 5, nach dem Testrunde-7-Log): (a) m_DiagStats war 98 Elemente gross, AggregateJob schrieb aber Slot 98 (FitResid) = Write EINEN int hinter das Array-Ende in einem BURST-Job; im Editor faengt das der Safety-Check, im ausgelieferten Spiel (Burst-AOT) NICHT -> stiller Fremdspeicher-Write bei JEDEM Rebuild, seit V442.15 aktiv. Array jetzt 104. (b) Fold war nie ein deutbares x/y (Slot 58 zaehlt STUETZSTELLEN, Slot 59 BAENDER) -> jetzt Fold=gekippte/gesamte Querschnitte + FoldBands=betroffene Baender. (c) FitResid war ein blankes MAX ueber >1500 Fits (Testrunde-7-Log: 4,04m, visuell aber alle Trunks spurtreu = nicht deutbar) -> jetzt max/avg/n. (d) Fold-Ursachenlage aus dem echten Log: LoftDegen=0/4125 WIDERLEGT die LoftLine-Fallback-Hypothese; Fold=5 bei Loft=3369 ist eine Winzgroesse -> KEIN Geometrie-Eingriff, erst die neue Aufschluesselung messen. Davor V442.19: TESTRUNDE-7-RUNDE (Zessons [1]-[5]): (A) Infoview-Fensterchen KOMPLETT: InfoviewMode-Buffer der Prefab-Entity SELBST befuellt (Vanilla fuellt ihn nur in InfoviewInitializeSystem, das fuer Runtime-AddPrefabs nie laeuft — deshalb war das Fensterchen aufgeklappt LEER und die V442.18-Checkbox toter Code; Decomp ToolSystem.cs:460-486 GetInfomodes liest NUR den Buffer, mit nie invalidiertem Cache), Created-Tag abgeraeumt (Duplikat-Falle bei spaeterem Pipeline-Lauf), TTE-Icon via coui://ui-mods (ModManager.cs:468-Host; csproj kopiert images/C2VM-TTE-Icon.svg), Titel "Verkehrsfluss-Analyse" ohne "(TTE)" in 15 Sprachen, FRUEH registriert in OnGamePreload => deterministische Infoview-Menue-Kachel (Klick = Feature an, V442.12-Kopplung). (B) ESC-URSACHE am Bundle belegt: Input-Stack wird in ATTACH-REIHENFOLGE gebaut, InputActionBarrier raeumen per removeWhere alles Fruehere — der permanente V442.17-Consumer (App-Boot-Attach) verlor IMMER, still; Fix = Mount nur bei offenem TTE-Panel + key-Remount pro Konstellation (Elevation-Toolbar-Muster) + escEpoch-Bump einen Render-Zyklus nach Grau-Aktivierung => wir attachen NACH dem Fensterchen, ESC schliesst TTE-Panels rechts->links und das Grau-Fensterchen als LETZTES. (C) GREENWAVE INS VERTEX-ZEITALTER: GW-Ausnahme im PulseBuildJob GEFALLEN (normale Vertex-Boote auch auf Korridoren), statische GOLD-ADER (EmitGoldSpine, nahtlos, Lofts auf Renderzeit-Mitte) + korridorsynchrone GOLD-WELLEN (Welt-Anker, konstantes Tempo GW_WAVE_SPEED) im Puls-Mesh — das Overlay-Gold (lag UNTER dem Band-Mesh, riss an Segmentgrenzen) ist nur noch Fallback (Fernzoom-Herzschlag / Herzschlag+Chase ohne Puls-Mesh); dabei [SELBSTKORREKTUR]: der V442.5-Staffel-FADE war wirkungslos (EmitPill ignorierte color.a, STREAK_ALPHA hart) — jetzt ehrlicher alphaBase-Parameter. (D) MODI-AUDIT: Modus 0/2 solide (Pollution-Formel am Decomp bestaetigt: m_Pollution akkumuliert Emission x VERWEILDAUER, CarNavigationSystem.cs:2180 => /Laenge ist korrekt); Modus 3 (Durchgang) doppelt gefixt: EMA-Publish (PUBLISH_DECAY 0.5 — der rohe 16-Tick-Schnappschuss liess kleine Stichproben zwischen Zyklen springen, Zessons' "divergierende Werte") + Distanz-Fallback THROUGH_DEST_FAR=600m [ANNAHME] wenn Districts keine Aussage haben (ohne gezeichnete Stadtteile war der Modus strukturell gruen); Semantik dokumentiert: ZIEL-fremder Verkehr (Quelle bei fahrenden Autos nicht mehr verfuegbar). (E) ZIEL-HOTSPOTS GENERALUEBERHOLT: Ursachen "unsichtbar" = Overlay-Kreise UNTER dem Band-Mesh + 64m-Zellen-Zersplitterung + Pause-Sampling; jetzt CLUSTER-MERGE im Agg (Top-32-Zellen greedy verschmolzen, Radius waechst mit Gebiets-Ausdehnung) + weiche VERTEX-Scheiben im Puls-Mesh (radialer Alpha-Verlauf, Welt-Radius mit Bildschirm-Mindestgroesse, atmend; Overlay-Kreise nur noch Fallback) + Log-Beweiszahl Hotspots=n. Davor V442.18: POLISH-RUN vor Testrunde 7 (Zessons "User nicht im Dunkeln lassen"): (a) Infomode-CHECKBOX im Fensterchen = ECHTER Schalter (EventInfomodesChanged-Hook, Haken raus = X-Aequivalent via bestehendem V442.17-Merker; vorher Placebo — Grau haengt am Infoview, nicht am Marker-Infomode; Event feuert NUR im UI-Pfad SetInfomodeActive ToolSystem.cs:521/555, kein Selbst-Schliessen beim Aktivieren); (b) Infomode-Titel in Wirkungs-Sprache ("Karte grau abblenden") + INFOMODE_TOOLTIP-Erklaerung in 15 Sprachen (Key-Schema am game-ui-Bundle BELEGT: infomode-item rendert Infoviews.INFOMODE[id]+INFOMODE_TOOLTIP[id]); (c) stale tanToNode-Hermite-Kommentare gefixt (Konstruktion fiel mit V442.13). Davor V442.16: TESTRUNDE-6 [1] TRUNK-SPURFOLGE (Zessons: "Anker gehoeren einem anderen Element und ragen weit hinein" — exakt bestaetigt): Lane-Kurven leben auf der EdgeGeometry (NODE-GRENZE, Decomp LaneSystem.cs:4110), die Edge-CURVE-Endtangente gilt an der NODE-MITTE — der V442.15-Fit zwang Baender in die Richtung des falschen Punkts (S-Schlaege an Zufahrten, SS1/SS2). Jetzt BUENDEL-Tangenten (unnormalisierte Summe der Lane-Endtangenten, Abfahrt b-a / Ankunft d-c, bwd-Lanes laufen bereits in Fahrtrichtung) als primaere Geometrie-Quelle BEIDSEITIG (Edge-LSQ + Loft-Mund-Rahmen, bitgleiche Lane-Mengen = Naht C1 erhalten); PassThrough-GATE bleibt Curve-basiert (Klassifikation). Voll-Span-Pfad war schon immer korrekt (Endtangenten per Konstruktion Lane-Mittel) — deshalb hakten nur LSQ + Lofts. Davor V442.15: TESTRUNDE-5-BEFUNDE (Zessons [1][2][3], alle drei Ursachen am Code/Log/Decomp belegt): (1) KANTIGKEIT — ZWEI Ursachen: (a) Governor-Step-Kopplung ENTFERNT (V428.0c-Relikt: Tier>=2 streckte den Band-Abtastschritt +2/+4m; die V442.14-Boot-Heilung hob die Frame-Last => GovTier>=2 in 34% der Zeit => Step 6-8m statt 4m, und der Tier stand ZUM REBUILD-ZEITPUNKT im Mesh gebacken und persistierte in Niedriglast-Phasen = "ploetzlich hier und da kantig"; CPU-Ersparnis seit async-Rebuild V441.0 entwertet, Verts deckelt der Budget-Vorpass exakt — Zwei-Deckel-Klasse); (b) Loft-Kruemmungs-Floor bemass sich an der BAUZEIT-Mittellinie statt an den GEZEICHNETEN Kanten (kurzer enger Abbieger blieb auf hardMin 6 = 15 Grad/Facette) — jetzt max(Kanten-turn) via BuildLoftEdges, Vorpass preist dieselbe Formel ein; Grad/Seg-Kennzahl (Slots 20-22/26) war fuer Lofts BLIND (meldete max 5 Grad neben sichtbaren Loft-Facetten) und speist sich jetzt aus JEDEM gezeichneten Band. (2) GRAU-STATE — die V442.12-[ANNAHME] "PrefabInitializeSystem initialisiert Runtime-Prefabs asynchron" ist ingame WIDERLEGT (isValid-Log kam nie; activeInfoview liefert bei isValid=false hart null, Decomp ToolSystem.cs:133-143): EnsureFlowInfoview fuehrt die Initialize-Kette jetzt SELBST deterministisch aus (PrefabInitializeSystem.InitializePrefab-Muster, am Decomp als idempotent belegt); Log zeigt isValid= als Beweiszahl. (3) TRUNK-HAKEN — der V442.8-LSQ loeste b/c FREI (nur Anker-Positionen fest, End-TANGENTEN nicht; die Loft-Gegenseite startet mit der echten Edge-Tangente => jede Winkelabweichung = Naht-Knick, und Teilstueck-Richtungen entstehen genau an Kreuzungszufahrten): jetzt TANGENTEN-GEBUNDENER LSQ (b=p0+beta*tan0, c=p3-gamma*tan3; tan aus +-EdgeTangentToNode = DIESELBE Formel-Quelle wie Loft-Arme/PassThrough-Gate; nur Hebellaengen frei, vorwaerts geklemmt wie NetUtils.FitCurve; Naht C1 per Konstruktion = das OePNV-Linien-Prinzip, Zessons' game.dll-Hinweis) — schliesst Wellen UND Haken in einer Familie; neue Kennzahl FitResid=max Stuetzstellen-Residuum (Slot 98). ERWARTUNG Testrunde 6: Kanten rund bei jedem Governor-Zustand (Grad/Seg jetzt inkl. Lofts aussagekraeftig), Grau-State-Log "isValid=True" + Map graut aus, Haken an Biegungs-/Gabel-Stellen weg, FitResid klein (<~1m). // Vorher V442.14: BOOT-ZUVERLAESSIGKEIT (Zessons: "Boote rendern immer noch sehr lazy und nicht sehr zuverlaessig" — DREI Ursachen am Code belegt, alle gefixt): (1) STAFFEL-WELLEN-KARENZ — die V442.5-Einblend-Uhr wurde bei JEDEM unsichtbaren Frame hart genullt; kurzes Zoom-Flackern ueber die Streak-LOD-Hysterese (1040m) startete die komplette 1.6s-Aufbau-Welle neu (erste Frames: enableFade<=0 => 0 Boote) — beim normalen Spielen waren die Boote DAUERND im Wieder-Aufbau. Jetzt zuendet die Welle erst nach >=3s Unsichtbarkeit (m_PulseHiddenAge; der echte "aus dem Nichts"-Moment, den V442.5 meinte); OnGamePreload resettet beide Uhren. (2) HASH-AUSDUENNUNG (m_StreakThin) ENTFERNT — der V440.1-Kommentar dokumentierte selbst "drosselt am Vert-Cap nachweislich NICHT" (Budget wird aus weniger Baendern trotzdem erreicht): keine Kosten-Ersparnis, aber ab der MILDESTEN Governor-Stufe (Tier 1) 50% Zufalls-Loecher = Nachbarstrassen ohne Boote. Die echten Kosten-Knoepfe bleiben (VertBudget 80/60/40k, Frequenz-Gate pulseEvery, Feather-off ab Tier 3); der Overlay-FALLBACK behaelt seine eigene Ausduennung (dort kein Vert-Budget, wirkt echt auf Draw-Calls). (3) DISTANZ-ADAPTIVE PILLEN-SEGMENTE (PULSE_FAR_SEG_DIST=350m) — jede Pille kostete distanz-unabhaengig 36+ Verts, der sichtbare Boot-RADIUS haengt aber am Vert-Budget (BootRadius-Kennzahl); jenseits 350m sind 8 Laengs-Segmente Subpixel-Aufloesung (Facetten <4px auf der ~1m/px-Kartografie-Skala) => Halbierung 8->4/12->6, EINMAL pro Band = nahezu gleiche Optik, deutlich groesserer Radius am selben Budget. ERWARTUNG Testrunde 5: BootRadius=Xm steigt deutlich bzw. -1 (Budget reicht), Boote=x/y-Quote steigt, keine Zufalls-Loecher mehr, kein Wellen-Neustart beim Zoomen. // Vorher V442.13: RUECKBAU PHASE 2B (Zessons-GO "Ballast abwerfen"): Der komplette tote Sankey-Apparat ist ERSATZLOS entfernt, BILD-NEUTRAL (nur beweisbar unerreichbarer Code fiel — Kartierung [SICHER]: seit V442.1 blieben alle Peel/Join/Mate/Mouth/Collector-Felder auf TryAddBand-Defaults, jedes Gate konstant false; Beweise Umkehr-Grep + Compiler-Vollbuild nach jedem Schnitt): (1) Pass 3 AggregateJob — IsNode-Gate => IsLoft, Sankey-Zweige (MouthBasis-Trunk/Branch/Collector/DstMate-Gore) + Mate-Farb-Bloecke + Dominanz-Branch-Filter + goreWidth* + rawToCache-Map + JoinMateIdx-Nachlauf raus, ULP-Fang in den Loft-Exit-Miss-Zweig verlegt, 3 Helper (ComputeMouthDrawnScale/ComputeExitDrawnWidth/ExitTargetDrawnWidth) raus; (2) EmitRibbon auf den EDGE-KERN reduziert (~1205 Zeilen: Profil/Morphs/Kehle/Faecher/Kanten-Docks/Exit-Flucht/Naht-Vererbung weg — Edges zeichnen symmetrisch lerp(wS,wE,t) + Weld + Warp + Feather, bit-identisch uebernommen); (3) EmitPulses auf Edge-/Loft-Kern (~397 Zeilen: Boot-Sankey-Spiegel weg, Welt-Raster-Phase/BandStableHash/Loft-Renderzeit-Mitte leben); EmitPill ohne centerShift-Parameter; Malerordnung: leerer Joiner-Pass raus (Reihenfolge unveraendert Edges->Connectors im V438.3-Key); (4) FlowRiverInstance/RawBand um den Sankey-Feldsatz verschlankt (RawBand 39 Felder; m_MouthSpdEnd LEBT als Loft-Ziel-Arm-Farbe), TryAddBand ohne peelT/peelW/peelBranch; (5) 12 tote Formel-Helfer (GoreZoneLength, PeelRampT, ProfileSample/SampleProfile, DrawProfileWidth, SectionEdges/ComputeSectionEdges, ParentSlotEdges, ColWidthAtDock, FanSideAndTurn, ParentEdgeHalf, ParentShiftBase, JoinParentShiftBase) + ~27 tote Konstanten raus (CurveDerivative/BuildLoftEdges/LoftChordDegenerate/StreakTint etc. LEBEN); (6) Phase-A: skewOut-Schraeg-Regression komplett raus (Momente waren write-only zur Loft-Aera), DisposeArmArrays 11 Container; (7) Logpflege: Kehle/Kante/Verjuengung/Morph/Winkel/JoinSchwenk/JoinFill/Cap/JoinKante/Release/KissTaille/GoreFb/KurvGleich raus (Dauernull-Irrefuehrungs-Klasse), Spitz auf E reduziert; ExitMap/MouthMap/PassLoft/LoftDegen/GW/FillDelta/Naht/Rampe LEBEN. Testrunde 5 testet weiterhin den V442.12-Bildstand — nur schneller. // Vorher V442.12: ABRUNDUNGS-REVIEW (Zessons "minutioes durchgehen"): (a) NUDGE STRUKTURELL ABGESCHAFFT — Pfad-Wahl statt Lage-Korrektur (Voll-Span-Kontrollpunkt-Mittel NUR bei nFull==n, Richtungen mit Teilstuecken -> LSQ-Fit, dessen Stuetzstellen die Buendelmitte LOKAL treffen; der konstante Bauch fuer abschnittsweise Spuren war auch inhaltlich falsch — Wobble-Hypothese B an der Wurzel geschlossen statt gemessen, Nudge-Diagnose-Slots 97-99 wieder raus); (b) ZWEI-WEGE-KOPPLUNG Infoview<->Feature (EventInfoviewChanged: Panel-Klick auf TTEFlowRivers bei AUS-geschaltetem Feature schaltet es ein — vorher haette der User nur Grau ohne Baender bekommen; OnDestroy bestellt ab); (c) FALSCHE-HIGHLIGHTS-BEWEIS gefuehrt [SICHER]: IsMarkerType hat KEINEN None-case (matcht nie), InfoviewMarkerData hat projektweit EINEN Konsumenten (MarkerCreateSystem), BatchDataSystem setzt bei aktivem Infoview nur Farb-Update-Flags, m_WarningCategories=null => keine Warn-Icons — NUR das Grau kommt durch; Initialize-Kette fuer Runtime-Prefabs belegt (PrefabBase:ComponentBase, Created-Query des PrefabInitializeSystem); (d) Einmal-Log "Grau-State aktiv" (isValid-Uebergang beweisbar); (e) neue Kennzahl GW=n (Slot 97 — Korridor-Umfang, x/y-Regel); (f) Kommentar-Politur (stale "GW bleibt Overlay"-/Ghost-Saetze nachgezogen, V441.23b-Nudge-Herleitung auf Pfad-Wahl umgeschrieben). // Vorher V442.11: ABRUNDUNGS-RUNDE NACH TESTRUNDE 4 (Zessons-Punkte [1]-[7]): V442.7 [7] RUECKBAU Vergleich (SnapshotFlowJob/Ghost-Pfade komplett) + Fluss-Spur (FlowTraceSystem/FlowTraceDrawSystem + Bindings + 10 Loc-Keys x 15 Sprachen) ERSATZLOS, ghostFactor aus allen Formel-Quellen (x*1f = IEEE-exakt, Live bit-identisch). V442.8 [1]+[2]: (a) LSQ-FIT — Teilstueck-Geometrie fittet ueber DREI Stuetzstellen (Band-t 0.25/0.5/0.75) per Least-Squares statt 2-Punkt-INTERPOLATION (Stoerungs-Faktor 3 in den Handles war der "komisch geschwungen"-Kandidat; perfekte Kubik bit-genau reproduziert, det-Guard = ehrlicher Fallback); (b) ZICKZACK-FANG LoftChordDegenerate — FitCurve klemmt Handles IMMER vorwaerts (Decomp NetUtils.cs:107), rueckwaerts liegende Anker (Move-It-Ueberlapp) erzwangen S-Schleifen; jetzt Gerade als ehrlicher Fallback, EINE Entscheidung pro Band auf den Instanz-Ankern (Bauzeit-Mittellinie + beide Renderzeit-Kanten + Boote kippen GEMEINSAM), Haarnadel-Klasse (Tangenten-dot<=0.2) bewusst ausgenommen (FitCurves 1.207-Zweig ist dort korrekt); (c) Kennzahlen LoftDegen=x/y (Slots 95/96) + Nudge=avg/max (Slots 97-99, Wobble-Hypothese B messbar). V442.9 [3]: GREENWAVE AUF VERTEX-MESH — SkipForRibbon ENTFERNT, GW-Koerper rendern als normale Meshes in Modus-Farbe (mit V442.6-Ketten waeren sonst ganze Strassenzuege im Alt-Strich-Look); Gold ist reine Overlay-ANIMATIONS-Schicht: Herzschlag-Linie (55% Breite, 2s-Sinus wie Chase) + Chase-Pulse, GW-Loft-Boegen auf der RENDERZEIT-Mitte (BuildLoftEdges-Kontrollpunkt-Mittel, V435.9-Drift-Verbot); Boote skippen GW weiter (Chase ersetzt sie). V442.10 [5]: INFOVIEW-GRAU-STATE — eigener InfoviewPrefab "TTEFlowRivers" (neutraler MarkerInfomode Type=None, verifiziert wirkungslos an MarkerCreateSystem) via PrefabSystem.AddPrefab; solange Flow Rivers laeuft und KEIN anderes Infoview aktiv ist, setzt OnUpdate ToolSystem.infoview (colossal_InfoviewOn=1, Map graut aus); User-/Tool-Infoviews haben Vorrang, OnStopRunning raeumt nur den eigenen; Loca Infoviews.INFOVIEW[TTEFlowRivers] in 15 Sprachen (Options-Pipeline). V442.11 [6]: Tageszeit-Slider als ZUSTANDS-Block (Modus-Badge Live/Rueckschau, Uhrzeit nur in Rueckschau, "Zurueck zu Live" nur wenn Rueckschau aktiv, Zeit-Marker in Drei-Zellen-Konstruktion). [4] Options-Audit ohne Befund (problemsOnly/hideEmpty zweistufig + Loft-Filter-Identitaet, Colorblind eine Palette-Quelle, Hotspots Sampling-Kopplung, Tageszeit Vanilla-bitgleich). // Vorher V442.7-Kurzform + V442.6: TUNING-RUNDE VOR TESTRUNDE 4 (workspace/2026-08-11/V442_5_Testrunde3_Umsetzung.md, Abschnitt V442.6): (1) GRUENE-WELLE-KORRIDORE ZUSAMMENHAENGEND — Sync-Gruppe wird durch 2-Arm-Ketten PROPAGIERT (TryGetSyncGroupThroughChain, Walk bis zur naechsten Ampel, Limit 16): Gold galt bisher NUR fuer Ampel-zu-Ampel-Edges, jeder ampellose Zwischen-Node riss den Korridor auf (vorbestehend!); 2-Arm-Loft-Boegen erben das Gold ueber dieselbe Kette. (2) MODI-2/3-NAHT GESCHLOSSEN — der ProcessNode-Arm-Scan erhebt die Arm-EDGE-Metrik (Pollution/Durchgang) durch die neuen geteilten Formel-Quellen PollutionGoodness/ThroughGoodnessOf (bit-identisch zu TryAddBand); Muender zeigen exakt die andockende Bandende-Farbe statt nodeMean (der V441.1-dokumentierte volle Naht-Step ist weg), smoothstep-Rampe faehrt Quell-Arm -> Ziel-Arm (Metrik ungerichtet: Ziel==Quelle). (3) NEUE KENNZAHLEN [1b]: PassLoft=hit/seen (validiert die 15-Grad-Schwelle; Slots 4/5), BootRadius=Xm + Boote=emittiert/kandidaten (Budget-Schnitt-Distanz via m_PulseBounds[2] — DIE Vorher/Nachher-Zahl zur Boot-Abdeckung). // Vorher V442.5: TESTRUNDE-3-UMSETZUNG (workspace/2026-08-11/V442_5_Testrunde3_Umsetzung.md): (1) [SELBSTKORREKTUR] Malerordnungs-Umkehr aus V442.3 REVERTIERT (Zessons-Rueckfrage bestaetigt: haesslich war allein das STUMPFE Ende — der Boden-Taper traegt das Eintauchen allein, das Untertauchen unter den Hauptstrom ist die richtige Fluss-Metapher; V438.3-Dominanz-Ordnung gilt wieder). (2) FARB-NAHT ALLER MODI: endbezogene Farb-Goodness m_EndGood01Start/End via ComputeArmSourceGoodness ueber die END-BERUEHRENDEN Lane-Summen — bitgleiche Formel+Lane-Menge wie der Mund-m_SourceGoodness; schliesst die im V441.61-Kommentar dokumentierte Modus-0-Grenze (Zessons: "harte Farbkanten bei Geschwindigkeit") und versorgt nebenbei die 2-Arm-Loft-Naehte. (3) BOOTE: Fokus-Distanz-Ordnung im PulseBuildJob (Budget schneidet am FERNEN Rand statt raeumlich willkuerlich — "Boote nur im kleinen Umkreis" war der Cache-Reihenfolge-Break), rebuild-stabiler BandStableHash (4m-Welt-Anker) statt Cache-Index in der Governor-Ausduennung (das Aufbau-FLACKERN), Staffel-Einblend-Welle beim Aktivieren/Streak-LOD-Eintritt (Anker-Hash 0..1.2s + 0.4s Fade, Zessons-Idee "stufiges Aufbauen"). // Vorher V442.3: TESTRUNDE-2-UMSETZUNG (workspace/2026-08-11/V442_3_Testrunde2_Umsetzung.md): (1) EINTAUCH-FIX — Malerordnung im Connector-Pass GEDREHT (leichtester Strom zuletzt/oben; die V438.3-Dominanz-Ordnung verschnitt im Loft-System die Endstuecke konvergierender Zufluesse zum "Andocken" — Beleg: Andock-Punkte auf VERSCHIEDENEN Laengspositionen, die gemeinsame Mundlinie haette eine Querlinie erzwungen) + Boden-TAPER in EmitLoftRibbon (Sichtbarkeits-Boden blendet an beiden Bandenden im t-Raum aus, FLOOR_TAPER_T=0.25 — boden-dominierte Winzlinge tauchen jetzt "bis auf den letzten Pixel" spitz ein/aus; dickere Baender bit-identisch). (2) PASS-THROUGH-LOFT — ProcessNode-Gate armCount<3 -> <2: 2-Arm-Durchlauf-Nodes mit Kurswechsel > ~15 Grad (PASSTHROUGH_LOFT_MIN_DOT, 3D-dot = auch Hoehen-Kuppen) laufen durch DIESELBE EmitLoftBands-Maschine (Trivialfall 1 Beziehung/Richtung, Slot [0,1]) — die SS2/SS3-Sehnen-Knicke an Biegungs-Segmentgrenzen bekommen echte FitCurve-Boegen; Edge-Trimm dort auf das EIGENE Anschluss-Mittel ohne seamBasis (registriert damit in Mouth-/Exit-Map), EINE Formel-Quelle EdgeTangentToNode beidseitig; IsSharpKink/C3-Kink-Rundung ENTFERNT (>53 Grad zuendet erst recht das Loft). LOG-DEUTUNG: Loft= steigt stark (2-Arm-Lofts zaehlen mit), LaneDev-Mittel sinkt strukturell durch viele triviale Durchlauf-Messpunkte (NICHT als Kreuzungs-Verbesserung lesen), Fold-Soll weiter 0 (neue Kandidaten: enge Knicke breiter Strassen). // Vorher V442.1: TESTRUNDE-1-VEREDELUNG (Zessons-Verdikt: Loft-Layer funktioniert; Befunde workspace/2026-08-10/V442_1_Testrunde1_Befunde.md): B1 Loft-BOOTE fahren auf der RENDERZEIT-Mesh-Mitte (BuildLoftEdges = geteilte Formel-Quelle RibbonBuildJob+PulseBuildJob; Kontrollpunkt-Mittel der beiden Kanten-Béziers ist EXAKT die gezeichnete Bandmitte — vorher Bauzeit-Mittellinie auf Welt-Slot-Offsets, im Nahzoom Meter neben dem Band) + lokale gezeichnete Boot-Breite; B2 GHOST-Loft schrumpft um seine EIGENE Mitte auf 0.55 (Edge-Konvention V429.1; vorher skalierte die Mundbreite und verschob die Slot-Positionen — Snapshot-Ghost ragte seitlich heraus); B4 kurvenadaptive Pillen-Laengs-Segmente (8 gerade / 12 ab ~29 Grad Banddrehung, EIN Drehwinkel pro Band steuert auch die Gore-Zone). SS4-Befund "kantig+Spalt" NICHT per Stellschraube behandelt — Kandidaten Fold/Ghost/Nachbar-Band, Runde-2-Klaerung per Fold=/Loft=-Kennzahl (Segmentzahl als Ursache widerlegt: 5-Grad-Floor). // Vorher V442.0: MOUTH-LOFT (TABULA RASA Kreuzungs-Layer, Zessons-GO 2026-08-10; Architektur workspace/2026-08-10/V442_0_Mouth_Loft_Architektur.md): Kreuzungsbaender an >=3-Arm-Nodes sind FREIE LOFTS zwischen partitionierten Mund-Kanten — Quell-Mund (Haltelinie des Einlauf-Arms) und Ziel-Mund werden in Slots partitioniert (Anteile = bestehende sharePre/connWidthPre-Kette; Sortierung ueberkreuzungsfrei nach Abbiege-/Herkunfts-Richtung), jedes Band ist die Flaeche zwischen ZWEI eigenstaendigen Kanten-Kurven (NetUtils.FitCurve Slot-Punkt->Slot-Punkt, zoomrichtig zur Renderzeit in EmitLoftRibbon). Kontakt zwischen Baendern existiert NUR an den Muendern (Buendigkeit = Eigenschaft der Partition, keine Naht-Mechanik); Farbe = goodness-Rampenfahrt Quell-Arm -> Ziel-Arm ueber t (keine Meter-Konstante im ganzen Pfad). Der komplette Peel/Join/Mate/Naht/Morph/Hug-Apparat ist fuer >=3-Arm-Nodes ABGEKLEMMT (LOFT_JUNCTIONS; alter Code steht fuer A/B-Vergleich, Rueckbau per Compiler-Beweis nach Ingame-Beweis). Mundbreiten via Mouth-/Exit-Map bitgleich zur Edge-Seite (AderWidthRaw). // Vorher V441.104: DIVERGENZ-ABLOESUNG + HUG-SCHWUNG + HOST-SAUM (3-Wege-Architektur-Wettbewerb A/B/C, s. workspace/2026-08-09/V441_104_Umsetzung.md): E0 hugTurn=saturate(0.25+0.75*cosTurn) gegen 90-Grad-Spitzboegen; D geometrische Naht-Abloesung (dLat/releaseWidth, SLOT_RELEASE_START=0.7) ersetzt die TRUNK_TAPER_LEN=8m-Kopplung an 4 Naht-Stellen (Zessons' Zahlen-Kritik an der Wurzel); E1 Host-Saum-Unterdrueckung an Slot-Kanten (own.PeelStep/JoinStep-Fenster); Diagnosen Release (Slots 56/57) + LaneDev (Slots 93/94, Bezier-Intuition empirisch). Naeherungen Runde 1 dokumentiert (releaseWidth symmetrisch, keine Monotonie). // Vorher V441.101: KANTEN-LEDGER Stufe 0-2: (2) Slot-Masken m_PeelSlotMask/m_JoinSlotMask + UnitMask + Bauzeit-Befuellung + Diag SlotMask P/J; (1) ComputeSectionEdges bit-identisch; (0) MODEL-DIVERGENZ-HOTFIX: ALLE 6 Divergenz-Stellen auf asymDiff-Modell umgestellt — 4 Morph-Ziele (PeelMorph+MergeMorph, Band+Boot) + 2 Wrapper (ParentShiftBase+JoinParentShiftBase). Body und Ziel nutzen jetzt dieselbe Formel (vorher divergierten TrunkCenterShift/JoinCenterShift um bis zu csum(sideW)/2 vom asymFrac-Body). Vorher V441.100: ASYMMETRISCHES PROFIL (Phase 2): CenterShift eliminiert — Breitenasymmetrie direkt in halfPos/halfNeg, RE_CENTER_FRAC am Exit-Mund, kein Gegenkanten-Schwenk mehr. Vorher V441.98: COLLECTOR-VERJUENGUNG statt Edge-Aufblaehung (Zessons V441.96-Test, volle Freiheit: "mach was du fuer richtig haeltst"): (1) ZWICKEL-FADE ersetzt den V441.92-Band-Keil ("Aufblaehen war nicht die Idee"): Zone jetzt WELT-basiert (zoomstabil — vorher wuchs der Keil beim Reinzoomen, gezeichnete Breite x Welt-Laenge gemischt) und hart kurz (2..min(12m, 0.35len)); der Ueberstand wandert ueber die Zone zunehmend in den transparenten SAUM (featherArrival, Deckel 0.95*half statt 0.25 NUR dort) — opaker Kern verjuengt zuegig auf die Edge-Breite, Rand faded = Zessons' "fuellen, fluessig faden, verjuengen". Boot-Arrival-Rampe ERSATZLOS raus (Boote fahren auf dem Kern, nicht im Fade). (2) TRICHTER-FLUCHT (SS3 "Trichter bappt daneben", ERRECHNET statt gemessen): Collector-Endbereich (min(0.3len, 8m)) wird quer auf seine END-TANGENTEN-GERADE projiziert — die ist per bewiesener Anker-Kette (Ende bitgleich auf Ader-Anker, End-Tangente = Arm-Tangente) exakt die ADER-FLUCHT; der symmetrische Trichter oeffnet damit geometrisch IN der Flucht statt neben dem Bogen. dot-Form selbstkorrigierend, Zone kurz (Morph-Kleben-Klasse unkritisch), disjunkt zu den Morphs (Collector nie JoinBranch; Peel s-basiert 0.15len vs. Flucht e-basiert 0.3len), Boot-Spiegel in lerp-Form. (3) [SELBSTKORREKTUR] FillDelta-Erwartung war FEHLZUORDNUNG (misst Edge-Eigenschaft, nicht die Mouth-Naht — Log-Kommentar korrigiert; die Mouth-Map selbst ist mit 71/72-Quote gesund). OFFEN (naechste Runde, SS4): Faelle ohne Farb-/Form-Transition — Kandidaten SankeyDegradiert=5(Geo) ohne Morph/Gore/Mate-Kette + Naht MISS 8. PRUEFEN: SS1/SS2-Stelle (kein Keil mehr, weicher Fade-Zwickel), SS3-Trichter in der Ader-Flucht, Aufweit-Kennzahl bleibt aktiv. // Vorher V441.96: UNIFIKATION 1-3 (Zessons: "Code-Qualitaet der gesamten Darstellungs-Strecke — auch die grossen ausgenommenen Punkte, Kontext egal"): Die drei bug-traechtigsten EmitRibbon<->EmitPulses-Duplikat-Paare sind auf je EINE Formel-Quelle gezogen, SOLL-BIT-IDENTISCH (gleiche Operationen in gleicher Reihenfolge; ghostFactor 1f = IEEE-exakt): (1/3) SANKEY-PROFIL SampleProfile/DrawProfileWidth (Herd von V434.2, V441.56/63-Spiegeln; Steps stehen im Sample fuer Shift via FromStep + transMass bereit — im Boot entfallen dadurch 2 redundante smoothstep-Vektoren pro Puls, bit-identisch da die Bequem-Wrapper mit exakt diesen Steps delegieren); (2/3) ColWidthAtDock (V441.89-Boot-Doppel-Bug-Herd; nutzt intern SampleProfile — private wegen CS0051, FlowRiverInstance ist privat); (3/3) GoreBlendWidth (V441.3-Herd vergessener Trichter-Deckel-Spiegel; Gate SEPARAT von der Breiten-Quelle — Join-Seite gated auf m_GoreWidthEnd, misst colWEnd). Jeder Schritt einzeln gebaut (0/0). NICHT unifiziert (begruendet): Morph-Bloecke (Band dot-Form vs. Boot lerp-Form = verschiedene Anwendungs-Algebra, nur die ZIEL-Formeln sind gleich — Kandidat fuer 4/n), Kanten-Basen (edgeShiftBase-Berechnungen strukturell job-verschieden: gehostete Vektoren vs. Roh-Felder mit eigenen Breiten-Quellen), trW im Peel-Morph (Peel-only-Profil mit skalarem t — SampleProfile wuerde eine unnoetige Join-smoothstep pro VERTEX kosten). // Vorher V441.95: MOUTH-MAP (Zessons: "geh die ausgenommenen Punkte an, prioritaet auf dem, was die Verbesserungen tangiert"): Der V441.88-SPIEGEL fuer die EINLAUF-Naht — die letzte offene Naht-Divergenz-Klasse. Die ankommende Edge registriert an ihrem Ankunfts-Anker (Curve.d) ihre End-Inputs (m_EndBasisEnd/m_EndVol01End/m_Volume01); ComputeMouthDrawnScale konsumiert sie VOR der Arm-Rekonstruktion — der Mund rechnet damit ueber EXAKT die Edge-Quelle (das Log wies die Rest-Divergenz als FillDelta max 0,57 aus: Arm-Scan-Volumen + Knoten-Mittel-Neutral-Ebene vs. endbezogenes Edge-Volumen). Beide Aufrufer (Trunk + Branch-am-Mate) durch dieselbe Funktion -> die V435.1-Identitaets-Garantie bleibt strukturell; PeelW skalieren mit widthStart/WidthBasis exakt mit (Masseerhaltung). Miss -> alter Weg, nie schlechter; die Anker-Bitgleichheit ist am Einlauf NICHT formal bewiesen (anders als am Exit) — deshalb Kennzahl `MouthMap=x/y` (Slots 87/88), und FillDelta MUSS bei hoher Quote gegen 0 fallen (die Bewegungs-Kennzahl der Runde). AUSSERDEM in dieser Runde geklaert: Die Faecher-Slot-Parkettierung (dokumentierte offene Baustelle) tangiert die Vereinigungs-Kette NICHT — offE ist fuer Trunks (endCentered seit V435.2) und Joiner (endOverride) strukturell 0; die Slots leben nur in Degradiert-Boegen (dort Slot-Breite == Zeichen-Breite = konsistent) und Override-losen Ausnahmen (Log: NoCol=0) -> KEIN Umbau noetig, Baustelle kleiner als dokumentiert. PRUEFEN: MouthMap-Quote (~100% erwartet), FillDelta -> 0, Einlauf-Muender buendig an den Edge-Enden, sonst kumulativ wie V441.94. // Vorher V441.94: G-WELD ZUR BAUZEIT (Zessons: "Workarounds durch robuste Loesungen ersetzen" — der V441.93-Uebergang 'Weld-Baender auf altem RGB-Pfad' ist damit getilgt): Seam-goodness wird im AggregateJob-Nachlauf angeglichen (seamG-Map, RegisterWeld-Key-Konvention Anker+WarpShift im 0.25m-Raster): reine goodness-Naehte -> beide Enden auf das Mittel (Rampen-Fahrt laeuft jetzt AUCH ueber 2-Arm-Stoesse, Naht bitgleich); Misch-Naehte (Neutral-Partner) -> Sentinel = alter Farb-Weld-Pfad fuer BEIDE Seiten (kein neuer Sprung); Solo-Eintrag (Partner ausserhalb Agg-Cull) -> eigener Wert (graceful wie der Render-Weld-Miss). Der SeamBasis-Ausschluss in beiden Mesh-Farb-Gates ist ersatzlos ENTFERNT — Band und Boot lesen dieselbe angeglichene Instanz, strukturell synchron statt Marker-Konvention. Die Renderzeit-Weld-Map blieb unangetastet (float4x2 voll; ein Mesh-Sonderpfad haette den PulseJob-Drift-Herd neu geoeffnet) — Quelle ersetzt statt Layer gestapelt, exakt die V441.88-Philosophie. WORKAROUND-INVENTUR (deterministisch, grep nach den Selbst-Benennungen des Codes): verbleibend NUR dokumentierte strukturelle Grenzen oder bewusste Design-Entscheide; echte offene Bau-Kandidaten sind (a) Einlauf-Mund-Fallback-Ebenen (ComputeMouthDrawnScale — gleiche Klasse wie die geloeste Exit-Naht, eigener Konsument PeelW*=s), (b) Faecher-Slot-Parkettierung (offsetEnd aus connWidthPre vs. Bilanz-Endbreiten), (c) EmitRibbon<->EmitPulses-Formel-Unifikation (Tier-2, ~15 Spiegel-Bloecke, 4 dokumentierte Bug-Vorfaelle) — je eigene Runde, (c) mit Soll-bit-identisch-Kriterium. // Vorher V441.93: UEBERSTRECK-SICHERUNG + RAMPEN-FAHRT (Zessons: "beide Seiten checken — nichts darf herausragen/sich rausdrehen; Farbuebergaenge auf Praezision"): (1) UEBERSTRECK-ANALYSE beider Seiten, Ergebnis: die Kanten-Konstruktion HAELT strukturell — kante = -side*max(0, elternHalf - wParent/2) legt die Branch-AUSSENKANTE exakt auf die Eltern-Kante (Aussenkante = elternHalf, nie darueber; wParent per min() <= Elternbreite), Querschnitte koennen sich nicht "rausdrehen" (alle Terme sind Quer-SKALARE entlang der eigenen Kurven-Normale, keine Rotation). EIN echter Fund: arrival war UNGEKLEMMT -> ADER_MAX-Fang (Join-Anteil anteilig gekuerzt, gleiche Mechanik wie delta>0-Zweig, arrival aus echtem csum = bit-konsistent zum Profil; sideW-Invariante nachgezogen; Diag misst NACH Klemme, F-1-Regel). (2) RAMPEN-FAHRT (Farb-Praezision): Der Band-Verlauf mischte die ENDFARBEN im RGB-Raum — RGB-Lerp zweier Rampenfarben graut zur Mitte aus und ist nur an den Stopps gleich der Rampe; da die Mate-Kette goodness vererbt (lerp+smoothstep = Renderer-Formel), entsprang jeder Branch in der RAMPEN-Farbe, waehrend der Trunk dort die MISCH-Farbe zeichnete = struktureller Ton-Mismatch an jeder Peel-/Join-Naht ("manchmal leicht sprunghaft"). Jetzt: neues Instanz-Feld m_GoodnessSE (Sentinel -1 = Neutral), Mesh wertet GradientColor(lerp(gS,gE,tColor)) PRO QUERSCHNITT aus — jeder Zwischenwert liegt AUF der kalibrierten 9-Stopp-Rampe, Naht-Farben bitgleich; Endwerte bitidentisch zu vorher (GradientColor(gS)==ColorStart) -> Weld-/Mate-Endwert-Garantien unberuehrt. Weld-faehige Baender (SeamBasis-MARKER — Band und Boot pruefen dieselben Marker, nie den Hit -> deterministisch synchron) bleiben auf dem alten Pfad (der Weld mittelt FARBEN; g-Weld = eigene Runde, c1.w-Kanal waere frei). GradientColor liegt IM AggregateFlowJob-Struct — Mesh-Jobs rufen sie qualifiziert (AggregateFlowJob.GradientColor; private Sibling-Nested-Zugriff, vom Compiler bewiesen — meine erste "Klassen-Ebene"-Annahme war falsch und flog im Build auf); m_Colorblind als Job-Snapshot-Feld (V441.47-Muster). Kosten: ~33k Rampen-Auswertungen pro REBUILD + 1/Puls — vernachlaessigbar. PRUEFEN: Farbverlaeufe ueber Kreuzungen (kein Grau-Matsch, kein Naht-Ton-Sprung), Ankunfts-Breite (V441.92) + Aufweit-Kennzahl, nichts ragt/dreht sich raus. // Vorher V441.92: ANKUNFTS-BREITE (Zessons-Kompromiss aus dem V441.91-Test, als Wurzel-Fix gebaut): Die SS2-Stufe war die V432.0b-KOMPRESSIONS-RAMPE — bei delta<=0 (Vereinigungs-Summe > Exit-Ader) drueckte sie den Collector KURZ VOR der Kreuzungskante auf die Edge-Breite zusammen und ersetzte dabei sogar die echten Join-Slots durch einen seitenlosen Ersatz-Slot. Seit dem Sankey-Modell ist delta<=0 aber der NORMALFALL kraeftiger Vereinigungen (Beziehungs-Summe kennt keine Saettigung, die Edge-Basis x Fuellung schon). JETZT: (1) Collector behaelt bei delta<=0 seine ECHTEN JoinT/JoinW/sideW und endet an der Kante mit voller Ankunftsbreite (naturalEnd + joinSlotSum) — das Y laeuft komplett zusammen; (2) neue arrivalW-Map (Key = Exit-Anker wie exitEdge, Gegenrichtung) traegt die Ankunftsbreite zur ABFAHRENDEN Edge — gesetzt im Nachlauf nach Pass 3 (dort sind alle Collector-Werte final, kein Ordering-Problem), neues Instanz-Feld m_ArrivalW (0 = inaktiv; Ghost erbt via Snapshot-Vollkopie); (3) die Edge startet buendig auf der gezeichneten Ankunftsbreite und verjuengt winkelbegrenzt (0.5*Ueberschuss*MERGE_WIDEN_SLOPE, Deckel 0.35len) auf ihr lineares Profil — die Stufe liegt jetzt als sichtbar-weiche Beruhigung AUF dem Segment (masseerhaltend ehrlich: direkt hinter der Kreuzung traegt die Strasse die volle Masse real). Band+Boot formelgleich (Boot ohne Ghost-Faktor — der PulseJob kennt keinen Ghost); arrDrawn nutzt die Clamp-Kette des Collector-Profil-Endes = Naht buendig; Platzierung NACH Ghost-Block+Weld (kein Skalen-Mix, V439.2-G-1-Klasse); weldS-Kollision strukturell unmoeglich (arrival nur an >=3-Arm-Exits, SeamBasis nur an 2-Arm-Stoessen). delta>0 (Exit-Trichter auf die Ader) bleibt UNVERAENDERT inkl. Aufweitungs-Slot ohne Joins. NEU: Kennzahl `Aufweit=n max=Xcm` (Slots 85/86). AUS DEM V441.91-LOG bestaetigt: Morph P=51/51 M=49/49 (volle Abdeckung), Winkel Deckel=0/49 (Kurzband-Klasse hier nicht aktiv), MissNah=0 (der 1 Map-Miss ist eine nie registrierte Edge, ULP-Klasse widerlegt), ExitStufe=0 misst nur die FORMEL-Differenz — die gezeichnete Stufe war die Kompression (F-1-Lehre erneut). PRUEFEN: SS2-Stelle (Y laeuft voll zusammen, Edge beruhigt sich auf dem Segment), Aufweit-Kennzahl > 0, keine neue Stufe an schwachen Exits. // Vorher V441.91: PRAEZISIONS-RUNDE (Zessons: "Abweichungen koennen wir uns nicht leisten; konkrete Faenge definieren"): (1) V441.90-RESTLOCH ZU — die Morph-Zonen liefen bei kurzen Eltern (<~18m) per Invarianten-Deckel frueher aus als die Gore-Zone, im Restfenster trug KEIN Term. Jetzt: volle Gore-Zone IMMER, die 0.37/0.63-Invariante haelt stattdessen ein tTr-/tCol-CLAMP in der Anwendung (Zielpunkt friert am letzten gueltigen Kurvenpunkt ein — stetig in s, kein Misch-Anker); Aktivierung explizit an PulseMateT<0.37 bzw. JoinMateT>0.63 (war implizit im Zonen-Vorzeichen). Regelfall BIT-IDENTISCH zu V441.90 (der Deckel griff nur bei kurzen Eltern) — der Ingame-Test bewertet also weiterhin genau den V441.90-Fix. Band+Boot alle 4 Setups + 4 Anwendungen. (2) WINKEL-FAENGE (RibbonDiag 52-55, Log "Winkel Deckel=x/y maxE/maxK"): Die Kurzband-Klasse (90-Grad-Abbieger, Bezier stoesst an die Kreuzungskante ohne Faecher-Raum) bricht das 10,6-Grad-Winkel-Soll der goreLenJoin-Herleitung still am 0.35len-Deckel und laesst die Kanten-Rampe (fanLen=0.45len) steil werden — beides jetzt gezaehlt/als max-Grad gemessen statt anekdotisch (Einheiten: quer GEZEICHNET / laengs WELT = sichtbarer Bildschirm-Winkel, gleiche Semantik wie die Zonen-Herleitung). (3) EXITMAP-MISS-URSACHEN-FANG (m_DiagStats 84, Log "MissNah=x"): die 2/119-Misses koennen ULP-Zellgrenzen-Kipp ODER nie registrierte Edges (EndBasis<=0.5) sein — Nachbar-Zellen-Zaehlung (NUR zaehlen, nicht nutzen: blinder Nachbar-Lookup koennte fremde Edge-Breiten holen) trennt die Klassen; erst bei belegtem ULP-Anteil lohnt ein praeziser grenznaher Fang. (4) Determinismus-Basis verifiziert: alle 3 Mesh-Jobs sind IJob (single-threaded), Diag-Zaehler race-frei; SnapshotFlowJob ordnungserhaltende Vollkopie. PRUEFEN: wie V441.90 (Split/Trichter/Morph P,M/ExitStufe=0) + neu Winkel-Zeile und MissNah. // Vorher V441.90: MORPH-REGRESSION GEFIXT (Zessons-Test V441.89: "Aufsplitten wieder unfoermige Kanten, keine Faecher-Optik fuellt die Zwickel, Gewichtung weg, tritt zu spaet aus + biegt zu grob, Trichter sitzt voellig falsch, Zusammenlaufen nicht aus einem Guss" — ALLE Symptome aus EINER Ursache): Die V441.85/87-Morphs projizierten ueber eine LANGE Zone (max(gore, Querweg*5.33), Deckel 0.45len) voll auf die Eltern-Kurve. dot(pZiel-p) absorbiert dabei die KURVEN-DIVERGENZ — das Band KLEBTE am geradeaus laufenden Trunk/Collector statt ab Meter 0 mit dem eigenen Bogen zu divergieren: Aeste deckungsgleich uebereinander (nur der breiteste sichtbar = "Gewichtung weg"), Gore-Breiten-Blend (goreLen ~4m) verbraucht BEVOR sie sich loesen (= harte Zwickel ohne Faecher), gesamte Divergenz am Zonen-Ende grob nachgeholt (= spaeter Austritt, grober Knick, verzerrter Mund). Die ALTE Offset-Mechanik (konstante Amplitude, lange Auslauf-Rampe ueber fanLen) hatte das strukturell nicht — sie war die gute Optik, die V441.87 ersetzte. FIX: (1) Morph-Zonen auf die GORE-ZONE gekuerzt (min(goreLen, tTr/tCol-Invarianten-Deckel)) — die Projektion behaelt ihren echten Gewinn (exaktes, selbstkorrigierendes Andocken an die ECHTE verschobene Eltern-Mitte + lokale Kante; in 4m ist die Divergenz-Absorption unsichtbar), verliert das Kleben; (2) die vier Kanten-Rampen-Gates (!peelMorph/!mergeMorph, Band+Boot) ENTFERNT — edgeShiftBase/edgeShiftEndBase laufen wieder IMMER klassisch ueber fanLen aus (Ziel der Projektion enthaelt am Ansatz denselben Kanten-Betrag -> lerp-Uebergang stetig, keine Doppelzaehlung); (3) parentShift-Fallbacks bleiben gegatet (der Morph deckt exakt ihre Zone). querWeg-Terme ersatzlos (Umkehr-Suche clean, MERGE_WIDEN_SLOPE lebt legitim in goreLenJoin weiter). NEU: Kennzahl "Morph P=x/y M=a/b" (RibbonDiag 48-51) — die Abdeckungs-Frage, an der die Regressions-Analyse fast scheiterte (PeelFix zaehlt den Redock-Nachlauf, nicht den Morph). GESUND bestaetigt aus dem V441.89-Log: ExitMap=117/119 + ExitStufe=0cm (V441.88-Map perfekt -> Farb-Transition stimmt, bleibt), colWEnd + sideW-Clamp bleiben. PRUEFEN: Split-Zwickel gefuellt + frueher weicher Austritt, Trichter-Sitz, Morph-Quoten, ExitStufe weiter 0. // Vorher V441.89: STOLPERSTEIN-SWEEP (Zessons: "Kollisionen, falsche/unerfuellte Abhaengigkeiten, Ueberfluessiges muss weichen") — zwei Funde, EINE Loesung: (1) BOOT-DOPPEL-BUG [seit V441.77]: edgeHalfEndMid kam aus ParentEdgeHalf(band, true, zoom) — die Funktion liest HARDCODED m_GoreWidthSTART (Peel-Feld; ein End-Pendant existierte nie), und `true` ist ihr GHOST-Flag = 0.55-Skala auf einem Live-Wert im ghostlosen Puls-Job. Das Boot-Kanten-Dock rechnete also mit falschem Feld in falscher Skala, waehrend der Bandkoerper m_GoreWidthEnd nutzte (V441.50-Klasse positionelle bool-Parameter + V435.9-Duplikat-Drift). (2) PHANTOM-KANTE [V441.86-Fund-3, jetzt geloest]: alle Join-Ende-Mechanismen rechneten gegen m_GoreWidthEnd = EXIT-MUND-Breite; am Dock-t (0.88-0.97) ist der Collector real schmaler (spaetere Join-Beitraege fehlen dort) — der Joiner dockte an eine Kante, die an seiner Muendung nicht existiert. LOESUNG: bandkonstante LOKALE Collector-Profilbreite am Dock-t (colWEnd/colWEndMid) aus der Mate-Referenz — WOERTLICH die Profil-Formel, die der Collector selbst zeichnet (WidthStart - csum|peelW|*stepP + csum joinW*stepJ, Boden TRUNK_MIN_FRAC; Muster = Peel-Morph-trW aus V441.87). Konsumenten umgestellt, Band+Boot formelgleich: fanTrunkHalfEnd (damit Kanten-Dock edgeShiftEndBase + Morph-Ziel + Join-Kehle automatisch), End-Gore-Blend wParent (beide Jobs), goreLenJoin-colDrawnZone (beide Jobs), JoinFill/Cap-Diagnose (misst wieder den GEZEICHNETEN Zustand, F-1-Regel). m_GoreWidthEnd ist nur noch "Collector existiert"-Gate + ehrlicher Fallback ohne Mate (Feld-Kommentar nachgezogen). ERWARTUNG: JoinFill steigt strukturell (Referenz ist die ehrliche kleinere Breite), Joiner-Docks ruecken auf die ECHTE Collector-Kante — auf kleinen Kreuzungen bis zu halbe Bandbreite Korrektur. GEPRUEFT ohne Befund: Morph-Zonen-Disjunktheit, Ghost-Pfade (GhostCache-Mate + 0.55 nur im Band-Job), Fallback-Ketten (Mate-los -> exakt heutiger Stand), exitEdge-Map-Interaktion (liest schon die konsistente Quelle), keine weiteren toten Layer im Join-Stack. // Vorher V441.88: EXIT-NAHT-MAP (Zessons: "erst bestaetigen, dann bauen; auf sich im Weg stehende Alt-Layer achten"). BESTAETIGT vor dem Bau: (1) Anker-Bitgleichheit steht — anchorOut == Edge-Abfahrts-Anker (Filter inkl. Grenzfall x==TOUCH beidseitig selbst gelesen, Fwd UND Bwd; gleiche Buffer-Reihenfolge, gleiche Division), Collector endet via endCentered/offE=0 EXAKT darauf (endFan = end + v*0 = end; Hermite setzt .d woertlich; Fit-Pfad reicht P0 durch, Trimm dort exakt 0). Restfaelle +-1 ULP: Edge-Offset-Pfad + Degenerations-Fallback -> gezaehlte Misses. (2) STUFEN-URSACHE PRAEZISIERT: Die Formeln beider Nahtseiten sind im REGELFALL laengst bitgleich (gleiche Lane-Summen, gleicher Divisor, gleiche BlendSpeedVolume/SmoothValue/Ader-Kette; SmoothValue ist seit den 1.0-Gewichten ohnehin Konstanten-Fold) — die sichtbare Stufe kam aus DIVERGIERENDEN FALLBACK-EBENEN: outNeutral kippt die Collector-Seite aufs Knoten-Mittel, waehrend die Edge ihr endbezogenes Volumen trotz Neutral-Flag nutzt (out _ verwirft es); dazu Guard-Schwellen 0.1 vs. 0.5. Genau die "mehrere Ebenen verbundener Code-Stellen"-Klasse. DESHALB: QUELLE ERSETZT statt Blend-Layer gestapelt — der Collector bezieht Basis+Volumen aus der Exit-Naht-Map = exakt die Inputs, die die abfahrende Edge in Pass 3 konsumiert (m_EndBasisStart/m_EndVol01Start/m_Volume01-Fallback), Schluessel round(Anker*4), Miss -> alter ComputeExitDrawnWidth (nie schlechter als heute). Joiner-goreWidthEnd aus DERSELBEN Quelle. EINE Ader-Formel (AderWidthRaw) fuer Edge-Pass-3, ComputeExitDrawnWidth und Map-Zweig. Kein neues Struct-Feld, keine Job-Signatur (Map lebt wie nodeAgg lokal im Job). ALT-LAYER-INVENTAR (alle geprueft, keiner im Weg): Kiss-Taille nimmt Collectors aus, Exit-Mund-Rampe ist Alpha-only, V441.53-Bilanz/ExitShare/CAP_JOIN/Kehle/Morph lesen die neue Quelle automatisch konsistent, toter V441.84-Blend bereits entfernt, Schluckfaecher entfernt, SmoothValue-No-op dokumentiert. GLEICHE KLASSE, BEWUSST NICHT angefasst: Einlauf-Mund (ComputeMouthDrawnScale — eigene Konsumenten-Kette PeelW*=s, eigene Runde falls das Bild es zeigt) und Faecher-Slot-Parkettierung (offsetEnd aus connWidthPre vs. Bilanz-Endbreiten). NEUE KENNZAHLEN: ExitMap=hit/gesamt (Treffer-Quote der Edge-Referenz) + ExitStufe=avg/max cm (die real geschlossene Divergenz — avg~0 erwartet, Ausreisser = die Fallback-Faelle). PRUEFEN: SS2-Exit-Stufe, ExitMap-Quote (~100% erwartet), ExitStufe-Werte, nichts an Split/Merge verschlechtert (V441.86/87 unveraendert aktiv). // Vorher V441.87: BEIDSEITIGER AUDIT (Zessons: "beide Seiten gruendlich pruefen, kritisch, nicht elegant-tot") — drei Ergebnisse: (1) BEFUND A: der V441.84-Exit-Naht-Blend war TOTER CODE (weldE ist fuer Connectors strukturell immer false — seamBasis 0/0 an allen drei Connector-TryAddBand-Stellen + TryGetWeld-count>=1.5 nur an Edge<->Edge-Stoessen; die SS2-Exit-Stufe wurde NIE angefasst, meine V441.84-Meldung war falsch). Ersatzlos entfernt; echter Fix = Bauzeit-Referenz auf die Edge-Endbreite, VORHER Anker-Bitgleichheit Connector-d<->Edge-Trim belegen (eigene Runde, sonst dieselbe Tote-Referenz-Klasse). (2) PEEL-MORPH: exakter Spiegel des V441.85-Merge-Morphs fuer den Branch-START (Zessons: "sitzt nicht zentral, biegt nicht zum richtigen Zeitpunkt, Kanten auffuellen ist die Baustelle") — die alten Terme waren EINGEFROREN (parentShiftBase am Mate-t bandkonstant, edgeShiftBase mit Peel-Punkt-Breite), waehrend die echte Kante sich ueber die Peel-Rampe zurueckzieht und kruemmt. Jetzt Projektion auf die echte Trunk-Kurve: Ziel = lokaler Trunk-Punkt + TrunkCenterShift(tTr) + Kanten-Versatz mit der SICH EINZIEHENDEN lokalen Halbbreite (Profil-Formel-Spiegel). Zone: max(goreLen, Querweg*5.33), Deckel len*0.45 + (0.37-PulseMateT)*trunkLen (tTr<=0.37: Trunk-Joins beweisbar 0, TrunkCenterShift beschreibt die Mitte vollstaendig). Band+Boot formelgleich (lerp-Semantik V441.86 von Anfang an); alte Terme nur noch Fallback ohne Mate. Peel-/Merge-Zone beweisbar disjunkt (s+e==len, beide <=0.45len). (3) DECOMP-FUND fuer die Pipeline: Game.Net.EdgeGeometry + Start/EndNodeGeometry tragen die ECHTEN Fahrbahn-Kanten-Kurven (Segment.m_Left/m_Right als Bezier4x3, auch ins Kreuzungsinnere + m_Middle/m_MiddleRadius) — TTE liest EdgeGeometry anderswo laengst, FlowRivers noch gar nicht; kuenftige Positions-/Richtungs-Quelle Stufe 1 der Daten-Hierarchie. Dazu stale Kommentare korrigiert (V441.42 "noch nicht gebaut" -> ist seit V441.43/46 gebaut; Weld-Reichweite dokumentiert). PRUEFEN: Split-Stellen (Branch schmiegt sich an die einziehende Kante), Merge-Stellen (V441.86-Trichter-Fix), SeitVor-Kennzahl. // Vorher V441.86: TRICHTER-ZENTRIERUNG (Zessons-Test V441.85: "der sich auffaechernde Trichter sitzt geographisch nicht ansatzweise korrekt, nicht zentral; das Boot faehrt korrekt ein"): Die V441.76-Skalierung `m_JoinSideW *= delta/joinSlotSum` ist gestrichen — delta enthaelt neben den echten Joiner-Beitraegen die ZENTRALE Mund-Auffaecherung auf die Exit-Ader (ComputeExitDrawnWidth = volle Ader-Breite), und dieser Anteil hat KEINE Seite (dieselbe Wahrheit, die der Ersatz-Slot woertlich dokumentiert). Mit der Skalierung wuchs die komplette Exit-Aufweitung kantentreu zur Joiner-Seite (Faktor 3-10x bei schwachem Einmuender in volle Ader) — der Trichter sass neben der Ader-Mitte, die Vorhalte schob den Collector-Koerper im Mittelteil zur Gegenseite. Jetzt: sideW = echter signierter Beitrag (Phase C), per clamp in der Invariante |sideW|<=max(0,joinW) gehalten (beide Richtungen bewiesen, s. Pass-3-Kommentar). Konsumenten werden automatisch ehrlich: JoinCenterShift (Collector-Mitte, Band+Boot), JoinParentShiftBase und das Morph-Ziel (V441.85 projizierte praezise auf die FALSCHE Mitte). DAZU (2) Boot-Morph-Drift-Fix: lerp statt +=dot*k — die Projektion ERSETZT die t-basierten Shifts wie im Bandkoerper, sonst fuhr das Boot eines Mismatch-Trunks um shift*k neben seinem Band (reine Joiner bit-identisch). NEU: Kennzahl SeitVor=max(0.5*csum|sideW|) in Welt-cm (Slot 78) — MUSS jetzt in der Klasse "halber echter Einmuender-Beitrag" liegen, nicht in Ader-Metern. DOKUMENTIERT/ZURUECKGESTELLT: m_GoreWidthEnd bleibt Exit-Naeherung statt lokaler Collector-Breite am Dock (JoinFill avg 94% = Restfehler klein; die Peel-Seite rechnet ihr Pendant lokal — Vorbild fuer spaeter). PRUEFEN: Trichter zentral auf der Exit-Ader, Collector-Koerper auf seiner Kurve, SeitVor-Wert. // Vorher V441.85: MERGE-MORPH (Zessons: "die Bezier selbst soll Teil des Eintauchens werden — generalisierte Loesung statt Faelle catchen"): Die letzten Meter jedes Joiners werden beim Sampeln per Quer-Projektion auf die ECHTE Collector-Kurve gezogen (Ziel = lokaler Collector-Punkt + dessen JoinCenterShift + Kanten-Versatz; Skalar entlang eigener Normale, formelgleich fuer Band und Boote). KONSOLIDIERT V441.76 (JoinParentShift, bandkonstante Naeherung) + V441.77 (Kanten-Dock-Rampe) — beide bleiben NUR als Fallback ohne aufloesbaren Mate. Folgt erstmals auch gekruemmten Collectors (Tangenten-Verlaengerung des End-Hugs = Kuss am Punkt, kein Mitlaufen). Zone dreifach hergeleitet: max(goreLenJoin, Querweg*MERGE_WIDEN_SLOPE), Deckel len*0.45 + (JoinMateT-0.63)*mateLen (tCol >= 0.63 haelt die V439.1-Invariante: dort beschreibt JoinCenterShift die Collector-Mitte VOLLSTAENDIG, TrunkCenterShift ist per Rueckblende 0). Dazu V441.84: beide Uebergangszonen winkel-hergeleitet statt Meter-geraten (MERGE_WIDEN_SLOPE=5.33=1/tan(10,6Grad), TRUNK_TAPER_LEN-Quelle) + Exit-Naht-Angleich an die geweldete Edge-Breite. // KLEIN-KREUZUNGS-FIX + EXIT-NAHT, WINKEL-HERGELEITET (Zessons-Einwand zu V441.83: "Kreuzungen sind hoechst individuell, keine harten Einheiten" = CLAUDE.md-1b; die 3m/6m waren geraten). Beide Zonen bemessen sich jetzt aus der TATSAECHLICH noetigen Breiten-Aenderung ueber die belegte Weichheits-Steigung MERGE_WIDEN_SLOPE=5.33 (= TRUNK_TAPER_LEN-Herleitung, 1/tan(10,6 Grad)): (1) goreLenJoin = clamp(Aufweitung*0.5*5.33, goreLen, len*0.35) — Eintauch-Blend + Schwenk-Rampe + Boot-Spiegel, formelidentisch in beiden Jobs; grosse Stufe -> lange Zone, Mini-Kreuzung -> kompakte Zone, IMMER derselbe Winkel. (2) weldBlendLen = clamp(|geweldete Edge-Breite - Profil-Endbreite|*0.5*5.33, 0, len*0.3) — Stufe 0 = Zone 0 (exakt ehrlich). WICHTIG dokumentiert: weldS-Start-Blend waere ein BUG (Einlauf-Ader teilt sich auf Trunk+Branches; Exit gehoert dem Collector allein). Hintergrund V441.82/83: Merge-Kette greift ueberall (Dock=alle, NoCol=0, JoinFill avg 94%), die kleine Kreuzung scheiterte an kollabierten relativen Fenstern (~1,5m bei 0,9m Bandbreite). PRUEFEN: kleine Kreuzung Einmuender-Winkel, Exit-Stufe weg, grosse Kreuzung unveraendert gut. //

    // V442.1 (RUECKBAU Phase 1): Der LOFT_JUNCTIONS-Master-Schalter (V442.0-Testwerkzeug fuer den
    // A/B-Vergleich Loft vs. V441.104) ist nach dem Ingame-Beweis der Testrunde 1 mitsamt dem
    // abgeklemmten Sankey-Treiber entfernt — der Mouth-Loft ist der EINZIGE Kreuzungs-Layer.

    // V429.2 (Hygiene, Pruefer-Fund #5): DIE Formel fuer die bildschirm-konstante Zoom-Skala —
    // vorher drei handsynchrone Kopien (Ribbon-Init, Puls-Init, DrawRiver); Drift-Verbot.
    // V441.26: Vanillas TrafficVolume-Saettigung EINMALIG auslesen und in unsere Skala umrechnen
    // (Herleitung s. Feld-Kommentar m_VanillaVolumeNorm). Prefabs sind nach dem Laden stabil,
    // also genuegt ein Lauf; solange die Query leer ist (fruehe Frames), wird es spaeter erneut
    // versucht. PLAUSIBILITAETS-NETZ: die Umrechnung enthaelt eine Spurzahl-Annahme und haengt an
    // einer Vanilla-Asset-Zahl, die ein Patch aendern koennte — liegt das Ergebnis ausserhalb
    // eines weiten, aber endlichen Fensters, faellt die Skala ehrlich auf die eigene Konstante
    // zurueck, statt ein absurdes Bild zu zeichnen. Beide Werte werden geloggt, damit ein
    // Abgleich moeglich ist statt Vertrauen noetig.
    // V441.26: EINE Quelle fuer den Anker — Vanilla-Ableitung, wenn brauchbar, sonst die
    // eigene Konstante. Als Property, damit Job-Init und Log-Zeile nicht auseinanderlaufen koennen.
    // V441.29 umbenannt (VolumeFloor -> VolumeCapacity): der Wert ist nicht mehr die Untergrenze
    // eines adaptiven Maximums, sondern der Bezugspunkt der Skala selbst.
    private float VolumeCapacity => m_VanillaVolumeNorm > 0f ? m_VanillaVolumeNorm : VOLUME_CAPACITY_FALLBACK;

    // V441.30: Formatierer fuer die Last-je-Spurzahl-Zeile. -1 bedeutet "keine Baender dieser
    // Klasse im Bild" und wird als "-" gezeigt — eine 0,00 waere dort eine Luege (sie laese sich
    // als "diese Strassen sind leer" statt als "es gibt hier keine" missverstehen).
    private static string Sp(int milli) => milli < 0 ? "-" : (milli / 1000f).ToString("F2");
    // V441.70b: Formatierer der Spitz-Zeile. Eigene Funktion statt Sp(), weil die Werte
    // x100 skaliert sind (nicht x1000) und "nicht gesetzt" hier 0 ist (nicht -1). Zwei
    // Helfer mit fast gleichem Zweck, aber verschiedener Skala sind eine Falle — deshalb
    // traegt dieser den Zweck im Namen.
    private static string SpitzFmt(int hundredths) => hundredths <= 0 ? "-" : (hundredths / 100f).ToString("F2");

    private void EnsureVanillaVolumeNorm()
    {
        if (m_VanillaVolumeNorm >= 0f)
            return; // bereits ausgewertet (0 = nicht gefunden, wird nicht erneut versucht)
        if (m_NetStatusQuery.IsEmptyIgnoreFilter)
            return; // Prefabs noch nicht geladen — spaeterer Frame versucht es erneut
        m_VanillaVolumeNorm = 0f;
        NativeArray<InfoviewNetStatusData> stats = m_NetStatusQuery.ToComponentDataArray<InfoviewNetStatusData>(Allocator.Temp);
        for (int i = 0; i < stats.Length; i++)
        {
            if (stats[i].m_Type != NetStatusType.TrafficVolume)
                continue;
            float vMax = stats[i].m_Range.max;
            if (vMax > 1e-3f && math.isfinite(vMax))
            {
                // V441.29d [AUDIT-FUND F-B1 — PRAEMISSE KORRIGIERT, Wert bewusst unveraendert]:
                // Die alte Begruendung ("n = 2 = haeufigste Richtung") stand auf der Annahme,
                // Vanilla normiere PRO FAHRTRICHTUNG. Das ist am Decomp WIDERLEGT
                // (TrafficFlowSystem.cs:155): der Gewichtsvektor ist
                //   select(0, 1, bool2(any(EdgeDelta == 0), any(EdgeDelta == 1)))
                // — also KEINE Richtungs-, sondern eine ENDEN-Aufteilung. Eine Voll-Span-Lane hat
                // Delta (0,1) bzw. (1,0) und erfuellt BEIDE Bedingungen, zaehlt also in BEIDE
                // Kanaele, egal welche Fahrtrichtung. m_TrafficFlowDistance0/1 sind damit die
                // Summen ueber ALLE end-beruehrenden Lanes BEIDER Richtungen (es sind die zwei
                // Farbstuetzstellen fuer den Verlauf ENTLANG der Edge, nicht zwei Richtungen).
                // KORRIGIERTE KETTE (selbst nachgerechnet): dist_sat = max^2 * 3/16 gilt fuer die
                // GESAMT-Summe; pro Lane also max^2*3/(16N) mit N = Kfz-Lanes BEIDER Richtungen;
                // mal 8/3 (TIME_BUCKET_FACTOR) => loadPerLane_sat = max^2 / (2N).
                //   N=2 (1+1-Strasse)  -> max^2/4  = 100 bei max=20   <- das ist der Wert unten
                //   N=4 (2+2-Strasse)  -> max^2/8  = 50
                //   N=6 (3+3-Strasse)  -> max^2/12 = 33
                // Der Faktor 0.25 ist also numerisch UNVERAENDERT richtig — aber er kalibriert auf
                // die 1+1-Wohnstrasse, nicht auf "2 Spuren je Richtung" wie behauptet.
                // WARUM NICHT JETZT GEDREHT: Vanillas Schwelle ist eine ABSOLUTE Mengen-Schwelle
                // (Summe ueber alle Lanes mit sqrt), sie laesst sich gar nicht spurzahl-neutral in
                // eine Kapazitaet JE SPUR uebersetzen — welche Strassengroesse man als Bezug
                // waehlt, ist eine Kalibrier-Entscheidung, keine Herleitung. Und die Skala ist
                // seit V441.29 brandneu: vor dem ersten Ingame-Lauf waere jedes Drehen Raten.
                // ENTSCHEIDUNGSREGEL (V441.41 [#3] KORRIGIERT — die alte Fassung war an zwei
                // Stellen unbrauchbar, beide am Log der Runde V441.40 aufgefallen):
                //
                // ALT stand hier: "`Last mittel` bei ~0,3-0,6 = Anker sitzt; bei <=0,15 ist der
                // Anker zu hoch -> auf 0.125 umstellen."
                //
                // FEHLER 1 — FALSCHE KENNZAHL. `Last mittel` ist ein arithmetisches Mittel ueber
                // loadRel, und loadRel ist nach oben UNBESCHRAENKT (gemessen: mittel 1,15 bei
                // max 13,8; der Summen-Deckel greift erst bei 1000). Bei so schiefer Verteilung
                // sagt das Mittel mehr ueber die Ausreisser als ueber die Stadt — genau die
                // CLAUDE.md-Regel "bei schiefen Verteilungen zusaetzlich Median/Histogramm".
                // Die richtige Kennzahl liegt bereits vor: `Rampe%(c0..c8)`. Gemessen wurde
                // 13/10/9/11/9/9/14/6/15 — der Median sitzt in Fach 4-5 von 9, also volume01 ~0,5
                // = exakt Rampenmitte, und nur 5,5% (Anschlag=108/1981) stehen im Vollanschlag.
                // Die Skala TRAEGT also, obwohl `Last mittel=1,15` nach "zu empfindlich" aussah.
                // NEUE REGEL: Beurteilt wird am HISTOGRAMM. Haeufen sich >40% in c0-c1 oder in
                // c7-c8, ist der Anker verschoben; ist die Verteilung breit, sitzt er.
                //
                // FEHLER 2 — DIE REGEL DECKTE NUR EINE RICHTUNG AB. Sie nannte den Fall "Anker zu
                // hoch" (N von 2 auf 4). Der gemessene Fall ist der umgekehrte, und der ist mit
                // dieser Herleitung GAR NICHT behebbar: eine hoehere Kapazitaet verlangt ein
                // KLEINERES N, und N=2 (1+1-Strasse) ist bereits das Minimum einer real
                // existierenden Strasse. Wer den Anker weiter anheben will, verlaesst damit
                // zwingend die Vanilla-Herleitung und trifft eine freie Kalibrier-Entscheidung —
                // das gehoert dann als solche markiert, nicht als "abgeleitet" getarnt.
                //
                // OFFEN und VOR jeder Anker-Aenderung zu klaeren: die Last steigt systematisch mit
                // der Spurzahl (gemessen 1,11/1,43/2,05/2,25 fuer 1/2/3/4+ Spuren). Ob das ein
                // Normierungs-Artefakt oder schlicht die Realitaet ist (Hauptstrassen sind auch
                // pro Spur voller), entscheidet die seit V441.41 mitgeloggte Grundgesamtheit je
                // Klasse. Solange das offen ist, waere ein Drehen am Anker eine Kalibrierung auf
                // einen moeglicherweise verzerrten Mittelwert.
                // V441.35 (VERSTECKTE KOPPLUNG AUFGELOEST): Hier stand die fertige Zahl 0.25f.
                // In ihr steckt aber TIME_BUCKET_FACTOR mit drin — die Kette ist
                //   dist_sat = max^2 * 3/16   (Vanillas sqrt-Schwelle, NetColorSystem.cs:456)
                //   loadPerLane_sat = dist_sat * TIME_BUCKET_FACTOR / N
                //   = max^2 * (3/16) * (8/3) / 2 = max^2 * 0.25
                // Wer also TIME_BUCKET_FACTOR aendert, verschiebt die Skala — und die Kapazitaet
                // bliebe stumm auf ihrem alten Wert stehen. Der Konstanten-Kommentar warnt zwar
                // ("WER F AENDERT, MUSS DIE KAPAZITAET MITZIEHEN"), aber eine Warnung ist kein
                // Mechanismus: sie greift nur, wenn jemand sie liest. Genau diese Sorte
                // Hand-Kopplung hat in diesem Feature schon zweimal zugeschlagen (V435.9, V441.3).
                // Jetzt steht die Herleitung als Rechnung da und zieht automatisch mit. Der Wert
                // ist bitgleich zu vorher: (3/16)*(8/3)/2 = 24/96 = 0.25 exakt (und weil 3/16 und
                // 8/3 als Bruch stehen, kuerzt sich der Faktor 3 vor der Gleitkomma-Division weg).
                // Die N=2-Annahme bleibt die einzige Kalibrier-Entscheidung — sie ist oben
                // ausfuehrlich begruendet und steht jetzt sichtbar als eigener Term da.
                const float vanillaSqrtFactor = 3f / 16f;   // Kehrwert von NetColorSystems 16/3
                const float assumedTotalLanes = 2f;         // 1+1-Strasse, s. Herleitung oben
                float derived = vMax * vMax * vanillaSqrtFactor * TIME_BUCKET_FACTOR / assumedTotalLanes;
                m_VanillaVolumeNorm = (derived >= VOLUME_VANILLA_MIN && derived <= VOLUME_VANILLA_MAX)
                    ? derived
                    : 0f;
                Mod.LogDebug($"[FlowRivers] Vanilla TrafficVolume-Range max={vMax:F2} -> abgeleitete Norm={derived:F0}{(m_VanillaVolumeNorm > 0f ? " (uebernommen)" : $" (VERWORFEN, ausserhalb [{VOLUME_VANILLA_MIN}, {VOLUME_VANILLA_MAX}] — Fallback {VOLUME_CAPACITY_FALLBACK})")}"); // V442.41: ein interpolierter String (Handler-Overload, kein Bau bei Debug AUS)
                break; // V441.29d (F-D1): NUR nach einer verwertbaren Auswertung abbrechen.
            }
            // V441.29d [AUDIT-FUND F-D1]: Das break stand frueher HIER, also auch fuer einen
            // TrafficVolume-Eintrag mit unbrauchbarem m_Range.max (0, negativ, NaN). Ein einziger
            // kaputter Erst-Eintrag (Mod-Override, geaendertes Asset) haette die Suche beendet und
            // die Skala dauerhaft auf den Fallback gelatcht — obwohl ein zweiter, gueltiger
            // Eintrag dahinter liegen kann. Jetzt weitersuchen statt aufgeben.
        }
        stats.Dispose();
    }

    private static float ComputeZoomScale(float viewDistance) // V442.7: zurueck auf private — der externe Nutzer (FlowTraceDrawSystem, V441.14) ist zurueckgebaut
    {
        return math.clamp(viewDistance / ZOOM_REF_HEIGHT, ZOOM_SCALE_MIN, ZOOM_SCALE_MAX);
    }

    // V441.15 (Ingame-Test-Fund A, Zessons-Screenshots): sRGB -> Linear fuer MESH-Vertex-Farben.
    // Die Engine rendert linear; Vanillas OverlayRenderSystem konvertiert deshalb JEDE Eingangs-
    // farbe mit .linear (Decomp OverlayRenderSystem.cs:152/:169-170/:279-280 — das ist die N9-
    // Wurzel). Unsere Mesh-Vertex-Color32 gingen dagegen ROH raus -> die GPU las sRGB-Werte als
    // Linear = alles heller/ausgewaschen (Gelb -> cremeweiss = "beige Masse", Rot -> Pink; das
    // Panel zeigte dieselben Nominalwerte korrekt = A/B-Beweis im Screenshot). Exakte IEC-61966-
    // Formel (identisch zu Mathf.GammaToLinearSpace, hier Burst-rein via math.pow); NUR RGB —
    // Alpha ist nie sRGB-kodiert. Die INSTANZ-Farben bleiben sRGB (Overlay-Notnagel/GreenWave
    // konsumieren sie weiter roh, die API linearisiert dort selbst — keine Doppel-Konvertierung).
    private static float SrgbToLinear(float c)
    {
        return c <= 0.04045f ? c / 12.92f : math.pow((c + 0.055f) / 1.055f, 2.4f);
    }

    // V437.0: Gesamt-Drehwinkel eines Connector-Bogens (rad) — EINE Formel-Quelle fuer
    // RibbonBuildJob (Mindestsegmente + Schael-Zonen-Skalierung), PulseBuildJob (Formel-
    // Spiegel der Schael-Zone) und den Budget-Vorpass (ehrliche Einpreisung). Zwei-Haelften-
    // Messung (Start->Mitte->Ende) statt nur Start->Ende, damit S-Kurven (Joiner mit End-Hug:
    // erst rechts, dann links) nicht als "fast gerade" durchrutschen. Tangenten per zentraler
    // Differenz (MathUtils.Position — dieselbe API wie die Sampling-Schleifen, kein Decomp-
    // Neuland); degenerierte Haelften (Null-Tangente) zaehlen 0 = ehrlicher Geradeaus-Fallback.
    private static float ConnectorTurnAngle(in Bezier4x3 curve)
    {
        float2 tanS = math.normalizesafe((curve.b - curve.a).xz, float2.zero);
        float2 tanE = math.normalizesafe((curve.d - curve.c).xz, float2.zero);
        float2 tanM = math.normalizesafe(
            (MathUtils.Position(curve, 0.55f) - MathUtils.Position(curve, 0.45f)).xz, float2.zero);
        float turn = 0f;
        if (math.lengthsq(tanS) > 0.5f && math.lengthsq(tanM) > 0.5f)
            turn += math.acos(math.clamp(math.dot(tanS, tanM), -1f, 1f));
        if (math.lengthsq(tanM) > 0.5f && math.lengthsq(tanE) > 0.5f)
            turn += math.acos(math.clamp(math.dot(tanM, tanE), -1f, 1f));
        return turn;
    }

    // V441.20 (EINE Formel-Quelle, H6-Disziplin): Kruemmungs-Mindestsegmente EINES Bandes,
    // inklusive des distanz-abhaengigen Pixel-Deckels (s. RIBBON_SEG_MIN_LEN_PER_DIST).
    // Vorpass (Budget-Schaetzung) und Emission MUESSEN denselben Wert sehen — sonst preist
    // der Vorpass Boeden ein, die die Emission gar nicht erzeugt (oder umgekehrt), und der
    // Budget-Stretch loest gegen die falsche Zahl auf (V437.0-Einpreisungs-Disziplin).
    // hardMin = strukturelle Untergrenze: 6 fuer Connectors (V431.0c — "auch ein 5m-Gore-
    // Branch soll rund abfliessen"), 2 fuer Edges; der Pixel-Deckel unterschreitet sie NIE.
    // minSegLen <= 0 (Nahzoom) => gar kein Deckel, Ergebnis bit-identisch zu V441.19.
    private static int CurvatureFloorSegs(float turn, float len, float minSegLen, int hardMin)
    {
        int byAngle = (int)math.ceil(turn / CONNECTOR_SEG_MAX_ANGLE);
        if (minSegLen > 0.01f)
            byAngle = math.min(byAngle, (int)(len / minSegLen));
        return math.max(hardMin, byAngle);
    }

    // V442.1 (Testrunde-1-Befunde B1/B2): DIE eine Formel-Quelle der Loft-Kanten (Renderzeit).
    // RibbonBuildJob (Bandkoerper) und PulseBuildJob (Boote) MUESSEN dieselben Kanten sehen,
    // sonst fahren die Boote neben ihrem Band (V435.9-Duplikat-Drift; Testrunde 1 zeigte genau
    // das: die Bauzeit-Mittellinie liegt auf WELT-Slot-Offsets, das Mesh auf GEZEICHNETEN —
    // im Nahzoom mehrere Meter Querversatz). Slot-Punkte entstehen IMMER aus der LIVE-Mund-
    // breite (DRAW_WIDTH-Klemme auf der MUNDBREITE, nie auf dem Einzelband — die Partitions-
    // Buendigkeit gilt bei jedem Zoom, Architektur-Doc §2.2/§2.3).
    // ============ V442.8: DEGENERATIONS-FANG fuer Loft-Geometrie (Zessons Testrunde 4, [2] ============
    // "Trunks schlagen unfoermige Bewegungen" — Move-It-/Freibau-Geometrien): NetUtils.FitCurve
    // klemmt seine Handles IMMER vorwaerts entlang der Tangenten (Decomp NetUtils.cs:107,
    // clamp auf >= 1% der Sehne). Liegt der Ziel-Anker bezogen auf die Fahrtrichtung RUECKWAERTS
    // (ineinandergeschobene Anknuepfpunkte — Move It kann Segment-Raender beliebig ueberlappen),
    // MUSS die Kurve erst vorwaerts und dann zurueck: die S-Schleife/der Zickzack aus den
    // Screenshots. Der Fang erkennt genau diese Klasse und faellt auf die EHRLICHE GERADE
    // zwischen den Ankern zurueck (sichtbar, nie versteckt — bei ueberlappenden Stoessen ist
    // die Gerade winzig kurz und verschwindet unter den Edge-Baendern).
    // HAARNADEL-SCHUTZ (die legitime Gegen-Klasse): bei GEGENLAEUFIGEN Fahrt-Tangenten
    // (dot <= 0.2 — Kehren, Spitzwinkel-Abbieger) ist die Quer-/Rueckwaerts-Sehne NORMAL und
    // FitCurves eigener 1.207-Zweig (Decomp :115) baut den korrekten Bogen — kein Eingriff.
    // EINE ENTSCHEIDUNG PRO BAND: alle drei Konsumenten (Bauzeit-Mittellinie in EmitLoftBands,
    // beide Renderzeit-Kanten hier) werten die Instanz-ANKER/-TANGENTEN aus — bitgleiche
    // Eingaben, deterministisch dieselbe Wahl (sonst fuehren Band und Boot verschiedene Bahnen,
    // V435.9-Drift-Klasse; oder eine Kante boegt waehrend die andere geradeaus laeuft).
    internal static bool LoftChordDegenerate(float3 srcAnchor, float3 dstAnchor, float3 srcTan, float3 dstTan)
    {
        float2 chord = (dstAnchor - srcAnchor).xz;
        float len = math.length(chord);
        if (len < 0.5f)
            return true; // Mini-Stoss: ein Bogen ueber < 0.5m ist bedeutungslos, Gerade genuegt
        if (math.dot(srcTan.xz, dstTan.xz) <= 0.2f)
            return false; // Haarnadel-/Spitzwinkel-Klasse: FitCurve-1.207-Zweig ist zustaendig
        float2 cd = chord / len;
        // Deutlich rueckwaerts zu EINER Fahrt-Tangente = Anker-Ordnung verletzt. -0.2 statt 0:
        // eine QUER-Sehne (lateral versetzte Muender bei parallelen Tangenten) ist der legitime
        // S-Schwenk einer Fahrbahn-Verschiebung und bleibt beim Bogen.
        return math.dot(cd, srcTan.xz) < -0.2f || math.dot(cd, dstTan.xz) < -0.2f;
    }

    // V442.8: die Geraden-Bezier zwischen zwei Ankern (Handles auf Drittelpunkten — exakt die
    // Gerade, gleichmaessig parametrisiert). Gemeinsame Fallback-Form aller Loft-Konsumenten.
    internal static Bezier4x3 LoftLine(float3 a, float3 d)
    {
        return new Bezier4x3(a, math.lerp(a, d, 1f / 3f), math.lerp(a, d, 2f / 3f), d);
    }

    // V442.7 (Zessons [7]): der ghostScale-Parameter (V442.1 B2-Fix) entfiel mit dem
    // Vergleich-Rueckbau — beide Aufrufer (Band + Boot) sind Live.
    // Rueckgabe false = NaN in den Kontrollpunkten. Die Wache ist PFLICHT: die Kanten
    // entstehen zur RENDERZEIT (die TryAddBand-Ruestung sah nur die Bauzeit-Mittellinie);
    // ein einziges NaN-Band wuerde ueber die Bounds-Probe das GESAMTE Mesh verwerfen
    // (V441.13-Netz).
    private static bool BuildLoftEdges(in FlowRiverInstance band, float zoomScale,
        out Bezier4x3 edgeL, out Bezier4x3 edgeR)
    {
        float mouthS = math.clamp(band.m_LoftSrcWidth * zoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
        float mouthE = math.clamp(band.m_LoftDstWidth * zoomScale, DRAW_WIDTH_MIN, DRAW_WIDTH_MAX);
        // right = (tan.z, 0, -tan.x) zeigt nach rechts in Fahrtrichtung (RightNormalXZ-Konvention);
        // f=0 links ... f=1 rechts.
        float3 rS = math.normalizesafe(new float3(band.m_LoftSrcTan.z, 0f, -band.m_LoftSrcTan.x), new float3(1f, 0f, 0f));
        float3 rE = math.normalizesafe(new float3(band.m_LoftDstTan.z, 0f, -band.m_LoftDstTan.x), new float3(1f, 0f, 0f));
        float3 aL = band.m_LoftSrcAnchor + rS * ((band.m_LoftSrcSlot.x - 0.5f) * mouthS);
        float3 aR = band.m_LoftSrcAnchor + rS * ((band.m_LoftSrcSlot.y - 0.5f) * mouthS);
        float3 bL = band.m_LoftDstAnchor + rE * ((band.m_LoftDstSlot.x - 0.5f) * mouthE);
        float3 bR = band.m_LoftDstAnchor + rE * ((band.m_LoftDstSlot.y - 0.5f) * mouthE);
        // Beide Kanten mit den GEMEINSAMEN Arm-Tangenten -> benachbarte Slots desselben Munds
        // starten am selben Punkt mit derselben Richtung (C1-buendig) und trennen sich
        // tangential (Landzunge oeffnet mit Winkel 0 — das "aus einem Guss"-Bild).
        // V442.8: Degenerations-Fang auf den INSTANZ-Ankern (nicht den Slot-Punkten!) — exakt
        // dieselbe Entscheidung wie die Bauzeit-Mittellinie in EmitLoftBands; beide Kanten
        // kippen GEMEINSAM (sonst einseitig bauchiges Band).
        if (LoftChordDegenerate(band.m_LoftSrcAnchor, band.m_LoftDstAnchor, band.m_LoftSrcTan, band.m_LoftDstTan))
        {
            edgeL = LoftLine(aL, bL);
            edgeR = LoftLine(aR, bR);
        }
        else
        {
            edgeL = NetUtils.FitCurve(aL, band.m_LoftSrcTan, band.m_LoftDstTan, bL);
            edgeR = NetUtils.FitCurve(aR, band.m_LoftSrcTan, band.m_LoftDstTan, bR);
        }
        float nanProbe = math.csum(edgeL.a + edgeL.b + edgeL.c + edgeL.d
            + edgeR.a + edgeR.b + edgeR.c + edgeR.d);
        return math.isfinite(nanProbe);
    }

    // ============ V442.13 (RUECKBAU PHASE 2B): SANKEY-FORMELQUELLEN ENTFERNT ============
    // GoreZoneLength, PeelRampT, ProfileSample/SampleProfile, DrawProfileWidth,
    // SectionEdges/ComputeSectionEdges, ParentSlotEdges, ColWidthAtDock, FanSideAndTurn,
    // ParentEdgeHalf, ParentShiftBase, JoinParentShiftBase: ALLE Konsumenten sassen in den
    // V442.13-geschnittenen Sankey-Zweigen von EmitRibbon/EmitPulses/Pass 3. Kartierung
    // [SICHER]: seit dem V442.1-Treiber-Rueckbau bleiben m_Peel*/m_Join*/Mate-Felder auf
    // ihren TryAddBand-Defaults, jedes Gate war konstant false. Beweis: Umkehr-Grep +
    // Vollbuild (Compiler-Beweis). Die Loft-Aera braucht keine dieser Groessen —
    // Buendigkeit ist eine Eigenschaft der Mund-Partition (BuildLoftEdges), keiner Naht-Mechanik.
    // V440.1 (Perf-Run, doppelt akzeptiert): EXAKTE analytische Bezier-Ableitung statt zweier
    // zusaetzlicher Position()-Evals (Zentraldifferenz) fuer die Quer-Normale — B'(t) =
    // 3(1-t)^2(b-a) + 6(1-t)t(c-b) + 3t^2(d-c). Kontrollpunkt-Konvention am EIGENEN Bestand
    // bewiesen [SICHER]: ConnectorTurnAngle liest (b-a)/(d-c) als Endtangenten, der Hermite-
    // Bau setzt Handles als a+tan*lever — beides seit V427 ingame-korrekt = Bernstein-Form.
    // KEIN MathUtils.Tangent-API (die im RibbonBuildJob-Kopf dokumentierte API-Sorge bleibt
    // adressiert); nur die RICHTUNG zaehlt (normalizesafe beim Aufrufer). EINE Quelle fuer
    // EmitRibbon (Rebuild, -2 Evals/Querschnitt) und EmitPill (JEDEN Frame, -2/3 Bezier-Last).
    private static float3 CurveDerivative(in Bezier4x3 curve, float t)
    {
        float omt = 1f - t;
        return 3f * omt * omt * (curve.b - curve.a)
             + 6f * omt * t * (curve.c - curve.b)
             + 3f * t * t * (curve.d - curve.c);
    }

    // V441.3 (Perf-Gesamtreview, 4-Kern-Zielhardware): 32 -> 128 (~2s bei 60fps) — die
    // LaneFlow-Quelldaten sind EMA-geglaettet ueber SPIELMINUTEN (Panel-Text: "kein Echtzeit-
    // Schnappschuss"; TrafficFlowSystem updated jede Edge 32x/Spieltag), eine 0.5s-Re-
    // Aggregation der ganzen Agg->Ribbon-Kette + 240k-Vert-Upload war 4x uebertaktet ohne
    // sichtbaren Daten-Gewinn. Netz-/Kamera-/Zoom-/Force-Trigger bleiben SOFORT (Bauen und
    // Schwenken fuehlen sich identisch an); nur die reine Farb-/Datennachfuehrung im
    // Stillstand kommt jetzt alle ~2s statt ~0.5s — unterhalb der EMA-Aenderungsrate.
    private const int AGG_INTERVAL = 128;      // Render-Frames zwischen Timer-Re-Aggregationen (N12: kein GetUpdateInterval!)
    // V441.5 (Menue-Audit, BEWUSSTER ENTSCHEID): "Nur Problemstellen" ist in ALLEN Farbmodi
    // TEMPO-basiert (speedValue <= Schwelle) — auch im Laerm-/Durchgangs-Modus. Eine modus-
    // spezifische Problem-Definition (laut/durchfahren) waere intuitiver, ist aber im Sankey-
    // Filter-Gefuege drift-riskant: IsBandFilteredOut wird vom Topologie-Treiber mit identischen
    // Inputs VOR dem Aufbau gefragt, und Pollution/Durchgang existieren pro Connector nicht
    // (nodeMean-Bruecke) — die Filter-Entscheidung waere dort nicht reproduzierbar. Semantik:
    // "Problem" = Verkehrsfluss-Problem, unabhaengig von der gewaehlten Einfaerbung.
    private const float PROBLEM_THRESHOLD = 0.40f; // V427.2 (D-6): konservativer — Ampel-Wartezeit zaehlt in den Speed-Schnitt, gesunde signalisierte Edges liegen bei 0.4-0.6
    // V442.32 (Zessons-Idee, GRUENE WELLE ALS EIGENSTAENDIGE WELLENLINIE — Konzept:
    // workspace/2026-08-19/V442_32_GreenWave_Wellenlinie_Konzept.md): Die GW-Hervorhebung ist
    // KEINE Band-Eigenschaft mehr (V427.4..V442.19: Gold-Outline -> Gold-Ader + Gold-Wellen ueber
    // 85% der Bandbreite -> "ueberlagert die Modusfarbe, kantig, Fugen"), sondern eine eigene
    // Geometrie: EINE wellig animierte gruene Linie in der STRASSENMITTE (EdgeGeometry-Mittellinie
    // = zwischen den beiden Trunks, endet an der Node-GRENZE) und ueber die KREUZUNGSMITTE
    // (Stern-Emission seit V442.34: je Korridor-Arm EINE Kurve Arm-Ende -> Node.m_Position, C1 fuer
    // symmetrische Paare; V443.47 (N6) nachgezogen — vorher "zwei Hermite-Haelften") in die
    // Folgestrasse. Baender auf Korridoren
    // werden in JEDER Hinsicht wie normale Baender gezeichnet. Segmente: GwSegment (Bauzeit,
    // RiverIterator), Phasen-Anker kettenkontinuierlich (Traversal am Ende des Agg-Jobs),
    // Rendering im Puls-Mesh (EmitGreenWaveLine, jeden Frame), Overlay-DrawCurve als Fallback.
    // Farbe = TTE-Gruen (#22C55E) mit hellem Kern — die Optik des Kachel-Icons; unabhaengig vom
    // Farbmodus, und weil die Linie ZWISCHEN den Trunks liegt, kollidiert sie nicht mit dem
    // "fliesst"-Gruen der Baender.
    private static readonly Color GW_LINE_CORE = new Color(0.78f, 1.00f, 0.86f, 1f); // heller Kern (RAW-sRGB, N9)
    private static readonly Color GW_LINE_EDGE = new Color(0.13f, 0.77f, 0.37f, 1f); // TTE-Gruen #22C55E
    // V442.36 (Testrunde 16, Zessons: "aus der Entfernung nicht so gut zu erkennen / wird duenn beim Rauszoomen"):
    // Die Breite ist bildschirmkonstant gedacht (hw = HALF_W * Zoom-Skala, Zoom-Skala = Fokus/900 m), also
    // in PIXELN konstant — nur war die Konstante zu klein: mit der Herleitung an GW_STEP_PER_DIST (1,07e-3 m
    // je Pixel und Meter Kameradistanz) sind 2*0,70 m je Zoom-Einheit = 1,45 px Gesamtbreite, Kern (45 %)
    // 0,65 px — sub-pixel, flimmert weg. Nah (<= 540 m) hielt die 0,6-Klemme sie bei 0,84 m => bei 300 m
    // 2,6 px: deshalb "nah vollkommen vertretbar, fern duenn". Neu: HALF_W 1,45 => ~3,0 px Gesamtbreite
    // (Kern ~1,4 px) auf der ganzen Strecke; Nah-Klemme 0,30 haelt den Nah-Look (0,435 m bei <= 270 m, vorher
    // 0,42 m); FERN-DECKEL in METERN = DRAW_WIDTH_MAX/2 (berechnet, s. unten) — ab ~5 km bleibt die Linie
    // 16 m breit wie der Trunk-Deckel und wird wie die Trunks langsam duenner (9 km: ~1,7 px, Trunk ebenso).
    // GW_LINE_ZOOM_MAX (4,0) entfiel: eine Zoom-Klemme begrenzt Pixel, ein Meter-Deckel begrenzt Welt —
    // fern ist die WELT-Breite die richtige Groesse (die Linie liegt ueber den Trunks und darf sie nicht
    // ueberwachsen). Pixel-Tabelle: 270 m 2,7 px | 540 m 3,0 | 900 m 3,0 | 1,8 km 3,0 | 2,7 km 3,0 |
    // 4,5 km 3,0 | 5 km Deckel 16 m = 3,1 | 6 km 2,5 | 9 km 1,7.
    private const float GW_LINE_HALF_W = 1.45f;      // Welt-Meter Halbbreite je Zoom-Einheit (~3 px Gesamtbreite, s. Herleitung oben)
    private const float GW_LINE_ZOOM_MIN = 0.30f;    // Nah-Klemme der Zoom-Skala (<= 270 m: 0,435 m Halbbreite = bisheriger Nah-Look); = Untergrenze von m_HotspotZoomScale (clamp 0.30..6.0 im Puls-Schedule) -> hier redundant/defensiv, haelt auch bei Aenderung der Quelle
    private const float GW_LINE_HALF_W_MAX = DRAW_WIDTH_MAX * 0.5f; // Fern-Deckel in Welt-Metern = halber Trunk-Deckel (MECHANISMUS statt Kommentar "wer DRAW_WIDTH_MAX aendert...")
    // V442.34: Colorblind-Palette der Linie — die Baender nutzen dort Okabe-Ito Blau/Himmelblau/Gelb/Orange/
    // Vermillion; TTE-Gruen laege fuer Deuteranope zwischen Gelb und Orange. Weisser Kern + Okabe-Ito
    // "Reddish Purple" #CC79A7 als Rand: in keiner Bandfarbe enthalten, fuer alle drei Sehschwaechen trennbar.
    private static readonly Color GW_LINE_CORE_CB = new Color(0.95f, 0.95f, 1.00f, 1f);
    private static readonly Color GW_LINE_EDGE_CB = new Color(0.80f, 0.47f, 0.65f, 1f);
    private const float GW_LINE_ALPHA = 0.85f;       // Kern-Alpha; Wellenberge etwas heller (s. GW_LINE_PULSE)
    private const float GW_LINE_PULSE = 0.30f;       // Alpha-Modulation mit der Wellenphase (0.70..1.00) — "die Welle rollt"
    private const float GW_WAVE_AMP_FRAC = 0.35f;    // Querauslenkung = Anteil der Strassen-Halbbreite ...
    private const float GW_WAVE_AMP_MIN = 0.6f;      // ... geklemmt: mindestens sichtbar ...
    private const float GW_WAVE_AMP_MAX = 3.0f;      // ... hoechstens 3 m — die Welle bleibt ZWISCHEN den Trunks
    // V442.36 (Zessons Testrunde 16: "Geschwindigkeit etwas verlangsamen, nicht so hektisch"): 14 m/s bei 28 m
    // (Periode 2 s) -> 10 m/s bei 30 m (Periode 3 s). Bedingung aus EmitGreenWaveLine (3): 86400 / (LAMBDA/SPEED)
    // muss ganzzahlig bleiben (kein Phasensprung am Tages-Wrap) — 86400 / 3 = 28800.
    private const float GW_WAVE_LAMBDA = 30f;        // Welt-Meter Wellenlaenge der Querauslenkung
    private const float GW_WAVE_SPEED = 10f;         // Welt-Meter/s Lauftempo der Welle (konstant, korridorweit synchron)
    // V442.34 (Zessons Testrunde 15: "Staebe mit Gelenken" — 8 Stuetzen je 28-m-Periode sind als Polygon
    // sichtbar, und weil die Stuetzstellen in s fest stehen, wirkt die laufende Welle wie ein Gelenk-
    // gestaenge): Raster jetzt DISTANZ-ADAPTIV in Bildschirm-Pixeln — step = d * GW_STEP_PER_DIST mit
    // d = max(Fokus-Distanz, XZ-Abstand Segment->Fokus). Herleitung: bei ~60 Grad FOV / 1080p sind es
    // ~1.07e-3 m Welt je Pixel und Meter Kameradistanz; 2 px je Stuetze => 2.1e-3 m/m. Nah geklemmt auf
    // STEP_MIN (0.75 m = 40 Stuetzen je 30-m-Periode; V442.36, vorher 37 je 28 m), fern auf STEP_MAX (8 m — dort ist die Amplitude
    // ohnehin ausgeblendet, s. GW_WAVE_FADE_*, und 8 m ist der Ribbon-Fernschritt).
    private const float GW_STEP_PER_DIST = 0.0021f;
    private const float GW_LINE_STEP_MIN = 0.75f;
    private const float GW_LINE_STEP_MAX = 8f;
    private const int GW_LINE_SEG_MAX = 160;         // Deckel je Segment (V442.34: 96 -> 160 wegen feinerem Nah-Raster: 160 x 0.75 m = 120 m)
    // V442.34: VERT-BUDGET der Wellenlinie im Puls-Mesh (ausserhalb des Boot-Budgets). Kein Abschneiden
    // (Ribbon-Muster RIBBON_MAX_VERTS): ein Vorpass zaehlt den Bedarf, liegt er darueber, streckt EIN
    // globaler Faktor das Raster aller Segmente — nichts verschwindet, alles wird gleichmaessig groeber.
    // Kennzahl Stretch= in der Stats-Zeile (1 = Budget reichte). T15-Referenz: 93 Segmente = 2,7k Verts
    // bei 3,5-m-Raster; mit Nah-Raster 0,75 m x4,7 => ~13k; 24k = Luft fuer ~5 solcher Korridore nah.
    private const int GW_MESH_MAX_VERTS = 24000;
    private const float GW_ANCHOR_SNAP = 2f;         // 1/Meter: Endpunkt-Quantisierung fuer die Ketten-Verkettung (0.5 m-Raster)
    // V442.33: Toleranz der Ketten-Verkettung in Welt-Metern (Nachbar-Endpunkte innerhalb dieses Radius
    // gelten als EIN Punkt; gesucht wird in den 3x3 Nachbarzellen — bei TOL <= Zellgroesse (1/SNAP)
    // lueckenlos). Muss >= dem AddGwSegment-Verwurf (0.5 m) sein, damit ein verworfenes Stummel-
    // stueck die Kette nicht trennt.
    private const float GW_ANCHOR_TOL = 0.5f;
    // V442.33: Node-Uebergaenge — unter dieser Halbstueck-Laenge (Node-Grenze -> Node-Mitte) liegt die
    // Node-Mitte praktisch auf der Grenze (gerader 2-Arm-Durchlauf: Corner-Offset ~0, Decomp
    // GeometrySystem.CalculateCornerOffset); dann EINE Hermite Arm->Arm statt zweier Halbstuecke
    // (kein verworfenes Stueck, keine Kerbe, kein Ketten-Bruch).
    private const float GW_NODE_HALF_MIN = 1f;
    // V442.33: FERN-LOD der Welligkeit (Renderzeit, Zoom-Skala = Fokus/ZOOM_REF_HEIGHT ungeclampt):
    // ab ZOOM0 (~1080 m — dort enden auch die Boote, STREAK-LOD ~1040 m) blendet die Amplitude aus,
    // bei ZOOM1 (~2160 m) ist sie 0 und das Stuetzstellen-Raster auf das FAR_MUL-fache gestreckt:
    // fern bleibt eine glatte gruene Mittellinie mit einem Bruchteil der Verts (die Welle waere
    // dort ohnehin 1-3 px). Kennzahl: GwVerts in der Stats-Zeile.
    private const float GW_WAVE_FADE_ZOOM0 = 1.2f;
    private const float GW_WAVE_FADE_ZOOM1 = 2.4f;
    // (V442.34: GW_LINE_STEP_FAR_MUL entfiel — die Raster-Streckung fern kommt jetzt aus GW_STEP_PER_DIST.)
    private const float EMPTY_THRESHOLD = 0.08f;   // V427.1: "Leere Strassen ausblenden" — volume01 darunter wird geskippt
    // V427.4: Pollution-Normierung — VERIFIKATION im Decomp (workspace/2026-06-23/_decomp/game_proj/):
    // Game.Net.Pollution.m_Pollution/m_Accumulation (Pollution.cs:9-11) sind reine Akkumulator-Felder;
    // Game.Simulation.NetPollutionSystem.cs:96/154 setzt m_Pollution jeden Zyklus auf default(float2) zurueck
    // und speist m_Accumulation aus NetPollutionData.m_Factors (NetPollutionData.cs:8) — das ist ein
    // PREFAB-ASSET-Wert, keine Code-Konstante. Der einzige Vanilla-LESER (Game.Rendering.NetColorSystem.cs:419-447,
    // Faelle NoisePollutionSource/AirPollutionSource) normiert NICHT gegen einen Fixwert, sondern gegen
    // InfoviewNetStatusData.m_Range (NetStatusInfomodePrefab.cs:14, ebenfalls Prefab-Asset — kein Code-Fixwert
    // im Decomp auffindbar).
    // V441.5 (Menue-Audit, loest das V427.4-TODO "in-game tunen"): Der geratene Fixwert 1f ist
    // ERSETZT durch eine ADAPTIVE Relativ-Norm — EMA-geglaettetes Anzeige-Maximum des vorigen
    // Agg-Laufs (m_PollutionNormState, Muster m_DiagStats). Da die absolute Skala prinzipiell
    // nicht belegbar ist (Prefab-Asset, moddbar!), ist "relativ zur lautesten sichtbaren
    // Strasse" die einzige Aussage, die IMMER stimmt und den Modus strukturell nutzbar macht
    // (Heatmap-Semantik: rot = die Laerm-/Abgas-Brennpunkte DIESER Ansicht). Unkalibriert
    // (State 0, erster Lauf im Modus) -> gruen ("keine Referenz = keine Warnung", Muster
    // Durchgangs-Modus ohne Sample-Daten).
    // V427.7: Ziel-Hotspots (Option C) — Top-N Zellen aus dem VehicleSampleSystem-DestGrid.
    // V442.29 (Audit A1, Testrunde-12-Log `Cluster=24` in JEDER Zeile): MAX_HOTSPOTS war zugleich
    // GRUENDUNGS-Deckel der Cluster-Bildung — nach 24 Clustern (Score-Ordnung: Innenstadt und
    // Assets zuerst) verfielen ALLE Restzellen, periphere Gebiete (Industrie am Kartenrand)
    // gingen strukturell leer aus. Jetzt REINER ZEICHEN-Deckel: die Cluster-Bildung laeuft
    // unbegrenzt (Watershed, O(n)), Signifikanz/Relativ-Filter urteilen ueber ALLE, gezeichnet
    // werden die MAX_HOTSPOTS massereichsten der Bestandenen. Zugleich Bitbreite der Overlap-
    // Maske im PulseJob (uint => <= 32).
    // V442.31 (Testrunde-14-Log: Akzeptiert=25-26 bei Gezeichnet=24 — der 24er-Deckel schnitt in
    // Zessons' Stadt bereits 1-2 SIGNIFIKANTE Gebiete still ab): 24 -> 32 = die harte Grenze der
    // Union-Bitmaske; darunter waehlt der User per Slider (m_HotspotLimit, 1..MAX_HOTSPOTS), und das
    // Kachel-Badge meldet "n+", wenn mehr signifikante Gebiete existieren als gezeichnet werden.
    private const int MAX_HOTSPOTS = 32;
    // V442.31 (Eigen-Runde): die ZWEI Diag-Slots, die PRODUKTIV gelesen werden (Badge-State-Logik im
    // Swap-Block), tragen Namen — ein Produktiv-Read ueber eine nackte Slot-Zahl ist Wartungs-Gift.
    // Alle anderen m_DiagStats-Slots bleiben reine Debug-Log-Zahlen (Nummern, s. Allokations-Kommentar).
    private const int DIAG_HOTSPOT_CELLS = 105;    // belegte DestGrid-Zellen des letzten echten Laufs (0 => Badge "sammelt", >0 ohne Wolken => "keine Haeufung")
    // V442.37 (AGG-SPLIT): Pass-1-Kennzahlen (Allokation 144 — Indizes 120..122 < 144, DOKTRIN 6 geprueft; V442.41: Slot 123 GW_PRODUCED entfernt, war redundant zu m_GwCache.Length)
    private const int DIAG_CAND_TOTAL = 120;       // Kandidaten im Cull VOR dem Cap (CandidateCollectJob)
    private const int DIAG_CAND_USED = 121;        // ... nach dem Cap = parallel verarbeitet
    private const int DIAG_BANDS_PRODUCED = 122;   // Roh-Baender aus Pass 1 VOR den Budgets (Merge) — Ausbeute-Zaehler
    private const int DIAG_HOTSPOT_ACCEPTED = 140; // akzeptierte Cluster VOR dem Zeichen-Deckel (> gezeichnete Wolken => Badge "n+")
    // V442.26 (Pre-Test-Angriff, ZWEI-DECKEL-Klasse): 0.15 -> 0.05. Der Relativ-Filter war die
    // V427.7-Rausch-Wache — seit V442.19 uebernimmt das die SIGNIFIKANZ gegen das Stadtmittel
    // (Dichte-Anomalie), und der 15%-Deckel blieb nur harmlos, solange die Innenstadt aus
    // 10-15 Top-Zellen bestand. Mit dem Voll-Einzug hat sie ihre VOLLE Masse => maxMass
    // springt => jeder Bahnhof unter 15% davon flog raus, OBWOHL er die Signifikanz besteht
    // (Informationsverlust: eine belegte Anomalie verschwindet, weil woanders eine 20x
    // groessere liegt). Jetzt greift der Filter nur noch bei echten Winzlingen, die
    // optisch ohnehin blass sind (weight01 steuert Kern-Groesse/Glut: 5% = dezenter Punkt).
    private const float HOTSPOT_MIN_WEIGHT = 0.05f;   // Cluster unter 5% des Maximums: nicht zeichnen (Winzling)
    // V442.19 (Zessons Testrunde 7 [5] — "soll das ganze Gebiet markiert werden?"): CLUSTER
    // statt Einzelzellen. 64m-Zellen zersplitterten ein Industriegebiet in viele Mini-Spots;
    // jetzt verschmelzen benachbarte Top-Zellen zu EINEM Hotspot, dessen Radius mit der
    // raeumlichen AUSDEHNUNG der Ziele waechst — Punkt-Magnet bleibt Punkt, Gebiet wird Kreisflaeche.
    // V442.26 [T10-1]: Der Kandidaten-SCHNITT (HOTSPOT_TOP_CELLS, zuletzt 48) ist KOMPLETT
    // entfallen — er sortierte nach Roh-EINZELZELL-Masse und war damit der strukturelle
    // "nur Einzel-Assets"-Bias (Beweis + neues Verfahren: AggregateJob, Hotspot-Block).
    // Alle belegten Zellen sind Kandidaten; um die MAX_HOTSPOTS Gruendungs-Plaetze
    // konkurrieren sie mit ihrem 3x3-Kernel-Score (oertliches Aufkommen statt Einzelzelle).
    // V442.27: Semantik = FLOOD-FILL-REICHWEITE um den Seed (Gebietskern) — der BFS nimmt nur
    // zusammenhaengende belegte Zellen bis zu diesem Abstand auf (vorher: Schwerpunkt-Abstand
    // fuer den greedy Beitritt). Zugleich Distanz-Gate des 7x7-Umfeld-Fensters.
    // V442.29 (Audit A2/A3, umbenannt MERGE_DIST -> REACH): WATERSHED statt Ball-Flood-Fill.
    // Der 192m-Ball um den hoechsten Kernel-Score zerlegte jedes Gebiet > 192m in Kern +
    // Rand-SPLITTER (Ball-Verschnitt, keine Dichte-Grenze); die Splitter waren schwach,
    // fielen durch die Signifikanz und ihre Zellen waren fuer die Huelle des Kerns GESPERRT
    // (assigned-Wache) => Gebiete endeten abrupt am Ball. Dazu wanderte der Ball mit dem
    // Score-Rauschen des Seeds (64m-Spruenge der Cluster-Grenzen zwischen Rebuilds).
    // Jetzt: jede Zelle (Score-absteigend) tritt dem STAERKSTEN bereits zugeordneten Nachbarn
    // bei (steilster Anstieg = Einzugsgebiet eines Dichte-Peaks), sofern dessen PEAK innerhalb
    // dieser Reichweite liegt — sonst gruendet sie einen eigenen (Sekundaer-)Peak. Grosse
    // Gebiete werden so in DICHTE-treue Kacheln zerlegt, die sich als Wolken ueberlappen
    // (Union-Rendering im PulseJob, s. HOTSPOT_UNION_INSIDE); die Reichweite bleibt die harte
    // Wache gegen die "Kette durch die Innenstadt" (Zessons Testrunde 10). Zugleich Distanz-
    // Gate des 7x7-Huellen-Fensters um den Kern.
    private const float HOTSPOT_REACH = 192f;         // Welt-Meter Reichweite Zelle -> Peak (3 Zellen)
    // V442.29 (Audit A3): PROMINENZ-ABSORPTION — ein Peak, der sich nur wenig ueber den Sattel
    // zu einem STAERKEREN Nachbar-Peak erhebt (Peak - Sattel < PROMINENCE x Peak; Standard-
    // Watershed-Kriterium), ist Rauschen am Hang des Nachbarn und wird in ihn absorbiert —
    // aber NUR bei Peak-Abstand <= ABSORB_DIST.
    // V442.30 (Testrunde-13-Log `Absorbiert=0` in ALLEN 232 Zeilen bei `Peaks~250`): 96m war ein
    // SKALEN-FEHLER — die V442.29-Praemisse "1.5 Zellen = direkter/diagonaler Nachbar-Peak" war
    // falsch: zwei Peaks koennen im Watershed NIE Nachbarzellen sein (die niedrigere findet die
    // hoehere immer als zugeordneten Nachbarn in Reichweite und tritt bei; AggregateJob,
    // Watershed-Schleife (a)). Der KLEINSTE moegliche Peak-Abstand ist 2 Zellen = 128m orthogonal /
    // 181m diagonal — die Absorption war damit strukturell toter Code, jedes lokale Score-Maximum
    // blieb eigener Cluster (~4,8 Zellen je Peak, gezeichnete Wolken ~4 Kernzellen; Gebiete traten
    // ZERLEGT gegen Assets an — die V442.26-Flaechen-Bias-Klasse durch die Hintertuer).
    // Jetzt = REACH: "Rausch-Peak am Hang" heisst "in Reichweite des staerkeren Peaks" (2-Zellen-
    // Abstaende 128/143/181m und (3,0)=192m); SEKUNDAER-Kacheln grosser Gebiete entstehen per
    // Konstruktion erst JENSEITS von REACH (Watershed-Wache) und bleiben eigenstaendig — dieselbe
    // Zahl trennt beides mechanisch, kein zweiter Wert, der driften kann. Absorption ist per
    // Union-Find transitiv (A<-B<-C bei durchgehend hohem Sattel), ABER die Distanz-Wache gilt
    // gegen den ROOT-Peak (Ketten-Wache im AggregateJob, Schritt (c)): ein Plateau waechst
    // nicht zu EINEM Riesencluster durch, sondern bleibt in Kacheln <= 2 x ABSORB_DIST, die das
    // Union-Rendering im Bild zusammenfuegt. Damit liegen ALLE Zellen eines finalen Clusters per
    // Konstruktion <= REACH + ABSORB_DIST vom Root-Peak — der Huellen-Deckel ist daraus ABGELEITET
    // (s. HOTSPOT_RADIUS_MAX). Testrunde 14 (V442.30-Log, Kalib-Zeile): Absorbiert 27-34/Lauf,
    // Ketten 0 (KettenAbgelehnt 1-6 = Root-Wache greift), Peaks 214 (nur -14%: 84% der Peaks sind
    // isolierte Bebauungs-Maxima > 192 m, Kand 36-42), PROMINENCE 0.35 an keiner Kante (78% der
    // Kandidaten < 0.20, im Fenster 0.30-0.40 nur 7%) => Konstanten bleiben, Beweiszahlen seit
    // V442.31 ausgebaut (Auswertung: workspace/2026-08-19/V442_30_Testrunde14_Auswertung.md).
    private const float HOTSPOT_PROMINENCE = 0.35f;
    private const float HOTSPOT_ABSORB_DIST = HOTSPOT_REACH;
    private const float HOTSPOT_RADIUS_BASE = 48f;    // Welt-Meter Grundradius eines Einzell-Hotspots (V442.29: = Saum um die Bebauung, s. RADIUS_MAX)
    // V442.19-Polish [B] (Zessons' Skalierungs-Pruefstand "zusammengewachsene Riesenstadt"):
    // SIGNIFIKANZ gegen das STADTMITTEL. Ohne sie zeigten die Top-32-Zellen in einer Stadt mit
    // GLEICHVERTEILTEN Zielen nur Rausch-Spitzen — bis zu 24 bedeutungslose Mini-Markierungen
    // an quasi-zufaelligen Orten (der 15%-Filter misst nur relativ zum MAXIMUM und laesst
    // uniformes Rauschen komplett durch). Ein Hotspot ist per Definition eine ANOMALIE: ein
    // Cluster erscheint nur, wenn seine Ziel-DICHTE mindestens diesen Faktor ueber der
    // mittleren Dichte aller belegten Zellen liegt (Masse >= Mittel x Zellzahl x Faktor).
    // Uniforme Stadt => ehrlich KEINE Hotspots; Einschwingphase => leise (kein Start-Feuerwerk).
    // Faktor 3 (Floor 1.5 ab ~11 Zellen, s. AggregateJob) — Testrunde 14 (V442.30-Log): 214 Peaks ->
    // 25-27 signifikante Gebiete = die Aussage-Grenze des Features (nicht Absorption, nicht Deckel);
    // Bild-Verdikt Zessons "richtig gut". Bewusst gewaehlt, nicht aus Vanilla-Daten — bleibt so.
    private const float HOTSPOT_SIGNIFICANCE = 3f;
    // V442.24 (Zessons Testrunde 8 [3], GEBIETS-EHRLICHKEIT): worldR war Asset-fixiert —
    // clMaxDist misst nur Top-32-Mitglieder, ein Punkt-Magnet (Bahnhof = 1 Ziel-Position)
    // bekam Ausdehnung 0 und damit 48m fix. Im Fernzoom ueberdeckte der Bildschirm-
    // Mindestradius (bis 6.0x => 100-180m) das ehrlich; beim Heranzoomen kollabierte die
    // Wolke auf Gebaeude-Groesse (Zessons: "unproportionaler Faktor beim Heranzoomen").
    // Jetzt dreistufig ehrlich, damit die Nah-Wolke in derselben Groessen-Klasse liegt
    // wie der (ingame-bewiesen gute) Fern-Look:
    // (1) UMFELD-SPREAD: 7x7-DestGrid-Fenster um den Schwerpunkt — signifikante Nachbar-
    //     zellen (>= HOTSPOT_NEIGHBOR_MIN x staerkste MEMBER-Zellmasse des eigenen Clusters
    //     [V442.26: vorher "Gruender-Masse" — unter der Kernel-Sortierung ist der Gruender
    //     nicht mehr zwingend die roh-staerkste Zelle], und nur innerhalb HOTSPOT_MERGE_DIST
    //     — beides Wachen gegen Fremd-Hotspots im Fenster; HotspotNeighborhoodSpread ist seit
    //     V442.28 in die richtungstreue Huelle aufgegangen, V442.29: Wache nur gegen GEZEICHNETE Fremd-Cluster)
    //     zaehlen zur Ausdehnung (Laeden/Parkhaeuser ums Asset).
    // (2) MASSE-WACHSTUM: Radius x (0.75 + 0.75*sqrt(weight01)) — Belastungs-FLAECHE
    //     ~ Zielaufkommen bei konstanter Toleranz-Dichte => R ~ sqrt(Masse). Staerkster
    //     Hotspot: Faktor 1.5; schwaechster (0.05 seit V442.26): 0.92 — Schwache bleiben klein.
    // (3) Deckel gegen Daten-Ausreisser (Bauzeit-legitim: Plausibilitaetsgrenze der
    //     ERHEBUNG, kein Darstellungs-Clamp; der Nachbar-Deckel screenMinR@6.0 = max
    //     180m bleibt darunter und wird nie verdeckt-bindend).
    // V442.26: DOPPELROLLE — dieselbe Schwelle ist auch die BEITRITTS-Schwelle der Cluster-Bildung
    // (AggregateJob: Zelle < 12% der staerksten Member-Zelle => Rausch-Zelle im Einzugsgebiet,
    // weder Beitritt noch Gruendung). Bewusst EINE Konstante: was zur Ausdehnung zaehlt, zaehlt
    // zur Masse — sonst zeigte die Wolke ein Gebiet, dessen Masse sie nicht traegt.
    private const float HOTSPOT_NEIGHBOR_MIN = 0.12f; // Fenster-Zelle zaehlt ab 12% der Ankermasse ([ANNAHME] Startwert, kalibrierbar)
    // V442.29 (Audit B3, ZWEI-DECKEL-KONFLIKT): r_s = (BASE + p_s) x massGain(<=1.5) klemmte am
    // 256m-Deckel schon ab p ~122m Reichweite — d.h. bei JEDEM Gebiet ab ~2 Zellen wurden die
    // weiten Sektoren zu 256m-Kreisboegen (Log maxR=256 in JEDER Zeile; Form% teils Deckel-
    // Artefakt statt Bebauungsform). Jetzt r_s = p_s + BASE x massGain: die Bebauungs-
    // Reichweite bleibt UNSKALIERT (Huelle = Bebauung), das Gewicht steuert nur den SAUM
    // (44..72m) — Assets ~80..108m (vorher 77..126), Gebiete bebauungstreu statt x1.5
    // aufgeblasen. (V442.29: Deckel 320 = REACH 192 + CELL_R 36 + Saum 72 + Kern-Versatz-
    // Toleranz ~20 — "bindet nur noch bei Absorptions-Ausreissern".)
    // V442.30 (Testrunde-13-Log: `maxR=320m` in JEDER Zeile bei `Absorbiert=0`): der Deckel band
    // REGULAER, ohne eine einzige Absorption — die "~20m Kern-Versatz-Toleranz" war zu knapp: der
    // Kern ist der Masse²-SCHWERPUNKT der Member, der Peak die Zelle mit dem hoechsten Kernel-
    // Score; bei asymmetrischen Gebieten (Asset am Rand, Bebauung dahinter) liegen bis ~100m
    // dazwischen, und Member reichen bis REACH vom PEAK. Ein Plausibilitaetsdeckel, der regulaer
    // bindet, ist ein Darstellungs-Clamp geworden (Zellen jenseits 320m lagen ausserhalb ihrer
    // eigenen Wolke) — und mit der V442.30-Absorption (Zellen bis REACH+ABSORB_DIST vom Root-Peak)
    // haette er noch oefter geklemmt (Zwei-Deckel-Klasse: wer den einen loest, aktiviert den
    // naechsten). Jetzt AUS DEN WACHEN ABGELEITET statt geraten: Bebauungs-Reichweite ist per
    // Watershed strukturell auf REACH (Zelle->Peak) + ABSORB_DIST (Peak->ROOT-Peak, Ketten-Wache
    // in Schritt (c) des AggregateJob — ohne sie waere diese Grenze bei Ketten A<-B<-C falsch)
    // begrenzt, dazu Zellscheibe + maximaler Saum (BASE x 1.5) = 492m. Ein Kern-Versatz jenseits dessen ist der
    // einzige verbleibende Bindungsfall — Testrunde 14 (Beweiszahl `Capped=x/n`, seit V442.31
    // ausgebaut): 0/n in JEDER Zeile, maxR 354-394 m frei unter dem Deckel => der Deckel ist reine
    // Notbremse (Erhebungs-Plausibilitaet gegen NaN-/Mod-Ausreisser). Kein Darstellungs-Clamp: screenMin@6.0 =
    // max 180m bleibt weit darunter, SEG ist am Bildschirm-Umfang gedeckelt (HOTSPOT_SEG_MAX).
    private const float HOTSPOT_RADIUS_MAX = HOTSPOT_REACH + HOTSPOT_ABSORB_DIST + HOTSPOT_CELL_R + HOTSPOT_RADIUS_BASE * 1.5f; // Welt-Meter Deckel (= 492)
    // V442.25 [T9-1] (Zessons Testrunde 9 [1]): UEBERLAPP-MERGE — die V442.24-Radien (bis
    // 256m) wuchsen ueber die Schwerpunkt-Merge-Distanz (192m) hinaus: Cluster, deren
    // KREISE sich massiv ueberdecken, blieben getrennte Wolken (Doppel-Markierung
    // desselben Gebiets, Alpha-Stapelung). Zwei Wolken mit Zentren-Abstand unter diesem
    // Anteil der Radien-Summe sind EIN Gebiet und verschmelzen im Nachpass; Kuss-
    // Ueberlappungen (Raender beruehren sich) bleiben BEWUSST — das organische Buendeln
    // aus dem Testrunde-9-Uebersichtsbild ist gewollt. [ANNAHME] 0.6 als Startwert.
    // (HOTSPOT_OVERLAP_MERGE = 0.6f — Konstante mit V442.29 entfallen, s. unten.)
    // V442.29 (Audit B1/B2): der Merge ist RAUS — Testrunde-12-Log `merged=0` in JEDER Zeile
    // (nie wirksam) und latent falsch (Union-Profil auf den Deckel geklemmt deckte grosse
    // Partner nicht mehr). Die Doppel-Markierung loest jetzt das UNION-RENDERING im PulseJob:
    // Rand-Ring-Punkte, die INNERHALB einer fremden Huelle liegen, blenden ueber eine RAMPE
    // aus (f = 1 am fremden Rand, 0 ab INSIDE x dessen outerR in dieser Richtung — die Zone
    // 0.90..1.0 ist genau der Bereich, in dem der fremde Rand-Ring liegt (0.93..1.0): A's Rand
    // verschmilzt in B's Rand statt hineinzuragen); Fuell-Ring-Punkte dort Alpha x(0.5+0.5f)
    // (zwei halbe Fuellungen in der Ueberlappung = eine) — ueberlappende Kacheln lesen sich
    // als EINE Wolke mit mehreren Kernen (Metaball-Union), die Kerne bleiben Information.
    // Kein Geometrie-Merge, keine Coverage-Luecke. [ANNAHME] 0.90 Startwert.
    private const float HOTSPOT_UNION_INSIDE = 0.90f;
    // V442.28 (Eigen-Runde, GEBIETS-HUELLE): Die Wolke ist kein Kreis mehr, sondern die HUELLE
    // der Ziel-Bebauung — ein Radialprofil in HOTSPOT_SECTORS Richtungen um den Kern. Je Sektor
    // = groesste Reichweite der Member-Zellscheiben (Radius HOTSPOT_CELL_R um den exakten
    // Zell-Schwerpunkt) in dieser Richtung, + Grundradius (V442.29: x Masse-Wachstum nur auf
    // den Grundradius, s. RADIUS_MAX), gedeckelt. Der Kern bleibt rund (Identifikationspunkt);
    // fern (Bildschirm-Mindestradius dominiert) wird die Huelle wieder ein Kreis — der ingame-
    // bewiesene Fern-Look bleibt unveraendert.
    // V442.29 (Audit B4, Testrunde-12-Bild: Polygon-Ecken an Gebiets-Huellen): 16 -> 24 Sektoren
    // (15°) — eine Zellscheibe in 150m Entfernung deckt ~28° = jetzt ~2 Sektoren statt ~1;
    // Ring-Segmente je Wolke aus dem BILDSCHIRM-Umfang (HOTSPOT_SEG_*), damit auf jeden Sektor
    // >= 2 Ringpunkte fallen; dazu Steigungs-Lipschitz (HOTSPOT_SLOPE_KEEP). 24 floats passen
    // in FixedList128Bytes (31). Sektor-Richtungen im Job vorberechnet (kein Trig je Zelle).
    private const int HOTSPOT_SECTORS = 24;
    // V442.29 (Audit B4): STEIGUNGS-LIPSCHITZ nach OBEN — jeder Sektor ist mindestens KEEP x
    // sein Nachbar (bis Konvergenz, <= SECTORS Runden). Ein Einzel-Ausschlag (Zelle weit
    // draussen) wird so zu einer Schulter statt einer Nadel; die Huelle DECKT weiterhin jede
    // Zelle (nur vergroessernd). 0.72 bei 15°: Kontur-Steigung <= ~47° zur Kreistangente.
    private const float HOTSPOT_SLOPE_KEEP = 0.72f;
    // V442.29 (Audit B4): Ring-Segmente je Wolke aus dem Bildschirm-Umfang: SEG = 2*pi*outerRmax /
    // (zoomScale x CHORD), geklemmt. Fern (screenMin 18..30 Einheiten dominiert) ergibt das
    // von selbst ~12, nah bei 300m-Huellen 48 — der frame-globale 32->12-Sprung entfaellt.
    // Verts worst case 24 x (1 + 5 x 48) = 5.8k (ausserhalb des Vert-Budgets wie bisher; V442.39: radiale
    // Zwischenringe nah, s. HOTSPOT_RING_STEP / HOTSPOT_RINGS_MAX unten).
    private const int HOTSPOT_SEG_MIN = 12;
    private const int HOTSPOT_SEG_MAX = 48;
    private const float HOTSPOT_SEG_CHORD = 14f;   // Bildschirm-Einheiten je Sehne
    // V442.39 (Zessons Testrunde 17 [3], Terrain-Konformitaet grosser Wolken — s. EmitHotspot): RADIALES
    // Welt-Raster der Scheiben-Ringe. Zwischen den fuenf Farb-Stationen liegen Zwischenringe, so dass keine
    // radiale Sehne laenger als STEP x Zoom-Skala (geklemmt STEP..STEP_MAX) ist. Herleitung: Pillen-Crest-
    // Raster 13-27 m (V440.1) und PULSE_FAR_SEG_DIST (Bildschirm-konstante Aufloesung) — nah (Zoom 0.3..1)
    // 12 m (Terrain-Heightmap-nah), fern (Zoom 4 = 3,6 km Fokus) 48 m = ~12 Bildschirm-Einheiten, darunter
    // ist Gelaende-Abweichung nicht mehr sichtbar. RINGS_MAX deckelt die Ring-Zahl je Wolke (492-m-Wolke bei
    // 12 m ~41 Ringe; worst case 32 Wolken x 48 Ringe x 48 SEG ~ 74k Verts — real sind nah nur wenige grosse
    // Wolken im Bild; Puls-Mesh, ausserhalb des Vert-Budgets wie bisher, Frequenz-Gate ab Governor-Tier 2).
    private const float HOTSPOT_RING_STEP = 12f;
    private const float HOTSPOT_RING_STEP_MAX = 48f;
    private const int HOTSPOT_RINGS_MAX = 48;
    private const float HOTSPOT_CELL_R = 36f;   // Welt-Meter: Zellscheibe um den Zell-Schwerpunkt ([ANNAHME] zwischen Inkreis 32 und Umkreis 45 einer 64m-Zelle)
    // V442.29 (Audit C1, Testrunde-12-Log: n 18<->21, avgR 193<->212 zwischen Rebuilds im
    // Sekundenabstand): Hotspots sind KAMERA-UNABHAENGIGE Daten, wurden aber bei jedem Kamera-/
    // Zoom-Rebuild neu geclustert — jedes Grid-Publish dazwischen kippte Cluster-Grenzen und
    // Schwellen-Kandidaten sichtbar. Jetzt: NEUBERECHNUNG nur, wenn eine NEUE Sample-Generation
    // vorliegt (VehicleSampleSystem.PublishGeneration) UND seit dem letzten Lauf mindestens
    // RECOMPUTE_S vergangen sind (oder Force: Toggle/TimeMode); sonst kopiert der Job den
    // vorigen Front-Stand (Zoomen/Schwenken zeigt exakt dieselben Wolken). Zusaetzlich
    // HYSTERESE gegen den vorigen Stand: Cluster, deren Kern in einer vorigen Wolke liegt,
    // bekommen weichere Schwellen (Signifikanz x HYST_SIG, Relativ-Filter x HYST_MIN, Sortier-
    // Bonus fuer den Zeichen-Deckel) und der Kern gleitet (lerp HYST_CORE) statt zu springen.
    private const float HOTSPOT_RECOMPUTE_S = 2.0f;
    private const float HOTSPOT_HYST_SIG = 0.8f;
    private const float HOTSPOT_HYST_MIN = 0.6f;
    private const float HOTSPOT_HYST_RANK = 1.25f;
    private const float HOTSPOT_HYST_CORE = 0.5f;
    private const float HOTSPOT_HYST_NEAR = 0.75f;  // "schon da": Kern innerhalb dieses Anteils des vorigen Wolken-Radius
    // V442.24 (Zessons-Idee "organische Auswoelbung zu belasteten Strassen"): BULGES — je
    // Hotspot bis zu 2 gerichtete Beulen zu den staerksten belasteten Strassen im Umfeld.
    // Richtung = Zentrum -> Strassen-Mitte ("die Strasse runter").
    // V442.30 (Testrunde-13-Log `bulged=23 <-> 1` im Takt der Zoom-Wechsel): Datenquelle war
    // m_Cache — die KAMERA-GECULLTE Band-Liste (nah: Cull-Radius 750m, Wolken ausserhalb finden
    // nichts; weit: EDGE_INSTANCE_BUDGET greift, Log `EdgeBudgetDrops=639..1441` bei Cull=9000m,
    // Baender fehlen in Quadtree-Reihenfolge). Die V442.24-Review-Einschaetzung "nur am Cull-RAND,
    // akzeptierte Grenze" beschrieb einen milderen Zustand als den realen: nach jedem Zoom-Wechsel
    // sprangen bis zu 23 Wolken beim naechsten Recompute um bis zu 28% ihres Radius (der letzte
    // Rest der "hakeligen" Wolken, Zessons Testrunde 12). Jetzt Quelle = m_EdgeStats des
    // VehicleSampleSystem (TTE-eigene Fahrzeugzaehlung je Strassen-Edge, sampelt ALLE Fahrzeuge,
    // kamera-frei, laeuft warm sobald das Feature an ist): je Edge x = Fahrzeug-Zyklen (jedes
    // fahrende Auto einmal je 16-Tick-Zyklus, PUBLISH_DECAY 0.5 => stationaer ~2 x mittlere
    // Fahrzeugzahl auf der Edge). BELASTUNG = x / Edge-Laenge [Zyklen/m], spur-unabhaengig (fuer
    // "wo kommt der Verkehr her" zaehlt die Menge, nicht die Dichte je Spur). Kennlinie
    // ([ANNAHME], Herleitung): volle Belastung DENS_FULL = 0.5 Zyklen/m ~ 1 Fahrzeug je 4m Strasse
    // = Stau auf ZWEI Fahrstreifen (Fahrzeugabstand ~8m je Spur; die kleinste zweispurige
    // Strasse als Bezug — breitere Strassen erreichen "voll" frueher, was fuer Zufahrts-Beulen
    // gewollt ist: mehr Fahrzeuge = mehr Zufahrt); Beule ab MIN_LOAD 0.3 = ~1 Fahrzeug je 13m.
    // LEN_FLOOR gegen Kreuzungs-Stummel (die Kehlen-Lehre: ein 5m-Stueck mit 2 Autos ist keine
    // hochbelastete Strasse). Testrunde 14 (V442.30-Log, Roh-Dichte-Histogramm): bulged 18-22/24
    // zoom-konstant (T13: 23<->1), >=MIN_LOAD 22% der Fenster-Strassen, Saettigung 3%, maxDens ~2x
    // DENS_FULL, Beulen-Amplitude avg 58-81% — die Kennlinie liegt in der richtigen Dekade,
    // Konstanten bleiben.
    // Kosten: eine Iteration ueber die EdgeStats-Map je Recompute (alle >= 2s, async): billiger
    // Absolut-Filter zuerst, Curve-Lookup nur fuer den Rest, Bounds-Vorfilter gegen die
    // gezeichneten Kerne — Groessenordnung 0,5-1 ms Burst-Worker in grossen Staedten.
    private const float BULGE_DENS_FULL = 0.5f;    // Zyklen/m = volle Belastung (hergeleitet + T14-belegt, s.o.)
    private const float BULGE_MIN_LOAD = 0.3f;     // Strasse zaehlt als belastet ab diesem Anteil von DENS_FULL (T14-belegt, s.o.)
    private const float BULGE_LEN_FLOOR = 32f;     // Welt-Meter Mindest-Nenner (Stummel-Wache)
    private const float BULGE_MIN_ABS = 2f;        // Zyklen: unter 2 (~1 Fahrzeug) gar nicht erst nachschlagen (Kosten-Vorfilter)
    private const float BULGE_REACH = 2.4f;        // Suchfenster: Strassen-Naehe <= REACH x Radius
    private const float BULGE_AMP_MAX = 0.28f;     // max. Radius-Aufschlag der Beule (28%)
    // Violett — bewusst ausserhalb des gruen-gelb-rot-Gradienten (und fuer Deuteranopie/Protanopie als
    // Blauton unterscheidbar). RAW-sRGB (N9).
    // V442.23 (Zessons Testrunde 8 [1], Farbe): Waermeres Magenta statt kalt-violett —
    // der alte Gruenkanal (0.30 sRGB -> 0.073 Linear) machte die Wolken im Grau-State
    // fast unsichtbar dunkel. Ampelsteuerungs-Bezier-Konvention (V421.07 "matt, modern"):
    // satt genug zum Herausstechen, gedaempft genug gegen Knalligkeit.
    // V442.24 (Zessons Testrunde 8 [1]): heller + milchiger gegen das Infoview-Grau — mehr
    // Weissanteil in beiden Toenen (Fill 0.88/0.50/0.82 -> 0.93/0.58/0.88, Outline
    // 0.94/0.64/0.90 -> 0.97/0.72/0.94); die Schleier-Alphas ziehen in EmitHotspot mit
    // (~0.12 -> ~0.15). Kern-Alpha unveraendert (war satt genug).
    private static readonly Color HOTSPOT_FILL = new Color(0.93f, 0.58f, 0.88f, 1.00f);
    private static readonly Color HOTSPOT_OUTLINE = new Color(0.97f, 0.72f, 0.94f, 0.85f);
    // V427.11: Luecken-Fallback — Kfz-Lane ohne LaneFlow-Daten bekommt ein neutrales "keine Daten"-Band
    // (Netz lueckenlos, ohne Daten vorzutaeuschen). RAW-sRGB (N9). V427.13: satter (Kartografie-Grammatik).
    private static readonly Color NEUTRAL_DATA_COLOR = new Color(0.62f, 0.62f, 0.62f, 0.55f);
    // V427.13: dunkles Casing — der Kartenlinien-Look (satte Fuellung + dunkle Kontur liest sich auf
    // jedem Untergrund knackig; loest das Aquarell-Absaufen der Pastelltoene auf grauem Asphalt)
    private static readonly Color CASING_COLOR = new Color(0.08f, 0.09f, 0.11f, 1f);

    // V427.1: Blittables Options-Snapshot fuer die Jobs (N27 — NIE managed Settings in den Job!)
    private struct FlowRiversOptions
    {
        public int m_ColorMode;    // 0 = Geschwindigkeit, 1 = Verkehrsmenge, 2 = Pollution (V427.4), 3 = Durchgangsverkehr (V427.7)
        public int m_TimeMode;     // 0 = Jetzt (LIVE), 5 = Custom-Stunde (V427.4, via SetTimeHour), 1-4 = fester Vanilla-Zeit-Bucket (RiverIterator: bucket = mode-1; das Frontend sendet nur 0 und 5). V442.28: alles != 0 ist RUECKSCHAU — Ziel-Hotspots (nur Live-Daten) werden dann nicht gebaut. (Alte Fassung "1-4 werden wie 0 behandelt" war am RiverIterator widerlegt.)
        public bool m_ProblemsOnly;
        public bool m_HideEmpty;
        public bool m_Colorblind;
        public bool m_ShowGreenWave; // V427.4: Feature 3 — Green-Wave-Overlay
        public bool m_ShowHotspots;  // V427.7: Option C — Ziel-Hotspots
        public int m_HotspotLimit;   // V442.31: User-Zeichen-Deckel 1..MAX_HOTSPOTS (Slider; Job clampt nochmals)
        // V443.38 (GW-DASHBOARD, "Welle einzeln"): NUR die GW-Wellenlinie bauen — der Iterator ueberspringt
        // Baender (Edge UND Node), Hotspots sind im Snapshot bereits aus. Gesetzt, wenn das Dashboard die
        // Welle anfordert, waehrend das Verkehrsfluss-Feature (Baender) AUS ist (s. m_GwStandalone).
        public bool m_GreenWaveOnly;
        // V427.4: KEIN m_TimeQuarter hier — TimeFactors werden bereits main-thread aus dem Quarter berechnet
        // und by-value uebergeben (m_TimeFactors), der Job braucht den Rohwert nicht (Spec Feature 2).
    }

    // V427.1: Options-State. V441.6 (Pruefer-Fund, Kommentar ueberholt): NICHT mehr rein
    // session-only — die 6 Klick-Optionen werden ueber Settings persistiert (Handler schreiben
    // pro Klick, OnGameLoadingComplete restauriert); nur TimeMode/TimeQuarter bleiben bewusst
    // Session-State ("Jetzt"-Start-Default, Slider-Drag ohne Disk-Writes).
    private int m_ColorMode;
    private int m_TimeMode;
    private bool m_ProblemsOnly;
    private bool m_HideEmpty;
    private bool m_Colorblind;
    private int m_TimeQuarter = 48; // V427.4: Feature 2 — Viertelstunden 0..96, nur bei m_TimeMode == 5 aktiv. V427.5 (F4): Default 12:00 = konsistent zum Frontend-Default
    private bool m_ShowGreenWave; // V427.4: Feature 3 — Green-Wave-Overlay
    private bool m_ShowHotspots; // V427.7: Option C — Ziel-Hotspots
    // V442.31 (Zessons-Wunsch, Slider "Anzahl Gebiete"): SESSION-STATE wie die Anzeige-Toggles
    // (V442.26-Entscheid) — Default = MAX_HOTSPOTS ("alle signifikanten"), OnGameLoadingComplete
    // setzt zurueck; KEIN Settings-Write (Slider-Pfad, N25/ApplyAndSave-Regel), keine Persistenz.
    private int m_HotspotLimit = MAX_HOTSPOTS;
    // V443.38 (GW-DASHBOARD "Welle einzeln", Zessons-Feature): Das Gruene-Welle-Dashboard kann die
    // Wellenlinie OHNE das Verkehrsfluss-Feature (Baender) anfordern. Zweiter, unabhaengiger
    // Aktivierungsgrund des Systems: Enabled = Feature (Settings.m_FlowRivers) || Standalone —
    // EINE Formel-Quelle RefreshEnabled(); der Settings-Setter ruft SetFeatureEnabled statt
    // Enabled direkt zu schreiben. Standalone ohne Feature = GreenWaveOnly-Snapshot (keine Baender,
    // keine Hotspots, kein Sampling, KEIN Infoview-Grau — das Grau gehoert zu den Baendern).
    // SESSION-STATE wie die Anzeige-Toggles (OnGameLoadingComplete setzt aus).
    private bool m_GwStandalone;

    public int ColorMode => m_ColorMode;
    public int TimeMode => m_TimeMode;
    public bool ProblemsOnly => m_ProblemsOnly;
    public bool HideEmpty => m_HideEmpty;
    public bool Colorblind => m_Colorblind;
    public int TimeQuarter => m_TimeQuarter; // V427.4
    public bool ShowGreenWave => m_ShowGreenWave; // V427.4
    public bool ShowHotspots => m_ShowHotspots; // V427.7
    // V442.30 (Zessons [4]): Panel-Zustand der Ziel-Hotspots (Codes s. m_LastPushedHotspotState).
    // Liest NUR Main-Thread-Felder (Toggles + den im Swap-Block gecachten Daten-Teil) — kein
    // Container-Read, egal wann ein Trigger-Handler den Getter ruft.
    public int HotspotState => (!Enabled || !m_ShowHotspots || m_TimeMode != 0) ? 0 : m_HotspotDataState;
    public int HotspotCount => m_HotspotDataState == 2 ? m_HotspotDataCount : 0; // V442.30
    public int HotspotLimit => m_HotspotLimit; // V442.31
    public int HotspotLimitMax => MAX_HOTSPOTS; // V442.31: Slider-Obergrenze fuers Frontend (eine Quelle)
    public bool HotspotCapped => m_HotspotDataState == 2 && m_HotspotDataCapped; // V442.31: mehr signifikante Gebiete als gezeichnet
    // V442.34: Panel-Zustand der Gruenen Welle (Kachel-Erklaerzeile): 0 aus, 1 rechnet (bis zum ersten
    // fertigen Rebuild nach dem Einschalten), 2 Korridore im Ausschnitt, 3 keine Korridore im Ausschnitt
    // (= "die Option tut nichts?" hat eine Antwort: Sync-Gruppen fehlen oder liegen ausserhalb).
    // Liest NUR Main-Thread-Felder (Muster HotspotState).
    // V443.38: auch im Standalone-Modus (Dashboard-Welle) liefert der Getter den Daten-Stand — das
    // GW-Dashboard zeigt denselben Zustands-Badge wie die Flow-Rivers-Kachel.
    public int GreenWaveState => (!Enabled || !(m_ShowGreenWave || m_GwStandalone)) ? 0 : m_GwDataState;
    // V443.38: Standalone-Zustand fuers Dashboard-Binding (UISystem.GetGwDashboardStateJson).
    public bool GreenWaveStandalone => m_GwStandalone;
    // V443.38: Feature-Zustand (Baender) — Settings.m_FlowRivers ist die Wahrheit (Options-Menue, Panel,
    // Hotkey und Infoview-Kachel schreiben alle ueber den Settings-Setter). Null-sicher (Settings koennen
    // in fruehen Lifecycle-Phasen fehlen).
    private bool FeatureOn => Mod.m_Settings != null && Mod.m_Settings.m_FlowRivers;

    // V443.38: EINE Formel-Quelle fuer System-Enabled: Feature ODER Standalone-Welle. Der Settings-Setter
    // (Settings.m_FlowRiversEnabledOption) ruft SetFeatureEnabled — er darf das Standalone-Bit nicht
    // ueberschreiben (Verkehrsfluss AUS im Panel liesse sonst die Dashboard-Welle still verschwinden).
    private void RefreshEnabled()
    {
        Enabled = FeatureOn || m_GwStandalone;
        UpdateSampleSystemEnabled(); // Sampling folgt dem FEATURE, nicht dem System (s. dort)
    }

    public void SetFeatureEnabled(bool featureOn)
    {
        // featureOn ist bereits in Settings.m_FlowRivers geschrieben (Setter-Reihenfolge); der Parameter
        // dient der Lesbarkeit am Aufrufer — die Wahrheit liest RefreshEnabled aus den Settings.
        // Wechsel Feature<->Standalone aendert den Options-Snapshot (GreenWaveOnly) => Force-Rebuild.
        m_ForceRebuild = true;
        RefreshEnabled();
        // V443.38 (H-1 GW-Dashboard-Audit): Feature AUS bei aktiver Standalone-Welle => Enabled bleibt true
        // (Standalone haelt es oben) => OnStopRunning laeuft nicht => Grau-State bleibt haengen. Den
        // Infoview-Raeumpfad hier explizit ausfuehren, damit die Karte nicht grau bleibt.
        if (!featureOn) ReleaseFlowInfoview();
    }

    // V443.38 (H-1): Grau-State raeumen — extrahiert aus OnStopRunning Z2544-2545.
    // Raeumen NUR wenn der aktive Infoview noch UNSER ist (V442.10-Regel).
    private void ReleaseFlowInfoview()
    {
        if (m_ToolSystem != null && m_FlowInfoview != null && m_ToolSystem.activeInfoview == m_FlowInfoview)
            m_ToolSystem.infoview = null;
    }

    public void SetGreenWaveStandalone(bool value)
    {
        if (m_GwStandalone == value)
            return;
        m_GwStandalone = value;
        m_ForceRebuild = true;
        m_GwDataState = 1; // Badge startet mit "rechnet" (Muster SetShowGreenWave)
        RefreshEnabled();
        PushGwStateIfChanged();
    }

    // V427.1: Options-Setter — jede Aenderung erzwingt Re-Aggregation (Cache haelt fertige Farben/Filter!)
    // V427.7: 3 = Durchgangsverkehr (braucht das VehicleSampleSystem -> Enabled-Steuerung mitziehen)
    public void SetColorMode(int mode) { m_ColorMode = math.clamp(mode, 0, 3); m_ForceRebuild = true; UpdateSampleSystemEnabled(); }
    // V427.7: Option C. V442.30: Badge startet mit "sammelt" bis der Force-Rebuild fertig ist (kein
    // Stale-"keine Haeufung" aus dem Aus-Zustand). V442.31 (Zessons-Entscheid): Kachel AN = Slider
    // "Anzahl Gebiete" startet IMMER bei MAX_HOTSPOTS ("alle signifikanten") — unabhaengig vom Load-
    // Pfad (der OnGameLoadingComplete-Reset laeuft nur im GameMode.Game-Block); Rueckschau->Live
    // schaltet die Kachel nicht und behaelt den Wert.
    public void SetShowHotspots(bool value) { m_ShowHotspots = value; m_ForceRebuild = true; m_HotspotDataState = 1; m_HotspotDataCount = 0; m_HotspotDataCapped = false; if (value) m_HotspotLimit = MAX_HOTSPOTS; UpdateSampleSystemEnabled(); }
    // V442.31: Slider "Anzahl Gebiete" — Clamp auf 1..MAX_HOTSPOTS; unveraenderter Wert loest KEINEN
    // Rebuild aus (Slider-Release ohne Aenderung, Doppel-Trigger). Force-Rebuild => Recompute-Gate
    // greift (m_ForceRebuild ist Teil des Gates), die Auswahl-Top-N wird im Cluster-Lauf neu geschnitten.
    public void SetHotspotLimit(int value) { value = math.clamp(value, 1, MAX_HOTSPOTS); if (value == m_HotspotLimit) return; m_HotspotLimit = value; m_ForceRebuild = true; }
    public void SetTimeMode(int mode) { m_TimeMode = math.clamp(mode, 0, 5); m_ForceRebuild = true; } // V427.4: clamp auf 0..5 erweitert (5 = Custom-Stunde, aber nur ueber SetTimeHour real erreicht — clamp-sicher falls direkt aufgerufen)
    public void SetProblemsOnly(bool value) { m_ProblemsOnly = value; m_ForceRebuild = true; }
    public void SetHideEmpty(bool value) { m_HideEmpty = value; m_ForceRebuild = true; }
    public void SetColorblind(bool value) { m_Colorblind = value; m_ForceRebuild = true; }
    // V427.4: Feature 2 — Tageszeit-Slider (Viertelstunden). Setzt zugleich m_TimeMode = 5 (Custom-Stunde).
    // V441.8 (Review-Korrektur): SetTimeMode clampt auf 0..5 (s.o.) — TimeMode 5 waere also auch dort
    // erreichbar; real sendet das Frontend an setFlowRiversTimeMode nur 0 ("Jetzt"-Chip), 5 kommt
    // ausschliesslich ueber diesen Setter. (Alte Fassung behauptete "clamp bleibt bei 0..4" — stale.)
    public void SetTimeHour(int quarter) { m_TimeQuarter = math.clamp(quarter, 0, 96); m_TimeMode = 5; m_ForceRebuild = true; }
    public void SetShowGreenWave(bool value) { m_ShowGreenWave = value; m_ForceRebuild = true; m_GwDataState = 1; } // V427.4: Feature 3; V442.34: Kachel startet mit "rechnet"

    // V427.5 (F2): Expliziter Invalidate-Hook — Sync-Gruppen-Aenderungen passieren auf NODE-Entities
    // (CustomTrafficLights) und setzen NIE Updated; die Edge+Updated-Gate-Query kann sie strukturell
    // nicht sehen (bei PAUSE bliebe das Gold sonst bis Unpause stale). Aufrufer: UISystem.UIBindings
    // (CallUpdateSyncSettings) + SyncGroupSystem (ClearIntersectionReferencesToGroup/RemoveIntersectionFromGroup).
    public void Invalidate() { m_ForceRebuild = true; }

    // V442.7 (Zessons [7]): RequestSnapshot/SetGhostActive/GhostActive/HasSnapshot entfernt
    // (Vergleich/Ghost-Rueckbau — Feature 4 aus V427.4 ist Geschichte).

    // V427.7: VehicleSampleSystem-Kopplung. V442.27 [T11-2] (Zessons Testrunde 11 [2], "derb
    // verzoegert beim Ein-/Ausschalten" + Fern-/Nah-Bild wenige Sekunden auseinander voellig
    // verschieden): Bis hier lief das Sampling NUR bei ColorMode Durchgang / Hotspots — der
    // Toggle-Klick traf damit IMMER auf leere Maps: Force-Rebuild mit leerem Grid, dann bis zu
    // 16 Sim-Ticks bis zum ersten Publish, dann bis zu AGG_INTERVAL Frames bis zum naechsten
    // Rebuild, dann ~4 EMA-Zyklen Einschwingen (Generation 1 = EINE Stichprobe => Cluster-
    // Grenzen kippen zwischen den ersten Rebuilds). Jetzt WARM: das Sampling laeuft, sobald das
    // Feature an ist — Toggle = ein Rebuild aus eingeschwungenen Daten, Modus-3-Wechsel sofort
    // farbig. PREIS (bewusst, dokumentiert): ~1/16 der Fahrzeuge pro Sim-Tick mit ~10 Lookups
    // im Burst-Job auf einem Worker-Thread (Groessenordnung 0,1 ms bei 30-50k Fahrzeugen),
    // kontinuierlich statt Spike — kein Main-Thread-Anteil (Perf-Log MainThread bleibt die
    // Beweiszahl). Feature aus => Sampling aus (OnStopRunning leert die Maps).
    // V443.38: Sampling haengt am FEATURE (Baender: Modus 3 / Hotspots), nicht am System-Enabled —
    // im Standalone-Modus (nur Wellenlinie) gibt es keinen Konsumenten der Sample-Maps.
    private void UpdateSampleSystemEnabled()
    {
        if (m_VehicleSampleSystem != null)
            m_VehicleSampleSystem.Enabled = Enabled && FeatureOn;
    }

    // V442.30 (Zessons [4]): s. m_LastPushedHotspotState. Aufrufer: Swap-Block in OnUpdate
    // (jeder fertige Rebuild), OnStopRunning (Feature aus => Zustand 0 sofort im Panel).
    private void PushHotspotStateIfChanged()
    {
        int st = HotspotState;
        int n = st == 2 ? HotspotCount : 0;
        bool capped = HotspotCapped; // V442.31: Deckel-Flag kann sich ohne n-Aenderung drehen (Akzeptiert 24 -> 25 bei n=24)
        if (st == m_LastPushedHotspotState && n == m_LastPushedHotspotCount && capped == m_LastPushedHotspotCapped)
            return;
        // V442.30: jeder Push ins Log — trennt Backend (Push kam) von Frontend (Push kam nicht an);
        // event-getrieben, <= 1 Zeile je Recompute. V442.31: bleibt in PRODUCTION (Debug-Schalter) —
        // die State-Kette (aus/sammelt/live n/keine Haeufung, capped, limit) ist genau das, was ein
        // Forum-Log zu "Badge zeigt X" braucht; T14 bewies die Kette inkl. Save-Wechsel (-1->1->0).
        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[FlowRivers-Hotspots {FLOW_BUILD_TAG}] Badge-Push State {m_LastPushedHotspotState}->{st} n={m_LastPushedHotspotCount}->{n} capped={capped} limit={m_HotspotLimit} (0=aus 1=sammelt 2=live 3=keine Haeufung)");
        m_LastPushedHotspotState = st;
        m_LastPushedHotspotCount = n;
        m_LastPushedHotspotCapped = capped;
        UI.UISystem.m_FlowRiversStateBinding?.Update();
    }

    // V442.34: Spiegel fuer die Gruene Welle (Aufrufer: Swap-Block, OnStopRunning). Nur der ZUSTAND wird
    // gepusht (keine Segmentzahl — sie aendert sich mit jedem Kamera-Rebuild und sagt dem User nichts).
    private void PushGwStateIfChanged()
    {
        int st = GreenWaveState;
        if (st == m_LastPushedGwState)
            return;
        if (Mod.IsDebugLoggingEnabled)
            Mod.LogDebug($"[FlowRivers-GreenWave {FLOW_BUILD_TAG}] Kachel-Push State {m_LastPushedGwState}->{st} seg={m_GwCache.Length} (0=aus 1=rechnet 2=Korridore 3=keine im Ausschnitt)");
        m_LastPushedGwState = st;
        UI.UISystem.m_FlowRiversStateBinding?.Update();
        UI.UISystem.m_GwDashboardStateBinding?.Update(); // V443.38: das GW-Dashboard zeigt denselben Zustand
    }

    // V427.0: Cache-Instanz — NUR Werte, NIEMALS Entity-Referenzen (Frame-N+1-Sicherheit, Guide Schritt 5).
    // V427.6: v2 — gerichtetes Band auf Lane-Kurve (laeuft IN Fahrtrichtung -> Scroll immer vorwaerts);
    // Farbe/Breite als Start/End-Paar (node-geglaettet), pro Dash entlang der Kurve interpoliert.
    private struct FlowRiverInstance
    {
        public Bezier4x3 m_Curve;
        public float m_Length;        // Kurvenlaenge (Segment-/Puls-Parametrisierung)
        public float m_Speed;         // relative Geschwindigkeit [0..1] — Puls-Tempo
        public float m_Volume01;      // V427.9: Verkehrsmenge [0..1] — Puls-Dichte
        public Color m_ColorStart;
        public Color m_ColorEnd;
        public float m_WidthStart;
        public float m_WidthEnd;
        public OverlayRenderSystem.StyleFlags m_Style;
        public bool m_GreenWave; // V427.4: Feature 3 — Green-Wave-Overlay
        public bool m_FadeStart; // V427.9: elegantes Alpha-Auslaufen an Netz-Enden (Sackgassen)
        public bool m_FadeEnd;
        public bool m_IsConnector; // V427.11: Kreuzungsinneres — Basisband stark transparent (Delta-Look)
        public bool m_IsDominant;  // V427.13: Top-2-Connector — traegt den Fluss auch auf Planungszoom durch die Kreuzung
        // V427.12: Geflochtene Stroemung — zwei statisch verwobene Innen-Kurven (einmal pro Aggregation
        // berechnet); Schlieren wechseln zwischen Mitte/L/R. Bei Kollaps (Stau) laufen alle auf der Mitte.
        public Bezier4x3 m_WeaveL;
        public Bezier4x3 m_WeaveR;
        // V427.18 (P3-Fugen-Fix): runde Kappe NUR an echten Enden (Sackgasse/Kreuzung) —
        // an Durchlauf-Stoessen stumpf, sonst Perlenketten-Fugen an jeder Edge-Grenze.
        public bool m_RoundStart;
        public bool m_RoundEnd;
        // V429.2: m_TaperStart/End entfernt (Taille-Aera).
        // V429.0 (Stufe A): Naht-Warp + Seam-Marker (Basis>0) fuer den Weld im RibbonBuildJob.
        public float3 m_WarpShiftStart;
        public float3 m_WarpShiftEnd;
        public float m_SeamBasisStart;
        public float m_SeamBasisEnd;
        // V442.13 (RUECKBAU PHASE 2B): Der komplette Sankey-Feldsatz (m_PeelT/W/Branch,
        // m_JoinT/W/SideW/SideOwn, m_Peel-/m_JoinSlotMask, m_JoinBranch, m_Collector,
        // m_JoinMateIdx/T, m_GoreWidthStart/End, m_PulseMateIdx/T) ist ENTFERNT — seit dem
        // V442.1-Treiber-Rueckbau trug ihn kein Band mehr (TryAddBand-Defaults, alle Gates
        // konstant false); die Loft-Aera beruehrt Baender nur an den Muendern (s. Loft-Block).
        // V441.92 [ANKUNFTS-BREITE, Zessons-Kompromiss]: > 0 NUR auf Edges, deren Start-Anker ein
        // V441.98: m_ArrivalW entfernt (V441.92-Aufblaehung abgeschafft — der Collector
        // verjuengt sich jetzt selbst auf die Exit-Ader-Breite, keine Edge-Aufweitung mehr).
        // V441.93 [RAMPEN-FAHRT, Zessons: "Farbuebergaenge manchmal leicht sprunghaft — Mathematik
        // auf Praezision pruefen"]: goodness-Werte beider Enden (x = Start, y = End; x < 0 =
        // Sentinel "RGB-Lerp wie bisher": Neutral-Baender ohne goodness). Der Mesh-Verlauf
        // wertet damit die kalibrierte 9-Stopp-Rampe PRO QUERSCHNITT aus (GradientColor am
        // gelerpten goodness) statt die ENDFARBEN im RGB-Raum zu mischen — RGB-Lerp zweier
        // Rampenfarben graut zur Mitte hin aus (steht als bekanntes Phaenomen woertlich an den
        // V441.37-Zwischenstopps) und ist NUR an den Stopps gleich der Rampe. Der bisherige
        // Weg erzeugte damit an jeder Peel-/Join-Naht einen strukturellen Ton-Mismatch: die
        // Mate-Kette vererbt goodness (lerp + smoothstep, exakt die Renderer-Formel), der
        // Branch entsprang also in der RAMPEN-Farbe, waehrend der Trunk dort die ausgegraute
        // MISCH-Farbe zeichnete. Mit der Rampen-Fahrt sind beide bitgleich.
        // Geweldete/weld-faehige Edges (SeamBasis-Marker) bleiben auf dem alten Pfad — der
        // Weld mittelt FARBEN, nicht goodness; Band UND Boot pruefen dafuer dieselben MARKER
        // (nicht den Hit), sonst drifteten sie auseinander. g-Weld = eigene Runde.
        public float2 m_GoodnessSE;
        // ================= V442.0 (MOUTH-LOFT) =====================================================
        // Kreuzungsband als FREIES LOFT zwischen zwei partitionierten Mund-Kanten (Architektur:
        // workspace/2026-08-10/V442_0_Mouth_Loft_Architektur.md). Ein Loft-Band beruehrt andere
        // Baender NUR an den Muendern (Haltelinien) — dort ist Buendigkeit eine Eigenschaft der
        // Partition (Slots als ANTEILE der Mundbreite), nicht einer Naht-Mechanik. Der gesamte
        // Peel/Join/Mate-Apparat oben ist fuer Loft-Baender inaktiv (Defaults); die zwei KANTEN-
        // Kurven baut EmitLoftRibbon zur Renderzeit per NetUtils.FitCurve aus Anker+Tangente+
        // gezeichneter Mundbreite (zoomrichtig bei jedem Rebuild). m_Curve traegt die BAUZEIT-
        // Mittellinie (Welt-Slot-Mitten) fuer Laenge/Pulse/Strich-Fallback/Malerordnung.
        public bool m_IsLoft;
        public float3 m_LoftSrcAnchor; // Quell-Mund-Anker (== anchorIn des Einlauf-Arms; Mouth-Map-Key)
        public float3 m_LoftDstAnchor; // Ziel-Mund-Anker (== anchorOut des Auslauf-Arms; Exit-Map-Key)
        public float3 m_LoftSrcTan;    // 3D-Einheitstangente der Fahrt am Quell-Mund (IN den Node; y fuer Steigungs-Kreuzungen)
        public float3 m_LoftDstTan;    // 3D-Einheitstangente der Weiterfahrt am Ziel-Mund (AUS dem Node)
        public float m_LoftSrcWidth;   // Welt-Mundbreite Quelle (Ader-Meter; Pass 3 ersetzt via Mouth-Map)
        public float m_LoftDstWidth;   // Welt-Mundbreite Ziel (Pass 3 via Exit-Map)
        public float2 m_LoftSrcSlot;   // Slot-Intervall [f0,f1] in 0..1 der Mundbreite, links->rechts in Fahrtrichtung
        public float2 m_LoftDstSlot;
    }

    // V427.6: Roh-Band aus Pass 1 — DARF Node-Entities halten (lebt NUR innerhalb des Jobs, Allocator.Temp;
    // der persistente Cache bleibt entity-frei!).
    private struct RawBand
    {
        public Bezier4x3 m_Curve;
        public float m_Length;
        public float m_Speed;
        public float m_Goodness;      // Farbwert je ColorMode (vor Glaettung)
        public float m_Volume01;      // Puls-Dichte-Basis (vor Glaettung)
        public float m_WidthBasis;    // V427.11: Richtungs-Fahrbahnbreite (LaneZahl x Nominal); Ader = 30-45% davon
        public Entity m_StartNode;    // Node am KURVEN-Anfang (fuer Rueckwaerts-Baender geswappt!)
        public Entity m_EndNode;
        public OverlayRenderSystem.StyleFlags m_Style;
        public bool m_GreenWave;
        public bool m_IsNode;         // V427.9: Kreuzungs-Connector-Band (eigene per-Lane-Daten, kein nodeAgg-Beitrag)
        public bool m_IsNeutral;      // V427.11: Kfz-Lane(s) ohne LaneFlow-Daten -> "keine Daten"-Optik, kein nodeAgg-Beitrag
        public bool m_IsDominant;     // V427.13: Top-2-Connector seiner Kreuzung — bleibt auch auf Planungszoom sichtbar
        public float m_SampleWeight;  // V427.9 Review-Fix: Einbahn-Band = 2 (voller Edge-Beitrag am Node),
                                      // sonst zaehlt eine Einbahn-zu-Einbahn-Kreuzung wie eine Sackgasse (Fade-Fehlklassifikation)
        public bool m_RoundStart;     // V427.18 (P3): runde Kappe nur an echten Enden — Durchlauf-Stoesse stumpf
        public bool m_RoundEnd;
        // V427.20 (B2): strukturelles Fade-Signal aus der Arm-Zahl (RoadArmCount, im Iterator bereits als
        // armsStart/armsEnd berechnet) statt aus nodeAgg.z hergeleitet — Neutral-Baender speisen nodeAgg
        // NICHT, an einer frisch gebauten Kreuzung war nodeAgg leer und ALLE Enden fadeten faelschlich wie
        // Sackgassen. Quelle: TryAddBand-Parameter (Edge-fwd/bwd aus armsStart/armsEnd, Connector immer false).
        public bool m_FadeStart;
        public bool m_FadeEnd;
        // V427.22 (P2, H6): Quell-Arm-Farbwert fuer Connector-Baender (ProcessNode-Arm-Scan,
        // dieselbe Blend-Logik wie TryAddBand) — Default/Neutral-Marker -1f = kein verwertbarer
        // Quell-Wert (Pass 3 faellt dann auf den bisherigen Knoten-Mittel-Mix zurueck). Fuer
        // Edge-Baender IMMER -1f (Edge-Aufrufer uebergeben es explizit, Pass 3 liest es nur im
        // m_IsNode-Zweig).
        public float m_SourceGoodness;
        // V427.31b: gemeinsame Seam-Breiten-Basis an 2-Arm-Durchlauf-Stoessen ((nOwn+nPartner)/2 x
        // Nominal, aus dem Weg-b-Partner-Scan) — beide Naht-Seiten tragen denselben Wert, Pass 3
        // nutzt ihn statt SmoothWidthBasis -> Breite am Stoss STETIG (vorher ~50%-Rest-Stufe bei
        // Spurzahl-Wechsel). 0 = kein Seam (arms!=2, SharpKink, kein Partner) -> altes Verhalten.
        public float m_SeamBasisStart;
        public float m_SeamBasisEnd;
        // V441.29b [SELBSTKORREKTUR — der wichtigste Fund der Nachpruefung]: ENDBEZOGENE
        // Breiten-Basis (nStartFwd/nEndFwd x Nominal; 0 = kein beruehrendes Lane-Ende).
        // WARUM EIN EIGENES FELD UND NICHT m_SeamBasis*: die V441.29-Erstfassung schrieb den Wert
        // in m_SeamBasis*, weil Pass 3 ihn dort bereits konsumiert. Das war ein echter
        // Regressions-Bug — dieses Feld ist NICHT nur eine Breite, sondern ZUGLEICH der
        // 2-ARM-SEAM-MARKER: FlowRiverInstance.m_SeamBasis* wird in MeshJobs an fuenf Stellen als
        // "> 0.5f"-FLAG gelesen (Weld-Registrierung Z.193/198, Weld-Abfrage Z.590/592,
        // Naht-Diagnose Z.600/601). Es an jeder Kreuzung zu setzen haette (a) die Weld-Logik dort
        // feuern lassen, wo es gar keinen Naht-Partner gibt — bei quantisierten int3-Schluesseln
        // koennen dann zwei VERSCHIEDENE Arme dieselbe Breite und Farbe uebernehmen, und (b) die
        // Naht-Quote im Log unbrauchbar gemacht, weil die Grundgesamtheit von "Seam-Enden" auf
        // "alle Edge-Enden" gewachsen waere (V441.21 haelt ausdruecklich fest, dass die
        // Stats-Zeile ueber Testrunden hinweg vergleichbar bleiben MUSS).
        // Der Feld-Kommentar bei FlowRiverInstance sagt es sogar woertlich ("Seam-Marker
        // (Basis>0) fuer den Weld") — er stand da, ich hatte ihn beim Bauen nicht gelesen.
        // Jetzt sauber getrennt: m_SeamBasis* behaelt EXAKT seine alte Semantik (nur 2-Arm-Seam,
        // Partner-gemittelt), m_EndBasis* traegt die endbezogene Breite. Pass 3 priorisiert
        // Seam > End > SmoothWidthBasis; MeshJobs sieht m_EndBasis* nie.
        public float m_EndBasisStart;
        public float m_EndBasisEnd;
        // V441.43 [FINDING 4]: endbezogenes VOLUMEN — das Gegenstueck zu m_EndBasis* auf der
        // Fill-Seite. Beide Nahtseiten rechnen ihren Fuellgrad damit ueber DIESELBE Lane-Menge
        // (die end-beruehrenden), so wie sie es bei der Breite seit V441.29b schon tun. Vorher
        // speiste die Edge ihren Fill aus m_Volume01 (alle Lanes der Richtung), der Connector-
        // Mund aber aus armVol01 (nur die beruehrenden) — bei Strassen mit Lane-Teilstuecken
        // sind das verschiedene Mengen, und die Knoten-Glaettung hat den Unterschied nur
        // verwischt statt ihn zu schliessen (Workaround-Muster, s. Erhebung im Iterator).
        // SENTINEL -1 = "kein Wert" (0 waere eine legitim leere Strasse). Nur die beiden
        // Edge-Aufrufer setzen ihn; Connector-Baender lassen ihn auf -1, Pass 3 nimmt fuer sie
        // unveraendert m_Volume01. MeshJobs sieht das Feld nie.
        public float m_EndVol01Start;
        public float m_EndVol01End;
        // V442.5 [Zessons-Befund Testrunde 3 "harte Farbkanten im GESCHWINDIGKEITS-Modus an
        // den Kreuzungs-Naehten"]: endbezogene FARB-Goodness — der V441.61-Fix schloss die
        // Lane-Mengen-Divergenz der Naht nur fuer ColorMode 1 (dort war der Wert aus
        // m_EndVol01* ableitbar); Modus 0 brauchte das dort dokumentierte "endbezogene
        // SPEED". Quelle ist ComputeArmSourceGoodness ueber die END-BERUEHRENDEN Lane-
        // Summen — BITGLEICH die Formel+Lane-Menge, aus der der Loft-/Connector-Mund seine
        // m_SourceGoodness bildet (V427.23-Filterketten-Identitaet): beide Nahtseiten
        // treffen sich in ALLEN Arm-faehigen Modi im selben Wert. Sentinel -1 wie
        // m_EndVol01* (Modi 2/3, Neutral/Einschwingphase -> Pass 3 nimmt m_Goodness).
        public float m_EndGood01Start;
        public float m_EndGood01End;
        // V442.13 (RUECKBAU PHASE 2B): m_ExitShare entfernt (V441.53-Zwei-Enden-Bilanz der
        // Sankey-Aera; der Konsument sass im geschnittenen Pass-3-Collector-Zweig). Die
        // Auslauf-Arm-Bilanz der Loft-Aera laeuft ueber die Exit-Map-Slot-Partition selbst.
        // V429.0 (Stufe A): end-lokaler Naht-Warp — wird NICHT mehr in die Kurven-Kontrollpunkte
        // geschoben (Scher-Klasse Kirschtal), sondern beim Ribbon-Sampling ueber die letzten
        // WARP_LEN Meter smoothstep-eingeblendet. zero = kein Seam an diesem Ende.
        public float3 m_WarpShiftStart;
        public float3 m_WarpShiftEnd;
        // V442.13 (RUECKBAU PHASE 2B): Sankey-Feldsatz entfernt — m_PeelT/W/Branch (V430.0),
        // m_MouthBasis/m_MouthVol01 (V431.0), m_JoinT/W (V432.0), m_JoinSideW/SideOwn (V441.76/77),
        // Slot-Masken (V441.101), m_JoinBranch, m_MouthBasisEnd/m_MouthVolEnd (V432.0),
        // m_SrcMateIdx/T + m_DstMateIdx/T (V432.1-Mate-Kontinuitaet). Nur der Sankey-Treiber
        // patchte diese Felder; seit V442.1 blieben sie auf den TryAddBand-Defaults, alle
        // Konsumenten (Pass 3, EmitRibbon/EmitPulses) sind in V442.13 geschnitten.
        // m_MouthSpdEnd (unten) LEBT: der Loft-Treiber setzt es als Ziel-Arm-Farbe.
        // V435.0 (FARB-WURZELFIX, Zessons-Test V434.3 "weisse Blaetter"): Ziel-Arm-Speed des
        // Collectors (BlendSpeedVolume ueber die SUMMEN aller ankommenden Stroeme, Phase C —
        // der Wert wurde bisher verworfen). Pass 3 faerbt das Collector-ENDE damit in der
        // Ziel-Arm-Farbe statt der Relations-Blaesse (Einzel-Lane-Normierung liess jede
        // Teilbeziehung fast weiss ausbluten -> Adern "loesten sich" in Kreuzungen auf).
        // V437.0: [SICHER] der V435.0-Konsument FEHLTE (Feld wurde geschrieben, nie gelesen) —
        // jetzt nachgeruestet (Pass 3, W3-U3-gespiegelt) UND der Set-Punkt mode-aware durch
        // ComputeArmSourceGoodness (Name historisch — traegt den GOODNESS-Wert des Ziel-Arms,
        // im Verkehrsmenge-Modus also Volumen, nicht Speed; -1 = kein Wert/kein Collector).
        public float m_MouthSpdEnd;
        // V442.0 (MOUTH-LOFT): Spiegel der FlowRiverInstance-Loft-Felder (Semantik s. dort).
        // Gesetzt NUR vom Loft-Treiber (EmitLoftBands, Last-Index-Patch nach TryAddBand);
        // alle anderen Emissionspfade lassen die TryAddBand-Defaults (m_IsLoft=false) stehen.
        public bool m_IsLoft;
        public float3 m_LoftSrcAnchor;
        public float3 m_LoftDstAnchor;
        public float3 m_LoftSrcTan;
        public float3 m_LoftDstTan;
        public float m_LoftSrcWidth;
        public float m_LoftDstWidth;
        public float2 m_LoftSrcSlot;
        public float2 m_LoftDstSlot;
    }

    // V427.16: Akku einer Fahrtbeziehung (Quell-Arm -> Ziel-Arm) fuer die Connector-Buendelung.
    // Lebt NUR in Temp-Arrays innerhalb von ProcessNode; NativeArray-default = korrekt genullt,
    // KEIN Objekt-Initializer noetig (auf Klassenebene, damit der Init-Checker sauber prueft).
    private struct ConnGroup
    {
        public float4 m_Duration;
        public float4 m_Distance;
        public float3 m_A;
        public float3 m_B;
        public float3 m_C;
        public float3 m_D;
        public float m_Length;
        public int m_Count;
        public bool m_HasFlow; // V427.18: mind. eine Gruppen-Lane hat echte LaneFlow-Daten (sonst Neutral-Bridge in Pass 3)
    }

    // V427.19: PathNode+Arm-Index-Eintrag fuer die TOPOLOGISCHE Connector-Zuordnung (echte Lane-Enden
    // statt Anker-Zentroid-Raten). Lebt NUR in Temp-Listen innerhalb von ProcessNode. Muster
    // NodeUtils.cs:292-327: eine Connector-Lane gehoert zum Quell-Arm, dessen Edge-Lane connectorLane.
    // m_StartNode matcht (BEIDE Edge-Lane-Seiten m_StartNode/m_EndNode werden eingetragen), zum Ziel-
    // Arm ueber connectorLane.m_EndNode. PathNode = blittabler ulong-SearchKey -> Burst-safe.
    private struct PathNodeArm
    {
        public Game.Pathfind.PathNode m_PathNode;
        public int m_ArmIndex;
    }

    // V427.7: Ziel-Hotspot-Instanz — entity-frei wie FlowRiverInstance (Frame-N+1-Sicherheit).
    // V442.32: EIN Stueck der GW-Wellenlinie (Bauzeit, entity-frei — Frame-N+1-Sicherheit wie
    // FlowRiverInstance). m_Curve laeuft in Emissions-Richtung; die Wellenphase ist
    // phi(s) = k * (m_Anchor + m_Dir * s) - omega * t (s = Bogenlaenge ab m_Curve.a); m_Dir = +-1 und
    // m_Anchor werden nach dem Bau per Ketten-Traversal so gesetzt, dass Phase UND Laufrichtung an
    // jedem gemeinsamen Endpunkt zweier Segmente stetig sind (s. AssignGreenWaveAnchors).
    private struct GwSegment
    {
        public Bezier4x3 m_Curve;
        public float m_Length;
        public float m_HalfWidth;  // Strassen-Halbbreite (Amplituden-Bezug), Welt-Meter
        public float m_Anchor;
        public float m_Dir;
        // V443.38 (RICHTUNGSANZEIGE, GW-Dashboard): gewuenschte Laufrichtung aus den SYNC-OFFSETS —
        // +1 = Welle laeuft a->d, -1 = d->a, 0 = keine Aussage (gleiche Offsets / 0s-Korridor /
        // ampelloser Zwischen-Node ohne Hint). Quelle: Offset der per Ketten-Walk erreichten Ampel an
        // beiden Enden (RiverIterator.GwEdgeGroup); die Welle laeuft vom kleineren zum groesseren
        // Offset (Referenz 0s => steigende Offsets = Fahrtrichtung der gruenen Welle). Konsument:
        // AssignGreenWaveAnchors (Wurzel-Richtung + Ketten-Konflikte); EmitGreenWaveLine liest nur m_Dir.
        public float m_DirHint;
        // V443.46: Stern-Segment-Flag — Segmente die von einem Arm zum Node-Center laufen (>=3-Arm-
        // Kreuzungen, RiverIterator Z1717). EmitGreenWaveLine tapert die Amplitude zum Center (t=1)
        // hin auf 0, damit die Welle am Knotenpunkt visuell "einlaeuft" statt mit voller Auslenkung
        // auf andere Arme zu prallen. Fuer Edge-Segmente und 2-Arm-Lofts: false.
        public bool m_IsNodeLink;
        // V443.55: Sync-Gruppen-ID des Segments. Im Dashboard-Modus nur die SELEKTIERTE
        // Gruppe rendern (PulseBuildJob.m_GwFilterGroupId). 0 = unbekannt (Fallback: rendern).
        public uint m_GroupId;
    }

    private struct HotspotInstance
    {
        public float3 m_Position;  // Kern: masse²-gewichteter Schwerpunkt XZ + Hoehe (V442.28 — dominante Zellen ziehen den Kern, gleichmaessige Gebiete bleiben mittig)
        public float m_Weight01;   // Cluster-Gewicht relativ zum staerksten Hotspot
        public float m_Radius;     // V442.19: Welt-Meter — V442.28: MAXIMUM des Profils (Bulge-Suchfenster, Log, Fallback-Kreis; V442.29: Hysterese-Referenz + Union-Vorfilter)
        // V442.28: GEBIETS-HUELLE — HOTSPOT_SECTORS Radien (Welt-Meter) je Richtungssektor,
        // Sektor s deckt [s, s+1) x 360°/SECTORS, Wert gilt fuer die Sektor-MITTE; Konsumenten
        // interpolieren per HotspotProfileAt. Fern dominiert der Bildschirm-Mindestradius
        // (smooth-max in HotspotOuterR) => Kreis; nah ist es die Huelle der Ziel-Bebauung.
        // FixedList128Bytes<float> traegt bis 31 floats (V442.29: 24 genutzt), blittable, im
        // Projekt etabliert (History-Ringpuffer). Der DrawJob-Fallback liest das Profil NICHT.
        public FixedList128Bytes<float> m_Profile;
        // V442.24: gerichtete Zufahrts-Beulen (xy = Richtung XZ normiert, z = Amplitude
        // 0..BULGE_AMP_MAX, w = frei). z=0 = keine Beule. Der DrawJob-Fallback liest sie
        // bewusst NICHT (Notnagel bleibt stumpfer Kreis).
        public float4 m_BulgeA;
        public float4 m_BulgeB;
    }

    // V442.28: Profil-Interpolation — EINE Formel-Quelle fuer Mesh (EmitHotspot) und Overlap-
    // Merge (AggregateJob). Winkel-Konvention wie EmitHotspot: ang = atan2(z, x), Punkt =
    // center + (cos*r, 0, sin*r). Cosinus-Interpolation zwischen Sektor-Mitten (weich, C1).
    private static float HotspotProfileAt(in FixedList128Bytes<float> prof, float ang)
    {
        float step = 2f * math.PI / HOTSPOT_SECTORS;
        float f = ang / step - 0.5f;
        int s0 = (int)math.floor(f);
        float frac = f - s0;
        int i0 = ((s0 % HOTSPOT_SECTORS) + HOTSPOT_SECTORS) % HOTSPOT_SECTORS;
        int i1 = (i0 + 1) % HOTSPOT_SECTORS;
        float t = 0.5f - 0.5f * math.cos(frac * math.PI);
        return math.lerp(prof[i0], prof[i1], t);
    }

    // (V442.28 HotspotReachAlong — Strahl-Reichweite fuer die Merge-Profil-Union — ist mit dem
    // Merge-Rueckbau V442.29 entfallen; der einzige Aufrufer war der Overlap-Merge.)

    // V442.29: GEZEICHNETER Aussenradius einer Wolke in Richtung ang — EINE Formel-Quelle fuer
    // EmitHotspot (Ringe 2-4) und den Union-Test (Punkt in fremder Huelle?). Smooth-max
    // (V442.21) aus Welt-Huelle und Bildschirm-Mindestradius (gewichts-proportional 18..30
    // Einheiten x Zoom-Skala): fern Kreis, nah Huelle, dazwischen sanfter Bogen statt Knick.
    private static float HotspotOuterR(in HotspotInstance h, float ang, float zoomScale)
    {
        return HotspotSmoothMax(HotspotProfileAt(h.m_Profile, ang), h.m_Weight01, zoomScale);
    }

    // V442.29: der Smooth-max selbst (V442.21-Formel) — auch fuer den Profil-MINIMAL-Radius
    // (Kern-Bemessung) und den Profil-MAXIMAL-Radius (Segment-Zahl) nutzbar, ohne die
    // Interpolation zu bemuehen. Monoton in worldR => min/max ueber die Sektoren duerfen
    // VOR dem Smooth-max gebildet werden.
    private static float HotspotSmoothMax(float worldR, float weight01, float zoomScale)
    {
        float screenMinR = (18f + 12f * weight01) * zoomScale;
        float eps = screenMinR * 0.2f; // Uebergangsbreite ~20% des Mindestradius
        float diff = worldR - screenMinR;
        return 0.5f * (worldR + screenMinR + math.sqrt(diff * diff + eps * eps));
    }

    private OverlayRenderSystem m_OverlayRenderSystem;
    private Game.Net.SearchSystem m_SearchSystem;
    private CameraUpdateSystem m_CameraUpdateSystem;
    private TimeSystem m_TimeSystem;
    private SimulationSystem m_SimulationSystem;
    private VehicleSampleSystem m_VehicleSampleSystem; // V427.7: EdgeStats (Durchgang) + DestGrid (Hotspots)
    private TerrainSystem m_TerrainSystem; // V427.13b (Dev-Review B1): Terrain-relative Kamerahoehe
    // V442.10 (Zessons [5], Infoview-Grau-State): ToolSystem-Referenz + der eigene TTE-Infoview.
    // Der Prefab (Infoview + neutraler Marker-Infomode mit MarkerType.None — aktiviert das Grau,
    // markiert aber NICHTS, verifiziert an MarkerCreateSystem.GetMarkerType: None ist dort der
    // Nicht-Treffer-Default) wird lazy in EnsureFlowInfoview() erzeugt und im PrefabSystem
    // registriert. Managed Referenzen — NUR Main-Thread (nie in Jobs, N27-Klasse).
    private Game.Tools.ToolSystem m_ToolSystem;
    private UI.UISystem m_UISystem; // V443.55: GW-Gruppen-Filter fuers Dashboard
    private Game.Prefabs.InfoviewPrefab m_FlowInfoview;
    private bool m_FlowInfoviewFailed;    // einmaliger Fehler-Latch (kein Retry-Spam ins Log)
    private bool m_FlowInfoviewAnnounced; // V442.12: Einmal-Log beim ersten erfolgreichen Grau-Set (Beobachtbarkeit des isValid-Uebergangs)
    // V442.17 (Zessons Testrunde 6, [2] Infoview-Fensterchen): Der User hat UNSER Infoview per
    // X-Button geschlossen -> das Re-Apply in OnUpdate pausiert, sonst setzte es das Infoview im
    // naechsten Frame zurueck und das Panel respawnte endlos (der User waere im Grau gefangen).
    // Damit ist das Vanilla-Fensterchen der ehrliche ZWEI-WEGE-SCHALTER des Grau-Modus:
    // X = Grau aus (Baender bleiben!), Panel-Klick auf VERKEHRSFLUSS (TTE) = Grau wieder an
    // (setzt den Merker im Event-Handler zurueck). Feature-Neustart/Load resetten in
    // OnStartRunning — jeder frische Start beginnt mit Grau.
    private bool m_FlowInfoviewUserClosed;
    // V442.18: Referenz auf den neutralen Infomode — noetig, um im EventInfomodesChanged-Handler
    // per IsInfomodeActive zu pruefen, ob der User die Checkbox im Fensterchen abgehakt hat.
    private Game.Prefabs.MarkerInfomodePrefab m_FlowInfomode;

    private ComponentLookup<Road> m_RoadLookup;
    private ComponentLookup<Curve> m_CurveLookup;
    private ComponentLookup<Composition> m_CompositionLookup;
    private ComponentLookup<NetCompositionData> m_PrefabCompositionData;
    // V441.36 (ECHTE SPURBREITEN statt geratener Nominalbreite): Lane -> PrefabRef -> NetLaneData.
    // m_Width ist die VOLLE Spurbreite in Metern [SICHER, Decomp: LaneSystem.cs:763 nutzt
    // m_Width*0.5 als Radius, LaneOverlapSystem.cs:1167 *0.4, LaneSystem.cs:1964 *4/3 fuer
    // Lane-Abstaende]. Zwingend noetig, weil TTE neben RoadBuilder laeuft: dort sind Spurbreiten
    // frei definierbar, eine feste Nominalbreite ist fuer einen Teil der ~200k User schlicht falsch.
    private ComponentLookup<Game.Prefabs.PrefabRef> m_PrefabRefLookup;
    private ComponentLookup<Game.Prefabs.NetLaneData> m_NetLaneDataLookup;
    private ComponentLookup<Deleted> m_DeletedLookup;
    private ComponentLookup<Temp> m_TempLookup;
    private ComponentLookup<Game.Net.Pollution> m_PollutionLookup; // V427.4: Feature 1 (Pollution-ColorMode)
    private ComponentLookup<Edge> m_EdgeLookup; // V427.4: Feature 3 (Green-Wave-Overlay); V427.6: auch Node-Glaettung
    private ComponentLookup<Game.Net.EdgeGeometry> m_EdgeGeometryLookup; // V442.32: Strassenmitte der GW-Wellenlinie (Node-Grenze bis Node-Grenze)
    private ComponentLookup<CustomTrafficLights> m_CustomTrafficLightsLookup; // V427.4: Feature 3
    // V427.6: per-Lane-Aggregation (gerichtete Baender — Guide §6½-Datenkette)
    private BufferLookup<Game.Net.SubLane> m_SubLaneLookup;
    private ComponentLookup<EdgeLane> m_EdgeLaneLookup;
    private ComponentLookup<MasterLane> m_MasterLaneLookup;
    private ComponentLookup<LaneFlow> m_LaneFlowLookup;
    // V427.9: Kreuzungs-Split (Recon-Belege: Node-SubLanes LaneSystem.cs:810-834; NodeLane = EdgeLane-
    // Pendant NetLanePrefab.cs:56; Elevation-Check LaneSystem.cs:2149ff)
    private ComponentLookup<Game.Net.Node> m_NodeLookup;
    private ComponentLookup<Game.Net.NodeLane> m_NodeLaneLookup;
    private ComponentLookup<Game.Net.Elevation> m_ElevationLookup;
    private ComponentLookup<Game.Net.CarLane> m_CarLaneLookup; // V427.11: Luecken-Fallback (Kfz ohne LaneFlow)
    private BufferLookup<Game.Net.ConnectedEdge> m_ConnectedEdgeLookup; // V427.16: Konfluenz (Arm-Zuordnung am Node)
    private ComponentLookup<Game.Net.Lane> m_LaneLookup; // V427.19: echte Lane-Topologie (PathNode-Match statt Zentroid-Raten) fuer Connector-Zuordnung

    private EntityQuery m_NetChangedQuery;
    private NativeList<FlowRiverInstance> m_Cache;
    // V442.7 (Zessons [7]): m_GhostCache entfernt (Vergleich/Ghost-Rueckbau).
    private NativeList<HotspotInstance> m_HotspotCache; // V427.7: Option C — Ziel-Hotspots (vom AggregateFlowJob befuellt)
    // V441.0 (HICKUP-FIX, Double-Buffer): AggregateFlowJob schreibt in die BACK-Puffer, der
    // RibbonBuildJob baut daraus; Draw/Pulse lesen den FRONT (m_Cache/m_HotspotCache). Beim
    // Upload-Poll (Ribbon fertig) werden Front und Back GETAUSCHT — Mesh und Front-Cache sind
    // damit atomar aus DEMSELBEN Agg-Lauf (vorher divergierten sie 1+ Frames). Der eigentliche
    // Zweck: der jeden-Frame-DrawFlowJob (Overlay-Buffer-Writer, wird render-synchron completed)
    // haengt NICHT mehr an der teuren Agg->Ribbon-Kette — der Rebuild-Frame-Hickup beim
    // Schwenken/Zoomen (Zessons-Test V440.2, Punkt 4) entfaellt strukturell.
    private NativeList<FlowRiverInstance> m_CacheBack;
    private NativeList<HotspotInstance> m_HotspotCacheBack;
    private NativeList<GwSegment> m_GwCache;     // V442.32: FRONT — Puls-/Draw-Job lesen [ReadOnly]
    private NativeList<GwSegment> m_GwCacheBack; // V442.32: BACK — Agg-Job schreibt
    private uint m_GwFilterGroupId;             // V443.55: vom Dashboard — 0 = alle, >0 = nur diese Gruppe
    // V442.29 (Audit C1, Herleitung an HOTSPOT_RECOMPUTE_S): Recompute-Gate der Ziel-Hotspots —
    // letzte gesehene Sample-Generation + Zeitstempel des letzten ECHTEN Cluster-Laufs. Der
    // Agg-Job bekommt m_HotspotRecompute by-value; bei false kopiert er den vorigen Front-
    // Stand (m_HotspotCache, [ReadOnly] als m_HotspotPrev) in den Back. Zwei Leser (Pulse/Draw
    // + Agg) auf demselben Front sind fuer die Job-Safety zulaessig; der Front wird erst beim
    // Swap NACH Agg-Complete zum Back.
    // V442.30 (Zessons [4], USER-KOMMUNIKATION): Zustand der Ziel-Hotspots fuer das Panel —
    // "warum sehe ich nichts?" wird beantwortet statt geraten: 0 = aus, 1 = SAMMELT (Toggle an,
    // aber noch kein Grid-Stand — Kaltstart/Pause: das Sampling friert P1-konform ein),
    // 2 = LIVE mit n Wolken, 3 = Grid gefuellt, aber KEIN Cluster signifikant (Ziele gleich-
    // verteilt: ehrlich "keine Haeufung" statt stiller Leere). Gelesen in GetFlowRiversStateJson;
    // gepusht EVENT-GETRIEBEN nach dem Double-Buffer-Swap, nur wenn sich Zustand oder Zahl
    // aendert (<= 1 Push je Recompute ~2s; bei Pause keine Recomputes => kein Push; N24).
    // Der DATEN-Teil (Wolkenzahl, Grid belegt?) wird im Swap-Block aus Front-Cache + Diag-Slot 105
    // gelesen — dort ist der Agg completed (dasselbe Sicherheitsargument wie die Hotspot-Logzeile)
    // — und in zwei Main-Thread-Feldern GECACHT; der Getter HotspotState liest NUR diese Felder
    // plus die Toggles. Grund (Selbst-Review V442.30): ein Trigger-Handler kann den Getter zu
    // jedem Zeitpunkt rufen, auch unter laufendem Agg — ein Read auf m_DiagStats waere dort ein
    // Main-Thread-Read unter Job-Write (harmlos fuer ein int, aber Bugklasse E1-1 im Geist).
    private int m_HotspotDataState = 1;   // 1 sammelt, 2 live, 3 keine Haeufung (Daten-Teil, s.o.)
    private int m_HotspotDataCount;       // Wolken des letzten fertigen Laufs (nur bei 2 > 0)
    private bool m_HotspotDataCapped;     // V442.31: mehr signifikante Gebiete akzeptiert als gezeichnet (Slot 140 > Wolkenzahl) => Badge "n+"
    private int m_LastPushedHotspotState = -1;
    private int m_LastPushedHotspotCount = -1;
    private bool m_LastPushedHotspotCapped;
    private int m_GwDataState = 1;       // V442.34: 1 rechnet, 2 Korridore, 3 keine im Ausschnitt (Daten-Teil, im Swap-Block gesetzt)
    private int m_LastPushedGwState = -1; // V442.34: -1 = naechster Push geht sicher raus
    private int m_LastHotspotGen = int.MinValue;
    private long m_LastHotspotComputeTicks;
    private int m_HotspotRecomputes; // Log-Kennzahl Laeufe= (kumulativ je Stadt; Reset in OnGamePreload, V451.0 B-5)
    // V427.22 (P4) + V427.23b + V427.26 (P3, Q2-Bereinigung): Diagnose-Netz — [0]=Nodes uebersprungen
    // (C2-Budget-Guard), [1]=Connector-Lanes ohne Arm-Zuordnung (Exact+Fallback beide fehlgeschlagen),
    // [2]=Fahrtbeziehungen durch U-Turn-Guard verworfen, [3]=Extrem-Trimm (V427.23b), [4..6]=Hermite-
    // Fallback-Gruende (Arm-Tangente ungueltig / Anker-Distanz / NaN-Kontrollpunkte, V427.26 P3),
    // [7]=Edge-Budget-Drop (V427.23b). Persistenter 8-Element-Container (Muster m_Cache) — RiverIterator
    // ist Execute()-lokal und ueberlebt den Job-Schedule-Uebergang nicht; der AggregateFlowJob kopiert
    // am Ende von Execute() hinein.
    private NativeArray<int> m_DiagStats;
    // V441.5 (ADAPTIVE POLLUTION-NORM, s. Konstanten-Kommentar): [0] = EMA-geglaettetes
    // pollutionPerMeter-Maximum des letzten Agg-Laufs im Pollution-Modus (0 = unkalibriert).
    // Vom AggregateFlowJob geschrieben, main-thread als by-value-Input des naechsten Laufs
    // gelesen (sicher: Ein-Rebuild-in-Flight-Gate garantiert completed Agg beim Gate-Durchlauf).
    private NativeArray<float> m_PollutionNormState;
    // V441.29: m_VolumeNormState (V441.25 Option C) entfiel — kein adaptiver Volumen-Kanal mehr,
    // also kein persistenter Container, kein OnGamePreload-Reset, kein Dispose-Pfad. Weniger
    // Zustand ist hier auch weniger Fehlerflaeche: der Reset-Pfad war eine der Stellen, an denen
    // ein vergessener Zweig eine Stadt auf einer fremden Skala haette zeichnen lassen.
    // V441.26 (VANILLA-ABLEITUNG, Zessons: "wenn wir belastbare Werte aus dem Vanilla haben,
    // muessen wir diese doch nur abstrahieren"): Das Spiel traegt seine EIGENE Saettigungs-
    // schwelle fuer den TrafficVolume-Infoview als ECS-Komponente — InfoviewNetStatusData
    // mit m_Type == NetStatusType.TrafficVolume und m_Range (Bounds1, min/max).
    // HERLEITUNG DER UMRECHNUNG (am Decomp nachgerechnet, NetColorSystem.cs:456-460):
    //   Vanilla bildet   status = mean_buckets( sqrt(distanceFwd * 16/3) )  und saettigt bei
    //   status == m_Range.max, also  distanceFwd_sat = max^2 * 3/16.
    //   Wir bilden       loadPerLane = (distanceFwd / n) * 8/3
    //   => loadPerLane_sat = max^2 * 3/16 * 8/3 / n = max^2 / (2n)
    // Die Spurzahl n bleibt eine Annahme, weil Vanilla PRO RICHTUNG normiert und wir PRO SPUR:
    // wir setzen die haeufigste Richtung (2 Spuren) an, also Norm = max^2 / 4.
    // BEI FREIER FAHRT ist das exakt Vanillas Durchsatz-Saettigung; da unsere Groesse bei
    // Stockung DARUEBER hinauslaeuft (duration > distance), bedeutet "ueber der Norm" genau
    // das, was es soll: der Abschnitt traegt mehr, als er fluessig bewaeltigt.
    private EntityQuery m_NetStatusQuery;
    private float m_VanillaVolumeNorm = -1f; // <0 = noch nicht gelesen; 0 = nicht gefunden
    // V441.5b (Flaechencheck-NIEDRIG): Erst-Kalibrierungs-Nachlauf — der ERSTE Pollution-Lauf
    // ist unkalibriert-gruen; ohne Trigger (PAUSE + ruhende Kamera) bliebe er es. Das Flag
    // merkt "beim Schedule war die Norm 0" und erzwingt nach der Kalibrierung EINEN Rebuild.
    private bool m_PollutionNormWasUncalibrated;
    // V441.29: m_VolumeNormWasUncalibrated entfiel mit der adaptiven Norm — der feste Anker ist
    // ab dem ersten Frame kalibriert (EnsureVanillaVolumeNorm laeuft vor dem Schedule), es gibt
    // keinen "unkalibrierten Erstlauf" mehr, den ein Nachlauf-Rebuild einholen muesste.

    // Gate-State (Guide Schritt 3 + P1)
    private int m_FrameCounter;
    private float3 m_LastAggCamPos;
    private bool m_ForceRebuild = true;
    private uint m_LastSimFrame;
    private JobHandle m_JobChain;
    // V442.7 (Zessons [7]): m_GhostWriteHandle (V441.0) entfernt — mit dem SnapshotFlowJob ist der
    // einzige Ghost-Writer weg; Draw/Ribbon haben keinen Ghost-Strang mehr, an dem sie haengen muessten.
    // V441.0: akkumulierte Handles ALLER Front-Leser (Draw/Pulse). Der naechste Agg-Lauf
    // (schreibt den heutigen Back = den Front von vor dem letzten Swap) haengt hieran — damit ist
    // JEDER je geschedulte Leser strukturell vor JEDEM spaeteren Write abgedeckt, unabhaengig von
    // ECS-Interna der base.Dependency-Persistenz. Completed-Anteile kollabieren engine-seitig,
    // die Kette waechst nicht (Muster SearchSystem.AddNetSearchTreeReader).
    private JobHandle m_FrontReadHandle;

    // V442.7 (Zessons [7]): Ghost-State-Flags (m_GhostActive/m_HasSnapshot/m_SnapshotRequested) entfernt.
    private float m_ScrollTime; // V427.6: Scroll-Phase (Sekunden, main-thread akkumuliert; Wrap s.u.)
    private float m_PulseEnableAge; // V442.5: Sekunden seit Boot-Sichtbarkeit (Staffel-Aufbau; 0 solange unsichtbar)
    private float m_PulseHiddenAge; // V442.14: Sekunden seit die Boote UNSICHTBAR wurden (Karenz, s. Uhr in OnUpdate)
    private bool m_LodConnectorsVisible = true; // V427.13b (B4): LOD-Hysterese gegen Schwellen-Ploppen
    // V442.7 (Zessons [7]): m_LastFocusDist/LastFocusDist (V441.14) entfernt — der einzige
    // Konsument war der FlowTraceDrawSystem (Fluss-Spur-Rueckbau).
    private bool m_LodStreaksVisible = true;
    private bool m_RibbonLodVisible = true;     // V428.2: eigenes Ribbon-Tier (B4-Hysterese-Muster)
    private float m_LastAggFocusDist;           // V428.2: Zoom-Delta-Trigger (Zessons-GO) — Breiten-Bake frisch halten

    // V428.0 (RIBBON Stufe 1): Geometrie-Puffer (persistent, vom RibbonBuildJob geschrieben,
    // main-thread nach IsCompleted-Poll hochgeladen — kein Stall), Upload-Buchhaltung, System-Ref.
    private FlowRibbonRenderSystem m_RibbonSystem;
    private NativeList<float3> m_RibbonVerts;
    private NativeList<int> m_RibbonIndices;
    private NativeList<Color32> m_RibbonColors;
    private JobHandle m_RibbonHandle;
    private bool m_RibbonDirty;            // Rebuild geplant, Upload steht aus
    private bool m_RibbonPendingBuilt;     // wurde der anstehende Rebuild MIT Ribbon-Inhalt gebaut?
    private bool m_RibbonHasMesh;          // aktuell hochgeladenes Mesh hat Inhalt
    private int m_RibbonVertCount;         // fuer die Stats-Zeile (beim Upload gecacht)
    // V428.0 (GOVERNOR, Zessons E7): Frame-Zeit-EMA (RENDER-Frames) + Stufen-Leiter mit Dwell.
    private float m_FrameTimeEmaMs = 16f;
    private int m_GovernorTier;
    private int m_FramesSinceRebuild;  // V440.1 (P3-REBUILD): Kamera-Trigger-Drossel ab Tier>=2
    private int m_PulseFrameCounter;   // V440.1 (P1-H4): Pulse-Frequenz-Gate ab Tier>=2
    private float m_GovernorLastChange;
    // V429.1 (Boote+Ghost ins Mesh): Puls-Puffer (jeden Frame vom PulseBuildJob neu gebaut,
    // 1-Frame-Latenz beim Upload — nie ein Main-Thread-Stall) + Ghost-Buchhaltung.
    private NativeList<float3> m_PulseVerts;
    private NativeList<int> m_PulseIndices;
    private NativeList<Color32> m_PulseColors;
    private NativeArray<float3> m_RibbonBounds; // V440.2 (P3): Job-AABB [min,max]
    // V441.21: Mesh-seitige Erhebungen des RibbonBuildJob (Budget-Klemme, Faecher-Wirksamkeit,
    // Breiten-Clamps, Naht-Quote). Lese-Sicherheit wie m_DiagStats: die Stats-Zeile laeuft im
    // Rebuild-Gate, das !m_RibbonDirty verlangt — und dieses Flag faellt erst NACH
    // m_RibbonHandle.Complete(). Der Vor-Lauf ist dort also nachweislich fertig.
    private NativeArray<int> m_RibbonDiag;
    // V441.22 (PERF-MESSUNG statt Schaetzung): Wanduhr-Zeiten der teuren Stellen. Sie
    // entscheiden zwei Fragen, die ich sonst nur ueberschlagen koennte: (1) lohnt der
    // interleaved Mesh-Upload (= ist die MAIN-THREAD-Upload-Zeit spuerbar?) und (2) wie teuer
    // ist die Rebuild-Kette insgesamt.
    // V441.38 [KOMMENTAR-KORREKTUR, nachgerechnet]: hier stand "~180k pow-Aufrufe der sRGB-
    // Linearisierung". Das ist um rund Faktor 3 zu hoch und lenkte die Perf-Diagnose auf den
    // falschen Posten. Nachrechnung an der echten Stelle (MeshJobs.cs:927-929, 3 pow je
    // QUERSCHNITT — vier Vertices teilen sich eine Farbe): bei den real geloggten ~72k Ribbon-
    // Vertices sind das 72k/4 = 18k Querschnitte * 3 = ~54k pow (~0,6ms), bei abgeschaltetem
    // Saum (Tier>=3, dann 2 Vertices je Querschnitt) hoechstens ~108k. Gemessen gegen
    // Rebuild=44ms sind das ~1,4% — die sRGB-Wandlung ist NICHT der teure Teil der Kette.
    // Stopwatch-Ticks sind main-thread und billig (~25ns); gemessen wird immer, geloggt gated.
    private long m_RebuildStartTicks;   // Zeitstempel beim Schedule der Agg->Ribbon-Kette
    private float m_LastRebuildMs;      // Schedule -> "fertig erkannt" (inkl. Wartezeit auf den Worker)
    // V441.38 (PERF-RUN, die fehlende Bezugsgroesse): m_LastRebuildMs ist WANDUHR und wird nur
    // einmal pro Frame gepollt (IsCompleted-Gate) — die Zahl enthaelt also Frame-Quantisierung
    // und Worker-Wartezeit und kann NICHT als "44ms CPU-Arbeit" gelesen werden. Genau diese
    // Fehllesung stand kurz davor, eine Parallelisierung der Job-Kette zu begruenden. Der
    // Frame-Zaehler trennt die beiden Faelle deterministisch: viele Frames + hohe ms = die
    // Kette WARTET (Worker belegt/verdraengt, Umbau der Kette braechte wenig); 1 Frame + hohe
    // ms = echte Rechenzeit (dann lohnt der Umbau). Kostet ein int-Inkrement pro Frame.
    // V442.37-Praezisierung (Testrunde 16, [SICHER]): "1 Frame + ms ueber der Framezeit" heisst
    // konkret, dass der FRAME auf die Job-Dauer GEDEHNT wurde — Sim-Writer auf gelesene Komponenten
    // und Structural Changes erzwingen das Complete eines Jobs an base.Dependency noch im selben
    // Frame (Agg=97ms/1F bei FrameEma 57 => FrameMax 104). Genau dieser Befund fuehrte zum
    // AGG-SPLIT (Pass 1 parallel). Kennzahl danach: FrameMax darf nicht mehr mit Agg korrelieren.
    private int m_RebuildFrames;        // laufende Frame-Spanne der offenen Kette
    private int m_LastRebuildFrames;    // Spanne der zuletzt abgeholten Kette (Log)
    // V441.39 (VOLLERFASSUNG, Zessons-Auftrag "wissen, was jede Aktion kostet"):
    // ---- (a) PHASEN-TRENNUNG Agg vs Ribbon ----
    // Bisher war nur die GESAMTkette messbar. Die Kette besteht aber aus zwei sehr
    // unterschiedlichen Jobs: AggregateFlowJob (Datenerhebung + Lane-Sampling + Bezier-Fits,
    // haengt an der EDGE-Zahl) und RibbonBuildJob (Vertex-Bau, haengt am VERTEX-Budget). Ohne
    // Trennung ist jede Optimierung ein Ratespiel — man weiss nicht, welchen der beiden man
    // gerade verbessert. Der Agg-Handle wird dafuer als Feld gehalten und getrennt gepollt;
    // das ist NICHT blockierend (reines IsCompleted, kein Complete davor) und kostet nur den
    // Poll. Auswertung: AggMs = bis Agg fertig, RebuildMs = bis Ribbon fertig; die DIFFERENZ
    // ist die Ribbon-Phase.
    private JobHandle m_AggHandle;      // Kopie des Agg-Handles fuer die getrennte Messung
    private bool m_AggPhaseOpen;        // Agg laeuft und wurde noch nicht als fertig erkannt
    // V442.37 (AGG-SPLIT): Container + Phasen-Messung des parallelen Pass 1 (Design: workspace/2026-08-19/
    // V442_37_Agg_Split_Design.md). Stream: pro Rebuild NEU (foreachCount = CAND_CAP_MAX), Dispose main-thread
    // im Upload-Poll nach m_RibbonHandle.Complete() (Ein-in-Flight-Gate garantiert: kein zweiter Schedule
    // dazwischen) + IsCreated-Guards in OnDestroy/Schedule. Diag-Arrays: Item-Segmente (CAND_CAP_MAX x N).
    private NativeList<FlowCandidate> m_Candidates;
    private NativeStream m_Pass1Stream;
    private NativeArray<int> m_Pass1DiagInt;
    private NativeArray<float> m_Pass1DiagFlt;
    private int m_CandidateCap = CAND_CAP_START;
    private float m_CandYieldEma;       // 0 = noch keine Messung
    private int m_AggFrames;            // laufende Frame-Spanne der Agg-Phase
    private int m_LastAggFrames;        // Spanne der zuletzt erkannten Agg-Phase (Log)
    private float m_LastAggMs;          // Wanduhr Schedule -> Agg fertig erkannt
    // V442.38 (DIAGNOSE T17 — Zessons: "konkrete Zahlen statt Bilder; meine Workstation ist kein Massstab"):
    // (a) PHASEN-WANDUHR Collect/Iterate: V442.41 ENTFERNT — der Frame-Poll war strukturell blind (T17/T18: C=I=M
    //     alle 1F), die Stempel (e) liefern die echten Dauern. Agg/Rebuild-Wanduhr (ms/NF) bleibt als Frame-Spanne.
    // (b) FRAME-TOEPFE: unscaledDeltaTime misst den VORIGEN Frame. Drei Toepfe: Sched = der Frame, in dem die
    //     Kette geplant wurde (DORT stallte V442.36: der Frame wurde auf die Agg-Dauer gedehnt), Kette = weitere
    //     Frames mit offener Kette, Frei = alles andere. avg/max(n) je Topf. Stall-Beweis als Zahl: Sched-max
    //     ~ Frei-max => entkoppelt; Sched-max >> Frei-max => das Complete wird weiter erzwungen (dann P11).
    //     m_SchedFramePending wird im Schedule-Block gesetzt und im naechsten OnUpdate konsumiert;
    //     m_PrevFrameChainOpen = m_RibbonDirty am Ende des vorigen OnUpdate. Fenster-Reset mit FrameMax.
    // (c) PARALLELITAET: Batches je Worker-Thread-Index des letzten FlowIterateJob (s. Job-Kommentar).
    private bool m_SchedFramePending, m_PrevFrameChainOpen, m_UploadedThisFrame; // Upload-Frame zaehlt zur Kette (UploadRibbon steht separat)
    private float m_FrameSchedMax, m_FrameChainMax, m_FrameFreeMax;
    private double m_FrameSchedSum, m_FrameChainSum, m_FrameFreeSum;
    private int m_FrameSchedN, m_FrameChainN, m_FrameFreeN;
    // V442.43 (GOVERNOR AUF EIGENLAST, s. Konstanten-Kommentar GOV_OWN_*): Mess-State des Eigenlast-Schaetzers.
    // Alle Groessen sind Main-Thread-only und werden im Topf-Block am OnUpdate-Anfang (Vorframe-Messwert) bzw. am
    // Rumpf-Ende (updateMs) gefuettert; der Governor liest sie einen Frame spaeter — wie die Frame-EMA.
    private float m_OwnMainEmaMs;          // EMA des OnUpdate-Rumpfs je Frame (inkl. Ribbon-/Puls-Upload) = harte Main-Thread-Eigenlast
    private float m_OwnStallDiffEmaMs;     // EMA der gepaarten Differenz (Kette-Frame minus letzter Frei-Frame gleicher Klasse), geklemmt +-GOV_OWN_DIFF_CLAMP_MS
    private float m_OwnChainFracEma;       // EMA des Anteils Kette-Frames (Sched+Kette) an allen Frames — die Rueckkopplung des Takts
    private float m_LastOwnMainMs, m_LastOwnStallMs, m_LastOwnShare; // Stand der letzten Regler-Entscheidung (Perf-Zeile)
    private float m_PrevFrameUpdateMs;     // Rumpf-Zeit des Frames, dessen Dauer das naechste measuredMs liefert (Netto-Paarung, keine Upload-Doppelzaehlung)
    private readonly float[] m_OwnLastFreeMs = new float[2];    // letzter NETTO-Frei-Frame (Frame minus Rumpf) je Bewegungsklasse (0=still, 1=bewegt)
    private readonly int[] m_OwnLastFreeFrame = { -1, -1 };     // Frame-Nr. dieses Eintrags (-1 = noch keiner)
    private int m_OwnFrameNo;              // laufende Main-Thread-Frame-Nr. fuer das Paarungs-Alter
    private bool m_PrevFrameCamMoving;     // Bewegungsklasse des Frames, dessen Dauer das naechste measuredMs liefert (wie m_PrevFrameChainOpen)
    private float3 m_PrevFrameCamRef;      // (focusXZ.x, camPos.y, focusXZ.y) des vorigen OnUpdate
    private float m_PrevFrameFocusDist;
    private float m_FrameFreeMovMax;       // Diagnose-Topf "Frei-bewegt" (Teilmenge von Frei) — die faire Baseline fuer Kette-Frames im Log
    private double m_FrameFreeMovSum;
    private int m_FrameFreeMovN;
    private NativeArray<int> m_IterThreadBatches;
    private int m_LastIterThreads, m_LastIterBatches, m_LastIterMaxPerThread, m_LastIterMainBatches;
    private bool m_EnvLogged;           // Einmal-Zeile [FlowRivers-Env] je Prozess
    // (e) PHASEN-STEMPEL (s. PhaseStampJob): echte Zeitpunkte C/I/M/R relativ zu m_ChainStartTicks — unabhaengig vom
    //     Frame-Poll. NextUpd = Zeit bis zum naechsten OnUpdate-Start (die "Luft", in der die Kette frei laufen kann,
    //     bevor ein Sim-Writer/Structural Change das Merge-Complete erzwingen KANN). R < NextUpd => Kette war vor dem
    //     naechsten Frame fertig, nichts wurde erzwungen. Hochrechnung: Iterate-Dauer x (Worker_hier / Worker_dort).
    //     V442.41 (Logging-Clean-up): die Stempel-Jobs haengen NUR bei aktivem Debug-Logging in der Kette (vier
    //     managed Jobs je Rebuild waeren in Production reiner Diagnose-Overhead); ohne Debug werden die Handles
    //     direkt durchgereicht und die Stempel-Werte stehen auf 0 ("nicht gemessen"). m_LastScheduleVerbose sagt,
    //     ob der zuletzt geplante Lauf gestempelt wurde (Ein-in-Flight => im Poll ist es genau dieser Lauf).
    //     T18-Referenz (5950X/31 Worker, 271k-Stadt): C=4,6 I-C=2,6 M-I=2,2 R-M=19,6 ms, R=29 ms, 0/121 ueber NextUpd.
    // (f) RUMPF-ZERLEGUNG Log/Sched: V442.41 ENTFERNT — Frage beantwortet (T18: Log=8,0 ms bei Debug AN, Sched=0,13 ms;
    //     der T17-Sockel WAR das Debug-Logging). MainThread=avg/max traegt den Rumpf weiterhin.
    private NativeArray<long> m_PhaseStamps;   // 0=C 1=I 2=M 3=R
    private long m_ChainStartTicks;
    private float m_LastStampC, m_LastStampI, m_LastStampM, m_LastStampR, m_LastNextUpdateMs;
    // ---- (b) MAIN-THREAD-ZEIT von OnUpdate ----
    // Die Zahl, die bisher komplett fehlte — und ausgerechnet die, um die es bei "belastet es
    // den Main-Thread?" eigentlich geht. Gemessen wird der gesamte OnUpdate-Rumpf (Gates,
    // Governor, Job-Scheduling, Uploads). Max UND Mittel, weil ein einzelner Ausreisser ein
    // sichtbarer Ruckler ist, den ein guter Schnitt verdeckt (Lehre aus UploadPulseMax).
    private float m_UpdateMsMax;        // Spitze seit der letzten Log-Zeile
    private double m_UpdateMsSum;       // Summe fuer den Mittelwert (double: viele Frames)
    private int m_UpdateSamples;        // Zahl der gemessenen OnUpdate-Laeufe
    // ---- (c) REBUILD-AUSLOESER-HISTOGRAMM ----
    // Die Stats-Zeile zeigt den Ausloeser des GERADE laufenden Rebuilds — eine Momentaufnahme,
    // aus der sich die VERTEILUNG nicht ablesen laesst. Genau die entscheidet aber, ob ein
    // Geometrie-Cache/Round-Robin lohnt: Kamera- und Zoom-Rebuilds rechnen die komplette
    // Strassen-Geometrie neu, obwohl sich am NETZ nichts geaendert hat. Steht hier
    // "Kamera=1203 Netz=3", ist das die Antwort auf die Cache-Frage — ohne jede Schaetzung.
    // Kumulativ ueber die Session (NICHT pro Log-Zeile zurueckgesetzt: die Diag-Zeile laeuft im
    // Rebuild-Gate, ein Reset zeigte immer 1). Reset in OnGamePreload.
    private int m_TrigNet, m_TrigTimer, m_TrigCamera, m_TrigZoom, m_TrigForce;
    // V441.49 [FALLE, die das V441.47-Gate selbst erzeugt hat]: Die Diag-Zeile zeigt den Stand
    // des VORIGEN Laufs. Wird Debug-Logging erst zur Laufzeit eingeschaltet, lief jener Lauf
    // noch mit m_DiagVerbose == false — die gegateten Kennzahlen (FaecherSchraeg, FillDelta,
    // Naht-Raster) stehen dann auf 0. Ohne Hinweis liest sich das wie "der Fix greift nicht",
    // obwohl nur die Messung noch aus war. Genau die Fehlerklasse, die in dieser Session
    // mehrfach eine Runde gekostet hat, deshalb hier explizit markiert statt stillschweigend.
    // Haelt den Verbose-Zustand des Laufs, dessen Zahlen die naechste Zeile zeigt.
    private bool m_LastScheduleVerbose;
    // ---- (d) VERWORFENE REBUILD-WUENSCHE ----
    // Das V441.0-Gate "EIN-REBUILD-IN-FLIGHT" laesst keinen neuen Lauf starten, solange der
    // vorige nicht abgeholt ist. Das ist richtig so (sonst stapeln sich teure Ketten) — aber
    // WIE OFT es greift, war bisher komplett unsichtbar. Genau das ist der direkte Beweis fuer
    // "die Kette ist zu langsam fuer die Trigger-Rate": laeuft der Zaehler hoch, sieht der User
    // veraltete Baender, weil jeder zweite Wunsch verfaellt. Steht er bei 0, ist die Kette
    // schnell genug und eine Optimierung der Kette waere Arbeit ohne Wirkung.
    private int m_RebuildBlocked;
    // ---- (e) PULS-SKIPS ----
    // Das Governor-Frequenzgate (Tier>=2 jeder 2., Tier>=4 jeder 3. Frame) ueberspringt den
    // Puls-Bau. Der Effekt ist SICHTBAR (Boote bewegen sich sprunghafter), die Ursache bisher
    // nicht — im Log stand nur der Tier, nie wie oft er wirklich zugeschlagen hat.
    private int m_PulseSkips;
    // ---- (f) GOVERNOR-TIER-HISTOGRAMM + FRAME-SPITZE ----
    // "Governor=2" ist eine Momentaufnahme im Rebuild-Frame und sagt NICHTS darueber, wo das
    // System die meiste Zeit stand. Das ist die V441.16-Bugklasse in Diagnose-Form: dort klemmte
    // der Tier dauerhaft auf 3, und im Log sah es nach einem Einzelfall aus. Das Histogramm
    // zeigt die Verteilung ueber alle Frames — Dauerdrosselung wird damit unuebersehbar.
    // FrameMax ergaenzt die EMA: die glaettet Ruckler weg, genau die Ereignisse also, die der
    // User als Haenger wahrnimmt.
    private readonly int[] m_GovTierFrames = new int[GOV_MAX_TIER + 1];
    private float m_FrameMsMax;
    private float m_LastUploadMs;       // NUR der Ribbon-Mesh-Upload (echte Main-Thread-Zeit)
    private float m_PulseUploadMaxMs;   // Maximum der Puls-Uploads seit der letzten Log-Zeile (Spitzen zaehlen)
    private NativeArray<float3> m_PulseBounds;  // V440.2 (P3): Job-AABB [min,max]
    private JobHandle m_PulseHandle;
    private bool m_PulsePending;
    private bool m_PulseMeshHas;
    private int m_PulseVertCount; // V429.2b: Diagnose-Auge fuer die Stats-Zeile (Final-Pruefer #4)
    private int m_GwVertCount;    // V442.33: Verts der GW-Wellenlinie im letzten fertigen Puls-Job (aus m_PulseBounds[3], nach Complete gelesen)
    private float m_GwStretch = 1f; // V442.34: Raster-Streckfaktor des GW-Vert-Budgets im letzten Puls-Job (1 = Budget reichte)
    // V442.7 (Zessons [7]): m_RibbonPendingGhost/m_GhostInMesh/m_LastGhostActive entfernt (Ghost-Rueckbau).

    protected override void OnCreate()
    {
        base.OnCreate();

        m_OverlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();
        m_SearchSystem = World.GetOrCreateSystemManaged<Game.Net.SearchSystem>();
        m_CameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();
        m_TimeSystem = World.GetOrCreateSystemManaged<TimeSystem>();          // TimeFactors (GAP-02)
        m_SimulationSystem = World.GetOrCreateSystemManaged<SimulationSystem>(); // Pause-Erkennung (P1)
        m_VehicleSampleSystem = World.GetOrCreateSystemManaged<VehicleSampleSystem>(); // V427.7
        m_TerrainSystem = World.GetOrCreateSystemManaged<TerrainSystem>(); // V427.13b
        m_ToolSystem = World.GetOrCreateSystemManaged<Game.Tools.ToolSystem>(); // V442.10 (Zessons [5])
        // V443.56: m_UISystem NICHT in OnCreate holen — das triggert UISystem.OnCreate VOR
        // Mod.m_Settings (Z259 in Mod.cs), und SetupKeyBindings scheitert an null-Settings.
        // Stattdessen lazy: m_UISystem?.m_GwOverlayGroupId (Z3947) ist null-safe.
        // V442.12 (Abrundungs-Review, "erweitertes Problem"): ZWEI-WEGE-KOPPLUNG — klickt der
        // User UNSEREN Infoview im Vanilla-Panel an, waehrend Flow Rivers AUS ist, bekaeme er
        // nur Grau ohne Baender (halbes Feature). Der Handler schaltet das Feature dann ein
        // (der Settings-Setter uebernimmt Enabled + Options-Menue-Sync + Panel-Push). Er feuert
        // unabhaengig von Enabled — genau deshalb Event statt OnUpdate-Poll.
        m_ToolSystem.EventInfoviewChanged += OnInfoviewChanged;
        // V442.18 (Polish-Run Testrunde 6, Zessons "User nicht im Dunkeln lassen"): Die Checkbox
        // unseres Infomodes im aufgeklappten Infoview-Fensterchen ist ein ECHTER Schalter —
        // ohne diesen Handler waere sie ein Placebo (der Marker-Infomode tut nichts, das Grau
        // haengt am INFOVIEW): Haken raus haette sichtbar NICHTS bewirkt. Jetzt: Haken raus =
        // X-Aequivalent (Details am Handler).
        m_ToolSystem.EventInfomodesChanged += OnInfomodesChanged;

        m_RoadLookup = GetComponentLookup<Road>(true);
        m_CurveLookup = GetComponentLookup<Curve>(true);
        m_CompositionLookup = GetComponentLookup<Composition>(true);
        m_PrefabCompositionData = GetComponentLookup<NetCompositionData>(true);
        m_PrefabRefLookup = GetComponentLookup<Game.Prefabs.PrefabRef>(true);   // V441.36
        m_NetLaneDataLookup = GetComponentLookup<Game.Prefabs.NetLaneData>(true); // V441.36
        m_DeletedLookup = GetComponentLookup<Deleted>(true);
        m_TempLookup = GetComponentLookup<Temp>(true);
        m_PollutionLookup = GetComponentLookup<Game.Net.Pollution>(true); // V427.4
        m_EdgeLookup = GetComponentLookup<Edge>(true); // V427.4: Feature 3
        m_EdgeGeometryLookup = GetComponentLookup<Game.Net.EdgeGeometry>(true); // V442.32
        m_CustomTrafficLightsLookup = GetComponentLookup<CustomTrafficLights>(true); // V427.4: Feature 3
        m_SubLaneLookup = GetBufferLookup<Game.Net.SubLane>(true); // V427.6
        m_EdgeLaneLookup = GetComponentLookup<EdgeLane>(true); // V427.6
        m_MasterLaneLookup = GetComponentLookup<MasterLane>(true); // V427.6
        m_LaneFlowLookup = GetComponentLookup<LaneFlow>(true); // V427.6
        m_NodeLookup = GetComponentLookup<Game.Net.Node>(true); // V427.9
        m_NodeLaneLookup = GetComponentLookup<Game.Net.NodeLane>(true); // V427.9
        m_ElevationLookup = GetComponentLookup<Game.Net.Elevation>(true); // V427.9
        m_CarLaneLookup = GetComponentLookup<Game.Net.CarLane>(true); // V427.11
        m_ConnectedEdgeLookup = GetBufferLookup<Game.Net.ConnectedEdge>(true); // V427.16
        m_LaneLookup = GetComponentLookup<Game.Net.Lane>(true); // V427.19

        // Netz-Aenderungs-Gate — Spiegel von SearchSystem.m_UpdatedNetsQuery (R3-2; KEINE Version-API am SearchSystem!)
        m_NetChangedQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new ComponentType[] { ComponentType.ReadOnly<Edge>() },
            Any = new ComponentType[] { ComponentType.ReadOnly<Updated>(), ComponentType.ReadOnly<Deleted>() },
            None = new ComponentType[] { ComponentType.ReadOnly<Temp>() }
        });
        // V441.26: Vanillas Infoview-Skalen (Prefab-Entities, nach dem Laden vorhanden).
        m_NetStatusQuery = GetEntityQuery(ComponentType.ReadOnly<InfoviewNetStatusData>());

        m_Cache = new NativeList<FlowRiverInstance>(256, Allocator.Persistent);
        m_HotspotCache = new NativeList<HotspotInstance>(MAX_HOTSPOTS, Allocator.Persistent); // V427.7
        m_CacheBack = new NativeList<FlowRiverInstance>(256, Allocator.Persistent);              // V441.0: Double-Buffer
        m_HotspotCacheBack = new NativeList<HotspotInstance>(MAX_HOTSPOTS, Allocator.Persistent); // V441.0
        m_GwCache = new NativeList<GwSegment>(256, Allocator.Persistent);     // V442.32
        m_GwCacheBack = new NativeList<GwSegment>(256, Allocator.Persistent); // V442.32
        // V427.22 (P4) + V427.23b + V427.26 (P3): Diagnose-Netz-Zaehler (Fallback-Grund 3-fach aufgeschluesselt)
        // V441.21: 8 -> 16 — Slots 8/9 Lane-Teilstuecke, 10 Sankey-Degradation, 11..15 Rampen-Histogramm.
        // V441.23: 16 -> 18 — Slots 16/17 Lane-Geometrie-Pfad vs. Offset-Fallback (SS3-Fix).
        // V441.24: 18 -> 20 — Slots 18/19 FitCurve-Hebel vs. ArcLever-Fallback (B4).
        // V441.25: 20 -> 23 — Slots 20/21/22 Roh-Lastverteilung (Norm-Kalibrierung).
        // V441.29: 23 -> 25 — Slot 23 mittlere Last je Kapazitaet (das Maximum allein war blind),
        // Slot 24 Teilstueck-Fit-Pfad der Lane-Geometrie.
        // V441.30: 25 -> 29 — Slots 25..28 mittlere Last je Spurzahl-Klasse (1/2/3/4+).
        // V441.32: 29 -> 31 — Slot 29 Sankey-Spreizung, Slot 30 Mund/Arm-Breitenverhaeltnis.
        // V441.34: 31 -> 32 — Slot 31 Treffer am BAUZEIT-Breitendeckel (ADER_MAX).
        // V441.37: 32 -> 41 — Slots 32..40 Rampen-Histogramm mit 9 Stopps (11..15 damit frei).
        // V442.20 [KRITISCHER FIX, SICHER am Code belegt]: Groesse war 98 => gueltige Indizes
        // 0..97. AggregateJob.cs schreibt aber seit V442.15 m_DiagStats[98] (FitResid) — ein
        // Write EINEN int HINTER das Array-Ende, in einem BURST-Job. Im Editor faengt ihn der
        // Safety-Check, im ausgelieferten Spiel (Burst-AOT, Checks aus) NICHT: dort ist es ein
        // stiller Fremdspeicher-Write bei JEDEM Rebuild (der Zaehler laeuft immer, nur das
        // Logging ist debug-gated). Ursache war eine Wort-Falle im alten Kommentar: "98 war
        // seit V442.12 frei" meinte die Slot-BELEGUNG, nicht die Array-GROESSE. Jetzt 112 mit
        // Reserve; NEUE SLOTS IMMER GEGEN DIESE ZAHL PRUEFEN (Index < Groesse!).
        // V442.20: +99/100 (FitResid Summe cm + n => Mittel statt blankem Max, s. Log-Zeile).
        // V442.26: +102..107 (Hotspot-Beweiskette: 102=Ziele/Zyklus, 103=davon im Grid,
        // 104=davon Mieter-aufgeloest, 105=belegte Grid-Zellen, 106=Gesamt-Zielmasse,
        // 107=Rausch-Zellen im Einzugsgebiet, 108=gebildete Cluster [V442.27], 109=Form
        // min/max x100 [V442.28]) — Allokation dafuer 104 -> 112 (Index max 109 < 112).
        // V442.29: 110=Absorbiert, 111=Zugeordnet, 112=OC-Ziele (Sample) — Allokation 112 -> 120
        // (Index max 112 < 120; Regel DOKTRIN §6: Slot gegen ALLOKATION pruefen, nie nur Belegung).
        m_DiagStats = new NativeArray<int>(144, Allocator.Persistent); // V442.31 (Log-Rueckbau): von den V442.30-Kalib-Slots 115..142 lebt nur 140 (Akzeptiert, PRODUKTIV: Badge "n+"), 101/107/109/110/111/113/114 sind frei (Overlap/Rausch/Form/Absorbiert/Zugeordnet/Ketten/Capped ausgebaut); Allokation bleibt 144, jede Slot-Nutzung traegt "< Allokation 144" (V442.20-Regel) (V442.20-Regel: Slot gegen ALLOKATION pruefen, nie nur gegen die Belegung); V442.12: 97 = GW-Band-Zahl (Nudge-Slots 97-99 entfielen mit dem Nudge selbst); V442.8: +95/96 (Zickzack-Fang); V441.104: +93/94 (Lane-Diagnose: Abweichung synthetische<->Lane-Kurve Summe cm + n); V441.101: +89..92 (Slot-Mask-Abdeckung P hit/total, J hit/total); V441.95: +87/88 (Mouth-Map hit/miss); V441.92: +85/86 (Ankunfts-Breite: n + max Ueberschuss cm); V441.91: +84 (ExitMap-Miss mit belegter Nachbar-Zelle = ULP-Kipp-Kandidat); V441.88: +79..83 (Exit-Naht-Map hit/miss + Stufe max/avg/n); V441.86: +78 (Seiten-Vorhalte max, Welt-cm); V441.76: +74..77 (Join-Seiten R/L/0 + Proxy-Vergleich); V441.75: +71 (Einmuender ohne Collector), +72/73 (Degradations-GRUND: Geometrie vs. Budget); V441.39: +41; V441.41: +42..45, +46..48 (Faecher-Sehne), +49..52 (n je Spurzahl-Klasse), +53 (Sankey-Grundgesamtheit); V441.46: +54..56 (Fill-Delta), +57 (Faecher-Sanity-Wache); V441.73: +66..68 (Peel-Nachzug des Mismatch-Fixes); V441.74: +69 (Nachzug-NaN), +70 (Folge-Ebene)
        m_PollutionNormState = new NativeArray<float>(1, Allocator.Persistent); // V441.5: adaptive Pollution-Norm (0 = unkalibriert)
        // V442.37 (AGG-SPLIT): Kandidatenliste + Pass-1-Diag-Segmente einmalig; der Stream wird je Rebuild allokiert.
        m_Candidates = new NativeList<FlowCandidate>(CAND_CAP_MAX, Allocator.Persistent);
        m_Pass1DiagInt = new NativeArray<int>(CAND_CAP_MAX * RiverIterator.DIAG_INT_N, Allocator.Persistent);
        m_Pass1DiagFlt = new NativeArray<float>(CAND_CAP_MAX * RiverIterator.DIAG_FLT_N, Allocator.Persistent);
        m_IterThreadBatches = new NativeArray<int>(JobsUtility.MaxJobThreadCount, Allocator.Persistent); // V442.38 (c)
        m_PhaseStamps = new NativeArray<long>(4, Allocator.Persistent); // V442.38 (e)

        // V428.0 (RIBBON Stufe 1): Geometrie-Puffer + Render-System-Ref
        m_RibbonSystem = World.GetOrCreateSystemManaged<FlowRibbonRenderSystem>();
        m_RibbonVerts = new NativeList<float3>(16384, Allocator.Persistent);
        m_RibbonIndices = new NativeList<int>(49152, Allocator.Persistent);
        m_RibbonColors = new NativeList<Color32>(16384, Allocator.Persistent);
        m_PulseVerts = new NativeList<float3>(8192, Allocator.Persistent);   // V429.1
        m_PulseIndices = new NativeList<int>(24576, Allocator.Persistent);   // V429.1
        m_PulseColors = new NativeList<Color32>(8192, Allocator.Persistent); // V429.1
        // V440.2 (P3): Job-berechnete Mesh-AABBs (2 = min/max) — ersetzt RecalculateBounds.
        m_RibbonBounds = new NativeArray<float3>(2, Allocator.Persistent);
        m_RibbonDiag = new NativeArray<int>(60, Allocator.Persistent); // V442.0: 58->60 (Mouth-Loft: Slot 58 Fold-Querschnitte, Slot 59 Loft-Baender gesamt — Grundgesamtheits-Regel); V441.99: 56->58 (Feather-Asymmetrie: Treffer + max Reduktion cm); V441.91: 52->56 (Winkel-Faenge: Eintauch-Deckel-Treffer/Grundgesamtheit + max Eintauchgrad + max Kantengrad); V441.90: 48->52 (Morph-Abdeckung: Peel aktiv/gesamt + Merge aktiv/gesamt); V441.82: 49->48 (Schluck-Slot mit V441.79 entfernt); V441.77: 46->48 (Kanten-Einmuenden: Treffer + max); V441.76: 42->46 (Eintauch-Fuellgrad + Blend-Deckel = Entscheidungszahl fuer Stufe 2); V441.21: Mesh-Erhebungen; V441.23: 12->15; V441.28: 15->17 (Kanten-Entspringen); V441.28b: 17->20 (Trunk-Verjuengung); V441.30: 20->27 (Kanten-Aufloesung); V441.45: 27->28 (Naht-Miss-Ursache: Rastergrenze vs. Cull-Rand); V441.76: 38->42 (Join-Schwenk: max/Summe/n Grad + max Versatz cm)
        m_PulseBounds = new NativeArray<float3>(4, Allocator.Persistent); // V442.6: [2] = Boot-Diagnose (BreakDist, emittiert, gesamt); V442.33: [3] = GW-Wellenlinie (Verts, Segmente, 0)
        // V440.2 (P4-Teilschritt, Richter-Bedingung: NUR Kapazitaet, KEIN AddNoResize):
        // Puffer einmalig auf die Deckel vordimensionieren — die Grow-Kette des ersten
        // grossen Rebuilds (16k->262k = mehrere Reallocs + Kopien) entfaellt; Capacity
        // ueberlebt Clear(). Indices ~4.5x Verts (18 Indices / 4 Verts pro Querschnitt).
        m_RibbonVerts.Capacity = RIBBON_MAX_VERTS;
        m_RibbonColors.Capacity = RIBBON_MAX_VERTS;
        m_RibbonIndices.Capacity = (int)(RIBBON_MAX_VERTS * 4.5f);
        m_PulseVerts.Capacity = PULSE_MESH_MAX_VERTS;
        m_PulseColors.Capacity = PULSE_MESH_MAX_VERTS;
        m_PulseIndices.Capacity = (int)(PULSE_MESH_MAX_VERTS * 4.5f);

        Enabled = false; // Toggle via Settings (Prototyp) bzw. spaeter Panel (Guide 7f: startet NIE automatisch)

        Mod.LogDebug("[FlowRivers] Created (starts disabled)");
    }

    // V457.1.4: Cleanup ergaenzt — Job-Completion MUSS bei jedem Purpose laufen (E1-1
    // Crash-Klasse: in-flight Job referenziert Cache der unten gecleart wird).
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        base.OnGamePreload(purpose, mode);
        {
            // P2 Load-Matrix: Complete-vor-Clear (in-flight Jobs koennen den Cache noch referenzieren)
            m_JobChain.Complete();
            // V441.2 (Opus-Pruefer F1 [HOCH], Regression aus V441.0): m_RibbonHandle.Complete()
            // MUSS vor die Clears — der RibbonBuildJob liest den Back-Cache, und seit der
            // Entkopplung deckt m_JobChain (nur Draw+Pulse) ihn NICHT mehr transitiv ab; die
            // Clears unten waeren sonst ein Main-Thread-Write unter einem laufenden
            // Job-Read (Bugklasse E1-1). Completed transitiv auch den in-flight Agg.
            // V442.7: m_GhostWriteHandle-Complete entfiel mit dem Ghost-Rueckbau.
            m_RibbonHandle.Complete();
            // V441.12 (Preflight P1, Zwilling des V441.2-F1-Musters): m_PulseHandle MUSS ebenfalls
            // vor die Clears — der PulseBuildJob liest das FRONT-m_Cache [ReadOnly], und auf
            // Governor-Skip-Frames traegt m_JobChain NUR den Draw-Strang (m_JobChain = drawHandle,
            // s. OnUpdate). Der Complete stand frueher NACH m_Cache.Clear() = Main-Thread-Write
            // unter moeglichem Job-Read (Bugklasse E1-1); V441.2 fixte exakt das fuer den Ribbon,
            // der Pulse-Zwilling fehlte.
            m_PulseHandle.Complete();
            if (m_Cache.IsCreated) m_Cache.Clear();
            if (m_PollutionNormState.IsCreated) m_PollutionNormState[0] = 0f; // V441.5: neue Stadt = neue Referenz (nach den Completes — Agg ist fertig)
            // V441.29: der Volumen-Reset entfiel — die Skala haengt an keinem Stadt-Zustand mehr,
            // sondern nur am Prefab-Anker, und der ist stadtuebergreifend derselbe.
            m_ForceRebuild = true;
            m_FrameCounter = 0;
            m_LastAggCamPos = default;
            // V442.7 (Zessons [7]): Ghost-Reset entfiel mit dem Vergleich-Rueckbau.
            if (m_HotspotCache.IsCreated) m_HotspotCache.Clear(); // V427.7
            m_LastHotspotGen = int.MinValue; // V442.29: neue Stadt = erster Lauf rechnet sicher neu
            m_HotspotDataState = 1;   // V442.30: neue Stadt = "sammelt" bis zum ersten fertigen Lauf (kein Stale-"keine Haeufung")
            m_HotspotDataCount = 0;
            m_HotspotDataCapped = false; // V442.31
            m_LastPushedHotspotState = -1; // V442.30: naechster Swap pusht sicher
            m_LastPushedHotspotCount = -1;
            m_LastPushedHotspotCapped = false;
            m_GwDataState = 1;       // V442.34
            m_LastPushedGwState = -1;
            // V428.0 (RIBBON): Mesh-State komplett zuruecksetzen (Checkliste #4). V441.2: der
            // Ribbon-Complete liegt jetzt GANZ OBEN (vor allen Clears, F1-Fix) — hier duerfen
            // Back- und Ribbon-Puffer bedenkenlos geleert werden.
            if (m_CacheBack.IsCreated) m_CacheBack.Clear();               // V441.0
            if (m_HotspotCacheBack.IsCreated) m_HotspotCacheBack.Clear(); // V441.0
            if (m_GwCache.IsCreated) m_GwCache.Clear();                   // V442.32
            if (m_GwCacheBack.IsCreated) m_GwCacheBack.Clear();           // V442.32
            if (m_RibbonVerts.IsCreated) m_RibbonVerts.Clear();
            if (m_RibbonIndices.IsCreated) m_RibbonIndices.Clear();
            if (m_RibbonColors.IsCreated) m_RibbonColors.Clear();
            m_RibbonDirty = false;
            m_RibbonHasMesh = false;
            m_RibbonVertCount = 0;
            // V441.39 (Checkliste #4): Mess-State gehoert genauso zurueckgesetzt wie der Cache —
            // Trigger-Zaehler aus der VORIGEN Stadt wuerden die Cache-Frage der neuen verfaelschen,
            // und eine offene Agg-Phase pollte einen Handle, dessen Lauf hier gerade abgeraeumt wird.
            m_AggPhaseOpen = false;
            if (m_Pass1Stream.IsCreated) m_Pass1Stream.Dispose(); // V442.39 (Lifecycle-Polish): wie OnStopRunning — Completes stehen oben
            m_SchedFramePending = m_PrevFrameChainOpen = m_UploadedThisFrame = false; // V442.38 (b)
            m_FrameSchedMax = m_FrameChainMax = m_FrameFreeMax = 0f;
            m_FrameSchedSum = m_FrameChainSum = m_FrameFreeSum = 0.0;
            m_FrameSchedN = m_FrameChainN = m_FrameFreeN = 0;
            // V442.43: Eigenlast-Schaetzer neu — neue Stadt = neue Fremdlast-Baseline; eine Frei-Paarung aus der
            // alten Stadt wuerde die ersten Kette-Frames der neuen falsch bewerten. Der Tier selbst bleibt bewusst
            // (Maschinen-Eigenschaft); ist er fuer die neue Stadt zu hoch, baut ihn SHARE_DOWN binnen Sekunden ab.
            m_OwnMainEmaMs = m_OwnStallDiffEmaMs = m_OwnChainFracEma = 0f;
            m_LastOwnMainMs = m_LastOwnStallMs = m_LastOwnShare = 0f;
            m_OwnLastFreeFrame[0] = m_OwnLastFreeFrame[1] = -1;
            m_PrevFrameCamMoving = false; m_PrevFrameCamRef = default; m_PrevFrameFocusDist = 0f; m_PrevFrameUpdateMs = 0f;
            m_FrameFreeMovMax = 0f; m_FrameFreeMovSum = 0.0; m_FrameFreeMovN = 0;
            m_TrigNet = m_TrigTimer = m_TrigCamera = m_TrigZoom = m_TrigForce = 0;
            m_RebuildBlocked = 0;
            m_PulseSkips = 0;
            // V451.0 (Polish B-5): der Hotspot-Laeufe-Zaehler fehlte in dieser Checkliste-#4-Liste — er lief
            // session-kumulativ weiter, waehrend m_HotspotCache/m_LastHotspotGen/m_HotspotDataState hier auf die
            // neue Stadt gesetzt werden; "Laeufe=" in der Hotspot-Logzeile war damit nach einem Stadtwechsel
            // nicht deutbar (alle uebrigen Diagnose-Zaehler dieser Liste sind je Stadt).
            m_HotspotRecomputes = 0;
            m_FrameMsMax = 0f;
            for (int gi = 0; gi < m_GovTierFrames.Length; gi++)
                m_GovTierFrames[gi] = 0;
            m_UpdateMsMax = 0f;
            m_UpdateMsSum = 0.0;
            m_UpdateSamples = 0;
            // V429.1: Puls-Mesh-State ebenso reset (V441.12: der Puls-Complete steht jetzt
            // OBEN vor den Cache-Clears — die Puffer hier sind bereits job-frei)
            if (m_PulseVerts.IsCreated) m_PulseVerts.Clear();
            if (m_PulseIndices.IsCreated) m_PulseIndices.Clear();
            if (m_PulseColors.IsCreated) m_PulseColors.Clear();
            m_PulsePending = false;
            m_PulseMeshHas = false;
            m_PulseEnableAge = 0f;  // V442.14: Staffel-Uhr beim Stadt-Wechsel sauber neu (mit Karenz-Uhr)
            m_PulseHiddenAge = 0f;
            m_LastAggFocusDist = 0f;    // V429.2b: Zoom-Delta-Referenz mit reset
            m_RibbonSystem?.ClearMesh();
            // V442.19 (Zessons Testrunde 7, [2]): Infoview-Prefab FRUEH registrieren (nicht mehr
            // nur lazy beim Feature-Start). Grund: InfoviewsUISystem pusht die Infoview-
            // MENUE-Liste praktisch nur bei OnGameLoaded (Decomp InfoviewsUISystem.cs:167-172;
            // der OnUpdate-Pfad braucht ein Unlock-Event). Ein erst mid-Session registriertes
            // Prefab erschien deshalb NICHT-deterministisch: unsichtbar bis zum naechsten
            // Save/Load, dann ploetzlich als Kachel. Preload liegt VOR dem OnGameLoaded-Push
            // => die Kachel "Verkehrsfluss-Analyse" (TTE-Icon) existiert ab Session-Start,
            // Klick darauf = Feature an (V442.12-Kopplung in OnInfoviewChanged). Idempotent
            // per m_FlowInfoview-Guard; der lazy-Aufruf in OnStartRunning bleibt als Fallback.
            EnsureFlowInfoview();
            Mod.LogDebug("[FlowRivers] State reset before load");
        }
    }

    protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);
        // V442.26 [T10-2] (Zessons-Direktive: "bei jedem Load erstmal aus — das Feature wird
        // DAZUGESCHALTET, ist nie von Anfang an aktiv"): Guide 7f gilt jetzt WOERTLICH —
        // Overlay-Sichtbarkeit ist Session-State. Bis hier galt die "PROTOTYP-Abweichung"
        // (Master haengt am Settings-Toggle => ueberlebte In-Session-Loads; Test-Komfort),
        // und V441.6 restaurierte zusaetzlich ALLE Panel-Toggles aus der .coc-Datei — der
        // Grund fuer Zessons' Testrunde-10-Beobachtung "Ziel-Hotspots ist beim naechsten
        // Start einfach an": jeder Toggle-Klick schrieb per ApplyAndSave die ganze Datei,
        // der Load las sie zurueck. Jetzt: MASTER + alle ANZEIGE-Toggles (Hotspots,
        // Gruene Welle, Nur-Probleme, Leere-ausblenden) bei JEDEM Load AUS — App-Start wie
        // Quickload. Settings.m_FlowRivers wird mitgesetzt (Options-Menue-Toggle und das
        // Panel-State-JSON lesen DIESES Feld => kein Desync).
        // BEWUSSTER ENTSCHEID (offengelegt): die FARBENBLIND-PALETTE bleibt persistent —
        // das ist keine "aktivierte Anzeige", sondern eine Zugaenglichkeits-PRAEFERENZ; sie
        // pro Load zurueckzusetzen waere fuer betroffene User eine Zumutung. Zeit-Slider
        // weiterhin "Jetzt"-Start (V441.8).
        // V442.40 (Zessons-Entscheid, revidiert V442.26): der FARBMODUS ist jetzt ebenfalls
        // SESSION-STATE — jede Session startet mit "Verkehrslage" (Modus 0): Das Feature heisst
        // Verkehrsfluss, also zeigt der Start den FLUSS (zaeh/steht/laeuft) und nicht die Menge;
        // wer die Menge will, waehlt sie pro Session. Kein Settings-Read/-Write mehr (Binding
        // spiegelt nicht mehr; Settings.m_FlowRiversColorMode bleibt wie die vier Toggle-
        // Properties aus Loader-Gruenden deklariert, s. Settings.cs).
        m_GwStandalone = false; // V443.38: Dashboard-Welle ist Session-State — jeder Load startet ohne (Push unten via Binding)
        Enabled = false;
        if (Mod.m_Settings != null)
            Mod.m_Settings.m_FlowRivers = false; // Backing-Property direkt (der EnabledOption-Setter wuerde nur dasselbe System-Enabled setzen) — dieser Schreiber ist der Grund fuer `internal set` (V443.26, s. Settings.cs)
        UpdateSampleSystemEnabled(); // V427.7: Sampling-Zustand an den neuen Enabled-Stand koppeln
        UI.UISystem.m_GwDashboardStateBinding?.Update(); // V443.38: Dashboard-Kachel sieht "aus" nach dem Load
        if (mode == GameMode.Game && Mod.m_Settings != null)
        {
            SetColorMode(0);                                      // V442.40: Session-Start immer "Verkehrslage" (s. Block-Kommentar)
            SetColorblind(Mod.m_Settings.m_FlowRiversColorblind); // Zugaenglichkeits-Praeferenz
            SetProblemsOnly(false);
            SetHideEmpty(false);
            SetShowGreenWave(false);
            SetShowHotspots(false);
            SetHotspotLimit(MAX_HOTSPOTS); // V442.31: Slider "Anzahl Gebiete" ist Session-State — jeder Load startet mit "alle"
            UI.UISystem.m_FlowRiversStateBinding?.Update(); // gemountetes Panel synchron (event-getriebenes Push-Muster, V426.92)
        }
    }

    protected override void OnStopRunning()
    {
        base.OnStopRunning();
        m_JobChain.Complete();
        m_PulseHandle.Complete(); // V441.12 (Preflight P1): VOR m_Cache.Clear() — PulseBuildJob liest Front-m_Cache; auf Skip-Frames deckt m_JobChain ihn nicht (s. OnGamePreload)
        // V442.30 (Robustheits-Audit, Bugklasse E1-1 — durch V442.29 EINGEFUEHRT): der Ribbon-
        // Complete stand bis hier NACH dem Front-Clear. Bis V442.28 war das korrekt (der Agg
        // schreibt nur den BACK); seit V442.29 liest der Agg den FRONT-Hotspot-Cache als
        // m_HotspotPrev [ReadOnly] (Hysterese/Kopie) — m_HotspotCache.Clear() unter einem
        // laufenden Agg waere ein Main-Thread-Write unter Job-Read. Jetzt wie in OnGamePreload
        // (V441.2-F1-Muster): ALLE Completes VOR ALLEN Clears; Ribbon-Complete deckt den Agg
        // transitiv (Ribbon haengt am Agg). Kein Verhaltensunterschied ausser der Reihenfolge.
        m_RibbonHandle.Complete();
        if (m_Cache.IsCreated) m_Cache.Clear();
        if (m_HotspotCache.IsCreated) m_HotspotCache.Clear(); // V427.7: kein Geister-Hotspot bei Re-Aktivierung
        m_HotspotDataState = 1;   // V442.30: Re-Aktivierung startet mit "sammelt" (der erste fertige Lauf setzt den echten Stand)
        m_HotspotDataCount = 0;
        m_HotspotDataCapped = false; // V442.31
        m_GwDataState = 1;        // V442.34: Re-Aktivierung startet mit "rechnet"
        // V428.0 (RIBBON): Overlay aus -> Mesh sofort verstecken/leeren (kein Geister-Ribbon)
        // V441.0: BACK-Puffer erst NACH dem Ribbon-Complete leeren (Agg schreibt sie, Ribbon liest sie) — V442.30: der Complete steht jetzt oben
        if (m_CacheBack.IsCreated) m_CacheBack.Clear();
        if (m_HotspotCacheBack.IsCreated) m_HotspotCacheBack.Clear();
        if (m_GwCache.IsCreated) m_GwCache.Clear();         // V442.32 (Completes stehen oben)
        if (m_GwCacheBack.IsCreated) m_GwCacheBack.Clear(); // V442.32
        if (m_RibbonVerts.IsCreated) m_RibbonVerts.Clear();
        if (m_RibbonIndices.IsCreated) m_RibbonIndices.Clear();
        if (m_RibbonColors.IsCreated) m_RibbonColors.Clear();
        m_RibbonDirty = false;
        m_AggPhaseOpen = false; // V441.39: an m_RibbonDirty gekoppelt — ohne offene Kette kein Poll
        if (m_Pass1Stream.IsCreated) m_Pass1Stream.Dispose(); // V442.39 (Lifecycle-Polish): Stream der abgeraeumten Kette sofort frei (Completes stehen oben) — nicht erst beim naechsten Schedule
        m_RibbonHasMesh = false;
        // V429.1: Puls-Kanal mit abschalten (V441.12: Complete steht oben vor den Cache-Clears)
        if (m_PulseVerts.IsCreated) m_PulseVerts.Clear();
        if (m_PulseIndices.IsCreated) m_PulseIndices.Clear();
        if (m_PulseColors.IsCreated) m_PulseColors.Clear();
        m_PulsePending = false;
        m_PulseMeshHas = false;
        // V442.14 [SELBSTKORREKTUR aus dem Hygiene-Run]: Uhren-Reset gehoert HIERHER — bei
        // deaktiviertem System laeuft OnUpdate nicht, die 3s-Karenz kann dort nie greifen;
        // ohne diesen Reset blieben die Uhren beim Feature-Toggle eingefroren und die
        // V442.5-Aktivierungs-Welle (Zessons-Idee) waere still entfallen. Feature-Aus IST
        // das "echte Aus", fuer das die Welle gedacht ist.
        m_PulseEnableAge = 0f;
        m_PulseHiddenAge = 0f;
        m_RibbonSystem?.ClearMesh();
        m_ForceRebuild = true; // Force-Rebuild bei Re-Aktivierung (Muster DepotZoneOverlaySystem OnStopRunning)
        // V442.7 (Zessons [7]): Ghost-Erhalt + FlowTraceSystem-Deaktivierung entfielen mit dem Rueckbau.
        UpdateSampleSystemEnabled(); // V427.7: Flow Rivers aus -> Sampling aus (Enabled ist hier bereits false)
        PushHotspotStateIfChanged(); // V442.30: Panel sieht sofort Zustand 0 (kein Stale-Badge nach Feature-Aus)
        PushGwStateIfChanged();      // V442.34: dito fuer die GW-Kachel
        // V442.10 / V443.38: Grau-State raeumen (extrahiert nach ReleaseFlowInfoview).
        ReleaseFlowInfoview();
    }

    // V427.7: Gegenstueck zu OnStopRunning — bei Re-Aktivierung (Settings-Toggle) Sampling wieder anwerfen
    // (V442.27: IMMER, warm-halten — s. UpdateSampleSystemEnabled).
    protected override void OnStartRunning()
    {
        base.OnStartRunning();
        UpdateSampleSystemEnabled();
        EnsureFlowInfoview(); // V442.10 (Zessons [5]): Grau-State-Prefab registrieren (lazy, einmalig)
        m_FlowInfoviewUserClosed = false; // V442.17: jeder Feature-(Neu-)Start beginnt mit Grau (s. Feld-Kommentar)
        // V427.11: Luecken-Diagnose — nur bei aktiviertem Debug-Logging, einmal pro Aktivierung
        if (Mod.IsDebugLoggingEnabled)
            RunGapDiagnostics();
    }

    // V442.12: s. Abo-Kommentar in OnCreate. Nur die EINE Richtung (Infoview an -> Feature an):
    // waehlt der User ein ANDERES Infoview, bleibt das Feature bewusst an — er verliert seine
    // Baender nicht, weil er kurz die Stromansicht checkt; unser Re-Apply wartet, bis das
    // fremde Infoview geschlossen ist (activeInfoview == null).
    private void OnInfoviewChanged(Game.Prefabs.InfoviewPrefab current, Game.Prefabs.InfoviewPrefab previous)
    {
        if (current != null && ReferenceEquals(current, m_FlowInfoview)
            && Mod.m_Settings != null && !Mod.m_Settings.m_FlowRivers)
        {
            Mod.LogDebug("[FlowRivers] TTEFlowRivers-Infoview per Panel aktiviert -> Feature einschalten");
            Mod.m_Settings.m_FlowRiversEnabledOption = true;
        }
        // V442.17 (Zessons [2]): X-Klick auf UNSEREM Panel respektieren (Merker-Semantik s.
        // Feld-Kommentar). Nur der Uebergang unser->null zaehlt — schliesst der User ein
        // FREMDES Infoview (previous != unser) oder verdraengt ein Tool unseres (current !=
        // null), bleibt das dokumentierte Re-Apply-Verhalten unveraendert. Der OnStopRunning-
        // Aufraeumpfad (Feature aus -> infoview = null) setzt den Merker ebenfalls — harmlos,
        // OnStartRunning raeumt ihn beim naechsten Start wieder ab.
        if (current == null && previous != null && ReferenceEquals(previous, m_FlowInfoview))
            m_FlowInfoviewUserClosed = true;
        else if (current != null && ReferenceEquals(current, m_FlowInfoview))
            m_FlowInfoviewUserClosed = false; // Panel-Klick auf unser Infoview = Grau bewusst wieder an
    }

    // V442.18: Checkbox-Klick auf unseren Infomode im aufgeklappten Fensterchen = X-Aequivalent.
    // [SICHER am Decomp]: EventInfomodesChanged feuert NUR im UI-getriebenen SetInfomodeActive
    // (ToolSystem.cs:521/555) — NICHT waehrend SetInfoview seine Infomodes aufbaut (das ruft
    // das private Activate direkt, :391) -> kein Selbst-Schliessen beim Aktivieren. Kette beim
    // Abhaken: Handler setzt infoview=null -> EventInfoviewChanged(null, unser) -> der
    // V442.17-Merker uebernimmt (kein Re-Apply, kein Respawn); Reentranz endet dort, weil
    // activeInfoview dann null ist. Tool-Infomode-Aenderungen (:358) treffen die Bedingung
    // nie (activeInfoview ist dann das Tool-Infoview, nicht unseres).
    private void OnInfomodesChanged()
    {
        if (m_FlowInfoview != null && m_FlowInfomode != null && m_ToolSystem != null
            && ReferenceEquals(m_ToolSystem.activeInfoview, m_FlowInfoview)
            && !m_ToolSystem.IsInfomodeActive(m_FlowInfomode))
            m_ToolSystem.infoview = null;
    }

    // V442.10 (Zessons [5]): Der eigene Infoview — aktiviert den Basegame-Grau-State (Shader-
    // Global colossal_InfoviewOn via ToolSystem.SetInfoview, Decomp ToolSystem.cs:377-456),
    // ohne irgendetwas einzufaerben: sein einziger Infomode ist ein MarkerInfomodePrefab mit
    // MarkerType.None (der Nicht-Treffer-Default von MarkerCreateSystem.GetMarkerType — er
    // existiert NUR, weil InfoviewPrefab.isValid mindestens einen Infomode verlangt,
    // Decomp InfoviewPrefab.cs:67). Ordentlich im PrefabSystem registriert (kein Shader-
    // Global-Bypass hinter dem Ruecken des ToolSystems — der Besitzer bleibt Besitzer);
    // damit erscheint er auch als regulaerer Eintrag im Infoview-Panel (V442.19: TTE-Icon
    // via coui://ui-mods, Loca-Keys Infoviews.INFOVIEW[TTEFlowRivers] ueber die Options-
    // Pipeline, Infomode-Zeile aus dem selbst befuellten InfoviewMode-Buffer s.u.).
    private void EnsureFlowInfoview()
    {
        if (m_FlowInfoview != null || m_FlowInfoviewFailed)
            return;
        try
        {
            var prefabSystem = World.GetOrCreateSystemManaged<Game.Prefabs.PrefabSystem>();
            var neutralMode = UnityEngine.ScriptableObject.CreateInstance<Game.Prefabs.MarkerInfomodePrefab>();
            neutralMode.name = "TTEFlowRiversNeutralMode";
            neutralMode.m_Type = Game.Prefabs.MarkerType.None;
            var view = UnityEngine.ScriptableObject.CreateInstance<Game.Prefabs.InfoviewPrefab>();
            view.name = "TTEFlowRivers";
            // V442.19 (Zessons Testrunde 7, [2]): eigenes TTE-Icon statt Vanilla-Roads. Das Spiel
            // hostet das Verzeichnis des Mod-UI-Moduls unter coui://ui-mods/ (Decomp
            // ModManager.cs:468, AddHostLocation auf GetDirectoryName(uiModule.path)); die Datei
            // kopiert das BuildFrontend-Target der .csproj neben die .mjs. Header UND
            // Infoview-Menue-Kachel rendern m_IconPath direkt (InfoviewsUISystem.BindActiveInfoview/
            // BindInfoviews) — faellt die Datei aus, zeigt Cohtml nur ein leeres Bild, kein Fehler.
            view.m_IconPath = "coui://ui-mods/images/C2VM-TTE-Icon.svg";
            view.m_Group = 100;    // eigene Gruppe ans Ende der Panel-Liste
            view.m_Priority = 100;
            view.m_Infomodes = new Game.Prefabs.InfomodeInfo[]
            {
                new Game.Prefabs.InfomodeInfo { m_Mode = neutralMode, m_Priority = 1 },
            };
            // Mode ZUERST registrieren — AddPrefab prueft Abhaengigkeiten auf Verfuegbarkeit.
            if (!prefabSystem.AddPrefab(neutralMode) || !prefabSystem.AddPrefab(view))
            {
                m_FlowInfoviewFailed = true;
                Mod.LogDebug("[FlowRivers] Infoview-Registrierung fehlgeschlagen (AddPrefab false) — Grau-State bleibt aus");
                return;
            }
            // V442.15 (Zessons Testrunde 5, [2] — die V442.12-[ANNAHME] ist ingame WIDERLEGT):
            // Das PrefabInitializeSystem hat unser Runtime-Prefab die ganze Session NIE
            // initialisiert (das isValid-Einmal-Log kam nie; Ursache des Nicht-Laufens fuer
            // nachtraegliche AddPrefabs ungeklaert und fuer uns irrelevant). Ohne Initialize
            // bleibt isValid=false, und ToolSystem.activeInfoview liefert dann HART null
            // (Decomp ToolSystem.cs:133-143) — der Prefab waere strukturell wirkungslos.
            // Deshalb: die Initialize-Kette DETERMINISTISCH selbst ausfuehren, exakt das
            // PrefabInitializeSystem.InitializePrefab-Muster (Decomp :128-162). Am Decomp
            // belegt idempotent, falls das System spaeter doch drueberlaeuft: ComponentBase.
            // Initialize/LateInitialize sind leere Defaults, PrefabBase.LateInitialize ist
            // bei asset==null ein No-op, InfoviewPrefab./MarkerInfomodePrefab.Initialize
            // sind reine SetComponentData (+ isValid=true).
            var initComps = new System.Collections.Generic.List<Game.Prefabs.ComponentBase>();
            foreach (Game.Prefabs.PrefabBase p in new Game.Prefabs.PrefabBase[] { neutralMode, view })
            {
                Unity.Entities.Entity prefabEntity = prefabSystem.GetEntity(p);
                p.GetComponents(initComps);
                foreach (Game.Prefabs.ComponentBase c in initComps)
                    c.Initialize(EntityManager, prefabEntity);
                foreach (Game.Prefabs.ComponentBase c in initComps)
                    c.LateInitialize(EntityManager, prefabEntity);
                initComps.Clear();
            }
            // V442.19 (Zessons Testrunde 7, [2] — Kern-Fund "Fensterchen aufgeklappt LEER"):
            // ToolSystem.GetInfomodes() liest NICHT unser managed m_Infomodes-Array, sondern den
            // InfoviewMode-DynamicBuffer der Prefab-Entity (Decomp ToolSystem.cs:460-486, mit
            // Dictionary-Cache OHNE Invalidierung!) — und den befuellt in Vanilla erst
            // InfoviewInitializeSystem.InitializeInfoviews (Decomp :1627-1648), das fuer
            // Runtime-AddPrefabs nie laeuft (dieselbe Nicht-Lauf-Klasse, die V442.15 fuer die
            // Initialize-Kette ingame bewiesen hat). Ohne Buffer-Eintrag: keine Infomode-Zeile,
            // keine Checkbox, kein Tooltip — und der V442.18-Schalter-Handler war toter Code.
            // Deshalb hier SELBST befuellen, exakt nach der Vanilla-Prioritaets-Formel
            // (Decomp :1645: m_Priority(InfomodeInfo)=1 * 1_000_000 + m_Priority(Mode)=0; der
            // InfomodeGroup-Zweig entfaellt — unser Mode hat keine m_IncludeInGroups).
            // supplemental=false/optional=false => SetInfoview aktiviert den Mode immer mit
            // (Decomp :388), die Checkbox startet angehakt. Idempotent: nur wenn leer.
            // Nebenwirkungs-Beweis [SICHER]: Der einzige InfoviewMarkerData-Konsument
            // (MarkerCreateSystem.GetMarkerType) laeuft bei MarkerType.None in den
            // default-Zweig von IsMarkerType => false (Decomp MarkerCreateSystem.cs:954) —
            // auch ein AKTIVER None-Infomode markiert/faerbt nichts.
            Unity.Entities.Entity viewEntity = prefabSystem.GetEntity(view);
            Unity.Entities.Entity modeEntity = prefabSystem.GetEntity(neutralMode);
            var modeBuffer = EntityManager.GetBuffer<Game.Prefabs.InfoviewMode>(viewEntity);
            if (modeBuffer.Length == 0)
                modeBuffer.Add(new Game.Prefabs.InfoviewMode(modeEntity, 1000000, supplemental: false, optional: false));
            int infomodeCount = modeBuffer.Length; // VOR den RemoveComponents lesen — strukturelle Aenderung invalidiert den Buffer-Handle
            // V442.19: Created-Tag abraeumen. AddPrefab stempelt es auf jede neue Prefab-Entity
            // (Decomp PrefabSystem.cs:143), und InfoviewInitializeSystem haengt an genau diesem
            // Tag (m_NewInfoviewQuery). Laeuft die Vanilla-Prefab-Pipeline in dieser
            // Prozess-Session spaeter doch (sie tickt nur waehrend Ladephasen), wuerde sie
            // unseren Buffer UNGEPRUEFT nochmals befuellen (Decomp :1638/:1646 hat keinen
            // Duplikat-Guard) => doppelte Checkbox-Zeile. Wir haben die Init-Verantwortung
            // komplett uebernommen (V442.15-Kette + Buffer oben), also raeumen wir auch das Tag.
            EntityManager.RemoveComponent<Game.Common.Created>(viewEntity);
            EntityManager.RemoveComponent<Game.Common.Created>(modeEntity);
            m_FlowInfoview = view;
            m_FlowInfomode = neutralMode; // V442.18: fuer den Checkbox-als-Schalter-Handler (OnInfomodesChanged)
            Mod.LogDebug($"[FlowRivers] TTEFlowRivers-Infoview registriert + initialisiert (isValid={view.isValid}, infomodes={infomodeCount})");
        }
        catch (System.Exception e)
        {
            // Ehrlicher Latch statt Frame-Spam: der Grau-State ist Komfort, nie ein Absturzgrund.
            m_FlowInfoviewFailed = true;
            Mod.LogDebug($"[FlowRivers] Infoview-Registrierung fehlgeschlagen: {e.Message}");
        }
    }

    // V427.11: Debug-gated Einmal-Diagnose (Zessons-Save): WARUM bekommt eine Edge kein Band?
    // Main-Thread, bewusst simpel — zaehlt Ausschluss-Gruende und loggt die ersten Problem-Edges
    // mit Prefab-Namen (API-Vorbild MobilityHubSystem: TryGetPrefab + prefabBase.name).
    private void RunGapDiagnostics()
    {
        var prefabSystem = World.GetOrCreateSystemManaged<Game.Prefabs.PrefabSystem>();
        using EntityQuery query = new EntityQueryBuilder(Unity.Collections.Allocator.Temp)
            .WithAll<Edge, Road, Curve>()
            .WithNone<Deleted, Temp>()
            .Build(EntityManager);
        using NativeArray<Entity> edges = query.ToEntityArray(Unity.Collections.Allocator.Temp);
        int noComposition = 0, tunnel = 0, noSubLane = 0, noCarLane = 0, neutralOnly = 0, ok = 0, logged = 0;
        for (int i = 0; i < edges.Length; i++)
        {
            Entity edge = edges[i];
            string reason = null;
            if (!EntityManager.HasComponent<Composition>(edge))
            {
                noComposition++; reason = "keine Composition";
            }
            else
            {
                Composition composition = EntityManager.GetComponentData<Composition>(edge);
                if (EntityManager.HasComponent<NetCompositionData>(composition.m_Edge)
                    && (EntityManager.GetComponentData<NetCompositionData>(composition.m_Edge).m_Flags.m_General & CompositionFlags.General.Tunnel) != 0)
                {
                    tunnel++; // gewollt unsichtbar, kein Log
                }
                else if (!EntityManager.HasBuffer<Game.Net.SubLane>(edge))
                {
                    noSubLane++; reason = "kein SubLane-Buffer";
                }
                else
                {
                    var subLanes = EntityManager.GetBuffer<Game.Net.SubLane>(edge, true);
                    bool anyCar = false, anyFlow = false;
                    for (int j = 0; j < subLanes.Length; j++)
                    {
                        Entity lane = subLanes[j].m_SubLane;
                        if (EntityManager.HasComponent<MasterLane>(lane))
                            continue;
                        if (EntityManager.HasComponent<Game.Net.CarLane>(lane))
                        {
                            anyCar = true;
                            if (EntityManager.HasComponent<LaneFlow>(lane))
                                anyFlow = true;
                        }
                    }
                    if (!anyCar) { noCarLane++; reason = "keine Kfz-Lane"; }
                    else if (!anyFlow) { neutralOnly++; reason = "Kfz OHNE LaneFlow (-> Neutral-Fallback)"; }
                    else ok++;
                }
            }
            if (reason != null && logged < 30)
            {
                string prefabName = "?";
                if (EntityManager.HasComponent<Game.Prefabs.PrefabRef>(edge)
                    && prefabSystem.TryGetPrefab(EntityManager.GetComponentData<Game.Prefabs.PrefabRef>(edge).m_Prefab, out Game.Prefabs.PrefabBase prefabBase))
                    prefabName = prefabBase.name;
                Mod.LogDebug($"[FlowRivers-GapDiag] {reason}: Prefab='{prefabName}' Entity={edge.Index}"); // V442.41: DEBUG (Debug-Diagnose)
                logged++;
            }
        }
        Mod.LogDebug($"[FlowRivers-GapDiag] Edges gesamt={edges.Length} ok={ok} tunnel={tunnel} keineComposition={noComposition} keinSubLane={noSubLane} keineKfzLane={noCarLane} neutralFallback={neutralOnly}"); // V442.41: DEBUG (Debug-Diagnose)
    }

    protected override void OnDestroy()
    {
        // V442.12: Event-Abo sauber loesen (Delegate-Hygiene — der ToolSystem-Teardown ist zwar
        // World-gekoppelt, aber ein haengender Handler auf einem zerstoerten System ist die
        // klassische stale-Callback-Falle).
        if (m_ToolSystem != null)
        {
            m_ToolSystem.EventInfoviewChanged -= OnInfoviewChanged;
            m_ToolSystem.EventInfomodesChanged -= OnInfomodesChanged; // V442.18
        }
        m_JobChain.Complete();                       // Complete-vor-Dispose (Praezedenz SearchSystem.PreDeserialize)
        m_RibbonHandle.Complete();                   // V428.0: completed transitiv auch den Agg (Ribbon haengt dahinter)
        m_PulseHandle.Complete();                    // V429.1; V441.12 (Preflight P1): VOR m_Cache.Dispose() — PulseBuildJob liest Front-m_Cache, auf Skip-Frames nicht in m_JobChain (Use-after-free-Klasse beim Unload)
        if (m_Cache.IsCreated) m_Cache.Dispose();    // IsCreated-Guard (Muster DepotZoneDispatchSystem.OnDestroy)
        if (m_HotspotCache.IsCreated) m_HotspotCache.Dispose(); // V427.7
        if (m_CacheBack.IsCreated) m_CacheBack.Dispose();               // V441.0
        if (m_HotspotCacheBack.IsCreated) m_HotspotCacheBack.Dispose(); // V441.0
        if (m_GwCache.IsCreated) m_GwCache.Dispose();         // V442.32
        if (m_GwCacheBack.IsCreated) m_GwCacheBack.Dispose(); // V442.32
        if (m_DiagStats.IsCreated) m_DiagStats.Dispose(); // V427.22 (P4)
        if (m_Candidates.IsCreated) m_Candidates.Dispose();       // V442.37 (Complete steht oben: Ribbon deckt Merge/Iterate/Collect transitiv)
        if (m_Pass1Stream.IsCreated) m_Pass1Stream.Dispose();     // V442.37
        if (m_Pass1DiagInt.IsCreated) m_Pass1DiagInt.Dispose();   // V442.37
        if (m_Pass1DiagFlt.IsCreated) m_Pass1DiagFlt.Dispose();   // V442.37
        if (m_IterThreadBatches.IsCreated) m_IterThreadBatches.Dispose(); // V442.38
        if (m_PhaseStamps.IsCreated) m_PhaseStamps.Dispose();             // V442.38 (e) — Complete steht oben (m_RibbonHandle = Stempel R)
        if (m_PollutionNormState.IsCreated) m_PollutionNormState.Dispose(); // V441.5
        if (m_RibbonVerts.IsCreated) m_RibbonVerts.Dispose();     // V428.0
        if (m_RibbonIndices.IsCreated) m_RibbonIndices.Dispose(); // V428.0
        if (m_RibbonColors.IsCreated) m_RibbonColors.Dispose();   // V428.0
        if (m_PulseVerts.IsCreated) m_PulseVerts.Dispose();       // V429.1 (V441.12: Complete steht oben im Complete-Block)
        if (m_PulseIndices.IsCreated) m_PulseIndices.Dispose();   // V429.1
        if (m_PulseColors.IsCreated) m_PulseColors.Dispose();     // V429.1
        if (m_RibbonBounds.IsCreated) m_RibbonBounds.Dispose();   // V440.2 (P3)
        if (m_RibbonDiag.IsCreated) m_RibbonDiag.Dispose();       // V441.21
        if (m_PulseBounds.IsCreated) m_PulseBounds.Dispose();     // V440.2 (P3)
        base.OnDestroy();                            // deregistriert GameManager-Events — nicht weglassen
    }

    protected override void OnUpdate()
    {
        if (m_OverlayRenderSystem == null || m_SearchSystem == null || m_CameraUpdateSystem == null)
            return;

        // V442.10 (Zessons [5], INFOVIEW-GRAU-STATE): Solange Flow Rivers laeuft, gehoert der
        // Basegame-Infoview-Modus (Map graut aus, colossal_InfoviewOn=1 — exakt der Zustand des
        // Bevoelkerungs-Indikators) zum Feature: die Baender leuchten auf der entsaettigten
        // Stadt. Re-Apply NUR wenn KEIN Infoview aktiv ist — waehlt der User einen echten
        // Vanilla-Infoview oder aktiviert ein Bau-Tool sein eigenes, respektieren wir das und
        // kehren erst nach dessen Ende zurueck (ToolSystem raeumt Tool-Infoviews selbst).
        // isValid-Gate: seit V442.15 wird die Initialize-Kette in EnsureFlowInfoview SELBST
        // ausgefuehrt (die "PrefabInitializeSystem macht das asynchron"-Annahme ist ingame
        // widerlegt, Testrunde 5) — isValid ist damit ab Registrierung true. Das Gate bleibt
        // als ehrliche Wache: activeInfoview liefert bei isValid=false hart null (Decomp
        // ToolSystem.cs:133-143), ein Set waere wirkungslos. Kein Set-Spam: nach dem Set ist
        // activeInfoview != null, die Bedingung erlischt.
        // V442.17 (Zessons [2]): !m_FlowInfoviewUserClosed — X-Klick des Users respektieren
        // (sonst Endlos-Respawn des Panels, s. Feld-Kommentar).
        // V443.38: FeatureOn — im Standalone-Modus (nur Dashboard-Welle, Baender aus) KEIN Grau: das
        // Ausgrauen gehoert zu den Baendern; die Wellenlinie und das Phasen-Overlay des Dashboards
        // sollen auf der normalen Karte liegen.
        if (m_FlowInfoview != null && m_FlowInfoview.isValid && m_ToolSystem != null
            && m_ToolSystem.activeInfoview == null && !m_FlowInfoviewUserClosed && FeatureOn)
        {
            m_ToolSystem.infoview = m_FlowInfoview;
            if (!m_FlowInfoviewAnnounced)
            {
                // V442.12: Der isValid-Uebergang (asynchrones PrefabInitialize) ist die einzige
                // [ANNAHME] des Grau-States — dieses Einmal-Log macht sie im Test beweisbar.
                m_FlowInfoviewAnnounced = true;
                Mod.LogDebug("[FlowRivers] Grau-State aktiv (TTEFlowRivers-Infoview gesetzt, isValid=true)");
            }
        }

        // V441.39: Main-Thread-Stoppuhr ueber den GESAMTEN OnUpdate-Rumpf (s. Feld-Kommentar).
        // Bewusst NACH dem Null-Guard: der Fall ist ein reiner Fruehstart-Abbruch ohne Arbeit,
        // ihn mitzumessen wuerde den Mittelwert mit Nullen verduennen. Weitere fruehe Returns
        // hat der Rumpf nicht (geprueft) — die Messung unten wird also immer erreicht.
        long updateStartTicks = System.Diagnostics.Stopwatch.GetTimestamp();

        // ---- V428.0 GOVERNOR (Zessons E7: "dynamische Aufloesung als eigene Maschine") ----
        // Datentakt bleibt SIM-Frames (P1 unangetastet); die KOSTEN-Seite misst RENDER-Frames:
        // Frame-Zeit-EMA -> Stufen-Leiter mit Hysterese (40ms rauf / 25ms runter) + 3s-Dwell.
        // Stufe-1-Konsument: Ribbon-Abtastschritt. Weitere Konsumenten folgen stufenweise (E7).
        // Spike-Deckel 200ms: Ladehaenger/Fenster-Fokus verzerren die EMA sonst minutenlang.
        // V440.1 (P4-GOVLAG, Richter-akzeptiert): ASYMMETRISCHE EMA — steigende Last schnell
        // abbilden (Alpha 0.2, ~4 Frames Halbwert), fallende langsam (0.05, Anti-Oszillation).
        // Dazu kurzes AUFWAERTS-Dwell (1s) bei vollen 3s abwaerts: schnell drosseln, langsam
        // entdrosseln — die Ruckel-Phase am Lastbeginn schrumpft von ~10s auf ~2-3s, ohne
        // Auf-/Ab-Pumpen der Aufloesung. Abwaertspfad STRIKT unveraendert (Richter-Bedingung).
        // V442.43 (GOVERNOR AUF EIGENLAST): die Frame-EMA ist seitdem nur noch das "gibt es ein Problem"-Gate;
        // OB WIR es sind, entscheidet der Eigenlast-Anteil (Schaetzer unten im Topf-Block, Regeln bei govLoadCap).
        float measuredMs = math.min(UnityEngine.Time.unscaledDeltaTime * 1000f, 200f);
        m_FrameTimeEmaMs = math.lerp(m_FrameTimeEmaMs, measuredMs, measuredMs > m_FrameTimeEmaMs ? 0.2f : 0.05f);
        if (measuredMs > m_FrameMsMax)
            m_FrameMsMax = measuredMs; // V441.39: die EMA glaettet genau die Ruckler weg, die der User spuert
        // V442.38 (b): denselben Frame in den passenden Topf — unscaledDeltaTime ist der VORIGE Frame (s. Feld-
        // Kommentar). BEWUSST der UNGEDECKELTE Wert: der 200-ms-Spike-Deckel oben schuetzt die Governor-EMA, hier
        // wuerde er den Stall-Beweis kappen (Testrunde 16: FrameMax klebte bei 200 = Deckel, nicht Messwert).
        float rawFrameMs = UnityEngine.Time.unscaledDeltaTime * 1000f;
        // V442.43: Kette-Frame = Sched ODER Kette (der Sched-Frame traegt den groessten Stall-Anteil, wenn es einen
        // gibt — DOKTRIN §6, V442.36). Vor dem Topf-if festhalten, m_SchedFramePending wird darin konsumiert.
        bool ownChainFrame = m_SchedFramePending || m_PrevFrameChainOpen;
        if (m_SchedFramePending)
        {
            m_SchedFramePending = false;
            if (rawFrameMs > m_FrameSchedMax) m_FrameSchedMax = rawFrameMs;
            m_FrameSchedSum += rawFrameMs; m_FrameSchedN++;
        }
        else if (m_PrevFrameChainOpen)
        {
            if (rawFrameMs > m_FrameChainMax) m_FrameChainMax = rawFrameMs;
            m_FrameChainSum += rawFrameMs; m_FrameChainN++;
        }
        else
        {
            if (rawFrameMs > m_FrameFreeMax) m_FrameFreeMax = rawFrameMs;
            m_FrameFreeSum += rawFrameMs; m_FrameFreeN++;
            if (m_PrevFrameCamMoving) // V442.43: Diagnose-Topf Frei-bewegt (faire Baseline der Kette-Frames)
            {
                if (rawFrameMs > m_FrameFreeMovMax) m_FrameFreeMovMax = rawFrameMs;
                m_FrameFreeMovSum += rawFrameMs; m_FrameFreeMovN++;
            }
        }
        // V442.43 (EIGENLAST-SCHAETZER, Worker-Verdraengung): gepaarte Differenz Kette-Frame minus letzter Frei-Frame
        // DERSELBEN Bewegungsklasse. Regler-Input ist der 200-ms-gedeckelte measuredMs (wie die Frame-EMA) PLUS
        // Differenz-Klemme: ein Autosave-/Lade-Spike darf weder als "Verdraengung" noch als "negative Baseline"
        // in den Schaetzer laufen (1287-ms-Frei-Frame real in T17). Alter der Baseline begrenzt: eine Frei-
        // Messung von vor dem Pause-Menue sagt nichts ueber die Fremdlast jetzt.
        // KEINE DOPPELZAEHLUNG: der Upload-Frame ist ein Kette-Frame und um den Upload laenger — diese Zeit steckt
        // aber schon in `main` (Rumpf inkl. Uploads). Gepaart wird deshalb die NETTO-Frame-Zeit (Frame minus unser
        // Rumpf desselben Frames): stall misst nur, was die Kette den Frame ueber unseren Main-Thread-Anteil
        // hinaus kostet = Worker-Verdraengung.
        {
            int cls = m_PrevFrameCamMoving ? 1 : 0;
            float netMs = measuredMs - m_PrevFrameUpdateMs;
            m_OwnFrameNo++;
            if (ownChainFrame)
            {
                if (m_OwnLastFreeFrame[cls] >= 0 && m_OwnFrameNo - m_OwnLastFreeFrame[cls] <= GOV_OWN_PAIR_MAX_AGE_FRAMES)
                {
                    float diff = math.clamp(netMs - m_OwnLastFreeMs[cls], -GOV_OWN_DIFF_CLAMP_MS, GOV_OWN_DIFF_CLAMP_MS);
                    m_OwnStallDiffEmaMs = math.lerp(m_OwnStallDiffEmaMs, diff, GOV_OWN_EMA_ALPHA);
                }
            }
            else
            {
                m_OwnLastFreeMs[cls] = netMs;
                m_OwnLastFreeFrame[cls] = m_OwnFrameNo;
            }
            m_OwnChainFracEma = math.lerp(m_OwnChainFracEma, ownChainFrame ? 1f : 0f, GOV_OWN_FRAC_ALPHA);
        }
        float govNow = UnityEngine.Time.realtimeSinceStartup;
        float govElapsed = govNow - m_GovernorLastChange;
        // V441.16 (INGAME-TEST 2, HAUPTBEFUND — Zessons: "Lastausgleich muss relativ zum aktiven
        // Spielstand sein"): EIGENLAST-DECKEL. Die EMA misst die GESAMT-Frame-Zeit, also auch
        // Fremdlast (Sim, Verkehr, andere Mods). In Zessons' 170k-Stadt lag sie bei 27-31ms, waehrend
        // Flow Rivers nur 80-130 Baender/6k Verts zeichnete — der Governor klemmte auf Tier 3
        // (hoch >40ms, runter erst <25ms: die Stadt lebt DAUERHAFT im Totband, ein einziger
        // Zoom-Spike drosselte also fuer immer). Folge war exakt das gemeldete Fehlerbild:
        // Boot-Saum aus (Tier>=3), Boote auf 1/3 ausgeduennt, Abtastschritt 8m statt 4m.
        // Fix: Drosseln nur so weit, wie die EIGENE Arbeitsmenge es ueberhaupt plausibel macht.
        // Lastproxy = Baender im Front-Cache: er ist TIER-UNABHAENGIG (der Governor steuert
        // Sample-Step/Puls-Takt/Budget/Feather, NIE die Aggregation — verifiziert am Job-Init)
        // und kann deshalb keine Rueckkopplung/Oszillation erzeugen. Main-Thread-Read von
        // .Length ist sicher (auf dem Front schreibt niemand; Praezedenz Debug-Stats-Zeile).
        int govLoadCap = m_Cache.Length < GOV_LOAD_LOW_BANDS ? 0
                       : m_Cache.Length < GOV_LOAD_MID_BANDS ? 2
                       : GOV_MAX_TIER;
        // V442.43 (GOVERNOR AUF EIGENLAST, s. GOV_OWN_*-Kommentar): own = harte Main-Thread-Zeit + geschaetzte
        // Worker-Verdraengung (Differenz nur positiv anrechnen: "Kette-Frames sind BILLIGER als freie" ist Rauschen,
        // keine negative Last) mal Anteil Kette-Frames. Anteil am Frame entscheidet; der Baender-Deckel (V441.16)
        // bleibt als zweite, tier-unabhaengige Plausibilitaets-Wache — beide muessen den Aufstieg erlauben.
        float ownStallMs = math.max(0f, m_OwnStallDiffEmaMs) * m_OwnChainFracEma;
        float ownMs = m_OwnMainEmaMs + ownStallMs;
        float ownShare = ownMs / math.max(1f, m_FrameTimeEmaMs);
        if (govElapsed > GOV_DWELL_UP_SECONDS
            && m_FrameTimeEmaMs > GOV_STEP_UP_MS && ownShare >= GOV_OWN_SHARE_UP
            && m_GovernorTier < math.min(GOV_MAX_TIER, govLoadCap))
        {
            m_GovernorTier++;
            m_GovernorLastChange = govNow;
        }
        else if (m_GovernorTier > govLoadCap && govElapsed > GOV_DWELL_UP_SECONDS)
        {
            // Deckel-Korrektur: wir zeichnen nachweislich zu wenig, um die Ursache zu sein —
            // zuegig entdrosseln (kurzes Aufwaerts-Dwell statt der 3s-Anti-Oszillations-Dwell:
            // der Lastproxy schwankt traeger als die Frame-Zeit). Eine Stufe pro Takt, damit die
            // Optik nicht springt.
            m_GovernorTier--;
            m_GovernorLastChange = govNow;
        }
        else if (govElapsed > GOV_DWELL_SECONDS
            && (m_FrameTimeEmaMs < GOV_STEP_DOWN_MS || ownShare < GOV_OWN_SHARE_DOWN) && m_GovernorTier > 0)
        {
            // V442.43: zweiter Abstiegsgrund — wir sind am Frame nachweislich irrelevant (< SHARE_DOWN), dann
            // gehoert die Optik zurueck, auch wenn die Fremdlast das Spiel weiter ueber STEP_UP haelt. Genau der
            // T17-T19-Fall (Tier 4 bei ~5 % Eigenanteil). Dwell abwaerts bleibt 3 s (Anti-Oszillation).
            m_GovernorTier--;
            m_GovernorLastChange = govNow;
        }
        m_LastOwnMainMs = m_OwnMainEmaMs; m_LastOwnStallMs = ownStallMs; m_LastOwnShare = ownShare; // V442.43: fuer die Perf-Zeile (Stand des Reglers)

        // ---- Gate (alles billig, jeden Frame; Guide Schritt 3 + P1-Pause-Policy) ----
        // V427.1 (FR-2): Ohne aktiven Viewer faellt CameraUpdateSystem.position auf float3.zero zurueck
        // (CameraUpdateSystem.cs:275) — das wuerde cameraMoved feuern und um den Map-Ursprung aggregieren.
        // Dann nur Phase B (Cache weiterzeichnen), Gate-State unangetastet lassen.
        bool hasViewer = m_CameraUpdateSystem.TryGetViewer(out _);
        float3 camPos = m_CameraUpdateSystem.position;                        // Main-Thread-Read (N16)
        uint simFrame = m_SimulationSystem.frameIndex;
        bool simPaused = simFrame == m_LastSimFrame;                          // TTE-konforme Pause-Erkennung (P1)
        m_LastSimFrame = simFrame;

        // V427.13b (Dev-Review B1): TERRAIN-RELATIVE Hoehe — camPos.y ist absolute Welthoehe; auf
        // Hochplateau-Karten waren cullRadius, Fokus-Strahl (projizierte bisher auf y=0/Meereshoehe!)
        // und Zoom-Skala GEMEINSAM krank. Ein Terrain-Sample am Kamerapunkt heilt alle drei
        // (Vanilla-Praezedenz fuer Main-Thread-Sampling: GuideLinesSystem.cs:116).
        TerrainHeightData terrainHeight = m_TerrainSystem.GetHeightData();
        float camAboveGround = math.max(10f, camPos.y - TerrainUtils.SampleHeight(ref terrainHeight, camPos));

        float cullRadius = math.clamp(camAboveGround * 4f, 500f, 6000f) * 1.5f; // GAP-01: simpler Radius-Cull, zoomabhaengig
        float camThreshold = cullRadius * 0.25f;

        // V427.11: Aggregations-Bereich um den BLICKPUNKT zentrieren (Kamera steht bei flachem Winkel
        // km hinter dem Sichtbaren). V427.13b (B1b): KONTINUIERLICH statt -0.05-Branch — der alte
        // Sprung des Fokus beim Kippen ueber den Horizont feuerte cameraMoved und loeste
        // Re-Aggregations-Thrash aus; flache Blicke laufen jetzt stetig gegen den cullRadius-Deckel.
        float3 camDir = m_CameraUpdateSystem.direction;
        float focusDist = math.min(camAboveGround / math.max(0.05f, -camDir.y), cullRadius);
        float2 focusXZ = camPos.xz + camDir.xz * focusDist;
        // V442.43 (Eigenlast-Schaetzer): Bewegungsklasse DIESES Frames — Blickpunkt, Kamerahoehe oder Fokus-Distanz
        // haben sich zum Vorframe bewegt. Gelesen wird sie erst im NAECHSTEN OnUpdate (Topf-Block), wenn
        // unscaledDeltaTime die Dauer dieses Frames liefert — derselbe Vorframe-Takt wie m_PrevFrameChainOpen.
        // Ohne Viewer (Fotomodus o.ae.) zaehlt "still". Schwellen klein, aber > 0 gegen Float-Rauschen.
        {
            float3 camRef = new float3(focusXZ.x, camPos.y, focusXZ.y);
            m_PrevFrameCamMoving = hasViewer
                && (math.distance(camRef.xz, m_PrevFrameCamRef.xz) > GOV_CAM_MOVE_EPS_M
                    || math.abs(camRef.y - m_PrevFrameCamRef.y) > GOV_CAM_MOVE_EPS_M
                    || math.abs(focusDist - m_PrevFrameFocusDist) > GOV_CAM_MOVE_EPS_M);
            m_PrevFrameCamRef = camRef;
            m_PrevFrameFocusDist = focusDist;
        }

        // V427.13b (B4): LOD-Hysterese — 40/80m-Totband verhindert das Ploppen der ganzen Stadt
        // beim langsamen Durchzoomen ueber die Schwellen.
        if (m_LodConnectorsVisible) { if (focusDist > CONNECTOR_LOD_HEIGHT + 20f) m_LodConnectorsVisible = false; }
        else if (focusDist < CONNECTOR_LOD_HEIGHT - 20f) m_LodConnectorsVisible = true;
        if (m_LodStreaksVisible) { if (focusDist > PULSE_LOD_HEIGHT + 40f) m_LodStreaksVisible = false; }
        else if (focusDist < PULSE_LOD_HEIGHT - 40f) m_LodStreaksVisible = true;
        // V428.2: Ribbon-Tier ENTKOPPELT vom Puls-Tier (Opus-LOD-Analyse: m_Build/ribbonActive
        // hingen an PULSE_LOD_HEIGHT = falsche Schwelle fuer den falschen Konsumenten) —
        // Bandkoerper leben bis weit in den Kartenzoom, Pulse bleiben nah.
        if (m_RibbonLodVisible) { if (focusDist > RIBBON_LOD_HEIGHT + RIBBON_LOD_HYST) m_RibbonLodVisible = false; }
        else if (focusDist < RIBBON_LOD_HEIGHT - RIBBON_LOD_HYST) m_RibbonLodVisible = true;
        // V429.2 (Hygiene): Zoom-Skala EINE Formel-Quelle (ComputeZoomScale) statt drei Kopien
        float bakedZoomScale = ComputeZoomScale(focusDist);
        // V441.1: Saum-Skala OHNE Min-Clamp — der AA-Saum ist das einzige Element, das ECHT
        // bildschirmkonstant sein muss (s. RIBBON_FEATHER-Kommentar); Breiten bleiben geclampt.
        float bakedFeatherScale = math.min(focusDist / ZOOM_REF_HEIGHT, ZOOM_SCALE_MAX);

        bool netChanged = !m_NetChangedQuery.IsEmptyIgnoreFilter;             // bleibt bei Pause AKTIV (Bauen geht pausiert)
        bool timerElapsed = !simPaused && ++m_FrameCounter >= AGG_INTERVAL;   // P1: Timer-Refresh bei Pause skippen (Daten eingefroren)
        // V427.2 (F1): Hoehen-Delta mitpruefen — sonst Coverage-Loch bei Pause+Zoom-out (Timer ist pause-gated,
        // xz-Distanz aendert sich beim reinen Zoomen nicht, aber der noetige cullRadius waechst).
        // V427.11: xz-Vergleich auf dem BLICKPUNKT (Drehen/Kippen aendert den Fokus auch ohne Kamerafahrt!)
        bool cameraMoved = hasViewer && (math.distance(focusXZ, m_LastAggCamPos.xz) > camThreshold
                                          || math.abs(camPos.y - m_LastAggCamPos.y) > camThreshold); // bleibt bei Pause AKTIV (Schwenken/Zoomen)
        // V428.2 (Zoom-Delta-Trigger, Zessons-GO): die gebackenen Ribbon-Breiten brauchen beim Zoomen
        // frische Rebuilds — camThreshold (cullRadius*0.25, bis 2250m) ist dafuer zu grob. 20%
        // Blickdistanz-Aenderung deckelt den Breiten-Fehler auf ~20% bis zum naechsten Bake.
        // Wie cameraMoved bewusst pause-AKTIV (P1: Schwenken/Zoomen geht pausiert).
        bool zoomChanged = hasViewer && m_LastAggFocusDist > 1f
            && math.abs(focusDist - m_LastAggFocusDist) > m_LastAggFocusDist * 0.2f;
        // V442.7 (Zessons [7]): Ghost-Toggle-Delta (V429.1) entfiel mit dem Vergleich-Rueckbau.

        // V441.0 (HICKUP-FIX): Upload-Polls VOR dem Rebuild-Gate — ein fertiger Rebuild wird noch
        // im selben Frame abgeholt UND geswappt, das Ein-in-Flight-Gate unten oeffnet direkt wieder.
        // KEIN Stall: erst wenn der Build-Job fertig ist, wird completed (dann no-op) und hochgeladen;
        // bis dahin zeigt das Mesh den vorigen Stand (alte Daten weiterzeichnen statt Loch).
        // V441.38 (PERF-RUN): Frame-Spanne der offenen Kette mitzaehlen — VOR dem Gate, damit
        // auch der Frame zaehlt, in dem sie fertig wird (Spanne 1 = im Folgeframe abgeholt).
        if (m_RibbonDirty)
        {
            m_RebuildFrames++;
            if (m_RebuildFrames == 1) // V442.38 (e): erster OnUpdate nach dem Schedule = die "Luft" der Kette
                m_LastNextUpdateMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - m_ChainStartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            // V441.39: Agg-Phase getrennt erkennen — reines IsCompleted, NIE ein Complete davor
            // (das wuerde die Nebenlaeufigkeit zerstoeren, die V441.0 gerade hergestellt hat).
            // (V442.37/38: Collect-/Iterate-Polls des Split standen hier — V442.41 entfernt, s. Feld-Kommentar (a).)
            if (m_AggPhaseOpen)
            {
                m_AggFrames++;
                if (m_AggHandle.IsCompleted)
                {
                    m_AggPhaseOpen = false;
                    m_LastAggFrames = m_AggFrames;
                    m_LastAggMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - m_RebuildStartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
                }
            }
        }
        if (m_RibbonDirty && m_RibbonHandle.IsCompleted)
        {
            m_RibbonHandle.Complete();
            // V442.37 (AGG-SPLIT): Pass-1-Stream freigeben — Merge ist completed (Ribbon haengt transitiv dahinter),
            // und der adaptive Kandidaten-Cap aus der Ausbeute dieses Laufs (s. CAND_CAP_*; Diag-Slots vom Merge
            // geschrieben => Main-Thread-Read sicher). Mindestens 64 verarbeitete Kandidaten, sonst ist die
            // Ausbeute Rauschen (Nahzoom auf eine Kreuzung).
            if (m_Pass1Stream.IsCreated) m_Pass1Stream.Dispose();
            m_UploadedThisFrame = true; // V442.38 (b): dieser Frame traegt den Upload => Kette-Topf, nicht Frei
            // V442.38 (e): Phasen-Stempel (Kette inkl. Stempel R ist completed => Main-Thread-Read sicher).
            // V442.41: nur wenn dieser Lauf gestempelt wurde (Debug AN beim Schedule), sonst 0 = "nicht gemessen".
            if (m_LastScheduleVerbose)
            {
                double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                m_LastStampC = (float)((m_PhaseStamps[0] - m_ChainStartTicks) * f);
                m_LastStampI = (float)((m_PhaseStamps[1] - m_ChainStartTicks) * f);
                m_LastStampM = (float)((m_PhaseStamps[2] - m_ChainStartTicks) * f);
                m_LastStampR = (float)((m_PhaseStamps[3] - m_ChainStartTicks) * f);
            }
            else
            {
                m_LastStampC = m_LastStampI = m_LastStampM = m_LastStampR = 0f;
            }
            // V442.38 (c): Parallelitaets-Histogramm des FlowIterateJob auslesen (Kette completed => Main-Thread-Read).
            m_LastIterThreads = 0; m_LastIterBatches = 0; m_LastIterMaxPerThread = 0;
            m_LastIterMainBatches = m_IterThreadBatches.Length > 0 ? m_IterThreadBatches[0] : 0;
            for (int ti = 0; ti < m_IterThreadBatches.Length; ti++)
            {
                int b = m_IterThreadBatches[ti];
                if (b <= 0) continue;
                m_LastIterThreads++;
                m_LastIterBatches += b;
                if (b > m_LastIterMaxPerThread) m_LastIterMaxPerThread = b;
            }
            int candUsed = m_DiagStats[DIAG_CAND_USED];
            if (candUsed >= 64)
            {
                float yield = (float)m_DiagStats[DIAG_BANDS_PRODUCED] / candUsed;
                m_CandYieldEma = m_CandYieldEma <= 0f ? yield : math.lerp(m_CandYieldEma, yield, 0.3f);
                m_CandidateCap = (int)math.clamp(MAX_INSTANCES * CAND_YIELD_MARGIN / math.max(0.25f, m_CandYieldEma), CAND_CAP_MIN, CAND_CAP_MAX);
            }
            // V441.22: Complete() ist hier nachweislich ein No-op (IsCompleted wurde gerade
            // geprueft) — die Messung erfasst deshalb REINE Upload-Zeit auf dem Main-Thread,
            // nicht getarnte Wartezeit. Genau die Zahl, die ueber den interleaved Upload entscheidet.
            long upStart = System.Diagnostics.Stopwatch.GetTimestamp();
            m_LastRebuildMs = (float)((upStart - m_RebuildStartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            m_LastRebuildFrames = m_RebuildFrames; // V441.38: Wanduhr ohne Frame-Spanne ist nicht deutbar
            m_RibbonVertCount = m_RibbonSystem.Upload(m_RibbonVerts.AsArray(), m_RibbonIndices.AsArray(), m_RibbonColors.AsArray(),
                m_RibbonBounds[0], m_RibbonBounds[1]); // V440.2 (P3): Job-AABB
            m_LastUploadMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - upStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            // V428.0b (Pruefer): EINE Wahrheitsquelle — HasContent kommt vom Renderer selbst
            // (prueft Verts UND Indices), keine eigene Re-Herleitung aus der Vertex-Zahl.
            m_RibbonHasMesh = m_RibbonPendingBuilt && m_RibbonSystem.HasContent;
            m_RibbonDirty = false;
            // V441.0 (Double-Buffer-SWAP): der frisch gebaute Agg-Stand (Back) wird JETZT Front —
            // atomar mit dem Mesh-Upload; Draw/Pulse zeichnen ab sofort exakt den Stand, den das
            // Mesh zeigt (vorher divergierten Cache und Mesh 1+ Frames). Noch laufende Leser des
            // alten Front halten ihre eigene Struct-Kopie (Tausch fuer sie transparent); der
            // naechste Agg-Lauf auf dem alten Front haengt via m_FrontReadHandle an ihnen.
            // Swap auch bei leerem Mesh (LOD fern): der Agg-Stand ist trotzdem der neueste.
            (m_Cache, m_CacheBack) = (m_CacheBack, m_Cache);
            (m_HotspotCache, m_HotspotCacheBack) = (m_HotspotCacheBack, m_HotspotCache);
            (m_GwCache, m_GwCacheBack) = (m_GwCacheBack, m_GwCache); // V442.32
            // V442.30 (Zessons [4]): Daten-Teil des Panel-Zustands HIER cachen (Agg completed —
            // Front-Cache und Diag-Slot 105 = belegte Grid-Zellen des letzten echten Laufs sind
            // fertig geschrieben) und event-getrieben pushen — NUR bei Aenderung (Zustand oder
            // Wolkenzahl). Kein Frame-Throttle (N24: friert bei Pause ein — hier gibt es bei Pause
            // schlicht keine neuen Staende, der Push bleibt aus).
            m_HotspotDataCount = m_HotspotCache.Length;
            m_HotspotDataState = m_HotspotDataCount > 0 ? 2 : (m_DiagStats[DIAG_HOTSPOT_CELLS] > 0 ? 3 : 1);
            // V442.31: Deckel-Flag — Slot 140 (akzeptierte Cluster VOR dem Zeichen-Deckel, produktiv
            // seit V442.31; im Kopier-Pfad bleibt er wie der Cache vom letzten echten Lauf stehen)
            // groesser als die gezeichnete Wolkenzahl => es gibt mehr signifikante Gebiete als
            // der Slider zulaesst -> Badge "n+".
            m_HotspotDataCapped = m_DiagStats[DIAG_HOTSPOT_ACCEPTED] > m_HotspotDataCount;
            PushHotspotStateIfChanged();
            // V442.34: GW-Kachelzustand aus dem frischen Front (Segmente im Ausschnitt) — bei ausgeschalteter
            // Option ist der Front leer (Agg-Clear), der Getter liefert dann ohnehin 0.
            m_GwDataState = m_GwCache.Length > 0 ? 2 : 3;
            PushGwStateIfChanged();
            // V441.5b (Flaechencheck-NIEDRIG): Der erste Pollution-Lauf war unkalibriert-gruen;
            // sobald der Lauf die Norm gesetzt hat, EINEN Nach-Rebuild erzwingen — schliesst das
            // Gruen-Fenster auch bei PAUSE + ruhender Kamera (Timer ist pause-gated, sonst kaeme
            // kein Trigger). Agg ist hier completed (m_RibbonHandle transitiv) -> Read sicher.
            if (m_PollutionNormWasUncalibrated && m_PollutionNormState[0] > 1e-6f)
            {
                m_PollutionNormWasUncalibrated = false;
                m_ForceRebuild = true;
            }
            // V441.29: der Volumen-Erstlauf-Trigger entfiel — mit dem festen Anker gibt es keinen
            // unkalibrierten ersten Bau mehr, den ein Nachlauf einholen muesste.
        }
        // V429.1: Puls-Upload (Vorframe-Daten) — 1-Frame-Latenz-Pattern, nie ein Stall
        if (m_PulsePending && m_PulseHandle.IsCompleted)
        {
            m_PulseHandle.Complete();
            // V441.22: Puls-Upload laeuft JEDEN Frame — hier zaehlt die SPITZE, nicht der
            // Mittelwert (ein einzelner 8ms-Upload ist ein sichtbarer Ruckler, auch wenn der
            // Schnitt gut aussieht). Max wird nach jeder Log-Zeile zurueckgesetzt.
            long pulseStart = System.Diagnostics.Stopwatch.GetTimestamp();
            m_PulseVertCount = m_RibbonSystem.UploadPulses(m_PulseVerts.AsArray(), m_PulseIndices.AsArray(), m_PulseColors.AsArray(),
                m_PulseBounds[0], m_PulseBounds[1]); // V429.2b: fuer Stats; V440.2 (P3): Job-AABB
            m_GwVertCount = (int)m_PulseBounds[3].x; // V442.33: Job ist completed (oben) — Main-Thread-Read sicher
            m_GwStretch = m_PulseBounds[3].z;        // V442.34: Raster-Streckfaktor des GW-Budgets (1 = keine Klemme)
            float pulseMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - pulseStart) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            if (pulseMs > m_PulseUploadMaxMs)
                m_PulseUploadMaxMs = pulseMs;
            m_PulseMeshHas = m_PulseVertCount >= 3 && m_RibbonSystem.PulseHasContent;
            m_PulsePending = false;
        }

        // V440.1 (P3-REBUILD, Richter-akzeptiert): Unter Last (Governor-Tier>=2) duerfen
        // KAMERA-getriggerte Rebuilds (Schwenk/Zoom feuern sonst potenziell JEDEN Frame die
        // teuerste Job-Kette) nur noch alle 4 bzw. 8 Frames — Netz-Aenderung/Timer/Force
        // bleiben SOFORT (Bauen/Toggle darf nie laggen). Das Ribbon zeichnet dazwischen den
        // Cache weiter (kein Loch, nur traegere Aktualisierung waehrend Schwenks unter Last).
        // Tier 0/1: unveraendert 1x/Frame moeglich = keine Optik-Aenderung bei normaler Last.
        m_FramesSinceRebuild++;
        int rebuildMinFrames = m_GovernorTier >= 4 ? 8 : m_GovernorTier >= 2 ? 4 : 1;
        bool cameraTriggerAllowed = m_FramesSinceRebuild >= rebuildMinFrames;
        // V441.0 (EIN-REBUILD-IN-FLIGHT): solange der letzte Agg->Ribbon-Lauf nicht abgeholt ist,
        // startet KEIN neuer — Kamerafahrten konnten vorher mehrere teure Ketten stapeln (Worker
        // verstopft, Governor hochgejagt). Timer/Kamera/Zoom/Force sind persistente Bedingungen
        // und feuern beim naechsten offenen Gate; NUR netChanged ist fluechtig (Updated/Deleted
        // verschwinden am Frame-Ende) -> bei geschlossenem Gate in m_ForceRebuild latchen.
        // V441.12 (Preflight P6-Fund): Latch auch bei !hasViewer — das Gate unten verlangt hasViewer;
        // ohne Latch ging der fluechtige Netz-Trigger im Fotomodus o.ae. verloren (bei Pause heilt
        // ihn nicht mal der Timer). Bedingung = exakt "Gate kann diesen Frame nicht konsumieren";
        // kein Doppel-Feuer: konsumiert das Gate, resettet es m_ForceRebuild selbst.
        if (netChanged && (m_RibbonDirty || !hasViewer))
            m_ForceRebuild = true;
        // V441.39: Rebuild-Wunsch, der am EIN-REBUILD-IN-FLIGHT-Gate scheitert (s. Feld-Kommentar).
        // Bedingung ist die exakte Negation des Gates unten (m_RibbonDirty statt !m_RibbonDirty),
        // beide sind damit disjunkt — pro Frame zaehlt hoechstens eines von beiden.
        if (hasViewer && m_RibbonDirty && (netChanged || timerElapsed || m_ForceRebuild
            || (cameraTriggerAllowed && (cameraMoved || zoomChanged))))
            m_RebuildBlocked++;
        if (hasViewer && !m_RibbonDirty && (netChanged || timerElapsed || m_ForceRebuild
            || (cameraTriggerAllowed && (cameraMoved || zoomChanged))))
        {
            m_FrameCounter = 0;
            m_FramesSinceRebuild = 0; // V440.1 (P3-REBUILD)
            // V441.39: Ausloeser-Histogramm. Die Prioritaets-Kette ist ZEICHENGLEICH zu der in
            // der Stats-Zeile unten ("Ausloeser=...") — sonst wuerde das Histogramm etwas anderes
            // zaehlen als die Zeile daneben anzeigt, und beide zusammen waeren unbrauchbar.
            // Bei mehreren gleichzeitig wahren Bedingungen gewinnt die erste (Konvention, nicht
            // Genauigkeit): das ist fuer die Cache-Frage ohne Belang, weil Netz/Timer selten sind.
            if (netChanged) m_TrigNet++;
            else if (timerElapsed) m_TrigTimer++;
            else if (cameraMoved) m_TrigCamera++;
            else if (zoomChanged) m_TrigZoom++;
            else m_TrigForce++;
            // V442.29 (Audit C1, Herleitung an HOTSPOT_RECOMPUTE_S): Recompute-Gate der Ziel-
            // Hotspots — Force (Toggle/TimeMode/Load) und Netz-Aenderung rechnen SOFORT neu;
            // sonst nur bei neuer Sample-Generation UND >= RECOMPUTE_S seit dem letzten echten
            // Lauf. Kamera-/Zoom-Rebuilds dazwischen kopieren den vorigen Stand (Job).
            long nowTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            int sampleGen = m_VehicleSampleSystem.PublishGeneration;
            bool hotspotRecompute = m_ForceRebuild || netChanged
                || (sampleGen != m_LastHotspotGen
                    && (nowTicks - m_LastHotspotComputeTicks) >= (long)(HOTSPOT_RECOMPUTE_S * System.Diagnostics.Stopwatch.Frequency));
            if (hotspotRecompute)
            {
                m_LastHotspotGen = sampleGen;
                m_LastHotspotComputeTicks = nowTicks;
                m_HotspotRecomputes++;
            }
            m_ForceRebuild = false;
            m_LastAggFocusDist = focusDist; // V428.2: Referenz fuer den Zoom-Delta-Trigger
            // V427.11: Fokus-XZ + Kamerahoehe merken (Vergleichsbasis der naechsten Gate-Pruefung)
            m_LastAggCamPos = new float3(focusXZ.x, camPos.y, focusXZ.y);

            // V427.12: Debug-Stats (Zessons-Testrunden) — Zahlen der VORIGEN Aggregation (laengst fertig,
            // Main-Thread-Read sicher). Zeigt Cap-Auslastung + Fokus/Cull live im Log.
            if (Mod.IsDebugLoggingEnabled)
                // V427.22 (P4): Diagnose-Netz-Zaehler der VORIGEN Aggregation mitgeloggt (gleiches
                // Sicherheitsargument wie m_Cache.Length oben — laengst fertig, Main-Thread-Read sicher).
                Mod.LogDebug($"[FlowRivers-Stats {FLOW_BUILD_TAG}] Baender={m_Cache.Length}/{MAX_INSTANCES} Hotspots={m_HotspotCache.Length} GwSeg={m_GwCache.Length}/Verts={m_GwVertCount}/Stretch={m_GwStretch:F2} Cand={m_DiagStats[DIAG_CAND_TOTAL]}/{m_DiagStats[DIAG_CAND_USED]} Yield={m_CandYieldEma:F2} Cap={m_CandidateCap} CamH={camPos.y:F0}m Fokus={focusDist:F0}m Cull={cullRadius:F0}m Ausloeser={(netChanged ? "Netz" : timerElapsed ? "Timer" : cameraMoved ? "Kamera" : zoomChanged ? "Zoom" : "Force")} NodeBudgetSkips={m_DiagStats[0]} ConnArmMiss={m_DiagStats[1]} UTurnDrops={m_DiagStats[2]} TrimmExtrem={m_DiagStats[3]} EdgeBudgetDrops={m_DiagStats[7]} RibbonVerts={m_RibbonVertCount} PulseVerts={m_PulseVertCount} Governor={m_GovernorTier}/Cap{govLoadCap} FrameEma={m_FrameTimeEmaMs:F1}ms"); // V428.0: Drossel-Effekte von Optik-Bugs unterscheidbar (E7); V441.16: +Eigenlast-Deckel

            // V442.24..V442.31: Hotspot-Kennzahlen — eigene Zeile (die Stats-Zeile oben ist die
            // zeichenfeste Vergleichsbasis aller Runden). Main-Thread-Read des Front-Caches —
            // gleiches Sicherheitsargument wie m_HotspotCache.Length in der Zeile darueber (voriger
            // Lauf, laengst fertig). Gate auf m_ShowHotspots statt Length>0 (V442.26: eine Diagnose,
            // die im Versagensfall verstummt, ist keine).
            // V442.31 LOG-RUECKBAU (Zessons: nur behalten, was in PRODUCTION als Debug-Log nuetzt —
            // Forum-Frage "warum sehe ich nichts / zu wenig / komische Wolken?"):
            //   n/Limit       gezeichnete Wolken und der Slider-Deckel (n < Limit und Akzeptiert > n
            //                 kann es nicht geben — sonst Bug);
            //   avgR/maxR     Wolkengroesse (Deckel HOTSPOT_RADIUS_MAX 492 m; maxR klebt = Herleitung);
            //   bulged        Wolken mit Zufahrts-Beule (0 bei n>0 = ruhige Stadt oder Kennlinie);
            //   Zellen/Masse  DestGrid-Fuellstand (0 = Sampling liefert nichts -> Sample-Kette lesen);
            //   Peaks -> Akzeptiert -> n   der Trichter (Signifikanz ist die Aussage-Grenze; Akzeptiert
            //                 > n = Slider-Deckel greift, Badge zeigt "n+");
            //   Laeufe        echte Cluster-Laeufe kumulativ (Recompute-Gate arbeitet?);
            //   Sample: Ziele/Grid/OC/Mieter   Fahrzeuge mit Ziel -> davon im Grid -> Aussen-
            //                 verbindungen (bewusst nicht im Grid) -> per Mieter aufgeloest.
            // Die Kalib-Zeile (Prominenz-/Dichte-Histogramme, Stabil/Drift, HystHalt, Capped, Ketten,
            // Rausch, Form, Overlap, Zugeordnet, Absorbiert) ist mit Testrunde 14 abgeschlossen und
            // ausgebaut — jede Konstante ist dort mit Zahl belegt (workspace/2026-08-19/
            // V442_30_Testrunde14_Auswertung.md); die Beweiszettel der Runden 9-14 stehen in den
            // Reports, nicht mehr im Code.
            if (Mod.IsDebugLoggingEnabled && m_ShowHotspots)
            {
                float hotspotRSum = 0f, hotspotRMax = 0f;
                int hotspotBulged = 0;
                for (int hi = 0; hi < m_HotspotCache.Length; hi++)
                {
                    hotspotRSum += m_HotspotCache[hi].m_Radius;
                    hotspotRMax = math.max(hotspotRMax, m_HotspotCache[hi].m_Radius);
                    if (m_HotspotCache[hi].m_BulgeA.z > 0f) hotspotBulged++;
                }
                int hn = m_HotspotCache.Length;
                Mod.LogDebug($"[FlowRivers-Hotspots {FLOW_BUILD_TAG}] n={hn}/Limit{m_HotspotLimit} avgR={(hn > 0 ? (hotspotRSum / hn).ToString("F0") : "-")}m maxR={hotspotRMax:F0}m bulged={hotspotBulged} | Zellen={m_DiagStats[DIAG_HOTSPOT_CELLS]} Masse={m_DiagStats[106]} Peaks={m_DiagStats[108]} Akzeptiert={m_DiagStats[DIAG_HOTSPOT_ACCEPTED]} Laeufe={m_HotspotRecomputes} | Sample: Ziele={m_DiagStats[102]} Grid={m_DiagStats[103]} OC={m_DiagStats[112]} Mieter={m_DiagStats[104]}");
            }

            // V441.21 (MESSEN STATT WAHRNEHMEN, Zessons-Direktive): ZWEITE Zeile mit den Erhebungen,
            // die bisher nur ueber Zessons' Auge zu beantworten waren. Bewusst getrennt — die
            // Stats-Zeile oben ist die Vergleichsbasis ALLER bisherigen Testrunden und bleibt
            // Zeichen fuer Zeichen unveraendert (sonst waeren alte Logs nicht mehr gegen neue zu
            // halten); eigenes Tag "FlowRivers-Diag" fuer gezieltes Greppen. Beide Zeilen zeigen
            // den Stand des VORIGEN Laufs; Lese-Sicherheit s. Feld-Kommentar m_RibbonDiag.
            // Gezaehlt wird IMMER (die Inkremente im Job sind gratis), geloggt nur bei Debug.
            if (Mod.IsDebugLoggingEnabled)
            {
                int weldTry = m_RibbonDiag[9], weldHit = m_RibbonDiag[10];
                // V441.39: Governor-Verteilung als Prozent-Kette c0..c4. Schleife statt fester
                // Aufzaehlung, damit ein kuenftiges GOV_MAX_TIER nicht still eine Stufe abschneidet.
                int govFrames = 0;
                for (int gi = 0; gi <= GOV_MAX_TIER; gi++)
                    govFrames += m_GovTierFrames[gi];
                string govHisto = "-";
                if (govFrames > 0)
                {
                    govHisto = string.Empty;
                    for (int gi = 0; gi <= GOV_MAX_TIER; gi++)
                        govHisto += (gi > 0 ? "/" : string.Empty) + (m_GovTierFrames[gi] * 100 / govFrames);
                }
                // V441.37: 9 Stopps, Block ab Slot 32 (s. AggregateJob).
                int hSum = 0;
                for (int hi = 0; hi < 9; hi++) hSum += m_DiagStats[32 + hi];
                // Rampen-Histogramm als Prozent-Verteilung ueber die 5 Farbstopps (c0 = Stillstand
                // ... c4 = frei; Einteilung nach naechstgelegenem Stopp). DAS ist die objektive
                // Antwort auf "brauchen wir mehr Farbstufen?": klebt alles in 1-2 Faechern, ist die
                // VERTEILUNG das Problem und kein zusaetzlicher Stopp wuerde daran etwas aendern
                // (dann hilft nur eine andere Norm/Kennlinie); ist sie breit, traegt die Rampe und
                // feinere Stufung lohnt wirklich.
                // V441.49: Ehrlichkeits-Marker (s. m_LastScheduleVerbose). Steht er da, sind
                // die verbose-gated Erhebungen (FillDelta, Naht-Raster, ULP-Nachbar-Scan) in
                // DIESER Zeile noch nicht erhoben — die naechste Zeile traegt die echten Werte.
                string verboseMark = m_LastScheduleVerbose ? string.Empty : " [MESSUNG WAR AUS — Werte folgen ab naechster Zeile]";
                Mod.LogDebug($"[FlowRivers-Diag {FLOW_BUILD_TAG}]{verboseMark} "
                    + $"Rampe%(c0..c8)={(hSum > 0 ? $"{m_DiagStats[32] * 100 / hSum}/{m_DiagStats[33] * 100 / hSum}/{m_DiagStats[34] * 100 / hSum}/{m_DiagStats[35] * 100 / hSum}/{m_DiagStats[36] * 100 / hSum}/{m_DiagStats[37] * 100 / hSum}/{m_DiagStats[38] * 100 / hSum}/{m_DiagStats[39] * 100 / hSum}/{m_DiagStats[40] * 100 / hSum}" : "-")} "
                    // V442.1 (RUECKBAU-Logpflege): SankeyDegradiert/Geo/Budget entfernt — die
                    // Zaehler lebten im geloeschten Sankey-Treiber und waeren nur noch tote Nullen
                    // gewesen (Diagnose-Irrefuehrungs-Klasse: "0" saehe wie ein Befund aus).
                    + $"(n={hSum}) "
                    + $"SplitLaneDirs={m_DiagStats[8]} PhantomLanes={m_DiagStats[9] / 100f:F2} "
                    + $"| Step={m_RibbonDiag[1] / 100f:F1}m/Max{m_RibbonDiag[11] / 100f:F1}m "
                    + $"Klemme={(m_RibbonDiag[2] == 1 ? "DECKEL" : m_RibbonDiag[2] == 2 ? "BOEDEN" : "nein")} "
                    // V442.17: RealVerts (Slot 5) im SELBEN Lauf neben der Schaetzung — Schaetzguete x/y
                    + $"WollteStep={m_RibbonDiag[3] / 100f:F1}m EstVerts={m_RibbonDiag[0]}k/Real={m_RibbonDiag[5] / 1000}k FloorSegs={m_RibbonDiag[4]} "
                    // V442.13 (RUECKBAU 2B, Logpflege): Kehle/Kante/Verjuengung entfernt — ihre
                    // Schreiber (EmitRibbon-Sankey-Profilpfad) sind gefallen; Dauernullen haetten
                    // die naechste Testrunde fehlgeleitet (Diagnose-Irrefuehrungs-Klasse).
                    // V441.34: AderMax = Treffer am BAUZEIT-Deckel. WClampMin/Max messen die
                    // GEZEICHNETEN Clamps und konnten diesen nie sehen — solange er bei 5m stand,
                    // klemmte er ab 4 Spuren jede Strasse auf dieselbe Breite, unbeobachtet.
                    // Erwartung nach der Anhebung auf 11m: nahe 0 (nur noch degenerierte Prefabs).
                    + $"WClampMin={m_RibbonDiag[7]} WClampMax={m_RibbonDiag[8]} AderMax={m_DiagStats[31]} "
                    // V441.45: MISS jetzt nach URSACHE getrennt. "Raster" = der Partner lag im
                    // Nachbarblock des 0,25m-Rasters, war also DA und wurde nur von der
                    // Zellzuordnung getrennt — das waere ein echter, behebbarer Fehler und
                    // widerlegte zugleich die Zusicherung "Anker sind bitgleich" bei
                    // RegisterWeld. Der Rest ist der harmlose Cull-Rand (Gegenpart ausserhalb
                    // des sichtbaren Bereichs, strukturell unvermeidbar). Steht Raster auf 0,
                    // ist die Bitgleichheit ingame bestaetigt und der Rasterschluessel unbedenklich.
                    + $"Naht={weldHit}/{weldTry}{(weldTry > 0 && weldHit < weldTry ? $" (MISS {weldTry - weldHit}, davon Raster={m_RibbonDiag[27]})" : "")} "
                    // V441.23 (j): trennt "Fix greift nicht" von "Fix wirkt nicht" — LaneGeo ist die
                    // Zahl der Edge-Richtungen auf echter Lane-Geometrie, Offset der Rest-Fallback.
                    // V441.29: dritter Pfad "Fit" (Teilstueck-Abtastung). ERWARTUNG fuer die naechste
                    // Runde: Offset sollte gegen ~0 gehen und Fit den alten Offset-Wert uebernehmen
                    // (im Test 5 waren das 2108 von 4319 Richtungen = 49% des Netzes). Bleibt Offset
                    // hoch, greift der Fit nicht — dann fehlen Anker oder Abtastpunkte, nicht Qualitaet.
                    // V442.1 (RUECKBAU-Logpflege): FaecherSchraeg, FaecherWache, ExitLane, Dock/
                    // Mismatch/NanDock/NoCol, SlotMask und PeelFix entfernt — saemtliche Zaehler
                    // lebten im geloeschten Sankey-Treiber (write-never seit Phase 1); ihre
                    // Dauernullen haetten die naechste Testrunde aktiv fehlgeleitet.
                    // FillDelta bleibt: misst eine EDGE-Eigenschaft (FINDING 4/V441.43), Erhebung lebt.
                    + $"| FillDelta={(m_DiagStats[54] < 0 ? "-" : (m_DiagStats[54] / 1000f).ToString("F3"))}/max{m_DiagStats[55] / 1000f:F3} (n={m_DiagStats[56]}) "
                    // V442.13 (RUECKBAU 2B, Logpflege): Morph/Winkel/JoinSchwenk/JoinFill/Cap/
                    // JoinKante entfernt — saemtliche Schreiber lagen im Sankey-Naht-Apparat
                    // (Peel-/Join-Morphs, Kanten-Docks); seit dem Schnitt Dauernullen.
                    // Bilanz/ExitStufe/ColCap/SeitVor ebenso. ExitMap/MissNah LEBEN: der
                    // Loft-Ziel-Mund liest die Exit-Naht-Map (Quote + ULP-Fang unveraendert).
                    + $"| ExitMap={m_DiagStats[79]}/{m_DiagStats[79] + m_DiagStats[80]} (MissNah={m_DiagStats[84]}) " // V441.88/91
                    // V441.95: Mouth-Map-Quote (Einlauf-Spiegel der ExitMap). V441.97-KORREKTUR:
                    // Hier stand "FillDelta soll gegen 0 fallen" — FALSCH ZUGEORDNET: FillDelta
                    // misst |EndVol - BandVol| der EDGE selbst (Stadt-Eigenschaft, FINDING-4-
                    // Nachweis) und KANN sich durch die Map nie bewegen. Die Map-Wirkung zeigt
                    // die Quote hier + die Optik der Einlauf-Naht.
                    + $"MouthMap={m_DiagStats[87]}/{m_DiagStats[87] + m_DiagStats[88]} "
                    // V442.6 [1b]: Pass-Through-Loft-Quote (Hit/2-Arm-Nodes) — validiert die
                    // 15-Grad-Schwelle: ~0% = Schwelle zu hoch (Knicke bleiben), sehr hohe
                    // Quote = Schwelle zu tief (Vertex-Budget-Druck durch Gerade-Lofts).
                    + $"PassLoft={m_DiagStats[5]}/{m_DiagStats[4]} "
                    // V442.13 (RUECKBAU 2B, Logpflege): Release (V441.104-Divergenz-Abloesung)
                    // entfernt — der Schreiber sass in der Sankey-Slot-Bindung.
                    // V442.0 (MOUTH-LOFT): Loft=Baender im Bild; Fold=gekippte Querschnitte
                    // (Innenkante ueberholt bei extrem engen Radien — Soll 0, sonst Architektur-
                    // Doc §6.2 nachziehen).
                    // [KOMMENTAR-KORREKTUR V442.19, Befund des Vermaechtnis-Experiments — von
                    // BEIDEN Opus-Probanden unabhaengig gefunden, am Code trianguliert]: Hier
                    // stand "Grundgesamtheits-Regel: Fold ohne Loft-Zahl waere blind" — das
                    // ERFUELLTE die Regel nicht: Fold zaehlt STUETZSTELLEN (foldHits-Summe,
                    // MeshJobs :483), Loft zaehlt BAENDER (:376) — verschiedene Einheiten, kein
                    // echtes x/y. Aus Fold=10/Loft=1224 ist NICHT ablesbar, ob EIN Band ueber
                    // 10 Querschnitte faltet (lokalisierte Geometrie-Klasse) oder 10 Baender je
                    // einmal (Grenzfall-Rauschen) — voellig verschiedene Ursachen. Fuer die
                    // Fold-Runde gehoert die Kennzahl auf gekippte/Gesamt-Querschnitte plus
                    // FoldBands=n aufgeruestet (Beweis-Plan: workspace/2026-08-14/
                    // V442_19_Testrunde7_Umsetzung.md, Abschnitt Vermaechtnis-Experiment).
                    // V442.8 [2]: LoftDegen=Zickzack-Faenge/Bauzeit-Loft-Baender — jede gefangene
                    // Anker-Sehne war vorher eine sichtbare S-Schleife (Move-It-Geometrien);
                    // steigt die Quote ueber wenige Prozent, sind nicht Ausreisser, sondern
                    // Regelfaelle degeneriert -> Anker-Kette pruefen.
                    // V442.20: Fold jetzt als ECHTES x/y (gekippte/gesamte Querschnitte) PLUS
                    // FoldBands (wie viele Baender ueberhaupt betroffen sind) — s. MeshJobs-
                    // Kommentar. Erst diese Aufschluesselung trennt "eine pathologische
                    // Einzelgeometrie" von "Regelfall-Problem" und entscheidet, ob ein Eingriff
                    // in die Geometrie ALLER Baender ueberhaupt verhaeltnismaessig waere.
                    + $"Loft={m_RibbonDiag[59]} Fold={m_RibbonDiag[58]}/{m_RibbonDiag[56]} FoldBands={m_RibbonDiag[57]} LoftDegen={m_DiagStats[95]}/{m_DiagStats[96]} "
                    // V442.15: FitResid = max. Stuetzstellen-Residuum (m) des tangenten-gebundenen
                    // Teilstueck-Fits (Slot 98). Erwartung Testrunde 6: klein (<~1m) => die Haken
                    // waren reine Winkel-Freiheit; gross => Tangenten-Bindung kostet Form (dann
                    // Stuetzstellen-Gewichtung pruefen). 0 ohne Fit-Baender im Bild.
                    // V442.20: FitResid mit MITTEL + n neben dem Max — das blanke Max war nicht
                    // deutbar (Testrunde 7: 4,04m bei 1561 Fits, visuell aber alle Trunks
                    // spurtreu). Lesart: Mittel klein + Max gross = Einzelfall (kein Eingriff);
                    // Mittel gross = die Tangenten-Bindung kostet wirklich Form.
                    + $"| LaneGeo={m_DiagStats[16]} Fit={m_DiagStats[24]} FitResid=max{(m_DiagStats[98] / 100f).ToString("F2")}m/avg{(m_DiagStats[100] > 0 ? (m_DiagStats[99] / (float)m_DiagStats[100] / 100f).ToString("F2") : "-")}m (n={m_DiagStats[100]}) Offset={m_DiagStats[17]} "
                    // V441.104 (LANE-DIAGNOSE): mittlere Abweichung synthetische FitCurve <-> echte
                    // gemittelte Lane-Kurve an t=0.5. GROSS (>~2m) => Lane-Backbone lohnt (Bezier-
                    // Intuition bestaetigt); KLEIN => synthetisch nah genug. Read-only, keine Optik.
                    + $"LaneDev={(m_DiagStats[94] > 0 ? (m_DiagStats[93] / (float)m_DiagStats[94] / 100f).ToString("F2") : "-")}m (n={m_DiagStats[94]}) "
                    // V442.12: GW-Band-Zahl (Korridor-Umfang nach Ketten-Propagation + Mesh-Umbau).
                    + $"GW={m_DiagStats[97]} "
                    // V442.1 (RUECKBAU-Logpflege): FitCurve-Quote entfernt — zaehlte die Hebel-
                    // Zweige des geloeschten TryBuildConnectionCurve (write-never seit Phase 1).
                    // V441.25 (l) / V441.29: DIE Kalibrierungs-Zahlen, jetzt als Paar aus MITTELWERT
                    // und MAXIMUM. Das Maximum allein war die falsche Groesse (V441.28-Lehre:
                    // maxLast=1,0x sah kalibriert aus, waehrend 76% der Baender im Anschlag klebten
                    // — ein Maximum sagt eben nichts ueber die Verteilung). Beide Werte sind
                    // Vielfache der KAPAZITAET, also direkt interpretierbar: mittel~0,3x heisst
                    // "die typische Strasse laeuft auf 30% ihrer Kapazitaet".
                    // Saturiert = Anteil am OBEREN Anschlag (>= HI_MULT), wo die Rampe endet.
                    // V441.30 (JENS-BEFUND "720p-Optik"): trennt LAENGS-Aufloesung (Grad je Segment
                    // — ab ~10 sichtbare Facetten) von QUER-Weichheit (Saum-Anteil je Seite; 25 =
                    // am Deckel, also nur 50% opaker Kern) und von schlichter Duennheit (gezeichnete
                    // Breite mittel/min). Genau eine dieser drei Zahlen wird auffaellig sein.
                    + $"| Grad/Seg={(m_RibbonDiag[22] > 0 ? m_RibbonDiag[21] / m_RibbonDiag[22] / 100f : 0f):F1}"
                    + $"/max{m_RibbonDiag[20] / 100f:F1} Facetten={m_RibbonDiag[26]}/{m_RibbonDiag[22]} Saum={m_RibbonDiag[23]}% "
                    + $"BreiteGez={(m_RibbonDiag[22] > 0 ? m_RibbonDiag[24] / m_RibbonDiag[22] / 100f : 0f):F1}"
                    + $"/min{m_RibbonDiag[25] / 100f:F1} "
                    // V442.13 (RUECKBAU 2B, Logpflege): KissTaille/GoreFb (Sonderpfade) und
                    // KurvGleich (V441.62) entfernt — die Schreiber sassen im Sankey-EmitRibbon/
                    // EmitPulses. Braucht die Boot-Runde eine Parametrisierungs-Kennzahl, wird
                    // sie frisch an der Loft-Renderzeit-Mitte erhoben (die ehrlichere Quelle).
                    // V441.69/70 (NADEL-DISKRIMINATOR), auf die EDGE-Rolle reduziert (C/J/P/T-
                    // Rollen existieren nicht mehr): SCHMALSTES Bandende als Anteil der eigenen
                    // Startbreite. 1,00 = endet so breit wie es beginnt; 0,10 = Nadel.
                    // "-" = keine Edge im Clamp. Skala x100, deshalb SpitzFmt (nicht Sp — V441.70b).
                    + $"| Spitz E={SpitzFmt(m_RibbonDiag[33])} "
                    // V441.30 (JENS-FRAGE "hauen die Faktoren je STRASSE hin?"): mittlere Last je
                    // Spurzahl. Die Pro-Spur-Normierung behauptet, diese vier Zahlen seien
                    // vergleichbar — ein Gefaelle darin ist der direkte Beweis des Gegenteils.
                    // V442.1 (RUECKBAU-Logpflege): "Sankey Spreizung" und "MundReserve" entfernt —
                    // beide Erhebungen sassen im geloeschten Sankey-Treiber (write-never seit
                    // Phase 1). Die Sankey-Aussage selbst lebt im Loft weiter (Slot-Anteile aus
                    // derselben connWidthPre-Kette); eine frische Spreizungs-Kennzahl kann bei
                    // Bedarf direkt in EmitLoftBands erhoben werden.
                    // V441.41 (#2): je Klasse jetzt MIT Grundgesamtheit — ein Mittel ueber drei
                    // Baender ist Rauschen, kein Gefaelle. Erst damit ist entscheidbar, ob die
                    // Spurzahl-Abhaengigkeit statistisch traegt.
                    + $"| Last/Spuren 1={Sp(m_DiagStats[25])}(n={m_DiagStats[49]}) 2={Sp(m_DiagStats[26])}(n={m_DiagStats[50]})"
                    + $" 3={Sp(m_DiagStats[27])}(n={m_DiagStats[51]}) 4+={Sp(m_DiagStats[28])}(n={m_DiagStats[52]}) "
                    + $"| Last mittel={m_DiagStats[23] / 1000f:F2}x max={m_DiagStats[22] / 100f:F1}x "
                    + $"Anschlag={m_DiagStats[20]}/{m_DiagStats[21]} "
                    + $"Kapazitaet={VolumeCapacity:F0}{(m_VanillaVolumeNorm > 0f ? "=Vanilla" : "=eigen")}");
                // V441.48 [ZWEITE ZEILE, eigenes Tag]: Die Diag-Zeile war auf ueber ein Dutzend
                // Kennzahlengruppen angewachsen und im Log praktisch nicht mehr am Stueck lesbar.
                // Schnitt entlang der Frage, die sie beantworten: `-Diag` = WIE SIEHT ES AUS
                // (Rampe, Sankey, Naht, Breiten, Kurven, Skala), `-Perf` = WAS KOSTET ES
                // (Zeiten, Trigger, Governor, Arbeitsmengen). Beide Tags sind getrennt greppbar,
                // und ein Perf-Log laesst sich kuenftig ohne die Optik-Zahlen auswerten.
                // Die Stats-Zeile ("FlowRivers-Stats") bleibt davon voellig unberuehrt — sie ist
                // die Vergleichsbasis aller bisherigen Testrunden.
                Mod.LogDebug($"[FlowRivers-Perf {FLOW_BUILD_TAG}] "
                    // V441.22: die drei Zeiten, die ueber die naechsten Perf-Schritte entscheiden.
                    // UploadRibbon/UploadPulseMax sind ECHTE Main-Thread-Millisekunden — sind sie
                    // klein, ist der interleaved Upload (P5) gegenstandslos und der Backlog-Punkt
                    // faellt weg; Rebuild ist die Wanduhr der ganzen Agg->Ribbon-Kette (enthaelt
                    // die sRGB-Linearisierung mit real ~54k pow / ~0,6ms, s. Feld-Kommentar —
                    // die frueher hier behaupteten "180k" waren um Faktor 3 zu hoch gegriffen).
                    // V441.38: "/NF" = ueber wie viele Frames sich die Kette gezogen hat. NUR
                    // zusammen deutbar: 44ms/3F heisst "wartet auf Worker", 44ms/1F hiesse
                    // "rechnet wirklich 44ms" — ohne die Spanne ist die ms-Zahl kein Befund.
                    // V441.39: Agg getrennt (Datenerhebung inkl. Lane-Sampling/Bezier-Fits) —
                    // Ribbon-Phase = Rebuild MINUS Agg. MainThread ist echte Main-Thread-Zeit des
                    // OnUpdate-Rumpfs (Mittel/Spitze). Trigger[] beantwortet die Cache-Frage:
                    // dominiert Kamera/Zoom, wird Geometrie neu gerechnet, die sich nie geaendert hat.
                    // V441.76 [MESS-GRENZE SICHTBAR GEMACHT — der Kommentar versprach mehr, als die
                    // Methode leisten kann]: BEIDE Zeiten werden vom selben Startpunkt genommen,
                    // aber erst, wenn der Main-Thread den jeweiligen Handle als IsCompleted sieht.
                    // Laeuft die ganze Kette zwischen zwei Frames durch (beide Spannen = 1F), sind
                    // beim ersten Blick BEIDE fertig — Agg und Rebuild melden dann denselben Wert
                    // und die Differenz ist 0,0ms, obwohl der Mesh-Bau sehr wohl Zeit gekostet hat.
                    // Genau so stand es im letzten Testlauf (Agg=53,6/1F, Rebuild=53,6/1F).
                    // Die Ribbon-Phase wird deshalb EXPLIZIT ausgegeben: steht dort 0,0ms bei
                    // gleichen Frame-Spannen, ist die Trennung nicht aufgeloest (kein Befund
                    // "Ribbon ist gratis"). Erst bei mehrframigen Ketten ist sie aussagekraeftig.
                    // V442.41: Phasen-Wanduhr C/I entfernt (s. Feld-Kommentar (a)) — Agg/Rebuild als Frame-Spanne bleiben,
                    // die echten Dauern stehen in Stempel[] (Differenzen C, I-C, M-I, R-M).
                    + $"Agg={m_LastAggMs:F1}ms/{m_LastAggFrames}F Rebuild={m_LastRebuildMs:F1}ms/{m_LastRebuildFrames}F"
                    // V442.38 (c): IterThreads = Threads mit >=1 nicht-leerem Batch / Worker-Zahl, Batches = Summe,
                    // maxJeThread = Schiefe, T0 = Batches auf Thread-Index 0 ([ANNAHME] Main-Thread => erzwungenes
                    // Complete hat selbst mitgerechnet = Stall-Indikator).
                    + $" IterThreads={m_LastIterThreads}/{JobsUtility.JobWorkerCount} Batches={m_LastIterBatches} maxJeThread={m_LastIterMaxPerThread} T0={m_LastIterMainBatches}"
                    // V442.38 (e): echte Phasen-Zeitpunkte (ms ab Kettenstart; Dauern = Differenzen) + Luft bis zum
                    // naechsten OnUpdate. V442.41: 0 = Lauf war ungestempelt (Debug beim Schedule aus); Rumpf[] und die
                    // Frame-Poll-Ribbon-Phase sind entfernt (R-M ist die echte Ribbon-Dauer).
                    + $" Stempel[C={m_LastStampC:F1} I={m_LastStampI:F1} M={m_LastStampM:F1} R={m_LastStampR:F1} NextUpd={m_LastNextUpdateMs:F1}]ms"
                    + $" UploadRibbon={m_LastUploadMs:F2}ms UploadPulseMax={m_PulseUploadMaxMs:F2}ms"
                    + $" MainThread={(m_UpdateSamples > 0 ? (float)(m_UpdateMsSum / m_UpdateSamples) : 0f):F2}ms/max{m_UpdateMsMax:F2}ms ueber {m_UpdateSamples}F"
                    + $" Trigger[Netz={m_TrigNet} Timer={m_TrigTimer} Kamera={m_TrigCamera} Zoom={m_TrigZoom} Force={m_TrigForce}]"
                    // V441.39: Blockiert = Rebuild-Wunsch am In-Flight-Gate verfallen (>0 heisst:
                    // die Kette ist zu langsam fuer die Trigger-Rate, der User sieht veraltete
                    // Baender). LaneBesuche = ARBEITSMENGE des Agg-Jobs (Kostentreiberin: 4x
                    // SampleLaneAt je Lane) — erst damit ist "was kostet Agg" gemessen statt
                    // hochgerechnet. GovTier% = Verteilung ueber ALLE Frames (Dauerdrosselung
                    // sichtbar, V441.16-Bugklasse). FrameMax = Ruckler, die die EMA wegglaettet.
                    // V441.41 (#4): GETRENNT nach Edge- und Arm(Connector)-Seite. Die alte
                    // Einzelzahl zaehlte nur die Edge-Schleife und war damit eine Untergrenze.
                    + $" Blockiert={m_RebuildBlocked} PulsSkips={m_PulseSkips} LaneBesuche E={m_DiagStats[41]}/A={m_DiagStats[42]}"
                    // V442.6 [1b]: Boot-Abdeckung — BootRadius = Fokus-Distanz des Budget-Schnitts
                    // in m (-1 = Budget reichte fuer alle), Boote=emittiert/kandidaten. Lesefenster
                    // wie m_PulseBounds[0/1] (Werte des letzten fertigen Puls-Jobs).
                    + $" BootRadius={m_PulseBounds[2].x:F0}m Boote={(int)m_PulseBounds[2].y}/{(int)m_PulseBounds[2].z}"
                    // V442.19-Polish [SELBSTKORREKTUR]: die hier zunaechst ergaenzte Hotspots-Kennzahl
                    // ist wieder RAUS — die Stats-Zeile oben traegt `Hotspots=` seit jeher (ein Grep
                    // aufs Log-Format vor dem Einbau haette es gezeigt). Deutung dort: 0 = Toggle aus
                    // ODER DestGrid leer (z.B. Toggle waehrend PAUSE — Sampling friert P1-konform ein,
                    // Daten kommen erst ~16 Sim-Ticks nach dem Weiterlaufen).
                    + $" GovTier%={govHisto} FrameMax={m_FrameMsMax:F1}ms"
                    // V442.43: Eigenlast-Regler-Stand (EMAs, kein Fenster): main = Rumpf inkl. Uploads je Frame, stall = Verdraengungs-
                    // Schaetzer (gepaart, bereinigt) x Kette-Anteil, share = (main+stall)/FrameEma — die Zahl, an der SHARE_UP/DOWN haengen.
                    // KetteAnteil = m_OwnChainFracEma (wie oft wir ueberhaupt arbeiten). Deutung: share < 3 % => Tier faellt; >= 12 % bei
                    // FrameEma > 40 => Tier steigt; dazwischen Hysterese.
                    + $" Own[main={m_LastOwnMainMs:F2} stall={m_LastOwnStallMs:F2} share={m_LastOwnShare * 100f:F1}% KetteAnteil={m_OwnChainFracEma * 100f:F0}%]"
                    // V442.38 (b): der Stall-Beweis als Zahl — Frame-Dauern je Topf (s. Feld-Kommentar m_FrameSchedMax).
                    // V442.43: FreiBew = Teilmenge von Frei mit bewegter Kamera — die FAIRE Baseline fuer Sched/Kette (die sind fast immer
                    // Schwenk-/Zoom-Frames). Kette minus FreiBew = bereinigte Verdraengung; Kette minus Frei ist kamera-verzerrt.
                    + $" Frame[Sched={(m_FrameSchedN > 0 ? (float)(m_FrameSchedSum / m_FrameSchedN) : 0f):F1}/{m_FrameSchedMax:F1}ms({m_FrameSchedN})"
                    + $" Kette={(m_FrameChainN > 0 ? (float)(m_FrameChainSum / m_FrameChainN) : 0f):F1}/{m_FrameChainMax:F1}ms({m_FrameChainN})"
                    + $" Frei={(m_FrameFreeN > 0 ? (float)(m_FrameFreeSum / m_FrameFreeN) : 0f):F1}/{m_FrameFreeMax:F1}ms({m_FrameFreeN})"
                    + $" FreiBew={(m_FrameFreeMovN > 0 ? (float)(m_FrameFreeMovSum / m_FrameFreeMovN) : 0f):F1}/{m_FrameFreeMovMax:F1}ms({m_FrameFreeMovN})]");
                m_PulseUploadMaxMs = 0f; // Spitzen-Fenster bis zur naechsten Zeile neu oeffnen
                // V441.39: Main-Thread-Fenster ebenfalls neu oeffnen (Mittel/Spitze beziehen sich
                // damit immer auf den Abschnitt SEIT der letzten Zeile, nicht auf die Session).
                // Die Trigger-Zaehler bleiben BEWUSST kumulativ — s. Feld-Kommentar.
                m_UpdateMsMax = 0f;
                m_UpdateMsSum = 0.0;
                m_UpdateSamples = 0;
                // V441.39: FrameMax ebenfalls fenster-basiert. Trennlinie bewusst: Momentan-LAST
                // (MainThread, UploadPulseMax, FrameMax) wird pro Fenster gemessen, HAEUFIGKEITEN
                // (Trigger, Blockiert, PulsSkips, GovTier%) bleiben kumulativ — eine Verteilung
                // ueber ein Ein-Zeilen-Fenster waere keine Verteilung.
                m_FrameMsMax = 0f;
                // V442.38 (b): Toepfe sind Momentan-LAST wie FrameMax => gleiches Fenster.
                m_FrameSchedMax = m_FrameChainMax = m_FrameFreeMax = 0f;
                m_FrameSchedSum = m_FrameChainSum = m_FrameFreeSum = 0.0;
                m_FrameSchedN = m_FrameChainN = m_FrameFreeN = 0;
                m_FrameFreeMovMax = 0f; m_FrameFreeMovSum = 0.0; m_FrameFreeMovN = 0; // V442.43 (gleiches Fenster; die Own-EMAs sind fensterlos)
            }
            // ---- PHASE A: Aggregation (gated) ---- V427.11: um den BLICKPUNKT zentriert
            // V441.26: Vanilla-Saettigung einmalig auslesen (No-op ab dem zweiten Aufruf).
            EnsureVanillaVolumeNorm();
            Bounds2 cullBounds = new Bounds2(focusXZ - cullRadius, focusXZ + cullRadius);

            // TimeFactors EXAKT nach Vanilla (TrafficFlowSystem.cs:315-317) — max()-Term = Mitternachts-Wrap, NICHT weglassen (GAP-02)!
            // V427.4 (Feature 2): Custom-Zeit (m_TimeMode == 5) nutzt dieselbe Dreiecksfenster-Interpolation wie
            // "Jetzt" — nur die Zeitquelle wechselt von normalizedTime auf den User-gewaehlten Viertelstunden-Slider.
            // Dadurch bleibt das weiche Ueberblenden zwischen den 4 Tageszeit-Buckets fuer JEDE gewaehlte Uhrzeit erhalten.
            float num = m_TimeMode == 5 ? (m_TimeQuarter / 4f) / 6f : m_TimeSystem.normalizedTime * 4f;
            float4 timeFactors = math.saturate(new float4(math.max(num - 3f, 1f - num), 1f - math.abs(num - new float3(1f, 2f, 3f))));

            // H1: Lookups pro Schedule refreshen (registriert zugleich die TrafficFlowSystem-Write-Dependency)
            m_RoadLookup.Update(ref CheckedStateRef);
            m_CurveLookup.Update(ref CheckedStateRef);
            m_CompositionLookup.Update(ref CheckedStateRef);
            m_PrefabCompositionData.Update(ref CheckedStateRef);
            m_PrefabRefLookup.Update(ref CheckedStateRef);    // V441.36
            m_NetLaneDataLookup.Update(ref CheckedStateRef);  // V441.36
            m_DeletedLookup.Update(ref CheckedStateRef);
            m_TempLookup.Update(ref CheckedStateRef);
            m_PollutionLookup.Update(ref CheckedStateRef); // V427.4
            m_EdgeLookup.Update(ref CheckedStateRef); // V427.4: Feature 3
            m_EdgeGeometryLookup.Update(ref CheckedStateRef); // V442.32
            m_CustomTrafficLightsLookup.Update(ref CheckedStateRef); // V427.4: Feature 3
            m_SubLaneLookup.Update(ref CheckedStateRef); // V427.6
            m_EdgeLaneLookup.Update(ref CheckedStateRef); // V427.6
            m_MasterLaneLookup.Update(ref CheckedStateRef); // V427.6
            m_LaneFlowLookup.Update(ref CheckedStateRef); // V427.6
            m_NodeLookup.Update(ref CheckedStateRef); // V427.9
            m_NodeLaneLookup.Update(ref CheckedStateRef); // V427.9
            m_ElevationLookup.Update(ref CheckedStateRef); // V427.9
            m_CarLaneLookup.Update(ref CheckedStateRef); // V427.11
            m_ConnectedEdgeLookup.Update(ref CheckedStateRef); // V427.16
            m_LaneLookup.Update(ref CheckedStateRef); // V427.19

            NativeQuadTree<Entity, QuadTreeBoundsXZ> netTree = m_SearchSystem.GetNetSearchTree(readOnly: true, out JobHandle treeDeps);
            // V427.7: EdgeStats/DestGrid IMMER anbinden (Published-Maps sind persistent -> immer created;
            // ein default-Container-Feld wuerde die Job-Safety triggern). Genutzt werden sie im Job nur
            // bei ColorMode 3 / Hotspots; beide Getter liefern dieselbe Writer-Chain als Dependency.
            NativeParallelHashMap<Entity, float2> edgeStats = m_VehicleSampleSystem.GetEdgeStats(out JobHandle statsDeps);
            NativeParallelHashMap<int2, float4> destGrid = m_VehicleSampleSystem.GetDestGrid(out _); // V442.27: float4 (Zaehler, Hoehen-, x-, z-Summe)
            NativeArray<float> sampleDiag = m_VehicleSampleSystem.GetSampleDiag(out _); // V442.26: gleiche Writer-Chain — statsDeps (oben) deckt auch dieses Array
            // V442.37 (AGG-SPLIT): Options-Snapshot EINMAL (beide Jobs by-value, N27).
            // V443.38: Standalone-Welle (GW-Dashboard) — die Wellenlinie wird erzwungen; ist das Feature
            // (Baender) aus, laeuft der Iterator im GreenWaveOnly-Modus (keine Baender, keine Hotspots).
            // Die Panel-Felder m_ShowGreenWave/m_ShowHotspots selbst bleiben unangetastet (Flow-Rivers-
            // Kacheln behalten ihren Zustand fuer den Moment, in dem das Feature wieder an geht).
            bool gwOnly = m_GwStandalone && !FeatureOn;
            FlowRiversOptions options = new FlowRiversOptions
            {
                m_ColorMode = m_ColorMode,
                m_TimeMode = m_TimeMode,
                m_ProblemsOnly = m_ProblemsOnly,
                m_HideEmpty = m_HideEmpty,
                m_Colorblind = m_Colorblind,
                m_ShowGreenWave = m_ShowGreenWave || m_GwStandalone, // V427.4: Feature 3; V443.38: Dashboard erzwingt
                m_ShowHotspots = m_ShowHotspots && !gwOnly,          // V427.7: Option C; V443.38: nie im Nur-Welle-Modus
                m_HotspotLimit = m_HotspotLimit,   // V442.31: Slider-Deckel
                m_GreenWaveOnly = gwOnly,          // V443.38
            };
            // V441.0: m_FrontReadHandle in den deps — der Back, den der Merge gleich beschreibt, war vor dem
            // letzten Swap der Front; alle seine Leser (Draw/Pulse) muessen fertig sein. Die Kette ist linear
            // (Collect -> Iterate -> Merge), also haengen die deps am Anfang.
            JobHandle pass1Deps = JobHandle.CombineDependencies(
                JobHandle.CombineDependencies(base.Dependency, m_FrontReadHandle), treeDeps, statsDeps);
            // V442.37 (AGG-SPLIT) Stufe 1: Kandidaten (Cull, Filter, Fokus-Sortierung, adaptiver Cap) + Diag-Null.
            if (m_Pass1Stream.IsCreated) m_Pass1Stream.Dispose(); // defensiv — normal im Upload-Poll freigegeben
            m_Pass1Stream = new NativeStream(CAND_CAP_MAX, Allocator.Persistent);
            // V442.38 (c): Thread-Histogramm nullen — der vorige Iterate ist abgeholt (Ein-in-Flight-Gate:
            // m_RibbonHandle.Complete() im Upload-Poll deckt Merge/Iterate/Collect transitiv).
            for (int ti = 0; ti < m_IterThreadBatches.Length; ti++)
                m_IterThreadBatches[ti] = 0;
            // V442.38 (d): Maschinen-Kontext EINMAL je Prozess — ohne ihn sind alle ms-Zahlen unten nicht auf andere
            // Rechner uebertragbar (Zessons: "Traktor zieht den Baumstamm auch fluessig"). Nur bei Debug-Logging.
            if (!m_EnvLogged && Mod.IsDebugLoggingEnabled)
            {
                m_EnvLogged = true;
                Mod.LogDebug($"[FlowRivers-Env {FLOW_BUILD_TAG}] Worker={JobsUtility.JobWorkerCount} MaxJobThreads={JobsUtility.MaxJobThreadCount}"
                    + $" CPU={SystemInfo.processorCount}x '{SystemInfo.processorType}' @{SystemInfo.processorFrequency}MHz RAM={SystemInfo.systemMemorySize}MB"
                    + $" GPU='{SystemInfo.graphicsDeviceName}' VRAM={SystemInfo.graphicsMemorySize}MB API={SystemInfo.graphicsDeviceType}"
                    + $" Screen={Screen.width}x{Screen.height}@{Screen.currentResolution.refreshRateRatio.value:F0}Hz VSync={QualitySettings.vSyncCount} TargetFps={Application.targetFrameRate}"
                    + $" CandCap[{CAND_CAP_MIN}..{CAND_CAP_MAX}] Batch={CAND_BATCH} MaxInst={MAX_INSTANCES}");
            }
            CandidateCollectJob collectJob = new CandidateCollectJob
            {
                m_Tree = netTree,
                m_CullBounds = cullBounds,
                m_FocusXZ = focusXZ,
                m_Cap = m_CandidateCap,
                m_DeletedLookup = m_DeletedLookup,
                m_TempLookup = m_TempLookup,
                m_RoadLookup = m_RoadLookup,
                m_CurveLookup = m_CurveLookup,
                m_NodeLookup = m_NodeLookup,
                m_Out = m_Candidates,
                m_DiagInt = m_Pass1DiagInt,
                m_DiagFlt = m_Pass1DiagFlt,
                m_DiagStats = m_DiagStats,
            };
            m_ChainStartTicks = System.Diagnostics.Stopwatch.GetTimestamp(); // V442.38 (e): Referenz der Stempel (+ NextUpd, immer)
            // V442.41: Stempel-Jobs nur bei Debug-Logging (s. Feld-Kommentar (e)); ohne Debug = Handle direkt weiter.
            bool stampChain = Mod.IsDebugLoggingEnabled;
            JobHandle collectHandle = collectJob.Schedule(pass1Deps);
            JobHandle stampC = stampChain ? new PhaseStampJob { m_Out = m_PhaseStamps, m_Slot = 0 }.Schedule(collectHandle) : collectHandle; // V442.38 (e)
            // Stufe 2: die Arbeit je Entity PARALLEL (IJobParallelForBatch ueber CAND_CAP_MAX — leere Batches
            // returnen sofort, s. Job; kein Main-Thread-Complete zwischen den Stufen).
            FlowIterateJob iterJob = new FlowIterateJob
            {
                m_Candidates = m_Candidates,
                m_Stream = m_Pass1Stream.AsWriter(),
                m_DiagInt = m_Pass1DiagInt,
                m_DiagFlt = m_Pass1DiagFlt,
                m_ThreadBatches = m_IterThreadBatches, // V442.38 (c)
                m_TimeFactors = timeFactors,
                m_Options = options,
                m_DiagVerbose = Mod.IsDebugLoggingEnabled,
                m_EdgeStats = edgeStats,
                m_RoadLookup = m_RoadLookup,
                m_CurveLookup = m_CurveLookup,
                m_CompositionLookup = m_CompositionLookup,
                m_PrefabCompositionData = m_PrefabCompositionData,
                m_PrefabRefLookup = m_PrefabRefLookup,
                m_NetLaneDataLookup = m_NetLaneDataLookup,
                m_DeletedLookup = m_DeletedLookup,
                m_TempLookup = m_TempLookup,
                m_PollutionLookup = m_PollutionLookup,
                m_EdgeLookup = m_EdgeLookup,
                m_EdgeGeometryLookup = m_EdgeGeometryLookup,
                m_CustomTrafficLightsLookup = m_CustomTrafficLightsLookup,
                m_SubLaneLookup = m_SubLaneLookup,
                m_EdgeLaneLookup = m_EdgeLaneLookup,
                m_MasterLaneLookup = m_MasterLaneLookup,
                m_LaneFlowLookup = m_LaneFlowLookup,
                m_NodeLookup = m_NodeLookup,
                m_NodeLaneLookup = m_NodeLaneLookup,
                m_ElevationLookup = m_ElevationLookup,
                m_CarLaneLookup = m_CarLaneLookup,
                m_ConnectedEdgeLookup = m_ConnectedEdgeLookup,
                m_LaneLookup = m_LaneLookup,
                m_PollutionNormIn = m_PollutionNormState[0], // V441.5: Vorlauf-Wert (Main-Thread-Read sicher — Ein-in-Flight-Gate)
                m_VolumeCapacity = VolumeCapacity,
            };
            JobHandle iterHandle = iterJob.ScheduleBatch(CAND_CAP_MAX, CAND_BATCH, stampC); // V442.38 (e): hinter Stempel C
            JobHandle stampI = stampChain ? new PhaseStampJob { m_Out = m_PhaseStamps, m_Slot = 1 }.Schedule(iterHandle) : iterHandle;
            // Stufe 3: Merge (Budgets in Fokus-Ordnung) + Pass 2/3 + GW-Anker + Hotspots — der bisherige Job.
            AggregateFlowJob aggJob = new AggregateFlowJob
            {
                m_Candidates = m_Candidates,         // V442.37
                m_Pass1 = m_Pass1Stream,             // V442.37
                m_Pass1DiagInt = m_Pass1DiagInt,     // V442.37
                m_Pass1DiagFlt = m_Pass1DiagFlt,     // V442.37
                m_Cache = m_CacheBack,               // V441.0: Double-Buffer — Agg schreibt IMMER den Back
                m_HotspotCache = m_HotspotCacheBack, // V441.0
                m_GwSegments = m_GwCacheBack,        // V442.32: GW-Wellenlinie (Back, wird beschrieben)
                m_HotspotPrev = m_HotspotCache,      // V442.29 (Audit C1): voriger FRONT-Stand [ReadOnly] — Hysterese-Referenz + Kopier-Quelle ohne Recompute
                m_HotspotRecompute = hotspotRecompute, // V442.29 (Audit C1): Recompute-Gate (s. Rebuild-Gate oben)
                m_DiagStats = m_DiagStats, // V427.22 (P4)
                // V441.47 (PRODUCTION-SAFETY): s. Ribbon-Job — EINMAL pro Schedule vom
                // Main-Thread gelesen, im Burst-Job ist der managed Settings-Zugriff unmoeglich.
                m_DiagVerbose = Mod.IsDebugLoggingEnabled,
                m_PollutionNormState = m_PollutionNormState, // V441.5
                m_PollutionNormIn = m_PollutionNormState[0], // V441.5: Vorlauf-Wert (Main-Thread-Read sicher — Ein-in-Flight-Gate)
                m_VolumeCapacity = VolumeCapacity,           // V441.26/29: fester Anker (Vanilla-abgeleitet oder Konstante)
                // (V441.5b: das Uncalibrated-Flag wird unten direkt nach diesem Init gesetzt)
                m_EdgeStats = edgeStats, // V427.7
                m_DestGrid = destGrid,   // V427.7
                m_SampleDiag = sampleDiag, // V442.26 [T10-1]: Beweiskette Ziele/Grid/Mieter
                // V443.56 (H1 Stufe 1): 19 tote Lookup-Zuweisungen ENTFERNT (s. AggregateJob.cs-Kommentar).
                // Die 3 lebendigen Lookups fuer den Hotspot-Bulge-Vorfilter (Z1529-1530) bleiben:
                m_CurveLookup = m_CurveLookup,
                m_DeletedLookup = m_DeletedLookup,
                m_TempLookup = m_TempLookup,
                m_TimeFactors = timeFactors,
                m_Options = options,   // V427.1: Snapshot by-value (N27); V442.37: gemeinsamer Snapshot mit FlowIterateJob
            };
            // V441.5b: Erst-Kalibrierungs-Marker (s. Feld) — VOR dem Schedule gelesen, Wert von oben.
            m_PollutionNormWasUncalibrated = m_ColorMode == 2 && m_PollutionNormState[0] <= 1e-6f;
            // (V441.0: m_FrontReadHandle/treeDeps/statsDeps haengen seit V442.37 am Kettenanfang — pass1Deps oben.)
            JobHandle aggHandle = aggJob.Schedule(stampI); // V442.38 (e): hinter Stempel I
            JobHandle stampM = stampChain ? new PhaseStampJob { m_Out = m_PhaseStamps, m_Slot = 2 }.Schedule(aggHandle) : aggHandle;
            m_AggHandle = aggHandle;                                          // V441.39: getrennte Phasen-Messung (nur Poll, nie Complete)
            m_SearchSystem.AddNetSearchTreeReader(collectHandle);             // PFLICHT (N5); V442.37: den Tree liest nur noch der Collect
            m_VehicleSampleSystem.AddStatsReader(aggHandle);                  // V427.7: PFLICHT — sonst racet der naechste Sample-Writer (EdgeStats im Iterate, DestGrid im Merge => Kettenende)
            // V443.56 (H1 Stufe 2): AggregateJob aus base.Dependency GELOEST — identisch zum
            // RibbonBuildJob-Muster (V442.37, Z3813-3821). Der Merge hat nach Stufe 1 nur noch 3
            // ECS-Lookups (Deleted/Temp/Curve fuer den Hotspot-Bulge-Vorfilter) — diese Typen werden
            // fast nur bei Netz-Aenderungen geschrieben, nicht bei Fahrzeug-Spawn (das war der
            // eigentliche Trigger fuer die frame-synchrone Erzwingung ueber die 19 toten Lookups).
            // base.Dependency zeigt jetzt auf stampI (= FlowIterateJob + Stempel), den letzten Job
            // mit den vollen 22 ECS-Lookups. Der Merge laeuft frei und wird im Upload-Poll
            // (m_AggHandle.Complete() in SwapAndUpload) abgeholt.
            // SICHERHEITS-BEWEIS: Alle Main-Thread-Zugriffe auf Merge-Outputs (m_CacheBack, m_GwCacheBack,
            // m_HotspotCacheBack, m_DiagStats, m_PollutionNormState) liegen hinter m_RibbonHandle.Complete()
            // (deckt m_AggHandle transitiv) im Upload-Poll, Swap, OnGamePreload, OnStopRunning, OnDestroy.
            base.Dependency = stampI;

            // V428.0 (RIBBON Stufe 1): Mesh-Geometrie direkt nach der Aggregation bauen (liest
            // m_Cache, schreibt NUR die Ribbon-Puffer). V428.2 (Stufe 5): gebaut wird bis zum
            // EIGENEN Ribbon-Tier (RIBBON_LOD_HEIGHT, entkoppelt vom Puls-Tier); jenseits leert
            // der Job die Puffer -> Upload leert das Mesh, Strich-Fallback uebernimmt. ZoomScale
            // wird zum Rebuild-Zeitpunkt GEBACKEN (F1; Kamera- UND Zoom-Delta-Trigger halten ihn
            // frisch); Governor streckt den Abtastschritt ab Stufe 2 (E7). V442.9: auch
            // GreenWave-Koerper liegen im Mesh. (V442.19: das Gold selbst wanderte vom Overlay
            // ins PULS-Mesh — Ader + Wellen, s. PulseBuildJob; Overlay-Gold nur noch Fallback.)
            RibbonBuildJob ribbonJob = new RibbonBuildJob
            {
                m_Cache = m_CacheBack,       // V441.0: baut aus dem frischen Agg-Stand (Back)
                m_Verts = m_RibbonVerts,
                m_Indices = m_RibbonIndices,
                m_Colors = m_RibbonColors,
                m_Build = m_RibbonLodVisible, // V428.2: eigenes Tier statt Puls-Tier
                m_ZoomScale = bakedZoomScale, // V429.2: einmal berechnet
                m_FeatherScale = bakedFeatherScale, // V441.1: ungeclampte Saum-Skala
                // V442.15 (Zessons Testrunde 5, [1] "ploetzlich kantig"): Der V428.0c-Tier-Beitrag
                // (+2m/+4m ab Governor-Stufe 2) ist ENTFERNT. Beweiskette am Testrunde-5-Log:
                // Die V442.14-Boot-Heilung hob die Frame-Last (PulseVerts konstant ~80k statt
                // loechrig) -> GovTier>=2 in 34% der Zeit -> Step 6-8m statt 4m -> Facetten.
                // Der Tier stand ZUM REBUILD-ZEITPUNKT im Mesh gebacken und persistierte in
                // Niedriglast-Phasen (Zoom-Spike baut grob, Standbild bleibt grob) — exakt die
                // "Bauzeit-Deckel fuer ein Renderzeit-Problem"-Klasse. Der CPU-Spar-Effekt ist
                // seit dem async-Rebuild (V441.0) entwertet (der Job blockt keinen Frame), und
                // die Vert-/Upload-Kosten deckelt der Budget-Vorpass (RIBBON_MAX_VERTS) bereits
                // EXAKT per Stretch — zwei Deckel derselben Sorte verdeckten sich gegenseitig.
                m_SampleStep = RIBBON_SAMPLE_STEP,
                // V428.2: dynamischer Schritt-Deckel — nah gilt der 8m-Kuppen-Schutz, fern darf
                // das Budget-Gate groeber strecken (Durchhang dort subpixel; s. Konstanten).
                m_SampleStepMax = math.max(RIBBON_SAMPLE_STEP_MAX, focusDist * RIBBON_STEP_MAX_PER_DIST),
                // V441.20: Pixel-Deckel der Kruemmungs-Boeden — unterhalb der Freigrenze exakt 0
                // (= kein Deckel, Nahzoom bit-identisch zu V441.19; s. Konstanten-Herleitung).
                m_SegMinLen = math.max(0f, (focusDist - RIBBON_SEG_FLOOR_FREE_DIST) * RIBBON_SEG_MIN_LEN_PER_DIST),
                m_TerrainHeightData = m_TerrainSystem.GetHeightData(), // V438.0: Terrain-Follow
                m_BoundsOut = m_RibbonBounds, // V440.2 (P3): Job-AABB
                m_DiagOut = m_RibbonDiag,     // V441.21: Mesh-Erhebungen
                // V441.47 (PRODUCTION-SAFETY): EINMAL pro Schedule vom Main-Thread gelesen —
                // im Job selbst waere der managed Settings-Zugriff unter Burst unmoeglich
                // (Muster: blittables Snapshot, CLAUDE.md ECS-Checkliste 5).
                m_DiagVerbose = Mod.IsDebugLoggingEnabled,
                m_Colorblind = m_Colorblind, // V441.93: Rampen-Fahrt (GradientColor im Job)
            };
            // V442.7: Ghost-Writer-Strang entfiel — der Ribbon haengt direkt am Agg (Merge).
            // V442.37 (AGG-SPLIT, Teil b — NICHT mehr in base.Dependency): Der RibbonBuildJob haelt KEINE
            // ECS-Lookups (nur Back-Cache, Terrain-Heights, eigene Puffer). Stand er in base.Dependency, wurde
            // er wie der Agg von Structural Changes/Sim-Writern noch im selben Frame zu Ende gezwungen
            // (Rebuild=Agg+Ribbon in "1F", Testrunde 16) — ohne dass irgendeine Komponenten-Abhaengigkeit das
            // verlangt. Jetzt laeuft er frei auf dem Worker und wird im Upload-Poll abgeholt. Sicherheit
            // [SICHER, alle Zugriffsstellen gelesen]: jeder Main-Thread-Zugriff auf m_RibbonVerts/Indices/
            // Colors/Bounds/Diag und m_CacheBack liegt hinter m_RibbonHandle.Complete() (Upload-Poll, Swap,
            // OnGamePreload, OnStopRunning, OnDestroy; Diag-Log steht im Schedule-Block = Kette abgeholt);
            // Terrain-Heights schuetzt AddCPUHeightReader (das TerrainSystem completet registrierte Leser vor
            // dem Schreiben, Muster CarNavigationSystem); der naechste Merge schreibt den Back erst nach dem
            // Ein-in-Flight-Gate (Poll + Complete). V443.56 (H1): base.Dependency zeigt auf stampI
            // (FlowIterateJob), NICHT mehr auf den Merge — der Merge hat nach dem Lookup-Cleanup nur
            // noch 3 Lookups (Deleted/Temp/Curve) und laeuft frei (s. H1-Kommentar oben).
            // V442.38 (e): Ribbon hinter Stempel M; Stempel R hinter dem Ribbon. m_RibbonHandle = Stempel R, damit der
            // Upload-Poll (Complete) transitiv die ganze Kette inkl. aller Stempel deckt — die Lese-Sicherheit aller
            // Main-Thread-Zugriffe (Upload, Swap, Lifecycle) bleibt exakt die bisherige, nur um einen us-Job spaeter.
            JobHandle ribbonHandle = ribbonJob.Schedule(stampM);
            JobHandle stampR = stampChain ? new PhaseStampJob { m_Out = m_PhaseStamps, m_Slot = 3 }.Schedule(ribbonHandle) : ribbonHandle;
            m_TerrainSystem.AddCPUHeightReader(ribbonHandle); // V438.0: Muster CarNavigationSystem
            m_RibbonHandle = stampR;
            m_RibbonDirty = true;
            m_RebuildStartTicks = System.Diagnostics.Stopwatch.GetTimestamp(); // V441.22: Start der Kette
            m_RebuildFrames = 0; // V441.38: Frame-Spanne der Kette mitzaehlen (s. Feld-Kommentar)
            // V441.49: Verbose-Zustand DIESES Laufs merken — die naechste Diag-Zeile zeigt seine
            // Zahlen und kann damit ehrlich sagen, ob die teuren Messungen ueberhaupt liefen.
            // V442.41: derselbe Wert entscheidet im Upload-Poll, ob die Stempel dieses Laufs gueltig sind.
            m_LastScheduleVerbose = stampChain;
            // V441.39: gemeinsamer Nullpunkt fuer BEIDE Phasen — Agg- und Ribbon-Schedule liegen
            // nur Mikrosekunden auseinander, damit sind AggMs und RebuildMs direkt vergleichbar
            // und ihre Differenz ist die Ribbon-Phase.
            m_AggPhaseOpen = true;
            m_AggFrames = 0;
            m_SchedFramePending = true; // V442.38 (b): dieser Frame landet im Sched-Topf (gemessen im naechsten OnUpdate)
            m_RibbonPendingBuilt = m_RibbonLodVisible; // V428.2
        }

        // V441.0: Upload-Polls wurden VOR das Rebuild-Gate gezogen (siehe oben — Swap + Gate-Oeffnung
        // im selben Frame).
        // Sichtbarkeit pro Frame: Mesh nur zeigen, wenn Nahzoom aktiv ist UND Inhalt da ist —
        // der Overlay-Pfad springt sonst ein (kein Frame ohne Bandkoerper, egal welcher Zustand).
        // V443.38 (Standalone-Welle): ohne Baender ist das Body-Mesh leer (HasContent=false) — der
        // Mesh-Pfad muss trotzdem AKTIV sein, sonst bliebe die Wellenlinie im Puls-Mesh unsichtbar und
        // das Overlay zeichnete nur den statischen Fallback (DrawFlowJob: !m_PulseMeshActive). Der
        // Puls-Kanal rendert seit V442.24 an seinem EIGENEN Content-Gate (FlowRibbonRenderSystem.Render),
        // ein leerer Body ist dort kein Hindernis. Main-Thread-Read von m_GwCache.Length ist sicher
        // (Front, kein offener Writer — Praezedenz govLoadCap/m_Cache.Length).
        bool gwStandaloneMesh = m_GwStandalone && m_GwCache.Length > 0;
        bool ribbonActive = (m_RibbonHasMesh || gwStandaloneMesh) && m_RibbonLodVisible; // V428.2: eigenes Tier
        m_RibbonSystem.SetVisible(ribbonActive);

        // V442.7 (Zessons [7]): SnapshotFlowJob-Anstoss (V427.4 Feature 4) entfernt (Vergleich-Rueckbau).

        // V427.6: Scroll-Zeit main-thread akkumulieren (N16: Time.* NIE im Job). Laeuft BEWUSST auch bei
        // Pause weiter — die Bewegung visualisiert DATEN (Geschwindigkeit), nicht Sim-Zeit; ein bei Pause
        // eingefrorener Fluss waere eine tote Anzeige (Design-Entscheid, an Zessons gemeldet; P1-Ergaenzung).
        // V427.13b (B7): Wrap 3600 -> 86400 — der (nicht 2pi-glatte) Phasen-Mikroruck faellt damit
        // einmal pro REALTAG statt einmal pro Stunde an; float-Aufloesung bei 86400 ist weiter ~0.01s.
        m_ScrollTime = math.fmod(m_ScrollTime + UnityEngine.Time.deltaTime, 86400f);
        // V442.5 (Zessons-Idee "stufiges Aufbauen"): Staffel-Uhr des Boot-Aufbaus — waechst nur,
        // solange Boote gebaut werden (Feature an + Streak-LOD sichtbar). Der PulseBuildJob
        // blendet jedes Band zeitversetzt ein (Anker-Hash, s. EmitPulses); der 10s-Deckel haelt
        // den float klein, ab ~1.6s ist der Fade ueberall 1.
        // V442.14 (Zessons-Befund "Boote rendern lazy/unzuverlaessig", Ursache 1 von 3): Der
        // V442.5-Stand setzte die Uhr bei JEDEM unsichtbaren Frame hart auf 0 — schon ein kurzes
        // Rauszoomen ueber die Streak-LOD-Hysterese (1040m) und Zurueckzoomen startete die
        // komplette 1.6s-Aufbau-Welle NEU (erste Frames: 0 Boote, enableFade<=0-Return). Beim
        // normalen Spielen mit staendigem Zoomen waren die Boote damit DAUERND im Wieder-Aufbau.
        // Jetzt KARENZ: die Welle zuendet erst nach >=3s Unsichtbarkeit — das ist der echte
        // "Boote tauchen aus dem Nichts auf"-Moment (Feature-Aktivierung, langes Rauszoomen),
        // den die V442.5-Idee meinte; kurzes Zoom-Flackern laesst die Boote sofort voll da sein.
        if (ribbonActive && m_LodStreaksVisible)
        {
            m_PulseEnableAge = math.min(m_PulseEnableAge + UnityEngine.Time.deltaTime, 10f);
            m_PulseHiddenAge = 0f;
        }
        else
        {
            m_PulseHiddenAge += UnityEngine.Time.deltaTime;
            if (m_PulseHiddenAge >= 3f)
                m_PulseEnableAge = 0f; // Welle nur nach echtem Aus, nicht nach Zoom-Flackern
        }

        // ---- PHASE B: Draw (jeden Frame — Buffer wird engine-seitig pro Frame geleert) ----
        // 5-Schritt-Ritual (N4): GetBuffer -> Job-Feld -> Schedule(Combine) -> AddBufferWriter -> base.Dependency
        OverlayRenderSystem.Buffer buffer = m_OverlayRenderSystem.GetBuffer(out JobHandle overlayDeps);
        DrawFlowJob drawJob = new DrawFlowJob
        {
            m_Cache = m_Cache,
            m_Buffer = buffer,
            m_HotspotCache = m_HotspotCache, // V427.7: Option C
            m_GwSegments = m_GwCache,        // V442.32: Wellenlinie (Front) — nur Overlay-FALLBACK
            m_ScrollTime = m_ScrollTime, // V427.6
            m_ViewDistance = focusDist, // V427.13b: immer der stetige Fokus-Strahl (nur noch Zoom-Skala)
            m_ShowConnectorDetail = m_LodConnectorsVisible, // V427.13b (B4): Hysterese-Bools statt Roh-Schwellen im Job
            m_ShowStreaks = m_LodStreaksVisible,
            m_RibbonActive = ribbonActive, // V428.0: Bandkoerper liegen im Mesh -> Overlay zeichnet dort nur noch Pulse
            m_GovernorTier = m_GovernorTier, // V428.0b: Tier >=1 duennt Pulse aus (E7-Konsument 1)
            m_PulseMeshActive = m_PulseMeshHas && ribbonActive, // V429.1: Kometen liegen im Puls-Mesh
            m_GwFilterGroupId = m_GwFilterGroupId, // V443.55: nur selektierte Gruppe rendern
        };
        // V441.0 (HICKUP-FIX, Kernstelle): Draw haengt NICHT mehr an base.Dependency — dort steckt
        // im Rebuild-Frame die teure Agg->Ribbon-Kette, und der Overlay-Buffer-Writer wird render-
        // synchron completed: der Frame stallte sichtbar (Zessons-Test V440.2 Punkt 4, Zoom-Hickup).
        // Draw liest NUR Front-Cache/Hotspots (kein offener Writer — der Swap passiert main-thread
        // nach Complete) und den Overlay-Buffer (via overlayDeps + AddBufferWriter). Das N4-Ritual
        // bleibt erfuellt: drawHandle wird unten in base.Dependency EINGEREIHT (Folge-Laeufe warten
        // auf ihn) — er haengt nur nicht mehr AN der Kette. (V442.7: Ghost-Strang entfiel.)
        JobHandle drawHandle = drawJob.Schedule(overlayDeps); // IJob — NIEMALS ScheduleParallel (N3)
        m_OverlayRenderSystem.AddBufferWriter(drawHandle);
        base.Dependency = JobHandle.CombineDependencies(base.Dependency, drawHandle);
        m_FrontReadHandle = JobHandle.CombineDependencies(m_FrontReadHandle, drawHandle); // V441.0
        // V429.1: Kometen fuer den NAECHSTEN Frame bauen (jeden Frame — die Animation lebt im Job;
        // Upload holt sie mit 1-Frame-Latenz ab). m_Build=false raeumt die Puffer -> Mesh leert sich.
        // V440.1 (P1-H4, Richter-akzeptiert): FREQUENZ-Gate ab Governor-Tier>=2 — der Job lief
        // ungated JEDEN Frame, und die damalige StreakThin-Ausduennung drosselte am Vert-Cap
        // nachweislich NICHT (Cap wurde aus weniger Baendern trotzdem erreicht; V442.14 hat sie
        // deshalb entfernt). Tier>=2: jeden 2., Tier>=4: jeden 3. Frame;
        // NIE weiter strecken (m_ScrollTime laeuft weiter — die Boote springen beim naechsten
        // Build um pulseEvery Frames Bewegung, bei 2-3 bleibt das fluessig). Skip = KEIN neuer
        // Schedule; m_PulsePending bleibt unangetastet -> der Upload haelt das Vorframe-Mesh
        // (bestehendes 1-Frame-Latenz-Muster: kein Loch, kein Stall). Tier 0/1: volle Rate.
        int pulseEvery = m_GovernorTier >= 4 ? 3 : m_GovernorTier >= 2 ? 2 : 1;
        // V443.55: GW-Welle nur fuer die selektierte Sync-Gruppe rendern (Dashboard-Filter)
        // V443.56: Lazy-Init (nicht in OnCreate — das triggert UISystem.OnCreate vor Mod.m_Settings)
        if (m_UISystem == null) m_UISystem = World.GetOrCreateSystemManaged<UI.UISystem>();
        m_GwFilterGroupId = m_UISystem?.m_GwOverlayGroupId ?? 0;
        if ((m_PulseFrameCounter++ % pulseEvery) == 0)
        {
            PulseBuildJob pulseJob = new PulseBuildJob
            {
                m_Cache = m_Cache,
                m_Verts = m_PulseVerts,
                m_Indices = m_PulseIndices,
                m_Colors = m_PulseColors,
                m_Build = ribbonActive && m_LodStreaksVisible,
                m_ScrollTime = m_ScrollTime,
                m_ZoomScale = bakedZoomScale, // V429.2: einmal berechnet
                m_FeatherScale = bakedFeatherScale, // V441.1: ungeclampte Saum-Skala
                // V442.14: m_StreakThin entfernt — am Vert-Cap wirkungslos fuer die Kosten,
                // aber 50% Zufalls-Loecher ab Tier 1 (Herleitung am Job-Feld-Kommentar).
                m_TerrainHeightData = m_TerrainSystem.GetHeightData(), // V438.0: Terrain-Follow
                // V440.1 (P2-H3): Vert-Deckel tier-responsiv — der EINZIGE Cap-Knopf, der am
                // Saettigungs-Limit wirklich greift. V440.1 (P5-FEATHER): Saum aus ab Tier>=3,
                // PFLICHT-gekoppelt mit der Budget-Senkung (feather-off allein liesse am fixen
                // Cap MEHR Querschnitte durch = kontraproduktiv). Harter Rand < Ruckeln.
                m_VertBudget = m_GovernorTier >= 4 ? 40000 : m_GovernorTier >= 3 ? 60000 : PULSE_MESH_MAX_VERTS,
                m_Feather = m_GovernorTier < 3,
                m_BoundsOut = m_PulseBounds, // V440.2 (P3): Job-AABB
                m_Colorblind = m_Colorblind, // V441.93: Rampen-Fahrt-Spiegel
                m_FocusXZ = focusXZ,           // V442.5: Blickpunkt fuer die Distanz-Ordnung (Budget schneidet fern ab)
                m_EnableAge = m_PulseEnableAge, // V442.5: Staffel-Aufbau (s. Uhr oben)
                // V442.23: UNGECLAMPTE Zoom-Skala fuer Hotspots — die geclampt 0.50..2.80 reichten
                // nicht, um Hotspots im Fernzoom bildschirm-sichtbar zu halten. 0.30..6.0 gibt
                // den Wolken Raum zum Wachsen, ohne bei extremem Fernzoom die Stadt zu fuellen.
                m_HotspotZoomScale = math.clamp(focusDist / ZOOM_REF_HEIGHT, 0.30f, 6.0f),
                m_HotspotCache = m_HotspotCache, // V442.19: Hotspot-Scheiben im Puls-Mesh (Front-Cache, [ReadOnly] wie m_Cache)
                m_GwSegments = m_GwCache,        // V442.32: GW-Wellenlinie (Front, [ReadOnly])
                m_GwFilterGroupId = m_GwFilterGroupId, // V443.55: nur selektierte Gruppe rendern (0 = alle)
            };
            // V441.0 (HICKUP-FIX): deps NUR der vorige Puls-Job (Schreibfolge auf den eigenen
            // Puffern) — nicht base.Dependency (= im Rebuild-Frame die Agg-Kette; die Boote froren
            // genau in diesen Frames ein und der Governor eskalierte durch den Spike obendrauf).
            // Front-Cache hat keinen offenen Writer (Swap nur nach Complete), Terrain via
            // AddCPUHeightReader registriert, Ghost liest der Puls-Job nicht.
            JobHandle pulseHandle = pulseJob.Schedule(m_PulseHandle);
            base.Dependency = JobHandle.CombineDependencies(base.Dependency, pulseHandle);
            m_TerrainSystem.AddCPUHeightReader(pulseHandle); // V438.0: Muster CarNavigationSystem
            m_PulseHandle = pulseHandle;
            m_PulsePending = true;
            m_FrontReadHandle = JobHandle.CombineDependencies(m_FrontReadHandle, pulseHandle); // V441.0
            // V441.0: Draw+Pulse sind entkoppelt — der Lifecycle-Complete braucht BEIDE Straenge
            // (die Puls-Puffer haben in den Hooks zusaetzlich ihr eigenes m_PulseHandle.Complete()).
            m_JobChain = JobHandle.CombineDependencies(drawHandle, pulseHandle); // fuer Complete in Lifecycle-Hooks (DL-3)
        }
        else
        {
            m_JobChain = drawHandle; // V440.1: Skip-Frame — Lifecycle-Complete haengt am letzten geplanten Job
            m_PulseSkips++;          // V441.39: wie oft das Frequenzgate die Boote wirklich bremst
        }
        // V441.39: Governor-Tier dieses Frames zaehlen — HIER, weil der Tier oben schon angepasst
        // wurde und die Jobs dieses Frames genau mit diesem Wert geplant wurden. Clamp als
        // Zweitverteidigung, falls GOV_MAX_TIER je waechst ohne dass das Array mitzieht.
        m_GovTierFrames[math.clamp(m_GovernorTier, 0, GOV_MAX_TIER)]++;

        // V441.39: Ende der Main-Thread-Stoppuhr. Das hier ist ECHTE Main-Thread-Zeit (kein
        // Warten auf Jobs — alle Completes im Rumpf haengen hinter IsCompleted-Gates), also
        // genau die Groesse, die in CS2s Frame-Budget zaehlt.
        float updateMs = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - updateStartTicks) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
        if (updateMs > m_UpdateMsMax)
            m_UpdateMsMax = updateMs;
        m_UpdateMsSum += updateMs;
        m_UpdateSamples++;
        // V442.43 (Eigenlast-Regler): dieselbe Zahl als EMA je Frame — der "main"-Anteil der Eigenlast. Symmetrisches
        // Alpha (kein Lastanstiegs-Bias wie bei der Frame-EMA): gewollt ist der MITTELWERT je Frame, denn die Kosten
        // sind bimodal (Upload-Frames ~1-5 ms, sonst ~0,1 ms) und genau ihr Mittel belastet das Frame-Budget.
        m_OwnMainEmaMs = math.lerp(m_OwnMainEmaMs, updateMs, GOV_OWN_EMA_ALPHA);
        m_PrevFrameUpdateMs = updateMs; // V442.43: Netto-Paarung im naechsten Topf-Block (Frame minus DIESER Rumpf)
        m_PrevFrameChainOpen = m_RibbonDirty || m_UploadedThisFrame; // V442.38 (b): Topf-Zuordnung des naechsten measuredMs (s. Feld-Kommentar)
        m_UploadedThisFrame = false;
    }


    // ================= Jobs: seit V441.10 in partial-Dateien =================
    // (Monolith_Review_Report.md §E — reine Verschiebung, Schnitt-Beweis Byte-Partition):
    //   FlowRiversSystem.MeshJobs.cs      — RibbonBuildJob + PulseBuildJob (V442.7: SnapshotFlowJob entfernt)
    //   FlowRiversSystem.AggregateJob.cs  — AggregateFlowJob (Pass 2/2.5/3 + Farb-Helper)
    //   FlowRiversSystem.RiverIterator.cs — RiverIterator (Edge-Pfad + ProcessNode/Sankey)
    //   FlowRiversSystem.DrawJob.cs       — DrawFlowJob (Overlay-Features + Strich-Notnagel)
}







