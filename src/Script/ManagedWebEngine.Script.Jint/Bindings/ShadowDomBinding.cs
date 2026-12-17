using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime.Interop;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Shadow DOM (DOM standard 4.8, HTML slot, CSSOM constructable sheets): attachShadow, shadowRoot, ShadowRoot (mode, host,
/// innerHTML, adoptedStyleSheets), HTMLSlotElement (assignedNodes, assignedElements, assign), assignedSlot, getRootNode
/// and CSSStyleSheet with its constructor and replace/replaceSync. slotchange fires from a microtask, as mutation observers.
/// </summary>
internal sealed partial class DomBindings
{
    private void DefineShadowDom()
    {
        var element = _prototypes["Element"];
        Method(element, "attachShadow", 1, (t, args) =>
        {
            var host = This<Element>(t);
            if (args.Length == 0 || args[0] is not ObjectInstance init)
            {
                throw TypeError("Failed to execute 'attachShadow': parameter 1 is not of type 'ShadowRootInit'.");
            }

            var mode = TypeConverter.ToString(init.Get("mode")) switch
            {
                "open" => ShadowRootMode.Open,
                "closed" => ShadowRootMode.Closed,
                _ => throw TypeError("Failed to execute 'attachShadow': the mode must be 'open' or 'closed'."),
            };
            var assignment = init.Get("slotAssignment");
            var slotAssignment = !assignment.IsUndefined()
                ? TypeConverter.ToString(assignment) switch
                {
                    "named" => SlotAssignmentMode.Named,
                    "manual" => SlotAssignmentMode.Manual,
                    _ => throw TypeError("Failed to execute 'attachShadow': the slotAssignment must be 'named' or 'manual'."),
                }
                : SlotAssignmentMode.Named;
            // A custom element whose class lists "shadow" in disabledFeatures has no shadow root (HTML 4.13.4, #1307).
            if (host.CustomElementDefinition is CustomElementDefinition { DisableShadow: true })
            {
                throw DomError("NotSupportedError", "Failed to execute 'attachShadow': the custom element disabled its shadow root");
            }

            // A declarative root that attachShadow hands back keeps the flag the parser gave it (DOM "attach a shadow root").
            var declarative = host.ShadowRoot is not null;
            var attached = host.AttachShadow(mode, TypeConverter.ToBoolean(init.Get("delegatesFocus")), slotAssignment,
                TypeConverter.ToBoolean(init.Get("clonable")), TypeConverter.ToBoolean(init.Get("serializable")));
            if (!declarative)
            {
                attached.AvailableToElementInternals = host.CustomElementState is CustomElementState.Precustomized or CustomElementState.Custom;
            }

            return Wrap(attached);
        });
        // Declarative shadow DOM (#1305): setHTMLUnsafe parses with declarative shadow roots, getHTML serializes the
        // serializable ones and those named in shadowRoots; innerHTML does neither.
        Method(element, "setHTMLUnsafe", 1, (t, args) =>
        {
            var target = This<Element>(t);
            var context = target is TemplateElement template ? (Node)template.Content : target;
            var fragment = Host.ParseFragment(Text(args, 0, "setHTMLUnsafe"), target, allowDeclarativeShadowRoots: true);
            ReplaceAll(context, fragment);
            return JsValue.Undefined;
        });
        Method(element, "getHTML", 0, (t, args) => GetHtml(This<Element>(t), args));
        Method((ObjectInstance)Engine.GetValue("Document"), "parseHTMLUnsafe", 1, (_, args) =>
            Wrap(Host.ParseHtmlUnsafe(Text(args, 0, "parseHTMLUnsafe"))));
        // document.implementation (#1432): createHTMLDocument through the same parse, one DOMImplementation per realm.
        var implementationPrototype = Interface("DOMImplementation", null);
        Method(implementationPrototype, "createHTMLDocument", 0, (_, args) =>
            Wrap(Host.ParseHtmlUnsafe(args.Length > 0 && !args[0].IsUndefined()
                ? "<!DOCTYPE html><title>" + System.Net.WebUtility.HtmlEncode(TypeConverter.ToString(args[0])) + "</title>"
                : "<!DOCTYPE html>")));
        Method(implementationPrototype, "hasFeature", 0, (_, _) => JsBoolean.True);
        var implementation = new JsObject(Engine) { Prototype = implementationPrototype };
        Accessor(_prototypes["Document"], "implementation", _ => implementation);

        // DOMParser (#1432): text/html through the same parse as parseHTMLUnsafe; the engine has no XML parser.
        var domParser = Interface("DOMParser", null, (prototype, _) => new JsObject(Engine) { Prototype = prototype });
        Method(domParser, "parseFromString", 2, (_, args) =>
        {
            var markup = Text(args, 0, "parseFromString");
            var type = Text(args, 1, "parseFromString");
            return type switch
            {
                "text/html" => Wrap(Host.ParseHtmlUnsafe(markup)),
                "text/xml" or "application/xml" or "application/xhtml+xml" or "image/svg+xml" =>
                    throw TypeError($"Failed to execute 'parseFromString' on 'DOMParser': XML documents ('{type}') are not supported."),
                _ => throw TypeError($"Failed to execute 'parseFromString' on 'DOMParser': The provided value '{type}' is not a valid enum value of type DOMParserSupportedType."),
            };
        });
        Accessor(element, "shadowRoot", t => Wrap(This<Element>(t).ShadowRoot is { Mode: ShadowRootMode.Open } root ? root : null));
        Accessor(element, "assignedSlot", t => Wrap(OpenSlot(This<Element>(t))));
        Accessor(element, "slot", t => This<Element>(t).GetAttribute("slot") ?? string.Empty,
            (t, value) => This<Element>(t).SetAttribute("slot", TypeConverter.ToString(value)));
        Accessor(_prototypes["Text"], "assignedSlot", t => Wrap(OpenSlot(This<Dom.Text>(t))));

        Method(_prototypes["Node"], "getRootNode", 0, (t, args) =>
        {
            var composed = args.Length > 0 && args[0] is ObjectInstance options && TypeConverter.ToBoolean(options.Get("composed"));
            return Wrap(This<Node>(t).GetRootNode(composed));
        });

        var shadowRoot = Interface("ShadowRoot", "DocumentFragment");
        Accessor(shadowRoot, "mode", t => This<ShadowRoot>(t).Mode == ShadowRootMode.Open ? "open" : "closed");
        Accessor(shadowRoot, "host", t => Wrap(This<ShadowRoot>(t).Host));
        Accessor(shadowRoot, "delegatesFocus", t => This<ShadowRoot>(t).DelegatesFocus);
        Accessor(shadowRoot, "slotAssignment", t => This<ShadowRoot>(t).SlotAssignment == SlotAssignmentMode.Named ? "named" : "manual");
        Accessor(shadowRoot, "clonable", t => This<ShadowRoot>(t).Clonable);
        Accessor(shadowRoot, "serializable", t => This<ShadowRoot>(t).Serializable);
        Method(shadowRoot, "setHTMLUnsafe", 1, (t, args) =>
        {
            var root = This<ShadowRoot>(t);
            ReplaceAll(root, Host.ParseFragment(Text(args, 0, "setHTMLUnsafe"), root.Host, allowDeclarativeShadowRoots: true));
            return JsValue.Undefined;
        });
        Method(shadowRoot, "getHTML", 0, (t, args) => GetHtml(This<ShadowRoot>(t), args));
        Accessor(shadowRoot, "innerHTML", t => Host.SerializeNode(This<ShadowRoot>(t), includeNode: false), (t, value) =>
        {
            var root = This<ShadowRoot>(t);
            var fragment = Host.ParseFragment(value.IsNull() ? string.Empty : TypeConverter.ToString(value), root.Host);
            while (root.FirstChild is { } child)
            {
                root.RemoveChild(child);
            }

            root.AppendChild(fragment);
        });
        Accessor(shadowRoot, "adoptedStyleSheets", t =>
            Engine.Intrinsics.Array.ConstructFast(This<ShadowRoot>(t).AdoptedStyleSheets
                .Select(sheet => (JsValue)(sheet.ScriptWrapper as StyleSheetWrapper)!).ToArray()),
            (t, value) =>
            {
                var root = This<ShadowRoot>(t);
                if (value is not ObjectInstance list)
                {
                    throw TypeError("Failed to set 'adoptedStyleSheets': the value is not a sequence.");
                }

                var sheets = new List<ConstructedStyleSheet>();
                var length = (int)TypeConverter.ToLength(list.Get("length"));
                for (var i = 0; i < length; i++)
                {
                    sheets.Add(list.Get(i) is StyleSheetWrapper wrapper && wrapper.Bindings == this
                        ? wrapper.Sheet
                        : throw TypeError("Failed to set 'adoptedStyleSheets': an item is not a constructed CSSStyleSheet."));
                }

                root.AdoptedStyleSheets = sheets;
            });

        var slot = HtmlInterface("HTMLSlotElement", "HTMLElement", HtmlNames.Slot);
        Accessor(slot, "name", t => This<SlotElement>(t).SlotName,
            (t, value) => This<SlotElement>(t).SetAttribute("name", TypeConverter.ToString(value)));
        Method(slot, "assignedNodes", 0, (t, args) =>
            Engine.Intrinsics.Array.ConstructFast(AssignedNodes(This<SlotElement>(t), args).Select(Wrap).ToArray()));
        Method(slot, "assignedElements", 0, (t, args) =>
            Engine.Intrinsics.Array.ConstructFast(AssignedNodes(This<SlotElement>(t), args).OfType<Element>().Select(Wrap).ToArray()));
        Method(slot, "assign", 0, (t, args) =>
        {
            var nodes = new List<Node>();
            for (var i = 0; i < args.Length; i++)
            {
                nodes.Add(ToNode(args, i, "assign"));
            }

            This<SlotElement>(t).Assign(nodes);
            return JsValue.Undefined;
        });

        var styleSheet = Interface("CSSStyleSheet", null, (prototype, _) =>
            new StyleSheetWrapper(this, new ConstructedStyleSheet(), prototype));
        Method(styleSheet, "replaceSync", 1, (t, args) =>
        {
            ThisSheet(t).Text = Text(args, 0, "replaceSync");
            return JsValue.Undefined;
        });
        Method(styleSheet, "replace", 1, (t, args) =>
        {
            var wrapper = (StyleSheetWrapper)t;
            ThisSheet(t).Text = Text(args, 0, "replace");
            var promise = (ObjectInstance)Engine.GetValue("Promise");
            return Engine.Call(promise.Get("resolve"), promise, [wrapper]);
        });

        Document.SlotChangeNeeded = () => _queueMicrotask(new ClrFunction(Engine, "fireSlotChanges", (_, _) =>
        {
            Document.FireSlotChanges();
            return JsValue.Undefined;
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

    // GetHTMLOptions: serializableShadowRoots (boolean) and shadowRoots (a sequence of ShadowRoot).
    private JsValue GetHtml(Node node, JsValue[] args)
    {
        var serializable = false;
        var roots = new List<ShadowRoot>();
        if (args.Length > 0 && args[0] is ObjectInstance options)
        {
            serializable = TypeConverter.ToBoolean(options.Get("serializableShadowRoots"));
            if (options.Get("shadowRoots") is ObjectInstance list)
            {
                var length = (int)TypeConverter.ToLength(list.Get("length"));
                for (var i = 0; i < length; i++)
                {
                    roots.Add(list.Get(i) is NodeWrapper { Node: ShadowRoot root } wrapper && wrapper.Bindings == this
                        ? root
                        : throw TypeError("Failed to execute 'getHTML': an item of shadowRoots is not a ShadowRoot."));
                }
            }
        }

        return Host.GetHtml(node, serializable, roots);
    }

    // "Find a slot" with the open flag: the assigned slot, if its shadow root is open.
    private static SlotElement? OpenSlot(Node node) =>
        node.AssignedSlot is { ContainingShadowRoot.Mode: ShadowRootMode.Open } slot ? slot : null;

    private static IReadOnlyList<Node> AssignedNodes(SlotElement slot, JsValue[] args) =>
        args.Length > 0 && args[0] is ObjectInstance options && TypeConverter.ToBoolean(options.Get("flatten"))
            ? slot.FlattenedAssignedNodes()
            : slot.AssignedNodes;

    private ConstructedStyleSheet ThisSheet(JsValue thisObject) =>
        thisObject is StyleSheetWrapper wrapper && wrapper.Bindings == this ? wrapper.Sheet : throw TypeError("Illegal invocation");
}

/// <summary>The script object of a constructed style sheet (<c>new CSSStyleSheet()</c>).</summary>
internal sealed class StyleSheetWrapper : ObjectInstance
{
    public StyleSheetWrapper(DomBindings bindings, ConstructedStyleSheet sheet, ObjectInstance prototype) : base(bindings.Engine)
    {
        Bindings = bindings;
        Sheet = sheet;
        Prototype = prototype;
        sheet.ScriptWrapper = this;
    }

    public DomBindings Bindings { get; }

    public ConstructedStyleSheet Sheet { get; }
}
