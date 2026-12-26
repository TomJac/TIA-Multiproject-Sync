using System;
using System.Linq;
using System.Runtime.CompilerServices;

namespace TiaSync.Exporter;

internal static class Program
{
    private static int Main(string[] args)
    {
        // Muss vor jedem Zugriff auf Siemens.Engineering passieren, deshalb liegt die Arbeit in Run().
        OpennessResolver.Register();
        // Im Batch liest tiasync die Ausgabe als UTF-8 mit (sonst kommen Umlaute verstümmelt in den Protokollen an).
        if (Console.IsOutputRedirected) Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        return Run(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
        if (args.Length > 0 && args[0] == "apply")
            return RunApply(args.Skip(1).ToArray());
        if (args.Length > 0 && args[0] == "export")
            args = args.Skip(1).ToArray();

        ExporterSettings? settings;
        try
        {
            settings = ExporterSettings.Parse(args, out var error);
            if (settings == null)
            {
                if (error != null) Console.Error.WriteLine(error);
                Console.WriteLine(ExporterSettings.Help);
                return error == null ? 0 : 2;
            }
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }

        if (OpennessResolver.ApiDirectory == null)
        {
            Console.Error.WriteLine("Siemens.Engineering.dll (TIA Portal V20 Openness) wurde nicht gefunden. " +
                                    "Ist TIA Portal V20 mit Openness installiert? Sonst TIASYNC_OPENNESS_DIR setzen.");
            return 3;
        }

        return Guarded(() => new ProjectExporter(settings).Run());
    }

    private static int RunApply(string[] args)
    {
        ApplySettings? settings;
        try
        {
            settings = ApplySettings.Parse(args, out var error);
            if (settings == null)
            {
                if (error != null) Console.Error.WriteLine(error);
                Console.WriteLine(ApplySettings.Help);
                return error == null ? 0 : 2;
            }
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        if (OpennessResolver.ApiDirectory == null)
        {
            Console.Error.WriteLine("Siemens.Engineering.dll (TIA Portal V20 Openness) wurde nicht gefunden.");
            return 3;
        }
        return Guarded(() => new ProjectApplier(settings).Run());
    }

    private static int Guarded(Func<int> action)
    {
        try
        {
            return action();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("Fehler: " + ex.Message);
            if (ex.Message.IndexOf("Openness", StringComparison.OrdinalIgnoreCase) >= 0 ||
                ex is UnauthorizedAccessException)
            {
                Console.Error.WriteLine("Hinweis: Ist der Windows-Benutzer in der Gruppe 'Siemens TIA Openness'? " +
                                        "Nach dem Hinzufügen ab- und wieder anmelden.");
            }
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}
