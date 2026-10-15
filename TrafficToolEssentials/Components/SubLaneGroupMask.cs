using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using Unity.Entities;
using Unity.Mathematics;
using static C2VM.TrafficToolEssentials.Systems.UI.UITypes;

namespace C2VM.TrafficToolEssentials.Components;

public struct SubLaneGroupMask : IBufferElementData, ISerializable, IJsonWritable
{
    public enum Options : uint
    {
        // V459.2.4 (LSD-3/4): GEPARKT — Semantik und Begruendung siehe EdgeGroupMask.Options.Parked (gleiches Bit 8, gleiches
        // Verhalten: m_SubLane = Entity.Null + Flag, Bits bleiben erhalten, TryGet/Copy/Paste ignorieren den Eintrag,
        // ValidateBuffer vergibt ihn bei passender Geometrie wieder; KEIN Schema-Bump).
        Parked = 1 << 8
    }

    private ushort m_SchemaVersion;

    public Entity m_SubLane;

    public WorldPosition m_Position;

    public Options m_Options;

    public GroupMask.Turn m_Car;

    public GroupMask.Turn m_Track;

    public GroupMask.Signal m_Pedestrian;

    // V448.0: Schema 2 payload (nach dem Laengen-Praefix), Feldlayout identisch zu Schema 1:
    // 4 (m_SubLane — BinaryWriter.Write(Entity) schreibt NUR entity.Index als int; Decomp-Beleg)
    // + 12 (Position float3) + 4 (Options uint) + 2 x 26 (Car/Track = GroupMask.Turn) + 6 (Pedestrian = GroupMask.Signal)
    // = 78 bytes (Turn/Signal-Groessen s. EdgeGroupMask). Der Praefix deckt die verschachtelten GroupMask-Bloecke mit ab.
    private const ushort SCHEMA2_PAYLOAD_LENGTH = 78;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        // V442.95: Version HART setzen (Muster CTL/CPD/SyncGroup; Begründung s. EdgeGroupMask —
        // hier ohne Read-Gates heute stumpf, aber jedes künftige Gate machte ein zero-init
        // Element sonst zur Load-Bombe). V448.0: das Praefix-Gate (>= 2) ist genau so ein Gate.
        m_SchemaVersion = 2; // V448.0: Schema-Bump — Laengen-Praefix
        writer.Write(m_SchemaVersion);
        writer.Write(SCHEMA2_PAYLOAD_LENGTH); // V448.0: Laengen-Praefix (PTH-V426.110-Muster), je Buffer-Element
        writer.Write(m_SubLane);
        writer.Write((float3)m_Position);
        writer.Write((uint)m_Options);
        writer.Write(m_Car);
        writer.Write(m_Track);
        writer.Write(m_Pedestrian);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        // V448.0: Schema 2+ traegt einen Laengen-Praefix. Unbekanntes kuenftiges Schema: byte-genau drainen und das
        // Element auf Ctor-Defaults mit NaN-Position setzen — CustomPhaseUtils.ValidateBuffer findet dann weder per
        // Entity (Null) noch per Position eine SubLane (nicht-endliche Positionen sind von der Zuordnung ausgeschlossen)
        // und VERWIRFT das Element (V459.2.4, Begruendung s. EdgeGroupMask). Schema 1 hat KEINEN Praefix und liest unten wie bisher.
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != 2)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                this = new SubLaneGroupMask();
                m_Position = new float3(float.NaN);
                return;
            }
        }
        reader.Read(out Entity _);    // V420.90: Entity wegwerfen - wird via Position wiederhergestellt
        m_SubLane = Entity.Null;      // V420.90: Entity-Referenzen sind nicht stabil über Reloads
        reader.Read(out float3 subLanePosition);
        reader.Read(out uint options);
        reader.Read(out m_Car);
        reader.Read(out m_Track);
        reader.Read(out m_Pedestrian);
        m_Position = subLanePosition;
        m_Options = (Options)options;
        m_SchemaVersion = 2; // V426.108 (SGM-2): Always re-serialize with current schema — V448.0: 2
    }

    public void Write(IJsonWriter writer)
    {
        writer.TypeBegin(typeof(SubLaneGroupMask).FullName);
        writer.PropertyName("m_SubLane");
        writer.Write(m_SubLane);
        writer.PropertyName("m_Position");
        writer.Write<WorldPosition>(m_Position);
        writer.PropertyName("m_Options");
        writer.Write((uint)m_Options);
        writer.PropertyName("m_Car");
        writer.Write(m_Car);
        writer.PropertyName("m_Track");
        writer.Write(m_Track);
        writer.PropertyName("m_Pedestrian");
        writer.Write(m_Pedestrian);
        writer.TypeEnd();
    }

    public SubLaneGroupMask()
    {
        m_SchemaVersion = 2; // V448.0
        m_SubLane = Entity.Null;
        m_Position = 0.0f;
        m_Options = 0;
        m_Car = new GroupMask.Turn();
        m_Track = new GroupMask.Turn();
        m_Pedestrian = new GroupMask.Signal();
    }

    public SubLaneGroupMask(Entity subLane, float3 position)
    {
        m_SchemaVersion = 2; // V448.0
        m_SubLane = subLane;
        m_Position = position;
        m_Options = 0;
        m_Car = new GroupMask.Turn();
        m_Track = new GroupMask.Turn();
        m_Pedestrian = new GroupMask.Signal();
    }

    public SubLaneGroupMask(Entity subLane, float3 position, SubLaneGroupMask newValue)
    {
        m_SchemaVersion = 2; // V448.0
        m_SubLane = subLane;
        m_Position = position;
        m_Options = newValue.m_Options & ~Options.Parked; // V459.2.4: System-Flag nie von aussen uebernehmen (s. Options.Parked)
        m_Car = newValue.m_Car;
        m_Track = newValue.m_Track;
        m_Pedestrian = newValue.m_Pedestrian;
    }

    public SubLaneGroupMask(SubLaneGroupMask oldValue, SubLaneGroupMask newValue)
    {
        m_SchemaVersion = 2; // V448.0
        m_SubLane = oldValue.m_SubLane;
        m_Position = oldValue.m_Position;
        m_Options = newValue.m_Options & ~Options.Parked; // V459.2.4: System-Flag nie von aussen uebernehmen (s. Options.Parked)
        m_Car = newValue.m_Car;
        m_Track = newValue.m_Track;
        m_Pedestrian = newValue.m_Pedestrian;
    }
}