using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Host.Headless.Tests;
using Microsoft.Playwright;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>
/// Playwright for .NET against the CDP server with <c>connectOverCDP</c>: no browser download, the package's driver (with
/// its own Node) talks to the server like to Chrome.
/// </summary>
public sealed class PlaywrightTests : IAsyncLifetime
{
    private const string ButtonPage = """
        <!DOCTYPE html>
        <html><head><title>Playwright page</title></head>
        <body style="margin:0;background-color:#ffffff">
        <p id="status" style="font-size:24px">Waiting</p>
        <button id="go" style="width:160px;height:40px" onclick="document.getElementById('status').textContent = 'Clicked'; console.log('clicked')">Go</button>
        </body></html>
        """;

    private const string OpenerPage = """
        <!DOCTYPE html>
        <html><head><title>Opener</title></head>
        <body style="margin:0">
        <button id="open" style="width:160px;height:40px" onclick="window.open('popup.html', 'login')">Sign in</button>
        </body></html>
        """;

    private const string PopupPage = """
        <!DOCTYPE html>
        <html><head><title>Popup</title></head>
        <body><p id="from">none</p><script>document.getElementById('from').textContent = window.opener ? 'opener' : 'none';</script></body></html>
        """;

    private const string DialogPage = """
        <!DOCTYPE html>
        <html><head><title>Dialog page</title></head>
        <body><p id="status">Waiting</p>
        <button id="ask" style="width:160px;height:40px" onclick="document.getElementById('status').textContent = 'Name ' + prompt('Your name?', 'Ann')">Ask</button>
        """;

    private const string FilePage = """
        <!DOCTYPE html>
        <html><head><title>File page</title></head>
        <body style="margin:0;background-color:#ffffff">
        <input type="file" id="file" style="position:absolute;left:10px;top:10px">
        <p id="status" style="position:absolute;top:60px">Waiting</p>
        <script>
          const input = document.getElementById('file');
          input.addEventListener('change', () => {
            const reader = new FileReader();
            reader.onload = () => { document.getElementById('status').textContent = input.files[0].name + ':' + reader.result; };
            reader.readAsText(input.files[0]);
          });
        </script>
        </body></html>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-playwright-").FullName;
    private RecordingEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "button.html"), ButtonPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "opener.html"), OpenerPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "popup.html"), PopupPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "dialog.html"), DialogPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "file.html"), FilePage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "one.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(_folder, "two.txt"), "second");
        _engine = new RecordingEngineConnection(HeadlessEngine.Start());
        _server = await CdpServer.StartAsync(_engine, new CdpServerOptions { Port = 0, Width = 320, Height = 240 });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _engine.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public async Task Playwright_connects_navigates_clicks_evaluates_and_takes_a_screenshot()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var context = Assert.Single(browser.Contexts);
        var page = await context.NewPageAsync();
        var messages = new List<string>();
        page.Console += (_, message) => messages.Add(message.Text);

        await page.GotoAsync(new Uri(Path.Combine(_folder, "button.html")).AbsoluteUri);
        Assert.Equal("Playwright page", await page.TitleAsync());
        Assert.Equal("Waiting", await page.EvaluateAsync<string>("() => document.getElementById('status').textContent"));

        await page.ClickAsync("#go");

        Assert.Equal("Clicked", await page.EvaluateAsync<string>("() => document.getElementById('status').textContent"));
        Assert.Contains("clicked", messages);
        var screenshot = await page.ScreenshotAsync();
        var png = PngReader.Read(screenshot);
        Assert.Equal((320, 240), (png.Width, png.Height));
    }

    [Fact]
    public async Task Playwright_sees_a_window_open_from_a_click_as_the_pages_popup()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        await page.GotoAsync(new Uri(Path.Combine(_folder, "opener.html")).AbsoluteUri);

        var popupTask = page.WaitForPopupAsync();
        await page.ClickAsync("#open");
        var popup = await popupTask;
        await popup.WaitForLoadStateAsync(LoadState.Load);

        Assert.Equal("Popup", await popup.TitleAsync());
        Assert.Equal("opener", await popup.EvaluateAsync<string>("() => document.getElementById('from').textContent"));
        Assert.EndsWith("popup.html", popup.Url, StringComparison.Ordinal);

        // The popup's window.close() closes its target: Playwright reports the popup closed, the opener stays.
        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        popup.Close += (_, _) => closed.TrySetResult();
        await popup.EvaluateAsync("() => { setTimeout(() => window.close(), 0); }");
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
        Assert.True(popup.IsClosed);
        Assert.False(page.IsClosed);
        Assert.Equal("Opener", await page.TitleAsync());
    }

    [Fact]
    public async Task Playwright_sees_the_dialogs_accepts_them_in_its_handler_and_dismisses_them_without_one()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        await page.GotoAsync(new Uri(Path.Combine(_folder, "dialog.html")).AbsoluteUri);

        // Without a handler Playwright dismisses the dialog: confirm is false.
        Assert.False(await page.EvaluateAsync<bool>("() => confirm('Sure?')"));

        var seen = new List<string>();
        page.Dialog += async (_, dialog) =>
        {
            seen.Add($"{dialog.Type} {dialog.Message} {dialog.DefaultValue}");
            await dialog.AcceptAsync("Bob");
        };
        await page.ClickAsync("#ask");

        Assert.Equal("Name Bob", await page.EvaluateAsync<string>("() => document.getElementById('status').textContent"));
        Assert.Equal(["prompt Your name? Ann"], seen);
    }

    [Fact]
    public async Task Playwright_waits_for_a_download_and_reads_the_saved_file()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "download.html"), """
            <!DOCTYPE html><title>Downloads</title>
            <a id="dl" download="hello.txt" href="data:text/plain,hello%20download" style="display:block;width:160px;height:40px">Save</a>
            """, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        // The new page's about:blank loads first, so the navigation below does not race it.
        await page.WaitForLoadStateAsync(LoadState.Load);
        await page.GotoAsync(new Uri(Path.Combine(_folder, "download.html")).AbsoluteUri);

        try
        {
            var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("#dl"));

            Assert.Equal("hello.txt", download.SuggestedFilename);
            Assert.Equal("hello download", await File.ReadAllTextAsync(await download.PathAsync(), TestContext.Current.CancellationToken));
            Assert.Equal("Downloads", await page.TitleAsync());
        }
        catch
        {
            // #1286: this test once waited 30 s for the download in a full run and never failed again; on a failure its
            // output says how far the click came.
            TestContext.Current.TestOutputHelper?.WriteLine(_engine.Describe());
            throw;
        }
    }

    [Fact]
    public async Task Playwright_sets_input_files_directly_and_through_the_file_chooser()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        await page.GotoAsync(new Uri(Path.Combine(_folder, "file.html")).AbsoluteUri);

        await page.SetInputFilesAsync("#file", Path.Combine(_folder, "one.txt"));
        await StatusAsync(page, "one.txt:first");

        var chooser = page.WaitForFileChooserAsync();
        await page.ClickAsync("#file");
        var opened = await chooser;
        Assert.False(opened.IsMultiple);
        await opened.SetFilesAsync(Path.Combine(_folder, "two.txt"));
        await StatusAsync(page, "two.txt:second");
        Assert.Equal(1, await page.EvaluateAsync<int>("() => document.getElementById('file').files.length"));
    }

    [Fact]
    public async Task Playwright_fills_types_presses_and_checks_form_controls()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "form.html"), """
            <!DOCTYPE html>
            <html><head><title>Form page</title></head>
            <body style="margin:0">
            <form id="form" action="javascript:void 0">
              <input id="name" value="old name" style="display:block;width:200px">
              <textarea id="notes" style="display:block;width:200px;height:40px">old notes</textarea>
              <input id="agree" type="checkbox" style="display:block">
              <input id="query" style="display:block;width:200px">
              <button id="send" style="display:block;width:100px;height:30px">Send</button>
            </form>
            <p id="events"></p>
            <p id="submitted">none</p>
            <script>
              const log = [];
              for (const id of ['name', 'notes']) {
                const field = document.getElementById(id);
                field.addEventListener('input', () => log.push(id + ':input'));
                field.addEventListener('change', () => log.push(id + ':change'));
              }
              let submits = 0;
              document.getElementById('form').addEventListener('submit', event => {
                event.preventDefault();
                submits++;
                document.getElementById('submitted').textContent = submits + ':' + document.getElementById('query').value;
              });
              window.formLog = log;
            </script>
            </body></html>
            """, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        await page.GotoAsync(new Uri(Path.Combine(_folder, "form.html")).AbsoluteUri);

        await page.FillAsync("#name", "Ann Smith");
        await page.Locator("#notes").FillAsync("first line\nsecond line");
        // The change event of a text field fires when it loses focus.
        await page.FocusAsync("#query");

        Assert.Equal("Ann Smith", await page.InputValueAsync("#name"));
        Assert.Equal("first line\nsecond line", await page.Locator("#notes").InputValueAsync());
        var events = await page.EvaluateAsync<string[]>("() => window.formLog");
        Assert.Contains("name:input", events);
        Assert.Contains("name:change", events);
        Assert.Contains("notes:input", events);
        Assert.Contains("notes:change", events);

        await page.CheckAsync("#agree");
        Assert.True(await page.IsCheckedAsync("#agree"));
        await page.UncheckAsync("#agree");
        Assert.False(await page.IsCheckedAsync("#agree"));

        var query = page.Locator("#query");
        await query.PressSequentiallyAsync("cats");
        await query.PressAsync("Enter");
        await Assertions.Expect(page.Locator("#submitted")).ToHaveTextAsync("1:cats");
    }

    [Fact]
    public async Task Playwright_reads_the_performance_metrics_and_dom_counters_in_a_cdp_session()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var context = Assert.Single(browser.Contexts);
        var page = await context.NewPageAsync();
        await page.GotoAsync(new Uri(Path.Combine(_folder, "button.html")).AbsoluteUri);

        var session = await context.NewCDPSessionAsync(page);
        await session.SendAsync("Performance.enable");
        var result = await session.SendAsync("Performance.getMetrics");
        var metrics = result!.Value.GetProperty("metrics").EnumerateArray()
            .ToDictionary(metric => metric.GetProperty("name").GetString()!, metric => metric.GetProperty("value").GetDouble());
        var nodes = await page.EvaluateAsync<int>(
            "() => { let n = 0; const walk = node => { n++; for (const c of node.childNodes) walk(c); }; walk(document); return n; }");

        Assert.Equal(1, metrics["Documents"]);
        Assert.Equal(nodes, metrics["Nodes"]);
        Assert.True(metrics["LayoutCount"] >= 1);
        Assert.True(metrics["JSHeapUsedSize"] > 0);
        var counters = (await session.SendAsync("Memory.getDOMCounters"))!.Value;
        Assert.Equal((1, nodes), (counters.GetProperty("documents").GetInt32(), counters.GetProperty("nodes").GetInt32()));
    }

    [Fact]
    public async Task Playwright_awaits_timers_and_waits_for_elements_that_appear_change_and_disappear()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "later.html"), """
            <!DOCTYPE html>
            <html><head><title>Later page</title></head>
            <body style="margin:0">
            <p id="message">Loading</p>
            <p id="spinner">Busy</p>
            <p id="status">Waiting</p>
            <script>
              // The button comes 500 ms after the load; its click changes the message and removes the spinner later.
              addEventListener('load', () => setTimeout(() => {
                const button = document.createElement('button');
                button.id = 'late';
                button.textContent = 'Late';
                button.style.cssText = 'width:120px;height:30px';
                button.onclick = () => {
                  document.getElementById('status').textContent = 'Clicked late';
                  setTimeout(() => { document.getElementById('message').textContent = 'Ready'; }, 300);
                  setTimeout(() => { document.getElementById('spinner').remove(); }, 400);
                };
                document.body.appendChild(button);
              }, 500));
            </script>
            </body></html>
            """, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var page = await Assert.Single(browser.Contexts).NewPageAsync();
        await page.GotoAsync(new Uri(Path.Combine(_folder, "later.html")).AbsoluteUri);

        // The locator waits for the button the page inserts 500 ms after the load.
        await page.Locator("#late").ClickAsync();
        Assert.Equal("Clicked late", await page.Locator("#status").TextContentAsync());

        await Assertions.Expect(page.Locator("#message")).ToHaveTextAsync("Ready");
        await page.WaitForSelectorAsync("#spinner", new() { State = WaitForSelectorState.Hidden });
        Assert.Equal(42, await page.EvaluateAsync<int>("async () => { await new Promise(r => setTimeout(r, 200)); return 42; }"));
    }

    // Polls the status text (the file is read in later tasks of the page).
    private static async Task StatusAsync(IPage page, string expected)
    {
        var status = string.Empty;
        for (var attempt = 0; attempt < 100 && status != expected; attempt++)
        {
            status = await page.EvaluateAsync<string>("() => document.getElementById('status').textContent");
        }

        Assert.Equal(expected, status);
    }
}
