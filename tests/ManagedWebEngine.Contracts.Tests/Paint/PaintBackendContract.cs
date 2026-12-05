using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Contracts.Tests.Paint;

/// <summary>The contract of <see cref="IPaintBackend"/> and <see cref="IRenderSurface"/>, checked on read-back pixels.</summary>
public abstract class PaintBackendContract
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    protected abstract IPaintBackend CreateBackend();

    [Fact]
    public void Surface_has_the_requested_size()
    {
        using var surface = CreateBackend().CreateSurface(new PixelSize(30, 20));

        Assert.Equal(new PixelSize(30, 20), surface.Size);
    }

    [Fact]
    public void Fill_rect_reads_back_as_bgra_premultiplied()
    {
        var pixels = Render(new PixelSize(20, 20), 1,
            new FillRect(new Rect(0, 0, 10, 20), Red),
            new FillRect(new Rect(10, 0, 10, 20), new Color(0, 0, 255, 128)));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 5, 5));
        var half = Pixel(pixels, 20, 15, 5);
        Assert.InRange(half[0], 126, 130);
        Assert.Equal(0, half[2]);
        Assert.InRange(half[3], 126, 130);
    }

    [Fact]
    public void Device_pixel_ratio_scales_css_px()
    {
        var pixels = Render(new PixelSize(40, 40), 2, new FillRect(new Rect(0, 0, 10, 10), Red));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 40, 18, 18));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 40, 22, 22));
    }

    [Fact]
    public void Clip_limits_drawing_until_popped()
    {
        var pixels = Render(new PixelSize(30, 10), 1,
            new PushClip(new Rect(0, 0, 10, 10), default),
            new FillRect(new Rect(0, 0, 20, 10), Red),
            new PopClip(),
            new FillRect(new Rect(20, 0, 10, 10), Blue));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 30, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 30, 15, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 30, 25, 5));
    }

    [Fact]
    public void Opacity_group_blends_its_contents_once()
    {
        var pixels = Render(new PixelSize(10, 10), 1,
            new PushOpacity(0.5f),
            new FillRect(new Rect(0, 0, 10, 10), Red),
            new FillRect(new Rect(0, 0, 10, 10), Red),
            new PopOpacity());

        var pixel = Pixel(pixels, 10, 5, 5);
        Assert.InRange(pixel[2], 126, 130);
        Assert.InRange(pixel[3], 126, 130);
    }

    [Fact]
    public void Filter_group_applies_its_operations_in_order()
    {
        // invert(1) turns red into cyan, then opacity(0.5) halves it: BGRA premultiplied (128, 128, 0, 128).
        var pixels = Render(new PixelSize(20, 10), 1,
            new PushFilter([new FilterOperation(FilterOperationKind.Invert, 1), new FilterOperation(FilterOperationKind.Opacity, 0.5f)]),
            new FillRect(new Rect(0, 0, 10, 10), Red),
            new PopFilter(),
            new FillRect(new Rect(10, 0, 10, 10), Red));

        var pixel = Pixel(pixels, 20, 5, 5);
        Assert.InRange(pixel[0], 126, 130);
        Assert.InRange(pixel[1], 126, 130);
        Assert.Equal(0, pixel[2]);
        Assert.InRange(pixel[3], 126, 130);
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 15, 5));
    }

    [Fact]
    public void Blur_filter_reaches_beyond_its_items()
    {
        var pixels = Render(new PixelSize(40, 20), 1,
            new PushFilter([new FilterOperation(FilterOperationKind.Blur, 3)]),
            new FillRect(new Rect(10, 0, 20, 20), Red),
            new PopFilter());

        Assert.InRange(Pixel(pixels, 40, 7, 10)[3], 10, 200);
        Assert.InRange(Pixel(pixels, 40, 20, 10)[3], 250, 255);
    }

    [Fact]
    public void Blend_group_blends_with_what_is_below()
    {
        // multiply: red over blue is black; outside the blue it is red.
        var pixels = Render(new PixelSize(20, 10), 1,
            new FillRect(new Rect(0, 0, 10, 10), Blue),
            new PushBlend(PaintBlendMode.Multiply),
            new FillRect(new Rect(0, 0, 20, 10), Red),
            new PopBlend());

        Assert.Equal((byte[])[0, 0, 0, 255], Pixel(pixels, 20, 5, 5));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 15, 5));
    }

    [Fact]
    public void Normal_blend_group_isolates_blending_inside_it()
    {
        var pixels = Render(new PixelSize(10, 10), 1,
            new FillRect(new Rect(0, 0, 10, 10), Blue),
            new PushBlend(PaintBlendMode.Normal),
            new PushBlend(PaintBlendMode.Multiply),
            new FillRect(new Rect(0, 0, 10, 10), Red),
            new PopBlend(),
            new PopBlend());

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 10, 5, 5));
    }

    [Fact]
    public void Backdrop_filters_what_is_below_inside_its_rect()
    {
        var pixels = Render(new PixelSize(30, 10), 1,
            new FillRect(new Rect(0, 0, 30, 10), Red),
            new DrawBackdrop(new Rect(10, 0, 10, 10), default, [new FilterOperation(FilterOperationKind.Invert, 1)]));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 30, 5, 5));
        Assert.Equal((byte[])[255, 255, 0, 255], Pixel(pixels, 30, 15, 5));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 30, 25, 5));
    }

    [Fact]
    public void Transform_maps_drawing_until_popped()
    {
        // Scale by 2 around the origin, then move right by 10: the 5x5 square covers 10..20 x 0..10.
        var pixels = Render(new PixelSize(30, 20), 1,
            new PushTransform(Matrix2D.Then(new Matrix2D(2, 0, 0, 2, 0, 0), Matrix2D.Translation(10, 0))),
            new FillRect(new Rect(0, 0, 5, 5), Red),
            new PopTransform(),
            new FillRect(new Rect(0, 15, 5, 5), Blue));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 30, 15, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 30, 3, 3));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 30, 22, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 30, 2, 17));
    }

    [Fact]
    public void Transform3D_draws_through_its_flattened_projection_until_popped()
    {
        // perspective(100px) around (20, 10), then translateZ(50px) around the same point: the plane comes halfway to the
        // viewer and doubles in size, so the 10x10 square at 15..25 x 5..15 covers 10..30 x 0..20.
        var around = Matrix3D.Translation(20, 10, 0);
        var back = Matrix3D.Translation(-20, -10, 0);
        var perspective = Matrix3D.Then(Matrix3D.Then(back, Matrix3D.Perspective(100)), around);
        var matrix = Matrix3D.Then(Matrix3D.Translation(0, 0, 50), perspective);
        var pixels = Render(new PixelSize(40, 25), 1,
            new PushTransform3D(matrix),
            new FillRect(new Rect(15, 5, 10, 10), Red),
            new PopTransform(),
            new FillRect(new Rect(35, 20, 5, 5), Blue));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 40, 11, 1));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 40, 28, 18));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 40, 32, 10));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 40, 37, 22));
    }

    [Fact]
    public void Affine_Transform3D_draws_as_the_2D_transform()
    {
        var matrix2D = Matrix2D.Then(new Matrix2D(2, 0, 0, 2, 0, 0), Matrix2D.Translation(10, 0));
        DisplayItem[] square = [new FillRect(new Rect(0, 0, 5, 5), Red)];

        var flat = Render(new PixelSize(30, 20), 1, [new PushTransform(matrix2D), .. square, new PopTransform()]);
        var deep = Render(new PixelSize(30, 20), 1, [new PushTransform3D(Matrix3D.From(matrix2D)), .. square, new PopTransform()]);

        Assert.Equal(flat, deep);
    }

    [Fact]
    public void Image_is_resolved_through_the_resources()
    {
        var resources = new TestImages();
        var image = resources.Add(2, 2, Blue);

        var pixels = Render(new PixelSize(10, 10), 1, resources,
            new DrawImage(image, new Rect(0, 0, 2, 2), new Rect(0, 0, 10, 10), ImageSampling.Pixelated));

        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 10, 5, 5));
    }

    [Fact]
    public void Unknown_image_id_throws_key_not_found_from_the_resources()
    {
        Assert.Throws<KeyNotFoundException>(() => Render(new PixelSize(10, 10), 1,
            new DrawImage(new ManagedWebEngine.Images.ImageId(99), new Rect(0, 0, 1, 1), new Rect(0, 0, 10, 10), ImageSampling.Smooth)));
    }

    [Fact]
    public void Gradient_runs_from_start_to_end_inside_its_tile_and_area()
    {
        var gradient = new GradientPaint(GradientPaintKind.Linear, [new GradientColorStop(0, Red), new GradientColorStop(1, Blue)], false)
        {
            Start = new Point(0, 0), End = new Point(20, 0),
        };

        var pixels = Render(new PixelSize(40, 10), 1, new DrawGradient(new Rect(0, 0, 40, 10), new Rect(0, 0, 20, 10), TileRepeat.None, gradient));

        var left = Pixel(pixels, 40, 0, 5);
        var right = Pixel(pixels, 40, 19, 5);
        Assert.True(left[2] > 230 && left[0] < 25, $"left end {string.Join(',', left)}");
        Assert.True(right[0] > 230 && right[2] < 25, $"right end {string.Join(',', right)}");
        var middle = Pixel(pixels, 40, 10, 5);
        Assert.InRange(middle[0], 100, 155);
        Assert.InRange(middle[2], 100, 155);
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 40, 30, 5));
    }

    [Fact]
    public void Repeated_gradient_tiles_fill_the_area()
    {
        var gradient = new GradientPaint(GradientPaintKind.Linear,
            [new GradientColorStop(0, Red), new GradientColorStop(0.5f, Red), new GradientColorStop(0.5f, Blue), new GradientColorStop(1, Blue)], false)
        {
            Start = new Point(0, 0), End = new Point(10, 0),
        };

        var pixels = Render(new PixelSize(40, 10), 1, new DrawGradient(new Rect(0, 0, 40, 10), new Rect(0, 0, 10, 10), TileRepeat.X, gradient));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 40, 22, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 40, 37, 5));
    }

    [Fact]
    public void Glyph_clip_without_outlines_hides_everything_until_popped()
    {
        // The test font system's face has no outlines, so the clip is empty.
        var run = new DrawGlyphs(new FontFaceId(1), 16, new Point(0, 8), [1, 2], [new Point(0, 0), new Point(8, 0)], Red);

        var pixels = Render(new PixelSize(20, 10), 1,
            new PushGlyphClip([run]),
            new FillRect(new Rect(0, 0, 20, 10), Red),
            new PopClip(),
            new FillRect(new Rect(10, 0, 10, 10), Blue));

        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 20, 5, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 20, 15, 5));
    }

    [Fact]
    public void Path_clip_clips_to_the_outline_by_its_fill_rule()
    {
        // A square ring as two subpaths: even-odd leaves the inner square out, non-zero (same direction) keeps it.
        PaintPathCommand[] ring =
        [
            new PathMoveTo(new Point(0, 0)), new PathLineTo(new Point(20, 0)), new PathLineTo(new Point(20, 20)), new PathLineTo(new Point(0, 20)), new PathClose(),
            new PathMoveTo(new Point(5, 5)), new PathLineTo(new Point(15, 5)), new PathLineTo(new Point(15, 15)), new PathLineTo(new Point(5, 15)), new PathClose(),
        ];

        var evenOdd = Render(new PixelSize(20, 20), 1,
            new PushPathClip(new PaintPath(ring, PaintFillRule.EvenOdd)), new FillRect(new Rect(0, 0, 20, 20), Red), new PopClip());
        var nonZero = Render(new PixelSize(20, 20), 1,
            new PushPathClip(new PaintPath(ring, PaintFillRule.NonZero)), new FillRect(new Rect(0, 0, 20, 20), Red), new PopClip());

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(evenOdd, 20, 2, 2));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(evenOdd, 20, 10, 10));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(nonZero, 20, 10, 10));
    }

    [Fact]
    public void Path_clip_follows_arcs()
    {
        // A circle of radius 10 around (10, 10) from two half arcs: the corners stay empty.
        var circle = new PaintPath(
        [
            new PathMoveTo(new Point(20, 10)),
            new PathArcTo(new Size(10, 10), 0, false, true, new Point(0, 10)),
            new PathArcTo(new Size(10, 10), 0, false, true, new Point(20, 10)),
            new PathClose(),
        ], PaintFillRule.NonZero);

        var pixels = Render(new PixelSize(20, 20), 1, new PushPathClip(circle), new FillRect(new Rect(0, 0, 20, 20), Red), new PopClip());

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 10, 10));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 20, 1, 1));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 20, 18, 18));
    }

    [Fact]
    public void Mask_keeps_the_group_where_the_mask_is_opaque()
    {
        // Alpha mask: the left half of the gradient tile opaque, the right half transparent.
        var mask = new MaskLayerPaint(new DrawGradient(new Rect(0, 0, 20, 10), new Rect(0, 0, 20, 10), TileRepeat.None,
            new GradientPaint(GradientPaintKind.Linear, [new(0, Blue), new(0.5f, Blue), new(0.5f, new Color(0, 0, 0, 0)), new(1, new Color(0, 0, 0, 0))], false)
            {
                Start = new Point(0, 0), End = new Point(20, 0),
            }), MaskLayerMode.Alpha, MaskCompositeMode.Add);

        var pixels = Render(new PixelSize(20, 10), 1, new PushMask([mask]), new FillRect(new Rect(0, 0, 20, 10), Red), new PopMask());

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 3, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 20, 17, 5));
    }

    [Fact]
    public void Luminance_mask_uses_the_brightness_and_composites_layers()
    {
        var white = new Color(255, 255, 255, 255);
        var black = new Color(0, 0, 0, 255);
        DisplayItem Solid(float x, Color color) => new DrawGradient(new Rect(x, 0, 10, 10), new Rect(x, 0, 10, 10), TileRepeat.None,
            new GradientPaint(GradientPaintKind.Linear, [new(0, color), new(1, color)], false) { End = new Point(10, 0) });

        // Luminance: white keeps, black removes, even though both are opaque.
        var luminance = Render(new PixelSize(20, 10), 1,
            new PushMask([new MaskLayerPaint(Solid(0, white), MaskLayerMode.Luminance, MaskCompositeMode.Add),
                new MaskLayerPaint(Solid(10, black), MaskLayerMode.Luminance, MaskCompositeMode.Add)]),
            new FillRect(new Rect(0, 0, 20, 10), Red), new PopMask());
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(luminance, 20, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(luminance, 20, 15, 5));

        // Exclude: the top layer (left half) cuts itself out of the bottom layer (whole width).
        var exclude = Render(new PixelSize(20, 10), 1,
            new PushMask([new MaskLayerPaint(Solid(0, black), MaskLayerMode.Alpha, MaskCompositeMode.Exclude),
                new MaskLayerPaint(new DrawGradient(new Rect(0, 0, 20, 10), new Rect(0, 0, 20, 10), TileRepeat.None,
                    new GradientPaint(GradientPaintKind.Linear, [new(0, black), new(1, black)], false) { End = new Point(20, 0) }), MaskLayerMode.Alpha, MaskCompositeMode.Add)]),
            new FillRect(new Rect(0, 0, 20, 10), Red), new PopMask());
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(exclude, 20, 5, 5));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(exclude, 20, 15, 5));
    }

    [Fact]
    public void Mask_without_an_image_hides_the_group()
    {
        var pixels = Render(new PixelSize(10, 10), 1,
            new PushMask([new MaskLayerPaint(null, MaskLayerMode.Alpha, MaskCompositeMode.Add)]), new FillRect(new Rect(0, 0, 10, 10), Red), new PopMask(),
            new FillRect(new Rect(0, 0, 5, 10), Blue));

        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 10, 2, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 10, 7, 5));
    }

    [Fact]
    public void Unbalanced_pops_are_still_renderable()
    {
        var pixels = Render(new PixelSize(10, 10), 1, new PopClip(), new PopOpacity(), new PopMask(), new FillRect(new Rect(0, 0, 10, 10), Red));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 10, 5, 5));
    }

    [Fact]
    public void Pdf_document_has_one_page_per_begun_page_and_its_links()
    {
        var backend = CreateBackend();
        using var output = new MemoryStream();
        using (var pdf = backend.CreatePdf(output))
        {
            foreach (var color in (Color[])[Red, Blue])
            {
                var page = pdf.BeginPage(new Size(200, 100));
                backend.Render(new DisplayList([new FillRect(new Rect(10, 10, 50, 50), color)], new Size(200, 100)), page, 1, new TestImages());
                pdf.AddLink(new Rect(10, 10, 50, 50), "https://example.test/");
                pdf.EndPage();
            }

            pdf.Close();
        }

        var text = System.Text.Encoding.Latin1.GetString(output.ToArray());
        Assert.StartsWith("%PDF-", text, StringComparison.Ordinal);
        Assert.Contains("/Count 2", text, StringComparison.Ordinal);
        Assert.Contains("https://example.test/", text, StringComparison.Ordinal);
        Assert.Contains("%%EOF", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Pdf_page_surface_has_its_size_in_css_px()
    {
        var backend = CreateBackend();
        using var pdf = backend.CreatePdf(new MemoryStream());

        using var page = pdf.BeginPage(new Size(200.5f, 100));

        Assert.Equal(new PixelSize(201, 100), page.Size);
        pdf.EndPage();
    }

    private byte[] Render(PixelSize size, float devicePixelRatio, params DisplayItem[] items) =>
        Render(size, devicePixelRatio, new TestImages(), items);

    private byte[] Render(PixelSize size, float devicePixelRatio, TestImages resources, params DisplayItem[] items)
    {
        var backend = CreateBackend();
        using var surface = backend.CreateSurface(size);
        backend.Render(new DisplayList(items, new Size(size.Width / devicePixelRatio, size.Height / devicePixelRatio)), surface,
            devicePixelRatio, resources);
        var pixels = new byte[size.Width * size.Height * 4];
        surface.ReadPixels(pixels, size.Width * 4);
        return pixels;
    }

    private static byte[] Pixel(byte[] pixels, int width, int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();
}

public sealed class SkiaPaintBackendContract : PaintBackendContract
{
    protected override IPaintBackend CreateBackend() => new ManagedWebEngine.Paint.Skia.SkiaPaintBackend();
}
