using TiaSync.Core.Batch;

namespace TiaSync.Reporting;

/// <summary>
/// Findet TiaSync.Exporter.V20.exe. Ausdrücklich angegeben (Anlagenliste "Exporter" oder TIASYNC_EXPORTER): so verwenden.
/// Sonst den neuesten Build aus dem Repository in den festen Ordner "ExporterInstallDir" spiegeln und von dort starten,
/// damit TIA die Openness-Freigabe nicht nach jedem Neubau erneut abfragt.
/// </summary>
public static class ExporterLocator
{
    public static string? Find(BatchConfig cfg, bool install, Action<string>? info = null)
    {
        const string exeName = ExporterInstall.ExeName;
        if (!string.IsNullOrWhiteSpace(cfg.Exporter)) return File.Exists(cfg.Full(cfg.Exporter!)) ? cfg.Full(cfg.Exporter!) : null;
        var env = Environment.GetEnvironmentVariable("TIASYNC_EXPORTER");
        if (!string.IsNullOrWhiteSpace(env)) return File.Exists(env) ? Path.GetFullPath(env) : null;

        var built = FindBuilt(exeName);
        var installDir = cfg.Full(cfg.ExporterInstallDir);
        var installed = Path.Combine(installDir, exeName);
        if (built == null) return File.Exists(installed) ? installed : null;
        if (!install) return File.Exists(installed) ? installed : built;

        var r = ExporterInstall.Sync(Path.GetDirectoryName(built)!, installDir);
        if (r.ExeChanged)
            info?.Invoke($"Exporter nach {installDir} kopiert (neue Version). TIA fragt beim nächsten Start einmal nach dem " +
                         "Openness-Zugriff: bitte \"Ja, alle\" wählen, danach bleibt die Freigabe bestehen.");
        else if (r.Copied.Count > 0)
            info?.Invoke($"Exporter-Bibliotheken aktualisiert ({r.Copied.Count} Datei(en)), Openness-Freigabe bleibt gültig.");
        return r.Exe;
    }

    private static string? FindBuilt(string exeName)
    {
        var beside = Path.Combine(AppContext.BaseDirectory, exeName);
        if (File.Exists(beside)) return beside;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var bin = Path.Combine(dir.FullName, "src", "TiaSync.Exporter.V20", "bin");
            if (!Directory.Exists(bin)) continue;
            return Directory.GetFiles(bin, exeName, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }
        return null;
    }

    /// <summary>Ordner des Repositorys (für Vorgaben wie den Ort der anlagen.json), falls die Anwendung aus dem Repository läuft.</summary>
    public static string? RepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "TiaSync.sln"))) return dir.FullName;
        return null;
    }
}
