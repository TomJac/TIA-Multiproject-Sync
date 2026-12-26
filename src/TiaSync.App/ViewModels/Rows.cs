using System.Collections.ObjectModel;
using Avalonia.Media;
using TiaSync.Core.Batch;
using TiaSync.Core.Baseline;
using TiaSync.Core.Comparison;

namespace TiaSync.App.ViewModels;

/// <summary>Eine Zeile der Anlagenliste.</summary>
public sealed class PlantRow : ObservableObject
{
    private bool _enabled = true;
    private string _name = "";
    private string _project = "";
    private string _state = "";

    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    public string Name { get => _name; set => Set(ref _name, value); }
    public string Project { get => _project; set => Set(ref _project, value); }
    /// <summary>Kurzinfo, z. B. "Export aktuell" oder "neu exportieren".</summary>
    public string State { get => _state; set => Set(ref _state, value); }

    public PlantEntry ToEntry() => new() { Name = Name.Trim(), Project = Project.Trim(), Enabled = Enabled };
    public static PlantRow From(PlantEntry e) => new() { Name = e.Name, Project = e.Project, Enabled = e.Enabled };
}

/// <summary>Spaltenkopf der Matrix: eine verglichene Anlage.</summary>
public sealed class PlantColumn : ObservableObject
{
    public string Name { get; init; } = "";
    public int Attention { get; init; }
    public string AttentionText => Attention == 0 ? "alles gleich" : $"{Attention} offen";
    public IBrush AttentionBrush => Brush(Attention == 0 ? DiffStatus.Equal : DiffStatus.Different);
    public string Warnings { get; init; } = "";
    /// <summary>Zellen dieser Spalte (alle Objekte, auch ausgefilterte).</summary>
    public List<MatrixCell> Cells { get; } = new();
    public bool CanSelect => Cells.Any(c => c.CanSelect);

    /// <summary>Alle übernehmbaren Objekte dieser Anlage an- oder abwählen. null: teilweise ausgewählt.</summary>
    public bool? Apply
    {
        get => Tri(Cells);
        set { var v = value == true; foreach (var c in Cells.Where(c => c.CanSelect)) c.Selected = v; }
    }

    internal void Changed() => Raise(nameof(Apply));

    internal static bool? Tri(IEnumerable<MatrixCell> cells)
    {
        var selectable = cells.Where(c => c.CanSelect).ToList();
        if (selectable.Count == 0) return false;
        var n = selectable.Count(c => c.Selected);
        return n == 0 ? false : n == selectable.Count ? true : null;
    }

    internal static IBrush Brush(DiffStatus s) => new SolidColorBrush(Color.Parse(s.ColorHex()));
}

/// <summary>Eine Zelle der Matrix: Status eines Objekts in einer Anlage, einzeln zur Übernahme wählbar.</summary>
public sealed class MatrixCell : ObservableObject
{
    private bool _isSelected;
    private bool _selected;
    public string Plant { get; init; } = "";
    public MatrixRow Row { get; init; } = null!;
    public PlantColumn Column { get; init; } = null!;
    public ObjectComparison? Result { get; init; }
    public string Text => Result == null ? "–" : Result.Status.German() + BaselineMark;
    public IBrush Background => Result == null ? Brushes.Transparent : PlantColumn.Brush(Result.Status);
    public string Tip => Result == null
        ? "in dieser Anlage nicht verglichen"
        : string.Join("\n", new[] { $"{Row.Name} in {Plant}: {Result.Status.German()}", BaselineText }
            .Concat(Result.Details.Take(8)).Where(t => t.Length > 0));
    /// <summary>Im Detailbereich angezeigt.</summary>
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value)) Raise(nameof(BorderBrush)); } }
    public IBrush BorderBrush => IsSelected ? Brushes.Black : Brushes.Transparent;

    /// <summary>Lässt sich dieses Objekt in diese Anlage übernehmen?</summary>
    public bool CanSelect => Result != null && Result.Status is DiffStatus.Different or DiffStatus.MissingInTarget
        or DiffStatus.Cosmetic or DiffStatus.StartValuesOnly;

    /// <summary>Zur Übernahme ausgewählt.</summary>
    public bool Selected
    {
        get => _selected;
        set
        {
            if (!CanSelect) value = false;
            if (!Set(ref _selected, value)) return;
            Row?.Changed();
            Column?.Changed();
            SelectionChanged?.Invoke();
        }
    }

    public string SelectTip => CanSelect
        ? $"{Row.Name} in {Plant} übernehmen"
        : Result?.Status == DiffStatus.OnlyInTarget ? "nur in der Anlage: wird nie übernommen und nie gelöscht"
        : Result?.Status == DiffStatus.NotComparable ? "nicht vergleichbar: bitte in TIA prüfen"
        : "nichts zu übernehmen";

    internal Action? SelectionChanged { get; set; }

    private string BaselineMark => Result?.Baseline is BaselineState.PlantChanged or BaselineState.BothChanged ? " ⚠" : "";
    private string BaselineText => Result == null || Result.Baseline is BaselineState.Unknown or BaselineState.InSync
        ? "" : "Basislinie: " + Result.Baseline.German();
}

/// <summary>Eine Zeile der Matrix: ein Objekt über alle Anlagen.</summary>
public sealed class MatrixRow : ObservableObject
{
    public string Key { get; init; } = "";
    public string Kind { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string Name { get; init; } = "";
    public string GroupPath { get; init; } = "";
    public ObservableCollection<MatrixCell> Cells { get; } = new();

    /// <summary>In allen Anlagen an- oder abwählen. null: teilweise ausgewählt.</summary>
    public bool? Selected
    {
        get => PlantColumn.Tri(Cells);
        set { var v = value == true; foreach (var c in Cells.Where(c => c.CanSelect)) c.Selected = v; }
    }

    internal void Changed() => Raise(nameof(Selected));

    public bool AnySelected => Cells.Any(c => c.Selected);
    public bool NeedsAttention => Cells.Any(c => c.Result != null && c.Result.Status.NeedsAttention());
    public bool CanTransfer => Cells.Any(c => c.CanSelect);
    public string TransferTip => CanTransfer
        ? "In allen Anlagen mit Unterschied auswählen (einzelne Anlagen: Kästchen in der Zelle)"
        : Cells.Any(c => c.Result?.Status == DiffStatus.OnlyInTarget)
            ? "Gibt es nur in der Anlage, nicht im Master: wird nie übernommen und nie gelöscht."
            : Cells.Any(c => c.Result?.Status == DiffStatus.NotComparable)
                ? "Nicht vergleichbar (z. B. inkonsistent oder Exportfehler): bitte in TIA prüfen."
                : "In allen Anlagen gleich wie im Master: nichts zu übernehmen.";
}

/// <summary>Eine Zeile im Detailvergleich.</summary>
public sealed class DiffLine
{
    public string Text { get; init; } = "";
    public IBrush Background { get; init; } = Brushes.Transparent;

    public static DiffLine From(string line) => new()
    {
        Text = line,
        Background = line.StartsWith("- ") ? new SolidColorBrush(Color.Parse("#FFE3E3"))
            : line.StartsWith("+ ") ? new SolidColorBrush(Color.Parse("#E3F6E3"))
            : Brushes.Transparent,
    };
}
