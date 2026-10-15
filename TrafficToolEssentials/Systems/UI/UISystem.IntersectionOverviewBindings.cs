using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using C2VM.TrafficToolEssentials.Components;
using Colossal.Entities;
using Colossal.UI.Binding;
using Game.UI;
using Unity.Collections;
using Game.Net;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.UI
{
    /// <summary>
    /// V426.29: Intersection Overview UI Bindings
    /// Provides GetIntersectionOverview binding with:
    /// - Counter-based pacing in OnUpdate (300 Sim-Frames ~ alle 5 s bei 1x; V443.39-Korrektur des alten
    ///   "~2x/sec"-Wortlauts) plus Force-Refresh (Tab-Oeffnen/Label-Aenderung) im naechsten OnUpdate
    /// - V443.39 (B-2): Aufbau ueber m_TypeHandle-Lookups nach CompleteDependency(), nur im OnUpdate-Kontext
    /// - Hash-based change detection (no unnecessary JSON rebuilds)
    /// - Per-entity history cache (no array allocations per refresh)
    /// - Self-healing entity iteration (one corrupt entity cannot crash the list)
    /// Architectural reference: UISystem.TransitOperationsBindings.cs
    /// </summary>
    public partial class UISystem
    {
        // V426.08: Intersection Overview Bindings
        private EntityQuery m_IntersectionOverviewQuery;
        private StringBuilder m_IntersectionOverviewJsonBuilder = new StringBuilder(16384);
        private string m_CachedIntersectionOverviewJson = "[]";
        private int m_LastIntersectionOverviewHash = int.MinValue; // NICHT 0 — HashCode.Combine kann 0 zurückgeben → Stale
        private GetterValueBinding<string> m_IntersectionOverviewBinding;

        // V426.08: Per-Entity History Cache (verhindert Array-Allocations pro Refresh)
        private Dictionary<Entity, float[]> m_OverviewHistoryCache = new Dictionary<Entity, float[]>();
        private Dictionary<Entity, byte> m_OverviewHistoryWriteIndex = new Dictionary<Entity, byte>();
        private Dictionary<Entity, byte> m_OverviewHistoryCount = new Dictionary<Entity, byte>();
        private int m_LastOverviewEntityCount = 0;

        // V426.92 (B7-1): Visibility-Gate — das IO-Binding scannt sonst ALLE Kreuzungen + Waiting-
        // Vehicles auf allen Incoming-Lanes, auch wenn der IO-Tab gar nicht offen ist. Flag wird vom
        // Frontend per Trigger gesetzt (IntersectionOverview Mount=true / Unmount=false).
        private bool m_IntersectionOverviewVisible = false;

        // V443.39 (B-2 Perf): Der Aufbau liest Sim-geschriebene Komponenten (PTH/CTL/CPD/LaneObject) jetzt
        // ueber m_TypeHandle-Lookups statt EntityManager. Lookups completen — anders als EntityManager.
        // GetComponentData — KEINE Job-Dependency; sicher ist das nur nach CompleteDependency() und nur
        // im OnUpdate-Kontext (ausserhalb ist base.Dependency der Stand vom letzten OnUpdate und kennt
        // die seither gescheduleten Sim-Jobs nicht). Deshalb: der Getter BAUT nur, wenn OnUpdate ihn
        // ueber RefreshIntersectionOverviewBinding aufruft (m_IntersectionOverviewBuildAllowed); jeder
        // andere Aufruf (Trigger-Callback, Label-Aenderung, Subscribe) liefert den Cache und stellt einen
        // Force-Refresh, den OnUpdate im naechsten Frame ausfuehrt — auch bei PAUSE (V426.92-Vertrag).
        private bool m_IntersectionOverviewForceRefresh = false;
        private bool m_IntersectionOverviewBuildAllowed = false;

        public void SetIntersectionOverviewVisible(bool visible)
        {
            m_IntersectionOverviewVisible = visible;
            // V426.92 (B7-1): Beim Öffnen einmal aufbauen & pushen. Wichtig gegen die dokumentierte
            // async-Trigger-Race (vgl. V399.22 in TransitOperationsBindings): das initiale
            // useValue-Subscribe kann VOR dem async gesetzten Flag laufen → Getter liefert dann (noch)
            // den Cache; dieser erzwungene Refresh korrigiert das, sobald das Flag steht.
            // V443.39 (B-2): nicht mehr sofort hier (Trigger-Kontext, s.o.), sondern als Force-Flag —
            // UISystem.OnUpdate fuehrt ihn im naechsten Frame aus, unabhaengig vom 300-Sim-Frame-Counter
            // (funktioniert also weiterhin bei pausierter Simulation).
            if (visible)
                m_IntersectionOverviewForceRefresh = true;
        }

        /// <summary>
        /// V443.39 (B-2): Einziger Pfad, auf dem der Getter tatsaechlich aufbaut — NUR aus UISystem.OnUpdate
        /// aufrufen (Dependency-Kontext, s. Feldkommentar). try/finally: das Build-Fenster schliesst auch
        /// bei einer Exception im Getter wieder.
        /// </summary>
        private void RefreshIntersectionOverviewBinding()
        {
            m_IntersectionOverviewBuildAllowed = true;
            try
            {
                m_IntersectionOverviewBinding?.Update();
            }
            finally
            {
                m_IntersectionOverviewBuildAllowed = false;
            }
        }

        /// <summary>
        /// V443.39 (B-2): Von UISystem.OnUpdate VOR dem Sim-Frame-Gate aufgerufen — erzwungener Refresh
        /// (Tab geoeffnet, Label geaendert, Getter ausserhalb OnUpdate angefragt). Verbraucht das Flag.
        /// </summary>
        private void RunPendingIntersectionOverviewRefresh()
        {
            if (!m_IntersectionOverviewForceRefresh) return;
            m_IntersectionOverviewForceRefresh = false;
            RefreshIntersectionOverviewBinding();
        }

        /// <summary>
        /// Init — called from UISystem.OnCreate after AddDepotZoneBindings
        /// </summary>
        private void AddIntersectionOverviewBindings()
        {
            m_IntersectionOverviewQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<CustomTrafficLights>(),
                ComponentType.ReadOnly<PersistentTrafficHistory>()
            );

            m_IntersectionOverviewBinding = new GetterValueBinding<string>(
                "C2VM.TLE", "GetIntersectionOverview", GetIntersectionOverviewJson);
            AddBinding(m_IntersectionOverviewBinding);

            // V426.92 (B7-1): Visibility-Trigger vom Frontend (IO-Tab Mount/Unmount).
            AddBinding(new TriggerBinding<bool>(
                "C2VM.TLE",
                "tle.setIntersectionOverviewVisible",
                (visible) => SetIntersectionOverviewVisible(visible)
            ));
        }

        private string GetIntersectionOverviewJson()
        {
            // V426.92 (B7-1): Visibility-Gate — bei geschlossenem IO-Tab gar nicht erst die Entities
            // materialisieren / Waiting-Vehicles scannen / JSON bauen. Den letzten Cache zurückgeben
            // (m_LastIntersectionOverviewHash bleibt unverändert → beim Wieder-Öffnen erzwingt der
            // TickCount/10000-Term im Hash ohnehin einen frischen Rebuild). SetIntersectionOverviewVisible
            // stellt beim Öffnen zusätzlich einen Force-Refresh (V443.39: im naechsten OnUpdate, nicht mehr
            // synchron im Trigger).
            if (!m_IntersectionOverviewVisible)
                return m_CachedIntersectionOverviewJson;

            // V443.39 (B-2): Aufbau nur im OnUpdate-Fenster (s. Feldkommentar) — sonst Cache + Force-Flag.
            if (!m_IntersectionOverviewBuildAllowed)
            {
                m_IntersectionOverviewForceRefresh = true;
                return m_CachedIntersectionOverviewJson;
            }

            // V443.39 (B-2): Writer-Jobs ALLER im UI-TypeHandle registrierten Typen abschliessen, dann
            // Lookups refreshen. Das ist eine Obermenge der tatsaechlich gelesenen Typen (IO liest 11
            // von 24 registrierten), aber das Vanilla-Muster (Decomp Game.UI.InGame/TransformerSection.cs:93)
            // arbeitet identisch — CompleteDependency completet base.Dependency (= Vereinigung aller Writer).
            CompleteDependency();
            m_TypeHandle.Update(this);

            // V426.29: Sim-Frame-Pacing via Counter in OnUpdate (wie Dashboard)
            // Hash-Check verhindert redundante JSON-Rebuilds (TickCount/10000 erzwingt ~10s-Refresh)

            using var entities = m_IntersectionOverviewQuery.ToEntityArray(Allocator.Temp);

            if (entities.Length == 0)
            {
                m_CachedIntersectionOverviewJson = "[]";
                return m_CachedIntersectionOverviewJson;
            }

            // STALE CACHE CLEANUP: Bei Entity-Count-Änderung Caches leeren
            // Verhindert unbegrenztes Wachstum bei Intersection-Bau/Abriss
            if (entities.Length != m_LastOverviewEntityCount)
            {
                m_OverviewHistoryCache.Clear();
                m_OverviewHistoryWriteIndex.Clear();
                m_OverviewHistoryCount.Clear();
                m_LastOverviewEntityCount = entities.Length;
            }

            // CHEAP HASH: Nur 1 Entity lesen statt alle 300 — verhindert ToString()-Allocation
            // writeIndex ändert sich für ALLE Entities gleichzeitig (30-min Sample)
            // currentVPH als int-Quantisierung erkennt signifikante Durchsatz-Änderungen
            int hash = entities.Length;
            if (m_TypeHandle.m_PersistentTrafficHistory.TryGetComponent(entities[0], out var probe)) // V443.39 (B-2): Lookup
                // V426.61 Fix: TickCount/10000 erzwingt Rebuild alle ~10s (Live-Dashboard muss aktualisieren!)
                hash = HashCode.Combine(hash, probe.m_WriteIndex, probe.m_Count, (int)probe.m_CurrentVPH, Environment.TickCount / 10000);
            else
                hash = HashCode.Combine(hash, Environment.TickCount / 1000); // Probe fehlgeschlagen → erzwinge Rebuild

            if (hash == m_LastIntersectionOverviewHash)
                return m_CachedIntersectionOverviewJson;

            m_LastIntersectionOverviewHash = hash;

            // JSON aufbauen (StringBuilder wiederverwendet)
            m_IntersectionOverviewJsonBuilder.Clear();
            m_IntersectionOverviewJsonBuilder.Append('[');

            bool first = true;
            for (int i = 0; i < entities.Length; i++)
            {
                Entity entity = entities[i];

                if (!EntityManager.Exists(entity))
                    continue;

                // V443.39 (B-2): ab hier m_TypeHandle-Lookups statt EntityManager (Dependency ist oben
                // abgeschlossen, Lookups sind frisch). Exists bleibt EntityManager (kein Typ-Zugriff).
                if (!m_TypeHandle.m_PersistentTrafficHistory.TryGetComponent(entity, out var hist))
                    continue;

                // V443.8 (CTL-Audit [2], Zessons-Testrunde): NUR Kreuzungen mit aktiver
                // eigener Phasensteuerung anzeigen. Ohne diesen Filter erschienen auch
                // Vanilla-Pattern-Nodes (versehentlich angeklickt oder per Pattern-Wechsel
                // zurueckgesetzt) mit veralteten, nie aktualisierten VPH-Daten in der
                // Uebersicht — PersistentTrafficHistory wird NIE entfernt und UpdateFlowHistory
                // laeuft NUR im CustomPhase-Zweig von PatchedTrafficLightSystem.Execute. GW und DynPhase sind immer
                // CustomPhase, Predefined Patterns (SplitPhasing etc.) bekommen keine PTH.
                if (!m_TypeHandle.m_CustomTrafficLights.TryGetComponent(entity, out var filterCtl) // V443.39 (B-2): Lookup
                    || filterCtl.GetPatternOnly() != CustomTrafficLights.Patterns.CustomPhase)
                    continue;

                // SELF-HEALING: try-catch verhindert dass 1 korrupte Entity die gesamte Liste crasht
                int jsonStartPos = m_IntersectionOverviewJsonBuilder.Length;
                try
                {
                    // NaN/Infinity Guard (sollte durch VPH-Clamping im Simulation-Code nicht vorkommen,
                    // aber defensiv für korrupte Saves oder unvorhergesehene ECS-Zustände)
                    float currentVPH = (!float.IsNaN(hist.m_CurrentVPH) && !float.IsInfinity(hist.m_CurrentVPH)) ? hist.m_CurrentVPH : 0f;

                    int phaseCount = 0;
                    if (m_TypeHandle.m_CustomPhaseData.TryGetBuffer(entity, out var phaseBuffer)) // V443.39 (B-2): BufferLookup
                        phaseCount = phaseBuffer.Length;

                    int armCount = 0;
                    int waitingVehicles = 0;
                    if (m_TypeHandle.m_ConnectedEdge.TryGetBuffer(entity, out var edgeBuffer)) // V443.39 (B-2): BufferLookup
                    {
                        armCount = edgeBuffer.Length;
                        // V426.48: Count vehicles on incoming edge lanes (like UIBindings.incomingVehicles)
                        foreach (var ce in edgeBuffer)
                        {
                            bool edgeEndsHere = false;
                            if (m_TypeHandle.m_Edge.TryGetComponent(ce.m_Edge, out var edge))
                                edgeEndsHere = edge.m_End.Equals(entity);
                            if (m_TypeHandle.m_SubLane.TryGetBuffer(ce.m_Edge, out var subLanes))
                            {
                                foreach (var sl in subLanes)
                                {
                                    // V443.39 (B-2): Has<CarLane> + TryGet<CarLane> zu EINEM TryGet verschmolzen
                                    // (Has == TryGet-Erfolg; der Richtungsfilter lief vorher nur im TryGet-Zweig,
                                    // der bei vorhandener CarLane immer erreicht wurde => identische Semantik).
                                    if (!m_TypeHandle.m_CarLane.TryGetComponent(sl.m_SubLane, out var carLane)) continue;
                                    if (m_TypeHandle.m_MasterLane.HasComponent(sl.m_SubLane)) continue;
                                    bool forward = (carLane.m_Flags & CarLaneFlags.Invert) == 0;
                                    if (!(edgeEndsHere ? forward : !forward)) continue;
                                    if (m_TypeHandle.m_LaneObject.TryGetBuffer(sl.m_SubLane, out var laneObjs))
                                    {
                                        foreach (var lo in laneObjs)
                                        {
                                            if (m_TypeHandle.m_Controller.HasComponent(lo.m_LaneObject)) continue;
                                            waitingVehicles++;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    // V426.33: Green Wave Status
                    // V443.8: filterCtl already read above (CustomPhase guard) — reuse it
                    // instead of a second TryGetComponent lookup.
                    bool isGreenWave = false;
                    string gwGroupName = "";
                    int gwOffsetSeconds = 0;
                    var ctl = filterCtl; // V443.8: reuse from the pattern filter above
                    // V451.1 (Polish B-7): Formel-Quelle IsGreenWaveMember() (= UseSyncedCycle && Id > 0, V446.0) statt
                    // "m_SyncGroupId > 0" allein. Der V451.0-Zwischenstand wollte die Id-Pruefung als "Mitgliedschaft"
                    // belassen — am Code widerlegt: (a) "Gruppe bleibt, Sync aus" ist per GreenWavePanel-Checkbox
                    // "Enable Sync" (handleToggleSynced -> CallUpdateSyncSettings) real erreichbar und laeuft im Sim als
                    // STANDALONE (SyncGroupSystem.ApplySyncToIntersections raeumt avoid/manual, zaehlt standaloneCount),
                    // ohne Gold-Korridor in Flow Rivers (RiverIterator.ProcessNode) und ohne GW-Festzeit
                    // (CustomStateMachine) — die Uebersicht zeigte ihn trotzdem mit gruenem Tint ($gwActive) und
                    // "Gruene Welle: <Gruppe>". (b) Genau in diesem Zustand darf die Selbstjustierung aktiviert werden
                    // (CallSetDynamicPhaseMode gated auf IsGreenWaveMember) — die Uebersicht haette GW-Zeile UND
                    // dp-Badge zugleich gezeigt, obwohl beide exklusiv sind (CTL m_DynamicPhaseMode-Doku). (c) Das
                    // dp-Badge unten zeigt ebenfalls nur den AKTIVEN Betriebszustand. V447.0 (O-1) hatte diese Stelle
                    // nicht bewusst belassen, sondern nicht gefunden (Umkehr-Grep auf m_UseSyncedCycle — hier stand nur
                    // m_SyncGroupId). Bild-Aenderung nur fuer pausierte Mitglieder: keine GW-Zeile, kein Tint.
                    isGreenWave = ctl.IsGreenWaveMember();
                    if (isGreenWave)
                    {
                        // JSON-Escape: User-definierte Gruppennamen können Sonderzeichen enthalten
                        // V443.22: EscapeJson (konsistent, spart Replace-Allokationskette)
                        gwGroupName = EscapeJson(ctl.m_SyncGroupName.ToString());
                        gwOffsetSeconds = ctl.m_CycleOffsetSeconds;
                    }

                    // Flow Status (VPH-basiert, vereinfacht für Übersicht)
                    float[] historyData = GetOrCacheOverviewHistory(entity, in hist);
                    float maxObservedVPH = 0;
                    for (int h = 0; h < historyData.Length; h++)
                    {
                        float val = historyData[h];
                        if ((!float.IsNaN(val) && !float.IsInfinity(val)) && val > maxObservedVPH)
                            maxObservedVPH = val;
                    }

                    string flowStatus = "low";
                    if (maxObservedVPH > 0 && currentVPH > 0)
                    {
                        float ratio = currentVPH / maxObservedVPH;
                        if (ratio > 0.7f) flowStatus = "high";
                        else if (ratio > 0.4f) flowStatus = "medium";
                    }

                    // V426.78: Trend = Live-EMA (currentVPH) vs Durchschnitt der letzten 3 History-Samples
                    // currentVPH = der letzte Balken im MiniBarChart (Frontend hängt ihn an historyData an)
                    // → Trend und Chart erzählen jetzt die gleiche Geschichte
                    float trendPercent = 0;
                    if (historyData.Length >= 3)
                    {
                        float recent = currentVPH; // Live-EMA statt letztem History-Sample
                        float baseAvg = (historyData[historyData.Length - 1]
                                       + historyData[historyData.Length - 2]
                                       + historyData[historyData.Length - 3]) / 3f;
                        if (baseAvg > 0)
                            trendPercent = ((recent - baseAvg) / baseAvg) * 100f;
                    }
                    if (float.IsNaN(trendPercent) || float.IsInfinity(trendPercent)) trendPercent = 0;
                    if (trendPercent > 999f) trendPercent = 999f; else if (trendPercent < -999f) trendPercent = -999f; // V426.69: Cap

                    if (!first) m_IntersectionOverviewJsonBuilder.Append(',');
                    // V426.39: first = false NACH "]}"-Completion verschoben (war hier → Rollback-Bug bei erster Entity)

                    // JSON-Objekt
                    m_IntersectionOverviewJsonBuilder.Append("{\"ei\":");
                    m_IntersectionOverviewJsonBuilder.Append(entity.Index);
                    // V426.51: Entity Version für Camera-Navigation
                    m_IntersectionOverviewJsonBuilder.Append(",\"ev\":");
                    m_IntersectionOverviewJsonBuilder.Append(entity.Version);

                    // V426.53: Intersection nickname
                    if (m_TypeHandle.m_IntersectionCustomLabel.TryGetComponent(entity, out var customLabel)) // V443.39 (B-2): Lookup
                    {
                        var labelStr = customLabel.GetLabel();
                        if (labelStr != null)
                        {
                            // V443.22: EscapeJson statt manueller Replace-Kette (N4 — konsistent
                            // mit TransitOperationsBindings; deckt auch \n/\t/Control-Chars ab)
                            m_IntersectionOverviewJsonBuilder.Append(",\"il\":\"");
                            m_IntersectionOverviewJsonBuilder.Append(EscapeJson(labelStr));
                            m_IntersectionOverviewJsonBuilder.Append("\"");
                        }
                    }

                    m_IntersectionOverviewJsonBuilder.Append(",\"vph\":");
                    // InvariantCulture: verhindert Komma als Dezimaltrennzeichen auf nicht-englischen Systemen
                    m_IntersectionOverviewJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", ((int)(currentVPH * 10)) / 10f);
                    m_IntersectionOverviewJsonBuilder.Append(",\"pc\":");
                    m_IntersectionOverviewJsonBuilder.Append(phaseCount);
                    m_IntersectionOverviewJsonBuilder.Append(",\"ac\":");
                    m_IntersectionOverviewJsonBuilder.Append(armCount);
                    m_IntersectionOverviewJsonBuilder.Append(",\"fs\":\"");
                    m_IntersectionOverviewJsonBuilder.Append(flowStatus);
                    m_IntersectionOverviewJsonBuilder.Append("\",\"tp\":");
                    m_IntersectionOverviewJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", ((int)(trendPercent * 10)) / 10f);

                    // V426.33: Green Wave data
                    m_IntersectionOverviewJsonBuilder.Append(",\"gw\":");
                    m_IntersectionOverviewJsonBuilder.Append(isGreenWave ? "true" : "false");
                    if (isGreenWave)
                    {
                        m_IntersectionOverviewJsonBuilder.Append(",\"gn\":\"");
                        m_IntersectionOverviewJsonBuilder.Append(gwGroupName);
                        m_IntersectionOverviewJsonBuilder.Append("\",\"go\":");
                        m_IntersectionOverviewJsonBuilder.Append(gwOffsetSeconds);
                    }

                    // V442.75: DynPhase-Modus (nur wenn aktiv — Platz im JSON sparen)
                    // V443.8: hasCtl and CustomPhase are guaranteed by the filter above —
                    // only the mode>0 check remains.
                    if (ctl.m_DynamicPhaseMode > 0)
                    {
                        m_IntersectionOverviewJsonBuilder.Append(",\"dp\":");
                        m_IntersectionOverviewJsonBuilder.Append(ctl.m_DynamicPhaseMode);
                    }

                    // V426.48: Wartende Fahrzeuge
                    m_IntersectionOverviewJsonBuilder.Append(",\"wv\":");
                    m_IntersectionOverviewJsonBuilder.Append(waitingVehicles);
                    // Volle Historie (48 Samples)
                    m_IntersectionOverviewJsonBuilder.Append(",\"hd\":[");
                    for (int h = 0; h < historyData.Length; h++)
                    {
                        if (h > 0) m_IntersectionOverviewJsonBuilder.Append(',');
                        int safeVal = (!float.IsNaN(historyData[h]) && !float.IsInfinity(historyData[h])) ? (int)historyData[h] : 0;
                        m_IntersectionOverviewJsonBuilder.Append(safeVal);
                    }
                    m_IntersectionOverviewJsonBuilder.Append("]}");
                    first = false; // V426.39: Erst nach erfolgreichem JSON-Abschluss
                }
                catch (Exception ex)
                {
                    // V426.39: StringBuilder auf Position VOR diesem Entity zurücksetzen
                    // Verhindert partielles JSON + korrektes first-Flag (unverändert)
                    m_IntersectionOverviewJsonBuilder.Length = jsonStartPos;
                    if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[IntersectionOverview] Skipping entity {entity.Index}: {ex.Message}"); // V426.115: Guards gegen String-Interpolation GC-Druck
                }
            }

            // DICT CLEANUP: Wenn Cache viel größer als Entity-Count → stale Entries entfernen
            if (m_OverviewHistoryCache.Count > entities.Length * 2)
            {
                m_OverviewHistoryCache.Clear();
                m_OverviewHistoryWriteIndex.Clear();
                m_OverviewHistoryCount.Clear();
            }

            m_IntersectionOverviewJsonBuilder.Append(']');
            m_CachedIntersectionOverviewJson = m_IntersectionOverviewJsonBuilder.ToString();
            return m_CachedIntersectionOverviewJson;
        }

        private float[] GetOrCacheOverviewHistory(Entity entity, in PersistentTrafficHistory history)
        {
            // V426.08: Check writeIndex UND count (gleicher Pattern wie UIBindings m_CachedHistory)
            if (m_OverviewHistoryWriteIndex.TryGetValue(entity, out byte cachedIdx) &&
                cachedIdx == history.m_WriteIndex &&
                m_OverviewHistoryCount.TryGetValue(entity, out byte cachedCount) &&
                cachedCount == history.m_Count &&
                m_OverviewHistoryCache.TryGetValue(entity, out float[] cached))
            {
                return cached;
            }

            float[] ordered = history.GetOrderedHistory();
            m_OverviewHistoryCache[entity] = ordered;
            m_OverviewHistoryWriteIndex[entity] = history.m_WriteIndex;
            m_OverviewHistoryCount[entity] = history.m_Count;
            return ordered;
        }

        public void ResetIntersectionOverviewCaches()
        {
            m_CachedIntersectionOverviewJson = "[]";
            m_LastIntersectionOverviewHash = int.MinValue;
            m_OverviewHistoryCache.Clear();
            m_OverviewHistoryWriteIndex.Clear();
            m_OverviewHistoryCount.Clear();
            m_LastOverviewEntityCount = 0;
            m_IntersectionOverviewForceRefresh = false; // V443.39 (B-2): kein Refresh mit Entities des alten Saves
            Mod.LogDebug("[UISystem.IntersectionOverview] V426.08: Caches reset for game load");
        }
    }
}
