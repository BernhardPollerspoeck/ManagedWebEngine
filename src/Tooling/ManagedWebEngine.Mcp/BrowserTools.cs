using System.ComponentModel;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ManagedWebEngine.Mcp;

/// <summary>The MCP tools: each one is a call of the session, whose <c>McpException</c>s become tool errors.</summary>
[McpServerToolType]
internal sealed class BrowserTools(BrowserSession session)
{
    [McpServerTool(Name = "navigate"), Description("Opens a URL (http, https, file, data or about:blank) or the path of a local file, waits until it has loaded and adds it to the history.")]
    public Task<string> Navigate([Description("The URL or file path to open.")] string url, CancellationToken cancellationToken) =>
        session.NavigateAsync(url, cancellationToken);

    [McpServerTool(Name = "screenshot"), Description("A PNG of the viewport (1024x768 CSS px), or of the whole page with full_page.")]
    public async Task<ImageContentBlock> Screenshot(
        // The name follows the tool's documented parameter name.
        [Description("Capture the whole page instead of the viewport (at most 16384 px tall).")] bool full_page = false,
        CancellationToken cancellationToken = default) =>
        ImageContentBlock.FromBytes(await session.ScreenshotAsync(full_page, cancellationToken), "image/png");

    [McpServerTool(Name = "read_page"), Description("The page as text in reading order: title, URL, scroll position, headings marked with #, every link marked [n] before its text, and the list of links with their targets.")]
    public Task<string> ReadPage(CancellationToken cancellationToken) => session.ReadPageAsync(cancellationToken);

    [McpServerTool(Name = "click"), Description("Clicks link n from read_page (scrolled into view first), or the point x, y of the viewport in CSS px. A click on a link opens it; a click that submits a form loads its result.")]
    public Task<string> Click(
        [Description("The number n of a link marked [n] by read_page.")] int? link = null,
        [Description("The x coordinate in the viewport, in CSS px.")] float? x = null,
        [Description("The y coordinate in the viewport, in CSS px.")] float? y = null,
        CancellationToken cancellationToken = default) =>
        session.ClickAsync(link, x, y, cancellationToken);

    [McpServerTool(Name = "scroll"), Description("Scrolls the page vertically by dy CSS px (positive scrolls down), kept inside the document.")]
    public Task<string> Scroll([Description("The distance in CSS px; positive scrolls down.")] float dy, CancellationToken cancellationToken) =>
        session.ScrollAsync(dy, cancellationToken);

    [McpServerTool(Name = "back"), Description("Goes back to the previous page in the history.")]
    public Task<string> Back(CancellationToken cancellationToken) => session.BackAsync(cancellationToken);

    [McpServerTool(Name = "forward"), Description("Goes forward to the next page in the history.")]
    public Task<string> Forward(CancellationToken cancellationToken) => session.ForwardAsync(cancellationToken);

    [McpServerTool(Name = "reload"), Description("Loads the current page again.")]
    public Task<string> Reload(CancellationToken cancellationToken) => session.ReloadAsync(cancellationToken);
}
