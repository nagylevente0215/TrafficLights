// V442.55: Simulationseinstellungen UI Bindings (partial) — 4 Pathfinding-Kosten-Slider.
// Muster: UISystem.FlowRiversBindings.cs (N23/N24-Konvention, event-getrieben).
// WICHTIG: GetterValueBinding pusht NICHT automatisch — AddBinding + Feld + manuelles .Update().
// Zustands-Pushes event-getrieben (direkt im Trigger-Handler), NICHT sim-frame-gethrottlet (Pause!).
using Colossal.UI.Binding;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem
{
    // V442.55: Sim-Settings State-Binding — static damit Settings-Setter (Options-Menue)
    // darueber pushen kann (1:1 Sync Panel <-> Options, Muster m_FlowRiversStateBinding).
    internal static GetterValueBinding<string> m_SimSettingsStateBinding;

    private void AddSimSettingsBindings()
    {
        m_SimSettingsStateBinding = new GetterValueBinding<string>("C2VM.TLE", "tle.simSettingsState", GetSimSettingsStateJson);
        AddBinding(m_SimSettingsStateBinding);

        // V426.92-Muster: beim Sichtbar-Werden einmal erzwungen pushen (async-Trigger-Race beim Mount).
        AddBinding(new TriggerBinding<bool>("C2VM.TLE", "tle.setSimSettingsPanelVisible", (visible) =>
        {
            if (visible)
            {
                m_SimSettingsStateBinding?.Update();
            }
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

        // V442.55: Reset aller 4 Slider auf Default (100 = Vanilla).
        // Ein Trigger, ein ApplyAndSave — sauber und atomisch.
        AddBinding(new TriggerBinding("C2VM.TLE", "tle.resetSimSettings", () =>
        {
            if (Mod.m_Settings != null)
            {
                Mod.m_Settings.m_UnsafeCrosswalkCostScaleOption = 100;
                Mod.m_Settings.m_UnsafeUTurnCostScaleOption = 100;
                Mod.m_Settings.m_TurningCostScaleOption = 100;
                Mod.m_Settings.m_LaneCrossCostScaleOption = 100;
                Mod.m_Settings.ApplyAndSave();
            }
            m_SimSettingsStateBinding?.Update();
        }));
    }

    /// <summary>
    /// V442.55: JSON-State fuer das Simulationseinstellungen-Panel.
    /// Liest direkt aus Mod.m_Settings — die backing fields sind die Wahrheit.
    /// V442.56: conflictMods-Feld fuer Runtime-Mod-Detection (null = kein Konflikt,
    /// sonst kommagetrennte Namen). Frontend zeigt bei nicht-leerem Wert ein Warn-Banner.
    /// V442.61: disabled-Feld — true wenn TTE komplett deaktiviert (Frontend graut Slider aus).
    /// </summary>
    private string GetSimSettingsStateJson()
    {
        if (Mod.m_Settings == null) return "{}";
        var s = Mod.m_Settings;
        var isDefault = s.m_UnsafeCrosswalkCostScale == 100
                     && s.m_UnsafeUTurnCostScale == 100
                     && s.m_TurningCostScale == 100
                     && s.m_LaneCrossCostScale == 100;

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

        return $"{{\"crosswalkCost\":{cw},\"uturnCost\":{ut},\"turningCost\":{turn},\"laneCrossCost\":{lc},\"isDefault\":{(isDefault ? "true" : "false")},\"conflictMods\":{conflictJson},\"disabled\":{(disabled ? "true" : "false")}}}";
    }
}
