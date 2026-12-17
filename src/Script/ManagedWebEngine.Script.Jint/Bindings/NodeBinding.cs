using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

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
        Accessor(node, "baseURI", t => DocumentBaseUrl(This<Node>(t).NodeDocument));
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
        {
            var self = This<Node>(t);
            var other = ToNode(args, 0, "compareDocumentPosition");
            if (self == other)
            {
                return 0;
            }

            if (self.GetRootNode() != other.GetRootNode())
            {
                // Disconnected: preceding or following, consistently for the pair.
                return 1 | 32 | (RuntimeHelpers.GetHashCode(other) < RuntimeHelpers.GetHashCode(self) ? 2 : 4);
            }

            if (other.Contains(self))
            {
                return 8 | 2;
            }

            if (self.Contains(other))
            {
                return 16 | 4;
            }

            return Dom.Range.CompareTreeOrder(other, self) < 0 ? 2 : 4;
        });
        Method(node, "isSameNode", 1, (t, args) => This<Node>(t) == ToNullableNode(args, 0, "isSameNode"));
    }

    /// <summary>
    /// The document base URL (HTML): the href of the first base element with one, in tree order, parsed against the
    /// document's URL; otherwise the document's URL. Blazor reads it as document.baseURI for its navigation manager.
    /// </summary>
    private static string DocumentBaseUrl(Document document)
    {
        static Element? FirstBaseWithHref(Element element)
        {
            if (element.LocalName == HtmlNames.Base && element.IsHtml && element.HasAttribute("href"))
            {
                return element;
            }

            for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
            {
                if (FirstBaseWithHref(child) is { } found)
                {
                    return found;
                }
            }

            return null;
        }

        return document.DocumentElement is { } root && FirstBaseWithHref(root) is { } baseElement
            && Url.TryParse(baseElement.GetAttribute("href")!, document.Url, out var url) && url is not null
            ? url.Href
            : document.Url.Href;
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
        Accessor(prototype, "firstElementChild", t => Wrap(ElementSiblings(This<Node>(t).FirstChild, forward: true)));
        Accessor(prototype, "lastElementChild", t => Wrap(ElementSiblings(This<Node>(t).LastChild, forward: false)));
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
            parent.AppendChild(ConvertNodesIntoNode(parent.NodeDocument, args));
            return JsValue.Undefined;
        });
        Method(prototype, "prepend", 0, (t, args) =>
        {
            var parent = This<Node>(t);
            parent.InsertBefore(ConvertNodesIntoNode(parent.NodeDocument, args), parent.FirstChild);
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
            var self = This<Node>(t);
            if (self.ParentNode is not { } parent)
            {
                return JsValue.Undefined;
            }

            var nodes = NodesOf(args);
            var viablePrevious = self.PreviousSibling;
            while (viablePrevious is not null && nodes.Contains(viablePrevious))
            {
                viablePrevious = viablePrevious.PreviousSibling;
            }

            var node = ConvertNodesIntoNode(self.NodeDocument, args);
            parent.InsertBefore(node, viablePrevious is null ? parent.FirstChild : viablePrevious.NextSibling);
            return JsValue.Undefined;
        });
        Method(prototype, "after", 0, (t, args) =>
        {
            var self = This<Node>(t);
            if (self.ParentNode is not { } parent)
            {
                return JsValue.Undefined;
            }

            var viableNext = ViableNextSibling(self, NodesOf(args));
            parent.InsertBefore(ConvertNodesIntoNode(self.NodeDocument, args), viableNext);
            return JsValue.Undefined;
        });
        Method(prototype, "replaceWith", 0, (t, args) =>
        {
            var self = This<Node>(t);
            if (self.ParentNode is not { } parent)
            {
                return JsValue.Undefined;
            }

            var viableNext = ViableNextSibling(self, NodesOf(args));
            var node = ConvertNodesIntoNode(self.NodeDocument, args);
            if (self.ParentNode == parent)
            {
                parent.ReplaceChild(node, self);
            }
            else
            {
                parent.InsertBefore(node, viableNext);
            }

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
        Accessor(prototype, "previousElementSibling", t => Wrap(ElementSiblings(This<Node>(t).PreviousSibling, forward: false)));
        Accessor(prototype, "nextElementSibling", t => Wrap(ElementSiblings(This<Node>(t).NextSibling, forward: true)));
    }

    private static Element? ElementSiblings(Node? start, bool forward)
    {
        for (var node = start; node is not null; node = forward ? node.NextSibling : node.PreviousSibling)
        {
            if (node is Element element)
            {
                return element;
            }
        }

        return null;
    }

    private static Node? ViableNextSibling(Node self, HashSet<Node> nodes)
    {
        var next = self.NextSibling;
        while (next is not null && nodes.Contains(next))
        {
            next = next.NextSibling;
        }

        return next;
    }

    private HashSet<Node> NodesOf(JsValue[] args)
    {
        var nodes = new HashSet<Node>();
        foreach (var arg in args)
        {
            if (arg is NodeWrapper wrapper && wrapper.Bindings == this)
            {
                nodes.Add(wrapper.Node);
            }
        }

        return nodes;
    }

    /// <summary>
    /// The DOM standard's "convert nodes into a node": strings become Text nodes; one node is returned as it is, several
    /// are moved into a new DocumentFragment.
    /// </summary>
    private Node ConvertNodesIntoNode(Document document, JsValue[] args)
    {
        var nodes = new List<Node>(args.Length);
        foreach (var arg in args)
        {
            nodes.Add(arg is NodeWrapper wrapper && wrapper.Bindings == this
                ? wrapper.Node
                : document.CreateTextNode(TypeConverter.ToString(arg)));
        }

        if (nodes.Count == 1)
        {
            return nodes[0];
        }

        var fragment = document.CreateDocumentFragment();
        foreach (var node in nodes)
        {
            fragment.AppendChild(node);
        }

        return fragment;
    }
}
