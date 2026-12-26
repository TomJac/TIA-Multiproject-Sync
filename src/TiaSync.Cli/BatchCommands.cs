using TiaSync.Core.Batch;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;
using TiaSync.Core.Transfer;

namespace TiaSync.Cli;

/// <summary>tiasync batch …: mehrere Anlagen in einem Durchgang (Anlagenliste anlagen.json).</summary>
public static class BatchCommands
{
    public const string Help = """
        tiasync batch init [--out anlagen.json] [--master <Master.ap20>] [--scan <Ordner>]
            Legt eine Anlagenliste an. --scan trägt alle *.ap20 unter dem Ordner als Anlagen ein.

        tiasync batch check [--config anlagen.json]
            Prüft die Liste und zeigt, welche Exporte noch aktuell sind (ohne TIA).

        tiasync batch compare [--config anlagen.json] [--only A,B] [--refresh] [--no-compile]
                              [--parallel N] [--out <bericht.xlsx>]
            Exportiert Master und Anlagen (mehrere TIA-Instanzen parallel, unveränderte Projekte
            aus dem Cache) und schreibt einen Excel-Bericht über alle Anlagen.

        tiasync batch apply [--config anlagen.json] (--all | --objects A,B) [--only A,B]
                            [--with-start-values] [--no-cosmetic] [--include-local-changes]
                            [--dry-run] [--yes] [--parallel N] [--refresh]
            Übernimmt aus dem Master in alle (oder die gewählten) Anlagen. Vorher wird für jede Anlage
            ein Plan gezeigt und einmal nachgefragt. Anlagen mit lokalen Anpassungen seit der letzten
            Übernahme werden zurückgestellt, außer mit --include-local-changes.
        """;

    public static int Run(string[] a)
    {
        if (a.Length == 0 || a[0] is "-h" or "--help") { Console.WriteLine(Help); return 0; }
        var rest = a.Skip(1).ToArray();
        return a[0] switch
        {
            "init" => Init(rest),
            "check" => Check(rest),
            "compare" => Compare(rest),
            "apply" => Apply(rest),
            _ => Fail($"Unbekannter batch-Befehl '{a[0]}'."),
        };
    }

    // ---------- init ----------

    private static int Init(string[] a)
    {
        string outPath = "anlagen.json";
        string? master = null, scan = null;
        for (var i = 0; i < a.Length; i++)
        {
            switch (a[i])
            {
                case "--out": outPath = a[++i]; break;
                case "--master": master = a[++i]; break;
                case "--scan": scan = a[++i]; break;
                default: return Fail($"Unbekannte Option '{a[i]}'.");
            }
        }
        if (File.Exists(outPath)) return Fail($"{Path.GetFullPath(outPath)} gibt es schon. Bitte von Hand ergänzen oder anderen Namen wählen.");

        var cfg = new BatchConfig { Master = master != null ? Path.GetFullPath(master) : @"C:\TIA_Projects\Master\Master.ap20" };
        if (scan != null)
        {
            var masterFull = master != null ? Path.GetFullPath(master) : null;
            foreach (var f in BatchConfig.FindProjects(scan))
            {
                if (masterFull != null && f.Equals(masterFull, StringComparison.OrdinalIgnoreCase)) continue;
                cfg.Plants.Add(new PlantEntry { Name = UniqueName(cfg, Path.GetFileName(Path.GetDirectoryName(f)) ?? Path.GetFileNameWithoutExtension(f)), Project = f });
            }
            Console.WriteLine($"{cfg.Plants.Count} Projekt(e) unter {Path.GetFullPath(scan)} gefunden.");
        }
        if (cfg.Plants.Count == 0)
            cfg.Plants.Add(new PlantEntry { Name = "L1", Project = @"C:\TIA_Projects\L1\L1.ap20" });

        cfg.Save(outPath);
        Console.WriteLine($"Anlagenliste geschrieben: {Path.GetFullPath(outPath)}");
        Console.WriteLine("Bitte Master und Anlagen prüfen. Nicht benötigte Anlagen mit \"Enabled\": false abschalten.");
        return 0;
    }

    private static string UniqueName(BatchConfig cfg, string name)
    {
        var n = name; var k = 2;
        while (cfg.Plants.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) n = $"{name}_{k++}";
        return n;
    }

    // ---------- check ----------

    private static int Check(string[] a)
    {
        var o = Parse(a, allowApply: false);
        if (o.Error != null) return Fail(o.Error);
        var cfg = LoadValid(o.Config, out var code);
        if (cfg == null) return code;

        var exe = FindExporter(cfg, install: false);
        Console.WriteLine($"Exporter: {exe ?? "NICHT GEFUNDEN"}");
        var id = exe != null ? BatchRunner.IdOf(exe) : "";
        void Show(string name, string project, string dir)
        {
            var full = cfg.Full(project);
            if (!File.Exists(full)) { Console.WriteLine($"  {name,-20} Projekt fehlt: {full}"); return; }
            var ok = ExportCache.IsUpToDate(dir, ExportCache.Compute(full, id), out var why);
            Console.WriteLine($"  {name,-20} {(ok ? "aktuell" : "neu exportieren")}: {why}");
        }
        Show("Master", cfg.Master, cfg.MasterExportDir);
        foreach (var p in cfg.ActivePlants(o.Only)) Show(p.Name, p.Project, cfg.ExportDirFor(p));
        foreach (var p in cfg.Plants.Where(p => !p.Enabled)) Console.WriteLine($"  {p.Name,-20} abgeschaltet");
        return exe == null ? 3 : 0;
    }

    // ---------- compare ----------

    private static int Compare(string[] a)
    {
        var o = Parse(a, allowApply: false);
        if (o.Error != null) return Fail(o.Error);
        var cfg = LoadValid(o.Config, out var code);
        if (cfg == null) return code;
        using var runLock = cfg.TryLock(out var holder);
        if (runLock == null)
        {
            Console.Error.WriteLine($"Es läuft bereits ein tiasync-Lauf ({holder}). Bitte warten, bis er fertig ist.");
            return 7;
        }
        var runner = CreateRunner(cfg, out code);
        if (runner == null) return code;

        var exports = runner.ExportAll(o.Export);
        if (!PrintExports(exports, out var masterOk) || !masterOk) return masterOk ? 1 : 4;

        var rules = runner.LoadRules();
        var result = runner.CompareAll(exports, rules);
        PrintComparison(result);

        var outPath = o.Out ?? Path.Combine(cfg.Full(cfg.ReportDir), $"Vergleich_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outPath))!);
        ExcelReport.Write(result, rules, outPath, exports);
        Console.WriteLine($"Bericht: {Path.GetFullPath(outPath)}");
        return exports.Any(e => e.Outcome == ExportOutcome.Failed) ? 1 : 0;
    }

    // ---------- apply ----------

    private static int Apply(string[] a)
    {
        var o = Parse(a, allowApply: true);
        if (o.Error != null) return Fail(o.Error);
        if (!o.Apply.Transfer.All && o.Apply.Transfer.Names.Count == 0) return Fail("--all oder --objects angeben.");
        var cfg = LoadValid(o.Config, out var code);
        if (cfg == null) return code;
        using var runLock = cfg.TryLock(out var holder);
        if (runLock == null)
        {
            Console.Error.WriteLine($"Es läuft bereits ein tiasync-Lauf ({holder}). Bitte warten, bis er fertig ist.");
            return 7;
        }
        var runner = CreateRunner(cfg, out code);
        if (runner == null) return code;

        Console.WriteLine("Schritt 1: aktuelle Stände exportieren");
        var exports = runner.ExportAll(o.Export);
        PrintExports(exports, out var masterOk);
        if (!masterOk) return 4;

        Console.WriteLine();
        Console.WriteLine("Schritt 2: Übernahmeplan je Anlage");
        var plans = runner.PlanAll(exports, runner.LoadRules(), o.Apply);
        PrintPlans(plans);

        var selected = plans.Where(p => p.Selected).ToList();
        if (selected.Count == 0) { Console.WriteLine("Keine Anlage zu übernehmen."); return plans.Any(p => p.Error != null) ? 1 : 0; }
        if (o.DryRun) { Console.WriteLine("Probelauf (--dry-run): nichts geändert."); return 0; }

        Console.WriteLine();
        Console.WriteLine($"Vor jeder Übernahme wird das Projekt nach {cfg.Full(cfg.BackupDir)} gesichert. " +
                          "Gespeichert wird nur, wenn Import und Übersetzen fehlerfrei sind.");
        if (!o.Yes && !Confirm($"In {selected.Count} Anlage(n) übernehmen? (j/n) ")) { Console.WriteLine("Abgebrochen, nichts geändert."); return 6; }

        Console.WriteLine();
        Console.WriteLine("Schritt 3: Übernahme");
        var results = runner.ApplyAll(plans, o.Apply);

        Console.WriteLine();
        Console.WriteLine("Ergebnis:");
        foreach (var pp in plans)
        {
            var r = results.FirstOrDefault(x => x.Name == pp.Plant.Name);
            string text = r == null ? (pp.Error ?? pp.Note) : r.Ok ? "übernommen und gespeichert" : $"NICHT gespeichert (Code {r.ExitCode}): {Explain(r)}";
            Console.WriteLine($"  {pp.Plant.Name,-20} {text}");
        }
        var failed = results.Count(r => !r.Ok);
        if (failed > 0) Console.WriteLine($"{failed} Anlage(n) mit Fehler. Diese Projekte sind unverändert. Details in den Protokollen.");
        Console.WriteLine("Tipp: 'tiasync batch compare' danach zeigt den neuen Stand.");
        return failed > 0 || plans.Any(p => p.Error != null) ? 1 : 0;
    }

    private static string Explain(JobResult r) =>
        r.Tail.LastOrDefault(l => l.StartsWith("Fehler", StringComparison.OrdinalIgnoreCase) || l.Contains("NICHT gespeichert"))
        ?? r.Tail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l)) ?? r.LogFile;

    // ---------- Ausgabe ----------

    private static bool PrintExports(List<ExportStatus> exports, out bool masterOk)
    {
        Console.WriteLine();
        Console.WriteLine("Exporte:");
        foreach (var e in exports)
        {
            var text = e.Outcome switch
            {
                ExportOutcome.Reused => "aus Cache",
                ExportOutcome.Exported => $"exportiert in {JobRunner.Format(e.Job!.Duration)}",
                ExportOutcome.Failed => "FEHLER: " + e.Reason + (e.Job != null ? $"  (Protokoll: {e.Job.LogFile})" : ""),
                _ => "übersprungen",
            };
            Console.WriteLine($"  {e.Name,-20} {text}");
        }
        masterOk = exports.First(e => e.IsMaster).Outcome is ExportOutcome.Exported or ExportOutcome.Reused;
        if (!masterOk) Console.Error.WriteLine("Ohne Master-Export ist kein Vergleich möglich.");
        return exports.Any(e => !e.IsMaster && e.Outcome is ExportOutcome.Exported or ExportOutcome.Reused);
    }

    private static void PrintComparison(MultiComparison result)
    {
        Console.WriteLine();
        Console.WriteLine($"Vergleich mit Master '{result.MasterName}':");
        foreach (var t in result.Targets)
        {
            var attention = t.Objects.Where(x => x.Status.NeedsAttention()).ToList();
            var names = string.Join(", ", attention.Take(6).Select(x => x.Name)) + (attention.Count > 6 ? ", …" : "");
            Console.WriteLine($"  {t.TargetName,-20} {attention.Count,3} mit Handlungsbedarf{(attention.Count > 0 ? ": " + names : "")}");
            foreach (var w in t.Warnings) Console.WriteLine($"      Hinweis: {w}");
        }
    }

    private static void PrintPlans(List<PlantPlan> plans)
    {
        foreach (var pp in plans)
        {
            var mark = pp.Selected ? "x" : " ";
            Console.WriteLine($"  [{mark}] {pp.Plant.Name,-20} {pp.Error ?? pp.Note}");
            if (pp.Plan == null || !pp.Selected) continue;
            foreach (var i in pp.Plan.Items)
                Console.WriteLine($"        {i.TypeName,-8} {i.Name,-28} {i.Status.German()}");
            foreach (var s in pp.Plan.Skipped) Console.WriteLine($"        nicht übernommen: {s.Name}: {s.Reason}");
        }
    }

    // ---------- Hilfen ----------

    private sealed class Options
    {
        public string Config = "anlagen.json";
        public List<string> Only = new();
        public BatchExportOptions Export = new();
        public BatchApplyOptions Apply = new();
        public bool DryRun, Yes;
        public string? Out, Error;
    }

    private static Options Parse(string[] a, bool allowApply)
    {
        var o = new Options();
        try
        {
            for (var i = 0; i < a.Length; i++)
            {
                switch (a[i])
                {
                    case "--config": o.Config = a[++i]; break;
                    case "--only":
                        o.Only.AddRange(a[++i].Split(',', ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                        o.Export.Only = o.Only; break;
                    case "--refresh": o.Export.Refresh = true; break;
                    case "--no-compile": o.Export.Compile = false; break;
                    case "--parallel":
                        var n = int.Parse(a[++i]);
                        o.Export.Parallel = n; o.Apply.Parallel = n; break;
                    case "--out" when !allowApply: o.Out = a[++i]; break;
                    case "--all" when allowApply: o.Apply.Transfer.All = true; break;
                    case "--objects" when allowApply:
                        o.Apply.Transfer.Names.AddRange(a[++i].Split(',', ';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)); break;
                    case "--with-start-values" when allowApply: o.Apply.Transfer.IncludeStartValues = true; break;
                    case "--no-cosmetic" when allowApply: o.Apply.Transfer.IncludeCosmetic = false; break;
                    case "--include-local-changes" when allowApply: o.Apply.IncludeLocalChanges = true; break;
                    case "--dry-run" when allowApply: o.DryRun = true; break;
                    case "--yes" when allowApply: o.Yes = true; break;
                    default: o.Error = $"Unbekannte Option '{a[i]}'."; return o;
                }
            }
        }
        catch (Exception ex) when (ex is IndexOutOfRangeException or FormatException)
        {
            o.Error = "Option ohne gültigen Wert.";
        }
        return o;
    }

    private static BatchConfig? LoadValid(string path, out int code)
    {
        code = 0;
        BatchConfig cfg;
        try { cfg = BatchConfig.Load(path); }
        catch (Exception ex) when (ex is FileNotFoundException or System.Text.Json.JsonException or InvalidDataException)
        {
            Console.Error.WriteLine(ex.Message);
            if (ex is FileNotFoundException) Console.Error.WriteLine("Anlegen mit: tiasync batch init --master <Master.ap20> --scan <Projektordner>");
            code = 2;
            return null;
        }
        var (errors, warnings) = cfg.Validate();
        foreach (var w in warnings) Console.WriteLine("Hinweis: " + w);
        foreach (var e in errors) Console.Error.WriteLine("Fehler in der Anlagenliste: " + e);
        if (errors.Count > 0) { code = 2; return null; }
        Console.WriteLine($"Anlagenliste: {Path.GetFullPath(path)} ({cfg.Plants.Count(p => p.Enabled)} Anlagen aktiv)");
        return cfg;
    }

    private static BatchRunner? CreateRunner(BatchConfig cfg, out int code)
    {
        code = 0;
        var exe = FindExporter(cfg);
        if (exe == null)
        {
            Console.Error.WriteLine("TiaSync.Exporter.V20.exe nicht gefunden. Bitte zuerst bauen (VS Code: Aufgabe 'build') " +
                                   "oder in der Anlagenliste \"Exporter\" angeben.");
            code = 3;
            return null;
        }
        return new BatchRunner(cfg, exe, BatchRunner.IdOf(exe), Console.WriteLine);
    }

    /// <summary>Exporter suchen: Anlagenliste, Umgebungsvariable, neben tiasync, im Repository (neuester Build).</summary>
    /// <summary>
    /// Exporter suchen. Ausdrücklich angegeben (Anlagenliste "Exporter" oder TIASYNC_EXPORTER): so verwenden.
    /// Sonst den neuesten Build aus dem Repository in den festen Ordner "ExporterInstallDir" spiegeln und von dort starten,
    /// damit TIA die Openness-Freigabe nicht nach jedem Neubau erneut abfragt.
    /// </summary>
    public static string? FindExporter(BatchConfig cfg, bool install = true)
    {
        const string exeName = ExporterInstall.ExeName;
        if (!string.IsNullOrWhiteSpace(cfg.Exporter)) return File.Exists(cfg.Full(cfg.Exporter!)) ? cfg.Full(cfg.Exporter!) : null;
        var env = Environment.GetEnvironmentVariable("TIASYNC_EXPORTER");
        if (!string.IsNullOrWhiteSpace(env)) return File.Exists(env) ? Path.GetFullPath(env) : null;

        string? built = null;
        var beside = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(beside)) built = beside;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); built == null && dir != null; dir = dir.Parent)
        {
            var bin = Path.Combine(dir.FullName, "src", "TiaSync.Exporter.V20", "bin");
            if (!Directory.Exists(bin)) continue;
            built = Directory.GetFiles(bin, exeName, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
            break;
        }

        var installDir = cfg.Full(cfg.ExporterInstallDir);
        var installed = Path.Combine(installDir, exeName);
        if (built == null) return File.Exists(installed) ? installed : null;
        if (!install) return File.Exists(installed) ? installed : built;

        var r = ExporterInstall.Sync(Path.GetDirectoryName(built)!, installDir);
        if (r.ExeChanged)
            Console.WriteLine($"Exporter nach {installDir} kopiert (neue Version). TIA fragt beim nächsten Start einmal nach dem " +
                              "Openness-Zugriff: bitte \"Ja, alle\" wählen, danach bleibt die Freigabe bestehen.");
        else if (r.Copied.Count > 0)
            Console.WriteLine($"Exporter-Bibliotheken aktualisiert ({r.Copied.Count} Datei(en)), Openness-Freigabe bleibt gültig.");
        return r.Exe;
    }

    private static bool Confirm(string question)
    {
        Console.Write(question);
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "j" or "ja" or "y" or "yes";
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        Console.WriteLine(Help);
        return 2;
    }
}
