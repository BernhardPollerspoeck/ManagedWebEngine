using System.Globalization;

namespace ManagedWebEngine.Conformance.History;

/// <summary>
/// The content of a suite's <c>baseline.txt</c>: the passed count and, since #1189, the number of tests it counts against
/// (<c>1704 of 1890</c>). Older baselines hold only the passed count; their <see cref="Total"/> is null.
/// </summary>
internal sealed record Baseline(int Passed, int? Total)
{
    /// <summary>Parses <c>&lt;passed&gt;</c> or <c>&lt;passed&gt; of &lt;total&gt;</c>; null when the text is neither.</summary>
    public static Baseline? Parse(string text)
    {
        var parts = text.Split((char[])[' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var passed))
        {
            return null;
        }

        if (parts.Length == 1)
        {
            return new Baseline(passed, null);
        }

        if (parts is [_, "of", var totalText] && int.TryParse(totalText, NumberStyles.None, CultureInfo.InvariantCulture, out var total)
            && total > 0 && passed <= total)
        {
            return new Baseline(passed, total);
        }

        return null;
    }
}
