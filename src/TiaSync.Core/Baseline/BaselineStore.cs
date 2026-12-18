using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaSync.Core.Model;

namespace TiaSync.Core.Baseline;

/// <summary>
/// Basislinie einer Anlage: welcher Master-Stand (Fingerabdruck) wurde je Objekt zuletzt übernommen.
/// Eine JSON-Datei pro Anlage im Basislinien-Ordner.
/// </summary>
public sealed class PlantBaseline
{
    /// <summary>Schlüssel der Anlage: normalisierter Projektpfad (siehe <see cref="BaselineStore.KeyFor"/>).</summary>
    public string PlantProject { get; set; } = "";
    public Dictionary<string, BaselineEntry> Entries { get; set; } = new(StringComparer.Ordinal);
}

public sealed class BaselineEntry
{
    public string Name { get; set; } = "";
    public string MasterFingerprint { get; set; } = "";
    public string MasterProject { get; set; } = "";
    public DateTime AppliedAtUtc { get; set; }
}

public enum BaselineState
{
    /// <summary>Keine Basislinie für dieses Objekt (noch nie übernommen).</summary>
    Unknown,
    /// <summary>Anlage entspricht der Basislinie, nur der Master ist neuer: gefahrlos übernehmbar.</summary>
    MasterChanged,
    /// <summary>Master entspricht der Basislinie, die Anlage wurde lokal angepasst.</summary>
    PlantChanged,
    /// <summary>Master und Anlage haben sich seit der letzten Übernahme beide geändert.</summary>
    BothChanged,
    /// <summary>Beide entsprechen der Basislinie.</summary>
    InSync,
}

public static class BaselineStore
{
    /// <summary>
    /// Die Basislinie hängt am Projektpfad, nicht am Namen: zwei Projekte namens "L1" an verschiedenen Orten
    /// (z. B. Original und Testkopie) haben getrennte Basislinien.
    /// </summary>
    public static string KeyFor(ExportManifest plant)
    {
        if (string.IsNullOrWhiteSpace(plant.ProjectPath)) return plant.ProjectName;
        return plant.ProjectPath.Trim().Replace('\\', '/').ToLowerInvariant();
    }

    public static string PathFor(string baselineDir, string plantKey)
    {
        var readable = plantKey.Contains("/")
            ? Path.GetFileNameWithoutExtension(plantKey.Substring(plantKey.LastIndexOf('/') + 1))
            : plantKey;
        return Path.Combine(baselineDir, $"{Sanitize(readable)}_{ShortHash(plantKey)}.json");
    }

    public static PlantBaseline Load(string baselineDir, string plantKey)
    {
        var path = PathFor(baselineDir, plantKey);
        if (!File.Exists(path)) return new PlantBaseline { PlantProject = plantKey };
        return ManifestStore.Deserialize<PlantBaseline>(File.ReadAllText(path)) ?? new PlantBaseline { PlantProject = plantKey };
    }

    public static void Save(string baselineDir, PlantBaseline baseline)
    {
        Directory.CreateDirectory(baselineDir);
        // Dictionary nach dem Laden wieder mit Ordinal-Vergleich, Reihenfolge stabil für Diffs.
        baseline.Entries = baseline.Entries.OrderBy(e => e.Key, StringComparer.Ordinal)
            .ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal);
        File.WriteAllText(PathFor(baselineDir, baseline.PlantProject), ManifestStore.Serialize(baseline));
    }

    public static BaselineState Evaluate(string? baseline, string? master, string? plant)
    {
        if (baseline == null || master == null) return BaselineState.Unknown;
        var masterSame = master == baseline;
        var plantSame = plant == baseline;
        return (masterSame, plantSame) switch
        {
            (true, true) => BaselineState.InSync,
            (false, true) => BaselineState.MasterChanged,
            (true, false) => BaselineState.PlantChanged,
            _ => BaselineState.BothChanged,
        };
    }

    public static string German(this BaselineState s) => s switch
    {
        BaselineState.MasterChanged => "Master geändert",
        BaselineState.PlantChanged => "Anlage lokal angepasst",
        BaselineState.BothChanged => "Konflikt: beide geändert",
        BaselineState.InSync => "wie Basislinie",
        _ => "",
    };

    private static string ShortHash(string text)
    {
        using var sha = System.Security.Cryptography.SHA256.Create();
        var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text));
        return BitConverter.ToString(bytes, 0, 4).Replace("-", "").ToLowerInvariant();
    }

    private static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
    }
}
