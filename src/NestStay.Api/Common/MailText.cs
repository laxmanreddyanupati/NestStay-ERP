using System.Globalization;
using System.Net;

namespace NestStay.Api.Common;

public static class MailText
{
    // Only the application's own sign-in and one-time links become clickable.
    public static string Html(Brand brand, string subject, string text, string origin)
    {
        // Colours are checked when a business saves them, so white on the main colour can always be read.
        var (main, link1, name) = brand.Own ? (brand.Color, "#ffffff", brand.Name) : ("#103e32", "#f2dca9", "NestStay");
        var foot = brand.Own ? string.Join(" · ", new[] { brand.Footer, brand.Email, brand.Phone }.Where(x => x != "")) : brand.Name == "NestStay" ? "" : "Sent with NestStay";
        string Encode(string value) => WebUtility.HtmlEncode(value);
        bool Safe(string value) => Uri.TryCreate(value, UriKind.Absolute, out var uri)
            && (uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback)
            && (value == origin || value.StartsWith(origin + "/#", StringComparison.Ordinal));
        var content = string.Join("<br>", text.Replace("\r", "").Split('\n').Select(line =>
            Safe(line) ? $"<a style=\"color:#185843\" href=\"{Encode(line)}\">Open {Encode(name)}</a>" : Encode(line)));
        var link = Safe(origin) ? $"<a style=\"color:#185843\" href=\"{Encode(origin)}\">Sign in to {Encode(name)}</a>" : "";
        return $"""
            <!doctype html><html lang="en"><head><meta name="viewport" content="width=device-width,initial-scale=1"></head>
            <body style="padding:16px;margin:0;background:#f7f4ec;font:16px/1.6 Arial,sans-serif;color:#27322e">
            <div style="max-width:568px;margin:auto;background:#fff;overflow-wrap:anywhere">
            <div style="background:{main};padding:20px 24px;color:{link1};font-weight:bold">{Encode(brand.Name)}</div>
            <div style="padding:24px"><h1 style="font-size:22px;color:{main}">{Encode(subject)}</h1>
            <p>{content}</p>{link}{(foot == "" ? "" : $"<p style=\"font-size:13px;color:#5a635f\">{Encode(foot)}</p>")}</div></div></body></html>
            """;
    }

    // Names are user-provided content. Only render a conservative human-name shape in greetings;
    // anything else is still retained in the database and shown in the application, but never
    // gets to turn an email greeting into a link, phone number or instruction.
    public static string Greeting(string? name)
    {
        var value = name?.Trim() ?? "";
        if (value.Length == 0 || value.Length > 100) return "Hello,";
        var words = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0 || words.Any(word => !NameWord(word))) return "Hello,";
        return $"Hello {value},";
    }

    static bool NameWord(string word)
    {
        if (word.Length == 2 && char.IsLetter(word[0]) && word[1] == '.') return true;
        var expectLetter = true;
        foreach (var character in word)
        {
            if (char.IsLetter(character) || char.GetUnicodeCategory(character) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
            { expectLetter = false; continue; }
            if ((character is '-' or '\'') && !expectLetter) { expectLetter = true; continue; }
            return false;
        }
        return !expectLetter;
    }
}
