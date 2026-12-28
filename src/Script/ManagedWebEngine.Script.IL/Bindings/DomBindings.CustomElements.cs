using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The window's CustomElementRegistry (customElements); one per realm.</summary>
internal sealed class CustomElementRegistryData;

/// <summary>
/// Custom elements (HTML 4.13, #1579), as Jint's: the window's CustomElementRegistry (define, get, getName, whenDefined,
/// upgrade), the HTML element constructors a class reaches with <c>super()</c>, element creation and upgrades, and the custom
/// element reactions stack. Every binding member runs as [CEReactions] (<see cref="Guard"/>) once a definition exists: the
/// reactions it enqueues run when it returns. Reactions of mutations outside script (the engine's own) go to the backup
/// element queue, which a microtask runs. An exception of a constructor or callback is reported and never breaks the page.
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

    // The realm's Array.from and String, captured once: a page that replaces them later does not change what define reads.
    private JsFunction? _arrayFrom;
    private JsFunction? _stringConstructor;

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

    /// <summary>A custom element definition: its name, the local name it applies to, its constructor and callbacks.</summary>
    internal sealed class CustomElementDefinition(string name, string localName, JsFunction constructor, HashSet<string> observedAttributes)
    {
        public string Name { get; } = name;

        public string LocalName { get; } = localName;

        public bool IsAutonomous => Name == LocalName;

        public JsFunction Constructor { get; } = constructor;

        public HashSet<string> ObservedAttributes { get; } = observedAttributes;

        public object ConnectedCallback { get; init; } = Undefined.Value;

        public object DisconnectedCallback { get; init; } = Undefined.Value;

        public object AdoptedCallback { get; init; } = Undefined.Value;

        public object AttributeChangedCallback { get; init; } = Undefined.Value;

        /// <summary>The class's static formAssociated was true: its elements take part in forms (#1307).</summary>
        public bool FormAssociated { get; init; }

        /// <summary>disabledFeatures lists "internals": attachInternals throws.</summary>
        public bool DisableInternals { get; init; }

        /// <summary>disabledFeatures lists "shadow": attachShadow throws.</summary>
        public bool DisableShadow { get; init; }

        public object FormAssociatedCallback { get; init; } = Undefined.Value;

        public object FormResetCallback { get; init; } = Undefined.Value;

        public object FormDisabledCallback { get; init; } = Undefined.Value;

        public object FormStateRestoreCallback { get; init; } = Undefined.Value;

        /// <summary>The elements being upgraded; null is the "already constructed" marker.</summary>
        public List<Element?> ConstructionStack { get; } = [];
    }

    /// <summary>One custom element reaction: an upgrade (<see cref="Upgrade"/> set) or a callback with its arguments.</summary>
    private sealed record Reaction(CustomElementDefinition? Upgrade, object Callback, object[] Arguments);

    private InterfaceDefinition CustomElementRegistryInterface() => new("CustomElementRegistry", null, 0, null,
    [
        new OperationMember("define", 2, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            // [CEReactions] from the start: the first definition's upgrades run when define returns.
            return WithReactions(() => Define(args));
        }),
        new OperationMember("get", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            return _definitionsByName.TryGetValue(Text(args, 0, "get"), out var definition) ? definition.Constructor : Undefined.Value;
        }),
        new OperationMember("getName", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            if (WebIdl.Arg(args, 0) is not JsFunction { IsConstructor: true } constructor)
            {
                throw Operations.TypeError("Failed to execute 'getName': parameter 1 is not of type 'Function'.");
            }

            return _definitionsByConstructor.TryGetValue(constructor, out var definition) ? definition.Name : null!;
        }),
        new OperationMember("whenDefined", 1, (self, args) =>
        {
            This<CustomElementRegistryData>(self);
            var name = Text(args, 0, "whenDefined");
            if (!Element.IsValidCustomElementName(name))
            {
                var rejected = new JsPromise(Realm.PromisePrototype);
                Realm.RejectPromise(rejected, DomError("SyntaxError", $"\"{name}\" is not a valid custom element name").Value);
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

    /// <summary>customElements on the global object, the reactions of the document's mutations, attachInternals.</summary>
    private void SetUpCustomElements()
    {
        var array = (JsObject)Operations.Get(Realm.GlobalObject, "Array");
        _arrayFrom = (JsFunction)Operations.Get(array, "from");
        _stringConstructor = (JsFunction)Operations.Get(Realm.GlobalObject, "String");
        Realm.GlobalObject.DefineOwn("customElements", new PropertySlot(Wrap(new CustomElementRegistryData()), PropertyFlags.All));
        Document.CustomElementReactions = this;
        SetUpElementInternals();
    }

    private static string Text(object[] args, int index, string operation)
    {
        WebIdl.Require(args, index + 1, "CustomElementRegistry", operation);
        return WebIdl.DomString(args[index]);
    }

    /// <summary>A value as sequence&lt;DOMString&gt; (Array.from with String); undefined is the empty list.</summary>
    private List<string> Strings(object value)
    {
        if (value is Undefined)
        {
            return [];
        }

        if (value is not JsObject)
        {
            throw Operations.TypeError("Failed to execute 'define': observedAttributes is not iterable.");
        }

        return WebIdl.Sequence(_arrayFrom!.Call(Undefined.Value, [value, _stringConstructor!]), Operations.ToString, "define");
    }

    /// <summary>customElements.define (HTML 4.13.4, "element definition").</summary>
    private object Define(object[] args)
    {
        var name = Text(args, 0, "define");
        if (WebIdl.Arg(args, 1) is not JsFunction { IsConstructor: true } constructor)
        {
            throw Operations.TypeError("Failed to execute 'define': parameter 2 is not a constructor.");
        }

        if (!Element.IsValidCustomElementName(name))
        {
            throw DomError("SyntaxError", $"Failed to execute 'define': \"{name}\" is not a valid custom element name");
        }

        if (_definitionsByName.ContainsKey(name))
        {
            throw DomError("NotSupportedError", $"Failed to execute 'define': the name \"{name}\" has already been used with this registry");
        }

        if (_definitionsByConstructor.ContainsKey(constructor))
        {
            throw DomError("NotSupportedError", "Failed to execute 'define': this constructor has already been used with this registry");
        }

        var localName = name;
        var extends = WebIdl.Arg(args, 2) is JsObject options && Operations.Get(options, "extends") is var value and not Undefined
            ? Operations.ToString(value)
            : null;
        if (extends is not null)
        {
            if (Element.IsValidCustomElementName(extends) || !KnownHtmlElements.Contains(extends))
            {
                throw DomError("NotSupportedError", $"Failed to execute 'define': \"{extends}\" is not a built-in element name");
            }

            localName = extends;
        }

        if (_elementDefinitionRunning)
        {
            throw DomError("NotSupportedError", "Failed to execute 'define': this registry is already defining an element");
        }

        CustomElementDefinition definition;
        _elementDefinitionRunning = true;
        try
        {
            if (Operations.Get(constructor, "prototype") is not JsObject prototype)
            {
                throw Operations.TypeError("Failed to execute 'define': the constructor's prototype is not an object.");
            }

            var callbacks = new Dictionary<string, object>(StringComparer.Ordinal);
            void ReadCallback(string callbackName)
            {
                var callback = Operations.Get(prototype, callbackName);
                if (callback is not Undefined && callback is not JsFunction)
                {
                    throw Operations.TypeError($"Failed to execute 'define': the '{callbackName}' property of the prototype is not a function.");
                }

                callbacks[callbackName] = callback;
            }

            foreach (var callbackName in (string[])["connectedCallback", "disconnectedCallback", "adoptedCallback", "attributeChangedCallback"])
            {
                ReadCallback(callbackName);
            }

            var observed = new HashSet<string>(StringComparer.Ordinal);
            if (callbacks["attributeChangedCallback"] is not Undefined)
            {
                observed.UnionWith(Strings(Operations.Get(constructor, "observedAttributes")));
            }

            // disabledFeatures, formAssociated and the form callbacks (HTML 4.13.4, element definition steps 14.6 to 14.11, #1307).
            var disabledFeatures = new HashSet<string>(Strings(Operations.Get(constructor, "disabledFeatures")), StringComparer.Ordinal);
            var formAssociated = Operations.ToBoolean(Operations.Get(constructor, "formAssociated"));
            if (formAssociated)
            {
                foreach (var callbackName in (string[])["formAssociatedCallback", "formResetCallback", "formDisabledCallback", "formStateRestoreCallback"])
                {
                    ReadCallback(callbackName);
                }
            }

            definition = new CustomElementDefinition(name, localName, constructor, observed)
            {
                ConnectedCallback = callbacks["connectedCallback"],
                DisconnectedCallback = callbacks["disconnectedCallback"],
                AdoptedCallback = callbacks["adoptedCallback"],
                AttributeChangedCallback = callbacks["attributeChangedCallback"],
                FormAssociated = formAssociated,
                DisableInternals = disabledFeatures.Contains("internals"),
                DisableShadow = disabledFeatures.Contains("shadow"),
                FormAssociatedCallback = callbacks.GetValueOrDefault("formAssociatedCallback", Undefined.Value),
                FormResetCallback = callbacks.GetValueOrDefault("formResetCallback", Undefined.Value),
                FormDisabledCallback = callbacks.GetValueOrDefault("formDisabledCallback", Undefined.Value),
                FormStateRestoreCallback = callbacks.GetValueOrDefault("formStateRestoreCallback", Undefined.Value),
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
        var upgraded = (HostObject)Wrap(element);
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
            object? constructed = null;
            Realm.RunCallback(() =>
            {
                var result = Operations.Construct(definition.Constructor, [], definition.Name);
                if (result is not HostObject { Target: Element created } wrapper || wrapper.Bindings != this)
                {
                    throw Operations.TypeError("Failed to execute 'createElement': the result must implement HTMLElement");
                }

                if (created.Attributes.Count > 0 || created.HasChildNodes || created.ParentNode is not null
                    || created.NodeDocument != element.NodeDocument || created.LocalName != element.LocalName)
                {
                    throw DomError("NotSupportedError", "Failed to execute 'createElement': the result must not have attributes, children or a parent");
                }

                return constructed = result;
            });
            if (constructed is not null)
            {
                return constructed;
            }

            // HTML "create an element", step 6.1.3: the result is an HTMLUnknownElement in the failed state.
            element.CustomElementState = CustomElementState.Failed;
            var failed = (HostObject)Wrap(element);
            failed.Prototype = _prototypes["HTMLUnknownElement"];
            return failed;
        }

        if (isValue is not null)
        {
            element.IsValue = isValue;
        }

        if (definition is not null)
        {
            Realm.RunCallback(() =>
            {
                Upgrade(element, definition);
                return Undefined.Value;
            });
        }

        return Wrap(element);
    }

    /// <summary>The is member of createElement's options (a string as options is ignored).</summary>
    private static string? IsOption(object[] args, int index) =>
        WebIdl.Arg(args, index) is JsObject options && Operations.Get(options, "is") is var value and not Undefined
            ? Operations.ToString(value)
            : null;

    /// <summary>Enqueues an upgrade for every element of a new subtree (cloneNode) that has a definition.</summary>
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

        var definition = LookUp(anyDocument ? Document : element.NodeDocument, element.LocalName, element.IsValue);
        if (definition is not null)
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
        if (definition.AttributeChangedCallback is not Undefined)
        {
            foreach (var attribute in element.Attributes)
            {
                if (definition.ObservedAttributes.Contains(attribute.LocalName))
                {
                    Enqueue(element, new Reaction(null, definition.AttributeChangedCallback,
                        [attribute.LocalName, null!, attribute.Value, attribute.NamespaceUri!]));
                }
            }
        }

        if (element.IsConnected && definition.ConnectedCallback is not Undefined)
        {
            Enqueue(element, new Reaction(null, definition.ConnectedCallback, []));
        }

        definition.ConstructionStack.Add(element);
        try
        {
            if (definition.DisableShadow && element.ShadowRoot is not null)
            {
                throw DomError("NotSupportedError", "Failed to upgrade the custom element: it has a shadow root but disabled shadow roots");
            }

            // HTML 4.13.5, step 9.2: precustomized while the constructor runs, so it may call attachInternals (#1307).
            element.CustomElementState = CustomElementState.Precustomized;
            TrackFormAssociated(element, definition);
            var result = Operations.Construct(definition.Constructor, [], definition.Name);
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

        // HTML 4.13.5, step 12: a form-associated element gets its form owner and its disabled state (#1307).
        SyncFormAssociated(element);
    }

    /// <summary>Runs <paramref name="body"/> as a [CEReactions] method: the reactions it enqueues run when it returns.</summary>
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

                    return Operations.Call(reaction.Callback, Wrap(element), reaction.Arguments, "callback");
                });
            }
        }
    }

    private void EnqueueCallback(Element element, Func<CustomElementDefinition, object> callback, params object[] arguments)
    {
        if (element.CustomElementDefinition is CustomElementDefinition definition && callback(definition) is not Undefined and var function)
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
                EnqueueCallback(element, definition => definition.ConnectedCallback);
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
                EnqueueCallback(element, definition => definition.DisconnectedCallback);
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
                EnqueueCallback(element, definition => definition.AdoptedCallback, Wrap(oldDocument), Wrap(element.NodeDocument));
            }
        }
    }

    void ICustomElementReactions.AttributeChanged(Element element, string? namespaceUri, string localName, string? oldValue, string? newValue)
    {
        if (element.CustomElementDefinition is CustomElementDefinition definition && definition.ObservedAttributes.Contains(localName))
        {
            EnqueueCallback(element, d => d.AttributeChangedCallback, localName, oldValue!, newValue!, namespaceUri!);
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
