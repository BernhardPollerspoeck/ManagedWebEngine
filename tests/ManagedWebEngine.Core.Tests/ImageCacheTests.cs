using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core.Tests;

public sealed class ImageCacheTests
{
    [Theory]
    [InlineData("<svg xmlns=\"http://www.w3.org/2000/svg\"/>", null, true)]
    [InlineData("﻿  <?xml version=\"1.0\"?>\n<!-- logo -->\n<svg viewBox=\"0 0 1 1\"/>", "text/plain", true)]
    [InlineData("anything", "image/svg+xml", true)]
    [InlineData("anything", "IMAGE/SVG+XML", true)]
    [InlineData("<html><body><svg></svg></body></html>", "text/html", true)]
    [InlineData("<html><body>no vector here</body></html>", null, false)]
    [InlineData("\u0089PNG\r\n\u001a\n<svg", "image/png", false)]
    [InlineData("", null, false)]
    public void Svg_is_sniffed_by_content_type_and_content(string content, string? mimeType, bool expected)
    {
        var data = System.Text.Encoding.UTF8.GetBytes(content);

        Assert.Equal(expected, ImageCache.IsSvg(data, mimeType));
    }

    [Fact]
    public void A_vector_image_reports_its_natural_size_or_only_its_ratio()
    {
        var cache = new ImageCache(null!);
        cache.Add(Fakes.Url("https://example.test/logo.svg"), new FakeVector(new NaturalDimensions(40, 20, 2)));
        cache.Add(Fakes.Url("https://example.test/icon.svg"), new FakeVector(new NaturalDimensions(null, null, 0.5f)));

        Assert.True(cache.TryGetImage(Fakes.Url("https://example.test/logo.svg"), out var logoSize, out var logo));
        Assert.True(cache.TryGetImage(Fakes.Url("https://example.test/icon.svg"), out var iconSize, out var icon));

        Assert.Equal(new Size(40, 20), logoSize);
        Assert.Null(cache.GetNaturalRatio(logo));
        Assert.Equal(default, iconSize);
        Assert.Equal(0.5f, cache.GetNaturalRatio(icon));
    }

    [Fact]
    public void Vector_images_are_rasterised_at_the_drawn_size_times_the_device_scale()
    {
        var cache = new ImageCache(null!);
        var vector = new FakeVector(new NaturalDimensions(null, null, 2));
        cache.Add(Fakes.Url("https://example.test/logo.svg"), vector);
        cache.TryGetImage(Fakes.Url("https://example.test/logo.svg"), out _, out var id);
        var fill = new FillRect(new Rect(0, 0, 5, 5), new Color(0, 0, 0, 255));
        var list = new DisplayList(
        [
            fill,
            new DrawImage(id, default, new Rect(10, 10, 100, 50), ImageSampling.Smooth),
            new DrawImageTiled(id, new Rect(0, 0, 200, 200), new Rect(0, 0, 16, 8), TileRepeat.Both),
        ], new Size(800, 600));

        var once = cache.RasterizeVectorImages(list, 1);
        var twice = cache.RasterizeVectorImages(list, 2);
        var again = cache.RasterizeVectorImages(list, 2);

        Assert.Equal([(100, 50), (16, 8), (200, 100), (32, 16)], vector.Requests);
        Assert.Same(fill, twice.Items[0]);
        var drawn = Assert.IsType<DrawImage>(twice.Items[1]);
        Assert.Equal(new Rect(10, 10, 100, 50), drawn.Destination);
        Assert.Equal((200, 100), (cache.GetImage(drawn.Image).Width, cache.GetImage(drawn.Image).Height));
        var tiled = Assert.IsType<DrawImageTiled>(twice.Items[2]);
        Assert.Equal((32, 16), (cache.GetImage(tiled.Image).Width, cache.GetImage(tiled.Image).Height));
        Assert.Equal(twice.Items, again.Items);
        Assert.NotEqual(((DrawImage)once.Items[1]).Image, drawn.Image);
        Assert.Throws<KeyNotFoundException>(() => cache.GetImage(id));
    }

    [Fact]
    public void A_vector_image_that_cannot_be_rasterised_is_left_out()
    {
        var cache = new ImageCache(null!);
        cache.Add(Fakes.Url("https://example.test/broken.svg"), new FakeVector(new NaturalDimensions(10, 10, 1), broken: true));
        cache.TryGetImage(Fakes.Url("https://example.test/broken.svg"), out _, out var id);
        var list = new DisplayList([new DrawImage(id, default, new Rect(0, 0, 10, 10), ImageSampling.Smooth)], new Size(100, 100));

        Assert.Empty(cache.RasterizeVectorImages(list, 1).Items);
    }

    [Fact]
    public void Inline_svg_rasters_reuse_their_slots_when_the_markup_changes_and_a_removed_svg_frees_its_own()
    {
        var decoder = new FakeVectorDecoder();
        var cache = new ImageCache(null!, decoder);
        var document = new Document(Fakes.Url("https://example.test/"));
        var html = document.CreateElement("html");
        document.AppendChild(html);
        var svg = document.CreateElementNS(Namespaces.Svg, "svg");
        html.AppendChild(svg);
        Assert.True(cache.TryGetImage(svg, out _, out var id));
        var list = new DisplayList([new DrawImage(id, default, new Rect(0, 0, 10, 10), ImageSampling.Smooth)], new Size(100, 100));

        var first = ((DrawImage)cache.RasterizeVectorImages(list, 1).Items[0]).Image;
        // A changed subtree (as a hover colour transition does each frame) parses a new markup into the same slot.
        for (var i = 0; i < 5; i++)
        {
            svg.SetAttribute("data-frame", i.ToString(System.Globalization.CultureInfo.InvariantCulture));
            Assert.Equal(first, ((DrawImage)cache.RasterizeVectorImages(list, 1).Items[0]).Image);
        }

        Assert.Equal(6, decoder.Decoded);
        html.RemoveChild(svg);
        cache.RasterizeVectorImages(new DisplayList([], new Size(100, 100)), 1);
        var other = document.CreateElementNS(Namespaces.Svg, "svg");
        html.AppendChild(other);
        Assert.True(cache.TryGetImage(other, out _, out var otherId));
        Assert.True(otherId == id || otherId == first);
    }

    private sealed class FakeVectorDecoder : IVectorImageDecoder
    {
        public int Decoded { get; private set; }

        public IVectorImage? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
        {
            Decoded++;
            return new FakeVector(new NaturalDimensions(10, 10, 1));
        }
    }

    private sealed class FakeVector(NaturalDimensions natural, bool broken = false) : IVectorImage
    {
        public List<(int Width, int Height)> Requests { get; } = [];

        public NaturalDimensions Natural => natural;

        public Bitmap? Rasterize(int width, int height)
        {
            Requests.Add((width, height));
            return broken ? null : new Bitmap(width, height, width * 4, new byte[width * height * 4]);
        }
    }
}
