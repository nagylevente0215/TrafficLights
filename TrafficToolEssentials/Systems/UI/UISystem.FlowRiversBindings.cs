// V427.1: Flow Rivers UI Bindings (partial) — Panel-State + Options.
// Verbindliche Referenz: workspace/2026-07-06/Flow_Rivers_Implementation_Guide.md (Schritt 7c/7d, N23-N25).
// WICHTIG: System-Referenz m_FlowRiversSystem wird in UISystem.cs deklariert (partial class Pattern, B5).
// N23: GetterValueBinding pusht NICHT automatisch — AddBinding + Feld + manuelles .Update().
// N24: Zustands-Pushes event-getrieben (direkt im Trigger-Handler), NICHT sim-frame-gethrottlet (Pause!).
using Colossal.UI.Binding;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem
{
    // V441.11 (Funktions-Check): das V427.1-Feld m_IsFlowRiversPanelOpen ist ENTFERNT — es wurde
    // projektweit nur geschrieben, nie gelesen (der Guide-7i-Konsument wurde nie gebaut; CS0414
    // blieb stumm, weil nicht-konstante Zuweisungen die Warnung unterdruecken). Der
    // setFlowRiversPanelVisible-Trigger traegt weiterhin den V426.92-Mount-Push (s.u.).

    // V427.2 (F2): static wie m_MainPanelBinding — der Settings-Setter (Options-Menue!) pusht darueber,
    // damit ein offenes Panel den Options-Menue-Toggle sofort widerspiegelt (kein Desync).
    internal static GetterValueBinding<string> m_FlowRiversStateBinding;

    private void AddFlowRiversBindings()
    {
        m_FlowRiversStateBinding = new GetterValueBinding<string>("C2VM.TLE", "tle.flowRiversState", GetFlowRiversStateJson);
        AddBinding(m_FlowRiversStateBinding);

        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversPanelVisible", (visible) =>
        {
            // V426.92-Muster: beim Sichtbar-Werden einmal erzwungen pushen (async-Trigger-Race beim Mount).
            // V441.11: visible=false ist bewusst ein No-op (das alte Tracking-Feld war toter Code, s. Kopf).
            if (visible)
            {
                m_FlowRiversStateBinding?.Update();
            }
        }));

        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversEnabled", (enabled) =>
        {
            // Settings-Property ist der Master: schaltet das System UND haelt das Options-Menue synchron.
            // Bewusst KEIN ApplyAndSave: m_FlowRivers wird beim Start ohnehin force-off gesetzt (V427.0).
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_FlowRiversEnabledOption = enabled;
            }
            m_FlowRiversStateBinding?.Update();
        }));

        // V442.40 (Zessons-Entscheid): Farbmodus ist SESSION-STATE wie die vier Anzeige-Toggles —
        // keine Settings-Spiegelung mehr (V441.6-ApplyAndSave hier zurueckgenommen); jede Session
        // startet mit "Verkehrslage" (FlowRiversSystem.OnGameLoadingComplete setzt Modus 0).
        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setFlowRiversColorMode", (mode) =>
        {
            m_FlowRiversSystem?.SetColorMode(mode);
            m_FlowRiversStateBinding?.Update();
        }));

        // V441.8: TimeMode/TimeHour bewusst OHNE Settings-Persistenz (V441.6-Entscheid) —
        // Zeit-Slider ist Session-Explorations-State ("Jetzt" ist der richtige Start-Default),
        // und der Slider-Pfad darf ohnehin nie Disk-Writes ausloesen (N25/ApplyAndSave-Regel).
        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setFlowRiversTimeMode", (mode) =>
        {
            m_FlowRiversSystem?.SetTimeMode(mode);
            m_FlowRiversStateBinding?.Update();
        }));

        // V442.26 [T10-2] (Zessons: "Anzeige-Toggles bei jedem Load aus"): ProblemsOnly / HideEmpty /
        // ShowGreenWave / ShowHotspots sind SESSION-STATE — keine Settings-Spiegelung mehr (V441.6
        // zurueckgenommen fuer diese vier; FlowRiversSystem.OnGameLoadingComplete setzt sie beim
        // Load hart auf false). Persistent bleibt nur die PRAEFERENZ Colorblind (V442.40: der
        // Farbmodus ist seitdem ebenfalls Session-State).
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversProblemsOnly", (value) =>
        {
            m_FlowRiversSystem?.SetProblemsOnly(value);
            m_FlowRiversStateBinding?.Update();
        }));

        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversHideEmpty", (value) =>
        {
            m_FlowRiversSystem?.SetHideEmpty(value);
            m_FlowRiversStateBinding?.Update();
        }));

        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversColorblind", (value) =>
        {
            m_FlowRiversSystem?.SetColorblind(value);
            if (Mod.m_Settings != null) { Mod.m_Settings.m_FlowRiversColorblind = value; Mod.m_Settings.ApplyAndSave(); } // V441.6: Zugaenglichkeits-Option — MUSS Neustarts ueberleben
            m_FlowRiversStateBinding?.Update();
        }));

        // V427.4: Feature 2 — Tageszeit-Slider (Viertelstunden)
        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setFlowRiversTimeHour", (quarter) =>
        {
            m_FlowRiversSystem?.SetTimeHour(quarter);
            m_FlowRiversStateBinding?.Update();
        }));

        // V427.4: Feature 3 — Green-Wave-Overlay
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversShowGreenWave", (value) =>
        {
            m_FlowRiversSystem?.SetShowGreenWave(value);
            m_FlowRiversStateBinding?.Update(); // V442.26: Session-State, keine Persistenz (s. o.)
        }));

        // V442.7 (Zessons [7]): Snapshot/Ghost-Trigger entfernt (Vergleich-Rueckbau).

        // V427.7: Option C — Ziel-Hotspots
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setFlowRiversShowHotspots", (value) =>
        {
            m_FlowRiversSystem?.SetShowHotspots(value);
            m_FlowRiversStateBinding?.Update(); // V442.26: Session-State, keine Persistenz (s. o.)
        }));

        // V442.31 (Zessons-Wunsch): Slider "Anzahl Gebiete" (1..HotspotLimitMax). Slider-Pfad =>
        // NIE ApplyAndSave (N25); Session-State wie ShowHotspots (Load setzt auf "alle" zurueck).
        // Das Frontend triggert on-release (wie der Tageszeit-Slider) — jeder Trigger erzwingt einen
        // Rebuild, der Setter ignoriert unveraenderte Werte.
        AddBinding(new TriggerBinding<int>("C2VM.TLE", "tle.setFlowRiversHotspotLimit", (value) =>
        {
            m_FlowRiversSystem?.SetHotspotLimit(value);
            m_FlowRiversStateBinding?.Update();
        }));

        // V442.7 (Zessons [7]): Fluss-Spur-Trigger entfernt (FlowTraceSystem-Rueckbau).

        Mod.LogDebug("[UISystem] Flow Rivers bindings registered");
    }

    private string GetFlowRiversStateJson()
    {
        bool enabled = Mod.m_Settings != null && Mod.m_Settings.m_FlowRivers;
        var system = m_FlowRiversSystem;
        int colorMode = system != null ? system.ColorMode : 0;
        int timeMode = system != null ? system.TimeMode : 0;
        bool problemsOnly = system != null && system.ProblemsOnly;
        bool hideEmpty = system != null && system.HideEmpty;
        bool colorblind = system != null && system.Colorblind;
        // V427.4: Feature 2/3 — null-Guards wie bestehend (system-Referenz kann vor OnCreate-Reihenfolge noch null sein)
        int timeQuarter = system != null ? system.TimeQuarter : 0;
        bool showGreenWave = system != null && system.ShowGreenWave;
        bool showHotspots = system != null && system.ShowHotspots;
        // V442.30 (Zessons [4], User-Kommunikation): Hotspot-Zustand fuer das Kachel-Badge —
        // 0 aus, 1 sammelt Daten, 2 live (hotspotCount Wolken), 3 keine Haeufung (Codes und
        // Push-Zeitpunkte s. FlowRiversSystem.m_LastPushedHotspotState).
        int hotspotState = system != null ? system.HotspotState : 0;
        int hotspotCount = hotspotState == 2 ? system.HotspotCount : 0;
        // V442.31: Slider-Wert + Obergrenze (eine Quelle: MAX_HOTSPOTS) + Deckel-Flag ("n+" im Badge)
        int hotspotLimit = system != null ? system.HotspotLimit : 32;
        int hotspotLimitMax = system != null ? system.HotspotLimitMax : 32;
        bool hotspotCapped = hotspotState == 2 && system.HotspotCapped;
        // V442.34: GW-Kachelzustand — 0 aus, 1 rechnet, 2 Korridore im Ausschnitt, 3 keine (Erklaerzeile)
        int greenWaveState = system != null ? system.GreenWaveState : 0;
        // V442.7 (Zessons [7]): ghostActive/hasSnapshot/traceActive/hasTrace entfernt (Rueckbau).
        // Kompaktes Hand-JSON (nur bool/int — kein Escaping noetig)
        return string.Concat(
            "{\"enabled\":", enabled ? "true" : "false",
            ",\"colorMode\":", colorMode.ToString(),
            ",\"timeMode\":", timeMode.ToString(),
            ",\"problemsOnly\":", problemsOnly ? "true" : "false",
            ",\"hideEmpty\":", hideEmpty ? "true" : "false",
            ",\"colorblind\":", colorblind ? "true" : "false",
            ",\"timeQuarter\":", timeQuarter.ToString(),
            ",\"showGreenWave\":", showGreenWave ? "true" : "false",
            ",\"showHotspots\":", showHotspots ? "true" : "false",
            ",\"hotspotState\":", hotspotState.ToString(),
            ",\"hotspotCount\":", hotspotCount.ToString(),
            ",\"hotspotLimit\":", hotspotLimit.ToString(),
            ",\"hotspotLimitMax\":", hotspotLimitMax.ToString(),
            ",\"hotspotCapped\":", hotspotCapped ? "true" : "false",
            ",\"greenWaveState\":", greenWaveState.ToString(),
            "}");
    }
}
