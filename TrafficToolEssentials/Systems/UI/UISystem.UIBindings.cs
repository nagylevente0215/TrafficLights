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

    // V443.39 (A-3 perf): Cached ScreenPoint dictionary and key map — eliminates
    // per-frame Dictionary allocation + 3x float.ToString string interpolation per position.
    // WorldPosition.key erzeugt pro Aufruf $"{x:0.0},{y:0.0},{z:0.0}" = 3 ToString + Interpolation.
    // Bei ~10 Positionen x 60fps = ~1800 Strings/s. Key-Cache: String wird pro Position EINMAL erzeugt.
    // Dictionary-Cache: kein new Dictionary<> pro Frame. Zusammen: 0.3-0.7 MB/s GC eliminiert.
    private Dictionary<string, UITypes.ScreenPoint> m_ScreenPointCache = new();
    private Dictionary<UITypes.WorldPosition, string> m_WorldPositionKeyCache = new();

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

    // V442.77: DynPhase-Kalibrierungs-Log — loggt die Kernzahlen der selektierten Kreuzung
    // genau EINMAL pro Berechnungsrunde (Rundenwechsel-Erkennung), nur bei aktivem Debug-Logging.
    private Entity m_DynPhaseLogEntity = Entity.Null;
    private byte m_DynPhaseLogRound = 0;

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

        // V442.77: DynPhase-Log-State — Entity-Referenz nach Load ungültig
        m_DynPhaseLogEntity = Entity.Null;
        m_DynPhaseLogRound = 0;

        // V443.39 (A-3 perf): ScreenPoint-Caches — WorldPositions aendern sich nach Load
        m_ScreenPointCache.Clear();
        m_WorldPositionKeyCache.Clear();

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
        
        // V442.69: Dynamic Phase Durations
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSetDynamicPhaseMode", CallSetDynamicPhaseMode));
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallResetDynPhaseLearning", CallResetDynPhaseLearning)); // V442.96

        // Dashboard live updates — V443.38: Flag + Overlay-Refresh + State-Push (UISystem.GwDashboardBindings.cs);
        // bis V443.37 war m_GreenWaveDashboardActive ein reines Write-only-Feld ohne Leser.
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "SetDashboardActive", SetGreenWaveDashboardActive));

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

            // V426.53: Truncate to FixedString64Bytes capacity (max 61 UTF-8 bytes).
            // V443.37: FixedString64Bytes(string) wirft bei Ueberlauf NICHT (Decomp:
            // CopyFromTruncated, CheckCopyError ist [Conditional] — nie aktiv); dieses Gate
            // ist Netz-Sicherheit fuer korrekte Laengen, nicht Exception-Vermeidung.
            // V443.37: Kuerzen per StringInfo statt Substring — Surrogate-Pairs nicht zerschneiden.
            while (trimmed.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(trimmed) > 61)
            {
                var si = new System.Globalization.StringInfo(trimmed);
                if (si.LengthInTextElements <= 0) break;
                trimmed = si.SubstringByTextElements(0, si.LengthInTextElements - 1);
            }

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

            // V426.80 / V443.37: Hash-Cache invalidieren + IO-Binding Refresh nach Name-Aenderung.
            // Ohne die Hash-Invalidierung wird der gecachte JSON zurueckgegeben (Label ist NICHT
            // im Hash enthalten, nur VPH-Daten + TickCount) — der Name erschien erst nach ~10s.
            // V443.39 (B-2): Dieser Update()-Aufruf laeuft im Trigger-Kontext => der Getter baut hier
            // nicht mehr selbst, sondern stellt den Force-Refresh, den UISystem.OnUpdate im naechsten
            // Frame ausfuehrt (Hash ist dann int.MinValue => garantierter Rebuild + Push).
            m_LastIntersectionOverviewHash = int.MinValue;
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
                // Get total cycle duration + phase count from phases.
                // V442.93: ONE buffer lookup instead of two back-to-back identical
                // TryGetBuffer calls (same entity, same buffer — the second was a
                // leftover duplicate).
                // V443.55: GW-Kreuzungen zeigen die reale Festzeit-Formel (Min+1+Uebergang je Phase),
                // Nicht-GW-Kreuzungen behalten (Min+Max)/2 als Schaetzung (dort greift Max).
                // FORMEL-QUELLE: SyncGroupSystem.GwPhaseTicks (Min+1 + m_GwTransitionTicks).
                // Die Formel hier ist ein SPIEGEL — bei Aenderung an GwPhaseTicks/m_GwTransitionTicks
                // MUSS diese Stelle mitgezogen werden (Doktrin §6, geteilte Formel-Quellen).
                // m_GwTransitionTicks = 2 + ECT + 2 (Ending-Basis + ExtraClearTicks + Changing + Beginning).
                bool isGreenWave = ctl.IsGreenWaveMember(); // V446.0: Formel-Quelle (CTL)
                uint totalCycleDuration = 0;
                int phaseCount = 0;
                // V443.55: ECT-Wert aus Settings lesen (identisch zu SGS.UpdateSync + ExtraData)
                var settings = Mod.m_Settings;
                int uiEct = (settings != null && settings.m_ExtraClearTimeEnabled)
                    ? System.Math.Clamp(settings.m_ExtraClearTimeTicks, 0, 5) : 0;
                uint uiGwTransition = (uint)(2 + uiEct + 2); // Spiegel: SGS.m_GwTransitionTicks
                if (EntityManager.TryGetBuffer(m_SelectedEntity, true, out DynamicBuffer<CustomPhaseData> phaseBuffer))
                {
                    phaseCount = phaseBuffer.Length;
                    for (int i = 0; i < phaseBuffer.Length; i++)
                    {
                        if (isGreenWave)
                            totalCycleDuration += (uint)phaseBuffer[i].m_MinimumDuration + 1 + uiGwTransition;
                        else
                            totalCycleDuration += (uint)((phaseBuffer[i].m_MinimumDuration + phaseBuffer[i].m_MaximumDuration) / 2);
                    }
                }
                
                // V443.1 [2]: decode the sim-written chip log (CustomTrafficLights
                // .m_DynPhaseChipLog — one packed uint per chip, see field comment).
                // Delivered inside syncSettings, which exists in BOTH the Main and the
                // CustomPhase panel state — the old frontend-state history lost every
                // round that finished outside the Main state. r=round, i=phase index
                // (0xFF = quiet-round marker), d=applied delta in whole seconds.
                var dynPhaseChips = new object[ctl.m_DynPhaseChipLog.Length];
                for (int ci = 0; ci < ctl.m_DynPhaseChipLog.Length; ci++)
                {
                    uint chipEntry = ctl.m_DynPhaseChipLog[ci];
                    dynPhaseChips[ci] = new
                    {
                        r = (int)((chipEntry >> 16) & 0xFF),
                        i = (int)((chipEntry >> 8) & 0xFF),
                        d = (int)(sbyte)(chipEntry & 0xFF)
                    };
                }

                syncSettings = new
                {
                    syncGroupId = ctl.m_SyncGroupId,
                    useSyncedCycle = ctl.m_UseSyncedCycle,
                    cycleOffsetSeconds = ctl.m_CycleOffsetSeconds,
                    syncPhaseIndex = 0, // V443.13: ALWAYS P1 — display matches GetEffectiveSyncPhase
                    totalCycleDuration = totalCycleDuration,
                    phaseCount = phaseCount,
                    selectedEntityIndex = m_SelectedEntity.Index,  // Node ID for UI display
                    useSequentialPhases = ctl.m_UseSequentialPhases,
                    // V442.74: Dynamic Phase Durations — redesigned with progress indicator
                    dynamicPhaseMode = (int)ctl.m_DynamicPhaseMode,
                    dynPhaseRound = (int)ctl.m_DynPhaseRound,
                    // V442.85: Cycle-window progress — phase starts observed in the
                    // current window; the frontend renders "Zyklus X/Y" + a live window
                    // progress bar from these plus phaseCount (needed = phaseCount x
                    // cycles). Cycle count comes from the shared formula source
                    // CustomStateMachine.DynPhaseCyclesPerWindow (trigger + UI identical).
                    dynPhaseWindowChanges = (int)ctl.m_DynPhaseWindowChanges,
                    dynPhaseCyclesPerWindow = TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseCyclesPerWindow(
                        ctl.m_DynamicPhaseMode, ctl.m_DynPhaseRound),
                    // V443.7: mode-dependent calibration rounds — the frontend needs this
                    // to show the correct "Calibration X/N" indicator per mode.
                    dynPhaseCalibrationRounds = TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseCalibrationRounds(
                        ctl.m_DynamicPhaseMode),
                    // V442.89: "No room" diagnostic — every phase clamped to its band in
                    // the last calculation; the status card shows the LimitedHint line.
                    dynPhaseAllClamped = ctl.m_DynPhaseAllClamped,
                    // V443.1 [2]: backend chip history (decoded above)
                    dynPhaseChips
                };
                
                // Get all sync groups (with safety check)
                if (m_SyncGroupSystem != null)
                {
                    // V442.85 Kommentar-Fix: Gruppen kommen NICHT aus einer Datei (das war
                    // ein Alt-Stand) — EnsureGroupsLoaded rekonstruiert sie als Fallback aus
                    // den im Save embedded Intersection-Daten (Schema 7), falls Initialize
                    // noch nicht lief (fixes groups not showing right after game load).
                    m_SyncGroupSystem.EnsureGroupsLoaded();
                    
                    // V199.3: Use try-finally to ALWAYS dispose NativeArray
                    Unity.Collections.NativeArray<SyncGroup> groups = default;
                    try
                    {
                        groups = m_SyncGroupSystem.GetAllGroups(Allocator.Temp);
                        // V443.40 (N-1 Perf): Alle Gruppen-Mitgliederzahlen in EINEM Scan statt G separaten
                        // CountIntersectionsInGroup-Aufrufen (je ToEntityArray + Loop). Bei G=10 Gruppen
                        // und 200 Entities: 9 redundante Scans (~29 KB/s GC) eliminiert.
                        var groupMemberCounts = m_SyncGroupSystem.CountAllGroupMembers();
                        syncGroups = new object[groups.Length];
                        for (int i = 0; i < groups.Length; i++)
                        {
                        // V443.39 (B-1 Perf): Mitglieder-Details NUR fuer die Gruppe der selektierten Kreuzung.
                        // Frontend-Beweis [SICHER]: `intersections` wird ausschliesslich ueber `currentGroup`
                        // (= syncGroups.find(g => g.groupId === syncSettings.syncGroupId)) gelesen —
                        // GreenWavePanel.tsx:1512/1524/2223/2347; SyncSection.tsx:245 liest nur groupName/
                        // intersectionCount; die Gruppenliste (GreenWavePanel.tsx:2020-2085) nur groupId/
                        // groupName/intersectionCount/baseCycleDuration. Fremde Gruppen kosteten bisher je
                        // einen vollen CTL-Scan (GetIntersectionsInGroup: ToEntityArray + 2x List<uint> je
                        // Mitglied) PRO SEKUNDE — jetzt leeres Array (Interface-Feld ist optional).
                        bool isOwnGroup = groups[i].m_GroupId == ctl.m_SyncGroupId;
                        var intersections = isOwnGroup ? m_SyncGroupSystem.GetIntersectionsInGroup(groups[i].m_GroupId) : null;
                        int memberCount = intersections != null ? intersections.Count : 0;
                        var intersectionData = memberCount > 0 ? new object[memberCount] : System.Array.Empty<object>();
                        
                        // V211: Find reference offset for relative calculation
                        // Reference is the first after sorting (lowest offset)
                        ushort referenceOffset = 0;
                        for (int j = 0; j < memberCount; j++)
                        {
                            if (intersections[j].IsReference)
                            {
                                referenceOffset = intersections[j].CycleOffset;
                                break;
                            }
                        }
                        
                        for (int j = 0; j < memberCount; j++)
                        {
                            // V443.39 (B-1 Perf): Lane-Statistik je Mitglied (edgeCount/totalLanes/leftLanes/
                            // straightLanes/rightLanes/pedestrianLanes, "Extended stats V15") ERSATZLOS ENTFERNT —
                            // sie lief als volle NodeUtils.GetEdgeInfoList-Topologie-Analyse (managed, inkl.
                            // NativeList/HashMap-Allokationen) fuer JEDES Mitglied bei JEDEM 1-Hz-Refresh.
                            // Beweis "kein Konsument" [SICHER, zwei Methoden]: (1) src-Grep — die sechs Namen
                            // existieren nur als optionale Interface-Felder (GreenWavePanel.tsx IntersectionInfo),
                            // die Karten-Render-Stelle (GreenWavePanel.tsx:2223-2338) liest sie nicht;
                            // (2) dist-Bundle-Grep 0 Treffer (Kontrolle: `intersectionCount` 10 Treffer).
                            // Auch SyncGroupSystem.IntersectionInfo.EdgeCount/..LaneCount wurden nie befuellt.
                            // Gleiches Muster wie die V443.38-Entfernung von `pos` direkt darunter.

                            // V211: Calculate RELATIVE offset (my offset - reference offset)
                            // This matches what the backend actually does:
                            // - Reference: 0s (goes immediately)
                            // - Others: (their offset - reference offset) = actual wait time
                            ushort absOffset = intersections[j].CycleOffset;
                            int relativeOffset = absOffset - referenceOffset;
                            if (relativeOffset < 0) relativeOffset = 0; // Shouldn't happen, but safety

                            // V443.38 (M-8 Audit): pos-Feld + WorldPosition ENTFERNT — kein Frontend-Konsument;
                            // der vorherige Kommentar beschrieb eine nicht existierende Badge-Registrierung
                            // (stale Kommentar, aktive Falle). Overlay-Ringe laufen ueber das Backend
                            // (GwDashboardBindings.DrawGroupPhaseOverlay), nicht ueber Screen-Badges.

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
                                position = intersections[j].Position
                                // V443.39 (B-1): Extended stats (V15) entfernt — s. Kommentar am Schleifenkopf.
                            };
                        }
                        
                        syncGroups[i] = new
                        {
                            groupId = groups[i].m_GroupId,
                            groupName = groups[i].GetName(),
                            baseCycleDuration = groups[i].m_BaseCycleDuration,
                            // V443.39 (B-1): eigene Gruppe zaehlt aus der eben geholten Mitgliederliste.
                            // V443.40 (N-1): fremde Gruppen ueber den Batch-Cache (CountAllGroupMembers,
                            // EIN Scan fuer ALLE Gruppen statt je einem pro Gruppe).
                            intersectionCount = isOwnGroup ? memberCount : (groupMemberCounts.TryGetValue(groups[i].m_GroupId, out var gmc) ? gmc : 0),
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
                    // V443.42 (NF-1 Audit-Fix): CompleteDependency VOR den TypeHandle-Lookups —
                    // m_LaneObject/m_Controller/m_CarLane/m_SubLane werden von Sim-Jobs geschrieben
                    // (Fahrzeug-Navigation, LaneSystem). Ohne Complete koennten die Lookups stale
                    // oder inkonsistente Daten lesen (Bestand seit V179, gedeckt durch UISystem-
                    // Ordering NACH SimulationSystemGroup — aber KEIN Beweis, s. B-2 TypeHandle.cs:75-78).
                    CompleteDependency();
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

                // V442.77: DynPhase-Kalibrierungs-Log (Zessons [3]) — die Kernzahlen der
                // selektierten Kreuzung genau EINMAL pro Berechnungsrunde ins Log, sobald
                // Debug-Logging in den Options aktiv ist. Rundenwechsel-Erkennung über
                // (Entity, Round); StringBuilder-Alloc nur im Log-Fall (GC-harmlos, selten).
                // Einheiten: tgt/d in Sekunden, flow = dimensionsloser Durchfahrts-Anteil pro
                // Gruen-Tick (NICHT Meter — V443.45 DynPhase-Audit B-1, s. CSM:428-436),
                // dem = mittlere gewichtete Warteschlangen-Belegung des Fensters (DOMINANT).
                // V442.84 (Pre-Flight-Fund): Round FRISCH vom Entity lesen (V421.00-Muster) —
                // der UI-Cache m_CustomTrafficLights wird nur bei Selektion/Setter-Bindings
                // aktualisiert, NIE von der Simulation; mit Cache-Round feuerte der Log genau
                // einmal pro Selektion statt einmal pro Berechnungsrunde.
                if (Mod.IsDebugLoggingEnabled && hasPhaseBuffer
                    && EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var dynLogCtl)
                    && dynLogCtl.m_DynamicPhaseMode > 0
                    && (m_SelectedEntity != m_DynPhaseLogEntity
                        || dynLogCtl.m_DynPhaseRound != m_DynPhaseLogRound))
                {
                    // V442.96: "(sel)"-Marker — der Dedup-Zustand ist EIN (Entity, Round)-Paar;
                    // ein Selektions-Wechsel zurueck auf eine Kreuzung loggt deren letzte Runde
                    // ERNEUT (bitgleiche Zahlen). Ohne Marker las sich das in der Testrunden-
                    // Auswertung wie eine doppelt gelaufene Berechnung.
                    bool dynLogBySelection = m_SelectedEntity != m_DynPhaseLogEntity;
                    m_DynPhaseLogEntity = m_SelectedEntity;
                    m_DynPhaseLogRound = dynLogCtl.m_DynPhaseRound;
                    var dynSb = new System.Text.StringBuilder(256);
                    // V443.11: calibRounds + cycles im Log — damit die Testrunde verifizieren
                    // kann, ob die modus-abhaengige Kalibrierung (V443.7) korrekt greift.
                    int logCalibRounds = TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseCalibrationRounds(dynLogCtl.m_DynamicPhaseMode);
                    int logCycles = TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseCyclesPerWindow(dynLogCtl.m_DynamicPhaseMode, dynLogCtl.m_DynPhaseRound);
                    dynSb.Append($"[DynPhase] E{m_SelectedEntity.Index} mode={dynLogCtl.m_DynamicPhaseMode} round={dynLogCtl.m_DynPhaseRound} calib={logCalibRounds} cyc={logCycles}{(dynLogBySelection ? " (sel)" : "")}");
                    for (int i = 0; i < phaseStatsBuffer.Length; i++)
                    {
                        var p = phaseStatsBuffer[i];
                        // V443.12: (q=…) qv=… entfernt (V443.0 DIAG-Rueckbau, Kalibrierung
                        // abgeschlossen — Queue-Felder bleiben im Struct fuer kuenftige Diagnose).
                        // V443.15 F-3: [L] marker for locked phases — testrunde can distinguish
                        // locked (vanilla formula, d≈0) from flex (EMA-smoothed, d varies).
                        string lockMarker = (p.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0 ? "[L]" : "";
                        // V443.16 F3-FIX: q=total(direct+chain) — m_QueueVehicles INCLUDES chain.
                        // Show direct separately so the testrunde can measure chain contribution.
                        int directVehicles = System.Math.Max(0, (int)p.m_QueueVehicles - (int)p.m_ChainVehicles);
                        string chainSuffix = p.m_ChainVehicles > 0 ? $"({directVehicles}+{p.m_ChainVehicles}c)" : $"{p.m_QueueVehicles}";
                        dynSb.Append($" | P{i + 1}{lockMarker}: tgt={p.m_TargetDuration:F1} d={p.m_LastCalcDelta:+0.0;-0.0} flow={p.m_LastFlowRate:F1} dem={p.m_LastAvgDemand:F1} q={chainSuffix}");
                    }
                    Mod.LogDebug(dynSb.ToString());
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
                            targetDelta = phase.m_LastCalcDelta, // V442.76: DynPhase trend
                            dynFlowRate = phase.m_LastFlowRate,   // V442.77: calibration diagnostics
                            dynAvgDemand = phase.m_LastAvgDemand, // V442.77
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
                            excludeFromDynPhase = (phase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0, // V443.15 I-1.12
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
            // Green Wave Button - always visible, but disabled if CustomPhase not active.
            // V442.92 HARD EXCLUSIVITY: also disabled while self-adjusting phases
            // actively work (mode > 0 and not already in a group — a legacy hybrid
            // keeps access so the group can still be left, no deadlock). Fresh entity
            // read: the sim-side healing writes the entity, never the UI cache. This
            // value gates EVERY GW button instance (traffic-panel + legacy content.tsx).
            bool isCustomPhaseActive = m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase;
            bool gwBlockedByDynPhase = EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var gwGateCtl)
                && gwGateCtl.m_DynamicPhaseMode > 0
                && !gwGateCtl.IsGreenWaveMember(); // V446.0: Formel-Quelle (CTL)
            menu.items.Add(new UITypes.ItemButton{
                label = "GreenWaveButton",
                key = "greenwave",
                value = isCustomPhaseActive && !gwBlockedByDynPhase ? "open" : "disabled",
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
            // V451.0 (Polish B-8): Exists-Guard wie RS-C1/RS-C2 oben — der CustomPhase-Zweig hatte keinen. Erreichbar
            // [SICHER am Code]: Editor offen (State CustomPhase), Kreuzung abgerissen; der ERSTE Zugriff (RS-C1 in
            // UpdateEntity, RS-C3 in RedrawGizmo oder der Guard am Kopf dieser Methode) setzt m_SelectedEntity auf
            // Null, OHNE den State zu wechseln; der NAECHSTE GetMainPanel (Dashboard-Takt in OnUpdate laeuft
            // unabhaengig von der Selektion) sprang dann hierher und rief AddBuffer auf Entity.Null — im Editor
            // eine Exception im Binding-Getter, im Player-Build (keine Entity-Existenz-Checks) ein Structural Change
            // auf einer nicht existierenden Entity. Jetzt dieselbe Antwort wie RS-C2: leeres JSON.
            if (!HasValidSelectedEntity())
            {
                m_SelectedEntity = Entity.Null;
                return "{}";
            }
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
                    targetDelta = customPhaseDataBuffer[i].m_LastCalcDelta, // V442.76: DynPhase trend
                    dynFlowRate = customPhaseDataBuffer[i].m_LastFlowRate,   // V442.77: calibration diagnostics
                    dynAvgDemand = customPhaseDataBuffer[i].m_LastAvgDemand, // V442.77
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
                    excludeFromDynPhase = (customPhaseDataBuffer[i].m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0, // V443.15 I-1.12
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
        // V443.39 (A-3 perf): Dictionary + String-Key-Cache statt pro-Frame-Allokation.
        // Vorher: new Dictionary + implicit operator string (3x float.ToString + Interpolation)
        // pro Position pro Frame = 0.3-0.7 MB/s GC. Jetzt: Dictionary wird wiederverwendet (Clear),
        // String-Keys werden pro WorldPosition EINMAL erzeugt und gecacht.
        m_ScreenPointCache.Clear();
        m_Camera = Camera.main;
        m_ScreenHeight = Screen.height;
        // V421.11: Kamerahöhe für Zoom-basierte Panel-Skalierung
        float cameraHeight = m_Camera.transform.position.y;
        foreach (var wp in m_WorldPositionList)
        {
            // V443.39: Key-Cache — WorldPosition.key erzeugt pro Aufruf einen neuen String;
            // Positionen aendern sich nur bei Add/Remove (Selektion), nicht pro Frame.
            if (!m_WorldPositionKeyCache.TryGetValue(wp, out var key))
            {
                key = wp.key;
                m_WorldPositionKeyCache[wp] = key;
            }
            if (!m_ScreenPointCache.ContainsKey(key))
            {
                m_ScreenPointCache[key] = new UITypes.ScreenPoint(m_Camera.WorldToScreenPoint(wp), m_ScreenHeight, cameraHeight);
            }
        }
        return m_ScreenPointCache;
    }

    protected Dictionary<Entity, NativeArray<NodeUtils.EdgeInfo>> GetEdgeInfo()
    {
        return m_EdgeInfoDictionary;
    }

    protected string CallMainPanelUpdatePattern(string input)
    {
        // V442.94: Exists-Guard (bulldoze race) — the CustomPhase branch below calls
        // AddComponent on the selected entity, which throws when it was destroyed.
        if (!HasValidSelectedEntity())
        {
            return "";
        }

        UITypes.ItemRadio pattern = JsonConvert.DeserializeObject<UITypes.ItemRadio>(input);

        // V420.19C: Reset editing index when leaving CustomPhase pattern
        var oldPattern = m_CustomTrafficLights.GetPatternOnly();
        var newPatternValue = uint.Parse(pattern.value);
        var newPattern = (CustomTrafficLights.Patterns)(newPatternValue & 0x0000FFFF);
        uint gwGroupIdBeforePatternSwitch = 0; // V449.1 (P-1): gesetzt im GW-Austritts-Block unten
        if (oldPattern == CustomTrafficLights.Patterns.CustomPhase && newPattern != CustomTrafficLights.Patterns.CustomPhase)
        {
            UpdateActiveEditingCustomPhaseIndex(-1);
            UpdateActiveViewingCustomPhaseIndex(-1);
            // V443.33 (H-1 Fable-Deep-Audit): DynPhase ENTITY-DIREKT deaktivieren beim
            // Pattern-Wechsel. Der alte Fix (V443.16 F-1) mutierte nur den Cache —
            // UpdateEntity() las danach den Live-Wert (mode>0) via CopyDynPhaseRuntimeFrom
            // und ueberschrieb den Cache. Jetzt: ctl frisch vom Entity lesen, mode=0 setzen,
            // Restore (Snapshot freigeben), zurueckschreiben, Cache nachziehen.
            // Muster: CallSetDynamicPhaseMode (Entity-direkt + Cache-Refresh).
            var liveCtl = EntityManager.GetComponentData<CustomTrafficLights>(m_SelectedEntity);
            if (liveCtl.m_DynamicPhaseMode > 0
                && EntityManager.TryGetBuffer<CustomPhaseData>(m_SelectedEntity, false, out var dynPhaseBuf))
            {
                liveCtl.SetDynamicPhaseMode(0);
                TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestorePhases(ref liveCtl, dynPhaseBuf);
                liveCtl.m_DynPhaseNeedsReset = false;
                EntityManager.SetComponentData(m_SelectedEntity, liveCtl);
                m_CustomTrafficLights.CopyDynPhaseRuntimeFrom(liveCtl);
            }
            // V449.1 (P-1): GW-Austritt beim Pattern-Wechsel weg von CustomPhase. Eine CustomPhase-
            // Kreuzung in einer GW-Gruppe laeuft nach dem Wechsel auf SplitPhasing/Vanilla im PTLS-
            // Vanilla-Pfad, aber SyncGroupSystem behandelt sie weiterhin als GW-Mitglied (IsGreenWave-
            // Member prueft nur UseSyncedCycle + SyncGroupId, nicht das Pattern). Sie kann Referenz
            // werden und im Vanilla-Takt ticken — die gesamte Gruppe desynchronisiert (P-1-Fund,
            // Opus-Analyse 2026-10-13).
            // V458.1 [SELBSTKORREKTUR]: V449.1-ClearSyncMembership auf dem UI-Cache war ein No-Op —
            // UpdateEntity (Z.894-898) liest Sync-Felder FRISCH vom Entity und ueberschreibt den Cache
            // (V426.85-Muster: "Sync-Felder IMMER frisch vom Entity"). Fix: RemoveIntersectionFromGroup
            // schreibt DIREKT auf die Entity (Lookup-Write), dann sieht der Fresh-Read die geclarten Felder.
            // Cache-Clear bleibt fuer m_ManualSignalGroup (nicht vom Fresh-Read abgedeckt).
            if (m_CustomTrafficLights.IsGreenWaveMember())
            {
                gwGroupIdBeforePatternSwitch = m_CustomTrafficLights.m_SyncGroupId;
                m_SyncGroupSystem.RemoveIntersectionFromGroup(m_SelectedEntity);
                m_CustomTrafficLights.ClearSyncMembership();
            }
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
        // V458.1: SGS-Pflege NACH UpdateEntity — Gruppe braucht Resync + BaseCycle-Update nach
        // dem Austritt (RemoveIntersectionFromGroup hat die Entity DIREKT gecleart, UpdateEntity
        // hat den Fresh-Read gemacht). Muster: CallRemoveIntersectionFromGroup.
        if (gwGroupIdBeforePatternSwitch > 0)
        {
            m_SyncGroupSystem.ForceGroupResync(gwGroupIdBeforePatternSwitch);
            m_SyncGroupSystem.UpdateGroupBaseCycle(gwGroupIdBeforePatternSwitch);
            m_SyncGroupSystem.SetCycleWarningsDirty();
        }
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
        // V452.1 (B-9): HasValidSelectedEntity statt nur != Entity.Null — Konsistenz mit allen anderen
        // Handlern (V442.94-Muster). EntityManager.RemoveComponent ist zwar im Release-Build auf
        // zerstoerten Entities ein Silent NOP (Entities-Decomp EntityComponentStore.cs:3783-3790), aber
        // das ist ein Implementierungsdetail, kein API-Vertrag; im Editor-Build wuerde es eine Exception
        // werfen. Defense-in-Depth: der Guard kostet nichts und schliesst den letzten Loch-Kandidaten.
        if (HasValidSelectedEntity())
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
        if (m_CustomTrafficLights.IsGreenWaveMember()) // V446.0: Formel-Quelle (CTL) — stand hier in vertauschter Reihenfolge
        {
            uint groupId = m_CustomTrafficLights.m_SyncGroupId;
            m_SyncGroupSystem.UpdateGroupBaseCycle(groupId); // BaseCycle-Anzeige aktualisieren
            m_SyncGroupSystem.ForceGroupResync(groupId);     // gruppenweiter BARRIER-Neustart (V443.41: setzt intern CycleWarningsDirty)
        }

        // V442.79: DynPhase-Messfenster nach Struktur-Edit neu starten (Zessons [2]).
        // Das laufende Fenster wuerde alte und neue Kreuzungs-Topologie fuer eine
        // Berechnungsrunde mischen. Entity-DIREKT geschrieben (Muster
        // CallSetDynamicPhaseMode) — UpdateEntity ist an dieser Stelle bereits gelaufen,
        // eine reine Cache-Mutation ginge verloren. V442.86 Kommentar-Fix: Der Reset
        // markiert das Fenster DIRTY (V442.85) — der naechste Calculate-Tick nullt
        // Akkus + Zaehler und startet ein frisches Zyklen-Fenster; Round bleibt.
        if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var dynCtl))
        {
            // V443.13: Struktur-Edit setzt SyncPhaseIndex IMMER auf 0 (P1) — ein Paste/Add/Delete
            // aendert die Phasen-Struktur; ein staler non-zero Index wuerde den GW-Deadlock
            // verursachen. Defensiv: auch wenn GetEffectiveSyncPhase hardcoded 1 liefert, soll
            // der gespeicherte Wert konsistent sein (Anzeige, Serialisierung).
            dynCtl.SetSyncPhaseIndex(0);
            m_CustomTrafficLights.SetSyncPhaseIndex(0);

            // V442.96: Ein Struktur-Edit invalidiert den Learned-State IMMER — auch bei
            // AUSGESCHALTETER Automatik (Fingerprint-Zweck: User deaktiviert, editiert
            // Phasen, reaktiviert => die gelernten Targets passen nicht mehr zur neuen
            // Struktur; der reine phaseCount-Vergleich finge Remove+Add-Kombinationen
            // gleicher Endzahl nicht). Bei aktiver Automatik ist das folgenlos: der
            // naechste Deaktivierungs-Restore stempelt den Fingerprint frisch.
            bool ctlChanged = dynCtl.m_DynPhaseLearnedPhaseCount != 0;
            dynCtl.m_DynPhaseLearnedPhaseCount = 0;
            m_CustomTrafficLights.m_DynPhaseLearnedPhaseCount = 0; // Cache konsistent halten
            // V443.0 DIAG: Invalidierung sichtbar machen — Testpunkte pruefen "KEIN Resume
            // nach Struktur-Edit"; ohne diese Zeile waere nur die ABWESENHEIT des
            // Resume-Logs der Beleg (kein Beweis).
            if (ctlChanged && Mod.IsDebugLoggingEnabled)
                Mod.LogDebug($"[DynPhase] Entity={m_SelectedEntity.Index}: learned state invalidated (phase topology changed)");

            if (dynCtl.m_DynamicPhaseMode > 0)
            {
                dynCtl.ResetDynPhaseWindow();
                m_CustomTrafficLights.ResetDynPhaseWindow(); // Cache konsistent halten
                ctlChanged = true;

                // V442.90: added/pasted phases carry foreign user values — snapshot +
                // neutralize them immediately (pause-safe; the dirty guard covers the
                // same case sim-side as a fallback). No-op for existing phases.
                if (EntityManager.TryGetBuffer(m_SelectedEntity, false, out DynamicBuffer<CustomPhaseData> topoBuffer))
                {
                    TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseTakeoverPhases(topoBuffer);
                }
            }
            if (ctlChanged)
            {
                EntityManager.SetComponentData(m_SelectedEntity, dynCtl);
            }
        }
    }

    /// <summary>
    /// V442.98 (Zessons-Frage "sind Umbauten bedacht?"): A LANE-ASSIGNMENT edit
    /// (edge/sublane group masks — which lanes are green in which phase) changes the
    /// phase DEFINITION without changing the phase count: the learned targets then
    /// describe an intersection that no longer exists, and a running measurement
    /// window mixes old and new assignment. This is the DynPhase-only subset of
    /// NotifyPhaseTopologyChanged: fingerprint always invalidated (also with the
    /// mode off — the [7] criterion "Rahmenbedingungen geaendert"), window dirty
    /// while active. Deliberately WITHOUT the GW part (UpdateGroupBaseCycle/
    /// ForceGroupResync): mask edits do not change the cycle length, and mask edits
    /// come in click SERIES — a group-wide resync per click would thrash (same
    /// reasoning as the duration-slider exemption documented on
    /// NotifyPhaseTopologyChanged). Idempotent per click, entity-direct + cache
    /// (UpdateEntity has already run when this is called — Notify pattern).
    /// V443.1 [3]: also called for phase PRIORITY-OPTION edits (Prioritise* keys in
    /// CallUpdateCustomPhaseData) — since the options modulate the demand weights
    /// (AccumulateDynPhaseDemand), a running window must not integrate two weight
    /// regimes, and learned targets from the old regime must not resume. The reason
    /// parameter only labels the debug log line.
    /// </summary>
    private void NotifyPhaseAssignmentChanged(string reason = "lane assignment changed")
    {
        if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var dynCtl))
        {
            bool ctlChanged = dynCtl.m_DynPhaseLearnedPhaseCount != 0;
            dynCtl.m_DynPhaseLearnedPhaseCount = 0;
            m_CustomTrafficLights.m_DynPhaseLearnedPhaseCount = 0; // Cache konsistent halten
            // V443.0 DIAG: Invalidierung sichtbar machen (Testpunkt ix — Spur-Umbau
            // darf kein Resume mehr erlauben; die Zeile ist der positive Beleg).
            if (ctlChanged && Mod.IsDebugLoggingEnabled)
                Mod.LogDebug($"[DynPhase] Entity={m_SelectedEntity.Index}: learned state invalidated ({reason})");
            if (dynCtl.m_DynamicPhaseMode > 0)
            {
                dynCtl.ResetDynPhaseWindow();
                m_CustomTrafficLights.ResetDynPhaseWindow(); // Cache konsistent halten
                ctlChanged = true;
            }
            if (ctlChanged)
            {
                EntityManager.SetComponentData(m_SelectedEntity, dynCtl);
            }
        }
    }

    /// <summary>
    /// V442.94: Bulldoze-race guard for UI call handlers that structurally mutate
    /// the selected intersection. The panel can stay open (and clicks can fire) for
    /// a binding cycle after the selected node was destroyed — AddBuffer/AddComponent
    /// on a destroyed entity THROW. Main-thread only, so within one handler there is
    /// no TOCTOU: a single check at the top covers the whole call.
    /// </summary>
    private bool HasValidSelectedEntity()
    {
        return m_SelectedEntity != Entity.Null && EntityManager.Exists(m_SelectedEntity);
    }

    /// <summary>
    /// V442.94 (ECS-Konformitaet, verallgemeinert den V442.93-Paste-Fix): ensures the
    /// three custom-phase buffers exist, THEN acquires all handles. AddBuffer is a
    /// STRUCTURAL CHANGE and invalidates every previously acquired DynamicBuffer
    /// handle — CallRemoveCustomPhase/CallDeletePhases operated on stale handles
    /// whenever a mask buffer was missing on the target (editor:
    /// InvalidOperationException; shipped build without safety checks: silent
    /// foreign-memory access). GetBuffer performs no structural change, so the
    /// three handles acquired at the end stay valid side by side; buffer GROWTH
    /// inside the caller does not invalidate sibling handles.
    /// Returns false when no valid entity is selected (Entity.Null or destroyed).
    /// </summary>
    private bool TryGetPhaseEditBuffers(out DynamicBuffer<CustomPhaseData> phases,
        out DynamicBuffer<EdgeGroupMask> edgeMasks, out DynamicBuffer<SubLaneGroupMask> subLaneMasks)
    {
        phases = default;
        edgeMasks = default;
        subLaneMasks = default;
        if (!HasValidSelectedEntity())
        {
            return false;
        }
        if (!EntityManager.HasBuffer<CustomPhaseData>(m_SelectedEntity))
        {
            EntityManager.AddBuffer<CustomPhaseData>(m_SelectedEntity);
        }
        if (!EntityManager.HasBuffer<EdgeGroupMask>(m_SelectedEntity))
        {
            EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
        }
        if (!EntityManager.HasBuffer<SubLaneGroupMask>(m_SelectedEntity))
        {
            EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
        }
        phases = EntityManager.GetBuffer<CustomPhaseData>(m_SelectedEntity);
        edgeMasks = EntityManager.GetBuffer<EdgeGroupMask>(m_SelectedEntity);
        subLaneMasks = EntityManager.GetBuffer<SubLaneGroupMask>(m_SelectedEntity);
        return true;
    }

    protected string CallAddCustomPhase(string input)
    {
        // V442.94: Exists-Guard (bulldoze race) — AddBuffer on a destroyed entity throws.
        if (HasValidSelectedEntity())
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
        // V442.94: TryGetPhaseEditBuffers = Exists-Guard + ensure-all-then-acquire.
        // The old form acquired the CPD buffer FIRST and AddBuffer'd missing mask
        // buffers AFTERWARDS — a structural change that invalidated the CPD handle
        // (and the edge handle before its SwapBit) on targets missing a mask buffer.
        if (TryGetPhaseEditBuffers(out var customPhaseDataBuffer, out var edgeGroupMaskBuffer, out var subLaneGroupMaskBuffer))
        {
            // V420.19C: Bounds check to prevent IndexOutOfRange
            if (value.index < 0 || value.index >= customPhaseDataBuffer.Length)
            {
                return "";
            }

            customPhaseDataBuffer.RemoveAt(value.index);

            for (int i = value.index; i < 16; i++)
            {
                CustomPhaseUtils.SwapBit(subLaneGroupMaskBuffer, i, i + 1);
                CustomPhaseUtils.SwapBit(edgeGroupMaskBuffer, i, i + 1);
            }

            // V443.13: V426.83 SyncPhaseIndex-Remap ENTFERNT — die Sync-Phase ist IMMER P1
            // (positional, nicht content-gebunden). Die alte Remap-Logik erzeugte non-zero
            // Werte die den GW-Deadlock verursachten. GetEffectiveSyncPhase gibt jetzt
            // hardcoded 1 zurueck; der gespeicherte Wert ist irrelevant.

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
        // V442.94: TryGetPhaseEditBuffers = Exists-Guard + ensure-all-then-acquire
        // (AddBuffer on a destroyed entity throws; interleaved AddBuffer calls
        // invalidated sibling handles — see helper doc).
        if (TryGetPhaseEditBuffers(out var customPhaseDataBuffer, out var edgeGroupMaskBuffer, out var subLaneGroupMaskBuffer))
        {
            // V420.19C: Bounds check to prevent IndexOutOfRange
            if (value.index1 < 0 || value.index2 < 0 ||
                value.index1 >= customPhaseDataBuffer.Length ||
                value.index2 >= customPhaseDataBuffer.Length)
            {
                return "";
            }

            (customPhaseDataBuffer[value.index2], customPhaseDataBuffer[value.index1]) = (customPhaseDataBuffer[value.index1], customPhaseDataBuffer[value.index2]);

            CustomPhaseUtils.SwapBit(edgeGroupMaskBuffer, value.index1, value.index2);
            CustomPhaseUtils.SwapBit(subLaneGroupMaskBuffer, value.index1, value.index2);

            // V443.13: V426.83 SyncPhaseIndex-Swap-Remap ENTFERNT — Sync-Phase ist IMMER P1.
            // Die alte Remap folgte dem Phasen-INHALT beim Swap, aber GW braucht die
            // POSITION (alle Kreuzungen muessen gleichzeitig in ihrer ersten Phase sein).
            // Ein Swap P1<->P3 setzte SyncPhaseIndex auf 2 → GW-Deadlock.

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
        // V442.94: Exists-Guard (bulldoze race) — AddBuffer on a destroyed entity throws.
        if (!HasValidSelectedEntity())
        {
            return "";
        }

        EdgeGroupMask[] groupMaskArray = JsonConvert.DeserializeObject<EdgeGroupMask[]>(input);
        // V459.2.6 (LSD-11): BEIDE Mask-Buffer zuerst sicherstellen, DANN die Handles holen — AddBuffer ist ein STRUCTURAL CHANGE und
        // wuerde einen zuvor geholten Handle invalidieren (V442.94-Muster "ensure-all-then-acquire", s. TryGetPhaseEditBuffers).
        // Der SubLane-Buffer wird fuers Seeding unten gebraucht (Umschalten einer Edge auf PerLaneSignal); fehlte er bisher, legte
        // der erste Lane-Klick ihn an — jetzt gibt es ihn schon, bevor eine Edge "entkoppelt" wird.
        if (!EntityManager.HasBuffer<EdgeGroupMask>(m_SelectedEntity))
        {
            EntityManager.AddBuffer<EdgeGroupMask>(m_SelectedEntity);
        }
        if (!EntityManager.HasBuffer<SubLaneGroupMask>(m_SelectedEntity))
        {
            EntityManager.AddBuffer<SubLaneGroupMask>(m_SelectedEntity);
        }
        DynamicBuffer<EdgeGroupMask> groupMaskBuffer = EntityManager.GetBuffer<EdgeGroupMask>(m_SelectedEntity, false);
        DynamicBuffer<SubLaneGroupMask> subLaneMaskBuffer = EntityManager.GetBuffer<SubLaneGroupMask>(m_SelectedEntity, false);

        foreach (var newValue in groupMaskArray)
        {
            int index = CustomPhaseUtils.TryGet(groupMaskBuffer, newValue, out EdgeGroupMask oldValue);
            EdgeGroupMask stored = new EdgeGroupMask(oldValue, newValue);
            // V459.2.6: "Unlink" = PerLaneSignal wird NEU gesetzt (der Eintrag hatte es nicht). Ab dann liest ProcessLanes die Masken je
            // SubLane — ohne SubLane-Eintraege waeren ALLE Lanes der Edge sofort dauerrot und das Panel zeigte "alles Stop", bis jede
            // Spur neu zugewiesen ist (LSD-11: sah aus wie Datenverlust). Die Lanes uebernehmen deshalb die Maske, die ProcessLanes
            // bisher fuer sie gewaehlt hat.
            bool perLaneActivated = (stored.m_Options & EdgeGroupMask.Options.PerLaneSignal) != 0
                && (index < 0 || (oldValue.m_Options & EdgeGroupMask.Options.PerLaneSignal) == 0);
            if (index >= 0)
            {
                groupMaskBuffer[index] = stored;
            }
            else
            {
                groupMaskBuffer.Add(stored);
            }
            if (perLaneActivated)
            {
                SeedSubLaneMasksFromEdgeMask(in stored, subLaneMaskBuffer);
            }
        }

        UpdateEdgeInfo(m_SelectedEntity);
        UpdateEntity();
        NotifyPhaseAssignmentChanged(); // V442.98: Spur-Zuordnung = Phasen-Definition geaendert

        return "";
    }

    /// <summary>
    /// V459.2.6 (LSD-11, Seeding beim Umschalten auf PerLaneSignal): legt fuer jede SubLane der Edge, die noch KEINEN Eintrag hat, einen
    /// an, der die Maske uebernimmt, die der Edge-Zweig von ProcessLanes bisher fuer sie gewaehlt hat (Formel-Quelle
    /// CustomPhaseUtils.SeedSubLaneMask) — das Verhalten bleibt im Moment des Umschaltens UNVERAENDERT. Bestandsschutz: Lanes mit
    /// vorhandenem Eintrag (frueheres Unlink -> Link -> Unlink) behalten ihre eigene Konfiguration, es wird nie ueberschrieben.
    /// Die Lane-Liste kommt aus dem EdgeInfo-Cache der Selektion (dieselbe Wahrheit wie das Panel: SubLaneInfo), die Typ-Entscheidungen
    /// (PublicOnly, Stop-/NonStop-Linie, zustaendige Edge einer Crosswalk) aus denselben Quellen wie ProcessLanes
    /// (CarLane.PublicOnly, NodeUtils.IsCrossingStopLine, GetLaneConnectionFromNodeSubLane mit der Source-vor-Dest-Regel).
    /// </summary>
    private void SeedSubLaneMasksFromEdgeMask(in EdgeGroupMask edgeMask, DynamicBuffer<SubLaneGroupMask> subLaneMaskBuffer)
    {
        if (!m_EdgeInfoDictionary.TryGetValue(m_SelectedEntity, out var edgeInfoArray) || !edgeInfoArray.IsCreated)
        {
            return;
        }
        int edgeIdx = -1;
        for (int i = 0; i < edgeInfoArray.Length; i++)
        {
            if (edgeInfoArray[i].m_Edge == edgeMask.m_Edge)
            {
                edgeIdx = i;
                break;
            }
        }
        if (edgeIdx < 0 || !edgeInfoArray[edgeIdx].m_SubLaneInfoList.IsCreated)
        {
            return;
        }
        NativeArray<NodeUtils.SubLaneInfo> subLaneInfos = edgeInfoArray[edgeIdx].m_SubLaneInfoList;

        // Lookups frisch (Sim-Jobs schreiben LaneSignal/Lanes — Muster GetMainPanel: Complete VOR den TypeHandle-Lookups)
        CompleteDependency();
        m_TypeHandle.Update(this);

        bool anyPedestrian = false;
        for (int i = 0; i < subLaneInfos.Length; i++)
        {
            if (subLaneInfos[i].m_PedestrianLaneCount > 0)
            {
                anyPedestrian = true;
                break;
            }
        }
        NativeHashMap<Entity, NodeUtils.LaneConnection> laneConnectionMap = default;
        try
        {
            if (anyPedestrian
                && m_TypeHandle.m_SubLane.TryGetBuffer(m_SelectedEntity, out DynamicBuffer<SubLane> nodeSubLanes)
                && m_TypeHandle.m_ConnectedEdge.TryGetBuffer(m_SelectedEntity, out DynamicBuffer<ConnectedEdge> connectedEdges))
            {
                laneConnectionMap = NodeUtils.GetLaneConnectionMap(Allocator.Temp, nodeSubLanes, connectedEdges, m_TypeHandle.m_SubLane, m_TypeHandle.m_Lane, m_TypeHandle.m_PedestrianLane);
            }
            for (int i = 0; i < subLaneInfos.Length; i++)
            {
                NodeUtils.SubLaneInfo subLaneInfo = subLaneInfos[i];
                if (CustomPhaseUtils.TryGet(subLaneMaskBuffer, subLaneInfo.m_SubLane, subLaneInfo.m_Position, out SubLaneGroupMask _) >= 0)
                {
                    continue; // Bestandsschutz: diese Lane hat schon eine eigene Konfiguration
                }
                bool hasCar = subLaneInfo.m_CarLaneLeftCount + subLaneInfo.m_CarLaneStraightCount + subLaneInfo.m_CarLaneRightCount + subLaneInfo.m_CarLaneUTurnCount > 0;
                bool hasTrack = subLaneInfo.m_TrackLaneLeftCount + subLaneInfo.m_TrackLaneStraightCount + subLaneInfo.m_TrackLaneRightCount > 0;
                bool hasPedestrian = subLaneInfo.m_PedestrianLaneCount > 0;
                bool stopLine = false;
                if (hasPedestrian)
                {
                    // Eine Crosswalk steht in der SubLaneInfoList BEIDER Edges, die sie beruehrt; ProcessLanes nimmt die Maske der
                    // Source-Edge (Fallback Dest-Edge). Nur die zustaendige Edge seedet — sonst bekaeme sie die Maske der falschen.
                    if (laneConnectionMap.IsCreated)
                    {
                        NodeUtils.LaneConnection laneConnection = NodeUtils.GetLaneConnectionFromNodeSubLane(subLaneInfo.m_SubLane, laneConnectionMap, true);
                        Entity owner = laneConnection.m_SourceEdge == Entity.Null ? laneConnection.m_DestEdge : laneConnection.m_SourceEdge;
                        hasPedestrian = owner == edgeMask.m_Edge;
                    }
                    else
                    {
                        hasPedestrian = false;
                    }
                    if (hasPedestrian)
                    {
                        stopLine = NodeUtils.IsCrossingStopLine(subLaneInfo.m_SubLane, edgeMask.m_Edge, m_TypeHandle.m_Lane, m_TypeHandle.m_LaneOverlap, m_TypeHandle.m_SubLane);
                    }
                }
                if (!hasCar && !hasTrack && !hasPedestrian)
                {
                    continue; // kein Maskenziel (z.B. nur Fahrrad-Zaehler) — kein Eintrag, wie bisher
                }
                bool publicOnly = hasCar && m_TypeHandle.m_CarLane.TryGetComponent(subLaneInfo.m_SubLane, out CarLane carLane) && (carLane.m_Flags & CarLaneFlags.PublicOnly) != 0;
                subLaneMaskBuffer.Add(CustomPhaseUtils.SeedSubLaneMask(subLaneInfo.m_SubLane, subLaneInfo.m_Position, in edgeMask, hasCar, publicOnly, hasTrack, hasPedestrian, stopLine));
            }
        }
        finally
        {
            if (laneConnectionMap.IsCreated)
            {
                laneConnectionMap.Dispose();
            }
        }
    }

    protected string CallUpdateSubLaneGroupMask(string input)
    {
        // V442.94: Exists-Guard (bulldoze race) — AddBuffer on a destroyed entity throws.
        if (!HasValidSelectedEntity())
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
        NotifyPhaseAssignmentChanged(); // V442.98: Spur-Zuordnung = Phasen-Definition geaendert

        return "";
    }

    protected string CallUpdateCustomPhaseData(string jsonString)
    {
        var input = JsonConvert.DeserializeObject<UITypes.UpdateCustomPhaseData>(jsonString);
        // V442.94: Exists-Guard (bulldoze race) — the AddBuffer fallback below throws
        // on a destroyed entity.
        if (HasValidSelectedEntity())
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

            // V442.90 defense-in-depth (Zessons "entweder Slider ODER Automatik"):
            // while the self-adjusting mode is active, Min/Max/Multiplier belong to
            // the automation (takeover holds them at 8/90/1.0; the frontend locks
            // the sliders). Reject writes here too, so no alternate UI path can
            // desync the automation band from the locked sliders.
            // V443.15 I-1.11 (N-1): LOCKED phases keep their sliders active — the lock
            // IS the exception to the slider-lock. The user controls their locked phases.
            if ((input.key == "MinimumDuration" || input.key == "MaximumDuration" || input.key == "TargetDurationMultiplier")
                && EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var dynGuardCtl)
                && dynGuardCtl.m_DynamicPhaseMode > 0)
            {
                var guardPhase = customPhaseDataBuffer[index];
                if ((guardPhase.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) == 0)
                    return ""; // reject for UNLOCKED phases only
            }

            var newValue = customPhaseDataBuffer[index];
            // V443.1 [3]: priority options modulate the DynPhase demand weights
            // (AccumulateDynPhaseDemand) — an EFFECTIVE option change must reset the
            // measurement window + invalidate learned state (see notify at the end).
            bool prioOptionChanged = false;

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
                // V447.0 (Audit K20): Formel-Quelle CustomPhaseData.SanitizePhaseFactor — NaN/Inf/negativ wird
                // abgelehnt (der bisherige Wert bleibt); vorher lief der JSON-Wert ungeprueft durch
                // (V445.6-Klasse Ped-Multiplier). Gleiche Quelle wie CustomPhaseData.Deserialize.
                newValue.m_TargetDurationMultiplier = CustomPhaseData.SanitizePhaseFactor((float)input.value, newValue.m_TargetDurationMultiplier);
            }
            else if (input.key == "LaneOccupiedMultiplier")
            {
                newValue.m_LaneOccupiedMultiplier = CustomPhaseData.SanitizePhaseFactor((float)input.value, newValue.m_LaneOccupiedMultiplier); // V447.0
            }
            else if (input.key == "IntervalExponent")
            {
                newValue.m_IntervalExponent = CustomPhaseData.SanitizePhaseFactor((float)input.value, newValue.m_IntervalExponent); // V447.0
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
                    prioOptionChanged = true; // V443.1 [3]
                }
            }
            else if (input.key == "PrioritisePublicCar")
            {
                bool wasSet = (newValue.m_Options & CustomPhaseData.Options.PrioritisePublicCar) != 0;
                if (!wasSet)
                {
                    newValue.m_Options &= ~(CustomPhaseData.Options.PrioritiseTrack | CustomPhaseData.Options.PrioritisePublicCar | CustomPhaseData.Options.PrioritisePedestrian);
                    newValue.m_Options |= CustomPhaseData.Options.PrioritisePublicCar;
                    prioOptionChanged = true; // V443.1 [3]
                }
            }
            else if (input.key == "PrioritisePedestrian")
            {
                bool wasSet = (newValue.m_Options & CustomPhaseData.Options.PrioritisePedestrian) != 0;
                if (!wasSet)
                {
                    newValue.m_Options &= ~(CustomPhaseData.Options.PrioritiseTrack | CustomPhaseData.Options.PrioritisePublicCar | CustomPhaseData.Options.PrioritisePedestrian);
                    newValue.m_Options |= CustomPhaseData.Options.PrioritisePedestrian;
                    prioOptionChanged = true; // V443.1 [3]
                }
            }
            else if (input.key == "PrioritiseBicycle")
            {
                newValue.m_Options ^= CustomPhaseData.Options.PrioritiseBicycle;
                prioOptionChanged = true; // V443.1 [3]: XOR always toggles
            }
            else if (input.key == "LinkedWithNextPhase")
            {
                newValue.m_Options ^= CustomPhaseData.Options.LinkedWithNextPhase;
            }
            else if (input.key == "EndPhasePrematurely")
            {
                newValue.m_Options ^= CustomPhaseData.Options.EndPhasePrematurely;
            }
            // V443.15 I-1.10: Phase-Lock toggle — exclude/include this phase from the
            // self-adjusting distribution. Synchronous restore/takeover ensures the
            // slider state is immediately correct (locked = user values + active sliders;
            // unlocked = automation band 8/90/1.0 + locked sliders). The notify at the
            // end invalidates the fingerprint (lock changes the flex-phase set, so
            // learned targets from the old set must not resume — N-4 korrektheitstragend).
            else if (input.key == "ExcludeFromDynPhase")
            {
                // V446.0 (Audit K2): "bool wasLocked = ..." entfernt — write-only Local seit V443.15 (kein Leser;
                // der Compiler schweigt bei nicht-konstanten Zuweisungen, s. CLAUDE.md zu CS0414).
                newValue.m_Options ^= CustomPhaseData.Options.ExcludeFromDynPhase;
                bool isNowLocked = (newValue.m_Options & CustomPhaseData.Options.ExcludeFromDynPhase) != 0;

                if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var lockCtl)
                    && lockCtl.m_DynamicPhaseMode > 0)
                {
                    if (isNowLocked && (newValue.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) != 0)
                    {
                        // LOCKING at active mode: restore user values from snapshot immediately
                        // so the sliders show the user's originals, not the 8/90/1.0 band.
                        // V446.0 (Audit K1): Formel-Quelle CustomStateMachine.DynPhaseRestorePhaseUserValues
                        // (Saved* zurueck, Target = Min = neutral baseline, Snapshot-Bit weg) — vorher ein
                        // dritter handgeschriebener Spiegel dieser fuenf Zuweisungen.
                        TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestorePhaseUserValues(ref newValue);
                        newValue.m_LastCalcDelta = 0f;
                    }
                    else if (!isNowLocked)
                    {
                        // UNLOCKING at active mode: takeover immediately (snapshot + neutralize)
                        // V443.15 F-B FIX (Fable-Audit): only snapshot if NOT already carrying one.
                        // Downgrade-roundtrip: old build snapshotted the locked phase (Live=8/90,
                        // Saved=user originals). Overwriting Saved here would destroy the originals.
                        // With the guard: just clear the Lock bit, Saved* keep the user values,
                        // and the Dirty-Guard-Takeover heals the rest on the next sim tick.
                        if ((newValue.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) == 0)
                        {
                            // V446.0 (Audit K1): Formel-Quelle CustomStateMachine.DynPhaseTakeoverPhase (Snapshot,
                            // Automatik-Band 8/90/1.0, Target 20 s, Diagnose-Nullung) — vorher standen 8/90/1f/20f
                            // hier HART kodiert neben Kommentaren "DYNPHASE_AUTO_MIN" usw., ohne Bindung an die
                            // Konstanten in CustomStateMachine.
                            TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseTakeoverPhase(ref newValue);
                        }
                        else
                        {
                            // Snapshot already present (downgrade roundtrip) — just clear the Lock bit
                            // (above via XOR), Saved* already hold the user originals; only the round
                            // diagnostics are reset (V446.0: same list as the takeover, one formula source).
                            TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseClearRoundDiagnostics(ref newValue);
                        }
                    }
                }
                prioOptionChanged = true; // reuse the notify path → NotifyPhaseAssignmentChanged
            }
            customPhaseDataBuffer[index] = newValue;

            // V443.41 (A-4 Perf): Duration-Aenderungen speisen die GW-Cycle-Mismatch-Warnung ((Min+Max)/2-Summe,
            // SyncGroupSystem.ComputeCycleWarnings), loesen aber BEWUSST keinen ForceGroupResync aus (Thrash,
            // s. NotifyPhaseTopologyChanged) — deshalb hier der direkte Dirty-Trigger. ExcludeFromDynPhase
            // schreibt Min/Max ebenfalls (Restore/Takeover oben); mit aufgenommen, damit JEDER Min/Max-Schreiber
            // dieses Handlers gedeckt ist, unabhaengig von der GW/DynPhase-Exklusivitaets-Praemisse.
            // Unconditional (auch ohne Gruppe): ein Recompute je Slider-COMMIT (release, nicht drag) ist billig.
            if (input.key == "MinimumDuration" || input.key == "MaximumDuration" || input.key == "ExcludeFromDynPhase")
            {
                m_SyncGroupSystem.SetCycleWarningsDirty();
            }

            m_MainPanelBinding.Update();
            UpdateEdgeInfo(m_SelectedEntity);
            UpdateEntity(addUpdated: false);
            // V443.1 [3]: after UpdateEntity (notify pattern — entity-direct + cache).
            // Only for an EFFECTIVE option change: clicking the already-active
            // exclusive flag is a no-op and must not wipe the running window.
            // V443.15: lock toggle also uses this path (N-4: korrektheitstragend for fingerprint).
            if (prioOptionChanged)
            {
                NotifyPhaseAssignmentChanged(input.key == "ExcludeFromDynPhase" ? "phase lock toggled" : "phase priority option changed");
            }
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
            m_WorldPositionKeyCache.Remove(pos); // V443.42 (N-4 Audit): Key-Cache mitbereinigen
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
        // V459.2.7 (LSD-10): Kreuzung, aus der kopiert wurde — nur beim Paste auf DIESELBE Kreuzung ist die Edge-/SubLane-Entity eine
        // gueltige Identitaet (die Zwischenablage wird bei Load/Cleanup geleert, UISystem.cs: m_PhaseClipboard.Clear(), die Entities
        // bleiben also innerhalb einer Sitzung stabil). Auf einer anderen Kreuzung teilen sich Nachbarn dieselbe Verbindungs-Edge —
        // dort waere "gleiche Entity" der GEGENUEBERLIEGENDE Arm, nicht der entsprechende.
        public Entity SourceNode;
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
            
            var copied = new CopiedPhaseData { PhaseData = phaseBuffer[index], OriginalPhaseIndex = index, SourceNode = m_SelectedEntity };

            // V442.90: the clipboard always carries the USER's values, never the
            // automation state — a phase copied under active self-adjustment holds
            // neutralized 8/90/1.0 plus the snapshot bit; pasting that verbatim onto
            // a non-automated intersection would leak automation values (and a later
            // restore there would revive foreign settings). Normalize the COPY only
            // (source entity untouched); pasting onto an automated intersection
            // re-runs the takeover via NotifyPhaseTopologyChanged anyway.
            if ((copied.PhaseData.m_Options & CustomPhaseData.Options.HasDynPhaseSnapshot) != 0)
            {
                copied.PhaseData.m_MinimumDuration = copied.PhaseData.m_SavedMinimumDuration;
                copied.PhaseData.m_MaximumDuration = copied.PhaseData.m_SavedMaximumDuration;
                copied.PhaseData.m_TargetDurationMultiplier = copied.PhaseData.m_SavedTargetDurationMultiplier;
                copied.PhaseData.m_Options &= ~CustomPhaseData.Options.HasDynPhaseSnapshot;
            }
            // V442.97 (Audit, Hygiene): Learned targets are INTERSECTION knowledge, not a
            // phase setting — never into the clipboard. Outside the snapshot-if: a phase
            // can carry a learned value WITHOUT the bit (deactivation clears the bit but
            // keeps the learned target). Consuming it on the paste target is structurally
            // impossible anyway (NotifyPhaseTopologyChanged zeroes the target fingerprint),
            // so this is data hygiene, not a bug fix.
            copied.PhaseData.m_LearnedTargetDuration = 0f;
            // V443.15 I-1.13: Lock is intersection-specific (e.g. "this phase is for
            // the school crossing") — not transportable to another intersection. Clear
            // on copy; paste → NotifyPhaseTopologyChanged → takeover sorts it out.
            copied.PhaseData.m_Options &= ~CustomPhaseData.Options.ExcludeFromDynPhase;

            // Copy edge masks for this phase (bit index = phase index)
            // V459.2.4: GEPARKTE Eintraege (ValidateBuffer-Waisen: Entity = Null + Flag Parked) gehoeren zu keiner Edge/Lane der Kreuzung
            // und werden weder kopiert noch beim Paste als Ziel benutzt (MapPasteTargets ueberspringt sie) — sie wuerden sonst die
            // Reihenfolge-Zuordnung verschieben. Ohne geparkte Eintraege bit-identisch zum bisherigen Verhalten.
            if (edgeGroupMasks.IsCreated)
            {
                for (int i = 0; i < edgeGroupMasks.Length; i++)
                {
                    var mask = edgeGroupMasks[i];
                    if (CustomPhaseUtils.IsParked(in mask))
                    {
                        continue;
                    }
                    copied.EdgeMasks.Add(new CopiedEdgeMask { Edge = mask.m_Edge, Mask = mask });
                }
            }

            // Copy sublane masks for this phase
            if (subLaneGroupMasks.IsCreated)
            {
                for (int i = 0; i < subLaneGroupMasks.Length; i++)
                {
                    var mask = subLaneGroupMasks[i];
                    if (CustomPhaseUtils.IsParked(in mask))
                    {
                        continue;
                    }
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
        
        // V442.93/94 (ECS-Konformitaet): ensure-all-then-acquire via shared helper —
        // AddBuffer ist ein STRUCTURAL CHANGE und invalidiert jeden zuvor geholten
        // DynamicBuffer-Handle; der Helper deckt zusaetzlich den Bulldoze-Race
        // (destroyed Entity => AddBuffer wirft).
        if (!TryGetPhaseEditBuffers(out var phaseBuffer, out var targetEdgeMasks, out var targetSubLaneMasks))
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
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
            // V459.2.4/.7 (LSD-10): Ziel-Zuordnung per MapPasteTargets — auf der GLEICHEN Kreuzung zaehlt die Edge-Identitaet, sonst die
            // Reihenfolge der AKTIVEN Eintraege (geparkte werden uebersprungen); bei fremder Kreuzung ohne geparkte Eintraege ist
            // das exakt das bisherige Index-Verhalten (Quelle j -> Ziel j, min(Quelle, Ziel) Paare).
            bool sameNode = copied.SourceNode == m_SelectedEntity;
            Entity[] edgeSourceKeys = new Entity[copied.EdgeMasks.Count];
            for (int s = 0; s < edgeSourceKeys.Length; s++)
            {
                edgeSourceKeys[s] = sameNode ? copied.EdgeMasks[s].Edge : Entity.Null;
            }
            Entity[] edgeTargetKeys = new Entity[targetEdgeMasks.Length];
            bool[] edgeTargetParked = new bool[targetEdgeMasks.Length];
            for (int t = 0; t < edgeTargetKeys.Length; t++)
            {
                edgeTargetKeys[t] = targetEdgeMasks[t].m_Edge;
                edgeTargetParked[t] = CustomPhaseUtils.IsParked(targetEdgeMasks[t]);
            }
            int[] edgeTargetMap = MapPasteTargets(edgeSourceKeys, edgeTargetKeys, edgeTargetParked);
            for (int edgeIdx = 0; edgeIdx < copied.EdgeMasks.Count; edgeIdx++)
            {
                int targetEdgeIdx = edgeTargetMap[edgeIdx];
                if (targetEdgeIdx < 0)
                {
                    continue; // kein Ziel mehr frei
                }
                var sourceMask = copied.EdgeMasks[edgeIdx].Mask;
                var targetMask = targetEdgeMasks[targetEdgeIdx];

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

                // V457.0.2: Bicycle signal (V126) — war beim Paste nicht kopiert
                CopySignalBit(ref targetMask.m_Bicycle, sourceMask.m_Bicycle, srcBit, dstBit);

                targetEdgeMasks[targetEdgeIdx] = targetMask;
            }

            // Kopiere SubLane Masks (V459.2.4/.7: gleiche Zuordnung wie bei den Edge-Masken — Identitaet auf derselben Kreuzung, sonst Aktiv-Reihenfolge)
            Entity[] subLaneSourceKeys = new Entity[copied.SubLaneMasks.Count];
            for (int s = 0; s < subLaneSourceKeys.Length; s++)
            {
                subLaneSourceKeys[s] = sameNode ? copied.SubLaneMasks[s].SubLane : Entity.Null;
            }
            Entity[] subLaneTargetKeys = new Entity[targetSubLaneMasks.Length];
            bool[] subLaneTargetParked = new bool[targetSubLaneMasks.Length];
            for (int t = 0; t < subLaneTargetKeys.Length; t++)
            {
                subLaneTargetKeys[t] = targetSubLaneMasks[t].m_SubLane;
                subLaneTargetParked[t] = CustomPhaseUtils.IsParked(targetSubLaneMasks[t]);
            }
            int[] subLaneTargetMap = MapPasteTargets(subLaneSourceKeys, subLaneTargetKeys, subLaneTargetParked);
            for (int subLaneIdx = 0; subLaneIdx < copied.SubLaneMasks.Count; subLaneIdx++)
            {
                int targetSubLaneIdx = subLaneTargetMap[subLaneIdx];
                if (targetSubLaneIdx < 0)
                {
                    continue; // kein Ziel mehr frei
                }
                var sourceMask = copied.SubLaneMasks[subLaneIdx].Mask;
                var targetMask = targetSubLaneMasks[targetSubLaneIdx];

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

                targetSubLaneMasks[targetSubLaneIdx] = targetMask;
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
    
    /// <summary>
    /// V459.2.7 (LSD-10): Ziel-Zuordnung fuer das Paste (Edge- und SubLane-Masken). Quell-Eintraege mit einer Entity (sourceKeys[s] ungleich
    /// Null — der Aufrufer setzt sie nur beim Paste auf DIESELBE Kreuzung) bekommen das AKTIVE, noch unbelegte Ziel mit gleicher Entity;
    /// alle uebrigen Quell-Eintraege werden der Reihe nach auf die naechsten noch unbelegten AKTIVEN Ziele verteilt. Ohne Identitaets-
    /// Treffer und ohne geparkte Ziele ist das exakt das bisherige Verhalten (Quelle j -> Ziel j, hoechstens min(Quelle, Ziel) Paare).
    /// Vorher mappte das Paste NUR per Buffer-Index: CopiedEdgeMask.Edge / CopiedSubLaneMask.SubLane wurden gespeichert und nie gelesen,
    /// jede Aenderung der Eintragsreihenfolge zwischen Copy und Paste schob die Zuweisung auf falsche Edges (additiv: die Phase gab einer
    /// fremden Edge Gruen). Ergebnis je Quell-Eintrag: Ziel-Index oder -1 (kein Ziel mehr frei).
    /// </summary>
    private static int[] MapPasteTargets(Entity[] sourceKeys, Entity[] targetKeys, bool[] targetParked)
    {
        int[] map = new int[sourceKeys.Length];
        bool[] used = new bool[targetKeys.Length];
        for (int s = 0; s < map.Length; s++)
        {
            map[s] = -1;
            if (sourceKeys[s] == Entity.Null)
            {
                continue;
            }
            for (int t = 0; t < targetKeys.Length; t++)
            {
                if (!targetParked[t] && !used[t] && targetKeys[t] == sourceKeys[s])
                {
                    map[s] = t;
                    used[t] = true;
                    break;
                }
            }
        }
        int next = 0;
        for (int s = 0; s < map.Length; s++)
        {
            if (map[s] >= 0)
            {
                continue;
            }
            while (next < targetKeys.Length && (targetParked[next] || used[next]))
            {
                next++;
            }
            if (next >= targetKeys.Length)
            {
                break;
            }
            map[s] = next;
            used[next] = true;
            next++;
        }
        return map;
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
        
        // V442.94: Fachlichkeits-Guard VOR dem Helper — deleting needs existing phase
        // data; without this the helper would create an empty CPD buffer just to
        // delete nothing from it. HasBuffer on a destroyed entity returns false, so
        // this also covers the bulldoze race for the error path.
        if (!EntityManager.HasBuffer<CustomPhaseData>(m_SelectedEntity))
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No phase data found" });
        }
        // V442.94: TryGetPhaseEditBuffers = Exists-Guard + ensure-all-then-acquire.
        // The old form AddBuffer'd missing mask buffers AFTER acquiring the phase
        // buffer — the structural change invalidated it before RemoveAt/SwapBit.
        if (!TryGetPhaseEditBuffers(out var phaseBuffer, out var edgeGroupMaskBuffer, out var subLaneGroupMaskBuffer))
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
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
                
                // V443.13: V426.83 SyncPhaseIndex-BulkDelete-Remap ENTFERNT — Sync ist IMMER P1.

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
            // V443.16 [4] ROOT-FIX (Fable-E2E-Fund): useSequentialPhases is NULLABLE —
            // callers that don't send the field (GreenWavePanel offset/sync/group actions)
            // no longer silently set it to false. A missing field = "don't touch".
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new {
                syncGroupId = 0u,
                useSyncedCycle = false,
                cycleOffsetSeconds = 0,
                syncPhaseIndex = 0,
                useSequentialPhases = (bool?)null
            });

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] Entity={m_SelectedEntity.Index}, Input: GroupId={input.syncGroupId}, UseSynced={input.useSyncedCycle}, Sequential={input.useSequentialPhases?.ToString() ?? "null"}"); // V426.115

            if (!EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] ERROR: No CustomTrafficLights component on entity {m_SelectedEntity.Index}!"); // V426.115
                return JsonConvert.SerializeObject(new { success = false, error = "No CustomTrafficLights component" });
            }

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] BEFORE: Entity {m_SelectedEntity.Index} has SyncGroupId={ctl.m_SyncGroupId}"); // V426.115

            // V442.92 HARD EXCLUSIVITY (Zessons "keine Kreuzung darf gleichzeitig GW
            // betrieben und selbstjustierend sein"): joining a green wave group while
            // self-adjusting phases are active is REJECTED — the mirror of the
            // CallSetDynamicPhaseMode guard (which blocks activating the mode while in
            // a group). Only the JOIN is blocked: leaving a group (useSyncedCycle false
            // or groupId 0) must always work, so a legacy hybrid save can be dissolved
            // from either side. The frontend greys the GW access out (GWButton), so
            // this is the defense-in-depth net for legacy/alternate UI paths.
            if (input.useSyncedCycle && input.syncGroupId > 0 && ctl.m_DynamicPhaseMode > 0)
            {
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] REJECTED: Entity {m_SelectedEntity.Index} has active dynamic phase mode {ctl.m_DynamicPhaseMode}");
                return JsonConvert.SerializeObject(new { success = false, error = "Cannot join a green wave group while self-adjusting phases are active" });
            }

            // Store old group ID for updating BaseCycle when intersection moves
            uint oldGroupId = ctl.m_SyncGroupId;

            // Clamp offset to valid range
            ushort offset = (ushort)System.Math.Max(0, System.Math.Min(999, input.cycleOffsetSeconds));
            // V443.13 HOTFIX: syncPhaseIndex IMMER 0 (P1) — der Frontend-Wert wird IGNORIERT.
            // Das Frontend sendete bisher den Cache-Wert zurueck, der durch Swap/Delete-Remaps
            // (V426.83) korrumpiert sein konnte → GW-Deadlock. Sync-Phase ist IMMER P1.

            ctl.SetSyncGroupId(input.syncGroupId);
            ctl.SetUseSyncedCycle(input.useSyncedCycle);
            ctl.SetCycleOffsetSeconds(offset);
            ctl.SetSyncPhaseIndex(0); // V443.13: ALWAYS P1
            
            // IMPORTANT: When Green Wave is active, FORCE sequential mode!
            // Without sequential phases, Green Wave sync cannot work correctly.
            if (input.useSyncedCycle && input.syncGroupId > 0)
            {
                ctl.SetUseSequentialPhases(true);  // Force sequential for Green Wave
            }
            else if (input.useSequentialPhases.HasValue && ctl.m_DynamicPhaseMode == 0)
            {
                // V443.16 [4]: Only set when the caller EXPLICITLY sent the field (HasValue).
                // GreenWavePanel actions (offset, sync toggle, group select) don't send it —
                // the old default(false) silently killed user-chosen Sequential (Root Cause).
                ctl.SetUseSequentialPhases(input.useSequentialPhases.Value);
            }
            // V443.1 [1]: active self-adjusting phases freeze the stored user flag.
            // V443.16 [4]: callers without the field (null) also don't touch it.
            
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
                // Clear group data when removing from group.
                // V451.1 (Polish B-10): Formel-Quelle CustomTrafficLights.ClearSyncGroupDefinition statt des VIERTEN
                // handgepflegten Spiegels der neun Gruppen-Defaults (V445.7 konsolidierte drei Kopien, dieser blieb
                // stehen und waere bei einer Default-Aenderung still auseinandergelaufen). Semantisch identisch:
                // Name leer (default == SetSyncGroupName(""), s. CTL-Doku), BaseCycle 60, AlwaysActive, Zeitfenster 255.
                ctl.ClearSyncGroupDefinition();
            }

            EntityManager.SetComponentData(m_SelectedEntity, ctl);

            // CRITICAL FIX: Also update the class member to keep it in sync!
            // Without this, UpdateEntity() would overwrite with old data when switching intersections.
            m_CustomTrafficLights = ctl;

            // V443.41 (A-4 Perf): Mitgliedschaft/Sync-Flag geaendert => Cycle-Warnungen neu. NOETIG, weil die
            // ForceGroupResync-Aufrufe unten den Fall "useSyncedCycle=false bei UNVERAENDERTER Gruppe" nicht
            // treffen (beide Bedingungen dort sind dann falsch) — die Entity faellt aber aus der Warnung heraus.
            m_SyncGroupSystem.SetCycleWarningsDirty();

            // V427.5 (F2): Flow-Rivers-Green-Wave-Overlay invalidieren — Sync-Aenderungen passieren auf
            // NODE-Entities ohne Updated-Tag, das Edge-Gate des Overlays sieht sie sonst nicht (Pause!).
            m_FlowRiversSystem?.Invalidate();
            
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

            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UpdateSyncSettings] SUCCESS: GroupId={input.syncGroupId}, UseSynced={input.useSyncedCycle}, Offset={offset}, PhaseIdx=0 (forced P1)"); // V443.13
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
            if (ctl.IsGreenWaveMember()) // V446.0: Formel-Quelle (CTL)
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Green Wave forces sequential mode" });
            }

            // V443.1 [1] (Zessons): Active self-adjusting phases force sequential at
            // runtime (GetNextSignalGroup) — the stored user flag is FROZEN while the
            // mode is active: it silently decided what applies after deactivation, so
            // a mid-automation toggle changed future behavior without visible effect.
            // Mirror of the GW guard above; the frontend greys the tiles out and shows
            // the DynPhaseForcesSequential banner (defense-in-depth for legacy paths).
            if (ctl.m_DynamicPhaseMode > 0)
            {
                // V443.3: Debug-Sichtbarkeit fuer Legacy-/Alternativ-UI-Pfade — das
                // Haupt-Frontend graut die Kacheln aus und ruft hier gar nicht erst an.
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SetPhaseMode] REJECTED Entity={m_SelectedEntity.Index}: dynamic phase mode {ctl.m_DynamicPhaseMode} active (sequential forced)");
                return JsonConvert.SerializeObject(new { success = false, error = "Self-adjusting phases force sequential mode" });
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
    /// V442.69: Sets the dynamic phase mode for the selected intersection.
    /// Input: { mode: int } — 0=Off, 1=Coarse, 2=Standard, 3=Precise
    /// Mutually exclusive with Green Wave — rejects if GW is active.
    /// </summary>
    protected string CallSetDynamicPhaseMode(string jsonString)
    {
        if (m_SelectedEntity == Entity.Null)
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
        }

        try
        {
            var input = JsonConvert.DeserializeAnonymousType(jsonString, new { mode = 0 });

            if (!EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                return JsonConvert.SerializeObject(new { success = false, error = "No CustomTrafficLights component" });
            }

            // V442.69: Mutual exclusion — cannot enable dynamic phases while Green Wave is active
            if (input.mode > 0 && ctl.IsGreenWaveMember()) // V446.0: Formel-Quelle (CTL)
            {
                return JsonConvert.SerializeObject(new { success = false, error = "Cannot use dynamic phases with Green Wave" });
            }

            byte mode = (byte)System.Math.Clamp(input.mode, 0, 3);
            byte oldMode = ctl.m_DynamicPhaseMode; // V442.97: vor dem Setter sichern — steuert das Resume-Gate unten
            ctl.SetDynamicPhaseMode(mode);

            // V442.90 AUTOMATIC TAKEOVER (Zessons-Entscheid "entweder Slider ODER
            // Automatik"): snapshot + neutralize (on) / restore (off) SYNCHRONOUSLY
            // here — the sim-side dirty guard only runs on the next TL tick, which
            // never comes while the game is paused; the (locked) sliders must show
            // the automation values immediately, and a pause-deactivation must not
            // let a later tick overwrite fresh user edits with the restore.
            bool resumedLearned = false;
            if (EntityManager.TryGetBuffer(m_SelectedEntity, false, out DynamicBuffer<CustomPhaseData> takeoverBuffer))
            {
                if (mode > 0)
                {
                    TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseTakeoverPhases(takeoverBuffer);
                    // V442.96: RE-activation resumes the learned targets and skips the
                    // calibration rounds when the fingerprint still matches (Zessons
                    // [2]/[7] — the off/on toggle previously restarted from 20s every
                    // time). Structurally edited phases never resume (fingerprint
                    // invalidated via NotifyPhaseTopologyChanged).
                    // V442.97 (Audit-Fund): Resume ONLY on a real activation
                    // (oldMode == 0). The fingerprint SURVIVES a successful resume —
                    // after any earlier deactivate/reactivate it is still stamped, so a
                    // plain mode change (1->2) while active would match again and roll
                    // the further-learned LIVE targets back to the older learned state
                    // (plus round back to 4). The mode is reaction tempo only — a mode
                    // change must leave the live targets untouched.
                    if (oldMode == 0)
                    {
                        resumedLearned = TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseTryResumeLearned(ref ctl, takeoverBuffer);
                    }
                }
                else
                {
                    TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestorePhases(ref ctl, takeoverBuffer);
                    ctl.m_DynPhaseNeedsReset = false; // restore already done — no fallback pass needed
                }
            }

            EntityManager.SetComponentData(m_SelectedEntity, ctl);
            m_CustomTrafficLights = ctl;

            m_MainPanelBinding.Update();

            // V443.0 DIAG: drei unterscheidbare Ausgänge für die Testauswertung —
            // Resume, ehrliche Neu-Kalibrierung (Aktivierung ohne gültigen Learned-State)
            // und Deaktivierung mit gestempeltem Fingerprint. Ein reiner Modus-Wechsel
            // (oldMode>0 -> mode>0) trägt bewusst KEIN Suffix.
            // V443.4: Deaktivierung vor abgeschlossener Kalibrierung captured NICHT
            // (Capture-Gate in DynPhaseRestorePhases) — eigener Suffix, damit die
            // Testauswertung "kein Capture" von "Capture" unterscheiden kann.
            if (Mod.IsDebugLoggingEnabled)
            {
                // V443.15 BEFUND-1 FIX (Fable-Audit): der Capture-Gate ist hart round>=3
                // (CSM:173, bewusst modusunabhaengig = Mindest-Lernvertrauen). Der alte
                // Log nutzte DynPhaseCalibrationRounds(mode), aber bei Deaktivierung ist
                // mode bereits 0 → Switch-Default 2, UND der relevante Modus waere der ALTE.
                // Jetzt: dieselbe Schwelle wie der Gate (3), kein Fehl-Log mehr.
                const int captureThreshold = 3; // V443.15: Formelquelle = DynPhaseRestorePhases round>=3
                string dynModeSuffix = resumedLearned ? ", resumed learned targets (calibration skipped)"
                    : (mode > 0 && oldMode == 0) ? ", fresh calibration (no valid learned state)"
                    : (mode == 0 && ctl.m_DynPhaseRound < captureThreshold) ? $", learned NOT captured (calibration incomplete, round={ctl.m_DynPhaseRound})"
                    : (mode == 0) ? $", learned captured (fingerprint={ctl.m_DynPhaseLearnedPhaseCount})"
                    : $", window kept (mode change {oldMode}->{mode})";
                Mod.LogDebug($"[SetDynamicPhaseMode] Entity={m_SelectedEntity.Index}, Mode={mode}{dynModeSuffix}");
            }

            return JsonConvert.SerializeObject(new { success = true });
        }
        catch (System.Exception ex)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[SetDynamicPhaseMode] ERROR: {ex.Message}");
            return JsonConvert.SerializeObject(new { success = false, error = ex.Message });
        }
    }

    /// <summary>
    /// V442.96: "Start a fresh measurement" (UI reset button in the self-adjusting
    /// status card, Zessons [7]) — wipes the learned targets + fingerprint and, while
    /// the mode is active, restarts the calibration from the neutral baseline. Formula
    /// source: CustomStateMachine.DynPhaseRestartLearning. Pause-safe (synchronous,
    /// entity-direct, same pattern as CallSetDynamicPhaseMode).
    /// </summary>
    protected string CallResetDynPhaseLearning(string jsonString)
    {
        if (!HasValidSelectedEntity())
        {
            return JsonConvert.SerializeObject(new { success = false, error = "No intersection selected" });
        }
        try
        {
            if (!EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var ctl))
            {
                return JsonConvert.SerializeObject(new { success = false, error = "No CustomTrafficLights component" });
            }
            if (EntityManager.TryGetBuffer(m_SelectedEntity, false, out DynamicBuffer<CustomPhaseData> phaseBuffer))
            {
                TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestartLearning(ref ctl, phaseBuffer);
            }
            else
            {
                // Kein Phasen-Buffer: nur den CTL-seitigen Learned-State abraeumen.
                ctl.m_DynPhaseLearnedPhaseCount = 0;
                ctl.m_DynPhaseRound = 0;
                ctl.ResetDynPhaseWindow();
            }
            EntityManager.SetComponentData(m_SelectedEntity, ctl);
            m_CustomTrafficLights = ctl;
            m_MainPanelBinding.Update();
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[ResetDynPhaseLearning] Entity={m_SelectedEntity.Index}, mode={ctl.m_DynamicPhaseMode} — fresh measurement");
            return JsonConvert.SerializeObject(new { success = true });
        }
        catch (System.Exception ex)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[ResetDynPhaseLearning] ERROR: {ex.Message}");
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

    // V422.28: CallMoveIntersectionUp/Down entfernt (kein Frontend-Caller). V445.4: Auch MoveIntersectionUp/Down in
    // SyncGroupSystem (damals "als 3.1.0-Infrastruktur belassen") sind jetzt entfernt — nie reaktiviert, 0 Aufrufer.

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

            // Try to find the actual entity by index. V451.1 (Polish): die write-only Hilfs-Entity
            // "new Entity { Index, Version = 1 }" davor ist entfernt — nie gelesen (der Compiler schweigt bei
            // nicht-konstanten Zuweisungen, V446.0-K2-Klasse); die echte Entity kommt aus der Query unten.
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

    // V422.28: CallSetIntersectionOffset entfernt (kein Frontend-Caller). V445.4: Auch SetIntersectionOffsetRealSeconds
    // in SyncGroupSystem (damals "als 3.1.0-Infrastruktur belassen") ist jetzt entfernt — Offsets laufen ueber
    // CallUpdateSyncSettings.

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
            // V442.52 GC-3 + V443.27 (E3-Fix): Ghost-Crosswalks nicht zaehlen,
            // ABER Tram-Querungen (Unsafe + Track-Overlap) SIND echte Querungen.
            if (isPedestrian && ((pedestrianLane.m_Flags & Game.Net.PedestrianLaneFlags.Crosswalk) == 0
                || ((pedestrianLane.m_Flags & Game.Net.PedestrianLaneFlags.Unsafe) != 0
                    && !HasTrackOverlapManaged(subLaneEntity)))) continue;
            if (EntityManager.TryGetComponent<LaneSignal>(subLaneEntity, out var laneSignal) && laneSignal.m_GroupMask == 0)
            {
                count++;
            }
        }
        return count;
    }
}












