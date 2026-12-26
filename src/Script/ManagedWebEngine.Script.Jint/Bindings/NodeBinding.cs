using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>Node, and the ParentNode, ChildNode and NonDocumentTypeChildNode mixins its subtypes share.</summary>
internal sealed partial class DomBindings
{
    private void DefineNode()
    {
        var node = Interface("Node", "EventTarget");
        var constructor = (ObjectInstance)Engine.GetValue("Node");
        foreach (var (name, value) in new[]
                 {
                     ("ELEMENT_NODE", 1), ("ATTRIBUTE_NODE", 2), ("TEXT_NODE", 3), ("CDATA_SECTION_NODE", 4),
                     ("ENTITY_REFERENCE_NODE", 5), ("ENTITY_NODE", 6), ("PROCESSING_INSTRUCTION_NODE", 7), ("COMMENT_NODE", 8),
                     ("DOCUMENT_NODE", 9), ("DOCUMENT_TYPE_NODE", 10), ("DOCUMENT_FRAGMENT_NODE", 11), ("NOTATION_NODE", 12),
                     ("DOCUMENT_POSITION_DISCONNECTED", 1), ("DOCUMENT_POSITION_PRECEDING", 2), ("DOCUMENT_POSITION_FOLLOWING", 4),
                     ("DOCUMENT_POSITION_CONTAINS", 8), ("DOCUMENT_POSITION_CONTAINED_BY", 16),
                     ("DOCUMENT_POSITION_IMPLEMENTATION_SPECIFIC", 32),
                 })
        {
            Constant(constructor, name, value);
            Constant(node, name, value);
        }

        Accessor(node, "nodeType", t => (int)This<Node>(t).NodeType);
        Accessor(node, "nodeName", t => This<Node>(t).NodeName);
        Accessor(node, "ownerDocument", t => Wrap(This<Node>(t).OwnerDocument));
        Accessor(node, "isConnected", t => This<Node>(t).IsConnected);
        Accessor(node, "baseURI", t => NodeOperations.DocumentBaseUrl(This<Node>(t).NodeDocument));
        Accessor(node, "parentNode", t => Wrap(This<Node>(t).ParentNode));
        Accessor(node, "parentElement", t => Wrap(This<Node>(t).ParentElement));
        Accessor(node, "firstChild", t => Wrap(This<Node>(t).FirstChild));
        Accessor(node, "lastChild", t => Wrap(This<Node>(t).LastChild));
        Accessor(node, "previousSibling", t => Wrap(This<Node>(t).PreviousSibling));
        Accessor(node, "nextSibling", t => Wrap(This<Node>(t).NextSibling));
        Accessor(node, "childNodes", t =>
        {
            var wrapper = ThisWrapper(t);
            return wrapper.ChildNodes ??= new NodeListWrapper(this, _prototypes["NodeList"], wrapper.Node);
        });
        Accessor(node, "nodeValue", t => Str(This<Node>(t).NodeValue), (t, value) => This<Node>(t).NodeValue = NullToEmpty(value));
        Accessor(node, "textContent",
            t => This<Node>(t) is Dom.Document or DocumentType ? JsValue.Null : Str(This<Node>(t).TextContent),
            (t, value) =>
            {
                var target = This<Node>(t);
                if (target is not (Dom.Document or DocumentType))
                {
                    target.TextContent = NullToEmpty(value);
                }
            });

        Method(node, "hasChildNodes", 0, (t, _) => This<Node>(t).HasChildNodes);
        Method(node, "getRootNode", 0, (t, _) =>
        {
            Node root = This<Node>(t);
            while (root.ParentNode is { } parent)
            {
                root = parent;
            }

            return Wrap(root);
        });
        Method(node, "appendChild", 1, (t, args) => Wrap(This<Node>(t).AppendChild(ToNode(args, 0, "appendChild"))));
        Method(node, "insertBefore", 2, (t, args) =>
        {
            var newNode = ToNode(args, 0, "insertBefore");
            if (args.Length < 2)
            {
                throw TypeError("Failed to execute 'insertBefore': 2 arguments required, but only 1 present.");
            }

            return Wrap(This<Node>(t).InsertBefore(newNode, ToNullableNode(args, 1, "insertBefore")));
        });
        Method(node, "removeChild", 1, (t, args) => Wrap(This<Node>(t).RemoveChild(ToNode(args, 0, "removeChild"))));
        Method(node, "replaceChild", 2, (t, args) =>
            Wrap(This<Node>(t).ReplaceChild(ToNode(args, 0, "replaceChild"), ToNode(args, 1, "replaceChild"))));
        Method(node, "cloneNode", 0, (t, args) =>
        {
            var clone = This<Node>(t).CloneNode(args.Length > 0 && TypeConverter.ToBoolean(args[0]));
            // The copies are created without the synchronous custom elements flag: a defined one is upgraded afterwards.
            EnqueueUpgrades(clone);
            return Wrap(clone);
        });
        Method(node, "contains", 1, (t, args) => This<Node>(t).Contains(ToNullableNode(args, 0, "contains")));
        // compareDocumentPosition (DOM 4.4, #1421: the WPT editing harness orders its boundary points with it); attributes are no
        // nodes of their own here.
        Method(node, "compareDocumentPosition", 1, (t, args) =>
            NodeOperations.CompareDocumentPosition(This<Node>(t), ToNode(args, 0, "compareDocumentPosition")));
        Method(node, "isSameNode", 1, (t, args) => This<Node>(t) == ToNullableNode(args, 0, "isSameNode"));
    }

    /// <summary>ParentNode (Document, DocumentFragment, Element): element children, append/prepend and the selector queries.</summary>
    private void DefineParentNode(ObjectInstance prototype)
    {
        Accessor(prototype, "children", t =>
        {
            var wrapper = ThisWrapper(t);
            return wrapper.Children ??= new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], wrapper.Node, childrenOnly: true,
                static _ => true);
        });
        Accessor(prototype, "firstElementChild", t => Wrap(NodeOperations.ElementSibling(This<Node>(t).FirstChild, forward: true)));
        Accessor(prototype, "lastElementChild", t => Wrap(NodeOperations.ElementSibling(This<Node>(t).LastChild, forward: false)));
        Accessor(prototype, "childElementCount", t =>
        {
            var count = 0;
            for (var child = This<Node>(t).FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element)
                {
                    count++;
                }
            }

            return count;
        });
        Method(prototype, "append", 0, (t, args) =>
        {
            var parent = This<Node>(t);
            parent.AppendChild(NodeOperations.ConvertNodesIntoNode(parent.NodeDocument, NodesOrStrings(args)));
            return JsValue.Undefined;
        });
        Method(prototype, "prepend", 0, (t, args) =>
        {
            var parent = This<Node>(t);
            parent.InsertBefore(NodeOperations.ConvertNodesIntoNode(parent.NodeDocument, NodesOrStrings(args)), parent.FirstChild);
            return JsValue.Undefined;
        });
        Method(prototype, "querySelector", 1, (t, args) =>
            Wrap(Host.QuerySelector(This<Node>(t), Text(args, 0, "querySelector"))));
        Method(prototype, "querySelectorAll", 1, (t, args) =>
            new NodeListWrapper(this, _prototypes["NodeList"], Host.QuerySelectorAll(This<Node>(t), Text(args, 0, "querySelectorAll"))));
    }

    /// <summary>ChildNode (Element, CharacterData, DocumentType): before, after, replaceWith, remove.</summary>
    private void DefineChildNode(ObjectInstance prototype)
    {
        Method(prototype, "before", 0, (t, args) =>
        {
            NodeOperations.Before(This<Node>(t), NodesOrStrings(args));
            return JsValue.Undefined;
        });
        Method(prototype, "after", 0, (t, args) =>
        {
            NodeOperations.After(This<Node>(t), NodesOrStrings(args));
            return JsValue.Undefined;
        });
        Method(prototype, "replaceWith", 0, (t, args) =>
        {
            NodeOperations.ReplaceWith(This<Node>(t), NodesOrStrings(args));
            return JsValue.Undefined;
        });
        Method(prototype, "remove", 0, (t, _) =>
        {
            This<Node>(t).Remove();
            return JsValue.Undefined;
        });
    }

    /// <summary>NonDocumentTypeChildNode (Element, CharacterData): the element siblings.</summary>
    private void DefineNonDocumentTypeChildNode(ObjectInstance prototype)
    {
        Accessor(prototype, "previousElementSibling", t => Wrap(NodeOperations.ElementSibling(This<Node>(t).PreviousSibling, forward: false)));
        Accessor(prototype, "nextElementSibling", t => Wrap(NodeOperations.ElementSibling(This<Node>(t).NextSibling, forward: true)));
    }

    /// <summary>A (Node or DOMString) argument list for the shared steps: nodes of this realm as they are, everything else as its string.</summary>
    private List<object> NodesOrStrings(JsValue[] args)
    {
        var items = new List<object>(args.Length);
        foreach (var arg in args)
        {
            items.Add(arg is NodeWrapper wrapper && wrapper.Bindings == this ? wrapper.Node : TypeConverter.ToString(arg));
        }

        return items;
    }
}
