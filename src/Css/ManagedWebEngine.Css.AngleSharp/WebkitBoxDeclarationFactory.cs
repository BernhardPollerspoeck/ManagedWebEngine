using AngleSharp.Css;
using AngleSharp.Css.Dom;
using AngleSharp.Css.Values;
using AngleSharp.Text;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// AngleSharp's declaration factory (<paramref name="inner"/>), except that <c>display</c> also takes the legacy values
/// <c>-webkit-box</c> and <c>-webkit-inline-box</c> (#1291), which AngleSharp drops. Every other display value is still
/// checked by AngleSharp's own converter, so an invalid one drops out at parse time as before; <see cref="DeclarationMapper"/>
/// reads the legacy values from their text.
/// </summary>
internal sealed class WebkitBoxDeclarationFactory(IDeclarationFactory inner) : IDeclarationFactory
{
    public DeclarationInfo Create(string name)
    {
        var info = inner.Create(name);
        return name.Equals("display", StringComparison.OrdinalIgnoreCase)
            ? new DeclarationInfo(info.Name, new DisplayConverter(info.Converter), info.Flags, info.InitialValue, info.Shorthands, info.Longhands)
            : info;
    }

    private sealed class DisplayConverter(IValueConverter inner) : IValueConverter
    {
        public ICssValue Convert(StringSource source)
        {
            var text = source.Content[source.Index..].Trim();
            if (!text.Equals("-webkit-box", StringComparison.OrdinalIgnoreCase) && !text.Equals("-webkit-inline-box", StringComparison.OrdinalIgnoreCase))
            {
                return inner.Convert(source)!;
            }

            while (!source.IsDone)
            {
                source.Next();
            }

            return new Legacy(text.ToLowerInvariant());
        }
    }

    private sealed record Legacy(string CssText) : ICssValue
    {
        public ICssValue Compute(ICssComputeContext context) => this;

        public bool Equals(ICssValue? other) => other is Legacy legacy && legacy.CssText == CssText;
    }
}
