using System.Text;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The text pass in front of AngleSharp.Css for what it drops (#1242): CSS Nesting 1 and the container query units.
/// <para>
/// <see cref="Flatten"/> expands nested style rules into plain ones: every nested selector becomes the expanded selector
/// with <c>&amp;</c> replaced by <c>:is(parent)</c> (a relative selector without <c>&amp;</c> gets <c>:is(parent)</c> and a
/// descendant combinator, or its own leading combinator, in front), so it matches and weighs as the nesting selector does.
/// The declarations of a style rule stay in source order around its nested rules (each run of them becomes a rule of the
/// parent's selector), and @media, @supports, @layer and @container inside a style rule wrap the parent's selector around
/// their content. Rules are padded with line breaks to their source line, so the inspector's lines stay right. A sheet
/// without nesting is returned unchanged.
/// </para>
/// <para>
/// <see cref="HideContainerUnits"/> hands cqw, cqh, cqi, cqb, cqmin and cqmax to AngleSharp as dvw, dvh, lvw, lvh, dvmin and
/// dvmax, which it keeps and the engine reads back as the container query units (DeclarationMapper); real dv*/lv* lengths,
/// which the engine does not support, get a unit AngleSharp drops, as it did before.
/// </para>
/// </summary>
internal static partial class CssNesting
{
    private static readonly string[] GroupingRules = ["media", "supports", "layer", "container"];

    [GeneratedRegex(@"(?<![\w.\-])([+-]?(?:\d*\.)?\d+(?:e[+-]?\d+)?)(cqw|cqh|cqi|cqb|cqmin|cqmax|dvw|dvh|lvw|lvh|dvmin|dvmax)(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex ContainerUnit();

    /// <summary>The text with the container query units renamed (outside strings and comments).</summary>
    public static string HideContainerUnits(string text)
    {
        if (!text.Contains("cq", StringComparison.OrdinalIgnoreCase) && !text.Contains("vw", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("vh", StringComparison.OrdinalIgnoreCase) && !text.Contains("vm", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        var builder = new StringBuilder(text.Length);
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var end = SkipStringOrComment(text, i);
            if (end == i)
            {
                end = SkipUrl(text, i);
            }

            if (end == i)
            {
                continue;
            }

            builder.Append(ContainerUnit().Replace(text[start..i], Rename));
            builder.Append(text, i, end - i);
            start = end;
            i = end - 1;
        }

        builder.Append(ContainerUnit().Replace(text[start..], Rename));
        return builder.ToString();
    }

    // The end of an unquoted url( ... ) that starts at index (its text is a URL, not tokens), or index itself.
    private static int SkipUrl(string text, int index)
    {
        if (index + 4 > text.Length || string.Compare(text, index, "url(", 0, 4, StringComparison.OrdinalIgnoreCase) != 0
            || (index > 0 && (char.IsAsciiLetterOrDigit(text[index - 1]) || text[index - 1] is '-' or '_')))
        {
            return index;
        }

        var close = text.IndexOf(')', index + 4);
        return close < 0 ? text.Length : close + 1;
    }

    [GeneratedRegex(@"(?<![\w.\-])([+-]?(?:\d*\.)?\d+(?:e[+-]?\d+)?)(_?)(dvw|dvh|lvw|lvh|dvmin|dvmax)(?![\w-])", RegexOptions.IgnoreCase)]
    private static partial Regex HiddenUnit();

    /// <summary>
    /// The text as written again: the units <see cref="HideContainerUnits"/> renamed get their names back. For the token
    /// text the engine keeps (custom properties, values with var()), so it reads back as written and is hidden again when
    /// it is parsed after substitution.
    /// </summary>
    public static string ShowContainerUnits(string text)
    {
        if (!text.Contains("vw", StringComparison.OrdinalIgnoreCase) && !text.Contains("vh", StringComparison.OrdinalIgnoreCase)
            && !text.Contains("vm", StringComparison.OrdinalIgnoreCase))
        {
            return text;
        }

        return HiddenUnit().Replace(text, match => match.Groups[1].Value + (match.Groups[2].Length > 0
            ? match.Groups[3].Value
            : match.Groups[3].Value.ToLowerInvariant() switch
            {
                "dvw" => "cqw",
                "dvh" => "cqh",
                "lvw" => "cqi",
                "lvh" => "cqb",
                "dvmin" => "cqmin",
                _ => "cqmax",
            }));
    }

    private static string Rename(Match match)
    {
        var unit = match.Groups[2].Value.ToLowerInvariant() switch
        {
            "cqw" => "dvw",
            "cqh" => "dvh",
            "cqi" => "lvw",
            "cqb" => "lvh",
            "cqmin" => "dvmin",
            "cqmax" => "dvmax",
            var other => "_" + other,
        };
        return match.Groups[1].Value + unit;
    }

    /// <summary>The sheet with its nested rules expanded; the same string if it has none.</summary>
    public static string Flatten(string text)
    {
        if (!HasNesting(text))
        {
            return text;
        }

        var flattener = new Flattener(text);
        flattener.Rules(0, text.Length, null);
        return flattener.Nested ? flattener.Output.ToString() : text;
    }

    /// <summary>
    /// One pass over the text, without building anything: true if a block opens directly inside a style rule's block
    /// (nesting). Blocks of other at-rules (@keyframes, @page, @font-feature-values, ...) are skipped as a whole.
    /// </summary>
    internal static bool HasNesting(string text)
    {
        // The kinds of the open blocks: 0 style rule, 1 grouping at-rule (its content is a rule list), 2 other at-rule.
        var open = new Stack<byte>();
        var preludeIsAtRule = false;
        var preludeStarted = false;
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var end = SkipStringOrComment(text, i);
            if (end != i)
            {
                preludeStarted = true;
                i = end - 1;
                continue;
            }

            var c = text[i];
            switch (c)
            {
                case '\\':
                    preludeStarted = true;
                    i++;
                    continue;
                case '(' or '[':
                    depth++;
                    continue;
                case ')' or ']':
                    depth = Math.Max(0, depth - 1);
                    continue;
                case '{':
                    var parent = open.Count == 0 ? (byte)1 : open.Peek();
                    if (parent == 0)
                    {
                        return true;
                    }

                    byte kind = parent == 2 ? (byte)2 : !preludeIsAtRule ? (byte)0 : IsGroupingAt(text, i) ? (byte)1 : (byte)2;
                    open.Push(kind);
                    preludeStarted = false;
                    depth = 0;
                    continue;
                case '}':
                    if (open.Count > 0)
                    {
                        open.Pop();
                    }

                    preludeStarted = false;
                    depth = 0;
                    continue;
                case ';':
                    if (depth == 0)
                    {
                        preludeStarted = false;
                    }

                    continue;
            }

            if (!preludeStarted && !char.IsWhiteSpace(c))
            {
                preludeStarted = true;
                preludeIsAtRule = c == '@';
            }
        }

        return false;
    }

    // Whether the at-rule whose block opens at index is one of the grouping rules (its prelude starts after the last
    // ';', '{' or '}' before it).
    private static bool IsGroupingAt(string text, int open)
    {
        var start = text.LastIndexOfAny(['{', '}', ';'], Math.Max(0, open - 1)) + 1;
        var at = text.IndexOf('@', start, open - start);
        if (at < 0)
        {
            return false;
        }

        var nameEnd = at + 1;
        while (nameEnd < open && (char.IsAsciiLetterOrDigit(text[nameEnd]) || text[nameEnd] == '-'))
        {
            nameEnd++;
        }

        return GroupingRules.Contains(text[(at + 1)..nameEnd], StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// The selector list of a nested rule against its parent's selector list (null at the top level, where <c>&amp;</c> is
    /// <c>:scope</c>, the root).
    /// </summary>
    internal static string Resolve(string selectors, string? parent)
    {
        var replacement = parent is null ? ":root" : ":is(" + parent + ")";
        var result = new StringBuilder();
        foreach (var part in SplitTopLevel(selectors, ','))
        {
            var selector = part.Trim();
            if (selector.Length == 0)
            {
                continue;
            }

            if (result.Length > 0)
            {
                result.Append(", ");
            }

            if (ContainsNesting(selector))
            {
                AppendReplaced(result, selector, replacement);
            }
            else if (parent is null)
            {
                result.Append(selector);
            }
            else
            {
                // A leading combinator (> + ~) stays; without one it is the descendant combinator.
                result.Append(replacement).Append(' ').Append(selector);
            }
        }

        return result.ToString();
    }

    private static bool ContainsNesting(string selector)
    {
        for (var i = 0; i < selector.Length; i++)
        {
            var end = SkipStringOrComment(selector, i);
            if (end != i)
            {
                i = end - 1;
            }
            else if (selector[i] == '\\')
            {
                i++;
            }
            else if (selector[i] == '&')
            {
                return true;
            }
        }

        return false;
    }

    private static void AppendReplaced(StringBuilder result, string selector, string replacement)
    {
        for (var i = 0; i < selector.Length; i++)
        {
            var end = SkipStringOrComment(selector, i);
            if (end != i)
            {
                result.Append(selector, i, end - i);
                i = end - 1;
            }
            else if (selector[i] == '\\' && i + 1 < selector.Length)
            {
                result.Append(selector, i, 2);
                i++;
            }
            else if (selector[i] == '&')
            {
                result.Append(replacement);
            }
            else
            {
                result.Append(selector[i]);
            }
        }
    }

    private static List<string> SplitTopLevel(string text, char separator)
    {
        var parts = new List<string>();
        var depth = 0;
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var end = SkipStringOrComment(text, i);
            if (end != i)
            {
                i = end - 1;
                continue;
            }

            switch (text[i])
            {
                case '\\':
                    i++;
                    break;
                case '(' or '[':
                    depth++;
                    break;
                case ')' or ']':
                    depth = Math.Max(0, depth - 1);
                    break;
                default:
                    if (text[i] == separator && depth == 0)
                    {
                        parts.Add(text[start..i]);
                        start = i + 1;
                    }

                    break;
            }
        }

        parts.Add(text[start..]);
        return parts;
    }

    // The end of the string or comment that starts at index, or index itself when none starts there.
    private static int SkipStringOrComment(string text, int index)
    {
        var c = text[index];
        if (c == '/' && index + 1 < text.Length && text[index + 1] == '*')
        {
            var end = text.IndexOf("*/", index + 2, StringComparison.Ordinal);
            return end < 0 ? text.Length : end + 2;
        }

        if (c is '"' or '\'')
        {
            var j = index + 1;
            while (j < text.Length && text[j] != c && text[j] != '\n')
            {
                j += text[j] == '\\' ? 2 : 1;
            }

            return Math.Min(j + 1, text.Length);
        }

        return index;
    }

    private sealed class Flattener(string text)
    {
        private readonly string _text = text;
        private int _outputLine = 1;

        // The source line at _lineIndex, moved forward (or back) on every PadTo instead of counting from the start.
        private int _lineIndex;
        private int _line = 1;

        public StringBuilder Output { get; } = new(text.Length + 64);

        /// <summary>True once a style rule held a nested rule.</summary>
        public bool Nested { get; private set; }

        // The items of a rule list from start to end (exclusive): at-rule statements, at-rules with blocks and style rules.
        // With a parent (the content of a grouping rule inside a style rule) declarations are allowed too.
        public void Rules(int start, int end, string? parent)
        {
            var i = start;
            var declarations = new List<(int Start, int End)>();
            while (true)
            {
                i = SkipSpaceAndComments(i, end);
                if (i >= end)
                {
                    break;
                }

                var (stop, isBlock) = ItemEnd(i, end);
                if (!isBlock)
                {
                    if (parent is not null)
                    {
                        declarations.Add((i, Math.Min(stop, end)));
                    }
                    else
                    {
                        Emit(i, Math.Min(stop + 1, end));
                    }

                    i = stop + 1;
                    continue;
                }

                if (parent is not null && declarations.Count > 0)
                {
                    EmitDeclarations(NestedDeclarations(parent), declarations);
                    declarations.Clear();
                }

                var close = BlockEnd(stop + 1, end);
                Rule(i, stop, close, parent);
                i = close + 1;
            }

            if (parent is not null && declarations.Count > 0)
            {
                EmitDeclarations(NestedDeclarations(parent), declarations);
            }
        }

        // Declarations after a nested rule or inside a nested grouping rule are a nested declarations rule (CSS Nesting 1,
        // CSSNestedDeclarations): they weigh as "& { }", :is(parent), not as the parent's selector list. A parent with a
        // pseudo-element keeps its own selector (:is() cannot hold one).
        private static string NestedDeclarations(string parent) =>
            parent.Contains("::", StringComparison.Ordinal) ? parent : Resolve("&", parent);

        // One rule: its prelude from start to the '{' at open, its block up to the '}' at close.
        private void Rule(int start, int open, int close, string? parent)
        {
            var prelude = _text[start..open].Trim();
            if (prelude.StartsWith('@'))
            {
                var name = AtRuleName(prelude);
                if (GroupingRules.Contains(name, StringComparer.OrdinalIgnoreCase))
                {
                    if (parent is not null)
                    {
                        Nested = true;
                    }

                    PadTo(start);
                    Write(prelude + " {");
                    Rules(open + 1, close, parent);
                    Write("}");
                }
                else if (parent is null)
                {
                    // Every other at-rule (@font-face, @keyframes, @page, ...) as written.
                    Emit(start, Math.Min(close + 1, _text.Length));
                }

                // Any other at-rule inside a style rule is invalid there and dropped.
                return;
            }

            var selector = parent is null && !ContainsNesting(prelude) ? prelude : Resolve(prelude, parent);
            if (parent is not null)
            {
                Nested = true;
            }

            // The block: runs of declarations become rules of this selector, nested rules follow in their place.
            var i = open + 1;
            var declarations = new List<(int Start, int End)>();
            var emittedOwn = false;
            while (true)
            {
                i = SkipSpaceAndComments(i, close);
                if (i >= close)
                {
                    break;
                }

                var (stop, isBlock) = ItemEnd(i, close);
                if (!isBlock)
                {
                    declarations.Add((i, Math.Min(stop, close)));
                    i = stop + 1;
                    continue;
                }

                Nested = true;
                if (declarations.Count > 0 || !emittedOwn)
                {
                    EmitDeclarations(emittedOwn ? NestedDeclarations(selector) : selector, declarations, emittedOwn ? declarations[0].Start : start);
                    declarations.Clear();
                    emittedOwn = true;
                }

                var nestedClose = BlockEnd(stop + 1, close);
                Rule(i, stop, nestedClose, selector);
                i = nestedClose + 1;
            }

            if (declarations.Count > 0 || !emittedOwn)
            {
                EmitDeclarations(emittedOwn ? NestedDeclarations(selector) : selector, declarations, emittedOwn ? declarations[0].Start : start);
            }
        }

        private void EmitDeclarations(string selector, List<(int Start, int End)> declarations, int? sourceStart = null)
        {
            PadTo(sourceStart ?? declarations[0].Start);
            Write(selector + " {");
            foreach (var (start, end) in declarations)
            {
                Write(" " + _text[start..end].Trim() + ";");
            }

            Write(" }");
        }

        // Copies the source from start to end.
        private void Emit(int start, int end)
        {
            PadTo(start);
            Write(_text[start..end]);
        }

        private void Write(string value)
        {
            Output.Append(value);
            foreach (var c in value)
            {
                if (c == '\n')
                {
                    _outputLine++;
                }
            }
        }

        // Line breaks until the output is on the source line of index.
        private void PadTo(int index)
        {
            index = Math.Min(index, _text.Length);
            if (index >= _lineIndex)
            {
                _line += _text.AsSpan(_lineIndex, index - _lineIndex).Count('\n');
            }
            else
            {
                _line -= _text.AsSpan(index, _lineIndex - index).Count('\n');
            }

            _lineIndex = index;
            var line = _line;
            while (_outputLine < line)
            {
                Output.Append('\n');
                _outputLine++;
            }

            if (Output.Length > 0 && Output[^1] != '\n')
            {
                Output.Append(' ');
            }
        }

        private int SkipSpaceAndComments(int i, int end)
        {
            while (i < end)
            {
                if (char.IsWhiteSpace(_text[i]) || _text[i] == ';')
                {
                    i++;
                }
                else if (SkipStringOrComment(_text, i) is var after && after != i && _text[i] == '/')
                {
                    i = after;
                }
                else if (i + 3 < end && string.CompareOrdinal(_text, i, "<!--", 0, 4) == 0)
                {
                    i += 4;
                }
                else if (i + 2 < end && string.CompareOrdinal(_text, i, "-->", 0, 3) == 0)
                {
                    i += 3;
                }
                else
                {
                    break;
                }
            }

            return i;
        }

        // Where the item at start ends: the ';' (or the end) of a statement or declaration, or the '{' of a rule.
        private (int Stop, bool IsBlock) ItemEnd(int start, int end)
        {
            var depth = 0;
            for (var i = start; i < end; i++)
            {
                var after = SkipStringOrComment(_text, i);
                if (after != i)
                {
                    i = after - 1;
                    continue;
                }

                switch (_text[i])
                {
                    case '\\':
                        i++;
                        break;
                    case '(' or '[':
                        depth++;
                        break;
                    case ')' or ']':
                        depth = Math.Max(0, depth - 1);
                        break;
                    case ';' when depth == 0:
                        return (i, false);
                    case '{' when depth == 0:
                        return (i, true);
                    case '}' when depth == 0:
                        // A stray '}' ends the item (error recovery).
                        return (i, false);
                }
            }

            return (end, false);
        }

        // The '}' that closes the block whose content starts at start (or end if it is not closed).
        private int BlockEnd(int start, int end)
        {
            var depth = 0;
            for (var i = start; i < end; i++)
            {
                var after = SkipStringOrComment(_text, i);
                if (after != i)
                {
                    i = after - 1;
                    continue;
                }

                switch (_text[i])
                {
                    case '\\':
                        i++;
                        break;
                    case '{':
                        depth++;
                        break;
                    case '}' when depth == 0:
                        return i;
                    case '}':
                        depth--;
                        break;
                }
            }

            return end;
        }

        private static string AtRuleName(string prelude)
        {
            var i = 1;
            while (i < prelude.Length && (char.IsAsciiLetterOrDigit(prelude[i]) || prelude[i] == '-'))
            {
                i++;
            }

            return prelude[1..i];
        }
    }
}
