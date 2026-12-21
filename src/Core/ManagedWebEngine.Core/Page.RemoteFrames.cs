using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Security;

namespace ManagedWebEngine.Core;

/// <summary>
/// Site isolation (#1218): the remote frames of the page. A cross-site iframe's context has no document here; the page
/// reports the iframe's place to the process manager after every layout (<see cref="RemoteFrameChanged"/>), passes the
/// input that belongs to the frame on (<see cref="RemoteFramePointer"/> and its siblings) and hears when the frame's document loaded or its
/// process died (<see cref="RemoteFrameStateChanged"/>).
/// </summary>
internal sealed partial class Page
{
    private readonly Dictionary<int, BrowsingContext> _remoteFrames = [];
    private readonly Dictionary<int, RemoteFrameChanged> _publishedRemoteFrames = [];
    private int _nextRemoteFrame;
    private int? _pointerRemoteFrame;

    /// <summary>
    /// The Permissions Policy this page's top-level documents inherit when the page is a remote frame's (#1425): per feature
    /// the origins it is enabled for, from the iframe's document in the other process; null for a top-level page.
    /// </summary>
    internal IReadOnlyDictionary<string, PermissionsAllowlist>? FramePolicy { get; private set; }

    /// <summary>Takes the inherited policy the process manager passes with the frame's navigation (<see cref="Navigate.FramePolicy"/>).</summary>
    internal void SetFramePolicy(string policy) => FramePolicy = PermissionsPolicy.ParseHeader(policy, Primitives.Origin.CreateOpaque());

    /// <summary>Called by a nested context that stands for a cross-site iframe; returns the remote frame's id.</summary>
    internal int AttachRemoteFrame(BrowsingContext context)
    {
        var id = ++_nextRemoteFrame;
        _remoteFrames[id] = context;
        _needsFrame = true;
        return id;
    }

    /// <summary>Called when the remote frame's context goes away or its process died.</summary>
    internal void DetachRemoteFrame(BrowsingContext context)
    {
        if (context.RemoteFrame is not { } id || !_remoteFrames.Remove(id))
        {
            return;
        }

        if (_publishedRemoteFrames.Remove(id))
        {
            Publish(new RemoteFrameRemoved(_id, id));
        }

        if (_pointerRemoteFrame == id)
        {
            _pointerRemoteFrame = null;
        }
    }

    /// <summary>The process manager's news about a remote frame.</summary>
    public void RemoteFrameStateChanged(int frame, RemoteFrameState state)
    {
        if (_remoteFrames.TryGetValue(frame, out var context))
        {
            context.RemoteFrameStateChanged(state);
            // Complete may be due now (it goes out with a frame), and a crashed frame shows its own document.
            _needsFrame = true;
        }
    }

    // Called by the rendering update after the layout, right before the frame goes out, so the process manager composites
    // the frame's pixels at the place of this layout.
    private void PublishRemoteFrames()
    {
        foreach (var (id, context) in _remoteFrames)
        {
            var (box, clip) = ViewportRect(context) ?? default;
            var message = new RemoteFrameChanged(_id, id, context.CurrentUrl ?? "about:blank", box.X, box.Y, box.Width, box.Height,
                clip.X, clip.Y, clip.Width, clip.Height) { FramePolicy = context.RemoteFramePolicy() };
            if (!_publishedRemoteFrames.TryGetValue(id, out var last) || last != message)
            {
                _publishedRemoteFrames[id] = message;
                Publish(message);
            }
        }
    }

    /// <summary>
    /// The content box of a nested context's iframe in the page's viewport (CSS px), and the part of it inside the viewports
    /// around it; null if the iframe has no box in a laid-out document. Transforms are not followed.
    /// </summary>
    private static (Rect Box, Rect Clip)? ViewportRect(BrowsingContext context)
    {
        if (context.Parent is not { } parent || context.Container is not { } iframe || parent.Fragments is not { } fragments
            || FrameRect(fragments, iframe) is not { } rect)
        {
            return null;
        }

        Point origin;
        Rect clip;
        if (parent.IsTop)
        {
            origin = new Point(-parent.Scroll.X, -parent.Scroll.Y);
            clip = new Rect(0, 0, parent.Viewport.Width, parent.Viewport.Height);
        }
        else if (ViewportRect(parent) is { } outer)
        {
            origin = new Point(outer.Box.X - parent.Scroll.X, outer.Box.Y - parent.Scroll.Y);
            clip = outer.Clip;
        }
        else
        {
            return null;
        }

        var box = new Rect(rect.X + origin.X, rect.Y + origin.Y, rect.Width, rect.Height);
        var left = Math.Max(box.X, clip.X);
        var top = Math.Max(box.Y, clip.Y);
        var right = Math.Min(box.X + box.Width, clip.X + clip.Width);
        var bottom = Math.Min(box.Y + box.Height, clip.Y + clip.Height);
        return (box, new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top)));
    }

    /// <summary>
    /// The remote frame whose visible content box is under the point (device px) the path was routed for, with the point in
    /// the frame's viewport (device px); null if the point is not inside a remote frame.
    /// </summary>
    private (int Frame, float X, float Y)? RemoteFrameAt(List<(BrowsingContext Context, Node? Node)> path, float deviceX, float deviceY)
    {
        if (path.Count == 0 || path[^1].Node is not Element iframe || !_frames.TryGetValue(iframe, out var child)
            || child.RemoteFrame is not { } id || ViewportRect(child) is not { } rect)
        {
            return null;
        }

        var x = deviceX / DeviceScale;
        var y = deviceY / DeviceScale;
        var clip = rect.Clip;
        if (x < clip.X || y < clip.Y || x >= clip.X + clip.Width || y >= clip.Y + clip.Height)
        {
            return null;
        }

        return (id, (x - rect.Box.X) * DeviceScale, (y - rect.Box.Y) * DeviceScale);
    }

    /// <summary>
    /// A pointer input over a remote frame goes to the frame (moved into its viewport); the frame the pointer left gets a
    /// Leave. The page around it only hovers the iframe element and fires none of its own events; a press gives the frame
    /// the focus, so keys and text go to it. True if the input went to a remote frame.
    /// </summary>
    private bool PointerToRemoteFrame(PointerInput pointer, List<(BrowsingContext Context, Node? Node)> path)
    {
        var remote = pointer.Action == PointerAction.Leave ? null : RemoteFrameAt(path, pointer.X, pointer.Y);
        if (_pointerRemoteFrame is { } previous && previous != remote?.Frame)
        {
            _pointerRemoteFrame = null;
            PublishRemoteInput(previous, pointer with { Action = PointerAction.Leave });
        }

        if (remote is not { } target)
        {
            return false;
        }

        _pointerRemoteFrame = target.Frame;
        foreach (var each in _top.Descendants())
        {
            each.Input.Hover(path.Find(step => step.Context == each).Node);
        }

        if (pointer.Action == PointerAction.Down)
        {
            _focusedContext = _remoteFrames[target.Frame];
            UpdateCaret();
        }

        PublishRemoteInput(target.Frame, pointer with { X = target.X, Y = target.Y });
        return true;
    }

    /// <summary>A wheel input over a remote frame scrolls in the frame; true if it went there.</summary>
    private bool WheelToRemoteFrame(WheelInput wheel, List<(BrowsingContext Context, Node? Node)> path)
    {
        if (RemoteFrameAt(path, wheel.X, wheel.Y) is not { } target)
        {
            return false;
        }

        PublishRemoteInput(target.Frame, wheel with { X = target.X, Y = target.Y });
        return true;
    }

    /// <summary>A key, text or paste input goes to the remote frame that has the focus; true if one has it.</summary>
    private bool ToFocusedRemoteFrame(HostMessage input)
    {
        if (_focusedContext?.RemoteFrame is not { } frame)
        {
            return false;
        }

        PublishRemoteInput(frame, input);
        return true;
    }

    private void PublishRemoteInput(int frame, HostMessage input) => Publish(input switch
    {
        PointerInput p => new RemoteFramePointer(_id, frame, p.Action, p.X, p.Y, p.Button, p.Buttons, p.Modifiers, p.TimestampMs),
        WheelInput w => new RemoteFrameWheel(_id, frame, w.X, w.Y, w.DeltaX, w.DeltaY, w.Mode, w.Modifiers, w.TimestampMs, w.Smooth),
        KeyInput k => new RemoteFrameKey(_id, frame, k.Action, k.Key, k.Code, k.Modifiers, k.Repeat, k.TimestampMs),
        TextInput t => new RemoteFrameText(_id, frame, t.Text, Paste: false),
        PasteText t => new RemoteFrameText(_id, frame, t.Text, Paste: true, t.Html, t.Files),
        Host.CompositionUpdate c => new RemoteFrameComposition(_id, frame, CompositionAction.Update, c.Text, c.SelectionStart, c.SelectionEnd),
        Host.CompositionCommit c => new RemoteFrameComposition(_id, frame, CompositionAction.Commit, c.Text, 0, 0),
        Host.CompositionCancel => new RemoteFrameComposition(_id, frame, CompositionAction.Cancel, string.Empty, 0, 0),
        _ => throw new ArgumentException($"{input.GetType().Name} is no input.", nameof(input)),
    });
}
