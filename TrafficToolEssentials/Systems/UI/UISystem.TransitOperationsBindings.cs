using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using Unity.Entities;
using Game.Prefabs;
using Game.UI;
using Game.UI.InGame;
using Colossal.UI.Binding;
using C2VM.TrafficToolEssentials.Components;
using C2VM.TrafficToolEssentials.Systems.Transit;
using C2VM.TrafficToolEssentials.Utils;  // V418.70: Backend Localization

namespace C2VM.TrafficToolEssentials.Systems.UI
{
    /// <summary>
    /// V382: Transit Operations UI Bindings
    /// V400.87: Cached m_DepotZoneDataQuery to avoid CreateEntityQuery in binding callback
    /// V400.89: Added depotCount per zone to JSON output
    /// V400.95: Cached m_TransportLineQuery, added FindLineEntityByIndex helper,
    ///          refactored 3 methods to eliminate CreateEntityQuery memory leaks
    /// V400.97: Added lineCount per zone to JSON
    /// V400.97-fix: Replaced per-zone CountLinesAssignedToZone with single-pass BuildLineCountMap
    /// V400.105: Added tle.getLineTransportType binding for dynamic frontend icons
    /// V401.45: Added m_AvailableDepotZonesBinding.Update() after SetLineDepotZone and
    ///          SetLineDepotZoneEnabled for immediate lineCount UI refresh.
    /// V401.46: Extended zone JSON with activeVehicles, maxVehicles, activityHistory array.
    /// </summary>
    public partial class UISystem
    {
        // Transit Systems
        private TransitOperationsSystem m_TransitOperationsSystem;
        private VehicleStatsSystem m_VehicleStatsSystem;

        // Cached JSON builders
        // V400.4: Separate StringBuilders to prevent reentrancy issues
        private StringBuilder m_TransitJsonBuilder = new StringBuilder(8192);
        private StringBuilder m_VehicleStatsJsonBuilder = new StringBuilder(4096);

        // V418.38: Binding-Referenzen für manuelles Update
        private GetterValueBinding<string> m_VehicleStatsBinding;
        private GetterValueBinding<string> m_TransitDataBinding;
        private EntityQuery m_TTEIntersectionQuery; // V422.18: Cached query für Intersection Count
        private StringBuilder m_LinesByTypeJsonBuilder = new StringBuilder(16384);

        // V400.32: Depot Zones JSON builder
        private StringBuilder m_DepotZonesJsonBuilder = new StringBuilder(2048);

        // V401.56: Reusable dictionary to avoid allocation per UI refresh
        // Best Practice: Clear() behält Kapazität, new Dictionary() allokiert neu
        private Dictionary<int, int> m_LineCountMap = new Dictionary<int, int>();

        // V400.43: Binding field for manual .Update() from DepotZoneBindings
        private GetterValueBinding<string> m_AvailableDepotZonesBinding;

        // V400.54: Binding field for manual .Update() after toggle
        private GetterValueBinding<bool> m_DepotZonesEnabledBinding;

        // V400.87: Cached query for depot zones (avoid CreateEntityQuery in binding callback)
        private EntityQuery m_DepotZoneDataQuery;

        // V400.95: Cached query for transport lines (avoid CreateEntityQuery in methods)
        private EntityQuery m_TransportLineQuery;

        // V399.17: Cached JSON strings to avoid ToString() allocation every frame
        private string m_CachedTransitDataJson = "{}";
        private int m_LastTransitDataHash = int.MinValue; // V443.22: D3-Muster (HashCode.Combine kann 0 liefern)
        private string m_CachedVehicleStatsJson = "{}";
        private int m_LastVehicleStatsHash = int.MinValue;
        private int m_DebugPushCounter = 0; // V426.112 DEBUG

        // V399.18: Cached Lines JSON per transit type — avoid full rebuild every call
        private Dictionary<int, string> m_CachedLinesJson = new Dictionary<int, string>();
        private Dictionary<int, int> m_CachedLinesHash = new Dictionary<int, int>();

        // V399.18: Panel visibility — skip expensive operations when panel is closed
        private bool m_TransitPanelVisible = false;
        public void SetTransitPanelVisible(bool visible)
        {
            // V426.112 DEBUG
            if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[V426.112] PanelVisible: {visible} (was {m_TransitPanelVisible})"); // V426.114: LogInfo->LogDebug // V426.115: Guard
            m_TransitPanelVisible = visible;
            m_TransitOperationsSystem?.SetPanelVisible(visible);
            m_VehicleStatsSystem?.SetPanelVisible(visible);
            // V426.92 (D2-1): Beim Öffnen den Throttle-Counter „füllen", damit der nächste
            // UpdateTransitBindings()-Tick SOFORT pusht statt bis zu ~2s auf das Intervall zu warten.
            if (visible)
            {
                m_TransitUpdateCounter = TRANSIT_UPDATE_INTERVAL;
                // V443.22: Sofort-Push (funktioniert auch bei Pause — IO-Muster V426.92/B7-1).
                // Ohne dies zeigt das Panel bei pausiertem Spiel die Daten vom VORHERIGEN Save.
                m_VehicleStatsBinding?.Update();
                m_TransitDataBinding?.Update();
            }
        }

        /// <summary>
        /// V418.60: Reset all Transit caches on game load.
        /// Ensures fresh data (including colors) after loading a savegame.
        /// </summary>
        public void ResetTransitCaches()
        {
            m_CachedTransitDataJson = "{}";
            m_LastTransitDataHash = int.MinValue; // V443.22: nie int.MinValue aus HashCode.Combine (D3-Muster)
            m_CachedVehicleStatsJson = "{}";
            m_LastVehicleStatsHash = int.MinValue;
            m_CachedLinesJson.Clear();
            m_CachedLinesHash.Clear();
            m_DebugPushCounter = 0; // V426.112 DEBUG
            Mod.LogDebug("[UISystem.Transit] V418.60: Transit caches reset for game load");
        }

        /// <summary>
        /// Initialize transit bindings - call from OnCreate
        /// </summary>
        private void InitializeTransitBindings()
        {
            m_TransitOperationsSystem = World.GetOrCreateSystemManaged<TransitOperationsSystem>();
            m_VehicleStatsSystem = World.GetOrCreateSystemManaged<VehicleStatsSystem>();

            Mod.LogDebug("[UISystem.Transit] V382: Transit bindings initialized"); // V442.41: Boot-Spur = DEBUG
        }

        /// <summary>
        /// Add transit bindings - call from AddUIBindings
        /// </summary>
        private void AddTransitBindings()
        {
            // V400.87: Cache query for depot zones binding (performance)
            m_DepotZoneDataQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<DepotZoneData>());

            // V400.95: Cache query for transport lines (used by multiple methods)
            m_TransportLineQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<Game.Routes.TransportLine>());

            // V422.18: Cached query für TTE Intersection Count (wie m_DepotZoneDataQuery Pattern)
            m_TTEIntersectionQuery = EntityManager.CreateEntityQuery(
                ComponentType.ReadOnly<CustomTrafficLights>());

            // Main transit data (summary)
            // V418.38: Bindings speichern für manuelles Update
            m_TransitDataBinding = new GetterValueBinding<string>(
                "C2VM.TLE",
                "tle.transitData",
                () => GetTransitDataJson()
            );
            AddBinding(m_TransitDataBinding);

            // Vehicle statistics (individual traffic)
            m_VehicleStatsBinding = new GetterValueBinding<string>(
                "C2VM.TLE",
                "tle.vehicleStats",
                () => GetVehicleStatsJson()
            );
            AddBinding(m_VehicleStatsBinding);

            // Transit lines by type (callable)
            AddBinding(new CallBinding<int, string>(
                "C2VM.TLE",
                "tle.transitLines",
                (typeId) => GetTransitLinesByTypeJson(typeId)
            ));

            // V398.6: Current game hour for chart time labels
            AddBinding(new GetterValueBinding<int>(
                "C2VM.TLE",
                "tle.gameHour",
                () => GetCurrentGameHour()
            ));

            // V399.11: Set custom line number (TTE internal)
            AddBinding(new CallBinding<int, string, bool>(
                "C2VM.TLE",
                "tle.setLineNumber",
                (entityIndex, customNumber) => SetLineNumber(entityIndex, customNumber)
            ));

            // V399.11: Set line name (via game's NameSystem)
            AddBinding(new CallBinding<int, string, bool>(
                "C2VM.TLE",
                "tle.setLineName",
                (entityIndex, newName) => SetLineName(entityIndex, newName)
            ));

            // V399.18: Panel visibility trigger from frontend
            AddBinding(new TriggerBinding<bool>(
                "C2VM.TLE",
                "tle.setTransitPanelVisible",
                (visible) => SetTransitPanelVisible(visible)
            ));

            // V400.32: Depot Zone Assignment - Get assigned zone for a line
            AddBinding(new CallBinding<int, int>(
                "C2VM.TLE",
                "tle.getLineDepotZone",
                (entityIndex) => GetLineDepotZoneId(entityIndex)
            ));

            // V400.32: Depot Zone Assignment - Set zone for a line
            AddBinding(new CallBinding<int, int, bool>(
                "C2VM.TLE",
                "tle.setLineDepotZone",
                (entityIndex, zoneId) => SetLineDepotZone(entityIndex, zoneId)
            ));

            // V400.105: Get transport type for a line (returns string for frontend icon)
            AddBinding(new CallBinding<int, string>(
                "C2VM.TLE",
                "tle.getLineTransportType",
                (entityIndex) => GetLineTransportType(entityIndex)
            ));

            // V400.43: Get available depot zones for dropdown (saved as field for manual .Update())
            m_AvailableDepotZonesBinding = new GetterValueBinding<string>(
                "C2VM.TLE",
                "tle.availableDepotZones",
                () => GetAvailableDepotZonesJson()
            );
            AddBinding(m_AvailableDepotZonesBinding);

            // V400.42: Depot Zones Feature Toggle (V400.54: saved as field for .Update())
            m_DepotZonesEnabledBinding = new GetterValueBinding<bool>(
                "C2VM.TLE",
                "tle.depotZonesEnabled",
                () => m_TransitOperationsSystem?.IsDepotZonesEnabled() ?? false
            );
            AddBinding(m_DepotZonesEnabledBinding);

            AddBinding(new TriggerBinding<bool>(
                "C2VM.TLE",
                "tle.setDepotZonesEnabled",
                (enabled) => {
                    m_TransitOperationsSystem?.SetDepotZonesEnabled(enabled);
                    m_DepotZonesEnabledBinding?.Update();
                }
            ));

            // V401.43: Toggle "allow unrestricted lines" for a zone
            AddBinding(new TriggerBinding<int, bool>(
                "C2VM.TLE",
                "tle.setZoneAllowUnrestricted",
                (zoneId, allow) =>
                {
                    var zoneEntity = m_DepotZoneSystem?.GetZoneById(zoneId) ?? Entity.Null;
                    if (zoneEntity != Entity.Null)
                    {
                        m_DepotZoneSystem?.SetZoneAllowUnrestrictedLines(zoneEntity, allow);
                        m_AvailableDepotZonesBinding?.Update();  // Refresh UI
                    }
                }
            ));

            // V400.56: Per-line depot zone toggle
            AddBinding(new CallBinding<int, bool, bool>(
                "C2VM.TLE",
                "tle.setLineDepotZoneEnabled",
                (entityIndex, enabled) => SetLineDepotZoneEnabled(entityIndex, enabled)
            ));

            // V445.2: Service Tile Click — oeffnet das Vanilla-Baumenue fuer den jeweiligen Service-Typ
            AddBinding(new TriggerBinding<string>(
                "C2VM.TLE",
                "tle.openServiceBuildMenu",
                (serviceType) => HandleOpenServiceBuildMenu(serviceType)
            ));

            Mod.LogDebug("[UISystem.Transit] V382: Transit bindings added"); // V442.41: Boot-Spur = DEBUG
        }

        /// <summary>
        /// V398.6: Get current game hour (0-23)
        /// </summary>
        private int GetCurrentGameHour()
        {
            if (m_TimeSystem == null) return 12;
            float normalizedTime = m_TimeSystem.normalizedTime;
            int hour = (int)(normalizedTime * 24f) % 24;
            return hour;
        }

        /// <summary>
        /// Update transit bindings - call from OnUpdate
        /// </summary>
        // V426.113: Sim-Frame-basierter Counter (FPS-unabhaengig, wie IO-Tab V426.56)
        private int m_TransitUpdateCounter = TRANSIT_UPDATE_INTERVAL; // V426.113: sofortiger erster Push
        private uint m_LastTransitSimFrame = 0; // V426.113
        private const int TRANSIT_UPDATE_INTERVAL = 300; // V426.114: 300 Sim-Frames ~ 5s bei 1x Speed

        private void UpdateTransitBindings()
        {
            // V426.113: Visibility-Gate ENTFERNT (Defense-in-depth gegen FIX 0 Regression).
            // Hash-Cache in GetVehicleStatsJson/GetTransitDataJson verhindert Overhead bei
            // geschlossenem Panel (identische Daten = cached String = Binding sieht keine Aenderung).

            // V426.113: Sim-Frame-basierter Counter (wie IO-Tab V426.56)
            uint currentSimFrame = m_SimulationSystem.frameIndex;
            if (currentSimFrame == m_LastTransitSimFrame)
                return;
            m_LastTransitSimFrame = currentSimFrame;

            m_TransitUpdateCounter++;
            if (m_TransitUpdateCounter < TRANSIT_UPDATE_INTERVAL)
                return;

            m_TransitUpdateCounter = 0;

            // V426.112 DEBUG
            m_DebugPushCounter++;
            if (m_DebugPushCounter % 5 == 0)
                if (Mod.IsDebugLoggingEnabled) Mod.LogDebug($"[V426.112] PUSH #{m_DebugPushCounter}: vehicleStats hash={m_LastVehicleStatsHash}"); // V426.114: LogInfo->LogDebug // V426.115: Guard

            // V418.38: Bindings manuell updaten — GetterValueBinding pushed NICHT automatisch!
            m_VehicleStatsBinding?.Update();
            m_TransitDataBinding?.Update();
        }

        // ========================================
        // JSON Serialization Methods
        // ========================================

        // V393: Debug logging removed (was V384a counters)

        private string GetTransitDataJson()
        {
            var summary = m_TransitOperationsSystem?.GetSummary();

            if (summary == null)
                return "{}";

            // V399.17: Quick hash to detect changes — avoid ToString() allocation when data unchanged
            // V418.95: Hash um History-Längen UND letzte Werte erweitert
            // WICHTIG: Nur Länge reicht nicht — bei gleichbleibenden Zahlen
            // würde der Hash gleich bleiben obwohl neue Samples hinzukamen!
            int paxHistLen = summary.PassengerHistory?.Length ?? 0;
            int paxHistLast = (paxHistLen > 0) ? summary.PassengerHistory[paxHistLen - 1] : 0;
            int vehHistLen = summary.VehicleHistory?.Length ?? 0;
            int vehHistLast = (vehHistLen > 0) ? summary.VehicleHistory[vehHistLen - 1] : 0;

            // V443.22: TTE-Status-Counts VOR den Hash (sonst frieren die Kacheln in OEPNV-losen Staedten ein)
            int tteIntersectionCount = m_TTEIntersectionQuery.CalculateEntityCount();
            int greenWaveGroupCount = m_SyncGroupSystem?.GetGroupCount() ?? 0;
            int depotZoneCount = m_DepotZoneSystem?.GetZoneCount() ?? 0;

            int hash = HashCode.Combine(
                HashCode.Combine(summary.TotalLines, summary.TotalVehicles, summary.TotalPassengers, summary.TotalCapacity),
                HashCode.Combine(paxHistLen, paxHistLast, vehHistLen, vehHistLast),
                HashCode.Combine(tteIntersectionCount, greenWaveGroupCount, depotZoneCount)
            );

            if (hash == m_LastTransitDataHash)
                return m_CachedTransitDataJson;

            m_LastTransitDataHash = hash;

            // V399.17: Append() instead of AppendFormat() — avoids boxing of int values
            m_TransitJsonBuilder.Clear();
            m_TransitJsonBuilder.Append("{\"totalLines\":");
            m_TransitJsonBuilder.Append(summary.TotalLines);
            m_TransitJsonBuilder.Append(",\"totalVehicles\":");
            m_TransitJsonBuilder.Append(summary.TotalVehicles);
            m_TransitJsonBuilder.Append(",\"totalPassengers\":");
            m_TransitJsonBuilder.Append(summary.TotalPassengers);
            m_TransitJsonBuilder.Append(",\"totalCapacity\":");
            m_TransitJsonBuilder.Append(summary.TotalCapacity);
            m_TransitJsonBuilder.Append(",\"occupancyPercent\":");
            m_TransitJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", summary.TotalOccupancyPercent);
            m_TransitJsonBuilder.Append(",\"busLines\":");
            m_TransitJsonBuilder.Append(summary.BusLines);
            m_TransitJsonBuilder.Append(",\"tramLines\":");
            m_TransitJsonBuilder.Append(summary.TramLines);
            m_TransitJsonBuilder.Append(",\"subwayLines\":");
            m_TransitJsonBuilder.Append(summary.SubwayLines);
            m_TransitJsonBuilder.Append(",\"trainLines\":");
            m_TransitJsonBuilder.Append(summary.TrainLines);
            m_TransitJsonBuilder.Append(",\"shipLines\":");
            m_TransitJsonBuilder.Append(summary.ShipLines);
            m_TransitJsonBuilder.Append(",\"airLines\":");
            m_TransitJsonBuilder.Append(summary.AirLines);

            // V418.95: History Arrays für Übersicht-Tab Graphen
            m_TransitJsonBuilder.Append(',');
            AppendHistoryArray(m_TransitJsonBuilder, "passengerHistory", summary.PassengerHistory);
            m_TransitJsonBuilder.Append(',');
            AppendHistoryArray(m_TransitJsonBuilder, "vehicleHistory", summary.VehicleHistory);

            // V422.18: TTE Status Counts (berechnet VOR dem Hash, s. V443.22 oben)
            // V446.0 (Audit K4): Append statt String-Interpolation — drei String-Allokationen je Rebuild; der
            // Rest dieses Builders ist seit V399.17 allokationsfrei.
            m_TransitJsonBuilder.Append(",\"tteIntersections\":");
            m_TransitJsonBuilder.Append(tteIntersectionCount);
            m_TransitJsonBuilder.Append(",\"greenWaveGroups\":");
            m_TransitJsonBuilder.Append(greenWaveGroupCount);
            m_TransitJsonBuilder.Append(",\"depotZones\":");
            m_TransitJsonBuilder.Append(depotZoneCount);

            m_TransitJsonBuilder.Append('}');

            m_CachedTransitDataJson = m_TransitJsonBuilder.ToString();
            return m_CachedTransitDataJson;
        }

        private string GetVehicleStatsJson()
        {
            var stats = m_VehicleStatsSystem?.GetStats();

            if (stats == null)
                return "{}";

            // V445.0: Fahrzeug-Bedarf je Service (ServiceDemandSystem, Sim-Phase). -1 = keine Daten.
            // Lokale Kopie VOR dem Hash (gleiches Muster wie die TTE-Status-Counts in GetTransitDataJson, V443.22) —
            // Hash und JSON muessen denselben Stand sehen.
            var demand = m_ServiceDemandSystem;
            int needA = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_AMBULANCE] : -1;
            int needPP = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_POLICE] : -1;
            int needF = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_FIRE] : -1;
            int needG = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_GARBAGE] : -1;
            int needM = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_MAINTENANCE] : -1;
            int needP = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_POST] : -1;
            int needH = demand != null ? demand.m_Need[ServiceTimeWindow.ServiceDemandSystem.SVC_HEARSE] : -1;
            int needMeasured = demand != null ? demand.m_NeedMeasured : 0;

            // V418.45: Hash erweitert um Fleet Size Felder
            int hash = HashCode.Combine(
                HashCode.Combine(stats.TotalActive, stats.PersonalCars, stats.Taxis, stats.Trucks),
                HashCode.Combine(stats.ServiceVehicles, stats.PostVans, stats.Ambulances, stats.Hearses),
                HashCode.Combine(stats.GarbageTrucks, stats.MaintenanceVehicles, stats.PoliceCars, stats.FireEngines),
                HashCode.Combine(stats.ParkedVehicles, stats.ParkedPersonalCars, stats.TrucksImport, stats.TrucksExport),
                HashCode.Combine(stats.TrucksIntern, stats.PassengersEnRoute, stats.CargoLoad, stats.RoadCondition),
                HashCode.Combine(stats.AmbulanceFleet, stats.HearseFleet, stats.PoliceFleet, stats.FireFleet),
                HashCode.Combine(stats.GarbageFleet, stats.MaintenanceFleet, stats.PostFleet, stats.ActiveBicycles),
                // V443.18: Traffic Flow + Prefab-Range im Hash (sonst Stale-Cache!)
                HashCode.Combine(stats.TrafficFlow, stats.TrafficFlowRangeMin.GetHashCode(), stats.TrafficFlowRangeMax.GetHashCode())
            );
            // V445.0: Bedarfszahlen in den Hash (sonst Stale-Cache, V443.18-Lehre). HashCode.Combine nimmt max. 8
            // Argumente und die Kette oben hat bereits 8 — deshalb verschachtelt nachgezogen.
            hash = HashCode.Combine(hash,
                HashCode.Combine(needA, needPP, needF, needG),
                HashCode.Combine(needM, needP, needH, needMeasured));

            // V426.112 DEBUG
            if (hash != m_LastVehicleStatsHash && Mod.IsDebugLoggingEnabled)
                Mod.LogDebug($"[V426.112] JSON CHANGED: hash {m_LastVehicleStatsHash}->{hash}, totalActive={stats.TotalActive}"); // V426.114: LogInfo->LogDebug // V426.115: Guard

            if (hash == m_LastVehicleStatsHash)
                return m_CachedVehicleStatsJson;

            m_LastVehicleStatsHash = hash;

            // V400.4: Use dedicated VehicleStats StringBuilder
            m_VehicleStatsJsonBuilder.Clear();
            m_VehicleStatsJsonBuilder.Append("{\"totalActive\":");
            m_VehicleStatsJsonBuilder.Append(stats.TotalActive);
            m_VehicleStatsJsonBuilder.Append(",\"personalCars\":");
            m_VehicleStatsJsonBuilder.Append(stats.PersonalCars);
            m_VehicleStatsJsonBuilder.Append(",\"taxis\":");
            m_VehicleStatsJsonBuilder.Append(stats.Taxis);
            m_VehicleStatsJsonBuilder.Append(",\"trucks\":");
            m_VehicleStatsJsonBuilder.Append(stats.Trucks);
            m_VehicleStatsJsonBuilder.Append(",\"serviceVehicles\":");
            m_VehicleStatsJsonBuilder.Append(stats.ServiceVehicles);

            // Percentages (float — must use InvariantCulture)
            m_VehicleStatsJsonBuilder.Append(",\"personalCarPercent\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.PersonalCarPercent);
            m_VehicleStatsJsonBuilder.Append(",\"taxiPercent\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.TaxiPercent);
            m_VehicleStatsJsonBuilder.Append(",\"truckPercent\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.TruckPercent);
            m_VehicleStatsJsonBuilder.Append(",\"servicePercent\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.ServicePercent);

            // V397: Trend percentages
            m_VehicleStatsJsonBuilder.Append(",\"totalTrend\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.TotalTrend);
            m_VehicleStatsJsonBuilder.Append(",\"personalCarTrend\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.PersonalCarTrend);
            m_VehicleStatsJsonBuilder.Append(",\"truckTrend\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.TruckTrend);

            // V414.0: Additional trends
            m_VehicleStatsJsonBuilder.Append(",\"taxiTrend\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.TaxiTrend);
            m_VehicleStatsJsonBuilder.Append(",\"serviceTrend\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.ServiceTrend);

            // V414.0: Individual service vehicle counts
            m_VehicleStatsJsonBuilder.Append(",\"ambulances\":");
            m_VehicleStatsJsonBuilder.Append(stats.Ambulances);
            m_VehicleStatsJsonBuilder.Append(",\"hearses\":");
            m_VehicleStatsJsonBuilder.Append(stats.Hearses);
            m_VehicleStatsJsonBuilder.Append(",\"garbageTrucks\":");
            m_VehicleStatsJsonBuilder.Append(stats.GarbageTrucks);
            m_VehicleStatsJsonBuilder.Append(",\"maintenanceVehicles\":");
            m_VehicleStatsJsonBuilder.Append(stats.MaintenanceVehicles);
            m_VehicleStatsJsonBuilder.Append(",\"policeCars\":");
            m_VehicleStatsJsonBuilder.Append(stats.PoliceCars);
            m_VehicleStatsJsonBuilder.Append(",\"fireEngines\":");
            m_VehicleStatsJsonBuilder.Append(stats.FireEngines);
            m_VehicleStatsJsonBuilder.Append(",\"postVans\":");
            m_VehicleStatsJsonBuilder.Append(stats.PostVans);
            m_VehicleStatsJsonBuilder.Append(",\"postVanPercent\":");
            m_VehicleStatsJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", stats.PostVanPercent);

            // V416.0: Parked vehicles
            m_VehicleStatsJsonBuilder.Append(",\"parkedVehicles\":");
            m_VehicleStatsJsonBuilder.Append(stats.ParkedVehicles);
            // V418.36: Parked PKW only
            m_VehicleStatsJsonBuilder.Append(",\"parkedPersonalCars\":");
            m_VehicleStatsJsonBuilder.Append(stats.ParkedPersonalCars);

            // V416.0: LKW Split
            m_VehicleStatsJsonBuilder.Append(",\"trucksImport\":");
            m_VehicleStatsJsonBuilder.Append(stats.TrucksImport);
            m_VehicleStatsJsonBuilder.Append(",\"trucksExport\":");
            m_VehicleStatsJsonBuilder.Append(stats.TrucksExport);
            m_VehicleStatsJsonBuilder.Append(",\"trucksIntern\":");
            m_VehicleStatsJsonBuilder.Append(stats.TrucksIntern);

            // V418.32: Passengers and Cargo
            m_VehicleStatsJsonBuilder.Append(",\"passengersEnRoute\":");
            m_VehicleStatsJsonBuilder.Append(stats.PassengersEnRoute);
            m_VehicleStatsJsonBuilder.Append(",\"cargoLoad\":");
            m_VehicleStatsJsonBuilder.Append(stats.CargoLoad);

            // V418.48: Road Condition
            m_VehicleStatsJsonBuilder.Append(",\"roadCondition\":");
            m_VehicleStatsJsonBuilder.Append(stats.RoadCondition);

            // V443.18: Traffic Flow (-1 = keine Daten, 0-100 = Prozent)
            m_VehicleStatsJsonBuilder.Append(",\"trafficFlow\":");
            m_VehicleStatsJsonBuilder.Append(stats.TrafficFlow);
            // V443.18: Prefab-basierte Schwellen (Vanilla-Kalibrierung)
            m_VehicleStatsJsonBuilder.Append(",\"trafficFlowRangeMin\":");
            m_VehicleStatsJsonBuilder.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{0:F3}", stats.TrafficFlowRangeMin);
            m_VehicleStatsJsonBuilder.Append(",\"trafficFlowRangeMax\":");
            m_VehicleStatsJsonBuilder.AppendFormat(System.Globalization.CultureInfo.InvariantCulture, "{0:F3}", stats.TrafficFlowRangeMax);

            // V418.93: Bicycles + E-Scooters
            m_VehicleStatsJsonBuilder.Append(",\"activeBicycles\":");
            m_VehicleStatsJsonBuilder.Append(stats.ActiveBicycles);

            // V418.45: Fleet Sizes (echte Kapazitäten aus Service-Gebäuden)
            m_VehicleStatsJsonBuilder.Append(",\"ambulanceFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.AmbulanceFleet);
            m_VehicleStatsJsonBuilder.Append(",\"hearseFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.HearseFleet);
            m_VehicleStatsJsonBuilder.Append(",\"policeFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.PoliceFleet);
            m_VehicleStatsJsonBuilder.Append(",\"fireFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.FireFleet);
            m_VehicleStatsJsonBuilder.Append(",\"garbageFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.GarbageFleet);
            m_VehicleStatsJsonBuilder.Append(",\"maintenanceFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.MaintenanceFleet);
            m_VehicleStatsJsonBuilder.Append(",\"postFleet\":");
            m_VehicleStatsJsonBuilder.Append(stats.PostFleet);

            // V445.0: Fahrzeug-Bedarf je Service (ServiceDemandSystem). -1 = keine Daten (Panel zeigt "—").
            // needMeasured: Bit i (SVC_*-Index) = Zahl aus gemessenem Modell. V445.1: PEAK (Median-Peak) UND FLOW
            // (gemessenes W_eff) setzen das Bit; 0 nur im FLOW-Fallback (kein Einsatz im Fenster bei wartenden Auftraegen
            // = keine Flotte) -> Panel zeigt "≈". Das Frontend rechnet daraus das Delta zur *Fleet-Zahl (V445.1
            // Zwei-Zustands-Konzept). Alles int — kein InvariantCulture-Risiko.
            m_VehicleStatsJsonBuilder.Append(",\"ambulanceNeed\":");
            m_VehicleStatsJsonBuilder.Append(needA);
            m_VehicleStatsJsonBuilder.Append(",\"policeNeed\":");
            m_VehicleStatsJsonBuilder.Append(needPP);
            m_VehicleStatsJsonBuilder.Append(",\"fireNeed\":");
            m_VehicleStatsJsonBuilder.Append(needF);
            m_VehicleStatsJsonBuilder.Append(",\"garbageNeed\":");
            m_VehicleStatsJsonBuilder.Append(needG);
            m_VehicleStatsJsonBuilder.Append(",\"maintenanceNeed\":");
            m_VehicleStatsJsonBuilder.Append(needM);
            m_VehicleStatsJsonBuilder.Append(",\"postNeed\":");
            m_VehicleStatsJsonBuilder.Append(needP);
            m_VehicleStatsJsonBuilder.Append(",\"hearseNeed\":");
            m_VehicleStatsJsonBuilder.Append(needH);
            m_VehicleStatsJsonBuilder.Append(",\"needMeasured\":");
            m_VehicleStatsJsonBuilder.Append(needMeasured);

            // V445.2b: TLE-Fork-Warnung — statischer Flag, aendert sich nie nach dem Start
            if (Mod.LegacyForkDetected)
            {
                m_VehicleStatsJsonBuilder.Append(",\"legacyFork\":true,\"legacyForkName\":\"");
                m_VehicleStatsJsonBuilder.Append(Mod.LegacyForkName.Replace("\\", "\\\\").Replace("\"", "\\\""));
                m_VehicleStatsJsonBuilder.Append('"');
            }

            m_VehicleStatsJsonBuilder.Append(',');

            // Total history array
            AppendHistoryArray(m_VehicleStatsJsonBuilder, "history", stats.History);
            m_VehicleStatsJsonBuilder.Append(',');

            // V397: Per-category history arrays
            AppendHistoryArray(m_VehicleStatsJsonBuilder, "personalCarHistory", stats.PersonalCarHistory);
            m_VehicleStatsJsonBuilder.Append(',');

            AppendHistoryArray(m_VehicleStatsJsonBuilder, "truckHistory", stats.TruckHistory);
            m_VehicleStatsJsonBuilder.Append(',');

            // V414.0: Additional history arrays
            AppendHistoryArray(m_VehicleStatsJsonBuilder, "taxiHistory", stats.TaxiHistory);
            m_VehicleStatsJsonBuilder.Append(',');

            AppendHistoryArray(m_VehicleStatsJsonBuilder, "serviceHistory", stats.ServiceHistory);

            m_VehicleStatsJsonBuilder.Append('}');

            m_CachedVehicleStatsJson = m_VehicleStatsJsonBuilder.ToString();
            return m_CachedVehicleStatsJson;
        }

        /// <summary>
        /// V400.4: Helper to append a named int[] as a JSON array to any StringBuilder.
        /// </summary>
        private void AppendHistoryArray(StringBuilder sb, string name, int[] data)
        {
            sb.Append('"');
            sb.Append(name);
            sb.Append("\":[");
            if (data != null && data.Length > 0)
            {
                for (int i = 0; i < data.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(data[i]);
                }
            }
            sb.Append(']');
        }

        private string GetTransitLinesByTypeJson(int typeId)
        {
            // V399.22: REMOVED panel visibility check — causes race condition!
            // Frontend: trigger('setTransitPanelVisible') is async
            // Frontend: call('transitLines') is sync and doesn't wait
            // Result: m_TransitPanelVisible is still false → empty list returned

            var transitType = (TransitType)typeId;
            var lines = m_TransitOperationsSystem?.GetLinesByType(transitType);

            if (lines == null || lines.Count == 0)
                return "[]";

            // V399.26: Quick hash — includes history lengths AND last values!
            // V418.67: Added Name, CustomLineNumber, StopCount, Capacity, DepotZone fields
            int hash = lines.Count;
            for (int li = 0; li < lines.Count; li++)
            {
                var line = lines[li];
                // Primary data (V418.58: Color hinzugefügt für Stale-Fix)
                hash = HashCode.Combine(hash,
                    line.CurrentPassengers,
                    line.WaitingPassengers,
                    line.VehicleCount,
                    line.Color);

                // V418.67: Zusätzliche Felder für vollständige Invalidierung
                hash = HashCode.Combine(hash,
                    line.Name?.GetHashCode() ?? 0,
                    line.CustomLineNumber?.GetHashCode() ?? 0,
                    line.StopCount,
                    line.Capacity);

                // V418.67: Depot Zone Felder
                hash = HashCode.Combine(hash,
                    line.AssignedDepotZoneId,
                    line.IsDepotZoneEnabled ? 1 : 0);

                // V399.26: History lengths + last values (detects ANY change)
                int miniLen = line.MiniHistory?.Length ?? 0;
                int miniLast = miniLen > 0 ? line.MiniHistory[miniLen - 1] : 0;
                int waitLen = line.WaitingMiniHistory?.Length ?? 0;
                int waitLast = waitLen > 0 ? line.WaitingMiniHistory[waitLen - 1] : 0;
                int histLen = line.PassengerHistory?.Length ?? 0;
                int histLast = histLen > 0 ? line.PassengerHistory[histLen - 1] : 0;

                hash = HashCode.Combine(hash, miniLen, miniLast, waitLen, waitLast, histLen, histLast);
            }

            if (m_CachedLinesHash.TryGetValue(typeId, out var lastHash) && lastHash == hash)
            {
                return m_CachedLinesJson.TryGetValue(typeId, out var cachedJson) ? cachedJson : "[]";
            }

            m_CachedLinesHash[typeId] = hash;

            // V400.4: Use dedicated LinesByType StringBuilder
            m_LinesByTypeJsonBuilder.Clear();
            m_LinesByTypeJsonBuilder.Append('[');

            bool first = true;
            foreach (var line in lines)
            {
                if (!first) m_LinesByTypeJsonBuilder.Append(',');
                first = false;

                m_LinesByTypeJsonBuilder.Append("{\"id\":");
                m_LinesByTypeJsonBuilder.Append(line.Entity.Index);
                m_LinesByTypeJsonBuilder.Append(",\"name\":\"");
                AppendJsonEscaped(m_LinesByTypeJsonBuilder, line.Name); // V446.0: direkt in den Builder (kein Zwischen-String je Linie)
                m_LinesByTypeJsonBuilder.Append("\",\"lineNumber\":");
                m_LinesByTypeJsonBuilder.Append(line.LineNumber);
                // V399.11: Custom line number
                if (!string.IsNullOrEmpty(line.CustomLineNumber))
                {
                    m_LinesByTypeJsonBuilder.Append(",\"customLineNumber\":\"");
                    AppendJsonEscaped(m_LinesByTypeJsonBuilder, line.CustomLineNumber); // V446.0
                    m_LinesByTypeJsonBuilder.Append('"');
                }
                m_LinesByTypeJsonBuilder.Append(",\"type\":");
                m_LinesByTypeJsonBuilder.Append((int)line.Type);
                m_LinesByTypeJsonBuilder.Append(",\"color\":\"#");
                m_LinesByTypeJsonBuilder.AppendFormat("{0:X6}", line.Color);
                m_LinesByTypeJsonBuilder.Append("\",\"vehicles\":");
                m_LinesByTypeJsonBuilder.Append(line.VehicleCount);
                m_LinesByTypeJsonBuilder.Append(",\"passengers\":");
                m_LinesByTypeJsonBuilder.Append(line.CurrentPassengers);
                m_LinesByTypeJsonBuilder.Append(",\"waitingPassengers\":");
                m_LinesByTypeJsonBuilder.Append(line.WaitingPassengers);
                m_LinesByTypeJsonBuilder.Append(",\"capacity\":");
                m_LinesByTypeJsonBuilder.Append(line.Capacity);
                m_LinesByTypeJsonBuilder.Append(",\"occupancy\":");
                m_LinesByTypeJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", line.OccupancyPercent);
                m_LinesByTypeJsonBuilder.Append(",\"maxOccupancy24h\":");
                m_LinesByTypeJsonBuilder.Append(line.MaxOccupancy24h);
                m_LinesByTypeJsonBuilder.Append(",\"stops\":");
                m_LinesByTypeJsonBuilder.Append(line.StopCount);
                m_LinesByTypeJsonBuilder.Append(",\"passengerTrend\":");
                m_LinesByTypeJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", line.PassengerTrend);
                m_LinesByTypeJsonBuilder.Append(",\"oneHourTrend\":");
                m_LinesByTypeJsonBuilder.AppendFormat(CultureInfo.InvariantCulture, "{0:F1}", line.OneHourTrend);

                // V400.32: Depot zone assignment
                m_LinesByTypeJsonBuilder.Append(",\"depotZoneId\":");
                m_LinesByTypeJsonBuilder.Append(line.AssignedDepotZoneId);

                // V400.56: Per-line depot zone enabled flag
                m_LinesByTypeJsonBuilder.Append(",\"depotZoneEnabled\":");
                m_LinesByTypeJsonBuilder.Append(line.IsDepotZoneEnabled ? "true" : "false");

                // History array
                m_LinesByTypeJsonBuilder.Append(",");
                AppendHistoryArray(m_LinesByTypeJsonBuilder, "history", line.PassengerHistory);
                m_LinesByTypeJsonBuilder.Append(",");

                // V398.8: Mini history array (60-minute, 5-min intervals)
                AppendHistoryArray(m_LinesByTypeJsonBuilder, "miniHistory", line.MiniHistory);
                m_LinesByTypeJsonBuilder.Append(",");

                // V399.11: Waiting passengers mini history array
                AppendHistoryArray(m_LinesByTypeJsonBuilder, "waitingMiniHistory", line.WaitingMiniHistory);

                m_LinesByTypeJsonBuilder.Append('}');
            }

            m_LinesByTypeJsonBuilder.Append(']');

            var result = m_LinesByTypeJsonBuilder.ToString();
            m_CachedLinesJson[typeId] = result;
            return result;
        }

        /// <summary>
        /// V399.11: Set custom line number for TTE display
        /// </summary>
        private bool SetLineNumber(int entityIndex, string customNumber)
        {
            try
            {
                // V451.1 (Polish B-9b, Bulldoze-Race-Klasse V442.94): Entity ueber die LIVE-Query aufloesen
                // (FindLineEntityByIndex — V400.95-Muster der Depot-Zonen-Setter dieser Datei) statt ueber den bis
                // zu 3 s alten m_LineDataCache (GetAllLines). SetCustomLineNumber ruft AddComponentData; auf einer
                // zwischenzeitlich geloeschten Linie ist das im Player-Build ein Write in einen freien/recycelten
                // Chunk-Slot (Entities-Decomp: AddComponentData = Exists-geschuetztes AddComponent + UNGESCHUETZTES
                // SetComponentData, EntityManager.cs:1720-1729 / EntityDataAccess.cs:748-757 /
                // EntityComponentStore.cs:1734-1741 — GetEntityInChunk ohne Versionspruefung). Fuer existierende
                // Linien dieselbe Menge: jeder Panel-Index stammt aus dem Cache, der eine Teilmenge der
                // TransportLine-Query ist; eine geloeschte Linie liefert jetzt false statt des Fremdzugriffs.
                Entity lineEntity = FindLineEntityByIndex(entityIndex);
                if (lineEntity == Entity.Null)
                    return false;
                m_TransitOperationsSystem.SetCustomLineNumber(lineEntity, customNumber);
                // V418.67: Invalidate cache to ensure UI refresh
                m_CachedLinesHash.Clear();
                return true;
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[UISystem.Transit] V399.11: SetLineNumber failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// V399.11: Set line name via game's NameSystem
        /// </summary>
        private bool SetLineName(int entityIndex, string newName)
        {
            try
            {
                // V451.1 (Polish B-9b): Live-Query statt Cache — Begruendung s. SetLineNumber (NameSystem.SetCustomName
                // schreibt ebenfalls auf die Entity; eine geloeschte Linie liefert jetzt false).
                Entity lineEntity = FindLineEntityByIndex(entityIndex);
                if (lineEntity == Entity.Null)
                    return false;
                bool success = m_TransitOperationsSystem.SetLineName(lineEntity, newName);
                if (success)
                {
                    // V418.67: Invalidate cache to ensure UI refresh
                    m_CachedLinesHash.Clear();
                }
                return success;
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[UISystem.Transit] V399.11: SetLineName failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// V418.75: RFC 8259 compliant JSON string escaping.
        /// Escapes all required characters: quotation mark, reverse solidus,
        /// and ALL control characters (U+0000 through U+001F).
        /// V446.0 (Audit K4/K15): Kern ist AppendJsonEscaped (schreibt direkt in den Ziel-Builder — vorher ein
        /// StringBuilder + ToString je Linie und Zone bei jedem Rebuild); dieser string-Wrapper bleibt fuer die
        /// beiden Aufrufer in UISystem.IntersectionOverviewBindings, Ergebnis identisch.
        /// </summary>
        private string EscapeJson(string input)
        {
            if (string.IsNullOrEmpty(input))
                return "";

            var sb = new StringBuilder(input.Length + 8);
            AppendJsonEscaped(sb, input);
            return sb.ToString();
        }

        /// <summary>
        /// V446.0: FORMEL-QUELLE des JSON-Escapings (RFC 8259, s. EscapeJson) — haengt den escapten Text an sb an,
        /// ohne Zwischen-Allokation. null/leer = nichts anhaengen (EscapeJson lieferte dafuer "").
        /// </summary>
        private static void AppendJsonEscaped(StringBuilder sb, string input)
        {
            if (string.IsNullOrEmpty(input))
                return;

            foreach (char c in input)
            {
                switch (c)
                {
                    // Required escapes per RFC 8259
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    // Named escape sequences for common control characters
                    case '\n': sb.Append("\\n"); break;  // U+000A Line Feed
                    case '\r': sb.Append("\\r"); break;  // U+000D Carriage Return
                    case '\t': sb.Append("\\t"); break;  // U+0009 Tab
                    case '\b': sb.Append("\\b"); break;  // U+0008 Backspace
                    case '\f': sb.Append("\\f"); break;  // U+000C Form Feed
                    default:
                        // Unicode escape for other control characters (U+0000-U+001F)
                        if (c < 0x20)
                            sb.AppendFormat("\\u{0:X4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
        }

        // =========================================================================
        // V400.95: HELPER METHODS
        // =========================================================================

        /// <summary>
        /// V400.95: Finds a transport line entity by its index.
        /// Uses cached query to avoid memory leaks.
        /// </summary>
        /// <param name="entityIndex">The Entity.Index to search for</param>
        /// <returns>The matching Entity, or Entity.Null if not found</returns>
        private Entity FindLineEntityByIndex(int entityIndex)
        {
            using var entities = m_TransportLineQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
            foreach (var e in entities)
            {
                if (e.Index == entityIndex)
                    return e;
            }
            return Entity.Null;
        }

        // =========================================================================
        // V400.32: DEPOT ZONE ASSIGNMENT METHODS
        // =========================================================================

        /// <summary>
        /// Gets the assigned depot zone ID for a transport line.
        /// Returns 0 if no zone assigned.
        /// V400.95: Refactored to use cached query via FindLineEntityByIndex.
        /// </summary>
        private int GetLineDepotZoneId(int entityIndex)
        {
            try
            {
                Entity foundEntity = FindLineEntityByIndex(entityIndex);
                if (foundEntity == Entity.Null)
                    return 0;

                if (EntityManager.HasComponent<LineDepotZoneAssignment>(foundEntity))
                {
                    var assignment = EntityManager.GetComponentData<LineDepotZoneAssignment>(foundEntity);
                    return assignment.m_AssignedZoneId;
                }

                return 0;
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[UISystem.Transit] V400.95: GetLineDepotZoneId failed: {ex.Message}");
                return 0;
            }
        }

        /// <summary>
        /// V400.105: Get transport type string for frontend icon display.
        /// Returns: 'bus', 'tram', 'metro', 'train', 'ferry', 'airplane', or 'transit' (fallback)
        /// PERFORMANCE: Uses cached TransitLineData from TransitOperationsSystem - NO new queries!
        /// </summary>
        private string GetLineTransportType(int entityIndex)
        {
            try
            {
                // Step 1: Find entity by index (uses cached m_TransportLineQuery)
                Entity foundEntity = FindLineEntityByIndex(entityIndex);
                if (foundEntity == Entity.Null)
                    return "transit";

                // Step 2: Get cached line data from TransitOperationsSystem (NO ECS query!)
                var lineData = m_TransitOperationsSystem?.GetLine(foundEntity);
                if (lineData == null)
                    return "transit";

                // Step 3: Map TransitType enum to frontend string
                return lineData.Type switch
                {
                    TransitType.Bus => "bus",
                    TransitType.Tram => "tram",
                    TransitType.Subway => "metro",
                    TransitType.Train => "train",
                    TransitType.Ship => "ferry",
                    TransitType.Airplane => "airplane",
                    _ => "transit"
                };
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[UISystem.Transit] V400.105: GetLineTransportType failed: {ex.Message}");
                return "transit";
            }
        }

        /// <summary>
        /// Sets the depot zone assignment for a transport line.
        /// zoneId = 0 clears the assignment.
        /// V400.95: Refactored to use cached queries.
        /// V459.1.2 (DZA-2): zoneId &lt;= 0 ("keine Zone") ENTFERNT die LineDepotZoneAssignment-Komponente, statt sie mit ZoneId 0
        /// zurueckzuschreiben. "Nicht zugewiesen" ist damit ein EINZIGER Zustand (Komponente fehlt) — vorher gab es zwei
        /// (fehlt / ZoneId 0), und das Filter-Praedikat von DepotZoneDispatchSystem unterschied sie falsch: der Toggle
        /// "Fuer nicht zugewiesene Linien oeffnen" wirkte nur fuer Linien, die NIE eine Zuweisung hatten.
        /// </summary>
        private bool SetLineDepotZone(int entityIndex, int zoneId)
        {
            try
            {
                Entity foundEntity = FindLineEntityByIndex(entityIndex);
                if (foundEntity == Entity.Null)
                {
                    Mod.LogWarn($"[UISystem.Transit] V400.95: SetLineDepotZone - Line entity not found: {entityIndex}");
                    return false;
                }

                if (zoneId <= 0)
                {
                    // V459.1.2: Zuweisung aufheben = Komponente entfernen (die Linie hat danach gar keinen Zustand mehr)
                    if (EntityManager.HasComponent<LineDepotZoneAssignment>(foundEntity))
                        EntityManager.RemoveComponent<LineDepotZoneAssignment>(foundEntity);
                    zoneId = 0; // negative Eingaben als "keine Zone" normalisieren (Cache/UI kennen nur 0 oder >0)
                }
                else
                {
                    // Ensure component exists
                    if (!EntityManager.HasComponent<LineDepotZoneAssignment>(foundEntity))
                    {
                        EntityManager.AddComponent<LineDepotZoneAssignment>(foundEntity);
                    }

                    // V401.6 FIX: Factory Method verwenden - setzt m_IsEnabled = true!
                    var assignment = LineDepotZoneAssignment.CreateAssigned(zoneId);

                    // V400.95: Use cached DepotZoneData query instead of CreateEntityQuery
                    using var zoneEntities = m_DepotZoneDataQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
                    foreach (var ze in zoneEntities)
                    {
                        var zoneData = EntityManager.GetComponentData<DepotZoneData>(ze);
                        if (zoneData.m_ZoneId == zoneId)
                        {
                            assignment.m_CachedZoneEntity = ze;
                            break;
                        }
                    }

                    EntityManager.SetComponentData(foundEntity, assignment);
                }

                // V418.67: Update TransitOperationsSystem cache immediately to avoid 3s stale window
                m_TransitOperationsSystem.UpdateLineDepotZoneInCache(foundEntity, zoneId, true);
                // V418.67: Invalidate lines cache to ensure UI refresh
                m_CachedLinesHash.Clear();
                m_AvailableDepotZonesBinding?.Update();  // V401.45: Sofortiges UI-Update für lineCount
                Mod.LogInfo($"[UISystem.Transit] V400.95: Set depot zone {zoneId} for line entity {entityIndex}{(zoneId == 0 ? " (assignment component removed)" : "")}"); // V442.41: User-Aktion mit Persistenz = INFO
                return true;
            }
            catch (Exception ex)
            {
                Mod.LogError($"[UISystem.Transit] V400.95: SetLineDepotZone failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// V400.56: Sets the per-line depot zone enabled state.
        /// Toggles whether this line's zone restriction is active.
        /// V400.95: Refactored to use cached query via FindLineEntityByIndex.
        /// </summary>
        private bool SetLineDepotZoneEnabled(int entityIndex, bool enabled)
        {
            try
            {
                Entity foundEntity = FindLineEntityByIndex(entityIndex);
                if (foundEntity == Entity.Null)
                {
                    Mod.LogWarn($"[UISystem.Transit] V400.95: SetLineDepotZoneEnabled - Line entity not found: {entityIndex}");
                    return false;
                }

                if (!EntityManager.HasComponent<LineDepotZoneAssignment>(foundEntity))
                {
                    Mod.LogWarn($"[UISystem.Transit] V400.95: SetLineDepotZoneEnabled - No assignment for entity: {entityIndex}");
                    return false;
                }

                var assignment = EntityManager.GetComponentData<LineDepotZoneAssignment>(foundEntity);
                assignment.SetEnabled(enabled);
                EntityManager.SetComponentData(foundEntity, assignment);
                // V418.67: Update TransitOperationsSystem cache immediately to avoid 3s stale window
                m_TransitOperationsSystem.UpdateLineDepotZoneInCache(foundEntity, assignment.m_AssignedZoneId, enabled);
                // V418.67: Invalidate lines cache to ensure UI refresh
                m_CachedLinesHash.Clear();
                m_AvailableDepotZonesBinding?.Update();  // V401.45: Sofortiges UI-Update für lineCount

                Mod.LogInfo($"[UISystem.Transit] V400.95: Line {entityIndex} depot zone enabled={enabled}"); // V442.41: User-Aktion mit Persistenz = INFO
                return true;
            }
            catch (Exception ex)
            {
                Mod.LogError($"[UISystem.Transit] V400.95: SetLineDepotZoneEnabled failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// V400.43: Gets available depot zones for dropdown.
        /// Reads from DepotZoneData (EIGENSTAENDIG — kein TCZ-Bezug!).
        /// Returns JSON: [{"id":1,"name":"Zone 1","color":"#3B82F6","active":true},...]
        /// </summary>
        private string GetAvailableDepotZonesJson()
        {
            m_DepotZonesJsonBuilder.Clear();
            m_DepotZonesJsonBuilder.Append('[');

            try
            {
                // V401.27: Ensure cache is valid BEFORE reading (UI might run before DispatchSystem)
                m_DepotZoneSystem?.EnsureZoneDepotCacheValid();

                // V400.97-fix: Build line count map ONCE (O(lines) statt O(zones × lines))
                var lineCountByZone = BuildLineCountMap();

                // V400.94: using für automatisches Dispose (auch bei Exception)
                using var entities = m_DepotZoneDataQuery.ToEntityArray(Unity.Collections.Allocator.Temp);

                bool first = true;
                foreach (var entity in entities)
                {
                    var zoneData = EntityManager.GetComponentData<DepotZoneData>(entity);
                    // V401.27: Use cached depot count with fallback
                    int depotCount = 0;
                    if (m_DepotZoneSystem != null)
                    {
                        if (m_DepotZoneSystem.TryGetCachedDepotsInZone(zoneData.m_ZoneId, out var cachedDepots) && cachedDepots.IsCreated)
                        {
                            depotCount = cachedDepots.Length;
                        }
                        else
                        {
                            // V401.27: Fallback to full calculation if cache miss (should rarely happen)
                            depotCount = m_DepotZoneSystem.CountDepotsInZone(entity);
                        }
                    }
                    if (!first) m_DepotZonesJsonBuilder.Append(',');
                    first = false;

                    // Extract color as hex (V446.0: direkt per AppendFormat("X2") in den Builder, s. unten)
                    uint c = zoneData.m_Color;
                    byte r = (byte)((c >> 24) & 0xFF);
                    byte g = (byte)((c >> 16) & 0xFF);
                    byte b = (byte)((c >> 8) & 0xFF);

                    string zoneName = zoneData.m_ZoneName.ToString();
                    if (string.IsNullOrEmpty(zoneName))
                        zoneName = $"{LocalisationUtils.GetActiveString("DepotZoneFallbackName")} {zoneData.m_ZoneId}";

                    // V400.97-fix: Lookup from pre-built map (O(1))
                    lineCountByZone.TryGetValue(zoneData.m_ZoneId, out int lineCount);

                    // V401.46/V401.53b: Get vehicle stats for this zone (GC-free)
                    // V459.1.4 (DZA-4): activeVehicles bleibt die Depot-Sicht; onLine/returning/otherVehicles schluesseln sie auf
                    // (activeVehicles == onLineVehicles + returningVehicles + otherVehicles, per Konstruktion im Backend)
                    int activeVehicles = 0;
                    int maxVehicles = 0;
                    int onLineVehicles = 0;
                    int returningVehicles = 0;
                    int otherVehicles = 0;
                    if (m_DepotZoneSystem != null)
                    {
                        var stats = m_DepotZoneSystem.GetZoneVehicleStats(zoneData.m_ZoneId);
                        activeVehicles = stats.active;
                        maxVehicles = stats.max;
                        onLineVehicles = stats.onLines;
                        returningVehicles = stats.returning;
                        otherVehicles = stats.other;
                    }

                    // V446.0 (Audit K4): Append-Ketten statt String-Interpolation (vorher ~10 String-Allokationen je
                    // Zone und Rebuild, inkl. colorHex + EscapeJson-Zwischenstring; Muster der uebrigen Builder dieser
                    // Datei). Ausgabe byte-identisch. Hex-Farbe via AppendFormat("X2") = kulturunabhaengig.
                    m_DepotZonesJsonBuilder.Append("{\"id\":");
                    m_DepotZonesJsonBuilder.Append(zoneData.m_ZoneId);
                    m_DepotZonesJsonBuilder.Append(",\"name\":\"");
                    AppendJsonEscaped(m_DepotZonesJsonBuilder, zoneName);
                    m_DepotZonesJsonBuilder.Append("\",\"color\":\"#");
                    m_DepotZonesJsonBuilder.AppendFormat("{0:X2}{1:X2}{2:X2}", r, g, b);
                    m_DepotZonesJsonBuilder.Append("\",\"active\":");
                    m_DepotZonesJsonBuilder.Append(zoneData.m_IsActive ? "true" : "false");
                    m_DepotZonesJsonBuilder.Append(",\"depotCount\":");
                    m_DepotZonesJsonBuilder.Append(depotCount);
                    m_DepotZonesJsonBuilder.Append(",\"lineCount\":");
                    m_DepotZonesJsonBuilder.Append(lineCount);
                    m_DepotZonesJsonBuilder.Append(",\"activeVehicles\":");
                    m_DepotZonesJsonBuilder.Append(activeVehicles);
                    m_DepotZonesJsonBuilder.Append(",\"maxVehicles\":");
                    m_DepotZonesJsonBuilder.Append(maxVehicles);
                    m_DepotZonesJsonBuilder.Append(",\"onLineVehicles\":");      // V459.1.4 (DZA-4)
                    m_DepotZonesJsonBuilder.Append(onLineVehicles);
                    m_DepotZonesJsonBuilder.Append(",\"returningVehicles\":");   // V459.1.4 (DZA-4)
                    m_DepotZonesJsonBuilder.Append(returningVehicles);
                    m_DepotZonesJsonBuilder.Append(",\"otherVehicles\":");       // V459.1.4 (DZA-4)
                    m_DepotZonesJsonBuilder.Append(otherVehicles);

                    // V401.53b: Activity history as JSON array (GC-free via StringBuilder)
                    m_DepotZonesJsonBuilder.Append(",\"activityHistory\":[");
                    m_DepotZoneSystem?.WriteZoneActivityHistoryTo(zoneData.m_ZoneId, m_DepotZonesJsonBuilder);
                    m_DepotZonesJsonBuilder.Append("],\"allowUnrestrictedLines\":");
                    m_DepotZonesJsonBuilder.Append(zoneData.m_AllowUnrestrictedLines ? "true" : "false");
                    m_DepotZonesJsonBuilder.Append('}');
                }
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[UISystem.Transit] V400.43: GetAvailableDepotZonesJson failed: {ex.Message}");
            }

            m_DepotZonesJsonBuilder.Append(']');
            return m_DepotZonesJsonBuilder.ToString();
        }

        /// <summary>
        /// V400.97-fix: Build a map of zoneId → lineCount in a single pass.
        /// V401.56: Reuses m_LineCountMap dictionary to avoid GC allocation.
        /// </summary>
        private Dictionary<int, int> BuildLineCountMap()
        {
            m_LineCountMap.Clear();  // V401.56: Reuse instead of new - keeps capacity, avoids GC
            try
            {
                using var entities = m_TransportLineQuery.ToEntityArray(Unity.Collections.Allocator.Temp);
                foreach (var e in entities)
                {
                    if (EntityManager.HasComponent<LineDepotZoneAssignment>(e))
                    {
                        var assignment = EntityManager.GetComponentData<LineDepotZoneAssignment>(e);
                        if (assignment.m_IsEnabled && assignment.m_AssignedZoneId > 0)
                        {
                            m_LineCountMap.TryGetValue(assignment.m_AssignedZoneId, out int count);
                            m_LineCountMap[assignment.m_AssignedZoneId] = count + 1;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Mod.LogWarn($"[UISystem.Transit] V400.97-fix: BuildLineCountMap failed: {ex.Message}");
            }
            return m_LineCountMap;
        }

        /// <summary>
        /// V400.43: Manually refresh the available depot zones binding.
        /// Called from UISystem.DepotZoneBindings after Create/Delete/Rename/Color/Active changes.
        /// </summary>
        internal void RefreshAvailableDepotZones()
        {
            m_AvailableDepotZonesBinding?.Update();
        }

        // ──────────────────────────────────────────────────────────────────
        // V445.2: Service Tile Click — Vanilla-Baumenue oeffnen
        // ──────────────────────────────────────────────────────────────────

        // Cached ToolbarUISystem + Reflection (einmal aufloesen, dann dauerhaft)
        private ToolbarUISystem m_ToolbarUISystem;
        private PrefabSystem m_PrefabSystemRef;
        private MethodInfo m_SelectAssetMenuMethod;
        private MethodInfo m_SelectAssetCategoryMethod; // V445.3d: fuer Unter-Kategorien (Maintenance)
        private bool m_ServiceMenuInitialized;
        private Entity m_MaintenanceCategoryEntity;     // V445.3d: gecachte Kategorie-Entity
        private bool m_MaintenanceCategorySearched;

        /// <summary>
        /// V445.2: Service-Typ-String auf UIAssetMenuPrefab-Namen abbilden.
        /// CS2 organisiert Gebaeude in Toolbar-Gruppen, die UIAssetMenuPrefab-Entities enthalten.
        /// Jeder Toolbar-Eintrag ist ein Unity-Prefab mit fest definiertem Namen.
        /// Die Zuordnung wurde anhand der CS2-Toolbar-Hierarchie ermittelt
        /// (Decomp ToolbarUISystem.cs:267-315 — BindToolbarGroups/ProcessToolbarBinding
        /// schreibt prefab.name als "name" fuer jedes ToolbarItem).
        ///
        /// HINWEIS: Die exakten Prefab-Namen sind Asset-definiert, nicht Code-definiert.
        /// Falls ein Name nicht passt, loggt HandleOpenServiceBuildMenu alle verfuegbaren
        /// Menues und die Zuordnung kann ohne Code-Aenderung angepasst werden.
        /// </summary>
        // V445.2b: Prefab-Namen per Ingame-Diagnostik BELEGT (LogAvailableMenuNames, 2026-10-09).
        // Rettung + Bestattung teilen sich EIN Menue ("Health & Deathcare").
        // Polizei heisst "Police & Administration", nicht "Police Stations".
        private static readonly Dictionary<string, string[]> ServiceMenuNameCandidates = new Dictionary<string, string[]>
        {
            { "ambulance",   new[] { "Health & Deathcare" } },
            { "police",      new[] { "Police & Administration" } },
            { "fire",        new[] { "Fire & Rescue" } },
            { "garbage",     new[] { "Garbage Management" } },
            { "maintenance", new[] { "Roads" } },
            { "post",        new[] { "Communications" } },
            { "hearse",      new[] { "Health & Deathcare" } },
        };

        /// <summary>
        /// V445.2: Lazy-Init fuer ToolbarUISystem + SelectAssetMenu-Reflection.
        /// Wird beim ersten Klick aufgerufen, NICHT beim Systemstart (kein Overhead fuer
        /// User, die nie klicken; Reihenfolge-Sicherheit — alle Systeme sind garantiert da).
        /// </summary>
        private bool EnsureServiceMenuInit()
        {
            if (m_ServiceMenuInitialized) return m_SelectAssetMenuMethod != null;

            m_ServiceMenuInitialized = true;
            try
            {
                m_ToolbarUISystem = World.GetExistingSystemManaged<ToolbarUISystem>();
                m_PrefabSystemRef = World.GetExistingSystemManaged<PrefabSystem>();

                if (m_ToolbarUISystem == null)
                {
                    Mod.LogWarn("[V445.2] ToolbarUISystem not found — service tile click disabled");
                    return false;
                }

                // SelectAssetMenu ist private — Reflection ist der einzige Zugang fuer Mods
                // (Decomp ToolbarUISystem.cs:753, Binding :171)
                m_SelectAssetMenuMethod = typeof(ToolbarUISystem).GetMethod(
                    "SelectAssetMenu",
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new[] { typeof(Entity) },
                    null
                );

                if (m_SelectAssetMenuMethod == null)
                {
                    Mod.LogWarn("[V445.2] SelectAssetMenu method not found via Reflection — service tile click disabled");
                    return false;
                }

                // V445.3d: SelectAssetCategory fuer Unter-Kategorien (z.B. Maintenance unter Roads)
                // (Decomp ToolbarUISystem.cs:784)
                m_SelectAssetCategoryMethod = typeof(ToolbarUISystem).GetMethod(
                    "SelectAssetCategory",
                    BindingFlags.NonPublic | BindingFlags.Instance,
                    null,
                    new[] { typeof(Entity) },
                    null
                );

                Mod.LogDebug($"[V445.2] Service build menu init OK (category method: {m_SelectAssetCategoryMethod != null})");
                return true;
            }
            catch (Exception ex)
            {
                Mod.LogError($"[V445.2] Service build menu init failed: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// V445.2: Sucht die UIAssetMenuPrefab-Entity fuer einen gegebenen Prefab-Namen.
        /// Iteriert alle Entities mit UIAssetMenuData und vergleicht den Prefab-Namen.
        /// Bei Erstaufruf werden alle verfuegbaren Menues geloggt (Diagnostik).
        /// </summary>
        private Entity FindAssetMenuEntity(string menuName)
        {
            if (m_PrefabSystemRef == null) return Entity.Null;

            // Versuch 1: PrefabID-Lookup (schnell, deterministisch)
            if (m_PrefabSystemRef.TryGetPrefab(new PrefabID("UIAssetMenuPrefab", menuName), out var prefab))
            {
                return m_PrefabSystemRef.GetEntity(prefab);
            }

            return Entity.Null;
        }

        /// <summary>
        /// V445.2: Loggt alle verfuegbaren UIAssetMenuPrefab-Namen (einmalig, Diagnostik).
        /// </summary>
        private bool m_ServiceMenuNamesLogged;
        private void LogAvailableMenuNames()
        {
            if (m_ServiceMenuNamesLogged || m_PrefabSystemRef == null) return;
            m_ServiceMenuNamesLogged = true;

            try
            {
                // V446.0 (Audit K3): using — Query und Array werden auch bei einer Exception freigegeben
                // (vorher manuelles Dispose am Blockende, das eine Exception uebersprang).
                using var query = EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<UIAssetMenuData>(),
                    ComponentType.ReadOnly<PrefabData>());
                using var entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);

                var sb = new StringBuilder("[V445.2] Available UIAssetMenuPrefab names:");
                for (int i = 0; i < entities.Length; i++)
                {
                    if (m_PrefabSystemRef.TryGetPrefab<PrefabBase>(
                            EntityManager.GetComponentData<PrefabData>(entities[i]), out var p))
                    {
                        sb.Append($" [{p.name}]");
                    }
                }
                Mod.LogDebug(sb.ToString());
            }
            catch (Exception ex)
            {
                Mod.LogDebug($"[V445.2] Could not enumerate menu names: {ex.Message}");
            }
        }

        /// <summary>
        /// V445.3d: Sucht eine UIAssetCategory unter einem gegebenen Menue.
        /// Loggt alle Kategorien (Diagnostik) und gibt die erste zurueck,
        /// deren Name einen der Suchbegriffe enthaelt. Ergebnis wird gecacht.
        /// </summary>
        private Entity FindCategoryInMenu(Entity menuEntity, string[] searchTerms)
        {
            try
            {
                // V446.0 (Audit K3): using — Freigabe auch bei Exception (s. LogAvailableMenuNames)
                using var query = EntityManager.CreateEntityQuery(
                    ComponentType.ReadOnly<UIAssetCategoryData>(),
                    ComponentType.ReadOnly<PrefabData>());
                using var entities = query.ToEntityArray(Unity.Collections.Allocator.Temp);

                Entity result = Entity.Null;
                var sb = new StringBuilder("[V445.3d] Categories under menu:");
                for (int i = 0; i < entities.Length; i++)
                {
                    var catData = EntityManager.GetComponentData<UIAssetCategoryData>(entities[i]);
                    if (catData.m_Menu != menuEntity) continue;

                    if (m_PrefabSystemRef.TryGetPrefab<PrefabBase>(
                            EntityManager.GetComponentData<PrefabData>(entities[i]), out var p))
                    {
                        sb.Append($" [{p.name}]");
                        if (result == Entity.Null)
                        {
                            foreach (var term in searchTerms)
                            {
                                if (p.name.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    result = entities[i];
                                    break;
                                }
                            }
                        }
                    }
                }
                Mod.LogDebug(sb.ToString());
                return result;
            }
            catch (Exception ex)
            {
                Mod.LogDebug($"[V445.3d] Category search failed: {ex.Message}");
                return Entity.Null;
            }
        }

        /// <summary>
        /// V445.2: Trigger-Handler fuer Service-Tile-Click.
        /// Schliesst alle TTE-Panels und oeffnet das Vanilla-Baumenue fuer den Service-Typ.
        /// </summary>
        private void HandleOpenServiceBuildMenu(string serviceType)
        {
            try
            {
                if (string.IsNullOrEmpty(serviceType))
                {
                    Mod.LogDebug("[V445.2] openServiceBuildMenu: empty serviceType");
                    return;
                }

                Mod.LogDebug($"[V445.2] openServiceBuildMenu: {serviceType}");

                // 1. Lazy-Init (ToolbarUISystem + Reflection)
                if (!EnsureServiceMenuInit())
                {
                    Mod.LogDebug("[V445.2] Service menu init failed — ignoring click");
                    return;
                }

                // 2. Diagnostik: verfuegbare Menues loggen (einmalig)
                LogAvailableMenuNames();

                // 3. Service-Typ -> Prefab-Name aufloesen (VOR dem Panel-Close!
                //    SetMainPanelState(Hidden) ruft ToolSystem.Disable() → Toolbar resettet
                //    auf ihren vorherigen State. Wenn wir DANACH SelectAssetMenu aufrufen,
                //    kann der Reset unseren Aufruf ueberschreiben. Deswegen: erst Menue finden,
                //    dann SelectAssetMenu, DANN Panels schliessen.)
                if (!ServiceMenuNameCandidates.TryGetValue(serviceType, out var candidates))
                {
                    Mod.LogDebug($"[V445.2] Unknown service type: {serviceType}");
                    return;
                }

                Entity menuEntity = Entity.Null;
                string matchedName = null;
                foreach (var candidateName in candidates)
                {
                    menuEntity = FindAssetMenuEntity(candidateName);
                    if (menuEntity != Entity.Null)
                    {
                        matchedName = candidateName;
                        break;
                    }
                }

                if (menuEntity == Entity.Null)
                {
                    Mod.LogDebug($"[V445.2] No asset menu found for service type '{serviceType}' " +
                                 $"(tried: {string.Join(", ", candidates)})");
                    return;
                }

                // V445.3d: Maintenance-Spezialfall — Depot liegt in einer Unter-Kategorie von "Roads",
                // nicht direkt im Top-Level-Menue. SelectAssetCategory oeffnet die Kategorie direkt.
                // (Decomp ToolbarUISystem.cs:784 — SelectAssetCategory nimmt UIAssetCategoryData-Entity)
                bool openedCategory = false;
                if (serviceType == "maintenance" && m_SelectAssetCategoryMethod != null)
                {
                    if (!m_MaintenanceCategorySearched)
                    {
                        m_MaintenanceCategorySearched = true;
                        m_MaintenanceCategoryEntity = FindCategoryInMenu(
                            menuEntity, new[] { "Maintenance", "Service" });
                    }
                    if (m_MaintenanceCategoryEntity != Entity.Null)
                    {
                        Mod.LogDebug($"[V445.3d] Opening maintenance CATEGORY: entity={m_MaintenanceCategoryEntity.Index}:{m_MaintenanceCategoryEntity.Version}");
                        m_SelectAssetCategoryMethod.Invoke(m_ToolbarUISystem, new object[] { m_MaintenanceCategoryEntity });
                        openedCategory = true;
                    }
                    else
                    {
                        Mod.LogDebug("[V445.3d] Maintenance category not found — falling back to Roads menu");
                    }
                }

                // 5. Vanilla-Baumenue oeffnen via Reflection (Fallback oder Normalfall)
                //    (Decomp ToolbarUISystem.cs:753 — SelectAssetMenu setzt
                //    Toolbar-State, waehlt erste Kategorie + erstes Asset, updatet Bindings)
                // V445.3c: SelectAssetMenu ZUERST, Panel-Close DANACH (Reihenfolge-Fix:
                // SetMainPanelState(Hidden) → ToolSystem.Disable() → Toolbar-Reset → ueberschreibt SelectAssetMenu)
                if (!openedCategory)
                {
                    Mod.LogDebug($"[V445.2] Opening: service='{serviceType}' menu='{matchedName}' entity={menuEntity.Index}:{menuEntity.Version}");
                    m_SelectAssetMenuMethod.Invoke(m_ToolbarUISystem, new object[] { menuEntity });
                }

                // 6. DANACH TTE-Panels schliessen (Menue/Kategorie hat die Toolbar bereits gesetzt,
                //    der ToolSystem.Disable()-Reset kann sie nicht mehr ueberschreiben)
                if (m_MainPanelState != MainPanelState.Hidden)
                    SetMainPanelState(MainPanelState.Hidden);
                if (m_TransitPanelVisible)
                    SetTransitPanelVisible(false);
                if (m_TrafficRulesPanelVisible)
                    m_TrafficRulesPanelVisible = false;
            }
            catch (Exception ex)
            {
                Mod.LogError($"[V445.2] Failed to open service build menu for '{serviceType}': {ex.Message}");
            }
        }
    }
}
