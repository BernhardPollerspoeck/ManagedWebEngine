using System.Globalization;
using System.Text;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

// content, counter-reset, counter-increment, counter-set, quotes and the list-style shorthand (#1237). These arrive as
// unknown declarations with their text (taken out of AngleSharp's declaration factory, see AngleSharpCssParser).
internal static partial class DeclarationMapper
{
    private enum TokenKind : byte { String, Ident, Function, Integer, Other }

    private readonly record struct ContentToken(TokenKind Kind, string Value, string Arguments = "");

    /// <summary>
    /// content: none, normal, or a list of strings, counter(), counters(), open-quote, close-quote, no-open-quote and
    /// no-close-quote. One string alone is a <see cref="CssString"/>; anything else a space-separated <see cref="CssList"/>
    /// of strings, keywords and the functions "counter" and "counters" (a <see cref="CssCustomIdent"/>, the separator as
    /// <see cref="CssString"/>, and the list style as <see cref="CssKeyword"/>). Other values (url(), attr()) drop the declaration.
    /// </summary>
    private static CssValue? MapContent(string text)
    {
        if (Tokens(text) is not { Count: > 0 } tokens)
        {
            return null;
        }

        if (tokens is [{ Kind: TokenKind.Ident } single] && MapKeyword(single.Value) is CssKeyword { Value: Keyword.None or Keyword.Normal } keyword)
        {
            return keyword;
        }

        var items = new List<CssValue>(tokens.Count);
        foreach (var token in tokens)
        {
            switch (token.Kind)
            {
                case TokenKind.String:
                    items.Add(new CssString(token.Value));
                    break;
                case TokenKind.Ident when MapKeyword(token.Value) is CssKeyword { Value: Keyword.OpenQuote or Keyword.CloseQuote or Keyword.NoOpenQuote or Keyword.NoCloseQuote } quote:
                    items.Add(quote);
                    break;
                case TokenKind.Function when token.Value is "counter" or "counters" && CounterFunction(token) is { } counter:
                    items.Add(counter);
                    break;
                default:
                    return null;
            }
        }

        return items is [CssString only] ? only : new CssList(items, ListSeparator.Space);
    }

    // counter(name[, style]) or counters(name, "separator"[, style]).
    private static CssFunction? CounterFunction(ContentToken token)
    {
        var arguments = SplitTopLevel(token.Arguments, ',');
        var counters = token.Value == "counters";
        if (arguments.Count < (counters ? 2 : 1) || arguments.Count > (counters ? 3 : 2) || !IsCounterName(arguments[0]))
        {
            return null;
        }

        var result = new List<CssValue> { new CssCustomIdent(arguments[0]) };
        if (counters)
        {
            if (Tokens(arguments[1]) is not [{ Kind: TokenKind.String } separator])
            {
                return null;
            }

            result.Add(new CssString(separator.Value));
        }

        if (arguments.Count > result.Count)
        {
            if (MapKeyword(arguments[^1]) is not { } style || (style.Value != Keyword.None && ListStyleKeyword(style.Value) is null))
            {
                return null;
            }

            result.Add(style);
        }

        return new CssFunction(token.Value, result);
    }

    /// <summary>
    /// counter-reset, counter-increment, counter-set: none, or a space-separated <see cref="CssList"/> of the functions
    /// "counter" (name, optional <see cref="CssInteger"/>) and, for counter-reset only, "reversed" (the same arguments).
    /// </summary>
    private static CssValue? MapCounters(PropertyId id, string text)
    {
        if (Tokens(text) is not { Count: > 0 } tokens)
        {
            return null;
        }

        if (tokens is [{ Kind: TokenKind.Ident } none] && none.Value.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return new CssKeyword(Keyword.None);
        }

        var items = new List<CssValue>();
        for (var i = 0; i < tokens.Count; i++)
        {
            string name;
            var function = "counter";
            if (tokens[i].Kind == TokenKind.Ident && IsCounterName(tokens[i].Value))
            {
                name = tokens[i].Value;
            }
            else if (id == PropertyId.CounterReset && tokens[i] is { Kind: TokenKind.Function, Value: "reversed" } reversed
                && IsCounterName(reversed.Arguments.Trim()))
            {
                name = reversed.Arguments.Trim();
                function = "reversed";
            }
            else
            {
                return null;
            }

            var arguments = new List<CssValue> { new CssCustomIdent(name) };
            if (i + 1 < tokens.Count && tokens[i + 1].Kind == TokenKind.Integer)
            {
                arguments.Add(new CssInteger(int.Parse(tokens[i + 1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)));
                i++;
            }

            items.Add(new CssFunction(function, arguments));
        }

        return new CssList(items, ListSeparator.Space);
    }

    /// <summary>quotes: none, auto, or an even number of strings as a space-separated <see cref="CssList"/> of <see cref="CssString"/>.</summary>
    private static CssValue? MapQuotes(string text)
    {
        if (Tokens(text) is not { Count: > 0 } tokens)
        {
            return null;
        }

        if (tokens is [{ Kind: TokenKind.Ident } keyword])
        {
            return MapKeyword(keyword.Value) is CssKeyword { Value: Keyword.None or Keyword.Auto } value ? value : null;
        }

        return tokens.Count % 2 == 0 && tokens.All(t => t.Kind == TokenKind.String)
            ? new CssList(tokens.Select(t => (CssValue)new CssString(t.Value)).ToList(), ListSeparator.Space)
            : null;
    }

    // list-style: a type, a position and an image in any order; "none" sets whichever of type and image is not given.
    private static void AddListStyle(List<Declaration> result, string text, bool important, Url baseUrl)
    {
        if (WideKeyword(text) is { } wide)
        {
            result.Add(new Declaration(PropertyId.ListStyleType, wide, important));
            result.Add(new Declaration(PropertyId.ListStylePosition, wide, important));
            result.Add(new Declaration(PropertyId.ListStyleImage, wide, important));
            return;
        }

        CssValue? type = null, position = null, image = null;
        var nones = 0;
        foreach (var token in SplitTopLevel(text))
        {
            var lower = token.ToLowerInvariant();
            if (lower == "none")
            {
                nones++;
            }
            else if (position is null && lower is "inside" or "outside")
            {
                position = new CssKeyword(lower == "inside" ? Keyword.Inside : Keyword.Outside);
            }
            else if (image is null && (lower.StartsWith("url(", StringComparison.Ordinal) || lower.Contains("gradient(", StringComparison.Ordinal)))
            {
                if (MapImage(token, baseUrl) is not { } mapped)
                {
                    return;
                }

                image = mapped;
            }
            else if (type is null && MapKeyword(token) is { } keyword && ListStyleKeyword(keyword.Value) is not null)
            {
                type = keyword;
            }
            else
            {
                return;
            }
        }

        if (nones > 0 && type is not null && image is not null || nones > 2)
        {
            return;
        }

        if (nones > 0 && type is null)
        {
            type = new CssKeyword(Keyword.None);
            nones--;
        }

        if (nones > 0 && image is null)
        {
            image = new CssKeyword(Keyword.None);
            nones--;
        }

        if (nones > 0)
        {
            return;
        }

        result.Add(new Declaration(PropertyId.ListStyleType, type ?? new CssKeyword(Keyword.Disc), important));
        result.Add(new Declaration(PropertyId.ListStylePosition, position ?? new CssKeyword(Keyword.Outside), important));
        result.Add(new Declaration(PropertyId.ListStyleImage, image ?? new CssKeyword(Keyword.None), important));
    }

    // The list-style-type keywords the engine knows (none excluded).
    private static Keyword? ListStyleKeyword(Keyword keyword) => keyword is Keyword.Disc or Keyword.Circle or Keyword.Square
        or Keyword.Decimal or Keyword.LowerAlpha or Keyword.UpperAlpha or Keyword.LowerLatin or Keyword.UpperLatin
        or Keyword.LowerRoman or Keyword.UpperRoman or Keyword.DisclosureOpen or Keyword.DisclosureClosed ? keyword : null;

    // A <custom-ident> that may name a counter: not a CSS-wide keyword, not "none".
    private static bool IsCounterName(string name) =>
        IsIdent(name) && name.ToLowerInvariant() is not ("none" or "initial" or "inherit" or "unset" or "default" or "revert" or "revert-layer");

    // The tokens of a content-like value: strings (unescaped), identifiers, functions with their argument text, integers.
    private static List<ContentToken>? Tokens(string text)
    {
        var tokens = new List<ContentToken>();
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c is '"' or '\'')
            {
                if (ReadString(text, ref i) is not { } value)
                {
                    return null;
                }

                tokens.Add(new ContentToken(TokenKind.String, value));
                continue;
            }

            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]) && text[i] is not ('"' or '\'' or '('))
            {
                i++;
            }

            var word = text[start..i];
            if (i < text.Length && text[i] == '(')
            {
                var depth = 0;
                var open = i;
                for (; i < text.Length; i++)
                {
                    if (text[i] == '(')
                    {
                        depth++;
                    }
                    else if (text[i] == ')' && --depth == 0)
                    {
                        break;
                    }
                    else if (text[i] is '"' or '\'')
                    {
                        if (ReadString(text, ref i) is null)
                        {
                            return null;
                        }

                        i--;
                    }
                }

                if (i >= text.Length)
                {
                    return null;
                }

                tokens.Add(new ContentToken(TokenKind.Function, word.ToLowerInvariant(), text[(open + 1)..i]));
                i++;
                continue;
            }

            if (word.Length == 0)
            {
                return null;
            }

            var kind = int.TryParse(word, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ? TokenKind.Integer
                : IsIdent(word) ? TokenKind.Ident : TokenKind.Other;
            tokens.Add(new ContentToken(kind, word));
        }

        return tokens;
    }

    // A CSS string at text[i] (its quote), escapes resolved (CSS Syntax 3, §4.3.5); i ends after the closing quote.
    private static string? ReadString(string text, ref int i)
    {
        var quote = text[i++];
        var builder = new StringBuilder();
        while (i < text.Length)
        {
            var c = text[i++];
            if (c == quote)
            {
                return builder.ToString();
            }

            if (c is '\n')
            {
                return null;
            }

            if (c != '\\')
            {
                builder.Append(c);
                continue;
            }

            if (i >= text.Length)
            {
                break;
            }

            if (text[i] == '\n')
            {
                i++;
                continue;
            }

            var hex = 0;
            var code = 0;
            while (hex < 6 && i < text.Length && char.IsAsciiHexDigit(text[i]))
            {
                code = code * 16 + Convert.ToInt32(text[i].ToString(), 16);
                hex++;
                i++;
            }

            if (hex == 0)
            {
                builder.Append(text[i++]);
                continue;
            }

            if (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            builder.Append(code == 0 || code > 0x10FFFF || code is >= 0xD800 and <= 0xDFFF ? "�" : char.ConvertFromUtf32(code));
        }

        return builder.ToString();
    }
}
