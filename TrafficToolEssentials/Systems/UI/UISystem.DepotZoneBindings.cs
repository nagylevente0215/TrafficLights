using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.DepotZone;
using Colossal.UI.Binding;
using Newtonsoft.Json;
using System.Collections.Generic;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.UI;

/// <summary>
/// V400.90: Depot Zone UI Bindings.
/// EIGENSTAENDIG — kein TCZ-Bezug!
/// V400.89: Added depot count change detection (m_LastKnownDepotCount).
/// V400.90: Throttled depot/zone checks to ~1s intervals with drawing exception.
/// V401.45: Removed dead CleanupLineAssignmentsForZone (superseded by DepotZoneSystem).
///          Added creationFailed field to drawing state JSON for frontend feedback.
/// V401.46: Trigger UpdateActivityHistory from game time in UpdateDepotZoneBindings.
///
/// WICHTIG: System-Referenzen werden in UISystem.cs deklariert (partial class Pattern):
///   internal DepotZone.DepotZoneSystem m_DepotZoneSystem;
///   internal DepotZone.DepotZoneToolSystem m_DepotZoneToolSystem;  // V400.70
///   internal DepotZone.DepotZoneOverlaySystem m_DepotZoneOverlaySystem;
/// </summary>
public partial class UISystem
{
    // Binding fuer Drawing-State (periodisch aktualisiert)
    private GetterValueBinding<string> m_DepotZoneDrawingStateBinding;

    // Panel status tracking (fuer Overlay)
    private bool m_IsDepotZonesPanelOpen = false;
    private bool m_IsZonesTabActive = false;  // V400.72: Tab-based overlay visibility
    public bool IsDepotZonesPanelOpen => m_IsDepotZonesPanelOpen;

    private void AddDepotZoneBindings()
    {
        // Drawing state — Frontend pollt dieses Binding
        m_DepotZoneDrawingStateBinding = new GetterValueBinding<string>(
            "C2VM.TLE",
            "tle.depotZoneDrawingState",
            () => GetDepotZoneDrawingStateJson()
        );
        AddBinding(m_DepotZoneDrawingStateBinding);

        // Start zone drawing (TriggerBinding<string> — Parameter wird ignoriert)
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "tle.startDepotZoneDrawing",
            (_) => {
                m_DepotZoneToolSystem?.StartZoneDrawing();
                Mod.LogDebug("[UISystem] Depot zone drawing started");
            }
        ));

        // Cancel zone drawing
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "tle.cancelDepotZoneDrawing",
            (_) => {
                m_DepotZoneToolSystem?.CancelZoneDrawing();
                Mod.LogDebug("[UISystem] Depot zone drawing cancelled");
            }
        ));

        // Delete zone (JSON: {"zoneId": 1})
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "tle.deleteDepotZone",
            (json) => {
                try
                {
                    var data = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
                    if (data != null && data.TryGetValue("zoneId", out int zoneId))
                        HandleDeleteDepotZone(zoneId);
                }
                catch (System.Exception ex)
                {
                    Mod.LogError($"[UISystem] V400.43: Error deleting depot zone: {ex.Message}");
                }
            }
        ));

        // Rename zone (JSON: {"zoneId": 1, "name": "Depot Nord"})
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "tle.renameDepotZone",
            (json) => {
                try
                {
                    var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
                    if (data != null &&
                        data.TryGetValue("zoneId", out object zoneIdObj) &&
                        data.TryGetValue("name", out object nameObj))
                    {
                        int zoneId = System.Convert.ToInt32(zoneIdObj);
                        string name = nameObj?.ToString() ?? "";
                        HandleRenameDepotZone(zoneId, name);
                    }
                }
                catch (System.Exception ex)
                {
                    Mod.LogError($"[UISystem] V400.43: Error renaming depot zone: {ex.Message}");
                }
            }
        ));

        // Set zone color (JSON: {"zoneId": 1, "colorIndex": 3})
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "tle.setDepotZoneColor",
            (json) => {
                try
                {
                    var data = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
                    if (data != null &&
                        data.TryGetValue("zoneId", out int zoneId) &&
                        data.TryGetValue("colorIndex", out int colorIndex))
                        HandleSetDepotZoneColor(zoneId, colorIndex);
                }
                catch (System.Exception ex)
                {
                    Mod.LogError($"[UISystem] V400.43: Error setting depot zone color: {ex.Message}");
                }
            }
        ));

        // Set zone active/inactive (JSON: {"zoneId": 1, "active": true})
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "tle.setDepotZoneActive",
            (json) => {
                try
                {
                    var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
                    if (data != null &&
                        data.TryGetValue("zoneId", out object zoneIdObj) &&
                        data.TryGetValue("active", out object activeObj))
                    {
                        int zoneId = System.Convert.ToInt32(zoneIdObj);
                        bool active = System.Convert.ToBoolean(activeObj);
                        HandleSetDepotZoneActive(zoneId, active);
                    }
                }
                catch (System.Exception ex)
                {
                    Mod.LogError($"[UISystem] V400.43: Error setting depot zone active: {ex.Message}");
                }
            }
        ));

        // V403: Zone Editing Bindings
        AddBinding(new TriggerBinding<int>(
            "C2VM.TLE",
            "tle.startZoneEditing",
            (zoneId) => {
                try
                {
                    if (m_DepotZoneSystem == null) return;
                    var zoneEntity = m_DepotZoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        m_DepotZoneToolSystem?.StartZoneEditing(zoneEntity);
                        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] Zone editing started for zone {zoneId}"); // V426.115: Guards gegen String-Interpolation GC-Druck
                    }
                }
                catch (System.Exception ex)
                {
                    Mod.LogError($"[UISystem] V403: Error starting zone editing: {ex.Message}");
                }
            }
        ));

        AddBinding(new TriggerBinding(
            "C2VM.TLE",
            "tle.stopZoneEditing",
            () => {
                m_DepotZoneToolSystem?.StopZoneEditing();
                Mod.LogDebug("[UISystem] Zone editing stopped");
            }
        ));

        AddBinding(new GetterValueBinding<bool>(
            "C2VM.TLE",
            "tle.isEditingZone",
            () => m_DepotZoneToolSystem?.IsEditingZone ?? false
        ));

        // V403.4: m_ZoneId statt Entity.Index
        AddBinding(new GetterValueBinding<int>(
            "C2VM.TLE",
            "tle.editingZoneId",
            () => {
                if (m_DepotZoneToolSystem == null || !m_DepotZoneToolSystem.IsEditingZone)
                    return -1;
                var entity = m_DepotZoneToolSystem.EditingZoneEntity;
                if (entity == Entity.Null || !EntityManager.HasComponent<DepotZoneData>(entity))
                    return -1;
                return EntityManager.GetComponentData<DepotZoneData>(entity).m_ZoneId;
            }
        ));

        // Panel open/close tracking — steuert DepotZoneOverlaySystem
        AddBinding(new TriggerBinding<bool>(
            "C2VM.TLE",
            "tle.setDepotZonesPanelOpen",
            (isOpen) => {
                m_IsDepotZonesPanelOpen = isOpen;

                // V412.2: Safety net — cancel drawing if panel closes
                if (!isOpen && m_DepotZoneToolSystem != null && m_DepotZoneToolSystem.IsDrawingZone)
                {
                    m_DepotZoneToolSystem.CancelZoneDrawing();
                    Mod.LogDebug("[UISystem] Auto-cancelled depot zone drawing/pending on panel close");
                }

                // V403: Stop zone editing if panel closes
                if (!isOpen && m_DepotZoneToolSystem != null && m_DepotZoneToolSystem.IsEditingZone)
                {
                    m_DepotZoneToolSystem.StopZoneEditing();
                    Mod.LogDebug("[UISystem] Auto-stopped zone editing on panel close");
                }

                // V400.72: Reset tab state when panel closes
                if (!isOpen)
                {
                    m_IsZonesTabActive = false;
                }

                UpdateOverlayVisibility();
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] V400.72: DepotZones panel {(isOpen ? "opened" : "closed")}, tabActive={m_IsZonesTabActive}"); // V426.115
            }
        ));

        // V400.72: Tab-based overlay visibility — Frontend sends when Zones tab is active
        AddBinding(new TriggerBinding<bool>(
            "C2VM.TLE",
            "tle.setDepotZoneOverlayVisible",
            (visible) => {
                m_IsZonesTabActive = visible;
                UpdateOverlayVisibility();
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] V400.72: ZonesTab active={visible}, panelOpen={m_IsDepotZonesPanelOpen}"); // V426.115
            }
        ));

        Mod.LogDebug("[UISystem] Depot zone bindings registered");
    }

    /// <summary>
    /// V400.43: Muss von UISystem.OnUpdate() aufgerufen werden!
    /// Aktualisiert Drawing-State und erkennt neue/geloeschte Zonen.
    /// </summary>
    private int m_LastKnownZoneCount = 0;
    private int m_LastKnownDepotCount = -1;  // V400.89: Track depot count for refresh
    private bool m_WasDrawingLastFrame = false;
    private bool m_WasEditingLastFrame = false;  // V403.4

    // V400.90: Throttle depot checks for performance (every ~1 second instead of every frame)
    // V426.113: Sim-Frame-basiert (FPS-unabhaengig, wie IO-Tab V426.56)
    private int m_DepotCheckFrameCounter = 0;
    private uint m_LastDepotCheckSimFrame = 0; // V426.113
    private const int DEPOT_CHECK_INTERVAL = 60; // 60 Sim-Frames ~ 1s bei 1x Speed

    private void UpdateDepotZoneBindings()
    {
        bool isDrawing = m_DepotZoneToolSystem?.IsDrawingZone ?? false;
        bool isEditing = m_DepotZoneToolSystem?.IsEditingZone ?? false;  // V403

        // V412.2: Update Drawing State Binding when state active or transitioning
        bool needsUpdate = isDrawing || isEditing ||
                            m_WasDrawingLastFrame || m_WasEditingLastFrame;

        if (needsUpdate)
        {
            m_DepotZoneDrawingStateBinding?.Update();

            // V400.72: Re-enable overlay when drawing finishes (Drawing→Fertig transition)
            if (!isDrawing && m_WasDrawingLastFrame)
            {
                UpdateOverlayVisibility();
            }

            // V409: Editing→Fertig transition
            if (!isEditing && m_WasEditingLastFrame)
            {
                UpdateOverlayVisibility();
            }
        }
        // V400.90: Detect Drawing→Fertig transition (zone just created)
        bool justFinishedDrawing = !isDrawing && m_WasDrawingLastFrame;
        m_WasDrawingLastFrame = isDrawing;
        m_WasEditingLastFrame = isEditing;  // V403.4

        // V400.90: Throttle depot/zone change detection for performance
        // V426.113: Sim-Frame-basierter Counter (FPS-unabhaengig)
        // Skip throttling if zone was just created (immediate refresh needed)
        uint depotSimFrame = m_SimulationSystem.frameIndex;
        if (depotSimFrame != m_LastDepotCheckSimFrame)
        {
            m_LastDepotCheckSimFrame = depotSimFrame;
            m_DepotCheckFrameCounter++;
        }
        if (!justFinishedDrawing && m_DepotCheckFrameCounter < DEPOT_CHECK_INTERVAL)
            return;
        m_DepotCheckFrameCounter = 0;

        // V401.58: IMMER refreshen wenn Panel offen (activeVehicles aendern sich staendig!)
        // Performance: 60-Frame-Throttle (oben) + VehicleStatsCache 1s TTL = ~1 Update/Sekunde
        bool needsRefresh = m_IsDepotZonesPanelOpen;

        // Auch refreshen wenn Panel zu aber Anzahl sich aendert (z.B. Zone geloescht)
        int currentCount = m_DepotZoneSystem?.GetZoneCount() ?? 0;
        int currentDepotCount = m_DepotZoneSystem?.GetTotalDepotCount() ?? 0;
        if (currentCount != m_LastKnownZoneCount || currentDepotCount != m_LastKnownDepotCount)
        {
            m_LastKnownZoneCount = currentCount;
            m_LastKnownDepotCount = currentDepotCount;
            needsRefresh = true;
        }

        if (needsRefresh)
        {
            RefreshAvailableDepotZones();
        }

        // V401.53: Update activity history with normalizedTime (persisted in component)
        if (m_DepotZoneSystem != null)
        {
            float normalizedTime = m_TimeSystem?.normalizedTime ?? 0f;
            m_DepotZoneSystem.UpdateActivityHistory(normalizedTime);
        }
    }

    /// <summary>
    /// V400.72: Central overlay visibility — only show when panel open AND zones tab active
    /// </summary>
    private void UpdateOverlayVisibility()
    {
        if (m_DepotZoneOverlaySystem != null)
        {
            bool shouldShow = m_IsDepotZonesPanelOpen && m_IsZonesTabActive;
            m_DepotZoneOverlaySystem.Enabled = shouldShow;
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] V400.72: Overlay.Enabled={shouldShow} (panel={m_IsDepotZonesPanelOpen}, tab={m_IsZonesTabActive})"); // V426.115
        }
    }

    // === DRAWING STATE JSON ===

    private string GetDepotZoneDrawingStateJson()
    {
        bool isDrawing = m_DepotZoneToolSystem?.IsDrawingZone ?? false;
        int pointCount = m_DepotZoneToolSystem?.ZonePointCount ?? 0;
        int maxPoints = m_DepotZoneToolSystem?.MaxZonePoints ?? 20;
        int minPoints = m_DepotZoneToolSystem?.MinZonePoints ?? 3;
        bool creationFailed = m_DepotZoneToolSystem?.LastZoneCreationFailed ?? false;  // V401.45
        // V403: Editing-State
        bool isEditing = m_DepotZoneToolSystem?.IsEditingZone ?? false;
        // V403.3: MUSS m_ZoneId verwenden, nicht Entity.Index!
        int editingZoneId = -1;
        if (isEditing)
        {
            var editingEntity = m_DepotZoneToolSystem.EditingZoneEntity;
            if (editingEntity != Entity.Null && EntityManager.HasComponent<DepotZoneData>(editingEntity))
            {
                editingZoneId = EntityManager.GetComponentData<DepotZoneData>(editingEntity).m_ZoneId;
            }
        }

        // Manuelles JSON — kein JsonConvert fuer simple Struktur
        // V412.3: isPending komplett entfernt (war immer false seit V402.6)
        return $"{{\"isDrawing\":{(isDrawing ? "true" : "false")}," +
               $"\"pointCount\":{pointCount}," +
               $"\"maxPoints\":{maxPoints}," +
               $"\"minPoints\":{minPoints}," +
               $"\"creationFailed\":{(creationFailed ? "true" : "false")}," +
               $"\"isEditing\":{(isEditing ? "true" : "false")}," +
               $"\"editingZoneId\":{editingZoneId}}}";
    }

    // === HANDLERS ===

    private void HandleDeleteDepotZone(int zoneId)
    {
        var zoneSystem = m_DepotZoneSystem;
        if (zoneSystem == null) return;

        var zoneEntity = zoneSystem.GetZoneById(zoneId);
        if (zoneEntity != Entity.Null)
        {
            // V401.27: Cleanup is now handled inside DeleteZone() - no double cleanup needed!
            // DepotZoneSystem.DeleteZone() calls ClearLineAssignmentsForZone() internally
            zoneSystem.DeleteZone(zoneEntity);
            Mod.LogDebug($"[UISystem] V401.27: Depot zone {zoneId} deleted"); // V442.41: DEBUG (Doppel zu DepotZoneSystem "Deleting zone")
        }
        RefreshAvailableDepotZones();
    }

    // V401.45: CleanupLineAssignmentsForZone() removed — dead code since V401.27.
    // DepotZoneSystem.ClearLineAssignmentsForZone() handles this inside DeleteZone().

    private void HandleRenameDepotZone(int zoneId, string name)
    {
        var zoneSystem = m_DepotZoneSystem;
        if (zoneSystem == null) return;

        var zoneEntity = zoneSystem.GetZoneById(zoneId);
        if (zoneEntity == Entity.Null) return;

        zoneSystem.SetZoneName(zoneEntity, name);
        RefreshAvailableDepotZones();
    }

    private void HandleSetDepotZoneColor(int zoneId, int colorIndex)
    {
        var zoneSystem = m_DepotZoneSystem;
        if (zoneSystem == null) return;

        var zoneEntity = zoneSystem.GetZoneById(zoneId);
        if (zoneEntity == Entity.Null) return;

        if (colorIndex < 0 || colorIndex >= DepotZoneData.PRESET_COLORS.Length)
            colorIndex = 0;
        uint color = DepotZoneData.PRESET_COLORS[colorIndex];
        zoneSystem.SetZoneColor(zoneEntity, color);
        RefreshAvailableDepotZones();
    }

    private void HandleSetDepotZoneActive(int zoneId, bool active)
    {
        var zoneSystem = m_DepotZoneSystem;
        if (zoneSystem == null) return;

        var zoneEntity = zoneSystem.GetZoneById(zoneId);
        if (zoneEntity == Entity.Null) return;

        zoneSystem.SetZoneActive(zoneEntity, active);
        RefreshAvailableDepotZones();
    }
}
