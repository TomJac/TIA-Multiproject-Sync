using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using TiaSync.Core.Model;

namespace TiaSync.Core.Batch;

/// <summary>
/// Merkt sich, aus welchem Projektstand ein Export stammt. Ist das Projekt seitdem nicht
/// gespeichert worden, wird der vorhandene Export wiederverwendet (spart rund 4 Minuten je Projekt).
/// </summary>
public static class ExportCache
{
    public const string StampFile = "tiasync-stand.json";

    /// <summary>Ordner im Projektverzeichnis, die TIA auch ohne Speichern ändert und die deshalb nicht zählen.</summary>
    /// <remarks>AdditionalFiles/PLCM schreibt TIA V20 beim Öffnen (auf dem PG beobachtet am 26.12.2026).</remarks>
    private static readonly string[] IgnoredFolders = { "Logs", "TMP", "Temp", "IM", "UserFiles", "AdditionalFiles/PLCM" };

    public sealed class Stamp
    {
        public string Project { get; set; } = "";
        public long ProjectFileSize { get; set; }
        public DateTime ProjectFileUtc { get; set; }
        public DateTime NewestFileUtc { get; set; }
        public string NewestFile { get; set; } = "";
        /// <summary>Kennung des Exporters (Datum der exe); neuer Exporter = neuer Export.</summary>
        public string Exporter { get; set; } = "";
        public string Hash { get; set; } = "";
    }

    /// <summary>Ermittelt den aktuellen Stand eines Projekts aus Dateigröße und Änderungszeiten.</summary>
    public static Stamp Compute(string projectPath, string exporterId)
    {
        var file = new FileInfo(projectPath);
        var stamp = new Stamp
        {
            Project = file.FullName,
            ProjectFileSize = file.Exists ? file.Length : -1,
            ProjectFileUtc = file.Exists ? file.LastWriteTimeUtc : DateTime.MinValue,
            Exporter = exporterId,
        };

        var dir = file.Directory;
        if (dir != null && dir.Exists && !IsArchive(projectPath))
        {
            var newest = dir.EnumerateFiles("*", SearchOption.AllDirectories)
                .Where(f => !IsIgnored(dir.FullName, f.FullName))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .FirstOrDefault();
            if (newest != null)
            {
                stamp.NewestFileUtc = newest.LastWriteTimeUtc;
                stamp.NewestFile = newest.FullName.Substring(dir.FullName.Length).TrimStart('\\', '/');
            }
        }

        var text = $"{stamp.Project.ToLowerInvariant()}|{stamp.ProjectFileSize}|{stamp.ProjectFileUtc.Ticks}|{stamp.NewestFileUtc.Ticks}|{stamp.NewestFile.ToLowerInvariant()}|{exporterId}";
        using var sha = SHA256.Create();
        stamp.Hash = string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Take(8).Select(b => b.ToString("x2")));
        return stamp;
    }

    /// <summary>true, wenn im Exportordner ein vollständiger Export zu genau diesem Stand liegt.</summary>
    public static bool IsUpToDate(string exportDir, Stamp current, out string reason)
    {
        var manifest = Path.Combine(exportDir, ExportManifest.FileName);
        var stampPath = Path.Combine(exportDir, StampFile);
        if (!File.Exists(manifest)) { reason = "noch kein Export"; return false; }
        if (!File.Exists(stampPath)) { reason = "Export ohne Standvermerk"; return false; }
        Stamp? old;
        try { old = ManifestStore.Deserialize<Stamp>(File.ReadAllText(stampPath)); }
        catch (Exception) { old = null; }
        if (old == null) { reason = "Standvermerk unlesbar"; return false; }
        if (old.Hash == current.Hash) { reason = "unverändert seit letztem Export"; return true; }
        reason = old.Exporter != current.Exporter ? "Exporter wurde aktualisiert" : "Projekt wurde seitdem gespeichert";
        return false;
    }

    public static void Write(string exportDir, Stamp stamp) =>
        File.WriteAllText(Path.Combine(exportDir, StampFile), ManifestStore.Serialize(stamp));

    public static void Invalidate(string exportDir)
    {
        var p = Path.Combine(exportDir, StampFile);
        if (File.Exists(p)) File.Delete(p);
    }

    private static bool IsArchive(string path) =>
        Path.GetExtension(path).StartsWith(".zap", StringComparison.OrdinalIgnoreCase);

    private static bool IsIgnored(string root, string file)
    {
        var rel = file.Substring(root.Length).TrimStart('\\', '/').Replace('\\', '/');
        return IgnoredFolders.Any(f => rel.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase));
    }
}
