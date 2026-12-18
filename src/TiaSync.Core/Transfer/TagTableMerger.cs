using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace TiaSync.Core.Transfer;

/// <summary>
/// Erzeugt aus der Master-Variablentabelle eine Import-Datei für die Anlage:
/// Struktur, Datentypen und Kommentare vom Master, Adressen der Anlage bleiben erhalten,
/// Variablen, die es nur in der Anlage gibt, bleiben ebenfalls erhalten.
/// </summary>
public static class TagTableMerger
{
    public sealed class Result
    {
        public XDocument Document { get; set; } = new();
        public List<string> Notes { get; } = new();
    }

    public static Result Merge(XDocument master, XDocument? plant)
    {
        var doc = new XDocument(master);
        var result = new Result { Document = doc };
        var table = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "SW.Tags.PlcTagTable")
                    ?? throw new InvalidOperationException("Keine Variablentabelle in der Master-Datei.");

        var plantTags = plant == null
            ? new Dictionary<string, XElement>()
            : plant.Descendants().Where(IsTagOrConstant)
                .GroupBy(e => KeyOf(e), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        var masterKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var tag in doc.Descendants().Where(IsTagOrConstant).ToList())
        {
            var key = KeyOf(tag);
            masterKeys.Add(key);
            if (tag.Name.LocalName != "SW.Tags.PlcTag") continue;

            if (plantTags.TryGetValue(key, out var plantTag))
            {
                var plantAddress = Attr(plantTag, "LogicalAddress");
                var masterAddress = Attr(tag, "LogicalAddress");
                var sameType = string.Equals(Attr(plantTag, "DataTypeName"), Attr(tag, "DataTypeName"), StringComparison.OrdinalIgnoreCase);
                if (!sameType && plantAddress != masterAddress)
                    result.Notes.Add($"'{Attr(tag, "Name")}': Datentyp geändert, Adresse vom Master {masterAddress} übernommen (Anlage {plantAddress}) – bitte prüfen");
                else if (plantAddress != null && plantAddress != masterAddress)
                {
                    SetAttr(tag, "LogicalAddress", plantAddress);
                    result.Notes.Add($"'{Attr(tag, "Name")}': Adresse der Anlage {plantAddress} behalten (Master {masterAddress})");
                }
            }
            else
            {
                result.Notes.Add($"'{Attr(tag, "Name")}': neu, Adresse vom Master {Attr(tag, "LogicalAddress")} – bitte prüfen");
            }
        }

        // Variablen, die es nur in der Anlage gibt, nicht verlieren (Import mit Überschreiben ersetzt die ganze Tabelle).
        var objectList = table.Elements().FirstOrDefault(e => e.Name.LocalName == "ObjectList");
        foreach (var (key, plantTag) in plantTags.Select(kv => (kv.Key, kv.Value)))
        {
            if (masterKeys.Contains(key)) continue;
            if (objectList == null)
            {
                objectList = new XElement(table.Name.Namespace + "ObjectList");
                table.Add(objectList);
            }
            objectList.Add(new XElement(plantTag));
            result.Notes.Add($"'{Attr(plantTag, "Name")}': nur in Anlage, bleibt erhalten");
        }

        RenumberIds(doc);
        return result;
    }

    /// <summary>IDs nach dem Zusammenführen eindeutig neu vergeben (hexadezimal, wie in SimaticML üblich).</summary>
    public static void RenumberIds(XDocument doc)
    {
        var next = 0;
        foreach (var el in doc.Descendants())
        {
            var id = el.Attribute("ID");
            if (id != null) id.Value = (next++).ToString("X", CultureInfo.InvariantCulture);
        }
    }

    private static bool IsTagOrConstant(XElement e) => e.Name.LocalName is "SW.Tags.PlcTag" or "SW.Tags.PlcUserConstant";

    private static string KeyOf(XElement e) => e.Name.LocalName + ":" + (Attr(e, "Name") ?? "");

    private static XElement? AttributeList(XElement e) => e.Elements().FirstOrDefault(x => x.Name.LocalName == "AttributeList");

    private static string? Attr(XElement e, string name) =>
        AttributeList(e)?.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value;

    private static void SetAttr(XElement e, string name, string value)
    {
        var list = AttributeList(e);
        var el = list?.Elements().FirstOrDefault(x => x.Name.LocalName == name);
        if (el != null) el.Value = value;
        else list?.Add(new XElement(list.Name.Namespace + name, value));
    }
}
