using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem;

namespace C2VM.TrafficToolEssentials.Utils;

public partial struct NodeUtils
{
    public struct LaneConnection
    {
        public Entity m_SourceSubLane;

        public Entity m_SourceEdge;

        public Entity m_DestSubLane;

        public Entity m_DestEdge;

        public LaneConnection()
        {
            m_SourceSubLane = Entity.Null;
            m_SourceEdge = Entity.Null;
            m_DestSubLane = Entity.Null;
            m_DestEdge = Entity.Null;
        }
    }

    public static NativeList<EdgeInfo> GetEdgeInfoList
    (
        Allocator allocator,
        Entity nodeEntity,
        DynamicBuffer<SubLane> nodeSubLaneBuffer,
        DynamicBuffer<ConnectedEdge> connectedEdgeBuffer,
        DynamicBuffer<EdgeGroupMask> edgeGroupMaskBuffer,
        DynamicBuffer<SubLaneGroupMask> subLaneGroupMaskBuffer,
        BufferLookup<SubLane> subLaneLookup,
        BufferLookup<LaneOverlap> laneOverlapLookup,
        ComponentLookup<Edge> edgeLookup,
        ComponentLookup<EdgeGeometry> edgeGeometryLookup,
        ComponentLookup<Lane> laneLookup,
        ComponentLookup<PedestrianLane> pedestrianLaneLookup,
        ComponentLookup<MasterLane> masterLaneLookup,
        ComponentLookup<TrackLane> trackLaneLookup,
        ComponentLookup<CarLane> carLaneLookup,
        ComponentLookup<SecondaryLane> secondaryLaneLookup,
        ComponentLookup<Curve> curveLookup,
        ComponentLookup<TrainTrack> trainTrackLookup,
        // V230: New parameter to fix memory leak in managed code!
        // When true: Copy SubLaneInfoList to new NativeArray and dispose NativeList
        // When false (default): Original behavior for Burst jobs (auto-disposed)
        bool copyAndDisposeSubLaneList = false
    )
    {
        NativeList<EdgeInfo> edgeInfoList = new(4, allocator);
        NativeHashMap<Entity, LaneConnection> laneConnectionMap = GetLaneConnectionMap(Allocator.Temp, nodeSubLaneBuffer, connectedEdgeBuffer, subLaneLookup, laneLookup, pedestrianLaneLookup); // V443.24: Ped-Lookup fuer Middle-Anker-Stufe

        foreach (ConnectedEdge connectedEdge in connectedEdgeBuffer)
        {
            EdgeInfo edgeInfo = default;
            Entity edgeEntity = connectedEdge.m_Edge;
            float3 edgePosition = GetEdgePosition(nodeEntity, edgeEntity, edgeLookup, edgeGeometryLookup);
            edgeInfo.m_Edge = edgeEntity;
            edgeInfo.m_Position = edgePosition;
            CustomPhaseUtils.TryGet(edgeGroupMaskBuffer, edgeEntity, edgePosition, out edgeInfo.m_EdgeGroupMask);

            NativeHashMap<Entity, SubLaneInfo> subLaneMap = new(16, Allocator.Temp);
            NativeList<SubLaneInfo> subLaneInfoList = new(16, allocator);

            foreach (SubLane nodeSubLane in nodeSubLaneBuffer)
            {
                pedestrianLaneLookup.TryGetComponent(nodeSubLane.m_SubLane, out var nodePedestrianLane);
                LaneConnection laneConnection = GetLaneConnectionFromNodeSubLane(nodeSubLane.m_SubLane, laneConnectionMap, (nodePedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0);
                if (laneConnection.m_SourceEdge == edgeEntity)
                {
                    if (!masterLaneLookup.HasComponent(nodeSubLane.m_SubLane))
                    {
                        SubLaneInfo sourceSubLaneInfo = subLaneMap[laneConnection.m_SourceSubLane];
                        sourceSubLaneInfo.m_SubLane = laneConnection.m_SourceSubLane;
                        sourceSubLaneInfo.m_Position = GetSubLanePosition(sourceSubLaneInfo.m_SubLane, curveLookup);
                        if (trackLaneLookup.TryGetComponent(nodeSubLane.m_SubLane, out var trackLane))
                        {
                            if ((trackLane.m_Flags & TrackLaneFlags.TurnLeft) != 0)
                            {
                                edgeInfo.m_TrackLaneLeftCount++;
                                sourceSubLaneInfo.m_TrackLaneLeftCount++;
                            }
                            else if ((trackLane.m_Flags & TrackLaneFlags.TurnRight) != 0)
                            {
                                edgeInfo.m_TrackLaneRightCount++;
                                sourceSubLaneInfo.m_TrackLaneRightCount++;
                            }
                            else
                            {
                                edgeInfo.m_TrackLaneStraightCount++;
                                sourceSubLaneInfo.m_TrackLaneStraightCount++;
                            }
                            subLaneMap[laneConnection.m_SourceSubLane] = sourceSubLaneInfo;
                        }
                        if (carLaneLookup.TryGetComponent(nodeSubLane.m_SubLane, out var nodeCarLane))
                        {
                            carLaneLookup.TryGetComponent(laneConnection.m_SourceSubLane, out var edgeCarLane);
                            bool isPublicOnly = (edgeCarLane.m_Flags & CarLaneFlags.PublicOnly) != 0;
                            bool isUTurn = (nodeCarLane.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.UTurnRight)) != 0;
                            
                            if (!isUTurn && (nodeCarLane.m_Flags & (CarLaneFlags.TurnLeft | CarLaneFlags.GentleTurnLeft)) != 0)
                            {
                                edgeInfo.m_PublicCarLaneLeftCount += System.Convert.ToInt32(isPublicOnly);
                                edgeInfo.m_CarLaneLeftCount += System.Convert.ToInt32(!isPublicOnly);
                                sourceSubLaneInfo.m_CarLaneLeftCount++;
                            }
                            else if (!isUTurn && (nodeCarLane.m_Flags & (CarLaneFlags.TurnRight | CarLaneFlags.GentleTurnRight)) != 0)
                            {
                                edgeInfo.m_PublicCarLaneRightCount += System.Convert.ToInt32(isPublicOnly);
                                edgeInfo.m_CarLaneRightCount += System.Convert.ToInt32(!isPublicOnly);
                                sourceSubLaneInfo.m_CarLaneRightCount++;
                            }
                            else if (!isUTurn)
                            {
                                edgeInfo.m_PublicCarLaneStraightCount += System.Convert.ToInt32(isPublicOnly);
                                edgeInfo.m_CarLaneStraightCount += System.Convert.ToInt32(!isPublicOnly);
                                sourceSubLaneInfo.m_CarLaneStraightCount++;
                            }
                            else if (isUTurn)
                            {
                                edgeInfo.m_PublicCarLaneUTurnCount += System.Convert.ToInt32(isPublicOnly);
                                edgeInfo.m_CarLaneUTurnCount += System.Convert.ToInt32(!isPublicOnly);
                                sourceSubLaneInfo.m_CarLaneUTurnCount++;
                            }
                            subLaneMap[laneConnection.m_SourceSubLane] = sourceSubLaneInfo;
                        }
                        // V134: SecondaryLane (Bicycle Lane) detection
                        // =====================================================================
                        // NOTE: CS2 does NOT support separate bicycle traffic signals!
                        // The game explicitly skips SecondaryLanes in traffic light processing
                        // (see PatchedTrafficLightInitializationSystem.cs line 419).
                        // Bicycles automatically follow the car signals on the same road.
                        //
                        // This detection code is kept for:
                        // 1. UI display (showing bicycle lanes exist on this approach)
                        // 2. Future compatibility if Colossal Order adds bicycle signal support
                        //
                        // The m_Bicycle field in EdgeGroupMask is already prepared for this.
                        // =====================================================================
                        else if (secondaryLaneLookup.HasComponent(nodeSubLane.m_SubLane))
                        {
                            edgeInfo.m_BicycleLaneCount++;
                            sourceSubLaneInfo.m_BicycleLaneCount++;
                            subLaneMap[laneConnection.m_SourceSubLane] = sourceSubLaneInfo;
                        }
                    }
                }
                // V443.24: 2-Arm-Crosswalks (E2-Bug) gefixt via Middle-Anker-Stufe in GetLaneConnectionMap.
                // V443.27 (E3-Fix): Gate vereinheitlicht mit CustomPhaseProcessor — Tram-Querungen
                // (Crosswalk+Unsafe MIT Track-Overlap) sind ECHTE Querungen die ein Signal HABEN
                // und im Panel sichtbar + konfigurierbar sein muessen. Ohne diesen Fix: Prozessor
                // gibt Signal, Panel zeigt nichts (Gate-Diskrepanz seit Tag 1).
                // V443.28: auf die gemeinsame Formel-Quelle IsConfigurableCrosswalk gezogen (bit-identisch:
                // Crosswalk && (!Unsafe || Track-Overlap), Overlap-Scan nur im Unsafe-Fall).
                bool isCrosswalkForUI = IsConfigurableCrosswalk(nodePedestrianLane, nodeSubLane.m_SubLane, laneOverlapLookup, trackLaneLookup);
                if (isCrosswalkForUI)
                {
                    if (laneConnection.m_SourceEdge == edgeEntity || laneConnection.m_DestEdge == edgeEntity)
                    {
                        if (IsCrossingStopLine(nodeSubLane.m_SubLane, edgeEntity, laneLookup, laneOverlapLookup, subLaneLookup))
                        {
                            edgeInfo.m_PedestrianLaneStopLineCount++;
                        }
                        else
                        {
                            edgeInfo.m_PedestrianLaneNonStopLineCount++;
                        }
                        SubLaneInfo subLaneInfo = subLaneMap[nodeSubLane.m_SubLane];
                        subLaneInfo.m_SubLane = nodeSubLane.m_SubLane;
                        subLaneInfo.m_Position = GetSubLanePosition(subLaneInfo.m_SubLane, curveLookup);
                        subLaneInfo.m_PedestrianLaneCount++;
                        subLaneMap[nodeSubLane.m_SubLane] = subLaneInfo;
                    }
                }
            }

            if (trainTrackLookup.HasComponent(edgeInfo.m_Edge))
            {
                edgeInfo.m_TrainTrackCount++;
            }

            foreach (var kV in subLaneMap)
            {
                var subLaneInfo = kV.Value;
                CustomPhaseUtils.TryGet(subLaneGroupMaskBuffer, subLaneInfo.m_SubLane, subLaneInfo.m_Position, out subLaneInfo.m_SubLaneGroupMask);
                subLaneInfoList.Add(subLaneInfo);
            }
            
            // V230 / V426.89 (E1-1): AsArray() liefert nur eine View (Allocator.None) → Dispose() darauf ist
            // ein No-Op (gibt den NativeList-Buffer NICHT frei). Daher Kopie in ein allocator-eigenes
            // NativeArray (das NodeUtils.Dispose korrekt freigibt) und sofortiges Dispose der inneren NativeList.
            // Der frühere else-Zweig gab nur die View weiter und verließ sich auf den FALSCHEN Kommentar
            // "Burst auto-disposes Allocator.Temp" — der Burst-Caller (Init) übergibt aber Allocator.TempJob
            // (NICHT Temp; wird NICHT auto-rewound) → wachsender Native-Leak. Seit V426.89 sind beide Zweige
            // byte-identisch.
            // V426.105 (Sprint-6 Perf-1): toter if/else kollabiert — beide Zweige waren byte-identisch, KEIN
            // Verhaltensunterschied. `copyAndDisposeSubLaneList` bleibt als Parameter (Signatur-Stabilität).
            edgeInfo.m_SubLaneInfoList = new NativeArray<SubLaneInfo>(subLaneInfoList.AsArray(), allocator);
            subLaneInfoList.Dispose();
            edgeInfoList.Add(edgeInfo);
            
            // V200: Dispose subLaneMap - it's Allocator.Temp and no longer needed
            subLaneMap.Dispose();
        }

        // V200: Dispose laneConnectionMap - it's Allocator.Temp and no longer needed
        laneConnectionMap.Dispose();
        return edgeInfoList;
    }

    // V230: This overload is ONLY called from managed code (UISystem)
    // So we can safely use copyAndDisposeSubLaneList=true to fix memory leaks!
    public static NativeList<EdgeInfo> GetEdgeInfoList(Allocator allocator, Entity nodeEntity, Systems.UI.UISystem uISystem)
    {
        uISystem.m_TypeHandle.Update(uISystem);
        uISystem.m_TypeHandle.m_SubLane.TryGetBuffer(nodeEntity, out var nodeSubLaneBuffer);
        uISystem.m_TypeHandle.m_ConnectedEdge.TryGetBuffer(nodeEntity, out var connectedEdgeBuffer);
        uISystem.m_TypeHandle.m_EdgeGroupMask.TryGetBuffer(nodeEntity, out var edgeGroupMaskBuffer);
        uISystem.m_TypeHandle.m_SubLaneGroupMask.TryGetBuffer(nodeEntity, out var subLaneGroupMaskBuffer);
        return GetEdgeInfoList
        (
            allocator,
            nodeEntity,
            nodeSubLaneBuffer,
            connectedEdgeBuffer,
            edgeGroupMaskBuffer,
            subLaneGroupMaskBuffer,
            uISystem.m_TypeHandle.m_SubLane,
            uISystem.m_TypeHandle.m_LaneOverlap,
            uISystem.m_TypeHandle.m_Edge,
            uISystem.m_TypeHandle.m_EdgeGeometry,
            uISystem.m_TypeHandle.m_Lane,
            uISystem.m_TypeHandle.m_PedestrianLane,
            uISystem.m_TypeHandle.m_MasterLane,
            uISystem.m_TypeHandle.m_TrackLane,
            uISystem.m_TypeHandle.m_CarLane,
            uISystem.m_TypeHandle.m_SecondaryLane,
            uISystem.m_TypeHandle.m_Curve,
            uISystem.m_TypeHandle.m_TrainTrack,
            copyAndDisposeSubLaneList: true  // V230: Fix leak in managed code!
        );
    }

    // V230: This overload is called from Burst jobs (PatchedTrafficLightInitializationSystem)
    // Burst auto-disposes Allocator.Temp, so we use copyAndDisposeSubLaneList=false (default)
    // DO NOT change this - manual dispose in Burst = crash!
    public static NativeList<EdgeInfo> GetEdgeInfoList(Allocator allocator, Entity nodeEntity, ref InitializeTrafficLightsJob job, DynamicBuffer<SubLane> nodeSubLaneBuffer, DynamicBuffer<ConnectedEdge> connectedEdgeBuffer, DynamicBuffer<EdgeGroupMask> edgeGroupMaskBuffer, DynamicBuffer<SubLaneGroupMask> subLaneGroupMaskBuffer)
    {
        return GetEdgeInfoList
        (
            allocator,
            nodeEntity,
            nodeSubLaneBuffer,
            connectedEdgeBuffer,
            edgeGroupMaskBuffer,
            subLaneGroupMaskBuffer,
            job.m_ExtraTypeHandle.m_SubLane,
            job.m_Overlaps,
            job.m_ExtraTypeHandle.m_Edge,
            job.m_ExtraTypeHandle.m_EdgeGeometry,
            job.m_ExtraTypeHandle.m_Lane,
            job.m_ExtraTypeHandle.m_PedestrianLane,
            job.m_MasterLaneData,
            job.m_ExtraTypeHandle.m_TrackLane,
            job.m_CarLaneData,
            job.m_ExtraTypeHandle.m_SecondaryLane,
            job.m_CurveData,
            job.m_ExtraTypeHandle.m_TrainTrack
        );
    }

    // V200: Fixed Dispose method - works with NativeList (the actual return type of GetEdgeInfoList)
    public static void Dispose(NativeList<EdgeInfo> edgeInfoList)
    {
        for (int i = 0; i < edgeInfoList.Length; i++)
        {
            edgeInfoList[i].m_SubLaneInfoList.Dispose();
        }
        edgeInfoList.Dispose();
    }
    
    // V200: Keep array version for backwards compatibility, but mark as internal
    public static void Dispose(NativeArray<EdgeInfo> edgeInfoArray)
    {
        foreach (var edgeInfo in edgeInfoArray)
        {
            edgeInfo.m_SubLaneInfoList.Dispose();
        }
        // Note: Do NOT dispose the array itself if it came from .AsArray() - the NativeList owns it!
        // Only dispose if you allocated the array yourself
    }

    // V443.24 (E2-Fix): pedestrianLaneLookup NEU — gated die Middle-Anker-Stufe im Fallback (s. dort) auf
    // Crosswalk-Lanes. Alle vier Aufrufer (GetEdgeInfoList, CustomPhaseProcessor, SplitPhasing, ProtectedCentreTurn)
    // reichen denselben Lookup durch => EINE Zuordnungs-Wahrheit fuer Panel-Icon, Ped-Signal und StopLine-Test.
    public static NativeHashMap<Entity, LaneConnection> GetLaneConnectionMap(Allocator allocator, DynamicBuffer<SubLane> nodeSubLaneBuffer, DynamicBuffer<ConnectedEdge> connectedEdgeBuffer, BufferLookup<SubLane> subLaneLookup, ComponentLookup<Lane> laneLookup, ComponentLookup<PedestrianLane> pedestrianLaneLookup)
    {
        NativeHashMap<Entity, LaneConnection> laneConnectionMap = new NativeHashMap<Entity, LaneConnection>(16, allocator);
        foreach (SubLane nodeSubLane in nodeSubLaneBuffer)
        {
            LaneConnection laneConnection = new LaneConnection();
            if (laneLookup.TryGetComponent(nodeSubLane.m_SubLane, out Lane nodeLane))
            {
                foreach (ConnectedEdge connectedEdge in connectedEdgeBuffer)
                {
                    subLaneLookup.TryGetBuffer(connectedEdge.m_Edge, out DynamicBuffer<SubLane> edgeSubLaneBuffer);
                    foreach (SubLane edgeSubLane in edgeSubLaneBuffer)
                    {
                        if (laneLookup.TryGetComponent(edgeSubLane.m_SubLane, out Lane edgeLane))
                        {
                            if (nodeLane.m_StartNode.Equals(edgeLane.m_EndNode))
                            {
                                laneConnection.m_SourceEdge = connectedEdge.m_Edge;
                                laneConnection.m_SourceSubLane = edgeSubLane.m_SubLane;
                            }
                            else if (nodeLane.m_StartNode.Equals(edgeLane.m_StartNode))
                            {
                                laneConnection.m_SourceEdge = connectedEdge.m_Edge;
                                laneConnection.m_SourceSubLane = edgeSubLane.m_SubLane;
                            }
                            if (nodeLane.m_EndNode.Equals(edgeLane.m_StartNode))
                            {
                                laneConnection.m_DestEdge = connectedEdge.m_Edge;
                                laneConnection.m_DestSubLane = edgeSubLane.m_SubLane;
                            }
                            else if (nodeLane.m_EndNode.Equals(edgeLane.m_EndNode))
                            {
                                laneConnection.m_DestEdge = connectedEdge.m_Edge;
                                laneConnection.m_DestSubLane = edgeSubLane.m_SubLane;
                            }
                        }
                    }
                }
                // V443.24 (E2-Fix): Crosswalk-Flag der Node-Lane — gated NUR die Middle-Anker-Stufe unten. Die
                // Ketten-Stufe (Start==End2 / End==Start2) bleibt fuer alle Lane-Typen unveraendert.
                bool isCrosswalk = pedestrianLaneLookup.TryGetComponent(nodeSubLane.m_SubLane, out PedestrianLane nodePedestrianLane) && (nodePedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0;
                foreach (SubLane nodeSubLane2 in nodeSubLaneBuffer)
                {
                    if (laneConnection.m_SourceSubLane != Entity.Null && laneConnection.m_DestSubLane != Entity.Null)
                    {
                        break;
                    }
                    if (nodeSubLane2.m_SubLane == nodeSubLane.m_SubLane)
                    {
                        continue;
                    }
                    if (laneLookup.TryGetComponent(nodeSubLane2.m_SubLane, out Lane nodeLane2))
                    {
                        // Stufe 2 — KETTE: node-interne Segmente sind konsistent gerichtet verkettet (Vanilla setzt
                        // pathNode = endNode des Vorgaengers, Decomp LaneSystem.cs ~8292-8294), daher genau diese
                        // zwei Paarungen. Start==Start2 / End==End2 waeren FORKS (gemeinsamer Ausgangspunkt, z.B.
                        // zwei Side-Connections am selben Anker) — die Rekursion bekaeme die Geschwister-Lane statt
                        // des Zubringers als Quelle. Bewusst NICHT ergaenzt (V443.24-Pruefung).
                        if (nodeLane.m_StartNode.Equals(nodeLane2.m_EndNode) && laneConnection.m_SourceSubLane == Entity.Null)
                        {
                            laneConnection.m_SourceSubLane = nodeSubLane2.m_SubLane;
                        }
                        if (nodeLane.m_EndNode.Equals(nodeLane2.m_StartNode) && laneConnection.m_DestSubLane == Entity.Null)
                        {
                            laneConnection.m_DestSubLane = nodeSubLane2.m_SubLane;
                        }
                        // V443.24 (E2-Fix, Zessons-Diagnose Node=258824/1581839): Stufe 3 — MIDDLE-ANKER.
                        // Crosswalks auf 2-Arm-Nodes (Continuation-Node ohne Intersection-Flag) laufen in Vanilla
                        // ueber den flag7-Pfad (Decomp LaneSystem.cs ~8107-8147 + ~8264-8274): BEIDE Enden bekommen
                        // PathNode(node, MiddleNode-Index einer Sidewalk-Lane, curvePos) — dasselbe Anker-Muster wie
                        // Side-Connections (new PathNode(middleNode, t), ~8347). Die Sidewalk-Lane traegt den Index
                        // NUR in m_MiddleNode (ohne curvePos); ihre Start/End sind Edge-PathNodes. PathNode.Equals
                        // vergleicht den vollen 64-Bit-Key inkl. curvePos (Decomp Game.Pathfind/PathNode.cs:62) =>
                        // KEINE Start/End-Paarung konnte matchen — auch Start==Start2/End==End2 nicht (Hypothese
                        // am Decomp widerlegt). Folge: Source/Dest=Null trotz korrekter Flags => kein Panel-Icon,
                        // sourceEdge=Null in CustomPhaseProcessor => keine Ped-Phase (Crosswalk dauergruen).
                        // Fix: Anker gegen m_MiddleNode per EqualsIgnoreCurvePos (PathNode.cs:67 — Vanillas eigener
                        // Vergleich fuer Middle-Einstiege). Die Rekursion in GetLaneConnectionFromNodeSubLane liefert
                        // dann Sidewalk.SourceEdge bzw. Sidewalk.DestEdge; Standardfall beidseitiger Gehweg: Start-
                        // Anker haengt an Sidewalk A->B, End-Anker an Sidewalk B->A => Source=Dest=A => EIN Icon.
                        // NUR Crosswalks: Car-"MiddleConnection"-Lanes tragen ebenfalls Node-Middle-Anker (Decomp
                        // ~3431/3436, m_TargetNode = lane.m_MiddleNode ~7316) und haben LaneSignal an Ampeln — eine
                        // generische Stufe wuerde SetupNonOverlapLanes (SourceSubLane==SourceSubLane, heute Null==Null)
                        // fuer sie veraendern. Side-Connection-Ped-Lanes (auch Middle-Anker) haben keinen Konsumenten
                        // ihrer Edge-Zuordnung => bewusst nicht erweitert (kleinste sichere Variante).
                        // Frische Node-PathNodes (nodeLaneIndex++) sind nie zugleich ein m_MiddleNode-Index, Edge-
                        // Anker haben einen anderen Owner => kein Falsch-Positiv moeglich.
                        if (isCrosswalk)
                        {
                            if (laneConnection.m_SourceSubLane == Entity.Null && nodeLane.m_StartNode.EqualsIgnoreCurvePos(nodeLane2.m_MiddleNode))
                            {
                                laneConnection.m_SourceSubLane = nodeSubLane2.m_SubLane;
                            }
                            if (laneConnection.m_DestSubLane == Entity.Null && nodeLane.m_EndNode.EqualsIgnoreCurvePos(nodeLane2.m_MiddleNode))
                            {
                                laneConnection.m_DestSubLane = nodeSubLane2.m_SubLane;
                            }
                        }
                    }
                }
            }
            laneConnectionMap[nodeSubLane.m_SubLane] = laneConnection;
        }
        return laneConnectionMap;
    }

    public static float3 GetEdgePosition(Entity nodeEntity, Entity edgeEntity, ComponentLookup<Edge> edgeLookup, ComponentLookup<EdgeGeometry> edgeGeometryLookup)
    {
        float3 position = default;
        edgeLookup.TryGetComponent(edgeEntity, out Edge edge);
        edgeGeometryLookup.TryGetComponent(edgeEntity, out EdgeGeometry edgeGeometry);
        if (edge.m_Start.Equals(nodeEntity))
        {
            position = (edgeGeometry.m_Start.m_Left.a + edgeGeometry.m_Start.m_Right.a) / 2;
        }
        else if (edge.m_End.Equals(nodeEntity))
        {
            position = (edgeGeometry.m_End.m_Left.d + edgeGeometry.m_End.m_Right.d) / 2;
        }
        return position;
    }

    public static float3 GetEdgePosition(ref InitializeTrafficLightsJob job, Entity nodeEntity, Entity edgeEntity)
    {
        return GetEdgePosition(nodeEntity, edgeEntity, job.m_ExtraTypeHandle.m_Edge, job.m_ExtraTypeHandle.m_EdgeGeometry);
    }

    public static float3 GetSubLanePosition(Entity subLane, ComponentLookup<Curve> curveLookup)
    {
        curveLookup.TryGetComponent(subLane, out Curve curve);
        return curve.m_Bezier.d;
    }

    public static LaneConnection GetLaneConnectionFromNodeSubLane(Entity nodeSubLaneEntity, NativeHashMap<Entity, LaneConnection> laneConnectionMap, bool recursive)
    {
        if (nodeSubLaneEntity == Entity.Null || !laneConnectionMap.ContainsKey(nodeSubLaneEntity))
        {
            return new LaneConnection();
        }
        LaneConnection laneConnection = laneConnectionMap[nodeSubLaneEntity];
        if (recursive)
        {
            if (laneConnection.m_SourceSubLane != Entity.Null)
            {
                int depth = 0;
                while (laneConnection.m_SourceEdge == Entity.Null)
                {
                    var nextLaneConnection = laneConnectionMap[laneConnection.m_SourceSubLane];
                    if (nextLaneConnection.m_SourceSubLane != Entity.Null)
                    {
                        laneConnection.m_SourceEdge = nextLaneConnection.m_SourceEdge;
                        laneConnection.m_SourceSubLane = nextLaneConnection.m_SourceSubLane;
                    }
                    else
                    {
                        break;
                    }
                    if (depth++ > 64)
                    {
                        break;
                    }
                }
            }
            if (laneConnection.m_DestSubLane != Entity.Null)
            {
                int depth = 0;
                while (laneConnection.m_DestEdge == Entity.Null)
                {
                    var nextLaneConnection = laneConnectionMap[laneConnection.m_DestSubLane];
                    if (nextLaneConnection.m_DestSubLane != Entity.Null)
                    {
                        laneConnection.m_DestEdge = nextLaneConnection.m_DestEdge;
                        laneConnection.m_DestSubLane = nextLaneConnection.m_DestSubLane;
                    }
                    else
                    {
                        break;
                    }
                    if (depth++ > 64)
                    {
                        break;
                    }
                }
            }
        }
        return laneConnection;
    }

    // V443.27 (E3-Fix): Track-Overlap-Check fuer Tram-Crosswalk-Erkennung.
    // Eine Ped-Lane mit Unsafe + Track-Overlap ist eine ECHTE Tram-Querung (nicht Ghost).
    // Formelquelle fuer alle UI-Gates (NodeUtils, Overlay, CountUnassigned).
    // V443.28: Die V443.27-Ausnahme "CSM:1576 (GC-1) bewusst NICHT geaendert — braeuchte
    // BufferLookup<LaneOverlap> im Burst-Job" ist AUFGEHOBEN (Zessons-Direktive: "selten gibt
    // es nicht"): der Simulation-ExtraTypeHandle traegt den Lookup jetzt, und alle drei
    // Burst-Gates (Panel-Icon, Ped-Signal, Prioritaet) laufen ueber IsConfigurableCrosswalk
    // (s.u.). Dieser Helfer bleibt der gemeinsame Baustein.
    public static bool HasTrackOverlapInline(Entity subLaneEntity, BufferLookup<LaneOverlap> laneOverlapLookup, ComponentLookup<TrackLane> trackLaneLookup)
    {
        if (!laneOverlapLookup.HasBuffer(subLaneEntity)) return false;
        var overlaps = laneOverlapLookup[subLaneEntity];
        for (int i = 0; i < overlaps.Length; i++)
        {
            if (trackLaneLookup.HasComponent(overlaps[i].m_Other)) return true;
        }
        return false;
    }

    // V443.28 (Crosswalk-Gate-Abschluss): EINE Formel-Quelle fuer die Frage "ist diese Ped-Lane ein
    // Crosswalk mit Signal-Anspruch (sichtbar, konfigurierbar, prioritaets-wirksam)?" — konsumiert von
    // GetEdgeInfoList (Panel-Icon), CustomPhaseProcessor (Ped-Signal-Zuweisung) und
    // CustomStateMachine.CalculatePriority (GC-1, Fussgaenger-Druck). Semantik, am Decomp belegt
    // (LaneSystem.cs:8616-8627 setzt Unsafe + hasSignals=false, wenn die Node-Composition des
    // Quell-Arms kein General.Crosswalk traegt; :8726-8736 vergibt/entfernt LaneSignal nur per hasSignals):
    //   Crosswalk && !Unsafe                 = regulaerer/User-Crosswalk (Vanilla vergibt LaneSignal)
    //   Crosswalk && Unsafe && Track-Overlap = Tram-Querung ueber reinen Gleis-Arm (Vanilla: kein Signal;
    //                                          TTE signalisiert sie seit V422.13 im CustomPhase-Modus)
    //   Crosswalk && Unsafe && kein Track    = entfernter Crosswalk (Ghost): unsichtbar, dauergruen
    //   kein Crosswalk-Flag                  = Gehweg-Lane (auch mit LaneSignal, z.B. Bahnuebergang)
    // Das Vorhandensein eines LaneSignal ist KEIN Kriterium: TTE fuegt es im CustomPhase-Modus
    // selbst auf jede Crosswalk-Lane (auch Ghosts, Maske MaxValue) — CustomPhaseProcessor Ped-Block.
    // Die managed UI-Gates (UISystem.Overlay.cs / UISystem.UIBindings.cs CountUnassignedLanes)
    // spiegeln dieselbe Semantik ueber HasTrackOverlapManaged (EntityManager-Kontext) —
    // eine Aenderung hier IMMER dort mitziehen.
    public static bool IsConfigurableCrosswalk(PedestrianLane pedestrianLane, Entity subLaneEntity, BufferLookup<LaneOverlap> laneOverlapLookup, ComponentLookup<TrackLane> trackLaneLookup)
    {
        if ((pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) == 0) return false;
        if ((pedestrianLane.m_Flags & PedestrianLaneFlags.Unsafe) == 0) return true;
        return HasTrackOverlapInline(subLaneEntity, laneOverlapLookup, trackLaneLookup);
    }

    public static bool IsCrossingStopLine(Entity nodeSubLaneEntity, Entity edgeEntity, ComponentLookup<Lane> laneLookup, BufferLookup<LaneOverlap> laneOverlapLookup, BufferLookup<SubLane> subLaneLookup)
    {
        if (laneOverlapLookup.TryGetBuffer(nodeSubLaneEntity, out DynamicBuffer<LaneOverlap> laneOverlapBuffer))
        {
            if (!subLaneLookup.TryGetBuffer(edgeEntity, out DynamicBuffer<SubLane> edgeSubLaneBuffer))
            {
                return false;
            }
            foreach (LaneOverlap laneOverlap in laneOverlapBuffer)
            {
                bool isStart = false;
                bool isEnd = false;
                foreach (SubLane edgeSubLane in edgeSubLaneBuffer)
                {
                    if (laneLookup.TryGetComponent(edgeSubLane.m_SubLane, out Lane edgeLane) && laneLookup.TryGetComponent(laneOverlap.m_Other, out Lane overlapLane))
                    {
                        if (overlapLane.m_StartNode.Equals(edgeLane.m_EndNode))
                        {
                            isStart = true;
                        }
                        else if (overlapLane.m_EndNode.Equals(edgeLane.m_StartNode))
                        {
                            isEnd = true;
                        }
                    }
                }
                if (isStart && !isEnd)
                {
                    return true;
                }
            }
        }
        return false;
    }

    public static bool IsCrossingStopLine(ref InitializeTrafficLightsJob job, Entity nodeSubLaneEntity, Entity edgeEntity)
    {
        return IsCrossingStopLine(nodeSubLaneEntity, edgeEntity, job.m_ExtraTypeHandle.m_Lane, job.m_Overlaps, job.m_ExtraTypeHandle.m_SubLane);
    }

    public static bool HasTrainTrack(NativeArray<EdgeInfo> edgeInfoArray)
    {
        foreach (var edgeInfo in edgeInfoArray)
        {
            if (edgeInfo.m_TrainTrackCount > 0)
            {
                return true;
            }
        }
        return false;
    }
}