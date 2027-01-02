using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The wrappers of one realm (contracts.md 9.102): one wrapper per host object, so the same node or event is always the same
/// script object (with its expandos) and a wrapper lives exactly as long as its host object. A node, window or event keeps
/// its wrapper in its own slot (<see cref="EventTarget.ScriptWrapper"/>, <see cref="Event.ScriptWrapper"/>), as Jint's
/// bindings do (#1636: a weak table entry per node made building large trees slow); a target whose slot another realm or
/// engine holds, and every other host object, has its wrapper in a weak table keyed by the host object. Each realm has its
/// own wrappers: a node reached from two realms has a wrapper in each.
/// </summary>
internal sealed class WrapperCache(DomBindings owner)
{
    private readonly ConditionalWeakTable<object, HostObject> _wrappers = new();

    /// <summary>The wrapper of <paramref name="target"/>, made by <paramref name="create"/> the first time.</summary>
    public HostObject GetOrCreate(object target, Func<object, HostObject> create)
    {
        var slot = SlotOf(target);
        if (slot is HostObject own && own.Bindings == owner)
        {
            return own;
        }

        if (slot is null && target is EventTarget or Event)
        {
            var created = create(target);
            // The creation may have wrapped the target itself (a re-entrant lookup): that wrapper stays the one.
            switch (SlotOf(target))
            {
                case null:
                    SetSlot(target, created);
                    return created;
                case HostObject existing when existing.Bindings == owner:
                    return existing;
                default:
                    return _wrappers.GetValue(target, _ => created);
            }
        }

        return _wrappers.GetValue(target, create.Invoke);
    }

    /// <summary>Keeps the wrapper a constructor made (a subclass's prototype), so later lookups return the same object.</summary>
    public void Add(object target, HostObject wrapper)
    {
        var slot = SlotOf(target);
        if (target is EventTarget or Event && (slot is null || slot is HostObject own && own.Bindings == owner))
        {
            SetSlot(target, wrapper);
            return;
        }

        _wrappers.AddOrUpdate(target, wrapper);
    }

    private static object? SlotOf(object target) => target switch
    {
        EventTarget eventTarget => eventTarget.ScriptWrapper,
        Event @event => @event.ScriptWrapper,
        _ => null,
    };

    private static void SetSlot(object target, HostObject wrapper)
    {
        if (target is EventTarget eventTarget)
        {
            eventTarget.ScriptWrapper = wrapper;
        }
        else
        {
            ((Event)target).ScriptWrapper = wrapper;
        }
    }
}
