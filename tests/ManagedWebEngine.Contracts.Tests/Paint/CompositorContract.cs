using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.TestDoubles;

namespace ManagedWebEngine.Contracts.Tests.Paint;

/// <summary>The contract of <see cref="ICompositor"/> (#1201): layers, external surfaces and holes, checked on read-back pixels.</summary>
public abstract class CompositorContract
{
    private static readonly Color Red = new(255, 0, 0, 255);
    private static readonly Color Blue = new(0, 0, 255, 255);

    protected abstract IPaintBackend CreateBackend();

    protected abstract ICompositor CreateCompositor(IPaintBackend backend);

    [Fact]
    public void A_list_without_layers_draws_as_the_paint_backend_draws_it()
    {
        DisplayItem[] items = [new FillRect(new Rect(0, 0, 10, 10), Red), new FillRect(new Rect(5, 5, 10, 10), new Color(0, 0, 255, 128))];

        var (composited, _) = Composite(new PixelSize(20, 20), 1, new DisplayList(items, new Size(20, 20)));

        Assert.Equal(RenderDirectly(new PixelSize(20, 20), items), composited);
    }

    [Fact]
    public void A_layer_draws_the_same_pixels_as_its_items_inline()
    {
        var matrix = new Matrix2D(0.8f, 0.6f, -0.6f, 0.8f, 12, -3);
        DisplayItem[] content = [new FillRect(new Rect(5, 5, 20, 10), Red), new FillRect(new Rect(10, 8, 10, 10), Blue)];
        DisplayItem[] inline =
        [
            new FillRect(new Rect(0, 0, 40, 40), new Color(0, 255, 0, 255)),
            new PushTransform(matrix), new PushOpacity(0.5f), .. content, new PopOpacity(), new PopTransform(),
        ];
        var layered = new DisplayList([new FillRect(new Rect(0, 0, 40, 40), new Color(0, 255, 0, 255)), new DrawLayer(new LayerId(1))],
            new Size(40, 40))
        {
            Layers = [new CompositorLayer(new LayerId(1), content) { Transform = matrix, Opacity = 0.5f }],
        };

        var (composited, _) = Composite(new PixelSize(40, 40), 1, layered);

        Assert.Equal(RenderDirectly(new PixelSize(40, 40), inline), composited);
    }

    [Fact]
    public void A_layer_with_effects_draws_the_same_pixels_as_its_items_inline()
    {
        FilterOperation[] filter = [new(FilterOperationKind.Blur, 2), new(FilterOperationKind.Grayscale, 1)];
        var backdrop = new DrawBackdrop(new Rect(0, 0, 30, 30), default, [new FilterOperation(FilterOperationKind.Invert, 1)]);
        DisplayItem[] content = [new FillRect(new Rect(5, 5, 20, 10), Red), new FillRect(new Rect(10, 8, 10, 10), Blue)];
        DisplayItem[] below = [new FillRect(new Rect(0, 0, 40, 40), new Color(0, 255, 0, 255)), new FillRect(new Rect(0, 0, 20, 40), Blue)];
        DisplayItem[] inline =
        [
            .. below, backdrop, new PushBlend(PaintBlendMode.Multiply), new PushOpacity(0.5f), new PushFilter(filter), .. content,
            new PopFilter(), new PopOpacity(), new PopBlend(),
        ];
        var layered = new DisplayList([.. below, new DrawLayer(new LayerId(1))], new Size(40, 40))
        {
            Layers =
            [
                new CompositorLayer(new LayerId(1), content)
                {
                    Opacity = 0.5f, Filter = filter, BlendMode = PaintBlendMode.Multiply, Backdrop = backdrop,
                },
            ],
        };

        var (composited, _) = Composite(new PixelSize(40, 40), 1, layered);

        Assert.Equal(RenderDirectly(new PixelSize(40, 40), inline), composited);
    }

    [Fact]
    public void An_isolated_layer_is_a_group_of_its_own()
    {
        DisplayItem[] content = [new PushBlend(PaintBlendMode.Multiply), new FillRect(new Rect(0, 0, 10, 10), Red), new PopBlend()];
        var list = new DisplayList([new FillRect(new Rect(0, 0, 10, 10), Blue), new DrawLayer(new LayerId(1))], new Size(10, 10))
        {
            Layers = [new CompositorLayer(new LayerId(1), content) { Isolated = true }],
        };

        var (composited, _) = Composite(new PixelSize(10, 10), 1, list);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(composited, 10, 5, 5));
    }

    [Fact]
    public void A_layer_with_a_3D_transform_draws_the_same_pixels_as_its_items_inline()
    {
        var matrix = Matrix3D.Then(TiltedY(40), Matrix3D.Translation(20, 20, 0));
        DisplayItem[] content = [new FillRect(new Rect(-15, -10, 30, 20), Red)];
        DisplayItem[] inline = [new PushTransform3D(matrix), .. content, new PopTransform()];
        var layered = new DisplayList([new DrawLayer(new LayerId(1))], new Size(40, 40))
        {
            Layers = [new CompositorLayer(new LayerId(1), content) { Transform3D = matrix }],
        };

        var (composited, _) = Composite(new PixelSize(40, 40), 1, layered);

        Assert.Equal(RenderDirectly(new PixelSize(40, 40), inline), composited);
    }

    // rotateY by the angle in perspective(100px).
    private static Matrix3D TiltedY(float degrees)
    {
        var (sin, cos) = MathF.SinCos(degrees * MathF.PI / 180);
        return Matrix3D.Then(new Matrix3D(cos, 0, -sin, 0, 0, 1, 0, 0, sin, 0, cos, 0, 0, 0, 0, 1), Matrix3D.Perspective(100));
    }

    [Fact]
    public void Layer_properties_place_the_same_items_without_a_new_paint()
    {
        var layer = new CompositorLayer(new LayerId(7), [new FillRect(new Rect(0, 0, 10, 10), Red)]);
        var list = new DisplayList([new DrawLayer(new LayerId(7))], new Size(30, 10)) { Layers = [layer] };

        var (before, _) = Composite(new PixelSize(30, 10), 1, list);
        var (after, _) = Composite(new PixelSize(30, 10), 1,
            list with { Layers = [layer with { Transform = Matrix2D.Translation(20, 0) }] });

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(before, 30, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(before, 30, 25, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(after, 30, 5, 5));
        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(after, 30, 25, 5));
    }

    [Fact]
    public void Layer_clip_limits_the_layer()
    {
        var list = new DisplayList([new DrawLayer(new LayerId(1))], new Size(20, 10))
        {
            Layers = [new CompositorLayer(new LayerId(1), [new FillRect(new Rect(0, 0, 20, 10), Red)]) { Clip = new Rect(0, 0, 10, 10) }],
        };

        var (pixels, _) = Composite(new PixelSize(20, 10), 1, list);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 20, 15, 5));
    }

    [Fact]
    public void A_layer_id_that_appears_twice_draws_its_first_layer()
    {
        var list = new DisplayList([new DrawLayer(new LayerId(1))], new Size(20, 10))
        {
            Layers =
            [
                new CompositorLayer(new LayerId(1), [new FillRect(new Rect(0, 0, 10, 10), Red)]),
                new CompositorLayer(new LayerId(1), [new FillRect(new Rect(10, 0, 10, 10), Blue)]),
            ],
        };

        var (pixels, _) = Composite(new PixelSize(20, 10), 1, list);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 20, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 20, 15, 5));
    }

    [Fact]
    public void Nested_layers_draw_in_the_place_of_their_draw_layer()
    {
        // The inner layer sits between a red and a blue rectangle of the outer layer: it covers the red, the blue covers it.
        var list = new DisplayList([new DrawLayer(new LayerId(1))], new Size(30, 10))
        {
            Layers =
            [
                new CompositorLayer(new LayerId(1),
                    [new FillRect(new Rect(0, 0, 20, 10), Red), new DrawLayer(new LayerId(2)), new FillRect(new Rect(20, 0, 10, 10), Blue)])
                {
                    Transform = Matrix2D.Translation(0, 0),
                },
                new CompositorLayer(new LayerId(2), [new FillRect(new Rect(10, 0, 20, 10), new Color(0, 255, 0, 255))]),
            ],
        };

        var (pixels, _) = Composite(new PixelSize(30, 10), 1, list);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(pixels, 30, 5, 5));
        Assert.Equal((byte[])[0, 255, 0, 255], Pixel(pixels, 30, 15, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 30, 25, 5));
    }

    [Fact]
    public void An_external_surface_draws_the_providers_pixels_at_its_destination()
    {
        var surfaces = new Surfaces { [new SurfaceId(3)] = Solid(4, 4, Blue) };
        var list = new DisplayList(
            [
                new PushTransform(Matrix2D.Translation(10, 0)),
                new DrawSurface(new SurfaceId(3), new Rect(5, 5, 10, 10)),
                new PopTransform(),
            ], new Size(40, 20));

        var (pixels, frame) = Composite(new PixelSize(80, 40), 2, list, surfaces);

        // CSS 15..25 × 5..15, at device scale 2: 30..50 × 10..30.
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 80, 31, 11));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 80, 48, 28));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 80, 28, 20));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 80, 52, 20));
        Assert.Empty(frame.Holes);
    }

    [Fact]
    public void A_surface_inside_a_layer_shows_the_providers_current_pixels()
    {
        var surfaces = new Surfaces { [new SurfaceId(1)] = Solid(2, 2, Red) };
        var list = new DisplayList([new DrawLayer(new LayerId(1))], new Size(10, 10))
        {
            Layers = [new CompositorLayer(new LayerId(1), [new DrawSurface(new SurfaceId(1), new Rect(0, 0, 10, 10))])],
        };

        var (first, _) = Composite(new PixelSize(10, 10), 1, list, surfaces);
        surfaces[new SurfaceId(1)] = Solid(2, 2, Blue);
        var (second, _) = Composite(new PixelSize(10, 10), 1, list, surfaces);

        Assert.Equal((byte[])[0, 0, 255, 255], Pixel(first, 10, 5, 5));
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(second, 10, 5, 5));
    }

    [Fact]
    public void A_surface_without_pixels_draws_nothing()
    {
        var list = new DisplayList([new DrawSurface(new SurfaceId(9), new Rect(0, 0, 10, 10))], new Size(10, 10));

        var (withoutProvider, _) = Composite(new PixelSize(10, 10), 1, list);
        var (unknown, _) = Composite(new PixelSize(10, 10), 1, list, new Surfaces());

        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(withoutProvider, 10, 5, 5));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(unknown, 10, 5, 5));
    }

    [Fact]
    public void A_protected_surface_is_a_hole_at_its_place_after_transforms_and_clips()
    {
        var surfaces = new Surfaces { [new SurfaceId(5)] = Solid(2, 2, Red) };
        var list = new DisplayList(
            [
                new FillRect(new Rect(0, 0, 40, 40), Blue),
                new PushClip(new Rect(0, 0, 30, 40), default),
                new PushTransform(Matrix2D.Translation(10, 5)),
                new DrawSurface(new SurfaceId(5), new Rect(0, 0, 30, 20)) { Protected = true },
                new PopTransform(),
                new PopClip(),
            ], new Size(40, 40));

        var (pixels, frame) = Composite(new PixelSize(40, 40), 1, list, surfaces);

        // The engine never draws a protected surface (not even the provider's pixels): the page beneath stays.
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 40, 20, 10));
        var hole = Assert.Single(frame.Holes);
        Assert.Equal(new SurfaceId(5), hole.Surface);
        Assert.Equal(new Rect(10, 5, 20, 20), hole.Rect);
    }

    [Fact]
    public void A_scroll_layer_draws_its_items_moved_back_by_its_offset_and_the_holes_follow_it()
    {
        // The page's scroll layer (scrolled by 5) holds a scroll container's clip and layer (scrolled by -3, 8), as the paint
        // phase emits them (#1343).
        var surfaces = new Surfaces { [new SurfaceId(5)] = Solid(2, 2, Red) };
        DisplayItem[] content = [new FillRect(new Rect(0, 20, 10, 10), Blue), new DrawSurface(new SurfaceId(5), new Rect(20, 20, 10, 30)) { Protected = true }];
        var list = new DisplayList([new DrawLayer(new LayerId(-1))], new Size(40, 40))
        {
            Layers =
            [
                new CompositorLayer(new LayerId(-1), [new PushClip(new Rect(0, 10, 40, 20), default), new DrawLayer(new LayerId(-2)), new PopClip()])
                {
                    ScrollOffset = new Point(0, 5),
                },
                new CompositorLayer(new LayerId(-2), content) { ScrollOffset = new Point(-3, 8) },
            ],
        };

        var (pixels, frame) = Composite(new PixelSize(40, 40), 1, list, surfaces);

        DisplayItem[] inline =
        [
            new PushTransform(Matrix2D.Translation(0, -5)), new PushClip(new Rect(0, 10, 40, 20), default),
            new PushTransform(Matrix2D.Translation(3, -8)), content[0], new PopTransform(), new PopClip(), new PopTransform(),
        ];
        Assert.Equal(RenderDirectly(new PixelSize(40, 40), inline), pixels);
        Assert.Equal((byte[])[255, 0, 0, 255], Pixel(pixels, 40, 5, 10));
        Assert.Equal((byte[])[0, 0, 0, 0], Pixel(pixels, 40, 5, 20));
        // The surface at (23, 7) after both offsets, cut by the container's clip (5 to 25 in the viewport).
        var hole = Assert.Single(frame.Holes);
        Assert.Equal(new Rect(23, 7, 10, 18), hole.Rect);
    }

    private (byte[] Pixels, CompositedFrame Frame) Composite(PixelSize size, float devicePixelRatio, DisplayList list,
        ISurfaceProvider? surfaces = null)
    {
        var backend = CreateBackend();
        using var surface = backend.CreateSurface(size);
        var frame = CreateCompositor(backend).Composite(list, surface, devicePixelRatio, new TestImages(), surfaces);
        var pixels = new byte[size.Width * size.Height * 4];
        surface.ReadPixels(pixels, size.Width * 4);
        return (pixels, frame);
    }

    private byte[] RenderDirectly(PixelSize size, DisplayItem[] items)
    {
        var backend = CreateBackend();
        using var surface = backend.CreateSurface(size);
        backend.Render(new DisplayList(items, new Size(size.Width, size.Height)), surface, 1, new TestImages());
        var pixels = new byte[size.Width * size.Height * 4];
        surface.ReadPixels(pixels, size.Width * 4);
        return pixels;
    }

    private static Bitmap Solid(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        return new Bitmap(width, height, width * 4, pixels);
    }

    private static byte[] Pixel(byte[] pixels, int width, int x, int y) => pixels.AsSpan((y * width + x) * 4, 4).ToArray();

    private sealed class Surfaces : Dictionary<SurfaceId, Bitmap>, ISurfaceProvider
    {
        public Bitmap? GetSurface(SurfaceId id) => TryGetValue(id, out var bitmap) ? bitmap : null;
    }
}

public sealed class LayerCompositorContract : CompositorContract
{
    protected override IPaintBackend CreateBackend() => new ManagedWebEngine.Paint.Skia.SkiaPaintBackend();

    protected override ICompositor CreateCompositor(IPaintBackend backend) => new ManagedWebEngine.Compositor.LayerCompositor(backend);
}
