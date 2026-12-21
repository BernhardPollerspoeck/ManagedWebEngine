namespace ManagedWebEngine.Conformance.Gate;

/// <summary>
/// The list of the tests that passed in a baseline (<c>baseline.txt</c> → <c>baseline-passed.txt</c> next to it): one test
/// id per line, sorted ordinally, so a diff shows each test that starts or stops passing as one line.
/// </summary>
public static class TestList
{
    /// <summary>The list next to a baseline file: <c>baseline-il.txt</c> → <c>baseline-il-passed.txt</c>.</summary>
    public static string PathOf(string baselineFile) =>
        Path.Combine(Path.GetDirectoryName(baselineFile) ?? string.Empty, Path.GetFileNameWithoutExtension(baselineFile) + "-passed.txt");

    /// <summary>The ids of a list file (empty lines and lines starting with # left out); null when the file does not exist.</summary>
    public static IReadOnlySet<string>? Read(string file) => File.Exists(file)
        ? File.ReadLines(file).Where(line => line.Length > 0 && line[0] != '#').ToHashSet(StringComparer.Ordinal)
        : null;

    /// <summary>Writes the ids sorted ordinally, one per line, with \n line ends.</summary>
    public static void Write(string file, IEnumerable<string> ids) =>
        File.WriteAllText(file, string.Concat(ids.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(id => id + "\n")));

    /// <summary>
    /// Writes the count line (<c>passed of total</c>) as the baseline file's first line and keeps the lines after it (the
    /// parser baseline's notes); creates the file when it does not exist.
    /// </summary>
    public static void WriteCount(string baselineFile, int passed, int total)
    {
        var rest = File.Exists(baselineFile) ? File.ReadAllLines(baselineFile).Skip(1) : [];
        File.WriteAllText(baselineFile, string.Concat(new[] { $"{passed} of {total}" }.Concat(rest).Select(line => line + "\n")));
    }
}
