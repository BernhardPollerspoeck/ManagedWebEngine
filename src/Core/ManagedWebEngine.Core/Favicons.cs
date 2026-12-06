using ManagedWebEngine.Dom;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Images;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's icon (#1298): which icon a document names, and the decoded icon as the small PNG the host gets.
/// </summary>
internal static class Favicons
{
    /// <summary>The size in CSS px the icon is chosen for (a tab, the address bar); the device scale multiplies it.</summary>
    public const int TargetCssPx = 32;

    /// <summary>The largest edge in device pixels of the icon the host gets.</summary>
    public const int MaxPixels = 64;

    private static readonly HashSet<string> RasterTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/x-icon", "image/vnd.microsoft.icon", "image/ico", "image/icon", "image/gif", "image/jpeg", "image/jpg",
        "image/webp", "image/bmp", "image/avif",
    };

    /// <summary>
    /// The icon of <paramref name="document"/>: of its link elements whose rel has the token icon (so "shortcut icon" too, not
    /// apple-touch-icon) and whose type is an image type the engine decodes, an SVG one first (when SVG images can be
    /// decoded), then the best fit for <see cref="TargetCssPx"/> at <paramref name="deviceScale"/> by sizes: the smallest
    /// at least as large, then one without sizes, then the largest smaller one; the last in document order among equals.
    /// Without such a link an http(s) document falls back to /favicon.ico of its origin. A document of another scheme (file:,
    /// data:, about:, ...) fetches nothing but a data: icon of a link. Null: no icon.
    /// </summary>
    public static Url? Choose(Document document, Url baseUrl, float deviceScale, bool svgSupported)
    {
        var web = document.Url.Scheme is "http" or "https";
        var target = Math.Max(1, (int)MathF.Round(TargetCssPx * deviceScale));
        Url? best = null;
        var bestRank = (Group: int.MaxValue, Size: 0);
        foreach (var link in Links(document))
        {
            if (!HasIconToken(link.GetAttribute("rel")) || link.GetAttribute("href") is not { Length: > 0 } href
                || !Url.TryParse(href.Trim(), baseUrl, out var url) || url is null || (!web && url.Scheme != "data"))
            {
                continue;
            }

            var type = link.GetAttribute("type")?.Split(';')[0].Trim();
            var sizes = link.GetAttribute("sizes");
            var svg = string.Equals(type, "image/svg+xml", StringComparison.OrdinalIgnoreCase)
                || (string.IsNullOrEmpty(type) && IsSvgUrl(url));
            if (svg ? !svgSupported : !string.IsNullOrEmpty(type) && !RasterTypes.Contains(type))
            {
                continue;
            }

            var rank = svg ? (0, 0) : Rank(sizes, target);
            if (rank.Item1 < bestRank.Group || (rank.Item1 == bestRank.Group && rank.Item2 <= bestRank.Size))
            {
                best = url;
                bestRank = rank;
            }
        }

        if (best is null && web && Url.TryParse("/favicon.ico", document.Url, out var fallback))
        {
            best = fallback;
        }

        return best;
    }

    /// <summary>
    /// The group and the order inside it of a raster link (lower is better): 1 a size at least <paramref name="target"/>,
    /// smallest first; 2 no usable sizes; 3 only smaller sizes, largest first.
    /// </summary>
    private static (int, int) Rank(string? sizes, int target)
    {
        int? atLeast = null;
        int? below = null;
        foreach (var token in (sizes ?? string.Empty).Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (string.Equals(token, "any", StringComparison.OrdinalIgnoreCase))
            {
                // A scalable raster icon: as good as an exact fit.
                atLeast = target;
                continue;
            }

            var x = token.IndexOfAny(['x', 'X']);
            if (x <= 0 || !int.TryParse(token.AsSpan(0, x), out var width) || !int.TryParse(token.AsSpan(x + 1), out var height)
                || width <= 0 || height <= 0)
            {
                continue;
            }

            var size = Math.Max(width, height);
            if (size >= target)
            {
                atLeast = Math.Min(atLeast ?? int.MaxValue, size);
            }
            else
            {
                below = Math.Max(below ?? 0, size);
            }
        }

        return atLeast is { } fit ? (1, fit) : below is { } small ? (3, -small) : (2, 0);
    }

    private static bool HasIconToken(string? rel) =>
        rel is not null && rel.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries)
            .Any(token => string.Equals(token, "icon", StringComparison.OrdinalIgnoreCase));

    private static bool IsSvgUrl(Url url) => url.Scheme == "data"
        ? url.Path.StartsWith("image/svg+xml", StringComparison.OrdinalIgnoreCase)
        : url.Path.EndsWith(".svg", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<Element> Links(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not Element element)
            {
                continue;
            }

            if (element.IsHtml && element.LocalName == "link")
            {
                yield return element;
            }

            foreach (var descendant in Links(element))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>The icon as PNG bytes: scaled down (keeping its aspect ratio) to at most <see cref="MaxPixels"/> on each edge.</summary>
    public static byte[] ToPng(Bitmap bitmap)
    {
        var scaled = ScaleDown(bitmap, MaxPixels);
        return PngEncoder.Encode(scaled.Pixels.Span, scaled.Width, scaled.Height, scaled.Stride);
    }

    /// <summary>
    /// <paramref name="bitmap"/> scaled down so neither edge exceeds <paramref name="max"/>, each target pixel the average of
    /// the source pixels it covers (premultiplied, so no dark fringes); unchanged when it fits already.
    /// </summary>
    internal static Bitmap ScaleDown(Bitmap bitmap, int max)
    {
        if (bitmap.Width <= max && bitmap.Height <= max)
        {
            return bitmap;
        }

        var factor = (double)max / Math.Max(bitmap.Width, bitmap.Height);
        var width = Math.Max(1, (int)Math.Round(bitmap.Width * factor));
        var height = Math.Max(1, (int)Math.Round(bitmap.Height * factor));
        var source = bitmap.Pixels.Span;
        var pixels = new byte[width * height * 4];
        for (var y = 0; y < height; y++)
        {
            var top = y * bitmap.Height / height;
            var bottom = Math.Max(top + 1, (y + 1) * bitmap.Height / height);
            for (var x = 0; x < width; x++)
            {
                var left = x * bitmap.Width / width;
                var right = Math.Max(left + 1, (x + 1) * bitmap.Width / width);
                int b = 0, g = 0, r = 0, a = 0;
                for (var sy = top; sy < bottom; sy++)
                {
                    var row = sy * bitmap.Stride;
                    for (var sx = left; sx < right; sx++)
                    {
                        var i = row + (sx * 4);
                        b += source[i];
                        g += source[i + 1];
                        r += source[i + 2];
                        a += source[i + 3];
                    }
                }

                var count = (bottom - top) * (right - left);
                var o = ((y * width) + x) * 4;
                pixels[o] = (byte)(b / count);
                pixels[o + 1] = (byte)(g / count);
                pixels[o + 2] = (byte)(r / count);
                pixels[o + 3] = (byte)(a / count);
            }
        }

        return new Bitmap(width, height, width * 4, pixels);
    }
}
