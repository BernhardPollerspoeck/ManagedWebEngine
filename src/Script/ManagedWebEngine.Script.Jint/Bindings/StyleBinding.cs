using System.Text;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// element.style (CSSStyleDeclaration) and element.dataset (DOMStringMap). The style attribute is the only state: every
/// read parses it with <see cref="IScriptHost.ParseStyleDeclarations"/>, every change writes it back, so a change marks the
/// style dirty through the DOM's attribute path like setAttribute('style', ...).
/// </summary>
internal sealed partial class DomBindings
{
    /// <summary>Whether a dashed property name is a CSS property the engine knows, by name (filled on first use).</summary>
    private readonly Dictionary<string, bool> _knownProperties = new(StringComparer.Ordinal);

    private void DefineStyleAndDataset(ObjectInstance html)
    {
        var style = Interface("CSSStyleDeclaration", null);
        Accessor(style, "cssText", t => StyleDeclarationWrapper.Serialize(ThisStyle(t).Declarations()),
            (t, value) => ThisStyle(t).Write(ThisStyle(t).Parse(NullToEmpty(value))));
        Accessor(style, "length", t => ThisStyle(t).Length);
        Accessor(style, "parentRule", t => ThisStyle(t).ParentRule ?? JsValue.Null);
        Accessor(style, "cssFloat", t => ThisStyle(t).GetPropertyValue("float"),
            (t, value) => ThisStyle(t).SetProperty("float", NullToEmpty(value), string.Empty));
        Method(style, "item", 1, (t, args) => ThisStyle(t).Item(Index(args)) ?? new JsString(string.Empty));
        Method(style, "getPropertyValue", 1, (t, args) => ThisStyle(t).GetPropertyValue(Text(args, 0, "getPropertyValue")));
        Method(style, "getPropertyPriority", 1, (t, args) =>
            ThisStyle(t).Find(Text(args, 0, "getPropertyPriority")) is { Important: true } ? "important" : string.Empty);
        Method(style, "setProperty", 2, (t, args) =>
        {
            var target = ThisStyle(t);
            var name = Text(args, 0, "setProperty");
            var value = args.Length > 1 ? NullToEmpty(args[1]) : throw TypeError("Failed to execute 'setProperty': 2 arguments required, but only 1 present.");
            target.SetProperty(name, value, args.Length > 2 ? NullToEmpty(args[2]) : string.Empty);
            return JsValue.Undefined;
        });
        Method(style, "removeProperty", 1, (t, args) => ThisStyle(t).RemoveProperty(Text(args, 0, "removeProperty")));
        CopyArrayIteration(style, withForEach: false);

        Interface("DOMStringMap", null);
        DefineInlineStyleAndDataset(html);
    }

    /// <summary>
    /// style (CSSOM ElementCSSInlineStyle) and dataset (HTML HTMLOrSVGElement) on HTMLElement and SVGElement (#1448): hCaptcha
    /// sets svg.style.display.
    /// </summary>
    private void DefineInlineStyleAndDataset(ObjectInstance prototype)
    {
        Accessor(prototype, "style", t =>
        {
            var wrapper = ThisWrapper(t);
            var element = This<Element>(t);
            return wrapper.Style ??= new StyleDeclarationWrapper(this, _prototypes["CSSStyleDeclaration"],
                () => element.GetAttribute("style") ?? string.Empty, text => element.SetAttribute("style", text));
        }, (t, value) => This<Element>(t).SetAttribute("style", TypeConverter.ToString(value)));
        Accessor(prototype, "dataset", t =>
        {
            var wrapper = ThisWrapper(t);
            _ = This<Element>(t);
            return wrapper.Dataset ??= new DomStringMapWrapper(this, _prototypes["DOMStringMap"], wrapper);
        });
    }

    private StyleDeclarationWrapper ThisStyle(JsValue thisObject) => This<StyleDeclarationWrapper>(thisObject, "CSSStyleDeclaration");

    /// <summary>
    /// The CSS property a property key of a CSSStyleDeclaration names, dashed (<c>backgroundColor</c>, <c>background-color</c>,
    /// <c>webkitTransform</c> as <c>-webkit-transform</c>), if it is one the engine knows; null otherwise.
    /// </summary>
    public string? CssPropertyName(string key)
    {
        if (key.Length == 0 || key.StartsWith("--", StringComparison.Ordinal))
        {
            return null;
        }

        var name = key;
        if (key.Any(char.IsAsciiLetterUpper))
        {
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

            name = builder.ToString();
        }

        return IsKnownProperty(name) ? name : null;
    }

    /// <summary>A property is known when the cascade's parse keeps it with the CSS-wide keyword <c>inherit</c>.</summary>
    public bool IsKnownProperty(string name)
    {
        if (!_knownProperties.TryGetValue(name, out var known))
        {
            known = !name.Contains(':', StringComparison.Ordinal) && !name.Contains(';', StringComparison.Ordinal)
                    && Host.ParseStyleDeclarations(name + ": inherit").Count > 0;
            _knownProperties[name] = known;
        }

        return known;
    }
}

/// <summary>
/// The CSSStyleDeclaration of an element's style attribute or of a CSS rule's declarations (#1452): the declarations by
/// index, by name through the methods, and as properties with camelCase and dashed names. Unknown names stay ordinary
/// properties of the object. The text it reads and writes is the only state.
/// </summary>
internal sealed class StyleDeclarationWrapper(DomBindings bindings, ObjectInstance prototype, Func<string> read, Action<string> write)
    : ListWrapper(bindings, prototype)
{
    private string? _parsedText;
    private IReadOnlyList<StyleDeclaration> _parsed = [];

    /// <summary>The rule of a rule's declarations (CSSOM <c>parentRule</c>); null for a style attribute's.</summary>
    public JsValue? ParentRule { get; init; }

    /// <summary>
    /// The declarations are descriptors (of @font-face and @page): read and written as written, not through the cascade's
    /// parser, which does not know <c>src</c>, <c>unicode-range</c> or <c>font-display</c> and would drop them.
    /// </summary>
    public bool Descriptors { get; init; }

    /// <summary>A declaration block's text as this declaration reads it: the cascade's parse, or the descriptors as written.</summary>
    public IReadOnlyList<StyleDeclaration> Parse(string text) =>
        text.Length == 0 ? [] : Descriptors ? ParseDescriptors(text) : Bindings.Host.ParseStyleDeclarations(text);

    public override int Length => Declarations().Count;

    public override JsValue? Item(int index)
    {
        var declarations = Declarations();
        return index >= 0 && index < declarations.Count ? new JsString(declarations[index].Property) : null;
    }

    /// <summary>The declarations of the text now (the style attribute's or the rule's); parsed again only when it changed.</summary>
    public IReadOnlyList<StyleDeclaration> Declarations()
    {
        var text = read();
        if (!string.Equals(text, _parsedText, StringComparison.Ordinal))
        {
            _parsed = Parse(text);
            _parsedText = text;
        }

        return _parsed;
    }

    public StyleDeclaration? Find(string name)
    {
        name = Normalize(name);
        return Declarations().FirstOrDefault(declaration => declaration.Property == name);
    }

    public string GetPropertyValue(string name) => Find(name)?.Value ?? string.Empty;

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

        if (!name.StartsWith("--", StringComparison.Ordinal) && !Bindings.IsKnownProperty(name))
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

        if (value.Contains("!important", StringComparison.OrdinalIgnoreCase)
            || Bindings.Host.ParseStyleDeclarations(name + ": " + value) is not [{ } parsed] || parsed.Property != name)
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
        declarations.Add(new StyleDeclaration(name, value, false));
        Write(declarations);
    }

    // "name: value" pairs split at the semicolons outside strings and parentheses; a later one of a name replaces the earlier.
    private static List<StyleDeclaration> ParseDescriptors(string text)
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
        var result = new List<StyleDeclaration>();
        foreach (var part in parts)
        {
            var colon = part.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0 || part[(colon + 1)..].Trim() is not { Length: > 0 } value)
            {
                continue;
            }

            var name = part[..colon].Trim().ToLowerInvariant();
            result.RemoveAll(declaration => declaration.Property == name);
            result.Add(new StyleDeclaration(name, value, false));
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

        Write(declarations.Where(declaration => declaration.Property != name).ToList());
        return old.Value;
    }

    /// <summary>Writes the declarations back to the text (the style attribute or the rule: the one place the state lives).</summary>
    public void Write(IReadOnlyList<StyleDeclaration> declarations) => write(Serialize(declarations));

    /// <summary>The CSSOM serialization of a declaration block: <c>name: value;</c> (with <c>!important</c>) joined by spaces.</summary>
    public static string Serialize(IReadOnlyList<StyleDeclaration> declarations) =>
        string.Join(' ', declarations.Select(declaration =>
            $"{declaration.Property}: {declaration.Value}{(declaration.Important ? " !important" : string.Empty)};"));

    public override JsValue Get(JsValue property, JsValue receiver) =>
        PropertyName(property) is { } name ? GetPropertyValue(name) : base.Get(property, receiver);

    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        if (PropertyName(property) is not { } name)
        {
            return base.Set(property, value, receiver);
        }

        SetProperty(name, value.IsNull() ? string.Empty : TypeConverter.ToString(value), string.Empty);
        return true;
    }

    public override bool HasProperty(JsValue property) => PropertyName(property) is not null || base.HasProperty(property);

    /// <summary>The CSS property a key names, unless the object or its prototypes have a property of that key.</summary>
    private string? PropertyName(JsValue property) =>
        property.IsString() && !base.HasProperty(property) ? Bindings.CssPropertyName(property.AsString()) : null;

    private static string Normalize(string name) => name.StartsWith("--", StringComparison.Ordinal) ? name : name.ToLowerInvariant();
}

/// <summary>
/// The DOMStringMap of an element's data-* attributes (element.dataset): <c>fooBar</c> is <c>data-foo-bar</c>; reading,
/// writing, <c>in</c>, <c>delete</c> and the own keys all go to the attributes.
/// </summary>
internal sealed class DomStringMapWrapper : ObjectInstance
{
    private readonly DomBindings _bindings;
    private readonly NodeWrapper _element;

    public DomStringMapWrapper(DomBindings bindings, ObjectInstance prototype, NodeWrapper element) : base(bindings.Engine)
    {
        _bindings = bindings;
        _element = element;
        Prototype = prototype;
    }

    private Element Owner => (Element)_element.Node;

    public override PropertyDescriptor GetOwnProperty(JsValue property) =>
        property.IsString() && Owner.GetAttribute(AttributeName(property.AsString())) is { } value
            ? new PropertyDescriptor(value, writable: true, enumerable: true, configurable: true)
            : base.GetOwnProperty(property);

    public override JsValue Get(JsValue property, JsValue receiver) =>
        property.IsString() && Owner.GetAttribute(AttributeName(property.AsString())) is { } value
            ? new JsString(value)
            : base.Get(property, receiver);

    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        if (!property.IsString())
        {
            return base.Set(property, value, receiver);
        }

        var name = property.AsString();
        for (var i = 0; i + 1 < name.Length; i++)
        {
            if (name[i] == '-' && char.IsAsciiLetterLower(name[i + 1]))
            {
                throw _bindings.DomError("SyntaxError", $"Failed to set the '{name}' property on 'DOMStringMap': '{name}' is not a valid property name.");
            }
        }

        try
        {
            Owner.SetAttribute(AttributeName(name), TypeConverter.ToString(value));
        }
        catch (DomException exception)
        {
            throw _bindings.DomError(exception.Name, exception.Message);
        }

        return true;
    }

    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc) =>
        property.IsString() && desc.Value is { } value && !desc.IsAccessorDescriptor()
            ? Set(property, value, this)
            : base.DefineOwnProperty(property, desc);

    public override bool Delete(JsValue property)
    {
        if (property.IsString() && Owner.HasAttribute(AttributeName(property.AsString())))
        {
            Owner.RemoveAttribute(AttributeName(property.AsString()));
            return true;
        }

        return base.Delete(property);
    }

    public override bool HasProperty(JsValue property) =>
        (property.IsString() && Owner.HasAttribute(AttributeName(property.AsString()))) || base.HasProperty(property);

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
    {
        var keys = new List<JsValue>();
        if ((types & Types.String) != 0)
        {
            foreach (var attribute in Owner.Attributes)
            {
                if (attribute.NamespaceUri is null && attribute.LocalName.StartsWith("data-", StringComparison.Ordinal)
                    && !attribute.LocalName.Any(char.IsAsciiLetterUpper))
                {
                    keys.Add(new JsString(PropertyName(attribute.LocalName[5..])));
                }
            }
        }

        keys.AddRange(base.GetOwnPropertyKeys(types));
        return keys;
    }

    /// <summary>A dataset name to its attribute: every ASCII upper-case letter becomes a dash and its lower-case letter.</summary>
    private static string AttributeName(string name)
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
    private static string PropertyName(string rest)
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
}
