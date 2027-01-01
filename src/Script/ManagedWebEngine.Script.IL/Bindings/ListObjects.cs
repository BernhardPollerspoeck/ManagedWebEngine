using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>A NodeList (DOM 4.2.10.1): live over a parent's children, or static (querySelectorAll).</summary>
internal sealed class NodeListData(Func<IReadOnlyList<Node>> items)
{
    public IReadOnlyList<Node> Items => items();
}

/// <summary>An HTMLCollection (DOM 4.2.10.2): live, the elements below a root (or its children only) that pass a filter, in tree order.</summary>
internal sealed class HtmlCollectionData(Node root, bool childrenOnly, Func<Element, bool> filter)
{
    public IReadOnlyList<Element> Items
    {
        get
        {
            var list = new List<Element>();
            if (childrenOnly)
            {
                for (var child = root.FirstChild; child is not null; child = child.NextSibling)
                {
                    if (child is Element element && filter(element))
                    {
                        list.Add(element);
                    }
                }

                return list;
            }

            foreach (var element in FormValidation.Descendants(root))
            {
                if (filter(element))
                {
                    list.Add(element);
                }
            }

            return list;
        }
    }
}

/// <summary>A DOMTokenList over an element's attribute (class, part).</summary>
internal sealed record TokenListData(Element Owner, string AttributeName)
{
    public ClassList Tokens => DomTokenListOperations.Parsed(Owner, AttributeName);
}

/// <summary>The NamedNodeMap of an element's attributes.</summary>
internal sealed record NamedNodeMapData(Element Owner);

/// <summary>
/// An Attr: the attribute of its element while that attribute (by its identity in the element's list) is there, else a
/// copy with the value it had when it was removed; an attribute of the same name added later is a new one.
/// </summary>
internal sealed class AttrData(Element owner, Dom.Attribute attribute, int id)
{
    private bool _detached;

    public Element Owner { get; } = owner;

    /// <summary>The attribute's identity in the owner's list (<see cref="AttributeList.IdAt"/>).</summary>
    public int Id { get; } = id;

    /// <summary>The attribute's names, and its value once it is detached.</summary>
    public Dom.Attribute Attribute { get; set; } = attribute;

    public bool Attached => !_detached;

    public string Value => Attached ? Owner.GetAttributeNS(Attribute.NamespaceUri, Attribute.LocalName) ?? Attribute.Value : Attribute.Value;

    /// <summary>The attribute left the element: from now on the Attr keeps it as it was then.</summary>
    public void Detach(Dom.Attribute removed)
    {
        Attribute = removed;
        _detached = true;
    }
}

/// <summary>
/// A CSSStyleDeclaration: the shared steps over an element's style attribute text, or over a CSS rule's declarations (its
/// parentRule, #1576).
/// </summary>
internal sealed record StyleData(Element? Owner, StyleDeclarationBlock Block, CssRuleModel? Rule = null);

/// <summary>The DOMStringMap of an element's data-* attributes.</summary>
internal sealed record DatasetData(Element Owner);

/// <summary>
/// The wrapper of a list (NodeList, HTMLCollection, DOMTokenList, NamedNodeMap): its items as read-only indexed
/// properties in front of the ordinary ones (WebIDL 3.9, indexed property getters).
/// </summary>
internal sealed class ListObject(JsObject prototype, object target, DomBindings bindings, Func<int> count, Func<int, object> item)
    : HostObject(prototype, target, bindings)
{
    protected override bool IsExoticStorage => true;

    public int Count => count();

    public object Item(int index) => item(index);

    public override PropertySlot? GetOwn(string key)
    {
        if (IsIndex(key))
        {
            var index = uint.Parse(key, System.Globalization.CultureInfo.InvariantCulture);
            return index < (uint)count() ? new PropertySlot(item((int)index), PropertyFlags.Enumerable | PropertyFlags.Configurable) : null;
        }

        return base.GetOwn(key);
    }

    public override IEnumerable<string> OwnKeys()
    {
        var n = count();
        var keys = new List<string>(n);
        for (var i = 0; i < n; i++)
        {
            keys.Add(i.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return keys.Concat(base.OwnKeys().Where(k => !IsIndex(k)));
    }

    public override void DefineOwn(string key, PropertySlot slot)
    {
        // The indexed properties are read-only: a write to one changes nothing.
        if (!IsIndex(key))
        {
            base.DefineOwn(key, slot);
        }
    }

    /// <summary>Defining an indexed property fails (WebIDL 3.9.3, no indexed property setter): Object.defineProperty throws.</summary>
    public override bool DefineOwnProperty(object key, PropertyDescriptor descriptor) =>
        !(key is string name && IsIndex(name)) && base.DefineOwnProperty(key, descriptor);
}

/// <summary>
/// The wrapper of a named-property object (DOMStringMap, CSSStyleDeclaration): reads, writes, <c>in</c>, <c>delete</c>
/// and the own keys of the names it supports go to the element's attributes.
/// </summary>
internal sealed class NamedObject : HostObject
{
    private readonly Func<string, string?> _get;
    private readonly Func<string, object, bool> _set;
    private readonly Func<string, bool> _delete;
    private readonly Func<IEnumerable<string>> _names;

    public NamedObject(JsObject prototype, object target, DomBindings bindings, Func<string, string?> get, Func<string, object, bool> set,
        Func<string, bool> delete, Func<IEnumerable<string>> names) : base(prototype, target, bindings)
    {
        _get = get;
        _set = set;
        _delete = delete;
        _names = names;
        // Every access goes through the overridden internal methods, as for a proxy.
        IsProxy = true;
    }

    protected override bool IsExoticStorage => true;

    private bool Shadowed(string key) => GetStored(key) is not null || (Prototype is { } p && Operations.HasProperty(p, key));

    public override PropertySlot? GetOwn(string key) =>
        GetStored(key) is null && !Shadowed(key) && _get(key) is { } value
            ? new PropertySlot(value, PropertyFlags.All)
            : base.GetOwn(key);

    public override PropertySlot? GetOwnKey(object key) => key is string name ? GetOwn(name) : base.GetOwnKey(key);

    public override object Get(object key, object receiver)
    {
        if (key is string name && !Shadowed(name) && _get(name) is { } value)
        {
            return value;
        }

        if (base.GetOwnKey(key) is { } slot)
        {
            return slot.IsAccessor ? slot.Getter is JsFunction getter ? getter.CallGetter(receiver) : Undefined.Value : slot.Value;
        }

        return Prototype is { } parent ? Operations.GetFrom(parent, key, receiver) : Undefined.Value;
    }

    public override bool Set(object key, object value, object receiver)
    {
        if (key is string name && !Shadowed(name) && _set(name, value))
        {
            return true;
        }

        var own = GetOwnKey(key);
        if (own is null && Prototype is { } parent && Operations.HasProperty(parent, key))
        {
            return parent.Set(key, value, receiver);
        }

        own ??= new PropertySlot(Undefined.Value, PropertyFlags.All);
        return Operations.SetWithOwnDescriptor(own, key, value, receiver);
    }

    public override bool HasProperty(object key) =>
        (key is string name && !Shadowed(name) && _get(name) is not null) || base.GetOwnKey(key) is not null
        || (Prototype is { } parent && Operations.HasProperty(parent, key));

    public override bool DeleteOwn(string key) => (GetStored(key) is null && _delete(key)) || base.DeleteOwn(key);

    public override bool Delete(object key) => key is string name ? DeleteOwn(name) : base.Delete(key);

    public override IEnumerable<string> OwnKeys() => _names().Concat(base.OwnKeys());
}
