using Avalonia;
using Avalonia.VisualTree;
using Xunit;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using TiaSync.App.ViewModels;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;

namespace TiaSync.App.Tests;

public class MainWindowTests
{
    private static string Sample(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "samples", "echt" }.Concat(parts).ToArray());

    private static MultiComparison RealComparison()
    {
        var engine = new ComparisonEngine(new CompareRules(), null);
        var master = ManifestStore.Read(Sample("Master"));
        var result = new MultiComparison { MasterName = master.ProjectName, MasterExportDir = Sample("Master") };
        foreach (var (name, dir) in new[] { ("L1", "L1"), ("L1_Test", "Anlage_Kopie"), ("L2", "Anlage_Kopie") })
        {
            var t = ManifestStore.Read(Sample(dir));
            var pc = engine.Compare(Sample("Master"), master, Sample(dir), t);
            pc.TargetName = name;
            result.Targets.Add(pc);
        }
        return result;
    }

    private static string ShotDir()
    {
        var d = Environment.GetEnvironmentVariable("TIASYNC_SCREENSHOTS") ?? Path.Combine(Path.GetTempPath(), "tiasync-screens");
        Directory.CreateDirectory(d);
        return d;
    }

    [AvaloniaFact]
    public void Matrix_ShowsPlantsAndStatus_AndDetailOnClick()
    {
        var w = new MainWindow(load: false);
        w.Show();
        var vm = w.ViewModel;
        vm.Master = @"C:\TIA_Projects\Master\Master.ap20";
        vm.ShowMatrix(RealComparison());
        vm.SelectedTab = 1;

        Assert.Equal(new[] { "L1", "L1_Test", "L2" }, vm.Columns.Select(c => c.Name));
        Assert.All(vm.Columns, c => Assert.False(c.Apply));
        var db = vm.Rows.Single(r => r.Name == "DB_Parameter");
        Assert.Equal(DiffStatus.Different, db.Cells[0].Result!.Status);
        Assert.True(vm.Rows.All(r => r.NeedsAttention || r.Cells.Any(c => c.Result?.Status is DiffStatus.Cosmetic or DiffStatus.StartValuesOnly)));

        vm.SelectCell(vm.Rows.Single(r => r.Name == "FB_Motor").Cells[1]);
        Assert.Contains("FB_Motor", vm.DetailTitle);
        Assert.Contains(vm.DetailLines, l => l.Text.StartsWith("+ ") && l.Text.Contains("T#3S"));

        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()?.Save(Path.Combine(ShotDir(), "vergleich.png"));
    }

    [AvaloniaFact]
    public void Selection_And_Filter_Work()
    {
        var w = new MainWindow(load: false);
        w.Show();
        var vm = w.ViewModel;
        vm.ShowMatrix(RealComparison());
        var shown = vm.Rows.Count;
        vm.OnlyAttention = false;
        Assert.True(vm.Rows.Count > shown);

        vm.SelectDifferentCommand.Execute(null);
        var selected = vm.Rows.Where(r => r.Selected != false).Select(r => r.Name).ToList();
        Assert.Contains("DB_Parameter", selected);
        Assert.Contains("FB_Motor", selected);
        Assert.DoesNotContain("a", selected); // nur in der Anlage: wird nie übernommen
        Assert.Contains("Übernahme(n) ausgewählt", vm.MatrixSummary);

        // Einzelne Zelle abwählen: Zeile wird "teilweise", nur diese Anlage fällt weg
        var fb = vm.Rows.Single(r => r.Name == "FB_Motor");
        Assert.True(fb.Selected);
        fb.Cells.Single(c => c.Plant == "L2").Selected = false;
        Assert.Null(fb.Selected);
        Assert.False(vm.Columns.Single(c => c.Name == "L2").Apply); // FC_ScaleAnalog (kosmetisch) war nicht gewählt

        // Spalte L2 komplett ab, Auswahl bleibt nach erneutem Vergleich erhalten
        vm.Columns.Single(c => c.Name == "L2").Apply = false;
        vm.ShowMatrix(RealComparison());
        var byPlant = vm.SelectedCells().GroupBy(c => c.Plant).ToDictionary(g => g.Key, g => g.Select(c => c.Row.Name).OrderBy(n => n).ToList());
        Assert.False(byPlant.ContainsKey("L2"));
        Assert.Equal(new[] { "DB_Parameter" }, byPlant["L1"]);
        Assert.Equal(new[] { "FB_Motor" }, byPlant["L1_Test"]);

        // Zeile anhaken wählt sie in allen Anlagen, in denen sie übernehmbar ist
        var fb2 = vm.Rows.Single(r => r.Name == "FB_Motor");
        fb2.Selected = true;
        Assert.True(fb2.Cells.Single(c => c.Plant == "L2").Selected);
        Assert.False(fb2.Cells.Single(c => c.Plant == "L1").Selected); // dort gleich
    }

    [AvaloniaFact]
    public void PlantsTab_Renders_WithLoadedList()
    {
        var dir = Path.Combine(Path.GetTempPath(), "tiasync_app_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var cfgPath = Path.Combine(dir, "anlagen.json");
        File.WriteAllText(cfgPath, """
        {
          "Master": "C:\\TIA_Projects\\Master\\Master.ap20",
          "Plants": [
            { "Name": "L1", "Project": "C:\\TIA_Projects\\L1\\L1.ap20", "Enabled": false },
            { "Name": "L1_Test", "Project": "C:\\TIA_Projects\\L1_Test\\L1.ap20", "Enabled": true }
          ],
          "Parallel": 3
        }
        """);
        var w = new MainWindow(load: false);
        w.Show();
        w.ViewModel.Load(cfgPath);
        Assert.Equal(2, w.ViewModel.Plants.Count);
        Assert.False(w.ViewModel.Plants[0].Enabled);
        Assert.Contains("geladen", w.ViewModel.LogText);
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()?.Save(Path.Combine(ShotDir(), "anlagen.png"));

        // Speichern behält unbekannte Einstellungen (z. B. BackupDir) bei
        w.ViewModel.Plants[0].Enabled = true;
        Assert.True(w.ViewModel.Save());
        var saved = TiaSync.Core.Batch.BatchConfig.Load(cfgPath);
        Assert.True(saved.Plants[0].Enabled);
        Assert.Equal(@"C:\TiaSync\backup", saved.BackupDir);
    }
}

public class ClickTests
{
    [AvaloniaFact]
    public void Checkbox_InMatrix_CanBeClicked()
    {
        var w = new TiaSync.App.MainWindow(load: false);
        w.Show();
        var vm = w.ViewModel;
        var engine = new ComparisonEngine(new CompareRules(), null);
        string S(params string[] p) => Path.Combine(new[] { AppContext.BaseDirectory, "samples", "echt" }.Concat(p).ToArray());
        var master = ManifestStore.Read(S("Master"));
        var r = new MultiComparison { MasterName = "M" };
        var pc = engine.Compare(S("Master"), master, S("Anlage_Kopie"), ManifestStore.Read(S("Anlage_Kopie")));
        pc.TargetName = "L1_Test";
        r.Targets.Add(pc);
        vm.ShowMatrix(r);
        vm.SelectedTab = 1;
        Dispatcher.UIThread.RunJobs();
        w.UpdateLayout();
        var boxes = w.GetVisualDescendants().OfType<Avalonia.Controls.CheckBox>().Where(c => c.DataContext is MatrixRow).ToList();
        Assert.NotEmpty(boxes);
        var box = boxes.First(b => ((MatrixRow)b.DataContext!).Name == "FB_Motor");
        Assert.True(box.IsEnabled, "Checkbox deaktiviert");
        Click(w, box);
        Assert.True(((MatrixRow)box.DataContext!).Selected, "Klick hat nichts ausgewählt");

        // Kästchen in einer einzelnen Zelle
        var cellBox = w.GetVisualDescendants().OfType<Avalonia.Controls.CheckBox>()
            .First(c => c.DataContext is MatrixCell mc && mc.Row.Name == "FC_ScaleAnalog");
        Click(w, cellBox);
        Assert.True(((MatrixCell)cellBox.DataContext!).Selected);
        Dispatcher.UIThread.RunJobs();
        w.CaptureRenderedFrame()?.Save(Path.Combine(Environment.GetEnvironmentVariable("TIASYNC_SCREENSHOTS") ?? Path.GetTempPath(), "zellen.png"));
    }

    private static void Click(Avalonia.Controls.Window w, Avalonia.Controls.Control c)
    {
        var p = c.TranslatePoint(new Avalonia.Point(8, c.Bounds.Height / 2), (Avalonia.Visual)w)!.Value;
        w.MouseDown(p, Avalonia.Input.MouseButton.Left);
        w.MouseUp(p, Avalonia.Input.MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }
}

public class NothingToTransferTests
{
    [AvaloniaFact]
    public void OnlyInPlant_IsNotSelectable_AndSummaryExplainsWhy()
    {
        var w = new TiaSync.App.MainWindow(load: false);
        w.Show();
        var row = new MultiComparison { MasterName = "M" };
        var pc = new ProjectComparison { TargetName = "L1_Test" };
        pc.Objects.Add(new ObjectComparison { Key = "Udt:a", Name = "a", TypeName = "UDT", Status = DiffStatus.OnlyInTarget });
        pc.Objects.Add(new ObjectComparison { Key = "Block:fb", Name = "FB_Motor", TypeName = "FB", Status = DiffStatus.Equal });
        row.Targets.Add(pc);
        w.ViewModel.ShowMatrix(row);
        var a = w.ViewModel.Rows.Single(r => r.Name == "a");
        Assert.False(a.CanTransfer);
        Assert.Contains("nur in der Anlage", a.TransferTip);
        Assert.Contains("Nichts zu übernehmen", w.ViewModel.MatrixSummary);
    }
}
