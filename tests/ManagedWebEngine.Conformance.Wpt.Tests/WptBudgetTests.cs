using ManagedWebEngine.Conformance.Wpt;

namespace ManagedWebEngine.Conformance.Wpt.Tests;

public sealed class WptBudgetTests
{
    [Fact]
    public void A_leading_budget_is_taken_off_the_arguments()
    {
        var (budget, rest) = WptBudget.Take(["--budget", "240", "--testharness", "wpt", "out", "-", "dom/events/"]);

        Assert.Equal(TimeSpan.FromSeconds(240), budget);
        Assert.Equal(["--testharness", "wpt", "out", "-", "dom/events/"], rest);
    }

    [Fact]
    public void Without_a_budget_the_arguments_stay_as_they_are()
    {
        string[] args = ["wpt", "out", "baseline.txt"];

        var (budget, rest) = WptBudget.Take(args);

        Assert.Null(budget);
        Assert.Equal(args, rest);
    }

    [Fact]
    public void A_used_up_budget_of_zero_seconds_is_a_budget()
    {
        Assert.Equal(TimeSpan.Zero, WptBudget.Take(["--budget", "0", "wpt", "out", "-"]).Budget);
    }

    [Fact]
    public void The_report_names_every_page_not_reached_in_order()
    {
        var section = WptBudget.NotReachedSection(["editing/run/italic.html", "editing/run/bold.html"], TimeSpan.FromSeconds(240));

        Assert.Contains("time budget of 240 s", section, StringComparison.Ordinal);
        Assert.Contains("2 pages", section, StringComparison.Ordinal);
        Assert.True(section.IndexOf("`editing/run/bold.html`", StringComparison.Ordinal)
            < section.IndexOf("`editing/run/italic.html`", StringComparison.Ordinal));
        Assert.Contains("--wpt-all", section, StringComparison.Ordinal);
    }

    [Fact]
    public void Nothing_is_reported_when_every_page_was_reached()
    {
        Assert.Equal(string.Empty, WptBudget.NotReachedSection([], TimeSpan.FromSeconds(240)));
        Assert.Contains("3 pages not reached", WptBudget.NotComparedNote(3), StringComparison.Ordinal);
    }
}
