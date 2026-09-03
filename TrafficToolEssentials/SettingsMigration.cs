// V443.29 (Plan C Phase 1): Settings-Migration — Import aus alter Datei, Spiegel, Geister-Cleanup.
// Alle Engine-API-Aufrufe am Decomp verifiziert:
//   - SettingAsset.Fragment.variant/source/meta.path/guid (SettingAsset.cs:17-29)
//   - AssetDatabase.GetAssets<SettingAsset>() (AssetDatabase.cs:1076)
//   - JSON.WriteInto(Variant, ref object) (AssetDatabase.cs:633 = LoadSettings-Pfad)
//   - SourceMeta.path (SourceMeta.cs:13)
//   - canWriteSettings (AssetDatabase.cs:1177)
// V443.30: Import-NullRef geheilt. Ursache waren NICHT der WriteInto-Aufruf, sondern die V443.26-Alt-Keys
//   set-only Properties in jeder Bestandsdatei (Decoder-Getter-Zugriff, s. Settings.cs m_ForceNodeUpdate — dort
//   per [Colossal.Json.Exclude] geheilt). Der Import bleibt der Engine-Aufruf JSON.WriteInto OHNE Fragment.source
//   (Schutzlinie: die alte Datei darf nie "aktive" Quelle werden, s. ImportLegacyIfNeeded); Rettungspfad Key fuer
//   Key + Diagnose im Boot-Log (ImportVariant).
using Colossal.IO.AssetDatabase;
using Colossal.Json;

namespace C2VM.TrafficToolEssentials;

internal static class SettingsMigration
{
    // V443.35 (M-2, Persistierungs-Audit): Der Phase-1-Spiegel ist zugleich ein CRASH-BACKUP — .coc-Writes sind nicht
    // atomar (direktes LongFile.OpenReadWrite auf die Zieldatei, kein Temp+Rename: FileSystemDataSource.cs:819-846). Eine
    // halb geschriebene TrafficToolEssentials.coc ergibt beim Scan kein Asset (Parse-Fehler pro Datei gefangen, AssetDatabase.cs
    // :1967-1970) -> LoadSettings legt ein leeres Fallback-Fragment an (:641-665) -> ImportLegacyIfNeeded importiert aus dem
    // Spiegel. Phase 2 (Spiegel entfernen) GIBT DIESEN SCHUTZ AUF — bewusste Architektur-Entscheidung fuer spaeter.
    public const int kLegacyPhase = 1; // 1 = Doppelspur/Spiegel, 2 = Cleanup

    private static SettingAsset.Fragment s_LegacyFragment;
    private static SettingAsset.Fragment s_NewFragment;
    private static bool s_ImportedThisBoot;
    private static string s_BootSource = "defaults";

    // Formel-Quelle: "unser Fragment" = Block-Name UND Pfad muessen passen
    private static SettingAsset.Fragment FindOwnFragment(string blockName, string relativePath)
    {
        foreach (SettingAsset asset in AssetDatabase.global.GetAssets<SettingAsset>())
        {
            if (asset.name != blockName) continue;
            foreach (SettingAsset.Fragment f in asset)
            {
                if (!f.asset.database.canWriteSettings) continue;
                string p = f.meta.path;
                if (string.IsNullOrEmpty(p)) continue;
                if (p.Replace('\\', '/').EndsWith("/" + relativePath, System.StringComparison.OrdinalIgnoreCase))
                    return f;
            }
        }
        return null;
    }

    /// <summary>
    /// Schritt 3: Import aus der alten Datei (Block "Settings" in Settings.coc),
    /// NUR wenn die neue Datei keine geparsten Daten hat (Erststart nach Update).
    /// </summary>
    public static void ImportLegacyIfNeeded(TrafficToolEssentialsSettings settings)
    {
        try
        {
            s_NewFragment = FindOwnFragment(
                TrafficToolEssentialsSettings.kSettingsBlockName,
                TrafficToolEssentialsSettings.kNewRelativePath);
            s_LegacyFragment = FindOwnFragment(
                TrafficToolEssentialsSettings.kLegacyBlockName,
                TrafficToolEssentialsSettings.kLegacyRelativePath);

            // Neue Datei hat geparste Daten? → kein Import noetig (Folgestart)
            bool newHasData = s_NewFragment?.variant is ProxyObject po && po.Count > 0;
            if (newHasData) { s_BootSource = "new"; return; }

            // Keine alte Datei? → Defaults (Neuinstallation)
            if (s_LegacyFragment == null) { s_BootSource = "defaults"; return; }

            // Fremd-Mod besitzt den Block "Settings"? → NICHT importieren
            if (s_LegacyFragment.source != null && !ReferenceEquals(s_LegacyFragment.source, settings))
            {
                Mod.LogWarn($"[TTE-Settings] legacy block 'Settings' is owned by {s_LegacyFragment.source.GetType().FullName} — import skipped");
                s_LegacyFragment = null;
                s_BootSource = "defaults(foreign-owned-legacy)";
                return;
            }

            // Legacy-Daten vorhanden?
            if (s_LegacyFragment.variant is not ProxyObject legacy || legacy.Count == 0)
            {
                s_BootSource = "defaults(empty-legacy)";
                return;
            }

            // V443.30: Import = exakt der Engine-Aufruf (AssetDatabase.cs:633, JSON.WriteInto mit ref object) —
            // bewusst OHNE AssetDatabase.LoadSettings(kLegacyBlockName). Ein V443.29-Zwischenstand tat genau das
            // (nie im Spiel gelaufen) und begruendete es mit "WriteInto mit geboxtem object-ref nimmt einen falschen
            // Decode-Pfad" — falsch: die Engine ruft WriteInto identisch (ref object). Der NullRef kam aus den
            // V443.26-Alt-Keys set-only Properties (s. Settings.cs m_ForceNodeUpdate, dort per [Exclude] geheilt).
            // LoadSettings waere hier ein ECHTER Schaden: es setzt Fragment.source = settings auf JEDEM Fragment
            // des Named-Assets "Settings" (:631) — (a) ApplyAndSave landet via GetTargetSetting (:822-838, erstes
            // Asset mit passendem source-Typ) in der ALTEN Datei statt der neuen, (b) jede Fremd-.coc mit einem
            // Block "Settings" (DefaultAssetFactory.cs:200-211: ein Named-Asset pro Blockname, Fragmente aus ALLEN
            // Dateien) wird beim naechsten Save mit UNSEREN Werten ueberschrieben (SettingAsset.cs:184/232:
            // source != null -> Dump(source)), (c) deren JSON wuerde in unser Objekt dekodiert (gleichnamige Keys).
            int imported = ImportVariant(legacy, settings, out int total, out string failed);
            s_ImportedThisBoot = imported > 0; // >0 => Erst-Save in FinishBoot legt die neue Datei an
            s_BootSource = (imported == total)
                ? "legacy-import"
                : $"legacy-import(partial {imported}/{total}, failed: {failed})";
        }
        catch (System.Exception ex)
        {
            // V443.30: ehrlicher Text — hier landet nur noch, was VOR dem Decode scheitert (Fragment-Suche);
            // ImportVariant faengt Decode-Fehler selbst. Das alte "keeping defaults" war falsch: bei einem
            // Decode-Abbruch waren alle Keys VOR dem Fehler bereits gesetzt.
            Mod.LogWarn($"[TTE-Settings] legacy import aborted before decoding: {Describe(ex)}");
            s_BootSource = "defaults(import-aborted)";
        }
    }

    /// <summary>
    /// V443.30: Schreibt die Legacy-Werte ins Settings-Objekt. Formel-Quelle ist der Engine-Aufruf in
    /// AssetDatabase.LoadSettings (:633): JSON.WriteInto(variant, ref object). Normalfall: EIN Aufruf.
    /// Scheitert er (bei ~200k Bestandsdateien ist jede unbekannte Fehlerklasse denkbar), rettet ein zweiter
    /// Lauf Key fuer Key, was zu retten ist, und benennt die Verlierer fuers Boot-Log — denn es gibt nur EINE
    /// Chance: der Quit-Save legt die neue Datei an, danach importiert kein Start mehr (newHasData).
    /// Bewusste Nebenwirkung NUR im Rettungspfad: jeder WriteInto-Aufruf feuert die [AfterDecode]-Hooks
    /// (ModSetting.ApplyKeyBindings -> InputManager.SetBindings), also einmal pro Key statt einmal — idempotent,
    /// es werden jeweils die aktuellen Property-Werte gesetzt.
    /// </summary>
    /// <returns>Anzahl importierter Keys (== total bei Erfolg des Voll-Decodes).</returns>
    private static int ImportVariant(ProxyObject legacy, TrafficToolEssentialsSettings settings, out int total, out string failed)
    {
        total = legacy.Count;
        failed = "";
        object target = settings;
        try
        {
            JSON.WriteInto(legacy, ref target);
            return total;
        }
        catch (System.Exception ex)
        {
            Mod.LogWarn($"[TTE-Settings] legacy import: full decode failed ({Describe(ex)}) - retrying key by key");
        }

        int imported = 0;
        var failedKeys = new System.Text.StringBuilder();
        foreach (System.Collections.Generic.KeyValuePair<string, Variant> kv
                 in (System.Collections.Generic.IEnumerable<System.Collections.Generic.KeyValuePair<string, Variant>>)legacy)
        {
            var single = new ProxyObject(1);
            single.Add(kv.Key, kv.Value);
            try
            {
                JSON.WriteInto(single, ref target);
                imported++;
            }
            catch (System.Exception ex)
            {
                if (failedKeys.Length > 0) failedKeys.Append(", ");
                failedKeys.Append(kv.Key).Append('=').Append(Describe(ex));
            }
        }
        failed = failedKeys.ToString();
        return imported;
    }

    // V443.30: Reflection-Invoke wickelt Setter-/AfterDecode-Fehler in TargetInvocationException — fuer die
    // Diagnose den echten Typ nennen. (NACKTE Exceptions stammen aus dem Decoder selbst, z.B. der Getter-Zugriff
    // auf eine set-only Property, s. Settings.cs m_ForceNodeUpdate.)
    private static string Describe(System.Exception ex)
    {
        while (ex is System.Reflection.TargetInvocationException tie && tie.InnerException != null)
            ex = tie.InnerException;
        return $"{ex.GetType().Name}: {ex.Message}";
    }

    /// <summary>
    /// Schritt 4: Spiegel in der alten Datei nachfuehren (Downgrade-Sicherheit).
    /// Schreibt ALLE aktuellen Werte als variant in das Legacy-Fragment.
    /// </summary>
    private static void RefreshLegacyMirror(TrafficToolEssentialsSettings settings)
    {
        if (kLegacyPhase != 1 || s_LegacyFragment == null) return;
        if (s_LegacyFragment.source != null && !ReferenceEquals(s_LegacyFragment.source, settings)) return;

        try
        {
            // Spiegel via Dump→Load (vermeidet Colossal.AssetPipeline-Dependency die MakeVariant zieht)
            string json = JSON.Dump(settings);
            if (!string.IsNullOrEmpty(json))
            {
                var mirror = JSON.Load(json);
                if (mirror is ProxyObject po && po.Count > 0)
                    s_LegacyFragment.variant = po;
            }
        }
        catch (System.Exception ex)
        {
            Mod.LogWarn($"[TTE-Settings] mirror refresh failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Schritt 4b: Geister-Bloecke leeren (9AAAAAAA etc.).
    /// Alle Fragmente unserer alten Datei-GUID die NICHT "Settings" heissen.
    /// </summary>
    private static int ClearGhostBlocks()
    {
        if (s_LegacyFragment == null) return 0;
        int n = 0;
        foreach (SettingAsset asset in AssetDatabase.global.GetAssets<SettingAsset>())
        {
            if (asset.name == TrafficToolEssentialsSettings.kLegacyBlockName) continue;
            foreach (SettingAsset.Fragment f in asset)
            {
                if (f.guid == s_LegacyFragment.guid && f.source == null)
                {
                    f.variant = new ProxyObject();
                    n++;
                }
            }
        }
        return n;
    }

    /// <summary>
    /// Schritt 5: Vor jedem ApplyAndSave den Spiegel aktualisieren.
    /// </summary>
    public static void OnBeforeApplyAndSave(TrafficToolEssentialsSettings settings)
    {
        try { RefreshLegacyMirror(settings); }
        catch (System.Exception ex) { Mod.LogWarn($"[TTE-Settings] pre-save mirror failed: {ex.Message}"); }
    }

    /// <summary>
    /// Schritt 6: Boot-Abschluss — Diagnose, Geister, Spiegel, Erst-Save.
    /// </summary>
    public static void FinishBoot(TrafficToolEssentialsSettings settings)
    {
        try
        {
            int ghosts = ClearGhostBlocks();
            RefreshLegacyMirror(settings);

            // F-2 Beweiszahl: Anzahl SettingAssets mit unserem Typnamen (MUSS 1 sein)
            int sameName = 0;
            foreach (SettingAsset asset in AssetDatabase.global.GetAssets<SettingAsset>())
                foreach (SettingAsset.Fragment f in asset)
                    if (f.source != null && f.asset.database.canWriteSettings
                        && f.source.GetType().Name == settings.GetType().Name)
                    { sameName++; break; }

            Mod.LogInfo($"[TTE-Settings] source={s_BootSource}, legacyMirror={(s_LegacyFragment != null ? "on" : "off")}, ghostBlocks={ghosts}, sameNameAssets={sameName}, phase={kLegacyPhase}");

            if (s_ImportedThisBoot)
                settings.ApplyAndSave(); // EIN Save — neue Datei binnen ~250 ms auf Disk (V443.35: Disk-Write koalesziert, s. Settings.RequestCoalescedSave)
        }
        catch (System.Exception ex)
        {
            Mod.LogWarn($"[TTE-Settings] boot finish failed: {ex.Message}");
        }
    }
}
