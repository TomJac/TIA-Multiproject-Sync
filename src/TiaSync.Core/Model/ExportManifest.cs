using System;
using System.Collections.Generic;

namespace TiaSync.Core.Model;

/// <summary>
/// Inhaltsverzeichnis eines Exports: wird vom Exporter als manifest.json in den Exportordner geschrieben
/// und vom Vergleich wieder gelesen. Pfade sind relativ zum Exportordner.
/// </summary>
public sealed class ExportManifest
{
    public const string FileName = "manifest.json";
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; set; } = CurrentFormatVersion;
    public string ProjectPath { get; set; } = "";
    public string ProjectName { get; set; } = "";
    public string TiaVersion { get; set; } = "";
    public string ExporterVersion { get; set; } = "";
    public DateTime ExportedAtUtc { get; set; }
    public List<PlcExport> Plcs { get; set; } = new();
    public ExportTimings Timings { get; set; } = new();
}

public sealed class PlcExport
{
    /// <summary>Name der PLC-Software (CPU). Gerätenamen dürfen sich zwischen Anlagen unterscheiden.</summary>
    public string Name { get; set; } = "";
    /// <summary>Unterordner im Exportordner für diese CPU.</summary>
    public string Folder { get; set; } = "";
    public CompileSummary? Compile { get; set; }
    public List<ExportedObject> Objects { get; set; } = new();
}

public sealed class ExportedObject
{
    public ObjectKind Kind { get; set; }
    public string Name { get; set; } = "";
    /// <summary>Ordnerpfad im TIA-Projektbaum, z. B. "Antriebe/Foerderband". Leer = Wurzel.</summary>
    public string GroupPath { get; set; } = "";
    /// <summary>OB, FB, FC, GlobalDB, InstanceDB, ArrayDB, UDT, TagTable.</summary>
    public string TypeName { get; set; } = "";
    public int? Number { get; set; }
    public string? Language { get; set; }
    public bool? IsConsistent { get; set; }
    public bool? IsKnowHowProtected { get; set; }
    public DateTime? ModifiedUtc { get; set; }
    /// <summary>SimaticML-Datei (relativ zum CPU-Ordner).</summary>
    public string? XmlFile { get; set; }
    /// <summary>Generierte Quelle (.scl, .db, .udt), falls TIA sie erzeugen konnte.</summary>
    public string? SourceFile { get; set; }
    /// <summary>Fehlertext, wenn der Export dieses Objekts fehlgeschlagen ist.</summary>
    public string? Error { get; set; }
    /// <summary>Hinweis, wenn TIA keine Quelle erzeugen konnte (Vergleich fällt dann auf SimaticML zurück).</summary>
    public string? SourceError { get; set; }
    public long ExportMs { get; set; }
}

public enum ObjectKind
{
    Block,
    DataBlock,
    Udt,
    TagTable,
}

public sealed class CompileSummary
{
    public string State { get; set; } = "";
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public List<string> Messages { get; set; } = new();
    public long DurationMs { get; set; }
}

public sealed class ExportTimings
{
    public long OpenMs { get; set; }
    public long CompileMs { get; set; }
    public long ExportMs { get; set; }
    public long TotalMs { get; set; }
}
