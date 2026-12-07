using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Compositor;

/// <summary>
/// Composes a frame on the CPU (#1201): the layers are drawn into one display list with their current properties (transform,
/// opacity, clip, and the filter, blend mode and backdrop of #1238), in the
/// place of their <see cref="DrawLayer"/> items, external surfaces become images of the provider's current pixels, and the
/// paint backend rasterizes the result. A layer's items are drawn exactly as the paint phase would have drawn them inline,
/// so the pixels are the same as without layers; layers are not cached as bitmaps (that needs GPU compositing).
/// </summary>
public sealed class LayerCompositor(IPaintBackend backend) : ICompositor
{
    public CompositedFrame Composite(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources,
        ISurfaceProvider? surfaces = null)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(resources);
        if (list.Layers.Count == 0 && !list.Items.Any(item => item is DrawSurface))
        {
            backend.Render(list, surface, devicePixelRatio, resources);
            return new CompositedFrame([]);
        }

        var composer = new Composer(list.Layers, surfaces, list.ViewportCssPx);
        composer.Add(list.Items);
        backend.Render(new DisplayList(composer.Items, list.ViewportCssPx), surface, devicePixelRatio,
            composer.Bitmaps.Count == 0 ? resources : new SurfaceResources(resources, composer.Bitmaps));
        return new CompositedFrame(composer.Holes);
    }

    // The surfaces' pixels are drawn as images with ids below every id of Core's image cache (which starts at 0).
    private static ImageId SurfaceImage(int index) => new(int.MinValue + index);

    private sealed class Composer(IReadOnlyList<CompositorLayer> layers, ISurfaceProvider? surfaces, Size viewport)
    {
        private readonly Dictionary<LayerId, CompositorLayer> _layers = ById(layers);
        private readonly HashSet<LayerId> _drawing = [];

        // The transforms and clips in effect, for the holes' places in viewport space.
        private readonly Stack<Matrix3D> _transforms = new([Matrix3D.Identity]);
        private readonly Stack<Rect> _clips = new([new Rect(0, 0, viewport.Width, viewport.Height)]);

        public List<DisplayItem> Items { get; } = [];

        public List<Bitmap> Bitmaps { get; } = [];

        public List<SurfaceHole> Holes { get; } = [];

        // A layer id that appears twice keeps its first layer, as an unknown layer draws nothing: a broken list still draws.
        private static Dictionary<LayerId, CompositorLayer> ById(IReadOnlyList<CompositorLayer> layers)
        {
            var byId = new Dictionary<LayerId, CompositorLayer>(layers.Count);
            foreach (var layer in layers)
            {
                byId.TryAdd(layer.Id, layer);
            }

            return byId;
        }

        public void Add(IReadOnlyList<DisplayItem> items)
        {
            foreach (var item in items)
            {
                switch (item)
                {
                    case DrawLayer draw:
                        AddLayer(draw.Layer);
                        break;
                    case DrawSurface draw:
                        AddSurface(draw);
                        break;
                    default:
                        Track(item);
                        Items.Add(item);
                        break;
                }
            }
        }

        private void AddLayer(LayerId id)
        {
            // An unknown layer draws nothing; a layer that contains itself is drawn once.
            if (!_layers.TryGetValue(id, out var layer) || !_drawing.Add(id))
            {
                return;
            }

            // The same items, in the same order, as the paint phase emits for a stacking context without layers.
            var clipped = layer.Clip is { } clip;
            if (clipped)
            {
                Push(new PushClip(layer.Clip!.Value, default));
            }

            // A scroll layer's offset (#1343): tracked like any transform, so the holes of protected surfaces follow it.
            var scroll = layer.ScrollOffset;
            var scrolled = scroll.X != 0 || scroll.Y != 0;
            if (scrolled)
            {
                Push(new PushTransform(Matrix2D.Translation(-scroll.X, -scroll.Y)));
            }

            if (layer.Transform3D is { } matrix3D)
            {
                Push(new PushTransform3D(matrix3D));
            }
            else if (layer.Transform is { } matrix)
            {
                Push(new PushTransform(matrix));
            }

            if (layer.Backdrop is { } backdrop)
            {
                Push(backdrop);
            }

            // The groups outermost first: blend mode, opacity, filter, or an isolated group without any of them (#1238).
            var opacity = Math.Clamp(layer.Opacity, 0, 1);
            var blended = layer.BlendMode != PaintBlendMode.Normal;
            var filtered = layer.Filter.Count > 0;
            var isolated = layer.Isolated && !blended && opacity >= 1 && !filtered;
            if (blended || isolated)
            {
                Push(new PushBlend(layer.BlendMode));
            }

            if (opacity < 1)
            {
                Push(new PushOpacity(opacity));
            }

            if (filtered)
            {
                Push(new PushFilter(layer.Filter));
            }

            Add(layer.Items);
            if (filtered)
            {
                Push(new PopFilter());
            }

            if (opacity < 1)
            {
                Push(new PopOpacity());
            }

            if (blended || isolated)
            {
                Push(new PopBlend());
            }

            if (layer.Transform3D is not null || layer.Transform is not null)
            {
                Push(new PopTransform());
            }

            if (scrolled)
            {
                Push(new PopTransform());
            }

            if (clipped)
            {
                Push(new PopClip());
            }

            _drawing.Remove(id);
        }

        private void Push(DisplayItem item)
        {
            Track(item);
            Items.Add(item);
        }

        private void AddSurface(DrawSurface draw)
        {
            if (draw.Protected)
            {
                var bounds = Intersect(Bounds(_transforms.Peek(), draw.Destination), _clips.Peek());
                Holes.Add(new SurfaceHole(draw.Surface, bounds));
                return;
            }

            if (surfaces?.GetSurface(draw.Surface) is not { Width: > 0, Height: > 0 } bitmap)
            {
                return;
            }

            var image = SurfaceImage(Bitmaps.Count);
            Bitmaps.Add(bitmap);
            Items.Add(new DrawImage(image, new Rect(0, 0, bitmap.Width, bitmap.Height), draw.Destination, ImageSampling.Smooth));
        }

        private void Track(DisplayItem item)
        {
            switch (item)
            {
                case PushTransform push:
                    _transforms.Push(Matrix3D.Then(Matrix3D.From(push.Matrix), _transforms.Peek()));
                    break;
                case PushTransform3D push:
                    // Flattened as the paint backend draws it.
                    _transforms.Push(Matrix3D.Then(push.Matrix.Flatten(), _transforms.Peek()));
                    break;
                case PopTransform when _transforms.Count > 1:
                    _transforms.Pop();
                    break;
                case PushClip push:
                    _clips.Push(Intersect(Bounds(_transforms.Peek(), push.Rect), _clips.Peek()));
                    break;
                case PushGlyphClip or PushPathClip:
                    _clips.Push(_clips.Peek());
                    break;
                case PopClip when _clips.Count > 1:
                    _clips.Pop();
                    break;
            }
        }

        private static Rect Bounds(Matrix3D matrix, Rect rect)
        {
            if (matrix.IsIdentity)
            {
                return rect;
            }

            Span<Point> corners =
            [
                matrix.Map(new Point(rect.X, rect.Y)), matrix.Map(new Point(rect.X + rect.Width, rect.Y)),
                matrix.Map(new Point(rect.X, rect.Y + rect.Height)), matrix.Map(new Point(rect.X + rect.Width, rect.Y + rect.Height)),
            ];
            float left = float.MaxValue, top = float.MaxValue, right = float.MinValue, bottom = float.MinValue;
            foreach (var corner in corners)
            {
                left = Math.Min(left, corner.X);
                top = Math.Min(top, corner.Y);
                right = Math.Max(right, corner.X);
                bottom = Math.Max(bottom, corner.Y);
            }

            return new Rect(left, top, right - left, bottom - top);
        }

        private static Rect Intersect(Rect a, Rect b)
        {
            var left = Math.Max(a.X, b.X);
            var top = Math.Max(a.Y, b.Y);
            var right = Math.Min(a.X + a.Width, b.X + b.Width);
            var bottom = Math.Min(a.Y + a.Height, b.Y + b.Height);
            return right <= left || bottom <= top ? new Rect(left, top, 0, 0) : new Rect(left, top, right - left, bottom - top);
        }
    }

    private sealed class SurfaceResources(IPaintResources inner, List<Bitmap> surfaces) : IPaintResources
    {
        public FontFace GetFont(FontFaceId id) => inner.GetFont(id);

        public Bitmap GetImage(ImageId id) =>
            id.Value < 0 && id.Value - int.MinValue < surfaces.Count ? surfaces[id.Value - int.MinValue] : inner.GetImage(id);
    }
}
