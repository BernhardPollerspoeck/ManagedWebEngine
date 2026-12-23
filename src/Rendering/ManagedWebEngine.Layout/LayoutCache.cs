using ManagedWebEngine.Css;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The last layout results of one box under the constraints they were laid out in, and its intrinsic sizes (#1479), kept in
/// <see cref="Box.LayoutCache"/>. Valid for the style object, the environment and the web font generation it was made for.
/// Two results per box, as a flex or grid container lays an item out more than once (a measure, then the final size).
/// Each result keeps the calls its formatting context made on the box's children (<see cref="ChildCall"/>), so a box built
/// again around a changed child can take this result when the child's calls come out as before (LayoutDispatcher).
/// </summary>
internal sealed class LayoutCache(ComputedStyle style, LayoutEnvironment environment, int fontGeneration)
{
    // Two: a flex or grid item's measure and its final layout. Each result holds its fragments alive, so more cost memory
    // on every page (the WPT runner's process ran out of its container's 2 GB with four).
    private const int Capacity = 2;

    private readonly Entry[] _entries = new Entry[Capacity];
    private int _count;
    private int _next;

    public IntrinsicSizes? IntrinsicSizes { get; set; }

    public IntrinsicSizes? ContentIntrinsicSizes { get; set; }

    public bool Matches(ComputedStyle boxStyle, in LayoutEnvironment layoutEnvironment, int fonts) =>
        ReferenceEquals(boxStyle, style) && layoutEnvironment == environment && fonts == fontGeneration;

    public Entry? Find(in ConstraintSpace space)
    {
        for (var i = 0; i < _count; i++)
        {
            if (SameSpace(_entries[i].Space, space))
            {
                return _entries[i];
            }
        }

        return null;
    }

    public void Add(in ConstraintSpace space, LayoutResult result, IReadOnlyList<ChildCall> calls)
    {
        _entries[_next] = new Entry(space, result, calls);
        _next = (_next + 1) % Capacity;
        _count = Math.Min(_count + 1, Capacity);
    }

    // The floats around the box are part of the constraints: the same floats (by value, as each layout makes its own exclusion
    // spaces) at the same places; everything else compared as it is.
    public static bool SameSpace(in ConstraintSpace a, in ConstraintSpace b) =>
        (a with { Exclusions = null }) == (b with { Exclusions = null }) && SameExclusions(a.Exclusions, b.Exclusions);

    public static bool SameExclusions(ExclusionSpace? a, ExclusionSpace? b) =>
        ReferenceEquals(a, b) || (a is { } left && b is { } right && left.Exclusions.SequenceEqual(right.Exclusions));

    public sealed record Entry(ConstraintSpace Space, LayoutResult Result, IReadOnlyList<ChildCall> Calls);
}

/// <summary>What a formatting context asked of a child while it laid its box out, and the answer.</summary>
internal enum ChildCallKind : byte
{
    Layout,
    IntrinsicSizes,
    ContentIntrinsicSizes,
}

/// <param name="Result">The answer of a layout call; null for the intrinsic sizes.</param>
internal sealed record ChildCall(Box Child, ChildCallKind Kind, ConstraintSpace Space, LayoutResult? Result, IntrinsicSizes Sizes);
