namespace ManagedWebEngine.Dom;

/// <summary>
/// The callback of an event listener (DOM standard "event listener callback"): an object of the script layer, opaque to
/// the DOM, which only calls it. The script layer keeps one object per script function, so adding the same function twice
/// is the same listener. It reports what a script throws itself and must not let it reach the dispatch.
/// </summary>
public interface IEventListener
{
    void HandleEvent(Event @event);
}

/// <summary>The options of <see cref="EventTarget.AddEventListener"/> (DOM standard AddEventListenerOptions).</summary>
public readonly record struct EventListenerOptions(bool Capture = false, bool Once = false, bool Passive = false,
    AbortSignal? Signal = null);

/// <summary>
/// An event target (DOM standard 2.7): its listener list and the dispatch algorithm (2.9: capture, target and bubble
/// phases, stopPropagation, stopImmediatePropagation, once, passive, signal). The base class of <see cref="Node"/>; the
/// window is a plain event target (<see cref="Document.DefaultView"/>). Engine thread only.
/// </summary>
public class EventTarget
{
    private List<Listener>? _listeners;

    /// <summary>
    /// The script binding's wrapper of this target (design section 3.3): set once by the bindings, so the same target is
    /// always the same script object. The DOM stores it and never looks into it; no script engine type enters the DOM.
    /// </summary>
    public object? ScriptWrapper { get; set; }

    /// <summary>How many event listeners are registered here (all types).</summary>
    public int EventListenerCount => _listeners?.Count ?? 0;

    /// <summary>True if any listener for <paramref name="type"/> is registered here.</summary>
    public bool HasEventListener(string type) => _listeners?.Exists(listener => listener.Type == type) == true;

    /// <summary>
    /// "Add an event listener": nothing if <paramref name="callback"/> is null, the signal is already aborted, or a
    /// listener with the same type, callback and capture is registered already. An abort of the signal removes it.
    /// </summary>
    public void AddEventListener(string type, IEventListener? callback, EventListenerOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (callback is null || options.Signal is { Aborted: true })
        {
            return;
        }

        _listeners ??= [];
        if (_listeners.Exists(listener => listener.Type == type && listener.Callback == callback && listener.Capture == options.Capture))
        {
            return;
        }

        var added = new Listener(type, callback, options.Capture, options.Once, options.Passive);
        _listeners.Add(added);
        options.Signal?.AddAlgorithm(() => RemoveListener(added));
    }

    /// <summary>"Remove an event listener": the listener with the same type, callback and capture, if there is one.</summary>
    public void RemoveEventListener(string type, IEventListener? callback, bool capture = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (_listeners?.Find(listener => listener.Type == type && listener.Callback == callback && listener.Capture == capture)
            is { } found)
        {
            RemoveListener(found);
        }
    }

    /// <summary>
    /// Dispatches <paramref name="event"/> with this as its target (DOM standard "dispatch") and returns false if a
    /// listener canceled it. Throws <see cref="DomException"/> InvalidStateError if the event is being dispatched already.
    /// <see cref="Event.IsTrusted"/> is left as it is: events of the engine are created trusted, the script binding's
    /// <c>dispatchEvent</c> clears it first.
    /// </summary>
    public bool DispatchEvent(Event @event)
    {
        ArgumentNullException.ThrowIfNull(@event);
        if (@event.Dispatching)
        {
            throw new DomException("InvalidStateError", "The event is already being dispatched.");
        }

        if (!@event.Initialized)
        {
            throw new DomException("InvalidStateError", "The event provided is uninitialized.");
        }

        // The related target (mouse and focus events) is retargeted like the target (DOM standard "dispatch", steps 3-5): an
        // event whose related target is, from the target's tree, the target itself (a move inside one shadow host) is not
        // dispatched, and the path ends at a parent outside the target's tree that is the related target as seen from there.
        var originalRelated = @event.RelatedTargetSlot;
        var relatedShadow = originalRelated is not null
            && (this is Node { NodeDocument.HasShadowRoots: true } || originalRelated is Node { NodeDocument.HasShadowRoots: true });
        if (relatedShadow && Retarget(originalRelated!, this) == this && originalRelated != this)
        {
            return true;
        }

        @event.Dispatching = true;
        @event.Target = this;
        var path = new List<EventTarget>();
        @event.Path = path;
        // The standard's "target" of the path loop: it moves to each parent outside its tree (a host as the path leaves a
        // shadow tree), so its root is the tree the path is in.
        var targetRoot = (this as Node)?.GetRoot();
        for (EventTarget? target = this; target is not null; target = target.GetParent(@event))
        {
            if (relatedShadow && path.Count > 0 && target is Node parent && targetRoot is not null
                && !targetRoot.IsShadowIncludingInclusiveAncestorOf(parent))
            {
                if (Retarget(originalRelated!, parent) == parent)
                {
                    break;
                }

                targetRoot = parent.GetRoot();
            }

            path.Add(target);
        }

        // Retargeting (DOM standard "retarget"): each entry of the path sees the target as seen from its own tree. Only
        // paths through a shadow tree differ; for the others every entry's target is this.
        var targets = this is Node { NodeDocument.HasShadowRoots: true } ? RetargetedTargets(path) : null;
        EventTarget?[]? related = null;
        if (relatedShadow)
        {
            related = new EventTarget?[path.Count];
            for (var i = 0; i < path.Count; i++)
            {
                related[i] = Retarget(originalRelated!, path[i]);
            }
        }

        try
        {
            for (var i = path.Count - 1; i >= 0; i--)
            {
                @event.Target = targets?[i] ?? this;
                if (related is not null)
                {
                    @event.RelatedTargetSlot = related[i];
                }

                @event.EventPhase = targets is null ? (i == 0 ? EventPhase.AtTarget : EventPhase.Capturing)
                    : (targets[i] == path[i] ? EventPhase.AtTarget : EventPhase.Capturing);
                path[i].Invoke(@event, capturePhase: true);
            }

            for (var i = 0; i < path.Count; i++)
            {
                var atTarget = targets is null ? i == 0 : targets[i] == path[i];
                if (!atTarget && !@event.Bubbles)
                {
                    continue;
                }

                @event.Target = targets?[i] ?? this;
                if (related is not null)
                {
                    @event.RelatedTargetSlot = related[i];
                }

                @event.EventPhase = atTarget ? EventPhase.AtTarget : EventPhase.Bubbling;
                path[i].Invoke(@event, capturePhase: false);
            }
        }
        finally
        {
            // "Clear targets": an event whose target or related target stayed inside a shadow tree ends with neither.
            var clear = (targets is not null && targets[^1] is Node { ContainingShadowRoot: not null })
                || (related is not null && related[^1] is Node { ContainingShadowRoot: not null });
            if (targets is not null)
            {
                @event.Target = clear ? null : targets[^1];
            }

            if (related is not null)
            {
                @event.RelatedTargetSlot = clear ? null : related[^1];
            }

            @event.EventPhase = EventPhase.None;
            @event.CurrentTarget = null;
            @event.Path = null;
            @event.Dispatching = false;
            @event.StopPropagationFlag = false;
            @event.StopImmediatePropagationFlag = false;
        }

        return !@event.DefaultPrevented;
    }

    // The shadow-adjusted target of every entry of the path: the target retargeted against the entry.
    private EventTarget?[] RetargetedTargets(List<EventTarget> path)
    {
        var targets = new EventTarget?[path.Count];
        for (var i = 0; i < path.Count; i++)
        {
            targets[i] = Retarget(this, path[i]);
        }

        return targets;
    }

    /// <summary>
    /// The DOM standard's "retarget A against B": while A's root is a shadow root that is not a shadow-including inclusive
    /// ancestor of B, A becomes that root's host.
    /// </summary>
    public static EventTarget Retarget(EventTarget a, EventTarget b)
    {
        while (a is Node node && node.ContainingShadowRoot is { } root
               && !(b is Node other && root.IsShadowIncludingInclusiveAncestorOf(other)))
        {
            a = root.Host;
        }

        return a;
    }

    /// <summary>The standard's "get the parent": the next target of an event's path, null at its end.</summary>
    protected internal virtual EventTarget? GetParent(Event @event) => null;

    // "Inner invoke" on a clone of the list: listeners added during the dispatch do not run, removed ones do not either.
    private void Invoke(Event @event, bool capturePhase)
    {
        if (@event.StopPropagationFlag || _listeners is not { Count: > 0 } listeners)
        {
            return;
        }

        @event.CurrentTarget = this;
        foreach (var listener in listeners.ToArray())
        {
            if (listener.Removed || listener.Type != @event.Type || listener.Capture != capturePhase)
            {
                continue;
            }

            if (listener.Once)
            {
                RemoveListener(listener);
            }

            @event.InPassiveListener = listener.Passive;
            try
            {
                listener.Callback.HandleEvent(@event);
            }
            finally
            {
                @event.InPassiveListener = false;
            }

            if (@event.StopImmediatePropagationFlag)
            {
                return;
            }
        }
    }

    private void RemoveListener(Listener listener)
    {
        listener.Removed = true;
        _listeners?.Remove(listener);
    }

    private sealed class Listener(string type, IEventListener callback, bool capture, bool once, bool passive)
    {
        public string Type { get; } = type;

        public IEventListener Callback { get; } = callback;

        public bool Capture { get; } = capture;

        public bool Once { get; } = once;

        public bool Passive { get; } = passive;

        public bool Removed { get; set; }
    }
}

public abstract partial class Node
{
    /// <summary>
    /// A slotted node's parent is its slot, else its parent node; a document's is its window, except for <c>load</c> (HTML);
    /// a shadow root's is its host, unless the event is not composed and started in this shadow tree.
    /// </summary>
    protected internal override EventTarget? GetParent(Event @event)
    {
        if (AssignedSlot is { } slot)
        {
            return slot;
        }

        if (this is ShadowRoot shadow)
        {
            return !@event.Composed && @event.Path is [Node first, ..] && first.GetRoot() == shadow ? null : shadow.Host;
        }

        return ParentNode ?? (this is Document document && @event.Type != "load" ? document.DefaultView : null);
    }
}

public enum EventPhase
{
    None = 0,
    Capturing = 1,
    AtTarget = 2,
    Bubbling = 3,
}

/// <summary>
/// An event (DOM standard 2.2). Its attributes are set when it is created (the init dictionary) and do not change after,
/// except through the legacy <see cref="InitEvent"/> of an event <c>document.createEvent</c> made (#1517); the dispatch
/// sets target, currentTarget and eventPhase. Engine thread only.
/// </summary>
public class Event
{
    private static readonly long s_origin = System.Diagnostics.Stopwatch.GetTimestamp();

    private string _type;
    private bool _bubbles;
    private bool _cancelable;
    private bool _initialized = true;

    public Event(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        _type = type;
        TimeStamp = System.Diagnostics.Stopwatch.GetElapsedTime(s_origin).TotalMilliseconds;
    }

    public string Type => _type;

    public bool Bubbles { get => _bubbles; init => _bubbles = value; }

    public bool Cancelable { get => _cancelable; init => _cancelable = value; }

    /// <summary>
    /// The initialized flag (DOM standard 2.2): set for every constructed event; <c>document.createEvent</c> creates one
    /// without it, which <see cref="InitEvent"/> sets. An event without it cannot be dispatched.
    /// </summary>
    public bool Initialized { get => _initialized; init => _initialized = value; }

    public bool Composed { get; init; }

    /// <summary>True for events the engine fires from input and loading; false for events a script created or dispatched.</summary>
    public bool IsTrusted { get; set; }

    /// <summary>Milliseconds since the process's first event (a monotonic clock).</summary>
    public double TimeStamp { get; }

    public EventTarget? Target { get; internal set; }

    public EventTarget? CurrentTarget { get; internal set; }

    public EventPhase EventPhase { get; internal set; }

    /// <summary>The canceled flag: set by <see cref="PreventDefault"/> on a cancelable event outside a passive listener.</summary>
    public bool DefaultPrevented { get; private set; }

    /// <summary>True while the event is being dispatched.</summary>
    public bool Dispatching { get; internal set; }

    /// <summary>The script binding's wrapper of this event, as <see cref="EventTarget.ScriptWrapper"/>.</summary>
    public object? ScriptWrapper { get; set; }

    /// <summary>The legacy <c>cancelBubble</c>: true once propagation was stopped.</summary>
    public bool PropagationStopped => StopPropagationFlag;

    internal bool StopPropagationFlag { get; set; }

    internal bool StopImmediatePropagationFlag { get; set; }

    internal bool InPassiveListener { get; set; }

    internal List<EventTarget>? Path { get; set; }

    /// <summary>The related target of mouse and focus events, which the dispatch retargets; null for every other event.</summary>
    internal virtual EventTarget? RelatedTargetSlot { get => null; set { } }

    /// <summary>
    /// The legacy <c>initEvent(type, bubbles, cancelable)</c> (DOM standard 2.2, "initialize"): nothing while the event is
    /// dispatched; otherwise it sets the initialized flag, clears the propagation and canceled flags, isTrusted and the target,
    /// and sets type, bubbles and cancelable.
    /// </summary>
    public void InitEvent(string type, bool bubbles, bool cancelable)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (Dispatching)
        {
            return;
        }

        _initialized = true;
        StopPropagationFlag = false;
        StopImmediatePropagationFlag = false;
        DefaultPrevented = false;
        IsTrusted = false;
        Target = null;
        _type = type;
        _bubbles = bubbles;
        _cancelable = cancelable;
    }

    public void StopPropagation() => StopPropagationFlag = true;

    public void StopImmediatePropagation()
    {
        StopPropagationFlag = true;
        StopImmediatePropagationFlag = true;
    }

    public void PreventDefault()
    {
        if (Cancelable && !InPassiveListener)
        {
            DefaultPrevented = true;
        }
    }

    /// <summary>
    /// The event's path while it is dispatched, from the target to the window, without the nodes in closed shadow trees
    /// that the current target cannot see (DOM standard <c>composedPath()</c>); empty otherwise.
    /// </summary>
    public IReadOnlyList<EventTarget> ComposedPath()
    {
        if (Path is not { } path)
        {
            return [];
        }

        if (CurrentTarget is not Node current || !current.NodeDocument.HasShadowRoots)
        {
            return path.ToArray();
        }

        return path.Where(entry => entry is not Node node || !IsClosedShadowHidden(node, current)).ToArray();
    }

    // "Closed-shadow-hidden": A's root is a shadow root that is not a shadow-including inclusive ancestor of B, and it is
    // closed or its host is closed-shadow-hidden from B.
    private static bool IsClosedShadowHidden(Node a, Node b) =>
        a.ContainingShadowRoot is { } root && !root.IsShadowIncludingInclusiveAncestorOf(b)
        && (root.Mode == ShadowRootMode.Closed || IsClosedShadowHidden(root.Host, b));
}

/// <summary><c>popstate</c>: the state of the history entry the document went to, serialized as JSON (null for none).</summary>
public class PopStateEvent(string type) : Event(type)
{
    public string? State { get; init; }
}

/// <summary>
/// <c>beforeunload</c> (#1271), fired at the window before the document is left: a canceled event or a non-empty ReturnValue
/// asks the person whether to leave.
/// </summary>
public class BeforeUnloadEvent(string type) : Event(type)
{
    public string ReturnValue { get; set; } = string.Empty;
}

/// <summary><c>hashchange</c>: the document's URL before and after a fragment navigation.</summary>
public class HashChangeEvent(string type) : Event(type)
{
    public string OldUrl { get; init; } = string.Empty;

    public string NewUrl { get; init; } = string.Empty;
}

/// <summary>
/// <c>toggle</c> of a details element (#1235) and <c>beforetoggle</c> and <c>toggle</c> of popovers (HTML 6.12; #1236): the
/// state before and after, "open" or "closed".
/// </summary>
public class ToggleEvent(string type) : Event(type)
{
    public string OldState { get; init; } = string.Empty;

    public string NewState { get; init; } = string.Empty;
}

/// <summary>An event with a script value (<c>detail</c>), opaque to the DOM.</summary>
public class CustomEvent(string type) : Event(type)
{
    /// <summary>The script value; settable for initCustomEvent (DOM 2.4), which sets it on an event not being dispatched.</summary>
    public object? Detail { get; set; }
}

/// <summary>
/// The encrypted event of a media element (EME, #1206): the initialization data type ("cenc") and the initialization data,
/// the bytes the engine found (pssh boxes) or the script value a page passed to the constructor, opaque to the DOM.
/// </summary>
public class MediaEncryptedEvent(string type) : Event(type)
{
    public string InitDataType { get; init; } = string.Empty;

    public object? InitData { get; set; }
}

/// <summary>
/// The window of a video in Picture-in-Picture (#1508): its size in CSS px, 0 × 0 once the video left it; fires resize when
/// the person resizes the host's window.
/// </summary>
public sealed class PictureInPictureWindow : EventTarget
{
    public int Width { get; set; }

    public int Height { get; set; }
}

/// <summary>enterpictureinpicture and leavepictureinpicture (#1508): the Picture-in-Picture window of the video.</summary>
public class PictureInPictureEvent(string type) : Event(type)
{
    public PictureInPictureWindow? PictureInPictureWindow { get; init; }
}

/// <summary>A user interface event: its window and detail (the click count for clicks).</summary>
public class UIEvent(string type) : Event(type)
{
    public EventTarget? View { get; init; }

    public int Detail { get; init; }
}

/// <summary>The modifier keys of mouse and keyboard events.</summary>
[Flags]
public enum KeyModifiers
{
    None = 0,
    Shift = 1,
    Control = 2,
    Alt = 4,
    Meta = 8,
}

/// <summary>A mouse event (UI Events): positions in CSS px, the button that changed and the buttons held.</summary>
public class MouseEvent(string type) : UIEvent(type)
{
    public double ScreenX { get; init; }

    public double ScreenY { get; init; }

    /// <summary>The position in the viewport of the target's document.</summary>
    public double ClientX { get; init; }

    public double ClientY { get; init; }

    /// <summary>The position in the target's document (client position plus scroll position).</summary>
    public double PageX { get; init; }

    public double PageY { get; init; }

    public KeyModifiers Modifiers { get; init; }

    /// <summary>0 main (left), 1 auxiliary (middle), 2 secondary (right), 3 back, 4 forward.</summary>
    public int Button { get; init; }

    /// <summary>The held buttons: 1 left, 2 right, 4 middle, 8 back, 16 forward.</summary>
    public int Buttons { get; init; }

    private EventTarget? _relatedTarget;

    /// <summary>The target on the other side; while dispatched (and after it) as seen from the current target's tree.</summary>
    public EventTarget? RelatedTarget { get => _relatedTarget; init => _relatedTarget = value; }

    internal override EventTarget? RelatedTargetSlot { get => _relatedTarget; set => _relatedTarget = value; }
}

/// <summary>A pointer event (Pointer Events 3); the engine's pointer is the mouse.</summary>
public class PointerEvent(string type) : MouseEvent(type)
{
    public int PointerId { get; init; }

    public double Width { get; init; } = 1;

    public double Height { get; init; } = 1;

    public double Pressure { get; init; }

    public string PointerType { get; init; } = string.Empty;

    public bool IsPrimary { get; init; }
}

/// <summary>The unit of a wheel event's deltas.</summary>
public enum WheelDeltaUnit
{
    Pixel = 0,
    Line = 1,
    Page = 2,
}

/// <summary>A wheel event: positive deltaY scrolls down.</summary>
public class WheelEvent(string type) : MouseEvent(type)
{
    public double DeltaX { get; init; }

    public double DeltaY { get; init; }

    public double DeltaZ { get; init; }

    public WheelDeltaUnit DeltaMode { get; init; }
}

/// <summary>A keyboard event: the key value and the physical key (UI Events key and code values).</summary>
public class KeyboardEvent(string type) : UIEvent(type)
{
    public string Key { get; init; } = string.Empty;

    public string Code { get; init; } = string.Empty;

    public int Location { get; init; }

    public KeyModifiers Modifiers { get; init; }

    public bool Repeat { get; init; }

    public bool IsComposing { get; init; }
}

/// <summary>A focus event: the target losing or gaining the focus on the other side.</summary>
public class FocusEvent(string type) : UIEvent(type)
{
    private EventTarget? _relatedTarget;

    /// <summary>The target on the other side; while dispatched (and after it) as seen from the current target's tree.</summary>
    public EventTarget? RelatedTarget { get => _relatedTarget; init => _relatedTarget = value; }

    internal override EventTarget? RelatedTargetSlot { get => _relatedTarget; set => _relatedTarget = value; }
}

/// <summary>An input event (Input Events 2): the inserted text and the kind of edit.</summary>
public class InputEvent(string type) : UIEvent(type)
{
    public string? Data { get; init; }

    public string InputType { get; init; } = string.Empty;

    public bool IsComposing { get; init; }

    /// <summary>
    /// The ranges a beforeinput's default action will change (Input Events 2, <c>getTargetRanges()</c>; #1385): set for the
    /// editing commands of an editing host, empty otherwise.
    /// </summary>
    public IReadOnlyList<StaticRange> TargetRanges { get; init; } = [];
}

/// <summary>
/// A clipboard event (Clipboard API 5, #1423): copy, cut and paste, with the data in <see cref="ClipboardData"/> (null for a
/// script's event without one).
/// </summary>
public class ClipboardEvent(string type) : Event(type)
{
    public DataTransfer? ClipboardData { get; init; }
}

/// <summary>
/// A drag-and-drop event (HTML 6.11.5, #1424): dragstart, drag, dragenter, dragover, dragleave, drop and dragend, with the drag
/// data store in <see cref="DataTransfer"/> (null for a script's event without one).
/// </summary>
public class DragEvent(string type) : MouseEvent(type)
{
    public DataTransfer? DataTransfer { get; init; }
}

/// <summary>A composition event (UI Events 5.7, #1384): compositionstart, compositionupdate and compositionend of an IME.</summary>
public class CompositionEvent(string type) : UIEvent(type)
{
    /// <summary>The composition text (compositionupdate, compositionend), the replaced selection (compositionstart).</summary>
    public string Data { get; init; } = string.Empty;
}

/// <summary>
/// An abort signal (DOM standard 3.1), the part listeners need: aborted once, with a reason, it runs its abort algorithms
/// (removing the listeners registered with it) and fires <c>abort</c>.
/// </summary>
public class AbortSignal : EventTarget
{
    private List<Action>? _algorithms;

    public bool Aborted { get; private set; }

    /// <summary>The abort reason, a script value opaque to the DOM.</summary>
    public object? Reason { get; private set; }

    public void Abort(object? reason)
    {
        if (Aborted)
        {
            return;
        }

        Aborted = true;
        Reason = reason;
        var algorithms = _algorithms;
        _algorithms = null;
        foreach (var algorithm in algorithms ?? [])
        {
            algorithm();
        }

        DispatchEvent(new Event("abort") { IsTrusted = true });
    }

    internal void AddAlgorithm(Action algorithm)
    {
        if (!Aborted)
        {
            (_algorithms ??= []).Add(algorithm);
        }
    }
}
