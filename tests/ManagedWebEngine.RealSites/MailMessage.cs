using System.Text;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.RealSites;

/// <summary>An embedded part of a mail: its MIME type and its decoded bytes, named by its Content-ID.</summary>
internal sealed record MailPart(string MimeType, byte[] Data);

/// <summary>
/// A mail of the mail corpus (#1491), taken apart as far as the check needs: its subject, the HTML part (the first text/html
/// part, decoded by its transfer encoding and charset) and the parts with a Content-ID, which the HTML names as <c>cid:</c>.
/// Only what the corpus uses: multipart/alternative, related and mixed (nested), base64, quoted-printable, 7bit and 8bit, the
/// charsets .NET knows, encoded words in the subject. Not a general mail parser.
/// </summary>
internal sealed partial record MailMessage(string Subject, string Html, IReadOnlyDictionary<string, MailPart> Parts)
{
    static MailMessage() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    public static MailMessage Parse(byte[] eml)
    {
        string? html = null;
        var parts = new Dictionary<string, MailPart>(StringComparer.OrdinalIgnoreCase);
        var (headers, body) = SplitEntity(eml);
        Walk(headers, body, ref html, parts);
        return new MailMessage(DecodeWords(Header(headers, "Subject") ?? ""), html ?? throw new FormatException("The mail has no text/html part."), parts);
    }

    /// <summary>
    /// The HTML as Chromium gets it: every <c>cid:</c> URL of a part the mail has becomes a data: URL of that part, since
    /// Chromium has no host that answers cid:. A cid: URL of a part the mail does not have stays as it is (it fails, as in the engine).
    /// </summary>
    public string HtmlWithDataUrls() => CidUrl().Replace(Html, match =>
        Parts.TryGetValue(Uri.UnescapeDataString(match.Groups[1].Value), out var part)
            ? $"data:{part.MimeType};base64,{Convert.ToBase64String(part.Data)}"
            : match.Value);

    private static void Walk(IReadOnlyList<KeyValuePair<string, string>> headers, byte[] body, ref string? html,
        Dictionary<string, MailPart> parts)
    {
        var (type, parameters) = ContentType(Header(headers, "Content-Type") ?? "text/plain");
        if (type.StartsWith("multipart/", StringComparison.Ordinal) && parameters.TryGetValue("boundary", out var boundary))
        {
            foreach (var child in SplitMultipart(body, boundary))
            {
                var (childHeaders, childBody) = SplitEntity(child);
                Walk(childHeaders, childBody, ref html, parts);
            }

            return;
        }

        var data = Decode(body, Header(headers, "Content-Transfer-Encoding"));
        // The first text/html part is the mail's HTML, also with a Content-ID (the root of multipart/related may have one, RFC 2387).
        if (type == "text/html" && html is null)
        {
            html = Charset(parameters).GetString(data);
        }

        if (Header(headers, "Content-ID") is { } id)
        {
            parts[id.Trim().TrimStart('<').TrimEnd('>')] = new MailPart(type, data);
        }
    }

    private static Encoding Charset(Dictionary<string, string> parameters) =>
        parameters.TryGetValue("charset", out var name) ? Encoding.GetEncoding(name) : Encoding.UTF8;

    /// <summary>The headers (folded lines joined) and the body of an entity; the headers end at the first empty line.</summary>
    private static (IReadOnlyList<KeyValuePair<string, string>> Headers, byte[] Body) SplitEntity(byte[] entity)
    {
        var end = -1;
        var bodyStart = entity.Length;
        for (var i = 0; i < entity.Length; i++)
        {
            if (entity[i] == '\n' && i + 1 < entity.Length && (entity[i + 1] == '\n' || (entity[i + 1] == '\r' && i + 2 < entity.Length && entity[i + 2] == '\n')))
            {
                end = i;
                bodyStart = entity[i + 1] == '\n' ? i + 2 : i + 3;
                break;
            }
        }

        var head = Encoding.Latin1.GetString(entity, 0, end < 0 ? entity.Length : end);
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var line in head.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t') && headers.Count > 0)
            {
                headers[^1] = new(headers[^1].Key, headers[^1].Value + " " + line.Trim());
            }
            else if (line.IndexOf(':') is > 0 and var colon)
            {
                headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        return (headers, entity.AsSpan(Math.Min(bodyStart, entity.Length)).ToArray());
    }

    private static string? Header(IReadOnlyList<KeyValuePair<string, string>> headers, string name) =>
        headers.Where(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Select(h => h.Value).FirstOrDefault();

    /// <summary>The media type in lower case and its parameters (quotes removed, names in lower case).</summary>
    private static (string Type, Dictionary<string, string> Parameters) ContentType(string value)
    {
        var pieces = value.Split(';');
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var piece in pieces.Skip(1))
        {
            if (piece.IndexOf('=') is > 0 and var equals)
            {
                parameters[piece[..equals].Trim()] = piece[(equals + 1)..].Trim().Trim('"');
            }
        }

        return (pieces[0].Trim().ToLowerInvariant(), parameters);
    }

    /// <summary>The parts between the boundary lines (the preamble and the epilogue left out).</summary>
    private static IEnumerable<byte[]> SplitMultipart(byte[] body, string boundary)
    {
        var text = Encoding.Latin1.GetString(body);
        var delimiter = "--" + boundary;
        var lines = text.Split('\n');
        StringBuilder? current = null;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd('\r');
            if (line == delimiter || line == delimiter + "--")
            {
                if (current is not null)
                {
                    yield return Encoding.Latin1.GetBytes(current.ToString());
                }

                if (line.EndsWith("--", StringComparison.Ordinal) && line.Length == delimiter.Length + 2)
                {
                    yield break;
                }

                current = new StringBuilder();
                continue;
            }

            current?.Append(line).Append('\n');
        }

        if (current is not null)
        {
            yield return Encoding.Latin1.GetBytes(current.ToString());
        }
    }

    /// <summary>The bytes of a body by its Content-Transfer-Encoding: base64, quoted-printable, or as they are.</summary>
    private static byte[] Decode(byte[] body, string? transferEncoding) => transferEncoding?.Trim().ToLowerInvariant() switch
    {
        "base64" => Convert.FromBase64String(new string([.. Encoding.Latin1.GetString(body).Where(c => !char.IsWhiteSpace(c))])),
        "quoted-printable" => QuotedPrintable(Encoding.Latin1.GetString(body)),
        _ => body,
    };

    private static byte[] QuotedPrintable(string text)
    {
        var bytes = new List<byte>(text.Length);
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        for (var l = 0; l < lines.Length; l++)
        {
            var line = lines[l].TrimEnd(' ', '\t');
            var soft = line.EndsWith('=');
            if (soft)
            {
                line = line[..^1];
            }

            for (var i = 0; i < line.Length; i++)
            {
                if (line[i] == '=' && i + 2 < line.Length && Uri.IsHexDigit(line[i + 1]) && Uri.IsHexDigit(line[i + 2]))
                {
                    bytes.Add(Convert.ToByte(line.Substring(i + 1, 2), 16));
                    i += 2;
                }
                else
                {
                    bytes.Add((byte)line[i]);
                }
            }

            if (!soft && l < lines.Length - 1)
            {
                bytes.Add((byte)'\n');
            }
        }

        return [.. bytes];
    }

    /// <summary>Encoded words (RFC 2047, B and Q) of a header.</summary>
    private static string DecodeWords(string value) => EncodedWord().Replace(BetweenWords().Replace(value, "?==?"), match =>
    {
        var encoding = Encoding.GetEncoding(match.Groups[1].Value);
        var text = match.Groups[3].Value;
        return match.Groups[2].Value.ToUpperInvariant() == "B"
            ? encoding.GetString(Convert.FromBase64String(text))
            : encoding.GetString(QuotedPrintable(text.Replace('_', ' ')));
    });

    [GeneratedRegex(@"=\?([^?]+)\?([BbQq])\?([^?]*)\?=")]
    private static partial Regex EncodedWord();

    // The white space between two encoded words, which is not part of the text.
    [GeneratedRegex(@"\?=\s+=\?")]
    private static partial Regex BetweenWords();

    [GeneratedRegex(@"cid:([^""'\s)>]+)", RegexOptions.IgnoreCase)]
    private static partial Regex CidUrl();
}
