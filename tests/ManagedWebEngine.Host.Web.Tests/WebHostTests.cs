using System.Text.Json.Nodes;
using ManagedWebEngine.Host.Headless.Tests;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>The web host in process on a free port with the real engine, driven by a WebSocket client like the browser page.</summary>
public sealed class WebHostTests : IAsyncLifetime
{
    private WebHostServer _server = null!;

    public async ValueTask InitializeAsync() =>
        _server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);

    public async ValueTask DisposeAsync() => await _server.DisposeAsync();

    private static string Page(string name) => new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", name)).AbsoluteUri;

    [Fact]
    public async Task Navigating_to_a_local_page_delivers_a_png_frame_whose_probe_pixels_match_the_page()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        var frame = await client.NavigateAsync(Page("probe.html"));

        var png = PngReader.Read(frame.Png!);
        Assert.Equal(400, png.Width);
        Assert.Equal(300, png.Height);
        png.AssertColor(50, 50, 255, 0, 0);
        png.AssertColor(300, 50, 255, 255, 255);
        png.AssertColor(150, 120, 0, 0, 255);
    }

    [Fact]
    public async Task A_prompt_arrives_as_a_dialog_message_and_the_clients_answer_goes_back_to_the_page()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        // The page asks after its load and then waits: no frame follows until the answer, so only the dialog is awaited.
        await client.SendAsync(new System.Text.Json.Nodes.JsonObject { ["type"] = "navigate", ["url"] = Page("dialog.html") });

        var dialog = (await client.WaitForTypeAsync("dialog")).Message;
        Assert.Equal("prompt", dialog["kind"]!.GetValue<string>());
        Assert.Equal("Your name?", dialog["message"]!.GetValue<string>());
        Assert.Equal("Ann", dialog["defaultText"]!.GetValue<string>());
        await client.SendAsync(new System.Text.Json.Nodes.JsonObject
        {
            ["type"] = "dialog", ["id"] = dialog["id"]!.GetValue<long>(), ["accept"] = true, ["text"] = "Bob",
        });

        var line = await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "Name Bob", what: "console Name Bob");
        Assert.NotNull(line);
    }

    [Fact]
    public async Task The_clients_composition_reaches_the_focused_field_and_its_caret_comes_back()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("composition.html"));

        // What app.js sends from its hidden textarea's composition events (#1384).
        await client.SendAsync(new JsonObject { ["type"] = "composition", ["text"] = "ka", ["start"] = 2, ["end"] = 2 });
        var caret = (await client.WaitAsync(m => m.Type == "caret" && m.Message["editable"]!.GetValue<bool>()
            && m.Message["x"]!.GetValue<float>() > 10, what: "the caret after the composition")).Message;
        await client.SendAsync(new JsonObject { ["type"] = "commit", ["text"] = "KA" });

        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "end KA KA", what: "console end KA KA");
        Assert.Equal("main", caret["side"]!.GetValue<string>());
        Assert.True(caret["height"]!.GetValue<float>() > 10);
    }

    [Fact]
    public async Task The_title_arrives()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        await client.NavigateAsync(Page("probe.html"));

        var title = await client.WaitAsync(m => m.Type == "title" && m.Message["title"]!.GetValue<string>() == "Probe", what: "title Probe");
        Assert.NotNull(title);
    }

    [Fact]
    public async Task A_file_input_asks_the_client_whose_upload_fills_it_and_a_cancel_leaves_it_empty()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("file.html"));

        await client.SendAsync(Pointer("down", 30, 18));
        await client.SendAsync(Pointer("up", 30, 18));
        var picker = (await client.WaitForTypeAsync("filepicker")).Message;
        Assert.Equal(".txt", picker["accept"]!.GetValue<string>());
        Assert.False(picker["multiple"]!.GetValue<bool>());

        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_server.Port}") };
        using var form = new MultipartFormDataContent { { new ByteArrayContent("uploaded text"u8.ToArray()), "files", "note.txt" } };
        var response = await http.PostAsync(picker["upload"]!.GetValue<string>(), form, TestContext.Current.CancellationToken);
        Assert.Equal(System.Net.HttpStatusCode.NoContent, response.StatusCode);
        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "chosen note.txt uploaded text",
            what: "the page's line for the uploaded file");

        // The token is used up; a second request is cancelled by the client.
        using var again = new MultipartFormDataContent { { new ByteArrayContent([1]), "files", "x.txt" } };
        Assert.Equal(System.Net.HttpStatusCode.NotFound,
            (await http.PostAsync(picker["upload"]!.GetValue<string>(), again, TestContext.Current.CancellationToken)).StatusCode);
        var count = client.Count;
        await client.SendAsync(Pointer("down", 30, 18));
        await client.SendAsync(Pointer("up", 30, 18));
        await client.WaitForTypeAsync("filepicker", count);
        await client.SendAsync("files-cancel");
        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "cancelled", count, "the cancel line");
    }

    [Fact]
    public async Task Files_dragged_onto_the_page_are_uploaded_with_the_drop_and_a_failed_upload_ends_the_drag()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("drop.html"));

        // While the drag moves the page sees that one file comes; the engine answers with the effect (copy).
        await client.SendAsync(Drag("enter", files: 1));
        await client.SendAsync(Drag("over", files: 1));
        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "over Files 1", what: "the page's dragover");
        await client.WaitAsync(m => m.Type == "dropeffect" && m.Message["effect"]!.GetValue<int>() == 1, what: "the drop effect");

        // The drop asks for the files' upload, multipart over HTTP as the file picker's; the page then gets them as File objects.
        await client.SendAsync(Drag("drop", files: 1));
        var upload = (await client.WaitForTypeAsync("drop-upload")).Message["upload"]!.GetValue<string>();
        using var http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{_server.Port}") };
        using var form = new MultipartFormDataContent { { new ByteArrayContent("dropped text"u8.ToArray()), "files", "note.txt" } };
        Assert.Equal(System.Net.HttpStatusCode.NoContent, (await http.PostAsync(upload, form, TestContext.Current.CancellationToken)).StatusCode);
        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "dropped note.txt text/plain dropped text",
            what: "the page's line for the dropped file");

        // A drop whose upload failed ends the drag with a leave, and its token is no longer taken.
        var count = client.Count;
        await client.SendAsync(Drag("enter", files: 1));
        await client.SendAsync(Drag("drop", files: 1));
        var failed = (await client.WaitForTypeAsync("drop-upload", count)).Message["upload"]!.GetValue<string>();
        await client.SendAsync(Drag("drop-failed", files: 0));
        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "left", count, "the page's dragleave");
        using var late = new MultipartFormDataContent { { new ByteArrayContent([1]), "files", "x.txt" } };
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await http.PostAsync(failed, late, TestContext.Current.CancellationToken)).StatusCode);
    }

    [Fact]
    public async Task A_page_scripts_console_log_arrives_as_a_console_line_with_source_and_line()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        await client.NavigateAsync(Page("probe.html"));

        var line = (await client.WaitForTypeAsync("console")).Message;
        Assert.Equal("log", line["level"]!.GetValue<string>());
        Assert.Equal("hello from the probe page", line["text"]!.GetValue<string>());
        Assert.EndsWith("probe.html", line["source"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(line["line"]!.GetValue<int>() > 0);
    }

    [Fact]
    public async Task Timings_arrive_with_a_total_of_at_least_the_sum_of_the_phases()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        var frame = await client.NavigateAsync(Page("probe.html"));

        var navigation = await client.WaitAsync(m => m.Type == "navigation" && m.Message["url"]!.GetValue<string>().EndsWith("probe.html", StringComparison.Ordinal));
        var timings = (await client.WaitAsync(m => m.Type == "timings"
            && m.Message["navigation"]!.GetValue<long>() == navigation.Message["id"]!.GetValue<long>())).Message;
        var sum = new[] { "parse", "style", "layout", "paint", "raster" }.Sum(name => timings[name]!.GetValue<double>());
        Assert.True(timings["parse"]!.GetValue<double>() > 0);
        Assert.True(timings["total"]!.GetValue<double>() >= sum, timings.ToJsonString());
        Assert.True(frame.Index > 0);
    }

    [Fact]
    public async Task The_source_contains_an_element_of_the_page()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("probe.html"));
        var start = client.Count;

        await client.SendAsync("source");

        var source = await client.WaitForTypeAsync("source", start);
        Assert.Contains("<div id=\"probe\">", source.Message["html"]!.GetValue<string>(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resize_to_a_preset_changes_the_frame_size_and_zoom_changes_the_device_scale()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("probe.html"));
        var start = client.Count;

        await client.SendAsync(Viewport(390, 844, zoom: 1));
        var phone = await client.WaitAsync(m => m.Type == "frame" && m.Message["width"]!.GetValue<int>() == 390, start, "phone frame");
        Assert.Equal(844, phone.Message["height"]!.GetValue<int>());
        Assert.Equal(844, PngReader.Read(phone.Png!).Height);

        start = client.Count;
        await client.SendAsync(Viewport(390, 844, zoom: 2));
        var zoomed = await client.WaitAsync(m => m.Type == "frame" && m.Message["scale"]!.GetValue<double>() == 2, start, "zoomed frame");
        // The frame keeps its device size; the probe (100 CSS px) now covers 200 device px.
        Assert.Equal(390, zoomed.Message["width"]!.GetValue<int>());
        var png = PngReader.Read(zoomed.Png!);
        png.AssertColor(150, 150, 255, 0, 0);
        png.AssertColor(250, 100, 255, 255, 255);
    }

    [Fact]
    public async Task A_click_on_a_link_navigates_and_back_and_forward_work()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("probe.html"));

        var second = await client.AwaitLoadAsync(async () =>
        {
            await client.SendAsync(Pointer("down", 100, 130));
            await client.SendAsync(Pointer("up", 100, 130));
        });
        PngReader.Read(second.Png!).AssertColor(200, 200, 0, 255, 0);
        var navigation = await client.WaitAsync(m => m.Type == "navigation" && m.Message["url"]!.GetValue<string>().EndsWith("second.html", StringComparison.Ordinal));
        Assert.True(navigation.Message["canBack"]!.GetValue<bool>());

        var back = await client.AwaitLoadAsync(() => client.SendAsync("back"));
        PngReader.Read(back.Png!).AssertColor(50, 50, 255, 0, 0);
        var backNavigation = await client.WaitAsync(m => m.Type == "navigation", navigation.Index + 1);
        Assert.EndsWith("probe.html", backNavigation.Message["url"]!.GetValue<string>(), StringComparison.Ordinal);
        Assert.True(backNavigation.Message["canForward"]!.GetValue<bool>());

        var forward = await client.AwaitLoadAsync(() => client.SendAsync("forward"));
        PngReader.Read(forward.Png!).AssertColor(200, 200, 0, 255, 0);
    }

    [Fact]
    public async Task A_popup_becomes_a_second_page_of_the_session_and_closes_itself()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        var opener = await client.NavigateAsync(Page("opener.html"));
        PngReader.Read(opener.Png!).AssertColor(50, 50, 255, 0, 0);
        var start = client.Count;

        // A target=_blank link: a second page, shown at once, with its own frame.
        await client.SendAsync(Pointer("down", 100, 100));
        await client.SendAsync(Pointer("up", 100, 100));
        var pages = await client.WaitAsync(m => m.Type == "pages" && m.Message["pages"]!.AsArray().Count == 2, start);
        var root = pages.Message["pages"]![0]!["page"]!.GetValue<int>();
        var popup = pages.Message["pages"]![1]!["page"]!.GetValue<int>();
        Assert.Equal(popup, pages.Message["shown"]!.GetValue<int>());
        var popupFrame = await client.WaitAsync(m => m.Type == "frame" && PngReader.Read(m.Png!).Pixel(50, 50) == (0, 0, 255, 255), pages.Index);
        Assert.Equal(2, _server.PageCount);

        // The switcher shows the first page again (its last frame), and the popup.
        var before = client.Count;
        await client.SendAsync(new JsonObject { ["type"] = "switch", ["page"] = root });
        await client.WaitAsync(m => m.Type == "frame" && PngReader.Read(m.Png!).Pixel(50, 50) == (255, 0, 0, 255), before);
        before = client.Count;
        await client.SendAsync(new JsonObject { ["type"] = "switch", ["page"] = popup });
        await client.WaitAsync(m => m.Type == "frame" && PngReader.Read(m.Png!).Pixel(50, 50) == (0, 0, 255, 255), before);

        // A click makes the popup call window.close(): its page closes and the client shows the first page.
        before = client.Count;
        await client.SendAsync(Pointer("down", 100, 100));
        await client.SendAsync(Pointer("up", 100, 100));
        var closed = await client.WaitAsync(m => m.Type == "pages" && m.Message["pages"]!.AsArray().Count == 1, before);
        Assert.Equal(root, closed.Message["shown"]!.GetValue<int>());
        await client.WaitAsync(m => m.Type == "frame" && PngReader.Read(m.Png!).Pixel(50, 50) == (255, 0, 0, 255), closed.Index);
        Assert.Equal(1, _server.PageCount);
        Assert.True(popupFrame.Index > pages.Index);
    }

    [Fact]
    public async Task Push_state_follows_in_the_address_and_back_and_forward_send_popstate_without_a_load()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("history.html"));
        var pushed = await client.WaitAsync(m => m.Type == "history" && m.Message["url"]!.GetValue<string>().EndsWith("?pushed", StringComparison.Ordinal),
            what: "the address after pushState");
        Assert.True(pushed.Message["canBack"]!.GetValue<bool>());

        await client.SendAsync("back");
        var popped = await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "popstate null ",
            pushed.Index, "popstate of the first entry");
        await client.SendAsync("forward");
        await client.WaitAsync(m => m.Type == "console" && m.Message["text"]!.GetValue<string>() == "popstate {\"n\":1} ?pushed",
            popped.Index, "popstate of the pushed entry with its state");

        // Neither move loaded the page again.
        Assert.Equal(1, Enumerable.Range(0, client.Count).Count(i => client.At(i).Type == "navigation"));
    }

    [Fact]
    public async Task Reload_loads_the_page_again()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("probe.html"));
        var start = client.Count;

        var frame = await client.AwaitLoadAsync(() => client.SendAsync("reload"));

        var navigation = await client.WaitForTypeAsync("navigation", start);
        Assert.EndsWith("probe.html", navigation.Message["url"]!.GetValue<string>(), StringComparison.Ordinal);
        await client.WaitAsync(m => m.Type == "console", navigation.Index, "the console line of the reloaded page");
        PngReader.Read(frame.Png!).AssertColor(50, 50, 255, 0, 0);
    }

    [Fact]
    public async Task The_whole_page_screenshot_is_a_png_taller_than_the_viewport_for_a_long_page()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("long.html"));
        var start = client.Count;

        await client.SendAsync("fullshot");

        var shot = await client.WaitAsync(m => m.Type is "fullshot" or "fullshot-failed", start, "the whole-page screenshot");
        Assert.Equal("fullshot", shot.Type);
        var png = PngReader.Read(shot.Png!);
        Assert.Equal(400, png.Width);
        Assert.True(png.Height >= 3000, $"height {png.Height}");
    }

    [Fact]
    public async Task Closing_the_socket_closes_the_page()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("probe.html"));
        Assert.Equal(1, _server.PageCount);

        await client.CloseAsync();

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (_server.PageCount > 0 && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, _server.PageCount);
    }

    [Fact]
    public async Task Every_socket_gets_its_own_page()
    {
        await using var first = await WebHostClient.ConnectAsync(_server.Port);
        await using var second = await WebHostClient.ConnectAsync(_server.Port, 320, 200);

        var one = await first.NavigateAsync(Page("probe.html"));
        var two = await second.NavigateAsync(Page("second.html"));

        PngReader.Read(one.Png!).AssertColor(50, 50, 255, 0, 0);
        var png = PngReader.Read(two.Png!);
        Assert.Equal(320, png.Width);
        png.AssertColor(200, 150, 0, 255, 0);
        Assert.Equal(2, _server.PageCount);
    }

    [Fact]
    public async Task Home_opens_the_start_page_and_a_typed_path_is_normalised_like_the_demo()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        await client.AwaitLoadAsync(() => client.SendAsync("home"));
        var home = await client.WaitForTypeAsync("navigation");
        Assert.EndsWith("/StartPage.html", home.Message["url"]!.GetValue<string>(), StringComparison.Ordinal);

        var start = client.Count;
        await client.NavigateAsync(Path.Combine(AppContext.BaseDirectory, "Pages", "second.html"));
        var typed = await client.WaitForTypeAsync("navigation", start);
        Assert.Equal(Page("second.html"), typed.Message["url"]!.GetValue<string>());
    }

    [Fact]
    public async Task The_client_page_is_served()
    {
        using var http = new HttpClient();
        var ct = TestContext.Current.CancellationToken;

        var html = await http.GetStringAsync(_server.Url, ct);
        var script = await http.GetStringAsync(_server.Url + "app.js", ct);

        Assert.Contains("<canvas id=\"page\"", html, StringComparison.Ordinal);
        Assert.Contains("new WebSocket", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_malformed_command_is_ignored_and_the_tab_keeps_working()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);

        await client.SendAsync(new JsonObject
        {
            ["type"] = "key", ["action"] = "down", ["key"] = "a", ["code"] = "KeyA", ["repeat"] = "yes", ["modifiers"] = "none",
        });
        await client.SendAsync(new JsonObject { ["type"] = "pointer", ["action"] = 5, ["x"] = "left", ["buttons"] = true });
        var frame = await client.NavigateAsync(Page("probe.html"));

        PngReader.Read(frame.Png!).AssertColor(50, 50, 255, 0, 0);
        Assert.Equal(1, _server.PageCount);
    }

    [Fact]
    public void Cursors_get_their_css_keywords()
    {
        Assert.Equal("pointer", BrowserTab.CssCursor(CursorKind.Pointer));
        Assert.Equal("not-allowed", BrowserTab.CssCursor(CursorKind.NotAllowed));
        Assert.Equal("nesw-resize", BrowserTab.CssCursor(CursorKind.NeswResize));
        Assert.Equal("context-menu", BrowserTab.CssCursor(CursorKind.ContextMenu));
    }

    private static JsonObject Viewport(int width, int height, double zoom) =>
        new() { ["type"] = "viewport", ["width"] = width, ["height"] = height, ["dpr"] = 1, ["zoom"] = zoom };

    private static JsonObject Drag(string action, int files) => new()
    {
        ["type"] = "drag", ["action"] = action, ["x"] = 50, ["y"] = 50, ["allowed"] = 7, ["modifiers"] = 0, ["text"] = "",
        ["files"] = new JsonArray([.. Enumerable.Range(0, files).Select(_ => (JsonNode)new JsonObject())]),
    };

    private static JsonObject Pointer(string action, float x, float y) => new()
    {
        ["type"] = "pointer", ["action"] = action, ["x"] = x, ["y"] = y, ["button"] = 0, ["buttons"] = action == "down" ? 1 : 0,
        ["modifiers"] = 0,
    };

    [Fact]
    public async Task A_download_is_collected_by_the_server_and_handed_whole_to_the_browser_while_the_page_stays()
    {
        await using var client = await WebHostClient.ConnectAsync(_server.Port);
        await client.NavigateAsync(Page("probe.html"));
        var start = client.Count;
        var bytes = Enumerable.Range(0, 100_000).Select(i => (byte)i).ToArray();

        await client.SendAsync(new JsonObject { ["type"] = "navigate", ["url"] = "data:application/zip;base64," + Convert.ToBase64String(bytes) });
        var download = await client.WaitForTypeAsync("download", start);
        var history = await client.WaitAsync(m => m.Type == "history" && m.Message["url"]!.GetValue<string>() == Page("probe.html"), start,
            "the history back on the page");

        Assert.Equal(("download", "application/zip"), (download.Message["name"]!.GetValue<string>(), download.Message["mime"]!.GetValue<string>()));
        Assert.Equal(bytes, download.Png);
        Assert.False(history.Message["canBack"]!.GetValue<bool>());
    }
}
