using TiaSync.Core.Comparison;

namespace TiaSync.Core.Tests;

public class SclSourceNormalizerTests
{
    [Fact]
    public void EmptyDb_NonRetainLine_IsIgnored_ButNotInDbWithVariables()
    {
        var o = new SclSourceNormalizer.Options();
        const string master = "DATA_BLOCK \"DB_Parameter\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 1.0\nBEGIN\nEND_DATA_BLOCK\n";
        const string plant = "DATA_BLOCK \"DB_Parameter\"\n{ S7_Optimized_Access := 'TRUE' }\nVERSION : 1.0\nNON_RETAIN\nBEGIN\nEND_DATA_BLOCK\n";
        Assert.Equal(SclSourceNormalizer.Normalize(master, o), SclSourceNormalizer.Normalize(plant, o));

        const string withVar = "DATA_BLOCK \"D\"\nNON_RETAIN\n   VAR\n      x : Bool;\n   END_VAR\nBEGIN\nEND_DATA_BLOCK\n";
        Assert.Contains("NON_RETAIN", SclSourceNormalizer.Normalize(withVar, o));
    }

    [Fact]
    public void RemoveComments_KeepsStringsAndQuotedNames()
    {
        var src = "#a := 'x // kein Kommentar'; // Kommentar\n\"DB//1\".b := 1; (* Block\nkommentar *) #c := 2;";
        var result = SclSourceNormalizer.RemoveComments(src);
        Assert.Contains("'x // kein Kommentar'", result);
        Assert.Contains("\"DB//1\".b := 1;", result);
        Assert.DoesNotContain("Kommentar\n", result.Replace("kein Kommentar", ""));
        Assert.DoesNotContain("Block", result);
        Assert.Contains("#c := 2;", result);
    }

    [Theory]
    [InlineData("      speed : Int := 1500;   ", "      speed : Int;")]
    [InlineData("speed { S7_SetPoint := 'True'} : Int := 5;", "speed { S7_SetPoint := 'True'} : Int;")]
    [InlineData("ramp : Time := T#2S;", "ramp : Time;")]
    [InlineData("#run := #start;", "#run := #start;")]
    [InlineData("{ S7_Optimized_Access := 'TRUE' }", "{ S7_Optimized_Access := 'TRUE' }")]
    public void RemoveDeclarationStartValue(string input, string expected)
    {
        Assert.Equal(expected, SclSourceNormalizer.RemoveDeclarationStartValue(input));
    }

    [Fact]
    public void Normalize_IgnoresWhitespaceAndVersion()
    {
        var a = "FUNCTION \"F\" : Void\nVERSION : 0.1\nBEGIN\n\t#x := 1;\nEND_FUNCTION\n";
        var b = "FUNCTION \"F\" : Void\r\nVERSION : 0.2\r\n\r\nBEGIN\r\n    #x   :=  1;\r\nEND_FUNCTION";
        var opts = new SclSourceNormalizer.Options();
        Assert.Equal(SclSourceNormalizer.Normalize(a, opts), SclSourceNormalizer.Normalize(b, opts));
    }

    [Fact]
    public void Normalize_StripStartValues_RemovesDbBeginSection()
    {
        var db = "DATA_BLOCK \"D\"\nVAR\n x : Int := 1;\nEND_VAR\nBEGIN\n x := 7;\nEND_DATA_BLOCK";
        var lines = SclSourceNormalizer.Normalize(db, new SclSourceNormalizer.Options { StripStartValues = true });
        Assert.Equal(new[] { "DATA_BLOCK \"D\"", "VAR", "x : Int;", "END_VAR", "BEGIN", "END_DATA_BLOCK" }, lines);
    }
}
