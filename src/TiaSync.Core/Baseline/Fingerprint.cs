using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;

namespace TiaSync.Core.Baseline;

/// <summary>
/// Fingerabdruck eines exportierten Objekts für die Basislinie. Er ist unempfindlich gegen alles, was
/// zwischen Master und Anlage bewusst unterschiedlich sein darf: Leerzeichen, VERSION, Adressen in
/// Variablentabellen und Startwerte in Datenbausteinen.
/// </summary>
public static class Fingerprint
{
    public static string? Of(string plcRoot, ExportedObject o)
    {
        if (o.Error != null) return null;

        var src = ResolvePath(plcRoot, o.SourceFile);
        if (src != null)
        {
            var lines = SclSourceNormalizer.Normalize(File.ReadAllText(src), new SclSourceNormalizer.Options
            {
                CollapseWhitespace = true,
                StripVersion = true,
                StripComments = false,
                StripStartValues = o.Kind == ObjectKind.DataBlock,
            });
            return Hash(string.Join("\n", lines));
        }

        var xml = ResolvePath(plcRoot, o.XmlFile);
        if (xml == null) return null;

        if (o.Kind == ObjectKind.TagTable)
        {
            var text = string.Join("\n", TagTableReader.Read(xml)
                .OrderBy(t => t.Kind, StringComparer.Ordinal).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .Select(t => $"{t.Kind}|{t.Name}|{t.DataType}|{t.Value}|{t.Comment}|" +
                             string.Join(",", t.Flags.Select(f => f.Key + "=" + f.Value))));
            return Hash(text);
        }

        var doc = XDocument.Load(xml);
        if (o.Kind == ObjectKind.DataBlock)
            doc.Descendants().Where(e => e.Name.LocalName is "StartValue").ToList().ForEach(e => e.Remove());
        return Hash(SimaticMlNormalizer.Normalize(doc, ignoreBlockNumbers: true, stripComments: false));
    }

    internal static string? ResolvePath(string root, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return null;
        var normalized = relative!.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.Combine(root, normalized);
        return File.Exists(full) ? full : null;
    }

    private static string Hash(string text)
    {
        using var sha = SHA256.Create();
        var bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
        return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
    }
}
