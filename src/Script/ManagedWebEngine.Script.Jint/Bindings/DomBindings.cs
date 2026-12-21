using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// The DOM bindings of one realm: the interface objects and prototypes (hand-written, thin methods over the own DOM),
/// <c>document</c>, and the one wrapper per node (stored in <see cref="Node.ScriptWrapper"/>). A <see cref="DomException"/>
/// of the DOM becomes a JS <c>DOMException</c> with the same name. The interface members live in the partial files per
/// interface group; everything runs on the engine thread, so nothing here locks.
/// </summary>
internal sealed partial class DomBindings : ICustomElementReactions
{
    private readonly Dictionary<string, ObjectInstance> _prototypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ObjectInstance> _htmlPrototypeByLocalName = new(StringComparer.Ordinal);
    private readonly JsValue _domExceptionConstructor;
    private readonly JsValue _constructorFactory;
    private readonly Func<JsValue, JsValue, JsValue[], JsValue> _callListener;

    /// <summary>
    /// The URL of the script running now, kept by the realm (for a listener, the script that added it); null if unknown. A listener
    /// notes it when it is added, so the host learns which script a long task ran (#1326).
    /// </summary>
    internal string? ScriptUrl { get; set; }

    /// <param name="callListener">
    /// Calls an event listener's function with its this value and arguments under the realm's limits; reports what it throws
    /// and returns undefined then.
    /// </param>
    /// <param name="reportUncaught">Reports an exception of a mutation observer's callback to the console.</param>
    /// <param name="queueMicrotask">Hands a function to the host as a microtask and returns its number (see <see cref="Entering"/>).</param>
    public DomBindings(Engine engine, IScriptHost host, Document document, Func<JsValue, JsValue, JsValue[], JsValue> callListener,
        Action<JavaScriptException> reportUncaught, Func<JsValue, long> queueMicrotask, bool worker = false)
    {
        Engine = engine;
        Host = host;
        Document = document;
        _callListener = callListener;
        _reportUncaught = reportUncaught;
        _queueMicrotask = queueMicrotask;
        _domExceptionConstructor = engine.Evaluate(Engine.PrepareScript(DomExceptionSource, SourceUrl));
        _constructorFactory = engine.Evaluate(Engine.PrepareScript(ConstructorFactorySource, SourceUrl));
        Window = document.DefaultView ??= new EventTarget();

        if (worker)
        {
            // A dedicated worker's global scope (#1197): the event interfaces only, the global object is the event target.
            DefineEvents("DedicatedWorkerGlobalScope");
            DefineWorkerNavigator();
            return;
        }

        DefineEvents("Window");
        DefineNode();
        DefineDocument();
        DefineCharacterData();
        DefineElement();
        DefineHtmlElements();
        DefineShadowDom();
        DefineCssom();
        DefineCollections();
        DefineForms();
        DefineMutationObserver();
        DefineCustomElements();
        DefineElementInternals();
        DefineRanges();

        DefineEventHandlers();
        DefineWindow();
        engine.SetValue("document", Wrap(document));
        document.CustomElementReactions = this;
    }

    /// <summary>The script URL of the bindings' own JS parts (DOMException, collection iteration); never a page position.</summary>
    public const string SourceUrl = "managedwebengine:dom-bindings";

    public Engine Engine { get; }

    public IScriptHost Host { get; }

    public Document Document { get; }

    /// <summary>
    /// The script object of a window in this realm (#1324), given by the messaging bindings, which keep the WindowProxy objects:
    /// iframe.contentWindow and window[i]. Null until they are there.
    /// </summary>
    public Func<IScriptWindow?, JsValue> WindowObject { get; set; } = _ => JsValue.Null;

    /// <summary>The realm of a document's bindings (#1325): a frame's document and window are reached through it. Null in a worker.</summary>
    public JintRealm? Realm { get; set; }

    /// <summary>The network bindings, whose DataTransfer stands for a clipboard event's data (#1423).</summary>
    public NetworkBindings? DataTransfers { get; set; }

    // The wrappers of nodes, events and targets whose single slot another realm's wrapper holds (#1325): a page's script reaching
    // into its same-origin frame, or a frame into its parent. Each realm keeps its own wrapper (and its expandos) this way.
    private readonly ConditionalWeakTable<object, ObjectInstance> _foreignWrappers = new();

    /// <summary>
    /// The script host that answers for <paramref name="node"/>'s layout and style: the host of the realm of the node's document,
    /// so a frame's node is measured in the frame's own layout and viewport (#1325); this realm's host otherwise.
    /// </summary>
    public IScriptHost HostOf(Node node) => JintRealm.HostOf(node) ?? Host;

    private ElementLayout? LayoutOf(Element element) => HostOf(element).GetElementLayout(element);

    /// <summary>
    /// The wrapper of a DOM object in this realm: the one in its slot when it is this realm's, or this realm's own one beside
    /// the slot when another realm's wrapper holds it; <paramref name="create"/> makes a new one, kept in the free slot.
    /// </summary>
    private T Wrapper<T>(object domObject, object? slot, Action<T> setSlot, Func<T> create)
        where T : ObjectInstance
    {
        if (slot is null)
        {
            var created = create();
            setSlot(created);
            return created;
        }

        return (T)_foreignWrappers.GetValue(domObject, _ => create());
    }

    /// <summary>The script object of <paramref name="node"/>: the same object for the same node, null for null.</summary>
    public JsValue Wrap(Node? node)
    {
        if (node is null)
        {
            return JsValue.Null;
        }

        if (node.ScriptWrapper is NodeWrapper existing && existing.Bindings == this)
        {
            return existing;
        }

        return Wrapper(node, node.ScriptWrapper, wrapper => node.ScriptWrapper = wrapper, () => new NodeWrapper(this, node, PrototypeOf(node)));
    }

    /// <summary>The interface prototype a node's wrapper gets; for HTML elements chosen by local name, as the DOM has no subclasses.</summary>
    private ObjectInstance PrototypeOf(Node node) => node switch
    {
        Element { IsHtml: true } element => _htmlPrototypeByLocalName.GetValueOrDefault(element.LocalName) ?? _prototypes["HTMLElement"],
        Element { NamespaceUri: Namespaces.Svg } element => element.LocalName switch
        {
            "svg" => _prototypes["SVGSVGElement"],
            "a" => _prototypes["SVGAElement"],
            _ => _prototypes["SVGElement"],
        },
        Element => _prototypes["Element"],
        CDataSection => _prototypes["CDATASection"],
        Dom.Text => _prototypes["Text"],
        Comment => _prototypes["Comment"],
        ProcessingInstruction => _prototypes["ProcessingInstruction"],
        DocumentType => _prototypes["DocumentType"],
        ShadowRoot => _prototypes["ShadowRoot"],
        DocumentFragment => _prototypes["DocumentFragment"],
        Document document => string.Equals(document.ContentType, "text/html", StringComparison.Ordinal)
            ? _prototypes["HTMLDocument"]
            : _prototypes["Document"],
        _ => _prototypes["Node"],
    };

    /// <summary>
    /// Defines an interface: a constructor on the global object that throws "Illegal constructor" (so <c>instanceof</c>
    /// works), and its prototype inheriting from <paramref name="parent"/> (Object.prototype if null). Returns the prototype.
    /// </summary>
    /// <param name="construct">
    /// For an interface with a constructor: creates the object from the prototype <c>new.target</c> names and the arguments.
    /// </param>
    /// <param name="constructHtml">
    /// For an HTML element interface: the HTML element constructor of custom elements (<c>super()</c> of a class that extends
    /// it), given <c>new.target</c>.
    /// </param>
    private ObjectInstance Interface(string name, string? parent, Func<ObjectInstance, JsValue[], ObjectInstance>? construct = null,
        Func<ObjectInstance, ObjectInstance>? constructHtml = null)
    {
        var prototype = new JsObject(Engine);
        prototype.Prototype = parent is null ? Engine.Intrinsics.Object.PrototypeObject : _prototypes[parent];
        var constructor = construct is null && constructHtml is null
            ? new ClrFunction(Engine, name, (_, _) => throw TypeError("Illegal constructor"))
            : (ObjectInstance)Engine.Call(_constructorFactory, JsValue.Undefined, [new JsString(name),
                new ClrFunction(Engine, name, (_, args) => Guard(() =>
                {
                    if (constructHtml is not null)
                    {
                        return args.Length > 0 && args[0] is ObjectInstance htmlTarget
                            ? constructHtml(htmlTarget)
                            : throw TypeError("Illegal constructor");
                    }

                    var target = args.Length > 0 && args[0] is ObjectInstance newTarget && newTarget.Get("prototype") is ObjectInstance own
                        ? own
                        : prototype;
                    return construct!(target, args.Length > 1 ? args[1..] : []);
                }))]);
        constructor.DefineOwnProperty("prototype", new PropertyDescriptor(prototype, writable: false, enumerable: false, configurable: false));
        if (parent is not null && Engine.GetValue(parent) is ObjectInstance parentConstructor)
        {
            constructor.Prototype = parentConstructor;
        }

        prototype.DefineOwnProperty("constructor", new PropertyDescriptor(constructor, writable: true, enumerable: false, configurable: true));
        prototype.DefineOwnProperty(((ObjectInstance)Engine.GetValue("Symbol")).Get("toStringTag"),
            new PropertyDescriptor(name, writable: false, enumerable: false, configurable: true));
        Engine.Global.DefineOwnProperty(name, new PropertyDescriptor(constructor, writable: true, enumerable: false, configurable: true));
        _prototypes[name] = prototype;
        return prototype;
    }

    private void Method(ObjectInstance target, string name, int length, Func<JsValue, JsValue[], JsValue> body) =>
        target.DefineOwnProperty(name, new PropertyDescriptor(
            new ClrFunction(Engine, name, (thisObject, args) => Guard(() => body(thisObject, args)), length),
            writable: true, enumerable: true, configurable: true));

    private void Accessor(ObjectInstance target, string name, Func<JsValue, JsValue> getter, Action<JsValue, JsValue>? setter = null)
    {
        var get = new ClrFunction(Engine, "get " + name, (thisObject, _) => Guard(() => getter(thisObject)));
        var set = setter is null
            ? null
            : new ClrFunction(Engine, "set " + name, (thisObject, args) => Guard(() =>
            {
                setter(thisObject, args.Length > 0 ? args[0] : JsValue.Undefined);
                return JsValue.Undefined;
            }), 1);
        target.DefineOwnProperty(name, new GetSetPropertyDescriptor(get, set, enumerable: true, configurable: true));
    }

    private void Constant(ObjectInstance target, string name, int value) =>
        target.DefineOwnProperty(name, new PropertyDescriptor(value, writable: false, enumerable: true, configurable: false));

    /// <summary>Runs a binding body; a <see cref="DomException"/> of the DOM or the script host becomes a JS DOMException.</summary>
    private JsValue Guard(Func<JsValue> body) => _definitionsByName.Count == 0 ? GuardCore(body) : WithReactions(() => GuardCore(body));

    private JsValue GuardCore(Func<JsValue> body)
    {
        try
        {
            return body();
        }
        catch (DomException exception)
        {
            throw DomError(exception.Name, exception.Message);
        }
    }

    public JavaScriptException DomError(string name, string message) =>
        new(Engine.Construct(_domExceptionConstructor, message, name));

    private JavaScriptException TypeError(string message) => new(Engine.Intrinsics.TypeError, message);

    private T This<T>(JsValue thisObject)
        where T : Node =>
        thisObject is NodeWrapper wrapper && wrapper.Bindings == this && wrapper.Node is T node
            ? node
            : throw TypeError("Illegal invocation");

    private NodeWrapper ThisWrapper(JsValue thisObject) =>
        thisObject is NodeWrapper wrapper && wrapper.Bindings == this ? wrapper : throw TypeError("Illegal invocation");

    private Node ToNode(JsValue[] args, int index, string method) =>
        args.Length > index && args[index] is NodeWrapper wrapper && wrapper.Bindings == this
            ? wrapper.Node
            : throw TypeError($"Failed to execute '{method}': parameter {index + 1} is not of type 'Node'.");

    private Node? ToNullableNode(JsValue[] args, int index, string method) =>
        args.Length <= index || args[index].IsNull() || args[index].IsUndefined() ? null : ToNode(args, index, method);

    /// <summary>A required DOMString argument (WebIDL: a missing one is a TypeError).</summary>
    private string Text(JsValue[] args, int index, string method) =>
        args.Length > index
            ? TypeConverter.ToString(args[index])
            : throw TypeError($"Failed to execute '{method}': {index + 1} argument(s) required, but only {args.Length} present.");

    /// <summary>A DOMString with [LegacyNullToEmptyString] (textContent, nodeValue, data): null becomes the empty string.</summary>
    private static string NullToEmpty(JsValue value) => value.IsNull() ? string.Empty : TypeConverter.ToString(value);

    private static JsValue Str(string? value) => value is null ? JsValue.Null : new JsString(value);

    // A constructor function for an interface with a constructor: callable only with new, it hands new.target and the
    // arguments to the native part, whose object then replaces the constructed this.
    private const string ConstructorFactorySource = """
        (function (name, create) {
          return { [name]: function (...args) {
            if (new.target === undefined) {
              throw new TypeError(`Failed to construct '${name}': Please use the 'new' operator.`);
            }
            return create(new.target, ...args);
          } }[name];
        })
        """;

    private const string DomExceptionSource = """
        (function () {
          const codes = {
            IndexSizeError: 1, HierarchyRequestError: 3, WrongDocumentError: 4, InvalidCharacterError: 5,
            NoModificationAllowedError: 7, NotFoundError: 8, NotSupportedError: 9, InvalidStateError: 11, SyntaxError: 12,
            InvalidModificationError: 13, NamespaceError: 14, InvalidAccessError: 15, TypeMismatchError: 17,
            SecurityError: 18, NetworkError: 19, AbortError: 20, URLMismatchError: 21, QuotaExceededError: 22,
            TimeoutError: 23, InvalidNodeTypeError: 24, DataCloneError: 25
          };
          class DOMException extends Error {
            #name;
            constructor(message = '', name = 'Error') {
              super(String(message));
              this.#name = String(name);
            }
            get name() { return this.#name; }
            get code() { return codes[this.#name] || 0; }
          }
          const constants = {
            INDEX_SIZE_ERR: 1, DOMSTRING_SIZE_ERR: 2, HIERARCHY_REQUEST_ERR: 3, WRONG_DOCUMENT_ERR: 4,
            INVALID_CHARACTER_ERR: 5, NO_DATA_ALLOWED_ERR: 6, NO_MODIFICATION_ALLOWED_ERR: 7, NOT_FOUND_ERR: 8,
            NOT_SUPPORTED_ERR: 9, INUSE_ATTRIBUTE_ERR: 10, INVALID_STATE_ERR: 11, SYNTAX_ERR: 12,
            INVALID_MODIFICATION_ERR: 13, NAMESPACE_ERR: 14, INVALID_ACCESS_ERR: 15, VALIDATION_ERR: 16,
            TYPE_MISMATCH_ERR: 17, SECURITY_ERR: 18, NETWORK_ERR: 19, ABORT_ERR: 20, URL_MISMATCH_ERR: 21,
            QUOTA_EXCEEDED_ERR: 22, TIMEOUT_ERR: 23, INVALID_NODE_TYPE_ERR: 24, DATA_CLONE_ERR: 25
          };
          for (const key of Object.keys(constants)) {
            Object.defineProperty(DOMException, key, { value: constants[key], enumerable: true });
            Object.defineProperty(DOMException.prototype, key, { value: constants[key], enumerable: true });
          }
          Object.defineProperty(globalThis, 'DOMException', { value: DOMException, writable: true, configurable: true });
          return DOMException;
        })()
        """;
}
