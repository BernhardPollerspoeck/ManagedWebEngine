using System.Diagnostics;
using BenchmarkDotNet.Attributes;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;

namespace ManagedWebEngine.Benchmarks;

/// <summary>
/// The input latency of #1460 on the headless host's engine (1280 × 900): one step is one numbered input and the frame that
/// shows it. "typing" types a character into a textarea of a medium page (key down, text, key up); "wheel" scrolls a long
/// page by 100 px with the wheel (back to the top near the end). The benchmark plays the host: it copies each frame's pixels
/// out of the engine's buffer as WebViewCore does, acknowledges it and reports the drawing with FramePresented. At the end the
/// page's p50 / p95 / max of the engine part (input to FrameReady) and the host part (FrameReady to drawn) go to the console as
/// "// Input latency [case]: …" lines, which tests/run-benchmarks.sh puts into its summary. Measured false sends the same
/// inputs unnumbered (no latency is taken, no FramePresented is sent): the difference of the two means is the measurement's
/// overhead.
/// </summary>
public class InputLatencyBenchmarks
{
    private const int Width = 1280;
    private const int Height = 900;

    // Inputs per call: many, so the page's window of the last 200 samples holds the measured steps rather than the warm-up's.
    private const int Inputs = 100;
    private static readonly PageId Id = new(1);

    private static readonly string Article = string.Concat(Enumerable.Range(0, 60).Select(i =>
        $"<h2>Section {i}</h2><p>Paragraph {i} of a medium page, with <a href=#s{i}>a link</a> and <b>bold</b> text around it.</p>"));

    private static readonly string LongPage = string.Concat(Enumerable.Range(0, 2000).Select(i =>
        $"<p>Paragraph {i} of the long page, with <em>some</em> inline <code>markup</code>.</p>"));

    private static readonly Dictionary<string, string> Cases = new()
    {
        ["typing"] = $"<!DOCTYPE html><body style=margin:8px><textarea style=width:600px;height:200px></textarea>{Article}</body>",
        ["wheel"] = $"<!DOCTYPE html><body>{LongPage}</body>",
    };

    private IEngineConnection _connection = null!;
    private IAsyncEnumerator<EngineMessage> _messages = null!;
    private byte[] _hostCopy = [];
    private long _sequence;
    private int _steps;

    public static IEnumerable<string> CaseNames => Cases.Keys;

    [ParamsSource(nameof(CaseNames))]
    public string Case { get; set; } = "";

    [Params(true, false)]
    public bool Measured { get; set; }

    [GlobalSetup]
    public void Setup() => SetupAsync().GetAwaiter().GetResult();

    private async Task SetupAsync()
    {
        _connection = HeadlessEngine.Start();
        _messages = _connection.ReadMessagesAsync().GetAsyncEnumerator();
        await _connection.SendAsync(new CreatePage(Id, Width, Height, 1));
        await _connection.SendAsync(new Navigate(Id, new NavigationId(1), "data:text/html," + Uri.EscapeDataString(Cases[Case])));
        while (await NextAsync() is not LoadStateChanged { State: LoadState.Complete })
        {
        }

        if (Case == "typing")
        {
            // Focus the textarea (an unnumbered click, not measured).
            await _connection.SendAsync(new PointerInput(Id, PointerAction.Down, 50, 50, MouseButton.Left, MouseButtons.Left, Modifiers.None, 0));
            await _connection.SendAsync(new PointerInput(Id, PointerAction.Up, 50, 50, MouseButton.Left, MouseButtons.None, Modifiers.None, 0));
            await _connection.SendAsync(new TextInput(Id, "x"));
            while (await NextAsync() is not FrameReady)
            {
            }
        }
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        PrintLatencies().GetAwaiter().GetResult();
        _messages.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _connection.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }

    /// <summary>
    /// <see cref="Inputs"/> inputs (numbered if <see cref="Measured"/>), each followed by the frame that shows it, copied and
    /// reported as drawn.
    /// </summary>
    [Benchmark(OperationsPerInvoke = Inputs)]
    public async Task Step()
    {
        for (var i = 0; i < Inputs; i++)
        {
            await InputAsync();
        }
    }

    private async Task InputAsync()
    {
        _steps++;
        // The input that changes the page: the step ends with the first frame that shows it (every input here changes it).
        long changing = 0;
        if (Case == "typing")
        {
            // A newline now and then, and a Backspace instead of a character now and then.
            var key = _steps % 50 == 0 ? "Backspace" : "a";
            var code = key == "a" ? "KeyA" : key;
            await _connection.SendAsync(new KeyInput(Id, KeyAction.Down, key, code, Modifiers.None, false, 0) { Sequence = changing = Next() });
            if (key == "a")
            {
                await _connection.SendAsync(new TextInput(Id, _steps % 40 == 0 ? "\n" : "a") { Sequence = changing = Next() });
            }

            await _connection.SendAsync(new KeyInput(Id, KeyAction.Up, key, code, Modifiers.None, false, 0) { Sequence = Next() });
        }
        else
        {
            // 100 px down per step (the page is far longer than 150 steps), back to the top every 150th.
            var deltaY = _steps % 150 == 0 ? -100_000 : 100;
            await _connection.SendAsync(new WheelInput(Id, 400, 400, 0, deltaY, WheelDeltaMode.Pixel, Modifiers.None, 0) { Sequence = changing = Next() });
        }

        // Unnumbered (changing 0): the next frame, which is the one that shows the input (nothing else changes these pages).
        while (await NextAsync() is not FrameReady { InputSequence: var shown } || shown < changing)
        {
        }
    }

    private long Next() => Measured ? ++_sequence : 0;

    private async Task PrintLatencies()
    {
        const long request = 1;
        await _connection.SendAsync(new GetPerformanceMetrics(Id, request));
        PerformanceMetricsReported? metrics = null;
        while (metrics is null)
        {
            metrics = await NextAsync() is PerformanceMetricsReported reported && reported.RequestId == request ? reported : null;
        }

        foreach (var latency in metrics.InputLatencies)
        {
            Console.WriteLine($"// Input latency [{Case}] {latency.Kind}: engine {Stats(latency.Engine)}; host {Stats(latency.Host)} " +
                $"(p50 / p95 / max of the last samples, {_steps} steps)");
        }

        static string Stats(LatencyStats stats) => FormattableString.Invariant($"{stats.P50Ms:F2} / {stats.P95Ms:F2} / {stats.MaxMs:F2} ms (n = {stats.Count})");
    }

    // The next message of the page. A frame is handled as WebViewCore does: its pixels are copied out of the engine's buffer
    // and it is acknowledged; a frame that shows new input is reported as drawn right after the copy.
    private async Task<EngineMessage> NextAsync()
    {
        if (!await _messages.MoveNextAsync())
        {
            throw new InvalidOperationException("The engine ended.");
        }

        if (_messages.Current is FrameReady frame)
        {
            var arrived = Stopwatch.GetTimestamp();
            var pixels = _connection.Frames.GetPixels(frame.Buffer);
            var rowBytes = frame.Width * 4;
            if (_hostCopy.Length != rowBytes * frame.Height)
            {
                _hostCopy = new byte[rowBytes * frame.Height];
            }

            for (var y = 0; y < frame.Height; y++)
            {
                pixels.Slice(y * frame.Buffer.Stride, rowBytes).CopyTo(_hostCopy.AsSpan(y * rowBytes, rowBytes));
            }

            await _connection.SendAsync(new FrameAck(Id, frame.FrameId));
            if (frame.InputReceivedUs > 0)
            {
                await _connection.SendAsync(new FramePresented(Id, frame.FrameId, frame.InputSequence,
                    (float)Stopwatch.GetElapsedTime(arrived).TotalMilliseconds));
            }
        }

        return _messages.Current;
    }
}
