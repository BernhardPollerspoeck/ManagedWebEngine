using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;

namespace ManagedWebEngine.Media.GStreamer;

/// <summary>
/// The links of the system sound of a screen share under PipeWire (#1516): every half second it reads PipeWire's graph
/// (<c>pw-dump</c>) and links the output ports of every playback stream (media.class Stream/Output/Audio) that is not of
/// <paramref name="ownProcess"/> to the input ports of the capture node <paramref name="node"/> (<c>pw-link</c>), channel by
/// channel; a stream that starts later is linked on the next pass. The engine's own streams (media elements, Web Audio, PCM
/// outputs) play in this process and are never linked, so they are not in the shared sound. The capture node connects to
/// nothing by itself (pipewiresrc autoconnect=false); its links go with it when the stream stops. Needs PipeWire's tools
/// pw-dump and pw-link (pipewire-bin).
/// </summary>
internal sealed class PipeWireAudioRouter(string node, int ownProcess) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;

    /// <summary>Whether PipeWire runs for this user (its socket, or the remote PIPEWIRE_REMOTE names) and its tools are there.</summary>
    public static bool IsRunning()
    {
        var runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        var remote = Environment.GetEnvironmentVariable("PIPEWIRE_REMOTE") is { Length: > 0 } named ? named : "pipewire-0";
        var socket = Path.IsPathRooted(remote) ? remote : runtime is { Length: > 0 } ? Path.Combine(runtime, remote) : null;
        return socket is not null && File.Exists(socket) && HasTool("pw-dump") && HasTool("pw-link");
    }

    /// <summary>Starts linking, on a thread of its own, until <see cref="Dispose"/>.</summary>
    public void Start()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "PipeWire system sound links" };
        _thread.Start();
    }

    public void Dispose()
    {
        _stop.Cancel();
        if (_thread is { } thread && thread != Thread.CurrentThread)
        {
            thread.Join();
        }
    }

    /// <summary>
    /// The links to make in the graph <paramref name="dump"/> (pw-dump's array of objects): from the output ports of every
    /// playback stream not of <paramref name="ownProcess"/> to the input ports of the node named <paramref name="node"/>, the
    /// same channel to the same channel (a mono stream to every input, an unknown channel by its place), without the links
    /// there are already. Empty while the node is not in the graph.
    /// </summary>
    internal static IReadOnlyList<(int Output, int Input)> Plan(JsonElement dump, string node, int ownProcess)
    {
        var nodes = new Dictionary<int, (string? Name, string? Class, string? Process)>();
        var ports = new List<(int Id, int Node, bool Output, string? Channel)>();
        var existing = new HashSet<(int, int)>();
        foreach (var item in dump.EnumerateArray())
        {
            if (!item.TryGetProperty("id", out var idElement) || !idElement.TryGetInt32(out var id)
                || !item.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var props = info.TryGetProperty("props", out var p) && p.ValueKind == JsonValueKind.Object ? p : default;
            switch (item.TryGetProperty("type", out var type) ? type.GetString() : null)
            {
                case "PipeWire:Interface:Node":
                    nodes[id] = (Text(props, "node.name"), Text(props, "media.class"), Text(props, "application.process.id"));
                    break;
                case "PipeWire:Interface:Port" when int.TryParse(Text(props, "node.id"), out var owner)
                    && Text(props, "port.monitor") != "true":
                    var direction = info.TryGetProperty("direction", out var d) ? d.GetString() : null;
                    ports.Add((id, owner, direction == "output", Text(props, "audio.channel")));
                    break;
                case "PipeWire:Interface:Link" when Number(info, "output-port-id") is { } output && Number(info, "input-port-id") is { } input:
                    existing.Add((output, input));
                    break;
            }
        }

        var target = nodes.FirstOrDefault(pair => pair.Value.Name == node).Key;
        var inputs = ports.Where(port => port.Node == target && !port.Output).OrderBy(port => port.Id).ToList();
        if (target == 0 || inputs.Count == 0)
        {
            return [];
        }

        var own = ownProcess.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var links = new List<(int, int)>();
        foreach (var (streamId, stream) in nodes.OrderBy(pair => pair.Key))
        {
            if (streamId == target || stream.Class != "Stream/Output/Audio" || stream.Process == own)
            {
                continue;
            }

            var outputs = ports.Where(port => port.Node == streamId && port.Output).OrderBy(port => port.Id).ToList();
            for (var i = 0; i < outputs.Count; i++)
            {
                var output = outputs[i];
                IEnumerable<int> to = output.Channel == "MONO" || outputs.Count == 1 ? inputs.Select(input => input.Id)
                    : inputs.FirstOrDefault(input => input.Channel is not null && input.Channel == output.Channel) is { Id: > 0 } same ? [same.Id]
                    : [inputs[i % inputs.Count].Id];
                links.AddRange(to.Where(input => !existing.Contains((output.Id, input))).Select(input => (output.Id, input)));
            }
        }

        return links;

        static string? Text(JsonElement props, string name) =>
            props.ValueKind == JsonValueKind.Object && props.TryGetProperty(name, out var value)
                ? value.ValueKind switch
                {
                    JsonValueKind.String => value.GetString(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    JsonValueKind.Number => value.GetRawText(),
                    _ => null,
                }
                : null;

        static int? Number(JsonElement info, string name) =>
            info.TryGetProperty(name, out var value) && value.TryGetInt32(out var number) ? number : null;
    }

    private void Run()
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                using var dump = JsonDocument.Parse(Tool("pw-dump", []));
                foreach (var (output, input) in Plan(dump.RootElement, node, ownProcess))
                {
                    Tool("pw-link", [output.ToString(System.Globalization.CultureInfo.InvariantCulture), input.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                }
            }
            catch (Exception e) when (e is JsonException or IOException or Win32Exception or InvalidOperationException)
            {
                // A graph read while it changed, or a port gone before its link: the next pass tries again.
            }

            _stop.Token.WaitHandle.WaitOne(Interval);
        }
    }

    // Runs a PipeWire tool and returns what it wrote; the arguments are numbers of the graph, never parsed by a shell.
    private string Tool(string name, string[] arguments)
    {
        var start = new ProcessStartInfo(name) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new IOException($"{name} did not start.");
        var errors = process.StandardError.ReadToEndAsync(_stop.Token);
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        _ = errors;
        return output;
    }

    private static bool HasTool(string name) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Any(folder => File.Exists(Path.Combine(folder, name)));
}
