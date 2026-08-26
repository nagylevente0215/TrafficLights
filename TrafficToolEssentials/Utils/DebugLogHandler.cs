using System;
using System.Runtime.CompilerServices;
using System.Text;

namespace C2VM.TrafficToolEssentials;

/// <summary>
/// V442.41 (Logging-Clean-up, Production-Perf): Interpolated-String-Handler fuer <c>Mod.LogDebug($"...")</c>.
///
/// PROBLEM: <c>Mod.LogDebug(string)</c> prueft das Debug-Flag erst IN der Methode — die String-Interpolation
/// am Aufrufer (Boxing, Formatierung, Allokation) lief damit bei ~200 Aufrufstellen AUCH in Production
/// (Debug AUS), teils pro Entity pro Sim-Zyklus (SyncGroupSystem) oder pro Rebuild (Flow Rivers,
/// Testrunde 18: Rumpf Log=8 ms bei Debug AN).
///
/// LOESUNG (C# 10, LangVersion 12): Fuer jeden Aufruf mit interpoliertem String waehlt der Compiler
/// diesen Handler statt des string-Overloads. Der Konstruktor meldet ueber <c>shouldAppend</c>, ob
/// ueberhaupt gebaut werden soll — bei Debug AUS ueberspringt der Compiler SAEMTLICHE Append-Aufrufe
/// (die Argument-Ausdruecke werden NICHT ausgewertet, kein Boxing, keine Allokation): Kosten = ein
/// Property-Read. Bei Debug AN entsteht derselbe Text wie bei <c>$"..."</c> (IFormattable.ToString(format,
/// null) = CurrentCulture, wie string.Format; Alignment wie string.Format).
///
/// Aufrufer bleiben unveraendert (<c>Mod.LogDebug($"...")</c>); der string-Overload bleibt fuer
/// Konstanten/Weiterleitungen. Beweis der Overload-Wahl: string-Overload temporaer entfernt, Build
/// listete NUR nicht-interpolierte Aufrufer (s. V442.41-Kommentar an Mod.LogDebug).
/// Thread-Sicherheit: kein geteilter Zustand (StringBuilder je Aufruf, nur bei AN).
/// </summary>
[InterpolatedStringHandler]
public ref struct DebugLogHandler
{
    private readonly StringBuilder m_Builder;

    public DebugLogHandler(int literalLength, int formattedCount, out bool shouldAppend)
    {
        shouldAppend = Mod.IsDebugLoggingEnabled;
        m_Builder = shouldAppend ? new StringBuilder(literalLength + formattedCount * 16) : null;
    }

    public bool Enabled => m_Builder != null;

    public void AppendLiteral(string value)
    {
        m_Builder.Append(value);
    }

    // Parameter-Namen "alignment"/"format" sind Teil des Compiler-Vertrags (benannte Argumente).
    public void AppendFormatted<T>(T value, int alignment = 0, string format = null)
    {
        string text = value is IFormattable formattable
            ? formattable.ToString(format, null)   // null = CurrentCulture, bitgleich zu $"{x:F1}"
            : value?.ToString();
        text ??= string.Empty;
        int pad = Math.Abs(alignment) - text.Length;
        if (alignment > 0 && pad > 0) m_Builder.Append(' ', pad);
        m_Builder.Append(text);
        if (alignment < 0 && pad > 0) m_Builder.Append(' ', pad);
    }

    public string GetFormattedText() => m_Builder?.ToString() ?? string.Empty;
}
