using System.Runtime.CompilerServices;
using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation;

public struct ExtraTypeHandle
{
    // V445.4 (Audit F-06): Die neun Handles unten sind im gesamten Init-Pfad NUR gelesen (Vollgrep
    // "m_ExtraTypeHandle.<Feld>" ueber PTLIS/CustomPhaseProcessor/PredefinedPatternsProcessor/NodeUtils/
    // CustomPhaseUtils: ausschliesslich TryGetComponent/HasComponent/TryGetBuffer/Indexer-Lesen/foreach;
    // Schreib-Grep "connectedEdge*[..] =", ".Add/RemoveAt" und "customPhaseDatas[" = 0 Treffer). Als RW
    // deklariert meldeten sie den Job faelschlich als exklusiven Writer fuer Edge/Lane/SubLane/... an —
    // alle 4B-Nachfolger (SecondaryObjectSystem, SecondaryLaneSystem) mussten auf ihn warten, und RW-Lookups
    // ohne NativeDisableParallelForRestriction in ScheduleParallel werfen im Dev-Build beim ersten Fremd-
    // Entity-Zugriff. Jetzt isReadOnly:true + [ReadOnly]. RW bleiben NUR die vier Schreiber (unten).
    [ReadOnly]
    public EntityTypeHandle m_Entity;

    [ReadOnly]
    public BufferTypeHandle<ConnectedEdge> m_ConnectedEdge;

    [ReadOnly]
    public ComponentLookup<Edge> m_Edge;

    [ReadOnly]
    public ComponentLookup<EdgeGeometry> m_EdgeGeometry;

    [ReadOnly]
    public ComponentLookup<Lane> m_Lane;

    [ReadOnly]
    public ComponentLookup<PedestrianLane> m_PedestrianLane;

    [ReadOnly]
    public BufferLookup<SubLane> m_SubLane;

    [ReadOnly]
    public ComponentLookup<TrackLane> m_TrackLane;

    [ReadOnly]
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

    // RW (geschrieben): PTLIS.Execute schreibt customTrafficLightsArray[i] zurueck.
    public ComponentTypeHandle<CustomTrafficLights> m_CustomTrafficLights;

    // V426.86 (C-8): node-lokaler RW-Write in PredefinedPatternsProcessor.ResetExtraLaneSignal (Z.733)
    // im Parallel-Init-Job → Attribut nötig (sonst Dev-Build-Safety-Exception). isReadOnly geht NICHT,
    // da geschrieben wird; kein echter Race, weil jede SubLane genau einem Node gehört.
    [NativeDisableParallelForRestriction]
    public ComponentLookup<ExtraLaneSignal> m_ExtraLaneSignal;

    // RW (geschrieben): CustomPhaseUtils.ValidateBuffer schreibt/entfernt/ergaenzt Eintraege beider Buffer.
    public BufferTypeHandle<EdgeGroupMask> m_EdgeGroupMask;

    public BufferTypeHandle<SubLaneGroupMask> m_SubLaneGroupMask;

    // V445.4 (F-06): nur gelesen — einziger Konsument ist customPhaseDatas.Length (ProcessLanes + hasCustomPhases-Gate).
    [ReadOnly]
    public BufferTypeHandle<CustomPhaseData> m_CustomPhaseData;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AssignHandles(ref SystemState state)
    {
        m_Entity = state.GetEntityTypeHandle();
        m_ConnectedEdge = state.GetBufferTypeHandle<ConnectedEdge>(true); // V445.4 (F-06): RO
        m_Edge = state.GetComponentLookup<Edge>(true);
        m_EdgeGeometry = state.GetComponentLookup<EdgeGeometry>(true);
        m_Lane = state.GetComponentLookup<Lane>(true);
        m_PedestrianLane = state.GetComponentLookup<PedestrianLane>(true);
        m_SubLane = state.GetBufferLookup<SubLane>(true);
        m_TrackLane = state.GetComponentLookup<TrackLane>(true);
        m_SecondaryLane = state.GetComponentLookup<SecondaryLane>(true);
        m_TrainTrack = state.GetComponentLookup<TrainTrack>(true);
        m_Composition = state.GetComponentLookup<Composition>(true);
        m_PrefabCompositionData = state.GetComponentLookup<Game.Prefabs.NetCompositionData>(true);
        m_Upgraded = state.GetComponentLookup<Upgraded>(true);
        m_CustomTrafficLights = state.GetComponentTypeHandle<CustomTrafficLights>();
        m_ExtraLaneSignal = state.GetComponentLookup<ExtraLaneSignal>();
        m_EdgeGroupMask = state.GetBufferTypeHandle<EdgeGroupMask>();
        m_SubLaneGroupMask = state.GetBufferTypeHandle<SubLaneGroupMask>();
        m_CustomPhaseData = state.GetBufferTypeHandle<CustomPhaseData>(true); // V445.4 (F-06): RO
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