using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;

namespace C2VM.TrafficToolEssentials.Utils;

public class LocalisationUtils
{
    public static readonly string m_DefaultLocale = "en-US";

    public static readonly string[] m_SupportedLocales =
    [
        "de-DE",
        "en-US",
        "es-ES",
        "fr-FR",
        "it-IT",
        "ja-JP",
        "ko-KR",
        "nl-NL",
        "pl-PL",
        "pt-BR",
        "ru-RU",
        "zh-HANS",
        "zh-HANT",
        "zh-HK",
        "zh-TW"
    ];

    public static readonly Dictionary<string, string[]> m_SupportedCultures = new()
    {
        { "en-US", ["nl-NL"] },
        { "zh-HANT", ["zh-HK", "zh-TW"] }
    };
    
    public string m_Locale { get; private set; }

    private Dictionary<string, string> m_Dictionary = new Dictionary<string, string>();

    private static Dictionary<string, string> m_ActiveDictionary;

    public LocalisationUtils(string locale)
    {
        SetLocale(locale);
    }

    public void SetLocale(string locale)
    {
        m_Locale = locale;
        if (!m_SupportedLocales.Contains(locale))
        {
            m_Locale = m_DefaultLocale;
        }
        // V423.01: en-US als Basis laden, dann locale-spezifische Werte darüberlegen.
        // So sehen User mit unvollständigen Übersetzungen zumindest den englischen Text.
        m_Dictionary = LoadDictionary(m_DefaultLocale);
        if (m_Locale != m_DefaultLocale)
        {
            var localeOverlay = LoadDictionary(m_Locale);
            foreach (var kvp in localeOverlay)
            {
                m_Dictionary[kvp.Key] = kvp.Value;
            }
        }
    }

    /// <summary>
    /// V423.01: Lädt ein Lokalisierungs-Dictionary aus den eingebetteten Ressourcen.
    /// </summary>
    private static Dictionary<string, string> LoadDictionary(string locale)
    {
        string resourceName = "C2VM.TrafficToolEssentials.Resources.Localisations." + locale + ".json";
        using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream == null)
        {
            Mod.LogError($"{resourceName} does not exist.");
            return new Dictionary<string, string>();
        }
        using StreamReader reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        string jsonString = reader.ReadToEnd();
        try
        {
            return JsonConvert.DeserializeObject<Dictionary<string, string>>(jsonString);
        }
        catch (System.Exception ex)
        {
            Mod.LogError($"[Localisation] Failed to parse {resourceName}: {ex.Message}");
            return new Dictionary<string, string>();
        }
    }

    // V453.0 (E-3): TryGetValue statt ContainsKey+Indexer (ein Lookup statt zwei)
    public static string GetAutoLocale(string locale, string culture)
    {
        if (m_SupportedCultures.TryGetValue(locale, out var cultures) && cultures.Contains(culture))
        {
            return culture;
        }
        if (m_SupportedLocales.Contains(locale))
        {
            return locale;
        }
        return m_DefaultLocale;
    }

    public void UpdateActiveDictionary()
    {
        m_ActiveDictionary = m_Dictionary;
    }

    // V453.0 (E-3): TryGetValue statt ContainsKey+Indexer (ein Lookup statt zwei)
    public static string GetActiveString(string key)
    {
        if (m_ActiveDictionary != null && m_ActiveDictionary.TryGetValue(key, out var value))
        {
            return value;
        }
        return key;
    }

    // V453.0 (E-3): TryGetValue statt ContainsKey+Indexer (ein Lookup statt zwei)
    public string GetString(string key)
    {
        if (m_Dictionary.TryGetValue(key, out var value))
        {
            return value;
        }
        return key;
    }

    public void AddToDictionary(Colossal.Localization.LocalizationDictionary dictionary)
    {
        if (Mod.m_Settings == null)
        {
            return;
        }
        dictionary.Add(Mod.m_Settings.GetSettingsLocaleID(), "Traffic Tool Essentials");
        dictionary.Add(Mod.m_Settings.GetOptionTabLocaleID(TrafficToolEssentialsSettings.kTabGeneral), this.GetString("General"));
        dictionary.Add(Mod.m_Settings.GetOptionTabLocaleID(TrafficToolEssentialsSettings.kTabKeyBindings), this.GetString("KeyBindings"));
        // V424: Neue Gruppenstruktur
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupGeneral), this.GetString("General"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupIntersectionDefaults), this.GetString("IntersectionDefaults"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupFeatures), this.GetString("Features"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupAdvanced), this.GetString("Advanced"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupAbout), this.GetString("About"));
        // V443.31: Tastenbelegungs-Gruppen. "General"/"Features" teilen sich den String mit dem Allgemein-Tab
        // (gleiche Bedeutung, ein Pflegeort); "TrafficCenter" ist der Fenstername der Verkehrsleitzentrale.
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupKeyBindingGeneral), this.GetString("General"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupKeyBindingTrafficCenter), this.GetString("TrafficCenter"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupKeyBindingFeatures), this.GetString("Features"));
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupSimulation), this.GetString("Simulation")); // V442.53
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupKeyBindingReset), this.GetString("Reset"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_LocaleOption"), this.GetString("LocaleLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_CompatibilityModeOption"), this.GetString("CompatibilityModeLabel"));
        // V445.3: Button-Position Label + Desc
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ButtonPositionOption"), this.GetString("ButtonPositionLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ButtonPositionOption"), this.GetString("ButtonPositionDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_DefaultSplitPhasing"), this.GetString("DefaultSplitPhasingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_DefaultAlwaysGreenKerbsideTurn"), this.GetString("DefaultAlwaysGreenKerbsideTurnLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_DefaultExclusivePedestrian"), this.GetString("DefaultExclusivePedestrianLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ChartSmoothedDefault"), this.GetString("ChartSmoothedDefaultLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_DebugLogging"), this.GetString("DebugLoggingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_DepotZonesEnabled"), this.GetString("DepotZonesEnabledLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_FlowRiversEnabledOption"), this.GetString("FlowRiversEnabledLabel")); // V427.0
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("PathfindingConflictWarning"), this.GetString("PathfindingConflictLabel")); // V443.5
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("PathfindingConflictWarning"), this.GetString("PathfindingConflictDesc")); // V443.5
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_UnsafeCrosswalkCostScaleOption"), this.GetString("UnsafeCrosswalkCostLabel")); // V442.53
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_UnsafeUTurnCostScaleOption"), this.GetString("UnsafeUTurnCostLabel")); // V442.53
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_TurningCostScaleOption"), this.GetString("TurningCostLabel")); // V442.54
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_LaneCrossCostScaleOption"), this.GetString("LaneCrossCostLabel")); // V442.54
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PanelTransparencyOption"), this.GetString("PanelTransparencyLabel")); // V443.18
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ExtraClearTimeEnabledOption"), this.GetString("ExtraClearTimeEnabledLabel")); // V443.48
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ExtraClearTimeEnabledOption"), this.GetString("ExtraClearTimeEnabledDesc")); // V443.48
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ExtraClearTimeTicksOption"), this.GetString("ExtraClearTimeTicksLabel")); // V443.48
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ExtraClearTimeTicksOption"), this.GetString("ExtraClearTimeTicksDesc")); // V443.48
        // V444.0: Service Time Windows — Gruppen-Label + 4 Service-Typen (Mode + From + To) + Enum-Werte
        dictionary.Add(Mod.m_Settings.GetOptionGroupLocaleID(TrafficToolEssentialsSettings.kGroupServiceTimeWindows), this.GetString("ServiceTimeWindowsGroup"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_GarbageTimeWindowModeOption"), this.GetString("GarbageTimeWindowModeLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_GarbageTimeWindowModeOption"), this.GetString("GarbageTimeWindowModeDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_GarbageWindowFromHourOption"), this.GetString("ServiceWindowFromHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_GarbageWindowToHourOption"), this.GetString("ServiceWindowToHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PostTimeWindowModeOption"), this.GetString("PostTimeWindowModeLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_PostTimeWindowModeOption"), this.GetString("PostTimeWindowModeDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PostWindowFromHourOption"), this.GetString("ServiceWindowFromHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PostWindowToHourOption"), this.GetString("ServiceWindowToHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_MaintenanceTimeWindowModeOption"), this.GetString("MaintenanceTimeWindowModeLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_MaintenanceTimeWindowModeOption"), this.GetString("MaintenanceTimeWindowModeDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_MaintenanceWindowFromHourOption"), this.GetString("ServiceWindowFromHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_MaintenanceWindowToHourOption"), this.GetString("ServiceWindowToHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PolicePatrolTimeWindowModeOption"), this.GetString("PolicePatrolTimeWindowModeLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_PolicePatrolTimeWindowModeOption"), this.GetString("PolicePatrolTimeWindowModeDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PolicePatrolWindowFromHourOption"), this.GetString("ServiceWindowFromHourLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_PolicePatrolWindowToHourOption"), this.GetString("ServiceWindowToHourLabel"));
        // V444.0: Enum-Werte fuer ServiceTimeWindowMode Dropdown
        dictionary.Add(Mod.m_Settings.GetEnumValueLocaleID(TrafficToolEssentialsSettings.ServiceTimeWindowMode.Off), this.GetString("ServiceTimeWindowModeOff"));
        dictionary.Add(Mod.m_Settings.GetEnumValueLocaleID(TrafficToolEssentialsSettings.ServiceTimeWindowMode.Adaptive), this.GetString("ServiceTimeWindowModeAdaptive"));
        dictionary.Add(Mod.m_Settings.GetEnumValueLocaleID(TrafficToolEssentialsSettings.ServiceTimeWindowMode.Manual), this.GetString("ServiceTimeWindowModeManual"));
        // V445.3: Button-Position Enum-Werte
        dictionary.Add(Mod.m_Settings.GetEnumValueLocaleID(TrafficToolEssentialsSettings.ButtonPositionMode.Toolbar), this.GetString("ButtonPositionToolbar"));
        dictionary.Add(Mod.m_Settings.GetEnumValueLocaleID(TrafficToolEssentialsSettings.ButtonPositionMode.UniversalModMenu), this.GetString("ButtonPositionUMM"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ForceNodeUpdate"), this.GetString("ForceAllNodesUpdateLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ReleaseChannel"), this.GetString("ReleaseChannel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_TleVersion"), "Traffic Tool Essentials");
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_LaneSystemVersion"), "LaneSystem (C2VM.CommonLibraries)");
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_SuppressCanaryWarning"), this.GetString("SuppressCanaryWarningLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_MainPanelToggleKeyboardBinding"), this.GetString("MainPanelToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_IntersectionToolKeyboardBinding"), this.GetString("IntersectionToolKeyboardBindingLabel"));
        // V443.31: Hotkeys Verkehrsleitzentrale + Funktions-Fenster
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_OverviewTabKeyboardBinding"), this.GetString("OverviewTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_TransitTabKeyboardBinding"), this.GetString("TransitTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_IndividualTabKeyboardBinding"), this.GetString("IndividualTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_IntersectionsTabKeyboardBinding"), this.GetString("IntersectionsTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_FlowRiversToggleKeyboardBinding"), this.GetString("FlowRiversToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_SimSettingsToggleKeyboardBinding"), this.GetString("SimSettingsToggleKeyboardBindingLabel"));
        // V443.56: Binding-Key + Hint Locale-IDs — der Konflikt-Dialog und In-Game-Hints nutzen einen
        // ANDEREN Key-Format als die Option-Labels (Decomp ModSetting.cs:358-365).
        // Ohne diese Registrierung zeigt der Konflikt-Dialog den rohen Binding-Pfad.
        dictionary.Add(Mod.m_Settings.GetBindingMapLocaleID(), "Traffic Tool Essentials");
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingMainPanelToggle), this.GetString("MainPanelToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingIntersectionTool), this.GetString("IntersectionToolKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingOverviewTab), this.GetString("OverviewTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingTransitTab), this.GetString("TransitTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingIndividualTab), this.GetString("IndividualTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingIntersectionsTab), this.GetString("IntersectionsTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingFlowRiversToggle), this.GetString("FlowRiversToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingSimSettingsToggle), this.GetString("SimSettingsToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingMainPanelToggle), this.GetString("MainPanelToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingIntersectionTool), this.GetString("IntersectionToolKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingOverviewTab), this.GetString("OverviewTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingTransitTab), this.GetString("TransitTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingIndividualTab), this.GetString("IndividualTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingIntersectionsTab), this.GetString("IntersectionsTabKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingFlowRiversToggle), this.GetString("FlowRiversToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetBindingKeyHintLocaleID(TrafficToolEssentialsSettings.kKeyboardBindingSimSettingsToggle), this.GetString("SimSettingsToggleKeyboardBindingLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionLabelLocaleID("m_ResetBindings"), this.GetString("ResetBindingsLabel"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_LocaleOption"), this.GetString("LocaleDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_CompatibilityModeOption"), this.GetString("CompatibilityModeDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_DefaultSplitPhasing"), this.GetString("DefaultSplitPhasingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_DefaultAlwaysGreenKerbsideTurn"), this.GetString("DefaultAlwaysGreenKerbsideTurnDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_DefaultExclusivePedestrian"), this.GetString("DefaultExclusivePedestrianDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ChartSmoothedDefault"), this.GetString("ChartSmoothedDefaultDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_DebugLogging"), this.GetString("DebugLoggingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_DepotZonesEnabled"), this.GetString("DepotZonesEnabledDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_FlowRiversEnabledOption"), this.GetString("FlowRiversEnabledDesc")); // V427.0
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_UnsafeCrosswalkCostScaleOption"), this.GetString("UnsafeCrosswalkCostDesc")); // V442.53
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_UnsafeUTurnCostScaleOption"), this.GetString("UnsafeUTurnCostDesc")); // V442.53
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_TurningCostScaleOption"), this.GetString("TurningCostDesc")); // V442.54
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_LaneCrossCostScaleOption"), this.GetString("LaneCrossCostDesc")); // V442.54
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_PanelTransparencyOption"), this.GetString("PanelTransparencyDesc")); // V443.18
        // V442.10 (Zessons [5]): Titel des TTE-Infoviews im Basegame-Infoview-Panel — der
        // Grau-State-Prefab (FlowRiversSystem.EnsureFlowInfoview) erscheint dort als regulaerer
        // Eintrag; Vanilla-Key-Schema Infoviews.INFOVIEW[<PrefabName>] (Decomp-belegt,
        // LandValueTooltipSystem.cs:146).
        dictionary.Add("Infoviews.INFOVIEW[TTEFlowRivers]", this.GetString("FlowRiversInfoviewTitle"));
        // V442.17 (Zessons Testrunde 6, [2]): Titel des neutralen Infomodes im AUFGEKLAPPTEN
        // Infoview-Panel. Key-Schema in V442.18 am game-ui-Bundle BELEGT (kein [ANNAHME] mehr):
        // das infomode-item-Modul rendert Infoviews.INFOMODE[id] als Zeilen-Titel und
        // Infoviews.INFOMODE_TOOLTIP[id] als Tooltip, id = Prefab-Name.
        dictionary.Add("Infoviews.INFOMODE[TTEFlowRiversNeutralMode]", this.GetString("FlowRiversInfomodeTitle"));
        // V442.18 (Polish-Run): Tooltip des Infomode-Eintrags — erklaert dem User, was der
        // Grau-Modus tut, was Abschalten bewirkt (Baender bleiben!) und wie er wiederkommt.
        // Key-Schema am game-ui-Bundle BELEGT (infomode-item rendert Infoviews.INFOMODE_TOOLTIP[hash]
        // als Tooltip jedes Eintrags) — damit ist auch das INFOMODE-Schema oben kein [ANNAHME] mehr.
        dictionary.Add("Infoviews.INFOMODE_TOOLTIP[TTEFlowRiversNeutralMode]", this.GetString("FlowRiversInfomodeTooltip"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ForceNodeUpdate"), this.GetString("ForceAllNodesUpdateDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ReleaseChannel"), Mod.m_Settings.m_ReleaseChannel);
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_TleVersion"), Mod.m_InformationalVersion);
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_LaneSystemVersion"), C2VM.CommonLibraries.LaneSystem.Mod.m_InformationalVersion);
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_SuppressCanaryWarning"), this.GetString("SuppressCanaryWarningDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_MainPanelToggleKeyboardBinding"), this.GetString("MainPanelToggleKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_IntersectionToolKeyboardBinding"), this.GetString("IntersectionToolKeyboardBindingDesc"));
        // V443.31: Hotkeys Verkehrsleitzentrale + Funktions-Fenster
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_OverviewTabKeyboardBinding"), this.GetString("OverviewTabKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_TransitTabKeyboardBinding"), this.GetString("TransitTabKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_IndividualTabKeyboardBinding"), this.GetString("IndividualTabKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_IntersectionsTabKeyboardBinding"), this.GetString("IntersectionsTabKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_FlowRiversToggleKeyboardBinding"), this.GetString("FlowRiversToggleKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_SimSettingsToggleKeyboardBinding"), this.GetString("SimSettingsToggleKeyboardBindingDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionDescLocaleID("m_ResetBindings"), this.GetString("ResetBindingsDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionWarningLocaleID("m_ForceNodeUpdate"), this.GetString("ForceAllNodesUpdateWarning"));
        dictionary.Add(Mod.m_Settings.GetOptionWarningLocaleID("m_SuppressCanaryWarning"), this.GetString("SuppressCanaryWarningDesc"));
        dictionary.Add(Mod.m_Settings.GetOptionWarningLocaleID("m_ResetBindings"), this.GetString("ResetBindingsDesc"));
        dictionary.Add("C2VM.TLE.Tooltips.Configure", this.GetString("TooltipConfigure"));
        dictionary.Add("C2VM.TLE.Tooltips.RemoveTTEConfiguration", this.GetString("TooltipRemoveTTEConfiguration"));
        dictionary.Add("C2VM.TLE.Tooltips.RemoveTrafficLights", this.GetString("TooltipRemoveTrafficLights"));
    }
}