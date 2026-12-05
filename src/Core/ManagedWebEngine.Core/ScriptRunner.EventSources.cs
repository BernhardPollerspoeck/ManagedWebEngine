using System.Text;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The streamed requests of the document's (or worker's) EventSources (#1247): the request goes through the page's loader
/// (in a worker: through the page, on the page's thread), and the response's head, every chunk of its body as it arrives and
/// its end come back as tasks of their own on this runner's thread.
/// </summary>
internal sealed partial class ScriptRunner
{
    private const int StreamChunkSize = 16 * 1024;

    IScriptStream IScriptHost.FetchStream(ScriptRequest request, ScriptCallback onEvent)
    {
        var stream = new ScriptStream();
        var own = SynchronizationContext.Current;

        // Every event as a task of its own on this runner's thread, in the order reported; none after Close or disposal.
        void Report(object?[] arguments)
        {
            if (own is null)
            {
                return;
            }

            own.Post(_ =>
            {
                if (!_disposed && !stream.Closed)
                {
                    Deliver(onEvent, arguments);
                }
            }, null);
        }

        // Runs where the loader runs (the page's thread): reads the body while the server sends it.
        async Task Read(int status, string? contentType, Stream body, CancellationToken cancellation)
        {
            Report(["response", status, contentType]);
            var buffer = new byte[StreamChunkSize];
            int read;
            while ((read = await body.ReadAsync(buffer, cancellation)) > 0)
            {
                Report(["data", Encoding.Latin1.GetString(buffer, 0, read)]);
            }
        }

        _ = RunAsync();
        return stream;

        async Task RunAsync()
        {
            // Never inline: the first event comes after the script that opened the stream.
            await Task.Yield();
            using var terminated = (_worker?.Cancellation ?? default).Register(stream.Close);
            try
            {
                if (_disposed || _fetchStream is null)
                {
                    throw new NotSupportedException("This page cannot stream responses.");
                }

                await _fetchStream(request, Read, stream.Token);
                Report(["end"]);
            }
            catch (Exception) when (stream.Token.IsCancellationRequested)
            {
                // Closed by the script: nothing more to report.
            }
            catch (Exception exception)
            {
                Report(["error", exception.Message]);
            }
        }
    }

    /// <summary>A streamed request: closing it cancels the load and stops the events.</summary>
    private sealed class ScriptStream : IScriptStream
    {
        private readonly CancellationTokenSource _abort = new();

        public bool Closed { get; private set; }

        public CancellationToken Token => _abort.Token;

        public void Close()
        {
            if (Closed)
            {
                return;
            }

            Closed = true;
            _abort.Cancel();
        }
    }
}
