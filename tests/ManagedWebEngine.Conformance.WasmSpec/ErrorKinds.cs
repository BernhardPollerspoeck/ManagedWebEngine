using ManagedWebEngine.Wasm;

namespace ManagedWebEngine.Conformance.WasmSpec;

/// <summary>
/// Matches traps and errors by kind: the suite's message of an assert_trap names the trap kind of the contract; its
/// wording is not compared.
/// </summary>
internal static class ErrorKinds
{
    private static readonly (string Prefix, WasmTrapKind Kind)[] TrapMessages =
    [
        ("unreachable", WasmTrapKind.Unreachable),
        ("out of bounds memory access", WasmTrapKind.MemoryOutOfBounds),
        ("memory access out of bounds", WasmTrapKind.MemoryOutOfBounds),
        ("out of bounds table access", WasmTrapKind.TableOutOfBounds),
        ("undefined element", WasmTrapKind.TableOutOfBounds),
        ("uninitialized element", WasmTrapKind.NullReference),
        ("null ", WasmTrapKind.NullReference),
        ("integer divide by zero", WasmTrapKind.IntegerDivideByZero),
        ("integer overflow", WasmTrapKind.IntegerOverflow),
        ("invalid conversion to integer", WasmTrapKind.InvalidConversionToInteger),
        ("indirect call type mismatch", WasmTrapKind.IndirectCallTypeMismatch),
        ("call stack exhausted", WasmTrapKind.CallStackExhausted),
    ];

    /// <summary>The trap kind an assert_trap message names, or null when the contract has no kind for it yet.</summary>
    public static WasmTrapKind? TrapKind(string message)
    {
        foreach (var (prefix, kind) in TrapMessages)
        {
            if (message.StartsWith(prefix, StringComparison.Ordinal))
            {
                return kind;
            }
        }

        return null;
    }

    /// <summary>
    /// Whether a trap matches the expected message: by kind; for a message the contract has no kind for yet (for example a
    /// GC cast failure), the trap's message must start with the expected one.
    /// </summary>
    public static bool TrapMatches(WasmRuntimeError trap, string expected) => TrapKind(expected) is { } kind
        ? trap.Trap == kind
        : trap.Message.StartsWith(expected, StringComparison.OrdinalIgnoreCase);

    /// <summary>A WebAssembly exception thrown by throw or throw_ref: an engine error that is none of the other kinds.</summary>
    public static bool IsWasmException(Exception exception) =>
        exception is WasmException and not (WasmRuntimeError or WasmInterruptedError or WasmCompileError or WasmLinkError);

    /// <summary>A short description of what happened instead, for the results.</summary>
    public static string Describe(Exception exception) => exception switch
    {
        WasmCompileError error => $"compile error {error.Kind}{(error.Feature != null ? $" ({error.Feature})" : string.Empty)}: {error.Reason}",
        WasmLinkError error => $"link error: {error.Message}",
        WasmRuntimeError error => $"trap {error.Trap}: {error.Message}",
        WasmInterruptedError => "timeout (interrupted)",
        _ => $"{exception.GetType().Name}: {exception.Message}",
    };
}
