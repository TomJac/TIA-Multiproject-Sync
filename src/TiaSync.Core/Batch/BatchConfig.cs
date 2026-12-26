using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaSync.Core.Model;

namespace TiaSync.Core.Batch;

/// <summary>Eine Anlage in der Anlagenliste.</summary>
public sealed class PlantEntry
{
    /// <summary>Kurzname, wird als Ordnername für den Export und im Bericht verwendet.</summary>
    public string Name { get; set; } = "";
    /// <summary>Pfad zur Projektdatei (.ap20).</summary>
    public string Project { get; set; } = "";
    /// <summary>false: Anlage bleibt in der Liste, wird aber übersprungen.</summary>
    public bool Enabled { get; set; } = true;
}

/// <summary>Anlagenliste (anlagen.json): Master, alle Anlagen und die Ablageorte.</summary>
public sealed class BatchConfig
{
    public const int RecommendedMaxPlants = 20;

    public string Master { get; set; } = "";
    public List<PlantEntry> Plants { get; set; } = new();
    public string ExportRoot { get; set; } = @"C:\TiaSync\export";
    public string ReportDir { get; set; } = @"C:\TiaSync\berichte";
    public string BackupDir { get; set; } = @"C:\TiaSync\backup";
    public string BaselineDir { get; set; } = @"C:\TiaSync\baseline";
    public string? Rules { get; set; }
    /// <summary>Wie viele TIA-Portal-Instanzen gleichzeitig laufen dürfen.</summary>
    public int Parallel { get; set; } = 3;
    /// <summary>Pfad zu TiaSync.Exporter.V20.exe. Leer: wird neben tiasync bzw. im Repository gesucht.</summary>
    public string? Exporter { get; set; }
    /// <summary>Feste Kopie des Exporters, damit die Openness-Freigabe in TIA bestehen bleibt.</summary>
    public string ExporterInstallDir { get; set; } = @"C:\TiaSync\bin\Exporter.V20";

    /// <summary>Ordner, in dem relative Pfade aufgelöst werden (Ordner der anlagen.json).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string BaseDir { get; set; } = "";

    public const string MasterFolderName = "_Master";

    [System.Text.Json.Serialization.JsonIgnore]
    public string MasterExportDir => Path.Combine(Full(ExportRoot), MasterFolderName);
    public string ExportDirFor(PlantEntry p) => Path.Combine(Full(ExportRoot), SafeFolder(p.Name));
    [System.Text.Json.Serialization.JsonIgnore]
    public string LogDir => Path.Combine(Full(ExportRoot), "_protokolle");

    public string Full(string path) =>
        string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(BaseDir, path));

    public IEnumerable<PlantEntry> ActivePlants(IReadOnlyCollection<string>? only = null) =>
        Plants.Where(p => p.Enabled && (only == null || only.Count == 0 || only.Contains(p.Name, StringComparer.OrdinalIgnoreCase)));

    /// <summary>
    /// Sperre gegen zwei gleichzeitige Läufe (zweimal dasselbe Projekt öffnen geht in TIA schief).
    /// Liefert null und die Beschreibung des anderen Laufs, wenn schon einer läuft.
    /// </summary>
    public IDisposable? TryLock(out string? holder)
    {
        var dir = Full(ExportRoot);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "tiasync.lock");
        var info = Path.Combine(dir, "tiasync.lock.txt");
        try
        {
            var fs = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            File.WriteAllText(info, $"{Environment.MachineName} {Environment.UserName}, gestartet {DateTime.Now:dd.MM. HH:mm:ss}");
            holder = null;
            return fs;
        }
        catch (IOException)
        {
            try { holder = File.ReadAllText(info); } catch (IOException) { holder = "unbekannt"; }
            return null;
        }
    }

    public static BatchConfig Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new FileNotFoundException($"Anlagenliste nicht gefunden: {full}", full);
        var cfg = ManifestStore.Deserialize<BatchConfig>(File.ReadAllText(full))
                  ?? throw new InvalidDataException($"'{full}' ist leer oder ungültig.");
        cfg.BaseDir = Path.GetDirectoryName(full) ?? "";
        return cfg;
    }

    public void Save(string path) => File.WriteAllText(path, ManifestStore.Serialize(this));

    /// <summary>Prüft die Liste. Fehler verhindern den Lauf, Hinweise nicht.</summary>
    public (List<string> Errors, List<string> Warnings) Validate(bool checkFiles = true)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        if (string.IsNullOrWhiteSpace(Master)) errors.Add("\"Master\" fehlt.");
        else if (checkFiles && !File.Exists(Full(Master))) errors.Add($"Master-Projekt nicht gefunden: {Full(Master)}");

        if (Plants.Count == 0) errors.Add("Keine Anlage in \"Plants\".");
        foreach (var p in Plants)
        {
            if (string.IsNullOrWhiteSpace(p.Name)) errors.Add($"Anlage ohne Namen ({p.Project}).");
            if (string.IsNullOrWhiteSpace(p.Project)) { errors.Add($"Anlage '{p.Name}': \"Project\" fehlt."); continue; }
            if (!string.IsNullOrWhiteSpace(Master) && SamePath(Full(p.Project), Full(Master)))
                errors.Add($"Anlage '{p.Name}' ist das Master-Projekt.");
            if (checkFiles && p.Enabled && !File.Exists(Full(p.Project)))
                errors.Add($"Anlage '{p.Name}': Projekt nicht gefunden: {Full(p.Project)}");
            if (Path.GetExtension(p.Project).StartsWith(".zap", StringComparison.OrdinalIgnoreCase))
                warnings.Add($"Anlage '{p.Name}' ist ein Archiv. Vergleichen geht, Übernehmen nicht.");
        }
        foreach (var g in Plants.Where(p => p.Name.Length > 0).GroupBy(p => SafeFolder(p.Name), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Anlagenname doppelt: {string.Join(", ", g.Select(p => p.Name))}");
        foreach (var g in Plants.Where(p => p.Project.Length > 0).GroupBy(p => Full(p.Project), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            errors.Add($"Projekt mehrfach eingetragen: {g.Key} ({string.Join(", ", g.Select(p => p.Name))})");
        if (string.Equals(SafeFolder(MasterFolderName), MasterFolderName, StringComparison.Ordinal) &&
            Plants.Any(p => p.Name.Equals(MasterFolderName, StringComparison.OrdinalIgnoreCase)))
            errors.Add($"Der Name '{MasterFolderName}' ist für den Master reserviert.");

        var active = Plants.Count(p => p.Enabled);
        if (active > RecommendedMaxPlants) warnings.Add($"{active} Anlagen aktiv; getestet ist das Werkzeug für bis zu {RecommendedMaxPlants}.");
        if (Parallel < 1) errors.Add("\"Parallel\" muss mindestens 1 sein.");
        else if (Parallel > 6) warnings.Add($"{Parallel} TIA-Instanzen gleichzeitig brauchen viel Arbeitsspeicher (grob 3–5 GB je Instanz).");
        return (errors, warnings);
    }

    /// <summary>Sucht Projektdateien (*.ap20) bis zwei Ebenen unter <paramref name="folder"/>.</summary>
    public static List<string> FindProjects(string folder)
    {
        var result = new List<string>();
        folder = Path.GetFullPath(folder);
        if (!Directory.Exists(folder)) return result;
        void Scan(string dir, int depth)
        {
            try
            {
                result.AddRange(Directory.GetFiles(dir, "*.ap*").Where(f => IsProjectFile(f)));
                if (depth < 2)
                    // Ordner mit "_" am Anfang (z. B. _Sicherung_…) sind keine Anlagen.
                    foreach (var sub in Directory.GetDirectories(dir).Where(d => !Path.GetFileName(d).StartsWith("_")))
                        Scan(sub, depth + 1);
            }
            catch (UnauthorizedAccessException) { /* Ordner ohne Zugriff überspringen */ }
        }
        Scan(folder, 0);
        return result.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsProjectFile(string f)
    {
        var ext = Path.GetExtension(f);
        return ext.Length == 5 && ext.StartsWith(".ap", StringComparison.OrdinalIgnoreCase) && char.IsDigit(ext[3]) && char.IsDigit(ext[4]);
    }

    public static string SafeFolder(string name)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }).ToArray();
        var chars = name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        return new string(chars);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.Replace('\\', '/'), b.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
