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
    private bool _apply;
    public string Name { get; init; } = "";
    public int Attention { get; init; }
    public string AttentionText => Attention == 0 ? "alles gleich" : $"{Attention} offen";
    public IBrush AttentionBrush => Brush(Attention == 0 ? DiffStatus.Equal : DiffStatus.Different);
    /// <summary>Anlage für die Übernahme ausgewählt.</summary>
    public bool Apply { get => _apply; set => Set(ref _apply, value); }
    public string Warnings { get; init; } = "";

    internal static IBrush Brush(DiffStatus s) => new SolidColorBrush(Color.Parse(s.ColorHex()));
}

/// <summary>Eine Zelle der Matrix: Status eines Objekts in einer Anlage.</summary>
public sealed class MatrixCell : ObservableObject
{
    private bool _isSelected;
    public string Plant { get; init; } = "";
    public MatrixRow Row { get; init; } = null!;
    public ObjectComparison? Result { get; init; }
    public string Text => Result == null ? "–" : Result.Status.German() + BaselineMark;
    public IBrush Background => Result == null ? Brushes.Transparent : PlantColumn.Brush(Result.Status);
    public string Tip => Result == null
        ? "in dieser Anlage nicht verglichen"
        : string.Join("\n", new[] { $"{Row.Name} in {Plant}: {Result.Status.German()}", BaselineText }
            .Concat(Result.Details.Take(8)).Where(t => t.Length > 0));
    public bool IsSelected { get => _isSelected; set { if (Set(ref _isSelected, value)) Raise(nameof(BorderBrush)); } }
    public IBrush BorderBrush => IsSelected ? Brushes.Black : Brushes.Transparent;

    private string BaselineMark => Result?.Baseline is BaselineState.PlantChanged or BaselineState.BothChanged ? " ⚠" : "";
    private string BaselineText => Result == null || Result.Baseline is BaselineState.Unknown or BaselineState.InSync
        ? "" : "Basislinie: " + Result.Baseline.German();
}

/// <summary>Eine Zeile der Matrix: ein Objekt über alle Anlagen.</summary>
public sealed class MatrixRow : ObservableObject
{
    private bool _selected;
    public string Key { get; init; } = "";
    public string Kind { get; init; } = "";
    public string TypeName { get; init; } = "";
    public string Name { get; init; } = "";
    public string GroupPath { get; init; } = "";
    public ObservableCollection<MatrixCell> Cells { get; } = new();
    /// <summary>Für die Übernahme ausgewählt.</summary>
    public bool Selected { get => _selected; set => Set(ref _selected, value); }
    public bool NeedsAttention => Cells.Any(c => c.Result != null && c.Result.Status.NeedsAttention());
    public string TransferTip => CanTransfer
        ? "Zur Übernahme aus dem Master auswählen"
        : Cells.Any(c => c.Result?.Status == DiffStatus.OnlyInTarget)
            ? "Gibt es nur in der Anlage, nicht im Master: wird nie übernommen und nie gelöscht."
            : Cells.Any(c => c.Result?.Status == DiffStatus.NotComparable)
                ? "Nicht vergleichbar (z. B. inkonsistent oder Exportfehler): bitte in TIA prüfen."
                : "In allen Anlagen gleich wie im Master: nichts zu übernehmen.";
    public bool CanTransfer => Cells.Any(c => c.Result != null && c.Result.Status is DiffStatus.Different or DiffStatus.MissingInTarget
        or DiffStatus.Cosmetic or DiffStatus.StartValuesOnly);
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
