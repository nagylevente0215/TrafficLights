using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

public struct CustomPhaseData : IBufferElementData, ISerializable
{
    public enum Options : uint
    {
        PrioritiseTrack = 1 << 0,

        PrioritisePublicCar = 1 << 1,

        PrioritisePedestrian = 1 << 2,

        LinkedWithNextPhase = 1 << 3,

        EndPhasePrematurely = 1 << 4,

        PrioritiseBicycle = 1 << 5,

        // V442.90 AUTOMATIC TAKEOVER (Zessons-Entscheid "entweder Slider ODER
        // Automatik"): set while the self-adjusting mode holds a snapshot of the
        // user's Min/Max/Multiplier in m_Saved* (values themselves are neutralized
        // to the automation band). Cleared on restore (deactivation). Lives inside
        // the already-serialized Options uint — old saves read bit 0 = no snapshot,
        // no migration needed for the flag itself.
        HasDynPhaseSnapshot = 1 << 6,

        // V443.15 PHASEN-LOCK (Zessons-User-Wunsch): excludes this phase from the
        // self-adjusting distribution. A locked phase keeps the user's Min/Max/Target
        // and is skipped by Takeover, Budget calculation, and the 2-pass distribution.
        // Its sliders are active while the mode runs (the lock IS the exception to the
        // slider-lock). Lives in the already-serialized Options uint — old saves read
        // bit 0 = unlocked, no migration needed (HasDynPhaseSnapshot precedent).
        ExcludeFromDynPhase = 1 << 7,
    }

    private ushort m_SchemaVersion;

    // Statistics
    public ushort m_TurnsSinceLastRun;

    public ushort m_LowFlowTimer;

    public ushort m_LowPriorityTimer;

    public float3 m_CarFlow;

    public ushort m_CarLaneOccupied;

    public ushort m_PublicCarLaneOccupied;

    public ushort m_TrackLaneOccupied;

    public ushort m_PedestrianLaneOccupied;

    public ushort m_BicycleLaneOccupied;

    public float m_WeightedWaiting;

    public float m_TargetDuration;

    public int m_Priority;

    // =====================================================================
    // V442.76: DynPhase demand accumulators — NOT serialized (runtime-only).
    // The V442.74/75 calculation sampled a single tick every 100-600 ticks; at that
    // moment only the currently-green phase has CarFlow > 0 (CalculateFlow shifts
    // x->y->z every tick and only accumulates for the active group) and
    // m_CarLaneOccupied was missing from the load formula entirely — vehicle phases
    // were structurally invisible (Zessons-Befund: only ped-heavy phases moved).
    // These fields integrate demand CONTINUOUSLY over the whole calculation window.
    // Not serialized: after load they restart at 0 (Initialisation), which is correct
    // for accumulators — the MIN_WINDOW guard in CalculateDynamicPhaseDurations
    // prevents a calculation on empty accumulators.
    // =====================================================================

    /// <summary>V442.76: Sum of weighted waiting-lane occupancy (incl. car lanes!) per TL tick.</summary>
    public float m_DemandAccum;

    /// <summary>V442.76: Sum of m_PedestrianLaneOccupied per TL tick (separate for PED_FLOOR check).</summary>
    public float m_PedDemandAccum;

    /// <summary>V442.76: Sum of fresh per-tick CarFlow (m_CarFlow.x) while this phase was green.</summary>
    public float m_FlowAccum;

    /// <summary>V442.76: Number of TL ticks this phase was the active signal group in the window.</summary>
    public ushort m_GreenTicks;

    /// <summary>
    /// V442.96: Vehicles currently on the APPROACH edge lanes feeding this phase's node
    /// lanes (deduplicated per unique source lane, trailer-filtered) — written every TL
    /// tick by CustomStateMachine.CountApproachQueues while the self-adjusting mode is
    /// active, consumed by AccumulateDynPhaseDemand (QUEUE_WEIGHT). Unlike the
    /// m_*LaneOccupied counters (which count LANES with a petition — 1 waiting car and a
    /// 200m backlog were the same signal, Zessons-Testrunden-Befund [4]), this counts
    /// actual VEHICLES incl. those still rolling towards the intersection. Runtime-only,
    /// not serialized.
    /// </summary>
    public ushort m_QueueVehicles;

    /// <summary>
    /// V443.16: Vehicles found on CHAIN segments (topologically unique predecessors
    /// behind the direct approach segment). Runtime-only, not serialized — diagnostic
    /// for testrunde (log: q=direct(+Yc)). Added by the inline chain-trace in CountApproachQueues.
    /// </summary>
    public ushort m_ChainVehicles;

    /// <summary>
    /// V443.0: Queue-term share of m_DemandAccum — accumulated separately for
    /// diagnostic purposes (how much of "dem" comes from the approach-queue count).
    /// Same formula source as the DemandAccum contribution (computed ONCE in
    /// AccumulateDynPhaseDemand). Runtime-only, not serialized.
    /// </summary>
    public float m_QueueDemandAccum;

    /// <summary>V442.76: Delta of the last DynPhase calculation (smoothed - previous), for UI trend display.</summary>
    public float m_LastCalcDelta;

    /// <summary>V442.77: Throughput per green tick (meters driven / green tick) of the last
    /// calculation window — diagnostic for calibration (UI "Fluss" stat + debug log).</summary>
    public float m_LastFlowRate;

    /// <summary>V442.77: Mean weighted queue occupancy over the last calculation window —
    /// diagnostic for calibration (UI "Andrang" stat + debug log).</summary>
    public float m_LastAvgDemand;

    /// <summary>V443.0 DIAG: Queue-term share of m_LastAvgDemand over the last window
    /// (m_QueueDemandAccum / windowTicks) — shown as "(q=…)" in the debug log.
    /// Runtime-only, not serialized. Rückbau-Kandidat vor Release.</summary>
    public float m_LastQueueShare;

    // User configurable variables
    public Options m_Options;

    public ushort m_MinimumDuration;

    public ushort m_MaximumDuration;

    public float m_TargetDurationMultiplier;

    public float m_LaneOccupiedMultiplier;

    public float m_IntervalExponent;

    // =====================================================================
    // V442.90: DynPhase takeover snapshot (schema 3) — the user's slider values
    // as they were BEFORE the self-adjusting mode took over. Valid only while
    // Options.HasDynPhaseSnapshot is set; restored verbatim on deactivation.
    // SERIALIZED: the restore promise must survive save/load. Live 3.0.8 saves
    // are schema <=2 and read defaults (bit not set => never used).
    // =====================================================================

    public ushort m_SavedMinimumDuration;

    public ushort m_SavedMaximumDuration;

    public float m_SavedTargetDurationMultiplier;

    // =====================================================================
    // V442.96: Learned-target persistence (schema 4) — the last learned
    // m_TargetDuration, captured by DynPhaseRestorePhases at DEACTIVATION (the
    // restore overwrites the live m_TargetDuration with the user's minimum, so
    // without this field the entire calibration was lost on every off/on toggle —
    // Zessons-Testrunden-Befund [2]/[7]). Consumed by DynPhaseTryResumeLearned on
    // re-activation when the CTL fingerprint (m_DynPhaseLearnedPhaseCount) still
    // matches. SERIALIZED: the resume promise must survive save/load. 0 = never
    // learned (resume helper ignores it).
    // =====================================================================

    public float m_LearnedTargetDuration;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        m_SchemaVersion = 4; // V442.96: learned target (3 = V442.90 takeover snapshot, 2 = V126 Bicycle Support)
        writer.Write(m_SchemaVersion);
        writer.Write(m_TurnsSinceLastRun);
        writer.Write(m_LowFlowTimer);
        writer.Write(m_LowPriorityTimer);
        writer.Write(m_CarFlow);
        writer.Write(m_CarLaneOccupied);
        writer.Write(m_PublicCarLaneOccupied);
        writer.Write(m_TrackLaneOccupied);
        writer.Write(m_PedestrianLaneOccupied);
        writer.Write(m_BicycleLaneOccupied);
        writer.Write(m_WeightedWaiting);
        writer.Write(m_TargetDuration);
        writer.Write(m_Priority);
        // V442.76/77/96 + V443.0: m_DemandAccum/m_PedDemandAccum/m_FlowAccum/m_GreenTicks/
        // m_QueueVehicles/m_QueueDemandAccum/m_LastCalcDelta/m_LastFlowRate/m_LastAvgDemand/
        // m_LastQueueShare are deliberately NOT serialized (runtime accumulators and
        // diagnostics, restart at 0 after load). Adding them here would require
        // a schema bump + migration — do not "complete" this list.
        writer.Write((uint)m_Options);
        writer.Write(m_MinimumDuration);
        writer.Write(m_MaximumDuration);
        writer.Write(m_TargetDurationMultiplier);
        writer.Write(m_LaneOccupiedMultiplier);
        writer.Write(m_IntervalExponent);
        // Schema 3 (V442.90): takeover snapshot — appended at the END so the order
        // of all pre-existing fields is unchanged (clean forward migration of old
        // saves). NOT a downgrade path: an older TTE build reading a schema-3 save
        // fails like every schema bump before it (no-downgrade standard, see the
        // V442.84 savegame matrix + release note).
        writer.Write(m_SavedMinimumDuration);
        writer.Write(m_SavedMaximumDuration);
        writer.Write(m_SavedTargetDurationMultiplier);
        // Schema 4 (V442.96): learned target — appended at the END (same clean
        // forward-migration pattern as schema 3; no downgrade path, as always).
        writer.Write(m_LearnedTargetDuration);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        Initialisation();
        reader.Read(out m_SchemaVersion);
        reader.Read(out m_TurnsSinceLastRun);
        reader.Read(out m_LowFlowTimer);
        reader.Read(out m_LowPriorityTimer);
        reader.Read(out m_CarFlow);
        reader.Read(out m_CarLaneOccupied);
        reader.Read(out m_PublicCarLaneOccupied);
        reader.Read(out m_TrackLaneOccupied);
        reader.Read(out m_PedestrianLaneOccupied);
        
        // Schema 2: Bicycle Support
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out m_BicycleLaneOccupied);
        }
        
        reader.Read(out m_WeightedWaiting);
        reader.Read(out m_TargetDuration);
        reader.Read(out m_Priority);
        reader.Read(out uint options);
        reader.Read(out m_MinimumDuration);
        reader.Read(out m_MaximumDuration);
        reader.Read(out m_TargetDurationMultiplier);
        reader.Read(out m_LaneOccupiedMultiplier);
        reader.Read(out m_IntervalExponent);
        m_Options = (Options)options;

        // Schema 3 (V442.90): takeover snapshot. Older saves keep the
        // Initialisation() defaults; their HasDynPhaseSnapshot bit is 0, so the
        // defaults are never consumed. Defensive: a schema<3 save that somehow
        // carries the bit (never written by any released build) must not restore
        // garbage — clear the bit when the fields were not read.
        if (m_SchemaVersion >= 3)
        {
            reader.Read(out m_SavedMinimumDuration);
            reader.Read(out m_SavedMaximumDuration);
            reader.Read(out m_SavedTargetDurationMultiplier);
        }
        else
        {
            m_Options &= ~Options.HasDynPhaseSnapshot;
        }

        // Schema 4 (V442.96): learned target. Older saves keep the Initialisation()
        // default 0 — DynPhaseTryResumeLearned treats 0 as "never learned".
        if (m_SchemaVersion >= 4)
        {
            reader.Read(out m_LearnedTargetDuration);
        }

        // V442.80: NaN/Inf-Guards fuer korrupte Saves (Muster PersistentTrafficHistory
        // V426.111). m_TargetDuration heilt zwar beim naechsten DynPhase-Lauf von selbst
        // (Unity.Mathematics clamp drueckt NaN auf lo), aber die drei USER-Multiplikatoren
        // haben keinen Rechen-Pfad, der sie je korrigiert — ein NaN dort waere permanent
        // (NaN-Target => Phase endet stets nach Minimum, User sieht nur "Phase zu kurz").
        if (float.IsNaN(m_TargetDuration) || float.IsInfinity(m_TargetDuration)) m_TargetDuration = 0f;
        if (float.IsNaN(m_WeightedWaiting) || float.IsInfinity(m_WeightedWaiting)) m_WeightedWaiting = 0f;
        if (float.IsNaN(m_TargetDurationMultiplier) || float.IsInfinity(m_TargetDurationMultiplier)) m_TargetDurationMultiplier = 1f;
        if (float.IsNaN(m_LaneOccupiedMultiplier) || float.IsInfinity(m_LaneOccupiedMultiplier)) m_LaneOccupiedMultiplier = 1f;
        if (float.IsNaN(m_IntervalExponent) || float.IsInfinity(m_IntervalExponent)) m_IntervalExponent = 2f;
        // V442.90: the snapshot multiplier is a persisted user value with no
        // self-healing calculation path — same guard class as the three above.
        if (float.IsNaN(m_SavedTargetDurationMultiplier) || float.IsInfinity(m_SavedTargetDurationMultiplier)) m_SavedTargetDurationMultiplier = 1f;
        // V442.96: a NaN learned target would be restored verbatim on resume and then
        // clamped away — but 0 (= "never learned") is the honest guard value.
        if (float.IsNaN(m_LearnedTargetDuration) || float.IsInfinity(m_LearnedTargetDuration)) m_LearnedTargetDuration = 0f;
    }

    private void Initialisation()
    {
        m_SchemaVersion = 4; // V442.96
        m_TurnsSinceLastRun = 0;
        m_LowFlowTimer = 0;
        m_LowPriorityTimer = 0;
        m_CarFlow = 0;
        m_CarLaneOccupied = 0;
        m_PublicCarLaneOccupied = 0;
        m_TrackLaneOccupied = 0;
        m_PedestrianLaneOccupied = 0;
        m_BicycleLaneOccupied = 0;
        m_WeightedWaiting = 0;
        m_TargetDuration = 0;
        m_Priority = 0;
        // V442.76: DynPhase accumulators — runtime-only, always start at 0
        m_DemandAccum = 0;
        m_PedDemandAccum = 0;
        m_FlowAccum = 0;
        m_GreenTicks = 0;
        m_QueueVehicles = 0; // V442.96
        m_ChainVehicles = 0; // V443.16: chain diagnostic — deliberately NOT serialized
        m_QueueDemandAccum = 0; // V443.0 DIAG
        m_LastCalcDelta = 0;
        m_LastFlowRate = 0;  // V442.77
        m_LastAvgDemand = 0; // V442.77
        m_LastQueueShare = 0; // V443.0 DIAG
        m_Options = Options.PrioritiseTrack;
        m_MinimumDuration = 2;
        m_MaximumDuration = 300;
        m_TargetDurationMultiplier = 1f;
        m_LaneOccupiedMultiplier = 1f;
        m_IntervalExponent = 2f;
        // V442.90: snapshot defaults — only consumed while HasDynPhaseSnapshot is set
        m_SavedMinimumDuration = 2;
        m_SavedMaximumDuration = 300;
        m_SavedTargetDurationMultiplier = 1f;
        m_LearnedTargetDuration = 0f; // V442.96: 0 = never learned
    }

    public CustomPhaseData()
    {
        Initialisation();
    }

    public readonly float AverageCarFlow()
    {
        return (m_CarFlow.x + m_CarFlow.y + m_CarFlow.z) / 3f;
    }

    public readonly int TotalLaneOccupied()
    {
        return m_CarLaneOccupied + m_TrackLaneOccupied + m_PedestrianLaneOccupied + m_BicycleLaneOccupied;
    }
}