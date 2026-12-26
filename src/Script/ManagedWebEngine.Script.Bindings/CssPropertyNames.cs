using System.Text;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The CSS property names of a CSSStyleDeclaration's named properties (CSSOM 6.7.1) for both engines' bindings (#1474):
/// <c>backgroundColor</c> and <c>background-color</c> as <c>background-color</c>, <c>webkitTransform</c> as
/// <c>-webkit-transform</c>, if the engine knows the property. One per realm: it keeps what it learned about each name.
/// </summary>
/// <param name="parsesWithInherit">Whether the cascade's parse keeps <c>name: inherit</c> (the host's declaration parser).</param>
public sealed class CssPropertyNames(Func<string, bool> parsesWithInherit)
{
    private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);

    /// <summary>The known CSS property a key names, dashed; null for an unknown one, a custom property or an empty key.</summary>
    public string? PropertyName(string key) => Dashed(key) is { } name && IsKnown(name) ? name : null;

    /// <summary>A property is known when the cascade's parse keeps it with the CSS-wide keyword <c>inherit</c>.</summary>
    public bool IsKnown(string name)
    {
        if (!_known.TryGetValue(name, out var known))
        {
            known = !name.Contains(':', StringComparison.Ordinal) && !name.Contains(';', StringComparison.Ordinal) && parsesWithInherit(name);
            _known[name] = known;
        }

        return known;
    }

    /// <summary>
    /// A key as a dashed property name, whether known or not; null for a custom property, an empty key or a camelCase key
    /// with a dash.
    /// </summary>
    public static string? Dashed(string key)
    {
        if (key.Length == 0 || key.StartsWith("--", StringComparison.Ordinal))
        {
            return null;
        }

        if (!key.Any(char.IsAsciiLetterUpper))
        {
            return key;
        }

        if (key.Contains('-', StringComparison.Ordinal))
        {
            return null;
        }

        var builder = new StringBuilder(key.Length + 4);
        if (key.StartsWith("webkit", StringComparison.Ordinal) && key.Length > 6 && char.IsAsciiLetterUpper(key[6]))
        {
            builder.Append('-');
        }

        foreach (var c in key)
        {
            if (char.IsAsciiLetterUpper(c))
            {
                builder.Append('-').Append(char.ToLowerInvariant(c));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }
}
