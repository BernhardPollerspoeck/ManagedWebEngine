using System.Diagnostics;
using System.Numerics;
using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// Atomics (ECMAScript 2025, 25.4, #1469): the atomic operations on integer typed arrays (under the lock of a shared
/// buffer's block, so they are atomic across threads), wait, waitAsync, notify and pause. Atomics.wait blocks only where
/// the agent can block: not in the realm of a document (a window's main thread), as in browsers.
/// </summary>
internal sealed partial class Realm
{
    /// <summary>
    /// [[CanBlock]] of the realm's agent: false for the realm of a document and for an AudioWorkletGlobalScope, whose rendering
    /// thread may not block (Web Audio 1.32.1, #1511, as in Jint), true in a worker or without a document.
    /// </summary>
    private bool CanBlock => _options.Document is null && _options.AudioWorklet is null;

    private void SetUpAtomics()
    {
        var atomics = new JsObject(ObjectPrototype);
        GlobalObject.DefineOwn("Atomics", new PropertySlot(atomics, PropertyFlags.Writable | PropertyFlags.Configurable));
        Method(atomics, "add", 3, (_, a) => ReadModifyWrite(a, (x, y) => x + y, (x, y) => x + y));
        Method(atomics, "and", 3, (_, a) => ReadModifyWrite(a, (x, y) => x & y, (x, y) => x & y));
        Method(atomics, "compareExchange", 4, (_, a) => CompareExchange(a));
        Method(atomics, "exchange", 3, (_, a) => ReadModifyWrite(a, (_, y) => y, (_, y) => y));
        Method(atomics, "isLockFree", 1, (_, a) => ToIntegerOrInfinity(A(a, 0)) is 1 or 2 or 4 or 8);
        Method(atomics, "load", 2, (_, a) =>
        {
            var array = ValidateIntegerTypedArray(A(a, 0), waitable: false);
            var index = ValidateAtomicAccess(array, A(a, 1));
            RevalidateAtomicAccess(array, index);
            lock (GateOf(array.Buffer))
            {
                return Elements.Read(array.Buffer.Data, index, array.Kind);
            }
        });
        Method(atomics, "or", 3, (_, a) => ReadModifyWrite(a, (x, y) => x | y, (x, y) => x | y));
        Method(atomics, "store", 3, (_, a) =>
        {
            var array = ValidateIntegerTypedArray(A(a, 0), waitable: false);
            var index = ValidateAtomicAccess(array, A(a, 1));
            object value = Elements.IsBigInt(array.Kind) ? ToBigInt(A(a, 2)) : ToIntegerOrInfinity(A(a, 2)) + 0.0;
            RevalidateAtomicAccess(array, index);
            lock (GateOf(array.Buffer))
            {
                Elements.Write(array.Buffer.Data, index, array.Kind, value);
            }

            return value;
        });
        Method(atomics, "sub", 3, (_, a) => ReadModifyWrite(a, (x, y) => x - y, (x, y) => x - y));
        Method(atomics, "wait", 4, (_, a) => Wait(a, async: false));
        Method(atomics, "waitAsync", 4, (_, a) => Wait(a, async: true));
        Method(atomics, "notify", 3, (_, a) => Notify(a));
        Method(atomics, "xor", 3, (_, a) => ReadModifyWrite(a, (x, y) => x ^ y, (x, y) => x ^ y));
        Method(atomics, "pause", 0, (_, a) =>
        {
            var n = A(a, 0);
            if (n is not Undefined && (n is not double d || !double.IsFinite(d) || d != Math.Truncate(d)))
            {
                throw TypeError("Atomics.pause: the argument must be an integral Number");
            }

            Thread.SpinWait(1);
            return Undefined.Value;
        });
        atomics.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("Atomics", PropertyFlags.Configurable));
    }

    /// <summary>The lock of the atomic operations: the shared block's, or the buffer itself for an ArrayBuffer.</summary>
    private static object GateOf(JsArrayBuffer buffer) => buffer.Shared?.Gate ?? buffer;

    /// <summary>ValidateIntegerTypedArray: an in-bounds integer typed array; waitable: only Int32Array and BigInt64Array.</summary>
    private static JsTypedArray ValidateIntegerTypedArray(object value, bool waitable)
    {
        if (value is not JsTypedArray array)
        {
            throw TypeError("Atomics operations need an integer typed array");
        }

        if (array.IsOutOfBounds)
        {
            throw TypeError("Atomics operation on a detached or out-of-bounds typed array");
        }

        var valid = waitable
            ? array.Kind is ElementKind.Int32 or ElementKind.BigInt64
            : array.Kind is not (ElementKind.Uint8Clamped or ElementKind.Float16 or ElementKind.Float32 or ElementKind.Float64);
        return valid ? array : throw TypeError(waitable
            ? "Atomics.wait and notify need an Int32Array or BigInt64Array"
            : "Atomics operations need an integer typed array");
    }

    /// <summary>ValidateAtomicAccess: the byte index in the buffer of an index within the array's length.</summary>
    private static int ValidateAtomicAccess(JsTypedArray array, object requestIndex)
    {
        var length = array.Length;
        var index = ToIndex(requestIndex);
        if (index >= length)
        {
            throw RangeError("Invalid atomic access index");
        }

        return (int)index * array.ElementSize + array.ByteOffset;
    }

    /// <summary>RevalidateAtomicAccess: the value conversion may have detached or shrunk the buffer.</summary>
    private static void RevalidateAtomicAccess(JsTypedArray array, int byteIndex)
    {
        if (array.IsOutOfBounds)
        {
            throw TypeError("Atomics operation on a detached or out-of-bounds typed array");
        }

        if (byteIndex >= array.ByteOffset + array.ByteLength)
        {
            throw RangeError("Invalid atomic access index");
        }
    }

    /// <summary>AtomicReadModifyWrite: the old value; the operation works on the integer bits of the element.</summary>
    private static object ReadModifyWrite(object[] a, Func<int, int, int> op, Func<BigInteger, BigInteger, BigInteger> bigOp)
    {
        var array = ValidateIntegerTypedArray(A(a, 0), waitable: false);
        var index = ValidateAtomicAccess(array, A(a, 1));
        var big = Elements.IsBigInt(array.Kind);
        object value = big ? ToBigInt(A(a, 2)) : ToIntegerOrInfinity(A(a, 2));
        RevalidateAtomicAccess(array, index);
        var data = array.Buffer.Data;
        lock (GateOf(array.Buffer))
        {
            var old = Elements.Read(data, index, array.Kind);
            object result = big
                ? bigOp((BigInteger)old, (BigInteger)value)
                : (double)op(unchecked((int)(long)(double)old), ToInt32((double)value));
            Elements.Write(data, index, array.Kind, result);
            return old;
        }
    }

    /// <summary>Atomics.compareExchange: compares the element's bytes with those of the converted expected value.</summary>
    private static object CompareExchange(object[] a)
    {
        var array = ValidateIntegerTypedArray(A(a, 0), waitable: false);
        var index = ValidateAtomicAccess(array, A(a, 1));
        var big = Elements.IsBigInt(array.Kind);
        object expected = big ? ToBigInt(A(a, 2)) : ToIntegerOrInfinity(A(a, 2));
        object replacement = big ? ToBigInt(A(a, 3)) : ToIntegerOrInfinity(A(a, 3));
        RevalidateAtomicAccess(array, index);
        var size = array.ElementSize;
        var expectedBytes = new byte[8];
        Elements.Write(expectedBytes, 0, array.Kind, expected);
        var data = array.Buffer.Data;
        lock (GateOf(array.Buffer))
        {
            var old = Elements.Read(data, index, array.Kind);
            if (data.AsSpan(index, size).SequenceEqual(expectedBytes.AsSpan(0, size)))
            {
                Elements.Write(data, index, array.Kind, replacement);
            }

            return old;
        }
    }

    /// <summary>
    /// DoWait (25.4.3.14): Atomics.wait blocks the thread until a notify or the timeout ("ok", "timed-out", "not-equal");
    /// Atomics.waitAsync returns <c>{ async, value }</c> with a promise that a notify or the timeout settles.
    /// </summary>
    private object Wait(object[] a, bool async)
    {
        var array = ValidateIntegerTypedArray(A(a, 0), waitable: true);
        if (array.Buffer.Shared is not { } block)
        {
            throw TypeError("Atomics.wait needs a typed array over a SharedArrayBuffer");
        }

        var index = ValidateAtomicAccess(array, A(a, 1));
        object value = array.Kind == ElementKind.BigInt64 ? new BigInteger(unchecked((long)(ulong)(ToBigInt(A(a, 2)) & ulong.MaxValue)))
            : (double)ToInt32(A(a, 2));
        var q = ToNumber(A(a, 3));
        var timeout = double.IsNaN(q) ? double.PositiveInfinity : Math.Max(q, 0);
        if (!async && !CanBlock)
        {
            throw TypeError("Atomics.wait cannot be called in this context");
        }

        if (async)
        {
            return WaitAsync(block, index, array.Kind, value, timeout);
        }

        lock (block.Gate)
        {
            if (!Equals(Elements.Read(block.Data, index, array.Kind), value))
            {
                return "not-equal";
            }

            var waiter = new AtomicsWaiter(index, null);
            block.Waiters.Add(waiter);
            var start = Stopwatch.GetTimestamp();
            while (!waiter.Notified)
            {
                var left = timeout - Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (left <= 0)
                {
                    block.Waiters.Remove(waiter);
                    return "timed-out";
                }

                // In slices, so the realm's time limit and cancellation still stop a script that waits for ever.
                Monitor.Wait(block.Gate, TimeSpan.FromMilliseconds(Math.Min(left, 50)));
                if (!waiter.Notified)
                {
                    try
                    {
                        TickChecks();
                    }
                    catch
                    {
                        block.Waiters.Remove(waiter);
                        throw;
                    }
                }
            }

            return "ok";
        }
    }

    private JsObject WaitAsync(SharedBlock block, int index, ElementKind kind, object value, double timeout)
    {
        var result = new JsObject(ObjectPrototype);
        lock (block.Gate)
        {
            string? immediate = !Equals(Elements.Read(block.Data, index, kind), value) ? "not-equal" : timeout == 0 ? "timed-out" : null;
            if (immediate is not null)
            {
                result.DefineOwn("async", new PropertySlot(false, PropertyFlags.All));
                result.DefineOwn("value", new PropertySlot(immediate, PropertyFlags.All));
                return result;
            }

            var capability = NewPromiseCapability(_promiseConstructor);
            var timer = 0;
            var settled = false;
            // Settles the promise once, as a job of this realm (the notify may come from another thread).
            void Settle(string outcome) => QueueJob(() =>
            {
                if (settled)
                {
                    return;
                }

                settled = true;
                if (timer != 0)
                {
                    Host.ClearTimer(timer);
                }

                capability.Resolve.Call(Undefined.Value, [outcome]);
            });
            var waiter = new AtomicsWaiter(index, Settle);
            block.Waiters.Add(waiter);
            if (double.IsFinite(timeout))
            {
                timer = Host.SetTimer(new Callback(new PromiseJob(this, () =>
                {
                    lock (block.Gate)
                    {
                        if (!block.Waiters.Remove(waiter))
                        {
                            return;
                        }
                    }

                    timer = 0;
                    if (!settled)
                    {
                        settled = true;
                        capability.Resolve.Call(Undefined.Value, ["timed-out"]);
                    }
                })), timeout, false);
            }

            result.DefineOwn("async", new PropertySlot(true, PropertyFlags.All));
            result.DefineOwn("value", new PropertySlot(capability.Promise, PropertyFlags.All));
            return result;
        }
    }

    /// <summary>Atomics.notify: wakes up to count waiters on the index, in the order they started to wait; returns how many.</summary>
    private static object Notify(object[] a)
    {
        var array = ValidateIntegerTypedArray(A(a, 0), waitable: true);
        var index = ValidateAtomicAccess(array, A(a, 1));
        var count = A(a, 2) is Undefined ? double.PositiveInfinity : Math.Max(ToIntegerOrInfinity(A(a, 2)), 0);
        if (array.Buffer.Shared is not { } block)
        {
            return 0.0;
        }

        var woken = 0;
        lock (block.Gate)
        {
            for (var i = 0; i < block.Waiters.Count && woken < count;)
            {
                var waiter = block.Waiters[i];
                if (waiter.ByteIndex != index)
                {
                    i++;
                    continue;
                }

                block.Waiters.RemoveAt(i);
                waiter.Notified = true;
                waiter.Resolve?.Invoke("ok");
                woken++;
            }

            Monitor.PulseAll(block.Gate);
        }

        return (double)woken;
    }
}
