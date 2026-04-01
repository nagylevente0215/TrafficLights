#if TCZ_ENABLED
using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V371: Buffer element for Traffic Control Zone polygon points.
/// Each zone entity has a DynamicBuffer of these elements.
/// Maximum 20 points per zone.
/// </summary>
[InternalBufferCapacity(20)]
public struct TrafficControlZonePoint : IBufferElementData, ISerializable
{
    private ushort m_SchemaVersion;

    /// <summary>World position of this polygon vertex.</summary>
    public float3 m_Position;

    /// <summary>Index of this point in the polygon (0-based).</summary>
    public byte m_Index;

    // =========================================================================
    // FACTORY METHODS
    // =========================================================================

    /// <summary>Creates a new polygon point at the given position.</summary>
    public static TrafficControlZonePoint Create(float3 position, int index)
    {
        return new TrafficControlZonePoint
        {
            m_SchemaVersion = 1,
            m_Position = position,
            m_Index = (byte)index
        };
    }

    // =========================================================================
    // SERIALIZATION
    // =========================================================================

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
#endif // TCZ_ENABLED
