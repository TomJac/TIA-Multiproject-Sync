using TiaSync.Core.Comparison;

namespace TiaSync.Core.Tests;

/// <summary>Tests auf einem echten Export aus TIA Portal V20 (samples/echt).</summary>
public class RealExportTests
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", "echt", name);

    private static Dictionary<string, ObjectComparison> Run(string target, CompareRules? rules = null) =>
        new ComparisonEngine(rules).CompareAll(Sample("Master"), new[] { Sample(target) })
            .Targets.Single().Objects.ToDictionary(o => o.Name);

    private static bool IsSafety(ObjectComparison o) =>
        o.Name.StartsWith("FOB_RTG") || o.Name.StartsWith("Main_Safety");

    [Fact]
    public void MasterAgainstItself_AllEqualExceptFailsafe()
    {
        var r = Run("Master");
        Assert.All(r.Values.Where(o => !IsSafety(o)), o => Assert.Equal(DiffStatus.Equal, o.Status));
    }

    [Fact]
    public void Kopie_FindsPlantedChanges()
    {
        var r = Run("Anlage_Kopie");
        Assert.Equal(DiffStatus.Different, r["FB_Motor"].Status);
        Assert.Contains(r["FB_Motor"].DiffLines, l => l.StartsWith("+ ") && l.Contains("T#3S"));
        Assert.Equal(DiffStatus.Cosmetic, r["FC_ScaleAnalog"].Status);
        Assert.Equal(1, r.Values.Count(o => o.Status == DiffStatus.Different));
        Assert.Equal(1, r.Values.Count(o => o.Status == DiffStatus.Cosmetic));
    }

    [Fact]
    public void LadBlockAndInstanceDb_ComparedViaXml_IgnoringExportTimestamp()
    {
        var r = Run("Anlage_Kopie");
        Assert.Equal(DiffStatus.Equal, r["Main"].Status);
        Assert.Equal(DiffStatus.Equal, r["DB_Motor_M01"].Status);
    }

    [Fact]
    public void FailsafeBlocks_ExcludedByDefault_NotComparableOtherwise()
    {
        var r = Run("Anlage_Kopie");
        Assert.Equal(DiffStatus.Excluded, r["FOB_RTG1"].Status);
        Assert.Equal(DiffStatus.Excluded, r["Main_Safety_RTG1"].Status);

        var all = Run("Anlage_Kopie", new CompareRules { ExcludeFailsafe = false });
        Assert.Equal(DiffStatus.NotComparable, all["FOB_RTG1"].Status);
        Assert.Equal(DiffStatus.Equal, all["Main_Safety_RTG1"].Status);
    }
}

public class RealExportL1Tests
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", "echt", name);

    [Fact]
    public void L1_ChangesMadeInTia_AreFound()
    {
        var pc = new ComparisonEngine().CompareAll(Sample("Master"), new[] { Sample("L1") }).Targets.Single();
        var r = pc.Objects.ToDictionary(o => o.Name);

        Assert.Equal("PLC_2", pc.TargetPlc);
        Assert.Equal(DiffStatus.Different, r["DB_Parameter"].Status);
        Assert.Contains(r["DB_Parameter"].DiffLines, l => l == "+ abc : Bool;");
        Assert.Equal(DiffStatus.OnlyInTarget, r["a"].Status);
        Assert.Equal(DiffStatus.NotComparable, r["FC_CountBits"].Status);
        Assert.Contains(r["FC_CountBits"].Details, d => d.Contains("inkonsistent"));
        Assert.Contains(pc.Warnings, w => w.Contains("nicht fehlerfrei"));
        Assert.Equal(10, r.Values.Count(o => o.Status == DiffStatus.Equal));
    }
}
