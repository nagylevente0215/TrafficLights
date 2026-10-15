#if TCZ_ENABLED
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.MobilityHub;
using Colossal.UI.Binding;
using Game.UI;
using Newtonsoft.Json;
using System.Collections.Generic;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.UI;

/// <summary>
/// V372: Traffic Control Zones - UI Bindings
/// Migrated from MobilityHub/P+R to TCZ.
///
/// V369: Observer Pattern - MobilityHubSelectionSystem statt MobilityHubToolSystem
/// V365: Zone Overlay - Panel Status Tracking fuer Overlay Rendering
///
/// WICHTIG: m_TrafficControlZoneSystem und m_MobilityHubSelectionSystem werden in UISystem.cs deklariert!
/// Diese partial class nutzt nur die dort deklarierten Fields.
/// </summary>
public partial class UISystem
{
    // KEINE Field Declarations hier! Die sind in UISystem.cs:
    // - internal MobilityHub.TrafficControlZoneSystem m_TrafficControlZoneSystem;
    // - internal MobilityHub.MobilityHubSelectionSystem m_MobilityHubSelectionSystem;

    // V340: Binding-Variable für periodisches Update
    private GetterValueBinding<string> m_MobilityHubPanelBinding;

    // V365: Panel Status Tracking für Zone Overlay Rendering
    private bool m_IsMobilityHubPanelOpen = false;
    public bool IsMobilityHubPanelOpen => m_IsMobilityHubPanelOpen;

    // === DATA CLASSES FOR JSON ===

    /// <summary>
    /// V372: Simplified panel data - Zone-focused, no Hub data.
    /// </summary>
    private class MobilityHubPanelData
    {
        // V372: Zone Drawing State
        public bool isDrawingZone;
        public int zonePointCount;
        public int maxZonePoints;
        public int minZonePoints;
        public int zoneTargetHub;
        // V372: Zone List
        public List<ZoneListItem> zoneList;
    }

    /// <summary>
    /// V372: Zone list item with TCZ rule fields.
    /// </summary>
    private class ZoneListItem
    {
        public int entity;
        public int zoneId;
        public string name;
        public string colorHex;
        public bool isActive;
        // V372: TCZ Rule Summary
        public bool speedLimitEnabled;
        public int speedLimitKmh;
        public bool throughTrafficEnabled;
        public int throughTrafficPenalty;
        public int vehicleRestrictions;  // Bitfield
        public int presetType;
        public int activeRuleCount;
    }

    // === BINDINGS ===

    private void AddMobilityHubBindings()
    {
        // V340: Data binding - als Variable speichern für periodisches Update
        m_MobilityHubPanelBinding = new GetterValueBinding<string>(
            "C2VM.TLE",
            "GetMobilityHubPanelData",
            () => GetMobilityHubPanelDataJson()
        );
        AddBinding(m_MobilityHubPanelBinding);

        // V372: Hub-specific bindings removed (CallSetMobilityHubRadius, CallCreateMobilityHub,
        // CallRemoveMobilityHub, CallSelectMobilityHub)

        // V342: Tool-based Selection Actions (MÜSSEN TriggerBinding<string> sein!)
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallStartMobilityHubSelection",
            (json) => HandleStartSelection()
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallCancelMobilityHubSelection",
            (json) => HandleCancelSelection()
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallClearMobilityHubSelection",
            (json) => HandleClearSelection()
        ));

        // V350: Zone Drawing Actions
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallStartZoneDrawing",
            (json) => HandleStartZoneDrawing(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallCancelZoneDrawing",
            (json) => HandleCancelZoneDrawing()
        ));

        // V352: Zone Management Actions
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallDeleteZone",
            (json) => HandleDeleteZone(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallRenameZone",
            (json) => HandleRenameZone(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallSetZoneColor",
            (json) => HandleSetZoneColor(json)
        ));

        // V360: Manual zone refresh
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallRefreshZone",
            (json) => HandleRefreshZone(json)
        ));

        // V373: TCZ Rule Bindings
        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallSetZoneSpeedLimit",
            (json) => HandleSetZoneSpeedLimit(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallSetZoneThroughTraffic",
            (json) => HandleSetZoneThroughTraffic(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallSetZoneVehicleRestriction",
            (json) => HandleSetZoneVehicleRestriction(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallApplyZonePreset",
            (json) => HandleApplyZonePreset(json)
        ));

        AddBinding(new TriggerBinding<string>(
            "C2VM.TLE",
            "CallSetZoneActive",
            (json) => HandleSetZoneActive(json)
        ));

        // V365: Panel open/close tracking for Zone Overlay rendering
        // V369-FIX: Aktiviert/Deaktiviert ZoneOverlaySystem basierend auf Panel-State
        AddBinding(new TriggerBinding<bool>(
            "C2VM.TLE",
            "SetMobilityHubPanelOpen",
            (isOpen) => {
                m_IsMobilityHubPanelOpen = isOpen;
                // V369-FIX: ZoneOverlaySystem aktivieren/deaktivieren
                if (m_ZoneOverlaySystem != null)
                {
                    m_ZoneOverlaySystem.Enabled = isOpen;
                }
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[UISystem] V372: Panel {(isOpen ? "opened" : "closed")}, ZoneOverlay.Enabled={isOpen}"); // V426.115: Guards gegen String-Interpolation GC-Druck
            }
        ));

        Mod.LogDebug("[UISystem] V373: Traffic Control Zone bindings registered (incl. TCZ rule setters)"); // V442.41: DEBUG (Boot-Spur)
    }

    // === BINDING HANDLERS ===

    private string GetMobilityHubPanelDataJson()
    {
        var data = new MobilityHubPanelData
        {
            // V372: Zone Drawing State
            isDrawingZone = false,
            zonePointCount = 0,
            maxZonePoints = 20,
            minZonePoints = 3,
            zoneTargetHub = 0,
            // V372: Zone List
            zoneList = new List<ZoneListItem>()
        };

        try
        {
            // V372: Get zone list from TrafficControlZoneSystem
            var zoneSystem = m_TrafficControlZoneSystem;
            if (zoneSystem != null)
            {
                // V400.94: using für automatisches Dispose
                using var zones = zoneSystem.GetAllZones();
                for (int i = 0; i < zones.Length; i++)
                {
                    var zoneEntity = zones[i];
                    if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) continue;

                    var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);

                    // Convert color to hex string
                    byte r = (byte)((zoneData.m_Color >> 24) & 0xFF);
                    byte g = (byte)((zoneData.m_Color >> 16) & 0xFF);
                    byte b = (byte)((zoneData.m_Color >> 8) & 0xFF);
                    string colorHex = $"#{r:X2}{g:X2}{b:X2}";

                    data.zoneList.Add(new ZoneListItem
                    {
                        entity = zoneEntity.Index,
                        zoneId = zoneData.m_ZoneId,
                        name = zoneData.m_ZoneName.ToString(),
                        colorHex = colorHex,
                        isActive = zoneData.m_IsActive,
                        // V372: TCZ Rule Summary
                        speedLimitEnabled = zoneData.m_SpeedLimitEnabled,
                        speedLimitKmh = zoneData.m_SpeedLimitKmh,
                        throughTrafficEnabled = zoneData.m_ThroughTrafficEnabled,
                        throughTrafficPenalty = zoneData.m_ThroughTrafficPenalty,
                        vehicleRestrictions = zoneData.m_VehicleRestrictions,
                        presetType = zoneData.m_PresetType,
                        activeRuleCount = zoneData.GetActiveRuleCount()
                    });
                }
                // V400.94: Dispose entfernt — using handled das automatisch
            }

            // V369: Zone Drawing State from SelectionSystem
            if (m_MobilityHubSelectionSystem != null)
            {
                data.isDrawingZone = m_MobilityHubSelectionSystem.IsDrawingZone;
                data.zonePointCount = m_MobilityHubSelectionSystem.ZonePointCount;
                data.maxZonePoints = m_MobilityHubSelectionSystem.MaxZonePoints;
                data.minZonePoints = m_MobilityHubSelectionSystem.MinZonePoints;
                data.zoneTargetHub = m_MobilityHubSelectionSystem.ZoneTargetHub.Index;
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] Error getting panel data: {ex.Message}");
        }

        return JsonConvert.SerializeObject(data);
    }

    // V372: Hub handlers removed (HandleSetRadius, HandleCreateHub, HandleRemoveHub, HandleSelectHub)

    // V369: Selection Handlers (Observer Pattern)

    private void HandleStartSelection()
    {
        m_MobilityHubSelectionSystem?.StartSelection();
        Mod.LogDebug("[UISystem] V372: Selection started via UI"); // V442.41: DEBUG (UI-Navigation)
    }

    private void HandleCancelSelection()
    {
        m_MobilityHubSelectionSystem?.CancelSelection();
        Mod.LogDebug("[UISystem] V372: Selection cancelled via UI"); // V442.41: DEBUG (UI-Navigation)
    }

    private void HandleClearSelection()
    {
        m_MobilityHubSelectionSystem?.ClearSelection();
        Mod.LogDebug("[UISystem] V372: Selection cleared via UI"); // V442.41: DEBUG (UI-Navigation)
    }

    // V350: Zone Drawing Handlers

    private void HandleStartZoneDrawing(string json)
    {
        try
        {
            // V372: Simplified - always Zone-First mode, no hub lookup
            m_MobilityHubSelectionSystem?.StartZoneDrawing();
            Mod.LogDebug("[UISystem] V372: Zone drawing started (Zone-First mode)"); // V442.41: DEBUG (UI-Navigation)
        }
        catch (System.Exception ex)
        {
            // V372: Even on error, try to start
            m_MobilityHubSelectionSystem?.StartZoneDrawing();
            Mod.LogDebug($"[UISystem] V372: Zone drawing started (fallback): {ex.Message}"); // V442.41: DEBUG (UI-Navigation)
        }
    }

    private void HandleCancelZoneDrawing()
    {
        m_MobilityHubSelectionSystem?.CancelZoneDrawing();
        Mod.LogDebug("[UISystem] V372: Zone drawing cancelled via UI"); // V442.41: DEBUG (UI-Navigation)
    }

    // V352: Zone Management Handlers

    private void HandleDeleteZone(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
            if (data != null && data.TryGetValue("zoneId", out int zoneId))
            {
                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        bool success = zoneSystem.DeleteZone(zoneEntity);
                        if (success)
                        {
                            Mod.LogDebug($"[UISystem] Zone {zoneId} deleted via UI"); // V442.41: DEBUG (Doppel zu TrafficControlZoneSystem "Deleting zone")
                            m_MobilityHubPanelBinding?.Update();
                        }
                    }
                    else
                    {
                        Mod.LogWarn($"[UISystem] Cannot delete zone - zone {zoneId} not found");
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] Error deleting zone: {ex.Message}");
        }
    }

    private void HandleRenameZone(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out object zoneIdObj) &&
                data.TryGetValue("name", out object nameObj))
            {
                int zoneId = System.Convert.ToInt32(zoneIdObj);
                string newName = nameObj?.ToString() ?? "";

                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        bool success = zoneSystem.SetZoneName(zoneEntity, newName);
                        if (success)
                        {
                            Mod.LogInfo($"[UISystem] Zone {zoneId} renamed to '{newName}' via UI");
                            m_MobilityHubPanelBinding?.Update();
                        }
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] Error renaming zone: {ex.Message}");
        }
    }

    private void HandleSetZoneColor(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out object zoneIdObj) &&
                data.TryGetValue("colorIndex", out object colorIndexObj))
            {
                int zoneId = System.Convert.ToInt32(zoneIdObj);
                int colorIndex = System.Convert.ToInt32(colorIndexObj);

                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        // Get color from preset
                        uint color = TrafficControlZoneData.PRESET_COLORS[colorIndex % TrafficControlZoneData.PRESET_COLORS.Length];
                        bool success = zoneSystem.SetZoneColor(zoneEntity, color);
                        if (success)
                        {
                            Mod.LogDebug($"[UISystem] Zone {zoneId} color changed to preset {colorIndex} via UI"); // V442.41: DEBUG (Kosmetik-Klick)
                            m_MobilityHubPanelBinding?.Update();
                        }
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] Error setting zone color: {ex.Message}");
        }
    }

    // V360: Manual zone refresh handler
    private void HandleRefreshZone(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
            if (data != null && data.TryGetValue("zoneId", out int zoneId))
            {
                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    bool success = zoneSystem.RefreshZone(zoneId);
                    if (success)
                    {
                        Mod.LogDebug($"[UISystem] V372: Zone {zoneId} refreshed via UI"); // V442.41: DEBUG (UI-Navigation)
                        m_MobilityHubPanelBinding?.Update();
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] Error refreshing zone: {ex.Message}");
        }
    }

    // =========================================================================
    // V373: TCZ Rule Handlers
    // =========================================================================

    private void HandleSetZoneSpeedLimit(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out object zoneIdObj) &&
                data.TryGetValue("enabled", out object enabledObj) &&
                data.TryGetValue("speedKmh", out object speedObj))
            {
                int zoneId = System.Convert.ToInt32(zoneIdObj);
                bool enabled = System.Convert.ToBoolean(enabledObj);
                byte speedKmh = (byte)System.Convert.ToInt32(speedObj);

                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        zoneSystem.SetSpeedLimit(zoneEntity, enabled, speedKmh);
                        m_MobilityHubPanelBinding?.Update();
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] V373: Error setting speed limit: {ex.Message}");
        }
    }

    private void HandleSetZoneThroughTraffic(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out object zoneIdObj) &&
                data.TryGetValue("enabled", out object enabledObj) &&
                data.TryGetValue("penalty", out object penaltyObj))
            {
                int zoneId = System.Convert.ToInt32(zoneIdObj);
                bool enabled = System.Convert.ToBoolean(enabledObj);
                byte penalty = (byte)System.Convert.ToInt32(penaltyObj);

                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        zoneSystem.SetThroughTraffic(zoneEntity, enabled, penalty);
                        m_MobilityHubPanelBinding?.Update();
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] V373: Error setting through-traffic: {ex.Message}");
        }
    }

    private void HandleSetZoneVehicleRestriction(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out object zoneIdObj) &&
                data.TryGetValue("flag", out object flagObj) &&
                data.TryGetValue("restricted", out object restrictedObj))
            {
                int zoneId = System.Convert.ToInt32(zoneIdObj);
                int flagValue = System.Convert.ToInt32(flagObj);
                bool restricted = System.Convert.ToBoolean(restrictedObj);

                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        zoneSystem.SetVehicleRestriction(zoneEntity, (VehicleRestrictionFlags)flagValue, restricted);
                        m_MobilityHubPanelBinding?.Update();
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] V373: Error setting vehicle restriction: {ex.Message}");
        }
    }

    private void HandleApplyZonePreset(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, int>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out int zoneId) &&
                data.TryGetValue("preset", out int presetValue))
            {
                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        zoneSystem.ApplyPreset(zoneEntity, (ZonePresetType)presetValue);
                        m_MobilityHubPanelBinding?.Update();
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] V373: Error applying preset: {ex.Message}");
        }
    }

    private void HandleSetZoneActive(string json)
    {
        try
        {
            var data = JsonConvert.DeserializeObject<Dictionary<string, object>>(json);
            if (data != null &&
                data.TryGetValue("zoneId", out object zoneIdObj) &&
                data.TryGetValue("active", out object activeObj))
            {
                int zoneId = System.Convert.ToInt32(zoneIdObj);
                bool active = System.Convert.ToBoolean(activeObj);

                var zoneSystem = m_TrafficControlZoneSystem;
                if (zoneSystem != null)
                {
                    var zoneEntity = zoneSystem.GetZoneById(zoneId);
                    if (zoneEntity != Entity.Null)
                    {
                        zoneSystem.SetZoneActive(zoneEntity, active);
                        m_MobilityHubPanelBinding?.Update();
                    }
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[UISystem] V373: Error setting zone active: {ex.Message}");
        }
    }
}
#endif // TCZ_ENABLED
