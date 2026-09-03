using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using Colossal.Entities;
using Game.Net;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem : UISystemBase
{
    public void RedrawGizmo()
    {
        if (m_SelectedEntity != Entity.Null)
        {
            // V402.3.1 RS-C3: Guard gegen geloeschte Entity
            if (!EntityManager.Exists(m_SelectedEntity))
            {
                m_SelectedEntity = Entity.Null;
                return;
            }

            m_RenderSystem.ClearLineMesh();
            if (EntityManager.TryGetBuffer<SubLane>(m_SelectedEntity, true, out var subLaneBuffer))
            {
                int displayIndex = 16;
                if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var customTrafficLights) && customTrafficLights.m_ManualSignalGroup > 0)
                {
                    displayIndex = customTrafficLights.m_ManualSignalGroup - 1;
                }
                else if (m_ActiveViewingCustomPhaseIndexBinding.value >= 0)
                {
                    displayIndex = m_ActiveViewingCustomPhaseIndexBinding.value;
                }
                else if (m_ActiveEditingCustomPhaseIndexBinding.value >= 0)
                {
                    displayIndex = m_ActiveEditingCustomPhaseIndexBinding.value;
                }
                else if (EntityManager.TryGetComponent<TrafficLights>(m_SelectedEntity, out var trafficLights))
                {
                    displayIndex = trafficLights.m_CurrentSignalGroup - 1;
                }
                if (m_DebugDisplayGroup > 0)
                {
                    displayIndex = m_DebugDisplayGroup - 1;
                }
                foreach (var subLane in subLaneBuffer)
                {
                    Entity subLaneEntity = subLane.m_SubLane;
                    bool isPedestrian = EntityManager.TryGetComponent<PedestrianLane>(subLaneEntity, out var pedestrianLane);
                    if (EntityManager.HasComponent<MasterLane>(subLaneEntity))
                    {
                        continue;
                    }
                    if (!EntityManager.HasComponent<CarLane>(subLaneEntity) && !EntityManager.HasComponent<TrackLane>(subLaneEntity) && !isPedestrian)
                    {
                        continue;
                    }
                    // V442.52 GC-6 + V443.27 (E3-Fix): Ghost-Crosswalks nicht anzeigen,
                    // ABER Tram-Querungen (Unsafe + Track-Overlap) SIND echte Querungen.
                    // Vereinheitlicht mit CustomPhaseProcessor (Gate-Diskrepanz seit Tag 1).
                    if (isPedestrian && ((pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) == 0
                        || ((pedestrianLane.m_Flags & PedestrianLaneFlags.Unsafe) != 0
                            && !HasTrackOverlapManaged(subLaneEntity))))
                    {
                        continue;
                    }
                    if (EntityManager.TryGetComponent<LaneSignal>(subLaneEntity, out var laneSignal) && EntityManager.TryGetComponent<Curve>(subLaneEntity, out var curve))
                    {
                        // V422.17b: Unzugewiesene Lanes in Orange anzeigen (wenn Kreuzung Custom Phases nutzt)
                        if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase && laneSignal.m_GroupMask == 0)
                        {
                            m_RenderSystem.AddBezier(curve.m_Bezier, new Color(0.9f, 0.5f, 0.1f, 0.3f), curve.m_Length, 0.10f);
                            continue;
                        }
                        // V421.07: TTE-Farben statt Unity Standard (matt, modern)
                        Color color = new Color(0.118f, 0.565f, 0.325f, 0.9f);  // WERDER_GREEN 90%
                        if (EntityManager.TryGetComponent<ExtraLaneSignal>(subLaneEntity, out var extraLaneSignal) && (extraLaneSignal.m_YieldGroupMask & 1 << displayIndex) != 0)
                        {
                            color = new Color(0.392f, 0.549f, 0.784f, 0.9f);  // SIGNAL_BLUE 90%
                        }
                        if ((laneSignal.m_GroupMask & 1 << displayIndex) != 0)
                        {
                            m_RenderSystem.AddBezier(curve.m_Bezier, color, curve.m_Length, 0.20f);
                        }
                    }
                }
            }
            m_RenderSystem.BuildLineMesh();
        }
    }

    public void RedrawIcon()
    {
        m_RenderSystem.ClearIconList();
        if (m_MainPanelState == MainPanelState.Empty)
        {
            // V228: Use lazy-initialized cached query instead of CreateEntityQuery!
            // CreateEntityQuery allocates memory EVERY call and never disposes = memory leak!
            // GetOrCreateIconQuery() creates the query ONCE and reuses it.
            // SAFE: Uses lazy init, so no crash even if called before OnCreate!
            var entityQuery = GetOrCreateIconQuery();
            
            // V217: SAFE try-finally pattern (variables declared BEFORE try!)
            NativeArray<Node> nodeArray = default;
            NativeArray<CustomTrafficLights> customTrafficLightsArray = default;
            try
            {
                nodeArray = entityQuery.ToComponentDataArray<Node>(Allocator.Temp);
                customTrafficLightsArray = entityQuery.ToComponentDataArray<CustomTrafficLights>(Allocator.Temp);
                for (int i = 0; i < nodeArray.Length; i++)
                {
                    var node = nodeArray[i];
                    var customTrafficLights = customTrafficLightsArray[i];
                    RenderSystem.Icon icon = RenderSystem.Icon.TrafficLight;
                    if (customTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase)
                    {
                        icon = RenderSystem.Icon.TrafficLightWrench;
                    }
                    m_RenderSystem.AddIcon(node.m_Position, icon);
                }
            }
            finally
            {
                // V217: CRITICAL - IsCreated check prevents crash!
                if (nodeArray.IsCreated)
                    nodeArray.Dispose();
                if (customTrafficLightsArray.IsCreated)
                    customTrafficLightsArray.Dispose();
            }
        }
    }
}