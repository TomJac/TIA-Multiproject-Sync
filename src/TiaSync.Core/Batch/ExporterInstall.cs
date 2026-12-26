using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace TiaSync.Core.Batch;

/// <summary>
/// Hält eine feste Kopie des Exporters (Standard C:\TiaSync\bin\Exporter.V20).
/// TIA merkt sich die Openness-Freigabe ("Ja, alle") für Pfad, Änderungszeit und Hash der exe.
/// Jeder Neubau im Repository hätte sonst eine neue Abfrage zur Folge. Kopiert wird deshalb nur,
/// was sich inhaltlich geändert hat; die exe behält ihren Pfad und ihre Änderungszeit.
/// </summary>
public static class ExporterInstall
{
    public const string ExeName = "TiaSync.Exporter.V20.exe";

    public sealed class Result
    {
        public string Exe { get; set; } = "";
        public List<string> Copied { get; set; } = new();
        /// <summary>true: die exe selbst wurde ersetzt, TIA fragt einmal neu nach der Freigabe.</summary>
        public bool ExeChanged { get; set; }
    }

    /// <summary>Bringt <paramref name="installDir"/> auf den Stand von <paramref name="buildDir"/>.</summary>
    public static Result Sync(string buildDir, string installDir)
    {
        Directory.CreateDirectory(installDir);
        var result = new Result { Exe = Path.Combine(installDir, ExeName) };
        foreach (var src in Directory.GetFiles(buildDir, "*", SearchOption.AllDirectories))
        {
            var rel = src.Substring(buildDir.Length).TrimStart('\\', '/');
            if (rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) && !rel.StartsWith("TiaSync", StringComparison.OrdinalIgnoreCase)) continue;
            var dst = Path.Combine(installDir, rel);
            if (File.Exists(dst) && SameContent(src, dst)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: true);
            result.Copied.Add(rel);
            if (rel.Equals(ExeName, StringComparison.OrdinalIgnoreCase)) result.ExeChanged = true;
        }
        return result;
    }

    private static bool SameContent(string a, string b)
    {
        var fa = new FileInfo(a); var fb = new FileInfo(b);
        if (fa.Length != fb.Length) return false;
        using var sha = SHA256.Create();
        using var sa = fa.OpenRead();
        using var sb = fb.OpenRead();
        return sha.ComputeHash(sa).SequenceEqual(SHA256.Create().ComputeHash(sb));
    }
}
