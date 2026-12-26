using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>The host object of an AbortController: the signal it aborts (DOM standard 3.1).</summary>
internal sealed class AbortControllerData(AbortSignal signal)
{
    public AbortSignal Signal { get; } = signal;
}

/// <summary>
/// AbortController and AbortSignal (DOM standard 3.1), the members Jint's bindings have: thin rows over the DOM's own
/// <see cref="AbortSignal"/>, whose reason is the script value.
/// </summary>
internal sealed partial class DomBindings
{
    private InterfaceDefinition AbortSignalInterface() => new("AbortSignal", "EventTarget", 0, null,
    [
        new AttributeMember("aborted", self => This<AbortSignal>(self).Aborted),
        new AttributeMember("reason", self => This<AbortSignal>(self).Reason ?? Undefined.Value),
        new OperationMember("throwIfAborted", 0, (self, _) =>
            This<AbortSignal>(self) is { Aborted: true } aborted ? throw new JsThrow(aborted.Reason ?? Undefined.Value) : Undefined.Value),
    ]);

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
