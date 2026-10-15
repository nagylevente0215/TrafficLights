using Colossal.Serialization.Entities;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components;

public struct ExtraLaneSignal : IComponentData, IQueryTypeParameter, ISerializable
{
    private enum Flags : uint
    {
        Yield = 1 << 0,

        IgnorePriority = 1 << 1
    }

    private int m_SchemaVersion;

    public ushort m_YieldGroupMask;

    public ushort m_IgnorePriorityGroupMask;

    /// <summary>
    /// Laufzeit-Referenz auf die zufuehrende Edge-Lane (Schreiber CustomPhaseProcessor; Leser CustomStateMachine
    /// CountApproachQueues + CalculatePriority). V448.0: NICHT mehr serialisiert (Schema 4) — der Save-Wert war seit
    /// V426.108 (ELS-1) tot: Deserialize verwarf ihn immer (Entity-Referenzen sind nach dem Laden ungueltig),
    /// INIT-RECOVERY-1 setzt das Feld nach dem Laden neu. V447.0 O-ELS2 nannte "8 tote Bytes" — es waren 4 je Lane:
    /// BinaryWriter.Write(Entity) schreibt nur entity.Index (int), nie die Version (Decomp-Beleg, V448.0).
    /// Schema <= 3 liest die 4 Bytes weiterhin und verwirft sie.
    /// </summary>
    public Entity m_SourceSubLane;

    // V448.0: Schema 4 payload (nach dem Laengen-Praefix) = 2 (m_YieldGroupMask ushort) + 2 (m_IgnorePriorityGroupMask ushort) = 4 bytes
    private const ushort SCHEMA4_PAYLOAD_LENGTH = 4;

    public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
    {
        // V442.95: Version HART setzen (Muster CTL/CPD/SyncGroup; Begründung s. EdgeGroupMask).
        // Ein zero-init Struct (Version 0) verfehlte hier ALLE Read-Gates (==1, >=2, >=3, seit V448.0 auch >=4):
        // nur die Version würde konsumiert, der Rest bliebe im Block => Load-Total-Fail.
        // Heute nur via Ctor erzeugt (Grep-Beweis, alle Stellen new ExtraLaneSignal()),
        // die Härtung schließt die Klasse für jeden künftigen Refactor.
        m_SchemaVersion = 4; // V448.0: Schema-Bump — Laengen-Praefix, m_SourceSubLane nicht mehr im Save (3 = + Entity, ELS-1)
        writer.Write(m_SchemaVersion);
        writer.Write(SCHEMA4_PAYLOAD_LENGTH); // V448.0: Laengen-Praefix (PTH-V426.110-Muster)
        writer.Write(m_YieldGroupMask);
        writer.Write(m_IgnorePriorityGroupMask);
    }

    public void Deserialize<TReader>(TReader reader) where TReader : IReader
    {
        Initialisation();
        reader.Read(out int schemaVersion);
        // V448.0: Schema 4+ traegt einen Laengen-Praefix und KEINE Entity mehr. Unbekanntes kuenftiges Schema:
        // byte-genau drainen, Initialisation()-Defaults behalten (Masken 0 = keine Yield-/IgnorePriority-Zusatzregel).
        // Schema <= 3 hat KEINEN Praefix und liest unten wie bisher (Bestands-Saves bit-identisch).
        if (schemaVersion >= 4)
        {
            reader.Read(out ushort payloadLength);
            if (schemaVersion != 4)
            {
                for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                return;
            }
            reader.Read(out m_YieldGroupMask);
            reader.Read(out m_IgnorePriorityGroupMask);
            return;
        }
        if (schemaVersion == 1)
        {
            reader.Read(out uint flags);
            if ((flags & (uint)Flags.Yield) != 0)
            {
                m_YieldGroupMask = ushort.MaxValue;
            }
            if ((flags & (uint)Flags.IgnorePriority) != 0)
            {
                m_IgnorePriorityGroupMask = ushort.MaxValue;
            }
        }
        if (schemaVersion >= 2)
        {
            reader.Read(out m_YieldGroupMask);
            reader.Read(out m_IgnorePriorityGroupMask);
        }
        if (schemaVersion >= 3) // V448.0: nur noch Schema 3 erreicht dieses Gate (4+ kehrt oben zurueck)
        {
            reader.Read(out Entity _); // V426.108 (ELS-1): Drain entity bytes (4 B, Index-int); refs are stale after load
            // m_SourceSubLane stays Entity.Null from Initialisation()
        }
    }

    private void Initialisation()
    {
        m_SchemaVersion = 4; // V448.0
        m_YieldGroupMask = 0;
        m_IgnorePriorityGroupMask = 0;
        m_SourceSubLane = Entity.Null;
    }

    public ExtraLaneSignal()
    {
        Initialisation();
    }
}
