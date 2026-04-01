using Colossal.Serialization.Entities;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V418.91: Marker-Buffer um die VehicleStatsHistory-Entity zu stabilisieren.
///
/// HINTERGRUND: Eine Entity die mit CreateEntity() erstellt wird und NUR
/// einen ISerializable Component hat (ohne Buffer), erzeugt einen instabilen
/// Archetyp der den Serializer crashen kann (NullReferenceException in
/// EntityManager.HighestEntityIndex).
///
/// Dieser leere Buffer "füllt" die Entity-Struktur und macht sie stabil.
/// Das Pattern entspricht SyncGroupManager + SyncGroup Buffer.
/// </summary>
[InternalBufferCapacity(1)]
public struct VehicleStatsHistoryMarker : IBufferElementData, ISerializable
{
    private const ushort CURRENT_SCHEMA = 1;

    /// <summary>
    /// Marker-Byte. Wird nicht aktiv verwendet, nur für Struktur-Stabilität.
    /// </summary>
    public byte Marker;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write(CURRENT_SCHEMA);
        writer.Write(Marker);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out ushort _);  // Schema lesen und ignorieren
        reader.Read(out Marker);
    }
}
