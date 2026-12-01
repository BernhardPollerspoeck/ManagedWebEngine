using ManagedWebEngine.Layout;

namespace ManagedWebEngine.Contracts.Tests.Layout;

/// <summary>CollapsedMargins is shared code in Layout.Abstractions; every context that collapses margins relies on it.</summary>
public sealed class CollapsedMarginsTests
{
    [Fact]
    public void Collapses_to_the_largest_positive_plus_the_most_negative_in_any_order()
    {
        var forward = default(CollapsedMargins).With(30).With(-5).With(20).With(-8);
        var backward = default(CollapsedMargins).With(-8).With(20).With(-5).With(30);

        Assert.Equal(new CollapsedMargins(30, -8), forward);
        Assert.Equal(forward, backward);
        Assert.Equal(22, forward.Value);
    }

    [Fact]
    public void The_union_of_two_sets_keeps_both_extremes()
    {
        var inner = default(CollapsedMargins).With(-5).With(20);

        var union = default(CollapsedMargins).With(30).With(inner);

        Assert.Equal(25, union.Value);
    }

    [Fact]
    public void No_margins_collapse_to_zero()
    {
        Assert.Equal(0, default(CollapsedMargins).Value);
    }
}
