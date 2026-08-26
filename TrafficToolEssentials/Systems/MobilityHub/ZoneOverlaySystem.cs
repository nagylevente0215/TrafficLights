#if TCZ_ENABLED
using System;
using System.Collections.Generic;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using Colossal.Serialization.Entities;  // V418.88: For Purpose in OnGameLoadingComplete
using Game;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.MobilityHub;

/// <summary>
/// V372: Traffic Control Zone Overlay System
/// Migrated from P+R to TCZ - type renames only.
///
/// V369-FIX: RenderSystem-Konflikt behoben!
/// 1. System startet mit Enabled=false (kein OnUpdate() Aufruf wenn Panel geschlossen)
/// 2. Kein ClearLineMesh() wenn shouldRender=false
/// 3. UISystem.MobilityHubBindings steuert Enabled basierend auf Panel-State
///
/// Renders Traffic Control Zones as semi-transparent polygons on the map when:
/// - MobilityHubSelectionSystem is active (IsSelectionActive || IsDrawingZone), OR
/// - Panel is open in the UI (IsMobilityHubPanelOpen)
/// </summary>
public partial class ZoneOverlaySystem : GameSystemBase
{
    private RenderSystem m_RenderSystem;
    private TrafficControlZoneSystem m_ZoneSystem;
    private MobilityHubSelectionSystem m_SelectionSystem;
    private UI.UISystem m_UISystem;

    // Query for zones
    private EntityQuery m_ZoneQuery;

    // V367: Separate Caches für Hover und Rendering (verhindert Datenleck)
    private List<float3> m_HoverPointsCache = new List<float3>(20);
    private List<float3> m_RenderPointsCache = new List<float3>(20);

    // V367: Hover Detection State
    private Entity m_HoveredZone = Entity.Null;
    private float m_PulseTime = 0f;
    private float3 m_LastMousePos = float3.zero;

    // V369-FIX: Track ob wir letzten Frame gerendert haben (für Cleanup)
    private bool m_WasRenderingLastFrame = false;

    // V367: Public Property für UI
    public int HoveredZoneId => m_HoveredZone != Entity.Null
        ? EntityManager.GetComponentData<TrafficControlZoneData>(m_HoveredZone).m_ZoneId
        : -1;

    protected override void OnCreate()
    {
        base.OnCreate();

        m_RenderSystem = World.GetOrCreateSystemManaged<RenderSystem>();
        m_ZoneSystem = World.GetOrCreateSystemManaged<TrafficControlZoneSystem>();
        m_SelectionSystem = World.GetOrCreateSystemManaged<MobilityHubSelectionSystem>();
        m_UISystem = World.GetOrCreateSystemManaged<UI.UISystem>();

        m_ZoneQuery = GetEntityQuery(
            ComponentType.ReadOnly<TrafficControlZoneData>()
        );

        // V369-FIX: System startet DEAKTIVIERT!
        // Wird von UISystem.MobilityHubBindings aktiviert wenn Panel öffnet.
        // So gibt es keinen ClearLineMesh() Spam der den blauen Kreis löscht!
        Enabled = false;

        Mod.LogDebug("[ZoneOverlaySystem] V372: Created (starts disabled - no RenderSystem conflict)"); // V442.41: DEBUG (Boot-Spur)
    }

    /// <summary>
    /// V369-FIX: OnStopRunning wird automatisch aufgerufen wenn Enabled=false
    /// Hier einmalig aufräumen wenn System deaktiviert wird.
    /// </summary>
    protected override void OnStopRunning()
    {
        base.OnStopRunning();

        // Cleanup nur wenn wir vorher gerendert haben
        if (m_WasRenderingLastFrame)
        {
            m_RenderSystem?.ClearLineMesh();
            m_RenderSystem?.BuildLineMesh();
            m_WasRenderingLastFrame = false;
        }

        m_HoveredZone = Entity.Null;
        Mod.LogDebug("[ZoneOverlaySystem] OnStopRunning: Cleanup done");
    }

    protected override void OnUpdate()
    {
        // V369-FIX: VEREINFACHTE LOGIK ohne ClearLineMesh() Spam!
        bool selectionActive = m_SelectionSystem?.IsSelectionActive ?? false;
        bool isDrawingZone = m_SelectionSystem?.IsDrawingZone ?? false;
        bool panelOpen = m_UISystem?.IsMobilityHubPanelOpen ?? false;

        // V369-FIX: Einfache Logik - Overlay zeigen wenn:
        // - Panel offen (aber nicht beim Zone Drawing, das macht SelectionSystem selbst)
        // - ODER Selection aktiv (aber nicht beim Zone Drawing)
        bool shouldRender = (panelOpen || selectionActive) && !isDrawingZone;

        // V369-FIX: KEIN Rendering nötig? → Sofort raus! KEIN ClearLineMesh()!
        // Das ist der kritische Fix - vorher wurde JEDEN FRAME ClearLineMesh() aufgerufen!
        if (!shouldRender || m_ZoneQuery.IsEmpty)
        {
            // Wenn wir vorher gerendert haben, einmal aufräumen
            if (m_WasRenderingLastFrame)
            {
                m_RenderSystem.ClearLineMesh();
                m_RenderSystem.BuildLineMesh();
                m_WasRenderingLastFrame = false;
            }

            m_HoveredZone = Entity.Null;

            // System kann sich selbst deaktivieren wenn Panel geschlossen
            if (!panelOpen && !selectionActive && !isDrawingZone)
            {
                Enabled = false;
            }

            return;  // ← KEIN ClearLineMesh() hier! Das würde den blauen Kreis löschen!
        }

        // Ab hier: Wir WOLLEN rendern
        m_RenderSystem.ClearLineMesh();

        // V367: Hover Detection (nur wenn Selection aktiv für Mausposition)
        if (selectionActive)
        {
            m_PulseTime += UnityEngine.Time.deltaTime;
            UpdateHoveredZone();
        }
        else
        {
            m_HoveredZone = Entity.Null;
        }

        // Zone Rendering
        RenderAllZoneOverlays();

        m_RenderSystem.BuildLineMesh();
        m_WasRenderingLastFrame = true;
    }

    /// <summary>
    /// V369: Update Hover Detection
    /// Mausposition von MobilityHubSelectionSystem
    /// </summary>
    private void UpdateHoveredZone()
    {
        float3 mousePos = m_SelectionSystem?.CurrentMousePosition ?? float3.zero;

        // Performance: Skip wenn Maus sich nicht bewegt hat
        if (math.distancesq(mousePos, m_LastMousePos) < 0.01f)
        {
            return;
        }
        m_LastMousePos = mousePos;

        if (mousePos.Equals(float3.zero))
        {
            m_HoveredZone = Entity.Null;
            return;
        }

        // Prüfe alle Zonen (using für NativeArray Disposal)
        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);
        m_HoveredZone = Entity.Null;

        for (int i = 0; i < zones.Length; i++)
        {
            Entity zone = zones[i];

            if (!EntityManager.HasComponent<TrafficControlZoneData>(zone))
                continue;

            var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zone);
            if (!zoneData.m_IsActive)
                continue;

            if (!EntityManager.HasBuffer<TrafficControlZonePoint>(zone))
                continue;

            var pointBuffer = EntityManager.GetBuffer<TrafficControlZonePoint>(zone);
            if (pointBuffer.Length < 3)
                continue;

            // Separate Cache für Hover
            m_HoverPointsCache.Clear();
            for (int j = 0; j < pointBuffer.Length; j++)
            {
                m_HoverPointsCache.Add(pointBuffer[j].m_Position);
            }

            if (TrafficControlZoneSystem.IsPointInPolygon(mousePos, m_HoverPointsCache))
            {
                m_HoveredZone = zone;
                break;
            }
        }
    }

    private void RenderAllZoneOverlays()
    {
        using var zones = m_ZoneQuery.ToEntityArray(Allocator.Temp);

        for (int i = 0; i < zones.Length; i++)
        {
            Entity zoneEntity = zones[i];

            if (!EntityManager.HasComponent<TrafficControlZoneData>(zoneEntity))
                continue;

            var zoneData = EntityManager.GetComponentData<TrafficControlZoneData>(zoneEntity);

            // Only render active zones
            if (!zoneData.m_IsActive)
                continue;

            // Get polygon points
            if (!EntityManager.HasBuffer<TrafficControlZonePoint>(zoneEntity))
                continue;

            var pointBuffer = EntityManager.GetBuffer<TrafficControlZonePoint>(zoneEntity);
            if (pointBuffer.Length < 3)
                continue;

            // Separate Cache für Rendering
            m_RenderPointsCache.Clear();
            for (int j = 0; j < pointBuffer.Length; j++)
            {
                m_RenderPointsCache.Add(pointBuffer[j].m_Position);
            }

            // Get colors from zone data
            Color fillColor = zoneData.GetIntensityFillColor();
            Color outlineColor = zoneData.GetOutlineColor();

            // V367: Pulsieren bei Hover
            if (zoneEntity == m_HoveredZone)
            {
                float pulse = 0.12f + 0.13f * (float)Math.Sin(m_PulseTime * 4.0);
                fillColor = new Color(fillColor.r, fillColor.g, fillColor.b, pulse);
            }

            // Render the polygon
            m_RenderSystem.AddFilledPolygon(m_RenderPointsCache, fillColor, outlineColor, 3f);
        }
    }

    /// <summary>
    /// V418.88: Reset hover state when a different savegame is loaded.
    /// Must reset manually because OnStopRunning() only triggers if previously enabled.
    /// </summary>
    protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        // Same cleanup as OnStopRunning
        if (m_WasRenderingLastFrame)
        {
            m_RenderSystem?.ClearLineMesh();
            m_RenderSystem?.BuildLineMesh();
            m_WasRenderingLastFrame = false;
        }

        m_HoveredZone = Entity.Null;
        Enabled = false;

        Mod.LogDebug($"[ZoneOverlay] V418.88: State reset for savegame load (Purpose={purpose}, Mode={mode})"); // V442.41: DEBUG (Load-Spur)
    }

    protected override void OnDestroy()
    {
        m_HoverPointsCache.Clear();
        m_RenderPointsCache.Clear();
        base.OnDestroy();
    }
}
#endif // TCZ_ENABLED
