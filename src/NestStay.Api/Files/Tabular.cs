using System.Globalization;
using ClosedXML.Excel;
using Microsoft.AspNetCore.Mvc;
using NestStay.Api.Common;

namespace NestStay.Api.Files;

// Kind is text, money, number, date or percent. It decides how a value is shown and aligned, on screen and in files.
public sealed record TableColumn(string Key, string Title, string Kind = "text");
public sealed record TableData(string Title, string Subtitle, TableColumn[] Columns, List<object?[]> Rows, object?[]? Totals = null, List<(string Label, string Value)>? Facts = null);

// One table, saved the way the reader asked for it.
public static class Tabular
{
    public static readonly string[] Formats = ["csv", "xlsx", "pdf"];

    public static FileContentResult File(HttpResponse response, TableData data, string format, string name)
    {
        var rows = data.Totals == null ? data.Rows : [.. data.Rows, data.Totals];
        switch (format.ToLowerInvariant())
        {
            case "csv": return Csv.File(name, data.Columns.Select(c => c.Title), rows);
            case "xlsx": return FileRules.Private(response, Excel(data), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name + ".xlsx");
            case "pdf":
                string[] Cells(object?[] row) => row.Select((v, i) => Show(v, data.Columns[i].Kind)).ToArray();
                return FileRules.Private(response, Pdf.Table(data.Title, data.Subtitle, data.Facts ?? [], data.Columns.Select(c => (c.Title, c.Kind is "money" or "number" or "percent")).ToList(), data.Rows.Select(Cells).ToList(), data.Totals == null ? [] : [Cells(data.Totals)],
                    $"Created {Clock.IndiaNow:dd MMM yyyy HH:mm} from NestStay records. Amounts are in INR."), "application/pdf", name + ".pdf");
            default: throw ApiException.Invalid("Choose CSV, Excel or PDF.");
        }
    }

    static string Show(object? value, string kind) => value switch
    {
        null => "", DateOnly d => d.ToString("dd MMM yyyy", CultureInfo.InvariantCulture),
        decimal m => kind == "percent" ? $"{m:0.#}%" : kind == "money" ? Pdf.Number(m) : m.ToString("0.##", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture), _ => value.ToString() ?? ""
    };

    static byte[] Excel(TableData data)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet("Report");
        sheet.Cell(1, 1).SetValue(data.Title).Style.Font.SetBold().Font.SetFontSize(14);
        sheet.Cell(2, 1).SetValue(data.Subtitle);
        var row = 3;
        foreach (var (label, value) in data.Facts ?? []) { sheet.Cell(row, 1).SetValue(label); sheet.Cell(row++, 2).SetValue(value); }
        var top = ++row;
        for (var c = 0; c < data.Columns.Length; c++)
        {
            sheet.Cell(top, c + 1).SetValue(data.Columns[c].Title).Style.Font.SetBold().Fill.SetBackgroundColor(XLColor.FromHtml("#123D32")).Font.SetFontColor(XLColor.White);
            if (data.Columns[c].Kind == "money") sheet.Column(c + 1).Style.NumberFormat.Format = "#,##0.00";
            if (data.Columns[c].Kind == "date") sheet.Column(c + 1).Style.DateFormat.Format = "dd mmm yyyy";
        }
        foreach (var values in data.Totals == null ? data.Rows : [.. data.Rows, data.Totals])
        {
            row++;
            // Text is stored as text, so a name that starts with "=" is never run as a formula.
            for (var c = 0; c < values.Length; c++)
                _ = values[c] switch
                {
                    null => sheet.Cell(row, c + 1), decimal m => sheet.Cell(row, c + 1).SetValue(m), int n => sheet.Cell(row, c + 1).SetValue(n), DateOnly d => sheet.Cell(row, c + 1).SetValue(d.ToDateTime(TimeOnly.MinValue)),
                    var other => sheet.Cell(row, c + 1).SetValue(other.ToString() ?? "")
                };
            if (ReferenceEquals(values, data.Totals)) sheet.Row(row).Style.Font.SetBold();
        }
        sheet.SheetView.FreezeRows(top);
        for (var c = 1; c <= data.Columns.Length; c++) sheet.Column(c).Width = data.Columns[c - 1].Kind == "text" ? 28 : 16;
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }
}
