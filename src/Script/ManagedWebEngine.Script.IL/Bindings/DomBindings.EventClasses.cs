using ManagedWebEngine.Dom;
using JavaScriptParser = ManagedWebEngine.Script.Parser.JavaScriptParser;
using FunctionDeclaration = ManagedWebEngine.Script.Parser.FunctionDeclaration;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The event interfaces below Event (UI Events, HTML; #1475) as table rows over the DOM's own event classes, and the event
/// handlers (HTML 8.1.8): the <c>on*</c> attributes of the window (and of HTMLElement and Document once the DOM core defines
/// them) and the handler content attributes, compiled on first use after the host's CSP check.
/// </summary>
internal sealed partial class DomBindings
{
    /// <summary>The event handlers of the engine's events and the common ones of GlobalEventHandlers (as Jint's).</summary>
    private static readonly string[] HandlerEvents =
    [
        "abort", "auxclick", "beforeinput", "beforetoggle", "beforeunload", "blur", "cancel", "change", "click", "close", "contextmenu", "copy", "cut", "dblclick", "drag", "dragend", "dragenter", "dragleave", "dragover", "dragstart", "drop",
        "error", "focus", "hashchange", "input", "invalid",
        "keydown", "keypress", "keyup", "load", "message", "mousedown", "mouseenter", "mouseleave", "mousemove", "mouseout", "mouseover",
        "mouseup", "pagehide", "pageshow", "paste", "pointercancel", "pointerdown", "pointerenter", "pointerleave", "pointermove", "pointerout", "pointerover",
        "pointerup", "popstate", "reset", "resize", "scroll", "scrollend", "selectionchange", "selectstart", "storage", "submit", "unload", "wheel",
    ];

    /// <summary>The handlers of body (and frameset) that are the window's (HTML "window-reflecting body element event handler set").</summary>
    private static readonly HashSet<string> WindowReflecting = new(StringComparer.Ordinal)
    {
        "beforeunload", "blur", "error", "focus", "hashchange", "load", "message", "pagehide", "pageshow", "popstate", "resize", "scroll", "storage", "unload",
    };

    /// <summary>The handlers only the window (and body) has (HTML WindowEventHandlers), not every element and the document.</summary>
    private static readonly HashSet<string> WindowOnly = new(StringComparer.Ordinal)
    {
        "beforeunload", "hashchange", "message", "pagehide", "pageshow", "popstate", "storage", "unload",
    };

    private static readonly HashSet<string> HandlerEventSet = new(HandlerEvents, StringComparer.Ordinal);

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<EventTarget, Dictionary<string, EventHandler>> _handlers = new();

    private static string EventInterfaceNameOf(Event @event) => @event switch
    {
        PointerEvent => "PointerEvent",
        WheelEvent => "WheelEvent",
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

    private static double Number(JsObject? init, string member, double fallback = 0) =>
        WebIdl.Member(init, member) is Undefined ? fallback : Operations.ToNumber(WebIdl.Member(init, member));

    private static int Integer(JsObject? init, string member) =>
        WebIdl.Member(init, member) is Undefined ? 0 : Operations.ToInt32(WebIdl.Member(init, member));

    private static string Text(JsObject? init, string member, string fallback = "") =>
        WebIdl.Member(init, member) is Undefined ? fallback : WebIdl.DomString(WebIdl.Member(init, member));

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
                @event.InitEvent(WebIdl.DomString(args[0]), WebIdl.Boolean(WebIdl.Arg(args, 1)), WebIdl.Boolean(WebIdl.Arg(args, 2)));
                return Undefined.Value;
            }),
        ]);
        yield return new InterfaceDefinition("UIEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "UIEvent", "UIEventInit");
            return new UIEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "UIEvent"), Detail = Integer(init, "detail") };
        },
        [
            new AttributeMember("view", self => Wrap(This<UIEvent>(self).View)),
            new AttributeMember("detail", self => (double)This<UIEvent>(self).Detail),
            new AttributeMember("which", self => This<UIEvent>(self) switch
            {
                KeyboardEvent => 0.0,
                MouseEvent mouse => (double)(mouse.Button + 1),
                _ => 0.0,
            }),
        ]);
        yield return new InterfaceDefinition("MouseEvent", "UIEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "MouseEvent", "MouseEventInit");
            return new MouseEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "MouseEvent"), Detail = Integer(init, "detail"),
                ScreenX = Number(init, "screenX"), ScreenY = Number(init, "screenY"), ClientX = Number(init, "clientX"), ClientY = Number(init, "clientY"),
                PageX = Number(init, "clientX"), PageY = Number(init, "clientY"), Modifiers = Modifiers(init), Button = (short)Integer(init, "button"),
                Buttons = (ushort)Integer(init, "buttons"), RelatedTarget = TargetMember(init, "relatedTarget", "MouseEvent"),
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
            new AttributeMember("movementX", self => This<MouseEvent>(self) is var _ ? 0.0 : 0.0),
            new AttributeMember("movementY", self => This<MouseEvent>(self) is var _ ? 0.0 : 0.0),
            new AttributeMember("button", self => (double)This<MouseEvent>(self).Button),
            new AttributeMember("buttons", self => (double)This<MouseEvent>(self).Buttons),
            new AttributeMember("relatedTarget", self => Wrap(This<MouseEvent>(self).RelatedTarget)),
            .. ModifierAttributes<MouseEvent>(mouse => mouse.Modifiers),
            new OperationMember("getModifierState", 1, (self, args) => ModifierState(This<MouseEvent>(self).Modifiers, args)),
        ]);
        yield return new InterfaceDefinition("PointerEvent", "MouseEvent", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "PointerEvent", "PointerEventInit");
            return new PointerEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "PointerEvent"), Detail = Integer(init, "detail"),
                ScreenX = Number(init, "screenX"), ScreenY = Number(init, "screenY"), ClientX = Number(init, "clientX"), ClientY = Number(init, "clientY"),
                PageX = Number(init, "clientX"), PageY = Number(init, "clientY"), Modifiers = Modifiers(init), Button = (short)Integer(init, "button"),
                Buttons = (ushort)Integer(init, "buttons"), RelatedTarget = TargetMember(init, "relatedTarget", "PointerEvent"),
                PointerId = Integer(init, "pointerId"), Width = Number(init, "width", 1), Height = Number(init, "height", 1),
                Pressure = Number(init, "pressure"), PointerType = Text(init, "pointerType"), IsPrimary = WebIdl.Boolean(WebIdl.Member(init, "isPrimary")),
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
            return new WheelEvent(type)
            {
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "WheelEvent"), Detail = Integer(init, "detail"),
                ScreenX = Number(init, "screenX"), ScreenY = Number(init, "screenY"), ClientX = Number(init, "clientX"), ClientY = Number(init, "clientY"),
                PageX = Number(init, "clientX"), PageY = Number(init, "clientY"), Modifiers = Modifiers(init), Button = (short)Integer(init, "button"),
                Buttons = (ushort)Integer(init, "buttons"), RelatedTarget = TargetMember(init, "relatedTarget", "WheelEvent"),
                DeltaX = Number(init, "deltaX"), DeltaY = Number(init, "deltaY"), DeltaZ = Number(init, "deltaZ"), DeltaMode = (WheelDeltaUnit)Integer(init, "deltaMode"),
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
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "KeyboardEvent"), Detail = Integer(init, "detail"),
                Key = Text(init, "key"), Code = Text(init, "code"), Location = Integer(init, "location"), Modifiers = Modifiers(init),
                Repeat = WebIdl.Boolean(WebIdl.Member(init, "repeat")), IsComposing = WebIdl.Boolean(WebIdl.Member(init, "isComposing")),
            };
        },
        [
            new AttributeMember("key", self => This<KeyboardEvent>(self).Key),
            new AttributeMember("code", self => This<KeyboardEvent>(self).Code),
            new AttributeMember("location", self => (double)This<KeyboardEvent>(self).Location),
            new AttributeMember("repeat", self => This<KeyboardEvent>(self).Repeat),
            new AttributeMember("isComposing", self => This<KeyboardEvent>(self).IsComposing),
            new AttributeMember("keyCode", self => This<KeyboardEvent>(self).Key is [var c] && char.IsAsciiLetterOrDigit(c) ? (double)char.ToUpperInvariant(c) : 0.0),
            new AttributeMember("charCode", self => This<KeyboardEvent>(self) is { Type: "keypress", Key: [var c] } ? (double)c : 0.0),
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
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "FocusEvent"), Detail = Integer(init, "detail"),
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
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "InputEvent"), Detail = Integer(init, "detail"),
                Data = data is Undefined or null ? null : WebIdl.DomString(data), InputType = Text(init, "inputType"),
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
                Bubbles = bubbles, Cancelable = cancelable, Composed = composed, View = View(init, "CompositionEvent"), Detail = Integer(init, "detail"),
                Data = Text(init, "data"),
            };
        },
        [
            new AttributeMember("data", self => This<CompositionEvent>(self).Data),
        ]);
        yield return new InterfaceDefinition("PopStateEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "PopStateEvent", "PopStateEventInit");
            return new PopStateEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, State = SerializeState(WebIdl.Member(init, "state")) };
        },
        [
            new AttributeMember("state", self => ParseState(This<PopStateEvent>(self).State)),
        ]);
        yield return new InterfaceDefinition("HashChangeEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "HashChangeEvent", "HashChangeEventInit");
            return new HashChangeEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, OldUrl = Text(init, "oldURL"), NewUrl = Text(init, "newURL") };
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
        yield return new InterfaceDefinition("ToggleEvent", "Event", 1, args =>
        {
            var (type, init, bubbles, cancelable, composed) = EventInit(args, "ToggleEvent", "ToggleEventInit");
            return new ToggleEvent(type) { Bubbles = bubbles, Cancelable = cancelable, Composed = composed, OldState = Text(init, "oldState"), NewState = Text(init, "newState") };
        },
        [
            new AttributeMember("oldState", self => This<ToggleEvent>(self).OldState),
            new AttributeMember("newState", self => This<ToggleEvent>(self).NewState),
        ]);
    }

    // ----- Event handlers -----

    /// <summary>
    /// The <c>on*</c> attributes of the window, of HTMLElement and Document (when the DOM core has defined them) and of
    /// AbortSignal's onabort, and the handler content attributes of the document: those already there in tree order, later
    /// ones as they are set.
    /// </summary>
    private void SetUpEventHandlers()
    {
        foreach (var type in HandlerEvents)
        {
            var property = "on" + type;
            DefineMembers(Realm.GlobalObject,
                [new AttributeMember(property, _ => GetHandler(Window, type), (_, value) => SetHandler(Window, type, value))], null);
            if (WindowOnly.Contains(type))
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
    /// The handler's function: an attribute's body is compiled on first use into <c>function (event) { body }</c> with the
    /// document and the element in its scope (HTML "getting the current value of the event handler"), once the host's CSP
    /// check allows it. A body that does not parse on its own as a function body is reported and leaves no handler.
    /// </summary>
    private JsObject? Compile(EventHandler handler)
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
    private sealed class EventHandler(DomBindings bindings) : IEventListener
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
