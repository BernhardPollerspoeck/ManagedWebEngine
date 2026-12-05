using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Find in page (#1297): the host's <see cref="Host.Find"/> searches the rendered text of the page and its same-process
/// iframes (<see cref="FindInPage"/>) in document order. Every match is highlighted, the active one in its own colour and
/// scrolled into view (centred when it was off screen), through the scroll containers around it and the iframes it sits in.
/// The count goes to the host as <see cref="FindResult"/>, again whenever a new layout changes it; a new document in the
/// page ends the search.
/// </summary>
internal sealed partial class Page
{
    private sealed record PageMatch(BrowsingContext Context, FindMatch Match);

    // The search text (normalized) while a search is on, else null.
    private string? _findText;
    private bool _findMatchCase;
    private List<PageMatch> _findMatches = [];
    private int _findActive = -1;

    // The fragments each context had when it was searched: a new layout searches again.
    private readonly Dictionary<BrowsingContext, FragmentTree?> _findSearched = [];
    private (int Matches, int Active)? _publishedFind;

    public void Find(Find find)
    {
        var text = FindInPage.Normalize(find.Text);
        if (text.Length == 0)
        {
            EndFind(keepSelection: false);
            PublishFind(force: true);
            return;
        }

        var same = text == _findText && find.MatchCase == _findMatchCase;
        var previous = _findActive >= 0 ? _findMatches[_findActive] : null;
        _findText = text;
        _findMatchCase = find.MatchCase;
        _findMatches = SearchPage();
        var count = _findMatches.Count;
        var kept = previous is null ? -1 : _findMatches.FindIndex(match => SameMatch(match, previous));
        if (count == 0)
        {
            _findActive = -1;
        }
        else if (find.FindNext && kept >= 0)
        {
            _findActive = (kept + (find.Forward ? 1 : count - 1)) % count;
        }
        else if (kept >= 0 && (same || !find.FindNext))
        {
            // The same search again (or a longer text typed that still matches there) stays on its match.
            _findActive = kept;
        }
        else
        {
            _findActive = previous is null ? (find.Forward ? 0 : count - 1) : NearestMatch(previous, find.Forward);
        }

        ShowFindHighlights();
        if (_findActive >= 0)
        {
            RevealMatch(_findMatches[_findActive]);
        }

        PublishFind(force: true);
    }

    public void StopFind(StopFind stop) => EndFind(stop.KeepSelection);

    private void EndFind(bool keepSelection)
    {
        if (keepSelection && _findActive >= 0 && _findMatches[_findActive] is var (selected, match))
        {
            SelectIn(selected);
            SetSelection(selected, (match.Range.Start, match.Range.End));
        }

        _findText = null;
        _findMatches = [];
        _findActive = -1;
        _findSearched.Clear();
        _publishedFind = null;
        foreach (var context in _top.Descendants())
        {
            if (context.FindHighlights is not null)
            {
                context.FindHighlights = null;
                _needsFrame = true;
            }
        }
    }

    /// <summary>A new document in the top context ends the search: its highlights go away, the host learns of no matches.</summary>
    private void FindDocumentReplaced()
    {
        if (_findText is not null)
        {
            EndFind(keepSelection: false);
            PublishFind(force: true);
        }
    }

    /// <summary>
    /// After a layout: when a context has new fragments the page is searched again, the active match stays where it was
    /// (or moves to the next one), and the host gets the new count if it changed. Nothing scrolls.
    /// </summary>
    private void UpdateFind()
    {
        if (_findText is null)
        {
            return;
        }

        var contexts = _top.Descendants().ToList();
        if (contexts.Count == _findSearched.Count
            && contexts.All(context => _findSearched.TryGetValue(context, out var searched) && searched == context.Fragments))
        {
            return;
        }

        var previous = _findActive >= 0 ? _findMatches[_findActive] : null;
        var matches = SearchPage();
        if (matches.Select(match => (match.Context, match.Match.Range))
            .SequenceEqual(_findMatches.Select(match => (match.Context, match.Match.Range))))
        {
            return;
        }

        _findMatches = matches;
        var kept = previous is null ? -1 : matches.FindIndex(match => SameMatch(match, previous));
        _findActive = matches.Count == 0 ? -1 : kept >= 0 ? kept : previous is null ? 0 : NearestMatch(previous, forward: true);
        ShowFindHighlights();
        PublishFind(force: false);
    }

    private List<PageMatch> SearchPage()
    {
        _findSearched.Clear();
        var matches = new List<PageMatch>();
        foreach (var context in _top.Descendants())
        {
            _findSearched[context] = context.Fragments;
            if (context.Fragments is { } fragments && context.Document is not null)
            {
                matches.AddRange(FindInPage.Search(fragments, _findText!, _findMatchCase).Select(match => new PageMatch(context, match)));
            }
        }

        // The iframes' matches go where their iframe stands in the document around it.
        matches.Sort(Comparer<PageMatch>.Create(CompareDocumentOrder));
        return matches;
    }

    private static bool SameMatch(PageMatch a, PageMatch b) => a.Context == b.Context && a.Match.Range == b.Match.Range;

    // The first match after the start of the old active match (forward) or the last one before it, wrapping around.
    private int NearestMatch(PageMatch previous, bool forward)
    {
        if (forward)
        {
            var next = _findMatches.FindIndex(match => CompareDocumentOrder(match, previous) >= 0);
            return next >= 0 ? next : 0;
        }

        var before = _findMatches.FindLastIndex(match => CompareDocumentOrder(match, previous) <= 0);
        return before >= 0 ? before : _findMatches.Count - 1;
    }

    /// <summary>
    /// Document order across the contexts: below the context both share, a match counts where its own range starts or
    /// where the iframe stands that leads to its context.
    /// </summary>
    private static int CompareDocumentOrder(PageMatch a, PageMatch b)
    {
        var pathA = ContextPath(a.Context);
        var pathB = ContextPath(b.Context);
        var shared = 0;
        while (shared + 1 < pathA.Count && shared + 1 < pathB.Count && pathA[shared + 1] == pathB[shared + 1])
        {
            shared++;
        }

        var positionA = shared + 1 < pathA.Count ? new TextPosition(pathA[shared + 1].Container!, 0) : a.Match.Range.Start;
        var positionB = shared + 1 < pathB.Count ? new TextPosition(pathB[shared + 1].Container!, 0) : b.Match.Range.Start;
        if (positionA.Node == positionB.Node && positionA.Node is Element)
        {
            // One match is in the iframe, the other in the document around it can't be: both lie below the iframe's context.
            return 0;
        }

        return TextRange.Compare(positionA, positionB);
    }

    private static List<BrowsingContext> ContextPath(BrowsingContext context)
    {
        var path = new List<BrowsingContext>();
        for (var current = context; current is not null; current = current.Parent)
        {
            path.Add(current);
        }

        path.Reverse();
        return path;
    }

    private void ShowFindHighlights()
    {
        var active = _findActive >= 0 ? _findMatches[_findActive] : null;
        foreach (var context in _top.Descendants())
        {
            var matches = _findMatches.Where(match => match.Context == context).Select(match => match.Match).ToList();
            context.FindHighlights = matches.Count == 0 ? null
                : FindInPage.Highlights(matches, active?.Context == context ? active.Match : null);
        }

        _needsFrame = true;
    }

    private void PublishFind(bool force)
    {
        var state = (_findMatches.Count, _findActive + 1);
        if (force || state != _publishedFind)
        {
            _publishedFind = state;
            Publish(new FindResult(_id, state.Item1, state.Item2, Final: true));
        }
    }

    /// <summary>Scrolls the match into view in its context, and that context's iframe into view in the contexts around it.</summary>
    private void RevealMatch(PageMatch match)
    {
        if (match.Context.Fragments is not { } fragments)
        {
            return;
        }

        var rects = match.Context.Pipeline.GetSelectionRects(fragments, match.Match.Range);
        if (rects.Count == 0)
        {
            return;
        }

        var left = rects.Min(rect => rect.X);
        var top = rects.Min(rect => rect.Y);
        var right = rects.Max(rect => rect.X + rect.Width);
        var bottom = rects.Max(rect => rect.Y + rect.Height);
        Reveal(match.Context, match.Match.Range.Start.Node, new Rect(left, top, right - left, bottom - top));
    }

    // Reveals a rectangle of the document of a context (CSS px, before any scroll container's offset) around the node:
    // the scroll containers around the node from the inside out, then the viewport, then the iframe in its parent.
    private void Reveal(BrowsingContext context, Node node, Rect rect)
    {
        var chain = context.ScrollContainers.Where(container => !container.InFixed && IsFlatAncestor(container.Element, node)).ToList();

        // A container's origin is moved by the offsets of the containers around it: without them, where it was laid out.
        var origins = new Point[chain.Count];
        var outer = default(Point);
        for (var i = 0; i < chain.Count; i++)
        {
            origins[i] = new Point(chain[i].Origin.X + outer.X, chain[i].Origin.Y + outer.Y);
            var offset = context.ElementScroll.GetValueOrDefault(chain[i].Element);
            outer = new Point(outer.X + offset.X, outer.Y + offset.Y);
        }

        var inner = default(Point);
        for (var i = chain.Count - 1; i >= 0; i--)
        {
            var container = chain[i];
            var box = container.Fragment;
            var offset = context.ElementScroll.GetValueOrDefault(container.Element);
            var x = rect.X - inner.X - origins[i].X - box.Border.Left;
            var y = rect.Y - inner.Y - origins[i].Y - box.Border.Top;
            var width = box.Size.Width - box.Border.Left - box.Border.Right;
            var height = box.Size.Height - box.Border.Top - box.Border.Bottom;
            var wanted = container.Clamp(new Point(RevealAxis(offset.X, width, x, rect.Width), RevealAxis(offset.Y, height, y, rect.Height)));
            if (wanted != offset)
            {
                if (wanted == default)
                {
                    context.ElementScroll.Remove(container.Element);
                }
                else
                {
                    context.ElementScroll[container.Element] = wanted;
                }

                RequestFrame();
            }

            inner = new Point(inner.X + wanted.X, inner.Y + wanted.Y);
        }

        var shown = new Rect(rect.X - inner.X, rect.Y - inner.Y, rect.Width, rect.Height);
        var scroll = context.Scroll;
        context.ScrollTo(new Point(RevealAxis(scroll.X, context.Viewport.Width, shown.X, shown.Width),
            RevealAxis(scroll.Y, context.Viewport.Height, shown.Y, shown.Height)));

        if (context.Parent is { } parent && context.Container is { } iframe && parent.Fragments is { } outerFragments
            && FrameRect(outerFragments, iframe) is { } frame)
        {
            var scrolled = context.Scroll;
            Reveal(parent, iframe, new Rect(frame.X + shown.X - scrolled.X, frame.Y + shown.Y - scrolled.Y, shown.Width, shown.Height));
        }
    }

    // The scroll offset along one axis that shows a span: unchanged when it is in view, else the span centred.
    private static float RevealAxis(float offset, float size, float position, float extent) =>
        position >= offset && position + extent <= offset + size ? offset : position + extent / 2 - size / 2;

    private static bool IsFlatAncestor(Element ancestor, Node node)
    {
        for (var current = node.FlatTreeParent; current is not null; current = current.FlatTreeParent)
        {
            if (current == ancestor)
            {
                return true;
            }
        }

        return false;
    }
}
