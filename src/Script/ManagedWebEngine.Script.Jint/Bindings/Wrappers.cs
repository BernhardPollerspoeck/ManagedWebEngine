using System.Globalization;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>The script object of an event target other than the window (the global object is the window's).</summary>
internal class TargetWrapper : ObjectInstance
{
    public TargetWrapper(DomBindings bindings, EventTarget target, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Target = target;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public EventTarget Target { get; }
}

/// <summary>The script object of an AbortController: its signal stays here, out of reach of script.</summary>
internal sealed class AbortControllerWrapper : ObjectInstance
{
    public AbortControllerWrapper(DomBindings bindings, AbortSignal signal, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Signal = signal;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public AbortSignal Signal { get; }
}

/// <summary>The script object of one event; its prototype is the interface prototype of the event's class.</summary>
internal sealed class EventWrapper : ObjectInstance
{
    public EventWrapper(DomBindings bindings, Event @event, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Event = @event;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public Event Event { get; }
}

/// <summary>
/// The script object of one node. Its prototype is the node's interface prototype; the [SameObject] attributes
/// (childNodes, children, classList, attributes) are created once and kept here.
/// </summary>
internal sealed class NodeWrapper : TargetWrapper
{
    public NodeWrapper(DomBindings bindings, Node node, ObjectInstance prototype) : base(bindings, node, prototype) => Node = node;

    public Node Node { get; }

    /// <summary>Gives the wrapper the prototype of a custom element's class (its upgrade, HTML 4.13.5).</summary>
    public void SetInterfacePrototype(ObjectInstance prototype) => Prototype = prototype;

    public NodeListWrapper? ChildNodes { get; set; }

    public HtmlCollectionWrapper? Children { get; set; }

    public DomTokenListWrapper? ClassList { get; set; }

    public DomTokenListWrapper? Part { get; set; }

    public NamedNodeMapWrapper? Attributes { get; set; }

    public StyleDeclarationWrapper? Style { get; set; }

    /// <summary>The live StyleSheetList of a document or shadow root (#1452).</summary>
    public SheetListWrapper? StyleSheets { get; set; }

    public DomStringMapWrapper? Dataset { get; set; }

    /// <summary>form.elements and fieldset.elements (#1315), the same object on every access.</summary>
    public HtmlCollectionWrapper? FormElements { get; set; }

    /// <summary>document.scripts (#1448), the same live HTMLCollection on every access.</summary>
    public HtmlCollectionWrapper? Scripts { get; set; }

    /// <summary>select.options (#1607), the same live HTMLCollection on every access.</summary>
    public HtmlCollectionWrapper? Options { get; set; }

    /// <summary>The labels of a labelable element (#1315), the same live NodeList on every access.</summary>
    public NodeListWrapper? Labels { get; set; }

    /// <summary>The ValidityState of a form control (#1315), the same object on every access.</summary>
    public ValidityStateWrapper? Validity { get; set; }

    /// <summary>The Attr objects handed out for this element, by namespace and local name, so each stays the same object.</summary>
    public Dictionary<(string? Namespace, string LocalName), AttrWrapper>? Attrs { get; set; }
}

/// <summary>
/// The base of the array-like wrappers (NodeList, HTMLCollection, NamedNodeMap, DOMTokenList): indexed own properties
/// from 0 to length - 1, read on every access, so the live collections always show the current tree.
/// </summary>
internal abstract class ListWrapper : ObjectInstance
{
    protected ListWrapper(DomBindings bindings, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public abstract int Length { get; }

    /// <summary>The item at <paramref name="index"/>, or null past the end.</summary>
    public abstract JsValue? Item(int index);

    public override PropertyDescriptor GetOwnProperty(JsValue property)
    {
        if (TryGetIndex(property, out var index) && Item(index) is { } item)
        {
            return new PropertyDescriptor(item, writable: false, enumerable: true, configurable: true);
        }

        return base.GetOwnProperty(property);
    }

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        if (TryGetIndex(property, out var index))
        {
            return Item(index) ?? JsValue.Undefined;
        }

        return base.Get(property, receiver);
    }

    public override bool Set(JsValue property, JsValue value, JsValue receiver) =>
        !TryGetIndex(property, out _) && base.Set(property, value, receiver);

    public override bool DefineOwnProperty(JsValue property, PropertyDescriptor desc) =>
        !TryGetIndex(property, out _) && base.DefineOwnProperty(property, desc);

    public override List<JsValue> GetOwnPropertyKeys(Types types = Types.Empty | Types.String | Types.Symbol)
    {
        var keys = new List<JsValue>();
        if ((types & Types.String) != 0)
        {
            var length = Length;
            for (var i = 0; i < length; i++)
            {
                keys.Add(new JsString(i.ToString(CultureInfo.InvariantCulture)));
            }
        }

        keys.AddRange(base.GetOwnPropertyKeys(types));
        return keys;
    }

    /// <summary>An array index property key: a number or its canonical decimal string.</summary>
    internal static bool TryGetIndex(JsValue property, out int index)
    {
        index = -1;
        if (property.IsNumber())
        {
            var number = property.AsNumber();
            if (number >= 0 && number < int.MaxValue && Math.Floor(number) == number)
            {
                index = (int)number;
                return true;
            }

            return false;
        }

        if (!property.IsString())
        {
            return false;
        }

        var text = property.AsString();
        if (text.Length == 0 || text.Length > 10 || (text.Length > 1 && text[0] == '0'))
        {
            return false;
        }

        foreach (var c in text)
        {
            if (c is < '0' or > '9')
            {
                return false;
            }
        }

        if (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out index))
        {
            index = -1;
            return false;
        }

        return true;
    }
}

/// <summary>A NodeList: live over the children of a node (childNodes), or a static snapshot (querySelectorAll).</summary>
internal sealed class NodeListWrapper : ListWrapper
{
    private readonly Node? _parent;
    private readonly IReadOnlyList<Node>? _items;
    private readonly Func<IReadOnlyList<Node>>? _live;

    public NodeListWrapper(DomBindings bindings, ObjectInstance prototype, Node parent) : base(bindings, prototype) => _parent = parent;

    public NodeListWrapper(DomBindings bindings, ObjectInstance prototype, IReadOnlyList<Node> items) : base(bindings, prototype) =>
        _items = items;

    /// <summary>A live NodeList whose nodes <paramref name="live"/> computes on every access (labels, RadioNodeList).</summary>
    public NodeListWrapper(DomBindings bindings, ObjectInstance prototype, Func<IReadOnlyList<Node>> live) : base(bindings, prototype) =>
        _live = live;

    public override int Length => _live?.Invoke().Count ?? _items?.Count ?? _parent!.ChildNodes.Count;

    public override JsValue? Item(int index)
    {
        if (index < 0)
        {
            return null;
        }

        if ((_live?.Invoke() ?? _items) is { } items)
        {
            return index < items.Count ? Bindings.Wrap(items[index]) : null;
        }

        var child = _parent!.FirstChild;
        for (var i = 0; child is not null && i < index; i++)
        {
            child = child.NextSibling;
        }

        return child is null ? null : Bindings.Wrap(child);
    }
}

/// <summary>
/// A live HTMLCollection: the elements under <c>root</c> (its children only, or all descendants in tree order) that pass
/// the filter, recomputed on every access.
/// </summary>
internal class HtmlCollectionWrapper : ListWrapper
{
    private readonly Node _root;
    private readonly bool _childrenOnly;
    private readonly Func<Element, bool> _filter;

    public HtmlCollectionWrapper(DomBindings bindings, ObjectInstance prototype, Node root, bool childrenOnly, Func<Element, bool> filter)
        : base(bindings, prototype)
    {
        _root = root;
        _childrenOnly = childrenOnly;
        _filter = filter;
    }

    public override int Length => Elements().Count();

    public override JsValue? Item(int index)
    {
        if (index < 0)
        {
            return null;
        }

        var element = Elements().Skip(index).FirstOrDefault();
        return element is null ? null : Bindings.Wrap(element);
    }

    /// <summary>namedItem: the first element whose id is the key, or an HTML element whose name attribute is.</summary>
    public Element? NamedItem(string key)
    {
        if (key.Length == 0)
        {
            return null;
        }

        return Elements().FirstOrDefault(element =>
            element.Id == key || (element.IsHtml && element.GetAttribute("name") == key));
    }

    /// <summary>The node the collection is rooted at.</summary>
    protected virtual Node Root => _root;

    public IEnumerable<Element> Elements()
    {
        var root = Root;
        if (_childrenOnly)
        {
            for (var child = root.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element element && _filter(element))
                {
                    yield return element;
                }
            }

            yield break;
        }

        var node = root.FirstChild;
        while (node is not null)
        {
            if (node is Element element && _filter(element))
            {
                yield return element;
            }

            if (node.FirstChild is { } first)
            {
                node = first;
                continue;
            }

            while (node is not null && node != root && node.NextSibling is null)
            {
                node = node.ParentNode;
            }

            node = node is null || node == root ? null : node.NextSibling;
        }
    }
}

/// <summary>
/// form.elements (HTMLFormControlsCollection, #1315): the listed elements of the form's tree whose form owner is the form, but
/// no image buttons, in tree order; live. A name or id is also a property of the collection, as namedItem gives it.
/// </summary>
internal sealed class FormControlsCollectionWrapper(DomBindings bindings, ObjectInstance prototype, Element form)
    : HtmlCollectionWrapper(bindings, prototype, form, childrenOnly: false,
        e => DomBindings.IsListedElement(e) && !(e.LocalName == "input" && FormValidation.InputType(e) == "image") && FormValidation.FormOwner(e) == form)
{
    protected override Node Root => form.GetRootNode();

    public override JsValue Get(JsValue property, JsValue receiver)
    {
        var value = base.Get(property, receiver);
        return value.IsUndefined() && property.IsString() && Bindings.FormControlsNamedItem(this, property.AsString()) is var named && !named.IsNull()
            ? named
            : value;
    }
}

/// <summary>The ValidityState of a form control (#1315): its flags read on every access.</summary>
internal sealed class ValidityStateWrapper : ObjectInstance
{
    public ValidityStateWrapper(DomBindings bindings, ObjectInstance prototype, Element control) : base(bindings.Engine)
    {
        Bindings = bindings;
        Control = control;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public Element Control { get; }
}

/// <summary>The NamedNodeMap of an element's attributes (element.attributes), live.</summary>
internal sealed class NamedNodeMapWrapper(DomBindings bindings, ObjectInstance prototype, NodeWrapper element) : ListWrapper(bindings, prototype)
{
    public NodeWrapper Element { get; } = element;

    private Element Owner => (Element)Element.Node;

    public override int Length => Owner.Attributes.Count;

    public override JsValue? Item(int index) =>
        index >= 0 && index < Owner.Attributes.Count ? Bindings.Attr(Element, Owner.Attributes[index]) : null;
}

/// <summary>
/// An Attr: one attribute of an element, by namespace and local name. The DOM keeps attributes as values, not nodes, so
/// Attr is not a Node here; its value reads and writes the element's attribute.
/// </summary>
internal sealed class AttrWrapper : ObjectInstance
{
    public AttrWrapper(DomBindings bindings, ObjectInstance prototype, NodeWrapper element, Dom.Attribute attribute) : base(bindings.Engine)
    {
        Element = element;
        Attribute = attribute;
        Prototype = prototype;
    }

    public NodeWrapper Element { get; }

    /// <summary>The attribute's names, and its value as last seen (kept when it is removed from the element).</summary>
    public Dom.Attribute Attribute { get; set; }
}

/// <summary>The DOMTokenList of an element's class attribute (classList) or part attribute (part, #1306), live.</summary>
internal sealed class DomTokenListWrapper(DomBindings bindings, ObjectInstance prototype, NodeWrapper element, string attributeName) : ListWrapper(bindings, prototype)
{
    public Element Owner => (Element)element.Node;

    /// <summary>The attribute the list reflects: class or part.</summary>
    public string AttributeName => attributeName;

    /// <summary>The attribute's tokens.</summary>
    public ClassList Tokens => attributeName == "class" ? Owner.ClassList : Owner.Part;

    public override int Length => Tokens.Count;

    public override JsValue? Item(int index)
    {
        var tokens = Tokens;
        return index >= 0 && index < tokens.Count ? new JsString(tokens[index]) : null;
    }
}

/// <summary>
/// The window's frames by index (#1324): <c>window[i]</c> and <c>frames[i]</c> are the i-th frame's window. An object in the
/// global object's prototype chain between Window.prototype and EventTarget.prototype, where browsers keep the window's named
/// properties object: Jint's global object cannot answer index keys itself.
/// </summary>
internal sealed class WindowFramesWrapper : ObjectInstance
{
    private readonly DomBindings _bindings;

    public WindowFramesWrapper(DomBindings bindings, ObjectInstance? prototype) : base(bindings.Engine)
    {
        _bindings = bindings;
        Prototype = prototype;
    }

    private JsValue? Frame(JsValue property) =>
        ListWrapper.TryGetIndex(property, out var index) && _bindings.Host.FrameAt(index) is { } frame ? _bindings.WindowObject(frame) : null;

    public override PropertyDescriptor GetOwnProperty(JsValue property) =>
        Frame(property) is { } frame
            ? new PropertyDescriptor(frame, writable: false, enumerable: true, configurable: true)
            : base.GetOwnProperty(property);

    public override JsValue Get(JsValue property, JsValue receiver) => Frame(property) ?? base.Get(property, receiver);
}
