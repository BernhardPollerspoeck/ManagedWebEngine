using System.Globalization;
using System.Net;

namespace ManagedWebEngine.Host.Web;

/// <summary>The command line of the web host: where it listens and whether the system fonts are used.</summary>
internal sealed record WebHostOptions
{
    public const string Usage = "Usage: ManagedWebEngine.Host.Web [--port 5080] [--bind 127.0.0.1] [--system-fonts]";

    /// <summary>The IP address to bind to; only the local machine by default (0.0.0.0 for a test instance).</summary>
    public string Address { get; init; } = "127.0.0.1";

    /// <summary>The TCP port; 0 picks a free one.</summary>
    public int Port { get; init; } = 5080;

    /// <summary>Adds the system fonts, with the embedded ones as fallback; without it only the embedded fonts are used.</summary>
    public bool SystemFonts { get; init; }

    /// <summary>The options of <paramref name="args"/>, or null and the reason in <paramref name="error"/>.</summary>
    public static WebHostOptions? Parse(IReadOnlyList<string> args, out string? error)
    {
        var options = new WebHostOptions();
        for (var i = 0; i < args.Count; i++)
        {
            var value = i + 1 < args.Count ? args[i + 1] : null;
            switch (args[i])
            {
                case "--port" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var port) && port <= 65535:
                    options = options with { Port = port };
                    i++;
                    break;
                case "--bind" when value is not null && IPAddress.TryParse(value, out _):
                    options = options with { Address = value };
                    i++;
                    break;
                case "--system-fonts":
                    options = options with { SystemFonts = true };
                    break;
                default:
                    error = $"Invalid argument \"{args[i]}\".";
                    return null;
            }
        }

        error = null;
        return options;
    }
}
