using ManagedWebEngine.Css;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>ExclusionSpace is shared code in Layout.Abstractions; every context that places or avoids floats relies on it.</summary>
public sealed class ExclusionSpaceTests
{
    private static ExclusionSpace TwoFloats() => ExclusionSpace.Empty
        .Add(new Exclusion(new Rect(0, 0, 100, 50), Float.Left))
        .Add(new Exclusion(new Rect(700, 0, 100, 80), Float.Right));

    [Fact]
    public void The_band_is_what_the_floats_leave_free_at_a_position()
    {
        var space = TwoFloats();

        Assert.Equal((100f, 700f), space.Band(0, 10, 0, 800));
        Assert.Equal((0f, 700f), space.Band(50, 10, 0, 800));
        Assert.Equal((100f, 700f), space.Band(45, 10, 0, 800));
        Assert.Equal((0f, 800f), space.Band(80, 0, 0, 800));
    }

    [Fact]
    public void Clearance_edges_and_the_next_bottom_follow_the_sides()
    {
        var space = TwoFloats();

        Assert.Equal(50, space.ClearanceEdge(Clear.Left));
        Assert.Equal(80, space.ClearanceEdge(Clear.Right));
        Assert.Equal(80, space.ClearanceEdge(Clear.Both));
        Assert.Null(space.ClearanceEdge(Clear.None));
        Assert.Equal(50, space.NextBottomBelow(10));
        Assert.Equal(80, space.NextBottomBelow(50));
        Assert.Null(space.NextBottomBelow(80));
        Assert.Null(ExclusionSpace.Empty.Bottom);
    }

    [Fact]
    public void A_float_goes_beside_earlier_floats_or_below_them_when_it_does_not_fit()
    {
        var space = TwoFloats();

        Assert.Equal(new Rect(100, 0, 200, 20), space.PlaceFloat(new Size(200, 20), Float.Left, 0, 0, 800));
        Assert.Equal(new Rect(500, 0, 200, 20), space.PlaceFloat(new Size(200, 20), Float.Right, 0, 0, 800));
        Assert.Equal(new Rect(0, 50, 650, 20), space.PlaceFloat(new Size(650, 20), Float.Left, 0, 0, 800));
        Assert.Equal(new Rect(0, 80, 900, 20), space.PlaceFloat(new Size(900, 20), Float.Left, 0, 0, 800));
    }

    [Fact]
    public void A_float_is_never_placed_above_the_last_float_or_the_minimum_top()
    {
        var space = TwoFloats().Add(new Exclusion(new Rect(100, 30, 10, 10), Float.Left));

        Assert.Equal(30, space.PlaceFloat(new Size(10, 10), Float.Left, 0, 0, 800).Y);
        Assert.Equal(60, space.PlaceFloat(new Size(10, 10), Float.Left, 60, 0, 800).Y);
    }

    [Fact]
    public void Translate_moves_every_float_and_leaves_the_original_alone()
    {
        var space = TwoFloats();

        var moved = space.Translate(-10, -20);

        Assert.Equal(new Rect(-10, -20, 100, 50), moved.Exclusions[0].MarginBox);
        Assert.Equal(new Rect(0, 0, 100, 50), space.Exclusions[0].MarginBox);
        Assert.Same(space, space.Translate(0, 0));
    }
}
