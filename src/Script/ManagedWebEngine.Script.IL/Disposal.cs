using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// A DisposeCapability (explicit resource management, #1470): the resources a scope with <c>using</c> or
/// <c>await using</c> declarations, a DisposableStack or an AsyncDisposableStack added, disposed in reverse order. The
/// synchronous disposal runs at once (<see cref="DisposeSync"/>); the asynchronous one goes step by step
/// (<see cref="Begin"/>, <see cref="Next"/>, <see cref="Fail"/>, <see cref="End"/>), and its caller awaits each value
/// <see cref="Next"/> hands back. Errors are chained into SuppressedErrors as DisposeResources chains them.
/// </summary>
internal sealed class DisposeCapability
{
    /// <summary>What <see cref="Next"/> returns once every resource is disposed.</summary>
    public static readonly object Done = new();

    private readonly List<Resource> _resources = [];
    private int _next = -1;
    private bool _skip;
    private bool _needsAwait;
    private bool _hasAwaited;
    private bool _hasError;
    private bool _errorChanged;
    private object _error = Undefined.Value;

    /// <summary>AddDisposableResource without a method: a value of a <c>using</c> declaration or a stack's <c>use</c>.</summary>
    public void Add(object value, bool async)
    {
        if (value is null or Undefined)
        {
            if (async)
            {
                _resources.Add(new Resource(Undefined.Value, null, true, false));
            }

            return;
        }

        if (value is not JsObject)
        {
            throw TypeError($"{ToDisplay(value)} is not an object: it cannot be disposed");
        }

        var method = async ? GetMethod(value, JsSymbol.AsyncDispose) : GetMethod(value, JsSymbol.Dispose);
        var wrapped = false;
        if (method is null && async)
        {
            method = GetMethod(value, JsSymbol.Dispose);
            wrapped = method is not null;
        }

        if (method is null)
        {
            throw TypeError(async
                ? "The value of an 'await using' declaration has no [Symbol.asyncDispose] or [Symbol.dispose] method"
                : "The value of a 'using' declaration has no [Symbol.dispose] method");
        }

        _resources.Add(new Resource(value, method, async, wrapped));
    }

    /// <summary>AddDisposableResource with a method: a stack's <c>adopt</c> and <c>defer</c> (the value is undefined).</summary>
    public void AddMethod(JsFunction method, bool async) => _resources.Add(new Resource(Undefined.Value, method, async, false));

    /// <summary>Hands the resources to a new capability (a stack's <c>move</c>) and leaves this one empty.</summary>
    public DisposeCapability Move()
    {
        var moved = new DisposeCapability();
        moved._resources.AddRange(_resources);
        _resources.Clear();
        return moved;
    }

    /// <summary>
    /// Starts the disposal with the completion of the scope: a JavaScript throw becomes the error to suppress; a limit or
    /// an engine error skips the disposal (it unwinds anyway); a generator's return() disposes as a return would.
    /// </summary>
    public void Begin(Exception? pending)
    {
        _next = _resources.Count;
        if (pending is JsThrow thrown)
        {
            _hasError = true;
            _error = thrown.Value;
        }
        else if (pending is not null and not GeneratorReturn)
        {
            _skip = true;
        }
    }

    /// <summary>
    /// Disposes until a value must be awaited (returned) or every resource is disposed (<see cref="Done"/>): the
    /// asynchronous steps of DisposeResources.
    /// </summary>
    public object Next()
    {
        if (_skip)
        {
            return Done;
        }

        while (_next > 0)
        {
            var resource = _resources[_next - 1];
            if (!resource.Async && _needsAwait && !_hasAwaited)
            {
                _needsAwait = false;
                return Undefined.Value;
            }

            _next--;
            if (resource.Method is null)
            {
                _needsAwait = true;
                continue;
            }

            try
            {
                var result = resource.Method.Call(resource.Value, []);
                if (resource.Async)
                {
                    _hasAwaited = true;
                    return resource.WrappedSync ? Undefined.Value : result;
                }
            }
            catch (JsThrow thrown)
            {
                Fail(thrown.Value);
                if (resource.WrappedSync)
                {
                    // The wrapper of a [Symbol.dispose] returns a rejected promise, and that is awaited.
                    _hasAwaited = true;
                    return Undefined.Value;
                }
            }
        }

        if (_needsAwait && !_hasAwaited)
        {
            _needsAwait = false;
            return Undefined.Value;
        }

        return Done;
    }

    /// <summary>A disposal threw: the error, with the one before it suppressed.</summary>
    public void Fail(object error)
    {
        _error = _hasError ? CurrentRealm!.MakeSuppressedError(error, _error) : error;
        _hasError = true;
        _errorChanged = true;
    }

    /// <summary>The end of the disposal: throws the error a disposal threw (the scope's own throw is rethrown by its caller).</summary>
    public void End()
    {
        _resources.Clear();
        if (_errorChanged)
        {
            throw new JsThrow(_error);
        }
    }

    /// <summary>DisposeResources with only synchronous resources: the end of a scope with <c>using</c> declarations, DisposableStack.prototype.dispose.</summary>
    public void DisposeSync(Exception? pending)
    {
        Begin(pending);
        while (Next() != Done)
        {
        }

        End();
    }

    private sealed record Resource(object Value, JsFunction? Method, bool Async, bool WrappedSync);
}

internal static partial class Runtime
{
    /// <summary>The value of a <c>using</c> (or <c>await using</c>) declaration: added to its scope's resources, then bound.</summary>
    public static object AddDisposable(DisposeCapability capability, object value, bool async)
    {
        capability.Add(value, async);
        return value;
    }

    /// <summary>The end of a scope with only <c>using</c> declarations.</summary>
    public static void DisposeScope(DisposeCapability capability, Exception? pending) => capability.DisposeSync(pending);

    public static void DisposeBegin(DisposeCapability capability, Exception? pending) => capability.Begin(pending);

    public static object DisposeNext(DisposeCapability capability) => capability.Next();

    public static void DisposeFailed(DisposeCapability capability, JsThrow thrown) => capability.Fail(thrown.Value);

    public static void DisposeEnd(DisposeCapability capability) => capability.End();
}
