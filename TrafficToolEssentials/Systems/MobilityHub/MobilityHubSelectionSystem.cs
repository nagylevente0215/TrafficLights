#if TCZ_ENABLED
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Colossal.Entities;
using Colossal.Mathematics;
using Colossal.Serialization.Entities;  // V418.88: For Purpose in OnGameLoadingComplete
using Game;
using Game.Common;
using Game.Net;
using Game.Tools;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using UI = C2VM.TrafficToolEssentials.Systems.UI;

namespace C2VM.TrafficToolEssentials.Systems.MobilityHub;

/// <summary>
/// V369: Passiver Observer für MobilityHub Entity Selection.
/// Erbt von GameSystemBase (NICHT ToolBaseSystem!) → Kein activeTool-Konflikt mit TLE Traffic Light Tool.
///
/// Design:
/// - System startet DISABLED (Enabled = false) → kein 60 FPS Overhead wenn nicht aktiv
/// - Liest ToolRaycastSystem Ergebnisse passiv via Reflection (Observer Pattern)
/// - Hover-Check Throttling: Raycast nur alle 3 Frames (spart GC-Druck)
/// - Klick-Erkennung JEDEN Frame (Input darf nicht verloren gehen)
/// - Cleanup() Helper für alle Exit-Paths (Memory Leak Prevention)
///
/// V369 Ergänzung beachtet:
/// - A. System Enabled/Disabled Pattern
/// - B. Cleanup() Helper für alle Exit-Paths
/// - C. Stale Entity Checks (EntityManager.Exists)
/// - D. Hover-Check Throttling
/// - E. Direct API Fallback (falls GetRaycastResult public)
/// - F. NativeArray Disposal mit using
/// </summary>
public partial class MobilityHubSelectionSystem : GameSystemBase
{
    // === SYSTEM REFERENCES ===
    // V372: MobilityHubSystem removed
    private TrafficControlZoneSystem m_ZoneSystem;
    private UI.UISystem m_UISystem;
    private RenderSystem m_RenderSystem;

    // === RAYCAST ACCESS (Observer Pattern via Reflection) ===
    private ToolRaycastSystem m_ToolRaycastSystem;
    private object m_RaycastSystemRef;
    private FieldInfo m_CachedResultField;
    private MethodInfo m_CachedAsArrayMethod;

    // Cached FieldInfos for RaycastResult (minimize per-frame reflection)
    private FieldInfo m_CachedHitField;
    private FieldInfo m_CachedHitEntityField;
    private FieldInfo m_CachedHitPositionField;
    private FieldInfo m_CachedOwnerField;
    private bool m_ResultFieldsCached = false;
    private bool m_ReflectionInitialized = false;
    private bool m_ReflectionWorking = false;
    private bool m_UseDirectAccess = false;  // V369 E: Direct API Fallback

    // === SELECTION STATE ===
    private Entity m_HoveredEntity = Entity.Null;
    private Entity m_SelectedEntity = Entity.Null;
    private string m_SelectedEntityType = "";  // "transit" oder "parking"
    private bool m_SelectionActive = false;
    private bool m_SelectionComplete = false;

    // === ZONE DRAWING STATE (übernommen von MobilityHubToolSystem) ===
    private bool m_IsDrawingZone = false;
    private List<float3> m_ZonePoints = new List<float3>();
    private Entity m_ZoneTargetHub = Entity.Null;
    private float3 m_CurrentMousePosition = float3.zero;
    private const int MAX_ZONE_POINTS = 20;
    private const int MIN_ZONE_POINTS = 3;
    private const float CLOSE_POLYGON_DISTANCE = 10f;
    private const float MIN_POINT_DISTANCE = 3f;

    // Zone Drawing Colors (übernommen)
    private static readonly UnityEngine.Color ZONE_LINE_COLOR = new UnityEngine.Color(0.18f, 0.55f, 0.98f, 1.0f);
    private static readonly UnityEngine.Color ZONE_FILL_COLOR = new UnityEngine.Color(0.18f, 0.55f, 0.98f, 0.15f);
    private static readonly UnityEngine.Color ZONE_CURSOR_COLOR = new UnityEngine.Color(1f, 1f, 1f, 0.9f);
    private static readonly UnityEngine.Color ZONE_START_COLOR = new UnityEngine.Color(0.2f, 0.9f, 0.4f, 1.0f);
    private static readonly UnityEngine.Color ZONE_CLOSE_HIGHLIGHT = new UnityEngine.Color(0.2f, 1f, 0.5f, 1.0f);
    private static readonly UnityEngine.Color ZONE_POINT_COLOR = new UnityEngine.Color(1f, 1f, 1f, 0.85f);

    // === INPUT ===
    // V369: Direkte Mausabfrage statt InputManager (der ist internal)
    // Linksklick = Apply, Rechtsklick = Cancel

    // === ENTITY QUERY ===
    private EntityQuery m_TransportStopQuery;

    // === PERFORMANCE: Hover Throttling (V369 D) ===
    private const int HOVER_CHECK_INTERVAL = 3;  // Alle 3 Frames
    private int m_FramesSinceLastRaycast = 0;

    // === CONSTANTS ===
    private const float TRANSIT_SEARCH_RADIUS = 15f;
    private const float HIGHLIGHT_SIZE = 5f;

    // === PUBLIC PROPERTIES ===
    public Entity SelectedEntity => m_SelectedEntity;
    public string SelectedEntityType => m_SelectedEntityType;
    public bool HasSelection => m_SelectedEntity != Entity.Null;
    public bool IsSelectionActive => m_SelectionActive;
    public bool IsSelectionComplete => m_SelectionComplete;

    // Zone Drawing Properties
    public bool IsDrawingZone => m_IsDrawingZone;
    public int ZonePointCount => m_ZonePoints.Count;
    public int MaxZonePoints => MAX_ZONE_POINTS;
    public int MinZonePoints => MIN_ZONE_POINTS;
    public Entity ZoneTargetHub => m_ZoneTargetHub;
    public float3 CurrentMousePosition => m_CurrentMousePosition;

    protected override void OnCreate()
    {
        base.OnCreate();

        // System-Referenzen
        // V372: MobilityHubSystem removed
        m_ZoneSystem = World.GetOrCreateSystemManaged<TrafficControlZoneSystem>();
        m_UISystem = World.GetOrCreateSystemManaged<UI.UISystem>();
        m_RenderSystem = World.GetOrCreateSystemManaged<RenderSystem>();

        // Raycast System (für Observer-Pattern)
        m_ToolRaycastSystem = World.GetOrCreateSystemManaged<ToolRaycastSystem>();

        // V369: Keine InputActions nötig - direkte Mouse/Keyboard Abfrage

        // EntityQuery für TransportStop-Suche
        m_TransportStopQuery = GetEntityQuery(
            ComponentType.ReadOnly<Game.Routes.TransportStop>(),
            ComponentType.ReadOnly<Game.Objects.Transform>()
        );

        // V369 E: Versuche erst direkten API-Zugriff, dann Reflection Fallback
        InitializeRaycastAccess();

        // V369 A: System startet DEAKTIVIERT (kein 60 FPS Overhead wenn MH Panel nicht offen!)
        Enabled = false;

        Mod.LogDebug("[MHSelectionSystem] V369: Created (Observer Pattern, starts disabled)"); // V442.41: DEBUG (Boot-Spur)
    }

    /// <summary>
    /// V369 E: Versuche erst direkten API-Zugriff, dann Reflection Fallback
    /// </summary>
    private void InitializeRaycastAccess()
    {
        // Versuche zuerst direkten Zugriff (falls GetRaycastResult public ist)
        try
        {
            var method = typeof(ToolRaycastSystem).GetMethod("GetRaycastResult",
                BindingFlags.Public | BindingFlags.Instance);
            if (method != null && method.IsPublic)
            {
                m_UseDirectAccess = true;
                m_ReflectionInitialized = true;
                m_ReflectionWorking = true;
                Mod.LogDebug("[MHSelectionSystem] Direct ToolRaycastSystem access available!"); // V442.41: DEBUG (Boot-Spur)
                return;
            }
        }
        catch { }

        // Fallback: Reflection
        InitializeRaycastReflection();
    }

    /// <summary>
    /// Reflection-basierter Zugriff auf Raycast-Ergebnisse (wie in MobilityHubToolSystem)
    /// </summary>
    private void InitializeRaycastReflection()
    {
        m_ReflectionInitialized = true;
        m_ReflectionWorking = false;

        if (m_ToolRaycastSystem == null)
        {
            Mod.LogWarn("[MHSelectionSystem] m_ToolRaycastSystem is NULL!");
            return;
        }

        try
        {
            var toolRaycastType = typeof(ToolRaycastSystem);

            var raycastSystemField = toolRaycastType.GetField("m_RaycastSystem",
                BindingFlags.NonPublic | BindingFlags.Instance);

            if (raycastSystemField == null)
            {
                Mod.LogWarn("[MHSelectionSystem] m_RaycastSystem field not found!");
                return;
            }

            m_RaycastSystemRef = raycastSystemField.GetValue(m_ToolRaycastSystem);
            if (m_RaycastSystemRef == null)
            {
                Mod.LogWarn("[MHSelectionSystem] m_RaycastSystem is null!");
                return;
            }

            m_CachedResultField = m_RaycastSystemRef.GetType().GetField("m_Result",
                BindingFlags.NonPublic | BindingFlags.Instance);

            if (m_CachedResultField == null)
            {
                Mod.LogWarn("[MHSelectionSystem] m_Result field not found!");
                return;
            }

            var resultFieldType = m_CachedResultField.FieldType;
            m_CachedAsArrayMethod = resultFieldType.GetMethod("AsArray");

            m_ReflectionWorking = true;
            Mod.LogDebug("[MHSelectionSystem] Reflection initialized for raycast access"); // V442.41: DEBUG (Boot-Spur)
        }
        catch (Exception ex)
        {
            Mod.LogWarn($"[MHSelectionSystem] Reflection init error: {ex.Message}");
        }
    }

    /// <summary>
    /// V369 A: OnStopRunning wird automatisch aufgerufen wenn Enabled=false
    /// Perfekter Ort für Cleanup!
    /// </summary>
    protected override void OnStopRunning()
    {
        base.OnStopRunning();
        Cleanup();
        Mod.LogDebug("[MHSelectionSystem] OnStopRunning: Cleanup done");
    }

    /// <summary>
    /// V369 B: Cleanup Helper für ALLE Exit-Paths
    /// Verhindert Memory Leaks und visuelle Artefakte
    /// </summary>
    private void Cleanup()
    {
        m_HoveredEntity = Entity.Null;
        m_SelectedEntity = Entity.Null;
        m_SelectedEntityType = "";
        m_SelectionActive = false;
        m_SelectionComplete = false;
        m_IsDrawingZone = false;
        m_ZoneTargetHub = Entity.Null;
        m_CurrentMousePosition = float3.zero;
        m_ZonePoints?.Clear();
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();
    }

    /// <summary>
    /// V418.88: Reset selection state when a different savegame is loaded.
    /// Entity references become invalid (recycled IDs).
    /// Cleanup() is called unconditionally because OnStopRunning() only triggers
    /// if the system was previously enabled.
    /// </summary>
    protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        Cleanup();
        Enabled = false;

        Mod.LogDebug($"[MobilityHubSelection] V418.88: State reset for savegame load (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)
    }

    protected override void OnDestroy()
    {
        base.OnDestroy();
        Cleanup();
        m_ZonePoints = null;  // GC kann Liste freigeben
        Mod.LogDebug("[MHSelectionSystem] Destroyed"); // V442.41: DEBUG (Lifecycle-Spur)
    }

    protected override void OnUpdate()
    {
        // V369 C: Stale Entity Checks - gecachete Entities können jederzeit zerstört werden!
        if (m_SelectedEntity != Entity.Null && !EntityManager.Exists(m_SelectedEntity))
        {
            Mod.LogDebug("[MHSelectionSystem] Selected entity was destroyed, clearing");
            m_SelectedEntity = Entity.Null;
            m_SelectedEntityType = "";
            m_SelectionComplete = false;
        }

        if (m_HoveredEntity != Entity.Null && !EntityManager.Exists(m_HoveredEntity))
        {
            m_HoveredEntity = Entity.Null;
        }

        // V369 D: Hover-Check Throttling - Reflection nur alle N Frames
        m_FramesSinceLastRaycast++;

        // Klick-Erkennung JEDEN Frame (Input darf nicht verloren gehen!)
        // V369: Direkte Mouse/Keyboard Abfrage statt InputManager
        var mouse = UnityEngine.InputSystem.Mouse.current;
        var keyboard = UnityEngine.InputSystem.Keyboard.current;

        bool clicked = mouse != null && mouse.leftButton.wasReleasedThisFrame;
        bool cancelled = mouse != null && mouse.rightButton.wasReleasedThisFrame;
        bool escPressed = keyboard != null && keyboard.escapeKey.wasPressedThisFrame;

        // Zone Drawing hat Priorität
        if (m_IsDrawingZone)
        {
            UpdateZoneDrawing(clicked, cancelled, escPressed);
            return;
        }

        // Selection Complete: Nur Cancel erlauben
        if (m_SelectionComplete)
        {
            if (cancelled)
            {
                Mod.LogDebug("[MHSelectionSystem] Right-click - clearing selection for new pick");
                ClearSelection();
                m_SelectionComplete = false;
            }

            if (escPressed)
            {
                Mod.LogDebug("[MHSelectionSystem] ESC - cancelling selection mode");
                CancelSelection();
            }

            return;
        }

        // Hover/Raycast nur alle N Frames (spart Reflection-Overhead)
        // AUSNAHME: Bei Klick IMMER aktualisieren!
        if (!clicked && !cancelled && m_FramesSinceLastRaycast < HOVER_CHECK_INTERVAL)
            return;

        m_FramesSinceLastRaycast = 0;

        // === OBSERVER PATTERN: Raycast lesen ohne eigenes Tool ===
        var (hitEntity, hitPosition) = GetRaycastResult();
        m_CurrentMousePosition = hitPosition;

        // Entity-Type prüfen
        Entity validEntity = Entity.Null;
        string entityType = "";

        if (hitEntity != Entity.Null && EntityManager.Exists(hitEntity))
        {
            // V372: Entity validation vereinfacht (MobilityHubSystem entfernt)
            // Fuer TCZ brauchen wir keine Transit/Parking Validierung mehr
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[MobilityHubSelectionSystem] V372: Hit entity {hitEntity.Index} (validation skipped - TCZ mode)"); // V426.115: Guards gegen String-Interpolation GC-Druck
        }

        // Fallback: TransportStop im Radius suchen
        if (validEntity == Entity.Null && !hitPosition.Equals(float3.zero))
        {
            validEntity = FindNearestTransportStop(hitPosition, TRANSIT_SEARCH_RADIUS);
            if (validEntity != Entity.Null) entityType = "transit";
        }

        // Hover-State Update
        if (validEntity != m_HoveredEntity)
        {
            m_HoveredEntity = validEntity;
            UpdateHighlight(validEntity);
        }

        // Click-Verarbeitung
        if (clicked && validEntity != Entity.Null)
        {
            SelectEntity(validEntity, entityType);
        }

        // Cancel-Verarbeitung
        if (cancelled || escPressed)
        {
            CancelSelection();
        }
    }

    /// <summary>
    /// V369: Liest das aktuelle Raycast-Ergebnis vom ToolRaycastSystem.
    /// OBSERVER-PATTERN: Wir modifizieren nichts, lesen nur!
    /// </summary>
    private (Entity entity, float3 position) GetRaycastResult()
    {
        if (!m_ReflectionWorking)
            return (Entity.Null, float3.zero);

        // V369 E: Direct API würde hier verwendet werden (falls verfügbar)
        // Aktuell ist GetRaycastResult nicht public, also nur Reflection

        if (m_RaycastSystemRef == null || m_CachedResultField == null)
            return (Entity.Null, float3.zero);

        try
        {
            var resultListBoxed = m_CachedResultField.GetValue(m_RaycastSystemRef);
            if (resultListBoxed == null)
                return (Entity.Null, float3.zero);

            object arrayObj = null;
            if (m_CachedAsArrayMethod != null)
            {
                arrayObj = m_CachedAsArrayMethod.Invoke(resultListBoxed, null);
            }

            if (arrayObj == null)
                return (Entity.Null, float3.zero);

            if (arrayObj is IEnumerable enumerable)
            {
                int index = 0;
                float3 firstValidPosition = float3.zero;
                bool hasFirstPosition = false;

                foreach (var item in enumerable)
                {
                    if (item == null)
                    {
                        index++;
                        continue;
                    }

                    // Cache FieldInfos beim ersten Durchlauf
                    if (!m_ResultFieldsCached)
                    {
                        CacheResultFieldInfos(item);
                    }

                    Entity hitEntity = Entity.Null;
                    float3 hitPosition = float3.zero;

                    if (m_CachedHitField != null)
                    {
                        var hit = m_CachedHitField.GetValue(item);
                        if (hit != null)
                        {
                            if (m_CachedHitEntityField != null)
                            {
                                hitEntity = (Entity)m_CachedHitEntityField.GetValue(hit);
                            }

                            if (m_CachedHitPositionField != null)
                            {
                                hitPosition = (float3)m_CachedHitPositionField.GetValue(hit);

                                if (!hasFirstPosition && !hitPosition.Equals(float3.zero))
                                {
                                    firstValidPosition = hitPosition;
                                    hasFirstPosition = true;
                                }
                            }
                        }
                    }

                    if (hitEntity == Entity.Null && m_CachedOwnerField != null)
                    {
                        hitEntity = (Entity)m_CachedOwnerField.GetValue(item);
                    }

                    if (hitEntity != Entity.Null && EntityManager.Exists(hitEntity))
                    {
                        bool hasBuilding = EntityManager.HasComponent<Game.Buildings.Building>(hitEntity);
                        bool hasTransportStop = EntityManager.HasComponent<Game.Routes.TransportStop>(hitEntity);
                        bool hasPrefabRef = EntityManager.HasComponent<Game.Prefabs.PrefabRef>(hitEntity);

                        if (hasBuilding || hasTransportStop || hasPrefabRef)
                        {
                            return (hitEntity, hitPosition);
                        }
                    }

                    index++;
                    if (index >= 10) break;
                }

                // Keine interessante Entity, aber Position vorhanden?
                if (hasFirstPosition)
                {
                    return (Entity.Null, firstValidPosition);
                }
            }
        }
        catch (Exception ex)
        {
            Mod.LogWarn($"[MHSelectionSystem] GetRaycastResult error: {ex.Message}");
        }

        return (Entity.Null, float3.zero);
    }

    /// <summary>
    /// V376: Camera-Ray Fallback fuer Zone Drawing.
    /// Wenn Reflection kein Terrain-Ergebnis liefert, casten wir selbst
    /// einen Ray von der Kamera auf die Bodenebene (y = 0).
    /// SAFETY: Camera.main null-check, ray.direction.y check gegen Division by Zero.
    /// </summary>
    private float3 GetMouseWorldPositionFallback()
    {
        try
        {
            var camera = UnityEngine.Camera.main;
            var mouse = UnityEngine.InputSystem.Mouse.current;

            if (camera == null || mouse == null)
                return float3.zero;

            var mousePos = mouse.position.ReadValue();

            // Ray von Kamera durch Mausposition
            var ray = camera.ScreenPointToRay(
                new UnityEngine.Vector3(mousePos.x, mousePos.y, 0));

            // Intersection mit Ground Plane (y = 0)
            // Formel: ray.origin + t * ray.direction, wobei y-Komponente = 0
            // => t = -ray.origin.y / ray.direction.y
            if (math.abs(ray.direction.y) < 0.0001f)
                return float3.zero;  // Kamera schaut horizontal - kein Schnittpunkt

            float t = -ray.origin.y / ray.direction.y;
            if (t < 0)
                return float3.zero;  // Kamera schaut nach oben, kein Boden-Treffer

            var hitPoint = ray.origin + t * ray.direction;
            return new float3(hitPoint.x, hitPoint.y, hitPoint.z);
        }
        catch (Exception)
        {
            // Camera oder Mouse nicht verfuegbar (z.B. waehrend Laden)
            return float3.zero;
        }
    }

    /// <summary>
    /// Cache FieldInfos für RaycastResult beim ersten Durchlauf
    /// </summary>
    private void CacheResultFieldInfos(object raycastResult)
    {
        if (m_ResultFieldsCached) return;

        try
        {
            var resultType = raycastResult.GetType();

            m_CachedHitField = resultType.GetField("m_Hit");

            if (m_CachedHitField != null)
            {
                var hitInstance = m_CachedHitField.GetValue(raycastResult);
                if (hitInstance != null)
                {
                    var hitType = hitInstance.GetType();
                    m_CachedHitEntityField = hitType.GetField("m_HitEntity");
                    m_CachedHitPositionField = hitType.GetField("m_Position");
                }
            }

            m_CachedOwnerField = resultType.GetField("m_Owner");

            m_ResultFieldsCached = true;
            Mod.LogDebug("[MHSelectionSystem] Cached RaycastResult FieldInfos");
        }
        catch (Exception ex)
        {
            Mod.LogWarn($"[MHSelectionSystem] Failed to cache FieldInfos: {ex.Message}");
        }
    }

    /// <summary>
    /// TransportStop im Radius suchen
    /// </summary>
    private Entity FindNearestTransportStop(float3 position, float maxDistance)
    {
        if (m_TransportStopQuery.IsEmpty)
            return Entity.Null;

        Entity nearest = Entity.Null;
        float nearestDistSq = maxDistance * maxDistance;

        // V369 F: NativeArray mit using disposen!
        using var entities = m_TransportStopQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < entities.Length; i++)
        {
            var entity = entities[i];
            if (!EntityManager.HasComponent<Game.Objects.Transform>(entity))
                continue;

            var transform = EntityManager.GetComponentData<Game.Objects.Transform>(entity);
            float distSq = math.distancesq(position, transform.m_Position);

            if (distSq < nearestDistSq)
            {
                nearestDistSq = distSq;
                nearest = entity;
            }
        }

        return nearest;
    }

    /// <summary>
    /// Highlight für Entity zeichnen
    /// </summary>
    private void UpdateHighlight(Entity entity)
    {
        m_RenderSystem.ClearLineMesh();

        if (entity == Entity.Null || !EntityManager.Exists(entity))
        {
            m_RenderSystem.BuildLineMesh();
            return;
        }

        var highlightColor = new UnityEngine.Color(0.5f, 1.0f, 2.0f, 1.0f);

        if (EntityManager.TryGetComponent<NodeGeometry>(entity, out var nodeGeometry))
        {
            m_RenderSystem.AddBounds(nodeGeometry.m_Bounds, highlightColor, 0.5f);
        }
        else if (EntityManager.TryGetComponent<Game.Objects.Transform>(entity, out var transform))
        {
            var pos = transform.m_Position;
            var bounds = new Bounds3(
                new float3(pos.x - HIGHLIGHT_SIZE, pos.y - 1f, pos.z - HIGHLIGHT_SIZE),
                new float3(pos.x + HIGHLIGHT_SIZE, pos.y + 3f, pos.z + HIGHLIGHT_SIZE)
            );
            m_RenderSystem.AddBounds(bounds, highlightColor, 0.5f);
        }
        else if (EntityManager.TryGetComponent<Owner>(entity, out var owner) && owner.m_Owner != Entity.Null)
        {
            if (EntityManager.TryGetComponent<Game.Objects.Transform>(owner.m_Owner, out var ownerTransform))
            {
                var pos = ownerTransform.m_Position;
                var bounds = new Bounds3(
                    new float3(pos.x - HIGHLIGHT_SIZE, pos.y - 1f, pos.z - HIGHLIGHT_SIZE),
                    new float3(pos.x + HIGHLIGHT_SIZE, pos.y + 3f, pos.z + HIGHLIGHT_SIZE)
                );
                m_RenderSystem.AddBounds(bounds, highlightColor, 0.5f);
            }
        }

        m_RenderSystem.BuildLineMesh();
    }

    // ==========================================================================
    // PUBLIC API (für UISystem.MobilityHubBindings)
    // ==========================================================================

    /// <summary>
    /// UI aktiviert Selection-Modus (kein Tool-Activate!)
    /// </summary>
    public void StartSelection()
    {
        Enabled = true;  // V369 A: System aktivieren
        m_SelectionActive = true;
        m_SelectedEntity = Entity.Null;
        m_SelectedEntityType = "";
        m_SelectionComplete = false;
        Mod.LogDebug("[MHSelectionSystem] Selection started");
    }

    /// <summary>
    /// Alias für StartSelection() (Kompatibilität mit altem ToolSystem)
    /// </summary>
    public void Activate()
    {
        StartSelection();
    }

    /// <summary>
    /// UI deaktiviert Selection-Modus
    /// </summary>
    public void CancelSelection()
    {
        Cleanup();
        Enabled = false;  // V369 A: System deaktivieren → OnStopRunning() wird aufgerufen
        Mod.LogDebug("[MHSelectionSystem] Selection cancelled");
    }

    /// <summary>
    /// Alias für CancelSelection() (Kompatibilität mit altem ToolSystem)
    /// </summary>
    public void Deactivate()
    {
        CancelSelection();
    }

    /// <summary>
    /// Entity wurde ausgewählt
    /// </summary>
    public void SelectEntity(Entity entity, string type)
    {
        m_SelectedEntity = entity;
        m_SelectedEntityType = type;
        m_SelectionComplete = true;  // V342 Pattern: Nach Selection kein Hover mehr
        m_HoveredEntity = Entity.Null;
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[MHSelectionSystem] Selected: {entity.Index} ({type})"); // V426.115
    }

    /// <summary>
    /// Auswahl löschen (ohne Selection-Modus zu beenden)
    /// </summary>
    public void ClearSelection()
    {
        m_SelectedEntity = Entity.Null;
        m_SelectedEntityType = "";
        m_SelectionComplete = false;
        Mod.LogDebug("[MHSelectionSystem] Selection cleared - ready for new pick");
    }

    // ==========================================================================
    // ZONE DRAWING (übernommen von MobilityHubToolSystem)
    // ==========================================================================

    /// <summary>
    /// Zone Drawing starten (Zone-First approach)
    /// </summary>
    public void StartZoneDrawing()
    {
        Enabled = true;  // System aktivieren
        m_IsDrawingZone = true;
        m_ZonePoints.Clear();
        m_ZoneTargetHub = Entity.Null;
        m_CurrentMousePosition = float3.zero;
        m_SelectionActive = false;  // Selection-Modus pausiert
        Mod.LogDebug("[MHSelectionSystem] Zone drawing started (Zone-First mode)");
    }

    /// <summary>
    /// Zone Drawing starten mit Hub-Referenz (legacy compatibility)
    /// </summary>
    public void StartZoneDrawing(Entity hubEntity)
    {
        m_ZoneTargetHub = hubEntity;
        StartZoneDrawing();

        if (hubEntity != Entity.Null)
        {
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[MHSelectionSystem] Zone drawing with hub reference: {hubEntity.Index}"); // V426.115
        }
    }

    /// <summary>
    /// Zone Drawing abbrechen
    /// </summary>
    public void CancelZoneDrawing()
    {
        m_IsDrawingZone = false;
        m_ZonePoints.Clear();
        m_ZoneTargetHub = Entity.Null;
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();

        // Wenn weder Drawing noch Selection aktiv → System deaktivieren
        if (!m_SelectionActive)
        {
            Enabled = false;
        }

        Mod.LogDebug("[MHSelectionSystem] Zone drawing cancelled");
    }

    /// <summary>
    /// Update loop für Zone Drawing Mode
    /// </summary>
    private void UpdateZoneDrawing(bool clicked, bool cancelled, bool escPressed)
    {
        // Raycast für aktuelle Mausposition (jeden Frame für flüssige Preview)
        var (_, hitPosition) = GetRaycastResult();
        if (!hitPosition.Equals(float3.zero))
        {
            m_CurrentMousePosition = hitPosition;
        }
        else
        {
            // V376: Camera.main Fallback wenn Reflection nichts liefert
            // (passiert weil kein Tool aktiv Terrain raycasted)
            var fallbackPos = GetMouseWorldPositionFallback();
            if (!fallbackPos.Equals(float3.zero))
            {
                m_CurrentMousePosition = fallbackPos;
            }
        }

        // Berechne ob wir nahe am Start-Punkt sind
        bool isNearStart = false;
        if (m_ZonePoints.Count >= MIN_ZONE_POINTS && !m_CurrentMousePosition.Equals(float3.zero))
        {
            float distToFirst = math.distance(m_CurrentMousePosition, m_ZonePoints[0]);
            isNearStart = distToFirst < CLOSE_POLYGON_DISTANCE;
        }

        // Render preview
        m_RenderSystem.ClearLineMesh();

        // Cursor-Punkt
        if (!m_CurrentMousePosition.Equals(float3.zero))
        {
            UnityEngine.Color cursorColor = isNearStart ? ZONE_CLOSE_HIGHLIGHT : ZONE_CURSOR_COLOR;
            float cursorSize = isNearStart ? 4f : 2.5f;
            m_RenderSystem.AddCircleMarker(m_CurrentMousePosition, cursorSize, cursorColor);
        }

        if (m_ZonePoints.Count > 0)
        {
            // Start-Punkt
            UnityEngine.Color startColor = isNearStart ? ZONE_CLOSE_HIGHLIGHT : ZONE_START_COLOR;
            m_RenderSystem.AddCircleMarker(m_ZonePoints[0], 4f, startColor);

            // Alle anderen Punkte
            for (int i = 1; i < m_ZonePoints.Count; i++)
            {
                m_RenderSystem.AddCircleMarker(m_ZonePoints[i], 2f, ZONE_POINT_COLOR);
            }

            // Polygon mit Preview
            m_RenderSystem.AddPolygonPreview(
                m_ZonePoints,
                m_CurrentMousePosition,
                ZONE_LINE_COLOR,
                ZONE_FILL_COLOR,
                3f
            );
        }

        m_RenderSystem.BuildLineMesh();

        // Input handling
        if (clicked)
        {
            HandleZoneClick();
        }

        // Right-click: Undo last point
        if (cancelled)
        {
            if (m_ZonePoints.Count > 0)
            {
                m_ZonePoints.RemoveAt(m_ZonePoints.Count - 1);
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[MHSelectionSystem] Undo - removed last point. Points remaining: {m_ZonePoints.Count}"); // V426.115
            }
            else
            {
                CancelZoneDrawing();
            }
        }

        // ESC: Cancel completely
        if (escPressed)
        {
            CancelZoneDrawing();
        }
    }

    /// <summary>
    /// Handle a click during zone drawing
    /// </summary>
    private void HandleZoneClick()
    {
        if (m_CurrentMousePosition.Equals(float3.zero))
        {
            Mod.LogWarn("[MHSelectionSystem] Zone click ignored - no valid position");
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

        // Mindestabstand zum letzten Punkt
        if (m_ZonePoints.Count > 0)
        {
            float distToLast = math.distance(position, m_ZonePoints[m_ZonePoints.Count - 1]);
            if (distToLast < MIN_POINT_DISTANCE)
            {
                Mod.LogDebug("[MHSelectionSystem] Point too close to last point - ignored");
                return;
            }
        }

        // Check max points
        if (m_ZonePoints.Count >= MAX_ZONE_POINTS)
        {
            Mod.LogDebug("[MHSelectionSystem] Maximum zone points reached. Click on first point to close.");
            return;
        }

        // Check for self-intersection
        if (m_ZonePoints.Count >= 2)
        {
            if (WouldCauseSelfIntersection(position))
            {
                Mod.LogDebug("[MHSelectionSystem] Cannot add point - would cause self-intersection");
                return;
            }
        }

        // Add point
        m_ZonePoints.Add(position);
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[MHSelectionSystem] Zone point {m_ZonePoints.Count} added at ({position.x:F1}, {position.z:F1})"); // V426.115
    }

    /// <summary>
    /// Finish zone drawing and create the zone
    /// </summary>
    private void FinishZoneDrawing()
    {
        if (m_ZonePoints.Count < MIN_ZONE_POINTS)
        {
            Mod.LogWarn($"[MHSelectionSystem] Cannot finish zone - need at least {MIN_ZONE_POINTS} points");
            return;
        }

        // Create zone
        var zoneEntity = m_ZoneSystem.CreateZone(m_ZonePoints);

        if (zoneEntity != Entity.Null)
        {
            Mod.LogDebug($"[MHSelectionSystem] Zone created ({zoneEntity.Index}) - auto-detecting parking and stops"); // V442.41: DEBUG (Doppel zu TrafficControlZoneSystem "Created zone")
        }
        else
        {
            Mod.LogError("[MHSelectionSystem] Failed to create zone");
        }

        // Exit zone drawing mode
        m_IsDrawingZone = false;
        m_ZonePoints.Clear();
        m_ZoneTargetHub = Entity.Null;
        m_RenderSystem?.ClearLineMesh();
        m_RenderSystem?.BuildLineMesh();

        // System deaktivieren wenn nichts mehr aktiv
        if (!m_SelectionActive)
        {
            Enabled = false;
        }
    }

    /// <summary>
    /// Check if adding a new point would cause the polygon to self-intersect
    /// </summary>
    private bool WouldCauseSelfIntersection(float3 newPoint)
    {
        if (m_ZonePoints.Count < 2) return false;

        float3 lastPoint = m_ZonePoints[m_ZonePoints.Count - 1];

        // Check against all existing segments
        for (int i = 0; i < m_ZonePoints.Count - 2; i++)
        {
            if (DoLinesIntersect(lastPoint, newPoint, m_ZonePoints[i], m_ZonePoints[i + 1]))
            {
                return true;
            }
        }

        // Check closing line
        if (m_ZonePoints.Count >= 3)
        {
            for (int i = 1; i < m_ZonePoints.Count - 1; i++)
            {
                if (DoLinesIntersect(newPoint, m_ZonePoints[0], m_ZonePoints[i], m_ZonePoints[i + 1]))
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Check if two line segments intersect (2D on XZ plane)
    /// </summary>
    private bool DoLinesIntersect(float3 p1, float3 p2, float3 p3, float3 p4)
    {
        float d = (p2.x - p1.x) * (p4.z - p3.z) - (p2.z - p1.z) * (p4.x - p3.x);

        if (math.abs(d) < 0.0001f) return false; // Parallel lines

        float t = ((p3.x - p1.x) * (p4.z - p3.z) - (p3.z - p1.z) * (p4.x - p3.x)) / d;
        float u = -((p2.x - p1.x) * (p3.z - p1.z) - (p2.z - p1.z) * (p3.x - p1.x)) / d;

        return t > 0.01f && t < 0.99f && u > 0.01f && u < 0.99f;
    }
}
#endif // TCZ_ENABLED
