using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Mathematics; // V445.6 (Opus N-7): math.clamp im Ped-Multiplier-Sanitize

namespace C2VM.TrafficToolEssentials.Components;

public struct CustomTrafficLights : IComponentData, IQueryTypeParameter, ISerializable
{
    public enum Patterns : uint
    {
        Vanilla = 0,

        SplitPhasing = 1,

        ProtectedCentreTurn = 2,

        SplitPhasingAdvancedObsolete = 3,

        ModDefault = 4,

        CustomPhase = 5,

        ExclusivePedestrian = 1 << 16,

        AlwaysGreenKerbsideTurn = 1 << 17,

        CentreTurnGiveWay = 1 << 18,
    }

    private int m_SchemaVersion;

    // Schema 1
    private const int DefaultSelectedPatternLength = 16;

    // Schema 2
    private Patterns m_Pattern;

    // Schema 3
    public float m_PedestrianPhaseDurationMultiplier { get; private set; }

    public int m_PedestrianPhaseGroupMask { get; private set; }

    // Schema 4
    public uint m_Timer;

    public byte m_ManualSignalGroup;
    
    /// <summary>
    /// Signal group to avoid transitioning TO. Used by Green Wave to prevent
    /// fast-cycling intersections from drifting into sync phase too early.
    /// Unlike m_ManualSignalGroup which FORCES a phase, this PREVENTS a phase.
    /// Not serialized - runtime only.
    /// </summary>
    public byte m_AvoidSignalGroup;
    
    // V426.87 (D-4): m_InitialSyncDone entfernt — totes Feld (0 Reads/Writes, nicht serialisiert,
    // das dokumentierte Two-Stage-Konzept existiert im Code nicht mehr). Kein Schema-Bump nötig.

    // Schema 5 - Green Wave Sync
    /// <summary>
    /// ID of the sync group this intersection belongs to. 0 = no group.
    /// </summary>
    public uint m_SyncGroupId { get; private set; }

    /// <summary>
    /// Whether this intersection uses synced cycle timing.
    /// </summary>
    public bool m_UseSyncedCycle { get; private set; }

    /// <summary>
    /// Offset in seconds from the group's base timer. Used to create green wave effect.
    /// </summary>
    public ushort m_CycleOffsetSeconds { get; private set; }

    // Schema 6 - Sync Phase Selection
    /// <summary>
    /// Index of the phase to synchronize (0 = first phase, 1 = second, etc.)
    /// This allows syncing specific phases for complex routes (e.g., turn lanes).
    /// </summary>
    public byte m_SyncPhaseIndex { get; private set; }

    // Schema 7 - Embedded Sync Group Definition
    // Each intersection stores the full group definition for robust savegame persistence
    /// <summary>
    /// Name of the sync group (embedded for savegame persistence)
    /// </summary>
    public Unity.Collections.FixedString64Bytes m_SyncGroupName { get; private set; }
    
    /// <summary>
    /// Base cycle duration for the sync group
    /// </summary>
    public ushort m_SyncGroupBaseCycle { get; private set; }
    
    /// <summary>
    /// Whether the sync group is always active
    /// </summary>
    public bool m_SyncGroupAlwaysActive { get; private set; }
    
    /// <summary>
    /// Time window settings for the sync group (start/end hours, 255=disabled)
    /// </summary>
    public byte m_SyncGroupTW1Start { get; private set; }
    public byte m_SyncGroupTW1End { get; private set; }
    public byte m_SyncGroupTW2Start { get; private set; }
    public byte m_SyncGroupTW2End { get; private set; }
    public byte m_SyncGroupTW3Start { get; private set; }
    public byte m_SyncGroupTW3End { get; private set; }

    // Schema 8 - Sequential Phase Mode
    /// <summary>
    /// Whether to use sequential phase ordering (1→2→3→4→1) instead of priority-based.
    /// When true, phases always progress in order regardless of traffic.
    /// Required for Green Wave synchronization to work correctly.
    /// </summary>
    public bool m_UseSequentialPhases { get; private set; }

    // Schema 10 - V442.69: Dynamic Phase Durations ("Selbstjustierende Phasenlängen")
    /// <summary>
    /// Dynamic phase adjustment mode. 0=Off, 1=Coarse (adjusts every 4 signal cycles),
    /// 2=Standard (every 3 cycles), 3=Precise (every cycle) — V442.85 cycle windows
    /// (formula source CustomStateMachine.DynPhaseCyclesPerWindow). When active, phase
    /// durations are proportioned from window-integrated traffic load per phase (V442.76).
    /// MUTUALLY EXCLUSIVE with Green Wave — cannot be active simultaneously.
    /// Only available with CustomPhase pattern (Patterns.CustomPhase = 5).
    /// </summary>
    public byte m_DynamicPhaseMode { get; private set; }

    /// <summary>
    /// V442.85: Phase starts (Beginning->Ongoing transitions) counted in the current
    /// measurement window. The window is CYCLE-based: a calculation runs once
    /// phaseCount x DynPhaseCyclesPerWindow starts were observed — so every phase had
    /// its green share in the window regardless of how long this intersection's real
    /// cycle is (the V442.77 tick-based windows could be SHORTER than one cycle:
    /// phases then had m_GreenTicks == 0 and the shares depended on the random window
    /// cut — Zessons-Befund Testrunde V442.84). Not serialized — window restarts after
    /// load together with the accumulators.
    /// </summary>
    public ushort m_DynPhaseWindowChanges;

    /// <summary>
    /// V442.85: Transient "window is stale" marker. Set by SetDynamicPhaseMode /
    /// ResetDynPhaseWindow (activation, deactivation, structural phase edit — a pure
    /// mode change keeps the running window since V443.4) and by
    /// Deserialize. The next CalculateDynamicPhaseDurations tick zeroes the
    /// accumulators + counters, clamps m_TargetDuration into the DynPhase band
    /// (V442.87 transitional clamp — stale vanilla-formula values can exceed 90s)
    /// and clears the flag — no calculation ever runs on a window that mixes old
    /// and new state. Not serialized.
    /// </summary>
    public bool m_DynPhaseWindowDirty;

    /// <summary>
    /// V442.89: Runtime diagnostic — true when the LAST DynPhase calculation found every
    /// phase clamped to its min/max band (Pass A left no free phase): the automation has
    /// no room to distribute and every duration sits on a limit. Feeds the "no room" hint
    /// in the frontend status card. Recomputed on every calculation; cleared on mode
    /// change / dirty restart. Not serialized — auto-default false after load, honest
    /// again after the first calculation.
    /// </summary>
    public bool m_DynPhaseAllClamped;

    /// <summary>
    /// V442.76: Actual number of TL ticks accumulated since the last DynPhase calculation
    /// (= real window size for the demand integrals in CustomPhaseData). Counted explicitly
    /// instead of derived from a window constant, so activation, save/load and mode
    /// changes cannot desync window size from accumulator content.
    /// Not serialized — restarts at 0 after load, matching the accumulators.
    /// </summary>
    public ushort m_DynPhaseTicksSinceCalc;

    // Schema 11 - V442.77
    /// <summary>
    /// V442.74: Number of completed DynPhase calculation rounds (0-255).
    /// V442.77: SERIALIZED (schema 11, Zessons-Befund [1]) — the learned m_TargetDuration
    /// values survive save/load, so the round counter must too: with round=0 after load,
    /// the first calculation took the round&lt;=1 JUMP path and REPLACED the learned values
    /// with the result of a single ~100s window. A persisted round also keeps the
    /// calibration indicator honest ("Aktiv" stays "Aktiv" instead of restarting the
    /// calibration rounds, V442.85: "Runde X/3").
    /// v10 saves read no value and default to 0 (one-time recalibration, acceptable).
    /// </summary>
    public byte m_DynPhaseRound;

    // Schema 12 - V442.96: Learned-state fingerprint
    /// <summary>
    /// V442.96: Phase count at the moment the learned targets were captured by
    /// DynPhaseRestorePhases (deactivation). 0 = no valid learned state. On
    /// re-activation, DynPhaseTryResumeLearned resumes the learned targets (and skips
    /// the calibration rounds) ONLY when this matches the current phase count;
    /// structural phase edits (add/remove/paste/reset) invalidate it via
    /// NotifyPhaseTopologyChanged. SERIALIZED — the resume promise survives save/load
    /// together with the CPD schema-4 learned targets. v11 saves default to 0
    /// (no resume, one-time recalibration — acceptable).
    /// </summary>
    public byte m_DynPhaseLearnedPhaseCount;

    /// <summary>
    /// V443.1 [2]: Backend chip log — the "Letzte Anpassung" history lived in frontend
    /// React state before and was structurally lossy (Zessons-Testrunde: the delta
    /// source item exists only in the Main panel state, so rounds finishing while the
    /// user sat in the phase editor were consumed empty; other panel states even reset
    /// the whole history). The simulation now records every calculation round here:
    /// one packed uint per chip — (round &lt;&lt; 16) | (phaseIdx &lt;&lt; 8) | (byte)(sbyte)deltaSeconds.
    /// phaseIdx 0xFF = "quiet round" marker (no rounded delta reached 1s — proves the
    /// round ran, important for the slow Grob/Standard modes). Up to 3 chips per round
    /// (largest |delta| first — appended in REVERSE priority order so the frontend's
    /// newest-first reversal restores it), FIFO-capped at the list capacity (15).
    /// NOT serialized (no schema bump): cleared on deactivation AND activation
    /// (SetDynamicPhaseMode), restart-learning and load — an empty history after
    /// load is honest, and every automation session provably starts blank.
    /// Copied by CopyDynPhaseRuntimeFrom (sim owns it; a stale UI cache write-back
    /// would wipe fresh rounds — V442.79 class).
    /// </summary>
    public Unity.Collections.FixedList64Bytes<uint> m_DynPhaseChipLog;

    /// <summary>
    /// V442.74: Transient flag — when DynPhase is deactivated (mode -> 0), signals that
    /// the phases need their deactivation pass. V442.90: that pass is
    /// CustomStateMachine.DynPhaseRestorePhases — restores the user's pre-takeover
    /// Min/Max/Multiplier from the snapshot AND resets m_TargetDuration to the
    /// (restored) minimum so the vanilla formula takes over cleanly. FALLBACK only:
    /// both mode->0 paths already restore synchronously and clear this flag — the UI
    /// setter (pause-safe) and, since V442.92, the hard-exclusivity healing in
    /// CalculateDynamicPhaseDurations (legacy GW+mode hybrid saves).
    /// </summary>
    public bool m_DynPhaseNeedsReset;

    // V448.0: Schema 13 payload (nach dem Laengen-Praefix), Feldlayout identisch zu Schema 12:
    // 4 (Pattern) + 4 (PedMultiplier) + 4 (PedGroupMask) + 4 (Timer) + 1 (ManualSignalGroup) + 4 (SyncGroupId)
    // + 1 (UseSyncedCycle) + 2 (CycleOffsetSeconds) + 1 (SyncPhaseIndex) + 2 (SyncGroupBaseCycle)
    // + 1 (SyncGroupAlwaysActive) + 6 (3 x TW Start/End) + 1 (UseSequentialPhases) + 1 (DynamicPhaseMode)
    // + 1 (DynPhaseRound) + 1 (DynPhaseLearnedPhaseCount) = 38 feste Bytes
    // + SyncGroupName als string (4 B Laengen-int + Zeichen-Bytes, Formel-Quelle StringUtils.SerializedStringByteLength).
    private const ushort SCHEMA13_FIXED_PAYLOAD = 38;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        m_SchemaVersion = 13; // V448.0: Schema-Bump — Laengen-Praefix (12 = V442.96 learned-state fingerprint)
        writer.Write(uint.MaxValue);
        writer.Write(m_SchemaVersion);
        // V448.0: Laengen-Praefix (PTH-V426.110-Muster) direkt hinter der Version. Der Name ist variabel lang, deshalb
        // dynamisch; der String wird EINMAL materialisiert und fuer Laenge UND Write (Schema-7-Block) benutzt.
        string syncGroupName = m_SyncGroupName.ToString();
        writer.Write((ushort)(SCHEMA13_FIXED_PAYLOAD + Utils.StringUtils.SerializedStringByteLength(syncGroupName)));
        writer.Write((uint)m_Pattern);
        writer.Write(m_PedestrianPhaseDurationMultiplier);
        writer.Write(m_PedestrianPhaseGroupMask);
        writer.Write(m_Timer);
        writer.Write(m_ManualSignalGroup);
        // Schema 5 - Green Wave
        writer.Write(m_SyncGroupId);
        writer.Write(m_UseSyncedCycle);
        writer.Write(m_CycleOffsetSeconds);
        // Schema 6 - Sync Phase Selection
        writer.Write(m_SyncPhaseIndex);
        // Schema 7 - Embedded Sync Group Definition
        writer.Write(syncGroupName); // V448.0: derselbe String wie im Praefix (einmal materialisiert)
        writer.Write(m_SyncGroupBaseCycle);
        writer.Write(m_SyncGroupAlwaysActive);
        writer.Write(m_SyncGroupTW1Start);
        writer.Write(m_SyncGroupTW1End);
        writer.Write(m_SyncGroupTW2Start);
        writer.Write(m_SyncGroupTW2End);
        writer.Write(m_SyncGroupTW3Start);
        writer.Write(m_SyncGroupTW3End);
        // Schema 8 - Sequential Phase Mode
        writer.Write(m_UseSequentialPhases);
        // Schema 9 existierte als reiner VERSIONS-Bump ohne eigene Felder (3.0.7/3.0.8-Format):
        // er markiert nur "V422.11-Stale-Migration bereits gelaufen" (s. <=8-Gate in Deserialize).
        // Byte-Layout 9 == 8 — deshalb gibt es hier keinen Schema-9-Write und unten kein >=9-Gate.
        // (V442.95-Doku: an dieser Lücke ist ein Audit gestolpert; sie ist beabsichtigt.)
        // Schema 10 - V442.69: Dynamic Phase Durations
        writer.Write(m_DynamicPhaseMode);
        // Schema 11 - V442.77: learned-state round counter (see field comment)
        writer.Write(m_DynPhaseRound);
        // Schema 12 - V442.96: learned-state fingerprint (see field comment)
        writer.Write(m_DynPhaseLearnedPhaseCount);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        // V445.7: EINE Default-Quelle (Initialisation, unten) statt dreier handgepflegter Kopien (hier + beide
        // Konstruktoren) — Muster CustomPhaseData/ExtraLaneSignal. Jedes gated Read unten ueberschreibt seinen
        // Default; Felder, die ein aelteres Schema nicht traegt, behalten ihn. Bisher setzte dieser Block nur einen
        // Teil der Felder und verliess sich fuer den Rest (m_Timer bei Schema < 4, m_AvoidSignalGroup, m_DynPhase-
        // NeedsReset/-AllClamped) auf den Zero-Init des frischen Chunks — jetzt explizit, Ergebnis identisch.
        // Das serialisierte FORMAT (Reihenfolge/Typen/Gates) ist unveraendert: kein Schema-Bump.
        // (Gilt fuer V445.7 — der Laengen-Praefix unten ist ein eigener Schema-Bump 12 -> 13, V448.0.)
        Initialisation();

        reader.Read(out uint uint1);
        if (uint1 == uint.MaxValue)
        {
            reader.Read(out m_SchemaVersion);
        }
        else
        {
            m_SchemaVersion = 1;
        }
        // V448.0: Schema 13+ traegt direkt hinter der Version einen Laengen-Praefix (ushort). Unbekanntes kuenftiges
        // Schema: Payload byte-genau drainen und die Kreuzung auf Initialisation()-Defaults (Vanilla) lassen — der Load
        // gelingt, statt mit ComponentSerializerException zu scheitern (V447.0 O-K16, Downgrade-Fall). Schema <= 12
        // hat KEINEN Praefix und laeuft unveraendert durch die gated Reads (Bestands-Saves bit-identisch gelesen).
        if (m_SchemaVersion >= 13)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != 13)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                ResetRuntimeStateAfterLoad();
                return;
            }
        }
        if (m_SchemaVersion == 1)
        {
            for (int i = 1; i < DefaultSelectedPatternLength; i++)
            {
                reader.Read(out uint pattern);
            }
            m_Pattern = Patterns.Vanilla;
        }
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out uint pattern);
            m_Pattern = (Patterns)pattern;
        }
        if (m_SchemaVersion >= 3)
        {
            reader.Read(out float pedestrianPhaseDurationMultiplier);
            reader.Read(out int pedestrianPhaseGroupMask);
            // V445.6 (Opus N-7): NaN/Inf/negativ aus korrupten oder fremden (TLE-Fork-)Saves heilen — im
            // Vanilla-Pfad (PatchedTrafficLightSystem, Ongoing-Zweig) gilt greenDuration *= Multiplier, und
            // "++m_Timer >= NaN" ist NIE wahr => die Fussgaengerphase endet nie (Dauergruen, Fahrzeuge warten
            // ewig); +Inf ebenso. Formel-Quelle: SanitizePedestrianPhaseDurationMultiplier (auch Setter und
            // PTLIS-Self-Healing). Kein Schema-Bump: reine Werte-Normalisierung beim Lesen (Muster
            // CustomPhaseData V442.80).
            m_PedestrianPhaseDurationMultiplier = SanitizePedestrianPhaseDurationMultiplier(pedestrianPhaseDurationMultiplier);
            m_PedestrianPhaseGroupMask = pedestrianPhaseGroupMask;
        }
        if (m_SchemaVersion >= 4)
        {
            reader.Read(out m_Timer);
            reader.Read(out m_ManualSignalGroup);
        }
        if (m_SchemaVersion >= 5)
        {
            reader.Read(out uint syncGroupId);
            reader.Read(out bool useSyncedCycle);
            reader.Read(out ushort cycleOffsetSeconds);
            m_SyncGroupId = syncGroupId;
            m_UseSyncedCycle = useSyncedCycle;
            m_CycleOffsetSeconds = cycleOffsetSeconds;
        }
        if (m_SchemaVersion >= 6)
        {
            reader.Read(out byte syncPhaseIndex);
            // V443.13 HOTFIX: non-zero SyncPhaseIndex heilen — die V426.83 Swap/Delete-Remaps
            // konnten den Wert auf !=0 setzen, was einen GW-Deadlock verursacht (Kreuzung
            // wartet in der falschen Phase). Sync-Phase ist IMMER P1 (Index 0).
            // Kein Schema-Bump noetig: der Wert wird beim naechsten Save als 0 geschrieben.
            m_SyncPhaseIndex = 0;
        }
        if (m_SchemaVersion >= 7)
        {
            reader.Read(out string groupName);
            // V442.48 (SER-1): UTF-8-Truncation-Guard analog zu SyncGroup.Deserialize (V426.108 DZS-1).
            // Ohne dies wirft FixedString64Bytes bei >61 UTF-8-Bytes eine ArgumentException
            // → Entity-Daten gehen beim Laden verloren.
            // V447.0: Formel-Quelle StringUtils.TruncateToFixedString64 (vorher die V443.43-Schleife inline).
            m_SyncGroupName = new Unity.Collections.FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(groupName));
            reader.Read(out ushort baseCycle);
            m_SyncGroupBaseCycle = baseCycle;
            reader.Read(out bool alwaysActive);
            m_SyncGroupAlwaysActive = alwaysActive;
            reader.Read(out byte tw1Start);
            reader.Read(out byte tw1End);
            reader.Read(out byte tw2Start);
            reader.Read(out byte tw2End);
            reader.Read(out byte tw3Start);
            reader.Read(out byte tw3End);
            m_SyncGroupTW1Start = tw1Start;
            m_SyncGroupTW1End = tw1End;
            m_SyncGroupTW2Start = tw2Start;
            m_SyncGroupTW2End = tw2End;
            m_SyncGroupTW3Start = tw3Start;
            m_SyncGroupTW3End = tw3End;
        }
        if (m_SchemaVersion >= 8)
        {
            reader.Read(out bool useSequentialPhases);
            m_UseSequentialPhases = useSequentialPhases;
        }
        // V442.69: Dynamic Phase Durations
        if (m_SchemaVersion >= 10)
        {
            reader.Read(out byte dynamicPhaseMode);
            // V446.0 (Audit K7): Wertebereich 0..3 (0 = aus, 1-3 = Grob/Standard/Praezise; der UI-Setter
            // CallSetDynamicPhaseMode klemmt auf 0..3). Ein Byte > 3 kommt nur aus Korruption oder Fremdschreibern
            // und lief bisher STILL als Standard-Tempo (alle mode-Switches in CustomStateMachine fallen auf die
            // Standard-Arme 0.45 / 3 Zyklen / 2 Kalibrierrunden), waehrend das Panel den unbekannten Wert zeigte.
            // Normalisierung auf 2 (Standard) = verhaltensidentisch zum bisherigen Laufzeitpfad, nur ehrlich
            // angezeigt. NICHT auf 0: das liesse die neutralisierten Phasen (8/90/1.0 + Snapshot-Bit) ohne
            // Restore zurueck (m_DynPhaseNeedsReset ist nach Load false). Kein Schema-Bump (reine Werte-
            // Normalisierung beim Lesen, Muster V445.6 Ped-Multiplier).
            if (dynamicPhaseMode > 3) dynamicPhaseMode = 2;
            m_DynamicPhaseMode = dynamicPhaseMode;
        }
        // V442.77: learned-state round counter (schema 11) — keeps the calibration state
        // across save/load; v10 saves fall back to 0 (one-time recalibration).
        if (m_SchemaVersion >= 11)
        {
            reader.Read(out byte dynPhaseRound);
            m_DynPhaseRound = dynPhaseRound;
        }
        // V442.96: learned-state fingerprint (schema 12) — v11 saves fall back to 0
        // (no resume; the CPD learned targets are then simply never consumed).
        if (m_SchemaVersion >= 12)
        {
            reader.Read(out byte learnedPhaseCount);
            m_DynPhaseLearnedPhaseCount = learnedPhaseCount;
        }
        // V422.11: Einmalige Migration für Schema ≤ 8 Spielstände — NUR echte Stale-States
        // Vor V422.01 hat RemoveIntersectionFromGroup m_UseSequentialPhases UND embedded
        // Group-Daten (Name, BaseCycle, etc.) nicht gecleart. Deshalb haben Stale-Kreuzungen
        // noch einen Gruppennamen (m_SyncGroupName.Length > 0), obwohl m_SyncGroupId == 0.
        // Manuell gewähltes Sequential hat IMMER leeren Gruppennamen → wird NICHT angetastet.
        if (m_SchemaVersion <= 8 && m_UseSequentialPhases && m_SyncGroupId == 0 && m_SyncGroupName.Length > 0)
        {
            m_UseSequentialPhases = false;
            // Embedded Group-Daten ebenfalls clearen (waren auch stale) — V445.7: Formel-Quelle ClearSyncGroupDefinition
            ClearSyncGroupDefinition();
        }
        if (GetPatternOnly() == Patterns.SplitPhasingAdvancedObsolete)
        {
            SetPatternOnly(Patterns.SplitPhasing);
        }
        ResetRuntimeStateAfterLoad();
    }

    /// <summary>
    /// V448.0: Post-Load-Schluss von Deserialize (vorher inline am Methodenende) — Laufzeitfelder nullen, DynPhase-
    /// Fenster dirty markieren, Schema normalisieren. Eigene Methode, damit der Praefix-Drain-Pfad (unbekanntes
    /// kuenftiges Schema) denselben Endzustand erreicht wie der Normalpfad ("Mechanismus schlaegt Warnung").
    /// </summary>
    private void ResetRuntimeStateAfterLoad()
    {
        m_ManualSignalGroup = 0;
        // V442.85: Runtime window state — not serialized; mark the window dirty so the
        // first CalculateDynamicPhaseDurations tick after load zeroes the accumulators
        // and starts a clean cycle-based window.
        m_DynPhaseWindowChanges = 0;
        m_DynPhaseWindowDirty = true;
        m_DynPhaseTicksSinceCalc = 0; // V442.76: window counter restarts with the accumulators
        m_DynPhaseChipLog = default;  // V443.1 [2]: chip history is runtime-only — empty after load

        m_SchemaVersion = 13; // V448.0: Konsistent mit Serialize
    }

    /// <summary>
    /// V445.7: EINZIGE Default-Quelle fuer ALLE Felder — gerufen von beiden Konstruktoren und von Deserialize (dort
    /// ueberschreiben die gated Reads anschliessend ihre Felder). Muster CustomPhaseData.Initialisation /
    /// ExtraLaneSignal.Initialisation; vorher standen dieselben Defaults in drei handgepflegten Kopien. Explizite
    /// Zuweisungen statt "this = default", damit der Code bit-identisch zum bisherigen Konstruktor bleibt — der
    /// parameterlose Ctor laeuft in den Burst-Jobs von PatchedTrafficLightSystem (new CustomTrafficLights()) und
    /// PatchedTrafficLightInitializationSystem (new CustomTrafficLights(ModDefault)). Neue Felder: HIER eintragen.
    /// </summary>
    private void Initialisation()
    {
        m_SchemaVersion = 13; // V448.0: Schema-Bump — Laengen-Praefix (12 = V442.96 learned-state fingerprint)
        m_Pattern = Patterns.Vanilla;
        m_PedestrianPhaseDurationMultiplier = 1;
        m_PedestrianPhaseGroupMask = 0;
        m_Timer = 0;
        m_ManualSignalGroup = 0;
        m_AvoidSignalGroup = 0; // runtime-only (nicht serialisiert)
        // Schema 5 defaults
        m_SyncGroupId = 0;
        m_UseSyncedCycle = false;
        m_CycleOffsetSeconds = 0;
        // Schema 6 defaults
        m_SyncPhaseIndex = 0;
        // Schema 7 defaults (Formel-Quelle ClearSyncGroupDefinition)
        ClearSyncGroupDefinition();
        // Schema 8 defaults
        m_UseSequentialPhases = false;
        // Schema 10 defaults — V442.69
        m_DynamicPhaseMode = 0;
        m_DynPhaseWindowChanges = 0; // V442.85
        m_DynPhaseWindowDirty = false;
        m_DynPhaseAllClamped = false; // V442.89, runtime-only
        m_DynPhaseTicksSinceCalc = 0; // V442.76
        // Schema 11 defaults — V442.77
        m_DynPhaseRound = 0;
        // Schema 12 defaults — V442.96
        m_DynPhaseLearnedPhaseCount = 0;
        m_DynPhaseChipLog = default; // V443.1 [2], runtime-only
        m_DynPhaseNeedsReset = false; // V442.74, runtime-only
    }

    /// <summary>
    /// V445.7: Formel-Quelle fuer die eingebetteten Gruppen-Defaults (Schema 7: Name leer, BaseCycle 60, AlwaysActive,
    /// Zeitfenster 255 = aus). Konsumenten: Initialisation, die V422.11-Stale-Migration in Deserialize und
    /// ClearSyncMembership (V449.0 — darueber SyncGroupSystem RemoveIntersectionFromGroup / ClearIntersectionReferencesToGroup
    /// und der Load-Heal) sowie seit V451.1 der Austritts-Zweig von UISystem.UIBindings.CallUpdateSyncSettings
    /// (dort stand bis dahin ein vierter Inline-Spiegel) — vorher vier Kopien derselben
    /// neun Zuweisungen. Ein leerer Name per default ist semantisch identisch zu SetSyncGroupName("") (Laenge 0;
    /// Serialize schreibt ToString() = "", Equals vergleicht nur bis zur Laenge).
    /// </summary>
    public void ClearSyncGroupDefinition()
    {
        m_SyncGroupName = default;
        m_SyncGroupBaseCycle = 60;
        m_SyncGroupAlwaysActive = true;
        m_SyncGroupTW1Start = 255;
        m_SyncGroupTW1End = 255;
        m_SyncGroupTW2Start = 255;
        m_SyncGroupTW2End = 255;
        m_SyncGroupTW3Start = 255;
        m_SyncGroupTW3End = 255;
    }

    public CustomTrafficLights()
    {
        Initialisation(); // V445.7: eine Default-Quelle
    }

    public CustomTrafficLights(Patterns pattern)
    {
        Initialisation(); // V445.7: eine Default-Quelle
        m_Pattern = pattern;
    }

    public Patterns GetPattern()
    {
        return m_Pattern;
    }

    public Patterns GetPatternOnly()
    {
        return (Patterns)((uint)GetPattern() & 0xFFFF);
    }

    public void SetPattern(uint pattern)
    {
        SetPattern((Patterns)pattern);
    }

    public void SetPattern(Patterns pattern)
    {
        m_Pattern = pattern;
    }

    public void SetPatternOnly(Patterns pattern)
    {
        m_Pattern = (Patterns)(((uint)m_Pattern & 0xFFFF0000) | ((uint)pattern & 0xFFFF));
    }

    /// <summary>
    /// V445.6 (Opus N-7): FORMEL-QUELLE fuer den Wertebereich des Ped-Multipliers — gerufen von Deserialize,
    /// SetPedestrianPhaseDurationMultiplier und PatchedTrafficLightInitializationSystem.HealCustomTrafficLightsAfterLoad.
    /// NaN / Inf / &lt;= 0 =&gt; 1 (Default). Grund: im Vanilla-Pfad (PatchedTrafficLightSystem, Ongoing) gilt
    /// greenDuration *= Multiplier, und "++m_Timer &gt;= NaN" bzw. "&gt;= +Inf" ist NIE wahr = die Fussgaengerphase
    /// endet nie (Dauergruen, Fahrzeuge warten ewig). Sonst Clamp auf [0.1, 10]: Obergrenze = Maximum des
    /// UI-Sliders (UISystem.UIBindings GetMainPanel: min 0.5 / max 10 / step 0.5, kein Textfeld) — alles
    /// darueber ist Korruption oder Fremdschreiber und naehert sich dem Dauergruen; die Untergrenze liegt BEWUSST
    /// unter dem Slider-Minimum, damit kein je legitim gesetzter Wert veraendert wird (Werte in (0, 0.5) sind
    /// harmlos: die Phase endet nach 1 Tick). Main-Thread-Aufrufer, aber Burst-vertraeglich (keine managed Refs).
    /// </summary>
    public static float SanitizePedestrianPhaseDurationMultiplier(float value)
    {
        if (float.IsNaN(value) || float.IsInfinity(value) || value <= 0f)
        {
            return 1f;
        }
        return math.clamp(value, 0.1f, 10f);
    }

    public void SetPedestrianPhaseDurationMultiplier(float durationMultiplier)
    {
        // V445.6 (Opus N-7): Sanitize — der UI-Binding-Setter (CallMainPanelUpdateValue) reichte den
        // JSON-Wert bisher ungeprueft durch; Formel-Quelle SanitizePedestrianPhaseDurationMultiplier.
        m_PedestrianPhaseDurationMultiplier = SanitizePedestrianPhaseDurationMultiplier(durationMultiplier);
    }

    public void SetPedestrianPhaseGroupMask(int groupMask)
    {
        m_PedestrianPhaseGroupMask = groupMask;
    }

    // Schema 5 Setters - Green Wave
    public void SetSyncGroupId(uint groupId)
    {
        m_SyncGroupId = groupId;
    }

    public void SetUseSyncedCycle(bool useSynced)
    {
        m_UseSyncedCycle = useSynced;
    }

    public void SetCycleOffsetSeconds(ushort offsetSeconds)
    {
        m_CycleOffsetSeconds = offsetSeconds;
    }

    // Schema 6 Setter - Sync Phase Selection
    public void SetSyncPhaseIndex(byte phaseIndex)
    {
        m_SyncPhaseIndex = phaseIndex;
    }

    // Schema 7 Setters - Embedded Sync Group Definition
    public void SetSyncGroupName(string name)
    {
        // V442.48 (SER-1): UTF-8-Truncation-Guard (defensiv — SyncGroup.cs schuetzt schon,
        // aber SetSyncGroupName kann auch von Deserialize/Migration-Pfaden kommen)
        // V447.0: Formel-Quelle StringUtils.TruncateToFixedString64 (vorher die V443.43-Schleife inline).
        m_SyncGroupName = new Unity.Collections.FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(name));
    }

    public void SetSyncGroupBaseCycle(ushort baseCycle)
    {
        m_SyncGroupBaseCycle = baseCycle;
    }

    public void SetSyncGroupAlwaysActive(bool alwaysActive)
    {
        m_SyncGroupAlwaysActive = alwaysActive;
    }

    public void SetSyncGroupTimeWindows(byte tw1Start, byte tw1End, byte tw2Start, byte tw2End, byte tw3Start, byte tw3End)
    {
        m_SyncGroupTW1Start = tw1Start;
        m_SyncGroupTW1End = tw1End;
        m_SyncGroupTW2Start = tw2Start;
        m_SyncGroupTW2End = tw2End;
        m_SyncGroupTW3Start = tw3Start;
        m_SyncGroupTW3End = tw3End;
    }

    /// <summary>
    /// Copies all sync group definition fields from another intersection.
    /// Used to propagate group settings when adding intersections to a group.
    /// </summary>
    public void CopySyncGroupDefinitionFrom(CustomTrafficLights source)
    {
        m_SyncGroupName = source.m_SyncGroupName;
        m_SyncGroupBaseCycle = source.m_SyncGroupBaseCycle;
        m_SyncGroupAlwaysActive = source.m_SyncGroupAlwaysActive;
        m_SyncGroupTW1Start = source.m_SyncGroupTW1Start;
        m_SyncGroupTW1End = source.m_SyncGroupTW1End;
        m_SyncGroupTW2Start = source.m_SyncGroupTW2Start;
        m_SyncGroupTW2End = source.m_SyncGroupTW2End;
        m_SyncGroupTW3Start = source.m_SyncGroupTW3Start;
        m_SyncGroupTW3End = source.m_SyncGroupTW3End;
    }

    // Runtime Setter - Used by SyncGroupSystem for green wave
    public void SetManualSignalGroup(byte signalGroup)
    {
        m_ManualSignalGroup = signalGroup;
    }

    // Schema 8 Setter - Sequential Phase Mode
    public void SetUseSequentialPhases(bool useSequential)
    {
        m_UseSequentialPhases = useSequential;
    }

    /// <summary>
    /// V446.0 (Audit K1): FORMEL-QUELLE "Kreuzung ist aktives Gruene-Welle-Mitglied" — BEIDE Bedingungen
    /// (m_UseSyncedCycle UND m_SyncGroupId > 0, V421.01). Vorher stand das Begriffspaar an 13 Stellen
    /// ausgeschrieben (8x CustomStateMachine, 5x UISystem.UIBindings, teils in vertauschter Reihenfolge);
    /// V443.51 dokumentiert, wie eine ABWEICHENDE Variante ("avoid > 0 && GW") daneben jahrelang lebte.
    /// readonly: Burst-vertraeglich, keine Defensiv-Kopie bei "in"-Parametern.
    /// V447.0 (O-1): die Restspiegel in SyncGroupSystem (BuildGroupMembersIndex, CleanupOrphanedDictionaryEntries,
    /// ApplySyncToIntersections, PreComputeGroupStates) und FlowRiversSystem.RiverIterator (TryGetSyncGroupThroughChain,
    /// ProcessNode) sind umgestellt — alle auf lokalen by-value-Kopien aus Lookup/TryGetComponent, bit-identisch
    /// ("!= 0" == "> 0" fuer uint). BEWUSST NICHT umgestellt, weil ANDERE Bedingungen: SyncGroupSystem
    /// ApplySyncToIntersections "UseSynced && Id == 0" (Stale-Mitglied ohne Gruppe, Diagnosezaehler) und
    /// UpdateGroupBaseCycle "Id != groupId || !UseSynced" (Vergleich gegen eine KONKRETE Gruppen-Id; mit dieser
    /// Methode nur fuer groupId > 0 bit-identisch). Projektweiter Umkehr-Grep auf m_UseSyncedCycle: nur noch
    /// Setter/Getter-Spiegel (UISystem Fresh-Read, JSON-Felder, IntersectionInfo) und die zwei genannten Stellen.
    /// </summary>
    public readonly bool IsGreenWaveMember()
    {
        return m_UseSyncedCycle && m_SyncGroupId > 0;
    }

    /// <summary>
    /// V449.0: FORMEL-QUELLE "vollstaendiger Austritt aus der Gruene-Welle-Gruppe". Die acht Zuweisungen standen
    /// vorher zweimal inline in SyncGroupSystem (RemoveIntersectionFromGroup, ClearIntersectionReferencesToGroup);
    /// der Load-Heal (PatchedTrafficLightInitializationSystem.HealCustomTrafficLightsAfterLoad, Punkt 6) ist der
    /// dritte Konsument und darf nicht driften (V445.7-Lehre: handgepflegte Kopien laufen auseinander).
    /// Reihenfolge und Werte bit-identisch zu den beiden alten Inline-Bloecken. Begruendungen der Zuweisungen
    /// (woertlich von den alten Stellen uebernommen):
    ///   - V422.01: Vollstaendiger Cleanup — auch Sequential Mode und SyncPhaseIndex zuruecksetzen. Ohne dies
    ///     bleibt m_UseSequentialPhases=true haengen => Multiplikatoren wirkungslos.
    ///   - V445.7: Embedded Group-Daten ueber ClearSyncGroupDefinition (verhindert Phantom-Rekonstruktion der
    ///     Gruppe beim naechsten Game-Load, s. SyncGroupSystem.MergeGroupsFromIntersections).
    ///   - V426.84 (Audit B-5): avoid/manual an der Quelle mitraeumen. Sonst bleibt m_AvoidSignalGroup nach dem
    ///     Loeschen der LETZTEN Gruppe permanent stehen, weil ApplySyncToIntersections bei groups.Length==0 vor
    ///     dem V118-Cleanup returnt => P1 dauerhaft blockiert, Lanes rot bis Save/Load (avoid nicht serialisiert).
    ///     Gilt genauso fuer eine einzeln entfernte Kreuzung, falls sie das letzte Gruppenmitglied war.
    /// NICHT angefasst: Pattern, Phasen, Masken, Timer, DynPhase — der Austritt ist eine reine GW-Angelegenheit.
    /// </summary>
    public void ClearSyncMembership()
    {
        SetSyncGroupId(0);
        SetUseSyncedCycle(false);
        SetCycleOffsetSeconds(0);
        SetSyncPhaseIndex(0);
        SetUseSequentialPhases(false);
        ClearSyncGroupDefinition();
        m_AvoidSignalGroup = 0;
        SetManualSignalGroup(0);
    }

    // V442.74: Dynamic Phase Durations — mode setter with clean transitions.
    // V442.85: The measurement window is cycle-based now — activation/deactivation mark
    // it dirty so the next CalculateDynamicPhaseDurations tick zeroes accumulators +
    // counters and starts a clean window (no calculation on stale/mixed accumulators).
    // On deactivation (mode -> 0): sets reset flag so CalculateDynamicPhaseDurations
    // will reset all m_TargetDuration values on the next tick (Jens-Befund 3F fix).
    // On activation (0 -> mode>0): resets round counter so frontend shows fresh progress.
    // V443.4 (Zessons-Testrunde "Modi umschalten wirkt tot"): a PURE mode change
    // (oldMode>0 && mode>0) KEEPS the running window — the mode only changes reaction
    // tempo (window length + EMA alpha), the accumulators were collected under the
    // identical weight regime (weights hang on phase options, not on the mode), so
    // throwing them away was pure loss. Switching to a shorter window can make the
    // next tick's windowFull check fire immediately with the running (normalized)
    // partial window — desired reactivity; MIN_WINDOW still guards mini windows.
    // This also subsumes the V442.99 same-mode frontend guard structurally.
    public void SetDynamicPhaseMode(byte mode)
    {
        byte oldMode = m_DynamicPhaseMode;
        m_DynamicPhaseMode = mode;
        if (oldMode == 0 || mode == 0)
        {
            m_DynPhaseWindowChanges = 0; // V442.85
            m_DynPhaseWindowDirty = true;
            m_DynPhaseTicksSinceCalc = 0;
            m_DynPhaseAllClamped = false; // V442.89: unknown until the first calculation
        }

        if (oldMode > 0 && mode == 0)
        {
            // Deactivation: signal that phase durations need a clean reset
            m_DynPhaseNeedsReset = true;
            // V443.1 [2]: chip history ends with the automation session (a re-activation
            // starts a fresh log). Plain mode changes (1->2) keep the history — the
            // rounds remain comparable, only the reaction tempo changes.
            m_DynPhaseChipLog.Clear();
        }
        if (oldMode == 0 && mode > 0)
        {
            // Fresh activation: restart progress indicator
            m_DynPhaseRound = 0;
            // V442.90: a stale NeedsReset from a quick off->on toggle must not fire
            // a restore later while the mode is active again.
            m_DynPhaseNeedsReset = false;
            // V443.1 [2] belt-and-suspenders: every activation starts with a provably
            // empty chip history. The deactivation clear above already guarantees this
            // on all current paths (verified: the UI cache is always freshly read or
            // new()) — this guards any future route that hands in a stale CTL copy.
            m_DynPhaseChipLog.Clear();
        }
    }

    /// <summary>
    /// V442.79 (B1-1/B-4-Muster): Copy ALL DynPhase runtime fields from the live entity
    /// value — side-effect free (SetDynamicPhaseMode would reset the window/round).
    /// Used by UISystem.UpdateEntity's fresh-read block: the simulation owns
    /// window counters/round (writes every tick), and the setter path
    /// (CallSetDynamicPhaseMode) writes entity-direct + refreshes the cache, never
    /// relying on UpdateEntity. Without this, every panel edit rewound the measurement
    /// window to selection time while the accumulators (in the phase buffer) kept
    /// running — window desync, distorted averages.
    /// </summary>
    public void CopyDynPhaseRuntimeFrom(in CustomTrafficLights live)
    {
        m_DynamicPhaseMode = live.m_DynamicPhaseMode;
        m_DynPhaseWindowChanges = live.m_DynPhaseWindowChanges; // V442.85
        m_DynPhaseWindowDirty = live.m_DynPhaseWindowDirty;
        m_DynPhaseTicksSinceCalc = live.m_DynPhaseTicksSinceCalc;
        m_DynPhaseRound = live.m_DynPhaseRound;
        // V442.96: Fingerprint gehoert zur selben Fresh-Read-Klasse — die Sim kann ihn
        // via GW-Healing-Restore stempeln; ein stale Cache-Wert wuerde ihn beim
        // naechsten Panel-Edit (UpdateEntity-SetComponentData) zurueckueberschreiben.
        m_DynPhaseLearnedPhaseCount = live.m_DynPhaseLearnedPhaseCount;
        m_DynPhaseNeedsReset = live.m_DynPhaseNeedsReset;
        m_DynPhaseAllClamped = live.m_DynPhaseAllClamped; // V442.89
        m_DynPhaseChipLog = live.m_DynPhaseChipLog; // V443.1 [2]: sim-owned chip history
    }

    /// <summary>
    /// V442.79: Restart the DynPhase measurement window after a STRUCTURAL phase edit
    /// (add/remove/paste/bulk-delete). The demand accumulators travel with their buffer
    /// elements (stay correctly assigned), but the running window would mix old and new
    /// intersection topology for one calculation round. V442.85: marks the window dirty
    /// — the next CalculateDynamicPhaseDurations tick zeroes the accumulators and
    /// starts a fresh cycle-based window (round stays: learned state is kept).
    /// No-op semantics when DynPhase is off (guard paths check the mode first).
    /// </summary>
    public void ResetDynPhaseWindow()
    {
        m_DynPhaseWindowChanges = 0; // V442.85
        m_DynPhaseWindowDirty = true;
        m_DynPhaseTicksSinceCalc = 0;
        m_DynPhaseAllClamped = false; // V442.89: unknown until the next calculation
    }
}
