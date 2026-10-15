using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V400.43: Buffer element for Depot Zone polygon points.
/// Max 20 points per zone.
/// </summary>
[InternalBufferCapacity(20)]
public struct DepotZonePoint : IBufferElementData, ISerializable
{
    private ushort m_SchemaVersion;
    public float3 m_Position;
    public byte m_Index;

    // V448.0: Schema 2 — Laengen-Praefix (PTH-V426.110-Muster), Feldlayout identisch zu Schema 1
    private const ushort CURRENT_SCHEMA = 2;

    // V448.0: Schema 2 payload (nach dem Laengen-Praefix) = 3 x 4 (Position x/y/z float) + 1 (Index byte) = 13 bytes
    private const ushort SCHEMA2_PAYLOAD_LENGTH = 13;

    public static DepotZonePoint Create(float3 position, int index)
    {
        return new DepotZonePoint
        {
            m_SchemaVersion = CURRENT_SCHEMA,
            m_Position = position,
            m_Index = (byte)index
        };
    }

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write(CURRENT_SCHEMA);
        writer.Write(SCHEMA2_PAYLOAD_LENGTH); // V448.0: Laengen-Praefix fuer kuenftige Drain-Safety
        writer.Write(m_Position.x);
        writer.Write(m_Position.y);
        writer.Write(m_Position.z);
        writer.Write(m_Index);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        // V448.0: Schema 2+ traegt einen Laengen-Praefix; ein unbekanntes kuenftiges Schema wird byte-genau gedraint
        // und der Punkt auf (0,0,0)/Index 0 gesetzt (Downgrade-Fall: das Polygon ist dann sichtbar verzerrt, aber der
        // Load gelingt statt mit ComponentSerializerException zu scheitern). Schema 1 liest ohne Praefix wie bisher.
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != CURRENT_SCHEMA)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                this = Create(float3.zero, 0);
                return;
            }
        }
        reader.Read(out float x);
        reader.Read(out float y);
        reader.Read(out float z);
        m_Position = new float3(x, y, z);
        reader.Read(out m_Index);
    }
}
