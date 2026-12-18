using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using TiaSync.Core.Baseline;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;

namespace TiaSync.Core.Transfer;

/// <summary>
/// Erstellt aus einem Vergleichsergebnis den Übernahmeplan: was wird in welcher Reihenfolge wie importiert,
/// was wird übersprungen und worauf muss der Benutzer achten. Braucht kein TIA Portal.
/// </summary>
public static class TransferPlanner
{
    private static readonly Regex QuotedName = new("(?:\"|&quot;)([^\"&<>]+)(?:\"|&quot;)", RegexOptions.Compiled);
    private static readonly Regex InstanceOf = new("<InstanceOfName>([^<]+)</InstanceOfName>", RegexOptions.Compiled);

    public static TransferPlan Create(string masterDir, ExportManifest master, string plantDir, ExportManifest plant,
        ProjectComparison comparison, TransferOptions options)
    {
        var plan = new TransferPlan { MasterProject = master.ProjectName, PlantProject = plant.ProjectName };
        var mPlc = master.Plcs.FirstOrDefault(p => p.Name == comparison.MasterPlc);
        var tPlc = plant.Plcs.FirstOrDefault(p => p.Name == comparison.TargetPlc);
        if (mPlc == null || tPlc == null)
        {
            plan.Warnings.Add("CPU in Master oder Anlage nicht gefunden, kein Plan möglich.");
            return plan;
        }

        var mRoot = Path.Combine(masterDir, mPlc.Folder);
        var tRoot = Path.Combine(plantDir, tPlc.Folder);
        var mObjects = mPlc.Objects.GroupBy(ComparisonEngine.KeyOf).ToDictionary(g => g.Key, g => g.First());
        var tObjects = tPlc.Objects.GroupBy(ComparisonEngine.KeyOf).ToDictionary(g => g.Key, g => g.First());
        var results = comparison.Objects.ToDictionary(o => o.Key);
        var keysByName = comparison.Objects.ToLookup(o => o.Name, o => o.Key, StringComparer.OrdinalIgnoreCase);

        var selected = new List<(string key, string reason)>();
        if (options.All)
        {
            foreach (var o in comparison.Objects)
            {
                var take = o.Status is DiffStatus.Different or DiffStatus.MissingInTarget
                           || (o.Status == DiffStatus.Cosmetic && options.IncludeCosmetic)
                           || (o.Status == DiffStatus.StartValuesOnly && options.IncludeStartValues);
                if (take && !(o.TypeName == "InstanceDB" && o.Status == DiffStatus.Different))
                    selected.Add((o.Key, "alle Unterschiede"));
                else if (o.TypeName == "InstanceDB" && o.Status == DiffStatus.Different)
                    plan.Skipped.Add(new SkippedItem { Name = o.Name, Reason = "Instanz-DB: wird beim Übersetzen aus dem FB aktualisiert" });
                else if (o.Status is DiffStatus.OnlyInTarget or DiffStatus.NotComparable or DiffStatus.StartValuesOnly)
                    plan.Skipped.Add(new SkippedItem { Name = o.Name, Reason = SkipReason(o.Status) });
            }
        }
        foreach (var name in options.Names)
        {
            var keys = keysByName[name].ToList();
            if (keys.Count == 0)
            {
                plan.Skipped.Add(new SkippedItem { Name = name, Reason = "nicht im Vergleich gefunden" });
                continue;
            }
            foreach (var key in keys)
            {
                var o = results[key];
                if (o.Status is DiffStatus.Equal or DiffStatus.OnlyInTarget or DiffStatus.NotComparable or DiffStatus.Excluded)
                    plan.Skipped.Add(new SkippedItem { Name = o.Name, Reason = SkipReason(o.Status) });
                else if (o.Status == DiffStatus.StartValuesOnly && !options.IncludeStartValues)
                    plan.Skipped.Add(new SkippedItem { Name = o.Name, Reason = "nur Startwerte abweichend; mit Option 'Startwerte übernehmen' auswählen" });
                else if (selected.All(s => s.key != key))
                    selected.Add((key, "ausgewählt"));
            }
        }

        // Abhängigkeiten: was das übernommene Objekt anspricht und in der Anlage fehlt.
        var queue = new Queue<(string key, string reason)>(selected);
        var inPlan = new HashSet<string>(StringComparer.Ordinal);
        while (queue.Count > 0)
        {
            var (key, reason) = queue.Dequeue();
            if (!inPlan.Add(key) || !mObjects.TryGetValue(key, out var m)) continue;
            var o = results[key];
            tObjects.TryGetValue(key, out var t);

            var item = new TransferItem
            {
                Key = key,
                Name = m.Name,
                Kind = m.Kind,
                TypeName = m.TypeName,
                TargetGroupPath = t?.GroupPath ?? m.GroupPath,
                ExistsInPlant = t != null,
                Status = o.Status,
                Baseline = o.Baseline,
                Reason = reason,
                MasterXmlPath = Fingerprint.ResolvePath(mRoot, m.XmlFile) ?? "",
                PlantXmlPath = t != null ? Fingerprint.ResolvePath(tRoot, t.XmlFile) : null,
            };
            item.Method = m.Kind switch
            {
                ObjectKind.TagTable when t != null => TransferMethod.ImportTagTableMerged,
                ObjectKind.DataBlock when t != null && !options.IncludeStartValues => TransferMethod.ImportDbKeepStartValues,
                _ => TransferMethod.ImportXml,
            };
            if (item.MasterXmlPath.Length == 0)
            {
                plan.Skipped.Add(new SkippedItem { Name = m.Name, Reason = "SimaticML-Datei des Masters fehlt" });
                continue;
            }
            if (item.Baseline == BaselineState.PlantChanged)
                item.Warnings.Add("Anlage wurde seit der letzten Übernahme lokal angepasst; die Anpassung wird überschrieben.");
            if (item.Baseline == BaselineState.BothChanged)
                item.Warnings.Add("Konflikt: Master und Anlage haben sich seit der letzten Übernahme beide geändert.");
            if (t != null && !string.Equals(t.GroupPath, m.GroupPath, StringComparison.OrdinalIgnoreCase))
                item.Warnings.Add($"Liegt in der Anlage im Ordner '{t.GroupPath}', im Master in '{m.GroupPath}'; bleibt im Ordner der Anlage.");
            plan.Items.Add(item);

            foreach (var dep in Dependencies(mRoot, m))
            {
                var depKey = FindKey(dep, mObjects);
                if (depKey == null || depKey == key || inPlan.Contains(depKey) || !results.TryGetValue(depKey, out var depResult))
                    continue;
                if (depResult.Status == DiffStatus.MissingInTarget)
                {
                    if (options.AddMissingDependencies)
                        queue.Enqueue((depKey, $"Abhängigkeit von {m.Name}"));
                    else
                        item.Warnings.Add($"Benötigt '{dep}', das in der Anlage fehlt.");
                }
                else if (depResult.Status == DiffStatus.Different && selected.All(s => s.key != depKey))
                {
                    item.Warnings.Add($"Benötigt '{dep}', das in der Anlage abweicht und nicht mit übernommen wird.");
                }
            }
        }

        plan.Items = plan.Items.OrderBy(i => Order(i)).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (plan.OverwritesLocalChanges)
            plan.Warnings.Add("Der Plan überschreibt lokale Anpassungen der Anlage (siehe Warnungen je Objekt).");
        foreach (var w in comparison.Warnings) plan.Warnings.Add(w);
        return plan;
    }

    /// <summary>Importreihenfolge: Typen vor Nutzern, FB vor Instanz-DB.</summary>
    public static int Order(TransferItem i) => i.Kind switch
    {
        ObjectKind.TagTable => 0,
        ObjectKind.Udt => 1,
        ObjectKind.DataBlock when i.TypeName == "InstanceDB" => 6,
        ObjectKind.DataBlock => 2,
        _ => i.TypeName switch { "FB" => 3, "FC" => 4, "OB" => 5, _ => 4 },
    };

    private static IEnumerable<string> Dependencies(string root, ExportedObject o)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in new[] { o.SourceFile, o.XmlFile })
        {
            var path = Fingerprint.ResolvePath(root, file);
            if (path == null) continue;
            var text = File.ReadAllText(path);
            foreach (Match match in QuotedName.Matches(text)) names.Add(match.Groups[1].Value);
            foreach (Match match in InstanceOf.Matches(text)) names.Add(match.Groups[1].Value);
        }
        names.Remove(o.Name);
        return names;
    }

    private static string? FindKey(string name, Dictionary<string, ExportedObject> objects)
    {
        foreach (var prefix in new[] { "Block:", "Udt:" })
        {
            var key = prefix + name.ToLowerInvariant();
            if (objects.ContainsKey(key)) return key;
        }
        return null;
    }

    private static string SkipReason(DiffStatus s) => s switch
    {
        DiffStatus.Equal => "bereits gleich",
        DiffStatus.OnlyInTarget => "nur in der Anlage, wird nicht gelöscht",
        DiffStatus.NotComparable => "nicht vergleichbar, bitte in TIA prüfen",
        DiffStatus.Excluded => "durch Regel ausgeschlossen",
        DiffStatus.StartValuesOnly => "nur Startwerte abweichend",
        _ => s.German(),
    };
}
