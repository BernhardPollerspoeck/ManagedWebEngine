namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The F12 inspector without a UI: the models of the Elements, Console, Network, Sources, Performance and Memory tabs and their
/// commands. It talks to
/// the engine only through the host messages: it hands what it sends to the callback it was created with, and the host passes
/// the engine's messages of the page to <see cref="HandleMessage"/> (on the UI thread, since views bind to the models).
/// </summary>
public sealed class DevToolsInspector : ObservableModel
{
    private readonly Action<HostMessage> _send;
    private bool _open;
    private long _nextRequest;

    /// <param name="send">Sends a host message on the engine connection; called only while the inspector is open.</param>
    /// <param name="time">The clock of the Performance and Memory tabs' polling; the system's if null (tests pass their own).</param>
    public DevToolsInspector(Action<HostMessage> send, TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(send);
        _send = send;
        Elements = new ElementsModel(this);
        Console = new ConsoleModel(this);
        Network = new NetworkModel(this);
        Sources = new SourcesModel(this);
        Performance = new PerformanceModel(this, time ?? TimeProvider.System);
        Memory = new MemoryModel(this, time ?? TimeProvider.System);
    }

    /// <summary>The inspected page.</summary>
    public PageId Page { get; set; }

    public ElementsModel Elements { get; }

    public ConsoleModel Console { get; }

    public NetworkModel Network { get; }

    public SourcesModel Sources { get; }

    /// <summary>The Performance tab's live figures; polls while its <see cref="MetricsModel.IsActive"/> and the inspector is open.</summary>
    public PerformanceModel Performance { get; }

    /// <summary>The Memory tab's figures; polls while its <see cref="MetricsModel.IsActive"/> and the inspector is open.</summary>
    public MemoryModel Memory { get; }

    /// <summary>
    /// Opens the inspector (loads the tree; the engine reports DOM changes, network events and scripts) or closes it (clears the
    /// highlight and the select-element mode, turns the engine's debugger off). Nothing is sent while it is closed.
    /// </summary>
    public bool IsOpen
    {
        get => _open;
        set
        {
            if (value == _open)
            {
                return;
            }

            if (value)
            {
                _open = true;
                Send(new SetInspectorEnabled(Page, true));
                Elements.Reset();
                Send(new SetNetworkEnabled(Page, true));
                Sources.Open();
            }
            else
            {
                Sources.Close();
                Send(new SetNetworkEnabled(Page, false));
                Send(new SetInspectorEnabled(Page, false));
                _open = false;
                Elements.InspectMode = false;
            }

            Performance.UpdatePolling();
            Memory.UpdatePolling();
            Notify();
        }
    }

    /// <summary>Handles an engine message of the page; messages of other pages and messages while closed are ignored.</summary>
    public void HandleMessage(EngineMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (!_open || message.Page != Page)
        {
            return;
        }

        if (message is DomDocumentReplaced)
        {
            Elements.Reset();
            Sources.Reset();
            return;
        }

        if (!Elements.Handle(message))
        {
            Console.Handle(message);
            Network.Handle(message);
            Sources.Handle(message);
            Performance.Handle(message);
            Memory.Handle(message);
        }
    }

    /// <summary>Runs a command of <see cref="DevToolsCommands"/>; false when it does not apply now (a step while running).</summary>
    public bool Execute(string command)
    {
        switch (command)
        {
            case DevToolsCommands.ResumeOrPause:
                Sources.ResumeOrPause();
                return true;
            case DevToolsCommands.StepOver when Sources.Paused is not null:
                Sources.Step(ResumeAction.StepOver);
                return true;
            case DevToolsCommands.StepInto when Sources.Paused is not null:
                Sources.Step(ResumeAction.StepInto);
                return true;
            case DevToolsCommands.StepOut when Sources.Paused is not null:
                Sources.Step(ResumeAction.StepOut);
                return true;
            case DevToolsCommands.ToggleSelectElement:
                Elements.InspectMode = !Elements.InspectMode;
                return true;
            default:
                return false;
        }
    }

    internal long NextRequest() => ++_nextRequest;

    internal void Send(HostMessage message)
    {
        if (_open)
        {
            _send(message);
        }
    }
}
