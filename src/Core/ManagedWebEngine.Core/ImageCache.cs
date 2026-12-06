using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The image cache of one page (design section 4.8): assigns <see cref="ImageId"/>s to decoded images by URL and answers
/// layout (<see cref="IImageLookup"/>) and paint (<see cref="IPaintResources"/>). Vector images (SVG) are kept parsed and
/// rasterised per frame at the size they are drawn at times the device scale (<see cref="RasterizeVectorImages"/>).
/// Engine thread only.
/// </summary>
/// <remarks>
/// An inline &lt;svg&gt; (#1267) gets an id under its element; at each frame it is serialised (<see cref="InlineSvgSerializer"/>) at
/// its drawn size and, when that markup changed (subtree, computed styles or size), parsed again by
/// <paramref name="vectorDecoder"/>; its rasters are kept per device size until then.
/// </remarks>
internal sealed class ImageCache(IFontSystem fonts, IVectorImageDecoder? vectorDecoder = null) : IImageLookup, IPaintResources
{
    // A raster larger than this per side is drawn scaled up by the paint backend instead.
    private const int MaxRasterSide = 8192;

    // How far into the data the root <svg> element is looked for (after an XML declaration, comments, a doctype).
    private const int SvgSniffLength = 1024;

    private readonly Dictionary<Url, ImageId> _byUrl = [];

    // The bitmaps of canvas elements (#1200), one id per element, its bitmap replaced whenever the script drew.
    private readonly Dictionary<Element, ImageId> _byElement = [];

    // Indexed by ImageId; null at the id of a vector image, which is drawn only through its rasters.
    private readonly List<Bitmap?> _bitmaps = [];
    private readonly Dictionary<ImageId, IVectorImage> _vectors = [];
    private readonly Dictionary<(ImageId Image, int Width, int Height), ImageId?> _rasters = [];

    // The outer <svg> elements of inline SVG, one id per element, and what was last drawn of each.
    private readonly Dictionary<Element, ImageId> _svgElements = [];
    private readonly Dictionary<ImageId, InlineSvg> _inlineSvgs = [];

    // The slots of inline SVG rasters and elements that were dropped, taken again before the list grows: a hover colour
    // transition parses a new markup each frame, so its old rasters must not pile up.
    private readonly Stack<ImageId> _freeInlineSvgSlots = [];

    // The source each img shows (#1290): chosen from its srcset, sizes and picture, swapped once the new one has loaded. Weak,
    // so an img a script removed (or one of a navigated iframe) is not kept alive until the page navigates.
    private readonly ConditionalWeakTable<Element, ImageSource> _sources = new();

    // The base URLs of the documents of nested browsing contexts (iframes), which share the page's image cache.
    private readonly Dictionary<Document, Url> _documentBases = [];

    /// <summary>
    /// The decoded images loaded by URL and their pixel bytes (a vector image: those of its rasters), for the Memory tab
    /// (<see cref="Host.GetPerformanceMetrics"/>). Canvas bitmaps and inline SVG are not counted.
    /// </summary>
    public (int Count, long Bytes) DecodedImages()
    {
        var bytes = 0L;
        foreach (var id in _byUrl.Values)
        {
            if (_bitmaps[id.Value] is { } bitmap)
            {
                bytes += bitmap.Pixels.Length;
            }
        }

        foreach (var (key, raster) in _rasters)
        {
            if (raster is { } rasterId && _vectors.ContainsKey(key.Image) && _bitmaps[rasterId.Value] is { } bitmap)
            {
                bytes += bitmap.Pixels.Length;
            }
        }

        return (_byUrl.Count, bytes);
    }

    /// <summary>The base URL against which &lt;img src&gt; is resolved: the current top-level document's.</summary>
    public Url? BaseUrl { get; set; }

    /// <summary>The base URL of the &lt;img src&gt; of <paramref name="document"/> (a nested document), in place of <see cref="BaseUrl"/>.</summary>
    public void SetBaseUrl(Document document, Url baseUrl) => _documentBases[document] = baseUrl;

    /// <summary>Forgets the base URL of a nested document that was replaced or closed.</summary>
    public void RemoveBaseUrl(Document document) => _documentBases.Remove(document);

    public void Add(Url url, Bitmap bitmap)
    {
        _byUrl[url] = new ImageId(_bitmaps.Count);
        _bitmaps.Add(bitmap);
    }

    public void Add(Url url, IVectorImage image)
    {
        var id = new ImageId(_bitmaps.Count);
        _byUrl[url] = id;
        _bitmaps.Add(null);
        _vectors[id] = image;
    }

    /// <summary>
    /// Registers (or replaces) the bitmap of a canvas element under the element itself, so layout and paint find it like
    /// the image of an &lt;img&gt; and the id stays the same while the script draws. An empty bitmap removes it. Returns true
    /// if the element got or lost its id: the boxes of the last layout do not know it, so the next frame must lay out again.
    /// </summary>
    public bool SetElementImage(Element element, Bitmap bitmap)
    {
        if (bitmap.Width == 0 || bitmap.Height == 0)
        {
            return RemoveElementImage(element);
        }

        if (_byElement.TryGetValue(element, out var id))
        {
            _bitmaps[id.Value] = bitmap;
            return false;
        }

        _byElement[element] = new ImageId(_bitmaps.Count);
        _bitmaps.Add(bitmap);
        return true;
    }

    /// <summary>Whether a canvas element has its bitmap here.</summary>
    public bool HasElementImage(Element element) => _byElement.ContainsKey(element);

    /// <summary>Forgets the bitmap of a canvas element (no longer shown); true if it had one.</summary>
    public bool RemoveElementImage(Element element)
    {
        if (!_byElement.Remove(element, out var removed))
        {
            return false;
        }

        _bitmaps[removed.Value] = null;
        return true;
    }

    /// <summary>
    /// Sets the source an img shows (its current request, #1290); null forgets it. Layout takes the img's image and natural
    /// size (pixels divided by the source's density) from it.
    /// </summary>
    public void SetSource(Element img, ImageSource? source)
    {
        if (source is null)
        {
            _sources.Remove(img);
        }
        else
        {
            _sources.AddOrUpdate(img, source);
        }
    }

    /// <summary>The source an img shows (<c>currentSrc</c>); null before its first selection.</summary>
    public ImageSource? CurrentSource(Element img) => _sources.TryGetValue(img, out var source) ? source : null;

    public void Clear()
    {
        _byUrl.Clear();
        _sources.Clear();
        _byElement.Clear();
        _bitmaps.Clear();
        _vectors.Clear();
        _rasters.Clear();
        _svgElements.Clear();
        _inlineSvgs.Clear();
        _freeInlineSvgSlots.Clear();
        _documentBases.Clear();
    }

    /// <summary>
    /// An outer &lt;svg&gt; gets its id here on its first lookup (without natural size: layout takes it from the attributes);
    /// false without a vector image decoder.
    /// </summary>
    public bool TryGetImage(Element element, out Size naturalSize, out ImageId image)
    {
        if (vectorDecoder is not null && element.IsOuterSvg)
        {
            if (!_svgElements.TryGetValue(element, out image))
            {
                image = InlineSvgSlot(null);
                _svgElements[element] = image;
                _inlineSvgs[image] = new InlineSvg(element);
            }

            naturalSize = default;
            return true;
        }

        if (_byElement.TryGetValue(element, out image))
        {
            var bitmap = _bitmaps[image.Value]!;
            naturalSize = new Size(bitmap.Width, bitmap.Height);
            return true;
        }

        if (_sources.TryGetValue(element, out var source))
        {
            if (!TryGetImage(source.Url, out naturalSize, out image))
            {
                return false;
            }

            if (source.Density > 0 && source.Density != 1)
            {
                naturalSize = new Size(naturalSize.Width / source.Density, naturalSize.Height / source.Density);
            }

            return true;
        }

        var baseUrl = element.OwnerDocument is { } document && _documentBases.TryGetValue(document, out var own) ? own : BaseUrl;
        if (ResolveSource(element, baseUrl) is { } url)
        {
            return TryGetImage(url, out naturalSize, out image);
        }

        naturalSize = default;
        image = default;
        return false;
    }

    /// <summary>A vector image without a complete natural size reports 0 by 0 (layout then uses its ratio).</summary>
    public bool TryGetImage(Url url, out Size naturalSize, out ImageId image)
    {
        if (!_byUrl.TryGetValue(url, out image))
        {
            naturalSize = default;
            return false;
        }

        if (_vectors.TryGetValue(image, out var vector))
        {
            naturalSize = vector.Natural is { Width: { } width, Height: { } height } ? new Size(width, height) : default;
            return true;
        }

        var bitmap = _bitmaps[image.Value]!;
        naturalSize = new Size(bitmap.Width, bitmap.Height);
        return true;
    }

    /// <summary>
    /// The pixels of an &lt;img&gt; or a canvas element for the canvas API's drawImage (a vector image rasterised at its natural
    /// size); null while it is loading or broken.
    /// </summary>
    public Bitmap? GetElementBitmap(Element element)
    {
        if (!TryGetImage(element, out var naturalSize, out var image))
        {
            return null;
        }

        if (_vectors.ContainsKey(image))
        {
            return Raster(image, new Rect(0, 0, naturalSize.Width, naturalSize.Height), 1) is { } raster ? _bitmaps[raster.Value] : null;
        }

        return _bitmaps[image.Value];
    }

    public float? GetNaturalRatio(ImageId image) =>
        _vectors.TryGetValue(image, out var vector) && vector.Natural is not { Width: not null, Height: not null }
            ? vector.Natural.AspectRatio
            : null;

    public FontFace GetFont(FontFaceId id) => fonts.Get(id);

    public Bitmap GetImage(ImageId id) =>
        id.Value >= 0 && id.Value < _bitmaps.Count && _bitmaps[id.Value] is { } bitmap
            ? bitmap
            : throw new KeyNotFoundException($"No image {id.Value}.");

    /// <summary>
    /// The display list with every vector image replaced by a raster of it at its destination (or tile) size times
    /// <paramref name="devicePixelRatio"/>, so it stays sharp at every scale. Rasters are kept per size until the next
    /// document; an image that cannot be rasterised is left out. The items of the layers are rasterised the same way.
    /// </summary>
    public DisplayList RasterizeVectorImages(DisplayList list, float devicePixelRatio)
    {
        if (_vectors.Count == 0 && _inlineSvgs.Count == 0)
        {
            return list;
        }

        ForgetRemovedInlineSvgs();

        return list with
        {
            Items = RasterizeVectorImages(list.Items, devicePixelRatio),
            Layers = list.Layers.Count == 0
                ? list.Layers
                : [.. list.Layers.Select(layer => layer with { Items = RasterizeVectorImages(layer.Items, devicePixelRatio) })],
        };
    }

    private List<DisplayItem> RasterizeVectorImages(IReadOnlyList<DisplayItem> list, float devicePixelRatio)
    {
        var items = new List<DisplayItem>(list.Count);
        foreach (var item in list)
        {
            switch (item)
            {
                case DrawImage draw when _inlineSvgs.TryGetValue(draw.Image, out var svg):
                    if (Raster(svg, draw.Destination, devicePixelRatio) is { } inline)
                    {
                        items.Add(draw with { Image = inline });
                    }

                    break;
                case DrawImage draw when _vectors.ContainsKey(draw.Image):
                    if (Raster(draw.Image, draw.Destination, devicePixelRatio) is { } drawn)
                    {
                        items.Add(draw with { Image = drawn });
                    }

                    break;
                case DrawImageTiled tiled when _vectors.ContainsKey(tiled.Image):
                    if (Raster(tiled.Image, tiled.Tile, devicePixelRatio) is { } tile)
                    {
                        items.Add(tiled with { Image = tile });
                    }

                    break;
                case PushMask mask:
                    // Mask images (#1239) are rasterised like any image; an SVG that does not rasterise is a transparent layer.
                    items.Add(mask with
                    {
                        Layers = [.. mask.Layers.Select(layer => layer.Image is null ? layer
                            : layer with { Image = RasterizeVectorImages([layer.Image], devicePixelRatio).FirstOrDefault() })],
                    });
                    break;
                default:
                    items.Add(item);
                    break;
            }
        }

        return items;
    }

    private ImageId? Raster(ImageId image, Rect cssRect, float devicePixelRatio)
    {
        var width = DevicePixels(cssRect.Width, devicePixelRatio);
        var height = DevicePixels(cssRect.Height, devicePixelRatio);
        if (width <= 0 || height <= 0)
        {
            return null;
        }

        if (!_rasters.TryGetValue((image, width, height), out var raster))
        {
            if (_vectors[image].Rasterize(width, height) is { } bitmap)
            {
                raster = new ImageId(_bitmaps.Count);
                _bitmaps.Add(bitmap);
            }

            _rasters[(image, width, height)] = raster;
        }

        return raster;
    }

    // The raster of an inline <svg> at its drawn size: serialised again each frame, parsed again when the markup changed.
    private ImageId? Raster(InlineSvg svg, Rect cssRect, float devicePixelRatio)
    {
        var width = DevicePixels(cssRect.Width, devicePixelRatio);
        var height = DevicePixels(cssRect.Height, devicePixelRatio);
        if (width <= 0 || height <= 0 || vectorDecoder is null)
        {
            return null;
        }

        var markup = InlineSvgSerializer.Serialize(svg.Element, cssRect.Width, cssRect.Height);
        if (markup != svg.Markup)
        {
            FreeRasters(svg);
            svg.Markup = markup;
            svg.Image = vectorDecoder.Decode(System.Text.Encoding.UTF8.GetBytes(markup), "image/svg+xml");
        }

        if (!svg.Rasters.TryGetValue((width, height), out var raster))
        {
            if (svg.Image?.Rasterize(width, height) is { } bitmap)
            {
                raster = InlineSvgSlot(bitmap);
            }

            svg.Rasters[(width, height)] = raster;
        }

        return raster;
    }

    // An id for an inline SVG element or raster: a freed slot if there is one, else a new one.
    private ImageId InlineSvgSlot(Bitmap? bitmap)
    {
        if (_freeInlineSvgSlots.TryPop(out var id))
        {
            _bitmaps[id.Value] = bitmap;
            return id;
        }

        id = new ImageId(_bitmaps.Count);
        _bitmaps.Add(bitmap);
        return id;
    }

    private void FreeRasters(InlineSvg svg)
    {
        foreach (var raster in svg.Rasters.Values)
        {
            if (raster is { } id)
            {
                _bitmaps[id.Value] = null;
                _freeInlineSvgSlots.Push(id);
            }
        }

        svg.Rasters.Clear();
    }

    // An <svg> no longer in its document has no box any more: its id and rasters go back to the free slots.
    private void ForgetRemovedInlineSvgs()
    {
        List<Element>? removed = null;
        foreach (var element in _svgElements.Keys)
        {
            if (!element.IsConnected || !element.IsOuterSvg)
            {
                (removed ??= []).Add(element);
            }
        }

        foreach (var element in removed ?? [])
        {
            _svgElements.Remove(element, out var id);
            _inlineSvgs.Remove(id, out var svg);
            FreeRasters(svg!);
            _freeInlineSvgSlots.Push(id);
        }
    }

    private static int DevicePixels(float cssPx, float devicePixelRatio) =>
        (int)Math.Min(MaxRasterSide, Math.Ceiling(cssPx * devicePixelRatio - 0.01f));

    /// <summary>
    /// True for an SVG: by content type (image/svg+xml) or, whatever the type says, by content: after a byte order mark and
    /// white space the data is markup, and its first kilobyte holds an &lt;svg element. Raster formats never start with "&lt;".
    /// </summary>
    public static bool IsSvg(ReadOnlySpan<byte> data, string? mimeType)
    {
        if (string.Equals(mimeType, "image/svg+xml", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (data.StartsWith("﻿"u8))
        {
            data = data[3..];
        }

        data = data.TrimStart(" \t\r\n"u8);
        if (data.IsEmpty || data[0] != (byte)'<')
        {
            return false;
        }

        return data[..Math.Min(data.Length, SvgSniffLength)].IndexOf("<svg"u8) >= 0;
    }

    /// <summary>
    /// The absolute URL of an &lt;img src&gt; or a &lt;video poster&gt; (#1202), null if the element has none or it does not parse.
    /// </summary>
    public static Url? ResolveSource(Element element, Url? baseUrl) =>
        element.GetAttribute(element.LocalName == HtmlNames.Video ? "poster" : "src") is { Length: > 0 } src && Url.TryParse(src, baseUrl, out var url) ? url : null;

    private sealed class InlineSvg(Element element)
    {
        public Element Element { get; } = element;

        /// <summary>The markup last parsed; null before the first frame.</summary>
        public string? Markup { get; set; }

        public IVectorImage? Image { get; set; }

        public Dictionary<(int Width, int Height), ImageId?> Rasters { get; } = [];
    }
}
