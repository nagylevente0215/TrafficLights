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
[SettingsUIGroupOrder(kGroupGeneral, kGroupIntersectionDefaults, kGroupFeatures, kGroupSimulation, kGroupAdvanced, kGroupAbout, kGroupMainPanel, kGroupKeyBindingReset)]
[SettingsUIShowGroupName]
public class Settings : ModSetting
{
    public const string kTabGeneral = "TabGeneral";

    public const string kTabKeyBindings = "TabKeyBindings";

    // V424: Settings Restructuring — neue Gruppen
    public const string kGroupGeneral = "GroupGeneral";

    public const string kGroupIntersectionDefaults = "GroupIntersectionDefaults";

    public const string kGroupFeatures = "GroupFeatures";

    public const string kGroupSimulation = "GroupSimulation";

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

    // V427.0: Flow Rivers Toggle (PROTOTYP) — schaltet das Overlay-System live.
    // Startet NIE automatisch: force-off im Konstruktor nach V426.114-Muster (Flow-Rivers-Guide 7f).
    [SettingsUISection(kTabGeneral, kGroupFeatures)]
    [SettingsUIHideByCondition(typeof(Settings), "IsCompatibilityMode")]
    public bool m_FlowRiversEnabledOption
    {
        get
        {
            return m_FlowRivers;
        }
        set
        {
            m_FlowRivers = value;
            // Live schalten — World-Zugriff im Settings-Setter ist etabliertes Muster (vgl. m_ForceNodeUpdate).
            // Voll null-gesichert: Setter kann waehrend LoadSettings im Konstruktor laufen (V423-Recovery-Pfad!).
            var gameManager = Game.SceneFlow.GameManager.instance;
            if (Mod.m_World != null && gameManager != null && gameManager.gameMode == Game.GameMode.Game)
            {
                Mod.m_World.GetOrCreateSystemManaged<Systems.FlowRivers.FlowRiversSystem>().Enabled = value;
            }
            // V427.2 (F2): Offenes Ingame-Panel sofort synchronisieren (Muster m_MainPanelBinding, s.o. m_SuppressCanaryWarning)
            Systems.UI.UISystem.m_FlowRiversStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_FlowRivers { get; set; }

    // V441.6 (PERSISTENZ-AUDIT) / V442.26 [T10-2] (Zessons: "Anzeige-Toggles bei jedem Load
    // aus") / V442.40: Von den Flow-Rivers-Panel-Optionen ueberlebt nur noch EINE PRAEFERENZ
    // den Neustart — die Farbenblind-Palette (Zugaenglichkeit). Versteckt (kein Options-UI —
    // das Ingame-Panel ist die Bedienoberflaeche), in der .coc-Datei persistiert; geschrieben
    // vom Panel-Trigger-Handler (UISystem.FlowRiversBindings, ApplyAndSave pro Klick,
    // N25-Praezedenz TransitOperationsSystem:503), gelesen einmalig beim Load
    // (FlowRiversSystem.OnGameLoadingComplete — Setter clampt dort). KEIN Zeit-Slider
    // ("Jetzt"-Start, V441.8).
    // V442.40 (Zessons-Entscheid): der FARBMODUS ist SESSION-STATE geworden (jede Session startet
    // mit "Verkehrslage") — nicht mehr geschrieben, nicht mehr gelesen. Das Property bleibt aus
    // demselben Grund wie die vier Toggle-Properties unten deklariert (Loader-Verhalten bei
    // unbekannten Keys nicht belegt); persistent ist damit nur noch m_FlowRiversColorblind.
    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public int m_FlowRiversColorMode { get; set; }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_FlowRiversColorblind { get; set; }

    // V442.26 [T10-2]: Die vier ANZEIGE-Toggles (Nur-Probleme, Leere-ausblenden, Gruene Welle,
    // Ziel-Hotspots) sind SESSION-STATE — beim Load hart aus, nicht mehr geschrieben, nicht mehr
    // gelesen (Wurzel der Testrunde-10-Beobachtung "Hotspots beim naechsten Start einfach an").
    // Die Properties BLEIBEN bewusst deklariert: ~200k bestehende .coc-Dateien tragen die
    // Keys, und das Verhalten des Colossal-Settings-Loaders bei unbekannten Keys ist hier
    // nicht belegt — ein totes Feld ist billiger als ein Load-Risiko. Ihr Wert ist ohne Leser
    // bedeutungslos (SetDefaults haelt sie false).
    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_FlowRiversProblemsOnly { get; set; }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_FlowRiversHideEmpty { get; set; }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_FlowRiversShowGreenWave { get; set; }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public bool m_FlowRiversShowHotspots { get; set; }

    // V443.5: Conflict-Hinweis in den Mod-Options (Zessons [3]) — sichtbar NUR wenn
    // IsPathfindingConflict() true (d.h. IsNoPathfindingConflict false => HideByCondition
    // versteckt ihn NICHT). Erklaert dem User warum die Slider ausgegraut sind.
    // SettingsUIMultilineText + readonly string = reines Text-Widget (Decomp
    // AutomaticSettings.cs:1109-1113: canRead && !canWrite => WidgetType.MultilineText).
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUIMultilineText("Media/Misc/Warning.svg")]
    [SettingsUIHideByCondition(typeof(Settings), nameof(IsNoPathfindingConflict))]
    public string PathfindingConflictWarning => ""; // V443.5: Loca via Options-Pipeline (Label+Desc Keys)

    // V442.53: Simulation parameters — Pathfinding cost scaling.
    // Slider 0-500 (Prozent): 100 = Vanilla, 0 = deaktiviert, 500 = 5x staerker.
    // Backed by hidden fields; setter appliziert live via PathfindCostModifierSystem.
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f)]
    [SettingsUIDisableByCondition(typeof(Settings), nameof(IsPathfindingConflict))] // V442.83 (Zessons [2]): konsistent zum Ingame-Panel
    public int m_UnsafeCrosswalkCostScaleOption
    {
        get => m_UnsafeCrosswalkCostScale;
        set
        {
            // V442.56: Clamp im Setter (Defense in Depth — zusaetzlich zum Clamp in ApplyCosts).
            m_UnsafeCrosswalkCostScale = System.Math.Clamp(value, 0, 500);
            // V442.83: Bei Konflikt schreibt ApplyCosts nichts (V442.61-Komplett-Deaktivierung);
            // der Wert wird trotzdem gespeichert und greift, sobald der Konflikt entfaellt.
            TryApplyPathfindCosts();
            // V442.55: 1:1 Sync — offenes Sim-Settings-Panel sofort aktualisieren
            Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public int m_UnsafeCrosswalkCostScale { get; set; }

    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f)]
    [SettingsUIDisableByCondition(typeof(Settings), nameof(IsPathfindingConflict))] // V442.83
    public int m_UnsafeUTurnCostScaleOption
    {
        get => m_UnsafeUTurnCostScale;
        set
        {
            m_UnsafeUTurnCostScale = System.Math.Clamp(value, 0, 500);
            TryApplyPathfindCosts();
            Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public int m_UnsafeUTurnCostScale { get; set; }

    // V442.54: TurningCost — Comfort-Kosten fuer Abbiegen an Kreuzungen.
    // Vanilla-Default Comfort=1. Slider 0-500%, Default 100% = Vanilla.
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f)]
    [SettingsUIDisableByCondition(typeof(Settings), nameof(IsPathfindingConflict))] // V442.83
    public int m_TurningCostScaleOption
    {
        get => m_TurningCostScale;
        set
        {
            m_TurningCostScale = System.Math.Clamp(value, 0, 500);
            TryApplyPathfindCosts();
            Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public int m_TurningCostScale { get; set; }

    // V442.54: LaneCrossCost — Comfort-Kosten fuer Spurwechsel.
    // Vanilla-Default Comfort=2. Slider 0-500%, Default 100% = Vanilla.
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f)]
    [SettingsUIDisableByCondition(typeof(Settings), nameof(IsPathfindingConflict))] // V442.83
    public int m_LaneCrossCostScaleOption
    {
        get => m_LaneCrossCostScale;
        set
        {
            m_LaneCrossCostScale = System.Math.Clamp(value, 0, 500);
            TryApplyPathfindCosts();
            Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(Settings), "IsTrue")]
    public int m_LaneCrossCostScale { get; set; }

    /// <summary>
    /// V442.53: Live-Anwendung der Pathfinding-Kosten bei Slider-Aenderung.
    /// Leichtgewichtig (1-2 Prefab-Entities), kein ApplyAndSave — im Slider-Drag-Pfad sicher.
    /// V442.83: ApplyCosts ist parameterlos; bei Fremd-Mod-Konflikt schreibt es nichts
    /// (V442.61-Komplett-Deaktivierung — die V442.60-m_LastApplied-Mechanik ist entfernt).
    /// </summary>
    private void TryApplyPathfindCosts()
    {
        var gameManager = Game.SceneFlow.GameManager.instance;
        // V442.56: GameOrEditor statt nur Game — konsistent mit OnGameLoadingComplete
        // (Editor-Nutzer koennen Pathfinding-Slider ebenfalls live anpassen).
        if (Mod.m_World != null && gameManager != null && (gameManager.gameMode & Game.GameMode.GameOrEditor) != 0)
        {
            Mod.m_World.GetOrCreateSystemManaged<Systems.PathfindCostModifierSystem>().ApplyCosts();
        }
    }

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

        // V427.0: Flow Rivers startet NIE automatisch (Guide 7f: Overlay-Sichtbarkeit ist Session-State).
        m_FlowRivers = false;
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
        m_FlowRivers = false;  // V427.0: Flow Rivers default off (Prototyp)
        // V441.6: Panel-Options-Defaults (Geschwindigkeit, keine Filter — der bisherige Session-Start)
        m_FlowRiversColorMode = 0;
        m_FlowRiversProblemsOnly = false;
        m_FlowRiversHideEmpty = false;
        m_FlowRiversColorblind = false;
        m_FlowRiversShowGreenWave = false;
        m_FlowRiversShowHotspots = false;
        m_UnsafeCrosswalkCostScale = 100; // V442.53: 100% = Vanilla (Behaviour 100)
        m_UnsafeUTurnCostScale = 100;     // V442.53: 100% = Vanilla (Behaviour 50)
        m_TurningCostScale = 100;         // V442.54: 100% = Vanilla (Comfort 1)
        m_LaneCrossCostScale = 100;       // V442.54: 100% = Vanilla (Comfort 2)
        m_SuppressCanaryWarningVersion = "";
        m_CompatibilityMode = false; // V426.108 (SET-1): Ensure default is off
    }

    public override void Apply()
    {
        base.Apply();
        // V442.57: Catch-All fuer JEDEN Settings-Pfad der nicht ueber die Option-Setter laeuft.
        // Decomp SharedSettings.cs: Reset() ruft SetDefaults() + ApplyAndSave() — SetDefaults
        // setzt die Backing-Fields DIREKT (nicht ueber die Setter), daher kein TryApplyPathfindCosts
        // im Setter-Pfad. Ohne diesen Apply-Hook bleiben die Prefab-Entities nach einem Options-
        // Menue-Reset auf den alten Kosten bis zum naechsten Game-Load.
        // TryApplyPathfindCosts hat eigene Guards (World/GameMode) — sicher bei jedem Aufruf.
        TryApplyPathfindCosts();
        Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
    }

    // V442.48 (N2): Settings-Zusammenfassung fuer Diagnose (Boot-Zeile + Aenderungserkennung).
    // Nur USER-SICHTBARE Einstellungen; versteckte/Session-State-Felder bewusst ausgespart.
    private string m_LastSettingsSummary;

    /// <summary>
    /// V442.48 (N2): Gibt einen kompakten Einzeiler aller relevanten Settings zurueck.
    /// </summary>
    public string GetSettingsSummary()
    {
        return $"Locale={m_Locale}, Compat={m_CompatibilityMode}, " +
               $"SplitPhase={m_DefaultSplitPhasing}, GreenKerb={m_DefaultAlwaysGreenKerbsideTurn}, " +
               $"ExclPed={m_DefaultExclusivePedestrian}, ChartSmooth={m_ChartSmoothedDefault}, " +
               $"DepotZones={m_DepotZonesEnabled}, Colorblind={m_FlowRiversColorblind}, " +
               $"CWCost={m_UnsafeCrosswalkCostScale}%, UTCost={m_UnsafeUTurnCostScale}%, " +
               $"TurnCost={m_TurningCostScale}%, LCCost={m_LaneCrossCostScale}%";
    }

    /// <summary>
    /// V442.48 (N2): Loggt den Settings-Zustand als INFO-Zeile.
    /// - Beim ersten Aufruf (Boot): kompletter Snapshot.
    /// - Bei Folgeaufrufen: NUR wenn sich etwas geaendert hat (kein Spam).
    /// Passt zur Logging-Policy (INFO = Boot + persistenzwirksame Aktionen).
    /// </summary>
    public void LogSettingsDiffIfChanged()
    {
        string current = GetSettingsSummary();
        if (m_LastSettingsSummary == null)
        {
            // Erster Aufruf (Boot)
            Mod.LogInfo($"[TTE-Settings] {current}");
            m_LastSettingsSummary = current;
        }
        else if (current != m_LastSettingsSummary)
        {
            Mod.LogInfo($"[TTE-Settings] Changed: {current}");
            m_LastSettingsSummary = current;
        }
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

    /// <summary>
    /// V442.83 (Zessons [2]): Disable-Condition fuer die 4 Pathfinding-Slider im
    /// Options-Menue — konsistent zum Ingame-Panel (dort graut das disabled-Feld des
    /// SimSettings-Bindings die Slider aus, V442.61). True = Fremd-Pathfinding-Mod
    /// erkannt (Assembly-Scan laeuft seit V442.83 schon in OnCreate, damit die Anzeige
    /// bereits im HAUPTMENUE stimmt; Value-Drift-Erkennung kommt nach dem ersten
    /// Game-Load dazu). Fail-safe: System nicht vorhanden -> false (Slider aktiv).
    /// </summary>
    public bool IsPathfindingConflict()
    {
        // V443.12: Static flag statt System-Lookup — Mod.m_World ist im Hauptmenue null,
        // aber der Assembly-Scan (PathfindCostModifierSystem.OnCreate → DetectConflictingMods)
        // laeuft BEVOR das Menue erscheint und setzt Mod.HasPathfindingConflict.
        // Das Flag wird bei jedem Game-Load + Watchdog-Tick aktualisiert.
        return Mod.HasPathfindingConflict;
    }

    /// <summary>V443.5: Inverse von IsPathfindingConflict — HideByCondition versteckt den
    /// Warnung-Text wenn es KEINEN Konflikt gibt (d.h. zeigt ihn nur bei Konflikt).
    /// Fail-safe: true (= kein Konflikt) -> Text versteckt.</summary>
    public bool IsNoPathfindingConflict()
    {
        return !IsPathfindingConflict();
    }
}