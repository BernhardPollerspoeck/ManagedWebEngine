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
}
