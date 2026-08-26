using System;
using System.Collections.Generic;
using C2VM.TrafficToolEssentials.Components;  // V400.78: Für DepotZoneData, DepotZonePoint
using C2VM.TrafficToolEssentials.Systems.Overlay;
using Colossal.Mathematics;  // V402.6: Line3.Segment
using Colossal.Serialization.Entities;  // V418.88: For Purpose in OnGameLoadingComplete
using Game;
using Game.Common;
using Game.Net;
using Game.Prefabs;
using Game.Rendering;        // V402.6: OverlayRenderSystem
using Game.Tools;
using Unity.Collections;     // V402.6: Allocator
using Unity.Entities;
using Unity.Jobs;            // V402.6: JobHandle
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.InputSystem;

namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V400.70: Depot Zone Tool System.
/// Echtes ToolBaseSystem für Zone Drawing mit live Raycast.
/// V401.41: Added failure logging when zone creation fails (overlap rejection).
/// V401.42: Improved failure message specificity.
/// V401.45: Added m_LastZoneCreationFailed flag for frontend feedback on overlap rejection.
/// </summary>
public partial class DepotZoneToolSystem : ToolBaseSystem
{
    public override string toolID => "C2VM.TLE.DepotZoneTool";

    // V403: Edit-Modus für Zone-Bearbeitung
    private enum EditMode
    {
        None,            // Normales Viewing
        EditVertices,    // Vertices bearbeiten (aktiv nach Zone-Auswahl)
        DraggingVertex,  // Vertex wird gerade gezogen
    }

    // System references
    private DepotZoneSystem m_DepotZoneSystem;
    private RenderSystem m_RenderSystem;
    private DepotZoneOverlaySystem m_DepotZoneOverlaySystem;  // V400.80
    private EntityQuery m_ExistingZonesQuery;  // V400.78: Für existierende Zonen während Drawing

    // Drawing state
    private bool m_IsDrawingZone = false;
    private List<float3> m_ZonePoints = new List<float3>();
    private float3 m_CurrentMousePosition = float3.zero;
    private float m_LastClickTime = 0f;  // V400.82: Click debounce für Gaming-Mäuse
    // V400.84: Cache für Polygon-Daten (vermeidet Heap-Allocations pro Frame)
    private List<List<float3>> m_CachedZonePolygons = new List<List<float3>>();

    // V402.6: Für Streifen-Rendering
    private OverlayRenderSystem m_OverlayRenderSystem;
    // V402.6: Reusable list für Streifen-Intersections (keine GC Allocs)
    private List<float> m_StripeIntersections = new List<float>(16);

    // V403: Edit-State
    private EditMode m_EditMode = EditMode.None;
    private Entity m_EditingZoneEntity = Entity.Null;
    private int m_HoveredVertexIndex = -1;
    private int m_HoveredEdgeIndex = -1;
    private int m_DraggedVertexIndex = -1;
    private float3 m_DragStartPosition;
    // V426.98 (H-2): true wenn der gerade gezogene Vertex via InsertVertexOnEdge FRISCH eingefügt wurde
    // (InsertZoneVertex committet sofort ins ECS). Beim Abbrechen (ESC/Rechtsklick/StopZoneEditing) muss
    // ein solcher Vertex GELÖSCHT werden (Insert rückgängig) — beim Verschieben eines BESTEHENDEN Vertex
    // hingegen NUR die lokale Position reverten (sonst Datenverlust). Finalisiert wird der Insert erst
    // beim Maus-Loslassen (MoveZoneVertex).
    private bool m_DraggedVertexWasInserted = false;
    private List<float3> m_EditingZonePoints = new List<float3>();

    // Constants
    private const int MAX_ZONE_POINTS = 20;
    private const int MIN_ZONE_POINTS = 3;
    private const float CLOSE_POLYGON_DISTANCE = 10f;
    private const float MIN_POINT_DISTANCE = 3f;
    private const float POSITION_EPSILON_SQ = 0.0001f;  // V400.79: Für Float-Vergleiche
    private const float CLICK_DEBOUNCE_TIME = 0.08f;  // V400.82: 80ms Debounce für Gaming-Mäuse

    // V403: Edit-Modus Konstanten
    private const float VERTEX_SNAP_RADIUS = 8f;    // Meter — Snap-Distanz für Vertices
    private const float EDGE_SNAP_RADIUS = 5f;      // Meter — Snap-Distanz für Kanten
    private const int MIN_ZONE_POINTS_EDIT = 3;      // Minimum Punkte nach Löschen

    // Colors (Teal für Depot Zones)
    private static readonly Color ZONE_LINE_COLOR = new Color(0f, 0.71f, 0.71f, 1.0f);
    private static readonly Color ZONE_FILL_COLOR = new Color(0f, 0.71f, 0.71f, 0.15f);
    private static readonly Color ZONE_CURSOR_COLOR = new Color(1f, 1f, 1f, 0.9f);
    private static readonly Color ZONE_START_COLOR = new Color(0.2f, 0.9f, 0.4f, 1.0f);
    private static readonly Color ZONE_CLOSE_HIGHLIGHT = new Color(0.2f, 1f, 0.5f, 1.0f);
    private static readonly Color ZONE_POINT_COLOR = new Color(1f, 1f, 1f, 0.85f);

    // V400.80: Graue Farben für existierende Zonen während Drawing
    private static readonly Color EXISTING_ZONE_FILL_COLOR = new Color(0.3f, 0.3f, 0.35f, 0.12f);
    private static readonly Color EXISTING_ZONE_OUTLINE_COLOR = new Color(0.4f, 0.4f, 0.45f, 0.5f);

    // V403: Edit-Modus Farben
    private static readonly Color EDIT_VERTEX_NORMAL = new Color(1f, 1f, 1f, 0.9f);     // Weiß normal
    private static readonly Color EDIT_VERTEX_HOVERED = new Color(1f, 1f, 0f, 1f);      // Gelb hovered
    private static readonly Color EDIT_VERTEX_DRAGGING = new Color(0f, 1f, 0f, 1f);     // Grün beim Drag
    private static readonly Color EDIT_EDGE_HOVERED = new Color(1f, 1f, 0f, 0.9f);      // Gelb Kante hovered
    private static readonly Color EDIT_INSERT_PREVIEW = new Color(0f, 1f, 1f, 0.8f);    // Cyan Insert-Preview

    // V412.4: LOD arrays moved to DepotZoneRenderHelper
    private CameraUpdateSystem m_CameraUpdateSystem;  // V402.7: LOD für Streifen

    // Public Interface (WICHTIG: Namen beibehalten für UI Bindings!)
    public bool IsDrawingZone => m_IsDrawingZone;

    // V403: Edit-Modus Public Interface
    public bool IsEditingZone => m_EditMode != EditMode.None;
    public Entity EditingZoneEntity => m_EditingZoneEntity;
    public int ZonePointCount => m_ZonePoints.Count;
    public int MaxZonePoints => MAX_ZONE_POINTS;
    public int MinZonePoints => MIN_ZONE_POINTS;
    public float3 CurrentMousePosition => m_CurrentMousePosition;

    // V401.45: Track zone creation failure for frontend feedback
    private bool m_LastZoneCreationFailed = false;
    public bool LastZoneCreationFailed => m_LastZoneCreationFailed;

    protected override void OnCreate()
    {
        base.OnCreate();

        m_DepotZoneSystem = World.GetOrCreateSystemManaged<DepotZoneSystem>();
        m_RenderSystem = World.GetOrCreateSystemManaged<RenderSystem>();
        m_DepotZoneOverlaySystem = World.GetOrCreateSystemManaged<DepotZoneOverlaySystem>();  // V400.80
        m_OverlayRenderSystem = World.GetOrCreateSystemManaged<OverlayRenderSystem>();  // V402.6
        m_CameraUpdateSystem = World.GetOrCreateSystemManaged<CameraUpdateSystem>();   // V402.7

        // V402.1.1: Query für existierende Zonen — MUSS Deleted/Temp excluden wie OverlaySystem!
        // Ohne diese Excludes werden gelöschte/temporäre Zonen während Drawing gerendert.
        m_ExistingZonesQuery = GetEntityQuery(
            ComponentType.ReadOnly<DepotZoneData>(),
            ComponentType.Exclude<Deleted>(),
            ComponentType.Exclude<Temp>()
        );

        Mod.LogDebug("[DepotZoneToolSystem] Created (ToolBaseSystem)");
    }

    protected override void OnStartRunning()
    {
        base.OnStartRunning();

        // WICHTIG: Actions aktivieren!
        applyAction.shouldBeEnabled = true;
        secondaryApplyAction.shouldBeEnabled = true;

        Mod.LogDebug("[DepotZoneToolSystem] Started running");
    }

    protected override void OnStopRunning()
    {
        base.OnStopRunning();

        // WICHTIG: Auch Drawing-State zurücksetzen!
        // (wird aufgerufen wenn User zu anderem Tool wechselt)
        m_IsDrawingZone = false;
        m_ZonePoints.Clear();

        // V403 KRITISCH: Edit-State zurücksetzen!
        m_EditMode = EditMode.None;
        m_EditingZoneEntity = Entity.Null;
        m_HoveredVertexIndex = -1;
        m_HoveredEdgeIndex = -1;
        m_DraggedVertexIndex = -1;
        m_EditingZonePoints.Clear();

        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();

        // V409: Overlay-Aktivierung entfernt — wird jetzt zentral über UISystem.UpdateOverlayVisibility() gesteuert

        // V402.1.1: Cached Polygons leeren (Memory Hygiene)
        m_CachedZonePolygons?.Clear();

        Mod.LogDebug("[DepotZoneToolSystem] Stopped running, edit+overlay reset");
    }

    /// <summary>
    /// V418.88: Reset ALL editing state when a different savegame is loaded.
    /// Must reset everything manually because OnStopRunning() is only called
    /// if the system was previously enabled.
    /// </summary>
    protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        // Drawing state
        m_IsDrawingZone = false;
        m_ZonePoints.Clear();

        // Edit state (same as OnStopRunning)
        m_EditMode = EditMode.None;
        m_EditingZoneEntity = Entity.Null;
        m_HoveredVertexIndex = -1;
        m_HoveredEdgeIndex = -1;
        m_DraggedVertexIndex = -1;
        m_EditingZonePoints.Clear();

        // Render cleanup (with null-checks)
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();

        Enabled = false;

        Mod.LogDebug($"[DepotZoneTool] V418.88: State reset for savegame load (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)
    }

    protected override void OnDestroy()
    {
        m_ZonePoints?.Clear();
        m_ZonePoints = null;

        // V403: Edit-State aufräumen
        m_EditingZonePoints?.Clear();
        m_EditingZonePoints = null;

        // V401.93: Cleanup cached polygons
        if (m_CachedZonePolygons != null)
        {
            foreach (var poly in m_CachedZonePolygons)
                poly?.Clear();
            m_CachedZonePolygons.Clear();
            m_CachedZonePolygons = null;
        }

        // V402.6: Stripe cleanup
        m_StripeIntersections?.Clear();
        m_StripeIntersections = null;

        m_DepotZoneSystem = null;
        m_RenderSystem = null;

        base.OnDestroy();
    }

    protected override JobHandle OnUpdate(JobHandle inputDeps)
    {
        // WICHTIG: base.OnUpdate aufrufen!
        var result = base.OnUpdate(inputDeps);

        // Actions aktivieren (auch in OnUpdate nötig!)
        applyAction.shouldBeEnabled = true;
        secondaryApplyAction.shouldBeEnabled = true;

        if (m_IsDrawingZone)
        {
            UpdateZoneDrawing();
        }
        else if (m_EditMode != EditMode.None)
        {
            UpdateZoneEditing();
        }

        return result;
    }

    // === TOOLBASESYSTEM OVERRIDES ===

    public override void InitializeRaycast()
    {
        base.InitializeRaycast();

        // Zone Drawing: Terrain hits
        m_ToolRaycastSystem.typeMask = TypeMask.Terrain;
        m_ToolRaycastSystem.raycastFlags = RaycastFlags.Outside;
        m_ToolRaycastSystem.collisionMask = CollisionMask.OnGround | CollisionMask.Overground;
        m_ToolRaycastSystem.netLayerMask = Layer.None;
    }

    public override PrefabBase GetPrefab() => null;
    public override bool TrySetPrefab(PrefabBase prefab) => false;

    // === PUBLIC METHODS (für UI Bindings) ===

    public void StartZoneDrawing()
    {
        // V402.6: Keine Pending-Logik mehr nötig — direkt starten
        StartZoneDrawingInternal();
    }

    /// <summary>
    /// V402.6: Interne Methode — wird von StartZoneDrawing() aufgerufen.
    /// </summary>
    private void StartZoneDrawingInternal()
    {
        m_IsDrawingZone = true;
        m_ZonePoints.Clear();
        m_CurrentMousePosition = float3.zero;
        m_LastClickTime = 0f;  // V400.82: Debounce zurücksetzen
        m_LastZoneCreationFailed = false;  // V401.45: Clear failure flag on new drawing

        // V402.2: Existierende Zonen mit anderen Farben rendern
        // Dank V402.1.1 ist das jetzt ein schneller Color-Only-Update!
        if (m_RenderSystem != null)
        {
            RenderExistingZonesTransparent();  // Sammelt Polygone und baut Mesh
        }

        // Tool aktivieren
        if (m_ToolSystem.activeTool != this)
        {
            m_ToolSystem.activeTool = this;
        }

        // V400.80: DepotZoneOverlaySystem deaktivieren während Drawing
        if (m_DepotZoneOverlaySystem != null)
        {
            m_DepotZoneOverlaySystem.Enabled = false;
        }

        Mod.LogDebug("[DepotZoneToolSystem] Drawing started");
    }

    public void CancelZoneDrawing()
    {
        m_IsDrawingZone = false;
        m_ZonePoints.Clear();
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();
        // V400.84: Gecachtes Polygon-Cache leeren
        m_CachedZonePolygons.Clear();

        // Tool deaktivieren
        if (m_ToolSystem.activeTool == this)
        {
            m_ToolSystem.activeTool = m_DefaultToolSystem;
        }

        // V409: Overlay-Aktivierung entfernt — wird jetzt zentral über UISystem.UpdateOverlayVisibility() gesteuert

        Mod.LogDebug("[DepotZoneToolSystem] Drawing cancelled");
    }

    // === PRIVATE METHODS ===

    private void UpdateZoneDrawing()
    {
        // V401.12: Guard against destroyed RenderSystem
        if (m_RenderSystem == null)
        {
            m_IsDrawingZone = false;
            return;
        }

        // LIVE Raycast Position (funktioniert weil wir activeTool sind!)
        ControlPoint controlPoint;
        if (GetRaycastResult(out controlPoint))
        {
            m_CurrentMousePosition = controlPoint.m_Position;
        }

        // Check if near start point
        bool isNearStart = false;
        if (m_ZonePoints.Count >= MIN_ZONE_POINTS && math.lengthsq(m_CurrentMousePosition) > POSITION_EPSILON_SQ)
        {
            float distToFirst = math.distance(m_CurrentMousePosition, m_ZonePoints[0]);
            isNearStart = distToFirst < CLOSE_POLYGON_DISTANCE;
        }

        // V400.72: Cursor-Snap to start point
        if (isNearStart)
        {
            m_CurrentMousePosition = m_ZonePoints[0];
        }

        // Render preview
        m_RenderSystem.ClearLineMesh();

        // V402.6: Existierende Zonen mit Streifen zeichnen (wie OverlaySystem)
        DrawExistingZonesWithStripes();

        // Cursor point
        if (math.lengthsq(m_CurrentMousePosition) > POSITION_EPSILON_SQ)
        {
            Color cursorColor = isNearStart ? ZONE_CLOSE_HIGHLIGHT : ZONE_CURSOR_COLOR;
            float cursorSize = isNearStart ? 4f : 2.5f;
            m_RenderSystem.AddCircleMarker(m_CurrentMousePosition, cursorSize, cursorColor);
        }

        if (m_ZonePoints.Count > 0)
        {
            // Start point
            Color startColor = isNearStart ? ZONE_CLOSE_HIGHLIGHT : ZONE_START_COLOR;
            m_RenderSystem.AddCircleMarker(m_ZonePoints[0], 4f, startColor);

            // All other points
            for (int i = 1; i < m_ZonePoints.Count; i++)
            {
                m_RenderSystem.AddCircleMarker(m_ZonePoints[i], 2f, ZONE_POINT_COLOR);
            }

            // Polygon with preview
            m_RenderSystem.AddPolygonPreview(
                m_ZonePoints,
                m_CurrentMousePosition,
                ZONE_LINE_COLOR,
                ZONE_FILL_COLOR,
                3f
            );
        }

        m_RenderSystem.BuildLineMesh();

        // === INPUT HANDLING ===

        // Left click: Add point or close polygon
        if (applyAction.WasReleasedThisFrame())
        {
            HandleZoneClick();
        }

        // Right click: Undo last point or cancel
        if (secondaryApplyAction.WasReleasedThisFrame())
        {
            if (m_ZonePoints.Count > 0)
            {
                m_ZonePoints.RemoveAt(m_ZonePoints.Count - 1);
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneToolSystem] Undo - points remaining: {m_ZonePoints.Count}"); // V426.115: Guards gegen String-Interpolation GC-Druck
            }
            else
            {
                CancelZoneDrawing();
            }
        }

        // ESC: Cancel completely
        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
        {
            CancelZoneDrawing();
        }
    }

    private void HandleZoneClick()
    {
        // V400.82: Click debounce — Gaming-Mäuse können bei einem Klick
        // mehrere Events in <1ms feuern, was zu Doppel-Punkten führt
        float currentTime = UnityEngine.Time.realtimeSinceStartup;
        if (currentTime - m_LastClickTime < CLICK_DEBOUNCE_TIME)
        {
            return;
        }
        m_LastClickTime = currentTime;

        if (math.lengthsq(m_CurrentMousePosition) <= POSITION_EPSILON_SQ)
        {
            Mod.LogWarn("[DepotZoneToolSystem] Click ignored - no valid position");
            return;
        }

        float3 position = m_CurrentMousePosition;

        // Check if clicking near first point to close polygon
        if (m_ZonePoints.Count >= MIN_ZONE_POINTS)
        {
            float distToFirst = math.distance(position, m_ZonePoints[0]);
            if (distToFirst < CLOSE_POLYGON_DISTANCE)
            {
                FinishZoneDrawing();
                return;
            }
        }

        // Minimum distance to last point
        if (m_ZonePoints.Count > 0)
        {
            float distToLast = math.distance(position, m_ZonePoints[m_ZonePoints.Count - 1]);
            if (distToLast < MIN_POINT_DISTANCE)
            {
                return; // Too close
            }
        }

        // Check max points
        if (m_ZonePoints.Count >= MAX_ZONE_POINTS)
        {
            return;
        }

        // Check for self-intersection
        if (m_ZonePoints.Count >= 2 && WouldCauseSelfIntersection(position))
        {
            return;
        }

        // Add point
        m_ZonePoints.Add(position);
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneToolSystem] Point {m_ZonePoints.Count} added"); // V426.115
    }

    private void FinishZoneDrawing()
    {
        if (m_ZonePoints.Count < MIN_ZONE_POINTS) return;

        var zoneEntity = m_DepotZoneSystem.CreateZone(m_ZonePoints);
        if (zoneEntity != Entity.Null)
        {
            m_LastZoneCreationFailed = false;  // V401.45: Clear failure flag
            Mod.LogDebug($"[DepotZoneToolSystem] V400.70: Zone created ({zoneEntity.Index})"); // V442.41: DEBUG (Doppel zu DepotZoneSystem "Created zone")
        }
        else
        {
            m_LastZoneCreationFailed = true;  // V401.45: Set failure flag for frontend
            // V401.42: Zone creation failed — overlaps with existing zone
            Mod.LogWarn($"[DepotZoneToolSystem] V401.42: Zone creation FAILED - overlaps with existing zone!");
        }

        // Cleanup and deactivate
        m_IsDrawingZone = false;
        m_ZonePoints.Clear();
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();
        // V400.84: Gecachtes Polygon-Cache leeren
        m_CachedZonePolygons.Clear();

        // V409: Overlay-Aktivierung entfernt — wird jetzt zentral über UISystem.UpdateOverlayVisibility() gesteuert

        // Zurück zum Default Tool
        if (m_ToolSystem.activeTool == this)
        {
            m_ToolSystem.activeTool = m_DefaultToolSystem;
        }
    }

    private bool WouldCauseSelfIntersection(float3 newPoint)
    {
        if (m_ZonePoints.Count < 2) return false;

        float3 lastPoint = m_ZonePoints[m_ZonePoints.Count - 1];

        for (int i = 0; i < m_ZonePoints.Count - 2; i++)
        {
            if (DoLinesIntersect(lastPoint, newPoint, m_ZonePoints[i], m_ZonePoints[i + 1]))
                return true;
        }

        if (m_ZonePoints.Count >= 3)
        {
            for (int i = 1; i < m_ZonePoints.Count - 1; i++)
            {
                if (DoLinesIntersect(newPoint, m_ZonePoints[0], m_ZonePoints[i], m_ZonePoints[i + 1]))
                    return true;
            }
        }

        return false;
    }

    private bool DoLinesIntersect(float3 p1, float3 p2, float3 p3, float3 p4)
    {
        float d = (p2.x - p1.x) * (p4.z - p3.z) - (p2.z - p1.z) * (p4.x - p3.x);
        if (math.abs(d) < 0.0001f) return false;

        float t = ((p3.x - p1.x) * (p4.z - p3.z) - (p3.z - p1.z) * (p4.x - p3.x)) / d;
        float u = -((p2.x - p1.x) * (p3.z - p1.z) - (p2.z - p1.z) * (p3.x - p1.x)) / d;

        return t > 0.01f && t < 0.99f && u > 0.01f && u < 0.99f;
    }

    /// <summary>
    /// V402.6: Sammelt Polygon-Daten für existierende Zonen.
    /// Streifen werden in DrawExistingZonesWithStripes() gezeichnet.
    /// </summary>
    private void RenderExistingZonesTransparent()
    {
        m_CachedZonePolygons.Clear();

        if (m_ExistingZonesQuery.IsEmpty)
            return;

        using var zones = m_ExistingZonesQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < zones.Length; i++)
        {
            Entity zoneEntity = zones[i];

            if (!EntityManager.HasComponent<DepotZoneData>(zoneEntity))
                continue;

            var zoneData = EntityManager.GetComponentData<DepotZoneData>(zoneEntity);

            if (!zoneData.m_IsActive)
                continue;

            var points = m_DepotZoneSystem.GetZonePolygonPoints(zoneEntity);
            if (points == null || points.Count < 3)
                continue;

            m_CachedZonePolygons.Add(new List<float3>(points));
        }

        // V402.6: Keine Tessellation mehr — Streifen werden in DrawExistingZonesWithStripes() gezeichnet
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneToolSystem] V402.6: Collected {m_CachedZonePolygons.Count} zone polygons"); // V426.115
    }

    // V412.4: GetStripeParams moved to DepotZoneRenderHelper

    /// <summary>
    /// V402.7: Zeichnet existierende Zonen mit LOD-Streifen während Drawing-Modus.
    /// Verwendet natives OverlayRenderSystem wie DepotZoneOverlaySystem.
    /// </summary>
    private void DrawExistingZonesWithStripes()
    {
        if (m_OverlayRenderSystem == null || m_CachedZonePolygons == null || m_CachedZonePolygons.Count == 0)
            return;

        var buffer = m_OverlayRenderSystem.GetBuffer(out JobHandle dependencies);
        dependencies.Complete();

        for (int z = 0; z < m_CachedZonePolygons.Count; z++)
        {
            var polygon = m_CachedZonePolygons[z];
            if (polygon == null || polygon.Count < 3) continue;

            // V402.7.1: Compute centroid for dynamic LOD
            float3 centroid = float3.zero;
            for (int i = 0; i < polygon.Count; i++)
                centroid += polygon[i];
            centroid /= polygon.Count;

            // V402.7.2: Dynamische Parameter mit Anti-Flicker + inverser Opazität
            var (stripeSpacing, stripeWidth, stripeOpacity) = DepotZoneRenderHelper.GetStripeParams(m_CameraUpdateSystem.position, centroid);

            // V402.7.4: Absolute Opazität — nicht mit EXISTING_ZONE_FILL_COLOR.a (=0.12) multiplizieren!
            Color stripeColor = new Color(EXISTING_ZONE_FILL_COLOR.r, EXISTING_ZONE_FILL_COLOR.g,
                                            EXISTING_ZONE_FILL_COLOR.b, stripeOpacity);
            Color outlineColor = EXISTING_ZONE_OUTLINE_COLOR;

            // V402.7.1: Streifen werden IMMER gezeichnet
            DepotZoneRenderHelper.DrawStripesForPolygon(buffer, polygon, stripeColor, stripeSpacing, stripeWidth, m_StripeIntersections);

            // Umrandung zeichnen (immer, unabhängig von LOD)
            for (int i = 0; i < polygon.Count; i++)
            {
                int next = (i + 1) % polygon.Count;
                buffer.DrawLine(
                    outlineColor, outlineColor, 0f,
                    OverlayRenderSystem.StyleFlags.Projected,
                    new Line3.Segment(polygon[i], polygon[next]),
                    2f,  // Etwas dünner als normale Zonen
                    new float2(0f, 0f)
                );
            }
        }
    }

    // =========================================================================
    // V403: ZONE EDITING
    // =========================================================================

    /// <summary>
    /// V403: Start editing a specific zone's vertices on the map.
    /// </summary>
    public void StartZoneEditing(Entity zoneEntity)
    {
        if (zoneEntity == Entity.Null) return;
        if (!EntityManager.Exists(zoneEntity)) return;  // V403.1: Exists-Check
        if (!EntityManager.HasBuffer<DepotZonePoint>(zoneEntity)) return;

        // Vorheriges Drawing/Editing abbrechen
        if (m_IsDrawingZone) CancelZoneDrawing();
        // V403.4: Vorheriges Editing sauber beenden (Reset aller States)
        if (m_EditMode != EditMode.None) StopZoneEditing();

        m_EditingZoneEntity = zoneEntity;
        m_EditMode = EditMode.EditVertices;
        m_HoveredVertexIndex = -1;
        m_HoveredEdgeIndex = -1;
        m_DraggedVertexIndex = -1;

        // Zone-Punkte cachen
        RefreshEditingZonePoints();

        // Tool aktivieren
        if (m_ToolSystem.activeTool != this)
        {
            m_ToolSystem.activeTool = this;
        }

        // Overlay pausieren
        if (m_DepotZoneOverlaySystem != null)
            m_DepotZoneOverlaySystem.Enabled = false;

        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[DepotZoneToolSystem] Started editing zone {zoneEntity.Index}"); // V426.115

        // V411b: Sofortiges Rendering ohne auf Raycast zu warten
        if (m_EditingZonePoints.Count >= 3)
        {
            float3 centroid = DepotZoneSystem.CalculateCentroid(m_EditingZonePoints);
            RenderEditingZone(centroid);
        }
    }

    /// <summary>
    /// V403: Stop zone editing and return to normal mode.
    /// </summary>
    public void StopZoneEditing()
    {
        // V403: Falls während Drag abgebrochen → Änderungen verwerfen
        if (m_DraggedVertexIndex >= 0)
        {
            Mod.LogDebug("[DepotZoneToolSystem] V403: Drag cancelled, changes discarded");
            // V426.98 (H-2): Ein frisch via InsertVertexOnEdge eingefügter, nie finalisierter Vertex muss
            // auch hier (Panel schließen / Zonenwechsel) entfernt werden, sonst bliebe er im Polygon hängen.
            // VOR dem Nullen von m_EditingZoneEntity. DeleteZoneVertex ist geguarded (no-op bei ungültiger
            // Entity, die in diesem Pfad vorkommen kann — z.B. Stop wegen zerstörter Entity).
            if (m_DraggedVertexWasInserted)
                m_DepotZoneSystem.DeleteZoneVertex(m_EditingZoneEntity, m_DraggedVertexIndex);
        }

        m_EditMode = EditMode.None;
        m_EditingZoneEntity = Entity.Null;
        m_HoveredVertexIndex = -1;
        m_HoveredEdgeIndex = -1;
        m_DraggedVertexIndex = -1;
        m_DraggedVertexWasInserted = false; // V426.98 (H-2)
        m_EditingZonePoints.Clear();  // NICHT auf null setzen, wird wiederverwendet!

        // V409: Overlay-Aktivierung entfernt — wird jetzt zentral über UISystem.UpdateOverlayVisibility() gesteuert

        // Tool deaktivieren
        if (m_ToolSystem.activeTool == this)
        {
            m_ToolSystem.activeTool = m_DefaultToolSystem;
        }

        Mod.LogDebug("[DepotZoneToolSystem] Stopped editing");
    }

    private void RefreshEditingZonePoints()
    {
        m_EditingZonePoints.Clear();
        if (m_EditingZoneEntity == Entity.Null) return;

        var points = m_DepotZoneSystem.GetZonePolygonPointsCopy(m_EditingZoneEntity);
        if (points != null)
            m_EditingZonePoints.AddRange(points);
    }

    // === V403: UPDATE LOGIK ===

    private void UpdateZoneEditing()
    {
        if (m_EditMode == EditMode.None) return;

        // V403 KRITISCH: Entity-Validierung JEDES FRAME!
        if (m_EditingZoneEntity == Entity.Null ||
            !EntityManager.Exists(m_EditingZoneEntity) ||
            !EntityManager.HasBuffer<DepotZonePoint>(m_EditingZoneEntity))
        {
            Mod.LogWarn("[DepotZoneToolSystem] V403: Editing zone no longer valid, stopping edit");
            StopZoneEditing();
            return;
        }

        // Raycast zur aktuellen Mausposition
        ControlPoint controlPoint;
        float3 mousePos;

        if (GetRaycastResult(out controlPoint))
        {
            mousePos = controlPoint.m_Position;
        }
        else
        {
            // V411b: Kein Raycast verfügbar — trotzdem rendern mit Centroid
            // Aber KEINE Input-Verarbeitung ohne gültige Mausposition
            if (m_EditingZonePoints.Count >= 3)
            {
                float3 centroid = DepotZoneSystem.CalculateCentroid(m_EditingZonePoints);
                RenderEditingZone(centroid);
            }
            return;
        }

        // V404 DEBUG: Log state every few frames (only when debug enabled)
        if (Mod.IsDebugLoggingEnabled && UnityEngine.Time.frameCount % 60 == 0)
        {
            Mod.LogDebug($"[V404] UpdateZoneEditing: mode={m_EditMode}, " +
                        $"hoverV={m_HoveredVertexIndex}, hoverE={m_HoveredEdgeIndex}, " +
                        $"dragIdx={m_DraggedVertexIndex}, points={m_EditingZonePoints.Count}");
        }

        switch (m_EditMode)
        {
            case EditMode.EditVertices:
                UpdateHoverDetection(mousePos);
                HandleEditInput(mousePos);
                break;

            case EditMode.DraggingVertex:
                UpdateVertexDrag(mousePos);
                break;
        }

        // Rendering
        RenderEditingZone(mousePos);
    }

    private void UpdateHoverDetection(float3 mousePos)
    {
        m_HoveredVertexIndex = -1;
        m_HoveredEdgeIndex = -1;

        if (m_EditingZonePoints.Count == 0) return;

        // 1. Prüfe Vertices (höhere Priorität als Edges)
        float closestVertexDist = float.MaxValue;
        for (int i = 0; i < m_EditingZonePoints.Count; i++)
        {
            float dist = math.distance(mousePos.xz, m_EditingZonePoints[i].xz);  // V412.6: XZ-only für Terrain-Unabhängigkeit
            if (dist < VERTEX_SNAP_RADIUS && dist < closestVertexDist)
            {
                closestVertexDist = dist;
                m_HoveredVertexIndex = i;
            }
        }

        // 2. Wenn kein Vertex, prüfe Edges
        if (m_HoveredVertexIndex == -1)
        {
            float closestEdgeDist = float.MaxValue;
            for (int i = 0; i < m_EditingZonePoints.Count; i++)
            {
                int next = (i + 1) % m_EditingZonePoints.Count;
                float dist = DistanceToLineSegment(mousePos, m_EditingZonePoints[i], m_EditingZonePoints[next]);
                if (dist < EDGE_SNAP_RADIUS && dist < closestEdgeDist)
                {
                    closestEdgeDist = dist;
                    m_HoveredEdgeIndex = i;
                }
            }
        }
    }

    private void HandleEditInput(float3 mousePos)
    {
        // V404 DEBUG: Log Input State
        bool leftClick = applyAction.WasPressedThisFrame();
        bool rightClick = secondaryApplyAction.WasPressedThisFrame();

        if (leftClick || rightClick)
        {
            if (Mod.IsDebugLoggingEnabled)
                Mod.LogDebug($"[V404] HandleEditInput: left={leftClick}, right={rightClick}, hoverV={m_HoveredVertexIndex}, hoverE={m_HoveredEdgeIndex}");
        }

        // Left Click
        if (leftClick)
        {
            // V403.1: Bounds check vor Drag-Start
            if (m_HoveredVertexIndex >= 0 && m_HoveredVertexIndex < m_EditingZonePoints.Count)
            {
                // Start Vertex Drag
                m_EditMode = EditMode.DraggingVertex;
                m_DraggedVertexIndex = m_HoveredVertexIndex;
                m_DragStartPosition = m_EditingZonePoints[m_DraggedVertexIndex];
                m_DraggedVertexWasInserted = false; // V426.98 (H-2): bestehender Vertex → Cancel = Revert, NICHT löschen
                if (Mod.IsDebugLoggingEnabled)
                    Mod.LogDebug($"[V404] Started drag: vertex={m_DraggedVertexIndex}");
            }
            else if (m_HoveredEdgeIndex >= 0)
            {
                // Insert Vertex on Edge
                if (Mod.IsDebugLoggingEnabled)
                    Mod.LogDebug($"[V404] Inserting vertex on edge {m_HoveredEdgeIndex}");
                InsertVertexOnEdge(m_HoveredEdgeIndex, mousePos);
            }
            else
            {
                if (Mod.IsDebugLoggingEnabled)
                    Mod.LogDebug("[V404] Click ignored: no hover");
            }
        }

        // Right Click — Delete Vertex oder Cancel
        if (rightClick)
        {
            if (m_HoveredVertexIndex >= 0 && m_EditingZonePoints.Count > MIN_ZONE_POINTS_EDIT)
            {
                if (Mod.IsDebugLoggingEnabled)
                    Mod.LogDebug($"[V404] Deleting vertex {m_HoveredVertexIndex}");
                DeleteVertex(m_HoveredVertexIndex);
            }
            else
            {
                if (Mod.IsDebugLoggingEnabled)
                    Mod.LogDebug("[V404] Cancel via right-click");
                StopZoneEditing();
            }
        }

        // Escape — Cancel
        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true)
        {
            if (Mod.IsDebugLoggingEnabled)
                Mod.LogDebug("[V404] Cancel via ESC");
            StopZoneEditing();
        }
    }

    private void UpdateVertexDrag(float3 mousePos)
    {
        // V403.1: Vollständiger Bounds Check
        if (m_DraggedVertexIndex < 0 || m_DraggedVertexIndex >= m_EditingZonePoints.Count)
        {
            if (Mod.IsDebugLoggingEnabled)
                Mod.LogDebug($"[V404] UpdateVertexDrag: INVALID STATE dragIdx={m_DraggedVertexIndex}");
            m_DraggedVertexIndex = -1;
            m_EditMode = EditMode.EditVertices;
            return;
        }

        // Preview-Position aktualisieren
        m_EditingZonePoints[m_DraggedVertexIndex] = mousePos;

        // Mouse Released — Finalize Drag
        if (applyAction.WasReleasedThisFrame())
        {
            if (Mod.IsDebugLoggingEnabled)
                Mod.LogDebug($"[V404] Mouse released, MoveZoneVertex idx={m_DraggedVertexIndex}");

            // Validierung & Commit
            if (m_DepotZoneSystem.MoveZoneVertex(m_EditingZoneEntity, m_DraggedVertexIndex, mousePos))
            {
                if (Mod.IsDebugLoggingEnabled)
                    Mod.LogDebug("[V404] MoveZoneVertex SUCCESS");
                RefreshEditingZonePoints();
            }
            else
            {
                // V411a: Silent revert - user sees visual feedback
                m_EditingZonePoints[m_DraggedVertexIndex] = m_DragStartPosition;
            }

            m_EditMode = EditMode.EditVertices;
            m_DraggedVertexIndex = -1;
            m_DraggedVertexWasInserted = false; // V426.98 (H-2): per Maus-Loslassen finalisiert → Vertex bleibt
        }

        // Right Click during drag — Cancel
        // V403.4: Guard gegen Race Condition (Mouse-Release + Right-Click im gleichen Frame)
        if (secondaryApplyAction.WasPressedThisFrame() && m_DraggedVertexIndex >= 0)
        {
            if (Mod.IsDebugLoggingEnabled)
                Mod.LogDebug("[V404] Drag canceled via right-click");
            CancelVertexDrag(); // V426.98 (H-2): frisch eingefügten Vertex löschen, bestehenden nur reverten
        }

        // V403.2: ESC cancels drag (same as right-click)
        // V403.4: Guard gegen Race Condition
        if (Keyboard.current?.escapeKey.wasPressedThisFrame == true && m_DraggedVertexIndex >= 0)
        {
            if (Mod.IsDebugLoggingEnabled)
                Mod.LogDebug("[V404] Drag canceled via ESC");
            CancelVertexDrag(); // V426.98 (H-2): frisch eingefügten Vertex löschen, bestehenden nur reverten
        }
    }

    /// <summary>
    /// V426.98 (H-2): Bricht den aktuellen Vertex-Drag ab. Ein via InsertVertexOnEdge frisch eingefügter,
    /// noch nicht per Maus-Loslassen finalisierter Vertex wird KOMPLETT entfernt (Insert rückgängig).
    /// Ein bestehender, nur verschobener Vertex wird auf seine Startposition zurückgesetzt (lokales Revert;
    /// der ECS-Buffer wurde dabei nie geändert). Danach zurück in den EditVertices-Modus.
    /// </summary>
    private void CancelVertexDrag()
    {
        if (m_DraggedVertexIndex >= 0)
        {
            if (m_DraggedVertexWasInserted)
            {
                // DeleteZoneVertex ist geguarded (Entity.Null/!Exists/<=3 Punkte → no-op) — auch im Randfall sicher.
                m_DepotZoneSystem.DeleteZoneVertex(m_EditingZoneEntity, m_DraggedVertexIndex);
                RefreshEditingZonePoints();
            }
            else if (m_DraggedVertexIndex < m_EditingZonePoints.Count)
            {
                m_EditingZonePoints[m_DraggedVertexIndex] = m_DragStartPosition;
            }
        }
        m_EditMode = EditMode.EditVertices;
        m_DraggedVertexIndex = -1;
        m_DraggedVertexWasInserted = false;
    }

    private void InsertVertexOnEdge(int edgeIndex, float3 mousePos)
    {
        // V403.1: Bounds validation
        if (edgeIndex < 0 || edgeIndex >= m_EditingZonePoints.Count || m_EditingZonePoints.Count < 2)
            return;

        // Snap to closest point on edge
        int next = (edgeIndex + 1) % m_EditingZonePoints.Count;
        float3 closestOnEdge = ClosestPointOnLineSegment(mousePos,
            m_EditingZonePoints[edgeIndex],
            m_EditingZonePoints[next]);

        if (m_DepotZoneSystem.InsertZoneVertex(m_EditingZoneEntity, edgeIndex, closestOnEdge))
        {
            RefreshEditingZonePoints();

            // Sofort den neuen Vertex zum Draggen auswählen
            m_DraggedVertexIndex = edgeIndex + 1;
            m_DragStartPosition = closestOnEdge;
            m_EditMode = EditMode.DraggingVertex;
            m_DraggedVertexWasInserted = true; // V426.98 (H-2): frisch eingefügt → Cancel = Vertex löschen
        }
    }

    private void DeleteVertex(int vertexIndex)
    {
        if (m_DepotZoneSystem.DeleteZoneVertex(m_EditingZoneEntity, vertexIndex))
        {
            RefreshEditingZonePoints();
            m_HoveredVertexIndex = -1;
        }
    }

    // === V403: RENDERING ===

    private void RenderEditingZone(float3 mousePos)
    {
        if (m_OverlayRenderSystem == null || m_RenderSystem == null) return;

        // V403.1: Entity-Validierung vor jedem Zugriff!
        if (m_EditingZoneEntity == Entity.Null ||
            !EntityManager.Exists(m_EditingZoneEntity) ||
            !EntityManager.HasComponent<DepotZoneData>(m_EditingZoneEntity))
        {
            return;  // Silent return, UpdateZoneEditing wird StopZoneEditing aufrufen
        }

        // Clear RenderSystem mesh every frame (like UpdateZoneDrawing does)
        m_RenderSystem.ClearLineMesh();

        var buffer = m_OverlayRenderSystem.GetBuffer(out JobHandle dependencies);
        dependencies.Complete();

        var zoneData = EntityManager.GetComponentData<DepotZoneData>(m_EditingZoneEntity);
        Color outlineColor = zoneData.GetOutlineColor();

        // V411b: Stripes zeichnen, AUSSER während Vertex-Drag
        // Während Drag: Keine Stripes → bessere Sichtbarkeit der Kanten
        if (m_EditMode != EditMode.DraggingVertex && m_EditingZonePoints.Count >= 3)
        {
            float3 centroid = DepotZoneSystem.CalculateCentroid(m_EditingZonePoints);
            var (stripeSpacing, stripeWidth, stripeOpacity) = DepotZoneRenderHelper.GetStripeParams(m_CameraUpdateSystem.position, centroid);

            Color fillColor = zoneData.GetFillColor();
            Color stripeColor = new Color(fillColor.r, fillColor.g, fillColor.b, stripeOpacity);

            DepotZoneRenderHelper.DrawStripesForPolygon(buffer, m_EditingZonePoints, stripeColor, stripeSpacing, stripeWidth, m_StripeIntersections);
        }

        // Polygon-Umrandung
        for (int i = 0; i < m_EditingZonePoints.Count; i++)
        {
            int next = (i + 1) % m_EditingZonePoints.Count;

            // Edge highlighting
            Color edgeColor = (i == m_HoveredEdgeIndex)
                ? EDIT_EDGE_HOVERED  // Gelb wenn hovered
                : outlineColor;

            buffer.DrawLine(edgeColor, edgeColor, 0f,
                OverlayRenderSystem.StyleFlags.Projected,
                new Line3.Segment(m_EditingZonePoints[i], m_EditingZonePoints[next]),
                2f, new float2(0f, 0f));
        }

        // Vertices
        for (int i = 0; i < m_EditingZonePoints.Count; i++)
        {
            float radius;
            Color vertexColor;

            if (i == m_DraggedVertexIndex)
            {
                radius = 6f;
                vertexColor = EDIT_VERTEX_DRAGGING;  // Grün beim Draggen
            }
            else if (i == m_HoveredVertexIndex)
            {
                radius = 5f;
                vertexColor = EDIT_VERTEX_HOVERED;  // Gelb wenn hovered
            }
            else
            {
                radius = 3f;
                vertexColor = EDIT_VERTEX_NORMAL;  // Weiß normal
            }

            m_RenderSystem.AddCircleMarker(m_EditingZonePoints[i], radius, vertexColor);
        }

        // Insert-Point Preview auf gehoverter Edge
        // V403.1: Bounds check hinzugefügt
        if (m_HoveredEdgeIndex >= 0 && m_EditMode == EditMode.EditVertices &&
            m_HoveredEdgeIndex < m_EditingZonePoints.Count && m_EditingZonePoints.Count >= 2)
        {
            int next = (m_HoveredEdgeIndex + 1) % m_EditingZonePoints.Count;
            float3 closestOnEdge = ClosestPointOnLineSegment(mousePos,
                m_EditingZonePoints[m_HoveredEdgeIndex],
                m_EditingZonePoints[next]);

            // Preview-Marker für neuen Punkt
            m_RenderSystem.AddCircleMarker(closestOnEdge, 4f, EDIT_INSERT_PREVIEW);  // Cyan
        }

        // Render mesh (for circle markers)
        m_RenderSystem.BuildLineMesh();
    }

    // === V403: HELPER METHODS ===

    private float DistanceToLineSegment(float3 point, float3 lineStart, float3 lineEnd)
    {
        float3 closest = ClosestPointOnLineSegment(point, lineStart, lineEnd);
        return math.distance(point.xz, closest.xz);  // V412.6: XZ-only für Terrain-Unabhängigkeit
    }

    private float3 ClosestPointOnLineSegment(float3 point, float3 lineStart, float3 lineEnd)
    {
        float3 line = lineEnd - lineStart;
        float len = math.length(line);
        if (len < 0.001f) return lineStart;

        float3 lineDir = line / len;
        float t = math.dot(point - lineStart, lineDir);
        t = math.clamp(t, 0f, len);

        return lineStart + lineDir * t;
    }


    // V412.5: DrawZoneStripesForPolygon moved to DepotZoneRenderHelper.DrawStripesForPolygon
}
