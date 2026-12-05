using System.Globalization;
using ManagedWebEngine.Host;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// Printing to PDF (#1301): beforeprint, a print layout of the top-level document (media type print, @page size and margins)
/// apart from the screen layout, pagination, one PDF page per selected page painted from its display list, afterprint.
/// </summary>
internal sealed partial class Page
{
    // Chrome's default margins when neither the host nor an @page rule sets one: 1 cm.
    private const float DefaultMargin = 96 / 2.54f;

    /// <summary>True from beforeprint to afterprint: matchMedia('print') matches.</summary>
    public bool Printing { get; private set; }

    public void PrintToPdf(PrintToPdf request)
    {
        var (pageCount, error, pdf) = Print(request);
        if (pdf is not null)
        {
            for (var offset = 0; offset < pdf.Length; offset += PrintData.MaxChunk)
            {
                Publish(new PrintData(_id, request.RequestId, pdf.AsSpan(offset, Math.Min(PrintData.MaxChunk, pdf.Length - offset)).ToArray()));
            }
        }

        Publish(new PrintFinished(_id, request.RequestId, pageCount, error));
    }

    private (int PageCount, string? Error, byte[]? Pdf) Print(PrintToPdf request)
    {
        if (_top.Document is null)
        {
            return (0, "The page has no document to print.", null);
        }

        if (!TryParsePageRanges(request.PageRanges, out var ranges))
        {
            return (0, $"The page ranges \"{request.PageRanges}\" are not valid.", null);
        }

        Printing = true;
        try
        {
            // Scripts may change the document in beforeprint; they see matchMedia('print') match.
            _top.Scripts?.FireWindowEvent("beforeprint");
            var document = _top.Document;
            if (document is null)
            {
                return (0, "The page has no document to print.", null);
            }

            var scale = Math.Clamp(request.Scale is > 0 ? request.Scale : 1, 0.1f, 2f);
            var paper = new Size(request.PaperWidth, request.PaperHeight);
            if (request.Landscape != paper.Width > paper.Height)
            {
                paper = new Size(paper.Height, paper.Width);
            }

            // The layout width comes from the first page; each page has its own height and margins from its @page rules.
            var first = PageBox(document, paper, 0, request, paper);
            var content = new Size(Math.Max(1, (first.Size.Width - first.Left - first.Right) / scale),
                Math.Max(1, (first.Size.Height - first.Top - first.Bottom) / scale));
            var pipeline = _top.Pipeline;
            var fragments = pipeline.LayOutForPrint(document, content);
            var boxes = new List<PrintedPageBox> { PageBox(document, paper, 0, request, content) };
            PrintedPageBox BoxOf(int index)
            {
                while (boxes.Count <= index)
                {
                    boxes.Add(PageBox(document, paper, boxes.Count, request, content));
                }

                return boxes[index];
            }

            var tops = pipeline.Paginate(fragments, index =>
            {
                var box = BoxOf(index);
                return Math.Max(1, (box.Size.Height - box.Top - box.Bottom) / scale);
            });
            var links = _top.BaseUrl is { } baseUrl ? PageTextBuilder.Build(fragments, baseUrl).Links : [];
            using var output = new MemoryStream();
            var written = 0;
            using (var pdf = Services.Paint.CreatePdf(output))
            {
                for (var index = 0; index < tops.Count; index++)
                {
                    if (ranges.Count > 0 && !ranges.Any(range => index + 1 >= range.First && index + 1 <= range.Last))
                    {
                        continue;
                    }

                    var box = BoxOf(index);
                    var top = tops[index];
                    var bottom = index + 1 < tops.Count ? tops[index + 1] : fragments.DocumentSize.Height;
                    var pageContent = new Size(content.Width, Math.Max(1, (box.Size.Height - box.Top - box.Bottom) / scale));
                    var toPage = new Matrix2D(scale, 0, 0, scale, box.Left, box.Top);
                    var surface = pdf.BeginPage(box.Size);
                    pipeline.PaintPrintedPage(fragments, surface, pageContent, top, bottom, toPage, request.Backgrounds);
                    foreach (var link in links)
                    {
                        var visibleTop = Math.Max(link.Y, top);
                        var visibleBottom = Math.Min(link.Y + link.Height, bottom);
                        if (visibleBottom > visibleTop && link.Width > 0 && Uri.TryCreate(link.Href, UriKind.Absolute, out _))
                        {
                            pdf.AddLink(new Rect(box.Left + link.X * scale, box.Top + (visibleTop - top) * scale, link.Width * scale,
                                (visibleBottom - visibleTop) * scale), link.Href);
                        }
                    }

                    pdf.EndPage();
                    written++;
                }

                if (written == 0)
                {
                    return (0, $"The page ranges \"{request.PageRanges}\" select none of the {tops.Count} pages.", null);
                }

                pdf.Close();
            }

            return (written, null, output.ToArray());
        }
        finally
        {
            Printing = false;
            if (_top.Document is { } document)
            {
                _top.Pipeline.EndPrint(document, _top.Viewport, DeviceScale);
            }

            _top.Scripts?.FireWindowEvent("afterprint");
            RequestFrame();
        }
    }

    /// <summary>A page's size and margins in CSS px.</summary>
    private readonly record struct PrintedPageBox(Size Size, float Top, float Right, float Bottom, float Left);

    // The page's @page size wins over the host's paper (as in Chrome's print dialog); a margin the host sets wins over @page.
    private PrintedPageBox PageBox(Dom.Document document, Size paper, int index, PrintToPdf request, Size content)
    {
        var style = _top.Pipeline.PageStyle(document, content, index, paper);
        var size = style.Size ?? paper;
        return new PrintedPageBox(size, request.MarginTop ?? style.MarginTop ?? DefaultMargin, request.MarginRight ?? style.MarginRight ?? DefaultMargin,
            request.MarginBottom ?? style.MarginBottom ?? DefaultMargin, request.MarginLeft ?? style.MarginLeft ?? DefaultMargin);
    }

    /// <summary>"1-3, 5, 8-": 1-based inclusive ranges; empty selects every page.</summary>
    internal static bool TryParsePageRanges(string? text, out List<(int First, int Last)> ranges)
    {
        ranges = [];
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        foreach (var part in text.Split(',', StringSplitOptions.TrimEntries))
        {
            var dash = part.IndexOf('-');
            var firstText = dash < 0 ? part : part[..dash].Trim();
            var lastText = dash < 0 ? part : part[(dash + 1)..].Trim();
            var first = firstText.Length == 0 ? 1 : int.TryParse(firstText, NumberStyles.None, CultureInfo.InvariantCulture, out var f) ? f : -1;
            var last = lastText.Length == 0 ? int.MaxValue : int.TryParse(lastText, NumberStyles.None, CultureInfo.InvariantCulture, out var l) ? l : -1;
            if (part.Length == 0 || first < 1 || last < first)
            {
                ranges = [];
                return false;
            }

            ranges.Add((first, last));
        }

        return true;
    }
}
