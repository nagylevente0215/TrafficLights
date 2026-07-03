using System.Collections;
using System.Collections.Generic;
using System.Linq;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation;
using C2VM.TrafficToolEssentials.Utils;
using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Net;
using Game.UI;
using Newtonsoft.Json;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem : UISystemBase
{
    public static GetterValueBinding<string> m_MainPanelBinding { get; private set; }

    // V420.33: Separates Timer-Binding für 1x/Sek Updates
    public static GetterValueBinding<string> m_PhaseTimerBinding { get; private set; }

    private static GetterValueBinding<string> m_LocaleBinding;

    private GetterValueBinding<string> m_CityConfigurationBinding;

    private GetterValueBinding<Dictionary<string, UITypes.ScreenPoint>> m_ScreenPointBinding;

    private GetterValueBinding<Dictionary<Entity, NativeArray<NodeUtils.EdgeInfo>>> m_EdgeInfoBinding;

    private ValueBinding<int> m_ActiveEditingCustomPhaseIndexBinding;

    private ValueBinding<int> m_ActiveViewingCustomPhaseIndexBinding;

    internal ValueBinding<UITypes.ToolTooltipMessage[]> m_ToolTooltipMessageBinding;
    // === COPY/PASTE FEATURE ===
    private static List<CopiedPhaseData> m_PhaseClipboard = new List<CopiedPhaseData>();
    private ValueBinding<int> m_ClipboardCountBinding;
    // V422.27b: m_SourceEdgeCount entfernt (nie genutzt — Paste nutzt Math.Min pro Phase)

    // V420.17: History data cache to reduce GC pressure
    private float[] m_CachedHistoryData = System.Array.Empty<float>();
    private Entity m_CachedHistoryEntity = Entity.Null;
    private byte m_CachedHistoryWriteIndex = 0;
    private byte m_CachedHistoryCount = 0;

    // V420.30: EMA-Smoothing für UI-Stats (verhindert visuelles "Springen")
    private Entity m_StatsEmaEntity = Entity.Null;
    private float m_WaitingVehiclesEMA = 0f;
    private float m_OccupiedLanesEMA = 0f;
    private const float UI_STATS_EMA_ALPHA = 0.3f;  // ~2 Sekunden bis 90% Konvergenz bei 4 Updates/Sek

    /// <summary>
    /// V421.02: Reset all UIBindings caches for savegame hot reload.
    /// Called from OnGameLoadingComplete to prevent stale data from previous savegame.
    /// Entity references become invalid after load (Index+Version changes).
    /// </summary>
    public void ResetUIBindingsCaches()
    {
        // History cache — alte Entity-Referenz ungültig nach Load
        m_CachedHistoryEntity = Entity.Null;
        m_CachedHistoryData = System.Array.Empty<float>();
        m_CachedHistoryWriteIndex = 0;
        m_CachedHistoryCount = 0;

        // EMA stats cache — alte Entity-Referenz und akkumulierte Werte resetten
        m_StatsEmaEntity = Entity.Null;
        m_WaitingVehiclesEMA = 0f;
        m_OccupiedLanesEMA = 0f;

        Mod.LogDebug("[UIBindings] V421.02: Caches reset for savegame hot reload");
    }

    /// <summary>
    /// V420.17: Get history data with caching.
    /// Only allocates new array when entity changes or data is updated.
    /// </summary>
    private float[] GetCachedHistoryData(Entity entity, in PersistentTrafficHistory history)
    {
        bool cacheValid =
            entity == m_CachedHistoryEntity &&
            history.m_WriteIndex == m_CachedHistoryWriteIndex &&
            history.m_Count == m_CachedHistoryCount &&
            m_CachedHistoryData.Length == history.m_Count;

        if (cacheValid)
        {
            return m_CachedHistoryData;
        }

        m_CachedHistoryData = history.GetOrderedHistory();
        m_CachedHistoryEntity = entity;
        m_CachedHistoryWriteIndex = history.m_WriteIndex;
        m_CachedHistoryCount = history.m_Count;

        return m_CachedHistoryData;
    }

    private void AddUIBindings()
    {
        AddBinding(m_MainPanelBinding = new GetterValueBinding<string>("C2VM.TLE", "GetMainPanel", GetMainPanel));
        AddBinding(m_PhaseTimerBinding = new GetterValueBinding<string>("C2VM.TLE", "GetPhaseTimer", GetPhaseTimer));
        AddBinding(m_LocaleBinding = new GetterValueBinding<string>("C2VM.TLE", "GetLocale", GetLocale));
        AddBinding(m_CityConfigurationBinding = new GetterValueBinding<string>("C2VM.TLE", "GetCityConfiguration", GetCityConfiguration));
        AddBinding(m_ScreenPointBinding = new GetterValueBinding<Dictionary<string, UITypes.ScreenPoint>>("C2VM.TLE", "GetScreenPoint", GetScreenPoint, new DictionaryWriter<string, UITypes.ScreenPoint>(null, new ValueWriter<UITypes.ScreenPoint>()), new JsonWriter.FalseEqualityComparer<Dictionary<string, UITypes.ScreenPoint>>()));
        AddBinding(m_EdgeInfoBinding = new GetterValueBinding<Dictionary<Entity, NativeArray<NodeUtils.EdgeInfo>>>("C2VM.TLE", "GetEdgeInfo", GetEdgeInfo, new JsonWriter.EdgeInfoWriter(), new JsonWriter.FalseEqualityComparer<Dictionary<Entity, NativeArray<NodeUtils.EdgeInfo>>>()));
        AddBinding(m_ActiveEditingCustomPhaseIndexBinding = new ValueBinding<int>("C2VM.TLE", "GetActiveEditingCustomPhaseIndex", -1));
        AddBinding(m_ActiveViewingCustomPhaseIndexBinding = new ValueBinding<int>("C2VM.TLE", "GetActiveViewingCustomPhaseIndex", -1));
        AddBinding(m_ToolTooltipMessageBinding = new ValueBinding<UITypes.ToolTooltipMessage[]>("C2VM.TLE", "GetToolTooltipMessage", [], new ListWriter<UITypes.ToolTooltipMessage>(new ValueWriter<UITypes.ToolTooltipMessage>())));

        // V401.76: Game Load Counter Binding
        AddBinding(m_GameLoadedCounterBinding = new GetterValueBinding<int>(
            "C2VM.TLE",
            "tle.gameLoadedCounter",
            () => m_GameLoadedCounter
        ));

        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallMainPanelUpdatePattern", CallMainPanelUpdatePattern));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallMainPanelUpdateOption", CallMainPanelUpdateOption));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallMainPanelUpdateValue", CallMainPanelUpdateValue));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallMainPanelUpdatePosition", CallMainPanelUpdatePosition));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallMainPanelSave", CallMainPanelSave));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallLaneDirectionToolReset", CallLaneDirectionToolReset));

        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSetMainPanelState", CallSetMainPanelState));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallOpenGreenWave", CallOpenGreenWave));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallAddCustomPhase", CallAddCustomPhase));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallRemoveCustomPhase", CallRemoveCustomPhase));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSwapCustomPhase", CallSwapCustomPhase));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSetActiveCustomPhaseIndex", CallSetActiveCustomPhaseIndex));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallUpdateEdgeGroupMask", CallUpdateEdgeGroupMask));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallUpdateSubLaneGroupMask", CallUpdateSubLaneGroupMask));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallUpdateCustomPhaseData", CallUpdateCustomPhaseData));

        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallKeyPress", CallKeyPress));

        // Clipboard Bindings
        AddBinding(m_ClipboardCountBinding = new ValueBinding<int>("C2VM.TLE", "GetClipboardCount", 0));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallCopyPhases", CallCopyPhases));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallPastePhases", CallPastePhases));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallDeletePhases", CallDeletePhases));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallClearPhaseClipboard", CallClearPhaseClipboard));

        // Green Wave Sync Bindings
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallUpdateSyncSettings", CallUpdateSyncSettings));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSetPhaseMode", CallSetPhaseMode));  // V420.29
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallCreateSyncGroup", CallCreateSyncGroup));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallDeleteSyncGroup", CallDeleteSyncGroup));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallRenameSyncGroup", CallRenameSyncGroup));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSetGroupTimeWindows", CallSetGroupTimeWindows));
        
        // Green Wave Phase 2 - Intersection ordering
        // V422.28: CallMoveIntersectionUp/Down + CallSetIntersectionOffset entfernt (kein Frontend-Caller)
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallRemoveIntersectionFromGroup", CallRemoveIntersectionFromGroup));
        
        // Dashboard live updates
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "SetDashboardActive", (active) => { m_GreenWaveDashboardActive = active; }));

        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallAddWorldPosition", CallAddWorldPosition));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallRemoveWorldPosition", CallRemoveWorldPosition));

        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallOpenBrowser", CallOpenBrowser));

        AddBinding(new TriggerBinding<int>("C2VM.TLE", "SetDebugDisplayGroup", (group) => { m_DebugDisplayGroup = group; RedrawGizmo(); }));

        // V426.51: Camera-Navigation zur Kreuzung
        AddBinding(new TriggerBinding<Entity>("C2VM.TLE", "NavigateToIntersection", NavigateToIntersection));

        // V426.53: Kreuzungs-Nickname setzen (Format: "entityIndex|label")
        AddBinding(new TriggerBinding<string>("C2VM.TLE", "SetIntersectionLabel", SetIntersectionLabel));
    }

    // V426.51: Bewegt Kamera zur übergebenen Entity via OrbitCameraController
    private void NavigateToIntersection(Entity entity)
    {
        try
        {
            if (entity == Entity.Null || !EntityManager.Exists(entity))
                return;

            var orbitController = m_CameraUpdateSystem.orbitCameraController;
            if (orbitController == null || m_CameraUpdateSystem.activeCameraController == null)
                return;

            orbitController.followedEntity = entity;
            orbitController.TryMatchPosition(m_CameraUpdateSystem.activeCameraController);
            m_CameraUpdateSystem.activeCameraController = orbitController;
        }
        catch (System.Exception ex)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[NavigateToIntersection] Failed for entity {entity.Index}: {ex.Message}"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }

    // V426.53: Kreuzungs-Nickname setzen/entfernen (Pattern: TransitOps.SetCustomLineNumber)
    private void SetIntersectionLabel(string data)
    {
        try
        {
            int separatorIndex = data.IndexOf('|');
            if (separatorIndex < 1) return;

            string indexStr = data.Substring(0, separatorIndex);
            string label = data.Substring(separatorIndex + 1);

            if (!int.TryParse(indexStr, out int entityIndex)) return;

            // Find entity by index from IO query
            using var entities = m_IntersectionOverviewQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
            Entity target = Entity.Null;
            foreach (var e in entities)
            {
                if (e.Index == entityIndex) { target = e; break; }
            }

            if (target == Entity.Null || !EntityManager.Exists(target)) return;

            string trimmed = label?.Trim() ?? "";

            // V426.53: Guard against FixedString64Bytes overflow (max 61 UTF-8 bytes)
            while (trimmed.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(trimmed) > 61)
                trimmed = trimmed.Substring(0, trimmed.Length - 1);

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                // Leer → Component entfernen
                if (EntityManager.HasComponent<IntersectionCustomLabel>(target))
                    EntityManager.RemoveComponent<IntersectionCustomLabel>(target);
            }
            else
            {
                // Setzen oder aktualisieren
                var comp = new IntersectionCustomLabel(trimmed);
                if (EntityManager.HasComponent<IntersectionCustomLabel>(target))
                    EntityManager.SetComponentData(target, comp);
                else
                    EntityManager.AddComponentData(target, comp);
            }

            // V426.80: Sofortiger IO-Binding Refresh nach Name-Änderung.
            // Ohne das wartet das Frontend bis zu 5s (300-Frame-Zyklus) auf die neue JSON.
            // Bei pausiertem Spiel kommt das Update OHNE diesen Fix NIE (frameIndex-Gate).
            m_IntersectionOverviewBinding?.Update();
        }
        catch (System.Exception ex)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SetIntersectionLabel] Error: {ex.Message}"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }
    }

    protected string GetMainPanel()
    {
        // Prepare sync data
        object syncSettings = null;
        object[] syncGroups = null;
        
        // V420.73.3: syncSettings auch im Main State liefern (für GreenWavePanel)
        if ((m_MainPanelState == MainPanelState.CustomPhase || m_MainPanelState == MainPanelState.Main) && m_SelectedEntity != Entity.Null)
        {
            // V402.3.1 RS-C1: Guard gegen geloeschte Entity (nach Zone-Deletion oder Save/Load)
            if (!EntityManager.Exists(m_SelectedEntity))
            {
                m_SelectedEntity = Entity.Null;
                return "{}";
            }

            // Safety: only proceed if entity has CustomTrafficLights
            if (EntityManager.TryGetComponent(m_SelectedEntity, out CustomTrafficLights ctl))
            {
                // Get total cycle duration from phases
                uint totalCycleDuration = 0;
                if (EntityManager.TryGetBuffer(m_SelectedEntity, true, out DynamicBuffer<CustomPhaseData> phaseBuffer))
                {
                    for (int i = 0; i < phaseBuffer.Length; i++)
                    {
                        totalCycleDuration += (uint)((phaseBuffer[i].m_MinimumDuration + phaseBuffer[i].m_MaximumDuration) / 2);
                    }
                }
                
                // Build phase info for dropdown
                int phaseCount = 0;
                if (EntityManager.TryGetBuffer(m_SelectedEntity, true, out DynamicBuffer<CustomPhaseData> phaseBufferForCount))
                {
                    phaseCount = phaseBufferForCount.Length;
                }
                
                syncSettings = new
                {
                    syncGroupId = ctl.m_SyncGroupId,
                    useSyncedCycle = ctl.m_UseSyncedCycle,
                    cycleOffsetSeconds = ctl.m_CycleOffsetSeconds,
                    syncPhaseIndex = ctl.m_SyncPhaseIndex,
                    totalCycleDuration = totalCycleDuration,
                    phaseCount = phaseCount,
                    selectedEntityIndex = m_SelectedEntity.Index,  // Node ID for UI display
                    useSequentialPhases = ctl.m_UseSequentialPhases
                };
                
                // Get all sync groups (with safety check)
                if (m_SyncGroupSystem != null)
                {
                    // Ensure groups are loaded from file (fixes groups not showing after game load)
                    m_SyncGroupSystem.EnsureGroupsLoaded();
                    
                    // V199.3: Use try-finally to ALWAYS dispose NativeArray
                    Unity.Collections.NativeArray<SyncGroup> groups = default;
                    try
                    {
                        groups = m_SyncGroupSystem.GetAllGroups(Allocator.Temp);
                        syncGroups = new object[groups.Length];
                        for (int i = 0; i < groups.Length; i++)
                        {
                        // Get intersection details for this group
                        var intersections = m_SyncGroupSystem.GetIntersectionsInGroup(groups[i].m_GroupId);
                        var intersectionData = new object[intersections.Count];
                        
                        // V211: Find reference offset for relative calculation
                        // Reference is the first after sorting (lowest offset)
                        ushort referenceOffset = 0;
                        for (int j = 0; j < intersections.Count; j++)
                        {
                            if (intersections[j].IsReference)
                            {
                                referenceOffset = intersections[j].CycleOffset;
                                break;
                            }
                        }
                        
                        for (int j = 0; j < intersections.Count; j++)
                        {
                            // Get edge statistics for this intersection
                            int edgeCount = 0;
                            int totalLanes = 0;
                            int leftLanes = 0;
                            int straightLanes = 0;
                            int rightLanes = 0;
                            int pedestrianLanes = 0;
                            
                            // V199.3: Use try-finally to ALWAYS dispose NativeList, even on exception
                            Unity.Collections.NativeList<NodeUtils.EdgeInfo> edgeInfoList = default;
                            try
                            {
                                edgeInfoList = NodeUtils.GetEdgeInfoList(Allocator.Temp, intersections[j].Entity, this);
                                edgeCount = edgeInfoList.Length;
                                for (int e = 0; e < edgeInfoList.Length; e++)
                                {
                                    var edge = edgeInfoList[e];
                                    leftLanes += edge.m_CarLaneLeftCount + edge.m_PublicCarLaneLeftCount;
                                    straightLanes += edge.m_CarLaneStraightCount + edge.m_PublicCarLaneStraightCount;
                                    rightLanes += edge.m_CarLaneRightCount + edge.m_PublicCarLaneRightCount;
                                    pedestrianLanes += edge.m_PedestrianLaneStopLineCount;
                                }
                                totalLanes = leftLanes + straightLanes + rightLanes;
                            }
                            catch { /* Ignore errors, use defaults */ }
                            finally
                            {
                                // V206: CRITICAL FIX - Use NodeUtils.Dispose to also dispose inner m_SubLaneInfoList
                                // edgeInfoList.Dispose() only disposes the list, not the nested SubLaneInfoLists!
                                if (edgeInfoList.IsCreated)
                                    NodeUtils.Dispose(edgeInfoList);
                            }
                            
                            // V211: Calculate RELATIVE offset (my offset - reference offset)
                            // This matches what the backend actually does:
                            // - Reference: 0s (goes immediately)
                            // - Others: (their offset - reference offset) = actual wait time
                            ushort absOffset = intersections[j].CycleOffset;
                            int relativeOffset = absOffset - referenceOffset;
                            if (relativeOffset < 0) relativeOffset = 0; // Shouldn't happen, but safety
                            
                            intersectionData[j] = new
                            {
                                index = intersections[j].Index,
                                entity = intersections[j].Entity.Index,  // Entity index for backend calls
                                offset = relativeOffset,  // V211: RELATIVE offset (what they actually wait)
                                syncPhase = intersections[j].SyncPhaseIndex,
                                isSynced = intersections[j].UseSyncedCycle,
                                cycleDuration = intersections[j].TotalCycleDuration,
                                phaseCount = intersections[j].PhaseCount,
                                progress = intersections[j].CurrentPhaseProgress,
                                currentPhase = intersections[j].CurrentPhaseIndex,
                                isSyncPhaseActive = intersections[j].IsSyncPhaseActive,
                                isWaiting = intersections[j].IsWaiting,  // V421.00
                                isReference = intersections[j].IsReference,
                                position = intersections[j].Position,
                                // Extended stats (V15)
                                edgeCount = edgeCount,
                                totalLanes = totalLanes,
                                leftLanes = leftLanes,
                                straightLanes = straightLanes,
                                rightLanes = rightLanes,
                                pedestrianLanes = pedestrianLanes
                            };
                        }
                        
                        syncGroups[i] = new
                        {
                            groupId = groups[i].m_GroupId,
                            groupName = groups[i].GetName(),
                            baseCycleDuration = groups[i].m_BaseCycleDuration,
                            intersectionCount = m_SyncGroupSystem.CountIntersectionsInGroup(groups[i].m_GroupId),
                            groupTimer = groups[i].m_GroupTimer,
                            intersections = intersectionData,
                            // Time window settings
                            alwaysActive = groups[i].m_AlwaysActive,
                            timeWindow1Start = groups[i].m_TimeWindow1Start,
                            timeWindow1End = groups[i].m_TimeWindow1End,
                            timeWindow2Start = groups[i].m_TimeWindow2Start,
                            timeWindow2End = groups[i].m_TimeWindow2End,
                            timeWindow3Start = groups[i].m_TimeWindow3Start,
                            timeWindow3End = groups[i].m_TimeWindow3End,
                            // V426.91 (C-9): Cycle-Diff-Warnung ans Frontend durchreichen.
                            // HasCycleWarnings (nicht HasGroupWarnings) — der Banner zeigt gezielt
                            // den >10% Zyklus-Mismatch, nicht die Phase-Count-Warnung (andere Semantik).
                            hasWarning = m_SyncGroupSystem.HasCycleWarnings(groups[i].m_GroupId)
                        };
                    }
                    }
                    finally
                    {
                        if (groups.IsCreated)
                            groups.Dispose();
                    }
                }
            }
        }
        
        var menu = new
        {
            title = Mod.IsCanary() ? "TLE Canary" : "Traffic Tool Essentials",
            image = "",  // Icon wird im Frontend definiert
            position = m_MainPanelPosition,
            showPanel = m_MainPanelState != MainPanelState.Hidden,
            showFloatingButton = true,
            state = m_MainPanelState,
            items = new ArrayList(),
            syncSettings = syncSettings,
            syncGroups = syncGroups
        };
        if (m_MainPanelState == MainPanelState.Main && m_SelectedEntity != Entity.Null)
        {
            // V402.3.1 RS-C2: Guard gegen geloeschte Entity (Main state Pfad)
            if (!EntityManager.Exists(m_SelectedEntity))
            {
                m_SelectedEntity = Entity.Null;
                return "{}";
            }

            // V170: Title moved below TrafficSummary, before dropdown
            
            // V138: Traffic Summary with corrected lane counting
            // V163: Improved to distinguish physical lanes vs directions
            // V164: Count UNIQUE SubLane entities for true physical lane count
            // V165: Only count CAR lanes, exclude pedestrian and other lane types
            {
                int totalDirections = 0;      // Fahrrichtungen (Links+Geradeaus+Rechts)
                int totalPhysicalLanes = 0;   // Actual physical incoming CAR lanes only
                int approaches = 0;
                float totalCarFlow = 0f;
                int totalOccupiedLanes = 0;   // V420.28: Sum of occupied lanes across all phases
                int occupiedPedestrianLanes = 0;
                bool hasFlowData = false;
                int incomingVehicles = 0;  // V420.28: Count ALL vehicles on incoming lanes (approach roads)
                
                // Count lanes from EdgeInfo - only unique CAR lane entities
                if (m_EdgeInfoDictionary.TryGetValue(m_SelectedEntity, out var edgeInfoArray))
                {
                    approaches = edgeInfoArray.Length;
                    var uniqueCarLanes = new System.Collections.Generic.HashSet<Entity>();
                    var occupiedCarLanes = new System.Collections.Generic.HashSet<Entity>();  // V420.28.4

                    // V179: Update TypeHandle for LaneObject access
                    m_TypeHandle.Update(this);
                    
                    foreach (var edgeInfo in edgeInfoArray)
                    {
                        totalDirections += edgeInfo.m_CarLaneLeftCount + 
                                           edgeInfo.m_CarLaneStraightCount + 
                                           edgeInfo.m_CarLaneRightCount;
                        
                        // V179: Count vehicles on the INCOMING edge lanes (not node sublanes)
                        // Get sublanes of the edge (road segment), not the node (intersection)
                        if (m_TypeHandle.m_SubLane.TryGetBuffer(edgeInfo.m_Edge, out var edgeSubLanes))
                        {
                            // V180: Determine if this edge connects at Start or End to our intersection
                            bool edgeEndsAtIntersection = false;
                            if (m_TypeHandle.m_Edge.TryGetComponent(edgeInfo.m_Edge, out var edge))
                            {
                                // Edge.m_End is the node at the end of the edge
                                edgeEndsAtIntersection = edge.m_End.Equals(m_SelectedEntity);
                            }
                            
                            foreach (var edgeSubLane in edgeSubLanes)
                            {
                                // Only count car lanes
                                if (!m_TypeHandle.m_CarLane.HasComponent(edgeSubLane.m_SubLane))
                                    continue;
                                
                                // Skip master lanes
                                if (m_TypeHandle.m_MasterLane.HasComponent(edgeSubLane.m_SubLane))
                                    continue;
                                
                                // V180: Use CarLane flags to determine direction
                                // CarLaneFlags.Invert means the lane goes opposite to edge direction
                                if (m_TypeHandle.m_CarLane.TryGetComponent(edgeSubLane.m_SubLane, out var carLane))
                                {
                                    bool laneGoesForward = (carLane.m_Flags & Game.Net.CarLaneFlags.Invert) == 0;
                                    // If intersection at edge.m_End: forward lanes are incoming
                                    // If intersection at edge.m_Start: inverted lanes are incoming
                                    bool isIncomingLane = edgeEndsAtIntersection ? laneGoesForward : !laneGoesForward;
                                    
                                    if (!isIncomingLane)
                                        continue; // Skip outgoing lanes
                                }
                                
                                // Count vehicles (LaneObjects) on this lane
                                // V181: Filter out trailers (they have a Controller component)
                                if (m_TypeHandle.m_LaneObject.TryGetBuffer(edgeSubLane.m_SubLane, out var laneObjects))
                                {
                                    bool hasVehicle = false;  // V420.28.4
                                    foreach (var laneObj in laneObjects)
                                    {
                                        // V181: Skip trailers - they have a Controller pointing to the truck
                                        if (m_TypeHandle.m_Controller.HasComponent(laneObj.m_LaneObject))
                                            continue;

                                        incomingVehicles++;
                                        hasVehicle = true;  // V420.28.4
                                    }
                                    // V420.28.4: Track which lanes have at least one vehicle
                                    if (hasVehicle)
                                    {
                                        occupiedCarLanes.Add(edgeSubLane.m_SubLane);
                                    }
                                }
                            }
                        }
                        
                        foreach (var subLane in edgeInfo.m_SubLaneInfoList)
                        {
                            int carDirections = subLane.m_CarLaneLeftCount + 
                                               subLane.m_CarLaneStraightCount + 
                                               subLane.m_CarLaneRightCount +
                                               subLane.m_CarLaneUTurnCount;
                            
                            if (carDirections > 0)
                            {
                                uniqueCarLanes.Add(subLane.m_SubLane);
                            }
                        }
                    }
                    
                    totalPhysicalLanes = uniqueCarLanes.Count;

                    // V420.28.4: Count how many physical lanes have vehicles
                    foreach (var lane in uniqueCarLanes)
                    {
                        if (occupiedCarLanes.Contains(lane))
                        {
                            totalOccupiedLanes++;
                        }
                    }
                }

                // V420.28.4: totalOccupiedLanes now calculated from LaneObjects above
                // Previously took MAX which undercounted when vehicles are spread across different phases
                // V420.28.4: totalOccupiedLanes already set from occupiedCarLanes above
                if (EntityManager.TryGetBuffer(m_SelectedEntity, true, out DynamicBuffer<CustomPhaseData> phaseDataBuffer) && phaseDataBuffer.Length > 0)
                {
                    int maxPedOccupied = 0;
                    for (int i = 0; i < phaseDataBuffer.Length; i++)
                    {
                        var phase = phaseDataBuffer[i];
                        totalCarFlow += phase.m_CarFlow.x;

                        if (phase.m_PedestrianLaneOccupied > maxPedOccupied)
                            maxPedOccupied = phase.m_PedestrianLaneOccupied;
                    }
                    // totalOccupiedLanes already set from occupiedCarLanes above
                    occupiedPedestrianLanes = maxPedOccupied;
                    hasFlowData = totalCarFlow > 0.1f;
                }
                
                // V163: Use physical lanes for VPH estimation
                float vehiclesPerHour;
                
                float basePerLane = 80f;
                float baseEstimate = totalPhysicalLanes * basePerLane;
                
                // V163: Occupancy ratio based on physical incoming lanes
                float occupancyRatio = totalPhysicalLanes > 0 
                    ? (float)totalOccupiedLanes / totalPhysicalLanes 
                    : 0f;
                occupancyRatio = System.Math.Min(occupancyRatio, 1.0f); // Cap at 100%
                
                // Occupancy factor: scales from 0.5 (empty) to 1.5 (full)
                float occupancyFactor = 0.5f + occupancyRatio;  // Range: 0.5 - 1.5
                
                // Approach adjustment: 3-way intersections have ~75% of 4-way throughput
                float approachFactor = approaches switch
                {
                    2 => 0.5f,   // T-junction
                    3 => 0.75f,  // 3-way
                    4 => 1.0f,   // Standard 4-way
                    _ => 0.9f    // 5+ way - complex, slightly less efficient
                };
                
                vehiclesPerHour = baseEstimate * occupancyFactor * approachFactor;
                
                // V156: For the history chart, use the estimated VPH directly
                float currentVPH = vehiclesPerHour;
                
                // V156: Read history data from ECS component (now using real vehicle counts!)
                float[] historyData = System.Array.Empty<float>();
                bool hasLiveVPH = false;
                // V420.28: incomingVehicles counted above from edge lanes directly
                if (EntityManager.TryGetComponent<PersistentTrafficHistory>(m_SelectedEntity, out var flowHistory))
                {
                    // V420.17: Use cached history to reduce GC pressure
                    historyData = GetCachedHistoryData(m_SelectedEntity, in flowHistory);
                    // V156: Use live VPH from real vehicle counting
                    if (flowHistory.m_CurrentVPH > 0)
                    {
                        currentVPH = flowHistory.m_CurrentVPH;
                        hasLiveVPH = true;
                    }
                }

                // V426.04: Compute 24h rolling max for data-driven flow status
                float maxObservedVPH = 0;
                for (int i = 0; i < historyData.Length; i++)
                    maxObservedVPH = System.Math.Max(maxObservedVPH, historyData[i]);

                // V426.04: Data-driven flow status (no hardcoded capacity)
                // Primary: VPH utilization vs observed 24h maximum (self-calibrating per intersection)
                // V426.18: Flow Status — max(VPH-Auslastung, Occupancy×0.8)
                // VPH-Ratio: Durchsatz relativ zum 24h-Peak (selbst-kalibrierend)
                // Occupancy×0.8: Spurbelegung als Korrektiv (gedämpft, vermeidet Überempfindlichkeit)
                // max(): Der stärkere Indikator gewinnt
                string flowStatus = "low";
                float utilizationRatio = (maxObservedVPH > 0 && currentVPH > 0)
                    ? currentVPH / maxObservedVPH
                    : 0f;
                float adjustedOccupancy = occupancyRatio * 0.8f;
                float effectiveRatio = System.Math.Max(utilizationRatio, adjustedOccupancy);

                if (effectiveRatio > 0.7f)
                    flowStatus = "high";
                else if (effectiveRatio > 0.4f)
                    flowStatus = "medium";

                // V147: Check if CustomPhase mode is active
                bool isCustomPhase = m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase;

                // V420.15: Get current phase statistics if CustomPhase is active
                int currentPhaseIndex = -1;
                int phaseCount = 0;
                uint phaseTimer = 0;
                float phaseTargetDuration = 0;
                ushort phaseMinDuration = 0;
                ushort phaseMaxDuration = 0;
                int phasePriority = 0;
                ushort phaseTurnsSinceLastRun = 0;
                ushort phaseCarLaneOccupied = 0;
                ushort phasePublicCarLaneOccupied = 0;
                ushort phaseTrackLaneOccupied = 0;
                ushort phasePedestrianLaneOccupied = 0;
                float phaseCarFlow = 0;
                float phaseWeightedWaiting = 0;

                // V420.19: Declare outside for reuse in customPhases array
                DynamicBuffer<CustomPhaseData> phaseStatsBuffer = default;
                TrafficLights trafficLightsComp = default;
                bool hasPhaseBuffer = isCustomPhase &&
                    EntityManager.TryGetComponent<TrafficLights>(m_SelectedEntity, out trafficLightsComp) &&
                    EntityManager.TryGetBuffer(m_SelectedEntity, true, out phaseStatsBuffer) &&
                    phaseStatsBuffer.Length > 0;

                if (hasPhaseBuffer)
                {
                    phaseCount = phaseStatsBuffer.Length;
                    int activePhaseIdx = trafficLightsComp.m_CurrentSignalGroup - 1;
                    if (activePhaseIdx >= 0 && activePhaseIdx < phaseStatsBuffer.Length)
                    {
                        currentPhaseIndex = activePhaseIdx;
                        var currentPhase = phaseStatsBuffer[activePhaseIdx];
                        phaseTimer = m_CustomTrafficLights.m_Timer;
                        phaseTargetDuration = currentPhase.m_TargetDuration;
                        phaseMinDuration = currentPhase.m_MinimumDuration;
                        phaseMaxDuration = currentPhase.m_MaximumDuration;
                        phasePriority = currentPhase.m_Priority;
                        phaseTurnsSinceLastRun = currentPhase.m_TurnsSinceLastRun;
                        phaseCarLaneOccupied = currentPhase.m_CarLaneOccupied;
                        phasePublicCarLaneOccupied = currentPhase.m_PublicCarLaneOccupied;
                        phaseTrackLaneOccupied = currentPhase.m_TrackLaneOccupied;
                        phasePedestrianLaneOccupied = currentPhase.m_PedestrianLaneOccupied;
                        phaseCarFlow = currentPhase.AverageCarFlow();
                        phaseWeightedWaiting = currentPhase.m_WeightedWaiting;
                    }
                }

                // V420.19: Collect ALL phases for editor tab (reuse buffer from above)
                UITypes.ItemCustomPhase[] customPhasesArray = null;
                if (hasPhaseBuffer)
                {
                    customPhasesArray = new UITypes.ItemCustomPhase[phaseStatsBuffer.Length];
                    for (int i = 0; i < phaseStatsBuffer.Length; i++)
                    {
                        var phase = phaseStatsBuffer[i];
                        customPhasesArray[i] = new UITypes.ItemCustomPhase
                        {
                            activeIndex = m_ActiveEditingCustomPhaseIndexBinding.value,
                            activeViewingIndex = m_ActiveViewingCustomPhaseIndexBinding.value,
                            currentSignalGroup = trafficLightsComp.m_CurrentSignalGroup,
                            manualSignalGroup = m_CustomTrafficLights.m_ManualSignalGroup,
                            index = i,
                            length = phaseStatsBuffer.Length,
                            timer = trafficLightsComp.m_CurrentSignalGroup == i + 1 ? m_CustomTrafficLights.m_Timer : 0,
                            turnsSinceLastRun = phase.m_TurnsSinceLastRun,
                            lowFlowTimer = phase.m_LowFlowTimer,
                            carFlow = phase.AverageCarFlow(),
                            carLaneOccupied = phase.m_CarLaneOccupied,
                            publicCarLaneOccupied = phase.m_PublicCarLaneOccupied,
                            trackLaneOccupied = phase.m_TrackLaneOccupied,
                            pedestrianLaneOccupied = phase.m_PedestrianLaneOccupied,
                            bicycleLaneOccupied = phase.m_BicycleLaneOccupied,
                            weightedWaiting = phase.m_WeightedWaiting,
                            targetDuration = phase.m_TargetDuration,
                            priority = phase.m_Priority,
                            minimumDuration = phase.m_MinimumDuration,
                            maximumDuration = phase.m_MaximumDuration,
                            targetDurationMultiplier = phase.m_TargetDurationMultiplier,
                            laneOccupiedMultiplier = phase.m_LaneOccupiedMultiplier,
                            intervalExponent = phase.m_IntervalExponent,
                            prioritiseTrack = (phase.m_Options & CustomPhaseData.Options.PrioritiseTrack) != 0,
                            prioritisePublicCar = (phase.m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0,
                            prioritisePedestrian = (phase.m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0,
                            prioritiseBicycle = (phase.m_Options & CustomPhaseData.Options.PrioritiseBicycle) != 0,
                            linkedWithNextPhase = (phase.m_Options & CustomPhaseData.Options.LinkedWithNextPhase) != 0,
                            endPhasePrematurely = (phase.m_Options & CustomPhaseData.Options.EndPhasePrematurely) != 0,
                        };
                    }
                }

                // V157: Use real VPH if available, otherwise fall back to estimate
                float displayVPH = hasLiveVPH ? currentVPH : vehiclesPerHour;

                // V420.30: EMA-Smoothing für stabile UI-Anzeige
                if (m_SelectedEntity != m_StatsEmaEntity)
                {
                    // Entity-Wechsel: Sofortige Initialisierung (kein langsames Einpendeln)
                    m_StatsEmaEntity = m_SelectedEntity;
                    m_WaitingVehiclesEMA = incomingVehicles;
                    m_OccupiedLanesEMA = totalOccupiedLanes;
                }
                else
                {
                    // Glättung: EMA mit alpha=0.3
                    m_WaitingVehiclesEMA = UI_STATS_EMA_ALPHA * incomingVehicles + (1f - UI_STATS_EMA_ALPHA) * m_WaitingVehiclesEMA;
                    m_OccupiedLanesEMA = UI_STATS_EMA_ALPHA * totalOccupiedLanes + (1f - UI_STATS_EMA_ALPHA) * m_OccupiedLanesEMA;
                }

                menu.items.Add(new UITypes.ItemTrafficSummary{
                    vehiclesPerHour = displayVPH,
                    vehiclesPerMinute = displayVPH / 60f,
                    incomingLanes = totalPhysicalLanes,
                    totalDirections = totalDirections,
                    approaches = approaches,
                    flowStatus = flowStatus,
                    occupiedLanes = (int)System.Math.Round(m_OccupiedLanesEMA),
                    occupiedPedestrianLanes = occupiedPedestrianLanes,
                    hasFlowData = historyData.Length > 0 || hasLiveVPH,
                    isCustomPhase = isCustomPhase,
                    currentVPH = currentVPH,
                    currentGameTime = m_TimeSystem?.normalizedTime ?? 0f,
                    waitingVehicles = (int)System.Math.Round(m_WaitingVehiclesEMA),
                    historyData = historyData,
                    // V420.15: Current Phase Stats
                    currentPhaseIndex = currentPhaseIndex,
                    phaseCount = phaseCount,
                    phaseTimer = phaseTimer,
                    phaseTargetDuration = phaseTargetDuration,
                    phaseMinDuration = phaseMinDuration,
                    phaseMaxDuration = phaseMaxDuration,
                    phasePriority = phasePriority,
                    phaseTurnsSinceLastRun = phaseTurnsSinceLastRun,
                    phaseCarLaneOccupied = phaseCarLaneOccupied,
                    phasePublicCarLaneOccupied = phasePublicCarLaneOccupied,
                    phaseTrackLaneOccupied = phaseTrackLaneOccupied,
                    phasePedestrianLaneOccupied = phasePedestrianLaneOccupied,
                    phaseCarFlow = phaseCarFlow,
                    phaseWeightedWaiting = phaseWeightedWaiting,
                    // V420.19: All phases for editor
                    customPhases = customPhasesArray,
                    // V420.29: Phase Mode Toggle
                    useSequentialPhases = m_CustomTrafficLights.m_UseSequentialPhases,
                    useSyncedCycle = m_CustomTrafficLights.m_UseSyncedCycle,
                    syncGroupId = m_CustomTrafficLights.m_SyncGroupId,
                    // V422.17: Anzahl unzugewiesener Lanes (GroupMask == 0)
                    unassignedLaneCount = CountUnassignedLanes(m_SelectedEntity),
                    // V426.02: Per-intersection UI state persistence
                    entityIndex = m_SelectedEntity.Index,
                    chartSmoothedDefault = Mod.m_Settings?.m_ChartSmoothedDefault ?? true,
                    sessionCounter = UISystem.m_SessionCounter,
                    // V426.71: Intersection label for panel header badge
                    intersectionLabel = EntityManager.TryGetComponent<IntersectionCustomLabel>(m_SelectedEntity, out var panelLabel)
                        ? panelLabel.GetLabel() ?? ""
                        : ""
                });
            }
            
            // V170: Title as label for dropdown (moved from top)
            menu.items.Add(new UITypes.ItemTitle{title = "TrafficSignal"});
            
            // V166: Phase mode dropdown instead of radio buttons
            var dropdownOptions = new System.Collections.Generic.List<UITypes.DropdownOption>();
            dropdownOptions.Add(new UITypes.DropdownOption { value = ((uint)CustomTrafficLights.Patterns.Vanilla).ToString(), label = "Vanilla" });
            
            // V426.87 (D-7): TryGetValue statt Indexer — kein KeyNotFoundException, falls der EdgeInfo-
            // Cache zwischen Selektion und Panel-Build geleert wurde (Load-Race). Fehlt der Eintrag,
            // werden nur die immer-gültigen Pattern (Vanilla/CustomPhase) angeboten.
            bool hasEdgeInfo = m_EdgeInfoDictionary.TryGetValue(m_SelectedEntity, out var selectedEdgeInfo);
            if (hasEdgeInfo && PredefinedPatternsProcessor.IsValidPattern(selectedEdgeInfo, CustomTrafficLights.Patterns.SplitPhasing))
            {
                dropdownOptions.Add(new UITypes.DropdownOption { value = ((uint)CustomTrafficLights.Patterns.SplitPhasing).ToString(), label = "SplitPhasing" });
            }
            if (hasEdgeInfo && PredefinedPatternsProcessor.IsValidPattern(selectedEdgeInfo, CustomTrafficLights.Patterns.ProtectedCentreTurn))
            {
                if (m_CityConfigurationSystem.leftHandTraffic)
                {
                    dropdownOptions.Add(new UITypes.DropdownOption { value = ((uint)CustomTrafficLights.Patterns.ProtectedCentreTurn).ToString(), label = "ProtectedRightTurns" });
                }
                else
                {
                    dropdownOptions.Add(new UITypes.DropdownOption { value = ((uint)CustomTrafficLights.Patterns.ProtectedCentreTurn).ToString(), label = "ProtectedLeftTurns" });
                }
            }
            dropdownOptions.Add(new UITypes.DropdownOption { value = ((uint)CustomTrafficLights.Patterns.CustomPhase).ToString(), label = "CustomPhase" });
            
            menu.items.Add(new UITypes.ItemDropdown {
                key = "pattern",
                selectedValue = ((uint)m_CustomTrafficLights.GetPattern() & 0xFFFF).ToString(),
                engineEventName = "C2VM.TLE.CallMainPanelUpdatePattern",
                options = dropdownOptions.ToArray()
            });
            
            // V172: Divider under dropdown for visual separation (3 sections: Traffic Summary | Phase Selection | Buttons)
            menu.items.Add(default(UITypes.ItemDivider));
            
            if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase)
            {
                menu.items.Add(new UITypes.ItemButton{label = "CustomPhaseEditor", key = "state", value = $"{(int)MainPanelState.CustomPhase}", engineEventName = "C2VM.TLE.CallSetMainPanelState"});
            }
            // Green Wave Button - always visible, but disabled if CustomPhase not active
            bool isCustomPhaseActive = m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase;
            menu.items.Add(new UITypes.ItemButton{
                label = "GreenWaveButton", 
                key = "greenwave", 
                value = isCustomPhaseActive ? "open" : "disabled", 
                engineEventName = "C2VM.TLE.CallOpenGreenWave"
            });
            
            if (m_CustomTrafficLights.GetPatternOnly() < CustomTrafficLights.Patterns.ModDefault && hasEdgeInfo && !NodeUtils.HasTrainTrack(selectedEdgeInfo))
            {
                menu.items.Add(default(UITypes.ItemDivider));
                menu.items.Add(new UITypes.ItemTitle{title = "Options"});
                menu.items.Add(UITypes.MainPanelItemOption("AllowTurningOnRed", (uint)CustomTrafficLights.Patterns.AlwaysGreenKerbsideTurn, (uint)m_CustomTrafficLights.GetPattern()));
                if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.Vanilla)
                {
                    menu.items.Add(UITypes.MainPanelItemOption("GiveWayToOncomingVehicles", (uint)CustomTrafficLights.Patterns.CentreTurnGiveWay, (uint)m_CustomTrafficLights.GetPattern()));
                }
                menu.items.Add(UITypes.MainPanelItemOption("ExclusivePedestrianPhase", (uint)CustomTrafficLights.Patterns.ExclusivePedestrian, (uint)m_CustomTrafficLights.GetPattern()));
                if (((uint)m_CustomTrafficLights.GetPattern() & (uint)CustomTrafficLights.Patterns.ExclusivePedestrian) != 0)
                {
                    menu.items.Add(default(UITypes.ItemDivider));
                    menu.items.Add(new UITypes.ItemTitle{title = "Adjustments"});
                    menu.items.Add(new UITypes.ItemRange
                    {
                        key = "CustomPedestrianDurationMultiplier",
                        label = "CustomPedestrianDurationMultiplier",
                        valuePrefix = "",
                        valueSuffix = "CustomPedestrianDurationMultiplierSuffix",
                        min = 0.5f,
                        max = 10,
                        step = 0.5f,
                        defaultValue = 1f,
                        enableTextField = false,
                        value = m_CustomTrafficLights.m_PedestrianPhaseDurationMultiplier,
                        engineEventName = "C2VM.TLE.CallMainPanelUpdateValue"
                    });
                }
            }
            menu.items.Add(default(UITypes.ItemDivider));
            if (EntityManager.HasBuffer<C2VM.CommonLibraries.LaneSystem.CustomLaneDirection>(m_SelectedEntity))
            {
                menu.items.Add(new UITypes.ItemTitle{title = "LaneDirectionTool"});
                menu.items.Add(new UITypes.ItemButton{label = "Reset", key = "status", value = "0", engineEventName = "C2VM.TLE.CallLaneDirectionToolReset"});
                menu.items.Add(default(UITypes.ItemDivider));
            }
            menu.items.Add(new UITypes.ItemButton{label = "Save", key = "save", value = "1", engineEventName = "C2VM.TLE.CallMainPanelSave"});
            if (m_ShowNotificationUnsaved)
            {
                menu.items.Add(default(UITypes.ItemDivider));
                menu.items.Add(new UITypes.ItemNotification{label = "PleaseSave", notificationType = "warning"});
            }
        }
        else if (m_MainPanelState == MainPanelState.CustomPhase)
        {
            DynamicBuffer<CustomPhaseData> customPhaseDataBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, true, out customPhaseDataBuffer))
            {
                customPhaseDataBuffer = EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
            }
            EntityManager.TryGetComponent(m_SelectedEntity, out TrafficLights trafficLights);
            EntityManager.TryGetComponent(m_SelectedEntity, out CustomTrafficLights customTrafficLights);
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                menu.items.Add(new UITypes.ItemCustomPhase
                {
                    activeIndex = m_ActiveEditingCustomPhaseIndexBinding.value,
                    activeViewingIndex = m_ActiveViewingCustomPhaseIndexBinding.value,
                    currentSignalGroup = trafficLights.m_CurrentSignalGroup,
                    manualSignalGroup = customTrafficLights.m_ManualSignalGroup,
                    index = i,
                    length = customPhaseDataBuffer.Length,
                    timer = trafficLights.m_CurrentSignalGroup == i + 1 ? customTrafficLights.m_Timer : 0,
                    turnsSinceLastRun = customPhaseDataBuffer[i].m_TurnsSinceLastRun,
                    lowFlowTimer = customPhaseDataBuffer[i].m_LowFlowTimer,
                    carFlow = customPhaseDataBuffer[i].AverageCarFlow(),
                    carLaneOccupied = customPhaseDataBuffer[i].m_CarLaneOccupied,
                    publicCarLaneOccupied = customPhaseDataBuffer[i].m_PublicCarLaneOccupied,
                    trackLaneOccupied = customPhaseDataBuffer[i].m_TrackLaneOccupied,
                    pedestrianLaneOccupied = customPhaseDataBuffer[i].m_PedestrianLaneOccupied,
                    bicycleLaneOccupied = customPhaseDataBuffer[i].m_BicycleLaneOccupied,
                    weightedWaiting = customPhaseDataBuffer[i].m_WeightedWaiting,
                    targetDuration = customPhaseDataBuffer[i].m_TargetDuration,
                    priority = customPhaseDataBuffer[i].m_Priority,
                    minimumDuration = customPhaseDataBuffer[i].m_MinimumDuration,
                    maximumDuration = customPhaseDataBuffer[i].m_MaximumDuration,
                    targetDurationMultiplier = customPhaseDataBuffer[i].m_TargetDurationMultiplier,
                    laneOccupiedMultiplier = customPhaseDataBuffer[i].m_LaneOccupiedMultiplier,
                    intervalExponent = customPhaseDataBuffer[i].m_IntervalExponent,
                    prioritiseTrack = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.PrioritiseTrack) != 0,
                    prioritisePublicCar = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0,
                    prioritisePedestrian = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0,
                    prioritiseBicycle = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.PrioritiseBicycle) != 0,
                    linkedWithNextPhase = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.LinkedWithNextPhase) != 0,
                    endPhasePrematurely = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.EndPhasePrematurely) != 0,
                });
            }
        }
        else if (m_MainPanelState == MainPanelState.FunctionSelection)
        {
            menu.items.Add(new UITypes.ItemTitle{title = "SelectFunction"});
            menu.items.Add(new UITypes.ItemButton{label = "EditIntersectionPhases", key = "state", value = $"{(int)MainPanelState.Empty}", engineEventName = "C2VM.TLE.CallSetMainPanelState"});
            menu.items.Add(new UITypes.ItemButton{label = "IntersectionMonitor", key = "state", value = $"{(int)MainPanelState.IntersectionMonitor}", engineEventName = "C2VM.TLE.CallSetMainPanelState"});
        }
        else if (m_MainPanelState == MainPanelState.Empty)
        {
            menu.items.Add(new UITypes.ItemMessage{message = "PleaseSelectJunction"});
        }
        else if (m_MainPanelState == MainPanelState.IntersectionMonitor)
        {
            menu.items.Add(new UITypes.ItemTitle{title = "IntersectionMonitor"});
            menu.items.Add(new UITypes.ItemMessage{message = "DashboardComingSoon"});
        }
        if (Mod.IsCanary() && Mod.m_Settings != null && Mod.m_Settings.m_SuppressCanaryWarningVersion != Mod.m_InformationalVersion)
        {
            menu.items.Add(default(UITypes.ItemDivider));
            menu.items.Add(new UITypes.ItemNotification{label = "CanaryBuildWarning", notificationType = "warning"});
        }
        string result = JsonConvert.SerializeObject(menu);
        return result;
    }

    // V420.33: Separates Timer-Binding für 1x/Sek Updates
    protected string GetPhaseTimer()
    {
        if (m_SelectedEntity == Entity.Null || !EntityManager.Exists(m_SelectedEntity))
            return "{}";

        uint currentTimer = 0;
        int currentPhaseIndex = -1;
        int phaseCount = 0;
        uint[] phaseTimers = null;

        if (EntityManager.TryGetComponent<Game.Net.TrafficLights>(m_SelectedEntity, out var trafficLightsComp))
        {
            // V421.00: CustomTrafficLights FRISCH lesen, nicht gecachten Wert verwenden!
            if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                currentTimer = ctl.m_Timer;
            }
            currentPhaseIndex = trafficLightsComp.m_CurrentSignalGroup - 1;
        }

        if (EntityManager.TryGetBuffer<CustomPhaseData>(m_SelectedEntity, true, out var phaseBuffer))
        {
            phaseCount = phaseBuffer.Length;
            phaseTimers = new uint[phaseBuffer.Length];
            for (int i = 0; i < phaseBuffer.Length; i++)
            {
                phaseTimers[i] = (currentPhaseIndex == i) ? currentTimer : 0;
            }
        }

        var result = new
        {
            phaseTimer = currentTimer,
            currentPhaseIndex = currentPhaseIndex,
            phaseCount = phaseCount,
            phaseTimers = phaseTimers
        };

        return JsonConvert.SerializeObject(result);
    }

    public static string GetLocale()
    {
        var result = new
        {
            locale = GetLocaleCode(),
        };

        return JsonConvert.SerializeObject(result);
    }

    public string GetCityConfiguration()
    {
        var result = new
        {
            leftHandTraffic = m_CityConfigurationSystem.leftHandTraffic,
        };

        return JsonConvert.SerializeObject(result);
    }

    protected Dictionary<string, UITypes.ScreenPoint> GetScreenPoint()
    {
        Dictionary<string, UITypes.ScreenPoint> screenPointDictionary = [];
        m_Camera = Camera.main;
        m_ScreenHeight = Screen.height;
        // V421.11: Kamerahöhe für Zoom-basierte Panel-Skalierung
        float cameraHeight = m_Camera.transform.position.y;
        foreach (var wp in m_WorldPositionList)
        {
            if (!screenPointDictionary.ContainsKey(wp))
            {
                screenPointDictionary[wp] = new UITypes.ScreenPoint(m_Camera.WorldToScreenPoint(wp), m_ScreenHeight, cameraHeight);
            }
        }
        return screenPointDictionary;
    }

    protected Dictionary<Entity, NativeArray<NodeUtils.EdgeInfo>> GetEdgeInfo()
    {
        return m_EdgeInfoDictionary;
    }

    protected string CallMainPanelUpdatePattern(string input)
    {
        UITypes.ItemRadio pattern = JsonConvert.DeserializeObject<UITypes.ItemRadio>(input);

        // V420.19C: Reset editing index when leaving CustomPhase pattern
        var oldPattern = m_CustomTrafficLights.GetPatternOnly();
        var newPatternValue = uint.Parse(pattern.value);
        var newPattern = (CustomTrafficLights.Patterns)(newPatternValue & 0x0000FFFF);
        if (oldPattern == CustomTrafficLights.Patterns.CustomPhase && newPattern != CustomTrafficLights.Patterns.CustomPhase)
        {
            UpdateActiveEditingCustomPhaseIndex(-1);
            UpdateActiveViewingCustomPhaseIndex(-1);
        }

        m_CustomTrafficLights.SetPattern(((uint)m_CustomTrafficLights.GetPattern() & 0xFFFF0000) | newPatternValue);
        if (m_CustomTrafficLights.GetPatternOnly() != CustomTrafficLights.Patterns.Vanilla)
        {
            m_CustomTrafficLights.SetPattern(m_CustomTrafficLights.GetPattern() & ~CustomTrafficLights.Patterns.CentreTurnGiveWay);
        }
        if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase)
        {
            if (!EntityManager.HasBuffer<CustomPhaseData>(m_SelectedEntity))
            {
                EntityManager.AddComponent<CustomPhaseData>(m_SelectedEntity);
            }
            if (!EntityManager.HasBuffer<EdgeGroupMask>(m_SelectedEntity))
            {
                EntityManager.AddComponent<EdgeGroupMask>(m_SelectedEntity);
            }
            if (!EntityManager.HasBuffer<SubLaneGroupMask>(m_SelectedEntity))
            {
                EntityManager.AddComponent<SubLaneGroupMask>(m_SelectedEntity);
            }
            m_CustomTrafficLights.SetPattern(CustomTrafficLights.Patterns.CustomPhase);
        }
        UpdateEntity();
        m_MainPanelBinding.Update();
        return "";
    }

    protected string CallMainPanelUpdateOption(string input)
    {
        UITypes.ItemCheckbox option = JsonConvert.DeserializeObject<UITypes.ItemCheckbox>(input);
        foreach (CustomTrafficLights.Patterns pattern in System.Enum.GetValues(typeof(CustomTrafficLights.Patterns)))
        {
            if (((uint) pattern & 0xFFFF0000) != 0)
            {
                if (uint.Parse(option.key) == (uint)pattern)
                {
                    // Toggle the option
                    m_CustomTrafficLights.SetPattern(m_CustomTrafficLights.GetPattern() ^ pattern);
                }
            }
        }
        UpdateEntity();
        m_MainPanelBinding.Update();
        return "";
    }

    protected string CallMainPanelUpdateValue(string jsonString)
    {
        var keyDefinition = new { key = "" };
        var parsedKey = JsonConvert.DeserializeAnonymousType(jsonString, keyDefinition);
        if (parsedKey.key == "CustomPedestrianDurationMultiplier")
        {
            var valueDefinition = new { value = 0.0f };
            var parsedValue = JsonConvert.DeserializeAnonymousType(jsonString, valueDefinition);
            m_CustomTrafficLights.SetPedestrianPhaseDurationMultiplier(parsedValue.value);
        }
        UpdateEntity();
        m_MainPanelBinding.Update();
        return "";
    }

    protected string CallMainPanelUpdatePosition(string jsonString)
    {
        m_MainPanelPosition = JsonConvert.DeserializeObject<UITypes.ScreenPoint>(jsonString);
        m_MainPanelBinding.Update();
        return "";
    }

    protected string CallMainPanelSave(string value)
    {
        SaveSelectedEntity();
        return "";
    }

    protected string CallLaneDirectionToolReset(string input)
    {
        if (m_SelectedEntity != Entity.Null)
        {
            EntityManager.RemoveComponent<CommonLibraries.LaneSystem.CustomLaneDirection>(m_SelectedEntity);
            m_MainPanelBinding.Update();
        }
        return "";
    }

    protected string CallSetMainPanelState(string input)
    {
        var definition = new { key = "", value = "" };
        var value = JsonConvert.DeserializeAnonymousType(input, definition);
        MainPanelState state = (MainPanelState)System.Int32.Parse(value.value);
        SetMainPanelState(state);
        return "";
    }

    /// <summary>
    /// Called from the main menu to open Green Wave panel directly.
    /// This switches to CustomPhase state and signals the frontend to show GreenWave panel.
    /// </summary>
    protected string CallOpenGreenWave(string input)
    {
        // Switch to CustomPhase state (this loads the sync data)
        SetMainPanelState(MainPanelState.CustomPhase);
        
        // Return a signal that frontend can use to auto-open GreenWave panel
        return JsonConvert.SerializeObject(new { openGreenWave = true });
    }

    /// <summary>
    /// V426.84 (Audit B-2): Meldet eine Änderung der Phasen-TOPOLOGIE (Anzahl oder Reihenfolge)
    /// an das Sync-System. Aufgerufen am Ende jeder topologie-ändernden Phase-Edit-Binding
    /// (Add / Remove / Swap / Delete / Paste).
    ///
    /// Ohne diesen Re-Sync läuft eine aktive Grüne Welle mit veralteter Zykluslänge bzw.
    /// Phasenreihenfolge weiter → Timing-Drift, bei starker Abweichung Deadlock. Das
    /// Self-Healing (Cycle-Change-Detection in SyncGroupSystem) erkennt nur Änderungen der
    /// Zyklus-SUMME und greift bei Swap (Summe invariant) nie; bei Mid-Sync-Edits resettet es
    /// nur die editierte Entity statt der ganzen Gruppe. ForceGroupResync queued einen sauberen
    /// gruppenweiten BARRIER-Neustart (im HashSet coalesced, im nächsten UpdateSync mit frischen
    /// Lookups verarbeitet) — exakt der Mechanismus, den die Sync-Settings bereits nutzen.
    ///
    /// BEWUSST NICHT für reine Duration-Änderungen (CallUpdateCustomPhaseData): Diese ändern
    /// weder Phasenzahl noch -reihenfolge, werden vom Self-Healing (Summen-Änderung) abgedeckt,
    /// und ein Re-Sync bei jedem Slider-Tick würde die Welle dauernd neu ausrichten (Thrash).
    /// </summary>
    private void NotifyPhaseTopologyChanged()
    {
        if (m_CustomTrafficLights.m_SyncGroupId > 0 && m_CustomTrafficLights.m_UseSyncedCycle)
        {
            uint groupId = m_CustomTrafficLights.m_SyncGroupId;
            m_SyncGroupSystem.UpdateGroupBaseCycle(groupId); // BaseCycle-Anzeige aktualisieren
            m_SyncGroupSystem.ForceGroupResync(groupId);     // gruppenweiter BARRIER-Neustart
        }
    }

    protected string CallAddCustomPhase(string input)
    {
        if (!m_SelectedEntity.Equals(Entity.Null))
        {
            DynamicBuffer<CustomPhaseData> customPhaseDataBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out customPhaseDataBuffer))
            {
                customPhaseDataBuffer = EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
            }
            // V426.86 (C-6): 16-Phasen-Limit. GroupMask/EdgeGroupMask sind ushort (16 Bit) — eine 17.
            // Phase wäre im Bit-Feld nicht darstellbar → all-red Geisterphasen. CallPastePhases hat
            // dieselbe Grenze; CallAddCustomPhase fehlte sie.
            if (customPhaseDataBuffer.Length >= 16)
            {
                Mod.LogWarn("[CallAddCustomPhase] Phasen-Limit (16) erreicht — keine weitere Phase hinzugefügt.");
                return "";
            }
            customPhaseDataBuffer.Add(new CustomPhaseData());
            UpdateActiveEditingCustomPhaseIndex(customPhaseDataBuffer.Length - 1);
            m_MainPanelBinding.Update();
            UpdateEdgeInfo(m_SelectedEntity);
            UpdateEntity();
            NotifyPhaseTopologyChanged(); // V426.84 (B-2): Re-Sync nach Phase-Add
        }
        return "";
    }

    protected string CallRemoveCustomPhase(string input)
    {
        var definition = new { index = 0 };
        var value = JsonConvert.DeserializeAnonymousType(input, definition);
        if (!m_SelectedEntity.Equals(Entity.Null))
        {
            DynamicBuffer<CustomPhaseData> customPhaseDataBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out customPhaseDataBuffer))
            {
                customPhaseDataBuffer = EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
            }

            // V420.19C: Bounds check to prevent IndexOutOfRange
            if (value.index < 0 || value.index >= customPhaseDataBuffer.Length)
            {
                return "";
            }

            customPhaseDataBuffer.RemoveAt(value.index);

            DynamicBuffer<EdgeGroupMask> edgeGroupMaskBuffer;
            DynamicBuffer<SubLaneGroupMask> subLaneGroupMaskBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out edgeGroupMaskBuffer))
            {
                edgeGroupMaskBuffer = EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
            }
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out subLaneGroupMaskBuffer))
            {
                subLaneGroupMaskBuffer = EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
            }
            for (int i = value.index; i < 16; i++)
            {
                CustomPhaseUtils.SwapBit(subLaneGroupMaskBuffer, i, i + 1);
                CustomPhaseUtils.SwapBit(edgeGroupMaskBuffer, i, i + 1);
            }

            // V426.83 (Audit B-3): m_SyncPhaseIndex mitführen — zeigte nach dem Löschen auf
            // die falsche oder eine nicht mehr existierende Phase. Index >= gelöschtem Index
            // rückt um 1 auf; Index 0 bleibt 0 (neue erste Phase, wie der V119-Clamp).
            if (m_CustomTrafficLights.m_SyncPhaseIndex >= value.index && m_CustomTrafficLights.m_SyncPhaseIndex > 0)
            {
                m_CustomTrafficLights.SetSyncPhaseIndex((byte)(m_CustomTrafficLights.m_SyncPhaseIndex - 1));
            }

            if (m_ActiveEditingCustomPhaseIndexBinding.value >= customPhaseDataBuffer.Length)
            {
                UpdateActiveEditingCustomPhaseIndex(customPhaseDataBuffer.Length - 1);
            }

            m_MainPanelBinding.Update();
            UpdateEdgeInfo(m_SelectedEntity);

            UpdateEntity();
            NotifyPhaseTopologyChanged(); // V426.84 (B-2): Re-Sync nach Phase-Remove
        }
        return "";
    }

    protected string CallSwapCustomPhase(string input)
    {
        var definition = new { index1 = 0, index2 = 0 };
        var value = JsonConvert.DeserializeAnonymousType(input, definition);
        if (!m_SelectedEntity.Equals(Entity.Null))
        {
            DynamicBuffer<CustomPhaseData> customPhaseDataBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out customPhaseDataBuffer))
            {
                customPhaseDataBuffer = EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
            }

            // V420.19C: Bounds check to prevent IndexOutOfRange
            if (value.index1 < 0 || value.index2 < 0 ||
                value.index1 >= customPhaseDataBuffer.Length ||
                value.index2 >= customPhaseDataBuffer.Length)
            {
                return "";
            }

            (customPhaseDataBuffer[value.index2], customPhaseDataBuffer[value.index1]) = (customPhaseDataBuffer[value.index1], customPhaseDataBuffer[value.index2]);

            DynamicBuffer<EdgeGroupMask> edgeGroupMaskBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out edgeGroupMaskBuffer))
            {
                edgeGroupMaskBuffer = EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
            }
            CustomPhaseUtils.SwapBit(edgeGroupMaskBuffer, value.index1, value.index2);

            DynamicBuffer<SubLaneGroupMask> subLaneGroupMaskBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out subLaneGroupMaskBuffer))
            {
                subLaneGroupMaskBuffer = EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
            }
            CustomPhaseUtils.SwapBit(subLaneGroupMaskBuffer, value.index1, value.index2);

            // V426.83 (Audit B-3): m_SyncPhaseIndex folgt dem Phasen-Inhalt beim Tausch —
            // sonst synchronisiert die Grüne Welle nach dem Swap die falsche Fahrtrichtung.
            // Self-Healing feuert hier nicht, da die Zyklus-Summe unverändert bleibt.
            if (m_CustomTrafficLights.m_SyncPhaseIndex == value.index1)
            {
                m_CustomTrafficLights.SetSyncPhaseIndex((byte)value.index2);
            }
            else if (m_CustomTrafficLights.m_SyncPhaseIndex == value.index2)
            {
                m_CustomTrafficLights.SetSyncPhaseIndex((byte)value.index1);
            }

            UpdateActiveEditingCustomPhaseIndex(value.index2);
            m_MainPanelBinding.Update();
            UpdateEdgeInfo(m_SelectedEntity);

            UpdateEntity();
            NotifyPhaseTopologyChanged(); // V426.84 (B-2): Re-Sync nach Phase-Swap
        }
        return "";
    }

    protected string CallSetActiveCustomPhaseIndex(string input)
    {
        var definition = new { key = "", value = 0 };
        var result = JsonConvert.DeserializeAnonymousType(input, definition);
        if (result.key == "ActiveEditingCustomPhaseIndex")
        {
            UpdateActiveEditingCustomPhaseIndex(result.value);
            // V426.89 (B3-1): RedrawGizmo() statt UpdateEntity(). Der Editier-Index ist reiner UI-State
            // (ValueBinding<int>) — keine CTL-Daten, keine Phasen, keine Signale ändern sich. UpdateEntity()
            // (Default addUpdated:true) fügte unnötig Game.Common.Updated hinzu → volle Re-Init + Vanilla-
            // Pathfinding/Routing-Recalc bei JEDEM Phasen-Zeilen-Klick im Editor. RedrawGizmo() liest
            // m_ActiveEditingCustomPhaseIndexBinding direkt (UISystem.Overlay.cs:37-39) ohne Entity-Writeback —
            // identisch zu den Geschwister-Zweigen ActiveViewing/ManualSignalGroup.
            RedrawGizmo();
        }
        else if (result.key == "ActiveViewingCustomPhaseIndex")
        {
            UpdateActiveViewingCustomPhaseIndex(result.value);
            RedrawGizmo();
        }
        else if (result.key == "ManualSignalGroup")
        {
            UpdateManualSignalGroup(result.value);
            RedrawGizmo();
        }
        m_MainPanelBinding.Update();
        return "";
    }

    protected string CallUpdateEdgeGroupMask(string input)
    {
        if (m_SelectedEntity.Equals(Entity.Null))
        {
            return "";
        }

        EdgeGroupMask[] groupMaskArray = JsonConvert.DeserializeObject<EdgeGroupMask[]>(input);
        DynamicBuffer<EdgeGroupMask> groupMaskBuffer;
        if (EntityManager.HasBuffer<EdgeGroupMask>(m_SelectedEntity))
        {
            groupMaskBuffer = EntityManager.GetBuffer<EdgeGroupMask>(m_SelectedEntity, false);
        }
        else
        {
            groupMaskBuffer = EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
        }

        foreach (var newValue in groupMaskArray)
        {
            int index = CustomPhaseUtils.TryGet(groupMaskBuffer, newValue, out EdgeGroupMask oldValue);
            if (index >= 0)
            {
                groupMaskBuffer[index] = new EdgeGroupMask(oldValue, newValue);
            }
            else
            {
                groupMaskBuffer.Add(new EdgeGroupMask(oldValue, newValue));
            }
        }

        UpdateEdgeInfo(m_SelectedEntity);
        UpdateEntity();

        return "";
    }

    protected string CallUpdateSubLaneGroupMask(string input)
    {
        if (m_SelectedEntity.Equals(Entity.Null))
        {
            return "";
        }

        SubLaneGroupMask[] groupMaskArray = JsonConvert.DeserializeObject<SubLaneGroupMask[]>(input);
        DynamicBuffer<SubLaneGroupMask> groupMaskBuffer;
        if (EntityManager.HasBuffer<SubLaneGroupMask>(m_SelectedEntity))
        {
            groupMaskBuffer = EntityManager.GetBuffer<SubLaneGroupMask>(m_SelectedEntity, false);
        }
        else
        {
            groupMaskBuffer = EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
        }

        foreach (var newValue in groupMaskArray)
        {
            int index = CustomPhaseUtils.TryGet(groupMaskBuffer, newValue, out SubLaneGroupMask oldValue);
            if (index >= 0)
            {
                groupMaskBuffer[index] = new SubLaneGroupMask(oldValue, newValue);
            }
            else
            {
                groupMaskBuffer.Add(new SubLaneGroupMask(oldValue, newValue));
            }
        }

        UpdateEdgeInfo(m_SelectedEntity);
        UpdateEntity();

        return "";
    }

    protected string CallUpdateCustomPhaseData(string jsonString)
    {
        var input = JsonConvert.DeserializeObject<UITypes.UpdateCustomPhaseData>(jsonString);
        if (!m_SelectedEntity.Equals(Entity.Null))
        {
            DynamicBuffer<CustomPhaseData> customPhaseDataBuffer;
            if (!EntityManager.TryGetBuffer(m_SelectedEntity, false, out customPhaseDataBuffer))
            {
                customPhaseDataBuffer = EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
            }

            int index = input.index >= 0 ? input.index : m_ActiveEditingCustomPhaseIndexBinding.value;
            if (index < 0 || index >= customPhaseDataBuffer.Length)
            {
                return "";
            }
            var newValue = customPhaseDataBuffer[index];

            if (input.key == "MinimumDuration")
            {
                newValue.m_MinimumDuration = (ushort)input.value;
                if (newValue.m_MinimumDuration > newValue.m_MaximumDuration)
                {
                    newValue.m_MaximumDuration = newValue.m_MinimumDuration;
                }
            }
            else if (input.key == "MaximumDuration")
            {
                newValue.m_MaximumDuration = (ushort)input.value;
                if (newValue.m_MinimumDuration > newValue.m_MaximumDuration)
                {
                    newValue.m_MinimumDuration = newValue.m_MaximumDuration;
                }
            }
            else if (input.key == "TargetDurationMultiplier")
            {
                newValue.m_TargetDurationMultiplier = (float)input.value;
            }
            else if (input.key == "LaneOccupiedMultiplier")
            {
                newValue.m_LaneOccupiedMultiplier = (float)input.value;
            }
            else if (input.key == "IntervalExponent")
            {
                newValue.m_IntervalExponent = (float)input.value;
            }
            // V422.08: Priority-Flags sind mutually exclusive UND genau eins muss immer aktiv sein
            // Klick auf anderes Flag = Wechsel. Klick auf aktives Flag = keine Änderung (kein Deselect).
            else if (input.key == "PrioritiseTrack")
            {
                bool wasSet = (newValue.m_Options & CustomPhaseData.Options.PrioritiseTrack) != 0;
                if (!wasSet)
                {
                    newValue.m_Options &= ~(CustomPhaseData.Options.PrioritiseTrack | CustomPhaseData.Options.PrioritisePublicCar | CustomPhaseData.Options.PrioritisePedestrian);
                    newValue.m_Options |= CustomPhaseData.Options.PrioritiseTrack;
                }
            }
            else if (input.key == "PrioritisePublicCar")
            {
                bool wasSet = (newValue.m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0;
                if (!wasSet)
                {
                    newValue.m_Options &= ~(CustomPhaseData.Options.PrioritiseTrack | CustomPhaseData.Options.PrioritisePublicCar | CustomPhaseData.Options.PrioritisePedestrian);
                    newValue.m_Options |= CustomPhaseData.Options.PrioritisePublicCar;
                }
            }
            else if (input.key == "PrioritisePedestrian")
            {
                bool wasSet = (newValue.m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0;
                if (!wasSet)
                {
                    newValue.m_Options &= ~(CustomPhaseData.Options.PrioritiseTrack | CustomPhaseData.Options.PrioritisePublicCar | CustomPhaseData.Options.PrioritisePedestrian);
                    newValue.m_Options |= CustomPhaseData.Options.PrioritisePedestrian;
                }
            }
            else if (input.key == "PrioritiseBicycle")
            {
                newValue.m_Options ^= CustomPhaseData.Options.PrioritiseBicycle;
            }
            else if (input.key == "LinkedWithNextPhase")
            {
                newValue.m_Options ^= CustomPhaseData.Options.LinkedWithNextPhase;
            }
            else if (input.key == "EndPhasePrematurely")
            {
                newValue.m_Options ^= CustomPhaseData.Options.EndPhasePrematurely;
            }
            customPhaseDataBuffer[index] = newValue;

            m_MainPanelBinding.Update();
            UpdateEdgeInfo(m_SelectedEntity);
            UpdateEntity(addUpdated: false);
        }
        return "";
    }

    protected string CallKeyPress(string value)
    {
        var definition = new { ctrlKey = false, key = "" };
        var keyPressEvent = JsonConvert.DeserializeAnonymousType(value, definition);
        if (keyPressEvent.ctrlKey && keyPressEvent.key == "S")
        {
            if (!m_SelectedEntity.Equals(Entity.Null))
            {
                SaveSelectedEntity();
            }
        }
        return "";
    }

    protected string CallAddWorldPosition(string input)
    {
        UITypes.WorldPosition[] posArray = JsonConvert.DeserializeObject<UITypes.WorldPosition[]>(input);
        foreach (var pos in posArray)
        {
            m_WorldPositionList.Add(pos);
        }
        // V422.27: m_CameraPosition = float.MaxValue entfernt (V422.26 updatet ScreenPoints jeden Frame)
        return "";
    }

    protected string CallRemoveWorldPosition(string input)
    {
        UITypes.WorldPosition[] posArray = JsonConvert.DeserializeObject<UITypes.WorldPosition[]>(input);
        foreach (var pos in posArray)
        {
            m_WorldPositionList.Remove(pos);
        }
        // V422.27: m_CameraPosition = float.MaxValue entfernt (V422.26 updatet ScreenPoints jeden Frame)
        return "";
    }

    protected string CallOpenBrowser(string jsonString)
    {
        var keyDefinition = new { key = "", value = "" };
        var parsedKey = JsonConvert.DeserializeAnonymousType(jsonString, keyDefinition);
        
        // V282: Security fix - only allow HTTP/HTTPS URLs to prevent arbitrary command execution
        if (System.Uri.TryCreate(parsedKey.value, System.UriKind.Absolute, out System.Uri uri) && 
            (uri.Scheme == System.Uri.UriSchemeHttp || uri.Scheme == System.Uri.UriSchemeHttps))
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = parsedKey.value,
                UseShellExecute = true
            });
        }
        return "";
    }

    protected void UpdateActiveEditingCustomPhaseIndex(int index)
    {
        m_ActiveEditingCustomPhaseIndexBinding.Update(index);
        if (index >= 0)
        {
            m_ActiveViewingCustomPhaseIndexBinding.Update(-1);
        }
    }

    protected void UpdateActiveViewingCustomPhaseIndex(int index)
    {
        m_ActiveViewingCustomPhaseIndexBinding.Update(index);
        if (index >= 0)
        {
            m_ActiveEditingCustomPhaseIndexBinding.Update(-1);
        }
    }

    protected void UpdateManualSignalGroup(int group)
    {
        if (m_SelectedEntity != Entity.Null)
        {
            m_CustomTrafficLights.m_ManualSignalGroup = (byte)group;
            // V426.86 (C-5): KEIN direkter m_NextSignalGroup-Write mehr. Der manuelle Override läuft
            // über m_ManualSignalGroup → GetNextSignalGroup gibt ihn mit höchster Priorität zurück
            // (CustomStateMachine). Der frühere Direkt-Write umging für synchronisierte Kreuzungen die
            // avoid-Phase (die State Machine sah m_NextSignalGroup als Override und sprang ggf. in die
            // avoid-Phase). m_ManualSignalGroup wird via UpdateEntity persistiert — manueller
            // Phasenwechsel funktioniert weiterhin, nur ohne den avoid-umgehenden Direkt-Write.
            UpdateEntity(addUpdated: false);
        }
        if (group > 0)
        {
            m_ActiveViewingCustomPhaseIndexBinding.Update(-1);
            m_ActiveEditingCustomPhaseIndexBinding.Update(-1);
        }
    }
    // =====================================================
    // COPY/PASTE FEATURE - Data Structures
    // =====================================================
    
    private class CopiedPhaseData
    {
        public CustomPhaseData PhaseData;
        public int OriginalPhaseIndex;  // Der Index der Phase beim Kopieren
        public List<CopiedEdgeMask> EdgeMasks = new List<CopiedEdgeMask>();
        public List<CopiedSubLaneMask> SubLaneMasks = new List<CopiedSubLaneMask>();
    }
    
    private class CopiedEdgeMask
    {
        public Entity Edge;
        public EdgeGroupMask Mask;
    }
    
    private class CopiedSubLaneMask
    {
        public Entity SubLane;
        public SubLaneGroupMask Mask;
    }
    
    private class PhaseIndicesInput
    {
        public int[] indices { get; set; }
    }

    // =====================================================
    // COPY/PASTE FEATURE - Methods
    // =====================================================
    
    protected string CallCopyPhases(string jsonString)
    {
        var input = JsonConvert.DeserializeObject<PhaseIndicesInput>(jsonString);
        
        if (m_SelectedEntity.Equals(Entity.Null) || input?.indices == null || input.indices.Length == 0)
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No phases selected" });
        }
        
        m_PhaseClipboard.Clear();
        
        if (!EntityManager.TryGetBuffer<CustomPhaseData>(m_SelectedEntity, true, out var phaseBuffer))
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No phase data found" });
        }
        
        EntityManager.TryGetBuffer<EdgeGroupMask>(m_SelectedEntity, true, out var edgeGroupMasks);
        EntityManager.TryGetBuffer<SubLaneGroupMask>(m_SelectedEntity, true, out var subLaneGroupMasks);
        
        foreach (int index in input.indices)
        {
            if (index < 0 || index >= phaseBuffer.Length) continue;
            
            var copied = new CopiedPhaseData { PhaseData = phaseBuffer[index], OriginalPhaseIndex = index };
            
            // Copy edge masks for this phase (bit index = phase index)
            if (edgeGroupMasks.IsCreated)
            {
                for (int i = 0; i < edgeGroupMasks.Length; i++)
                {
                    var mask = edgeGroupMasks[i];
                    copied.EdgeMasks.Add(new CopiedEdgeMask { Edge = mask.m_Edge, Mask = mask });
                }
            }
            
            // Copy sublane masks for this phase
            if (subLaneGroupMasks.IsCreated)
            {
                for (int i = 0; i < subLaneGroupMasks.Length; i++)
                {
                    var mask = subLaneGroupMasks[i];
                    copied.SubLaneMasks.Add(new CopiedSubLaneMask { SubLane = mask.m_SubLane, Mask = mask });
                }
            }
            
            m_PhaseClipboard.Add(copied);
        }
        
        m_ClipboardCountBinding.Update(m_PhaseClipboard.Count);
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[CopyPhases] Copied {m_PhaseClipboard.Count} phases to clipboard"); // V426.115: Guards gegen String-Interpolation GC-Druck
        return JsonConvert.SerializeObject(new { success = true, count = m_PhaseClipboard.Count });
    }
    
    protected string CallPastePhases(string jsonString)
    {
        if (m_SelectedEntity.Equals(Entity.Null))
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
        }
        
        if (m_PhaseClipboard.Count == 0)
        {
            return JsonConvert.SerializeObject(new { success = false, error = "Clipboard is empty" });
        }
        
        if (!EntityManager.TryGetBuffer<CustomPhaseData>(m_SelectedEntity, false, out var phaseBuffer))
        {
            phaseBuffer = EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
        }
        
        // Get mask buffers
        if (!EntityManager.TryGetBuffer<EdgeGroupMask>(m_SelectedEntity, false, out var targetEdgeMasks))
        {
            targetEdgeMasks = EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
        }
        if (!EntityManager.TryGetBuffer<SubLaneGroupMask>(m_SelectedEntity, false, out var targetSubLaneMasks))
        {
            targetSubLaneMasks = EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
        }
        
        int availableSlots = 16 - phaseBuffer.Length;
        int phasesToPaste = System.Math.Min(m_PhaseClipboard.Count, availableSlots);
        
        if (phasesToPaste == 0)
        {
            return JsonConvert.SerializeObject(new { success = false, error = "Maximum 16 phases reached" });
        }
        
        for (int i = 0; i < phasesToPaste; i++)
        {
            var copied = m_PhaseClipboard[i];
            int newPhaseIndex = phaseBuffer.Length;
            int originalPhaseIndex = copied.OriginalPhaseIndex;
            
            // Add the phase data
            phaseBuffer.Add(copied.PhaseData);
            
            // Kopiere Edge Masks
            int edgeCount = System.Math.Min(copied.EdgeMasks.Count, targetEdgeMasks.Length);
            for (int edgeIdx = 0; edgeIdx < edgeCount; edgeIdx++)
            {
                var sourceMask = copied.EdgeMasks[edgeIdx].Mask;
                var targetMask = targetEdgeMasks[edgeIdx];
                
                ushort srcBit = (ushort)(1 << originalPhaseIndex);
                ushort dstBit = (ushort)(1 << newPhaseIndex);
                
                // Car turns - m_Left, m_Straight, m_Right, m_UTurn sind Turn structs mit Signal members
                CopySignalBit(ref targetMask.m_Car.m_Left, sourceMask.m_Car.m_Left, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Car.m_Straight, sourceMask.m_Car.m_Straight, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Car.m_Right, sourceMask.m_Car.m_Right, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Car.m_UTurn, sourceMask.m_Car.m_UTurn, srcBit, dstBit);
                
                // PublicCar turns
                CopySignalBit(ref targetMask.m_PublicCar.m_Left, sourceMask.m_PublicCar.m_Left, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_PublicCar.m_Straight, sourceMask.m_PublicCar.m_Straight, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_PublicCar.m_Right, sourceMask.m_PublicCar.m_Right, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_PublicCar.m_UTurn, sourceMask.m_PublicCar.m_UTurn, srcBit, dstBit);
                
                // Track turns
                CopySignalBit(ref targetMask.m_Track.m_Left, sourceMask.m_Track.m_Left, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Track.m_Straight, sourceMask.m_Track.m_Straight, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Track.m_Right, sourceMask.m_Track.m_Right, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Track.m_UTurn, sourceMask.m_Track.m_UTurn, srcBit, dstBit);
                
                // Pedestrian signals (Signal structs direkt)
                CopySignalBit(ref targetMask.m_PedestrianStopLine, sourceMask.m_PedestrianStopLine, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_PedestrianNonStopLine, sourceMask.m_PedestrianNonStopLine, srcBit, dstBit);
                
                targetEdgeMasks[edgeIdx] = targetMask;
            }
            
            // Kopiere SubLane Masks
            int subLaneCount = System.Math.Min(copied.SubLaneMasks.Count, targetSubLaneMasks.Length);
            for (int subLaneIdx = 0; subLaneIdx < subLaneCount; subLaneIdx++)
            {
                var sourceMask = copied.SubLaneMasks[subLaneIdx].Mask;
                var targetMask = targetSubLaneMasks[subLaneIdx];
                
                ushort srcBit = (ushort)(1 << originalPhaseIndex);
                ushort dstBit = (ushort)(1 << newPhaseIndex);
                
                // Car (Turn struct)
                CopySignalBit(ref targetMask.m_Car.m_Left, sourceMask.m_Car.m_Left, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Car.m_Straight, sourceMask.m_Car.m_Straight, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Car.m_Right, sourceMask.m_Car.m_Right, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Car.m_UTurn, sourceMask.m_Car.m_UTurn, srcBit, dstBit);
                
                // Track (Turn struct)
                CopySignalBit(ref targetMask.m_Track.m_Left, sourceMask.m_Track.m_Left, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Track.m_Straight, sourceMask.m_Track.m_Straight, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Track.m_Right, sourceMask.m_Track.m_Right, srcBit, dstBit);
                CopySignalBit(ref targetMask.m_Track.m_UTurn, sourceMask.m_Track.m_UTurn, srcBit, dstBit);
                
                // Pedestrian (Signal struct direkt)
                CopySignalBit(ref targetMask.m_Pedestrian, sourceMask.m_Pedestrian, srcBit, dstBit);
                
                targetSubLaneMasks[subLaneIdx] = targetMask;
            }
        }
        
        m_MainPanelBinding.Update();
        UpdateEdgeInfo(m_SelectedEntity);
        UpdateEntity(addUpdated: true);
        NotifyPhaseTopologyChanged(); // V426.84 (B-2): Re-Sync nach Phase-Paste

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[PastePhases] Pasted {phasesToPaste} phases with masks"); // V426.115: Guards gegen String-Interpolation GC-Druck
        
        // Schedule delayed redraw so lane overlays update after game processes the changes
        ScheduleDelayedRedraw(0.5f);
        return JsonConvert.SerializeObject(new { success = true, count = phasesToPaste });
    }
    
    // Helper: Kopiert ein Signal-Bit von Source zu Target
    private void CopySignalBit(ref GroupMask.Signal target, GroupMask.Signal source, ushort srcBit, ushort dstBit)
    {
        if ((source.m_GoGroupMask & srcBit) != 0)
            target.m_GoGroupMask |= dstBit;
        if ((source.m_YieldGroupMask & srcBit) != 0)
            target.m_YieldGroupMask |= dstBit;
    }
    
    protected string CallDeletePhases(string jsonString)
    {
        var input = JsonConvert.DeserializeObject<PhaseIndicesInput>(jsonString);
        
        if (m_SelectedEntity.Equals(Entity.Null) || input?.indices == null || input.indices.Length == 0)
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No phases selected" });
        }
        
        if (!EntityManager.TryGetBuffer<CustomPhaseData>(m_SelectedEntity, false, out var phaseBuffer))
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No phase data found" });
        }
        
        // Get mask buffers
        if (!EntityManager.TryGetBuffer<EdgeGroupMask>(m_SelectedEntity, false, out var edgeGroupMaskBuffer))
        {
            edgeGroupMaskBuffer = EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
        }
        if (!EntityManager.TryGetBuffer<SubLaneGroupMask>(m_SelectedEntity, false, out var subLaneGroupMaskBuffer))
        {
            subLaneGroupMaskBuffer = EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
        }
        
        // Sort descending to delete from end first
        var sortedIndices = input.indices.OrderByDescending(i => i).ToArray();
        int deletedCount = 0;
        
        foreach (int index in sortedIndices)
        {
            if (index >= 0 && index < phaseBuffer.Length)
            {
                // Remove phase
                phaseBuffer.RemoveAt(index);
                
                // Shift bits in masks (same logic as CallRemoveCustomPhase)
                for (int i = index; i < 16; i++)
                {
                    CustomPhaseUtils.SwapBit(subLaneGroupMaskBuffer, i, i + 1);
                    CustomPhaseUtils.SwapBit(edgeGroupMaskBuffer, i, i + 1);
                }
                
                // V426.83 (Audit B-3): m_SyncPhaseIndex pro gelöschter Phase mitführen
                // (gleiche Logik wie CallRemoveCustomPhase). sortedIndices ist absteigend
                // sortiert — kleinere Indizes verschieben sich durch spätere Löschungen nicht.
                if (m_CustomTrafficLights.m_SyncPhaseIndex >= index && m_CustomTrafficLights.m_SyncPhaseIndex > 0)
                {
                    m_CustomTrafficLights.SetSyncPhaseIndex((byte)(m_CustomTrafficLights.m_SyncPhaseIndex - 1));
                }

                deletedCount++;
            }
        }
        
        // Reset editing index if needed
        if (m_ActiveEditingCustomPhaseIndexBinding.value >= phaseBuffer.Length)
        {
            UpdateActiveEditingCustomPhaseIndex(-1);
        }
        
        m_MainPanelBinding.Update();
        UpdateEdgeInfo(m_SelectedEntity);
        // V426.83 (Audit A-4): addUpdated:true wie beim Einzel-Delete (CallRemoveCustomPhase).
        // Ohne Updated lief die Re-Initialisierung nicht — LaneSignal.m_GroupMask und
        // m_SignalGroupCount blieben auf dem alten Phasen-Layout, während StateMachine und
        // Sync bereits mit der neuen Buffer-Länge rechneten (Lanes dauerhaft falsch/rot).
        UpdateEntity();
        NotifyPhaseTopologyChanged(); // V426.84 (B-2): Re-Sync nach Multi-Delete

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DeletePhases] Deleted {deletedCount} phases"); // V426.115: Guards gegen String-Interpolation GC-Druck
        return JsonConvert.SerializeObject(new { success = true, count = deletedCount });
    }
    
    protected string CallClearPhaseClipboard(string jsonString)
    {
        int clearedCount = m_PhaseClipboard.Count;
        m_PhaseClipboard.Clear();
        m_ClipboardCountBinding.Update(0);
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[ClearClipboard] Cleared {clearedCount} phases from clipboard"); // V426.115: Guards gegen String-Interpolation GC-Druck
        return JsonConvert.SerializeObject(new { success = true, clearedCount = clearedCount });
    }

    // ==================== GREEN WAVE SYNC METHODS ====================

    /// <summary>
    /// Updates sync settings for the selected intersection.
    /// Input: { syncGroupId: uint, useSyncedCycle: bool, cycleOffsetSeconds: int, useSequentialPhases: bool }
    /// </summary>
    protected string CallUpdateSyncSettings(string jsonString)
    {
        if (m_SelectedEntity == Entity.Null)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] ERROR: No intersection selected!"); // V426.115: Guards gegen String-Interpolation GC-Druck
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
        }

        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { 
                syncGroupId = 0u, 
                useSyncedCycle = false, 
                cycleOffsetSeconds = 0,
                syncPhaseIndex = 0,
                useSequentialPhases = false
            });

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] Entity={m_SelectedEntity.Index}, Input: GroupId={input.syncGroupId}, UseSynced={input.useSyncedCycle}, Sequential={input.useSequentialPhases}"); // V426.115

            if (!EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] ERROR: No CustomTrafficLights component on entity {m_SelectedEntity.Index}!"); // V426.115
                return JsonConvert.SerializeObject(new { success = false, error = "No CustomTrafficLights component" });
            }

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] BEFORE: Entity {m_SelectedEntity.Index} has SyncGroupId={ctl.m_SyncGroupId}"); // V426.115

            // Store old group ID for updating BaseCycle when intersection moves
            uint oldGroupId = ctl.m_SyncGroupId;

            // Clamp offset to valid range
            ushort offset = (ushort)System.Math.Max(0, System.Math.Min(999, input.cycleOffsetSeconds));
            // Clamp phase index to valid range (0-255)
            byte phaseIndex = (byte)System.Math.Max(0, System.Math.Min(255, input.syncPhaseIndex));

            ctl.SetSyncGroupId(input.syncGroupId);
            ctl.SetUseSyncedCycle(input.useSyncedCycle);
            ctl.SetCycleOffsetSeconds(offset);
            ctl.SetSyncPhaseIndex(phaseIndex);
            
            // IMPORTANT: When Green Wave is active, FORCE sequential mode!
            // Without sequential phases, Green Wave sync cannot work correctly.
            if (input.useSyncedCycle && input.syncGroupId > 0)
            {
                ctl.SetUseSequentialPhases(true);  // Force sequential for Green Wave
            }
            else
            {
                ctl.SetUseSequentialPhases(input.useSequentialPhases);
            }
            
            // IMPORTANT: Copy group definition to intersection for savegame persistence
            if (input.syncGroupId > 0)
            {
                // V199.3: Use try-finally to ALWAYS dispose NativeArray
                Unity.Collections.NativeArray<SyncGroup> groups = default;
                try
                {
                    groups = m_SyncGroupSystem.GetAllGroups(Unity.Collections.Allocator.Temp);
                    for (int i = 0; i < groups.Length; i++)
                    {
                        if (groups[i].m_GroupId == input.syncGroupId)
                        {
                            ctl.SetSyncGroupName(groups[i].GetName());
                            ctl.SetSyncGroupBaseCycle(groups[i].m_BaseCycleDuration);
                            ctl.SetSyncGroupAlwaysActive(groups[i].m_AlwaysActive);
                            ctl.SetSyncGroupTimeWindows(
                                groups[i].m_TimeWindow1Start, groups[i].m_TimeWindow1End,
                                groups[i].m_TimeWindow2Start, groups[i].m_TimeWindow2End,
                                groups[i].m_TimeWindow3Start, groups[i].m_TimeWindow3End
                            );
                            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] Copied group '{groups[i].GetName()}' definition to intersection"); // V426.115
                            break;
                        }
                    }
                }
                finally
                {
                    if (groups.IsCreated)
                        groups.Dispose();
                }
            }
            else
            {
                // Clear group data when removing from group
                ctl.SetSyncGroupName("");
                ctl.SetSyncGroupBaseCycle(60);
                ctl.SetSyncGroupAlwaysActive(true);
                ctl.SetSyncGroupTimeWindows(255, 255, 255, 255, 255, 255);
            }

            EntityManager.SetComponentData(m_SelectedEntity, ctl);
            
            // CRITICAL FIX: Also update the class member to keep it in sync!
            // Without this, UpdateEntity() would overwrite with old data when switching intersections.
            m_CustomTrafficLights = ctl;
            
            // Update the group's BaseCycle duration when intersections change
            if (input.syncGroupId > 0 && input.useSyncedCycle)
            {
                m_SyncGroupSystem.UpdateGroupBaseCycle(input.syncGroupId);
                // V422.23: Force re-sync when user changes sync settings (offset, phase, group)
                m_SyncGroupSystem.ForceGroupResync(input.syncGroupId);
            }
            // Also update old group if intersection was moved
            if (oldGroupId > 0 && oldGroupId != input.syncGroupId)
            {
                m_SyncGroupSystem.UpdateGroupBaseCycle(oldGroupId);
                // V422.23: Old group also needs re-sync after losing a member
                m_SyncGroupSystem.ForceGroupResync(oldGroupId);
            }
            
            // Verify the change was applied
            var ctlAfter = EntityManager.GetComponentData<CustomTrafficLights>(m_SelectedEntity);
            if (Mod.IsDebugLoggingEnabled) // V426.115: Guards gegen String-Interpolation GC-Druck
            {
                Mod.LogDebug($"[UpdateSyncSettings] AFTER: Entity {m_SelectedEntity.Index} has SyncGroupId={ctlAfter.m_SyncGroupId}");
                Mod.LogDebug($"[UpdateSyncSettings] m_CustomTrafficLights also updated to SyncGroupId={m_CustomTrafficLights.m_SyncGroupId}");
            }
            
            m_MainPanelBinding.Update();

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] SUCCESS: GroupId={input.syncGroupId}, UseSynced={input.useSyncedCycle}, Offset={offset}, PhaseIdx={phaseIndex}"); // V426.115
            return JsonConvert.SerializeObject(new { success = true });
        }
        catch (System.Exception ex)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] EXCEPTION: {ex.Message}"); // V426.115
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// V420.29: Sets the phase mode (sequential vs priority) for the selected intersection.
    /// Input: { useSequentialPhases: bool }
    /// </summary>
    protected string CallSetPhaseMode(string jsonString)
    {
        if (m_SelectedEntity == Entity.Null)
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
        }

        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { useSequentialPhases = false });

            if (!EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                return JsonConvert.SerializeObject(new { success = false, error = "No CustomTrafficLights component" });
            }

            // Don't allow change if Green Wave is active (it forces sequential)
            if (ctl.m_UseSyncedCycle && ctl.m_SyncGroupId > 0)
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Green Wave forces sequential mode" });
            }

            ctl.SetUseSequentialPhases(input.useSequentialPhases);
            EntityManager.SetComponentData(m_SelectedEntity, ctl);
            m_CustomTrafficLights = ctl;

            m_MainPanelBinding.Update();

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SetPhaseMode] Entity={m_SelectedEntity.Index}, Sequential={input.useSequentialPhases}"); // V426.115

            return JsonConvert.SerializeObject(new { success = true });
        }
        catch (System.Exception ex)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SetPhaseMode] ERROR: {ex.Message}"); // V426.115
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Creates a new sync group.
    /// Input: { groupName: string, baseCycleDuration: int }
    /// </summary>
    protected string CallCreateSyncGroup(string jsonString)
    {
        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { 
                groupName = "New Group", 
                baseCycleDuration = 60 
            });

            ushort cycleDuration = (ushort)System.Math.Max(10, System.Math.Min(600, input.baseCycleDuration));
            uint newGroupId = m_SyncGroupSystem.CreateGroup(input.groupName, cycleDuration);

            m_MainPanelBinding.Update();
            return JsonConvert.SerializeObject(new { success = true, groupId = newGroupId });
        }
        catch (System.Exception ex)
        {
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Deletes a sync group.
    /// Input: { groupId: uint }
    /// </summary>
    protected string CallDeleteSyncGroup(string jsonString)
    {
        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { groupId = 0u });

            bool deleted = m_SyncGroupSystem.DeleteGroup(input.groupId);

            if (deleted)
            {
                m_MainPanelBinding.Update();
                return JsonConvert.SerializeObject(new { success = true });
            }
            else
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Group not found" });
            }
        }
        catch (System.Exception ex)
        {
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Renames a sync group.
    /// Input: { groupId: uint, newName: string }
    /// </summary>
    protected string CallRenameSyncGroup(string jsonString)
    {
        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { 
                groupId = 0u, 
                newName = "" 
            });

            bool renamed = m_SyncGroupSystem.RenameGroup(input.groupId, input.newName);

            if (renamed)
            {
                m_MainPanelBinding.Update();
                return JsonConvert.SerializeObject(new { success = true });
            }
            else
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Group not found" });
            }
        }
        catch (System.Exception ex)
        {
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// Sets time windows for a sync group.
    /// Input: { groupId: uint, alwaysActive: bool, 
    ///          timeWindow1Start: int, timeWindow1End: int,
    ///          timeWindow2Start: int, timeWindow2End: int,
    ///          timeWindow3Start: int, timeWindow3End: int }
    /// Use 255 for disabled windows.
    /// </summary>
    protected string CallSetGroupTimeWindows(string jsonString)
    {
        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { 
                groupId = 0u, 
                alwaysActive = true,
                timeWindow1Start = 255,
                timeWindow1End = 255,
                timeWindow2Start = 255,
                timeWindow2End = 255,
                timeWindow3Start = 255,
                timeWindow3End = 255
            });

            bool success = m_SyncGroupSystem.SetGroupTimeWindows(
                input.groupId,
                input.alwaysActive,
                (byte)input.timeWindow1Start, (byte)input.timeWindow1End,
                (byte)input.timeWindow2Start, (byte)input.timeWindow2End,
                (byte)input.timeWindow3Start, (byte)input.timeWindow3End
            );

            if (success)
            {
                m_MainPanelBinding.Update();
                return JsonConvert.SerializeObject(new { success = true });
            }
            else
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Group not found" });
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[CallSetGroupTimeWindows] Error: {ex.Message}");
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    // V422.28: CallMoveIntersectionUp/Down entfernt (kein Frontend-Caller, MoveUp/Down in SyncGroupSystem bleiben als 3.1.0-Infrastruktur)

    /// <summary>
    /// Removes an intersection from its sync group.
    /// Input: { entityIndex: int }
    /// </summary>
    protected string CallRemoveIntersectionFromGroup(string jsonString)
    {
        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { 
                entityIndex = 0 
            });

            // Create entity from index
            var entity = new Entity { Index = input.entityIndex, Version = 1 };
            
            // Try to find the actual entity
            // V231: Use cached query to prevent memory leak!
            var query = GetOrCreateTrafficLightsQuery();
            Unity.Collections.NativeArray<Entity> entities = default;
            Entity foundEntity = Entity.Null;
            
            try
            {
                entities = query.ToEntityArray(Allocator.Temp);
                
                for (int i = 0; i < entities.Length; i++)
                {
                    if (entities[i].Index == input.entityIndex)
                    {
                        foundEntity = entities[i];
                        break;
                    }
                }
            }
            finally
            {
                if (entities.IsCreated)
                    entities.Dispose();
            }
            
            if (foundEntity == Entity.Null)
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Intersection not found" });
            }

            // Get the group ID before removing (to update BaseCycle after)
            uint oldGroupId = 0;
            if (EntityManager.TryGetComponent<CustomTrafficLights>(foundEntity, out var ctl))
            {
                oldGroupId = ctl.m_SyncGroupId;
            }

            bool removed = m_SyncGroupSystem.RemoveIntersectionFromGroup(foundEntity);

            if (removed)
            {
                // Update the old group's BaseCycle
                if (oldGroupId > 0)
                {
                    m_SyncGroupSystem.UpdateGroupBaseCycle(oldGroupId);
                    // V422.23: Remaining members need re-sync (REF might have been removed)
                    m_SyncGroupSystem.ForceGroupResync(oldGroupId);
                }
                m_MainPanelBinding.Update();
                return JsonConvert.SerializeObject(new { success = true });
            }
            else
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Failed to remove intersection" });
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[CallRemoveIntersectionFromGroup] Error: {ex.Message}");
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    // V422.28: CallSetIntersectionOffset entfernt (kein Frontend-Caller, SetIntersectionOffsetRealSeconds in SyncGroupSystem bleibt als 3.1.0-Infrastruktur)

    // V422.17: Zählt Lanes/Crosswalks die keiner Phase zugewiesen sind
    private int CountUnassignedLanes(Entity entity)
    {
        if (!EntityManager.TryGetBuffer<SubLane>(entity, true, out var subLaneBuffer))
            return 0;

        int count = 0;
        foreach (var subLane in subLaneBuffer)
        {
            Entity subLaneEntity = subLane.m_SubLane;
            bool isPedestrian = EntityManager.TryGetComponent<PedestrianLane>(subLaneEntity, out var pedestrianLane);
            if (EntityManager.HasComponent<MasterLane>(subLaneEntity)) continue;
            if (!EntityManager.HasComponent<CarLane>(subLaneEntity) && !EntityManager.HasComponent<TrackLane>(subLaneEntity) && !isPedestrian) continue;
            if (isPedestrian && (pedestrianLane.m_Flags & Game.Net.PedestrianLaneFlags.Crosswalk) == 0) continue;
            if (EntityManager.TryGetComponent<LaneSignal>(subLaneEntity, out var laneSignal) && laneSignal.m_GroupMask == 0)
            {
                count++;
            }
        }
        return count;
    }
}












