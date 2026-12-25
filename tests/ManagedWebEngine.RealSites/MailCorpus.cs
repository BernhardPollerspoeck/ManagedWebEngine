using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using SkiaSharp;

namespace ManagedWebEngine.RealSites;

/// <summary>
/// A mail in the engine's mail mode (#1491): whether it was shown (Problem null) or why not (a fault, a crash, no load within
/// the timeout), the requests the local server counted before the release (must be none), the engine's report of blocked loads
/// (count and origins), the origins the server saw after the release, the cid: parts the engine asked for, and both
/// screenshots relative to the results folder.
/// </summary>
internal sealed record MailEngineRun(string? Problem, IReadOnlyList<string> RequestsBeforeRelease, int BlockedCount,
    IReadOnlyList<string> BlockedOrigins, IReadOnlyList<string> OriginsAfterRelease, int RequestsAfterRelease,
    IReadOnlyList<string> CidAsked, string? BlockedScreenshot, string? AllowedScreenshot);

/// <summary>A mail in Chromium (the same HTML, cid: parts as data: URLs): both screenshots, or why it did not run.</summary>
internal sealed record MailChromiumRun(string? Problem, string? BlockedScreenshot, string? AllowedScreenshot);

/// <summary>A mail of the corpus in both browsers, the similarity of both states and the verdict.</summary>
internal sealed record MailResult(string Name, string Kind, string Subject, MailEngineRun Engine, MailChromiumRun Chromium,
    double? BlockedSimilarity, double? AllowedSimilarity, IReadOnlyList<string> Reasons)
{
    public bool Passed => Reasons.Count == 0;
}

/// <summary>
/// The mail corpus check (#1491, acceptance criterion D of release 1): every .eml of the corpus folder taken apart (HTML part,
/// cid: parts), shown from the string (LoadHtml) in a page in mail mode whose every request goes through a local server that
/// counts them (the page's HTTP proxy) and answers with made-up content (<see cref="RemoteResponse"/>), the cid: parts
/// answered as the host; a screenshot before and after the release of remote content, and the same HTML in Chromium in both
/// states (scripts off, remote loads refused, then answered by the same made-up content). Writes <c>report.md</c> and
/// <c>results.json</c> with a verdict per mail (<see cref="Judge"/>); the program's exit code is 1 when a mail fails.
/// </summary>
internal static partial class MailCorpus
{
    /// <summary>The viewport of a mail: the width of a reading pane, so very wide mails overflow as they would there.</summary>
    public const int Width = 800;

    public const int Height = 1000;

    /// <summary>The lowest similarity to Chromium a state may have.</summary>
    public const double MinSimilarity = 0.85;

    /// <summary>The style sheet every remote .css gets: it shows the elements of class remote-banner the mails hide.</summary>
    public const string RemoteStyleSheet = ".remote-banner { display: block !important; background: #1f6f8b; color: #ffffff; padding: 8px; }";

    /// <summary>
    /// The made-up answer of the local server to a remote request, the same for both browsers: an image (png, jpg, jpeg, gif,
    /// webp) is a PNG of one colour from the URL (a stable hash), as large as a "<c>WIDTHxHEIGHT</c>" in its path says (else
    /// 1×1, a tracking pixel), a .css is <see cref="RemoteStyleSheet"/>; everything else (fonts, pages) is 404.
    /// </summary>
    public static (int Status, string? ContentType, byte[] Body) RemoteResponse(Uri url)
    {
        var path = url.AbsolutePath;
        var extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".webp")
        {
            var size = ImageSize().Match(path);
            var (width, height) = size.Success
                ? (int.Parse(size.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(size.Groups[2].Value, CultureInfo.InvariantCulture))
                : (1, 1);
            var hash = 2166136261u;
            foreach (var c in url.Host + path)
            {
                hash = (hash ^ c) * 16777619u;
            }

            return (200, "image/png", Png(Math.Clamp(width, 1, 2000), Math.Clamp(height, 1, 2000),
                new SKColor((byte)(hash >> 16), (byte)(hash >> 8), (byte)hash)));
        }

        return extension == ".css" ? (200, "text/css", Encoding.UTF8.GetBytes(RemoteStyleSheet)) : (404, null, []);
    }

    /// <summary>The origin of a request the server got as the page's proxy: absolute form (http) or a CONNECT (https).</summary>
    public static string? ProxyOrigin(ReceivedRequest request)
    {
        if (request.Method == "CONNECT")
        {
            var host = request.Target.EndsWith(":443", StringComparison.Ordinal) ? request.Target[..^4] : request.Target;
            return "https://" + host;
        }

        return Uri.TryCreate(request.Target, UriKind.Absolute, out var url) && url.Scheme is "http" or "https"
            ? url.GetLeftPart(UriPartial.Authority)
            : null;
    }

    /// <summary>
    /// The verdict's rules, in this order; the mail passes when none applies (the reasons it fails otherwise):
    /// 1. the engine showed the mail (no fault, no crash, loaded within the timeout);
    /// 2. before the release the server counted no request at all;
    /// 3. every origin the server saw after the release is among the blocked origins the engine reported;
    /// 4. when the engine reported blocked loads, at least one request reached the server after the release (the content loaded);
    /// 5. Chromium ran, and in both states both screenshots exist with a similarity of at least <see cref="MinSimilarity"/>.
    /// </summary>
    public static IReadOnlyList<string> Judge(MailEngineRun engine, MailChromiumRun chromium, double? blockedSimilarity, double? allowedSimilarity)
    {
        var reasons = new List<string>();
        if (engine.Problem is { } problem)
        {
            reasons.Add($"engine: {problem}");
        }

        if (engine.RequestsBeforeRelease.Count > 0)
        {
            reasons.Add($"{engine.RequestsBeforeRelease.Count} requests before the release ({string.Join(", ", engine.RequestsBeforeRelease.Take(3))})");
        }

        var unreported = engine.OriginsAfterRelease.Except(engine.BlockedOrigins, StringComparer.Ordinal).ToList();
        if (unreported.Count > 0)
        {
            reasons.Add($"origins not reported as blocked: {string.Join(", ", unreported)}");
        }

        if (engine.Problem is null && engine.BlockedCount > 0 && engine.RequestsAfterRelease == 0)
        {
            reasons.Add($"{engine.BlockedCount} blocked loads, but no request after the release");
        }

        if (chromium.Problem is { } other)
        {
            reasons.Add($"no comparison: {other}");
            return reasons;
        }

        foreach (var (state, similarity) in new[] { ("blocked", blockedSimilarity), ("released", allowedSimilarity) })
        {
            if (similarity is null)
            {
                if (engine.Problem is null)
                {
                    reasons.Add($"{state}: no screenshot to compare");
                }
            }
            else if (similarity < MinSimilarity)
            {
                reasons.Add($"{state}: similarity {Summary.Percent(similarity)} below {Summary.Percent(MinSimilarity).TrimStart('~')}");
            }
        }

        return reasons;
    }

    public static async Task<IReadOnlyList<MailResult>> RunAsync(string corpusFolder, string resultsFolder, RunOptions options)
    {
        Directory.CreateDirectory(resultsFolder);
        var total = Stopwatch.StartNew();
        var (chromium, chromiumError) = await ChromiumRunner.TryStartAsync();
        if (chromium is null)
        {
            Console.WriteLine($"Chromium not available: {chromiumError}");
        }

        var chromiumVersion = chromium?.Version;
        var results = new List<MailResult>();
        try
        {
            foreach (var file in Directory.GetFiles(corpusFolder, "*.eml").Order(StringComparer.Ordinal))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                var kind = name.Split('-')[0];
                MailMessage mail;
                try
                {
                    mail = MailMessage.Parse(await File.ReadAllBytesAsync(file));
                }
                catch (Exception exception) when (exception is FormatException or ArgumentException or DecoderFallbackException)
                {
                    var unreadable = new MailEngineRun($"the mail cannot be read: {exception.Message}", [], 0, [], [], 0, [], null, null);
                    results.Add(new MailResult(name, kind, "", unreadable, new MailChromiumRun("not run", null, null), null, null,
                        Judge(unreadable, new MailChromiumRun("not run", null, null), null, null)));
                    continue;
                }

                Directory.CreateDirectory(Path.Combine(resultsFolder, name));
                var engine = await RunEngineAsync(mail, name, resultsFolder, options);
                var other = chromium is null
                    ? new MailChromiumRun($"Chromium not available: {chromiumError}", null, null)
                    : await chromium.RunMailAsync(mail.HtmlWithDataUrls(), name, resultsFolder, options);
                double? Compare(string? ours, string? theirs) => ours is not null && theirs is not null
                    ? Similarity.ComparePngFiles(Path.Combine(resultsFolder, ours), Path.Combine(resultsFolder, theirs))
                    : null;
                var blocked = Compare(engine.BlockedScreenshot, other.BlockedScreenshot);
                var allowed = Compare(engine.AllowedScreenshot, other.AllowedScreenshot);
                var result = new MailResult(name, kind, mail.Subject, engine, other, blocked, allowed, Judge(engine, other, blocked, allowed));
                results.Add(result);
                Console.WriteLine($"{name}: {(result.Passed ? "passed" : "failed: " + string.Join("; ", result.Reasons))}");
            }
        }
        finally
        {
            if (chromium is not null)
            {
                await chromium.DisposeAsync();
            }
        }

        var date = DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var json = new
        {
            Date = date,
            Width,
            Height,
            MinSimilarity,
            DurationSeconds = Math.Round(total.Elapsed.TotalSeconds, 1),
            Chromium = new { Version = chromiumVersion, NotAvailable = chromiumError },
            Passed = results.Count(result => result.Passed),
            Failed = results.Count(result => !result.Passed),
            Mails = results.Select(result => new
            {
                result.Name,
                result.Kind,
                result.Subject,
                result.Passed,
                result.Reasons,
                result.BlockedSimilarity,
                result.AllowedSimilarity,
                ManagedWebEngine = result.Engine,
                result.Chromium,
            }),
        };
        var jsonOptions = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        jsonOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "results.json"), JsonSerializer.Serialize(json, jsonOptions));
        await File.WriteAllTextAsync(Path.Combine(resultsFolder, "report.md"), Report(results, chromiumVersion, chromiumError, options, date, total.Elapsed));
        return results;
    }

    /// <summary>
    /// The report: a table of every mail with its verdict, the requests before the release, the blocked origins, both
    /// similarities and the reasons; the rules; then per mail both states of both browsers side by side.
    /// </summary>
    public static string Report(IReadOnlyList<MailResult> results, string? chromiumVersion, string? chromiumError, RunOptions options,
        string date, TimeSpan duration)
    {
        var passed = results.Count(result => result.Passed);
        var text = new StringBuilder("# Mail corpus in mail mode\n\n")
            .Append(CultureInfo.InvariantCulture, $"{results.Count} mails: **{passed} passed**, **{results.Count - passed} failed**. ")
            .Append(CultureInfo.InvariantCulture, $"Requests before the release, all mails together: **{results.Sum(r => r.Engine.RequestsBeforeRelease.Count)}**. ")
            .Append(chromiumError is null ? $"Chromium {chromiumVersion}. " : $"Chromium: not run ({chromiumError}). ")
            .Append(CultureInfo.InvariantCulture, $"Took {duration.TotalMinutes:0.0} min ({date}).\n\n")
            .Append("| Mail | Kind | Verdict | Requests before release | Blocked loads | Blocked origins | Requests after release | Similarity blocked | Similarity released | Reasons |\n")
            .Append("|---|---|---|---:|---:|---|---:|---:|---:|---|\n");
        foreach (var result in results)
        {
            text.Append(CultureInfo.InvariantCulture, $"| [{result.Name}](#{result.Name}) | {result.Kind} | {(result.Passed ? "passed" : "**failed**")} | ")
                .Append(CultureInfo.InvariantCulture, $"{result.Engine.RequestsBeforeRelease.Count} | {result.Engine.BlockedCount} | ")
                .Append(Summary.Cell(result.Engine.BlockedOrigins.Count == 0 ? "-" : string.Join(", ", result.Engine.BlockedOrigins))).Append(" | ")
                .Append(CultureInfo.InvariantCulture, $"{result.Engine.RequestsAfterRelease} | {Summary.Percent(result.BlockedSimilarity)} | {Summary.Percent(result.AllowedSimilarity)} | ")
                .Append(Summary.Cell(string.Join("; ", result.Reasons))).Append(" |\n");
        }

        text.Append('\n')
            .Append(CultureInfo.InvariantCulture, $"Each mail (its HTML part, the cid: parts answered as the host) from the string in a fresh headless ManagedWebEngine page in mail mode at {Width}×{Height}, scale 1, ")
            .Append("every request of the page through a local server as its HTTP proxy, which counts them and answers remote images with a PNG of one colour (its size from a WIDTHxHEIGHT in the path, else 1×1), style sheets with one rule, and everything else with 404; https is counted (CONNECT) and refused. ")
            .Append(CultureInfo.InvariantCulture, $"After the load (timeout {options.SiteTimeout.TotalSeconds:0} s) the page settles {options.Settle.TotalSeconds:0.#} s, then the first screen is taken (blocked), the host releases remote content, and after the next load and settle the first screen is taken again (released). ")
            .Append("Chromium shows the same HTML with scripts off and the cid: parts as data: URLs: blocked with every request refused, released with the same answers as the server's. ")
            .Append(CultureInfo.InvariantCulture, $"Similarity: the share of {Similarity.BlockSize}×{Similarity.BlockSize} px blocks of both first screens whose mean colours differ by at most {Similarity.Tolerance} of 255.\n\n")
            .Append("A mail **passes** when: the engine showed it; the server counted no request before the release; every origin the server saw after the release is among the blocked origins the engine reported; ")
            .Append(CultureInfo.InvariantCulture, $"blocked loads were followed by requests after the release; and Chromium ran and both states are at least {Summary.Percent(MinSimilarity).TrimStart('~')} alike. ")
            .Append("The run's exit code is 1 when a mail fails. All numbers: `results.json`.\n");

        foreach (var result in results)
        {
            text.Append(CultureInfo.InvariantCulture, $"\n## {result.Name}\n\n{Summary.Cell(result.Subject)} ({result.Kind}) — {(result.Passed ? "passed" : "**failed**")}")
                .Append(result.Passed ? "" : ": " + Summary.Cell(string.Join("; ", result.Reasons)))
                .Append("\n\n")
                .Append(CultureInfo.InvariantCulture, $"cid: parts asked for: {(result.Engine.CidAsked.Count == 0 ? "none" : string.Join(", ", result.Engine.CidAsked))}.\n\n")
                .Append("| State | ManagedWebEngine | Chromium | Similarity |\n|---|---|---|---:|\n")
                .Append(CultureInfo.InvariantCulture, $"| blocked | {Image(result.Name, "ManagedWebEngine", result.Engine.BlockedScreenshot)} | {Image(result.Name, "Chromium", result.Chromium.BlockedScreenshot)} | {Summary.Percent(result.BlockedSimilarity)} |\n")
                .Append(CultureInfo.InvariantCulture, $"| released | {Image(result.Name, "ManagedWebEngine", result.Engine.AllowedScreenshot)} | {Image(result.Name, "Chromium", result.Chromium.AllowedScreenshot)} | {Summary.Percent(result.AllowedSimilarity)} |\n");
        }

        return text.ToString();
    }

    private static string Image(string mail, string browser, string? path) =>
        path is null ? "no screenshot" : $"![{mail} in {browser}]({path.Replace('\\', '/')})";

    /// <summary>One mail in a fresh in-process engine, in mail mode, behind the counting server.</summary>
    private static async Task<MailEngineRun> RunEngineAsync(MailMessage mail, string name, string resultsFolder, RunOptions options)
    {
        await using var server = LocalHttpServer.Respond(request =>
        {
            if (request.Method == "CONNECT" || ProxyOrigin(request) is null || !Uri.TryCreate(request.Target, UriKind.Absolute, out var url))
            {
                return LocalHttpServer.Response("HTTP/1.1 502 Bad Gateway", string.Empty);
            }

            var (status, contentType, body) = RemoteResponse(url);
            return status == 200
                ? LocalHttpServer.Response("HTTP/1.1 200 OK", body, ("Content-Type", contentType!))
                : LocalHttpServer.Response("HTTP/1.1 404 Not Found", string.Empty);
        });
        using var timeout = new CancellationTokenSource(options.SiteTimeout * 2);
        var cancellation = timeout.Token;
        var page = new PageId(1);
        var cidAsked = new SortedSet<string>(StringComparer.Ordinal);
        RemoteContentBlocked? blocked = null;
        string[] before = [];
        string? blockedPath = null;
        string? problem = null;
        var released = false;
        var waitingForFrame = false;
        DateTime? settleUntil = null;
        await using var connection = HeadlessEngine.Start(useSystemFonts: true);
        await using var messages = connection.ReadMessagesAsync(cancellation).GetAsyncEnumerator(cancellation);
        try
        {
            await connection.SendAsync(new CreatePage(page, Width, Height, 1f, new ProxySettings(ProxyScheme.Http, "127.0.0.1", server.Port),
                Content: ContentPolicy.Mail), cancellation);
            await connection.SendAsync(new LoadHtml(page, new NavigationId(1), mail.Html), cancellation);
            Task<bool>? next = null;
            while (true)
            {
                next ??= messages.MoveNextAsync().AsTask();
                if (settleUntil is { } until)
                {
                    var wait = until - DateTime.UtcNow;
                    if (wait > TimeSpan.Zero && await Task.WhenAny(next, Task.Delay(wait, cancellation)) != next)
                    {
                        continue;
                    }

                    if (!next.IsCompleted)
                    {
                        // Settled: the same size again makes the engine paint a frame of the page as it is now.
                        settleUntil = null;
                        waitingForFrame = true;
                        await connection.SendAsync(new Resize(page, Width, Height, 1f), cancellation);
                        continue;
                    }
                }

                if (!await next)
                {
                    problem = "the engine ended its messages";
                    break;
                }

                next = null;
                switch (messages.Current)
                {
                    case InlineResourceRequested request:
                        cidAsked.Add(request.Url);
                        var part = request.Url.StartsWith("cid:", StringComparison.OrdinalIgnoreCase)
                            && mail.Parts.TryGetValue(Uri.UnescapeDataString(request.Url[4..]), out var found) ? found : null;
                        await connection.SendAsync(new InlineResourceAnswered(page, request.RequestId, part?.MimeType, part?.Data), cancellation);
                        break;
                    case RemoteContentBlocked report:
                        blocked = report;
                        break;
                    case LoadStateChanged { State: LoadState.Complete }:
                        settleUntil = DateTime.UtcNow + options.Settle;
                        break;
                    case NavigationFailed failed:
                        problem = $"navigation failed: {failed.Message}";
                        break;
                    case EngineFault fault:
                        problem = $"engine fault: {fault.Message}";
                        break;
                    case PageCrashed crashed:
                        problem = $"crash: {crashed.Message}";
                        break;
                    case FrameReady frame:
                        var pixels = connection.Frames.GetPixels(frame.Buffer).ToArray();
                        await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellation);
                        if (!waitingForFrame || settleUntil is not null)
                        {
                            break;
                        }

                        waitingForFrame = false;
                        if (!released)
                        {
                            blockedPath = Path.Combine(name, "blocked-engine.png");
                            await WritePngAsync(pixels, frame.Width, frame.Height, frame.Buffer.Stride, Path.Combine(resultsFolder, blockedPath));
                            lock (server.Received)
                            {
                                before = [.. server.Received.Select(r => $"{r.Method} {r.Target}")];
                            }

                            released = true;
                            await connection.SendAsync(new AllowRemoteContent(page), cancellation);
                            // Without a blocked load the release reloads nothing: the released state is the same page.
                            if (blocked is not { Count: > 0 })
                            {
                                settleUntil = DateTime.UtcNow + options.Settle;
                            }
                        }
                        else
                        {
                            var allowedPath = Path.Combine(name, "released-engine.png");
                            await WritePngAsync(pixels, frame.Width, frame.Height, frame.Buffer.Stride, Path.Combine(resultsFolder, allowedPath));
                            return Finish(problem, allowedPath);
                        }

                        break;
                }

                if (problem is not null)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            problem ??= released ? "no load after the release within the timeout" : "no load within the timeout";
        }

        return Finish(problem, null);

        MailEngineRun Finish(string? problem, string? allowedPath)
        {
            List<ReceivedRequest> all;
            lock (server.Received)
            {
                all = [.. server.Received];
            }

            var after = all.Skip(before.Length).ToList();
            return new MailEngineRun(problem, before, blocked?.Count ?? 0, [.. (blocked?.Origins ?? []).Select(origin => origin.Origin)],
                [.. after.Select(ProxyOrigin).OfType<string>().Distinct().Order(StringComparer.Ordinal)], after.Count, [.. cidAsked],
                blockedPath, allowedPath);
        }
    }

    /// <summary>A PNG of one colour.</summary>
    private static byte[] Png(int width, int height, SKColor colour)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(colour);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static async Task WritePngAsync(byte[] pixels, int width, int height, int stride, string path)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        var target = bitmap.GetPixelSpan();
        for (var y = 0; y < height; y++)
        {
            pixels.AsSpan(y * stride, width * 4).CopyTo(target.Slice(y * bitmap.RowBytes, width * 4));
        }

        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, data.ToArray());
    }

    [GeneratedRegex(@"(\d{1,4})x(\d{1,4})")]
    private static partial Regex ImageSize();
}
