using System.Text.Json;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>The harness status of a testharness.js page (testharness.js numbering).</summary>
internal enum HarnessStatus
{
    Ok = 0,
    Error = 1,
    Timeout = 2,
    PreconditionFailed = 3,
}

/// <summary>The status of one subtest (testharness.js numbering).</summary>
internal enum SubtestStatus
{
    Pass = 0,
    Fail = 1,
    Timeout = 2,
    NotRun = 3,
    PreconditionFailed = 4,
}

internal sealed record Subtest(string Name, SubtestStatus Status, string? Message);

/// <summary>
/// The result of one testharness.js page, as the vendored <c>resources/testharnessreport.js</c> writes it to the console:
/// one line, <see cref="Marker"/> followed by JSON with the harness status and every subtest.
/// </summary>
internal sealed record TestharnessResult(HarnessStatus Status, string? Message, IReadOnlyList<Subtest> Subtests)
{
    public const string Marker = "wpt-testharness-result ";

    /// <summary>The marker of the line testharnessreport.js writes for each subtest as soon as it finishes.</summary>
    public const string SubtestMarker = "wpt-testharness-subtest ";

    public int Passed => Subtests.Count(subtest => subtest.Status == SubtestStatus.Pass);

    /// <summary>
    /// The subtests the page counts for: all reported ones; a page whose harness failed (error, timeout) before it reported
    /// any subtest counts as one failed subtest, so a broken page is not invisible in the total.
    /// </summary>
    public int Total => Subtests.Count == 0 && Status != HarnessStatus.Ok ? 1 : Subtests.Count;

    /// <summary>
    /// The page did not report within the runner's time per page: a timeout with the subtests it reported before (the JSON
    /// of their <see cref="SubtestMarker"/> lines; an unreadable one is left out, #1647).
    /// </summary>
    public static TestharnessResult PageTimeout(TimeSpan timeout, IEnumerable<string> subtests)
    {
        var reported = new List<Subtest>();
        foreach (var subtest in subtests)
        {
            try
            {
                using var json = JsonDocument.Parse(subtest);
                reported.Add(ReadSubtest(json.RootElement));
            }
            catch (Exception exception) when (exception is JsonException or InvalidOperationException)
            {
            }
        }

        return new(HarnessStatus.Timeout, $"no result within {timeout.TotalSeconds:0} s", reported);
    }

    /// <summary>The page could not be run (load failure, engine fault): a harness error with that message.</summary>
    public static TestharnessResult PageError(string message) => new(HarnessStatus.Error, message, []);

    /// <summary>
    /// The result line of a page whose testharness.js threw before it could report: a harness error with the subtests
    /// that finished before (the JSON of their <see cref="SubtestMarker"/> lines; an unreadable one is left out).
    /// </summary>
    public static string HarnessCrashLine(string message, IEnumerable<string> subtests)
    {
        var tests = new List<JsonElement>();
        foreach (var subtest in subtests)
        {
            try
            {
                using var json = JsonDocument.Parse(subtest);
                tests.Add(json.RootElement.Clone());
            }
            catch (JsonException)
            {
            }
        }

        return Marker + JsonSerializer.Serialize(new { status = (int)HarnessStatus.Error, message, tests });
    }

    /// <summary>
    /// The result in a console line, or null when the line is not a result line. A result line whose JSON cannot be read
    /// is a harness error.
    /// </summary>
    private static Subtest ReadSubtest(JsonElement test) => new(
        test.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString()! : string.Empty,
        (SubtestStatus)ReadStatus(test, maximum: (int)SubtestStatus.PreconditionFailed, unknown: (int)SubtestStatus.Fail),
        Text(test));

    public static TestharnessResult? Parse(string consoleText)
    {
        if (!consoleText.StartsWith(Marker, StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            using var json = JsonDocument.Parse(consoleText[Marker.Length..]);
            var root = json.RootElement;
            var subtests = new List<Subtest>();
            if (root.TryGetProperty("tests", out var tests) && tests.ValueKind == JsonValueKind.Array)
            {
                foreach (var test in tests.EnumerateArray())
                {
                    subtests.Add(ReadSubtest(test));
                }
            }

            return new TestharnessResult(
                (HarnessStatus)ReadStatus(root, maximum: (int)HarnessStatus.PreconditionFailed, unknown: (int)HarnessStatus.Error),
                Text(root), subtests);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return PageError($"unreadable result: {exception.Message}");
        }
    }

    private static int ReadStatus(JsonElement element, int maximum, int unknown) =>
        element.TryGetProperty("status", out var status) && status.ValueKind == JsonValueKind.Number
            && status.TryGetInt32(out var value) && value >= 0 && value <= maximum
            ? value
            : unknown;

    private static string? Text(JsonElement element) =>
        element.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null;
}
