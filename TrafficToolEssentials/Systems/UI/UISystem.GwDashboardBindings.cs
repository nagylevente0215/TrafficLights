// V443.38: GW-Dashboard Phasen-Overlay (partial) — Bindings + Karten-Overlay der Sync-Gruppe.
// Zessons-Feature (Jen1-Request): Im Dashboard-Tab des Gruene-Welle-Panels zeigt die KARTE die aktuell
// aktiven Phasen ALLER Kreuzungen der Sync-Gruppe (nicht nur der selektierten), markiert Auswahl,
// Referenz (0 s) und den 0s-Korridor (alle relativen Offsets 0) mit Ringen und kann die Flow-Rivers-
// Wellenlinie EINZELN (ohne Verkehrsfluss-Baender) anfordern.
// Architektur:
//   - Overlay = DASSELBE Gizmo-Mesh wie RedrawGizmo (RenderSystem.m_LineMesh); DrawGroupPhaseOverlay wird
//     VOR BuildLineMesh aus RedrawGizmo gerufen => jeder Gizmo-Rebuild (Selektion, Phasenwechsel, Toggle)
//     traegt es. Lane-Filter = TryGetGizmoLane (eine Formel-Quelle mit dem Bestand, UISystem.Overlay.cs).
//   - Rebuild-Trigger: Phasen-SIGNATUR aller Mitglieder (TrafficLights.m_CurrentSignalGroup), jeden Frame
//     verglichen (n Lookups, n = Gruppengroesse); Mitgliederliste max. 1 s alt und aus
//     SyncGroupSystem.GetIntersectionsInGroup (Index/Referenz: eine Formel-Quelle mit dem Dashboard-JSON).
//   - Farben = Dashboard-Index-Badges (GreenWavePanel.tsx dbCardIndex/-Ref/-Sync) — Karte und Panel
//     sprechen dieselbe Farbsprache; Lanes gruen = Sync-Phase (P1) aktiv, amber = andere Phase.
//   - Bindings: tle.gwDashboardState (GetterValueBinding, manuell gepusht — N23), Trigger
//     tle.setGwPhaseOverlay / tle.setGwWaveStandalone; der Bestand-Trigger SetDashboardActive (UIBindings)
//     laeuft ueber SetGreenWaveDashboardActive. N24: alle Pushes event-getrieben (Trigger-Handler,
//     Flow-Rivers-Swap-Block via PushGwStateIfChanged, Load), nie sim-frame-gethrottelt.
using System.Collections.Generic;
using C2VM.TrafficToolEssentials.Components;
using Colossal.Entities;
using Colossal.UI.Binding;
using Game.Net;
using Unity.Entities;
using Unity.Mathematics;
using UnityEngine;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem
{
    // static wie m_FlowRiversStateBinding: FlowRiversSystem pusht bei jedem GW-Zustandswechsel darueber.
    internal static GetterValueBinding<string> m_GwDashboardStateBinding;

    // Session-State (kein Settings-Write): das Phasen-Overlay startet AN, sobald der Dashboard-Tab offen
    // ist (Zessons: "wenn ein User den Dashboard-Tab oeffnet, werden die aktiven Phasen ALLER Kreuzungen
    // angezeigt"); die Kachel im Tab schaltet es aus/an.
    private bool m_GwPhaseOverlay = true;

    // Farben — Formel-Quelle: GreenWavePanel.tsx (dbCardIndex = WERDER_GREEN rgba(30,144,83),
    // dbCardIndexRef = rgba(255,180,0), dbCardIndexSync = rgba(80,160,255), dbProgressFill = rgba(255,165,0)).
    private static readonly Color GW_RING_MEMBER = new Color(0.118f, 0.565f, 0.325f, 0.85f);
    private static readonly Color GW_RING_REF = new Color(1.0f, 0.706f, 0.0f, 0.9f);
    private static readonly Color GW_RING_SYNC = new Color(0.314f, 0.627f, 1.0f, 0.9f);
    private static readonly Color GW_RING_SELECTED = new Color(1f, 1f, 1f, 0.9f);
    // V443.46: GW_RING_BREAK ENTFERNT — 1-Hop-Erkennung markierte Segment-Schnittstellen faelschlich.
    // Bruchstellen-Indikator braucht einen vollen Chain-Walk → eigener Feature-Bau (Zukunft).
    private static readonly Color GW_LANE_SYNC = new Color(0.118f, 0.565f, 0.325f, 0.75f); // Sync-Phase (P1) aktiv = die gruene Welle laeuft dort
    // V443.46: Amber-Gold — Ampel-Metapher (Gruen=Sync, Gold=Andere, gedimmtes Orange=Unzugewiesen).
    // Distinct vom Unzugewiesen-Orange (Overlay.cs:59, 0.9/0.5/0.1 bei 30% Opacity) durch HOEHERE
    // Opacity (70%) und gelblicheren Ton. Sagt "aktiv aber nicht die Welle" statt "Fehler" oder "Stopp".
    private static readonly Color GW_LANE_OTHER = new Color(0.88f, 0.73f, 0.20f, 0.70f);  // andere Phase aktiv (Amber-Gold)
    private const float GW_RING_THICKNESS = 1.0f;       // Welt-Meter — das Gizmo ist ein Nahzoom-Werkzeug (wie die 0.20-m-Lanes)
    private const float GW_RING_RADIUS_MIN = 6f;
    private const float GW_RING_RADIUS_MAX = 40f;
    private const float GW_RING_RADIUS_FALLBACK = 10f;  // Node ohne NodeGeometry
    private const float GW_MEMBERS_REFRESH_S = 2f;      // Mitgliederliste max. 2 s alt (Performance: GetIntersectionsInGroup
                                                        // ist eine Query ueber ALLE CTL-Entities; 1 s war uebertrieben —
                                                        // Gruppen-Aenderungen erzwingen ohnehin sofort Tab-Wechsel + Reset)

    private struct GwOverlayMember
    {
        public Entity m_Entity;
        public int m_Index;        // Dashboard-Index (#n), 1-basiert
        public bool m_IsReference;
        public int m_RelOffset;    // relativer Offset (Formel GetMainPanel V211)
    }

    private readonly List<GwOverlayMember> m_GwOverlayMembers = new List<GwOverlayMember>(16);
    internal uint m_GwOverlayGroupId; // V443.55: internal damit FlowRiversSystem den GW-Gruppen-Filter lesen kann
    private bool m_GwOverlayAllZero;                // alle relativen Offsets 0 => 0s-Korridor (Formel GreenWavePanel allZeroOffset, V442.73)
    private float m_GwOverlayMembersTime = -100f;
    private bool m_GwOverlayDrawn;                  // "wanted" zum Zeitpunkt des letzten Gizmo-Rebuilds
    private int m_GwOverlayPhaseSig = int.MinValue; // Hash-Sentinel != 0 (D3-Muster)
    private float m_GwOverlayDrawMaxMs;             // Diagnose (Debug-Log, Max seit der letzten Zeile)
    private int m_GwOverlayLastLanes;

    // V443.38 Perf: Geometrie-Cache — Overlay wird NUR bei Signaturwechsel neu BERECHNET (Lookups),
    // bei jedem RedrawGizmo nur REPLAYED (reine Daten-Iteration ohne ECS-Lookups, aber Terrain-Sampling
    // in AddRing/AddBezier macht Replay ~3-5ms statt der urspruenglich angenommenen ~0.1ms — B-4 Finding).
    // V443.39: RedrawGizmo selbst hat jetzt ein Signatur-Gate in SimulationUpdate (B-6 perf), d.h.
    // identische Rebuilds werden komplett uebersprungen. Replay laeuft nur noch bei echten Aenderungen.
    // Der Selektions-Ring ist NICHT gecacht (muss bei Selektionswechsel sofort stimmen).
    private struct CachedRing { public float3 m_Pos; public float m_Radius; public float m_Thickness; public Color m_Color; }
    private struct CachedLane { public Colossal.Mathematics.Bezier4x3 m_Bezier; public Color m_Color; public float m_Length; public float m_Width; }
    private readonly List<CachedRing> m_GwCachedRings = new(64);
    private readonly List<CachedLane> m_GwCachedLanes = new(256);
    private bool m_GwCacheDirty = true;
    private Entity m_GwCacheSelectedEntity;           // Selektion beim letzten Rebuild (S4: Lanes-Skip muss stimmen)
    private int m_GwOverlayLogCounter;

    private void AddGwDashboardBindings()
    {
        m_GwDashboardStateBinding = new GetterValueBinding<string>("C2VM.TLE", "tle.gwDashboardState", GetGwDashboardStateJson);
        AddBinding(m_GwDashboardStateBinding);
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setGwPhaseOverlay", (value) =>
        {
            m_GwPhaseOverlay = value;
            m_GwDashboardStateBinding?.Update();
            // Karte: der OnUpdate-Vergleich wanted/drawn zieht den Gizmo-Rebuild im selben Frame nach.
        }));
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setGwWaveStandalone", (value) =>
        {
            m_FlowRiversSystem?.SetGreenWaveStandalone(value); // pusht bei Zustandswechsel selbst (PushGwStateIfChanged)
            m_GwDashboardStateBinding?.Update();               // ... und hier sofort (Kachel-Reaktion ohne Wartezeit)
        }));
        Mod.LogDebug("[UISystem] GW-Dashboard bindings registered");
    }

    // Bestand-Trigger "SetDashboardActive" (UIBindings) laeuft hierueber: Dashboard-Tab auf/zu.
    internal void SetGreenWaveDashboardActive(bool active)
    {
        m_GreenWaveDashboardActive = active;
        // V443.55: Beim Dashboard-BETRETEN das Phasen-Overlay automatisch aktivieren.
        // Panel-Unmount (GreenWavePanel.tsx Cleanup) setzt m_GwPhaseOverlay auf false;
        // ohne diesen Reset bleibt es aus und der User muss die Kachel manuell klicken.
        // Zessons-Feedback: "soll standardmaessig aktiviert sein, sobald man den Dashboard Tab betritt."
        if (active)
            m_GwPhaseOverlay = true;
        else
            m_GwOverlayGroupId = 0; // V443.56: Dashboard-Close raeumt den Gruppen-Filter auf —
        // sonst bleibt die letzte GroupId stehen und der PulseBuildJob-Filter (FlowRiversSystem)
        // rendert nur diese eine Gruppe, auch wenn die GW-Welle im Standalone-Modus ALLE zeigen soll.
        m_GwOverlayMembersTime = -100f; // naechster Draw refresht die Mitglieder sofort
        m_GwDashboardStateBinding?.Update();
    }

    private string GetGwDashboardStateJson()
    {
        var fr = m_FlowRiversSystem;
        bool featureOn = Mod.m_Settings != null && Mod.m_Settings.m_FlowRivers;
        bool wave = fr != null && fr.GreenWaveStandalone;
        int waveState = fr != null ? fr.GreenWaveState : 0; // 0 aus, 1 rechnet, 2 Korridore im Ausschnitt, 3 keine (FlowRiversSystem)
        // Kompaktes Hand-JSON (nur bool/int — kein Escaping noetig; Muster GetFlowRiversStateJson)
        return string.Concat(
            "{\"dashboardActive\":", m_GreenWaveDashboardActive ? "true" : "false",
            ",\"phaseOverlay\":", m_GwPhaseOverlay ? "true" : "false",
            ",\"waveStandalone\":", wave ? "true" : "false",
            ",\"waveState\":", waveState.ToString(),
            ",\"flowRiversOn\":", featureOn ? "true" : "false",
            "}");
    }

    private bool GwOverlayWanted => m_GreenWaveDashboardActive && m_GwPhaseOverlay && m_SelectedEntity != Entity.Null;

    // OnUpdate (jeden Frame): Toggle-Aenderung (wanted vs. drawn) triggert RedrawGizmo (Mesh muss
    // befuellt werden); Phasenwechsel invalidiert nur den Cache (der naechste Bestand-SimUpdate-
    // RedrawGizmo replayed dann die neuen Daten — max. 1/64 Sim-Frames Latenz statt eines
    // ZUSAETZLICHEN RedrawGizmo-Aufrufs). Ohne offenes Dashboard: 1 Bool-Vergleich.
    private void UpdateGwDashboardOverlay()
    {
        if (m_SelectedEntity == Entity.Null)
        {
            m_GwOverlayDrawn = false;
            return;
        }
        bool wanted = GwOverlayWanted;
        if (wanted != m_GwOverlayDrawn)
        {
            m_GwCacheDirty = true;
            RedrawGizmo();
            return;
        }
        if (!wanted)
            return;
        // Signatur-Check: Phasenwechsel → Cache invalidieren (der naechste SimUpdate-RedrawGizmo rebuildet)
        if (ComputeGwOverlaySignature() != m_GwOverlayPhaseSig)
            m_GwCacheDirty = true;
    }

    private int ComputeGwOverlaySignature()
    {
        int sig = 17;
        for (int i = 0; i < m_GwOverlayMembers.Count; i++)
        {
            Entity e = m_GwOverlayMembers[i].m_Entity;
            int phase = EntityManager.Exists(e) && EntityManager.TryGetComponent(e, out TrafficLights tl) ? tl.m_CurrentSignalGroup : -1;
            sig = unchecked(sig * 31 + phase);
        }
        sig = unchecked(sig * 31 + m_GwOverlayMembers.Count);
        if (sig == int.MinValue) sig++; // Sentinel freihalten
        return sig;
    }

    private void RefreshGwOverlayMembers()
    {
        m_GwOverlayMembers.Clear();
        m_GwOverlayAllZero = false;
        m_GwOverlayGroupId = 0;
        m_GwOverlayMembersTime = UnityEngine.Time.realtimeSinceStartup;
        if (m_SyncGroupSystem == null || m_SelectedEntity == Entity.Null || !EntityManager.Exists(m_SelectedEntity))
            return;
        if (!EntityManager.TryGetComponent(m_SelectedEntity, out CustomTrafficLights ctl) || ctl.m_SyncGroupId == 0)
            return;
        m_GwOverlayGroupId = ctl.m_SyncGroupId;
        var infos = m_SyncGroupSystem.GetIntersectionsInGroup(ctl.m_SyncGroupId); // Index/Referenz: EINE Formel-Quelle mit GetMainPanel
        ushort referenceOffset = 0;
        for (int i = 0; i < infos.Count; i++)
        {
            if (infos[i].IsReference) { referenceOffset = infos[i].CycleOffset; break; }
        }
        bool allZero = infos.Count > 0;
        for (int i = 0; i < infos.Count; i++)
        {
            int rel = infos[i].CycleOffset - referenceOffset; // V211-Formel (GetMainPanel: relativeOffset)
            if (rel < 0) rel = 0;
            if (rel != 0) allZero = false;
            m_GwOverlayMembers.Add(new GwOverlayMember
            {
                m_Entity = infos[i].Entity,
                m_Index = infos[i].Index,
                m_IsReference = infos[i].IsReference,
                m_RelOffset = rel,
            });
        }
        m_GwOverlayAllZero = allZero;
    }

    // Aus RedrawGizmo (vor BuildLineMesh). V443.38 Perf: GEOMETRIE-CACHE — der teure Rebuild
    // (EntityManager-Lookups, SubLane-Iteration) laeuft NUR bei Signaturwechsel (Phasenaenderung,
    // Selektionswechsel, Gruppenwechsel, Tab-Oeffnen). V443.39 (B-6): SimulationUpdate feuert
    // RedrawGizmo nur noch bei Signatur-Aenderung, identische Aufrufe werden komplett uebersprungen.
    // Replay-Kosten: ~3-5ms (Terrain-Sampling in AddRing/AddBezier, B-4 Finding), nicht 0.1ms.
    // Selektions-Ring = IMMER LIVE (muss bei Wechsel sofort stimmen, S4).
    private void DrawGroupPhaseOverlay()
    {
        bool wanted = GwOverlayWanted;
        m_GwOverlayDrawn = wanted;
        if (!wanted)
            return;
        // S4: Selektionswechsel invalidiert den Cache (Lanes-Skip muss zur AKTUELLEN Selektion passen)
        if (m_SelectedEntity != m_GwCacheSelectedEntity) m_GwCacheDirty = true;
        // Signatur pruefen (Phasenwechsel irgendeines Mitglieds)
        int sig = ComputeGwOverlaySignature();
        if (sig != m_GwOverlayPhaseSig) m_GwCacheDirty = true;
        if (m_GwCacheDirty)
        {
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                RebuildOverlayCache();
                m_GwOverlayPhaseSig = sig;
                m_GwCacheSelectedEntity = m_SelectedEntity;
                m_GwCacheDirty = false;
            }
            catch (System.Exception ex)
            {
                // Self-Healing: Cache bleibt dirty => naechster Frame versucht es erneut.
                // Listen wurden in RebuildOverlayCache am Anfang gecleart => leerer Replay = keine Ringe/Lanes.
                m_GwCachedRings.Clear();
                m_GwCachedLanes.Clear();
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[GW-Dashboard] overlay rebuild failed: {ex.Message}");
            }
            float ms = (float)((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            if (ms > m_GwOverlayDrawMaxMs) m_GwOverlayDrawMaxMs = ms;
        }
        // Replay: reine Daten-Iteration, keine Lookups
        for (int i = 0; i < m_GwCachedRings.Count; i++)
        {
            var r = m_GwCachedRings[i];
            m_RenderSystem.AddRing(r.m_Pos, r.m_Radius, r.m_Thickness, r.m_Color);
        }
        for (int i = 0; i < m_GwCachedLanes.Count; i++)
        {
            var l = m_GwCachedLanes[i];
            m_RenderSystem.AddBezier(l.m_Bezier, l.m_Color, l.m_Length, l.m_Width);
        }
        // Selektions-Ring IMMER live (S4: sofort korrekt bei Wechsel)
        if (EntityManager.Exists(m_SelectedEntity) && EntityManager.TryGetComponent(m_SelectedEntity, out Node selNode))
        {
            float selRadius = GW_RING_RADIUS_FALLBACK;
            if (EntityManager.TryGetComponent(m_SelectedEntity, out NodeGeometry selGeo))
            {
                float3 ext = selGeo.m_Bounds.max - selGeo.m_Bounds.min;
                selRadius = math.clamp(math.max(ext.x, ext.z) * 0.5f * 0.9f, GW_RING_RADIUS_MIN, GW_RING_RADIUS_MAX);
            }
            m_RenderSystem.AddRing(selNode.m_Position, selRadius + 2.0f, 0.7f, GW_RING_SELECTED);
        }
    }

    // V443.38 Perf: Cache-Rebuild — ALLE Lookups hier, nur bei echter Aenderung.
    private void RebuildOverlayCache()
    {
        m_GwCachedRings.Clear();
        m_GwCachedLanes.Clear();
        uint groupId = EntityManager.TryGetComponent(m_SelectedEntity, out CustomTrafficLights selCtl) ? selCtl.m_SyncGroupId : 0u;
        if (groupId != m_GwOverlayGroupId || UnityEngine.Time.realtimeSinceStartup - m_GwOverlayMembersTime > GW_MEMBERS_REFRESH_S)
            RefreshGwOverlayMembers();
        int lanes = 0;
        for (int mIdx = 0; mIdx < m_GwOverlayMembers.Count; mIdx++)
        {
            GwOverlayMember member = m_GwOverlayMembers[mIdx];
            Entity e = member.m_Entity;
            if (!EntityManager.Exists(e) || !EntityManager.TryGetComponent(e, out Node node))
                continue;
            bool isSelected = e == m_SelectedEntity;
            float radius = GW_RING_RADIUS_FALLBACK;
            if (EntityManager.TryGetComponent(e, out NodeGeometry geo))
            {
                float3 ext = geo.m_Bounds.max - geo.m_Bounds.min;
                radius = math.clamp(math.max(ext.x, ext.z) * 0.5f * 0.9f, GW_RING_RADIUS_MIN, GW_RING_RADIUS_MAX);
            }
            // M-3: Ring-Farbe nach relOffset==0 (Panel-Formel) statt IsReference — EINE Formel-Quelle.
            Color ringColor = m_GwOverlayAllZero ? GW_RING_SYNC : (member.m_RelOffset == 0 ? GW_RING_REF : GW_RING_MEMBER);
            m_GwCachedRings.Add(new CachedRing { m_Pos = node.m_Position, m_Radius = radius, m_Thickness = GW_RING_THICKNESS, m_Color = ringColor });
            if (isSelected)
                continue; // Lanes der Selektion zeichnet der Bestand; Selektions-Ring ist live (s. DrawGroupPhaseOverlay)
            if (!EntityManager.TryGetComponent(e, out TrafficLights tl))
                continue;
            int phaseIdx = tl.m_CurrentSignalGroup - 1;
            if (phaseIdx < 0 || phaseIdx > 15)
                continue;
            Color laneColor = phaseIdx == 0 ? GW_LANE_SYNC : GW_LANE_OTHER;
            if (!EntityManager.TryGetBuffer<SubLane>(e, true, out var subLanes))
                continue;
            foreach (var subLane in subLanes)
            {
                if (!TryGetGizmoLane(subLane.m_SubLane, out var laneSignal, out var curve))
                    continue;
                if ((laneSignal.m_GroupMask & 1 << phaseIdx) == 0)
                    continue;
                // V443.46 (Jens [1b]): Yield-Lanes (ExtraLaneSignal.m_YieldGroupMask) in BLAU —
                // wie bei der selektierten Kreuzung (Overlay.cs). Hauptfahrtrichtungen in der
                // Phase-Farbe (Gruen/Amber-Gold), Yield-Spuren als solche erkennbar.
                Color thisLaneColor = laneColor;
                if (EntityManager.TryGetComponent<ExtraLaneSignal>(subLane.m_SubLane, out var extraSig)
                    && (extraSig.m_YieldGroupMask & 1 << phaseIdx) != 0)
                {
                    thisLaneColor = new Color(0.392f, 0.549f, 0.784f, 0.75f); // SIGNAL_BLUE
                }
                m_GwCachedLanes.Add(new CachedLane { m_Bezier = curve.m_Bezier, m_Color = thisLaneColor, m_Length = curve.m_Length, m_Width = 0.18f });
                lanes++;
            }
        }
        // V443.46: Bruchstellen-Indikator ENTFERNT — die 1-Hop-Erkennung markierte Segment-
        // Schnittstellen (2-Arm-Nodes ohne Ampel) faelschlich als Bruchpunkte und erreichte
        // den echten Bruchpunkt nicht. Ein korrekter Indikator braucht den vollen Chain-Walk
        // (wie TryGetSyncGroupThroughChain) mit 2-Arm-Durchlauf — eigener Feature-Bau, nicht Quick-Fix.
        m_GwOverlayLastLanes = lanes;
    }

    // Debug-Kennzahl (1 Zeile je ~5 s bei offenem Dashboard, aus dem 1-Hz-Dashboard-Takt in OnUpdate):
    // Mitglieder x gezeichnete Lanes + Max-Bauzeit des Overlays (Beweiszahl fuer die Rebuild-Kosten).
    private void LogGwOverlayStats()
    {
        if (!Mod.IsDebugLoggingEnabled || !GwOverlayWanted)
            return;
        if (++m_GwOverlayLogCounter < 5)
            return;
        m_GwOverlayLogCounter = 0;
        Mod.LogDebug($"[GW-Dashboard V443.38] overlay group={m_GwOverlayGroupId} members={m_GwOverlayMembers.Count} lanes={m_GwOverlayLastLanes} allZero={m_GwOverlayAllZero} drawMax={m_GwOverlayDrawMaxMs:F2}ms");
        m_GwOverlayDrawMaxMs = 0f;
    }
}
