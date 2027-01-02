using System.Globalization;
using System.Text;
using NestStay.Api.Common;

namespace NestStay.Api.Files;

// A4 text documents using the fonts built into every PDF reader. Characters outside Latin-1 (including the rupee
// sign) are not in those fonts, so amounts are written as "INR".
public static class Pdf
{
    const string Grey = "0.35 0.39 0.37", Ink = "0.125 0.161 0.145";

    static string Escape(string text) => new string(text.Select(c => c is >= ' ' and <= '~' or >= '\u00A0' and <= '\u00FF' ? c : '?').ToArray())
        .Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");

    static string Text(string color, string font, int size, double x, double y, string text) => string.Create(CultureInfo.InvariantCulture, $"{color} rg BT /{font} {size} Tf {x:0.##} {y:0.##} Td ({Escape(text)}) Tj ET\n");

    static StringBuilder Header(string title, string subtitle, int width, int height, Brand brand)
    {
        var (Dark, Gold) = (Brand.Ink(brand.Color), Brand.Ink(brand.Accent));
        var page = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"{Dark} rg 0 {height - 60} {width} 60 re f\n"));
        page.Append(Text("1 1 1", "B", 20, 40, height - 38, Fit(brand.Name, 20, width - 80, true))).Append(Text(Dark, "B", 18, 40, height - 102, title)).Append(Text(Grey, "R", 11, 40, height - 122, subtitle));
        return page.Append(CultureInfo.InvariantCulture, $"{Gold} RG 1.5 w 40 {height - 136} m {width - 40} {height - 136} l S\n");
    }

    // Agreements must never lose their last clauses, even with long words or paragraphs.
    // The name, contact details and closing line of a business with its own branding.
    static string Foot(Brand brand, int width)
    {
        var line = brand.Own ? string.Join("   ", new[] { brand.Footer, brand.Email, brand.Phone }.Where(x => x != "")) : "";
        return line == "" ? "" : Text(Grey, "R", 8, 40, 22, Fit(line, 8, width - 80, false));
    }

    public static byte[] Paragraphs(string title, string subtitle, string text, string footer, Brand? brand = null)
    {
        brand ??= Brand.NestStay;
        var pages = new List<string>();
        var page = Header(title, subtitle, 595, 842, brand);
        var y = 680;
        foreach (var paragraph in text.Split('\n'))
        {
            var rest = paragraph;
            do
            {
                if (y < 78)
                {
                    pages.Add(page.ToString());
                    page = Header(title, subtitle, 595, 842, brand);
                    y = 680;
                }
                // Even a full line of W characters fits within both margins.
                var n = Math.Min(53, rest.Length);
                if (n < rest.Length && rest.LastIndexOf(' ', n) is > 0 and var split) n = split;
                page.Append(Text(Ink, "R", 10, 40, y, rest[..n]));
                rest = rest[n..].TrimStart();
                y -= 15;
            } while (rest.Length > 0);
        }
        pages.Add(page.ToString());
        return Assemble(pages.Select((p, i) => p + Text(Grey, "R", 8, 40, 36, footer) + Foot(brand, 595)
            + Text(Grey, "R", 8, 490, 36, $"Page {i + 1} of {pages.Count}")).ToList(), 595, 842);
    }

    public static byte[] Document(string title, string subtitle, IEnumerable<(string Label, string Value)> rows, string footer, Brand? brand = null)
    {
        brand ??= Brand.NestStay;
        var page = Header(title, subtitle, 595, 842, brand);
        var y = 680;
        foreach (var (label, value) in rows)
        {
            if (y < 90) break;
            page.Append(Text(Grey, "R", 11, 40, y, label)).Append(Text(Ink, "B", 11, 220, y, value.Length > 70 ? value[..67] + "..." : value));
            y -= 24;
        }
        return Assemble([page.Append(Text(Grey, "R", 9, 40, 50, footer)).Append(Foot(brand, 595)).ToString()], 595, 842);
    }

    // As many pages as the rows need, each with its own headings. Text that does not fit its column is shortened.
    public static byte[] Table(string title, string subtitle, IReadOnlyList<(string Label, string Value)> facts, IReadOnlyList<(string Title, bool Right)> columns, IReadOnlyList<string[]> rows, IReadOnlyList<string[]> totals, string footer, Brand? brand = null)
    {
        brand ??= Brand.NestStay;
        var (Dark, Gold) = (Brand.Ink(brand.Color), Brand.Ink(brand.Accent));
        const int Size = 9, Gap = 10;
        var (width, height) = columns.Count > 7 ? (842, 595) : (595, 842);
        double room = width - 80 - Gap * (columns.Count - 1);
        var wanted = columns.Select((c, i) => Math.Min(230, rows.Concat(totals).Take(2000).Select(r => Width(r[i], Size)).Append(Width(c.Title, Size, true)).Max() + 2)).ToArray();
        // Amounts and dates keep their full width. The longer text columns give up what is missing.
        if (wanted.Sum() > room)
        {
            var flexible = Enumerable.Range(0, columns.Count).Where(i => !columns[i].Right && wanted[i] > 60).ToList();
            double excess = wanted.Sum() - room, pool = flexible.Sum(i => wanted[i] - 50);
            foreach (var i in flexible) wanted[i] -= (wanted[i] - 50) * Math.Min(1, excess / pool);
            if (wanted.Sum() > room) { var scale = room / wanted.Sum(); for (var i = 0; i < wanted.Length; i++) wanted[i] *= scale; }
        }
        else if (columns.Select((c, i) => (c, i)).FirstOrDefault(x => !x.c.Right && x.i > 0) is { c.Title: not null } text) wanted[text.i] += room - wanted.Sum();

        var pages = new List<string>();
        var page = Header(title, subtitle, width, height, brand);
        double y = height - 158;
        for (var i = 0; i < facts.Count; i += 2)
        {
            for (var j = i; j < Math.Min(i + 2, facts.Count); j++)
            {
                var x = 40 + (j - i) * (width - 80) / 2;
                page.Append(Text(Grey, "R", 10, x, y, facts[j].Label)).Append(Text(Ink, "B", 10, x + 95, y, Fit(facts[j].Value, 10, (width - 80) / 2 - 100, true)));
            }
            y -= 18;
        }
        void Line(string[] cells, string color, bool bold)
        {
            double x = 40;
            for (var i = 0; i < columns.Count; i++)
            {
                var cell = Fit(cells[i], Size, wanted[i], bold);
                page.Append(Text(color, bold ? "B" : "R", Size, columns[i].Right ? x + wanted[i] - Width(cell, Size, bold) : x, y, cell));
                x += wanted[i] + Gap;
            }
        }
        void Rule(double at, string color) => page.Append(CultureInfo.InvariantCulture, $"{color} RG 0.5 w 40 {at:0.##} m {width - 40} {at:0.##} l S\n");
        void Heading() { y -= 6; Line(columns.Select(c => c.Title).ToArray(), Dark, true); Rule(y - 5, Gold); y -= 18; }
        void Room()
        {
            if (y >= 80) return;
            pages.Add(page.ToString());
            page = new StringBuilder(Text(Dark, "B", 11, 40, height - 40, title)).Append(Text(Grey, "R", 9, 40, height - 54, subtitle));
            y = height - 76;
            Heading();
        }
        Heading();
        foreach (var row in rows) { Room(); Line(row, Ink, false); y -= 15; }
        if (rows.Count == 0) { page.Append(Text(Grey, "R", 10, 40, y, "Nothing to show for this period.")); y -= 15; }
        if (totals.Count > 0) { Rule(y + 9, Gold); y -= 4; foreach (var row in totals) { Room(); Line(row, Dark, true); y -= 15; } }
        pages.Add(page.ToString());
        return Assemble(pages.Select((p, i) => p + Text(Grey, "R", 8, 40, 36, footer) + Foot(brand, width) + Text(Grey, "R", 8, width - 90, 36, $"Page {i + 1} of {pages.Count}")).ToList(), width, height);
    }

    static byte[] Assemble(List<string> pages, int width, int height)
    {
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>", $"<< /Type /Pages /Kids [{string.Join(' ', pages.Select((_, i) => $"{5 + i * 2} 0 R"))}] /Count {pages.Count} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"
        };
        for (var i = 0; i < pages.Count; i++)
        {
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {width} {height}] /Contents {6 + i * 2} 0 R /Resources << /Font << /R 3 0 R /B 4 0 R >> >> >>");
            objects.Add($"<< /Length {Encoding.Latin1.GetByteCount(pages[i])} >>\nstream\n{pages[i]}\nendstream");
        }
        var file = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        var start = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets) file.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n");
        // Every character is Latin-1, so string offsets equal byte offsets.
        return Encoding.Latin1.GetBytes(file.ToString());
    }

    // Helvetica's widths in thousandths, close enough for the rest. Digits all share one width, so amounts line up.
    static double Width(string text, int size, bool bold = false)
    {
        double total = 0;
        foreach (var c in text)
            total += c switch { ' ' or ',' or '.' or ':' or ';' or 'i' or 'l' or 'j' or '\'' or '|' or '/' or 'I' or '!' => 278, 'f' or 't' or 'r' or '(' or ')' or '-' => 333, 'm' or 'M' or 'W' or '%' or '@' => 860, 'w' => 722, >= 'A' and <= 'Z' => 700, _ => 556 };
        return total * size / 1000 * (bold ? 1.06 : 1);
    }

    static string Fit(string text, int size, double width, bool bold)
    {
        if (Width(text, size, bold) <= width) return text;
        var length = text.Length;
        while (length > 1 && Width(text[..length] + "...", size, bold) > width) length--;
        return text[..length].TrimEnd() + "...";
    }

    public static string Amount(decimal value) => "INR " + Number(value);
    public static string Number(decimal value) => value.ToString("#,##0.00", CultureInfo.GetCultureInfo("en-IN"));
}
