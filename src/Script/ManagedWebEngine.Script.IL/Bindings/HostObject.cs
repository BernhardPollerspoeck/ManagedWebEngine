namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The wrapper of a host object (a node, an event, an event target) in one realm (contracts.md 9.102): a plain
/// <see cref="JsObject"/> whose prototype comes from the realm's interface table, with the host object it stands for.
/// Expandos live on the wrapper; the host object never sees a script engine type.
/// </summary>
internal sealed class HostObject(JsObject prototype, object target, DomBindings bindings) : JsObject(prototype)
{
    public object Target { get; } = target;

    /// <summary>The bindings (the realm) the wrapper belongs to: a method of another realm's prototype is an illegal invocation.</summary>
    public DomBindings Bindings { get; } = bindings;
}
