using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Values;
using AngleSharp.Text;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// AngleSharp's declaration factory, except that <c>background</c> and <c>background-image</c> are taken as they are written:
/// AngleSharp's own expansion loses information the own model needs ("to &lt;corner&gt;" becomes an angle, a single box
/// keyword sets only the origin, one position is shared by all layers, currentcolor in gradients and "text" drop the
/// declaration). <see cref="DeclarationMapper"/> expands the shorthand and <see cref="GradientParser"/> reads the images.
/// </summary>
internal sealed class BackgroundDeclarationFactory : IDeclarationFactory
{
    private static readonly IValueConverter Raw = new RawConverter();
    private readonly DefaultDeclarationFactory _default = new();

    public DeclarationInfo Create(string name) => name.Equals("background", StringComparison.OrdinalIgnoreCase)
        || name.Equals("background-image", StringComparison.OrdinalIgnoreCase)
        ? new DeclarationInfo(name.ToLowerInvariant(), Raw, PropertyFlags.None, new RawText("initial"), [], [])
        : _default.Create(name);

    private sealed class RawConverter : IValueConverter
    {
        public ICssValue Convert(StringSource source)
        {
            var start = source.Index;
            while (!source.IsDone)
            {
                source.Next();
            }

            var text = source.Content[start..].Trim();

            // An empty value is invalid: AngleSharp drops the declaration on null.
            return text.Length == 0 ? null! : new RawText(text);
        }
    }

    private sealed record RawText(string CssText) : ICssValue
    {
        public ICssValue Compute(ICssComputeContext context) => this;

        public bool Equals(ICssValue? other) => other is RawText raw && raw.CssText == CssText;
    }
}
