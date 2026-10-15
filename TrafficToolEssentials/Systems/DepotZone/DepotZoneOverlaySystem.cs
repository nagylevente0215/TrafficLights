using System.Collections.Generic;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using Colossal.Mathematics;  // V401.92: Segment
using Game;
using Game.Common;      // Deleted
using Game.Rendering;   // V401.92: OverlayRenderSystem
using Game.Tools;       // Temp
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;       // V401.92: JobHandle
using Unity.Mathematics;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V402.5: Depot Zone Overlay System — Native OverlayRenderSystem stripes + outlines.
///
/// ARCHITECTURE:
///   - FILL: Diagonal 45° stripes via OverlayRenderSystem (scanline intersection algorithm)
///     - Sweeps x+z = const scanlines across each polygon at STRIPE_SPACING intervals
///     - Finds edge intersections, sorts by perpendicular param, draws segments in pairs
///     - No tessellation needed — lightweight, terrain-projected, zero Z-fighting
///   - OUTLINES: CS2's native OverlayRenderSystem with StyleFlags.Projected (V401.92)
///     - Drawn EVERY FRAME (buffer clears each frame in OverlayRenderSystem.OnUpdate)
///     - Terrain-depth-aware shader projection → NO Z-fighting!
///
/// V401.88: Version-based caching, list pooling, zero GC after warmup
/// V401.92: Native outlines via OverlayRenderSystem (replaces custom outline mesh)
/// V402.5: Stripe fill replaces tessellation-based fill (RenderSystem tessellation code preserved)
///
/// Design:
///   - Starts with Enabled = false (no overhead when panel closed)
///   - Activated by UISystem when Depot Zones panel opens
///   - No rendering while DrawingSystem active (drawing renders own preview)
///   - m_WasRenderingLastFrame pattern for clean cleanup
/// </summary>
public partial class DepotZoneOverlaySystem : GameSystemBase
{
    // V401.92: Native outline width (world units). 3f matches old AddTerrainLineToBuffer thickness.
    private const float NATIVE_OUTLINE_WIDTH = 3f;

    // V412.4: LOD arrays moved to DepotZoneRenderHelper

    private RenderSystem m_RenderSystem;
    private DepotZoneSystem m_DepotZoneSystem;
    private DepotZoneToolSystem m_DrawingSystem;
    private OverlayRenderSystem m_OverlayRenderSystem;  // V401.92: Native overlay for z-fighting-free outlines
    private CameraUpdateSystem m_CameraUpdateSystem;   // V402.7: LOD für Streifen

    // Query for zones
    private EntityQuery m_ZoneQuery;

    // V401.88: Version-based dirty detection
    private int m_LastZoneDataVersion = -1;

    // V401.88: Pooled lists — reused every CollectZoneData() call, zero GC pressure
    private List<List<float3>> m_PolygonPool = new List<List<float3>>(16);
    private List<Color> m_FillColorPool = new List<Color>(16);
    private List<Color> m_OutlineColorPool = new List<Color>(16);
    private int m_PoolHighWaterMark = 0;  // Track max polygons seen for pool sizing

    // V402.5: Reusable list for scanline intersections (zero GC after warmup)
    private List<float> m_StripeIntersections = new List<float>(16);

    // Track if we rendered last frame (for cleanup)
    private bool m_WasRenderingLastFrame = false;

    protected override void OnCreate()
    {
        base.OnCreate();

        m_RenderSystem = World.GetOrCreateSystemManaged<RenderSystem>();
        m_DepotZoneSystem = World.GetOrCreateSystemManaged<DepotZoneSystem>();
        m_DrawingSystem = World.GetOrCreateSystemManaged<DepotZoneToolSystem>();
        m_OverlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();  // V401.92
        m_CameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();   // V402.7

        m_ZoneQuery = GetEntityQuery(
            ComponentType.ReadOnly<DepotZoneData>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Temp>()
        );

        // Start disabled — activated by UISystem when panel opens
        Enabled = false;

        Mod.LogDebug("[DepotZoneOverlaySystem] Created (LOD stripes + outlines, starts disabled)");
    }

    /// <summary>
    /// V401.88: Reset rendering state before loading.
    /// </summary>
    protected override void OnGamePreload(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        base.OnGamePreload(purpose, mode);

        if (purpose == Colossal.Serialization.Entities.Purpose.LoadGame ||
            purpose == Colossal.Serialization.Entities.Purpose.NewGame)
        {
            m_WasRenderingLastFrame = false;
            m_LastZoneDataVersion = -1;
            m_PoolHighWaterMark = 0;  // V412.2: Reset so pool shrinks on next CollectZoneData
            ReturnAllToPool();

            Mod.LogDebug("[DepotZoneOverlaySystem] V412.2: State reset before load");
        }
    }

    protected override void OnStopRunning()
    {
        base.OnStopRunning();

        // V402.6: Clear pools when system stops to avoid visual artifacts
        if (m_WasRenderingLastFrame)
        {
            ReturnAllToPool();
            m_PolygonPool.Clear();
            m_WasRenderingLastFrame = false;
        }

        // V402.6: Force rebuild on next activation
        m_LastZoneDataVersion = -1;

        Mod.LogDebug("[DepotZoneOverlaySystem] V402.6: OnStopRunning cleanup done");
    }

    protected override void OnUpdate()
    {
        // Guard against null system references
        if (m_RenderSystem == null || m_DepotZoneSystem == null)
            return;

        // CRITICAL: Don't render while DrawingSystem is active
        // DrawingSystem manages its own ClearLineMesh/BuildLineMesh
        if (m_DrawingSystem?.IsDrawingZone == true)
        {
            if (m_WasRenderingLastFrame)
            {
                m_WasRenderingLastFrame = false;
            }
            return;
        }

        // Nothing to render?
        if (m_ZoneQuery.IsEmpty)
        {
            if (m_WasRenderingLastFrame)
            {
                // V402.6: Cleanup when zones disappear
                ReturnAllToPool();
                m_PolygonPool.Clear();
                m_WasRenderingLastFrame = false;
                m_LastZoneDataVersion = -1;
            }
            return;
        }

        // V402.6: Version-based dirty check
        int currentVersion = m_DepotZoneSystem.GetZoneDataVersion();
        bool versionChanged = currentVersion != m_LastZoneDataVersion;

        if (versionChanged)
        {
            CollectZoneData();
            m_LastZoneDataVersion = currentVersion;
        }

        // V402.6: Draw stripes (fill) + outlines EVERY FRAME
        // OverlayRenderSystem buffer clears each frame, so we must redraw
        DrawNativeOutlines();

        m_WasRenderingLastFrame = true;
    }

    /// <summary>
    /// V402.5: Draw zone stripes (fill) and outlines using CS2's native OverlayRenderSystem.
    /// Stripes provide a lightweight diagonal fill without tessellation — no Z-fighting!
    /// Buffer is cleared every frame by OverlayRenderSystem.OnUpdate(), so we must draw every frame.
    /// Order: stripes first (background), then outlines on top.
    /// </summary>
    private void DrawNativeOutlines()
    {
        if (m_OverlayRenderSystem == null || m_PolygonPool.Count == 0)
            return;

        // Get buffer ONCE per frame (not per zone!)
        var buffer = m_OverlayRenderSystem.GetBuffer(out JobHandle dependencies);
        dependencies.Complete();  // We're on main thread, wait for previous writers

        // V402.5: Draw stripe fill BEFORE outlines (outlines render on top)
        DrawZoneStripes(buffer);

        // Draw outlines
        for (int z = 0; z < m_PolygonPool.Count; z++)
        {
            var polygon = m_PolygonPool[z];
            if (polygon == null || polygon.Count < 3) continue;

            Color outlineColor = (z < m_OutlineColorPool.Count) ? m_OutlineColorPool[z] : new Color(0.3f, 0.7f, 1f, 0.6f);

            for (int i = 0; i < polygon.Count; i++)
            {
                int next = (i + 1) % polygon.Count;

                buffer.DrawLine(
                    outlineColor,               // outlineColor (line color)
                    outlineColor,               // fillColor = gleiche Farbe für solide Linie
                    0f,                         // outlineWidth (no extra outline on outline)
                    OverlayRenderSystem.StyleFlags.Projected,  // terrain-projected!
                    new Line3.Segment(polygon[i], polygon[next]),
                    NATIVE_OUTLINE_WIDTH,       // width of the line
                    new float2(0f, 0f)          // roundness (square ends)
                );
            }
        }
    }

    // V412.4: GetStripeParams moved to DepotZoneRenderHelper

    /// <summary>
    /// V402.7.2: Draw diagonal 45° stripes with dynamic LOD + anti-flicker.
    /// - Spacing: 20m (nah) → 100m (fern) — min 20m prevents moiré flickering
    /// - Width: 3m (nah) → 14m (fern)
    /// - Opacity: 0.5 (nah, subtle) → 0.85 (fern, prominent for overview)
    /// Uses pooled m_StripeIntersections list — zero GC after warmup.
    /// </summary>
    private void DrawZoneStripes(OverlayRenderSystem.Buffer buffer)
    {
        for (int z = 0; z < m_PolygonPool.Count; z++)
        {
            var polygon = m_PolygonPool[z];
            if (polygon == null || polygon.Count < 3) continue;

            // V402.7.1: Compute polygon centroid for dynamic LOD
            float3 centroid = float3.zero;
            for (int i = 0; i < polygon.Count; i++)
                centroid += polygon[i];
            centroid /= polygon.Count;

            // V402.7.2: Dynamische Parameter mit Anti-Flicker + inverser Opazität
            var (stripeSpacing, stripeWidth, stripeOpacity) = DepotZoneRenderHelper.GetStripeParams(m_CameraUpdateSystem.position, centroid);

            Color fillColor = (z < m_FillColorPool.Count) ? m_FillColorPool[z] : new Color(0.3f, 0.7f, 1f, 0.3f);
            // V402.7.4: Absolute Opazität — nicht mit fillColor.a multiplizieren (wäre zu schwach!)
            Color stripeColor = new Color(fillColor.r, fillColor.g, fillColor.b, stripeOpacity);

            // V412.5: Delegate to shared helper
            DepotZoneRenderHelper.DrawStripesForPolygon(buffer, polygon, stripeColor, stripeSpacing, stripeWidth, m_StripeIntersections);
        }
    }

    /// <summary>
    /// V401.88: Collect zone polygon data from ECS into pooled lists.
    /// Zero-allocation after pool warmup (lists are reused, not reallocated).
    /// </summary>
    private void CollectZoneData()
    {
        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);
        int zoneCount = zones.Length;

        // Ensure pool has enough lists
        EnsurePoolCapacity(zoneCount);

        // Reset used count
        m_FillColorPool.Clear();
        m_OutlineColorPool.Clear();

        int usedPolygons = 0;

        for (int i = 0; i < zoneCount; i++)
        {
            Entity zoneEntity = zones[i];

            if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity))
                continue;

            var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);

            // Only render active zones
            if (!zoneData.m_IsActive)
                continue;

            // Get polygon points
            if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity))
                continue;

            var pointBuffer = EntityManager.GetBuffer<DepotZonePoint>(zoneEntity);
            if (pointBuffer.Length < 3)
                continue;

            // Get or create pooled list
            List<float3> polygon = GetPooledList(usedPolygons);
            polygon.Clear();

            for (int j = 0; j < pointBuffer.Length; j++)
            {
                polygon.Add(pointBuffer[j].m_Position);
            }

            m_FillColorPool.Add(zoneData.GetFillColor());
            m_OutlineColorPool.Add(zoneData.GetOutlineColor());

            usedPolygons++;
        }

        // V402.7.3: Track high water mark FIRST, then trim only excess beyond it
        // This keeps pre-allocated lists for reuse when zones are recreated
        if (usedPolygons > m_PoolHighWaterMark)
        {
            m_PoolHighWaterMark = usedPolygons;
        }

        // V402.7.3: Only trim if pool exceeds high water mark (not just current usage)
        // Prevents re-allocation when user deletes then recreates zones
        if (m_PolygonPool.Count > m_PoolHighWaterMark)
        {
            m_PolygonPool.RemoveRange(m_PoolHighWaterMark, m_PolygonPool.Count - m_PoolHighWaterMark);
        }
    }

    /// <summary>
    /// V401.88: Ensure pool has enough pre-allocated lists.
    /// </summary>
    private void EnsurePoolCapacity(int needed)
    {
        while (m_PolygonPool.Count < needed)
        {
            m_PolygonPool.Add(new List<float3>(20));
        }
    }

    /// <summary>
    /// V401.88: Get a pooled list at index, creating if needed.
    /// </summary>
    private List<float3> GetPooledList(int index)
    {
        if (index < m_PolygonPool.Count)
            return m_PolygonPool[index];

        var newList = new List<float3>(20);
        m_PolygonPool.Add(newList);
        return newList;
    }

    /// <summary>
    /// V401.88: Return all lists to pool (clear but don't deallocate).
    /// </summary>
    private void ReturnAllToPool()
    {
        for (int i = 0; i < m_PolygonPool.Count; i++)
        {
            m_PolygonPool[i].Clear();
        }
        m_FillColorPool.Clear();
        m_OutlineColorPool.Clear();
    }

    protected override void OnDestroy()
    {
        m_PolygonPool.Clear();
        m_FillColorPool.Clear();
        m_OutlineColorPool.Clear();
        m_StripeIntersections.Clear();  // V402.5
        base.OnDestroy();
    }
}
