using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script.Bindings;
using JavaScriptParser = ManagedWebEngine.Script.Parser.JavaScriptParser;
using FunctionDeclaration = ManagedWebEngine.Script.Parser.FunctionDeclaration;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>An ErrorEvent (HTML 8.1.7.1): the error event of "report an exception" at the window, or one a script makes.</summary>
internal sealed class ErrorEventData(string type) : Event(type)
{
    public string Message { get; init; } = string.Empty;

    public string Filename { get; init; } = string.Empty;

    public uint Lineno { get; init; }

    public uint Colno { get; init; }

    public object Error { get; init; } = null!;
}

/// <summary>
/// The event interfaces below Event (UI Events, HTML; #1475) as table rows over the DOM's own event classes, and the event
/// handlers (HTML 8.1.8): the <c>on*</c> attributes of the window (and of HTMLElement and Document once the DOM core defines
/// them) and the handler content attributes, compiled on first use after the host's CSP check.
/// </summary>
internal sealed partial class DomBindings
{
    // HTML "report an exception" does not report again while it reports (an error of an error handler).
    private bool _reportingException;

    /// <summary>
    /// HTML "report an exception" (8.1.4.6) for an exception no script caught: of a script, of a callback the host runs (a
    /// timer, a frame, an observer's, an idle callback) and of an event listener or handler (#1475). A cancelable ErrorEvent
    /// at the window, so window.onerror and the error listeners (testharness.js's) see it. The error of a script of another
    /// origin is muted ("Script error.", no position, error null), so a page cannot read a cross-origin script's content
    /// from it. The console report stays the host's (from the script's result, or Host.ReportError), as for Jint.
    /// </summary>
    public void ReportUncaught(object thrown, ScriptError error)
    {
        if (_reportingException)
        {
            return;
        }

        var muted = !SameOriginAsDocument(error.Url);
        _reportingException = true;
        try
        {
            Realm.RunCallback(() => Window.DispatchEvent(new ErrorEventData("error")
            {
                Cancelable = true, IsTrusted = true,
                Message = muted ? "Script error." : error.Message.StartsWith("Uncaught ", StringComparison.Ordinal) ? error.Message : "Uncaught " + error.Message,
                Filename = muted ? string.Empty : error.Url, Lineno = muted ? 0 : (uint)Math.Max(0, error.Line),
                Colno = muted ? 0 : (uint)Math.Max(0, error.Column), Error = muted ? null! : thrown,
            }));
        }
        finally
        {
            _reportingException = false;
        }
    }

    /// <summary>Whether a script URL has the document's origin (an opaque one only with the same scheme, as Jint's history check).</summary>
    private bool SameOriginAsDocument(string scriptUrl)
    {
        if (DocumentUrlParsed() is not { } document || !Url.TryParse(scriptUrl, document, out var script))
        {
            return false;
        }

        var origin = UrlRules.Origin(script!);
        return origin == UrlRules.Origin(document) && (origin != "null" || script!.Scheme == document.Scheme);
    }

    /// <summary>
    /// reportError(e) (HTML 8.1.4.6): a cancelable ErrorEvent at the window; when nobody cancels it, the host's report of an
    /// uncaught exception, as in Jint.
    /// </summary>
    private object ReportError(object[] args)
    {
        WebIdl.Require(args, 1, "Window", "reportError");
        var error = Realm.ErrorFor(args[0]);
        var @event = new ErrorEventData("error")
        {
            Cancelable = true, Message = "Uncaught " + Realm.SafeText(args[0]), Filename = error.Url, Error = args[0],
        };
        if (Window.DispatchEvent(@event))
        {
            Host.ReportError(error);
        }

        return Undefined.Value;
    }

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EventTarget, Dictionary<string, HandlerListener>> _handlers = new();

    // The state of each PopStateEvent as a script value (PopStateEvent.state).
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<PopStateEvent, object> _popStates = new();

    private static string EventInterfaceNameOf(Event @event) => @event switch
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
        ErrorEventData => "ErrorEvent",
        MediaQueryListEventData => "MediaQueryListEvent",
        PictureInPictureEvent => "PictureInPictureEvent",
        _ => "Event",
    };

    /// <summary>The members of EventInit every event dictionary inherits.</summary>
    private static (string Type, JsObject? Init, bool Bubbles, bool Cancelable, bool Composed) EventInit(object[] args, string name, string dictionary)
    {
        WebIdl.RequireConstruct(args, 1, name);
        var type = WebIdl.DomString(args[0]);
        var init = WebIdl.Dictionary(WebIdl.Arg(args, 1), name, "constructor", dictionary);
        return (type, init, WebIdl.Boolean(WebIdl.Member(init, "bubbles")), WebIdl.Boolean(WebIdl.Member(init, "cancelable")),
            WebIdl.Boolean(WebIdl.Member(init, "composed")));
    }

    /// <summary>The members of MouseEventInit (UI Events 3.5.1) every mouse event constructor reads, in one place.</summary>
    private readonly record struct MouseInit(EventTarget? View, int Detail, double ScreenX, double ScreenY, double ClientX, double ClientY,
        double PageX, double PageY, KeyModifiers Modifiers, int Button, int Buttons, EventTarget? RelatedTarget);

    private MouseInit MouseInitOf(JsObject? init, string name)
    {
        var clientX = WebIdl.NumberMember(init, "clientX");
        var clientY = WebIdl.NumberMember(init, "clientY");
        // A constructed event's page coordinates are its client coordinates plus the viewport's scroll position (CSSOM View 9).
        var viewport = Host.GetViewport();
        return new MouseInit(View(init, name), WebIdl.IntegerMember(init, "detail"), WebIdl.NumberMember(init, "screenX"),
            WebIdl.NumberMember(init, "screenY"), clientX, clientY, clientX + viewport.ScrollX, clientY + viewport.ScrollY, Modifiers(init),
            (short)WebIdl.IntegerMember(init, "button"), (ushort)WebIdl.IntegerMember(init, "buttons"), TargetMember(init, "relatedTarget", name));
    }

    private static KeyModifiers Modifiers(JsObject? init) =>
        (WebIdl.Boolean(WebIdl.Member(init, "shiftKey")) ? KeyModifiers.Shift : KeyModifiers.None)
        | (WebIdl.Boolean(WebIdl.Member(init, "ctrlKey")) ? KeyModifiers.Control : KeyModifiers.None)
        | (WebIdl.Boolean(WebIdl.Member(init, "altKey")) ? KeyModifiers.Alt : KeyModifiers.None)
        | (WebIdl.Boolean(WebIdl.Member(init, "metaKey")) ? KeyModifiers.Meta : KeyModifiers.None);

    /// <summary>An EventTarget? member of a dictionary (relatedTarget, view): null, or the event target a wrapper stands for.</summary>
    private EventTarget? TargetMember(JsObject? init, string member, string name)
    {
        var value = WebIdl.Member(init, member);
        if (value is Undefined or null)
        {
            return null;
        }

        if (ReferenceEquals(value, Realm.GlobalObject))
        {
            return Window;
        }

        return value is HostObject { Target: EventTarget target } wrapper && wrapper.Bindings == this
            ? target
            : throw Operations.TypeError($"Failed to construct '{name}': Failed to read the '{member}' property: The provided value is not of type 'EventTarget'.");
    }

    private EventTarget? View(JsObject? init, string name)
    {
        var view = TargetMember(init, "view", name);
        return view is null || ReferenceEquals(view, Window)
            ? view
            : throw Operations.TypeError($"Failed to construct '{name}': Failed to read the 'view' property: The provided value is not of type 'Window'.");
    }

    private static object ModifierState(KeyModifiers modifiers, object[] args)
    {
        var key = args.Length > 0 ? WebIdl.DomString(args[0]) : string.Empty;
        return key switch
        {
            "Shift" => modifiers.HasFlag(KeyModifiers.Shift),
            "Control" => modifiers.HasFlag(KeyModifiers.Control),
            "Alt" => modifiers.HasFlag(KeyModifiers.Alt),
            "Meta" => modifiers.HasFlag(KeyModifiers.Meta),
            _ => false,
        };
    }

    private IEnumerable<AttributeMember> ModifierAttributes<T>(Func<T, KeyModifiers> modifiers)
        where T : class =>
    [
        new AttributeMember("shiftKey", self => modifiers(This<T>(self)).HasFlag(KeyModifiers.Shift)),
        new AttributeMember("ctrlKey", self => modifiers(This<T>(self)).HasFlag(KeyModifiers.Control)),
        new AttributeMember("altKey", self => modifiers(This<T>(self)).HasFlag(KeyModifiers.Alt)),
        new AttributeMember("metaKey", self => modifiers(This<T>(self)).HasFlag(KeyModifiers.Meta)),
    ];

    private IEnumerable<InterfaceDefinition> EventInterfaces()
    {
        yield return new InterfaceDefinition("CustomEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "CustomEvent", "CustomEventInit");
            var detail = WebIdl.Member(init, "detail");
            return new CustomEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, Detail = detail is Undefined ? null : detail };
        },
        [
            new AttributeMember("detail", self => This<CustomEvent>(self).Detail ?? null!),
            new OperationMember("initCustomEvent", 1, (self, args) =>
            {
                var @event = This<CustomEvent>(self);
                WebIdl.Require(args, 1, "CustomEvent", "initCustomEvent");
                // DOM 2.4: nothing changes while the event is dispatched; otherwise type, flags and detail are set again.
                if (!@event.Dispatching)
                {
                    @event.InitEvent(WebIdl.DomString(args[0]), WebIdl.Boolean(WebIdl.Arg(args, 1)), WebIdl.Boolean(WebIdl.Arg(args, 2)));
                    @event.Detail = WebIdl.Arg(args, 3) is Undefined ? null : args[3];
                }

                return Undefined.Value;
            }),
        ]);
        yield return new InterfaceDefinition("UIEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "UIEvent", "UIEventInit");
            return new UIEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "UIEvent"), Detail = WebIdl.IntegerMember(init, "detail") };
        },
        [
            new AttributeMember("view", self => Wrap(This<UIEvent>(self).View)),
            new AttributeMember("detail", self => (double)This<UIEvent>(self).Detail),
            new AttributeMember("which", self => This<UIEvent>(self) switch
            {
                KeyboardEvent key => (double)LegacyKeys.KeyCode(key.Key),
                MouseEvent mouse => (double)(mouse.Button + 1),
                _ => 0.0,
            }),
        ]);
        yield return new InterfaceDefinition("MouseEvent", "UIEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "MouseEvent", "MouseEventInit");
            var mouse = MouseInitOf(init, "MouseEvent");
            return new MouseEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = mouse.View, Detail = mouse.Detail, ScreenX = mouse.ScreenX, ScreenY = mouse.ScreenY, ClientX = mouse.ClientX,
                ClientY = mouse.ClientY, PageX = mouse.PageX, PageY = mouse.PageY, Modifiers = mouse.Modifiers, Button = mouse.Button,
                Buttons = mouse.Buttons, RelatedTarget = mouse.RelatedTarget,
            };
        },
        [
            new AttributeMember("screenX", self => This<MouseEvent>(self).ScreenX),
            new AttributeMember("screenY", self => This<MouseEvent>(self).ScreenY),
            new AttributeMember("clientX", self => This<MouseEvent>(self).ClientX),
            new AttributeMember("clientY", self => This<MouseEvent>(self).ClientY),
            new AttributeMember("x", self => This<MouseEvent>(self).ClientX),
            new AttributeMember("y", self => This<MouseEvent>(self).ClientY),
            new AttributeMember("pageX", self => This<MouseEvent>(self).PageX),
            new AttributeMember("pageY", self => This<MouseEvent>(self).PageY),
            new AttributeMember("offsetX", self => This<MouseEvent>(self).ClientX),
            new AttributeMember("offsetY", self => This<MouseEvent>(self).ClientY),
            new AttributeMember("movementX", self => Branded<MouseEvent>(self, 0.0)),
            new AttributeMember("movementY", self => Branded<MouseEvent>(self, 0.0)),
            new AttributeMember("button", self => (double)This<MouseEvent>(self).Button),
            new AttributeMember("buttons", self => (double)This<MouseEvent>(self).Buttons),
            new AttributeMember("relatedTarget", self => Wrap(This<MouseEvent>(self).RelatedTarget)),
            .. ModifierAttributes<MouseEvent>(mouse => mouse.Modifiers),
            new OperationMember("getModifierState", 1, (self, args) => ModifierState(This<MouseEvent>(self).Modifiers, args)),
        ]);
        // DragEvent (HTML 6.11.5), as Jint's (#1424, #1582): dataTransfer is the network bindings' DataTransfer over the drag data store.
        yield return new InterfaceDefinition("DragEvent", "MouseEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "DragEvent", "DragEventInit");
            var mouse = MouseInitOf(init, "DragEvent");
            return new DragEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = mouse.View, Detail = mouse.Detail, ScreenX = mouse.ScreenX, ScreenY = mouse.ScreenY, ClientX = mouse.ClientX,
                ClientY = mouse.ClientY, PageX = mouse.PageX, PageY = mouse.PageY, Modifiers = mouse.Modifiers, Button = mouse.Button,
                Buttons = mouse.Buttons, RelatedTarget = mouse.RelatedTarget,
                DataTransfer = WebIdl.Member(init, "dataTransfer") is { } data and not Undefined and not null ? DataTransfers?.UnwrapDataTransfer(data) : null,
            };
        },
        [
            new AttributeMember("dataTransfer", self => DataTransfers?.WrapDataTransfer(This<DragEvent>(self).DataTransfer) ?? null!),
        ]);
        yield return new InterfaceDefinition("PointerEvent", "MouseEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "PointerEvent", "PointerEventInit");
            var mouse = MouseInitOf(init, "PointerEvent");
            return new PointerEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = mouse.View, Detail = mouse.Detail, ScreenX = mouse.ScreenX, ScreenY = mouse.ScreenY, ClientX = mouse.ClientX,
                ClientY = mouse.ClientY, PageX = mouse.PageX, PageY = mouse.PageY, Modifiers = mouse.Modifiers, Button = mouse.Button,
                Buttons = mouse.Buttons, RelatedTarget = mouse.RelatedTarget,
                PointerId = WebIdl.IntegerMember(init, "pointerId"), Width = WebIdl.NumberMember(init, "width", 1), Height = WebIdl.NumberMember(init, "height", 1),
                Pressure = WebIdl.NumberMember(init, "pressure"), PointerType = WebIdl.StringMember(init, "pointerType"), IsPrimary = WebIdl.Boolean(WebIdl.Member(init, "isPrimary")),
            };
        },
        [
            new AttributeMember("pointerId", self => (double)This<PointerEvent>(self).PointerId),
            new AttributeMember("width", self => This<PointerEvent>(self).Width),
            new AttributeMember("height", self => This<PointerEvent>(self).Height),
            new AttributeMember("pressure", self => This<PointerEvent>(self).Pressure),
            new AttributeMember("pointerType", self => This<PointerEvent>(self).PointerType),
            new AttributeMember("isPrimary", self => This<PointerEvent>(self).IsPrimary),
        ]);
        yield return new InterfaceDefinition("WheelEvent", "MouseEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "WheelEvent", "WheelEventInit");
            var mouse = MouseInitOf(init, "WheelEvent");
            return new WheelEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = mouse.View, Detail = mouse.Detail, ScreenX = mouse.ScreenX, ScreenY = mouse.ScreenY, ClientX = mouse.ClientX,
                ClientY = mouse.ClientY, PageX = mouse.PageX, PageY = mouse.PageY, Modifiers = mouse.Modifiers, Button = mouse.Button,
                Buttons = mouse.Buttons, RelatedTarget = mouse.RelatedTarget,
                DeltaX = WebIdl.NumberMember(init, "deltaX"), DeltaY = WebIdl.NumberMember(init, "deltaY"), DeltaZ = WebIdl.NumberMember(init, "deltaZ"), DeltaMode = (WheelDeltaUnit)WebIdl.IntegerMember(init, "deltaMode"),
            };
        },
        [
            new AttributeMember("deltaX", self => This<WheelEvent>(self).DeltaX),
            new AttributeMember("deltaY", self => This<WheelEvent>(self).DeltaY),
            new AttributeMember("deltaZ", self => This<WheelEvent>(self).DeltaZ),
            new AttributeMember("deltaMode", self => (double)This<WheelEvent>(self).DeltaMode),
            new ConstantMember("DOM_DELTA_PIXEL", 0),
            new ConstantMember("DOM_DELTA_LINE", 1),
            new ConstantMember("DOM_DELTA_PAGE", 2),
        ]);
        yield return new InterfaceDefinition("KeyboardEvent", "UIEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "KeyboardEvent", "KeyboardEventInit");
            return new KeyboardEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "KeyboardEvent"), Detail = WebIdl.IntegerMember(init, "detail"),
                Key = WebIdl.StringMember(init, "key"), Code = WebIdl.StringMember(init, "code"), Location = WebIdl.IntegerMember(init, "location"), Modifiers = Modifiers(init),
                Repeat = WebIdl.Boolean(WebIdl.Member(init, "repeat")), IsComposing = WebIdl.Boolean(WebIdl.Member(init, "isComposing")),
            };
        },
        [
            new AttributeMember("key", self => This<KeyboardEvent>(self).Key),
            new AttributeMember("code", self => This<KeyboardEvent>(self).Code),
            new AttributeMember("location", self => (double)This<KeyboardEvent>(self).Location),
            new AttributeMember("repeat", self => This<KeyboardEvent>(self).Repeat),
            new AttributeMember("isComposing", self => This<KeyboardEvent>(self).IsComposing),
            new AttributeMember("keyCode", self => (double)LegacyKeys.KeyCode(This<KeyboardEvent>(self).Key)),
            new AttributeMember("charCode", self => (double)LegacyKeys.CharCode(This<KeyboardEvent>(self).Type, This<KeyboardEvent>(self).Key)),
            .. ModifierAttributes<KeyboardEvent>(key => key.Modifiers),
            new OperationMember("getModifierState", 1, (self, args) => ModifierState(This<KeyboardEvent>(self).Modifiers, args)),
            new ConstantMember("DOM_KEY_LOCATION_STANDARD", 0),
            new ConstantMember("DOM_KEY_LOCATION_LEFT", 1),
            new ConstantMember("DOM_KEY_LOCATION_RIGHT", 2),
            new ConstantMember("DOM_KEY_LOCATION_NUMPAD", 3),
        ]);
        yield return new InterfaceDefinition("FocusEvent", "UIEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "FocusEvent", "FocusEventInit");
            return new FocusEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "FocusEvent"), Detail = WebIdl.IntegerMember(init, "detail"),
                RelatedTarget = TargetMember(init, "relatedTarget", "FocusEvent"),
            };
        },
        [
            new AttributeMember("relatedTarget", self => Wrap(This<FocusEvent>(self).RelatedTarget)),
        ]);
        yield return new InterfaceDefinition("InputEvent", "UIEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "InputEvent", "InputEventInit");
            var data = WebIdl.Member(init, "data");
            return new InputEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "InputEvent"), Detail = WebIdl.IntegerMember(init, "detail"),
                Data = data is Undefined or null ? null : WebIdl.DomString(data), InputType = WebIdl.StringMember(init, "inputType"),
                IsComposing = WebIdl.Boolean(WebIdl.Member(init, "isComposing")),
            };
        },
        [
            new AttributeMember("data", self => This<InputEvent>(self).Data ?? null!),
            new AttributeMember("inputType", self => This<InputEvent>(self).InputType),
            new AttributeMember("isComposing", self => This<InputEvent>(self).IsComposing),
        ]);
        yield return new InterfaceDefinition("CompositionEvent", "UIEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "CompositionEvent", "CompositionEventInit");
            return new CompositionEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "CompositionEvent"), Detail = WebIdl.IntegerMember(init, "detail"),
                Data = WebIdl.StringMember(init, "data"),
            };
        },
        [
            new AttributeMember("data", self => This<CompositionEvent>(self).Data),
        ]);
        yield return new InterfaceDefinition("PopStateEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "PopStateEvent", "PopStateEventInit");
            var state = WebIdl.Member(init, "state");
            var @event = new PopStateEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed };
            _popStates.Add(@event, state is Undefined ? null! : state);
            return @event;
        },
        [
            // state is the value itself (any): the given one, or once parsed from the history entry's text of a popstate the
            // engine fires; the same object on every read, apart from history.state's own cache.
            new AttributeMember("state", self =>
            {
                var @event = This<PopStateEvent>(self);
                return _popStates.GetValue(@event, key => key.State is { } text ? Realm.JsonParse(text) : null!);
            }),
        ]);
        yield return new InterfaceDefinition("HashChangeEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "HashChangeEvent", "HashChangeEventInit");
            return new HashChangeEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, OldUrl = WebIdl.StringMember(init, "oldURL"), NewUrl = WebIdl.StringMember(init, "newURL") };
        },
        [
            new AttributeMember("oldURL", self => This<HashChangeEvent>(self).OldUrl),
            new AttributeMember("newURL", self => This<HashChangeEvent>(self).NewUrl),
        ]);
        yield return new InterfaceDefinition("BeforeUnloadEvent", "Event", 0, null,
        [
            new AttributeMember("returnValue", self => This<BeforeUnloadEvent>(self).ReturnValue, (self, value) =>
            {
                var @event = This<BeforeUnloadEvent>(self);
                @event.ReturnValue = WebIdl.DomString(value);
                if (@event.ReturnValue.Length > 0)
                {
                    @event.PreventDefault();
                }
            }),
        ]);
        yield return new InterfaceDefinition("ErrorEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "ErrorEvent", "ErrorEventInit");
            var error = WebIdl.Member(init, "error");
            return new ErrorEventData(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, Message = WebIdl.StringMember(init, "message"),
                Filename = WebIdl.StringMember(init, "filename"), Lineno = (uint)WebIdl.IntegerMember(init, "lineno"),
                Colno = (uint)WebIdl.IntegerMember(init, "colno"), Error = error is Undefined ? null! : error,
            };
        },
        [
            new AttributeMember("message", self => This<ErrorEventData>(self).Message),
            new AttributeMember("filename", self => This<ErrorEventData>(self).Filename),
            new AttributeMember("lineno", self => (double)This<ErrorEventData>(self).Lineno),
            new AttributeMember("colno", self => (double)This<ErrorEventData>(self).Colno),
            new AttributeMember("error", self => This<ErrorEventData>(self).Error),
        ]);
        // ClipboardEvent (#1494): clipboardData is the network bindings' DataTransfer over the event's data, as in Jint.
        yield return new InterfaceDefinition("ClipboardEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "ClipboardEvent", "ClipboardEventInit");
            return new ClipboardEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed,
                ClipboardData = WebIdl.Member(init, "clipboardData") is { } data and not Undefined and not null ? DataTransfers?.UnwrapDataTransfer(data) : null,
            };
        },
        [
            new AttributeMember("clipboardData", self => DataTransfers?.WrapDataTransfer(This<ClipboardEvent>(self).ClipboardData) ?? null!),
        ]);
        yield return new InterfaceDefinition("ToggleEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "ToggleEvent", "ToggleEventInit");
            return new ToggleEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, OldState = WebIdl.StringMember(init, "oldState"), NewState = WebIdl.StringMember(init, "newState") };
        },
        [
            new AttributeMember("oldState", self => This<ToggleEvent>(self).OldState),
            new AttributeMember("newState", self => This<ToggleEvent>(self).NewState),
        ]);
    }

    // ----- Event handlers -----

    /// <summary>
    /// The <c>on*</c> attributes of the window and of HTMLElement and Document (when the DOM core has defined them), and the
    /// handler content attributes of the document: those already there in tree order, later ones as they are set.
    /// </summary>
    private void SetUpEventHandlers()
    {
        foreach (var type in EventHandlerNames.Events)
        {
            var property = "on" + type;
            DefineMembers(Realm.GlobalObject,
                [new AttributeMember(property, _ => GetHandler(Window, type), (_, value) => SetHandler(Window, type, value))], null);
            if (EventHandlerNames.WindowOnly.Contains(type))
            {
                continue;
            }

            foreach (var name in (string[])["HTMLElement", "Document"])
            {
                if (_prototypes.TryGetValue(name, out var prototype))
                {
                    DefineMembers(prototype,
                    [
                        new AttributeMember(property, self => GetHandler(HandlerTarget(This<Node>(self), type), type),
                            (self, value) => SetHandler(HandlerTarget(This<Node>(self), type), type, value)),
                    ], null);
                }
            }
        }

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
        node is Element { IsHtml: true, LocalName: "body" or "frameset" } && EventHandlerNames.WindowReflecting.Contains(type) ? Window : node;

    private void HandlerAttributeChanged(Element element, string name, string? value)
    {
        if (EventHandlerNames.EventOfAttribute(name) is not { } type)
        {
            return;
        }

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

    private object GetHandler(EventTarget target, string type) =>
        _handlers.TryGetValue(target, out var handlers) && handlers.TryGetValue(type, out var handler)
            ? Compile(handler) ?? null!
            : null!;

    private void SetHandler(EventTarget target, string type, object value)
    {
        // An EventHandler is a nullable callback function (WebIDL [LegacyTreatNonObjectAsNull]): anything but an object is null.
        if (value is not JsObject function)
        {
            Deactivate(target, type);
            return;
        }

        var handler = Activate(target, type);
        handler.Function = function;
        handler.Body = null;
    }

    // HTML "event handler": the first value registers one listener, which stays in place while the value changes.
    private HandlerListener Activate(EventTarget target, string type)
    {
        var handlers = _handlers.GetOrCreateValue(target);
        if (!handlers.TryGetValue(type, out var handler))
        {
            handler = new HandlerListener(this);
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
    /// The handler's function: an attribute's body is compiled on first use into <c>function (event) { body }</c> with the
    /// document and the element in its scope (HTML "getting the current value of the event handler"), once the host's CSP
    /// check allows it. A body that does not parse on its own as a function body is reported and leaves no handler.
    /// </summary>
    private JsObject? Compile(HandlerListener handler)
    {
        if (handler.Body is not { } body || handler.Owner is not { } owner)
        {
            return handler.Function;
        }

        handler.Body = null;
        handler.Function = null;
        if (!Host.AllowsEventHandlerAttribute(owner, body))
        {
            return null;
        }

        // The body must be a function body on its own: spliced into a function, it must leave exactly that function, so a
        // body that closes the function early (e.g. "}; run(); function x() {") is a syntax error and never runs.
        var check = JavaScriptParser.ParseScript($"function handler(event) {{\n{body}\n}}");
        if (check.Program is not { Body: [FunctionDeclaration] })
        {
            Host.Console(ScriptConsoleLevel.Error, $"Uncaught SyntaxError: {check.Error?.Message ?? "The event handler is not a valid function body."}",
                Document.Url.Href, 0);
            return null;
        }

        try
        {
            var factory = Realm.HandlerEval(
                $"(function (element, document) {{ with (document) {{ with (element) {{ return function (event) {{\n{body}\n}}; }} }} }})");
            handler.Function = (factory as JsFunction)?.Call(Undefined.Value, [Wrap(owner), Wrap(Document)]) as JsObject;
        }
        catch (JsThrow thrown)
        {
            Host.Console(ScriptConsoleLevel.Error, "Uncaught " + Operations.ToString(thrown.Value), Document.Url.Href, 0);
        }

        return handler.Function;
    }

    /// <summary>The listener of one event handler: calls the handler's current function; a return value of false cancels the event.</summary>
    private sealed class HandlerListener(DomBindings bindings) : IEventListener
    {
        public JsObject? Function { get; set; }

        public string? Body { get; set; }

        public Element? Owner { get; set; }

        public void HandleEvent(Event @event) => bindings.Realm.RunCallback(() =>
        {
            if (bindings.Compile(this) is not JsFunction function)
            {
                return Undefined.Value;
            }

            if (@event is ErrorEventData { Type: "error" } error && ReferenceEquals(@event.CurrentTarget, bindings.Window))
            {
                // The window's onerror is an OnErrorEventHandler (HTML 8.1.8.1): called with message, filename, lineno, colno and
                // error of an ErrorEvent, and true cancels the event.
                var handled = function.Call(bindings.Realm.GlobalObject,
                    [error.Message, error.Filename, (double)error.Lineno, (double)error.Colno, error.Error]);
                if (handled is true)
                {
                    @event.PreventDefault();
                }

                return Undefined.Value;
            }

            var result = function.Call(bindings.Wrap(@event.CurrentTarget), [bindings.Wrap(@event)]);
            if (@event is BeforeUnloadEvent beforeUnload)
            {
                // HTML "OnBeforeUnloadEventHandler": a returned value other than null and undefined cancels the event.
                if (result is not (Undefined or null))
                {
                    beforeUnload.PreventDefault();
                    if (beforeUnload.ReturnValue.Length == 0)
                    {
                        beforeUnload.ReturnValue = Operations.ToString(result);
                    }
                }
            }
            else if (result is false)
            {
                @event.PreventDefault();
            }

            return Undefined.Value;
        });
    }
}
