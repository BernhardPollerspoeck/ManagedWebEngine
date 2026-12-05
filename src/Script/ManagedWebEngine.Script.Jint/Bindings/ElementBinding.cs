using Jint;
using Jint.Native;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>Element: names, attributes, id/className/classList, matches/closest and the element queries.</summary>
internal sealed partial class DomBindings
{
    private void DefineElement()
    {
        var element = Interface("Element", "Node");
        Accessor(element, "tagName", t => This<Element>(t).TagName);
        Accessor(element, "localName", t => This<Element>(t).LocalName);
        Accessor(element, "namespaceURI", t => Str(This<Element>(t).NamespaceUri));
        Accessor(element, "prefix", t => Str(This<Element>(t).Prefix));
        Accessor(element, "id", t => This<Element>(t).GetAttribute("id") ?? string.Empty,
            (t, value) => This<Element>(t).SetAttribute("id", TypeConverter.ToString(value)));
        Accessor(element, "className", t => This<Element>(t).GetAttribute("class") ?? string.Empty,
            (t, value) => This<Element>(t).SetAttribute("class", TypeConverter.ToString(value)));
        Accessor(element, "classList", t =>
        {
            var wrapper = ThisWrapper(t);
            _ = This<Element>(t);
            return wrapper.ClassList ??= new DomTokenListWrapper(this, _prototypes["DOMTokenList"], wrapper, "class");
        }, (t, value) => This<Element>(t).SetAttribute("class", TypeConverter.ToString(value)));
        // CSS Shadow Parts 4.1 (#1306): the part attribute as a DOMTokenList; [PutForwards=value].
        Accessor(element, "part", t =>
        {
            var wrapper = ThisWrapper(t);
            _ = This<Element>(t);
            return wrapper.Part ??= new DomTokenListWrapper(this, _prototypes["DOMTokenList"], wrapper, "part");
        }, (t, value) => This<Element>(t).SetAttribute("part", TypeConverter.ToString(value)));
        Accessor(element, "attributes", t =>
        {
            var wrapper = ThisWrapper(t);
            _ = This<Element>(t);
            return wrapper.Attributes ??= new NamedNodeMapWrapper(this, _prototypes["NamedNodeMap"], wrapper);
        });

        Method(element, "getAttribute", 1, (t, args) => Str(This<Element>(t).GetAttribute(Text(args, 0, "getAttribute"))));
        Method(element, "getAttributeNS", 2, (t, args) =>
            Str(This<Element>(t).GetAttributeNS(NullableText(args, 0), Text(args, 1, "getAttributeNS"))));
        Method(element, "setAttribute", 2, (t, args) =>
        {
            var name = Text(args, 0, "setAttribute");
            This<Element>(t).SetAttribute(name, Text(args, 1, "setAttribute"));
            return JsValue.Undefined;
        });
        Method(element, "setAttributeNS", 3, (t, args) =>
        {
            This<Element>(t).SetAttributeNS(NullableText(args, 0), Text(args, 1, "setAttributeNS"), Text(args, 2, "setAttributeNS"));
            return JsValue.Undefined;
        });
        Method(element, "removeAttribute", 1, (t, args) =>
        {
            This<Element>(t).RemoveAttribute(Text(args, 0, "removeAttribute"));
            return JsValue.Undefined;
        });
        Method(element, "hasAttribute", 1, (t, args) => This<Element>(t).HasAttribute(Text(args, 0, "hasAttribute")));
        Method(element, "hasAttributes", 0, (t, _) => This<Element>(t).Attributes.Count > 0);
        Method(element, "getAttributeNames", 0, (t, _) =>
        {
            var names = new List<JsValue>();
            foreach (var attribute in This<Element>(t).Attributes)
            {
                names.Add(attribute.QualifiedName);
            }

            return new JsArray(Engine, names.ToArray());
        });
        Method(element, "toggleAttribute", 1, (t, args) =>
        {
            var target = This<Element>(t);
            var name = Text(args, 0, "toggleAttribute");
            var hasForce = args.Length > 1 && !args[1].IsUndefined();
            var force = hasForce && TypeConverter.ToBoolean(args[1]);
            if (!target.HasAttribute(name))
            {
                if (!hasForce || force)
                {
                    target.SetAttribute(name, string.Empty);
                    return true;
                }

                return false;
            }

            if (!hasForce || !force)
            {
                target.RemoveAttribute(name);
                return false;
            }

            return true;
        });
        Method(element, "getAttributeNode", 1, (t, args) =>
        {
            var target = This<Element>(t);
            var name = Text(args, 0, "getAttributeNode");
            foreach (var attribute in target.Attributes)
            {
                if (attribute.QualifiedName == (target.IsHtml ? name.ToLowerInvariant() : name))
                {
                    return Attr(ThisWrapper(t), attribute);
                }
            }

            return JsValue.Null;
        });
        Method(element, "matches", 1, (t, args) => Host.MatchesSelector(This<Element>(t), Text(args, 0, "matches")));
        Method(element, "webkitMatchesSelector", 1, (t, args) =>
            Host.MatchesSelector(This<Element>(t), Text(args, 0, "webkitMatchesSelector")));
        Method(element, "closest", 1, (t, args) =>
        {
            var selectors = Text(args, 0, "closest");
            for (var current = This<Element>(t); current is not null; current = current.ParentElement)
            {
                if (Host.MatchesSelector(current, selectors))
                {
                    return Wrap(current);
                }
            }

            return JsValue.Null;
        });
        DefineMarkup(element);
        DefineElementQueries(element);
        DefineParentNode(element);
        DefineChildNode(element);
        DefineNonDocumentTypeChildNode(element);
    }

    private static string? NullableText(JsValue[] args, int index) =>
        args.Length <= index || args[index].IsNull() || args[index].IsUndefined() ? null : TypeConverter.ToString(args[index]);
}
