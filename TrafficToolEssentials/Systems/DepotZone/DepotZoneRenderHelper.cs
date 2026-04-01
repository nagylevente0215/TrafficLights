using System.Collections.Generic;
using Colossal.Mathematics;  // Line3.Segment
using Game.Rendering;        // OverlayRenderSystem
using Unity.Mathematics;
using UnityEngine;           // Color, Mathf

namespace C2VM.TrafficToolEssentials.Systems.DepotZone
{
    /// <summary>
    /// V412.4: Shared rendering utilities for Depot Zone visualization.
    /// Extracted from DepotZoneOverlaySystem and DepotZoneToolSystem to avoid duplication.
    /// </summary>
    internal static class DepotZoneRenderHelper
    {
        // LOD distance thresholds (camera distance in meters)
        // V402.7.4: Quantisiert für Anti-Flicker
        public static readonly float[] LOD_DISTANCES = { 200f, 500f, 1000f, 2000f };

        // Stripe spacing per LOD level (larger = fewer stripes = better perf)
        // Spacing >= 20m verhindert Moiré-Flackern
        public static readonly float[] LOD_SPACINGS  = { 20f,  40f,  60f,   100f  };

        // Stripe width per LOD level
        public static readonly float[] LOD_WIDTHS    = { 3f,   5f,   8f,    12f   };

        // Stripe opacity per LOD level (inverse: further = MORE opaque for visibility)
        public static readonly float[] LOD_OPACITIES = { 0.45f, 0.55f, 0.65f, 0.75f };

        /// <summary>
        /// Get stripe rendering parameters based on camera position and polygon center.
        /// V402.7.4: Quantisiert — finde die passende LOD-Stufe
        /// - Spacing >= 20m verhindert Moiré-Flackern
        /// </summary>
        /// <param name="cameraPosition">Current camera position (from CameraUpdateSystem)</param>
        /// <param name="polygonCenter">Center/centroid of the zone polygon</param>
        /// <returns>Tuple of (spacing, width, opacity)</returns>
        public static (float spacing, float width, float opacity) GetStripeParams(float3 cameraPosition, float3 polygonCenter)
        {
            float dist = math.distance(cameraPosition, polygonCenter);

            // V402.7.4: Quantisiert — finde die passende LOD-Stufe
            int level = LOD_DISTANCES.Length - 1; // Default: gröbste Stufe
            for (int i = 0; i < LOD_DISTANCES.Length; i++)
            {
                if (dist < LOD_DISTANCES[i])
                {
                    level = i;
                    break;
                }
            }

            return (LOD_SPACINGS[level], LOD_WIDTHS[level], LOD_OPACITIES[level]);
        }

        /// <summary>
        /// V412.5: Draw diagonal stripes inside a polygon using scanline algorithm.
        /// Extracted from DepotZoneOverlaySystem and DepotZoneToolSystem.
        /// Uses diagonal scanlines (45° angle) for visual distinction from game grids.
        /// </summary>
        /// <param name="buffer">Overlay render buffer</param>
        /// <param name="polygon">Polygon vertices (minimum 3)</param>
        /// <param name="stripeColor">Color for the stripes (includes opacity)</param>
        /// <param name="stripeSpacing">Distance between stripes (LOD-dependent)</param>
        /// <param name="stripeWidth">Width of each stripe (LOD-dependent)</param>
        /// <param name="intersectionsBuffer">Reusable buffer for intersection points (avoids GC)</param>
        public static void DrawStripesForPolygon(
            OverlayRenderSystem.Buffer buffer,
            List<float3> polygon,
            Color stripeColor,
            float stripeSpacing,
            float stripeWidth,
            List<float> intersectionsBuffer)
        {
            if (polygon == null || polygon.Count < 3) return;

            // Bounding box in diagonal space: d = x + z (45° rotation)
            float minD = float.MaxValue;
            float maxD = float.MinValue;
            for (int i = 0; i < polygon.Count; i++)
            {
                float d = polygon[i].x + polygon[i].z;
                if (d < minD) minD = d;
                if (d > maxD) maxD = d;
            }

            // Snap start to stripe grid
            float startD = Mathf.Floor(minD / stripeSpacing) * stripeSpacing;

            // Sweep diagonal scanlines across the polygon
            for (float d = startD; d <= maxD; d += stripeSpacing)
            {
                intersectionsBuffer.Clear();

                // Find intersections of scanline (x + z = d) with each polygon edge
                for (int i = 0; i < polygon.Count; i++)
                {
                    int next = (i + 1) % polygon.Count;
                    float3 p0 = polygon[i];
                    float3 p1 = polygon[next];

                    float d0 = p0.x + p0.z;
                    float d1 = p1.x + p1.z;

                    // Edge crosses scanline? (strict on one side to avoid double-counting vertices)
                    if ((d0 <= d && d1 > d) || (d1 <= d && d0 > d))
                    {
                        float t = (d - d0) / (d1 - d0);
                        float3 intersect = p0 + t * (p1 - p0);
                        // Parameterize along perpendicular direction (x - z) for sorting
                        intersectionsBuffer.Add(intersect.x - intersect.z);
                    }
                }

                if (intersectionsBuffer.Count < 2) continue;

                // Sort intersections along the scanline
                intersectionsBuffer.Sort();

                // Draw line segments in pairs (even-odd rule: inside polygon)
                for (int i = 0; i < intersectionsBuffer.Count - 1; i += 2)
                {
                    float perp0 = intersectionsBuffer[i];
                    float perp1 = intersectionsBuffer[i + 1];

                    // Convert back to world coordinates:
                    // x + z = d, x - z = perp → x = (d + perp) / 2, z = (d - perp) / 2
                    float x0 = (d + perp0) * 0.5f;
                    float z0 = (d - perp0) * 0.5f;
                    float x1 = (d + perp1) * 0.5f;
                    float z1 = (d - perp1) * 0.5f;

                    buffer.DrawLine(
                        stripeColor,            // outlineColor
                        stripeColor,            // fillColor (solid stripe)
                        0f,                     // outlineWidth
                        OverlayRenderSystem.StyleFlags.Projected,  // terrain-projected!
                        new Line3.Segment(new float3(x0, 0f, z0), new float3(x1, 0f, z1)),
                        stripeWidth,
                        new float2(0f, 0f)      // roundness (square ends)
                    );
                }
            }
        }
    }
}
