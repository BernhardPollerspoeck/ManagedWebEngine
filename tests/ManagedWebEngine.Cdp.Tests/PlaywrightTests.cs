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

    private const string DialogPage = """
        <!DOCTYPE html>
        <html><head><title>Dialog page</title></head>
        <body><p id="status">Waiting</p>
        <button id="ask" style="width:160px;height:40px" onclick="document.getElementById('status').textContent = 'Name ' + prompt('Your name?', 'Ann')">Ask</button>
        </body></html>
        """;

    private readonly string _folder = Directory.CreateTempSubdirectory("mwe-playwright-").FullName;
    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "button.html"), ButtonPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "dialog.html"), DialogPage);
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
}
