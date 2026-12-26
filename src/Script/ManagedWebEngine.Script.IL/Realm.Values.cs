using System.Globalization;
using System.Numerics;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;
using ManagedWebEngine.Script.IL.Bindings;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Values for tools (CDP's Runtime domain, contracts.md 9.102): evaluation and function calls that return a value, the handles
/// of remote objects (by object group) and their properties. A handle is "realm.number"; the realm number is unique in the
/// process, so a handle of a disposed realm never names an object of a later one. As Jint's realm.
/// </summary>
internal sealed partial class Realm
{
    private static int s_lastRealm;
    private readonly int _realmNumber = Interlocked.Increment(ref s_lastRealm);
    private readonly Dictionary<string, (object Value, string? Group)> _handles = new(StringComparer.Ordinal);
    private readonly List<TaskCompletionSource<ScriptEvaluation>> _pendingPromises = [];
    private long _lastHandle;

    public Task<ScriptEvaluation> EvaluateValue(string expression, ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);

        // Runtime.evaluate is a global (indirect) eval, without the page's CSP check: var declarations land on the global object, the completion value returns.
        return RunForTool(options, () => ToolEval(expression));
    }

    public Task<ScriptEvaluation> CallFunction(string functionDeclaration, ScriptArgument thisValue, IReadOnlyList<ScriptArgument> arguments,
        ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(functionDeclaration);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(_disposed, this);
        return RunForTool(options, () =>
        {
            if (ToolEval($"(\n{functionDeclaration}\n)") is not JsFunction function)
            {
                throw Operations.TypeError("Given expression does not evaluate to a function");
            }

            var self = FromArgument(thisValue);
            var values = arguments.Select(FromArgument).ToArray();
            return function.Call(self, values);
        });
    }

    public IReadOnlyList<ScriptProperty>? GetProperties(string objectId, bool ownProperties, string? objectGroup)
    {
        if (!_handles.TryGetValue(objectId, out var handle) || handle.Value is not JsObject target)
        {
            return null;
        }

        // The keys and slots are read as a job of the realm (a proxy's traps are page code), and each getter in a job of its own,
        // each under fresh limits as Jint's realm does; whatever a getter throws or a limit it hits is the property's value.
        var group = objectGroup ?? handle.Group;
        var slots = new List<(string Key, PropertySlot Slot, bool Own)>();
        var keysError = Execute(_options.DocumentUrl, () =>
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var own = true;
            for (var current = target; current is not null; current = ownProperties ? null : current.Prototype, own = false)
            {
                foreach (var key in current.OwnKeys().ToList())
                {
                    if (seen.Add(key) && current.GetOwn(key) is { } slot)
                    {
                        slots.Add((key, slot, own));
                    }
                }
            }

            return Undefined.Value;
        }, out _, out _);
        if (keysError is not null)
        {
            return [];
        }

        var properties = new List<ScriptProperty>();
        foreach (var (key, slot, own) in slots)
        {
            var value = slot.Value;
            if (slot.IsAccessor)
            {
                var error = Execute(_options.DocumentUrl, () => Operations.Get(target, key), out var read, out var thrown);
                value = error is null ? read! : thrown ?? error.Message;
            }

            properties.Add(new ScriptProperty(key, Describe(value, false, group), own, (slot.Flags & PropertyFlags.Enumerable) != 0,
                (slot.Flags & PropertyFlags.Configurable) != 0, (slot.Flags & PropertyFlags.Writable) != 0));
        }

        return properties;
    }

    public void ReleaseObject(string objectId) => _handles.Remove(objectId);

    public void ReleaseObjectGroup(string objectGroup)
    {
        foreach (var id in _handles.Where(h => h.Value.Group == objectGroup).Select(h => h.Key).ToList())
        {
            _handles.Remove(id);
        }
    }

    /// <summary>Fails the evaluations that still wait for a promise: the realm (its document) is gone.</summary>
    private void FailPendingPromises()
    {
        var pending = _pendingPromises.ToList();
        _pendingPromises.Clear();
        var error = new ScriptError(ScriptErrorKind.Runtime, "Execution context was destroyed.", null, _options.DocumentUrl, 0, 0);
        pending.ForEach(p => p.TrySetResult(new ScriptEvaluation(null, error)));
    }

    private Task<ScriptEvaluation> RunForTool(ScriptValueOptions options, Func<object> evaluate)
    {
        var error = Execute(_options.DocumentUrl, evaluate, out var value, out var thrown);
        if (error is not null)
        {
            return Task.FromResult(new ScriptEvaluation(null, error, thrown is null ? null : Describe(thrown, false, options.ObjectGroup)));
        }

        if (!options.AwaitPromise || value is not JsPromise promise)
        {
            return Task.FromResult(new ScriptEvaluation(Describe(value!, options.ReturnByValue, options.ObjectGroup)));
        }

        // The reactions run as promise jobs, which the host runs as microtasks: the task completes when the promise settles.
        var settled = new TaskCompletionSource<ScriptEvaluation>();
        _pendingPromises.Add(settled);
        Execute(_options.DocumentUrl, () =>
        {
            PerformPromiseThen(promise, result =>
            {
                _pendingPromises.Remove(settled);
                settled.TrySetResult(new ScriptEvaluation(Describe(result, options.ReturnByValue, options.ObjectGroup)));
            }, reason =>
            {
                _pendingPromises.Remove(settled);
                var name = reason is JsObject { Internal: "Error" } e ? SafeGet(e, "name") as string : null;
                var message = reason is JsObject { Internal: "Error" } error && SafeGet(error, "message") is string text
                    ? $"{name ?? "Error"}: {text}"
                    : SafeString(reason);
                settled.TrySetResult(new ScriptEvaluation(null,
                    new ScriptError(ScriptErrorKind.Runtime, $"Uncaught (in promise) {message}", null, _options.DocumentUrl, 0, 0) { Name = name },
                    Describe(reason, false, options.ObjectGroup)));
            });
            return Undefined.Value;
        }, out _, out _);
        return settled.Task;
    }

    private object FromArgument(ScriptArgument argument)
    {
        if (argument.ObjectId is { } id)
        {
            return _handles.TryGetValue(id, out var handle) ? handle.Value : throw new JsThrow(MakeError("Error", "Could not find object with given id"));
        }

        if (argument.Unserializable is { } unserializable)
        {
            return unserializable switch
            {
                "NaN" => double.NaN,
                "Infinity" => double.PositiveInfinity,
                "-Infinity" => double.NegativeInfinity,
                "-0" => -0.0,
                _ when unserializable.EndsWith('n') && BigInteger.TryParse(unserializable[..^1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture,
                    out var big) => big,
                _ => throw Operations.TypeError($"Invalid unserializable value: {unserializable}"),
            };
        }

        return argument.Json is { } json ? _jsonParse.Call(Undefined.Value, [json]) : Undefined.Value;
    }

    /// <summary>
    /// A value as a CDP RemoteObject (see <see cref="DescribeInRealm"/>), worked out as a job of the realm: its JSON, toJSON,
    /// getters and toString are page code that needs the realm and its limits. When that ends in a limit or another failure, the
    /// value comes back without what the failing step would have given (an object by value as "{}").
    /// </summary>
    private ScriptValue Describe(object value, bool byValue, string? group)
    {
        ScriptValue? described = null;
        if (Execute(_options.DocumentUrl, () =>
            {
                described = DescribeInRealm(value, byValue, group);
                return Undefined.Value;
            }, out _, out _) is null)
        {
            return described!;
        }

        return value is JsObject
            ? new ScriptValue(value is JsFunction ? "function" : "object", Json: byValue ? "{}" : null, ObjectId: byValue ? null : NewHandle(value, group))
            : new ScriptValue(Operations.TypeOf(value));
    }

    /// <summary>A value as a CDP RemoteObject: primitives by value, objects by value (JSON) or as a new handle. In a job of the realm only.</summary>
    private ScriptValue DescribeInRealm(object value, bool byValue, string? group)
    {
        switch (value)
        {
            case Undefined:
                return new ScriptValue("undefined");
            case null:
                return new ScriptValue("object", Subtype: "null", Json: "null");
            case bool b:
                return new ScriptValue("boolean", Json: b ? "true" : "false");
            case string or JsRope:
                return new ScriptValue("string", Json: ToJson(value.ToString()!));
            case double number:
                var unserializable = double.IsNaN(number) ? "NaN"
                    : double.IsPositiveInfinity(number) ? "Infinity"
                    : double.IsNegativeInfinity(number) ? "-Infinity"
                    : number == 0 && double.IsNegative(number) ? "-0"
                    : null;
                return unserializable is null
                    ? new ScriptValue("number", Description: Operations.ToString(number), Json: Operations.ToString(number))
                    : new ScriptValue("number", Description: unserializable, Unserializable: unserializable);
            case BigInteger big:
                var text = big.ToString(CultureInfo.InvariantCulture) + "n";
                return new ScriptValue("bigint", Description: text, Unserializable: text);
            case JsSymbol symbol:
                return new ScriptValue("symbol", Description: symbol.ToString(), ObjectId: NewHandle(value, group));
        }

        var isFunction = value is JsFunction;
        var (subtype, className, description) = ObjectInfo((JsObject)value, isFunction);
        if (byValue)
        {
            string json;
            try
            {
                json = isFunction || value is HostObject { Target: Node } ? "{}" : ToJson(value) ?? "{}";
            }
            catch (JsThrow)
            {
                // Circular structures and throwing toJSON: Chrome answers "Object reference chain is too long"; an empty object here.
                json = "{}";
            }

            return new ScriptValue(isFunction ? "function" : "object", subtype, className, description, Json: json);
        }

        return new ScriptValue(isFunction ? "function" : "object", subtype, className, description, ObjectId: NewHandle(value, group));
    }

    private (string? Subtype, string? ClassName, string Description) ObjectInfo(JsObject value, bool isFunction)
    {
        var className = SafeGet(value, "constructor") is JsObject constructor && SafeGet(constructor, "name") is string { Length: > 0 } name
            ? name
            : "Object";
        return value switch
        {
            _ when isFunction => (null, "Function", SafeString(value)),
            JsArray array => ("array", "Array", $"Array({array.Items.Count.ToString(CultureInfo.InvariantCulture)})"),
            HostObject { Target: Node node } => ("node", className, NodeDescription.Of(node)),
            JsPromise => ("promise", "Promise", "Promise"),
            JsRegExp => ("regexp", "RegExp", SafeString(value)),
            JsDate => ("date", "Date", SafeString(value)),
            { Internal: "Error" } => ("error", className, SafeGet(value, "stack") is string { Length: > 0 } stack ? stack : SafeString(value)),
            _ => (null, className, className),
        };
    }

    private string? ToJson(object value)
    {
        var json = _jsonStringify.Call(Undefined.Value, [value]);
        return json is Undefined ? null : json.ToString();
    }

    private string NewHandle(object value, string? group)
    {
        var id = $"{_realmNumber}.{++_lastHandle}";
        _handles[id] = (value, group);
        return id;
    }
}
