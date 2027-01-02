using System.Runtime.CompilerServices;
using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Layout.Positioned;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Layout.Paint;

/// <summary>
/// What moves when a display list built with scroll layers (#1343) scrolls: the shifts the paint phase took out of the
/// painted positions, and the layers of the list that draw each shift's content. A shift is a translation of the content
/// inside it: the page scroll (the root scroll layer), the counter-shift of a fixed box, the scroll offset of a scroll
/// container, the sticky offset of a sticky box and the travel of a scrollbar thumb. The list's items are painted with every
/// shift at zero; <see cref="Apply"/> sets each layer's <see cref="CompositorLayer.ScrollOffset"/> from a scroll position.
/// </summary>
internal sealed class ScrollPlan
{
    /// <summary>The key of the page scroll: the root scroll layer's content moves back by the scroll position.</summary>
    public const int Page = 0;

    /// <summary>The key of the fixed boxes' shift: they move forward by the scroll position, so they stay in the viewport.</summary>
    public const int Fixed = 1;

    // The plan of each list the paint phase returned, so UpdateScroll finds it again; the list itself stays plain data.
    private static readonly ConditionalWeakTable<DisplayList, ScrollPlan> Plans = new();

    private readonly List<Shift> _shifts = [new PageShift(), new FixedShift()];
    private readonly Dictionary<Node, int> _containers = [];
    private readonly Dictionary<BoxFragment, int> _anonymousContainers = new(ReferenceEqualityComparer.Instance);

    /// <summary>The shift each scroll layer of the list draws.</summary>
    public Dictionary<LayerId, int> Layers { get; } = [];

    /// <summary>
    /// False when the paint met something whose pixels depend on the scroll in a way no shift expresses (a fixed box inside
    /// a scroll container, a float or an outline inside a scroll container, background-attachment: fixed, a 3D rendering
    /// context): the list cannot be updated, so it is painted without scroll layers.
    /// </summary>
    public bool Supported { get; private set; } = true;

    public void Unsupported() => Supported = false;

    // The scroll containers with a line cut by text-overflow: ellipsis (#1607): the cut follows their scroll position.
    private readonly HashSet<Node> _ellipsisContainers = [];

    /// <summary>Notes that <paramref name="container"/> has a line cut by text-overflow: ellipsis.</summary>
    public void Ellipsis(Node container) => _ellipsisContainers.Add(container);

    /// <summary>
    /// True when one of the containers with a cut line is scrolled sideways in <paramref name="offsets"/>: its line is cut at
    /// the end of its visible part, which no shift expresses, so that frame is painted without scroll layers.
    /// </summary>
    public bool ScrollsAnEllipsis(IReadOnlyDictionary<Node, Point>? offsets) =>
        offsets is not null && _ellipsisContainers.Any(node => offsets.TryGetValue(node, out var offset) && offset.X != 0);

    /// <summary>The shift of the scroll container <paramref name="box"/>'s content.</summary>
    public int Container(BoxFragment box)
    {
        if (box.Node is { } node)
        {
            if (!_containers.TryGetValue(node, out var key))
            {
                key = Add(new ContainerShift(node));
                _containers[node] = key;
            }

            return key;
        }

        if (!_anonymousContainers.TryGetValue(box, out var anonymous))
        {
            anonymous = Add(new ContainerShift(null));
            _anonymousContainers[box] = anonymous;
        }

        return anonymous;
    }

    /// <summary>The shift of a scrollbar thumb of <paramref name="box"/> (vertical or horizontal), painted at offset 0.</summary>
    public int Thumb(BoxFragment box, bool vertical) => Add(new ThumbShift(box, vertical));

    /// <summary>
    /// The shift of a sticky box: its border box, the content box of its containing block and its scrollport as painted (with
    /// every shift at zero), each with the shifts that move it.
    /// </summary>
    public int Sticky(ComputedStyle style, Rect borderBox, Rect containingBlock, Rect scrollport, int[] boxChain, int[] blockChain,
        int[] viewChain) => Add(new StickyShift(style, borderBox, containingBlock, scrollport, boxChain, blockChain, viewChain));

    private int Add(Shift shift)
    {
        _shifts.Add(shift);
        return _shifts.Count - 1;
    }

    /// <summary>
    /// The steps of a fixed box whose content goes back to viewport space, given the shifts <paramref name="chain"/> of its
    /// stacking context and <paramref name="steps"/> inside it; marks the plan unsupported where a scroll container or a
    /// sticky box would move it too.
    /// </summary>
    public List<object> FixedSteps(int[] chain, List<object> steps)
    {
        var full = Chain(chain, steps);
        if (full.Length == 1 && full[0] == Page)
        {
            return [Fixed];
        }

        if (full.Length == 2 && full[0] == Page && full[1] == Fixed)
        {
            return chain.Length == 2 ? [] : [Fixed];
        }

        Unsupported();
        return [];
    }

    /// <summary>The shifts of <paramref name="chain"/> followed by the shifts among <paramref name="steps"/>.</summary>
    public static int[] Chain(int[] chain, List<object> steps)
    {
        var result = new List<int>(chain.Length + steps.Count);
        result.AddRange(chain);
        foreach (var step in steps)
        {
            if (step is int key)
            {
                result.Add(key);
            }
        }

        return [.. result];
    }

    /// <summary><paramref name="list"/> with the offsets of its scroll layers for the page scroll and scroll offsets given.</summary>
    public DisplayList Apply(DisplayList list, Point scroll, IReadOnlyDictionary<Node, Point>? offsets)
    {
        var translations = Translations(scroll, offsets);
        var layers = new CompositorLayer[list.Layers.Count];
        for (var i = 0; i < layers.Length; i++)
        {
            var layer = list.Layers[i];
            layers[i] = Layers.TryGetValue(layer.Id, out var key)
                ? layer with { ScrollOffset = new Point(0 - translations[key].X, 0 - translations[key].Y) }
                : layer;
        }

        var updated = list with { Layers = layers };
        Plans.AddOrUpdate(updated, this);
        return updated;
    }

    /// <summary>The plan of a list <see cref="Apply"/> returned (or a list derived from it with <see cref="Keep"/>).</summary>
    public static ScrollPlan? Of(DisplayList list) => Plans.TryGetValue(list, out var plan) ? plan : null;

    /// <summary>Gives <paramref name="derived"/> (the same items and scroll layers) the plan of <paramref name="list"/>.</summary>
    public static DisplayList Keep(DisplayList list, DisplayList derived)
    {
        if (Of(list) is { } plan)
        {
            Plans.AddOrUpdate(derived, plan);
        }

        return derived;
    }

    // The translation of every shift: the content inside it moves by it. Stickies come after the shifts they sit in.
    private Point[] Translations(Point scroll, IReadOnlyDictionary<Node, Point>? offsets)
    {
        var result = new Point[_shifts.Count];
        for (var key = 0; key < _shifts.Count; key++)
        {
            result[key] = _shifts[key] switch
            {
                PageShift => new Point(-scroll.X, -scroll.Y),
                FixedShift => scroll,
                ContainerShift { Node: { } node } when offsets is not null && offsets.TryGetValue(node, out var offset) =>
                    new Point(-offset.X, -offset.Y),
                ThumbShift thumb => ThumbTravel(thumb, offsets),
                StickyShift sticky => StickyPosition.Offset(sticky.Style, Moved(sticky.BorderBox, sticky.BoxChain, result),
                    Moved(sticky.ContainingBlock, sticky.BlockChain, result), Moved(sticky.Scrollport, sticky.ViewChain, result)),
                _ => default,
            };
        }

        return result;
    }

    private static Point ThumbTravel(ThumbShift thumb, IReadOnlyDictionary<Node, Point>? offsets)
    {
        var offset = thumb.Box.Node is { } node && offsets is not null && offsets.TryGetValue(node, out var o) ? o : default;
        if (thumb.Vertical)
        {
            return Scrollbars.VerticalThumb(thumb.Box, offset.Y) is { } at && Scrollbars.VerticalThumb(thumb.Box, 0) is { } start
                ? new Point(0, at.Y - start.Y)
                : default;
        }

        return Scrollbars.HorizontalThumb(thumb.Box, offset.X) is { } x && Scrollbars.HorizontalThumb(thumb.Box, 0) is { } first
            ? new Point(x.X - first.X, 0)
            : default;
    }

    // A rectangle painted with every shift at zero, where the shifts of its chain put it.
    private static Rect Moved(Rect rect, int[] chain, Point[] translations)
    {
        float x = rect.X, y = rect.Y;
        foreach (var key in chain)
        {
            x += translations[key].X;
            y += translations[key].Y;
        }

        return new Rect(x, y, rect.Width, rect.Height);
    }

    private abstract record Shift;

    private sealed record PageShift : Shift;

    private sealed record FixedShift : Shift;

    private sealed record ContainerShift(Node? Node) : Shift;

    private sealed record ThumbShift(BoxFragment Box, bool Vertical) : Shift;

    private sealed record StickyShift(ComputedStyle Style, Rect BorderBox, Rect ContainingBlock, Rect Scrollport, int[] BoxChain,
        int[] BlockChain, int[] ViewChain) : Shift;
}
