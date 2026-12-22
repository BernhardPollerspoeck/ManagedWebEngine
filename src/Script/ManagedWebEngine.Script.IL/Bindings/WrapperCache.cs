using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The wrappers of one realm (contracts.md 9.102): one wrapper per host object, kept in a weak table keyed by the host
/// object, so the same node or event is always the same script object (with its expandos) and a wrapper lives exactly as
/// long as its host object. Each realm has its own table: a node reached from two realms has a wrapper in each.
/// </summary>
internal sealed class WrapperCache
{
    private readonly ConditionalWeakTable<object, HostObject> _wrappers = new();

    /// <summary>The wrapper of <paramref name="target"/>, made by <paramref name="create"/> the first time.</summary>
    public HostObject GetOrCreate(object target, Func<object, HostObject> create) => _wrappers.GetValue(target, key => create(key));

    /// <summary>Keeps the wrapper a constructor made (a subclass's prototype), so later lookups return the same object.</summary>
    public void Add(object target, HostObject wrapper) => _wrappers.AddOrUpdate(target, wrapper);
}
