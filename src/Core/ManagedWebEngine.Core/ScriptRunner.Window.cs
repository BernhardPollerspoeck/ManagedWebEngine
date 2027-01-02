using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The window and layout side of the script host (#1173): computed style, element geometry and scrolling from the
/// context's fragments (laid out synchronously first when the document is dirty), the viewport, requestAnimationFrame and
/// the resize and scroll events of the rendering update, matchMedia, and location and history, whose navigations go to the
/// host as messages. Without a browsing context (unit tests of the bindings) layout queries see no boxes.
/// </summary>
internal sealed partial class ScriptRunner
{
    private readonly List<(int Id, ScriptCallback Callback)> _animationFrames = [];
    private readonly Dictionary<Node, Point> _reportedElementScroll = [];
    private int _lastAnimationFrameId;
    private Size? _reportedViewport;
    private Point _reportedScroll;
    private string? _historyState;

    /// <summary>
    /// The rendering update's steps for this document before style and layout (HTML, "update the rendering"): resize at the
    /// window if the viewport changed since the last frame, scroll at the document if the viewport scrolled and at every
    /// scroll container that scrolled (and scrollend where it no longer moves: an instant scroll, or the last frame of a
    /// smooth one, #1292), then the animation frame callbacks queued before this frame, each once, with the
    /// frame's time; then a microtask checkpoint.
    /// </summary>
    public void RunRenderingSteps()
    {
        if (_disposed || _context is null)
        {
            return;
        }

        var viewport = Viewport();
        if (_reportedViewport is { } reported && reported != viewport)
        {
            _document.DefaultView?.DispatchEvent(new Event("resize") { IsTrusted = true });
        }

        _reportedViewport = viewport;
        if (_context.Scroll != _reportedScroll)
        {
            _reportedScroll = _context.Scroll;
            _document.DispatchEvent(new Event("scroll") { Bubbles = true, IsTrusted = true });
            if (!_context.ScrollAnimations.IsAnimating(_document))
            {
                _document.DispatchEvent(new Event("scrollend") { Bubbles = true, IsTrusted = true });
            }
        }

        foreach (var (node, offset) in _context.ElementScroll.ToList())
        {
            if (_reportedElementScroll.GetValueOrDefault(node) != offset)
            {
                _reportedElementScroll[node] = offset;
                node.DispatchEvent(new Event("scroll") { IsTrusted = true });
                if (!_context.ScrollAnimations.IsAnimating(node))
                {
                    node.DispatchEvent(new Event("scrollend") { IsTrusted = true });
                }
            }
        }

        // Scroll containers that are gone (or no longer scrolled) are forgotten, so their nodes are not kept.
        foreach (var node in _reportedElementScroll.Keys.Where(node => !_context.ElementScroll.ContainsKey(node)).ToList())
        {
            _reportedElementScroll.Remove(node);
        }

        // Update animations and send events (#1429): the notices of the animations go to the realm's listeners.
        SendAnimationNotices();
        if (_animationFrames.Count > 0)
        {
            var frames = _animationFrames.ToList();
            _animationFrames.Clear();
            var time = Now;
            foreach (var (_, callback) in frames)
            {
                Report(Timed(() => _realm.Invoke(callback, [time])));
            }
        }

        PerformMicrotaskCheckpoint();
    }

    /// <summary>
    /// The host went back or forward to an entry of this document (<see cref="PopState"/>): the document's URL and the
    /// history state become the entry's, popstate fires at the window, and hashchange when only the fragment changed.
    /// </summary>
    public void PopState(string url, string? state)
    {
        if (_disposed || !Url.TryParse(url, null, out var parsed))
        {
            return;
        }

        var old = _document.Url;
        _document.Url = parsed!;
        _historyState = state;
        // :target follows the fragment of the entry gone back or forward to (#1234).
        if (old.Fragment != parsed!.Fragment)
        {
            TargetElement.Update(_document);
        }

        _document.DefaultView?.DispatchEvent(new PopStateEvent("popstate") { State = state, IsTrusted = true });
        if (old.Fragment != parsed!.Fragment && WithoutFragment(old.Href) == WithoutFragment(parsed.Href))
        {
            _document.DefaultView?.DispatchEvent(new HashChangeEvent("hashchange") { OldUrl = old.Href, NewUrl = parsed.Href, IsTrusted = true });
        }

        PerformMicrotaskCheckpoint();
    }

    private Size Viewport() => _context is null ? default : _context.IsTop ? _context.Page.CssViewport : _context.Viewport;

    private float DevicePixelRatio => _context?.Page.DeviceScale ?? 1;

    /// <summary>Styles and lays out the dirty part of the page now, so the fragments answer for the document as it is.</summary>
    private void UpdateLayout() => _context?.Page.UpdateLayoutNow();

    IReadOnlyDictionary<string, string> IScriptHost.GetComputedStyle(Element element, string? pseudoElement)
    {
        // Only the style (#1620); a value whose resolved value depends on layout lays the page out when it is read.
        if (_context is { } context)
        {
            context.Page.UpdateStyleNow(context);
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!element.IsConnected || element.NodeDocument != _document || ElementStyle.Of(element) is not { } styles)
        {
            return values;
        }

        var style = pseudoElement switch
        {
            "::before" => styles.Before,
            "::after" => styles.After,
            _ => styles.Style,
        };
        if (style is null)
        {
            return values;
        }

        foreach (var property in InspectorData.ComputedProperties)
        {
            values[InspectorData.Kebab(property.Name)] = property.GetValue(style) is Css.Display display
                ? DisplayText(display)
                : InspectorData.ComputedText(property.GetValue(style));
        }

        foreach (var (name, value) in style.CustomProperties)
        {
            values[name] = value;
        }

        var dependent = pseudoElement is null ? LayoutDependentProperties(style) : [];
        return dependent.Count == 0 ? values : new LayoutDependentValues(values, dependent, () => ResolveLayoutValues(element, style, dependent, values));
    }

    // The properties whose resolved value is the used value (CSSOM, getComputedStyle), as in Chrome: width and height other
    // than a length (auto, a percentage, calc(), an intrinsic size) and the percentage and calc() insets of a positioned box.
    private static List<string> LayoutDependentProperties(ComputedStyle style)
    {
        var names = new List<string>();
        if (style.Width.Kind != LengthKind.Length || style.Width.Calc is not null)
        {
            names.Add("width");
        }

        if (style.Height.Kind != LengthKind.Length || style.Height.Calc is not null)
        {
            names.Add("height");
        }

        if (style.Position != Position.Static)
        {
            foreach (var (name, inset) in (ReadOnlySpan<(string, LengthPercentageAuto)>)[("top", style.Top), ("right", style.Right),
                ("bottom", style.Bottom), ("left", style.Left)])
            {
                if (inset.Kind == LengthKind.Percentage || inset.Calc is not null)
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    // Lays the page out and puts the used values of the properties into the values; an element without a box (display: none)
    // and an inline box (width and height) keep their computed values.
    private void ResolveLayoutValues(Element element, ComputedStyle style, List<string> names, Dictionary<string, string> values)
    {
        UpdateLayout();
        if (FirstBox(element) is not { } box)
        {
            return;
        }

        Size? containingBlock = null;
        foreach (var name in names)
        {
            float? used = name switch
            {
                "width" when box.Box is not InlineBox => style.BoxSizing == BoxSizing.BorderBox
                    ? box.Size.Width
                    : Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right - box.VerticalScrollbarWidth),
                "height" when box.Box is not InlineBox => style.BoxSizing == BoxSizing.BorderBox
                    ? box.Size.Height
                    : Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom - box.HorizontalScrollbarHeight),
                "top" => style.Top.Resolve((containingBlock ??= ContainingBlockSize(element, style)).Height),
                "bottom" => style.Bottom.Resolve((containingBlock ??= ContainingBlockSize(element, style)).Height),
                "left" => style.Left.Resolve((containingBlock ??= ContainingBlockSize(element, style)).Width),
                "right" => style.Right.Resolve((containingBlock ??= ContainingBlockSize(element, style)).Width),
                _ => null,
            };
            if (used is { } value && values.ContainsKey(name))
            {
                values[name] = InspectorData.ComputedText(value);
            }
        }
    }

    // The size of a positioned element's containing block: for a relative or sticky box its parent's content box, for an
    // absolute box the padding box of the nearest positioned or transformed ancestor, for a fixed box the nearest transformed
    // one; else the viewport (the initial containing block).
    private Size ContainingBlockSize(Element element, ComputedStyle style)
    {
        var inFlow = style.Position is Position.Relative or Position.Sticky;
        for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
        {
            var ancestorStyle = ElementStyle.Of(ancestor)?.Style;
            if (ancestorStyle is null || FirstBox(ancestor) is not { } box)
            {
                continue;
            }

            if (inFlow && box.Box is not InlineBox)
            {
                return new Size(Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.Padding.Left - box.Padding.Right),
                    Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.Padding.Top - box.Padding.Bottom));
            }

            if (!inFlow && (ancestorStyle.HasTransform || (style.Position == Position.Absolute && ancestorStyle.Position != Position.Static)))
            {
                return new Size(Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right),
                    Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom));
            }
        }

        return Viewport();
    }

    private BoxFragment? FirstBox(Element element)
    {
        if (_context?.Fragments is not { } fragments || element.NodeDocument != _document)
        {
            return null;
        }

        var boxes = new List<PlacedBox>();
        CollectBoxes(fragments.Root, default, default, element, boxes, inFixed: false, Matrix3D.Identity);
        return boxes.Count > 0 ? boxes[0].Fragment : null;
    }

    /// <summary>
    /// The values of getComputedStyle where some depend on layout (#1620): the page is laid out only when one of those is read
    /// (or all values are), so reading any other property costs no layout.
    /// </summary>
    private sealed class LayoutDependentValues(Dictionary<string, string> values, IReadOnlyCollection<string> dependent, Action resolve)
        : IReadOnlyDictionary<string, string>
    {
        private bool _resolved;

        public int Count => values.Count;

        public IEnumerable<string> Keys => values.Keys;

        public IEnumerable<string> Values => Resolved().Values;

        public string this[string key] => Resolve(key)[key];

        public bool ContainsKey(string key) => values.ContainsKey(key);

        public bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out string value) =>
            Resolve(key).TryGetValue(key, out value);

        public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => Resolved().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        private Dictionary<string, string> Resolve(string key) => dependent.Contains(key) ? Resolved() : values;

        private Dictionary<string, string> Resolved()
        {
            if (!_resolved)
            {
                _resolved = true;
                resolve();
            }

            return values;
        }
    }

    /// <summary>The computed display as CSS text (the short keywords where CSS has them).</summary>
    private static string DisplayText(Css.Display display)
    {
        var text = display.Outside switch
        {
            DisplayOutside.None => "none",
            DisplayOutside.Contents => "contents",
            DisplayOutside.Block or DisplayOutside.Inline => (display.Outside, display.Inside) switch
            {
                (DisplayOutside.Block, DisplayInside.Flow) => display.ListItem ? "list-item" : "block",
                (DisplayOutside.Block, DisplayInside.FlowRoot) => "flow-root",
                (DisplayOutside.Block, DisplayInside.Flex) => "flex",
                (DisplayOutside.Block, DisplayInside.Grid) => "grid",
                (DisplayOutside.Block, DisplayInside.Table) => "table",
                (DisplayOutside.Inline, DisplayInside.Flow) => "inline",
                (DisplayOutside.Inline, DisplayInside.FlowRoot) => "inline-block",
                (DisplayOutside.Inline, DisplayInside.Flex) => "inline-flex",
                (DisplayOutside.Inline, DisplayInside.Grid) => "inline-grid",
                _ => "inline-table",
            },
            _ => InspectorData.Kebab(display.Outside.ToString()),
        };
        return text;
    }

    string IScriptHost.GetInnerText(Element element)
    {
        UpdateLayout();
        return element.NodeDocument == _document ? RenderedText.Of(element) : element.TextContent ?? string.Empty;
    }

    IReadOnlyList<Rect> IScriptHost.GetRangeTextRects(Dom.Range range)
    {
        UpdateLayout();
        if (_context?.Fragments is not { } fragments || range.StartContainer.NodeDocument != _document)
        {
            return [];
        }

        // The range's boundary points mapped to text as the selection paints them (TextSelection.ToText).
        var start = TextSelection.ToText(range.StartContainer, range.StartOffset, forward: true);
        var end = range.Collapsed ? start : TextSelection.ToText(range.EndContainer, range.EndOffset, forward: false);
        if (start is not { } first || end is not { } last || TextRange.Compare(first, last) >= 0)
        {
            return [];
        }

        var scroll = _context.Scroll;
        return _context.Pipeline.GetSelectionRects(fragments, TextRange.Between(first, last))
            .Select(rect => rect with { X = rect.X - scroll.X, Y = rect.Y - scroll.Y })
            .ToList();
    }

    ElementLayout? IScriptHost.GetElementLayout(Element element)
    {
        UpdateLayout();
        if (_context?.Fragments is not { } fragments || element.NodeDocument != _document)
        {
            return null;
        }

        var boxes = new List<PlacedBox>();
        CollectBoxes(fragments.Root, default, default, element, boxes, inFixed: false, Matrix3D.Identity);
        if (boxes.Count == 0)
        {
            return null;
        }

        var scroll = _context.Scroll;
        var rects = boxes.Select(box => box.InFixed
            ? box.Scrolled
            : box.Scrolled with { X = box.Scrolled.X - scroll.X, Y = box.Scrolled.Y - scroll.Y }).ToArray();
        var first = boxes[0];
        var layout = Union(boxes.Select(box => box.Layout));

        // The offset parent (CSSOM View): none for the root, the body and fixed boxes; else the nearest positioned ancestor,
        // a td, th or table for a static element, or the body.
        Element? offsetParent = null;
        var offset = layout;
        var isRoot = element == _document.DocumentElement || element == _document.Body;
        if (!isRoot && first.Fragment.Style.Position != Position.Fixed)
        {
            for (var ancestor = element.ParentElement; ancestor is not null; ancestor = ancestor.ParentElement)
            {
                var ancestorStyle = ElementStyle.Of(ancestor)?.Style;
                if (ancestor == _document.Body || (ancestorStyle is not null && ancestorStyle.Position != Position.Static)
                    || (first.Fragment.Style.Position == Position.Static && ancestor.LocalName is "td" or "th" or "table"))
                {
                    offsetParent = ancestor;
                    break;
                }
            }

            var parentBoxes = new List<PlacedBox>();
            if (offsetParent is not null)
            {
                CollectBoxes(fragments.Root, default, default, offsetParent, parentBoxes, inFixed: false, Matrix3D.Identity);
            }

            // An offset parent body measures from the initial containing block, as browsers do.
            if (parentBoxes.Count > 0 && offsetParent != _document.Body)
            {
                var parent = parentBoxes[0];
                offset = layout with
                {
                    X = layout.X - parent.Layout.X - parent.Fragment.Border.Left,
                    Y = layout.Y - parent.Layout.Y - parent.Fragment.Border.Top,
                };
            }
        }

        var box = first.Fragment;
        var inline = box.Style.Display is { Outside: DisplayOutside.Inline, Inside: DisplayInside.Flow };
        var client = inline
            ? default
            : new Rect(box.Border.Left, box.Border.Top,
                Math.Max(0, box.Size.Width - box.Border.Left - box.Border.Right - box.VerticalScrollbarWidth),
                Math.Max(0, box.Size.Height - box.Border.Top - box.Border.Bottom - box.HorizontalScrollbarHeight));
        double scrollLeft = 0, scrollTop = 0, scrollWidth = client.Width, scrollHeight = client.Height;
        if (element == _document.DocumentElement)
        {
            scrollLeft = scroll.X;
            scrollTop = scroll.Y;
            scrollWidth = Math.Max(_context.DocumentSize.Width, Viewport().Width);
            scrollHeight = Math.Max(_context.DocumentSize.Height, Viewport().Height);
        }
        else if (box.IsScrollContainer)
        {
            var offsetNow = _context.ElementScroll.GetValueOrDefault(element);
            scrollLeft = offsetNow.X;
            scrollTop = offsetNow.Y;
            scrollWidth = Math.Max(client.Width, box.ScrollableOverflow.X + box.ScrollableOverflow.Width - box.Border.Left);
            scrollHeight = Math.Max(client.Height, box.ScrollableOverflow.Y + box.ScrollableOverflow.Height - box.Border.Top);
        }

        return new ElementLayout(rects, offsetParent, offset, client, scrollLeft, scrollTop, scrollWidth, scrollHeight);
    }

    /// <summary>
    /// A box fragment of an element with its border box in document coordinates: Layout as laid out, Scrolled moved by the
    /// scroll offsets of the scroll containers around it and mapped by the transforms on it and around it (the bounds of the
    /// projected border box, CSSOM View). InFixed: inside a fixed box, so the viewport's scroll does not move it.
    /// </summary>
    private readonly record struct PlacedBox(BoxFragment Fragment, Rect Layout, Rect Scrolled, bool InFixed);

    // toDocument: the matrix the parent box hands its children: its accumulated transform, kept in 3D inside a 3D rendering
    // context (preserve-3d) and flattened where the context ends; parentPerspective: the perspective it gives its children.
    private void CollectBoxes(Fragment fragment, Point layoutOrigin, Point scrolledOrigin, Element element, List<PlacedBox> boxes,
        bool inFixed, Matrix3D toDocument, Matrix3D? parentPerspective = null)
    {
        var layout = new Point(layoutOrigin.X + fragment.Offset.X, layoutOrigin.Y + fragment.Offset.Y);
        var scrolled = new Point(scrolledOrigin.X + fragment.Offset.X, scrolledOrigin.Y + fragment.Offset.Y);
        IReadOnlyList<Fragment> children;
        Matrix3D? perspective = null;
        switch (fragment)
        {
            case BoxFragment box:
                var borderBox = new Rect(scrolled.X, scrolled.Y, box.Size.Width, box.Size.Height);
                if (box.Box is not InlineBox)
                {
                    var local = TransformMatrices.Of(box.Style, borderBox) ?? Matrix3D.Identity;
                    if (parentPerspective is { } parentMatrix)
                    {
                        local = Matrix3D.Then(local, parentMatrix);
                    }

                    var accumulated = local.IsIdentity ? toDocument : Matrix3D.Then(local, toDocument);
                    if (box.Node == element)
                    {
                        boxes.Add(new PlacedBox(box, new Rect(layout.X, layout.Y, box.Size.Width, box.Size.Height),
                            accumulated.IsIdentity ? borderBox : Bounds(accumulated, borderBox), inFixed));
                    }

                    // The children stay in this box's 3D space only if it preserves 3D; else they are flattened into its plane.
                    toDocument = box.Style.TransformStyle == TransformStyle.Preserve3D ? accumulated : accumulated.Flatten();
                    perspective = TransformMatrices.PerspectiveOf(box.Style, borderBox);
                }
                else if (box.Node == element)
                {
                    boxes.Add(new PlacedBox(box, new Rect(layout.X, layout.Y, box.Size.Width, box.Size.Height),
                        toDocument.IsIdentity ? borderBox : Bounds(toDocument, borderBox), inFixed));
                }

                inFixed |= box.Style.Position == Position.Fixed;
                if (box.IsScrollContainer && box.Node is { } node && _context!.ElementScroll.TryGetValue(node, out var offset))
                {
                    scrolled = new Point(scrolled.X - offset.X, scrolled.Y - offset.Y);
                }

                children = box.Children;
                break;
            case LineFragment line:
                // A line passes its box's perspective on to the boxes in it.
                children = line.Children;
                perspective = parentPerspective;
                break;
            default:
                return;
        }

        foreach (var child in children)
        {
            CollectBoxes(child, layout, scrolled, element, boxes, inFixed, toDocument, perspective);
        }
    }

    // The bounding box of the rect's corners mapped by the matrix (corners behind the viewer left out).
    private static Rect Bounds(Matrix3D matrix, Rect rect) => Union(((Point[])[new(rect.X, rect.Y), new(rect.X + rect.Width, rect.Y),
            new(rect.X, rect.Y + rect.Height), new(rect.X + rect.Width, rect.Y + rect.Height)])
        .Select(matrix.Map)
        .Where(corner => float.IsFinite(corner.X) && float.IsFinite(corner.Y))
        .Select(corner => new Rect(corner.X, corner.Y, 0, 0)));

    private static Rect Union(IEnumerable<Rect> rects)
    {
        float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
        foreach (var rect in rects)
        {
            left = Math.Min(left, rect.X);
            top = Math.Min(top, rect.Y);
            right = Math.Max(right, rect.X + rect.Width);
            bottom = Math.Max(bottom, rect.Y + rect.Height);
        }

        return left > right ? default : new Rect(left, top, right - left, bottom - top);
    }

    void IScriptHost.ScrollElement(Element element, double left, double top, ScriptScrollBehavior behavior, bool relative)
    {
        UpdateLayout();
        if (_context is null)
        {
            return;
        }

        if (element == _document.DocumentElement || (element == _document.Body && _document.Mode == DocumentMode.Quirks))
        {
            var scroll = _context.Scroll;
            _context.ScriptScroll(null, new Point((float)left, (float)top), behavior, relative ? Direction(scroll, left, top) : default);
            return;
        }

        if (_context.ScrollContainerOf(element) is { } scrolled)
        {
            var current = _context.ElementScroll.GetValueOrDefault(element);
            _context.ScriptScroll(scrolled, new Point((float)left, (float)top), behavior,
                relative ? Direction(current, left, top) : default);
        }
    }

    // The direction of a scrollBy from current to (left, top), for the scroll snap of its end (#1292).
    private static Point Direction(Point current, double left, double top) =>
        new(Math.Sign(left - current.X), Math.Sign(top - current.Y));

    void IScriptHost.ScrollIntoView(Element element, bool alignToTop, ScriptScrollBehavior behavior)
    {
        UpdateLayout();
        if (_context?.Fragments is not { } fragments)
        {
            return;
        }

        var boxes = new List<PlacedBox>();
        CollectBoxes(fragments.Root, default, default, element, boxes, inFixed: false, Matrix3D.Identity);
        if (boxes.Count == 0 || boxes[0].InFixed)
        {
            return;
        }

        var rect = Union(boxes.Select(box => box.Scrolled));
        var viewport = Viewport();
        var scroll = _context.Scroll;
        var x = rect.X < scroll.X || rect.X + rect.Width > scroll.X + viewport.Width ? rect.X : scroll.X;
        var y = alignToTop ? rect.Y : rect.Y + rect.Height - viewport.Height;
        _context.ScriptScroll(null, new Point(x, y), behavior);
    }

    ScriptViewport IScriptHost.GetViewport()
    {
        var viewport = Viewport();
        var scroll = _context?.Scroll ?? default;
        return new ScriptViewport(viewport.Width, viewport.Height, DevicePixelRatio, scroll.X, scroll.Y);
    }

    void IScriptHost.ScrollViewport(double x, double y, ScriptScrollBehavior behavior, bool relative)
    {
        UpdateLayout();
        if (_context is { } context)
        {
            context.ScriptScroll(null, new Point((float)x, (float)y), behavior, relative ? Direction(context.Scroll, x, y) : default);
        }
    }

    Element? IScriptHost.ElementFromPoint(double x, double y)
    {
        UpdateLayout();
        if (_context?.Fragments is not { } fragments || !double.IsFinite(x) || !double.IsFinite(y))
        {
            return null;
        }

        var scroll = _context.Scroll;
        var node = _context.Pipeline.HitTest(fragments, new Point((float)x + scroll.X, (float)y + scroll.Y), scroll, _context.ElementScroll);
        while (node is not null and not Element)
        {
            node = node.ParentNode;
        }

        return node as Element;
    }

    bool IScriptHost.ExecCommand(string command, string value)
    {
        // The commands read the computed style (formatting state, line feeds in pre).
        UpdateLayout();
        return _context?.Page.ExecCommand(_document, command, value, (markup, context) => ((IScriptHost)this).ParseFragment(markup, context, false)) ?? false;
    }

    string IScriptHost.QueryCommand(EditingQuery query, string command)
    {
        if (query is EditingQuery.State or EditingQuery.Value)
        {
            // State and value read the computed style.
            UpdateLayout();
        }

        return _context?.Page.QueryCommand(_document, query, command) ?? (query == EditingQuery.Value ? string.Empty : "false");
    }

    int IScriptHost.RequestAnimationFrame(ScriptCallback callback)
    {
        var id = ++_lastAnimationFrameId;
        _animationFrames.Add((id, callback));
        _context?.Page.RequestFrame();
        return id;
    }

    void IScriptHost.CancelAnimationFrame(int id) => _animationFrames.RemoveAll(frame => frame.Id == id);

    bool IScriptHost.MatchMedia(string query)
    {
        var sheet = _cssParser.ParseStyleSheet("@media " + query + " {}", new CssParseOptions(_document.Url, CssOrigin.Author));
        return sheet.Rules is [MediaRule rule]
               && _styleEngine.MatchesMedia(rule.Media, new StyleEnvironment(Viewport(), DevicePixelRatio)
               {
                   MediaType = _context?.Page.Printing == true ? CssMediaType.Print : CssMediaType.Screen,
               });
    }

    string IScriptHost.ImageCurrentSrc(Element img) => _context?.Page.Images.CurrentSource(img)?.Url.Href ?? string.Empty;

    void IScriptHost.SubmitForm(Element form, Element? submitter, bool requested)
    {
        // A form that is not connected cannot navigate (HTML 4.10.21.3, step 1).
        if (!_disposed && _context is not null && form.IsConnected)
        {
            _context.Page.Submit(_context, form, submitter, fromSubmitMethod: !requested);
        }
    }

    void IScriptHost.ResetForm(Element form) => Forms.Reset(form);

    IReadOnlyList<ScriptFormEntry> IScriptHost.FormEntryList(Element form, Element? submitter) =>
        [.. Forms.FileEntryList(form, submitter, forScript: true).Select(entry => new ScriptFormEntry(entry.Name, entry.Value, entry.File))];

    void IScriptHost.ReportValidity(Element control, string message)
    {
        if (!_disposed && _context is not null)
        {
            _context.Page.ReportValidity(_context, control, message);
        }
    }

    string IScriptHost.DocumentUrl => _document.Url.Href;

    void IScriptHost.Reload()
    {
        if (_disposed || _context is null)
        {
            return;
        }

        if (_context.IsTop)
        {
            _context.Page.Publish(new NavigationRequested(_context.Page.Id, _document.Url.Href, true));
            return;
        }

        var context = _context;
        var url = _document.Url.Href;
        _ = ReloadLaterAsync();

        async Task ReloadLaterAsync()
        {
            await Task.Yield();
            context.Navigate(default, url, revalidate: true);
        }
    }

    void IScriptHost.Navigate(string url, bool replace)
    {
        if (_disposed || _context is null || !Url.TryParse(url, _document.Url, out var target))
        {
            return;
        }

        if (target!.Href.Contains('#') && WithoutFragment(target.Href) == WithoutFragment(_document.Url.Href))
        {
            NavigateToFragment(target, replace);
            return;
        }

        if (_context.IsTop)
        {
            _context.Page.Publish(new NavigationRequested(_context.Page.Id, target.Href, replace));
            return;
        }

        // An iframe navigates itself, after the running script (the navigation replaces this realm).
        var context = _context;
        _ = NavigateLaterAsync();

        async Task NavigateLaterAsync()
        {
            await Task.Yield();
            context.Navigate(default, target.Href, revalidate: false);
        }
    }

    /// <summary>
    /// A fragment navigation in the document (HTML, "navigate to a fragment"): the URL changes, the host gets the history
    /// entry, the viewport scrolls to the fragment's element, and hashchange fires as a task of its own.
    /// </summary>
    private void NavigateToFragment(Url target, bool replace)
    {
        var old = _document.Url;
        // HTML, "navigate": a navigation to the URL the document already has replaces the current entry.
        replace |= old.Href == target.Href;
        _document.Url = target;
        _historyState = null;
        if (_context!.IsTop)
        {
            _context.Page.Publish(new HistoryEntryChanged(_context.Page.Id, target.Href, null, replace));
            if (!replace)
            {
                _context.Page.HistoryLength++;
            }
        }

        var id = Uri.UnescapeDataString(target.Fragment);
        var element = id.Length == 0 ? null : TargetElement.Find(_document, id);
        // :target follows the fragment (#1234).
        TargetElement.Update(_document);
        if (element is not null)
        {
            ((IScriptHost)this).ScrollIntoView(element, alignToTop: true);
        }
        else if (id.Length == 0 || id.Equals("top", StringComparison.OrdinalIgnoreCase))
        {
            _context.ScriptScroll(null, default, ScriptScrollBehavior.Auto);
        }

        if (old.Href == target.Href)
        {
            return;
        }

        _ = FireLaterAsync();

        async Task FireLaterAsync()
        {
            await Task.Yield();
            if (!_disposed)
            {
                _document.DefaultView?.DispatchEvent(new HashChangeEvent("hashchange") { OldUrl = old.Href, NewUrl = target.Href, IsTrusted = true });
                PerformMicrotaskCheckpoint();
            }
        }
    }

    void IScriptHost.PushHistory(string url, string? state, bool replace)
    {
        if (_disposed || !Url.TryParse(url, _document.Url, out var target))
        {
            return;
        }

        _document.Url = target!;
        _historyState = state;
        _context?.Page.SameDocumentNavigated(_context);
        if (_context is { IsTop: true } context)
        {
            context.Page.Publish(new HistoryEntryChanged(context.Page.Id, target!.Href, state, replace));
            if (!replace)
            {
                // The host adds the entry and drops the ones after the current; until it says the new length (SetHistoryLength)
                // the new entry is counted on top.
                context.Page.HistoryLength++;
            }
        }
    }

    void IScriptHost.TraverseHistory(int delta)
    {
        if (_context is { IsTop: true } context)
        {
            context.Page.Publish(new HistoryTraversalRequested(context.Page.Id, delta));
        }
    }

    int IScriptHost.HistoryLength => _context is { IsTop: true } context ? context.Page.HistoryLength : 1;

    string? IScriptHost.HistoryState => _historyState;

    // The document's identity of now (#1274); a document always shows the identity its requests carry, and the page's languages
    // (#1295). A worker has the values its creator had when it started (it has no context of its own).
    ScriptNavigator IScriptHost.Navigator =>
        _context?.Page is { } page
            ? new ScriptNavigator(page.Identity.UserAgent, page.Identity.AppVersion, page.Identity.Platform, page.Identity.Oscpu, page.Languages)
            : _workerNavigator ?? new ScriptNavigator(string.Empty, string.Empty, string.Empty, null, []);

    private static string WithoutFragment(string href) => href.IndexOf('#') is var hash and >= 0 ? href[..hash] : href;
}
