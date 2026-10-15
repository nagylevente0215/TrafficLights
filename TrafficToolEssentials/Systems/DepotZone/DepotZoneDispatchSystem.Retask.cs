using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems.DepotZone;

/// <summary>
/// V459.4 (DZA-5): Re-Tasking-Absicherung — Teil 2 des DepotZoneDispatchSystem (Hauptteil: DepotZoneDispatchSystem.cs).
///
/// PROBLEM [SICHER am Decomp]: Vanilla hat ZWEI Dispatch-Strecken fuer Linien-Requests.
///  (1) Depot: TVDS schreibt den Eintrag in den ServiceDispatch-Buffer des DEPOTS, TDAI spawnt daraus ein Fahrzeug. Diese Strecke
///      filtern FilterServiceDispatches/ProtectZoneLines seit V401.37.
///  (2) Re-Tasking: SetupTransportVehiclesJob (TransportPathfindSetup.cs:104-188) nimmt als Pfadsuche-Ursprung auch jedes FAHRZEUG mit
///      Owner, das nicht EnRoute/RequiresMaintenance/Disabled/DummyTraffic/Evacuating/PrisonerTransport ist und keine Request hat
///      (Returning-Heimkehrer!), und gibt ihnen einen KOSTENBONUS (-time*10, Depots +time*10, :96/:178-183) — Vanilla bevorzugt
///      also das Umwidmen eines fahrenden Fahrzeugs gegenueber dem Spawn aus einem Depot. TVDS.DispatchVehicle mappt nur GEPARKTE
///      Urspruenge auf das Depot (:373-377); fuer ein fahrendes Fahrzeug landet der Eintrag im ServiceDispatch-Buffer des FAHRZEUGS
///      (DispatchVehiclesJob :552-555), und dessen AI setzt daraus CurrentRoute (SelectNextDispatch, TransportCarAISystem.cs:1038-1160;
///      Train/Watercraft/Aircraft analog). Diese Strecke sah TTE nie => ein Fahrzeug eines Zonen-Depots konnte auf eine Fremdlinie
///      "ausbrechen", ein Fahrzeug eines Fremd-Depots eine Zonen-Linie uebernehmen.
///
/// LOESUNG (Vanilla-konform) = PRAEVENTION durch das DepotZoneRetaskGuardSystem. Die Vanilla-Fahrzeug-AIs laufen alle 16 Frames
///  (Intervall 16) und vor TVDS (SystemOrder :317-327 < :557) — ein Filter im 4-Frame-Takt dieses Systems traefe den Eintrag je nach
///  Offset-Lage NIE (TVDS-Offset und AI-Offset sind engine-verteilt). Der Guard laeuft deshalb im SELBEN Frame DIREKT NACH TVDS
///  (UpdateAfter erbt dessen Offset, Muster ServiceTimeWindowSystem/UpdateSystem.cs:406-436): jeder TVDS-Write ist gefiltert, bevor
///  irgendeine AI ihn lesen kann. Er entfernt NUR Eintraege, die DepotZoneRules.IsLineAllowedForDepot fuer das Eigentuemer-Depot
///  verneint (gueltiges Umwidmen bleibt = Vanillas Optimierung bleibt), und uebergibt (Linie, Request) hierher
///  (ReportStrippedVehicleDispatch). DrainStrippedVehicleDispatches macht daraus einen Blocking-Eintrag — derselbe Pfad wie beim
///  Depot-Redirect (DZA-1): die Aktivierung ersetzt die Request durch eine eigene zu einem GUELTIGEN Depot. Ohne diese Uebernahme
///  wuerde Vanilla dasselbe Fahrzeug (Kostenbonus!) fuer dieselbe Linie immer wieder waehlen (Livelock, vgl. DZA-1).
///
/// V459.4.2: KEIN RUECKRUF — der Reconcile-Durchlauf (ReconcileZoneVehicles samt Helfern, Lebenszeichen-Feldern und Kennzahl "Recalled")
/// ist ersatzlos ENTFERNT. V459.4 enthielt ihn als zweite Schicht: Fuhr ein Fahrzeug trotzdem auf einer fuer sein Depot unzulaessigen
/// Linie (Alt-Flotte aus der Zeit vor der Zone, Zuweisung nachtraeglich geaendert), setzte er Vanillas AbandonRoute-Flag (dieselbe
/// Operation wie TransportLineSystem.VehicleActionJob :621-634). Seit V459.4.1 war er im Release deaktiviert (Aufruf auskommentiert).
/// Gruende gegen den Rueckruf (Zessons-Entscheidung):
///  (a) INVASIV: AbandonRoute greift in LEBENDE Fahrzeuge ein (Route weg, Fahrgaeste steigen aus) — bei ~200k Spielstaenden zu riskant,
///      solange es nicht Ingame an grossen Flotten gemessen ist.
///  (b) WETTLAUF MIT VANILLA [SICHER, TransportLineSystem.cs:206-212/266-312/362-408]: Liegt die Linie GENAU auf Soll, zaehlt ein Fahrzeug mit
///      AbandonRoute nicht als "continuing" (CheckVehicles), und der naechste Linien-Tick (alle 256 Frames) hebt das Flag per CancelAbandon
///      wieder auf (continuingCount &lt; Soll). Das Flag ueberlebt diesen Tick nicht; ein Rueckruf haette es bei jedem Durchlauf neu setzen
///      muessen (Simulation: workspace/2026-10-14/DZA5_Tests/reconcile_cancel_sim.py) — ein Dauer-Eingriff gegen Vanillas eigene
///      Regelung der Fahrzeugzahl.
///  (c) NICHT NOETIG FUER DIE EXKLUSIVITAET: Neue Fehlzuordnungen verhindern Guard (Re-Tasking), Depot-Filter (FilterServiceDispatches) und
///      ProtectZoneLines (Depot-Spawn); der Rueckruf waere nur der ABBAU DES BESTANDS (Alt-Flotte) gewesen. Der geschieht auch ohne
///      Eingriff, weil Fahrzeuge ihre Linie von selbst verlassen: Wartung (Odometer &gt;= m_MaintenanceRange setzt RequiresMaintenance,
///      TransportCarAISystem.cs:327-335) fuehrt an der naechsten Haltestelle (ausser die Station kann das Fahrzeug betanken/laden) zum
///      Verlust von CurrentRoute (:1206-1214 — dieselbe Stelle, die auch AbandonRoute auswertet); danach kann das Fahrzeug nur noch auf
///      eine ZULAESSIGE Linie umgewidmet werden. Folge: "andere" in der Zonen-Karte (DepotZoneSystem.GetZoneVehicleStats) sinkt im Umlauf
///      der Fahrzeuge statt sofort [ANNAHME: die Umlaufdauer haengt an m_MaintenanceRange der Fahrzeug-Prefabs und ist nicht gemessen;
///      ein Fahrzeug OHNE Wartungsbedarf (m_MaintenanceRange &lt;= 0.1, TransportCarAISystem.cs:327) verlaesst die Linie auf diesem Weg nie,
///      sondern erst durch andere Ereignisse, z. B. Soll-Reduktion der Linie (TransportLineSystem.cs:213-217) oder ihre Loeschung].
/// Am Rueckruf hing nichts anderes: Guard, DepotZoneRules, Depot-Filter und Blocking-Pfad liefen immer unabhaengig von ihm. Entwurf und
/// Belege der Gegenspieler: workspace/2026-10-14/V459_DZA5_Fix_Report.md.
/// </summary>
public partial class DepotZoneDispatchSystem
{
    // ═══════════════════════════════════════════════════════════════
    // API FUER DAS DepotZoneRetaskGuardSystem (nur Hauptthread, nie aus Jobs)
    // ═══════════════════════════════════════════════════════════════

    /// <summary>Gibt es aktive Zonen? Ohne Zonen tut der Guard nichts (wie FilterServiceDispatches).</summary>
    internal bool HasActiveZones => m_ZoneIdToEntity.IsCreated && m_ZoneIdToEntity.Count > 0;

    /// <summary>
    /// Zone des Depots laut Depot-&gt;Zone-Karte — DIESELBE Karte, die der Depot-Filter benutzt (BuildDepotToZoneLookup).
    /// false = Depot liegt in keiner aktiven Zone (zoneId = 0).
    /// </summary>
    internal bool TryGetDepotZoneId(Entity depot, out int zoneId)
    {
        zoneId = 0;
        return m_DepotToZoneId.IsCreated && m_DepotToZoneId.TryGetValue(depot, out zoneId);
    }

    /// <summary>Erlaubt die Zone dieses Depots "unzugewiesene Linien"? (m_DepotsAllowingUnrestricted, gleiche Quelle wie der Depot-Filter.)</summary>
    internal bool IsDepotOpenForUnrestricted(Entity depot)
    {
        return m_DepotsAllowingUnrestricted.IsCreated && m_DepotsAllowingUnrestricted.Contains(depot);
    }

    /// <summary>
    /// Der Guard hat den Vanilla-Dispatch <paramref name="request"/> fuer <paramref name="line"/> aus dem ServiceDispatch-Buffer eines
    /// FAHRZEUGS entfernt. Nur vormerken — die Registrierung (Policy, frische Lookups) macht DrainStrippedVehicleDispatches im
    /// naechsten Lauf dieses Systems (hoechstens UPDATE_INTERVAL Frames spaeter).
    /// </summary>
    internal void ReportStrippedVehicleDispatch(Entity line, Entity request)
    {
        if (m_StrippedVehicleDispatches.Length >= STRIPPED_QUEUE_MAX)
        {
            m_StrippedOverflow++;
            return;
        }

        m_StrippedVehicleDispatches.Add(new StrippedVehicleDispatch { Line = line, Request = request });
        m_StrippedTotal++;
    }

    // ═══════════════════════════════════════════════════════════════
    // DRAIN: abgefangene Fahrzeug-Dispatches -> Blocking
    // ═══════════════════════════════════════════════════════════════

    /// <summary>
    /// Macht aus jedem vom Guard abgefangenen Eintrag einen Blocking-Eintrag (BlockingRequestInfo) — dieselbe Semantik wie der
    /// Redirect in FilterServiceDispatches fuer Depot-Eintraege:
    /// - Die Request bleibt im Slot der Linie (line.m_VehicleRequest) und blockiert so Vanillas eigene Request-Erzeugung; die Aktivierung
    ///   in ProcessBlockingRequests ersetzt sie durch eine eigene Request zu einem gueltigen Depot (Ziel: Linien-Zone bzw. -1 =
    ///   Nicht-Zonen-/offenes Depot).
    /// - Steht die Request schon als Halter im Eintrag: nichts zu tun. Hat die Linie einen ANDEREN Halter, ist dieser verwaist (die
    ///   dispatchte Request belegte den Slot, TVDS.ValidateTarget :320-350) => zerstoeren und durch die neue Request ersetzen.
    /// - Blocking-Queue voll: Request zerstoeren, Slot freigeben (Fallback wie FilterServiceDispatches Phase 2/3: "release to native").
    /// Ist Request oder Linie inzwischen weg, wird sie uebersprungen. Hat Vanilla die Request im Zwischenraum in die In-Flight-Liste
    /// der Linie verschoben (Linien-Tick, ~3 %), zeigt der Slot nicht mehr auf sie: ProcessBlockingRequests Check 5 raeumt sie als verwaist ab.
    /// </summary>
    private void DrainStrippedVehicleDispatches()
    {
        if (m_StrippedVehicleDispatches.Length == 0)
            return;

        // Ohne aktive Zone ist nichts zu blocken (die Zone kann zwischen Guard-Lauf und diesem Lauf geloescht worden sein): die Request
        // laeuft als normale Vanilla-Request weiter (TVDS: Handler ohne Eintrag -> Cooldown -> Reset) — die Linie ist dann nicht mehr beschraenkt.
        if (m_ZoneIdToEntity.Count == 0)
        {
            m_StrippedVehicleDispatches.Clear();
            return;
        }

        uint now = m_SimulationSystem.frameIndex;

        using var toDestroy = new NativeList<Entity>(Allocator.Temp);
        using var destroySet = new NativeHashSet<Entity>(8, Allocator.Temp);   // ECB-Destroy derselben Entity nie doppelt einreihen
        using var releasedLines = new NativeList<Entity>(Allocator.Temp);
        using var releasedRequests = new NativeList<Entity>(Allocator.Temp);

        int registered = 0, replacedHolders = 0, released = 0, gone = 0, alreadyHeld = 0;

        for (int i = 0; i < m_StrippedVehicleDispatches.Length; i++)
        {
            Entity line = m_StrippedVehicleDispatches[i].Line;
            Entity request = m_StrippedVehicleDispatches[i].Request;

            if (!EntityManager.Exists(request) || !m_TransportVehicleRequestLookup.HasComponent(request) ||
                !EntityManager.Exists(line) || !m_TransportLineLookup.HasComponent(line))
            {
                gone++;
                continue;
            }

            if (m_BlockingRequests.TryGetValue(line, out var holder))
            {
                if (holder.RequestEntity == request)
                {
                    alreadyHeld++;
                    continue;
                }

                if (EntityManager.Exists(holder.RequestEntity) && destroySet.Add(holder.RequestEntity))
                    toDestroy.Add(holder.RequestEntity);
                replacedHolders++;
            }
            else if (m_BlockingRequests.Count >= MAX_BLOCKING_REQUESTS)
            {
                if (destroySet.Add(request))
                    toDestroy.Add(request);
                releasedLines.Add(line);
                releasedRequests.Add(request);
                released++;
                if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V459.4 WARNING: Blocking queue full, stripped vehicle dispatch of line {line.Index} released to native system");
                continue;
            }

            // Ziel wie im Depot-Redirect: Linie mit aktiver Zuweisung -> deren Zone, sonst -1 (Nicht-Zonen-/offenes Depot)
            bool lineRestricted = m_LineZoneLookup.TryGetComponent(line, out var assignment) && assignment.IsRestrictionActive;
            int targetZoneId = lineRestricted ? assignment.m_AssignedZoneId : -1;

            // WICHTIG (wie beim Depot-Redirect): line.m_VehicleRequest NICHT anfassen — der belegte Slot blockiert Vanillas Request-Erzeugung.
            m_BlockingRequests[line] = new BlockingRequestInfo
            {
                RequestEntity = request,
                ZoneId = targetZoneId,
                CreatedFrame = now
            };

            // Defensiv wie an den anderen Redirect-Stellen: war es eine EIGENE Request (kann nicht in einem Fahrzeug-Buffer landen, weil
            // TTE-Requests mit Ursprung Depot gepfadet werden), gilt ihre Depot-Reservierung ab jetzt nicht mehr.
            ForgetTteRequest(line, request);

            registered++;
            if (IsDebugLogging) DebugLog($"[DepotZoneDispatch] V459.4 REDIRECT: Line {line.Index} stripped vehicle dispatch (request {request.Index}) to blocking " +
                                         $"(target: {(targetZoneId == -1 ? "non-zone" : $"zone {targetZoneId}")}, lineAssign={DescribeLineAssignment(line)})");
        }

        m_StrippedVehicleDispatches.Clear();

        // Fallback-Pfad (Queue voll), Phase 2: Slot der Linie freigeben, aber nur wenn er noch auf genau diese Request zeigt
        for (int i = 0; i < releasedLines.Length; i++)
        {
            if (m_TransportLineLookup.TryGetComponent(releasedLines[i], out var transportLine) &&
                transportLine.m_VehicleRequest == releasedRequests[i])
            {
                transportLine.m_VehicleRequest = Entity.Null;
                m_TransportLineLookup[releasedLines[i]] = transportLine;
            }
        }

        // Phase 3: ECB-Destroy (V401.39) — nach den direkten Lookup-Writes oben, wie FilterServiceDispatches
        if (toDestroy.Length > 0)
        {
            var ecb = m_EndFrameBarrier.CreateCommandBuffer();
            for (int i = 0; i < toDestroy.Length; i++)
            {
                if (EntityManager.Exists(toDestroy[i]))
                    ecb.DestroyEntity(toDestroy[i]);
            }
        }

        if (IsDebugLogging && (registered > 0 || released > 0 || replacedHolders > 0))
        {
            DebugLog($"[DepotZoneDispatch] V459.4 Drain: {registered} registered, {replacedHolders} holder(s) replaced, {released} released, {alreadyHeld} already held, {gone} gone " +
                     $"(of {registered + released + alreadyHeld + gone} reported; blocking now {m_BlockingRequests.Count})");
        }
    }
}
