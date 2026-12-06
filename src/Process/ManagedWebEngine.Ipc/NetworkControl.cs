namespace ManagedWebEngine.Ipc;

/// <summary>
/// The host's own control connection to the network process (#1217): its first message carries the secret the host gave the
/// network program on standard input, so only the host can grant sandboxed renderers their folders and add certificate
/// exceptions (#1300); a renderer's connection is refused both. Each message waits for its reply; a broken connection (the
/// program was restarted) is connected again once.
/// </summary>
internal sealed class NetworkControl(Func<string> endpoint, string secret, TimeSpan connectTimeout) : IAsyncDisposable
{
    private readonly SemaphoreSlim _lock = new(1, 1);
    private Stream? _control;
    private int _nextId;

    /// <summary>Sends the messages in order; throws <see cref="IOException"/> when the network process refuses one or is gone.</summary>
    public async Task SendAsync(IReadOnlyList<(NetworkMessageKind Kind, Action<BinaryWriter> Payload)> messages, CancellationToken cancellationToken)
    {
        await _lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    if (_control is null)
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        timeout.CancelAfter(connectTimeout);
                        _control = await IpcTransport.ConnectAsync(endpoint(), timeout.Token).ConfigureAwait(false);
                        await _control.WriteAsync(NetworkWire.Message(NetworkMessageKind.Control, 0, w => w.Write(secret)), cancellationToken)
                            .ConfigureAwait(false);
                    }

                    foreach (var (kind, payload) in messages)
                    {
                        var id = ++_nextId;
                        await _control.WriteAsync(NetworkWire.Message(kind, id, payload), cancellationToken).ConfigureAwait(false);
                        if (await NetworkWire.ReadAsync(_control, cancellationToken).ConfigureAwait(false) is not (NetworkMessageKind.Reply, _, _))
                        {
                            throw new RefusedException($"The network process refused {kind}.");
                        }
                    }

                    return;
                }
                catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException or ObjectDisposedException
                    or InvalidDataException && exception is not RefusedException)
                {
                    if (_control is not null)
                    {
                        await _control.DisposeAsync().ConfigureAwait(false);
                        _control = null;
                    }

                    if (attempt > 0)
                    {
                        throw new IOException($"The network process cannot be reached: {exception.Message}", exception);
                    }
                }
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_control is not null)
        {
            await _control.DisposeAsync().ConfigureAwait(false);
        }

        _lock.Dispose();
    }

    /// <summary>A refusal of the network process: not retried.</summary>
    private sealed class RefusedException(string message) : IOException(message);
}
