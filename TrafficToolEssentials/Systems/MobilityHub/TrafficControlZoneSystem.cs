#if TCZ_ENABLED
using System.Collections.Generic;
using C2VM.TrafficToolEssentials.Components;
using Colossal.Serialization.Entities;
using Game;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.MobilityHub;

/// <summary>
/// V372: Traffic Control Zone System.
/// Manages zone entities for traffic control rules (speed limits, through-traffic, vehicle restrictions).
/// Migrated from ParkAndRideZoneSystem - detection logic removed.
/// </summary>
public partial class TrafficControlZoneSystem : GameSystemBase
{

    // Queries
    private EntityQuery m_ZoneQuery;

    private int m_NextZoneId = 1;
    private bool m_HasRecoveredAfterLoad = false;

    // =========================================================================
    // LIFECYCLE
    // =========================================================================

    protected override void OnCreate()
    {
        base.OnCreate();

        // Zone query
        m_ZoneQuery = GetEntityQuery(
            ComponentType.ReadOnly<TrafficControlZoneData>()
        );

        Mod.LogDebug("[TrafficControlZoneSystem] V372: System created"); // V442.41: DEBUG (Boot-Spur)
    }

    protected override void OnUpdate()
    {
        // V372: No automatic updates - zones are static until edited
    }

    protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        Mod.LogDebug($"[TrafficControlZoneSystem] V372: OnGameLoadingComplete (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)

        m_HasRecoveredAfterLoad = false;
        RecoverAfterLoad();
    }

    // =========================================================================
    // V372: MANUAL REFRESH
    // =========================================================================

    /// <summary>
    /// V372: Manually refresh a zone (recalculates centroid).
    /// </summary>
    public bool RefreshZone(int zoneId)
    {
        Entity zoneEntity = GetZoneById(zoneId);
        if (zoneEntity == Entity.Null)
        {
            Mod.LogWarn($"[TrafficControlZoneSystem] RefreshZone: Zone {zoneId} not found");
            return false;
        }

        RecalculateCentroid(zoneEntity);

        Mod.LogDebug($"[TrafficControlZoneSystem] V372: Zone {zoneId} refreshed"); // V442.41: DEBUG (UI-Navigation)
        return true;
    }

    /// <summary>
    /// V372: Recalculate centroid for a zone (called after polygon edit).
    /// </summary>
    public void RecalculateCentroid(Entity zoneEntity)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return;
        if (!EntityManager.HasBuffer<TrafficControlZonePoint>(zoneEntity)) return;

        var pointBuffer = EntityManager.GetBuffer<TrafficControlZonePoint>(zoneEntity);
        var points = new List<float3>(pointBuffer.Length);
        for (int i = 0; i < pointBuffer.Length; i++)
            points.Add(pointBuffer[i].m_Position);

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.m_Centroid = CalculateCentroid(points);
        EntityManager.SetComponentData(zoneEntity, zoneData);
    }

    // =========================================================================
    // ZONE CREATION
    // =========================================================================

    /// <summary>
    /// V372: Creates a new Traffic Control Zone from polygon points.
    /// </summary>
    public Entity CreateZone(List<float3> points, uint color = 0)
    {
        if (points == null || points.Count < 3)
        {
            Mod.LogDebug("[TrafficControlZoneSystem] CreateZone failed: Need at least 3 points"); // V442.41: DEBUG (Eingabe-Validierung)
            return Entity.Null;
        }

        if (points.Count > 20)
        {
            Mod.LogWarn("[TrafficControlZoneSystem] CreateZone: Truncating to 20 points"); // V442.41: WARN (User-Daten werden gekappt = WARN)
            points = points.GetRange(0, 20);
        }

        // Create entity
        Entity zoneEntity = EntityManager.CreateEntity();

        // Calculate centroid
        float3 centroid = CalculateCentroid(points);

        // Add zone data
        int zoneId = m_NextZoneId++;
        var zoneData = TrafficControlZoneData.Create(zoneId, color);
        zoneData.m_PointCount = (byte)points.Count;
        zoneData.m_Centroid = centroid;
        EntityManager.AddComponentData(zoneEntity, zoneData);

        // Add polygon points buffer
        var pointBuffer = EntityManager.AddBuffer<TrafficControlZonePoint>(zoneEntity);
        for (int i = 0; i < points.Count; i++)
        {
            pointBuffer.Add(TrafficControlZonePoint.Create(points[i], i));
        }

        Mod.LogInfo($"[TrafficControlZoneSystem] V372: Created zone {zoneId} with {points.Count} points at centroid ({centroid.x:F0}, {centroid.z:F0})");

        return zoneEntity;
    }

    // =========================================================================
    // ZONE DELETION
    // =========================================================================

    public bool DeleteZone(Entity zoneEntity)
    {
        if (zoneEntity == Entity.Null || !EntityManager.Exists(zoneEntity))
            return false;

        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity))
            return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        Mod.LogInfo($"[TrafficControlZoneSystem] Deleting zone {zoneData.m_ZoneId}");

        EntityManager.DestroyEntity(zoneEntity);
        return true;
    }

    // =========================================================================
    // ZONE QUERIES
    // =========================================================================

    public NativeList<Entity> GetAllZones(Allocator allocator = Allocator.Temp)
    {
        var result = new NativeList<Entity>(16, allocator);
        var entities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < entities.Length; i++)
        {
            result.Add(entities[i]);
        }

        entities.Dispose();
        return result;
    }

    public Entity GetZoneById(int zoneId)
    {
        var entities = m_ZoneQuery.ToEntityArray(Allocator.Temp);
        Entity result = Entity.Null;

        for (int i = 0; i < entities.Length; i++)
        {
            var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(entities[i]);
            if (zoneData.m_ZoneId == zoneId)
            {
                result = entities[i];
                break;
            }
        }

        entities.Dispose();
        return result;
    }

    // =========================================================================
    // ZONE MODIFICATION
    // =========================================================================

    public bool SetZoneColor(Entity zoneEntity, uint color)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.m_Color = color;
        EntityManager.SetComponentData(zoneEntity, zoneData);
        return true;
    }

    public bool SetZoneName(Entity zoneEntity, string name)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        // V426.108 (DZD-1): UTF-8 truncation guard (FixedString64Bytes max 61 UTF-8 bytes)
        string safeName = name?.Trim() ?? "";
        while (safeName.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(safeName) > 61)
            safeName = C2VM.TrafficToolEssentials.Utils.StringUtils.TrimLastCodePoint(safeName); // V443.43: Surrogate-safe
        zoneData.m_ZoneName = new FixedString64Bytes(safeName);
        EntityManager.SetComponentData(zoneEntity, zoneData);
        return true;
    }

    // =========================================================================
    // V373: TCZ RULE SETTERS
    // =========================================================================

    /// <summary>V373: Set speed limit for a zone.</summary>
    /// <param name="zoneEntity">Zone entity</param>
    /// <param name="enabled">Enable/disable speed limit</param>
    /// <param name="speedKmh">Speed in km/h (20/30/40/50/60/80/100), 0 to disable</param>
    public bool SetSpeedLimit(Entity zoneEntity, bool enabled, byte speedKmh)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.m_SpeedLimitEnabled = enabled;
        zoneData.m_SpeedLimitKmh = speedKmh;
        zoneData.m_PresetType = (byte)ZonePresetType.Custom; // Manuelle Aenderung -> Custom
        EntityManager.SetComponentData(zoneEntity, zoneData);

        Mod.LogInfo($"[TrafficControlZoneSystem] V373: Zone {zoneData.m_ZoneId} speed limit: {(enabled ? $"{speedKmh} km/h" : "disabled")}");
        return true;
    }

    /// <summary>V373: Set through-traffic penalty for a zone.</summary>
    /// <param name="zoneEntity">Zone entity</param>
    /// <param name="enabled">Enable/disable through-traffic control</param>
    /// <param name="penaltyPercent">Penalty 0-100%</param>
    public bool SetThroughTraffic(Entity zoneEntity, bool enabled, byte penaltyPercent)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.m_ThroughTrafficEnabled = enabled;
        zoneData.m_ThroughTrafficPenalty = penaltyPercent;
        zoneData.m_PresetType = (byte)ZonePresetType.Custom;
        EntityManager.SetComponentData(zoneEntity, zoneData);

        Mod.LogInfo($"[TrafficControlZoneSystem] V373: Zone {zoneData.m_ZoneId} through-traffic: {(enabled ? $"{penaltyPercent}%" : "disabled")}");
        return true;
    }

    /// <summary>V373: Set a vehicle restriction flag for a zone.</summary>
    /// <param name="zoneEntity">Zone entity</param>
    /// <param name="flag">Which vehicle type</param>
    /// <param name="restricted">true = banned, false = allowed</param>
    public bool SetVehicleRestriction(Entity zoneEntity, VehicleRestrictionFlags flag, bool restricted)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.SetRestriction(flag, restricted);
        zoneData.m_PresetType = (byte)ZonePresetType.Custom;
        EntityManager.SetComponentData(zoneEntity, zoneData);

        Mod.LogInfo($"[TrafficControlZoneSystem] V373: Zone {zoneData.m_ZoneId} vehicle {flag}: {(restricted ? "restricted" : "allowed")}");
        return true;
    }

    /// <summary>V373: Apply a preset to a zone (overwrites all rules).</summary>
    public bool ApplyPreset(Entity zoneEntity, ZonePresetType preset)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.ApplyPreset(preset);
        EntityManager.SetComponentData(zoneEntity, zoneData);

        Mod.LogInfo($"[TrafficControlZoneSystem] V373: Zone {zoneData.m_ZoneId} preset applied: {preset}");
        return true;
    }

    /// <summary>V373: Toggle zone active/inactive.</summary>
    public bool SetZoneActive(Entity zoneEntity, bool active)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity)) return false;

        var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);
        zoneData.m_IsActive = active;
        EntityManager.SetComponentData(zoneEntity, zoneData);

        Mod.LogInfo($"[TrafficControlZoneSystem] V373: Zone {zoneData.m_ZoneId} active: {active}");
        return true;
    }

    // =========================================================================
    // POLYGON HELPERS
    // =========================================================================

    public List<float3> GetZonePolygonPoints(Entity zoneEntity)
    {
        var result = new List<float3>();

        if (!EntityManager.HasBuffer<TrafficControlZonePoint>(zoneEntity)) return result;

        var buffer = EntityManager.GetBuffer<TrafficControlZonePoint>(zoneEntity);
        for (int i = 0; i < buffer.Length; i++)
        {
            result.Add(buffer[i].m_Position);
        }

        return result;
    }

    public float3 GetZoneCenter(Entity zoneEntity)
    {
        if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity))
            return float3.zero;

        return EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity).m_Centroid;
    }

    private static float3 CalculateCentroid(List<float3> points)
    {
        if (points == null || points.Count == 0) return float3.zero;

        float3 sum = float3.zero;
        foreach (var p in points)
        {
            sum += p;
        }
        return sum / points.Count;
    }

    /// <summary>
    /// Ray casting algorithm to check if point is inside polygon (XZ plane).
    /// </summary>
    public static bool IsPointInPolygon(float3 point, NativeArray<float3> polygon)
    {
        if (polygon.Length < 3) return false;

        bool inside = false;
        int j = polygon.Length - 1;

        for (int i = 0; i < polygon.Length; i++)
        {
            float xi = polygon[i].x, zi = polygon[i].z;
            float xj = polygon[j].x, zj = polygon[j].z;

            if (((zi > point.z) != (zj > point.z)) &&
                (point.x < (xj - xi) * (point.z - zi) / (zj - zi) + xi))
            {
                inside = !inside;
            }

            j = i;
        }

        return inside;
    }

    public static bool IsPointInPolygon(float3 point, List<float3> polygon)
    {
        if (polygon == null || polygon.Count < 3) return false;

        var native = new NativeArray<float3>(polygon.Count, Allocator.Temp);
        for (int i = 0; i < polygon.Count; i++)
        {
            native[i] = polygon[i];
        }

        bool result = IsPointInPolygon(point, native);
        native.Dispose();
        return result;
    }

    // =========================================================================
    // SAVE/LOAD RECOVERY
    // =========================================================================

    public void RecoverAfterLoad()
    {
        if (m_HasRecoveredAfterLoad) return;
        m_HasRecoveredAfterLoad = true;

        RecoverNextZoneId();

        Mod.LogDebug("[TrafficControlZoneSystem] V372: Recovery complete"); // V442.41: DEBUG (Recovery-Spur ohne Zahl)
    }

    private void RecoverNextZoneId()
    {
        var entities = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        if (entities.Length == 0)
        {
            m_NextZoneId = 1;
            entities.Dispose();
            return;
        }

        int maxId = 0;
        for (int i = 0; i < entities.Length; i++)
        {
            var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(entities[i]);
            if (zoneData.m_ZoneId > maxId) maxId = zoneData.m_ZoneId;
        }

        m_NextZoneId = maxId + 1;
        entities.Dispose();

        Mod.LogDebug($"[TrafficControlZoneSystem] V372: NextZoneId={m_NextZoneId}"); // V442.41: DEBUG (Recovery-Detail)
    }

    public void ResetRecoveryFlag()
    {
        m_HasRecoveredAfterLoad = false;
    }
}
#endif // TCZ_ENABLED
