using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Siemens.Engineering;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaSync.Core.Baseline;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;
using TiaSync.Core.Transfer;
using Fingerprint = TiaSync.Core.Baseline.Fingerprint;

namespace TiaSync.Exporter;

/// <summary>Übernahme aus dem Master in eine Anlage. Gespeichert wird nur, wenn Import und Übersetzen fehlerfrei sind.</summary>
internal sealed class ProjectApplier
{
    private readonly ApplySettings _s;

    public ProjectApplier(ApplySettings settings) => _s = settings;

    public int Run()
    {
        var total = Stopwatch.StartNew();
        var master = ManifestStore.Read(_s.MasterExportDir);
        var rules = _s.RulesPath != null
            ? ManifestStore.Deserialize<CompareRules>(File.ReadAllText(_s.RulesPath)) ?? new CompareRules()
            : new CompareRules();
        var work = Path.Combine(Path.GetTempPath(), "TiaSync", "apply_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
        Directory.CreateDirectory(work);
        var log = new TransferLog { StartedAt = DateTime.Now, Project = _s.ProjectPath, MasterProject = master.ProjectName, DryRun = _s.DryRun };

        Log("Starte TIA Portal V20 …");
        using var tia = new TiaPortal(_s.WithUserInterface ? TiaPortalMode.WithUserInterface : TiaPortalMode.WithoutUserInterface);
        Log($"Öffne {_s.ProjectPath} …");
        var project = tia.Projects.Open(new FileInfo(_s.ProjectPath));
        var saved = false;
        try
        {
            log.PlantProject = project.Name;

            if (!_s.DryRun)
            {
                log.BackupFile = Backup(project);
                Log($"Sicherung: {log.BackupFile}");
            }

            var plcs = PlcFinder.Find(project).ToList();
            if (plcs.Count == 0) return Fail(log, "Keine CPU im Projekt gefunden.", 5);
            var masterPlcName = master.Plcs.FirstOrDefault()?.Name;
            var plc = plcs.Count == 1 ? plcs[0] : plcs.FirstOrDefault(p => p.Name == masterPlcName) ?? plcs[0];
            if (plcs.Count > 1) Log($"Warnung: mehrere CPUs, verwendet wird '{plc.Name}'.");

            // 1. Anlage im aktuellen Zustand exportieren
            Log($"CPU '{plc.Name}': übersetze und exportiere aktuellen Stand …");
            var before = ProjectExporter.Compile(plc);
            log.CompileBefore = before;
            var plantDir = Path.Combine(work, "anlage");
            var plantManifest = new ExportManifest { ProjectName = project.Name, ProjectPath = _s.ProjectPath, TiaVersion = "V20", ExportedAtUtc = DateTime.UtcNow };
            var plantPlc = new PlcExport { Name = plc.Name, Folder = ProjectExporter.Sanitize(plc.Name), Compile = before };
            new ProjectExporter(generateSources: true).ExportPlcObjects(plc, Path.Combine(plantDir, plantPlc.Folder), plantPlc.Objects);
            plantManifest.Plcs.Add(plantPlc);
            ManifestStore.Write(plantManifest, plantDir);

            // 2. Vergleichen und planen
            var comparison = new ComparisonEngine(rules, _s.BaselineDir).Compare(_s.MasterExportDir, master, plantDir, plantManifest);
            var plan = TransferPlanner.Create(_s.MasterExportDir, master, plantDir, plantManifest, comparison, new TransferOptions
            {
                All = _s.All,
                Names = _s.Names,
                IncludeStartValues = _s.IncludeStartValues,
                IncludeCosmetic = _s.IncludeCosmetic,
            });
            log.Plan = plan;
            PrintPlan(plan);

            if (plan.Items.Count == 0) { Log("Nichts zu übernehmen."); return Finish(log, 0); }
            if (_s.DryRun) { Log("Probelauf (--dry-run): nichts geändert."); return Finish(log, 0); }
            if (plan.OverwritesLocalChanges && !_s.Yes && !Confirm("Lokale Anpassungen der Anlage werden überschrieben. Fortfahren? (j/n) "))
                return Fail(log, "Abgebrochen durch Benutzer, nichts geändert.", 6);

            // 3. Importieren
            var importDir = Path.Combine(work, "import");
            Directory.CreateDirectory(importDir);
            foreach (var item in plan.Items)
            {
                var result = new ItemResult { Name = item.Name, Method = item.Method.ToString() };
                log.Items.Add(result);
                try
                {
                    var file = PrepareImportFile(item, importDir, result.Notes);
                    Import(plc, item, file);
                    result.Ok = true;
                    Log($"  übernommen: {item.Name} ({Describe(item.Method)})");
                    foreach (var n in result.Notes) Log($"      {n}");
                }
                catch (Exception ex)
                {
                    result.Error = ex.Message;
                    return Fail(log, $"Import von '{item.Name}' fehlgeschlagen: {ex.Message}\nProjekt wird NICHT gespeichert.", 4);
                }
            }

            // 4. Übersetzen, nur fehlerfrei speichern
            Log("Übersetze nach der Übernahme …");
            var after = ProjectExporter.Compile(plc);
            log.CompileAfter = after;
            if (after.ErrorCount > 0)
            {
                foreach (var m in after.Messages.Take(30)) Log("  " + m);
                return Fail(log, $"{after.ErrorCount} Übersetzungsfehler. Projekt wird NICHT gespeichert und bleibt unverändert.", 4);
            }

            project.Save();
            saved = true;
            log.Saved = true;
            Log("Projekt gespeichert.");

            // 5. Basislinie
            UpdateBaseline(BaselineStore.KeyFor(plantManifest), master, plan);
            return Finish(log, 0);
        }
        finally
        {
            project.Close();
            if (!saved && !_s.DryRun) Log("Projekt ohne Speichern geschlossen.");
            Log($"Dauer: {total.Elapsed.TotalSeconds:F0} s");
        }
    }

    // ---------- Schritte ----------

    private string Backup(Project project)
    {
        Directory.CreateDirectory(_s.BackupDir);
        // Ordnername dazu: Kopien heißen intern oft gleich (L1 und L1_Test) und laufen im Batch gleichzeitig.
        var folder = Path.GetFileName(Path.GetDirectoryName(_s.ProjectPath)) ?? "";
        var label = folder.Length == 0 || folder.Equals(project.Name, StringComparison.OrdinalIgnoreCase)
            ? project.Name
            : $"{folder}_{project.Name}";
        var name = $"{ProjectExporter.Sanitize(label)}_{DateTime.Now:yyyyMMdd_HHmmss}";
        var before = new HashSet<string>(Directory.GetFiles(_s.BackupDir), StringComparer.OrdinalIgnoreCase);
        project.Archive(new DirectoryInfo(_s.BackupDir), name + ".zap20", ProjectArchivationMode.Compressed);
        var created = Directory.GetFiles(_s.BackupDir).FirstOrDefault(f => !before.Contains(f));
        return created ?? Path.Combine(_s.BackupDir, name + ".zap20");
    }

    private static FileInfo PrepareImportFile(TransferItem item, string dir, List<string> notes)
    {
        var target = Path.Combine(dir, $"{TransferPlanner.Order(item)}_{ProjectExporter.Sanitize(item.Name)}.xml");
        switch (item.Method)
        {
            case TransferMethod.ImportTagTableMerged:
            {
                var merged = TagTableMerger.Merge(XDocument.Load(item.MasterXmlPath),
                    item.PlantXmlPath != null ? XDocument.Load(item.PlantXmlPath) : null);
                merged.Document.Save(target);
                notes.AddRange(merged.Notes);
                break;
            }
            case TransferMethod.ImportDbKeepStartValues when item.PlantXmlPath != null:
            {
                var merged = DbStartValueMerger.Merge(XDocument.Load(item.MasterXmlPath), XDocument.Load(item.PlantXmlPath));
                merged.Document.Save(target);
                if (merged.KeptPlantValues > 0) notes.Add($"{merged.KeptPlantValues} Startwerte der Anlage behalten");
                notes.AddRange(merged.Notes);
                break;
            }
            default:
                File.Copy(item.MasterXmlPath, target, overwrite: true);
                break;
        }
        return new FileInfo(target);
    }

    private static void Import(PlcSoftware plc, TransferItem item, FileInfo file)
    {
        var parts = item.TargetGroupPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
        switch (item.Kind)
        {
            case ObjectKind.TagTable:
            {
                PlcTagTableGroup group = plc.TagTableGroup;
                foreach (var p in parts) group = group.Groups.Find(p) ?? group.Groups.Create(p);
                group.TagTables.Import(file, ImportOptions.Override);
                break;
            }
            case ObjectKind.Udt:
            {
                PlcTypeGroup group = plc.TypeGroup;
                foreach (var p in parts) group = group.Groups.Find(p) ?? group.Groups.Create(p);
                group.Types.Import(file, ImportOptions.Override);
                break;
            }
            default:
            {
                PlcBlockGroup group = plc.BlockGroup;
                foreach (var p in parts) group = group.Groups.Find(p) ?? group.Groups.Create(p);
                group.Blocks.Import(file, ImportOptions.Override);
                break;
            }
        }
    }

    private void UpdateBaseline(string plantKey, ExportManifest master, TransferPlan plan)
    {
        var baseline = BaselineStore.Load(_s.BaselineDir, plantKey);
        var mPlc = master.Plcs.First();
        var root = Path.Combine(_s.MasterExportDir, mPlc.Folder);
        var byKey = mPlc.Objects.GroupBy(ComparisonEngine.KeyOf).ToDictionary(g => g.Key, g => g.First());

        // Alle Objekte, die jetzt dem Master entsprechen: übernommene und die schon gleichen.
        foreach (var item in plan.Items)
        {
            if (!byKey.TryGetValue(item.Key, out var o)) continue;
            var fp = Fingerprint.Of(root, o);
            if (fp == null) continue;
            baseline.Entries[item.Key] = new BaselineEntry
            {
                Name = o.Name,
                MasterFingerprint = fp,
                MasterProject = master.ProjectName,
                AppliedAtUtc = DateTime.UtcNow,
            };
        }
        BaselineStore.Save(_s.BaselineDir, baseline);
        Log($"Basislinie aktualisiert: {BaselineStore.PathFor(_s.BaselineDir, plantKey)}");
    }

    // ---------- Ausgabe ----------

    private static void PrintPlan(TransferPlan plan)
    {
        Log("");
        Log($"Übernahmeplan {plan.MasterProject} -> {plan.PlantProject}:");
        var n = 1;
        foreach (var i in plan.Items)
        {
            var baseline = i.Baseline is BaselineState.Unknown or BaselineState.InSync ? "" : $", {i.Baseline.German()}";
            Log($"  {n++,2}. {i.TypeName,-10} {i.Name,-30} {i.Status.German()}{baseline} – {Describe(i.Method)} [{i.Reason}]");
            foreach (var w in i.Warnings) Log($"      ! {w}");
        }
        if (plan.Skipped.Count > 0)
        {
            Log("  Nicht übernommen:");
            foreach (var s in plan.Skipped) Log($"      {s.Name}: {s.Reason}");
        }
        foreach (var w in plan.Warnings) Log($"  Hinweis: {w}");
        Log("");
    }

    private static string Describe(TransferMethod m) => m switch
    {
        TransferMethod.ImportTagTableMerged => "Adressen der Anlage bleiben",
        TransferMethod.ImportDbKeepStartValues => "Startwerte der Anlage bleiben",
        _ => "vom Master",
    };

    private static bool Confirm(string question)
    {
        Console.Write(question);
        var answer = Console.ReadLine()?.Trim().ToLowerInvariant();
        return answer is "j" or "ja" or "y" or "yes";
    }

    private int Fail(TransferLog log, string message, int code)
    {
        Console.Error.WriteLine(message);
        log.Error = message;
        return Finish(log, code);
    }

    private int Finish(TransferLog log, int code)
    {
        log.ExitCode = code;
        log.FinishedAt = DateTime.Now;
        try
        {
            Directory.CreateDirectory(_s.BackupDir);
            var path = Path.Combine(_s.BackupDir, $"{ProjectExporter.Sanitize(log.PlantProject ?? "projekt")}_{log.StartedAt:yyyyMMdd_HHmmss}_protokoll.json");
            File.WriteAllText(path, ManifestStore.Serialize(log));
            Log($"Protokoll: {path}");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Protokoll konnte nicht geschrieben werden: " + ex.Message);
        }
        return code;
    }

    private static void Log(string message) => Console.WriteLine(message);
}

internal sealed class TransferLog
{
    public DateTime StartedAt { get; set; }
    public DateTime FinishedAt { get; set; }
    public string Project { get; set; } = "";
    public string? PlantProject { get; set; }
    public string MasterProject { get; set; } = "";
    public bool DryRun { get; set; }
    public string? BackupFile { get; set; }
    public CompileSummary? CompileBefore { get; set; }
    public TransferPlan? Plan { get; set; }
    public List<ItemResult> Items { get; set; } = new();
    public CompileSummary? CompileAfter { get; set; }
    public bool Saved { get; set; }
    public string? Error { get; set; }
    public int ExitCode { get; set; }
}

internal sealed class ItemResult
{
    public string Name { get; set; } = "";
    public string Method { get; set; } = "";
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<string> Notes { get; set; } = new();
}
