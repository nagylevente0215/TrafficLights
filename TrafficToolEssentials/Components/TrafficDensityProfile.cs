using Colossal.Serialization.Entities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V444.16/V444.20: 24h-Verkehrsdichte-Profil pro Savegame — 5-TAGE-RING-BUFFER mit Median-Analyse.
/// Liegt auf der TrafficRules-Manager-Entity (ServiceTimeWindowSystem-Pattern).
///
/// V444.20 F-7: uint statt ushort fuer Density/Ring/WIP/Threshold — keine Saettigung bei 65.535 PKW mehr.
/// FixedList-Kapazitaeten per DLL-Reflection belegt (2026-10-08): FixedList128Bytes&lt;uint&gt; = 31,
/// FixedList512Bytes&lt;uint&gt; = 127, FixedList32Bytes&lt;uint&gt; = 7. FixedList64Bytes&lt;uint&gt; haette nur 15!
///
/// SERIALISIERUNG — SCHEMA 4 MIT LAENGEN-PRAEFIX (PTH V426.110):
///   Payload 908 B bei 24/120/5/24. Schema 3 (ushort): ReadSchema3AndWiden + Deckel-Scan.
///   Schema >= 5: Praefix drainen. Schema 1/2: Migration (Ring leer). Schema 0: V2-Drain.
///
/// V444.16/V444.17 MIGRATION V2->V3/V4 (Zessons-Entscheid): Altdaten KOMPLETT VERWORFEN.
/// Ring bleibt leer → Load-Tick macht TCC-Bootstrap.
/// </summary>
public struct TrafficDensityProfile : IComponentData, ISerializable
{
    private ushort m_SchemaVersion;

    /// <summary>24 Median-Werte (uint). V444.20: FixedList128Bytes (Kapazitaet 31 >= 24).</summary>
    public FixedList128Bytes<uint> m_Density;

    public byte m_CompletedDays;
    public byte m_FilledDays;
    public byte m_RingHead;
    public uint m_RushMask;

    /// <summary>V444.20: uint (vorher ushort). Nur Diagnose/Log.</summary>
    public uint m_Threshold;

    public byte m_BufferMinutes;

    public FixedList64Bytes<ushort> m_SparkGarbage;
    public FixedList64Bytes<ushort> m_SparkPost;
    public FixedList64Bytes<ushort> m_SparkMaintenance;
    public FixedList64Bytes<ushort> m_SparkPolicePatrol;

    /// <summary>V444.20: uint (FixedList512Bytes, Kapazitaet 127 >= 120).</summary>
    public FixedList512Bytes<uint> m_Ring;

    public FixedList32Bytes<uint> m_DayHourMask;

    /// <summary>V444.20: uint (FixedList128Bytes, Kapazitaet 31 >= 24).</summary>
    public FixedList128Bytes<uint> m_WipDensity;

    public uint m_WipHourMask;

    // ===================================================================
    // Konstanten
    // ===================================================================

    public const int DENSITY_SIZE = 24;
    public const int RING_DAYS = 5;
    public const int RING_SIZE = RING_DAYS * DENSITY_SIZE;
    public const int MIN_DAYS_FOR_ANALYSIS = 3;
    public const int MIN_HOURS_PER_DAY = 12;
    public const byte MAX_BUFFER_MINUTES = 60;
    public const ushort CURRENT_SCHEMA = 4;
    private const uint HOUR_MASK_24 = 0x00FFFFFFu;
    private const ushort SCHEMA3_CLAMP = ushort.MaxValue;

    // ===================================================================
    // Zugriff / Invarianten
    // ===================================================================

    public bool IsIntact =>
        m_Density.Length >= DENSITY_SIZE
        && m_Ring.Length >= RING_SIZE
        && m_DayHourMask.Length >= RING_DAYS
        && m_WipDensity.Length >= DENSITY_SIZE;

    public void PushDayToRing(FixedList128Bytes<uint> day, uint hourMask)
    {
        int head = m_RingHead;
        int baseIdx = head * DENSITY_SIZE;
        for (int h = 0; h < DENSITY_SIZE; h++)
            m_Ring[baseIdx + h] = (h < day.Length) ? day[h] : 0u;
        m_DayHourMask[head] = hourMask & HOUR_MASK_24;
        m_RingHead = (byte)((head + 1) % RING_DAYS);
        if (m_FilledDays < RING_DAYS)
            m_FilledDays++;
    }

    public void ClearWip()
    {
        for (int h = 0; h < DENSITY_SIZE; h++)
            m_WipDensity[h] = 0u;
        m_WipHourMask = 0u;
    }

    public uint RebuildMedianProfile()
    {
        var values = new FixedList32Bytes<uint>();
        uint validMask = 0u;
        long fillSum = 0;
        int fillCount = 0;
        int days = math.min((int)m_FilledDays, RING_DAYS);

        for (int h = 0; h < DENSITY_SIZE; h++)
        {
            values.Clear();
            for (int d = 0; d < days; d++)
            {
                if (((m_DayHourMask[d] >> h) & 1u) == 0u)
                    continue;
                values.Add(m_Ring[d * DENSITY_SIZE + h]);
            }

            int k = values.Length;
            if (k == 0)
            {
                m_Density[h] = 0u;
                continue;
            }

            for (int i = 1; i < k; i++)
            {
                uint key = values[i];
                int j = i - 1;
                while (j >= 0 && values[j] > key)
                {
                    values[j + 1] = values[j];
                    j--;
                }
                values[j + 1] = key;
            }

            int mid = k >> 1;
            uint median = ((k & 1) == 1)
                ? values[mid]
                : (uint)(((long)values[mid - 1] + values[mid]) / 2);

            m_Density[h] = median;
            validMask |= 1u << h;
            fillSum += median;
            fillCount++;
        }

        if (fillCount > 0 && fillCount < DENSITY_SIZE)
        {
            uint fill = (uint)(fillSum / fillCount);
            for (int h = 0; h < DENSITY_SIZE; h++)
            {
                if (((validMask >> h) & 1u) == 0u)
                    m_Density[h] = fill;
            }
        }

        return validMask;
    }

    // ===================================================================
    // Factory
    // ===================================================================

    public static TrafficDensityProfile CreateDefault()
    {
        var profile = new TrafficDensityProfile
        {
            m_SchemaVersion = CURRENT_SCHEMA,
            m_CompletedDays = 0,
            m_FilledDays = 0,
            m_RingHead = 0,
            m_RushMask = 0u,
            m_Threshold = 0u,
            m_BufferMinutes = 30,
            m_WipHourMask = 0u,
        };
        profile.m_Density = ZeroList128U();
        profile.m_SparkGarbage = ZeroList64();
        profile.m_SparkPost = ZeroList64();
        profile.m_SparkMaintenance = ZeroList64();
        profile.m_SparkPolicePatrol = ZeroList64();
        profile.m_Ring = ZeroRing();
        profile.m_DayHourMask = ZeroMasks();
        profile.m_WipDensity = ZeroList128U();
        return profile;
    }

    private static FixedList64Bytes<ushort> ZeroList64()
    {
        var list = new FixedList64Bytes<ushort>();
        for (int i = 0; i < DENSITY_SIZE; i++)
            list.Add(0);
        return list;
    }

    private static FixedList128Bytes<uint> ZeroList128U()
    {
        var list = new FixedList128Bytes<uint>();
        for (int i = 0; i < DENSITY_SIZE; i++)
            list.Add(0u);
        return list;
    }

    private static FixedList512Bytes<uint> ZeroRing()
    {
        var list = new FixedList512Bytes<uint>();
        for (int i = 0; i < RING_SIZE; i++)
            list.Add(0u);
        return list;
    }

    private static FixedList32Bytes<uint> ZeroMasks()
    {
        var list = new FixedList32Bytes<uint>();
        for (int i = 0; i < RING_DAYS; i++)
            list.Add(0u);
        return list;
    }

    private void ResetRingState()
    {
        m_Ring = ZeroRing();
        m_DayHourMask = ZeroMasks();
        m_WipDensity = ZeroList128U();
        m_WipHourMask = 0u;
        m_FilledDays = 0;
        m_RingHead = 0;
        m_RushMask = 0u;
        m_Threshold = 0u;
        m_Density = ZeroList128U();
    }

    // ===================================================================
    // Serialisierung — Schema 4 (V444.20)
    // ===================================================================

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write(CURRENT_SCHEMA);
        writer.Write(ComputePayloadLength());

        WriteList128U(ref writer, m_Density);
        writer.Write(m_CompletedDays);
        writer.Write(m_FilledDays);
        writer.Write(m_RingHead);
        writer.Write(m_RushMask);
        writer.Write(m_Threshold);
        writer.Write(m_BufferMinutes);
        WriteList64(ref writer, m_SparkGarbage);
        WriteList64(ref writer, m_SparkPost);
        WriteList64(ref writer, m_SparkMaintenance);
        WriteList64(ref writer, m_SparkPolicePatrol);

        writer.Write((byte)m_Ring.Length);
        for (int i = 0; i < m_Ring.Length; i++)
            writer.Write(m_Ring[i]);
        writer.Write((byte)m_DayHourMask.Length);
        for (int i = 0; i < m_DayHourMask.Length; i++)
            writer.Write(m_DayHourMask[i]);
        WriteList128U(ref writer, m_WipDensity);
        writer.Write(m_WipHourMask);
    }

    private ushort ComputePayloadLength()
    {
        int n = 0;
        n += 1 + 4 * m_Density.Length;
        n += 1 + 1 + 1;
        n += 4 + 4 + 1;
        n += 1 + 2 * m_SparkGarbage.Length;
        n += 1 + 2 * m_SparkPost.Length;
        n += 1 + 2 * m_SparkMaintenance.Length;
        n += 1 + 2 * m_SparkPolicePatrol.Length;
        n += 1 + 4 * m_Ring.Length;
        n += 1 + 4 * m_DayHourMask.Length;
        n += 1 + 4 * m_WipDensity.Length;
        n += 4;
        return (ushort)n;
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);

        if (m_SchemaVersion >= 3)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion > CURRENT_SCHEMA)
            {
                for (int i = 0; i < payloadLength; i++)
                    reader.Read(out byte _);
                this = CreateDefault();
                return;
            }
            if (m_SchemaVersion == 3)
                ReadSchema3AndWiden(ref reader);
            else
                ReadSchema4(ref reader);
            m_SchemaVersion = CURRENT_SCHEMA;
            ApplySanity();
            return;
        }

        if (m_SchemaVersion == 1 || m_SchemaVersion == 2)
        {
            ReadSchema2AndMigrate(ref reader, m_SchemaVersion);
            ApplySanity();
            return;
        }

        DrainList16(ref reader);
        reader.Read(out byte _);
        reader.Read(out byte _);
        reader.Read(out uint _);
        reader.Read(out ushort _);
        reader.Read(out byte _);
        DrainList16(ref reader);
        DrainList16(ref reader);
        DrainList16(ref reader);
        DrainList16(ref reader);
        this = CreateDefault();
    }

    private void ReadSchema4<TReader>(ref TReader reader) where TReader : IReader
    {
        m_Density = ReadList128U(ref reader);
        reader.Read(out m_CompletedDays);
        reader.Read(out m_FilledDays);
        reader.Read(out m_RingHead);
        reader.Read(out m_RushMask);
        reader.Read(out m_Threshold);
        reader.Read(out m_BufferMinutes);
        m_SparkGarbage = ReadList64(ref reader);
        m_SparkPost = ReadList64(ref reader);
        m_SparkMaintenance = ReadList64(ref reader);
        m_SparkPolicePatrol = ReadList64(ref reader);

        m_Ring = new FixedList512Bytes<uint>();
        reader.Read(out byte ringLen);
        for (int i = 0; i < ringLen; i++)
        {
            reader.Read(out uint v);
            if (i < RING_SIZE) m_Ring.Add(v);
        }
        while (m_Ring.Length < RING_SIZE) m_Ring.Add(0u);

        m_DayHourMask = ReadMasks(ref reader);
        m_WipDensity = ReadList128U(ref reader);
        reader.Read(out m_WipHourMask);
    }

    /// <summary>V444.20: V3-Layout (ushort) verlustfrei nach uint weiten + Deckel-Scan.</summary>
    private void ReadSchema3AndWiden<TReader>(ref TReader reader) where TReader : IReader
    {
        m_Density = Widen(ReadList64(ref reader));
        reader.Read(out m_CompletedDays);
        reader.Read(out m_FilledDays);
        reader.Read(out m_RingHead);
        reader.Read(out m_RushMask);
        reader.Read(out ushort threshold16);
        m_Threshold = threshold16;
        reader.Read(out m_BufferMinutes);
        m_SparkGarbage = ReadList64(ref reader);
        m_SparkPost = ReadList64(ref reader);
        m_SparkMaintenance = ReadList64(ref reader);
        m_SparkPolicePatrol = ReadList64(ref reader);

        bool clamped = false;

        m_Ring = new FixedList512Bytes<uint>();
        reader.Read(out byte ringLen);
        for (int i = 0; i < ringLen; i++)
        {
            reader.Read(out ushort v);
            if (i < RING_SIZE)
            {
                m_Ring.Add((uint)v);
                if (v == SCHEMA3_CLAMP) clamped = true;
            }
        }
        while (m_Ring.Length < RING_SIZE) m_Ring.Add(0u);

        m_DayHourMask = ReadMasks(ref reader);

        FixedList64Bytes<ushort> wip16 = ReadList64(ref reader);
        for (int h = 0; h < wip16.Length; h++)
        {
            if (wip16[h] == SCHEMA3_CLAMP) clamped = true;
        }
        m_WipDensity = Widen(wip16);
        reader.Read(out m_WipHourMask);

        if (clamped) ResetRingState();
    }

    private void ReadSchema2AndMigrate<TReader>(ref TReader reader, ushort schema) where TReader : IReader
    {
        FixedList64Bytes<ushort> emaDensity = ReadList64(ref reader);
        reader.Read(out byte completedCycles);
        reader.Read(out byte _);
        reader.Read(out uint _);
        reader.Read(out ushort _);
        reader.Read(out m_BufferMinutes);

        if (schema >= 2)
        {
            m_SparkGarbage = ReadList64(ref reader);
            m_SparkPost = ReadList64(ref reader);
            m_SparkMaintenance = ReadList64(ref reader);
            m_SparkPolicePatrol = ReadList64(ref reader);
        }
        else
        {
            m_SparkGarbage = ZeroList64();
            m_SparkPost = ZeroList64();
            m_SparkMaintenance = ZeroList64();
            m_SparkPolicePatrol = ZeroList64();
        }

        ResetRingState();
        m_CompletedDays = completedCycles;
        m_SchemaVersion = CURRENT_SCHEMA;
    }

    private void ApplySanity()
    {
        if (m_FilledDays > RING_DAYS) m_FilledDays = (byte)RING_DAYS;
        if (m_RingHead >= RING_DAYS) m_RingHead = 0;
        if (m_FilledDays < RING_DAYS && m_RingHead != m_FilledDays) m_RingHead = m_FilledDays;
        m_RushMask &= HOUR_MASK_24;
        m_WipHourMask &= HOUR_MASK_24;
        for (int d = 0; d < m_DayHourMask.Length; d++)
            m_DayHourMask[d] &= HOUR_MASK_24;
        if (m_BufferMinutes > MAX_BUFFER_MINUTES) m_BufferMinutes = MAX_BUFFER_MINUTES;
    }

    // ===================================================================
    // Listen-Helfer
    // ===================================================================

    private static void WriteList64<TWriter>(ref TWriter writer, FixedList64Bytes<ushort> list) where TWriter : IWriter
    {
        writer.Write((byte)list.Length);
        for (int i = 0; i < list.Length; i++) writer.Write(list[i]);
    }

    private static FixedList64Bytes<ushort> ReadList64<TReader>(ref TReader reader) where TReader : IReader
    {
        var list = new FixedList64Bytes<ushort>();
        reader.Read(out byte len);
        for (int i = 0; i < len; i++)
        {
            reader.Read(out ushort val);
            if (i < DENSITY_SIZE) list.Add(val);
        }
        while (list.Length < DENSITY_SIZE) list.Add(0);
        return list;
    }

    private static void WriteList128U<TWriter>(ref TWriter writer, FixedList128Bytes<uint> list) where TWriter : IWriter
    {
        writer.Write((byte)list.Length);
        for (int i = 0; i < list.Length; i++) writer.Write(list[i]);
    }

    private static FixedList128Bytes<uint> ReadList128U<TReader>(ref TReader reader) where TReader : IReader
    {
        var list = new FixedList128Bytes<uint>();
        reader.Read(out byte len);
        for (int i = 0; i < len; i++)
        {
            reader.Read(out uint val);
            if (i < DENSITY_SIZE) list.Add(val);
        }
        while (list.Length < DENSITY_SIZE) list.Add(0u);
        return list;
    }

    private static FixedList128Bytes<uint> Widen(FixedList64Bytes<ushort> src)
    {
        var dst = new FixedList128Bytes<uint>();
        for (int i = 0; i < src.Length && i < DENSITY_SIZE; i++)
            dst.Add((uint)src[i]);
        while (dst.Length < DENSITY_SIZE) dst.Add(0u);
        return dst;
    }

    private static FixedList32Bytes<uint> ReadMasks<TReader>(ref TReader reader) where TReader : IReader
    {
        var list = new FixedList32Bytes<uint>();
        reader.Read(out byte maskLen);
        for (int i = 0; i < maskLen; i++)
        {
            reader.Read(out uint m);
            if (i < RING_DAYS) list.Add(m);
        }
        while (list.Length < RING_DAYS) list.Add(0u);
        return list;
    }

    private static void DrainList16<TReader>(ref TReader reader) where TReader : IReader
    {
        reader.Read(out byte listLen);
        for (int i = 0; i < listLen; i++) reader.Read(out ushort _);
    }
}
