using ManagedWebEngine.Host;
using ManagedWebEngine.Net.HttpClient;
using Session = ManagedWebEngine.Core.Tests.TextSelectionTests.Session;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// The host's context menu (#1296): after a contextmenu event the page did not cancel, the page reports what is under the
/// pointer (or the focused element, for the keyboard); "Inspect" and "Save image as" come back as host messages.
/// </summary>
public sealed class ContextMenuTests
{
    private static readonly PageId Page = TextSelectionTests.Page;

    // A link, an image inside a link, a text field, plain text, an iframe with a link and a box that cancels contextmenu.
    private const string Html = """
        <style>body{margin:0;font:20px/30px sans-serif}*{box-sizing:border-box}
        .at{position:absolute;display:block;margin:0;width:100px;height:40px}</style>
        <a class="at" style="left:0;top:0" href="https://elsewhere.test/next">Next
          page</a>
        <a class="at" style="left:0;top:50px" href="https://elsewhere.test/pictures"><img src="http://127.0.0.1:9/pic.png" alt="pic" style="display:block;width:100px;height:40px"></a>
        <input id="field" class="at" style="left:0;top:100px;height:30px" value="hello">
        <p class="at" style="left:0;top:150px;width:300px">plain words</p>
        <iframe class="at" style="left:200px;top:0;width:150px;height:100px;border:0" srcdoc="<body style='margin:0'><a href='https://elsewhere.test/inner' style='display:block;height:40px'>inner</a>"></iframe>
        <div id="cancel" class="at" style="left:200px;top:120px"></div>
        <script>document.getElementById('cancel').addEventListener('contextmenu', e => e.preventDefault());</script>
        """;

    // The image's request goes to a closed local port: it fails as a broken image, the page loads.
    private static Task<Session> OpenAsync() => Session.OpenAsync(Html, new HttpClientTransport(), scripts: true);

    private static async Task<ContextMenuRequested?> RightClickAsync(Session session, float x, float y)
    {
        await session.SendAsync(new PointerInput(Page, PointerAction.Down, x, y, MouseButton.Right, MouseButtons.Right, Modifiers.None, 1000));
        await session.SendAsync(new PointerInput(Page, PointerAction.Up, x, y, MouseButton.Right, MouseButtons.None, Modifiers.None, 1050));
        return (await session.SyncAsync()).OfType<ContextMenuRequested>().SingleOrDefault();
    }

    [Fact]
    public async Task A_right_click_reports_the_link_the_image_in_it_the_text_field_and_the_selection()
    {
        await using var session = await OpenAsync();

        var link = await RightClickAsync(session, 20, 20);
        Assert.NotNull(link);
        Assert.Equal((20f, 20f), (link.X, link.Y));
        Assert.Equal(("https://elsewhere.test/next", "Next page"), (link.LinkUrl, link.LinkText));
        Assert.Equal((null, ContextMenuMediaKind.None), (link.MediaUrl, link.MediaKind));
        Assert.Null(link.SelectionText);
        Assert.False(link.IsEditable);
        Assert.StartsWith("data:text/html", link.PageUrl, StringComparison.Ordinal);
        Assert.Equal(link.PageUrl, link.FrameUrl);
        Assert.NotNull(link.NodeId);

        // An image inside a link: both are set.
        var image = await RightClickAsync(session, 20, 70);
        Assert.Equal(("http://127.0.0.1:9/pic.png", ContextMenuMediaKind.Image), (image!.MediaUrl, image.MediaKind));
        Assert.Equal("https://elsewhere.test/pictures", image.LinkUrl);

        var field = await RightClickAsync(session, 20, 115);
        Assert.True(field!.IsEditable);
        Assert.Null(field.LinkUrl);

        var plain = await RightClickAsync(session, 20, 165);
        Assert.Equal((null, null, false, null), (plain!.LinkUrl, plain.MediaUrl, plain.IsEditable, plain.SelectionText));

        // With a selection (Ctrl+A in the page, once a click on the text took the focus from the field) its text comes along.
        await session.ClickAsync(20, 165, 3000);
        await session.KeyAsync("a", Modifiers.Control);
        var selected = await RightClickAsync(session, 20, 165);
        Assert.Contains("plain words", selected!.SelectionText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_cancelled_contextmenu_sends_nothing()
    {
        await using var session = await OpenAsync();

        Assert.Null(await RightClickAsync(session, 220, 140));
    }

    [Fact]
    public async Task In_an_iframe_the_frame_url_is_set_and_inspect_reveals_the_iframe_element()
    {
        await using var session = await OpenAsync();

        var inner = await RightClickAsync(session, 210, 20);

        Assert.NotNull(inner);
        Assert.Equal((210f, 20f), (inner.X, inner.Y));
        Assert.Equal("https://elsewhere.test/inner", inner.LinkUrl);
        Assert.Equal("about:srcdoc", inner.FrameUrl);
        Assert.StartsWith("data:text/html", inner.PageUrl, StringComparison.Ordinal);

        // The node is the iframe element of the top-level document, which the inspector shows.
        await session.SendAsync(new InspectNode(Page, inner.NodeId!.Value));
        var inspected = (await session.SyncAsync()).OfType<NodeInspected>().Single();
        Assert.Equal(inner.NodeId, inspected.NodeId);
        Assert.Equal("iframe", inspected.Path[^1].Name, ignoreCase: true);
    }

    [Theory]
    [InlineData("F10", Modifiers.Shift)]
    [InlineData("ContextMenu", Modifiers.None)]
    public async Task Shift_F10_and_the_context_menu_key_open_the_menu_at_the_focused_element(string key, Modifiers modifiers)
    {
        await using var session = await OpenAsync();
        await session.ClickAsync(20, 115, 1000);

        await session.SendAsync(new KeyInput(Page, KeyAction.Down, key, key, modifiers, false, 2000));
        var menu = (await session.SyncAsync()).OfType<ContextMenuRequested>().Single();

        Assert.Equal((0f, 100f), (menu.X, menu.Y));
        Assert.True(menu.IsEditable);
    }

    [Fact]
    public async Task A_right_click_focuses_the_text_field_under_it()
    {
        await using var session = await OpenAsync();

        Assert.True((await RightClickAsync(session, 20, 115))!.IsEditable);
        // The context menu key now opens the menu at the field: it has the focus.
        await session.SendAsync(new KeyInput(Page, KeyAction.Down, "ContextMenu", "ContextMenu", Modifiers.None, false, 2000));
        var menu = (await session.SyncAsync()).OfType<ContextMenuRequested>().Single();

        Assert.Equal((0f, 100f, true), (menu.X, menu.Y, menu.IsEditable));
    }

    [Fact]
    public async Task DownloadUrl_starts_a_download_of_the_url()
    {
        await using var session = await OpenAsync();

        await session.SendAsync(new DownloadUrl(Page, "data:text/plain,hello"));
        var started = await session.ReadUntilAsync<DownloadStarted>();

        Assert.Equal("data:text/plain,hello", started.Url);
        Assert.Equal(5, started.TotalBytes);
    }
}
