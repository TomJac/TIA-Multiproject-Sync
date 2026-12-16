using TiaSync.Core.Comparison;

namespace TiaSync.Core.Tests;

public class ComparisonEngineTests
{
    private static string Sample(string name) => Path.Combine(AppContext.BaseDirectory, "samples", name);

    private static Dictionary<string, ObjectComparison> Run(string target, CompareRules? rules = null)
    {
        var result = new ComparisonEngine(rules).CompareAll(Sample("Master"), new[] { Sample(target) });
        return result.Targets.Single().Objects.ToDictionary(o => o.Name);
    }

    [Fact]
    public void Anlage01_FindsEachPlantedDifference()
    {
        var r = Run("Anlage_01");
        Assert.Equal(DiffStatus.Cosmetic, r["FB_Motor"].Status);
        Assert.Equal(DiffStatus.Different, r["FC_Logic"].Status);
        Assert.Equal(DiffStatus.StartValuesOnly, r["DB_Parameter"].Status);
        Assert.Equal(DiffStatus.Equal, r["UDT_Motor"].Status);
        Assert.Equal(DiffStatus.Equal, r["Motoren"].Status);
        Assert.Contains(r["Motoren"].Details, d => d.Contains("Adressen ignoriert"));
        Assert.Equal(DiffStatus.MissingInTarget, r["FC_Neu"].Status);
        Assert.Equal(DiffStatus.OnlyInTarget, r["FC_Lokal"].Status);
    }

    [Fact]
    public void Anlage01_DiffShowsChangedLimit()
    {
        var fc = Run("Anlage_01")["FC_Logic"];
        Assert.Contains(fc.DiffLines, l => l.StartsWith("- ") && l.Contains("> 100"));
        Assert.Contains(fc.DiffLines, l => l.StartsWith("+ ") && l.Contains("> 90"));
    }

    [Fact]
    public void Anlage02_TagTableDifferences()
    {
        var tags = Run("Anlage_02")["Motoren"];
        Assert.Equal(DiffStatus.Different, tags.Status);
        Assert.Contains(tags.Details, d => d.Contains("'M1_Stop' fehlt"));
        Assert.Contains(tags.Details, d => d.Contains("'M1_Run': Datentyp Bool -> Int"));
    }

    [Fact]
    public void Anlage02_EverythingElseEqual()
    {
        var r = Run("Anlage_02");
        Assert.All(r.Values.Where(o => o.Name != "Motoren"), o => Assert.Equal(DiffStatus.Equal, o.Status));
    }

    [Fact]
    public void Rules_CommentsNotCosmetic_MakesCommentChangeDifferent()
    {
        var r = Run("Anlage_01", new CompareRules { CommentsAreCosmetic = false });
        Assert.Equal(DiffStatus.Different, r["FB_Motor"].Status);
    }

    [Fact]
    public void Rules_AddressesNotIgnored_MakesTagTableDifferent()
    {
        var r = Run("Anlage_01", new CompareRules { IgnoreTagAddresses = false });
        Assert.Equal(DiffStatus.Different, r["Motoren"].Status);
    }

    [Fact]
    public void Rules_ExcludePattern()
    {
        var r = Run("Anlage_01", new CompareRules { ExcludeNamePatterns = { "FC_*" } });
        Assert.Equal(DiffStatus.Excluded, r["FC_Logic"].Status);
        Assert.Equal(DiffStatus.Excluded, r["FC_Lokal"].Status);
    }

    [Fact]
    public void DifferentPlcNames_ArePairedWhenSingleCpu()
    {
        var pc = new ComparisonEngine().CompareAll(Sample("Master"), new[] { Sample("Anlage_01") }).Targets.Single();
        Assert.Equal("PLC_1", pc.MasterPlc);
        Assert.Equal("Anlage01_CPU", pc.TargetPlc);
        Assert.Empty(pc.Warnings);
    }
}
