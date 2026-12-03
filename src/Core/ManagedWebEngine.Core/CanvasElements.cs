using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The bitmaps of a page's &lt;canvas&gt; elements (#1200): created by the 2D canvas backend on getContext('2d'), sized by
/// the canvas's width and height attributes (300×150 by default) and created anew, cleared, when they change. A drawn
/// canvas is dirty until the next frame, which hands its pixels to the image cache under the element (the display list draws
/// it as an image) without a new layout. Engine thread only.
/// </summary>
internal sealed class CanvasElements(ImageCache images, ICanvas2DBackend? backend, IFontSystem fonts, ITextShaper shaper) : IDisposable
{
    private readonly Dictionary<Element, ICanvas2DSurface> _surfaces = [];
    private readonly HashSet<Element> _dirty = [];

    /// <summary>True if a canvas was drawn on since the last frame.</summary>
    public bool HasDrawn => _dirty.Count > 0;

    /// <summary>The canvas's bitmap, created on the first call; a new, empty one when its size attributes changed. Null without a backend.</summary>
    public ICanvas2DSurface? GetOrCreate(Element canvas)
    {
        if (backend is null)
        {
            return null;
        }

        var (width, height) = SizeOf(canvas);
        if (_surfaces.TryGetValue(canvas, out var surface))
        {
            if (surface.Width == width && surface.Height == height)
            {
                return surface;
            }

            surface.Dispose();
        }

        surface = backend.CreateSurface(width, height, fonts, shaper);
        _surfaces[canvas] = surface;
        _dirty.Add(canvas);
        return surface;
    }

    /// <summary>The script drew on the canvas.</summary>
    public void Drawn(Element canvas)
    {
        if (_surfaces.ContainsKey(canvas))
        {
            _dirty.Add(canvas);
        }
    }

    /// <summary>The current pixels of a canvas that has a bitmap; null otherwise.</summary>
    public Bitmap? Snapshot(Element canvas) => GetExisting(canvas)?.Snapshot();

    /// <summary>
    /// Before a frame: a canvas whose size attributes changed gets its new, empty bitmap, and every drawn canvas's pixels go
    /// to the image cache.
    /// </summary>
    public void Flush()
    {
        foreach (var canvas in _surfaces.Keys.ToList())
        {
            var (width, height) = SizeOf(canvas);
            if (_surfaces[canvas].Width != width || _surfaces[canvas].Height != height)
            {
                GetOrCreate(canvas);
            }
        }

        foreach (var canvas in _dirty)
        {
            if (_surfaces.TryGetValue(canvas, out var surface))
            {
                images.SetElementImage(canvas, surface.Snapshot());
            }
        }

        _dirty.Clear();
    }

    /// <summary>A new top-level document: every canvas of the old one goes (the image cache is cleared with it).</summary>
    public void Clear()
    {
        foreach (var surface in _surfaces.Values)
        {
            surface.Dispose();
        }

        _surfaces.Clear();
        _dirty.Clear();
    }

    public void Dispose() => Clear();

    /// <summary>
    /// The size of a canvas's bitmap (HTML, §4.12.5): its width and height attributes as non-negative integers, 300 and 150
    /// where they are missing or do not parse.
    /// </summary>
    public static (int Width, int Height) SizeOf(Element canvas) =>
        (Dimension(canvas.GetAttribute("width"), 300), Dimension(canvas.GetAttribute("height"), 150));

    // The rules for parsing non-negative integers: leading white space, an optional +, digits; anything after them is ignored.
    private static int Dimension(string? value, int fallback)
    {
        if (value is null)
        {
            return fallback;
        }

        var text = value.AsSpan().TrimStart(" \t\n\f\r");
        if (text.StartsWith("+"))
        {
            text = text[1..];
        }

        var digits = 0;
        while (digits < text.Length && char.IsAsciiDigit(text[digits]))
        {
            digits++;
        }

        return digits > 0 && int.TryParse(text[..digits], out var parsed) ? parsed : fallback;
    }

    private ICanvas2DSurface? GetExisting(Element canvas)
    {
        if (!_surfaces.ContainsKey(canvas))
        {
            return null;
        }

        return GetOrCreate(canvas);
    }
}
