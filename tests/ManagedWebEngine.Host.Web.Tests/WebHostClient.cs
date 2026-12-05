using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace ManagedWebEngine.Host.Web.Tests;

/// <summary>
/// A message of the server: the JSON, and for "frame" and "fullshot" the PNG binary message that followed it (for "download"
/// the file's bytes).
/// </summary>
internal sealed record Received(int Index, JsonObject Message, byte[]? Png)
{
    public string Type => Message["type"]!.GetValue<string>();
}

/// <summary>A test client of the web host's WebSocket that records every message and waits for the ones a test expects.</summary>
internal sealed class WebHostClient : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly ClientWebSocket _socket = new();
    private readonly List<Received> _messages = [];
    private readonly Lock _lock = new();
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task _reader = Task.CompletedTask;

    public static async Task<WebHostClient> ConnectAsync(int port, int width = 400, int height = 300, double dpr = 1)
    {
        var client = new WebHostClient();
        await client._socket.ConnectAsync(new Uri($"ws://127.0.0.1:{port}/ws"), CancellationToken.None);
        client._reader = Task.Run(client.ReadAsync);
        await client.SendAsync(new JsonObject { ["type"] = "viewport", ["width"] = width, ["height"] = height, ["dpr"] = dpr, ["zoom"] = 1 });
        return client;
    }

    public WebSocketState State => _socket.State;

    public int Count
    {
        get
        {
            lock (_lock)
            {
                return _messages.Count;
            }
        }
    }

    /// <summary>The message at <paramref name="index"/> in arrival order.</summary>
    public Received At(int index)
    {
        lock (_lock)
        {
            return _messages[index];
        }
    }

    public Task SendAsync(JsonObject command) =>
        _socket.SendAsync(Encoding.UTF8.GetBytes(command.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);

    public Task SendAsync(string type) => SendAsync(new JsonObject { ["type"] = type });

    /// <summary>The first message from <paramref name="from"/> on that matches, waiting for it up to 30 s.</summary>
    public async Task<Received> WaitAsync(Func<Received, bool> match, int from = 0, string? what = null)
    {
        using var timeout = new CancellationTokenSource(Timeout);
        while (true)
        {
            Task changed;
            lock (_lock)
            {
                var found = _messages.Skip(from).FirstOrDefault(match);
                if (found is not null)
                {
                    return found;
                }

                changed = _changed.Task;
            }

            try
            {
                await changed.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                string types;
                lock (_lock)
                {
                    types = string.Join(", ", _messages.Skip(from).Select(m => m.Type));
                }

                throw new TimeoutException($"No {what ?? "matching message"} within 30 s; received: {types}");
            }
        }
    }

    public Task<Received> WaitForTypeAsync(string type, int from = 0) => WaitAsync(m => m.Type == type, from, $"\"{type}\" message");

    /// <summary>Navigates and returns the frame after load state Complete of that navigation.</summary>
    public async Task<Received> NavigateAsync(string url) =>
        await AwaitLoadAsync(() => SendAsync(new JsonObject { ["type"] = "navigate", ["url"] = url }));

    /// <summary>Runs <paramref name="action"/> and waits for the navigation it starts, its load state Complete and the next frame.</summary>
    public async Task<Received> AwaitLoadAsync(Func<Task> action)
    {
        var start = Count;
        await action();
        var navigation = await WaitForTypeAsync("navigation", start);
        var complete = await WaitAsync(m => m.Type == "load" && m.Message["state"]!.GetValue<string>() == "complete", navigation.Index,
            "load state complete");
        return await WaitForTypeAsync("frame", complete.Index);
    }

    public async Task CloseAsync()
    {
        await _socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, CancellationToken.None);
        await _reader.WaitAsync(Timeout);
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        try
        {
            await _reader;
        }
        catch (Exception exception) when (exception is WebSocketException or OperationCanceledException)
        {
        }

        _socket.Dispose();
        _stop.Dispose();
    }

    private async Task ReadAsync()
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        JsonObject? header = null;
        while (_socket.State == WebSocketState.Open || _socket.State == WebSocketState.CloseSent)
        {
            var result = await _socket.ReceiveAsync(buffer, _stop.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return;
            }

            message.Write(buffer, 0, result.Count);
            if (!result.EndOfMessage)
            {
                continue;
            }

            var bytes = message.ToArray();
            message.SetLength(0);
            if (result.MessageType == WebSocketMessageType.Text)
            {
                var json = (JsonObject)JsonNode.Parse(bytes)!;
                if (json["type"]?.GetValue<string>() is "frame" or "fullshot" or "download")
                {
                    header = json;
                    continue;
                }

                Add(json, null);
            }
            else if (header is not null)
            {
                Add(header, bytes);
                header = null;
            }
        }
    }

    private void Add(JsonObject message, byte[]? png)
    {
        lock (_lock)
        {
            _messages.Add(new Received(_messages.Count, message, png));
            var changed = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            changed.TrySetResult();
        }
    }
}
