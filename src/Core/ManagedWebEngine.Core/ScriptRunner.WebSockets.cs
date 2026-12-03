using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The WebSocket connections of the document's scripts: each connects through the page's transport, then receives in a loop;
/// every event is a task of its own on the engine thread (the awaits return to it), followed by a microtask checkpoint.
/// Sends and the closing handshake run in the order the script called them. Disposing the runner (navigation, closing the
/// page) aborts every connection without reporting anything.
/// </summary>
internal sealed partial class ScriptRunner
{
    private readonly List<ScriptWebSocket> _webSockets = [];

    IScriptWebSocket IScriptHost.OpenWebSocket(string url, IReadOnlyList<string> protocols, ScriptCallback onEvent)
    {
        var socket = new ScriptWebSocket(this, onEvent);
        if (_disposed)
        {
            return socket;
        }

        _webSockets.Add(socket);
        var connecting = _connectWebSocket is null
            ? Task.FromException<IWebSocketConnection>(new NetException(NetErrorKind.Other, "WebSockets are not available."))
            : _connectWebSocket(url, protocols, socket.Aborted);
        _ = socket.RunAsync(connecting);
        return socket;
    }

    private void CloseWebSockets()
    {
        foreach (var socket in _webSockets.ToArray())
        {
            socket.Abort();
        }

        _webSockets.Clear();
    }

    private sealed class ScriptWebSocket(ScriptRunner runner, ScriptCallback onEvent) : IScriptWebSocket
    {
        private readonly CancellationTokenSource _abort = new();
        private IWebSocketConnection? _connection;
        private Task _queue = Task.CompletedTask;
        private bool _closeRequested;

        public CancellationToken Aborted => _abort.Token;

        public void Send(bool text, byte[] data)
        {
            if (_connection is not { } connection || _closeRequested)
            {
                return;
            }

            _queue = SendAsync(_queue, connection, text, data);
        }

        public void Close(int? code, string reason)
        {
            if (_closeRequested)
            {
                return;
            }

            _closeRequested = true;
            if (_connection is not { } connection)
            {
                // Closed while connecting: the connection fails (RunAsync reports error and close 1006).
                _abort.Cancel();
                return;
            }

            _queue = CloseAsync(_queue, connection, code, reason);
        }

        public void Abort()
        {
            _abort.Cancel();
            if (_connection is { } connection)
            {
                _ = connection.DisposeAsync().AsTask();
            }
        }

        public async Task RunAsync(Task<IWebSocketConnection> connecting)
        {
            try
            {
                await ReportAsync(connecting);
            }
            finally
            {
                runner._webSockets.Remove(this);
            }
        }

        private async Task ReportAsync(Task<IWebSocketConnection> connecting)
        {
            // Never inline: the first event comes after the script that opened the connection.
            await Task.Yield();
            try
            {
                _connection = await connecting;
            }
            catch (Exception)
            {
                if (!runner._disposed)
                {
                    Failed();
                }

                return;
            }

            if (runner._disposed || _closeRequested)
            {
                await _connection.DisposeAsync();
                if (!runner._disposed)
                {
                    Failed();
                }

                return;
            }

            await using var connection = _connection;
            Emit("open", connection.Subprotocol, connection.Extensions);
            while (!runner._disposed)
            {
                WebSocketMessage message;
                try
                {
                    message = await connection.ReceiveAsync(_abort.Token);
                }
                catch (Exception)
                {
                    if (!runner._disposed)
                    {
                        Failed();
                    }

                    return;
                }

                if (message.Type == WebSocketMessageType.Close)
                {
                    Emit("close", (double)(message.CloseCode ?? 1005), message.CloseReason, true);
                    return;
                }

                Emit("message", message.Type == WebSocketMessageType.Text ? "text" : "binary",
                    message.Type == WebSocketMessageType.Text ? Encoding.UTF8.GetString(message.Data.Span) : Encoding.Latin1.GetString(message.Data.Span));
            }
        }

        private async Task SendAsync(Task previous, IWebSocketConnection connection, bool text, byte[] data)
        {
            await previous;
            try
            {
                await connection.SendAsync(text ? WebSocketMessageType.Text : WebSocketMessageType.Binary, data, _abort.Token);
            }
            catch (Exception)
            {
                // A lost connection is reported by the receive loop.
                return;
            }

            Emit("sent", (double)data.Length);
        }

        private async Task CloseAsync(Task previous, IWebSocketConnection connection, int? code, string reason)
        {
            await previous;
            try
            {
                await connection.CloseAsync(code, reason, _abort.Token);
            }
            catch (Exception)
            {
                // A lost connection is reported by the receive loop.
            }
        }

        // The connection failed or was lost: error, then close with 1006 (abnormal closure).
        private void Failed()
        {
            Emit("error", "WebSocket connection failed.");
            Emit("close", 1006d, string.Empty, false);
        }

        private void Emit(params object?[] arguments)
        {
            if (runner._disposed)
            {
                return;
            }

            runner.Report(runner.Timed(() => runner._realm.Invoke(onEvent, arguments)));
            runner.PerformMicrotaskCheckpoint();
        }
    }
}
