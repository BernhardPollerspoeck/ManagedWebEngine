using System.Globalization;
using System.Text;
using ManagedWebEngine.Text;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Text.Unicode.Tests;

/// <summary>
/// The Unicode conformance test for UAX #14, restricted to the lines whose characters all belong to the supported line
/// break classes (Fixtures/LineBreakTest-supported-classes.txt, filtered from the Unicode 16.0.0 LineBreakTest.txt).
/// </summary>
public sealed class LineBreakTestFileTests
{
    [Fact]
    public void Every_line_of_the_supported_classes_breaks_as_the_unicode_test_file_says()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "LineBreakTest-supported-classes.txt");
        var lines = File.ReadAllLines(path).Where(l => l.Length > 0 && l[0] != '#').ToList();
        var failures = new List<string>();
        var breaker = new UnicodeLineBreaker();

        foreach (var line in lines)
        {
            var text = new StringBuilder();
            var expected = new List<(int Index, bool Break)>();
            var tokens = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            // Tokens alternate: marker, code point, marker, ..., marker. The first and the last marker are the text edges.
            for (var t = 1; t < tokens.Length - 1; t += 2)
            {
                if (t > 1)
                {
                    expected.Add((text.Length, tokens[t - 1] == "\u00F7"));
                }

                text.Append(char.ConvertFromUtf32(int.Parse(tokens[t], NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            }

            var result = new LineBreakKind[text.Length];
            breaker.FindBreakOpportunities(text.ToString(), null, result);
            if (expected.Any(e => (result[e.Index] != LineBreakKind.None) != e.Break))
            {
                failures.Add(line);
            }
        }

        Assert.True(lines.Count > 8000, $"Only {lines.Count} lines in the fixture.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {lines.Count} lines break differently, e.g.:\n" + string.Join("\n", failures.Take(25)));
    }
}
