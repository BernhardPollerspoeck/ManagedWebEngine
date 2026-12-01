using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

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
    public void Unbalanced_pops_are_still_renderable()
    {
        var pixels = Render(new PixelSize(10, 10), 1, new PopClip(), new PopOpacity(), new FillRect(new Rect(0, 0, 10, 10), Red));

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 10, 5, 5));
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
