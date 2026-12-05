namespace ManagedWebEngine.Wasm;

/// <summary>The base of every WebAssembly error of the engine.</summary>
public abstract class WasmException : Exception
{
    protected WasmException(string message) : base(message)
    {
    }
}

/// <summary>The specification's error categories of a module that does not compile.</summary>
public enum WasmCompileErrorKind
{
    /// <summary>The binary is malformed (decoding fails).</summary>
    Malformed,
    /// <summary>The module decodes but is invalid (validation fails).</summary>
    Invalid,
    /// <summary>The module uses a feature the engine does not compile yet; <see cref="WasmCompileError.Feature"/> names it.</summary>
    Unsupported,
}

/// <summary>A module that does not decode, does not validate or uses an unsupported feature (CompileError in JS).</summary>
public sealed class WasmCompileError : WasmException
{
    public WasmCompileError(WasmCompileErrorKind kind, string message, long offset = -1, string? feature = null)
        : base(offset >= 0 ? $"{message} (at byte {offset})" : message)
    {
        Kind = kind;
        Reason = message;
        Offset = offset;
        Feature = feature;
    }

    public WasmCompileErrorKind Kind { get; }

    /// <summary>The message without the offset, in the wording of the specification's tests (e.g. "type mismatch").</summary>
    public string Reason { get; }

    /// <summary>The byte offset in the module where the error was found, or -1.</summary>
    public long Offset { get; }

    /// <summary>For <see cref="WasmCompileErrorKind.Unsupported"/>: the feature (e.g. "SIMD", "exception handling").</summary>
    public string? Feature { get; }
}

/// <summary>An import that is missing or does not match its declared type (LinkError in JS).</summary>
public sealed class WasmLinkError : WasmException
{
    public WasmLinkError(string message) : base(message)
    {
    }
}

/// <summary>The kinds of trap.</summary>
public enum WasmTrapKind
{
    Unreachable,
    /// <summary>A memory access, memory.init/copy/fill or an active data segment outside the memory.</summary>
    MemoryOutOfBounds,
    /// <summary>A table access, table.init/copy/fill, an active element segment or call_indirect outside the table.</summary>
    TableOutOfBounds,
    IntegerDivideByZero,
    IntegerOverflow,
    /// <summary>A trapping float-to-int conversion of NaN.</summary>
    InvalidConversionToInteger,
    IndirectCallTypeMismatch,
    /// <summary>
    /// A null reference where a value is needed: an uninitialized table element in call_indirect, call_ref and
    /// ref.as_non_null, a null exnref in throw_ref, and a null struct, array or i31 (the message names which).
    /// </summary>
    NullReference,
    /// <summary>The call stack is exhausted (see <see cref="WasmExhaustionError"/>).</summary>
    CallStackExhausted,
    /// <summary>An atomic access (or memory.atomic.wait/notify) at an address that is not a multiple of its size (threads).</summary>
    UnalignedAtomic,
    /// <summary>memory.atomic.wait32/wait64 on a memory that is not shared.</summary>
    ExpectedSharedMemory,
    /// <summary>memory.atomic.wait32/wait64 on a thread that may not block (see <see cref="WasmThread.MayBlock"/>), such as a window's thread.</summary>
    WaitNotAllowed,
    /// <summary>An array access, array.fill, array.copy or array.init outside the array (GC).</summary>
    ArrayOutOfBounds,
    /// <summary>ref.cast of a reference that does not have the target type (GC).</summary>
    CastFailure,
    /// <summary>An array allocation larger than the runtime can hold (GC).</summary>
    ArrayTooLarge,
}

/// <summary>
/// A WebAssembly exception (WebAssembly.Exception in JS): thrown by throw or throw_ref, or by the host (for example from a
/// host function), and caught by a catch clause (try_table's, or the legacy try's) whose tag is the same object as <see cref="Tag"/>, or by
/// catch_all. The exception object itself is the exnref value of catch_ref and catch_all_ref. Traps
/// (<see cref="WasmRuntimeError"/>) and every other exception are never caught by WebAssembly code.
/// </summary>
public sealed class WasmTagException : WasmException
{
    private readonly WasmValue[] _payload;

    /// <summary>Throws <see cref="ArgumentException"/> when the payload does not match the parameters of the tag's type.</summary>
    public WasmTagException(IWasmTag tag, params ReadOnlySpan<WasmValue> payload) : base("uncaught WebAssembly exception")
    {
        ArgumentNullException.ThrowIfNull(tag);
        var parameters = tag.Type.Type.Parameters;
        if (payload.Length != parameters.Count)
        {
            throw new ArgumentException($"The tag takes {parameters.Count} values, not {payload.Length}.", nameof(payload));
        }

        for (var i = 0; i < payload.Length; i++)
        {
            if (payload[i].Type != parameters[i])
            {
                throw new ArgumentException($"Value {i} is {payload[i].Type}, not {parameters[i]}.", nameof(payload));
            }
        }

        Tag = tag;
        _payload = payload.ToArray();
    }

    /// <summary>The tag the exception was thrown with; its identity decides which catch clause matches.</summary>
    public IWasmTag Tag { get; }

    /// <summary>The values thrown with the tag, one per parameter of its type.</summary>
    public IReadOnlyList<WasmValue> Payload => _payload;
}

/// <summary>A trap (RuntimeError in JS).</summary>
public class WasmRuntimeError : WasmException
{
    public WasmRuntimeError(WasmTrapKind trap) : this(trap, DefaultMessage(trap))
    {
    }

    public WasmRuntimeError(WasmTrapKind trap, string message) : base(message)
    {
        Trap = trap;
    }

    public WasmTrapKind Trap { get; }

    private static string DefaultMessage(WasmTrapKind trap) => trap switch
    {
        WasmTrapKind.Unreachable => "unreachable",
        WasmTrapKind.MemoryOutOfBounds => "out of bounds memory access",
        WasmTrapKind.TableOutOfBounds => "out of bounds table access",
        WasmTrapKind.IntegerDivideByZero => "integer divide by zero",
        WasmTrapKind.IntegerOverflow => "integer overflow",
        WasmTrapKind.InvalidConversionToInteger => "invalid conversion to integer",
        WasmTrapKind.IndirectCallTypeMismatch => "indirect call type mismatch",
        WasmTrapKind.NullReference => "uninitialized element",
        WasmTrapKind.CallStackExhausted => "call stack exhausted",
        WasmTrapKind.UnalignedAtomic => "unaligned atomic",
        WasmTrapKind.ExpectedSharedMemory => "expected shared memory",
        WasmTrapKind.WaitNotAllowed => "atomics wait not allowed on this thread",
        WasmTrapKind.ArrayOutOfBounds => "out of bounds array access",
        WasmTrapKind.CastFailure => "cast failure",
        WasmTrapKind.ArrayTooLarge => "requested new array is too large",
        _ => trap.ToString(),
    };
}

/// <summary>
/// The call stack is exhausted: too deep a recursion. A RuntimeError in JS; the engine checks the depth itself and never
/// lets the process's stack overflow.
/// </summary>
public sealed class WasmExhaustionError : WasmRuntimeError
{
    public WasmExhaustionError() : base(WasmTrapKind.CallStackExhausted)
    {
    }
}

/// <summary>A running call was stopped through its <see cref="WasmInterrupt"/> (for example by the script timeout).</summary>
public sealed class WasmInterruptedError : WasmException
{
    public WasmInterruptedError() : base("The WebAssembly call was interrupted.")
    {
    }
}
