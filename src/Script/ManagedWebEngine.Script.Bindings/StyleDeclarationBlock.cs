namespace ManagedWebEngine.Script.Bindings;

/// <summary>One declaration of a declaration block: the property (lower case, or a custom property as written), its value and priority.</summary>
public sealed record CssDeclaration(string Property, string Value, bool Important);

/// <summary>
/// The steps of a CSSStyleDeclaration (CSSOM 6.7) over the text of an element's style attribute or of a CSS rule's
/// declarations, for both engines' bindings (#1474): the text it reads and writes is the only state, so a change goes
/// through the DOM's attribute path (or the rule) like setAttribute('style', ...).
/// </summary>
/// <param name="read">The text now.</param>
/// <param name="write">Writes the new text.</param>
/// <param name="parse">The cascade's parse of a declaration block (the host's).</param>
/// <param name="names">The realm's known property names.</param>
public sealed class StyleDeclarationBlock(Func<string> read, Action<string> write, Func<string, IReadOnlyList<CssDeclaration>> parse,
    CssPropertyNames names)
{
    private string? _parsedText;
    private IReadOnlyList<CssDeclaration> _parsed = [];

    /// <summary>
    /// The declarations are descriptors (of @font-face and @page): read and written as written, not through the cascade's
    /// parser, which does not know <c>src</c>, <c>unicode-range</c> or <c>font-display</c> and would drop them.
    /// </summary>
    public bool Descriptors { get; init; }

    /// <summary>The realm's known property names (for the named properties of the engines' wrappers).</summary>
    public CssPropertyNames Names => names;

    /// <summary>A declaration block's text as this declaration reads it: the cascade's parse, or the descriptors as written.</summary>
    public IReadOnlyList<CssDeclaration> Parse(string text) => text.Length == 0 ? [] : Descriptors ? ParseDescriptors(text) : parse(text);

    /// <summary>The declarations of the text now; parsed again only when it changed.</summary>
    public IReadOnlyList<CssDeclaration> Declarations()
    {
        var text = read();
        if (!string.Equals(text, _parsedText, StringComparison.Ordinal))
        {
            _parsed = Parse(text);
            _parsedText = text;
        }

        return _parsed;
    }

    /// <summary>The number of declarations (CSSOM <c>length</c>).</summary>
    public int Count => Declarations().Count;

    /// <summary>The property of the declaration at an index (CSSOM <c>item</c>); null outside.</summary>
    public string? Item(long index)
    {
        var declarations = Declarations();
        return index >= 0 && index < declarations.Count ? declarations[(int)index].Property : null;
    }

    /// <summary>The serialization of the declarations (CSSOM <c>cssText</c>).</summary>
    public string CssText => Serialize(Declarations());

    /// <summary>Sets <c>cssText</c>: the declarations the parse keeps.</summary>
    public void SetCssText(string text) => Write(Parse(text));

    /// <summary>The declaration of a property (lower-cased, a custom property as written); null without one.</summary>
    public CssDeclaration? Find(string name)
    {
        name = Normalize(name);
        return Declarations().FirstOrDefault(declaration => declaration.Property == name);
    }

    /// <summary>CSSOM getPropertyValue: the property's value, or the empty string.</summary>
    public string GetPropertyValue(string name) => Find(name)?.Value ?? string.Empty;

    /// <summary>CSSOM getPropertyPriority: "important" or the empty string.</summary>
    public string GetPropertyPriority(string name) => Find(name) is { Important: true } ? "important" : string.Empty;

    /// <summary>
    /// CSSOM setProperty: an empty value removes the property; an unknown property, a priority other than "important" or
    /// an invalid value change nothing. The new declaration goes last, so it wins over a shorthand set before it.
    /// </summary>
    public void SetProperty(string name, string value, string priority)
    {
        name = Normalize(name);
        if (Descriptors)
        {
            SetDescriptor(name, value.Trim(), priority);
            return;
        }

        if (!name.StartsWith("--", StringComparison.Ordinal) && !names.IsKnown(name))
        {
            return;
        }

        if (value.Length == 0)
        {
            RemoveProperty(name);
            return;
        }

        if (priority.Length > 0 && !priority.Equals("important", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        if (value.Contains("!important", StringComparison.OrdinalIgnoreCase) || parse(name + ": " + value) is not [{ } parsed]
            || parsed.Property != name)
        {
            return;
        }

        var declarations = Declarations().Where(declaration => declaration.Property != name).ToList();
        declarations.Add(parsed with { Important = priority.Length > 0 });
        Write(declarations);
    }

    // A descriptor: an empty value removes it, a priority is not allowed, any other value is kept as written.
    private void SetDescriptor(string name, string value, string priority)
    {
        if (value.Length == 0)
        {
            RemoveProperty(name);
            return;
        }

        if (priority.Length > 0 || name.Length == 0 || name.Contains(':', StringComparison.Ordinal) || value.Contains(';', StringComparison.Ordinal))
        {
            return;
        }

        var declarations = Declarations().Where(declaration => declaration.Property != name).ToList();
        declarations.Add(new CssDeclaration(name, value, false));
        Write(declarations);
    }

    // "name: value" pairs split at the semicolons outside strings and parentheses; a later one of a name replaces the earlier.
    private static List<CssDeclaration> ParseDescriptors(string text)
    {
        var parts = new List<string>();
        var depth = 0;
        var quote = '\0';
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quote != '\0')
            {
                quote = c == quote ? '\0' : quote;
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth = Math.Max(0, depth - 1);
            }
            else if (c == ';' && depth == 0)
            {
                parts.Add(text[start..i]);
                start = i + 1;
            }
        }

        parts.Add(text[start..]);
        var result = new List<CssDeclaration>();
        foreach (var part in parts)
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || part[(colon + 1)..].Trim() is not { Length: > 0 } value)
            {
                continue;
            }

            var name = part[..colon].Trim().ToLowerInvariant();
            result.RemoveAll(declaration => declaration.Property == name);
            result.Add(new CssDeclaration(name, value, false));
        }

        return result;
    }

    /// <summary>CSSOM removeProperty: the old value (empty if there was none).</summary>
    public string RemoveProperty(string name)
    {
        name = Normalize(name);
        var declarations = Declarations();
        var old = declarations.FirstOrDefault(declaration => declaration.Property == name);
        if (old is null)
        {
            return string.Empty;
        }

        Write([.. declarations.Where(declaration => declaration.Property != name)]);
        return old.Value;
    }

    /// <summary>Writes the declarations back to the text (the style attribute or the rule: the one place the state lives).</summary>
    public void Write(IReadOnlyList<CssDeclaration> declarations) => write(Serialize(declarations));

    /// <summary>The CSSOM serialization of a declaration block: <c>name: value;</c> (with <c>!important</c>) joined by spaces.</summary>
    public static string Serialize(IEnumerable<CssDeclaration> declarations) =>
        string.Join(' ', declarations.Select(declaration =>
            $"{declaration.Property}: {declaration.Value}{(declaration.Important ? " !important" : string.Empty)};"));

    private static string Normalize(string name) => name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant();
}
