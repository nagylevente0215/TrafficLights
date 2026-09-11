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
}
