using System.Text;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// Hides the selectors AngleSharp.Css drops or mangles from it (#1234): <c>:has()</c> (its serialisation loses the
/// combinators of the relative selectors), <c>:lang()</c> with several or quoted ranges, <c>:user-valid</c>,
/// <c>:user-invalid</c>, <c>::placeholder</c>, <c>:autofill</c> and <c>:-webkit-autofill</c> (#1392), <c>:state()</c> (#1307) and <c>::part()</c> (#1306) (dropped as unknown). Before AngleSharp parses a selector, each of them becomes a
/// class whose name carries the original text in hex (<c>._mwe_…</c>); <see cref="SelectorMapper"/> turns such a class back
/// into the selector, and <see cref="DecodeText"/> restores the selector text for the inspector.
/// </summary>
internal static partial class SelectorEncoding
{
    private const string Prefix = "_mwe_";

    private static readonly string[] Functional = ["has(", "lang(", "state(", ":part("];
    private static readonly string[] Plain = ["user-valid", "user-invalid", ":placeholder", "autofill", "-webkit-autofill"];

    /// <summary>The original pseudo-class or pseudo-element text a class of this encoding stands for, else null.</summary>
    public static string? Decode(string className)
    {
        if (!className.StartsWith(Prefix, StringComparison.Ordinal) || (className.Length - Prefix.Length) % 2 != 0)
        {
            return null;
        }

        try
        {
            return Encoding.UTF8.GetString(Convert.FromHexString(className.AsSpan(Prefix.Length)));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The selector text with every encoded class written as the original again.</summary>
    public static string DecodeText(string text) =>
        text.Contains(Prefix, StringComparison.Ordinal) ? EncodedClass().Replace(text, m => Decode(m.Value[1..]) ?? m.Value) : text;

    /// <summary>Encodes the selectors of a style sheet: the preludes of style rules, not declarations or at-rule preludes.</summary>
    public static string EncodeSheet(string css)
    {
        if (!NeedsEncoding(css))
        {
            return css;
        }

        var result = new StringBuilder(css.Length);
        // True for each open block whose content are declarations (a style rule's block or an at-rule's other than a group).
        var blocks = new Stack<bool>();
        var preludeStart = 0;
        var copied = 0;
        for (var i = 0; i < css.Length; i++)
        {
            var c = css[i];
            if (c == '/' && i + 1 < css.Length && css[i + 1] == '*')
            {
                var end = css.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = end < 0 ? css.Length : end + 1;
                continue;
            }

            if (c is '"' or '\'')
            {
                i = SkipString(css, i);
                continue;
            }

            if (c == '\\')
            {
                i++;
                continue;
            }

            var inDeclarations = blocks.Count > 0 && blocks.Peek();
            if (c == '{')
            {
                var prelude = css[preludeStart..i];
                var trimmed = prelude.TrimStart();
                var isAtRule = trimmed.StartsWith('@');
                if (!inDeclarations && !isAtRule)
                {
                    result.Append(css, copied, preludeStart - copied).Append(EncodeSelector(prelude));
                    copied = i;
                }

                blocks.Push(inDeclarations || !isAtRule || !IsGroupRule(trimmed));
                preludeStart = i + 1;
            }
            else if (c == '}')
            {
                if (blocks.Count > 0)
                {
                    blocks.Pop();
                }

                preludeStart = i + 1;
            }
            else if (c == ';' && !inDeclarations)
            {
                preludeStart = i + 1;
            }
        }

        return result.Append(css, copied, css.Length - copied).ToString();
    }

    private static bool IsGroupRule(string prelude) =>
        prelude.StartsWith("@media", StringComparison.OrdinalIgnoreCase) || prelude.StartsWith("@supports", StringComparison.OrdinalIgnoreCase)
        || prelude.StartsWith("@layer", StringComparison.OrdinalIgnoreCase) || prelude.StartsWith("@container", StringComparison.OrdinalIgnoreCase)
        || prelude.StartsWith("@document", StringComparison.OrdinalIgnoreCase) || prelude.StartsWith("@scope", StringComparison.OrdinalIgnoreCase);

    /// <summary>Encodes the pseudo-classes and pseudo-elements AngleSharp cannot keep in one selector (list).</summary>
    public static string EncodeSelector(string text)
    {
        if (!NeedsEncoding(text))
        {
            return text;
        }

        var result = new StringBuilder(text.Length + 32);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c is '"' or '\'')
            {
                var end = SkipString(text, i);
                result.Append(text, i, Math.Min(end, text.Length - 1) - i + 1);
                i = end;
                continue;
            }

            if (c == '\\' && i + 1 < text.Length)
            {
                result.Append(c).Append(text[i + 1]);
                i++;
                continue;
            }

            if (c == ':' && Match(text, i + 1) is { } length)
            {
                var original = text.Substring(i, length + 1);
                result.Append('.').Append(Prefix).Append(Convert.ToHexStringLower(Encoding.UTF8.GetBytes(original)));
                i += length;
                continue;
            }

            result.Append(c);
        }

        return result.ToString();
    }

    private static bool NeedsEncoding(string text) =>
        text.Contains(":has(", StringComparison.OrdinalIgnoreCase) || text.Contains(":lang(", StringComparison.OrdinalIgnoreCase)
        || text.Contains(":user-", StringComparison.OrdinalIgnoreCase) || text.Contains("::placeholder", StringComparison.OrdinalIgnoreCase)
        || text.Contains(":state(", StringComparison.OrdinalIgnoreCase) || text.Contains("::part(", StringComparison.OrdinalIgnoreCase)
        || text.Contains("autofill", StringComparison.OrdinalIgnoreCase);

    // The length of the pseudo-class (after its colon) to encode at start, or null.
    private static int? Match(string text, int start)
    {
        foreach (var name in Functional)
        {
            if (string.Compare(text, start, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                var close = ClosingParenthesis(text, start + name.Length);
                return close < 0 ? null : close - start + 1;
            }
        }

        foreach (var name in Plain)
        {
            var end = start + name.Length;
            if (string.Compare(text, start, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) == 0
                && (end >= text.Length || !(char.IsLetterOrDigit(text[end]) || text[end] is '-' or '_' or '(')))
            {
                return name.Length;
            }
        }

        return null;
    }

    private static int ClosingParenthesis(string text, int start)
    {
        var depth = 1;
        for (var i = start; i < text.Length; i++)
        {
            switch (text[i])
            {
                case '"' or '\'':
                    i = SkipString(text, i);
                    break;
                case '\\':
                    i++;
                    break;
                case '(':
                    depth++;
                    break;
                case ')' when --depth == 0:
                    return i;
            }
        }

        return -1;
    }

    // The index of the closing quote of the string starting at start (the last index if it is not closed).
    private static int SkipString(string text, int start)
    {
        var quote = text[start];
        for (var i = start + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == quote || text[i] == '\n')
            {
                return i;
            }
        }

        return text.Length - 1;
    }

    [GeneratedRegex(@"\._mwe_[0-9a-f]+")]
    private static partial Regex EncodedClass();
}
