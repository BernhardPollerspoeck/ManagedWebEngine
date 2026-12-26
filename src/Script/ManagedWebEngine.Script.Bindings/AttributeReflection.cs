using System.Globalization;
using System.Text;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>How an IDL attribute reflects its content attribute (HTML 2.6.1).</summary>
public enum ReflectKind
{
    /// <summary>DOMString: the attribute, or the empty string.</summary>
    Text,

    /// <summary>USVString URL: the attribute resolved against the document URL (as it is if it does not parse).</summary>
    Url,

    /// <summary>boolean: present or not.</summary>
    Bool,

    /// <summary>unsigned long with a default: the attribute as a non-negative integer.</summary>
    UnsignedLong,
}

/// <summary>A reflected IDL attribute of an element interface, by content attribute name (the IDL name is the same).</summary>
public sealed record ReflectedAttribute(string Name, ReflectKind Kind, uint Default = 0);

/// <summary>
/// The reflection of content attributes (HTML 2.6.1) for both engines' bindings (#1474): reading as a string, a URL, a
/// boolean or an unsigned long, and writing back.
/// </summary>
public static class AttributeReflection
{
    /// <summary>The IDL value of a reflected attribute: a string, a bool or a uint (as double for script).</summary>
    public static object Get(Element element, ReflectedAttribute attribute) => attribute.Kind switch
    {
        ReflectKind.Text => element.GetAttribute(attribute.Name) ?? string.Empty,
        ReflectKind.Url => ResolveUrl(element, attribute.Name),
        ReflectKind.Bool => element.HasAttribute(attribute.Name),
        _ => (double)UnsignedLong(element, attribute.Name, attribute.Default),
    };

    /// <summary>Sets a reflected string or URL attribute.</summary>
    public static void SetText(Element element, string name, string value) => element.SetAttribute(name, value);

    /// <summary>Sets a reflected boolean attribute: present (empty) for true, removed for false.</summary>
    public static void SetBool(Element element, string name, bool value)
    {
        if (value)
        {
            element.SetAttribute(name, string.Empty);
        }
        else
        {
            element.RemoveAttribute(name);
        }
    }

    /// <summary>The value of a reflected unsigned long: the rules for parsing non-negative integers, the default otherwise.</summary>
    public static uint UnsignedLong(Element element, string name, uint defaultValue)
    {
        var text = element.GetAttribute(name)?.Trim(' ', '\t', '\n', '\f', '\r');
        var digits = text is null ? string.Empty : new string(text.TrimStart('+').TakeWhile(char.IsAsciiDigit).ToArray());
        return uint.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number <= int.MaxValue
            ? number
            : defaultValue;
    }

    /// <summary>Sets a reflected unsigned long from its ToUint32 value, clamped to 2^31 - 1.</summary>
    public static void SetUnsignedLong(Element element, string name, uint value) =>
        element.SetAttribute(name, Math.Min(value, (uint)int.MaxValue).ToString(CultureInfo.InvariantCulture));

    /// <summary>A URL attribute resolved against the document's URL; as it is when it does not parse, empty without it.</summary>
    public static string ResolveUrl(Element element, string name)
    {
        if (element.GetAttribute(name) is not { } value)
        {
            return string.Empty;
        }

        return Url.TryParse(value, element.NodeDocument.Url, out var url) && url is not null ? url.Href : value;
    }

    /// <summary>The type of input and button: the attribute in lower case, or the default without one.</summary>
    public static string EnumeratedType(Element element, string defaultValue) =>
        element.GetAttribute("type") is { Length: > 0 } type ? type.ToLowerInvariant() : defaultValue;

    /// <summary>
    /// The CSS property a property key of a CSSStyleDeclaration names, dashed (<c>backgroundColor</c> as
    /// <c>background-color</c>, <c>webkitTransform</c> as <c>-webkit-transform</c>); null for a custom property, an empty
    /// key or a camelCase key with a dash. Whether the engine knows the property is the caller's check.
    /// </summary>
    public static string? DashedCssName(string key)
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
