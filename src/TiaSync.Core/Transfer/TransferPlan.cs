using System.Collections.Generic;
using TiaSync.Core.Baseline;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;

namespace TiaSync.Core.Transfer;

public enum TransferMethod
{
    /// <summary>SimaticML des Masters unverändert importieren.</summary>
    ImportXml,
    /// <summary>Master-DB importieren, Startwerte der Anlage beibehalten.</summary>
    ImportDbKeepStartValues,
    /// <summary>Master-Variablentabelle importieren, Adressen und Zusatzvariablen der Anlage beibehalten.</summary>
    ImportTagTableMerged,
}

public sealed class TransferItem
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public ObjectKind Kind { get; set; }
    public string TypeName { get; set; } = "";
    /// <summary>Ordner im Projektbaum der Anlage, in den importiert wird.</summary>
    public string TargetGroupPath { get; set; } = "";
    public bool ExistsInPlant { get; set; }
    public DiffStatus Status { get; set; }
    public BaselineState Baseline { get; set; }
    public TransferMethod Method { get; set; }
    /// <summary>Master-SimaticML (absolut).</summary>
    public string MasterXmlPath { get; set; } = "";
    /// <summary>SimaticML der Anlage (absolut), für Zusammenführungen.</summary>
    public string? PlantXmlPath { get; set; }
    /// <summary>Warum dieses Objekt im Plan ist (Auswahl, Abhängigkeit, alles).</summary>
    public string Reason { get; set; } = "";
    public List<string> Warnings { get; set; } = new();
}

public sealed class SkippedItem
{
    public string Name { get; set; } = "";
    public string Reason { get; set; } = "";
}

public sealed class TransferPlan
{
    public string MasterProject { get; set; } = "";
    public string PlantProject { get; set; } = "";
    public List<TransferItem> Items { get; set; } = new();
    public List<SkippedItem> Skipped { get; set; } = new();
    public List<string> Warnings { get; set; } = new();

    /// <summary>Gibt es Objekte, die in der Anlage seit der letzten Übernahme lokal geändert wurden?</summary>
    public bool OverwritesLocalChanges => Items.Exists(i => i.Baseline is BaselineState.PlantChanged or BaselineState.BothChanged);
}

public sealed class TransferOptions
{
    /// <summary>Alle Objekte mit Unterschied übernehmen (abweichend, fehlt, kosmetisch).</summary>
    public bool All { get; set; }
    /// <summary>Ausgewählte Objekte nach Name.</summary>
    public List<string> Names { get; set; } = new();
    /// <summary>Startwerte von Datenbausteinen ebenfalls vom Master übernehmen.</summary>
    public bool IncludeStartValues { get; set; }
    /// <summary>Bei "alles": auch rein kosmetische Unterschiede (Kommentare) übernehmen.</summary>
    public bool IncludeCosmetic { get; set; } = true;
    /// <summary>Objekte, die ein übernommenes Objekt braucht und die in der Anlage fehlen, automatisch mitnehmen.</summary>
    public bool AddMissingDependencies { get; set; } = true;
}
