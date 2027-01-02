using System.Globalization;
using System.IO.Compression;
using System.Text;
using ClosedXML.Excel;
using NestStay.Api.Common;

namespace NestStay.Api.Modules.Imports;

// Turns an uploaded .xlsx or .csv file into plain text cells. Formulas are never run: only their saved values are read.
public static class SheetReader
{
    public const int MaxRows = 3000, MaxColumns = 40, MaxCell = 500;
    const long MaxUnpacked = 60L * 1024 * 1024;

    public static (string[] Headers, List<string[]> Rows) Read(string name, byte[] bytes)
    {
        List<string[]> table;
        try
        {
            table = Path.GetExtension(name).ToLowerInvariant() switch
            {
                ".xlsx" when bytes.AsSpan().StartsWith("PK"u8) => Workbook(bytes),
                ".csv" when !bytes.AsSpan(0, Math.Min(bytes.Length, 4096)).Contains((byte)0) => Text(new UTF8Encoding(false, true).GetString(bytes).TrimStart('\uFEFF')),
                _ => throw ApiException.Invalid("Choose an .xlsx or .csv file.")
            };
        }
        catch (Exception error) when (error is not ApiException) { throw ApiException.Invalid("This file could not be read. Save it again as .xlsx or as CSV (UTF-8)."); }
        table.RemoveAll(row => row.All(string.IsNullOrWhiteSpace));
        if (table.Count < 2) throw ApiException.Invalid("The file needs a heading row and at least one row of data.");
        var headers = table[0].Select(h => h.Trim()).ToArray();
        var width = headers.Length;
        while (width > 0 && headers[width - 1] == "") width--;
        if (width is 0 or > MaxColumns) throw ApiException.Invalid($"Use 1 to {MaxColumns} columns, with headings in the first row.");
        headers = headers[..width].Select((h, i) => h == "" ? $"Column {i + 1}" : h).ToArray();
        if (headers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != width) throw ApiException.Invalid("Two columns have the same heading.");
        if (table.Count - 1 > MaxRows) throw ApiException.Invalid($"Import up to {MaxRows} rows at a time.");
        return (headers, table.Skip(1).Select(row => Enumerable.Range(0, width).Select(i => i < row.Length ? row[i].Trim() is { Length: > MaxCell } cell ? cell[..MaxCell] : row[i].Trim() : "").ToArray()).ToList());
    }

    static List<string[]> Workbook(byte[] bytes)
    {
        // A small file can unpack to gigabytes. Check before anything opens it.
        using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
            if (archive.Entries.Count > 1000 || archive.Entries.Sum(e => e.Length) > MaxUnpacked) throw ApiException.Invalid("This workbook is too large. Split it into smaller files.");
        using var book = new XLWorkbook(new MemoryStream(bytes));
        var sheet = book.Worksheets.First();
        if (sheet.RangeUsed() is not { } used) return [];
        if (used.RowCount() > MaxRows + 1 || used.ColumnCount() > MaxColumns) throw ApiException.Invalid($"Import up to {MaxRows} rows and {MaxColumns} columns at a time.");
        return used.Rows().Select(row => Enumerable.Range(1, used.ColumnCount()).Select(i => Cell(row.Cell(i))).ToArray()).ToList();
    }

    static string Cell(IXLCell cell)
    {
        var value = cell.CachedValue;
        return value.Type switch
        {
            XLDataType.Blank or XLDataType.Error => "",
            XLDataType.DateTime => value.GetDateTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            XLDataType.Number => ((decimal)value.GetNumber()).ToString("0.##########", CultureInfo.InvariantCulture),
            XLDataType.Boolean => value.GetBoolean() ? "Yes" : "No",
            _ => value.ToString(CultureInfo.InvariantCulture)
        };
    }

    public static List<string[]> Text(string text)
    {
        var (rows, row, cell, quoted) = (new List<string[]>(), new List<string>(), new StringBuilder(), false);
        void EndCell() { row.Add(cell.ToString()); cell.Clear(); }
        void EndRow() { EndCell(); rows.Add([.. row]); row.Clear(); if (rows.Count > MaxRows + 1000) throw ApiException.Invalid($"Import up to {MaxRows} rows at a time."); }
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < text.Length && text[i + 1] == '"') { cell.Append('"'); i++; }
                else quoted = false;
            }
            else if (c == '"' && cell.Length == 0) quoted = true;
            else if (c == ',') EndCell();
            else if (c == '\n') EndRow();
            else if (c != '\r') cell.Append(c);
        }
        if (cell.Length > 0 || row.Count > 0) EndRow();
        return rows;
    }

    public static byte[] Template(string title, IReadOnlyList<ImportField> fields)
    {
        using var book = new XLWorkbook();
        var sheet = book.AddWorksheet(title);
        for (var i = 0; i < fields.Count; i++)
        {
            var heading = sheet.Cell(1, i + 1);
            heading.Value = fields[i].Label;
            heading.Style.Font.Bold = true;
            heading.Style.Font.FontColor = XLColor.White;
            heading.Style.Fill.BackgroundColor = XLColor.FromHtml(fields[i].Required ? "#123D32" : "#5B645F");
            // Text cells keep phone numbers and room numbers exactly as typed.
            sheet.Column(i + 1).Style.NumberFormat.Format = "@";
            sheet.Cell(2, i + 1).Value = fields[i].Sample;
            sheet.Column(i + 1).Width = Math.Max(16, fields[i].Label.Length + 4);
        }
        sheet.SheetView.FreezeRows(1);
        var help = book.AddWorksheet("How to fill this");
        help.Cell(1, 1).Value = "Column";
        help.Cell(1, 2).Value = "Needed";
        help.Cell(1, 3).Value = "Example";
        for (var i = 0; i < fields.Count; i++) { help.Cell(i + 2, 1).Value = fields[i].Label; help.Cell(i + 2, 2).Value = fields[i].Required ? "Yes" : "Optional"; help.Cell(i + 2, 3).Value = fields[i].Sample; }
        help.Row(1).Style.Font.Bold = true;
        help.Columns().AdjustToContents();
        using var stream = new MemoryStream();
        book.SaveAs(stream);
        return stream.ToArray();
    }
}
