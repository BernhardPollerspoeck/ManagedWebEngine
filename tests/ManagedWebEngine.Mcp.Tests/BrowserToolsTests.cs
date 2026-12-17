using System.IO.Pipelines;
using System.Text.RegularExpressions;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Host.Headless.Tests;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace ManagedWebEngine.Mcp.Tests;

/// <summary>
/// The MCP tools called in-process through a real MCP client and server over in-memory pipes, against the local test
/// pages in Pages/ (file: URLs, embedded fonts).
/// </summary>
public sealed class BrowserToolsTests : IAsyncLifetime
{
    private static readonly string FirstPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "first.html")).AbsoluteUri;
    private static readonly string SecondPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "second.html")).AbsoluteUri;
    private static readonly string HistoryPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "history.html")).AbsoluteUri;
    private static readonly string SelectPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "select.html")).AbsoluteUri;
    private static readonly string PopupPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "popup.html")).AbsoluteUri;
    private static readonly string TimerPopupPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "timer-popup.html")).AbsoluteUri;
    private static readonly string DialogPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "dialog.html")).AbsoluteUri;
    private static readonly string UploadPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "upload.html")).AbsoluteUri;
    private static readonly string FormPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "form.html")).AbsoluteUri;
    private static readonly string EditorPage = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "editor.html")).AbsoluteUri;

    private readonly CancellationTokenSource _stop = new();
    private BrowserSession _session = null!;
    private ServiceProvider _services = null!;
    private Task _server = null!;
    private McpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var toServer = new Pipe();
        var toClient = new Pipe();
        _session = new BrowserSession(HeadlessEngine.Start(), TimeSpan.FromSeconds(30));
        var services = new ServiceCollection();
        services.AddSingleton(_session);
        services.AddMcpServer()
            .WithStreamServerTransport(toServer.Reader.AsStream(), toClient.Writer.AsStream())
            .WithTools<BrowserTools>();
        _services = services.BuildServiceProvider();
        _server = _services.GetRequiredService<McpServer>().RunAsync(_stop.Token);
        _client = await McpClient.CreateAsync(new StreamClientTransport(toServer.Writer.AsStream(), toClient.Reader.AsStream()),
            cancellationToken: TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await _client.DisposeAsync();
        await _stop.CancelAsync();
        try
        {
            await _server;
        }
        catch (OperationCanceledException)
        {
        }

        await _services.DisposeAsync();
        await _session.DisposeAsync();
        _stop.Dispose();
    }

    [Fact]
    public async Task Server_lists_the_tools()
    {
        var tools = await _client.ListToolsAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(["back", "click", "focus", "forward", "handle_dialog", "navigate", "read_page", "read_tree", "reload", "screenshot", "scroll", "select_option", "type", "upload"],
            tools.Select(t => t.Name).Order());
    }

    [Fact]
    public async Task Navigate_loads_the_page()
    {
        var text = await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        Assert.Contains("title \"First page\"", text);
        Assert.Contains(FirstPage, text);
    }

    [Fact]
    public async Task Navigate_to_a_download_names_the_file_does_not_save_it_and_stays_on_the_page()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var text = await CallTextAsync("navigate", new() { ["url"] = "data:application/zip;base64,UEsFBgAAAAAAAAAAAAAAAAAAAAAAAA==" });

        Assert.StartsWith("The URL is a download: the file \"download\" (application/zip, 22 bytes). It was not saved;", text);
        Assert.Contains("title \"First page\"", await CallTextAsync("reload"));
    }

    [Fact]
    public async Task Read_page_lists_the_links_with_markers_and_marks_headings()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var text = await CallTextAsync("read_page");

        Assert.Contains("Title: First page", text);
        Assert.Contains("# Welcome", text);
        Assert.Contains("Go to the [1] second page or [2] somewhere else.", text);
        Assert.Contains($"[1] second page -> {SecondPage}", text);
        Assert.Contains("[2] somewhere else -> https://example.test/elsewhere", text);
    }

    [Fact]
    public async Task Click_by_link_index_navigates_and_back_returns_to_the_first_page()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var clicked = await CallTextAsync("click", new() { ["link"] = 1 });
        Assert.Contains("title \"Second page\"", clicked);
        Assert.Contains("Title: Second page", await CallTextAsync("read_page"));

        var back = await CallTextAsync("back");
        Assert.Contains("title \"First page\"", back);

        var forward = await CallTextAsync("forward");
        Assert.Contains("title \"Second page\"", forward);
    }

    [Fact]
    public async Task Push_state_and_the_pages_back_go_through_the_history_with_popstate_instead_of_a_load()
    {
        await CallTextAsync("navigate", new() { ["url"] = HistoryPage });

        await CallTextAsync("click", new() { ["x"] = 50, ["y"] = 50 });
        Assert.Contains("URL: " + HistoryPage + "?pushed", await CallTextAsync("read_tree"));

        // The page's history.back() goes to the first entry of the same document: popstate, no load.
        var back = await CallTextAsync("click", new() { ["x"] = 50, ["y"] = 150 });
        Assert.Contains("same document (popstate)", back);
        Assert.Contains("Title: pop null", await CallTextAsync("read_page"));

        var forward = await CallTextAsync("forward");
        Assert.Contains("same document (popstate)", forward);
        Assert.Contains("Title: pop {\"n\":1} ?pushed", await CallTextAsync("read_page"));
    }

    [Fact]
    public async Task A_click_that_opens_a_new_window_navigates_the_page_to_it_and_says_so()
    {
        await CallTextAsync("navigate", new() { ["url"] = PopupPage });

        var clicked = await CallTextAsync("click", new() { ["x"] = 50, ["y"] = 50 });

        Assert.Contains("opens a new window", clicked);
        Assert.Contains("title \"Second page\"", clicked);
        Assert.Contains("title \"Popup opener\"", await CallTextAsync("back"));
    }

    [Fact]
    public async Task A_new_window_a_timer_asks_for_after_the_click_is_declined()
    {
        await CallTextAsync("navigate", new() { ["url"] = TimerPopupPage });
        await CallTextAsync("click", new() { ["x"] = 50, ["y"] = 50 });

        var deadline = DateTime.UtcNow.AddSeconds(10);
        string page;
        while (!(page = await CallTextAsync("read_page")).Contains("Title: Declined") && DateTime.UtcNow < deadline)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Contains("Title: Declined", page);
        Assert.Contains("URL: " + TimerPopupPage, page);
    }

    [Fact]
    public async Task Click_on_a_point_without_link_does_nothing()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var text = await CallTextAsync("click", new() { ["x"] = 50, ["y"] = 50 });

        Assert.Contains("there is no link", text);
        Assert.Contains("Title: First page", await CallTextAsync("read_page"));
    }

    [Fact]
    public async Task Read_tree_shows_roles_names_states_and_refs()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var text = await CallTextAsync("read_tree");

        Assert.Contains("Title: First page", text);
        Assert.Matches(@"(?m)^\[\d+\] document ""First page""$", text);
        Assert.Matches(@"(?m)^  \[\d+\] heading ""Welcome"" level=1$", text);
        Assert.Matches(@"(?m)^    \[\d+\] link ""second page"" focusable$", text);
        Assert.Matches(@"(?m)^    \[\d+\] text ""Go to the""$", text);
        // The text inside the heading only repeats its name.
        Assert.DoesNotContain("text \"Welcome\"", text);

        var shallow = await CallTextAsync("read_tree", new() { ["max_depth"] = 1 });
        Assert.Contains("heading \"Welcome\"", shallow);
        Assert.DoesNotContain("link \"second page\"", shallow);
        Assert.Contains("Nodes deeper than max_depth 1 are not shown.", shallow);
    }

    [Fact]
    public async Task Click_by_ref_follows_the_link_and_the_old_refs_become_invalid()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });
        var link = RefOf(await CallTextAsync("read_tree"), "link \"second page\"");

        var clicked = await CallTextAsync("click", new() { ["ref"] = link });
        Assert.Contains("title \"Second page\"", clicked);

        var stale = await CallAsync("focus", new() { ["ref"] = link });
        Assert.True(stale.IsError);
        Assert.Contains($"Ref [{link}] is no longer valid", TextOf(stale));

        var back = RefOf(await CallTextAsync("read_tree"), "link \"first page\"");
        Assert.Contains("title \"First page\"", await CallTextAsync("click", new() { ["ref"] = back }));
    }

    [Fact]
    public async Task Focus_and_type_by_ref_edit_the_text_field()
    {
        await CallTextAsync("navigate", new() { ["url"] = FormPage });
        var tree = await CallTextAsync("read_tree");
        var field = RefOf(tree, "textbox \"User name\"");
        var button = RefOf(tree, "button \"Send\"");

        Assert.Contains("focused", await CallTextAsync("focus", new() { ["ref"] = button }));
        Assert.Matches($@"(?m)^\s*\[{button}\] button ""Send"" focusable focused$", await CallTextAsync("read_tree"));

        var typed = await CallTextAsync("type", new() { ["ref"] = field, ["text"] = " lovelace" });
        Assert.Contains($"[{field}] textbox \"User name\" value=\"ada lovelace\" focusable focused", typed);

        var more = await CallTextAsync("type", new() { ["text"] = "!" });
        Assert.Contains("value=\"ada lovelace!\"", more);

        var notText = await CallAsync("type", new() { ["ref"] = button, ["text"] = "x" });
        Assert.True(notText.IsError);
        Assert.Contains("is not a text field", TextOf(notText));

        var heading = RefOf(tree, "heading \"Sign in\"");
        var notFocusable = await CallAsync("focus", new() { ["ref"] = heading });
        Assert.True(notFocusable.IsError);
        Assert.Contains("cannot take the focus", TextOf(notFocusable));
    }

    [Fact]
    public async Task Type_by_ref_edits_a_contenteditable_editing_host()
    {
        await CallTextAsync("navigate", new() { ["url"] = EditorPage });
        var notes = RefOf(await CallTextAsync("read_tree"), "textbox \"Notes\"");

        var typed = await CallTextAsync("type", new() { ["ref"] = notes, ["text"] = "Hello" });
        Assert.Contains($"[{notes}] textbox \"Notes\" value=\"Hello\" focusable focused", typed);
        Assert.Contains("editable", typed);

        var more = await CallTextAsync("type", new() { ["text"] = " world" });
        Assert.Contains("value=\"Hello world\"", more);
    }

    [Fact]
    public async Task Upload_chooses_a_file_for_a_file_input_and_the_page_reads_it()
    {
        var folder = Directory.CreateTempSubdirectory("mwe-mcp-upload-").FullName;
        try
        {
            var path = Path.Combine(folder, "report.txt");
            await File.WriteAllTextAsync(path, "42", TestContext.Current.CancellationToken);
            await CallTextAsync("navigate", new() { ["url"] = UploadPage });
            var tree = await CallTextAsync("read_tree");
            var doc = RefOf(tree, "button \"Document\"");
            var heading = RefOf(tree, "heading \"Upload\"");

            var answer = await CallTextAsync("upload", new() { ["ref"] = doc, ["paths"] = new[] { path } });

            Assert.StartsWith("Chose report.txt for", answer);
            await WaitForTitleAsync("change report.txt 42");
            var notAnInput = await CallAsync("upload", new() { ["ref"] = heading, ["paths"] = new[] { path } });
            Assert.True(notAnInput.IsError);
            var missing = await CallAsync("upload", new() { ["ref"] = doc, ["paths"] = new[] { Path.Combine(folder, "none.txt") } });
            Assert.True(missing.IsError);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private async Task WaitForTitleAsync(string title)
    {
        var page = string.Empty;
        for (var attempt = 0; attempt < 100; attempt++)
        {
            page = await CallTextAsync("read_page");
            if (page.Contains("Title: " + title, StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        Assert.Fail($"The page's title never became \"{title}\": {page}");
    }

    [Fact]
    public async Task Select_option_chooses_by_value_and_by_label_in_a_single_select()
    {
        await CallTextAsync("navigate", new() { ["url"] = SelectPage });
        var colour = RefOf(await CallTextAsync("read_tree"), "combobox \"Colour\" value=\"Red\"");

        var green = await CallTextAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "g" } });
        Assert.Contains($"[{colour}] combobox \"Colour\" value=\"Green\"", green);
        Assert.Matches(@"(?m)^  \[\d+\] option ""Green"" selected$", green);
        Assert.Matches(@"(?m)^  \[\d+\] option ""Red""$", green);
        // The page's handlers saw the choice, input before change.
        Assert.Contains("Title: input colour=g; change colour=g", await CallTextAsync("read_page"));

        // The label of an option is what its label attribute says, the text otherwise.
        var sky = await CallTextAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "Sky" } });
        Assert.Contains("value=\"Blue\"", sky);
        var red = await CallTextAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "Red" } });
        Assert.Contains("value=\"Red\"", red);
        Assert.Contains("Title: input colour=g; change colour=g; input colour=b; change colour=b; input colour=r; change colour=r",
            await CallTextAsync("read_page"));

        // The same choice again changes nothing, so no event fires.
        await CallTextAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "r" } });
        Assert.DoesNotContain("change colour=r; input", await CallTextAsync("read_page"));
    }

    [Fact]
    public async Task Select_option_chooses_exactly_the_given_options_of_a_multiple_select()
    {
        await CallTextAsync("navigate", new() { ["url"] = SelectPage });
        var tags = RefOf(await CallTextAsync("read_tree"), "listbox \"Tags\"");

        var chosen = await CallTextAsync("select_option", new() { ["ref"] = tags, ["values"] = new[] { "a", "Gamma" } });

        Assert.Matches(@"(?m)^  \[\d+\] option ""Alpha"" selected$", chosen);
        Assert.Matches(@"(?m)^  \[\d+\] option ""Gamma"" selected$", chosen);
        Assert.Matches(@"(?m)^  \[\d+\] option ""Beta""$", chosen);
        Assert.Matches(@"(?m)^  \[\d+\] option ""Delta""$", chosen);
        Assert.Contains("Title: input tags=a+Gamma; change tags=a+Gamma", await CallTextAsync("read_page"));

        var cleared = await CallTextAsync("select_option", new() { ["ref"] = tags, ["values"] = Array.Empty<string>() });
        Assert.DoesNotContain("selected", cleared.Split('\n', 2)[1]);
    }

    [Fact]
    public async Task Select_option_reports_a_disabled_select_an_unknown_value_and_a_ref_that_is_no_select_as_tool_errors()
    {
        await CallTextAsync("navigate", new() { ["url"] = SelectPage });
        var tree = await CallTextAsync("read_tree");
        var colour = RefOf(tree, "combobox \"Colour\"");
        var locked = RefOf(tree, "combobox \"Locked\"");
        var heading = RefOf(tree, "heading \"Order\"");

        var disabled = await CallAsync("select_option", new() { ["ref"] = locked, ["values"] = new[] { "1" } });
        Assert.True(disabled.IsError);
        Assert.Contains("select is disabled", TextOf(disabled));

        var unknown = await CallAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "purple" } });
        Assert.True(unknown.IsError);
        Assert.Contains("No option has the value or label \"purple\"", TextOf(unknown));

        var disabledOption = await CallAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "x" } });
        Assert.True(disabledOption.IsError);
        Assert.Contains("option \"x\" is disabled", TextOf(disabledOption));

        var two = await CallAsync("select_option", new() { ["ref"] = colour, ["values"] = new[] { "r", "g" } });
        Assert.True(two.IsError);
        Assert.Contains("exactly one option", TextOf(two));

        var notSelect = await CallAsync("select_option", new() { ["ref"] = heading, ["values"] = new[] { "r" } });
        Assert.True(notSelect.IsError);
        Assert.Contains("is not a select", TextOf(notSelect));

        // None of it changed the selection or fired an event.
        Assert.Contains("Title: Select page", await CallTextAsync("read_page"));
        Assert.Contains("value=\"Red\"", await CallTextAsync("read_tree"));
    }

    [Fact]
    public async Task Screenshot_returns_a_png_with_the_probe_pixels()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var png = PngReader.Read(await CallImageAsync(new() { ["full_page"] = false }));

        Assert.Equal(BrowserSession.ViewportWidth, png.Width);
        Assert.Equal(BrowserSession.ViewportHeight, png.Height);
        png.AssertColor(100, 50, 255, 0, 0);
        png.AssertColor(500, 50, 255, 255, 255);
    }

    [Fact]
    public async Task Full_page_screenshot_covers_the_whole_document()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var png = PngReader.Read(await CallImageAsync(new() { ["full_page"] = true }));

        Assert.True(png.Height > 3000, $"height {png.Height}");
        png.AssertColor(100, 50, 255, 0, 0);
        png.AssertColor(100, 2000, 0, 255, 0);
    }

    [Fact]
    public async Task Scroll_changes_the_scroll_position()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        var text = await CallTextAsync("scroll", new() { ["dy"] = 500 });

        Assert.Contains("scroll y 500 ", text);
        // The red probe at the top has scrolled out of the viewport.
        var png = PngReader.Read(await CallImageAsync(new() { ["full_page"] = false }));
        png.AssertColor(100, 50, 0, 255, 0);
    }

    [Fact]
    public async Task Reload_loads_the_page_again()
    {
        await CallTextAsync("navigate", new() { ["url"] = FirstPage });

        Assert.Contains("title \"First page\"", await CallTextAsync("reload"));
    }

    [Fact]
    public async Task Tools_report_errors_as_tool_errors()
    {
        var beforeNavigate = await CallAsync("read_page");
        Assert.True(beforeNavigate.IsError);
        Assert.Contains("call navigate first", TextOf(beforeNavigate));

        var failed = await CallAsync("navigate", new() { ["url"] = "not a url" });
        Assert.True(failed.IsError);
        Assert.Contains("failed", TextOf(failed));

        var noLink = await CallAsync("click", new() { ["link"] = 99 });
        Assert.True(noLink.IsError);
        Assert.Contains("no link [99]", TextOf(noLink));

        var noForward = await CallAsync("forward");
        Assert.True(noForward.IsError);

        var noTree = await CallAsync("focus", new() { ["ref"] = 1 });
        Assert.True(noTree.IsError);
        Assert.Contains("call read_tree first", TextOf(noTree));

        await CallTextAsync("read_tree");
        var noNode = await CallAsync("click", new() { ["ref"] = 9999 });
        Assert.True(noNode.IsError);
        Assert.Contains("no node [9999]", TextOf(noNode));
    }

    /// <summary>The ref of the first line of a read_tree output that contains <paramref name="node"/> after its ref.</summary>
    private static int RefOf(string tree, string node) =>
        int.Parse(Assert.Single(Regex.Matches(tree, $@"\[(\d+)\] {Regex.Escape(node)}")).Groups[1].Value,
            System.Globalization.CultureInfo.InvariantCulture);

    private async Task<CallToolResult> CallAsync(string tool, Dictionary<string, object?>? arguments = null) =>
        await _client.CallToolAsync(tool, arguments, cancellationToken: TestContext.Current.CancellationToken);

    [Fact]
    public async Task A_prompt_is_reported_blocks_other_tools_and_handle_dialog_answers_it()
    {
        await CallTextAsync("navigate", new() { ["url"] = DialogPage });

        var clicked = await CallTextAsync("click", new() { ["x"] = 100f, ["y"] = 30f });
        Assert.Contains("opened a prompt \"Your name?\" (default \"Ann\")", clicked);

        var blocked = await CallAsync("read_page");
        Assert.True(blocked.IsError);
        Assert.Contains("waits for an answer to its prompt \"Your name?\"", TextOf(blocked));

        Assert.Contains("Accepted the prompt", await CallTextAsync("handle_dialog", new() { ["accept"] = true, ["text"] = "Bob" }));
        Assert.Contains("Hello Bob", await CallTextAsync("read_page"));

        var none = await CallAsync("handle_dialog", new() { ["accept"] = true });
        Assert.True(none.IsError);
        Assert.Contains("No dialog is open.", TextOf(none));
    }

    [Fact]
    public async Task Beforeunload_asks_through_handle_dialog_and_stay_keeps_the_page()
    {
        await CallTextAsync("navigate", new() { ["url"] = DialogPage });
        await CallTextAsync("click", new() { ["x"] = 100f, ["y"] = 30f });
        await CallTextAsync("handle_dialog", new() { ["accept"] = false });

        Assert.Contains("beforeunload question", await CallTextAsync("navigate", new() { ["url"] = FirstPage }));
        Assert.Contains("The page stayed", await CallTextAsync("handle_dialog", new() { ["accept"] = false }));
        Assert.Contains("Title: Dialog page", await CallTextAsync("read_page"));
        var back = await CallAsync("back");
        Assert.True(back.IsError, "The page that stayed leaves no history entry behind.");

        Assert.Contains("beforeunload question", await CallTextAsync("navigate", new() { ["url"] = FirstPage }));
        Assert.Contains("title \"First page\"", await CallTextAsync("handle_dialog", new() { ["accept"] = true }));
    }

    private async Task<string> CallTextAsync(string tool, Dictionary<string, object?>? arguments = null)
    {
        var result = await CallAsync(tool, arguments);
        Assert.False(result.IsError == true, TextOf(result));
        return TextOf(result);
    }

    private async Task<byte[]> CallImageAsync(Dictionary<string, object?> arguments)
    {
        var result = await CallAsync("screenshot", arguments);
        Assert.False(result.IsError == true, TextOf(result));
        var image = Assert.IsType<ImageContentBlock>(Assert.Single(result.Content));
        Assert.Equal("image/png", image.MimeType);
        return image.DecodedData.ToArray();
    }

    private static string TextOf(CallToolResult result) =>
        string.Join("\n", result.Content.OfType<TextContentBlock>().Select(t => t.Text));
}
