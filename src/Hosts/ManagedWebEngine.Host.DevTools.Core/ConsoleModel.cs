using System.Collections.ObjectModel;

namespace ManagedWebEngine.Host.DevTools;

/// <summary>
/// The Console tab: the page's console lines (<see cref="ConsoleMessage"/>) with a level filter, and the input line with its
/// history, which evaluates JavaScript in the page (<see cref="EvaluateScript"/>), or on the selected frame while the page is
/// paused (<see cref="EvaluateOnCallFrame"/>); objects in a result expand through <see cref="GetRemoteProperties"/>.
/// </summary>
public sealed class ConsoleModel : ObservableModel
{
    /// <summary>The object group of the console's results, released by <see cref="Clear"/>.</summary>
    public const string ObjectGroup = "console";

    private readonly DevToolsInspector _inspector;
    private readonly List<string> _history = [];
    private readonly HashSet<long> _evaluations = [];
    private readonly Dictionary<long, RemoteObjectNode> _propertyRequests = [];
    private int _historyIndex;
    private string _input = string.Empty;
    private ConsoleLevel? _levelFilter;

    internal ConsoleModel(DevToolsInspector inspector) => _inspector = inspector;

    /// <summary>The console's lines in order: page lines, echoed inputs and results.</summary>
    public ObservableCollection<ConsoleEntry> Entries { get; } = [];

    /// <summary>The expressions evaluated so far, oldest first.</summary>
    public IReadOnlyList<string> History => _history;

    /// <summary>The input line.</summary>
    public string Input
    {
        get => _input;
        set => Set(ref _input, value ?? string.Empty);
    }

    /// <summary>The level shown, null for all levels; echoed inputs and results always show.</summary>
    public ConsoleLevel? LevelFilter
    {
        get => _levelFilter;
        set => Set(ref _levelFilter, value);
    }

    /// <summary>Whether an entry shows under the level filter.</summary>
    public bool Shows(ConsoleEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return entry.Level is null || _levelFilter is null || entry.Level == _levelFilter;
    }

    /// <summary>Evaluates the input line (Enter): echoes it, keeps it in the history and clears the line.</summary>
    public void Submit()
    {
        var expression = Input.Trim();
        if (expression.Length == 0)
        {
            return;
        }

        if (_history.Count == 0 || _history[^1] != expression)
        {
            _history.Add(expression);
        }

        _historyIndex = _history.Count;
        Input = string.Empty;
        Entries.Add(new ConsoleEntry(ConsoleEntryKind.Input, null, expression, string.Empty, 0, null));
        var request = _inspector.NextRequest();
        _evaluations.Add(request);
        var page = _inspector.Page;
        _inspector.Send(_inspector.Sources.Paused is null
            ? new EvaluateScript(page, request, expression, ReturnByValue: false, AwaitPromise: true, ObjectGroup)
            : new EvaluateOnCallFrame(page, request, _inspector.Sources.SelectedFrame, expression, ObjectGroup));
    }

    /// <summary>Up (-1) and Down (+1) walk the history; past its end the input line is empty again.</summary>
    public void StepHistory(int delta)
    {
        if (_history.Count == 0)
        {
            return;
        }

        _historyIndex = Math.Clamp(_historyIndex + delta, 0, _history.Count);
        Input = _historyIndex < _history.Count ? _history[_historyIndex] : string.Empty;
    }

    /// <summary>Clears the lines and releases the results' objects in the page.</summary>
    public void Clear()
    {
        Entries.Clear();
        _propertyRequests.Clear();
        _inspector.Send(new ReleaseRemoteObjects(_inspector.Page, null, ObjectGroup));
    }

    internal void RequestProperties(RemoteObjectNode node, string objectId)
    {
        if (_propertyRequests.ContainsValue(node))
        {
            return;
        }

        var request = _inspector.NextRequest();
        _propertyRequests[request] = node;
        _inspector.Send(new GetRemoteProperties(_inspector.Page, request, objectId, OwnProperties: true));
    }

    internal void Handle(EngineMessage message)
    {
        switch (message)
        {
            case ConsoleMessage line:
                Entries.Add(new ConsoleEntry(ConsoleEntryKind.Message, line.Level, line.Text, line.Source, line.Line, null));
                break;

            case ScriptEvaluated evaluated when _evaluations.Remove(evaluated.RequestId):
                if (evaluated.Exception is { } exception)
                {
                    Entries.Add(new ConsoleEntry(ConsoleEntryKind.Exception, null, exception.Text, string.Empty, 0, null));
                }
                else
                {
                    var value = evaluated.Result ?? new RemoteValue("undefined", null, null, null, null, null, null);
                    var node = new RemoteObjectNode(this, string.Empty, value, null);
                    Entries.Add(new ConsoleEntry(ConsoleEntryKind.Result, null, DevToolsText.Preview(value), string.Empty, 0, node));
                }

                break;

            case RemoteProperties properties when _propertyRequests.Remove(properties.RequestId, out var node):
                node.Children.Clear();
                if (properties.Exception is { } failed)
                {
                    node.Children.Add(RemoteObjectNode.Error(this, failed.Text));
                }

                foreach (var property in properties.Properties.Where(p => p.IsOwn))
                {
                    node.Children.Add(new RemoteObjectNode(this, property.Name + ": ", property.Value, null));
                }

                node.MarkLoaded();
                break;
        }
    }
}

/// <summary>What a console line is.</summary>
public enum ConsoleEntryKind
{
    /// <summary>A line of the page's console (<see cref="ConsoleMessage"/>), with its level and source.</summary>
    Message,

    /// <summary>An evaluated expression, echoed.</summary>
    Input,

    /// <summary>The result of an evaluation; <see cref="ConsoleEntry.Value"/> holds it.</summary>
    Result,

    /// <summary>The exception an evaluation threw.</summary>
    Exception,
}

/// <summary>A line of the console.</summary>
/// <param name="Level">The level of a page line; null for inputs and results, which always show.</param>
/// <param name="Source">The script URL of a page line, empty if unknown.</param>
/// <param name="Line">The 1-based line of a page line, 0 if unknown.</param>
/// <param name="Value">The result of an evaluation, expandable when it is an object.</param>
public sealed record ConsoleEntry(ConsoleEntryKind Kind, ConsoleLevel? Level, string Text, string Source, int Line, RemoteObjectNode? Value)
{
    /// <summary>The source link: "app.js:7", empty without source.</summary>
    public string SourceLink => Source.Length == 0 ? string.Empty : DevToolsText.SourceName(Source) + (Line > 0 ? ":" + Line : "");
}

/// <summary>
/// A value in the console or a scope: its header ("a: 1"), and for an object its own properties, loaded when it is expanded the
/// first time.
/// </summary>
public sealed class RemoteObjectNode : ObservableModel
{
    private readonly ConsoleModel _console;
    private bool _expanded;
    private bool _loaded;

    internal RemoteObjectNode(ConsoleModel console, string label, RemoteValue? value, string? header)
    {
        _console = console;
        Value = value;
        Header = header ?? label + (value is null ? string.Empty : DevToolsText.Preview(value.Value));
    }

    /// <summary>The line of the node: the label and the value's preview.</summary>
    public string Header { get; }

    /// <summary>The value; null for an error line.</summary>
    public RemoteValue? Value { get; }

    /// <summary>The line is an error (the properties could not be read).</summary>
    public bool IsError { get; private init; }

    /// <summary>The value is an object: it can expand.</summary>
    public bool IsExpandable => Value?.ObjectId is not null;

    /// <summary>The object has properties the node has not loaded yet (a view shows a placeholder to expand).</summary>
    public bool HasUnloadedChildren => IsExpandable && !_loaded;

    /// <summary>The loaded properties.</summary>
    public ObservableCollection<RemoteObjectNode> Children { get; } = [];

    /// <summary>Expanding an object the first time asks the engine for its own properties.</summary>
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (Set(ref _expanded, value) && value && !_loaded && Value?.ObjectId is { } objectId)
            {
                _console.RequestProperties(this, objectId);
            }
        }
    }

    internal static RemoteObjectNode Error(ConsoleModel console, string text) => new(console, string.Empty, null, text) { IsError = true };

    internal void MarkLoaded()
    {
        _loaded = true;
        Notify(nameof(HasUnloadedChildren));
    }
}
