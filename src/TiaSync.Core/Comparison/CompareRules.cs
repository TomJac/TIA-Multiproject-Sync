using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace TiaSync.Core.Comparison;

/// <summary>
/// Regelwerk: legt fest, was als Unterschied zählt. Wird als JSON-Datei gespeichert (siehe Konzept, Abschnitt Vergleichsregeln).
/// </summary>
public sealed class CompareRules
{
    /// <summary>Leerzeichen, Tabs, Leerzeilen und Zeilenenden ignorieren.</summary>
    public bool IgnoreWhitespace { get; set; } = true;

    /// <summary>Kommentare und Titel zählen als "kosmetisch" statt als echter Unterschied.</summary>
    public bool CommentsAreCosmetic { get; set; } = true;

    /// <summary>Zeile "VERSION : x.y" im Bausteinkopf ignorieren.</summary>
    public bool IgnoreBlockVersion { get; set; } = true;

    /// <summary>Bausteinnummern ignorieren (nur relevant für den XML-Vergleich).</summary>
    public bool IgnoreBlockNumbers { get; set; } = true;

    /// <summary>Unterschiede nur in Startwerten von DBs als eigenen Status "Nur Startwerte" ausweisen.</summary>
    public bool SeparateStartValues { get; set; } = true;

    /// <summary>Adressen in Variablentabellen ignorieren (Anlagen haben andere Adressen als der Master).</summary>
    public bool IgnoreTagAddresses { get; set; } = true;

    /// <summary>
    /// Fehlersichere Bausteine (F_FBD, F_DB, FOB_RTG…) nicht vergleichen. Sie entstehen bei F-CPUs automatisch
    /// und lassen sich teils nicht exportieren.
    /// </summary>
    public bool ExcludeFailsafe { get; set; } = true;

    /// <summary>Objekte, deren Name auf eines dieser Muster passt (* und ? erlaubt), werden nicht verglichen.</summary>
    public List<string> ExcludeNamePatterns { get; set; } = new();

    /// <summary>Ordner im Projektbaum (Präfix des Gruppenpfads), die nicht verglichen werden.</summary>
    public List<string> ExcludeGroupPaths { get; set; } = new();

    public bool IsExcluded(string name, string groupPath)
    {
        if (ExcludeNamePatterns.Any(p => WildcardMatch(name, p)))
            return true;
        return ExcludeGroupPaths.Any(g =>
            groupPath.Equals(g, StringComparison.OrdinalIgnoreCase) ||
            groupPath.StartsWith(g.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase));
    }

    private static bool WildcardMatch(string text, string pattern)
    {
        var regex = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        return Regex.IsMatch(text, regex, RegexOptions.IgnoreCase);
    }
}
