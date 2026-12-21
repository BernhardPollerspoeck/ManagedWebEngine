namespace ManagedWebEngine.Host.Demo.Tests;

/// <summary>The desktop session type of the demo (#1461): from XDG_SESSION_TYPE, WAYLAND_DISPLAY and DISPLAY.</summary>
public sealed class DemoLogSessionTests
{
    [Theory]
    [InlineData("wayland", "wayland-0", ":0", "Wayland (über XWayland)")]
    [InlineData("wayland", null, ":0", "Wayland (über XWayland)")]
    [InlineData("Wayland", "wayland-1", ":1", "Wayland (über XWayland)")]
    [InlineData("tty", "wayland-0", ":0", "Wayland (über XWayland)")]
    [InlineData(null, "wayland-0", ":0", "Wayland (über XWayland)")]
    [InlineData("wayland", "wayland-0", null, "Wayland (ohne XWayland: DISPLAY fehlt)")]
    [InlineData("x11", null, ":0", "X11")]
    [InlineData("x11", "wayland-0", ":0", "X11")]
    [InlineData(null, null, ":0", "X11")]
    [InlineData("x11", null, null, "X11")]
    [InlineData(null, null, null, "unbekannt")]
    [InlineData("", "", "", "unbekannt")]
    public void The_session_type_comes_from_the_three_variables(string? type, string? wayland, string? display, string expected) =>
        Assert.Equal(expected, DemoLog.DescribeSession(type, wayland, display));

    [Fact]
    public void Only_the_check_page_gets_the_session_in_its_address()
    {
        Assert.Equal("file:///app/StartPage.html", DemoLog.WithSession("file:///app/StartPage.html", 1.5));
        Assert.Equal("https://example.com/", DemoLog.WithSession("https://example.com/", null));

        var withScaling = DemoLog.WithSession("file:///app/LinuxCheck.html", 1.25);
        Assert.StartsWith("file:///app/LinuxCheck.html?session=", withScaling);
        Assert.EndsWith("&scaling=1.25", withScaling);
        Assert.DoesNotContain("scaling", DemoLog.WithSession("file:///app/LinuxCheck.html", null));
    }

    [Fact]
    public void The_log_line_names_the_session_the_variables_and_the_scaling()
    {
        var line = DemoLog.SessionLine(1.25);
        Assert.StartsWith("Sitzung: ", line);
        Assert.Contains("XDG_SESSION_TYPE=", line);
        Assert.Contains("WAYLAND_DISPLAY=", line);
        Assert.Contains("DISPLAY=", line);
        Assert.EndsWith("RenderScaling=1.25", line);
    }
}
