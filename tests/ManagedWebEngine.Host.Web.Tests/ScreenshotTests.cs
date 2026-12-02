using ManagedWebEngine.Host.Headless.Tests;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>
/// The frames the web host sends for a reference page, normal and with the phone preset, saved as screenshots
/// (<c>screenshots/web-host/</c>). The client page itself is not screenshot-tested: the agent container has no browser.
/// </summary>
public sealed class ScreenshotTests
{
    [Fact]
    public async Task The_frames_of_the_reference_page_normal_and_with_the_phone_preset_are_saved()
    {
        await using var server = await WebHostServer.StartAsync(new WebHostOptions { Port = 0 }, TestContext.Current.CancellationToken);
        var page = new Uri(Path.Combine(AppContext.BaseDirectory, "Pages", "reference.html")).AbsoluteUri;

        await using (var desktop = await WebHostClient.ConnectAsync(server.Port, 1024, 640))
        {
            var frame = await desktop.NavigateAsync(page);
            Assert.Equal(1024, PngReader.Read(frame.Png!).Width);
            Save("reference-page.png", frame.Png!);
        }

        await using var phone = await WebHostClient.ConnectAsync(server.Port, 390, 844);
        var phoneFrame = await phone.NavigateAsync(page);
        var png = PngReader.Read(phoneFrame.Png!);
        Assert.Equal((390, 844), (png.Width, png.Height));
        Save("reference-page-phone.png", phoneFrame.Png!);
    }

    private static void Save(string name, byte[] png)
    {
        var folder = Path.Combine(Environment.GetEnvironmentVariable("MANAGEDWEBENGINE_SCREENSHOTS") is { Length: > 0 } root
            ? root
            : Path.Combine(AppContext.BaseDirectory, "screenshots"), "web-host");
        Directory.CreateDirectory(folder);
        File.WriteAllBytes(Path.Combine(folder, name), png);
    }
}
