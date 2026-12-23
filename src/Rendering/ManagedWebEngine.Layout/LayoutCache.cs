using ManagedWebEngine.Css;

namespace ManagedWebEngine.Layout;

/// <summary>
/// The last layout results of one box under the constraints they were laid out in, and its intrinsic sizes (#1479), kept in
/// <see cref="Box.LayoutCache"/>. Valid for the style object, the environment and the web font generation it was made for.
/// A few results per box, as a flex or grid container lays an item out more than once (a measure, then the final size).
/// </summary>
internal sealed class LayoutCache(ComputedStyle style, LayoutEnvironment environment, int fontGeneration)
{
    private const int Capacity = 4;

    private readonly (ConstraintSpace Space, LayoutResult Result)[] _entries = new (ConstraintSpace, LayoutResult)[Capacity];
    private int _count;
    private int _next;

    public IntrinsicSizes? IntrinsicSizes { get; set; }

    public IntrinsicSizes? ContentIntrinsicSizes { get; set; }

    public bool Matches(ComputedStyle boxStyle, in LayoutEnvironment layoutEnvironment, int fonts) =>
        ReferenceEquals(boxStyle, style) && layoutEnvironment == environment && fonts == fontGeneration;

    public LayoutResult? Find(in ConstraintSpace space)
    {
        for (var i = 0; i < _count; i++)
        {
            if (SameSpace(_entries[i].Space, space))
            {
                return _entries[i].Result;
            }
        }

        return null;
    }

    public void Add(in ConstraintSpace space, LayoutResult result)
    {
        _entries[_next] = (space, result);
        _next = (_next + 1) % Capacity;
        _count = Math.Min(_count + 1, Capacity);
    }

    // The floats around the box are part of the constraints: the same floats (by value, as each layout makes its own exclusion
    // spaces) at the same places; everything else compared as it is.
    private static bool SameSpace(in ConstraintSpace a, in ConstraintSpace b)
    {
        if ((a with { Exclusions = null }) != (b with { Exclusions = null }))
        {
            return false;
        }

        if (ReferenceEquals(a.Exclusions, b.Exclusions))
        {
            return true;
        }

        return a.Exclusions is { } left && b.Exclusions is { } right && left.Exclusions.SequenceEqual(right.Exclusions);
    }
}
