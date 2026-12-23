using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Map and Set (ECMAScript 2025, 24.1 and 24.2): insertion order, constructors from iterables, their iterators,
/// <c>Map.groupBy</c> and the Set methods of ES2025 (union, intersection, difference, ...).
/// </summary>
internal sealed partial class Realm
{
    public JsObject MapPrototype { get; private set; } = null!;

    public JsObject SetObjectPrototype { get; private set; } = null!;

    private const PropertyFlags Hidden = PropertyFlags.Writable | PropertyFlags.Configurable;

    private void SetUpMapAndSet()
    {
        // ----- Map -----
        var mp = MapPrototype = new JsObject(ObjectPrototype);
        var mapCtor = Constructor("Map", 0, mp, (_, _) => throw TypeError("Constructor Map requires 'new'"), (a, nt) =>
        {
            var map = new JsCollection(PrototypeFrom(nt, mp), isMap: true);
            if (A(a, 0) is not (null or Undefined) && a[0] is var iterable)
            {
                AddEntriesFromIterable(map, iterable);
            }

            return map;
        });
        SpeciesGetter(mapCtor);
        Method(mapCtor, "groupBy", 2, (_, a) =>
        {
            var map = new JsCollection(mp, isMap: true);
            foreach (var (key, items) in GroupBy(A(a, 0), A(a, 1), keyIsProperty: false))
            {
                map.Table.Set(key, MakeArray(items));
            }

            return map;
        });

        JsCollection ThisMap(object t, string method) =>
            t is JsCollection { IsMap: true } map ? map : throw TypeError($"Method Map.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        Method(mp, "clear", 0, (t, _) =>
        {
            ThisMap(t, "clear").Table.Clear();
            return Undefined.Value;
        });
        Method(mp, "delete", 1, (t, a) => ThisMap(t, "delete").Table.Delete(OrderedTable.Normalize(A(a, 0))));
        Method(mp, "get", 1, (t, a) => ThisMap(t, "get").Table.TryGet(OrderedTable.Normalize(A(a, 0)), out var value) ? value : Undefined.Value);
        Method(mp, "has", 1, (t, a) => ThisMap(t, "has").Table.Has(OrderedTable.Normalize(A(a, 0))));
        Method(mp, "set", 2, (t, a) =>
        {
            ThisMap(t, "set").Table.Set(A(a, 0), A(a, 1));
            return t;
        });
        // Upsert (TC39 proposal, stage 3): the value under the key, set first when it is missing.
        Method(mp, "getOrInsert", 2, (t, a) =>
        {
            var table = ThisMap(t, "getOrInsert").Table;
            var key = OrderedTable.Normalize(A(a, 0));
            if (table.TryGet(key, out var existing))
            {
                return existing;
            }

            table.Set(key, A(a, 1));
            return A(a, 1);
        });
        Method(mp, "getOrInsertComputed", 2, (t, a) =>
        {
            var table = ThisMap(t, "getOrInsertComputed").Table;
            var callback = A(a, 1) as JsFunction ?? throw TypeError($"{ToDisplay(A(a, 1))} is not a function");
            var key = OrderedTable.Normalize(A(a, 0));
            if (table.TryGet(key, out var existing))
            {
                return existing;
            }

            var value = callback.Call(Undefined.Value, [key]);
            table.Set(key, value);
            return value;
        });
        Method(mp, "forEach", 1, (t, a) =>
        {
            var map = ThisMap(t, "forEach");
            var callback = A(a, 0) as JsFunction ?? throw TypeError($"{ToDisplay(A(a, 0))} is not a function");
            ForEachEntry(map.Table, (key, value) => callback.Call(A(a, 1), [value, key, map]));
            return Undefined.Value;
        });
        Getter(mp, "size", "size", t => (double)ThisMap(t, "size").Table.Count);
        var mapIteratorPrototype = new JsObject(IteratorPrototype);
        Method(mp, "keys", 0, (t, _) => new CollectionIterator(mapIteratorPrototype, ThisMap(t, "keys").Table, "keys"));
        Method(mp, "values", 0, (t, _) => new CollectionIterator(mapIteratorPrototype, ThisMap(t, "values").Table, "values"));
        var mapEntries = Method(mp, "entries", 0, (t, _) => new CollectionIterator(mapIteratorPrototype, ThisMap(t, "entries").Table, "entries"));
        mp.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(mapEntries, Hidden));
        mp.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Map", PropertyFlags.Configurable));
        SetUpCollectionIterator(mapIteratorPrototype, "Map Iterator");

        // ----- Set -----
        var sp = SetObjectPrototype = new JsObject(ObjectPrototype);
        var setCtor = Constructor("Set", 0, sp, (_, _) => throw TypeError("Constructor Set requires 'new'"), (a, nt) =>
        {
            var set = new JsCollection(PrototypeFrom(nt, sp), isMap: false);
            if (A(a, 0) is not (null or Undefined) && a[0] is var iterable)
            {
                var adder = Get(set, "add") as JsFunction ?? throw TypeError("'add' returned for property 'add' of object '#<Set>' is not a function");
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
        SpeciesGetter(setCtor);

        JsCollection ThisSet(object t, string method) =>
            t is JsCollection { IsMap: false } set ? set : throw TypeError($"Method Set.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        Method(sp, "add", 1, (t, a) =>
        {
            var table = ThisSet(t, "add").Table;
            if (!table.Has(OrderedTable.Normalize(A(a, 0))))
            {
                table.Set(A(a, 0), A(a, 0));
            }

            return t;
        });
        Method(sp, "clear", 0, (t, _) =>
        {
            ThisSet(t, "clear").Table.Clear();
            return Undefined.Value;
        });
        Method(sp, "delete", 1, (t, a) => ThisSet(t, "delete").Table.Delete(OrderedTable.Normalize(A(a, 0))));
        Method(sp, "has", 1, (t, a) => ThisSet(t, "has").Table.Has(OrderedTable.Normalize(A(a, 0))));
        Method(sp, "forEach", 1, (t, a) =>
        {
            var set = ThisSet(t, "forEach");
            var callback = A(a, 0) as JsFunction ?? throw TypeError($"{ToDisplay(A(a, 0))} is not a function");
            ForEachEntry(set.Table, (key, _) => callback.Call(A(a, 1), [key, key, set]));
            return Undefined.Value;
        });
        Getter(sp, "size", "size", t => (double)ThisSet(t, "size").Table.Count);
        var setIteratorPrototype = new JsObject(IteratorPrototype);
        Method(sp, "entries", 0, (t, _) => new CollectionIterator(setIteratorPrototype, ThisSet(t, "entries").Table, "entries"));
        var setValues = Method(sp, "values", 0, (t, _) => new CollectionIterator(setIteratorPrototype, ThisSet(t, "values").Table, "values"));
        sp.DefineOwn("keys", new PropertySlot(setValues, Hidden));
        sp.DefineOwnKey(JsSymbol.Iterator, new PropertySlot(setValues, Hidden));
        sp.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Set", PropertyFlags.Configurable));
        SetUpCollectionIterator(setIteratorPrototype, "Set Iterator");

        // The Set methods (ES2025, 24.2.4): the other argument is set-like (GetSetRecord).
        JsCollection NewSet(OrderedTable from)
        {
            var result = new JsCollection(sp, isMap: false);
            for (var i = 0; i < from.Keys.Count; i++)
            {
                if (!OrderedTable.IsRemoved(from.Keys[i]))
                {
                    result.Table.Set(from.Keys[i], from.Keys[i]);
                }
            }

            return result;
        }

        Method(sp, "union", 1, (t, a) =>
        {
            var set = ThisSet(t, "union");
            var other = GetSetRecord(A(a, 0));
            var result = NewSet(set.Table);
            IterateSetLikeKeys(other, key =>
            {
                result.Table.Set(key, OrderedTable.Normalize(key));
                return true;
            });
            return result;
        });
        Method(sp, "intersection", 1, (t, a) =>
        {
            var set = ThisSet(t, "intersection");
            var other = GetSetRecord(A(a, 0));
            var result = new JsCollection(sp, isMap: false);
            if (set.Table.Count <= other.Size)
            {
                ForEachEntry(set.Table, (key, _) =>
                {
                    if (ToBoolean(other.Has.Call(other.Set, [key])))
                    {
                        result.Table.Set(key, key);
                    }
                });
            }
            else
            {
                IterateSetLikeKeys(other, key =>
                {
                    key = OrderedTable.Normalize(key);
                    if (set.Table.Has(key))
                    {
                        result.Table.Set(key, key);
                    }

                    return true;
                });
            }

            return result;
        });
        Method(sp, "difference", 1, (t, a) =>
        {
            var set = ThisSet(t, "difference");
            var other = GetSetRecord(A(a, 0));
            var result = NewSet(set.Table);
            if (set.Table.Count <= other.Size)
            {
                ForEachEntry(set.Table, (key, _) =>
                {
                    if (ToBoolean(other.Has.Call(other.Set, [key])))
                    {
                        result.Table.Delete(key);
                    }
                });
            }
            else
            {
                IterateSetLikeKeys(other, key =>
                {
                    result.Table.Delete(OrderedTable.Normalize(key));
                    return true;
                });
            }

            return result;
        });
        Method(sp, "symmetricDifference", 1, (t, a) =>
        {
            var set = ThisSet(t, "symmetricDifference");
            var other = GetSetRecord(A(a, 0));
            var result = NewSet(set.Table);
            IterateSetLikeKeys(other, key =>
            {
                key = OrderedTable.Normalize(key);
                if (set.Table.Has(key))
                {
                    result.Table.Delete(key);
                }
                else
                {
                    result.Table.Set(key, key);
                }

                return true;
            });
            return result;
        });
        Method(sp, "isSubsetOf", 1, (t, a) =>
        {
            var set = ThisSet(t, "isSubsetOf");
            var other = GetSetRecord(A(a, 0));
            if (set.Table.Count > other.Size)
            {
                return false;
            }

            var result = true;
            ForEachEntry(set.Table, (key, _) => result = result && ToBoolean(other.Has.Call(other.Set, [key])), () => !result);
            return result;
        });
        Method(sp, "isSupersetOf", 1, (t, a) =>
        {
            var set = ThisSet(t, "isSupersetOf");
            var other = GetSetRecord(A(a, 0));
            return set.Table.Count >= other.Size && IterateSetLikeKeys(other, key => set.Table.Has(OrderedTable.Normalize(key)));
        });
        Method(sp, "isDisjointFrom", 1, (t, a) =>
        {
            var set = ThisSet(t, "isDisjointFrom");
            var other = GetSetRecord(A(a, 0));
            if (set.Table.Count <= other.Size)
            {
                var result = true;
                ForEachEntry(set.Table, (key, _) => result = result && !ToBoolean(other.Has.Call(other.Set, [key])), () => !result);
                return result;
            }

            return IterateSetLikeKeys(other, key => !set.Table.Has(OrderedTable.Normalize(key)));
        });
    }

    /// <summary>The getter of a constructor's Symbol.species: returns this.</summary>
    private void SpeciesGetter(JsObject constructor) => Getter(constructor, JsSymbol.Species, "[Symbol.species]", t => t);

    /// <summary>AddEntriesFromIterable with the map's own <c>set</c> as the adder.</summary>
    private void AddEntriesFromIterable(JsObject target, object iterable)
    {
        var adder = Get(target, "set") as JsFunction ?? throw TypeError("'set' returned for property 'set' of object '#<Map>' is not a function");
        var record = Iteration.GetIterator(iterable);
        while (Iteration.Step(record))
        {
            try
            {
                if (record.Value is not JsObject entry)
                {
                    throw TypeError($"Iterator value {ToDisplay(record.Value)} is not an entry object");
                }

                adder.Call(target, [Get(entry, "0"), Get(entry, "1")]);
            }
            catch (JsThrow)
            {
                Iteration.CloseOnThrow(record);
                throw;
            }
        }
    }

    /// <summary>Calls <paramref name="action"/> for every live entry, also those added while it runs, until <paramref name="stop"/>.</summary>
    private void ForEachEntry(OrderedTable table, Action<object, object> action, Func<bool>? stop = null)
    {
        var cursor = new CollectionIterator(IteratorPrototype, table, "entries");
        while (cursor.Index < table.Keys.Count && stop?.Invoke() != true)
        {
            var i = cursor.Index++;
            if (!OrderedTable.IsRemoved(table.Keys[i]))
            {
                action(table.Keys[i], table.Values[i]);
            }
        }

        cursor.Table = null;
    }

    private void SetUpCollectionIterator(JsObject prototype, string tag)
    {
        Method(prototype, "next", 0, (t, _) =>
        {
            if (t is not CollectionIterator iterator || !ReferenceEquals(iterator.Origin, prototype))
            {
                throw TypeError($"Method {tag}.prototype.next called on incompatible receiver {ToDisplay(t)}");
            }

            if (iterator.Table is not { } table)
            {
                return IterResult(Undefined.Value, true);
            }

            while (iterator.Index < table.Keys.Count)
            {
                var i = iterator.Index++;
                if (OrderedTable.IsRemoved(table.Keys[i]))
                {
                    continue;
                }

                return iterator.Kind switch
                {
                    "keys" => IterResult(table.Keys[i], false),
                    "values" => IterResult(table.Values[i], false),
                    _ => IterResult(MakeArray([table.Keys[i], table.Values[i]]), false),
                };
            }

            iterator.Table = null;
            return IterResult(Undefined.Value, true);
        });
        prototype.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot(tag, PropertyFlags.Configurable));
    }

    /// <summary>A Set Record (ES2025, 24.2.1.2): the set-like object, its size, has and keys.</summary>
    private sealed record SetRecord(JsObject Set, double Size, JsFunction Has, JsFunction Keys);

    private static SetRecord GetSetRecord(object value)
    {
        if (value is not JsObject o)
        {
            throw TypeError($"{ToDisplay(value)} is not an object");
        }

        var rawSize = Get(o, "size");
        var numSize = ToNumber(rawSize);
        if (double.IsNaN(numSize))
        {
            throw TypeError("The 'size' property must be a number");
        }

        var size = Math.Truncate(numSize);
        if (size < 0)
        {
            throw RangeError("'size' must be non-negative");
        }

        var has = Get(o, "has") as JsFunction ?? throw TypeError("The 'has' property must be a function");
        var keys = Get(o, "keys") as JsFunction ?? throw TypeError("The 'keys' property must be a function");
        return new SetRecord(o, size, has, keys);
    }

    /// <summary>Walks the keys() iterator of a set-like until <paramref name="visit"/> says false; then closes it and returns false.</summary>
    private static bool IterateSetLikeKeys(SetRecord other, Func<object, bool> visit)
    {
        if (other.Keys.Call(other.Set, []) is not JsObject iterator)
        {
            throw TypeError("The keys() result must be an object");
        }

        var next = Get(iterator, "next");
        var record = new IteratorRecord(iterator, next);
        while (true)
        {
            if (next is not JsFunction nextFunction)
            {
                throw TypeError($"{ToDisplay(next)} is not a function");
            }

            if (nextFunction.Call(iterator, []) is not JsObject result)
            {
                throw TypeError("Iterator result is not an object");
            }

            if (ToBoolean(Get(result, "done")))
            {
                return true;
            }

            if (!visit(Get(result, "value")))
            {
                Iteration.Close(record);
                return false;
            }
        }
    }

    /// <summary>GroupBy (ES2025, 7.3.35): the groups in first-seen order; property keys or SameValueZero keys.</summary>
    private List<(object Key, List<object> Items)> GroupBy(object items, object callback, bool keyIsProperty)
    {
        RequireObjectCoercible(items);
        var function = callback as JsFunction ?? throw TypeError($"{ToDisplay(callback)} is not a function");
        var groups = new OrderedTable();
        var order = new List<(object Key, List<object> Items)>();
        var record = Iteration.GetIterator(items);
        double k = 0;
        while (Iteration.Step(record))
        {
            var value = record.Value;
            object key;
            try
            {
                key = function.Call(Undefined.Value, [value, k]);
                key = keyIsProperty ? ToPropertyKey(key) : OrderedTable.Normalize(key);
            }
            catch (JsThrow)
            {
                Iteration.CloseOnThrow(record);
                throw;
            }

            if (groups.TryGet(key, out var index))
            {
                order[(int)(double)index].Items.Add(value);
            }
            else
            {
                groups.Set(key, (double)order.Count);
                order.Add((key, [value]));
            }

            k++;
        }

        return order;
    }
}
