using Colossal.Serialization.Entities;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// Represents a sync group for green wave synchronization.
/// Multiple intersections can reference the same group to synchronize their traffic light cycles.
/// Stored as a buffer on a singleton entity managed by SyncGroupSystem.
/// </summary>
public struct SyncGroup : IBufferElementData, ISerializable
{
    private ushort m_SchemaVersion;

    /// <summary>
    /// Unique identifier for this group. 0 means "no group".
    /// </summary>
    public uint m_GroupId;

    /// <summary>
    /// Display name for this group (max 64 bytes / ~32 chars).
    /// </summary>
    public FixedString64Bytes m_GroupName;

    /// <summary>
    /// Base cycle duration in seconds for this group.
    /// All intersections in the group should ideally have similar cycle durations.
    /// </summary>
    public ushort m_BaseCycleDuration;

    /// <summary>
    /// Runtime timer that increments each frame. Not serialized.
    /// Used to synchronize all intersections in this group.
    /// </summary>
    public uint m_GroupTimer;
    
    /// <summary>
    /// Timestamp (GroupTimer value) when REF gave the GO signal.
    /// Used for offset calculation - entities with offset wait until
    /// (m_GroupTimer - m_GoTimestamp) >= their offset.
    /// Reset to 0 when not in GO phase. Not serialized.
    /// </summary>
    public uint m_GoTimestamp;
    
    // === TIME WINDOWS FOR SCHEDULED ACTIVATION ===
    // Each time window has a start and end hour (0-23), or 255 for "always on"
    // Up to 3 time windows supported (e.g., morning rush, evening rush, night)
    
    /// <summary>
    /// If true, the group is always active. If false, only active during time windows.
    /// </summary>
    public bool m_AlwaysActive;
    
    /// <summary>
    /// Time window 1: Start hour (0-23). 255 = disabled.
    /// </summary>
    public byte m_TimeWindow1Start;
    
    /// <summary>
    /// Time window 1: End hour (0-23). 255 = disabled.
    /// </summary>
    public byte m_TimeWindow1End;
    
    /// <summary>
    /// Time window 2: Start hour (0-23). 255 = disabled.
    /// </summary>
    public byte m_TimeWindow2Start;
    
    /// <summary>
    /// Time window 2: End hour (0-23). 255 = disabled.
    /// </summary>
    public byte m_TimeWindow2End;
    
    /// <summary>
    /// Time window 3: Start hour (0-23). 255 = disabled.
    /// </summary>
    public byte m_TimeWindow3Start;
    
    /// <summary>
    /// Time window 3: End hour (0-23). 255 = disabled.
    /// </summary>
    public byte m_TimeWindow3End;

    // V448.0: Schema 3 payload (nach dem Laengen-Praefix) = 4 (GroupId uint) + 2 (BaseCycleDuration ushort)
    // + 1 (AlwaysActive bool) + 6 (3 x TimeWindow Start/End byte) = 13 feste Bytes
    // + Name als string (4 B Laengen-int + Zeichen-Bytes, Formel-Quelle StringUtils.SerializedStringByteLength).
    // Maximum bei 61 UTF-8-Bytes Name deutlich unter 200 — ushort reicht.
    private const ushort SCHEMA3_FIXED_PAYLOAD = 13;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        m_SchemaVersion = 3;  // V448.0: Schema-Bump — Laengen-Praefix (2 = time windows)
        writer.Write(m_SchemaVersion);
        // V448.0: Laengen-Praefix (PTH-V426.110-Muster) — ein aelterer Build (>= V448.0) draint ein kuenftiges Schema
        // byte-genau statt mit ComponentSerializerException abzubrechen. Der Name ist variabel lang, deshalb wird der
        // Payload dynamisch berechnet; der String wird EINMAL materialisiert und fuer Laenge UND Write benutzt.
        string groupName = m_GroupName.ToString();
        writer.Write((ushort)(SCHEMA3_FIXED_PAYLOAD + Utils.StringUtils.SerializedStringByteLength(groupName)));
        writer.Write(m_GroupId);
        // FixedString64Bytes can't be serialized directly - convert to string
        writer.Write(groupName);
        writer.Write(m_BaseCycleDuration);
        // Time window fields (new in schema v2)
        writer.Write(m_AlwaysActive);
        writer.Write(m_TimeWindow1Start);
        writer.Write(m_TimeWindow1End);
        writer.Write(m_TimeWindow2Start);
        writer.Write(m_TimeWindow2End);
        writer.Write(m_TimeWindow3Start);
        writer.Write(m_TimeWindow3End);
        // m_GroupTimer is NOT serialized - it resets on load
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        // V448.0: Schema 3+ traegt einen Laengen-Praefix. Unbekanntes (kuenftiges) Schema: Payload byte-genau drainen
        // und das Element auf Ctor-Defaults setzen (GroupId 0 = "keine Gruppe": ApplySyncToIntersections erkennt es nie
        // als Mitgliedschaft, s. SyncGroupManager V447.0 — wirkungslos, aber der Load gelingt; Downgrade-Fall).
        // Schema <= 2 hat KEINEN Praefix und liest wie bisher (Bestands-Saves bit-identisch).
        if (m_SchemaVersion >= 3)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != 3)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                this = new SyncGroup();
                return;
            }
        }
        reader.Read(out m_GroupId);
        // Read string and convert to FixedString64Bytes
        reader.Read(out string groupName);
        // V426.108 (DZS-1): Truncate on read to prevent ArgumentException from corrupt/future saves
        // V447.0: Formel-Quelle StringUtils.TruncateToFixedString64 (vorher die V443.43-Schleife inline)
        m_GroupName = new FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(groupName));
        reader.Read(out m_BaseCycleDuration);
        
        // Time window fields (schema v2+)
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out m_AlwaysActive);
            reader.Read(out m_TimeWindow1Start);
            reader.Read(out m_TimeWindow1End);
            reader.Read(out m_TimeWindow2Start);
            reader.Read(out m_TimeWindow2End);
            reader.Read(out m_TimeWindow3Start);
            reader.Read(out m_TimeWindow3End);
        }
        else
        {
            // Default for old data: always active
            m_AlwaysActive = true;
            m_TimeWindow1Start = 255;
            m_TimeWindow1End = 255;
            m_TimeWindow2Start = 255;
            m_TimeWindow2End = 255;
            m_TimeWindow3Start = 255;
            m_TimeWindow3End = 255;
        }
        
        // Reset timer on load
        m_GroupTimer = 0;
        m_GoTimestamp = 0;
    }

    public SyncGroup()
    {
        m_SchemaVersion = 3; // V448.0
        m_GroupId = 0;
        m_GroupName = default;
        m_BaseCycleDuration = 60;
        m_GroupTimer = 0;
        m_GoTimestamp = 0;
        // Default: always active
        m_AlwaysActive = true;
        m_TimeWindow1Start = 255;
        m_TimeWindow1End = 255;
        m_TimeWindow2Start = 255;
        m_TimeWindow2End = 255;
        m_TimeWindow3Start = 255;
        m_TimeWindow3End = 255;
    }

    public SyncGroup(uint groupId, string name, ushort cycleDuration)
    {
        m_SchemaVersion = 3; // V448.0
        m_GroupId = groupId;
        // V426.108 (DZD-1): UTF-8 truncation guard + null-safety — V447.0: Formel-Quelle TruncateToFixedString64
        m_GroupName = new FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(name?.Trim()));
        m_BaseCycleDuration = cycleDuration;
        m_GroupTimer = 0;
        m_GoTimestamp = 0;
        // Default: always active
        m_AlwaysActive = true;
        m_TimeWindow1Start = 255;
        m_TimeWindow1End = 255;
        m_TimeWindow2Start = 255;
        m_TimeWindow2End = 255;
        m_TimeWindow3Start = 255;
        m_TimeWindow3End = 255;
    }
    
    /// <summary>
    /// Checks if the group is currently active based on the game hour.
    /// </summary>
    /// <param name="gameHour">Current game hour (0-23)</param>
    /// <returns>True if the group should be active</returns>
    public readonly bool IsActiveAtHour(int gameHour)
    {
        if (m_AlwaysActive) return true;
        
        // Check each time window
        if (IsHourInWindow(gameHour, m_TimeWindow1Start, m_TimeWindow1End)) return true;
        if (IsHourInWindow(gameHour, m_TimeWindow2Start, m_TimeWindow2End)) return true;
        if (IsHourInWindow(gameHour, m_TimeWindow3Start, m_TimeWindow3End)) return true;
        
        return false;
    }
    
    /// <summary>
    /// Checks if an hour falls within a time window.
    /// Handles windows that span midnight (e.g., 22:00 - 02:00).
    /// </summary>
    private static bool IsHourInWindow(int hour, byte windowStart, byte windowEnd)
    {
        // 255 = disabled window
        if (windowStart == 255 || windowEnd == 255) return false;
        
        if (windowStart <= windowEnd)
        {
            // Normal window: e.g., 07:00 - 09:00
            return hour >= windowStart && hour < windowEnd;
        }
        else
        {
            // Window spans midnight: e.g., 22:00 - 02:00
            return hour >= windowStart || hour < windowEnd;
        }
    }

    /// <summary>
    /// Gets the group name as a regular string.
    /// </summary>
    public readonly string GetName()
    {
        return m_GroupName.ToString();
    }

    /// <summary>
    /// Sets the group name from a string.
    /// </summary>
    public void SetName(string name)
    {
        // V426.108 (DZD-1): UTF-8 truncation guard + null-safety — V447.0: Formel-Quelle TruncateToFixedString64
        m_GroupName = new FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(name?.Trim()));
    }
}

/// <summary>
/// Singleton component that manages sync group ID generation.
/// Attached to the same entity that holds the SyncGroup buffer.
/// </summary>
public struct SyncGroupManager : IComponentData, ISerializable
{
    private ushort m_SchemaVersion;

    /// <summary>
    /// Counter for generating unique group IDs.
    /// </summary>
    public uint m_NextGroupId;

    // V448.0: Schema 2 payload (nach dem Laengen-Praefix) = 4 (m_NextGroupId uint) = 4 bytes
    private const ushort SCHEMA2_PAYLOAD_LENGTH = 4;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        m_SchemaVersion = 2; // V448.0: Schema-Bump — Laengen-Praefix (Feldlayout wie Schema 1)
        writer.Write(m_SchemaVersion);
        writer.Write(SCHEMA2_PAYLOAD_LENGTH); // V448.0: Laengen-Praefix (PTH-V426.110-Muster)
        writer.Write(m_NextGroupId);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        // V448.0: Schema 2+ traegt einen Laengen-Praefix; ein unbekanntes kuenftiges Schema wird byte-genau gedraint
        // und auf den Ctor-Default (NextGroupId 1) gesetzt. Schema 1 (Bestands-Saves) liest ohne Praefix wie bisher.
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != 2)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                this = new SyncGroupManager();
                return;
            }
        }
        reader.Read(out m_NextGroupId);
        // V447.0 (Audit K3/K5): 0 ist "keine Gruppe" (CustomTrafficLights.m_SyncGroupId == 0 = Standalone).
        // CreateGroup vergibt m_NextGroupId unveraendert — ein korruptes 0 erzeugte eine Gruppe mit Id 0, die
        // ApplySyncToIntersections nie als Mitgliedschaft erkennt (unsichtbare, wirkungslose Gruppe). Der Ctor
        // startet bei 1, MergeGroupsFromIntersections hebt nur an (maxGroupId + 1) — bei leerem Buffer bliebe
        // die 0 stehen. Self-Heal auf den ersten gueltigen Wert.
        if (m_NextGroupId == 0) m_NextGroupId = 1;
    }

    public SyncGroupManager()
    {
        m_SchemaVersion = 2; // V448.0
        m_NextGroupId = 1; // Start at 1, 0 means "no group"
    }
}
