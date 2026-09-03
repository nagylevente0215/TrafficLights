using System.Runtime.CompilerServices;
using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Game.Vehicles;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation;

public struct ExtraTypeHandle
{
    public ComponentTypeHandle<CustomTrafficLights> m_CustomTrafficLights;

    [ReadOnly]
    public ComponentLookup<ExtraLaneSignal> m_ExtraLaneSignal;

    public BufferTypeHandle<CustomPhaseData> m_CustomPhaseData;

    [ReadOnly]
    public ComponentLookup<LaneFlow> m_LaneFlow;

    // V443.2 (RC-Audit): READ-ONLY — full-grep proven: every access is TryGetComponent
    // (CustomStateMachine.cs:1120, :1552); all writes go through the ECB
    // (AddComponent/SetComponent in CalculateFlow). The old isReadOnly:false was a
    // write handle without a write and forced an unnecessary exclusive scheduler
    // dependency on LaneFlowHistory.
    [ReadOnly]
    public ComponentLookup<LaneFlowHistory> m_LaneFlowHistory;

    /// <summary>V151: Intersection-level flow history for sparkline visualization (persistent)</summary>
    // V443.2 (RC-Audit): attribute added — the job is ScheduleParallel and
    // UpdateFlowHistory writes this lookup directly (self-writes only: every
    // intersection writes its OWN node entity, race-free by construction). Vanilla
    // declares all its parallel write lookups exactly like this (Decomp
    // TrafficLightSystem.cs:84-91 — LaneSignal/TrafficLight/PointOfInterest).
    [NativeDisableParallelForRestriction]
    public ComponentLookup<PersistentTrafficHistory> m_PersistentTrafficHistory;

    [ReadOnly]
    public ComponentLookup<MasterLane> m_MasterLane;

    [ReadOnly]
    public ComponentLookup<CarLane> m_CarLane;

    [ReadOnly]
    public ComponentLookup<TrackLane> m_TrackLane;

    [ReadOnly]
    public ComponentLookup<PedestrianLane> m_PedestrianLane;

    [ReadOnly]
    public ComponentLookup<SecondaryLane> m_SecondaryLane;

    // V443.28 (GC-1-Abschluss): Track-Overlap-Erkennung fuer Tram-Crosswalks in
    // CustomStateMachine.CalculatePriority — dieselbe Formel-Quelle wie Init und Panel
    // (NodeUtils.IsConfigurableCrosswalk). Read-only: LaneOverlap wird nur vom
    // LaneOverlapSystem (Modification-Phase) geschrieben, nie in der Simulation.
    [ReadOnly]
    public BufferLookup<LaneOverlap> m_LaneOverlap;

    /// <summary>V426.60: Filter für Trailer-Entities (Controller = wird von anderem Fahrzeug gesteuert)</summary>
    [ReadOnly]
    public ComponentLookup<Controller> m_VehicleController;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AssignHandles(ref SystemState state)
    {
        m_CustomTrafficLights = state.GetComponentTypeHandle<CustomTrafficLights>(isReadOnly: false);
        m_ExtraLaneSignal = state.GetComponentLookup<ExtraLaneSignal>(isReadOnly: true);
        m_CustomPhaseData = state.GetBufferTypeHandle<CustomPhaseData>(isReadOnly: false);
        m_LaneFlow = state.GetComponentLookup<LaneFlow>(isReadOnly: true);
        m_LaneFlowHistory = state.GetComponentLookup<LaneFlowHistory>(isReadOnly: true); // V443.2: reads only (writes via ECB)
        m_PersistentTrafficHistory = state.GetComponentLookup<PersistentTrafficHistory>(isReadOnly: false); // V151
        m_MasterLane = state.GetComponentLookup<MasterLane>(isReadOnly: true);
        m_CarLane = state.GetComponentLookup<CarLane>(isReadOnly: true);
        m_TrackLane = state.GetComponentLookup<TrackLane>(isReadOnly: true);
        m_PedestrianLane = state.GetComponentLookup<PedestrianLane>(isReadOnly: true);
        m_SecondaryLane = state.GetComponentLookup<SecondaryLane>(isReadOnly: true);
        m_LaneOverlap = state.GetBufferLookup<LaneOverlap>(isReadOnly: true); // V443.28
        m_VehicleController = state.GetComponentLookup<Controller>(isReadOnly: true); // V426.60
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ExtraTypeHandle Update(ref SystemState state)
    {
        m_CustomTrafficLights.Update(ref state);
        m_ExtraLaneSignal.Update(ref state);
        m_CustomPhaseData.Update(ref state);
        m_LaneFlow.Update(ref state);
        m_LaneFlowHistory.Update(ref state);
        m_PersistentTrafficHistory.Update(ref state); // V151
        m_MasterLane.Update(ref state);
        m_CarLane.Update(ref state);
        m_TrackLane.Update(ref state);
        m_PedestrianLane.Update(ref state);
        m_SecondaryLane.Update(ref state);
        m_LaneOverlap.Update(ref state); // V443.28
        m_VehicleController.Update(ref state); // V426.60
        return this;
    }
}