using System.Text;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>The names of element.dataset (HTML 3.2.6.6, DOMStringMap) for both engines' bindings (#1474): <c>fooBar</c> is <c>data-foo-bar</c>.</summary>
public static class DatasetNames
{
    /// <summary>A dataset name to its attribute: every ASCII upper-case letter becomes a dash and its lower-case letter.</summary>
    public static string AttributeName(string name)
    {
        var builder = new StringBuilder("data-", name.Length + 8);
        foreach (var c in name)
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

    /// <summary>The part of an attribute name after data- to its dataset name: a dash before a lower-case letter is dropped and the letter raised.</summary>
    public static string PropertyName(string rest)
    {
        var builder = new StringBuilder(rest.Length);
        for (var i = 0; i < rest.Length; i++)
        {
            if (rest[i] == '-' && i + 1 < rest.Length && char.IsAsciiLetterLower(rest[i + 1]))
            {
                builder.Append(char.ToUpperInvariant(rest[++i]));
            }
            else
            {
                builder.Append(rest[i]);
            }
        }

        return builder.ToString();
    }

    /// <summary>A name the setter takes: no dash before a lower-case letter (otherwise a SyntaxError).</summary>
    public static bool IsValidPropertyName(string name)
    {
        for (var i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && char.IsAsciiLetterLower(name[i + 1]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>The dataset names of an element's data-* attributes without upper-case letters, in attribute order.</summary>
    public static IEnumerable<string> Of(Dom.Element element)
    {
        foreach (var attribute in element.Attributes)
        {
            if (attribute.NamespaceUri is null && attribute.LocalName.StartsWith("data-", StringComparison.Ordinal)
                && !attribute.LocalName.Any(char.IsAsciiLetterUpper))
            {
                yield return PropertyName(attribute.LocalName[5..]);
            }
        }
    }
}
