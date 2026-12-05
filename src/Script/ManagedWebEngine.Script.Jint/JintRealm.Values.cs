using System.Globalization;
using Jint;
using Jint.Native;
using Jint.Native.Json;
using Jint.Native.Object;
using Jint.Runtime;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Jint.Bindings;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// Values for tools (CDP's Runtime domain): evaluation and function calls that return a value, the handles of remote
/// objects (by object group) and their properties. A handle is "realm.number"; the realm number is unique in the process,
/// so a handle of a disposed realm never names an object of a later one.
/// </summary>
internal sealed partial class JintRealm
{
    private static int s_lastRealm;
    private readonly int _realmNumber = Interlocked.Increment(ref s_lastRealm);
    private readonly Dictionary<string, (JsValue Value, string? Group)> _handles = new(StringComparer.Ordinal);
    private readonly List<TaskCompletionSource<ScriptEvaluation>> _pendingPromises = [];
    private long _lastHandle;

    public Task<ScriptEvaluation> EvaluateValue(string expression, ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(options);
        return Run(options, () => _engine.Evaluate(Engine.PrepareScript(expression, string.Empty)));
    }

    public Task<ScriptEvaluation> CallFunction(string functionDeclaration, ScriptArgument thisValue, IReadOnlyList<ScriptArgument> arguments,
        ScriptValueOptions options)
    {
        ArgumentNullException.ThrowIfNull(functionDeclaration);
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(options);
        return Run(options, () =>
        {
            var function = _engine.Evaluate(Engine.PrepareScript($"(\n{functionDeclaration}\n)", string.Empty));
            if (function is not global::Jint.Native.Function.Function)
            {
                throw new JavaScriptException(_engine.Intrinsics.TypeError, "Given expression does not evaluate to a function");
            }

            var self = FromArgument(thisValue);
            var values = arguments.Select(FromArgument).ToArray();
            return _engine.Invoke(function, self, values);
        });
    }

    public IReadOnlyList<ScriptProperty>? GetProperties(string objectId, bool ownProperties, string? objectGroup)
    {
        if (!_handles.TryGetValue(objectId, out var handle) || handle.Value is not ObjectInstance target)
        {
            return null;
        }

        var group = objectGroup ?? handle.Group;
        var properties = new List<ScriptProperty>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var own = true;
        for (var current = target; current is not null; current = ownProperties ? null : current.Prototype, own = false)
        {
            foreach (var (key, descriptor) in current.GetOwnProperties())
            {
                if (key.IsSymbol() || !seen.Add(key.ToString()))
                {
                    continue;
                }

                JsValue value;
                try
                {
                    _engine.Constraints.Reset();
                    value = descriptor.IsAccessorDescriptor() ? target.Get(key) : descriptor.Value ?? JsValue.Undefined;
                }
                catch (JavaScriptException exception)
                {
                    value = exception.Error;
                }

                properties.Add(new ScriptProperty(key.ToString(), Describe(value, false, group), own, descriptor.Enumerable,
                    descriptor.Configurable, descriptor.Writable));
            }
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
        var error = new ScriptError(ScriptErrorKind.Runtime, "Execution context was destroyed.", null, _documentUrl, 0, 0);
        pending.ForEach(p => p.TrySetResult(new ScriptEvaluation(null, error)));
    }

    private Task<ScriptEvaluation> Run(ScriptValueOptions options, Func<JsValue> evaluate)
    {
        _bindings?.Entering(0);
        Started();
        _depth++;
        JsValue value;
        try
        {
            _engine.Constraints.Reset();
            value = evaluate();

            // Jint runs promise jobs after a script but not after a call (callFunctionOn of an async function).
            RunPromiseJobs(_engine);
        }
        catch (Exception exception) when (ToError(exception, _documentUrl) is { } error)
        {
            return Task.FromResult(Thrown(error, exception, options));
        }
        finally
        {
            _depth--;
        }

        if (!options.AwaitPromise || !value.IsPromise())
        {
            return Task.FromResult(new ScriptEvaluation(Describe(value, options.ReturnByValue, options.ObjectGroup)));
        }

        var settled = new TaskCompletionSource<ScriptEvaluation>();
        _pendingPromises.Add(settled);
        var onFulfilled = Function("onFulfilled", (_, args) =>
        {
            _pendingPromises.Remove(settled);
            settled.TrySetResult(new ScriptEvaluation(Describe(args.Length > 0 ? args[0] : JsValue.Undefined, options.ReturnByValue,
                options.ObjectGroup)));
            return JsValue.Undefined;
        });
        var onRejected = Function("onRejected", (_, args) =>
        {
            _pendingPromises.Remove(settled);
            var reason = args.Length > 0 ? args[0] : JsValue.Undefined;
            var message = reason is ObjectInstance error && error.Get("message") is JsString text
                ? $"{ErrorName(reason) ?? "Error"}: {text}"
                : Display(reason);
            settled.TrySetResult(new ScriptEvaluation(null,
                new ScriptError(ScriptErrorKind.Runtime, $"Uncaught (in promise) {message}", null, _documentUrl, 0, 0) { Name = ErrorName(reason) },
                Describe(reason, false, options.ObjectGroup)));
            return JsValue.Undefined;
        });
        Started();
        _depth++;
        try
        {
            _engine.Constraints.Reset();
            _engine.Invoke(value.AsObject().Get("then"), value, [onFulfilled, onRejected]);
            RunPromiseJobs(_engine);
        }
        finally
        {
            _depth--;
        }

        return settled.Task;
    }

    private ScriptEvaluation Thrown(ScriptError error, Exception exception, ScriptValueOptions options)
    {
        var thrown = exception is JavaScriptException script ? Describe(script.Error, false, options.ObjectGroup) : null;
        return new ScriptEvaluation(null, error, thrown);
    }

    private JsValue FromArgument(ScriptArgument argument)
    {
        if (argument.ObjectId is { } id)
        {
            return _handles.TryGetValue(id, out var handle)
                ? handle.Value
                : throw new JavaScriptException(_engine.Intrinsics.Error, "Could not find object with given id");
        }

        if (argument.Unserializable is { } unserializable)
        {
            return unserializable switch
            {
                "NaN" => JsNumber.Create(double.NaN),
                "Infinity" => JsNumber.Create(double.PositiveInfinity),
                "-Infinity" => JsNumber.Create(double.NegativeInfinity),
                "-0" => JsNumber.Create(-0.0),
                _ when unserializable.EndsWith('n') => _engine.Evaluate(unserializable),
                _ => throw new JavaScriptException(_engine.Intrinsics.TypeError, $"Invalid unserializable value: {unserializable}"),
            };
        }

        return argument.Json is { } json ? new JsonParser(_engine).Parse(json) : JsValue.Undefined;
    }

    /// <summary>A value as a CDP RemoteObject: primitives by value, objects by value (JSON) or as a new handle.</summary>
    private ScriptValue Describe(JsValue value, bool byValue, string? group)
    {
        if (value.IsUndefined())
        {
            return new ScriptValue("undefined");
        }

        if (value.IsNull())
        {
            return new ScriptValue("object", Subtype: "null", Json: "null");
        }

        if (value.IsBoolean())
        {
            return new ScriptValue("boolean", Json: value.AsBoolean() ? "true" : "false");
        }

        if (value.IsString())
        {
            return new ScriptValue("string", Json: Serialize(value));
        }

        if (value.IsNumber())
        {
            var number = value.AsNumber();
            var unserializable = double.IsNaN(number) ? "NaN"
                : double.IsPositiveInfinity(number) ? "Infinity"
                : double.IsNegativeInfinity(number) ? "-Infinity"
                : number == 0 && double.IsNegative(number) ? "-0"
                : null;
            return unserializable is null
                ? new ScriptValue("number", Description: Serialize(value), Json: Serialize(value))
                : new ScriptValue("number", Description: unserializable, Unserializable: unserializable);
        }

        if (value.IsBigInt())
        {
            var text = $"{value}n";
            return new ScriptValue("bigint", Description: text, Unserializable: text);
        }

        if (value.IsSymbol())
        {
            return new ScriptValue("symbol", Description: value.ToString(), ObjectId: NewHandle(value, group));
        }

        var isFunction = value is global::Jint.Native.Function.Function;
        var (subtype, className, description) = ObjectInfo(value, isFunction);
        if (byValue)
        {
            string json;
            try
            {
                json = isFunction || value is NodeWrapper ? "{}" : Serialize(value) ?? "{}";
            }
            catch (JavaScriptException)
            {
                // Circular structures and throwing toJSON: Chrome answers "Object reference chain is too long"; an empty object here.
                json = "{}";
            }

            return new ScriptValue(isFunction ? "function" : "object", subtype, className, description, Json: json);
        }

        return new ScriptValue(isFunction ? "function" : "object", subtype, className, description, ObjectId: NewHandle(value, group));
    }

    private (string? Subtype, string? ClassName, string Description) ObjectInfo(JsValue value, bool isFunction)
    {
        var className = ConstructorName(value) ?? "Object";
        if (isFunction)
        {
            return (null, "Function", Display(value));
        }

        if (value.IsArray())
        {
            return ("array", "Array", $"Array({TypeConverter.ToNumber(value.AsObject().Get("length")).ToString(CultureInfo.InvariantCulture)})");
        }

        if (value is NodeWrapper { Node: var node })
        {
            return ("node", className, NodeDescription(node));
        }

        if (value.IsPromise())
        {
            return ("promise", "Promise", "Promise");
        }

        if (value.IsRegExp())
        {
            return ("regexp", "RegExp", Display(value));
        }

        if (value.IsDate())
        {
            return ("date", "Date", Display(value));
        }

        if (value is ObjectInstance error && _engine.Intrinsics.Error.Get("prototype") is ObjectInstance errorPrototype && InheritsFrom(error, errorPrototype))
        {
            // As V8's: "TypeError: message" and the stack below it (Jint's stack has the frames only).
            var message = error.Get("message");
            var head = message.IsUndefined() ? className : $"{ErrorName(value) ?? className}: {TypeConverter.ToString(message)}";
            var stack = error.Get("stack");
            return ("error", className, stack.IsString() && stack.ToString().Length > 0 && !stack.ToString().StartsWith(head, StringComparison.Ordinal)
                ? $"{head}\n{stack}"
                : head);
        }

        return (null, className, className);
    }

    private static bool InheritsFrom(ObjectInstance value, ObjectInstance prototype)
    {
        for (var current = value.Prototype; current is not null; current = current.Prototype)
        {
            if (current == prototype)
            {
                return true;
            }
        }

        return false;
    }

    private static string? ConstructorName(JsValue value)
    {
        try
        {
            return value is ObjectInstance instance && instance.Get("constructor") is ObjectInstance constructor
                && constructor.Get("name") is JsString name && name.ToString().Length > 0
                ? name.ToString()
                : null;
        }
        catch (JavaScriptException)
        {
            return null;
        }
    }

    /// <summary>The node as Chrome's console names it: <c>button#send.primary</c>, <c>#document</c>, <c>#text</c>.</summary>
    private static string NodeDescription(Node node)
    {
        if (node is not Element element)
        {
            return node.NodeName;
        }

        var text = element.LocalName;
        if (element.GetAttribute("id") is { Length: > 0 } id)
        {
            text += $"#{id}";
        }

        if (element.GetAttribute("class") is { Length: > 0 } classes)
        {
            text += string.Concat(classes.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(c => $".{c}"));
        }

        return text;
    }

    private string? Serialize(JsValue value)
    {
        var json = new JsonSerializer(_engine).Serialize(value);
        return json.IsUndefined() ? null : json.ToString();
    }

    private string NewHandle(JsValue value, string? group)
    {
        var id = $"{_realmNumber}.{++_lastHandle}";
        _handles[id] = (value, group);
        return id;
    }
}
