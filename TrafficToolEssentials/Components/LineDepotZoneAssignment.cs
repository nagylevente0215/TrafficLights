using System;
using Colossal.Serialization.Entities;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V400.32: Assigns a TransportLine to a Traffic Control Zone for depot filtering.
    /// When assigned, only depots WITHIN the zone can dispatch vehicles for this line.
    /// Attached to TransportLine entities.
    ///
    /// V459.1.2 (DZA-2): "NICHT ZUGEWIESEN" = die Komponente fehlt. Wer eine Zuweisung aufhebt (UI "keine Zone", Zonen-Loeschung,
    /// -Deaktivierung, Cleanup), ENTFERNT die Komponente — er setzt sie nicht auf ZoneId 0 zurueck. Eine Komponente mit
    /// ZoneId 0 ist ein Alt-Zustand aus Saves bis V458 (wird beim Laden entfernt, DepotZoneSystem.CleanupOrphanedAssignments);
    /// die Leser (Filter, Collect, Protect, UI) behandeln ihn weiterhin wie "nicht zugewiesen", weil sie IsRestrictionActive
    /// pruefen und nie das blosse Vorhandensein. (Die fruehere Methode ClearAssignment() hat genau diesen Rest-Zustand erzeugt
    /// und ist entfernt.) Query-Konsequenz: DepotZoneDispatchSystem laeuft nur, solange mindestens eine Linie die Komponente traegt.
    /// </summary>
    public struct LineDepotZoneAssignment : IComponentData, ISerializable
    {
        // Schema version for save/load migration
        // V400.56: Schema 2 — added m_IsEnabled for per-line toggle
        // V448.0: Schema 3 — Laengen-Praefix (PTH-V426.110-Muster), Feldlayout identisch zu Schema 2
        private const int CURRENT_SCHEMA = 3;

        // V448.0: Schema 3 payload (nach dem Laengen-Praefix) = 4 (m_AssignedZoneId int) + 1 (m_IsEnabled bool) = 5 bytes
        private const ushort SCHEMA3_PAYLOAD_LENGTH = 5;

        /// <summary>
        /// Zone ID (matches DepotZoneData.m_ZoneId).
        /// 0 = no assignment (use any depot).
        /// </summary>
        public int m_AssignedZoneId;

        /// <summary>
        /// V400.56: Per-line toggle. When false, zone restriction is ignored for this line
        /// even if a zone is assigned. Allows users to temporarily disable restrictions.
        /// </summary>
        public bool m_IsEnabled;

        /// <summary>
        /// Cached zone entity reference.
        /// NOT SERIALIZED - set to Entity.Null on load, resolved at runtime.
        /// </summary>
        public Entity m_CachedZoneEntity;

        // =========================================================================
        // FACTORY METHODS
        // =========================================================================

        /// <summary>Creates an unassigned depot zone assignment.</summary>
        public static LineDepotZoneAssignment CreateUnassigned()
        {
            return new LineDepotZoneAssignment
            {
                m_AssignedZoneId = 0,
                m_IsEnabled = true,  // V400.56: Default enabled
                m_CachedZoneEntity = Entity.Null
            };
        }

        /// <summary>Creates an assignment to a specific zone.</summary>
        public static LineDepotZoneAssignment CreateAssigned(int zoneId, Entity zoneEntity = default)
        {
            return new LineDepotZoneAssignment
            {
                m_AssignedZoneId = zoneId,
                m_IsEnabled = true,  // V400.56: Default enabled
                m_CachedZoneEntity = zoneEntity
            };
        }

        // =========================================================================
        // HELPER PROPERTIES
        // =========================================================================

        /// <summary>True if this line is assigned to a depot zone.</summary>
        public readonly bool HasAssignment => m_AssignedZoneId > 0;

        /// <summary>
        /// V400.56: True if zone restriction is actively enforced.
        /// Requires both: zone assigned AND per-line toggle enabled.
        /// Global toggle is checked separately at system level.
        /// </summary>
        public readonly bool IsRestrictionActive => m_AssignedZoneId > 0 && m_IsEnabled;

        // V459.1.2 (DZA-2): ClearAssignment() entfernt — "Zuweisung aufheben" ist EntityManager.RemoveComponent<LineDepotZoneAssignment>
        // (s. Typ-Kommentar). Der Reset auf ZoneId 0 liess die Komponente stehen und machte die Linie im Filter zu einer "zugewiesenen".

        /// <summary>Sets the zone assignment.</summary>
        public void SetAssignment(int zoneId, Entity zoneEntity)
        {
            m_AssignedZoneId = zoneId;
            m_IsEnabled = true;  // V400.56: Enable when assigning
            m_CachedZoneEntity = zoneEntity;
        }

        /// <summary>V400.56: Sets the per-line enabled state.</summary>
        public void SetEnabled(bool enabled)
        {
            m_IsEnabled = enabled;
        }

        // =========================================================================
        // SERIALIZATION
        // =========================================================================

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(CURRENT_SCHEMA);
            writer.Write(SCHEMA3_PAYLOAD_LENGTH); // V448.0: Laengen-Praefix fuer kuenftige Drain-Safety
            writer.Write(m_AssignedZoneId);
            writer.Write(m_IsEnabled);  // V400.56: Schema v2
            // WICHTIG: Entity wird NICHT serialisiert - wird zur Laufzeit resolved
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int schema);

            if (schema >= 3)
            {
                // V448.0: Schema 3+ traegt einen Laengen-Praefix. Unbekanntes kuenftiges Schema: Payload byte-genau
                // drainen und auf "nicht zugewiesen" setzen — schliesst V447.0 O-LDZA1 (vorher las ein unbekanntes
                // Schema NICHTS, der Block desynchronisierte => ComponentSerializerException = Load-Total-Fail).
                reader.Read(out ushort payloadLength);
                if (schema != CURRENT_SCHEMA)
                {
                    for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                    this = CreateUnassigned();
                    return;
                }

                // Schema 3: Feldlayout identisch zu Schema 2
                reader.Read(out m_AssignedZoneId);
                reader.Read(out m_IsEnabled);

                m_CachedZoneEntity = Entity.Null;

                if (m_AssignedZoneId < 0)
                    m_AssignedZoneId = 0;
            }
            else if (schema == 2)
            {
                // V400.56: Schema v2 — includes m_IsEnabled
                reader.Read(out m_AssignedZoneId);
                reader.Read(out m_IsEnabled);

                m_CachedZoneEntity = Entity.Null;

                if (m_AssignedZoneId < 0)
                    m_AssignedZoneId = 0;
            }
            else if (schema == 1)
            {
                // V400.56: Schema v1 migration — m_IsEnabled defaults to true
                reader.Read(out m_AssignedZoneId);
                m_IsEnabled = true;  // Existing saves: enable by default

                m_CachedZoneEntity = Entity.Null;

                if (m_AssignedZoneId < 0)
                    m_AssignedZoneId = 0;
            }
            else
            {
                // Unknown schema: reset to safe defaults
                // V448.0: nur noch Schema <= 0 (Korruption — kein Build hat je 0 geschrieben) landet hier und liest
                // wie bisher nichts; Schema >= 3 wird oben per Laengen-Praefix gedraint.
                m_AssignedZoneId = 0;
                m_IsEnabled = true;
                m_CachedZoneEntity = Entity.Null;
            }
        }
    }
}
