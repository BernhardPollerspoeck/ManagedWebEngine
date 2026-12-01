using System.Text;
using AngleSharp.Text;

namespace ManagedWebEngine.Html.AngleSharp;

/// <summary>
/// The WHATWG encoding sniffing of the HTML standard ("determining the character encoding"): BOM, then the transport
/// charset, then the &lt;meta&gt; prescan of the first 1024 bytes, then the windows-1252 default.
/// Labels are resolved through AngleSharp's WHATWG label table.
/// </summary>
internal static class EncodingSniffer
{
    private const int PrescanLength = 1024;

    static EncodingSniffer() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    internal readonly record struct Result(Encoding Encoding, EncodingConfidence Confidence, int BomLength)
    {
        public string Name => WhatwgName(Encoding);
    }

    public static Result Sniff(ReadOnlySpan<byte> bytes, string? transportEncoding)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return new(TextEncoding.Utf8, EncodingConfidence.Certain, 3);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return new(TextEncoding.Utf16Be, EncodingConfidence.Certain, 2);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return new(TextEncoding.Utf16Le, EncodingConfidence.Certain, 2);
        }

        if (TryResolve(transportEncoding, out var transport))
        {
            return new(transport, EncodingConfidence.Certain, 0);
        }

        if (Prescan(bytes[..Math.Min(bytes.Length, PrescanLength)]) is { } label && TryResolve(label, out var declared))
        {
            // A UTF-16 declaration in an ASCII-compatible byte stream means UTF-8; x-user-defined means windows-1252.
            if (TextEncoding.IsUnicode(declared) && declared.WebName != TextEncoding.Utf8.WebName)
            {
                declared = TextEncoding.Utf8;
            }
            else if (label.Trim().Equals("x-user-defined", StringComparison.OrdinalIgnoreCase))
            {
                declared = TextEncoding.Windows1252;
            }

            return new(declared, EncodingConfidence.Tentative, 0);
        }

        return new(TextEncoding.Windows1252, EncodingConfidence.Tentative, 0);
    }

    private static bool TryResolve(string? label, out Encoding encoding)
    {
        encoding = TextEncoding.Utf8;
        var trimmed = label?.Trim();
        if (string.IsNullOrEmpty(trimmed) || !TextEncoding.IsSupported(trimmed))
        {
            return false;
        }

        encoding = TextEncoding.Resolve(trimmed);
        return true;
    }

    /// <summary>The canonical WHATWG name of an encoding, e.g. "UTF-8", "windows-1252", "ISO-8859-2".</summary>
    internal static string WhatwgName(Encoding encoding) => encoding.WebName.ToLowerInvariant() switch
    {
        "utf-8" => "UTF-8",
        "utf-16" => "UTF-16LE",
        "utf-16be" or "unicodefffe" => "UTF-16BE",
        "shift_jis" => "Shift_JIS",
        "gb2312" or "gbk" => "GBK",
        "big5" => "Big5",
        "ibm866" or "cp866" => "IBM866",
        var name when name.StartsWith("iso-", StringComparison.Ordinal)
                   || name.StartsWith("koi8-", StringComparison.Ordinal)
                   || name.StartsWith("euc-", StringComparison.Ordinal) => name.ToUpperInvariant(),
        var name => name,
    };

    // "Prescan a byte stream to determine its encoding" (HTML standard 13.2.3.2), returning the label found or null.
    internal static string? Prescan(ReadOnlySpan<byte> input)
    {
        var position = 0;
        while (position < input.Length)
        {
            var rest = input[position..];
            if (rest.StartsWith("<!--"u8))
            {
                var end = rest[2..].IndexOf("-->"u8);
                if (end < 0)
                {
                    return null;
                }

                position += 2 + end + 3;
                continue;
            }

            if (rest.Length >= 6 && AsciiEqualsIgnoreCase(rest[..5], "<meta"u8) && (IsSpace(rest[5]) || rest[5] == '/'))
            {
                position += 6;
                if (CheckMeta(input, ref position) is { } label)
                {
                    return label;
                }

                continue;
            }

            if (rest.Length >= 2 && rest[0] == '<' && (char.IsAsciiLetter((char)rest[1]) || (rest[1] == '/' && rest.Length >= 3 && char.IsAsciiLetter((char)rest[2]))))
            {
                // A start or end tag: skip its name and attributes.
                position += rest[1] == '/' ? 2 : 1;
                while (position < input.Length && !IsSpace(input[position]) && input[position] != '>')
                {
                    position++;
                }

                while (GetAttribute(input, ref position) is not null)
                {
                }

                continue;
            }

            if (rest.StartsWith("<!"u8) || rest.StartsWith("</"u8) || rest.StartsWith("<?"u8))
            {
                var end = rest.IndexOf((byte)'>');
                if (end < 0)
                {
                    return null;
                }

                position += end + 1;
                continue;
            }

            position++;
        }

        return null;
    }

    private static string? CheckMeta(ReadOnlySpan<byte> input, ref int position)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool gotPragma = false;
        bool? needPragma = null;
        string? charset = null;
        while (GetAttribute(input, ref position) is var (name, value))
        {
            if (!seen.Add(name))
            {
                continue;
            }

            switch (name)
            {
                case "http-equiv":
                    gotPragma |= value == "content-type";
                    break;
                case "content":
                    if (charset is null && ExtractCharsetFromContent(value) is { } fromContent)
                    {
                        charset = fromContent;
                        needPragma = true;
                    }

                    break;
                case "charset":
                    charset = value;
                    needPragma = false;
                    break;
            }
        }

        if (needPragma is null || (needPragma == true && !gotPragma))
        {
            return null;
        }

        return charset;
    }

    // "Get an attribute" of the prescan; null when there is none (at '>' or the end).
    private static (string Name, string Value)? GetAttribute(ReadOnlySpan<byte> input, ref int position)
    {
        while (position < input.Length && (IsSpace(input[position]) || input[position] == '/'))
        {
            position++;
        }

        if (position >= input.Length || input[position] == '>')
        {
            return null;
        }

        var name = new StringBuilder();
        var value = new StringBuilder();
        while (true)
        {
            if (position >= input.Length)
            {
                return null;
            }

            var b = input[position];
            if (b == '=' && name.Length > 0)
            {
                position++;
                goto Value;
            }

            if (IsSpace(b))
            {
                break;
            }

            if (b is (byte)'/' or (byte)'>')
            {
                return (name.ToString(), string.Empty);
            }

            name.Append(ToLowerAscii(b));
            position++;
        }

        while (position < input.Length && IsSpace(input[position]))
        {
            position++;
        }

        if (position >= input.Length || input[position] != '=')
        {
            return (name.ToString(), string.Empty);
        }

        position++;
    Value:
        while (position < input.Length && IsSpace(input[position]))
        {
            position++;
        }

        if (position >= input.Length)
        {
            return null;
        }

        if (input[position] is (byte)'"' or (byte)'\'')
        {
            var quote = input[position++];
            while (position < input.Length && input[position] != quote)
            {
                value.Append(ToLowerAscii(input[position++]));
            }

            if (position >= input.Length)
            {
                return null;
            }

            position++;
            return (name.ToString(), value.ToString());
        }

        if (input[position] == '>')
        {
            return (name.ToString(), string.Empty);
        }

        while (position < input.Length && !IsSpace(input[position]) && input[position] != '>')
        {
            value.Append(ToLowerAscii(input[position++]));
        }

        return position >= input.Length ? null : (name.ToString(), value.ToString());
    }

    // "Extract a character encoding from a meta element" (the content attribute).
    internal static string? ExtractCharsetFromContent(string content)
    {
        var position = 0;
        while (true)
        {
            var index = content.IndexOf("charset", position, StringComparison.OrdinalIgnoreCase);
            if (index < 0)
            {
                return null;
            }

            position = index + 7;
            while (position < content.Length && IsSpace((byte)content[position]))
            {
                position++;
            }

            if (position >= content.Length || content[position] != '=')
            {
                continue;
            }

            position++;
            while (position < content.Length && IsSpace((byte)content[position]))
            {
                position++;
            }

            if (position >= content.Length)
            {
                return null;
            }

            if (content[position] is '"' or '\'')
            {
                var quote = content[position];
                var end = content.IndexOf(quote, position + 1);
                return end < 0 ? null : content[(position + 1)..end];
            }

            var stop = position;
            while (stop < content.Length && !IsSpace((byte)content[stop]) && content[stop] != ';')
            {
                stop++;
            }

            return content[position..stop];
        }
    }

    private static bool AsciiEqualsIgnoreCase(ReadOnlySpan<byte> left, ReadOnlySpan<byte> lowerRight)
    {
        for (var i = 0; i < left.Length; i++)
        {
            if (ToLowerAscii(left[i]) != lowerRight[i])
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsSpace(byte b) => b is 0x09 or 0x0A or 0x0C or 0x0D or 0x20;

    private static char ToLowerAscii(byte b) => b is >= (byte)'A' and <= (byte)'Z' ? (char)(b | 0x20) : (char)b;
}
