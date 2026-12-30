using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// EventTarget and Event (DOM standard 2.2, 2.7): thin rows over the DOM's own listener list and dispatch
/// (<see cref="EventTarget.DispatchEvent"/>); a script callback is an <see cref="IEventListener"/> of this realm.
/// </summary>
internal sealed partial class DomBindings
{
    // One listener per callback object and realm: adding the same function twice is the same listener.
    private readonly ConditionalWeakTable<JsObject, ScriptListener> _listeners = new();

    private InterfaceDefinition EventTargetInterface() => new("EventTarget", null, 0, _ => new EventTarget(),
    [
        new OperationMember("addEventListener", 2, (self, args) => Guard(() =>
        {
            var target = This<EventTarget>(self);
            WebIdl.Require(args, 2, "EventTarget", "addEventListener");
            var type = WebIdl.DomString(args[0]);
            var callback = WebIdl.CallbackInterface(args[1], "EventTarget", "addEventListener", 2);
            var options = WebIdl.Arg(args, 2);
            var listenerOptions = options is JsObject dictionary
                ? new EventListenerOptions(
                    WebIdl.Boolean(WebIdl.Member(dictionary, "capture")),
                    WebIdl.Boolean(WebIdl.Member(dictionary, "once")),
                    WebIdl.Boolean(WebIdl.Member(dictionary, "passive")),
                    SignalOf(WebIdl.Member(dictionary, "signal")))
                : new EventListenerOptions(WebIdl.Boolean(options));
            target.AddEventListener(type, callback is null ? null : ListenerOf(callback), listenerOptions);
            return Undefined.Value;
        })),
        new OperationMember("removeEventListener", 2, (self, args) => Guard(() =>
        {
            var target = This<EventTarget>(self);
            WebIdl.Require(args, 2, "EventTarget", "removeEventListener");
            var type = WebIdl.DomString(args[0]);
            var callback = WebIdl.CallbackInterface(args[1], "EventTarget", "removeEventListener", 2);
            var options = WebIdl.Arg(args, 2);
            var capture = options is JsObject dictionary ? WebIdl.Boolean(WebIdl.Member(dictionary, "capture")) : WebIdl.Boolean(options);
            if (callback is not null && _listeners.TryGetValue(callback, out var listener))
            {
                target.RemoveEventListener(type, listener, capture);
            }

            return Undefined.Value;
        })),
        new OperationMember("dispatchEvent", 1, (self, args) => Guard(() =>
        {
            var target = This<EventTarget>(self);
            WebIdl.Require(args, 1, "EventTarget", "dispatchEvent");
            // An event of another realm of this engine is the same DOM event (a same-origin frame's, #1582): the realms share one heap.
            if (args[0] is not HostObject { Target: Event @event })
            {
                throw Operations.TypeError("Failed to execute 'dispatchEvent' on 'EventTarget': parameter 1 is not of type 'Event'.");
            }

            // An event a script dispatches is never trusted (DOM standard 2.9, dispatchEvent step 2), after the checks of step 1:
            // a running or uninitialized event stays as it is and the DOM's dispatch throws the InvalidStateError.
            if (!@event.Dispatching && @event.Initialized)
            {
                @event.IsTrusted = false;
            }

            return target.DispatchEvent(@event);
        })),
    ]);

    /// <summary>The signal member of AddEventListenerOptions: an AbortSignal of this realm, or none when undefined.</summary>
    private AbortSignal? SignalOf(object value) => value switch
    {
        Undefined => null,
        HostObject { Target: AbortSignal signal } wrapper when wrapper.Bindings == this => signal,
        _ => throw Operations.TypeError("Failed to read the 'signal' property: it is not of type 'AbortSignal'."),
    };

    private InterfaceDefinition EventInterface() => new("Event", null, 1, args =>
    {
        WebIdl.RequireConstruct(args, 1, "Event");
        var type = WebIdl.DomString(args[0]);
        var init = WebIdl.Dictionary(WebIdl.Arg(args, 1), "Event", "constructor", "EventInit");
        return new Event(type)
        {
            Bubbles = WebIdl.Boolean(WebIdl.Member(init, "bubbles")),
            Cancelable = WebIdl.Boolean(WebIdl.Member(init, "cancelable")),
            Composed = WebIdl.Boolean(WebIdl.Member(init, "composed")),
        };
    },
    [
        new AttributeMember("type", self => This<Event>(self).Type),
        new AttributeMember("target", self => Wrap(This<Event>(self).Target)),
        new AttributeMember("srcElement", self => Wrap(This<Event>(self).Target)),
        new AttributeMember("currentTarget", self => Wrap(This<Event>(self).CurrentTarget)),
        new AttributeMember("eventPhase", self => (double)This<Event>(self).EventPhase),
        new AttributeMember("bubbles", self => This<Event>(self).Bubbles),
        new AttributeMember("cancelable", self => This<Event>(self).Cancelable),
        new AttributeMember("defaultPrevented", self => This<Event>(self).DefaultPrevented),
        new AttributeMember("composed", self => This<Event>(self).Composed),
        new AttributeMember("isTrusted", self => This<Event>(self).IsTrusted),
        new AttributeMember("timeStamp", self => This<Event>(self).TimeStamp),
        new AttributeMember("cancelBubble", self => This<Event>(self).PropagationStopped, (self, value) =>
        {
            var @event = This<Event>(self);
            if (WebIdl.Boolean(value))
            {
                @event.StopPropagation();
            }
        }),
        new AttributeMember("returnValue", self => !This<Event>(self).DefaultPrevented, (self, value) =>
        {
            var @event = This<Event>(self);
            if (!WebIdl.Boolean(value))
            {
                @event.PreventDefault();
            }
        }),
        new OperationMember("composedPath", 0, (self, _) =>
        {
            var path = This<Event>(self).ComposedPath();
            var array = new JsArray(Realm.ArrayPrototype);
            array.Items.AddRange(path.Select(Wrap));
            return array;
        }),
        new OperationMember("stopPropagation", 0, (self, _) =>
        {
            This<Event>(self).StopPropagation();
            return Undefined.Value;
        }),
        new OperationMember("stopImmediatePropagation", 0, (self, _) =>
        {
            This<Event>(self).StopImmediatePropagation();
            return Undefined.Value;
        }),
        new OperationMember("preventDefault", 0, (self, _) =>
        {
            This<Event>(self).PreventDefault();
            return Undefined.Value;
        }),
        new OperationMember("initEvent", 1, (self, args) =>
        {
            var @event = This<Event>(self);
            WebIdl.Require(args, 1, "Event", "initEvent");
            @event.InitEvent(WebIdl.DomString(args[0]), WebIdl.Boolean(WebIdl.Arg(args, 1)), WebIdl.Boolean(WebIdl.Arg(args, 2)));
            return Undefined.Value;
        }),
        new ConstantMember("NONE", 0),
        new ConstantMember("CAPTURING_PHASE", 1),
        new ConstantMember("AT_TARGET", 2),
        new ConstantMember("BUBBLING_PHASE", 3),
    ]);

    /// <summary>
    /// document.createEvent (DOM standard 4.5): an uninitialized event of the interface the legacy name (ASCII case-insensitive)
    /// stands for, of the interfaces this engine has, as Jint's; any other name throws NotSupportedError. initEvent initializes it.
    /// </summary>
    private Event CreateEvent(string name) => new string([.. name.Select(c => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c)]) switch
    {
        "event" or "events" or "htmlevents" or "svgevents" => new Event(string.Empty) { Initialized = false },
        "customevent" => new CustomEvent(string.Empty) { Initialized = false },
        "uievent" or "uievents" => new UIEvent(string.Empty) { Initialized = false },
        "mouseevent" or "mouseevents" => new MouseEvent(string.Empty) { Initialized = false },
        "keyboardevent" => new KeyboardEvent(string.Empty) { Initialized = false },
        "focusevent" => new FocusEvent(string.Empty) { Initialized = false },
        "compositionevent" => new CompositionEvent(string.Empty) { Initialized = false },
        "dragevent" => new DragEvent(string.Empty) { Initialized = false },
        "hashchangeevent" => new HashChangeEvent(string.Empty) { Initialized = false },
        "beforeunloadevent" => new BeforeUnloadEvent(string.Empty) { Initialized = false },
        _ => throw new DomException("NotSupportedError",
            $"Failed to execute 'createEvent' on 'Document': The provided event type ('{name}') is invalid."),
    };

    private ScriptListener ListenerOf(JsObject callback) => _listeners.GetValue(callback, key => new ScriptListener(this, key));

    /// <summary>
    /// A script callback as the DOM's event listener (WebIDL "call a user object's operation"): a function is called with the
    /// current target as this, an object's handleEvent with the object as this. What it throws is reported, never passed to
    /// the dispatch (contracts.md 9.102 "callbacks").
    /// </summary>
    private sealed class ScriptListener(DomBindings bindings, JsObject callback) : IEventListener
    {
        public void HandleEvent(Event @event) => bindings.Realm.RunCallback(() =>
        {
            var argument = bindings.Wrap(@event);
            if (callback is JsFunction function)
            {
                return function.Call(bindings.Wrap(@event.CurrentTarget), [argument]);
            }

            return Operations.Get(callback, "handleEvent") is JsFunction handleEvent
                ? handleEvent.Call(callback, [argument])
                : throw Operations.TypeError("The provided callback is not a function and has no handleEvent method.");
        });
    }
}
