using Colossal.Serialization.Entities;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V444.2: Traffic Rules — per-Savegame ECS-Persistierung der Service Time Window Einstellungen.
/// Liegt auf einer Manager-Entity zusammen mit TrafficRulesMarker (Archetyp-Stabilitaet).
///
/// 4 Service-Typen x 3 Felder (Mode/FromHour/ToHour) = 12 Bytes.
/// Mode: 0=Off, 1=Adaptive, 2=Manual (korrespondiert zu TrafficToolEssentialsSettings.ServiceTimeWindowMode).
///
/// VORBILD: SyncGroupManager + SyncGroup (SyncGroup.cs) — Manager-Entity-Pattern mit ISerializable.
/// STABILITAETS-BUFFER: TrafficRulesMarker (s.u.) — Entity mit NUR IComponentData (ohne Buffer)
/// crasht den Serializer (VehicleStatsHistoryMarker-Dokumentation, V418.91).
/// </summary>
public struct TrafficRulesConfig : IComponentData, ISerializable
{
    private ushort m_SchemaVersion;

    // Garbage (Muellabfuhr)
    public byte m_GarbageMode;      // 0=Off, 1=Adaptive, 2=Manual
    public byte m_GarbageFromHour;  // 0-23
    public byte m_GarbageToHour;    // 0-23

    // Post (Briefzustellung)
    public byte m_PostMode;
    public byte m_PostFromHour;
    public byte m_PostToHour;

    // Maintenance (Strassenwartung)
    public byte m_MaintenanceMode;
    public byte m_MaintenanceFromHour;
    public byte m_MaintenanceToHour;

    // Police Patrol (Polizeistreife)
    public byte m_PolicePatrolMode;
    public byte m_PolicePatrolFromHour;
    public byte m_PolicePatrolToHour;

    /// <summary>
    /// V444.12: Factory mit TTE-Defaults. Sperrzeit-Semantik: fromHour/toHour = GESPERRTES Fenster.
    /// Default 6-10 (Morgen-Rush). Bestehende Saves laden ihre gespeicherten Werte (Deserialize).
    /// </summary>
    public static TrafficRulesConfig CreateDefault()
    {
        return new TrafficRulesConfig
        {
            m_SchemaVersion = 1,
            m_GarbageMode = 0,       // Off
            m_GarbageFromHour = 6,   // V444.12: Sperrzeit 6-10 (Morgen-Rush)
            m_GarbageToHour = 10,
            m_PostMode = 0,
            m_PostFromHour = 6,
            m_PostToHour = 10,
            m_MaintenanceMode = 0,
            m_MaintenanceFromHour = 6,
            m_MaintenanceToHour = 10,
            m_PolicePatrolMode = 0,
            m_PolicePatrolFromHour = 6,
            m_PolicePatrolToHour = 10,
        };
    }

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write((ushort)1); // V444.2: Schema V1
        writer.Write(m_GarbageMode);
        writer.Write(m_GarbageFromHour);
        writer.Write(m_GarbageToHour);
        writer.Write(m_PostMode);
        writer.Write(m_PostFromHour);
        writer.Write(m_PostToHour);
        writer.Write(m_MaintenanceMode);
        writer.Write(m_MaintenanceFromHour);
        writer.Write(m_MaintenanceToHour);
        writer.Write(m_PolicePatrolMode);
        writer.Write(m_PolicePatrolFromHour);
        writer.Write(m_PolicePatrolToHour);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);

        // V444.6: Schema-Guard + Drain-Pfad (TrafficDensityProfile-Muster).
        // Verhindert Stream-De-Synchronisation bei kuenftigen Schema-Bumps.
        // ACHTUNG: Dieser Drain deckt NUR Schema-1-Layout. Bei kuenftigem Schema V2
        // mit MEHR Bytes: Laengen-Praefix-Muster einfuehren (PersistentTrafficHistory V426.110),
        // sonst liest ein Downgrade-Load zu wenig → Stream-Desync.
        if (m_SchemaVersion != 1)
        {
            // Drain Schema-1-Layout: 12 bytes (4x Mode/From/To)
            for (int i = 0; i < 12; i++) reader.Read(out byte _);
            this = CreateDefault();
            return;
        }

        reader.Read(out m_GarbageMode);
        reader.Read(out m_GarbageFromHour);
        reader.Read(out m_GarbageToHour);
        reader.Read(out m_PostMode);
        reader.Read(out m_PostFromHour);
        reader.Read(out m_PostToHour);
        reader.Read(out m_MaintenanceMode);
        reader.Read(out m_MaintenanceFromHour);
        reader.Read(out m_MaintenanceToHour);
        reader.Read(out m_PolicePatrolMode);
        reader.Read(out m_PolicePatrolFromHour);
        reader.Read(out m_PolicePatrolToHour);

        // V444.2: Sanity-Clamps (Castle-Prinzip: korrupte Saves abfangen)
        m_GarbageMode = ClampMode(m_GarbageMode);
        m_GarbageFromHour = ClampHour(m_GarbageFromHour);
        m_GarbageToHour = ClampHour(m_GarbageToHour);
        m_PostMode = ClampMode(m_PostMode);
        m_PostFromHour = ClampHour(m_PostFromHour);
        m_PostToHour = ClampHour(m_PostToHour);
        m_MaintenanceMode = ClampMode(m_MaintenanceMode);
        m_MaintenanceFromHour = ClampHour(m_MaintenanceFromHour);
        m_MaintenanceToHour = ClampHour(m_MaintenanceToHour);
        m_PolicePatrolMode = ClampMode(m_PolicePatrolMode);
        m_PolicePatrolFromHour = ClampHour(m_PolicePatrolFromHour);
        m_PolicePatrolToHour = ClampHour(m_PolicePatrolToHour);
    }

    private static byte ClampMode(byte v) => v > 2 ? (byte)0 : v;
    private static byte ClampHour(byte v) => v > 23 ? (byte)0 : v;
}

/// <summary>
/// V444.2: Stabilitaets-Buffer fuer die TrafficRules-Manager-Entity.
/// Eine Entity mit NUR IComponentData (ohne Buffer) erzeugt einen instabilen
/// Archetyp, der den Serializer crashen kann (V418.91, VehicleStatsHistoryMarker).
/// Dieser leere Buffer "fuellt" die Entity-Struktur und macht sie stabil.
/// Das Pattern entspricht VehicleStatsHistoryMarker + PersistentTrafficHistory.
/// </summary>
[InternalBufferCapacity(1)]
public struct TrafficRulesMarker : IBufferElementData, ISerializable
{
    private const ushort CURRENT_SCHEMA = 1;

    /// <summary>
    /// Marker-Byte. Wird nicht aktiv verwendet, nur fuer Struktur-Stabilitaet.
    /// </summary>
    public byte Marker;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        writer.Write(CURRENT_SCHEMA);
        writer.Write(Marker);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out ushort _); // schema version
        reader.Read(out Marker);
    }
}
