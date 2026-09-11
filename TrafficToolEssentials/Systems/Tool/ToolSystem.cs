using System.Reflection;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using Colossal.Entities;
using Game.Net;
using Game.Prefabs;
using Game.Tools;
using Game.UI.Localization;
using Game.UI.Tooltip;
using Unity.Collections;
using Unity.Entities;
using Unity.Jobs;

namespace C2VM.TrafficToolEssentials.Systems.Tool;

public partial class ToolSystem : NetToolSystem
{
    public override string toolID => "C2VMTLE Tool";

    private RenderSystem m_RenderSystem;

    private UI.TooltipSystem m_TooltipSystem;

    private UI.UISystem m_UISystem;

    private NativeList<ControlPoint> m_ParentControlPoints;

    private NativeReference<AppliedUpgrade> m_ParentAppliedUpgrade;

    private Entity m_PrefabEntity = Entity.Null;

    private Entity m_RaycastResult = Entity.Null;

    public bool m_Suspended { get; private set; }

    private PropertyInfo m_DisplayOverridePropertyInfo;

    private StringTooltip m_ConfigureTooltip;

    private StringTooltip m_RemoveConfigurationTooltip;

    private StringTooltip m_RemoveTrafficLightsTooltip;
    
    // V231: Cached EntityQuery to prevent memory leak
    private EntityQuery m_PlaceableNetDataQuery;

    protected override void OnCreate()
    {
        base.OnCreate();
        m_RenderSystem = World.GetOrCreateSystemManaged<RenderSystem>();
        m_TooltipSystem = World.GetOrCreateSystemManaged<UI.TooltipSystem>();
        m_UISystem = World.GetOrCreateSystemManaged<UI.UISystem>();
        m_ParentControlPoints = GetControlPoints(out JobHandle _);
        m_ParentAppliedUpgrade = (NativeReference<AppliedUpgrade>)typeof(NetToolSystem).GetField("m_AppliedUpgrade", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(this);
        m_DisplayOverridePropertyInfo = typeof(Game.Input.ProxyAction).GetProperty("displayOverride");
        m_ToolSystem.EventToolChanged += ToolChanged;

        m_ConfigureTooltip = new StringTooltip
        {
            path = "C2VM.TLE.Tooltips.Configure",
            icon = "Media/Mouse/LMB.svg",
            value = LocalizedString.Id("C2VM.TLE.Tooltips.Configure"),
        };
        m_RemoveConfigurationTooltip = new StringTooltip
        {
            path = "C2VM.TLE.Tooltips.RemoveTTEConfiguration",
            icon = "Media/Mouse/RMB.svg",
            value = LocalizedString.Id("C2VM.TLE.Tooltips.RemoveTTEConfiguration"),
        };
        m_RemoveTrafficLightsTooltip = new StringTooltip
        {
            path = "C2VM.TLE.Tooltips.RemoveTrafficLights",
            icon = "Media/Mouse/RMB.svg",
            value = LocalizedString.Id("C2VM.TLE.Tooltips.RemoveTrafficLights"),
        };
    }

    protected override JobHandle OnUpdate(JobHandle inputDeps)
    {
        if (m_Suspended)
        {
            m_ToolRaycastSystem.raycastFlags |= Game.Common.RaycastFlags.UIDisable;
        }
        var result = base.OnUpdate(inputDeps);
        base.applyAction.shouldBeEnabled = !m_Suspended;
        base.secondaryApplyAction.shouldBeEnabled = !m_Suspended;
        if ((m_ToolRaycastSystem.raycastFlags & Game.Common.RaycastFlags.UIDisable) == 0)
        {
            if (secondaryApplyAction.WasReleasedThisFrame())
            {
                if (m_RaycastResult != Entity.Null)
                {
                    if (EntityManager.HasComponent<CustomTrafficLights>(m_RaycastResult))
                    {
                        // V442.93: Dissolve a dangling automation snapshot BEFORE the component
                        // (and with it m_DynamicPhaseMode) is removed. Without this, the phase
                        // buffer keeps neutralized 8/90/1.0 values plus the snapshot bit with no
                        // owner: re-enabling CustomPhase later would show automation values as
                        // "user settings", and a future takeover would skip these phases (bit
                        // already set) while a later restore revives the stale snapshot over
                        // fresh user edits. Restore is idempotent (bit-gated) and MUST run
                        // before RemoveComponent — the structural change invalidates the handle.
                        if (EntityManager.TryGetBuffer(m_RaycastResult, false, out DynamicBuffer<CustomPhaseData> orphanPhases))
                        {
                            // V442.96: Discard-Kopie — die CTL-Komponente (und mit ihr der
                            // Learned-Fingerprint) wird direkt danach entfernt; das Capture
                            // der Restore-Signatur laeuft hier bewusst ins Leere.
                            var discardCtl = EntityManager.GetComponentData<CustomTrafficLights>(m_RaycastResult);
                            TrafficLightSystems.Simulation.CustomStateMachine.DynPhaseRestorePhases(ref discardCtl, orphanPhases);
                        }
                        EntityManager.RemoveComponent<CustomTrafficLights>(m_RaycastResult);
                        EntityManager.AddComponentData(m_RaycastResult, default(Game.Common.Updated));
                        m_UISystem.RedrawIcon();
                        UpdateTooltip(m_RaycastResult);
                    }
                }
            }
            if (m_ParentControlPoints.Length >= 4)
            {
                Entity originalEntity = m_ParentControlPoints[m_ParentControlPoints.Length - 3].m_OriginalEntity;
                if (originalEntity != m_RaycastResult)
                {
                    m_RaycastResult = originalEntity;
                    m_RenderSystem.ClearLineMesh();
                    if (IsValidEntity(m_RaycastResult) && EntityManager.TryGetComponent<NodeGeometry>(m_RaycastResult, out var nodeGeometry))
                    {
                        m_RenderSystem.AddBounds(nodeGeometry.m_Bounds, new UnityEngine.Color(0.5f, 1.0f, 2.0f, 1.0f), 0.5f);
                        m_RenderSystem.BuildLineMesh();
                    }
                    UpdateTooltip(m_RaycastResult);
                }
            }
            else if (m_RaycastResult != Entity.Null)
            {
                m_RaycastResult = Entity.Null;
                m_RenderSystem.ClearLineMesh();
                UpdateTooltip(m_RaycastResult);
            }
            if (applyAction.WasReleasedThisFrame())
            {
                // V443.56: Cascading Fallback — (1) AppliedUpgrade (bewaehrter Pfad, vom Vanilla-Apply
                // bei erstmaligem Ampel-Setzen), (2) RaycastResult (Fallback fuer Kreuzungen die
                // schon TL haben und keinen Apply brauchen — s. GetAllowApply V443.56).
                // base.OnUpdate (Z84) laeuft VOR diesem Code → m_ParentControlPoints + m_RaycastResult
                // sind im SELBEN Frame befuellt. Kein Timing-Risiko.
                Entity entity = m_ParentAppliedUpgrade.Value.m_Entity;
                CompositionFlags flags = m_ParentAppliedUpgrade.Value.m_Flags;
                if (entity != Entity.Null && (flags.m_General & CompositionFlags.General.TrafficLights) != 0 && IsValidEntity(entity))
                {
                    m_UISystem.ChangeSelectedEntity(entity);
                }
                else if (m_RaycastResult != Entity.Null && IsValidEntity(m_RaycastResult))
                {
                    m_UISystem.ChangeSelectedEntity(m_RaycastResult);
                }
            }
            DisableActionTooltips();
        }
        return result;
    }

    protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, Game.GameMode mode)
    {
        if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"Searching for traffic light prefab asset entities"); // V426.115: Guards gegen String-Interpolation GC-Druck
        m_PrefabEntity = Entity.Null;
        m_RaycastResult = Entity.Null;  // V418.88: Reset to prevent stale Entity reference

        // V231: Use cached query to prevent memory leak
        if (m_PlaceableNetDataQuery == default)
        {
            m_PlaceableNetDataQuery = GetEntityQuery(ComponentType.ReadOnly<PlaceableNetData>());
        }
        EntityQuery query = m_PlaceableNetDataQuery;
        
        // V218: SAFE try-finally pattern
        NativeArray<Entity> entityArray = default;
        NativeArray<PlaceableNetData> placeableNetDataArray = default;
        try
        {
        entityArray = query.ToEntityArray(Allocator.Temp);
        placeableNetDataArray = query.ToComponentDataArray<PlaceableNetData>(Allocator.Temp);
        for (int i = 0; i < entityArray.Length; i++)
        {
            if ((placeableNetDataArray[i].m_SetUpgradeFlags.m_General & CompositionFlags.General.TrafficLights) == 0)
            {
                continue;
            }
            if (m_PrefabSystem.TryGetPrefab(entityArray[i], out PrefabBase prefabBase) && prefabBase is NetPrefab)
            {
                m_PrefabEntity = entityArray[i];
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"{m_PrefabEntity} prefabBase.uiTag: {prefabBase.uiTag}"); // V426.115
            }
        }
        
        }
        finally
        {
            if (entityArray.IsCreated)
                entityArray.Dispose();
            if (placeableNetDataArray.IsCreated)
                placeableNetDataArray.Dispose();
        }
        
        Mod.Assert(m_PrefabEntity != Entity.Null, "Traffic lights prefab asset entity not found. The tool system will not work.");
    }

    protected override bool GetAllowApply()
    {
        // V443.56: Kreuzung MIT TrafficLights + Linksklick → kein Vanilla-Apply. Der alte Code
        // gab TRUE fuer JEDEN Linksklick → NetToolSystem.Apply() lief → ApplyNetSystem setzte
        // Updated auf den Node → PTLIS reinitialisierte die Kreuzung → Fussgaenger-Release.
        // Jetzt: FALSE wenn TL schon da UND Linksklick (No-Op-Apply eliminiert).
        // AUSNAHME: Rechtsklick auf Vanilla-Kreuzung (TL vorhanden, OHNE CTL) → der Vanilla-
        // Apply muss laufen um das TL-Upgrade zu ENTFERNEN. TTE's eigener Rechtsklick-Pfad
        // (Z89-116) entfernt nur CTL, nicht TL — bei reinen Vanilla-Kreuzungen ohne CTL
        // brauchen wir Vanillas Remove-Upgrade.
        if (m_RaycastResult == Entity.Null)
            return false;
        if (EntityManager.HasComponent<Game.Net.TrafficLights>(m_RaycastResult))
        {
            // Rechtsklick auf Vanilla-Kreuzung (ohne CTL) → Vanilla-Remove erlauben
            if (!EntityManager.HasComponent<CustomTrafficLights>(m_RaycastResult)
                && (secondaryApplyAction.WasReleasedThisFrame() || secondaryApplyAction.IsPressed()))
            {
                return true;
            }
            return false; // Linksklick oder CTL-Kreuzung → kein Apply noetig
        }
        return true; // Keine Ampel → Upgrade erstmalig setzen
    }

    public override bool TrySetPrefab(PrefabBase prefab)
    {
        return false;
    }

    public override PrefabBase GetPrefab()
    {
        return null;
    }

    private void UpdateTooltip(Entity entity)
    {
        m_TooltipSystem.m_TooltipList.Clear();
        if (IsValidEntity(entity))
        {
            m_TooltipSystem.m_TooltipList.Add(m_ConfigureTooltip);
        }
        if (EntityManager.HasComponent<CustomTrafficLights>(entity))
        {
            m_TooltipSystem.m_TooltipList.Add(m_RemoveConfigurationTooltip);
        }
        else if (EntityManager.TryGetComponent<TrafficLights>(entity, out var trafficLights))
        {
            if ((trafficLights.m_Flags & TrafficLightFlags.MoveableBridge) == 0)
            {
                m_TooltipSystem.m_TooltipList.Add(m_RemoveTrafficLightsTooltip);
            }
        }
    }

    private void DisableActionTooltips()
    {
        if (applyAction is Game.Input.UIInputAction.State applyActionState)
        {
            m_DisplayOverridePropertyInfo.SetValue(applyActionState.action, null);
        }
        if (secondaryApplyAction is Game.Input.UIInputAction.State secondaryApplyActionState)
        {
            m_DisplayOverridePropertyInfo.SetValue(secondaryApplyActionState.action, null);
        }
    }

    public bool IsValidEntity(Entity entity)
    {
        if (entity == Entity.Null)
        {
            return false;
        }
        if (EntityManager.HasComponent<Roundabout>(entity))
        {
            return false;
        }
        if (EntityManager.TryGetComponent<TrafficLights>(entity, out var trafficLights))
        {
            if ((trafficLights.m_Flags & TrafficLightFlags.MoveableBridge) != 0)
            {
                return false;
            }
            // V443.43 (M1, V443.28-Meldefund): Bahnuebergaenge (LevelCrossing) haben Schranken-
            // LaneSignals die von Vanillas LaneSystem gesteuert werden. In CustomPhase wuerden
            // Gehweg-Lanes ueber die Gleise eine MaxValue-Maske bekommen = dauergruen.
            if ((trafficLights.m_Flags & TrafficLightFlags.LevelCrossing) != 0)
            {
                return false;
            }
        }
        return true;
    }

    public void Enable()
    {
        if (m_PrefabSystem.TryGetPrefab(m_PrefabEntity, out NetPrefab netPrefab))
        {
            this.prefab = netPrefab;
            this.underground = m_ToolSystem.activeTool.requireUnderground;
            m_Suspended = false;
            m_ToolSystem.activeTool = this;
            m_TooltipSystem.m_TooltipList.Clear();
            m_TooltipSystem.Enabled = true;
        }
    }

    public void Suspend()
    {
        m_Suspended = true;
        m_TooltipSystem.m_TooltipList.Clear();
        m_TooltipSystem.Enabled = false;
    }

    public void Disable()
    {
        if (m_ToolSystem.activeTool == this)
        {
            m_ToolSystem.activeTool = m_DefaultToolSystem;
            m_TooltipSystem.m_TooltipList.Clear();
            m_TooltipSystem.Enabled = false;
        }
    }

    // V396 H1: Proper OnDestroy to unsubscribe from events (prevents delegate leak)
    protected override void OnDestroy()
    {
        base.OnDestroy();
        if (m_ToolSystem != null)
        {
            m_ToolSystem.EventToolChanged -= ToolChanged;
        }
    }

    private void ToolChanged(ToolBaseSystem system)
    {
        // V422.03: Cursor-Tooltips clearen wenn VON TTE weg gewechselt wird
        // Race Condition: Wenn das Spiel activeTool wechselt BEVOR EventToolChanged feuert,
        // schlägt Disable() fehl (prüft activeTool == this → false).
        // Guard: system != this verhindert, dass Enable() → ToolChanged(this) die gerade
        // aktivierten Tooltips sofort wieder löscht.
        if (system != this)
        {
            m_TooltipSystem.m_TooltipList.Clear();
            m_TooltipSystem.Enabled = false;
        }

        // V343: MobilityHubToolSystem soll das MainPanel NICHT schließen!
        // Prüfe ob das neue Tool ein TTE-internes Tool ist (toolID beginnt mit "C2VM.")
        if (system != null && system.toolID != null && system.toolID.StartsWith("C2VM."))
        {
            // TTE-internes Tool - Panel offen lassen
            return;
        }

        // V400.76: DepotZonesPanel soll NICHT geschlossen werden wenn offen!
        // Das Panel ist unabhängig vom Tool-Status und soll offen bleiben.
        if (m_UISystem.IsDepotZonesPanelOpen)
        {
            return;
        }

        if (system != this && m_UISystem.m_MainPanelState != UI.UISystem.MainPanelState.Hidden)
        {
            m_UISystem.SetMainPanelState(UI.UISystem.MainPanelState.Hidden);
        }
    }
}