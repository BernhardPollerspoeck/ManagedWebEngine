using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace ManagedWebEngine.Host.Demo;

/// <summary>
/// Several web views on one engine (#1275, the split view's test side next to the tab): an engine connection has one reader,
/// so this one reads it and hands each page's messages to that page's connection. Sending and the frames go to the engine
/// as they are; disposing a page's connection leaves the engine running (the host owns it).
/// </summary>
internal sealed class PageConnections(IEngineConnection engine)
{
    private readonly Dictionary<PageId, Channel<EngineMessage>> _pages = [];
    private readonly Lock _lock = new();
    private int _reading;
    private PageId? _first;
    private int _lastPage = 1;

    /// <summary>The engine connection behind the pages.</summary>
    public IEngineConnection Engine { get; } = engine;

    /// <summary>A page id no other page of the engine's windows uses (the split view's test sides, #1275).</summary>
    public PageId NewPage() => new(Interlocked.Increment(ref _lastPage));

    /// <summary>
    /// The connection of one page: its messages only. The first page's connection also gets the messages of pages that have
    /// none of their own: the popups (#1270), whose messages the first page's web view core passes on.
    /// </summary>
    public IEngineConnection ForPage(PageId page)
    {
        lock (_lock)
        {
            if (!_pages.TryGetValue(page, out var messages))
            {
                _pages[page] = messages = Channel.CreateUnbounded<EngineMessage>();
            }

            _first ??= page;

            return new PageConnection(this, messages);
        }
    }

    /// <summary>The page is gone: its later messages are dropped.</summary>
    public void Release(PageId page)
    {
        lock (_lock)
        {
            if (_pages.Remove(page, out var messages))
            {
                messages.Writer.TryComplete();
            }
        }
    }

    private void StartReading()
    {
        if (Interlocked.Exchange(ref _reading, 1) == 0)
        {
            _ = Task.Run(ReadAsync);
        }
    }

    private async Task ReadAsync()
    {
        Exception? failure = null;
        try
        {
            await foreach (var message in Engine.ReadMessagesAsync().ConfigureAwait(false))
            {
                Channel<EngineMessage>? messages;
                lock (_lock)
                {
                    if (!_pages.TryGetValue(message.Page, out messages) && _first is { } first)
                    {
                        _pages.TryGetValue(first, out messages);
                    }
                }

                messages?.Writer.TryWrite(message);
            }
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        // The engine is gone: each page's reader ends as the engine's would (with its failure, if any).
        lock (_lock)
        {
            foreach (var messages in _pages.Values)
            {
                messages.Writer.TryComplete(failure);
            }
        }
    }

    private sealed class PageConnection(PageConnections owner, Channel<EngineMessage> messages) : IEngineConnection
    {
        public IFrameBuffers Frames => owner.Engine.Frames;

        public ValueTask SendAsync(HostMessage message, CancellationToken cancellationToken = default) =>
            owner.Engine.SendAsync(message, cancellationToken);

        public async IAsyncEnumerable<EngineMessage> ReadMessagesAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            owner.StartReading();
            await foreach (var message in messages.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                yield return message;
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
