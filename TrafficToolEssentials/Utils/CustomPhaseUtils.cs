using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem;

namespace C2VM.TrafficToolEssentials.Utils;

public struct CustomPhaseUtils
{
    public static void ValidateBuffer(ref InitializeTrafficLightsJob job, Entity nodeEntity, DynamicBuffer<SubLane> nodeSubLaneBuffer, DynamicBuffer<ConnectedEdge> connectedEdgeBuffer, DynamicBuffer<EdgeGroupMask> edgeGroupMaskBuffer, DynamicBuffer<SubLaneGroupMask> subLaneGroupMaskBuffer, BufferLookup<SubLane> subLaneLookup)
    {
        // V422.05: Nearest-Neighbor Edge-Matching
        // Nach Save/Load bekommen Entities neue IDs. Fallback auf Positions-Matching.
        // Alt: LooseMatch mit 0.1 Toleranz auf allen Achsen (Höhenunterschiede = Datenverlust!)
        // Neu: Entity-Match → Nearest-Neighbor mit Y-Deweighting → XZ-Threshold
        for (int i = 0; i < edgeGroupMaskBuffer.Length; i++)
        {
            var groupMask = edgeGroupMaskBuffer[i];
            bool edgeFound = false;

            // Phase 1: Exakter Entity-Match (schnell, wenn IDs überleben)
            foreach (ConnectedEdge edge in connectedEdgeBuffer)
            {
                if (groupMask.m_Edge == edge.m_Edge)
                {
                    edgeFound = true;
                    groupMask.m_Edge = edge.m_Edge;
                    groupMask.m_Position = NodeUtils.GetEdgePosition(ref job, nodeEntity, edge.m_Edge);
                    break;
                }
            }

            // Phase 2: Nearest-Neighbor Fallback (Entity-IDs ungültig nach Load)
            if (!edgeFound)
            {
                float bestDistSq = float.MaxValue;
                Entity bestEdge = Entity.Null;
                float3 bestPosition = float3.zero;

                foreach (ConnectedEdge edge in connectedEdgeBuffer)
                {
                    var edgePosition = NodeUtils.GetEdgePosition(ref job, nodeEntity, edge.m_Edge);
                    float3 diff = groupMask.m_Position - edgePosition;
                    // Y-Differenz 100x weniger gewichtet — Höhe darf variieren,
                    // horizontale Position (XZ) identifiziert die Edge
                    float distSq = diff.x * diff.x + diff.z * diff.z + diff.y * diff.y * 0.01f;
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestEdge = edge.m_Edge;
                        bestPosition = edgePosition;
                    }
                }

                // Akzeptiere wenn XZ-Distanz < 1.0 (großzügig für Move It/Anarchy)
                if (bestEdge != Entity.Null)
                {
                    float3 bestDiff = math.abs(groupMask.m_Position - bestPosition);
                    if (bestDiff.x < 1.0f && bestDiff.z < 1.0f)
                    {
                        edgeFound = true;
                        groupMask.m_Edge = bestEdge;
                        groupMask.m_Position = bestPosition;
                    }
                }
            }

            if (edgeFound)
            {
                edgeGroupMaskBuffer[i] = groupMask;
            }
            else
            {
                edgeGroupMaskBuffer.RemoveAtSwapBack(i);
                i--; // V422.05: Fix — ohne i-- wird das getauschte Element übersprungen
            }
        }
        foreach (ConnectedEdge edge in connectedEdgeBuffer)
        {
            var edgeEntity = edge.m_Edge;
            var edgePosition = NodeUtils.GetEdgePosition(ref job, nodeEntity, edgeEntity);
            bool edgeFound = false;
            for (int i = 0; i < edgeGroupMaskBuffer.Length; i++)
            {
                if (edgeGroupMaskBuffer[i].m_Edge == edgeEntity)
                {
                    edgeFound = true;
                    break;
                }
            }
            if (!edgeFound)
            {
                edgeGroupMaskBuffer.Add(new EdgeGroupMask(edgeEntity, edgePosition));
            }
        }

        NativeList<DynamicBuffer<SubLane>> subLaneBufferList = new(16, Allocator.Temp);
        subLaneBufferList.Add(nodeSubLaneBuffer);
        foreach (ConnectedEdge edge in connectedEdgeBuffer)
        {
            subLaneBufferList.Add(subLaneLookup[edge.m_Edge]);
        }
        // V422.05: Nearest-Neighbor SubLane-Matching (gleiche Logik wie Edge-Matching)
        for (int i = 0; i < subLaneGroupMaskBuffer.Length; i++)
        {
            var groupMask = subLaneGroupMaskBuffer[i];
            bool subLaneFound = false;

            // Phase 1: Exakter Entity-Match
            foreach (var subLaneBuffer in subLaneBufferList)
            {
                foreach (SubLane subLane in subLaneBuffer)
                {
                    if (groupMask.m_SubLane == subLane.m_SubLane)
                    {
                        subLaneFound = true;
                        groupMask.m_SubLane = subLane.m_SubLane;
                        groupMask.m_Position = NodeUtils.GetSubLanePosition(subLane.m_SubLane, job.m_CurveData);
                        break;
                    }
                }
                if (subLaneFound) break;
            }

            // Phase 2: Nearest-Neighbor Fallback
            if (!subLaneFound)
            {
                float bestDistSq = float.MaxValue;
                Entity bestSubLane = Entity.Null;
                float3 bestPosition = float3.zero;

                foreach (var subLaneBuffer in subLaneBufferList)
                {
                    foreach (SubLane subLane in subLaneBuffer)
                    {
                        float3 subLanePosition = NodeUtils.GetSubLanePosition(subLane.m_SubLane, job.m_CurveData);
                        float3 diff = groupMask.m_Position - subLanePosition;
                        float distSq = diff.x * diff.x + diff.z * diff.z + diff.y * diff.y * 0.01f;
                        if (distSq < bestDistSq)
                        {
                            bestDistSq = distSq;
                            bestSubLane = subLane.m_SubLane;
                            bestPosition = subLanePosition;
                        }
                    }
                }

                if (bestSubLane != Entity.Null)
                {
                    float3 bestDiff = math.abs(groupMask.m_Position - bestPosition);
                    if (bestDiff.x < 1.0f && bestDiff.z < 1.0f)
                    {
                        subLaneFound = true;
                        groupMask.m_SubLane = bestSubLane;
                        groupMask.m_Position = bestPosition;
                    }
                }
            }

            if (subLaneFound)
            {
                subLaneGroupMaskBuffer[i] = groupMask;
            }
            else
            {
                subLaneGroupMaskBuffer.RemoveAtSwapBack(i);
                i--; // V422.05: Fix — ohne i-- wird das getauschte Element übersprungen
            }
        }
        
        // V200: Dispose subLaneBufferList - Allocator.Temp, no longer needed
        subLaneBufferList.Dispose();
    }

    public static int TryGet(DynamicBuffer<EdgeGroupMask> buffer, EdgeGroupMask searchKey, out EdgeGroupMask result)
    {
        return TryGet(buffer, searchKey.m_Edge, searchKey.m_Position, out result);
    }

    public static int TryGet(DynamicBuffer<SubLaneGroupMask> buffer, SubLaneGroupMask searchKey, out SubLaneGroupMask result)
    {
        return TryGet(buffer, searchKey.m_SubLane, searchKey.m_Position, out result);
    }

    public static int TryGet(DynamicBuffer<EdgeGroupMask> buffer, Entity entity, float3 position, out EdgeGroupMask result)
    {
        if (buffer.IsCreated)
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
            for (int i = 0; i < buffer.Length; i++)
            {
                EdgeGroupMask phase = buffer[i];
                if (LooseMatch(phase.m_Position, position))
                {
                    result = phase;
                    return i;
                }
            }
        }
        result = new EdgeGroupMask(entity, position);
        return -1;
    }

    public static int TryGet(DynamicBuffer<SubLaneGroupMask> buffer, Entity entity, float3 position, out SubLaneGroupMask result)
    {
        if (buffer.IsCreated)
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
            for (int i = 0; i < buffer.Length; i++)
            {
                SubLaneGroupMask phase = buffer[i];
                if (LooseMatch(phase.m_Position, position))
                {
                    result = phase;
                    return i;
                }
            }
        }
        result = new SubLaneGroupMask(entity, position);
        return -1;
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
    public static bool LooseMatch(float3 a, float3 b)
    {
        float3 diff = math.abs(a - b);
        if (diff.x < 0.5f && diff.z < 0.5f && diff.y < 5.0f)
        {
            return true;
        }
        return false;
    }
}