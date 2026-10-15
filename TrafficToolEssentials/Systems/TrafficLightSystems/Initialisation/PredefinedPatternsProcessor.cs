using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Utils;
using Game.Net;
using Unity.Collections;
using Unity.Entities;
using static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem;
using static C2VM.TrafficToolEssentials.Utils.NodeUtils;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation;

// V445.7: static class — reine Helfer-Sammlung des Init-Jobs (nur statische Methoden, nie instanziiert); s. CustomPhaseProcessor.
public static class PredefinedPatternsProcessor
{
    public static bool IsValidPattern(NativeArray<EdgeInfo> edgeInfoArray, CustomTrafficLights.Patterns pattern)
    {
        if (HasTrainTrack(edgeInfoArray))
        {
            return false;
        }

        switch ((uint)pattern & 0xFFFF)
        {
            case (uint)CustomTrafficLights.Patterns.SplitPhasing:
            {
                if (edgeInfoArray.Length > 7)
                {
                    return false;
                }
                return true;
            }

            case (uint)CustomTrafficLights.Patterns.SplitPhasingAdvancedObsolete:
            {
                return false;
            }

            case (uint)CustomTrafficLights.Patterns.ProtectedCentreTurn:
            {
                int ways = 0;
                foreach (var edgeInfo in edgeInfoArray)
                {
                    if (edgeInfo.m_TrackLaneLeftCount + edgeInfo.m_TrackLaneRightCount > 0)
                    {
                        return false;
                    }
                    if (edgeInfo.m_CarLaneStraightCount + edgeInfo.m_PublicCarLaneStraightCount + edgeInfo.m_TrackLaneStraightCount > 0)
                    {
                        ways++;
                    }
                }
                if (ways == 4 && edgeInfoArray.Length == ways)
                {
                    return true;
                }
                return false;
            }

            default:
            {
                return true;
            }
        }
    }

    public static void SetupSplitPhasing(ref InitializeTrafficLightsJob job, DynamicBuffer<ConnectedEdge> connectedEdges, DynamicBuffer<SubLane> subLanes, out int groupCount, ref TrafficLights trafficLights)
    {
        NativeHashMap<Entity, NodeUtils.LaneConnection> laneConnectionMap = NodeUtils.GetLaneConnectionMap(Allocator.Temp, subLanes, connectedEdges, job.m_ExtraTypeHandle.m_SubLane, job.m_ExtraTypeHandle.m_Lane, job.m_PedestrianLaneData); // V443.24: Ped-Lookup fuer Middle-Anker-Stufe (2-Arm-Crosswalks), Logik hier unveraendert
        groupCount = 0;

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            laneSignal.m_GroupMask = 0;
            job.m_LaneSignalData[subLane] = laneSignal;
        }

        // Set up car lanes
        for (int i = 0; i < connectedEdges.Length; i++)
        {
            // V426.88 (D-9): ushort GroupMask hat nur 16 Bits — keine Gruppe jenseits Index 15.
            // (1<<16) würde zu 0 truncaten → Lane ohne Gruppe. Bei 16 Gruppen sauber stoppen.
            if (groupCount >= 16) break;
            Entity edge = connectedEdges[i].m_Edge;
            bool modified = false;
            for (int j = 0; j < subLanes.Length; j++)
            {
                Entity subLane = subLanes[j].m_SubLane;
                if (laneConnectionMap[subLane].m_SourceEdge != edge)
                {
                    continue;
                }
                if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
                {
                    continue;
                }
                if (!job.m_CarLaneData.HasComponent(laneConnectionMap[subLane].m_SourceSubLane))
                {
                    continue;
                }
                laneSignal.m_GroupMask |= (ushort)(1 << groupCount);
                job.m_LaneSignalData[subLane] = laneSignal;
                modified = true;
            }
            if (modified)
            {
                groupCount++;
            }
        }

        // Set up track lanes
        for (int i = 0; i < connectedEdges.Length; i++)
        {
            if (groupCount >= 16) break; // V426.88 (D-9): max 16 Signalgruppen (ushort GroupMask)
            Entity edge = connectedEdges[i].m_Edge;
            bool modified = false;
            for (int j = 0; j < subLanes.Length; j++)
            {
                Entity subLane = subLanes[j].m_SubLane;
                if (laneConnectionMap[subLane].m_SourceEdge != edge)
                {
                    continue;
                }
                if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal) || !job.m_ExtraTypeHandle.m_TrackLane.HasComponent(subLane))
                {
                    continue;
                }
                if (job.m_CarLaneData.HasComponent(laneConnectionMap[subLane].m_SourceSubLane))
                {
                    continue;
                }
                laneSignal.m_GroupMask |= (ushort)(1 << groupCount);
                job.m_LaneSignalData[subLane] = laneSignal;
                modified = true;
            }
            if (modified)
            {
                groupCount++;
            }
        }

        SetupNonOverlapLanes(ref job, subLanes, groupCount, laneConnectionMap);
        SetupMasterLanes(ref job, subLanes);
        RemoveDuplicateGroups(ref job, subLanes, ref groupCount);
        SetupPedestrianLanes(ref job, subLanes, groupCount, laneConnectionMap);
        CheckPedestrianLanes(ref job, subLanes, ref groupCount);
        UpdateLaneSignal(ref job, subLanes, ref trafficLights);
        
        // V201: Dispose laneConnectionMap - Allocator.Temp, no longer needed
        laneConnectionMap.Dispose();
    }

    public static void SetupProtectedCentreTurn(ref InitializeTrafficLightsJob job, DynamicBuffer<ConnectedEdge> connectedEdges, DynamicBuffer<SubLane> subLanes, out int groupCount, ref TrafficLights trafficLights)
    {
        NativeHashMap<Entity, NodeUtils.LaneConnection> laneConnectionMap = NodeUtils.GetLaneConnectionMap(Allocator.Temp, subLanes, connectedEdges, job.m_ExtraTypeHandle.m_SubLane, job.m_ExtraTypeHandle.m_Lane, job.m_PedestrianLaneData); // V443.24: Ped-Lookup fuer Middle-Anker-Stufe (2-Arm-Crosswalks), Logik hier unveraendert
        groupCount = 0;

        NativeHashMap<Entity, Entity> straightEdgeMap = new(connectedEdges.Length, Allocator.Temp);
        NativeHashSet<Entity> fulfilledStraightEdgeList = new(connectedEdges.Length, Allocator.Temp);
        NativeHashSet<Entity> fulfilledTurnEdgeList = new(connectedEdges.Length, Allocator.Temp);

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            laneSignal.m_GroupMask = 0;
            job.m_LaneSignalData[subLane] = laneSignal;

            bool isCarLane = job.m_CarLaneData.TryGetComponent(subLane, out var carLane);
            bool isTrackLane = job.m_ExtraTypeHandle.m_TrackLane.TryGetComponent(subLane, out var trackLane);
            if (!isCarLane && !isTrackLane)
            {
                continue;
            }
            if (isCarLane && (carLane.m_Flags & (CarLaneFlags.TurnLeft | CarLaneFlags.TurnRight | CarLaneFlags.GentleTurnLeft | CarLaneFlags.GentleTurnRight | CarLaneFlags.UTurnLeft | CarLaneFlags.UTurnRight)) != 0)
            {
                continue;
            }
            else if (isTrackLane && (trackLane.m_Flags & (TrackLaneFlags.TurnLeft | TrackLaneFlags.TurnRight)) != 0)
            {
                continue;
            }
            var laneConnection = laneConnectionMap[subLane];
            if (straightEdgeMap.ContainsKey(laneConnection.m_SourceEdge) || laneConnection.m_DestEdge == Entity.Null)
            {
                continue;
            }
            straightEdgeMap[laneConnection.m_SourceEdge] = laneConnection.m_DestEdge;
        }

        NativeArray<Entity> edgeArray = new(2, Allocator.Temp);
        for (int i = 0; i < connectedEdges.Length; i++)
        {
            if (groupCount >= 16) break; // V426.88 (D-9): max 16 Signalgruppen (ushort GroupMask)
            edgeArray[0] = connectedEdges[i].m_Edge;
            edgeArray[1] = straightEdgeMap[edgeArray[0]];
            bool modified = false;
            foreach (Entity edge in edgeArray)
            {
                if (edge == Entity.Null || fulfilledStraightEdgeList.Contains(edge))
                {
                    continue;
                }
                fulfilledStraightEdgeList.Add(edge);
                for (int j = 0; j < subLanes.Length; j++)
                {
                    Entity subLane = subLanes[j].m_SubLane;
                    bool isCarLane = job.m_CarLaneData.TryGetComponent(subLane, out var carLane);
                    bool isTrackLane = job.m_ExtraTypeHandle.m_TrackLane.TryGetComponent(subLane, out var trackLane);
                    if (laneConnectionMap[subLane].m_SourceEdge != edge)
                    {
                        continue;
                    }
                    if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
                    {
                        continue;
                    }
                    if (!isCarLane && !isTrackLane)
                    {
                        continue;
                    }
                    if (job.m_LeftHandTraffic)
                    {
                        if (isCarLane && (carLane.m_Flags & (CarLaneFlags.GentleTurnRight | CarLaneFlags.TurnRight | CarLaneFlags.UTurnRight)) != 0)
                        {
                            continue;
                        }
                        else if (isTrackLane && (trackLane.m_Flags & TrackLaneFlags.TurnRight) != 0)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        if (isCarLane && (carLane.m_Flags & (CarLaneFlags.GentleTurnLeft | CarLaneFlags.TurnLeft | CarLaneFlags.UTurnLeft)) != 0)
                        {
                            continue;
                        }
                        else if (isTrackLane && (trackLane.m_Flags & TrackLaneFlags.TurnLeft) != 0)
                        {
                            continue;
                        }
                    }
                    laneSignal.m_GroupMask |= (ushort)(1 << groupCount);
                    job.m_LaneSignalData[subLane] = laneSignal;
                    modified = true;
                }
            }
            if (modified)
            {
                groupCount++;
            }

            if (groupCount >= 16) break; // V426.88 (D-9): kein Platz für die Turn-Gruppe (16-Gruppen-Limit)
            modified = false;
            foreach (Entity edge in edgeArray)
            {
                if (edge == Entity.Null || fulfilledTurnEdgeList.Contains(edge))
                {
                    continue;
                }
                fulfilledTurnEdgeList.Add(edge);
                for (int j = 0; j < subLanes.Length; j++)
                {
                    Entity subLane = subLanes[j].m_SubLane;
                    bool isCarLane = job.m_CarLaneData.TryGetComponent(subLane, out var carLane);
                    bool isTrackLane = job.m_ExtraTypeHandle.m_TrackLane.TryGetComponent(subLane, out var trackLane);
                    if (laneConnectionMap[subLane].m_SourceEdge != edge)
                    {
                        continue;
                    }
                    if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
                    {
                        continue;
                    }
                    if (!isCarLane && !isTrackLane)
                    {
                        continue;
                    }
                    if (job.m_LeftHandTraffic)
                    {
                        if (isCarLane && (carLane.m_Flags & (CarLaneFlags.GentleTurnRight | CarLaneFlags.TurnRight | CarLaneFlags.UTurnRight)) == 0)
                        {
                            continue;
                        }
                        else if (isTrackLane && (trackLane.m_Flags & TrackLaneFlags.TurnRight) == 0)
                        {
                            continue;
                        }
                    }
                    else
                    {
                        if (isCarLane && (carLane.m_Flags & (CarLaneFlags.GentleTurnLeft | CarLaneFlags.TurnLeft | CarLaneFlags.UTurnLeft)) == 0)
                        {
                            continue;
                        }
                        else if (isTrackLane && (trackLane.m_Flags & TrackLaneFlags.TurnLeft) == 0)
                        {
                            continue;
                        }
                    }
                    laneSignal.m_GroupMask |= (ushort)(1 << groupCount);
                    job.m_LaneSignalData[subLane] = laneSignal;
                    modified = true;
                }
            }
            if (modified)
            {
                groupCount++;
            }
        }

        SetupNonOverlapLanes(ref job, subLanes, groupCount, laneConnectionMap);
        SetupMasterLanes(ref job, subLanes);
        SetupPedestrianLanes(ref job, subLanes, groupCount, laneConnectionMap);
        CheckPedestrianLanes(ref job, subLanes, ref groupCount);
        UpdateLaneSignal(ref job, subLanes, ref trafficLights);
        
        // V201: Dispose all Allocator.Temp collections
        edgeArray.Dispose();
        straightEdgeMap.Dispose();
        fulfilledStraightEdgeList.Dispose();
        fulfilledTurnEdgeList.Dispose();
        laneConnectionMap.Dispose();
    }

    private static void SetupNonOverlapLanes(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, int groupCount, NativeHashMap<Entity, NodeUtils.LaneConnection> laneConnectionMap)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            bool isCarLane = job.m_CarLaneData.TryGetComponent(subLane, out var carLane);
            if (!isCarLane && !job.m_ExtraTypeHandle.m_TrackLane.HasComponent(subLane))
            {
                continue;
            }
            // V445.7 (Opus M-9): UTurn-Test nur fuer Car-Lanes — vorher wurde bei reinen Track-Lanes das default-carLane
            // (Flags 0) gelesen: funktional harmlos (kein UTurn-Bit), aber ein Lesen eines nie geladenen Werts. Ergebnis identisch.
            if (isCarLane && (carLane.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.UTurnRight)) != 0)
            {
                continue;
            }
            if (!job.m_Overlaps.TryGetBuffer(subLane, out var laneOverlapBuffer) || laneOverlapBuffer.Length == 0)
            {
                // Set all groups to green since there is no overlap
                laneSignal.m_GroupMask |= (ushort)((1 << groupCount) - 1);
            }
            else
            {
                ushort overlapGroupMask = 0;
                foreach (var laneOverlap in laneOverlapBuffer)
                {
                    Entity overlapSubLane = laneOverlap.m_Other;
                    if (!job.m_LaneSignalData.TryGetComponent(overlapSubLane, out var overlapLaneSignal))
                    {
                        continue;
                    }
                    if (laneConnectionMap[subLane].m_SourceSubLane == laneConnectionMap[overlapSubLane].m_SourceSubLane)
                    {
                        continue;
                    }
                    bool overlapIsCarLane = job.m_CarLaneData.TryGetComponent(overlapSubLane, out var overlapCarLane);
                    if (!overlapIsCarLane && !job.m_ExtraTypeHandle.m_TrackLane.HasComponent(overlapSubLane))
                    {
                        continue;
                    }
                    if (overlapIsCarLane && (overlapCarLane.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.UTurnRight)) != 0) // V445.7 (Opus M-9): nur Car-Lanes, s.o.
                    {
                        continue;
                    }
                    overlapGroupMask |= overlapLaneSignal.m_GroupMask;
                }
                laneSignal.m_GroupMask |= (ushort)((~overlapGroupMask) & ((1 << groupCount) - 1));
            }
            job.m_LaneSignalData[subLane] = laneSignal;
        }
    }

    private static void RemoveDuplicateGroups(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, ref int groupCount)
    {
        NativeList<NativeList<int>> greenLanes = new(groupCount, Allocator.Temp);
        for (int i = 0; i < groupCount; i++)
        {
            // V426.85 (Audit B-6): Add statt Indexer-Zuweisung. new NativeList(capacity) hat
            // Length 0 — der alte Indexer-Write greenLanes[i]=... schrieb über die Länge hinaus
            // (im Editor sofortiger Crash, im Release UB + fehlerhaftes RemoveAt auf Length 0).
            greenLanes.Add(new NativeList<int>(subLanes.Length, Allocator.Temp));
            for (int j = 0; j < subLanes.Length; j++)
            {
                Entity subLane = subLanes[j].m_SubLane;
                if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
                {
                    continue;
                }
                if ((laneSignal.m_GroupMask & (1 << i)) != 0)
                {
                    greenLanes[i].Add(j);
                }
            }
        }

        for (int i = 0; i < groupCount; i++)
        {
            for (int j = i + 1; j < groupCount; j++)
            {
                if (greenLanes[i].Length != greenLanes[j].Length)
                {
                    continue;
                }
                int k = 0;
                while (k < greenLanes[i].Length)
                {
                    if (greenLanes[i][k] != greenLanes[j][k])
                    {
                        break;
                    }
                    k++;
                }
                if (k >= greenLanes[i].Length)
                {
                    RemoveGroup(ref job, subLanes, j);
                    greenLanes[j].Dispose(); // V445.7 (Opus M-8): innere Liste freigeben, BEVOR RemoveAt sie unerreichbar macht
                    greenLanes.RemoveAt(j);
                    groupCount--;
                    j--;
                }
            }
        }

        // V445.7 (Opus M-8): Defense-in-Depth — Allocator.Temp im Burst-Job wird zwar am Job-Ende gesammelt freigegeben,
        // aber alle Schwester-Methoden dieser Datei disposen ihre Temp-Container explizit (V200/V201), nur diese nicht
        // (weder die inneren Listen noch die aeussere). Jetzt konsistent; jede innere Liste wird genau EINMAL disposed
        // (oben vor RemoveAt oder hier). Vanilla disposed Temp-NativeLists im Burst-Job genauso (Decomp
        // TrafficLightSystem.cs:134, laneSignals.Dispose()).
        for (int i = 0; i < greenLanes.Length; i++)
        {
            greenLanes[i].Dispose();
        }
        greenLanes.Dispose();
    }

    private static void RemoveGroup(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, int index)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            ushort mask = (ushort)((1 << index) - 1);
            laneSignal.m_GroupMask = (ushort)(((laneSignal.m_GroupMask >> 1) & ~mask) | (laneSignal.m_GroupMask & mask));
            job.m_LaneSignalData[subLane] = laneSignal;
        }
    }

    private static void SetupMasterLanes(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_MasterLaneData.TryGetComponent(subLane, out MasterLane masterLane))
            {
                continue;
            }
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out LaneSignal laneSignal))
            {
                continue;
            }

            laneSignal.m_GroupMask = 0;
            for (int j = masterLane.m_MinIndex; j <= masterLane.m_MaxIndex; j++)
            {
                Entity slaveSubLane = subLanes[j].m_SubLane;
                if (!job.m_LaneSignalData.TryGetComponent(slaveSubLane, out LaneSignal slaveLaneSignal))
                {
                    continue;
                }
                laneSignal.m_GroupMask |= slaveLaneSignal.m_GroupMask;
            }

            job.m_LaneSignalData[subLane] = laneSignal;
        }
    }

    private static void SetupPedestrianLanes(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, int groupCount, NativeHashMap<Entity, NodeUtils.LaneConnection> laneConnectionMap)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal) || !job.m_PedestrianLaneData.TryGetComponent(subLane, out var pedestrianLane))
            {
                continue;
            }
            // V442.52 GC-2: Entfernte Crosswalks (Unsafe) — alle Gruppen gruen, Overlap-Logik skippen.
            // Konsistent mit ProcessPedestrianLaneGroups (m_IsUnsafe-Filter im Vanilla-Pfad).
            // Ohne diesen Filter wuerde die Overlap-Logik eine nutzlose GroupMask berechnen, die im
            // SplitPhasing-Pfad sogar GroupMask==0 ergeben kann (nie gruen → Fussgaenger warten ewig).
            if ((pedestrianLane.m_Flags & PedestrianLaneFlags.Unsafe) != 0)
            {
                laneSignal.m_GroupMask |= (ushort)((1 << groupCount) - 1);
                job.m_LaneSignalData[subLane] = laneSignal;
                continue;
            }
            if (!job.m_Overlaps.TryGetBuffer(subLane, out var laneOverlapBuffer) || laneOverlapBuffer.Length == 0)
            {
                // Set all groups to green since there is no overlap
                laneSignal.m_GroupMask |= (ushort)((1 << groupCount) - 1);
            }
            else
            {
                ushort overlapGroupMask = 0;
                var subLaneConnection = GetLaneConnectionFromNodeSubLane(subLane, laneConnectionMap, true);
                foreach (var laneOverlap in laneOverlapBuffer)
                {
                    Entity overlapSubLane = laneOverlap.m_Other;
                    // V443.5 (CTL-Audit C-1): variable names CORRECTED — the original
                    // `isCarLane = !TryGetComponent(...)` was inverted, making the filter
                    // below skip dual Car+Track lanes (harmless, probably never exists)
                    // while letting pedestrian-only overlaps THROUGH. Ped-ped overlaps
                    // polluted overlapGroupMask (adding ped masks as vehicle conflicts),
                    // which could zero the target ped lane's GroupMask. CheckPedestrianLanes
                    // caught this with a coarse fallback group, but the differentiated
                    // overlap-based assignment was lost — peds waited in the fallback phase
                    // instead of getting green when no conflicting vehicle traffic flows.
                    bool hasCarLane = job.m_CarLaneData.TryGetComponent(overlapSubLane, out var overlapCarLane);
                    bool hasTrackLane = job.m_ExtraTypeHandle.m_TrackLane.TryGetComponent(overlapSubLane, out var overlapTrackLane);
                    if (!job.m_LaneSignalData.TryGetComponent(overlapSubLane, out var overlapLaneSignal))
                    {
                        continue;
                    }
                    if (!hasCarLane && !hasTrackLane)
                    {
                        continue; // skip non-vehicle overlaps (ped-ped, secondary, etc.)
                    }
                    // V445.7 (Opus M-9): UTurn-Test nur fuer Car-Lanes (vorher default-Struct gelesen, Flags 0 = harmlos).
                    // Die Turn-Tests darunter lesen bewusst BEIDE Structs ungeguardet: das jeweils nicht geladene hat
                    // Flags 0 und liefert damit nie einen Treffer — ein Guard wuerde die Bedingung nur unleserlicher machen.
                    if (hasCarLane && (overlapCarLane.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.UTurnRight)) != 0)
                    {
                        continue;
                    }
                    if (subLaneConnection.m_SourceEdge == laneConnectionMap[overlapSubLane].m_DestEdge || subLaneConnection.m_DestEdge == laneConnectionMap[overlapSubLane].m_DestEdge)
                    {
                        if (job.m_LeftHandTraffic)
                        {
                            if ((overlapCarLane.m_Flags & (CarLaneFlags.GentleTurnLeft | CarLaneFlags.TurnLeft)) != 0 || (overlapTrackLane.m_Flags & TrackLaneFlags.TurnLeft) != 0)
                            {
                                continue;
                            }
                        }
                        if (!job.m_LeftHandTraffic)
                        {
                            if ((overlapCarLane.m_Flags & (CarLaneFlags.GentleTurnRight | CarLaneFlags.TurnRight)) != 0 || (overlapTrackLane.m_Flags & TrackLaneFlags.TurnRight) != 0)
                            {
                                continue;
                            }
                        }
                    }
                    overlapGroupMask |= overlapLaneSignal.m_GroupMask;
                }
                laneSignal.m_GroupMask |= (ushort)((~overlapGroupMask) & ((1 << groupCount) - 1));
            }
            job.m_LaneSignalData[subLane] = laneSignal;
        }
    }

    public static void CheckPedestrianLanes(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, ref int groupCount)
    {
        bool needPedestrianPhase = false;
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal) || !job.m_PedestrianLaneData.HasComponent(subLane))
            {
                continue;
            }
            if (laneSignal.m_GroupMask == 0)
            {
                needPedestrianPhase = true;
                break;
            }
        }
        // V426.88 (D-9): keine neue Fußgängergruppe wenn 16-Gruppen-Limit (ushort) erreicht — sonst (1<<16)=0.
        if (needPedestrianPhase && groupCount < 16)
        {
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity subLane = subLanes[i].m_SubLane;
                if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal) || !job.m_PedestrianLaneData.HasComponent(subLane))
                {
                    continue;
                }
                laneSignal.m_GroupMask |= (ushort)(1 << groupCount);
                job.m_LaneSignalData[subLane] = laneSignal;
            }
            groupCount++;
        }
    }

    private static void UpdateLaneSignal(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, ref TrafficLights trafficLights)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (job.m_CarLaneData.HasComponent(subLane))
            {
                laneSignal.m_Flags |= LaneSignalFlags.CanExtend;
            }
            laneSignal.m_Default = 0;
            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal);
            job.m_LaneSignalData[subLane] = laneSignal;
        }
    }

    public static void AddExclusivePedestrianPhase(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, ref int groupCount, ref TrafficLights trafficLights, ref CustomTrafficLights customTrafficLights)
    {
        ushort pedestrianGroupMask = ushort.MaxValue;
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (job.m_PedestrianLaneData.TryGetComponent(subLane, out var exPedLane))
            {
                // V443.2 GC-7 (RC-Audit): Entfernte Crosswalks (Crosswalk+Unsafe) tragen
                // weder zur Exklusiv-Masken-Suche bei noch werden sie unten gebunden —
                // sie sind aus jeder Zaehl-/Signal-Logik ausgenommen (GC-1/2/3/6) und
                // behalten ihre Alle-Gruppen-gruen-Maske (freies Queren, Vanilla-
                // Semantik fuer entfernte Uebergaenge). Ohne den Skip haette Zeile
                // "m_GroupMask = pedestrianGroupMask" unten den Geist an die
                // Exklusiv-Ped-Phase gebunden: Fussgaenger warten an einem Uebergang,
                // den der User entfernt hat. Kriterium bewusst Crosswalk+Unsafe (die
                // Ghost-Signatur) — Gehweg-Ecken ohne Crosswalk-Flag behalten ihr
                // bisheriges Verhalten.
                if ((exPedLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0
                    && (exPedLane.m_Flags & PedestrianLaneFlags.Unsafe) != 0)
                {
                    continue;
                }
                pedestrianGroupMask &= laneSignal.m_GroupMask;
            }
            else
            {
                pedestrianGroupMask &= (ushort)~laneSignal.m_GroupMask;
            }
        }

        // V426.88 (D-9): keine neue Ped-Gruppe wenn 16-Gruppen-Limit (ushort) erreicht — (1<<16) würde zu 0
        // truncaten. Ohne Platz bleibt pedestrianGroupMask 0 (betroffene Lanes rot, unvermeidbar bei 16 Bits).
        if (pedestrianGroupMask == 0 && groupCount < 16)
        {
            pedestrianGroupMask = (ushort)(1 << groupCount);
            groupCount++;
        }

        customTrafficLights.SetPedestrianPhaseGroupMask(pedestrianGroupMask);

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (!job.m_PedestrianLaneData.TryGetComponent(subLane, out var exPedLane))
            {
                continue;
            }
            // V443.2 GC-7: Ghost-Crosswalks (Crosswalk+Unsafe) NICHT an die
            // Exklusiv-Ped-Phase binden — Begruendung am Masken-Aufbau oben.
            if ((exPedLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0
                && (exPedLane.m_Flags & PedestrianLaneFlags.Unsafe) != 0)
            {
                continue;
            }
            laneSignal.m_GroupMask = pedestrianGroupMask;
            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal);
            job.m_LaneSignalData[subLane] = laneSignal;
        }
    }

    public static void AddAlwaysGreenKerbsideTurn(ref InitializeTrafficLightsJob job, int unfilteredChunkIndex, DynamicBuffer<SubLane> subLanes, ref int groupCount, ref TrafficLights trafficLights)
    {
        ushort pedestrianGroupMask = ushort.MaxValue;
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (job.m_PedestrianLaneData.HasComponent(subLane))
            {
                pedestrianGroupMask &= laneSignal.m_GroupMask;
            }
            else
            {
                pedestrianGroupMask &= (ushort)~laneSignal.m_GroupMask;
            }
        }

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (!job.m_CarLaneData.TryGetComponent(subLane, out var carLane))
            {
                continue;
            }
            if (job.m_LeftHandTraffic && (carLane.m_Flags & (CarLaneFlags.TurnLeft | CarLaneFlags.GentleTurnLeft)) == 0)
            {
                continue;
            }
            if (!job.m_LeftHandTraffic && (carLane.m_Flags & (CarLaneFlags.TurnRight | CarLaneFlags.GentleTurnRight)) == 0)
            {
                continue;
            }

            ushort groupMask = (ushort)(~pedestrianGroupMask & ~laneSignal.m_GroupMask & ((1 << groupCount) - 1));
            laneSignal.m_GroupMask |= groupMask;

            ExtraLaneSignal extraLaneSignal = new();
            extraLaneSignal.m_YieldGroupMask = groupMask;
            extraLaneSignal.m_IgnorePriorityGroupMask = groupMask;

            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal, ref extraLaneSignal);
            job.m_LaneSignalData[subLane] = laneSignal;
            // V445.6 (Opus H-1): AddComponent(value) setzt den Wert bereits — SetComponent war redundant.
            // Beweis Decomp Unity.Entities EntityCommandBuffer.cs:488-497: das Add-Playback ruft
            // AddComponentDuringStructuralChange (bei bereits vorhandener Komponente nur "return false",
            // EntityDataAccess.cs:569-576) und danach UNBEDINGT SetComponentFromEmbeddedValue.
            // V445.7 (Audit F-09): jetzt Direktwrite, wenn die Lane ExtraLaneSignal schon traegt (Re-Init = Normalfall),
            // ECB-Add nur beim ersten Mal — Formel-Quelle InitializeTrafficLightsJob.WriteExtraLaneSignal.
            job.WriteExtraLaneSignal(unfilteredChunkIndex, subLane, in extraLaneSignal);
        }
    }

    public static void AddCentreTurnGiveWay(ref InitializeTrafficLightsJob job, int unfilteredChunkIndex, DynamicBuffer<SubLane> subLanes, ref TrafficLights trafficLights)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (!job.m_CarLaneData.TryGetComponent(subLane, out var carLane))
            {
                continue;
            }
            if (job.m_LeftHandTraffic && (carLane.m_Flags & (CarLaneFlags.TurnRight | CarLaneFlags.GentleTurnRight)) == 0)
            {
                continue;
            }
            if (!job.m_LeftHandTraffic && (carLane.m_Flags & (CarLaneFlags.TurnLeft | CarLaneFlags.GentleTurnLeft)) == 0)
            {
                continue;
            }

            ExtraLaneSignal extraLaneSignal = new();
            extraLaneSignal.m_YieldGroupMask = laneSignal.m_GroupMask;
            extraLaneSignal.m_IgnorePriorityGroupMask = 0;

            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal, ref extraLaneSignal);
            job.m_LaneSignalData[subLane] = laneSignal;
            // V445.6 (Opus H-1): AddComponent(value) setzt den Wert bereits — SetComponent war redundant
            // (Beweis am Decomp s. AddAlwaysGreenKerbsideTurn oben). V445.7 (F-09): Direktwrite/ECB-Add via Formel-Quelle.
            job.WriteExtraLaneSignal(unfilteredChunkIndex, subLane, in extraLaneSignal);
        }
    }

    public static void ResetExtraLaneSignal(ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> subLanes, ref TrafficLights trafficLights)
    {
        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out var laneSignal))
            {
                continue;
            }
            if (!job.m_ExtraTypeHandle.m_ExtraLaneSignal.TryGetComponent(subLane, out var extraLaneSignal))
            {
                continue;
            }
            extraLaneSignal.m_YieldGroupMask = 0;
            extraLaneSignal.m_IgnorePriorityGroupMask = 0;
            extraLaneSignal.m_SourceSubLane = Entity.Null; // V426.108 (INIT-RECOVERY-1): Clear stale entity reference
            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal, ref extraLaneSignal);
            job.m_LaneSignalData[subLane] = laneSignal;
            job.m_ExtraTypeHandle.m_ExtraLaneSignal[subLane] = extraLaneSignal;
        }
    }
}