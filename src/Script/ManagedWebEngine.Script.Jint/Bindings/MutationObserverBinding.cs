using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// MutationObserver and MutationRecord. The class itself is JS (constructible, the options dictionary with the defaults
/// and checks of <c>observe()</c>); its methods call the engine-side <see cref="Dom.MutationObserver"/> through a handle
/// in a private field. Delivery is the DOM standard's "notify mutation observers": one microtask through the host's
/// <see cref="IScriptHost.QueueMicrotask"/> for all observers with records, called in the order they were created. The
/// delivery never stalls: a callback stopped by a limit leaves the observers after it pending in a new microtask, and a
/// notify microtask the host dropped (Core drops all queued microtasks when they run past the time limit) is queued again
/// when the realm is next entered (<see cref="Entering"/>).
/// </summary>
internal sealed partial class DomBindings
{
    private readonly Action<JavaScriptException> _reportUncaught;
    private readonly Func<JsValue, long> _queueMicrotask;
    private readonly List<ObserverHandle> _pendingObservers = [];
    private ClrFunction? _notifyObservers;
    // The number of the queued notify microtask; 0 while none is queued.
    private long _notifyMicrotask;
    private long _lastObserverSequence;

    private void DefineMutationObserver()
    {
        var record = Interface("MutationRecord", null);
        Accessor(record, "type", t => ThisRecord(t).Record.Type);
        Accessor(record, "target", t => Wrap(ThisRecord(t).Record.Target));
        Accessor(record, "addedNodes", t =>
        {
            var wrapper = ThisRecord(t);
            return wrapper.AddedNodes ??= new NodeListWrapper(this, _prototypes["NodeList"], wrapper.Record.AddedNodes);
        });
        Accessor(record, "removedNodes", t =>
        {
            var wrapper = ThisRecord(t);
            return wrapper.RemovedNodes ??= new NodeListWrapper(this, _prototypes["NodeList"], wrapper.Record.RemovedNodes);
        });
        Accessor(record, "previousSibling", t => Wrap(ThisRecord(t).Record.PreviousSibling));
        Accessor(record, "nextSibling", t => Wrap(ThisRecord(t).Record.NextSibling));
        Accessor(record, "attributeName", t => Str(ThisRecord(t).Record.AttributeName));
        Accessor(record, "attributeNamespace", t => Str(ThisRecord(t).Record.AttributeNamespace));
        Accessor(record, "oldValue", t => Str(ThisRecord(t).Record.OldValue));

        _notifyObservers = new ClrFunction(Engine, "notifyMutationObservers", (_, _) =>
        {
            NotifyObservers();
            return JsValue.Undefined;
        });
        var create = new ClrFunction(Engine, "create", (_, args) => new ObserverHandle(this, args[0], args[1], ++_lastObserverSequence));
        var observe = new ClrFunction(Engine, "observe", (_, args) =>
        {
            var target = args[1] is NodeWrapper wrapper && wrapper.Bindings == this
                ? wrapper.Node
                : throw TypeError("Failed to execute 'observe' on 'MutationObserver': parameter 1 is not of type 'Node'.");
            List<string>? filter = null;
            if (args[8] is JsArray names)
            {
                filter = [];
                for (uint i = 0; i < names.Length; i++)
                {
                    filter.Add(TypeConverter.ToString(names.Get(i)));
                }
            }

            Handle(args[0]).Observer.Observe(target, new MutationObserverOptions(
                ChildList: args[2].AsBoolean(), Attributes: args[3].AsBoolean(), CharacterData: args[4].AsBoolean(), Subtree: args[5].AsBoolean(),
                AttributeOldValue: args[6].AsBoolean(), CharacterDataOldValue: args[7].AsBoolean(), AttributeFilter: filter));
            return JsValue.Undefined;
        });
        var disconnect = new ClrFunction(Engine, "disconnect", (_, args) =>
        {
            Handle(args[0]).Observer.Disconnect();
            return JsValue.Undefined;
        });
        var takeRecords = new ClrFunction(Engine, "takeRecords", (_, args) => Records(Handle(args[0]).Observer.TakeRecords()));

        var factory = Engine.Evaluate(Engine.PrepareScript(MutationObserverSource, SourceUrl));
        Engine.Invoke(factory, create, observe, disconnect, takeRecords);
    }

    /// <summary>The engine-side observer asks for a notify step: it joins the pending ones, and one microtask is queued for all.</summary>
    private void ObserverNeedsNotify(ObserverHandle handle)
    {
        _pendingObservers.Add(handle);
        QueueNotify();
    }

    private void QueueNotify()
    {
        if (_notifyMicrotask == 0)
        {
            _notifyMicrotask = _queueMicrotask(_notifyObservers!);
        }
    }

    /// <summary>
    /// The realm is about to run a script (<paramref name="microtask"/> 0, also a timer callback) or the microtask with that
    /// number. The host runs microtasks in the order they were queued, at a checkpoint after every script and callback, and
    /// drops them only all at once. So while the notify microtask is queued, only a microtask queued before it can run; anything
    /// else means the host dropped it, and the pending observers get a new one.
    /// </summary>
    public void Entering(long microtask)
    {
        CustomElementsEntering(microtask);
        if (_notifyMicrotask != 0 && (microtask == 0 || microtask > _notifyMicrotask))
        {
            _notifyMicrotask = 0;
            if (_pendingObservers.Count > 0)
            {
                QueueNotify();
            }
        }
    }

    /// <summary>
    /// "Notify mutation observers": the observers pending now, in creation order, each called with its records. An observer
    /// that gets records during this step (also one created in a callback) is notified in a microtask queued anew. A callback
    /// that throws is reported and does not stop the others; one stopped by a limit (time, statements, memory, recursion)
    /// ends this step, and the observers not called yet stay pending in a new microtask.
    /// </summary>
    private void NotifyObservers()
    {
        _notifyMicrotask = 0;
        var observers = _pendingObservers.OrderBy(handle => handle.Sequence).ToArray();
        _pendingObservers.Clear();
        var done = 0;
        try
        {
            while (done < observers.Length)
            {
                var handle = observers[done++];
                var records = handle.Observer.TakeRecordsForNotify();
                if (records.Count == 0)
                {
                    continue;
                }

                try
                {
                    Engine.Invoke(handle.Callback, handle.Script, [Records(records), handle.Script]);
                }
                catch (JavaScriptException exception)
                {
                    _reportUncaught(exception);
                }
            }
        }
        finally
        {
            if (done < observers.Length)
            {
                _pendingObservers.AddRange(observers[done..]);
                QueueNotify();
            }
        }
    }

    private JsArray Records(IReadOnlyList<MutationRecord> records)
    {
        var prototype = _prototypes["MutationRecord"];
        var items = new JsValue[records.Count];
        for (var i = 0; i < records.Count; i++)
        {
            items[i] = new MutationRecordWrapper(this, prototype, records[i]);
        }

        return new JsArray(Engine, items);
    }

    private ObserverHandle Handle(JsValue value) =>
        value is ObserverHandle handle && handle.Bindings == this ? handle : throw TypeError("Illegal invocation");

    private MutationRecordWrapper ThisRecord(JsValue thisObject) =>
        thisObject is MutationRecordWrapper wrapper && wrapper.Bindings == this ? wrapper : throw TypeError("Illegal invocation");

    /// <summary>The engine-side observer of one script MutationObserver, its callback and its place in creation order.</summary>
    private sealed class ObserverHandle : ObjectInstance
    {
        public ObserverHandle(DomBindings bindings, JsValue script, JsValue callback, long sequence) : base(bindings.Engine)
        {
            Bindings = bindings;
            Script = script;
            Callback = callback;
            Sequence = sequence;
            Observer = new Dom.MutationObserver(_ => bindings.ObserverNeedsNotify(this));
        }

        public DomBindings Bindings { get; }

        public JsValue Script { get; }

        public JsValue Callback { get; }

        public long Sequence { get; }

        public Dom.MutationObserver Observer { get; }
    }

    private const string MutationObserverSource = """
        (function (create, observe, disconnect, takeRecords) {
          class MutationObserver {
            #handle;
            constructor(callback) {
              if (typeof callback !== 'function') {
                throw new TypeError("Failed to construct 'MutationObserver': parameter 1 is not of type 'Function'.");
              }
              this.#handle = create(this, callback);
            }
            observe(target, options) {
              const handle = this.#handle;
              if (arguments.length < 1) {
                throw new TypeError("Failed to execute 'observe' on 'MutationObserver': 1 argument required, but only 0 present.");
              }
              const init = options ?? {};
              if (typeof init !== 'object' && typeof init !== 'function') {
                throw new TypeError("Failed to execute 'observe' on 'MutationObserver': parameter 2 is not of type 'MutationObserverInit'.");
              }
              const attributeFilter = init.attributeFilter === undefined ? undefined : Array.from(init.attributeFilter, String);
              const attributeOldValue = init.attributeOldValue;
              let attributes = init.attributes;
              let characterData = init.characterData;
              const characterDataOldValue = init.characterDataOldValue;
              const childList = !!init.childList;
              const subtree = !!init.subtree;
              if ((attributeOldValue !== undefined || attributeFilter !== undefined) && attributes === undefined) {
                attributes = true;
              }
              if (characterDataOldValue !== undefined && characterData === undefined) {
                characterData = true;
              }
              const fail = message => { throw new TypeError("Failed to execute 'observe' on 'MutationObserver': " + message); };
              if (!childList && !attributes && !characterData) {
                fail("The options object must set at least one of 'attributes', 'characterData', or 'childList' to true.");
              }
              if (attributeOldValue && !attributes) {
                fail("The options object may only set 'attributeOldValue' to true when 'attributes' is true or not present.");
              }
              if (attributeFilter !== undefined && !attributes) {
                fail("The options object may only set 'attributeFilter' when 'attributes' is true or not present.");
              }
              if (characterDataOldValue && !characterData) {
                fail("The options object may only set 'characterDataOldValue' to true when 'characterData' is true or not present.");
              }
              observe(handle, target, childList, !!attributes, !!characterData, subtree, !!attributeOldValue, !!characterDataOldValue,
                attributeFilter ?? null);
            }
            disconnect() { disconnect(this.#handle); }
            takeRecords() { return takeRecords(this.#handle); }
          }
          Object.defineProperty(MutationObserver.prototype, Symbol.toStringTag, { value: 'MutationObserver', configurable: true });
          Object.defineProperty(globalThis, 'MutationObserver', { value: MutationObserver, writable: true, configurable: true });
        })
        """;
}

/// <summary>The script object of one mutation record; its node lists are created once ([SameObject]).</summary>
internal sealed class MutationRecordWrapper : ObjectInstance
{
    public MutationRecordWrapper(DomBindings bindings, ObjectInstance prototype, MutationRecord record) : base(bindings.Engine)
    {
        Bindings = bindings;
        Record = record;
        Prototype = prototype;
    }

    public DomBindings Bindings { get; }

    public MutationRecord Record { get; }

    public NodeListWrapper? AddedNodes { get; set; }

    public NodeListWrapper? RemovedNodes { get; set; }
}
