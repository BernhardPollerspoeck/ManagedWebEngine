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
        // The rasters count as image decoding of the page's task (#1648).
        var performance = new PagePerformance();
        var cache = new ImageCache(null!, performance: performance);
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
        var rastered = performance.CountedWorkTicks;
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
        Assert.True(rastered > 0);
        // The kept rasters are not rasterised again, so they add nothing.
        Assert.Equal(rastered, performance.CountedWorkTicks);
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

    [Fact]
    public void A_page_that_shows_500_images_one_after_another_keeps_their_pixels_under_the_limit()
    {
        // 100 by 100 pixels each (40,000 bytes): the limit holds 25 of them.
        const long limit = 1_000_000;
        var decoder = new FakeDecoder();
        var cache = new ImageCache(null!, decoder: decoder, limitBytes: limit);
        var ids = new List<ImageId>();
        for (var i = 0; i < 500; i++)
        {
            var url = Fakes.Url($"https://example.test/photo-{i}.png");
            cache.Add(url, decoder.Decode([100], null)!, [100], "image/png");
            Assert.True(cache.TryGetImage(url, out var size, out var id));
            Assert.Equal(new Size(100, 100), size);
            ids.Add(id);

            // Shown in one frame, removed in the next.
            var shown = cache.RasterizeVectorImages(Draw(id), 1);
            Assert.Single(shown.Items);
            Assert.Equal(100, cache.GetImage(id).Width);
            cache.RasterizeVectorImages(new DisplayList([], new Size(800, 600)), 1);

            Assert.True(cache.LimitedBytes <= limit, $"{cache.LimitedBytes} bytes after image {i}.");
            Assert.True(cache.DecodedImages().Bytes <= limit);
        }

        Assert.Equal(500, cache.DecodedImages().Count);
        Assert.Equal(500, decoder.Decoded);

        // An early image shown again is decoded again from its data instead of missing.
        Assert.True(cache.TryGetImage(Fakes.Url("https://example.test/photo-0.png"), out var natural, out var first));
        Assert.Equal(new Size(100, 100), natural);
        var again = cache.RasterizeVectorImages(Draw(first), 1);
        Assert.Equal(first, Assert.IsType<DrawImage>(Assert.Single(again.Items)).Image);
        Assert.Equal(100, cache.GetImage(first).Height);
        Assert.Equal(501, decoder.Decoded);
        Assert.True(cache.LimitedBytes <= limit);
    }

    [Fact]
    public void Images_drawn_in_one_frame_stay_even_above_the_limit_and_the_least_recently_drawn_go_first()
    {
        var decoder = new FakeDecoder();
        // Room for two images of 40,000 bytes.
        var cache = new ImageCache(null!, decoder: decoder, limitBytes: 80_000);
        var ids = new ImageId[3];
        for (var i = 0; i < 3; i++)
        {
            var url = Fakes.Url($"https://example.test/{i}.png");
            cache.Add(url, decoder.Decode([100], null)!, [100], null);
            cache.TryGetImage(url, out _, out ids[i]);
        }

        // All three drawn in one frame: none is left out, the frame keeps them.
        var all = new DisplayList([.. ids.Select(id => new DrawImage(id, default, new Rect(0, 0, 10, 10), ImageSampling.Smooth))], new Size(800, 600));
        Assert.Equal(3, Paint(cache, all).Items.Count);
        Assert.Equal(120_000, cache.LimitedBytes);

        // Then only the last two: the first, least recently drawn, goes.
        Paint(cache, Draw(ids[1]));
        Paint(cache, Draw(ids[2]));
        Assert.Equal(80_000, cache.LimitedBytes);
        var decoded = decoder.Decoded;
        Paint(cache, Draw(ids[2]));
        Paint(cache, Draw(ids[1]));
        Assert.Equal(decoded, decoder.Decoded);
        Paint(cache, Draw(ids[0]));
        Assert.Equal(decoded + 1, decoder.Decoded);
    }

    [Fact]
    public void Zooming_keeps_only_the_rasters_of_the_current_size()
    {
        var cache = new ImageCache(null!);
        var vector = new FakeVector(new NaturalDimensions(100, 50, 2));
        cache.Add(Fakes.Url("https://example.test/logo.svg"), vector);
        cache.TryGetImage(Fakes.Url("https://example.test/logo.svg"), out _, out var id);
        var list = new DisplayList(
        [
            new DrawImage(id, default, new Rect(0, 0, 100, 50), ImageSampling.Smooth),
            new DrawImageTiled(id, new Rect(0, 0, 200, 200), new Rect(0, 0, 20, 10), TileRepeat.Both),
        ], new Size(800, 600));

        for (var step = 0; step < 40; step++)
        {
            var scale = 0.5f + (step * 0.25f);
            var drawn = cache.RasterizeVectorImages(list, scale);
            var image = cache.GetImage(((DrawImage)drawn.Items[0]).Image);
            var tile = cache.GetImage(((DrawImageTiled)drawn.Items[1]).Image);
            Assert.Equal(image.Pixels.Length + tile.Pixels.Length, cache.LimitedBytes);
            Assert.Equal(cache.LimitedBytes, cache.DecodedImages().Bytes);
        }
    }

    [Fact]
    public void Images_in_the_document_but_not_drawn_by_the_backend_go_and_are_decoded_again_when_scrolled_into_view()
    {
        // A long page: 60 images of 40,000 bytes in the display list (the paint phase lists the whole document), room for 10.
        const long limit = 400_000;
        var decoder = new FakeDecoder();
        var cache = new ImageCache(null!, decoder: decoder, limitBytes: limit);
        var ids = new List<ImageId>();
        for (var i = 0; i < 60; i++)
        {
            var url = Fakes.Url($"https://example.test/feed-{i}.png");
            cache.Add(url, decoder.Decode([100], null)!, [100], null);
            cache.TryGetImage(url, out _, out var id);
            ids.Add(id);
        }

        var page = new DisplayList([.. ids.Select((id, i) => new DrawImage(id, default, new Rect(0, i * 120, 100, 100), ImageSampling.Smooth))],
            new Size(800, 600));
        for (var top = 0; top < 60; top += 3)
        {
            // The backend draws only the three images in view; all 60 stay in the list.
            var frame = cache.RasterizeVectorImages(page, 1);
            Assert.Equal(60, frame.Items.Count);
            for (var i = top; i < top + 3; i++)
            {
                Assert.Equal(100, cache.GetImage(ids[i]).Width);
            }

            Assert.True(cache.LimitedBytes <= limit, $"{cache.LimitedBytes} bytes with image {top} at the top.");
        }

        // Scrolled back to the top: the first images were dropped and are decoded again.
        var before = decoder.Decoded;
        cache.RasterizeVectorImages(page, 1);
        Assert.Equal(100, cache.GetImage(ids[0]).Width);
        Assert.Equal(before + 1, decoder.Decoded);
        Assert.True(cache.LimitedBytes <= limit);
    }

    // A frame as the pipeline paints it: the list is prepared, then the backend asks for each image it draws.
    private static DisplayList Paint(ImageCache cache, DisplayList list)
    {
        var frame = cache.RasterizeVectorImages(list, 1);
        foreach (var item in frame.Items.OfType<DrawImage>())
        {
            cache.GetImage(item.Image);
        }

        return frame;
    }

    private static DisplayList Draw(ImageId id) =>
        new([new DrawImage(id, default, new Rect(0, 0, 100, 100), ImageSampling.Smooth)], new Size(800, 600));

    // Decodes a square of the side its first byte names.
    private sealed class FakeDecoder : IImageDecoder
    {
        public int Decoded { get; private set; }

        public ImageInfo? Probe(ReadOnlySpan<byte> data) => new ImageInfo("png", data[0], data[0], false);

        public Bitmap? Decode(ReadOnlySpan<byte> data, string? mimeTypeHint)
        {
            Decoded++;
            return new Bitmap(data[0], data[0], data[0] * 4, new byte[data[0] * data[0] * 4]);
        }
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
