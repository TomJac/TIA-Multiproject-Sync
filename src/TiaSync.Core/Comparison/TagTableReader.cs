using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TiaSync.Core.Comparison;

public sealed class TagRecord
{
    public string Name { get; set; } = "";
    /// <summary>"Tag" oder "Constant".</summary>
    public string Kind { get; set; } = "Tag";
    public string DataType { get; set; } = "";
    public string Address { get; set; } = "";
    public string Value { get; set; } = "";
    public string Comment { get; set; } = "";
    /// <summary>Weitere Attribute wie ExternalAccessible, ExternalVisible, ExternalWritable.</summary>
    public SortedDictionary<string, string> Flags { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Liest eine als SimaticML exportierte Variablentabelle. Es wird nur über lokale Elementnamen gesucht,
/// damit unterschiedliche Namespace-Versionen (V19/V20/V21) keine Rolle spielen.
/// </summary>
public static class TagTableReader
{
    private static readonly HashSet<string> FlagNames = new(StringComparer.Ordinal)
    {
        "ExternalAccessible", "ExternalVisible", "ExternalWritable",
    };

    public static List<TagRecord> Read(string xmlPath) => Parse(XDocument.Load(xmlPath));

    public static List<TagRecord> Parse(XDocument doc)
    {
        var result = new List<TagRecord>();
        foreach (var el in doc.Descendants())
        {
            var local = el.Name.LocalName;
            var kind = local switch
            {
                "SW.Tags.PlcTag" => "Tag",
                "SW.Tags.PlcUserConstant" => "Constant",
                _ => null,
            };
            if (kind is null) continue;

            var attrs = el.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
            var rec = new TagRecord { Kind = kind };
            if (attrs != null)
            {
                foreach (var a in attrs.Elements())
                {
                    var n = a.Name.LocalName;
                    var v = a.Value.Trim();
                    switch (n)
                    {
                        case "Name": rec.Name = v; break;
                        case "DataTypeName": rec.DataType = v; break;
                        case "LogicalAddress": rec.Address = v; break;
                        case "Value": rec.Value = v; break;
                        default:
                            if (FlagNames.Contains(n)) rec.Flags[n] = v;
                            break;
                    }
                }
            }
            rec.Comment = ReadComment(el);
            if (rec.Name.Length > 0)
                result.Add(rec);
        }
        return result;
    }

    private static string ReadComment(XElement tag)
    {
        var objectList = tag.Elements().FirstOrDefault(e => e.Name.LocalName == "ObjectList");
        var comment = objectList?.Elements().FirstOrDefault(e =>
            e.Name.LocalName == "MultilingualText" && (string?)e.Attribute("CompositionName") == "Comment");
        if (comment == null) return "";

        var parts = comment.Descendants()
            .Where(e => e.Name.LocalName == "MultilingualTextItem")
            .Select(item =>
            {
                var itemAttrs = item.Elements().FirstOrDefault(e => e.Name.LocalName == "AttributeList");
                var culture = itemAttrs?.Elements().FirstOrDefault(e => e.Name.LocalName == "Culture")?.Value ?? "";
                var text = itemAttrs?.Elements().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value ?? "";
                return (culture, text: text.Trim());
            })
            .Where(p => p.text.Length > 0)
            .OrderBy(p => p.culture, StringComparer.Ordinal)
            .Select(p => $"{p.culture}: {p.text}");
        return string.Join(" | ", parts);
    }
}
