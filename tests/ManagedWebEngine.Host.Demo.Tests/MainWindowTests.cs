namespace ManagedWebEngine.Host.Demo.Tests;

public sealed class MainWindowTests
{
    [Theory]
    [InlineData("  Hello  ", "Hello - ManagedWebEngine Demo")]
    [InlineData("", "ManagedWebEngine Demo")]
    [InlineData("   ", "ManagedWebEngine Demo")]
    public void The_window_title_shows_the_page_title(string pageTitle, string expected) =>
        Assert.Equal(expected, MainWindow.WindowTitleFor(pageTitle));

    [Theory]
    [InlineData(1, 1.1)]
    [InlineData(1.05, 1.1)]
    [InlineData(4, 5)]
    [InlineData(5, 5)]
    [InlineData(0.25, 0.33)]
    public void Ctrl_plus_goes_to_the_next_zoom_step_up_to_500_percent(double zoom, double expected) =>
        Assert.Equal(expected, MainWindow.ZoomIn(zoom));

    [Theory]
    [InlineData(1, 0.9)]
    [InlineData(1.05, 1)]
    [InlineData(0.33, 0.25)]
    [InlineData(0.25, 0.25)]
    [InlineData(5, 4)]
    public void Ctrl_minus_goes_to_the_next_zoom_step_down_to_25_percent(double zoom, double expected) =>
        Assert.Equal(expected, MainWindow.ZoomOut(zoom));

    [Theory]
    [InlineData("https://example.com/", true)]
    [InlineData("http://127.0.0.1:8080/page", true)]
    [InlineData("file:///home/demo/StartPage.html", false)]
    [InlineData("about:blank", false)]
    [InlineData(null, false)]
    public void Only_web_addresses_can_be_tested_as_firefox(string? url, bool expected) =>
        Assert.Equal(expected, MainWindow.HasSite(url));

    [Fact]
    public void The_mask_list_is_read_from_its_file_and_written_on_every_change_so_it_survives_a_restart()
    {
        var folder = Path.Combine(Path.GetTempPath(), "mwe-masks-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, "UserAgentMasks.json");
        try
        {
            var first = new UserAgentMaskList();
            DemoEngine.KeepUserAgentMasks(first, file);
            Assert.Empty(first.Sites);
            first.Add("example.com");
            first.Add("other.test");
            first.Remove("other.test");

            // The next start.
            var restarted = new UserAgentMaskList();
            DemoEngine.KeepUserAgentMasks(restarted, file);
            Assert.Equal(["example.com"], restarted.Sites);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
