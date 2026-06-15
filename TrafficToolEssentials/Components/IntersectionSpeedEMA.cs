using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Components;

/// <summary>
/// V426.61: Separate EMA-Komponente für LaneFlow-basierte Geschwindigkeitsmessung.
/// Kein ISerializable — raw bytes, kein Schema-Overhead (sizeof-Problem vermieden).
/// Wird zusammen mit PersistentTrafficHistory auf Intersection-Entities gesetzt.
/// </summary>
public struct IntersectionSpeedEMA : IComponentData
{
    /// <summary>Exponential Moving Average der Space-Mean-Speed [m/s] an dieser Kreuzung.</summary>
    public float m_Value;
}
