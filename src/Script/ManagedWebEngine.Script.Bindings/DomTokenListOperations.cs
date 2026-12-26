using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The steps of DOMTokenList (DOM 7.1) over an element's attribute, for both engines' bindings (#1474): the token checks,
/// add, remove, toggle and replace, and the update steps.
/// </summary>
public static class DomTokenListOperations
{
    /// <summary>The parsed tokens of a DOMTokenList's attribute (class or part).</summary>
    public static ClassList Parsed(Element owner, string attributeName) => attributeName == "class" ? owner.ClassList : owner.Part;

    /// <summary>The tokens of the attribute, in order, duplicates removed (the ordered set parser).</summary>
    public static List<string> Tokens(Element owner, string attributeName)
    {
        var tokens = Parsed(owner, attributeName);
        var list = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            list.Add(tokens[i]);
        }

        return list;
    }

    /// <summary>The token checks: an empty token is a SyntaxError, one with whitespace an InvalidCharacterError.</summary>
    public static void Check(string token)
    {
        if (token.Length == 0)
        {
            throw new DomException("SyntaxError", "The token must not be empty.");
        }

        if (token.AsSpan().IndexOfAny(" \t\n\f\r") >= 0)
        {
            throw new DomException("InvalidCharacterError", $"The token '{token}' contains whitespace.");
        }
    }

    /// <summary>add(...tokens): checks every token, then appends the ones not in the list yet.</summary>
    public static void Add(Element owner, string attributeName, IReadOnlyList<string> tokens)
    {
        foreach (var token in tokens)
        {
            Check(token);
        }

        var list = Tokens(owner, attributeName);
        list.AddRange(tokens.Where(token => !list.Contains(token)).Distinct());
        Update(owner, attributeName, list);
    }

    /// <summary>remove(...tokens): checks every token, then removes them from the list.</summary>
    public static void Remove(Element owner, string attributeName, IReadOnlyList<string> tokens)
    {
        foreach (var token in tokens)
        {
            Check(token);
        }

        var list = Tokens(owner, attributeName);
        list.RemoveAll(tokens.Contains);
        Update(owner, attributeName, list);
    }

    /// <summary>toggle(token, force): whether the token is in the list afterwards.</summary>
    public static bool Toggle(Element owner, string attributeName, string token, bool? force)
    {
        Check(token);
        var list = Tokens(owner, attributeName);
        if (list.Contains(token))
        {
            if (force != true)
            {
                list.Remove(token);
                Update(owner, attributeName, list);
                return false;
            }

            return true;
        }

        if (force != false)
        {
            list.Add(token);
            Update(owner, attributeName, list);
            return true;
        }

        return false;
    }

    /// <summary>replace(token, newToken): whether the token was there.</summary>
    public static bool Replace(Element owner, string attributeName, string token, string newToken)
    {
        Check(token);
        Check(newToken);
        var list = Tokens(owner, attributeName);
        var index = list.IndexOf(token);
        if (index < 0)
        {
            return false;
        }

        if (list.Contains(newToken))
        {
            list.RemoveAt(index);
        }
        else
        {
            list[index] = newToken;
        }

        Update(owner, attributeName, list);
        return true;
    }

    /// <summary>The value of a DOMTokenList (and its stringifier): the attribute, or the empty string.</summary>
    public static string Value(Element owner, string attributeName) => owner.GetAttribute(attributeName) ?? string.Empty;

    /// <summary>The update steps: no attribute and no tokens leaves the element without one.</summary>
    public static void Update(Element owner, string attributeName, List<string> tokens)
    {
        if (!owner.HasAttribute(attributeName) && tokens.Count == 0)
        {
            return;
        }

        owner.SetAttribute(attributeName, string.Join(' ', tokens));
    }
}
