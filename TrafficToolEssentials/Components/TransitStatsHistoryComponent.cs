using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Collections;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V418.95: ECS-konformer Speicher für ÖPNV-History.
    /// Singleton-Komponente auf dedizierter Entity.
    ///
    /// Timing: 48 Datenpunkte × 30 Spielminuten = 24h Spielzeit-History
    /// Pattern: Identisch zu VehicleStatsHistoryComponent
    /// </summary>
    public struct TransitStatsHistoryComponent : IComponentData, ISerializable
    {
        // V448.0: Schema 2 — Laengen-Praefix (PTH-V426.110-Muster), Feldlayout identisch zu Schema 1
        private const ushort CURRENT_SCHEMA = 2;

        public const int HISTORY_SIZE = 48;
        public const float SAMPLE_INTERVAL = 0.0208333f;  // 30 Spielminuten = 30/1440

        // Ring-Buffer Histories
        public FixedList128Bytes<ushort> PassengerHistory;
        public FixedList128Bytes<ushort> VehicleHistory;

        // Timing-State
        public float LastSampleTime;
        public byte WriteIndex;
        public byte Count;
        public byte Initialized;

        public bool ShouldSample(float currentNormalizedTime)
        {
            if (Initialized == 0) return true;
            if (LastSampleTime <= 0f) return true;

            float timeDelta = currentNormalizedTime - LastSampleTime;
            if (timeDelta < 0f) timeDelta += 1f;  // Day wrap-around

            return timeDelta >= SAMPLE_INTERVAL;
        }

        public void AddSamples(int passengers, int vehicles, float normalizedTime)
        {
            AddToHistory(ref PassengerHistory, (ushort)Unity.Mathematics.math.clamp(passengers, 0, 65535));
            AddToHistory(ref VehicleHistory, (ushort)Unity.Mathematics.math.clamp(vehicles, 0, 65535));

            LastSampleTime = normalizedTime;
            WriteIndex = (byte)((WriteIndex + 1) % HISTORY_SIZE);
            if (Count < HISTORY_SIZE) Count++;
            Initialized = 1;
        }

        private void AddToHistory(ref FixedList128Bytes<ushort> history, ushort value)
        {
            if (history.Length < HISTORY_SIZE)
                history.Add(value);
            else
                history[WriteIndex] = value;
        }

        public int[] ToIntArray(ref FixedList128Bytes<ushort> source, ref int[] cache)
        {
            if (Count == 0)
                return System.Array.Empty<int>();

            if (cache == null || cache.Length != Count)
                cache = new int[Count];

            int readIndex = (WriteIndex - Count + HISTORY_SIZE) % HISTORY_SIZE;

            for (int i = 0; i < Count; i++)
            {
                int idx = (readIndex + i) % HISTORY_SIZE;
                cache[i] = idx < source.Length ? source[idx] : 0;
            }

            return cache;
        }

        // === SERIALIZATION ===

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(CURRENT_SCHEMA);
            // V448.0: Laengen-Praefix — die zwei Listen sind variabel lang, deshalb dynamisch (Formel-Quelle ComputePayloadLength)
            writer.Write(ComputePayloadLength());
            writer.Write(LastSampleTime);
            writer.Write(WriteIndex);
            writer.Write(Count);
            writer.Write(Initialized);
            SerializeHistory(writer, PassengerHistory);
            SerializeHistory(writer, VehicleHistory);
        }

        /// <summary>
        /// V448.0: Schema 2 payload (nach dem Laengen-Praefix) = 4 (LastSampleTime) + 1 (WriteIndex) + 1 (Count)
        /// + 1 (Initialized) + 2 x [1 Laengen-byte + Length x 2 (ushort)] = 9 + 2 x Summe der Listenlaengen;
        /// Maximum 9 + 2 x 2 x 48 (HISTORY_SIZE) = 201. Muss die Write-Reihenfolge in Serialize bitgenau spiegeln.
        /// </summary>
        private ushort ComputePayloadLength()
        {
            int n = 4 + 1 + 1 + 1;
            n += 1 + 2 * PassengerHistory.Length;
            n += 1 + 2 * VehicleHistory.Length;
            return (ushort)n;
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out ushort schema);

            if (schema >= 2)
            {
                // V448.0: Schema 2+ traegt einen Laengen-Praefix; ein unbekanntes kuenftiges Schema wird byte-genau
                // gedraint (ersetzt fuer alles >= 2 den Layout-Drain unten). Schema 2 = Feldlayout von Schema 1.
                reader.Read(out ushort payloadLength);
                if (schema != CURRENT_SCHEMA)
                {
                    for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                    PassengerHistory = new FixedList128Bytes<ushort>();
                    VehicleHistory = new FixedList128Bytes<ushort>();
                    LastSampleTime = 0f;
                    WriteIndex = 0;
                    Count = 0;
                    Initialized = 0;
                    return;
                }
            }
            else if (schema != 1)
            {
                // V426.108 (TSHC-1): Drain all bytes for Read/Write symmetry before resetting.
                // Layout after schema: float+byte+byte+byte + 2 variable-length lists (byte len + len*ushort).
                // V448.0: erreicht nur noch Schema 0 (Korruption — kein Build hat je 0 geschrieben); bleibt als Mauer.
                reader.Read(out float _);   // LastSampleTime
                reader.Read(out byte _);    // WriteIndex
                reader.Read(out byte _);    // Count
                reader.Read(out byte _);    // Initialized
                DrainHistory(reader);       // PassengerHistory
                DrainHistory(reader);       // VehicleHistory
                PassengerHistory = new FixedList128Bytes<ushort>();
                VehicleHistory = new FixedList128Bytes<ushort>();
                LastSampleTime = 0f;
                WriteIndex = 0;
                Count = 0;
                Initialized = 0;
                return;
            }

            reader.Read(out LastSampleTime);
            reader.Read(out WriteIndex);
            reader.Read(out Count);
            reader.Read(out Initialized);
            PassengerHistory = DeserializeHistory(reader);
            VehicleHistory = DeserializeHistory(reader);

            // Sanity checks für korrupte Savegames
            if (WriteIndex >= HISTORY_SIZE) WriteIndex = 0;
            if (Count > HISTORY_SIZE) Count = HISTORY_SIZE;
            if (LastSampleTime < 0f || LastSampleTime > 1f || float.IsNaN(LastSampleTime))
                LastSampleTime = 0f;
        }

        private static void SerializeHistory<TWriter>(TWriter writer, FixedList128Bytes<ushort> history)
            where TWriter : IWriter
        {
            writer.Write((byte)history.Length);
            for (int i = 0; i < history.Length; i++)
                writer.Write(history[i]);
        }

        private static FixedList128Bytes<ushort> DeserializeHistory<TReader>(TReader reader)
            where TReader : IReader
        {
            var history = new FixedList128Bytes<ushort>();
            reader.Read(out byte len);
            // V442.78 (F-1): Read ALL len values for byte symmetry — the old `i < len &&
            // i < HISTORY_SIZE` loop left excess bytes unconsumed on a corrupt/over-long
            // len, desyncing the whole component block (ComponentSerializerException on
            // load). Store only up to HISTORY_SIZE; drain the rest (THC drain pattern).
            for (int i = 0; i < len; i++)
            {
                reader.Read(out ushort val);
                if (i < HISTORY_SIZE)
                    history.Add(val);
            }
            return history;
        }

        // V426.108 (TSHC-1): Drain a serialized history list without storing values
        private static void DrainHistory<TReader>(TReader reader)
            where TReader : IReader
        {
            reader.Read(out byte len);
            for (int i = 0; i < len; i++)
                reader.Read(out ushort _);
        }
    }
}
