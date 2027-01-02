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
/// The pixels of the images loaded by URL and of the vector rasters are kept under <paramref name="limitBytes"/> (#1466), least
/// recently drawn first out: an image loaded by URL keeps its encoded data and is decoded again by <paramref name="decoder"/>
/// when it is drawn (or read) after that, a raster is rasterised again. What a frame draws is never dropped for that frame.
/// </remarks>
internal sealed class ImageCache(IFontSystem fonts, IVectorImageDecoder? vectorDecoder = null, IImageDecoder? decoder = null,
    long limitBytes = ImageCache.DefaultLimitBytes, PagePerformance? performance = null) : IImageLookup, IPaintResources
{
    /// <summary>
    /// The default limit of the decoded pixels per page, 128 MiB: about 16 full-HD images or 128 images of a megapixel at
    /// once (BGRA, 4 bytes a pixel), far more than a screen shows, and the order of Chromium's budget for decoded software
    /// images; well below the renderer's memory limit, so a long-lived page (an SPA, a gallery, zooming) cannot fill it with
    /// pixels it no longer draws.
    /// </summary>
    public const long DefaultLimitBytes = 128L * 1024 * 1024;

    // What GetImage draws for data that no longer decodes: one transparent pixel.
    private static readonly Bitmap Nothing = new(1, 1, 4, new byte[4]);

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

    // The encoded data of the images loaded by URL, to decode them again once their pixels were dropped (#1466).
    private readonly Dictionary<ImageId, EncodedImage> _encoded = [];

    // A script's canvas asks for an image's pixels (#1648): its decoding counts as the script's.
    private bool _forScript;

    // The pixels under the limit, most recently drawn first: decoded images with their encoded data, and vector rasters.
    private readonly LinkedList<ImageId> _recent = new();
    private readonly Dictionary<ImageId, LinkedListNode<ImageId>> _recentNodes = [];
    private long _recentBytes;

    // The images the paint backend drew in the current frame (GetImage), spared by the limit until the next frame.
    private readonly HashSet<ImageId> _frameDrawn = [];

    // Which vector and size each raster id is, and the slots of forgotten rasters, taken again before the list grows.
    private readonly Dictionary<ImageId, (ImageId Image, int Width, int Height)> _rasterKeys = [];
    private readonly Stack<ImageId> _freeRasterSlots = [];

    /// <summary>The bytes of the pixels the limit applies to (decoded images that can be decoded again, vector rasters).</summary>
    internal long LimitedBytes => _recentBytes;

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

    /// <summary>
    /// A decoded image with its <paramref name="encoded"/> data: its pixels count against the limit and are decoded again from
    /// the data when they were dropped and the image is drawn again.
    /// </summary>
    public void Add(Url url, Bitmap bitmap, byte[] encoded, string? mimeType)
    {
        Add(url, bitmap);
        var id = _byUrl[url];
        if (decoder is null)
        {
            return;
        }

        _encoded[id] = new EncodedImage(encoded, mimeType, bitmap.Width, bitmap.Height);
        Track(id, bitmap);
        Trim(id);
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
        _encoded.Clear();
        _recent.Clear();
        _recentNodes.Clear();
        _recentBytes = 0;
        _rasterKeys.Clear();
        _freeRasterSlots.Clear();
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

        // The pixels may have been dropped under the limit: the size stays known.
        naturalSize = _encoded.TryGetValue(image, out var encoded)
            ? new Size(encoded.Width, encoded.Height)
            : new Size(_bitmaps[image.Value]!.Width, _bitmaps[image.Value]!.Height);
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

        // A canvas draws the image in a script: its decoding is script time, not counted as image decoding (#1648).
        _forScript = true;
        try
        {
            if (_vectors.ContainsKey(image))
            {
                return Raster(image, new Rect(0, 0, naturalSize.Width, naturalSize.Height), 1) is { } raster ? Decoded(raster) : null;
            }

            return Decoded(image);
        }
        finally
        {
            _forScript = false;
        }
    }

    public float? GetNaturalRatio(ImageId image) =>
        _vectors.TryGetValue(image, out var vector) && vector.Natural is not { Width: not null, Height: not null }
            ? vector.Natural.AspectRatio
            : null;

    public FontFace GetFont(FontFaceId id) => fonts.Get(id);

    /// <summary>
    /// The pixels the paint backend draws (#1466): those kept, or decoded (rasterised) again when the limit dropped them; then
    /// the limit holds again, sparing what the current frame drew. The backend asks only for what reaches the frame, so the
    /// images of the rest of the document can go. Should data no longer decode, a transparent pixel is drawn.
    /// </summary>
    public Bitmap GetImage(ImageId id)
    {
        if (id.Value < 0 || id.Value >= _bitmaps.Count)
        {
            throw new KeyNotFoundException($"No image {id.Value}.");
        }

        if (Decoded(id) is not { } bitmap)
        {
            return _encoded.ContainsKey(id) || _rasterKeys.ContainsKey(id) ? Nothing : throw new KeyNotFoundException($"No image {id.Value}.");
        }

        if (_recentNodes.ContainsKey(id) && _frameDrawn.Add(id))
        {
            Trim(_frameDrawn);
        }

        return bitmap;
    }

    /// <summary>
    /// The display list with every vector image replaced by a raster of it at its destination (or tile) size times
    /// <paramref name="devicePixelRatio"/>, so it stays sharp at every scale. Rasters are kept per size until the next
    /// document or until the limit drops them; an image that cannot be rasterised is left out. The items of the layers are
    /// rasterised the same way. It starts a frame: the rasters of its vector images at other sizes (an earlier zoom) go,
    /// and the pixels are trimmed to the limit, least recently drawn first; the backend's <see cref="GetImage"/> decodes or
    /// rasterises again what it draws. The list holds the whole document, so it decides nothing about what is drawn.
    /// </summary>
    public DisplayList RasterizeVectorImages(DisplayList list, float devicePixelRatio)
    {
        if (_vectors.Count == 0 && _inlineSvgs.Count == 0 && _encoded.Count == 0)
        {
            return list;
        }

        ForgetRemovedInlineSvgs();
        _frameDrawn.Clear();

        var drawn = new HashSet<ImageId>();
        var rasterized = list with
        {
            Items = RasterizeVectorImages(list.Items, devicePixelRatio, drawn),
            Layers = list.Layers.Count == 0
                ? list.Layers
                : [.. list.Layers.Select(layer => layer with { Items = RasterizeVectorImages(layer.Items, devicePixelRatio, drawn) })],
        };

        // A vector drawn at a new size (a zoom step) no longer needs its rasters at the other sizes.
        List<ImageId>? stale = null;
        foreach (var (raster, key) in _rasterKeys)
        {
            if (drawn.Contains(key.Image) && !drawn.Contains(raster))
            {
                (stale ??= []).Add(raster);
            }
        }

        foreach (var raster in stale ?? [])
        {
            Forget(raster);
        }

        Trim(static _ => false);
        return rasterized;
    }

    private List<DisplayItem> RasterizeVectorImages(IReadOnlyList<DisplayItem> list, float devicePixelRatio, HashSet<ImageId> drawn)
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
                    drawn.Add(draw.Image);
                    if (Raster(draw.Image, draw.Destination, devicePixelRatio) is { } raster)
                    {
                        drawn.Add(raster);
                        items.Add(draw with { Image = raster });
                    }

                    break;
                case DrawImageTiled tiled when _vectors.ContainsKey(tiled.Image):
                    drawn.Add(tiled.Image);
                    if (Raster(tiled.Image, tiled.Tile, devicePixelRatio) is { } tile)
                    {
                        drawn.Add(tile);
                        items.Add(tiled with { Image = tile });
                    }

                    break;
                case PushMask mask:
                    // Mask images (#1239) are rasterised like any image; an SVG that does not rasterise is a transparent layer.
                    items.Add(mask with
                    {
                        Layers = [.. mask.Layers.Select(layer => layer.Image is null ? layer
                            : layer with { Image = RasterizeVectorImages([layer.Image], devicePixelRatio, drawn).FirstOrDefault() })],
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
            if (Timed(() => _vectors[image].Rasterize(width, height)) is { } bitmap)
            {
                if (_freeRasterSlots.TryPop(out var slot))
                {
                    _bitmaps[slot.Value] = bitmap;
                }
                else
                {
                    slot = new ImageId(_bitmaps.Count);
                    _bitmaps.Add(bitmap);
                }

                raster = slot;
                _rasterKeys[slot] = (image, width, height);
                Track(slot, bitmap);
            }

            _rasters[(image, width, height)] = raster;
        }
        else if (raster is { } kept && _bitmaps[kept.Value] is not null)
        {
            // A raster the limit dropped keeps its id: GetImage rasterises it again if the backend draws it.
            Touch(kept);
        }

        return raster;
    }

    // The pixels of an image: those kept, or decoded (a raster: rasterised) again after the limit dropped them; null if none.
    private Bitmap? Decoded(ImageId id)
    {
        if (_bitmaps[id.Value] is { } bitmap)
        {
            Touch(id);
            return bitmap;
        }

        var decoded = _encoded.TryGetValue(id, out var encoded) ? Timed(() => decoder?.Decode(encoded.Data, encoded.MimeType))
            : _rasterKeys.TryGetValue(id, out var key) && _vectors.TryGetValue(key.Image, out var vector) ? Timed(() => vector.Rasterize(key.Width, key.Height))
            : null;
        if (decoded is null)
        {
            return null;
        }

        _bitmaps[id.Value] = decoded;
        Track(id, decoded);
        return decoded;
    }

    // A decode or an SVG raster of the engine thread, counted for the page's task split (#1648); not for a script's canvas.
    private T Timed<T>(Func<T> work)
    {
        if (performance is null || _forScript)
        {
            return work();
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return work();
        }
        finally
        {
            performance.AddImageDecode(System.Diagnostics.Stopwatch.GetTimestamp() - start);
        }
    }

    private void Track(ImageId id, Bitmap bitmap)
    {
        _recentNodes[id] = _recent.AddFirst(id);
        _recentBytes += bitmap.Pixels.Length;
    }

    private void Touch(ImageId id)
    {
        if (_recentNodes.TryGetValue(id, out var node) && node != _recent.First)
        {
            _recent.Remove(node);
            _recent.AddFirst(node);
        }
    }

    // Drops the least recently drawn pixels until the limit holds, never those of the current frame (or the image just added).
    private void Trim(ImageId keep) => Trim(id => id == keep);

    private void Trim(HashSet<ImageId> keep) => Trim(keep.Contains);

    private void Trim(Func<ImageId, bool> keep)
    {
        var node = _recent.Last;
        while (_recentBytes > limitBytes && node is not null)
        {
            var previous = node.Previous;
            if (!keep(node.Value))
            {
                Drop(node);
            }

            node = previous;
        }
    }

    // Drops the pixels; the id stays with its data (a raster: its vector and size), decoded or rasterised again when drawn.
    private void Drop(LinkedListNode<ImageId> node)
    {
        var id = node.Value;
        _recent.Remove(node);
        _recentNodes.Remove(id);
        _recentBytes -= _bitmaps[id.Value]!.Pixels.Length;
        _bitmaps[id.Value] = null;
    }

    // A raster of a size no longer drawn: forgotten with its pixels, its slot taken again.
    private void Forget(ImageId raster)
    {
        if (_recentNodes.TryGetValue(raster, out var node))
        {
            Drop(node);
        }

        _rasterKeys.Remove(raster, out var key);
        _rasters.Remove(key);
        _freeRasterSlots.Push(raster);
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
            var bytes = System.Text.Encoding.UTF8.GetBytes(markup);
            svg.Image = Timed(() => vectorDecoder.Decode(bytes, "image/svg+xml"));
        }

        if (!svg.Rasters.TryGetValue((width, height), out var raster))
        {
            if (Timed(() => svg.Image?.Rasterize(width, height)) is { } bitmap)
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

    private sealed record EncodedImage(byte[] Data, string? MimeType, int Width, int Height);

    private sealed class InlineSvg(Element element)
    {
        public Element Element { get; } = element;

        /// <summary>The markup last parsed; null before the first frame.</summary>
        public string? Markup { get; set; }

        public IVectorImage? Image { get; set; }

        public Dictionary<(int Width, int Height), ImageId?> Rasters { get; } = [];
    }
}
