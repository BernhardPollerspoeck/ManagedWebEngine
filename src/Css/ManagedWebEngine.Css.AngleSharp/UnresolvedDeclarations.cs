using AngleSharp.Css;
using AngleSharp.Css.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Css.AngleSharp;

/// <summary>
/// The parser side of custom properties and var() (#1144): <c>--*</c> declarations become <see cref="CustomPropertyDeclaration"/>s,
/// and a longhand whose value contains var() keeps its token text as <see cref="CssUnresolved"/>. AngleSharp expands a
/// shorthand with var() into longhands without a value that point to the shorthand's value; those get the shorthand's name
/// and text, so the style engine expands the substituted shorthand at computed-value time.
/// </summary>
internal static class UnresolvedDeclarations
{
    private static readonly DefaultDeclarationFactory Factory = new();

    public static bool IsCustomProperty(string name) => name.StartsWith("--", StringComparison.Ordinal);

    public static CustomPropertyDeclaration Custom(ICssProperty property) =>
        new(property.Name, CssNesting.ShowContainerUnits(property.Value?.Trim() ?? string.Empty), property.IsImportant);

    /// <summary>The unresolved value of a property with var(), or null if its value has none.</summary>
    public static CssUnresolved? Of(string name, string text, ICssStyleDeclaration style, Url baseUrl)
    {
        if (text.Length == 0)
        {
            // A longhand of a shorthand with var() has no value of its own.
            return ShorthandWithVar(name, style) is { } shorthand ? new CssUnresolved(shorthand.Name, CssNesting.ShowContainerUnits(shorthand.Text), baseUrl) : null;
        }

        // The text is parsed again after substitution, where the container query units are hidden once more (#1242).
        return Contains(text) ? new CssUnresolved(name, CssNesting.ShowContainerUnits(text), baseUrl) : null;
    }

    public static bool Contains(string text) => text.Contains("var(", StringComparison.OrdinalIgnoreCase);

    // Of the shorthands the longhand belongs to, the outermost one whose value has var(): background rather than
    // background-position, border rather than border-top.
    private static (string Name, string Text)? ShorthandWithVar(string longhand, ICssStyleDeclaration style)
    {
        (string Name, string Text)? result = null;
        var longhands = 0;
        foreach (var shorthand in Factory.Create(longhand)?.Shorthands ?? [])
        {
            var text = style.GetPropertyValue(shorthand)?.Trim() ?? string.Empty;
            var count = Factory.Create(shorthand)?.Longhands.Length ?? 0;
            if (Contains(text) && count > longhands)
            {
                result = (shorthand, text);
                longhands = count;
            }
        }

        return result;
    }
}
