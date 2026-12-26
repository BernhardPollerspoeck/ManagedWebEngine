using ManagedWebEngine.Script;
using ManagedWebEngine.Script.Jint;

namespace ManagedWebEngine.Core;

/// <summary>
/// The BroadcastChannels of an engine (#1247), kept like the pages that get storage events (<see cref="WebStorage"/>): every
/// open channel of every page, frame and worker, by origin and name. A message goes to every other open channel of the same
/// origin and name, in the order the channels were opened, each delivery a task of its own on the receiving realm's thread.
/// Used from the engine thread and the workers' threads. With a <see cref="BroadcastRelay"/> (#1487) a message without
/// transferred ports also goes to the engine's other renderer processes, and theirs come in here.
/// </summary>
internal sealed class BroadcastChannels
{
    private readonly object _lock = new();
    private readonly List<Channel> _open = [];
    private readonly BroadcastRelay? _relay;

    public BroadcastChannels(BroadcastRelay? relay = null)
    {
        _relay = relay;
        if (relay is not null)
        {
            relay.Received += Received;
        }
    }

    /// <summary>
    /// Opens a channel of <paramref name="origin"/> (null: an opaque origin, which reaches no other channel) named
    /// <paramref name="name"/>; <paramref name="deliver"/> runs on the posting thread and queues the delivery.
    /// </summary>
    public IScriptBroadcastChannel Open(string? origin, string name, Action<StructuredData> deliver)
    {
        var channel = new Channel(this, origin, name, deliver);
        lock (_lock)
        {
            _open.Add(channel);
        }

        return channel;
    }

    private void Post(Channel source, StructuredData data)
    {
        if (source.Origin is null)
        {
            return;
        }

        Channel[] targets;
        lock (_lock)
        {
            targets = [.. _open.Where(c => c != source && c.Origin == source.Origin && c.Name == source.Name)];
        }

        foreach (var target in targets)
        {
            target.Deliver(data);
        }

        // Ports belong to this process: a message that transfers some stays in it.
        if (_relay is not null && data.Ports.Count == 0)
        {
            byte[] bytes;
            try
            {
                bytes = StructuredDataCodec.Encode(data);
            }
            catch (Dom.DomException)
            {
                // A value that cannot be written as bytes (a shared buffer) stays in this process.
                return;
            }

            _relay.Post(source.Origin, source.Name, bytes);
        }
    }

    // A message of another renderer: every open channel of the origin and name here gets it.
    private void Received(string origin, string name, byte[] bytes)
    {
        Channel[] targets;
        lock (_lock)
        {
            targets = [.. _open.Where(c => c.Origin == origin && c.Name == name)];
        }

        if (targets.Length == 0)
        {
            return;
        }

        StructuredData data;
        try
        {
            data = StructuredDataCodec.Decode(bytes);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Bytes another (untrusted) renderer made up, whatever the reader throws on them (also a string's bad length
            // prefix, FormatException or IOException): the message is dropped, this renderer goes on.
            return;
        }

        foreach (var target in targets)
        {
            target.Deliver(data);
        }
    }

    private void Remove(Channel channel)
    {
        lock (_lock)
        {
            _open.Remove(channel);
        }
    }

    private sealed class Channel(BroadcastChannels owner, string? origin, string name, Action<StructuredData> deliver) : IScriptBroadcastChannel
    {
        private volatile bool _closed;

        public string? Origin { get; } = origin;

        public string Name { get; } = name;

        public void Deliver(StructuredData data)
        {
            if (!_closed)
            {
                deliver(data);
            }
        }

        public void PostMessage(StructuredData data)
        {
            if (!_closed)
            {
                owner.Post(this, data);
            }
        }

        public void Close()
        {
            if (!_closed)
            {
                _closed = true;
                owner.Remove(this);
            }
        }
    }
}
