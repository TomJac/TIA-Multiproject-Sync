using System.Text.Json;
using System.Xml.Linq;
using TiaSync.Core.Baseline;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;
using TiaSync.Core.Transfer;

namespace TiaSync.Core.Tests;

public class TransferTests
{
    private static string Sample(params string[] parts) =>
        Path.Combine(new[] { AppContext.BaseDirectory, "samples" }.Concat(parts).ToArray());

    private static TransferPlan Plan(string masterDir, string plantDir, TransferOptions options, string? baselineDir = null)
    {
        var master = ManifestStore.Read(masterDir);
        var plant = ManifestStore.Read(plantDir);
        var cmp = new ComparisonEngine(null, baselineDir).Compare(masterDir, master, plantDir, plant);
        return TransferPlanner.Create(masterDir, master, plantDir, plant, cmp, options);
    }

    [Fact]
    public void All_OnRealCopy_TakesDifferentAndCosmetic_InImportOrder()
    {
        var plan = Plan(Sample("echt", "Master"), Sample("echt", "Anlage_Kopie"), new TransferOptions { All = true });
        Assert.Equal(new[] { "FB_Motor", "FC_ScaleAnalog" }, plan.Items.Select(i => i.Name));

        var noCosmetic = Plan(Sample("echt", "Master"), Sample("echt", "Anlage_Kopie"),
            new TransferOptions { All = true, IncludeCosmetic = false });
        Assert.Equal(new[] { "FB_Motor" }, noCosmetic.Items.Select(i => i.Name));
    }

    [Fact]
    public void Selection_EqualObjectIsSkipped_UnknownNameReported()
    {
        var plan = Plan(Sample("echt", "Master"), Sample("echt", "Anlage_Kopie"),
            new TransferOptions { Names = { "FB_Valve", "Gibt_es_nicht" } });
        Assert.Empty(plan.Items);
        Assert.Contains(plan.Skipped, s => s.Name == "FB_Valve" && s.Reason == "bereits gleich");
        Assert.Contains(plan.Skipped, s => s.Name == "Gibt_es_nicht");
    }

    [Fact]
    public void StartValuesOption_SwitchesDbMethod()
    {
        var keep = Plan(Sample("echt", "Master"), Sample("echt", "L1"), new TransferOptions { Names = { "DB_Parameter" } });
        Assert.Equal(TransferMethod.ImportDbKeepStartValues, keep.Items.Single().Method);

        var take = Plan(Sample("echt", "Master"), Sample("echt", "L1"), new TransferOptions { Names = { "DB_Parameter" }, IncludeStartValues = true });
        Assert.Equal(TransferMethod.ImportXml, take.Items.Single().Method);
    }

    [Fact]
    public void SyntheticSamplesWithoutXml_AreSkippedWithReason()
    {
        var plan = Plan(Sample("Master"), Sample("Anlage_01"), new TransferOptions { Names = { "FC_Logic" } });
        Assert.Empty(plan.Items);
        Assert.Contains(plan.Skipped, s => s.Name == "FC_Logic" && s.Reason.Contains("SimaticML"));
    }

    [Fact]
    public void L1_All_KeepsPlantStartValuesForDb_AndSkipsInconsistentBlock()
    {
        var plan = Plan(Sample("echt", "Master"), Sample("echt", "L1"), new TransferOptions { All = true });
        var db = plan.Items.Single(i => i.Name == "DB_Parameter");
        Assert.Equal(TransferMethod.ImportDbKeepStartValues, db.Method);
        Assert.Contains(plan.Skipped, s => s.Name == "FC_CountBits");
        Assert.Contains(plan.Skipped, s => s.Name == "a");
        Assert.Single(plan.Items);
    }

    [Fact]
    public void MissingDependency_IsAddedAutomatically_AndImportedFirst()
    {
        var plantDir = CopyWithout(Sample("echt", "Master"), "FB_Motor", "DB_Motor_M01");
        var plan = Plan(Sample("echt", "Master"), plantDir, new TransferOptions { Names = { "DB_Motor_M01" } });

        Assert.Equal(new[] { "FB_Motor", "DB_Motor_M01" }, plan.Items.Select(i => i.Name));
        Assert.StartsWith("Abhängigkeit", plan.Items[0].Reason);
    }

    [Fact]
    public void TagTableMerge_KeepsPlantAddresses_AndPlantOnlyTags()
    {
        var master = XDocument.Load(Sample("Master", "PLC_1", "Tags", "Motoren.xml"));
        var plant = XDocument.Load(Sample("Anlage_01", "Anlage01_CPU", "Tags", "Motoren.xml"));
        plant.Descendants("ObjectList").First().Add(new XElement(
            plant.Descendants("SW.Tags.PlcTag").First()));
        plant.Descendants("SW.Tags.PlcTag").Last().Descendants("Name").First().Value = "Nur_Anlage";

        var merged = TagTableMerger.Merge(master, plant).Document;
        var tags = TagTableReader.Parse(merged).ToDictionary(t => t.Name);

        Assert.Equal("%I4.0", tags["M1_Start"].Address);
        Assert.Equal("%Q4.0", tags["M1_Run"].Address);
        Assert.True(tags.ContainsKey("Nur_Anlage"));
        var ids = merged.Descendants().Select(e => (string?)e.Attribute("ID")).Where(i => i != null).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
    }

    [Fact]
    public void TagTableMerge_DatatypeChanged_UsesMasterAddress()
    {
        var master = XDocument.Load(Sample("Master", "PLC_1", "Tags", "Motoren.xml"));
        var plant = XDocument.Load(Sample("Anlage_02", "Anlage02_CPU", "Tags", "Motoren.xml"));
        var result = TagTableMerger.Merge(master, plant);
        var tags = TagTableReader.Parse(result.Document).ToDictionary(t => t.Name);

        Assert.Equal("%Q0.0", tags["M1_Run"].Address); // Anlage hat Int auf %QW8, Master Bool
        Assert.Equal("%I8.0", tags["M1_Start"].Address);
        Assert.Contains(result.Notes, n => n.Contains("M1_Stop") && n.Contains("neu"));
    }

    [Fact]
    public void DbMerge_KeepsPlantStartValue()
    {
        var master = XDocument.Load(Sample("echt", "Master", "PLC_1", "Blocks", "DB_Motor_M01.xml"));
        var plant = new XDocument(master);
        plant.Descendants().First(e => e.Name.LocalName == "StartValue").Value = "T#5S";

        var result = DbStartValueMerger.Merge(master, plant);

        Assert.Equal("T#5S", result.Document.Descendants().First(e => e.Name.LocalName == "StartValue").Value);
        Assert.Equal(1, result.KeptPlantValues);
    }

    [Fact]
    public void Baseline_DistinguishesMasterChangeFromLocalChange()
    {
        var baselineDir = Directory.CreateTempSubdirectory().FullName;
        var masterDir = Sample("echt", "Master");
        var master = ManifestStore.Read(masterDir);
        var plc = master.Plcs.Single();
        var root = Path.Combine(masterDir, plc.Folder);

        // Basislinie = heutiger Master-Stand, übernommen in "Anlage_Kopie".
        var kopie = ManifestStore.Read(Sample("echt", "Anlage_Kopie"));
        var baseline = new PlantBaseline { PlantProject = BaselineStore.KeyFor(kopie) };
        foreach (var o in plc.Objects.Where(o => o.Error == null))
            baseline.Entries[ComparisonEngine.KeyOf(o)] = new BaselineEntry { Name = o.Name, MasterFingerprint = Fingerprint.Of(root, o)! };
        BaselineStore.Save(baselineDir, baseline);

        var cmp = new ComparisonEngine(null, baselineDir).CompareAll(masterDir, new[] { Sample("echt", "Anlage_Kopie") })
            .Targets.Single().Objects.ToDictionary(o => o.Name);

        Assert.Equal(BaselineState.PlantChanged, cmp["FB_Motor"].Baseline);
        Assert.Equal(BaselineState.PlantChanged, cmp["FC_ScaleAnalog"].Baseline);
        Assert.Contains(cmp["FB_Motor"].Details, d => d.Contains("lokal angepasst"));

        // Umgekehrt: Kopie als "Master" gegen den alten Stand → Master geändert, Anlage unverändert.
        var reverse = new ComparisonEngine(null, baselineDir).Compare(Sample("echt", "Anlage_Kopie"),
            kopie, masterDir, WithPath(master, kopie.ProjectPath));
        Assert.Equal(BaselineState.MasterChanged, reverse.Objects.Single(o => o.Name == "FB_Motor").Baseline);

        var plan = Plan(masterDir, Sample("echt", "Anlage_Kopie"), new TransferOptions { Names = { "FB_Motor" } }, baselineDir);
        Assert.True(plan.OverwritesLocalChanges);
        Assert.Contains(plan.Items.Single().Warnings, w => w.Contains("lokal angepasst"));
    }

    private static ExportManifest WithPath(ExportManifest m, string projectPath)
    {
        var copy = JsonSerializer.Deserialize<ExportManifest>(JsonSerializer.Serialize(m))!;
        copy.ProjectPath = projectPath;
        return copy;
    }

    [Fact]
    public void Baseline_IsPerProjectPath_NotPerName()
    {
        var a = new ExportManifest { ProjectName = "L1", ProjectPath = @"C:\TIA_Projects\L1\L1.ap20" };
        var b = new ExportManifest { ProjectName = "L1", ProjectPath = @"C:\TIA_Projects\L1_Test\L1.ap20" };
        var same = new ExportManifest { ProjectName = "L1", ProjectPath = @"c:\tia_projects\l1\L1.AP20" };

        Assert.NotEqual(BaselineStore.KeyFor(a), BaselineStore.KeyFor(b));
        Assert.Equal(BaselineStore.KeyFor(a), BaselineStore.KeyFor(same));
        var dir = Directory.CreateTempSubdirectory().FullName;
        Assert.NotEqual(BaselineStore.PathFor(dir, BaselineStore.KeyFor(a)), BaselineStore.PathFor(dir, BaselineStore.KeyFor(b)));
        Assert.StartsWith("l1_", Path.GetFileName(BaselineStore.PathFor(dir, BaselineStore.KeyFor(a))), StringComparison.OrdinalIgnoreCase);
    }

    private static string CopyWithout(string sourceDir, params string[] names)
    {
        var target = Directory.CreateTempSubdirectory().FullName;
        foreach (var file in Directory.GetFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(sourceDir, file);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(target, rel))!);
            File.Copy(file, Path.Combine(target, rel));
        }
        var manifest = ManifestStore.Read(target);
        manifest.ProjectName = "Ohne_" + string.Join("_", names);
        foreach (var plc in manifest.Plcs)
            plc.Objects.RemoveAll(o => names.Contains(o.Name));
        ManifestStore.Write(manifest, target);
        return target;
    }
}
