using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Utils;
using Game.Net;
using Unity.Collections;
using Unity.Entities;
using Unity.Mathematics;
using static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem;

namespace C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation;

// V445.7: static class statt feldlosem struct — der Typ ist eine reine Helfer-Sammlung des Init-Jobs (nur statische
// Methoden, nie instanziiert); "struct" suggerierte Zustand, den es nicht gibt. Gleiche Aenderung PredefinedPatternsProcessor.
public static class CustomPhaseProcessor
{
    /// <summary>
    /// V450.0 (Heisenbug-Audit P-1): ein in Loop 1 fertig berechnetes Lane-Signal, dessen Signal-Berechnung und
    /// Schreiben auf Pass 2 warten — Begruendung am Hard-Cut-Block in ProcessLanes. m_Signal.m_Signal traegt bis
    /// Pass 2 noch das ALTE Signal der Lane (Input fuer UpdateLaneSignal); m_HasLaneSignal entscheidet Direktwrite
    /// vs. ECB-Add (V445.7-Muster). Burst-vertraeglich (nur blittable Felder).
    /// </summary>
    private struct PendingLaneSignal
    {
        public Entity m_SubLane;
        public LaneSignal m_Signal;
        public ExtraLaneSignal m_Extra;
        public bool m_HasLaneSignal;
    }

    public static void ProcessLanes(ref InitializeTrafficLightsJob job, int unfilteredChunkIndex, Entity nodeEntity, DynamicBuffer<ConnectedEdge> connectedEdges, DynamicBuffer<SubLane> subLanes, out int groupCount, ref TrafficLights trafficLights, ref CustomTrafficLights customTrafficLights, DynamicBuffer<EdgeGroupMask> edgeGroupMasks, DynamicBuffer<SubLaneGroupMask> subLaneGroupMasks, DynamicBuffer<CustomPhaseData> customPhaseDatas)
    {
        NativeHashMap<Entity, NodeUtils.LaneConnection> laneConnectionMap = NodeUtils.GetLaneConnectionMap(Allocator.Temp, subLanes, connectedEdges, job.m_ExtraTypeHandle.m_SubLane, job.m_ExtraTypeHandle.m_Lane, job.m_PedestrianLaneData); // V443.24: Ped-Lookup fuer Middle-Anker-Stufe (2-Arm-Crosswalks), Logik hier unveraendert
        groupCount = customPhaseDatas.Length;

        // V450.0 (P-1): Loop 1 berechnet je Lane Maske/Flags/ExtraLaneSignal wie bisher, sammelt das Ergebnis aber in
        // pendingSignals statt es sofort zu schreiben; Pass 2 (nach Loop 1) rechnet die SIGNALE mit dem dann finalen
        // Node-State und schreibt. Loop 2 (Master-Lanen) liest die Slave-Masken danach wie bisher. Allocator.Temp im
        // Burst-Job ist das Vanilla-/TTE-Muster (V443.1-Praezisierung in PatchedTrafficLightSystem.Execute).
        var pendingSignals = new NativeList<PendingLaneSignal>(subLanes.Length, Allocator.Temp);
        // "Laufende Phase" = Ongoing MIT gueltiger Phasennummer. Ongoing(0) (Vanillas Dauerrot-Zustand, der nach einem
        // Wechsel auf CustomPhase hier ankommen kann) hat keine gruene Lane und darf nie als Hard-Cut zaehlen.
        bool ongoing = trafficLights.m_State == TrafficLightState.Ongoing && trafficLights.m_CurrentSignalGroup > 0;
        int currentBit = ongoing ? 1 << (trafficLights.m_CurrentSignalGroup - 1) : 0;
        int hardCuts = 0;

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out LaneSignal laneSignal))
            {
                continue;
            }
            laneSignal.m_GroupMask = 0;
            job.m_LaneSignalData[subLane] = laneSignal;
        }

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            bool isPedestrian = job.m_PedestrianLaneData.TryGetComponent(subLane, out var pedestrianLane);
            // V445.7: LaneSignal-Existenz EINMAL ermitteln (vorher vier HasComponent-Lookups je Lane: Gate, Ghost-Remove,
            // Lesen, Zurueckschreiben). Der Wert gilt fuer die ganze Iteration: die ECB-Adds/-Removes unten werden erst in
            // ModificationBarrier4B gespielt, der Lookup aendert sich waehrend des Jobs nicht.
            bool hasLaneSignal = job.m_LaneSignalData.HasComponent(subLane);
            if (!hasLaneSignal && (pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) == 0)
            {
                continue;
            }
            // V422.13: Unsafe-Skip entfernt — Crosswalks über Tram-Gleise werden normal zugewiesen.
            // Fußgänger und Tram bekommen Grün in derselben Phase. Die native Simulation
            // regelt Tram-Vorrang (Priority 104-110) gegenüber Fußgängern automatisch.
            // Loop 2 (Track-Overlap-Einschränkung) behält den Skip bewusst bei,
            // damit Unsafe Crosswalks NICHT auf "nur ohne Tram" eingeschränkt werden.
            // V425: Entfernte Crosswalks (Crosswalk+Unsafe OHNE Track-Overlap) werden im Ped-Signal-Block unten vom Signal ausgenommen.
            if (job.m_MasterLaneData.HasComponent(subLane))
            {
                continue;
            }
            var laneConnection = NodeUtils.GetLaneConnectionFromNodeSubLane(subLane, laneConnectionMap, (pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0);
            var sourceEdge = laneConnection.m_SourceEdge == Entity.Null && isPedestrian ? laneConnection.m_DestEdge : laneConnection.m_SourceEdge;
            var edgePosition = NodeUtils.GetEdgePosition(ref job, nodeEntity, sourceEdge);
            // V443.37 (F2+M2): Ghost-Entscheidung EINMAL aus Vanillas Wahrheit (Upgraded.RemoveCrosswalk).
            // M2: Ein Ghost bekommt KEIN LaneSignal — Vanilla-treu (Decomp LaneSystem.CreateNodePedestrianLane:
            // Crosswalk ohne Composition-Crosswalk-Flag => Unsafe + hasSignals=false :8682, hasSignals &=
            // TrafficLights :8686, Add/Remove-Gate :8782-8791 — V445.4: Zeilen auf aktuellen Decomp-Stand;
            // die Car-/Track-Gates derselben Datei heissen flag/flag3 :3620-3630/:7498-7506).
            // Ohne Signal: CSM (CalculatePriority: continue bei fehlendem LaneSignal — V445.7: Zeilen-Ref ersetzt), PTLS (FillLaneSignals), Overlay/Count
            // (TryGetComponent<LaneSignal>), Predefined (nur Signal-Lanes) sind strukturell ghost-frei.
            // Alt-Komponenten (LaneSignal MaxValue + ExtraLaneSignal aus Saves <= V443.28) per ECB entfernen.
            bool isGhostCrosswalk = isPedestrian && (pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0
                && NodeUtils.IsGhostCrosswalk(pedestrianLane, subLane, nodeEntity, laneConnection, connectedEdges,
                    job.m_Overlaps, job.m_ExtraTypeHandle.m_TrackLane, job.m_ExtraTypeHandle.m_Edge,
                    job.m_ExtraTypeHandle.m_Composition, job.m_ExtraTypeHandle.m_PrefabCompositionData, job.m_ExtraTypeHandle.m_Upgraded);
            if (isGhostCrosswalk)
            {
                if (hasLaneSignal) job.m_CommandBuffer.RemoveComponent<LaneSignal>(unfilteredChunkIndex, subLane); // V445.7: gecachter Lookup
                if (job.m_ExtraTypeHandle.m_ExtraLaneSignal.HasComponent(subLane)) job.m_CommandBuffer.RemoveComponent<ExtraLaneSignal>(unfilteredChunkIndex, subLane);
                continue;
            }
            LaneSignal laneSignal = new LaneSignal();
            if (hasLaneSignal) // V445.7: gecachter Lookup
            {
                laneSignal = job.m_LaneSignalData[subLane];
            }
            // V445.4 (Audit F-03): Default-Maske nach Lane-Typ. Bisher ushort.MaxValue fuer ALLE Lanes — eine
            // Fahrzeug-/Gleis-Lane ohne EdgeGroupMask-Treffer (TryGet < 0 unten; nur moeglich bei sourceEdge ==
            // Null, d.h. Ketten-Glieder/Forks aus NodeUtils.GetLaneConnectionMap — CustomPhaseUtils.ValidateBuffer
            // garantiert fuer jede ConnectedEdge einen Eintrag; V459.2.4: TryGet liefert fuer sourceEdge == Entity.Null seitdem
            // per Konstruktion IMMER -1 [vorher: Positions-Vergleich gegen (0,0,0), LSD-8] und ignoriert geparkte Eintraege)
            // blieb damit DAUERGRUEN in jeder Phase (Ongoing:
            // (MaxValue & bit) != 0) und zaehlte in CalculatePriority/DynPhase in JEDE Phase hinein. "Unbekannt"
            // ist fuer Fahrzeuge jetzt ROT (0 = kein Bit in keiner Phase; dieselbe Semantik wie der PerLaneSignal-
            // Miss darunter, der eine leere Maske liefert). Fussgaenger behalten MaxValue: (a) Vanilla-Semantik
            // fuer entfernte Uebergaenge ("frei queren", s.u.), (b) Vanilla gibt Ped-Lanes ohne Overlap ebenfalls
            // alle Gruppen (ProcessPedestrianLaneGroups/SetupPedestrianLanes), (c) ein nicht zuordenbarer Gehweg
            // darf nie dauerrot werden. Konsumenten (Vollgrep m_GroupMask in Systems/UI, V445.4): Overlay prueft
            // "== 0" und einzelne Bits, GwDashboard einzelne Bits, CountUnassigned "== 0" — keiner erwartet
            // MaxValue fuer Fahrzeug-Lanes.
            // V445.6c [SELBSTKORREKTUR]: isBicycle-Check ENTFERNT — SecondaryLanes existieren in CS2 NUR als
            // Edge-SubLanes (Decomp LaneSystem.cs:2062/2087), NIE als Node-SubLanes. Dieser Loop iteriert
            // ueber Node-SubLanes (PTLIS bufferAccessor[i]) → m_SecondaryLane.HasComponent war NIE true.
            // Dedizierte Radwege sind CarLanes mit BicyclesOnly-Flag (Decomp LaneSystem.cs:7002-7003) und
            // laufen normal durch den Car-Pfad unten. V445.6b war harmlos aber ueberfluessig.
            // V445.7-PRAEZISIERUNG (Decomp nachgelesen): "NIE als Node-SubLanes" ist eine [ANNAHME], kein Beweis.
            // Belegt ist: LaneSystem entfernt SecondaryLane von Object-Lanen (:4823-4825 liegt in CreateObjectLane —
            // V445.9-Korrektur, hier stand "von JEDER selbst erzeugten Lane"), und :2062 ueberspringt Secondary-EDGE-
            // Lanen bei der Node-Lane-Ableitung (=> keine Node-CarLane aus einem Secondary-Prefab). NICHT belegt:
            // SecondaryLaneSystem iteriert ALLE Owner mit SubLane-Buffer — auch Nodes (Query All=SubLane, :1895-1909)
            // — und haengt seine Lanen an den iterierten Owner (:1340-1342); ob ein Node-Lane-Prefab je
            // SecondaryNetLane-Daten traegt, ist Asset-Wissen. Folgenlos fuer diesen Loop: so eine Lane traegt kein
            // LaneSignal (LaneSystem setzt es nur auf eigene Lanen) und faellt am Gate oben (hasLaneSignal/Crosswalk) durch.
            // V445.9 [SICHER am Decomp, Teil 5.1]: SecondaryLaneSystem vergibt NIE ein LaneSignal (Vollgrep "LaneSignal" in
            // SecondaryLaneSystem.cs = 0 Treffer) und nutzt fuer Node-Owner denselben Erzeugungspfad wie fuer Edges (isNode
            // :336 wird nur durchgereicht) => Node-Secondary-Lanen sind MOEGLICH, aber signalfrei. Offen bleibt allein, ob
            // eine Secondary-Lane das Crosswalk-Flag traegt (Asset-Wissen, [ANNAHME] nein) — das misst der dritte Zaehler
            // der SECONDARY-DIAG (withCrosswalk, PTLIS). Der CSM-Zweig m_SecondaryLane in CalculatePriority ist damit nur
            // ueber eine Secondary-Lane MIT Signal erreichbar = nie (V443.15 I-1 bestaetigt).
            laneSignal.m_GroupMask = isPedestrian ? ushort.MaxValue : (ushort)0;
            laneSignal.m_Default = 0;
            ExtraLaneSignal extraLaneSignal = new ExtraLaneSignal();
            extraLaneSignal.m_SourceSubLane = laneConnection.m_SourceSubLane;
            if (CustomPhaseUtils.TryGet(edgeGroupMasks, sourceEdge, edgePosition, out EdgeGroupMask groupMask) >= 0)
            {
                if ((groupMask.m_Options & EdgeGroupMask.Options.PerLaneSignal) != 0)
                {
                    Entity searchKey = isPedestrian ? subLane : laneConnection.m_SourceSubLane;
                    float3 subLanePosition = NodeUtils.GetSubLanePosition(searchKey, job.m_CurveData);
                    CustomPhaseUtils.TryGet(subLaneGroupMasks, searchKey, subLanePosition, out SubLaneGroupMask subLaneGroupMask);
                    groupMask.m_Car = subLaneGroupMask.m_Car;
                    groupMask.m_PublicCar = subLaneGroupMask.m_Car;
                    groupMask.m_Track = subLaneGroupMask.m_Track;
                    groupMask.m_PedestrianStopLine = subLaneGroupMask.m_Pedestrian;
                    groupMask.m_PedestrianNonStopLine = subLaneGroupMask.m_Pedestrian;
                }
                if (job.m_CarLaneData.TryGetComponent(subLane, out var nodeCarLane))
                {
                    job.m_CarLaneData.TryGetComponent(laneConnection.m_SourceSubLane, out var edgeCarLane);
                    var turn = (edgeCarLane.m_Flags & CarLaneFlags.PublicOnly) != 0 ? groupMask.m_PublicCar : groupMask.m_Car;
                    if ((nodeCarLane.m_Flags & (CarLaneFlags.TurnLeft | CarLaneFlags.GentleTurnLeft)) != 0)
                    {
                        laneSignal.m_GroupMask = turn.m_Left.m_GoGroupMask;
                        extraLaneSignal.m_YieldGroupMask = turn.m_Left.m_YieldGroupMask;
                        extraLaneSignal.m_IgnorePriorityGroupMask = turn.m_Left.m_YieldGroupMask;
                    }
                    else if ((nodeCarLane.m_Flags & (CarLaneFlags.TurnRight | CarLaneFlags.GentleTurnRight)) != 0)
                    {
                        laneSignal.m_GroupMask = turn.m_Right.m_GoGroupMask;
                        extraLaneSignal.m_YieldGroupMask = turn.m_Right.m_YieldGroupMask;
                        extraLaneSignal.m_IgnorePriorityGroupMask = turn.m_Right.m_YieldGroupMask;
                    }
                    else
                    {
                        laneSignal.m_GroupMask = turn.m_Straight.m_GoGroupMask;
                        extraLaneSignal.m_YieldGroupMask = turn.m_Straight.m_YieldGroupMask;
                        extraLaneSignal.m_IgnorePriorityGroupMask = turn.m_Straight.m_YieldGroupMask;
                    }
                    if ((nodeCarLane.m_Flags & (CarLaneFlags.UTurnLeft | CarLaneFlags.UTurnRight)) != 0)
                    {
                        laneSignal.m_GroupMask = turn.m_UTurn.m_GoGroupMask;
                        extraLaneSignal.m_YieldGroupMask = turn.m_UTurn.m_YieldGroupMask;
                        extraLaneSignal.m_IgnorePriorityGroupMask = turn.m_UTurn.m_YieldGroupMask;
                    }
                    laneSignal.m_Flags |= LaneSignalFlags.CanExtend;
                }
                if (job.m_ExtraTypeHandle.m_TrackLane.TryGetComponent(subLane, out var trackLane))
                {
                    if ((trackLane.m_Flags & TrackLaneFlags.TurnLeft) != 0)
                    {
                        laneSignal.m_GroupMask = groupMask.m_Track.m_Left.m_GoGroupMask;
                    }
                    else if ((trackLane.m_Flags & TrackLaneFlags.TurnRight) != 0)
                    {
                        laneSignal.m_GroupMask = groupMask.m_Track.m_Right.m_GoGroupMask;
                    }
                    else
                    {
                        laneSignal.m_GroupMask = groupMask.m_Track.m_Straight.m_GoGroupMask;
                    }
                }
                // V425: Entfernte Crosswalks von Ped-Signal-Zuweisung ausnehmen
                // CS2 markiert entfernte Crosswalks als Crosswalk+Unsafe (Lane bleibt bestehen).
                // Tram-Crosswalks sind ebenfalls Crosswalk+Unsafe, haben aber Track-Overlap.
                // Unterscheidung über Overlap: Track-Overlap → Tram → Signal zuweisen.
                //                              Kein Track-Overlap → entfernt → m_GroupMask bleibt ushort.MaxValue (Initialwert oben).
                // V443.28: Die Unterscheidung laeuft ueber die gemeinsame Formel-Quelle
                // NodeUtils.IsConfigurableCrosswalk (bit-identisch zur frueheren Inline-Overlap-Schleife:
                // !Unsafe || (Overlap-Buffer enthaelt eine TrackLane)) — dieselbe Quelle wie Panel-Icon
                // (NodeUtils.GetEdgeInfoList) und Prioritaet (CustomStateMachine GC-1), damit die drei
                // Burst-Gates nie wieder auseinanderlaufen koennen (E3-Klasse).
                if ((pedestrianLane.m_Flags & PedestrianLaneFlags.Crosswalk) != 0)
                {
                    // Crosswalk+Unsafe: Tram-Crosswalk (Track-Overlap) → Signal zuweisen (V422.13);
                    // entfernter Crosswalk (kein Track-Overlap) → kein Signal, Maske bleibt MaxValue.
                    bool assignPedSignal = NodeUtils.IsConfigurableCrosswalk(pedestrianLane, subLane, job.m_Overlaps, job.m_ExtraTypeHandle.m_TrackLane);

                    if (assignPedSignal)
                    {
                        if (NodeUtils.IsCrossingStopLine(ref job, subLane, sourceEdge))
                        {
                            laneSignal.m_GroupMask = groupMask.m_PedestrianStopLine.m_GoGroupMask;
                        }
                        else
                        {
                            laneSignal.m_GroupMask = groupMask.m_PedestrianNonStopLine.m_GoGroupMask;
                        }
                    }
                    // Entfernter Crosswalk: m_GroupMask bleibt ushort.MaxValue → Fußgänger queren frei
                    // (Ped-Default oben, V445.4). Hinweis V445.4: seit V443.37 ist dieser else-Fall strukturell
                    // unerreichbar — Crosswalk+Unsafe OHNE Track-Overlap ist immer Ghost (IsGhostCrosswalk-
                    // Fallback) und wurde oben per continue uebersprungen; MIT Track-Overlap liefert
                    // IsConfigurableCrosswalk true. Bleibt als Defense-in-Depth (Fremd-Mod-Pfade), nicht geaendert.
                }
            }

            // V450.0 (P-1): Hard-Cut-Zaehlung — eine Lane, die in der LIVE laufenden Phase Gruen bzw. Gelb-Gruen hat
            // (altes Signal Go/Yield; laneSignal.m_Signal ist hier noch der Lookup-Wert) und deren NEUE Maske das Bit
            // der laufenden Phase nicht mehr traegt, wuerde unter Ongoing-Regeln sofort Stop. Signal-Berechnung und
            // Writes folgen in Pass 2 mit dem finalen Node-State (Entscheidung direkt nach dieser Schleife).
            if (ongoing && (laneSignal.m_Signal == LaneSignalType.Go || laneSignal.m_Signal == LaneSignalType.Yield)
                && (laneSignal.m_GroupMask & currentBit) == 0)
            {
                hardCuts++;
            }
            pendingSignals.Add(new PendingLaneSignal
            {
                m_SubLane = subLane,
                m_Signal = laneSignal,
                m_Extra = extraLaneSignal,
                m_HasLaneSignal = hasLaneSignal
            });
        }

        // =====================================================================================================
        // V450.0 (Heisenbug-Audit P-1, Zessons-Beobachtung "nach Phasen-Edits an GW-Kreuzungen fahren Fahrzeuge
        // ueber Rot, obwohl die Signale korrekt gesetzt sind"): RAEUMZEIT STATT HARD-CUT beim Re-Init einer live
        // laufenden Phase. Bisher rechnete dieser Pfad die Signale aus dem unveraenderten Node-State (Ongoing): jede
        // Lane, die der Edit aus der laufenden Phase nimmt (Masken-Edit; Phase-Remove mit Bit-Shift, bei dem die
        // Phasennummer stehen bleibt und auf eine ANDERE Phase zeigt), sprang Go -> Stop ohne Ending/Changing/
        // Beginning. Vanillas Fahrzeug-AI haelt an einem Stop-Signal NUR, wenn die Bremsdistanz noch reicht (Decomp
        // CarLaneSpeedIterator.cs:411-422: brakingDistance <= distance + 1 => Stop, sonst yieldOverride = -1 =>
        // durchfahren); alles innerhalb der Bremsdistanz faehrt ueber das korrekt gesetzte Rot. Genau dafuer hat
        // Vanilla den Ending-State (SafeStop = Gelb, CarLaneSpeedIterator.cs:424-431 ohne die +1-Toleranz) — der
        // Re-Init hat ihn uebersprungen. Die SIGNAL-DIAG (PTLIS, Debug) zaehlte das als "Go/Yield->Stop" (Audit
        // F-01, bis V450.0 offen).
        // Jetzt: >= 1 Hard-Cut bei State Ongoing => Node in Ending mit Next = aktuelle Phase, Timer 0. Pass 2 rechnet
        // alle Signale mit DIESEM State (Formel-Quelle PatchedTrafficLightSystem.UpdateLaneSignal, Ending-Zweig):
        // rausfallende Go/Yield-Lanen => SafeStop (Gelb), bleibende => unveraendert, neu hinzukommende => Stop bis
        // Beginning (Yield) und Ongoing (Go). CustomStateMachine faehrt danach den regulaeren Uebergang Ending
        // (2+ECT Ticks) -> Changing -> Beginning -> Ongoing DERSELBEN Phase (= SyncGroupSystem.m_GwTransitionTicks;
        // der Phasen-Timer startet neu). Keine neue Formel — nur der Einstiegspunkt in die bestehende Zustandsmaschine.
        // Nicht betroffen: Re-Inits ohne Hard-Cut (Load-Sturm mit identischen Masken, Phase-Add, Erweiterung der
        // laufenden Phase), Nodes in Beginning/Ending/Changing (der Count-Guard-Reset V426.89/V443.56 laeuft VOR
        // ProcessLanes und hat Vorrang — V450.1: im CustomPhase-Zweig ist sein Neustart ebenfalls ein Ending (CSG=0,
        // Next=1, PTLIS ApplySignalGroupCountGuard clearanceOnReset), Pass 2 rechnet dann unter denselben Ending-
        // Regeln, s. Raeumzeit-Regel unten; bis V450.0 war er ein dokumentierter Hard-Cut, Report V450.0 Restluecke 1),
        // Vanilla-/SplitPhasing-Pattern (Vanilla-Init-Semantik, nicht angefasst).
        // GW: Fuer Topologie-Edits laeuft ohnehin ForceGroupResync (NotifyPhaseTopologyChanged, BARRIER); bei reinen
        // Masken-Edits (NotifyPhaseAssignmentChanged, bewusst ohne Resync — V442.98) sieht SyncGroupSystem die Node
        // fuer 4+ECT Ticks nicht Ongoing (IsOngoingInPhase) und gleicht den einmaligen Versatz am naechsten Pn aus
        // (Continuous Coordinated Sync) — akzeptiert gegenueber Rot-Fahrern.
        // Kennzahl (SIGNAL-DIAG): "Go/Yield->Stop" MUSS fuer Ongoing-Nodes 0 sein (V450.1: fuer JEDE CustomPhase-Node —
        // auch nach dem Count-Guard-Reset und fuer Yield-Lanen, s. Raeumzeit-Regel), "->SafeStop" traegt die Hard-Cuts.
        // =====================================================================================================
        if (hardCuts > 0)
        {
            trafficLights.m_State = TrafficLightState.Ending;
            trafficLights.m_NextSignalGroup = trafficLights.m_CurrentSignalGroup;
            trafficLights.m_Timer = 0;
        }
        bool ending = trafficLights.m_State == TrafficLightState.Ending;
        int nextBit = trafficLights.m_NextSignalGroup > 0 ? 1 << (trafficLights.m_NextSignalGroup - 1) : 0;
        // V450.1: Nach dem Count-Guard-Reset (PTLIS ApplySignalGroupCountGuard, clearanceOnReset) steht die Node in
        // Ending mit CSG=0 — die alte Phase ist nach dem Bit-Shift der Masken (Phase-Remove) nicht mehr adressierbar,
        // goSignalType ist dann fuer jede Lane Go (es gibt kein Yield-Bit fuer "Phase 0"). Die Raeumzeit-Regel unten
        // unterscheidet diesen Fall vom Ending mit bekannter Phase (F-B, Klick-Serie, Strassenbau im Ending).
        bool currentPhaseKnown = trafficLights.m_CurrentSignalGroup > 0;

        // Pass 2: Signale mit dem finalen Node-State rechnen und schreiben (vor Loop 2, der die Slave-Masken liest).
        for (int p = 0; p < pendingSignals.Length; p++)
        {
            PendingLaneSignal pending = pendingSignals[p];
            LaneSignal laneSignal = pending.m_Signal;
            ExtraLaneSignal extraLaneSignal = pending.m_Extra;
            LaneSignalType oldSignal = laneSignal.m_Signal;
            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal, ref extraLaneSignal, out LaneSignalType goSignalType);
            // V450.0: Klick-Serie innerhalb der Raeumzeit — eine Lane, die im laufenden Ending bereits SafeStop traegt
            // und nicht zur Next-Phase gehoert, behaelt SafeStop (der Ending-Zweig von UpdateLaneSignal kennt nur den
            // Go->SafeStop-Uebergang und setzte sie beim zweiten Re-Init sonst hart auf Stop). Kommt die Lane per
            // zweitem Edit in die Next-Phase zurueck, bleibt es bei Stop -> Beginning Yield -> Ongoing Go.
            // V450.1 (R-1/R-2-Runde, [SELBSTKORREKTUR] am V450.0-Stand — die Regel galt nur fuer oldSignal == SafeStop):
            // Der Ending-Zweig von UpdateLaneSignal fuehrt NUR "m_Signal == goSignalType" nach SafeStop, und goSignalType
            // kommt aus der NEUEN Yield-Maske der laufenden Phase. Zwei Luecken, beide am Frontend-Klickzyklus
            // Stop -> Go -> Yield -> Stop real (edge-panel.tsx clickHandler: Go-Bit = "nicht Stop", Yield-Bit nur bei Yield):
            //   (a) Yield-Lane aus der laufenden Phase genommen (dritter Klick): Yield-Bit weg => goSignalType = Go, altes
            //       Signal Yield != Go => "else" => Stop. Loop 1 zaehlte sie als Hard-Cut und schickte die Node in Ending,
            //       Pass 2 setzte sie trotzdem hart auf Stop — SIGNAL-DIAG "Go/Yield->Stop" blieb fuer Yield-Lanen > 0.
            //   (b) Lane bleibt in der Next-Phase, aber ihre Gruen-ART wechselt durch den Edit (Go <-> Yield) oder die
            //       Phase ist nach dem Count-Guard-Reset nicht adressierbar (CSG=0): altes Signal != goSignalType => Stop,
            //       obwohl die Lane in der Next-Phase gruen bleibt (Changing/Beginning vergleichen denselben goSignalType).
            // Regel jetzt — NUR fuer Stop-Ergebnisse des Ending-Zweigs, alles andere bleibt die Formel-Quelle:
            //   - nicht in der Next-Phase, vorher Go/Yield/SafeStop => SafeStop (Gelb: Gruen wird NIE ohne Gelb verlassen)
            //   - in der Next-Phase, vorher Go/Yield, Phase bekannt  => goSignalType (bleibt gruen; bitgleich zu dem, was
            //       Changing/Beginning gleich vergleichen => kein Stop-Tick; die neue Gruen-Art gilt sofort = User-Wahl)
            //   - in der Next-Phase, vorher Go/Yield, CSG=0          => SafeStop (ob die Lane in P1 Go oder Yield faehrt,
            //       entscheidet erst Ongoing; Go waere fuer eine Vorfahrt-achten-Lane 3+ECT Ticks zu viel, Yield bekaeme
            //       im Changing-Zweig (goSignalType Go) einen harten Stop-Tick — Gelb ist die einzige Variante ohne Konflikt
            //       und ohne Hard-Cut; Beginning liefert danach Yield, Ongoing das echte Signal. Eine Go-Lane in P1 kommt
            //       hier nicht an: Go == goSignalType(Go) bleibt im Ending-Zweig gruen)
            //   - vorher Stop/None => unveraendert (Stop -> Beginning Yield -> Ongoing Go wie bisher).
            if (ending && laneSignal.m_Signal == LaneSignalType.Stop)
            {
                bool wasGreen = oldSignal == LaneSignalType.Go || oldSignal == LaneSignalType.Yield;
                bool inNextPhase = (laneSignal.m_GroupMask & nextBit) != 0;
                if (!inNextPhase)
                {
                    if (wasGreen || oldSignal == LaneSignalType.SafeStop)
                    {
                        laneSignal.m_Signal = LaneSignalType.SafeStop;
                    }
                }
                else if (wasGreen)
                {
                    laneSignal.m_Signal = currentPhaseKnown ? goSignalType : LaneSignalType.SafeStop;
                }
            }
            if (pending.m_HasLaneSignal) // V445.7: gecachter Lookup
            {
                job.m_LaneSignalData[pending.m_SubLane] = laneSignal;
            }
            else
            {
                job.m_CommandBuffer.AddComponent(unfilteredChunkIndex, pending.m_SubLane, laneSignal);
            }
            // V445.7 (Audit F-09): Direktwrite wenn vorhanden, ECB nur zum Anlegen — Formel-Quelle
            // InitializeTrafficLightsJob.WriteExtraLaneSignal (vorher ECB Set/Add = zweite Zeitlinie neben ResetExtraLaneSignal).
            job.WriteExtraLaneSignal(unfilteredChunkIndex, pending.m_SubLane, in extraLaneSignal);
        }
        pendingSignals.Dispose();

        for (int i = 0; i < subLanes.Length; i++)
        {
            Entity subLane = subLanes[i].m_SubLane;
            if (!job.m_MasterLaneData.TryGetComponent(subLane, out MasterLane masterLane))
            {
                continue;
            }
            if (!job.m_LaneSignalData.TryGetComponent(subLane, out LaneSignal laneSignal))
            {
                continue;
            }

            laneSignal.m_GroupMask = 0;
            for (int j = masterLane.m_MinIndex; j <= masterLane.m_MaxIndex; j++)
            {
                Entity slaveSubLane = subLanes[j].m_SubLane;
                if (!job.m_LaneSignalData.TryGetComponent(slaveSubLane, out LaneSignal slaveLaneSignal))
                {
                    continue;
                }
                laneSignal.m_GroupMask |= slaveLaneSignal.m_GroupMask;
            }

            ExtraLaneSignal extraLaneSignal = new();
            Simulation.PatchedTrafficLightSystem.UpdateLaneSignal(trafficLights, ref laneSignal, ref extraLaneSignal);
            job.m_LaneSignalData[subLane] = laneSignal;
        }

        // V445.6c [SELBSTKORREKTUR]: V132/V133 Bicycle-SecondaryLane-Loop KOMPLETT ENTFERNT — TOTER CODE.
        // SecondaryLanes existieren in CS2 NUR als Edge-SubLanes (Decomp LaneSystem.cs:2062/2087 —
        // Node-Lane-Erzeugung ueberspringt SecondaryLane explizit). Dieser Loop iterierte ueber
        // subLanes = Node-SubLanes (PTLIS bufferAccessor[i]); m_SecondaryLane.HasComponent war NIE true.
        // Beweis: Opus-5.5-Decomp-Analyse (workspace/2026-10-12/Bicycle_Lane_Zuordnung_Konzept.md).
        // Dedizierte Radwege werden als CarLanes mit LaneFlags.BicyclesOnly erzeugt (Decomp
        // LaneSystem.cs:7002-7003) und laufen normal durch Loop 1 (Car-Pfad, Left/Right/Straight-Masken).
        // Entfernter Code: ~100 Zeilen (50m-Distanz-Heuristik, bicycleGoMask-Fallback, ECB-Writes).
        // Folge-Entfernungen: m_BicycleLaneOccupied in CalculatePriority (CSM) war NIE inkrementiert,
        // PrioritiseBicycle-Option war NIE wirksam — beides ist bestehender toter Code (V443.15 I-1:
        // "PrioritiseBicycle als TOTER CODE identifiziert [SICHER am Decomp]"), wird hier nicht angefasst.
        // V445.7-NACHTRAG: Der "[SICHER]"-Status dieser Entfernung ist auf [ANNAHME] zurueckgestuft — Begruendung im
        // Loop-1-Kommentar oben (SecondaryLaneSystem kann Node-Owner-Lanen erzeugen; Asset-Wissen fehlt). Rest-Risiko
        // nur fuer Alt-Saves, in denen Loop 3 je ein LaneSignal an eine Node-SecondaryLane haengte: so eine Lane
        // bekommt seit V445.6c in Loop 1 Maske 0 (dauerrot) statt der Fahrrad-Maske. Ohne Ingame-Beleg, dass solche
        // Lanen existieren, bleibt die Entfernung bestehen; der CalculatePriority-Zweig (CSM) und der Sim-Lookup
        // m_SecondaryLane bleiben deshalb BEWUSST stehen (billige Mauer, kein Umbau auf einer Annahme).

        // V426.15: Loop 4 DEAKTIVIERT — war "Set up pedestrian crossings at tracks"
        // ROOT CAUSE des Stuck-Forever Bugs: Dieser Loop überschrieb die korrekte
        // Signal-Zuweisung aus Loop 1 und entfernte Track-Phasen von Crosswalks.
        // Da Tram+Fußgänger dieselbe Phase teilen (Loop 1), wurde die einzige
        // grüne Phase entfernt → MASK=0 → Fußgänger konnten NIE queren.
        // CS2's natives Tram-Vorrang-System regelt Tram/Fußgänger-Konflikte.
        // ProcessLanes wird NUR für CustomPhase aufgerufen — Loop 1 reicht.

        // V200: Dispose laneConnectionMap - Allocator.Temp, no longer needed
        laneConnectionMap.Dispose();
    }
}
