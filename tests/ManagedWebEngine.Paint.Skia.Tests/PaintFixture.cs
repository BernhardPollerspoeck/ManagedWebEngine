using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia.Tests;

/// <summary>Renders display lists to PNG and reads pixels back; writes each case as a screenshot.</summary>
internal static class PaintFixture
{
    /// <summary>Set by tests/run-autotest.sh; without it the screenshots go below the test output folder.</summary>
    private const string ScreenshotsVariable = "MANAGEDWEBENGINE_SCREENSHOTS";

    public static FixedAdvanceFontSystem Fonts { get; } = new();

    /// <summary>Liberation Mono, loaded into the font double so its face carries the real font bytes.</summary>
    public static FontFace TestFont { get; } =
        Fonts.Load(File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fonts", "LiberationMono-Regular.ttf")));

    /// <summary>Glyph ids of the test font for the text (one per UTF-16 unit, Latin only).</summary>
    public static ushort[] GlyphIds(string text)
    {
        using var data = SKData.CreateCopy(TestFont.Data.Span);
        using var typeface = SKTypeface.FromData(data);
        using var font = new SKFont(typeface, 16);
        return font.GetGlyphs(text);
    }

    /// <summary>Renders the list, writes <c>screenshots/paint/&lt;name&gt;.png</c> and returns the decoded PNG.</summary>
    public static SKBitmap RenderToPng(string name, DisplayList list, float devicePixelRatio, IPaintResources resources)
    {
        using var backend = new SkiaPaintBackend();
        var size = new PixelSize((int)MathF.Ceiling(list.ViewportCssPx.Width * devicePixelRatio),
            (int)MathF.Ceiling(list.ViewportCssPx.Height * devicePixelRatio));
        using var surface = (SkiaRenderSurface)backend.CreateSurface(size);
        backend.Render(list, surface, devicePixelRatio, resources);
        var png = surface.EncodePng();

        var root = Environment.GetEnvironmentVariable(ScreenshotsVariable) is { Length: > 0 } configured
            ? configured
            : Path.Combine(AppContext.BaseDirectory, "screenshots");
        var folder = Path.Combine(root, "paint");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name + ".png"), png);

        return SKBitmap.Decode(png) ?? throw new InvalidOperationException("The PNG does not decode.");
    }

    /// <summary>Asserts the pixel is the colour within a tolerance per channel (anti-aliasing, rounding).</summary>
    public static void AssertColor(SKBitmap bitmap, int x, int y, Color expected, int tolerance = 3)
    {
        var actual = bitmap.GetPixel(x, y);
        var close = Math.Abs(actual.Red - expected.R) <= tolerance && Math.Abs(actual.Green - expected.G) <= tolerance
            && Math.Abs(actual.Blue - expected.B) <= tolerance && Math.Abs(actual.Alpha - expected.A) <= tolerance;
        Assert.True(close, $"pixel ({x}, {y}) is {actual}, expected {expected} ± {tolerance}");
    }
}
