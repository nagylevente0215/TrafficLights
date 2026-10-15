// V442.55: Simulationseinstellungen UI Bindings (partial) — 4 Pathfinding-Kosten-Slider + V443.48 Extra Clear Time.
// Muster: UISystem.FlowRiversBindings.cs (N23/N24-Konvention, event-getrieben).
// WICHTIG: GetterValueBinding pusht NICHT automatisch — AddBinding + Feld + manuelles .Update().
// Zustands-Pushes event-getrieben (direkt im Trigger-Handler), NICHT sim-frame-gethrottlet (Pause!).
using C2VM.TrafficToolEssentials.Components;
using Colossal.UI.Binding;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem
{
    // V442.55: Sim-Settings State-Binding — static damit Settings-Setter (Options-Menue)
    // darueber pushen kann (1:1 Sync Panel <-> Options, Muster m_FlowRiversStateBinding).
    internal static GetterValueBinding<string> m_SimSettingsStateBinding;
    // V444.1: Eigenes Binding fuer Traffic Rules Panel (jedes Panel sein eigenes — TTE-Konvention)
    internal static GetterValueBinding<string> m_TrafficRulesStateBinding;

    private void AddSimSettingsBindings()
    {
        m_SimSettingsStateBinding = new GetterValueBinding<string>("C2VM.TLE", "tle.simSettingsState", GetSimSettingsStateJson);
        AddBinding(m_SimSettingsStateBinding);
        // V444.1: Eigenes Binding fuer Traffic Rules — nutzt dieselbe Getter-Funktion
        m_TrafficRulesStateBinding = new GetterValueBinding<string>("C2VM.TLE", "tle.trafficRulesState", GetSimSettingsStateJson);
        AddBinding(m_TrafficRulesStateBinding);

        // V426.92-Muster: beim Sichtbar-Werden einmal erzwungen pushen (async-Trigger-Race beim Mount).
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setSimSettingsPanelVisible", (visible) =>
        {
            if (visible)
            {
                m_SimSettingsStateBinding?.Update();
            }
        }));

        // V444.1 HOCH-1 Fix: Traffic Rules Panel Visibility — via CallBinding (Ampelsteuerungs-Pattern).
        // engine.call('C2VM.TLE.SetTrafficRulesPanelVisible', true/false) vom Frontend.
        AddBinding(new CallBinding<bool, bool>("C2VM.TLE", "SetTrafficRulesPanelVisible", (visible) =>
        {
            m_TrafficRulesPanelVisible = visible;
            if (visible)
            {
                m_SimSettingsStateBinding?.Update();
                m_TrafficRulesStateBinding?.Update();
            }
            return visible;
        }));

        // V442.55: 4 Slider-Trigger — jeder setzt den Wert via Settings-Property-Setter
        // (der ruft TryApplyPathfindCosts fuer Live-Update auf), persistiert mit ApplyAndSave
        // (nur on-release, NICHT im Drag-Pfad — Frontend sendet Trigger einmalig bei Mouse-Up),
        // und pusht den State ans Panel.
        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setSimCrosswalkCost", (value) =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_UnsafeCrosswalkCostScaleOption = System.Math.Clamp(value, 0, 500);
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setSimUturnCost", (value) =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_UnsafeUTurnCostScaleOption = System.Math.Clamp(value, 0, 500);
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setSimTurningCost", (value) =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_TurningCostScaleOption = System.Math.Clamp(value, 0, 500);
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setSimLaneCrossCost", (value) =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_LaneCrossCostScaleOption = System.Math.Clamp(value, 0, 500);
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        // V443.48: Extra Clear Time — Checkbox + Slider Trigger (SimSettings-Panel + Mod-Options 1:1 Sync).
        // Checkbox schaltet das Feature ein/aus, Slider bestimmt die Extra-Ticks (0-5, Default 0 = Vanilla-Gelb).
        // SafeStop greift waehrend des gesamten Ending-States (PTLS:1089-1094 state-basiert).
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setExtraClearTimeEnabled", (value) =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_ExtraClearTimeEnabledOption = value;
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setExtraClearTimeTicks", (value) =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_ExtraClearTimeTicksOption = System.Math.Clamp(value, 0, 5);
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        // V442.55: Reset aller 4 Slider auf Default (100 = Vanilla).
        // V443.48: + Extra Clear Time auf Default (deaktiviert, 0 Ticks).
        // Ein Trigger, ein ApplyAndSave — sauber und atomisch.
        AddBinding(new TriggerBinding("C2VM.TLE", "tle.resetSimSettings", () =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_UnsafeCrosswalkCostScaleOption = 100;
                Mod.m_Settings.m_UnsafeUTurnCostScaleOption = 100;
                Mod.m_Settings.m_TurningCostScaleOption = 100;
                Mod.m_Settings.m_LaneCrossCostScaleOption = 100;
                Mod.m_Settings.m_ExtraClearTimeEnabledOption = false;
                Mod.m_Settings.m_ExtraClearTimeTicksOption = 0;
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));

        // V444.1/V444.2: Service Time Windows — CallBinding (Ampelsteuerungs-Pattern).
        // Frontend: engine.call('C2VM.TLE.CallSetServiceTimeWindow', JSON.stringify({field, value}))
        // V444.2: Schreibt auf die ECS Manager-Entity (pro Savegame), NICHT mehr in Settings (.coc).
        AddBinding(new CallBinding<string, string>("C2VM.TLE", "CallSetServiceTimeWindow", (json) =>
        {
            if (m_ServiceTimeWindowSystem == null || string.IsNullOrEmpty(json)) return "";
            // V444.1: JsonConvert-Parse (Ampelsteuerungs-Muster CallMainPanelUpdateOption).
            // User-Klick-Pfad, kein Hot Path — managed Allokation akzeptabel.
            string field;
            int value;
            try
            {
                var obj = Newtonsoft.Json.Linq.JObject.Parse(json);
                field = obj.Value<string>("field");
                value = obj.Value<int>("value");
            }
            catch { return ""; }
            if (string.IsNullOrEmpty(field)) return "";
            // V444.2: Read-Modify-Write auf der Manager-Entity (GetConfig/SetConfig).
            var config = m_ServiceTimeWindowSystem.GetConfig();
            switch (field)
            {
                case "garbageMode": config.m_GarbageMode = (byte)System.Math.Clamp(value, 0, 2); break;
                case "garbageFrom": config.m_GarbageFromHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "garbageTo": config.m_GarbageToHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "postMode": config.m_PostMode = (byte)System.Math.Clamp(value, 0, 2); break;
                case "postFrom": config.m_PostFromHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "postTo": config.m_PostToHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "maintenanceMode": config.m_MaintenanceMode = (byte)System.Math.Clamp(value, 0, 2); break;
                case "maintenanceFrom": config.m_MaintenanceFromHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "maintenanceTo": config.m_MaintenanceToHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "policePatrolMode": config.m_PolicePatrolMode = (byte)System.Math.Clamp(value, 0, 2); break;
                case "policePatrolFrom": config.m_PolicePatrolFromHour = (byte)System.Math.Clamp(value, 0, 23); break;
                case "policePatrolTo": config.m_PolicePatrolToHour = (byte)System.Math.Clamp(value, 0, 23); break;
            }
            m_ServiceTimeWindowSystem.SetConfig(config);
            // V444.12: Kein sofortiger Push — Counter auf Trigger-Wert setzen, naechster
            // OnUpdate-Frame pusht (max 16ms Verzoegerung). Verhindert JSON-Spam bei
            // schnellem Klicken (10 Klicks = 10 volle JSON-Rebuilds + React Re-Renders).
            m_TrafficRulesLiveCounter = 60;
            return "";
        }));

        // V444.6: Buffer-Slider — Puffer-Vorlaufzeit vor Rush (0-60 Minuten, 10er-Schritte im Frontend; V444.14
        // Kommentarkorrektur, Audit N-6: index.tsx calcBufFromX rundet auf Math.round(pct * 6) * 10).
        // Schreibt auf die TrafficDensityProfile-Komponente (Manager-Entity, pro Savegame).
        // Pattern: CallBinding<int,int> (Ampelsteuerungs-Muster), Read-Modify-Write.
        // V444.14 (Audit N-11): SCHREIBpfad -> allowCreate:true (Klick vor dem ersten Sim-Tick darf nicht verloren gehen).
        AddBinding(new CallBinding<int, int>("C2VM.TLE", "CallSetTrafficRulesBuffer", (value) =>
        {
            if (m_ServiceTimeWindowSystem == null) return 0;
            var entity = m_ServiceTimeWindowSystem.GetManagerEntity(allowCreate: true);
            var em = m_ServiceTimeWindowSystem.World.EntityManager;
            if (entity == Unity.Entities.Entity.Null || !em.HasComponent<TrafficDensityProfile>(entity)) return 0;
            var prof = em.GetComponentData<TrafficDensityProfile>(entity);
            prof.m_BufferMinutes = (byte)System.Math.Clamp(value, 0, 60);
            em.SetComponentData(entity, prof);
            // V444.12: Deferred Push (s. CallSetServiceTimeWindow-Kommentar)
            m_TrafficRulesLiveCounter = 60;
            return prof.m_BufferMinutes;
        }));
    }

    /// <summary>
    /// V442.55: JSON-State fuer das Simulationseinstellungen-Panel.
    /// V444.2: STW-Felder (Mode/From/To) kommen jetzt von der ECS Manager-Entity
    /// (pro Savegame), Pathfinding-Kosten + Extra Clear Time bleiben in Settings (.coc).
    /// V442.56: conflictMods-Feld fuer Runtime-Mod-Detection (null = kein Konflikt,
    /// sonst kommagetrennte Namen). Frontend zeigt bei nicht-leerem Wert ein Warn-Banner.
    /// V442.61: disabled-Feld — true wenn TTE komplett deaktiviert (Frontend graut Slider aus).
    /// V443.48: extraClearTimeEnabled/extraClearTimeTicks — Kreuzungsraeumzeit (Checkbox+Slider).
    /// V444.4: gWait/pWait/mWait/ppWait = seit V444.12 geschaetzte ausstehende FAHRTEN (PendingTrips, Mengen- bzw.
    ///         Verhaeltnis-Modell) — nicht mehr der rohe Request-Count (V444.14 Kommentarkorrektur, Audit N-6);
    ///         sparkAll + sparkG/sparkP/sparkM/sparkPP = 24-Int-Arrays (Ring-Buffer, 1 Slot = 1h, gleiche Groesse).
    /// </summary>
    private string GetSimSettingsStateJson()
    {
        if (Mod.m_Settings == null) return "{}";
        var s = Mod.m_Settings;
        // V443.48: isDefault beruecksichtigt Extra Clear Time (Default: deaktiviert)
        var isDefault = s.m_UnsafeCrosswalkCostScale == 100
                     && s.m_UnsafeUTurnCostScale == 100
                     && s.m_TurningCostScale == 100
                     && s.m_LaneCrossCostScale == 100
                     && !s.m_ExtraClearTimeEnabled;

        // V442.56: Mod-Konflikt-Info aus PathfindCostModifierSystem lesen.
        // Voll qualifizierter Typname, weil diese partial-Datei kein using auf .Systems hat
        // (CLAUDE.md: System-Referenzen in Haupt-.cs; hier nur Inline-Zugriff im try/catch).
        string conflictJson = "null";
        bool disabled = false;
        try
        {
            var costSystem = World.GetExistingSystemManaged<C2VM.TrafficToolEssentials.Systems.PathfindCostModifierSystem>();
            disabled = costSystem?.IsDisabled ?? false; // V442.61
            var names = costSystem?.ConflictModNames;
            if (names != null)
                conflictJson = $"\"{names.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
        }
        catch { /* defensiv — UI-State darf nie crashen */ }

        // V442.60 K3: Defense-in-depth Clamp — bei korrupter .coc oder Fremd-Deserialisierer
        // koennten Backing-Fields ausserhalb [0,500] liegen; Frontend-Slider sonst kaputt.
        int cw = System.Math.Clamp(s.m_UnsafeCrosswalkCostScale, 0, 500);
        int ut = System.Math.Clamp(s.m_UnsafeUTurnCostScale, 0, 500);
        int turn = System.Math.Clamp(s.m_TurningCostScale, 0, 500);
        int lc = System.Math.Clamp(s.m_LaneCrossCostScale, 0, 500);

        // V443.48: Extra Clear Time Felder im JSON (Checkbox + Slider-Wert)
        bool ectEnabled = s.m_ExtraClearTimeEnabled;
        int ectTicks = System.Math.Clamp(s.m_ExtraClearTimeTicks, 0, 5); // V443.55: 1→0 (V443.49 erlaubt 0 = Vanilla-Basis)

        // V444.2: STW-Config von der ECS Manager-Entity lesen (pro Savegame).
        // Fallback auf Defaults wenn System noch nicht bereit (erster Frame, Game-Pause etc.).
        var config = m_ServiceTimeWindowSystem?.GetConfig()
                     ?? Components.TrafficRulesConfig.CreateDefault();
        int gMode = config.m_GarbageMode;
        int pMode = config.m_PostMode;
        int mMode = config.m_MaintenanceMode;
        int ppMode = config.m_PolicePatrolMode;

        // V444.0/V444.3: Live-Dashboard-Daten aus gecachter System-Referenz (m_ServiceTimeWindowSystem in UISystem.cs)
        var stw = m_ServiceTimeWindowSystem;
        float curHour = stw?.m_CurrentHour ?? 0f;
        bool gBlk = stw?.m_GarbageBlocked ?? false;
        bool pBlk = stw?.m_PostBlocked ?? false;
        bool mBlk = stw?.m_MaintenanceBlocked ?? false;
        bool ppBlk = stw?.m_PolicePatrolBlocked ?? false;
        // V444.12/V444.18: Ausstehende Auftraege (Post/Muell: Mengen-Modell; Wartung/Polizei: waiting/vehicles)
        int gWait = stw?.m_GarbagePendingTrips ?? 0;
        int pWait = stw?.m_PostPendingTrips ?? 0;
        int mWait = stw?.m_MaintenancePendingTrips ?? 0;
        int ppWait = stw?.m_PolicePatrolPendingTrips ?? 0;
        // V444.17 M-5: rmS/rmE/reS/reE ENTFERNT (WorkDay-Heuristik toter Pfad, Frontend liest sie nicht).

        // V444.1 ROOT CAUSE FIX: InvariantCulture fuer ALLE Float-Werte im JSON!
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string chStr = curHour.ToString("F2", inv);

        // V444.4: Sparkline — Summe + per-Service als 24-Int-Arrays (1 Slot = 1 Spielstunde).
        // NUR senden wenn Panel sichtbar (Performance). INT-Werte, kein InvariantCulture-Problem.
        string sparkJson = "[]";
        string sparkGJson = "[]", sparkPJson = "[]", sparkMJson = "[]", sparkPPJson = "[]";
        if (m_TrafficRulesPanelVisible && stw != null)
        {
            var sb = new System.Text.StringBuilder(128);
            sb.Append('[');
            for (int i = 0; i < 24; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(stw.m_SparklineGarbage[i] + stw.m_SparklinePost[i]
                         + stw.m_SparklineMaintenance[i] + stw.m_SparklinePolicePatrol[i]);
            }
            sb.Append(']');
            sparkJson = sb.ToString();
            // V444.4: Per-Service Arrays fuer Chart-Filter
            sb.Clear(); sb.Append('[');
            for (int i = 0; i < 24; i++) { if (i > 0) sb.Append(','); sb.Append(stw.m_SparklineGarbage[i]); }
            sb.Append(']'); sparkGJson = sb.ToString();
            sb.Clear(); sb.Append('[');
            for (int i = 0; i < 24; i++) { if (i > 0) sb.Append(','); sb.Append(stw.m_SparklinePost[i]); }
            sb.Append(']'); sparkPJson = sb.ToString();
            sb.Clear(); sb.Append('[');
            for (int i = 0; i < 24; i++) { if (i > 0) sb.Append(','); sb.Append(stw.m_SparklineMaintenance[i]); }
            sb.Append(']'); sparkMJson = sb.ToString();
            sb.Clear(); sb.Append('[');
            for (int i = 0; i < 24; i++) { if (i > 0) sb.Append(','); sb.Append(stw.m_SparklinePolicePatrol[i]); }
            sb.Append(']'); sparkPPJson = sb.ToString();
        }

        // V444.6/V444.16: Adaptive-Profil-Daten fuer Frontend (Rush-Maske, Ring-Fortschritt, Puffer)
        uint adaptMask = 0;
        bool adaptCalibrated = false;   // V444.16: Ring hat >= MIN_DAYS_FOR_ANALYSIS Tage
        int adaptDays = 0;              // V444.16: gefuellte Ring-Tage 0..RING_DAYS
        int adaptWipHours = 0;          // V444.16: abgeschlossene Stunden des laufenden Tages 0..24
        int adaptBuffer = 30;
        int adaptPeak = -1;
        var profEntity = stw != null ? stw.GetManagerEntity(allowCreate: false) : Unity.Entities.Entity.Null;
        if (stw != null && profEntity != Unity.Entities.Entity.Null
            && stw.World.EntityManager.HasComponent<TrafficDensityProfile>(profEntity))
        {
            var prof = stw.World.EntityManager.GetComponentData<TrafficDensityProfile>(profEntity);
            adaptMask = prof.m_RushMask;
            adaptDays = prof.m_FilledDays;
            adaptWipHours = Unity.Mathematics.math.countbits(prof.m_WipHourMask);
            adaptCalibrated = prof.m_FilledDays >= TrafficDensityProfile.MIN_DAYS_FOR_ANALYSIS;
            adaptBuffer = prof.m_BufferMinutes;
            // V444.12: Peak-Stunde aus dem Median-Profil (Rush-Projektion wenn mask=0 trotz Analyse)
            if (adaptCalibrated && adaptMask == 0 && prof.m_Density.Length >= 24)
            {
                uint maxVal = 0u; // V444.20: m_Density ist uint
                for (int dp = 0; dp < 24; dp++)
                {
                    if (prof.m_Density[dp] > maxVal) { maxVal = prof.m_Density[dp]; adaptPeak = dp; }
                }
                if (maxVal == 0) adaptPeak = -1;
            }
        }

        // V444.6: STW-Felder; Live-Counter; Sparklines; Adaptive-Profil
        return $"{{\"crosswalkCost\":{cw},\"uturnCost\":{ut},\"turningCost\":{turn},\"laneCrossCost\":{lc},\"isDefault\":{(isDefault ? "true" : "false")},\"conflictMods\":{conflictJson},\"disabled\":{(disabled ? "true" : "false")},\"extraClearTimeEnabled\":{(ectEnabled ? "true" : "false")},\"extraClearTimeTicks\":{ectTicks},\"garbageMode\":{gMode},\"garbageFrom\":{config.m_GarbageFromHour},\"garbageTo\":{config.m_GarbageToHour},\"postMode\":{pMode},\"postFrom\":{config.m_PostFromHour},\"postTo\":{config.m_PostToHour},\"maintenanceMode\":{mMode},\"maintenanceFrom\":{config.m_MaintenanceFromHour},\"maintenanceTo\":{config.m_MaintenanceToHour},\"policePatrolMode\":{ppMode},\"policePatrolFrom\":{config.m_PolicePatrolFromHour},\"policePatrolTo\":{config.m_PolicePatrolToHour},\"curHour\":{chStr},\"gBlk\":{(gBlk?"true":"false")},\"pBlk\":{(pBlk?"true":"false")},\"mBlk\":{(mBlk?"true":"false")},\"ppBlk\":{(ppBlk?"true":"false")},\"gWait\":{gWait},\"pWait\":{pWait},\"mWait\":{mWait},\"ppWait\":{ppWait},\"sparkAll\":{sparkJson},\"sparkG\":{sparkGJson},\"sparkP\":{sparkPJson},\"sparkM\":{sparkMJson},\"sparkPP\":{sparkPPJson},\"adaptMask\":{adaptMask},\"adaptCal\":{(adaptCalibrated?"true":"false")},\"adaptDays\":{adaptDays},\"adaptDaysMin\":{TrafficDensityProfile.MIN_DAYS_FOR_ANALYSIS},\"adaptDaysMax\":{TrafficDensityProfile.RING_DAYS},\"adaptWipH\":{adaptWipHours},\"adaptBuf\":{adaptBuffer},\"adaptPeak\":{adaptPeak},\"adaptSph\":{ServiceTimeWindow.ServiceTimeWindowSystem.SUB_SAMPLES_PER_HOUR},\"legacyFork\":{(Mod.LegacyForkDetected?"true":"false")}}}";
    }
}
