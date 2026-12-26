using System.Runtime.CompilerServices;
using Jint;
using Jint.Native;
using Jint.Native.Function;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Descriptors.Specialized;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// EventTarget, the event interfaces (Event, CustomEvent, UIEvent, MouseEvent, PointerEvent, WheelEvent, KeyboardEvent,
/// FocusEvent, InputEvent, CompositionEvent), AbortController and AbortSignal for the listeners' signal, the window as an event target, and
/// the event handlers: the <c>on*</c> properties and content attributes (HTML 8.1.8). The DOM dispatches; a listener's
/// script function is wrapped once in a <see cref="ScriptListener"/>, so adding the same function twice is one listener.
/// </summary>
internal sealed partial class DomBindings
{
    /// <summary>The event handlers of the engine's events and the common ones of GlobalEventHandlers.</summary>
    private static readonly string[] HandlerEvents =
    [
        "abort", "auxclick", "beforeinput", "beforetoggle", "beforeunload", "blur", "cancel", "change", "click", "close", "contextmenu", "copy", "cut", "dblclick", "drag", "dragend", "dragenter", "dragleave", "dragover", "dragstart", "drop",
        "error", "focus", "input", "invalid",
        "keydown", "keypress", "keyup", "load", "mousedown", "mouseenter", "mouseleave", "mousemove", "mouseout", "mouseover",
        "mouseup", "paste", "pointercancel", "pointerdown", "pointerenter", "pointerleave", "pointermove", "pointerout", "pointerover",
        "pointerup", "reset", "resize", "scroll", "scrollend", "selectionchange", "selectstart", "submit", "wheel",
    ];

    /// <summary>The handlers of body (and frameset) that are the window's (HTML "window-reflecting body element event handler set").</summary>
    private static readonly HashSet<string> WindowReflecting = new(StringComparer.Ordinal) { "beforeunload", "blur", "error", "focus", "load", "resize", "scroll" };

    /// <summary>The handlers only the window (and body) has (HTML WindowEventHandlers), not every element and the document.</summary>
    private static readonly HashSet<string> WindowOnly = new(StringComparer.Ordinal) { "beforeunload" };

    private static readonly HashSet<string> HandlerEventSet = new(HandlerEvents, StringComparer.Ordinal);

    private readonly ConditionalWeakTable<ObjectInstance, ScriptListener> _listeners = new();
    private readonly ConditionalWeakTable<EventTarget, Dictionary<string, EventHandler>> _handlers = new();
    private JsValue? _arrayBufferOf;

    /// <summary>The window of the realm's document: the global object stands for it in script.</summary>
    public EventTarget Window { get; }

    /// <summary>The script object of an event target: the node's wrapper, the global object for the window.</summary>
    public JsValue WrapTarget(EventTarget? target) => target switch
    {
        null => JsValue.Null,
        Node node => Wrap(node),
        _ when target == Window => Engine.Global,
        _ when target.ScriptWrapper is TargetWrapper existing && existing.Bindings == this => existing,
        _ when Realm is { } realm && JintRealm.RealmOfWindow(target) is { } owner => realm.WindowOf(owner),
        _ => Wrapper(target, target.ScriptWrapper, wrapper => target.ScriptWrapper = wrapper,
            () => new TargetWrapper(this, target, _prototypes[target switch
            {
                AbortSignal => "AbortSignal",
                PictureInPictureWindow when _prototypes.ContainsKey("PictureInPictureWindow") => "PictureInPictureWindow",
                _ => "EventTarget",
            }])),
    };

    /// <summary>The script object of an event: the same object for the same event.</summary>
    public JsValue WrapEvent(Event @event)
    {
        if (@event.ScriptWrapper is EventWrapper existing && existing.Bindings == this)
        {
            return existing;
        }

        var name = @event switch
        {
            PointerEvent => "PointerEvent",
            WheelEvent => "WheelEvent",
            DragEvent => "DragEvent",
            MouseEvent => "MouseEvent",
            KeyboardEvent => "KeyboardEvent",
            FocusEvent => "FocusEvent",
            InputEvent => "InputEvent",
            CompositionEvent => "CompositionEvent",
            UIEvent => "UIEvent",
            CustomEvent => "CustomEvent",
            PopStateEvent => "PopStateEvent",
            HashChangeEvent => "HashChangeEvent",
            BeforeUnloadEvent => "BeforeUnloadEvent",
            ToggleEvent => "ToggleEvent",
            ClipboardEvent => "ClipboardEvent",
            MediaEncryptedEvent => "MediaEncryptedEvent",
            PictureInPictureEvent when _prototypes.ContainsKey("PictureInPictureEvent") => "PictureInPictureEvent",
            _ => "Event",
        };
        return Wrapper(@event, @event.ScriptWrapper, wrapper => @event.ScriptWrapper = wrapper, () => new EventWrapper(this, @event, _prototypes[name]));
    }

    private void DefineEvents(string globalInterface)
    {
        var target = Interface("EventTarget", null, (prototype, _) => new TargetWrapper(this, new EventTarget(), prototype));
        Method(target, "addEventListener", 2, (t, args) =>
        {
            var eventTarget = ThisTarget(t);
            var type = Text(args, 0, "addEventListener");
            if (ToListener(args, 1, "addEventListener") is { } listener)
            {
                eventTarget.AddEventListener(type, listener, ListenerOptions(args.Length > 2 ? args[2] : JsValue.Undefined));
            }

            return JsValue.Undefined;
        });
        Method(target, "removeEventListener", 2, (t, args) =>
        {
            var eventTarget = ThisTarget(t);
            var type = Text(args, 0, "removeEventListener");
            if (ToListener(args, 1, "removeEventListener") is { } listener)
            {
                eventTarget.RemoveEventListener(type, listener, ListenerOptions(args.Length > 2 ? args[2] : JsValue.Undefined).Capture);
            }

            return JsValue.Undefined;
        });
        Method(target, "dispatchEvent", 1, (t, args) =>
        {
            var eventTarget = ThisTarget(t);
            var @event = args.Length > 0 && args[0] is EventWrapper wrapper && wrapper.Bindings == this
                ? wrapper.Event
                : throw TypeError("Failed to execute 'dispatchEvent': parameter 1 is not of type 'Event'.");
            if (@event.Dispatching)
            {
                throw DomError("InvalidStateError", "The event is already being dispatched.");
            }

            if (!@event.Initialized)
            {
                throw DomError("InvalidStateError", "Failed to execute 'dispatchEvent' on 'EventTarget': The event provided is uninitialized.");
            }

            @event.IsTrusted = false;
            return eventTarget.DispatchEvent(@event);
        });

        // The window: the global object inherits from Window.prototype and so from EventTarget.prototype.
        var window = Interface(globalInterface, "EventTarget");
        Engine.Global.Prototype = window;

        // Bare calls (addEventListener(...)) resolve on the global object itself: Jint's global scope does not look
        // through the global object's prototype chain, so the methods are its own properties too.
        foreach (var name in new[] { "addEventListener", "removeEventListener", "dispatchEvent" })
        {
            Engine.Global.DefineOwnProperty(name, new PropertyDescriptor(target.Get(name), writable: true, enumerable: true, configurable: true));
        }

        var @event = Interface("Event", null, (prototype, args) => NewEvent(prototype, new Event(Text(args, 0, "Event"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
        }));
        foreach (var (name, value) in new[] { ("NONE", 0), ("CAPTURING_PHASE", 1), ("AT_TARGET", 2), ("BUBBLING_PHASE", 3) })
        {
            Constant((ObjectInstance)Engine.GetValue("Event"), name, value);
            Constant(@event, name, value);
        }

        Accessor(@event, "type", t => ThisEvent<Event>(t).Type);
        Accessor(@event, "target", t => WrapTarget(ThisEvent<Event>(t).Target));
        Accessor(@event, "srcElement", t => WrapTarget(ThisEvent<Event>(t).Target));
        Accessor(@event, "currentTarget", t => WrapTarget(ThisEvent<Event>(t).CurrentTarget));
        Accessor(@event, "eventPhase", t => (int)ThisEvent<Event>(t).EventPhase);
        Accessor(@event, "bubbles", t => ThisEvent<Event>(t).Bubbles);
        Accessor(@event, "cancelable", t => ThisEvent<Event>(t).Cancelable);
        Accessor(@event, "composed", t => ThisEvent<Event>(t).Composed);
        Accessor(@event, "defaultPrevented", t => ThisEvent<Event>(t).DefaultPrevented);
        Accessor(@event, "isTrusted", t => ThisEvent<Event>(t).IsTrusted);
        Accessor(@event, "timeStamp", t => ThisEvent<Event>(t).TimeStamp);
        Accessor(@event, "returnValue", t => !ThisEvent<Event>(t).DefaultPrevented, (t, value) =>
        {
            if (!TypeConverter.ToBoolean(value))
            {
                ThisEvent<Event>(t).PreventDefault();
            }
        });
        Accessor(@event, "cancelBubble", t => ThisEvent<Event>(t).PropagationStopped, (t, value) =>
        {
            if (TypeConverter.ToBoolean(value))
            {
                ThisEvent<Event>(t).StopPropagation();
            }
        });
        Method(@event, "stopPropagation", 0, (t, _) =>
        {
            ThisEvent<Event>(t).StopPropagation();
            return JsValue.Undefined;
        });
        Method(@event, "stopImmediatePropagation", 0, (t, _) =>
        {
            ThisEvent<Event>(t).StopImmediatePropagation();
            return JsValue.Undefined;
        });
        Method(@event, "preventDefault", 0, (t, _) =>
        {
            ThisEvent<Event>(t).PreventDefault();
            return JsValue.Undefined;
        });
        // The legacy initEvent (#1517) of an event document.createEvent made; Knockout's triggerEvent passes more arguments.
        Method(@event, "initEvent", 1, (t, args) =>
        {
            ThisEvent<Event>(t).InitEvent(Text(args, 0, "initEvent"), args.Length > 1 && TypeConverter.ToBoolean(args[1]),
                args.Length > 2 && TypeConverter.ToBoolean(args[2]));
            return JsValue.Undefined;
        });
        Method(@event, "composedPath", 0, (t, _) =>
            Engine.Intrinsics.Array.ConstructFast(ThisEvent<Event>(t).ComposedPath().Select(WrapTarget).ToArray()));

        var custom = Interface("CustomEvent", "Event", (prototype, args) => NewEvent(prototype, new CustomEvent(Text(args, 0, "CustomEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            Detail = Member(args, "detail") is { } detail && !detail.IsUndefined() ? detail : JsValue.Null,
        }));
        Accessor(custom, "detail", t => ThisEvent<CustomEvent>(t).Detail as JsValue ?? JsValue.Null);

        var popState = Interface("PopStateEvent", "Event", (prototype, args) => NewEvent(prototype, new PopStateEvent(Text(args, 0, "PopStateEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            State = Member(args, "state") is { } state && !state.IsUndefined() && !state.IsNull() ? SerializeState(state) : null,
        }));
        Accessor(popState, "state", t => ParseState(ThisEvent<PopStateEvent>(t).State));

        var hashChange = Interface("HashChangeEvent", "Event", (prototype, args) => NewEvent(prototype, new HashChangeEvent(Text(args, 0, "HashChangeEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            OldUrl = Member(args, "oldURL") is { } oldUrl && !oldUrl.IsUndefined() ? TypeConverter.ToString(oldUrl) : string.Empty,
            NewUrl = Member(args, "newURL") is { } newUrl && !newUrl.IsUndefined() ? TypeConverter.ToString(newUrl) : string.Empty,
        }));
        Accessor(hashChange, "oldURL", t => ThisEvent<HashChangeEvent>(t).OldUrl);
        Accessor(hashChange, "newURL", t => ThisEvent<HashChangeEvent>(t).NewUrl);

        // The encrypted event of media elements (EME, #1206): the engine's bytes become an ArrayBuffer on first read.
        var encrypted = Interface("MediaEncryptedEvent", "Event", (prototype, args) => NewEvent(prototype, new MediaEncryptedEvent(Text(args, 0, "MediaEncryptedEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            InitDataType = Member(args, "initDataType") is { } initDataType && !initDataType.IsUndefined() ? TypeConverter.ToString(initDataType) : string.Empty,
            InitData = Member(args, "initData") is { } initData && !initData.IsUndefined() ? initData : JsValue.Null,
        }));
        Accessor(encrypted, "initDataType", t => ThisEvent<MediaEncryptedEvent>(t).InitDataType);
        Accessor(encrypted, "initData", t =>
        {
            var @event = ThisEvent<MediaEncryptedEvent>(t);
            if (@event.InitData is byte[] bytes)
            {
                _arrayBufferOf ??= Engine.Evaluate("(s) => { const b = new Uint8Array(s.length); for (let i = 0; i < s.length; i++) b[i] = s.charCodeAt(i); return b.buffer; }");
                @event.InitData = Engine.Invoke(_arrayBufferOf, System.Text.Encoding.Latin1.GetString(bytes));
            }

            return @event.InitData as JsValue ?? JsValue.Null;
        });

        // beforeunload (#1271), windows only: fired by the engine; a non-empty returnValue asks the person whether to leave.
        if (globalInterface == "Window")
        {
            // Picture-in-Picture (#1508), windows only: the video's window (its size, resize) and the events that name it.
            var pictureWindow = Interface("PictureInPictureWindow", "EventTarget");
            Accessor(pictureWindow, "width", t => ThisPictureInPictureWindow(t).Width);
            Accessor(pictureWindow, "height", t => ThisPictureInPictureWindow(t).Height);
            Accessor(pictureWindow, "onresize", t => GetHandler(ThisPictureInPictureWindow(t), "resize"),
                (t, value) => SetHandler(ThisPictureInPictureWindow(t), "resize", value));
            var pictureEvent = Interface("PictureInPictureEvent", "Event", (prototype, args) => NewEvent(prototype,
                new PictureInPictureEvent(Text(args, 0, "PictureInPictureEvent"))
                {
                    Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
                    PictureInPictureWindow = Member(args, "pictureInPictureWindow") is TargetWrapper { Target: PictureInPictureWindow window } wrapper
                        && wrapper.Bindings == this
                        ? window
                        : throw TypeError("Failed to construct 'PictureInPictureEvent': member pictureInPictureWindow is not of type 'PictureInPictureWindow'."),
                }));
            Accessor(pictureEvent, "pictureInPictureWindow", t => WrapTarget(ThisEvent<PictureInPictureEvent>(t).PictureInPictureWindow));

            var beforeUnload = Interface("BeforeUnloadEvent", "Event");
            Accessor(beforeUnload, "returnValue", t => ThisEvent<BeforeUnloadEvent>(t).ReturnValue,
                (t, value) => ThisEvent<BeforeUnloadEvent>(t).ReturnValue = TypeConverter.ToString(value));
        }

        // toggle of details elements (#1235), beforetoggle and toggle of popovers (#1236).
        // ClipboardEvent (#1423): clipboardData is the network bindings' DataTransfer over the event's data.
        var clipboard = Interface("ClipboardEvent", "Event", (prototype, args) => NewEvent(prototype, new ClipboardEvent(Text(args, 0, "ClipboardEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            ClipboardData = Member(args, "clipboardData") is { } data ? DataTransfers?.UnwrapDataTransfer(data) : null,
        }));
        Accessor(clipboard, "clipboardData", t => DataTransfers?.WrapDataTransfer(ThisEvent<ClipboardEvent>(t).ClipboardData) ?? JsValue.Null);

        var toggle = Interface("ToggleEvent", "Event", (prototype, args) => NewEvent(prototype, new ToggleEvent(Text(args, 0, "ToggleEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            OldState = Member(args, "oldState") is { } oldState && !oldState.IsUndefined() ? TypeConverter.ToString(oldState) : string.Empty,
            NewState = Member(args, "newState") is { } newState && !newState.IsUndefined() ? TypeConverter.ToString(newState) : string.Empty,
        }));
        Accessor(toggle, "oldState", t => ThisEvent<ToggleEvent>(t).OldState);
        Accessor(toggle, "newState", t => ThisEvent<ToggleEvent>(t).NewState);

        var ui = Interface("UIEvent", "Event", (prototype, args) => NewEvent(prototype, new UIEvent(Text(args, 0, "UIEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            View = ViewOf(args), Detail = (int)Number(args, "detail"),
        }));
        Accessor(ui, "view", t => WrapTarget(ThisEvent<UIEvent>(t).View));
        Accessor(ui, "detail", t => ThisEvent<UIEvent>(t).Detail);

        var mouse = Interface("MouseEvent", "UIEvent", (prototype, args) => NewEvent(prototype, NewMouse(args, "MouseEvent")));
        DefineMouseMembers(mouse);

        var pointer = Interface("PointerEvent", "MouseEvent", (prototype, args) => NewEvent(prototype, NewMouse(args, "PointerEvent")));
        Accessor(pointer, "pointerId", t => ThisEvent<PointerEvent>(t).PointerId);
        Accessor(pointer, "width", t => ThisEvent<PointerEvent>(t).Width);
        Accessor(pointer, "height", t => ThisEvent<PointerEvent>(t).Height);
        Accessor(pointer, "pressure", t => ThisEvent<PointerEvent>(t).Pressure);
        Accessor(pointer, "pointerType", t => ThisEvent<PointerEvent>(t).PointerType);
        Accessor(pointer, "isPrimary", t => ThisEvent<PointerEvent>(t).IsPrimary);

        // DragEvent (#1424): dataTransfer is the network bindings' DataTransfer over the drag data store.
        var drag = Interface("DragEvent", "MouseEvent", (prototype, args) => NewEvent(prototype, NewMouse(args, "DragEvent")));
        Accessor(drag, "dataTransfer", t => DataTransfers?.WrapDataTransfer(ThisEvent<DragEvent>(t).DataTransfer) ?? JsValue.Null);

        var wheel = Interface("WheelEvent", "MouseEvent", (prototype, args) => NewEvent(prototype, NewMouse(args, "WheelEvent")));
        foreach (var (name, value) in new[] { ("DOM_DELTA_PIXEL", 0), ("DOM_DELTA_LINE", 1), ("DOM_DELTA_PAGE", 2) })
        {
            Constant((ObjectInstance)Engine.GetValue("WheelEvent"), name, value);
            Constant(wheel, name, value);
        }

        Accessor(wheel, "deltaX", t => ThisEvent<WheelEvent>(t).DeltaX);
        Accessor(wheel, "deltaY", t => ThisEvent<WheelEvent>(t).DeltaY);
        Accessor(wheel, "deltaZ", t => ThisEvent<WheelEvent>(t).DeltaZ);
        Accessor(wheel, "deltaMode", t => (int)ThisEvent<WheelEvent>(t).DeltaMode);

        var keyboard = Interface("KeyboardEvent", "UIEvent", (prototype, args) => NewEvent(prototype, new KeyboardEvent(Text(args, 0, "KeyboardEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            View = ViewOf(args), Detail = (int)Number(args, "detail"), Key = String(args, "key"), Code = String(args, "code"),
            Location = (int)Number(args, "location"), Modifiers = ModifiersOf(args), Repeat = Flag(args, "repeat"),
            IsComposing = Flag(args, "isComposing"),
        }));
        foreach (var (name, value) in new[]
                 {
                     ("DOM_KEY_LOCATION_STANDARD", 0), ("DOM_KEY_LOCATION_LEFT", 1), ("DOM_KEY_LOCATION_RIGHT", 2),
                     ("DOM_KEY_LOCATION_NUMPAD", 3),
                 })
        {
            Constant((ObjectInstance)Engine.GetValue("KeyboardEvent"), name, value);
            Constant(keyboard, name, value);
        }

        Accessor(keyboard, "key", t => ThisEvent<KeyboardEvent>(t).Key);
        Accessor(keyboard, "code", t => ThisEvent<KeyboardEvent>(t).Code);
        Accessor(keyboard, "location", t => ThisEvent<KeyboardEvent>(t).Location);
        Accessor(keyboard, "repeat", t => ThisEvent<KeyboardEvent>(t).Repeat);
        Accessor(keyboard, "isComposing", t => ThisEvent<KeyboardEvent>(t).IsComposing);
        Accessor(keyboard, "keyCode", t => LegacyKeyCode(ThisEvent<KeyboardEvent>(t).Key));
        Accessor(keyboard, "which", t => LegacyKeyCode(ThisEvent<KeyboardEvent>(t).Key));
        DefineModifierMembers(keyboard, t => ThisEvent<KeyboardEvent>(t).Modifiers);

        var focus = Interface("FocusEvent", "UIEvent", (prototype, args) => NewEvent(prototype, new FocusEvent(Text(args, 0, "FocusEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            View = ViewOf(args), Detail = (int)Number(args, "detail"), RelatedTarget = TargetMember(args, "relatedTarget"),
        }));
        Accessor(focus, "relatedTarget", t => WrapTarget(ThisEvent<FocusEvent>(t).RelatedTarget));

        var input = Interface("InputEvent", "UIEvent", (prototype, args) => NewEvent(prototype, new InputEvent(Text(args, 0, "InputEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            View = ViewOf(args), Detail = (int)Number(args, "detail"),
            Data = Member(args, "data") is { } data && !data.IsNull() && !data.IsUndefined() ? TypeConverter.ToString(data) : null,
            InputType = String(args, "inputType"), IsComposing = Flag(args, "isComposing"),
        }));
        Accessor(input, "data", t => Str(ThisEvent<InputEvent>(t).Data));
        Accessor(input, "inputType", t => ThisEvent<InputEvent>(t).InputType);
        Accessor(input, "isComposing", t => ThisEvent<InputEvent>(t).IsComposing);
        Method(input, "getTargetRanges", 0, (t, _) =>
            new JsArray(Engine, ThisEvent<InputEvent>(t).TargetRanges.Select(range => (JsValue)WrapRange(range)).ToArray()));

        var composition = Interface("CompositionEvent", "UIEvent", (prototype, args) => NewEvent(prototype, new CompositionEvent(Text(args, 0, "CompositionEvent"))
        {
            Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
            View = ViewOf(args), Detail = (int)Number(args, "detail"), Data = String(args, "data"),
        }));
        Accessor(composition, "data", t => ThisEvent<CompositionEvent>(t).Data);

        var signal = Interface("AbortSignal", "EventTarget");
        Accessor(signal, "aborted", t => ThisSignal(t).Aborted);
        Accessor(signal, "reason", t => ThisSignal(t).Reason as JsValue ?? JsValue.Undefined);
        Method(signal, "throwIfAborted", 0, (t, _) =>
            ThisSignal(t) is { Aborted: true } aborted ? throw new JavaScriptException(aborted.Reason as JsValue ?? JsValue.Undefined) : JsValue.Undefined);

        var controller = Interface("AbortController", null, (prototype, _) => new AbortControllerWrapper(this, new AbortSignal(), prototype));
        Accessor(controller, "signal", t => WrapTarget(ThisController(t).Signal));
        Method(controller, "abort", 0, (t, args) =>
        {
            var signal = ThisController(t).Signal;
            var reason = args.Length > 0 && !args[0].IsUndefined()
                ? args[0]
                : DomError("AbortError", "signal is aborted without reason").Error;
            signal.Abort(reason);
            return JsValue.Undefined;
        });
    }

    private AbortControllerWrapper ThisController(JsValue thisObject) =>
        thisObject is AbortControllerWrapper wrapper && wrapper.Bindings == this ? wrapper : throw TypeError("Illegal invocation");

    private void DefineMouseMembers(ObjectInstance mouse)
    {
        Accessor(mouse, "screenX", t => ThisEvent<MouseEvent>(t).ScreenX);
        Accessor(mouse, "screenY", t => ThisEvent<MouseEvent>(t).ScreenY);
        Accessor(mouse, "clientX", t => ThisEvent<MouseEvent>(t).ClientX);
        Accessor(mouse, "clientY", t => ThisEvent<MouseEvent>(t).ClientY);
        Accessor(mouse, "x", t => ThisEvent<MouseEvent>(t).ClientX);
        Accessor(mouse, "y", t => ThisEvent<MouseEvent>(t).ClientY);
        Accessor(mouse, "pageX", t => ThisEvent<MouseEvent>(t).PageX);
        Accessor(mouse, "pageY", t => ThisEvent<MouseEvent>(t).PageY);
        Accessor(mouse, "button", t => ThisEvent<MouseEvent>(t).Button);
        Accessor(mouse, "buttons", t => ThisEvent<MouseEvent>(t).Buttons);
        Accessor(mouse, "relatedTarget", t => WrapTarget(ThisEvent<MouseEvent>(t).RelatedTarget));
        DefineModifierMembers(mouse, t => ThisEvent<MouseEvent>(t).Modifiers);
    }

    private void DefineModifierMembers(ObjectInstance prototype, Func<JsValue, KeyModifiers> modifiers)
    {
        Accessor(prototype, "ctrlKey", t => modifiers(t).HasFlag(KeyModifiers.Control));
        Accessor(prototype, "shiftKey", t => modifiers(t).HasFlag(KeyModifiers.Shift));
        Accessor(prototype, "altKey", t => modifiers(t).HasFlag(KeyModifiers.Alt));
        Accessor(prototype, "metaKey", t => modifiers(t).HasFlag(KeyModifiers.Meta));
        Method(prototype, "getModifierState", 1, (t, args) => Text(args, 0, "getModifierState") switch
        {
            "Shift" => modifiers(t).HasFlag(KeyModifiers.Shift),
            "Control" => modifiers(t).HasFlag(KeyModifiers.Control),
            "Alt" => modifiers(t).HasFlag(KeyModifiers.Alt),
            "Meta" => modifiers(t).HasFlag(KeyModifiers.Meta),
            _ => false,
        });
    }

    /// <summary>A MouseEvent, PointerEvent or WheelEvent from the constructor's type and init dictionary.</summary>
    private MouseEvent NewMouse(JsValue[] args, string kind)
    {
        var type = Text(args, 0, kind);
        return kind switch
        {
            "PointerEvent" => new PointerEvent(type)
            {
                PointerId = (int)Number(args, "pointerId"), Width = Number(args, "width", 1), Height = Number(args, "height", 1),
                Pressure = Number(args, "pressure"), PointerType = String(args, "pointerType"), IsPrimary = Flag(args, "isPrimary"),
                Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
                View = ViewOf(args), Detail = (int)Number(args, "detail"), ScreenX = Number(args, "screenX"),
                ScreenY = Number(args, "screenY"), ClientX = Number(args, "clientX"), ClientY = Number(args, "clientY"),
                PageX = Number(args, "clientX"), PageY = Number(args, "clientY"), Modifiers = ModifiersOf(args),
                Button = (int)Number(args, "button"), Buttons = (int)Number(args, "buttons"),
                RelatedTarget = TargetMember(args, "relatedTarget"),
            },
            "DragEvent" => new DragEvent(type)
            {
                DataTransfer = Member(args, "dataTransfer") is { } data ? DataTransfers?.UnwrapDataTransfer(data) : null,
                Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
                View = ViewOf(args), Detail = (int)Number(args, "detail"), ScreenX = Number(args, "screenX"),
                ScreenY = Number(args, "screenY"), ClientX = Number(args, "clientX"), ClientY = Number(args, "clientY"),
                PageX = Number(args, "clientX"), PageY = Number(args, "clientY"), Modifiers = ModifiersOf(args),
                Button = (int)Number(args, "button"), Buttons = (int)Number(args, "buttons"),
                RelatedTarget = TargetMember(args, "relatedTarget"),
            },
            "WheelEvent" => new WheelEvent(type)
            {
                DeltaX = Number(args, "deltaX"), DeltaY = Number(args, "deltaY"), DeltaZ = Number(args, "deltaZ"),
                DeltaMode = (WheelDeltaUnit)Math.Clamp((int)Number(args, "deltaMode"), 0, 2),
                Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
                View = ViewOf(args), Detail = (int)Number(args, "detail"), ScreenX = Number(args, "screenX"),
                ScreenY = Number(args, "screenY"), ClientX = Number(args, "clientX"), ClientY = Number(args, "clientY"),
                PageX = Number(args, "clientX"), PageY = Number(args, "clientY"), Modifiers = ModifiersOf(args),
                Button = (int)Number(args, "button"), Buttons = (int)Number(args, "buttons"),
                RelatedTarget = TargetMember(args, "relatedTarget"),
            },
            _ => new MouseEvent(type)
            {
                Bubbles = Flag(args, "bubbles"), Cancelable = Flag(args, "cancelable"), Composed = Flag(args, "composed"),
                View = ViewOf(args), Detail = (int)Number(args, "detail"), ScreenX = Number(args, "screenX"),
                ScreenY = Number(args, "screenY"), ClientX = Number(args, "clientX"), ClientY = Number(args, "clientY"),
                PageX = Number(args, "clientX"), PageY = Number(args, "clientY"), Modifiers = ModifiersOf(args),
                Button = (int)Number(args, "button"), Buttons = (int)Number(args, "buttons"),
                RelatedTarget = TargetMember(args, "relatedTarget"),
            },
        };
    }

    /// <summary>
    /// document.createEvent (DOM standard 4.5, #1517): an uninitialized event of the interface the legacy name (ASCII case-
    /// insensitive) stands for, of the interfaces the engine has; any other name throws NotSupportedError.
    /// </summary>
    private EventWrapper CreateEvent(string name)
    {
        var @interface = new string([.. name.Select(c => char.IsAsciiLetterUpper(c) ? (char)(c | 0x20) : c)]) switch
        {
            "event" or "events" or "htmlevents" or "svgevents" => "Event",
            "customevent" => "CustomEvent",
            "uievent" or "uievents" => "UIEvent",
            "mouseevent" or "mouseevents" => "MouseEvent",
            "keyboardevent" => "KeyboardEvent",
            "focusevent" => "FocusEvent",
            "compositionevent" => "CompositionEvent",
            "dragevent" => "DragEvent",
            "hashchangeevent" => "HashChangeEvent",
            "beforeunloadevent" when _prototypes.ContainsKey("BeforeUnloadEvent") => "BeforeUnloadEvent",
            _ => throw DomError("NotSupportedError",
                $"Failed to execute 'createEvent' on 'Document': The provided event type ('{name}') is invalid."),
        };
        Event @event = @interface switch
        {
            "CustomEvent" => new CustomEvent(string.Empty) { Initialized = false, Detail = JsValue.Null },
            "UIEvent" => new UIEvent(string.Empty) { Initialized = false },
            "MouseEvent" => new MouseEvent(string.Empty) { Initialized = false },
            "KeyboardEvent" => new KeyboardEvent(string.Empty) { Initialized = false },
            "FocusEvent" => new FocusEvent(string.Empty) { Initialized = false },
            "CompositionEvent" => new CompositionEvent(string.Empty) { Initialized = false },
            "DragEvent" => new DragEvent(string.Empty) { Initialized = false },
            "HashChangeEvent" => new HashChangeEvent(string.Empty) { Initialized = false },
            "BeforeUnloadEvent" => new BeforeUnloadEvent(string.Empty) { Initialized = false },
            _ => new Event(string.Empty) { Initialized = false },
        };
        return NewEvent(_prototypes[@interface], @event);
    }

    private EventWrapper NewEvent(ObjectInstance prototype, Event @event)
    {
        var wrapper = new EventWrapper(this, @event, prototype);
        @event.ScriptWrapper = wrapper;
        return wrapper;
    }

    // The init dictionary is the second constructor argument, which arrives here as args[1].
    private static JsValue? Member(JsValue[] args, string name) =>
        args.Length > 1 && args[1] is ObjectInstance init ? init.Get(name) : null;

    private static bool Flag(JsValue[] args, string name) => Member(args, name) is { } value && TypeConverter.ToBoolean(value);

    private static double Number(JsValue[] args, string name, double fallback = 0) =>
        Member(args, name) is { } value && !value.IsUndefined() ? TypeConverter.ToNumber(value) : fallback;

    private static string String(JsValue[] args, string name) =>
        Member(args, name) is { } value && !value.IsUndefined() ? TypeConverter.ToString(value) : string.Empty;

    private static KeyModifiers ModifiersOf(JsValue[] args) =>
        (Flag(args, "shiftKey") ? KeyModifiers.Shift : 0) | (Flag(args, "ctrlKey") ? KeyModifiers.Control : 0)
        | (Flag(args, "altKey") ? KeyModifiers.Alt : 0) | (Flag(args, "metaKey") ? KeyModifiers.Meta : 0);

    private EventTarget? TargetMember(JsValue[] args, string name) => Member(args, name) switch
    {
        TargetWrapper wrapper when wrapper.Bindings == this => wrapper.Target,
        { } value when value == Engine.Global => Window,
        _ => null,
    };

    private EventTarget? ViewOf(JsValue[] args) => TargetMember(args, "view");

    /// <summary>The legacy keyCode of the common keys (letters and digits as their upper-case character code).</summary>
    private static int LegacyKeyCode(string key) => key switch
    {
        { Length: 1 } when char.IsAsciiLetterOrDigit(key[0]) => char.ToUpperInvariant(key[0]),
        " " => 32,
        "Enter" => 13,
        "Tab" => 9,
        "Backspace" => 8,
        "Escape" => 27,
        "Shift" => 16,
        "Control" => 17,
        "Alt" => 18,
        "PageUp" => 33,
        "PageDown" => 34,
        "End" => 35,
        "Home" => 36,
        "ArrowLeft" => 37,
        "ArrowUp" => 38,
        "ArrowRight" => 39,
        "ArrowDown" => 40,
        "Delete" => 46,
        "Process" => 229,
        _ => 0,
    };

    private T ThisEvent<T>(JsValue thisObject)
        where T : Event =>
        thisObject is EventWrapper wrapper && wrapper.Bindings == this && wrapper.Event is T @event
            ? @event
            : throw TypeError("Illegal invocation");

    private PictureInPictureWindow ThisPictureInPictureWindow(JsValue thisObject) =>
        thisObject is TargetWrapper { Target: PictureInPictureWindow window } wrapper && wrapper.Bindings == this
            ? window
            : throw TypeError("Illegal invocation");

    private AbortSignal ThisSignal(JsValue thisObject) =>
        thisObject is TargetWrapper { Target: AbortSignal signal } wrapper && wrapper.Bindings == this
            ? signal
            : throw TypeError("Illegal invocation");

    /// <summary>The event target of a call: a wrapper's target; the global object (or no this, a bare call) is the window.</summary>
    private EventTarget ThisTarget(JsValue thisObject) => thisObject switch
    {
        TargetWrapper wrapper when wrapper.Bindings == this => wrapper.Target,
        _ when thisObject.IsUndefined() || thisObject == Engine.Global => Window,
        _ => throw TypeError("Illegal invocation"),
    };

    private ScriptListener? ToListener(JsValue[] args, int index, string method)
    {
        if (args.Length <= index || args[index].IsNull() || args[index].IsUndefined())
        {
            return null;
        }

        return args[index] is ObjectInstance callback
            ? _listeners.GetValue(callback, key => new ScriptListener(this, key))
            : throw TypeError($"Failed to execute '{method}': parameter {index + 1} is not of type 'Object'.");
    }

    private EventListenerOptions ListenerOptions(JsValue options)
    {
        if (options is not ObjectInstance init)
        {
            return new EventListenerOptions(Capture: TypeConverter.ToBoolean(options));
        }

        var signal = init.Get("signal");
        AbortSignal? abortSignal = null;
        if (!signal.IsUndefined())
        {
            abortSignal = signal is TargetWrapper { Target: AbortSignal s } wrapper && wrapper.Bindings == this
                ? s
                : throw TypeError("Failed to read the 'signal' property: it is not of type 'AbortSignal'.");
        }

        return new EventListenerOptions(TypeConverter.ToBoolean(init.Get("capture")), TypeConverter.ToBoolean(init.Get("once")),
            TypeConverter.ToBoolean(init.Get("passive")), abortSignal);
    }

    /// <summary>
    /// Defines the <c>on*</c> properties on HTMLElement, Document and the window, and turns the event handler content
    /// attributes of the document into handlers: the ones already there in tree order, later ones as they are set.
    /// </summary>
    private void DefineEventHandlers()
    {
        foreach (var type in HandlerEvents)
        {
            var property = "on" + type;
            foreach (var prototype in WindowOnly.Contains(type) ? [] : new[] { _prototypes["HTMLElement"], _prototypes["Document"] })
            {
                Accessor(prototype, property, t => GetHandler(HandlerTarget(This<Node>(t), type), type),
                    (t, value) => SetHandler(HandlerTarget(This<Node>(t), type), type, value));
            }

            var get = new ClrFunction(Engine, "get " + property, (_, _) => Guard(() => GetHandler(Window, type)));
            var set = new ClrFunction(Engine, "set " + property, (_, args) => Guard(() =>
            {
                SetHandler(Window, type, args.Length > 0 ? args[0] : JsValue.Undefined);
                return JsValue.Undefined;
            }), 1);
            Engine.Global.DefineOwnProperty(property, new GetSetPropertyDescriptor(get, set, enumerable: true, configurable: true));
        }

        Accessor(_prototypes["AbortSignal"], "onabort", t => GetHandler(ThisSignal(t), "abort"),
            (t, value) => SetHandler(ThisSignal(t), "abort", value));

        foreach (var element in Elements(Document))
        {
            foreach (var attribute in element.Attributes)
            {
                if (attribute.NamespaceUri is null)
                {
                    HandlerAttributeChanged(element, attribute.LocalName, attribute.Value);
                }
            }
        }

        Document.EventHandlerAttributeChanged = HandlerAttributeChanged;
    }

    private static IEnumerable<Element> Elements(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                yield return element;
                foreach (var descendant in Elements(element))
                {
                    yield return descendant;
                }
            }
        }
    }

    /// <summary>Where a handler of <paramref name="node"/> lives: body's window-reflecting handlers are the window's.</summary>
    private EventTarget HandlerTarget(Node node, string type) =>
        node is Element { IsHtml: true, LocalName: "body" or "frameset" } && WindowReflecting.Contains(type) ? Window : node;

    private void HandlerAttributeChanged(Element element, string name, string? value)
    {
        if (!name.StartsWith("on", StringComparison.Ordinal) || !HandlerEventSet.Contains(name[2..]))
        {
            return;
        }

        var type = name[2..];
        var target = HandlerTarget(element, type);
        if (value is null)
        {
            Deactivate(target, type);
            return;
        }

        var handler = Activate(target, type);
        handler.Function = null;
        handler.Body = value;
        handler.Owner = element;
    }

    private JsValue GetHandler(EventTarget target, string type) =>
        _handlers.TryGetValue(target, out var handlers) && handlers.TryGetValue(type, out var handler)
            ? Compile(handler) ?? JsValue.Null
            : JsValue.Null;

    private void SetHandler(EventTarget target, string type, JsValue value)
    {
        if (value is not Function function)
        {
            Deactivate(target, type);
            return;
        }

        var handler = Activate(target, type);
        handler.Function = function;
        handler.Body = null;
    }

    // HTML "event handler": the first value registers one listener, which stays in place while the value changes.
    private EventHandler Activate(EventTarget target, string type)
    {
        var handlers = _handlers.GetOrCreateValue(target);
        if (!handlers.TryGetValue(type, out var handler))
        {
            handler = new EventHandler(this);
            handlers[type] = handler;
            target.AddEventListener(type, handler);
        }

        return handler;
    }

    private void Deactivate(EventTarget target, string type)
    {
        if (_handlers.TryGetValue(target, out var handlers) && handlers.Remove(type, out var handler))
        {
            target.RemoveEventListener(type, handler);
        }
    }

    /// <summary>
    /// The handler's function: an attribute's body is compiled on first use into <c>function on…(event) { body }</c> with
    /// the document and the element in its scope (HTML "getting the current value of the event handler"). A body that does
    /// not parse is reported to the console and leaves no handler.
    /// </summary>
    private Function? Compile(EventHandler handler)
    {
        if (handler.Body is not { } body || handler.Owner is not { } owner)
        {
            return handler.Function;
        }

        handler.Body = null;
        if (!Host.AllowsEventHandlerAttribute(owner, body))
        {
            handler.Function = null;
            return null;
        }

        try
        {
            // The body must be a function body on its own: spliced into a function, it must leave exactly that function, so
            // a body that closes the function early (e.g. "}; run(); function x() {") is a syntax error and never runs.
            var check = new Acornima.Parser().ParseScript($"function handler(event) {{\n{body}\n}}");
            if (check.Body.Count != 1 || check.Body[0] is not Acornima.Ast.FunctionDeclaration)
            {
                Host.Console(ScriptConsoleLevel.Error, "Uncaught SyntaxError: The event handler is not a valid function body.",
                    Document.Url.Href, 0);
                handler.Function = null;
                return null;
            }

            var factory = Engine.Evaluate(Engine.PrepareScript(
                $"(function (element, document) {{ with (document) {{ with (element) {{ return function (event) {{\n{body}\n}}; }} }} }})",
                Document.Url.Href));
            handler.Function = Engine.Call(factory, JsValue.Undefined, [Wrap(owner), Wrap(Document)]) as Function;
        }
        catch (Exception exception) when (exception is JavaScriptException or ScriptPreparationException or Acornima.ParseErrorException)
        {
            Host.Console(ScriptConsoleLevel.Error, $"Uncaught SyntaxError: {exception.InnerException?.Message ?? exception.Message}",
                Document.Url.Href, 0);
            handler.Function = null;
        }

        return handler.Function;
    }

    /// <summary>A listener's script callback: a function, called with the current target as this, or an object with handleEvent.</summary>
    private sealed class ScriptListener(DomBindings bindings, ObjectInstance callback) : IEventListener
    {
        // The script that added the listener: the one its calls are reported under.
        private readonly string? _scriptUrl = bindings.ScriptUrl;

        public void HandleEvent(Event @event)
        {
            var previous = bindings.ScriptUrl;
            bindings.ScriptUrl = _scriptUrl ?? previous;
            try
            {
                Call(@event);
            }
            finally
            {
                bindings.ScriptUrl = previous;
            }
        }

        private void Call(Event @event)
        {
            // Callable (WebIDL callback interface): a function or a bound function (Blazor's event delegator).
            if (callback is Function or BindFunction)
            {
                bindings._callListener(callback, bindings.WrapTarget(@event.CurrentTarget), [bindings.WrapEvent(@event)]);
                return;
            }

            var handleEvent = callback.Get("handleEvent");
            if (handleEvent is not (Function or BindFunction))
            {
                bindings.Host.Console(ScriptConsoleLevel.Error, "Uncaught TypeError: The listener has no handleEvent method.",
                    bindings.Document.Url.Href, 0);
                return;
            }

            bindings._callListener(handleEvent, callback, [bindings.WrapEvent(@event)]);
        }
    }

    /// <summary>The listener of one event handler: calls the handler's current function; a return value of false cancels the event.</summary>
    private sealed class EventHandler(DomBindings bindings) : IEventListener
    {
        public Function? Function { get; set; }

        public string? Body { get; set; }

        /// <summary>Whether an event's script object is an ErrorEvent of the realm (ErrorEvent.prototype on its chain).</summary>
        private bool IsErrorEvent(JsValue wrapped)
        {
            if (bindings.Engine.Global.Get("ErrorEvent") is not ObjectInstance constructor || constructor.Get("prototype") is not ObjectInstance prototype)
            {
                return false;
            }

            for (var current = (wrapped as ObjectInstance)?.Prototype; current is not null; current = current.Prototype)
            {
                if (current == prototype)
                {
                    return true;
                }
            }

            return false;
        }

        public Element? Owner { get; set; }

        public void HandleEvent(Event @event)
        {
            if (bindings.Compile(this) is not { } function)
            {
                return;
            }

            var wrapped = bindings.WrapEvent(@event);
            if (@event.Type == "error" && @event.CurrentTarget == bindings.Window && IsErrorEvent(wrapped))
            {
                // The window's onerror is an OnErrorEventHandler (HTML 8.1.8.1): called with message, filename, lineno, colno and
                // error of an ErrorEvent, and true cancels the event (#1402).
                var error = (ObjectInstance)wrapped;
                var handled = bindings._callListener(function, bindings.WrapTarget(@event.CurrentTarget),
                    [error.Get("message"), error.Get("filename"), error.Get("lineno"), error.Get("colno"), error.Get("error")]);
                if (handled is JsBoolean { } cancel && cancel.AsBoolean())
                {
                    @event.PreventDefault();
                }

                return;
            }

            var result = bindings._callListener(function, bindings.WrapTarget(@event.CurrentTarget), [wrapped]);
            if (@event is BeforeUnloadEvent beforeUnload)
            {
                // HTML "OnBeforeUnloadEventHandler": a returned value other than null and undefined cancels the event.
                if (result is not null && !result.IsUndefined() && !result.IsNull())
                {
                    beforeUnload.PreventDefault();
                    if (beforeUnload.ReturnValue.Length == 0)
                    {
                        beforeUnload.ReturnValue = TypeConverter.ToString(result);
                    }
                }

                return;
            }

            if (result is JsBoolean { } returned && !returned.AsBoolean())
            {
                @event.PreventDefault();
            }
        }
    }
}
