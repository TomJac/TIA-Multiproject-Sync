using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TiaSync.Core.Model;

public static class ManifestStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static void Write(ExportManifest manifest, string exportDir)
    {
        Directory.CreateDirectory(exportDir);
        File.WriteAllText(Path.Combine(exportDir, ExportManifest.FileName), JsonSerializer.Serialize(manifest, Options));
    }

    public static ExportManifest Read(string exportDir)
    {
        var path = Path.Combine(exportDir, ExportManifest.FileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Kein {ExportManifest.FileName} in '{exportDir}'. Ist das ein Exportordner?", path);
        return JsonSerializer.Deserialize<ExportManifest>(File.ReadAllText(path), Options)
               ?? throw new InvalidDataException($"'{path}' ist leer oder ungültig.");
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
}
