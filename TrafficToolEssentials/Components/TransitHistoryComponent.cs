using Unity.Entities;
using Unity.Collections;
using Colossal.Serialization.Entities;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V400.20: ECS Component for transit line history data.
    /// Implements ISerializable for savegame persistence.
    /// Schema-versioned for forward compatibility.
    /// </summary>
    public struct TransitHistoryComponent : IComponentData, ISerializable
    {
        // Schema version for save/load migration
        private const int CURRENT_SCHEMA = 1;

        // Mini history: 60 minutes at 5-min intervals = 12 values max
        public FixedList64Bytes<int> PassengerMiniHistory;
        public FixedList64Bytes<int> WaitingMiniHistory;

        // 48h history: 25 values at ~115-min intervals
        public FixedList128Bytes<int> PassengerHistory48h;

        // Capture timing (normalizedTime 0..1 = 24h)
        public float LastMiniCaptureTime;
        public float Last48hCaptureTime;

        // Cached max for 48h chart scaling
        public int CachedMax48h;

        // Flag to detect first initialization (0=not init, 1=initialized)
        public byte Initialized;

        public void Serialize<TWriter>(TWriter writer) where TWriter : IWriter
        {
            // Schema version first
            writer.Write(CURRENT_SCHEMA);

            // Timing + state
            writer.Write(LastMiniCaptureTime);
            writer.Write(Last48hCaptureTime);
            writer.Write(CachedMax48h);
            writer.Write(Initialized);

            // PassengerMiniHistory (FixedList64Bytes<int>)
            byte paxMiniLen = (byte)PassengerMiniHistory.Length;
            writer.Write(paxMiniLen);
            for (int i = 0; i < paxMiniLen; i++)
                writer.Write(PassengerMiniHistory[i]);

            // WaitingMiniHistory (FixedList64Bytes<int>)
            byte waitMiniLen = (byte)WaitingMiniHistory.Length;
            writer.Write(waitMiniLen);
            for (int i = 0; i < waitMiniLen; i++)
                writer.Write(WaitingMiniHistory[i]);

            // PassengerHistory48h (FixedList128Bytes<int>)
            byte hist48hLen = (byte)PassengerHistory48h.Length;
            writer.Write(hist48hLen);
            for (int i = 0; i < hist48hLen; i++)
                writer.Write(PassengerHistory48h[i]);
        }

        public void Deserialize<TReader>(TReader reader) where TReader : IReader
        {
            // Read schema version
            reader.Read(out int schema);

            if (schema == 1)
            {
                // Timing + state
                reader.Read(out LastMiniCaptureTime);
                reader.Read(out Last48hCaptureTime);
                reader.Read(out CachedMax48h);
                reader.Read(out Initialized);

                // PassengerMiniHistory
                reader.Read(out byte paxMiniLen);
                PassengerMiniHistory = new FixedList64Bytes<int>();
                int paxMiniCap = PassengerMiniHistory.Capacity;
                for (int i = 0; i < paxMiniLen; i++)
                {
                    reader.Read(out int val);
                    if (i < paxMiniCap)
                        PassengerMiniHistory.Add(val);
                    // else: skip excess values (forward compat)
                }

                // WaitingMiniHistory
                reader.Read(out byte waitMiniLen);
                WaitingMiniHistory = new FixedList64Bytes<int>();
                int waitMiniCap = WaitingMiniHistory.Capacity;
                for (int i = 0; i < waitMiniLen; i++)
                {
                    reader.Read(out int val);
                    if (i < waitMiniCap)
                        WaitingMiniHistory.Add(val);
                }

                // PassengerHistory48h
                reader.Read(out byte hist48hLen);
                PassengerHistory48h = new FixedList128Bytes<int>();
                int hist48hCap = PassengerHistory48h.Capacity;
                for (int i = 0; i < hist48hLen; i++)
                {
                    reader.Read(out int val);
                    if (i < hist48hCap)
                        PassengerHistory48h.Add(val);
                }

                // Sanity checks
                // V442.95: float.IsNaN ergänzt — ein NaN läuft durch beide Range-Vergleiche
                // (NaN-Vergleiche sind immer false) und würde die Capture-Timing-Logik still
                // einfrieren (gleiche Bugklasse wie PTH V426.111 "history frozen silently");
                // VSHC/TSHC tragen den Guard bereits, hier fehlte er als einziger der Familie.
                if (LastMiniCaptureTime < 0f || LastMiniCaptureTime > 1f || float.IsNaN(LastMiniCaptureTime))
                    LastMiniCaptureTime = 0f;
                if (Last48hCaptureTime < 0f || Last48hCaptureTime > 1f || float.IsNaN(Last48hCaptureTime))
                    Last48hCaptureTime = 0f;
                if (CachedMax48h < 0)
                    CachedMax48h = 0;
                if (Initialized > 1)
                    Initialized = 0;
            }
            else
            {
                // V426.108 (THC-1): Drain all bytes for Read/Write symmetry before resetting.
                // Schema 1 layout after schema int: float+float+int+byte + 3 variable-length lists.
                // V442.95-Präzisierung: Der Drain deckt nur LAYOUT-GLEICHE fremde Schemas (er liest
                // das Schema-1-Layout). Ein künftiges Schema 2 mit anderen Feldern braucht das
                // Längen-Präfix-Muster von PersistentTrafficHistory (V426.110), sonst wirft der
                // Downgrade-Load trotzdem. Vor jedem THC-Schema-Bump: Präfix nachrüsten!
                reader.Read(out float _);   // LastMiniCaptureTime
                reader.Read(out float _);   // Last48hCaptureTime
                reader.Read(out int _);     // CachedMax48h
                reader.Read(out byte _);    // Initialized

                reader.Read(out byte paxLen);
                for (int i = 0; i < paxLen; i++) reader.Read(out int _);

                reader.Read(out byte waitLen);
                for (int i = 0; i < waitLen; i++) reader.Read(out int _);

                reader.Read(out byte histLen);
                for (int i = 0; i < histLen; i++) reader.Read(out int _);

                ResetToCleanState();
            }
        }

        /// <summary>
        /// Resets all fields to safe defaults.
        /// Used as fallback for unknown schema versions.
        /// </summary>
        public void ResetToCleanState()
        {
            PassengerMiniHistory = new FixedList64Bytes<int>();
            WaitingMiniHistory = new FixedList64Bytes<int>();
            PassengerHistory48h = new FixedList128Bytes<int>();
            LastMiniCaptureTime = 0f;
            Last48hCaptureTime = 0f;
            CachedMax48h = 0;
            Initialized = 0;
        }
    }
}
