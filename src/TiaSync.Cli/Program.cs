using TiaSync.Cli;
using TiaSync.Reporting;
using TiaSync.Core.Comparison;
using TiaSync.Core.Baseline;
using TiaSync.Core.Model;
using TiaSync.Core.Transfer;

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
        "plan" => Plan(args.Skip(1).ToArray()),
        "batch" => BatchCommands.Run(args.Skip(1).ToArray()),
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
    string? master = null, rulesPath = null, outPath = null, baselineDir = null;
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
            case "--baseline-dir": baselineDir = a[++i]; break;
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

    var result = new ComparisonEngine(rules, baselineDir).CompareAll(masterFull, targets);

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

static int Plan(string[] a)
{
    string? master = null, target = null, baselineDir = null;
    var options = new TransferOptions();
    for (var i = 0; i < a.Length; i++)
    {
        switch (a[i])
        {
            case "--master": master = a[++i]; break;
            case "--target": target = a[++i]; break;
            case "--all": options.All = true; break;
            case "--objects": options.Names.AddRange(a[++i].Split(',', ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
            case "--with-start-values": options.IncludeStartValues = true; break;
            case "--no-cosmetic": options.IncludeCosmetic = false; break;
            case "--baseline-dir": baselineDir = a[++i]; break;
            default: return Fail($"Unbekannte Option '{a[i]}'.");
        }
    }
    if (master == null || target == null) return Fail("--master und --target angeben.");
    if (!options.All && options.Names.Count == 0) return Fail("--all oder --objects angeben.");

    var m = ManifestStore.Read(master);
    var t = ManifestStore.Read(target);
    var cmp = new ComparisonEngine(null, baselineDir).Compare(master, m, target, t);
    var plan = TransferPlanner.Create(master, m, target, t, cmp, options);

    Console.WriteLine($"Übernahmeplan {plan.MasterProject} -> {plan.PlantProject} (Probe auf Basis der Exporte):");
    var n = 1;
    foreach (var i in plan.Items)
    {
        var b = i.Baseline is BaselineState.Unknown or BaselineState.InSync ? "" : $", {i.Baseline.German()}";
        Console.WriteLine($"  {n++,2}. {i.TypeName,-10} {i.Name,-30} {i.Status.German()}{b} – {i.Method} [{i.Reason}]");
        foreach (var w in i.Warnings) Console.WriteLine($"      ! {w}");
    }
    if (plan.Items.Count == 0) Console.WriteLine("  (nichts zu übernehmen)");
    foreach (var s in plan.Skipped) Console.WriteLine($"  nicht übernommen: {s.Name}: {s.Reason}");
    foreach (var w in plan.Warnings) Console.WriteLine($"  Hinweis: {w}");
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
                        [--rules <regeln.json>] [--out <bericht.xlsx>] [--baseline-dir <Ordner>]
            Vergleicht Anlagen-Exporte mit dem Master-Export und schreibt optional einen Excel-Bericht.

        tiasync plan --master <Exportordner> --target <Exportordner> (--all | --objects A,B)
                     [--with-start-values] [--no-cosmetic] [--baseline-dir <Ordner>]
            Zeigt, was eine Übernahme tun würde (ohne TIA, auf Basis der Exporte).

        tiasync rules [--out <regeln.json>]
            Schreibt das Standard-Regelwerk als Vorlage.

        Mehrere Anlagen in einem Durchgang (exportiert selbst über TIA Portal):
        """);
    Console.WriteLine(BatchCommands.Help);
}
