using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;

namespace TiaSync.Core.Transfer;

/// <summary>
/// Übernimmt die Struktur eines Datenbausteins (SimaticML) vom Master, behält aber die Startwerte der Anlage
/// für alle Variablen, die es in beiden gibt und die denselben Datentyp haben.
/// </summary>
public static class DbStartValueMerger
{
    public sealed class Result
    {
        public XDocument Document { get; set; } = new();
        public int KeptPlantValues { get; set; }
        public List<string> Notes { get; } = new();
    }

    private sealed class PlantMember
    {
        public string Datatype = "";
        public XElement? StartValue;
        public List<XElement> Subelements = new();
    }

    public static Result Merge(XDocument master, XDocument plant)
    {
        var doc = new XDocument(master);
        var result = new Result { Document = doc };

        var plantMembers = new Dictionary<string, PlantMember>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, member) in Members(plant))
        {
            plantMembers[path] = new PlantMember
            {
                Datatype = (string?)member.Attribute("Datatype") ?? "",
                StartValue = Child(member, "StartValue"),
                Subelements = member.Elements().Where(e => e.Name.LocalName == "Subelement").ToList(),
            };
        }

        foreach (var (path, member) in Members(doc).ToList())
        {
            if (!plantMembers.TryGetValue(path, out var p)) continue;
            var datatype = (string?)member.Attribute("Datatype") ?? "";
            if (!string.Equals(datatype, p.Datatype, StringComparison.OrdinalIgnoreCase))
            {
                result.Notes.Add($"'{path}': Datentyp geändert ({p.Datatype} -> {datatype}), Startwert vom Master");
                continue;
            }

            var masterStart = Child(member, "StartValue");
            if (!SameValue(masterStart, p.StartValue))
            {
                masterStart?.Remove();
                if (p.StartValue != null)
                    InsertStartValue(member, new XElement(member.Name.Namespace + "StartValue", p.StartValue.Value));
                result.KeptPlantValues++;
            }

            var masterSubs = member.Elements().Where(e => e.Name.LocalName == "Subelement").ToList();
            if (!SameSubelements(masterSubs, p.Subelements))
            {
                masterSubs.ForEach(s => s.Remove());
                foreach (var s in p.Subelements)
                    member.Add(new XElement(member.Name.Namespace + s.Name.LocalName, s.Attributes(), s.Nodes()));
                result.KeptPlantValues++;
            }
        }

        return result;
    }

    /// <summary>Alle Member im Interface mit Pfad "Section.Name.Name…".</summary>
    private static IEnumerable<(string path, XElement member)> Members(XDocument doc)
    {
        foreach (var section in doc.Descendants().Where(e => e.Name.LocalName == "Section" && e.Parent?.Parent?.Name.LocalName == "Interface"))
        {
            var sectionName = (string?)section.Attribute("Name") ?? "";
            foreach (var item in Walk(section, sectionName))
                yield return item;
        }
    }

    private static IEnumerable<(string, XElement)> Walk(XElement container, string prefix)
    {
        foreach (var member in container.Elements().Where(e => e.Name.LocalName == "Member"))
        {
            var path = prefix + "." + ((string?)member.Attribute("Name") ?? "");
            yield return (path, member);
            // Strukturen: Member direkt im Member oder in Sections/Section
            foreach (var nested in Walk(member, path))
                yield return nested;
            foreach (var sec in member.Elements().Where(e => e.Name.LocalName == "Sections").SelectMany(s => s.Elements()))
                foreach (var nested in Walk(sec, path))
                    yield return nested;
        }
    }

    private static XElement? Child(XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name);

    private static bool SameValue(XElement? a, XElement? b) => (a?.Value ?? null) == (b?.Value ?? null);

    private static bool SameSubelements(List<XElement> a, List<XElement> b) =>
        a.Count == b.Count && a.Zip(b, (x, y) => x.ToString(SaveOptions.DisableFormatting) == y.ToString(SaveOptions.DisableFormatting)).All(t => t);

    /// <summary>StartValue vor Sections/Subelement einfügen, sonst ans Ende.</summary>
    private static void InsertStartValue(XElement member, XElement startValue)
    {
        var before = member.Elements().FirstOrDefault(e => e.Name.LocalName is "Sections" or "Subelement" or "Member");
        if (before != null) before.AddBeforeSelf(startValue);
        else member.Add(startValue);
    }
}
