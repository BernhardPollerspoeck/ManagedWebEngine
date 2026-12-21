using ManagedWebEngine.Primitives;
using SkiaSharp;

namespace ManagedWebEngine.Paint.Skia;

/// <summary>
/// A PDF document of <see cref="SkiaPaintBackend"/> (#1301) on Skia's PDF backend (SKDocument.CreatePdf): glyph runs become
/// PDF text with the font embedded (selectable and searchable), links URI annotations.
/// </summary>
internal sealed class SkiaPdfDocument : IPdfDocument
{
    // PDF user space is in points: 72 per inch, CSS has 96 px per inch.
    private const float PointsPerPx = 0.75f;

    private readonly SKManagedWStream _stream;
    private readonly SKDocument _document;
    private SKCanvas? _page;
    private bool _closed;

    /// <param name="title">The document's title in the PDF's metadata (#1455); empty for none.</param>
    public SkiaPdfDocument(Stream output, string title = "")
    {
        ArgumentNullException.ThrowIfNull(output);
        _stream = new SKManagedWStream(output, false);
        _document = SKDocument.CreatePdf(_stream, new SKDocumentPdfMetadata { Title = title, Creator = "ManagedWebEngine", Producer = "ManagedWebEngine" })
                    ?? throw new InvalidOperationException("Skia could not create a PDF document.");
    }

    public IRenderSurface BeginPage(Size sizeCssPx)
    {
        ObjectDisposedException.ThrowIf(_closed, this);
        if (_page is not null)
        {
            throw new InvalidOperationException("The current page has not ended.");
        }

        _page = _document.BeginPage(sizeCssPx.Width * PointsPerPx, sizeCssPx.Height * PointsPerPx);
        _page.Scale(PointsPerPx);
        return new SkiaRenderSurface(_page, new PixelSize((int)Math.Ceiling(sizeCssPx.Width), (int)Math.Ceiling(sizeCssPx.Height)));
    }

    public void AddLink(Rect rectCssPx, string url)
    {
        ArgumentNullException.ThrowIfNull(url);
        var page = _page ?? throw new InvalidOperationException("No page has begun.");
        using var data = page.DrawUrlAnnotation(new SKRect(rectCssPx.X, rectCssPx.Y, rectCssPx.X + rectCssPx.Width, rectCssPx.Y + rectCssPx.Height), url);
    }

    public void EndPage()
    {
        if (_page is null)
        {
            throw new InvalidOperationException("No page has begun.");
        }

        _document.EndPage();
        _page = null;
    }

    public void Close()
    {
        if (_closed)
        {
            return;
        }

        _closed = true;
        _document.Close();
        _stream.Flush();
    }

    public void Dispose()
    {
        _document.Dispose();
        _stream.Dispose();
    }
}
