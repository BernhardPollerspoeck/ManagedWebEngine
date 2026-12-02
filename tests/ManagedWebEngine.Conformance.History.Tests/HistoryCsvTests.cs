using ManagedWebEngine.Conformance.History;

namespace ManagedWebEngine.Conformance.History.Tests;

public sealed class HistoryCsvTests
{
    [Fact]
    public void Every_point_is_a_row_sorted_by_suite_and_date()
    {
        var points = FakeHistory.Points("wpt", 2);
        points.Insert(0, new HistoryPoint(FakeHistory.Start, "abc", "html5lib", new Baseline(1704, null)));

        var lines = HistoryCsv.Write(points).Split('\n', StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(
        [
            "date,commit,suite,passed,total,percent",
            "2026-01-01T12:00:00Z,abc,html5lib,1704,,",
            "2026-01-01T12:00:00Z,00000000aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa,wpt,100,1000,10.00",
            "2026-01-02T12:00:00Z,00000001aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa,wpt,120,1000,12.00",
        ], lines);
    }

    [Fact]
    public void Dates_are_written_in_utc()
    {
        var point = new HistoryPoint(new DateTimeOffset(2026, 3, 1, 1, 30, 0, TimeSpan.FromHours(2)), "abc", "wpt", new Baseline(1, 2));

        Assert.StartsWith("2026-02-28T23:30:00Z,", HistoryCsv.Write([point]).Split('\n')[1], StringComparison.Ordinal);
    }
}
