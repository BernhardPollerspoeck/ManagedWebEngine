using ManagedWebEngine.Css;

namespace ManagedWebEngine.Layout.Grid;

/// <summary>
/// The tracks of one axis and the track sizing algorithm (CSS Grid Layout 1, §12.3 to §12.8): initialize, resolve the
/// intrinsic track sizes from the items' contributions (single spans, then growing spans, then items that cross flexible
/// tracks), maximize, expand the flexible tracks (find the size of an fr) and stretch the auto tracks; then the positions
/// with the gutters and the content distribution (§10.5). Collapsed (empty auto-fit) tracks are 0 and lose their gutters.
/// </summary>
internal sealed class Tracks
{
    private readonly GridBreadth[] _min;
    private readonly GridBreadth[] _max;
    private readonly bool[] _collapsed;
    private readonly float _gap;
    private readonly float? _basis;
    private readonly float[] _base;
    private readonly float[] _limit;
    private float[]? _start;
    private float[]? _end;

    /// <param name="percentageBasis">The content-box size percentages resolve against; null makes them auto.</param>
    public Tracks(GridTrackSize[] functions, bool[] collapsed, float gap, float? percentageBasis)
    {
        var n = functions.Length;
        _min = new GridBreadth[n];
        _max = new GridBreadth[n];
        _collapsed = collapsed;
        _gap = gap;
        _basis = percentageBasis;
        _base = new float[n];
        _limit = new float[n];
        for (var i = 0; i < n; i++)
        {
            var zero = new GridBreadth(GridBreadthKind.Length, 0);
            _min[i] = collapsed[i] ? zero : Resolvable(functions[i].Min);
            _max[i] = collapsed[i] ? zero : Resolvable(functions[i].Max);
        }
    }

    /// <summary>The sum of the track sizes and the gutters between them.</summary>
    public float Total
    {
        get
        {
            var visible = _base.Where((_, i) => !_collapsed[i]).ToList();
            return visible.Sum() + _gap * Math.Max(0, visible.Count - 1);
        }
    }

    /// <summary>
    /// Sizes the tracks. Available is the definite content size, or null: then the tracks are sized under a max-content
    /// constraint (maxContent) or a min-content constraint. stretchAuto: justify/align-content is normal or stretch.
    /// </summary>
    public void Size((int Start, int End)[] areas, IntrinsicSizes[] contributions, float? available, bool stretchAuto, bool maxContent = true)
    {
        var n = _base.Length;

        // §12.4: initialize.
        for (var i = 0; i < n; i++)
        {
            _base[i] = Fixed(_min[i]) ?? 0;
            _limit[i] = Fixed(_max[i]) ?? float.PositiveInfinity;
            _limit[i] = Math.Max(_limit[i], _base[i]);
        }

        // §12.5: resolve the intrinsic track sizes. Items spanning one track first, then by growing span count.
        var order = Enumerable.Range(0, areas.Length).Where(i => !CrossesFlex(areas[i])).OrderBy(i => areas[i].End - areas[i].Start);
        foreach (var i in order)
        {
            var (start, end) = areas[i];
            var minContent = contributions[i].MinContent;
            var maxContentContribution = contributions[i].MaxContent;
            var autoMinimum = available is null && maxContent ? maxContentContribution : minContent;
            if (end - start == 1)
            {
                var t = start;
                _base[t] = _min[t].Kind switch
                {
                    GridBreadthKind.MinContent => Math.Max(_base[t], minContent),
                    GridBreadthKind.MaxContent => Math.Max(_base[t], maxContentContribution),
                    GridBreadthKind.Auto => Math.Max(_base[t], autoMinimum),
                    _ => _base[t],
                };
                if (_max[t].Kind is GridBreadthKind.MinContent or GridBreadthKind.MaxContent or GridBreadthKind.Auto)
                {
                    var contribution = _max[t].Kind == GridBreadthKind.MinContent ? minContent : maxContentContribution;
                    _limit[t] = float.IsPositiveInfinity(_limit[t]) ? contribution : Math.Max(_limit[t], contribution);
                }

                _limit[t] = Math.Max(_limit[t], _base[t]);
                continue;
            }

            // §12.5.1: distribute the extra space of a spanning item.
            var spanned = Enumerable.Range(start, end - start).Where(t => !_collapsed[t]).ToList();
            var gaps = _gap * Math.Max(0, spanned.Count - 1);
            var intrinsicMin = spanned.Where(t => _min[t].Kind is GridBreadthKind.Auto or GridBreadthKind.MinContent or GridBreadthKind.MaxContent).ToList();
            DistributeToBase(intrinsicMin, autoMinimum - spanned.Sum(t => _base[t]) - gaps);
            var maxContentMin = spanned.Where(t => _min[t].Kind == GridBreadthKind.MaxContent).ToList();
            DistributeToBase(maxContentMin, maxContentContribution - spanned.Sum(t => _base[t]) - gaps);
            var intrinsicMax = spanned.Where(t => _max[t].Kind is GridBreadthKind.Auto or GridBreadthKind.MinContent or GridBreadthKind.MaxContent).ToList();
            var current = spanned.Sum(t => float.IsPositiveInfinity(_limit[t]) ? _base[t] : _limit[t]);
            var extra = maxContentContribution - current - gaps;
            foreach (var t in intrinsicMax)
            {
                var from = float.IsPositiveInfinity(_limit[t]) ? _base[t] : _limit[t];
                _limit[t] = from + Math.Max(0, extra) / intrinsicMax.Count;
            }
        }

        // §12.5 step 4: items crossing flexible tracks grow the flexible tracks' base sizes by their flex factors.
        foreach (var i in Enumerable.Range(0, areas.Length).Where(i => CrossesFlex(areas[i])).OrderBy(i => areas[i].End - areas[i].Start))
        {
            var spanned = Enumerable.Range(areas[i].Start, areas[i].End - areas[i].Start).Where(t => !_collapsed[t]).ToList();
            var flexible = spanned.Where(t => _max[t].Kind == GridBreadthKind.Flex).ToList();
            var extra = contributions[i].MinContent - spanned.Sum(t => _base[t]) - _gap * Math.Max(0, spanned.Count - 1);
            if (extra <= 0)
            {
                continue;
            }

            var factors = flexible.Sum(t => _max[t].Value);
            foreach (var t in flexible)
            {
                _base[t] += factors > 0 ? extra * _max[t].Value / factors : extra / flexible.Count;
                _limit[t] = Math.Max(_limit[t], _base[t]);
            }
        }

        for (var i = 0; i < n; i++)
        {
            if (float.IsPositiveInfinity(_limit[i]))
            {
                _limit[i] = _base[i];
            }
        }

        // §12.6: maximize the tracks.
        if (available is { } space)
        {
            DistributeToLimits(space - Total);
        }
        else if (maxContent)
        {
            for (var i = 0; i < n; i++)
            {
                _base[i] = _limit[i];
            }
        }

        // §12.7: expand the flexible tracks.
        if (available is { } definite)
        {
            ExpandFlexible(FrSize(Enumerable.Range(0, n).ToList(), definite));
        }
        else if (maxContent && Enumerable.Range(0, n).Any(t => _max[t].Kind == GridBreadthKind.Flex))
        {
            var fr = 0f;
            for (var t = 0; t < n; t++)
            {
                if (_max[t].Kind == GridBreadthKind.Flex)
                {
                    fr = Math.Max(fr, _max[t].Value > 1 ? _base[t] / _max[t].Value : _base[t]);
                }
            }

            for (var i = 0; i < areas.Length; i++)
            {
                if (CrossesFlex(areas[i]))
                {
                    var spanned = Enumerable.Range(areas[i].Start, areas[i].End - areas[i].Start).Where(t => !_collapsed[t]).ToList();
                    fr = Math.Max(fr, FrSize(spanned, contributions[i].MaxContent));
                }
            }

            ExpandFlexible(fr);
        }

        // §12.8: stretch the auto tracks.
        if (stretchAuto && available is { } stretchSpace)
        {
            StretchAuto(stretchSpace);
        }
    }

    /// <summary>§12.8: the free space goes equally to the tracks with an auto max sizing function.</summary>
    public void StretchAuto(float available)
    {
        var free = available - Total;
        var auto = Enumerable.Range(0, _base.Length).Where(t => !_collapsed[t] && _max[t].Kind == GridBreadthKind.Auto).ToList();
        if (free <= 0 || auto.Count == 0)
        {
            return;
        }

        foreach (var t in auto)
        {
            _base[t] += free / auto.Count;
        }
    }

    /// <summary>The track positions in the content box, with the free space distributed (§10.5).</summary>
    public void Position(float available, Distribution distribution)
    {
        var n = _base.Length;
        var visible = Enumerable.Range(0, n).Count(t => !_collapsed[t]);
        var free = available - Total;
        var (offset, between) = distribution switch
        {
            Distribution.End => (free, 0f),
            Distribution.Center => (free / 2, 0f),
            Distribution.Between when free > 0 && visible > 1 => (0f, free / (visible - 1)),
            Distribution.Around when free > 0 && visible > 0 => (free / visible / 2, free / visible),
            Distribution.Evenly when free > 0 => (free / (visible + 1), free / (visible + 1)),
            _ => (0f, 0f),
        };

        _start = new float[n];
        _end = new float[n];
        var position = offset;
        var first = true;
        for (var t = 0; t < n; t++)
        {
            if (_collapsed[t])
            {
                _start[t] = _end[t] = position;
                continue;
            }

            if (!first)
            {
                position += _gap + between;
            }

            _start[t] = position;
            position += _base[t];
            _end[t] = position;
            first = false;
        }
    }

    /// <summary>The start of a track; only after <see cref="Position"/>.</summary>
    public float Start(int track) => _start![track];

    /// <summary>The size of a grid area from its first track to the track after its last, with the gutters inside.</summary>
    public float AreaSize((int Start, int End) area)
    {
        if (_start is not null && _end is not null)
        {
            return _end[area.End - 1] - _start[area.Start];
        }

        var spanned = Enumerable.Range(area.Start, area.End - area.Start).Where(t => !_collapsed[t]).ToList();
        return spanned.Sum(t => _base[t]) + _gap * Math.Max(0, spanned.Count - 1);
    }

    private GridBreadth Resolvable(GridBreadth breadth) =>
        breadth.Kind == GridBreadthKind.Percentage && _basis is null ? GridBreadth.Auto : breadth;

    private float? Fixed(GridBreadth breadth) => breadth.Kind switch
    {
        GridBreadthKind.Length => breadth.Value,
        GridBreadthKind.Percentage => breadth.Value / 100f * _basis!.Value,
        _ => null,
    };

    private bool CrossesFlex((int Start, int End) area)
    {
        for (var t = area.Start; t < area.End; t++)
        {
            if (_max[t].Kind == GridBreadthKind.Flex)
            {
                return true;
            }
        }

        return false;
    }

    // Equal shares up to the growth limits; what is left goes to the tracks with an intrinsic max sizing function (else all).
    private void DistributeToBase(List<int> tracks, float extra)
    {
        if (extra <= 0 || tracks.Count == 0)
        {
            return;
        }

        extra = GrowUpToLimits(tracks, extra);
        if (extra > 0.001f)
        {
            var unlimited = tracks.Where(t => _max[t].Kind is GridBreadthKind.Auto or GridBreadthKind.MaxContent).ToList();
            var targets = unlimited.Count > 0 ? unlimited : tracks;
            foreach (var t in targets)
            {
                _base[t] += extra / targets.Count;
            }
        }

        foreach (var t in tracks)
        {
            _limit[t] = Math.Max(_limit[t], _base[t]);
        }
    }

    // §12.6: the free space to all tracks equally, each up to its growth limit.
    private void DistributeToLimits(float free)
    {
        if (free > 0)
        {
            GrowUpToLimits([.. Enumerable.Range(0, _base.Length).Where(t => !_collapsed[t])], free);
        }
    }

    private float GrowUpToLimits(List<int> tracks, float extra)
    {
        while (extra > 0.001f)
        {
            var growable = tracks.Where(t => _base[t] < _limit[t] - 0.001f).ToList();
            if (growable.Count == 0)
            {
                break;
            }

            var share = extra / growable.Count;
            foreach (var t in growable)
            {
                var grow = Math.Min(share, _limit[t] - _base[t]);
                _base[t] += grow;
                extra -= grow;
            }
        }

        return extra;
    }

    // §12.7.1: the size of an fr for the given tracks filling the space; flexible tracks whose base size is larger than
    // their share are treated as inflexible.
    private float FrSize(List<int> tracks, float space)
    {
        var visible = tracks.Where(t => !_collapsed[t]).ToList();
        var inflexible = new HashSet<int>(visible.Where(t => _max[t].Kind != GridBreadthKind.Flex));
        while (true)
        {
            var leftover = space - _gap * Math.Max(0, visible.Count - 1) - inflexible.Sum(t => _base[t]);
            var flexible = visible.Where(t => !inflexible.Contains(t)).ToList();
            if (flexible.Count == 0)
            {
                return 0;
            }

            var factors = Math.Max(1, flexible.Sum(t => _max[t].Value));
            var fr = Math.Max(0, leftover / factors);
            var tooSmall = flexible.Where(t => fr * _max[t].Value < _base[t]).ToList();
            if (tooSmall.Count == 0)
            {
                return fr;
            }

            inflexible.UnionWith(tooSmall);
        }
    }

    private void ExpandFlexible(float fr)
    {
        for (var t = 0; t < _base.Length; t++)
        {
            if (!_collapsed[t] && _max[t].Kind == GridBreadthKind.Flex)
            {
                _base[t] = Math.Max(_base[t], fr * _max[t].Value);
            }
        }
    }
}
