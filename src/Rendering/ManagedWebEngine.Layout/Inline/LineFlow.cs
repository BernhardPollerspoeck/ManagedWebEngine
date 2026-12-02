using ManagedWebEngine.Css;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Layout.Inline.InlineFormattingContext;

namespace ManagedWebEngine.Layout.Inline;

/// <summary>
/// Places the line boxes of one inline formatting context one below the other while the lines are broken, next to the
/// floats of the block formatting context (CSS 2.2 §9.5): each line gets the band the floats leave free at its position, a
/// line whose first content does not fit moves down until it fits, and floats met in the content are placed on the current
/// line when they fit beside its content, else below it (§9.5.1).
/// </summary>
internal sealed class LineFlow
{
    private const float Epsilon = 0.01f;

    private readonly Box _container;
    private readonly ILayoutContext _context;
    private readonly float _contentLeft;
    private readonly float _contentTop;
    private readonly float _contentWidth;
    private readonly float? _definiteHeight;
    private readonly Dictionary<InlineItem, (LayoutResult Result, Edges Margin)> _atomics;
    private readonly float _strut;
    private readonly List<InlineItem> _queuedFloats = [];
    private (float Left, float Right) _band;

    public LineFlow(Box container, ILayoutContext context, float contentLeft, float contentTop, float contentWidth, float? definiteHeight,
        Dictionary<InlineItem, (LayoutResult Result, Edges Margin)> atomics, ExclusionSpace exclusions)
    {
        _container = container;
        _context = context;
        _contentLeft = contentLeft;
        _contentTop = contentTop;
        _contentWidth = contentWidth;
        _definiteHeight = definiteHeight;
        _atomics = atomics;
        Exclusions = exclusions;
        _strut = LayoutHelpers.LineHeightOf(container.Style, LayoutHelpers.MetricsOf(container.Style, context.Fonts));
        UpdateBand();
    }

    /// <summary>The floats, in the frame of the container's content box.</summary>
    public ExclusionSpace Exclusions { get; private set; }

    /// <summary>The line fragments and float fragments, in order, relative to the container's border box.</summary>
    public List<Fragment> Fragments { get; } = [];

    /// <summary>The top of the next line, relative to the content box.</summary>
    public float Y { get; private set; }

    /// <summary>The top of each finished line in order, relative to the content box (also of lines dropped as empty).</summary>
    public List<float> LineTops { get; } = [];

    public float? FirstBaseline { get; private set; }

    public float? LastBaseline { get; private set; }

    /// <summary>The width of the current line box.</summary>
    public float Available => Math.Max(0, _band.Right - _band.Left);

    /// <summary>The current line holds nothing yet and its first content of this width does not fit: moves the line down to where it fits.</summary>
    public void FitDown(float width)
    {
        while (width > Available + Epsilon && Available < _contentWidth - Epsilon && Exclusions.NextBottomBelow(Y) is { } next)
        {
            Y = next;
            UpdateBand();
        }
    }

    /// <summary>A float in the content; <paramref name="used"/> is the width of the content on the current line so far.</summary>
    public void Float(InlineItem item, float used, bool lineHasContent)
    {
        var size = MarginSize(item);
        if (!lineHasContent || used + size.Width <= Available + Epsilon)
        {
            Place(item, Y);
            UpdateBand();
        }
        else
        {
            _queuedFloats.Add(item);
        }
    }

    /// <summary>A finished line: builds its fragment in the current band, moves below it and places the floats that waited for it.</summary>
    public void LineFinished(LineData line, bool isLast)
    {
        LineTops.Add(Y);
        if (line.IsVisible)
        {
            var builder = new LineBuilder(_container, _context, _contentWidth, _definiteHeight, _atomics);
            var top = _contentTop + Y;
            var fragment = builder.Build(line, isLast, new Point(_contentLeft + _band.Left, top), Available);
            Fragments.Add(fragment);
            FirstBaseline ??= top + fragment.Baseline;
            LastBaseline = top + fragment.Baseline;
            Y += fragment.Size.Height;
        }

        PlaceQueued();
        UpdateBand();
    }

    /// <summary>Places the floats still waiting after the last line.</summary>
    public void PlaceQueued()
    {
        foreach (var item in _queuedFloats)
        {
            Place(item, Y);
        }

        _queuedFloats.Clear();
    }

    private void UpdateBand() => _band = Exclusions.Band(Y, _strut, 0, _contentWidth);

    private Size MarginSize(InlineItem item)
    {
        var (result, margin) = Layout(item);
        return new Size(result.Fragment.Size.Width + margin.Left + margin.Right, result.Fragment.Size.Height + margin.Top + margin.Bottom);
    }

    private void Place(InlineItem item, float minTop)
    {
        var (result, margin) = Layout(item);
        var style = item.Box.Style;
        if (style.Clear != Clear.None && Exclusions.ClearanceEdge(style.Clear) is { } edge)
        {
            minTop = Math.Max(minTop, edge);
        }

        var rect = Exclusions.PlaceFloat(MarginSize(item), style.Float, minTop, 0, _contentWidth);
        Exclusions = Exclusions.Add(new Exclusion(rect, style.Float));
        var relative = LayoutHelpers.RelativeOffset(style, _contentWidth, _definiteHeight);
        Fragments.Add(LayoutHelpers.MoveTo(result.Fragment,
            new Point(_contentLeft + rect.X + margin.Left + relative.X, _contentTop + rect.Y + margin.Top + relative.Y)));
    }

    // A float is laid out once, shrink-to-fit against the content width (CSS 2.2 §10.3.5).
    private (LayoutResult Result, Edges Margin) Layout(InlineItem item)
    {
        if (_atomics.TryGetValue(item, out var laidOut))
        {
            return laidOut;
        }

        var edges = BoxModel.ResolveEdges(item.Box.Style, _contentWidth);
        var available = Math.Max(0, _contentWidth - edges.Margin.Left - edges.Margin.Right);
        var result = _context.LayoutChild(item.Box, new ConstraintSpace(available, null, _contentWidth, _definiteHeight));
        _atomics[item] = (result, edges.Margin);
        return _atomics[item];
    }
}
