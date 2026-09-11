using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Overlay;
using Colossal.Entities;
using Game.Net;
using Game.UI;
using Unity.Collections;
using Unity.Entities;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem : UISystemBase
{
    public void RedrawGizmo()
    {
        if (m_SelectedEntity != Entity.Null)
        {
            // V402.3.1 RS-C3: Guard gegen geloeschte Entity
            if (!EntityManager.Exists(m_SelectedEntity))
            {
                m_SelectedEntity = Entity.Null;
                // V443.39 (B-6): Signatur VOR dem Return aktualisieren — sonst bleibt
                // m_LastGizmoSignature auf dem Hash der toten Entity stehen (stale).
                m_LastGizmoSignature = ComputeGizmoSignature();
                return;
            }

            m_RenderSystem.ClearLineMesh();
            // V443.55: GwOverlayDrawn SOFORT aktualisieren, BEVOR die Bestand-Lanes ihn lesen (Z70).
            // Vorher: m_GwOverlayDrawn wurde erst in DrawGroupPhaseOverlay (Z86) gesetzt — NACH den
            // Bestand-Lanes. Erster Frame nach Dashboard-Oeffnen sah m_GwOverlayDrawn=false → alle
            // Lanes GRUEN statt Gold, blieb gecacht bis zum naechsten Phasenwechsel (Zessons-Befund).
            m_GwOverlayDrawn = GwOverlayWanted;
            if (EntityManager.TryGetBuffer<SubLane>(m_SelectedEntity, true, out var subLaneBuffer))
            {
                int displayIndex = 16;
                if (EntityManager.TryGetComponent<CustomTrafficLights>(m_SelectedEntity, out var customTrafficLights) && customTrafficLights.m_ManualSignalGroup > 0)
                {
                    displayIndex = customTrafficLights.m_ManualSignalGroup - 1;
                }
                else if (m_ActiveViewingCustomPhaseIndexBinding.value >= 0)
                {
                    displayIndex = m_ActiveViewingCustomPhaseIndexBinding.value;
                }
                else if (m_ActiveEditingCustomPhaseIndexBinding.value >= 0)
                {
                    displayIndex = m_ActiveEditingCustomPhaseIndexBinding.value;
                }
                else if (EntityManager.TryGetComponent<TrafficLights>(m_SelectedEntity, out var trafficLights))
                {
                    displayIndex = trafficLights.m_CurrentSignalGroup - 1;
                }
                if (m_DebugDisplayGroup > 0)
                {
                    displayIndex = m_DebugDisplayGroup - 1;
                }
                foreach (var subLane in subLaneBuffer)
                {
                    Entity subLaneEntity = subLane.m_SubLane;
                    // V443.38: Lane-Filter + Signal/Curve-Lookup in TryGetGizmoLane (EINE Formel-Quelle mit dem
                    // Gruppen-Phasen-Overlay des GW-Dashboards, UISystem.GwDashboardBindings.cs) — Logik unveraendert.
                    if (TryGetGizmoLane(subLaneEntity, out var laneSignal, out var curve))
                    {
                        // V422.17b: Unzugewiesene Lanes in Orange anzeigen (wenn Kreuzung Custom Phases nutzt)
                        if (m_CustomTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase && laneSignal.m_GroupMask == 0)
                        {
                            m_RenderSystem.AddBezier(curve.m_Bezier, new Color(0.9f, 0.5f, 0.1f, 0.3f), curve.m_Length, 0.10f);
                            continue;
                        }
                        // V421.07: TTE-Farben statt Unity Standard (matt, modern)
                        // V443.46: Im GW-Dashboard-Modus Farbe nach Phase-Index — Sync-Phase (P1) = Gruen,
                        // andere = Amber-Gold (Ampel-Metapher: "aktiv, aber nicht die Welle"). Yield
                        // (SIGNAL_BLUE) bleibt BLAU (Z78-80 ueberschreibt die Farbe wenn yield-aktiv).
                        // Ohne GW-Overlay: immer Gruen (Bestandsverhalten).
                        Color color = (m_GwOverlayDrawn && displayIndex != 0)
                            ? new Color(0.88f, 0.73f, 0.20f, 0.9f)  // GW_LANE_OTHER (Amber-Gold) @ 90%
                            : new Color(0.118f, 0.565f, 0.325f, 0.9f);  // WERDER_GREEN 90%
                        if (EntityManager.TryGetComponent<ExtraLaneSignal>(subLaneEntity, out var extraLaneSignal) && (extraLaneSignal.m_YieldGroupMask & 1 << displayIndex) != 0)
                        {
                            color = new Color(0.392f, 0.549f, 0.784f, 0.9f);  // SIGNAL_BLUE 90%
                        }
                        if ((laneSignal.m_GroupMask & 1 << displayIndex) != 0)
                        {
                            m_RenderSystem.AddBezier(curve.m_Bezier, color, curve.m_Length, 0.20f);
                        }
                    }
                }
            }
            // V443.38 (GW-Dashboard): aktive Phasen ALLER Gruppenmitglieder + Ringe in DASSELBE Mesh —
            // vor BuildLineMesh, damit jeder Gizmo-Rebuild (Selektion, Phasenwechsel, Toggle) sie traegt.
            DrawGroupPhaseOverlay();
            m_RenderSystem.BuildLineMesh();
        }
        // V443.39 (B-6 perf): Signatur nachziehen — gilt fuer ALLE RedrawGizmo-Aufrufer
        // (SimulationUpdate, ModificationUpdate, Editing-Klicks, Paste, Dashboard-Toggle).
        // Naechster SimulationUpdate-Durchlauf erkennt „gleiche Signatur" und skippt.
        m_LastGizmoSignature = ComputeGizmoSignature();
    }

    // V443.38: Der Gizmo-Lane-Filter als EINE Formel-Quelle (RedrawGizmo + Gruppen-Phasen-Overlay):
    // keine MasterLanes, nur Kfz-/Gleis-/Fussgaenger-Lanes; Ghost-Crosswalks raus, Tram-Querungen
    // (Unsafe + Track-Overlap) bleiben (V442.52 GC-6 + V443.27 E3-Fix, vereinheitlicht mit
    // CustomPhaseProcessor). true = Lane traegt LaneSignal + Curve und darf gezeichnet werden.
    // V443.47 (N5): + SecondaryLane — CustomPhaseProcessor (V132/V133-Block) versorgt SecondaryLanes mit
    // LaneSignal-Maske (m_Bicycle-Gruppe, Fallback Car-Straight); sie fehlten im Gizmo. Ehrlichkeits-Hinweis
    // [SICHER am Decomp 2026-06-23]: dort legt SecondaryLaneSystem KEIN LaneSignal an, LaneSystem entfernt
    // SecondaryLane bei eigener Lane-Erzeugung (:4767-4769) und ueberspringt SecondaryLanes bei Update/Delete
    // (:2012/:580); heutige Fahrrad-Lanes sind CarLanes mit RoadTypes.Bicycle und damit laengst im Filter.
    // Eine SecondaryLane OHNE Signal faellt unveraendert am TryGetComponent<LaneSignal> unten durch — im
    // heutigen Spielstand ist das Verhalten bit-identisch; die Zeile schliesst nur die Luecke zum
    // CustomPhaseProcessor, falls eine SecondaryLane je ein Signal traegt (Patch/Fremd-Mod).
    private bool TryGetGizmoLane(Entity subLaneEntity, out LaneSignal laneSignal, out Curve curve)
    {
        laneSignal = default;
        curve = default;
        bool isPedestrian = EntityManager.TryGetComponent<PedestrianLane>(subLaneEntity, out var pedestrianLane);
        if (EntityManager.HasComponent<MasterLane>(subLaneEntity))
        {
            return false;
        }
        if (!EntityManager.HasComponent<CarLane>(subLaneEntity) && !EntityManager.HasComponent<TrackLane>(subLaneEntity) && !isPedestrian
            && !EntityManager.HasComponent<SecondaryLane>(subLaneEntity)) // V443.47 (N5)
        {
            return false;
        }
        // V442.52 GC-6 + V443.27 (E3-Fix): Ghost-Crosswalks nicht anzeigen,
        // ABER Tram-Querungen (Unsafe + Track-Overlap) SIND echte Querungen.
        // Vereinheitlicht mit CustomPhaseProcessor (Gate-Diskrepanz seit Tag 1).
        if (isPedestrian && ((pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) == 0
            || ((pedestrianLane.m_Flags & PedestrianLaneFlags.Unsafe) != 0
                && !HasTrackOverlapManaged(subLaneEntity))))
        {
            return false;
        }
        return EntityManager.TryGetComponent<LaneSignal>(subLaneEntity, out laneSignal) && EntityManager.TryGetComponent<Curve>(subLaneEntity, out curve);
    }

    public void RedrawIcon()
    {
        m_RenderSystem.ClearIconList();
        if (m_MainPanelState == MainPanelState.Empty)
        {
            // V228: Use lazy-initialized cached query instead of CreateEntityQuery!
            // CreateEntityQuery allocates memory EVERY call and never disposes = memory leak!
            // GetOrCreateIconQuery() creates the query ONCE and reuses it.
            // SAFE: Uses lazy init, so no crash even if called before OnCreate!
            var entityQuery = GetOrCreateIconQuery();
            
            // V217: SAFE try-finally pattern (variables declared BEFORE try!)
            NativeArray<Node> nodeArray = default;
            NativeArray<CustomTrafficLights> customTrafficLightsArray = default;
            try
            {
                nodeArray = entityQuery.ToComponentDataArray<Node>(Allocator.Temp);
                customTrafficLightsArray = entityQuery.ToComponentDataArray<CustomTrafficLights>(Allocator.Temp);
                for (int i = 0; i < nodeArray.Length; i++)
                {
                    var node = nodeArray[i];
                    var customTrafficLights = customTrafficLightsArray[i];
                    RenderSystem.Icon icon = RenderSystem.Icon.TrafficLight;
                    if (customTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase)
                    {
                        icon = RenderSystem.Icon.TrafficLightWrench;
                    }
                    m_RenderSystem.AddIcon(node.m_Position, icon);
                }
            }
            finally
            {
                // V217: CRITICAL - IsCreated check prevents crash!
                if (nodeArray.IsCreated)
                    nodeArray.Dispose();
                if (customTrafficLightsArray.IsCreated)
                    customTrafficLightsArray.Dispose();
            }
        }
    }
}