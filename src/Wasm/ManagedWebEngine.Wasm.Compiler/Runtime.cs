using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// A linear memory in a pinned managed array (#1253): the JS API's <c>Memory.buffer</c> is an ArrayBuffer over the same array,
/// so a memory reaches at most <see cref="MaximumPages"/> pages (just under 2 GiB, the largest array .NET allows). Compiled code
/// reads <see cref="Base"/> and <see cref="Length"/> on every access and checks the bounds before it touches a byte. Growing
/// allocates a new array and copies; the old one stays as it was (a JS buffer on it is detached by the binding).
/// A shared memory (threads, #1256, #1312) is used by instances on several threads: its pinned array is allocated at its
/// maximum up front (capped as above; the operating system backs its pages only once they are touched), so <see cref="Base"/>
/// never moves, and it grows only its <see cref="Length"/> (under a lock, published with a volatile write). Its JS buffer is a
/// SharedArrayBuffer over that array. Its waiters of memory.atomic.wait32/wait64 queue per address under
/// <see cref="WaitLock"/>, or in the host's <see cref="WaiterList"/> once it has one.
/// </summary>
internal sealed unsafe class Memory : IWasmMemory
{
    /// <summary>The most pages a memory can have here: whole pages that fit into the largest managed array.</summary>
    internal static readonly uint MaximumPages = (uint)(System.Array.MaxLength / WasmMemoryType.PageSize);

    private readonly ulong _maximumPages;

    public Memory(WasmMemoryType type)
    {
        Type = type;
        _maximumPages = Math.Min(type.Limits.Maximum ?? WasmMemoryType.MaximumPages, MaximumPages);
        if (type.Limits.Minimum > MaximumPages)
        {
            throw new OutOfMemoryException($"A memory of {type.Limits.Minimum} pages exceeds the {MaximumPages} pages this engine supports.");
        }

        var length = checked((long)type.Limits.Minimum * WasmMemoryType.PageSize);
        if (type.Shared)
        {
            Attach(GC.AllocateArray<byte>((int)((long)_maximumPages * WasmMemoryType.PageSize), pinned: true));
            Length = length;
            return;
        }

        Attach(GC.AllocateArray<byte>((int)length, pinned: true));
    }

    internal byte* Base;

    internal long Length;

    /// <summary>The memory's bytes; a pinned array on the pinned object heap, so <see cref="Base"/> never moves. A shared
    /// memory's is as long as its maximum, of which the first <see cref="Length"/> bytes are the memory.</summary>
    public byte[] Bytes { get; private set; } = [];

    /// <summary>The lock of the waiters of a shared memory.</summary>
    internal readonly object WaitLock = new();

    /// <summary>The waiters of a shared memory by effective address, oldest first; guarded by <see cref="WaitLock"/>.</summary>
    internal readonly Dictionary<ulong, List<Waiter>> Waiters = [];

    private IWasmWaiterList? _waiterList;

    /// <summary>The host's waiter list of a shared memory (JavaScript's Atomics on the same bytes), set once.</summary>
    public IWasmWaiterList? WaiterList
    {
        get => Volatile.Read(ref _waiterList);
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (!Type.Shared)
            {
                throw new NotSupportedException("Only a shared memory takes a waiter list.");
            }

            if (Interlocked.CompareExchange(ref _waiterList, value, null) is { } current && !ReferenceEquals(current, value))
            {
                throw new InvalidOperationException("The memory has a waiter list already.");
            }
        }
    }

    public WasmMemoryType Type { get; }

    public WasmExternType ExternType => Type;

    public uint Pages => (uint)(Volatile.Read(ref Length) / WasmMemoryType.PageSize);

    long IWasmMemory.Length => Volatile.Read(ref Length);

    public long Grow(uint deltaPages)
    {
        if (Type.Shared)
        {
            lock (WaitLock)
            {
                var current = (ulong)Pages;
                if (current + deltaPages > _maximumPages)
                {
                    return -1;
                }

                var grown = (long)(current + deltaPages) * WasmMemoryType.PageSize;
                Volatile.Write(ref Length, grown);
                return (long)current;
            }
        }

        var old = (ulong)Pages;
        var pages = old + deltaPages;
        if (pages > _maximumPages)
        {
            return -1;
        }

        if (deltaPages == 0)
        {
            return (long)old;
        }

        var length = (long)pages * WasmMemoryType.PageSize;
        try
        {
            var grown = GC.AllocateArray<byte>((int)length, pinned: true);
            Bytes.CopyTo(grown, 0);
            Attach(grown);
            return (long)old;
        }
        catch (OutOfMemoryException)
        {
            return -1;
        }
    }

    private void Attach(byte[] bytes)
    {
        Bytes = bytes;
        Base = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(bytes));
        Length = bytes.LongLength;
    }

    /// <summary>A thread waiting in memory.atomic.wait32/wait64 until a notify sets <see cref="Notified"/>.</summary>
    internal sealed class Waiter
    {
        public bool Notified;
    }

    public Span<byte> GetSpan(long offset, int length)
    {
        if (offset < 0 || length < 0 || offset + length > Length)
        {
            throw new ArgumentOutOfRangeException(nameof(offset), "The range is outside the memory.");
        }

        return new Span<byte>(Base + offset, length);
    }
}

/// <summary>
/// A table of references (functions as <see cref="WasmFunction"/>, external references as host objects, GC references as
/// <see cref="GcObject"/> and <see cref="I31"/>). <see cref="Types"/> are the run-time types of the module that defined it
/// (null for the host's), which give the concrete types of its element type a meaning.
/// </summary>
internal sealed class Table(WasmTableType type, object? initial, Rtt[]? types = null) : IWasmTable
{
    internal readonly Rtt[]? Types = types;

    // An implementation limit, so a module cannot ask for an absurd table.
    public const uint MaximumElements = 10_000_000;

    internal object?[] Elements = type.Limits.Minimum <= MaximumElements
        ? Filled((int)type.Limits.Minimum, initial)
        : throw new ArgumentException($"A table holds at most {MaximumElements} elements.", nameof(type));

    public WasmTableType Type { get; } = type;

    public WasmExternType ExternType => Type;

    public uint Size => (uint)Elements.Length;

    public WasmValue Get(uint index) =>
        index < Elements.Length ? WasmValue.Reference(Type.ElementType, Elements[index]) : throw new ArgumentOutOfRangeException(nameof(index));

    public void Set(uint index, WasmValue value)
    {
        if (index >= Elements.Length)
        {
            throw new ArgumentOutOfRangeException(nameof(index));
        }

        Elements[index] = Values.ToReference(value, Type.ElementType, Types);
    }

    public long Grow(uint delta, WasmValue initial) => Grow(delta, Values.ToReference(initial, Type.ElementType, Types));

    internal long Grow(uint delta, object? initial)
    {
        var old = (ulong)Elements.Length;
        var size = old + delta;
        if (size > Math.Min(Type.Limits.Maximum ?? uint.MaxValue, MaximumElements))
        {
            return -1;
        }

        var grown = new object?[size];
        Array.Copy(Elements, grown, Elements.Length);
        Array.Fill(grown, initial, (int)old, (int)delta);
        Elements = grown;
        return (long)old;
    }

    private static object?[] Filled(int length, object? initial)
    {
        var elements = new object?[length];
        Array.Fill(elements, initial);
        return elements;
    }
}

/// <summary>
/// A global: numbers in <see cref="Bits"/> (floats as their bit pattern), v128 in <see cref="Vector"/>, references in
/// <see cref="Reference"/>. <see cref="Types"/> are the run-time types of the module that defined it (null for the host's).
/// </summary>
internal sealed class Global(WasmGlobalType type, Rtt[]? types = null) : IWasmGlobal
{
    internal readonly Rtt[]? Types = types;

    internal long Bits;

    internal object? Reference;

    internal Vector128<byte> Vector;

    public WasmGlobalType Type { get; } = type;

    public WasmExternType ExternType => Type;

    public WasmValue Value
    {
        get => Values.FromBoxed(Type.ValueType, Type.ValueType.IsReference ? Reference
            : Type.ValueType.Kind == WasmValueKind.V128 ? Vector : Values.Box(Type.ValueType, Bits));
        set
        {
            if (!Type.Mutable)
            {
                throw new InvalidOperationException("The global is immutable.");
            }

            SetValue(value);
        }
    }

    internal void SetValue(WasmValue value)
    {
        if (value.Type != Type.ValueType)
        {
            throw new ArgumentException($"The value is {value.Type}, the global is {Type.ValueType}.", nameof(value));
        }

        if (Type.ValueType.IsReference)
        {
            Reference = Values.ToReference(value, Type.ValueType, Types);
        }
        else if (Type.ValueType.Kind == WasmValueKind.V128)
        {
            Vector = (Vector128<byte>)Values.ToClr(value, Type.ValueType, Types)!;
        }
        else
        {
            Bits = value.Bits;
        }
    }
}

/// <summary>
/// A function: <see cref="Typed"/> is a delegate of the function type's delegate type (see <see cref="Signatures"/>), closed
/// over its instance or its host thunk. Compiled code calls imports and call_indirect through it.
/// </summary>
internal sealed class WasmFunction(WasmFunctionType type, Delegate typed, Rtt rtt, Rtt[]? types) : IWasmFunction
{
    internal readonly Delegate Typed = typed;

    /// <summary>The run-time type of the function's type (<see cref="ModuleTypes"/>): its key and declared supertypes.</summary>
    internal readonly Rtt Rtt = rtt;

    /// <summary>The run-time types of the defining module (null for a host function), for the concrete types of its parameters.</summary>
    internal readonly Rtt[]? Types = types;

    public WasmFunctionType Type { get; } = type;

    public WasmExternType ExternType => Type;

    public WasmValue[] Invoke(params ReadOnlySpan<WasmValue> arguments)
    {
        if (arguments.Length != Type.Parameters.Count)
        {
            throw new ArgumentException($"The function takes {Type.Parameters.Count} arguments, not {arguments.Length}.", nameof(arguments));
        }

        var boxed = new object?[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i].Type != Type.Parameters[i])
            {
                throw new ArgumentException($"Argument {i} is {arguments[i].Type}, not {Type.Parameters[i]}.", nameof(arguments));
            }

            boxed[i] = Values.ToClr(arguments[i], Type.Parameters[i], Types);
        }

        // The way in from the host: the thread's call depth is restored however the call ends (a trap unwinds the frames of
        // every instance on the way without their epilogues).
        Ops.PrepareThread();
        var depth = Ops.Depth;
        object? result;
        try
        {
            result = Typed.DynamicInvoke(boxed);
        }
        catch (System.Reflection.TargetInvocationException e) when (e.InnerException is not null)
        {
            ExceptionDispatchInfo.Throw(e.InnerException);
            throw;
        }
        finally
        {
            Ops.Depth = depth;
        }

        return Values.Unpack(Type.Results, result);
    }
}

/// <summary>An exception tag of this engine: a module's own tag (one per instance) or one the host created.</summary>
internal sealed class Tag(WasmTagType type, Rtt rtt) : IWasmTag
{
    public WasmTagType Type { get; } = type;

    /// <summary>The run-time type of the tag's function type: tags import by equivalent types (canonical keys).</summary>
    internal Rtt Rtt { get; } = rtt;

    public WasmExternType ExternType => Type;
}

/// <summary>The bridge from compiled code to a host callback: arguments and results as boxed CLR values.</summary>
internal sealed class HostThunk(WasmFunctionType type, WasmHostCallback callback)
{
    public object? Call(object?[] arguments)
    {
        var values = new WasmValue[arguments.Length];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = Values.FromBoxed(type.Parameters[i], arguments[i]);
        }

        var results = new WasmValue[type.Results.Count];
        for (var i = 0; i < results.Length; i++)
        {
            results[i] = WasmValue.Default(type.Results[i]);
        }

        callback(values, results);
        if (results.Length == 1)
        {
            return ToBoxed(results[0], type.Results[0]);
        }

        if (results.Length == 0)
        {
            return null;
        }

        var packed = new object?[results.Length];
        for (var i = 0; i < results.Length; i++)
        {
            packed[i] = ToBoxed(results[i], type.Results[i]);
        }

        return packed;
    }

    private static object? ToBoxed(WasmValue value, WasmValueType type)
    {
        if (value.Type != type)
        {
            throw new InvalidOperationException($"The host function returned {value.Type} where {type} is declared.");
        }

        return Values.ToClr(value, type, null);
    }
}

/// <summary>Conversions between <see cref="WasmValue"/> and the CLR values of compiled code.</summary>
internal static class Values
{
    public static Type ClrType(WasmValueType type) => type.Kind switch
    {
        WasmValueKind.I32 => typeof(int),
        WasmValueKind.I64 => typeof(long),
        WasmValueKind.F32 => typeof(float),
        WasmValueKind.F64 => typeof(double),
        WasmValueKind.V128 => typeof(Vector128<byte>),
        _ => typeof(object),
    };

    /// <summary>The CLR value of compiled code for a value of the type (checked): a boxed number or v128, or the reference.</summary>
    public static object? ToClr(WasmValue value, WasmValueType type, Rtt[]? types)
    {
        if (type.IsReference)
        {
            return ToReference(value, type, types);
        }

        if (type.Kind == WasmValueKind.V128)
        {
            var (low, high) = value.AsV128();
            return Vector128.Create(low, high).AsByte();
        }

        return Box(type, value.Bits);
    }

    public static object Box(WasmValueType type, long bits) => type.Kind switch
    {
        WasmValueKind.I32 => (object)(int)bits,
        WasmValueKind.I64 => (object)bits,
        WasmValueKind.F32 => (object)BitConverter.Int32BitsToSingle((int)bits),
        WasmValueKind.F64 => (object)BitConverter.Int64BitsToDouble(bits),
        _ => throw new InvalidOperationException(),
    };

    public static WasmValue FromBoxed(WasmValueType type, object? value) => type.Kind switch
    {
        WasmValueKind.I32 => WasmValue.I32((int)value!),
        WasmValueKind.I64 => WasmValue.I64((long)value!),
        WasmValueKind.F32 => WasmValue.F32((float)value!),
        WasmValueKind.F64 => WasmValue.F64((double)value!),
        WasmValueKind.V128 => WasmValue.V128(((Vector128<byte>)value!).AsInt64().GetElement(0), ((Vector128<byte>)value!).AsInt64().GetElement(1)),
        _ => WasmValue.Reference(type, value),
    };

    /// <summary>
    /// A reference value from the host: it must have the type, be null only for a nullable type, and be a value of that
    /// type (a function of this engine for func, a GC object of this engine for eq, i31, struct, array and concrete types,
    /// whose concrete types are in <paramref name="types"/>; any object for extern and any).
    /// </summary>
    public static object? ToReference(WasmValue value, WasmValueType type, Rtt[]? types)
    {
        if (value.Type != type)
        {
            throw new ArgumentException($"The value is {value.Type}, not {type}.", nameof(value));
        }

        var reference = value.AsReference();
        if (reference is null)
        {
            return type.Nullable ? null : throw new ArgumentException($"Null is not a value of {type}.", nameof(value));
        }

        var heap = type.Heap;
        var ok = heap.Kind == WasmHeapKind.Concrete
            ? types is not null && heap.TypeIndex < types.Length && Ops.Test(reference, (int)heap.Kind, types[heap.TypeIndex], false)
            : heap.Kind == WasmHeapKind.Func ? reference is WasmFunction : Ops.Test(reference, (int)heap.Kind, null, false);
        return ok ? reference : throw new ArgumentException($"The reference is not a value of {type} of this engine.", nameof(value));
    }

    public static WasmValue[] Unpack(IReadOnlyList<WasmValueType> types, object? result)
    {
        if (types.Count == 0)
        {
            return [];
        }

        if (types.Count == 1)
        {
            return [FromBoxed(types[0], result)];
        }

        var packed = (object?[])result!;
        var values = new WasmValue[types.Count];
        for (var i = 0; i < values.Length; i++)
        {
            values[i] = FromBoxed(types[i], packed[i]);
        }

        return values;
    }
}
