// V442.37 (AGG-SPLIT, Schiffsbau-Modus — Zessons: "ALL diese Pattern, dass eine Kamerabewegung das ganze
// System unter Beschuss nimmt, duerfen nicht bestehen"). Befund Testrunde 16 [SICHER]: der Aggregate-Job
// (ein Single-Thread-IJob mit ECS-Lookups an base.Dependency) wird von Sim-Writern/Structural Changes
// noch im selben Frame zu Ende gezwungen — Agg=80..175 ms/1F, FrameMax ~ Agg+10..40 ms (193/194 Zeilen).
// Pass 1 (die Arbeit je Edge/Node) laeuft deshalb jetzt PARALLEL:
//   CandidateCollectJob (IJob)       : Tree-Walk -> Kandidaten (Cull, Filter, FOKUS-SORTIERUNG, Cap)
//   FlowIterateJob (IJobParallelForBatch): eine RiverIterator-Kopie je Batch, Ergebnisse je Item in einen
//                                      NativeStream (foreachIndex = Item = Fokus-Rang)
//   AggregateFlowJob (IJob, bisher)  : MERGE in Fokus-Ordnung mit den Budgets + Pass 2/3 + GW-Anker + Hotspots
// Design + Beweis: workspace/2026-08-19/V442_37_Agg_Split_Design.md. Doktrin 6 "Kamera-Beschuss".
using C2VM.TrafficToolEssentials.Components; // CustomTrafficLights (Iterator-Lookup)
using Colossal.Collections;              // NativeQuadTree<,>, INativeQuadTreeIterator<,>, IUnsafeQuadTreeIterator<,>
using Colossal.Mathematics;              // Bounds2, MathUtils
using Game.Common;                       // QuadTreeBoundsXZ, Deleted
using Game.Net;                          // Road, Curve, Edge, ...
using Game.Prefabs;                      // NetCompositionData
using Game.Tools;                        // Temp
using System.Collections.Generic;        // IComparer<>
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe; // V442.38: NativeSetThreadIndex (Parallelitaets-Beweis)
using Unity.Entities;
using Unity.Jobs;
using Unity.Mathematics;

namespace C2VM.TrafficToolEssentials.Systems.FlowRivers;

public partial class FlowRiversSystem
{
    // Kandidat des Pass 1: Road-Edge oder Road-Node im Cull-Bereich, nach Fokus-Distanz sortiert.
    private struct FlowCandidate
    {
        public Entity m_Entity;
        public float m_DistSq;   // XZ-Abstand^2 Item-Bounds-Mitte -> Fokus (Sortierschluessel)
        public byte m_IsNode;    // 1 = Road-Node (ProcessNode-Pfad), 0 = Edge
    }

    // Deterministische Ordnung: Distanz, bei Gleichstand Entity-Index (Sort ist nicht stabil).
    private struct FlowCandidateCmp : IComparer<FlowCandidate>
    {
        public int Compare(FlowCandidate a, FlowCandidate b)
        {
            if (a.m_DistSq < b.m_DistSq) return -1;
            if (a.m_DistSq > b.m_DistSq) return 1;
            return a.m_Entity.Index.CompareTo(b.m_Entity.Index);
        }
    }

    // Leichter Tree-Iterator (BEIDE Interfaces wie alle Vanilla-Iteratoren, GAP-03): nur Cull + Filter +
    // Distanz. Die Filter sind DIESELBEN wie am Kopf von RiverIterator.IterateEntity (dort defensiv wiederholt).
    private struct CandidateCollector : INativeQuadTreeIterator<Entity, QuadTreeBoundsXZ>, IUnsafeQuadTreeIterator<Entity, QuadTreeBoundsXZ>
    {
        public Bounds2 m_CullBounds;
        public float2 m_FocusXZ;
        public ComponentLookup<Deleted> m_DeletedLookup;
        public ComponentLookup<Temp> m_TempLookup;
        public ComponentLookup<Road> m_RoadLookup;
        public ComponentLookup<Curve> m_CurveLookup;
        public ComponentLookup<Game.Net.Node> m_NodeLookup;
        public NativeList<FlowCandidate> m_Out;

        public bool Intersect(QuadTreeBoundsXZ bounds)
        {
            return MathUtils.Intersect(bounds.m_Bounds.xz, m_CullBounds);
        }

        public void Iterate(QuadTreeBoundsXZ bounds, Entity entity)
        {
            // G4c: Leaf-Level-Bounds-Recheck — Intersect() feuert auf Quad-NODE-Ebene!
            if (!MathUtils.Intersect(bounds.m_Bounds.xz, m_CullBounds))
                return;
            // Der Net-Tree mischt Edges/Nodes/Orphans/Zaeune/Gleise (M2/N17) — hart filtern:
            if (m_DeletedLookup.HasComponent(entity) || m_TempLookup.HasComponent(entity))
                return;
            if (!m_RoadLookup.HasComponent(entity))
                return;
            byte isNode;
            if (m_CurveLookup.HasComponent(entity))
                isNode = 0;                                  // Edge (Road + Curve)
            else if (m_NodeLookup.HasComponent(entity))
                isNode = 1;                                  // Road-Node (V427.9: Kreuzungs-Split)
            else
                return;
            float2 c = (bounds.m_Bounds.min.xz + bounds.m_Bounds.max.xz) * 0.5f;
            m_Out.Add(new FlowCandidate { m_Entity = entity, m_DistSq = math.distancesq(c, m_FocusXZ), m_IsNode = isNode });
        }
    }

    // Stufe 1: Kandidaten sammeln, nach Fokus sortieren, deckeln. Nullt zugleich die Pass-1-Diag-Arrays
    // (der Import im Merge summiert ueber ALLE Item-Segmente; nicht begonnene Batches muessen 0 liefern).
    [BurstCompile]
    private struct CandidateCollectJob : IJob
    {
        [ReadOnly] public NativeQuadTree<Entity, QuadTreeBoundsXZ> m_Tree;
        [ReadOnly] public Bounds2 m_CullBounds;
        [ReadOnly] public float2 m_FocusXZ;
        [ReadOnly] public int m_Cap;                      // adaptiver Kandidaten-Deckel (s. System, CAND_CAP_*)
        [ReadOnly] public ComponentLookup<Deleted> m_DeletedLookup;
        [ReadOnly] public ComponentLookup<Temp> m_TempLookup;
        [ReadOnly] public ComponentLookup<Road> m_RoadLookup;
        [ReadOnly] public ComponentLookup<Curve> m_CurveLookup;
        [ReadOnly] public ComponentLookup<Game.Net.Node> m_NodeLookup;
        public NativeList<FlowCandidate> m_Out;
        public NativeArray<int> m_DiagInt;              // Pass-1-Diag (Item-Segmente), hier genullt
        public NativeArray<float> m_DiagFlt;
        public NativeArray<int> m_DiagStats;             // Slot DIAG_CAND_TOTAL (Kandidaten vor Cap) / DIAG_CAND_USED (nach Cap)

        public void Execute()
        {
            m_Out.Clear();
            for (int i = 0; i < m_DiagInt.Length; i++) m_DiagInt[i] = 0;
            for (int i = 0; i < m_DiagFlt.Length; i++) m_DiagFlt[i] = 0f;
            CandidateCollector c = new CandidateCollector
            {
                m_CullBounds = m_CullBounds,
                m_FocusXZ = m_FocusXZ,
                m_DeletedLookup = m_DeletedLookup,
                m_TempLookup = m_TempLookup,
                m_RoadLookup = m_RoadLookup,
                m_CurveLookup = m_CurveLookup,
                m_NodeLookup = m_NodeLookup,
                m_Out = m_Out,
            };
            m_Tree.Iterate(ref c);
            m_DiagStats[DIAG_CAND_TOTAL] = m_Out.Length;
            m_Out.Sort(new FlowCandidateCmp());
            if (m_Out.Length > m_Cap)
                m_Out.ResizeUninitialized(m_Cap);        // Fokus-fern wird zuerst abgeschnitten (Nahfeld-zuerst-Prinzip, V427.13)
            m_DiagStats[DIAG_CAND_USED] = m_Out.Length;
        }
    }

    // Stufe 2: die eigentliche Arbeit je Entity, PARALLEL. Jeder Batch baut EINE RiverIterator-Kopie mit
    // batch-lokalen Temp-Containern (Vanilla-Praezedenz fuer Temp im Job: CriminalSystem.cs:669) und schreibt
    // je Item [nBands, RawBand..., nGw, GwSegment...] in den Stream (foreachIndex = Item-Index = Fokus-Rang).
    // Die Diag-Zaehler der Kopie gehen am Batch-Ende in das Segment des ERSTEN Items (Segment-Index = startIndex:
    // eindeutig je Execute-Aufruf, ohne Annahme ueber Batch-Ausrichtung); der Merge summiert ueber alle Items.
    // Batches jenseits der Kandidaten-Laenge returnen sofort — so braucht der Schedule keinen Main-Thread-
    // Complete zwischen Collect und Iterate (ScheduleBatch laeuft ueber CAND_CAP_MAX).
    [BurstCompile]
    private struct FlowIterateJob : IJobParallelForBatch
    {
        [ReadOnly] public NativeList<FlowCandidate> m_Candidates;
        public NativeStream.Writer m_Stream;
        [NativeDisableParallelForRestriction] public NativeArray<int> m_DiagInt;     // disjunkte Item-Segmente je Batch
        [NativeDisableParallelForRestriction] public NativeArray<float> m_DiagFlt;
        // V442.38 (DIAGNOSE T17 — Zessons: "konkrete Zahlen statt Bilder"): PARALLELITAETS-BEWEIS. Das Job-System
        // setzt m_ThreadIndex je ausfuehrendem Thread (gleicher Mechanismus, mit dem NativeStream.Writer seine
        // Bloecke verteilt — laeuft der Writer, laeuft auch das). Jeder NICHT-leere Batch zaehlt in seinem
        // Thread-Slot; der Main-Thread liest danach: wie viele Threads hatten Arbeit, wie ungleich verteilt,
        // und wie viele Batches liefen auf Index 0. [ANNAHME, Unity-Doku] Index 0 = Main-Thread: Batches dort
        // heissen, der Main-Thread hat im (erzwungenen) Complete selbst mitgearbeitet = der Stall, den der
        // Split abschaffen soll. Kein Race: ein Thread fuehrt Batches nacheinander aus, verschiedene Threads
        // treffen verschiedene Slots. Laenge = JobsUtility.MaxJobThreadCount, Clamp als Zweitverteidigung.
#pragma warning disable CS0649 // V442.38: wird vom Job-System gesetzt, nie im Code — bewusst KEIN public (Init-Checker) und keine CS0649-Crash-Klasse (kein Lookup)
        [NativeSetThreadIndex] private int m_ThreadIndex;
#pragma warning restore CS0649
        [NativeDisableParallelForRestriction] public NativeArray<int> m_ThreadBatches;
        // ---- Iterator-Eingaben (Spiegel der AggregateFlowJob-Felder; Init-Liste unten = die bisherige aus Execute) ----
        [ReadOnly] public float4 m_TimeFactors;
        [ReadOnly] public FlowRiversOptions m_Options;
        public bool m_DiagVerbose;
        [ReadOnly] public NativeParallelHashMap<Entity, float2> m_EdgeStats;
        [ReadOnly] public ComponentLookup<Road> m_RoadLookup;
        [ReadOnly] public ComponentLookup<Curve> m_CurveLookup;
        [ReadOnly] public ComponentLookup<Composition> m_CompositionLookup;
        [ReadOnly] public ComponentLookup<NetCompositionData> m_PrefabCompositionData;
        [ReadOnly] public ComponentLookup<Game.Prefabs.PrefabRef> m_PrefabRefLookup;
        [ReadOnly] public ComponentLookup<Game.Prefabs.NetLaneData> m_NetLaneDataLookup;
        [ReadOnly] public ComponentLookup<Deleted> m_DeletedLookup;
        [ReadOnly] public ComponentLookup<Temp> m_TempLookup;
        [ReadOnly] public ComponentLookup<Game.Net.Pollution> m_PollutionLookup;
        [ReadOnly] public ComponentLookup<Edge> m_EdgeLookup;
        [ReadOnly] public ComponentLookup<Game.Net.EdgeGeometry> m_EdgeGeometryLookup;
        [ReadOnly] public ComponentLookup<CustomTrafficLights> m_CustomTrafficLightsLookup;
        [ReadOnly] public BufferLookup<Game.Net.SubLane> m_SubLaneLookup;
        [ReadOnly] public ComponentLookup<EdgeLane> m_EdgeLaneLookup;
        [ReadOnly] public ComponentLookup<MasterLane> m_MasterLaneLookup;
        [ReadOnly] public ComponentLookup<LaneFlow> m_LaneFlowLookup;
        [ReadOnly] public ComponentLookup<Game.Net.Node> m_NodeLookup;
        [ReadOnly] public ComponentLookup<Game.Net.NodeLane> m_NodeLaneLookup;
        [ReadOnly] public ComponentLookup<Game.Net.Elevation> m_ElevationLookup;
        [ReadOnly] public ComponentLookup<Game.Net.CarLane> m_CarLaneLookup;
        [ReadOnly] public BufferLookup<Game.Net.ConnectedEdge> m_ConnectedEdgeLookup;
        [ReadOnly] public ComponentLookup<Game.Net.Lane> m_LaneLookup;
        public float m_PollutionNormIn;
        public float m_VolumeCapacity;

        public void Execute(int startIndex, int count)
        {
            int n = m_Candidates.Length;
            if (startIndex >= n)
                return;
            m_ThreadBatches[math.clamp(m_ThreadIndex, 0, m_ThreadBatches.Length - 1)]++; // V442.38: nur echte Batches
            int end = math.min(startIndex + count, n);
            NativeList<RawBand> bands = new NativeList<RawBand>(64, Allocator.Temp);
            NativeList<GwSegment> gwOut = new NativeList<GwSegment>(8, Allocator.Temp);
            NativeParallelHashMap<Entity, int> armCache = new NativeParallelHashMap<Entity, int>(256, Allocator.Temp);
            NativeParallelHashMap<Entity, uint2> gwCache = new NativeParallelHashMap<Entity, uint2>(256, Allocator.Temp); // V443.38: uint2 (Gruppe, Richtungs-Hint+1)
            RiverIterator iter = new RiverIterator
            {
                m_TimeFactors = m_TimeFactors,
                m_Options = m_Options,   // V427.1
                m_DiagVerbose = m_DiagVerbose, // V441.47: Gate der teuren Erhebungen
                m_RawBands = bands,            // V442.37: BATCH-lokal (Temp), je Item geleert
                m_RoadLookup = m_RoadLookup,
                m_CurveLookup = m_CurveLookup,
                m_CompositionLookup = m_CompositionLookup,
                m_PrefabCompositionData = m_PrefabCompositionData,
                m_PrefabRefLookup = m_PrefabRefLookup,       // V441.36
                m_NetLaneDataLookup = m_NetLaneDataLookup,   // V441.36
                m_DeletedLookup = m_DeletedLookup,
                m_TempLookup = m_TempLookup,
                m_PollutionLookup = m_PollutionLookup, // V427.4
                m_EdgeLookup = m_EdgeLookup, // V427.4: Feature 3
                m_EdgeGeometryLookup = m_EdgeGeometryLookup, // V442.32
                m_GwOut = gwOut,               // V442.37: BATCH-lokal (Temp), je Item geleert
                m_GwEdgeGroupCache = gwCache,  // V442.33; V442.37: BATCH-lokal (Temp)
                m_CustomTrafficLightsLookup = m_CustomTrafficLightsLookup, // V427.4: Feature 3
                m_SubLaneLookup = m_SubLaneLookup, // V427.6
                m_EdgeLaneLookup = m_EdgeLaneLookup, // V427.6
                m_MasterLaneLookup = m_MasterLaneLookup, // V427.6
                m_LaneFlowLookup = m_LaneFlowLookup, // V427.6
                m_EdgeStats = m_EdgeStats, // V427.7
                m_NodeLookup = m_NodeLookup, // V427.9
                m_NodeLaneLookup = m_NodeLaneLookup, // V427.9
                m_ElevationLookup = m_ElevationLookup, // V427.9
                m_CarLaneLookup = m_CarLaneLookup, // V427.11
                m_ConnectedEdgeLookup = m_ConnectedEdgeLookup, // V427.16
                m_LaneLookup = m_LaneLookup, // V427.19
                m_ArmCountCache = armCache,    // V427.21 (C1); V442.37: BATCH-lokal (Temp)
                m_DiagNodesSkippedBudget = 0, // V427.22 (P4)
                m_DiagConnectorArmMiss = 0,   // V427.22 (P4)
                m_DiagUTurnGuardDropped = 0,  // V427.22 (P4)
                m_DiagTrimmExtreme = 0,       // V427.23b
                m_DiagEdgeBudgetDrop = 0,     // V427.23b
                m_DiagSplitLaneDirs = 0,      // V441.21 (g): Richtungen mit Lane-Teilstuecken
                m_DiagPhantomLanes100 = 0,    // V441.21 (h): ueberzaehlte Spuren x100
                m_DiagLaneCurveUsed = 0,      // V441.23 (j): Edge-Richtungen auf echter Lane-Geometrie
                m_DiagLaneCurveFallback = 0,  // V441.23 (j): ... und auf altem Skalar-Offset
                m_DiagLaneCurveSampled = 0,   // V441.29: ... und auf dem Teilstueck-Fit
                m_DiagFitResidMaxCm = 0,      // V442.15: max. Residuum des tangenten-gebundenen Fits
                m_DiagFitResidSumCm = 0,      // V442.20: + Summe/n => Mittel (Max allein ist nicht deutbar)
                m_DiagFitResidN = 0,
                m_DiagLaneVisits = 0,         // V441.39: Arbeitsmenge des Agg-Jobs (Edge-Lanes)
                m_DiagArmLaneVisits = 0,
                m_DiagLaneDevSum = 0,          // V441.104 (Lane-Diagnose)
                m_DiagPassLoftSeen = 0,        // V442.6 [1b]: Pass-Through-Loft-Quote
                m_DiagPassLoftHit = 0,
                m_DiagLoftDegen = 0,           // V442.8 [2]: Zickzack-Fang-Quote
                m_DiagLoftBands = 0,
                m_DiagLaneDevN = 0,
                m_DiagLoadSaturated = 0,      // V441.25 (l): Baender im Volumen-Clamp
                m_DiagLoadTotal = 0,          // V441.25 (l): Grundgesamtheit dazu
                m_DiagLoadMax100 = 0,         // V441.25 (l): groesste Roh-Last x100
                m_PollutionMaxSeen = 0f,      // V441.5: Max-Akkumulator dieses Laufs
                m_PollutionNormIn = m_PollutionNormIn, // V441.5: Norm des VORIGEN Laufs (0 = unkalibriert)
                m_DiagLoadRelSum = 0f,         // V441.29: Mittelwert-Akkumulator
                m_DiagLoadRelByLanes = float4.zero,  // V441.30: Last je Spurzahl-Klasse
                m_DiagLoadCountByLanes = int4.zero,
                m_VolumeCapacity = m_VolumeCapacity, // V441.26/29: fester Anker (Vanilla-abgeleitet oder Konstante)
            };
            for (int i = startIndex; i < end; i++)
            {
                bands.Clear();
                gwOut.Clear();
                iter.IterateEntity(m_Candidates[i].m_Entity);
                m_Stream.BeginForEachIndex(i);
                m_Stream.Write(bands.Length);
                for (int k = 0; k < bands.Length; k++)
                    m_Stream.Write(bands[k]);
                m_Stream.Write(gwOut.Length);
                for (int k = 0; k < gwOut.Length; k++)
                    m_Stream.Write(gwOut[k]);
                m_Stream.EndForEachIndex();
            }
            iter.ExportDiag(m_DiagInt, m_DiagFlt, startIndex);
            bands.Dispose();
            gwOut.Dispose();
            armCache.Dispose();
            gwCache.Dispose();
        }
    }

    // V442.38 (DIAGNOSE T17b — PHASEN-STEMPEL): Der Frame-Poll (IsCompleted je OnUpdate) ist auf schnellen Maschinen
    // strukturell blind — Testrunde 17: die GESAMTE Kette war in < 1 Frame durch (C=I=M=R, alle 1F), also keine
    // Phasen-Dauer messbar, und genau die braucht die Hochrechnung auf schwaechere Rechner (Iterate skaliert mit der
    // Worker-Zahl, Merge/Ribbon nicht). Dieser Job ist BEWUSST NICHT Burst-kompiliert: Stopwatch.GetTimestamp ist
    // managed (QueryPerformanceCounter, thread-sicher) und in Burst nicht verfuegbar; ein Mono-Job in einer Burst-
    // Kette ist fuer das Job-System gewoehnlich (Handles, keine Code-Art). Kosten: ein Schedule je Stempel (~us).
    // Kette: Collect -> [C] -> Iterate -> [I] -> Merge -> [M] -> Ribbon -> [R]; Referenz = m_ChainStartTicks (main,
    // VOR dem ersten Schedule). Gelesen main-thread im Upload-Poll hinter m_RibbonHandle(=R).Complete().
    // V442.41 (Logging-Clean-up): NUR bei aktivem Debug-Logging in der Kette (FlowRiversSystem, stampChain) — in
    // Production werden die Handles direkt durchgereicht; m_RibbonHandle ist dann der Ribbon-Job selbst.
    private struct PhaseStampJob : IJob
    {
        public NativeArray<long> m_Out;
        public int m_Slot;
        public void Execute() { m_Out[m_Slot] = System.Diagnostics.Stopwatch.GetTimestamp(); }
    }
}
