using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The helpers compiled code calls: traps, the call depth and interrupt checks, bounds-checked memory and table access,
/// segments, and the numeric operations whose semantics the CLR's opcodes do not give directly. Small ones are inlined
/// by RyuJIT into the compiled functions.
/// </summary>
internal static unsafe partial class Ops
{
    /// <summary>The deepest WebAssembly call stack of a thread, over all instances.</summary>
    public const int MaximumDepth = 20000;

    /// <summary>
    /// The stack every WebAssembly frame keeps free below itself: for the next small frame (at most
    /// <see cref="LargeFrameBytes"/>), host callbacks, the runtime's helpers and throwing the exhaustion error.
    /// </summary>
    public const int ReservedStackBytes = 256 * 1024;

    /// <summary>A function whose estimated frame is larger is entered through a small wrapper that checks the stack for it first.</summary>
    public const int LargeFrameBytes = 16 * 1024;

    // The call depth and the stack guard belong to the thread, not to an instance: calls between instances (imports,
    // shared tables) go straight from frame to frame, and a trap unwinds them all. WasmFunction.Invoke, the only way in
    // from the host, saves the depth and restores it however the call ends.
    [ThreadStatic]
    private static int t_depth;

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Trap(WasmTrapKind kind) => throw new WasmRuntimeError(kind);

    // call_indirect outside its table: the kind of every table access out of bounds, in the spec tests' wording.
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void UndefinedElement() => throw new WasmRuntimeError(WasmTrapKind.TableOutOfBounds, "undefined element");

    /// <summary>throw: the payload arrives boxed (as a function's several results), in the order of the tag's parameters.</summary>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void Throw(Instance instance, int tag, object?[] payload)
    {
        var thrown = instance.Tags[tag];
        var parameters = thrown.Type.Type.Parameters;
        var values = new WasmValue[payload.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Values.FromBoxed(parameters[i], payload[i]);
        }

        throw new WasmTagException(thrown, values);
    }

    /// <summary>throw_ref: throws the caught exception again; a null exnref traps.</summary>
    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void ThrowRef(object? exception)
    {
        if (exception is null)
        {
            throw new WasmRuntimeError(WasmTrapKind.NullReference, "null exception reference");
        }

        throw (WasmTagException)exception;
    }

    /// <summary>The payload of a caught exception, boxed in the order of its tag's parameters.</summary>
    public static object?[] CatchPayload(WasmTagException exception)
    {
        var payload = exception.Payload;
        var boxed = new object?[payload.Count];
        for (var i = 0; i < boxed.Length; i++)
        {
            var value = payload[i];
            boxed[i] = value.Type.IsReference ? value.AsReference() : Values.Box(value.Type, value.Bits);
        }

        return boxed;
    }

    // The lowest address the next frame may reach (stack bottom + reserve); nuint.MaxValue when the bottom is unknown,
    // so every call takes the slow path and asks the runtime instead.
    [ThreadStatic]
    private static nuint t_guard;

    [ThreadStatic]
    private static bool t_guardKnown;

    [ThreadStatic]
    private static bool t_prepared;

    public static int Depth
    {
        get => t_depth;
        set => t_depth = value;
    }

    /// <summary>Asks the stack bounds of the calling thread once; called on every way in from the host.</summary>
    public static void PrepareThread()
    {
        if (t_prepared)
        {
            return;
        }

        var low = StackBounds.QueryLowestAddress();
        t_guardKnown = low != 0;
        t_guard = t_guardKnown ? low + ReservedStackBytes : nuint.MaxValue;
        t_prepared = true;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Enter(Instance instance)
    {
        byte probe;
        var depth = ++t_depth;
        if (depth > MaximumDepth || (nuint)(&probe) < t_guard || instance.Interrupt.IsRequested)
        {
            CheckEnter(instance, 0);
        }
    }

    /// <summary>The wrapper of a function with a large frame: checks that the frame and the reserve still fit before the body runs.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void EnterLarge(Instance instance, int frameBytes)
    {
        ++t_depth;
        CheckEnter(instance, frameBytes);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckEnter(Instance instance, int frameBytes)
    {
        byte probe;
        var stack = (nuint)(&probe);
        var exhausted = t_depth > MaximumDepth || (t_guardKnown
            ? stack < t_guard + (nuint)frameBytes
            : !RuntimeHelpers.TryEnsureSufficientExecutionStack() || frameBytes > 64 * 1024);
        if (exhausted)
        {
            throw new WasmExhaustionError();
        }

        if (instance.Interrupt.IsRequested)
        {
            throw new WasmInterruptedError();
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Leave() => t_depth--;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void LoopCheck(Instance instance)
    {
        if (instance.Interrupt.IsRequested)
        {
            throw new WasmInterruptedError();
        }
    }

    // Memory access: the effective address is a 33-bit number (u32 address + u32 offset), checked against the length.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte* Address(Memory memory, int address, long offset, int size)
    {
        var effective = (uint)address + (ulong)offset;
        if (effective + (ulong)size > (ulong)memory.Length)
        {
            Trap(WasmTrapKind.MemoryOutOfBounds);
        }

        return memory.Base + effective;
    }

    public static int I32Load(Memory m, int a, long o) => Unsafe.ReadUnaligned<int>(Address(m, a, o, 4));
    public static long I64Load(Memory m, int a, long o) => Unsafe.ReadUnaligned<long>(Address(m, a, o, 8));
    public static float F32Load(Memory m, int a, long o) => Unsafe.ReadUnaligned<float>(Address(m, a, o, 4));
    public static double F64Load(Memory m, int a, long o) => Unsafe.ReadUnaligned<double>(Address(m, a, o, 8));
    public static int I32Load8S(Memory m, int a, long o) => *(sbyte*)Address(m, a, o, 1);
    public static int I32Load8U(Memory m, int a, long o) => *Address(m, a, o, 1);
    public static int I32Load16S(Memory m, int a, long o) => Unsafe.ReadUnaligned<short>(Address(m, a, o, 2));
    public static int I32Load16U(Memory m, int a, long o) => Unsafe.ReadUnaligned<ushort>(Address(m, a, o, 2));
    public static long I64Load8S(Memory m, int a, long o) => *(sbyte*)Address(m, a, o, 1);
    public static long I64Load8U(Memory m, int a, long o) => *Address(m, a, o, 1);
    public static long I64Load16S(Memory m, int a, long o) => Unsafe.ReadUnaligned<short>(Address(m, a, o, 2));
    public static long I64Load16U(Memory m, int a, long o) => Unsafe.ReadUnaligned<ushort>(Address(m, a, o, 2));
    public static long I64Load32S(Memory m, int a, long o) => Unsafe.ReadUnaligned<int>(Address(m, a, o, 4));
    public static long I64Load32U(Memory m, int a, long o) => Unsafe.ReadUnaligned<uint>(Address(m, a, o, 4));
    public static void I32Store(Memory m, int a, int v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 4), v);
    public static void I64Store(Memory m, int a, long v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 8), v);
    public static void F32Store(Memory m, int a, float v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 4), v);
    public static void F64Store(Memory m, int a, double v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 8), v);
    public static void I32Store8(Memory m, int a, int v, long o) => *Address(m, a, o, 1) = (byte)v;
    public static void I32Store16(Memory m, int a, int v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 2), (short)v);
    public static void I64Store8(Memory m, int a, long v, long o) => *Address(m, a, o, 1) = (byte)v;
    public static void I64Store16(Memory m, int a, long v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 2), (short)v);
    public static void I64Store32(Memory m, int a, long v, long o) => Unsafe.WriteUnaligned(Address(m, a, o, 4), (int)v);

    // Atomics (threads): sequentially consistent through Interlocked and Volatile on the native memory. Every atomic
    // access traps when its effective address is outside the memory or not a multiple of its size. Sub-word and 64-bit
    // read-modify-write operations are compare-exchange loops; results are the old value, zero-extended.

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static byte* AtomicAddress(Memory memory, int address, long offset, int size)
    {
        var pointer = Address(memory, address, offset, size);
        if (((uint)address + (ulong)offset) % (uint)size != 0)
        {
            Trap(WasmTrapKind.UnalignedAtomic);
        }

        return pointer;
    }

    private static ulong AtomicRead(byte* p, int size) => size switch
    {
        1 => Volatile.Read(ref *p),
        2 => Volatile.Read(ref *(ushort*)p),
        4 => Volatile.Read(ref *(uint*)p),
        _ => (ulong)Interlocked.Read(ref *(long*)p),
    };

    private static ulong AtomicCompareExchange(byte* p, int size, ulong expected, ulong replacement) => size switch
    {
        1 => Interlocked.CompareExchange(ref *p, (byte)replacement, (byte)expected),
        2 => Interlocked.CompareExchange(ref *(ushort*)p, (ushort)replacement, (ushort)expected),
        4 => Interlocked.CompareExchange(ref *(uint*)p, (uint)replacement, (uint)expected),
        _ => Interlocked.CompareExchange(ref *(ulong*)p, replacement, expected),
    };

    private static ulong AtomicReadModifyWrite(byte* p, int size, ulong operand, int operation)
    {
        while (true)
        {
            var old = AtomicRead(p, size);
            var value = operation switch
            {
                0 => old + operand,
                1 => old - operand,
                2 => old & operand,
                3 => old | operand,
                4 => old ^ operand,
                _ => operand,
            };
            var mask = size == 8 ? ulong.MaxValue : (1UL << (size * 8)) - 1;
            if (AtomicCompareExchange(p, size, old, value & mask) == old)
            {
                return old;
            }
        }
    }

    public static int I32AtomicLoad(Memory m, int a, long o, int size) => (int)AtomicRead(AtomicAddress(m, a, o, size), size);

    public static long I64AtomicLoad(Memory m, int a, long o, int size) => (long)AtomicRead(AtomicAddress(m, a, o, size), size);

    public static void I32AtomicStore(Memory m, int a, int v, long o, int size) =>
        AtomicReadModifyWrite(AtomicAddress(m, a, o, size), size, (uint)v, 5);

    public static void I64AtomicStore(Memory m, int a, long v, long o, int size) =>
        AtomicReadModifyWrite(AtomicAddress(m, a, o, size), size, (ulong)v, 5);

    public static int I32AtomicRmw(Memory m, int a, int v, long o, int size, int operation) =>
        (int)AtomicReadModifyWrite(AtomicAddress(m, a, o, size), size, (uint)v, operation);

    public static long I64AtomicRmw(Memory m, int a, long v, long o, int size, int operation) =>
        (long)AtomicReadModifyWrite(AtomicAddress(m, a, o, size), size, (ulong)v, operation);

    public static int I32AtomicCmpxchg(Memory m, int a, int expected, int replacement, long o, int size)
    {
        var mask = size == 4 ? uint.MaxValue : (1U << (size * 8)) - 1;
        return (int)AtomicCompareExchange(AtomicAddress(m, a, o, size), size, (uint)expected & mask, (uint)replacement & mask);
    }

    public static long I64AtomicCmpxchg(Memory m, int a, long expected, long replacement, long o, int size)
    {
        var mask = size == 8 ? ulong.MaxValue : (1UL << (size * 8)) - 1;
        return (long)AtomicCompareExchange(AtomicAddress(m, a, o, size), size, (ulong)expected & mask, (ulong)replacement & mask);
    }

    public static void AtomicFence() => Interlocked.MemoryBarrier();

    /// <summary>memory.atomic.notify: wakes at most <paramref name="count"/> waiters of the address, oldest first; returns how many woke.</summary>
    public static int AtomicNotify(Memory m, int a, int count, long o)
    {
        AtomicAddress(m, a, o, 4);
        if (!m.Type.Shared)
        {
            return 0;
        }

        var effective = (uint)a + (ulong)o;
        // The memory's own waiters first (they waited before the host set its list), then the host's.
        var woken = NotifyOwn(m, effective, count);
        return woken < (uint)count && m.WaiterList is { } list ? woken + list.Notify((long)effective, (int)Math.Min((uint)count - (uint)woken, int.MaxValue)) : woken;
    }

    private static int NotifyOwn(Memory m, ulong effective, int count)
    {
        lock (m.WaitLock)
        {
            if (!m.Waiters.TryGetValue(effective, out var waiters))
            {
                return 0;
            }

            var woken = (int)Math.Min((uint)count, (uint)waiters.Count);
            for (var i = 0; i < woken; i++)
            {
                waiters[i].Notified = true;
            }

            waiters.RemoveRange(0, woken);
            if (waiters.Count == 0)
            {
                m.Waiters.Remove(effective);
            }

            Monitor.PulseAll(m.WaitLock);
            return woken;
        }
    }

    public static int AtomicWait32(Instance instance, int a, int expected, long timeout, long o) =>
        AtomicWait(instance, a, (uint)expected, timeout, o, 4);

    public static int AtomicWait64(Instance instance, int a, long expected, long timeout, long o) =>
        AtomicWait(instance, a, (ulong)expected, timeout, o, 8);

    /// <summary>
    /// memory.atomic.wait32/wait64: 0 when notified, 1 when the value differs from <paramref name="expected"/>, 2 on timeout
    /// (in nanoseconds; negative waits forever). Traps on an unshared memory and on a thread that may not block. The wait
    /// checks the instance's interrupt every 50 ms, so a script timeout or a terminated worker ends it.
    /// </summary>
    private static int AtomicWait(Instance instance, int a, ulong expected, long timeout, long o, int size)
    {
        var m = instance.Memory0!;
        var pointer = AtomicAddress(m, a, o, size);
        if (!m.Type.Shared)
        {
            Trap(WasmTrapKind.ExpectedSharedMemory);
        }

        if (!WasmThread.MayBlock)
        {
            Trap(WasmTrapKind.WaitNotAllowed);
        }

        var effective = (uint)a + (ulong)o;
        var deadline = timeout < 0 ? long.MaxValue : System.Diagnostics.Stopwatch.GetTimestamp()
            + (long)Math.Min(timeout / 1e9 * System.Diagnostics.Stopwatch.Frequency, long.MaxValue / 2);
        if (m.WaiterList is { } list)
        {
            return AtomicWait(instance, list, (long)effective, pointer, expected, size, deadline);
        }

        lock (m.WaitLock)
        {
            if (AtomicRead(pointer, size) != expected)
            {
                return 1;
            }

            var waiter = new Memory.Waiter();
            if (!m.Waiters.TryGetValue(effective, out var waiters))
            {
                m.Waiters[effective] = waiters = [];
            }

            waiters.Add(waiter);
            try
            {
                while (!waiter.Notified)
                {
                    var left = deadline - System.Diagnostics.Stopwatch.GetTimestamp();
                    if (left <= 0)
                    {
                        return 2;
                    }

                    if (instance.Interrupt.IsRequested)
                    {
                        throw new WasmInterruptedError();
                    }

                    var milliseconds = (int)Math.Clamp(left * 1000 / System.Diagnostics.Stopwatch.Frequency, 1, 50);
                    Monitor.Wait(m.WaitLock, milliseconds);
                }

                return 0;
            }
            finally
            {
                if (!waiter.Notified)
                {
                    waiters.Remove(waiter);
                    if (waiters.Count == 0)
                    {
                        m.Waiters.Remove(effective);
                    }
                }
            }
        }
    }

    /// <summary>
    /// A wait in the host's waiter list (JavaScript's Atomics on the same bytes): the waiter is added before the value is
    /// compared, so a store and notify after the comparison always reach it. A notify can therefore pick this waiter between
    /// adding and comparing (or just as it times out or is interrupted); a waiter that leaves without having been woken passes
    /// such a notify on to the next waiter, so the notify wakes as many waiters as it counted.
    /// </summary>
    private static int AtomicWait(Instance instance, IWasmWaiterList list, long address, byte* pointer, ulong expected, int size, long deadline)
    {
        var waiter = list.Add(address);
        var woken = false;
        try
        {
            if (AtomicRead(pointer, size) != expected)
            {
                return 1;
            }

            while (true)
            {
                var left = deadline - System.Diagnostics.Stopwatch.GetTimestamp();
                if (left <= 0)
                {
                    return 2;
                }

                if (instance.Interrupt.IsRequested)
                {
                    throw new WasmInterruptedError();
                }

                if (list.Wait(waiter, (int)Math.Clamp(left * 1000 / System.Diagnostics.Stopwatch.Frequency, 1, 50)))
                {
                    woken = true;
                    return 0;
                }
            }
        }
        finally
        {
            if (list.Remove(address, waiter) && !woken)
            {
                list.Notify(address, 1);
            }
        }
    }

    public static int MemorySize(Memory m) => (int)m.Pages;

    public static int MemoryGrow(Memory m, int delta) => (int)m.Grow((uint)delta);

    private static void CheckRange(ulong start, uint length, ulong size, WasmTrapKind kind)
    {
        if (start + length > size)
        {
            Trap(kind);
        }
    }

    public static void MemoryInit(Instance instance, int segment, int destination, int source, int length)
    {
        var data = instance.Data[segment];
        var memory = instance.Memory0!;
        CheckRange((uint)source, (uint)length, (ulong)data.Length, WasmTrapKind.MemoryOutOfBounds);
        CheckRange((uint)destination, (uint)length, (ulong)memory.Length, WasmTrapKind.MemoryOutOfBounds);
        data.AsSpan((int)(uint)source, (int)(uint)length).CopyTo(new Span<byte>(memory.Base + (uint)destination, (int)(uint)length));
    }

    public static void DataDrop(Instance instance, int segment) => instance.Data[segment] = [];

    public static void MemoryCopy(Memory m, int destination, int source, int length)
    {
        CheckRange((uint)source, (uint)length, (ulong)m.Length, WasmTrapKind.MemoryOutOfBounds);
        CheckRange((uint)destination, (uint)length, (ulong)m.Length, WasmTrapKind.MemoryOutOfBounds);
        Buffer.MemoryCopy(m.Base + (uint)source, m.Base + (uint)destination, (uint)length, (uint)length);
    }

    public static void MemoryFill(Memory m, int destination, int value, int length)
    {
        CheckRange((uint)destination, (uint)length, (ulong)m.Length, WasmTrapKind.MemoryOutOfBounds);
        NativeMemoryFill(m.Base + (uint)destination, (uint)length, (byte)value);
    }

    private static void NativeMemoryFill(byte* start, uint length, byte value) =>
        System.Runtime.InteropServices.NativeMemory.Fill(start, length, value);

    // Tables.

    public static object? TableGet(Table t, int index)
    {
        var elements = t.Elements;
        if ((uint)index >= (uint)elements.Length)
        {
            Trap(WasmTrapKind.TableOutOfBounds);
        }

        return elements[index];
    }

    public static void TableSet(Table t, int index, object? value)
    {
        var elements = t.Elements;
        if ((uint)index >= (uint)elements.Length)
        {
            Trap(WasmTrapKind.TableOutOfBounds);
        }

        elements[index] = value;
    }

    public static int TableSize(Table t) => t.Elements.Length;

    public static int TableGrow(Table t, object? initial, int delta) => (int)t.Grow((uint)delta, initial);

    public static void TableFill(Table t, int index, object? value, int length)
    {
        CheckRange((uint)index, (uint)length, (ulong)t.Elements.Length, WasmTrapKind.TableOutOfBounds);
        Array.Fill(t.Elements, value, index, length);
    }

    public static void TableCopy(Table destination, Table source, int d, int s, int length)
    {
        CheckRange((uint)s, (uint)length, (ulong)source.Elements.Length, WasmTrapKind.TableOutOfBounds);
        CheckRange((uint)d, (uint)length, (ulong)destination.Elements.Length, WasmTrapKind.TableOutOfBounds);
        Array.Copy(source.Elements, s, destination.Elements, d, length);
    }

    public static void TableInit(Instance instance, int table, int segment, int d, int s, int length)
    {
        var elements = instance.Elements[segment];
        var target = instance.Tables[table];
        CheckRange((uint)s, (uint)length, (ulong)elements.Length, WasmTrapKind.TableOutOfBounds);
        CheckRange((uint)d, (uint)length, (ulong)target.Elements.Length, WasmTrapKind.TableOutOfBounds);
        Array.Copy(elements, s, target.Elements, d, length);
    }

    public static void ElemDrop(Instance instance, int segment) => instance.Elements[segment] = [];

    /// <summary>call_indirect: the element must be in the table, not null, and of the expected (canonical) type.</summary>
    public static Delegate ResolveIndirect(Table t, int index, Rtt expected)
    {
        var elements = t.Elements;
        if ((uint)index >= (uint)elements.Length)
        {
            UndefinedElement();
        }

        var function = elements[index] as WasmFunction;
        if (function is null)
        {
            Trap(WasmTrapKind.NullReference);
        }

        // The function's type must be a subtype of the expected one: equivalent types share their key (within a module one
        // string, across modules and with the host equal strings), declared subtypes are found along the supertypes.
        if (!ReferenceEquals(function.Rtt, expected) && !function.Rtt.IsSubtypeOf(expected))
        {
            Trap(WasmTrapKind.IndirectCallTypeMismatch);
        }

        return function.Typed;
    }

    /// <summary>call_ref's target: the function's typed delegate; a null reference traps.</summary>
    public static Delegate FunctionTarget(object? function)
    {
        if (function is null)
        {
            throw new WasmRuntimeError(WasmTrapKind.NullReference, "null function reference");
        }

        return ((WasmFunction)function).Typed;
    }

    /// <summary>ref.as_non_null: the reference itself; a null reference traps.</summary>
    public static object NonNull(object? reference) => reference ?? NullReference();

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object NullReference() => throw new WasmRuntimeError(WasmTrapKind.NullReference, "null reference");

    // Globals.

    public static int GlobalGetI32(Global g) => (int)g.Bits;
    public static long GlobalGetI64(Global g) => g.Bits;
    public static float GlobalGetF32(Global g) => BitConverter.Int32BitsToSingle((int)g.Bits);
    public static double GlobalGetF64(Global g) => BitConverter.Int64BitsToDouble(g.Bits);
    public static object? GlobalGetRef(Global g) => g.Reference;
    public static void GlobalSetI32(Global g, int v) => g.Bits = v;
    public static void GlobalSetI64(Global g, long v) => g.Bits = v;
    public static void GlobalSetF32(Global g, float v) => g.Bits = BitConverter.SingleToInt32Bits(v);
    public static void GlobalSetF64(Global g, double v) => g.Bits = BitConverter.DoubleToInt64Bits(v);
    public static void GlobalSetRef(Global g, object? v) => g.Reference = v;

    // Integer operations.

    public static int I32Clz(int x) => BitOperations.LeadingZeroCount((uint)x);
    public static int I32Ctz(int x) => BitOperations.TrailingZeroCount(x);
    public static int I32Popcnt(int x) => BitOperations.PopCount((uint)x);
    public static int I32Rotl(int x, int n) => (int)BitOperations.RotateLeft((uint)x, n);
    public static int I32Rotr(int x, int n) => (int)BitOperations.RotateRight((uint)x, n);
    public static long I64Clz(long x) => BitOperations.LeadingZeroCount((ulong)x);
    public static long I64Ctz(long x) => BitOperations.TrailingZeroCount(x);
    public static long I64Popcnt(long x) => BitOperations.PopCount((ulong)x);
    public static long I64Rotl(long x, long n) => (long)BitOperations.RotateLeft((ulong)x, (int)n);
    public static long I64Rotr(long x, long n) => (long)BitOperations.RotateRight((ulong)x, (int)n);
    public static int I32Shl(int x, int n) => x << n;
    public static int I32ShrS(int x, int n) => x >> n;
    public static int I32ShrU(int x, int n) => (int)((uint)x >> n);
    public static long I64Shl(long x, long n) => x << (int)n;
    public static long I64ShrS(long x, long n) => x >> (int)n;
    public static long I64ShrU(long x, long n) => (long)((ulong)x >> (int)n);

    public static int I32DivS(int a, int b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        if (b == -1 && a == int.MinValue)
        {
            Trap(WasmTrapKind.IntegerOverflow);
        }

        return a / b;
    }

    public static int I32DivU(int a, int b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        return (int)((uint)a / (uint)b);
    }

    public static int I32RemS(int a, int b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        return b == -1 ? 0 : a % b;
    }

    public static int I32RemU(int a, int b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        return (int)((uint)a % (uint)b);
    }

    public static long I64DivS(long a, long b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        if (b == -1 && a == long.MinValue)
        {
            Trap(WasmTrapKind.IntegerOverflow);
        }

        return a / b;
    }

    public static long I64DivU(long a, long b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        return (long)((ulong)a / (ulong)b);
    }

    public static long I64RemS(long a, long b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        return b == -1 ? 0 : a % b;
    }

    public static long I64RemU(long a, long b)
    {
        if (b == 0)
        {
            Trap(WasmTrapKind.IntegerDivideByZero);
        }

        return (long)((ulong)a % (ulong)b);
    }

    // Float operations: min and max propagate NaN (as an arithmetic NaN) and order -0 below +0; nearest rounds half to even.

    public static float F32Min(float a, float b) => float.IsNaN(a) || float.IsNaN(b) ? a + b : MathF.Min(a, b);
    public static float F32Max(float a, float b) => float.IsNaN(a) || float.IsNaN(b) ? a + b : MathF.Max(a, b);
    public static double F64Min(double a, double b) => double.IsNaN(a) || double.IsNaN(b) ? a + b : Math.Min(a, b);
    public static double F64Max(double a, double b) => double.IsNaN(a) || double.IsNaN(b) ? a + b : Math.Max(a, b);
    public static float F32Abs(float x) => MathF.Abs(x);
    public static double F64Abs(double x) => Math.Abs(x);
    public static float F32Neg(float x) => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(x) ^ int.MinValue);
    public static double F64Neg(double x) => BitConverter.Int64BitsToDouble(BitConverter.DoubleToInt64Bits(x) ^ long.MinValue);
    public static float F32Ceil(float x) => MathF.Ceiling(x);
    public static float F32Floor(float x) => MathF.Floor(x);
    public static float F32Trunc(float x) => MathF.Truncate(x);
    public static float F32Nearest(float x) => MathF.Round(x, MidpointRounding.ToEven);
    public static float F32Sqrt(float x) => MathF.Sqrt(x);
    public static float F32Copysign(float a, float b) => MathF.CopySign(a, b);
    public static double F64Ceil(double x) => Math.Ceiling(x);
    public static double F64Floor(double x) => Math.Floor(x);
    public static double F64Trunc(double x) => Math.Truncate(x);
    public static double F64Nearest(double x) => Math.Round(x, MidpointRounding.ToEven);
    public static double F64Sqrt(double x) => Math.Sqrt(x);
    public static double F64Copysign(double a, double b) => Math.CopySign(a, b);

    // Conversions. The trapping truncations trap on NaN (invalid conversion) and outside the target range (overflow).

    private static void CheckTruncation(double x, double lowerExclusive, double upperExclusive)
    {
        if (double.IsNaN(x))
        {
            Trap(WasmTrapKind.InvalidConversionToInteger);
        }

        if (!(x > lowerExclusive && x < upperExclusive))
        {
            Trap(WasmTrapKind.IntegerOverflow);
        }
    }

    public static int I32TruncF32S(float x)
    {
        CheckTruncation(x, -2147483904.0, 2147483648.0);
        return (int)x;
    }

    public static int I32TruncF32U(float x)
    {
        CheckTruncation(x, -1.0, 4294967296.0);
        return (int)(uint)x;
    }

    public static int I32TruncF64S(double x)
    {
        CheckTruncation(x, -2147483649.0, 2147483648.0);
        return (int)x;
    }

    public static int I32TruncF64U(double x)
    {
        CheckTruncation(x, -1.0, 4294967296.0);
        return (int)(uint)x;
    }

    public static long I64TruncF32S(float x)
    {
        CheckTruncation(x, -9223373136366403584.0, 9223372036854775808.0);
        return (long)x;
    }

    public static long I64TruncF32U(float x)
    {
        CheckTruncation(x, -1.0, 18446744073709551616.0);
        return (long)(ulong)x;
    }

    public static long I64TruncF64S(double x)
    {
        CheckTruncation(x, -9223372036854777856.0, 9223372036854775808.0);
        return (long)x;
    }

    public static long I64TruncF64U(double x)
    {
        CheckTruncation(x, -1.0, 18446744073709551616.0);
        return (long)(ulong)x;
    }

    public static int I32TruncSatF32S(float x) => float.IsNaN(x) ? 0 : x <= -2147483648f ? int.MinValue : x >= 2147483648f ? int.MaxValue : (int)x;
    public static int I32TruncSatF32U(float x) => float.IsNaN(x) || x <= 0 ? 0 : x >= 4294967296f ? -1 : (int)(uint)x;
    public static int I32TruncSatF64S(double x) => double.IsNaN(x) ? 0 : x <= -2147483648.0 ? int.MinValue : x >= 2147483647.0 ? int.MaxValue : (int)x;
    public static int I32TruncSatF64U(double x) => double.IsNaN(x) || x <= 0 ? 0 : x >= 4294967295.0 ? -1 : (int)(uint)x;
    public static long I64TruncSatF32S(float x) => float.IsNaN(x) ? 0 : x <= -9223372036854775808f ? long.MinValue : x >= 9223372036854775808f ? long.MaxValue : (long)x;
    public static long I64TruncSatF32U(float x) => float.IsNaN(x) || x <= 0 ? 0 : x >= 18446744073709551616f ? -1 : (long)(ulong)x;
    public static long I64TruncSatF64S(double x) => double.IsNaN(x) ? 0 : x <= -9223372036854775808.0 ? long.MinValue : x >= 9223372036854775808.0 ? long.MaxValue : (long)x;
    public static long I64TruncSatF64U(double x) => double.IsNaN(x) || x <= 0 ? 0 : x >= 18446744073709551616.0 ? -1 : (long)(ulong)x;

    public static float F32ConvertI32U(int x) => (uint)x;

    public static double F64ConvertI32U(int x) => (uint)x;

    // u64 to float with one rounding: halve with the lost bit kept sticky when the top bit is set.
    public static float F32ConvertI64U(long x) => x >= 0 ? x : (float)((x >>> 1) | (x & 1)) * 2f;

    public static double F64ConvertI64U(long x) => x >= 0 ? x : (double)((x >>> 1) | (x & 1)) * 2.0;

    public static int I32ReinterpretF32(float x) => BitConverter.SingleToInt32Bits(x);
    public static long I64ReinterpretF64(double x) => BitConverter.DoubleToInt64Bits(x);
    public static float F32ReinterpretI32(int x) => BitConverter.Int32BitsToSingle(x);
    public static double F64ReinterpretI64(long x) => BitConverter.Int64BitsToDouble(x);

    // Float constants the JIT must not see (FunctionCompiler.FloatConstant): it keeps a float constant as a double, which
    // quiets a signaling NaN, and it folds x - 0.0, x * 1.0, x / -1.0 and the like to x or -x, which keeps a signaling NaN
    // that WebAssembly's arithmetic must quiet. Not inlined, so the constant stays out of the JIT's sight.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float F32Constant(int bits) => BitConverter.Int32BitsToSingle(bits);

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static double F64Constant(long bits) => BitConverter.Int64BitsToDouble(bits);

    // f32.demote_f64 as a call: the JIT folds demote(promote(x)) to x, which keeps a signaling NaN.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static float F32DemoteF64(double x) => (float)x;
}
