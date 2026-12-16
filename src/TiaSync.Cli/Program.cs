using TiaSync.Cli;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;

// tiasync – Vergleich exportierter TIA-Projekte mit einem Master-Export (läuft ohne TIA Portal).

if (args.Length == 0 || args[0] is "-h" or "--help" or "help")
{
    PrintHelp();
    return 0;
}

try
{
    return args[0] switch
    {
        "compare" => Compare(args.Skip(1).ToArray()),
        "rules" => WriteRules(args.Skip(1).ToArray()),
        _ => Fail($"Unbekannter Befehl '{args[0]}'."),
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine("Fehler: " + ex.Message);
    return 1;
}

static int Compare(string[] a)
{
    string? master = null, rulesPath = null, outPath = null;
    var targets = new List<string>();
    for (var i = 0; i < a.Length; i++)
    {
        switch (a[i])
        {
            case "--master": master = a[++i]; break;
            case "--target": targets.Add(a[++i]); break;
            case "--targets-dir":
                var dir = a[++i];
                targets.AddRange(Directory.GetDirectories(dir)
                    .Where(d => File.Exists(Path.Combine(d, ExportManifest.FileName)))
                    .OrderBy(d => d, StringComparer.OrdinalIgnoreCase));
                break;
            case "--rules": rulesPath = a[++i]; break;
            case "--out": outPath = a[++i]; break;
            default: return Fail($"Unbekannte Option '{a[i]}'.");
        }
    }
    if (master == null) return Fail("--master fehlt.");
    var masterFull = Path.GetFullPath(master);
    targets = targets.Select(Path.GetFullPath).Where(t => !t.Equals(masterFull, StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
    if (targets.Count == 0) return Fail("Keine Anlage angegeben (--target oder --targets-dir).");

    var rules = rulesPath != null
        ? ManifestStore.Deserialize<CompareRules>(File.ReadAllText(rulesPath)) ?? new CompareRules()
        : new CompareRules();

    var result = new ComparisonEngine(rules).CompareAll(masterFull, targets);

    Console.WriteLine($"Master: {result.MasterName}");
    foreach (var t in result.Targets)
    {
        var counts = t.Objects.GroupBy(o => o.Status).ToDictionary(g => g.Key, g => g.Count());
        var summary = string.Join(", ", Enum.GetValues<DiffStatus>()
            .Where(counts.ContainsKey).Select(s => $"{counts[s]} {s.German()}"));
        var attention = t.Objects.Count(o => o.Status.NeedsAttention());
        Console.WriteLine($"  {t.TargetName,-30} {attention,3} mit Handlungsbedarf  ({summary})");
        foreach (var w in t.Warnings) Console.WriteLine($"    Hinweis: {w}");
    }

    if (outPath != null)
    {
        ExcelReport.Write(result, rules, outPath);
        Console.WriteLine($"Bericht: {Path.GetFullPath(outPath)}");
    }
    return 0;
}

static int WriteRules(string[] a)
{
    var outPath = a.Length >= 2 && a[0] == "--out" ? a[1] : "regeln.json";
    File.WriteAllText(outPath, ManifestStore.Serialize(new CompareRules()));
    Console.WriteLine($"Standard-Regelwerk geschrieben: {Path.GetFullPath(outPath)}");
    return 0;
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    PrintHelp();
    return 2;
}

static void PrintHelp()
{
    Console.WriteLine("""
        tiasync compare --master <Exportordner> (--target <Exportordner> ... | --targets-dir <Ordner>)
                        [--rules <regeln.json>] [--out <bericht.xlsx>]
            Vergleicht Anlagen-Exporte mit dem Master-Export und schreibt optional einen Excel-Bericht.

        tiasync rules [--out <regeln.json>]
            Schreibt das Standard-Regelwerk als Vorlage.
        """);
}
