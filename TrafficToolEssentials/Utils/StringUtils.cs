// V443.43: Codepoint-sichere String-Kuerzung (Surrogate-Bugklasse, 13 Stellen behoben).
// Hintergrund: FixedString64Bytes/128Bytes haben eine Byte-Kapazitaet (61/125 UTF-8-Bytes).
// Die Truncation-Loops kuerzen so lange bis der UTF-8-Bytecount passt. Die alte Methode
// (Substring(0, Length-1)) entfernt den letzten CODE UNIT (char), nicht den letzten CODE POINT.
// Ein Emoji (z.B. 🚗) besteht aus 2 Code Units (Surrogate Pair): High D83D + Low DE97.
// Substring(0, Length-1) schneidet das Low Surrogate ab → kaputter Unicode → FixedString-
// Konstruktor wirft oder speichert Muell → Crash beim Laden eines Spielstands.

namespace C2VM.TrafficToolEssentials.Utils;

internal static class StringUtils
{
    /// <summary>
    /// Entfernt das letzte Unicode-Zeichen (Code Point) aus einem String.
    /// Bei Surrogate Pairs (Emojis, CJK Supplementary) werden BEIDE Code Units entfernt.
    /// Ersetzt das unsichere <c>s.Substring(0, s.Length - 1)</c> in FixedString-Truncation-Loops.
    /// </summary>
    internal static string TrimLastCodePoint(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        // Letztes char ist ein Low Surrogate (zweite Haelfte eines Paares) → beide entfernen
        if (s.Length >= 2 && char.IsLowSurrogate(s[s.Length - 1]))
            return s.Substring(0, s.Length - 2);
        // Normales char oder verwaistes High Surrogate → eines entfernen
        return s.Substring(0, s.Length - 1);
    }

    /// <summary>
    /// V447.0 (Serialisierungs-Audit): FORMEL-QUELLE fuer die UTF-8-Kuerzung auf FixedString64Bytes-Kapazitaet
    /// (61 Bytes) — null-sicher, Surrogate-sicher (TrimLastCodePoint). Vorher stand dieselbe while-Schleife an neun
    /// Stellen (CustomTrafficLights Deserialize + SetSyncGroupName, SyncGroup Deserialize/Ctor/SetName, DepotZoneData
    /// Deserialize, DepotZoneSystem.SetZoneName, LineCustomLabel, IntersectionCustomLabel); die beiden Label-
    /// KONSTRUKTOREN hatten gar keinen Guard. (TrafficControlZoneData/-System behalten ihre Kopie: compiled-out,
    /// TCZ_ENABLED ist nirgends definiert — eine blinde Aenderung ohne Compiler waere Raterei.) Ob der
    /// FixedString64Bytes-Konstruktor bei Ueberlauf wirft oder stumm Bytes abschneidet (V443.37: CopyFromTruncated,
    /// kein Throw) — in beiden Faellen kann ein zerschnittenes Surrogate-Paar als ungueltiges UTF-8 im Save landen.
    /// Wer FixedString64Bytes aus einem managed String baut, geht HIER durch. (Der UI-Eingabepfad
    /// SetIntersectionLabel kuerzt bewusst grapheme-weise per StringInfo, V443.37 — das bleibt dort.)
    /// </summary>
    internal static string TruncateToFixedString64(string s)
    {
        string safe = s ?? "";
        while (safe.Length > 0 && System.Text.Encoding.UTF8.GetByteCount(safe) > 61)
            safe = TrimLastCodePoint(safe);
        return safe;
    }

    /// <summary>
    /// V448.0: FORMEL-QUELLE fuer die Byte-Zahl, die Colossal.Serialization.Entities.BinaryWriter.Write(string) in den
    /// Save schreibt — Konsument sind die Laengen-Praefixe der string-tragenden Typen (CustomTrafficLights, SyncGroup,
    /// DepotZoneData), die ihren Payload VOR dem Schreiben kennen muessen. Belegt am Decomp (Colossal.Core.dll
    /// 2026-09-15, BinaryWriter.cs:171-178 Write(string) + :275-303 Write(char)): erst die Laenge als int in
    /// UTF-16-CHARS (4 B), dann JEDE char-Einheit einzeln als 1 B (&lt;= U+007F), 2 B (&lt;= U+07FF) oder 3 B (Rest).
    /// Das ist NICHT Encoding.UTF8.GetByteCount: ein Surrogat-Paar (Emoji) wird vom Writer als 2 x 3 B kodiert, UTF-8
    /// zaehlte 4 B — der Praefix waere um 2 B zu klein und der Drain eines kuenftigen Schemas liefe schief. Deshalb
    /// hier die Writer-Logik gespiegelt. Kein null-Guard: der Writer selbst wirft bei null (value.Length), und alle
    /// Aufrufer uebergeben FixedString64Bytes.ToString() (nie null) — ein Guard waere eine Attrappe.
    /// </summary>
    internal static int SerializedStringByteLength(string s)
    {
        int n = 4;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            n += c <= '\u007F' ? 1 : (c <= '߿' ? 2 : 3);
        }
        return n;
    }
}
