using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiaSync.Exporter;

internal sealed class ApplySettings
{
    public string ProjectPath { get; private set; } = "";
    public string MasterExportDir { get; private set; } = "";
    public bool All { get; private set; }
    public List<string> Names { get; } = new();
    public bool IncludeStartValues { get; private set; }
    public bool IncludeCosmetic { get; private set; } = true;
    public string BackupDir { get; private set; } = @"C:\TiaSync\backup";
    public string BaselineDir { get; private set; } = @"C:\TiaSync\baseline";
    public string? RulesPath { get; private set; }
    public bool DryRun { get; private set; }
    public bool Yes { get; private set; }
    public bool WithUserInterface { get; private set; }

    public static ApplySettings? Parse(string[] args, out string? error)
    {
        error = null;
        var s = new ApplySettings();
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--project": s.ProjectPath = Next(args, ref i); break;
                case "--master-export": s.MasterExportDir = Next(args, ref i); break;
                case "--all": s.All = true; break;
                case "--objects":
                    s.Names.AddRange(Next(args, ref i).Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries).Select(n => n.Trim()));
                    break;
                case "--with-start-values": s.IncludeStartValues = true; break;
                case "--no-cosmetic": s.IncludeCosmetic = false; break;
                case "--backup-dir": s.BackupDir = Next(args, ref i); break;
                case "--baseline-dir": s.BaselineDir = Next(args, ref i); break;
                case "--rules": s.RulesPath = Next(args, ref i); break;
                case "--dry-run": s.DryRun = true; break;
                case "--yes": s.Yes = true; break;
                case "--with-ui": s.WithUserInterface = true; break;
                case "-h":
                case "--help":
                    return null;
                default:
                    error = $"Unbekannte Option '{args[i]}'.";
                    return null;
            }
        }

        if (s.ProjectPath.Length == 0) { error = "--project fehlt."; return null; }
        if (s.MasterExportDir.Length == 0) { error = "--master-export fehlt."; return null; }
        if (!s.All && s.Names.Count == 0) { error = "--all oder --objects angeben."; return null; }
        s.ProjectPath = Path.GetFullPath(s.ProjectPath);
        s.MasterExportDir = Path.GetFullPath(s.MasterExportDir);
        if (!File.Exists(s.ProjectPath)) { error = $"Projektdatei nicht gefunden: {s.ProjectPath}"; return null; }
        if (Path.GetExtension(s.ProjectPath).StartsWith(".zap", StringComparison.OrdinalIgnoreCase))
        { error = "Übernahme nur in ein Projekt (.ap20), nicht in ein Archiv."; return null; }
        return s;
    }

    private static string Next(string[] args, ref int i)
    {
        if (i + 1 >= args.Length) throw new ArgumentException($"Wert für {args[i]} fehlt.");
        return args[++i];
    }

    public const string Help = @"TiaSync.Exporter.V20 apply --project <Anlage.ap20> --master-export <Exportordner Master>
                          (--all | --objects FB_Motor,DB_Parameter) [Optionen]

Übernimmt Objekte aus dem Master in die Anlage:
  1. Projekt öffnen, Sicherung als Archiv in den Backup-Ordner
  2. Anlage frisch exportieren, mit dem Master vergleichen, Übernahmeplan anzeigen
  3. Importieren (Variablentabellen: Adressen der Anlage bleiben; DBs: Startwerte der Anlage bleiben)
  4. Übersetzen. Nur ohne Fehler wird gespeichert, sonst bleibt das Projekt unverändert.
  5. Basislinie und Protokoll schreiben

Optionen:
  --with-start-values   Startwerte von DBs ebenfalls vom Master übernehmen
  --no-cosmetic         bei --all reine Kommentaränderungen nicht übernehmen
  --dry-run             nur Plan anzeigen, nichts ändern (keine Sicherung)
  --yes                 nicht nachfragen, auch wenn lokale Anpassungen überschrieben werden
  --backup-dir <Ordner> Standard C:\TiaSync\backup
  --baseline-dir <Ordner> Standard C:\TiaSync\baseline
  --rules <regeln.json> Vergleichsregeln
  --with-ui             TIA Portal sichtbar starten";
}
