using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.Win32;

namespace TiaSync.Exporter;

/// <summary>
/// Lädt Siemens.Engineering*.dll aus der TIA-Installation. Muss registriert sein, bevor irgendein
/// Openness-Typ angefasst wird (siehe Program.Main).
/// </summary>
internal static class OpennessResolver
{
    private const string OpennessVersion = "20.0";

    public static string? ApiDirectory { get; private set; }

    public static void Register()
    {
        ApiDirectory = FindApiDirectory();
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            var name = new AssemblyName(e.Name).Name;
            if (ApiDirectory == null || !name.StartsWith("Siemens.Engineering", StringComparison.OrdinalIgnoreCase))
                return null;
            var path = Path.Combine(ApiDirectory, name + ".dll");
            return File.Exists(path) ? Assembly.LoadFrom(path) : null;
        };
    }

    private static string? FindApiDirectory()
    {
        var overrideDir = Environment.GetEnvironmentVariable("TIASYNC_OPENNESS_DIR");
        if (!string.IsNullOrEmpty(overrideDir) && File.Exists(Path.Combine(overrideDir, "Siemens.Engineering.dll")))
            return overrideDir;

        try
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var api = hklm.OpenSubKey($@"SOFTWARE\Siemens\Automation\Openness\{OpennessVersion}\PublicAPI");
            if (api != null)
            {
                foreach (var sub in api.GetSubKeyNames().OrderByDescending(n => n, StringComparer.Ordinal))
                {
                    using var key = api.OpenSubKey(sub);
                    if (key?.GetValue("Siemens.Engineering") is string dll && File.Exists(dll))
                        return Path.GetDirectoryName(dll);
                }
            }
        }
        catch (Exception)
        {
            // Registry nicht lesbar: Standardpfade probieren.
        }

        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        foreach (var candidate in new[]
                 {
                     Path.Combine(programFiles, @"Siemens\Automation\Portal V20\PublicAPI\V20\net48"),
                     Path.Combine(programFiles, @"Siemens\Automation\Portal V20\PublicAPI\V20"),
                 })
        {
            if (File.Exists(Path.Combine(candidate, "Siemens.Engineering.dll")))
                return candidate;
        }
        return null;
    }
}
