using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// Whether the system's sound can be shared without the engine's own (#1516): PipeWire runs for this user (its socket, or the
/// remote PIPEWIRE_REMOTE names), its tools pw-dump and pw-link are there, and PipeWire handles the sound itself (its graph
/// has an output device or virtual sink, media.class Audio/Sink). Where PipeWire runs only for screen sharing and PulseAudio
/// plays the sound (Ubuntu 22.04, Debian 11), the other programs' streams are not in PipeWire's graph, so there is nothing
/// to link and the option is not offered. Shared as source by the GStreamer backend (which opens the sound only then) and
/// Host.Core (which offers it only then), so both decide alike.
/// </summary>
internal static class PipeWireSystemAudio
{
    private static readonly TimeSpan ToolTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Whether the system's sound can be shared without the engine's own here; runs pw-dump once.</summary>
    public static bool IsAvailable()
    {
        if (!OperatingSystem.IsLinux())
        {
            return false;
        }

        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var remote = Environment.GetEnvironmentVariable("PIPEWIRE_REMOTE") is { Length: > 0 } named ? named : "pipewire-0";
        var socket = Path.IsPathRooted(remote) ? remote : runtime is { Length: > 0 } ? Path.Combine(runtime, remote) : null;
        if (socket is null || !File.Exists(socket) || !HasTool("pw-dump") || !HasTool("pw-link"))
        {
            return false;
        }

        try
        {
            using var dump = JsonDocument.Parse(Run("pw-dump", [], CancellationToken.None));
            return HandlesSound(dump.RootElement);
        }
        catch (Exception e) when (e is JsonException or IOException or Win32Exception or InvalidOperationException or OperationCanceledException)
        {
            return false;
        }
    }

    /// <summary>Whether PipeWire's graph <paramref name="dump"/> (pw-dump's array of objects) has a node of media.class Audio/Sink.</summary>
    internal static bool HandlesSound(JsonElement dump) =>
        dump.ValueKind == JsonValueKind.Array && dump.EnumerateArray().Any(item =>
            item.TryGetProperty("type", out var type) && type.GetString() == "PipeWire:Interface:Node"
            && item.TryGetProperty("info", out var info) && info.ValueKind == JsonValueKind.Object
            && info.TryGetProperty("props", out var props) && props.ValueKind == JsonValueKind.Object
            && props.TryGetProperty("media.class", out var mediaClass) && mediaClass.ValueKind == JsonValueKind.String
            && mediaClass.GetString() == "Audio/Sink");

    /// <summary>
    /// Runs a PipeWire tool and returns what it wrote to its standard output; the arguments are numbers of the graph, never
    /// parsed by a shell. A tool that does not end within five seconds is killed (<see cref="OperationCanceledException"/>).
    /// </summary>
    public static string Run(string tool, IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new IOException($"{tool} did not start.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ToolTimeout);
        try
        {
            // Both pipes are read at once, so a tool that writes much to one of them never blocks on the other.
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var errors = process.StandardError.ReadToEndAsync(timeout.Token);
            Task.WaitAll([output, errors], timeout.Token);
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            return output.Result;
        }
        catch (Exception e) when (e is OperationCanceledException or AggregateException)
        {
            process.Kill(entireProcessTree: true);
            throw new OperationCanceledException($"{tool} did not end in time.", e);
        }
    }

    private static bool HasTool(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => File.Exists(Path.Combine(folder, name)));
}
