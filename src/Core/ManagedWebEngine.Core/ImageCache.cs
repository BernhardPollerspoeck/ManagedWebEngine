using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The image cache of one page (design section 4.8): assigns <see cref="ImageId"/>s to decoded images by URL and answers
/// layout (<see cref="IImageLookup"/>) and paint (<see cref="IPaintResources"/>). Engine thread only.
/// </summary>
internal sealed class ImageCache(IFontSystem fonts) : IImageLookup, IPaintResources
{
    private readonly Dictionary<Url, ImageId> _byUrl = [];
    private readonly List<Bitmap> _bitmaps = [];

    /// <summary>The base URL against which &lt;img src&gt; is resolved: the current document's.</summary>
    public Url? BaseUrl { get; set; }

    public void Add(Url url, Bitmap bitmap)
    {
        _byUrl[url] = new ImageId(_bitmaps.Count);
        _bitmaps.Add(bitmap);
    }

    public void Clear()
    {
        _byUrl.Clear();
        _bitmaps.Clear();
    }

    public bool TryGetImage(Element element, out Size naturalSize, out ImageId image)
    {
        if (ResolveSource(element, BaseUrl) is { } url)
        {
            return TryGetImage(url, out naturalSize, out image);
        }

        naturalSize = default;
        image = default;
        return false;
    }

    public bool TryGetImage(Url url, out Size naturalSize, out ImageId image)
    {
        if (_byUrl.TryGetValue(url, out image))
        {
            var bitmap = _bitmaps[image.Value];
            naturalSize = new Size(bitmap.Width, bitmap.Height);
            return true;
        }

        naturalSize = default;
        return false;
    }

    public FontFace GetFont(FontFaceId id) => fonts.Get(id);

    public Bitmap GetImage(ImageId id) =>
        id.Value >= 0 && id.Value < _bitmaps.Count ? _bitmaps[id.Value] : throw new KeyNotFoundException($"No image {id.Value}.");

    /// <summary>The absolute URL of an &lt;img src&gt;, null if the element has none or it does not parse.</summary>
    public static Url? ResolveSource(Element element, Url? baseUrl) =>
        element.GetAttribute("src") is { Length: > 0 } src && Url.TryParse(src, baseUrl, out var url) ? url : null;
}
