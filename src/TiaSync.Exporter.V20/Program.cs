using System;
using System.Runtime.CompilerServices;

namespace TiaSync.Exporter;

internal static class Program
{
    private static int Main(string[] args)
    {
        // Muss vor jedem Zugriff auf Siemens.Engineering passieren, deshalb liegt die Arbeit in Run().
        OpennessResolver.Register();
        return Run(args);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(string[] args)
    {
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

        try
        {
            return new ProjectExporter(settings).Run();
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
