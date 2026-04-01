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

    public static DepotZonePoint Create(float3 position, int index)
    {
        return new DepotZonePoint
        {
            m_SchemaVersion = 1,
            m_Position = position,
            m_Index = (byte)index
        };
    }

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write((ushort)1);
        writer.Write(m_Position.x);
        writer.Write(m_Position.y);
        writer.Write(m_Position.z);
        writer.Write(m_Index);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        reader.Read(out float x);
        reader.Read(out float y);
        reader.Read(out float z);
        m_Position = new float3(x, y, z);
        reader.Read(out m_Index);
    }
}
