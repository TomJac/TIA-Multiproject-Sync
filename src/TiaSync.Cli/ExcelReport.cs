using ClosedXML.Excel;
using TiaSync.Core.Baseline;
using TiaSync.Core.Comparison;
using TiaSync.Core.Model;

namespace TiaSync.Cli;

/// <summary>Schreibt das Vergleichsergebnis als Excel-Datei: Matrix, Details, Hinweise, Regeln.</summary>
public static class ExcelReport
{
    public static void Write(MultiComparison result, CompareRules rules, string path, IReadOnlyList<TiaSync.Core.Batch.ExportStatus>? exports = null)
    {
        using var wb = new XLWorkbook();
        WriteMatrix(wb, result);
        WriteDetails(wb, result);
        WriteWarnings(wb, result);
        WriteRules(wb, rules);
        if (exports != null) WriteExports(wb, exports);
        wb.SaveAs(path);
    }

    private static void WriteMatrix(XLWorkbook wb, MultiComparison result)
    {
        var ws = wb.Worksheets.Add("Übersicht");
        ws.Cell(1, 1).Value = $"Master: {result.MasterName}";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Value = $"Erstellt: {DateTime.Now:dd.MM.yyyy HH:mm}";

        const int header = 4;
        string[] fixedCols = { "Art", "Typ", "Ordner", "Name" };
        for (var c = 0; c < fixedCols.Length; c++) ws.Cell(header, c + 1).Value = fixedCols[c];
        for (var t = 0; t < result.Targets.Count; t++)
        {
            var cell = ws.Cell(header, fixedCols.Length + 1 + t);
            cell.Value = result.Targets[t].TargetName;
            cell.Style.Alignment.TextRotation = 90;
        }
        var headerRow = ws.Range(header, 1, header, fixedCols.Length + result.Targets.Count);
        headerRow.Style.Font.Bold = true;
        headerRow.Style.Fill.BackgroundColor = XLColor.FromHtml("#D9D9D9");

        var rows = AllObjects(result);
        var r = header + 1;
        foreach (var o in rows)
        {
            ws.Cell(r, 1).Value = KindText(o.Kind);
            ws.Cell(r, 2).Value = o.TypeName;
            ws.Cell(r, 3).Value = o.GroupPath;
            ws.Cell(r, 4).Value = o.Name;
            for (var t = 0; t < result.Targets.Count; t++)
            {
                var match = result.Targets[t].Objects.FirstOrDefault(x => x.Key == o.Key);
                var cell = ws.Cell(r, fixedCols.Length + 1 + t);
                if (match == null) continue;
                cell.Value = match.Status.German();
                cell.Style.Fill.BackgroundColor = Color(match.Status);
                if (match.Details.Count > 0)
                    cell.CreateComment().AddText(string.Join("\n", match.Details.Take(15)));
            }
            r++;
        }

        // Summenzeile: Anzahl Objekte mit Handlungsbedarf je Anlage
        ws.Cell(r + 1, 4).Value = "Handlungsbedarf";
        ws.Cell(r + 1, 4).Style.Font.Bold = true;
        for (var t = 0; t < result.Targets.Count; t++)
        {
            var count = result.Targets[t].Objects.Count(o => o.Status.NeedsAttention());
            var cell = ws.Cell(r + 1, fixedCols.Length + 1 + t);
            cell.Value = count;
            cell.Style.Font.Bold = true;
            cell.Style.Fill.BackgroundColor = count == 0 ? Color(DiffStatus.Equal) : Color(DiffStatus.Different);
        }

        ws.SheetView.FreezeRows(header);
        ws.SheetView.FreezeColumns(fixedCols.Length);
        ws.Range(header, 1, r - 1, fixedCols.Length + result.Targets.Count).SetAutoFilter();
        ws.Columns(1, fixedCols.Length).AdjustToContents();
        ws.Columns(fixedCols.Length + 1, fixedCols.Length + result.Targets.Count).Width = 14;

        // Legende
        var lr = 1;
        var lc = fixedCols.Length + result.Targets.Count + 2;
        foreach (DiffStatus s in Enum.GetValues(typeof(DiffStatus)))
        {
            var cell = ws.Cell(lr++, lc);
            cell.Value = s.German();
            cell.Style.Fill.BackgroundColor = Color(s);
        }
        ws.Column(lc).Width = 20;
    }

    private static void WriteDetails(XLWorkbook wb, MultiComparison result)
    {
        var ws = wb.Worksheets.Add("Details");
        string[] cols = { "Anlage", "Art", "Typ", "Ordner", "Name", "Status", "Basislinie", "Hinweise", "Unterschiede (- Master / + Anlage)" };
        for (var c = 0; c < cols.Length; c++) ws.Cell(1, c + 1).Value = cols[c];
        ws.Row(1).Style.Font.Bold = true;

        var r = 2;
        foreach (var target in result.Targets)
        foreach (var o in target.Objects.Where(o => o.Status != DiffStatus.Equal)
                     .OrderBy(o => o.Kind).ThenBy(o => o.GroupPath).ThenBy(o => o.Name))
        {
            ws.Cell(r, 1).Value = target.TargetName;
            ws.Cell(r, 2).Value = KindText(o.Kind);
            ws.Cell(r, 3).Value = o.TypeName;
            ws.Cell(r, 4).Value = o.GroupPath;
            ws.Cell(r, 5).Value = o.Name;
            ws.Cell(r, 6).Value = o.Status.German();
            ws.Cell(r, 6).Style.Fill.BackgroundColor = Color(o.Status);
            ws.Cell(r, 7).Value = o.Baseline.German();
            ws.Cell(r, 8).Value = string.Join("\n", o.Details);
            ws.Cell(r, 9).Value = Truncate(string.Join("\n", o.DiffLines), 32000);
            ws.Cell(r, 9).Style.Font.FontName = "Consolas";
            r++;
        }

        ws.Columns(1, 7).AdjustToContents();
        ws.Column(8).Width = 60;
        ws.Column(9).Width = 90;
        ws.Columns(8, 9).Style.Alignment.WrapText = true;
        ws.Columns().Style.Alignment.Vertical = XLAlignmentVerticalValues.Top;
        ws.SheetView.FreezeRows(1);
        if (r > 2) ws.Range(1, 1, r - 1, cols.Length).SetAutoFilter();
    }

    private static void WriteWarnings(XLWorkbook wb, MultiComparison result)
    {
        var ws = wb.Worksheets.Add("Hinweise");
        ws.Cell(1, 1).Value = "Anlage";
        ws.Cell(1, 2).Value = "CPU Master";
        ws.Cell(1, 3).Value = "CPU Anlage";
        ws.Cell(1, 4).Value = "Hinweis";
        ws.Row(1).Style.Font.Bold = true;
        var r = 2;
        foreach (var t in result.Targets)
        {
            var warnings = t.Warnings.Count > 0 ? t.Warnings : new List<string> { "keine" };
            foreach (var w in warnings)
            {
                ws.Cell(r, 1).Value = t.TargetName;
                ws.Cell(r, 2).Value = t.MasterPlc;
                ws.Cell(r, 3).Value = t.TargetPlc;
                ws.Cell(r, 4).Value = w;
                r++;
            }
        }
        ws.Columns().AdjustToContents();
    }

    private static void WriteExports(XLWorkbook wb, IReadOnlyList<TiaSync.Core.Batch.ExportStatus> exports)
    {
        var ws = wb.Worksheets.Add("Exporte");
        string[] cols = { "Name", "Projekt", "Export", "Dauer", "Grund", "Exportordner", "Protokoll" };
        for (var c = 0; c < cols.Length; c++) ws.Cell(1, c + 1).Value = cols[c];
        ws.Row(1).Style.Font.Bold = true;
        var r = 2;
        foreach (var e in exports)
        {
            ws.Cell(r, 1).Value = e.IsMaster ? "Master" : e.Name;
            ws.Cell(r, 2).Value = e.Project;
            ws.Cell(r, 3).Value = e.Outcome switch
            {
                TiaSync.Core.Batch.ExportOutcome.Reused => "aus Cache",
                TiaSync.Core.Batch.ExportOutcome.Exported => "neu exportiert",
                TiaSync.Core.Batch.ExportOutcome.Failed => "Fehler",
                _ => "übersprungen",
            };
            if (e.Outcome == TiaSync.Core.Batch.ExportOutcome.Failed)
                ws.Cell(r, 3).Style.Fill.BackgroundColor = Color(DiffStatus.Different);
            ws.Cell(r, 4).Value = e.Job != null ? TiaSync.Core.Batch.JobRunner.Format(e.Job.Duration) : "";
            ws.Cell(r, 5).Value = e.Reason;
            ws.Cell(r, 6).Value = e.ExportDir;
            ws.Cell(r, 7).Value = e.Job?.LogFile ?? "";
            r++;
        }
        ws.Columns().AdjustToContents();
    }

    private static void WriteRules(XLWorkbook wb, CompareRules rules)
    {
        var ws = wb.Worksheets.Add("Regeln");
        ws.Cell(1, 1).Value = "Verwendetes Regelwerk";
        ws.Cell(1, 1).Style.Font.Bold = true;
        ws.Cell(2, 1).Value = ManifestStore.Serialize(rules);
        ws.Cell(2, 1).Style.Alignment.WrapText = true;
        ws.Cell(2, 1).Style.Font.FontName = "Consolas";
        ws.Column(1).Width = 100;
    }

    private static List<ObjectComparison> AllObjects(MultiComparison result) =>
        result.Targets.SelectMany(t => t.Objects)
            .GroupBy(o => o.Key)
            .Select(g => g.First())
            .OrderBy(o => o.Kind).ThenBy(o => o.GroupPath).ThenBy(o => o.Name)
            .ToList();

    public static string KindText(ObjectKind k) => k switch
    {
        ObjectKind.Block => "Baustein",
        ObjectKind.DataBlock => "Datenbaustein",
        ObjectKind.Udt => "PLC-Datentyp",
        ObjectKind.TagTable => "Variablentabelle",
        _ => k.ToString(),
    };

    private static XLColor Color(DiffStatus s) => XLColor.FromHtml(s switch
    {
        DiffStatus.Equal => "#C6EFCE",
        DiffStatus.Cosmetic => "#DDEBF7",
        DiffStatus.StartValuesOnly => "#FFEB9C",
        DiffStatus.Different => "#FFC7CE",
        DiffStatus.MissingInTarget => "#F8CBAD",
        DiffStatus.OnlyInTarget => "#E4DFEC",
        DiffStatus.NotComparable => "#BFBFBF",
        _ => "#F2F2F2",
    });

    private static string Truncate(string s, int max) => s.Length <= max ? s : s.Substring(0, max) + "\n… (gekürzt)";
}
