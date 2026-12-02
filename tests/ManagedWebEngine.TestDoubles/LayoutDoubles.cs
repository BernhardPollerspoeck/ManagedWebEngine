using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.TestDoubles;

/// <summary>A stub formatting context: every box becomes an empty fragment of a fixed size (or the fixed inline size it is given).</summary>
public sealed class FixedSizeFormattingContext(Size size) : IFormattingContext
{
    public LayoutResult Layout(Box box, in ConstraintSpace space, ILayoutContext context)
    {
        var width = space.IsFixedInlineSize ? space.AvailableInlineSize : size.Width;
        var height = space.IsFixedBlockSize && space.AvailableBlockSize is { } fixedHeight ? fixedHeight : size.Height;
        return new LayoutResult(new BoxFragment(default, new Size(width, height), box, box.Style, default, default, [], false, box.Background));
    }

    public IntrinsicSizes ComputeIntrinsicSizes(Box box, ILayoutContext context) => new(size.Width, size.Width);

    /// <summary>A set with this stub for every kind.</summary>
    public static FormattingContextSet AllOf(Size size)
    {
        var stub = new FixedSizeFormattingContext(size);
        return new FormattingContextSet(stub, stub, stub, stub, stub);
    }
}

/// <summary>
/// A layout context for testing one formatting context: children get the size set for them (or the default size),
/// and every call is recorded. Fonts, shaper and line breaker are the fixed-advance doubles.
/// </summary>
public sealed class TestLayoutContext(Size defaultChildSize, LayoutEnvironment environment) : ILayoutContext
{
    private readonly Dictionary<Box, Size> _sizes = [];

    public TestLayoutContext() : this(new Size(100, 20), new LayoutEnvironment(new Size(800, 600), 1))
    {
    }

    public List<(Box Child, ConstraintSpace Space)> Calls { get; } = [];

    public IFontSystem Fonts { get; } = new FixedAdvanceFontSystem();

    public ITextShaper Shaper => field ??= new FixedAdvanceShaper(Fonts);

    public ILineBreaker LineBreaker { get; } = new SpaceLineBreaker();

    public LayoutEnvironment Environment { get; } = environment;

    public void SetSize(Box child, Size size) => _sizes[child] = size;

    public LayoutResult LayoutChild(Box child, in ConstraintSpace space)
    {
        if (child.ContentFormattingContext == FormattingContextKind.Internal)
        {
            throw new InvalidOperationException("Internal boxes are laid out by their parent's context.");
        }

        Calls.Add((child, space));
        var size = _sizes.GetValueOrDefault(child, defaultChildSize);
        var width = space.IsFixedInlineSize ? space.AvailableInlineSize : size.Width;
        var height = space.IsFixedBlockSize && space.AvailableBlockSize is { } fixedHeight ? fixedHeight : size.Height;
        return new LayoutResult(new BoxFragment(default, new Size(width, height), child, child.Style, default, default, [], false, child.Background));
    }

    public IntrinsicSizes GetIntrinsicSizes(Box child)
    {
        var size = _sizes.GetValueOrDefault(child, defaultChildSize);
        return new IntrinsicSizes(size.Width, size.Width);
    }

    public IntrinsicSizes GetContentIntrinsicSizes(Box child) => GetIntrinsicSizes(child);
}

/// <summary>Images known by element or URL, for <see cref="IImageLookup"/> and <see cref="IPaintResources"/>.</summary>
public sealed class TestImages : IImageLookup, IPaintResources
{
    private readonly Dictionary<Element, (Size Size, ImageId Id)> _byElement = [];
    private readonly Dictionary<Url, (Size Size, ImageId Id)> _byUrl = [];
    private readonly Dictionary<ImageId, Bitmap> _bitmaps = [];
    private readonly Dictionary<ImageId, float?> _withoutNaturalSize = [];
    private readonly IFontSystem _fonts;

    public TestImages(IFontSystem? fonts = null) => _fonts = fonts ?? new FixedAdvanceFontSystem();

    /// <summary>Adds a solid image of the given size and returns its id.</summary>
    public ImageId Add(int width, int height, Color color)
    {
        var id = new ImageId(_bitmaps.Count + 1);
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            // BGRA8 premultiplied.
            pixels[i] = (byte)(color.B * color.A / 255);
            pixels[i + 1] = (byte)(color.G * color.A / 255);
            pixels[i + 2] = (byte)(color.R * color.A / 255);
            pixels[i + 3] = color.A;
        }

        _bitmaps.Add(id, new Bitmap(width, height, width * 4, pixels));
        return id;
    }

    /// <summary>
    /// Adds an image without a natural size, as an SVG with only a viewBox (or none): TryGetImage reports it as 0 by 0 and
    /// GetNaturalRatio returns <paramref name="ratio"/>. Its pixels are one solid pixel.
    /// </summary>
    public ImageId AddWithoutNaturalSize(float? ratio, Color color)
    {
        var id = Add(1, 1, color);
        _withoutNaturalSize[id] = ratio;
        return id;
    }

    public void MapElement(Element element, ImageId id) => _byElement[element] = (SizeOf(id), id);

    public void MapUrl(Url url, ImageId id) => _byUrl[url] = (SizeOf(id), id);

    public bool TryGetImage(Element element, out Size naturalSize, out ImageId image) => TryGet(_byElement, element, out naturalSize, out image);

    public bool TryGetImage(Url url, out Size naturalSize, out ImageId image) => TryGet(_byUrl, url, out naturalSize, out image);

    public float? GetNaturalRatio(ImageId image) => _withoutNaturalSize.GetValueOrDefault(image);

    public FontFace GetFont(FontFaceId id) => _fonts.Get(id);

    public Bitmap GetImage(ImageId id) => _bitmaps[id];

    private Size SizeOf(ImageId id) => _withoutNaturalSize.ContainsKey(id) ? default : new(_bitmaps[id].Width, _bitmaps[id].Height);

    private static bool TryGet<TKey>(Dictionary<TKey, (Size Size, ImageId Id)> map, TKey key, out Size naturalSize, out ImageId image)
        where TKey : notnull
    {
        var found = map.TryGetValue(key, out var entry);
        naturalSize = entry.Size;
        image = entry.Id;
        return found;
    }
}
