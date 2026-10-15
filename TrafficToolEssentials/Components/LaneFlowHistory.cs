using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// Per-SubLane delta anchor ("last meter reading") for CalculateFlow: stores the last
    /// interpolated LaneFlow distance/duration snapshot so the next TL tick can compute a
    /// delta. Purely transient — rebuilt one tick after creation.
    ///
    /// V442.79: DELIBERATELY NOT SERIALIZED (ISerializable removed — Zessons-GO 2026-08-24).
    /// Rationale:
    /// - Largest city-scaling save surface of the mod (~38 B x thousands of SubLanes,
    ///   Sprint-9d finding): every byte written enlarges the engine save-buffer grow
    ///   surface where the (engine-side) BinaryWriter NRE lives.
    /// - The data is a transient delta anchor, NOT an average: the real averages
    ///   (CustomPhaseData.m_CarFlow ring, PersistentTrafficHistory VPH/SpeedEMA) stay
    ///   serialized. Loss on load = exactly ONE 4s measurement tick per lane
    ///   (CalculateFlow skips the flow contribution until the anchor exists again).
    /// - Empirically proven harmless: due to the V442.78 LFH-2 bug, freshly created
    ///   histories were saved with schema 0 and DISCARDED on every load for months —
    ///   nobody ever noticed.
    /// - Old saves stay loadable [SICHER, Decomp EntityDeserializer.cs:361-367]: a stored
    ///   type without a registered serializer gets the ObsoleteComponentSerializer, which
    ///   skips the size-framed block ("Serializer not found" log line, once per old save);
    ///   the component is then simply absent and rebuilt by CalculateFlow's miss path.
    /// Do NOT re-add ISerializable without a schema plan — see workspace/2026-08-24/
    /// Serialisierungs_Audit_V442_78.md.
    /// </summary>
    public struct LaneFlowHistory : IComponentData, IQueryTypeParameter
    {
        public float4 m_Duration;

        public float4 m_Distance;

        public uint m_Frame;
    }
}
