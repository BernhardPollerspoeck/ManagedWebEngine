namespace ManagedWebEngine.Host.Demo;

/// <summary>Writes errors and the pages' console lines to stderr and to mwe-demo.log in the user's local application data folder.</summary>
internal static class DemoLog
{
    private static readonly Lock Gate = new();

    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ManagedWebEngine", "mwe-demo.log");

    public static void Error(string message, Exception? exception = null)
    {
        Write($"{DateTimeOffset.Now:O} {message}{(exception is null ? "" : Environment.NewLine + exception)}");
    }

    /// <summary>A line about how the demo runs (not an error), e.g. that the renderers run without a sandbox.</summary>
    public static void Info(string message) => Write($"{DateTimeOffset.Now:O} {message}");

    /// <summary>A console line of a page: "[console.warn] text (source:line)".</summary>
    public static void Console(ConsoleMessage message)
    {
        var level = message.Level.ToString().ToLowerInvariant();
        var position = message.Source.Length == 0 ? "" : message.Line > 0 ? $" ({message.Source}:{message.Line})" : $" ({message.Source})";
        Write($"{DateTimeOffset.Now:O} [console.{level}] {message.Text}{position}");
    }

    /// <summary>
    /// The desktop session as the demo found it (#1461): "Wayland (über XWayland)", "X11" or "unbekannt" from
    /// XDG_SESSION_TYPE, WAYLAND_DISPLAY and DISPLAY. Avalonia has no Wayland backend, so a Wayland session runs through XWayland.
    /// </summary>
    internal static string DescribeSession(string? sessionType, string? waylandDisplay, string? display)
    {
        var hasDisplay = !string.IsNullOrEmpty(display);
        var wayland = string.Equals(sessionType, "wayland", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(waylandDisplay));
        if (wayland)
        {
            return hasDisplay ? "Wayland (über XWayland)" : "Wayland (ohne XWayland: DISPLAY fehlt)";
        }

        return string.Equals(sessionType, "x11", StringComparison.OrdinalIgnoreCase) || hasDisplay ? "X11" : "unbekannt";
    }

    /// <summary>The session of this process, read from its environment; "Kein Linux-Desktop" off Linux.</summary>
    internal static string DescribeSession() => OperatingSystem.IsLinux()
        ? DescribeSession(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"),
            Environment.GetEnvironmentVariable("DISPLAY"))
        : "Kein Linux-Desktop";

    /// <summary>The session line of the log: the session type, the three variables it comes from and the window's render scaling.</summary>
    internal static string SessionLine(double renderScaling) => FormattableString.Invariant(
        $"Sitzung: {DescribeSession()} (XDG_SESSION_TYPE={Variable("XDG_SESSION_TYPE")}, WAYLAND_DISPLAY={Variable("WAYLAND_DISPLAY")}, DISPLAY={Variable("DISPLAY")}), RenderScaling={renderScaling:0.##}");

    /// <summary>Writes <see cref="SessionLine"/> to the log.</summary>
    public static void Session(double renderScaling) => Write($"{DateTimeOffset.Now:O} {SessionLine(renderScaling)}");

    /// <summary>
    /// The address of the check page with the session in its query (the page cannot read the environment): session type, the three
    /// variables and, when the window is shown, its render scaling. Any other address stays as it is.
    /// </summary>
    internal static string WithSession(string url, double? renderScaling)
    {
        if (!url.EndsWith("/LinuxCheck.html", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        var query = new List<string>
        {
            "session=" + Uri.EscapeDataString(DescribeSession()),
            "xdg=" + Uri.EscapeDataString(Variable("XDG_SESSION_TYPE")),
            "wayland=" + Uri.EscapeDataString(Variable("WAYLAND_DISPLAY")),
            "display=" + Uri.EscapeDataString(Variable("DISPLAY")),
        };
        if (renderScaling is { } scaling)
        {
            query.Add("scaling=" + scaling.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
        }

        return url + "?" + string.Join('&', query);
    }

    private static string Variable(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value ? value : "(leer)";

    private static void Write(string line)
    {
        System.Console.Error.WriteLine(line);
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.AppendAllText(FilePath, line + Environment.NewLine);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
