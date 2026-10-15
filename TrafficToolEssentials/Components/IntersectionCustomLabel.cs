// UTF-8 with BOM
using Unity.Entities;
using Unity.Collections;
using Colossal.Serialization.Entities;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V426.53: Custom nickname for intersections (e.g., "Bahnhof Nord", "Hauptkreuzung").
    /// Attached to Node entities with PersistentTrafficHistory. Persisted in savegames.
    /// Max ~20 characters enforced by frontend. FixedString64Bytes for safety.
    /// </summary>
    public struct IntersectionCustomLabel : IComponentData, ISerializable
    {
        private const int CURRENT_SCHEMA = 1;

        /// <summary>
        /// Custom label text. Empty string means "no nickname set".
        /// </summary>
        public FixedString64Bytes m_Label;

        /// <summary>
        /// Creates a new IntersectionCustomLabel with the given text.
        /// </summary>
        public IntersectionCustomLabel(string label)
        {
            // V447.0 (Audit K3): Konstruktor-Guard (Formel-Quelle TruncateToFixedString64) — der UI-Setzpfad
            // (UISystem.UIBindings SetIntersectionLabel) kuerzt bereits grapheme-weise per StringInfo (V443.37);
            // hier ist die Mauer fuer jeden anderen Aufrufer (Fremd-Mods ueber die oeffentliche API).
            m_Label = new FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(label));
        }

        /// <summary>
        /// Gets the label as a managed string, or null if empty.
        /// </summary>
        public string GetLabel()
        {
            var str = m_Label.ToString();
            return string.IsNullOrWhiteSpace(str) ? null : str;
        }

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(CURRENT_SCHEMA);
            writer.Write(m_Label.ToString());
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out int schema);

            if (schema == 1)
            {
                reader.Read(out string label);
                // V426.108 (DZS-1): Truncate on read to prevent ArgumentException from corrupt saves
                // V447.0: Formel-Quelle StringUtils.TruncateToFixedString64 (vorher die V443.43-Schleife inline)
                m_Label = new FixedString64Bytes(Utils.StringUtils.TruncateToFixedString64(label));
            }
            else
            {
                // V426.108 (ICL-1): Drain string bytes for unknown schema
                reader.Read(out string _);
                m_Label = new FixedString64Bytes("");
            }
        }
    }
}
