using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The DOMImplementation of a realm's document (one per realm).</summary>
internal sealed class DomImplementationData;

/// <summary>A DOMParser: no state of its own.</summary>
internal sealed class DomParserData;

/// <summary>
/// Shadow DOM (#1496, as Jint's: DOM standard 4.8, HTML slot, CSSOM constructable sheets): attachShadow, shadowRoot,
/// ShadowRoot (mode, host, innerHTML, adoptedStyleSheets), HTMLSlotElement (assignedNodes, assignedElements, assign),
/// assignedSlot, slot, declarative shadow DOM (setHTMLUnsafe, getHTML, Document.parseHTMLUnsafe), document.implementation,
/// DOMParser; the constructable CSSStyleSheet the adopted sheets need is part of the CSSOM (DomBindings.Cssom.cs, #1576).
/// slotchange fires from a microtask, as mutation observers.
/// </summary>
internal sealed partial class DomBindings
{
    private readonly DomImplementationData _implementation = new();

    private IEnumerable<InterfaceDefinition> ShadowDomInterfaces()
    {
        yield return new InterfaceDefinition("ShadowRoot", "DocumentFragment", 0, null,
        [
            new AttributeMember("mode", self => This<ShadowRoot>(self).Mode == ShadowRootMode.Open ? "open" : "closed"),
            new AttributeMember("host", self => Wrap(This<ShadowRoot>(self).Host)),
            new AttributeMember("delegatesFocus", self => This<ShadowRoot>(self).DelegatesFocus),
            new AttributeMember("slotAssignment", self => This<ShadowRoot>(self).SlotAssignment == SlotAssignmentMode.Named ? "named" : "manual"),
            new AttributeMember("clonable", self => This<ShadowRoot>(self).Clonable),
            new AttributeMember("serializable", self => This<ShadowRoot>(self).Serializable),
            new OperationMember("setHTMLUnsafe", 1, (self, args) =>
            {
                var root = This<ShadowRoot>(self);
                WebIdl.Require(args, 1, "ShadowRoot", "setHTMLUnsafe");
                ReplaceAll(root, Host.ParseFragment(WebIdl.DomString(args[0]), root.Host, allowDeclarativeShadowRoots: true));
                return Undefined.Value;
            }),
            new OperationMember("getHTML", 0, (self, args) => GetHtml(This<ShadowRoot>(self), args, "ShadowRoot")),
            new AttributeMember("innerHTML", self => Host.SerializeNode(This<ShadowRoot>(self), includeNode: false), (self, value) =>
            {
                var root = This<ShadowRoot>(self);
                ReplaceAll(root, Host.ParseFragment(NullToEmpty(value), root.Host));
            }),
            new AttributeMember("adoptedStyleSheets", self =>
            {
                var array = new JsArray(Realm.ArrayPrototype);
                array.Items.AddRange(This<ShadowRoot>(self).AdoptedStyleSheets.Select(Wrap));
                return array;
            }, (self, value) =>
            {
                var root = This<ShadowRoot>(self);
                root.AdoptedStyleSheets = WebIdl.Sequence(value, item => item is HostObject { Target: CssStyleSheet sheet } wrapper && wrapper.Bindings == this
                    ? sheet.IsConstructed
                        ? sheet
                        : throw DomError("NotAllowedError", "Failed to set the 'adoptedStyleSheets' property on 'ShadowRoot': Can't adopt non-constructed stylesheets.")
                    : throw Operations.TypeError("Failed to set the 'adoptedStyleSheets' property on 'ShadowRoot': Failed to convert value to 'CSSStyleSheet'."),
                    "Failed to set the 'adoptedStyleSheets' property on 'ShadowRoot'");
            }),
        ]);

        _htmlInterfaceByLocalName[HtmlNames.Slot] = "HTMLSlotElement";
        yield return new InterfaceDefinition("HTMLSlotElement", "HTMLElement", 0, null,
        [
            new AttributeMember("name", self => This<SlotElement>(self).SlotName,
                (self, value) => This<SlotElement>(self).SetAttribute("name", WebIdl.DomString(value))),
            new OperationMember("assignedNodes", 0, (self, args) => NodeArray(AssignedNodes(This<SlotElement>(self), args, "assignedNodes"))),
            new OperationMember("assignedElements", 0, (self, args) =>
                NodeArray(AssignedNodes(This<SlotElement>(self), args, "assignedElements").OfType<Element>())),
            new OperationMember("assign", 0, (self, args) =>
            {
                var slot = This<SlotElement>(self);
                var nodes = new List<Node>(args.Length);
                for (var i = 0; i < args.Length; i++)
                {
                    nodes.Add(NodeArg(args, i, "HTMLSlotElement", "assign"));
                }

                slot.Assign(nodes);
                return Undefined.Value;
            }),
        ], HtmlConstructor: true);

        yield return new InterfaceDefinition("DOMImplementation", null, 0, null,
        [
            new OperationMember("createHTMLDocument", 0, (self, args) =>
            {
                This<DomImplementationData>(self);
                var title = WebIdl.Arg(args, 0);
                return Wrap(Host.ParseHtmlUnsafe(title is Undefined
                    ? "<!DOCTYPE html>"
                    : "<!DOCTYPE html><title>" + System.Net.WebUtility.HtmlEncode(WebIdl.DomString(title)) + "</title>"));
            }),
            new OperationMember("hasFeature", 0, (self, _) => Branded<DomImplementationData>(self, true)),
        ]);

        // text/html through the same parse as parseHTMLUnsafe; the engine has no XML parser.
        yield return new InterfaceDefinition("DOMParser", null, 0, _ => new DomParserData(),
        [
            new OperationMember("parseFromString", 2, (self, args) =>
            {
                This<DomParserData>(self);
                WebIdl.Require(args, 2, "DOMParser", "parseFromString");
                var markup = WebIdl.DomString(args[0]);
                var type = WebIdl.DomString(args[1]);
                return type switch
                {
                    "text/html" => Wrap(Host.ParseHtmlUnsafe(markup)),
                    "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml" =>
                        throw Operations.TypeError($"Failed to execute 'parseFromString' on 'DOMParser': XML documents ('{type}') are not supported."),
                    _ => throw Operations.TypeError($"Failed to execute 'parseFromString' on 'DOMParser': The provided value '{type}' is not a valid enum value of type DOMParserSupportedType."),
                };
            }),
        ]);
    }

    private IEnumerable<InterfaceMember> ElementShadowMembers() =>
    [
        new OperationMember("attachShadow", 1, (self, args) =>
        {
            var host = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "attachShadow");
            var init = WebIdl.Dictionary(args[0], "Element", "attachShadow", "ShadowRootInit")
                ?? throw Operations.TypeError("Failed to execute 'attachShadow' on 'Element': parameter 1 is not of type 'ShadowRootInit'.");
            var mode = WebIdl.DomString(WebIdl.Member(init, "mode")) switch
            {
                "open" => ShadowRootMode.Open,
                "closed" => ShadowRootMode.Closed,
                _ => throw Operations.TypeError("Failed to execute 'attachShadow' on 'Element': the mode must be 'open' or 'closed'."),
            };
            var assignment = WebIdl.Member(init, "slotAssignment");
            var slotAssignment = assignment is Undefined
                ? SlotAssignmentMode.Named
                : WebIdl.DomString(assignment) switch
                {
                    "named" => SlotAssignmentMode.Named,
                    "manual" => SlotAssignmentMode.Manual,
                    _ => throw Operations.TypeError("Failed to execute 'attachShadow' on 'Element': the slotAssignment must be 'named' or 'manual'."),
                };
            // A custom element whose class lists "shadow" in disabledFeatures has no shadow root (HTML 4.13.4, #1572).
            if (host.CustomElementDefinition is CustomElementDefinition { DisableShadow: true })
            {
                throw DomError("NotSupportedError", "Failed to execute 'attachShadow' on 'Element': the custom element disabled its shadow root");
            }

            // A declarative root that attachShadow hands back keeps the flag the parser gave it (DOM "attach a shadow root").
            var declarative = host.ShadowRoot is not null;
            var attached = host.AttachShadow(mode, WebIdl.Boolean(WebIdl.Member(init, "delegatesFocus")), slotAssignment,
                WebIdl.Boolean(WebIdl.Member(init, "clonable")), WebIdl.Boolean(WebIdl.Member(init, "serializable")));
            if (!declarative)
            {
                attached.AvailableToElementInternals = host.CustomElementState is CustomElementState.Precustomized or CustomElementState.Custom;
            }

            return Wrap(attached);
        }),
        // Declarative shadow DOM: setHTMLUnsafe parses with declarative shadow roots, getHTML serializes the serializable ones
        // and those named in shadowRoots; innerHTML does neither.
        new OperationMember("setHTMLUnsafe", 1, (self, args) =>
        {
            var target = This<Element>(self);
            WebIdl.Require(args, 1, "Element", "setHTMLUnsafe");
            var context = target is TemplateElement template ? (Node)template.Content : target;
            ReplaceAll(context, Host.ParseFragment(WebIdl.DomString(args[0]), target, allowDeclarativeShadowRoots: true));
            return Undefined.Value;
        }),
        new OperationMember("getHTML", 0, (self, args) => GetHtml(This<Element>(self), args, "Element")),
        new AttributeMember("shadowRoot", self => Wrap(This<Element>(self).ShadowRoot is { Mode: ShadowRootMode.Open } root ? root : null)),
        new AttributeMember("assignedSlot", self => Wrap(OpenSlot(This<Element>(self)))),
        new AttributeMember("slot", self => This<Element>(self).GetAttribute("slot") ?? string.Empty,
            (self, value) => This<Element>(self).SetAttribute("slot", WebIdl.DomString(value))),
    ];

    /// <summary>Puts the shadow DOM's rows on Element, Text and Document and hands slotchange to a microtask.</summary>
    private void SetUpShadowDom()
    {
        DefineMembers(_prototypes["Element"], ElementShadowMembers(), null);
        DefineMembers(_prototypes["Text"], [new AttributeMember("assignedSlot", self => Wrap(OpenSlot(This<Dom.Text>(self))))], null);
        DefineMembers(_prototypes["Document"],
            [new AttributeMember("implementation", self => Branded<Document>(self, () => Wrap(_implementation)))], null);
        DefineMembers(_interfaces["Document"],
        [
            new OperationMember("parseHTMLUnsafe", 1, (_, args) =>
            {
                WebIdl.Require(args, 1, "Document", "parseHTMLUnsafe");
                return Wrap(Host.ParseHtmlUnsafe(WebIdl.DomString(args[0])));
            }),
        ], null);
        Document.SlotChangeNeeded = () => Realm.QueueMicrotask(Realm.CallbackOf(_ =>
        {
            Document.FireSlotChanges();
            return Undefined.Value;
        }));
    }

    private static void ReplaceAll(Node parent, DocumentFragment fragment)
    {
        while (parent.FirstChild is { } child)
        {
            parent.RemoveChild(child);
        }

        parent.AppendChild(fragment);
    }

    /// <summary>GetHTMLOptions: serializableShadowRoots (boolean) and shadowRoots (a sequence of ShadowRoot).</summary>
    private string GetHtml(Node node, object[] args, string interfaceName)
    {
        var options = WebIdl.Dictionary(WebIdl.Arg(args, 0), interfaceName, "getHTML", "GetHTMLOptions");
        var serializable = WebIdl.Boolean(WebIdl.Member(options, "serializableShadowRoots"));
        var list = WebIdl.Member(options, "shadowRoots");
        var roots = list is Undefined
            ? []
            : WebIdl.Sequence(list, item => item is HostObject { Target: ShadowRoot root } wrapper && wrapper.Bindings == this
                ? root
                : throw Operations.TypeError($"Failed to execute 'getHTML' on '{interfaceName}': an item of shadowRoots is not a ShadowRoot."),
                $"Failed to execute 'getHTML' on '{interfaceName}'");
        return Host.GetHtml(node, serializable, roots);
    }

    /// <summary>"Find a slot" with the open flag: the assigned slot, if its shadow root is open.</summary>
    private static SlotElement? OpenSlot(Node node) =>
        node.AssignedSlot is { ContainingShadowRoot.Mode: ShadowRootMode.Open } slot ? slot : null;

    private static IReadOnlyList<Node> AssignedNodes(SlotElement slot, object[] args, string operation) =>
        WebIdl.Boolean(WebIdl.Member(WebIdl.Dictionary(WebIdl.Arg(args, 0), "HTMLSlotElement", operation, "AssignedNodesOptions"), "flatten"))
            ? slot.FlattenedAssignedNodes()
            : slot.AssignedNodes;

    private JsArray NodeArray(IEnumerable<Node> nodes)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.AddRange(nodes.Select(Wrap));
        return array;
    }
}
