using Colossal.Serialization.Entities;
using Unity.Entities;
using Unity.Collections;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V418.91: ECS-konformer Speicher für Individualverkehr-History.
    /// Singleton-Komponente auf dedizierter Entity.
    ///
    /// Timing: 48 Datenpunkte × 30 Spielminuten = 24h Spielzeit-History
    ///
    /// PERSISTENZ: ISerializable implementiert für Savegame-Speicherung.
    /// V418.91: Fix für Serializer-Crash durch Hinzufügen eines Marker-Buffers
    /// zur Entity (VehicleStatsHistoryMarker), was den Archetyp stabilisiert.
    /// </summary>
    public struct VehicleStatsHistoryComponent : IComponentData, ISerializable
    {
        // Schema für Savegame-Migration
        // V448.0: Schema 2 — Laengen-Praefix (PTH-V426.110-Muster), Feldlayout identisch zu Schema 1
        private const ushort CURRENT_SCHEMA = 2;

        // Timing-Konstanten
        public const int HISTORY_SIZE = 48;
        public const float SAMPLE_INTERVAL = 0.0208333f;  // 30 Spielminuten = 30/1440

        // Ring-Buffer Histories (ushort reicht für 0-65535 Fahrzeuge)
        public FixedList128Bytes<ushort> TotalHistory;
        public FixedList128Bytes<ushort> PersonalCarHistory;
        public FixedList128Bytes<ushort> TruckHistory;
        public FixedList128Bytes<ushort> TaxiHistory;
        public FixedList128Bytes<ushort> ServiceHistory;

        // Timing-State
        public float LastSampleTime;      // normalizedTime (0..1) des letzten Samples
        public byte WriteIndex;           // Aktuelle Schreibposition (0-47)
        public byte Count;                // Anzahl gültiger Samples (0-48)
        public byte Initialized;          // 0=nicht initialisiert, 1=initialisiert

        /// <summary>
        /// Prüft ob genug Spielzeit für neues Sample vergangen ist.
        /// Handled Day Wrap-Around (Mitternacht).
        /// </summary>
        public bool ShouldSample(float currentNormalizedTime)
        {
            if (Initialized == 0) return true;  // Erstes Sample
            if (LastSampleTime <= 0f) return true;

            float timeDelta = currentNormalizedTime - LastSampleTime;
            if (timeDelta < 0f) timeDelta += 1f;  // Day wrap-around

            return timeDelta >= SAMPLE_INTERVAL;
        }

        /// <summary>
        /// Fügt neue Samples zu allen Histories hinzu.
        /// Ring-Buffer: Ältester Wert wird überschrieben wenn voll.
        /// </summary>
        public void AddSamples(
            int total,
            int personalCars,
            int trucks,
            int taxis,
            int service,
            float normalizedTime)
        {
            // Clamp zu ushort-Range (sollte nie nötig sein, aber defensiv)
            AddToHistory(ref TotalHistory, (ushort)Unity.Mathematics.math.clamp(total, 0, 65535));
            AddToHistory(ref PersonalCarHistory, (ushort)Unity.Mathematics.math.clamp(personalCars, 0, 65535));
            AddToHistory(ref TruckHistory, (ushort)Unity.Mathematics.math.clamp(trucks, 0, 65535));
            AddToHistory(ref TaxiHistory, (ushort)Unity.Mathematics.math.clamp(taxis, 0, 65535));
            AddToHistory(ref ServiceHistory, (ushort)Unity.Mathematics.math.clamp(service, 0, 65535));

            // Update timing state
            LastSampleTime = normalizedTime;
            WriteIndex = (byte)((WriteIndex + 1) % HISTORY_SIZE);
            if (Count < HISTORY_SIZE) Count++;
            Initialized = 1;
        }

        private void AddToHistory(ref FixedList128Bytes<ushort> history, ushort value)
        {
            if (history.Length < HISTORY_SIZE)
            {
                // Noch nicht voll: einfach anhängen
                history.Add(value);
            }
            else
            {
                // Voll: Ring-Buffer, überschreibe ältesten
                history[WriteIndex] = value;
            }
        }

        /// <summary>
        /// Konvertiert History zu int-Array für Frontend (abwärtskompatibel).
        /// WICHTIG: Nutzt übergebenes Cache-Array um GC-Allokationen zu vermeiden!
        /// </summary>
        public int[] ToIntArray(ref FixedList128Bytes<ushort> source, ref int[] cache)
        {
            if (Count == 0)
            {
                // Leeres Array zurückgeben, aber cache nicht ändern
                return System.Array.Empty<int>();
            }

            // Nur neu allozieren wenn Größe sich geändert hat
            if (cache == null || cache.Length != Count)
            {
                cache = new int[Count];
            }

            int readIndex = (WriteIndex - Count + HISTORY_SIZE) % HISTORY_SIZE;

            for (int i = 0; i < Count; i++)
            {
                int idx = (readIndex + i) % HISTORY_SIZE;
                if (idx < source.Length)
                    cache[i] = source[idx];
                else
                    cache[i] = 0;
            }

            return cache;
        }

        /// <summary>
        /// Setzt alle Daten zurück.
        /// </summary>
        public void ResetToCleanState()
        {
            TotalHistory = new FixedList128Bytes<ushort>();
            PersonalCarHistory = new FixedList128Bytes<ushort>();
            TruckHistory = new FixedList128Bytes<ushort>();
            TaxiHistory = new FixedList128Bytes<ushort>();
            ServiceHistory = new FixedList128Bytes<ushort>();

            LastSampleTime = 0f;
            WriteIndex = 0;
            Count = 0;
            Initialized = 0;
        }

        // =======================================================
        // SERIALIZATION — Savegame Persistence (V418.91)
        // =======================================================

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            writer.Write(CURRENT_SCHEMA);
            // V448.0: Laengen-Praefix — die fuenf Listen sind variabel lang, deshalb dynamisch (Formel-Quelle ComputePayloadLength)
            writer.Write(ComputePayloadLength());

            // Timing-State
            writer.Write(LastSampleTime);
            writer.Write(WriteIndex);
            writer.Write(Count);
            writer.Write(Initialized);

            // Histories — FixedList per-element serialisieren
            SerializeHistory(writer, TotalHistory);
            SerializeHistory(writer, PersonalCarHistory);
            SerializeHistory(writer, TruckHistory);
            SerializeHistory(writer, TaxiHistory);
            SerializeHistory(writer, ServiceHistory);
        }

        /// <summary>
        /// V448.0: Schema 2 payload (nach dem Laengen-Praefix) = 4 (LastSampleTime) + 1 (WriteIndex) + 1 (Count)
        /// + 1 (Initialized) + 5 x [1 Laengen-byte + Length x 2 (ushort)] = 12 + 2 x Summe der Listenlaengen;
        /// Maximum 12 + 2 x 5 x 48 (HISTORY_SIZE, AddToHistory/DeserializeHistory kappen dort) = 492.
        /// Muss die Write-Reihenfolge in Serialize/SerializeHistory bitgenau spiegeln.
        /// </summary>
        private ushort ComputePayloadLength()
        {
            int n = 4 + 1 + 1 + 1;
            n += 1 + 2 * TotalHistory.Length;
            n += 1 + 2 * PersonalCarHistory.Length;
            n += 1 + 2 * TruckHistory.Length;
            n += 1 + 2 * TaxiHistory.Length;
            n += 1 + 2 * ServiceHistory.Length;
            return (ushort)n;
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            reader.Read(out ushort schema);

            if (schema >= 2)
            {
                // V448.0: Schema 2+ traegt einen Laengen-Praefix; ein unbekanntes kuenftiges Schema wird byte-genau
                // gedraint (ersetzt fuer alles >= 2 den Layout-Drain unten, der nur layout-gleiche Schemas deckte).
                // Schema 2 selbst hat dasselbe Feldlayout wie Schema 1 und liest unten weiter.
                reader.Read(out ushort payloadLength);
                if (schema != CURRENT_SCHEMA)
                {
                    for (int i = 0; i < payloadLength; i++) reader.Read(out byte _);
                    ResetToCleanState();
                    return;
                }
            }
            else if (schema != 1)
            {
                // V426.108 (VSHC-1): Drain all bytes for Read/Write symmetry before resetting.
                // Layout after schema: float+byte+byte+byte + 5 variable-length lists (byte len + len*ushort).
                // V448.0: erreicht nur noch Schema 0 (Korruption — kein Build hat je 0 geschrieben); bleibt als Mauer.
                reader.Read(out float _);   // LastSampleTime
                reader.Read(out byte _);    // WriteIndex
                reader.Read(out byte _);    // Count
                reader.Read(out byte _);    // Initialized
                for (int list = 0; list < 5; list++)
                    DrainHistory(reader);
                ResetToCleanState();
                return;
            }

            // Timing-State
            reader.Read(out LastSampleTime);
            reader.Read(out WriteIndex);
            reader.Read(out Count);
            reader.Read(out Initialized);

            // Histories
            TotalHistory = DeserializeHistory(reader);
            PersonalCarHistory = DeserializeHistory(reader);
            TruckHistory = DeserializeHistory(reader);
            TaxiHistory = DeserializeHistory(reader);
            ServiceHistory = DeserializeHistory(reader);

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

        // V426.108 (VSHC-1): Drain a serialized history list without storing values
        private static void DrainHistory<TReader>(TReader reader)
            where TReader : IReader
        {
            reader.Read(out byte len);
            for (int i = 0; i < len; i++)
                reader.Read(out ushort _);
        }
    }
}
