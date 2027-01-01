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

    [Fact]
    public void The_count_line_of_the_baseline_of_every_testharness_page_is_read_with_its_passed_list_next_to_it()
    {
        // #1608: baseline-testharness-all.txt keeps its count line; the subtests are in baseline-testharness-all-passed.txt.
        Assert.Equal(new Baseline(45314, 97878), Baseline.Parse("45314 of 97878\n"));
        Assert.Null(Baseline.Parse("css/cssom/CSS.html\tCSS.escape\nhtml/semantics/forms/form-action.html\tform action\n"));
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
