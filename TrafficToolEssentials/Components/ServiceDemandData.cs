using Colossal.Serialization.Entities;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V445.1 (O-4): Persistenz des Service-Bedarf-Stundenrings (ServiceDemandSystem). Liegt auf der TrafficRules-Manager-
/// Entity neben TrafficRulesConfig/TrafficDensityProfile (STW-Muster). Vorher lebte der 24-h-Ring nur im RAM: nach jedem
/// Load zeigte das Panel eine Spielstunde lang "—" und das Fenster brauchte 24 h, um wieder voll zu sein.
///
/// LAYOUT: 8 Lanes (7 Services + Polizei-Notfall, Index = ServiceDemandSystem.SVC_* / LANE_POLICE_EMERGENCY)
///   x 24 Stunden-Slots (Index = Spielstunde) x 5 Worte (uint):
///   [0] Fahrzeugstunden (float-Bits)  [1] Auftragsstunden (float-Bits)  [2] Stunden (float-Bits)  [3] Peak  [4] Starts.
///   Floats liegen bit-exakt als uint (math.asuint/asfloat) — kein Rundungsverlust ueber Save/Load.
///   Je Lane EINE FixedList512Bytes&lt;uint&gt;: 24 x 5 = 120 Worte, Kapazitaet 127 (per DLL-Reflection belegt 2026-10-08,
///   s. TrafficDensityProfile.m_Ring — derselbe Typ). Gueltigkeit je Stunde in m_ValidMask: alle Lanes werden im
///   System gemeinsam committed, deshalb EINE Maske fuer alle Lanes.
///   Stau-EMA je Service (7 floats als Bits) + Flag "EMA wurde schon einmal geschrieben" (V445.1b: die EMA startet
///   bewusst bei 0 und kriecht hoch — der Flag verhindert nur, dass ein geladener Wert beim naechsten Reset verloren geht).
///
/// SERIALISIERUNG — SCHEMA 1 MIT LAENGEN-PRAEFIX (PTH-Goldstandard V426.110 / TrafficDensityProfile Schema 4):
///   [ushort Schema][ushort Payload-Laenge][8 x (byte Laenge + uint[Laenge])][uint ValidMask][byte Laenge + uint[Laenge] EMA][byte Flags]
///   Payload bei vollen Listen: 8 x (1 + 4 x 120) + 4 + (1 + 4 x 7) + 1 = 3882 Bytes.
///   Unbekanntes Schema (hoeher ODER niedriger — es gab nie ein Schema 0): Payload per Praefix drainen, Default.
/// SCHREIBZEITPUNKT: je Stundenwechsel (ServiceDemandSystem.CommitHour) wie die STW-Sparklines. Die LAUFENDE Stunde ist
///   beim Save nicht im Ring und wird nach Load als Teilstunde neu begonnen (Fenster-Summen sind stundengewichtet —
///   eine Teilstunde verfaelscht nichts).
/// </summary>
public struct ServiceDemandData : IComponentData, ISerializable
{
    private ushort m_SchemaVersion;

    public const ushort CURRENT_SCHEMA = 1;
    public const int LANE_COUNT = 8;
    public const int RING_HOURS = 24;
    public const int SERVICE_COUNT = 7;
    public const int SLOT_STRIDE = 5;
    public const int LANE_WORDS = RING_HOURS * SLOT_STRIDE;   // 120 <= 127 (FixedList512Bytes<uint>)
    public const byte FLAG_EMA_INIT = 1;

    private const int OFF_VH = 0, OFF_DH = 1, OFF_HOURS = 2, OFF_PEAK = 3, OFF_STARTS = 4;
    private const uint HOUR_MASK_24 = 0x00FFFFFFu;

    // Ring je Lane (Layout s. Kopfkommentar). Acht benannte Felder statt Array: unmanaged IComponentData kann keine
    // Arrays halten; der Lane-Index wird in GetWord/SetWord per switch aufgeloest.
    public FixedList512Bytes<uint> m_Lane0;
    public FixedList512Bytes<uint> m_Lane1;
    public FixedList512Bytes<uint> m_Lane2;
    public FixedList512Bytes<uint> m_Lane3;
    public FixedList512Bytes<uint> m_Lane4;
    public FixedList512Bytes<uint> m_Lane5;
    public FixedList512Bytes<uint> m_Lane6;
    public FixedList512Bytes<uint> m_Lane7;

    /// <summary>Bit h = Stunden-Slot h ist in ALLEN Lanes gueltig (gemeinsamer Commit im System).</summary>
    public uint m_ValidMask;

    /// <summary>Stau-EMA je Service (SERVICE_COUNT Eintraege, float-Bits). FixedList64Bytes&lt;uint&gt; = Kapazitaet 15 &gt;= 7.</summary>
    public FixedList64Bytes<uint> m_StauEmaBits;

    /// <summary>Bit 0 (FLAG_EMA_INIT): m_StauEmaBits traegt einen initialisierten Stand.</summary>
    public byte m_Flags;

    // ===================================================================
    // Zugriff / Invarianten
    // ===================================================================

    public bool IsIntact =>
        m_Lane0.Length >= LANE_WORDS && m_Lane1.Length >= LANE_WORDS && m_Lane2.Length >= LANE_WORDS && m_Lane3.Length >= LANE_WORDS
        && m_Lane4.Length >= LANE_WORDS && m_Lane5.Length >= LANE_WORDS && m_Lane6.Length >= LANE_WORDS && m_Lane7.Length >= LANE_WORDS
        && m_StauEmaBits.Length >= SERVICE_COUNT;

    public bool IsHourValid(int hour) => ((m_ValidMask >> hour) & 1u) != 0u;

    public bool EmaInitialized
    {
        get => (m_Flags & FLAG_EMA_INIT) != 0;
        set { if (value) m_Flags |= FLAG_EMA_INIT; else m_Flags = (byte)(m_Flags & ~FLAG_EMA_INIT); }
    }

    /// <summary>Schreibt einen Stunden-Slot einer Lane (Peak/Starts werden auf &gt;= 0 geklemmt).</summary>
    public void WriteSlot(int lane, int hour, float vehicleHours, float dispatchedHours, float hours, int peak, int starts)
    {
        int b = hour * SLOT_STRIDE;
        SetWord(lane, b + OFF_VH, math.asuint(vehicleHours));
        SetWord(lane, b + OFF_DH, math.asuint(dispatchedHours));
        SetWord(lane, b + OFF_HOURS, math.asuint(hours));
        SetWord(lane, b + OFF_PEAK, (uint)math.max(0, peak));
        SetWord(lane, b + OFF_STARTS, (uint)math.max(0, starts));
    }

    public void ReadSlot(int lane, int hour, out float vehicleHours, out float dispatchedHours, out float hours, out int peak, out int starts)
    {
        int b = hour * SLOT_STRIDE;
        vehicleHours = math.asfloat(GetWord(lane, b + OFF_VH));
        dispatchedHours = math.asfloat(GetWord(lane, b + OFF_DH));
        hours = math.asfloat(GetWord(lane, b + OFF_HOURS));
        peak = (int)math.min(GetWord(lane, b + OFF_PEAK), (uint)int.MaxValue);
        starts = (int)math.min(GetWord(lane, b + OFF_STARTS), (uint)int.MaxValue);
    }

    public float GetStauEma(int service) => math.asfloat(m_StauEmaBits[service]);
    public void SetStauEma(int service, float value) => m_StauEmaBits[service] = math.asuint(value);

    private uint GetWord(int lane, int idx)
    {
        switch (lane)
        {
            case 0: return m_Lane0[idx];
            case 1: return m_Lane1[idx];
            case 2: return m_Lane2[idx];
            case 3: return m_Lane3[idx];
            case 4: return m_Lane4[idx];
            case 5: return m_Lane5[idx];
            case 6: return m_Lane6[idx];
            default: return m_Lane7[idx];
        }
    }

    private void SetWord(int lane, int idx, uint value)
    {
        switch (lane)
        {
            case 0: m_Lane0[idx] = value; break;
            case 1: m_Lane1[idx] = value; break;
            case 2: m_Lane2[idx] = value; break;
            case 3: m_Lane3[idx] = value; break;
            case 4: m_Lane4[idx] = value; break;
            case 5: m_Lane5[idx] = value; break;
            case 6: m_Lane6[idx] = value; break;
            default: m_Lane7[idx] = value; break;
        }
    }

    private FixedList512Bytes<uint> GetLane(int lane)
    {
        switch (lane)
        {
            case 0: return m_Lane0;
            case 1: return m_Lane1;
            case 2: return m_Lane2;
            case 3: return m_Lane3;
            case 4: return m_Lane4;
            case 5: return m_Lane5;
            case 6: return m_Lane6;
            default: return m_Lane7;
        }
    }

    private void SetLane(int lane, FixedList512Bytes<uint> list)
    {
        switch (lane)
        {
            case 0: m_Lane0 = list; break;
            case 1: m_Lane1 = list; break;
            case 2: m_Lane2 = list; break;
            case 3: m_Lane3 = list; break;
            case 4: m_Lane4 = list; break;
            case 5: m_Lane5 = list; break;
            case 6: m_Lane6 = list; break;
            default: m_Lane7 = list; break;
        }
    }

    // ===================================================================
    // Factory
    // ===================================================================

    public static ServiceDemandData CreateDefault()
    {
        var data = new ServiceDemandData
        {
            m_SchemaVersion = CURRENT_SCHEMA,
            m_ValidMask = 0u,
            m_Flags = 0,
        };
        for (int lane = 0; lane < LANE_COUNT; lane++)
            data.SetLane(lane, ZeroLane());
        data.m_StauEmaBits = ZeroEma();
        return data;
    }

    private static FixedList512Bytes<uint> ZeroLane()
    {
        var list = new FixedList512Bytes<uint>();
        for (int i = 0; i < LANE_WORDS; i++)
            list.Add(0u);
        return list;
    }

    private static FixedList64Bytes<uint> ZeroEma()
    {
        var list = new FixedList64Bytes<uint>();
        for (int i = 0; i < SERVICE_COUNT; i++)
            list.Add(0u);
        return list;
    }

    // ===================================================================
    // Serialisierung — Schema 1 (V445.1)
    // ===================================================================

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write(CURRENT_SCHEMA);
        writer.Write(ComputePayloadLength());

        for (int lane = 0; lane < LANE_COUNT; lane++)
        {
            FixedList512Bytes<uint> list = GetLane(lane);
            writer.Write((byte)list.Length);
            for (int i = 0; i < list.Length; i++)
                writer.Write(list[i]);
        }
        writer.Write(m_ValidMask);
        writer.Write((byte)m_StauEmaBits.Length);
        for (int i = 0; i < m_StauEmaBits.Length; i++)
            writer.Write(m_StauEmaBits[i]);
        writer.Write(m_Flags);
    }

    private ushort ComputePayloadLength()
    {
        int n = 0;
        for (int lane = 0; lane < LANE_COUNT; lane++)
            n += 1 + 4 * GetLane(lane).Length;
        n += 4;                                 // ValidMask
        n += 1 + 4 * m_StauEmaBits.Length;      // EMA
        n += 1;                                 // Flags
        return (ushort)n;
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        reader.Read(out ushort payloadLength);

        if (m_SchemaVersion != CURRENT_SCHEMA)
        {
            // Unbekanntes Schema (zukuenftig hoeher; 0 kann nur Korruption sein): Payload drainen, sauberer Default.
            for (int i = 0; i < payloadLength; i++)
                reader.Read(out byte _);
            this = CreateDefault();
            return;
        }

        for (int lane = 0; lane < LANE_COUNT; lane++)
            SetLane(lane, ReadLane(ref reader));
        reader.Read(out m_ValidMask);
        m_StauEmaBits = ReadEma(ref reader);
        reader.Read(out m_Flags);
        ApplySanity();
    }

    private static FixedList512Bytes<uint> ReadLane<TReader>(ref TReader reader) where TReader : IReader
    {
        var list = new FixedList512Bytes<uint>();
        reader.Read(out byte len);
        for (int i = 0; i < len; i++)
        {
            reader.Read(out uint v);
            if (i < LANE_WORDS) list.Add(v);
        }
        while (list.Length < LANE_WORDS) list.Add(0u);
        return list;
    }

    private static FixedList64Bytes<uint> ReadEma<TReader>(ref TReader reader) where TReader : IReader
    {
        var list = new FixedList64Bytes<uint>();
        reader.Read(out byte len);
        for (int i = 0; i < len; i++)
        {
            reader.Read(out uint v);
            if (i < SERVICE_COUNT) list.Add(v);
        }
        while (list.Length < SERVICE_COUNT) list.Add(0u);
        return list;
    }

    /// <summary>
    /// Defense-in-depth gegen korrupte Saves (PTH V426.111-Muster): NaN/Inf/negative Zeit-Werte in einem Slot
    /// invalidieren die STUNDE (alle Lanes — die Maske ist gemeinsam) und nullen den Slot; NaN/Inf in der EMA -> 0.
    /// </summary>
    private void ApplySanity()
    {
        m_ValidMask &= HOUR_MASK_24;
        m_Flags = (byte)(m_Flags & FLAG_EMA_INIT);

        for (int hour = 0; hour < RING_HOURS; hour++)
        {
            if (!IsHourValid(hour)) continue;
            bool ok = true;
            for (int lane = 0; lane < LANE_COUNT && ok; lane++)
            {
                ReadSlot(lane, hour, out float vh, out float dh, out float h, out _, out _);
                ok = IsSaneTime(vh) && IsSaneTime(dh) && IsSaneTime(h);
            }
            if (ok) continue;
            m_ValidMask &= ~(1u << hour);
            for (int lane = 0; lane < LANE_COUNT; lane++)
                WriteSlot(lane, hour, 0f, 0f, 0f, 0, 0);
        }

        for (int i = 0; i < SERVICE_COUNT && i < m_StauEmaBits.Length; i++)
        {
            float ema = GetStauEma(i);
            if (!math.isfinite(ema) || ema < 0f) SetStauEma(i, 0f);
        }
    }

    private static bool IsSaneTime(float v) => math.isfinite(v) && v >= 0f;
}
