using System.Buffers.Binary;
using Microsoft.AspNetCore.Mvc;

namespace NestStay.Api.Files;

public static class FileRules
{
    static readonly byte[] Png = [137, 80, 78, 71, 13, 10, 26, 10];

    // The declared type must match the first bytes, so a script or executable cannot be stored as a document.
    public static bool Matches(string type, byte[] b) => type switch
    {
        "application/pdf" => b.AsSpan().StartsWith("%PDF-"u8),
        "image/png" => b.AsSpan().StartsWith(Png),
        "image/jpeg" => b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF,
        _ => false
    };

    public static string Extension(string type) => type switch { "application/pdf" => ".pdf", "image/png" => ".png", _ => ".jpg" };

    // Used only as a download label. The extension always follows the verified type.
    public static string SafeName(string name, string type)
    {
        var last = name.Replace('\\', '/').Split('/')[^1];
        var stem = new string(Path.GetFileNameWithoutExtension(last).Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').Take(80).ToArray()).Trim();
        return (stem.Length == 0 ? "document" : stem) + Extension(type);
    }

    public static bool IsOptimizedJpeg(byte[] data, int maxSide = 1600)
    {
        if (data.Length < 4 || data[0] != 255 || data[1] != 216 || data[^2] != 255 || data[^1] != 217) return false;
        for (var i = 2; i + 8 < data.Length && data[i] == 255;)
        {
            int marker = data[i + 1], size = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 2));
            if (size < 2 || i + 2 + size > data.Length) return false;
            if (marker is 192 or 193 or 194)
            {
                if (size < 8) return false;
                int height = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 5)), width = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(i + 7));
                return width > 0 && width <= maxSide && height > 0 && height <= maxSide;
            }
            i += 2 + size;
        }
        return false;
    }

    // Stored files are never cached by intermediaries, sniffed, or allowed to run anything.
    public static FileContentResult Private(HttpResponse response, byte[] content, string type, string? downloadName)
    {
        response.Headers.CacheControl = "private, no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        return new FileContentResult(content, type) { FileDownloadName = downloadName };
    }
}
