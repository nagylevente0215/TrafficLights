using C2VM.TrafficToolEssentials.Components;
using Game.Net;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation
{
    public struct CustomStateMachine
    {
        public static bool UpdateTrafficLightState(ref TrafficLights trafficLights, ref CustomTrafficLights customTrafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            if (trafficLights.m_State == TrafficLightState.None || trafficLights.m_State == TrafficLightState.Extending || trafficLights.m_State == TrafficLightState.Extended)
            {
                trafficLights.m_State = TrafficLightState.Beginning;
                trafficLights.m_CurrentSignalGroup = 0;
                trafficLights.m_NextSignalGroup = GetNextSignalGroup(trafficLights.m_CurrentSignalGroup, customPhaseDataBuffer, customTrafficLights, out _);
                trafficLights.m_Timer = 0;
                customTrafficLights.m_Timer = 0;
                return true;
            }
            else if (trafficLights.m_State == TrafficLightState.Beginning)
            {
                if (trafficLights.m_NextSignalGroup <= 0)
                {
                    trafficLights.m_State = TrafficLightState.None; // roll a new group
                    return true;
                }
                trafficLights.m_State = TrafficLightState.Ongoing;
                trafficLights.m_CurrentSignalGroup = trafficLights.m_NextSignalGroup;
                trafficLights.m_NextSignalGroup = 0;
                trafficLights.m_Timer = 0;
                customTrafficLights.m_Timer = 0;
                for (int i = 0; i < customPhaseDataBuffer.Length; i++)
                {
                    CustomPhaseData phase = customPhaseDataBuffer[i];
                    if (trafficLights.m_CurrentSignalGroup == i + 1)
                    {
                        phase.m_TurnsSinceLastRun = 0;
                        phase.m_LowFlowTimer = 0;
                        phase.m_LowPriorityTimer = 0;
                    }
                    else
                    {
                        phase.m_TurnsSinceLastRun++;
                    }
                    phase.m_Options &= ~CustomPhaseData.Options.EndPhasePrematurely;
                    customPhaseDataBuffer[i] = phase;
                }
                return true;
            }
            else if (trafficLights.m_State == TrafficLightState.Ongoing)
            {
                int currentSignalIndex = trafficLights.m_CurrentSignalGroup - 1;
                if (currentSignalIndex < 0 || currentSignalIndex >= customPhaseDataBuffer.Length)
                {
                    trafficLights.m_State = TrafficLightState.None; // roll a new group
                    return true;
                }
                customTrafficLights.m_Timer++;
                CustomPhaseData phase = customPhaseDataBuffer[currentSignalIndex];
                
                // V421.01: Green Wave Check — BEIDE Bedingungen müssen erfüllt sein
                // Nur neutralisieren wenn Kreuzung tatsächlich in einer aktiven Gruppe ist
                bool isGreenWaveActive = customTrafficLights.m_UseSyncedCycle && customTrafficLights.m_SyncGroupId > 0;

                // V113: Bei Green Wave den TargetDurationMultiplier neutralisieren
                // User-Einstellung wird ignoriert damit Sync-Timing vorhersagbar bleibt
                float effectiveTargetDurationMultiplier = isGreenWaveActive ? 1.0f : phase.m_TargetDurationMultiplier;
                float targetDuration = 10f * (phase.AverageCarFlow() + (float)(phase.m_TrackLaneOccupied * 0.5)) * effectiveTargetDurationMultiplier;
                bool preferChange = false;
                phase.m_TargetDuration = targetDuration;
                if (customTrafficLights.m_Timer <= phase.m_MinimumDuration)
                {
                    phase.m_LowFlowTimer = 0;
                    phase.m_LowPriorityTimer = 0;
                }
                // V422.10: In Sequential Mode bekommt jede Phase mit Verkehr (Priority > 0) den
                // Extended-Duration-Pfad — unabhängig von der Priorität anderer Phasen.
                // Ohne dies wird die Phase sofort abgewürgt sobald preferChange = true,
                // weil GetNextSignalGroup im Sequential Mode IMMER eine andere Phase zurückgibt.
                else if (phase.m_Priority > 0 && (customTrafficLights.m_UseSequentialPhases || phase.m_Priority >= MaxPriority(customPhaseDataBuffer)))
                {
                    if (customTrafficLights.m_Timer >= phase.m_MaximumDuration)
                    {
                        preferChange = true;
                    }
                    else if (customTrafficLights.m_Timer <= targetDuration)
                    {
                        phase.m_LowFlowTimer = 0;
                    }
                    else if (phase.m_LowFlowTimer < 3)
                    {
                        phase.m_LowFlowTimer++;
                    }
                    else
                    {
                        preferChange = true;
                    }
                    phase.m_LowPriorityTimer = 0;
                }
                else if (phase.m_Priority < MaxPriority(customPhaseDataBuffer))
                {
                    if (phase.m_LowPriorityTimer >= 1)
                    {
                        preferChange = true;
                    }
                    phase.m_LowPriorityTimer++;
                }
                else
                {
                    preferChange = true;
                }
                if ((phase.m_Options & CustomPhaseData.Options.EndPhasePrematurely) != 0)
                {
                    preferChange = true;
                }
                if (customTrafficLights.m_ManualSignalGroup > 0 && customTrafficLights.m_ManualSignalGroup != trafficLights.m_CurrentSignalGroup)
                {
                    preferChange = true;
                }
                customPhaseDataBuffer[currentSignalIndex] = phase;
                byte nextGroup = GetNextSignalGroup(trafficLights.m_CurrentSignalGroup, customPhaseDataBuffer, customTrafficLights, out var linked);
                if (preferChange && nextGroup != trafficLights.m_CurrentSignalGroup)
                {
                    trafficLights.m_State = TrafficLightState.Ending;
                    trafficLights.m_NextSignalGroup = nextGroup;
                    if (linked)
                    {
                        for (int i = trafficLights.m_CurrentSignalGroup; i < trafficLights.m_NextSignalGroup - 1; i++)
                        {
                            CustomPhaseData nextPhase = customPhaseDataBuffer[i];
                            if (nextPhase.m_Priority <= 0)
                            {
                                nextPhase.m_TurnsSinceLastRun = 0;
                                customPhaseDataBuffer[i] = nextPhase;
                            }
                        }
                    }
                    return true;
                }
                return false;
            }
            else if (trafficLights.m_State == TrafficLightState.Ending)
            {
                trafficLights.m_State = TrafficLightState.Changing;
                return true;
            }
            else if (trafficLights.m_State == TrafficLightState.Changing)
            {
                trafficLights.m_State = TrafficLightState.Beginning;
                return true;
            }
            return false;
        }

        public static void CalculateFlow(PatchedTrafficLightSystem.UpdateTrafficLightsJob job, int unfilteredChunkIndex, DynamicBuffer<SubLane> subLaneBuffer, TrafficLights trafficLights, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            float4 timeFactors = job.m_ExtraData.m_TimeFactors * 0.125f;
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData customPhaseData = customPhaseDataBuffer[i];
                customPhaseData.m_CarFlow.z = customPhaseData.m_CarFlow.y;
                customPhaseData.m_CarFlow.y = customPhaseData.m_CarFlow.x;
                customPhaseData.m_CarFlow.x = 0f;
                customPhaseDataBuffer[i] = customPhaseData;
            }
            foreach (var subLane in subLaneBuffer)
            {
                Entity subLaneEntity = subLane.m_SubLane;
                float4 newDistance = 0f;
                float4 newDuration = 0f;
                float4 oldDistance = 0f;
                float4 oldDuration = 0f;
                float4 diffDistance = 0f;
                float4 diffDuration = 0f;
                uint newFrame = job.m_ExtraData.m_Frame;
                uint oldFrame = 0;
                uint diffFrame = 0;

                if (!job.m_LaneSignalData.TryGetComponent(subLaneEntity, out var laneSignal))
                {
                    continue;
                }
                if (!job.m_ExtraTypeHandle.m_LaneFlow.TryGetComponent(subLaneEntity, out var laneFlow))
                {
                    continue;
                }
                if ((laneSignal.m_GroupMask & (1 << trafficLights.m_CurrentSignalGroup - 1)) == 0)
                {
                    continue;
                }

                newDistance = math.lerp(laneFlow.m_Distance, laneFlow.m_Next.y, timeFactors);
                newDuration = math.lerp(laneFlow.m_Duration, laneFlow.m_Next.x, timeFactors);

                LaneFlowHistory laneFlowHistory = new LaneFlowHistory();
                if (job.m_ExtraTypeHandle.m_LaneFlowHistory.TryGetComponent(subLaneEntity, out laneFlowHistory))
                {
                    oldDistance = laneFlowHistory.m_Distance;
                    oldDuration = laneFlowHistory.m_Duration;
                    oldFrame = laneFlowHistory.m_Frame;
                }
                else
                {
                    job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, subLaneEntity, laneFlowHistory);
                }

                diffDistance = newDistance - oldDistance;
                diffDuration = newDuration - oldDuration;
                diffFrame = newFrame - oldFrame;

                laneFlowHistory.m_Distance = newDistance;
                laneFlowHistory.m_Duration = newDuration;
                laneFlowHistory.m_Frame = newFrame;

                job.m_CommandBuffer.SetComponent(unfilteredChunkIndex, subLaneEntity, laneFlowHistory);

                int group = trafficLights.m_CurrentSignalGroup - 1;
                if (group < customPhaseDataBuffer.Length && diffFrame > 0)
                {
                    CustomPhaseData customPhaseData = customPhaseDataBuffer[group];
                    // V425.02: Nur Distance verwenden (Meter) — Duration (Sekunden) hat andere Einheit
                    float totalDiff = math.abs(Max(diffDistance));
                    customPhaseData.m_CarFlow.x += totalDiff * (64f / (float)diffFrame); // 64 frames per traffic light tick
                    customPhaseDataBuffer[group] = customPhaseData;
                }
            }
        }

        public static void CalculatePriority(PatchedTrafficLightSystem.UpdateTrafficLightsJob job, DynamicBuffer<SubLane> subLaneBuffer, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData customPhaseData = customPhaseDataBuffer[i];
                customPhaseData.m_CarLaneOccupied = 0;
                customPhaseData.m_PublicCarLaneOccupied = 0;
                customPhaseData.m_TrackLaneOccupied = 0;
                customPhaseData.m_PedestrianLaneOccupied = 0;
                customPhaseData.m_BicycleLaneOccupied = 0; // V126: Bicycle Support
                customPhaseData.m_Priority = 0;
                customPhaseDataBuffer[i] = customPhaseData;
            }
            foreach (var subLane in subLaneBuffer)
            {
                Entity subLaneEntity = subLane.m_SubLane;

                if (!job.m_LaneSignalData.TryGetComponent(subLaneEntity, out var laneSignal))
                {
                    continue;
                }

                Entity lanePetitioner = laneSignal.m_Petitioner;
                int lanePriority = laneSignal.m_Priority;

                laneSignal.m_Petitioner = Entity.Null;
                laneSignal.m_Priority = laneSignal.m_Default;
                job.m_LaneSignalData[subLaneEntity] = laneSignal;

                if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(subLaneEntity))
                {
                    continue;
                }
                if (lanePetitioner == Entity.Null)
                {
                    continue;
                }

                for (int i = 0; i < customPhaseDataBuffer.Length; i++)
                {
                    if ((laneSignal.m_GroupMask & (1 << i)) == 0)
                    {
                        continue;
                    }

                    CustomPhaseData customPhaseData = customPhaseDataBuffer[i];

                    if (job.m_ExtraTypeHandle.m_CarLane.HasComponent(subLaneEntity))
                    {
                        customPhaseData.m_CarLaneOccupied++;
                        if (job.m_ExtraTypeHandle.m_ExtraLaneSignal.TryGetComponent(subLaneEntity, out var extraLaneSignal))
                        {
                            if (extraLaneSignal.m_SourceSubLane != Entity.Null && job.m_ExtraTypeHandle.m_CarLane.TryGetComponent(extraLaneSignal.m_SourceSubLane, out var sourceCarLane))
                            {
                                if ((sourceCarLane.m_Flags & CarLaneFlags.PublicOnly) != 0)
                                {
                                    customPhaseData.m_PublicCarLaneOccupied++;
                                    if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0)
                                    {
                                        lanePriority = math.max(lanePriority, 104); // 104 is the priority for trams
                                    }
                                    else
                                    {
                                        lanePriority = math.min(lanePriority, 100); // 100 is the default priority
                                    }
                                }
                            }
                        }
                    }
                    if (job.m_ExtraTypeHandle.m_TrackLane.HasComponent(subLaneEntity))
                    {
                        customPhaseData.m_TrackLaneOccupied++;
                        if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritiseTrack) == 0)
                        {
                            // Do not lower priority for trains, as they do not stop for signals
                            // 110 is the priority for trains
                            if (lanePriority < 110)
                            {
                                lanePriority = math.min(lanePriority, 100); // 100 is the default priority
                            }
                        }
                    }
                    if (job.m_ExtraTypeHandle.m_PedestrianLane.TryGetComponent(subLaneEntity, out var pedestrianLane))
                    {
                        if ((pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0)
                        {
                            customPhaseData.m_PedestrianLaneOccupied++;
                            if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0)
                            {
                                lanePriority = math.max(lanePriority, 104); // 104 is the priority for trams
                            }
                        }
                    }
                    // V126: Bicycle Lane Support - SecondaryLane = Bicycle Lane
                    if (job.m_ExtraTypeHandle.m_SecondaryLane.HasComponent(subLaneEntity))
                    {
                        customPhaseData.m_BicycleLaneOccupied++;
                        if ((customPhaseData.m_Options & CustomPhaseData.Options.PrioritiseBicycle) != 0)
                        {
                            lanePriority = math.max(lanePriority, 104); // 104 is the priority for trams/buses
                        }
                    }

                    customPhaseData.m_Priority = math.max(customPhaseData.m_Priority, lanePriority);

                    customPhaseDataBuffer[i] = customPhaseData;
                }
            }
        }

        public static byte GetNextSignalGroup(byte currentGroup, DynamicBuffer<CustomPhaseData> customPhaseDataBuffer, CustomTrafficLights customTrafficLights, out bool linked)
        {
            linked = false;
            
            // Manual signal group override - highest priority
            if (customTrafficLights.m_ManualSignalGroup > 0 && customTrafficLights.m_ManualSignalGroup - 1 < customPhaseDataBuffer.Length)
            {
                return customTrafficLights.m_ManualSignalGroup;
            }
            
            // ========================================
            // SEQUENTIAL MODE (for Green Wave sync)
            // ========================================
            // When enabled, phases progress in strict order: 1→2→3→4→1
            // This is REQUIRED for Green Wave synchronization to work correctly!
            // Also respects AvoidSignalGroup to prevent entering sync phase too early.
            if (customTrafficLights.m_UseSequentialPhases)
            {
                int phaseCount = customPhaseDataBuffer.Length;
                // V426.86 (C-7): 0 statt 1 — bei 0 Phasen gibt es keine gültige Gruppe. 0 hält die
                // Kreuzung bei currentGroup=0 (alle rot, sicher) statt kurz Gruppe 1 grün zu flashen
                // (return 1 → Ongoing(group=1) → UpdateLaneSignals würde Gruppe-1-Lanes grün setzen).
                if (phaseCount == 0) return 0;
                
                // Simple sequential: next = current + 1 (wrap around)
                byte nextSequential = (byte)((currentGroup % phaseCount) + 1);
                
                // Check if we should avoid this phase (Green Wave holding pattern)
                if (customTrafficLights.m_AvoidSignalGroup > 0 && nextSequential == customTrafficLights.m_AvoidSignalGroup)
                {
                    // V422.30: Stay at current phase — but ONLY if currentGroup is valid!
                    // When currentGroup=0 (initialization/reset), returning 0 causes
                    // UpdateTrafficLightState to enter a None↔Beginning infinite loop (red blinking).
                    // In that case, ignore avoidPhase and allow normal phase entry.
                    if (currentGroup > 0 && currentGroup <= phaseCount)
                    {
                        return currentGroup;
                    }
                    // currentGroup invalid (0 or out of range) — ignore avoid, allow phase entry
                    return nextSequential;
                }
                
                return nextSequential;
            }
            
            // ========================================
            // LEGACY MODE (priority-based selection)
            // ========================================
            // Original behavior: select next phase based on priority and waiting traffic
            byte nextGroup = 0;
            int maxPriority = -1;
            float maxWaiting = -1;
            
            // Track second-best option in case we need to avoid the best one
            byte secondBestGroup = 0;
            int secondMaxPriority = -1;
            float secondMaxWaiting = -1;
            
            for (int i = 0; i < customPhaseDataBuffer.Length; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                
                // V421.01: Green Wave Check — BEIDE Bedingungen müssen erfüllt sein
                // Nur neutralisieren wenn Kreuzung tatsächlich in einer aktiven Gruppe ist
                bool isGreenWaveActive = customTrafficLights.m_UseSyncedCycle && customTrafficLights.m_SyncGroupId > 0;

                // V113: Bei Green Wave die Multiplikatoren neutralisieren
                // User-Einstellungen werden ignoriert damit Sync-Timing vorhersagbar bleibt
                float effectiveLaneOccupiedMultiplier = isGreenWaveActive ? 1.0f : phase.m_LaneOccupiedMultiplier;
                float effectiveIntervalExponent = isGreenWaveActive ? 2.0f : phase.m_IntervalExponent;
                
                float weightedWaiting = ((float)phase.TotalLaneOccupied()) * effectiveLaneOccupiedMultiplier * math.pow((float)phase.m_TurnsSinceLastRun / (float)customPhaseDataBuffer.Length, effectiveIntervalExponent);
                if (phase.m_Priority > maxPriority)
                {
                    // Current best becomes second best
                    secondBestGroup = nextGroup;
                    secondMaxPriority = maxPriority;
                    secondMaxWaiting = maxWaiting;
                    // New best
                    nextGroup = (byte)(i + 1);
                    maxPriority = phase.m_Priority;
                    maxWaiting = weightedWaiting;
                }
                else if (phase.m_Priority == maxPriority && weightedWaiting > maxWaiting)
                {
                    // Current best becomes second best
                    secondBestGroup = nextGroup;
                    secondMaxPriority = maxPriority;
                    secondMaxWaiting = maxWaiting;
                    // New best
                    nextGroup = (byte)(i + 1);
                    maxWaiting = weightedWaiting;
                }
                else if (phase.m_Priority > secondMaxPriority || 
                         (phase.m_Priority == secondMaxPriority && weightedWaiting > secondMaxWaiting))
                {
                    // Update second best
                    secondBestGroup = (byte)(i + 1);
                    secondMaxPriority = phase.m_Priority;
                    secondMaxWaiting = weightedWaiting;
                }
                phase.m_WeightedWaiting = weightedWaiting;
                customPhaseDataBuffer[i] = phase;
            }

            int linkedPriority = -1;
            byte linkedNextGroup = 0;
            for (int i = currentGroup - 1; i >= 0 && i < customPhaseDataBuffer.Length - 1; i++)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                if ((phase.m_Options & CustomPhaseData.Options.LinkedWithNextPhase) == 0)
                {
                    break;
                }

                CustomPhaseData nextPhase = customPhaseDataBuffer[i + 1];
                if (linkedNextGroup == 0 && nextPhase.m_Priority > 0)
                {
                    linkedNextGroup = (byte)(i + 2);
                }
                linkedPriority = math.max(linkedPriority, nextPhase.m_Priority);
            }
            if (linkedNextGroup > 0 && linkedPriority >= maxPriority)
            {
                linked = true;
                // Check avoid logic for linked group too
                if (customTrafficLights.m_AvoidSignalGroup > 0 && linkedNextGroup == customTrafficLights.m_AvoidSignalGroup)
                {
                    // V422.31: Stay at current group — but ONLY if currentGroup is valid!
                    // Returning 0 causes None↔Beginning infinite loop (red blinking).
                    if (currentGroup > 0 && currentGroup <= customPhaseDataBuffer.Length)
                        return currentGroup;
                    return linkedNextGroup; // invalid currentGroup → allow linked phase entry
                }
                return linkedNextGroup;
            }

            for (int i = nextGroup - 2; i >= 0; i--)
            {
                CustomPhaseData phase = customPhaseDataBuffer[i];
                if ((phase.m_Options & CustomPhaseData.Options.LinkedWithNextPhase) == 0)
                {
                    break;
                }
                if (phase.m_Priority > 0)
                {
                    nextGroup = (byte)(i + 1);
                }
            }
            
            // === AVOID SIGNAL GROUP LOGIC ===
            // If the normal logic wants to go to the avoided group, use second best instead
            // If no second best, stay at current group
            if (customTrafficLights.m_AvoidSignalGroup > 0 && nextGroup == customTrafficLights.m_AvoidSignalGroup)
            {
                if (secondBestGroup > 0 && secondBestGroup != customTrafficLights.m_AvoidSignalGroup)
                {
                    return secondBestGroup;
                }
                // V422.31: Stay at current group — but ONLY if currentGroup is valid!
                // Returning 0 causes None↔Beginning infinite loop (red blinking).
                if (currentGroup > 0 && currentGroup <= customPhaseDataBuffer.Length)
                    return currentGroup;
                return nextGroup; // invalid currentGroup → allow phase entry
            }
            
            return nextGroup;
        }

        private static int MaxPriority(DynamicBuffer<CustomPhaseData> customPhaseDataBuffer)
        {
            int max = int.MinValue;
            foreach (var phase in customPhaseDataBuffer)
            {
                max = math.max(max, phase.m_Priority);
            }
            return max;
        }

        private static float Max(float4 f)
        {
            return math.max(f.w, math.max(f.x, math.max(f.y, f.z)));
        }
        
        /// <summary>
        /// V182: REAL THROUGHPUT MEASUREMENT
        /// 
        /// Instead of counting waiting vehicles, we count vehicles PASSING THROUGH the intersection.
        /// The subLaneBuffer contains Node-SubLanes = short connecting pieces INSIDE the intersection.
        /// Vehicles on these lanes are actively crossing, not waiting!
        ///
        /// Method: Integral measurement
        /// - Every frame: Accumulate count of vehicles on Node-SubLanes + measure avg lane length
        /// - Every 30 game minutes: Calculate average, convert to VPH, store sample
        ///
        /// V425.04: Adaptive multiplier with actual speed limits (Little's Law):
        /// VPH = avgVehiclesInNode × (3600 / estimatedCrossingTime)
        /// estimatedCrossingTime = avgLaneLength / (avgSpeedLimit × 0.5)
        /// Speed limits read from CarLane.m_SpeedLimit (m/s), confirmed by V425.03 diagnostic.
        /// </summary>
        public static void UpdateFlowHistory(
            PatchedTrafficLightSystem.UpdateTrafficLightsJob job, 
            int unfilteredChunkIndex,
            Entity nodeEntity,
            DynamicBuffer<SubLane> subLaneBuffer)
        {
            // V425.02: Fahrzeugzählung + Lane-Längenmessung in einem Loop
            int vehiclesInNode = 0;
            float totalLaneLength = 0f;
            int laneCount = 0;
            float totalSpeedLimit = 0f;
            int speedLaneCount = 0;
            float totalFlowDistance = 0f; // V426.61: LaneFlow-Speed-Messung
            float totalFlowDuration  = 0f; // V426.61

            foreach (var subLane in subLaneBuffer)
            {
                Entity subLaneEntity = subLane.m_SubLane;

                // V425.04: TryGetComponent statt HasComponent — liest gleichzeitig m_SpeedLimit
                if (!job.m_ExtraTypeHandle.m_CarLane.TryGetComponent(subLaneEntity, out var carLane))
                    continue;

                // Skip master lanes (they're just containers)
                if (job.m_ExtraTypeHandle.m_MasterLane.HasComponent(subLaneEntity))
                    continue;

                // V426.60: Trailer-Filter — Entities mit Controller-Component sind Anhänger
                // (gesteuert von einem anderen Fahrzeug) und dürfen nicht separat gezählt werden.
                // Pattern: identisch mit V426.48 Wartende-Fahrzeuge-Zählung.
                if (job.m_LaneObjects.TryGetBuffer(subLaneEntity, out var laneObjects))
                {
                    foreach (var lo in laneObjects)
                    {
                        if (!job.m_ExtraTypeHandle.m_VehicleController.HasComponent(lo.m_LaneObject))
                            vehiclesInNode++;
                    }
                }

                // V425.02: Measure lane length for adaptive throughput multiplier
                if (job.m_CurveData.TryGetComponent(subLaneEntity, out var curve))
                {
                    totalLaneLength += curve.m_Length;
                    laneCount++;
                }

                // V425.04: Read actual speed limit from CarLane (in m/s, confirmed by V425.03 diagnostic)
                if (carLane.m_SpeedLimit > 0f)
                {
                    totalSpeedLimit += carLane.m_SpeedLimit;
                    speedLaneCount++;
                }

                // V426.61 Fix: LaneFlow INTERPOLIERT lesen (identisch mit CalculateFlow-Pattern!)
                // CalculateFlow schreibt lerp(Distance, Next.y, tf) in History via ECB →
                // wir MÜSSEN dieselbe Interpolation anwenden, sonst Delta = raw - interpoliert → negativ → geblockt!
                if (job.m_ExtraTypeHandle.m_LaneFlow.TryGetComponent(subLaneEntity, out var lfFlow) &&
                    job.m_ExtraTypeHandle.m_LaneFlowHistory.TryGetComponent(subLaneEntity, out var lfHistory))
                {
                    float4 tf = job.m_ExtraData.m_TimeFactors * 0.125f;
                    float4 curDist = math.lerp(lfFlow.m_Distance, lfFlow.m_Next.y, tf);
                    float4 curDur  = math.lerp(lfFlow.m_Duration, lfFlow.m_Next.x, tf);
                    float4 dd = math.max(curDist - lfHistory.m_Distance, 0f);
                    float4 dt = math.max(curDur  - lfHistory.m_Duration,  0f);
                    float sumDist = math.csum(dd);
                    float sumDur  = math.csum(dt);
                    if (sumDist > 0f && sumDur > 0f)
                    {
                        totalFlowDistance += sumDist;
                        totalFlowDuration  += sumDur;
                    }
                }
            }

            // V425.04: Adaptive multiplier with ACTUAL speed limits from CarLane (m/s)
            // Little's Law: VPH = avgVehiclesInNode × (3600 / estimatedCrossingTime)
            // estimatedCrossingTime = avgLaneLength / effectiveSpeed
            // effectiveSpeed = actual speed limit × INTERSECTION_SPEED_FACTOR (vehicles brake at intersections)
            const float DEFAULT_LANE_LENGTH = 25f;
            const float DEFAULT_SPEED = 8.33f; // 30 km/h fallback if no speed data available
            const float INTERSECTION_SPEED_FACTOR = 0.5f; // Vehicles travel at ~50% of posted limit through intersections
            const float MIN_CROSSING_TIME = 1f;

            float avgLaneLength = laneCount > 0 ? totalLaneLength / laneCount : DEFAULT_LANE_LENGTH;
            float avgSpeedLimit = speedLaneCount > 0 ? totalSpeedLimit / speedLaneCount : DEFAULT_SPEED / INTERSECTION_SPEED_FACTOR;

            // V426.61: rawSpeed aus LaneFlow-Deltas (Space-Mean-Speed), geglättet durch IntersectionSpeedEMA
            float rawSpeed = (totalFlowDistance > 0f && totalFlowDuration > 0f)
                ? math.clamp(totalFlowDistance / totalFlowDuration, 1f, 50f)
                : 0f;
            // V426.61 Fix: Defense-in-Depth gegen korrupte LaneFlow-Daten
            if (math.isnan(rawSpeed) || math.isinf(rawSpeed)) rawSpeed = 0f;
            IntersectionSpeedEMA speedEmaComp;
            bool hasSpeedEma = job.m_ExtraTypeHandle.m_SpeedEMA.TryGetComponent(nodeEntity, out speedEmaComp);
            float emaMeasuredSpeed;
            if (hasSpeedEma)
            {
                const float EMA_SPEED_ALPHA = 0.08f;
                float prevEma = speedEmaComp.m_Value;
                if (!(prevEma > 0f)) prevEma = rawSpeed > 0f ? rawSpeed : avgSpeedLimit * INTERSECTION_SPEED_FACTOR;
                emaMeasuredSpeed = rawSpeed > 0f
                    ? EMA_SPEED_ALPHA * rawSpeed + (1f - EMA_SPEED_ALPHA) * prevEma
                    : prevEma;
            }
            else
            {
                emaMeasuredSpeed = rawSpeed > 0f ? rawSpeed : avgSpeedLimit * INTERSECTION_SPEED_FACTOR;
            }
            // V426.61 Fix: Floor bei 1 m/s (Schritttempo), NICHT bei DEFAULT_SPEED (8.33)!
            // Bei Stau: EMA konvergiert auf 1-5 m/s → crossingTime steigt → VPH sinkt korrekt.
            // DEFAULT_SPEED (8.33) als Floor würde Stau-Geschwindigkeiten komplett ignorieren!
            float effectiveSpeed = math.max(emaMeasuredSpeed, 1f);
            float estimatedCrossingTime = math.max(avgLaneLength / effectiveSpeed, MIN_CROSSING_TIME);
            float adaptiveMultiplier = 3600f / estimatedCrossingTime;
            
            // V182: Get or create PersistentTrafficHistory component
            PersistentTrafficHistory history;
            bool hasHistory = job.m_ExtraTypeHandle.m_PersistentTrafficHistory.TryGetComponent(nodeEntity, out history);
            
            if (!hasHistory)
            {
                // Create new history component
                history = new PersistentTrafficHistory();
                history.m_LastSampleTime = job.m_ExtraData.m_NormalizedTime;
                history.m_ShortSampleTime = job.m_ExtraData.m_NormalizedTime;
                history.m_VehiclesInNodeEMA = vehiclesInNode;
                history.m_AccumulatedCount = vehiclesInNode;
                history.m_FrameCount = 1;
                history.m_CurrentVPH = vehiclesInNode * adaptiveMultiplier;

                // V426.61: SpeedEMA initialisieren (neues Entity)
                if (!hasSpeedEma)
                    job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, nodeEntity,
                        new IntersectionSpeedEMA { m_Value = emaMeasuredSpeed });

                job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, nodeEntity, history);
                return;
            }
            
            // V426.65: Asymmetrischer EMA — "Fast Attack, Slow Release"
            // Steigend (Hauptphase): α=0.2 → Rush sofort sichtbar
            // Fallend (Abbieger, weniger Spuren): α=0.02 → sanfter Rückgang, kein harter Drop
            // Null (Rot/Fußgänger): EMA friert → kein Drop auf 0
            if (vehiclesInNode >= history.m_VehiclesInNodeEMA)
                history.m_VehiclesInNodeEMA = 0.2f * vehiclesInNode + 0.8f * history.m_VehiclesInNodeEMA;
            else if (vehiclesInNode > 0)
                history.m_VehiclesInNodeEMA = 0.02f * vehiclesInNode + 0.98f * history.m_VehiclesInNodeEMA;
            // else: vehiclesInNode = 0 → EMA friert (kein Update)
            
            // V182: Live VPH from EMA
            history.m_CurrentVPH = history.m_VehiclesInNodeEMA * adaptiveMultiplier;
            
            // Sanity bounds
            if (history.m_CurrentVPH < 0) history.m_CurrentVPH = 0;
            // V426: Limit angehoben — große Autobahnkreuze überschreiten 10k VPH
            if (history.m_CurrentVPH > 99999) history.m_CurrentVPH = 99999;
            
            // V182: Accumulate for integral measurement
            history.m_AccumulatedCount += vehiclesInNode;
            history.m_FrameCount++;
            
            // V182: Add history sample every 30 game minutes
            if (history.ShouldSample(job.m_ExtraData.m_NormalizedTime))
            {
                // Calculate average vehicles in node over the sample period
                float avgVehiclesInNode = history.m_FrameCount > 0 
                    ? history.m_AccumulatedCount / history.m_FrameCount 
                    : 0;
                
                // Convert to VPH and store
                float sampleVPH = avgVehiclesInNode * adaptiveMultiplier;
                
                // Sanity bounds for sample
                if (sampleVPH < 0) sampleVPH = 0;
                // V426: Limit angehoben (konsistent mit Live-VPH)
                if (sampleVPH > 99999) sampleVPH = 99999;
                
                history.AddSample(sampleVPH, job.m_ExtraData.m_NormalizedTime, job.m_ExtraData.m_Frame);
                
                // Reset accumulators for next period
                history.m_AccumulatedCount = 0;
                history.m_FrameCount = 0;
            }
            
            // V426.61: SpeedEMA persistieren
            speedEmaComp.m_Value = emaMeasuredSpeed;
            if (hasSpeedEma)
                job.m_ExtraTypeHandle.m_SpeedEMA[nodeEntity] = speedEmaComp;
            else
                job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, nodeEntity,
                    new IntersectionSpeedEMA { m_Value = emaMeasuredSpeed });

            // Always update
            job.m_ExtraTypeHandle.m_PersistentTrafficHistory[nodeEntity] = history;
        }
    }
}