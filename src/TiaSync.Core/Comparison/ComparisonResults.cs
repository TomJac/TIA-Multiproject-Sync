using System.Collections.Generic;
using TiaSync.Core.Baseline;
using TiaSync.Core.Model;

namespace TiaSync.Core.Comparison;

public sealed class ObjectComparison
{
    /// <summary>Eindeutiger Schlüssel über alle Projekte, z. B. "Block:fb_motor".</summary>
    public string Key { get; set; } = "";
    public ObjectKind Kind { get; set; }
    public string TypeName { get; set; } = "";
    public string Name { get; set; } = "";
    public string GroupPath { get; set; } = "";
    public DiffStatus Status { get; set; }
    /// <summary>Vergleich mit der Basislinie (zuletzt übernommener Master-Stand), falls vorhanden.</summary>
    public BaselineState Baseline { get; set; }
    /// <summary>Kurze, lesbare Hinweise, z. B. "Variable 'Start': Datentyp Bool -> Int".</summary>
    public List<string> Details { get; set; } = new();
    /// <summary>Geänderte Zeilen ("- Master", "+ Anlage") für den Detailvergleich.</summary>
    public List<string> DiffLines { get; set; } = new();
}

public sealed class ProjectComparison
{
    public string MasterName { get; set; } = "";
    public string TargetName { get; set; } = "";
    public string TargetExportDir { get; set; } = "";
    public string MasterPlc { get; set; } = "";
    public string TargetPlc { get; set; } = "";
    public List<string> Warnings { get; set; } = new();
    public List<ObjectComparison> Objects { get; set; } = new();
}

public sealed class MultiComparison
{
    public string MasterName { get; set; } = "";
    public string MasterExportDir { get; set; } = "";
    public List<ProjectComparison> Targets { get; set; } = new();
}
