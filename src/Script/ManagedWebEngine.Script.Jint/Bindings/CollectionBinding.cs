using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>NodeList, HTMLCollection, NamedNodeMap, Attr and DOMTokenList.</summary>
internal sealed partial class DomBindings
{
    private void DefineCollections()
    {
        var nodeList = Interface("NodeList", null);
        Accessor(nodeList, "length", t => This<NodeListWrapper>(t, "NodeList").Length);
        Method(nodeList, "item", 1, (t, args) => This<NodeListWrapper>(t, "NodeList").Item(Index(args)) ?? JsValue.Null);
        CopyArrayIteration(nodeList, withForEach: true);

        var collection = Interface("HTMLCollection", null);
        Accessor(collection, "length", t => This<HtmlCollectionWrapper>(t, "HTMLCollection").Length);
        Method(collection, "item", 1, (t, args) => This<HtmlCollectionWrapper>(t, "HTMLCollection").Item(Index(args)) ?? JsValue.Null);
        Method(collection, "namedItem", 1, (t, args) =>
            Wrap(This<HtmlCollectionWrapper>(t, "HTMLCollection").NamedItem(Text(args, 0, "namedItem"))));
        CopyArrayIteration(collection, withForEach: false);

        var map = Interface("NamedNodeMap", null);
        Accessor(map, "length", t => This<NamedNodeMapWrapper>(t, "NamedNodeMap").Length);
        Method(map, "item", 1, (t, args) => This<NamedNodeMapWrapper>(t, "NamedNodeMap").Item(Index(args)) ?? JsValue.Null);
        Method(map, "getNamedItem", 1, (t, args) =>
        {
            var wrapper = This<NamedNodeMapWrapper>(t, "NamedNodeMap");
            var owner = (Element)wrapper.Element.Node;
            var name = Text(args, 0, "getNamedItem");
            name = owner.IsHtml && string.Equals(owner.NodeDocument.ContentType, "text/html", StringComparison.Ordinal)
                ? name.ToLowerInvariant()
                : name;
            foreach (var attribute in owner.Attributes)
            {
                if (attribute.QualifiedName == name)
                {
                    return Attr(wrapper.Element, attribute);
                }
            }

            return JsValue.Null;
        });
        Method(map, "getNamedItemNS", 2, (t, args) =>
        {
            var wrapper = This<NamedNodeMapWrapper>(t, "NamedNodeMap");
            var namespaceUri = NullableText(args, 0);
            namespaceUri = string.IsNullOrEmpty(namespaceUri) ? null : namespaceUri;
            var localName = Text(args, 1, "getNamedItemNS");
            foreach (var attribute in ((Element)wrapper.Element.Node).Attributes)
            {
                if (attribute.NamespaceUri == namespaceUri && attribute.LocalName == localName)
                {
                    return Attr(wrapper.Element, attribute);
                }
            }

            return JsValue.Null;
        });
        CopyArrayIteration(map, withForEach: false);

        var attr = Interface("Attr", null);
        Accessor(attr, "name", t => ThisAttr(t).Attribute.QualifiedName);
        Accessor(attr, "nodeName", t => ThisAttr(t).Attribute.QualifiedName);
        Accessor(attr, "localName", t => ThisAttr(t).Attribute.LocalName);
        Accessor(attr, "namespaceURI", t => Str(ThisAttr(t).Attribute.NamespaceUri));
        Accessor(attr, "prefix", t => Str(ThisAttr(t).Attribute.Prefix));
        Accessor(attr, "nodeType", _ => 2);
        Accessor(attr, "specified", _ => true);
        Accessor(attr, "ownerElement", t =>
        {
            var wrapper = ThisAttr(t);
            return ((Element)wrapper.Element.Node).GetAttributeNS(wrapper.Attribute.NamespaceUri, wrapper.Attribute.LocalName) is null
                ? JsValue.Null
                : wrapper.Element;
        });
        Accessor(attr, "value", t => AttrValue(ThisAttr(t)), (t, value) =>
        {
            var wrapper = ThisAttr(t);
            var text = TypeConverter.ToString(value);
            var owner = (Element)wrapper.Element.Node;
            if (owner.GetAttributeNS(wrapper.Attribute.NamespaceUri, wrapper.Attribute.LocalName) is null)
            {
                wrapper.Attribute = wrapper.Attribute with { Value = text };
            }
            else if (wrapper.Attribute.NamespaceUri is null)
            {
                owner.SetAttribute(wrapper.Attribute.QualifiedName, text);
            }
            else
            {
                owner.SetAttributeNS(wrapper.Attribute.NamespaceUri, wrapper.Attribute.QualifiedName, text);
            }
        });

        var tokens = Interface("DOMTokenList", null);
        Accessor(tokens, "length", t => This<DomTokenListWrapper>(t, "DOMTokenList").Length);
        Accessor(tokens, "value", t => TokenValue(This<DomTokenListWrapper>(t, "DOMTokenList")), (t, value) =>
        {
            var list = This<DomTokenListWrapper>(t, "DOMTokenList");
            list.Owner.SetAttribute(list.AttributeName, TypeConverter.ToString(value));
        });
        Method(tokens, "toString", 0, (t, _) => TokenValue(This<DomTokenListWrapper>(t, "DOMTokenList")));
        Method(tokens, "item", 1, (t, args) => This<DomTokenListWrapper>(t, "DOMTokenList").Item(Index(args)) ?? JsValue.Null);
        Method(tokens, "contains", 1, (t, args) =>
            This<DomTokenListWrapper>(t, "DOMTokenList").Tokens.Contains(Text(args, 0, "contains")));
        Method(tokens, "add", 0, (t, args) =>
        {
            var owner = This<DomTokenListWrapper>(t, "DOMTokenList");
            var added = ValidTokens(args);
            var list = Tokens(owner);
            list.AddRange(added.Where(token => !list.Contains(token)).Distinct());
            SetTokens(owner, list);
            return JsValue.Undefined;
        });
        Method(tokens, "remove", 0, (t, args) =>
        {
            var owner = This<DomTokenListWrapper>(t, "DOMTokenList");
            var removed = ValidTokens(args);
            var list = Tokens(owner);
            list.RemoveAll(removed.Contains);
            SetTokens(owner, list);
            return JsValue.Undefined;
        });
        Method(tokens, "toggle", 1, (t, args) =>
        {
            var owner = This<DomTokenListWrapper>(t, "DOMTokenList");
            var token = ValidTokens(args.Length > 0 ? [args[0]] : [JsValue.Undefined])[0];
            var hasForce = args.Length > 1 && !args[1].IsUndefined();
            var force = hasForce && TypeConverter.ToBoolean(args[1]);
            var list = Tokens(owner);
            if (list.Contains(token))
            {
                if (!hasForce || !force)
                {
                    list.Remove(token);
                    SetTokens(owner, list);
                    return false;
                }

                return true;
            }

            if (!hasForce || force)
            {
                list.Add(token);
                SetTokens(owner, list);
                return true;
            }

            return false;
        });
        Method(tokens, "replace", 2, (t, args) =>
        {
            var owner = This<DomTokenListWrapper>(t, "DOMTokenList");
            var pair = ValidTokens([args.Length > 0 ? args[0] : JsValue.Undefined, args.Length > 1 ? args[1] : JsValue.Undefined]);
            var list = Tokens(owner);
            var index = list.IndexOf(pair[0]);
            if (index < 0)
            {
                return false;
            }

            if (list.Contains(pair[1]))
            {
                list.RemoveAt(index);
            }
            else
            {
                list[index] = pair[1];
            }

            SetTokens(owner, list);
            return true;
        });
        CopyArrayIteration(tokens, withForEach: true);
    }

    /// <summary>The Attr object of one attribute of an element: the same object while the attribute keeps its names.</summary>
    public AttrWrapper Attr(NodeWrapper element, Dom.Attribute attribute)
    {
        element.Attrs ??= [];
        var key = (attribute.NamespaceUri, attribute.LocalName);
        if (!element.Attrs.TryGetValue(key, out var wrapper))
        {
            wrapper = new AttrWrapper(this, _prototypes["Attr"], element, attribute);
            element.Attrs[key] = wrapper;
        }

        wrapper.Attribute = attribute;
        return wrapper;
    }

    private static string AttrValue(AttrWrapper wrapper) =>
        ((Element)wrapper.Element.Node).GetAttributeNS(wrapper.Attribute.NamespaceUri, wrapper.Attribute.LocalName)
        ?? wrapper.Attribute.Value;

    private T This<T>(JsValue thisObject, string interfaceName)
        where T : ListWrapper =>
        thisObject is T wrapper && wrapper.Bindings == this ? wrapper : throw TypeError($"Illegal invocation: not a {interfaceName}");

    private AttrWrapper ThisAttr(JsValue thisObject) =>
        thisObject is AttrWrapper wrapper && wrapper.Element.Bindings == this ? wrapper : throw TypeError("Illegal invocation");

    private static int Index(JsValue[] args)
    {
        var value = args.Length > 0 ? TypeConverter.ToUint32(args[0]) : 0u;
        return value > int.MaxValue ? -1 : (int)value;
    }

    /// <summary>
    /// Iteration as browsers give NodeList and DOMTokenList (forEach, keys, values, entries) and every collection
    /// (@@iterator), over length and the indexed items.
    /// </summary>
    private void CopyArrayIteration(ObjectInstance prototype, bool withForEach)
    {
        var functions = (ObjectInstance)Engine.Evaluate(global::Jint.Engine.PrepareScript(IterationSource, SourceUrl));
        if (withForEach)
        {
            foreach (var name in new[] { "forEach", "keys", "values", "entries" })
            {
                prototype.FastSetProperty(name, new PropertyDescriptor(functions.Get(name), true, true, true));
            }
        }

        var iterator = ((ObjectInstance)Engine.GetValue("Symbol")).Get("iterator");
        prototype.FastSetProperty(iterator, new PropertyDescriptor(functions.Get("values"), true, false, true));
    }

    private const string IterationSource = """
        ({
          forEach: function forEach(callback, thisArg) {
            for (let i = 0; i < this.length; i++) { callback.call(thisArg, this[i], i, this); }
          },
          keys: function* keys() { for (let i = 0; i < this.length; i++) { yield i; } },
          values: function* values() { for (let i = 0; i < this.length; i++) { yield this[i]; } },
          entries: function* entries() { for (let i = 0; i < this.length; i++) { yield [i, this[i]]; } }
        })
        """;

    /// <summary>The DOMTokenList token checks: an empty token is a SyntaxError, one with whitespace an InvalidCharacterError.</summary>
    private static List<string> ValidTokens(JsValue[] args)
    {
        var tokens = new List<string>(args.Length);
        foreach (var arg in args)
        {
            var token = TypeConverter.ToString(arg);
            if (token.Length == 0)
            {
                throw new DomException("SyntaxError", "The token must not be empty.");
            }

            if (token.AsSpan().IndexOfAny(" \t\n\f\r") >= 0)
            {
                throw new DomException("InvalidCharacterError", $"The token '{token}' contains whitespace.");
            }

            tokens.Add(token);
        }

        return tokens;
    }

    private static List<string> Tokens(DomTokenListWrapper wrapper)
    {
        var tokens = wrapper.Tokens;
        var list = new List<string>(tokens.Count);
        for (var i = 0; i < tokens.Count; i++)
        {
            list.Add(tokens[i]);
        }

        return list;
    }

    /// <summary>The DOMTokenList update steps: no attribute and no tokens leaves the element without one.</summary>
    private static void SetTokens(DomTokenListWrapper wrapper, List<string> tokens)
    {
        if (!wrapper.Owner.HasAttribute(wrapper.AttributeName) && tokens.Count == 0)
        {
            return;
        }

        wrapper.Owner.SetAttribute(wrapper.AttributeName, string.Join(' ', tokens));
    }

    private static string TokenValue(DomTokenListWrapper wrapper) => wrapper.Owner.GetAttribute(wrapper.AttributeName) ?? string.Empty;
}
