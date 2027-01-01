using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ManagedWebEngine.Conformance.Gate;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>The result of one Acid3 subtest (pass, fail or not run) and the message the page logged for a failed one.</summary>
internal sealed record Acid3Subtest(string Result, string Message);

/// <summary>The state of the Acid3 page: how many subtests ran (<see cref="Index"/>) of <see cref="Total"/>, the score and its log.</summary>
internal sealed record Acid3State(int Index, int Total, int Score, string Log);

/// <summary>
/// The Acid3 step (#1603): loads the vendored test (<c>test.html</c>) from the local static server, waits until its timer
/// has run every subtest or <see cref="TimeLimit"/> has passed, reads the score and the failed subtests from the page's own
/// variables, and writes the report section, the results per subtest and a screenshot of the final view. Never fails on a
/// failing Acid3; with <c>--gate</c> a subtest of the baseline's list that no longer passes is a regression.
/// </summary>
internal static partial class Acid3
{
    public const string TestPng = "acid3.png";

    /// <summary>The page Acid3 runs.</summary>
    public const string Page = "test.html";

    /// <summary>The fixed time a run may take: Acid3 itself gives a subtest that waits for its support files 5 s.</summary>
    public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(90);

    /// <summary>What the runner evaluates in the page: its own globals, as one JSON string.</summary>
    internal const string StateScript =
        "(typeof tests === 'undefined' || typeof index === 'undefined') ? null : JSON.stringify({ index: index, total: tests.length, score: score, log: log })";

    public static async Task<int> RunAsync(string acid3Folder, string resultsFolder, string screenshotsFolder, int width, int height,
        string baselineFile = "-", GateOptions? gateOptions = null)
    {
        Directory.CreateDirectory(resultsFolder);
        Directory.CreateDirectory(screenshotsFolder);
        using var server = new StaticFileServer(acid3Folder);
        var (state, png, error) = await RunPageAsync(server.BaseUrl + Page, width, height);
        if (png is not null)
        {
            await File.WriteAllBytesAsync(Path.Combine(screenshotsFolder, TestPng), png);
        }

        var total = state?.Total ?? 100;
        var subtests = Results(state, total);
        var line = Line(state, error);
        var section = new StringBuilder()
            .Append("## Acid3\n\n")
            .Append(line).Append("\n\n")
            .Append(CultureInfo.InvariantCulture, $"`{Page}` of `tests/data/acid/acid3` from the local server (no network), at {width}x{height}, scale 1, ")
            .Append(CultureInfo.InvariantCulture, $"read once every subtest ran or after {TimeLimit.TotalSeconds:0} s. A failing Acid3 does not fail the run. ")
            .Append("Per subtest: `acid3/results.tsv`; the causes of the failures: `tests/data/acid/acid3/README.md`, \"Current state\".\n\n");
        var notPassed = subtests.Where(entry => entry.Value.Result != BaselineGate.Pass).ToList();
        if (notPassed.Count > 0)
        {
            section.Append("| Subtest | Result | Message |\n|---|---|---|\n");
            foreach (var (test, (result, message)) in notPassed)
            {
                section.Append(CultureInfo.InvariantCulture, $"| {test} | {result} | {message.Replace("|", "\\|", StringComparison.Ordinal)} |\n");
            }

            section.Append('\n');
        }

        section.Append(File.Exists(Path.Combine(screenshotsFolder, TestPng))
            ? $"Final view: `screenshots/acid/{TestPng}`\n\n![Acid3 final view](screenshots/acid/{TestPng})\n\n"
            : $"Final view: `screenshots/acid/{TestPng}` not written.\n\n");

        var tsv = new StringBuilder("test\tresult\tmessage\n");
        foreach (var (test, (result, message)) in subtests)
        {
            tsv.Append(test).Append('\t').Append(result).Append('\t').Append(message.ReplaceLineEndings(" ").Replace('\t', ' ')).Append('\n');
        }

        // Complete only when every subtest ran: a run the time limit or an engine fault ended early writes no baseline.
        var results = subtests.ToDictionary(entry => entry.Key, entry => entry.Value.Result, StringComparer.Ordinal);
        var (gateSection, exitCode) = BaselineGate.Finish(gateOptions ?? GateOptions.None, baselineFile, resultsFolder, results, _ => true,
            complete: state is { } finished && finished.Index >= finished.Total, state?.Score ?? 0, total);
        section.Append(gateSection);
        File.WriteAllText(Path.Combine(resultsFolder, "results.tsv"), tsv.ToString());
        File.WriteAllText(Path.Combine(resultsFolder, "report-section.md"), section.ToString());
        Console.WriteLine(line);
        return exitCode;
    }

    /// <summary>
    /// The report line: "Acid3: N of 100." once every subtest ran; with the subtests not reached when the time limit or an
    /// engine error (<paramref name="error"/>) ended the run first; "Acid3: did not run (reason)." when the page gave no state.
    /// </summary>
    public static string Line(Acid3State? state, string? error) => state switch
    {
        null => $"Acid3: did not run ({error ?? "no state"}).",
        { Index: var index, Total: var total } when index < total => string.Create(CultureInfo.InvariantCulture,
            $"Acid3: {state.Score} of {total} ({total - index} subtests not reached: {error ?? $"the time limit of {TimeLimit.TotalSeconds:0} s passed"})."),
        _ => string.Create(CultureInfo.InvariantCulture, $"Acid3: {state.Score} of {state.Total}."),
    };

    /// <summary>
    /// The failed subtests of the page's log by number, with their message: its lines "Test NN failed: message" (a subtest
    /// that passed slowly logs "passed, but took", which is no failure).
    /// </summary>
    public static SortedDictionary<int, string> Failures(string log)
    {
        var failures = new SortedDictionary<int, string>();
        foreach (Match match in FailedLine().Matches(log))
        {
            failures[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] = match.Groups[2].Value.Trim();
        }

        return failures;
    }

    /// <summary>
    /// The result of every subtest ("test 00" to "test 99"): passed, failed (named in the log, with its message), or not run (not reached
    /// before the time limit, or every one when the page gave no state).
    /// </summary>
    public static SortedDictionary<string, Acid3Subtest> Results(Acid3State? state, int total)
    {
        var failures = state is null ? [] : Failures(state.Log);
        var results = new SortedDictionary<string, Acid3Subtest>(StringComparer.Ordinal);
        for (var i = 0; i < total; i++)
        {
            results[string.Create(CultureInfo.InvariantCulture, $"test {i:00}")] =
                state is null || i >= state.Index ? new Acid3Subtest(BaselineGate.NotRun, string.Empty)
                : failures.TryGetValue(i, out var message) ? new Acid3Subtest(BaselineGate.Fail, message)
                : new Acid3Subtest(BaselineGate.Pass, string.Empty);
        }

        return results;
    }

    /// <summary>Reads <see cref="StateScript"/>'s answer: the JSON of the string it returned, or null before the page's script ran.</summary>
    public static Acid3State? ParseState(string? json)
    {
        if (json is null || json == "null" || JsonSerializer.Deserialize<string>(json) is not { } text)
        {
            return null;
        }

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        return new Acid3State(root.GetProperty("index").GetInt32(), root.GetProperty("total").GetInt32(), root.GetProperty("score").GetInt32(),
            root.GetProperty("log").GetString() ?? string.Empty);
    }

    /// <summary>
    /// Runs the page in a headless engine without network (every request but the loopback ones goes to a closed port) and
    /// reads its state each time a frame comes and at least every 100 ms, until every subtest ran or the time limit passed.
    /// The screenshot is the last frame the engine sent before the end.
    /// </summary>
    private static async Task<(Acid3State? State, byte[]? Png, string? Error)> RunPageAsync(string url, int width, int height)
    {
        await using var connection = HeadlessEngine.Start(ownScriptEngine: RenderWorker.OwnScriptEngine);
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        await connection.SendAsync(new CreatePage(page, width, height, 1f, new ProxySettings(ProxyScheme.Http, "127.0.0.1", 9)));
        await connection.SendAsync(new Navigate(page, navigation, url));
        using var limit = new CancellationTokenSource(TimeLimit);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
        var polling = Task.Run(async () =>
        {
            for (long request = 1; !stop.IsCancellationRequested; request++)
            {
                await Task.Delay(100, stop.Token);
                await connection.SendAsync(new EvaluateScript(page, request, StateScript, ReturnByValue: true, AwaitPromise: false, null), stop.Token);
            }
        });
        Acid3State? state = null;
        (byte[] Pixels, int Width, int Height, int Stride)? frame = null;
        string? error = null;
        var finished = false;
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(limit.Token))
            {
                switch (message)
                {
                    case ScriptEvaluated { Result.Json: var json, Exception: null }:
                        state = ParseState(json) ?? state;
                        // The last subtest's frame: the score is drawn when the last subtest ran; the page changes nothing after it.
                        if (state is { } current && current.Index >= current.Total)
                        {
                            finished = true;
                        }

                        break;
                    case NavigationFailed failed when failed.Navigation == navigation:
                        error = $"{failed.Error}: {failed.Message}";
                        break;
                    case EngineFault fault:
                        error = $"Engine fault: {fault.Message}";
                        break;
                    case FrameReady ready:
                        frame = (connection.Frames.GetPixels(ready.Buffer).ToArray(), ready.Width, ready.Height, ready.Buffer.Stride);
                        await connection.SendAsync(new FrameAck(page, ready.FrameId));
                        break;
                    // Acid3's report() (a click on the "A") is never triggered; a dialog would get its default at once.
                    case JavaScriptDialogRequested dialog:
                        await connection.SendAsync(new JavaScriptDialogClosed(page, dialog.RequestId, Accepted: true, null));
                        break;
                }

                if (finished || error is not null)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        {
        }

        await stop.CancelAsync();
        try
        {
            await polling;
        }
        catch (OperationCanceledException)
        {
        }

        var png = frame is { } last ? PngEncoder.Encode(last.Pixels, last.Width, last.Height, last.Stride) : null;
        return (state, png, state is null ? error ?? "the page gave no state within the time limit" : error);
    }

    [GeneratedRegex(@"^Test (\d+) failed: (.*)$", RegexOptions.Multiline)]
    private static partial Regex FailedLine();
}
