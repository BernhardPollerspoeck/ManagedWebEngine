using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// One end of a message channel: a MessagePort, or one end of a worker's implicit channel. A message posted on one end is
/// delivered to the other as a task on the thread that started it (the SynchronizationContext of its realm's thread), in
/// the order they were posted; until it is started, messages wait. A message already handed to the receiving thread whose
/// task has not run when the port is paused or moves to another realm goes back to the waiting ones, in order (HTML moves a
/// port's queued messages with the port). Thread-safe: the ends live on different threads.
/// </summary>
internal sealed class ScriptMessagePort : IScriptMessagePort
{
    private readonly Lock _lock = new();
    private readonly List<StructuredData> _waiting = [];
    private readonly List<StructuredData> _inFlight = [];
    private ScriptMessagePort? _partner;
    private SynchronizationContext? _context;
    private Action<StructuredData>? _receiver;
    private int _generation;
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
    /// Starts delivering to <paramref name="receiver"/> on <paramref name="context"/>, the waiting messages first (also those
    /// handed to the previous receiver's thread that it has not run yet); null stops delivering (the messages wait again).
    /// </summary>
    public void Start(SynchronizationContext? context, Action<StructuredData>? receiver)
    {
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            // The previous receiver's pending delivery tasks see the new generation and do nothing.
            _generation++;
            _waiting.InsertRange(0, _inFlight);
            _inFlight.Clear();
            _context = receiver is null ? null : context;
            _receiver = receiver;
            if (_receiver is null)
            {
                return;
            }

            var waiting = _waiting.ToList();
            _waiting.Clear();
            foreach (var message in waiting)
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
            _inFlight.Clear();
            partner = _partner;
        }

        // Disentangled (HTML: closing a port disentangles both): the other end sends nothing any more, but the messages
        // posted to it before still arrive.
        partner?.Disentangle();
    }

    private void Disentangle()
    {
        lock (_lock)
        {
            _partner = null;
        }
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
                _waiting.Add(message);
                return;
            }

            Deliver(message);
        }
    }

    /// <summary>Posts one delivery to the receiving thread; called under the lock, so deliveries keep their order.</summary>
    private void Deliver(StructuredData message)
    {
        var receiver = _receiver!;
        var generation = _generation;
        _inFlight.Add(message);
        _context!.Post(_ =>
        {
            lock (_lock)
            {
                // Closed, paused or moved on since: the message went back to _waiting (or was dropped with the port).
                if (_closed || generation != _generation)
                {
                    return;
                }

                // The tasks of one receiver run in the order they were posted: this message is the oldest in flight.
                _inFlight.RemoveAt(0);
            }

            receiver(message);
        }, null);
    }
}
