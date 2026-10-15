using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Entities;
using Unity.Mathematics;
using static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem;

namespace C2VM.TrafficToolEssentials.Utils;

public struct CustomPhaseUtils
{
    // =====================================================================================================
    // V459.2.1 / V459.2.5: EINE Quelle fuer die Positions-Toleranzen der Masken-Zuordnung.
    //   MATCH_XZ  Identitaets-Box ("ist das dieselbe Kante / dieselbe Lane?"): |dx| < MATCH_XZ UND |dz| < MATCH_XZ. Das ist
    //             das 1-m-Fenster, das ValidateBuffer bis V459.1 hatte (V422.05) — TryGet/LooseMatch (UI-Pfad) arbeiteten
    //             dagegen mit 0.5 m: eine UI mit veralteter Entity, deren Position 0.5-1.0 m neben dem Backend-Wert lag,
    //             bekam -1 und der Aufrufer legte per Add() einen DUPLIKAT-Eintrag an (LSD-5). Jetzt benutzen TryGet,
    //             LooseMatch UND der Matcher dieselbe Box, daher gilt: was der Matcher als "dieselbe Kante" bindet, findet
    //             TryGet auch per Position wieder.
    //   MATCH_Y   Hoehenfenster NUR fuer TryGet/LooseMatch (unveraendert 5.0). Der Matcher fenstert Y nicht, sondern gewichtet
    //             es mit 1/10 in den Kosten (wie der alte Algorithmus) — Rampen/Hanglagen duerfen eine Kante nicht "verlieren".
    //   *_RESCUE_RADIUS  Rettungs-Radius (XZ, Kreis) fuer AKTIVE Waisen: Setback-/Combine-/Replace-/Mod-Drift verschiebt die
    //             Kantenmitte um Meter, nicht um Zentimeter. [ANNAHME 15 m, Zessons-Vorgabe; Quelle: Schaetzung (Doktrin
    //             Stufe 5) — Abloesung per MASK-DIAG: `rescued`/`maxXZ` zeigen die reale Drift, `nearestFree max` bei
    //             geparkten Eintraegen zeigt, ob der Radius zu klein war.] Der Radius ist nur die OBERGRENZE zulaessiger Paare;
    //             WER zu WEM gehoert, entscheidet das globale Optimum (MaskAssignment), nicht der Radius.
    //   MAX_PARKED_*  Park-Limit je Node (Notbremse gegen unbegrenztes Wachstum). Ueberschuss => aelteste Eintraege endgueltig
    //             verworfen und als `dropped` gemeldet — die einzige Stelle, an der der Matcher Daten verliert (seit V459.5 hat der Kern
    //             keine Zeilen-/Spalten-Grenzen mehr, s. MaskAssignment-Typkommentar "KEINE FESTEN GRENZEN").
    //             V459.3.3 (EC-5): Edge 4 -> 16. Ein Massenereignis (Patch/Mod/Replace verschiebt ALLE Edges einer Node um mehr als den
    //             Rettungs-Radius) parkt bis zu #Arme Eintraege auf einmal; bei 4 verlor eine 6-Arm-Kreuzung schon im ERSTEN Ereignis
    //             2 Zuweisungen endgueltig — und zwar die AELTESTEN (niedrigster Index = zuerst angelegt = oft die wichtigsten). 16 deckte
    //             einen 8-Arm-Knoten zweimal ab. Kosten: ~120 B je Eintrag im Save (2 B Schema + 2 B Laengen-Praefix + 116 B Payload,
    //             EdgeGroupMask.SCHEMA3_PAYLOAD_LENGTH), also hoechstens ~1,9 KB je Node und nur, wenn die Grenze wirklich erreicht wird.
    //             SubLane blieb damals bei 32 (nicht Teil von EC-5; "Anhebung waere eine Zahl, aber erst mit MASK-DIAG-Daten").
    //             V459.5: Edge 16 -> 64, SubLane 32 -> 128. Grund: RoadBuilder-Strassen mit 12+ Spuren je Richtung und extreme User-Bauten
    //             (8 Arme x 24 SubLanes = ~192 Lane-Eintraege je Node, nach einem Strassenbau-Rebuild alle Waisen). Edge: 64 deckt einen
    //             16-Arm-Knoten viermal ab (16 deckte einen 8-Arm-Knoten nur zweimal). SubLane: ein Massenereignis auf einer RoadBuilder-
    //             Node mit > 32 Lane-Eintraegen haette die AELTESTEN verworfen; 128 deckt einen Monster-Knoten mit mehreren Rebuilds ab.
    //             Speicherkosten im Save, nur wenn die Grenze wirklich erreicht wird (je Eintrag 2 B Schema + 2 B Laengen-Praefix +
    //             Payload): Edge 120 B * 64 = 7,5 KB je Node; SubLane 82 B (Payload 78 B, SubLaneGroupMask.SCHEMA2_PAYLOAD_LENGTH) * 128 =
    //             ~10,25 KB je Node — vernachlaessigbar. Geparkte Eintraege sind bei jedem Re-Init Zeilen der Zuordnung; der Kern
    //             skaliert dafuer mit der tatsaechlichen Zahl (kein festes Zeilen-Limit mehr).
    // =====================================================================================================
    public const float MATCH_XZ = 1.0f;
    public const float MATCH_Y = 5.0f;
    public const float EDGE_RESCUE_RADIUS = 15.0f;
    public const float SUBLANE_RESCUE_RADIUS = 15.0f;
    public const int MAX_PARKED_EDGE = 64;
    public const int MAX_PARKED_SUBLANE = 128;

    // =====================================================================================================
    // V459.2.0 (F-0 MASK-DIAG): Zaehler je ValidateBuffer-Aufruf (= je Node). Der Init-Job summiert sie nur bei aktivem
    // Debug-Logging pro Thread-Block in ein NativeArray<int> (PTLIS.InitializeTrafficLightsJob.m_MaskDiag), der Main-Thread
    // loggt die Summen EINMAL je Lauf (PTLIS.LogMaskDiag). Jeder Zaehler hat seine Grundgesamtheit (`In`).
    //   In         Eintraege im Buffer VOR dem Lauf              Entity    Phase 1: Entity-Treffer (unveraendert gebunden)
    //   Near       Phase 2 innerhalb der Identitaets-Box         Rescued   Phase 2 NUR dank Rettungs-Radius = Faelle, in denen
    //                                                                      das alte Verfahren die Maske GELOESCHT haette
    //   RebindMaxCm  max XZ-Abstand aller Phase-2-Bindungen (cm)  Parked   Bestand geparkter Eintraege nach dem Lauf
    //   NewParked  in DIESEM Lauf neu geparkt (= im alten Verfahren geloescht)
    //   Dropped    ENDGUELTIG verworfen wegen Park-Limit (= echter Datenverlust)   Invalid  nicht-endliche Position (Schema-Sentinel)
    //   Dup        Entity-Duplikate (zweiter Eintrag derselben Kante)   NewEmpty  neu angelegte leere Edge-Eintraege (nur Edge)
    //   Ghost      Eintraege, aus denen Geisterbits entfernt wurden     NearestMaxCm  max Abstand eines nicht zugeordneten
    //                                                                      Eintrags zur naechsten noch FREIEN Kante (Radius-Kalibrierung)
    //   Capped     SPEICHER-GUARD (V459.6) ausgeloest: der Scratch-Bedarf der Node ueberschritt MaskAssignment.MAX_SCRATCH_BYTES (16 MiB = Matrix
    //              ~1445 x 1445) — die Node wurde UEBERSPRUNGEN (Maskenbuffer unveraendert, nichts gerechnet, nichts geparkt). Der Kern selbst setzt
    //              seine FLAG_*-Bits seit V459.5 nie mehr (keine Zeilen-/Spalten-Grenzen). Der Zaehler ist ein reiner Tripwire und MUSS 0 sein:
    //              auch Extrem-Nodes liegen real bei ~190 Eintraegen x ~400 Kandidaten (0,6 MiB); ein Wert > 0 heisst defekte Daten (Buffer-
    //              Wachstumsbug, korruptes Save) oder einen noch nie gesehenen Monster-Knoten
    //   V459.3.3 (Haertung, Empfehlung S-4 der Edge-Case-Analyse: Kalibrierung des Rettungs-Radius an echten Daten) — Kennzahlen NUR der
    //   Edge-Seite, nur ECHTE ARME (Edge hat hier Start oder Ende, Middle-Edges tragen den Sentinel (0,0,0) und zaehlen nicht):
    //   GapNodes   Nodes mit >= 2 Armen = Grundgesamtheit der beiden folgenden Zahlen
    //   GapLtR     davon Nodes, deren kleinster Abstand zweier Arme < EDGE_RESCUE_RADIUS ist: dort trennt der RADIUS nichts (mehrere Arme
    //              sind fuer eine Waise zulaessig), es entscheidet allein das globale Optimum. Anteil GapLtR/GapNodes ist der Messwert
    //              zur Modell-Aussage "78 % der Kreuzungen haben einen Nachbarabstand < 15 m" (LaneSignal_EdgeCase_Analysis, T1).
    //   MinGapCm   kleinster Armabstand ueber alle Nodes (cm) — MIN-Slot, gespeichert wird cm + 1, 0 = keine Messung. Eine Min-Zahl ohne
    //              die Grundgesamtheit GapNodes ist nicht deutbar (ein einzelner enger Y-Knoten bestimmt sie).
    // Aggregation (MaskMatchStats.Combine, EINE Quelle fuer Thread-Block-Summe UND Log-Summe): Max-Slots (RebindMaxCm, NearestMaxCm)
    // per Maximum, der Min-Slot (MinGapCm) per Minimum (0 = leer), alle anderen per Summe.
    // =====================================================================================================
    public const int S_NODES = 0;
    public const int S_E_IN = 1;
    public const int S_E_ENTITY = 2;
    public const int S_E_NEAR = 3;
    public const int S_E_RESCUED = 4;
    public const int S_E_REBIND_MAX_CM = 5;   // MAX
    public const int S_E_PARKED = 6;
    public const int S_E_NEW_PARKED = 7;
    public const int S_E_DROPPED = 8;
    public const int S_E_INVALID = 9;
    public const int S_E_DUP = 10;
    public const int S_E_NEW_EMPTY = 11;
    public const int S_E_GHOST = 12;
    public const int S_E_NEAREST_MAX_CM = 13; // MAX
    public const int S_E_CAPPED = 14;
    public const int S_S_IN = 15;
    public const int S_S_ENTITY = 16;
    public const int S_S_NEAR = 17;
    public const int S_S_RESCUED = 18;
    public const int S_S_REBIND_MAX_CM = 19;  // MAX
    public const int S_S_PARKED = 20;
    public const int S_S_NEW_PARKED = 21;
    public const int S_S_DROPPED = 22;
    public const int S_S_INVALID = 23;
    public const int S_S_DUP = 24;
    public const int S_S_GHOST = 25;
    public const int S_S_NEAREST_MAX_CM = 26; // MAX
    public const int S_S_CAPPED = 27;
    // V459.3.3: NEUE Slots hinten angehaengt (Slots werden nie umnummeriert). Hoechster Index 30 < SLOT_COUNT 31; das Diagnose-Array wird
    // in PTLIS.OnCreate als (MaxJobThreadCount + 1) x SLOT_COUNT allokiert, m_V ist `fixed int [SLOT_COUNT]` — beide folgen der Konstante.
    public const int S_E_GAP_NODES = 28;
    public const int S_E_GAP_LT_R = 29;
    public const int S_E_MIN_GAP_CM = 30;     // MIN (cm + 1, 0 = keine Messung)
    public const int SLOT_COUNT = 31;         // Block-Groesse je Thread im Diagnose-Array (Allokation = Thread-Zahl x SLOT_COUNT)

    public unsafe struct MaskMatchStats
    {
        public fixed int m_V[SLOT_COUNT];

        public static bool IsMaxSlot(int slot)
        {
            return slot == S_E_REBIND_MAX_CM || slot == S_E_NEAREST_MAX_CM || slot == S_S_REBIND_MAX_CM || slot == S_S_NEAREST_MAX_CM;
        }

        public static bool IsMinSlot(int slot)
        {
            return slot == S_E_MIN_GAP_CM;
        }

        public void Max(int slot, int value)
        {
            if (value > m_V[slot])
            {
                m_V[slot] = value;
            }
        }

        // MIN-Slot: gespeichert wird value + 1, 0 bedeutet "keine Messung" (das Diagnose-Array ist nullinitialisiert, 0 ist also der
        // Leerwert). Ein echter Abstand von 0 cm (zwei Arme exakt aufeinander) bleibt so von "nie gemessen" unterscheidbar.
        public void Min(int slot, int value)
        {
            int stored = value + 1;
            if (m_V[slot] == 0 || stored < m_V[slot])
            {
                m_V[slot] = stored;
            }
        }

        // Vereint zwei Werte desselben Slots: Max-Slots per Maximum, Min-Slots per Minimum (0 = leer), alle anderen per Summe. EINE Quelle
        // fuer AddTo (Thread-Block-Aggregation im Job) UND PTLIS.LogMaskDiag (Summe ueber alle Bloecke) — vorher stand die Max/Summe-
        // Unterscheidung an beiden Stellen einzeln; mit einem dritten Typ (Min) wuerde jede Kopie einzeln auseinanderlaufen koennen.
        public static int Combine(int slot, int current, int value)
        {
            if (IsMaxSlot(slot))
            {
                return value > current ? value : current;
            }
            if (IsMinSlot(slot))
            {
                if (value == 0)
                {
                    return current;
                }
                return current == 0 || value < current ? value : current;
            }
            return current + value;
        }

        // Vereint diese Zaehler in Thread-Block `block` des Diagnose-Arrays. Bounds-Guard gegen die ALLOKATIONSGROESSE
        // (nicht nur gegen die Slot-Belegung — DOKTRIN Abschnitt 6, Diagnose-Slots): ein zu kleines Array schreibt nichts.
        public void AddTo(NativeArray<int> array, int block)
        {
            int baseIdx = block * SLOT_COUNT;
            if (block < 0 || baseIdx + SLOT_COUNT > array.Length)
            {
                return;
            }
            for (int s = 0; s < SLOT_COUNT; s++)
            {
                array[baseIdx + s] = Combine(s, array[baseIdx + s], m_V[s]);
            }
        }
    }

    // V459.2.4: Arbeitsspeicher EINES ValidateBuffer-Teils (Edge ODER SubLane) in einem einzigen Temp-Block — ein Dispose,
    // keine Streuung ueber ein Dutzend NativeArrays (V284: vergessene Disposes in parallelen Jobs sind eine reale Leck-Klasse).
    private unsafe struct Work
    {
        public long* m_EKey;          // [nE] Entity-Schluessel je Eintrag
        public float* m_EPos;         // [3 nE]
        public byte* m_EParked;       // [nE]
        public long* m_CKey;          // [nC] Entity-Schluessel je Kandidat
        public float* m_CPos;         // [3 nC]
        public byte* m_CWide;         // [nC] 1 = Rettungs-Radius erlaubt
        public Entity* m_CEntity;     // [nC]
        public byte* m_CClaimed;      // [nC] 1 = von einem Eintrag belegt (Add-Loop der Edge-Seite)
        public byte* m_OutHow;        // [nE]
        public int* m_OutCand;        // [nE]
        public int* m_OutDist;        // [nE]
        public int* m_OutNear;        // [nE]
        public byte* m_Scratch;       // Kern-Scratch
        public long m_ScratchBytes;
    }

    // V459.6: count ist long (wie MaskAssignment.Take) — bis V459.5 war es int, und LayoutWork castete den Kern-Scratch mit (int)scratchBytes hinein:
    // ab 2 GiB wurde daraus ein negativer oder zu kleiner Wert (Reproduktion: workspace/2026-10-14/V459_6_Repro). Jetzt gibt es in dieser Kette
    // keinen Cast mehr; der einzige verbleibende ist die NativeArray-Laenge in TryAllocWork (API-bedingt int, dort bewiesen sicher).
    private static unsafe byte* Bump(ref byte* cur, ref long total, long count, int elemSize)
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

    // Eine Layout-Funktion fuer Groesse UND Zuweisung (basePtr == null => nur messen), s. MaskAssignment.Layout.
    // V459.6: scratchBytes kommt vom Aufrufer (TryAllocWork = MaskAssignment.ScratchBytes, dort bereits gegen MAX_SCRATCH_BYTES geprueft, >= 0);
    // vorher rief LayoutWork ScratchBytes selbst und castete das Ergebnis auf int.
    private static unsafe Work LayoutWork(int nE, int nC, long scratchBytes, byte* basePtr, out long total)
    {
        Work w = default;
        total = 0;
        byte* cur = basePtr;
        w.m_EKey = (long*)Bump(ref cur, ref total, nE, 8);
        w.m_EPos = (float*)Bump(ref cur, ref total, 3L * nE, 4);
        w.m_EParked = Bump(ref cur, ref total, nE, 1);
        w.m_CKey = (long*)Bump(ref cur, ref total, nC, 8);
        w.m_CPos = (float*)Bump(ref cur, ref total, 3L * nC, 4);
        w.m_CWide = Bump(ref cur, ref total, nC, 1);
        w.m_CEntity = (Entity*)Bump(ref cur, ref total, nC, UnsafeUtility.SizeOf<Entity>());
        w.m_CClaimed = Bump(ref cur, ref total, nC, 1);
        w.m_OutHow = Bump(ref cur, ref total, nE, 1);
        w.m_OutCand = (int*)Bump(ref cur, ref total, nE, 4);
        w.m_OutDist = (int*)Bump(ref cur, ref total, nE, 4);
        w.m_OutNear = (int*)Bump(ref cur, ref total, nE, 4);
        w.m_ScratchBytes = scratchBytes;
        w.m_Scratch = Bump(ref cur, ref total, scratchBytes, 1);
        return w;
    }

    // V459.6: Speicher-Guard + Allokation + Zuweisung des Arbeitsspeichers an EINER Stelle (Edge- UND SubLane-Seite). Liefert false, wenn der
    // Kern-Scratch MaskAssignment.MAX_SCRATCH_BYTES ueberschreiten wuerde (ScratchBytes < 0) — dann wurde NICHTS allokiert, der Aufrufer
    // laesst seinen Buffer unveraendert (Herleitung des Werts und der Folgen: MaskAssignment.MAX_SCRATCH_BYTES). Eine Allokation ohne Guard ist
    // damit nicht mehr moeglich (Mechanismus statt Warn-Kommentar).
    // Der (int)-Cast der NativeArray-Laenge (die API verlangt int) ist hier BEWEISBAR sicher: ScratchBytes liefert nur Werte <= MAX_SCRATCH_BYTES
    // (16 MiB), und der Work-Anteil ist hoechstens 34 B * nE + 30 B * nC <= 64 B * MaskAssignment.MAX_COUNT (524 288) = 32 MiB. Summe <= 48 MiB
    // (50,3 MB), also (totalBytes + 7) / 8 <= 6,3 Mio Elemente — weit unter int.MaxValue. Die Block-Groesse stimmt damit immer mit dem Layout
    // ueberein, das Resolve voraussetzt (`scratchBytes` = w.m_ScratchBytes liegt INNERHALB des allokierten Blocks).
    private static unsafe bool TryAllocWork(int nE, int nC, out NativeArray<long> block, out Work w)
    {
        block = default;
        w = default;
        long scratchBytes = MaskAssignment.ScratchBytes(nE, nC);
        if (scratchBytes < 0)
        {
            return false;
        }
        LayoutWork(nE, nC, scratchBytes, null, out long totalBytes);
        block = new NativeArray<long>((int)((totalBytes + 7) / 8), Allocator.Temp, NativeArrayOptions.ClearMemory);
        w = LayoutWork(nE, nC, scratchBytes, (byte*)block.GetUnsafePtr(), out _);
        return true;
    }

    // Entity -> 64-Bit-Schluessel fuer den Kern. Entity.Null (Index 0, Version 0) ergibt 0 = "keine Entity".
    private static long EntityKey(Entity entity)
    {
        return ((long)entity.Version << 32) | (uint)entity.Index;
    }

    // V459.2.3 (LSD-6): Geisterbits. Bit i == Phasen-Index i; Bits >= phaseCount gehoeren zu keiner Phase (Stale-Write der UI
    // nach Phase-Delete/Swap, Alt-Saves). Sie wuerden beim naechsten Phase-Add ploetzlich aktiv. phaseCount <= 0 (kein Phasen-
    // Kontext) maskiert NICHTS (echte Mauer gegen einen Fehlaufruf: eine 0-Maske wuerde ALLE Zuweisungen loeschen);
    // phaseCount >= 16 behaelt alle 16 Bits.
    private static ushort GhostKeepMask(int phaseCount)
    {
        if (phaseCount <= 0 || phaseCount >= 16)
        {
            return ushort.MaxValue;
        }
        return (ushort)((1 << phaseCount) - 1);
    }

    private static ushort ClampBits(ushort value, ushort keep, ref bool changed)
    {
        ushort clamped = (ushort)(value & keep);
        if (clamped != value)
        {
            changed = true;
        }
        return clamped;
    }

    private static void ClampSignal(ref GroupMask.Signal signal, ushort keep, ref bool changed)
    {
        signal.m_GoGroupMask = ClampBits(signal.m_GoGroupMask, keep, ref changed);
        signal.m_YieldGroupMask = ClampBits(signal.m_YieldGroupMask, keep, ref changed);
    }

    private static void ClampTurn(ref GroupMask.Turn turn, ushort keep, ref bool changed)
    {
        ClampSignal(ref turn.m_Left, keep, ref changed);
        ClampSignal(ref turn.m_Straight, keep, ref changed);
        ClampSignal(ref turn.m_Right, keep, ref changed);
        ClampSignal(ref turn.m_UTurn, keep, ref changed);
    }

    // Alle Maskenfelder von EdgeGroupMask (15 Signale) / SubLaneGroupMask (9 Signale). Liefert true, wenn ein Bit entfernt wurde.
    private static bool ClampGhostBits(ref EdgeGroupMask mask, ushort keep)
    {
        bool changed = false;
        ClampTurn(ref mask.m_Car, keep, ref changed);
        ClampTurn(ref mask.m_PublicCar, keep, ref changed);
        ClampTurn(ref mask.m_Track, keep, ref changed);
        ClampSignal(ref mask.m_PedestrianStopLine, keep, ref changed);
        ClampSignal(ref mask.m_PedestrianNonStopLine, keep, ref changed);
        ClampSignal(ref mask.m_Bicycle, keep, ref changed);
        return changed;
    }

    private static bool ClampGhostBits(ref SubLaneGroupMask mask, ushort keep)
    {
        bool changed = false;
        ClampTurn(ref mask.m_Car, keep, ref changed);
        ClampTurn(ref mask.m_Track, keep, ref changed);
        ClampSignal(ref mask.m_Pedestrian, keep, ref changed);
        return changed;
    }

    public static bool IsParked(in EdgeGroupMask mask)
    {
        return (mask.m_Options & EdgeGroupMask.Options.Parked) != 0;
    }

    public static bool IsParked(in SubLaneGroupMask mask)
    {
        return (mask.m_Options & SubLaneGroupMask.Options.Parked) != 0;
    }

    /// <summary>
    /// V459.2 (LSD-1/3/4/6, Lane-Signal-Data-Loss): ordnet die gespeicherten Masken den AKTUELLEN Edges/SubLanes zu und raeumt auf.
    /// Laeuft im Init-Job (Burst, parallel ueber Nodes) bei jedem Re-Init einer CustomPhase-Node und nach JEDEM Load (Entities
    /// werden nicht serialisiert — die Position ist die einzige Bruecke).
    /// Ablauf je Buffer (Details und Beweise: MaskAssignment + Kern-Harness workspace/2026-10-14/MaskAssignmentTest; diese Datei
    /// selbst lief im Harness workspace/2026-10-14/MaskOrchestrationTest gegen den alten Code V459.1 auf Buffer-Ebene;
    /// V459.3: workspace/2026-10-14/LaneEC_KernelTest + LaneEC_OrchTest — Vorher/Nachher gegen den Stand V459.2):
    ///   1. Entity-Match mit Claim-Set (jede Kante nur einmal, erster Eintrag gewinnt) — Position wird aufgefrischt,
    ///   2. Waisen x NUETZLICHE freie Kanten (V459.3.1: nur Kandidaten, die fuer mindestens eine Waise zulaessig sind): global optimale
    ///      Zuordnung (Identitaets-Box ODER Rettungs-Radius fuer aktive Waisen auf "wide" Kandidaten),
    ///   3. Waisen ohne Partner werden GEPARKT statt geloescht (Bits bleiben, Entity = Null, Flag Parked), Park-Limit,
    ///   4. (Edge) freie Edges bekommen einen leeren Eintrag (V445.4 F-03: neue Edge = rot bis zugewiesen; auch Middle-Edges, s. ValidateEdgeMasks),
    ///   5. Geisterbits >= phaseCount werden aus ALLEN Eintraegen maskiert.
    /// Die Reihenfolge der Eintraege bleibt stabil (kein RemoveAtSwapBack mehr — Copy/Paste mappt per Index).
    /// phaseCount = Laenge des CustomPhaseData-Buffers (>= 1, hasCustomPhases-Gate des Aufrufers).
    /// </summary>
    public static unsafe void ValidateBuffer(ref InitializeTrafficLightsJob job, Entity nodeEntity, DynamicBuffer<SubLane> nodeSubLaneBuffer, DynamicBuffer<ConnectedEdge> connectedEdgeBuffer, DynamicBuffer<EdgeGroupMask> edgeGroupMaskBuffer, DynamicBuffer<SubLaneGroupMask> subLaneGroupMaskBuffer, BufferLookup<SubLane> subLaneLookup, int phaseCount, out MaskMatchStats stats)
    {
        stats = default;
        stats.m_V[S_NODES] = 1;
        ushort keep = GhostKeepMask(phaseCount);

        // Eindeutige ConnectedEdge-Liste: dieselbe Edge kann mehrfach im Buffer stehen (Schleifen-Edge, Fremd-Mod). Der alte
        // Add-Loop erzeugte pro Entity nur EINEN Eintrag — das bleibt so (kein Duplikat-Eintrag fuer dieselbe Kante).
        int connectedCount = connectedEdgeBuffer.Length;
        NativeArray<Entity> uniqueEdges = new NativeArray<Entity>(connectedCount, Allocator.Temp, NativeArrayOptions.UninitializedMemory);
        int uniqueCount = 0;
        for (int j = 0; j < connectedCount; j++)
        {
            Entity edge = connectedEdgeBuffer[j].m_Edge;
            bool duplicate = false;
            for (int k = 0; k < uniqueCount; k++)
            {
                if (uniqueEdges[k] == edge)
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
            {
                uniqueEdges[uniqueCount++] = edge;
            }
        }

        ValidateEdgeMasks(ref job, nodeEntity, uniqueEdges, uniqueCount, edgeGroupMaskBuffer, keep, ref stats);
        ValidateSubLaneMasks(ref job, nodeEntity, nodeSubLaneBuffer, uniqueEdges, uniqueCount, subLaneGroupMaskBuffer, subLaneLookup, keep, ref stats);

        uniqueEdges.Dispose();
    }

    // V459.3.3 (MASK-DIAG minGap): kleinster XZ-Abstand zweier verschiedener ARME dieser Node (arm[i] == 1 = echter Arm, s. wide-Flag in
    // ValidateEdgeMasks; Middle-Edges mit Sentinel-Position zaehlen nicht). Liefert die Messwerte zur Radius-Kalibrierung (Slots
    // GapNodes/GapLtR/MinGapCm, Doku am Slot-Block). Nodes mit weniger als 2 Armen messen nichts. O(n^2) ueber n <= ~10 Arme.
    private static unsafe void MeasureArmGap(ref MaskMatchStats stats, float* pos, byte* arm, int count)
    {
        int arms = 0;
        double minSq = double.MaxValue;
        for (int a = 0; a < count; a++)
        {
            if (arm[a] == 0)
            {
                continue;
            }
            arms++;
            for (int b = a + 1; b < count; b++)
            {
                if (arm[b] == 0)
                {
                    continue;
                }
                double dx = (double)pos[3 * a] - pos[3 * b];
                double dz = (double)pos[3 * a + 2] - pos[3 * b + 2];
                double dsq = dx * dx + dz * dz;
                if (dsq < minSq)
                {
                    minSq = dsq;
                }
            }
        }
        if (arms < 2 || minSq == double.MaxValue)
        {
            return; // < 2 Arme (nichts zu messen) oder nur nicht-endliche Positionen
        }
        stats.m_V[S_E_GAP_NODES] = 1;
        stats.Min(S_E_MIN_GAP_CM, (int)(math.sqrt(minSq) * 100.0 + 0.5));
        if (minSq < (double)EDGE_RESCUE_RADIUS * EDGE_RESCUE_RADIUS)
        {
            stats.m_V[S_E_GAP_LT_R] = 1;
        }
    }

    private static unsafe void ValidateEdgeMasks(ref InitializeTrafficLightsJob job, Entity nodeEntity, NativeArray<Entity> edges, int edgeCount, DynamicBuffer<EdgeGroupMask> buffer, ushort keep, ref MaskMatchStats stats)
    {
        int nm = buffer.Length;
        if (nm == 0 && edgeCount == 0)
        {
            return;
        }
        stats.m_V[S_E_IN] = nm;

        // V459.6: Speicher-Guard + Allokation an EINER Stelle (TryAllocWork). Ueber MaskAssignment.MAX_SCRATCH_BYTES wird nichts allokiert und der
        // Buffer UNVERAENDERT gelassen (kein Parken, kein Verwerfen, auch kein Add-Loop) — nur der Tripwire-Zaehler S_E_CAPPED wird gesetzt.
        if (!TryAllocWork(nm, edgeCount, out NativeArray<long> block, out Work w))
        {
            stats.m_V[S_E_CAPPED] = 1;
            return;
        }

        // Kandidaten = aktuelle Edges. V459.3.2 (EC-3): "wide" (= darf per Rettungs-Radius als Ziel dienen) ist nur ein ECHTER ARM:
        // die Edge hat an dieser Node Start oder Ende (NodeUtils.IsEdgeEndpoint, Formel-Quelle zu GetEdgePosition). Alle anderen
        // Eintraege im ConnectedEdge-Buffer (Middle-Edges) tragen als Position den Sentinel (0,0,0) — als Rettungs-Ziel haette eine
        // verwaiste Maske eines Arms, der ZUFAELLIG innerhalb 15 m um den Kartenursprung lag, diese Edge geerbt (Maske weg, Edge ohne
        // Lane-Bezug). Die Position (0,0,0) selbst zaehlt ebenfalls nicht als Ziel-Position (Defense-in-Depth fuer einen Endpunkt, dessen
        // EdgeGeometry-Komponente fehlt => GetEdgePosition faellt auf default zurueck; [ANNAHME] kommt wegen der Systemreihenfolge
        // GeometrySystem -> PTLIS nicht vor — billige Mauer, kein Umbau). NICHT geaendert (bewusst): Middle-Edges bleiben KANDIDATEN
        // fuer Entity-Treffer (Phase 1) und die enge Box und bekommen im Add-Loop weiter ihren leeren Eintrag — die Invariante
        // "jede ConnectedEdge hat einen Eintrag" (CustomPhaseProcessor.ProcessLanes, V445.4 F-03) haengt daran: Node-Lanes mit einer
        // Middle-Edge als Quelle/Ziel (LaneSystem "MiddleConnection") lesen deren Maske; ohne Eintrag (TryGet < 0) behielte eine
        // Crosswalk-Lane den Default "frei" (m_GroupMask = ushort.MaxValue), mit dem leeren Eintrag bekommt sie dessen Maske (0 = Rot
        // bis zugewiesen) — ein Verhaltenswechsel, den EC-3 nicht rechtfertigt. [Abweichung von der Empfehlung der Edge-Case-Analyse
        // ("Middle-Edges weder Kandidat noch Add-Loop"): dort war "aendert fuer ProcessLanes nichts Wesentliches" nicht am Code belegt.]
        for (int j = 0; j < edgeCount; j++)
        {
            Entity edge = edges[j];
            float3 pos = NodeUtils.GetEdgePosition(ref job, nodeEntity, edge);
            bool isArm = NodeUtils.IsEdgeEndpoint(ref job, nodeEntity, edge) && !(pos.x == 0f && pos.y == 0f && pos.z == 0f);
            w.m_CKey[j] = EntityKey(edge);
            w.m_CEntity[j] = edge;
            w.m_CPos[3 * j] = pos.x;
            w.m_CPos[3 * j + 1] = pos.y;
            w.m_CPos[3 * j + 2] = pos.z;
            w.m_CWide[j] = (byte)(isArm ? 1 : 0);
        }
        MeasureArmGap(ref stats, w.m_CPos, w.m_CWide, edgeCount);
        // Eintraege
        for (int i = 0; i < nm; i++)
        {
            EdgeGroupMask mask = buffer[i];
            float3 pos = mask.m_Position;
            w.m_EKey[i] = EntityKey(mask.m_Edge);
            w.m_EPos[3 * i] = pos.x;
            w.m_EPos[3 * i + 1] = pos.y;
            w.m_EPos[3 * i + 2] = pos.z;
            w.m_EParked[i] = (byte)(IsParked(in mask) ? 1 : 0);
        }

        int flags = nm > 0
            ? MaskAssignment.Resolve(nm, w.m_EKey, w.m_EPos, w.m_EParked, edgeCount, w.m_CKey, w.m_CPos, w.m_CWide,
                MATCH_XZ, EDGE_RESCUE_RADIUS, MAX_PARKED_EDGE, w.m_OutHow, w.m_OutCand, w.m_OutDist, w.m_OutNear, w.m_Scratch, w.m_ScratchBytes)
            : 0;
        if (flags < 0)
        {
            // Scratch-Groesse inkonsistent (kann nicht eintreten: Layout und Resolve teilen sich ScratchBytes) — im Zweifel
            // NICHTS aendern, nur Geisterbits/Add-Loop unten laufen lassen waere unsicher; also: Buffer unveraendert lassen.
            block.Dispose();
            return;
        }
        // V459.5: TRIPWIRE, kein aktiver Pfad — der Kern setzt die CAPPED-Flags seit dem Wegfall der Zeilen-/Spalten-Grenzen nie mehr (flags ist
        // 0 oder -1, -1 ist oben abgefangen). Der Zaehler bleibt (Diagnose-Slot, PTLIS.LogMaskDiag warnt bei > 0), falls je wieder eine Grenze kommt.
        // V459.6: Den Zaehler setzt seither der Speicher-Guard (TryAllocWork oben); dieser Zweig ist nur noch die Wache fuer eine kuenftige Kern-Grenze.
        if ((flags & (MaskAssignment.FLAG_ROWS_CAPPED | MaskAssignment.FLAG_COLS_CAPPED)) != 0)
        {
            stats.m_V[S_E_CAPPED] = 1;
        }

        // Ergebnis anwenden: in-place-Kompaktierung (Schreibindex <= Leseindex), Reihenfolge der Eintraege bleibt stabil.
        int write = 0;
        for (int i = 0; i < nm; i++)
        {
            EdgeGroupMask mask = buffer[i];
            byte how = w.m_OutHow[i];
            bool wasParked = w.m_EParked[i] != 0;
            if (how == MaskAssignment.HOW_DISCARD)
            {
                float3 pos = mask.m_Position;
                bool finite = math.all(math.isfinite(pos));
                stats.m_V[finite ? S_E_DROPPED : S_E_INVALID]++;
                continue;
            }
            if (how == MaskAssignment.HOW_ENTITY || how == MaskAssignment.HOW_NEAR || how == MaskAssignment.HOW_RESCUE)
            {
                int c = w.m_OutCand[i];
                mask.m_Edge = w.m_CEntity[c];
                mask.m_Position = new float3(w.m_CPos[3 * c], w.m_CPos[3 * c + 1], w.m_CPos[3 * c + 2]);
                mask.m_Options &= ~EdgeGroupMask.Options.Parked;
                w.m_CClaimed[c] = 1;
                if (how == MaskAssignment.HOW_ENTITY)
                {
                    stats.m_V[S_E_ENTITY]++;
                }
                else
                {
                    stats.m_V[how == MaskAssignment.HOW_NEAR ? S_E_NEAR : S_E_RESCUED]++;
                    stats.Max(S_E_REBIND_MAX_CM, w.m_OutDist[i]);
                }
            }
            else // HOW_PARK / HOW_DUP
            {
                mask.m_Edge = Entity.Null;
                mask.m_Options |= EdgeGroupMask.Options.Parked;
                stats.m_V[S_E_PARKED]++;
                if (!wasParked)
                {
                    stats.m_V[S_E_NEW_PARKED]++;
                }
                if (how == MaskAssignment.HOW_DUP)
                {
                    stats.m_V[S_E_DUP]++;
                }
                stats.Max(S_E_NEAREST_MAX_CM, w.m_OutNear[i]);
            }
            if (ClampGhostBits(ref mask, keep))
            {
                stats.m_V[S_E_GHOST]++;
            }
            buffer[write++] = mask;
        }
        if (write < nm)
        {
            buffer.RemoveRange(write, nm - write);
        }

        // Add-Loop: jede Edge ohne Eintrag bekommt einen LEEREN (V445.4 F-03: eine neue Edge ist rot, bis sie zugewiesen wird).
        for (int j = 0; j < edgeCount; j++)
        {
            if (w.m_CClaimed[j] == 0)
            {
                buffer.Add(new EdgeGroupMask(w.m_CEntity[j], new float3(w.m_CPos[3 * j], w.m_CPos[3 * j + 1], w.m_CPos[3 * j + 2])));
                stats.m_V[S_E_NEW_EMPTY]++;
            }
        }
        block.Dispose();
    }

    // Kann diese SubLane ein SubLaneGroupMask-Ziel sein (= eine Lane, die TTE im Panel als Maskenziel listet)? Spiegel zu
    // NodeUtils.GetEdgeInfoList / CustomPhaseProcessor.ProcessLanes (searchKey): Edge-SubLane, die als Quelle einer Node-Lane
    // dient (CarLane oder TrackLane, keine MasterLane, Ende an der Node), oder eine Crosswalk-Node-Lane. Nur fuer die RETTUNG
    // (weiter Radius) relevant — im engen Fenster bleibt jede Lane zulaessig (bit-identisch zum alten Algorithmus).
    private static bool IsMaskableEdgeSubLane(ref InitializeTrafficLightsJob job, Entity subLane, float3 nodePosition, bool hasNodePosition)
    {
        if (job.m_MasterLaneData.HasComponent(subLane))
        {
            return false;
        }
        if (!job.m_CarLaneData.HasComponent(subLane) && !job.m_ExtraTypeHandle.m_TrackLane.HasComponent(subLane))
        {
            return false;
        }
        if (!hasNodePosition)
        {
            return true;
        }
        // Quell-Lane einer Node-Lane endet an der Node: die Kurve liegt mit d naeher an der Node als mit a (Vanillas eigener
        // Test fuer "welches Ende gehoert zur Node", PTLIS.FindMoveableBridgeData; GetSubLanePosition nutzt ebenfalls d).
        // Gleichstand (<=) bleibt zulaessig — z.B. Schleifen-Edges mit beiden Enden an der Node.
        if (!job.m_CurveData.TryGetComponent(subLane, out Curve curve))
        {
            return false;
        }
        return math.distancesq(nodePosition, curve.m_Bezier.d) <= math.distancesq(nodePosition, curve.m_Bezier.a);
    }

    private static bool IsMaskableNodeSubLane(ref InitializeTrafficLightsJob job, Entity subLane)
    {
        return job.m_PedestrianLaneData.TryGetComponent(subLane, out PedestrianLane pedestrianLane)
            && (pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0;
    }

    private static unsafe void ValidateSubLaneMasks(ref InitializeTrafficLightsJob job, Entity nodeEntity, DynamicBuffer<SubLane> nodeSubLaneBuffer, NativeArray<Entity> edges, int edgeCount, DynamicBuffer<SubLaneGroupMask> buffer, BufferLookup<SubLane> subLaneLookup, ushort keep, ref MaskMatchStats stats)
    {
        int nm = buffer.Length;
        if (nm == 0)
        {
            return; // kein Add-Loop auf der SubLane-Seite (Eintraege entstehen erst beim ersten Klick/Seeding) => nichts zu pruefen
        }
        stats.m_V[S_S_IN] = nm;

        // Kandidaten = alle SubLanes der Node und aller (eindeutigen) ConnectedEdges, in der Reihenfolge der Buffer (Node zuerst).
        // V459.3.1/.3 (EC-1/EC-6): Die Zahl ist gross (im Schnitt 36,5 Node-SubLanes je Ampel-Node im Save des Entwicklers, Einzel-Node-Laeufe bis 86, PLUS alle Lanes
        // aller Edges) und die Reihenfolge nicht stabil (ConnectedEdge wird bei jedem Edge-Update umsortiert) — beides faengt der Kern
        // selbst ab: er nimmt nur NUETZLICHE Kandidaten (fuer mindestens einen Eintrag zulaessig) in die Matrix und sortiert sie nach
        // Position. Phase 1 (Entity) und die Kalibrier-Kennzahl nearestFree sehen weiter ALLE Kandidaten. Hier wird deshalb bewusst
        // NICHT vorgefiltert (zwei Kopien der Zulaessigkeits-Regel koennten auseinanderlaufen).
        int laneCount = nodeSubLaneBuffer.Length;
        for (int j = 0; j < edgeCount; j++)
        {
            if (subLaneLookup.TryGetBuffer(edges[j], out DynamicBuffer<SubLane> edgeLanes))
            {
                laneCount += edgeLanes.Length;
            }
        }

        // V459.6: Speicher-Guard + Allokation an EINER Stelle (TryAllocWork), s. ValidateEdgeMasks. Hier ist der Guard der realistischere Fall (die
        // Kandidatenzahl umfasst ALLE SubLanes der Node und ihrer Edges): Nodes ueber 16 MiB Scratch (Matrix ~1445 x 1445) bleiben unveraendert.
        if (!TryAllocWork(nm, laneCount, out NativeArray<long> block, out Work w))
        {
            stats.m_V[S_S_CAPPED] = 1;
            return;
        }

        bool hasNodePosition = job.m_NodeData.TryGetComponent(nodeEntity, out Game.Net.Node node);
        float3 nodePosition = hasNodePosition ? node.m_Position : float3.zero;

        int k = 0;
        for (int n = 0; n < nodeSubLaneBuffer.Length; n++)
        {
            Entity lane = nodeSubLaneBuffer[n].m_SubLane;
            FillSubLaneCandidate(ref job, ref w, k, laneCount, lane, IsMaskableNodeSubLane(ref job, lane));
            k++;
        }
        for (int j = 0; j < edgeCount; j++)
        {
            if (!subLaneLookup.TryGetBuffer(edges[j], out DynamicBuffer<SubLane> edgeLanes))
            {
                continue;
            }
            for (int n = 0; n < edgeLanes.Length; n++)
            {
                Entity lane = edgeLanes[n].m_SubLane;
                FillSubLaneCandidate(ref job, ref w, k, laneCount, lane, IsMaskableEdgeSubLane(ref job, lane, nodePosition, hasNodePosition));
                k++;
            }
        }
        for (int i = 0; i < nm; i++)
        {
            SubLaneGroupMask mask = buffer[i];
            float3 pos = mask.m_Position;
            w.m_EKey[i] = EntityKey(mask.m_SubLane);
            w.m_EPos[3 * i] = pos.x;
            w.m_EPos[3 * i + 1] = pos.y;
            w.m_EPos[3 * i + 2] = pos.z;
            w.m_EParked[i] = (byte)(IsParked(in mask) ? 1 : 0);
        }

        int flags = MaskAssignment.Resolve(nm, w.m_EKey, w.m_EPos, w.m_EParked, laneCount, w.m_CKey, w.m_CPos, w.m_CWide,
            MATCH_XZ, SUBLANE_RESCUE_RADIUS, MAX_PARKED_SUBLANE, w.m_OutHow, w.m_OutCand, w.m_OutDist, w.m_OutNear, w.m_Scratch, w.m_ScratchBytes);
        if (flags < 0)
        {
            block.Dispose();
            return;
        }
        // V459.5: TRIPWIRE (s. ValidateEdgeMasks) — der Kern setzt die CAPPED-Flags nie mehr; V459.6: den Zaehler setzt der Speicher-Guard oben.
        if ((flags & (MaskAssignment.FLAG_ROWS_CAPPED | MaskAssignment.FLAG_COLS_CAPPED)) != 0)
        {
            stats.m_V[S_S_CAPPED] = 1;
        }

        int write = 0;
        for (int i = 0; i < nm; i++)
        {
            SubLaneGroupMask mask = buffer[i];
            byte how = w.m_OutHow[i];
            bool wasParked = w.m_EParked[i] != 0;
            if (how == MaskAssignment.HOW_DISCARD)
            {
                float3 pos = mask.m_Position;
                bool finite = math.all(math.isfinite(pos));
                stats.m_V[finite ? S_S_DROPPED : S_S_INVALID]++;
                continue;
            }
            if (how == MaskAssignment.HOW_ENTITY || how == MaskAssignment.HOW_NEAR || how == MaskAssignment.HOW_RESCUE)
            {
                int c = w.m_OutCand[i];
                mask.m_SubLane = w.m_CEntity[c];
                mask.m_Position = new float3(w.m_CPos[3 * c], w.m_CPos[3 * c + 1], w.m_CPos[3 * c + 2]);
                mask.m_Options &= ~SubLaneGroupMask.Options.Parked;
                if (how == MaskAssignment.HOW_ENTITY)
                {
                    stats.m_V[S_S_ENTITY]++;
                }
                else
                {
                    stats.m_V[how == MaskAssignment.HOW_NEAR ? S_S_NEAR : S_S_RESCUED]++;
                    stats.Max(S_S_REBIND_MAX_CM, w.m_OutDist[i]);
                }
            }
            else // HOW_PARK / HOW_DUP
            {
                mask.m_SubLane = Entity.Null;
                mask.m_Options |= SubLaneGroupMask.Options.Parked;
                stats.m_V[S_S_PARKED]++;
                if (!wasParked)
                {
                    stats.m_V[S_S_NEW_PARKED]++;
                }
                if (how == MaskAssignment.HOW_DUP)
                {
                    stats.m_V[S_S_DUP]++;
                }
                stats.Max(S_S_NEAREST_MAX_CM, w.m_OutNear[i]);
            }
            if (ClampGhostBits(ref mask, keep))
            {
                stats.m_V[S_S_GHOST]++;
            }
            buffer[write++] = mask;
        }
        if (write < nm)
        {
            buffer.RemoveRange(write, nm - write);
        }
        block.Dispose();
    }

    // capacity = laneCount aus der Zaehlschleife in ValidateSubLaneMasks. Beide Schleifen laufen heute ueber dieselben ReadOnly-Buffer
    // und sind konsistent — der Guard schuetzt die Zeiger-Writes gegen JEDEN kuenftigen Zaehlfehler (im Burst-Build waere ein
    // Ueberlauf ein stiller Fremdspeicher-Write, DOKTRIN Abschnitt 6; Allokationsgroesse pruefen, nicht nur die Belegung).
    private static unsafe void FillSubLaneCandidate(ref InitializeTrafficLightsJob job, ref Work w, int index, int capacity, Entity lane, bool wide)
    {
        if (index < 0 || index >= capacity)
        {
            return;
        }
        float3 pos = NodeUtils.GetSubLanePosition(lane, job.m_CurveData);
        w.m_CKey[index] = EntityKey(lane);
        w.m_CEntity[index] = lane;
        w.m_CPos[3 * index] = pos.x;
        w.m_CPos[3 * index + 1] = pos.y;
        w.m_CPos[3 * index + 2] = pos.z;
        w.m_CWide[index] = (byte)(wide ? 1 : 0);
    }

    /// <summary>
    /// V459.2.6 (LSD-11): Anfangsmaske einer SubLane beim Umschalten ihrer Edge auf PerLaneSignal ("Unlink"). Formel-Quelle,
    /// Spiegel zur Maskenwahl in CustomPhaseProcessor.ProcessLanes: im PerLane-Zweig gilt je Lane GENAU eine Maske
    /// (groupMask.m_Car = m_PublicCar = subLane.m_Car; m_Track; Stop-/NonStop-Linie beide = subLane.m_Pedestrian), im Edge-Zweig
    /// unterscheidet ProcessLanes Car/PublicCar (Quell-Lane PublicOnly) und Stop-/NonStop-Linie (IsCrossingStopLine). Damit das
    /// Verhalten im Moment des Umschaltens UNVERAENDERT bleibt (statt aller Lanes dauerrot), uebernimmt die Lane die Maske,
    /// die ProcessLanes bisher fuer sie gewaehlt hat. Gesetzt wird nur, was die Lane hat (hasCar/hasTrack/hasPedestrian aus
    /// den SubLaneInfo-Zaehlern) — der Rest bleibt leer wie bei jedem frischen Eintrag.
    /// </summary>
    public static SubLaneGroupMask SeedSubLaneMask(Entity subLane, float3 position, in EdgeGroupMask edgeMask, bool hasCar, bool publicOnly, bool hasTrack, bool hasPedestrian, bool pedestrianStopLine)
    {
        SubLaneGroupMask seeded = new SubLaneGroupMask(subLane, position);
        if (hasCar)
        {
            seeded.m_Car = publicOnly ? edgeMask.m_PublicCar : edgeMask.m_Car;
        }
        if (hasTrack)
        {
            seeded.m_Track = edgeMask.m_Track;
        }
        if (hasPedestrian)
        {
            seeded.m_Pedestrian = pedestrianStopLine ? edgeMask.m_PedestrianStopLine : edgeMask.m_PedestrianNonStopLine;
        }
        return seeded;
    }

    public static int TryGet(DynamicBuffer<EdgeGroupMask> buffer, EdgeGroupMask searchKey, out EdgeGroupMask result)
    {
        return TryGet(buffer, searchKey.m_Edge, searchKey.m_Position, out result);
    }

    public static int TryGet(DynamicBuffer<SubLaneGroupMask> buffer, SubLaneGroupMask searchKey, out SubLaneGroupMask result)
    {
        return TryGet(buffer, searchKey.m_SubLane, searchKey.m_Position, out result);
    }

    // V459.2.4/.5: Treffer = (1) Entity-Gleichheit, sonst (2) der NAECHSTE nicht geparkte Eintrag im Positions-Fenster
    // (LooseMatch, MATCH_XZ). Entity.Null als Suchschluessel ("Edge/Lane unbekannt", z.B. Ketten-Glieder in ProcessLanes) ist
    // nie ein Treffer: bis V459.1 durfte die Positions-Stufe dann (0,0,0) gegen Eintraege am Kartenursprung/Middle-Edges
    // (LSD-8) vergleichen; und ein geparkter Eintrag traegt selbst Entity.Null und wuerde den Entity-Vergleich gewinnen.
    // Geparkte Eintraege sind unsichtbar (UI, ProcessLanes, Edit). "Naechster" statt "erster": mit der groesseren Box
    // (0.5 -> 1.0 m) entscheidet bei zwei Kandidaten im Fenster die Naehe — eindeutige Faelle bleiben unveraendert.
    public static int TryGet(DynamicBuffer<EdgeGroupMask> buffer, Entity entity, float3 position, out EdgeGroupMask result)
    {
        if (buffer.IsCreated && entity != Entity.Null)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                EdgeGroupMask phase = buffer[i];
                if (phase.m_Edge.Equals(entity))
                {
                    result = phase;
                    return i;
                }
            }
            int best = -1;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < buffer.Length; i++)
            {
                EdgeGroupMask phase = buffer[i];
                if (IsParked(in phase))
                {
                    continue;
                }
                float3 phasePosition = phase.m_Position;
                if (LooseMatch(phasePosition, position))
                {
                    float distSq = DistanceSqWeighted(phasePosition, position);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        best = i;
                    }
                }
            }
            if (best >= 0)
            {
                result = buffer[best];
                return best;
            }
        }
        result = new EdgeGroupMask(entity, position);
        return -1;
    }

    public static int TryGet(DynamicBuffer<SubLaneGroupMask> buffer, Entity entity, float3 position, out SubLaneGroupMask result)
    {
        if (buffer.IsCreated && entity != Entity.Null)
        {
            for (int i = 0; i < buffer.Length; i++)
            {
                SubLaneGroupMask phase = buffer[i];
                if (phase.m_SubLane.Equals(entity))
                {
                    result = phase;
                    return i;
                }
            }
            int best = -1;
            float bestDistSq = float.MaxValue;
            for (int i = 0; i < buffer.Length; i++)
            {
                SubLaneGroupMask phase = buffer[i];
                if (IsParked(in phase))
                {
                    continue;
                }
                float3 phasePosition = phase.m_Position;
                if (LooseMatch(phasePosition, position))
                {
                    float distSq = DistanceSqWeighted(phasePosition, position);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        best = i;
                    }
                }
            }
            if (best >= 0)
            {
                result = buffer[best];
                return best;
            }
        }
        result = new SubLaneGroupMask(entity, position);
        return -1;
    }

    // Gleiche Gewichtung wie die Matcher-Kosten (Hoehe mit 1/10): dx^2 + dz^2 + 0.01 dy^2.
    private static float DistanceSqWeighted(float3 a, float3 b)
    {
        float3 diff = a - b;
        return diff.x * diff.x + diff.z * diff.z + diff.y * diff.y * 0.01f;
    }

    public static void SwapBit(DynamicBuffer<EdgeGroupMask> buffer, int index1, int index2)
    {
        if (!buffer.IsCreated)
        {
            return;
        }
        for (int i = 0; i < buffer.Length; i++)
        {
            var phase = buffer[i];
            SwapBit(ref phase, index1, index2);
            buffer[i] = phase;
        }
    }

    public static void SwapBit(DynamicBuffer<SubLaneGroupMask> buffer, int index1, int index2)
    {
        if (!buffer.IsCreated)
        {
            return;
        }
        for (int i = 0; i < buffer.Length; i++)
        {
            var phase = buffer[i];
            SwapBit(ref phase, index1, index2);
            buffer[i] = phase;
        }
    }

    public static void SwapBit(ref EdgeGroupMask phase, int index1, int index2)
    {
        TurnSwapBit(ref phase.m_Car, index1, index2);
        TurnSwapBit(ref phase.m_PublicCar, index1, index2);
        TurnSwapBit(ref phase.m_Track, index1, index2);
        SignalSwapBit(ref phase.m_PedestrianStopLine, index1, index2);
        SignalSwapBit(ref phase.m_PedestrianNonStopLine, index1, index2);
        // V459.2.2 (LSD-7): m_Bicycle schiebt mit — heute ohne Leser (Radwege folgen dem Car-Signal), aber Paste (V457.0.2) kopiert
        // das Feld bereits; ohne diese Zeile haette jedes Phase-Delete/-Swap einen Bit-Versatz hinterlassen, sobald Bicycle-Signale
        // je aktiviert werden. SwapBit laeuft ueber den GANZEN Buffer, also auch ueber GEPARKTE Eintraege (gewollt: ihre Bits
        // muessen im Phasen-Layout der Node bleiben, sonst waeren sie bei der Wiederzuordnung falsch).
        SignalSwapBit(ref phase.m_Bicycle, index1, index2);
    }

    public static void SwapBit(ref SubLaneGroupMask phase, int index1, int index2)
    {
        TurnSwapBit(ref phase.m_Car, index1, index2);
        TurnSwapBit(ref phase.m_Track, index1, index2);
        SignalSwapBit(ref phase.m_Pedestrian, index1, index2);
    }

    public static void TurnSwapBit(ref GroupMask.Turn signal, int index1, int index2)
    {
        SignalSwapBit(ref signal.m_Left, index1, index2);
        SignalSwapBit(ref signal.m_Straight, index1, index2);
        SignalSwapBit(ref signal.m_Right, index1, index2);
        SignalSwapBit(ref signal.m_UTurn, index1, index2);
    }

    public static void SignalSwapBit(ref GroupMask.Signal signal, int index1, int index2)
    {
        signal.m_GoGroupMask = SwapBit(signal.m_GoGroupMask, index1, index2);
        signal.m_YieldGroupMask = SwapBit(signal.m_YieldGroupMask, index1, index2);
    }

    public static ushort SwapBit(ushort input, int index1, int index2)
    {
        if (index1 < index2)
        {
            (index2, index1) = (index1, index2);
        }
        ushort mask1 = (ushort)(1 << index1);
        ushort mask2 = (ushort)(1 << index2);
        ushort newValue1 = (ushort)((input & mask1) >> (index1 - index2));
        ushort newValue2 = (ushort)((input & mask2) << (index1 - index2));
        return (ushort)((input & (~(mask1 | mask2))) | newValue1 | newValue2);
    }

    public static ushort SetBit(ushort input, int index, int value)
    {
        return (ushort)((input & (~(1 << index))) | (value << index));
    }

    // V422.05: Toleranzen erhöht für robusteres Matching
    // XZ: 0.5 (fängt Move It/Anarchy Verschiebungen ab)
    // Y:  5.0 (Höhenunterschiede bei hügeligen Maps, Rampen, Anarchy)
    // V453.0 (E-3): Direktes Return statt if-true-return-false
    // V459.2.5 (LSD-5): XZ-Toleranz jetzt MATCH_XZ (1.0, vorher 0.5) = die Box, die ValidateBuffer schon immer hatte — eine
    // gemeinsame Quelle (s. Konstantenblock oben). Y bleibt MATCH_Y (5.0).
    public static bool LooseMatch(float3 a, float3 b)
    {
        float3 diff = math.abs(a - b);
        return diff.x < MATCH_XZ && diff.z < MATCH_XZ && diff.y < MATCH_Y;
    }
}
