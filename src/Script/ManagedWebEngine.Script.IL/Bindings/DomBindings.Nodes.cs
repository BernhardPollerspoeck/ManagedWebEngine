using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Node, Document, DocumentFragment, DocumentType, Element, CharacterData, Text and Comment (DOM 4.4 to 4.14) with the
/// ParentNode, ChildNode and NonDocumentTypeChildNode mixins: rows over the DOM's own tree operations and the shared
/// steps of Script.Bindings (#1474).
/// </summary>
internal sealed partial class DomBindings
{
    // The live lists of a node, so node.childNodes === node.childNodes (and the same for children, classList, attributes).
    private readonly ConditionalWeakTable<Node, NodeListData> _childNodes = new();
    private readonly ConditionalWeakTable<Node, HtmlCollectionData> _children = new();
    private readonly ConditionalWeakTable<Element, TokenListData> _classLists = new();
    private readonly ConditionalWeakTable<Element, NamedNodeMapData> _attributeMaps = new();
    private readonly ConditionalWeakTable<Element, Dictionary<(string?, string), AttrData>> _attrs = new();

    /// <summary>The realm's document.</summary>
    public Dom.Document RealmDocument => Realm.Document!;

    private InterfaceDefinition NodeInterface() => new("Node", "EventTarget", 0, null,
    [
        .. new (string Name, int Value)[]
        {
            ("ELEMENT_NODE", 1), ("ATTRIBUTE_NODE", 2), ("TEXT_NODE", 3), ("CDATA_SECTION_NODE", 4), ("ENTITY_REFERENCE_NODE", 5),
            ("ENTITY_NODE", 6), ("PROCESSING_INSTRUCTION_NODE", 7), ("COMMENT_NODE", 8), ("DOCUMENT_NODE", 9), ("DOCUMENT_TYPE_NODE", 10),
            ("DOCUMENT_FRAGMENT_NODE", 11), ("NOTATION_NODE", 12), ("DOCUMENT_POSITION_DISCONNECTED", 1),
            ("DOCUMENT_POSITION_PRECEDING", 2), ("DOCUMENT_POSITION_FOLLOWING", 4), ("DOCUMENT_POSITION_CONTAINS", 8),
            ("DOCUMENT_POSITION_CONTAINED_BY", 16), ("DOCUMENT_POSITION_IMPLEMENTATION_SPECIFIC", 32),
        }.Select(c => new ConstantMember(c.Name, c.Value)),
        new AttributeMember("nodeType", self => (double)(int)This<Node>(self).NodeType),
        new AttributeMember("nodeName", self => This<Node>(self).NodeName),
        new AttributeMember("ownerDocument", self => Wrap(This<Node>(self).OwnerDocument)),
        new AttributeMember("isConnected", self => This<Node>(self).IsConnected),
        new AttributeMember("baseURI", self => NodeOperations.DocumentBaseUrl(This<Node>(self).NodeDocument)),
        new AttributeMember("parentNode", self => Wrap(This<Node>(self).ParentNode)),
        new AttributeMember("parentElement", self => Wrap(This<Node>(self).ParentElement)),
        new AttributeMember("firstChild", self => Wrap(This<Node>(self).FirstChild)),
        new AttributeMember("lastChild", self => Wrap(This<Node>(self).LastChild)),
        new AttributeMember("previousSibling", self => Wrap(This<Node>(self).PreviousSibling)),
        new AttributeMember("nextSibling", self => Wrap(This<Node>(self).NextSibling)),
        new AttributeMember("childNodes", self =>
        {
            var node = This<Node>(self);
            return Wrap(_childNodes.GetValue(node, key => new NodeListData(() => [.. key.ChildNodes])));
        }),
        new AttributeMember("nodeValue", self => (object?)This<Node>(self).NodeValue ?? null!,
            (self, value) => This<Node>(self).NodeValue = NullToEmpty(value)),
        new AttributeMember("textContent",
            self => This<Node>(self) is Document or DocumentType ? null! : (object?)This<Node>(self).TextContent ?? null!,
            (self, value) =>
            {
                var target = This<Node>(self);
                if (target is not (Document or DocumentType))
                {
                    Guard(() => target.TextContent = NullToEmpty(value));
                }
            }),
        new OperationMember("hasChildNodes", 0, (self, _) => This<Node>(self).HasChildNodes),
        new OperationMember("getRootNode", 0, (self, args) => Wrap(This<Node>(self).GetRootNode(
            WebIdl.Dictionary(WebIdl.Arg(args, 0), "Node", "getRootNode", "GetRootNodeOptions") is { } options
            && WebIdl.Boolean(WebIdl.Member(options, "composed"))))),
        new OperationMember("appendChild", 1, (self, args) => Guard(() =>
            Wrap(This<Node>(self).AppendChild(NodeArg(args, 0, "Node", "appendChild"))))),
        new OperationMember("insertBefore", 2, (self, args) => Guard(() =>
        {
            var parent = This<Node>(self);
            WebIdl.Require(args, 2, "Node", "insertBefore");
            return Wrap(parent.InsertBefore(NodeArg(args, 0, "Node", "insertBefore"), NullableNodeArg(args, 1, "Node", "insertBefore")));
        })),
        new OperationMember("removeChild", 1, (self, args) => Guard(() =>
            Wrap(This<Node>(self).RemoveChild(NodeArg(args, 0, "Node", "removeChild"))))),
        new OperationMember("replaceChild", 2, (self, args) => Guard(() =>
        {
            var parent = This<Node>(self);
            WebIdl.Require(args, 2, "Node", "replaceChild");
            return Wrap(parent.ReplaceChild(NodeArg(args, 0, "Node", "replaceChild"), NodeArg(args, 1, "Node", "replaceChild")));
        })),
        new OperationMember("cloneNode", 0, (self, args) => Guard(() =>
            Wrap(This<Node>(self).CloneNode(WebIdl.Boolean(WebIdl.Arg(args, 0)))))),
        new OperationMember("normalize", 0, (self, _) =>
        {
            This<Node>(self).Normalize();
            return Undefined.Value;
        }),
        new OperationMember("contains", 1, (self, args) =>
        {
            var node = This<Node>(self);
            WebIdl.Require(args, 1, "Node", "contains");
            return node.Contains(NullableNodeArg(args, 0, "Node", "contains"));
        }),
        new OperationMember("compareDocumentPosition", 1, (self, args) =>
        {
            var node = This<Node>(self);
            return (double)NodeOperations.CompareDocumentPosition(node, NodeArg(args, 0, "Node", "compareDocumentPosition"));
        }),
        new OperationMember("isSameNode", 1, (self, args) =>
        {
            var node = This<Node>(self);
            WebIdl.Require(args, 1, "Node", "isSameNode");
            return node == NullableNodeArg(args, 0, "Node", "isSameNode");
        }),
    ]);

    private InterfaceDefinition DocumentInterface() => new("Document", "Node", 0, null,
    [
        new AttributeMember("documentElement", self => Wrap(This<Document>(self).DocumentElement)),
        new AttributeMember("head", self => Wrap(This<Document>(self).Head)),
        new AttributeMember("body", self => Wrap(This<Document>(self).Body)),
        new AttributeMember("doctype", self => Wrap(This<Document>(self).Doctype)),
        new AttributeMember("title", self => This<Document>(self).Title, (self, value) => This<Document>(self).Title = WebIdl.DomString(value)),
        new AttributeMember("URL", self => This<Document>(self).Url.Href),
        new AttributeMember("documentURI", self => This<Document>(self).Url.Href),
        new AttributeMember("contentType", self => This<Document>(self).ContentType),
        new AttributeMember("characterSet", self => This<Document>(self).CharacterSet),
        new AttributeMember("charset", self => This<Document>(self).CharacterSet),
        new AttributeMember("inputEncoding", self => This<Document>(self).CharacterSet),
        new AttributeMember("compatMode", self => This<Document>(self).Mode == DocumentMode.Quirks ? "BackCompat" : "CSS1Compat"),
        new AttributeMember("readyState", self => This<Document>(self).ReadyState.ToString().ToLowerInvariant()),
        new OperationMember("createElement", 1, (self, args) => Guard(() =>
        {
            var document = This<Document>(self);
            WebIdl.Require(args, 1, "Document", "createElement");
            return Wrap(document.CreateElement(WebIdl.DomString(args[0])));
        })),
        new OperationMember("createElementNS", 2, (self, args) => Guard(() =>
        {
            var document = This<Document>(self);
            WebIdl.Require(args, 2, "Document", "createElementNS");
            return Wrap(document.CreateElementNS(NullableString(args[0]), WebIdl.DomString(args[1])));
        })),
        new OperationMember("createTextNode", 1, (self, args) =>
        {
            var document = This<Document>(self);
            WebIdl.Require(args, 1, "Document", "createTextNode");
            return Wrap(document.CreateTextNode(WebIdl.DomString(args[0])));
        }),
        new OperationMember("createComment", 1, (self, args) =>
        {
            var document = This<Document>(self);
            WebIdl.Require(args, 1, "Document", "createComment");
            return Wrap(document.CreateComment(WebIdl.DomString(args[0])));
        }),
        new OperationMember("createDocumentFragment", 0, (self, _) => Wrap(This<Document>(self).CreateDocumentFragment())),
        new OperationMember("getElementById", 1, (self, args) =>
        {
            var document = This<Document>(self);
            WebIdl.Require(args, 1, "Document", "getElementById");
            return Wrap(document.GetElementById(WebIdl.DomString(args[0])));
        }),
        new OperationMember("getElementsByTagName", 1, (self, args) => ByTagName(This<Document>(self), args)),
        new OperationMember("getElementsByClassName", 1, (self, args) => ByClassName(This<Document>(self), args)),
        .. ParentNodeMembers("Document"),
    ]);

    private InterfaceDefinition DocumentFragmentInterface() => new("DocumentFragment", "Node", 0, _ => RealmDocument.CreateDocumentFragment(),
    [
        new OperationMember("getElementById", 1, (self, args) =>
        {
            var fragment = This<DocumentFragment>(self);
            WebIdl.Require(args, 1, "DocumentFragment", "getElementById");
            var id = WebIdl.DomString(args[0]);
            return Wrap(Descendants(fragment).FirstOrDefault(e => id.Length > 0 && e.GetAttribute("id") == id));
        }),
        .. ParentNodeMembers("DocumentFragment"),
    ]);

    private InterfaceDefinition DocumentTypeInterface() => new("DocumentType", "Node", 0, null,
    [
        new AttributeMember("name", self => This<DocumentType>(self).Name),
        new AttributeMember("publicId", self => This<DocumentType>(self).PublicId),
        new AttributeMember("systemId", self => This<DocumentType>(self).SystemId),
        .. ChildNodeMembers(),
    ]);

    private InterfaceDefinition CharacterDataInterface() => new("CharacterData", "Node", 0, null,
    [
        new AttributeMember("data", self => This<CharacterData>(self).Data, (self, value) => This<CharacterData>(self).Data = NullToEmpty(value)),
        new AttributeMember("length", self => (double)This<CharacterData>(self).Length),
        new OperationMember("appendData", 1, (self, args) =>
        {
            var data = This<CharacterData>(self);
            WebIdl.Require(args, 1, "CharacterData", "appendData");
            data.AppendData(WebIdl.DomString(args[0]));
            return Undefined.Value;
        }),
        new OperationMember("substringData", 2, (self, args) => Guard(() =>
        {
            var data = This<CharacterData>(self);
            WebIdl.Require(args, 2, "CharacterData", "substringData");
            var (offset, count) = (UnsignedLong(args[0]), UnsignedLong(args[1]));
            if (offset > data.Length)
            {
                throw new DomException("IndexSizeError", "The offset is greater than the length.");
            }

            return data.Data.Substring((int)offset, (int)Math.Min(count, data.Length - offset));
        })),
        new OperationMember("insertData", 2, (self, args) => Guard(() =>
        {
            var data = This<CharacterData>(self);
            WebIdl.Require(args, 2, "CharacterData", "insertData");
            data.ReplaceData(ClampOffset(args[0]), 0, WebIdl.DomString(args[1]));
            return Undefined.Value;
        })),
        new OperationMember("deleteData", 2, (self, args) => Guard(() =>
        {
            var data = This<CharacterData>(self);
            WebIdl.Require(args, 2, "CharacterData", "deleteData");
            data.ReplaceData(ClampOffset(args[0]), ClampOffset(args[1]), string.Empty);
            return Undefined.Value;
        })),
        new OperationMember("replaceData", 3, (self, args) => Guard(() =>
        {
            var data = This<CharacterData>(self);
            WebIdl.Require(args, 3, "CharacterData", "replaceData");
            data.ReplaceData(ClampOffset(args[0]), ClampOffset(args[1]), WebIdl.DomString(args[2]));
            return Undefined.Value;
        })),
        .. ChildNodeMembers(),
        .. NonDocumentTypeChildNodeMembers(),
    ]);

    private InterfaceDefinition TextInterface() => new("Text", "CharacterData", 0,
        args => RealmDocument.CreateTextNode(WebIdl.Arg(args, 0) is Undefined ? string.Empty : WebIdl.DomString(args[0])),
    [
        new OperationMember("splitText", 1, (self, args) => Guard(() =>
        {
            var text = This<Dom.Text>(self);
            WebIdl.Require(args, 1, "Text", "splitText");
            return Wrap(text.SplitText(ClampOffset(args[0])));
        })),
        new AttributeMember("wholeText", self =>
        {
            Node text = This<Dom.Text>(self);
            while (text.PreviousSibling is Dom.Text previous)
            {
                text = previous;
            }

            var whole = new System.Text.StringBuilder();
            for (Node? node = text; node is Dom.Text t; node = node.NextSibling)
            {
                whole.Append(t.Data);
            }

            return whole.ToString();
        }),
    ]);

    private InterfaceDefinition CommentInterface() => new("Comment", "CharacterData", 0,
        args => RealmDocument.CreateComment(WebIdl.Arg(args, 0) is Undefined ? string.Empty : WebIdl.DomString(args[0])), []);

    private InterfaceDefinition ElementInterface() => new("Element", "Node", 0, null,
    [
        new AttributeMember("tagName", self => This<Element>(self).TagName),
        new AttributeMember("localName", self => This<Element>(self).LocalName),
        new AttributeMember("namespaceURI", self => (object?)This<Element>(self).NamespaceUri ?? null!),
        new AttributeMember("prefix", self => (object?)This<Element>(self).Prefix ?? null!),
        new AttributeMember("id", self => This<Element>(self).GetAttribute("id") ?? string.Empty,
            (self, value) => This<Element>(self).SetAttribute("id", WebIdl.DomString(value))),
        new AttributeMember("className", self => This<Element>(self).GetAttribute("class") ?? string.Empty,
            (self, value) => This<Element>(self).SetAttribute("class", WebIdl.DomString(value))),
        new AttributeMember("classList", self => Wrap(_classLists.GetValue(This<Element>(self), key => new TokenListData(key, "class"))),
            (self, value) => This<Element>(self).SetAttribute("class", WebIdl.DomString(value))),
        new AttributeMember("attributes", self => Wrap(_attributeMaps.GetValue(This<Element>(self), key => new NamedNodeMapData(key)))),
        new OperationMember("getAttribute", 1, (self, args) =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "getAttribute");
            return (object?)element.GetAttribute(WebIdl.DomString(args[0])) ?? null!;
        }),
        new OperationMember("getAttributeNS", 2, (self, args) =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "getAttributeNS");
            return (object?)element.GetAttributeNS(NullableString(args[0]), WebIdl.DomString(args[1])) ?? null!;
        }),
        new OperationMember("setAttribute", 2, (self, args) => Guard(() =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 2, "Element", "setAttribute");
            element.SetAttribute(WebIdl.DomString(args[0]), WebIdl.DomString(args[1]));
            return Undefined.Value;
        })),
        new OperationMember("setAttributeNS", 3, (self, args) => Guard(() =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 3, "Element", "setAttributeNS");
            element.SetAttributeNS(NullableString(args[0]), WebIdl.DomString(args[1]), WebIdl.DomString(args[2]));
            return Undefined.Value;
        })),
        new OperationMember("removeAttribute", 1, (self, args) =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "removeAttribute");
            element.RemoveAttribute(WebIdl.DomString(args[0]));
            return Undefined.Value;
        }),
        new OperationMember("hasAttribute", 1, (self, args) =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "hasAttribute");
            return element.HasAttribute(WebIdl.DomString(args[0]));
        }),
        new OperationMember("hasAttributes", 0, (self, _) => This<Element>(self).Attributes.Count > 0),
        new OperationMember("getAttributeNames", 0, (self, _) =>
        {
            var array = new JsArray(Realm.ArrayPrototype);
            foreach (var attribute in This<Element>(self).Attributes)
            {
                array.Items.Add(attribute.QualifiedName);
            }

            return array;
        }),
        new OperationMember("toggleAttribute", 1, (self, args) => Guard(() =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "toggleAttribute");
            var name = WebIdl.DomString(args[0]);
            var force = WebIdl.Arg(args, 1) is Undefined ? (bool?)null : WebIdl.Boolean(args[1]);
            if (element.HasAttribute(name))
            {
                if (force == true)
                {
                    return true;
                }

                element.RemoveAttribute(name);
                return false;
            }

            if (force == false)
            {
                return false;
            }

            element.SetAttribute(name, string.Empty);
            return true;
        })),
        new OperationMember("getAttributeNode", 1, (self, args) =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "getAttributeNode");
            var name = WebIdl.DomString(args[0]);
            foreach (var attribute in element.Attributes)
            {
                if (attribute.QualifiedName == (element.IsHtml ? name.ToLowerInvariant() : name))
                {
                    return Wrap(AttrOf(element, attribute));
                }
            }

            return null!;
        }),
        new OperationMember("matches", 1, (self, args) => Guard(() =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "matches");
            return Realm.Host.MatchesSelector(element, WebIdl.DomString(args[0]));
        })),
        new OperationMember("closest", 1, (self, args) => Guard(() =>
        {
            var element = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "closest");
            var selectors = WebIdl.DomString(args[0]);
            for (Element? e = element; e is not null; e = e.ParentElement)
            {
                if (Realm.Host.MatchesSelector(e, selectors))
                {
                    return Wrap(e);
                }
            }

            return null!;
        })),
        new OperationMember("getElementsByTagName", 1, (self, args) => ByTagName(This<Element>(self), args)),
        new OperationMember("getElementsByClassName", 1, (self, args) => ByClassName(This<Element>(self), args)),
        .. MarkupMembers(),
        .. ParentNodeMembers("Element"),
        .. ChildNodeMembers(),
        .. NonDocumentTypeChildNodeMembers(),
    ]);

    /// <summary>ParentNode (Document, DocumentFragment, Element): element children, append/prepend and the selector queries.</summary>
    private IEnumerable<InterfaceMember> ParentNodeMembers(string interfaceName) =>
    [
        new AttributeMember("children", self =>
            Wrap(_children.GetValue(This<Node>(self), key => new HtmlCollectionData(key, childrenOnly: true, static _ => true)))),
        new AttributeMember("firstElementChild", self => Wrap(NodeOperations.ElementSibling(This<Node>(self).FirstChild, forward: true))),
        new AttributeMember("lastElementChild", self => Wrap(NodeOperations.ElementSibling(This<Node>(self).LastChild, forward: false))),
        new AttributeMember("childElementCount", self => (double)NodeOperations.ChildElementCount(This<Node>(self))),
        new OperationMember("append", 0, (self, args) => Guard(() =>
        {
            var parent = This<Node>(self);
            parent.AppendChild(NodeOperations.ConvertNodesIntoNode(parent.NodeDocument, NodesOrStrings(args)));
            return Undefined.Value;
        })),
        new OperationMember("prepend", 0, (self, args) => Guard(() =>
        {
            var parent = This<Node>(self);
            parent.InsertBefore(NodeOperations.ConvertNodesIntoNode(parent.NodeDocument, NodesOrStrings(args)), parent.FirstChild);
            return Undefined.Value;
        })),
        new OperationMember("querySelector", 1, (self, args) => Guard(() =>
        {
            var root = This<Node>(self);
            WebIdl.Require(args, 1, interfaceName, "querySelector");
            return Wrap(Realm.Host.QuerySelector(root, WebIdl.DomString(args[0])));
        })),
        new OperationMember("querySelectorAll", 1, (self, args) => Guard(() =>
        {
            var root = This<Node>(self);
            WebIdl.Require(args, 1, interfaceName, "querySelectorAll");
            IReadOnlyList<Node> found = [.. Realm.Host.QuerySelectorAll(root, WebIdl.DomString(args[0]))];
            return Wrap(new NodeListData(() => found));
        })),
    ];

    /// <summary>ChildNode (Element, CharacterData, DocumentType): before, after, replaceWith, remove.</summary>
    private IEnumerable<InterfaceMember> ChildNodeMembers() =>
    [
        new OperationMember("before", 0, (self, args) => Guard(() =>
        {
            NodeOperations.Before(This<Node>(self), NodesOrStrings(args));
            return Undefined.Value;
        })),
        new OperationMember("after", 0, (self, args) => Guard(() =>
        {
            NodeOperations.After(This<Node>(self), NodesOrStrings(args));
            return Undefined.Value;
        })),
        new OperationMember("replaceWith", 0, (self, args) => Guard(() =>
        {
            NodeOperations.ReplaceWith(This<Node>(self), NodesOrStrings(args));
            return Undefined.Value;
        })),
        new OperationMember("remove", 0, (self, _) =>
        {
            This<Node>(self).Remove();
            return Undefined.Value;
        }),
    ];

    /// <summary>NonDocumentTypeChildNode (Element, CharacterData): the element siblings.</summary>
    private IEnumerable<InterfaceMember> NonDocumentTypeChildNodeMembers() =>
    [
        new AttributeMember("previousElementSibling", self => Wrap(NodeOperations.ElementSibling(This<Node>(self).PreviousSibling, forward: false))),
        new AttributeMember("nextElementSibling", self => Wrap(NodeOperations.ElementSibling(This<Node>(self).NextSibling, forward: true))),
    ];

    private object ByTagName(Node root, object[] args)
    {
        WebIdl.Require(args, 1, root is Document ? "Document" : "Element", "getElementsByTagName");
        var name = WebIdl.DomString(args[0]);
        var lower = name.ToLowerInvariant();
        var html = root.NodeDocument.ContentType == "text/html";
        return Wrap(new HtmlCollectionData(root, childrenOnly: false, element =>
        {
            if (name == "*")
            {
                return true;
            }

            var qualified = element.Prefix is null ? element.LocalName : element.Prefix + ":" + element.LocalName;
            return element.IsHtml && html ? qualified == lower : qualified == name;
        }));
    }

    private object ByClassName(Node root, object[] args)
    {
        WebIdl.Require(args, 1, root is Document ? "Document" : "Element", "getElementsByClassName");
        var classes = WebIdl.DomString(args[0]).Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
        return Wrap(new HtmlCollectionData(root, childrenOnly: false,
            element => classes.Length > 0 && classes.All(c => element.ClassList.Contains(c))));
    }

    /// <summary>The descendant elements of a root in tree order.</summary>
    internal static IEnumerable<Element> Descendants(Node root)
    {
        var node = root.FirstChild;
        while (node is not null)
        {
            if (node is Element element)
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

    /// <summary>The Attr of one attribute of an element: the same object while the attribute keeps its names.</summary>
    private AttrData AttrOf(Element element, Dom.Attribute attribute)
    {
        var attrs = _attrs.GetValue(element, _ => []);
        var key = (attribute.NamespaceUri, attribute.LocalName);
        if (!attrs.TryGetValue(key, out var attr))
        {
            attr = new AttrData(element, attribute);
            attrs[key] = attr;
        }

        attr.Attribute = attribute;
        return attr;
    }

    /// <summary>A (Node or DOMString) argument list: nodes of this realm as they are, everything else as its string.</summary>
    private List<object> NodesOrStrings(object[] args)
    {
        var items = new List<object>(args.Length);
        foreach (var arg in args)
        {
            items.Add(arg is HostObject { Target: Node node } wrapper && wrapper.Bindings == this ? node : WebIdl.DomString(arg));
        }

        return items;
    }

    private Node NodeArg(object[] args, int index, string interfaceName, string operation)
    {
        WebIdl.Require(args, index + 1, interfaceName, operation);
        return args[index] is HostObject { Target: Node node } wrapper && wrapper.Bindings == this
            ? node
            : throw Operations.TypeError($"Failed to execute '{operation}' on '{interfaceName}': parameter {index + 1} is not of type 'Node'.");
    }

    private Node? NullableNodeArg(object[] args, int index, string interfaceName, string operation) =>
        WebIdl.Arg(args, index) is null ? null : NodeArg(args, index, interfaceName, operation);

    /// <summary>[LegacyNullToEmptyString] DOMString: null is the empty string.</summary>
    private static string NullToEmpty(object value) => value is null ? string.Empty : WebIdl.DomString(value);

    /// <summary>DOMString?: null and undefined are null.</summary>
    private static string? NullableString(object value) => value is null or Undefined ? null : WebIdl.DomString(value);

    private static uint UnsignedLong(object value) => Operations.ToUint32(Operations.ToNumber(value));

    private static int ClampOffset(object value) => (int)Math.Min(UnsignedLong(value), int.MaxValue);
}
