using System;
using Colossal.Serialization.Entities;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V400.32: Assigns a TransportLine to a Traffic Control Zone for depot filtering.
    /// When assigned, only depots WITHIN the zone can dispatch vehicles for this line.
    /// Attached to TransportLine entities.
    /// </summary>
    public struct LineDepotZoneAssignment : IComponentData, ISerializable
    {
        // Schema version for save/load migration
        // V400.56: Schema 2 — added m_IsEnabled for per-line toggle
        private const int CURRENT_SCHEMA = 2;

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

        /// <summary>Clears the zone assignment.</summary>
        public void ClearAssignment()
        {
            m_AssignedZoneId = 0;
            m_IsEnabled = true;  // V400.56: Reset to enabled
            m_CachedZoneEntity = Entity.Null;
        }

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
            writer.Write(m_AssignedZoneId);
            writer.Write(m_IsEnabled);  // V400.56: Schema v2
            // WICHTIG: Entity wird NICHT serialisiert - wird zur Laufzeit resolved
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int schema);

            if (schema == 2)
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
                m_AssignedZoneId = 0;
                m_IsEnabled = true;
                m_CachedZoneEntity = Entity.Null;
            }
        }
    }
}
