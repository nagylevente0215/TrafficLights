using Colossal.Serialization.Entities;
using Colossal.UI.Binding;
using Unity.Entities;
using Unity.Mathematics;
using static C2VM.TrafficToolEssentials.Systems.UI.UITypes;

namespace C2VM.TrafficToolEssentials.Components;

public struct EdgeGroupMask : IBufferElementData, ISerializable, IJsonWritable
{
    public enum Options : uint
    {
        PerLaneSignal = 1 << 0,

        // V459.2.4 (LSD-1/4): GEPARKT. Eine Maske, die ValidateBuffer keiner Edge zuordnen kann (Waise), wird nicht mehr
        // geloescht, sondern behaelt ihre Bits: m_Edge = Entity.Null + dieses Flag. TryGet/ProcessLanes/Copy/Paste ignorieren
        // geparkte Eintraege; ValidateBuffer vergibt sie bei der naechsten passenden Geometrie wieder (enge Box).
        // SYSTEM-FLAG des Backends (Bit-Bereich 8..15): wird NIE vom Frontend gesetzt oder uebernommen (der Konstruktor
        // EdgeGroupMask(old, new) maskiert es aus newValue) — Feature-Bits (PerLaneSignal ...) bleiben unten, damit ein
        // kuenftiges Feature-Bit nicht versehentlich mit dem Flag kollidiert. KEIN Schema-Bump: m_Options wird seit
        // Schema 1 als uint serialisiert; ein aelterer Build ignoriert das unbekannte Bit (er prueft nur PerLaneSignal).
        Parked = 1 << 8
    }

    private ushort m_SchemaVersion;

    public Entity m_Edge;

    public WorldPosition m_Position;

    public Options m_Options;

    public GroupMask.Turn m_Car;

    public GroupMask.Turn m_PublicCar;

    public GroupMask.Turn m_Track;

    public GroupMask.Signal m_PedestrianStopLine;

    public GroupMask.Signal m_PedestrianNonStopLine;

    // V126: Bicycle support - single signal per approach (cyclists can go any direction when green)
    public GroupMask.Signal m_Bicycle;

    // V448.0: Schema 3 payload (nach dem Laengen-Praefix), Feldlayout identisch zu Schema 2:
    // 4 (m_Edge — BinaryWriter.Write(Entity) schreibt NUR entity.Index als int, nie die Version; Decomp-Beleg)
    // + 12 (Position float3) + 4 (Options uint)
    // + 3 x 26 (Car/PublicCar/Track = GroupMask.Turn: 2 Schema + 4 x Signal[2 Schema + 2 Go + 2 Yield = 6 B])
    // + 3 x 6 (PedestrianStopLine/PedestrianNonStopLine/Bicycle = GroupMask.Signal)
    // = 20 + 78 + 18 = 116 bytes. Der Praefix deckt die verschachtelten GroupMask-Bloecke mit ab.
    private const ushort SCHEMA3_PAYLOAD_LENGTH = 116;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        // V442.95: Version HART setzen statt das Feld zu vertrauen (Muster CTL/CPD/SyncGroup).
        // Ein zero-init Element (default/AddComponent ohne Wert — Ctor läuft dort NICHT) trüge
        // sonst Version 0: Serialize schriebe ALLE Felder, Deserialize überspränge m_Bicycle
        // (Gate >= 2) => Byte-Versatz => ComponentSerializerException = Load-Total-Fail.
        // Heute existiert kein zero-init-Pfad (alle Erzeugungen via Ctor, Grep-Beweis), die
        // Härtung eliminiert die Klasse für jeden künftigen Refactor.
        m_SchemaVersion = 3; // V448.0: Schema-Bump — Laengen-Praefix (2 = V126 Bicycle)
        writer.Write(m_SchemaVersion);
        writer.Write(SCHEMA3_PAYLOAD_LENGTH); // V448.0: Laengen-Praefix (PTH-V426.110-Muster), je Buffer-Element
        writer.Write(m_Edge);
        writer.Write((float3)m_Position);
        writer.Write((uint)m_Options);
        writer.Write(m_Car);
        writer.Write(m_PublicCar);
        writer.Write(m_Track);
        writer.Write(m_PedestrianStopLine);
        writer.Write(m_PedestrianNonStopLine);
        // V126: Bicycle support (Schema V2)
        writer.Write(m_Bicycle);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        reader.Read(out m_SchemaVersion);
        // V448.0: Schema 3+ traegt einen Laengen-Praefix. Unbekanntes kuenftiges Schema: byte-genau drainen und das
        // Element auf Ctor-Defaults mit NaN-Position setzen — CustomPhaseUtils.ValidateBuffer findet dann weder per
        // Entity (Null) noch per Position eine Edge: nicht-endliche Positionen sind von der Zuordnung AUSGESCHLOSSEN und das
        // Element wird verworfen (V459.2.4: MaskAssignment HOW_DISCARD, Zaehler `invalid` im MASK-DIAG — vorher: kein Nearest-
        // Neighbor-Treffer, RemoveAtSwapBack); eine (0,0,0)-Position koennte dagegen eine Edge am Kartenursprung treffen
        // (V459.2.4: Rettungs-Radius 15 m statt der frueheren +-1 m XZ — die NaN-Wahl ist damit noch wichtiger).
        // Schema <= 2 hat KEINEN Praefix und liest unten wie bisher (Bestands-Saves bit-identisch).
        if (m_SchemaVersion >= 3)
        {
            reader.Read(out ushort payloadLength);
            if (m_SchemaVersion != 3)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                this = new EdgeGroupMask();
                m_Position = new float3(float.NaN);
                return;
            }
        }
        reader.Read(out Entity _);  // V420.90: Entity wegwerfen - wird via Position wiederhergestellt
        m_Edge = Entity.Null;       // V420.90: Entity-Referenzen sind nicht stabil über Reloads
        reader.Read(out float3 edgePosition);
        reader.Read(out uint options);
        reader.Read(out m_Car);
        reader.Read(out m_PublicCar);
        reader.Read(out m_Track);
        reader.Read(out m_PedestrianStopLine);
        reader.Read(out m_PedestrianNonStopLine);
        // V126: Bicycle support (Schema V2) - backward compatible
        if (m_SchemaVersion >= 2)
        {
            reader.Read(out m_Bicycle);
        }
        else
        {
            m_Bicycle = new GroupMask.Signal();
        }
        m_Position = edgePosition;
        m_Options = (Options)options;
        // Update schema version for next save
        m_SchemaVersion = 3; // V448.0
    }

    public void Write(IJsonWriter writer)
    {
        writer.TypeBegin(typeof(EdgeGroupMask).FullName);
        writer.PropertyName("m_Edge");
        writer.Write(m_Edge);
        writer.PropertyName("m_Position");
        writer.Write<WorldPosition>(m_Position);
        writer.PropertyName("m_Options");
        writer.Write((uint)m_Options);
        writer.PropertyName("m_Car");
        writer.Write(m_Car);
        writer.PropertyName("m_PublicCar");
        writer.Write(m_PublicCar);
        writer.PropertyName("m_Track");
        writer.Write(m_Track);
        writer.PropertyName("m_PedestrianStopLine");
        writer.Write(m_PedestrianStopLine);
        writer.PropertyName("m_PedestrianNonStopLine");
        writer.Write(m_PedestrianNonStopLine);
        writer.PropertyName("m_Bicycle");
        writer.Write(m_Bicycle);
        writer.TypeEnd();
    }

    public EdgeGroupMask()
    {
        m_SchemaVersion = 3; // V448.0
        m_Edge = Entity.Null;
        m_Position = 0.0f;
        m_Options = 0;
        m_Car = new GroupMask.Turn();
        m_PublicCar = new GroupMask.Turn();
        m_Track = new GroupMask.Turn();
        m_PedestrianStopLine = new GroupMask.Signal();
        m_PedestrianNonStopLine = new GroupMask.Signal();
        m_Bicycle = new GroupMask.Signal();
    }

    public EdgeGroupMask(Entity edge, float3 position)
    {
        m_SchemaVersion = 3; // V448.0
        m_Edge = edge;
        m_Position = position;
        m_Options = 0;
        m_Car = new GroupMask.Turn();
        m_PublicCar = new GroupMask.Turn();
        m_Track = new GroupMask.Turn();
        m_PedestrianStopLine = new GroupMask.Signal();
        m_PedestrianNonStopLine = new GroupMask.Signal();
        m_Bicycle = new GroupMask.Signal();
    }

    public EdgeGroupMask(Entity edge, float3 position, EdgeGroupMask newValue)
    {
        m_SchemaVersion = 3; // V448.0
        m_Edge = edge;
        m_Position = position;
        m_Options = newValue.m_Options & ~Options.Parked; // V459.2.4: System-Flag nie von aussen uebernehmen (s. Options.Parked)
        m_Car = newValue.m_Car;
        m_PublicCar = newValue.m_PublicCar;
        m_Track = newValue.m_Track;
        m_PedestrianStopLine = newValue.m_PedestrianStopLine;
        m_PedestrianNonStopLine = newValue.m_PedestrianNonStopLine;
        m_Bicycle = newValue.m_Bicycle;
    }

    public EdgeGroupMask(EdgeGroupMask oldValue, EdgeGroupMask newValue)
    {
        m_SchemaVersion = 3; // V448.0
        m_Edge = oldValue.m_Edge;
        m_Position = oldValue.m_Position;
        // V459.2.4: Parked ist ein Backend-System-Flag — vom Frontend (newValue) nie uebernehmen. Ein aktiver Eintrag
        // (der einzige, den TryGet an die UI ausliefert) traegt es ohnehin nicht; die Maske schuetzt gegen Inkonsistenzen
        // (Downgrade-Roundtrip: Flag + gueltige Entity), die der naechste ValidateBuffer-Lauf sonst erst aufraeumt.
        m_Options = newValue.m_Options & ~Options.Parked;
        m_Car = newValue.m_Car;
        m_PublicCar = newValue.m_PublicCar;
        m_Track = newValue.m_Track;
        m_PedestrianStopLine = newValue.m_PedestrianStopLine;
        m_PedestrianNonStopLine = newValue.m_PedestrianNonStopLine;
        m_Bicycle = newValue.m_Bicycle;
    }
}