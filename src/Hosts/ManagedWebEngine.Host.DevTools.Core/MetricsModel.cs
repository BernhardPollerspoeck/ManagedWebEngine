namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The polling of the Performance and Memory tabs: while <see cref="IsActive"/> (a view sets it while its tab is selected) and
/// the inspector is open, it asks the engine for a snapshot (<see cref="GetPerformanceMetrics"/>) at once and then once per
/// second, with at most one request outstanding (a paused debugger may delay the answer). A fault or crash of the page gives
/// the outstanding request up: a crashed renderer never answers it.
/// </summary>
public abstract class MetricsModel : ObservableModel
{
    /// <summary>How often the tab asks for a snapshot.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly DevToolsInspector _inspector;
    private readonly TimeProvider _time;
    private bool _active;
    private ITimer? _timer;
    private SynchronizationContext? _context;
    private long _outstanding;

    private protected MetricsModel(DevToolsInspector inspector, TimeProvider time)
    {
        _inspector = inspector;
        _time = time;
    }

    /// <summary>The tab is shown: the model asks for snapshots while the inspector is open.</summary>
    public bool IsActive
    {
        get => _active;
        set
        {
            if (Set(ref _active, value))
            {
                UpdatePolling();
            }
        }
    }

    /// <summary>Starts or stops the polling after <see cref="IsActive"/> or the inspector's open state changed.</summary>
    internal void UpdatePolling()
    {
        var poll = _active && _inspector.IsOpen;
        if (poll == _timer is not null)
        {
            return;
        }

        _outstanding = 0;
        if (!poll)
        {
            _timer!.Dispose();
            _timer = null;
            return;
        }

        // The ticks come on a timer thread; the models live on the thread that activated them (the UI thread).
        _context = SynchronizationContext.Current;
        _timer = _time.CreateTimer(_ => Tick(), null, PollInterval, PollInterval);
        Poll();
    }

    internal void Handle(EngineMessage message)
    {
        switch (message)
        {
            case PerformanceMetricsReported metrics when _outstanding != 0 && metrics.RequestId == _outstanding:
                _outstanding = 0;
                Apply(metrics);
                break;

            case PageCrashed or EngineFault:
                // A crashed renderer never answers the request it had, and answers new ones with a fault without a request id:
                // the request is given up, so the next tick asks again (and, after a reload, the new renderer answers).
                _outstanding = 0;
                break;
        }
    }

    /// <summary>Takes a snapshot the engine sent for this model.</summary>
    private protected abstract void Apply(PerformanceMetricsReported metrics);

    private void Tick()
    {
        if (_context is { } context)
        {
            context.Post(_ => Poll(), null);
        }
        else
        {
            Poll();
        }
    }

    private void Poll()
    {
        if (_timer is null || _outstanding != 0)
        {
            return;
        }

        _outstanding = _inspector.NextRequest();
        _inspector.Send(new GetPerformanceMetrics(_inspector.Page, _outstanding));
    }
}
