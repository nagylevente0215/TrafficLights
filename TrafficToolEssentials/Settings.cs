using System.Reflection;
using Colossal.IO.AssetDatabase;
using Game.Input;
using Game.Modding;
using Game.SceneFlow;
using Game.Settings;
using Game.UI.Widgets;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials;

// V443.29 (Plan C Phase 1): Datei+Block+Klasse umbenannt (F-2/F-3/F-4).
// KRITISCH: kLegacyBlockName MUSS als Literal "Settings" bleiben — bestimmt das
// NamedAsset der ~232k Bestands-.coc-Dateien. NIE nameof verwenden!
[FileLocation("ModsSettings/C2VM.TrafficToolEssentials/TrafficToolEssentials")]
[SettingsUITabOrder(kTabGeneral, kTabKeyBindings)]
[SettingsUIGroupOrder(kGroupGeneral, kGroupIntersectionDefaults, kGroupFeatures, kGroupSimulation, kGroupAdvanced, kGroupAbout, kGroupKeyBindingGeneral, kGroupKeyBindingTrafficCenter, kGroupKeyBindingFeatures, kGroupKeyBindingReset)] // V444.2: ServiceTimeWindows ENTFERNT (jetzt pro Savegame auf ECS Manager-Entity, nicht mehr in .coc)
[SettingsUIShowGroupName]
public class TrafficToolEssentialsSettings : ModSetting
{
    // V443.29: Settings-Migration Konstanten
    public const string kSettingsBlockName = "TrafficToolEssentials Settings";
    public const string kLegacyBlockName = "Settings"; // LITERAL — NIE nameof (232k Bestandsdateien!)
    public const string kLegacyRelativePath = "ModsSettings/C2VM.TrafficToolEssentials/Settings.coc";
    public const string kNewRelativePath = "ModsSettings/C2VM.TrafficToolEssentials/TrafficToolEssentials.coc";

    public const string kTabGeneral = "TabGeneral";

    public const string kTabKeyBindings = "TabKeyBindings";

    // V424: Settings Restructuring — neue Gruppen
    public const string kGroupGeneral = "GroupGeneral";

    public const string kGroupIntersectionDefaults = "GroupIntersectionDefaults";

    public const string kGroupFeatures = "GroupFeatures";

    public const string kGroupSimulation = "GroupSimulation";

    // V444.0: Service Time Windows — Zeitfenster fuer Service-Fahrzeuge (Traffic Rules)
    public const string kGroupServiceTimeWindows = "GroupServiceTimeWindows";

    public const string kGroupAdvanced = "GroupAdvanced";

    public const string kGroupAbout = "GroupAbout";

    // V443.31: Tastenbelegungs-Tab in drei Gruppen (Allgemein / Verkehrsleitzentrale / Funktionen).
    // Gruppen-Namen sind reine Bausteine der Loca-ID (Options.GROUP[...]) und werden NICHT in der
    // .coc-Datei persistiert — die Umbenennung von "GroupMainPanel" ist fuer Bestandsdateien folgenlos.
    public const string kGroupKeyBindingGeneral = "GroupKeyBindingGeneral";

    public const string kGroupKeyBindingTrafficCenter = "GroupKeyBindingTrafficCenter";

    public const string kGroupKeyBindingFeatures = "GroupKeyBindingFeatures";

    public const string kGroupKeyBindingReset = "GroupKeyBindingReset";

    // Action-Namen der Hotkeys. ACHTUNG: Der Name wird als Teil des ProxyBinding-Werts in der .coc-Datei
    // persistiert (ModSetting.CreateBinding -> ProxyBinding.actionName) — nach einem Release NIE umbenennen,
    // sonst verlieren User ihre Belegung.
    public const string kKeyboardBindingMainPanelToggle = "KeyboardBindingMainPanelToggle";

    public const string kKeyboardBindingIntersectionTool = "KeyboardBindingIntersectionTool";

    // V443.31: Verkehrsleitzentrale (ein Hotkey je Reiter) + Funktions-Fenster
    public const string kKeyboardBindingOverviewTab = "KeyboardBindingOverviewTab";

    public const string kKeyboardBindingTransitTab = "KeyboardBindingTransitTab";

    public const string kKeyboardBindingIndividualTab = "KeyboardBindingIndividualTab";

    public const string kKeyboardBindingIntersectionsTab = "KeyboardBindingIntersectionsTab";

    public const string kKeyboardBindingFlowRiversToggle = "KeyboardBindingFlowRiversToggle";

    public const string kKeyboardBindingSimSettingsToggle = "KeyboardBindingSimSettingsToggle";

    // V444.0: Service Time Window Mode — Off/Adaptive/Manual pro Service-Typ
    public enum ServiceTimeWindowMode { Off = 0, Adaptive = 1, Manual = 2 }

    // V445.3: Button-Position — Toolbar (traditionell) oder Universal Mod Menu
    public enum ButtonPositionMode { Toolbar = 0, UniversalModMenu = 1 }

    public struct Values
    {
        public bool m_DefaultSplitPhasing;

        public bool m_DefaultAlwaysGreenKerbsideTurn;

        public bool m_DefaultExclusivePedestrian;

        public bool m_ChartSmoothedDefault;

        /// <summary>V443.48: Extra Clear Time — effektive Ending-Zusatz-Ticks (0 wenn deaktiviert).</summary>
        public int m_ExtraClearTicks;

        public Values(TrafficToolEssentialsSettings settings)
        {
            m_DefaultSplitPhasing = settings.m_DefaultSplitPhasing;
            m_DefaultAlwaysGreenKerbsideTurn = settings.m_DefaultAlwaysGreenKerbsideTurn;
            m_DefaultExclusivePedestrian = settings.m_DefaultExclusivePedestrian;
            m_ChartSmoothedDefault = settings.m_ChartSmoothedDefault;
            m_ExtraClearTicks = settings.m_ExtraClearTimeEnabled ? System.Math.Clamp(settings.m_ExtraClearTimeTicks, 0, 5) : 0;
        }
    }

    [SettingsUISection(kTabGeneral, kGroupGeneral)]
    [SettingsUIDropdown(typeof(TrafficToolEssentialsSettings), "GetLanguageValues")]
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

    // V443.18: TTE Panel-Transparenz (entkoppelt von Vanilla-UI-Transparenz)
    // 0 = voll opak (Default ab 3.2.1), 100 = komplett durchsichtig.
    // Persistiert im .coc (wie alle Settings — kein Extra-Code).
    [SettingsUISection(kTabGeneral, kGroupGeneral)]
    [SettingsUISlider(min = 0f, max = 100f, step = 5f, unit = "percentage", updateOnDragEnd = true)] // V443.25 (F-5)
    public int m_PanelTransparencyOption
    {
        get => m_PanelTransparency;
        set
        {
            m_PanelTransparency = System.Math.Clamp(value, 0, 100);
            Systems.UI.UISystem.m_PanelTransparencyBinding?.Update();
        }
    }
    private int m_PanelTransparency = 0;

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

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_CompatibilityMode { get; private set; }

    // V445.3: Button-Position (Toolbar oder Universal Mod Menu).
    // Wirkt nach Neustart (GetterValueBinding wird nicht manuell gepusht).
    [SettingsUISection(kTabGeneral, kGroupGeneral)]
    public ButtonPositionMode m_ButtonPositionOption
    {
        get => m_ButtonPosition;
        set
        {
            // Clamp auf gueltige Werte (korrupte .coc koennte ungueltige Enum-Werte liefern)
            m_ButtonPosition = (value >= ButtonPositionMode.Toolbar && value <= ButtonPositionMode.UniversalModMenu)
                ? value : ButtonPositionMode.Toolbar;
        }
    }
    public ButtonPositionMode m_ButtonPosition { get; private set; } = ButtonPositionMode.Toolbar;

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    public string m_ReleaseChannel => IsNotCanary() ? "Stable/Custom" : "Canary";

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    public string m_TleVersion => Mod.m_InformationalVersion.Substring(0, System.Math.Min(20, Mod.m_InformationalVersion.Length));

    [SettingsUISection(kTabGeneral, kGroupAbout)]
    public string m_LaneSystemVersion => C2VM.CommonLibraries.LaneSystem.Mod.m_InformationalVersion.Substring(0, System.Math.Min(20, C2VM.CommonLibraries.LaneSystem.Mod.m_InformationalVersion.Length));

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsCompatibilityMode")]
    public bool m_DefaultSplitPhasing { get; set; }

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsCompatibilityMode")]
    public bool m_DefaultAlwaysGreenKerbsideTurn { get; set; }

    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsCompatibilityMode")]
    public bool m_DefaultExclusivePedestrian { get; set; }

    // V130: Debug logging option - controls verbose logging for Green Wave and other debug messages
    [SettingsUISection(kTabGeneral, kGroupAdvanced)]
    public bool m_DebugLogging { get; set; }

    // V400.55: Depot Zones Global Toggle — eigene Gruppe in Settings UI
    [SettingsUISection(kTabGeneral, kGroupFeatures)]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsCompatibilityMode")]
    public bool m_DepotZonesEnabled { get; set; }

    // V427.0: Flow Rivers Toggle (PROTOTYP) — schaltet das Overlay-System live.
    // Startet NIE automatisch: force-off im Konstruktor nach V426.114-Muster (Flow-Rivers-Guide 7f).
    [SettingsUISection(kTabGeneral, kGroupFeatures)]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsCompatibilityMode")]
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
            // Voll null-gesichert: Setter laeuft waehrend LoadSettings im Konstruktor — im NORMALEN Load-Pfad,
            // nicht nur im Recovery-Fall (V443.26-Korrektur, stale seit V427.0): der Colossal-JSON-Decoder
            // schreibt jeden Datei-Key per Reflection ueber den Setter (JSON.cs DecodeObject ->
            // SetMemberValue -> GetSetMethod(nonPublic:true)). Wirft ein Setter, faengt LoadSettings die
            // Exception (nur WARN) — aber alle NACHFOLGENDEN Keys desselben Blocks bleiben ungeladen.
            // Deshalb sind die Null-Guards hier keine Kuer, sondern Pflicht.
            var gameManager = Game.SceneFlow.GameManager.instance;
            if (Mod.m_World != null && gameManager != null && gameManager.gameMode == Game.GameMode.Game)
            {
                // V443.38: nicht mehr Enabled direkt — das System kombiniert Feature (dieses Property) und
                // die Standalone-Welle des GW-Dashboards (FlowRiversSystem.RefreshEnabled, eine Formel-Quelle).
                Mod.m_World.GetOrCreateSystemManaged<Systems.FlowRivers.FlowRiversSystem>().SetFeatureEnabled(value);
            }
            // V427.2 (F2): Offenes Ingame-Panel sofort synchronisieren (Muster m_MainPanelBinding, s.u. m_SuppressCanaryWarning)
            Systems.UI.UISystem.m_FlowRiversStateBinding?.Update();
            // V443.38 (M-1 GW-Dashboard-Audit): Dashboard-Binding pushen damit flowRiversOn sofort aktuell ist.
            Systems.UI.UISystem.m_GwDashboardStateBinding?.Update();
        }
    }

    // V443.26 (F-7): Setter NICHT public — der Colossal-JSON-Encoder schreibt nur Properties mit
    // public Getter UND public Setter (Decomp Colossal.Json/Extensions.cs:429), d.h. das Backing-
    // Property landete bisher als DUPLIKAT neben m_FlowRiversEnabledOption in der .coc-Datei
    // (Zessons' Datei: "m_FlowRivers": false direkt unter "m_FlowRiversEnabledOption"). Hier
    // `internal` statt `private`, weil FlowRiversSystem.OnGamePreload das Feld bewusst direkt
    // zuruecksetzt (Compiler-Beweis beim Umbau). Load-Seite unveraendert: der Decoder findet auch
    // nicht-public Setter (SetMemberValue -> GetSetMethod(nonPublic:true)), Bestands-Dateien mit
    // dem alten Duplikat-Key laden also weiter — Wert ist ohnehin identisch.
    // Bekannte Grenze (DiffUtility.DiffWithPersistent :220-236): beim Save uebernimmt die Engine
    // jeden ALTEN Datei-Key, dessen Property noch public LESBAR ist — der Duplikat-Key verschwindet
    // damit nur bei Neuinstallationen, bei Bestandsusern bleibt er (harmlos, konsistent).
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_FlowRivers { get; internal set; }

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
    // unbekannten Keys — seit V443.26 BELEGT, s. dort); persistent ist damit nur noch m_FlowRiversColorblind.
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_FlowRiversColorMode { get; set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_FlowRiversColorblind { get; set; }

    // V442.26 [T10-2]: Die vier ANZEIGE-Toggles (Nur-Probleme, Leere-ausblenden, Gruene Welle,
    // Ziel-Hotspots) sind SESSION-STATE — beim Load hart aus, nicht mehr geschrieben, nicht mehr
    // gelesen (Wurzel der Testrunde-10-Beobachtung "Hotspots beim naechsten Start einfach an").
    // Die Properties BLEIBEN bewusst deklariert: ~200k bestehende .coc-Dateien tragen die
    // Keys. V443.26-Nachtrag — das Loader-Verhalten ist jetzt am Decomp BELEGT: unbekannte
    // Keys werden vom Decoder STILL uebersprungen (Colossal.Json/JSON.cs DecodeObject:624-643,
    // TryGetDecodableMember liefert false -> kein Throw, kein Log) und beim naechsten Save aus
    // der Datei ENTFERNT (DiffUtility.DiffWithPersistent:220-223: kein public-lesbares Property
    // -> Key faellt weg). Die Felder koennten also gefahrlos entfallen — das ist eine
    // Zessons-Entscheidung, hier nur der Beleg. Ihr Wert ist ohne Leser bedeutungslos
    // (V443.25-Korrektur: SetDefaults laeuft VOR LoadSettings, die Datei ueberschreibt den
    // Default — der Wert kann also true sein, ist aber ohne Leser wirkungslos).
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_FlowRiversProblemsOnly { get; set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_FlowRiversHideEmpty { get; set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_FlowRiversShowGreenWave { get; set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_FlowRiversShowHotspots { get; set; }

    // V443.5: Conflict-Hinweis in den Mod-Options (Zessons [3]) — sichtbar NUR wenn
    // IsPathfindingConflict() true (d.h. IsNoPathfindingConflict false => HideByCondition
    // versteckt ihn NICHT). Erklaert dem User warum die Slider ausgegraut sind.
    // SettingsUIMultilineText + readonly string = reines Text-Widget (Decomp
    // AutomaticSettings.cs:1109-1113: canRead && !canWrite => WidgetType.MultilineText).
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUIMultilineText("Media/Misc/Warning.svg")]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), nameof(IsNoPathfindingConflict))]
    public string PathfindingConflictWarning => ""; // V443.5: Loca via Options-Pipeline (Label+Desc Keys)

    // V442.53: Simulation parameters — Pathfinding cost scaling.
    // Slider 0-500 (Prozent): 100 = Vanilla, 0 = deaktiviert, 500 = 5x staerker.
    // Backed by versteckten Backing-Properties (HideByCondition IsTrue, seit V443.26 private set);
    // setter appliziert live via PathfindCostModifierSystem.
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f, unit = "percentage", updateOnDragEnd = true)] // V443.25 (F-5)
    [SettingsUIDisableByCondition(typeof(TrafficToolEssentialsSettings), nameof(IsPathfindingConflict))] // V442.83 (Zessons [2]): konsistent zum Ingame-Panel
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

    // V443.26 (F-7): private set — kein Encoder-Dump als Duplikat neben ...Option (Begruendung und
    // Grenzen s. m_FlowRivers). Alle Schreiber liegen in dieser Klasse (Option-Setter + SetDefaults);
    // externe Leser (PathfindCostModifierSystem.AreValuesAsExpected) brauchen nur den Getter.
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_UnsafeCrosswalkCostScale { get; private set; }

    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f, unit = "percentage", updateOnDragEnd = true)] // V443.25 (F-5)
    [SettingsUIDisableByCondition(typeof(TrafficToolEssentialsSettings), nameof(IsPathfindingConflict))] // V442.83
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

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_UnsafeUTurnCostScale { get; private set; } // V443.26 (F-7), s. m_UnsafeCrosswalkCostScale

    // V442.54: TurningCost — Comfort-Kosten fuer Abbiegen an Kreuzungen.
    // Vanilla-Default Comfort=1. Slider 0-500%, Default 100% = Vanilla.
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f, unit = "percentage", updateOnDragEnd = true)] // V443.25 (F-5)
    [SettingsUIDisableByCondition(typeof(TrafficToolEssentialsSettings), nameof(IsPathfindingConflict))] // V442.83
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

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_TurningCostScale { get; private set; } // V443.26 (F-7), s. m_UnsafeCrosswalkCostScale

    // V442.54: LaneCrossCost — Comfort-Kosten fuer Spurwechsel.
    // Vanilla-Default Comfort=2. Slider 0-500%, Default 100% = Vanilla.
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    [SettingsUISlider(min = 0f, max = 500f, step = 10f, unit = "percentage", updateOnDragEnd = true)] // V443.25 (F-5)
    [SettingsUIDisableByCondition(typeof(TrafficToolEssentialsSettings), nameof(IsPathfindingConflict))] // V442.83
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

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_LaneCrossCostScale { get; private set; } // V443.26 (F-7), s. m_UnsafeCrosswalkCostScale

    // V443.48: Extra Clear Time — verlaengert die Gelb-Phase (Ending-State) pro Phasenwechsel.
    // Im Ending-State gilt SafeStop: Fahrzeuge in der Kreuzung duerfen raus, keine neuen rein.
    // Checkbox aktiviert/deaktiviert das Feature, Slider bestimmt die Dauer (1-5 TL-Ticks ≈ 1-5.3s).
    // Default: deaktiviert, Slider 1 (= bei Aktivierung sofort Vanilla-Gelb-Niveau fuer Custom-Phasen).
    // DynPhase-kompatibel, GW-kompatibel, kein Schema-Bump (Settings-Pipeline).
    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    public bool m_ExtraClearTimeEnabledOption
    {
        get => m_ExtraClearTimeEnabled;
        set
        {
            m_ExtraClearTimeEnabled = value;
            Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public bool m_ExtraClearTimeEnabled { get; private set; }

    [SettingsUISection(kTabGeneral, kGroupSimulation)]
    // V443.49: Slider 0-5 (nicht 1-5). 0 = Vanilla-Gelb (Basis 2 Ticks), 1-5 = Extra obendrauf.
    [SettingsUISlider(min = 0f, max = 5f, step = 1f, unit = "integer", updateOnDragEnd = true)]
    [SettingsUIDisableByCondition(typeof(TrafficToolEssentialsSettings), nameof(IsExtraClearTimeDisabled))]
    public int m_ExtraClearTimeTicksOption
    {
        get => m_ExtraClearTimeTicks;
        set
        {
            m_ExtraClearTimeTicks = System.Math.Clamp(value, 0, 5);
            Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
        }
    }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_ExtraClearTimeTicks { get; private set; }

    /// <summary>V443.48: Slider disabled wenn Extra Clear Time deaktiviert.</summary>
    public bool IsExtraClearTimeDisabled() => !m_ExtraClearTimeEnabled;

    // ═══════════════════════════════════════════════════════════════
    // V444.0: SERVICE TIME WINDOWS — Zeitfenster fuer Service-Fahrzeuge
    // Pro Service-Typ: Mode (Off/Adaptive/Manual) + von/bis Stunde (nur fuer Manual).
    // Mechanismus: Pre-Dispatch Cooldown Injection (ServiceRequest.m_Cooldown=2 blockiert
    // TickServiceRequest, SimulationUtils.cs:180-186). Decomp-belegt, Savegame-neutral.
    // ═══════════════════════════════════════════════════════════════

    // --- Garbage (Muellabfuhr) ---
    // V444.2: STW-Settings jetzt pro Savegame auf ECS Manager-Entity — Options-Menue-Eintraege versteckt.
    // Felder bleiben als Dead Code fuer .coc-Kompatibilitaet (alte Dateien lesen sich weiterhin ohne Fehler).
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public ServiceTimeWindowMode m_GarbageTimeWindowModeOption
    {
        get => m_GarbageTimeWindowMode;
        set { m_GarbageTimeWindowMode = value; Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public ServiceTimeWindowMode m_GarbageTimeWindowMode { get; private set; }

    // V444.0: From/To-Slider nur im Ingame-Panel, NICHT im Options-Menue (zu viel Platz, Jens [1])
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_GarbageWindowFromHourOption
    {
        get => m_GarbageWindowFromHour;
        set { m_GarbageWindowFromHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_GarbageWindowFromHour { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_GarbageWindowToHourOption
    {
        get => m_GarbageWindowToHour;
        set { m_GarbageWindowToHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_GarbageWindowToHour { get; private set; }

    public bool IsGarbageWindowNotManual() => m_GarbageTimeWindowMode != ServiceTimeWindowMode.Manual;

    // --- Post (Briefzustellung) ---
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")] // V444.2: versteckt (ECS)
    public ServiceTimeWindowMode m_PostTimeWindowModeOption
    {
        get => m_PostTimeWindowMode;
        set { m_PostTimeWindowMode = value; Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public ServiceTimeWindowMode m_PostTimeWindowMode { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PostWindowFromHourOption
    {
        get => m_PostWindowFromHour;
        set { m_PostWindowFromHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PostWindowFromHour { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PostWindowToHourOption
    {
        get => m_PostWindowToHour;
        set { m_PostWindowToHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PostWindowToHour { get; private set; }

    public bool IsPostWindowNotManual() => m_PostTimeWindowMode != ServiceTimeWindowMode.Manual;

    // --- Maintenance (Strassenwartung) ---
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")] // V444.2: versteckt (ECS)
    public ServiceTimeWindowMode m_MaintenanceTimeWindowModeOption
    {
        get => m_MaintenanceTimeWindowMode;
        set { m_MaintenanceTimeWindowMode = value; Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public ServiceTimeWindowMode m_MaintenanceTimeWindowMode { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_MaintenanceWindowFromHourOption
    {
        get => m_MaintenanceWindowFromHour;
        set { m_MaintenanceWindowFromHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_MaintenanceWindowFromHour { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_MaintenanceWindowToHourOption
    {
        get => m_MaintenanceWindowToHour;
        set { m_MaintenanceWindowToHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_MaintenanceWindowToHour { get; private set; }

    public bool IsMaintenanceWindowNotManual() => m_MaintenanceTimeWindowMode != ServiceTimeWindowMode.Manual;

    // --- Police Patrol (Polizeistreife) ---
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")] // V444.2: versteckt (ECS)
    public ServiceTimeWindowMode m_PolicePatrolTimeWindowModeOption
    {
        get => m_PolicePatrolTimeWindowMode;
        set { m_PolicePatrolTimeWindowMode = value; Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public ServiceTimeWindowMode m_PolicePatrolTimeWindowMode { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PolicePatrolWindowFromHourOption
    {
        get => m_PolicePatrolWindowFromHour;
        set { m_PolicePatrolWindowFromHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PolicePatrolWindowFromHour { get; private set; }

    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PolicePatrolWindowToHourOption
    {
        get => m_PolicePatrolWindowToHour;
        set { m_PolicePatrolWindowToHour = System.Math.Clamp(value, 0, 23); Systems.UI.UISystem.m_SimSettingsStateBinding?.Update(); }
    }
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsTrue")]
    public int m_PolicePatrolWindowToHour { get; private set; }

    public bool IsPolicePatrolWindowNotManual() => m_PolicePatrolTimeWindowMode != ServiceTimeWindowMode.Manual;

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

    // V443.26 (F-6): BUTTON = set-only (Vorbild m_ResetBindings unten und Vanilla resetSettings/
    // resetTutorials). Mit Getter wurde das Property als "m_ForceNodeUpdate": false in die .coc-Datei
    // serialisiert (Encoder verlangt nur get+set public) und beim naechsten Load rief der Decoder den
    // SETTER auf — d.h. jeder Spielstart feuerte den Button (im Hauptmenue harmlos, weil die Query leer
    // ist, aber ein Mechanismus, der nur zufaellig nichts tat). Ohne Getter: Encoder ueberspringt
    // (Extensions.cs:424 !CanRead), Persist-Merge wirft den Alt-Key beim naechsten Save raus
    // (DiffWithPersistent:221 !CanRead). Der Options-Widget-Pfad prueft canRead fuer
    // BoolButtonWithConfirmation NICHT (AutomaticSettings.cs:1053-1058 + :1169-1191).
    // Der `if (!value) return;`-Guard deckt den Button-Klick ab (uebergibt immer true, AutomaticSettings.cs:1180).
    // V443.30-KORREKTUR (stale seit V443.26 — hier stand: "der Guard deckt die UEBERGANGSPHASE, Bestands-Dateien
    // tragen den Alt-Key bis zum ersten Save"): Beim Load des Alt-Keys wird der Setter NIE erreicht. Der Decoder
    // liest VOR jedem Setter-Aufruf den aktuellen Wert ueber den GETTER (Colossal.Json/JSON.cs DecodeObject:629
    // -> Odin TypeExtensions.GetMemberValue:1289 = GetGetMethod(true).Invoke, OHNE Null-Pruefung — SetMemberValue
    // :1304 prueft den Setter, GetMemberValue den Getter nicht), und TryGetDecodableMember:676 laesst set-only
    // Properties durch (prueft nur CanWrite). Ergebnis bei JEDER Bestandsdatei mit "m_ForceNodeUpdate": false:
    // NACKTE NullReferenceException mitten im Block (kein TargetInvocationException-Wrapper, der Fehler faellt vor
    // dem Invoke), alle NACHFOLGENDEN Keys — hier die Keybindings (damals zwei, seit V443.31 acht) — bleiben ungeladen, [AfterDecode]
    // ApplyKeyBindings laeuft nicht. Im Engine-Pfad (LoadSettings) still verschluckt (WARN nur in
    // Logs/FileSystem.log), im V443.29-Import ungekapselt sichtbar geworden (Zessons-Log 2026-09-03: alle Werte bis
    // m_LaneCrossCostScaleOption gesetzt, danach NullRef; Mess-Beweis mit den echten Spiel-DLLs identisch).
    // FIX: [Colossal.Json.Exclude] — der Decoder ueberspringt den Key still (JSON.cs:676), der Encoder schrieb ihn
    // ohnehin nicht (Extensions.cs:424 !CanRead), DiffWithPersistent:221 entfernt den Alt-Key beim naechsten Save
    // wie bisher, und die Options-UI kennt das Attribut nicht (AutomaticSettings.GetWidgetType:1053 prueft nur
    // SettingsUIButton + canRead/canWrite). Vorbild: Setting.builtIn (Setting.cs:21), ProxyBinding.path.
    [Colossal.Json.Exclude] // V443.30
    [SettingsUISection(kTabGeneral, kGroupIntersectionDefaults)]
    [SettingsUIButton]
    [SettingsUIConfirmation(null, null)]
    [SettingsUIDisableByCondition(typeof(TrafficToolEssentialsSettings), "IsNotInGame")]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsCompatibilityMode")]
    public bool m_ForceNodeUpdate
    {
        set
        {
            if (!value)
            {
                return;
            }
            // V445.4 (Audit M-6): EntityManager.CreateEntityQuery ist — anders als SystemBase.GetEntityQuery —
            // NICHT gecacht und muss disposed werden (Vanilla-Muster: Decomp OutsideConnectionInitializeSystem.cs:275
            // "entityQuery.Dispose()"); vorher ein Query-Leak pro Klick (der Kompat-Toggle ruft diesen Setter ebenfalls).
            using EntityQuery entityQuery = Mod.m_World.EntityManager.CreateEntityQuery(ComponentType.ReadOnly<Game.Net.TrafficLights>());
            Mod.m_World.EntityManager.AddComponent<Game.Common.Updated>(entityQuery);
        }
    }

    [Colossal.Json.Exclude] // V443.30: Alt-Key-Immunitaet, Begruendung s. m_ForceNodeUpdate
    [SettingsUISection(kTabGeneral, kGroupAbout)]
    [SettingsUIButton]
    [SettingsUIConfirmation(null, null)]
    [SettingsUIHideByCondition(typeof(TrafficToolEssentialsSettings), "IsNotCanary")]
    public bool m_SuppressCanaryWarning
    {
        // V443.26 (F-6): Getter entfernt — set-only Button, Begruendung s. m_ForceNodeUpdate.
        // Der `value == true`-Guard schuetzt gegen einen Klick mit false. V443.30-Korrektur (hier stand: "war schon
        // immer der Schutz gegen das Load-Feuern"): gegen den Alt-Key schuetzte er NIE — der Decoder crasht am
        // Getter-Zugriff, bevor ein Setter laeuft (s. m_ForceNodeUpdate); das leistet erst [Exclude].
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

    // Hotkeys: alle Default = None (der User belegt selbst). Die Handler leben in UISystem.KeyBindings.cs.
    // Property-Name = JSON-Key in der .coc-Datei; get+set public ist Pflicht (Encoder/Decoder, s. V443.26/V443.30).
    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingMainPanelToggle)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingGeneral)]
    public ProxyBinding m_MainPanelToggleKeyboardBinding { get; set; }

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingIntersectionTool)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingGeneral)]
    public ProxyBinding m_IntersectionToolKeyboardBinding { get; set; }

    // V443.31: Verkehrsleitzentrale — Fenster oeffnen (falls zu) + Reiter wechseln (immer).
    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingOverviewTab)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingTrafficCenter)]
    public ProxyBinding m_OverviewTabKeyboardBinding { get; set; }

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingTransitTab)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingTrafficCenter)]
    public ProxyBinding m_TransitTabKeyboardBinding { get; set; }

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingIndividualTab)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingTrafficCenter)]
    public ProxyBinding m_IndividualTabKeyboardBinding { get; set; }

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingIntersectionsTab)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingTrafficCenter)]
    public ProxyBinding m_IntersectionsTabKeyboardBinding { get; set; }

    // V443.31: Funktions-Fenster — Verkehrsfluss (Feature AN + Fenster auf / AUS + Fenster zu),
    // Simulationseinstellungen (Ingame-Fenster auf/zu; NICHT die Mod-Options).
    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingFlowRiversToggle)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingFeatures)]
    public ProxyBinding m_FlowRiversToggleKeyboardBinding { get; set; }

    [SettingsUIKeyboardBinding(BindingKeyboard.None, kKeyboardBindingSimSettingsToggle)]
    [SettingsUISection(kTabKeyBindings, kGroupKeyBindingFeatures)]
    public ProxyBinding m_SimSettingsToggleKeyboardBinding { get; set; }

    [Colossal.Json.Exclude] // V443.30: hatte nie einen Getter, war also nie in einer Datei — Immunitaet vorsorglich, s. m_ForceNodeUpdate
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

    public TrafficToolEssentialsSettings(IMod mod) : base(mod)
    {
        SetDefaults();
        RegisterInOptionsUI();
        RegisterKeyBindings();
        
        // V443.26 (F-8) — EHRLICHE EINORDNUNG dieses try/catch (der V423-Kommentar unten versprach
        // "Recovery bei korrupter Datei"; das leistet er NICHT, die Engine deckt das selbst):
        //  - Korrupte/unparsebare .coc: scheitert schon beim Asset-Populate (DefaultAssetFactory.
        //    CreateSettingAssets, eigener try/catch) — der Block "Settings" existiert dann nicht, und
        //    LoadSettings legt still ein neues Asset ueber das FileLocation-Attribut an (Decomp
        //    Colossal.IO.AssetDatabase/AssetDatabase.cs:641-665). Kein Throw nach aussen.
        //  - Typ-/Wertfehler im JSON und werfende Property-Setter: LoadSettings faengt jede Exception
        //    pro Fragment selbst und loggt nur WARN (:629-638) — ebenfalls kein Throw nach aussen.
        //    V443.30-Hinweis: dieses WARN landet in Logs/FileSystem.log (AssetDatabase.log = LogManager.FileSystem,
        //    AssetDatabase.cs:92), NICHT in Player.log — dort suchen, wenn Werte "still" fehlen.
        //  - Der einzige nicht abgefangene Pfad ist der Fallback-Anlage-Pfad (AddEntryFromDatabase,
        //    I/O) — dafuer bleibt dieser Block als DEFENSE-IN-DEPTH stehen. Der Block-Name muss als
        //    Literal "Settings" bestehen bleiben (bestimmt das NamedAsset der ~232k Bestandsdateien);
        //    V443.29: kSettingsBlockName (NEUER Block) statt nameof — der Legacy-Block wird per Migration gelesen.
        try
        {
            AssetDatabase.global.LoadSettings(kSettingsBlockName, this); // V443.29: NEUER Block (nicht nameof! s. kLegacyBlockName)
        }
        catch (System.Exception ex)
        {
            // V423 (Einordnung s. V443.26 oben): Defaults sind aktiv (SetDefaults lief zuerst);
            // ApplyAndSave() laesst die Engine eine neue .coc-Datei schreiben (V443.35: koalesziert,
            // der Write folgt ~250 ms spaeter — die "saved"-Zeile im Log ist der Beleg).
            Mod.LogWarn($"[Settings Recovery] Failed to load settings, using defaults: {ex.Message}");
            try
            {
                ApplyAndSave();
                Mod.LogInfo("[Settings Recovery] Scheduled new settings file with defaults");
            }
            catch (System.Exception saveEx)
            {
                Mod.LogWarn($"[Settings Recovery] Could not save default settings: {saveEx.Message}");
            }
        }

        // V443.29 (Plan C Phase 1): Import aus alter Datei WENN die neue leer ist (Erststart nach Update).
        // Muss VOR den Session-State-Resets laufen (liest m_DebugLogging/m_FlowRivers aus alt).
        SettingsMigration.ImportLegacyIfNeeded(this);

        // V426.114: Debug-Logging IMMER deaktiviert beim Start — User muessen es explizit in den Settings aktivieren.
        // Verhindert, dass gespeicherte debug=true-Settings Prod-Logs vollmuellen.
        m_DebugLogging = false;

        // V427.0: Flow Rivers startet NIE automatisch (Guide 7f: Overlay-Sichtbarkeit ist Session-State).
        m_FlowRivers = false;

        // V443.29 (Plan C Phase 1): Spiegel + Geister + Boot-Log + Erst-Save
        SettingsMigration.FinishBoot(this);
    }

    // V443.29: Spiegel vor jedem Save nachfuehren (Downgrade-Sicherheit)
    // V443.35 (M-1, Persistierungs-Audit): DISK-WRITE KOALESZIERT. Reihenfolge = Setting.ApplyAndSave
    // (Decomp Game.Settings/Setting.cs:151-155: Apply(); await AssetDatabase.global.SaveSpecificSetting(
    // GetType().Name)) — nur laeuft der zweite Schritt ueber RequestCoalescedSave (s. dort). Apply bleibt
    // SOFORT (Live-Wirkung), und auch der Spiegel wird weiterhin SOFORT nachgefuehrt, nicht erst beim
    // Flush: der Quit-Save (SaveAllSettings) schreibt ihn aus Fragment.variant, und der darf nie hinter
    // dem Objektzustand liegen — sonst truege die Downgrade-Datei nach "Klick + sofort Beenden" den alten Wert.
    public override void ApplyAndSave()
    {
        SettingsMigration.OnBeforeApplyAndSave(this);
        Apply();
        RequestCoalescedSave();
    }

    // V443.35 (M-1): SAVE-KOALESZIERUNG — warum:
    // Die Engine haelt fuer ALLE Settings-Saves (Spiel, jeder Mod, der Quit-SaveAllSettings) EINE
    // TaskQueue "SaveSettings" mit cap=2 (Decomp Colossal.IO.AssetDatabase/AssetDatabase.cs:694/706/794;
    // Colossal.Core TaskQueue.Enqueue: num = laufende + wartende Tasks dieses Namens, enqueued wird NUR bei
    // num < cap — sonst passiert NICHTS: kein else, kein Log, kein Fehler, der Aufrufer bekommt ein
    // fertiges Task zurueck). Bisher rief jeder Slider-Release/Toggle-Klick sofort einen Save; bei drei
    // schnellen Klicks konnte der dritte (= der letzte Wert) still verworfen werden.
    // Loesung: Der Disk-Write wird um kSaveCoalesceMs nach dem LETZTEN Aufruf verzoegert und dann GENAU
    // EINMAL ausgefuehrt; kamen waehrend des Schreibens neue Aufrufe, folgt EINE weitere Runde. TTE hat
    // damit zu jeder Zeit hoechstens EINEN eigenen Save in der Queue. Der Quit-Pfad ist unberuehrt:
    // GameManager.TerminateGame → SaveAllSettings (Decomp GameManager.cs:788) schreibt jedes Fragment aus
    // seinem Objektzustand (source) bzw. variant — ein noch offenes Fenster verliert nichts, weil Apply
    // und Spiegel bereits gelaufen sind.
    // Frame-Takt: Colossal.Core.MainThreadDispatcher.WaitXFrames (Engine-Muster, TerminateGame :782) —
    // abgeschlossen aus GameManager.Update :713 AUSSERHALB des shouldUpdateManager-Blocks, also jeden
    // Frame auch im Hauptmenue, beim Laden und in der Pause; kein ECS-System, kein Timer-Thread.
    // Threading: alle Aufrufer laufen auf dem Main-Thread (UI-Trigger, Options-UI, System.OnUpdate,
    // Konstruktor/Boot), und await-Continuations kehren dorthin zurueck (Unity-SynchronizationContext;
    // die Engine baut selbst darauf: GameManager.cs:788-793 ruft nach `await ...SaveAllSettings()`
    // DestroyWorld()). WaitXFrames ist NICHT thread-safe (List ohne Lock, MainThreadDispatcher.cs:18/47) —
    // deshalb der isMainThread-Guard mit Fallback auf das alte Sofort-Verhalten; Flags volatile als
    // Defense-in-Depth. Beweiszahl im Log: "[TTE-Settings] saved (n request(s) -> 1 write, x ms)" —
    // bei schnellen Klicks MUSS n > 1 erscheinen; die WARN "continuation off main thread" darf NIE erscheinen.
    private const int kSaveCoalesceMs = 250;
    private long m_SaveDueTimestamp;          // Stopwatch-Ticks; Faelligkeit = letzter Aufruf + Fenster (nur Main-Thread)
    private volatile int m_SaveRequestSeq;    // Aufruf-Zaehler; Vergleich vor/nach dem Save erkennt neue Aenderungen
    private volatile bool m_SaveCycleRunning; // genau EIN Zyklus je Instanz
    private int m_SaveRequestsSinceFlush;     // Kennzahl fuers Log: "n request(s) -> 1 write" (nur Main-Thread)

    private void RequestCoalescedSave()
    {
        if (!Colossal.Core.MainThreadDispatcher.isMainThread)
        {
            // Kein bekannter Aufrufer (s.o.) — altes Verhalten: sofort speichern (Setting.cs:154).
            _ = AssetDatabase.global.SaveSpecificSetting(GetType().Name);
            return;
        }
        m_SaveRequestSeq++;
        m_SaveRequestsSinceFlush++;
        m_SaveDueTimestamp = System.Diagnostics.Stopwatch.GetTimestamp()
                           + kSaveCoalesceMs * System.Diagnostics.Stopwatch.Frequency / 1000;
        if (m_SaveCycleRunning) return; // der laufende Zyklus nimmt die neue Faelligkeit mit
        m_SaveCycleRunning = true;
        _ = SaveCycleAsync(); // V443.36: fire-and-forget — Task bewusst verworfen (Begruendung an der Methode)
    }

    // V443.35 (M-1): EIN Zyklus = Fenster abwarten -> ein Save -> bei Aufrufen waehrend des Schreibens
    // eine weitere Runde. Faellt der Save mit Exception aus, endet der Zyklus (WARN); eine dann noch
    // offene Aenderung wird beim naechsten ApplyAndSave mitgeschrieben, spaetestens vom Quit-Save.
    // V443.36 (async-void-Audit): `async Task` statt `async void`. Niemand awaitet den Task (beide
    // Aufrufer verwerfen ihn per Discard), die Signatur folgt aber der C#-Konvention (async void nur
    // fuer Event-Handler). Fehlersemantik: der try/catch unten deckt den ganzen Zyklus; entkaeme doch
    // eine Exception, traegt sie der Task, und die Engine loggt sie ueber ihren
    // TaskScheduler.UnobservedTaskException-Handler (Decomp GameManager.cs:2047-2051, log.Critical;
    // registriert in Awake :539) — bei async void ginge sie an den Unity-SynchronizationContext.
    // Die Engine selbst schreibt dieses Muster als async void (Setting.ApplyAndSave :151,
    // QualitySetting :39, AutoSaveSystem.CheckAutoSave :97) — bewusste Abweichung, funktional gleich.
    private async System.Threading.Tasks.Task SaveCycleAsync()
    {
        try
        {
            while (true)
            {
                while (System.Diagnostics.Stopwatch.GetTimestamp() < m_SaveDueTimestamp)
                    await Colossal.Core.MainThreadDispatcher.WaitXFrames(1);

                int seqAtSave = m_SaveRequestSeq;
                int coalesced = m_SaveRequestsSinceFlush;
                m_SaveRequestsSinceFlush = 0;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                await AssetDatabase.global.SaveSpecificSetting(GetType().Name); // = Setting.ApplyAndSave :154
                long ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000 / System.Diagnostics.Stopwatch.Frequency;
                Mod.LogInfo($"[TTE-Settings] saved ({coalesced} request(s) -> 1 write, {ms} ms)");
                LogSettingsDiffIfChanged(); // V442.48-Zeile "Changed: ..." — nur wenn sich etwas aenderte

                if (m_SaveRequestSeq == seqAtSave) break; // nichts Neues waehrend des Schreibens

                if (!Colossal.Core.MainThreadDispatcher.isMainThread)
                {
                    // Defense-in-Depth (in Unity nicht erreichbar, s.o.): WaitXFrames nicht von hier —
                    // Zyklus beenden und auf dem Main-Thread neu anstossen.
                    Mod.LogWarn("[TTE-Settings] save continuation off main thread — rescheduling");
                    m_SaveCycleRunning = false;
                    Colossal.Core.MainThreadDispatcher.RunOnMainThread(RestartSaveCycle);
                    return;
                }
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogWarn($"[TTE-Settings] coalesced save failed: {ex.Message}");
        }
        m_SaveCycleRunning = false;
    }

    private void RestartSaveCycle()
    {
        if (m_SaveCycleRunning) return;
        m_SaveCycleRunning = true;
        _ = SaveCycleAsync(); // V443.36: s. RequestCoalescedSave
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
        m_ExtraClearTimeEnabled = false;  // V443.48: Default deaktiviert (Legacy-Verhalten)
        m_ExtraClearTimeTicks = 0;        // V443.49: 0 = Vanilla-Gelb (Basis 2 Ticks), Slider addiert obendrauf
        // V444.0: Service Time Windows — alle Off per Default (bestehendes Verhalten)
        m_GarbageTimeWindowMode = ServiceTimeWindowMode.Off;
        m_GarbageWindowFromHour = 22;     // Default: Nachtarbeit 22-06 (nur bei Manual sichtbar)
        m_GarbageWindowToHour = 6;
        m_PostTimeWindowMode = ServiceTimeWindowMode.Off;
        m_PostWindowFromHour = 22;
        m_PostWindowToHour = 6;
        m_MaintenanceTimeWindowMode = ServiceTimeWindowMode.Off;
        m_MaintenanceWindowFromHour = 22;
        m_MaintenanceWindowToHour = 6;
        m_PolicePatrolTimeWindowMode = ServiceTimeWindowMode.Off;
        m_PolicePatrolWindowFromHour = 0;  // Polizeistreife: ganztaegig wenn aktiviert
        m_PolicePatrolWindowToHour = 6;
        m_SuppressCanaryWarningVersion = "";
        m_CompatibilityMode = false; // V426.108 (SET-1): Ensure default is off
        m_PanelTransparency = 0;    // V443.18: Default opak (User kann in Mod-Options justieren)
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
        Systems.UI.UISystem.m_TrafficRulesStateBinding?.Update(); // V444.1: Eigenes Traffic Rules Binding
        Systems.UI.UISystem.m_PanelTransparencyBinding?.Update(); // V443.18: Reset-Pfad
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
               $"TurnCost={m_TurningCostScale}%, LCCost={m_LaneCrossCostScale}%, " +
               $"PanelTransp={m_PanelTransparency}%, " +
               $"ExtraClear={m_ExtraClearTimeEnabled}/{m_ExtraClearTimeTicks}t, " +
               $"STW:G={m_GarbageTimeWindowMode}/P={m_PostTimeWindowMode}/M={m_MaintenanceTimeWindowMode}/PP={m_PolicePatrolTimeWindowMode}"; // V444.0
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
        // V443.34: Null-Guard (Konsistenz mit m_LocaleOption-Setter V423; defensiv gegen
        // fruehen Decoder-Aufruf bevor GameManager bereit ist — return true = "nicht im Spiel").
        var gm = GameManager.instance;
        return gm == null || gm.gameMode != Game.GameMode.Game;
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