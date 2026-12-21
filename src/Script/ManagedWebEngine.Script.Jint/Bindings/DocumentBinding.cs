using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>The FeaturePolicy object of a document (#1425).</summary>
internal sealed class FeaturePolicyWrapper : ObjectInstance
{
    public FeaturePolicyWrapper(DomBindings bindings, Document target, ObjectInstance prototype) : base(bindings.Engine)
    {
        Target = target;
        Prototype = prototype;
    }

    public Document Target { get; }
}

/// <summary>Document, HTMLDocument, DocumentType and DocumentFragment, and FeaturePolicy.</summary>
internal sealed partial class DomBindings
{
    /// <summary>
    /// document.activeElement (HTML 6.6.5): the engine's focused element retargeted against the document (a focused element in
    /// a shadow tree shows as its host), otherwise the body, or the document element without one.
    /// </summary>
    private static Element? ActiveElement(Document document)
    {
        if (document.FocusedElement?.Invoke() is { } focused)
        {
            Node node = focused;
            while (node.GetRootNode() is ShadowRoot shadow)
            {
                node = shadow.Host;
            }

            if (node.GetRootNode() == document)
            {
                return (Element)node;
            }
        }

        return document.Body ?? document.DocumentElement;
    }

    private void DefineDocument()
    {
        var document = Interface("Document", "Node");
        Interface("HTMLDocument", "Document");
        Accessor(document, "documentElement", t => Wrap(This<Document>(t).DocumentElement));
        Accessor(document, "head", t => Wrap(This<Document>(t).Head));
        Accessor(document, "body", t => Wrap(This<Document>(t).Body));
        Accessor(document, "doctype", t => Wrap(This<Document>(t).Doctype));
        Accessor(document, "title", t => This<Document>(t).Title, (t, value) => This<Document>(t).Title = TypeConverter.ToString(value));
        Accessor(document, "URL", t => This<Document>(t).Url.Href);
        Accessor(document, "documentURI", t => This<Document>(t).Url.Href);
        Accessor(document, "characterSet", t => This<Document>(t).CharacterSet);
        Accessor(document, "charset", t => This<Document>(t).CharacterSet);
        Accessor(document, "inputEncoding", t => This<Document>(t).CharacterSet);
        Accessor(document, "contentType", t => This<Document>(t).ContentType);
        Accessor(document, "compatMode", t => This<Document>(t).Mode == DocumentMode.Quirks ? "BackCompat" : "CSS1Compat");
        Accessor(document, "readyState", t => This<Document>(t).ReadyState switch
        {
            DocumentReadyState.Loading => "loading",
            DocumentReadyState.Interactive => "interactive",
            _ => "complete",
        });
        // document.scripts (HTML 3.1.6): the document's script elements in tree order, live and the same object each time.
        Accessor(document, "scripts", t =>
        {
            var wrapper = ThisWrapper(t);
            _ = This<Document>(t);
            return wrapper.Scripts ??= new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], wrapper.Node, childrenOnly: false,
                static element => element.IsHtml && element.LocalName == "script");
        });
        Accessor(document, "currentScript", t => Wrap(This<Document>(t).CurrentScript));
        Accessor(document, "activeElement", t => Wrap(ActiveElement(This<Document>(t))));
        // document.hasFocus() (HTML 6.6.4): the engine has no window that loses the system focus, so the document of a browsing
        // context (this realm's) has it; a document without one (createHTMLDocument, DOMParser) does not. Playwright's press needs it.
        Method(document, "hasFocus", 0, (t, _) => This<Document>(t) == Document ? JsBoolean.True : JsBoolean.False);
        // execCommand and the queryCommand* methods (#1421) go to the engine's editing commands for this realm's document; a
        // document without a browsing context (createHTMLDocument, DOMParser) edits nothing.
        Method(document, "execCommand", 1, (t, args) =>
            This<Document>(t) == Document && Host.ExecCommand(Text(args, 0, "execCommand"),
                args.Length > 2 && !args[2].IsUndefined() ? TypeConverter.ToString(args[2]) : string.Empty)
                ? JsBoolean.True : JsBoolean.False);
        Method(document, "queryCommandSupported", 1, (t, args) => QueryCommand(t, args, EditingQuery.Supported, "queryCommandSupported"));
        Method(document, "queryCommandEnabled", 1, (t, args) => QueryCommand(t, args, EditingQuery.Enabled, "queryCommandEnabled"));
        Method(document, "queryCommandState", 1, (t, args) => QueryCommand(t, args, EditingQuery.State, "queryCommandState"));
        Method(document, "queryCommandIndeterm", 1, (_, _) => JsBoolean.False);
        Method(document, "queryCommandValue", 1, (t, args) => QueryCommand(t, args, EditingQuery.Value, "queryCommandValue"));
        // designMode (#1421): "on" makes the body the editing host and puts the caret at its start; any other value but "off" is ignored.
        Accessor(document, "designMode", t => This<Document>(t).DesignMode ? "on" : "off", (t, value) =>
        {
            var own = This<Document>(t);
            var text = TypeConverter.ToString(value).ToLowerInvariant();
            if (text is "on" or "off" && own.DesignMode != (text == "on"))
            {
                own.DesignMode = text == "on";
                if (own.DesignMode && (own.Body ?? own.DocumentElement) is { } root)
                {
                    own.Selection.Collapse(root, 0);
                }
            }
        });
        // document.location (HTML 7.2.3): the window's Location for this realm's document, null for one without a browsing
        // context; assigning it navigates as location.href does. TinyMCE reads the page's base URL from it (#1421).
        Accessor(document, "location", t => This<Document>(t) == Document ? Engine.Global.Get("location") : JsValue.Null,
            (t, value) =>
            {
                if (This<Document>(t) == Document && Engine.Global.Get("location") is ObjectInstance location)
                {
                    location.Set("href", value);
                }
            });
        // A frame's document (#1325) answers with its own realm's window, as this realm sees it.
        Accessor(document, "defaultView", t => This<Document>(t) is var own && own == Document ? Engine.Global
            : Realm is { } realm && JintRealm.RealmOf(own) is { } owner ? realm.WindowOf(owner) : JsValue.Null);

        // document.featurePolicy (#1425, Chrome's FeaturePolicy): the Permissions Policy of the document's own realm.
        var featurePolicy = Interface("FeaturePolicy", null);
        Method(featurePolicy, "allowsFeature", 1, (t, args) => FeaturePolicyHost(t).AllowsFeature(Text(args, 0, "allowsFeature"),
            args.Length > 1 && !args[1].IsUndefined() ? TypeConverter.ToString(args[1]) : null));
        Method(featurePolicy, "features", 0, (t, _) => StringArray(FeaturePolicyHost(t).PolicyFeatures ?? []));
        Method(featurePolicy, "allowedFeatures", 0, (t, _) =>
        {
            var host = FeaturePolicyHost(t);
            return StringArray([.. (host.PolicyFeatures ?? []).Where(feature => host.AllowsFeature(feature, null))]);
        });
        Accessor(document, "featurePolicy", t => This<Document>(t) is var own && HostOf(own).PolicyFeatures is not null
            ? _featurePolicies.GetValue(own, owner => new FeaturePolicyWrapper(this, owner, featurePolicy))
            : JsValue.Null);

        Method(document, "createElement", 1, (t, args) =>
            CreateElement(This<Document>(t).CreateElement(Text(args, 0, "createElement")), IsOption(args, 1)));
        Method(document, "createElementNS", 2, (t, args) =>
        {
            var namespaceUri = args.Length > 0 && !args[0].IsNull() && !args[0].IsUndefined() ? TypeConverter.ToString(args[0]) : null;
            return CreateElement(This<Document>(t).CreateElementNS(namespaceUri, Text(args, 1, "createElementNS")), IsOption(args, 2));
        });
        Method(document, "createTextNode", 1, (t, args) => Wrap(This<Document>(t).CreateTextNode(Text(args, 0, "createTextNode"))));
        Method(document, "createComment", 1, (t, args) => Wrap(This<Document>(t).CreateComment(Text(args, 0, "createComment"))));
        Method(document, "createEvent", 1, (t, args) =>
        {
            _ = This<Document>(t);
            return CreateEvent(Text(args, 0, "createEvent"));
        });
        Method(document, "createDocumentFragment", 0, (t, _) => Wrap(This<Document>(t).CreateDocumentFragment()));
        Method(document, "createProcessingInstruction", 2, (t, args) =>
            Wrap(This<Document>(t).CreateProcessingInstruction(Text(args, 0, "createProcessingInstruction"),
                Text(args, 1, "createProcessingInstruction"))));
        // elementFromPoint and elementsFromPoint (CSSOM View): the hit element, and it with its ancestors for the list
        // (the hit test finds one element; the others under the point are not listed).
        Method(document, "elementFromPoint", 2, (_, args) => Wrap(Host.ElementFromPoint(args.Length > 0 ? TypeConverter.ToNumber(args[0]) : double.NaN, args.Length > 1 ? TypeConverter.ToNumber(args[1]) : double.NaN)));
        Method(document, "elementsFromPoint", 2, (_, args) =>
        {
            var chain = new List<JsValue>();
            for (Node? node = Host.ElementFromPoint(args.Length > 0 ? TypeConverter.ToNumber(args[0]) : double.NaN, args.Length > 1 ? TypeConverter.ToNumber(args[1]) : double.NaN); node is Element element; node = node.ParentNode)
            {
                chain.Add(Wrap(element));
            }

            return new JsArray(Engine, [.. chain]);
        });
        Method(document, "getElementById", 1, (t, args) => Wrap(This<Document>(t).GetElementById(Text(args, 0, "getElementById"))));
        DefineElementQueries(document);
        DefineParentNode(document);

        var doctype = Interface("DocumentType", "Node");
        Accessor(doctype, "name", t => This<DocumentType>(t).Name);
        Accessor(doctype, "publicId", t => This<DocumentType>(t).PublicId);
        Accessor(doctype, "systemId", t => This<DocumentType>(t).SystemId);
        DefineChildNode(doctype);

        // new DocumentFragment() (DOM 4.7): a fragment of the realm's document. GitHub's bundle extends it (#1402).
        var fragment = Interface("DocumentFragment", "Node", (prototype, _) =>
        {
            var created = Document.CreateDocumentFragment();
            var wrapper = new NodeWrapper(this, created, prototype);
            created.ScriptWrapper = wrapper;
            return wrapper;
        });
        Method(fragment, "getElementById", 1, (t, args) =>
        {
            var id = Text(args, 0, "getElementById");
            return Wrap(new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], This<DocumentFragment>(t), childrenOnly: false,
                element => element.Id == id).Elements().FirstOrDefault());
        });
        DefineParentNode(fragment);
    }

    private readonly ConditionalWeakTable<Document, FeaturePolicyWrapper> _featurePolicies = [];

    /// <summary>The host of the realm whose document the FeaturePolicy object belongs to.</summary>
    private IScriptHost FeaturePolicyHost(JsValue thisObject) =>
        thisObject is FeaturePolicyWrapper wrapper ? HostOf(wrapper.Target) : throw TypeError("Illegal invocation");

    private JsArray StringArray(IReadOnlyList<string> values) => new(Engine, [.. values.Select(value => (JsValue)new JsString(value))]);

    /// <summary>getElementsByTagName and getElementsByClassName (Document and Element): live HTMLCollections.</summary>
    private void DefineElementQueries(ObjectInstance prototype)
    {
        Method(prototype, "getElementsByTagName", 1, (t, args) =>
        {
            var root = This<Node>(t);
            var name = Text(args, 0, "getElementsByTagName");
            var lowerName = name.ToLowerInvariant();
            var html = string.Equals(root.NodeDocument.ContentType, "text/html", StringComparison.Ordinal);
            Func<Element, bool> filter = name == "*"
                ? static _ => true
                : element => QualifiedName(element) == (html && element.IsHtml ? lowerName : name);
            return new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], root, childrenOnly: false, filter);
        });
        Method(prototype, "getElementsByClassName", 1, (t, args) =>
        {
            var classes = Text(args, 0, "getElementsByClassName")
                .Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
            return new HtmlCollectionWrapper(this, _prototypes["HTMLCollection"], This<Node>(t), childrenOnly: false,
                element => classes.Length > 0 && classes.All(name => element.ClassList.Contains(name)));
        });
    }

    private JsValue QueryCommand(JsValue thisValue, JsValue[] args, EditingQuery query, string name)
    {
        var command = Text(args, 0, name);
        if (This<Document>(thisValue) != Document)
        {
            return query == EditingQuery.Value ? JsValue.FromObject(Engine, string.Empty) : JsBoolean.False;
        }

        var answer = Host.QueryCommand(query, command);
        return query == EditingQuery.Value ? JsValue.FromObject(Engine, answer) : answer == "true" ? JsBoolean.True : JsBoolean.False;
    }

    private static string QualifiedName(Element element) =>
        element.Prefix is null ? element.LocalName : element.Prefix + ":" + element.LocalName;
}
