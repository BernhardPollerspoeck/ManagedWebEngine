using SkiaSharp;

namespace ManagedWebEngine.Host.Skia;

/// <summary>
/// Draws a <see cref="WebViewCore"/> into an <see cref="SKCanvas"/>, in the core's view units (the canvas's current transform
/// maps them to the target): the latest frame over a white page area of the core's viewport size, the vertical scrollbar in a
/// strip of <see cref="ScrollbarWidth"/> right of it, and the crash page over both while the page's renderer is gone. The
/// integration reports the page area (its size minus the strip) to <see cref="WebViewCore.SetViewport"/>, passes its input
/// to the core, sends presses on the scrollbar to <see cref="WebViewScrollbar.Press"/> with <see cref="ScrollbarTrack"/> and
/// calls <see cref="WebViewCore.Reload"/> for a click in <see cref="ReloadButton"/>.
/// </summary>
public static class WebViewSkiaPainter
{
    /// <summary>The width of the scrollbar strip right of the page area, in view units.</summary>
    public const float ScrollbarWidth = 12;

    private const float CrashContentWidth = 520;
    private const float ReloadWidth = 96;
    private const float ReloadHeight = 32;

    private static readonly SKColor TrackColor = new(0xF0, 0xF0, 0xF0);
    private static readonly SKColor ThumbColor = new(0xA0, 0xA0, 0xA0);
    private static readonly SKColor CrashBackground = new(0xF4, 0xF4, 0xF5);
    private static readonly SKColor DetailsColor = new(0x55, 0x55, 0x55);
    private static readonly SKColor ButtonColor = new(0xE0, 0xE0, 0xE3);

    /// <summary>The scrollbar's track: the strip right of the page area.</summary>
    public static WebViewRect ScrollbarTrack(WebViewCore core) => new(core.ViewportWidth, 0, ScrollbarWidth, core.ViewportHeight);

    /// <summary>The crash page's Reload button (meaningful while <see cref="WebViewCore.IsCrashed"/>).</summary>
    public static WebViewRect ReloadButton(WebViewCore core)
    {
        var (left, top, _) = CrashLayout(core);
        return new WebViewRect(left, top + 22 + 8 + 2 * 20 + 16, ReloadWidth, ReloadHeight);
    }

    /// <summary>Draws the page area, the scrollbar and, while the page crashed, the crash page.</summary>
    public static void Paint(WebViewCore core, SKCanvas canvas)
    {
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(canvas);
        var width = (float)core.ViewportWidth;
        var height = (float)core.ViewportHeight;
        using var paint = new SKPaint { IsAntialias = false };

        paint.Color = SKColors.White;
        canvas.DrawRect(0, 0, width, height, paint);
        if (core.Frame is { } frame)
        {
            DrawFrame(canvas, frame, (float)core.Scale, width, height);
        }

        var track = ScrollbarTrack(core);
        paint.Color = TrackColor;
        canvas.DrawRect(ToSk(track), paint);
        var thumb = core.Scrollbar.ThumbBounds(track);
        if (thumb.Height > 0)
        {
            paint.Color = ThumbColor;
            canvas.DrawRect(ToSk(thumb), paint);
        }

        if (core.IsCrashed)
        {
            DrawCrashPage(core, canvas, width + ScrollbarWidth, height);
        }
    }

    /// <summary>The frame has the page area's size in device pixels: drawn at one device pixel per pixel of the target.</summary>
    private static void DrawFrame(SKCanvas canvas, WebViewFrame frame, float scale, float width, float height)
    {
        var info = new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var data = SKData.CreateCopy(frame.Pixels);
        using var image = SKImage.FromPixels(info, data, frame.Stride);
        if (image is null)
        {
            return;
        }

        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, width, height));
        canvas.DrawImage(image, new SKRect(0, 0, frame.Width / scale, frame.Height / scale), SKSamplingOptions.Default);
        canvas.Restore();
    }

    private static void DrawCrashPage(WebViewCore core, SKCanvas canvas, float width, float height)
    {
        using var paint = new SKPaint { IsAntialias = true, Color = CrashBackground };
        canvas.DrawRect(0, 0, width, height, paint);

        var (left, top, contentWidth) = CrashLayout(core);
        using var heading = new SKFont(SKTypeface.Default, 22) { Embolden = true };
        using var body = new SKFont(SKTypeface.Default, 14);
        paint.Color = SKColors.Black;
        canvas.DrawText(core.CrashHeading, left, top + 22, heading, paint);
        paint.Color = DetailsColor;
        var y = top + 22 + 8;
        foreach (var line in Wrap(core.CrashDetails, body, contentWidth).Take(2))
        {
            y += 20;
            canvas.DrawText(line, left, y - 5, body, paint);
        }

        var button = ToSk(ReloadButton(core));
        paint.Color = ButtonColor;
        canvas.DrawRoundRect(button, 4, 4, paint);
        paint.Color = SKColors.Black;
        canvas.DrawText("Reload", button.MidX, button.MidY + 5, SKTextAlign.Center, body, paint);
    }

    /// <summary>The crash page's content column: centred, at most 520 wide, inset by 24.</summary>
    private static (float Left, float Top, float Width) CrashLayout(WebViewCore core)
    {
        var width = (float)core.ViewportWidth + ScrollbarWidth;
        var height = (float)core.ViewportHeight;
        var contentWidth = Math.Max(0, Math.Min(CrashContentWidth, width - 48));
        var contentHeight = 22 + 8 + 2 * 20 + 16 + ReloadHeight;
        return ((width - contentWidth) / 2, Math.Max(24, (height - contentHeight) / 2), contentWidth);
    }

    private static IEnumerable<string> Wrap(string text, SKFont font, float width)
    {
        var line = string.Empty;
        foreach (var word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = line.Length == 0 ? word : $"{line} {word}";
            if (line.Length > 0 && font.MeasureText(candidate) > width)
            {
                yield return line;
                line = word;
            }
            else
            {
                line = candidate;
            }
        }

        if (line.Length > 0)
        {
            yield return line;
        }
    }

    private static SKRect ToSk(WebViewRect rect) =>
        new((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom);
}
