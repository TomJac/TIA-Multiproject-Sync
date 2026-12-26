using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;
using TiaSync.Core.Transfer;

namespace TiaSync.Core.Batch;

public enum ExportOutcome { Pending, Reused, Exported, Failed, Skipped }

public sealed class ExportStatus
{
    public string Name { get; set; } = "";
    public string Project { get; set; } = "";
    public string ExportDir { get; set; } = "";
    public bool IsMaster { get; set; }
    public ExportOutcome Outcome { get; set; }
    public string Reason { get; set; } = "";
    public JobResult? Job { get; set; }
}

public sealed class BatchExportOptions
{
    /// <summary>Nur diese Anlagen (leer: alle aktiven).</summary>
    public List<string> Only { get; set; } = new();
    /// <summary>Vorhandene Exporte nicht wiederverwenden.</summary>
    public bool Refresh { get; set; }
    public bool Compile { get; set; } = true;
    public int? Parallel { get; set; }
    /// <summary>Abbrechen: laufende Exporte werden beendet (samt TIA), wartende nicht mehr gestartet.</summary>
    public System.Threading.CancellationToken Cancel { get; set; }
}

/// <summary>Plan für eine Anlage, berechnet aus den Exporten (ohne TIA).</summary>
public sealed class PlantPlan
{
    public PlantEntry Plant { get; set; } = new();
    public TransferPlan? Plan { get; set; }
    public string? Error { get; set; }
    /// <summary>Wird übernommen (false: nichts zu tun, Fehler oder wegen lokaler Änderungen zurückgestellt).</summary>
    public bool Selected { get; set; }
    public string Note { get; set; } = "";
}

public sealed class BatchApplyOptions
{
    public TransferOptions Transfer { get; set; } = new();
    /// <summary>Auch Anlagen mit lokalen Anpassungen überschreiben, die seit der letzten Übernahme gemacht wurden.</summary>
    public bool IncludeLocalChanges { get; set; }
    public int? Parallel { get; set; }
    /// <summary>Je Anlage eigene Objektauswahl (Oberfläche). Anlagen, die hier fehlen, bekommen <see cref="Transfer"/>.</summary>
    public Dictionary<string, List<string>>? NamesByPlant { get; set; }

    /// <summary>Übernahmeoptionen für eine Anlage.</summary>
    public TransferOptions For(string plant)
    {
        if (NamesByPlant == null || !NamesByPlant.TryGetValue(plant, out var names)) return Transfer;
        return new TransferOptions
        {
            All = false, Names = names.ToList(), IncludeStartValues = Transfer.IncludeStartValues, IncludeCosmetic = Transfer.IncludeCosmetic,
        };
    }
}

/// <summary>Ablauf für mehrere Anlagen: exportieren (mit Cache), vergleichen, planen, übernehmen.</summary>
public sealed class BatchRunner
{
    private readonly BatchConfig _cfg;
    private readonly string _exporter;
    private readonly string _exporterId;
    private readonly Action<string> _log;
    private readonly IProcessLauncher? _launcher;

    public BatchRunner(BatchConfig cfg, string exporterExe, string exporterId, Action<string> log, IProcessLauncher? launcher = null)
    {
        _cfg = cfg;
        _exporter = exporterExe;
        _exporterId = exporterId;
        _log = log;
        _launcher = launcher;
    }

    /// <summary>Kennung einer Exporter-exe für den Cache: Größe und Änderungszeit.</summary>
    public static string IdOf(string exe)
    {
        var f = new FileInfo(exe);
        return f.Exists ? $"{f.Length}-{f.LastWriteTimeUtc.Ticks}" : "unbekannt";
    }

    public CompareRules LoadRules() =>
        string.IsNullOrWhiteSpace(_cfg.Rules)
            ? new CompareRules()
            : ManifestStore.Deserialize<CompareRules>(File.ReadAllText(_cfg.Full(_cfg.Rules!))) ?? new CompareRules();

    // ---------- 1. Exportieren ----------

    /// <summary>Exportiert Master und Anlagen. Unveränderte Projekte werden aus dem Cache genommen.</summary>
    public List<ExportStatus> ExportAll(BatchExportOptions o)
    {
        var entries = new List<ExportStatus>
        {
            new() { Name = "Master", Project = _cfg.Full(_cfg.Master), ExportDir = _cfg.MasterExportDir, IsMaster = true },
        };
        entries.AddRange(_cfg.ActivePlants(o.Only).Select(p => new ExportStatus
        {
            Name = p.Name, Project = _cfg.Full(p.Project), ExportDir = _cfg.ExportDirFor(p),
        }));

        var jobs = new List<Job>();
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        foreach (var e in entries)
        {
            if (!File.Exists(e.Project)) { e.Outcome = ExportOutcome.Failed; e.Reason = "Projekt nicht gefunden"; continue; }
            var current = ExportCache.Compute(e.Project, _exporterId);
            var upToDate = ExportCache.IsUpToDate(e.ExportDir, current, out var why);
            if (!o.Refresh && upToDate)
            {
                e.Outcome = ExportOutcome.Reused;
                e.Reason = why;
                continue;
            }
            e.Reason = o.Refresh ? "Neu-Export erzwungen" : why;
            if (!o.Refresh && current.NewestFile.Length > 0 && e.Reason.StartsWith("Projekt wurde"))
                e.Reason += $" (neueste Datei: {current.NewestFile}, {current.NewestFileUtc.ToLocalTime():dd.MM. HH:mm})";

            // Alter Standvermerk weg, falls der Export mittendrin abbricht.
            ExportCache.Invalidate(e.ExportDir);
            var args = new List<string> { "export", "--project", e.Project, "--out", e.ExportDir, "--force" };
            if (!o.Compile) args.Add("--no-compile");
            var entry = e;
            jobs.Add(new Job
            {
                Name = e.Name,
                Description = e.Reason,
                Arguments = args,
                LogFile = Path.Combine(_cfg.LogDir, $"{stamp}_{BatchConfig.SafeFolder(e.Name)}_export.log"),
                // Stand erst NACH dem Export ermitteln: TIA schreibt beim Öffnen selbst Dateien ins Projekt.
                OnSuccess = () => ExportCache.Write(entry.ExportDir, ExportCache.Compute(entry.Project, _exporterId)),
            });
        }

        foreach (var e in entries.Where(x => x.Outcome == ExportOutcome.Reused))
            _log($"  {e.Name,-20} Export wird wiederverwendet ({e.Reason})");
        foreach (var e in entries.Where(x => x.Outcome == ExportOutcome.Failed))
            _log($"  {e.Name,-20} FEHLER: {e.Reason}: {e.Project}");

        if (jobs.Count > 0)
        {
            var parallel = Math.Min(o.Parallel ?? _cfg.Parallel, jobs.Count);
            _log($"Exportiere {jobs.Count} Projekt(e), {parallel} gleichzeitig. Je Projekt rund 4 Minuten. Protokolle: {_cfg.LogDir}");
            var results = new JobRunner(_exporter, parallel, _log, _launcher).RunAll(jobs, o.Cancel);
            foreach (var r in results)
            {
                var e = entries.First(x => x.Name == r.Name);
                e.Job = r;
                e.Outcome = r.Ok ? ExportOutcome.Exported : ExportOutcome.Failed;
                if (r.Canceled) e.Reason = "abgebrochen";
                else if (!r.Ok) e.Reason = LastMeaningfulLine(r) ?? $"Exitcode {r.ExitCode}";
            }
        }
        return entries;
    }

    private static string? LastMeaningfulLine(JobResult r) =>
        r.Tail.LastOrDefault(l => l.StartsWith("Fehler", StringComparison.OrdinalIgnoreCase))
        ?? r.Tail.LastOrDefault(l => !string.IsNullOrWhiteSpace(l) && !l.TrimStart().StartsWith("at "));

    // ---------- 2. Vergleichen ----------

    /// <summary>Vergleicht alle erfolgreich exportierten Anlagen mit dem Master. Spaltennamen = Namen aus der Anlagenliste.</summary>
    public MultiComparison CompareAll(IEnumerable<ExportStatus> exports, CompareRules rules)
    {
        var list = exports.ToList();
        var masterDir = _cfg.MasterExportDir;
        var master = ManifestStore.Read(masterDir);
        var engine = new ComparisonEngine(rules, _cfg.Full(_cfg.BaselineDir));
        var result = new MultiComparison { MasterName = master.ProjectName, MasterExportDir = masterDir };
        foreach (var e in list.Where(x => !x.IsMaster && x.Outcome is ExportOutcome.Exported or ExportOutcome.Reused))
        {
            var target = ManifestStore.Read(e.ExportDir);
            var pc = engine.Compare(masterDir, master, e.ExportDir, target);
            pc.TargetName = e.Name;
            result.Targets.Add(pc);
        }
        return result;
    }

    // ---------- 3. Planen ----------

    public List<PlantPlan> PlanAll(IEnumerable<ExportStatus> exports, CompareRules rules, BatchApplyOptions o)
    {
        var masterDir = _cfg.MasterExportDir;
        var master = ManifestStore.Read(masterDir);
        var engine = new ComparisonEngine(rules, _cfg.Full(_cfg.BaselineDir));
        var plans = new List<PlantPlan>();
        foreach (var e in exports.Where(x => !x.IsMaster))
        {
            var plant = _cfg.Plants.First(p => p.Name == e.Name);
            var pp = new PlantPlan { Plant = plant };
            plans.Add(pp);
            if (e.Outcome is ExportOutcome.Failed or ExportOutcome.Skipped) { pp.Error = "Export fehlgeschlagen: " + e.Reason; continue; }
            if (Path.GetExtension(plant.Project).StartsWith(".zap", StringComparison.OrdinalIgnoreCase)) { pp.Error = "Archiv, Übernahme nicht möglich"; continue; }
            try
            {
                var target = ManifestStore.Read(e.ExportDir);
                var cmp = engine.Compare(masterDir, master, e.ExportDir, target);
                pp.Plan = TransferPlanner.Create(masterDir, master, e.ExportDir, target, cmp, o.For(plant.Name));
            }
            catch (Exception ex) { pp.Error = ex.Message; continue; }

            if (pp.Plan.Items.Count == 0) { pp.Note = "nichts zu übernehmen"; continue; }
            if (pp.Plan.OverwritesLocalChanges && !o.IncludeLocalChanges)
            {
                var local = pp.Plan.Items.Where(i => i.Baseline is Baseline.BaselineState.PlantChanged or Baseline.BaselineState.BothChanged).Select(i => i.Name);
                pp.Note = "zurückgestellt: lokale Anpassungen in " + string.Join(", ", local);
                continue;
            }
            pp.Selected = true;
            pp.Note = $"{pp.Plan.Items.Count} Objekt(e)";
        }
        return plans;
    }

    // ---------- 4. Übernehmen ----------

    public List<JobResult> ApplyAll(IEnumerable<PlantPlan> plans, BatchApplyOptions o)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        var jobs = new List<Job>();
        foreach (var pp in plans.Where(p => p.Selected))
        {
            var args = new List<string>
            {
                "apply", "--project", _cfg.Full(pp.Plant.Project), "--master-export", _cfg.MasterExportDir,
                "--backup-dir", _cfg.Full(_cfg.BackupDir), "--baseline-dir", _cfg.Full(_cfg.BaselineDir), "--yes",
            };
            var t = o.For(pp.Plant.Name);
            if (t.All) args.Add("--all");
            if (t.Names.Count > 0) { args.Add("--objects"); args.Add(string.Join(",", t.Names)); }
            if (t.IncludeStartValues) args.Add("--with-start-values");
            if (!t.IncludeCosmetic) args.Add("--no-cosmetic");
            if (!string.IsNullOrWhiteSpace(_cfg.Rules)) { args.Add("--rules"); args.Add(_cfg.Full(_cfg.Rules!)); }
            var exportDir = _cfg.ExportDirFor(pp.Plant);
            jobs.Add(new Job
            {
                Name = pp.Plant.Name,
                Description = pp.Note,
                Arguments = args,
                LogFile = Path.Combine(_cfg.LogDir, $"{stamp}_{BatchConfig.SafeFolder(pp.Plant.Name)}_uebernahme.log"),
                // Das Projekt wurde gespeichert: der alte Export passt nicht mehr.
                OnSuccess = () => ExportCache.Invalidate(exportDir),
            });
        }
        if (jobs.Count == 0) return new List<JobResult>();
        var parallel = Math.Min(o.Parallel ?? _cfg.Parallel, jobs.Count);
        _log($"Übernahme in {jobs.Count} Anlage(n), {parallel} gleichzeitig. Protokolle: {_cfg.LogDir}");
        return new JobRunner(_exporter, parallel, _log, _launcher).RunAll(jobs);
    }
}
