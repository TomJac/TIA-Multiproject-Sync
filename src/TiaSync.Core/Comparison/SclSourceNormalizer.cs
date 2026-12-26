using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaSync.Core.Comparison;

/// <summary>
/// Bereitet von TIA generierte Quellen (.scl, .db, .udt) für den Vergleich auf.
/// Arbeitet rein textbasiert und braucht kein TIA Portal.
/// </summary>
public static class SclSourceNormalizer
{
    public sealed class Options
    {
        public bool CollapseWhitespace { get; set; } = true;
        public bool StripComments { get; set; }
        public bool StripVersion { get; set; } = true;
        /// <summary>Startwerte in Deklarationen ("x : Int := 5;") und den BEGIN-Teil eines DATA_BLOCK entfernen.</summary>
        public bool StripStartValues { get; set; }
    }

    private static readonly Regex VersionLine = new(@"^\s*VERSION\s*:", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TitleLine = new(@"^\s*TITLE\s*=", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex BeginLine = new(@"^\s*BEGIN\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex EndDataBlockLine = new(@"^\s*END_DATA_BLOCK\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex DataBlockHeader = new(@"^\s*DATA_BLOCK\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex EmptyDbVarLine = new(@"^\s*VAR\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex NonRetainLine = new(@"^\s*NON_RETAIN\s*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<string> Normalize(string source, Options options)
    {
        var text = source.Replace("\r\n", "\n").Replace('\r', '\n');
        if (options.StripComments)
            text = RemoveComments(text);

        var lines = text.Split('\n');
        var result = new List<string>(lines.Length);
        var isDataBlock = lines.Any(l => DataBlockHeader.IsMatch(l));
        var inDbBeginSection = false;
        // Leerer DB (ohne VAR-Abschnitt): TIA schreibt je nach Vorgeschichte "NON_RETAIN" in die Quelle,
        // obwohl es keine Variable gibt, für die das gelten könnte. Im SimaticML steht davon nichts.
        var emptyDataBlock = isDataBlock && !lines.Any(l => EmptyDbVarLine.IsMatch(l));

        foreach (var raw in lines)
        {
            var line = raw;

            if (emptyDataBlock && NonRetainLine.IsMatch(line))
                continue;

            if (options.StripVersion && VersionLine.IsMatch(line))
                continue;
            if (options.StripComments && TitleLine.IsMatch(line))
                continue;

            if (options.StripStartValues && isDataBlock)
            {
                if (BeginLine.IsMatch(line)) { inDbBeginSection = true; result.Add("BEGIN"); continue; }
                if (EndDataBlockLine.IsMatch(line)) inDbBeginSection = false;
                else if (inDbBeginSection) continue;
            }

            if (options.StripStartValues)
                line = RemoveDeclarationStartValue(line);

            if (options.CollapseWhitespace)
            {
                line = Whitespace.Replace(line, " ").Trim();
                if (line.Length == 0)
                    continue;
            }
            else
            {
                line = line.TrimEnd();
            }

            result.Add(line);
        }

        return result;
    }

    /// <summary>
    /// Entfernt "// ...", "(* ... *)" und "/* ... */". Inhalte von Strings ('...') und Namen in Anführungszeichen ("...")
    /// bleiben unangetastet.
    /// </summary>
    public static string RemoveComments(string text)
    {
        var sb = new StringBuilder(text.Length);
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (c == '\'' || c == '"')
            {
                var end = text.IndexOf(c, i + 1);
                if (end < 0) end = text.Length - 1;
                sb.Append(text, i, end - i + 1);
                i = end + 1;
                continue;
            }

            if (c == '/' && next == '/')
            {
                var end = text.IndexOf('\n', i);
                i = end < 0 ? text.Length : end;
                continue;
            }

            if ((c == '(' && next == '*') || (c == '/' && next == '*'))
            {
                var close = c == '(' ? "*)" : "*/";
                var end = text.IndexOf(close, i + 2, StringComparison.Ordinal);
                var stop = end < 0 ? text.Length : end + 2;
                // Zeilenumbrüche erhalten, damit die Zeilenstruktur stabil bleibt.
                for (var k = i; k < stop; k++)
                    if (text[k] == '\n') sb.Append('\n');
                i = stop;
                continue;
            }

            sb.Append(c);
            i++;
        }
        return sb.ToString();
    }

    /// <summary>
    /// "speed { S7_SetPoint := 'True'} : Int := 100;" wird zu "speed { S7_SetPoint := 'True'} : Int;".
    /// Attribute in geschweiften Klammern bleiben erhalten.
    /// </summary>
    public static string RemoveDeclarationStartValue(string line)
    {
        var trimmed = line.TrimEnd();
        if (!trimmed.EndsWith(";", StringComparison.Ordinal) || trimmed.TrimStart().StartsWith("{", StringComparison.Ordinal))
            return line;

        var searchFrom = trimmed.LastIndexOf('}') + 1;
        var assign = trimmed.IndexOf(":=", searchFrom, StringComparison.Ordinal);
        if (assign < 0)
            return line;

        // Nur Deklarationen ("name : Typ := wert;"), keine Zuweisungen im Code: vor ":=" muss ein ":" stehen.
        var colon = trimmed.LastIndexOf(':', assign - 1);
        if (colon < 0 || colon < searchFrom)
            return line;

        return trimmed.Substring(0, assign).TrimEnd() + ";";
    }
}
