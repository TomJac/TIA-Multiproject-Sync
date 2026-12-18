using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using Siemens.Engineering;
using Siemens.Engineering.Compiler;
using Siemens.Engineering.SW;
using Siemens.Engineering.SW.Blocks;
using Siemens.Engineering.SW.ExternalSources;
using Siemens.Engineering.SW.Tags;
using Siemens.Engineering.SW.Types;
using TiaSync.Core.Model;

namespace TiaSync.Exporter;

/// <summary>
/// Öffnet ein Projekt, übersetzt (optional) und exportiert alle relevanten Objekte.
/// Das Projekt wird nie gespeichert.
/// </summary>
internal sealed class ProjectExporter
{
    private const int MaxCompileMessages = 200;
    private readonly ExporterSettings? _settings;
    private readonly bool _generateSources;

    public ProjectExporter(ExporterSettings settings)
    {
        _settings = settings;
        _generateSources = settings.GenerateSources;
    }

    /// <summary>Für die Übernahme: nur Objekt-Export einer bereits geöffneten CPU.</summary>
    public ProjectExporter(bool generateSources) => _generateSources = generateSources;

    /// <summary>Exportiert Variablentabellen, PLC-Datentypen und Bausteine einer CPU nach <paramref name="root"/>.</summary>
    public void ExportPlcObjects(PlcSoftware plc, string root, List<ExportedObject> into)
    {
        ExportTagTables(plc.TagTableGroup, "", root, into);
        ExportTypes(plc, plc.TypeGroup, "", root, into);
        ExportBlocks(plc, plc.BlockGroup, "", root, into);
    }

    public int Run()
    {
        var settings = _settings ?? throw new InvalidOperationException("Keine Exporteinstellungen.");
        PrepareOutputDir(settings);

        var total = Stopwatch.StartNew();
        var manifest = new ExportManifest
        {
            ProjectPath = settings.ProjectPath,
            TiaVersion = "V20",
            ExporterVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "",
            ExportedAtUtc = DateTime.UtcNow,
        };

        Log($"Starte TIA Portal V20 ({(settings.WithUserInterface ? "mit" : "ohne")} Oberfläche) …");
        using var tia = new TiaPortal(settings.WithUserInterface ? TiaPortalMode.WithUserInterface : TiaPortalMode.WithoutUserInterface);

        var sw = Stopwatch.StartNew();
        string? retrieveDir = null;
        Project project;
        if (settings.IsArchive)
        {
            retrieveDir = Path.Combine(Path.GetTempPath(), "TiaSync", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(retrieveDir);
            Log($"Entpacke Archiv nach {retrieveDir} …");
            project = tia.Projects.Retrieve(new FileInfo(settings.ProjectPath), new DirectoryInfo(retrieveDir));
        }
        else
        {
            Log($"Öffne {settings.ProjectPath} …");
            project = tia.Projects.Open(new FileInfo(settings.ProjectPath));
        }
        manifest.ProjectName = project.Name;
        manifest.Timings.OpenMs = sw.ElapsedMilliseconds;
        Log($"Projekt '{project.Name}' geöffnet in {sw.Elapsed.TotalSeconds:F1} s");

        try
        {
            var usedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var plc in PlcFinder.Find(project))
            {
                var plcExport = new PlcExport { Name = plc.Name, Folder = UniqueFolder(Sanitize(plc.Name), usedFolders) };
                Log($"CPU '{plc.Name}'");

                if (settings.Compile)
                {
                    plcExport.Compile = Compile(plc);
                    manifest.Timings.CompileMs += plcExport.Compile.DurationMs;
                }

                sw.Restart();
                var root = Path.Combine(settings.OutputDir, plcExport.Folder);
                ExportPlcObjects(plc, root, plcExport.Objects);
                manifest.Timings.ExportMs += sw.ElapsedMilliseconds;

                var failed = plcExport.Objects.Count(o => o.Error != null);
                Log($"  {plcExport.Objects.Count} Objekte exportiert in {sw.Elapsed.TotalSeconds:F1} s" +
                    (failed > 0 ? $", {failed} mit Fehler" : ""));
                manifest.Plcs.Add(plcExport);
            }

            if (manifest.Plcs.Count == 0)
                Log("Warnung: keine CPU (PLC-Software) im Projekt gefunden.");
        }
        finally
        {
            // Schließen ohne Speichern: das Projekt bleibt unverändert.
            project.Close();
            if (retrieveDir != null)
            {
                try { Directory.Delete(retrieveDir, true); } catch (IOException) { /* bleibt im Temp-Ordner */ }
            }
        }

        manifest.Timings.TotalMs = total.ElapsedMilliseconds;
        ManifestStore.Write(manifest, settings.OutputDir);
        Log($"Fertig in {total.Elapsed.TotalSeconds:F1} s (Öffnen {manifest.Timings.OpenMs / 1000.0:F1} s, " +
            $"Übersetzen {manifest.Timings.CompileMs / 1000.0:F1} s, Export {manifest.Timings.ExportMs / 1000.0:F1} s)");
        Log($"Export: {settings.OutputDir}");
        return 0;
    }

    // ---------- Übersetzen ----------

    internal static CompileSummary Compile(PlcSoftware plc)
    {
        var sw = Stopwatch.StartNew();
        var summary = new CompileSummary();
        var compilable = plc.GetService<ICompilable>();
        if (compilable == null)
        {
            summary.State = "nicht verfügbar";
            return summary;
        }

        Console.Write("  Übersetze Software … ");
        var result = compilable.Compile();
        summary.State = result.State.ToString();
        summary.ErrorCount = result.ErrorCount;
        summary.WarningCount = result.WarningCount;
        CollectMessages(result.Messages, summary.Messages);
        summary.DurationMs = sw.ElapsedMilliseconds;
        Console.WriteLine($"{summary.State}, {summary.ErrorCount} Fehler, {summary.WarningCount} Warnungen ({sw.Elapsed.TotalSeconds:F1} s)");
        return summary;
    }

    private static void CollectMessages(CompilerResultMessageComposition messages, List<string> into)
    {
        foreach (CompilerResultMessage m in messages)
        {
            if (into.Count >= MaxCompileMessages) return;
            var state = m.State.ToString();
            if (!state.Equals("Success", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(m.Description))
                into.Add($"[{state}] {m.Path}: {m.Description}");
            CollectMessages(m.Messages, into);
        }
    }

    // ---------- Variablentabellen ----------

    private void ExportTagTables(PlcTagTableGroup group, string groupPath, string root, List<ExportedObject> into)
    {
        foreach (PlcTagTable table in group.TagTables)
        {
            var o = new ExportedObject { Kind = ObjectKind.TagTable, TypeName = "TagTable", Name = table.Name, GroupPath = groupPath };
            o.ModifiedUtc = Try(() => (DateTime?)((DateTime)table.GetAttribute("ModifiedTimeStamp")).ToUniversalTime());
            var rel = RelPath("Tags", groupPath, table.Name, ".xml");
            Timed(o, () =>
            {
                table.Export(PrepareFile(root, rel), Siemens.Engineering.ExportOptions.WithDefaults);
                o.XmlFile = rel;
            });
            into.Add(o);
        }
        foreach (PlcTagTableUserGroup sub in group.Groups)
            ExportTagTables(sub, Combine(groupPath, sub.Name), root, into);
    }

    // ---------- PLC-Datentypen ----------

    private void ExportTypes(PlcSoftware plc, PlcTypeGroup group, string groupPath, string root, List<ExportedObject> into)
    {
        foreach (PlcType type in group.Types)
        {
            var o = new ExportedObject { Kind = ObjectKind.Udt, TypeName = "UDT", Name = type.Name, GroupPath = groupPath };
            o.IsKnowHowProtected = Try(() => (bool?)type.IsKnowHowProtected);
            o.IsConsistent = Try(() => (bool?)type.IsConsistent);
            o.ModifiedUtc = Try(() => (DateTime?)type.ModifiedDate.ToUniversalTime());
            var rel = RelPath("Types", groupPath, type.Name, "");
            Timed(o, () =>
            {
                type.Export(PrepareFile(root, rel + ".xml"), Siemens.Engineering.ExportOptions.WithDefaults);
                o.XmlFile = rel + ".xml";
            });
            if (o.Error == null && _generateSources && o.IsKnowHowProtected != true)
                GenerateSource(plc, type as IGenerateSource, root, rel + ".udt", o);
            into.Add(o);
        }
        foreach (PlcTypeUserGroup sub in group.Groups)
            ExportTypes(plc, sub, Combine(groupPath, sub.Name), root, into);
    }

    // ---------- Bausteine ----------

    private void ExportBlocks(PlcSoftware plc, PlcBlockGroup group, string groupPath, string root, List<ExportedObject> into)
    {
        foreach (PlcBlock block in group.Blocks)
        {
            var o = new ExportedObject
            {
                Kind = block is DataBlock ? ObjectKind.DataBlock : ObjectKind.Block,
                TypeName = TypeNameOf(block),
                Name = block.Name,
                GroupPath = groupPath,
            };
            o.Number = Try(() => (int?)block.Number);
            o.Language = Try(() => block.ProgrammingLanguage.ToString());
            o.IsKnowHowProtected = Try(() => (bool?)block.IsKnowHowProtected);
            o.IsConsistent = Try(() => (bool?)block.IsConsistent);
            o.ModifiedUtc = Try(() => (DateTime?)block.ModifiedDate.ToUniversalTime());

            var rel = RelPath("Blocks", groupPath, block.Name, "");
            Timed(o, () =>
            {
                block.Export(PrepareFile(root, rel + ".xml"), Siemens.Engineering.ExportOptions.WithDefaults);
                o.XmlFile = rel + ".xml";
            });

            var ext = SourceExtension(block, o.Language);
            if (o.Error == null && _generateSources && ext != null && o.IsKnowHowProtected != true)
                GenerateSource(plc, block as IGenerateSource, root, rel + ext, o);

            into.Add(o);
        }
        foreach (PlcBlockUserGroup sub in group.Groups)
            ExportBlocks(plc, sub, Combine(groupPath, sub.Name), root, into);
    }

    private static string? SourceExtension(PlcBlock block, string? language)
    {
        if (block is InstanceDB) return null; // Instanz-DBs werden über ihren FB verglichen.
        if (block is DataBlock) return ".db";
        return (language ?? "").ToUpperInvariant() switch
        {
            "SCL" => ".scl",
            "STL" => ".awl",
            _ => null, // KOP/FUP/GRAPH: keine Quelle möglich, Vergleich über SimaticML
        };
    }

    private static string TypeNameOf(PlcBlock block) => block switch
    {
        OB => "OB",
        FB => "FB",
        FC => "FC",
        InstanceDB => "InstanceDB",
        ArrayDB => "ArrayDB",
        GlobalDB => "GlobalDB",
        DataBlock => "DB",
        _ => block.GetType().Name,
    };

    private static void GenerateSource(PlcSoftware plc, IGenerateSource? item, string root, string rel, ExportedObject o)
    {
        if (item == null)
        {
            o.SourceError = "Objekt unterstützt keine Quellgenerierung";
            return;
        }
        try
        {
            plc.ExternalSourceGroup.GenerateSource(new[] { item }, PrepareFile(root, rel), GenerateOptions.None);
            o.SourceFile = rel;
        }
        catch (Exception ex)
        {
            o.SourceError = ex.Message;
        }
    }

    // ---------- Hilfsfunktionen ----------

    private static void PrepareOutputDir(ExporterSettings settings)
    {
        var dir = settings.OutputDir;
        if (Directory.Exists(dir) && Directory.EnumerateFileSystemEntries(dir).Any())
        {
            var isOldExport = File.Exists(Path.Combine(dir, ExportManifest.FileName));
            if (!isOldExport && !settings.Force)
                throw new IOException($"Exportordner '{dir}' ist nicht leer und enthält keinen früheren Export. " +
                                      "Anderen Ordner wählen oder --force angeben.");
            foreach (var sub in Directory.GetDirectories(dir)) Directory.Delete(sub, true);
            foreach (var file in Directory.GetFiles(dir)) File.Delete(file);
        }
        Directory.CreateDirectory(dir);
    }

    private static void Timed(ExportedObject o, Action action)
    {
        var sw = Stopwatch.StartNew();
        try { action(); }
        catch (Exception ex) { o.Error = ex.Message; }
        o.ExportMs = sw.ElapsedMilliseconds;
    }

    private static T? Try<T>(Func<T> f)
    {
        try { return f(); }
        catch (Exception) { return default; }
    }

    private static FileInfo PrepareFile(string root, string rel)
    {
        var full = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        if (File.Exists(full)) File.Delete(full);
        return new FileInfo(full);
    }

    private static string RelPath(string area, string groupPath, string name, string ext)
    {
        var parts = new List<string> { area };
        parts.AddRange(groupPath.Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries).Select(Sanitize));
        parts.Add(Sanitize(name) + ext);
        // Immer "/" im Manifest, damit Exporte auch auf anderen Systemen lesbar sind.
        return string.Join("/", parts);
    }

    private static string Combine(string groupPath, string name) => groupPath.Length == 0 ? name : groupPath + "/" + name;

    internal static string Sanitize(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var s = new string(chars).Trim().TrimEnd('.');
        return s.Length == 0 ? "_" : s;
    }

    private static string UniqueFolder(string baseName, HashSet<string> used)
    {
        var name = baseName;
        for (var i = 2; !used.Add(name); i++) name = $"{baseName}_{i}";
        return name;
    }

    private static void Log(string message) => Console.WriteLine(message);
}
