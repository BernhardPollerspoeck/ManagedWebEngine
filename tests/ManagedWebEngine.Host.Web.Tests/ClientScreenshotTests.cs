using ManagedWebEngine.Contracts.Tests.Net;
using Microsoft.Playwright;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>
/// The test browser's client page itself in Playwright's Chromium (headless) against the web host in process, when it is
/// installed: a page opens a popup (#1270), the client shows the popup and its page switcher above the page
/// (screenshots/web-host/page-switcher.png); the split view and the mask indicator of #1276, run through the real buttons,
/// saved as screenshots (<c>screenshots/web-host/</c>); a scrolled page without a background
/// shows no trace of the frame before (#1341, client-scrolled.png); an IME composition in the hidden textarea reaches
/// the page with each step's caret (#1384). Without an installed Chromium the tests are skipped.
/// </summary>
public sealed class ClientScreenshotTests
{
    // A blue link over the top 100 px, below it the page's navigator.userAgent.
    private const string UaPage = """
        <!DOCTYPE html>
        <html><head><meta charset="utf-8"><title>UA</title>
        <style>body { margin: 0; background: #fff; font: 16px sans-serif; } #link { display: block; height: 100px; background: #00f; color: #fff; }</style>
        </head><body><a id="link" href="/ua.html">This page</a><p id="ua"></p>
        <script>document.getElementById('ua').textContent = navigator.userAgent;</script></body></html>
        """;

    // True once the new tab's start page has committed: its address would otherwise overwrite an address typed before.
    private const string StartPageCommitted = "() => document.getElementById('address').value.endsWith('StartPage.html')";

    // True once the canvas shows the blue link (away from its text) and has the size of its view (the frame after a resize).
    private const string ShowsUaPage = """
        id => {
          const canvas = document.getElementById(id);
          if (!canvas.style.width || Math.abs(canvas.width - canvas.parentElement.clientWidth) > 1) return false;
          const [r, g, b] = canvas.getContext('2d').getImageData(200, 80, 1, 1).data;
          return r === 0 && g === 0 && b === 255;
        }
        """;

    [Fact]
    public async Task The_split_view_and_the_mask_indicator_run_through_the_client()
    {
        await using var server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        await using var http = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", UaPage,
            ("Content-Type", "text/html; charset=utf-8"), ("Cache-Control", "no-store")));
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException exception)
        {
            Assert.Skip("Playwright's Chromium is not installed: " + exception.Message.Split('\n')[0].Trim());
            return;
        }

        await using (browser)
        {
            var page = await browser.NewPageAsync(new BrowserNewPageOptions
            {
                ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
                DeviceScaleFactor = 1,
            });
            var errors = new List<string>();
            page.PageError += (_, error) => errors.Add(error);
            await page.GotoAsync(server.Url);
            await page.WaitForFunctionAsync(StartPageCommitted);
            var url = http.Url("/ua.html");
            await page.FillAsync("#address", url);
            await page.PressAsync("#address", "Enter");
            await page.WaitForFunctionAsync(ShowsUaPage, "page");

            // "Seite funktioniert nicht?": left the page as it is, right the test load with the Firefox identity.
            await page.ClickAsync("#split-open");
            await page.WaitForFunctionAsync(ShowsUaPage, "test-page");
            await page.WaitForFunctionAsync(ShowsUaPage, "page");
            Assert.True(await page.IsVisibleAsync("text=Eigene Kennung"));
            Assert.True(await page.IsVisibleAsync("text=Als Firefox (Test)"));
            Save("client-split-view.png", await page.ScreenshotAsync());

            // "Rechts funktioniert": the engine's warning page in the tab; "Continue as Firefox" by keyboard (Tab, Enter).
            await page.ClickAsync("#split-right");
            Assert.True(await page.IsHiddenAsync("#test-pane"));
            await page.WaitForFunctionAsync("() => document.title !== 'Testbrowser' && !document.title.startsWith('UA')");
            await page.Locator("#page").ClickAsync(new LocatorClickOptions { Position = new Position { X = 5, Y = 5 } });
            await page.Keyboard.PressAsync("Tab");
            await page.Keyboard.PressAsync("Enter");
            await page.WaitForSelectorAsync("#mask", new PageWaitForSelectorOptions { State = WaitForSelectorState.Visible });
            await page.WaitForFunctionAsync(ShowsUaPage, "page");
            Assert.Equal([new UserAgentMaskSite("127.0.0.1")], server.MaskSites);

            // Still broken while masked: "Geht beides nicht" closes the split view with the hint.
            await page.ClickAsync("#split-open");
            await page.WaitForFunctionAsync(ShowsUaPage, "test-page");
            await page.ClickAsync("#split-neither");
            await page.WaitForSelectorAsync("#notice", new PageWaitForSelectorOptions { State = WaitForSelectorState.Visible });
            await page.WaitForFunctionAsync(ShowsUaPage, "page");
            Assert.Contains("Engine", await page.TextContentAsync("#notice-text"), StringComparison.Ordinal);
            Save("client-masked.png", await page.ScreenshotAsync());

            // "Maskierung beenden": the indicator goes and the page loads again with the own identity.
            var before = Count(http);
            await page.ClickAsync("#mask-end");
            await page.WaitForSelectorAsync("#mask", new PageWaitForSelectorOptions { State = WaitForSelectorState.Hidden });
            Assert.Empty(server.MaskSites);
            var deadline = DateTime.UtcNow.AddSeconds(30);
            while (!ReloadedUnmasked(http, before))
            {
                Assert.True(DateTime.UtcNow < deadline, "No reload with the own identity within 30 s.");
                await Task.Delay(20, TestContext.Current.CancellationToken);
            }

            Assert.Empty(errors);
        }
    }

    [Fact]
    public async Task A_scrolled_page_without_a_background_shows_no_trace_of_the_previous_frame()
    {
        await using var server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException exception)
        {
            Assert.Skip("Playwright's Chromium is not installed: " + exception.Message.Split('\n')[0].Trim());
            return;
        }

        await using (browser)
        {
            var page = await browser.NewPageAsync(new BrowserNewPageOptions
            {
                ViewportSize = new ViewportSize { Width = 1280, Height = 800 },
                DeviceScaleFactor = 1,
            });
            await page.GotoAsync(server.Url);
            await page.WaitForFunctionAsync(StartPageCommitted);
            await page.FillAsync("#address", new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "no-background.html")).AbsoluteUri);
            await page.PressAsync("#address", "Enter");
            await page.WaitForFunctionAsync(TopRightColumn, "some");

            // The engine's frames are transparent where the page paints nothing: after the wheel the word at the top right
            // is gone from the canvas, not drawn over by the next frame (#1341).
            await page.Mouse.MoveAsync(300, 400);
            await page.Mouse.WheelAsync(0, 600);
            await page.WaitForFunctionAsync(TopRightColumn, "none");
            Save("client-scrolled.png", await page.ScreenshotAsync());
        }
    }

    [Fact]
    public async Task The_hidden_textareas_ime_composition_reaches_the_page_with_the_current_caret()
    {
        await using var server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException exception)
        {
            Assert.Skip("Playwright's Chromium is not installed: " + exception.Message.Split('\n')[0].Trim());
            return;
        }

        await using (browser)
        {
            var page = await browser.NewPageAsync(new BrowserNewPageOptions { ViewportSize = new ViewportSize { Width = 1024, Height = 640 } });
            await page.GotoAsync(server.Url);
            await page.WaitForFunctionAsync(StartPageCommitted);
            await page.FillAsync("#address", new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "composition.html")).AbsoluteUri);
            await page.PressAsync("#address", "Enter");
            // The page's autofocused field sends its caret: the textarea moves there (#1384).
            await page.WaitForFunctionAsync("() => document.getElementById('input').style.position === 'fixed'");
            await page.FocusAsync("#input");

            // Chromium's own IME path into the focused textarea: each step changes its value and caret, then commits.
            var cdp = await page.Context.NewCDPSessionAsync(page);
            foreach (var (text, caret) in new[] { ("k", 1), ("ka", 2), ("ka", 1) })
            {
                await cdp.SendAsync("Input.imeSetComposition", new Dictionary<string, object>
                {
                    ["text"] = text, ["selectionStart"] = caret, ["selectionEnd"] = caret,
                });
            }

            await cdp.SendAsync("Input.insertText", new Dictionary<string, object> { ["text"] = "KA" });
            await page.WaitForFunctionAsync("() => [...document.querySelectorAll('#console .text')].some(t => t.textContent.startsWith('end '))");

            var lines = await page.EvalOnSelectorAllAsync<string[]>("#console .text", "items => items.map(i => i.textContent)");
            // The page gets each step's caret, not the one before it.
            Assert.Equal(["update k 1", "update ka 2", "update ka 1"], lines.Where(l => l.StartsWith("update ", StringComparison.Ordinal)).Take(3));
            Assert.Contains("end KA KA", lines);
        }
    }

    [Fact]
    public async Task Ctrl_z_and_ctrl_y_undo_and_redo_in_the_page_not_in_the_hidden_textarea()
    {
        await using var server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException exception)
        {
            Assert.Skip("Playwright's Chromium is not installed: " + exception.Message.Split('\n')[0].Trim());
            return;
        }

        await using (browser)
        {
            var page = await browser.NewPageAsync(new BrowserNewPageOptions { ViewportSize = new ViewportSize { Width = 1024, Height = 640 } });
            await page.GotoAsync(server.Url);
            await page.WaitForFunctionAsync(StartPageCommitted);
            await page.FillAsync("#address", new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "undo.html")).AbsoluteUri);
            await page.PressAsync("#address", "Enter");
            await page.WaitForFunctionAsync("() => document.getElementById('input').style.position === 'fixed'");
            await page.FocusAsync("#input");

            // Typed into the hidden textarea, as a person types (#1422): the page's history, not the textarea's, undoes it.
            await page.Keyboard.TypeAsync("abcdef");
            await page.WaitForFunctionAsync(Logged("input insertText abcdef"));
            await page.Keyboard.PressAsync("Control+z");
            await page.WaitForFunctionAsync(Logged("input historyUndo "));
            await page.Keyboard.PressAsync("Control+y");
            await page.WaitForFunctionAsync(Logged("input historyRedo abcdef"));
            await page.Keyboard.PressAsync("Control+Shift+z");
            await page.Keyboard.TypeAsync("g");
            await page.WaitForFunctionAsync(Logged("input insertText abcdefg"));

            var lines = await page.EvalOnSelectorAllAsync<string[]>("#console .text", "items => items.map(i => i.textContent)");
            Assert.Equal(
            [
                "input insertText a", "input insertText ab", "input insertText abc", "input insertText abcd", "input insertText abcde",
                "input insertText abcdef", "input historyUndo ", "input historyRedo abcdef", "input insertText abcdefg",
            ], lines.Where(l => l.StartsWith("input ", StringComparison.Ordinal)));
        }
    }

    private static string Logged(string line) =>
        "() => [...document.querySelectorAll('#console .text')].some(t => t.textContent === " + System.Text.Json.JsonSerializer.Serialize(line) + ")";

    // Whether the canvas's top right column (where the page's big word is before scrolling) has "some" or "none" drawn pixels.
    private const string TopRightColumn = """
        wanted => {
          const canvas = document.getElementById('page');
          if (canvas.width < 1000 || canvas.height < 120) return false;
          const data = canvas.getContext('2d').getImageData(620, 0, 380, 120).data;
          let drawn = false;
          for (let i = 3; i < data.length; i += 4) if (data[i] > 0) { drawn = true; break; }
          return drawn === (wanted === 'some');
        }
        """;

    private static bool ReloadedUnmasked(LocalHttpServer http, int from)
    {
        lock (http.Received)
        {
            return http.Received.Skip(from).Any(r => r.Header("User-Agent")?.Contains("Firefox", StringComparison.Ordinal) == false);
        }
    }

    private static int Count(LocalHttpServer http)
    {
        lock (http.Received)
        {
            return http.Received.Count;
        }
    }

    private static void Save(string name, byte[] png)
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } root
            ? root
            : Path.Combine(AppContext.BaseDirectory, "screenshots"), "web-host");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name), png);
    }

    [Fact]
    public async Task A_popup_shows_the_page_switcher_above_the_page()
    {
        await using var server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        using var playwright = await Playwright.CreateAsync();
        IBrowser browser;
        try
        {
            browser = await playwright.Chromium.LaunchAsync(new BrowserTypeLaunchOptions { Headless = true });
        }
        catch (PlaywrightException exception)
        {
            Assert.Skip("Playwright's Chromium is not installed: " + exception.Message.Split('\n')[0]);
            return;
        }

        await using (browser)
        {
            var page = await browser.NewPageAsync(new BrowserNewPageOptions { ViewportSize = new ViewportSize { Width = 1024, Height = 640 } });
            var log = new ClientLog(page);
            try
            {
                await page.GotoAsync($"http://127.0.0.1:{server.Port}/");
                await page.WaitForFunctionAsync(StartPageCommitted);
                var opener = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "opener.html")).AbsoluteUri;
                await page.FillAsync("#address", opener);
                await page.PressAsync("#address", "Enter");
                await page.WaitForFunctionAsync("() => document.getElementById('title').textContent === 'Opener'");
                await page.WaitForFunctionAsync(PixelIs(255, 0, 0));

                // A click on the page's target=_blank link: the popup is shown at once, with the switcher of both pages.
                await page.ClickAsync("#page", new PageClickOptions { Position = new Position { X = 100, Y = 100 } });
                await page.WaitForFunctionAsync("() => document.querySelectorAll('#pages button').length === 2 && !document.getElementById('pages').hidden");
                await page.WaitForFunctionAsync("() => document.querySelector('#pages button.active').textContent === 'Popup'");
                await page.WaitForFunctionAsync(PixelIs(0, 0, 255));

                var folder = Path.Combine(Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } root
                    ? root
                    : Path.Combine(AppContext.BaseDirectory, "screenshots"), "web-host");
                Directory.CreateDirectory(folder);
                var file = Path.Combine(folder, "page-switcher.png");
                await page.ScreenshotAsync(new PageScreenshotOptions { Path = file });

                Assert.Equal(["Opener", "Popup"], await page.EvalOnSelectorAllAsync<string[]>("#pages button", "buttons => buttons.map(b => b.textContent)"));
                Assert.True(new FileInfo(file).Length > 0);
            }
            catch
            {
                // #1286: this test once waited 30 s in a full run and never failed again; on a failure its output says how
                // far it came, and the client's state is saved as page-switcher-failed.png.
                TestContext.Current.TestOutputHelper?.WriteLine(await log.DescribeAsync());
                try
                {
                    Save("page-switcher-failed.png", await page.ScreenshotAsync(new PageScreenshotOptions { Timeout = 5000 }));
                }
                catch (PlaywrightException exception)
                {
                    TestContext.Current.TestOutputHelper?.WriteLine("No screenshot of the failure: " + exception.Message.Split('\n')[0]);
                }

                throw;
            }
        }
    }

    /// <summary>
    /// The client page's console, its errors and its WebSocket messages to and from the web host, with their time, for the
    /// output of a failed test (#1286). The frames (PNG messages) are only counted.
    /// </summary>
    private sealed class ClientLog
    {
        private const int Kept = 100;
        private const int MaxLength = 300;
        private readonly IPage _page;
        private readonly Queue<string> _lines = new();
        private readonly System.Diagnostics.Stopwatch _clock = System.Diagnostics.Stopwatch.StartNew();
        private int _binary;

        public ClientLog(IPage page)
        {
            _page = page;
            page.Console += (_, message) => Note($"console {message.Type}: {message.Text}");
            page.PageError += (_, error) => Note("page error: " + error);
            page.WebSocket += (_, socket) =>
            {
                Note("socket opened: " + socket.Url);
                socket.FrameSent += (_, frame) => Frame("client -> host", frame);
                socket.FrameReceived += (_, frame) => Frame("host -> client", frame);
                socket.Close += (_, _) => Note("socket closed");
            };
        }

        public async Task<string> DescribeAsync()
        {
            string state;
            try
            {
                state = await _page.EvaluateAsync<string>(
                    "() => `title: ${document.getElementById('title').textContent}; pages: ${document.getElementById('pages').outerHTML}`");
            }
            catch (PlaywrightException exception)
            {
                state = "unknown: " + exception.Message.Split('\n')[0];
            }

            lock (_lines)
            {
                return $"Client state: {state}\nThe client's last {_lines.Count} messages ({_binary} frames left out):\n"
                    + string.Join('\n', _lines);
            }
        }

        private void Frame(string direction, IWebSocketFrame frame)
        {
            // A frame's PNG (Playwright fills Text and Binary for every message): only counted.
            if (frame.Binary is [0x89, 0x50, 0x4E, 0x47, ..])
            {
                Interlocked.Increment(ref _binary);
                return;
            }

            Note($"{direction} {frame.Text}");
        }

        private void Note(string line)
        {
            var text = line.ReplaceLineEndings(" ");
            lock (_lines)
            {
                _lines.Enqueue($"{_clock.Elapsed.TotalSeconds,8:F3} s {(text.Length > MaxLength ? text[..MaxLength] + "…" : text)}");
                while (_lines.Count > Kept)
                {
                    _lines.Dequeue();
                }
            }
        }
    }

    // The client's canvas shows a frame whose pixel (50, 50) has this colour.
    private static string PixelIs(int r, int g, int b) =>
        $"() => {{ const d = document.getElementById('page').getContext('2d').getImageData(50, 50, 1, 1).data; "
        + $"return Math.abs(d[0] - {r}) < 8 && Math.abs(d[1] - {g}) < 8 && Math.abs(d[2] - {b}) < 8; }}";
}
