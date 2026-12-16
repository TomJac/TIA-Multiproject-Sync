using System.Linq;
using System.Xml.Linq;

namespace TiaSync.Core.Comparison;

/// <summary>
/// Rückfallebene für Objekte ohne generierte Quelle: vergleicht die SimaticML-Datei nach Entfernen von
/// IDs, Dokumentinfo und optional Bausteinnummern und Kommentaren.
/// </summary>
public static class SimaticMlNormalizer
{
    public static string Normalize(XDocument source, bool ignoreBlockNumbers, bool stripComments)
    {
        var doc = new XDocument(source);
        foreach (var el in doc.Descendants().ToList())
        {
            el.Attributes().Where(a => a.Name.LocalName is "ID" or "UId").Remove();
        }

        doc.Descendants().Where(e => e.Name.LocalName is "DocumentInfo" or "Engineering").ToList().ForEach(e => e.Remove());

        if (ignoreBlockNumbers)
        {
            doc.Descendants()
                .Where(e => e.Name.LocalName is "Number" or "AutoNumber" && e.Parent?.Name.LocalName == "AttributeList")
                .ToList().ForEach(e => e.Remove());
        }

        if (stripComments)
        {
            doc.Descendants()
                .Where(e => e.Name.LocalName == "MultilingualText" &&
                            (string?)e.Attribute("CompositionName") is "Comment" or "Title")
                .ToList().ForEach(e => e.Remove());
            doc.Descendants()
                .Where(e => e.Name.LocalName is "Comment" or "LineComment")
                .ToList().ForEach(e => e.Remove());
        }

        return doc.ToString(SaveOptions.None);
    }
}
