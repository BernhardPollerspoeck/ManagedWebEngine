using System.Text;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The source lines of the style rules of a sheet, for the inspector: AngleSharp.Css keeps no source positions, so the sheet's
/// text is scanned once for the preludes of its qualified rules (the text before every <c>{</c> that does not open an
/// at-rule block), with comments and strings skipped. <see cref="Find"/> is asked in source order with AngleSharp's selector
/// text and moves forward to the next prelude that equals it once white space and quotes are taken out; a rule AngleSharp
/// dropped (invalid selector) is skipped that way. A selector AngleSharp serializes differently gets line 0 (unknown).
/// </summary>
internal sealed class RuleLines
{
    private readonly List<(string Prelude, int Line)> _preludes = [];
    private int _next;

    private readonly int _lineOffset;

    /// <param name="lineOffset">Added to every line found: the lines of the source before the text.</param>
    public RuleLines(string text, int lineOffset)
    {
        _lineOffset = lineOffset;
        var line = 1;
        var startLine = 1;
        var prelude = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
            {
                var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                end = end < 0 ? text.Length : end + 2;
                line += Count(text, i, end);
                i = end - 1;
                continue;
            }

            if (c is '"' or '\'')
            {
                var j = i + 1;
                while (j < text.Length && text[j] != c && text[j] != '\n')
                {
                    j += text[j] == '\\' ? 2 : 1;
                }

                j = Math.Min(j, text.Length - 1);
                if (prelude.Length == 0)
                {
                    startLine = line;
                }

                prelude.Append(text, i, j - i + 1);
                line += Count(text, i, j + 1);
                i = j;
                continue;
            }

            if (c == '\n')
            {
                line++;
            }

            if (c is '{' or '}' or ';')
            {
                if (c == '{')
                {
                    var key = Normalize(prelude.ToString());
                    if (key.Length > 0 && key[0] != '@')
                    {
                        _preludes.Add((key, startLine));
                    }
                }

                prelude.Clear();
                continue;
            }

            if (prelude.Length == 0 && char.IsWhiteSpace(c))
            {
                continue;
            }

            if (prelude.Length == 0)
            {
                startLine = line;
            }

            prelude.Append(c);
        }
    }

    /// <summary>The 1-based line of the next rule with this selector text, 0 if none is found.</summary>
    public int Find(string selectorText)
    {
        var key = Normalize(selectorText);
        for (var i = _next; i < _preludes.Count; i++)
        {
            if (_preludes[i].Prelude == key)
            {
                _next = i + 1;
                return _preludes[i].Line + _lineOffset;
            }
        }

        return 0;
    }

    private static int Count(string text, int from, int to)
    {
        var count = 0;
        for (var i = from; i < to; i++)
        {
            if (text[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private static string Normalize(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (!char.IsWhiteSpace(c) && c is not '"' and not '\'')
            {
                builder.Append(char.ToLowerInvariant(c));
            }
        }

        return builder.ToString();
    }
}
