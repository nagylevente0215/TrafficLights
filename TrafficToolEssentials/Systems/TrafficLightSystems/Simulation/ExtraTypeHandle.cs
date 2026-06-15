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

    public ComponentLookup<LaneFlowHistory> m_LaneFlowHistory;
    
    /// <summary>V151: Intersection-level flow history for sparkline visualization (persistent)</summary>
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

    /// <summary>V426.60: Filter für Trailer-Entities (Controller = wird von anderem Fahrzeug gesteuert)</summary>
    [ReadOnly]
    public ComponentLookup<Controller> m_VehicleController;

    /// <summary>V426.61: EMA der LaneFlow-basierten Space-Mean-Speed pro Kreuzung</summary>
    public ComponentLookup<IntersectionSpeedEMA> m_SpeedEMA;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void AssignHandles(ref SystemState state)
    {
        m_CustomTrafficLights = state.GetComponentTypeHandle<CustomTrafficLights>(isReadOnly: false);
        m_ExtraLaneSignal = state.GetComponentLookup<ExtraLaneSignal>(isReadOnly: true);
        m_CustomPhaseData = state.GetBufferTypeHandle<CustomPhaseData>(isReadOnly: false);
        m_LaneFlow = state.GetComponentLookup<LaneFlow>(isReadOnly: true);
        m_LaneFlowHistory = state.GetComponentLookup<LaneFlowHistory>(isReadOnly: false);
        m_PersistentTrafficHistory = state.GetComponentLookup<PersistentTrafficHistory>(isReadOnly: false); // V151
        m_MasterLane = state.GetComponentLookup<MasterLane>(isReadOnly: true);
        m_CarLane = state.GetComponentLookup<CarLane>(isReadOnly: true);
        m_TrackLane = state.GetComponentLookup<TrackLane>(isReadOnly: true);
        m_PedestrianLane = state.GetComponentLookup<PedestrianLane>(isReadOnly: true);
        m_SecondaryLane = state.GetComponentLookup<SecondaryLane>(isReadOnly: true);
        m_VehicleController = state.GetComponentLookup<Controller>(isReadOnly: true); // V426.60
        m_SpeedEMA = state.GetComponentLookup<IntersectionSpeedEMA>(isReadOnly: false); // V426.61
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
        m_VehicleController.Update(ref state); // V426.60
        m_SpeedEMA.Update(ref state);           // V426.61
        return this;
    }
}