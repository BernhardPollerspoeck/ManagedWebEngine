using System.Diagnostics;
using Jint;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The realm's time limit (#1258), in place of Jint's own TimeoutInterval: the time of the running evaluation or call without
/// the time WebAssembly code runs inside it (null: no limit, only the WebAssembly time is kept). WebAssembly code has a limit of
/// its own for each outermost call (ScriptLimits.WasmCallTimeout)
/// (WasmBindings arms the interrupt with it and enters and leaves the WebAssembly time here), so a .NET runtime that starts
/// across many calls is not stopped by the wall time of the whole task, and endless loops in JavaScript and in WebAssembly
/// are each still stopped. Jint resets it, as its own time limit, at every evaluation and host call into script, except inside
/// WebAssembly calls (<see cref="Nested"/>).
/// </summary>
internal sealed class ScriptTimeLimit(TimeSpan? limit) : Constraint
{
    // The time is read every so many checks only: Jint checks before every statement.
    private const int CheckEvery = 64;
    private readonly long _limitTicks = limit is { } time ? (long)(time.TotalSeconds * Stopwatch.Frequency) : long.MaxValue;
    private long _started;
    private long _wasmAtStart;
    private long _wasmTicks;
    private long _wasmSince;
    private bool _inWasm;
    private int _checks;

    /// <summary>
    /// Scripts called from WebAssembly code (imported functions) run: Jint resets its constraints at each such call and after
    /// it, but their time belongs to the script around the WebAssembly call, so those resets are ignored; otherwise a
    /// WebAssembly loop that calls a script in every turn could never be stopped.
    /// </summary>
    public int Nested { get; set; }

    /// <summary>
    /// The realm sets itself up (its bindings' install scripts): that is the engine's own work, not the page's, and is never
    /// stopped; on a busy machine it could otherwise run past a short limit and fail the navigation that creates the realm.
    /// </summary>
    public bool SettingUp { get; set; }

    public override void Reset()
    {
        if (Nested > 0)
        {
            return;
        }

        _started = Stopwatch.GetTimestamp();
        _wasmAtStart = WasmTicks(_started);
        _checks = 0;
    }

    public override void Check()
    {
        if (SettingUp || _limitTicks == long.MaxValue || ++_checks % CheckEvery != 0)
        {
            return;
        }

        var now = Stopwatch.GetTimestamp();
        if (now - _started - (WasmTicks(now) - _wasmAtStart) > _limitTicks)
        {
            throw new TimeoutException("The script ran longer than the time limit.");
        }
    }

    /// <summary>WebAssembly code starts running; returns whether it ran already (for <see cref="Restore"/>).</summary>
    public bool EnterWasm()
    {
        if (_inWasm)
        {
            return true;
        }

        _inWasm = true;
        _wasmSince = Stopwatch.GetTimestamp();
        return false;
    }

    /// <summary>Script code runs inside WebAssembly code (an imported function); returns whether WebAssembly code ran.</summary>
    public bool LeaveWasm()
    {
        if (!_inWasm)
        {
            return false;
        }

        _wasmTicks += Stopwatch.GetTimestamp() - _wasmSince;
        _inWasm = false;
        return true;
    }

    /// <summary>Back to the state <see cref="EnterWasm"/> or <see cref="LeaveWasm"/> returned.</summary>
    public void Restore(bool inWasm)
    {
        if (inWasm)
        {
            EnterWasm();
        }
        else
        {
            LeaveWasm();
        }
    }

    /// <summary>A mark of the WebAssembly time so far, for <see cref="WasmTimeSince"/>.</summary>
    public long WasmMark() => WasmTicks(Stopwatch.GetTimestamp());

    /// <summary>The time WebAssembly code ran in the realm so far (IScriptRealm.WasmTime).</summary>
    public TimeSpan WasmTime => TimeSpan.FromSeconds((double)WasmMark() / Stopwatch.Frequency);

    /// <summary>The time WebAssembly code ran since the mark.</summary>
    public TimeSpan WasmTimeSince(long mark) => TimeSpan.FromSeconds((double)(WasmMark() - mark) / Stopwatch.Frequency);

    private long WasmTicks(long now) => _wasmTicks + (_inWasm ? now - _wasmSince : 0);
}
