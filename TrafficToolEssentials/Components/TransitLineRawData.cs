using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components
{
    /// <summary>
    /// V400.2: Raw numeric data collected by job.
    /// Main thread converts this to TransitLineData (adding strings).
    /// </summary>
    public struct TransitLineRawData
    {
        public Entity Entity;
        public int TransitTypeId;
        public uint LineColor;
        public int VehicleCount;
        public int TotalPassengers;
        public int WaitingPassengers;
        public int TotalCapacity;
        public int StopCount;
        public int LineNumber;

        // History data (copied from ECS component)
        public int CachedMax48h;
        public int MiniHistoryLength;
        public int WaitingMiniHistoryLength;
        public int History48hLength;
        public float OneHourTrend;

        // Flag: valid data collected
        public bool IsValid;

        // V400.32: Assigned depot zone ID (0 = none)
        public int AssignedDepotZoneId;

        // V400.56: Per-line depot zone enabled flag
        public bool IsDepotZoneEnabled;
        // ============================================================
    }
}
