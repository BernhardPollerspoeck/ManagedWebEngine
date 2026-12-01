using System.Diagnostics;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Conformance.Wpt;

/// <summary>A rendered page: the PNG, or why there is none (<see cref="TimedOut"/>: no frame within the per-page time).</summary>
internal sealed record Rendering(byte[]? Png, string? Error, bool TimedOut);

/// <summary>
/// Renders pages in a child process of this program (<c>--worker</c>), one URL per line on stdin, one result line on
/// stdout. A page that hangs the engine cannot be cancelled inside the process (layout runs on the engine thread), so on
/// a timeout the child is killed and the next page starts a new one.
/// </summary>
internal sealed class RenderWorker(string folder, TimeSpan timeout) : IDisposable
{
    private Process? _process;

    public async Task<Rendering> RenderAsync(string url)
    {
        _process ??= Start(folder);
        using var cancel = new CancellationTokenSource(timeout);
        try
        {
            await _process.StandardInput.WriteLineAsync(url.AsMemory(), cancel.Token);
            await _process.StandardInput.FlushAsync(cancel.Token);
            while (await _process.StandardOutput.ReadLineAsync(cancel.Token) is { } line)
            {
                if (line.StartsWith("ok\t", StringComparison.Ordinal))
                {
                    var path = line[3..];
                    var png = await File.ReadAllBytesAsync(path, CancellationToken.None);
                    File.Delete(path);
                    return new Rendering(png, null, TimedOut: false);
                }

                if (line.StartsWith("error\t", StringComparison.Ordinal))
                {
                    return new Rendering(null, line[6..], TimedOut: false);
                }
            }

            Stop();
            return new Rendering(null, "the render process ended", TimedOut: false);
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            Stop();
            return new Rendering(null, $"no frame within {timeout.TotalSeconds:0} s", TimedOut: true);
        }
        catch (IOException exception)
        {
            Stop();
            return new Rendering(null, $"the render process failed: {exception.Message}", TimedOut: false);
        }
    }

    public void Dispose() => Stop();

    /// <summary>The child side: renders each URL read from stdin at 800×600, scale 1, and answers on stdout.</summary>
    public static async Task<int> RunAsync(string folder, int width, int height)
    {
        Directory.CreateDirectory(folder);
        var output = Console.Out;
        // Only result lines go to stdout; anything else the engine might print goes to stderr.
        Console.SetOut(Console.Error);
        var count = 0;
        while (await Console.In.ReadLineAsync() is { } url)
        {
            var path = Path.Combine(folder, $"{Environment.ProcessId}-{count++}.png");
            string line;
            try
            {
                var result = await HeadlessRenderer.RenderToPngAsync(url, width, height, 1f, fullPage: false, path);
                line = result.Succeeded ? "ok\t" + path : "error\t" + result.Error;
            }
            catch (Exception exception)
            {
                line = $"error\texception: {exception.GetType().Name}: {exception.Message}";
            }

            await output.WriteLineAsync(line.ReplaceLineEndings(" "));
            await output.FlushAsync();
        }

        return 0;
    }

    private static Process Start(string folder)
    {
        var self = Environment.ProcessPath!;
        var start = new ProcessStartInfo(self)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (Path.GetFileNameWithoutExtension(self) == "dotnet")
        {
            start.ArgumentList.Add(typeof(RenderWorker).Assembly.Location);
        }

        start.ArgumentList.Add("--worker");
        start.ArgumentList.Add(folder);
        var process = Process.Start(start)!;
        process.ErrorDataReceived += (_, _) => { };
        process.BeginErrorReadLine();
        return process;
    }

    private void Stop()
    {
        if (_process is null)
        {
            return;
        }

        try
        {
            _process.Kill(entireProcessTree: true);
            _process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
        }

        _process.Dispose();
        _process = null;
    }
}
