using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Custom elements (HTML 4.13, #1572) on the own engine, as Jint's: the window's CustomElementRegistry (define, get, getName,
/// whenDefined, upgrade), the HTML element constructors a class reaches with <c>super()</c>, element creation and upgrades,
/// and the custom element reactions stack. Every binding member runs as [CEReactions] (<see cref="Guard"/>) once a definition
/// exists: the reactions it enqueues run when it returns. Reactions of mutations outside script (the engine's own) go to the
/// backup element queue, which a microtask runs. An exception of a constructor or callback is reported and never breaks the page.
/// </summary>
internal sealed partial class DomBindings : ICustomElementReactions
{
    private readonly Dictionary<string, CustomElementDefinition> _definitionsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<JsFunction, CustomElementDefinition> _definitionsByConstructor = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, JsPromise> _whenDefined = new(StringComparer.Ordinal);
    private readonly Dictionary<Element, Queue<Reaction>> _reactionQueues = new(ReferenceEqualityComparer.Instance);
    private readonly List<List<Element>?> _reactionStack = [];
    private readonly List<Element> _backupQueue = [];
    private bool _elementDefinitionRunning;
    private long _backupMicrotask;

    // The HTML elements with an own interface (HTML's element index; an unknown name would be HTMLUnknownElement): what a
    // customized built-in element may extend.
    private static readonly HashSet<string> KnownHtmlElements = new(StringComparer.Ordinal)
    {
        "a", "abbr", "address", "area", "article", "aside", "audio", "b", "base", "bdi", "bdo", "blockquote", "body", "br",
        "button", "canvas", "caption", "cite", "code", "col", "colgroup", "data", "datalist", "dd", "del", "details", "dfn",
        "dialog", "div", "dl", "dt", "em", "embed", "fieldset", "figcaption", "figure", "footer", "form", "h1", "h2", "h3",
        "h4", "h5", "h6", "head", "header", "hgroup", "hr", "html", "i", "iframe", "img", "input", "ins", "kbd", "label",
        "legend", "li", "link", "main", "map", "mark", "menu", "meta", "meter", "nav", "noscript", "object", "ol",
        "optgroup", "option", "output", "p", "picture", "pre", "progress", "q", "rp", "rt", "ruby", "s", "samp", "script",
        "search", "section", "select", "slot", "small", "source", "span", "strong", "style", "sub", "summary", "sup",
        "table", "tbody", "td", "template", "textarea", "tfoot", "th", "thead", "time", "title", "tr", "track", "u", "ul",
        "var", "video", "wbr", "acronym", "basefont", "big", "center", "dir", "font", "frame", "frameset", "listing",
        "marquee", "nobr", "noembed", "noframes", "plaintext", "rb", "rtc", "strike", "tt", "xmp", "param",
    };

    private static readonly string[] LifecycleCallbacks = ["connectedCallback", "disconnectedCallback", "adoptedCallback", "attributeChangedCallback"];

    private static readonly string[] FormCallbacks = ["formAssociatedCallback", "formResetCallback", "formDisabledCallback", "formStateRestoreCallback"];

    /// <summary>A custom element definition: its name, the local name it applies to, its constructor and callbacks.</summary>
    internal sealed class CustomElementDefinition(string name, string localName, JsFunction constructor, HashSet<string> observedAttributes,
        Dictionary<string, object> callbacks)
    {
        public string Name { get; } = name;

        public string LocalName { get; } = localName;

        public bool IsAutonomous => Name == LocalName;

        public JsFunction Constructor { get; } = constructor;

        public HashSet<string> ObservedAttributes { get; } = observedAttributes;

        /// <summary>A callback by its name; undefined when the prototype had none.</summary>
        public object Callback(string name) => callbacks.GetValueOrDefault(name, Undefined.Value);

        /// <summary>The class's static formAssociated was true: its elements take part in forms.</summary>
        public bool FormAssociated { get; init; }

        /// <summary>disabledFeatures lists "internals": attachInternals throws.</summary>
        public bool DisableInternals { get; init; }

        /// <summary>disabledFeatures lists "shadow": attachShadow throws.</summary>
        public bool DisableShadow { get; init; }

        /// <summary>The elements being upgraded; null is the "already constructed" marker.</summary>
        public List<Element?> ConstructionStack { get; } = [];
    }

    /// <summary>One custom element reaction: an upgrade (<see cref="Upgrade"/> set) or a callback with its arguments.</summary>
    private sealed record Reaction(CustomElementDefinition? Upgrade, object Callback, object[] Arguments);

    /// <summary>The registry's host object (one per window).</summary>
    private sealed class CustomElementRegistryData;

    private InterfaceDefinition CustomElementRegistryInterface() => new("CustomElementRegistry", null, 0, null,
    [
        new OperationMember("define", 2, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            return WithReactions(() => Define(args));
        }),
        new OperationMember("get", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            WebIdl.Require(args, 1, "CustomElementRegistry", "get");
            return _definitionsByName.TryGetValue(WebIdl.DomString(args[0]), out var definition) ? definition.Constructor : Undefined.Value;
        }),
        new OperationMember("getName", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            WebIdl.Require(args, 1, "CustomElementRegistry", "getName");
            if (args[0] is not JsFunction { IsConstructor: true } constructor)
            {
                throw Operations.TypeError("Failed to execute 'getName' on 'CustomElementRegistry': parameter 1 is not of type 'Function'.");
            }

            return _definitionsByConstructor.TryGetValue(constructor, out var definition) ? definition.Name : null!;
        }),
        new OperationMember("whenDefined", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            WebIdl.Require(args, 1, "CustomElementRegistry", "whenDefined");
            var name = WebIdl.DomString(args[0]);
            if (!Element.IsValidCustomElementName(name))
            {
                var rejected = new JsPromise(Realm.PromisePrototype);
                Realm.RejectPromise(rejected, Wrap(new DomExceptionData("SyntaxError", $"\"{name}\" is not a valid custom element name")));
                return rejected;
            }

            if (_definitionsByName.TryGetValue(name, out var definition))
            {
                return Realm.PromiseResolveIntrinsic(definition.Constructor);
            }

            if (!_whenDefined.TryGetValue(name, out var pending))
            {
                pending = new JsPromise(Realm.PromisePrototype);
                _whenDefined[name] = pending;
            }

            return pending;
        }),
        new OperationMember("upgrade", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            WebIdl.Require(args, 1, "CustomElementRegistry", "upgrade");
            foreach (var element in InclusiveDescendantElements(NodeArg(args, 0, "CustomElementRegistry", "upgrade")))
            {
                TryUpgrade(element, anyDocument: true);
            }

            return Undefined.Value;
        }),
    ]);

    /// <summary>Defines <c>customElements</c> on the global object and makes this the document's reactions.</summary>
    private void SetUpCustomElements()
    {
        Realm.GlobalObject.DefineOwn("customElements", new PropertySlot(Wrap(new CustomElementRegistryData()), PropertyFlags.All));
        Document.CustomElementReactions = this;
    }

    /// <summary>customElements.define (HTML 4.13.4, "element definition").</summary>
    private object Define(object[] args)
    {
        WebIdl.Require(args, 2, "CustomElementRegistry", "define");
        var name = WebIdl.DomString(args[0]);
        if (args[1] is not JsFunction { IsConstructor: true } constructor)
        {
            throw Operations.TypeError("Failed to execute 'define' on 'CustomElementRegistry': parameter 2 is not a constructor.");
        }

        if (!Element.IsValidCustomElementName(name))
        {
            throw DomError("SyntaxError", $"Failed to execute 'define' on 'CustomElementRegistry': \"{name}\" is not a valid custom element name");
        }

        if (_definitionsByName.ContainsKey(name))
        {
            throw DomError("NotSupportedError", $"Failed to execute 'define' on 'CustomElementRegistry': the name \"{name}\" has already been used with this registry");
        }

        if (_definitionsByConstructor.ContainsKey(constructor))
        {
            throw DomError("NotSupportedError", "Failed to execute 'define' on 'CustomElementRegistry': this constructor has already been used with this registry");
        }

        var localName = name;
        var options = WebIdl.Dictionary(WebIdl.Arg(args, 2), "CustomElementRegistry", "define", "ElementDefinitionOptions");
        var extends = WebIdl.Member(options, "extends") is var value and not Undefined ? WebIdl.DomString(value) : null;
        if (extends is not null)
        {
            if (Element.IsValidCustomElementName(extends) || !KnownHtmlElements.Contains(extends))
            {
                throw DomError("NotSupportedError", $"Failed to execute 'define' on 'CustomElementRegistry': \"{extends}\" is not a built-in element name");
            }

            localName = extends;
        }

        if (_elementDefinitionRunning)
        {
            throw DomError("NotSupportedError", "Failed to execute 'define' on 'CustomElementRegistry': this registry is already defining an element");
        }

        CustomElementDefinition definition;
        _elementDefinitionRunning = true;
        try
        {
            if (Operations.Get(constructor, "prototype") is not JsObject prototype)
            {
                throw Operations.TypeError("Failed to execute 'define' on 'CustomElementRegistry': the constructor's prototype is not an object.");
            }

            var callbacks = new Dictionary<string, object>(StringComparer.Ordinal);
            ReadCallbacks(prototype, LifecycleCallbacks, callbacks);
            var observed = new HashSet<string>(StringComparer.Ordinal);
            if (callbacks["attributeChangedCallback"] is not Undefined)
            {
                observed.UnionWith(StringSequence(Operations.Get(constructor, "observedAttributes"), "observedAttributes"));
            }

            // disabledFeatures, formAssociated and the form callbacks (HTML 4.13.4, element definition steps 14.6 to 14.11).
            var disabledFeatures = StringSequence(Operations.Get(constructor, "disabledFeatures"), "disabledFeatures");
            var formAssociated = Operations.ToBoolean(Operations.Get(constructor, "formAssociated"));
            if (formAssociated)
            {
                ReadCallbacks(prototype, FormCallbacks, callbacks);
            }

            definition = new CustomElementDefinition(name, localName, constructor, observed, callbacks)
            {
                FormAssociated = formAssociated,
                DisableInternals = disabledFeatures.Contains("internals"),
                DisableShadow = disabledFeatures.Contains("shadow"),
            };
        }
        finally
        {
            _elementDefinitionRunning = false;
        }

        _definitionsByName[name] = definition;
        _definitionsByConstructor[constructor] = definition;

        // The connected candidates, in tree order, each get an upgrade reaction (they run when define returns).
        foreach (var element in InclusiveDescendantElements(Document))
        {
            if (element.IsHtml && element.LocalName == localName && (extends is null || element.IsValue == name))
            {
                Enqueue(element, new Reaction(definition, Undefined.Value, []));
            }
        }

        if (_whenDefined.Remove(name, out var pending))
        {
            Realm.ResolvePromise(pending, constructor);
        }

        return Undefined.Value;
    }

    /// <summary>The prototype's callbacks of <paramref name="names"/>: each undefined or callable, read once.</summary>
    private static void ReadCallbacks(JsObject prototype, string[] names, Dictionary<string, object> callbacks)
    {
        foreach (var callbackName in names)
        {
            var callback = Operations.Get(prototype, callbackName);
            if (callback is not (Undefined or JsFunction))
            {
                throw Operations.TypeError($"Failed to execute 'define' on 'CustomElementRegistry': the '{callbackName}' property of the prototype is not a function.");
            }

            callbacks[callbackName] = callback;
        }
    }

    /// <summary>observedAttributes and disabledFeatures as sequence&lt;DOMString&gt;: undefined is empty, else an iterable.</summary>
    private HashSet<string> StringSequence(object value, string member)
    {
        if (value is Undefined)
        {
            return [];
        }

        if (value is not JsObject)
        {
            throw Operations.TypeError($"Failed to execute 'define' on 'CustomElementRegistry': {member} is not iterable.");
        }

        var list = new HashSet<string>(StringComparer.Ordinal);
        var array = Operations.CallMember(Realm.GlobalObject.GetOwn("Array")!.Value, "from", [value], "Array.from");
        list.UnionWith(WebIdl.Sequence(array, WebIdl.DomString, "Failed to execute 'define' on 'CustomElementRegistry'"));
        return list;
    }

    /// <summary>
    /// The HTML element constructors (HTML 3.2.3, "[HTMLConstructor]"): <c>new.target</c> must be a defined custom element's
    /// constructor. Constructs a new element, or hands out the element being upgraded.
    /// </summary>
    /// <param name="localNames">The local names of the interface; null for HTMLElement (autonomous custom elements).</param>
    private object ConstructHtmlElement(JsFunction newTarget, IReadOnlyList<string>? localNames)
    {
        if (!_definitionsByConstructor.TryGetValue(newTarget, out var definition))
        {
            throw Operations.TypeError("Illegal constructor");
        }

        if (definition.IsAutonomous ? localNames is not null : localNames is null || !localNames.Contains(definition.LocalName))
        {
            throw Operations.TypeError("Illegal constructor");
        }

        var prototype = Operations.Get(newTarget, "prototype") as JsObject ?? _prototypes["HTMLElement"];
        if (definition.ConstructionStack.Count == 0)
        {
            var created = Document.CreateElement(definition.LocalName);
            created.CustomElementDefinition = definition;
            created.CustomElementState = CustomElementState.Custom;
            TrackFormAssociated(created, definition);
            var wrapper = new HostObject(prototype, created, this);
            _wrappers.Add(created, wrapper);
            return wrapper;
        }

        var element = definition.ConstructionStack[^1]
            ?? throw Operations.TypeError("Failed to construct 'HTMLElement': this instance is already constructed");
        var upgraded = (JsObject)Wrap(element);
        upgraded.Prototype = prototype;
        definition.ConstructionStack[^1] = null;
        return upgraded;
    }

    /// <summary>
    /// The end of createElement and createElementNS: a defined autonomous custom element is constructed synchronously (an
    /// exception is reported and leaves a failed element), a customized built-in one is upgraded, another one keeps its is value.
    /// </summary>
    private object CreateElement(Element element, string? isValue)
    {
        if (!element.IsHtml)
        {
            return Wrap(element);
        }

        var definition = LookUp(element.NodeDocument, element.LocalName, isValue);
        if (definition is { IsAutonomous: true })
        {
            try
            {
                var result = definition.Constructor.Construct([], definition.Constructor);
                if (result is not HostObject { Target: Element constructed } wrapper || wrapper.Bindings != this)
                {
                    throw Operations.TypeError("Failed to execute 'createElement' on 'Document': the result must implement HTMLElement");
                }

                if (constructed.Attributes.Count > 0 || constructed.HasChildNodes || constructed.ParentNode is not null
                    || constructed.NodeDocument != element.NodeDocument || constructed.LocalName != element.LocalName)
                {
                    throw DomError("NotSupportedError", "Failed to execute 'createElement' on 'Document': the result must not have attributes, children or a parent");
                }

                return result;
            }
            catch (JsThrow thrown)
            {
                // HTML "create an element", step 6.1.3: the result is an HTMLUnknownElement in the failed state.
                Report(thrown);
                element.CustomElementState = CustomElementState.Failed;
                var failed = (JsObject)Wrap(element);
                failed.Prototype = _prototypes["HTMLUnknownElement"];
                return failed;
            }
        }

        if (isValue is not null)
        {
            element.IsValue = isValue;
        }

        if (definition is not null)
        {
            try
            {
                Upgrade(element, definition);
            }
            catch (JsThrow thrown)
            {
                Report(thrown);
            }
        }

        return Wrap(element);
    }

    /// <summary>The is member of createElement's options (a string as options is ignored).</summary>
    private static string? IsOption(object[] args, int index) =>
        WebIdl.Arg(args, index) is JsObject options && Operations.Get(options, "is") is var value and not Undefined
            ? WebIdl.DomString(value)
            : null;

    /// <summary>Enqueues an upgrade for every element of a new subtree (cloneNode, importNode) that has a definition.</summary>
    private void EnqueueUpgrades(Node root)
    {
        if (_definitionsByName.Count == 0)
        {
            return;
        }

        foreach (var element in InclusiveDescendantElements(root))
        {
            TryUpgrade(element, anyDocument: false);
        }
    }

    /// <summary>"Look up a custom element definition": only the document of this window has the registry.</summary>
    private CustomElementDefinition? LookUp(Document document, string localName, string? isValue)
    {
        if (document != Document)
        {
            return null;
        }

        if (_definitionsByName.TryGetValue(localName, out var autonomous) && autonomous.LocalName == localName)
        {
            return autonomous;
        }

        return isValue is not null && _definitionsByName.TryGetValue(isValue, out var customized) && customized.LocalName == localName
            ? customized
            : null;
    }

    /// <summary>"Try to upgrade an element": enqueues an upgrade if the element has a definition.</summary>
    private void TryUpgrade(Element element, bool anyDocument)
    {
        if (!element.IsHtml || element.CustomElementState is CustomElementState.Custom or CustomElementState.Failed
            or CustomElementState.Precustomized)
        {
            return;
        }

        if (LookUp(anyDocument ? Document : element.NodeDocument, element.LocalName, element.IsValue) is { } definition)
        {
            Enqueue(element, new Reaction(definition, Undefined.Value, []));
        }
    }

    /// <summary>"Upgrade an element" (HTML 4.13.5): runs the constructor with the element on the construction stack.</summary>
    private void Upgrade(Element element, CustomElementDefinition definition)
    {
        if (element.CustomElementState is not (CustomElementState.Undefined or CustomElementState.Uncustomized))
        {
            return;
        }

        element.CustomElementDefinition = definition;
        element.CustomElementState = CustomElementState.Failed;
        if (definition.Callback("attributeChangedCallback") is JsFunction attributeChanged)
        {
            foreach (var attribute in element.Attributes)
            {
                if (definition.ObservedAttributes.Contains(attribute.LocalName))
                {
                    Enqueue(element, new Reaction(null, attributeChanged, [attribute.LocalName, null!, attribute.Value, attribute.NamespaceUri!]));
                }
            }
        }

        if (element.IsConnected && definition.Callback("connectedCallback") is JsFunction connected)
        {
            Enqueue(element, new Reaction(null, connected, []));
        }

        definition.ConstructionStack.Add(element);
        try
        {
            if (definition.DisableShadow && element.ShadowRoot is not null)
            {
                throw DomError("NotSupportedError", "Failed to upgrade the custom element: it has a shadow root but disabled shadow roots");
            }

            // HTML 4.13.5, step 9.2: precustomized while the constructor runs, so it may call attachInternals.
            element.CustomElementState = CustomElementState.Precustomized;
            TrackFormAssociated(element, definition);
            var result = definition.Constructor.Construct([], definition.Constructor);
            if (!ReferenceEquals(result, Wrap(element)))
            {
                throw Operations.TypeError("Failed to upgrade the custom element: its constructor did not return the element");
            }
        }
        catch (JsThrow)
        {
            element.CustomElementState = CustomElementState.Failed;
            element.CustomElementDefinition = null;
            _reactionQueues.Remove(element);
            throw;
        }
        finally
        {
            definition.ConstructionStack.RemoveAt(definition.ConstructionStack.Count - 1);
        }

        element.CustomElementState = CustomElementState.Custom;

        // HTML 4.13.5, step 12: a form-associated element gets its form owner and its disabled state.
        SyncFormAssociated(element);
    }

    /// <summary>Runs <paramref name="body"/> as a [CEReactions] member: the reactions it enqueues run when it returns.</summary>
    private object WithReactions(Func<object> body)
    {
        _reactionStack.Add(null);
        try
        {
            return body();
        }
        finally
        {
            var queue = _reactionStack[^1];
            _reactionStack.RemoveAt(_reactionStack.Count - 1);
            if (queue is not null)
            {
                InvokeReactions(queue);
            }
        }
    }

    /// <summary>"Enqueue an element on the appropriate element queue": the current [CEReactions] scope, or the backup queue.</summary>
    private void Enqueue(Element element, Reaction reaction)
    {
        if (!_reactionQueues.TryGetValue(element, out var queue))
        {
            queue = new Queue<Reaction>();
            _reactionQueues[element] = queue;
        }

        queue.Enqueue(reaction);
        if (_reactionStack.Count > 0)
        {
            (_reactionStack[^1] ??= []).Add(element);
            return;
        }

        _backupQueue.Add(element);
        QueueBackupProcessing();
    }

    private void QueueBackupProcessing()
    {
        if (_backupMicrotask == 0)
        {
            _backupMicrotask = Realm.QueueMicrotask(Realm.CallbackOf(_ =>
            {
                _backupMicrotask = 0;
                var queue = _backupQueue.ToList();
                _backupQueue.Clear();
                InvokeReactions(queue);
                return Undefined.Value;
            }));
        }
    }

    /// <summary>The realm is entered (see <see cref="Entering"/>): a dropped backup microtask is queued anew.</summary>
    private void CustomElementsEntering(long microtask)
    {
        if (_backupMicrotask != 0 && (microtask == 0 || microtask > _backupMicrotask))
        {
            _backupMicrotask = 0;
            if (_backupQueue.Count > 0)
            {
                QueueBackupProcessing();
            }
        }
    }

    /// <summary>"Invoke custom element reactions": each element's reactions in order; what throws is reported.</summary>
    private void InvokeReactions(List<Element> elements)
    {
        foreach (var element in elements)
        {
            while (_reactionQueues.TryGetValue(element, out var queue) && queue.TryDequeue(out var reaction))
            {
                if (queue.Count == 0)
                {
                    _reactionQueues.Remove(element);
                }

                Realm.RunCallback(() =>
                {
                    if (reaction.Upgrade is { } definition)
                    {
                        Upgrade(element, definition);
                        return Undefined.Value;
                    }

                    return ((JsFunction)reaction.Callback).Call(Wrap(element), reaction.Arguments);
                });
            }
        }
    }

    /// <summary>Reports an exception of a constructor (HTML "report an exception") and goes on.</summary>
    private void Report(JsThrow thrown) => Realm.RunCallback(() => throw thrown);

    private void EnqueueCallback(Element element, string callbackName, params object[] arguments)
    {
        if (element.CustomElementDefinition is CustomElementDefinition definition && definition.Callback(callbackName) is JsFunction function)
        {
            Enqueue(element, new Reaction(null, function, arguments));
        }
    }

    void ICustomElementReactions.Connected(Node node)
    {
        if (_definitionsByName.Count == 0)
        {
            return;
        }

        foreach (var element in InclusiveDescendantElements(node))
        {
            if (element.CustomElementState == CustomElementState.Custom)
            {
                EnqueueCallback(element, "connectedCallback");
            }
            else
            {
                TryUpgrade(element, anyDocument: false);
            }
        }
    }

    void ICustomElementReactions.Disconnected(Node node)
    {
        if (_definitionsByName.Count == 0)
        {
            return;
        }

        foreach (var element in InclusiveDescendantElements(node))
        {
            if (element.CustomElementState == CustomElementState.Custom)
            {
                EnqueueCallback(element, "disconnectedCallback");
            }
        }
    }

    void ICustomElementReactions.Adopted(Node node, Document oldDocument)
    {
        if (_definitionsByName.Count == 0)
        {
            return;
        }

        foreach (var element in InclusiveDescendantElements(node))
        {
            if (element.CustomElementState == CustomElementState.Custom)
            {
                EnqueueCallback(element, "adoptedCallback", Wrap(oldDocument), Wrap(element.NodeDocument));
            }
        }
    }

    void ICustomElementReactions.AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue, string? newValue)
    {
        if (element.CustomElementDefinition is CustomElementDefinition definition && definition.ObservedAttributes.Contains(localName))
        {
            EnqueueCallback(element, "attributeChangedCallback", localName, oldValue!, newValue!, namespaceUri!);
        }
    }

    /// <summary>The inclusive descendant elements of <paramref name="root"/> in tree order (a snapshot, so callers may mutate).</summary>
    private static List<Element> InclusiveDescendantElements(Node root)
    {
        var elements = new List<Element>();
        var node = root;
        while (node is not null)
        {
            if (node is Element element)
            {
                elements.Add(element);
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

        return elements;
    }
}
