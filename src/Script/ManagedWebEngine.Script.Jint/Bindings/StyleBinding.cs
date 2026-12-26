using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// element.style (CSSStyleDeclaration) and element.dataset (DOMStringMap). The style attribute is the only state: every
/// read parses it with <see cref="IScriptHost.ParseStyleDeclarations"/>, every change writes it back, so a change marks the
/// style dirty through the DOM's attribute path like setAttribute('style', ...).
/// </summary>
internal sealed partial class DomBindings
{
    private CssPropertyNames? _cssNames;

    /// <summary>The realm's known CSS property names: a property is known when the cascade's parse keeps it with <c>inherit</c>.</summary>
    public CssPropertyNames CssNames => _cssNames ??= new CssPropertyNames(name => Host.ParseStyleDeclarations(name + ": inherit").Count > 0);

    /// <summary>The host's parse of a declaration block as the shared style steps take it.</summary>
    public IReadOnlyList<CssDeclaration> ParseCss(string text) =>
        [.. Host.ParseStyleDeclarations(text).Select(declaration => new CssDeclaration(declaration.Property, declaration.Value, declaration.Important))];

    private void DefineStyleAndDataset(ObjectInstance html)
    {
        var style = Interface("CSSStyleDeclaration", null);
        Accessor(style, "cssText", t => ThisStyle(t).Block.CssText, (t, value) => ThisStyle(t).Block.SetCssText(NullToEmpty(value)));
        Accessor(style, "length", t => ThisStyle(t).Length);
        Accessor(style, "parentRule", t => ThisStyle(t).ParentRule ?? JsValue.Null);
        Accessor(style, "cssFloat", t => ThisStyle(t).Block.GetPropertyValue("float"),
            (t, value) => ThisStyle(t).Block.SetProperty("float", NullToEmpty(value), string.Empty));
        Method(style, "item", 1, (t, args) => ThisStyle(t).Item(Index(args)) ?? new JsString(string.Empty));
        Method(style, "getPropertyValue", 1, (t, args) => ThisStyle(t).Block.GetPropertyValue(Text(args, 0, "getPropertyValue")));
        Method(style, "getPropertyPriority", 1, (t, args) => ThisStyle(t).Block.GetPropertyPriority(Text(args, 0, "getPropertyPriority")));
        Method(style, "setProperty", 2, (t, args) =>
        {
            var target = ThisStyle(t);
            var name = Text(args, 0, "setProperty");
            var value = args.Length > 1 ? NullToEmpty(args[1]) : throw TypeError("Failed to execute 'setProperty': 2 arguments required, but only 1 present.");
            target.Block.SetProperty(name, value, args.Length > 2 ? NullToEmpty(args[2]) : string.Empty);
            return JsValue.Undefined;
        });
        Method(style, "removeProperty", 1, (t, args) => ThisStyle(t).Block.RemoveProperty(Text(args, 0, "removeProperty")));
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
                new StyleDeclarationBlock(() => element.GetAttribute("style") ?? string.Empty, text => element.SetAttribute("style", text), ParseCss, CssNames));
        }, (t, value) => This<Element>(t).SetAttribute("style", TypeConverter.ToString(value)));
        Accessor(prototype, "dataset", t =>
        {
            var wrapper = ThisWrapper(t);
            _ = This<Element>(t);
            return wrapper.Dataset ??= new DomStringMapWrapper(this, _prototypes["DOMStringMap"], wrapper);
        });
    }

    private StyleDeclarationWrapper ThisStyle(JsValue thisObject) => This<StyleDeclarationWrapper>(thisObject, "CSSStyleDeclaration");
}

/// <summary>
/// The CSSStyleDeclaration of an element's style attribute or of a CSS rule's declarations (#1452): the declarations by
/// index, by name through the methods, and as properties with camelCase and dashed names, on the shared
/// <see cref="StyleDeclarationBlock"/>. Unknown names stay ordinary properties of the object.
/// </summary>
internal sealed class StyleDeclarationWrapper(DomBindings bindings, ObjectInstance prototype, StyleDeclarationBlock block)
    : ListWrapper(bindings, prototype)
{
    public StyleDeclarationBlock Block { get; } = block;

    /// <summary>The rule of a rule's declarations (CSSOM <c>parentRule</c>); null for a style attribute's.</summary>
    public JsValue? ParentRule { get; init; }

    public override int Length => Block.Count;

    public override JsValue? Item(int index) => Block.Item(index) is { } property ? new JsString(property) : null;

    public override JsValue Get(JsValue property, JsValue receiver) =>
        PropertyName(property) is { } name ? Block.GetPropertyValue(name) : base.Get(property, receiver);

    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        if (PropertyName(property) is not { } name)
        {
            return base.Set(property, value, receiver);
        }

        Block.SetProperty(name, value.IsNull() ? string.Empty : TypeConverter.ToString(value), string.Empty);
        return true;
    }

    public override bool HasProperty(JsValue property) => PropertyName(property) is not null || base.HasProperty(property);

    /// <summary>The CSS property a key names, unless the object or its prototypes have a property of that key.</summary>
    private string? PropertyName(JsValue property) =>
        property.IsString() && !base.HasProperty(property) ? Block.Names.PropertyName(property.AsString()) : null;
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
        property.IsString() && Owner.GetAttribute(DatasetNames.AttributeName(property.AsString())) is { } value
            ? new PropertyDescriptor(value, writable: true, enumerable: true, configurable: true)
            : base.GetOwnProperty(property);

    public override JsValue Get(JsValue property, JsValue receiver) =>
        property.IsString() && Owner.GetAttribute(DatasetNames.AttributeName(property.AsString())) is { } value
            ? new JsString(value)
            : base.Get(property, receiver);

    public override bool Set(JsValue property, JsValue value, JsValue receiver)
    {
        if (!property.IsString())
        {
            return base.Set(property, value, receiver);
        }

        var name = property.AsString();
        if (!DatasetNames.IsValidPropertyName(name))
        {
            throw _bindings.DomError("SyntaxError", $"Failed to set the '{name}' property on 'DOMStringMap': '{name}' is not a valid property name.");
        }

        try
        {
            Owner.SetAttribute(DatasetNames.AttributeName(name), TypeConverter.ToString(value));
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
        if (property.IsString() && Owner.HasAttribute(DatasetNames.AttributeName(property.AsString())))
        {
            Owner.RemoveAttribute(DatasetNames.AttributeName(property.AsString()));
            return true;
        }

        return base.Delete(property);
    }

    public override bool HasProperty(JsValue property) =>
        (property.IsString() && Owner.HasAttribute(DatasetNames.AttributeName(property.AsString()))) || base.HasProperty(property);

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
                    keys.Add(new JsString(DatasetNames.PropertyName(attribute.LocalName[5..])));
                }
            }
        }

        keys.AddRange(base.GetOwnPropertyKeys(types));
        return keys;
    }


}
