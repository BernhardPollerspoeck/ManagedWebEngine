using ManagedWebEngine.Css;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Gpu;
using ManagedWebEngine.Images;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>The canvas part of the script host (#1200): the bitmaps of canvas elements and their image sources.</summary>
internal sealed partial class ScriptRunner
{
    ICanvas2DSurface? IScriptHost.GetCanvas2D(Element canvas) => _context?.Page.Canvases.GetOrCreate(canvas);

    IGpu? IScriptHost.Gpu => _context?.Page.Canvases.Gpu;

    IGpuCanvasContext? IScriptHost.GetGpuCanvas(Element canvas) => _context?.Page.Canvases.GetOrCreateGpu(canvas);

    void IScriptHost.GpuCanvasDrawn(Element canvas) => _context?.Page.Canvases.GpuDrawn(canvas);

    IWebGlContext? IScriptHost.GetWebGl(Element canvas, WebGlContextAttributes attributes, bool webgl2)
    {
        if (_context?.Page.Canvases.GetOrCreateWebGl(canvas, attributes, webgl2) is not { } context)
        {
            return null;
        }

        // WebGL's errors go to the console as warnings, as Chrome's do.
        if (context.Warning is null)
        {
            context.Warning = text => Log(Host.ConsoleLevel.Warn, text, _document.Url.Href);
        }
        return context;
    }

    void IScriptHost.CanvasDrawn(Element canvas)
    {
        if (_context is null)
        {
            return;
        }

        _context.Page.Canvases.Drawn(canvas);
    }

    Bitmap? IScriptHost.GetCanvasImageSource(Element element)
    {
        if (_context is null || !element.IsHtml)
        {
            return null;
        }

        return element.LocalName switch
        {
            HtmlNames.Canvas => _context.Page.Canvases.Snapshot(element),
            HtmlNames.Img => _context.Page.Images.GetElementBitmap(element),
            // The current frame of a <video> (#1512, new VideoFrame(video)); the canvas and WebGL bindings take no video yet.
            HtmlNames.Video => _context.Page.Media.TryGet(element, out var media) ? media.Frame : null,
            _ => null,
        };
    }

    Color? IScriptHost.ParseCanvasColor(string text)
    {
        // A colour as the color property's own parse takes it; currentcolor is black outside a canvas's style (HTML, §4.12.5.1.17).
        var trimmed = text.Trim();
        if (trimmed.Length == 0 || trimmed.AsSpan().IndexOfAny(";{}!") >= 0)
        {
            return null;
        }

        var options = new CssParseOptions(_document.Url, CssOrigin.Author);
        var block = _cssParser.ParseDeclarations("color: " + trimmed, options);
        foreach (var declaration in block.Declarations)
        {
            switch (declaration.Value)
            {
                case CssColorValue color:
                    return color.Value;
                case CssKeyword { Value: Keyword.Transparent }:
                    return new Color(0, 0, 0, 0);
                case CssKeyword { Value: Keyword.CurrentColor }:
                    return new Color(0, 0, 0, 255);
            }
        }

        return null;
    }
}
