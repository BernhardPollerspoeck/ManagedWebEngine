namespace ManagedWebEngine.Css;

// Computed values of the grid properties (CSS Grid Layout 1). Lists compare by content, so identical styles compare equal.

public enum GridBreadthKind : byte { Auto, Length, Percentage, Flex, MinContent, MaxContent }

/// <summary>One sizing function of a track: a length in px, a percentage, a flex factor in fr or a keyword.</summary>
public readonly record struct GridBreadth(GridBreadthKind Kind, float Value)
{
    public static readonly GridBreadth Auto = new(GridBreadthKind.Auto, 0);
}

/// <summary>minmax(Min, Max); a single size s is minmax(s, s), a single flex factor minmax(auto, f). Min is never Flex.</summary>
public readonly record struct GridTrackSize(GridBreadth Min, GridBreadth Max)
{
    public static readonly GridTrackSize Auto = new(GridBreadth.Auto, GridBreadth.Auto);
}

public enum GridRepeatKind : byte { Count, AutoFill, AutoFit }

/// <summary>
/// A group of a track list: Tracks repeated Count times (Count 1 for tracks outside repeat()), or as often as fits for
/// auto-fill and auto-fit. LineNames has Tracks.Count + 1 entries: the names of the lines before, between and after the
/// tracks of one repetition. A group without tracks holds only the names of one line.
/// </summary>
public sealed class GridTrackGroup : IEquatable<GridTrackGroup>
{
    public GridTrackGroup(GridRepeatKind kind, int count, IReadOnlyList<GridTrackSize> tracks, IReadOnlyList<IReadOnlyList<string>> lineNames)
    {
        ArgumentNullException.ThrowIfNull(tracks);
        ArgumentNullException.ThrowIfNull(lineNames);
        if (lineNames.Count != tracks.Count + 1)
        {
            throw new ArgumentException("A group has one list of line names more than tracks.", nameof(lineNames));
        }

        Kind = kind;
        Count = count;
        Tracks = tracks;
        LineNames = lineNames;
    }

    public GridRepeatKind Kind { get; }

    /// <summary>The repetitions for Kind Count; 0 for auto-fill and auto-fit.</summary>
    public int Count { get; }

    public IReadOnlyList<GridTrackSize> Tracks { get; }

    public IReadOnlyList<IReadOnlyList<string>> LineNames { get; }

    public bool Equals(GridTrackGroup? other) =>
        other is not null && Kind == other.Kind && Count == other.Count && Tracks.SequenceEqual(other.Tracks)
        && LineNames.Count == other.LineNames.Count
        && LineNames.Zip(other.LineNames).All(pair => pair.First.SequenceEqual(pair.Second, StringComparer.Ordinal));

    public override bool Equals(object? obj) => obj is GridTrackGroup other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Kind, Count, Tracks.Count);
}

/// <summary>grid-template-columns/rows (None = no groups) and grid-auto-columns/rows (one group of Count 1).</summary>
public sealed class GridTrackList : IEquatable<GridTrackList>
{
    public GridTrackList(IReadOnlyList<GridTrackGroup> groups)
    {
        ArgumentNullException.ThrowIfNull(groups);
        Groups = groups;
    }

    /// <summary>The initial value of grid-template-columns/rows.</summary>
    public static GridTrackList None { get; } = new([]);

    /// <summary>The initial value of grid-auto-columns/rows.</summary>
    public static GridTrackList Auto { get; } = Of(GridTrackSize.Auto);

    public IReadOnlyList<GridTrackGroup> Groups { get; }

    /// <summary>A plain list of tracks without line names.</summary>
    public static GridTrackList Of(params GridTrackSize[] tracks) =>
        new([new GridTrackGroup(GridRepeatKind.Count, 1, tracks, [.. Enumerable.Repeat<IReadOnlyList<string>>([], tracks.Length + 1)])]);

    public bool Equals(GridTrackList? other) => ReferenceEquals(this, other) || (other is not null && Groups.SequenceEqual(other.Groups));

    public override bool Equals(object? obj) => obj is GridTrackList other && Equals(other);

    public override int GetHashCode() => Groups.Count;
}

/// <summary>A named area of grid-template-areas: 1-based grid lines, the end lines exclusive of the area.</summary>
public readonly record struct GridNamedArea(string Name, int RowStart, int RowEnd, int ColumnStart, int ColumnEnd);

/// <summary>grid-template-areas: the size of the grid it defines and its named areas (every one a rectangle).</summary>
public sealed class GridTemplateAreas : IEquatable<GridTemplateAreas>
{
    public GridTemplateAreas(int rows, int columns, IReadOnlyList<GridNamedArea> areas)
    {
        ArgumentNullException.ThrowIfNull(areas);
        Rows = rows;
        Columns = columns;
        Areas = areas;
    }

    public int Rows { get; }

    public int Columns { get; }

    public IReadOnlyList<GridNamedArea> Areas { get; }

    public bool Equals(GridTemplateAreas? other) =>
        other is not null && Rows == other.Rows && Columns == other.Columns && Areas.SequenceEqual(other.Areas);

    public override bool Equals(object? obj) => obj is GridTemplateAreas other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Rows, Columns, Areas.Count);
}

public enum GridLineKind : byte { Auto, Line, Span }

/// <summary>
/// grid-row-start and friends: Auto; Line with a Number (negative counts from the end, 0 with a Name only) and an optional
/// Name; Span with a Number of at least 1 and an optional Name.
/// </summary>
public readonly record struct GridLine(GridLineKind Kind, int Number, string? Name);

public enum GridAutoFlow : byte { Row, Column, RowDense, ColumnDense }

/// <summary>"normal" computes to Stretch.</summary>
public enum JustifyItems : byte { Stretch, Start, End, Center, Baseline, Left, Right, SelfStart, SelfEnd, FlexStart, FlexEnd }

public enum JustifySelf : byte { Auto, Stretch, Start, End, Center, Baseline, Left, Right, SelfStart, SelfEnd, FlexStart, FlexEnd }
