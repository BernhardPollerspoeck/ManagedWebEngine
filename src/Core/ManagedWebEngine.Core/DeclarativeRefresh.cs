using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The parsing of the HTML "shared declarative refresh steps" (#1293): the content of <c>&lt;meta http-equiv="refresh"&gt;</c> and
/// the value of the <c>Refresh</c> response header, "5", "5; url=/next", "5, /next", "0;URL='/next'".
/// </summary>
internal static class DeclarativeRefresh
{
    /// <summary>The longest delay the engine waits (about 24 days, what a timer can hold); a longer one is cut to it.</summary>
    private const double MaxSeconds = int.MaxValue / 1000.0;

    /// <summary>
    /// Parses <paramref name="input"/>. False when the content is invalid (no leading number, an unknown character after it,
    /// or a URL that does not parse against <paramref name="documentUrl"/>); the refresh is ignored then. The target is the
    /// document's own URL without a URL part.
    /// </summary>
    public static bool TryParse(string input, Url documentUrl, out TimeSpan delay, out Url target)
    {
        delay = TimeSpan.Zero;
        target = documentUrl;
        var position = 0;
        SkipWhitespace(input, ref position);

        var digits = position;
        while (position < input.Length && input[position] is >= '0' and <= '9')
        {
            position++;
        }

        if (position == digits)
        {
            // No number: only ".5" (a time of 0) goes on.
            if (position >= input.Length || input[position] != '.')
            {
                return false;
            }
        }
        else
        {
            var seconds = double.Parse(input.AsSpan(digits, position - digits), System.Globalization.CultureInfo.InvariantCulture);
            delay = TimeSpan.FromSeconds(Math.Min(seconds, MaxSeconds));
        }

        // The fraction and further dots and digits are ignored.
        while (position < input.Length && input[position] is >= '0' and <= '9' or '.')
        {
            position++;
        }

        if (position < input.Length)
        {
            if (input[position] is not (';' or ',') && !IsWhitespace(input[position]))
            {
                return false;
            }

            SkipWhitespace(input, ref position);
            if (position < input.Length && input[position] is ';' or ',')
            {
                position++;
            }

            SkipWhitespace(input, ref position);
        }

        if (position >= input.Length)
        {
            return true;
        }

        // An optional "url=" (any case, blanks around the =); without all of it the rest is the URL.
        var start = position;
        if (!SkipLetter(input, ref position, 'u') || !SkipLetter(input, ref position, 'r') || !SkipLetter(input, ref position, 'l'))
        {
            position = start;
        }
        else
        {
            SkipWhitespace(input, ref position);
            if (position < input.Length && input[position] == '=')
            {
                position++;
                SkipWhitespace(input, ref position);
            }
            else
            {
                position = start;
            }
        }

        char? quote = null;
        if (position < input.Length && (input[position] == '\'' || input[position] == '"'))
        {
            quote = input[position];
            position++;
        }

        var urlText = input[position..];
        if (quote is { } closing && urlText.IndexOf(closing) is var end and >= 0)
        {
            urlText = urlText[..end];
        }

        if (urlText.Length == 0)
        {
            return true;
        }

        if (!Url.TryParse(urlText, documentUrl, out var parsed))
        {
            return false;
        }

        target = parsed!;
        return true;
    }

    /// <summary>
    /// True for the schemes a navigation fetches (the fetch schemes): a refresh to <c>javascript:</c> or any other scheme is
    /// ignored.
    /// </summary>
    public static bool IsFetchScheme(Url url) => url.Scheme is "http" or "https" or "file" or "data" or "blob" or "about";

    private static bool SkipLetter(string input, ref int position, char letter)
    {
        if (position < input.Length && char.ToLowerInvariant(input[position]) == letter)
        {
            position++;
            return true;
        }

        return false;
    }

    private static bool IsWhitespace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    private static void SkipWhitespace(string input, ref int position)
    {
        while (position < input.Length && IsWhitespace(input[position]))
        {
            position++;
        }
    }
}
