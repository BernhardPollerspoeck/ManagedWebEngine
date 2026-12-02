using ManagedWebEngine.Conformance.History;

namespace ManagedWebEngine.Conformance.History.Tests;

public sealed class BaselineTests
{
    [Fact]
    public void An_old_baseline_has_only_the_passed_count()
    {
        Assert.Equal(new Baseline(1704, null), Baseline.Parse("1704\n"));
    }

    [Fact]
    public void A_baseline_with_a_total_is_read_with_both_numbers()
    {
        Assert.Equal(new Baseline(1704, 1784), Baseline.Parse("1704 of 1784\n"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("many")]
    [InlineData("1704 of")]
    [InlineData("1704 / 1784")]
    [InlineData("1785 of 1784")]
    [InlineData("-3")]
    public void Anything_else_is_no_baseline(string text)
    {
        Assert.Null(Baseline.Parse(text));
    }
}
