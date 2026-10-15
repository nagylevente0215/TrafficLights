// UTF-8 with BOM
using Unity.Entities;
using Unity.Collections;
using Colossal.Serialization.Entities;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V413.5: Custom line label for transit lines (e.g., "RE1", "S42", "U7").
    /// Attached to TransportLine entities. Persisted in savegames.
    /// Max 4 characters enforced by frontend, but FixedString64Bytes for safety.
    /// </summary>
    public struct LineCustomLabel : IComponentData, ISerializable
    {
        private const int CURRENT_SCHEMA = 1;

        /// <summary>
        /// Custom label text. Empty string means "use default dash placeholder".
        /// </summary>
        public FixedString64Bytes m_Label;

        /// <summary>
        /// Creates a new LineCustomLabel with the given label text.
        /// </summary>
        public LineCustomLabel(string label)
        {
            // V447.0 (Audit K3): der Konstruktor war die einzige Stelle OHNE UTF-8-Guard (Deserialize kuerzt seit
            // V426.108) — SetCustomLineNumber baut ihn direkt aus dem UI-String. Formel-Quelle TruncateToFixedString64.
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
                // V426.108 (LCL-1): Drain string bytes for unknown schema
                reader.Read(out string _);
                m_Label = new FixedString64Bytes("");
            }
        }
    }
}
