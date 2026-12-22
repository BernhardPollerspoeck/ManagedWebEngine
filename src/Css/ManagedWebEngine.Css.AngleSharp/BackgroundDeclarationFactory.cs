using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Values;
using AngleSharp.Text;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// AngleSharp's declaration factory (<paramref name="inner"/>), except that <c>background</c> and <c>background-image</c> are taken as they are written:
/// AngleSharp's own expansion loses information the own model needs ("to &lt;corner&gt;" becomes an angle, a single box
/// keyword sets only the origin, one position is shared by all layers, currentcolor in gradients and "text" drop the
/// declaration). <see cref="DeclarationMapper"/> expands the shorthand and <see cref="GradientParser"/> reads the images.
/// </summary>
internal sealed class BackgroundDeclarationFactory(IDeclarationFactory inner) : IDeclarationFactory
{
    private static readonly IValueConverter Raw = new RawConverter();

    public DeclarationInfo Create(string name) => name.Equals("background", StringComparison.OrdinalIgnoreCase)
        || name.Equals("background-image", StringComparison.OrdinalIgnoreCase)
        ? new DeclarationInfo(name.ToLowerInvariant(), Raw, PropertyFlags.None, new RawText("initial"), [], [])
        : inner.Create(name);

    private sealed class RawConverter : IValueConverter
    {
        public ICssValue Convert(StringSource source)
        {
            var start = source.Index;
            while (!source.IsDone)
            {
                source.Next();
            }

            var text = WithoutComments(source.Content[start..]).Trim();

            // An empty value is invalid: AngleSharp drops the declaration on null.
            return text.Length == 0 ? null! : new RawText(text);
        }

        // The raw text still holds the value's comments (CSS Syntax 3, 4.3.2); the shorthand's own parser knows none, so
        // each becomes a space, except inside a string or an unquoted url(), where "/*" is no comment (Acid2's chin, #1483).
        private static string WithoutComments(string text)
        {
            if (!text.Contains("/*", StringComparison.Ordinal))
            {
                return text;
            }

            var result = new System.Text.StringBuilder(text.Length);
            char? quote = null;
            var inUrl = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c == '\\' && i + 1 < text.Length)
                {
                    result.Append(c).Append(text[++i]);
                    continue;
                }

                if (quote is { } q)
                {
                    quote = c == q ? null : quote;
                }
                else if (inUrl)
                {
                    inUrl = c != ')';
                }
                else if (c is '"' or '\'')
                {
                    quote = c;
                }
                else if (c == '(' && result.Length >= 3 && result.ToString(result.Length - 3, 3).Equals("url", StringComparison.OrdinalIgnoreCase)
                    && !(text.AsSpan(i + 1).TrimStart() is ['"' or '\'', ..]))
                {
                    inUrl = true;
                }
                else if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    var end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    result.Append(' ');
                    i = end < 0 ? text.Length : end + 1;
                    continue;
                }

                result.Append(c);
            }

            return result.ToString();
        }
    }

    private sealed record RawText(string CssText) : ICssValue
    {
        public ICssValue Compute(ICssComputeContext context) => this;

        public bool Equals(ICssValue? other) => other is RawText raw && raw.CssText == CssText;
    }
}
