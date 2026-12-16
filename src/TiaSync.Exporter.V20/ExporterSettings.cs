using System;
using System.IO;

namespace TiaSync.Exporter;

internal sealed class ExporterSettings
{
    public string ProjectPath { get; private set; } = "";
    public string OutputDir { get; private set; } = "";
    public bool Compile { get; private set; } = true;
    public bool WithUserInterface { get; private set; }
    public bool GenerateSources { get; private set; } = true;
    public bool Force { get; private set; }

    public static ExporterSettings? Parse(string[] args, out string? error)
    {
        error = null;
        var s = new ExporterSettings();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--project": s.ProjectPath = Next(args, ref i); break;
                case "--out": s.OutputDir = Next(args, ref i); break;
                case "--no-compile": s.Compile = false; break;
                case "--with-ui": s.WithUserInterface = true; break;
                case "--no-sources": s.GenerateSources = false; break;
                case "--force": s.Force = true; break;
                case "-h":
                case "--help":
                    return null;
                default:
                    error = $"Unbekannte Option '{args[i]}'.";
                    return null;
            }
        }

        if (s.ProjectPath.Length == 0) { error = "--project fehlt."; return null; }
        if (s.OutputDir.Length == 0) { error = "--out fehlt."; return null; }
        s.ProjectPath = Path.GetFullPath(s.ProjectPath);
        s.OutputDir = Path.GetFullPath(s.OutputDir);
        if (!File.Exists(s.ProjectPath)) { error = $"Projektdatei nicht gefunden: {s.ProjectPath}"; return null; }
        return s;
    }

    public bool IsArchive =>
        Path.GetExtension(ProjectPath).StartsWith(".zap", StringComparison.OrdinalIgnoreCase);

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"Wert für {args[i]} fehlt.");
        return args[++i];
    }

    public const string Help = @"TiaSync.Exporter.V20 --project <Projekt.ap20 | Archiv.zap20> --out <Exportordner> [Optionen]

Öffnet ein TIA-Portal-V20-Projekt über Openness (ohne Oberfläche), übersetzt die Software
und exportiert Variablentabellen, PLC-Datentypen, Bausteine und Datenbausteine.
Das Projekt wird dabei NICHT gespeichert.

Optionen:
  --no-compile   Software vor dem Export nicht übersetzen
  --no-sources   keine SCL/DB/UDT-Quellen erzeugen, nur SimaticML
  --with-ui      TIA Portal sichtbar starten (zur Fehlersuche)
  --force        Exportordner überschreiben, auch wenn er kein früherer Export ist

Voraussetzungen: TIA Portal V20 mit Openness, Windows-Benutzer in der Gruppe 'Siemens TIA Openness'.
Abweichender Pfad zur Siemens.Engineering.dll: Umgebungsvariable TIASYNC_OPENNESS_DIR.";
}
