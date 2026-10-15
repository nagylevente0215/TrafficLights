using System;

namespace C2VM.TrafficToolEssentials.Utils;

/// <summary>
/// V459.2.4 (Lane-Signal-Data-Loss, LSD-1/3/4): Zuordnungs-KERN fuer EdgeGroupMask / SubLaneGroupMask.
///
/// WARUM EIN EIGENER, UNITY-FREIER KERN: ValidateBuffer (CustomPhaseUtils) entscheidet im Init-Job, welche gespeicherte
/// Maske zu welcher Edge/SubLane gehoert. Bis V459.1 war das "naechster Nachbar, 1-m-Box, sonst LOESCHEN" (nicht exklusiv,
/// nicht optimal). Die Entscheidungslogik ist hier als REINE Funktion ueber Zeiger/Zahlen gebaut (keine ECS-/Unity-Typen):
///   (1) sie ist Burst-vertraeglich (nur blittable Daten, kein GC, keine Allokation — der Aufrufer stellt den Scratch),
///   (2) sie laeuft unveraendert in einer Test-Konsole und wurde dort gegen eine Brute-Force-Referenz bewiesen
///       (workspace/2026-10-14/MaskAssignmentTest — Optimalitaet, Idempotenz, Bit-Identitaet zum alten Algorithmus
///       fuer eindeutige Faelle, Audit-Szenarien S1-S6; V459.3: workspace/2026-10-14/LaneEC_KernelTest — Differentialtest
///       gegen den Kern V459.2, unabhaengiger Min-Cost-Flow-Loeser bis 128 x 256, Reihenfolge-Unabhaengigkeit).
/// Der Unity-Teil (CustomPhaseUtils.ValidateBuffer) sammelt nur Daten ein, ruft Resolve auf und wendet das Ergebnis an.
///
/// EINHEITEN: Positionen in Welt-METERN (x,y,z; y = Hoehe). Optimierungs-KOSTEN in MIKROMETERN (long) — ganzzahlig und damit
/// exakt reproduzierbar (kein Float-Gleichstand-Rauschen bei der Optimierung), fein genug, dass zwei Lanes mit Millimeter-
/// Unterschied im Abstand nicht auf denselben Wert runden (Harness-Befund V459.2). Die an den Aufrufer gemeldeten
/// Abstaende (outDistCm, outNearestCm) sind ZENTIMETER (Diagnose).
///
/// ABLAUF (je Aufruf, ein Eintragsbuffer gegen eine Kandidatenliste):
///   Phase 1  Entity-Match mit CLAIM-SET: ein Eintrag mit Entity-Schluessel ungleich 0, die unter den Kandidaten existiert,
///            bindet sie — jede Edge/Lane aber nur EINMAL (erster Eintrag im Buffer gewinnt, wie TryGet). Ein zweiter
///            Eintrag derselben Entity ist ein DUPLIKAT: seine Position gehoert zur bereits vergebenen Kante, deshalb darf
///            er KEINE fremde freie Kante per Radius "stehlen". Er nimmt in Phase 2 wie ein GEPARKTER Eintrag teil (nur
///            enge Box, mit Park-Aufschlag) — so ist der 1. Lauf gleich dem 2. (Idempotenz, im Harness bewiesen; ein
///            Duplikat, das im 1. Lauf ausgeschlossen und im 2. als "geparkt" adoptiert haette, war die gefundene Luecke).
///   Phase 2  WAISEN (kein Entity-Treffer) x NUETZLICHE freie Kandidaten: global OPTIMALE Zuordnung (Hungarian, O(n^2 m)):
///            erst maximale Anzahl Paare, dann minimale Summe der Distanzen. Zulaessig ist ein Paar, wenn
///              - der Kandidat in der engen IDENTITAETS-BOX liegt (|dx| < nearXZ UND |dz| < nearXZ — exakt das alte
///                1-m-Fenster, daher sind eindeutige Faelle bit-identisch zum Ist), ODER
///              - der Kandidat "wide" ist UND die Waise AKTIV (nicht geparkt) ist UND der XZ-Abstand <= rescueXZ
///                (Rettungs-Radius gegen Setback-/Combine-/Mod-Drift).
///            GEPARKTE Waisen adoptieren nur innerhalb der engen Box (Wiederkehr der alten Geometrie) — nicht per Radius:
///            ein neu gebauter NACHBAR-Arm soll keine alte Zuweisung erben. AKTIVE Waisen haben Vorrang vor geparkten
///            (PARK_PENALTY), damit eine Altlast nie eine Live-Konfiguration verdraengt.
///            NUETZLICH (V459.3.1, EC-1) heisst: der freie Kandidat ist fuer MINDESTENS EINE der teilnehmenden Waisen zulaessig
///            (IsAdmissible — dieselbe Funktion baut danach die Kostenmatrix, beide koennen nicht auseinanderlaufen). Ein Kandidat
///            ohne zulaessiges Paar ist in der Matrix eine reine BIG-Spalte: er aendert das Optimum nicht (jede Zuordnung auf ihn ist
///            gleichwertig mit "keine Zuordnung"), fuellte aber bei grossen Kreuzungen (Node-SubLanes UND alle Edge-Lanes sind
///            Kandidaten; im Save des Entwicklers im Schnitt 36,5 Node-SubLanes je Ampel-Node, Einzel-Node-Laeufe bis 86) das damalige
///            Spalten-Limit und schnitt echte Treffer ab — bis V459.2 wurden dann Eintraege hinter dem Limit nach jedem Load GEPARKT
///            statt gebunden (Regression gegenueber dem Algorithmus vor V459.2, der keine Grenze hatte; Details und Messwerte im
///            Report V459_LaneEC_Fix_Report). Seit V459.5 gibt es kein Spalten-Limit mehr; der Vorfilter haelt die Matrix nur noch
///            KLEIN (Rechenzeit ~ rows^2 * nuetzliche Spalten statt rows^2 * alle Kandidaten). Die Spalten sind nach POSITION
///            sortiert (s. TIE-BREAK).
///            Bewusst NICHT vorgefiltert werden Phase 1 (Entity-Treffer brauchen ALLE Kandidaten) und die Kalibrier-Kennzahl
///            outNearestCm (sie misst ueber alle unbelegten Kandidaten, auch ausserhalb des Radius — das ist ihr Zweck).
///            ZEILEN-VORFILTER (V459.5, Gegenstueck zum Spalten-Vorfilter): ab mehr als ROW_PREFILTER_FROM (128) Waisen nehmen nur
///            Waisen MIT zulaessigem Partner an der Optimierung teil; die uebrigen parken in Phase 3 wie bisher (s. KOSTEN).
///   Phase 3  Waisen ohne Partner werden GEPARKT (nicht geloescht). Mehr als maxParked => die AELTESTEN (erst bereits
///            geparkte, dann neu geparkte, jeweils nach Eintragsindex) werden endgueltig verworfen (HOW_DISCARD) —
///            das ist die EINZIGE Stelle, an der der Kern Daten verliert, und sie wird gemeldet. (Seit V459.5 parken nur noch
///            Waisen, die WIRKLICH keinen zulaessigen Partner haben — bis V459.3.3 wurden zusaetzlich Waisen jenseits der
///            Zeilen-Grenze ohne Partnersuche geparkt, s. KEINE FESTEN GRENZEN.)
///   Nicht-endliche Positionen (NaN/Inf, z.B. das Deserialize-Sentinel fuer unbekannte Schemata) werden verworfen.
///
/// TIE-BREAK/DETERMINISMUS (V459.3.3, EC-6): Bei exakt gleichen Kosten entscheidet der Algorithmus deterministisch: ZEILEN
/// (Eintraege) nach Eintragsindex aufsteigend — die Buffer-Reihenfolge ist gespeichert, also stabil —, SPALTEN (Kandidaten) nach
/// POSITION (x, z, y) aufsteigend, erst bei exakt identischer Position nach Kandidatenindex. Vor V459.3 entschied der Kandidaten-
/// INDEX; der ist nicht stabil: ConnectedEdge wird bei jedem Edge-Update umsortiert (Vanilla ReferencesSystem.cs: Remove :59-69,
/// Add am Ende :168-169), damit auch die Reihenfolge der Edge-Lanes in der Kandidatenliste — ein Gleichstand (z.B. 4 -> 3 Spuren:
/// jede Zuweisung ist 1,5 m von zwei Zielen gleich weit entfernt) ging nach jedem Load anders aus. Jetzt gilt: gleiche
/// Kandidaten-MENGE + gleiche Eintraege => gleiches Ergebnis, unabhaengig von Thread UND Kandidaten-Reihenfolge. Welche von zwei
/// gleich guten Loesungen gewaehlt wird, folgt keiner inhaltlichen Regel (das ist bei einem Gleichstand per Definition nicht
/// entscheidbar) — sie ist nur REPRODUZIERBAR. Zwei Kandidaten an exakt derselben Position sind fuer den Matcher austauschbar.
///
/// KEINE FESTEN GRENZEN (V459.5): Bis V459.3.3 deckelte der Kern Zeilen und Spalten (V459.3.1: MAX_ROWS = 128 Waisen und
/// MAX_COLS = 256 NUETZLICHE Kandidaten, vorher 64 / 128 FREIE). Ueberzaehlige Waisen wurden geparkt, ueberzaehlige nuetzliche
/// Kandidaten ignoriert (Rueckgabe-Bits FLAG_ROWS_CAPPED / FLAG_COLS_CAPPED) — und ein Park-Ueberschuss wurde ENDGUELTIG
/// verworfen = Datenverlust. Das trifft reale Saves: RoadBuilder-Strassen mit 12+ Spuren je Richtung ergeben an einer 8-Arm-
/// Kreuzung ~8 x 24 = ~192 SubLane-Eintraege, die nach einem Strassenbau-Rebuild (neue Entities) ALLE Waisen sind; mit den Lanes
/// aller Arme kommen mehrere hundert Kandidaten dazu. Jetzt rechnet der Kern mit den TATSAECHLICHEN Zahlen (nE Eintraege,
/// nC Kandidaten): der Aufrufer allokiert den Scratch genau nach ScratchBytes(nE, nC), die Matrix waechst mit, und BIG folgt der
/// Zeilenzahl (BigFor). FLAG_ROWS_CAPPED / FLAG_COLS_CAPPED bleiben als Konstanten (API), werden aber NIE mehr gesetzt (Resolve
/// liefert 0, oder -1 bei zu kleinem Scratch). Die EINZIGE verbleibende Datenverlust-Stelle ist das Park-Limit (Phase 3,
/// CustomPhaseUtils.MAX_PARKED_*).
/// SPEICHER-GUARD (V459.6): Die einzige Obergrenze, die bleibt, ist KEINE Algorithmus-Grenze und kein Datenverlust, sondern ein Allocator-Schutz:
/// ueberschreitet der Scratch-Bedarf MAX_SCRATCH_BYTES (16 MiB = Matrix ~1445 x 1445, ueber dem bewiesenen V459.5-Umfang 1000 x 1800 und >10x
/// ueber jedem realistischen Extrem), wird NICHT gerechnet — ScratchBytes und Resolve liefern -1, der Aufrufer laesst seine Buffer UNVERAENDERT
/// (kein Parken, kein Verwerfen: das Park-Limit haette bei einem Zustand von >1400 Eintraegen die meisten endgueltig vernichtet). Ohne den
/// Guard kippte die Allokations-Kette des Aufrufers ab ~2 GiB (Reproduktion: workspace/2026-10-14/V459_6_Repro).
/// KOSTEN (rows = an der Optimierung teilnehmende Waisen <= nE, cols = max(nuetzliche Spalten, rows)): Speicher 8 B * rows * cols (Matrix; die Allokation
/// schaetzt nach oben ab: rowsMax = nE, colsMax = max(nC, nE); Allocator.Temp des Aufrufers — Temp-Bloecke werden je Job und Thread
/// erst am Job-Ende freigegeben, V459_LaneEC_Fix_Report 2.3) plus Vektoren O(nE + nC). Laufzeit: Matrix-Aufbau O(rows * cols)
/// (eine Wurzel je zulaessigem Paar), Vorfilter O(nC * rows), Spalten-Sortierung O(cols^2) im ungeordneten Worst Case, Hungarian
/// O(rows^2 * cols) als SCHRANKE (Elementar-Schritte = Iterationen * (2 * cols + 1)). Schranke: typisch (30 Eintraege, 60 nuetzliche
/// Kandidaten) 14 KB Matrix, ~54 000 Schritte; extrem (8 Arme x 24 SubLanes: ~192 Waisen, ~400 Spalten) 600 KB, ~14,7 Mio;
/// sehr extrem (300 x 600) 1,4 MB, ~54 Mio. V459.6: Obergrenze ist MAX_SCRATCH_BYTES (16 MiB, s. SPEICHER-GUARD) = Matrix ~1445 x 1445,
/// Schranke dort ~3,0 Mrd Schritte (rows^2 * cols; ~12,7 s bei 4,2 ns/Schritt — nur die theoretische Obergrenze, nicht der gemessene Fall).
/// GEMESSEN (Beweis-Skript V459.5 = Python-Port des Kerns mit denselben Kontrollpfaden, Report V459_5_CapElimination_Report): dichter
/// Worst Case 128 x 256 (Kern-Test K7) im Mittel 116 000 Schritte (2,8 % der Schranke); RoadBuilder-Stern mit 192 / 504 / 1000 Waisen und
/// Setback-Drift 0-12 m: 0,08-0,57 / 0,56-2,5 / 2,2-7,9 Mio Schritte (0,2-7,4 % der Schranke); konkurrierende Streu-Instanzen (viele
/// Waisen um dieselben Lanes) bis ~10 % der Schranke (700 x 918: 45 Mio). Kalibrierung: Kern-Test K7 mass 0,49 ms je Resolve (JIT-Release
/// inkl. Marshalling und Matrix-Aufbau) = ~4,2 ns je Schritt all-in. Daraus: 1000 Waisen mit 12 m Drift ~ 35 ms, das konstruierte Extrem
/// 700 konkurrierende Waisen ~ 200 ms (unter Burst [ANNAHME] nicht langsamer). Der Lauf passiert EINMALIG je Node bei Strassenbau-
/// Rebuild bzw. Load (Init-Job), nie pro Frame.
/// ENTARTUNGSFALL und ZEILEN-VORFILTER (V459.5): sind VIELE Waisen OHNE zulaessigen Partner dabei (Massen-Abriss, verwaiste geparkte
/// Eintraege), laeuft die Hungarian fuer jede solche BIG-Zeile durch alle belegten Auffuell-Spalten und erreicht die volle Schranke
/// rows^2 * cols: gemessen 400 Waisen / 5 nuetzliche Spalten = 64 Mio Schritte (~270 ms), 800 = 513 Mio (~2,2 s), 1000 = 1,0 Mrd (~4,2 s;
/// 4,2 ns je Schritt). Die fruehere Zeilen-Grenze hatte das nebenbei auf <= 128^3 ~ 2,1 Mio Schritte gedeckelt. Der Zeilen-Vorfilter
/// (Resolve, ROW_PREFILTER_FROM) nimmt solche Zeilen aus der Optimierung: 1000 Waisen / 5 Spalten 1,0 Mrd -> 3 600 Schritte, 1000 / 100 ->
/// 16 Mio (~67 ms); Paarzahl und Kosten des Optimums bleiben unveraendert.
/// </summary>
public static unsafe class MaskAssignment
{
    // ---- Ergebnis je Eintrag (outHow) ----
    public const byte HOW_NONE = 0;      // nie ausgegeben (Init-Wert)
    public const byte HOW_ENTITY = 1;    // Phase 1: Entity-Treffer (Position wird aktualisiert)
    public const byte HOW_NEAR = 2;      // Phase 2: gebunden innerhalb der engen Box (das alte Fenster haette es auch gebunden)
    public const byte HOW_RESCUE = 3;    // Phase 2: gebunden NUR dank Rettungs-Radius (das alte Verfahren haette GELOESCHT)
    public const byte HOW_PARK = 4;      // Waise ohne Partner: parken (Eintrag bleibt, Entity wird Null)
    public const byte HOW_DISCARD = 5;   // endgueltig verwerfen (nicht-endliche Position ODER Park-Limit)
    public const byte HOW_DUP = 6;       // Entity-Duplikat (zweiter Eintrag derselben Kante): parken wie HOW_PARK

    // ---- Rueckgabe-Bits ----
    // V459.5: seit dem Wegfall der Zeilen-/Spalten-Grenzen (s. KEINE FESTEN GRENZEN im Typkommentar) setzt der Kern KEINES dieser Bits
    // mehr (Resolve liefert 0, oder -1 bei zu kleinem Scratch bzw. Ueberschreitung von MAX_SCRATCH_BYTES, V459.6). Die Konstanten bleiben, weil
    // CustomPhaseUtils (S_E_CAPPED / S_S_CAPPED im Diagnose-Zaehler, ein reiner Tripwire) und die Test-Harnesses sie referenzieren. Den
    // Zaehler setzt seit V459.6 der Speicher-Guard des Aufrufers (TryAllocWork), nicht diese Bits. Bedeutung bis V459.3.3:
    public const int FLAG_ROWS_CAPPED = 1;   // (bis V459.3.3) mehr als 128 Waisen: die ersten 128 (Eintragsindex) nahmen teil, der Rest wurde geparkt
    public const int FLAG_COLS_CAPPED = 2;   // (bis V459.3.3) mehr als 256 NUETZLICHE Kandidaten (V459.3.1; vorher: freie): die ersten 256 (Kandidatenindex) nahmen teil

    // ---- Kosten (Kosten in MIKROMETERN, Statistik-Abstaende in cm); seit V459.5 KEINE Zeilen-/Spalten-Grenzen mehr ----
    // Kosten in um statt cm (Harness-Befund V459.2): bei cm-Quantisierung runden zwei Lanes, die sich um Millimeter im Abstand
    // unterscheiden, auf denselben Wert und die kleinere Spaltennummer gewann statt der minimal naeheren — der alte Algorithmus
    // (float32-Distanz) haette die naehere gewaehlt. In um (Aufloesung weit unter float32 bei Weltkoordinaten) entscheidet wieder die
    // echte Naehe; nur exakte Gleichstaende (z.B. Master- und Slave-Lane mit identischem Ende) fallen auf die Reihenfolge zurueck.
    // V459.3.1 (EC-1) hatte die Grenzen angehoben: MAX_ROWS 64 -> 128 (Waisen), MAX_COLS 128 -> 256 (jetzt NUETZLICHE Kandidaten, s.
    // Typkommentar). Beleg fuer die Hoehe damals: im Save des Entwicklers laufen Einzel-Node-Messungen (SECONDARY-DIAG, nodes=1) bis 86
    // Node-SubLanes — zusammen mit den Lanes ALLER Edges (Composition-Lanes x 2 Haelften je Edge, [ANNAHME] nicht gemessen) liegt die
    // Kandidatenzahl damit schon ab etwa 4 Edges mit je ~11 SubLanes ueber dem alten Limit 128. Bei den Eintraegen (Waisen) kommen zu den
    // aktiven noch bis zu MAX_PARKED_* geparkte hinzu, die bei jedem Load ebenfalls Zeilen sind.
    // V459.5: MAX_ROWS und MAX_COLS sind ENTFERNT. Auch 128 / 256 waren eine Obergrenze, die reale Extrembauten uebersteigt (RoadBuilder-
    // Strassen mit 12+ Spuren je Richtung an einer 8-Arm-Kreuzung: ~192 Waisen, mehrere hundert Kandidaten) und deren Ueberschuss im
    // Park-Limit endgueltig verloren ging. Layout() dimensioniert jetzt nach nE / nC; die einzige Groesse, die mit der Zeilenzahl
    // mitwachsen MUSS, ist BIG (BigFor).
    //
    // BIG = Kosten eines UNZULAESSIGEN Paars (und der Auffuell-Spalten). Bedingung: BIG groesser als jede Summe zulaessiger Kosten, damit
    // "mehr zulaessige Paare" IMMER vor "kleinere Distanzsumme" geht. Beweis: Sei M eine Zuordnung mit der maximalen Zahl K zulaessiger
    // Paare und M* eine mit weniger. Jede Zeile kostet hoechstens Cmax = MAX_PAIR_COST + PARK_PENALTY = 2e9 (Clamp in CostUm + Park-
    // Aufschlag) bzw. mindestens 0, jede nicht zulaessige Zeile genau BIG. Dann gilt Cost(M) <= K * Cmax + (rows - K) * BIG und
    // Cost(M*) >= (rows - K + 1) * BIG, also Cost(M*) - Cost(M) >= BIG - K * Cmax > 0, sobald BIG > K * Cmax; wegen K <= rows genuegt
    // BIG > rows * Cmax. (Unter allen Zuordnungen mit K Paaren haben alle gleich viele BIG-Zellen — dort entscheidet nur die Distanzsumme.)
    // Bis V459.3.3 war BIG die Konstante 1e12, nachgerechnet fuer MAX_ROWS = 128 (128 * 2e9 = 2.56e11 < 1e12). Ohne Zeilen-Grenze waechst
    // die Bedingung mit rows:
    //   BigFor(rows) = max(BIG_MIN, (rows + 1) * (Cmax + 1)) = max(1e12, (rows + 1) * 2_000_000_001)
    // (rows + 1) * (Cmax + 1) = rows * Cmax + rows + Cmax + 1 > rows * Cmax — die Bedingung gilt also fuer JEDES rows. Fuer rows <= 498 ist
    // BigFor EXAKT 1e12 wie vorher (499 * 2_000_000_001 = 998_000_000_499 < 1e12; erst rows = 499 ergibt 500 * 2_000_000_001 =
    // 1_000_000_000_500 > 1e12): jeder Fall, der bis V459.3.3 ohne Notbremse lief, rechnet mit demselben BIG weiter.
    // Nachgerechnet fuer rows = 1000: BigFor = 1001 * 2_000_000_001 = 2_002_000_001_001 > 1000 * 2e9 = 2_000_000_000_000 (strikt).
    // Potenzial-Schranke (INF = 2.3e18 muss weit darueber liegen): HungarianMin aendert in einer Phase u (nur +) und v (nur -) um hoechstens
    // die Summe ihrer Deltas, und die Delta-Summen aller Phasen ergeben die Gesamtkosten (= -v[0]); jede Zeile kostet hoechstens BIG, also
    // |u|, |v| <= rows * BIG. Fuer rows = 1000: 1000 * 2.002e12 = 2.0e15 << INF = 2.3e18 (Faktor ~1150). Die Bedingung rows * BigFor(rows)
    // < INF haelt bis rows = 33 954; das ist nie erreichbar: die Kostenmatrix allein braeuchte dort ~9,2 GB. V459.6: MAX_SCRATCH_BYTES deckelt den
    // Bedarf (Matrix ~1445 x 1445: rows * BigFor ~ 4,2e15, Faktor ~550 unter INF); bis V459.5 stiess schon die int-Allokation des Aufrufers (~2 GB)
    // bei rows = cols ~ 16 000 an. Gemessen (Beweis-Skript V459.5, Python-Port des Kerns,
    // 130+ Instanzen bis 1000 Zeilen, Report V459_5_CapElimination_Report): groesstes Verhaeltnis |Potenzial| / (rows * BIG) = 0.65
    // (1.0 nur im Entartungsfall "alle Zeilen enden auf BIG"); die Paarzahl war in allen Instanzen maximal (Hopcroft-Karp) und die
    // Summe optimal (Dual-Zertifikat); im Kettenfall mit Kosten = Cmax verliert die feste Konstante 1e12 ab 500 Zeilen Paare, BigFor nie.
    private const long BIG_MIN = 1_000_000_000_000L;   // Untergrenze von BIG = der Wert bis V459.3.3 (bit-identisch fuer rows <= 498)
    private const long MAX_PAIR_COST = 1_000_000_000L; // Clamp zulaessiger Paar-Kosten (1 km) — Schutz gegen absurde Y-Differenzen
    private const long PARK_PENALTY = 1_000_000_000L;  // 1 km: groesser als jeder Distanzunterschied (<= Radius + Y-Anteil) => aktive Waise schlaegt geparkte
    private const long INF = long.MaxValue / 4;        // 2.3e18: weit ueber den Potenzialen (<= rows * BIG, s. BigFor; bei rows = 1000: 2.0e15)
    private const double COST_UM_PER_M = 1_000_000.0;
    private const double Y_WEIGHT_SQ = 0.01;           // Hoehe zaehlt mit 1/10 (wie der alte Algorithmus: dy*dy*0.01)
    // V459.5: Schwelle des ZEILEN-VORFILTERS (s. Resolve). KEINE Grenze und kein Datenverlust: Waisen ohne zulaessigen Partner werden auf beiden
    // Seiten der Schwelle gleich behandelt (sie parken); die Schwelle bestimmt nur, ob sie vorab aus der Optimierung genommen werden.
    // 128 = die fruehere Zeilen-Grenze: bis dahin bleibt die Matrix BITGLEICH zu V459.3.3 (harness-bewiesener Tie-Break), und die Hungarian
    // kostet im Entartungsfall hoechstens 128^3 ~ 2,1 Mio Schritte; darueber waere der Entartungsfall kubisch (400 Waisen: 64 Mio Schritte).
    private const int ROW_PREFILTER_FROM = 128;

    // V459.6: SPEICHER-GUARD (Allocator-Sicherheit) — die EINZIGE verbleibende Obergrenze des Kerns und keine Algorithmus-Grenze: ein Aufruf, dessen
    // Scratch-Bedarf (ScratchBytes) diese Schwelle ueberschreitet, wird NICHT gerechnet (ScratchBytes liefert -1, Resolve liefert -1 ohne
    // einen Zeiger anzufassen); der Aufrufer laesst seine Buffer dann UNVERAENDERT (CustomPhaseUtils.TryAllocWork).
    // WARUM EINE GRENZE: Ohne sie wuchs der Bedarf quadratisch (8 B * nE * max(nC, nE)) bis zum Ueberlauf der Allokations-Kette des Aufrufers
    // (Reproduktion V459_6_Repro: ab ~2 GiB kippt der (int)-Cast von LayoutWork — 16000 x 20000 ergibt eine NEGATIVE NativeArray-Laenge, 20000 x 30000
    // einen 508-MB-Block fuer 4,8 GB Bedarf = Heap-Overflow im Burst-Job ohne Bounds-Checks). Realistisch ist das nur bei kaputten Daten
    // (Buffer-Wachstumsbug, korruptes Save, Monster-Mod-Node): saubere Nodes bleiben weit darunter.
    // WERT 16 MiB (16 777 216 B) — Herleitung:
    //   (1) liegt ueber dem groessten VON V459.5 BEWIESENEN Fall: 1000 Waisen x 1800 Spalten = 13,8 MiB Kern-Scratch (+ 86 KB Work-Anteil des
    //       Aufrufers, Report V459_5_CapElimination_Report) — dort ist die Zuordnung harness-bewiesen, darueber nicht;
    //   (2) 11 x ueber dem konstruierten Extrem 300 x 600 (1,4 MiB) und 27 x ueber der RoadBuilder-Monster-Kreuzung 8 Arme x 24 Lanes
    //       (192 x 400 = 0,6 MiB) — Matrix bis rows * cols ~ 2,1 Mio Zellen; die exakte Grenze mit den Vektoren ist nE = nC = 1445
    //       (ScratchBytes(1445, 1445) = 16 770 720 B, 1446 -> -1; Harness V459_6_GuardTest K2);
    //   (3) deckelt die Rechenzeit-SCHRANKE: Hungarian O(rows^2 * cols) = bei 1445 x 1445 ~3,0 Mrd Elementarschritte (~12,7 s bei 4,2 ns/Schritt, nur die
    //       theoretische Schranke; gemessen liegen reale Instanzen bei 0,2-7,4 % davon, V459.5; am Limit selbst 115-166 ms fuer drei dichte Instanzen,
    //       Harness K9, JIT ohne Burst) — bei 64 MiB waeren es ~100 s;
    //   (4) haelt die Allokation des Aufrufers weit unter int.MaxValue: Kern <= 16 MiB, Work-Anteil <= 34 B * nE + 30 B * nC <= 32 MiB (Zaehler sind
    //       durch MAX_COUNT begrenzt), Summe <= 48 MiB — die (int)-Casts in CustomPhaseUtils (NativeArray-Laenge) sind damit beweisbar sicher.
    // Eine UEBERSCHREITUNG ist ein Befund, kein Normalfall: Der Aufrufer zaehlt sie in den Diagnose-Slots S_E_CAPPED / S_S_CAPPED (Tripwire, MUSS 0 sein).
    public const long MAX_SCRATCH_BYTES = 16L * 1024 * 1024;

    // Ueberlaufsichere Vorpruefung in ScratchBytes: Jenseits von MAX_COUNT sprengt schon der Spalten-Vektor-Anteil allein das Limit
    // (33 B je Spalte: Claim 4 + FreeIdx 4 + V 8 + MinV 8 + P 4 + Way 4 + Used 1 -> 33 * 524 289 = 17,3 MB > 16 MiB), und fuer nE > MAX_COUNT
    // liegt die Matrix (8 * nE^2 > 2e12 B) noch weiter darueber. Die Abkuerzung liefert also dasselbe Ergebnis wie die Layout-Summe, nur ohne
    // dass Layout (int-Arithmetik colsMax + 1, long-Produkte rowsMax * colsMax * 8) mit absurden Zaehlern rechnen muss.
    private const int MAX_COUNT = (int)(MAX_SCRATCH_BYTES / 32);

    private const byte ST_ORPHAN = 0;
    private const byte ST_BOUND = 1;
    private const byte ST_DUP = 2;
    private const byte ST_PARK = 3;
    private const byte ST_DISCARD = 4;

    private struct Slices
    {
        public int* m_Claim;        // [nC]   Eintragsindex, der den Kandidaten belegt (-1 frei)
        public byte* m_State;       // [nE]
        public int* m_OrphanIdx;    // [nE]   Eintragsindizes der Phase-2-Waisen
        public int* m_FreeIdx;      // [nC]   NUETZLICHE freie Kandidaten fuer Phase 2 (Spalten der Kostenmatrix, nach Position sortiert)
        public long* m_Cost;        // [rowsMax * colsMax]
        public long* m_U;           // [rowsMax + 1]
        public long* m_V;           // [colsMax + 1]
        public long* m_MinV;        // [colsMax + 1]
        public int* m_P;            // [colsMax + 1]
        public int* m_Way;          // [colsMax + 1]
        public byte* m_Used;        // [colsMax + 1]
        public int m_RowsMax;
        public int m_ColsMax;
    }

    // V459.5: count ist long — der Aufrufer reicht die Matrixgroesse (rowsMax * colsMax) als long-Produkt durch; ein int-Produkt liefe ohne
    // die frueheren Grenzen ab ~46 000 x 46 000 ueber. V459.6: Layout rechnet nur noch mit Zaehlern <= MAX_COUNT (ScratchBytes prueft vorab);
    // das long-Produkt count * elemSize bleibt damit unter ~2,2e12 und kann nicht ueberlaufen.
    private static byte* Take(ref byte* cur, ref long total, long count, int elemSize)
    {
        long bytes = (count * elemSize + 7L) & ~7L;
        total += bytes;
        if (cur == null)
        {
            return null;
        }
        byte* r = cur;
        cur += bytes;
        return r;
    }

    // Eine Layout-Funktion fuer GROESSE und ZUWEISUNG (basePtr == null => nur messen): so koennen Bedarf und Nutzung
    // nicht auseinanderlaufen (Scratch-Ueberlauf waere im Burst-Build ein stiller Fremdspeicher-Write).
    private static Slices Layout(int nE, int nC, byte* basePtr, out long total)
    {
        Slices s = default;
        total = 0;
        // V459.5: KEINE Obergrenzen mehr (bis V459.3.3: min(nE, 128) Zeilen, min(max(nC, rows), 256) Spalten). Hoechstens alle Eintraege sind
        // Waisen (rows <= nE); Spalten sind nuetzliche Kandidaten (<= nC), mindestens so viele wie Zeilen (Auffuell-Spalten fuer n <= m).
        // V459.6: Layout MISST und ZUWEIST nur; den Speicher-Guard (MAX_SCRATCH_BYTES) prueft ScratchBytes — jeder Aufrufer von Layout liegt
        // hinter dieser Pruefung (ScratchBytes selbst und Resolve), Layout wird nie mit ungeprueften Zaehlern gerufen.
        int rowsMax = nE;
        int colsMax = nC > rowsMax ? nC : rowsMax;
        s.m_RowsMax = rowsMax;
        s.m_ColsMax = colsMax;
        byte* cur = basePtr;
        s.m_Claim = (int*)Take(ref cur, ref total, nC, 4);
        s.m_State = Take(ref cur, ref total, nE, 1);
        s.m_OrphanIdx = (int*)Take(ref cur, ref total, nE, 4);
        s.m_FreeIdx = (int*)Take(ref cur, ref total, nC, 4);
        s.m_Cost = (long*)Take(ref cur, ref total, (long)rowsMax * colsMax, 8);
        s.m_U = (long*)Take(ref cur, ref total, rowsMax + 1, 8);
        s.m_V = (long*)Take(ref cur, ref total, colsMax + 1, 8);
        s.m_MinV = (long*)Take(ref cur, ref total, colsMax + 1, 8);
        s.m_P = (int*)Take(ref cur, ref total, colsMax + 1, 4);
        s.m_Way = (int*)Take(ref cur, ref total, colsMax + 1, 4);
        s.m_Used = Take(ref cur, ref total, colsMax + 1, 1);
        return s;
    }

    /// <summary>
    /// Benoetigte Scratch-Bytes fuer Resolve(nE Eintraege, nC Kandidaten). Der Aufrufer allokiert genau so viel.
    /// V459.5: ohne feste Zeilen-/Spaltengrenze — dominiert von der Kostenmatrix 8 B * nE * max(nC, nE) (typisch 30 x 60: ~16 KB; 192 x 400: ~0,6 MB).
    /// V459.6: Rueckgabe -1, wenn der Bedarf MAX_SCRATCH_BYTES (16 MiB) ueberschreitet (Speicher-Guard, Herleitung an der Konstante). -1 heisst:
    /// "nicht rechenbar" — der Aufrufer allokiert nichts und ruft Resolve nicht auf (CustomPhaseUtils.TryAllocWork); Resolve selbst liefert bei
    /// diesem Bedarf ebenfalls -1. Das Ergebnis ist damit entweder -1 oder <= MAX_SCRATCH_BYTES, und die (int)-Casts der Allokations-Kette
    /// (CustomPhaseUtils: NativeArray-Laenge) koennen nicht mehr ueberlaufen. Vorbedingung nE, nC >= 0 (Buffer-Laengen); der (uint)-Vergleich faengt
    /// negative Werte zugleich ab. Nach jedem Lauf haelt ein Buffer hoechstens nC gebundene Eintraege (Claim-Set: ein Eintrag je Kandidat) plus
    /// MAX_PARKED_* geparkte; dazu kommen nur einzelne UI-Hinzufuegungen bis zum naechsten Lauf.
    /// </summary>
    public static long ScratchBytes(int nE, int nC)
    {
        if ((uint)nE > (uint)MAX_COUNT || (uint)nC > (uint)MAX_COUNT)
        {
            return -1;
        }
        Layout(nE, nC, null, out long total);
        return total > MAX_SCRATCH_BYTES ? -1 : total;
    }

    private static bool IsFinite(float x, float y, float z)
    {
        return !(float.IsNaN(x) || float.IsInfinity(x) || float.IsNaN(y) || float.IsInfinity(y) || float.IsNaN(z) || float.IsInfinity(z));
    }

    // XZ-Abstand in Metern (double: exakt genug, Burst-sicher).
    private static double DistXZ(float* a, float* b)
    {
        double dx = (double)a[0] - b[0];
        double dz = (double)a[2] - b[2];
        return Math.Sqrt(dx * dx + dz * dz);
    }

    // Kosten in um: gewichteter 3D-Abstand (Hoehe mit Faktor 0.1) — dieselbe Gewichtung wie der alte Algorithmus
    // (dx^2 + dz^2 + 0.01 dy^2), nur als Wurzel, damit Kosten und Radius dieselbe (lineare) Groesse sind.
    private static long CostUm(float* a, float* b)
    {
        double dx = (double)a[0] - b[0];
        double dy = (double)a[1] - b[1];
        double dz = (double)a[2] - b[2];
        double d = Math.Sqrt(dx * dx + dz * dz + Y_WEIGHT_SQ * dy * dy);
        double um = d * COST_UM_PER_M + 0.5;
        if (!(um < (double)MAX_PAIR_COST))
        {
            return MAX_PAIR_COST;
        }
        return (long)um;
    }

    // V459.5: Kosten eines UNZULAESSIGEN Paars (und der Auffuell-Spalten) fuer eine Matrix mit `rows` Zeilen. EINE Quelle fuer die Matrix
    // (Resolve: cost = big) UND den Zulaessigkeits-Test nach dem Solve (cost >= big). Herleitung und Nachrechnung: Kommentar an den
    // Konstanten (BIG > rows * (MAX_PAIR_COST + PARK_PENALTY)). MAX_PAIR_COST und PARK_PENALTY gehen SYMBOLISCH ein — ein geaenderter
    // Park-Aufschlag oder Paar-Clamp zieht BIG automatisch mit (Mechanismus statt Warn-Kommentar). BIG_MIN haelt rows <= 498 bit-identisch.
    private static long BigFor(int rows)
    {
        return Math.Max(BIG_MIN, ((long)rows + 1L) * (MAX_PAIR_COST + PARK_PENALTY + 1L));
    }

    // ---- V459.3.1 / V459.3.3: Zulaessigkeit, Kandidaten-Vorfilter und reproduzierbare Spaltenreihenfolge ----

    // Enge IDENTITAETS-BOX (das alte 1-m-Fenster): |dx| < nearXZ UND |dz| < nearXZ. Eine Quelle fuer die Zulaessigkeit UND die
    // NEAR/RESCUE-Klassifikation der gebundenen Paare (Ergebnis-Schleife in Resolve).
    private static bool IsNearBox(double dx, double dz, float nearXZ)
    {
        return Math.Abs(dx) < nearXZ && Math.Abs(dz) < nearXZ;
    }

    // Ist das Paar (Waise ep, Kandidat cp) zulaessig? Enge Box ODER (Kandidat "wide" UND Waise aktiv UND XZ-Abstand <= Rettungs-Radius).
    // EINE Quelle fuer die Kostenmatrix UND den Vorfilter "nuetzlicher Kandidat" (EC-1): ein freier Kandidat ist genau dann Spalte,
    // wenn diese Funktion fuer mindestens eine teilnehmende Waise true liefert — beide koennen nie auseinanderlaufen.
    // NaN-Positionen sind nie zulaessig (jeder Vergleich mit NaN ist false): ein NaN-Kandidat wird weder gebunden noch Spalte.
    // parked = geparkte ODER Duplikat-Waise (nur enge Box; der Park-Aufschlag kommt in der Matrix dazu).
    private static bool IsAdmissible(float* ep, bool parked, float* cp, byte wide, float nearXZ, double rescueSq)
    {
        double dx = (double)ep[0] - cp[0];
        double dz = (double)ep[2] - cp[2];
        return IsNearBox(dx, dz, nearXZ) || (wide != 0 && !parked && (dx * dx + dz * dz) <= rescueSq);
    }

    // Strikte Ordnung der Spalten (EC-6): (x, z, y) aufsteigend, bei exakt identischer Position der Kandidatenindex. Nur endliche
    // Positionen kommen hier an (nicht-endliche sind nie zulaessig, s. IsAdmissible), die Ordnung ist damit total.
    private static bool CandBefore(float* cPos, int a, int b)
    {
        float* pa = cPos + 3 * a;
        float* pb = cPos + 3 * b;
        if (pa[0] != pb[0])
        {
            return pa[0] < pb[0];
        }
        if (pa[2] != pb[2])
        {
            return pa[2] < pb[2];
        }
        if (pa[1] != pb[1])
        {
            return pa[1] < pb[1];
        }
        return a < b;
    }

    // Insertion-Sort der Spalten-Indizes nach CandBefore. n = Zahl der nuetzlichen Spalten (V459.5: ohne feste Obergrenze, n <= nC).
    // Worst Case (umgekehrt sortierte Eingabe) n * (n - 1) / 2 Vergleiche: n = 256 -> 32 640, n = 1000 -> 499 500 (~1-2 ms bei 2-3 ns je
    // Vergleich [ANNAHME, nicht gemessen]), n = 5000 -> ~12,5 Mio (~30 ms). Bei dichten Instanzen ist das dieselbe Groessenordnung wie der
    // Matrix-Aufbau (rows * cols Wurzeln); bei realistischem n (hunderte) unter einer Millisekunde.
    // Typisch (n ~ 40, Eingabe nach Edge gruppiert) wenige hundert. Kein Allokations-/Burst-Problem (nur int*-Zugriffe).
    private static void SortFreeByPosition(int* freeIdx, int n, float* cPos)
    {
        for (int i = 1; i < n; i++)
        {
            int key = freeIdx[i];
            int j = i - 1;
            while (j >= 0 && CandBefore(cPos, key, freeIdx[j]))
            {
                freeIdx[j + 1] = freeIdx[j];
                j--;
            }
            freeIdx[j + 1] = key;
        }
    }

    /// <summary>
    /// Hungarian (Kuhn-Munkres, Potenzial-Variante, O(n^2 m)). a = Kostenmatrix row-major [n x m], n &lt;= m.
    /// Ergebnis: p[j] (j = 1..m) = Zeile+1, die der Spalte j-1 zugewiesen ist (0 = keine). Minimiert die Summe der
    /// zugewiesenen Kosten; JEDE Zeile bekommt genau eine Spalte (unzulaessige Paare tragen BIG und werden vom Aufrufer
    /// verworfen). Deterministisch: gleiche Eingabe => gleiche Zuordnung; bei Gleichstand fuer eine einzelne Zeile gewinnt die kleinere Spaltennummer.
    /// </summary>
    public static void HungarianMin(long* a, int n, int m, long* u, long* v, int* p, int* way, long* minv, byte* used)
    {
        for (int i = 0; i <= n; i++)
        {
            u[i] = 0;
        }
        for (int j = 0; j <= m; j++)
        {
            v[j] = 0;
            p[j] = 0;
            way[j] = 0;
        }
        for (int i = 1; i <= n; i++)
        {
            p[0] = i;
            int j0 = 0;
            for (int j = 0; j <= m; j++)
            {
                minv[j] = INF;
                used[j] = 0;
            }
            do
            {
                used[j0] = 1;
                int i0 = p[j0];
                int j1 = 0;
                long delta = INF;
                for (int j = 1; j <= m; j++)
                {
                    if (used[j] == 0)
                    {
                        long cur = a[(long)(i0 - 1) * m + (j - 1)] - u[i0] - v[j];
                        if (cur < minv[j])
                        {
                            minv[j] = cur;
                            way[j] = j0;
                        }
                        if (minv[j] < delta)
                        {
                            delta = minv[j];
                            j1 = j;
                        }
                    }
                }
                for (int j = 0; j <= m; j++)
                {
                    if (used[j] != 0)
                    {
                        u[p[j]] += delta;
                        v[j] -= delta;
                    }
                    else
                    {
                        minv[j] -= delta;
                    }
                }
                j0 = j1;
            }
            while (p[j0] != 0);
            do
            {
                int j1 = way[j0];
                p[j0] = p[j1];
                j0 = j1;
            }
            while (j0 != 0);
        }
    }

    /// <summary>
    /// Loest die Zuordnung (s. Typkommentar). Eingaben (Zeiger, Laenge nE bzw. nC):
    ///   eKey   Entity-Schluessel je Eintrag (0 = keine Entity), ePos xyz je Eintrag (3 floats), eParked 1 = geparkt
    ///   cKey   Entity-Schluessel je Kandidat (eindeutig, != 0), cPos xyz je Kandidat, cWide 1 = Rettungs-Radius erlaubt
    /// Ausgaben (Laenge nE): outHow (HOW_*), outCand (Kandidatenindex bei HOW_ENTITY/NEAR/RESCUE, sonst -1),
    ///   outDistCm (XZ-Abstand Eintrag-Kandidat in cm bei NEAR/RESCUE, sonst 0),
    ///   outNearestCm (bei PARK/DUP/DISCARD-nach-Park: XZ-Abstand zum naechsten NACH Phase 2 noch FREIEN Kandidaten in cm,
    ///                 -1 wenn keiner frei — Kalibrier-Kennzahl fuer den Rettungs-Radius).
    /// Rueckgabe: 0, oder -1, wenn der Scratch zu klein ist ODER der Bedarf MAX_SCRATCH_BYTES ueberschreitet (V459.6: ScratchBytes(nE, nC) &lt; 0) —
    /// dann sind die Ausgaben NICHT gueltig und es wurde nichts geschrieben (weder Ausgaben noch Scratch). V459.5: FLAG_*-Bits werden nicht mehr
    /// gesetzt (keine Zeilen-/Spalten-Grenzen mehr); der Rueckgabetyp bleibt, damit die Aufrufer unveraendert funktionieren.
    /// </summary>
    public static int Resolve(
        int nE, long* eKey, float* ePos, byte* eParked,
        int nC, long* cKey, float* cPos, byte* cWide,
        float nearXZ, float rescueXZ, int maxParked,
        byte* outHow, int* outCand, int* outDistCm, int* outNearestCm,
        byte* scratch, long scratchBytes)
    {
        // V459.6: erst der BEDARF (ScratchBytes = einzige Quelle, inkl. MAX_SCRATCH_BYTES-Guard), DANN die Zeiger-Arithmetik von Layout. Vorher lief
        // Layout mit dem echten Scratch-Zeiger VOR der Pruefung `scratchBytes < need`: bei absurden Zaehlern (long-Ueberlauf im Layout, need negativ)
        // haette die Pruefung nie angeschlagen und Resolve mit ungueltigen Slices weitergearbeitet. So fasst der -1-Pfad keinen Zeiger an.
        long need = ScratchBytes(nE, nC);
        if (need < 0 || scratch == null || scratchBytes < need)
        {
            return -1;
        }
        Slices s = Layout(nE, nC, scratch, out _);
        for (int c = 0; c < nC; c++)
        {
            s.m_Claim[c] = -1;
        }
        for (int e = 0; e < nE; e++)
        {
            s.m_State[e] = ST_ORPHAN;
            outHow[e] = HOW_NONE;
            outCand[e] = -1;
            outDistCm[e] = 0;
            outNearestCm[e] = -1;
        }

        // ---- Phase 1: Entity-Match mit Claim-Set (erster Eintrag im Buffer gewinnt) ----
        for (int e = 0; e < nE; e++)
        {
            long key = eKey[e];
            if (key == 0)
            {
                continue;
            }
            int hit = -1;
            for (int c = 0; c < nC; c++)
            {
                if (cKey[c] == key)
                {
                    hit = c;
                    break;
                }
            }
            if (hit < 0)
            {
                continue;
            }
            if (s.m_Claim[hit] == -1)
            {
                s.m_Claim[hit] = e;
                s.m_State[e] = ST_BOUND;
                outHow[e] = HOW_ENTITY;
                outCand[e] = hit;
            }
            else
            {
                s.m_State[e] = ST_DUP;
            }
        }

        // ---- Phase 2 Vorbereitung: Waisen + NUETZLICHE freie Kandidaten (V459.3.1) ----
        int nOrph = 0;
        for (int e = 0; e < nE; e++)
        {
            // Duplikate (ST_DUP) nehmen mit Park-Semantik teil (s. Typkommentar); sie sind endlich positioniert oder werden hier verworfen.
            if (s.m_State[e] != ST_ORPHAN && s.m_State[e] != ST_DUP)
            {
                continue;
            }
            float* p = ePos + 3 * e;
            if (!IsFinite(p[0], p[1], p[2]))
            {
                s.m_State[e] = ST_DISCARD;
                continue;
            }
            s.m_OrphanIdx[nOrph++] = e;
        }
        // V459.5: ALLE Waisen nehmen teil (bis V459.3.3: nur die ersten 128 nach Eintragsindex, der Rest wurde ohne Partnersuche GEPARKT).
        int rows = nOrph;
        double rescueSq = (double)rescueXZ * rescueXZ;
        // V459.3.1 (EC-1): VORFILTER. Spalte der Kostenmatrix wird nur ein freier Kandidat, der fuer mindestens eine TEILNEHMENDE Waise
        // (alle `rows`) zulaessig ist — IsAdmissible, dieselbe Funktion wie in der Matrix. Vorher wurden die ersten freien Kandidaten
        // (Limit damals 128) in Kandidatenreihenfolge genommen (Node-SubLanes zuerst, dann Edge fuer Edge); bei grossen Kreuzungen
        // schnitt das die Lanes der letzten Edges ab, obwohl Eintraege exakt auf ihnen lagen => nach jedem Load GEPARKT statt gebunden
        // (Regression gegenueber dem Algorithmus vor V459.2, EC-1). Unveraendert bleibt das Optimum: eine Spalte ohne zulaessiges
        // Paar ist reines BIG und gleichwertig mit "keine Zuordnung". Die Aufwaertsreihenfolge der Kandidatenindizes bleibt
        // erhalten. V459.5: ein Spalten-Limit gibt es nicht mehr; der Vorfilter haelt nur noch die Matrix klein (Rechenzeit
        // ~ rows^2 * nFree statt rows^2 * nC).
        int nFree = 0;
        for (int c = 0; c < nC; c++)
        {
            if (s.m_Claim[c] != -1)
            {
                continue;
            }
            float* cp = cPos + 3 * c;
            bool useful = false;
            for (int r = 0; r < rows && !useful; r++)
            {
                int e = s.m_OrphanIdx[r];
                bool parked = eParked[e] != 0 || s.m_State[e] == ST_DUP; // Duplikat zaehlt wie geparkt (nur Box, Aufschlag)
                useful = IsAdmissible(ePos + 3 * e, parked, cp, cWide[c], nearXZ, rescueSq);
            }
            if (useful)
            {
                s.m_FreeIdx[nFree++] = c;
            }
        }
        // V459.3.3 (EC-6): reproduzierbare Spaltenreihenfolge — nach Position statt nach Kandidatenindex (s. TIE-BREAK im Typkommentar).
        SortFreeByPosition(s.m_FreeIdx, nFree, cPos);

        // V459.5: ZEILEN-VORFILTER (Gegenstueck zum Spalten-Vorfilter oben). Eine Waise OHNE zulaessigen Partner (keine freie Spalte in Box bzw.
        // Rettungs-Radius: verwaiste geparkte Eintraege, Massen-Abriss) kann in KEINEM Optimum ein zulaessiges Paar bilden; ihre Zeile besteht
        // nur aus BIG. Sie wird in Phase 3 in jedem Fall geparkt (ihre BIG-Zelle wuerde in der Ergebnis-Schleife ohnehin uebersprungen). Fuer die
        // Hungarian ist sie aber teuer: jede solche Zeile laeuft durch ALLE bereits belegten Auffuell-Spalten (Gleichstand) und treibt den Aufwand
        // auf die volle Schranke rows^2 * cols (gemessen: 400 Waisen / 5 nuetzliche Spalten = 64 Mio Schritte, 1000 Waisen = 1 Mrd; die fruehere
        // Zeilen-Grenze 128 hatte das nebenbei auf <= 2,1 Mio gedeckelt). Darum nehmen ab ROW_PREFILTER_FROM Waisen nur noch Zeilen MIT Partner an
        // der Optimierung teil; `rows` zaehlt ab hier diese Zeilen. Stabile Kompaktierung in m_OrphanIdx (Reihenfolge nach Eintragsindex bleibt).
        // Paarzahl und Kosten des Optimums bleiben unveraendert: ein Knoten ohne Kante aendert kein Matching (Beweis-Skript V459.5, Port:
        // 160 Instanzen, 0 Abweichungen; 1000 Waisen / 5 Spalten: 1,0 Mrd -> 3 600 Schritte). Nur die Auswahl unter exakt GLEICHEN Optima kann
        // sich aendern (gemessen nur in kuenstlich gleichstandsgesaettigten Gitter-Instanzen; sie bleibt deterministisch). Bis einschliesslich
        // ROW_PREFILTER_FROM Waisen findet keine Kompaktierung statt => dort ist alles bitgleich zu V459.3.3.
        if (rows > ROW_PREFILTER_FROM && nFree > 0)
        {
            int keep = 0;
            for (int r = 0; r < rows; r++)
            {
                int e = s.m_OrphanIdx[r];
                float* ep = ePos + 3 * e;
                bool parked = eParked[e] != 0 || s.m_State[e] == ST_DUP; // Duplikat zaehlt wie geparkt (nur Box, Aufschlag)
                bool hasPartner = false;
                for (int k = 0; k < nFree && !hasPartner; k++)
                {
                    int c = s.m_FreeIdx[k];
                    hasPartner = IsAdmissible(ep, parked, cPos + 3 * c, cWide[c], nearXZ, rescueSq);
                }
                if (hasPartner)
                {
                    s.m_OrphanIdx[keep++] = e; // keep <= r: das Lesen von m_OrphanIdx[r] (oben) liegt vor jedem Schreiben auf Index >= r
                }
            }
            rows = keep;
        }

        // ---- Phase 2: optimale Zuordnung ----
        if (rows > 0 && nFree > 0)
        {
            int cols = nFree > rows ? nFree : rows;
            // V459.5: BIG folgt der Zeilenzahl (Beweis und Nachrechnung an den Konstanten, Formel in BigFor). Dieselbe Variable baut die
            // Matrix UND filtert nach dem Solve die unzulaessigen Paare (cost >= big) — beide koennen nicht auseinanderlaufen.
            long big = BigFor(rows);
            for (int r = 0; r < rows; r++)
            {
                int e = s.m_OrphanIdx[r];
                float* ep = ePos + 3 * e;
                bool parked = eParked[e] != 0 || s.m_State[e] == ST_DUP; // Duplikat zaehlt wie geparkt (nur Box, Aufschlag)
                for (int k = 0; k < cols; k++)
                {
                    long cost = big;
                    if (k < nFree)
                    {
                        int c = s.m_FreeIdx[k];
                        float* cp = cPos + 3 * c;
                        if (IsAdmissible(ep, parked, cp, cWide[c], nearXZ, rescueSq))
                        {
                            cost = CostUm(ep, cp);
                            if (parked)
                            {
                                cost += PARK_PENALTY;
                            }
                        }
                    }
                    s.m_Cost[(long)r * cols + k] = cost;
                }
            }
            HungarianMin(s.m_Cost, rows, cols, s.m_U, s.m_V, s.m_P, s.m_Way, s.m_MinV, s.m_Used);
            for (int k = 0; k < cols; k++)
            {
                int pr = s.m_P[k + 1];
                if (pr == 0 || k >= nFree)
                {
                    continue;
                }
                int r = pr - 1;
                if (s.m_Cost[(long)r * cols + k] >= big)
                {
                    continue;
                }
                int e = s.m_OrphanIdx[r];
                int c = s.m_FreeIdx[k];
                float* ep = ePos + 3 * e;
                float* cp = cPos + 3 * c;
                double dx = (double)ep[0] - cp[0];
                double dz = (double)ep[2] - cp[2];
                bool near = IsNearBox(dx, dz, nearXZ);
                s.m_Claim[c] = e;
                s.m_State[e] = ST_BOUND;
                outHow[e] = near ? HOW_NEAR : HOW_RESCUE;
                outCand[e] = c;
                outDistCm[e] = (int)(Math.Sqrt(dx * dx + dz * dz) * 100.0 + 0.5);
            }
        }

        // ---- Phase 3: Waisen ohne Partner (und Duplikate) parken; Park-Limit ----
        int nPark = 0;
        for (int e = 0; e < nE; e++)
        {
            byte st = s.m_State[e];
            if (st == ST_ORPHAN || st == ST_DUP)
            {
                outHow[e] = st == ST_DUP ? HOW_DUP : HOW_PARK;
                s.m_State[e] = ST_PARK;
                nPark++;
                // Kalibrier-Kennzahl: naechster NACH Phase 2 noch freier Kandidat (egal ob erlaubt) — "wie viel Radius haette gereicht?"
                float* ep = ePos + 3 * e;
                if (IsFinite(ep[0], ep[1], ep[2]))
                {
                    int best = -1;
                    for (int c = 0; c < nC; c++)
                    {
                        if (s.m_Claim[c] != -1)
                        {
                            continue;
                        }
                        double d = DistXZ(ep, cPos + 3 * c) * 100.0 + 0.5;
                        int dcm = d < (double)int.MaxValue ? (int)d : int.MaxValue;
                        if (best < 0 || dcm < best)
                        {
                            best = dcm;
                        }
                    }
                    outNearestCm[e] = best;
                }
            }
            else if (st == ST_DISCARD)
            {
                outHow[e] = HOW_DISCARD;
            }
        }
        int drop = nPark - maxParked;
        if (drop > 0)
        {
            // erst bereits geparkte (Altlast), dann neu geparkte — jeweils nach Eintragsindex aufsteigend (aelteste zuerst)
            for (int pass = 0; pass < 2 && drop > 0; pass++)
            {
                for (int e = 0; e < nE && drop > 0; e++)
                {
                    if (s.m_State[e] != ST_PARK)
                    {
                        continue;
                    }
                    bool wasParked = eParked[e] != 0;
                    if ((pass == 0) == wasParked)
                    {
                        s.m_State[e] = ST_DISCARD;
                        outHow[e] = HOW_DISCARD;
                        drop--;
                    }
                }
            }
        }
        return 0; // V459.5: keine FLAG_*-Bits mehr (keine Zeilen-/Spalten-Grenzen); -1 nur oben bei zu kleinem Scratch
    }
}
