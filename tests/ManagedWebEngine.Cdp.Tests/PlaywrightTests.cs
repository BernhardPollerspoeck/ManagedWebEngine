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

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-playwright-").FullName;
    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "button.html"), ButtonPage);
        _engine = HeadlessEngine.Start();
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

        var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("#dl"));

        Assert.Equal("hello.txt", download.SuggestedFilename);
        Assert.Equal("hello download", await File.ReadAllTextAsync(await download.PathAsync(), TestContext.Current.CancellationToken));
        Assert.Equal("Downloads", await page.TitleAsync());
    }
}
