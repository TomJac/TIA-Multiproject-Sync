using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using DiffPlex.DiffBuilder;
using DiffPlex.DiffBuilder.Model;
using TiaSync.Core.Baseline;
using TiaSync.Core.Model;

namespace TiaSync.Core.Comparison;

/// <summary>
/// Vergleicht exportierte Projekte (Ordner mit manifest.json) mit einem Master-Export.
/// Läuft komplett ohne TIA Portal.
/// </summary>
public sealed class ComparisonEngine
{
    private const int MaxDiffLines = 400;
    private readonly CompareRules _rules;
    private readonly string? _baselineDir;

    /// <param name="baselineDir">Ordner mit den Basislinien der Anlagen; null = ohne Basislinie.</param>
    public ComparisonEngine(CompareRules? rules = null, string? baselineDir = null)
    {
        _rules = rules ?? new CompareRules();
        _baselineDir = baselineDir;
    }

    public MultiComparison CompareAll(string masterDir, IEnumerable<string> targetDirs)
    {
        var master = ManifestStore.Read(masterDir);
        var result = new MultiComparison { MasterName = master.ProjectName, MasterExportDir = masterDir };
        foreach (var dir in targetDirs)
            result.Targets.Add(Compare(masterDir, master, dir, ManifestStore.Read(dir)));
        return result;
    }

    public ProjectComparison Compare(string masterDir, ExportManifest master, string targetDir, ExportManifest target)
    {
        var pc = new ProjectComparison
        {
            MasterName = master.ProjectName,
            TargetName = target.ProjectName,
            TargetExportDir = targetDir,
        };

        var (mPlc, tPlc) = PairPlcs(master, target, pc.Warnings);
        if (mPlc == null || tPlc == null)
            return pc;
        pc.MasterPlc = mPlc.Name;
        pc.TargetPlc = tPlc.Name;

        if (tPlc.Compile is { ErrorCount: > 0 } c)
            pc.Warnings.Add($"Anlage ließ sich beim Export nicht fehlerfrei übersetzen ({c.ErrorCount} Fehler). Ergebnisse können unvollständig sein.");

        var mRoot = Path.Combine(masterDir, mPlc.Folder);
        var tRoot = Path.Combine(targetDir, tPlc.Folder);
        var mObjects = Index(mPlc.Objects, pc.Warnings, "Master");
        var tObjects = Index(tPlc.Objects, pc.Warnings, "Anlage");

        foreach (var (key, m) in mObjects)
        {
            var oc = NewResult(key, m);
            if (_rules.IsExcluded(m.Name, m.GroupPath) || IsExcludedFailsafe(m))
                oc.Status = DiffStatus.Excluded;
            else if (!tObjects.TryGetValue(key, out var t))
                oc.Status = DiffStatus.MissingInTarget;
            else
            {
                if (!string.Equals(m.GroupPath, t.GroupPath, StringComparison.OrdinalIgnoreCase))
                    oc.Details.Add($"Ordner abweichend: Master '{m.GroupPath}', Anlage '{t.GroupPath}'");
                CompareObject(oc, mRoot, m, tRoot, t);
            }
            pc.Objects.Add(oc);
        }

        foreach (var (key, t) in tObjects.Where(kv => !mObjects.ContainsKey(kv.Key)))
        {
            var oc = NewResult(key, t);
            oc.Status = _rules.IsExcluded(t.Name, t.GroupPath) || IsExcludedFailsafe(t) ? DiffStatus.Excluded : DiffStatus.OnlyInTarget;
            pc.Objects.Add(oc);
        }

        if (_baselineDir != null)
            ApplyBaseline(pc, BaselineStore.KeyFor(target), mRoot, mObjects, tRoot, tObjects);

        return pc;
    }

    private void ApplyBaseline(ProjectComparison pc, string plantKey,
        string mRoot, Dictionary<string, ExportedObject> mObjects, string tRoot, Dictionary<string, ExportedObject> tObjects)
    {
        var baseline = BaselineStore.Load(_baselineDir!, plantKey);
        if (baseline.Entries.Count == 0)
        {
            pc.Warnings.Add("Noch keine Basislinie für diese Anlage (erste Übernahme steht aus).");
            return;
        }

        foreach (var oc in pc.Objects)
        {
            if (oc.Status is DiffStatus.Excluded or DiffStatus.NotComparable || !baseline.Entries.TryGetValue(oc.Key, out var entry))
                continue;
            mObjects.TryGetValue(oc.Key, out var m);
            tObjects.TryGetValue(oc.Key, out var t);
            var mFp = m != null ? Fingerprint.Of(mRoot, m) : null;
            var tFp = t != null ? Fingerprint.Of(tRoot, t) : null;
            oc.Baseline = BaselineStore.Evaluate(entry.MasterFingerprint, mFp, tFp);
            if (oc.Baseline is BaselineState.PlantChanged or BaselineState.BothChanged)
                oc.Details.Add(oc.Baseline.German() + $" (letzte Übernahme {entry.AppliedAtUtc.ToLocalTime():dd.MM.yyyy HH:mm})");
        }
    }

    private bool IsExcludedFailsafe(ExportedObject o) => _rules.ExcludeFailsafe && IsFailsafe(o);

    /// <summary>
    /// Fehlersichere Objekte: Sprache F_FBD, F_LAD, F_DB usw., sowie die von TIA erzeugten F-Ablaufgruppen-OBs (FOB_RTG…),
    /// die sich nicht exportieren lassen.
    /// </summary>
    public static bool IsFailsafe(ExportedObject o) =>
        (o.Language ?? "").StartsWith("F_", StringComparison.OrdinalIgnoreCase) ||
        (o.TypeName == "OB" && o.Name.StartsWith("FOB_RTG", StringComparison.OrdinalIgnoreCase));

    public static string KeyOf(ExportedObject o)
    {
        // Bausteine und DBs teilen sich in TIA einen Namensraum.
        var category = o.Kind is ObjectKind.Block or ObjectKind.DataBlock ? "Block" : o.Kind.ToString();
        return category + ":" + o.Name.ToLowerInvariant();
    }

    private static ObjectComparison NewResult(string key, ExportedObject o) => new()
    {
        Key = key,
        Kind = o.Kind,
        TypeName = o.TypeName,
        Name = o.Name,
        GroupPath = o.GroupPath,
    };

    private static (PlcExport?, PlcExport?) PairPlcs(ExportManifest master, ExportManifest target, List<string> warnings)
    {
        if (master.Plcs.Count == 0) { warnings.Add("Master enthält keine CPU."); return (null, null); }
        if (target.Plcs.Count == 0) { warnings.Add("Anlage enthält keine CPU."); return (null, null); }
        if (master.Plcs.Count == 1 && target.Plcs.Count == 1)
            return (master.Plcs[0], target.Plcs[0]);

        var m = master.Plcs[0];
        var t = target.Plcs.FirstOrDefault(p => string.Equals(p.Name, m.Name, StringComparison.OrdinalIgnoreCase));
        if (t == null)
            warnings.Add($"Mehrere CPUs und keine Anlage-CPU mit Namen '{m.Name}' gefunden.");
        else
            warnings.Add($"Mehrere CPUs vorhanden, verglichen wird nur '{m.Name}'.");
        return (m, t);
    }

    private static Dictionary<string, ExportedObject> Index(IEnumerable<ExportedObject> objects, List<string> warnings, string side)
    {
        var dict = new Dictionary<string, ExportedObject>(StringComparer.Ordinal);
        foreach (var o in objects)
        {
            var key = KeyOf(o);
            if (dict.ContainsKey(key))
                warnings.Add($"{side}: Name '{o.Name}' kommt mehrfach vor, nur der erste wird verglichen.");
            else
                dict[key] = o;
        }
        return dict;
    }

    private void CompareObject(ObjectComparison oc, string mRoot, ExportedObject m, string tRoot, ExportedObject t)
    {
        if (m.Error != null || t.Error != null)
        {
            oc.Status = DiffStatus.NotComparable;
            if (m.Error != null) oc.Details.Add("Export Master: " + ExplainExportError(m.Error));
            if (t.Error != null) oc.Details.Add("Export Anlage: " + ExplainExportError(t.Error));
            return;
        }
        if (m.IsKnowHowProtected == true || t.IsKnowHowProtected == true)
        {
            oc.Status = DiffStatus.NotComparable;
            oc.Details.Add("Know-how-geschützt");
            return;
        }
        if (!string.Equals(m.TypeName, t.TypeName, StringComparison.OrdinalIgnoreCase))
        {
            oc.Status = DiffStatus.Different;
            oc.Details.Add($"Typ abweichend: Master {m.TypeName}, Anlage {t.TypeName}");
            return;
        }
        if (!_rules.IgnoreBlockNumbers && m.Number != t.Number)
            oc.Details.Add($"Nummer abweichend: Master {m.Number}, Anlage {t.Number}");

        if (m.Kind == ObjectKind.TagTable)
        {
            CompareTagTables(oc, Resolve(mRoot, m.XmlFile), Resolve(tRoot, t.XmlFile));
            return;
        }

        var mSrc = Resolve(mRoot, m.SourceFile);
        var tSrc = Resolve(tRoot, t.SourceFile);
        if (mSrc != null && tSrc != null)
        {
            CompareSources(oc, File.ReadAllText(mSrc), File.ReadAllText(tSrc), m.Kind == ObjectKind.DataBlock);
            return;
        }

        var mXml = Resolve(mRoot, m.XmlFile);
        var tXml = Resolve(tRoot, t.XmlFile);
        if (mXml != null && tXml != null)
        {
            oc.Details.Add("Vergleich über SimaticML (keine generierte Quelle vorhanden)");
            CompareXml(oc, mXml, tXml);
            return;
        }

        oc.Status = DiffStatus.NotComparable;
        oc.Details.Add("Exportdatei fehlt");
    }

    /// <summary>Bekannte Openness-Fehlermeldungen in verständliche Hinweise übersetzen.</summary>
    public static string ExplainExportError(string error)
    {
        if (error.IndexOf("Inconsistent blocks", StringComparison.OrdinalIgnoreCase) >= 0 ||
            error.IndexOf("inkonsistent", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Baustein ist inkonsistent (Übersetzungsfehler im Projekt) und lässt sich nicht exportieren. Fehler in TIA beheben und neu exportieren.";
        if (error.IndexOf("not permitted", StringComparison.OrdinalIgnoreCase) >= 0)
            return "Export von TIA nicht erlaubt (z. B. Know-how-Schutz oder Systembaustein).";
        return error.Trim();
    }

    private static string? Resolve(string root, string? relative)
    {
        if (string.IsNullOrEmpty(relative)) return null;
        // Der Exporter läuft unter Windows: Pfade im Manifest können "\\" oder "/" enthalten.
        var normalized = relative!.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
        var full = Path.Combine(root, normalized);
        return File.Exists(full) ? full : null;
    }

    // ---------- Quellen (SCL, DB, UDT) ----------

    public void CompareSources(ObjectComparison oc, string masterText, string targetText, bool isDataBlock)
    {
        List<string> Norm(string s, bool comments, bool startValues) => SclSourceNormalizer.Normalize(s, new SclSourceNormalizer.Options
        {
            CollapseWhitespace = _rules.IgnoreWhitespace,
            StripVersion = _rules.IgnoreBlockVersion,
            StripComments = comments,
            StripStartValues = startValues,
        });

        var mFull = Norm(masterText, false, false);
        var tFull = Norm(targetText, false, false);
        oc.DiffLines = BuildDiff(mFull, tFull);

        if (mFull.SequenceEqual(tFull)) { oc.Status = DiffStatus.Equal; return; }

        var stripComments = _rules.CommentsAreCosmetic;
        if (stripComments && Norm(masterText, true, false).SequenceEqual(Norm(targetText, true, false)))
        {
            oc.Status = DiffStatus.Cosmetic;
            oc.Details.Add("Nur Kommentare oder Titel abweichend");
            return;
        }

        if (isDataBlock && _rules.SeparateStartValues &&
            Norm(masterText, stripComments, true).SequenceEqual(Norm(targetText, stripComments, true)))
        {
            oc.Status = DiffStatus.StartValuesOnly;
            oc.Details.Add("Struktur gleich, nur Start- bzw. Aktualwerte abweichend");
            return;
        }

        oc.Status = DiffStatus.Different;
        var changed = oc.DiffLines.Count(l => l.StartsWith("- ", StringComparison.Ordinal) || l.StartsWith("+ ", StringComparison.Ordinal));
        oc.Details.Add($"{changed} geänderte Zeilen");
    }

    private static List<string> BuildDiff(List<string> master, List<string> target)
    {
        var model = InlineDiffBuilder.Diff(string.Join("\n", master), string.Join("\n", target), ignoreWhiteSpace: false);
        var lines = new List<string>();
        var all = model.Lines;
        for (var i = 0; i < all.Count && lines.Count < MaxDiffLines; i++)
        {
            var l = all[i];
            switch (l.Type)
            {
                case ChangeType.Deleted: lines.Add("- " + l.Text); break;
                case ChangeType.Inserted: lines.Add("+ " + l.Text); break;
                case ChangeType.Modified: lines.Add("~ " + l.Text); break;
                default:
                    // eine Zeile Kontext vor und nach jeder Änderung
                    var prevChanged = i > 0 && all[i - 1].Type != ChangeType.Unchanged;
                    var nextChanged = i + 1 < all.Count && all[i + 1].Type != ChangeType.Unchanged;
                    if (prevChanged || nextChanged) lines.Add("  " + l.Text);
                    break;
            }
        }
        if (lines.Count >= MaxDiffLines) lines.Add("… (gekürzt)");
        return lines;
    }

    // ---------- SimaticML (Rückfallebene) ----------

    private void CompareXml(ObjectComparison oc, string masterPath, string targetPath)
    {
        var m = XDocument.Load(masterPath);
        var t = XDocument.Load(targetPath);
        var mFull = SimaticMlNormalizer.Normalize(m, _rules.IgnoreBlockNumbers, false);
        var tFull = SimaticMlNormalizer.Normalize(t, _rules.IgnoreBlockNumbers, false);
        if (mFull == tFull) { oc.Status = DiffStatus.Equal; return; }

        oc.DiffLines = BuildDiff(mFull.Split('\n').Select(s => s.Trim()).ToList(), tFull.Split('\n').Select(s => s.Trim()).ToList());
        if (_rules.CommentsAreCosmetic &&
            SimaticMlNormalizer.Normalize(m, _rules.IgnoreBlockNumbers, true) == SimaticMlNormalizer.Normalize(t, _rules.IgnoreBlockNumbers, true))
        {
            oc.Status = DiffStatus.Cosmetic;
            oc.Details.Add("Nur Kommentare oder Titel abweichend");
            return;
        }
        oc.Status = DiffStatus.Different;
    }

    // ---------- Variablentabellen ----------

    private void CompareTagTables(ObjectComparison oc, string? masterPath, string? targetPath)
    {
        if (masterPath == null || targetPath == null)
        {
            oc.Status = DiffStatus.NotComparable;
            oc.Details.Add("Exportdatei der Variablentabelle fehlt");
            return;
        }
        CompareTagLists(oc, TagTableReader.Read(masterPath), TagTableReader.Read(targetPath));
    }

    public void CompareTagLists(ObjectComparison oc, List<TagRecord> master, List<TagRecord> target)
    {
        var tByName = target
            .GroupBy(t => t.Kind + ":" + t.Name.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => g.First());
        var mKeys = new HashSet<string>(master.Select(m => m.Kind + ":" + m.Name.ToLowerInvariant()));

        var hard = 0;
        var cosmetic = 0;
        var ignoredAddresses = 0;

        foreach (var m in master)
        {
            var label = m.Kind == "Constant" ? "Konstante" : "Variable";
            if (!tByName.TryGetValue(m.Kind + ":" + m.Name.ToLowerInvariant(), out var t))
            {
                hard++;
                oc.Details.Add($"{label} '{m.Name}' fehlt in Anlage");
                oc.DiffLines.Add($"- {m.Name} : {m.DataType} {m.Address}".TrimEnd());
                continue;
            }

            if (!string.Equals(m.DataType, t.DataType, StringComparison.OrdinalIgnoreCase))
            {
                hard++;
                oc.Details.Add($"{label} '{m.Name}': Datentyp {m.DataType} -> {t.DataType}");
            }
            if (m.Kind == "Constant" && m.Value != t.Value)
            {
                hard++;
                oc.Details.Add($"Konstante '{m.Name}': Wert {m.Value} -> {t.Value}");
            }
            if (!string.Equals(m.Address, t.Address, StringComparison.OrdinalIgnoreCase))
            {
                if (_rules.IgnoreTagAddresses) ignoredAddresses++;
                else
                {
                    hard++;
                    oc.Details.Add($"Variable '{m.Name}': Adresse {m.Address} -> {t.Address}");
                }
            }
            foreach (var flag in m.Flags.Keys.Union(t.Flags.Keys))
            {
                m.Flags.TryGetValue(flag, out var mv);
                t.Flags.TryGetValue(flag, out var tv);
                if (!string.Equals(mv, tv, StringComparison.OrdinalIgnoreCase))
                {
                    hard++;
                    oc.Details.Add($"{label} '{m.Name}': {flag} {mv ?? "-"} -> {tv ?? "-"}");
                }
            }
            if (m.Comment != t.Comment)
            {
                if (_rules.CommentsAreCosmetic) cosmetic++;
                else hard++;
                oc.Details.Add($"{label} '{m.Name}': Kommentar abweichend");
            }
        }

        foreach (var t in target.Where(t => !mKeys.Contains(t.Kind + ":" + t.Name.ToLowerInvariant())))
        {
            hard++;
            oc.Details.Add($"{(t.Kind == "Constant" ? "Konstante" : "Variable")} '{t.Name}' nur in Anlage");
            oc.DiffLines.Add($"+ {t.Name} : {t.DataType} {t.Address}".TrimEnd());
        }

        if (ignoredAddresses > 0)
            oc.Details.Add($"{ignoredAddresses} abweichende Adressen ignoriert (Regel)");

        oc.Status = hard > 0 ? DiffStatus.Different : cosmetic > 0 ? DiffStatus.Cosmetic : DiffStatus.Equal;
    }
}
