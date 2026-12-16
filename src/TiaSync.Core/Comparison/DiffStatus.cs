namespace TiaSync.Core.Comparison;

public enum DiffStatus
{
    /// <summary>Inhaltlich gleich (nach Anwendung der Regeln).</summary>
    Equal,
    /// <summary>Nur Kommentare oder Titel unterscheiden sich.</summary>
    Cosmetic,
    /// <summary>Nur Startwerte (DB) unterscheiden sich.</summary>
    StartValuesOnly,
    /// <summary>Code, Schnittstelle oder Struktur unterscheiden sich.</summary>
    Different,
    /// <summary>Objekt fehlt in der Anlage.</summary>
    MissingInTarget,
    /// <summary>Objekt gibt es nur in der Anlage, nicht im Master.</summary>
    OnlyInTarget,
    /// <summary>Vergleich nicht möglich (Exportfehler, Know-how-Schutz, Datei fehlt).</summary>
    NotComparable,
    /// <summary>Durch Regel ausgeschlossen.</summary>
    Excluded,
}

public static class DiffStatusText
{
    public static string German(this DiffStatus s) => s switch
    {
        DiffStatus.Equal => "gleich",
        DiffStatus.Cosmetic => "kosmetisch",
        DiffStatus.StartValuesOnly => "nur Startwerte",
        DiffStatus.Different => "abweichend",
        DiffStatus.MissingInTarget => "fehlt in Anlage",
        DiffStatus.OnlyInTarget => "nur in Anlage",
        DiffStatus.NotComparable => "nicht vergleichbar",
        DiffStatus.Excluded => "ausgeschlossen",
        _ => s.ToString(),
    };

    /// <summary>Gilt das Ergebnis als Handlungsbedarf (für Zusammenfassungen und Filter)?</summary>
    public static bool NeedsAttention(this DiffStatus s) =>
        s is DiffStatus.Different or DiffStatus.MissingInTarget or DiffStatus.OnlyInTarget
            or DiffStatus.NotComparable or DiffStatus.StartValuesOnly;
}
