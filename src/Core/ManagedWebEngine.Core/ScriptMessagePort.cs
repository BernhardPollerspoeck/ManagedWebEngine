using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// One end of a message channel: a MessagePort, or one end of a worker's implicit channel. A message posted on one end is
/// delivered to the other as a task on the thread that started it (the SynchronizationContext of its realm's thread), in
/// the order they were posted; until it is started, messages wait. Thread-safe: the ends live on different threads.
/// </summary>
internal sealed class ScriptMessagePort : IScriptMessagePort
{
    private readonly Lock _lock = new();
    private readonly Queue<StructuredData> _waiting = new();
    private ScriptMessagePort? _partner;
    private SynchronizationContext? _context;
    private Action<StructuredData>? _receiver;
    private bool _closed;

    private ScriptMessagePort()
    {
    }

    /// <summary>Two entangled ends.</summary>
    public static (ScriptMessagePort Port1, ScriptMessagePort Port2) CreatePair()
    {
        var port1 = new ScriptMessagePort();
        var port2 = new ScriptMessagePort();
        port1._partner = port2;
        port2._partner = port1;
        return (port1, port2);
    }

    public void PostMessage(StructuredData message)
    {
        ArgumentNullException.ThrowIfNull(message);
        ScriptMessagePort? partner;
        lock (_lock)
        {
            partner = _closed ? null : _partner;
        }

        partner?.Enqueue(message);
    }

    /// <summary>
    /// Starts delivering to <paramref name="receiver"/> on <paramref name="context"/>, the waiting messages first; null
    /// stops delivering (the messages wait again).
    /// </summary>
    public void Start(SynchronizationContext? context, Action<StructuredData>? receiver)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _context = receiver is null ? null : context;
            _receiver = receiver;
            while (_receiver is not null && _waiting.TryDequeue(out var message))
            {
                Deliver(message);
            }
        }
    }

    public void Close()
    {
        ScriptMessagePort? partner;
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            _closed = true;
            _receiver = null;
            _context = null;
            _waiting.Clear();
            partner = _partner;
        }

        // Disentangled: the other end neither sends nor receives any more either (HTML: closing a port disentangles both).
        partner?.Close();
    }

    private void Enqueue(StructuredData message)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            if (_receiver is null)
            {
                _waiting.Enqueue(message);
                return;
            }

            Deliver(message);
        }
    }

    /// <summary>Posts one delivery to the receiving thread; called under the lock, so deliveries keep their order.</summary>
    private void Deliver(StructuredData message)
    {
        var receiver = _receiver!;
        _context!.Post(_ =>
        {
            // A port closed (or moved on) after the message was posted gets nothing.
            lock (_lock)
            {
                if (_closed || _receiver != receiver)
                {
                    return;
                }
            }

            receiver(message);
        }, null);
    }
}
