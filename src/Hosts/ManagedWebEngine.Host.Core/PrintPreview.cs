namespace ManagedWebEngine.Host;

/// <summary>
/// A print preview of <see cref="WebViewCore.RenderPrintPreviewAsync"/> (#1456): the document's page count in the print layout
/// of the options (whichever pages the page ranges select), and the pages asked for, in order.
/// </summary>
public sealed record PrintPreview(int TotalPages, IReadOnlyList<PrintPreviewPage> Pages);

/// <summary>
/// A page of a <see cref="PrintPreview"/>: its 1-based number in the document, its size in millimetres (its @page size or the
/// paper) and its pixels, PixelWidth x PixelHeight, BGRA8 premultiplied, PixelWidth * 4 bytes per row.
/// </summary>
public sealed record PrintPreviewPage(int Number, double WidthMm, double HeightMm, int PixelWidth, int PixelHeight, byte[] Pixels);
