#if TCZ_ENABLED
using System;
using Colossal.Serialization.Entities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V371: Traffic Control Zone component - zone-based traffic control.
/// Supports:
/// - Speed limits (20-100 km/h)
/// - Through-traffic penalties (routing deterrent)
/// - Vehicle restrictions (by type + low emission zones)
/// - Presets for common use cases
///
/// The polygon points are stored in TrafficControlZonePoint buffer.
/// </summary>
public struct TrafficControlZoneData : IComponentData, ISerializable
{
    private ushort m_SchemaVersion;

    // =========================================================================
    // IDENTITY FIELDS (migrated from ParkAndRideZoneData)
    // =========================================================================

    /// <summary>Unique zone identifier for UI reference.</summary>
    public int m_ZoneId;

    /// <summary>Display color (RGBA packed as uint: 0xRRGGBBAA).</summary>
    public uint m_Color;

    /// <summary>User-defined name for the zone.</summary>
    public FixedString64Bytes m_ZoneName;

    /// <summary>Number of valid polygon points (max 20).</summary>
    public byte m_PointCount;

    /// <summary>Is the zone currently active?</summary>
    public bool m_IsActive;

    /// <summary>Centroid position for distance calculations and camera navigation.</summary>
    public float3 m_Centroid;

    // =========================================================================
    // TCZ RULE FIELDS
    // =========================================================================

    /// <summary>Is speed limit rule enabled?</summary>
    public bool m_SpeedLimitEnabled;

    /// <summary>Speed limit in km/h (0=off, 20/30/40/50/60/80/100).</summary>
    public byte m_SpeedLimitKmh;

    /// <summary>Is through-traffic control enabled?</summary>
    public bool m_ThroughTrafficEnabled;

    /// <summary>Through-traffic penalty percentage (0-100).</summary>
    public byte m_ThroughTrafficPenalty;

    /// <summary>Vehicle restrictions bitfield (see VehicleRestrictionFlags).</summary>
    public ushort m_VehicleRestrictions;

    /// <summary>Preset type used to configure this zone.</summary>
    public byte m_PresetType;

    // =========================================================================
    // CACHED ANALYTICS (Phase 3, not serialized)
    // =========================================================================

    /// <summary>Daily vehicle count passing through zone.</summary>
    public int m_DailyVehicleCount;

    /// <summary>Daily through-traffic count.</summary>
    public int m_DailyThroughTraffic;

    /// <summary>Daily diverted vehicles count.</summary>
    public int m_DailyDivertedVehicles;

    // =========================================================================
    // CONSTANTS
    // =========================================================================

    /// <summary>Valid speed limit presets.</summary>
    public static readonly byte[] SPEED_PRESETS = { 0, 20, 30, 40, 50, 60, 80, 100 };

    // =========================================================================
    // PREDEFINED COLORS
    // =========================================================================

    public static readonly uint COLOR_BLUE = 0x3B82F6A0;      // Blue with alpha
    public static readonly uint COLOR_GREEN = 0x22C55EA0;     // Green with alpha
    public static readonly uint COLOR_ORANGE = 0xF97316A0;    // Orange with alpha
    public static readonly uint COLOR_PURPLE = 0xA855F7A0;    // Purple with alpha
    public static readonly uint COLOR_RED = 0xEF4444A0;       // Red with alpha
    public static readonly uint COLOR_TEAL = 0x14B8A6A0;      // Teal with alpha
    public static readonly uint COLOR_PINK = 0xEC4899A0;      // Pink with alpha
    public static readonly uint COLOR_AMBER = 0xF59E0BA0;     // Amber with alpha

    public static readonly uint[] PRESET_COLORS = new uint[]
    {
        COLOR_BLUE, COLOR_GREEN, COLOR_ORANGE, COLOR_PURPLE, COLOR_RED, COLOR_TEAL, COLOR_PINK, COLOR_AMBER
    };

    // =========================================================================
    // FACTORY METHODS
    // =========================================================================

    /// <summary>
    /// Creates a new Traffic Control Zone with all rules disabled.
    /// </summary>
    public static TrafficControlZoneData Create(int zoneId, uint color = 0)
    {
        return new TrafficControlZoneData
        {
            m_SchemaVersion = 4, // V371: Schema version 4
            m_ZoneId = zoneId,
            m_Color = color == 0 ? PRESET_COLORS[zoneId % PRESET_COLORS.Length] : color,
            m_ZoneName = default,
            m_PointCount = 0,
            m_IsActive = true,
            m_Centroid = float3.zero,
            // TCZ rules - all off by default
            m_SpeedLimitEnabled = false,
            m_SpeedLimitKmh = 0,
            m_ThroughTrafficEnabled = false,
            m_ThroughTrafficPenalty = 0,
            m_VehicleRestrictions = 0,
            m_PresetType = (byte)ZonePresetType.Custom,
            // Analytics reset
            m_DailyVehicleCount = 0,
            m_DailyThroughTraffic = 0,
            m_DailyDivertedVehicles = 0
        };
    }

    /// <summary>
    /// Creates a new Traffic Control Zone with preset configuration.
    /// </summary>
    public static TrafficControlZoneData CreateFromPreset(int zoneId, ZonePresetType preset, uint color = 0)
    {
        var zone = Create(zoneId, color);
        zone.ApplyPreset(preset);
        return zone;
    }

    /// <summary>
    /// Applies a preset configuration to this zone.
    /// </summary>
    public void ApplyPreset(ZonePresetType preset)
    {
        m_PresetType = (byte)preset;

        switch (preset)
        {
            case ZonePresetType.Custom:
                // All rules off
                m_SpeedLimitEnabled = false;
                m_SpeedLimitKmh = 0;
                m_ThroughTrafficEnabled = false;
                m_ThroughTrafficPenalty = 0;
                m_VehicleRestrictions = 0;
                break;

            case ZonePresetType.Residential:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 30;
                m_ThroughTrafficEnabled = true;
                m_ThroughTrafficPenalty = 50;
                m_VehicleRestrictions = (ushort)VehicleRestrictionFlags.HeavyTrucks;
                break;

            case ZonePresetType.CityCenter:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 30;
                m_ThroughTrafficEnabled = true;
                m_ThroughTrafficPenalty = 80;
                m_VehicleRestrictions = (ushort)(VehicleRestrictionFlags.HeavyTrucks | VehicleRestrictionFlags.LowEmissionZone);
                break;

            case ZonePresetType.SchoolZone:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 20;
                m_ThroughTrafficEnabled = true;
                m_ThroughTrafficPenalty = 30;
                m_VehicleRestrictions = (ushort)VehicleRestrictionFlags.HeavyTrucks;
                break;

            case ZonePresetType.Commercial:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 50;
                m_ThroughTrafficEnabled = true;
                m_ThroughTrafficPenalty = 10;
                m_VehicleRestrictions = 0;
                break;

            case ZonePresetType.Industrial:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 60;
                m_ThroughTrafficEnabled = false;
                m_ThroughTrafficPenalty = 0;
                m_VehicleRestrictions = 0;
                break;

            case ZonePresetType.ResidentsOnly:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 30;
                m_ThroughTrafficEnabled = true;
                m_ThroughTrafficPenalty = 80;
                m_VehicleRestrictions = 0;
                break;

            case ZonePresetType.LowEmission:
                m_SpeedLimitEnabled = true;
                m_SpeedLimitKmh = 40;
                m_ThroughTrafficEnabled = true;
                m_ThroughTrafficPenalty = 30;
                m_VehicleRestrictions = (ushort)(VehicleRestrictionFlags.HeavyTrucks | VehicleRestrictionFlags.LowEmissionZone);
                break;
        }
    }

    // =========================================================================
    // HELPER METHODS - Vehicle Restrictions
    // =========================================================================

    /// <summary>Checks if a specific restriction flag is set.</summary>
    public readonly bool IsRestricted(VehicleRestrictionFlags flag)
    {
        return (m_VehicleRestrictions & (ushort)flag) != 0;
    }

    /// <summary>Sets or clears a specific restriction flag.</summary>
    public void SetRestriction(VehicleRestrictionFlags flag, bool restricted)
    {
        if (restricted)
            m_VehicleRestrictions |= (ushort)flag;
        else
            m_VehicleRestrictions &= (ushort)~flag;
    }

    /// <summary>Is this a Low Emission Zone?</summary>
    public readonly bool IsLowEmissionZone => IsRestricted(VehicleRestrictionFlags.LowEmissionZone);

    /// <summary>Does this zone have any active rules?</summary>
    public readonly bool HasActiveRules =>
        m_SpeedLimitEnabled ||
        m_ThroughTrafficEnabled ||
        m_VehicleRestrictions != 0;

    /// <summary>Gets the preset type as enum.</summary>
    public readonly ZonePresetType PresetType => (ZonePresetType)m_PresetType;

    /// <summary>
    /// Calculates rule intensity (0.0-1.0) for visual representation.
    /// Higher intensity = more restrictive zone.
    /// </summary>
    public readonly float GetRuleIntensity()
    {
        float intensity = 0f;

        // Speed limit contribution (max 0.3) - lower limit = higher intensity
        if (m_SpeedLimitEnabled && m_SpeedLimitKmh > 0)
        {
            // 20 km/h = 0.3, 100 km/h = 0.06
            intensity += 0.3f * (1f - (m_SpeedLimitKmh - 20f) / 80f);
        }

        // Through-traffic contribution (max 0.3)
        if (m_ThroughTrafficEnabled)
        {
            intensity += 0.3f * (m_ThroughTrafficPenalty / 100f);
        }

        // Vehicle restrictions contribution (max 0.25) - count set bits (0-4 vehicle types)
        int restrictionCount = 0;
        if (IsRestricted(VehicleRestrictionFlags.PrivateCars)) restrictionCount++;
        if (IsRestricted(VehicleRestrictionFlags.DeliveryVans)) restrictionCount++;
        if (IsRestricted(VehicleRestrictionFlags.HeavyTrucks)) restrictionCount++;
        if (IsRestricted(VehicleRestrictionFlags.Buses)) restrictionCount++;
        if (IsRestricted(VehicleRestrictionFlags.Taxis)) restrictionCount++;
        intensity += 0.25f * (restrictionCount / 5f);

        // LEZ contribution (0.15)
        if (IsLowEmissionZone)
        {
            intensity += 0.15f;
        }

        return math.saturate(intensity);
    }

    /// <summary>
    /// Returns fill color with alpha scaled by rule intensity.
    /// More restrictive zones appear more opaque.
    /// </summary>
    public readonly UnityEngine.Color GetIntensityFillColor()
    {
        float r = ((m_Color >> 24) & 0xFF) / 255f;
        float g = ((m_Color >> 16) & 0xFF) / 255f;
        float b = ((m_Color >> 8) & 0xFF) / 255f;
        // Alpha range: 0.08 (minimal rules) to 0.25 (maximum rules)
        float alpha = math.lerp(0.08f, 0.25f, GetRuleIntensity());
        return new UnityEngine.Color(r, g, b, alpha);
    }

    /// <summary>Counts the number of active rule categories.</summary>
    public readonly int GetActiveRuleCount()
    {
        int count = 0;
        if (m_SpeedLimitEnabled) count++;
        if (m_ThroughTrafficEnabled) count++;
        if (m_VehicleRestrictions != 0) count++;
        return count;
    }

    // =========================================================================
    // HELPER METHODS - Colors
    // =========================================================================

    /// <summary>Returns the fill color with reduced alpha for rendering.</summary>
    public readonly UnityEngine.Color GetFillColor()
    {
        float r = ((m_Color >> 24) & 0xFF) / 255f;
        float g = ((m_Color >> 16) & 0xFF) / 255f;
        float b = ((m_Color >> 8) & 0xFF) / 255f;
        return new UnityEngine.Color(r, g, b, 0.12f);
    }

    /// <summary>Returns the outline color (full opacity).</summary>
    public readonly UnityEngine.Color GetOutlineColor()
    {
        float r = ((m_Color >> 24) & 0xFF) / 255f;
        float g = ((m_Color >> 16) & 0xFF) / 255f;
        float b = ((m_Color >> 8) & 0xFF) / 255f;
        return new UnityEngine.Color(r, g, b, 1f);
    }

    // =========================================================================
    // SERIALIZATION
    // =========================================================================

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write((ushort)4); // V371: Schema version 4

        // Identity fields
        writer.Write(m_ZoneId);
        writer.Write(m_Color);
        writer.Write(m_ZoneName.ToString());
        writer.Write(m_PointCount);
        writer.Write(m_IsActive);
        writer.Write(m_Centroid);

        // TCZ rule fields
        writer.Write(m_SpeedLimitEnabled);
        writer.Write(m_SpeedLimitKmh);
        writer.Write(m_ThroughTrafficEnabled);
        writer.Write(m_ThroughTrafficPenalty);
        writer.Write(m_VehicleRestrictions);
        writer.Write(m_PresetType);

        // Analytics NOT serialized - recalculated at runtime
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        reader.Read(out m_ZoneId);

        // V2 migration: skip old m_AssignedHubId field
        if (m_SchemaVersion == 2)
        {
            reader.Read(out int _legacyHubId);
        }

        reader.Read(out m_Color);
        reader.Read(out string zoneName);
        // V426.108 (DZS-1): Truncate on read to prevent ArgumentException from corrupt/future saves
        string safeZoneName = zoneName ?? "";
        while (safeZoneName.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(safeZoneName) > 61)
            safeZoneName = Utils.StringUtils.TrimLastCodePoint(safeZoneName); // V443.43: Surrogate-safe
        m_ZoneName = new FixedString64Bytes(safeZoneName);
        reader.Read(out m_PointCount);
        reader.Read(out m_IsActive);

        // V3 fields
        if (m_SchemaVersion >= 3)
        {
            // V3 had m_AutoDetectStops which we skip
            if (m_SchemaVersion == 3)
            {
                reader.Read(out bool _legacyAutoDetectStops);
            }
            reader.Read(out m_Centroid);
        }
        else
        {
            m_Centroid = float3.zero; // Will be recalculated
        }

        // V4 TCZ rule fields
        if (m_SchemaVersion >= 4)
        {
            reader.Read(out m_SpeedLimitEnabled);
            reader.Read(out m_SpeedLimitKmh);
            reader.Read(out m_ThroughTrafficEnabled);
            reader.Read(out m_ThroughTrafficPenalty);
            reader.Read(out m_VehicleRestrictions);
            reader.Read(out m_PresetType);
        }
        else
        {
            // Migrated from P+R zone - set TCZ defaults (all rules off)
            m_SpeedLimitEnabled = false;
            m_SpeedLimitKmh = 0;
            m_ThroughTrafficEnabled = false;
            m_ThroughTrafficPenalty = 0;
            m_VehicleRestrictions = 0;
            m_PresetType = (byte)ZonePresetType.Custom;
        }

        // Analytics reset - recalculated at runtime
        m_DailyVehicleCount = 0;
        m_DailyThroughTraffic = 0;
        m_DailyDivertedVehicles = 0;
    }
}

// =============================================================================
// ENUMS
// =============================================================================

/// <summary>
/// V371: Vehicle restriction flags for Traffic Control Zones.
/// Can be combined as bitfield.
/// </summary>
[Flags]
public enum VehicleRestrictionFlags : ushort
{
    None            = 0,
    PrivateCars     = 1 << 0,
    DeliveryVans    = 1 << 1,
    HeavyTrucks     = 1 << 2,
    Buses           = 1 << 3,
    Taxis           = 1 << 4,
    // Bits 5-7 reserved for future vehicle types
    LowEmissionZone = 1 << 8,
}

/// <summary>
/// V371: Preset types for common Traffic Control Zone configurations.
/// </summary>
public enum ZonePresetType : byte
{
    Custom = 0,
    Residential = 1,
    CityCenter = 2,
    SchoolZone = 3,
    Commercial = 4,
    Industrial = 5,
    ResidentsOnly = 6,
    LowEmission = 7,
}
#endif // TCZ_ENABLED
