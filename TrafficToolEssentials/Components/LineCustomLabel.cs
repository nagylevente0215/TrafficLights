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
            m_Label = new FixedString64Bytes(label ?? "");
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
                string safeLabel = label ?? "";
                while (safeLabel.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(safeLabel) > 61)
                    safeLabel = Utils.StringUtils.TrimLastCodePoint(safeLabel); // V443.43: Surrogate-safe
                m_Label = new FixedString64Bytes(safeLabel);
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
