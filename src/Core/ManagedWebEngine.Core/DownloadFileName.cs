using System.Text;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The file name a download suggests (#1272): from <c>Content-Disposition</c> (RFC 6266, <c>filename*</c> of RFC 8187 before
/// <c>filename</c>), else the name of <c>&lt;a download=name&gt;</c>, else the last path segment of the URL, else "download";
/// always sanitised so it is a plain file name on Windows and Linux.
/// </summary>
internal static class DownloadFileName
{
    private const string Fallback = "download";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    /// <summary>True for a <c>Content-Disposition</c> header of the disposition type "attachment".</summary>
    public static bool IsAttachment(string? contentDisposition) =>
        contentDisposition is not null
        && contentDisposition.Split(';')[0].Trim().Equals("attachment", StringComparison.OrdinalIgnoreCase);

    public static string Choose(string? contentDisposition, string? requested, Url url)
    {
        if (FromContentDisposition(contentDisposition) is { } header && Sanitise(header) is { } fromHeader)
        {
            return fromHeader;
        }

        if (!string.IsNullOrWhiteSpace(requested) && Sanitise(requested) is { } fromAttribute)
        {
            return fromAttribute;
        }

        if (url.Scheme is "http" or "https" or "file" && url.Path.Split('/')[^1] is { Length: > 0 } segment
            && Sanitise(Uri.UnescapeDataString(segment)) is { } fromUrl)
        {
            return fromUrl;
        }

        return Fallback;
    }

    /// <summary>The file name parameter of a Content-Disposition header: filename* (decoded) before filename; null without one.</summary>
    internal static string? FromContentDisposition(string? header)
    {
        if (string.IsNullOrEmpty(header))
        {
            return null;
        }

        string? plain = null, extended = null;
        var i = header.IndexOf(';');
        while (i >= 0 && i < header.Length)
        {
            i++;
            var equals = header.IndexOf('=', i);
            if (equals < 0)
            {
                break;
            }

            var name = header[i..equals].Trim().ToLowerInvariant();
            var (value, next) = ReadValue(header, equals + 1);
            if (name == "filename*" && extended is null)
            {
                extended = DecodeExtended(value);
            }
            else if (name == "filename" && plain is null)
            {
                plain = value;
            }

            i = next;
        }

        return extended ?? plain;
    }

    // A token up to the next ';', or a quoted string with backslash escapes; returns the value and the index of the ';' after it.
    private static (string Value, int Next) ReadValue(string header, int start)
    {
        var i = start;
        while (i < header.Length && header[i] is ' ' or '\t')
        {
            i++;
        }

        if (i < header.Length && header[i] == '"')
        {
            var builder = new StringBuilder();
            i++;
            while (i < header.Length && header[i] != '"')
            {
                if (header[i] == '\\' && i + 1 < header.Length)
                {
                    i++;
                }

                builder.Append(header[i++]);
            }

            var semicolon = header.IndexOf(';', Math.Min(i, header.Length));
            return (builder.ToString(), semicolon < 0 ? header.Length : semicolon);
        }

        var end = header.IndexOf(';', i);
        end = end < 0 ? header.Length : end;
        return (header[i..end].Trim(), end);
    }

    // RFC 8187: charset'language'percent-encoded; UTF-8 and ISO-8859-1.
    private static string? DecodeExtended(string value)
    {
        var parts = value.Split('\'', 3);
        if (parts.Length != 3)
        {
            return null;
        }

        Encoding encoding;
        if (parts[0].Equals("UTF-8", StringComparison.OrdinalIgnoreCase))
        {
            encoding = new UTF8Encoding(false, true);
        }
        else if (parts[0].Equals("ISO-8859-1", StringComparison.OrdinalIgnoreCase))
        {
            encoding = Encoding.Latin1;
        }
        else
        {
            return null;
        }

        var bytes = new List<byte>();
        var text = parts[2];
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '%' && i + 2 < text.Length && byte.TryParse(text.AsSpan(i + 1, 2), System.Globalization.NumberStyles.HexNumber, null, out var b))
            {
                bytes.Add(b);
                i += 2;
            }
            else
            {
                bytes.Add((byte)text[i]);
            }
        }

        try
        {
            return encoding.GetString([.. bytes]);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>
    /// A plain file name: the last part after any slash or backslash, characters Windows or Linux refuse (and control
    /// characters) as '_', no leading or trailing dots and spaces, a reserved Windows device name prefixed with '_', at most
    /// 200 characters (the extension kept); null if nothing is left.
    /// </summary>
    internal static string? Sanitise(string name)
    {
        name = name.Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..];
        var builder = new StringBuilder(name.Length);
        foreach (var c in name)
        {
            builder.Append(char.IsControl(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : c);
        }

        var result = builder.ToString().Trim().Trim('.', ' ');
        if (result.Length == 0)
        {
            return null;
        }

        var stem = result.Split('.')[0];
        if (ReservedNames.Contains(stem))
        {
            result = "_" + result;
        }

        if (result.Length > 200)
        {
            var extension = Path.GetExtension(result);
            extension = extension.Length is > 0 and <= 20 ? extension : string.Empty;
            result = result[..(200 - extension.Length)] + extension;
        }

        return result;
    }
}
