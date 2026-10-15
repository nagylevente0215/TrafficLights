using System.Reflection;
using Colossal.Logging;
using Game;
using Game.Modding;
using Game.SceneFlow;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials;

public class Mod : IMod
{
    public static readonly string m_Id = typeof(Mod).Assembly.GetName().Name;

    public static readonly string m_InformationalVersion = ((AssemblyInformationalVersionAttribute)System.Attribute.GetCustomAttribute(Assembly.GetAssembly(typeof(Mod)), typeof(AssemblyInformationalVersionAttribute))).InformationalVersion;

    // V283: Logger renamed from "C2VM.TrafficToolEssentials.Mod" to "TrafficToolEssentials"
    // Log file will now be: TrafficToolEssentials.log
    public static readonly ILog m_Log = LogManager.GetLogger("TrafficToolEssentials").SetShowsErrorsInUI(false);

    public static C2VM.TrafficToolEssentials.TrafficToolEssentialsSettings m_Settings; // V443.29

    public static World m_World;

    /// <summary>
    /// V443.12: Static flag for pathfinding mod conflict detection — set by
    /// PathfindCostModifierSystem.OnCreate (assembly scan) BEFORE the World exists.
    /// IsPathfindingConflict() in Settings reads this instead of going through
    /// m_World?.GetExistingSystemManaged() which is null in the main menu.
    /// </summary>
    public static bool HasPathfindingConflict { get; set; }

    // V445.2b: TLE-Fork-Erkennung — wird in OnLoad geprueft, vom Frontend ueber vehicleStats-JSON gelesen.
    // TLE und seine Forks (gleicher Code-Ursprung wie TTE) kollidieren mit TTE bei Komponenten und
    // System-Ersetzung. Der User wird per Warn-Banner im Panel informiert.
    public static bool LegacyForkDetected { get; private set; }
    public static string LegacyForkName { get; private set; } = "";

    // V283: Debug logging helper - only logs when debug setting is enabled
    // Use this for frequent/verbose logging that would impact performance
    public static bool IsDebugLoggingEnabled => m_Settings?.m_DebugLogging == true;
    
    /// <summary>
    /// V283: Log debug message - only when debug logging is enabled in settings.
    /// Use for: sync details, state changes, frame-by-frame info, verbose diagnostics
    /// V442.41: Dieser string-Overload gilt nur noch fuer KONSTANTEN und Weiterleitungen — jeder
    /// Aufruf mit interpoliertem String ($"...") landet im Handler-Overload darunter, der bei Debug
    /// AUS gar nicht erst formatiert (Compiler-Beweis: Overload temporaer entfernt, Build listete
    /// ausschliesslich nicht-interpolierte Aufrufer). Aufrufer muessen deshalb NICHT mehr selbst
    /// mit IsDebugLoggingEnabled guarden — ausser sie rechnen VOR dem Aufruf etwas Teures nur fuers Log.
    /// </summary>
    public static void LogDebug(string message)
    {
        if (IsDebugLoggingEnabled && ShouldEmitRepeated(ref message))
            m_Log.Info(message);
    }

    /// <summary>
    /// V442.41: Zero-Cost-Debug-Log — s. DebugLogHandler (Utils/DebugLogHandler.cs). Bei Debug AUS
    /// ueberspringt der Compiler die Interpolation vollstaendig; hier kommt nur noch der fertige Text an.
    /// </summary>
    public static void LogDebug(ref DebugLogHandler message)
    {
        if (!message.Enabled) return;
        string text = message.GetFormattedText();
        if (ShouldEmitRepeated(ref text))
            m_Log.Info(text);
    }
    
    /// <summary>
    /// V283: Log info message - always logs regardless of debug setting.
    /// V442.41 LOGGING-POLICY (Production-Clean-up, Zessons: "keine regulaeren Logs fuer Info-Erhebung"):
    ///   INFO  = nur Boot (Version/OnDispose), User-Aktionen MIT Persistenzwirkung (Zone/Gruppe
    ///           erstellt/geloescht/umbenannt/zugewiesen), Recovery-ERGEBNISSE (eine Zeile je Load
    ///           mit Zahl), Self-Healing mit Wirkung. Nie pro Frame/Intervall.
    ///           V442.48 (N2): Boot-Zeile in Settings.LogSettingsDiffIfChanged — einmal beim
    ///           Start alle Settings als INFO; bei Folgeaufrufen nur wenn sich etwas aenderte.
    ///   WARN/ERROR = echte Anomalien; Dauerwiederholung faengt der Wiederholungs-Filter unten.
    ///   DEBUG = alles andere: "System created", Load-/Lifecycle-Spuren, UI-Navigation, Kennzahlen,
    ///           Traces — kostenlos bei Debug AUS (Handler-Overload), gefiltert bei Dauerzustand.
    /// </summary>
    public static void LogInfo(string message)
    {
        m_Log.Info(message);
    }
    
    /// <summary>
    /// V283: Log warning message - always logs.
    /// Use for: recoverable errors, unexpected but handled situations
    /// V442.41: laeuft durch den Wiederholungs-Filter (s. ShouldEmitRepeated).
    /// </summary>
    public static void LogWarn(string message)
    {
        if (ShouldEmitRepeated(ref message))
            m_Log.Warn(message);
    }
    
    /// <summary>
    /// V283: Log error message - always logs.
    /// Use for: errors, exceptions, failed operations
    /// V442.41: laeuft durch den Wiederholungs-Filter (s. ShouldEmitRepeated).
    /// </summary>
    public static void LogError(string message)
    {
        if (ShouldEmitRepeated(ref message))
            m_Log.Error(message);
    }

    // V442.41 (Logging-Clean-up, Production-Netz): WIEDERHOLUNGS-FILTER fuer Warn/Error UND Debug.
    // Problem: ein Dauerfehler in einem Update-Pfad (Exception pro Sim-Tick/pro 3-s-Intervall,
    // Zonen-Ueberlappung bei jedem Cache-Rebuild ...) schreibt dieselbe Zeile hundertfach — das
    // Log waechst unbegrenzt, Disk-I/O pro Frame, und die EINE relevante Zeile ertrinkt. Statt an
    // ~80 Stellen Einzel-Latches zu pflegen, filtert der Logger zentral: je GLEICHLAUTENDER Meldung
    // laufen innerhalb eines Fensters von REPEAT_WINDOW_SECONDS die ersten REPEAT_FREE_COUNT Zeilen
    // durch (Ereignis-Wiederholungen — Doppelklick, drei Fehler hintereinander — bleiben einzeln mit
    // Zeitstempel sichtbar); alles Weitere wird gezaehlt, und die erste Ausgabe des NAECHSTEN Fensters
    // traegt "(+N gleichlautende ... unterdrueckt)" — kein Informationsverlust, nur Kompression.
    // Meldungen mit wechselnden Zahlen (Entity-Index, Zaehler, Zeiten) sind verschiedene Texte und
    // laufen immer durch. Thread-sicher (lock + Stopwatch, kein UnityEngine.Time); Tabelle gedeckelt
    // (bei Ueberlauf erst Sweep abgelaufener Fenster, Clear nur als letzte Instanz).
    // Fuer DEBUG gilt derselbe Filter: Zustands-WIEDERHOLUNGEN ("Linie 12: kein Depot in Zone 3",
    // jede Sekunde dieselbe Zeile — T18-Log: 4156 von 4629 DepotZoneDispatch-Zeilen) werden je Fenster
    // zu 3 Zeilen + Zaehler; Kennzahlen-Zeilen (Stats/Perf/Diag) sind nie gleichlautend und bleiben.
    private const float REPEAT_WINDOW_SECONDS = 30f;
    private const int REPEAT_FREE_COUNT = 3;
    private const int REPEAT_TABLE_MAX = 256;
    private struct RepeatEntry { public long m_WindowStartTicks; public int m_Count; }
    private static readonly System.Collections.Generic.Dictionary<string, RepeatEntry> s_Repeats = new();
    private static readonly object s_RepeatLock = new();
    private static System.Collections.Generic.List<string> s_SweepKeys; // nur unter s_RepeatLock

    private static bool ShouldEmitRepeated(ref string message)
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        long window = (long)(REPEAT_WINDOW_SECONDS * System.Diagnostics.Stopwatch.Frequency);
        lock (s_RepeatLock)
        {
            if (s_Repeats.TryGetValue(message, out RepeatEntry e))
            {
                if (now - e.m_WindowStartTicks < window)
                {
                    e.m_Count++;
                    s_Repeats[message] = e;
                    return e.m_Count <= REPEAT_FREE_COUNT;
                }
                int suppressed = e.m_Count - REPEAT_FREE_COUNT;
                s_Repeats[message] = new RepeatEntry { m_WindowStartTicks = now, m_Count = 1 };
                // V442.42 (T19-Befund): NICHT "in den letzten 30 s" — die unterdrueckten Zeilen stammen aus
                // dem LETZTEN Fenster, und das kann Minuten her sein (Debug AUS->AN, Save-Wechsel: T19 trug
                // eine 3 Minuten alte +58 als "letzte 30 s"). "seit der vorigen Ausgabe" ist immer wahr.
                if (suppressed > 0)
                    message = $"{message} (+{suppressed} gleichlautende seit der vorigen Ausgabe unterdrueckt)";
                return true;
            }
            if (s_Repeats.Count >= REPEAT_TABLE_MAX)
            {
                // Erst abgelaufene Fenster wegraeumen (Kennzahlen-Zeilen sind alle verschieden und fuellen
                // die Tabelle stetig) — laufende Zaehlungen bleiben erhalten; Clear nur als letzte Instanz.
                s_SweepKeys ??= new System.Collections.Generic.List<string>(REPEAT_TABLE_MAX);
                s_SweepKeys.Clear();
                foreach (var kv in s_Repeats)
                    if (now - kv.Value.m_WindowStartTicks >= window) s_SweepKeys.Add(kv.Key);
                for (int i = 0; i < s_SweepKeys.Count; i++) s_Repeats.Remove(s_SweepKeys[i]);
                if (s_Repeats.Count >= REPEAT_TABLE_MAX) s_Repeats.Clear();
            }
            s_Repeats[message] = new RepeatEntry { m_WindowStartTicks = now, m_Count = 1 };
            return true;
        }
    }

    private static Game.Net.TrafficLightInitializationSystem m_TrafficLightInitializationSystem;

    private static Game.Simulation.TrafficLightSystem m_TrafficLightSystem;

    private static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem m_PatchedTrafficLightInitializationSystem;

    private static C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation.PatchedTrafficLightSystem m_PatchedTrafficLightSystem;

    static Mod()
    {
        DeleteLegacyCocFile();
    }

    /// <summary>
    /// Deletes the old C2VM-TrafficLightsEnhancement.coc file.
    /// IMPORTANT: We do NOT migrate the old file! The old TLE format is incompatible
    /// with TTE and causes issues (especially with hotkeys). Just delete and start fresh.
    /// </summary>
    private static void DeleteLegacyCocFile()
    {
        try
        {
            string localLowPath = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            localLowPath = System.IO.Path.Combine(System.IO.Directory.GetParent(localLowPath).FullName, "LocalLow");
            string cs2Path = System.IO.Path.Combine(localLowPath, "Colossal Order", "Cities Skylines II");

            // Just delete the old TLE .coc file - don't try to migrate it!
            string oldCocFile = System.IO.Path.Combine(cs2Path, "C2VM-TrafficLightsEnhancement.coc");
            if (System.IO.File.Exists(oldCocFile))
            {
                System.IO.File.Delete(oldCocFile);
            }
        }
        catch
        {
            // Silent fail - we don't want to crash the game
        }
    }

    public void OnLoad(UpdateSystem updateSystem)
    {
        LogInfo($"Loading {m_Id} v{m_InformationalVersion}");

        // Legacy cleanup (for any remaining old files) - this is now a backup
        CleanupLegacyFiles();

        // V282: Removed Type.GetType check for outdated versions - was triggering AV false positives
        // The old BepInEx-based "Traffic Lights Enhancement Alpha" is no longer in circulation

        // V445.2b: TLE-Fork-Erkennung — TLE und Forks teilen den gleichen Code-Ursprung wie TTE,
        // kollidieren aber bei Komponenten (CustomTrafficLights) und System-Ersetzung (TrafficLightSystem).
        // Zwei Mods die dasselbe System ersetzen verursachen Race-Conditions (verschwundene Ampeln, Deadlocks).
        DetectLegacyForks();

        if (GameManager.instance.modManager.TryGetExecutableAsset(this, out var asset))
        {
            LogDebug($"Current mod asset at {asset.path}");
        }

        m_World = updateSystem.World;

        m_TrafficLightInitializationSystem = m_World.GetOrCreateSystemManaged<Game.Net.TrafficLightInitializationSystem>();
        m_TrafficLightSystem = m_World.GetOrCreateSystemManaged<Game.Simulation.TrafficLightSystem>();
        m_PatchedTrafficLightInitializationSystem = m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem>();
        m_PatchedTrafficLightSystem = m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation.PatchedTrafficLightSystem>();

        // Green Wave Sync Group System
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation.SyncGroupSystem>();

#if TCZ_ENABLED
        // V372: TrafficControlZoneSystem (replaces MobilityHubSystem + ParkAndRideZoneSystem)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.MobilityHub.TrafficControlZoneSystem>();
        // V369: Mobility Hub Selection System (Observer Pattern - kein Tool mehr!)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.MobilityHub.MobilityHubSelectionSystem>();
        // V365: Zone Overlay Rendering System
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.MobilityHub.ZoneOverlaySystem>();
#endif
        // V380: TCZ Systems frozen - reactivate by defining TCZ_ENABLED

        // V381: Transit Operations Dashboard Systems
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.Transit.TransitOperationsSystem>();
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.Transit.VehicleStatsSystem>();

        // V400.43: Depot Zone Systems (EIGENSTAENDIG — kein TCZ-Bezug!)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneSystem>();
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneToolSystem>();
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneOverlaySystem>();
        // V459.4 (DZA-5): Re-Tasking-Guard (laeuft direkt nach TransportVehicleDispatchSystem, Registrierung in SystemSetup)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneRetaskGuardSystem>();

        // V427.0: Flow Rivers (TTE 3.1) — Verkehrsfluss-Overlay
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRiversSystem>();
        // V428.0: Ribbon-Mesh-Renderer (Bandkoerper; Hook-getrieben, OnUpdate leer)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRibbonRenderSystem>();
        // V427.7: Flow-Rivers-Destinations — Sampling (Durchgang/Hotspots).
        // V442.7 (Zessons [7]): FlowTraceSystem/FlowTraceDrawSystem entfernt (Fluss-Spur-Rueckbau).
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.FlowRivers.VehicleSampleSystem>();

        // V442.53: Pathfinding-Kosten-Modifikation (Simulationseinstellungen)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.PathfindCostModifierSystem>();

        // V444.0: Service Time Windows — blockiert Service-Dispatch ausserhalb konfigurierter Zeitfenster
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceTimeWindowSystem>();

        // V445.0: Service-Fahrzeug-Bedarf — "Wie viele Fahrzeuge braucht die Stadt?" (Bedarfsleiste im IV-Tab)
        m_World.GetOrCreateSystemManaged<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceDemandSystem>();

        m_Settings = new TrafficToolEssentialsSettings(this); // V443.29
        m_Settings.LogSettingsDiffIfChanged(); // V442.48 (N2): Boot-Zeile — Settings einmal loggen

        SystemSetup(updateSystem);

        string netToolSystemToolID = m_World.GetOrCreateSystemManaged<Game.Tools.NetToolSystem>().toolID;
        Assert(netToolSystemToolID == "Net Tool", $"netToolSystemToolID: {netToolSystemToolID}");
    }

    public void OnDispose()
    {
        LogInfo(nameof(OnDispose));
        // V443.26 (F-11): Options-Seite abmelden (OptionsUISystem.pages.Remove + Binding-Refresh,
        // Decomp OptionsUISystem.cs:650-659) — Gegenstueck zu RegisterInOptionsUI im Settings-Konstruktor.
        // Relevant fuer Dev-Hot-Reload (sonst doppelte/verwaiste Seite); beim regulaeren Quit lebt die
        // World hier noch (GameManager: ModManager.Dispose VOR DestroyWorld). m_Settings bewusst NICHT
        // auf null setzen: statische Leser in System-OnDestroy-Pfaden sind nicht alle null-gesichert.
        m_Settings?.UnregisterInOptionsUI();
    }

    // V445.2b: Prueft ob ein TLE-Fork geladen ist (Assembly-Name oder Typ-Signatur).
    // TLE und alle Forks teilen den gleichen Code-Ursprung (C2VM.TrafficLightsEnhancement) und
    // kollidieren mit TTE bei System-Ersetzung + Entity-Komponenten. Ergebnis in LegacyForkDetected.
    // V445.2b: Erkennung per Assembly-NAME — gezielt, kein Reflection-Scan (Performance bei grossen
    // Modpacks; kein Risiko fuer False Positives bei Mods die zufaellig aehnliche Typen haben).
    // [ANNAHME, V445.4-Kennzeichnung (Audit §2)]: "Alle bekannten TLE-Forks behalten den
    // 'TrafficLightsEnhancement'-Namen im Assembly" ist nicht belegbar (Fork-Code liegt nicht im Repo) —
    // ein Fork mit umbenannter Assembly bleibt unerkannt (False Negative), ein Fork mit dem String im
    // Namen wird erkannt. Eigene Assemblies sind ausgeschlossen (C2VM.TrafficToolEssentials,
    // C2VM.CommonLibraries.LaneSystem — der Repo-Name TrafficLightsEnhancement ist KEIN Assembly-Name).
    // Bekannte Luecken (Audit N-12/N-13, nicht in V445.4): asm.Location wird nicht geloggt, IsDynamic nicht
    // ausgeschlossen, der Lauf ist einmalig in OnLoad (spaeter geladene Mods bleiben unerkannt).
    private static void DetectLegacyForks()
    {
        try
        {
            var ownAsm = typeof(Mod).Assembly;
            foreach (var asm in System.AppDomain.CurrentDomain.GetAssemblies())
            {
                if (asm == ownAsm) continue;
                string name = asm.GetName().Name ?? "";
                if (name.Contains("TrafficLightsEnhancement") || name.Contains("TrafficLightEnhancement"))
                {
                    LegacyForkDetected = true;
                    LegacyForkName = name;
                    LogWarn($"[TTE] Mod-Konflikt: '{name}' erkannt. TTE und TLE/Forks teilen denselben Code-Kern und koennen nicht gleichzeitig laufen. Bitte einen der beiden deaktivieren.");
                    return;
                }
            }
        }
        catch (System.Exception ex)
        {
            LogDebug($"[TTE] Fork detection failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Cleans up legacy files from the old mod name (C2VM.TrafficLightsEnhancement).
    /// This is now a backup - the static constructor should have already handled migration.
    /// </summary>
    // V451.0 (Polish B-4): die XML-Summary stand seit V445.2b ueber DetectLegacyForks() — wieder an ihrer Methode.
    private void CleanupLegacyFiles()
    {
        try
        {
            string localLowPath = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
            localLowPath = System.IO.Path.Combine(System.IO.Directory.GetParent(localLowPath).FullName, "LocalLow");
            string cs2Path = System.IO.Path.Combine(localLowPath, "Colossal Order", "Cities Skylines II");

            // Delete old .coc file if it still exists (migration in static constructor should have handled this)
            string oldCocFile = System.IO.Path.Combine(cs2Path, "C2VM-TrafficLightsEnhancement.coc");
            if (System.IO.File.Exists(oldCocFile))
            {
                System.IO.File.Delete(oldCocFile);
                LogDebug($"Deleted legacy cache file: {oldCocFile}");
            }

            // Delete old ModsSettings folder if it exists
            string oldSettingsFolder = System.IO.Path.Combine(cs2Path, "ModsSettings", "C2VM.TrafficLightsEnhancement");
            if (System.IO.Directory.Exists(oldSettingsFolder))
            {
                System.IO.Directory.Delete(oldSettingsFolder, true);
                LogDebug($"Deleted legacy settings folder: {oldSettingsFolder}");
            }

            // V424.01: Remove orphaned debug log from V234/V236 COC recovery (removed in V423.00)
            string debugLogFile = System.IO.Path.Combine(cs2Path, "TTE_COC_Recovery_Debug.log");
            if (System.IO.File.Exists(debugLogFile))
            {
                System.IO.File.Delete(debugLogFile);
                LogDebug($"Deleted orphaned debug log: {debugLogFile}");
            }
        }
        catch (System.Exception ex)
        {
            LogWarn($"Failed to clean up legacy files: {ex.Message}");
        }
    }

    public void SystemSetup(UpdateSystem updateSystem)
    {
        m_World.GetOrCreateSystemManaged<Game.Tools.NetToolSystem>(); // Ensure NetToolSystem is created before our tool

        var noneList = new NativeList<ComponentType>(1, Allocator.Temp);
        noneList.Add(ComponentType.ReadOnly<Components.CustomTrafficLights>());

        Utils.EntityQueryUtils.UpdateEntityQuery(m_TrafficLightInitializationSystem, "m_TrafficLightsQuery", noneList);
        Utils.EntityQueryUtils.UpdateEntityQuery(m_TrafficLightSystem, "m_TrafficLightQuery", noneList);
        
        // V205: Dispose noneList after use
        noneList.Dispose();

        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Initialisation.PatchedTrafficLightInitializationSystem, Game.Net.TrafficLightInitializationSystem>(SystemUpdatePhase.Modification4B);
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.TrafficLightSystems.Simulation.PatchedTrafficLightSystem, Game.Simulation.TrafficLightSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.UI.TooltipSystem>(SystemUpdatePhase.UITooltip);
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.UI.UISystem>(SystemUpdatePhase.UIUpdate);
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.Tool.ToolSystem>(SystemUpdatePhase.ToolUpdate);
#if TCZ_ENABLED
        // V369: MobilityHubSelectionSystem bei UIUpdate (ist kein Tool mehr!)
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.MobilityHub.MobilityHubSelectionSystem>(SystemUpdatePhase.UIUpdate);
        // V369-FIX: Zone Overlay System - bei UIUpdate, NICHT ToolUpdate!
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.MobilityHub.ZoneOverlaySystem>(SystemUpdatePhase.UIUpdate);
#endif
        // V384a: Transit Operations Systems - need UpdateAt to actually run!
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.Transit.TransitOperationsSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.Transit.VehicleStatsSystem>(SystemUpdatePhase.GameSimulation);

        // V400.70: Depot Zone Systems — ToolUpdate for ToolBaseSystem, UIUpdate for Overlay
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneToolSystem>(SystemUpdatePhase.ToolUpdate);
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneOverlaySystem>(SystemUpdatePhase.UIUpdate);

        // V427.0: Flow Rivers — MUSS via UpdateBefore VOR OverlayRenderSystem laufen (plain UpdateAt landet
        // NACH allen Vanilla-Systemen der Phase -> 1-Frame-Latenz + Writer-Handle-Carry-Over; Guide N1/R3-4)
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRiversSystem, Game.Rendering.OverlayRenderSystem>(SystemUpdatePhase.Rendering);
        // V428.0: Ribbon-Renderer in der Rendering-Phase registrieren (Checkliste #1; zeichnet
        // selbst ueber den beginContextRendering-Hook, OnUpdate ist leer/disabled)
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.FlowRivers.FlowRibbonRenderSystem>(SystemUpdatePhase.Rendering);
        // V427.7: Destinations-Paket — Sampling in GameSimulation (1/16-Slicing, startet disabled).
        // V442.7 (Zessons [7]): Trace-Tool/Trace-Draw-Registrierungen entfernt (Fluss-Spur-Rueckbau).
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.FlowRivers.VehicleSampleSystem>(SystemUpdatePhase.GameSimulation);

        // V400.106: Depot Zone Dispatch System — runs in GameSimulation.
        // V444.0 FIX (Durchrutscher K-1): DZDS muss VOR TDAI im selben Frame laufen (Offset = TDAI-Offset & 3,
        // s. DepotZoneDispatchSystem.GetUpdateOffset); es filtert die von TVDS befuellten Depot-Buffer, bevor
        // TDAI sie konsumiert. Platz laut SystemOrder.cs: direkt vor TDAI (:524), damit VOR TVDS (:557)/Taxi (:561).
        // V451.0 (Polish B-1): NUR dieses UpdateBefore. Bis V450 stand davor zusaetzlich
        // UpdateAt<DepotZoneDispatchSystem>(GameSimulation) — ein ZWEITER Eintrag derselben Phase: Refresh()
        // (Decomp UpdateSystem.cs:309ff) expandiert m_Systems (UpdateAt, :454) und m_RefMap (UpdateBefore,
        // :388/:425) unabhaengig nach m_Updates, ohne Dedup; beide Eintraege trugen Intervall 4 + Offset
        // tdaiOffset&3 => OnUpdate lief ZWEIMAL je Dispatch-Frame (Log-Beweis TrafficToolEssentials.log
        // 2026-10-13: "=== FRAME 45434400 ===" doppelt, 17 ms auseinander) mit vollem CompleteDependency,
        // Lookup-Refresh, Depot-Scan und Request-Aufbau — der zweite Lauf fand nichts mehr zu filtern.
        // UpdateBefore allein registriert vollstaendig (Vanilla-Muster SystemOrder.cs; in dieser Methode ebenso
        // FlowRiversSystem). Filter-Garantie unveraendert: jeder TVDS-/Taxi-Write wird spaetestens 4 Frames
        // spaeter und in jedem TDAI-Frame VOR TDAI gefiltert (TDAI liest nur alle 256 Frames).
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneDispatchSystem, Game.Simulation.TransportDepotAISystem>(SystemUpdatePhase.GameSimulation);

        // V459.4 (DZA-5): Re-Tasking-Guard — MUSS im SELBEN Frame DIREKT NACH TransportVehicleDispatchSystem laufen. Vanilla widmet
        // Heimkehrer-Fahrzeuge um (Request landet im ServiceDispatch-Buffer des FAHRZEUGS statt des Depots); die Fahrzeug-AIs (Intervall
        // 16, SystemOrder :317-327) lesen ihn je nach Offset-Lage schon im Folgeframe — nur ein Filter im TVDS-Frame selbst ist offsetunabhaengig dicht
        // (Beweis: DepotZoneRetaskGuardSystem-Klassenkommentar). UpdateAfter vererbt dem Guard bei GLEICHEM Intervall den (engine-
        // verteilten) Offset von TVDS (UpdateSystem.cs:406-410/431-436) — daher GENAU dieser eine Eintrag, KEIN UpdateAt dazu (jeder
        // weitere Eintrag waere ein weiterer Lauf je Zyklus, vgl. V451.0) und GetUpdateOffset bleibt im Guard auf dem Default (-1).
        updateSystem.UpdateAfter<C2VM.TrafficToolEssentials.Systems.DepotZone.DepotZoneRetaskGuardSystem, Game.Simulation.TransportVehicleDispatchSystem>(SystemUpdatePhase.GameSimulation);

        // V444.0: Service Time Windows — MUSS VOR den 4 Dispatch-Systemen laufen (Pre-Dispatch Cooldown).
        // Mechanismus: m_Cooldown=2 blockiert SimulationUtils.TickServiceRequest (Decomp :180-186).
        // V452.1 REVERTIERT: Sicherheitsnetz, runs=5 wie 3.3.0. Root Cause war V454.0 (TryWork SET statt
        // CLEAR), nicht das fehlende UpdateAt — aber der 5. Lauf schadet nicht und gibt dem Cycle ein
        // zusaetzliches Verarbeitungsfenster. DZDS-Entfernung (V451.0 B-1) ist davon unabhaengig.
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceTimeWindowSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceTimeWindowSystem, Game.Simulation.GarbageCollectorDispatchSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceTimeWindowSystem, Game.Simulation.PostVanDispatchSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceTimeWindowSystem, Game.Simulation.MaintenanceVehicleDispatchSystem>(SystemUpdatePhase.GameSimulation);
        updateSystem.UpdateBefore<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceTimeWindowSystem, Game.Simulation.PolicePatrolDispatchSystem>(SystemUpdatePhase.GameSimulation);

        // V445.0: Service-Fahrzeug-Bedarf — reine Beobachtung (RO-Zaehl-Jobs auf ServiceRequest/Dispatched), kein
        // UpdateBefore noetig: die Job-Handles haengen ueber das Entities-Dependency-System hinter den Dispatch-Writern.
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.ServiceTimeWindow.ServiceDemandSystem>(SystemUpdatePhase.GameSimulation);

        // V442.53: Pathfinding-Kosten-Modifikation. V442.95-Korrektur (stale seit V442.58):
        // OnUpdate LAEUFT im Spiel als Watchdog (~alle 4s, Enabled=true ab OnGameLoadingComplete,
        // aus im Hauptmenue V442.83) — dazu Event-getrieben ueber die Settings-Setter.
        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.PathfindCostModifierSystem>(SystemUpdatePhase.GameSimulation);

        updateSystem.UpdateAt<C2VM.TrafficToolEssentials.Systems.Update.ModificationUpdateSystem>(SystemUpdatePhase.ModificationEnd);
        updateSystem.UpdateAfter<C2VM.TrafficToolEssentials.Systems.Update.SimulationUpdateSystem>(SystemUpdatePhase.GameSimulation);

        SetCompatibilityMode(m_Settings != null && m_Settings.m_CompatibilityMode);
    }

    public static void SetCompatibilityMode(bool enable)
    {
        m_TrafficLightInitializationSystem.Enabled = enable;
        m_TrafficLightSystem.Enabled = enable;

        m_PatchedTrafficLightInitializationSystem.SetCompatibilityMode(enable);
        m_PatchedTrafficLightSystem.SetCompatibilityMode(enable);

        LogDebug($"Compatibility mode is set to {enable}.");
    }

    public static bool IsCanary()
    {
        #if SHOW_CANARY_BUILD_WARNING
        return true;
        #else
        return false;
        #endif
    }

    public static void Assert(bool condition, string message = "", bool showInUI = false, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        if (condition == true)
        {
            return;
        }
        bool showsErrorsInUI = m_Log.showsErrorsInUI;
        m_Log.SetShowsErrorsInUI(showInUI);
        m_Log.Error($"Assertion failed!\n{message}\nExpression: {expression}");
        m_Log.SetShowsErrorsInUI(showsErrorsInUI);
    }
}
