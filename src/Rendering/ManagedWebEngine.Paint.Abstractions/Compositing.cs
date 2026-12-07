using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Paint;

/// <summary>Assigned by Core to the elements that paint into a layer of their own.</summary>
public readonly record struct LayerId(int Value);

/// <summary>Names a surface rendered outside the paint phase (a canvas bitmap, a video frame buffer, an OS video surface).</summary>
public readonly record struct SurfaceId(long Value);

/// <summary>
/// The place of a layer in the items around it: the compositor draws the layer there, so its z-order is the place of this
/// item in paint order, and the clips and transforms around it apply to it.
/// </summary>
public sealed record DrawLayer(LayerId Layer) : DisplayItem;

/// <summary>
/// A surface drawn into <paramref name="Destination"/> (its size in CSS px). The compositor gets its pixels from the
/// <see cref="ISurfaceProvider"/> at composition time, so new content of the surface needs no new paint. A
/// <see cref="Protected"/> surface never reaches the engine: the compositor draws nothing there and reports the place as a
/// <see cref="SurfaceHole"/>, where the host shows the operating system's surface.
/// </summary>
public sealed record DrawSurface(SurfaceId Surface, Rect Destination) : DisplayItem
{
    public bool Protected { get; init; }
}

/// <summary>
/// A layer of a frame: its own items (in the coordinates of the items around its <see cref="DrawLayer"/>) and its properties.
/// The compositor draws it as <see cref="Clip"/>, then <see cref="ScrollOffset"/>, then <see cref="Transform"/> (or <see cref="Transform3D"/>), then <see cref="Backdrop"/>, then
/// <see cref="BlendMode"/>, <see cref="Opacity"/> and <see cref="Filter"/> around its items; a property change needs no
/// new paint of the items.
/// </summary>
public sealed record CompositorLayer(LayerId Id, IReadOnlyList<DisplayItem> Items)
{
    /// <summary>The border box of the layer's box, in the coordinates of the items around it (transform-origin resolves against it).</summary>
    public Rect Bounds { get; init; }

    /// <summary>Null: not transformed.</summary>
    public Matrix2D? Transform { get; init; }

    /// <summary>
    /// A 3D transform (#1240), drawn as <see cref="PushTransform3D"/> instead of <see cref="Transform"/> when set; null: the
    /// layer's transform is 2D or none.
    /// </summary>
    public Matrix3D? Transform3D { get; init; }

    /// <summary>From 0 to 1; below 1 the layer's items are grouped and blended with this opacity.</summary>
    public float Opacity { get; init; } = 1;

    /// <summary>Null: not clipped by a clip of its own (the clips around its <see cref="DrawLayer"/> still apply).</summary>
    public Rect? Clip { get; init; }

    /// <summary>
    /// A scroll layer (#1343): its items are drawn moved back by this offset (a translation by its negation), so a scroll
    /// needs no new paint of them. The paint phase puts the scrolled content of the page and of each scroll container into
    /// such layers, and fixed boxes, sticky boxes and scrollbar thumbs, whose offsets follow the scroll, too. Zero: not moved.
    /// </summary>
    public Point ScrollOffset { get; init; }

    /// <summary>Empty: not filtered; otherwise the layer's items are grouped and drawn through these operations (#1238).</summary>
    public IReadOnlyList<FilterOperation> Filter { get; init; } = [];

    /// <summary>Other than Normal: the layer's items are grouped and blended with what is below them (#1238).</summary>
    public PaintBlendMode BlendMode { get; init; }

    /// <summary>Null: no backdrop-filter; otherwise drawn before the layer's groups, in the coordinates of its items (#1238).</summary>
    public DrawBackdrop? Backdrop { get; init; }

    /// <summary>
    /// True: the layer's items are an isolated group of their own (a <see cref="PushBlend"/> with Normal) when no opacity,
    /// filter or blend mode groups them already, so blended items inside it blend only with its content (#1238).
    /// </summary>
    public bool Isolated { get; init; }
}

/// <summary>Gives the compositor the current pixels of external surfaces. Called on the compositing thread.</summary>
public interface ISurfaceProvider
{
    /// <summary>The surface's current pixels; null when it has none (nothing is drawn for it).</summary>
    Images.Bitmap? GetSurface(SurfaceId id);
}

/// <summary>A protected surface's place in a frame: viewport CSS px, the bounding box after the transforms and clips around it.</summary>
public readonly record struct SurfaceHole(SurfaceId Surface, Rect Rect);

/// <summary>What the compositor reports about a frame besides its pixels.</summary>
public sealed record CompositedFrame(IReadOnlyList<SurfaceHole> Holes);

/// <summary>
/// Composes a frame from a display list and its layers (#1201): every <see cref="DrawLayer"/> drawn with its layer's
/// current properties, every <see cref="DrawSurface"/> with the provider's current pixels, then rasterized. Synchronous.
/// </summary>
public interface ICompositor
{
    /// <summary>
    /// Composes <paramref name="list"/> onto <paramref name="surface"/>, scaled by devicePixelRatio, and returns the holes of
    /// its protected surfaces. A list without layers and surfaces gives the same pixels as the paint backend alone.
    /// </summary>
    CompositedFrame Composite(DisplayList list, IRenderSurface surface, float devicePixelRatio, IPaintResources resources,
        ISurfaceProvider? surfaces = null);
}
