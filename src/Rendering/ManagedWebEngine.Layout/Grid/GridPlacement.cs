using ManagedWebEngine.Css;

namespace ManagedWebEngine.Layout.Grid;

/// <summary>
/// The grid of a grid container (CSS Grid Layout 1, §7 and §8): the explicit tracks from grid-template-* (repeat() expanded,
/// auto-fill and auto-fit counted against the available space), the line names, the placement of every item by its
/// grid-row/column lines and the auto-placement algorithm, and the implicit tracks from grid-auto-rows/columns.
/// Axis 0 is the columns, axis 1 the rows. Line and track indices are 0-based from the start of the whole grid.
/// </summary>
internal sealed class GridPlacement
{
    private GridPlacement(GridTrackSize[][] tracks, bool[][] collapsed, (int Start, int End)[][] areas)
    {
        Tracks = tracks;
        Collapsed = collapsed;
        Areas = areas;
    }

    /// <summary>The track sizing functions per axis.</summary>
    public GridTrackSize[][] Tracks { get; }

    /// <summary>Per axis: the empty auto-fit tracks, which collapse to 0 with their gutters.</summary>
    public bool[][] Collapsed { get; }

    /// <summary>Per axis, per item (in the order given): the first track and the track after the last.</summary>
    public (int Start, int End)[][] Areas { get; }

    /// <summary>Places the items in the grid of the container's style; spaces are the content-box sizes, null if indefinite.</summary>
    public static GridPlacement Place(ComputedStyle style, IReadOnlyList<Box> items, float? columnSpace, float? rowSpace,
        float columnGap, float rowGap)
    {
        var areas = style.GridTemplateAreas;
        Axis[] axes =
        [
            Axis.Build(style.GridTemplateColumns, style.GridAutoColumns, areas?.Columns ?? 0,
                areas?.Areas.Select(a => (a.Name, a.ColumnStart, a.ColumnEnd)), columnSpace, columnGap),
            Axis.Build(style.GridTemplateRows, style.GridAutoRows, areas?.Rows ?? 0,
                areas?.Areas.Select(a => (a.Name, a.RowStart, a.RowEnd)), rowSpace, rowGap),
        ];

        // §8.3: the lines of every item, relative to the explicit grid (line 1 is index 0); null for an auto position.
        var count = items.Count;
        var placed = new (int Start, int End)?[2][];
        var spans = new int[2][];
        for (var a = 0; a < 2; a++)
        {
            placed[a] = new (int, int)?[count];
            spans[a] = new int[count];
            for (var i = 0; i < count; i++)
            {
                var s = items[i].Style;
                var (start, end) = a == 0 ? (s.GridColumnStart, s.GridColumnEnd) : (s.GridRowStart, s.GridRowEnd);
                (placed[a][i], spans[a][i]) = axes[a].Resolve(start, end);
            }
        }

        // §8.5: auto-placement along the minor axis (columns for grid-auto-flow: row), adding tracks in the major axis.
        var flow = style.GridAutoFlow;
        var dense = flow is GridAutoFlow.RowDense or GridAutoFlow.ColumnDense;
        var minor = flow is GridAutoFlow.Row or GridAutoFlow.RowDense ? 0 : 1;
        var major = 1 - minor;

        // The minor axis does not grow during auto-placement: it spans the explicit tracks, the definite positions and the
        // largest span of an auto-positioned item.
        var minorStart = 0;
        var minorEnd = axes[minor].ExplicitCount;
        for (var i = 0; i < count; i++)
        {
            if (placed[minor][i] is { } p)
            {
                minorStart = Math.Min(minorStart, p.Start);
                minorEnd = Math.Max(minorEnd, p.End);
            }
        }

        for (var i = 0; i < count; i++)
        {
            if (placed[minor][i] is null)
            {
                minorEnd = Math.Max(minorEnd, minorStart + spans[minor][i]);
            }
        }

        var occupied = new HashSet<(int Major, int Minor)>();
        void Occupy((int Start, int End) majorArea, (int Start, int End) minorArea)
        {
            for (var m = majorArea.Start; m < majorArea.End; m++)
            {
                for (var n = minorArea.Start; n < minorArea.End; n++)
                {
                    occupied.Add((m, n));
                }
            }
        }

        bool Free(int majorAt, int majorSpan, int minorAt, int minorSpan)
        {
            for (var m = majorAt; m < majorAt + majorSpan; m++)
            {
                for (var n = minorAt; n < minorAt + minorSpan; n++)
                {
                    if (occupied.Contains((m, n)))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        // Step 1: the items with a definite position in both axes.
        var majorStart = 0;
        for (var i = 0; i < count; i++)
        {
            if (placed[major][i] is { } m)
            {
                majorStart = Math.Min(majorStart, m.Start);
            }

            if (placed[major][i] is { } pm && placed[minor][i] is { } pn)
            {
                Occupy(pm, pn);
            }
        }

        // Step 2: the items locked to a major track (definite major position, auto minor position).
        var lockedCursor = new Dictionary<int, int>();
        for (var i = 0; i < count; i++)
        {
            if (placed[major][i] is not { } pm || placed[minor][i] is not null)
            {
                continue;
            }

            var span = spans[minor][i];
            var at = dense ? minorStart : lockedCursor.GetValueOrDefault(pm.Start, minorStart);
            while (!Free(pm.Start, pm.End - pm.Start, at, span))
            {
                at++;
            }

            placed[minor][i] = (at, at + span);
            minorEnd = Math.Max(minorEnd, at + span);
            lockedCursor[pm.Start] = at + span;
            Occupy(pm, placed[minor][i]!.Value);
        }

        // Steps 3 and 4: the remaining items with the auto-placement cursor.
        var cursorMajor = majorStart;
        var cursorMinor = minorStart;
        for (var i = 0; i < count; i++)
        {
            if (placed[major][i] is not null)
            {
                continue;
            }

            var majorSpan = spans[major][i];
            if (dense)
            {
                cursorMajor = majorStart;
                cursorMinor = minorStart;
            }

            if (placed[minor][i] is { } pn)
            {
                if (!dense && pn.Start < cursorMinor)
                {
                    cursorMajor++;
                }

                while (!Free(cursorMajor, majorSpan, pn.Start, pn.End - pn.Start))
                {
                    cursorMajor++;
                }

                cursorMinor = pn.Start;
            }
            else
            {
                var minorSpan = spans[minor][i];
                while (true)
                {
                    if (cursorMinor + minorSpan > minorEnd)
                    {
                        cursorMajor++;
                        cursorMinor = minorStart;
                        continue;
                    }

                    if (Free(cursorMajor, majorSpan, cursorMinor, minorSpan))
                    {
                        break;
                    }

                    cursorMinor++;
                }

                placed[minor][i] = (cursorMinor, cursorMinor + minorSpan);
            }

            placed[major][i] = (cursorMajor, cursorMajor + majorSpan);
            Occupy(placed[major][i]!.Value, placed[minor][i]!.Value);
            if (placed[minor][i]!.Value.End > cursorMinor)
            {
                cursorMinor = placed[minor][i]!.Value.End;
            }
        }

        // The implicit grid: from the smallest to the largest line used, explicit tracks in between.
        var tracks = new GridTrackSize[2][];
        var collapsed = new bool[2][];
        var result = new (int Start, int End)[2][];
        for (var a = 0; a < 2; a++)
        {
            var first = 0;
            var last = axes[a].ExplicitCount;
            for (var i = 0; i < count; i++)
            {
                first = Math.Min(first, placed[a][i]!.Value.Start);
                last = Math.Max(last, placed[a][i]!.Value.End);
            }

            tracks[a] = new GridTrackSize[last - first];
            collapsed[a] = new bool[last - first];
            for (var t = first; t < last; t++)
            {
                tracks[a][t - first] = axes[a].TrackAt(t);
                collapsed[a][t - first] = axes[a].AutoFit.Contains(t);
            }

            result[a] = new (int, int)[count];
            for (var i = 0; i < count; i++)
            {
                var p = placed[a][i]!.Value;
                result[a][i] = (p.Start - first, p.End - first);
                for (var t = p.Start; t < p.End; t++)
                {
                    collapsed[a][t - first] = false;
                }
            }
        }

        return new GridPlacement(tracks, collapsed, result);
    }

    /// <summary>One axis of the explicit grid: its tracks, line names and auto-fit tracks.</summary>
    private sealed class Axis
    {
        private readonly List<GridTrackSize> _explicit = [];
        private readonly List<List<string>> _names = [[]];
        private GridTrackSize[] _auto = [GridTrackSize.Auto];

        public int ExplicitCount => _explicit.Count;

        public HashSet<int> AutoFit { get; } = [];

        public static Axis Build(GridTrackList template, GridTrackList autoTracks, int areaTracks,
            IEnumerable<(string Name, int Start, int End)>? areas, float? space, float gap)
        {
            var axis = new Axis { _auto = [.. autoTracks.Groups.SelectMany(g => g.Tracks)] };
            if (axis._auto.Length == 0)
            {
                axis._auto = [GridTrackSize.Auto];
            }

            var repetitions = AutoRepetitions(template, space, gap);
            foreach (var group in template.Groups)
            {
                var times = group.Kind == GridRepeatKind.Count ? group.Count : repetitions;
                for (var r = 0; r < times; r++)
                {
                    axis._names[^1].AddRange(group.LineNames[0]);
                    for (var t = 0; t < group.Tracks.Count; t++)
                    {
                        if (group.Kind == GridRepeatKind.AutoFit)
                        {
                            axis.AutoFit.Add(axis._explicit.Count);
                        }

                        axis._explicit.Add(group.Tracks[t]);
                        axis._names.Add([.. group.LineNames[t + 1]]);
                    }
                }

                if (group.Tracks.Count == 0)
                {
                    axis._names[^1].AddRange(group.LineNames[0]);
                }
            }

            // Tracks that only grid-template-areas defines are explicit, sized by grid-auto-rows/columns.
            var templateCount = axis._explicit.Count;
            while (axis._explicit.Count < areaTracks)
            {
                axis._explicit.Add(axis._auto[(axis._explicit.Count - templateCount) % axis._auto.Length]);
                axis._names.Add([]);
            }

            // §7.3.2: the implicitly-assigned line names of the named areas.
            foreach (var (name, start, end) in areas ?? [])
            {
                axis._names[start - 1].Add(name + "-start");
                axis._names[end - 1].Add(name + "-end");
            }

            axis._templateCount = templateCount;
            return axis;
        }

        private int _templateCount;

        /// <summary>The sizing function of a track; outside the explicit grid the grid-auto-* pattern.</summary>
        public GridTrackSize TrackAt(int index)
        {
            if (index >= 0 && index < _explicit.Count)
            {
                return _explicit[index];
            }

            var k = _auto.Length;
            if (index >= _explicit.Count)
            {
                return _auto[(index - _templateCount) % k];
            }

            return _auto[((index % k) + k) % k];
        }

        /// <summary>§8.3.1: the definite lines of an item in this axis, or its span for auto-placement.</summary>
        public ((int Start, int End)? Lines, int Span) Resolve(GridLine start, GridLine end)
        {
            if (start.Kind == GridLineKind.Span && end.Kind == GridLineKind.Span)
            {
                end = default;
            }

            var startLine = start.Kind == GridLineKind.Line ? LineOf(start, isStart: true) : (int?)null;
            var endLine = end.Kind == GridLineKind.Line ? LineOf(end, isStart: false) : (int?)null;
            if (startLine is null && endLine is null)
            {
                // Auto-placed; a named span counts as span 1 (§8.3.1).
                var span = start.Kind == GridLineKind.Span ? start : end;
                return (null, span.Kind == GridLineKind.Span && span.Name is null ? span.Number : 1);
            }

            if (startLine is { } s && endLine is { } e)
            {
                if (s == e)
                {
                    e = s + 1;
                }

                return ((Math.Min(s, e), Math.Max(s, e)), 0);
            }

            if (startLine is { } from)
            {
                return ((from, end.Kind == GridLineKind.Span ? SpanFrom(from, end, forward: true) : from + 1), 0);
            }

            var to = endLine!.Value;
            return ((start.Kind == GridLineKind.Span ? SpanFrom(to, start, forward: false) : to - 1, to), 0);
        }

        private int LineOf(GridLine line, bool isStart)
        {
            var explicitLines = _explicit.Count + 1;
            if (line.Name is null)
            {
                return line.Number > 0 ? line.Number - 1 : explicitLines + line.Number;
            }

            if (line.Number == 0)
            {
                // A bare name: the area's start/end line first, then the first line of that name.
                var implicitName = line.Name + (isStart ? "-start" : "-end");
                if (Lines(implicitName).FirstOrDefault(-1) is var area and >= 0)
                {
                    return area;
                }

                return Nth(line.Name, 1);
            }

            return Nth(line.Name, line.Number);
        }

        // The nth line of a name; when there are fewer, every implicit line is taken to have it.
        private int Nth(string name, int n)
        {
            var lines = Lines(name).ToList();
            if (n > 0)
            {
                return n <= lines.Count ? lines[n - 1] : _explicit.Count + (n - lines.Count);
            }

            var back = -n;
            return back <= lines.Count ? lines[^back] : -(back - lines.Count);
        }

        private int SpanFrom(int line, GridLine span, bool forward)
        {
            if (span.Name is null)
            {
                return forward ? line + span.Number : line - span.Number;
            }

            var named = Lines(span.Name).Where(l => forward ? l > line : l < line).ToList();
            if (!forward)
            {
                named.Reverse();
            }

            if (span.Number <= named.Count)
            {
                return named[span.Number - 1];
            }

            var missing = span.Number - named.Count;
            return forward ? Math.Max(line, _explicit.Count) + missing : Math.Min(line, 0) - missing;
        }

        private IEnumerable<int> Lines(string name)
        {
            for (var i = 0; i < _names.Count; i++)
            {
                if (_names[i].Contains(name, StringComparer.Ordinal))
                {
                    yield return i;
                }
            }
        }

        // §7.2.3.2: as many repetitions as fit into the definite space (at least 1), 1 without one.
        private static int AutoRepetitions(GridTrackList template, float? space, float gap)
        {
            if (template.Groups.FirstOrDefault(g => g.Kind != GridRepeatKind.Count) is not { } repeat)
            {
                return 0;
            }

            if (space is not { } available)
            {
                return 1;
            }

            float Fixed(GridTrackSize track)
            {
                var breadth = track.Max.Kind is GridBreadthKind.Length or GridBreadthKind.Percentage ? track.Max : track.Min;
                return breadth.Kind == GridBreadthKind.Percentage ? breadth.Value / 100f * available
                    : breadth.Kind == GridBreadthKind.Length ? breadth.Value : 0;
            }

            var others = template.Groups.Where(g => g != repeat).SelectMany(g => Enumerable.Repeat(g.Tracks, g.Count).SelectMany(t => t)).ToList();
            var othersSize = others.Sum(Fixed) + gap * (others.Count - 1);
            var perRepetition = repeat.Tracks.Sum(Fixed) + gap * repeat.Tracks.Count;
            if (perRepetition <= 0)
            {
                return 1;
            }

            return Math.Clamp((int)MathF.Floor((available - othersSize + 0.01f) / perRepetition), 1, 10000);
        }
    }
}
