using System.Globalization;
using System.Text.RegularExpressions;

namespace NestStay.Api.Common;

// How something looks to the person who receives it: an email, a receipt, an agreement or a page.
public sealed partial record Brand(string Name, string Color = Brand.Green, string Accent = Brand.Gold, string Footer = "", string Email = "", string Phone = "", bool Own = false)
{
    public const string Green = "#123D32", Gold = "#D4AF77";
    public static readonly Brand NestStay = new("NestStay");
    public static implicit operator Brand(string name) => new(name);

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")] private static partial Regex Hex();
    public static bool IsColor(string value) => Hex().IsMatch(value);

    static double[] Parts(string color) => [.. new[] { 1, 3, 5 }.Select(i => int.Parse(color.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255d)];
    // For a PDF, which wants three numbers from 0 to 1.
    public static string Ink(string color) => string.Join(' ', Parts(color).Select(p => p.ToString("0.###", CultureInfo.InvariantCulture)));

    static double Light(string color)
    {
        var p = Parts(color).Select(c => c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4)).ToArray();
        return 0.2126 * p[0] + 0.7152 * p[1] + 0.0722 * p[2];
    }
    // The contrast ratio from the accessibility guidelines, from 1 to 21.
    public static double Contrast(string a, string b)
    {
        var (x, y) = (Light(a), Light(b));
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
