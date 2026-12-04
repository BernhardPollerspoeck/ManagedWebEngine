using ManagedWebEngine.Conformance.Wpt;
using SkiaSharp;

namespace ManagedWebEngine.RenderCompare;

/// <summary>How a rendered reference page compares with its committed reference image.</summary>
internal enum PageOutcome
{
    /// <summary>Identical, or different only within the tolerance.</summary>
    Unchanged,

    /// <summary>Different beyond the tolerance (or of another size): fails the run.</summary>
    Changed,

    /// <summary>No committed reference yet: reported, does not fail the run.</summary>
    New,

    /// <summary>The render step wrote no screenshot of the page: reported, does not fail the run.</summary>
    NotRendered,
}

/// <summary>
/// The result of one page. <see cref="Size"/> and <see cref="ReferenceSize"/> are set for compared pages,
/// <see cref="DiffImage"/> only for a changed one.
/// </summary>
internal sealed record PageResult(string Page, PageOutcome Outcome, PixelDifference Difference,
    (int Width, int Height)? Size = null, (int Width, int Height)? ReferenceSize = null, string? DiffImage = null);

/// <summary>Compares the rendering of one reference page with its committed reference image.</summary>
internal static class RenderComparison
{
    /// <summary>
    /// The tolerance of a page without its own <c>&lt;meta name=fuzzy&gt;</c>: a per-channel difference of at most 8
    /// on at most 100 pixels, enough for a stray anti-aliasing step, far too little for a moved box or line of text.
    /// </summary>
    public static readonly Fuzzy DefaultTolerance = new(null, 0, 8, 0, 100);

    /// <summary>
    /// The committed reference of a page: <c>&lt;page&gt;.&lt;variant&gt;.png</c> when a variant of the machine is given and the
    /// page has a reference for it (the WebGPU pages without an adapter: <c>no-adapter</c>, #1219), else <c>&lt;page&gt;.png</c>.
    /// </summary>
    public static string ReferenceFor(string htmlPath, string? variant)
    {
        if (!string.IsNullOrEmpty(variant))
        {
            var variantPath = Path.ChangeExtension(htmlPath, "." + variant + ".png");
            if (File.Exists(variantPath))
            {
                return variantPath;
            }
        }

        return Path.ChangeExtension(htmlPath, ".png");
    }

    /// <summary>
    /// Compares <paramref name="renderedPng"/> with <paramref name="referencePng"/> under the tolerance of the page
    /// <paramref name="html"/>. A missing file makes the page <see cref="PageOutcome.NotRendered"/> or
    /// <see cref="PageOutcome.New"/>. A changed page gets a diff image at <paramref name="diffPath"/>.
    /// </summary>
    public static PageResult ComparePage(string page, string html, string renderedPng, string referencePng, string diffPath)
    {
        if (!File.Exists(renderedPng))
        {
            return new PageResult(page, PageOutcome.NotRendered, default);
        }

        if (!File.Exists(referencePng))
        {
            return new PageResult(page, PageOutcome.New, default);
        }

        var rendered = File.ReadAllBytes(renderedPng);
        var reference = File.ReadAllBytes(referencePng);
        var difference = PixelCompare.ComparePng(rendered, reference);
        var renderedImage = PixelCompare.Decode(rendered);
        var referenceImage = PixelCompare.Decode(reference);
        var size = renderedImage is { } r ? (r.Width, r.Height) : ((int, int)?)null;
        var referenceSize = referenceImage is { } f ? (f.Width, f.Height) : ((int, int)?)null;
        if (ReftestJudge.Equal(difference, ToleranceOf(html)))
        {
            return new PageResult(page, PageOutcome.Unchanged, difference, size, referenceSize);
        }

        WriteDiffImage(renderedImage, referenceImage, diffPath);
        return new PageResult(page, PageOutcome.Changed, difference, size, referenceSize, diffPath);
    }

    /// <summary>The page's own <c>&lt;meta name=fuzzy&gt;</c> (as in WPT), else <see cref="DefaultTolerance"/>.</summary>
    public static Fuzzy ToleranceOf(string html) =>
        ReftestPage.Parse(html).Fuzzy.FirstOrDefault(f => f.Reference is null) ?? DefaultTolerance;

    /// <summary>
    /// The reference faded to light grey, every differing pixel in red. The image has the larger of the two sizes;
    /// where only one of the images has pixels, they count as different.
    /// </summary>
    private static void WriteDiffImage((int Width, int Height, byte[] Rgba)? rendered,
        (int Width, int Height, byte[] Rgba)? reference, string path)
    {
        var width = Math.Max(rendered?.Width ?? 0, reference?.Width ?? 0);
        var height = Math.Max(rendered?.Height ?? 0, reference?.Height ?? 0);
        if (width == 0 || height == 0)
        {
            return;
        }

        var info = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var bitmap = new SKBitmap(info);
        var diff = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                var a = Pixel(rendered, x, y);
                var b = Pixel(reference, x, y);
                var o = (y * width + x) * 4;
                if (a is null || b is null || a.Value.R != b.Value.R || a.Value.G != b.Value.G || a.Value.B != b.Value.B)
                {
                    (diff[o], diff[o + 1], diff[o + 2]) = ((byte)255, (byte)0, (byte)0);
                }
                else
                {
                    var grey = (byte)(255 - (255 - (b.Value.R * 3 + b.Value.G * 6 + b.Value.B) / 10) / 4);
                    (diff[o], diff[o + 1], diff[o + 2]) = (grey, grey, grey);
                }

                diff[o + 3] = 255;
            }
        }

        System.Runtime.InteropServices.Marshal.Copy(diff, 0, bitmap.GetPixels(), diff.Length);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        using var file = File.Create(path);
        data.SaveTo(file);
    }

    private static (byte R, byte G, byte B)? Pixel((int Width, int Height, byte[] Rgba)? image, int x, int y)
    {
        if (image is not { } i || x >= i.Width || y >= i.Height)
        {
            return null;
        }

        var o = (y * i.Width + x) * 4;
        return (i.Rgba[o], i.Rgba[o + 1], i.Rgba[o + 2]);
    }
}
