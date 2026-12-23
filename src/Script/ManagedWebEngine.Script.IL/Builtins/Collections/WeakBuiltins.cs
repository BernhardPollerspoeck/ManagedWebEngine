using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// WeakMap, WeakSet, WeakRef and FinalizationRegistry (ECMAScript 2025, 24.3, 24.4, 26.1, 26.2). The weak tables are
/// <see cref="ConditionalWeakTable{TKey,TValue}"/>s, so an entry goes with its key. A FinalizationRegistry notices a dead
/// target in a finalizer (on the GC's finalizer thread), which only queues it; the realm hands the cleanup to the host as
/// a task after the running script, so the cleanup callback never runs on the GC thread.
/// </summary>
internal sealed partial class Realm
{
    /// <summary>The registries with targets that died, queued by the finalizer thread.</summary>
    private readonly ConcurrentQueue<FinalizationRegistry> _pendingCleanups = new();

    /// <summary>The targets WeakRef made or dereferenced in the current job, kept alive until it ends (AddToKeptObjects).</summary>
    private readonly List<object> _keptAlive = [];

    private void SetUpWeakCollections()
    {
        // ----- WeakMap -----
        var wmp = new JsObject(ObjectPrototype);
        Constructor("WeakMap", 0, wmp, (_, _) => throw TypeError("Constructor WeakMap requires 'new'"), (a, nt) =>
        {
            var map = new JsWeakCollection(PrototypeFrom(nt, wmp), isMap: true);
            if (A(a, 0) is not (null or Undefined) && a[0] is var iterable)
            {
                AddEntriesFromIterable(map, iterable);
            }

            return map;
        });

        JsWeakCollection ThisWeakMap(object t, string method) =>
            t is JsWeakCollection { IsMap: true } map ? map : throw TypeError($"Method WeakMap.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        Method(wmp, "delete", 1, (t, a) => ThisWeakMap(t, "delete") is var map && CanBeHeldWeakly(A(a, 0)) && map.Table.Remove(A(a, 0)));
        Method(wmp, "get", 1, (t, a) =>
            ThisWeakMap(t, "get") is var map && CanBeHeldWeakly(A(a, 0)) && map.Table.TryGetValue(A(a, 0), out var box) ? box.Value! : Undefined.Value);
        Method(wmp, "has", 1, (t, a) => ThisWeakMap(t, "has") is var map && CanBeHeldWeakly(A(a, 0)) && map.Table.TryGetValue(A(a, 0), out _));
        Method(wmp, "set", 2, (t, a) =>
        {
            var map = ThisWeakMap(t, "set");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw TypeError($"Invalid value used as weak map key");
            }

            map.Table.AddOrUpdate(A(a, 0), new StrongBox<object>(A(a, 1)));
            return t;
        });
        // Upsert (TC39 proposal, stage 3), as on Map.
        Method(wmp, "getOrInsert", 2, (t, a) =>
        {
            var map = ThisWeakMap(t, "getOrInsert");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw TypeError($"Invalid value used as weak map key");
            }

            if (map.Table.TryGetValue(A(a, 0), out var box))
            {
                return box.Value!;
            }

            map.Table.AddOrUpdate(A(a, 0), new StrongBox<object>(A(a, 1)));
            return A(a, 1);
        });
        Method(wmp, "getOrInsertComputed", 2, (t, a) =>
        {
            var map = ThisWeakMap(t, "getOrInsertComputed");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw TypeError($"Invalid value used as weak map key");
            }

            var callback = A(a, 1) as JsFunction ?? throw TypeError($"{ToDisplay(A(a, 1))} is not a function");
            if (map.Table.TryGetValue(A(a, 0), out var box))
            {
                return box.Value!;
            }

            var value = callback.Call(Undefined.Value, [A(a, 0)]);
            map.Table.AddOrUpdate(A(a, 0), new StrongBox<object>(value));
            return value;
        });
        wmp.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("WeakMap", PropertyFlags.Configurable));

        // ----- WeakSet -----
        var wsp = new JsObject(ObjectPrototype);
        Constructor("WeakSet", 0, wsp, (_, _) => throw TypeError("Constructor WeakSet requires 'new'"), (a, nt) =>
        {
            var set = new JsWeakCollection(PrototypeFrom(nt, wsp), isMap: false);
            if (A(a, 0) is not (null or Undefined) && a[0] is var iterable)
            {
                var adder = Get(set, "add") as JsFunction ?? throw TypeError("'add' returned for property 'add' of object '#<WeakSet>' is not a function");
                var record = Iteration.GetIterator(iterable);
                while (Iteration.Step(record))
                {
                    try
                    {
                        adder.Call(set, [record.Value]);
                    }
                    catch (JsThrow)
                    {
                        Iteration.CloseOnThrow(record);
                        throw;
                    }
                }
            }

            return set;
        });

        JsWeakCollection ThisWeakSet(object t, string method) =>
            t is JsWeakCollection { IsMap: false } set ? set : throw TypeError($"Method WeakSet.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        Method(wsp, "add", 1, (t, a) =>
        {
            var set = ThisWeakSet(t, "add");
            if (!CanBeHeldWeakly(A(a, 0)))
            {
                throw TypeError($"Invalid value used in weak set");
            }

            set.Table.AddOrUpdate(A(a, 0), new StrongBox<object>(true));
            return t;
        });
        Method(wsp, "delete", 1, (t, a) => ThisWeakSet(t, "delete") is var set && CanBeHeldWeakly(A(a, 0)) && set.Table.Remove(A(a, 0)));
        Method(wsp, "has", 1, (t, a) => ThisWeakSet(t, "has") is var set && CanBeHeldWeakly(A(a, 0)) && set.Table.TryGetValue(A(a, 0), out _));
        wsp.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("WeakSet", PropertyFlags.Configurable));

        // ----- WeakRef -----
        var wrp = new JsObject(ObjectPrototype);
        Constructor("WeakRef", 1, wrp, (_, _) => throw TypeError("Constructor WeakRef requires 'new'"), (a, nt) =>
        {
            var target = A(a, 0);
            if (!CanBeHeldWeakly(target))
            {
                throw TypeError("WeakRef: invalid target");
            }

            var weakRef = new JsWeakRef(PrototypeFrom(nt, wrp), target);
            _keptAlive.Add(target);
            return weakRef;
        });
        Method(wrp, "deref", 0, (t, _) =>
        {
            if (t is not JsWeakRef weakRef)
            {
                throw TypeError($"Method WeakRef.prototype.deref called on incompatible receiver {ToDisplay(t)}");
            }

            if (!weakRef.Target.TryGetTarget(out var target))
            {
                return Undefined.Value;
            }

            _keptAlive.Add(target);
            return target;
        });
        wrp.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("WeakRef", PropertyFlags.Configurable));

        // ----- FinalizationRegistry -----
        var frp = new JsObject(ObjectPrototype);
        Constructor("FinalizationRegistry", 1, frp, (_, _) => throw TypeError("Constructor FinalizationRegistry requires 'new'"), (a, nt) =>
        {
            var cleanup = A(a, 0) as JsFunction ?? throw TypeError("FinalizationRegistry: cleanup must be callable");
            return new FinalizationRegistry(PrototypeFrom(nt, frp), this, cleanup);
        });

        FinalizationRegistry ThisRegistry(object t, string method) => t as FinalizationRegistry
            ?? throw TypeError($"Method FinalizationRegistry.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        Method(frp, "register", 2, (t, a) =>
        {
            var registry = ThisRegistry(t, "register");
            var (target, held, token) = (A(a, 0), A(a, 1), A(a, 2));
            if (!CanBeHeldWeakly(target))
            {
                throw TypeError("FinalizationRegistry.prototype.register: invalid target");
            }

            if (SameValue(target, held))
            {
                throw TypeError("FinalizationRegistry.prototype.register: target and holdings must not be same");
            }

            if (token is not Undefined && !CanBeHeldWeakly(token))
            {
                throw TypeError("FinalizationRegistry.prototype.register: invalid unregister token");
            }

            registry.Register(target, held, token is Undefined ? null : token);
            return Undefined.Value;
        });
        Method(frp, "unregister", 1, (t, a) =>
        {
            var registry = ThisRegistry(t, "unregister");
            return CanBeHeldWeakly(A(a, 0)) ? registry.Unregister(A(a, 0)) : throw TypeError("Invalid unregisterToken ('" + ToDisplay(A(a, 0)) + "')");
        });
        frp.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("FinalizationRegistry", PropertyFlags.Configurable));
    }

    /// <summary>CanBeHeldWeakly: an object, or a symbol that is not registered (Symbol.for).</summary>
    private bool CanBeHeldWeakly(object value) =>
        value is JsObject || (value is JsSymbol symbol && !_symbolRegistry.ContainsValue(symbol));

    /// <summary>
    /// The end of a job (an outermost script or callback): ClearKeptObjects, and a host task for every registry with
    /// dead targets (HostEnqueueFinalizationRegistryCleanupJob).
    /// </summary>
    private void EndOfJob()
    {
        _keptAlive.Clear();
        while (_pendingCleanups.TryDequeue(out var registry))
        {
            if (registry.Scheduled)
            {
                continue;
            }

            registry.Scheduled = true;
            Host.SetTimer(new Callback(new NativeFunction(this, string.Empty, 0, (_, _) =>
            {
                registry.Scheduled = false;
                registry.Cleanup();
                return Undefined.Value;
            })), 0, false);
        }
    }

    /// <summary>A WeakMap or WeakSet: [[WeakMapData]] or [[WeakSetData]].</summary>
    private sealed class JsWeakCollection(JsObject prototype, bool isMap) : JsObject(prototype)
    {
        public ConditionalWeakTable<object, StrongBox<object>> Table { get; } = new();

        public bool IsMap { get; } = isMap;
    }

    private sealed class JsWeakRef(JsObject prototype, object target) : JsObject(prototype)
    {
        public WeakReference<object> Target { get; } = new(target);
    }

    /// <summary>A FinalizationRegistry: its cells, and per live target a watcher whose finalizer reports the target's death.</summary>
    private sealed class FinalizationRegistry(JsObject prototype, Realm realm, JsFunction cleanup) : JsObject(prototype)
    {
        private readonly ConditionalWeakTable<object, Watcher> _watchers = new();
        private readonly List<Cell> _cells = [];
        private readonly ConcurrentQueue<Cell> _dead = new();

        public bool Scheduled;

        public void Register(object target, object held, object? token)
        {
            var cell = new Cell(held, token is null ? null : new WeakReference<object>(token));
            lock (_cells)
            {
                _cells.Add(cell);
            }

            _watchers.GetValue(target, _ => new Watcher(this)).Add(cell);
        }

        public bool Unregister(object token)
        {
            var removed = false;
            lock (_cells)
            {
                foreach (var cell in _cells.Where(c => c.Token is { } t && t.TryGetTarget(out var x) && ReferenceEquals(x, token)).ToList())
                {
                    cell.Removed = true;
                    _cells.Remove(cell);
                    removed = true;
                }
            }

            return removed;
        }

        /// <summary>On the finalizer thread: the target of these cells is gone.</summary>
        public void TargetDied(List<Cell> cells)
        {
            foreach (var cell in cells)
            {
                _dead.Enqueue(cell);
            }

            realm._pendingCleanups.Enqueue(this);
        }

        /// <summary>The cleanup job, on the script thread: the callback once per dead, still registered cell.</summary>
        public void Cleanup()
        {
            while (_dead.TryDequeue(out var cell))
            {
                lock (_cells)
                {
                    if (cell.Removed)
                    {
                        continue;
                    }

                    cell.Removed = true;
                    _cells.Remove(cell);
                }

                cleanup.Call(Undefined.Value, [cell.Held]);
            }
        }
    }

    private sealed class Cell(object held, WeakReference<object>? token)
    {
        public object Held { get; } = held;

        public WeakReference<object>? Token { get; } = token;

        public volatile bool Removed;
    }

    /// <summary>Lives as long as its target (the weak table's value); its finalizer runs after the target died.</summary>
    private sealed class Watcher(FinalizationRegistry registry)
    {
        private readonly List<Cell> _cells = [];

        public void Add(Cell cell)
        {
            lock (_cells)
            {
                _cells.Add(cell);
            }
        }

        ~Watcher()
        {
            List<Cell> cells;
            lock (_cells)
            {
                cells = [.. _cells];
            }

            registry.TargetDied(cells);
        }
    }
}
