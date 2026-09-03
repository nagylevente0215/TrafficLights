using System;
using System.Collections.Generic;
using Game;
using Game.Pathfind;
using Game.Prefabs;
using Unity.Collections;
using Unity.Entities;

namespace C2VM.TrafficToolEssentials.Systems;

/// <summary>
/// V442.53: Modifiziert Pathfinding-Kosten basierend auf User-Settings (Options-Menü).
/// Wirkt auf PathfindPrefab-Entities (wenige pro Spiel — typisch je EINE pro Lane-Typ).
///
/// Vanilla-Defaults (Decomp CarPathfind.cs / PedestrianPathfind.cs, [SICHER]):
///   UnsafeCrosswalkCost = (0, 100, 0,  5) — Behaviour 100  [Ped]
///   UnsafeUTurnCost     = (0,  50, 0, 10) — Behaviour  50  [Car]
///   TurningCost         = (0,   0, 0,  1) — Comfort     1  [Car]
///   LaneCrossCost       = (0,   0, 0,  2) — Comfort     2  [Car]
///
/// Slider-Semantik: 100 = Vanilla (Standard), 0 = deaktiviert, 500 = 5x staerker.
/// Skalierung je Kostentyp:
///   Penalty-Slider (Unsafe*): nur Behaviour (.y) — die "Extra-Strafe" skaliert,
///     Grundkosten (Comfort) bleiben stabil, damit 0% = "keine Extra-Strafe" (nicht
///     "billiger als die sichere Variante").
///   Cost-Slider (Turning, LaneCross): nur Comfort (.w) — die einzige non-zero
///     Dimension im Vanilla-Default. Fremd-Mod-Aenderungen an anderen Dimensionen
///     bleiben erhalten (Daten kommen aus aktueller Entity, nicht aus Cache).
/// </summary>
public partial class PathfindCostModifierSystem : GameSystemBase
{
    // Vanilla-Defaults: beim ERSTEN Game-Load gecacht, nie danach geaendert.
    // Kein Hardcoding — so lesen wir die echten Base-Game-Daten (CLAUDE.md Daten-Hierarchie 1b).
    private PathfindCosts m_VanillaCrosswalkCost;  // Ped: Behaviour=100
    private PathfindCosts m_VanillaUTurnCost;      // Car: Behaviour=50
    private PathfindCosts m_VanillaTurningCost;    // Car: Comfort=1
    private PathfindCosts m_VanillaLaneCrossCost;  // Car: Comfort=2
    private bool m_VanillaCached;

    // V442.56 Mod-Kompatibilitaet: Runtime-Detection konfligierender Pathfinding-Mods.
    // Zweistufig: (1) Assembly-Scan fuer BEKANNTE Mods (UI-Warnung mit Name),
    //             (2) Value-Check gegen Vanilla-Defaults fuer UNBEKANNTE Mods (Log-Warnung).
    // Muster: RealisticPathFinding/Time2WorkInterop.cs (AppDomain-Scan, bewaehrtes CS2-Oekosystem-Pattern).
    private string m_ConflictModNames;   // null = kein Konflikt, sonst kommagetrennte Namen
    // V442.56: [FUTURE] Fuer zukuenftige UI-Warnung bei unbekannten Mods (nur Assembly-Detection
    // hat aktuell ein UI-Banner; Value-Check loggt nur). Das Feld wird in CheckVanillaValueIntegrity
    // gesetzt und dort fuer den Log-Guard gelesen — als Feld gehalten fuer die geplante Erweiterung.
    private bool m_ValuesModified;
    private int m_WatchdogReapplyCount; // V442.58: Rate-Limiting fuer Watchdog-LogWarn

    // V442.83: Die V442.60-m_LastApplied-Felder sind ENTFERNT — der V442.61-Umbau
    // ("bei Konflikt komplett deaktivieren, sonst immer alle Dimensionen schreiben")
    // hat ihren einzigen Lese-Pfad (cwChanged-Vergleich) beseitigt; danach waren sie
    // write-only (CS0414 schweigt bei nicht-konstanten Zuweisungen — Handarbeit-Fund
    // im V442.83-E2E-Trace, exakt die CLAUDE.md-Bugklasse).

    /// <summary>Fuer die UI: kommagetrennte Namen erkannter Konflikt-Mods, oder null.</summary>
    public string ConflictModNames => m_ConflictModNames;

    /// <summary>V442.61: True wenn TTE-Pathfinding komplett deaktiviert (Fremd-Mod erkannt).
    /// Frontend nutzt das fuer Slider-Grayout.</summary>
    public bool IsDisabled => m_ConflictModNames != null || m_ValuesModified;

    private EntityQuery m_CarQuery;
    private EntityQuery m_PedQuery;

    protected override void OnCreate()
    {
        base.OnCreate();
        m_CarQuery = GetEntityQuery(ComponentType.ReadWrite<PathfindCarData>());
        m_PedQuery = GetEntityQuery(ComponentType.ReadWrite<PathfindPedestrianData>());
        Enabled = false; // V442.58: Watchdog startet erst nach dem ersten Game-Load (s.u.)
        // V442.83 (Zessons [2]): Assembly-Scan schon beim Systemstart — damit die
        // Options-Menue-Slider (SettingsUIDisableByCondition -> IsPathfindingConflict)
        // bereits im HAUPTMENUE korrekt ausgegraut sind, nicht erst nach dem ersten
        // Game-Load. Reiner Namens-Scan, keine Entity-Zugriffe — im Menue sicher.
        DetectConflictingMods();
    }

    // V442.58: Watchdog-Intervall — alle 256 Frames (~4s bei 60 FPS) pruefen ob eine
    // andere Mod unsere Pathfind-Werte ueberschrieben hat. Leichtgewichtig: nur 1-2
    // Entities lesen + vergleichen, kein Job, kein Write wenn alles stimmt.
    // 256 = 2er-Potenz (Pflicht, sonst Engine-Exception "not power of 2").
    public override int GetUpdateInterval(SystemUpdatePhase phase)
    {
        return 256;
    }

    protected override void OnGameLoadingComplete(Colossal.Serialization.Entities.Purpose purpose, GameMode mode)
    {
        if ((mode & GameMode.GameOrEditor) == 0)
        {
            // V442.83 (A2): Beim Wechsel Game -> Hauptmenue den Watchdog STOPPEN —
            // vorher blieb Enabled=true aus der Session stehen und OnUpdate lief im
            // Menue alle 256 Frames weiter (harmlos, aber sinnlos: keine Sim).
            Enabled = false;
            return;
        }
        DetectConflictingMods(); // sets Mod.HasPathfindingConflict via IsDisabled
        CacheVanillaDefaults();
        CheckVanillaValueIntegrity(); // may set m_ValuesModified → update flag again
        Mod.HasPathfindingConflict = IsDisabled; // V443.12: refresh after value-drift check
        m_WatchdogReapplyCount = 0; // V442.60 (K2): Frischer Start fuer Watchdog-Logging
        ApplyCosts();
        Enabled = true; // V442.58: Watchdog aktivieren — ab jetzt periodische Pruefung
    }

    protected override void OnUpdate()
    {
        // V442.58: Watchdog — prueft periodisch (alle ~4s, s. GetUpdateInterval) ob eine
        // andere Mod unsere Pathfind-Werte ueberschrieben hat.
        if (!m_VanillaCached) return;
        var settings = Mod.m_Settings;
        if (settings == null) return;

        // V442.61 (Jens-Entscheid): Bei erkanntem Fremd-Mod ist TTE komplett deaktiviert —
        // Watchdog still. Kein Re-Apply, kein Werte-Check. RPF/CVP haben freie Bahn.
        bool hasConflict = m_ConflictModNames != null || m_ValuesModified;
        if (hasConflict) return;

        // Kein Fremd-Mod: Re-Apply nur wenn der User mindestens einen Slider non-default hat.
        bool hasCustomValues = settings.m_UnsafeCrosswalkCostScale != 100
                            || settings.m_UnsafeUTurnCostScale != 100
                            || settings.m_TurningCostScale != 100
                            || settings.m_LaneCrossCostScale != 100;
        if (!hasCustomValues) return;

        if (!AreValuesAsExpected(settings))
        {
            // V442.60 (L3): Bei unerwarteter Abweichung: Mod-Detection erneuern —
            // faengt Hot-Load-Mods, die NACH dem Game-Load geladen wurden (Decomp
            // GameManager.cs:1575, Initialize reinitialize:true).
            DetectConflictingMods(); // sets Mod.HasPathfindingConflict
            if (m_ConflictModNames != null)
            {
                CheckVanillaValueIntegrity();
                Mod.HasPathfindingConflict = IsDisabled; // V443.12: refresh after value-drift
                // V442.61: Neuer Mod erkannt — TTE komplett deaktiviert, UI aktualisieren
                Systems.UI.UISystem.m_SimSettingsStateBinding?.Update();
                return; // NICHT re-applyen — TTE ist ab jetzt deaktiviert
            }

            ApplyCosts();
            m_WatchdogReapplyCount++;
            if (m_WatchdogReapplyCount == 1)
            {
                Mod.LogWarn("[PathfindCost] Watchdog: another mod overwrote pathfinding costs — re-applied TTE settings. (Further re-applies logged at debug level.)");
            }
            else
            {
                Mod.LogDebug($"[PathfindCost] Watchdog: re-applied (#{m_WatchdogReapplyCount}).");
            }
        }
    }

    /// <summary>
    /// Cached die originalen Pathfinding-Kosten vor unserer Modifikation.
    /// Einmal pro SESSION (erster Game-Load), VOR dem ersten ApplyCosts.
    /// Die gecachten Werte sind die Basis fuer JEDEN Multiplikator — so
    /// driften die Werte nie (egal wie oft der User den Slider hin und
    /// her schiebt oder Saves wechselt).
    /// V442.54: Guard gegen erneutes Cachen — Prefab-Entities koennten bei
    /// Save-Wechsel (ohne App-Neustart) unsere MODIFIZIERTEN Werte tragen
    /// (sie ueberleben den Load, IPrefabInitialize laeuft nur beim Erstellen).
    /// Ohne Guard wuerde die modifizierte .y/.w als "Vanilla" gecacht, und
    /// die naechste Skalierung basiert auf dem falschen Baseline (Drift).
    /// </summary>
    private void CacheVanillaDefaults()
    {
        // V442.54: Vanilla-Baseline nur EINMAL pro Session cachen.
        // Bei App-Neustart wird das System neu erstellt (m_VanillaCached = false).
        if (m_VanillaCached) return;
        var pedEntities = m_PedQuery.ToEntityArray(Allocator.Temp);
        if (pedEntities.Length > 0)
        {
            var data = EntityManager.GetComponentData<PathfindPedestrianData>(pedEntities[0]);
            m_VanillaCrosswalkCost = data.m_UnsafeCrosswalkCost;
        }
        int pedCount = pedEntities.Length;
        pedEntities.Dispose();

        var carEntities = m_CarQuery.ToEntityArray(Allocator.Temp);
        if (carEntities.Length > 0)
        {
            var data = EntityManager.GetComponentData<PathfindCarData>(carEntities[0]);
            m_VanillaUTurnCost = data.m_UnsafeUTurnCost;
            m_VanillaTurningCost = data.m_TurningCost;
            m_VanillaLaneCrossCost = data.m_LaneCrossCost;
        }
        int carCount = carEntities.Length;
        carEntities.Dispose();

        // V442.56: Nur cachen wenn BEIDE Entity-Typen vorhanden sind.
        // Bei leeren Queries (theoretisch: korrupter Load) wuerden Default-Werte (alle 0)
        // als Baseline dienen und CheckVanillaValueIntegrity irreführend warnen.
        // Besser beim naechsten Load erneut versuchen.
        m_VanillaCached = pedCount > 0 && carCount > 0;
        if (m_VanillaCached)
        {
            Mod.LogDebug($"[PathfindCost] Vanilla cached ({pedCount} Ped, {carCount} Car): CW.y={m_VanillaCrosswalkCost.m_Value.y:F0}, UT.y={m_VanillaUTurnCost.m_Value.y:F0}, Turn.w={m_VanillaTurningCost.m_Value.w:F0}, LaneCross.w={m_VanillaLaneCrossCost.m_Value.w:F0}");
        }
        else
        {
            Mod.LogWarn($"[PathfindCost] Cannot cache vanilla defaults — missing entities ({pedCount} Ped, {carCount} Car). Will retry on next load.");
        }
    }

    /// <summary>
    /// V442.56: Scannt geladene Assemblies nach bekannten Pathfinding-Mods.
    /// Muster: RealisticPathFinding/Time2WorkInterop.cs (AppDomain-Scan, bewaehrtes CS2-Pattern).
    /// NUR Assembly.GetName().Name — kein GetTypes() noetig (vermeidet ReflectionTypeLoadException).
    /// Laeuft bei jedem Game-Load (OnGameLoadingComplete), NICHT pro Frame.
    /// V442.58: CS2 kann Code-Mods zur Laufzeit hot-loaden (Decomp GameManager.cs:1575,
    /// Initialize reinitialize:true); Hot-UNLOAD zeigt nur RequireRestart-Notification.
    /// Der Watchdog (OnUpdate) faengt den Fall ab, dass eine nachgeladene Mod schreibt.
    /// </summary>
    private void DetectConflictingMods()
    {
        var found = new List<string>();
        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var name = asm.GetName().Name;
                    // V442.56/64: Bekannte Pathfinding-Mods (Quellcode-Recherche, [SICHER]):
                    // CVP schreibt m_UnsafeUTurnCost + m_LaneCrossCost (Harmony Prefix, flat-replace).
                    // RPF (github.com/ruzbeh0/RealisticPathFinding) schreibt m_TurningCost,
                    // m_UnsafeTurningCost, m_CurveAngleCost, m_UTurnCost, m_UnsafeUTurnCost
                    // (CarPrefabTurnCostFactorSystem, ECS, Multiplikator auf gespeicherte Orig)
                    // + m_UnsafeCrosswalkCost, m_CrosswalkCost (PedestrianCrosswalkCostFactorSystem).
                    // Beide schreiben auf Prefab-Entities, skalierend mit eigener Orig-Speicherung.
                    if (name == "CustomVehiclePathfind") found.Add("Custom Vehicle Pathfind");
                    if (name == "RealisticPathFinding") found.Add("Realistic PathFinding");
                }
                catch
                {
                    // Einzelne Assembly kann fehlschlagen (z.B. dynamisch generierte) — still ignorieren.
                }
            }
        }
        catch
        {
            // AppDomain-Scan darf NIEMALS den Game-Load brechen.
        }

        m_ConflictModNames = found.Count > 0 ? string.Join(", ", found) : null;
        // V443.12: Static flag — readable from Settings.IsPathfindingConflict() without
        // a World/System reference (m_World is null in the main menu, but the assembly
        // scan already ran in OnCreate). Updated on EVERY call (OnCreate + OnGameLoad +
        // Watchdog hot-load detection) so the flag tracks the latest state.
        Mod.HasPathfindingConflict = IsDisabled;
        if (m_ConflictModNames != null)
        {
            Mod.LogWarn($"[PathfindCost] Conflicting pathfinding mod(s) detected: {m_ConflictModNames}. " +
                        "Slider baseline will be verified against vanilla defaults (Decomp-Fallback).");
        }
    }

    /// <summary>
    /// V442.56: Prueft die gecachten Baseline-Werte gegen die bekannten Vanilla-Defaults
    /// (Decomp CarPathfind.cs / PedestrianPathfind.cs, [SICHER]).
    /// Abweichung = eine andere Mod (bekannt oder unbekannt) hat VOR uns geschrieben.
    /// Ergebnis: m_ValuesModified-Flag + Decomp-Fallback (gecachte Baseline auf echte
    /// Vanilla-Werte korrigieren, V442.57) + Log-Warnung.
    /// KEIN UI-Alarm bei Value-Check allein — nur bei Assembly-Detection (konkret + actionable).
    /// </summary>
    private void CheckVanillaValueIntegrity()
    {
        if (!m_VanillaCached) return;

        // Bekannte Vanilla-Defaults (Decomp, [SICHER]):
        const float VANILLA_CW_Y = 100f;   // UnsafeCrosswalkCost.y (Ped Behaviour)
        const float VANILLA_UT_Y = 50f;    // UnsafeUTurnCost.y (Car Behaviour)
        const float VANILLA_TURN_W = 1f;   // TurningCost.w (Car Comfort)
        const float VANILLA_LC_W = 2f;     // LaneCrossCost.w (Car Comfort)

        var diffs = new List<string>();
        if (Math.Abs(m_VanillaCrosswalkCost.m_Value.y - VANILLA_CW_Y) > 0.01f)
            diffs.Add($"CW.y={m_VanillaCrosswalkCost.m_Value.y:F1} (expected {VANILLA_CW_Y})");
        if (Math.Abs(m_VanillaUTurnCost.m_Value.y - VANILLA_UT_Y) > 0.01f)
            diffs.Add($"UT.y={m_VanillaUTurnCost.m_Value.y:F1} (expected {VANILLA_UT_Y})");
        if (Math.Abs(m_VanillaTurningCost.m_Value.w - VANILLA_TURN_W) > 0.01f)
            diffs.Add($"Turn.w={m_VanillaTurningCost.m_Value.w:F2} (expected {VANILLA_TURN_W})");
        if (Math.Abs(m_VanillaLaneCrossCost.m_Value.w - VANILLA_LC_W) > 0.01f)
            diffs.Add($"LC.w={m_VanillaLaneCrossCost.m_Value.w:F2} (expected {VANILLA_LC_W})");

        // V442.83 (A5, E2E-Trace-Fund): SESSION-LATCH — einmal erkannter Value-Drift bleibt
        // erkannt. Ohne Latch loeschte sich das Flag beim ZWEITEN Load derselben Session
        // selbst: CheckVanillaValueIntegrity prueft die GECACHTE Baseline, und die wurde
        // beim ersten Fund per Decomp-Fallback auf die Vanilla-Konstanten KORRIGIERT —
        // diffs sind ab dann leer, m_ValuesModified fiel auf false, und bei UNBEKANNTEN
        // Fremd-Mods (kein Assembly-Match) reaktivierte sich TTE nach einem Save-Wechsel:
        // Werte-Ping-Pong mit dem Fremd-Mod, exakt die Bugklasse aus DOKTRIN Abschnitt 6.
        // Legitimes Zuruecksetzen gibt es nur via App-Neustart (Mod-Deinstallation erfordert
        // in CS2 ohnehin einen Neustart; neue Session = frisches System = frischer Check).
        m_ValuesModified = m_ValuesModified || diffs.Count > 0;
        if (diffs.Count > 0)
        {
            // V442.57: Decomp-Fallback — die gecachten Baseline-Werte auf die bekannten
            // Vanilla-Werte korrigieren. Ohne Fallback wuerden unsere Slider relativ zum
            // Fremd-Mod-Wert skalieren (z.B. CVP setzt UTurn auf 10000 → unser "100%" = 10000
            // statt Vanilla 50). Slider-Semantik verspricht "100% = Vanilla" → MUSS stimmen.
            // Korrektur nur der SKALIERTEN Dimension (.y bzw. .w) — andere Dimensionen
            // des Fremd-Mods bleiben unberuehrt (unsere Skalierung fasst sie nie an).
            m_VanillaCrosswalkCost.m_Value.y = VANILLA_CW_Y;
            m_VanillaUTurnCost.m_Value.y = VANILLA_UT_Y;
            m_VanillaTurningCost.m_Value.w = VANILLA_TURN_W;
            m_VanillaLaneCrossCost.m_Value.w = VANILLA_LC_W;

            Mod.LogWarn($"[PathfindCost] Baseline values differ from vanilla: {string.Join(", ", diffs)}. " +
                        "Using Decomp-verified vanilla defaults as TTE slider baseline. " +
                        (m_ConflictModNames != null
                            ? $"Detected mod(s): {m_ConflictModNames}."
                            : "An unrecognized mod may have modified pathfinding costs."));
        }
    }

    /// <summary>
    /// V442.53: Wendet die User-Skalierung auf PathfindPrefab-Entities an.
    /// Aufgerufen: Game-Load, Slider-Aenderung, Options-Reset (V442.57), Watchdog (V442.58).
    /// V442.61 (Jens-Entscheid): Bei erkanntem Fremd-Mod schreibt TTE NICHTS — die andere
    /// Mod hat Vorrang. Der fruehe V442.58-Pro-Slider-Guard ist entfallen: bei Conflict wird
    /// komplett deaktiviert, ohne Conflict werden IMMER alle Dimensionen geschrieben
    /// (100% * Vanilla = Vanilla, harmlos). RPF/CVP haben eigene Scheduler.
    /// Leichtgewichtig: typisch 1-2 Entities, kein Job.
    /// </summary>
    public void ApplyCosts()
    {
        if (!m_VanillaCached) return;
        var settings = Mod.m_Settings;
        if (settings == null) return;

        // V442.61 (Jens-Entscheid): Bei erkanntem Fremd-Mod (Assembly oder Value-Check)
        // schreibt TTE NICHTS auf die Prefab-Entities. Komplett deaktiviert — kein
        // Pro-Slider-Guard, kein "nur non-default Slider schreiben". RPF/CVP haben eigene
        // Scheduler die die Entities auf ihre Werte setzen.
        bool hasConflict = m_ConflictModNames != null || m_ValuesModified;
        if (hasConflict)
        {
            Mod.LogDebug($"[PathfindCost] Skipping apply — conflicting mod(s) active: {m_ConflictModNames ?? "unknown (value drift)"}. TTE pathfinding costs fully disabled.");
            return;
        }

        // V442.56: Clamp als letzte Verteidigungslinie — LoadSettings schreibt DIREKT auf
        // die Hidden-Properties (nicht ueber die Option-Setter), daher kann eine korrupte
        // .coc-Datei oder Reflection-Zugriff beliebige Werte einschleusen.
        // Negative Scale = negative Kosten = Pathfinding BELOHNT statt bestraft = Chaos.
        float cwScale = Math.Clamp(settings.m_UnsafeCrosswalkCostScale, 0, 500) / 100f;
        float utScale = Math.Clamp(settings.m_UnsafeUTurnCostScale, 0, 500) / 100f;
        float turnScale = Math.Clamp(settings.m_TurningCostScale, 0, 500) / 100f;
        float lcScale = Math.Clamp(settings.m_LaneCrossCostScale, 0, 500) / 100f;

        // Kein Fremd-Mod — ALLE Dimensionen schreiben (100% * Vanilla = Vanilla, harmlos).
        // Pedestrian: UnsafeCrosswalkCost
        var pedEntities = m_PedQuery.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < pedEntities.Length; i++)
        {
            var data = EntityManager.GetComponentData<PathfindPedestrianData>(pedEntities[i]);
            // V442.53 (Polish): Lese AKTUELLE Entity-Daten, nicht Vanilla-Cache —
            // so bleiben Time/Money/Comfort auf ihrem Wert, nur Behaviour (.y) skaliert.
            var cost = data.m_UnsafeCrosswalkCost;
            cost.m_Value.y = m_VanillaCrosswalkCost.m_Value.y * cwScale;
            data.m_UnsafeCrosswalkCost = cost;
            EntityManager.SetComponentData(pedEntities[i], data);
        }
        pedEntities.Dispose();

        // Car: UnsafeUTurnCost + TurningCost + LaneCrossCost
        var carEntities = m_CarQuery.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < carEntities.Length; i++)
        {
            var data = EntityManager.GetComponentData<PathfindCarData>(carEntities[i]);

            // UnsafeUTurnCost: nur Behaviour (.y) aus Vanilla-Cache skalieren,
            // restliche Dimensionen aus aktueller Entity.
            var utCost = data.m_UnsafeUTurnCost;
            utCost.m_Value.y = m_VanillaUTurnCost.m_Value.y * utScale;
            data.m_UnsafeUTurnCost = utCost;

            // V442.54: TurningCost — nur Comfort (.w), die einzige non-zero Vanilla-Dimension.
            var turnCost = data.m_TurningCost;
            turnCost.m_Value.w = m_VanillaTurningCost.m_Value.w * turnScale;
            data.m_TurningCost = turnCost;

            // V442.54: LaneCrossCost — nur Comfort (.w), analog TurningCost.
            var lcCost = data.m_LaneCrossCost;
            lcCost.m_Value.w = m_VanillaLaneCrossCost.m_Value.w * lcScale;
            data.m_LaneCrossCost = lcCost;

            EntityManager.SetComponentData(carEntities[i], data);
        }
        carEntities.Dispose();

        Mod.LogDebug($"[PathfindCost] Applied: CW={settings.m_UnsafeCrosswalkCostScale}%, UT={settings.m_UnsafeUTurnCostScale}%, Turn={settings.m_TurningCostScale}%, LC={settings.m_LaneCrossCostScale}%");
    }

    /// <summary>
    /// V442.58: Prueft ob die aktuellen Prefab-Entity-Werte unserer Skalierung entsprechen.
    /// False = eine andere Mod hat nach uns geschrieben.
    /// V442.61: Wird nur bei !hasConflict aufgerufen (Watchdog bei Conflict deaktiviert) —
    /// daher IMMER alle Dimensionen pruefen (kein Pro-Slider-Guard mehr noetig).
    /// </summary>
    private bool AreValuesAsExpected(TrafficToolEssentialsSettings settings)
    {
        float cwScale = Math.Clamp(settings.m_UnsafeCrosswalkCostScale, 0, 500) / 100f;
        float utScale = Math.Clamp(settings.m_UnsafeUTurnCostScale, 0, 500) / 100f;
        float turnScale = Math.Clamp(settings.m_TurningCostScale, 0, 500) / 100f;
        float lcScale = Math.Clamp(settings.m_LaneCrossCostScale, 0, 500) / 100f;

        // V442.60 (L5): Ueber ALLE Car-Entities iterieren (nicht nur [0]). In Vanilla
        // gibt es typisch nur eine, aber Fremd-Mods koennten weitere erzeugen.
        var carEntities = m_CarQuery.ToEntityArray(Allocator.Temp);
        bool ok = true;
        for (int i = 0; i < carEntities.Length && ok; i++)
        {
            var data = EntityManager.GetComponentData<PathfindCarData>(carEntities[i]);
            ok = Math.Abs(data.m_UnsafeUTurnCost.m_Value.y - m_VanillaUTurnCost.m_Value.y * utScale) <= 0.01f
              && Math.Abs(data.m_TurningCost.m_Value.w - m_VanillaTurningCost.m_Value.w * turnScale) <= 0.01f
              && Math.Abs(data.m_LaneCrossCost.m_Value.w - m_VanillaLaneCrossCost.m_Value.w * lcScale) <= 0.01f;
        }
        carEntities.Dispose();

        // Ped-Entities: CW
        if (ok)
        {
            var pedEntities = m_PedQuery.ToEntityArray(Allocator.Temp);
            for (int i = 0; i < pedEntities.Length && ok; i++)
            {
                var data = EntityManager.GetComponentData<PathfindPedestrianData>(pedEntities[i]);
                ok = Math.Abs(data.m_UnsafeCrosswalkCost.m_Value.y - m_VanillaCrosswalkCost.m_Value.y * cwScale) <= 0.01f;
            }
            pedEntities.Dispose();
        }
        return ok;
    }

    /// <summary>
    /// V442.58: Vanilla-Werte wiederherstellen wenn das System entladen wird.
    /// Deckt: (1) zukunftssicherer Cleanup bei Code-Mod-Hot-Unload (CS2 kann Code-Mods
    ///            live nachladen, Decomp GameManager.cs:1575; Hot-Unload existiert noch nicht,
    ///            aber RequireRestart ist keine Garantie — User kann "No" klicken),
    ///        (2) saubere Hygiene bei App-Shutdown (Prefab-Entities koennten von spaeteren
    ///            Systemen noch gelesen werden).
    /// Bei Fremd-Mod: NICHT restoren — die gecachten Werte sind nach Decomp-Fallback VANILLA,
    /// nicht die Fremd-Mod-Werte. Zurueckschreiben wuerde den Fremd-Mod-Zustand ueberschreiben.
    /// Restore nur der SKALIERTEN Dimensionen (.y/.w), analog ApplyCosts.
    /// </summary>
    protected override void OnDestroy()
    {
        if (m_VanillaCached)
        {
            RestoreVanillaDefaults();
        }
        base.OnDestroy();
    }

    private void RestoreVanillaDefaults()
    {
        // V442.58: Bei erkanntem Fremd-Mod NICHT restoren — wir wissen nicht, was der
        // "korrekte" Zustand ist (die gecachten Werte sind nach Decomp-Fallback die echten
        // Vanilla-Konstanten, nicht die Fremd-Mod-Werte). Zurueckschreiben wuerde RPF/CVP-
        // Werte mit Vanilla ueberschreiben. CS2 Mod-Deaktivierung erfordert App-Neustart;
        // bei Neustart werden Prefab-Entities mit Vanilla re-initialisiert (PrefabInitializeSystem).
        if (m_ConflictModNames != null || m_ValuesModified)
        {
            Mod.LogDebug("[PathfindCost] Skipping restore — conflicting mod detected, vanilla restore would overwrite foreign values.");
            return;
        }

        // Kein Fremd-Mod: sichere Rueckkehr zu Vanilla.
        // Ped: CW.y zuruecksetzen
        var pedEntities = m_PedQuery.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < pedEntities.Length; i++)
        {
            var data = EntityManager.GetComponentData<PathfindPedestrianData>(pedEntities[i]);
            var cost = data.m_UnsafeCrosswalkCost;
            cost.m_Value.y = m_VanillaCrosswalkCost.m_Value.y;
            data.m_UnsafeCrosswalkCost = cost;
            EntityManager.SetComponentData(pedEntities[i], data);
        }
        pedEntities.Dispose();

        // Car: UT.y + Turn.w + LC.w zuruecksetzen
        var carEntities = m_CarQuery.ToEntityArray(Allocator.Temp);
        for (int i = 0; i < carEntities.Length; i++)
        {
            var data = EntityManager.GetComponentData<PathfindCarData>(carEntities[i]);

            var cost = data.m_UnsafeUTurnCost;
            cost.m_Value.y = m_VanillaUTurnCost.m_Value.y;
            data.m_UnsafeUTurnCost = cost;

            cost = data.m_TurningCost;
            cost.m_Value.w = m_VanillaTurningCost.m_Value.w;
            data.m_TurningCost = cost;

            cost = data.m_LaneCrossCost;
            cost.m_Value.w = m_VanillaLaneCrossCost.m_Value.w;
            data.m_LaneCrossCost = cost;

            EntityManager.SetComponentData(carEntities[i], data);
        }
        carEntities.Dispose();

        Mod.LogDebug("[PathfindCost] Restored vanilla defaults on system destroy.");
    }
}
