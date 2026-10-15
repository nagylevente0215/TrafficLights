using System;
using System.Text;
using Colossal.Serialization.Entities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V400.43: Depot Zone component — zone-based depot assignment for transit lines.
/// Polygon points stored in DepotZonePoint buffer.
/// EIGENSTAENDIG — kein TCZ-Bezug!
/// V401.43: Added m_AllowUnrestrictedLines field.
///          When true, unrestricted lines (without zone assignment)
///          can use depots in this zone. Default is false.
///          Schema version bumped to 2 for backwards compatibility.
/// V401.53: Added persistent activity history (12 buckets × 4h = 48h ring buffer).
///          Schema version bumped to 3.
/// V401.53b: Robustness — GC-free WriteActivityHistoryTo(StringBuilder), input sanitization,
///           backwards time detection, comprehensive Deserialize validation.
/// </summary>
public struct DepotZoneData : IComponentData, ISerializable
{
    private ushort m_SchemaVersion;

    // Identity
    public int m_ZoneId;
    public uint m_Color;                    // RGBA packed: 0xRRGGBBAA
    public FixedString64Bytes m_ZoneName;
    public byte m_PointCount;
    public bool m_IsActive;
    /// <summary>
    /// V448.0: Legacy-Slot — seit Schema 4 NICHT mehr serialisiert und von keinem System mehr geschrieben
    /// (V447.0 O-DZD: kein Leser im Projekt; die beiden Schreibstellen in DepotZoneSystem sind entfernt).
    /// Bleibt per Auftrag deklariert; Schema <= 3 liest die 12 Bytes und verwirft sie. Wert ist immer float3.zero.
    /// </summary>
    public float3 m_Centroid;

    // V401.43: Allow unrestricted lines to use depots in this zone
    public bool m_AllowUnrestrictedLines;

    // V401.53: Activity History (12 buckets × 4h = 48h)
    // Ring buffer: oldest at WriteIndex, newest at (WriteIndex - 1 + 12) % 12
    public int m_Act00, m_Act01, m_Act02, m_Act03, m_Act04, m_Act05;
    public int m_Act06, m_Act07, m_Act08, m_Act09, m_Act10, m_Act11;
    public byte m_ActWriteIndex;     // 0-11: Next position to write
    public byte m_ActCount;          // 0-12: Number of valid samples
    public float m_ActLastNormTime;  // Last normalizedTime when sample was taken
    public int m_ActLastDayNum;      // Day counter (increments on day wrap)

    public const int ACTIVITY_HISTORY_SIZE = 12;
    public const float HOURS_PER_BUCKET = 4f;

    // Predefined colors (same palette as TCZ for visual consistency)
    public static readonly uint COLOR_BLUE   = 0x3B82F6A0;
    public static readonly uint COLOR_GREEN  = 0x22C55EA0;
    public static readonly uint COLOR_ORANGE = 0xF97316A0;
    public static readonly uint COLOR_PURPLE = 0xA855F7A0;
    public static readonly uint COLOR_RED    = 0xEF4444A0;
    public static readonly uint COLOR_TEAL   = 0x14B8A6A0;
    public static readonly uint COLOR_PINK   = 0xEC4899A0;
    public static readonly uint COLOR_AMBER  = 0xF59E0BA0;

    public static readonly uint[] PRESET_COLORS = new uint[]
    {
        COLOR_BLUE, COLOR_GREEN, COLOR_ORANGE, COLOR_PURPLE,
        COLOR_RED, COLOR_TEAL, COLOR_PINK, COLOR_AMBER
    };

    // V401.53: Set value at ring buffer index
    public void SetActivityAt(int index, int value)
    {
        switch (index % 12)
        {
            case 0: m_Act00 = value; break;
            case 1: m_Act01 = value; break;
            case 2: m_Act02 = value; break;
            case 3: m_Act03 = value; break;
            case 4: m_Act04 = value; break;
            case 5: m_Act05 = value; break;
            case 6: m_Act06 = value; break;
            case 7: m_Act07 = value; break;
            case 8: m_Act08 = value; break;
            case 9: m_Act09 = value; break;
            case 10: m_Act10 = value; break;
            case 11: m_Act11 = value; break;
        }
    }

    // V401.53: Get value at ring buffer index
    public readonly int GetActivityAt(int index)
    {
        return (index % 12) switch
        {
            0 => m_Act00, 1 => m_Act01, 2 => m_Act02, 3 => m_Act03,
            4 => m_Act04, 5 => m_Act05, 6 => m_Act06, 7 => m_Act07,
            8 => m_Act08, 9 => m_Act09, 10 => m_Act10, 11 => m_Act11,
            _ => 0
        };
    }

    /// <summary>
    /// V401.53b: Write activity history directly to StringBuilder (GC-free).
    /// Oldest first, comma-separated. Called from JSON builder.
    /// </summary>
    public readonly void WriteActivityHistoryTo(StringBuilder sb)
    {
        for (int i = 0; i < m_ActCount; i++)
        {
            if (i > 0) sb.Append(',');
            int readIndex = (m_ActWriteIndex - m_ActCount + i + ACTIVITY_HISTORY_SIZE) % ACTIVITY_HISTORY_SIZE;
            sb.Append(GetActivityAt(readIndex));
        }
    }

    /// <summary>
    /// V401.53b: DEPRECATED - Creates GC pressure! Use WriteActivityHistoryTo() instead.
    /// Kept for backwards compatibility but marked obsolete.
    /// </summary>
    [Obsolete("Use WriteActivityHistoryTo(StringBuilder) to avoid GC allocation")]
    public readonly int[] GetActivityHistoryArray()
    {
        var result = new int[m_ActCount];
        for (int i = 0; i < m_ActCount; i++)
        {
            int readIndex = (m_ActWriteIndex - m_ActCount + i + ACTIVITY_HISTORY_SIZE) % ACTIVITY_HISTORY_SIZE;
            result[i] = GetActivityAt(readIndex);
        }
        return result;
    }

    /// <summary>
    /// V401.53b: Add new sample to ring buffer with input sanitization.
    /// </summary>
    public void AddActivitySample(int activeVehicles)
    {
        // V401.53b: Sanitize - no negative values, cap at reasonable max
        int sanitized = Math.Max(0, Math.Min(activeVehicles, 9999));
        SetActivityAt(m_ActWriteIndex, sanitized);
        m_ActWriteIndex = (byte)((m_ActWriteIndex + 1) % ACTIVITY_HISTORY_SIZE);
        if (m_ActCount < ACTIVITY_HISTORY_SIZE) m_ActCount++;
    }

    /// <summary>
    /// V401.53b: Check if new sample is needed (every 4 in-game hours).
    /// Handles day wrap AND backwards time jumps (save/load).
    /// </summary>
    public bool ShouldCaptureActivity(float currentNormalizedTime, out bool isNewDay)
    {
        isNewDay = false;

        // V401.53b: Validate input - skip invalid times
        if (currentNormalizedTime < 0f || currentNormalizedTime > 1f)
            return false;

        // First sample ever
        if (m_ActCount == 0 && m_ActLastNormTime == 0)
            return true;

        // V401.53b: Detect backwards time jump (loaded different save, time manipulation)
        // If time went significantly backwards (more than 4h = 0.167), skip this update
        // Exception: day wrap (was > 0.8, now < 0.2) is normal
        float timeDelta = currentNormalizedTime - m_ActLastNormTime;
        if (timeDelta < -0.167f && timeDelta > -0.8f)
        {
            // Backwards jump that's NOT a day wrap - skip silently
            return false;
        }

        // Detect day wrap: was > 0.8, now < 0.2
        if (m_ActLastNormTime > 0.8f && currentNormalizedTime < 0.2f)
            isNewDay = true;

        // Current bucket (0-5 for 6 buckets per day, 4h each)
        int currentBucket = (int)(currentNormalizedTime * 24f / HOURS_PER_BUCKET);
        int lastBucket = (int)(m_ActLastNormTime * 24f / HOURS_PER_BUCKET);

        // Sample if different bucket OR new day
        return currentBucket != lastBucket || isNewDay;
    }

    // Factory
    public static DepotZoneData Create(int zoneId, uint color = 0)
    {
        return new DepotZoneData
        {
            m_SchemaVersion = 4,  // V448.0: Schema version 4 (3 = V401.53 Activity-History)
            m_ZoneId = zoneId,
            m_Color = color == 0 ? PRESET_COLORS[zoneId % PRESET_COLORS.Length] : color,
            m_ZoneName = default,
            m_PointCount = 0,
            m_IsActive = true,
            m_Centroid = float3.zero,
            m_AllowUnrestrictedLines = false,  // V401.43: Default OFF
            // V401.53: Initialize activity history
            m_Act00 = 0, m_Act01 = 0, m_Act02 = 0, m_Act03 = 0,
            m_Act04 = 0, m_Act05 = 0, m_Act06 = 0, m_Act07 = 0,
            m_Act08 = 0, m_Act09 = 0, m_Act10 = 0, m_Act11 = 0,
            m_ActWriteIndex = 0,
            m_ActCount = 0,
            m_ActLastNormTime = 0,
            m_ActLastDayNum = 0,
        };
    }

    // Helper Properties
    // V453.0 (E-2): RGB-Extraktion in Helfer gezogen (vorher identisch in GetFillColor/GetOutlineColor)
    private readonly UnityEngine.Color GetColorWithAlpha(float alpha)
    {
        float r = ((m_Color >> 24) & 0xFF) / 255f;
        float g = ((m_Color >> 16) & 0xFF) / 255f;
        float b = ((m_Color >> 8) & 0xFF) / 255f;
        return new UnityEngine.Color(r, g, b, alpha);
    }

    public readonly UnityEngine.Color GetFillColor() => GetColorWithAlpha(0.15f);

    public readonly UnityEngine.Color GetOutlineColor() => GetColorWithAlpha(1f);

    // V448.0: Schema 4 payload (nach dem Laengen-Praefix) = 4 (ZoneId int) + 4 (Color uint) + 1 (PointCount byte)
    // + 1 (IsActive bool) + 1 (AllowUnrestrictedLines bool) + 48 (12 x Act int) + 1 (ActWriteIndex byte)
    // + 1 (ActCount byte) + 4 (ActLastNormTime float) + 4 (ActLastDayNum int) = 69 feste Bytes
    // + ZoneName als string (4 B Laengen-int + Zeichen-Bytes, Formel-Quelle StringUtils.SerializedStringByteLength).
    // Schema 3 trug zusaetzlich m_Centroid (12 B, float3) zwischen IsActive und AllowUnrestrictedLines.
    private const ushort SCHEMA4_FIXED_PAYLOAD = 69;

    // Serialization — reader.Read(out var) Pattern!
    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        m_SchemaVersion = 4; // V448.0: Schema-Bump — Laengen-Praefix + m_Centroid raus (3 = V401.53 Activity-History)
        writer.Write(m_SchemaVersion);
        // V448.0: Laengen-Praefix (PTH-V426.110-Muster); der Name ist variabel lang, deshalb dynamisch — der String
        // wird EINMAL materialisiert und fuer Laenge UND Write benutzt.
        string zoneName = m_ZoneName.ToString();
        writer.Write((ushort)(SCHEMA4_FIXED_PAYLOAD + Utils.StringUtils.SerializedStringByteLength(zoneName)));
        writer.Write(m_ZoneId);
        writer.Write(m_Color);
        writer.Write(zoneName);
        writer.Write(m_PointCount);
        writer.Write(m_IsActive);
        // V448.0: m_Centroid wird NICHT mehr geschrieben (V447.0 O-DZD: toter serialisierter Wert, kein Leser).
        writer.Write(m_AllowUnrestrictedLines);  // V401.43: New field

        // V401.53: Activity history
        writer.Write(m_Act00); writer.Write(m_Act01); writer.Write(m_Act02); writer.Write(m_Act03);
        writer.Write(m_Act04); writer.Write(m_Act05); writer.Write(m_Act06); writer.Write(m_Act07);
        writer.Write(m_Act08); writer.Write(m_Act09); writer.Write(m_Act10); writer.Write(m_Act11);
        writer.Write(m_ActWriteIndex);
        writer.Write(m_ActCount);
        writer.Write(m_ActLastNormTime);
        writer.Write(m_ActLastDayNum);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        // V448.0: Schema 4+ traegt einen Laengen-Praefix. Unbekanntes kuenftiges Schema: byte-genau drainen und die
        // Zone als INAKTIVE Default-Zone (Id 0) zuruecklassen — Tool, Overlay, Dispatch ueberspringen !m_IsActive
        // (DepotZoneToolSystem:588, DepotZoneSystem:455, DepotZoneOverlaySystem:282, DepotZoneDispatchSystem:2355),
        // RecoverNextZoneId bildet nur das Maximum. Der Load gelingt; die Zone ist wirkungslos, bis der User sie
        // loescht (Downgrade-Fall: aelterer Build liest neueren Save). Schema <= 3 hat KEINEN Praefix und liest unten
        // wie bisher (Bestands-Saves bit-identisch).
        if (m_SchemaVersion >= 4)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != 4)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                this = Create(0);
                m_IsActive = false;
                return;
            }
        }
        reader.Read(out m_ZoneId);
        reader.Read(out m_Color);
        reader.Read(out string zoneName);
        // V426.108 (DZS-1): Truncate on read to prevent ArgumentException from corrupt/future saves
        // V447.0: Formel-Quelle StringUtils.TruncateToFixedString64 (vorher die V443.43-Schleife inline)
        m_ZoneName = new FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(zoneName));
        reader.Read(out m_PointCount);
        reader.Read(out m_IsActive);
        // V448.0: m_Centroid liegt nur in Schema <= 3 im Save (12 B, float3) — lesen und verwerfen; ab Schema 4 nicht
        // mehr geschrieben. Das Feld bleibt float3.zero (kein Leser, s. Feld-Kommentar).
        if (m_SchemaVersion <= 3)
        {
            reader.Read(out float3 _);
        }

        // V401.43: Read new field if schema version >= 2
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out m_AllowUnrestrictedLines);
        }
        else
        {
            m_AllowUnrestrictedLines = false;  // Default for old saves
        }

        // V401.53: Activity history (schema >= 3)
        if (m_SchemaVersion >= 3)
        {
            reader.Read(out m_Act00); reader.Read(out m_Act01); reader.Read(out m_Act02); reader.Read(out m_Act03);
            reader.Read(out m_Act04); reader.Read(out m_Act05); reader.Read(out m_Act06); reader.Read(out m_Act07);
            reader.Read(out m_Act08); reader.Read(out m_Act09); reader.Read(out m_Act10); reader.Read(out m_Act11);
            reader.Read(out m_ActWriteIndex);
            reader.Read(out m_ActCount);
            reader.Read(out m_ActLastNormTime);
            reader.Read(out m_ActLastDayNum);

            // V401.53b: Comprehensive sanity checks with self-healing

            // Index bounds
            if (m_ActWriteIndex >= ACTIVITY_HISTORY_SIZE)
                m_ActWriteIndex = 0;
            if (m_ActCount > ACTIVITY_HISTORY_SIZE)
                m_ActCount = ACTIVITY_HISTORY_SIZE;

            // NormalizedTime bounds (0.0 to 1.0)
            if (m_ActLastNormTime < 0f || m_ActLastNormTime > 1f || float.IsNaN(m_ActLastNormTime))
                m_ActLastNormTime = 0f;

            // Day counter sanity (negative = corrupted)
            if (m_ActLastDayNum < 0)
                m_ActLastDayNum = 0;

            // V401.53b: Validate ALL history values - no negative, no absurd numbers
            // Max reasonable: ~500 vehicles per zone (10 depots x 50 capacity)
            const int MAX_REASONABLE_VEHICLES = 1000;

            if (m_Act00 < 0 || m_Act00 > MAX_REASONABLE_VEHICLES) m_Act00 = 0;
            if (m_Act01 < 0 || m_Act01 > MAX_REASONABLE_VEHICLES) m_Act01 = 0;
            if (m_Act02 < 0 || m_Act02 > MAX_REASONABLE_VEHICLES) m_Act02 = 0;
            if (m_Act03 < 0 || m_Act03 > MAX_REASONABLE_VEHICLES) m_Act03 = 0;
            if (m_Act04 < 0 || m_Act04 > MAX_REASONABLE_VEHICLES) m_Act04 = 0;
            if (m_Act05 < 0 || m_Act05 > MAX_REASONABLE_VEHICLES) m_Act05 = 0;
            if (m_Act06 < 0 || m_Act06 > MAX_REASONABLE_VEHICLES) m_Act06 = 0;
            if (m_Act07 < 0 || m_Act07 > MAX_REASONABLE_VEHICLES) m_Act07 = 0;
            if (m_Act08 < 0 || m_Act08 > MAX_REASONABLE_VEHICLES) m_Act08 = 0;
            if (m_Act09 < 0 || m_Act09 > MAX_REASONABLE_VEHICLES) m_Act09 = 0;
            if (m_Act10 < 0 || m_Act10 > MAX_REASONABLE_VEHICLES) m_Act10 = 0;
            if (m_Act11 < 0 || m_Act11 > MAX_REASONABLE_VEHICLES) m_Act11 = 0;
        }
        else
        {
            // Default for old saves - start fresh
            m_Act00 = m_Act01 = m_Act02 = m_Act03 = 0;
            m_Act04 = m_Act05 = m_Act06 = m_Act07 = 0;
            m_Act08 = m_Act09 = m_Act10 = m_Act11 = 0;
            m_ActWriteIndex = 0;
            m_ActCount = 0;
            m_ActLastNormTime = 0;
            m_ActLastDayNum = 0;
        }

        // Sanity
        if (m_ZoneId < 0) m_ZoneId = 0;
    }
}
