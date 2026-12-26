using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The window's performance (High Resolution Time, User Timing): the time origin and the marks and measures.</summary>
internal sealed class PerformanceData : EventTarget
{
    public long Origin { get; } = Stopwatch.GetTimestamp();

    public double TimeOrigin { get; } = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public List<PerformanceEntryData> Entries { get; } = [];

    public double Now() => Stopwatch.GetElapsedTime(Origin).TotalMilliseconds;
}

/// <summary>A PerformanceEntry: a mark or a measure of User Timing, with its detail.</summary>
internal sealed record PerformanceEntryData(string Name, string EntryType, double StartTime, double Duration, object Detail);

/// <summary>A PerformanceObserver: its callback, the entry types it observes and the entries not yet delivered.</summary>
internal sealed class PerformanceObserverData(JsFunction callback)
{
    public JsFunction Callback { get; } = callback;

    public HashSet<string> Types { get; } = new(StringComparer.Ordinal);

    public List<PerformanceEntryData> Buffer { get; } = [];

    public bool Queued { get; set; }
}

/// <summary>The PerformanceObserverEntryList a PerformanceObserver's callback gets.</summary>
internal sealed record PerformanceObserverEntryListData(IReadOnlyList<PerformanceEntryData> Entries);

/// <summary>A MutationObserver: the DOM's observer, the script callback, and the order it was created in.</summary>
internal sealed class MutationObserverData(JsFunction callback, long sequence)
{
    public JsFunction Callback { get; } = callback;

    public long Sequence { get; } = sequence;

    public Dom.MutationObserver Observer { get; set; } = null!;
}

/// <summary>An IntersectionObserver: the host's id, its root, margin and thresholds as script values.</summary>
internal sealed class IntersectionObserverData(Node? root, string rootMargin, double[] thresholds)
{
    public int Id { get; set; }

    public Node? Root { get; } = root;

    public string RootMargin { get; } = rootMargin;

    public double[] Thresholds { get; } = thresholds;
}

internal sealed record IntersectionEntryData(ScriptIntersectionEntry Entry);

/// <summary>A ResizeObserver: the host's id.</summary>
internal sealed class ResizeObserverData
{
    public int Id { get; set; }
}

internal sealed record ResizeEntryData(ScriptResizeEntry Entry);

internal sealed record ResizeSizeData(double InlineSize, double BlockSize);

/// <summary>
/// performance and the observers (#1475): User Timing on the realm's own time origin, PerformanceObserver, MutationObserver
/// over the DOM's <see cref="Dom.MutationObserver"/> (one microtask notifies all observers with records, in the order they
/// were created; DOM standard "notify mutation observers"), and IntersectionObserver and ResizeObserver, whose observations
/// the host keeps and computes in every rendering update (IScriptHost, #1245).
/// </summary>
internal sealed partial class DomBindings
{
    private static readonly string[] SupportedEntryTypes = ["mark", "measure"];

    private readonly PerformanceData _performance = new();
    private readonly List<PerformanceObserverData> _performanceObservers = [];
    private readonly List<MutationObserverData> _pendingMutationObservers = [];
    private long _mutationObserverSequence;
    private bool _mutationNotifyQueued;

    private IEnumerable<InterfaceDefinition> PerformanceInterfaces()
    {
        yield return new InterfaceDefinition("Performance", "EventTarget", 0, null,
        [
            new AttributeMember("timeOrigin", self => This<PerformanceData>(self).TimeOrigin),
            new OperationMember("now", 0, (self, _) => This<PerformanceData>(self).Now()),
            new OperationMember("mark", 1, (self, args) => Guard(() => Mark(This<PerformanceData>(self), args))),
            new OperationMember("measure", 1, (self, args) => Guard(() => Measure(This<PerformanceData>(self), args))),
            new OperationMember("getEntries", 0, (self, _) => EntryArray(This<PerformanceData>(self).Entries)),
            new OperationMember("getEntriesByType", 1, (self, args) =>
            {
                var type = WebIdl.DomString(WebIdl.Arg(args, 0));
                return EntryArray(This<PerformanceData>(self).Entries.Where(entry => entry.EntryType == type));
            }),
            new OperationMember("getEntriesByName", 1, (self, args) =>
            {
                var name = WebIdl.DomString(WebIdl.Arg(args, 0));
                var type = args.Length > 1 && args[1] is not Undefined ? WebIdl.DomString(args[1]) : null;
                return EntryArray(This<PerformanceData>(self).Entries.Where(entry => entry.Name == name && (type is null || entry.EntryType == type)));
            }),
            new OperationMember("clearMarks", 0, (self, args) => Clear(This<PerformanceData>(self), "mark", args)),
            new OperationMember("clearMeasures", 0, (self, args) => Clear(This<PerformanceData>(self), "measure", args)),
            new OperationMember("toJSON", 0, (self, _) =>
            {
                var json = new JsObject(Realm.ObjectPrototype);
                Operations.Set(json, "timeOrigin", This<PerformanceData>(self).TimeOrigin, true);
                return json;
            }),
        ]);
        yield return new InterfaceDefinition("PerformanceEntry", null, 0, null,
        [
            new AttributeMember("name", self => This<PerformanceEntryData>(self).Name),
            new AttributeMember("entryType", self => This<PerformanceEntryData>(self).EntryType),
            new AttributeMember("startTime", self => This<PerformanceEntryData>(self).StartTime),
            new AttributeMember("duration", self => This<PerformanceEntryData>(self).Duration),
            new OperationMember("toJSON", 0, (self, _) =>
            {
                var entry = This<PerformanceEntryData>(self);
                var json = new JsObject(Realm.ObjectPrototype);
                Operations.Set(json, "name", entry.Name, true);
                Operations.Set(json, "entryType", entry.EntryType, true);
                Operations.Set(json, "startTime", entry.StartTime, true);
                Operations.Set(json, "duration", entry.Duration, true);
                return json;
            }),
        ]);
        // A mark made with new PerformanceMark(name, options) is not in the buffer (User Timing 3, 4.1).
        yield return new InterfaceDefinition("PerformanceMark", "PerformanceEntry", 1, args =>
        {
            WebIdl.RequireConstruct(args, 1, "PerformanceMark");
            return MarkEntry(args, "PerformanceMark", "constructor");
        },
        [
            new AttributeMember("detail", self => This<PerformanceEntryData>(self).Detail),
        ]);
        yield return new InterfaceDefinition("PerformanceMeasure", "PerformanceEntry", 0, null,
        [
            new AttributeMember("detail", self => This<PerformanceEntryData>(self).Detail),
        ]);
        var observer = new InterfaceDefinition("PerformanceObserver", null, 1, args =>
        {
            WebIdl.RequireConstruct(args, 1, "PerformanceObserver");
            return new PerformanceObserverData(args[0] as JsFunction ?? throw Operations.TypeError(
                "Failed to construct 'PerformanceObserver': The callback provided as parameter 1 is not a function."));
        },
        [
            new OperationMember("observe", 0, (self, args) =>
            {
                var data = This<PerformanceObserverData>(self);
                var options = WebIdl.Dictionary(WebIdl.Arg(args, 0), "PerformanceObserver", "observe", "PerformanceObserverInit");
                var entryTypes = WebIdl.Member(options, "entryTypes");
                var type = WebIdl.Member(options, "type");
                if (entryTypes is Undefined == type is Undefined)
                {
                    throw Operations.TypeError("Failed to execute 'observe' on 'PerformanceObserver': An observe() call must include either entryTypes or type arguments.");
                }

                var types = type is Undefined ? Strings(entryTypes) : [WebIdl.DomString(type)];
                if (type is Undefined)
                {
                    data.Types.Clear();
                }

                data.Types.UnionWith(types.Where(SupportedEntryTypes.Contains));
                if (!_performanceObservers.Contains(data))
                {
                    _performanceObservers.Add(data);
                }

                if (type is not Undefined && WebIdl.Boolean(WebIdl.Member(options, "buffered")))
                {
                    foreach (var entry in _performance.Entries.Where(entry => data.Types.Contains(entry.EntryType)))
                    {
                        QueuePerformanceEntry(data, entry);
                    }
                }

                return Undefined.Value;
            }),
            new OperationMember("disconnect", 0, (self, _) =>
            {
                var data = This<PerformanceObserverData>(self);
                _performanceObservers.Remove(data);
                data.Buffer.Clear();
                return Undefined.Value;
            }),
            new OperationMember("takeRecords", 0, (self, _) =>
            {
                var data = This<PerformanceObserverData>(self);
                var records = EntryArray(data.Buffer);
                data.Buffer.Clear();
                return records;
            }),
        ]);
        yield return observer;
        yield return new InterfaceDefinition("PerformanceObserverEntryList", null, 0, null,
        [
            new OperationMember("getEntries", 0, (self, _) => EntryArray(This<PerformanceObserverEntryListData>(self).Entries)),
            new OperationMember("getEntriesByType", 1, (self, args) =>
            {
                var type = WebIdl.DomString(WebIdl.Arg(args, 0));
                return EntryArray(This<PerformanceObserverEntryListData>(self).Entries.Where(entry => entry.EntryType == type));
            }),
            new OperationMember("getEntriesByName", 1, (self, args) =>
            {
                var name = WebIdl.DomString(WebIdl.Arg(args, 0));
                return EntryArray(This<PerformanceObserverEntryListData>(self).Entries.Where(entry => entry.Name == name));
            }),
        ]);
    }

    private JsArray EntryArray(IEnumerable<PerformanceEntryData> entries)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.AddRange(entries.OrderBy(entry => entry.StartTime).Select(Wrap));
        return array;
    }

    private List<string> Strings(object value)
    {
        var list = new List<string>();
        if (value is JsObject sequence)
        {
            var length = Operations.ToUint32(Operations.ToNumber(Operations.Get(sequence, "length")));
            for (var i = 0u; i < length; i++)
            {
                list.Add(WebIdl.DomString(Operations.Get(sequence, i.ToString(CultureInfo.InvariantCulture))));
            }
        }

        return list;
    }

    private PerformanceEntryData MarkEntry(object[] args, string interfaceName, string operation)
    {
        var name = WebIdl.DomString(args[0]);
        var options = WebIdl.Dictionary(WebIdl.Arg(args, 1), interfaceName, operation, "PerformanceMarkOptions");
        var startTime = WebIdl.Member(options, "startTime") is Undefined ? _performance.Now() : Operations.ToNumber(WebIdl.Member(options, "startTime"));
        if (startTime < 0)
        {
            throw Operations.TypeError($"Failed to execute '{operation}' on '{interfaceName}': '{name}' cannot have a negative start time.");
        }

        var detail = WebIdl.Member(options, "detail");
        return new PerformanceEntryData(name, "mark", startTime, 0, detail is Undefined ? null! : CloneDetail(detail));
    }

    /// <summary>The detail of a mark or measure: a structured clone of the value (User Timing 3), here through JSON as history states.</summary>
    private object CloneDetail(object detail) => detail is null ? null! : SerializeState(detail) is { } text ? Realm.JsonParse(text) : null!;

    private object Mark(PerformanceData performance, object[] args)
    {
        WebIdl.Require(args, 1, "Performance", "mark");
        var entry = MarkEntry(args, "Performance", "mark");
        AddEntry(performance, entry);
        return Wrap(entry);
    }

    private object Measure(PerformanceData performance, object[] args)
    {
        WebIdl.Require(args, 1, "Performance", "measure");
        var name = WebIdl.DomString(args[0]);
        var startOrOptions = WebIdl.Arg(args, 1);
        double start = 0, end = performance.Now();
        object detail = null!;
        if (startOrOptions is JsObject options)
        {
            var startMember = Operations.Get(options, "start");
            var endMember = Operations.Get(options, "end");
            var duration = Operations.Get(options, "duration");
            detail = Operations.Get(options, "detail") is Undefined ? null! : CloneDetail(Operations.Get(options, "detail"));
            if (startMember is not Undefined)
            {
                start = TimeOf(performance, startMember);
            }

            if (endMember is not Undefined)
            {
                end = TimeOf(performance, endMember);
            }

            if (duration is not Undefined)
            {
                if (startMember is not Undefined)
                {
                    end = start + Operations.ToNumber(duration);
                }
                else
                {
                    start = end - Operations.ToNumber(duration);
                }
            }
        }
        else
        {
            if (startOrOptions is not Undefined)
            {
                start = TimeOf(performance, startOrOptions);
            }

            if (args.Length > 2 && args[2] is not Undefined)
            {
                end = TimeOf(performance, args[2]);
            }
        }

        var entry = new PerformanceEntryData(name, "measure", start, end - start, detail);
        AddEntry(performance, entry);
        return Wrap(entry);
    }

    /// <summary>A mark's name (its latest mark) or a time in ms; an unknown mark is the SyntaxError DOMException.</summary>
    private double TimeOf(PerformanceData performance, object value)
    {
        if (value is string name)
        {
            return performance.Entries.LastOrDefault(entry => entry.EntryType == "mark" && entry.Name == name)?.StartTime
                ?? throw DomError("SyntaxError", $"Failed to execute 'measure' on 'Performance': The mark '{name}' does not exist.");
        }

        return Operations.ToNumber(value);
    }

    private object Clear(PerformanceData performance, string type, object[] args)
    {
        var name = args.Length > 0 && args[0] is not Undefined ? WebIdl.DomString(args[0]) : null;
        performance.Entries.RemoveAll(entry => entry.EntryType == type && (name is null || entry.Name == name));
        return Undefined.Value;
    }

    private void AddEntry(PerformanceData performance, PerformanceEntryData entry)
    {
        performance.Entries.Add(entry);
        foreach (var observer in _performanceObservers.Where(observer => observer.Types.Contains(entry.EntryType)))
        {
            QueuePerformanceEntry(observer, entry);
        }
    }

    /// <summary>Buffers an entry for an observer and queues its delivery as a task, once per batch (Performance Timeline 2).</summary>
    private void QueuePerformanceEntry(PerformanceObserverData observer, PerformanceEntryData entry)
    {
        observer.Buffer.Add(entry);
        if (observer.Queued)
        {
            return;
        }

        observer.Queued = true;
        Host.SetTimer(Realm.CallbackOf(_ =>
        {
            observer.Queued = false;
            if (observer.Buffer.Count == 0)
            {
                return Undefined.Value;
            }

            var list = new PerformanceObserverEntryListData([.. observer.Buffer]);
            observer.Buffer.Clear();
            var wrapper = Wrap(observer);
            return observer.Callback.Call(wrapper, [Wrap(list), wrapper]);
        }), 0, repeat: false);
    }

    private IEnumerable<InterfaceDefinition> ObserverInterfaces()
    {
        yield return new InterfaceDefinition("MutationObserver", null, 1, args =>
        {
            WebIdl.RequireConstruct(args, 1, "MutationObserver");
            var data = new MutationObserverData(args[0] as JsFunction ?? throw Operations.TypeError(
                "Failed to construct 'MutationObserver': parameter 1 is not of type 'Function'."), ++_mutationObserverSequence);
            data.Observer = new Dom.MutationObserver(_ => MutationNotifyNeeded(data));
            return data;
        },
        [
            new OperationMember("observe", 1, (self, args) => Guard(() =>
            {
                var data = This<MutationObserverData>(self);
                WebIdl.Require(args, 1, "MutationObserver", "observe");
                var target = NodeArgument(args[0], "MutationObserver", "observe");
                data.Observer.Observe(target, MutationOptions(WebIdl.Dictionary(WebIdl.Arg(args, 1), "MutationObserver", "observe", "MutationObserverInit")));
                return Undefined.Value;
            })),
            new OperationMember("disconnect", 0, (self, _) =>
            {
                This<MutationObserverData>(self).Observer.Disconnect();
                return Undefined.Value;
            }),
            new OperationMember("takeRecords", 0, (self, _) => RecordArray(This<MutationObserverData>(self).Observer.TakeRecords())),
        ]);
        yield return new InterfaceDefinition("MutationRecord", null, 0, null,
        [
            new AttributeMember("type", self => This<MutationRecord>(self).Type),
            new AttributeMember("target", self => Wrap(This<MutationRecord>(self).Target)),
            new AttributeMember("addedNodes", self => NodeArray(This<MutationRecord>(self).AddedNodes)),
            new AttributeMember("removedNodes", self => NodeArray(This<MutationRecord>(self).RemovedNodes)),
            new AttributeMember("previousSibling", self => Wrap(This<MutationRecord>(self).PreviousSibling)),
            new AttributeMember("nextSibling", self => Wrap(This<MutationRecord>(self).NextSibling)),
            new AttributeMember("attributeName", self => This<MutationRecord>(self).AttributeName ?? null!),
            new AttributeMember("attributeNamespace", self => This<MutationRecord>(self).AttributeNamespace ?? null!),
            new AttributeMember("oldValue", self => This<MutationRecord>(self).OldValue ?? null!),
        ]);
        yield return new InterfaceDefinition("IntersectionObserver", null, 1, CreateIntersectionObserver,
        [
            new AttributeMember("root", self => Wrap(This<IntersectionObserverData>(self).Root)),
            new AttributeMember("rootMargin", self => This<IntersectionObserverData>(self).RootMargin),
            new AttributeMember("thresholds", self =>
            {
                var array = new JsArray(Realm.ArrayPrototype);
                array.Items.AddRange(This<IntersectionObserverData>(self).Thresholds.Cast<object>());
                return array;
            }),
            new OperationMember("observe", 1, (self, args) =>
            {
                var data = This<IntersectionObserverData>(self);
                WebIdl.Require(args, 1, "IntersectionObserver", "observe");
                Host.ObserveIntersection(data.Id, ElementArgument(args[0], "IntersectionObserver", "observe"));
                return Undefined.Value;
            }),
            new OperationMember("unobserve", 1, (self, args) =>
            {
                var data = This<IntersectionObserverData>(self);
                WebIdl.Require(args, 1, "IntersectionObserver", "unobserve");
                Host.UnobserveIntersection(data.Id, ElementArgument(args[0], "IntersectionObserver", "unobserve"));
                return Undefined.Value;
            }),
            new OperationMember("disconnect", 0, (self, _) =>
            {
                Host.DisconnectIntersectionObserver(This<IntersectionObserverData>(self).Id);
                return Undefined.Value;
            }),
            new OperationMember("takeRecords", 0, (self, _) => IntersectionArray(Host.TakeIntersectionRecords(This<IntersectionObserverData>(self).Id))),
        ]);
        yield return new InterfaceDefinition("IntersectionObserverEntry", null, 0, null,
        [
            new AttributeMember("target", self => Wrap(This<IntersectionEntryData>(self).Entry.Target)),
            new AttributeMember("time", self => This<IntersectionEntryData>(self).Entry.Time),
            new AttributeMember("rootBounds", self => This<IntersectionEntryData>(self).Entry.RootBounds is { } bounds ? Rect(bounds, readOnly: true) : null!),
            new AttributeMember("boundingClientRect", self => Rect(This<IntersectionEntryData>(self).Entry.BoundingClientRect, readOnly: true)),
            new AttributeMember("intersectionRect", self => Rect(This<IntersectionEntryData>(self).Entry.IntersectionRect, readOnly: true)),
            new AttributeMember("isIntersecting", self => This<IntersectionEntryData>(self).Entry.IsIntersecting),
            new AttributeMember("intersectionRatio", self => This<IntersectionEntryData>(self).Entry.IntersectionRatio),
        ]);
        yield return new InterfaceDefinition("ResizeObserver", null, 1, args =>
        {
            WebIdl.RequireConstruct(args, 1, "ResizeObserver");
            var callback = args[0] as JsFunction ?? throw Operations.TypeError(
                "Failed to construct 'ResizeObserver': The callback provided as parameter 1 is not a function.");
            var data = new ResizeObserverData();
            data.Id = Host.CreateResizeObserver(Realm.CallbackOf(arguments =>
            {
                var entries = new JsArray(Realm.ArrayPrototype);
                if (arguments.Count > 0 && arguments[0] is IEnumerable<ScriptResizeEntry> list)
                {
                    entries.Items.AddRange(list.Select(entry => Wrap(new ResizeEntryData(entry))));
                }

                var wrapper = Wrap(data);
                return callback.Call(wrapper, [entries, wrapper]);
            }));
            return data;
        },
        [
            new OperationMember("observe", 1, (self, args) =>
            {
                var data = This<ResizeObserverData>(self);
                WebIdl.Require(args, 1, "ResizeObserver", "observe");
                var options = WebIdl.Dictionary(WebIdl.Arg(args, 1), "ResizeObserver", "observe", "ResizeObserverOptions");
                var box = WebIdl.Member(options, "box") is Undefined ? "content-box" : WebIdl.DomString(WebIdl.Member(options, "box"));
                Host.ObserveResize(data.Id, ElementArgument(args[0], "ResizeObserver", "observe"), box switch
                {
                    "content-box" => ScriptResizeBox.ContentBox,
                    "border-box" => ScriptResizeBox.BorderBox,
                    "device-pixel-content-box" => ScriptResizeBox.DevicePixelContentBox,
                    _ => throw Operations.TypeError(
                        $"Failed to execute 'observe' on 'ResizeObserver': Failed to read the 'box' property from 'ResizeObserverOptions': The provided value '{box}' is not a valid enum value of type ResizeObserverBoxOptions."),
                });
                return Undefined.Value;
            }),
            new OperationMember("unobserve", 1, (self, args) =>
            {
                var data = This<ResizeObserverData>(self);
                WebIdl.Require(args, 1, "ResizeObserver", "unobserve");
                Host.UnobserveResize(data.Id, ElementArgument(args[0], "ResizeObserver", "unobserve"));
                return Undefined.Value;
            }),
            new OperationMember("disconnect", 0, (self, _) =>
            {
                Host.DisconnectResizeObserver(This<ResizeObserverData>(self).Id);
                return Undefined.Value;
            }),
        ]);
        yield return new InterfaceDefinition("ResizeObserverEntry", null, 0, null,
        [
            new AttributeMember("target", self => Wrap(This<ResizeEntryData>(self).Entry.Target)),
            new AttributeMember("contentRect", self => Rect(This<ResizeEntryData>(self).Entry.ContentRect, readOnly: true)),
            new AttributeMember("borderBoxSize", self => SizeArray(This<ResizeEntryData>(self).Entry.BorderBoxSize)),
            new AttributeMember("contentBoxSize", self => SizeArray(This<ResizeEntryData>(self).Entry.ContentBoxSize)),
            new AttributeMember("devicePixelContentBoxSize", self => SizeArray(This<ResizeEntryData>(self).Entry.DevicePixelContentBoxSize)),
        ]);
        yield return new InterfaceDefinition("ResizeObserverSize", null, 0, null,
        [
            new AttributeMember("inlineSize", self => This<ResizeSizeData>(self).InlineSize),
            new AttributeMember("blockSize", self => This<ResizeSizeData>(self).BlockSize),
        ]);
    }

    private JsArray SizeArray(Size size)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.Add(Wrap(new ResizeSizeData(size.Width, size.Height)));
        return array;
    }

    private Node NodeArgument(object value, string interfaceName, string operation) =>
        value is HostObject { Target: Node node } wrapper && wrapper.Bindings == this
            ? node
            : throw Operations.TypeError($"Failed to execute '{operation}' on '{interfaceName}': parameter 1 is not of type 'Node'.");

    private Element ElementArgument(object value, string interfaceName, string operation) =>
        value is HostObject { Target: Element element } wrapper && wrapper.Bindings == this
            ? element
            : throw Operations.TypeError($"Failed to execute '{operation}' on '{interfaceName}': parameter 1 is not of type 'Element'.");

    /// <summary>A node list of a record as an array (NodeList itself comes with the DOM core's ticket).</summary>
    private JsArray NodeArray(IReadOnlyList<Node> nodes)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.AddRange(nodes.Select(Wrap));
        return array;
    }

    private JsArray RecordArray(IReadOnlyList<MutationRecord> records)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.AddRange(records.Select(Wrap));
        return array;
    }

    /// <summary>The options of observe() with the DOM standard's defaults and checks (DOM 4.3.1, steps 1 to 6).</summary>
    private static MutationObserverOptions MutationOptions(JsObject? init)
    {
        const string Prefix = "Failed to execute 'observe' on 'MutationObserver': ";
        var attributesMember = WebIdl.Member(init, "attributes");
        var characterDataMember = WebIdl.Member(init, "characterData");
        var attributeOldValueMember = WebIdl.Member(init, "attributeOldValue");
        var characterDataOldValueMember = WebIdl.Member(init, "characterDataOldValue");
        var filterMember = WebIdl.Member(init, "attributeFilter");
        var childList = WebIdl.Boolean(WebIdl.Member(init, "childList"));
        var subtree = WebIdl.Boolean(WebIdl.Member(init, "subtree"));
        var attributeOldValue = WebIdl.Boolean(attributeOldValueMember);
        var characterDataOldValue = WebIdl.Boolean(characterDataOldValueMember);
        List<string>? filter = null;
        if (filterMember is not Undefined)
        {
            if (filterMember is not JsObject sequence)
            {
                throw Operations.TypeError(Prefix + "The provided value cannot be converted to a sequence.");
            }

            filter = [];
            var length = Operations.ToUint32(Operations.ToNumber(Operations.Get(sequence, "length")));
            for (var i = 0u; i < length; i++)
            {
                filter.Add(WebIdl.DomString(Operations.Get(sequence, i.ToString(CultureInfo.InvariantCulture))));
            }
        }

        var attributes = attributesMember is Undefined ? attributeOldValueMember is not Undefined || filter is not null : WebIdl.Boolean(attributesMember);
        var characterData = characterDataMember is Undefined ? characterDataOldValueMember is not Undefined : WebIdl.Boolean(characterDataMember);
        if (!childList && !attributes && !characterData)
        {
            throw Operations.TypeError(Prefix + "The options object must set at least one of 'attributes', 'characterData', or 'childList' to true.");
        }

        if (attributeOldValue && !attributes)
        {
            throw Operations.TypeError(Prefix + "The options object may only set 'attributeOldValue' to true when 'attributes' is true or not present.");
        }

        if (filter is not null && !attributes)
        {
            throw Operations.TypeError(Prefix + "The options object may only set 'attributeFilter' when 'attributes' is true or not present.");
        }

        if (characterDataOldValue && !characterData)
        {
            throw Operations.TypeError(Prefix + "The options object may only set 'characterDataOldValue' to true when 'characterData' is true or not present.");
        }

        return new MutationObserverOptions(childList, attributes, characterData, subtree, attributeOldValue, characterDataOldValue, filter);
    }

    /// <summary>Queues the realm's one "notify mutation observers" microtask, if none is queued yet.</summary>
    private void MutationNotifyNeeded(MutationObserverData data)
    {
        if (!_pendingMutationObservers.Contains(data))
        {
            _pendingMutationObservers.Add(data);
        }

        if (_mutationNotifyQueued)
        {
            return;
        }

        _mutationNotifyQueued = true;
        Host.QueueMicrotask(Realm.CallbackOf(_ =>
        {
            _mutationNotifyQueued = false;
            var observers = _pendingMutationObservers.OrderBy(observer => observer.Sequence).ToList();
            _pendingMutationObservers.Clear();
            foreach (var observer in observers)
            {
                var records = observer.Observer.TakeRecordsForNotify();
                if (records.Count == 0)
                {
                    continue;
                }

                var wrapper = Wrap(observer);
                var array = RecordArray(records);
                Realm.RunCallback(() => observer.Callback.Call(wrapper, [array, wrapper]));
            }

            return Undefined.Value;
        }));
    }

    private object CreateIntersectionObserver(object[] args)
    {
        const string Prefix = "Failed to construct 'IntersectionObserver': ";
        WebIdl.RequireConstruct(args, 1, "IntersectionObserver");
        var callback = args[0] as JsFunction ?? throw Operations.TypeError(Prefix + "The callback provided as parameter 1 is not a function.");
        var options = WebIdl.Dictionary(WebIdl.Arg(args, 1), "IntersectionObserver", "constructor", "IntersectionObserverInit");
        var rootMember = WebIdl.Member(options, "root");
        Node? root = rootMember switch
        {
            Undefined or null => null,
            HostObject { Target: Element or Dom.Document } wrapper when wrapper.Bindings == this => (Node)wrapper.Target,
            _ => throw Operations.TypeError(Prefix +
                "Failed to read the 'root' property from 'IntersectionObserverInit': The provided value is not of type '(Document or Element)'."),
        };
        var margin = ParseMargin(WebIdl.Member(options, "rootMargin") is Undefined ? "0px" : WebIdl.DomString(WebIdl.Member(options, "rootMargin")));
        var thresholdMember = WebIdl.Member(options, "threshold");
        var thresholds = thresholdMember switch
        {
            Undefined => [0.0],
            JsObject sequence => ThresholdList(sequence),
            _ => [Operations.ToNumber(thresholdMember)],
        };
        if (thresholds.Count == 0)
        {
            thresholds.Add(0);
        }

        if (thresholds.Any(value => !(value >= 0 && value <= 1)))
        {
            throw Operations.RangeError(Prefix + "Threshold values must be numbers between 0 and 1");
        }

        thresholds.Sort();
        var text = string.Join(" ", margin.Select(length => length.Value.ToString(CultureInfo.InvariantCulture) + (length.Percent ? "%" : "px")));
        var data = new IntersectionObserverData(root, text, [.. thresholds]);
        data.Id = Host.CreateIntersectionObserver(new ScriptIntersectionOptions(root, margin, [.. thresholds]), Realm.CallbackOf(arguments =>
        {
            var entries = IntersectionArray(arguments.Count > 0 && arguments[0] is IReadOnlyList<ScriptIntersectionEntry> list ? list : []);
            var wrapper = Wrap(data);
            return callback.Call(wrapper, [entries, wrapper]);
        }));
        return data;
    }

    private List<double> ThresholdList(JsObject sequence)
    {
        var list = new List<double>();
        var length = Operations.ToUint32(Operations.ToNumber(Operations.Get(sequence, "length")));
        for (var i = 0u; i < length; i++)
        {
            list.Add(Operations.ToNumber(Operations.Get(sequence, i.ToString(CultureInfo.InvariantCulture))));
        }

        return list;
    }

    private JsArray IntersectionArray(IReadOnlyList<ScriptIntersectionEntry> entries)
    {
        var array = new JsArray(Realm.ArrayPrototype);
        array.Items.AddRange(entries.Select(entry => Wrap(new IntersectionEntryData(entry))));
        return array;
    }

    /// <summary>rootMargin (Intersection Observer 3.2): one to four lengths in px or %, as the CSS margin shorthand.</summary>
    private ScriptMarginLength[] ParseMargin(string text)
    {
        var parts = text.Split((char[])[' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 4)
        {
            throw DomError("SyntaxError", "Failed to construct 'IntersectionObserver': Extra text found at the end of rootMargin.");
        }

        var values = (parts.Length == 0 ? ["0px"] : parts).Select(part =>
        {
            if (part == "0")
            {
                return new ScriptMarginLength(0, false);
            }

            var match = Regex.Match(part, @"^(-?(?:\d+\.?\d*|\.\d+))(px|%)$", RegexOptions.CultureInvariant);
            return match.Success
                ? new ScriptMarginLength(double.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture), match.Groups[2].Value == "%")
                : throw DomError("SyntaxError", "Failed to construct 'IntersectionObserver': rootMargin must be specified in pixels or percent.");
        }).ToArray();
        var top = values[0];
        var right = values.Length > 1 ? values[1] : top;
        var bottom = values.Length > 2 ? values[2] : top;
        var left = values.Length > 3 ? values[3] : right;
        return [top, right, bottom, left];
    }
}
