using System.Reflection;
using Colossal.IO.AssetDatabase;
using Game.Input;
using Game.Modding;
using Game.SceneFlow;
using Game.Settings;
using Game.UI.Widgets;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials;

[FileLocation("ModsSettings/C2VM.TrafficToolEssentials/Settings")]
[SettingsUITabOrder(kTabGeneral, kTabKeyBindings)]
[SettingsUIGroupOrder(kGroupGeneral, kGroupIntersectionDefaults, kGroupFeatures, kGroupAdvanced, kGroupAbout, kGroupMainPanel, kGroupKeyBindingReset)]
[SettingsUIShowGroupName]
public class Settings : ModSetting
{
    public const string kTabGeneral = "TabGeneral";

    public const string kTabKeyBindings = "TabKeyBindings";

    // V424: Settings Restructuring — neue Gruppen
    public const string kGroupGeneral = "GroupGeneral";

    public const string kGroupIntersectionDefaults = "GroupIntersectionDefaults";

    public const string kGroupFeatures = "GroupFeatures";

    public const string kGroupAdvanced = "GroupAdvanced";

    public const string kGroupAbout = "GroupAbout";

    public const string kGroupMainPanel = "GroupMainPanel";

    public const string kGroupKeyBindingReset = "GroupKeyBindingReset";

    public const string kKeyboardBindingMainPanelToggle = "KeyboardBindingMainPanelToggle";

    public const string kKeyboardBindingIntersectionTool = "KeyboardBindingIntersectionTool";

    public struct Values
    {
        public bool m_DefaultSplitPhasing;

        public bool m_DefaultAlwaysGreenKerbsideTurn;

        public bool m_DefaultExclusivePedestrian;

        public bool m_ChartSmoothedDefault;

        public Values(Settings settings)
        {
            m_DefaultSplitPhasing = settings.m_DefaultSplitPhasing;
            m_DefaultAlwaysGreenKerbsideTurn = settings.m_DefaultAlwaysGreenKerbsideTurn;
            m_DefaultExclusivePedestrian = settings.m_DefaultExclusivePedestrian;
            m_ChartSmoothedDefault = settings.m_ChartSmoothedDefault;
        }
    }

    [SettingsUISection(kTabGeneral, kGroupGeneral)]
    [SettingsUIDropdown(typeof(Settings), "GetLanguageValues")]
    public string m_LocaleOption
    {
        get
        {
            return m_Locale;
        }
        set
        {
            m_Locale = value;
            // V423: Null-guard — SetDefaults() wird im Constructor aufgerufen,
            // GameManager.instance könnte zu diesem Zeitpunkt noch nicht bereit sein.
            var gameManager = Game.SceneFlow.GameManager.instance;
            if (gameManager?.localizationManager != null)
            {
                Colossal.Localization.LocalizationManager localizationManager = gameManager.localizationManager;
                var method = localizationManager.GetType().GetTypeInfo().GetDeclaredMethod("NotifyActiveDictionaryChanged");
                method?.Invoke(localizationManager, null);
            }
        }
    }

    public string m_Locale { get; private set; }

    // V426.02: Default chart smoothing preference
    [SettingsUISection(kTabGeneral, kGroupGeneral)]
    public bool m_ChartSmoothedDefault { get; set; }

    [SettingsUISection(kTabGeneral, kGroupGeneral)]
    public bool m_CompatibilityModeOption
    {
        get
        {
            return m_CompatibilityMode;
        }
        set
        {
            m_CompatibilityMode = value;
            Mod.SetCompatibilityMode(value);
            if (!IsNotInGame())
            {
                m_ForceNodeUpdate = true;
            }
        }
    }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_CompatibilityMode { get; private set; }

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    public string m_ReleaseChannel => IsNotCanary() ? "Stable" : "Canary";

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    public string m_TleVersion => Mod.m_InformationalVersion.Substring(0, System.Math.Min(20, Mod.m_InformationalVersion.Length));

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    public string m_LaneSystemVersion => C2VM.CommonLibraries.LaneSystem.Mod.m_InformationalVersion.Substring(0, System.Math.Min(20, C2VM.CommonLibraries.LaneSystem.Mod.m_InformationalVersion.Length));

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIHideByCondition(typeof(Settings), "IsCompatibilityMode")]
    public bool m_DefaultSplitPhasing { get; set; }

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIHideByCondition(typeof(Settings), "IsCompatibilityMode")]
    public bool m_DefaultAlwaysGreenKerbsideTurn { get; set; }

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIHideByCondition(typeof(Settings), "IsCompatibilityMode")]
    public bool m_DefaultExclusivePedestrian { get; set; }

    // V130: Debug logging option - controls verbose logging for Green Wave and other debug messages
    [SettingsUISection(kTabGeneral, kGroupAdvanced)]
    public bool m_DebugLogging { get; set; }

    // V400.55: Depot Zones Global Toggle — eigene Gruppe in Settings UI
    [SettingsUISection(kTabGeneral, kGroupFeatures)]
    [SettingsUIHideByCondition(typeof(Settings), "IsCompatibilityMode")]
    public bool m_DepotZonesEnabled { get; set; }

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIButton]
    [SettingsUIConfirmation(null, null)]
    [SettingsUIDisableByCondition(typeof(Settings), "IsNotInGame")]
    [SettingsUIHideByCondition(typeof(Settings), "IsCompatibilityMode")]
    public bool m_ForceNodeUpdate
    {
        get
        {
            return false;
        }
        set
        {
            EntityQuery entityQuery = Mod.m_World.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Game.Net.TrafficLights>());
            Mod.m_World.EntityManager.AddComponent<Game.Common.Updated>(entityQuery);
        }
    }

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    [SettingsUIButton]
    [SettingsUIConfirmation(null, null)]
    [SettingsUIHideByCondition(typeof(Settings), "IsNotCanary")]
    public bool m_SuppressCanaryWarning
    {
        get
        {
            return false;
        }
        set
        {
            if (value == true)
            {
                m_SuppressCanaryWarningVersion = Mod.m_InformationalVersion;
                Systems.UI.UISystem.m_MainPanelBinding?.Update();
            }
        }
    }

    public string m_SuppressCanaryWarningVersion;

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingMainPanelToggle)]
    [SettingsUISection(kTabKeyBindings, kGroupMainPanel)]
    public ProxyBinding m_MainPanelToggleKeyboardBinding { get; set; }

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingIntersectionTool)]
    [SettingsUISection(kTabKeyBindings, kGroupMainPanel)]
    public ProxyBinding m_IntersectionToolKeyboardBinding { get; set; }

    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingReset)]
    [SettingsUIButton]
    [SettingsUIConfirmation(null, null)]
    public bool m_ResetBindings
    {
        set
        {
            ResetKeyBindings();
        }
    }

    public Settings(IMod mod) : base(mod)
    {
        SetDefaults();
        RegisterInOptionsUI();
        RegisterKeyBindings();
        
        try
        {
            AssetDatabase.global.LoadSettings(nameof(Settings), this);
        }
        catch (System.Exception ex)
        {
            // V423: Settings-Datei konnte nicht geladen werden (korrupt oder inkompatibel).
            // SetDefaults() wurde bereits aufgerufen — Default-Werte sind aktiv.
            // ApplyAndSave() lässt die Engine eine korrekte neue .coc-Datei schreiben.
            Mod.LogWarn($"[Settings Recovery] Failed to load settings, using defaults: {ex.Message}");
            try
            {
                ApplyAndSave();
                Mod.LogInfo("[Settings Recovery] Created new settings file with defaults");
            }
            catch (System.Exception saveEx)
            {
                Mod.LogWarn($"[Settings Recovery] Could not save default settings: {saveEx.Message}");
            }
        }

        // V426.114: Debug-Logging IMMER deaktiviert beim Start — User muessen es explizit in den Settings aktivieren.
        // Verhindert, dass gespeicherte debug=true-Settings Prod-Logs vollmuellen.
        m_DebugLogging = false;
    }

    public override void SetDefaults()
    {
        m_LocaleOption = "auto";
        m_DefaultSplitPhasing = false;
        m_DefaultAlwaysGreenKerbsideTurn = false;
        m_DefaultExclusivePedestrian = false;
        m_ChartSmoothedDefault = true;
        m_DebugLogging = false;  // V130: Default off for performance
        m_DepotZonesEnabled = true;  // V418.68: Depot Zones default ON — feature works immediately when zones are created
        m_SuppressCanaryWarningVersion = "";
        m_CompatibilityMode = false; // V426.108 (SET-1): Ensure default is off
    }

    public override void Apply()
    {
        base.Apply();
    }

    public static DropdownItem<string>[] GetLanguageValues()
    {
        DropdownItem<string>[] list = [
            new DropdownItem<string>
            {
                value = "auto",
                displayName = "Auto"
            },
            new DropdownItem<string>
            {
                value = "de-DE",
                displayName = "German"
            },
            new DropdownItem<string>
            {
                value = "en-US",
                displayName = "English"
            },
            new DropdownItem<string>
            {
                value = "es-ES",
                displayName = "Spanish"
            },
            new DropdownItem<string>
            {
                value = "fr-FR",
                displayName = "French"
            },
            new DropdownItem<string>
            {
                value = "it-IT",
                displayName = "Italian"
            },
            new DropdownItem<string>
            {
                value = "ja-JP",
                displayName = "Japanese"
            },
            new DropdownItem<string>
            {
                value = "ko-KR",
                displayName = "Korean"
            },
            new DropdownItem<string>
            {
                value = "nl-NL",
                displayName = "Dutch"
            },
            new DropdownItem<string>
            {
                value = "pl-PL",
                displayName = "Polish"
            },
            new DropdownItem<string>
            {
                value = "pt-BR",
                displayName = "Portuguese (Brazil)"
            },
            new DropdownItem<string>
            {
                value = "ru-RU",
                displayName = "Russian"
            },
            new DropdownItem<string>
            {
                value = "zh-HANS",
                displayName = "Chinese (Simplified)"
            },
            new DropdownItem<string>
            {
                value = "zh-HANT",
                displayName = "Chinese (Traditional)"
            },
            new DropdownItem<string>
            {
                value = "zh-HK",
                displayName = "Chinese (Hong Kong)"
            },
            new DropdownItem<string>
            {
                value = "zh-TW",
                displayName = "Chinese (Taiwan)"
            }
        ];
        return list;
    }

    public bool IsNotInGame()
    {
        return GameManager.instance.gameMode != Game.GameMode.Game;
    }

    public bool IsNotCanary()
    {
        return !Mod.IsCanary();
    }

    public bool IsCompatibilityMode()
    {
        return m_CompatibilityMode;
    }

    public bool IsTrue()
    {
        return true;
    }
}