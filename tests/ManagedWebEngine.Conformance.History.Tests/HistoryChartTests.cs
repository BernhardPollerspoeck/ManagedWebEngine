using System.Globalization;
using System.Xml.Linq;
using ManagedWebEngine.Conformance.History;

namespace ManagedWebEngine.Conformance.History.Tests;

public sealed class HistoryChartTests
{
    private static readonly XNamespace Svg = "http://www.w3.org/2000/svg";

    [Fact]
    public void Dozens_of_points_become_one_line_with_a_marker_and_tooltip_each()
    {
        var chart = XDocument.Parse(HistoryChart.Svg("wpt", FakeHistory.Points("wpt", 40)));

        var line = Assert.Single(chart.Descendants(Svg + "polyline"));
        Assert.Equal(40, line.Attribute("points")!.Value.Split(' ').Length);
        var markers = chart.Descendants(Svg + "circle").ToList();
        Assert.Equal(40, markers.Count);
        Assert.Equal("2026-01-01 12:00 UTC, 00000000: 100 of 1000 passed (10.0 %)", markers[0].Element(Svg + "title")!.Value);
    }

    [Fact]
    public void The_points_stay_inside_the_plot_and_keep_their_order_in_time()
    {
        var chart = XDocument.Parse(HistoryChart.Svg("wpt", FakeHistory.Points("wpt", 40)));

        var centres = chart.Descendants(Svg + "circle")
            .Select(circle => (X: Number(circle, "cx"), Y: Number(circle, "cy")))
            .ToList();
        Assert.All(centres, centre =>
        {
            Assert.InRange(centre.X, 0, HistoryChart.Width);
            Assert.InRange(centre.Y, 0, HistoryChart.Height);
        });
        // Later points lie further right; a higher share lies higher up (smaller y).
        Assert.True(centres.Zip(centres.Skip(1)).All(pair => pair.Second.X > pair.First.X && pair.Second.Y < pair.First.Y));
        // Evenly spaced dates are evenly spaced on the x axis.
        Assert.Equal(centres[1].X - centres[0].X, centres[^1].X - centres[^2].X, 0.2);
    }

    [Fact]
    public void The_y_axis_always_runs_from_0_to_100_percent()
    {
        var chart = XDocument.Parse(HistoryChart.Svg("wpt", FakeHistory.Points("wpt", 3)));

        var labels = chart.Descendants(Svg + "text").Select(text => text.Value).ToList();
        Assert.Contains("0 %", labels);
        Assert.Contains("100 %", labels);
    }

    [Fact]
    public void The_title_names_the_latest_numbers_and_the_x_axis_shows_dates()
    {
        var chart = XDocument.Parse(HistoryChart.Svg("wpt", FakeHistory.Points("wpt", 40)));

        var labels = chart.Descendants(Svg + "text").Select(text => text.Value).ToList();
        Assert.Equal("wpt: 880 of 1000 passed (88.0 %) on 2026-02-09", labels[0]);
        Assert.Contains("2026-01-01", labels);
        Assert.Contains("2026-02-09", labels);
    }

    [Fact]
    public void The_chart_is_self_contained()
    {
        var svg = HistoryChart.Svg("wpt", FakeHistory.Points("wpt", 40));

        Assert.DoesNotContain("href", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<script", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("<style", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("url(", svg, StringComparison.Ordinal);
        Assert.Single(XDocument.Parse(svg).Descendants().Attributes(), attribute => attribute.Value.Contains("http", StringComparison.Ordinal));
    }

    [Fact]
    public void Points_without_a_total_are_left_out_and_counted()
    {
        var points = FakeHistory.Points("wpt", 5);
        points.InsertRange(0, Enumerable.Range(0, 3).Select(i => new HistoryPoint(FakeHistory.Start.AddDays(-10 + i), "old", "wpt", new Baseline(50, null))));

        var chart = XDocument.Parse(HistoryChart.Svg("wpt", points));

        Assert.Equal(5, chart.Descendants(Svg + "circle").Count());
        Assert.Contains(chart.Descendants(Svg + "text"), text => text.Value.Contains("3 earlier commits without a total are not drawn", StringComparison.Ordinal));
    }

    [Fact]
    public void A_single_point_is_drawn_in_the_middle()
    {
        var chart = XDocument.Parse(HistoryChart.Svg("html5lib", [new HistoryPoint(FakeHistory.Start, "abc", "html5lib", new Baseline(1704, 1784))]));

        var marker = Assert.Single(chart.Descendants(Svg + "circle"));
        Assert.Equal(64 + (860 - 64 - 28) / 2.0, Number(marker, "cx"));
    }

    [Fact]
    public void Without_a_point_to_draw_the_chart_says_so()
    {
        var chart = XDocument.Parse(HistoryChart.Svg("html5lib", [new HistoryPoint(FakeHistory.Start, "abc", "html5lib", new Baseline(1704, null))]));

        Assert.Empty(chart.Descendants(Svg + "circle"));
        Assert.Contains(chart.Descendants(Svg + "text"), text => text.Value.StartsWith("No point to draw", StringComparison.Ordinal));
    }

    private static double Number(XElement element, string attribute) =>
        double.Parse(element.Attribute(attribute)!.Value, CultureInfo.InvariantCulture);
}
