using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>
/// An engine connection that passes everything through and keeps the last messages of both directions, with their time,
/// for the output of a failed test (#1286): it shows how far a hung step came (the click's pointer input, the engine's
/// answer). Frames and their acknowledgements are only counted, so they do not push the other messages out.
/// </summary>
internal sealed partial class RecordingEngineConnection(IEngineConnection inner) : IEngineConnection
{
    private const int Kept = 100;
    private const int MaxLength = 300;
    private readonly Queue<string> _lines = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _frames;
    private int _acks;

    public IFrameBuffers Frames => inner.Frames;

    public ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default)
    {
        Record("host -> engine", message);
        return inner.SendAsync(message, cancellationToken);
    }

    public async IAsyncEnumerable<EngineMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var message in inner.ReadMessagesAsync(cancellationToken).ConfigureAwait(false))
        {
            Record("engine -> host", message);
            yield return message;
        }
    }

    public ValueTask DisposeAsync() => inner.DisposeAsync();

    /// <summary>The kept messages, oldest first, and the number of frames and acknowledgements.</summary>
    public string Describe()
    {
        lock (_lines)
        {
            return $"The engine's last {_lines.Count} messages ({_frames} frames and {_acks} frame acknowledgements left out):\n"
                + string.Join('\n', _lines);
        }
    }

    private void Record(string direction, object message)
    {
        lock (_lines)
        {
            switch (message)
            {
                case FrameReady:
                    _frames++;
                    return;
                case FrameAck:
                    _acks++;
                    return;
            }

            // One line per message: the scripts of an evaluation span many.
            var text = Whitespace().Replace(message.ToString() ?? message.GetType().Name, " ");
            _lines.Enqueue($"{_clock.Elapsed.TotalSeconds,8:F3} s {direction} {(text.Length > MaxLength ? text[..MaxLength] + "…" : text)}");
            while (_lines.Count > Kept)
            {
                _lines.Dequeue();
            }
        }
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
