using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Custom elements (HTML 4.13): the window's CustomElementRegistry (define, get, getName, whenDefined, upgrade), the HTML
/// element constructors a class reaches with <c>super()</c>, element creation and upgrades, and the custom element reactions
/// stack. Every binding method runs as [CEReactions] (<see cref="Guard"/>) once a definition exists: the reactions it
/// enqueues run when it returns. Reactions of mutations outside script (the engine's own) go to the backup element queue,
/// which a microtask runs. An exception of a constructor or callback is reported to the console and never breaks the page.
/// </summary>
internal sealed partial class DomBindings
{
    private readonly Dictionary<string, CustomElementDefinition> _definitionsByName = new(StringComparer.Ordinal);
    private readonly Dictionary<ObjectInstance, CustomElementDefinition> _definitionsByConstructor = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, (JsValue Promise, JsValue Resolve)> _whenDefined = new(StringComparer.Ordinal);
    private readonly Dictionary<Element, Queue<Reaction>> _reactionQueues = new(ReferenceEqualityComparer.Instance);
    private readonly List<List<Element>?> _reactionStack = [];
    private readonly List<Element> _backupQueue = [];
    private bool _elementDefinitionRunning;
    private long _backupMicrotask;
    private JsValue? _processBackupQueue;
    private ObjectInstance? _customElementHelpers;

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
    internal sealed class CustomElementDefinition(string name, string localName, ObjectInstance constructor, HashSet<string> observedAttributes)
    {
        public string Name { get; } = name;

        public string LocalName { get; } = localName;

        public bool IsAutonomous => Name == LocalName;

        public ObjectInstance Constructor { get; } = constructor;

        public HashSet<string> ObservedAttributes { get; } = observedAttributes;

        public JsValue ConnectedCallback { get; init; } = JsValue.Undefined;

        public JsValue DisconnectedCallback { get; init; } = JsValue.Undefined;

        public JsValue AdoptedCallback { get; init; } = JsValue.Undefined;

        public JsValue AttributeChangedCallback { get; init; } = JsValue.Undefined;

        /// <summary>The class's static formAssociated was true: its elements take part in forms (#1307).</summary>
        public bool FormAssociated { get; init; }

        /// <summary>disabledFeatures lists "internals": attachInternals throws.</summary>
        public bool DisableInternals { get; init; }

        /// <summary>disabledFeatures lists "shadow": attachShadow throws.</summary>
        public bool DisableShadow { get; init; }

        public JsValue FormAssociatedCallback { get; init; } = JsValue.Undefined;

        public JsValue FormResetCallback { get; init; } = JsValue.Undefined;

        public JsValue FormDisabledCallback { get; init; } = JsValue.Undefined;

        public JsValue FormStateRestoreCallback { get; init; } = JsValue.Undefined;

        /// <summary>The elements being upgraded; null is the "already constructed" marker.</summary>
        public List<Element?> ConstructionStack { get; } = [];
    }

    /// <summary>One custom element reaction: an upgrade (<see cref="Upgrade"/> set) or a callback with its arguments.</summary>
    private sealed record Reaction(CustomElementDefinition? Upgrade, JsValue Callback, JsValue[] Arguments);

    private void DefineCustomElements()
    {
        // The JS parts: a promise with its resolve function, observedAttributes as sequence<DOMString>, IsConstructor.
        _customElementHelpers = (ObjectInstance)Engine.Evaluate(Engine.PrepareScript("""
            (function () {
              // The realm's intrinsics, captured once: a page that replaces Promise, Reflect, Array or String later does not
              // change what the registry does.
              const PromiseCtor = Promise, promiseResolve = Promise.resolve, promiseReject = Promise.reject;
              const construct = Reflect.construct, arrayFrom = Array.from, StringCtor = String, TypeErrorCtor = TypeError;
              const call = Function.prototype.call.bind(Function.prototype.call);
              return {
                pending() { let resolve; const promise = new PromiseCtor(r => { resolve = r; }); return [promise, resolve]; },
                resolved(value) { return call(promiseResolve, PromiseCtor, value); },
                rejected(error) { return call(promiseReject, PromiseCtor, error); },
                isConstructor(value) {
                  if (typeof value !== 'function') return false;
                  try { construct(StringCtor, [], value); return true; } catch { return false; }
                },
                isCallable(value) { return typeof value === 'function'; },
                strings(value) {
                  if (value === undefined) return [];
                  if (value === null || (typeof value !== 'object' && typeof value !== 'function')) {
                    throw new TypeErrorCtor("Failed to execute 'define': observedAttributes is not iterable.");
                  }
                  return call(arrayFrom, undefined, value, StringCtor);
                }
              };
            })()
            """, SourceUrl));
        _processBackupQueue = new ClrFunction(Engine, "processCustomElementReactions", (_, _) =>
        {
            _backupMicrotask = 0;
            var queue = _backupQueue.ToList();
            _backupQueue.Clear();
            InvokeReactions(queue);
            return JsValue.Undefined;
        });

        var registry = Interface("CustomElementRegistry", null);
        Method(registry, "define", 2, (_, args) => WithReactions(() => Define(args)));
        Method(registry, "get", 1, (_, args) =>
            _definitionsByName.TryGetValue(Text(args, 0, "get"), out var definition) ? definition.Constructor : JsValue.Undefined);
        Method(registry, "getName", 1, (_, args) =>
        {
            if (args.Length == 0 || args[0] is not ObjectInstance constructor || !Helper("isConstructor", constructor).AsBoolean())
            {
                throw TypeError("Failed to execute 'getName': parameter 1 is not of type 'Function'.");
            }

            return _definitionsByConstructor.TryGetValue(constructor, out var definition) ? definition.Name : JsValue.Null;
        });
        Method(registry, "whenDefined", 1, (_, args) =>
        {
            var name = Text(args, 0, "whenDefined");
            if (!Element.IsValidCustomElementName(name))
            {
                return Helper("rejected", DomError("SyntaxError", $"\"{name}\" is not a valid custom element name").Error);
            }

            if (_definitionsByName.TryGetValue(name, out var definition))
            {
                return Helper("resolved", definition.Constructor);
            }

            if (!_whenDefined.TryGetValue(name, out var pending))
            {
                var pair = (ObjectInstance)Helper("pending");
                pending = (pair.Get("0"), pair.Get("1"));
                _whenDefined[name] = pending;
            }

            return pending.Promise;
        });
        Method(registry, "upgrade", 1, (_, args) =>
        {
            var root = ToNode(args, 0, "upgrade");
            foreach (var element in InclusiveDescendantElements(root))
            {
                TryUpgrade(element, anyDocument: true);
            }

            return JsValue.Undefined;
        });

        var instance = new JsObject(Engine) { Prototype = registry };
        Engine.Global.DefineOwnProperty("customElements",
            new global::Jint.Runtime.Descriptors.PropertyDescriptor(instance, writable: true, enumerable: true, configurable: true));
    }

    private JsValue Helper(string name, params JsValue[] arguments) =>
        Engine.Call(_customElementHelpers!.Get(name), _customElementHelpers, arguments);

    /// <summary>customElements.define (HTML 4.13.4, "element definition").</summary>
    private JsValue Define(JsValue[] args)
    {
        var name = Text(args, 0, "define");
        if (args.Length < 2 || args[1] is not ObjectInstance constructor || !Helper("isConstructor", constructor).AsBoolean())
        {
            throw TypeError("Failed to execute 'define': parameter 2 is not a constructor.");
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
        var extends = args.Length > 2 && args[2] is ObjectInstance options && options.Get("extends") is { } value && !value.IsUndefined()
            ? TypeConverter.ToString(value)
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
            if (constructor.Get("prototype") is not ObjectInstance prototype)
            {
                throw TypeError("Failed to execute 'define': the constructor's prototype is not an object.");
            }

            var callbacks = new Dictionary<string, JsValue>(StringComparer.Ordinal);
            foreach (var callbackName in new[] { "connectedCallback", "disconnectedCallback", "adoptedCallback", "attributeChangedCallback" })
            {
                var callback = prototype.Get(callbackName);
                if (!callback.IsUndefined() && !Helper("isCallable", callback).AsBoolean())
                {
                    throw TypeError($"Failed to execute 'define': the '{callbackName}' property of the prototype is not a function.");
                }

                callbacks[callbackName] = callback;
            }

            var observed = new HashSet<string>(StringComparer.Ordinal);
            if (!callbacks["attributeChangedCallback"].IsUndefined())
            {
                var list = (ObjectInstance)Helper("strings", constructor.Get("observedAttributes"));
                var length = (int)TypeConverter.ToNumber(list.Get("length"));
                for (var i = 0; i < length; i++)
                {
                    observed.Add(TypeConverter.ToString(list.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
                }
            }

            // disabledFeatures, formAssociated and the form callbacks (HTML 4.13.4, element definition steps 14.6 to 14.11, #1307).
            var disabledFeatures = new HashSet<string>(StringComparer.Ordinal);
            var features = (ObjectInstance)Helper("strings", constructor.Get("disabledFeatures"));
            var featureCount = (int)TypeConverter.ToNumber(features.Get("length"));
            for (var i = 0; i < featureCount; i++)
            {
                disabledFeatures.Add(TypeConverter.ToString(features.Get(i.ToString(System.Globalization.CultureInfo.InvariantCulture))));
            }

            var formAssociated = TypeConverter.ToBoolean(constructor.Get("formAssociated"));
            if (formAssociated)
            {
                foreach (var callbackName in new[] { "formAssociatedCallback", "formResetCallback", "formDisabledCallback", "formStateRestoreCallback" })
                {
                    var callback = prototype.Get(callbackName);
                    if (!callback.IsUndefined() && !Helper("isCallable", callback).AsBoolean())
                    {
                        throw TypeError($"Failed to execute 'define': the '{callbackName}' property of the prototype is not a function.");
                    }

                    callbacks[callbackName] = callback;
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
                FormAssociatedCallback = callbacks.GetValueOrDefault("formAssociatedCallback", JsValue.Undefined),
                FormResetCallback = callbacks.GetValueOrDefault("formResetCallback", JsValue.Undefined),
                FormDisabledCallback = callbacks.GetValueOrDefault("formDisabledCallback", JsValue.Undefined),
                FormStateRestoreCallback = callbacks.GetValueOrDefault("formStateRestoreCallback", JsValue.Undefined),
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
                Enqueue(element, new Reaction(definition, JsValue.Undefined, []));
            }
        }

        if (_whenDefined.Remove(name, out var pending))
        {
            Engine.Call(pending.Resolve, JsValue.Undefined, [constructor]);
        }

        return JsValue.Undefined;
    }

    /// <summary>
    /// The HTML element constructors (HTML 3.2.3, "[HTMLConstructor]"): <c>new.target</c> must be a defined custom element's
    /// constructor. Constructs a new element, or hands out the element being upgraded.
    /// </summary>
    /// <param name="localNames">The local names of the interface; null for HTMLElement (autonomous custom elements).</param>
    private ObjectInstance ConstructHtmlElement(ObjectInstance newTarget, string[]? localNames)
    {
        if (!_definitionsByConstructor.TryGetValue(newTarget, out var definition))
        {
            throw TypeError("Illegal constructor");
        }

        if (definition.IsAutonomous ? localNames is not null : localNames is null || Array.IndexOf(localNames, definition.LocalName) < 0)
        {
            throw TypeError("Illegal constructor");
        }

        var prototype = newTarget.Get("prototype") as ObjectInstance ?? _prototypes["HTMLElement"];
        if (definition.ConstructionStack.Count == 0)
        {
            var created = Document.CreateElement(definition.LocalName);
            created.CustomElementDefinition = definition;
            created.CustomElementState = CustomElementState.Custom;
            TrackFormAssociated(created, definition);
            var wrapper = new NodeWrapper(this, created, prototype);
            created.ScriptWrapper = wrapper;
            return wrapper;
        }

        var element = definition.ConstructionStack[^1]
            ?? throw TypeError("Failed to construct 'HTMLElement': this instance is already constructed");
        var upgraded = (NodeWrapper)Wrap(element);
        upgraded.SetInterfacePrototype(prototype);
        definition.ConstructionStack[^1] = null;
        return upgraded;
    }

    /// <summary>
    /// The end of createElement and createElementNS: a defined autonomous custom element is constructed synchronously (an
    /// exception is reported and leaves a failed element), a customized built-in one is upgraded, another one keeps its is value.
    /// </summary>
    private JsValue CreateElement(Element element, string? isValue)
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
                var result = Engine.Construct(definition.Constructor, []);
                if (result is not NodeWrapper { Node: Element constructed } wrapper || wrapper.Bindings != this)
                {
                    throw TypeError("Failed to execute 'createElement': the result must implement HTMLElement");
                }

                if (constructed.Attributes.Count > 0 || constructed.HasChildNodes || constructed.ParentNode is not null
                    || constructed.NodeDocument != element.NodeDocument || constructed.LocalName != element.LocalName)
                {
                    throw DomError("NotSupportedError", "Failed to execute 'createElement': the result must not have attributes, children or a parent");
                }

                return result;
            }
            catch (JavaScriptException exception)
            {
                // HTML "create an element", step 6.1.3: the result is an HTMLUnknownElement in the failed state.
                _reportUncaught(exception);
                element.CustomElementState = CustomElementState.Failed;
                var failed = (NodeWrapper)Wrap(element);
                failed.SetInterfacePrototype(_prototypes["HTMLUnknownElement"]);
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
            catch (JavaScriptException exception)
            {
                _reportUncaught(exception);
            }
        }

        return Wrap(element);
    }

    /// <summary>The is member of createElement's options (a string as options is ignored).</summary>
    private static string? IsOption(JsValue[] args, int index) =>
        args.Length > index && args[index] is ObjectInstance options && options.Get("is") is { } value && !value.IsUndefined()
            ? TypeConverter.ToString(value)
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
            Enqueue(element, new Reaction(definition, JsValue.Undefined, []));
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
        if (!definition.AttributeChangedCallback.IsUndefined())
        {
            foreach (var attribute in element.Attributes)
            {
                if (definition.ObservedAttributes.Contains(attribute.LocalName))
                {
                    Enqueue(element, new Reaction(null, definition.AttributeChangedCallback,
                        [attribute.LocalName, JsValue.Null, attribute.Value, Str(attribute.NamespaceUri)]));
                }
            }
        }

        if (element.IsConnected && !definition.ConnectedCallback.IsUndefined())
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
            var result = Engine.Construct(definition.Constructor, []);
            if (!ReferenceEquals(result, Wrap(element)))
            {
                throw TypeError("Failed to upgrade the custom element: its constructor did not return the element");
            }
        }
        catch (JavaScriptException)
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
    private JsValue WithReactions(Func<JsValue> body)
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
            _backupMicrotask = _queueMicrotask(_processBackupQueue!);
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

                try
                {
                    if (reaction.Upgrade is { } definition)
                    {
                        Upgrade(element, definition);
                    }
                    else
                    {
                        Engine.Call(reaction.Callback, Wrap(element), reaction.Arguments);
                    }
                }
                catch (JavaScriptException exception)
                {
                    _reportUncaught(exception);
                }
            }
        }
    }

    private void EnqueueCallback(Element element, Func<CustomElementDefinition, JsValue> callback, params JsValue[] arguments)
    {
        if (element.CustomElementDefinition is CustomElementDefinition definition && callback(definition) is { } function
            && !function.IsUndefined())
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
            EnqueueCallback(element, d => d.AttributeChangedCallback, localName, Str(oldValue), Str(newValue), Str(namespaceUri));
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
