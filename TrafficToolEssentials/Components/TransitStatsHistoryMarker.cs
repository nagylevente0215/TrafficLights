using Colossal.Serialization.Entities;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V418.95: Marker-Buffer um die TransitStatsHistory-Entity zu stabilisieren.
/// Pattern: Identisch zu VehicleStatsHistoryMarker.
///
/// HINTERGRUND: Eine Entity die mit CreateEntity() erstellt wird und NUR
/// einen ISerializable Component hat (ohne Buffer), erzeugt einen instabilen
/// Archetyp der den Serializer crashen kann.
/// </summary>
[InternalBufferCapacity(1)]
public struct TransitStatsHistoryMarker : IBufferElementData, ISerializable
{
    private const ushort CURRENT_SCHEMA = 1;

    public byte Marker;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write(CURRENT_SCHEMA);
        writer.Write(Marker);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out ushort _);
        reader.Read(out Marker);
    }
}
