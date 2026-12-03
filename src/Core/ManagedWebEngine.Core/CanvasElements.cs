using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Text;

namespace ManagedWebEngine.Core;

/// <summary>
/// The bitmaps of a page's &lt;canvas&gt; elements (#1200): created by the 2D canvas backend on getContext('2d'), sized by
/// the canvas's width and height attributes (300×150 by default) and created anew, cleared, when they change. A drawn
/// canvas is dirty until the next frame, which hands its pixels to the image cache under the element (the display list draws
/// it as an image), without a new layout as long as the canvas already had its id there. Only canvases shown in a document
/// of the page keep a bitmap in the image cache; a surface lives as long as its element (a canvas that is never inserted
/// stays a drawImage source while the script holds it, and goes with the garbage collector). A canvas with a WebGPU context
/// (#1219) instead presents its current texture in the frame after the script took it: the context reads it back as a
/// bitmap, which goes to the image cache the same way. A canvas has either context, never both. Engine thread only.
/// </summary>
internal sealed class CanvasElements(ImageCache images, ICanvas2DBackend? backend, IFontSystem fonts, ITextShaper shaper, IGpu? gpu = null)
    : IDisposable
{
    private readonly ConditionalWeakTable<Element, ICanvas2DSurface> _surfaces = new();
    private readonly ConditionalWeakTable<Element, IGpuCanvasContext> _gpuContexts = new();
    private readonly HashSet<Element> _dirty = [];
    private readonly HashSet<Element> _gpuDirty = [];

    /// <summary>True if a canvas was drawn on since the last frame.</summary>
    public bool HasDrawn => _dirty.Count > 0 || _gpuDirty.Count > 0;

    /// <summary>The page's WebGPU backend; null where the host has none.</summary>
    public IGpu? Gpu => gpu;

    /// <summary>The canvas's bitmap, created on the first call; a new, empty one when its size attributes changed. Null without a backend.</summary>
    public ICanvas2DSurface? GetOrCreate(Element canvas)
    {
        if (backend is null || _gpuContexts.TryGetValue(canvas, out _))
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
        _surfaces.AddOrUpdate(canvas, surface);
        _dirty.Add(canvas);
        return surface;
    }

    /// <summary>The canvas's WebGPU context, created on the first call at the canvas's size. Null without a backend or with a 2D context.</summary>
    public IGpuCanvasContext? GetOrCreateGpu(Element canvas)
    {
        if (gpu is null || _surfaces.TryGetValue(canvas, out _))
        {
            return null;
        }

        var (width, height) = SizeOf(canvas);
        if (!_gpuContexts.TryGetValue(canvas, out var context))
        {
            context = gpu.CreateCanvasContext(width, height);
            _gpuContexts.AddOrUpdate(canvas, context);
        }
        else if (context.Width != width || context.Height != height)
        {
            context.Resize(width, height);
        }

        return context;
    }

    /// <summary>The script took the WebGPU context's current texture: the next frame presents it.</summary>
    public void GpuDrawn(Element canvas)
    {
        if (_gpuContexts.TryGetValue(canvas, out _))
        {
            _gpuDirty.Add(canvas);
        }
    }

    /// <summary>The script drew on the canvas.</summary>
    public void Drawn(Element canvas)
    {
        if (_surfaces.TryGetValue(canvas, out _))
        {
            _dirty.Add(canvas);
        }
    }

    /// <summary>The current pixels of a canvas that has a bitmap; null otherwise.</summary>
    public Bitmap? Snapshot(Element canvas) => GetExisting(canvas)?.Snapshot();

    /// <summary>
    /// Before a frame: a canvas whose size attributes changed gets its new, empty bitmap; every drawn canvas shown in one of
    /// <paramref name="documents"/> hands its pixels to the image cache, and a canvas no longer shown leaves it. Returns true
    /// if a canvas got or lost its id in the image cache: the last layout's boxes do not know that, so the frame lays out again.
    /// </summary>
    public bool Flush(IReadOnlySet<Document> documents)
    {
        var idsChanged = false;
        foreach (var (canvas, surface) in _surfaces.ToList())
        {
            if (!canvas.IsConnected || canvas.OwnerDocument is not { } document || !documents.Contains(document))
            {
                idsChanged |= images.RemoveElementImage(canvas);
                continue;
            }

            var (width, height) = SizeOf(canvas);
            if (surface.Width != width || surface.Height != height)
            {
                GetOrCreate(canvas);
            }
            else if (!images.HasElementImage(canvas))
            {
                // Inserted (again) since the last frame.
                _dirty.Add(canvas);
            }
        }

        foreach (var canvas in _dirty)
        {
            if (canvas.IsConnected && canvas.OwnerDocument is { } document && documents.Contains(document)
                && _surfaces.TryGetValue(canvas, out var surface))
            {
                idsChanged |= images.SetElementImage(canvas, surface.Snapshot());
            }
        }

        _dirty.Clear();

        foreach (var (canvas, context) in _gpuContexts.ToList())
        {
            var shown = canvas.IsConnected && canvas.OwnerDocument is { } document && documents.Contains(document);
            // Present every drawn context, shown or not, so the next getCurrentTexture() starts a new frame.
            var frame = _gpuDirty.Contains(canvas) ? context.Present() : null;
            if (!shown)
            {
                idsChanged |= images.RemoveElementImage(canvas);
            }
            else if (frame is not null)
            {
                idsChanged |= images.SetElementImage(canvas, frame);
            }
        }

        _gpuDirty.Clear();
        return idsChanged;
    }

    /// <summary>A new top-level document: every canvas of the old one goes (the image cache is cleared with it).</summary>
    public void Clear()
    {
        foreach (var (_, surface) in _surfaces)
        {
            surface.Dispose();
        }

        _surfaces.Clear();
        _dirty.Clear();
        foreach (var (_, context) in _gpuContexts)
        {
            context.Dispose();
        }

        _gpuContexts.Clear();
        _gpuDirty.Clear();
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
        return _surfaces.TryGetValue(canvas, out _) ? GetOrCreate(canvas) : null;
    }
}
