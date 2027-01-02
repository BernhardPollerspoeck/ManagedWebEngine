using System.Globalization;
using System.Text;
using ManagedWebEngine.Text;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Text.Unicode.Tests;

/// <summary>
/// The Unicode conformance tests for UAX #9 (Fixtures/BidiTest.txt and Fixtures/BidiCharacterTest.txt, Unicode 16.0.0):
/// the resolved levels of every line, and the visual order after rule L2 with the whole text as one line.
/// </summary>
public sealed class BidiTestFileTests
{
    // One code point per bidi class for BidiTest.txt, which gives classes instead of characters.
    private static readonly Dictionary<string, int> Representatives = new()
    {
        ["L"] = 0x0061, ["R"] = 0x05D0, ["AL"] = 0x0627, ["EN"] = 0x0031, ["ES"] = 0x002B, ["ET"] = 0x0024, ["AN"] = 0x0661,
        ["CS"] = 0x002C, ["NSM"] = 0x0300, ["BN"] = 0x00AD, ["B"] = 0x2029, ["S"] = 0x0009, ["WS"] = 0x0020, ["ON"] = 0x0021,
        ["LRE"] = 0x202A, ["RLE"] = 0x202B, ["PDF"] = 0x202C, ["LRO"] = 0x202D, ["RLO"] = 0x202E, ["LRI"] = 0x2066,
        ["RLI"] = 0x2067, ["FSI"] = 0x2068, ["PDI"] = 0x2069,
    };

    [Fact]
    public void Every_case_of_BidiTest_resolves_as_the_unicode_test_file_says()
    {
        var resolver = new UnicodeBidiResolver();
        var failures = new List<string>();
        var cases = 0;
        string[] levels = [];
        string[] order = [];
        foreach (var line in File.ReadLines(Fixture("BidiTest.txt")))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            if (line.StartsWith("@Levels:", StringComparison.Ordinal))
            {
                levels = line[8..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                continue;
            }

            if (line.StartsWith("@Reorder:", StringComparison.Ordinal))
            {
                order = line[9..].Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
                continue;
            }

            if (line[0] == '@')
            {
                continue;
            }

            var fields = line.Split(';');
            var text = string.Concat(fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(c => char.ConvertFromUtf32(Representatives[c])));
            var bitset = int.Parse(fields[1].Trim(), CultureInfo.InvariantCulture);
            foreach (var (bit, direction) in new (int, TextDirection?)[] { (1, null), (2, TextDirection.Ltr), (4, TextDirection.Rtl) })
            {
                if ((bitset & bit) == 0)
                {
                    continue;
                }

                cases++;
                if (Check(resolver, text, direction, null, levels, order) is { } error)
                {
                    failures.Add($"{fields[0].Trim()} ({direction?.ToString() ?? "auto"}): {error}");
                }
            }
        }

        Assert.True(cases > 400000, $"Only {cases} cases in BidiTest.txt.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {cases} cases differ, e.g.:\n" + string.Join("\n", failures.Take(25)));
    }

    [Fact]
    public void Every_line_of_BidiCharacterTest_resolves_as_the_unicode_test_file_says()
    {
        var resolver = new UnicodeBidiResolver();
        var failures = new List<string>();
        var cases = 0;
        foreach (var line in File.ReadLines(Fixture("BidiCharacterTest.txt")))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            var fields = line.Split(';');
            var text = string.Concat(fields[0].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(c => char.ConvertFromUtf32(int.Parse(c, NumberStyles.HexNumber, CultureInfo.InvariantCulture))));
            TextDirection? direction = fields[1] switch { "0" => TextDirection.Ltr, "1" => TextDirection.Rtl, _ => null };
            cases++;
            var error = Check(resolver, text, direction, byte.Parse(fields[2], CultureInfo.InvariantCulture),
                fields[3].Split(' ', StringSplitOptions.RemoveEmptyEntries), fields[4].Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (error is not null)
            {
                failures.Add($"{fields[0]} ({fields[1]}): {error}");
            }
        }

        Assert.True(cases > 90000, $"Only {cases} lines in BidiCharacterTest.txt.");
        Assert.True(failures.Count == 0, $"{failures.Count} of {cases} lines differ, e.g.:\n" + string.Join("\n", failures.Take(25)));
    }

    [Fact]
    public void A_paragraph_separator_ends_a_paragraph_that_is_resolved_on_its_own()
    {
        // P1 (#1607): the full stop between two Hebrew letters on either side of a line feed stays left-to-right.
        var text = "a \u05d0.\n\u05d0 b";
        var levels = new byte[text.Length];

        var paragraph = new UnicodeBidiResolver().ResolveLevels(text, TextDirection.Ltr, levels);

        Assert.Equal(0, paragraph);
        Assert.Equal([0, 0, 1, 0, 0, 1, 0, 0], levels);
    }

    // Compares the levels per code point (x: removed by X9, not compared) and the visual order of the kept code points.
    private static string? Check(UnicodeBidiResolver resolver, string text, TextDirection? direction, byte? paragraphLevel,
        string[] expectedLevels, string[] expectedOrder)
    {
        var units = new byte[text.Length];
        var paragraph = resolver.ResolveLevels(text, direction, units);
        if (paragraphLevel is { } expectedParagraph && paragraph != expectedParagraph)
        {
            return $"paragraph level {paragraph}, expected {expectedParagraph}";
        }

        var actual = new List<byte>();
        for (var i = 0; i < text.Length; i += char.IsHighSurrogate(text[i]) ? 2 : 1)
        {
            actual.Add(units[i]);
        }

        var kept = new List<int>();
        var keptLevels = new List<byte>();
        for (var i = 0; i < expectedLevels.Length; i++)
        {
            if (expectedLevels[i] == "x")
            {
                continue;
            }

            if (actual[i] != byte.Parse(expectedLevels[i], CultureInfo.InvariantCulture))
            {
                return $"levels {string.Join(' ', actual)}, expected {string.Join(' ', expectedLevels)}";
            }

            kept.Add(i);
            keptLevels.Add(actual[i]);
        }

        var visual = BidiReordering.VisualOrder(keptLevels.ToArray()).Select(k => kept[k].ToString(CultureInfo.InvariantCulture));
        return visual.SequenceEqual(expectedOrder) ? null : $"order {string.Join(' ', visual)}, expected {string.Join(' ', expectedOrder)}";
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", name);
}
