using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace NestStay.Api.Common;

// Bound from the query string by every list endpoint.
public class ListQuery
{
    public int? Page { get; set; }
    public int? PageSize { get; set; }
    public string? Search { get; set; }
    public string? Sort { get; set; }
    public string? Dir { get; set; }
    // "csv" downloads every matching row instead of one page.
    public string? Format { get; set; }
    public int? PropertyId { get; set; }
    public int? ResidentId { get; set; }
    public string? Status { get; set; }
    public DateOnly? From { get; set; }
    public DateOnly? To { get; set; }

    public bool Descending => string.Equals(Dir, "desc", StringComparison.OrdinalIgnoreCase);
    public string? Term => string.IsNullOrWhiteSpace(Search) ? null : Search.Trim()[..Math.Min(Search.Trim().Length, 100)].ToLowerInvariant();
}

public sealed record Paged<T>(int Page, int PageSize, int Total, IReadOnlyList<T> Items);

public static class Paging
{
    public const int MaxPageSize = 100;
    // Callers that do not page get a bounded array, as they did before paging existed.
    public const int UnpagedLimit = 2000;
    public const int ExportLimit = 10_000;

    public static IOrderedQueryable<T> By<T, TKey>(this IQueryable<T> source, Expression<Func<T, TKey>> key, bool descending) =>
        descending ? source.OrderByDescending(key) : source.OrderBy(key);

    public static async Task<IActionResult> ToResult<T>(this IQueryable<T> source, ListQuery query, string fileName, CancellationToken cancellationToken)
    {
        if (string.Equals(query.Format, "csv", StringComparison.OrdinalIgnoreCase))
            return Csv.File(await source.Take(ExportLimit).ToListAsync(cancellationToken), fileName);
        if (query.Page == null && query.PageSize == null)
            return new OkObjectResult(await source.Take(UnpagedLimit).ToListAsync(cancellationToken));
        return new OkObjectResult(await source.ToPage(query, cancellationToken));
    }

    public static async Task<Paged<T>> ToPage<T>(this IQueryable<T> source, ListQuery query, CancellationToken cancellationToken)
    {
        var page = Math.Clamp(query.Page ?? 1, 1, 100_000);
        var size = Math.Clamp(query.PageSize ?? 25, 1, MaxPageSize);
        var total = await source.CountAsync(cancellationToken);
        var items = total == 0 ? [] : await source.Skip((page - 1) * size).Take(size).ToListAsync(cancellationToken);
        return new Paged<T>(page, size, total, items);
    }
}

public static class Csv
{
    // A leading = + - @ would run as a formula when the file is opened in a spreadsheet.
    static string Cell(object? value)
    {
        var text = value switch
        {
            null => "",
            DateOnly d => d.ToString("yyyy-MM-dd"),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };
        if (value is string && text.Length > 0 && "=+-@\t\r".Contains(text[0])) text = "'" + text;
        return "\"" + text.Replace("\"", "\"\"") + "\"";
    }

    public static FileContentResult File<T>(IReadOnlyList<T> rows, string name)
    {
        var columns = typeof(T).GetProperties().Where(p => p.PropertyType == typeof(string) || Nullable.GetUnderlyingType(p.PropertyType) is not null || p.PropertyType.IsValueType).ToArray();
        return File(name, columns.Select(c => c.Name), rows.Select(r => columns.Select(c => c.GetValue(r))));
    }

    public static FileContentResult File(string name, IEnumerable<string> headers, IEnumerable<IEnumerable<object?>> rows)
    {
        var text = new StringBuilder("\uFEFF").AppendJoin(',', headers.Select(h => Cell(h)));
        foreach (var row in rows) text.Append("\r\n").AppendJoin(',', row.Select(Cell));
        return new FileContentResult(Encoding.UTF8.GetBytes(text.ToString()), "text/csv; charset=utf-8") { FileDownloadName = name + ".csv" };
    }
}
