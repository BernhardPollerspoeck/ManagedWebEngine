using System.Text;
using System.Text.RegularExpressions;

namespace ManagedWebEngine.Host.Headless.Tests;

/// <summary>The headless host's <c>render --pdf</c> (#1301): a valid PDF with the expected pages, counted from its structure.</summary>
public sealed partial class PdfRenderTests
{
    [Fact]
    public async Task Render_pdf_writes_a_valid_pdf_with_one_page_object_per_page()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-pdf-");
        try
        {
            var page = Path.Combine(folder.FullName, "article.html");
            await File.WriteAllTextAsync(page, "<!DOCTYPE html><style>@page { size: 400px 300px; margin: 50px } body { margin: 0 } "
                + "div { height: 90px } .last { break-before: page }</style>" + string.Concat(Enumerable.Repeat("<div></div>", 6))
                + "<div class=last></div><p><a href='https://example.test/'>a link</a></p>", TestContext.Current.CancellationToken);
            var pdfPath = Path.Combine(folder.FullName, "out.pdf");

            var result = await HeadlessRenderer.RenderToPngAsync(new Uri(page).AbsoluteUri, 800, 600, 1, false, string.Empty,
                TestContext.Current.CancellationToken, pdfPath: pdfPath);

            Assert.True(result.Succeeded, result.Error);
            Assert.False(result.PngWritten);
            Assert.Equal(4, result.PdfPages);
            var pdf = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(pdfPath, TestContext.Current.CancellationToken));
            Assert.StartsWith("%PDF-1.", pdf, StringComparison.Ordinal);
            Assert.EndsWith("%%EOF\n", pdf, StringComparison.Ordinal);
            Assert.Contains("startxref", pdf, StringComparison.Ordinal);
            Assert.Equal(4, PageObject().Count(pdf));
            Assert.Matches(@"/Type /Pages\s*/Count 4", pdf);
            Assert.Contains("/URI (https://example.test/)", pdf, StringComparison.Ordinal);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_pdf_cannot_be_combined_with_a_full_page_png_and_a_png_needs_a_path()
    {
        await Assert.ThrowsAsync<ArgumentException>("fullPage", () => HeadlessRenderer.RenderToPngAsync("about:blank", 800, 600, 1,
            true, "out.png", TestContext.Current.CancellationToken, pdfPath: "out.pdf"));
        await Assert.ThrowsAsync<ArgumentException>("outputPath", () => HeadlessRenderer.RenderToPngAsync("about:blank", 800, 600, 1,
            false, string.Empty, TestContext.Current.CancellationToken));
    }

    [GeneratedRegex(@"/Type /Page\b(?!s)")]
    private static partial Regex PageObject();
}
