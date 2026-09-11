// V443.31: Hotkey-System (8 Tasten in 3 Gruppen: Allgemein / Verkehrsleitzentrale / Funktionen).
// Diese Datei ist die EINE Formel-Quelle fuer alles, was per Tastatur TTE-Fenster oeffnet oder schliesst:
// Kontext-Guard, Registrierung + Abmeldung der ProxyActions und der Kommandokanal Backend -> Frontend
// (tle.panelCommand). Settings-Seite: TrafficToolEssentialsSettings (Properties + kKeyboardBinding*-Konstanten).
using Colossal.UI.Binding;
using Game;
using Game.Input;
using Game.SceneFlow;
using Game.UI;
using UnityEngine.InputSystem;

namespace C2VM.TrafficToolEssentials.Systems.UI;

public partial class UISystem : UISystemBase
{
    // Eine ProxyAction je Settings-Property. Handler werden in TeardownKeyBindings (OnDestroy) abgemeldet.
    private ProxyAction m_MainPanelToggleKeyboardBinding;
    private ProxyAction m_IntersectionToolKeyboardBinding;
    private ProxyAction m_OverviewTabKeyboardBinding;       // V443.31
    private ProxyAction m_TransitTabKeyboardBinding;        // V443.31
    private ProxyAction m_IndividualTabKeyboardBinding;     // V443.31
    private ProxyAction m_IntersectionsTabKeyboardBinding;  // V443.31
    private ProxyAction m_FlowRiversToggleKeyboardBinding;  // V443.31
    private ProxyAction m_SimSettingsToggleKeyboardBinding; // V443.31

    // V443.31: Vanillas "Tool"-Action-Map als Kontext-Orakel (s. IsHotkeyContextAllowed). Null-tolerant.
    private ProxyActionMap m_VanillaToolActionMap;

    // V443.31: Kommandokanal Backend -> Frontend. Die Sub-Fenster (Verkehrsleitzentrale, Verkehrsfluss,
    // Simulationseinstellungen) sind reiner Frontend-State in main-panel/index.tsx — das Backend kennt nur
    // m_MainPanelState. Muster = tle.gameLoadedCounter (V401.76): laufende Sequenznummer, das Frontend reagiert
    // NUR auf eine Aenderung der Sequenz (seq 0 = "noch kein Kommando", wird nie ausgefuehrt) und fuehrt das
    // Kommando erst aus, wenn das Hauptfenster den mitgesendeten Ziel-State (`state`) erreicht hat — damit
    // ist die Ankunfts-Reihenfolge der beiden Pushes (GetMainPanel vs. panelCommand) belanglos.
    // kind/arg sind feste ASCII-Konstanten (Formel-Spiegel im Frontend: main-panel/index.tsx, panelCommand-Effekt).
    private GetterValueBinding<string> m_PanelCommandBinding;
    private int m_PanelCommandSeq;
    private string m_PanelCommandKind = "";
    private string m_PanelCommandArg = "";

    private const string kPanelCommandTrafficCenter = "trafficCenter"; // arg = Reiter-Id (TransitTab im Frontend)
    private const string kPanelCommandFlowRivers = "flowRivers";       // arg = "open" | "close"
    private const string kPanelCommandSimSettings = "simSettings";     // arg = "toggle"

    private const string kTrafficCenterTabOverview = "overview";
    private const string kTrafficCenterTabTransit = "transit";
    private const string kTrafficCenterTabIndividual = "individual";
    private const string kTrafficCenterTabIntersections = "intersections";

    private void SetupKeyBindings()
    {
        // Das Kommando-Binding VOR dem Settings-Guard registrieren: das Frontend subscribed es beim Bundle-Load;
        // ohne Binding bliebe dort der Default '{}' stehen (harmlos, aber ein stiller Sonderfall weniger).
        m_PanelCommandBinding = new GetterValueBinding<string>("C2VM.TLE", "tle.panelCommand", GetPanelCommandJson);
        AddBinding(m_PanelCommandBinding);

        if (Mod.m_Settings == null)
        {
            Mod.LogError($"Mod.m_Settings is null, key bindings will not work.");
            return;
        }

        // V443.31: Vanillas "Tool"-Map holen (Begruendung s. IsHotkeyContextAllowed). Fehlt sie, entfaellt
        // nur dieser Teil des Guards — die Hotkeys selbst funktionieren weiter.
        if (InputManager.instance == null || !InputManager.instance.TryFindActionMap("Tool", out m_VanillaToolActionMap))
        {
            m_VanillaToolActionMap = null;
            Mod.LogWarn("[Hotkeys] Vanilla action map 'Tool' not found — the menu/overlay guard for hotkeys is disabled.");
        }

        // Allgemein
        m_MainPanelToggleKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingMainPanelToggle, MainPanelToggle);
        m_IntersectionToolKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingIntersectionTool, IntersectionToolToggle);
        // Verkehrsleitzentrale (V443.31)
        m_OverviewTabKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingOverviewTab, OverviewTabHotkey);
        m_TransitTabKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingTransitTab, TransitTabHotkey);
        m_IndividualTabKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingIndividualTab, IndividualTabHotkey);
        m_IntersectionsTabKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingIntersectionsTab, IntersectionsTabHotkey);
        // Funktionen (V443.31)
        m_FlowRiversToggleKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingFlowRiversToggle, FlowRiversToggle);
        m_SimSettingsToggleKeyboardBinding = BindHotkey(TrafficToolEssentialsSettings.kKeyboardBindingSimSettingsToggle, SimSettingsToggle);
    }

    /// <summary>
    /// V443.31: Registriert einen Hotkey. ModSetting.GetAction liefert NULL, wenn die Mod-Map die Action nicht
    /// kennt (Decomp InputManager.FindAction :572, kein Throw) — bis V443.30 waere das in OnCreate eine
    /// NullReferenceException gewesen, die das gesamte UISystem gekippt haette. Jetzt: Fehler loggen, die
    /// uebrigen Hotkeys arbeiten weiter.
    /// </summary>
    private ProxyAction BindHotkey(string actionName, System.Action<ProxyAction, InputActionPhase> handler)
    {
        ProxyAction action = Mod.m_Settings.GetAction(actionName);
        if (action == null)
        {
            Mod.LogError($"[Hotkeys] Action '{actionName}' is not registered — this hotkey will not work.");
            return null;
        }
        action.shouldBeEnabled = true;
        action.onInteraction += handler;
        return action;
    }

    /// <summary>
    /// V443.31: Gegenstueck zu SetupKeyBindings, aus OnDestroy (Delegate-Leak-Schutz, V396 H2). Was Setup
    /// einschaltet, schaltet Teardown aus — die ProxyActions selbst gehoeren dem InputManager und leben weiter.
    /// </summary>
    private void TeardownKeyBindings()
    {
        UnbindHotkey(m_MainPanelToggleKeyboardBinding, MainPanelToggle);
        UnbindHotkey(m_IntersectionToolKeyboardBinding, IntersectionToolToggle);
        UnbindHotkey(m_OverviewTabKeyboardBinding, OverviewTabHotkey);
        UnbindHotkey(m_TransitTabKeyboardBinding, TransitTabHotkey);
        UnbindHotkey(m_IndividualTabKeyboardBinding, IndividualTabHotkey);
        UnbindHotkey(m_IntersectionsTabKeyboardBinding, IntersectionsTabHotkey);
        UnbindHotkey(m_FlowRiversToggleKeyboardBinding, FlowRiversToggle);
        UnbindHotkey(m_SimSettingsToggleKeyboardBinding, SimSettingsToggle);
    }

    private static void UnbindHotkey(ProxyAction action, System.Action<ProxyAction, InputActionPhase> handler)
    {
        if (action != null)
        {
            action.onInteraction -= handler;
            action.shouldBeEnabled = false;
        }
    }

    /// <summary>
    /// V443.31: Gemeinsamer Kontext-Guard aller Hotkeys. Vanilla sperrt Mod-Actions NICHT in Menues: die
    /// Konfliktaufloesung wendet nur Tasten-Konflikte und Map-Barrieren an (Decomp InputConflictResolution.cs
    /// :187-190), und Mod-Maps bekommen ausschliesslich Overlay-/Global-Barrieren (Lade-Screens, Paradox-Mods-
    /// Browser). Ohne diesen Guard feuerten die Hotkeys im Hauptmenue, hinter dem Pause-/Options-Menue und beim
    /// TIPPEN in Textfelder (Liniennamen, Gruppennamen) — Bestand bis V443.30.
    ///  1. Nur im Spiel (kein Hauptmenue/Editor, nicht waehrend des Ladens): TTE-Fenster sind Game-only,
    ///     konsistent mit Settings.IsNotInGame() und dem Flow-Rivers-Setter.
    ///  2. Kein fokussiertes Textfeld: InputManager.hasInputFieldFocus wird vom Cohtml-Fokus-Callback gesetzt
    ///     (Decomp UserInterface.cs:170) und gilt damit fuer Vanilla- UND TTE-Textfelder.
    ///  3. Vanillas "Tool"-Map ist frei: Sie ist exakt dann blockiert, wenn kein Werkzeug-Hotkey wirken darf —
    ///     modale Dialoge inkl. Tasten-Belegungs-Dialog (Game-UI-Bundle: PanelBackdrop mountet useToolActionBarrier
    ///     bedingungslos; input-rebinding-dialog.tsx, confirmation-/error-dialog.tsx, Options-Screen-Dialoge),
    ///     blockierende Vanilla-Panels (GamePanelUISystem.cs:113), Photo-Mode (PhotoModeUISystem.cs:115),
    ///     Hauptmenue/Laden (ToolSystem.cs:253, menu-ui.tsx). Pause-Menue: pause-menu.tsx mountet die Barriere
    ///     FOKUS-abhaengig (useToolActionBarrier(!focused) in einer FocusBoundary) — dass das Menue bei
    ///     Tastatur/Maus-Steuerung fokussiert ist, ist [ANNAHME bis Ingame-Test]; Restrisiko kosmetisch (Fenster
    ///     ginge hinter dem Menue auf). Im normalen Spiel mit Tastatur ist die Map frei (game-main-screen.tsx
    ///     setzt die Barriere nur bei Gamepad-Steuerung).
    /// </summary>
    private bool IsHotkeyContextAllowed()
    {
        GameManager gameManager = GameManager.instance;
        if (gameManager == null || gameManager.gameMode != GameMode.Game || gameManager.isGameLoading)
        {
            return false;
        }
        InputManager inputManager = InputManager.instance;
        if (inputManager != null && inputManager.hasInputFieldFocus)
        {
            return false;
        }
        if (m_VanillaToolActionMap != null && !m_VanillaToolActionMap.enabled)
        {
            return false;
        }
        return true;
    }

    /// <summary>Ein Hotkey zaehlt nur in der Performed-Phase (Started/Canceled laufen ebenfalls ueber onInteraction).</summary>
    private bool IsHotkeyPerformed(InputActionPhase phase)
    {
        return Enabled && phase == InputActionPhase.Performed && IsHotkeyContextAllowed();
    }

    // ---------------------------------------------------------------- Allgemein

    private void MainPanelToggle(ProxyAction action, InputActionPhase phase)
    {
        if (!IsHotkeyPerformed(phase))
        {
            return;
        }
        if (m_MainPanelState == MainPanelState.Hidden)
        {
            SetMainPanelState(MainPanelState.FunctionSelection);
        }
        else
        {
            SetMainPanelState(MainPanelState.Hidden);
        }
    }

    private void IntersectionToolToggle(ProxyAction action, InputActionPhase phase)
    {
        if (!IsHotkeyPerformed(phase))
        {
            return;
        }
        if (m_MainPanelState == MainPanelState.Hidden || m_MainPanelState == MainPanelState.FunctionSelection)
        {
            // Activate intersection click mode directly
            SetMainPanelState(MainPanelState.Empty);
        }
        else
        {
            // If already in some mode, close
            SetMainPanelState(MainPanelState.Hidden);
        }
    }

    // ---------------------------------------------------------------- Verkehrsleitzentrale (V443.31)

    private void OverviewTabHotkey(ProxyAction action, InputActionPhase phase)
    {
        if (IsHotkeyPerformed(phase)) OpenTrafficCenterTab(kTrafficCenterTabOverview);
    }

    private void TransitTabHotkey(ProxyAction action, InputActionPhase phase)
    {
        if (IsHotkeyPerformed(phase)) OpenTrafficCenterTab(kTrafficCenterTabTransit);
    }

    private void IndividualTabHotkey(ProxyAction action, InputActionPhase phase)
    {
        if (IsHotkeyPerformed(phase)) OpenTrafficCenterTab(kTrafficCenterTabIndividual);
    }

    private void IntersectionsTabHotkey(ProxyAction action, InputActionPhase phase)
    {
        if (IsHotkeyPerformed(phase)) OpenTrafficCenterTab(kTrafficCenterTabIntersections);
    }

    /// <summary>
    /// V443.31: Verkehrsleitzentrale mit Reiter oeffnen — Fenster auf, wenn zu; Reiter wechseln, immer.
    /// Das Fenster lebt im Frontend nur bei sichtbarem Hauptfenster (ToolWrapper), deshalb zuerst der
    /// Funktionsauswahl-State, dann das Kommando. Hotkey-Semantik (Zessons-Entscheid): kein Toggle —
    /// schliessen tut ESC bzw. das X, wie bei jedem Reiter-Klick im Fenster selbst.
    /// </summary>
    private void OpenTrafficCenterTab(string tab)
    {
        EnsureFunctionSelectionState();
        PushPanelCommand(kPanelCommandTrafficCenter, tab);
    }

    // ---------------------------------------------------------------- Funktionen (V443.31)

    /// <summary>
    /// V443.31: Verkehrsfluss-Analyse AN + Fenster auf / AUS + Fenster zu. Wahrheit fuer AN/AUS ist der
    /// Feature-Zustand (Settings.m_FlowRivers), nicht das Fenster — ein per X geschlossenes Fenster bei
    /// laufender Analyse ergibt beim naechsten Druck also AUS (Analyse weg, Fenster bleibt zu), ein offenes
    /// Fenster mit ausgeschalteter Analyse ergibt AN. Der Settings-Setter ist der Master (schaltet das
    /// FlowRiversSystem und pusht flowRiversState) — identisch zum Fenster-Trigger tle.setFlowRiversEnabled,
    /// und wie dort bewusst KEIN ApplyAndSave (Session-State, V427.0 force-off beim Start).
    /// </summary>
    private void FlowRiversToggle(ProxyAction action, InputActionPhase phase)
    {
        if (!IsHotkeyPerformed(phase))
        {
            return;
        }
        TrafficToolEssentialsSettings settings = Mod.m_Settings;
        if (settings == null)
        {
            return;
        }
        bool enable = !settings.m_FlowRivers;
        settings.m_FlowRiversEnabledOption = enable;
        if (enable)
        {
            EnsureFunctionSelectionState();
        }
        PushPanelCommand(kPanelCommandFlowRivers, enable ? "open" : "close");
    }

    /// <summary>
    /// V443.31: Ingame-Fenster "Simulationseinstellungen" auf/zu (NICHT die Mod-Options). Der Zustand des
    /// Fensters ist Frontend-State, deshalb toggelt das Frontend; das Backend stellt nur das Hauptfenster.
    /// </summary>
    private void SimSettingsToggle(ProxyAction action, InputActionPhase phase)
    {
        if (!IsHotkeyPerformed(phase))
        {
            return;
        }
        EnsureFunctionSelectionState();
        PushPanelCommand(kPanelCommandSimSettings, "toggle");
    }

    // ---------------------------------------------------------------- Helfer (V443.31)

    /// <summary>
    /// V443.31: Hauptfenster in den Funktionsauswahl-State bringen (dort leben alle Sub-Fenster). Aus Main/Empty/
    /// CustomPhase ist das exakt der bestehende Frontend-Pfad CallSetMainPanelState(1) (TrafficPanel-Schliessen,
    /// JunctionSelection-Zurueck): SetMainPanelState speichert die selektierte Kreuzung (UpdateEntity), gibt
    /// die Selektion frei (V443.44) und deaktiviert das Werkzeug. Bewusst OHNE Umweg ueber Hidden — der wuerde im Frontend alle Sub-Fenster
    /// schliessen und mit dem nachfolgenden Kommando um die Effekt-Reihenfolge konkurrieren.
    /// </summary>
    private void EnsureFunctionSelectionState()
    {
        if (m_MainPanelState != MainPanelState.FunctionSelection)
        {
            SetMainPanelState(MainPanelState.FunctionSelection);
        }
    }

    /// <summary>V443.31: Kommando ans Frontend pushen (seq++ garantiert einen Wert-Wechsel im GetterValueBinding).</summary>
    private void PushPanelCommand(string kind, string arg)
    {
        m_PanelCommandSeq++;
        m_PanelCommandKind = kind;
        m_PanelCommandArg = arg;
        m_PanelCommandBinding?.Update();
        Mod.LogDebug($"[Hotkeys] panelCommand #{m_PanelCommandSeq}: {kind}/{arg} (mainPanelState={m_MainPanelState})");
    }

    /// <summary>
    /// V443.31: Beim Game-Load (OnGameLoadingComplete) ein leeres Kommando pushen. Das Frontend uebernimmt
    /// die neue Sequenz ohne Aktion — ein theoretisch noch wartendes Kommando (Ziel-State nie erreicht) kann
    /// so nicht in den naechsten Spielstand hineinfeuern.
    /// </summary>
    private void ResetPanelCommand()
    {
        m_PanelCommandSeq++;
        m_PanelCommandKind = "";
        m_PanelCommandArg = "";
        m_PanelCommandBinding?.Update();
    }

    private string GetPanelCommandJson()
    {
        // Hand-JSON (Muster GetFlowRiversStateJson): nur int + feste ASCII-Konstanten, kein Escaping noetig.
        // `state` = Hauptfenster-State zum Push-Zeitpunkt; das Frontend fuehrt das Kommando erst aus, wenn
        // sein panel.state diesen Wert zeigt.
        return string.Concat(
            "{\"seq\":", m_PanelCommandSeq.ToString(),
            ",\"kind\":\"", m_PanelCommandKind,
            "\",\"arg\":\"", m_PanelCommandArg,
            "\",\"state\":", ((int)m_MainPanelState).ToString(),
            "}");
    }
}