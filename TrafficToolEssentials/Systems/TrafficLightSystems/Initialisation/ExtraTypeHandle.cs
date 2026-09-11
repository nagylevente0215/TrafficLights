using System.Runtime.CompilerServices;
using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation;

public struct ExtraTypeHandle
{
    public EntityTypeHandle m_Entity;

    public BufferTypeHandle<ConnectedEdge> m_ConnectedEdge;

    public ComponentLookup<Edge> m_Edge;

    public ComponentLookup<EdgeGeometry> m_EdgeGeometry;

    public ComponentLookup<Lane> m_Lane;

    public ComponentLookup<PedestrianLane> m_PedestrianLane;

    public BufferLookup<SubLane> m_SubLane;

    public ComponentLookup<TrackLane> m_TrackLane;

    public ComponentLookup<SecondaryLane> m_SecondaryLane;

    [ReadOnly]
    public ComponentLookup<TrainTrack> m_TrainTrack;

    // V443.37 (F2): Vanilla-Wahrheit fuer "User hat den Uebergang entfernt" —
    // Upgraded.RemoveCrosswalk auf der Node-Seite der gequerten Edge (Seite via Invert-Flag der
    // Node-Composition, Decomp CompositionSelectSystem.cs:805/849 + NetToolSystem.cs:7466).
    // Read-only: geschrieben nur von Tool-/Modification-Systemen, nie in 4B.
    [ReadOnly]
    public ComponentLookup<Composition> m_Composition;
    [ReadOnly]
    public ComponentLookup<Game.Prefabs.NetCompositionData> m_PrefabCompositionData;
    [ReadOnly]
    public ComponentLookup<Upgraded> m_Upgraded;

    public ComponentTypeHandle<CustomTrafficLights> m_CustomTrafficLights;

    // V426.86 (C-8): node-lokaler RW-Write in PredefinedPatternsProcessor.ResetExtraLaneSignal (Z.733)
    // im Parallel-Init-Job → Attribut nötig (sonst Dev-Build-Safety-Exception). isReadOnly geht NICHT,
    // da geschrieben wird; kein echter Race, weil jede SubLane genau einem Node gehört.
    [NativeDisableParallelForRestriction]
    public ComponentLookup<ExtraLaneSignal> m_ExtraLaneSignal;

    public BufferTypeHandle<EdgeGroupMask> m_EdgeGroupMask;

    public BufferTypeHandle<SubLaneGroupMask> m_SubLaneGroupMask;

    public BufferTypeHandle<CustomPhaseData> m_CustomPhaseData;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AssignHandles(ref SystemState state)
    {
        m_Entity = state.GetEntityTypeHandle();
        m_ConnectedEdge = state.GetBufferTypeHandle<ConnectedEdge>();
        m_Edge = state.GetComponentLookup<Edge>();
        m_EdgeGeometry = state.GetComponentLookup<EdgeGeometry>();
        m_Lane = state.GetComponentLookup<Lane>();
        m_PedestrianLane = state.GetComponentLookup<PedestrianLane>();
        m_SubLane = state.GetBufferLookup<SubLane>();
        m_TrackLane = state.GetComponentLookup<TrackLane>();
        m_SecondaryLane = state.GetComponentLookup<SecondaryLane>();
        m_TrainTrack = state.GetComponentLookup<TrainTrack>(true);
        m_Composition = state.GetComponentLookup<Composition>(true);
        m_PrefabCompositionData = state.GetComponentLookup<Game.Prefabs.NetCompositionData>(true);
        m_Upgraded = state.GetComponentLookup<Upgraded>(true);
        m_CustomTrafficLights = state.GetComponentTypeHandle<CustomTrafficLights>();
        m_ExtraLaneSignal = state.GetComponentLookup<ExtraLaneSignal>();
        m_EdgeGroupMask = state.GetBufferTypeHandle<EdgeGroupMask>();
        m_SubLaneGroupMask = state.GetBufferTypeHandle<SubLaneGroupMask>();
        m_CustomPhaseData = state.GetBufferTypeHandle<CustomPhaseData>();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Update(ref SystemState state)
    {
        m_Entity.Update(ref state);
        m_ConnectedEdge.Update(ref state);
        m_Edge.Update(ref state);
        m_EdgeGeometry.Update(ref state);
        m_Lane.Update(ref state);
        m_PedestrianLane.Update(ref state);
        m_SubLane.Update(ref state);
        m_TrackLane.Update(ref state);
        m_SecondaryLane.Update(ref state);
        m_TrainTrack.Update(ref state);
        m_Composition.Update(ref state);
        m_PrefabCompositionData.Update(ref state);
        m_Upgraded.Update(ref state);
        m_CustomTrafficLights.Update(ref state);
        m_ExtraLaneSignal.Update(ref state);
        m_EdgeGroupMask.Update(ref state);
        m_SubLaneGroupMask.Update(ref state);
        m_CustomPhaseData.Update(ref state);
    }
}