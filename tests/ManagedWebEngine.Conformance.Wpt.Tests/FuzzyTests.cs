using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class FuzzyTests
{
    [Fact]
    public void Named_ranges_are_parsed()
    {
        Assert.Equal(new Fuzzy(null, 10, 15, 200, 300), Fuzzy.Parse("maxDifference=10-15;totalPixels=200-300"));
    }

    [Fact]
    public void Names_are_optional()
    {
        Assert.Equal(new Fuzzy(null, 10, 15, 200, 300), Fuzzy.Parse("10-15;200-300"));
    }

    [Fact]
    public void A_single_number_means_exactly_that_value()
    {
        Assert.Equal(new Fuzzy(null, 15, 15, 300, 300), Fuzzy.Parse("maxDifference=15;totalPixels=300"));
    }

    [Fact]
    public void A_reference_prefix_is_kept_as_written()
    {
        Assert.Equal(new Fuzzy("option1-ref.html", 0, 2, 0, 40), Fuzzy.Parse("option1-ref.html:0-2;0-40"));
    }

    [Fact]
    public void Names_may_come_in_any_order_and_with_spaces()
    {
        Assert.Equal(new Fuzzy(null, 0, 1, 5, 9), Fuzzy.Parse(" totalPixels = 5-9 ; maxDifference = 0-1 "));
    }

    [Theory]
    [InlineData("")]
    [InlineData("15")]
    [InlineData("maxDifference=15")]
    [InlineData("a-b;1-2")]
    [InlineData("5-1;0-10")]
    [InlineData("maxDiff=1;totalPixels=2")]
    public void Malformed_values_are_rejected(string content)
    {
        Assert.Null(Fuzzy.Parse(content));
    }

    [Fact]
    public void Ranges_are_inclusive()
    {
        var fuzzy = new Fuzzy(null, 10, 15, 200, 300);
        Assert.True(fuzzy.Allows(10, 200));
        Assert.True(fuzzy.Allows(15, 300));
        Assert.False(fuzzy.Allows(9, 250));
        Assert.False(fuzzy.Allows(12, 301));
    }
}
