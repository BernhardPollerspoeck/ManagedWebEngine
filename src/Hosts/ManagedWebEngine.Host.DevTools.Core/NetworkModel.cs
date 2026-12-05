using System.Collections.ObjectModel;
using System.Globalization;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The Network tab: every request of the page in the order it started, a type filter, "Preserve log" (otherwise a navigation
/// clears the list) and the selected request, whose response body it fetches (<see cref="GetResponseBody"/>). The engine sends
/// network events only after <see cref="SetNetworkEnabled"/>, which opening the inspector sends.
/// </summary>
public sealed class NetworkModel : ObservableModel
{
    private readonly DevToolsInspector _inspector;
    private readonly Dictionary<long, NetworkRequestRow> _rows = [];
    private long _bodyRequest;
    private NetworkResourceType? _typeFilter;
    private bool _preserveLog;
    private NetworkRequestRow? _selected;

    internal NetworkModel(DevToolsInspector inspector) => _inspector = inspector;

    /// <summary>The requests in start order.</summary>
    public ObservableCollection<NetworkRequestRow> Rows { get; } = [];

    /// <summary>The type shown, null for all types.</summary>
    public NetworkResourceType? TypeFilter
    {
        get => _typeFilter;
        set => Set(ref _typeFilter, value);
    }

    /// <summary>Keeps the list across navigations.</summary>
    public bool PreserveLog
    {
        get => _preserveLog;
        set => Set(ref _preserveLog, value);
    }

    /// <summary>The request whose details show; selecting a finished request fetches its response body.</summary>
    public NetworkRequestRow? SelectedRow
    {
        get => _selected;
        set
        {
            _bodyRequest = 0;
            _selected = value;
            RequestBody();
            Notify();
        }
    }

    /// <summary>Whether a row shows under the type filter.</summary>
    public bool Shows(NetworkRequestRow row)
    {
        ArgumentNullException.ThrowIfNull(row);
        return _typeFilter is null || row.Type == _typeFilter;
    }

    public void Clear()
    {
        Rows.Clear();
        _rows.Clear();
        SelectedRow = null;
    }

    internal void Handle(EngineMessage message)
    {
        switch (message)
        {
            case NavigationStarted when !_preserveLog:
                Clear();
                break;

            case NetworkRequestStarted started:
                var added = new NetworkRequestRow(started);
                _rows[started.NetworkRequestId] = added;
                Rows.Add(added);
                break;

            case NetworkResponseReceived response when _rows.TryGetValue(response.NetworkRequestId, out var row):
                row.Response = response;
                Updated(row);
                break;

            case NetworkRequestFinished finished when _rows.TryGetValue(finished.NetworkRequestId, out var row):
                row.Finished = finished;
                Updated(row);
                break;

            case NetworkRequestFailed failed when _rows.TryGetValue(failed.NetworkRequestId, out var row):
                row.Failed = failed;
                Updated(row);
                break;

            case ResponseBody body when body.RequestId == _bodyRequest && _selected is { } selected
                && selected.Started.NetworkRequestId == body.NetworkRequestId:
                selected.Body = body;
                selected.Changed();
                break;
        }
    }

    private void Updated(NetworkRequestRow row)
    {
        if (row == _selected)
        {
            RequestBody();
        }

        row.Changed();
    }

    private void RequestBody()
    {
        if (_selected is { Finished: not null, Body: null } row && _bodyRequest == 0)
        {
            _bodyRequest = _inspector.NextRequest();
            _inspector.Send(new GetResponseBody(_inspector.Page, _bodyRequest, row.Started.NetworkRequestId));
        }
    }
}

/// <summary>A request of the Network tab: its messages so far and the texts of its row.</summary>
public sealed class NetworkRequestRow : ObservableModel
{
    internal NetworkRequestRow(NetworkRequestStarted started) => Started = started;

    public NetworkRequestStarted Started { get; }

    public NetworkResponseReceived? Response { get; internal set; }

    public NetworkRequestFinished? Finished { get; internal set; }

    public NetworkRequestFailed? Failed { get; internal set; }

    /// <summary>The response body, once fetched for the selected request.</summary>
    public ResponseBody? Body { get; internal set; }

    public NetworkResourceType Type => Started.Type;

    /// <summary>"app.js?v=2", the host for "/".</summary>
    public string Name => DevToolsText.RequestName(Started.Url);

    /// <summary>"200", "(pending)", "(failed)" or "(canceled)".</summary>
    public string Status => Failed is { } failed ? (failed.Cancelled ? "(canceled)" : "(failed)")
        : Response is { } response ? response.Status.ToString(CultureInfo.InvariantCulture) : "(pending)";

    /// <summary>"stylesheet".</summary>
    public string TypeText => Type.ToString().ToLowerInvariant();

    /// <summary>"1.5 kB" once finished.</summary>
    public string SizeText => Finished is { } finished ? DevToolsText.Size(finished.Size) : "";

    /// <summary>"6 ms" once finished or failed.</summary>
    public string TimeText => Finished is { } done ? DevToolsText.Milliseconds(done.DurationMs)
        : Failed is { } failed ? DevToolsText.Milliseconds(failed.DurationMs) : "";

    /// <summary>The request failed or its status is 400 or above.</summary>
    public bool IsError => Failed is not null || Response is { Status: >= 400 };

    /// <summary>The detail pane's lines: sections ("General", "Timing", "Response headers") with their name-value lines.</summary>
    public IReadOnlyList<(string Section, IReadOnlyList<(string Name, string Value)> Lines)> Details()
    {
        var sections = new List<(string, IReadOnlyList<(string, string)>)>();
        var general = new List<(string, string)> { ("Request URL", Started.Url), ("Request method", Started.Method) };
        if (Response is { } response)
        {
            general.Add(("Status", $"{response.Status} {response.StatusText}".TrimEnd()));
            if (response.Url != Started.Url)
            {
                general.Add(("Final URL", response.Url));
            }
        }

        if (Failed is { } failed)
        {
            general.Add(("Error", failed.Error));
        }

        general.Add(("Type", Started.Type.ToString()));
        if (Started.Initiator.Length > 0)
        {
            general.Add(("Initiator", Started.Initiator));
        }

        sections.Add(("General", general));
        if (Finished is { } finished)
        {
            sections.Add(("Timing",
            [
                ("Waiting (TTFB)", DevToolsText.Milliseconds(finished.WaitMs)),
                ("Content download", DevToolsText.Milliseconds(finished.DurationMs - finished.WaitMs)),
                ("Total", DevToolsText.Milliseconds(finished.DurationMs)),
            ]));
        }

        if (Response is { Headers.Length: > 0 } withHeaders)
        {
            sections.Add(("Response headers", [.. withHeaders.Headers.Select(h => (h.Name, h.Value))]));
        }

        return sections;
    }

    internal void Changed() => Notify(string.Empty);
}
