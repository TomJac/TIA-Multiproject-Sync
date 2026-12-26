using System.Collections.Concurrent;
using TiaSync.Core.Batch;
using TiaSync.Core.Comparison;
using TiaSync.Core.Transfer;

namespace TiaSync.Core.Tests;

public class BatchTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tiasync_batch_" + Guid.NewGuid().ToString("N"));

    public BatchTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static string Sample(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "samples" }.Concat(parts).ToArray());

    private string FakeProject(string folder, string file)
    {
        var d = Path.Combine(_dir, "projekte", folder);
        Directory.CreateDirectory(d);
        var p = Path.Combine(d, file);
        File.WriteAllText(p, "ap20 " + folder);
        return p;
    }

    private BatchConfig Config()
    {
        var cfg = new BatchConfig
        {
            Master = FakeProject("Master", "Master.ap20"),
            ExportRoot = "export",
            BaselineDir = "baseline",
            BackupDir = "backup",
            ReportDir = "berichte",
            Parallel = 2,
            BaseDir = _dir,
        };
        cfg.Plants.Add(new PlantEntry { Name = "L1", Project = FakeProject("L1", "L1.ap20") });
        cfg.Plants.Add(new PlantEntry { Name = "Kopie", Project = FakeProject("Kopie", "Kopie.ap20") });
        return cfg;
    }

    /// <summary>Spielt den Exporter: kopiert passende echte Exporte und merkt sich alle Aufrufe.</summary>
    private sealed class FakeExporter : IProcessLauncher
    {
        public ConcurrentQueue<string[]> Calls { get; } = new();
        public int MaxConcurrent;
        private int _running;
        public int DelayMs { get; set; }
        /// <summary>Wie TIA: beim Öffnen ändert sich eine Datei im Projektordner.</summary>
        public bool TouchOnOpen { get; set; }
        public Func<string[], int>? ExitCode { get; set; }

        public int Run(string fileName, IReadOnlyList<string> arguments, Action<string> onLine, CancellationToken ct)
        {
            var args = arguments.ToArray();
            Calls.Enqueue(args);
            var now = Interlocked.Increment(ref _running);
            lock (this) MaxConcurrent = Math.Max(MaxConcurrent, now);
            try
            {
                if (DelayMs > 0) Thread.Sleep(DelayMs);
                onLine("Starte TIA Portal V20 …");
                var code = ExitCode?.Invoke(args) ?? 0;
                if (code != 0) { onLine("Fehler: Projekt kann nicht geöffnet werden"); return code; }
                if (args[0] == "export")
                {
                    var project = args[Array.IndexOf(args, "--project") + 1];
                    var outDir = args[Array.IndexOf(args, "--out") + 1];
                    var source = Path.GetFileNameWithoutExtension(project) switch
                    {
                        "Master" => Sample("echt", "Master"),
                        "L1" => Sample("echt", "L1"),
                        _ => Sample("echt", "Anlage_Kopie"),
                    };
                    Copy(source, outDir);
                    if (TouchOnOpen) File.SetLastWriteTimeUtc(project, DateTime.UtcNow.AddSeconds(30));
                }
                return 0;
            }
            finally { Interlocked.Decrement(ref _running); }
        }

        private static void Copy(string from, string to)
        {
            if (Directory.Exists(to)) Directory.Delete(to, true);
            foreach (var d in Directory.GetDirectories(from, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(d.Replace(from, to));
            Directory.CreateDirectory(to);
            foreach (var f in Directory.GetFiles(from, "*", SearchOption.AllDirectories))
                File.Copy(f, f.Replace(from, to), true);
        }
    }

    private static BatchRunner Runner(BatchConfig cfg, FakeExporter fake, List<string>? log = null) =>
        new(cfg, "TiaSync.Exporter.V20.exe", "test-1", l => log?.Add(l), fake);

    // ---------- Anlagenliste ----------

    [Fact]
    public void Validate_FindsTypicalMistakes()
    {
        var cfg = Config();
        cfg.Plants.Add(new PlantEntry { Name = "l1", Project = Path.Combine(_dir, "fehlt.ap20") });
        cfg.Plants.Add(new PlantEntry { Name = "M", Project = cfg.Master });
        cfg.Plants.Add(new PlantEntry { Name = "_Master", Project = cfg.Plants[0].Project });
        var (errors, _) = cfg.Validate();
        Assert.Contains(errors, e => e.Contains("Anlagenname doppelt"));
        Assert.Contains(errors, e => e.Contains("Projekt nicht gefunden"));
        Assert.Contains(errors, e => e.Contains("ist das Master-Projekt"));
        Assert.Contains(errors, e => e.Contains("reserviert"));
        Assert.Contains(errors, e => e.Contains("mehrfach eingetragen"));

        Assert.Empty(Config().Validate().Errors);
    }

    [Fact]
    public void Config_RoundTrip_AndRelativePaths()
    {
        var cfg = Config();
        var path = Path.Combine(_dir, "anlagen.json");
        cfg.Save(path);
        var loaded = BatchConfig.Load(path);
        Assert.Equal(2, loaded.Plants.Count);
        Assert.Equal(Path.Combine(_dir, "export", "_Master"), loaded.MasterExportDir);
        Assert.Equal(Path.Combine(_dir, "export", "L1"), loaded.ExportDirFor(loaded.Plants[0]));
        Assert.Contains("\"Plants\"", File.ReadAllText(path));
    }

    [Fact]
    public void FindProjects_FindsProjectFiles_NotArchives()
    {
        FakeProject("A", "A.ap20");
        FakeProject("B", "B.ap21");
        FakeProject("C", "C.zap20");
        FakeProject("D", "notizen.txt");
        FakeProject("_Sicherung_20261226", "A.ap20");
        var found = BatchConfig.FindProjects(Path.Combine(_dir, "projekte")).Select(Path.GetFileName).ToList();
        Assert.Equal(new[] { "A.ap20", "B.ap21" }, found);
    }

    [Fact]
    public void Quote_FollowsWindowsRules()
    {
        Assert.Equal("--all", ProcessLauncher.Quote("--all"));
        Assert.Equal("\"C:\\TIA Projekte\\L1\\L1.ap20\"", ProcessLauncher.Quote(@"C:\TIA Projekte\L1\L1.ap20"));
        Assert.Equal("\"C:\\Mit Leer\\\\\"", ProcessLauncher.Quote(@"C:\Mit Leer\"));
        Assert.Equal("\"\"", ProcessLauncher.Quote(""));
    }

    [Fact]
    public void Lock_PreventsSecondRun_UntilReleased()
    {
        var cfg = Config();
        using (var first = cfg.TryLock(out _))
        {
            Assert.NotNull(first);
            Assert.Null(cfg.TryLock(out var holder));
            Assert.Contains("gestartet", holder);
        }
        using var again = cfg.TryLock(out _);
        Assert.NotNull(again);
    }

    // ---------- Feste Exporter-Kopie ----------

    [Fact]
    public void ExporterInstall_CopiesOnlyChangedFiles_AndKeepsExeTimestamp()
    {
        var build = Path.Combine(_dir, "build");
        var install = Path.Combine(_dir, "install");
        Directory.CreateDirectory(build);
        File.WriteAllText(Path.Combine(build, ExporterInstall.ExeName), "exe v1");
        File.WriteAllText(Path.Combine(build, "TiaSync.Core.dll"), "core v1");

        var first = ExporterInstall.Sync(build, install);
        Assert.True(first.ExeChanged);
        var exe = Path.Combine(install, ExporterInstall.ExeName);
        File.SetLastWriteTimeUtc(exe, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        // Neubau mit gleichem Inhalt der exe, aber geänderter Core-Bibliothek
        File.WriteAllText(Path.Combine(build, ExporterInstall.ExeName), "exe v1");
        File.WriteAllText(Path.Combine(build, "TiaSync.Core.dll"), "core v2");
        var second = ExporterInstall.Sync(build, install);
        Assert.False(second.ExeChanged);
        Assert.Equal(new[] { "TiaSync.Core.dll" }, second.Copied);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(exe));

        File.WriteAllText(Path.Combine(build, ExporterInstall.ExeName), "exe v2");
        Assert.True(ExporterInstall.Sync(build, install).ExeChanged);
    }

    // ---------- Cache ----------

    [Fact]
    public void Cache_ChangesWhenProjectIsSaved_NotForLogs_AndWithNewExporter()
    {
        var p = FakeProject("X", "X.ap20");
        var a = ExportCache.Compute(p, "v1");
        Assert.Equal(a.Hash, ExportCache.Compute(p, "v1").Hash);

        var logs = Path.Combine(Path.GetDirectoryName(p)!, "Logs");
        Directory.CreateDirectory(logs);
        File.WriteAllText(Path.Combine(logs, "neu.log"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(logs, "neu.log"), DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(a.Hash, ExportCache.Compute(p, "v1").Hash);

        var plcm = Path.Combine(Path.GetDirectoryName(p)!, "AdditionalFiles", "PLCM");
        Directory.CreateDirectory(plcm);
        File.WriteAllText(Path.Combine(plcm, "plcmArchive.pma15_0"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(plcm, "plcmArchive.pma15_0"), DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(a.Hash, ExportCache.Compute(p, "v1").Hash);

        Assert.NotEqual(a.Hash, ExportCache.Compute(p, "v2").Hash);

        var sys = Path.Combine(Path.GetDirectoryName(p)!, "System");
        Directory.CreateDirectory(sys);
        File.WriteAllText(Path.Combine(sys, "daten.plf"), "x");
        File.SetLastWriteTimeUtc(Path.Combine(sys, "daten.plf"), DateTime.UtcNow.AddMinutes(5));
        var b = ExportCache.Compute(p, "v1");
        Assert.NotEqual(a.Hash, b.Hash);
        Assert.EndsWith("daten.plf", b.NewestFile);
    }

    // ---------- Ablauf ----------

    [Fact]
    public void ExportAll_ExportsOnce_ThenReusesUntilProjectChanges()
    {
        var cfg = Config();
        var fake = new FakeExporter();
        var first = Runner(cfg, fake).ExportAll(new BatchExportOptions());
        Assert.All(first, e => Assert.Equal(ExportOutcome.Exported, e.Outcome));
        Assert.Equal(3, fake.Calls.Count);
        Assert.All(fake.Calls, c => Assert.Contains("--force", c));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(_dir, "export", "_protokolle"), "*_export.log").Length);

        var second = Runner(cfg, fake).ExportAll(new BatchExportOptions());
        Assert.All(second, e => Assert.Equal(ExportOutcome.Reused, e.Outcome));
        Assert.Equal(3, fake.Calls.Count);

        // L1 wird gespeichert
        var l1 = cfg.Full(cfg.Plants[0].Project);
        File.SetLastWriteTimeUtc(l1, DateTime.UtcNow.AddMinutes(1));
        var third = Runner(cfg, fake).ExportAll(new BatchExportOptions());
        Assert.Equal(ExportOutcome.Exported, third.Single(e => e.Name == "L1").Outcome);
        Assert.Equal("Projekt wurde seitdem gespeichert", third.Single(e => e.Name == "L1").Reason.Split(" (")[0]);
        Assert.Equal(ExportOutcome.Reused, third.Single(e => e.Name == "Kopie").Outcome);
        Assert.Equal(4, fake.Calls.Count);

        var refresh = Runner(cfg, fake).ExportAll(new BatchExportOptions { Refresh = true, Only = new() { "Kopie" } });
        Assert.Equal(new[] { "Master", "Kopie" }, refresh.Select(e => e.Name));
        Assert.All(refresh, e => Assert.Equal(ExportOutcome.Exported, e.Outcome));
    }

    [Fact]
    public void ExportAll_StaysCached_WhenTiaTouchesProjectWhileExporting()
    {
        var cfg = Config();
        var fake = new FakeExporter { TouchOnOpen = true };
        Runner(cfg, fake).ExportAll(new BatchExportOptions());
        var second = Runner(cfg, fake).ExportAll(new BatchExportOptions());
        Assert.All(second, e => Assert.Equal(ExportOutcome.Reused, e.Outcome));
    }

    [Fact]
    public void ExportAll_RespectsParallelLimit_AndReportsFailures()
    {
        var cfg = Config();
        for (var i = 3; i <= 6; i++) cfg.Plants.Add(new PlantEntry { Name = $"A{i}", Project = FakeProject($"A{i}", $"A{i}.ap20") });
        var fake = new FakeExporter
        {
            DelayMs = 60,
            ExitCode = a => a[Array.IndexOf(a, "--project") + 1].EndsWith("A5.ap20") ? 1 : 0,
        };
        var result = Runner(cfg, fake).ExportAll(new BatchExportOptions());
        Assert.Equal(2, fake.MaxConcurrent);
        var failed = result.Single(e => e.Outcome == ExportOutcome.Failed);
        Assert.Equal("A5", failed.Name);
        Assert.Equal("Fehler: Projekt kann nicht geöffnet werden", failed.Reason);
        // fehlgeschlagener Export hinterlässt keinen Standvermerk
        Assert.False(File.Exists(Path.Combine(cfg.ExportDirFor(cfg.Plants.Single(p => p.Name == "A5")), ExportCache.StampFile)));
    }

    [Fact]
    public void ExportAll_Cancel_StopsWaitingJobs_AndLeavesNoStamp()
    {
        var cfg = Config();
        for (var i = 3; i <= 5; i++) cfg.Plants.Add(new PlantEntry { Name = $"A{i}", Project = FakeProject($"A{i}", $"A{i}.ap20") });
        cfg.Parallel = 1;
        using var cts = new CancellationTokenSource();
        var fake = new FakeExporter { DelayMs = 100 };
        fake.ExitCode = _ => { cts.Cancel(); return 0; };
        var result = Runner(cfg, fake).ExportAll(new BatchExportOptions { Cancel = cts.Token });
        Assert.Single(fake.Calls);
        Assert.Equal(5, result.Count(e => e.Outcome == ExportOutcome.Failed && e.Reason == "abgebrochen"));
        Assert.All(result.Where(e => e.Reason == "abgebrochen"),
            e => Assert.False(File.Exists(Path.Combine(e.ExportDir, ExportCache.StampFile))));
    }

    [Fact]
    public void CompareAll_UsesPlantNamesAsColumns()
    {
        var cfg = Config();
        var runner = Runner(cfg, new FakeExporter());
        var exports = runner.ExportAll(new BatchExportOptions());
        var result = runner.CompareAll(exports, new CompareRules());
        Assert.Equal(new[] { "L1", "Kopie" }, result.Targets.Select(t => t.TargetName));
        var l1 = result.Targets[0].Objects.ToDictionary(o => o.Name);
        Assert.Equal(DiffStatus.Different, l1["DB_Parameter"].Status);
    }

    [Fact]
    public void PlanAndApply_RunsApplyPerPlant_WithYes_AndInvalidatesCache()
    {
        var cfg = Config();
        var fake = new FakeExporter();
        var runner = Runner(cfg, fake);
        var exports = runner.ExportAll(new BatchExportOptions());
        var options = new BatchApplyOptions { Transfer = new TransferOptions { All = true } };
        var plans = runner.PlanAll(exports, new CompareRules(), options);

        Assert.All(plans, p => Assert.True(p.Selected, p.Plant.Name + ": " + p.Note + p.Error));
        Assert.Contains(plans[0].Plan!.Items, i => i.Name == "DB_Parameter");
        Assert.Contains(plans[0].Plan!.Skipped, s => s.Name == "FC_CountBits");

        var results = runner.ApplyAll(plans, options);
        Assert.All(results, r => Assert.True(r.Ok));
        var applies = fake.Calls.Where(c => c[0] == "apply").ToList();
        Assert.Equal(2, applies.Count);
        Assert.All(applies, a =>
        {
            Assert.Contains("--yes", a);
            Assert.Contains("--all", a);
            Assert.Equal(cfg.MasterExportDir, a[Array.IndexOf(a, "--master-export") + 1]);
            Assert.Equal(cfg.Full("backup"), a[Array.IndexOf(a, "--backup-dir") + 1]);
        });
        Assert.False(File.Exists(Path.Combine(cfg.ExportDirFor(cfg.Plants[0]), ExportCache.StampFile)));
        Assert.True(File.Exists(Path.Combine(cfg.MasterExportDir, ExportCache.StampFile)));
    }

    [Fact]
    public void PlanAndApply_PerPlantObjectSelection()
    {
        var cfg = Config();
        var fake = new FakeExporter();
        var runner = Runner(cfg, fake);
        var exports = runner.ExportAll(new BatchExportOptions());
        var options = new BatchApplyOptions
        {
            NamesByPlant = new Dictionary<string, List<string>> { ["L1"] = new() { "DB_Parameter" }, ["Kopie"] = new() { "FB_Motor" } },
        };
        var plans = runner.PlanAll(exports, new CompareRules(), options);
        Assert.Equal(new[] { "DB_Parameter" }, plans.Single(p => p.Plant.Name == "L1").Plan!.Items.Select(i => i.Name));
        Assert.Equal(new[] { "FB_Motor" }, plans.Single(p => p.Plant.Name == "Kopie").Plan!.Items.Select(i => i.Name));
        runner.ApplyAll(plans, options);
        var applies = fake.Calls.Where(c => c[0] == "apply").ToList();
        Assert.Contains(applies, a => a.Contains("DB_Parameter") && a[Array.IndexOf(a, "--project") + 1].EndsWith("L1.ap20"));
        Assert.Contains(applies, a => a.Contains("FB_Motor") && a[Array.IndexOf(a, "--project") + 1].EndsWith("Kopie.ap20"));
    }

    [Fact]
    public void Plan_HoldsBackPlantsWithLocalChanges_UnlessAllowed()
    {
        var cfg = Config();
        var runner = Runner(cfg, new FakeExporter());
        var exports = runner.ExportAll(new BatchExportOptions());

        // Basislinie für L1 so schreiben, als sei DB_Parameter nach der letzten Übernahme lokal geändert worden.
        var master = Model.ManifestStore.Read(cfg.MasterExportDir);
        var plant = Model.ManifestStore.Read(cfg.ExportDirFor(cfg.Plants[0]));
        plant.ProjectPath = cfg.Full(cfg.Plants[0].Project);
        Model.ManifestStore.Write(plant, cfg.ExportDirFor(cfg.Plants[0]));
        var mObj = master.Plcs[0].Objects.Single(o => o.Name == "DB_Parameter");
        var baseline = new Baseline.PlantBaseline { PlantProject = Baseline.BaselineStore.KeyFor(plant) };
        var fp = Baseline.Fingerprint.Of(Path.Combine(cfg.MasterExportDir, master.Plcs[0].Folder), mObj)!;
        baseline.Entries[ComparisonEngine.KeyOf(mObj)] = new Baseline.BaselineEntry { Name = "DB_Parameter", MasterFingerprint = fp };
        Baseline.BaselineStore.Save(cfg.Full(cfg.BaselineDir), baseline);

        var held = runner.PlanAll(exports, new CompareRules(), new BatchApplyOptions { Transfer = new TransferOptions { Names = { "DB_Parameter" } } });
        Assert.False(held[0].Selected);
        Assert.StartsWith("zurückgestellt", held[0].Note);

        var forced = runner.PlanAll(exports, new CompareRules(), new BatchApplyOptions { Transfer = new TransferOptions { Names = { "DB_Parameter" } }, IncludeLocalChanges = true });
        Assert.True(forced[0].Selected);
    }
}
