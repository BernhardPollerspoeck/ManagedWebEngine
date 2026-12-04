using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The observers of the rendering update (#1245): IntersectionObserver and ResizeObserver, whose observations the page
/// computes after layout (HTML, "update the rendering": resize observations, then intersection observations), and
/// requestIdleCallback, whose callbacks run when the event loop has no due timer, or at their timeout.
/// </summary>
internal sealed partial class ScriptRunner
{
    /// <summary>The console message of the Resize Observer loop limit, as Chrome writes it.</summary>
    internal const string ResizeLoopError = "ResizeObserver loop completed with undelivered notifications.";

    /// <summary>The longest idle period (ms), as requestIdleCallback specifies.</summary>
    private const double MaxIdlePeriod = 50;

    private readonly List<IntersectionObserverState> _intersectionObservers = [];
    private readonly List<ResizeObserverState> _resizeObservers = [];
    private readonly List<IdleCallback> _idleCallbacks = [];
    private int _lastObserverId;
    private int _lastIdleId;
    private bool _idleScheduled;
    private bool _intersectionDeliveryQueued;

    private sealed class IntersectionObserverState(int id, ScriptIntersectionOptions options, ScriptCallback callback)
    {
        public int Id { get; } = id;
        public ScriptIntersectionOptions Options { get; } = options;
        public ScriptCallback Callback { get; } = callback;
        public List<IntersectionObservation> Targets { get; } = [];
        public List<ScriptIntersectionEntry> Queue { get; } = [];
    }

    private sealed class IntersectionObservation(Element target)
    {
        public Element Target { get; } = target;
        public int PreviousThresholdIndex { get; set; } = -1;
        public bool PreviousIsIntersecting { get; set; }
    }

    private sealed class ResizeObserverState(int id, ScriptCallback callback)
    {
        public int Id { get; } = id;
        public ScriptCallback Callback { get; } = callback;
        public List<ResizeObservation> Observations { get; } = [];
    }

    private sealed class ResizeObservation(Element target, ScriptResizeBox box)
    {
        public Element Target { get; } = target;
        public ScriptResizeBox Box { get; set; } = box;
        // (-1, -1) until the first report, so a new observation always reports once (also for a 0×0 box).
        public Size LastReported { get; set; } = new(-1, -1);
    }

    private sealed record IdleCallback(int Id, ScriptCallback Callback, double TimeoutDue);

    // --- IntersectionObserver ---

    int IScriptHost.CreateIntersectionObserver(ScriptIntersectionOptions options, ScriptCallback callback)
    {
        var observer = new IntersectionObserverState(++_lastObserverId, options, callback);
        _intersectionObservers.Add(observer);
        return observer.Id;
    }

    void IScriptHost.ObserveIntersection(int observer, Element target)
    {
        if (IntersectionObserver(observer) is { } state && state.Targets.All(t => t.Target != target))
        {
            state.Targets.Add(new IntersectionObservation(target));
            _context?.Page.RequestFrame();
        }
    }

    void IScriptHost.UnobserveIntersection(int observer, Element target)
    {
        if (IntersectionObserver(observer) is { } state)
        {
            state.Targets.RemoveAll(t => t.Target == target);
            state.Queue.RemoveAll(entry => entry.Target == target);
        }
    }

    void IScriptHost.DisconnectIntersectionObserver(int observer)
    {
        if (IntersectionObserver(observer) is { } state)
        {
            state.Targets.Clear();
            state.Queue.Clear();
        }
    }

    IReadOnlyList<ScriptIntersectionEntry> IScriptHost.TakeIntersectionRecords(int observer)
    {
        if (IntersectionObserver(observer) is not { } state)
        {
            return [];
        }

        var entries = state.Queue.ToList();
        state.Queue.Clear();
        return entries;
    }

    private IntersectionObserverState? IntersectionObserver(int id) => _intersectionObservers.Find(o => o.Id == id);

    /// <summary>
    /// The "run the update intersection observations steps" of this document, after layout: per observer and target the
    /// intersection with the root through the clips of the scroll containers and clipping boxes between them (and, for the
    /// implicit root, through the iframes up to the top-level viewport); an entry is queued when the target crossed a
    /// threshold or started or stopped intersecting. The callbacks run in a task of their own after the frame.
    /// </summary>
    public void UpdateIntersectionObservations()
    {
        if (_disposed || _context is null || _intersectionObservers.All(o => o.Targets.Count == 0))
        {
            return;
        }

        var time = Now;
        var queued = false;
        foreach (var observer in _intersectionObservers)
        {
            foreach (var observation in observer.Targets)
            {
                var entry = Intersection(observer.Options, observation.Target, time);
                var thresholdIndex = 0;
                if (entry.IsIntersecting)
                {
                    var thresholds = observer.Options.Thresholds;
                    thresholdIndex = thresholds.Length;
                    for (var i = 0; i < thresholds.Length; i++)
                    {
                        if (thresholds[i] > entry.IntersectionRatio)
                        {
                            thresholdIndex = i;
                            break;
                        }
                    }
                }

                if (thresholdIndex != observation.PreviousThresholdIndex || entry.IsIntersecting != observation.PreviousIsIntersecting)
                {
                    observer.Queue.Add(entry);
                    observation.PreviousThresholdIndex = thresholdIndex;
                    observation.PreviousIsIntersecting = entry.IsIntersecting;
                    queued = true;
                }
            }
        }

        if (queued && !_intersectionDeliveryQueued)
        {
            _intersectionDeliveryQueued = true;
            _ = DeliverIntersectionsAsync();
        }
    }

    private async Task DeliverIntersectionsAsync()
    {
        // Never inline: the callbacks run as a task of their own on the engine thread, after the frame.
        await Task.Yield();
        _intersectionDeliveryQueued = false;
        if (_disposed)
        {
            return;
        }

        foreach (var observer in _intersectionObservers.ToList())
        {
            if (observer.Queue.Count == 0)
            {
                continue;
            }

            var entries = observer.Queue.ToList();
            observer.Queue.Clear();
            Report(Timed(() => _realm.Invoke(observer.Callback, [entries])));
        }

        PerformMicrotaskCheckpoint();
    }

    /// <summary>The intersection of <paramref name="target"/> with the observer's root now (IntersectionObserver, "compute the intersection").</summary>
    private ScriptIntersectionEntry Intersection(ScriptIntersectionOptions options, Element target, double time)
    {
        var context = _context!;
        var none = new ScriptIntersectionEntry(target, time, null, default, default, false, 0);
        var rootElement = options.Root as Element;
        if (context.Fragments is not { } fragments || target.NodeDocument != _document || !target.IsConnected
            || (rootElement is not null && (rootElement.NodeDocument != _document || !rootElement.IsConnected))
            || (options.Root is Document rootDocument && rootDocument != _document))
        {
            return none with { RootBounds = options.Root is Document ? ViewportRect(context, options.RootMargin) : null };
        }

        var geometry = TargetGeometry.Find(context, fragments, target, rootElement);
        Rect rootBounds;
        if (rootElement is not null)
        {
            if (geometry.Root is not { } rootRect)
            {
                return none;
            }

            rootBounds = Inflate(rootRect, options.RootMargin);
        }
        else
        {
            rootBounds = ViewportRect(context, options.Root is null && !context.IsTop ? [] : options.RootMargin);
        }

        if (geometry.Box is not { } box || !geometry.InsideRoot)
        {
            return none with { RootBounds = rootBounds };
        }

        var visible = Intersect(box, geometry.Clip);
        visible = Intersect(visible, rootBounds);
        Rect? reportedRoot = rootBounds;
        if (options.Root is null && !context.IsTop && visible is { } inFrame)
        {
            // The implicit root of a nested document: up through the iframes to the top-level viewport, mapped back.
            (visible, var top) = ThroughFrames(context, inFrame, options.RootMargin);
            reportedRoot = SameOriginWithTop(context) ? top : null;
        }
        else if (options.Root is null && !context.IsTop)
        {
            reportedRoot = SameOriginWithTop(context) ? ThroughFrames(context, box, options.RootMargin).Root : null;
        }

        if (visible is not { } intersection)
        {
            return new ScriptIntersectionEntry(target, time, reportedRoot, box, default, false, 0);
        }

        var targetArea = (double)box.Width * box.Height;
        var ratio = targetArea > 0 ? Math.Min(1, (double)intersection.Width * intersection.Height / targetArea) : 1;
        return new ScriptIntersectionEntry(target, time, reportedRoot, box, intersection, true, ratio);
    }

    private static bool SameOriginWithTop(BrowsingContext context)
    {
        var top = context;
        while (top.Parent is { } parent)
        {
            top = parent;
        }

        return context.Document is { } document && top.Document is { } topDocument
               && document.Url.Scheme == topDocument.Url.Scheme && document.Url.Host == topDocument.Url.Host
               && document.Url.Port == topDocument.Url.Port;
    }

    /// <summary>
    /// A visible rectangle of a nested document's viewport carried up through its iframes: clipped by each iframe's content
    /// box, the clips around it and its document's viewport (the top-level one with the root margin), and mapped back into
    /// the nested document's coordinates. Also returns the top-level viewport in those coordinates.
    /// </summary>
    private static (Rect? Visible, Rect Root) ThroughFrames(BrowsingContext context, Rect rect, ScriptMarginLength[] margin)
    {
        float dx = 0, dy = 0;
        Rect? visible = rect;
        var current = context;
        while (current.Parent is { } parent && current.Container is { } frame)
        {
            if (parent.Fragments is not { } parentFragments)
            {
                return (null, default);
            }

            var geometry = TargetGeometry.Find(parent, parentFragments, frame, null);
            if (geometry.Box is not { } frameBox || geometry.Fragment is not { } fragment)
            {
                return (null, default);
            }

            var content = new Rect(frameBox.X + fragment.Border.Left + fragment.Padding.Left, frameBox.Y + fragment.Border.Top + fragment.Padding.Top,
                current.Viewport.Width, current.Viewport.Height);
            dx += content.X;
            dy += content.Y;
            if (visible is { } v)
            {
                visible = Intersect(new Rect(v.X + content.X, v.Y + content.Y, v.Width, v.Height), content);
                visible = Intersect(visible, geometry.Clip);
                visible = Intersect(visible, ViewportRect(parent, parent.Parent is null ? margin : []));
            }

            current = parent;
        }

        var root = ViewportRect(current, margin);
        return (visible is { } r ? new Rect(r.X - dx, r.Y - dy, r.Width, r.Height) : null,
            new Rect(root.X - dx, root.Y - dy, root.Width, root.Height));
    }

    private static Rect ViewportRect(BrowsingContext context, ScriptMarginLength[] margin)
    {
        var size = context.IsTop ? context.Page.CssViewport : context.Viewport;
        return Inflate(new Rect(0, 0, size.Width, size.Height), margin);
    }

    /// <summary>A rectangle grown by a root margin (top, right, bottom, left); percentages of its width or height.</summary>
    private static Rect Inflate(Rect rect, ScriptMarginLength[] margin)
    {
        if (margin.Length != 4)
        {
            return rect;
        }

        float Resolve(ScriptMarginLength length, float basis) => (float)(length.Percent ? length.Value * basis / 100 : length.Value);
        var top = Resolve(margin[0], rect.Height);
        var right = Resolve(margin[1], rect.Width);
        var bottom = Resolve(margin[2], rect.Height);
        var left = Resolve(margin[3], rect.Width);
        return new Rect(rect.X - left, rect.Y - top, Math.Max(0, rect.Width + left + right), Math.Max(0, rect.Height + top + bottom));
    }

    /// <summary>The intersection of two rectangles, edge-adjacent ones included (zero area); null if they do not touch.</summary>
    private static Rect? Intersect(Rect? a, Rect? b)
    {
        if (a is not { } first)
        {
            return null;
        }

        if (b is not { } second)
        {
            return first;
        }

        var left = Math.Max(first.X, second.X);
        var top = Math.Max(first.Y, second.Y);
        var right = Math.Min(first.X + first.Width, second.X + second.Width);
        var bottom = Math.Min(first.Y + first.Height, second.Y + second.Height);
        return right < left || bottom < top ? null : new Rect(left, top, right - left, bottom - top);
    }

    /// <summary>
    /// An element's border box in its document's viewport coordinates (the union of its boxes, as getBoundingClientRect),
    /// its first box fragment, and the clip of the clipping boxes around it (scroll containers, overflow clip), all in
    /// viewport coordinates. With a root element: the clip counts only the boxes inside the root, InsideRoot says whether
    /// the element is inside it, and Root is the root's padding box (if it clips) or border box.
    /// </summary>
    private sealed class TargetGeometry
    {
        public Rect? Box { get; private set; }
        public BoxFragment? Fragment { get; private set; }
        public Rect? Clip { get; private set; }
        public Rect? Root { get; private set; }
        public bool InsideRoot { get; private set; }

        public static TargetGeometry Find(BrowsingContext context, FragmentTree fragments, Element target, Element? root)
        {
            var geometry = new TargetGeometry { InsideRoot = root is null };
            geometry.Walk(context, fragments.Root, default, null, inFixed: false, insideRoot: root is null, target, root);
            return geometry;
        }

        private void Walk(BrowsingContext context, Fragment fragment, Point origin, Rect? clip, bool inFixed, bool insideRoot,
            Element target, Element? root)
        {
            var position = new Point(origin.X + fragment.Offset.X, origin.Y + fragment.Offset.Y);
            IReadOnlyList<Fragment> children;
            switch (fragment)
            {
                case BoxFragment box:
                    var scroll = inFixed ? default : context.Scroll;
                    var border = new Rect(position.X - scroll.X, position.Y - scroll.Y, box.Size.Width, box.Size.Height);
                    var padding = new Rect(border.X + box.Border.Left, border.Y + box.Border.Top,
                        Math.Max(0, border.Width - box.Border.Left - box.Border.Right),
                        Math.Max(0, border.Height - box.Border.Top - box.Border.Bottom));
                    var clips = box.ClipsOverflow || box.IsScrollContainer;
                    if (box.Style.Position == Position.Fixed)
                    {
                        // Its containing block is the viewport: the clips of its ancestors do not apply.
                        clip = null;
                    }

                    if (box.Node == target)
                    {
                        if (Box is { } seen)
                        {
                            var left = Math.Min(seen.X, border.X);
                            var top = Math.Min(seen.Y, border.Y);
                            Box = new Rect(left, top, Math.Max(seen.X + seen.Width, border.X + border.Width) - left,
                                Math.Max(seen.Y + seen.Height, border.Y + border.Height) - top);
                        }
                        else
                        {
                            Box = border;
                            Fragment = box;
                            Clip = clip;
                            InsideRoot = insideRoot;
                        }

                        return;
                    }

                    if (root is not null && box.Node == root)
                    {
                        Root ??= clips ? padding : border;
                        insideRoot = true;
                        clip = null;
                    }
                    else if (clips)
                    {
                        clip = Intersect(clip, padding) ?? new Rect(padding.X, padding.Y, 0, 0);
                    }

                    inFixed |= box.Style.Position == Position.Fixed;
                    if (box.IsScrollContainer && box.Node is { } node && context.ElementScroll.TryGetValue(node, out var offset))
                    {
                        position = new Point(position.X - offset.X, position.Y - offset.Y);
                    }

                    children = box.Children;
                    break;
                case LineFragment line:
                    children = line.Children;
                    break;
                default:
                    return;
            }

            foreach (var child in children)
            {
                Walk(context, child, position, clip, inFixed, insideRoot, target, root);
            }
        }
    }

    // --- ResizeObserver ---

    int IScriptHost.CreateResizeObserver(ScriptCallback callback)
    {
        var observer = new ResizeObserverState(++_lastObserverId, callback);
        _resizeObservers.Add(observer);
        return observer.Id;
    }

    void IScriptHost.ObserveResize(int observer, Element target, ScriptResizeBox box)
    {
        if (_resizeObservers.Find(o => o.Id == observer) is not { } state)
        {
            return;
        }

        state.Observations.RemoveAll(o => o.Target == target);
        state.Observations.Add(new ResizeObservation(target, box));
        _context?.Page.RequestFrame();
    }

    void IScriptHost.UnobserveResize(int observer, Element target) =>
        _resizeObservers.Find(o => o.Id == observer)?.Observations.RemoveAll(o => o.Target == target);

    void IScriptHost.DisconnectResizeObserver(int observer) => _resizeObservers.Find(o => o.Id == observer)?.Observations.Clear();

    /// <summary>
    /// The Resize Observer steps of the rendering update, after layout: gather the observations whose size changed and are
    /// deeper than the shallowest target reported in this update, broadcast them (each observer's callback once, with its
    /// entries), lay out again and repeat; observations left over then are the loop limit, reported to the console.
    /// </summary>
    public void RunResizeObservations()
    {
        if (_disposed || _context is null || _resizeObservers.All(o => o.Observations.Count == 0))
        {
            return;
        }

        var depth = 0;
        while (Gather(depth, out var skipped) is { Count: > 0 } active)
        {
            depth = Broadcast(active);
            UpdateLayout();
            if (_disposed)
            {
                return;
            }

            if (Gather(depth, out skipped).Count == 0)
            {
                if (skipped)
                {
                    _console(ConsoleLevel.Error, ResizeLoopError, _document.Url.Href, 0);
                }

                return;
            }
        }
    }

    /// <summary>The observations whose size changed and whose target is deeper than <paramref name="depth"/>; skipped: changed ones not deeper.</summary>
    private List<(ResizeObserverState Observer, ResizeObservation Observation, Size Size, int Depth)> Gather(int depth, out bool skipped)
    {
        skipped = false;
        var active = new List<(ResizeObserverState, ResizeObservation, Size, int)>();
        foreach (var observer in _resizeObservers)
        {
            foreach (var observation in observer.Observations)
            {
                var size = BoxSizes(observation.Target).For(observation.Box);
                if (size == observation.LastReported)
                {
                    continue;
                }

                var targetDepth = Depth(observation.Target);
                if (targetDepth > depth)
                {
                    active.Add((observer, observation, size, targetDepth));
                }
                else
                {
                    skipped = true;
                }
            }
        }

        return active;
    }

    /// <summary>Calls each observer with entries once, in creation order; returns the depth of the shallowest target reported.</summary>
    private int Broadcast(List<(ResizeObserverState Observer, ResizeObservation Observation, Size Size, int Depth)> active)
    {
        var shallowest = int.MaxValue;
        foreach (var group in active.GroupBy(a => a.Observer))
        {
            var entries = new List<ScriptResizeEntry>();
            foreach (var (_, observation, size, depth) in group)
            {
                var sizes = BoxSizes(observation.Target);
                entries.Add(new ScriptResizeEntry(observation.Target, sizes.ContentRect, sizes.BorderBox, sizes.ContentBox, sizes.DevicePixelContentBox));
                observation.LastReported = size;
                shallowest = Math.Min(shallowest, depth);
            }

            Report(Timed(() => _realm.Invoke(group.Key.Callback, [entries])));
            PerformMicrotaskCheckpoint();
        }

        return shallowest;
    }

    private static int Depth(Node node)
    {
        var depth = 0;
        for (var parent = node.ParentNode; parent is not null; parent = parent.ParentNode)
        {
            depth++;
        }

        return depth;
    }

    private readonly record struct ResizeSizes(Rect ContentRect, Size BorderBox, Size ContentBox, Size DevicePixelContentBox)
    {
        public Size For(ScriptResizeBox box) => box switch
        {
            ScriptResizeBox.BorderBox => BorderBox,
            ScriptResizeBox.DevicePixelContentBox => DevicePixelContentBox,
            _ => ContentBox,
        };
    }

    /// <summary>The boxes of an element now (0×0 without a box): its first box fragment, without the scrollbars.</summary>
    private ResizeSizes BoxSizes(Element element)
    {
        if (_context?.Fragments is not { } fragments || element.NodeDocument != _document || !element.IsConnected
            || TargetGeometry.Find(_context, fragments, element, null).Fragment is not { } box)
        {
            return default;
        }

        var width = Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right - box.VerticalScrollbarWidth);
        var height = Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom - box.HorizontalScrollbarHeight);
        var scale = DevicePixelRatio;
        return new ResizeSizes(new Rect(box.Padding.Left, box.Padding.Top, width, height), box.Size, new Size(width, height),
            new Size(MathF.Round(width * scale), MathF.Round(height * scale)));
    }

    // --- requestIdleCallback ---

    int IScriptHost.RequestIdleCallback(ScriptCallback callback, double timeoutMilliseconds)
    {
        var id = ++_lastIdleId;
        var due = double.IsFinite(timeoutMilliseconds) && timeoutMilliseconds > 0 ? Now + timeoutMilliseconds : double.PositiveInfinity;
        _idleCallbacks.Add(new IdleCallback(id, callback, due));
        ScheduleIdle();
        return id;
    }

    void IScriptHost.CancelIdleCallback(int id) => _idleCallbacks.RemoveAll(idle => idle.Id == id);

    private void ScheduleIdle()
    {
        if (_idleScheduled || _disposed || _idleCallbacks.Count == 0)
        {
            return;
        }

        _idleScheduled = true;
        _ = IdleAsync();
    }

    private async Task IdleAsync()
    {
        // Behind every task queued so far: the timers that are due and the page's work come first.
        await Task.Yield();
        _idleScheduled = false;
        if (_disposed)
        {
            return;
        }

        RunIdleCallbacks();
        ScheduleIdle();
    }

    /// <summary>
    /// The idle callbacks whose timeout passed run with didTimeout; else, when no timer is due, an idle period starts and
    /// the callbacks queued before it run, each with the time left until the next timer (at most 50 ms).
    /// </summary>
    private void RunIdleCallbacks()
    {
        var now = Now;
        var timedOut = _idleCallbacks.Where(idle => idle.TimeoutDue <= now).ToList();
        if (timedOut.Count > 0)
        {
            foreach (var idle in timedOut)
            {
                if (_idleCallbacks.Remove(idle))
                {
                    Report(Timed(() => _realm.Invoke(idle.Callback, [true, 0d])));
                    PerformMicrotaskCheckpoint();
                }
            }

            return;
        }

        var next = NextTimer();
        if (next is not null && next.Due <= now)
        {
            return;
        }

        var end = Math.Min(now + MaxIdlePeriod, next?.Due ?? double.PositiveInfinity);
        foreach (var idle in _idleCallbacks.ToList())
        {
            if (_disposed || Now >= end)
            {
                break;
            }

            if (_idleCallbacks.Remove(idle))
            {
                Report(Timed(() => _realm.Invoke(idle.Callback, [false, Math.Max(0, end - Now)])));
                PerformMicrotaskCheckpoint();
            }
        }
    }
}
