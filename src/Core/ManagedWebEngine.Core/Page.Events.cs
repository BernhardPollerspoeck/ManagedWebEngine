using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The DOM events of the input messages (UI Events, Pointer Events): the page fires them before its default actions and
/// leaves out the default action of an event a listener canceled. A default action added later (form submit) checks
/// <see cref="Event.DefaultPrevented"/> the same way.
/// </summary>
internal sealed partial class Page
{
    private Element? _downTarget;
    private BrowsingContext? _downContext;
    private Element? _lastClickTarget;
    private long _lastClickTime;
    private Primitives.Point _lastClickPoint;
    private int _clickCount;
    private bool _suppressText;

    /// <summary>The microtasks the listeners of an input message queued, in every context of the page.</summary>
    public void RunMicrotasks()
    {
        foreach (var context in _top.Descendants())
        {
            context.Scripts?.RunMicrotasks();
        }
    }

    /// <summary>The element events of a hit node go to: the node itself, or the parent element of a text node.</summary>
    private static Element? EventElement(Node? node) => node as Element ?? node?.ParentElement;

    /// <summary>The pointer's position in the viewport of <paramref name="context"/>, CSS px.</summary>
    private Primitives.Point ClientPoint(BrowsingContext context, float deviceX, float deviceY)
    {
        var origin = ViewportOrigin(context) ?? default;
        return new Primitives.Point(deviceX / DeviceScale - origin.X, deviceY / DeviceScale - origin.Y);
    }

    private static KeyModifiers ModifiersOf(Modifiers modifiers) => (KeyModifiers)(int)modifiers;

    private static int ButtonOf(MouseButton button) => button switch
    {
        MouseButton.Middle => 1,
        MouseButton.Right => 2,
        MouseButton.Back => 3,
        MouseButton.Forward => 4,
        _ => 0,
    };

    /// <summary>Fires a mouse event (or, with <paramref name="pointer"/>, the pointer event) of the pointer message; false if canceled.</summary>
    private bool FireMouse(BrowsingContext context, Element? target, string type, PointerInput input, int detail = 0, bool pointer = false)
    {
        if (target is null)
        {
            return true;
        }

        var client = ClientPoint(context, input.X, input.Y);
        var page = new Primitives.Point(client.X + context.Scroll.X, client.Y + context.Scroll.Y);
        var view = target.NodeDocument.DefaultView;
        // A move has no changed button: button is 0 for it, as for the main button (UI Events).
        var button = input.Action == PointerAction.Move ? 0 : ButtonOf(input.Button);
        MouseEvent @event = pointer
            ? new PointerEvent(type)
            {
                Bubbles = true, Cancelable = true, Composed = true, View = view, Detail = detail, IsTrusted = true,
                ScreenX = input.X / DeviceScale, ScreenY = input.Y / DeviceScale, ClientX = client.X, ClientY = client.Y,
                PageX = page.X, PageY = page.Y, Modifiers = ModifiersOf(input.Modifiers), Button = button,
                Buttons = (int)input.Buttons, PointerId = 1, PointerType = "mouse", IsPrimary = true,
                Pressure = input.Buttons == MouseButtons.None ? 0 : 0.5,
            }
            : new MouseEvent(type)
            {
                Bubbles = true, Cancelable = true, Composed = true, View = view, Detail = detail, IsTrusted = true,
                ScreenX = input.X / DeviceScale, ScreenY = input.Y / DeviceScale, ClientX = client.X, ClientY = client.Y,
                PageX = page.X, PageY = page.Y, Modifiers = ModifiersOf(input.Modifiers), Button = button,
                Buttons = (int)input.Buttons,
            };
        return target.DispatchEvent(@event);
    }

    /// <summary>
    /// pointerdown and mousedown (none if pointerdown was canceled, Pointer Events "prevent compatibility mouse events");
    /// returns false if the mousedown was canceled, which holds back its default actions (focus, selection, caret).
    /// </summary>
    private bool FireDown(BrowsingContext context, Element? target, PointerInput input)
    {
        _downTarget = target;
        _downContext = context;
        if (!FireMouse(context, target, "pointerdown", input, pointer: true))
        {
            return true;
        }

        return FireMouse(context, target, "mousedown", input, detail: NextClickCount(target, input, peek: true));
    }

    /// <summary>
    /// pointerup and mouseup, then for the main button click (and dblclick on every second click) at the nearest common
    /// ancestor of the press and release targets, for the secondary button contextmenu. Returns false if the click was
    /// canceled, so the link is not followed.
    /// </summary>
    private bool FireUp(BrowsingContext context, Element? target, PointerInput input)
    {
        if (FireMouse(context, target, "pointerup", input, pointer: true))
        {
            FireMouse(context, target, "mouseup", input);
        }

        var down = _downContext == context ? _downTarget : null;
        _downTarget = null;
        _downContext = null;
        if (input.Button == MouseButton.Right)
        {
            // A contextmenu the page did not cancel opens the host's menu (#1296).
            if (FireMouse(context, target, "contextmenu", input))
            {
                RequestContextMenu(context, target, input.X, input.Y);
            }

            return true;
        }

        if (input.Button != MouseButton.Left || CommonAncestor(down, target) is not { } clicked)
        {
            return true;
        }

        var count = NextClickCount(clicked, input, peek: false);
        var notCanceled = FireMouse(context, clicked, "click", input, detail: count);
        if (count % 2 == 0)
        {
            FireMouse(context, clicked, "dblclick", input, detail: count);
        }

        return notCanceled;
    }

    /// <summary>
    /// The click count of a click at <paramref name="target"/>: one more than the last on the same element within the
    /// double-click time and distance of the selection (<see cref="DoubleClickMs"/>, <see cref="DoubleClickDistance"/>).
    /// </summary>
    private int NextClickCount(Element? target, PointerInput input, bool peek)
    {
        var point = new Primitives.Point(input.X, input.Y);
        var count = target is not null && target == _lastClickTarget && input.TimestampMs - _lastClickTime <= DoubleClickMs
                    && Math.Abs(point.X - _lastClickPoint.X) <= DoubleClickDistance && Math.Abs(point.Y - _lastClickPoint.Y) <= DoubleClickDistance
            ? _clickCount + 1
            : 1;
        if (!peek)
        {
            _clickCount = count;
            _lastClickTarget = target;
            _lastClickTime = input.TimestampMs;
            _lastClickPoint = point;
        }

        return count;
    }

    private static Element? CommonAncestor(Element? first, Element? second)
    {
        for (var a = first; a is not null; a = a.ParentElement)
        {
            for (var b = second; b is not null; b = b.ParentElement)
            {
                if (a == b)
                {
                    return a;
                }
            }
        }

        return null;
    }

    /// <summary>The target of key events in <paramref name="context"/>: the focused element, else the body, else the document element.</summary>
    private static EventTarget? KeyTarget(BrowsingContext context) =>
        context.Input.Focused ?? (EventTarget?)Body(context.Document) ?? context.Document?.DocumentElement ?? (EventTarget?)context.Document;

    private static Element? Body(Document? document)
    {
        for (var child = document?.DocumentElement?.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (child.IsHtml && child.LocalName == "body")
            {
                return child;
            }
        }

        return null;
    }

    /// <summary>Fires keydown or keyup; false if a listener canceled it. A canceled keydown also holds back the text it would type.</summary>
    private bool FireKey(BrowsingContext context, KeyInput key)
    {
        _suppressText = false;
        if (KeyTarget(context) is not { } target)
        {
            return true;
        }

        var down = key.Action == KeyAction.Down;
        // During an IME composition the keys are the IME's (UI Events 5.7.5): keydown has key "Process" (keyCode 229).
        var composing = Composing;
        var notCanceled = target.DispatchEvent(new KeyboardEvent(down ? "keydown" : "keyup")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, View = context.Document?.DefaultView,
            Key = composing && down ? "Process" : key.Key, Code = key.Code, Modifiers = ModifiersOf(key.Modifiers), Repeat = key.Repeat,
            IsComposing = composing,
        });
        _suppressText = down && !notCanceled;
        return notCanceled;
    }

    /// <summary>Fires wheel at the element under the pointer; false if canceled, so nothing scrolls.</summary>
    private bool FireWheel(BrowsingContext context, Element? target, WheelInput wheel)
    {
        if (target is null)
        {
            return true;
        }

        var client = ClientPoint(context, wheel.X, wheel.Y);
        // Pixel deltas arrive in device px; the event's are CSS px. Line and page deltas stay as they are.
        var scale = wheel.Mode == WheelDeltaMode.Pixel ? 1 / DeviceScale : 1;
        return target.DispatchEvent(new WheelEvent("wheel")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, View = target.NodeDocument.DefaultView,
            ScreenX = wheel.X / DeviceScale, ScreenY = wheel.Y / DeviceScale, ClientX = client.X, ClientY = client.Y,
            PageX = client.X + context.Scroll.X, PageY = client.Y + context.Scroll.Y, Modifiers = ModifiersOf(wheel.Modifiers),
            DeltaX = wheel.DeltaX * scale, DeltaY = wheel.DeltaY * scale, DeltaMode = (WheelDeltaUnit)(int)wheel.Mode,
        });
    }

    /// <summary>A synthetic click (Enter on a focused link): false if canceled.</summary>
    private static bool FireSyntheticClick(Element target) =>
        target.DispatchEvent(new MouseEvent("click")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, View = target.NodeDocument.DefaultView,
        });

    /// <summary>beforeinput at the text field about to take <paramref name="text"/>; false if canceled, so nothing is inserted.</summary>
    private static bool FireBeforeInput(Element field, string text, string inputType) =>
        field.DispatchEvent(new InputEvent("beforeinput")
        {
            Bubbles = true, Cancelable = true, Composed = true, IsTrusted = true, View = field.NodeDocument.DefaultView,
            Data = text, InputType = inputType,
        });
}
