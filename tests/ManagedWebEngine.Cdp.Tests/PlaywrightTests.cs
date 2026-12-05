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
    private Host.IEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        await File.WriteAllTextAsync(Path.Combine(_folder, "button.html"), ButtonPage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "file.html"), FilePage);
        await File.WriteAllTextAsync(Path.Combine(_folder, "one.txt"), "first");
        await File.WriteAllTextAsync(Path.Combine(_folder, "two.txt"), "second");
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
