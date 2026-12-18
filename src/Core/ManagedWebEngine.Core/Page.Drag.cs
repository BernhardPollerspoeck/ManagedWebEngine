using ManagedWebEngine.Core.Editing;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Drag and drop (HTML 6.11, #1424), driven by the pointer: a left press on a draggable element (draggable="true", an img, a
/// link with an href) or inside a selection, then a move of at least <see cref="DragThreshold"/> device px with the button
/// held, fires <c>dragstart</c> at the source with a writable dataTransfer (a link's URL, an image's URL, the selection's text
/// and HTML). Not canceled, the drag runs: every move fires <c>drag</c> at the source, <c>dragenter</c> and
/// <c>dragleave</c> when the element under the pointer changes and <c>dragover</c> at it; only a canceled dragover (or a
/// text field or editing host for text) accepts the drop, with the dropEffect the page set and effectAllowed permits. The
/// release fires <c>drop</c> there (read-only data) or <c>dragleave</c>, then <c>dragend</c> at the source with the
/// resulting dropEffect. A drop not canceled into a text field inserts the text, into an editing host as well, and a
/// selection moved inside an editing host is deleted at its old place first (deleteByDrag, then insertFromDrop). The cursor
/// shows the effect, the source element's picture (or setDragImage's) follows the pointer. Files dragged from the operating
/// system come as <see cref="ExternalDrag"/> messages with their paths: the same events without a source, and the host gets the effect back
/// (<see cref="DropEffectChanged"/>). Drags into frames of another renderer are not followed (no target there).
/// </summary>
internal sealed partial class Page
{
    /// <summary>How far (device px) the pointer moves with the button held before a drag starts, as Chrome's.</summary>
    private const float DragThreshold = 4;

    private DragPress? _dragPress;
    private DragSession? _dragSession;

    /// <summary>A press that may become a drag: the source, where it was, and whether it drags the selection.</summary>
    private sealed record DragPress(BrowsingContext Context, Element Source, float X, float Y, bool Text, string? Link);

    /// <summary>A running drag: from a source in the page (null for a drag from the operating system).</summary>
    private sealed class DragSession(DataTransfer data, BrowsingContext? context, Element? source)
    {
        public DataTransfer Data { get; } = data;
        public BrowsingContext? Context { get; } = context;
        public Element? Source { get; } = source;
        public bool Text { get; init; }
        public bool Link { get; init; }
        public Dom.Range? Selection { get; init; }
        public Element? SourceHost { get; init; }
        public Element? Target { get; set; }
        public BrowsingContext? TargetContext { get; set; }
        public string Effect { get; set; } = "none";
        public float X { get; set; }
        public float Y { get; set; }
        public Point ImageOffset { get; init; }
        public Element? Image { get; init; }
        public DragEffects HostAllowed { get; init; } = DragEffects.Copy | DragEffects.Move | DragEffects.Link;
    }

    /// <summary>The drag image while a drag from the page runs: the element's border box (its document's coordinates) and where its top left corner is drawn in the view (CSS px).</summary>
    internal (BrowsingContext Context, Rect Box, Point At)? DragImage
    {
        get
        {
            if (_dragSession is not { Image: { } image, Context: { } context } session || context.Fragments is not { } fragments
                || BorderBox(fragments, image) is not { } box)
            {
                return null;
            }

            return (context, box, new Point(session.X / DeviceScale - session.ImageOffset.X, session.Y / DeviceScale - session.ImageOffset.Y));
        }
    }

    /// <summary>
    /// The pointer during a drag (or a press that may become one); true when the drag took the input, so the usual mouse
    /// events and default actions do not run.
    /// </summary>
    private bool DragPointer(PointerInput pointer)
    {
        if (_dragSession is { Source: not null } session)
        {
            switch (pointer.Action)
            {
                case PointerAction.Move when (pointer.Buttons & MouseButtons.Left) == 0:
                    // Released outside the view: the drag ends without a drop.
                    EndDrag(session, pointer, drop: false);
                    return true;
                case PointerAction.Move:
                    DragMove(session, pointer);
                    return true;
                case PointerAction.Up:
                    EndDrag(session, pointer, drop: true);
                    return true;
                case PointerAction.Leave:
                    LeaveTarget(session, pointer);
                    return true;
                default:
                    return true;
            }
        }

        if (_dragPress is not { } press)
        {
            return false;
        }

        if (pointer.Action == PointerAction.Move && (pointer.Buttons & MouseButtons.Left) != 0)
        {
            if (Math.Abs(pointer.X - press.X) < DragThreshold && Math.Abs(pointer.Y - press.Y) < DragThreshold)
            {
                // Not a drag yet: the page gets the move as usual (the press kept the selection from starting).
                return false;
            }

            _dragPress = null;
            return StartDrag(press, pointer);
        }

        _dragPress = null;
        if (pointer.Action == PointerAction.Up && press.Text)
        {
            // A click inside the selection without a drag puts the caret there, as the press would have.
            SelectionPointer(pointer with { Action = PointerAction.Down }, press.Context);
        }

        return false;
    }

    /// <summary>The drag a left press at <paramref name="target"/> may start: inside the selection, or on a draggable element.</summary>
    private DragPress? DragPressAt(BrowsingContext context, Node? target, PointerInput pointer)
    {
        if (target is null || FocusedTextControl is not null && FocusedTextControl == EventElement(target))
        {
            return null;
        }

        if (context.Document?.SelectionIfCreated?.Range is { Collapsed: false } range && TextPositionAt(context, pointer.X, pointer.Y) is { } position
            && range.IsPointInRange(position.Node, position.Offset) && !(position.Node == range.EndContainer && position.Offset == range.EndOffset)
            && EventElement(position.Node) is { } textSource)
        {
            return new DragPress(context, textSource, pointer.X, pointer.Y, Text: true, null);
        }

        for (var element = EventElement(target); element is not null; element = element.ParentElement)
        {
            if (string.Equals(element.GetAttribute(AttributeNames.Draggable), "false", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            if (Draggable.Of(element))
            {
                var link = element is { IsHtml: true, LocalName: "a" } && context.BaseUrl is { } baseUrl ? ResolveLink(element, baseUrl) : null;
                return new DragPress(context, element, pointer.X, pointer.Y, Text: false, link);
            }
        }

        return null;
    }

    private bool StartDrag(DragPress press, PointerInput pointer)
    {
        var source = press.Source;
        var data = new DataTransfer();
        Dom.Range? selection = null;
        Element? sourceHost = null;
        if (press.Text && press.Context.Document is { } document && document.SelectionIfCreated?.Range is { Collapsed: false } range
            && press.Context.Fragments is { } fragments && press.Context.Selection.Range is { } selected)
        {
            data.SetData("text/plain", TextSelection.TextOf(fragments, selected));
            data.SetData("text/html", SelectionHtml(document));
            selection = range.CloneRange();
            sourceHost = ContentEditable.EditingHostOf(range.StartContainer) is { } host && IsInside(host, range.EndContainer) ? host : null;
        }
        else if (press.Link is { } link)
        {
            data.SetData("text/uri-list", link);
            data.SetData("text/plain", link);
        }
        else if (source is { IsHtml: true, LocalName: "img" } && source.GetAttribute("src") is { } src && press.Context.BaseUrl is { } baseUrl
                 && Url.TryParse(src, baseUrl, out var imageUrl) && imageUrl is not null)
        {
            data.SetData("text/uri-list", imageUrl.ToString());
        }

        // The press was not a click any more: no click, no link to follow, no active chain.
        _downTarget = null;
        _downContext = null;
        _pressedLink = null;
        _pressedContext?.Input.Release();
        _pressedContext = null;

        var proceed = FireDrag(press.Context, source, "dragstart", press.X, press.Y, pointer, data, cancelable: true);
        if (!proceed || !source.IsConnected)
        {
            data.Mode = DataTransferMode.Protected;
            return true;
        }

        FireMouse(press.Context, source, "pointercancel", pointer, pointer: true);
        var image = data.DragImage is { } custom ? custom.Element : press.Text ? null : source;
        var offset = data.DragImage is { } set ? new Point((float)set.X, (float)set.Y)
            : image is not null && press.Context.Fragments is { } laidOut && BorderBox(laidOut, image) is { } box
              && ViewportOrigin(press.Context) is { } origin
                ? new Point(press.X / DeviceScale - origin.X + press.Context.Scroll.X - box.X, press.Y / DeviceScale - origin.Y + press.Context.Scroll.Y - box.Y)
                : default;
        data.Mode = DataTransferMode.Protected;
        _dragSession = new DragSession(data, press.Context, source)
        {
            Text = press.Text, Link = press.Link is not null, Selection = selection, SourceHost = sourceHost, Image = image, ImageOffset = offset,
            X = pointer.X, Y = pointer.Y,
        };
        DragMove(_dragSession, pointer);
        return true;
    }

    /// <summary>A move of a drag: drag at the source, dragenter and dragleave on a change of target, dragover at the target.</summary>
    private void DragMove(DragSession session, PointerInput pointer)
    {
        session.X = pointer.X;
        session.Y = pointer.Y;
        _needsFrame |= session.Image is not null;
        if (session.Source is { } source && session.Context is { } sourceContext)
        {
            session.Data.Mode = DataTransferMode.Protected;
            session.Data.DropEffect = "none";
            if (!FireDrag(sourceContext, source, "drag", pointer.X, pointer.Y, pointer, session.Data, cancelable: true))
            {
                // A canceled drag event cancels the operation.
                EndDrag(session, pointer, drop: false);
                return;
            }
        }

        var path = Route(pointer.X, pointer.Y);
        var (context, node) = path.Count > 0 ? path[^1] : (_top, null);
        var target = context.RemoteFrame is null ? EventElement(node) : null;
        if (target != session.Target)
        {
            var previous = session.Target;
            var previousContext = session.TargetContext;
            if (target is not null)
            {
                // dragenter's dropEffect follows effectAllowed, dragleave's is none (HTML 6.11.5).
                session.Data.DropEffect = DefaultEffect(session);
                FireDrag(context, target, "dragenter", pointer.X, pointer.Y, pointer, session.Data, cancelable: true, related: previous);
            }

            if (previous is not null && previousContext is not null)
            {
                session.Data.DropEffect = "none";
                FireDrag(previousContext, previous, "dragleave", pointer.X, pointer.Y, pointer, session.Data, cancelable: false, related: target);
            }

            session.Target = target;
            session.TargetContext = context;
        }

        var effect = "none";
        if (target is not null)
        {
            session.Data.DropEffect = DefaultEffect(session);
            if (!FireDrag(context, target, "dragover", pointer.X, pointer.Y, pointer, session.Data, cancelable: true))
            {
                effect = Allowed(session, session.Data.DropEffect) ? session.Data.DropEffect : "none";
            }
            else if (EditableDropTarget(target) is not null && session.Data.Types.Contains("text/plain"))
            {
                // The default of a text field or editing host: it takes text.
                effect = DefaultEffect(session);
                effect = Allowed(session, effect) ? effect : "none";
            }
        }

        SetDragEffect(session, effect);
    }

    private void LeaveTarget(DragSession session, PointerInput pointer)
    {
        if (session.Target is { } target && session.TargetContext is { } context)
        {
            session.Data.DropEffect = "none";
            FireDrag(context, target, "dragleave", pointer.X, pointer.Y, pointer, session.Data, cancelable: false);
        }

        session.Target = null;
        session.TargetContext = null;
        SetDragEffect(session, "none");
    }

    /// <summary>The end of a drag: drop at the target (with its default action) or dragleave, then dragend at the source.</summary>
    private void EndDrag(DragSession session, PointerInput pointer, bool drop)
    {
        _dragSession = null;
        _needsFrame = true;
        var effect = drop ? session.Effect : "none";
        if (effect != "none" && session.Target is { } target && session.TargetContext is { } context)
        {
            session.Data.Mode = DataTransferMode.ReadOnly;
            session.Data.DropEffect = effect;
            if (FireDrag(context, target, "drop", pointer.X, pointer.Y, pointer, session.Data, cancelable: true))
            {
                effect = DropDefault(session, context, target, pointer) ? effect : "none";
            }
            else
            {
                effect = session.Data.DropEffect;
            }
        }
        else if (session.Target is { } left && session.TargetContext is { } leftContext)
        {
            session.Data.DropEffect = "none";
            FireDrag(leftContext, left, "dragleave", pointer.X, pointer.Y, pointer, session.Data, cancelable: false);
        }

        session.Data.Mode = DataTransferMode.Protected;
        session.Data.DropEffect = effect;
        if (session.Source is { } source && session.Context is { } sourceContext)
        {
            FireDrag(sourceContext, source, "dragend", pointer.X, pointer.Y, pointer, session.Data, cancelable: false);
        }

        _cursor = CursorKind.Default;
        Publish(new CursorChanged(_id, _cursor));
        if (session.Source is null)
        {
            Publish(new DropEffectChanged(_id, EffectOf(effect)));
        }
    }

    /// <summary>
    /// The default action of a drop not canceled: the text into a text field or editing host at the drop point, a selection
    /// moved inside an editing host deleted at its old place first. False when nothing was inserted.
    /// </summary>
    private bool DropDefault(DragSession session, BrowsingContext context, Element target, PointerInput pointer)
    {
        if (EditableDropTarget(target) is not { } editable || session.Data.GetData("text/plain") is not { Length: > 0 } text)
        {
            return false;
        }

        if (TextFields.IsTextControl(editable))
        {
            DeleteDragged(session);
            _focusedContext = context;
            context.Input.FocusElement(editable, visible: true);
            FieldPointer(pointer with { Action = PointerAction.Down, Button = MouseButton.Left, Modifiers = Modifiers.None }, context);
            Insert(text, "insertFromDrop");
            return true;
        }

        if (TextPositionAt(context, pointer.X, pointer.Y) is not { } position || !IsInside(editable, position.Node))
        {
            return false;
        }

        if (session.Selection is { } dragged && dragged.IsPointInRange(position.Node, position.Offset))
        {
            // Dropped onto itself: nothing moves.
            return false;
        }

        // The drop point as a live range, so it follows the deletion of the moved selection.
        var at = new Dom.Range(editable.OwnerDocument!);
        at.SetStart(position.Node, position.Offset);
        at.Collapse(toStart: true);
        DeleteDragged(session);
        if (!editable.IsConnected)
        {
            return false;
        }

        _focusedContext = context;
        context.Input.FocusElement(editable, visible: true);
        CollapseIn(editable, new DomPoint(at.StartContainer, at.StartOffset));
        return EditingInsert(text, "insertFromDrop");
    }

    // A moved selection of an editing host is deleted at its old place (deleteByDrag) before the drop inserts it.
    private void DeleteDragged(DragSession session)
    {
        if (session.Effect != "move" || session.SourceHost is not { IsConnected: true } host || session.Selection is not { Collapsed: false } range
            || session.Context is not { } context)
        {
            return;
        }

        _focusedContext = context;
        context.Input.FocusElement(host, visible: true);
        var start = new DomPoint(range.StartContainer, range.StartOffset);
        var end = new DomPoint(range.EndContainer, range.EndOffset);
        host.OwnerDocument!.Selection.SetBaseAndExtent(start.Node, start.Offset, end.Node, end.Offset);
        RunEditing(host, "deleteByDrag", null, (start, end), () => DeleteSelection(host));
    }

    /// <summary>The text field or editing host a drop at <paramref name="target"/> goes into, if any.</summary>
    private static Element? EditableDropTarget(Element target)
    {
        if (target.IsHtml && TextFields.IsTextControl(target) && !target.HasAttribute("disabled") && !target.HasAttribute("readonly"))
        {
            return target;
        }

        return ContentEditable.EditingHostOf(target) is { } host && !Document.IsInert(host) ? host : null;
    }

    /// <summary>The dropEffect a dragover starts with (HTML 6.11.5): from effectAllowed; uninitialized is move for a selection of an editing host, link for a link, else copy.</summary>
    private static string DefaultEffect(DragSession session) => session.Data.EffectAllowed switch
    {
        "none" => "none",
        "copy" or "copyLink" or "copyMove" or "all" => "copy",
        "link" or "linkMove" => "link",
        "move" => "move",
        _ when session.SourceHost is not null => "move",
        _ when session.Link => "link",
        _ => "copy",
    };

    /// <summary>Whether effectAllowed (and for a drag from the operating system, the host's allowed effects) permits the effect.</summary>
    private static bool Allowed(DragSession session, string effect)
    {
        var allowed = session.Data.EffectAllowed switch
        {
            "none" => [],
            "copy" => ["copy"],
            "copyLink" => ["copy", "link"],
            "copyMove" => ["copy", "move"],
            "link" => ["link"],
            "linkMove" => ["link", "move"],
            "move" => ["move"],
            _ => new[] { "copy", "link", "move" },
        };
        return allowed.Contains(effect) && (session.HostAllowed & EffectOf(effect)) != 0;
    }

    private static DragEffects EffectOf(string effect) => effect switch
    {
        "copy" => DragEffects.Copy,
        "move" => DragEffects.Move,
        "link" => DragEffects.Link,
        _ => DragEffects.None,
    };

    private void SetDragEffect(DragSession session, string effect)
    {
        var changed = effect != session.Effect;
        session.Effect = effect;
        if (session.Source is null)
        {
            // The host's drag from the operating system shows the effect itself.
            if (changed)
            {
                Publish(new DropEffectChanged(_id, EffectOf(effect)));
            }

            return;
        }

        var cursor = effect switch
        {
            "copy" => CursorKind.Copy,
            "link" => CursorKind.Alias,
            "move" => CursorKind.Default,
            _ => CursorKind.NoDrop,
        };
        if (cursor != _cursor)
        {
            _cursor = cursor;
            Publish(new CursorChanged(_id, cursor));
        }
    }

    private bool FireDrag(BrowsingContext context, Element target, string type, float x, float y, PointerInput pointer, DataTransfer data,
        bool cancelable, Element? related = null)
    {
        var client = ClientPoint(context, x, y);
        var page = new Point(client.X + context.Scroll.X, client.Y + context.Scroll.Y);
        return target.DispatchEvent(new DragEvent(type)
        {
            Bubbles = true, Cancelable = cancelable, Composed = true, IsTrusted = true, View = target.NodeDocument.DefaultView,
            ScreenX = x / DeviceScale, ScreenY = y / DeviceScale, ClientX = client.X, ClientY = client.Y, PageX = page.X, PageY = page.Y,
            Modifiers = ModifiersOf(pointer.Modifiers), Buttons = type is "dragend" or "drop" ? 0 : (int)MouseButtons.Left,
            RelatedTarget = related, DataTransfer = data,
        });
    }

    /// <summary>
    /// A drag from the operating system (files, text) over the view (#1424): enter and over fire the drag events at the
    /// element under the point with the files' names and types only, leave fires dragleave. Drop reads the files by their
    /// paths as a file input does (<see cref="BrowsingContext.ReadChosenFileAsync"/>: in a sandboxed renderer through the
    /// network process, which the host granted exactly these files), then fires drop with them as File objects and ends the
    /// drag; a file that cannot be read is left out. The effect goes back to the host as <see cref="DropEffectChanged"/>. As
    /// in Chrome, these drag events are no user activation.
    /// </summary>
    public void ExternalDrag(ExternalDrag drag)
    {
        var pointer = new PointerInput(_id, PointerAction.Move, drag.X, drag.Y, MouseButton.None, MouseButtons.Left, drag.Modifiers, 0);
        if (_dragSession is { Source: not null })
        {
            return;
        }

        if (_dragSession is null)
        {
            if (drag.Action is ExternalDragAction.Leave)
            {
                return;
            }

            var data = ExternalData(drag.Allowed, drag.Text);
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            foreach (var file in drag.Paths ?? [])
            {
                // Names and types only while the drag moves: the data is protected, the bytes come with the drop.
                var name = Path.GetFileName(file.Path);
                data.AddFile(new SelectedFile(name, FileMimeType(name), now, []));
            }

            data.Mode = DataTransferMode.Protected;
            _dragSession = new DragSession(data, null, null) { HostAllowed = drag.Allowed };
        }

        var session = _dragSession;
        switch (drag.Action)
        {
            case ExternalDragAction.Enter or ExternalDragAction.Over:
                DragMove(session, pointer);
                break;
            case ExternalDragAction.Leave:
                LeaveTarget(session, pointer);
                _dragSession = null;
                break;
            case ExternalDragAction.Drop:
                DragMove(session, pointer);
                _dragSession = null;
                _ = DropExternalAsync(session, drag, pointer);
                break;
        }
    }

    // The drop of a drag from the operating system once its files are read: a new data store with them, then drop and the end.
    private async Task DropExternalAsync(DragSession session, ExternalDrag drag, PointerInput pointer)
    {
        var data = ExternalData(drag.Allowed, drag.Text);
        if (session is { Effect: not "none", TargetContext: { } context })
        {
            foreach (var file in drag.Paths ?? [])
            {
                if (await context.ReadChosenFileAsync(file.Path) is not { } read)
                {
                    context.Scripts?.Log(ConsoleLevel.Error, $"The dropped file \"{file.Path}\" cannot be read.", context.Document?.Url.Href ?? string.Empty);
                    continue;
                }

                var name = Path.GetFileName(file.Path);
                data.AddFile(new SelectedFile(name, FileMimeType(name), read.LastModified, read.Body));
            }
        }

        var dropping = new DragSession(data, null, null)
        {
            HostAllowed = drag.Allowed, Target = session.Target, TargetContext = session.TargetContext, Effect = session.Effect,
        };
        EndDrag(dropping, pointer, drop: true);
        RunMicrotasks();
    }

    private static DataTransfer ExternalData(DragEffects allowed, string text)
    {
        var data = new DataTransfer();
        if (text.Length > 0)
        {
            data.SetData("text/plain", text);
        }

        data.EffectAllowed = allowed switch
        {
            DragEffects.Copy => "copy",
            DragEffects.Move => "move",
            DragEffects.Link => "link",
            DragEffects.Copy | DragEffects.Move => "copyMove",
            DragEffects.Copy | DragEffects.Link => "copyLink",
            DragEffects.Move | DragEffects.Link => "linkMove",
            DragEffects.None => "none",
            _ => "all",
        };
        return data;
    }

    /// <summary>The union of the element's box fragments, in its document's coordinates (CSS px); null without a box.</summary>
    private static Rect? BorderBox(FragmentTree fragments, Element element)
    {
        Rect? union = null;
        Walk(fragments.Root, default);
        return union;

        void Walk(Fragment fragment, Point parent)
        {
            var origin = new Point(parent.X + fragment.Offset.X, parent.Y + fragment.Offset.Y);
            if (fragment is BoxFragment { Box.Node: var node } box && node == element)
            {
                var rect = new Rect(origin.X, origin.Y, box.Size.Width, box.Size.Height);
                if (union is { } u)
                {
                    var left = Math.Min(u.X, rect.X);
                    var top = Math.Min(u.Y, rect.Y);
                    rect = new Rect(left, top, Math.Max(u.X + u.Width, rect.X + rect.Width) - left, Math.Max(u.Y + u.Height, rect.Y + rect.Height) - top);
                }

                union = rect;
                return;
            }

            var children = fragment switch
            {
                BoxFragment box2 => box2.Children,
                LineFragment line => line.Children,
                _ => [],
            };
            foreach (var child in children)
            {
                Walk(child, origin);
            }
        }
    }
}
