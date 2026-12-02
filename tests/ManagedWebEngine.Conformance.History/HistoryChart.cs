using System.Globalization;
using System.Security;
using System.Text;

namespace ManagedWebEngine.Conformance.History;

/// <summary>
/// Writes one suite's history as a self-contained SVG line chart (no scripts, fonts, styles or images from outside):
/// passed share in percent over the commit date, the y axis always 0 to 100 %. Points whose baseline has no total are
/// not drawn; the chart says how many.
/// </summary>
internal static class HistoryChart
{
    public const int Width = 860, Height = 380;
    private const int Left = 64, Right = 28, Top = 64, Bottom = 48;
    private const double PlotWidth = Width - Left - Right, PlotHeight = Height - Top - Bottom;

    public static string Svg(string suite, IReadOnlyList<HistoryPoint> points)
    {
        var drawn = points.Where(point => point.Percent is not null).OrderBy(point => point.Date).ToList();
        var notDrawn = points.Count - drawn.Count;
        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{Width}\" height=\"{Height}\" viewBox=\"0 0 {Width} {Height}\" font-family=\"sans-serif\" font-size=\"12\">\n");
        svg.Append(CultureInfo.InvariantCulture, $"<rect width=\"{Width}\" height=\"{Height}\" fill=\"#ffffff\"/>\n");

        var title = drawn.Count == 0
            ? $"{suite}: no commit with a total yet"
            : $"{suite}: {drawn[^1].Baseline.Passed} of {drawn[^1].Baseline.Total} passed ({Format(drawn[^1].Percent!.Value)} %) on {drawn[^1].Date:yyyy-MM-dd}";
        svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{Left}\" y=\"26\" font-size=\"16\" font-weight=\"bold\" fill=\"#111111\">{Escape(title)}</text>\n");
        var subtitle = $"Passed share per commit that changed the suite's baseline.txt ({drawn.Count} commits)";
        if (notDrawn > 0)
        {
            subtitle += $"; {notDrawn} earlier commits without a total are not drawn";
        }

        svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{Left}\" y=\"46\" fill=\"#555555\">{Escape(subtitle)}</text>\n");

        // The y axis: 0 to 100 % in steps of 20, always the whole range so a small change looks small.
        for (var percent = 0; percent <= 100; percent += 20)
        {
            var y = Y(percent);
            svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{Left}\" y1=\"{F(y)}\" x2=\"{Width - Right}\" y2=\"{F(y)}\" stroke=\"{(percent == 0 ? "#888888" : "#e2e2e2")}\" stroke-width=\"1\"/>\n");
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{Left - 8}\" y=\"{F(y + 4)}\" text-anchor=\"end\" fill=\"#555555\">{percent} %</text>\n");
        }

        if (drawn.Count > 0)
        {
            var (first, last) = (drawn[0].Date, drawn[^1].Date);
            var span = last - first;
            double X(DateTimeOffset date) => span <= TimeSpan.Zero ? Left + PlotWidth / 2 : Left + PlotWidth * ((date - first) / span);

            // The x axis: up to six dates evenly spread over the time span; with times when it is shorter than two days.
            var ticks = span <= TimeSpan.Zero ? 1 : 6;
            var format = span < TimeSpan.FromDays(2) ? "yyyy-MM-dd HH:mm" : "yyyy-MM-dd";
            for (var i = 0; i < ticks; i++)
            {
                var date = ticks == 1 ? first : first + span * i / (ticks - 1);
                var x = X(date);
                var anchor = ticks == 1 ? "middle" : i == 0 ? "start" : i == ticks - 1 ? "end" : "middle";
                svg.Append(CultureInfo.InvariantCulture, $"<line x1=\"{F(x)}\" y1=\"{F(Y(0))}\" x2=\"{F(x)}\" y2=\"{F(Y(0) + 5)}\" stroke=\"#888888\" stroke-width=\"1\"/>\n");
                svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{F(x)}\" y=\"{F(Y(0) + 20)}\" text-anchor=\"{anchor}\" fill=\"#555555\">{date.ToString(format, CultureInfo.InvariantCulture)}</text>\n");
            }

            var line = string.Join(' ', drawn.Select(point => $"{F(X(point.Date))},{F(Y(point.Percent!.Value))}"));
            svg.Append(CultureInfo.InvariantCulture, $"<polyline points=\"{line}\" fill=\"none\" stroke=\"#1f6feb\" stroke-width=\"2\" stroke-linejoin=\"round\"/>\n");
            foreach (var point in drawn)
            {
                var label = $"{point.Date:yyyy-MM-dd HH:mm} UTC, {point.Commit[..Math.Min(8, point.Commit.Length)]}: {point.Baseline.Passed} of {point.Baseline.Total} passed ({Format(point.Percent!.Value)} %)";
                svg.Append(CultureInfo.InvariantCulture, $"<circle cx=\"{F(X(point.Date))}\" cy=\"{F(Y(point.Percent!.Value))}\" r=\"3\" fill=\"#1f6feb\"><title>{Escape(label)}</title></circle>\n");
            }
        }
        else
        {
            svg.Append(CultureInfo.InvariantCulture, $"<text x=\"{F(Left + PlotWidth / 2)}\" y=\"{F(Top + PlotHeight / 2)}\" text-anchor=\"middle\" fill=\"#555555\">No point to draw: no baseline.txt in the history has a total yet.</text>\n");
        }

        svg.Append("</svg>\n");
        return svg.ToString();
    }

    private static double Y(double percent) => Top + PlotHeight * (1 - percent / 100);

    private static string F(double value) => value.ToString("0.#", CultureInfo.InvariantCulture);

    private static string Format(double percent) => percent.ToString("0.0", CultureInfo.InvariantCulture);

    private static string Escape(string text) => SecurityElement.Escape(text);
}
