using System.Globalization;

namespace ManagedWebEngine.Script.IL;

/// <summary>An Iterator Record: the iterator, its next method and whether it is done (exhausted, or its next threw).</summary>
internal sealed class IteratorRecord(JsObject iterator, object nextMethod)
{
    public JsObject Iterator { get; } = iterator;

    public object NextMethod { get; } = nextMethod;

    public bool Done;

    /// <summary>The value of the last <see cref="Iteration.Step"/>.</summary>
    public object Value = Undefined.Value;
}

/// <summary>The iterator protocol (ECMA-262 7.4) and what the compiled code builds on it: for-of, spread, destructuring and rest.</summary>
internal static class Iteration
{
    private static Realm R => Operations.CurrentRealm!;

    /// <summary>GetIterator(value, sync).</summary>
    public static IteratorRecord GetIterator(object value)
    {
        var method = Operations.GetMethod(value, JsSymbol.Iterator)
            ?? throw Operations.TypeError($"{Operations.ToDisplay(value)} is not iterable");
        return GetIteratorFromMethod(value, method);
    }

    public static IteratorRecord GetIteratorFromMethod(object value, JsFunction method)
    {
        if (method.Call(value, []) is not JsObject iterator)
        {
            throw Operations.TypeError("Result of the Symbol.iterator method is not an object");
        }

        return new IteratorRecord(iterator, Operations.Get(iterator, "next"));
    }

    /// <summary>IteratorStepValue: false when the iterator is done; else the value is in <see cref="IteratorRecord.Value"/>.</summary>
    public static bool Step(IteratorRecord record) => StepCore(record, readValue: true);

    /// <summary>IteratorStep: as <see cref="Step"/>, but the result's value is not read.</summary>
    public static bool StepWithoutValue(IteratorRecord record) => StepCore(record, readValue: false);

    private static bool StepCore(IteratorRecord record, bool readValue)
    {
        if (record.Done)
        {
            return false;
        }

        try
        {
            if (record.NextMethod is not JsFunction next)
            {
                throw Operations.TypeError($"{Operations.ToDisplay(record.NextMethod)} is not a function");
            }

            if (next.Call(record.Iterator, []) is not JsObject result)
            {
                throw Operations.TypeError("Iterator result is not an object");
            }

            if (Operations.ToBoolean(Operations.Get(result, "done")))
            {
                record.Done = true;
                record.Value = Undefined.Value;
                return false;
            }

            record.Value = readValue ? Operations.Get(result, "value") : Undefined.Value;
            return true;
        }
        catch
        {
            record.Done = true;
            throw;
        }
    }

    /// <summary>The next value for a destructuring element: undefined once the iterator is done.</summary>
    public static object StepOrUndefined(IteratorRecord record) => Step(record) ? record.Value : Undefined.Value;

    /// <summary>An elision of an array pattern: one step, its value unused.</summary>
    public static void Skip(IteratorRecord record) => Step(record);

    /// <summary>IteratorClose with a normal completion (break, return, the end of a destructuring): errors of return() propagate.</summary>
    public static void Close(IteratorRecord record)
    {
        if (record.Done)
        {
            return;
        }

        record.Done = true;
        if (Operations.GetMethod(record.Iterator, "return") is { } returnMethod
            && returnMethod.Call(record.Iterator, []) is not JsObject)
        {
            throw Operations.TypeError("Iterator result is not an object");
        }
    }

    /// <summary>IteratorClose with a throw completion: the original exception wins, errors of return() are dropped.</summary>
    public static void CloseOnThrow(IteratorRecord record)
    {
        if (record.Done)
        {
            return;
        }

        record.Done = true;
        try
        {
            Operations.GetMethod(record.Iterator, "return")?.Call(record.Iterator, []);
        }
        catch (JsThrow)
        {
        }
    }

    /// <summary>Marks the record done without calling return(): a limit or an internal error unwinds, no script may run.</summary>
    public static void Abandon(IteratorRecord record) => record.Done = true;

    /// <summary>The rest element of an array pattern: the remaining values in a new array.</summary>
    public static object Rest(IteratorRecord record)
    {
        var array = new JsArray(R.ArrayPrototype);
        while (Step(record))
        {
            R.Tick();
            array.Items.Add(record.Value);
        }

        return array;
    }

    /// <summary>IteratorToList over GetIterator(value).</summary>
    public static List<object> ToList(object value)
    {
        var record = GetIterator(value);
        var list = new List<object>();
        while (Step(record))
        {
            R.Tick();
            list.Add(record.Value);
        }

        return list;
    }

    /// <summary>A spread element of an array literal or of arguments: appends every value of the iterable.</summary>
    public static void AppendSpread(List<object> list, object iterable)
    {
        var record = GetIterator(iterable);
        while (Step(record))
        {
            R.Tick();
            list.Add(record.Value);
        }
    }

    public static List<object> NewList() => [];

    public static void Append(List<object> list, object value) => list.Add(value);

    public static object[] ToArguments(List<object> list) => [.. list];

    public static object ListToArray(List<object> list)
    {
        var array = new JsArray(R.ArrayPrototype);
        array.Items.AddRange(list);
        return array;
    }

    /// <summary>The rest parameter: the arguments from <paramref name="start"/> on, in a new array.</summary>
    public static object RestArguments(object[] arguments, int start)
    {
        var array = new JsArray(R.ArrayPrototype);
        if (start < arguments.Length)
        {
            array.Items.AddRange(arguments[start..]);
        }

        return array;
    }

    /// <summary>CopyDataProperties: the own enumerable properties of <paramref name="source"/>, except the excluded keys.</summary>
    public static void CopyDataProperties(JsObject target, object source, object[] excluded)
    {
        if (source is null or Undefined)
        {
            return;
        }

        var from = Operations.ToObject(source);
        foreach (var key in from.OwnPropertyKeys().ToList())
        {
            if (excluded.Any(e => Equals(e, key)))
            {
                continue;
            }

            if (from.GetOwnKey(key) is { } slot && (slot.Flags & PropertyFlags.Enumerable) != 0)
            {
                target.DefineOwnKey(key, new PropertySlot(Operations.Get(from, key), PropertyFlags.All));
            }
        }
    }

    /// <summary>An object spread <c>{...source}</c>.</summary>
    public static void SpreadObject(JsObject target, object source) => CopyDataProperties(target, source, []);

    /// <summary>The rest element of an object pattern: a new object with the properties not named before it.</summary>
    public static object ObjectRest(object source, object[] excluded)
    {
        var result = new JsObject(R.ObjectPrototype);
        CopyDataProperties(result, source, excluded);
        return result;
    }

    internal static string Index(int i) => i.ToString(CultureInfo.InvariantCulture);
}
