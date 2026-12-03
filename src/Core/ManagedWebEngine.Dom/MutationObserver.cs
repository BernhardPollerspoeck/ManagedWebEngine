namespace ManagedWebEngine.Dom;

/// <summary>
/// The options of <see cref="MutationObserver.Observe"/> after the defaults of the DOM standard's <c>observe()</c> are
/// applied (the bindings resolve omitted members and reject invalid combinations). A null <see cref="AttributeFilter"/>
/// means every attribute.
/// </summary>
public sealed record MutationObserverOptions(
    bool ChildList,
    bool Attributes,
    bool CharacterData,
    bool Subtree,
    bool AttributeOldValue,
    bool CharacterDataOldValue,
    IReadOnlyList<string>? AttributeFilter);

/// <summary>One mutation record (DOM standard, MutationRecord). <see cref="Type"/> is childList, attributes or characterData.</summary>
public sealed class MutationRecord
{
    internal MutationRecord(string type, Node target)
    {
        Type = type;
        Target = target;
    }

    public string Type { get; }

    public Node Target { get; }

    public IReadOnlyList<Node> AddedNodes { get; internal init; } = [];

    public IReadOnlyList<Node> RemovedNodes { get; internal init; } = [];

    public Node? PreviousSibling { get; internal init; }

    public Node? NextSibling { get; internal init; }

    public string? AttributeName { get; internal init; }

    public string? AttributeNamespace { get; internal init; }

    public string? OldValue { get; internal init; }
}

/// <summary>
/// The engine side of a mutation observer (DOM standard, section 4.3): its registrations on nodes, the transient ones
/// on removed nodes, and its record queue. The DOM queues the records at its mutation points, next to the notification of
/// <see cref="IDomMutationListener"/>; delivery (the "notify mutation observers" microtask) is the bindings' part:
/// <paramref name="notifyNeeded"/> is called when the observer needs a notify step, the first time a record or a transient
/// registration arrives after the last <see cref="TakeRecordsForNotify"/>. Single-threaded like the DOM.
/// </summary>
public sealed class MutationObserver(Action<MutationObserver> notifyNeeded)
{
    private readonly List<Node> _nodes = [];
    private List<MutationRecord> _records = [];
    private bool _notifyPending;

    /// <summary>True while records are queued.</summary>
    public bool HasRecords => _records.Count > 0;

    /// <summary>The DOM standard's <c>observe()</c> with validated options: a second call for the same target replaces its options.</summary>
    public void Observe(Node target, MutationObserverOptions options)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(options);
        if (target.RegisteredObservers is { } registrations)
        {
            foreach (var registration in registrations)
            {
                if (registration.Observer == this && registration.Source is null)
                {
                    RemoveTransientRegistrations(registration);
                    registration.Options = options;
                    return;
                }
            }
        }

        target.AddRegisteredObserver(new MutationObserverRegistration(this, options, null));
        if (!_nodes.Contains(target))
        {
            _nodes.Add(target);
        }
    }

    /// <summary>The DOM standard's <c>disconnect()</c>: all registrations go, the queued records are dropped.</summary>
    public void Disconnect()
    {
        foreach (var node in _nodes)
        {
            node.RemoveRegisteredObservers(registration => registration.Observer == this);
        }

        _nodes.Clear();
        _records.Clear();
    }

    /// <summary>The DOM standard's <c>takeRecords()</c>: the queued records, and an empty queue.</summary>
    public IReadOnlyList<MutationRecord> TakeRecords()
    {
        if (_records.Count == 0)
        {
            return [];
        }

        var records = _records;
        _records = [];
        return records;
    }

    /// <summary>
    /// This observer's part of the "notify mutation observers" step: removes its transient registrations and takes its
    /// records (empty if there are none; then the callback is not called). The next record calls notifyNeeded again.
    /// </summary>
    public IReadOnlyList<MutationRecord> TakeRecordsForNotify()
    {
        _notifyPending = false;
        RemoveTransientRegistrations(null);
        return TakeRecords();
    }

    internal void Enqueue(MutationRecord record)
    {
        _records.Add(record);
        RequestNotify();
    }

    /// <summary>A transient registration on a removed node (DOM standard, "remove", the subtree observers of its ancestors).</summary>
    internal void AddTransient(Node node, MutationObserverRegistration source)
    {
        node.AddRegisteredObserver(new MutationObserverRegistration(this, source.Options, source));
        if (!_nodes.Contains(node))
        {
            _nodes.Add(node);
        }

        RequestNotify();
    }

    private void RequestNotify()
    {
        if (!_notifyPending)
        {
            _notifyPending = true;
            notifyNeeded(this);
        }
    }

    // Removes this observer's transient registrations (all of them, or those of one source registration); nodes without
    // a registration of this observer leave its node list.
    private void RemoveTransientRegistrations(MutationObserverRegistration? source)
    {
        for (var i = _nodes.Count - 1; i >= 0; i--)
        {
            var node = _nodes[i];
            node.RemoveRegisteredObservers(registration =>
                registration.Observer == this && registration.Source is not null && (source is null || registration.Source == source));
            if (!node.HasRegistrationOf(this))
            {
                _nodes.RemoveAt(i);
            }
        }
    }
}

/// <summary>A registered observer of a node: the observer, its options, and for a transient one the registration it came from.</summary>
internal sealed class MutationObserverRegistration(MutationObserver observer, MutationObserverOptions options, MutationObserverRegistration? source)
{
    public MutationObserver Observer { get; } = observer;

    public MutationObserverOptions Options { get; set; } = options;

    public MutationObserverRegistration? Source { get; } = source;
}

/// <summary>
/// The DOM standard's "queue a mutation record" and the transient registrations of "remove". The mutation points call
/// these only while their document has registered observers (<see cref="Document.HasMutationObservers"/>), so a page
/// without observers pays one field check per mutation.
/// </summary>
internal static class MutationRecords
{
    public static void QueueChildList(Node target, IReadOnlyList<Node> added, IReadOnlyList<Node> removed, Node? previous, Node? next) =>
        Queue(new MutationRecord("childList", target)
        {
            AddedNodes = added,
            RemovedNodes = removed,
            PreviousSibling = previous,
            NextSibling = next,
        }, null);

    public static void QueueAttribute(Element target, string? namespaceUri, string localName, string? oldValue) =>
        Queue(new MutationRecord("attributes", target) { AttributeName = localName, AttributeNamespace = namespaceUri }, oldValue);

    public static void QueueCharacterData(CharacterData target, string oldValue) =>
        Queue(new MutationRecord("characterData", target), oldValue);

    /// <summary>Gives <paramref name="removed"/> a transient registration for every subtree observer of <paramref name="parent"/> and its ancestors.</summary>
    public static void AddTransientRegistrations(Node parent, Node removed)
    {
        for (Node? ancestor = parent; ancestor is not null; ancestor = ancestor.ParentNode)
        {
            if (ancestor.RegisteredObservers is not { } registrations)
            {
                continue;
            }

            foreach (var registration in registrations.ToArray())
            {
                if (registration.Options.Subtree)
                {
                    registration.Observer.AddTransient(removed, registration);
                }
            }
        }
    }

    // The record without its old value goes to every interested observer; the old value only to those that asked for it.
    private static void Queue(MutationRecord record, string? oldValue)
    {
        List<(MutationObserver Observer, bool WithOldValue)>? interested = null;
        for (Node? node = record.Target; node is not null; node = node.ParentNode)
        {
            if (node.RegisteredObservers is not { } registrations)
            {
                continue;
            }

            foreach (var registration in registrations)
            {
                var options = registration.Options;
                if ((node != record.Target && !options.Subtree) || !Wants(options, record))
                {
                    continue;
                }

                var withOldValue = record.Type switch
                {
                    "attributes" => options.AttributeOldValue,
                    "characterData" => options.CharacterDataOldValue,
                    _ => false,
                };
                interested ??= [];
                var index = interested.FindIndex(entry => entry.Observer == registration.Observer);
                if (index < 0)
                {
                    interested.Add((registration.Observer, withOldValue));
                }
                else if (withOldValue)
                {
                    interested[index] = (registration.Observer, true);
                }
            }
        }

        if (interested is null)
        {
            return;
        }

        foreach (var (observer, withOldValue) in interested)
        {
            observer.Enqueue(withOldValue && oldValue is not null
                ? new MutationRecord(record.Type, record.Target)
                {
                    AddedNodes = record.AddedNodes,
                    RemovedNodes = record.RemovedNodes,
                    PreviousSibling = record.PreviousSibling,
                    NextSibling = record.NextSibling,
                    AttributeName = record.AttributeName,
                    AttributeNamespace = record.AttributeNamespace,
                    OldValue = oldValue,
                }
                : record);
        }
    }

    private static bool Wants(MutationObserverOptions options, MutationRecord record) => record.Type switch
    {
        "attributes" => options.Attributes
                        && (options.AttributeFilter is null
                            || (record.AttributeNamespace is null && options.AttributeFilter.Contains(record.AttributeName!))),
        "characterData" => options.CharacterData,
        _ => options.ChildList,
    };
}
