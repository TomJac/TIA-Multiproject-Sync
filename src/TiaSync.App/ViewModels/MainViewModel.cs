using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using TiaSync.Core.Batch;
using TiaSync.Core.Comparison;
using TiaSync.Core.Transfer;
using TiaSync.Reporting;

namespace TiaSync.App.ViewModels;

/// <summary>Dialoge und Dateiauswahl, vom Fenster bereitgestellt (im Test ersetzbar).</summary>
public interface IUiServices
{
    Task<bool> ConfirmAsync(string title, string text, string yes);
    Task<string?> PickProjectAsync(string title);
    Task<string?> PickFolderAsync(string title);
    Task<string?> PickConfigAsync(bool save);
    void Open(string path);
}

public sealed class MainViewModel : ObservableObject
{
    private readonly IUiServices _ui;
    private BatchConfig _config = new();
    private string _configPath = "";
    private string _master = "";
    private string _exportRoot = @"C:\TiaSync\export";
    private int _parallel = 3;
    private bool _busy;
    private string _status = "Bereit.";
    private bool _refresh;
    private bool _onlyAttention = true;
    private bool _includeStartValues;
    private bool _includeLocalChanges;
    private string _detailTitle = "Zelle in der Matrix anklicken, um den Unterschied zu sehen.";
    private string _detailInfo = "";
    private string? _lastReport;
    private MatrixCell? _selectedCell;
    private PlantRow? _selectedPlant;
    private int _selectedTab;
    private List<MatrixRow> _allRows = new();
    private readonly StringBuilder _log = new();
    private CancellationTokenSource? _cancel;

    public MainViewModel(IUiServices ui)
    {
        _ui = ui;
        LoadCommand = new RelayCommand(LoadInteractive, () => !Busy);
        SaveCommand = new RelayCommand(SaveInteractive, () => !Busy);
        AddPlantCommand = new RelayCommand(AddPlant, () => !Busy);
        RemovePlantCommand = new RelayCommand(RemovePlant, () => !Busy && SelectedPlant != null);
        ScanCommand = new RelayCommand(Scan, () => !Busy);
        PickMasterCommand = new RelayCommand(PickMaster, () => !Busy);
        CheckCommand = new RelayCommand(Check, () => !Busy);
        CompareCommand = new RelayCommand(Compare, () => !Busy);
        DryRunCommand = new RelayCommand(() => Transfer(dryRun: true), () => !Busy && Rows.Count > 0);
        ApplyCommand = new RelayCommand(() => Transfer(dryRun: false), () => !Busy && Rows.Count > 0);
        OpenReportCommand = new RelayCommand(() => { if (_lastReport != null) _ui.Open(_lastReport); }, () => _lastReport != null);
        SelectDifferentCommand = new RelayCommand(SelectDifferent, () => Rows.Count > 0);
        ClearSelectionCommand = new RelayCommand(ClearSelection, () => Rows.Count > 0);
        SelectCellCommand = new RelayCommand(() => { });
        CancelCommand = new RelayCommand(Cancel, () => _cancel != null && !_cancel.IsCancellationRequested);
    }

    // ---------- Eigenschaften ----------

    public ObservableCollection<PlantRow> Plants { get; } = new();
    public ObservableCollection<PlantColumn> Columns { get; } = new();
    public ObservableCollection<MatrixRow> Rows { get; } = new();
    public ObservableCollection<DiffLine> DetailLines { get; } = new();

    public string ConfigPath { get => _configPath; set => Set(ref _configPath, value); }
    public string Master { get => _master; set => Set(ref _master, value); }
    public string ExportRoot { get => _exportRoot; set => Set(ref _exportRoot, value); }
    public int Parallel { get => _parallel; set => Set(ref _parallel, Math.Max(1, Math.Min(8, value))); }
    public bool Refresh { get => _refresh; set => Set(ref _refresh, value); }
    public bool OnlyAttention { get => _onlyAttention; set { if (Set(ref _onlyAttention, value)) ApplyFilter(); } }
    public bool IncludeStartValues { get => _includeStartValues; set => Set(ref _includeStartValues, value); }
    public bool IncludeLocalChanges { get => _includeLocalChanges; set => Set(ref _includeLocalChanges, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string LogText => _log.ToString();
    public string DetailTitle { get => _detailTitle; set => Set(ref _detailTitle, value); }
    public string DetailInfo { get => _detailInfo; set => Set(ref _detailInfo, value); }
    public int SelectedTab { get => _selectedTab; set => Set(ref _selectedTab, value); }
    public string MatrixSummary => Rows.Count == 0 && _allRows.Count == 0
        ? "Noch kein Vergleich. Oben auf „Vergleichen“ klicken."
        : $"{_allRows.Count} Objekte, {_allRows.Count(r => r.NeedsAttention)} mit Handlungsbedarf, {Rows.Count} angezeigt, " +
          $"{SelectedCells().Count()} Übernahme(n) ausgewählt" +
          (_allRows.Count > 0 && !_allRows.Any(r => r.CanTransfer)
              ? ". Nichts zu übernehmen: alle Anlagen entsprechen dem Master (Objekte nur in der Anlage werden nie übernommen)."
              : "");

    public PlantRow? SelectedPlant
    {
        get => _selectedPlant;
        set { if (Set(ref _selectedPlant, value)) RemovePlantCommand.Refresh(); }
    }

    public bool Busy
    {
        get => _busy;
        private set
        {
            if (!Set(ref _busy, value)) return;
            foreach (var c in AllCommands) c.Refresh();
        }
    }

    public RelayCommand LoadCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand AddPlantCommand { get; }
    public RelayCommand RemovePlantCommand { get; }
    public RelayCommand ScanCommand { get; }
    public RelayCommand PickMasterCommand { get; }
    public RelayCommand CheckCommand { get; }
    public RelayCommand CompareCommand { get; }
    public RelayCommand DryRunCommand { get; }
    public RelayCommand ApplyCommand { get; }
    public RelayCommand OpenReportCommand { get; }
    public RelayCommand SelectDifferentCommand { get; }
    public RelayCommand ClearSelectionCommand { get; }
    public RelayCommand SelectCellCommand { get; }
    public RelayCommand CancelCommand { get; }
    private IEnumerable<RelayCommand> AllCommands => new[]
    {
        LoadCommand, SaveCommand, AddPlantCommand, RemovePlantCommand, ScanCommand, PickMasterCommand, CheckCommand,
        CompareCommand, DryRunCommand, ApplyCommand, OpenReportCommand, SelectDifferentCommand, ClearSelectionCommand, CancelCommand,
    };

    /// <summary>Abbrechen ist nur beim Exportieren möglich, nicht während einer Übernahme (dann wird gerade gespeichert).</summary>
    private CancellationToken BeginCancelable()
    {
        _cancel = new CancellationTokenSource();
        CancelCommand.Refresh();
        return _cancel.Token;
    }

    private void EndCancelable()
    {
        _cancel?.Dispose();
        _cancel = null;
        CancelCommand.Refresh();
    }

    private void Cancel()
    {
        if (_cancel == null) return;
        _cancel.Cancel();
        CancelCommand.Refresh();
        Status = "Breche ab … laufende Exporte und ihre TIA-Instanzen werden beendet.";
        Log("Abbruch angefordert. Die Projekte bleiben unverändert, abgebrochene Exporte werden beim nächsten Mal neu erstellt.");
    }

    public bool CanCancel => _cancel != null;

    // ---------- Anlagenliste ----------

    /// <summary>Beim Start: anlagen.json im Repository oder unter C:\TiaSync laden, falls vorhanden.</summary>
    public void LoadDefault()
    {
        var candidates = new List<string>();
        var repo = ExporterLocator.RepositoryRoot();
        if (repo != null) candidates.Add(Path.Combine(repo, "anlagen.json"));
        candidates.Add(@"C:\TiaSync\anlagen.json");
        var existing = candidates.FirstOrDefault(File.Exists);
        if (existing != null) Load(existing);
        else
        {
            ConfigPath = candidates[0];
            Log($"Noch keine Anlagenliste. Master und Anlagen eintragen und speichern ({ConfigPath}).");
        }
    }

    public void Load(string path)
    {
        try
        {
            _config = BatchConfig.Load(path);
            ConfigPath = Path.GetFullPath(path);
            Master = _config.Master;
            ExportRoot = _config.ExportRoot;
            Parallel = _config.Parallel;
            Plants.Clear();
            foreach (var p in _config.Plants) Plants.Add(PlantRow.From(p));
            Log($"Anlagenliste geladen: {ConfigPath} ({Plants.Count(p => p.Enabled)} von {Plants.Count} Anlagen aktiv)");
            Status = "Anlagenliste geladen.";
            UpdatePlantStates(_config);
        }
        catch (Exception ex)
        {
            Log("Anlagenliste konnte nicht geladen werden: " + ex.Message);
        }
    }

    private async Task LoadInteractive()
    {
        var path = await _ui.PickConfigAsync(save: false);
        if (path != null) Load(path);
    }

    private async Task SaveInteractive()
    {
        if (string.IsNullOrWhiteSpace(ConfigPath))
        {
            var path = await _ui.PickConfigAsync(save: true);
            if (path == null) return;
            ConfigPath = path;
        }
        Save();
    }

    /// <summary>Überträgt die Eingaben in die Anlagenliste und speichert sie.</summary>
    public bool Save()
    {
        var cfg = BuildConfig();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(ConfigPath))!);
            cfg.Save(ConfigPath);
            _config = BatchConfig.Load(ConfigPath);
            Log($"Anlagenliste gespeichert: {ConfigPath}");
            return true;
        }
        catch (Exception ex)
        {
            Log("Speichern fehlgeschlagen: " + ex.Message);
            return false;
        }
    }

    private BatchConfig BuildConfig()
    {
        var cfg = ManifestRoundTrip(_config);
        cfg.Master = Master.Trim();
        cfg.ExportRoot = ExportRoot.Trim();
        cfg.Parallel = Parallel;
        cfg.Plants = Plants.Select(p => p.ToEntry()).ToList();
        cfg.BaseDir = string.IsNullOrWhiteSpace(ConfigPath) ? Environment.CurrentDirectory : Path.GetDirectoryName(Path.GetFullPath(ConfigPath))!;
        return cfg;
    }

    private static BatchConfig ManifestRoundTrip(BatchConfig c) =>
        Core.Model.ManifestStore.Deserialize<BatchConfig>(Core.Model.ManifestStore.Serialize(c)) ?? new BatchConfig();

    private async Task AddPlant()
    {
        var path = await _ui.PickProjectAsync("Projekt der Anlage wählen");
        if (path == null) return;
        var name = UniqueName(Path.GetFileName(Path.GetDirectoryName(path)) ?? Path.GetFileNameWithoutExtension(path));
        var row = new PlantRow { Name = name, Project = path };
        Plants.Add(row);
        SelectedPlant = row;
    }

    private void RemovePlant()
    {
        if (SelectedPlant != null) Plants.Remove(SelectedPlant);
    }

    private async Task Scan()
    {
        var folder = await _ui.PickFolderAsync("Ordner mit den Anlagenprojekten wählen");
        if (folder == null) return;
        var master = string.IsNullOrWhiteSpace(Master) ? null : Path.GetFullPath(Master);
        var added = 0;
        foreach (var f in BatchConfig.FindProjects(folder))
        {
            if (master != null && f.Equals(master, StringComparison.OrdinalIgnoreCase)) continue;
            if (Plants.Any(p => p.Project.Equals(f, StringComparison.OrdinalIgnoreCase))) continue;
            Plants.Add(new PlantRow { Name = UniqueName(Path.GetFileName(Path.GetDirectoryName(f)) ?? Path.GetFileNameWithoutExtension(f)), Project = f });
            added++;
        }
        Log($"{added} Projekt(e) unter {folder} ergänzt. Bitte prüfen und speichern.");
    }

    private async Task PickMaster()
    {
        var path = await _ui.PickProjectAsync("Master-Projekt wählen");
        if (path != null) Master = path;
    }

    private string UniqueName(string name)
    {
        var n = name; var k = 2;
        while (Plants.Any(p => p.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) n = $"{name}_{k++}";
        return n;
    }

    // ---------- Ablauf ----------

    /// <summary>Speichern, prüfen, sperren und den Exporter bereitstellen. null: Fehler (steht im Protokoll).</summary>
    private (BatchConfig Cfg, BatchRunner Runner, IDisposable Lock)? Prepare()
    {
        if (string.IsNullOrWhiteSpace(ConfigPath)) ConfigPath = @"C:\TiaSync\anlagen.json";
        if (!Save()) return null;
        var cfg = _config;
        var (errors, warnings) = cfg.Validate();
        foreach (var w in warnings) Log("Hinweis: " + w);
        if (errors.Count > 0)
        {
            foreach (var e in errors) Log("Fehler in der Anlagenliste: " + e);
            Status = "Anlagenliste unvollständig, siehe Protokoll.";
            SelectedTab = 0;
            return null;
        }
        var runLock = cfg.TryLock(out var holder);
        if (runLock == null)
        {
            Log($"Es läuft bereits ein Lauf ({holder}). Bitte warten, bis er fertig ist.");
            return null;
        }
        var exe = ExporterLocator.Find(cfg, install: true, info: Log);
        if (exe == null)
        {
            runLock.Dispose();
            Log("TiaSync.Exporter.V20.exe nicht gefunden. Bitte zuerst bauen (VS Code: Aufgabe „build“).");
            return null;
        }
        return (cfg, new BatchRunner(cfg, exe, BatchRunner.IdOf(exe), Log), runLock);
    }

    private async Task Check()
    {
        if (!Save()) return;
        var cfg = _config;
        UpdatePlantStates(cfg);
        var (errors, warnings) = cfg.Validate();
        foreach (var w in warnings) Log("Hinweis: " + w);
        foreach (var e in errors) Log("Fehler: " + e);
        Status = errors.Count == 0 ? "Anlagenliste in Ordnung." : $"{errors.Count} Fehler in der Anlagenliste, siehe Protokoll.";
        await Task.CompletedTask;
    }

    /// <summary>Spalte "Stand": ist der letzte Export noch aktuell? Startet kein TIA.</summary>
    private void UpdatePlantStates(BatchConfig cfg)
    {
        try
        {
            var exe = ExporterLocator.Find(cfg, install: false);
            var id = exe != null ? BatchRunner.IdOf(exe) : "";
            foreach (var p in Plants)
            {
                var entry = p.ToEntry();
                var full = cfg.Full(entry.Project);
                if (!p.Enabled) { p.State = "abgeschaltet"; continue; }
                if (!File.Exists(full)) { p.State = "Projekt nicht gefunden"; continue; }
                p.State = ExportCache.IsUpToDate(cfg.ExportDirFor(entry), ExportCache.Compute(full, id), out var why) ? "Export aktuell" : why;
            }
        }
        catch (Exception ex) { Log("Stand konnte nicht ermittelt werden: " + ex.Message); }
    }

    private async Task Compare()
    {
        var prep = Prepare();
        if (prep == null) return;
        var (cfg, runner, runLock) = prep.Value;
        Busy = true;
        Status = "Exportiere und vergleiche … (je Projekt rund eine Minute, unveränderte kommen aus dem Cache)";
        try
        {
            var refresh = Refresh;
            var token = BeginCancelable();
            var (result, exports, report) = await Task.Run(() =>
            {
                var ex = runner.ExportAll(new BatchExportOptions { Refresh = refresh, Cancel = token });
                var masterOk = ex.First(e => e.IsMaster).Outcome is ExportOutcome.Exported or ExportOutcome.Reused;
                if (!masterOk || token.IsCancellationRequested) return ((MultiComparison?)null, ex, (string?)null);
                var rules = runner.LoadRules();
                var r = runner.CompareAll(ex, rules);
                var path = Path.Combine(cfg.Full(cfg.ReportDir), $"Vergleich_{DateTime.Now:yyyyMMdd_HHmm}.xlsx");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                ExcelReport.Write(r, rules, path, ex);
                return ((MultiComparison?)r, ex, (string?)path);
            });

            if (token.IsCancellationRequested)
            {
                Status = "Abgebrochen. Nichts wurde verändert.";
                Log("Abgebrochen. Fertig exportierte Projekte bleiben im Cache.");
                return;
            }
            foreach (var e in exports.Where(e => e.Outcome == ExportOutcome.Failed))
                Log($"Export {e.Name} fehlgeschlagen: {e.Reason}");
            if (result == null) { Status = "Master konnte nicht exportiert werden, siehe Protokoll."; return; }
            ShowMatrix(result);
            _lastReport = report;
            OpenReportCommand.Refresh();
            Log($"Bericht: {report}");
            var failed = exports.Count(e => e.Outcome == ExportOutcome.Failed);
            Status = $"Vergleich fertig: {result.Targets.Count} Anlage(n)" + (failed > 0 ? $", {failed} Export(e) fehlgeschlagen" : "") + ".";
            SelectedTab = 1;
            UpdatePlantStates(cfg);
        }
        catch (Exception ex)
        {
            Log("Fehler: " + ex.Message);
            Status = "Fehler beim Vergleich, siehe Protokoll.";
        }
        finally
        {
            EndCancelable();
            runLock.Dispose();
            Busy = false;
        }
    }

    /// <summary>Probelauf oder echte Übernahme für die ausgewählten Objekte in die ausgewählten Anlagen.</summary>
    private async Task Transfer(bool dryRun)
    {
        var byPlant = SelectedCells()
            .GroupBy(c => c.Plant)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Row.Name).Distinct().ToList(), StringComparer.OrdinalIgnoreCase);
        if (byPlant.Count == 0) { Status = "Bitte in der Matrix ankreuzen, was übernommen werden soll (Zelle, Zeile oder Spalte)."; return; }
        var plants = byPlant.Keys.ToList();

        var prep = Prepare();
        if (prep == null) return;
        var (cfg, runner, runLock) = prep.Value;
        Busy = true;
        Status = "Erstelle Übernahmeplan …";
        try
        {
            var options = new BatchApplyOptions
            {
                Transfer = new TransferOptions { IncludeStartValues = IncludeStartValues },
                NamesByPlant = byPlant,
                IncludeLocalChanges = IncludeLocalChanges,
            };
            var token = BeginCancelable();
            var plans = await Task.Run(() =>
            {
                var ex = runner.ExportAll(new BatchExportOptions { Only = plants, Cancel = token });
                return token.IsCancellationRequested ? null : runner.PlanAll(ex, runner.LoadRules(), options);
            });
            EndCancelable();
            if (plans == null) { Status = "Abgebrochen. Nichts wurde verändert."; return; }
            var planText = DescribePlans(plans);
            Log(planText);
            ShowPlan(dryRun ? "Probelauf: Übernahmeplan" : "Übernahmeplan", planText);

            var selected = plans.Where(p => p.Selected).ToList();
            if (selected.Count == 0) { Status = "Nichts zu übernehmen (Details im Plan rechts)."; return; }
            if (dryRun) { Status = $"Probelauf fertig: {selected.Count} Anlage(n) würden geändert. Nichts wurde verändert."; return; }

            var question = planText + "\n\nVor jeder Übernahme wird das Projekt nach " + cfg.Full(cfg.BackupDir) +
                           " gesichert. Gespeichert wird nur, wenn Import und Übersetzen fehlerfrei sind.";
            if (!await _ui.ConfirmAsync($"In {selected.Count} Anlage(n) übernehmen?", question, "Übernehmen"))
            {
                Status = "Abgebrochen, nichts geändert.";
                return;
            }

            Status = $"Übernahme in {selected.Count} Anlage(n) läuft …";
            var results = await Task.Run(() => runner.ApplyAll(plans, options));
            var ok = results.Count(r => r.Ok);
            foreach (var r in results)
                Log(r.Ok ? $"{r.Name}: übernommen und gespeichert" : $"{r.Name}: NICHT gespeichert (Code {r.ExitCode}), Protokoll {r.LogFile}");
            Status = $"Übernahme fertig: {ok} von {results.Count} Anlage(n) gespeichert." + (ok < results.Count ? " Fehlerhafte Projekte sind unverändert." : "");
        }
        catch (Exception ex)
        {
            Log("Fehler: " + ex.Message);
            Status = "Fehler bei der Übernahme, siehe Protokoll.";
            return;
        }
        finally
        {
            EndCancelable();
            runLock.Dispose();
            Busy = false;
        }

        if (!dryRun)
        {
            Log("Vergleiche erneut, um den neuen Stand zu zeigen …");
            await Compare();
        }
    }

    private static string DescribePlans(List<PlantPlan> plans)
    {
        var sb = new StringBuilder();
        foreach (var pp in plans)
        {
            sb.AppendLine($"{(pp.Selected ? "[x]" : "[ ]")} {pp.Plant.Name}: {pp.Error ?? pp.Note}");
            if (pp.Plan == null) continue;
            if (pp.Selected)
                foreach (var i in pp.Plan.Items)
                    sb.AppendLine($"      {i.TypeName,-8} {i.Name,-28} {i.Status.German()}{(i.Reason.Length > 0 ? "  (" + i.Reason + ")" : "")}");
            foreach (var s in pp.Plan.Skipped) sb.AppendLine($"      nicht übernommen: {s.Name}: {s.Reason}");
        }
        return sb.ToString().TrimEnd();
    }

    // ---------- Matrix ----------

    public void ShowMatrix(MultiComparison result)
    {
        var previous = SelectedCells().Select(c => (c.Plant, c.Row.Key)).ToHashSet();

        Columns.Clear();
        var columns = result.Targets.Select(t => new PlantColumn
        {
            Name = t.TargetName,
            Attention = t.Objects.Count(o => o.Status.NeedsAttention()),
            Warnings = string.Join("\n", t.Warnings),
        }).ToList();

        var all = result.Targets.SelectMany(t => t.Objects)
            .GroupBy(o => o.Key)
            .Select(g => g.First())
            .OrderBy(o => KindOrder(o.Kind)).ThenBy(o => o.GroupPath, StringComparer.OrdinalIgnoreCase).ThenBy(o => o.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _allRows = new List<MatrixRow>();
        foreach (var o in all)
        {
            var row = new MatrixRow { Key = o.Key, Kind = ExcelReport.KindText(o.Kind), TypeName = o.TypeName, Name = o.Name, GroupPath = o.GroupPath };
            for (var i = 0; i < result.Targets.Count; i++)
            {
                var t = result.Targets[i];
                var cell = new MatrixCell { Plant = t.TargetName, Row = row, Column = columns[i], Result = t.Objects.FirstOrDefault(x => x.Key == o.Key) };
                row.Cells.Add(cell);
                columns[i].Cells.Add(cell);
            }
            _allRows.Add(row);
        }
        foreach (var c in _allRows.SelectMany(r => r.Cells))
        {
            if (previous.Contains((c.Plant, c.Row.Key))) c.Selected = true;
            c.SelectionChanged = () => Raise(nameof(MatrixSummary));
        }
        foreach (var c in columns) Columns.Add(c);
        ApplyFilter();
        DryRunCommand.Refresh(); ApplyCommand.Refresh(); SelectDifferentCommand.Refresh(); ClearSelectionCommand.Refresh();
    }

    private static int KindOrder(Core.Model.ObjectKind k) => k switch
    {
        Core.Model.ObjectKind.TagTable => 0,
        Core.Model.ObjectKind.Udt => 1,
        Core.Model.ObjectKind.DataBlock => 2,
        _ => 3,
    };

    private void ApplyFilter()
    {
        Rows.Clear();
        foreach (var r in _allRows.Where(r => !OnlyAttention || r.NeedsAttention || r.AnySelected || r.Cells.Any(c => c.Result?.Status is DiffStatus.Cosmetic or DiffStatus.StartValuesOnly)))
            Rows.Add(r);
        Raise(nameof(MatrixSummary));
    }

    public IEnumerable<MatrixCell> SelectedCells() => _allRows.SelectMany(r => r.Cells).Where(c => c.Selected);

    private void SelectDifferent()
    {
        foreach (var c in _allRows.SelectMany(r => r.Cells)) c.Selected = c.Result?.Status is DiffStatus.Different or DiffStatus.MissingInTarget;
        Raise(nameof(MatrixSummary));
    }

    private void ClearSelection()
    {
        foreach (var c in _allRows.SelectMany(r => r.Cells)) c.Selected = false;
        Raise(nameof(MatrixSummary));
    }

    public void SelectCell(MatrixCell cell)
    {
        if (_selectedCell != null) _selectedCell.IsSelected = false;
        _selectedCell = cell;
        cell.IsSelected = true;
        DetailLines.Clear();
        var r = cell.Result;
        if (r == null)
        {
            DetailTitle = $"{cell.Row.Name} – {cell.Plant}";
            DetailInfo = "In dieser Anlage nicht verglichen.";
            return;
        }
        DetailTitle = $"{cell.Row.TypeName} {cell.Row.Name} – {cell.Plant}: {r.Status.German()}";
        var info = new List<string>();
        if (r.Baseline is not (Core.Baseline.BaselineState.Unknown or Core.Baseline.BaselineState.InSync))
            info.Add("Basislinie: " + Core.Baseline.BaselineStore.German(r.Baseline));
        info.AddRange(r.Details);
        DetailInfo = info.Count == 0 ? "" : string.Join("\n", info);
        if (r.DiffLines.Count == 0)
            DetailLines.Add(DiffLine.From(r.Status == DiffStatus.Equal ? "Keine Unterschiede." : "Kein Zeilenvergleich vorhanden."));
        foreach (var l in r.DiffLines) DetailLines.Add(DiffLine.From(l));
    }

    private void ShowPlan(string title, string text)
    {
        if (_selectedCell != null) { _selectedCell.IsSelected = false; _selectedCell = null; }
        DetailTitle = title;
        DetailInfo = "";
        DetailLines.Clear();
        foreach (var l in text.Split('\n')) DetailLines.Add(DiffLine.From(l.TrimEnd('\r')));
    }

    // ---------- Protokoll ----------

    public void Log(string line)
    {
        void Append()
        {
            _log.AppendLine(line.StartsWith("[") ? line : $"[{DateTime.Now:HH:mm:ss}] {line}");
            if (_log.Length > 200_000) _log.Remove(0, _log.Length - 150_000);
            Raise(nameof(LogText));
        }
        if (Dispatcher.UIThread.CheckAccess()) Append();
        else Dispatcher.UIThread.Post(Append);
    }
}
