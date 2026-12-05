using Microsoft.Playwright;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>
/// The test browser's client page itself in Playwright's Chromium (headless), when it is installed: a page opens a popup
/// (#1270), the client shows the popup and its page switcher above the page (screenshots/web-host/page-switcher.png). Without
/// an installed Chromium the test is skipped.
/// </summary>
public sealed class ClientScreenshotTests
{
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
            await page.GotoAsync($"http://127.0.0.1:{server.Port}/");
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
    }

    // The client's canvas shows a frame whose pixel (50, 50) has this colour.
    private static string PixelIs(int r, int g, int b) =>
        $"() => {{ const d = document.getElementById('page').getContext('2d').getImageData(50, 50, 1, 1).data; "
        + $"return Math.abs(d[0] - {r}) < 8 && Math.abs(d[1] - {g}) < 8 && Math.abs(d[2] - {b}) < 8; }}";
}
