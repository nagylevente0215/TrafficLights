#region Assembly Game, Version=0.0.0.0, Culture=neutral, PublicKeyToken=null
// location unknown
// Decompiled with ICSharpCode.Decompiler 9.1.0.7988
#endregion

using System.Collections.Generic; // V445.5: Pool-Listen der Signal-Diagnose (nur bei Debug befuellt)
using System.Runtime.CompilerServices;
using Colossal.Collections;
using Colossal.Mathematics;
using Game.Common;
using Game.Objects;
using Game.Pathfind;
using Game.Prefabs;
using Game.Simulation;
using Game.Tools;
using Unity.Burst;
using Unity.Burst.Intrinsics;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe; // V459.2.0: [NativeSetThreadIndex] (MASK-DIAG, Muster FlowRivers V442.38)
using Unity.Entities;
using Unity.Entities.Internal;
using Unity.Jobs;
using Unity.Jobs.LowLevel.Unsafe; // V459.2.0: JobsUtility.MaxJobThreadCount (Groesse des MASK-DIAG-Arrays)
using Unity.Mathematics;
using UnityEngine.Scripting;

using Colossal.Entities; // V445.4: EntityManager.TryGetBuffer-Extension (HealCustomTrafficLightsAfterLoad)
using Colossal.Serialization.Entities;
using Game;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Utils;

using TrafficLights = Game.Net.TrafficLights;
using MasterLane = Game.Net.MasterLane;
using SlaveLane = Game.Net.SlaveLane;
using Curve = Game.Net.Curve;
using Node = Game.Net.Node;
using Lane = Game.Net.Lane;
using LaneOverlap = Game.Net.LaneOverlap;
using ConnectedEdge = Game.Net.ConnectedEdge;
using LaneSignal = Game.Net.LaneSignal;
using CarLane = Game.Net.CarLane;
using PedestrianLane = Game.Net.PedestrianLane;
using SecondaryLane = Game.Net.SecondaryLane;
using Edge = Game.Net.Edge;
using TrafficLightFlags = Game.Net.TrafficLightFlags;
using EdgeIterator = Game.Net.EdgeIterator;
using EdgeIteratorValue = Game.Net.EdgeIteratorValue;
using SubLane = Game.Net.SubLane;
using PedestrianLaneFlags = Game.Net.PedestrianLaneFlags;
using CarLaneFlags = Game.Net.CarLaneFlags;
using RoadTypes = Game.Net.RoadTypes;
using TrafficLightState = Game.Net.TrafficLightState;
using LaneSignalFlags = Game.Net.LaneSignalFlags;
using LaneSignalType = Game.Net.LaneSignalType; // V445.5: Signal-Diagnose

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation;

// V443.47 (N7, Decomp-Analyse — kein Code geaendert): Verhaeltnis zu Vanillas Game.Net.TrafficLightInitializationSystem.
// Beide Systeme laufen in Modification4B (Decomp Game.Common/SystemOrder.cs:182; Mod.cs SystemSetup:
// UpdateBefore<Patched, Vanilla>), beide mit Query All=TrafficLights + Any=Updated (Decomp :731-735 vs. OnCreate
// unten). Dass Vanilla-Init TTEs LaneSignal-Masken NICHT ueberschreibt, sichern ZWEI Schalter in Mod.cs — nicht die
// Reihenfolge:
//   NORMALMODUS (Kompat-Option aus, Default): Mod.SetCompatibilityMode(false) setzt Vanilla-Init UND Vanillas
//     TrafficLightSystem auf Enabled=false (Mod.cs SetCompatibilityMode; initial am Ende von SystemSetup). Vanilla-
//     Init laeuft NIE. Dieses System initialisiert JEDE TrafficLights+Updated-Node — auch nie angefasste OHNE
//     CustomTrafficLights: fuer deren Chunks ist customTrafficLightsArray leer, Execute faellt auf ModDefault und
//     leitet das Pattern aus den Settings ab (m_DefaultSplitPhasing / AlwaysGreenKerbsideTurn / ExclusivePedestrian).
//     Die CTL-Komponente wird dabei NICHT angelegt (Rueckschreiben nur in vorhandene Arrays) — die Node bleibt
//     "unberuehrt", das Default-Pattern wird bei jedem Re-Init neu aus den Settings gelesen (Settings-Aenderung +
//     m_ForceNodeUpdate greift sofort). Nur EIN Schreiber => kein Race.
//   KOMPAT-MODUS (Kompat-Option an): Vanilla-Init ist Enabled, seine private m_TrafficLightsQuery traegt aber per
//     Reflection None=CustomTrafficLights (Mod.cs SystemSetup, EntityQueryUtils.UpdateEntityQuery); dieses System
//     filtert umgekehrt All+=CustomTrafficLights (SetCompatibilityMode unten). Disjunkte Mengen => kein Schreiber-
//     Konflikt; UpdateBefore ist nur Zusatzsicherung. Nie angefasste Nodes bekommen Vanilla-Init (Vanilla-Pattern) —
//     DefaultSplitPhasing greift dort BEWUSST nicht (Options-Text CompatibilityModeDesc: "City-wide default settings
//     are not applied in compatibility mode"). Schlaegt der Reflection-Zugriff fehl (Feld umbenannt), wirft
//     EntityQueryUtils beim Mod-Load (NullReference auf fieldInfo) — laut, kein stilles Race.
// Vanilla-Init selbst (Decomp Execute :137-179) ueberschreibt m_GroupMask/m_Default jeder von FillLaneBuffers (:285-365,
// Signal-Lanes ohne SecondaryLane, Slaves ueber die Master-Range) erfassten Lane (:587-607) — liefe es auf einer
// TTE-Node, waeren TTEs Masken weg und die ExtraLaneSignal-Semantik (Yield/IgnorePriority) verwaist. Deshalb duerfen
// die beiden Schalter (Enabled + None=CTL) nie ohne Ersatz entfernt werden.
[CompilerGenerated]
public partial class PatchedTrafficLightInitializationSystem : Game.GameSystemBase
{
    private struct LaneGroup
    {
        public float2 m_StartDirection;

        public float2 m_EndDirection;

        public int2 m_LaneRange;

        public int m_GroupIndex;

        public ushort m_GroupMask;

        public bool m_IsStraight;

        public bool m_IsCombined;

        public bool m_IsUnsafe;

        public bool m_IsTrack;

        public bool m_IsWaterway;

        public bool m_IsPedestrian;
    }

    // V284: BurstCompile RE-ENABLED - disabling caused memory leaks (JobTempAlloc)
    // BitDefender false positive is acceptable - all major AV scanners report clean
    [BurstCompile]
    public struct InitializeTrafficLightsJob : IJobChunk
    {
        [ReadOnly]
        public EntityTypeHandle m_EntityType;

        [ReadOnly]
        public ComponentTypeHandle<Owner> m_OwnerType;

        [ReadOnly]
        public BufferTypeHandle<SubLane> m_SubLaneType;

        [ReadOnly]
        public BufferTypeHandle<Game.Objects.SubObject> m_SubObjectType;

        public ComponentTypeHandle<TrafficLights> m_TrafficLightsType;

        [ReadOnly]
        public ComponentLookup<MasterLane> m_MasterLaneData;

        [ReadOnly]
        public ComponentLookup<SlaveLane> m_SlaveLaneData;

        [ReadOnly]
        public ComponentLookup<CarLane> m_CarLaneData;

        [ReadOnly]
        public ComponentLookup<PedestrianLane> m_PedestrianLaneData;

        [ReadOnly]
        public ComponentLookup<SecondaryLane> m_SecondaryLaneData;

        [ReadOnly]
        public ComponentLookup<Curve> m_CurveData;

        [ReadOnly]
        public ComponentLookup<Edge> m_EdgeData;

        [ReadOnly]
        public ComponentLookup<Node> m_NodeData;

        [ReadOnly]
        public ComponentLookup<Lane> m_LaneData;

        [ReadOnly]
        public ComponentLookup<PointOfInterest> m_PointOfInterestData;

        [ReadOnly]
        public ComponentLookup<Temp> m_TempData;

        [ReadOnly]
        public ComponentLookup<Hidden> m_HiddenData;

        [ReadOnly]
        public ComponentLookup<PrefabRef> m_PrefabRefData;

        [ReadOnly]
        public ComponentLookup<CarLaneData> m_PrefabCarLaneData;

        [ReadOnly]
        public ComponentLookup<MoveableBridgeData> m_PrefabMoveableBridgeData;

        [ReadOnly]
        public BufferLookup<SubLane> m_SubLanes;

        [ReadOnly]
        public BufferLookup<LaneOverlap> m_Overlaps;

        [ReadOnly]
        public BufferLookup<ConnectedEdge> m_ConnectedEdges;

        [ReadOnly]
        public BufferLookup<Game.Objects.SubObject> m_SubObjects;

        [NativeDisableParallelForRestriction]
        public ComponentLookup<LaneSignal> m_LaneSignalData;

        public bool m_LeftHandTraffic;

        public TrafficToolEssentialsSettings.Values m_Settings;

        public ExtraTypeHandle m_ExtraTypeHandle;

        public EntityCommandBuffer.ParallelWriter m_CommandBuffer;

        // V459.2.0 (F-0 MASK-DIAG): Zaehler der Masken-Zuordnung (CustomPhaseUtils.ValidateBuffer). Das Array gehoert dem System
        // (PERSISTENT, in OnCreate angelegt, in OnDestroy freigegeben — wird IMMER uebergeben, auch ohne Debug: ein nicht erzeugtes
        // NativeArray im Job-Struct ist im Dev-Build ein Schedule-Fehler) und ist nach Thread-Bloecken zu CustomPhaseUtils.SLOT_COUNT
        // Slots gegliedert: jeder Worker-Thread schreibt NUR seinen Block (Muster FlowRivers m_ThreadBatches, V442.38) — ein Thread
        // fuehrt seine Chunks nacheinander aus, verschiedene Threads treffen verschiedene Bloecke => kein Race, keine Atomics.
        // m_MaskDiagEnabled = Mod.IsDebugLoggingEnabled zum Schedule-Zeitpunkt (einmal gelesen, s. OnUpdate); ohne Debug schreibt der
        // Job NICHTS ins Array, der Main-Thread fasst es nicht an. Der Main-Thread liest/leert es nur nach Dependency.Complete().
        [NativeDisableParallelForRestriction]
        public NativeArray<int> m_MaskDiag;

        public bool m_MaskDiagEnabled;

#pragma warning disable CS0649 // V459.2.0: wird vom Job-System gesetzt, nie im Code — bewusst KEIN public (Init-Checker) und keine CS0649-Crash-Klasse (kein Lookup), s. FlowRiversSystem.AggregateJob.Pass1 (V442.38)
        [NativeSetThreadIndex]
        private int m_ThreadIndex;
#pragma warning restore CS0649

        public void Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            // V218: SAFE try-finally pattern for all NativeList/NativeHashMap allocations
            NativeList<LaneGroup> groups = default;
            NativeList<LaneGroup> vehicleLanes = default;
            NativeList<LaneGroup> pedestrianLanes = default;
            NativeHashMap<PathNode, int> groupIndexMap = default(NativeHashMap<PathNode, int>);
            
            try
            {
            // V284: CRITICAL FIX - Allocator.Temp causes memory leak in parallel jobs!
            groups = new NativeList<LaneGroup>(16, Allocator.TempJob);
            vehicleLanes = new NativeList<LaneGroup>(16, Allocator.TempJob);
            pedestrianLanes = new NativeList<LaneGroup>(16, Allocator.TempJob);
            NativeArray<Entity> nativeArray = chunk.GetNativeArray(m_EntityType);
            NativeArray<Owner> nativeArray2 = chunk.GetNativeArray(ref m_OwnerType);
            NativeArray<TrafficLights> nativeArray3 = chunk.GetNativeArray(ref m_TrafficLightsType);
            BufferAccessor<SubLane> bufferAccessor = chunk.GetBufferAccessor(ref m_SubLaneType);
            BufferAccessor<Game.Objects.SubObject> bufferAccessor2 = chunk.GetBufferAccessor(ref m_SubObjectType);

            NativeArray<CustomTrafficLights> customTrafficLightsArray = chunk.GetNativeArray(ref m_ExtraTypeHandle.m_CustomTrafficLights);
            NativeArray<Entity> entityArray = chunk.GetNativeArray(m_ExtraTypeHandle.m_Entity);
            // V445.9 (Teil 5.2 — [ANNAHME] "ConnectedEdge-Accessor ohne Guard" aufgeloest, [SICHER am Decomp]): JEDE
            // TrafficLights-Entity traegt den ConnectedEdge-Buffer. Einziger Vanilla-Schreiber der Komponente ist
            // NetComponentsSystem (AddComponent :130/:146, RemoveComponent :151), und dessen Execute iteriert
            // ausschliesslich den ConnectedEdge-BufferAccessor des Chunks (:73-77; Query Updated + Node|Edge :288-296) —
            // ohne Buffer keine Iteration, ohne Iteration kein TrafficLights. Nodes bekommen ConnectedEdge ueber das
            // Prefab-Archetype (NetPrefab.GetArchetypeComponents :21-23). Ein leerer Accessor ist damit nur per Fremd-
            // Mod-Schreiber erreichbar; Vanillas TrafficLightSystem greift bei MoveableBridge ebenso ungeprueft auf seinen
            // Accessor zu (TrafficLightSystem.cs:118). Kein Laufzeit-Guard: er waere eine Attrappe (DOKTRIN F-2) und
            // haette keinen sinnvollen Fallback (GetEdgeInfoList/ProcessLanes brauchen die Kanten).
            BufferAccessor<ConnectedEdge> connectedEdgeAccessor = chunk.GetBufferAccessor(ref m_ExtraTypeHandle.m_ConnectedEdge);
            BufferAccessor<EdgeGroupMask> edgeGroupMaskAccessor = chunk.GetBufferAccessor(ref m_ExtraTypeHandle.m_EdgeGroupMask);
            BufferAccessor<SubLaneGroupMask> subLaneGroupMaskAccessor = chunk.GetBufferAccessor(ref m_ExtraTypeHandle.m_SubLaneGroupMask);
            BufferAccessor<CustomPhaseData> customPhaseDataAccessor = chunk.GetBufferAccessor(ref m_ExtraTypeHandle.m_CustomPhaseData);

            for (int i = 0; i < nativeArray3.Length; i++)
            {
                Entity entity = nativeArray[i];
                TrafficLights trafficLights = nativeArray3[i];
                DynamicBuffer<SubLane> subLanes = bufferAccessor[i];
                bool flag = (trafficLights.m_Flags & TrafficLightFlags.LevelCrossing) != 0;
                bool flag2 = false;
                bool isSubNode = false;
                int groupCount = 0;
                MoveableBridgeData moveableBridgeData = default(MoveableBridgeData);
                DynamicBuffer<Game.Objects.SubObject> value2;
                if (flag && CollectionUtils.TryGet(nativeArray2, i, out var value) && FindMoveableBridgeData(entity, value.m_Owner, out moveableBridgeData))
                {
                    flag2 = true;
                    isSubNode = true;
                    trafficLights.m_Flags |= TrafficLightFlags.MoveableBridge | TrafficLightFlags.IsSubNode;
                }
                else if (flag && CollectionUtils.TryGet(bufferAccessor2, i, out value2) && FindMoveableBridgeData(value2, out moveableBridgeData))
                {
                    flag2 = true;
                    trafficLights.m_Flags &= ~TrafficLightFlags.IsSubNode;
                    trafficLights.m_Flags |= TrafficLightFlags.MoveableBridge;
                }
                else
                {
                    trafficLights.m_Flags &= ~(TrafficLightFlags.MoveableBridge | TrafficLightFlags.IsSubNode);
                }

                // V443.47 (N2): redundante Innen-Zuweisung ("? customTrafficLights = customTrafficLightsArray[i]") entfernt —
                // der Zuweisungsausdruck lieferte denselben Wert, den die aeussere Zuweisung ohnehin uebernimmt. Semantik identisch.
                // Chunks OHNE CustomTrafficLights liefern ein leeres Array (Laenge 0) => ModDefault-Zweig unten (s. Kopfkommentar N7).
                CustomTrafficLights customTrafficLights = i < customTrafficLightsArray.Length ? customTrafficLightsArray[i] : new CustomTrafficLights(CustomTrafficLights.Patterns.ModDefault);
                if (customTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.ModDefault)
                {
                    uint defaultPattern = (uint) CustomTrafficLights.Patterns.Vanilla;
                    if (m_Settings.m_DefaultSplitPhasing)
                    {
                        defaultPattern = (uint) CustomTrafficLights.Patterns.SplitPhasing;
                    }
                    if (m_Settings.m_DefaultAlwaysGreenKerbsideTurn)
                    {
                        defaultPattern |= (uint) CustomTrafficLights.Patterns.AlwaysGreenKerbsideTurn;
                    }
                    if (m_Settings.m_DefaultExclusivePedestrian)
                    {
                        defaultPattern |= (uint) CustomTrafficLights.Patterns.ExclusivePedestrian;
                    }
                    customTrafficLights.SetPattern(defaultPattern);
                }
                customTrafficLights.SetPedestrianPhaseGroupMask(0);

                if ((trafficLights.m_Flags & TrafficLightFlags.MoveableBridge) != 0)
                {
                    customTrafficLights.SetPattern(CustomTrafficLights.Patterns.Vanilla);
                }

                PredefinedPatternsProcessor.ResetExtraLaneSignal(ref this, subLanes, ref trafficLights);
                // V445.4 (H-1, ROOT CAUSE User-Report "Ampeln verschwinden bei GW-Aktivierung"): CustomPhase gilt
                // NUR mit >= 1 Phase — FORMEL-SPIEGEL zum V445.3-Gate in PatchedTrafficLightSystem.Execute
                // ("customPhaseDataBufferAccessor[i].Length > 0"); beide Seiten muessen dieselbe Entscheidung
                // treffen. Zwei-Deckel-Befund: PTLS behandelte eine CustomPhase-Node mit 0 Phasen seit V445.3 als
                // Vanilla, dieses System aber weiter als CustomPhase (ProcessLanes mit groupCount=0 => jede
                // Signal-Lane behielt die MaxValue-Default-Maske, m_SignalGroupCount=0). Der PTLS-Vanilla-Pfad lief
                // dann mit Count 0: GetNextSignalGroup liefert 0, alle Lanes Stop, alle Lampen rot, endlos
                // Ongoing(CSG=0) = DAUERROT. Vor V445.3 derselbe Zustand als None<->Beginning-Flicker ("Lichter
                // aus"). Der 0-Phasen-Zustand ist fuer JEDEN User erreichbar (Pattern-Klick CustomPhase legt
                // LEERE Buffer an, UISystem.UIBindings.CallMainPanelUpdatePattern; GW-Button verlangt CustomPhase)
                // und kann in Alt-Saves liegen. Jetzt: 0 Phasen => else-Zweig = regulaere Vanilla-
                // Initialisierung (IsValidPattern liefert fuer CustomPhase default=true, kein Split/PCT-Zweig,
                // FillLaneBuffers + Process*LaneGroups + InitializeTrafficLights mit gefuelltem groups =>
                // Vanilla-Masken + Vanilla-Count), konsistent mit dem PTLS-Vanilla-Pfad. Das Pattern selbst
                // bleibt CustomPhase (Panel-Zustand erhalten); die erste angelegte Phase (CallAddCustomPhase =>
                // Updated) fuehrt die Node wieder in diesen Zweig. Load-Heilung des Zustands: s.
                // HealCustomTrafficLightsAfterLoad (unten).
                bool hasCustomPhases = customTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.CustomPhase
                    && i < edgeGroupMaskAccessor.Length && i < subLaneGroupMaskAccessor.Length
                    && i < customPhaseDataAccessor.Length && customPhaseDataAccessor[i].Length > 0;
                if (hasCustomPhases)
                {
                    // V445.5 (Audit F-02, Folge-Fix zu V443.56): Count-Guard VOR ProcessLanes. ProcessLanes rechnet
                    // jedes m_Signal aus dem TrafficLights-State (UpdateLaneSignal: State/Current/Next); bis V445.4
                    // war das der ALTE State, der Guard (Current/Next > Count => Beginning/Next=1) kam erst im
                    // zweiten InitializeTrafficLights-Aufruf am Schleifenende — OHNE die Lanes neu zu rechnen
                    // (groups leer). Nach "letzte Phase entfernt, waehrend sie lief" standen die Lanes deshalb bis
                    // zum naechsten Bucket-Tick (64 Sim-Frames) auf Stop (Bit N leer) oder — wenn PTLS die Node im
                    // Klick-Frame schon auf None gesetzt hatte — auf None (= signalfreie Kreuzung). Jetzt sieht
                    // ProcessLanes den korrigierten State. Der Count ist bitgleich zu ProcessLanes' out groupCount
                    // (= customPhaseDatas.Length); der zweite Aufruf unten ist damit fuer diesen Zweig idempotent.
                    // V450.1 (R-1): clearanceOnReset — der Neustart "laufende Phase geloescht" beginnt mit der Raeumzeit
                    // (Ending/Next=1 statt Beginning/Next=1), Begruendung in ApplySignalGroupCountGuard.
                    ApplySignalGroupCountGuard(ref trafficLights, customPhaseDataAccessor[i].Length, clearanceOnReset: true);
                    // V459.2.3/.4 (Lane-Signal-Data-Loss): ValidateBuffer bekommt die Phasenzahl (Geisterbits >= phaseCount werden aus
                    // allen Masken entfernt — gleicher Wert wie der Count-Guard oben und ProcessLanes' groupCount) und liefert die
                    // MASK-DIAG-Zaehler dieser Node zurueck. Sie wandern nur bei Debug ins Diagnose-Array des eigenen Thread-Blocks.
                    CustomPhaseUtils.ValidateBuffer(ref this, entityArray[i], subLanes, connectedEdgeAccessor[i], edgeGroupMaskAccessor[i], subLaneGroupMaskAccessor[i], m_ExtraTypeHandle.m_SubLane, customPhaseDataAccessor[i].Length, out CustomPhaseUtils.MaskMatchStats maskStats);
                    if (m_MaskDiagEnabled)
                    {
                        maskStats.AddTo(m_MaskDiag, math.clamp(m_ThreadIndex, 0, m_MaskDiag.Length / CustomPhaseUtils.SLOT_COUNT - 1));
                    }
                    CustomPhaseProcessor.ProcessLanes(ref this, unfilteredChunkIndex, entityArray[i], connectedEdgeAccessor[i], subLanes, out groupCount, ref trafficLights, ref customTrafficLights, edgeGroupMaskAccessor[i], subLaneGroupMaskAccessor[i], customPhaseDataAccessor[i]);
                }
                else
                {
                    // V284: CRITICAL FIX - Use TempJob for parallel jobs
                    // V445.7 (Audit N-1): Chunks OHNE EdgeGroupMask-/SubLaneGroupMask-Buffer (jede Node ohne CustomPhase-
                    // Historie) liefern LEERE Accessoren. Der Indexer darauf lief bisher nur deshalb durch, weil
                    // BufferAccessor<T>.this[] im Release keinen Range-Check hat und einen Null-Header-Buffer liefert, den
                    // CustomPhaseUtils.TryGet per IsCreated abfaengt (einzige Konsumenten in GetEdgeInfoList) — mit
                    // Collections-Safety-Checks (Dev-Build) warf die Stelle. Jetzt explizit default (IsCreated == false),
                    // Verhalten bit-identisch; Formel-Spiegel zum hasCustomPhases-Gate oben (dort dieselben Length-Guards).
                    DynamicBuffer<EdgeGroupMask> edgeGroupMasksOrDefault = i < edgeGroupMaskAccessor.Length ? edgeGroupMaskAccessor[i] : default;
                    DynamicBuffer<SubLaneGroupMask> subLaneGroupMasksOrDefault = i < subLaneGroupMaskAccessor.Length ? subLaneGroupMaskAccessor[i] : default;
                    var edgeInfoList = NodeUtils.GetEdgeInfoList(Allocator.TempJob, entityArray[i], ref this, subLanes, connectedEdgeAccessor[i], edgeGroupMasksOrDefault, subLaneGroupMasksOrDefault);
                    // V426.86 (C-1): per-Iteration try-finally — edgeInfoList wird auch bei Exception
                    // disposed (Stil wie das V218-Outer-Try unten: Body nicht zusätzlich eingerückt).
                    try
                    {
                    var edgeInfoArray = edgeInfoList.AsArray();
                    var pattern = customTrafficLights.GetPattern();
                    // V445.7: redundantes "NodeUtils.HasTrainTrack(edgeInfoArray) ||" entfernt — IsValidPattern prueft
                    // HasTrainTrack selbst als Erstes (return false); das Ergebnis ist identisch, die Liste wurde doppelt iteriert.
                    if (!PredefinedPatternsProcessor.IsValidPattern(edgeInfoArray, pattern))
                    {
                        pattern = CustomTrafficLights.Patterns.Vanilla;
                        customTrafficLights.SetPattern(pattern);
                    }
                    if (customTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.SplitPhasing)
                    {
                        PredefinedPatternsProcessor.SetupSplitPhasing(ref this, connectedEdgeAccessor[i], subLanes, out groupCount, ref trafficLights);
                    }
                    else if (customTrafficLights.GetPatternOnly() == CustomTrafficLights.Patterns.ProtectedCentreTurn)
                    {
                        PredefinedPatternsProcessor.SetupProtectedCentreTurn(ref this, connectedEdgeAccessor[i], subLanes, out groupCount, ref trafficLights);
                    }
                    else
                    {
                        FillLaneBuffers(subLanes, vehicleLanes, pedestrianLanes);
                        if (flag2)
                        {
                            ProcessMoveableBridgeLanes(entity, vehicleLanes, pedestrianLanes, groups, subLanes, moveableBridgeData, isSubNode, ref groupIndexMap, out groupCount);
                        }
                        else
                        {
                            ProcessVehicleLaneGroups(vehicleLanes, groups, flag, out groupCount);
                            ProcessPedestrianLaneGroups(subLanes, pedestrianLanes, groups, flag, ref groupCount);
                        }
                        // V443.47 (N1): ERSTER von zwei Aufrufen — lane-SCHREIBEND (groups gefuellt): schreibt die
                        // Vanilla-Gruppenmasken in die LaneSignals und einen VORLAEUFIGEN m_SignalGroupCount (noch
                        // ohne die Zusatzphasen von AddExclusivePedestrianPhase unten). Nur hier kann der V426.89-
                        // Beginning-Neustart greifen (Guard groups.Length > 0 in der Methode). Der zweite Aufruf am
                        // Ende der Schleife zieht den FINALEN groupCount nach — Begruendung dort.
                        // V450.1-KORREKTUR (stale seit V443.56): den groups.Length-Guard gibt es nicht mehr, der Neustart
                        // entscheidet in BEIDEN Aufrufen nur nach Count (idempotent: der zweite findet Current/Next <= Count).
                        // "Nur hier" gilt weiter fuer das SCHREIBEN der Lanes (groups gefuellt). Beide Vanilla-Aufrufe laufen
                        // mit clearanceOnReset=false (Beginning/Next=1); nur der CustomPhase-Zweig startet in Ending.
                        InitializeTrafficLights(subLanes, groups, groupCount, flag, flag2, ref trafficLights);
                        groups.Clear();
                    }
                    if ((customTrafficLights.GetPattern() & CustomTrafficLights.Patterns.AlwaysGreenKerbsideTurn) != 0)
                    {
                        PredefinedPatternsProcessor.AddAlwaysGreenKerbsideTurn(ref this, unfilteredChunkIndex, subLanes, ref groupCount, ref trafficLights);
                    }
                    if ((customTrafficLights.GetPattern() & CustomTrafficLights.Patterns.CentreTurnGiveWay) != 0)
                    {
                        PredefinedPatternsProcessor.AddCentreTurnGiveWay(ref this, unfilteredChunkIndex, subLanes, ref trafficLights);
                    }
                    if ((customTrafficLights.GetPattern() & CustomTrafficLights.Patterns.ExclusivePedestrian) != 0)
                    {
                        PredefinedPatternsProcessor.AddExclusivePedestrianPhase(ref this, subLanes, ref groupCount, ref trafficLights, ref customTrafficLights);
                    }
                    
                    }
                    finally
                    {
                        // V200 / V426.86 (C-1): Dispose auch bei Exception (inner SubLaneInfoLists + outer Liste)
                        NodeUtils.Dispose(edgeInfoList);
                    }
                }
                if (i < customTrafficLightsArray.Length)
                {
                    customTrafficLightsArray[i] = customTrafficLights;
                }

                // V443.47 (N1): ZWEITER Aufruf — IMMER, und IMMER mit LEEREM groups (Vanilla-Zweig: Clear oben; alle
                // anderen Zweige fuellen groups nie). Er schreibt KEINE Lane, sondern uebernimmt den FINALEN groupCount
                // in m_SignalGroupCount (Setzer = ApplySignalGroupCountGuard, Methode unten) und prueft Current/Next dagegen:
                //   - CustomPhase (groupCount = customPhaseDatas.Length): seit V445.5 laeuft der Guard dort bereits
                //     VOR ProcessLanes (gleicher Count) — dieser Aufruf ist fuer CustomPhase idempotent (Doppel-Set
                //     desselben Werts, Current/Next bereits <= Count). SplitPhasing und ProtectedCentreTurn schreiben
                //     ihre Lanes selbst und koennen die PRIVATE Job-Methode nicht rufen => dies ist ihr EINZIGER Setzer.
                //   - Vanilla-Zweig: AddExclusivePedestrianPhase erhoeht groupCount (ref, ++ bei neuer Ped-Gruppe),
                //     AddAlwaysGreenKerbsideTurn liest ihn nur => c2 >= c1; der Count des ersten Aufrufs waere sonst stale.
                // Kein Ueberschreiben des ersten Aufrufs: alle nach ihm moeglichen Current/Next sind <= c1 <= c2 (ohne
                // Reset aus dem Save-Zustand, mit V426.89-Reset 0/1 bei c1 >= 1) => der Guard loest nicht erneut aus;
                // bei c1 == 0 lief bereits der erste Aufruf im None-Zweig. (V445.5-Kommentarfix: hier stand seit
                // V443.47 "bei leerem groups nimmt der Guard bewusst den None-Zweig" — stale seit V443.56, der Guard
                // entscheidet nur noch nach Count: > 0 Beginning/Next=1 — V450.1: im CustomPhase-Zweig Ending/Next=1
                // (clearanceOnReset, Aufruf oben) —, == 0 None.) Beide Aufrufe bleiben, weil nur
                // der zweite den FINALEN Count traegt.
                InitializeTrafficLights(subLanes, groups, groupCount, flag, flag2, ref trafficLights);
                nativeArray3[i] = trafficLights;
                groups.Clear();
                vehicleLanes.Clear();
                pedestrianLanes.Clear();
            }

            // V218: Dispose moved to finally block for exception safety
            
            } // end try
            finally
            {
                // V218: Ensure cleanup even on exception
                if (groups.IsCreated)
                    groups.Dispose();
                if (vehicleLanes.IsCreated)
                    vehicleLanes.Dispose();
                if (pedestrianLanes.IsCreated)
                    pedestrianLanes.Dispose();
                if (groupIndexMap.IsCreated)
                    groupIndexMap.Dispose();
            }
        }

        private bool FindMoveableBridgeData(Entity node, Entity owner, out MoveableBridgeData moveableBridgeData)
        {
            moveableBridgeData = default(MoveableBridgeData);
            if (!m_EdgeData.TryGetComponent(owner, out var componentData))
            {
                return false;
            }

            Node node2 = m_NodeData[node];
            Curve curve = m_CurveData[owner];
            float num = math.distancesq(node2.m_Position, curve.m_Bezier.a);
            float num2 = math.distancesq(node2.m_Position, curve.m_Bezier.d);
            Entity entity = ((num <= num2) ? componentData.m_Start : componentData.m_End);
            if (!m_SubObjects.TryGetBuffer(entity, out var bufferData))
            {
                return false;
            }

            return FindMoveableBridgeData(bufferData, out moveableBridgeData);
        }

        private bool FindMoveableBridgeData(DynamicBuffer<Game.Objects.SubObject> subObjects, out MoveableBridgeData moveableBridgeData)
        {
            for (int i = 0; i < subObjects.Length; i++)
            {
                Entity subObject = subObjects[i].m_SubObject;
                if (m_PointOfInterestData.HasComponent(subObject))
                {
                    PrefabRef prefabRef = m_PrefabRefData[subObject];
                    if (m_PrefabMoveableBridgeData.TryGetComponent(prefabRef.m_Prefab, out moveableBridgeData))
                    {
                        return true;
                    }
                }
            }

            moveableBridgeData = default(MoveableBridgeData);
            return false;
        }

        private void ProcessMoveableBridgeLanes(Entity entity, NativeList<LaneGroup> vehicleLanes, NativeList<LaneGroup> pedestrianLanes, NativeList<LaneGroup> groups, DynamicBuffer<SubLane> subLanes, MoveableBridgeData moveableBridgeData, bool isSubNode, ref NativeHashMap<PathNode, int> groupIndexMap, out int groupCount)
        {
            if (groupIndexMap.IsCreated)
            {
                groupIndexMap.Clear();
            }
            else
            {
                // V284: CRITICAL FIX - Use TempJob for parallel jobs
                groupIndexMap = new NativeHashMap<PathNode, int>(32, Allocator.TempJob);
            }

            PrefabRef prefabRef = m_PrefabRefData[entity];
            bool2 x = moveableBridgeData.m_LiftOffsets.z != moveableBridgeData.m_LiftOffsets.xy;
            groupCount = math.select(2, 3, math.all(x));
            int trueValue = math.select(math.select(0, 1, x.x), 2, math.all(x));
            EdgeIterator edgeIterator = new EdgeIterator(Entity.Null, entity, m_ConnectedEdges, m_EdgeData, m_TempData, m_HiddenData);
            EdgeIteratorValue value;
            while (edgeIterator.GetNext(out value))
            {
                if (m_SubLanes.TryGetBuffer(value.m_Edge, out var bufferData))
                {
                    int falseValue = math.select(1, 0, m_PrefabRefData[value.m_Edge].m_Prefab == prefabRef.m_Prefab);
                    falseValue = math.select(falseValue, trueValue, isSubNode);
                    for (int i = 0; i < bufferData.Length; i++)
                    {
                        Lane lane = m_LaneData[bufferData[i].m_SubLane];
                        groupIndexMap.TryAdd(lane.m_StartNode, falseValue);
                        groupIndexMap.TryAdd(lane.m_EndNode, falseValue);
                    }
                }
            }

            for (int j = 0; j < vehicleLanes.Length; j++)
            {
                LaneGroup value2 = vehicleLanes[j];
                if (!groupIndexMap.TryGetValue(m_LaneData[subLanes[value2.m_LaneRange.x].m_SubLane].m_StartNode, out value2.m_GroupIndex))
                {
                    value2.m_GroupIndex = groupCount;
                }

                value2.m_GroupMask = (ushort)(1 << (value2.m_GroupIndex & 0xF));
                groups.Add(in value2);
            }

            for (int k = 0; k < pedestrianLanes.Length; k++)
            {
                LaneGroup value3 = pedestrianLanes[k];
                if (value3.m_IsWaterway)
                {
                    value3.m_GroupMask = (ushort)(~(-1 << groupCount));
                }
                else
                {
                    if (!groupIndexMap.TryGetValue(m_LaneData[subLanes[value3.m_LaneRange.x].m_SubLane].m_StartNode, out value3.m_GroupIndex))
                    {
                        value3.m_GroupIndex = groupCount;
                    }

                    value3.m_GroupMask = (ushort)(1 << (value3.m_GroupIndex & 0xF));
                }

                groups.Add(in value3);
            }
        }

        private void FillLaneBuffers(DynamicBuffer<SubLane> subLanes, NativeList<LaneGroup> vehicleLanes, NativeList<LaneGroup> pedestrianLanes)
        {
            for (int i = 0; i < subLanes.Length; i++)
            {
                Entity subLane = subLanes[i].m_SubLane;
                if (!m_LaneSignalData.HasComponent(subLane) || m_SecondaryLaneData.HasComponent(subLane))
                {
                    continue;
                }

                MasterLane componentData2;
                if (m_PedestrianLaneData.TryGetComponent(subLane, out var componentData))
                {
                    Curve curve = m_CurveData[subLane];
                    LaneGroup value = new LaneGroup
                    {
                        m_StartDirection = math.normalizesafe(MathUtils.StartTangent(curve.m_Bezier).xz),
                        m_EndDirection = math.normalizesafe(-MathUtils.EndTangent(curve.m_Bezier).xz),
                        m_LaneRange = new int2(i, i),
                        m_IsUnsafe = ((componentData.m_Flags & PedestrianLaneFlags.Unsafe) != 0),
                        m_IsWaterway = ((componentData.m_Flags & PedestrianLaneFlags.OnWater) != 0),
                        m_IsPedestrian = true
                    };
                    pedestrianLanes.Add(in value);
                }
                else if (m_MasterLaneData.TryGetComponent(subLane, out componentData2))
                {
                    Curve curve2 = m_CurveData[subLane];
                    PrefabRef prefabRef = m_PrefabRefData[subLane];
                    LaneGroup value2 = new LaneGroup
                    {
                        m_StartDirection = math.normalizesafe(MathUtils.StartTangent(curve2.m_Bezier).xz),
                        m_EndDirection = math.normalizesafe(-MathUtils.EndTangent(curve2.m_Bezier).xz),
                        m_LaneRange = new int2(componentData2.m_MinIndex - 1, componentData2.m_MaxIndex)
                    };
                    if (m_CarLaneData.TryGetComponent(subLane, out var componentData3))
                    {
                        value2.m_IsStraight = (componentData3.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.TurnLeft | CarLaneFlags.TurnRight | CarLaneFlags.UTurnRight | CarLaneFlags.GentleTurnLeft | CarLaneFlags.GentleTurnRight)) == 0;
                        value2.m_IsUnsafe = (componentData3.m_Flags & CarLaneFlags.Unsafe) != 0;
                        if (m_PrefabCarLaneData.TryGetComponent(prefabRef.m_Prefab, out var componentData4))
                        {
                            value2.m_IsWaterway = (componentData4.m_RoadTypes & RoadTypes.Watercraft) != 0;
                        }
                    }
                    else
                    {
                        value2.m_IsStraight = true;
                    }

                    vehicleLanes.Add(in value2);
                }
                else
                {
                    if (m_SlaveLaneData.HasComponent(subLane))
                    {
                        continue;
                    }

                    Curve curve3 = m_CurveData[subLane];
                    PrefabRef prefabRef2 = m_PrefabRefData[subLane];
                    LaneGroup value3 = new LaneGroup
                    {
                        m_StartDirection = math.normalizesafe(MathUtils.StartTangent(curve3.m_Bezier).xz),
                        m_EndDirection = math.normalizesafe(-MathUtils.EndTangent(curve3.m_Bezier).xz),
                        m_LaneRange = new int2(i, i)
                    };
                    if (m_CarLaneData.TryGetComponent(subLane, out var componentData5))
                    {
                        value3.m_IsStraight = (componentData5.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.TurnLeft | CarLaneFlags.TurnRight | CarLaneFlags.UTurnRight | CarLaneFlags.GentleTurnLeft | CarLaneFlags.GentleTurnRight)) == 0;
                        value3.m_IsUnsafe = (componentData5.m_Flags & CarLaneFlags.Unsafe) != 0;
                        if (m_PrefabCarLaneData.TryGetComponent(prefabRef2.m_Prefab, out var componentData6))
                        {
                            value3.m_IsWaterway = (componentData6.m_RoadTypes & RoadTypes.Watercraft) != 0;
                        }
                    }
                    else
                    {
                        value3.m_IsStraight = true;
                        value3.m_IsTrack = true;
                    }

                    vehicleLanes.Add(in value3);
                }
            }
        }

        private void ProcessVehicleLaneGroups(NativeList<LaneGroup> vehicleLanes, NativeList<LaneGroup> groups, bool isLevelCrossing, out int groupCount)
        {
            groupCount = 0;
            while (vehicleLanes.Length > 0)
            {
                LaneGroup value = vehicleLanes[0];
                value.m_GroupIndex = groupCount++;
                groups.Add(in value);
                vehicleLanes.RemoveAtSwapBack(0);
                int num = 0;
                while (num < vehicleLanes.Length)
                {
                    LaneGroup value2 = vehicleLanes[num];
                    if ((!isLevelCrossing | (value.m_IsTrack == value2.m_IsTrack)) && math.dot(value.m_StartDirection, value2.m_StartDirection) > 0.999f)
                    {
                        value2.m_GroupIndex = value.m_GroupIndex;
                        groups.Add(in value2);
                        vehicleLanes.RemoveAtSwapBack(num);
                    }
                    else
                    {
                        num++;
                    }
                }
            }

            int i = 0;
            groupCount = 0;
            while (i < groups.Length)
            {
                LaneGroup laneGroup = groups[i++];
                groupCount = math.select(laneGroup.m_GroupIndex + 1, groupCount, laneGroup.m_IsCombined);
                float2 x = default(float2);
                float2 x2 = default(float2);
                float num2 = 1f;
                if (laneGroup.m_IsStraight && !laneGroup.m_IsCombined)
                {
                    x = laneGroup.m_StartDirection;
                    x2 = laneGroup.m_EndDirection;
                    num2 = math.dot(laneGroup.m_StartDirection, laneGroup.m_EndDirection);
                }

                for (; i < groups.Length; i++)
                {
                    LaneGroup laneGroup2 = groups[i];
                    if (laneGroup2.m_GroupIndex != laneGroup.m_GroupIndex)
                    {
                        break;
                    }

                    if (laneGroup2.m_IsStraight && !laneGroup2.m_IsCombined)
                    {
                        float num3 = math.dot(laneGroup2.m_StartDirection, laneGroup2.m_EndDirection);
                        if (num3 < num2)
                        {
                            x = laneGroup2.m_StartDirection;
                            x2 = laneGroup2.m_EndDirection;
                            num2 = num3;
                        }
                    }
                }

                if (num2 >= 0f)
                {
                    continue;
                }

                int num4 = i;
                while (num4 < groups.Length)
                {
                    int num5 = num4;
                    int num6 = num4;
                    LaneGroup laneGroup3 = groups[num4++];
                    bool flag = false;
                    if (!laneGroup3.m_IsCombined)
                    {
                        if (isLevelCrossing)
                        {
                            if (laneGroup.m_IsTrack == laneGroup3.m_IsTrack)
                            {
                                flag = true;
                            }
                        }
                        else if (laneGroup3.m_IsStraight && math.dot(x, laneGroup3.m_EndDirection) > 0.999f && math.dot(x2, laneGroup3.m_StartDirection) > 0.999f)
                        {
                            flag = true;
                        }
                    }

                    while (num4 < groups.Length)
                    {
                        LaneGroup laneGroup4 = groups[num4];
                        if (laneGroup4.m_GroupIndex != laneGroup3.m_GroupIndex)
                        {
                            break;
                        }

                        if (!laneGroup4.m_IsCombined)
                        {
                            if (isLevelCrossing)
                            {
                                if (laneGroup.m_IsTrack == laneGroup4.m_IsTrack)
                                {
                                    flag = true;
                                }
                            }
                            else if (laneGroup4.m_IsStraight && math.dot(x, laneGroup4.m_EndDirection) > 0.999f && math.dot(x2, laneGroup4.m_StartDirection) > 0.999f)
                            {
                                flag = true;
                            }
                        }

                        num6 = num4++;
                    }

                    if (!flag)
                    {
                        continue;
                    }

                    for (int j = num5; j <= num6; j++)
                    {
                        laneGroup3 = groups[j];
                        laneGroup3.m_GroupIndex = laneGroup.m_GroupIndex;
                        laneGroup3.m_IsCombined = true;
                        groups[j] = laneGroup3;
                    }

                    for (int k = num6 + 1; k < groups.Length; k++)
                    {
                        laneGroup3 = groups[k];
                        if (!laneGroup3.m_IsCombined)
                        {
                            laneGroup3.m_GroupIndex--;
                            groups[k] = laneGroup3;
                        }
                    }
                }
            }

            for (int l = 0; l < groups.Length; l++)
            {
                LaneGroup value3 = groups[l];
                value3.m_GroupMask = (ushort)(1 << (value3.m_GroupIndex & 0xF));
                groups[l] = value3;
            }
        }

        private void ProcessPedestrianLaneGroups(DynamicBuffer<SubLane> subLanes, NativeList<LaneGroup> pedestrianLanes, NativeList<LaneGroup> groups, bool isLevelCrossing, ref int groupCount)
        {
            if (groupCount <= 1)
            {
                int num = groupCount++;
                for (int i = 0; i < pedestrianLanes.Length; i++)
                {
                    LaneGroup value = pedestrianLanes[i];
                    value.m_GroupMask = (ushort)(1 << (num & 0xF));
                    groups.Add(in value);
                }

                return;
            }

            int length = groups.Length;
            int num2 = -1;
            float4 x = default(float4);
            for (int j = 0; j < pedestrianLanes.Length; j++)
            {
                LaneGroup value2 = pedestrianLanes[j];
                value2.m_GroupMask = (ushort)((1 << math.min(16, groupCount)) - 1);
                Entity subLane = subLanes[value2.m_LaneRange.x].m_SubLane;
                if (!value2.m_IsUnsafe && m_Overlaps.HasBuffer(subLane))
                {
                    DynamicBuffer<LaneOverlap> dynamicBuffer = m_Overlaps[subLane];
                    for (int k = 0; k < length; k++)
                    {
                        LaneGroup laneGroup = groups[k];
                        bool flag;
                        if (isLevelCrossing)
                        {
                            flag = !laneGroup.m_IsTrack;
                        }
                        else
                        {
                            flag = !laneGroup.m_IsStraight;
                            if (flag)
                            {
                                x.x = math.dot(value2.m_StartDirection, laneGroup.m_StartDirection);
                                x.y = math.dot(value2.m_StartDirection, laneGroup.m_EndDirection);
                                x.z = math.dot(value2.m_EndDirection, laneGroup.m_StartDirection);
                                x.w = math.dot(value2.m_EndDirection, laneGroup.m_EndDirection);
                                x = math.abs(x);
                                flag = x.x + x.z > x.y + x.w;
                            }
                        }

                        bool flag2 = false;
                        if (!flag)
                        {
                            for (int l = laneGroup.m_LaneRange.x; l <= laneGroup.m_LaneRange.y; l++)
                            {
                                for (int m = 0; m < dynamicBuffer.Length; m++)
                                {
                                    flag2 |= dynamicBuffer[m].m_Other == subLanes[l].m_SubLane;
                                }
                            }
                        }

                        if (!flag && flag2)
                        {
                            value2.m_GroupMask &= (ushort)(~laneGroup.m_GroupMask);
                        }
                    }
                }

                if (value2.m_GroupMask == 0)
                {
                    if (num2 == -1)
                    {
                        num2 = groupCount++;
                    }

                    value2.m_GroupMask = (ushort)(1 << (num2 & 0xF));
                }

                groups.Add(in value2);
            }
        }

        // V445.5 (Audit F-02): Count-Guard als EIGENE Formel-Quelle, damit Execute ihn im CustomPhase-Zweig
        // VOR ProcessLanes anwenden kann (Begruendung am Aufruf dort). Inhalt = unveraenderte V426.89/V443.56-
        // Logik, die bis V445.4 am Kopf von InitializeTrafficLights stand; InitializeTrafficLights ruft sie
        // weiterhin als Erstes auf (Verhalten aller Vanilla-/Predefined-Pfade identisch). Idempotent: ein
        // zweiter Aufruf mit demselben groupCount aendert nichts mehr (Current/Next liegen danach <= Count).
        // V450.1 (R-1, Fortsetzung von V450.0 F-B): clearanceOnReset entscheidet, in welchem State der Neustart beginnt.
        //   false — Vanilla-/SplitPhasing-/ProtectedCentreTurn-Pfad (Aufruf aus InitializeTrafficLights): Beginning/Next=1
        //           wie seit V426.89. Vanilla-Init-Semantik (Vanillas Original setzt dort sogar None, Decomp
        //           TrafficLightInitializationSystem.cs:579-586), nur bei Strassenbau/Pattern-Wechsel erreichbar; nicht angefasst.
        //   true  — CustomPhase-Zweig (Aufruf in Execute VOR ProcessLanes): Ending/Next=1 — der Neustart beginnt mit der
        //           Raeumzeit. Beginning/Next=1 war hier ein Hard-Cut (V450.0 Restluecke 1): jede Lane der laufenden Phase
        //           ausserhalb P1 ging Go -> Stop ohne Gelb; Fahrzeuge in der Bremsdistanz fahren ueber das korrekt gesetzte
        //           Rot (Decomp CarLaneSpeedIterator.cs:411-422 — nur Stop hat die +1-Toleranz, SafeStop nicht). Erreichbar
        //           bei JEDEM Phase-Loeschen, waehrend die LETZTE Phase laeuft (CSG = N > N-1 — nicht nur "die laufende Phase
        //           selbst geloescht"), bei Multi-Delete/Paste mit weniger Phasen und bei Load mit Current/Next > Phasenzahl;
        //           auch bei PAUSE (der Re-Init laeuft im MainLoop, das Rot steht beim Unpause bereits). Pass 2 in
        //           ProcessLanes rechnet unter Ending-Regeln (Raeumzeit-Regel dort): Go/Yield-Lanen ausserhalb P1 => SafeStop,
        //           in P1 => bleiben gruen bzw. SafeStop, Rest Stop; CustomStateMachine faehrt Ending (2+ECT) -> Changing ->
        //           Beginning -> Ongoing(1). CSG bleibt 0 wie beim Beginning-Reset: alle CSG-/Next-Leser (SyncGroupSystem
        //           GetSafeCurrentPhase => 1, IsOngoingInPhase => false, IsCommittedToPhase(e,1) => true in BEIDEN States,
        //           AreAllOutOfSyncPhase => "out"; UI-Leser) sehen dieselben Werte wie bisher — der einzige Unterschied ist
        //           Ongoing(1) 3+ECT Ticks spaeter. GW: Topologie-Edits laufen ohnehin ueber NotifyPhaseTopologyChanged ->
        //           ForceGroupResync (BARRIER). Kein None (V426.89-Klasse), kein groups-Guard (V443.56-Klasse). Idempotenz
        //           bleibt: nach dem Reset sind Current/Next <= Count, der zweite Aufruf am Schleifenende (InitializeTrafficLights,
        //           clearanceOnReset=false) loest nicht erneut aus und laesst den Ending-State stehen.
        private static void ApplySignalGroupCountGuard(ref TrafficLights trafficLights, int groupCount, bool clearanceOnReset)
        {
            trafficLights.m_SignalGroupCount = (byte)math.min(16, groupCount);
            if (trafficLights.m_CurrentSignalGroup > trafficLights.m_SignalGroupCount || trafficLights.m_NextSignalGroup > trafficLights.m_SignalGroupCount)
            {
                if (trafficLights.m_SignalGroupCount > 0)
                {
                    // V426.89 (TRUE-CAUSE): Definierter Neustart bei Phase 1 statt State=None.
                    // None → UpdateLaneSignal default-Zweig (PatchedTrafficLightSystem.UpdateLaneSignal,
                    // "default:") → m_Signal=LaneSignalType.None = "keine Ampel" → Verkehr fließt frei (~1 Sim-Tick).
                    // Beginning+NextGroup=1 erzeugt sichere Signale im naechsten Sim-Tick
                    // (Phase-1-Lanes Yield/Go, Rest Stop — Beginning-Zweig derselben Methode),
                    // und beide State Machines gehen sauber Beginning→Ongoing(1).
                    // (V445.4: Zeilen-Refs durch Methoden-/Zweignamen ersetzt — die alten Zahlen waren stale.)
                    //
                    // V443.56: groups.Length>0 Guard ENTFERNT. Der Guard verhinderte Beginning bei
                    // CustomPhase/Split/ProtectedCentreTurn (groups leer, Lanes von ProcessLanes
                    // geschrieben) und setzte stattdessen None — Fussgaenger-Release + Deadlock.
                    // Grund fuer den alten Guard war die None→Beginning-Erholung fuer den GW-Sync.
                    // Seit V443.50 nutzt der GW-Sync BARRIER + ForceGroupResync (NotifyPhaseTopology-
                    // Changed im selben UI-Trigger), nicht mehr None→Beginning. Der Guard ist OBSOLET.
                    // V445.4-KORREKTUR (stale seit V443.56 — hier stand "im 1-Frame-Fenster sind alle Lanes
                    // Stop"): BIS V445.4 lief ProcessLanes VOR diesem Guard, mit dem ALTEN State — das
                    // Fenster reichte bis zum naechsten Bucket-Tick der Node (bis 64 Sim-Frames), Inhalt je
                    // nach State, den PTLS im Klick-Frame hinterliess: Ongoing mit CSG > neuer Phasenzahl =>
                    // alle Lanes Stop; hatte der Tick im Klick-Frame die Node bereits auf None gesetzt
                    // (CustomStateMachine Ongoing-Zweig bei ungueltigem Index), standen die Lanes bis dahin
                    // auf None (= freie Fahrt).
                    // V445.5 (F-02 GEFIXT, beidseitig): Execute ruft diesen Guard im CustomPhase-Zweig jetzt VOR
                    // ProcessLanes => die Signale werden mit dem korrigierten State (Beginning/Next=1) gerechnet:
                    // Phase-1-Lanes Yield, Rest Stop, sofort ab dem Re-Init-Frame. Und CustomStateMachine setzt
                    // beim Ongoing-Ueberlauf direkt Beginning statt None => auch der Klick-Frame-Tick erzeugt
                    // keine None-Lanes mehr. Kennzahl: SIGNAL-DIAG "->None" muss 0 sein (OnUpdate, Debug).
                    // V450.1: "(Beginning/Next=1 ... Phase-1-Lanes Yield, Rest Stop)" gilt seitdem nur noch fuer
                    // clearanceOnReset=false; der CustomPhase-Zweig startet in Ending/Next=1 (Begruendung am Methodenkopf),
                    // und CustomStateMachine setzt beim Ongoing-Ueberlauf seit V450.1 ebenfalls Ending statt Beginning.
                    trafficLights.m_CurrentSignalGroup = 0;
                    trafficLights.m_NextSignalGroup = 1;
                    trafficLights.m_Timer = 0;
                    trafficLights.m_State = clearanceOnReset ? TrafficLightState.Ending : TrafficLightState.Beginning;
                }
                else
                {
                    // 0 Signalgruppen: echtes None (nichts zu steuern, C-7-Domaene).
                    trafficLights.m_CurrentSignalGroup = 0;
                    trafficLights.m_NextSignalGroup = 0;
                    trafficLights.m_Timer = 0;
                    trafficLights.m_State = TrafficLightState.None;
                }
            }
        }

        /// <summary>
        /// V445.7 (Audit F-09): EINE Schreibweise fuer ExtraLaneSignal im Init-Job — Direktwrite ueber den RW-Lookup
        /// (NativeDisableParallelForRestriction, node-lokal wie ResetExtraLaneSignal), ECB NUR fuer das Anlegen auf Lanes
        /// ohne die Komponente (das Add-Playback setzt den Wert, Decomp EntityCommandBuffer.cs:488-497). Vorher liefen
        /// Reset (Direktwrite) und ProcessLanes/Kerbside/CentreTurn (ECB Set/Add) auf ZWEI Zeitlinien derselben
        /// Komponente; ein kuenftiger 4B-Leser vor der Barrier haette den genullten Reset gesehen. Jetzt ist der
        /// Endwert sofort sichtbar und das ECB-Volumen je Re-Init sinkt um einen Eintrag je Signal-Lane (Load-Sturm:
        /// alle Ampeln). Endwert beim Barrier-Playback identisch; zwischen Job und Playback liest in 4B niemand
        /// ExtraLaneSignal (LaneSignal_Update_Chain_Audit A5). Konsumenten: CustomPhaseProcessor.ProcessLanes,
        /// PredefinedPatternsProcessor.AddAlwaysGreenKerbsideTurn / AddCentreTurnGiveWay.
        /// </summary>
        public void WriteExtraLaneSignal(int unfilteredChunkIndex, Entity subLane, in ExtraLaneSignal value)
        {
            if (m_ExtraTypeHandle.m_ExtraLaneSignal.HasComponent(subLane))
            {
                m_ExtraTypeHandle.m_ExtraLaneSignal[subLane] = value;
            }
            else
            {
                m_CommandBuffer.AddComponent(unfilteredChunkIndex, subLane, value);
            }
        }

        private void InitializeTrafficLights(DynamicBuffer<SubLane> subLanes, NativeList<LaneGroup> groups, int groupCount, bool isLevelCrossing, bool isMoveableBridge, ref TrafficLights trafficLights)
        {
            // V450.1: clearanceOnReset=false — Vanilla-/Predefined-Pfade behalten den V426.89-Beginning-Neustart (Begruendung
            // an der Methode); fuer CustomPhase ist dieser zweite Aufruf idempotent (Current/Next bereits <= Count).
            ApplySignalGroupCountGuard(ref trafficLights, groupCount, clearanceOnReset: false);

            for (int i = 0; i < groups.Length; i++)
            {
                LaneGroup laneGroup = groups[i];
                sbyte b = (sbyte)math.select(0, -1, isLevelCrossing & ((laneGroup.m_IsTrack && !isMoveableBridge) | (laneGroup.m_IsWaterway & !laneGroup.m_IsPedestrian)));
                for (int j = laneGroup.m_LaneRange.x; j <= laneGroup.m_LaneRange.y; j++)
                {
                    Entity subLane = subLanes[j].m_SubLane;
                    LaneSignal laneSignal = m_LaneSignalData[subLane];
                    laneSignal.m_GroupMask = laneGroup.m_GroupMask;
                    laneSignal.m_Default = b;
                    if (!isLevelCrossing && m_CarLaneData.HasComponent(subLane))
                    {
                        laneSignal.m_Flags |= LaneSignalFlags.CanExtend;
                    }

                    if (isMoveableBridge)
                    {
                        laneSignal.m_Flags |= LaneSignalFlags.Physical;
                    }

                    Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal);
                    m_LaneSignalData[subLane] = laneSignal;
                }
            }
        }

        void IJobChunk.Execute(in ArchetypeChunk chunk, int unfilteredChunkIndex, bool useEnabledMask, in v128 chunkEnabledMask)
        {
            Execute(in chunk, unfilteredChunkIndex, useEnabledMask, in chunkEnabledMask);
        }
    }

    private struct TypeHandle
    {
        [ReadOnly]
        public EntityTypeHandle __Unity_Entities_Entity_TypeHandle;

        [ReadOnly]
        public ComponentTypeHandle<Owner> __Game_Common_Owner_RO_ComponentTypeHandle;

        [ReadOnly]
        public BufferTypeHandle<SubLane> __Game_Net_SubLane_RO_BufferTypeHandle;

        [ReadOnly]
        public BufferTypeHandle<Game.Objects.SubObject> __Game_Objects_SubObject_RO_BufferTypeHandle;

        public ComponentTypeHandle<TrafficLights> __Game_Net_TrafficLights_RW_ComponentTypeHandle;

        [ReadOnly]
        public ComponentLookup<MasterLane> __Game_Net_MasterLane_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<SlaveLane> __Game_Net_SlaveLane_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<CarLane> __Game_Net_CarLane_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<PedestrianLane> __Game_Net_PedestrianLane_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<SecondaryLane> __Game_Net_SecondaryLane_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<Curve> __Game_Net_Curve_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<Edge> __Game_Net_Edge_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<Node> __Game_Net_Node_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<Lane> __Game_Net_Lane_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<PointOfInterest> __Game_Common_PointOfInterest_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<Temp> __Game_Tools_Temp_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<Hidden> __Game_Tools_Hidden_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<PrefabRef> __Game_Prefabs_PrefabRef_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<CarLaneData> __Game_Prefabs_CarLaneData_RO_ComponentLookup;

        [ReadOnly]
        public ComponentLookup<MoveableBridgeData> __Game_Prefabs_MoveableBridgeData_RO_ComponentLookup;

        [ReadOnly]
        public BufferLookup<SubLane> __Game_Net_SubLane_RO_BufferLookup;

        [ReadOnly]
        public BufferLookup<LaneOverlap> __Game_Net_LaneOverlap_RO_BufferLookup;

        [ReadOnly]
        public BufferLookup<ConnectedEdge> __Game_Net_ConnectedEdge_RO_BufferLookup;

        [ReadOnly]
        public BufferLookup<Game.Objects.SubObject> __Game_Objects_SubObject_RO_BufferLookup;

        public ComponentLookup<LaneSignal> __Game_Net_LaneSignal_RW_ComponentLookup;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void __AssignHandles(ref SystemState state)
        {
            __Unity_Entities_Entity_TypeHandle = state.GetEntityTypeHandle();
            __Game_Common_Owner_RO_ComponentTypeHandle = state.GetComponentTypeHandle<Owner>(isReadOnly: true);
            __Game_Net_SubLane_RO_BufferTypeHandle = state.GetBufferTypeHandle<SubLane>(isReadOnly: true);
            __Game_Objects_SubObject_RO_BufferTypeHandle = state.GetBufferTypeHandle<Game.Objects.SubObject>(isReadOnly: true);
            __Game_Net_TrafficLights_RW_ComponentTypeHandle = state.GetComponentTypeHandle<TrafficLights>();
            __Game_Net_MasterLane_RO_ComponentLookup = state.GetComponentLookup<MasterLane>(isReadOnly: true);
            __Game_Net_SlaveLane_RO_ComponentLookup = state.GetComponentLookup<SlaveLane>(isReadOnly: true);
            __Game_Net_CarLane_RO_ComponentLookup = state.GetComponentLookup<CarLane>(isReadOnly: true);
            __Game_Net_PedestrianLane_RO_ComponentLookup = state.GetComponentLookup<PedestrianLane>(isReadOnly: true);
            __Game_Net_SecondaryLane_RO_ComponentLookup = state.GetComponentLookup<SecondaryLane>(isReadOnly: true);
            __Game_Net_Curve_RO_ComponentLookup = state.GetComponentLookup<Curve>(isReadOnly: true);
            __Game_Net_Edge_RO_ComponentLookup = state.GetComponentLookup<Edge>(isReadOnly: true);
            __Game_Net_Node_RO_ComponentLookup = state.GetComponentLookup<Node>(isReadOnly: true);
            __Game_Net_Lane_RO_ComponentLookup = state.GetComponentLookup<Lane>(isReadOnly: true);
            __Game_Common_PointOfInterest_RO_ComponentLookup = state.GetComponentLookup<PointOfInterest>(isReadOnly: true);
            __Game_Tools_Temp_RO_ComponentLookup = state.GetComponentLookup<Temp>(isReadOnly: true);
            __Game_Tools_Hidden_RO_ComponentLookup = state.GetComponentLookup<Hidden>(isReadOnly: true);
            __Game_Prefabs_PrefabRef_RO_ComponentLookup = state.GetComponentLookup<PrefabRef>(isReadOnly: true);
            __Game_Prefabs_CarLaneData_RO_ComponentLookup = state.GetComponentLookup<CarLaneData>(isReadOnly: true);
            __Game_Prefabs_MoveableBridgeData_RO_ComponentLookup = state.GetComponentLookup<MoveableBridgeData>(isReadOnly: true);
            __Game_Net_SubLane_RO_BufferLookup = state.GetBufferLookup<SubLane>(isReadOnly: true);
            __Game_Net_LaneOverlap_RO_BufferLookup = state.GetBufferLookup<LaneOverlap>(isReadOnly: true);
            __Game_Net_ConnectedEdge_RO_BufferLookup = state.GetBufferLookup<ConnectedEdge>(isReadOnly: true);
            __Game_Objects_SubObject_RO_BufferLookup = state.GetBufferLookup<Game.Objects.SubObject>(isReadOnly: true);
            __Game_Net_LaneSignal_RW_ComponentLookup = state.GetComponentLookup<LaneSignal>();
        }
    }

    private EntityQuery m_TrafficLightsQuery;

    private TypeHandle __TypeHandle;

    private ExtraTypeHandle m_ExtraTypeHandle;

    private Game.City.CityConfigurationSystem m_CityConfigurationSystem;

    private ModificationBarrier4B m_ModificationBarrier;

    // V459.2.0 (F-0 MASK-DIAG): persistentes Zaehler-Array des Init-Jobs (Thread-Bloecke x CustomPhaseUtils.SLOT_COUNT Slots, s.
    // InitializeTrafficLightsJob.m_MaskDiag) + gepoolte Summenzeile fuer die Auswertung (DOKTRIN 2c: einmal allokiert, nur bei Debug benutzt).
    private NativeArray<int> m_MaskDiagArray;
    private readonly int[] m_MaskDiagSum = new int[CustomPhaseUtils.SLOT_COUNT];

    // V421.16: m_HasRecoveredAfterLoad entfernt — Recovery passiert jetzt einmalig in OnGameLoadingComplete

    [Preserve]
    protected override void OnCreate()
    {
        base.OnCreate();
        m_CityConfigurationSystem = World.GetOrCreateSystemManaged<Game.City.CityConfigurationSystem>();
        m_ModificationBarrier = World.GetOrCreateSystemManaged<ModificationBarrier4B>();
        m_TrafficLightsQuery = GetEntityQuery(new EntityQueryDesc
        {
            All = new ComponentType[1] { ComponentType.ReadOnly<TrafficLights>() },
            Any = new ComponentType[1] { ComponentType.ReadOnly<Updated>() }
        });
        RequireForUpdate(m_TrafficLightsQuery);
        // V459.2.0: Worker-Thread-Indizes liegen in [0, MaxJobThreadCount] (Main-Thread = 0); +1 Block als Reserve, der Job klemmt zusaetzlich.
        m_MaskDiagArray = new NativeArray<int>((JobsUtility.MaxJobThreadCount + 1) * CustomPhaseUtils.SLOT_COUNT, Allocator.Persistent);
    }

    [Preserve]
    protected override void OnDestroy()
    {
        // V459.2.0: Der Init-Job haelt das Diagnose-Array (m_MaskDiag) — Complete VOR Dispose, IsCreated-Guard (Checkliste "neues System/
        // persistente NativeContainer"). PTLIS hatte bisher kein OnDestroy, weil es keinen persistenten State besass.
        CompleteDependency();
        if (m_MaskDiagArray.IsCreated)
        {
            m_MaskDiagArray.Dispose();
        }
        base.OnDestroy();
    }

    // V421.16: Entity Recovery direkt in OnGameLoadingComplete
    // KRITISCH: OnUpdate wird durch RequireForUpdate blockiert wenn keine "Updated" Entities existieren!
    // Daher muss die Recovery HIER passieren, nicht im OnUpdate.
    protected override void OnGameLoadingComplete(Purpose purpose, GameMode mode)
    {
        base.OnGameLoadingComplete(purpose, mode);

        if (purpose == Purpose.LoadGame || purpose == Purpose.NewGame)
        {
            Mod.LogDebug($"[V421.16] OnGameLoadingComplete: Starting entity recovery (Purpose={purpose})"); // V442.41: DEBUG (Load-Spur (Ergebnis-Zeile bleibt INFO))
            // V445.4: Werte-Heilung VOR der Recovery — die Recovery taggt danach ALLE TrafficLights-Nodes mit
            // Updated, also auch jede hier geheilte Node (kein zweiter Structural Change noetig).
            HealCustomTrafficLightsAfterLoad();
            RecoverEntityReferencesAfterLoad();
        }
    }

    /// <summary>
    /// V445.4 (Self-Healing nach Load). V445.9-KORREKTUR der V445.4-Praemisse "TLE und TTE teilen die Typnamen, TLE-
    /// Saves koennen hier Zustaende tragen": am Decomp WIDERLEGT. Der serialisierte Schluessel einer Komponente ist
    /// der AssemblyQualifiedName (Colossal.Serialization.Entities ComponentSerializer.cs:38 SerializeType), beim Laden
    /// per Type.GetType(name) aufgeloest und bei Fehlschlag NUR ueber die FormerlySerializedAs-Tabelle (:51-65,
    /// ComponentSerializerLibrary.UpdateTypeTable :113-121); TTE traegt kein FormerlySerializedAs (Vollgrep 0) =>
    /// TLE-/Fork-Komponenten (anderer Namespace + Assembly) landen im ObsoleteComponentSerializer und werden
    /// uebersprungen (EntityDeserializer.cs:369-374, Log "Not serializable type"). Hier kommen also ausschliesslich
    /// Komponenten an, die ein TTE-Build geschrieben hat (immer aktuelles Schema) — dieser Heal adressiert TTE-EIGENE
    /// Zustaende (0-Phasen-CustomPhase, s. (1)), Korruption und Fremd-Mod-Schreiber auf TTE-Typen, keine Fremdformate.
    /// Schreib-Inventar (Teil 3, "kann der Heal eigene Daten beschaedigen?"): SetPatternOnly(Vanilla) nur bei 0 Phasen
    /// oder unbekanntem Pattern-Wert, SetDynamicPhaseMode(0) nur bei 0 Phasen, Ped-Sanitize nur ausserhalb [0.1, 10]
    /// (Slider 0.5..10 ist nie betroffen), AddComponent nur fuer FEHLENDE Mask-Buffer, GW-Austritt (6) nur fuer ein
    /// GW-Mitglied OHNE Phasen — Phasen, Masken, Multiplikatoren und Timer werden nie angefasst, GW-Felder nur in (6).
    /// Ein zusaetzlicher Guard waere eine Attrappe (DOKTRIN F-2).
    /// Laeuft einmal je Load (LoadGame/NewGame) VOR RecoverEntityReferencesAfterLoad. Reine WERTE-Checks: keine
    /// Schema-/Format-Aenderung, keine neuen Felder.
    ///   (1) Pattern CustomPhase OHNE CustomPhaseData-Buffer oder mit LEEREM Buffer => Pattern auf Vanilla.
    ///       Seit H-1 (Execute, hasCustomPhases) laeuft so eine Node ohnehin als Vanilla-Ampel; hier wird nur
    ///       das Pattern ehrlich gemacht, damit Panel (zeigte sonst "CustomPhase" mit leerer Phasenliste und
    ///       aktivem GW-Button) und Simulation dieselbe Wahrheit zeigen. Flags (obere 16 Bit) bleiben erhalten
    ///       (SetPatternOnly). Verlust fuer den User (V445.9 praezisiert): keine Konfiguration — 0 Phasen = 0 Phasen-
    ///       Daten; verloren geht die Pattern-WAHL (nach dem Load zeigt das Panel Vanilla, ein erneuter CustomPhase-
    ///       Klick legt die drei Buffer wieder an) und ein stehender DynPhase-Mode (3). Szenario "letzte Phase
    ///       geloescht, gespeichert, geladen, dann neue Phase gewollt" kostet genau diesen einen Klick; innerhalb
    ///       einer Session (ohne Load) greift der Heal nie.
    ///   (2) Pattern-Wert ausserhalb des TTE-Enums (Fork-Erweiterungen, Korruption) => Vanilla.
    ///       SplitPhasingAdvancedObsolete (3) kommt hier nie an (CustomTrafficLights.Deserialize migriert es
    ///       auf SplitPhasing); faellt es doch durch (Fremd-Schreiber), greift der default-Zweig.
    ///   (3) V445.6: Wer in (1) CustomPhase verlaesst, nimmt wie der UI-Pfad (CallMainPanelUpdatePattern,
    ///       V443.33) die Selbstjustierung mit: m_DynamicPhaseMode => 0. Ohne Phasen gibt es nichts zu restoren
    ///       (DynPhaseRestorePhases waere ein No-op), NeedsReset wird wie dort geloescht. Ein stehender Mode > 0
    ///       auf einer Vanilla-Node haette spaeter den GW-Beitritt blockiert (CallUpdateSyncSettings: REJECTED
    ///       bei m_DynamicPhaseMode > 0) — fuer den User unsichtbar, weil das Panel bei Vanilla keinen
    ///       DynPhase-Schalter zeigt. Erreichbar: alle Phasen loeschen (NotifyPhaseTopologyChanged laesst den
    ///       Mode stehen), dann speichern.
    ///   (4) V445.6 (Opus-Audit N-7): m_PedestrianPhaseDurationMultiplier fuer JEDE Node (auch mit korrektem
    ///       Pattern) durch CustomTrafficLights.SanitizePedestrianPhaseDurationMultiplier (Formel-Quelle) —
    ///       NaN/+Inf liesse im Vanilla-Pfad die Fussgaengerphase nie enden (Dauergruen). Deserialize sanitized
    ///       seit V445.6 selbst; dieser Check ist Defense-in-Depth fuer Schreiber ZWISCHEN Deserialize und
    ///       OnGameLoadingComplete (Fremd-Mod-Hooks). Erwartete Kennzahl: 0.
    ///   (5) V445.6: Pattern CustomPhase MIT Phasen, aber OHNE EdgeGroupMask- oder SubLaneGroupMask-Buffer =>
    ///       fehlende Buffer leer anlegen (Phasen bleiben erhalten). Zwei-Deckel-Klasse wie H-1: das Execute-Gate
    ///       (hasCustomPhases) prueft die Accessor-Laengen BEIDER Mask-Buffer, das PTLS-Gate (V445.3) nur die
    ///       Phasenzahl — ohne Buffer initialisierte dieses System die Node als Vanilla (Vanilla-Masken/-Count),
    ///       waehrend PatchedTrafficLightSystem sie als CustomPhase tickt (CustomStateMachine ueber den
    ///       Phasen-Buffer): zwei Systeme, zwei Wahrheiten. TTE legt alle drei Buffer gemeinsam an
    ///       (CallMainPanelUpdatePattern); der Zustand ist nur ueber Fremd-Schreiber oder Korruption erreichbar.
    ///       CustomPhaseUtils.ValidateBuffer fuellt die leeren Buffer beim Re-Init (Updated-Tag aus der Recovery).
    ///   (6) V449.0: GW-Mitglied (CustomTrafficLights.IsGreenWaveMember) OHNE Phasen (kein CustomPhaseData-Buffer
    ///       oder leer) => Austritt ueber die Formel-Quelle CustomTrafficLights.ClearSyncMembership (bit-identisch
    ///       zum UI-Austritt SyncGroupSystem.RemoveIntersectionFromGroup). Ursache (User-Report "Ampeln verschwinden
    ///       bei GW"; Analyse workspace/2026-10-13/GW_0Phase_Collision_Analysis.md): (1) machte die Node zur
    ///       Vanilla-Ampel, liess aber m_UseSyncedCycle/m_SyncGroupId stehen => Geister-Mitglied, das SyncGroupSystem
    ///       weiter im Gruppen-Index fuehrt und (vor V449.0) mit Default-Offset 0 zur REFERENZ waehlte — die ganze
    ///       Gruppe synchronisierte dann nie (Referenz-Guard seit V449.0 in UpdateGroupReferencesBasedOnOffset).
    ///       Bewusst PATTERN-UNABHAENGIG und ausserhalb des switch: deckt den Erst-Heal (CustomPhase + 0 Phasen) UND
    ///       den Zweit-Load eines Saves, das nach (1) mit Vanilla + GW-Flags gespeichert wurde (idempotent).
    ///       V458.2: AUCH Pattern != CustomPhase MIT Phasen — Alt-Saves aus 3.3.x koennen diesen Zustand tragen
    ///       (V449.1-Bug: Pattern-Wechsel liess GW-Mitgliedschaft stehen; gefixt V458.1 per
    ///       RemoveIntersectionFromGroup). Die Gruppe und ihre uebrigen Mitglieder bleiben unberuehrt.
    /// Schema-Versionen sind von aussen NICHT pruefbar und muessen es nicht sein: CustomTrafficLights.Deserialize
    /// liest jede Version gated ein und normalisiert m_SchemaVersion auf den aktuellen Stand, CustomPhaseData
    /// haelt seine Version privat und heilt NaN/Inf selbst (V442.80). Dieser Werte-Check ersetzt den Schema-Check.
    /// Log-Policy (V442.41): INFO nur mit Wirkung (N > 0), sonst DEBUG.
    /// </summary>
    private void HealCustomTrafficLightsAfterLoad()
    {
        var query = GetEntityQuery(ComponentType.ReadWrite<CustomTrafficLights>(), ComponentType.ReadOnly<TrafficLights>());
        int checkedCount = 0;
        int healedNodes = 0;             // V445.6: Nodes mit >= 1 Korrektur (eine Node kann mehrere Zaehler treffen)
        int healedEmptyCustomPhase = 0;
        int healedUnknownPattern = 0;
        int healedDynPhaseMode = 0;      // V445.6 (3)
        int healedPedMultiplier = 0;     // V445.6 (4, Opus N-7)
        int healedMissingMaskBuffers = 0; // V445.6 (5)
        int healedGreenWave = 0;          // V449.0 (6)
        NativeArray<Entity> entities = default;
        try
        {
            entities = query.ToEntityArray(Allocator.Temp);
            checkedCount = entities.Length;
            for (int i = 0; i < entities.Length; i++)
            {
                Entity entity = entities[i];
                CustomTrafficLights ctl = EntityManager.GetComponentData<CustomTrafficLights>(entity);
                bool changed = false;    // ctl-Wert geaendert => SetComponentData
                bool structural = false; // V445.6 (5): Buffer angelegt (ctl unveraendert)
                switch (ctl.GetPatternOnly())
                {
                    case CustomTrafficLights.Patterns.Vanilla:
                    case CustomTrafficLights.Patterns.SplitPhasing:
                    case CustomTrafficLights.Patterns.ProtectedCentreTurn:
                    case CustomTrafficLights.Patterns.ModDefault:
                        break;
                    case CustomTrafficLights.Patterns.CustomPhase:
                        if (!EntityManager.TryGetBuffer<CustomPhaseData>(entity, true, out DynamicBuffer<CustomPhaseData> phases) || phases.Length == 0)
                        {
                            ctl.SetPatternOnly(CustomTrafficLights.Patterns.Vanilla);
                            changed = true;
                            healedEmptyCustomPhase++;
                            // V445.6 (3): Spiegel des UI-Pfads beim Verlassen von CustomPhase (Begruendung im Kopf).
                            if (ctl.m_DynamicPhaseMode > 0)
                            {
                                ctl.SetDynamicPhaseMode(0);
                                ctl.m_DynPhaseNeedsReset = false;
                                healedDynPhaseMode++;
                            }
                        }
                        else
                        {
                            // V445.6 (5): Begleit-Buffer sicherstellen (Begruendung im Kopf). AddComponent<T> fuer
                            // Buffer-Typen = Muster CallMainPanelUpdatePattern; der leere Buffer wird beim Re-Init
                            // von CustomPhaseUtils.ValidateBuffer befuellt. Structural Change ist hier erlaubt
                            // (Main-Thread, kein Job in Flight; RecoverEntityReferencesAfterLoad macht direkt danach
                            // selbst einen). `phases` wird danach nicht mehr benutzt (Handle waere invalidiert).
                            if (!EntityManager.HasBuffer<EdgeGroupMask>(entity))
                            {
                                EntityManager.AddComponent<EdgeGroupMask>(entity);
                                structural = true;
                            }
                            if (!EntityManager.HasBuffer<SubLaneGroupMask>(entity))
                            {
                                EntityManager.AddComponent<SubLaneGroupMask>(entity);
                                structural = true;
                            }
                            if (structural)
                            {
                                healedMissingMaskBuffers++;
                            }
                        }
                        break;
                    default:
                        ctl.SetPatternOnly(CustomTrafficLights.Patterns.Vanilla);
                        changed = true;
                        healedUnknownPattern++;
                        break;
                }
                // V445.6 (4, Opus N-7): Ped-Multiplier fuer jede Node, unabhaengig vom Pattern-Ergebnis.
                float pedMult = ctl.m_PedestrianPhaseDurationMultiplier;
                float pedMultSane = CustomTrafficLights.SanitizePedestrianPhaseDurationMultiplier(pedMult);
                if (float.IsNaN(pedMult) || pedMultSane != pedMult)
                {
                    ctl.SetPedestrianPhaseDurationMultiplier(pedMultSane);
                    changed = true;
                    healedPedMultiplier++;
                }
                // V449.0 (6): Gruene-Welle-Mitgliedschaft clearen wenn ungueltig. GW erfordert CustomPhase (UI-Gate
                // in CallUpdateSyncSettings); ein Mitglied mit anderem Pattern kann nur durch den V449.1-Bug
                // (Pattern-Wechsel liess Mitgliedschaft stehen, gefixt V458.1) oder Fremd-Mod-Eingriff entstehen.
                // V458.2 [SELBSTKORREKTUR]: Pattern-Check ergaenzt — Alt-Saves aus 3.3.x koennen Zombies tragen
                // (GW-Mitglied mit Pattern=Vanilla/SplitPhasing + Phasen im Buffer). Ohne diesen Heal blieb die
                // Node Gruppen-Mitglied, konnte Referenz werden und die ganze Gruppe desynchronisieren.
                // Eigener, frischer Buffer-Handle: der CustomPhase-Zweig oben kann per AddComponent einen
                // Structural Change ausgeloest haben (sein `phases`-Handle gilt danach nicht mehr).
                if (ctl.IsGreenWaveMember()
                    && (ctl.GetPatternOnly() != CustomTrafficLights.Patterns.CustomPhase
                        || !EntityManager.TryGetBuffer<CustomPhaseData>(entity, true, out DynamicBuffer<CustomPhaseData> gwPhases)
                        || gwPhases.Length == 0))
                {
                    ctl.ClearSyncMembership(); // Formel-Quelle — bit-identisch zum UI-Austritt (RemoveIntersectionFromGroup)
                    changed = true;
                    healedGreenWave++;
                }
                if (changed)
                {
                    EntityManager.SetComponentData(entity, ctl);
                }
                if (changed || structural)
                {
                    healedNodes++;
                }
            }
        }
        finally
        {
            if (entities.IsCreated)
                entities.Dispose();
        }

        if (healedNodes > 0)
        {
            Mod.LogInfo($"[V445.6] Self-healing: {healedNodes} nodes cleaned (TLE migration/corrupt data) — {healedEmptyCustomPhase} CustomPhase without phases -> Vanilla ({healedDynPhaseMode} of them with DynPhase mode cleared), {healedUnknownPattern} unknown pattern -> Vanilla, {healedMissingMaskBuffers} CustomPhase with missing mask buffer(s) re-created, {healedPedMultiplier} ped-multiplier sanitized, {healedGreenWave} green-wave membership(s) cleared (non-CustomPhase pattern or no phases) ({checkedCount} CustomTrafficLights nodes checked)");
        }
        else
        {
            Mod.LogDebug($"[V445.6] Self-healing: nothing to clean ({checkedCount} CustomTrafficLights nodes checked)");
        }
    }

    // =====================================================================================================
    // V445.5 (Audit F-14): LIVE-SIGNAL-DIAGNOSE — nur bei Debug-Logging (Options-Schalter).
    // Das Gizmo (UISystem.Overlay.RedrawGizmo) zeichnet m_GroupMask der EDITIERTEN/angesehenen Phase, nie das
    // tatsaechliche m_Signal (Go/Yield/SafeStop/Stop/None), das die Fahrzeuge lesen (Decomp
    // CarLaneSpeedIterator.IterateNextLane). Ohne diese Zahl war "Ampel rot, Fahrzeuge fahren trotzdem"
    // nicht entscheidbar. Vorgehen: Snapshot (Node-State + je Signal-Lane Signal/Maske) VOR dem Schedule per
    // EntityManager, nach dem Job ein Complete() (Sync-Point auf den eigenen Job — deshalb NUR bei Debug; in
    // Modification4B wartet SecondaryObjectSystem ohnehin auf ihn) und Vergleich alt/neu.
    // Grenzen (ehrlich): Lanes, die ihr LaneSignal erst per ECB bekommen (Crosswalks in CustomPhaseProcessor),
    // sind erst nach ModificationBarrier4B sichtbar und fehlen im Delta; ExtraLaneSignal (ECB) ebenso —
    // gezaehlt werden nur die Direktwrites auf m_LaneSignalData (das ist der Pfad des Audit-Verdachts).
    // Spam-Schutz: Detail je Lane nur bei <= DIAG_DETAIL_MAX_NODES Updated-Nodes (Editor-Klick = 1, Strassenbau
    // = wenige); der Load-Sturm aus RecoverEntityReferencesAfterLoad taggt ALLE Ampeln => nur Summenzeile.
    // Zusaetzlich harter Deckel DIAG_DETAIL_MAX_LANES je Lauf.
    // Kennzahlen (Zessons-Testrunde): "Go/Yield->Stop" = Hard-Cuts ohne Raeumzeit (Audit F-01 — V450.0: fuer Nodes
    // im Ongoing-State MUSS die Zahl jetzt 0 sein, CustomPhaseProcessor.ProcessLanes schickt eine vom Edit beschnittene
    // laufende Phase in den Ending-State; V450.1: MUSS fuer JEDE CustomPhase-Node 0 sein — der Count-Guard-Reset
    // "laufende Phase geloescht" ist jetzt Ending/Next=1 (ApplySignalGroupCountGuard clearanceOnReset) und Yield-Lanen
    // fallen unter die Raeumzeit-Regel; ein Rest > 0 ist ein BEFUND, nicht mehr "dokumentierte Restluecke". Einzige
    // Ausnahme: Vanilla-/SplitPhasing-/ProtectedCentreTurn-Nodes nach Strassenbau/Pattern-Wechsel, Vanilla-Init-Semantik),
    // "->None" = signalfreie Lanes (Audit F-02 — MUSS seit V445.5 immer 0 sein), "->SafeStop" = Gelb-Zustand
    // (Ending/Extending-State; seit V450.0 auch die Raeumzeit fuer Lanes, die ein Edit aus der laufenden Phase nimmt —
    // die Hard-Cuts wandern von Go/Yield->Stop hierher).
    // V445.8: zusaetzlich "[V445.8 SECONDARY-DIAG] secondaryOnNode=x withLaneSignal=y withCrosswalk=c nodeSubLanes=z"
    // — V445.9: x > 0 ist ERLAUBT (Node-Secondary-Lanen existieren, SecondaryLaneSystem isNode), entscheidend sind
    // y und c (muessen 0 sein; Begruendung an den m_SignalDiagSecondary*-Feldern unten).
    // =====================================================================================================
    private const int DIAG_DETAIL_MAX_NODES = 4;
    private const int DIAG_DETAIL_MAX_LANES = 64;

    private struct SignalDiagNode
    {
        public Entity m_Node;
        public TrafficLights m_Before;
        public int m_LaneStart;
        public int m_LaneCount;
    }

    private struct SignalDiagLane
    {
        public Entity m_Lane;
        public LaneSignal m_Before;
    }

    // Pool-Muster (DOKTRIN 2c): einmal allokiert, je Lauf Clear — befuellt NUR bei Debug.
    private readonly List<SignalDiagNode> m_SignalDiagNodes = new();
    private readonly List<SignalDiagLane> m_SignalDiagLanes = new();

    // V445.8 (SECONDARY-DIAG): entscheidet die V445.7-Beweisluecke §3.1 ("SecondaryLanes existieren NUR als
    // Edge-SubLanes" ist seit V445.7 nur noch [ANNAHME] — SecondaryLaneSystem iteriert auch Node-Owner, Decomp
    // :1895-1909/:1340; ob ein Node-Lane-Prefab SecondaryNetLane-Daten traegt, ist Asset-Wissen). Gezaehlt im
    // Snapshot (dieselbe SubLane-Schleife, EntityManager wie der Rest der Diagnose — der Job fasst weder die
    // SecondaryLane-Komponente noch die LaneSignal-EXISTENZ an, die ECB spielt erst in 4B => vor == nach dem Job):
    // alle SubLanes der Updated-Nodes (Grundgesamtheit), davon mit SecondaryLane, davon zusaetzlich mit LaneSignal.
    // Erwartung IMMER 0/0 — jeder andere Wert WIDERLEGT die V445.6c-Annahme (dann gibt CustomPhaseProcessor Loop 1
    // so einer Lane Maske 0 statt der Fahrrad-Maske, und der entfernte Loop 3 war kein toter Code). Der Load-Sturm
    // (RecoverEntityReferencesAfterLoad taggt ALLE Ampeln) liefert die groesste Grundgesamtheit: bleibt die Zeile dort
    // aus, gilt die Antwort fuer die ganze Stadt. Log nur bei > 0 (Auftrag), sonst still.
    // V445.9 (Teil 5.1, Decomp-Praezisierung der Erwartung): secondaryOnNode > 0 ist KEIN Widerspruch —
    // SecondaryLaneSystem erzeugt Secondary-Lanen auch fuer Node-Owner (isNode :336 wird nur durchgereicht, kein
    // eigener Pfad) — aber es vergibt NIE ein LaneSignal (Vollgrep "LaneSignal" in SecondaryLaneSystem.cs = 0 Treffer),
    // und eine Node-CarLane aus einem Secondary-Prefab entsteht nicht (LaneSystem :2062). Das Loop-1-Gate in
    // CustomPhaseProcessor (hasLaneSignal || Crosswalk) ist deshalb nur ueber eine Secondary-Lane MIT Signal oder MIT
    // Crosswalk-Flag erreichbar: withLaneSignal ist [SICHER] 0, withCrosswalk bleibt Asset-Wissen ([ANNAHME] 0) und wird
    // deshalb als DRITTER Zaehler mitgemessen. WIDERLEGT ist V445.6c erst bei withLaneSignal > 0 oder withCrosswalk > 0;
    // reines secondaryOnNode > 0 wird als Info geloggt (Grundgesamtheit bleibt x/y).
    private int m_SignalDiagNodeSubLanes;
    private int m_SignalDiagSecondaryOnNode;
    private int m_SignalDiagSecondaryWithSignal;
    private int m_SignalDiagSecondaryWithCrosswalk; // V445.9

    private void CaptureSignalDiagSnapshot()
    {
        m_SignalDiagNodes.Clear();
        m_SignalDiagLanes.Clear();
        m_SignalDiagNodeSubLanes = 0; // V445.8 (SECONDARY-DIAG)
        m_SignalDiagSecondaryOnNode = 0;
        m_SignalDiagSecondaryWithSignal = 0;
        m_SignalDiagSecondaryWithCrosswalk = 0; // V445.9
        NativeArray<Entity> nodes = default;
        try
        {
            // Dieselbe Query wie der Job (im Kompat-Modus die CTL-gefilterte Instanz) => dieselben Nodes.
            nodes = m_TrafficLightsQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < nodes.Length; i++)
            {
                Entity node = nodes[i];
                SignalDiagNode rec = new SignalDiagNode
                {
                    m_Node = node,
                    m_Before = EntityManager.GetComponentData<TrafficLights>(node),
                    m_LaneStart = m_SignalDiagLanes.Count,
                    m_LaneCount = 0 // wird nach der Lane-Schleife gesetzt (Init vollstaendig fuer check_job_field_init.py)
                };
                if (EntityManager.TryGetBuffer<SubLane>(node, true, out DynamicBuffer<SubLane> subLanes))
                {
                    for (int j = 0; j < subLanes.Length; j++)
                    {
                        Entity lane = subLanes[j].m_SubLane;
                        bool hasSignal = EntityManager.TryGetComponent<LaneSignal>(lane, out LaneSignal signal);
                        if (hasSignal)
                        {
                            m_SignalDiagLanes.Add(new SignalDiagLane { m_Lane = lane, m_Before = signal });
                        }
                        // V445.8 (SECONDARY-DIAG): Zaehlung ueber ALLE SubLanes der Node (Begruendung am Feld).
                        m_SignalDiagNodeSubLanes++;
                        if (EntityManager.HasComponent<SecondaryLane>(lane))
                        {
                            m_SignalDiagSecondaryOnNode++;
                            if (hasSignal) m_SignalDiagSecondaryWithSignal++;
                            // V445.9: zweite Haelfte des Loop-1-Gates (Crosswalk-Flag) — s. Feld-Kommentar.
                            if (EntityManager.TryGetComponent<PedestrianLane>(lane, out PedestrianLane secondaryPed)
                                && (secondaryPed.m_Flags & PedestrianLaneFlags.Crosswalk) != 0)
                            {
                                m_SignalDiagSecondaryWithCrosswalk++;
                            }
                        }
                    }
                }
                rec.m_LaneCount = m_SignalDiagLanes.Count - rec.m_LaneStart;
                m_SignalDiagNodes.Add(rec);
            }
        }
        finally
        {
            if (nodes.IsCreated)
                nodes.Dispose();
        }
    }

    private static bool IsGoLike(LaneSignalType signal)
    {
        return signal == LaneSignalType.Go || signal == LaneSignalType.Yield;
    }

    private static bool HasSignalDelta(in LaneSignal before, in LaneSignal now)
    {
        return now.m_Signal != before.m_Signal || now.m_GroupMask != before.m_GroupMask;
    }

    private void LogSignalDiagDelta()
    {
        // Zwischen Capture und hier liegt KEIN Structural Change (Job-Complete ist keiner; die ECB spielt erst
        // ModificationBarrier4B ab) => jede Snapshot-Entity existiert noch, Lesen ohne Exists-Guard ist sicher.
        int nodeCount = m_SignalDiagNodes.Count;
        bool detail = nodeCount <= DIAG_DETAIL_MAX_NODES;
        int detailLines = 0;
        int sumLanes = 0, sumChanged = 0, sumToStop = 0, sumToGo = 0, sumToNone = 0, sumToSafeStop = 0;
        for (int n = 0; n < nodeCount; n++)
        {
            SignalDiagNode rec = m_SignalDiagNodes[n];
            TrafficLights after = EntityManager.GetComponentData<TrafficLights>(rec.m_Node);
            int laneEnd = rec.m_LaneStart + rec.m_LaneCount;
            int changed = 0, toStop = 0, toGo = 0, toNone = 0, toSafeStop = 0;
            for (int l = rec.m_LaneStart; l < laneEnd; l++)
            {
                SignalDiagLane laneRec = m_SignalDiagLanes[l];
                if (!EntityManager.TryGetComponent<LaneSignal>(laneRec.m_Lane, out LaneSignal now) || !HasSignalDelta(in laneRec.m_Before, in now))
                {
                    continue;
                }
                changed++;
                if (now.m_Signal != laneRec.m_Before.m_Signal)
                {
                    if (IsGoLike(laneRec.m_Before.m_Signal) && now.m_Signal == LaneSignalType.Stop) toStop++;
                    else if (!IsGoLike(laneRec.m_Before.m_Signal) && IsGoLike(now.m_Signal)) toGo++;
                    if (now.m_Signal == LaneSignalType.None) toNone++;
                    else if (now.m_Signal == LaneSignalType.SafeStop) toSafeStop++;
                }
            }
            sumLanes += rec.m_LaneCount;
            sumChanged += changed;
            sumToStop += toStop;
            sumToGo += toGo;
            sumToNone += toNone;
            sumToSafeStop += toSafeStop;
            if (!detail)
            {
                continue;
            }
            Mod.LogDebug($"[V445.5 SIGNAL-DIAG] Node={rec.m_Node.Index} state={rec.m_Before.m_State}->{after.m_State} csg={rec.m_Before.m_CurrentSignalGroup}->{after.m_CurrentSignalGroup} next={rec.m_Before.m_NextSignalGroup}->{after.m_NextSignalGroup} count={rec.m_Before.m_SignalGroupCount}->{after.m_SignalGroupCount} lanes={rec.m_LaneCount} changed={changed} (Go/Yield->Stop={toStop} ->Go/Yield={toGo} ->None={toNone} ->SafeStop={toSafeStop})");
            for (int l = rec.m_LaneStart; l < laneEnd && detailLines < DIAG_DETAIL_MAX_LANES; l++)
            {
                SignalDiagLane laneRec = m_SignalDiagLanes[l];
                if (!EntityManager.TryGetComponent<LaneSignal>(laneRec.m_Lane, out LaneSignal now) || !HasSignalDelta(in laneRec.m_Before, in now))
                {
                    continue;
                }
                detailLines++;
                Mod.LogDebug($"[V445.5 SIGNAL-DIAG]   Node={rec.m_Node.Index} Lane={laneRec.m_Lane.Index} signal={laneRec.m_Before.m_Signal}->{now.m_Signal} mask=0x{laneRec.m_Before.m_GroupMask:X4}->0x{now.m_GroupMask:X4}");
            }
        }
        if (!detail)
        {
            Mod.LogDebug($"[V445.5 SIGNAL-DIAG] {nodeCount} nodes re-initialised (per-lane detail suppressed above {DIAG_DETAIL_MAX_NODES} nodes) lanes={sumLanes} changed={sumChanged} (Go/Yield->Stop={sumToStop} ->Go/Yield={sumToGo} ->None={sumToNone} ->SafeStop={sumToSafeStop})");
        }
        else if (sumChanged > detailLines)
        {
            Mod.LogDebug($"[V445.5 SIGNAL-DIAG] per-lane detail capped at {DIAG_DETAIL_MAX_LANES} lines ({sumChanged} changed lanes in total)");
        }
        // V445.8 (SECONDARY-DIAG): nur bei Treffern — mit Grundgesamtheit x/y (DOKTRIN §1 Stufe 5).
        // V445.9: ZWEI Stufen (Begruendung am Feld-Kommentar): Signal oder Crosswalk auf einer Secondary-Lane = Loop-1-Gate
        // erreichbar = V445.6c WIDERLEGT (Befund); nur Secondary-Lanen ohne beides = erwartbar (Info, kein Befund).
        if (m_SignalDiagSecondaryWithSignal > 0 || m_SignalDiagSecondaryWithCrosswalk > 0)
        {
            Mod.LogDebug($"[V445.8 SECONDARY-DIAG] secondaryOnNode={m_SignalDiagSecondaryOnNode} withLaneSignal={m_SignalDiagSecondaryWithSignal} withCrosswalk={m_SignalDiagSecondaryWithCrosswalk} nodeSubLanes={m_SignalDiagNodeSubLanes} nodes={nodeCount} — BEFUND: Loop-1-Gate fuer Secondary-Lanen erreichbar, V445.6c WIDERLEGT, s. CustomPhaseProcessor Loop-1-Kommentar");
        }
        else if (m_SignalDiagSecondaryOnNode > 0)
        {
            Mod.LogDebug($"[V445.9 SECONDARY-DIAG] secondaryOnNode={m_SignalDiagSecondaryOnNode} (ohne LaneSignal/Crosswalk) nodeSubLanes={m_SignalDiagNodeSubLanes} nodes={nodeCount} — erwartbar (SecondaryLaneSystem-Lanen mit Node-Owner), kein Loop-1-Treffer");
        }
        m_SignalDiagNodes.Clear();
        m_SignalDiagLanes.Clear();
    }

    [Preserve]
    protected override void OnUpdate()
    {
        // V421.16: Recovery jetzt in OnGameLoadingComplete (war hier nie erreichbar wegen RequireForUpdate!)

        // V445.5 (F-14): Flag EINMAL lesen — Snapshot und Vergleich muessen dieselbe Entscheidung sehen.
        bool signalDiag = Mod.IsDebugLoggingEnabled;
        if (signalDiag)
        {
            CaptureSignalDiagSnapshot();
            // V459.2.0 (MASK-DIAG): Zaehler dieses Laufs auf 0. Complete VOR dem Main-Thread-Schreiben (Bugklasse E1-1): ein Job des
            // Vorlaufs (Debug war damals aus) haelt das Array zwar nur ohne Schreibzugriff, aber Complete macht die Reihenfolge
            // beweisbar statt plausibel. Nur im Debug-Pfad — dort wird ohnehin synchron gewartet (siehe unten).
            CompleteDependency();
            for (int slot = 0; slot < m_MaskDiagArray.Length; slot++)
            {
                m_MaskDiagArray[slot] = 0;
            }
        }

        m_ExtraTypeHandle.Update(ref base.CheckedStateRef);
        JobHandle dependency = JobChunkExtensions.ScheduleParallel(new InitializeTrafficLightsJob
        {
            m_EntityType = InternalCompilerInterface.GetEntityTypeHandle(ref __TypeHandle.__Unity_Entities_Entity_TypeHandle, ref base.CheckedStateRef),
            m_OwnerType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Common_Owner_RO_ComponentTypeHandle, ref base.CheckedStateRef),
            m_SubLaneType = InternalCompilerInterface.GetBufferTypeHandle(ref __TypeHandle.__Game_Net_SubLane_RO_BufferTypeHandle, ref base.CheckedStateRef),
            m_SubObjectType = InternalCompilerInterface.GetBufferTypeHandle(ref __TypeHandle.__Game_Objects_SubObject_RO_BufferTypeHandle, ref base.CheckedStateRef),
            m_TrafficLightsType = InternalCompilerInterface.GetComponentTypeHandle(ref __TypeHandle.__Game_Net_TrafficLights_RW_ComponentTypeHandle, ref base.CheckedStateRef),
            m_MasterLaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_MasterLane_RO_ComponentLookup, ref base.CheckedStateRef),
            m_SlaveLaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_SlaveLane_RO_ComponentLookup, ref base.CheckedStateRef),
            m_CarLaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_CarLane_RO_ComponentLookup, ref base.CheckedStateRef),
            m_PedestrianLaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_PedestrianLane_RO_ComponentLookup, ref base.CheckedStateRef),
            m_SecondaryLaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_SecondaryLane_RO_ComponentLookup, ref base.CheckedStateRef),
            m_CurveData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_Curve_RO_ComponentLookup, ref base.CheckedStateRef),
            m_EdgeData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_Edge_RO_ComponentLookup, ref base.CheckedStateRef),
            m_NodeData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_Node_RO_ComponentLookup, ref base.CheckedStateRef),
            m_LaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_Lane_RO_ComponentLookup, ref base.CheckedStateRef),
            m_PointOfInterestData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Common_PointOfInterest_RO_ComponentLookup, ref base.CheckedStateRef),
            m_TempData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Tools_Temp_RO_ComponentLookup, ref base.CheckedStateRef),
            m_HiddenData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Tools_Hidden_RO_ComponentLookup, ref base.CheckedStateRef),
            m_PrefabRefData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_PrefabRef_RO_ComponentLookup, ref base.CheckedStateRef),
            m_PrefabCarLaneData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_CarLaneData_RO_ComponentLookup, ref base.CheckedStateRef),
            m_PrefabMoveableBridgeData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Prefabs_MoveableBridgeData_RO_ComponentLookup, ref base.CheckedStateRef),
            m_SubLanes = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Net_SubLane_RO_BufferLookup, ref base.CheckedStateRef),
            m_Overlaps = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Net_LaneOverlap_RO_BufferLookup, ref base.CheckedStateRef),
            m_ConnectedEdges = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Net_ConnectedEdge_RO_BufferLookup, ref base.CheckedStateRef),
            m_SubObjects = InternalCompilerInterface.GetBufferLookup(ref __TypeHandle.__Game_Objects_SubObject_RO_BufferLookup, ref base.CheckedStateRef),
            m_LaneSignalData = InternalCompilerInterface.GetComponentLookup(ref __TypeHandle.__Game_Net_LaneSignal_RW_ComponentLookup, ref base.CheckedStateRef),
            m_LeftHandTraffic = m_CityConfigurationSystem.leftHandTraffic,
            m_ExtraTypeHandle = m_ExtraTypeHandle,
            m_Settings = new TrafficToolEssentialsSettings.Values(Mod.m_Settings),
            m_CommandBuffer = m_ModificationBarrier.CreateCommandBuffer().AsParallelWriter(),
            m_MaskDiag = m_MaskDiagArray, // V459.2.0: immer ein gueltiges (persistentes) Array; geschrieben wird nur mit m_MaskDiagEnabled
            m_MaskDiagEnabled = signalDiag
        }, m_TrafficLightsQuery, base.Dependency);
        m_ModificationBarrier.AddJobHandleForProducer(dependency);
        base.Dependency = dependency;

        // V445.5 (F-14): nur bei Debug — Complete() macht den Job synchron (s. Kommentar an der Diagnose oben).
        if (signalDiag)
        {
            dependency.Complete();
            LogSignalDiagDelta();
            LogMaskDiag(); // V459.2.0: ein Log je Lauf, direkt nach dem Job (das Array ist nach Complete konsistent)
        }
    }

    // =====================================================================================================
    // V459.2.0 (F-0 MASK-DIAG): LIVE-DIAGNOSE der Masken-Zuordnung (CustomPhaseUtils.ValidateBuffer) — nur bei Debug-Logging.
    // Die Frage "verliert TTE Spur-Zuweisungen?" war bis V459.1 NICHT beantwortbar: ValidateBuffer loeschte stumm (kein Log,
    // kein Zaehler; SIGNAL-DIAG zeigt Lane-Signale, nicht Masken). Jede Zahl hat ihre Grundgesamtheit (`in`), die Max-Zahlen
    // sind Meter. Lesehilfe (Testrunde):
    //   rescued > 0     das alte Verfahren (1-m-Box) haette so viele Masken GELOESCHT — jetzt zugeordnet (Datenverlust verhindert).
    //                   maxXZ zeigt die reale Drift; liegt sie nahe EDGE_RESCUE_RADIUS (15 m), ist der Radius zu knapp.
    //   newParked > 0   so viele Masken fanden KEINE Kante/Lane und sind jetzt geparkt (altes Verfahren: geloescht, jetzt erhalten).
    //                   nearestFree max = Abstand zur naechsten noch freien Kante => "mit Radius R haette es gereicht".
    //   dropped > 0     ECHTER Verlust (Park-Limit ueberschritten) -> Warnzeile. Muss in realen Saves 0 sein.
    //   invalid > 0     nicht-endliche Positionen (Deserialize-Sentinel fuer unbekanntes Schema) — erwartet 0.
    //   dup > 0         Entity-Duplikate (Folge des alten UI-Duplikat-Pfads LSD-5) — erwartet 0 nach Bereinigung.
    //   ghost > 0       Geisterbits entfernt (Stale-Write der UI nach Phase-Delete/Swap, Alt-Saves).
    //   capped > 0      Notbremse. V459.5: der Kern hat KEINE Zeilen-/Spalten-Grenzen mehr (bis V459.3.3: 128 Eintraege/Waisen
    //                   bzw. 256 NUETZLICHE Kandidaten, V459.3.1; vorher 64 / 128 FREIE — bei grossen Kreuzungen real erreicht, EC-1)
    //                   und setzt FLAG_*_CAPPED nie mehr. V459.6: SPEICHER-GUARD — capped zaehlt Nodes, deren Scratch-Bedarf
    //                   MaskAssignment.MAX_SCRATCH_BYTES (16 MiB = Matrix ~1445 x 1445) ueberschritt; sie wurden UEBERSPRUNGEN (Maskenbuffer
    //                   unveraendert, nichts gerechnet/geparkt). capped MUSS 0 sein (real max ~190 Eintraege x ~400 Kandidaten = 0,6 MiB);
    //                   ein Wert > 0 loest eine Warnzeile `[V459.6 MASK-DIAG] Speicher-Guard ...` mit capped(edge)/capped(sub) aus.
    //   armGap          V459.3.3: kleinster Abstand zweier ARME einer Node (Meter) + Anteil der Nodes mit Abstand < EDGE_RESCUE_RADIUS an
    //                   den Nodes mit >= 2 Armen (`<15m=x/y nodes`). Misst, ob der Radius auf echten Kreuzungen etwas trennt (Modell der
    //                   Edge-Case-Analyse: 78 % der Kreuzungen < 15 m — dort trennt der Radius nichts, es entscheidet allein das globale
    //                   Optimum) und wie eng die engste Kreuzung ist. Nur ECHTE Arme (Middle-Edges mit Sentinel (0,0,0) zaehlen nicht).
    // Nach einem Load (alle Entities = Null) gilt: entity=0, near+rescued=in, rescued=0, maxXZ < 1 m — sonst hat die Geometrie
    // ueber die Sitzung gedriftet (Testpunkt T2 im Audit).
    // =====================================================================================================
    private void LogMaskDiag()
    {
        int[] sum = m_MaskDiagSum;
        for (int s = 0; s < sum.Length; s++)
        {
            sum[s] = 0;
        }
        int blocks = m_MaskDiagArray.Length / CustomPhaseUtils.SLOT_COUNT;
        for (int b = 0; b < blocks; b++)
        {
            int baseIdx = b * CustomPhaseUtils.SLOT_COUNT;
            for (int s = 0; s < CustomPhaseUtils.SLOT_COUNT; s++)
            {
                sum[s] = CustomPhaseUtils.MaskMatchStats.Combine(s, sum[s], m_MaskDiagArray[baseIdx + s]); // V459.3.3: Summe/Max/Min an EINER Stelle (dieselbe Funktion wie MaskMatchStats.AddTo)
            }
        }
        if (sum[CustomPhaseUtils.S_NODES] == 0)
        {
            return; // Lauf ohne CustomPhase-Node (Vanilla/Split-Re-Init) — nichts zu berichten
        }
        float eRebindM = sum[CustomPhaseUtils.S_E_REBIND_MAX_CM] / 100f;
        float eNearestM = sum[CustomPhaseUtils.S_E_NEAREST_MAX_CM] / 100f;
        float sRebindM = sum[CustomPhaseUtils.S_S_REBIND_MAX_CM] / 100f;
        float sNearestM = sum[CustomPhaseUtils.S_S_NEAREST_MAX_CM] / 100f;
        // V459.3.3: Arm-Abstand (Radius-Kalibrierung). MinGap ist ein MIN-Slot: gespeichert cm + 1, 0 = keine Messung (Combine/Min).
        int gapNodes = sum[CustomPhaseUtils.S_E_GAP_NODES];
        string gapText = gapNodes > 0
            ? $"min={(sum[CustomPhaseUtils.S_E_MIN_GAP_CM] - 1) / 100f:F2}m <{CustomPhaseUtils.EDGE_RESCUE_RADIUS:F0}m={sum[CustomPhaseUtils.S_E_GAP_LT_R]}/{gapNodes} nodes"
            : "n/a";
        Mod.LogDebug($"[V459.2 MASK-DIAG] cpNodes={sum[CustomPhaseUtils.S_NODES]} | edge in={sum[CustomPhaseUtils.S_E_IN]} entity={sum[CustomPhaseUtils.S_E_ENTITY]} near={sum[CustomPhaseUtils.S_E_NEAR]} rescued={sum[CustomPhaseUtils.S_E_RESCUED]} (rebindMaxXZ={eRebindM:F2}m) parked={sum[CustomPhaseUtils.S_E_PARKED]} (+{sum[CustomPhaseUtils.S_E_NEW_PARKED]} new, nearestFree max={eNearestM:F2}m) dropped={sum[CustomPhaseUtils.S_E_DROPPED]} invalid={sum[CustomPhaseUtils.S_E_INVALID]} dup={sum[CustomPhaseUtils.S_E_DUP]} newEmpty={sum[CustomPhaseUtils.S_E_NEW_EMPTY]} ghost={sum[CustomPhaseUtils.S_E_GHOST]} capped={sum[CustomPhaseUtils.S_E_CAPPED]} armGap {gapText}"
            + $" | sub in={sum[CustomPhaseUtils.S_S_IN]} entity={sum[CustomPhaseUtils.S_S_ENTITY]} near={sum[CustomPhaseUtils.S_S_NEAR]} rescued={sum[CustomPhaseUtils.S_S_RESCUED]} (rebindMaxXZ={sRebindM:F2}m) parked={sum[CustomPhaseUtils.S_S_PARKED]} (+{sum[CustomPhaseUtils.S_S_NEW_PARKED]} new, nearestFree max={sNearestM:F2}m) dropped={sum[CustomPhaseUtils.S_S_DROPPED]} invalid={sum[CustomPhaseUtils.S_S_INVALID]} dup={sum[CustomPhaseUtils.S_S_DUP]} ghost={sum[CustomPhaseUtils.S_S_GHOST]} capped={sum[CustomPhaseUtils.S_S_CAPPED]}");
        int dropped = sum[CustomPhaseUtils.S_E_DROPPED] + sum[CustomPhaseUtils.S_S_DROPPED];
        if (dropped > 0)
        {
            Mod.LogWarn($"[V459.2 MASK-DIAG] {dropped} Maske(n) ENDGUELTIG verworfen (Park-Limit ueberschritten: edge {sum[CustomPhaseUtils.S_E_DROPPED]} / sub {sum[CustomPhaseUtils.S_S_DROPPED]}) — Spur-Zuweisungen verloren");
        }
        // V459.3.1 (EC-1): die Notbremse des Matchers war bis V459.2 nur als Zahl `capped=` in der Info-Zeile sichtbar — und wurde dort
        // mit "erwartet 0" angenommen, obwohl grosse Kreuzungen sie real erreichten. Jetzt eine eigene WARNUNG, damit ein Treffer in
        // keiner Testrunde mehr untergeht. capped zaehlt Nodes (der Kern setzt das Flag je Aufruf), nicht Eintraege.
        // V459.5: die Zeilen-/Spalten-Grenzen des Kerns sind entfallen (MaskAssignment.MAX_ROWS / MAX_COLS gibt es nicht mehr) — der Zaehler
        // ist jetzt ein Tripwire und MUSS 0 bleiben; die Warnung bleibt, damit eine kuenftig wieder eingefuehrte Grenze nicht still durchrutscht.
        // V459.6: Den Zaehler setzt der SPEICHER-GUARD (CustomPhaseUtils.TryAllocWork): Scratch-Bedarf > MaskAssignment.MAX_SCRATCH_BYTES. Die Node
        // wird dann uebersprungen — der Maskenbuffer bleibt wie er ist (NICHT geparkt: Park-Limit + Parken haetten bei >1400 Eintraegen die meisten
        // endgueltig verworfen). Die Zuweisungen bleiben ueber die Positions-Stufe von TryGet (MATCH_XZ) lesbar, eine Neuzuordnung findet dort nicht statt.
        int capped = sum[CustomPhaseUtils.S_E_CAPPED] + sum[CustomPhaseUtils.S_S_CAPPED];
        if (capped > 0)
        {
            Mod.LogWarn($"[V459.6 MASK-DIAG] Speicher-Guard des Matchers ausgeloest: capped(edge)={sum[CustomPhaseUtils.S_E_CAPPED]} capped(sub)={sum[CustomPhaseUtils.S_S_CAPPED]} Node(s) — Scratch-Bedarf ueber MaskAssignment.MAX_SCRATCH_BYTES (16 MiB = Matrix ~1445 x 1445), Node UEBERSPRUNGEN (Maskenbuffer unveraendert, keine Zuordnung/kein Parken). DAS DARF NICHT VORKOMMEN: reale Extrem-Nodes brauchen ~0,6 MiB — defekte Daten (Buffer-Wachstumsbug, korruptes Save) oder ein noch nie gesehener Monster-Knoten");
        }
    }

    // V443.47 (N3, Analyse — kein Code geaendert): RequireForUpdate (OnCreate) haelt die URSPRUENGLICHE Query
    // (All=TrafficLights, Any=Updated); die hier zugewiesene Kompat-Query (All+=CustomTrafficLights) ersetzt nur
    // das Feld, nicht die Required-Liste. Folge im Kompat-Modus: OnUpdate laeuft, sobald IRGENDEINE
    // TrafficLights+Updated-Node existiert, und schedult den Job auf der CTL-gefilterten Query — ist die leer,
    // ist das ein Schedule ueber 0 Chunks (No-op). Kein Bug, weil (a) die Required-Query eine OBERMENGE der
    // Kompat-Query ist: hat die Kompat-Query Entities, hat die Required-Query sie auch => OnUpdate wird nie
    // faelschlich blockiert, kein Funktionsverlust; (b) der leere Schedule nur in Frames mit Updated-Nodes
    // anfaellt (seltene Struktur-Aenderungen, kein Dauerkostenpunkt); (c) GetEntityQuery per Desc GECACHT ist
    // (Decomp Unity.Entities SystemState.cs:507-523: CompareQuery-Treffer liefert die bestehende Instanz) =>
    // kein Query-Leak beim Umschalten, und enable=false liefert exakt die OnCreate-Instanz zurueck.
    // Gleiches Muster in PatchedTrafficLightSystem.SetCompatibilityMode. Bewusst NICHT umgebaut (heisser Herd).
    public void SetCompatibilityMode(bool enable)
    {
        if (enable)
        {
            m_TrafficLightsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[2]
                {
                    ComponentType.ReadOnly<TrafficLights>(),
                    ComponentType.ReadWrite<CustomTrafficLights>()
                },
                Any = new ComponentType[1] { ComponentType.ReadOnly<Updated>() }
            });
        }
        else
        {
            m_TrafficLightsQuery = GetEntityQuery(new EntityQueryDesc
            {
                All = new ComponentType[1] { ComponentType.ReadOnly<TrafficLights>() },
                Any = new ComponentType[1] { ComponentType.ReadOnly<Updated>() }
            });
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void __AssignQueries(ref SystemState state)
    {
        new EntityQueryBuilder(Allocator.Temp).Dispose();
    }

    /// <summary>
    /// V420.90: Adds 'Updated' component to all traffic light entities to trigger re-initialization.
    /// V426.108 (INIT-RECOVERY-1): Now tags ALL TrafficLights nodes, not just those with EdgeGroupMask.
    /// Nodes that switched from CustomPhase to Vanilla and were saved retain orphaned ExtraLaneSignal
    /// on sub-lanes with stale m_SourceSubLane. Without Updated, ResetExtraLaneSignal never fires
    /// and tram priority stays permanently disabled. The Init job handles both CustomPhase and Vanilla
    /// nodes correctly (Execute: the hasCustomPhases gate routes to the right branch).
    /// V445.4 (Audit M-4, "gezielter taggen" GEPRUEFT und BEWUSST NICHT umgebaut): Eine Query auf
    /// "CustomTrafficLights ODER Nodes mit ExtraLaneSignal-SubLanes" wuerde den Load-Hitch senken, aber
    /// eine zweite, unbenannte Aufgabe dieses Tags brechen: fuer Nodes OHNE CustomTrafficLights leitet
    /// Execute das Pattern bei JEDEM Re-Init neu aus den Settings ab (ModDefault-Zweig: DefaultSplitPhasing /
    /// AlwaysGreenKerbsideTurn / ExclusivePedestrian, s. Kopfkommentar N7). LaneSignal.m_GroupMask und
    /// m_SignalGroupCount sind Vanilla-serialisiert — ohne Tag liefe jede unberuehrte Node nach dem Load mit
    /// den Masken der Settings zum SAVE-Zeitpunkt weiter, nicht mit den aktuellen (Settings-Aenderung
    /// zwischen zwei Sessions wuerde erst beim naechsten Strassenbau greifen). Da ein Settings-Fingerprint
    /// nicht persistiert wird, ist "alle taggen" die einzige robuste Variante. Kosten: einmal je Load
    /// (Vanilla LaneSystem + SecondaryObjectSystem + dieses System je Ampel-Node) — kein Dauerkostenpunkt.
    /// </summary>
    private void RecoverEntityReferencesAfterLoad()
    {
        var query = GetEntityQuery(
            ComponentType.ReadOnly<TrafficLights>()
        );

        // V426.90 (C4-1): Gebatchter AddComponent (EINE Structural Change statt N Per-Entity-Adds)
        int totalCount = query.CalculateEntityCount();
        EntityManager.AddComponent<Updated>(query);
        Mod.LogInfo($"[V421.17/V426.108] Entity recovery: Added 'Updated' to {totalCount} traffic lights (all nodes, INIT-RECOVERY-1)");
    }

    protected override void OnCreateForCompiler()
    {
        base.OnCreateForCompiler();
        __AssignQueries(ref base.CheckedStateRef);
        __TypeHandle.__AssignHandles(ref base.CheckedStateRef);
        m_ExtraTypeHandle.AssignHandles(ref base.CheckedStateRef);
    }

    [Preserve]
    public PatchedTrafficLightInitializationSystem()
    {
    }
}