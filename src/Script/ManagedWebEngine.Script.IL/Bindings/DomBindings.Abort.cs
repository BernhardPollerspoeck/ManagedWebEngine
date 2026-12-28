using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The host object of an AbortController: the signal it aborts (DOM standard 3.1).</summary>
internal sealed class AbortControllerData(AbortSignal signal)
{
    public AbortSignal Signal { get; } = signal;
}

/// <summary>
/// AbortController and AbortSignal (DOM standard 3.1), the members Jint's bindings have: thin rows over the DOM's own
/// <see cref="AbortSignal"/>, whose reason is the script value (C# null is JavaScript null), and the onabort event handler.
/// </summary>
internal sealed partial class DomBindings
{
    // The onabort handler of a signal (HTML "event handler"): the first function registers one listener, which stays in place
    // while the function changes; a value that is no function removes it, as in Jint.
    private readonly ConditionalWeakTable<AbortSignal, AbortHandler> _abortHandlers = new();

    private sealed class AbortHandler
    {
        public JsFunction? Function { get; set; }

        public IEventListener? Listener { get; set; }
    }

    private InterfaceDefinition AbortSignalInterface() => new("AbortSignal", "EventTarget", 0, null,
    [
        new AttributeMember("aborted", self => This<AbortSignal>(self).Aborted),
        // Only this realm aborts its signals, always with a reason (the DOMException for none): once aborted, null is a null reason.
        new AttributeMember("reason", self => This<AbortSignal>(self) is { Aborted: true } aborted ? aborted.Reason! : Undefined.Value),
        new OperationMember("throwIfAborted", 0, (self, _) =>
            This<AbortSignal>(self) is { Aborted: true } aborted ? throw new JsThrow(aborted.Reason!) : Undefined.Value),
        new AttributeMember("onabort",
            self => _abortHandlers.TryGetValue(This<AbortSignal>(self), out var handler) ? handler.Function! : null!,
            (self, value) => SetAbortHandler(This<AbortSignal>(self), value)),
    ]);

    private void SetAbortHandler(AbortSignal signal, object value)
    {
        if (value is not JsFunction function)
        {
            if (_abortHandlers.TryGetValue(signal, out var old))
            {
                signal.RemoveEventListener("abort", old.Listener!, false);
                _abortHandlers.Remove(signal);
            }

            return;
        }

        var handler = _abortHandlers.GetValue(signal, _ => new AbortHandler());
        handler.Function = function;
        if (handler.Listener is null)
        {
            // The listener calls whatever function the handler holds when the event fires, with the signal as this.
            var relay = new NativeFunction(Realm, "onabort", 1,
                (self, args) => handler.Function is { } current ? current.Call(self, args) : Undefined.Value);
            handler.Listener = ListenerOf(relay);
            signal.AddEventListener("abort", handler.Listener);
        }
    }

    private InterfaceDefinition AbortControllerInterface() => new("AbortController", null, 0, _ => new AbortControllerData(new AbortSignal()),
    [
        new AttributeMember("signal", self => Wrap(This<AbortControllerData>(self).Signal)),
        new OperationMember("abort", 0, (self, args) =>
        {
            var signal = This<AbortControllerData>(self).Signal;
            var reason = WebIdl.Arg(args, 0) is Undefined ? Wrap(new DomExceptionData("AbortError", "signal is aborted without reason")) : args[0];
            signal.Abort(reason);
            return Undefined.Value;
        }),
    ]);
}
