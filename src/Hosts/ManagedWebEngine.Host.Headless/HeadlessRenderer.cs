using System.Globalization;
using ManagedWebEngine.Core;

namespace ManagedWebEngine.Host.Headless;

/// <summary>
/// The outcome of a render: <see cref="Error"/> is null on success, else why the page failed to load or render.
/// <see cref="Timings"/> are the phase timings of the navigation up to the frame that was written (null without a frame).
/// </summary>
public sealed record HeadlessRenderResult(string? Error, bool PngWritten)
{
    public bool Succeeded => Error is null;

    public RenderTimings? Timings { get; init; }
}

/// <summary>
/// Renders one page to PNG (design section 4.9): creates a page, navigates, waits for load state Complete and the frame
/// after it, and writes that frame. Talks to the engine through the host messages only.
/// </summary>
public static class HeadlessRenderer
{
    /// <summary>The tallest full-page image in device pixels.</summary>
    public const int MaxFullPageHeight = 16384;

    /// <summary>
    /// Renders <paramref name="url"/> at a viewport of <paramref name="width"/> × <paramref name="height"/> CSS px and
    /// <paramref name="scale"/> device pixels per CSS px. With <paramref name="fullPage"/> the viewport grows to the
    /// document's height first. When the document cannot be loaded, the engine's error page is written and the result
    /// carries the error. Every console line of the page goes to <paramref name="console"/>, if given. With
    /// <paramref name="animationTime"/> every CSS transition and animation is shown that long after it started (#1184). With
    /// <paramref name="outOfProcess"/> the engine runs in its own process (the renderer program); the result then has no timings.
    /// </summary>
    public static async Task<HeadlessRenderResult> RenderToPngAsync(string url, int width, int height, float scale, bool fullPage,
        string outputPath, CancellationToken cancellationToken = default, Action<ConsoleMessage>? console = null,
        TimeSpan? animationTime = null, bool outOfProcess = false)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(outputPath);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(scale);

        RenderTimings? timings = null;
        IEngineConnection connection;
        try
        {
            connection = outOfProcess
                ? HeadlessEngine.StartOutOfProcess(animationTime: animationTime)
                : HeadlessEngine.Start(timings: (_, latest) => Volatile.Write(ref timings, latest), animationTime: animationTime);
        }
        catch (IOException exception) when (outOfProcess)
        {
            return new HeadlessRenderResult($"The renderer did not start: {exception.Message}", PngWritten: false);
        }

        await using var _ = connection;
        var page = new PageId(1);
        var navigation = new NavigationId(1);
        var deviceWidth = (int)MathF.Ceiling(width * scale);
        var deviceHeight = (int)MathF.Ceiling(height * scale);
        await connection.SendAsync(new CreatePage(page, deviceWidth, deviceHeight, scale), cancellationToken);
        await connection.SendAsync(new Navigate(page, navigation, url), cancellationToken);

        string? error = null;
        var complete = false;
        var documentHeight = 0f;
        int? resizedTo = null;
        await foreach (var message in connection.ReadMessagesAsync(cancellationToken))
        {
            switch (message)
            {
                case NavigationFailed failed when failed.Navigation == navigation:
                    error = $"{failed.Error}: {failed.Message}";
                    break;

                case EngineFault fault:
                    return new HeadlessRenderResult($"Engine fault: {fault.Message}", PngWritten: false);

                case ConsoleMessage line:
                    console?.Invoke(line);
                    break;

                case DocumentSizeChanged size:
                    documentHeight = size.Height;
                    break;

                case LoadStateChanged { State: LoadState.Complete } state when state.Navigation == navigation:
                    complete = true;
                    break;

                case FrameReady frame:
                    if (complete && resizedTo is null && fullPage)
                    {
                        var target = Math.Min(MaxFullPageHeight, (int)MathF.Ceiling(documentHeight * scale));
                        if (target > frame.Height)
                        {
                            resizedTo = target;
                            await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                            await connection.SendAsync(new Resize(page, deviceWidth, target, scale), cancellationToken);
                            break;
                        }
                    }

                    if (complete && (resizedTo is null || frame.Height == resizedTo))
                    {
                        var png = PngEncoder.Encode(connection.Frames.GetPixels(frame.Buffer), frame.Width, frame.Height, frame.Buffer.Stride);
                        var folder = Path.GetDirectoryName(Path.GetFullPath(outputPath));
                        if (folder is not null)
                        {
                            Directory.CreateDirectory(folder);
                        }

                        await File.WriteAllBytesAsync(outputPath, png, cancellationToken);
                        await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                        return new HeadlessRenderResult(error, PngWritten: true) { Timings = Volatile.Read(ref timings) };
                    }

                    await connection.SendAsync(new FrameAck(page, frame.FrameId), cancellationToken);
                    break;
            }
        }

        return new HeadlessRenderResult("The engine closed the connection before the page was rendered.", PngWritten: false);
    }

    /// <summary>
    /// The timings as the one line the console command prints with --timings, in milliseconds:
    /// "timings parse=1.2 style=3.4 layout=5.6 paint=0.7 raster=2.1 total=40.3".
    /// </summary>
    public static string FormatTimings(RenderTimings timings) => string.Create(CultureInfo.InvariantCulture,
        $"timings parse={timings.Parse.TotalMilliseconds:0.0} style={timings.Style.TotalMilliseconds:0.0} layout={timings.Layout.TotalMilliseconds:0.0} paint={timings.Paint.TotalMilliseconds:0.0} raster={timings.Raster.TotalMilliseconds:0.0} total={timings.Total.TotalMilliseconds:0.0}");
}
