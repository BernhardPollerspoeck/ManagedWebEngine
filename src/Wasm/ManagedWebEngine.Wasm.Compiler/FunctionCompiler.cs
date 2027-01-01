using System.Reflection;
using System.Reflection.Emit;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// Validates one function body (WebAssembly 2.0 validation algorithm, with the type stack and control frames) and, when
/// given an IL generator, emits its IL in the same pass. Every operand stack slot is an IL local (one per height and CLR
/// type), so the IL evaluation stack is empty between instructions and branches only copy the label's values into the
/// target slots; RyuJIT keeps those locals in registers.
/// </summary>
internal sealed partial class FunctionCompiler
{
    private enum FrameKind
    {
        Function,
        Block,
        Loop,
        If,
        Else,
        TryTable,

        /// <summary>A legacy try in its body (a CLR try region is open), and in a catch or catch_all handler.</summary>
        Try,
        Catch,
        CatchAll,
    }

    private enum CatchKind : byte
    {
        Catch,
        CatchRef,
        CatchAll,
        CatchAllRef,
    }

    private sealed record CatchClause(CatchKind Kind, uint Tag, Frame Target);

    private sealed class Frame
    {
        public FrameKind Kind;
        public WasmValueType[] Params = [];
        public WasmValueType[] Results = [];
        public int Height;
        public Label Label;
        public Label ElseLabel;
        public bool Live;
        public bool Unreachable;
        public LocalBuilder[]? SavedParams;
        public List<uint>? InitializedLocals;

        /// <summary>The number of CLR try regions open around the frame's label: a branch from deeper inside leaves them.</summary>
        public int TryLevel;

        /// <summary>A try_table's catch clauses, and the locals of its CLR try region (null when it has no clauses or is not emitted).</summary>
        public CatchClause[] Clauses = [];
        public LocalBuilder? Exception;
        public LocalBuilder? SavedDepth;

        /// <summary>A legacy try's test of its next catch clause (defined while it is in a catch handler).</summary>
        public Label NextCatch;

        /// <summary>Where a delegate to this frame throws its exception again: inside the frame's own CLR try region while
        /// one is open (a legacy try's body, a try_table with clauses), else after the frame's end (null when unused).</summary>
        public Label? DelegateTarget;

        public WasmValueType[] LabelTypes => Kind == FrameKind.Loop ? Params : Results;
    }

    private static readonly WasmValueType I32 = WasmValueType.I32;
    private static readonly WasmValueType I64 = WasmValueType.I64;
    private static readonly WasmValueType F32 = WasmValueType.F32;
    private static readonly WasmValueType F64 = WasmValueType.F64;
    private static readonly WasmValueType ExnRef = WasmValueType.ExnRef;
    private static readonly WasmValueType NonNullExnRef = WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Exn), false);
    private static readonly Dictionary<string, MethodInfo> OpsMethods =
        typeof(Ops).GetMethods(BindingFlags.Public | BindingFlags.Static).ToDictionary(m => m.Name);
    private static readonly FieldInfo FunctionsField = InstanceField(nameof(Instance.Functions));
    private static readonly FieldInfo TablesField = InstanceField(nameof(Instance.Tables));
    private static readonly FieldInfo GlobalsField = InstanceField(nameof(Instance.Globals));
    private static readonly FieldInfo RttsField = InstanceField(nameof(Instance.Rtts));
    private static readonly FieldInfo MemoryField = InstanceField(nameof(Instance.Memory0));
    private static readonly FieldInfo TagsField = InstanceField(nameof(Instance.Tags));
    private static readonly MethodInfo ExceptionTagGetter = typeof(WasmTagException).GetProperty(nameof(WasmTagException.Tag))!.GetMethod!;
    private static readonly FieldInfo TypedField = typeof(WasmFunction).GetField(nameof(WasmFunction.Typed), BindingFlags.NonPublic | BindingFlags.Instance)!;

    private readonly ModuleInfo _module;
    private readonly HashSet<uint> _declaredReferences;
    private readonly int _functionIndex;
    private readonly ILGenerator? _il;
    private readonly IReadOnlyList<MethodInfo?>? _methods;
    private readonly bool _enterAndLeave;
    private readonly List<WasmValueType?> _stack = [];
    private readonly List<Frame> _frames = [];
    private readonly Dictionary<(int, Type), LocalBuilder> _slots = [];
    private WasmValueType[] _locals = [];
    private bool[] _initialized = [];
    private LocalBuilder[] _localVariables = [];
    private int _parameterCount;
    private LocalBuilder? _results;
    private LocalBuilder? _payload;
    private LocalBuilder? _delegated;
    private int _tryLevel;
    private readonly List<Action> _outsideTailCalls = [];
    private WasmReader _reader = null!;
    private int _offset;

    /// <param name="enterAndLeave">Whether the body enters its own call depth and checks the stack (false for the body of a
    /// large-frame function, whose wrapper does that); every body leaves its call depth itself.</param>
    public FunctionCompiler(
        ModuleInfo module, HashSet<uint> declaredReferences, int functionIndex, ILGenerator? il, IReadOnlyList<MethodInfo?>? methods,
        bool enterAndLeave = true)
    {
        _enterAndLeave = enterAndLeave;
        _module = module;
        _declaredReferences = declaredReferences;
        _functionIndex = functionIndex;
        _il = il;
        _methods = methods;
    }

    /// <summary>The highest operand stack the body reaches (known after <see cref="Compile"/>): it bounds the slot locals.</summary>
    public int MaxHeight { get; private set; }

    private Frame Top => _frames[^1];

    private bool Emitting => _il is not null && Top.Live && !Top.Unreachable;

    private ILGenerator IL => _il!;

    public void Compile()
    {
        var body = _module.Bodies[_functionIndex - _module.ImportedFunctions];
        var type = _module.Functions[_functionIndex];
        _parameterCount = type.Parameters.Count;
        _locals = [.. type.Parameters, .. body.Locals];
        foreach (var local in body.Locals)
        {
            ModuleTypes.Check(_module, local, body.Start);
        }

        // Parameters and defaultable locals start initialised; a local without a default value needs a local.set first.
        _initialized = [.. _locals.Select((t, i) => i < _parameterCount || ModuleTypes.IsDefaultable(t))];
        _reader = new WasmReader(_module.Bytes, body.Start, body.End);
        if (_il is not null)
        {
            _localVariables = [.. body.Locals.Select(t => _il.DeclareLocal(Values.ClrType(t)))];
            if (_enterAndLeave)
            {
                _il.Emit(OpCodes.Ldarg_0);
                Call(nameof(Ops.Enter));
            }
        }

        var frame = new Frame { Kind = FrameKind.Function, Results = [.. type.Results], Live = _il is not null };
        if (_il is not null)
        {
            frame.Label = _il.DefineLabel();
        }

        _frames.Add(frame);
        while (_frames.Count > 0)
        {
            Instruction();
        }

        foreach (var tailCall in _outsideTailCalls)
        {
            tailCall();
        }

        if (!_reader.AtEnd)
        {
            throw WasmReader.Malformed("section size mismatch", _reader.Position);
        }
    }

    private static FieldInfo InstanceField(string name) =>
        typeof(Instance).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!;

    private WasmCompileError Invalid(string message) => WasmReader.Invalid(message, _offset);

    // The type stack.

    private void Push(WasmValueType? type)
    {
        _stack.Add(type);
        MaxHeight = Math.Max(MaxHeight, _stack.Count);
    }

    private WasmValueType? PopAny()
    {
        if (_stack.Count == Top.Height)
        {
            return Top.Unreachable ? null : throw Invalid("type mismatch");
        }

        var type = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        return type;
    }

    private WasmValueType Pop(WasmValueType expected)
    {
        var actual = PopAny();
        if (actual is { } known && !ModuleTypes.Matches(_module, known, expected))
        {
            throw Invalid("type mismatch");
        }

        return expected;
    }

    /// <summary>Subtyping of the value types the compiler knows: equal types, and (ref exn) where (ref null exn) is expected.</summary>
    private bool Matches(WasmValueType actual, WasmValueType expected) => ModuleTypes.Matches(_module, actual, expected);

    private void SetUnreachable()
    {
        _stack.RemoveRange(Top.Height, _stack.Count - Top.Height);
        Top.Unreachable = true;
    }

    // IL helpers.

    private LocalBuilder Slot(int height, WasmValueType type)
    {
        var clr = Values.ClrType(type);
        if (!_slots.TryGetValue((height, clr), out var local))
        {
            local = IL.DeclareLocal(clr);
            _slots[(height, clr)] = local;
        }

        return local;
    }

    private void Load(int height, WasmValueType type) => IL.Emit(OpCodes.Ldloc, Slot(height, type));

    private void Store(int height, WasmValueType type) => IL.Emit(OpCodes.Stloc, Slot(height, type));

    private void Call(string name) => IL.Emit(OpCodes.Call, OpsMethods[name]);

    private void Emit(OpCode code) => IL.Emit(code);

    private void LoadMemory()
    {
        IL.Emit(OpCodes.Ldarg_0);
        IL.Emit(OpCodes.Ldfld, MemoryField);
    }

    private void LoadElement(FieldInfo field, uint index)
    {
        IL.Emit(OpCodes.Ldarg_0);
        IL.Emit(OpCodes.Ldfld, field);
        IL.Emit(OpCodes.Ldc_I4, (int)index);
        IL.Emit(OpCodes.Ldelem_Ref);
    }

    private void LoadInstanceAnd(uint immediate)
    {
        IL.Emit(OpCodes.Ldarg_0);
        IL.Emit(OpCodes.Ldc_I4, (int)immediate);
    }

    /// <summary>The generic instruction: pops the operands, emits the prefix, the operand loads and the body, pushes the result.</summary>
    private void Op(WasmValueType[] operands, WasmValueType? result, Action? prefix, Action? body)
    {
        var emit = Emitting;
        var baseHeight = _stack.Count - operands.Length;
        for (var i = operands.Length - 1; i >= 0; i--)
        {
            Pop(operands[i]);
        }

        if (emit)
        {
            prefix?.Invoke();
            for (var i = 0; i < operands.Length; i++)
            {
                Load(baseHeight + i, operands[i]);
            }

            body?.Invoke();
        }

        if (result is { } type)
        {
            Push(type);
            if (emit)
            {
                Store(_stack.Count - 1, type);
            }
        }
    }

    private void Binary(WasmValueType type, OpCode code) => Op([type, type], type, null, () => Emit(code));

    private void BinaryCall(WasmValueType type, string name) => Op([type, type], type, null, () => Call(name));

    private void UnaryCall(WasmValueType type, string name) => Op([type], type, null, () => Call(name));

    private void Compare(WasmValueType type, params OpCode[] codes) => Op([type, type], I32, null, () =>
    {
        foreach (var code in codes)
        {
            if (code == OpCodes.Ldc_I4_0)
            {
                Emit(OpCodes.Ldc_I4_0);
                Emit(OpCodes.Ceq);
            }
            else
            {
                Emit(code);
            }
        }
    });

    private void Convert(WasmValueType from, WasmValueType to, params OpCode[] codes) =>
        Op([from], to, null, () => Array.ForEach(codes, Emit));

    private void ConvertCall(WasmValueType from, WasmValueType to, string name) => Op([from], to, null, () => Call(name));

    // Locals, globals, tables, memories and functions of the module.

    private WasmValueType Local(uint index) => index < _locals.Length ? _locals[index] : throw Invalid("unknown local");

    /// <summary>Marks a local initialised until the end of the current block (non-defaultable locals, typed references).</summary>
    private void Initialize(uint index)
    {
        if (!_initialized[index])
        {
            _initialized[index] = true;
            (Top.InitializedLocals ??= []).Add(index);
        }
    }

    /// <summary>Forgets the initialisations of a block at its end (and of an if's then branch at its else).</summary>
    private void ResetInitialized(Frame frame)
    {
        if (frame.InitializedLocals is { } locals)
        {
            foreach (var index in locals)
            {
                _initialized[index] = false;
            }

            locals.Clear();
        }
    }

    private bool AllMatch(IReadOnlyList<WasmValueType> actual, IReadOnlyList<WasmValueType> expected) =>
        actual.Count == expected.Count && actual.Zip(expected).All(p => ModuleTypes.Matches(_module, p.First, p.Second));

    private void LoadLocal(uint index)
    {
        if (index < _parameterCount)
        {
            IL.Emit(OpCodes.Ldarg, (int)index + 1);
        }
        else
        {
            IL.Emit(OpCodes.Ldloc, _localVariables[index - _parameterCount]);
        }
    }

    private void StoreLocal(uint index)
    {
        if (index < _parameterCount)
        {
            IL.Emit(OpCodes.Starg, (int)index + 1);
        }
        else
        {
            IL.Emit(OpCodes.Stloc, _localVariables[index - _parameterCount]);
        }
    }

    private WasmGlobalType GlobalType(uint index) =>
        index < _module.GlobalTypes.Count ? _module.GlobalTypes[(int)index] : throw Invalid("unknown global");

    private WasmTableType TableType(uint index) =>
        index < _module.Tables.Count ? _module.Tables[(int)index] : throw Invalid("unknown table");

    private void RequireMemory()
    {
        if (_module.Memories.Count == 0)
        {
            throw Invalid("unknown memory 0");
        }
    }

    /// <summary>
    /// A memory argument (WebAssembly 3.0, 5.4.7): the flags (u32) hold the alignment exponent below bit 6, and bit 6 says
    /// a memory index follows; then the offset (u64), which a 32-bit memory bounds to 2^32 - 1. The caller checks the
    /// alignment against the access's size.
    /// </summary>
    private (int Align, long Offset) MemArgument()
    {
        var flagsOffset = _reader.Position;
        var flags = _reader.U32();
        if (flags >= 128)
        {
            throw WasmReader.Malformed("malformed memop flags", flagsOffset);
        }

        var memory = flags >= 64 ? _reader.U32() : 0;
        var offset = _reader.U64();
        RequireMemory();
        if (memory >= _module.Memories.Count)
        {
            throw Invalid($"unknown memory {memory}");
        }

        if (offset > uint.MaxValue)
        {
            throw Invalid("offset out of range");
        }

        return ((int)(flags & 63), (long)offset);
    }

    private uint ElementSegment(uint index) => index < _module.Elements.Count ? index : throw Invalid("unknown elem segment");

    private uint DataSegment(uint index)
    {
        if (_module.DataCount is not { } count)
        {
            throw WasmReader.Malformed("data count section required", _offset);
        }

        return index < count ? index : throw Invalid("unknown data segment");
    }

    private void ZeroByte()
    {
        var offset = _reader.Position;
        if (_reader.Byte() != 0)
        {
            throw WasmReader.Malformed("zero byte expected", offset);
        }
    }

    private static string Kind(WasmValueType type) => type.Kind switch
    {
        WasmValueKind.I32 => "I32",
        WasmValueKind.I64 => "I64",
        WasmValueKind.F32 => "F32",
        WasmValueKind.F64 => "F64",
        WasmValueKind.V128 => "V128",
        _ => "Ref",
    };

    // Control.

    private (WasmValueType[] Params, WasmValueType[] Results) BlockType()
    {
        var b = _reader.Peek();
        if (b == 0x40)
        {
            _reader.Byte();
            return ([], []);
        }

        if ((b & 0xC0) == 0x40 || b is 0x63 or 0x64)
        {
            var valueType = _reader.ValueType();
            ModuleTypes.Check(_module, valueType, _offset);
            return ([], [valueType]);
        }

        var type = FunctionTypeAt(_reader.S33());
        return ([.. type.Parameters], [.. type.Results]);
    }

    private Frame PushFrame(FrameKind kind, WasmValueType[] parameters, WasmValueType[] results)
    {
        var live = Emitting;
        for (var i = parameters.Length - 1; i >= 0; i--)
        {
            Pop(parameters[i]);
        }

        var frame = new Frame { Kind = kind, Params = parameters, Results = results, Height = _stack.Count, Live = live, TryLevel = _tryLevel };
        foreach (var type in parameters)
        {
            Push(type);
        }

        if (live)
        {
            frame.Label = IL.DefineLabel();
        }

        _frames.Add(frame);
        return frame;
    }

    private void CheckFrameEnd(Frame frame)
    {
        for (var i = frame.Results.Length - 1; i >= 0; i--)
        {
            Pop(frame.Results[i]);
        }

        if (_stack.Count != frame.Height)
        {
            throw Invalid("type mismatch");
        }
    }

    /// <summary>A branch to the target's label: leave when it lies outside a CLR try region the code is in.</summary>
    private void Jump(Frame target) => IL.Emit(_tryLevel > target.TryLevel ? OpCodes.Leave : OpCodes.Br, target.Label);

    private Frame Target(uint depth) => depth < _frames.Count ? _frames[_frames.Count - 1 - (int)depth] : throw Invalid("unknown label");

    private void PopLabel(Frame target)
    {
        var types = target.LabelTypes;
        for (var i = types.Length - 1; i >= 0; i--)
        {
            Pop(types[i]);
        }
    }

    /// <summary>Copies the label's values from the top of the stack (ending at <paramref name="top"/>) into the target's slots.</summary>
    private void CopyToLabel(Frame target, int top)
    {
        var types = target.LabelTypes;
        for (var i = 0; i < types.Length; i++)
        {
            var from = top - types.Length + i;
            var to = target.Height + i;
            if (from != to)
            {
                Load(from, types[i]);
                Store(to, types[i]);
            }
        }
    }

    private void Epilogue(WasmValueType[] results)
    {
        // The body of a large-frame function leaves too: its wrapper tail-calls it and has no code after the call.
        Call(nameof(Ops.Leave));
        if (results.Length == 1)
        {
            Load(0, results[0]);
        }
        else if (results.Length > 1)
        {
            IL.Emit(OpCodes.Ldc_I4, results.Length);
            IL.Emit(OpCodes.Newarr, typeof(object));
            for (var i = 0; i < results.Length; i++)
            {
                IL.Emit(OpCodes.Dup);
                IL.Emit(OpCodes.Ldc_I4, i);
                Load(i, results[i]);
                var clr = Values.ClrType(results[i]);
                if (clr.IsValueType)
                {
                    IL.Emit(OpCodes.Box, clr);
                }

                IL.Emit(OpCodes.Stelem_Ref);
            }
        }

        IL.Emit(OpCodes.Ret);
    }

    private void CallFunction(WasmFunctionType type, Action prefix, Action invoke)
    {
        var emit = Emitting;
        var parameters = type.Parameters;
        var baseHeight = _stack.Count - parameters.Count;
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            Pop(parameters[i]);
        }

        if (emit)
        {
            prefix();
            for (var i = 0; i < parameters.Count; i++)
            {
                Load(baseHeight + i, parameters[i]);
            }

            invoke();
        }

        foreach (var result in type.Results)
        {
            Push(result);
        }

        if (!emit)
        {
            return;
        }

        if (type.Results.Count == 1)
        {
            Store(baseHeight, type.Results[0]);
        }
        else if (type.Results.Count > 1)
        {
            _results ??= IL.DeclareLocal(typeof(object[]));
            IL.Emit(OpCodes.Stloc, _results);
            for (var i = 0; i < type.Results.Count; i++)
            {
                IL.Emit(OpCodes.Ldloc, _results);
                IL.Emit(OpCodes.Ldc_I4, i);
                IL.Emit(OpCodes.Ldelem_Ref);
                var clr = Values.ClrType(type.Results[i]);
                if (clr.IsValueType)
                {
                    IL.Emit(OpCodes.Unbox_Any, clr);
                }

                Store(baseHeight + i, type.Results[i]);
            }
        }
    }

    /// <summary>
    /// return_call and return_call_indirect: the callee's results must be the function's results. The caller leaves its
    /// call depth first and calls with the IL tail. prefix, which the runtime always honours on the platforms .NET runs on
    /// (a jump where the arguments fit the caller's frame, its tail call helpers otherwise), so the stack stays constant.
    /// </summary>
    private void ReturnCall(WasmFunctionType type, Action prefix, Action invoke)
    {
        var results = _frames[0].Results;
        if (!AllMatch(type.Results, results))
        {
            throw Invalid("type mismatch");
        }

        var emit = Emitting;
        var parameters = type.Parameters;
        var baseHeight = _stack.Count - parameters.Count;
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            Pop(parameters[i]);
        }

        if (emit)
        {
            void TailCall()
            {
                // The body of a large-frame function leaves too: its wrapper tail-calls it (EmitLargeFrameWrapper).
                Call(nameof(Ops.Leave));
                prefix();
                for (var i = 0; i < parameters.Count; i++)
                {
                    Load(baseHeight + i, parameters[i]);
                }

                IL.Emit(OpCodes.Tailcall);
                invoke();
                IL.Emit(OpCodes.Ret);
            }

            if (_tryLevel == 0)
            {
                TailCall();
            }
            else
            {
                // Inside a try_table the call leaves the try regions first (IL allows no tail call or ret in them, and
                // the callee's exceptions must not reach the function's own catch clauses): the arguments wait in their
                // slots, the call itself follows the body.
                var outside = IL.DefineLabel();
                IL.Emit(OpCodes.Leave, outside);
                _outsideTailCalls.Add(() =>
                {
                    IL.MarkLabel(outside);
                    TailCall();
                });
            }
        }

        SetUnreachable();
    }

    private void Instruction()
    {
        _offset = _reader.Position;
        var op = _reader.Byte();
        switch (op)
        {
            case 0x00:
                if (Emitting)
                {
                    IL.Emit(OpCodes.Ldc_I4, (int)WasmTrapKind.Unreachable);
                    Call(nameof(Ops.Trap));
                }

                SetUnreachable();
                break;
            case 0x01:
                break;
            case 0x02:
            {
                var (p, r) = BlockType();
                PushFrame(FrameKind.Block, p, r);
                break;
            }

            case 0x03:
            {
                var (p, r) = BlockType();
                var frame = PushFrame(FrameKind.Loop, p, r);
                if (frame.Live)
                {
                    IL.MarkLabel(frame.Label);
                    IL.Emit(OpCodes.Ldarg_0);
                    Call(nameof(Ops.LoopCheck));
                }

                break;
            }

            case 0x04:
            {
                var (p, r) = BlockType();
                var conditionHeight = _stack.Count - 1;
                Pop(I32);
                var frame = PushFrame(FrameKind.If, p, r);
                if (frame.Live)
                {
                    frame.ElseLabel = IL.DefineLabel();
                    if (p.Length > 0)
                    {
                        frame.SavedParams = [.. p.Select(t => IL.DeclareLocal(Values.ClrType(t)))];
                        for (var i = 0; i < p.Length; i++)
                        {
                            Load(frame.Height + i, p[i]);
                            IL.Emit(OpCodes.Stloc, frame.SavedParams[i]);
                        }
                    }

                    Load(conditionHeight, I32);
                    IL.Emit(OpCodes.Brfalse, frame.ElseLabel);
                }

                break;
            }

            case 0x05:
            {
                var frame = Top;
                if (frame.Kind != FrameKind.If)
                {
                    throw Invalid("else without if");
                }

                CheckFrameEnd(frame);
                ResetInitialized(frame);
                if (Emitting)
                {
                    IL.Emit(OpCodes.Br, frame.Label);
                }

                if (frame.Live)
                {
                    IL.MarkLabel(frame.ElseLabel);
                    for (var i = 0; i < (frame.SavedParams?.Length ?? 0); i++)
                    {
                        IL.Emit(OpCodes.Ldloc, frame.SavedParams![i]);
                        Store(frame.Height + i, frame.Params[i]);
                    }
                }

                foreach (var type in frame.Params)
                {
                    Push(type);
                }

                frame.Kind = FrameKind.Else;
                frame.Unreachable = false;
                break;
            }

            case 0x0B:
            {
                var frame = Top;
                CheckFrameEnd(frame);
                ResetInitialized(frame);
                if (frame.Kind == FrameKind.If && !AllMatch(frame.Params, frame.Results))
                {
                    throw Invalid("type mismatch");
                }

                if (frame.Kind == FrameKind.TryTable && frame.Exception is not null)
                {
                    EndTryTable(frame);
                }

                if (frame.Live && frame.Kind is FrameKind.Try or FrameKind.Catch)
                {
                    EndLegacyTry(frame);
                }

                if (frame.Live)
                {
                    if (frame.Kind == FrameKind.If)
                    {
                        IL.MarkLabel(frame.ElseLabel);
                    }

                    if (frame.Kind != FrameKind.Loop)
                    {
                        IL.MarkLabel(frame.Label);
                    }
                }

                _frames.RemoveAt(_frames.Count - 1);
                foreach (var type in frame.Results)
                {
                    Push(type);
                }

                if (frame.Kind == FrameKind.Function && frame.Live)
                {
                    Epilogue(frame.Results);
                }

                if (frame.Live)
                {
                    EmitDelegateTarget(frame, afterEnd: frame.Kind != FrameKind.Function);
                }

                break;
            }

            case 0x0C:
            {
                var target = Target(_reader.U32());
                var emit = Emitting;
                var top = _stack.Count;
                PopLabel(target);
                if (emit)
                {
                    CopyToLabel(target, top);
                    Jump(target);
                }

                SetUnreachable();
                break;
            }

            case 0x0D:
            {
                var target = Target(_reader.U32());
                var emit = Emitting;
                var conditionHeight = _stack.Count - 1;
                Pop(I32);
                var top = _stack.Count;
                PopLabel(target);
                foreach (var type in target.LabelTypes)
                {
                    Push(type);
                }

                if (emit)
                {
                    var skip = IL.DefineLabel();
                    Load(conditionHeight, I32);
                    IL.Emit(OpCodes.Brfalse, skip);
                    CopyToLabel(target, top);
                    Jump(target);
                    IL.MarkLabel(skip);
                }

                break;
            }

            case 0x0E:
            {
                var count = _reader.U32();
                var depths = new List<uint>();
                for (var i = 0u; i < count; i++)
                {
                    depths.Add(_reader.U32());
                }

                var defaultDepth = _reader.U32();
                var emit = Emitting;
                var indexHeight = _stack.Count - 1;
                Pop(I32);
                var top = _stack.Count;
                var arity = Target(defaultDepth).LabelTypes.Length;
                foreach (var depth in depths)
                {
                    var target = Target(depth);
                    if (target.LabelTypes.Length != arity)
                    {
                        throw Invalid("type mismatch");
                    }

                    // The values stay as they were popped: a bottom value (unreachable code) meets every label's types.
                    var popped = new WasmValueType?[target.LabelTypes.Length];
                    for (var i = popped.Length - 1; i >= 0; i--)
                    {
                        var actual = PopAny();
                        if (actual is { } known && !ModuleTypes.Matches(_module, known, target.LabelTypes[i]))
                        {
                            throw Invalid("type mismatch");
                        }

                        popped[i] = actual;
                    }

                    foreach (var type in popped)
                    {
                        Push(type);
                    }
                }

                PopLabel(Target(defaultDepth));
                if (emit)
                {
                    var trampolines = new Dictionary<uint, Label>();
                    Label Trampoline(uint depth) => trampolines.TryGetValue(depth, out var label) ? label : trampolines[depth] = IL.DefineLabel();
                    var labels = depths.Select(Trampoline).ToArray();
                    var defaultLabel = Trampoline(defaultDepth);
                    Load(indexHeight, I32);
                    IL.Emit(OpCodes.Switch, labels);
                    IL.Emit(OpCodes.Br, defaultLabel);
                    foreach (var (depth, label) in trampolines)
                    {
                        IL.MarkLabel(label);
                        var target = Target(depth);
                        CopyToLabel(target, top);
                        Jump(target);
                    }
                }

                SetUnreachable();
                break;
            }

            case 0x0F:
            {
                var target = _frames[0];
                var emit = Emitting;
                var top = _stack.Count;
                PopLabel(target);
                if (emit)
                {
                    CopyToLabel(target, top);
                    Jump(target);
                }

                SetUnreachable();
                break;
            }

            case 0x10:
            {
                var index = _reader.U32();
                if (index >= _module.Functions.Count)
                {
                    throw Invalid("unknown function");
                }

                var type = _module.Functions[(int)index];
                if (index < _module.ImportedFunctions)
                {
                    var delegateType = Signatures.DelegateType(type);
                    CallFunction(type, () =>
                    {
                        LoadElement(FunctionsField, index);
                        IL.Emit(OpCodes.Ldfld, TypedField);
                        IL.Emit(OpCodes.Castclass, delegateType);
                    }, () => IL.Emit(OpCodes.Callvirt, delegateType.GetMethod("Invoke")!));
                }
                else
                {
                    CallFunction(type, () => IL.Emit(OpCodes.Ldarg_0), () => IL.Emit(OpCodes.Call, _methods![(int)index]!));
                }

                break;
            }

            case 0x11:
            {
                var typeIndex = _reader.U32();
                var tableIndex = _reader.U32();
                var table = TableType(tableIndex);
                var type = FunctionTypeAt(typeIndex);
                if (!ModuleTypes.Matches(_module, table.ElementType, WasmValueType.FuncRef))
                {
                    throw Invalid("type mismatch");
                }

                var indexHeight = _stack.Count - 1;
                Pop(I32);
                var delegateType = Signatures.DelegateType(type);
                CallFunction(type, () =>
                {
                    LoadElement(TablesField, tableIndex);
                    Load(indexHeight, I32);
                    LoadElement(RttsField, typeIndex);
                    Call(nameof(Ops.ResolveIndirect));
                    IL.Emit(OpCodes.Castclass, delegateType);
                }, () => IL.Emit(OpCodes.Callvirt, delegateType.GetMethod("Invoke")!));
                break;
            }

            case 0x08:
                Throw(_reader.U32());
                break;
            case 0x0A:
            {
                var emit = Emitting;
                var height = _stack.Count - 1;
                Pop(ExnRef);
                if (emit)
                {
                    Load(height, ExnRef);
                    Call(nameof(Ops.ThrowRef));
                }

                SetUnreachable();
                break;
            }

            case 0x1F:
                TryTable();
                break;
            case 0x06:
                LegacyTry();
                break;
            case 0x07:
                LegacyCatch(_reader.U32());
                break;
            case 0x19:
                LegacyCatch(null);
                break;
            case 0x18:
                Delegate(_reader.U32());
                break;
            case 0x09:
                Rethrow(_reader.U32());
                break;
            case 0x12:
            {
                var index = _reader.U32();
                if (index >= _module.Functions.Count)
                {
                    throw Invalid("unknown function");
                }

                var type = _module.Functions[(int)index];
                if (index < _module.ImportedFunctions)
                {
                    var delegateType = Signatures.DelegateType(type);
                    ReturnCall(type, () =>
                    {
                        LoadElement(FunctionsField, index);
                        IL.Emit(OpCodes.Ldfld, TypedField);
                        IL.Emit(OpCodes.Castclass, delegateType);
                    }, () => IL.Emit(OpCodes.Callvirt, delegateType.GetMethod("Invoke")!));
                }
                else
                {
                    ReturnCall(type, () => IL.Emit(OpCodes.Ldarg_0), () => IL.Emit(OpCodes.Call, _methods![(int)index]!));
                }

                break;
            }

            case 0x13:
            {
                var typeIndex = _reader.U32();
                var tableIndex = _reader.U32();
                var table = TableType(tableIndex);
                var type = FunctionTypeAt(typeIndex);
                if (!ModuleTypes.Matches(_module, table.ElementType, WasmValueType.FuncRef))
                {
                    throw Invalid("type mismatch");
                }

                var indexHeight = _stack.Count - 1;
                Pop(I32);
                var delegateType = Signatures.DelegateType(type);
                ReturnCall(type, () =>
                {
                    LoadElement(TablesField, tableIndex);
                    Load(indexHeight, I32);
                    LoadElement(RttsField, typeIndex);
                    Call(nameof(Ops.ResolveIndirect));
                    IL.Emit(OpCodes.Castclass, delegateType);
                }, () => IL.Emit(OpCodes.Callvirt, delegateType.GetMethod("Invoke")!));
                break;
            }

            case 0x14 or 0x15:
                CallRef(op == 0x15);
                break;
            case 0xD4:
            {
                var emit = Emitting;
                var height = _stack.Count - 1;
                var type = PopReference();
                Push(type is { } known ? WasmValueType.Ref(known.Heap, false) : ModuleTypes.BottomReference);
                if (emit)
                {
                    Load(height, WasmValueType.FuncRef);
                    Call(nameof(Ops.NonNull));
                    Store(height, WasmValueType.FuncRef);
                }

                break;
            }

            case 0xD5:
            {
                var target = Target(_reader.U32());
                var emit = Emitting;
                var height = _stack.Count - 1;
                var type = PopReference();
                var top = _stack.Count;
                PopLabel(target);
                foreach (var labelType in target.LabelTypes)
                {
                    Push(labelType);
                }

                Push(type is { } known ? WasmValueType.Ref(known.Heap, false) : ModuleTypes.BottomReference);
                if (emit)
                {
                    var skip = IL.DefineLabel();
                    Load(height, WasmValueType.FuncRef);
                    IL.Emit(OpCodes.Brtrue, skip);
                    CopyToLabel(target, top);
                    Jump(target);
                    IL.MarkLabel(skip);
                }

                break;
            }

            case 0xD6:
            {
                var target = Target(_reader.U32());
                var labelTypes = target.LabelTypes;
                if (labelTypes.Length == 0 || !labelTypes[^1].IsReference)
                {
                    throw Invalid("type mismatch");
                }

                var emit = Emitting;
                var height = _stack.Count - 1;
                var type = PopReference();
                if (type is { } known && !ModuleTypes.Matches(_module, WasmValueType.Ref(known.Heap, false), labelTypes[^1]))
                {
                    throw Invalid("type mismatch");
                }

                // The label's values: the ones below the reference, then the (non-null) reference itself in its slot.
                for (var i = labelTypes.Length - 2; i >= 0; i--)
                {
                    Pop(labelTypes[i]);
                }

                for (var i = 0; i < labelTypes.Length - 1; i++)
                {
                    Push(labelTypes[i]);
                }

                if (emit)
                {
                    var skip = IL.DefineLabel();
                    Load(height, WasmValueType.FuncRef);
                    IL.Emit(OpCodes.Brfalse, skip);
                    CopyToLabel(target, height + 1);
                    Jump(target);
                    IL.MarkLabel(skip);
                }

                break;
            }

            case 0xD3:
            {
                var eq = WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Eq), true);
                Op([eq, eq], I32, null, () => Call(nameof(Ops.RefEq)));
                break;
            }

            case 0xFB:
                Gc();
                break;
            case 0xFD:
                Simd();
                break;
            case 0xFE:
                Atomic();
                break;

            case 0x1A:
                PopAny();
                break;
            case 0x1B:
                Select(null);
                break;
            case 0x1C:
            {
                if (_reader.U32() != 1)
                {
                    throw Invalid("invalid result arity");
                }

                var selectType = _reader.ValueType();
                ModuleTypes.Check(_module, selectType, _offset);
                Select(selectType);
                break;
            }

            case 0x20:
            {
                var index = _reader.U32();
                var type = Local(index);
                if (!_initialized[index])
                {
                    throw Invalid("uninitialized local");
                }

                Op([], type, null, () => LoadLocal(index));
                break;
            }

            case 0x21:
            {
                var index = _reader.U32();
                Op([Local(index)], null, null, () => StoreLocal(index));
                Initialize(index);
                break;
            }

            case 0x22:
            {
                var index = _reader.U32();
                var type = Local(index);
                Op([type], type, null, () =>
                {
                    Emit(OpCodes.Dup);
                    StoreLocal(index);
                });
                Initialize(index);
                break;
            }

            case 0x23:
            {
                var index = _reader.U32();
                var type = GlobalType(index);
                Op([], type.ValueType, () => LoadElement(GlobalsField, index), () => Call("GlobalGet" + Kind(type.ValueType)));
                break;
            }

            case 0x24:
            {
                var index = _reader.U32();
                var type = GlobalType(index);
                if (!type.Mutable)
                {
                    throw Invalid("global is immutable");
                }

                Op([type.ValueType], null, () => LoadElement(GlobalsField, index), () => Call("GlobalSet" + Kind(type.ValueType)));
                break;
            }

            case 0x25:
            {
                var index = _reader.U32();
                var table = TableType(index);
                Op([I32], table.ElementType, () => LoadElement(TablesField, index), () => Call(nameof(Ops.TableGet)));
                break;
            }

            case 0x26:
            {
                var index = _reader.U32();
                var table = TableType(index);
                Op([I32, table.ElementType], null, () => LoadElement(TablesField, index), () => Call(nameof(Ops.TableSet)));
                break;
            }

            case >= 0x28 and <= 0x3E:
                MemoryAccess(op);
                break;
            case 0x3F:
                ZeroByte();
                RequireMemory();
                Op([], I32, LoadMemory, () => Call(nameof(Ops.MemorySize)));
                break;
            case 0x40:
                ZeroByte();
                RequireMemory();
                Op([I32], I32, LoadMemory, () => Call(nameof(Ops.MemoryGrow)));
                break;
            case 0x41:
            {
                var value = _reader.S32();
                Op([], I32, null, () => IL.Emit(OpCodes.Ldc_I4, value));
                break;
            }

            case 0x42:
            {
                var value = _reader.S64();
                Op([], I64, null, () => IL.Emit(OpCodes.Ldc_I8, value));
                break;
            }

            case 0x43:
            {
                var bits = _reader.F32Bits();
                var value = BitConverter.Int32BitsToSingle(bits);
                Op([], F32, null, () =>
                {
                    // A signaling NaN, and the constants the JIT folds arithmetic with (see Ops.F32Constant).
                    if ((float.IsNaN(value) && (bits & 0x0040_0000) == 0) || Math.Abs(value) is 0f or 1f)
                    {
                        IL.Emit(OpCodes.Ldc_I4, bits);
                        Call(nameof(Ops.F32Constant));
                    }
                    else
                    {
                        IL.Emit(OpCodes.Ldc_R4, value);
                    }
                });
                break;
            }

            case 0x44:
            {
                var bits = _reader.F64Bits();
                var value = BitConverter.Int64BitsToDouble(bits);
                Op([], F64, null, () =>
                {
                    if ((double.IsNaN(value) && (bits & 0x0008_0000_0000_0000) == 0) || Math.Abs(value) is 0d or 1d)
                    {
                        IL.Emit(OpCodes.Ldc_I8, bits);
                        Call(nameof(Ops.F64Constant));
                    }
                    else
                    {
                        IL.Emit(OpCodes.Ldc_R8, value);
                    }
                });
                break;
            }

            case >= 0x45 and <= 0xC4:
                Numeric(op);
                break;

            case 0xD0:
            {
                var type = _reader.HeapType();
                ModuleTypes.Check(_module, type, _offset);
                Op([], type, null, () => Emit(OpCodes.Ldnull));
                break;
            }

            case 0xD1:
            {
                var emit = Emitting;
                var height = _stack.Count - 1;
                var type = PopAny();
                if (type is { IsReference: false })
                {
                    throw Invalid("type mismatch");
                }

                Push(I32);
                if (emit)
                {
                    Load(height, WasmValueType.FuncRef);
                    Emit(OpCodes.Ldnull);
                    Emit(OpCodes.Ceq);
                    Store(height, I32);
                }

                break;
            }

            case 0xD2:
            {
                var index = _reader.U32();
                if (index >= _module.Functions.Count)
                {
                    throw Invalid("unknown function");
                }

                if (!_declaredReferences.Contains(index))
                {
                    throw Invalid("undeclared function reference");
                }

                var functionType = new WasmHeapType(WasmHeapKind.Concrete, _module.FunctionTypeIndexSpace[(int)index]);
                Op([], WasmValueType.Ref(functionType, false), null, () => LoadElement(FunctionsField, index));
                break;
            }

            case 0xFC:
                Prefixed();
                break;
            default:
                throw WasmReader.Malformed("illegal opcode", _offset);
        }
    }

    /// <summary>Pops a reference of any reference type (null in unreachable code, where it is the bottom type).</summary>
    private WasmValueType? PopReference()
    {
        var type = PopAny();
        return type is { IsReference: false } ? throw Invalid("type mismatch") : type;
    }

    /// <summary>
    /// call_ref and return_call_ref: the operand is a (ref null $t) of a function type; a null reference traps, the call
    /// goes through the function's typed delegate as call_indirect's does, without a type check (validation proved it).
    /// </summary>
    private void CallRef(bool tail)
    {
        var typeIndex = _reader.U32();
        var type = FunctionTypeAt(typeIndex);
        var referenceHeight = _stack.Count - 1;
        Pop(WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Concrete, typeIndex), true));
        var delegateType = Signatures.DelegateType(type);
        void Prefix()
        {
            Load(referenceHeight, WasmValueType.FuncRef);
            Call(nameof(Ops.FunctionTarget));
            IL.Emit(OpCodes.Castclass, delegateType);
        }

        void Invoke() => IL.Emit(OpCodes.Callvirt, delegateType.GetMethod("Invoke")!);
        if (tail)
        {
            ReturnCall(type, Prefix, Invoke);
        }
        else
        {
            CallFunction(type, Prefix, Invoke);
        }
    }

    // Exception handling.

    private WasmTagType TagType(uint index) =>
        index < _module.Tags.Count ? _module.Tags[(int)index] : throw Invalid($"unknown tag {index}");

    private void Throw(uint tag)
    {
        var parameters = TagType(tag).Type.Parameters;
        var emit = Emitting;
        var baseHeight = _stack.Count - parameters.Count;
        for (var i = parameters.Count - 1; i >= 0; i--)
        {
            Pop(parameters[i]);
        }

        if (emit)
        {
            LoadInstanceAnd(tag);
            IL.Emit(OpCodes.Ldc_I4, parameters.Count);
            IL.Emit(OpCodes.Newarr, typeof(object));
            for (var i = 0; i < parameters.Count; i++)
            {
                IL.Emit(OpCodes.Dup);
                IL.Emit(OpCodes.Ldc_I4, i);
                Load(baseHeight + i, parameters[i]);
                var clr = Values.ClrType(parameters[i]);
                if (clr.IsValueType)
                {
                    IL.Emit(OpCodes.Box, clr);
                }

                IL.Emit(OpCodes.Stelem_Ref);
            }

            Call(nameof(Ops.Throw));
        }

        SetUnreachable();
    }

    /// <summary>
    /// try_table: the body runs in a CLR try region that catches <see cref="WasmTagException"/> only (traps and host
    /// exceptions pass); its handler leaves to a dispatch after the region that restores the call depth, tests the clauses
    /// in order, copies the payload (and the exception for the _ref clauses) into the target's slots and branches there,
    /// or throws the exception again. A try_table without clauses is a block.
    /// </summary>
    private void TryTable()
    {
        var (parameters, results) = BlockType();
        var count = _reader.U32();
        var clauses = new List<CatchClause>();
        for (var i = 0u; i < count; i++)
        {
            var kindOffset = _reader.Position;
            var kind = _reader.Byte();
            if (kind > 3)
            {
                throw WasmReader.Malformed("malformed catch clause", kindOffset);
            }

            var clause = (CatchKind)kind;
            var tag = clause is CatchKind.Catch or CatchKind.CatchRef ? _reader.U32() : 0u;
            // The labels of the clauses are those around the try_table, not its own.
            var target = Target(_reader.U32());
            WasmValueType[] payload = clause is CatchKind.Catch or CatchKind.CatchRef ? [.. TagType(tag).Type.Parameters] : [];
            WasmValueType[] carried = clause is CatchKind.CatchRef or CatchKind.CatchAllRef ? [.. payload, NonNullExnRef] : payload;
            var label = target.LabelTypes;
            if (label.Length != carried.Length || carried.Where((t, j) => !Matches(t, label[j])).Any())
            {
                throw Invalid("type mismatch");
            }

            clauses.Add(new CatchClause(clause, tag, target));
        }

        var frame = PushFrame(FrameKind.TryTable, parameters, results);
        if (!frame.Live || clauses.Count == 0)
        {
            return;
        }

        frame.Clauses = [.. clauses];
        frame.Exception = IL.DeclareLocal(typeof(WasmTagException));
        frame.SavedDepth = IL.DeclareLocal(typeof(int));
        Call("get_Depth");
        IL.Emit(OpCodes.Stloc, frame.SavedDepth);
        IL.BeginExceptionBlock();
        _tryLevel++;
    }

    private void EndTryTable(Frame frame)
    {
        var dispatch = IL.DefineLabel();
        IL.Emit(OpCodes.Leave, frame.Label);
        EmitDelegateTarget(frame, afterEnd: false);
        IL.BeginCatchBlock(typeof(WasmTagException));
        IL.Emit(OpCodes.Stloc, frame.Exception!);
        IL.Emit(OpCodes.Leave, dispatch);
        IL.EndExceptionBlock();
        _tryLevel--;

        IL.MarkLabel(dispatch);
        // The frames the exception unwound did not run their epilogues.
        IL.Emit(OpCodes.Ldloc, frame.SavedDepth!);
        Call("set_Depth");
        foreach (var clause in frame.Clauses)
        {
            var next = IL.DefineLabel();
            var target = clause.Target;
            var label = target.LabelTypes;
            var payloadCount = 0;
            if (clause.Kind is CatchKind.Catch or CatchKind.CatchRef)
            {
                IL.Emit(OpCodes.Ldloc, frame.Exception!);
                IL.Emit(OpCodes.Callvirt, ExceptionTagGetter);
                LoadElement(TagsField, clause.Tag);
                IL.Emit(OpCodes.Bne_Un, next);
                payloadCount = _module.Tags[(int)clause.Tag].Type.Parameters.Count;
                StorePayload(frame.Exception!, label[..payloadCount], target.Height);
            }

            if (clause.Kind is CatchKind.CatchRef or CatchKind.CatchAllRef)
            {
                IL.Emit(OpCodes.Ldloc, frame.Exception!);
                Store(target.Height + payloadCount, label[payloadCount]);
            }

            Jump(target);
            IL.MarkLabel(next);
        }

        IL.Emit(OpCodes.Ldloc, frame.Exception!);
        IL.Emit(OpCodes.Throw);
    }

    /// <summary>Copies a caught exception's payload into the slots from <paramref name="height"/> on, as the given types.</summary>
    private void StorePayload(LocalBuilder exception, WasmValueType[] types, int height)
    {
        if (types.Length == 0)
        {
            return;
        }

        _payload ??= IL.DeclareLocal(typeof(object[]));
        IL.Emit(OpCodes.Ldloc, exception);
        Call(nameof(Ops.CatchPayload));
        IL.Emit(OpCodes.Stloc, _payload);
        for (var i = 0; i < types.Length; i++)
        {
            IL.Emit(OpCodes.Ldloc, _payload);
            IL.Emit(OpCodes.Ldc_I4, i);
            IL.Emit(OpCodes.Ldelem_Ref);
            var clr = Values.ClrType(types[i]);
            if (clr.IsValueType)
            {
                IL.Emit(OpCodes.Unbox_Any, clr);
            }

            Store(height + i, types[i]);
        }
    }

    // The legacy exception handling (try, catch, catch_all, delegate, rethrow), which WebAssembly 3.0 replaced with
    // try_table. A try's body is a CLR try region catching WasmTagException only (traps and host exceptions pass), as a
    // try_table's: its handler leaves to a dispatch after the region that restores the call depth; each catch clause tests
    // its tag there and its handler code follows the test, so the handlers run outside the region; without a match the
    // exception is thrown again. delegate leaves the region's handler to its target's delegate target and throws there,
    // so only the handlers around the target see the exception. rethrow throws the exception its catch caught.

    private void LegacyTry()
    {
        var (parameters, results) = BlockType();
        var frame = PushFrame(FrameKind.Try, parameters, results);
        if (!frame.Live)
        {
            return;
        }

        frame.Exception = IL.DeclareLocal(typeof(WasmTagException));
        frame.SavedDepth = IL.DeclareLocal(typeof(int));
        Call("get_Depth");
        IL.Emit(OpCodes.Stloc, frame.SavedDepth);
        IL.BeginExceptionBlock();
        _tryLevel++;
    }

    /// <summary>Closes a legacy try's CLR try region: its handler keeps the exception and leaves to the dispatch after it.</summary>
    private void CloseLegacyTry(Frame frame)
    {
        var dispatch = IL.DefineLabel();
        if (Emitting)
        {
            IL.Emit(OpCodes.Leave, frame.Label);
        }

        EmitDelegateTarget(frame, afterEnd: false);
        IL.BeginCatchBlock(typeof(WasmTagException));
        IL.Emit(OpCodes.Stloc, frame.Exception!);
        IL.Emit(OpCodes.Leave, dispatch);
        IL.EndExceptionBlock();
        _tryLevel--;

        IL.MarkLabel(dispatch);
        // The frames the exception unwound did not run their epilogues.
        IL.Emit(OpCodes.Ldloc, frame.SavedDepth!);
        Call("set_Depth");
    }

    /// <summary>catch x (tag is the index) and catch_all (tag is null): ends the body or the previous handler.</summary>
    private void LegacyCatch(uint? tag)
    {
        var frame = Top;
        if (frame.Kind is not (FrameKind.Try or FrameKind.Catch))
        {
            throw Invalid(tag is null ? "catch_all without try" : "catch without try");
        }

        WasmValueType[] payload = tag is { } index ? [.. TagType(index).Type.Parameters] : [];
        CheckFrameEnd(frame);
        ResetInitialized(frame);
        if (frame.Live)
        {
            if (frame.Kind == FrameKind.Try)
            {
                CloseLegacyTry(frame);
            }
            else
            {
                if (Emitting)
                {
                    IL.Emit(OpCodes.Br, frame.Label);
                }

                IL.MarkLabel(frame.NextCatch);
            }

            if (tag is { } caught)
            {
                frame.NextCatch = IL.DefineLabel();
                IL.Emit(OpCodes.Ldloc, frame.Exception!);
                IL.Emit(OpCodes.Callvirt, ExceptionTagGetter);
                LoadElement(TagsField, caught);
                IL.Emit(OpCodes.Bne_Un, frame.NextCatch);
                StorePayload(frame.Exception!, payload, frame.Height);
            }
        }

        foreach (var type in payload)
        {
            Push(type);
        }

        frame.Kind = tag is null ? FrameKind.CatchAll : FrameKind.Catch;
        frame.Unreachable = false;
    }

    /// <summary>The end of a legacy try without catch_all: an exception no clause matched is thrown again.</summary>
    private void EndLegacyTry(Frame frame)
    {
        if (frame.Kind == FrameKind.Try)
        {
            CloseLegacyTry(frame);
        }
        else
        {
            if (Emitting)
            {
                IL.Emit(OpCodes.Br, frame.Label);
            }

            IL.MarkLabel(frame.NextCatch);
        }

        IL.Emit(OpCodes.Ldloc, frame.Exception!);
        IL.Emit(OpCodes.Throw);
    }

    /// <summary>delegate l: ends a try without handlers; an exception of its body goes to the handlers around label l (of
    /// the context outside the try; the function's label hands it to the caller).</summary>
    private void Delegate(uint depth)
    {
        var frame = Top;
        if (frame.Kind != FrameKind.Try)
        {
            throw Invalid("delegate without try");
        }

        CheckFrameEnd(frame);
        ResetInitialized(frame);
        _frames.RemoveAt(_frames.Count - 1);
        var target = Target(depth);
        if (frame.Live)
        {
            _delegated ??= IL.DeclareLocal(typeof(WasmTagException));
            var delegateTarget = target.DelegateTarget ??= IL.DefineLabel();
            if (!frame.Unreachable)
            {
                IL.Emit(OpCodes.Leave, frame.Label);
            }

            EmitDelegateTarget(frame, afterEnd: false);
            IL.BeginCatchBlock(typeof(WasmTagException));
            IL.Emit(OpCodes.Stloc, _delegated);
            IL.Emit(OpCodes.Leave, delegateTarget);
            IL.EndExceptionBlock();
            _tryLevel--;
            IL.MarkLabel(frame.Label);
        }

        foreach (var type in frame.Results)
        {
            Push(type);
        }
    }

    /// <summary>
    /// Throws a delegated exception again at the frame's delegate target, if a delegate uses it: inside the frame's open CLR
    /// try region (its handlers see the exception), or after the frame's end, at the try level of its label (the handlers
    /// around the frame see it).
    /// </summary>
    private void EmitDelegateTarget(Frame frame, bool afterEnd)
    {
        if (frame.DelegateTarget is not { } target)
        {
            return;
        }

        frame.DelegateTarget = null;
        var skip = IL.DefineLabel();
        if (afterEnd)
        {
            IL.Emit(OpCodes.Br, skip);
        }

        IL.MarkLabel(target);
        IL.Emit(OpCodes.Ldloc, _delegated!);
        IL.Emit(OpCodes.Throw);
        IL.MarkLabel(skip);
    }

    /// <summary>rethrow l: label l must be a catch or catch_all handler of a legacy try; throws the exception it caught.</summary>
    private void Rethrow(uint depth)
    {
        var target = Target(depth);
        if (target.Kind is not (FrameKind.Catch or FrameKind.CatchAll))
        {
            throw Invalid("invalid rethrow label");
        }

        if (Emitting)
        {
            IL.Emit(OpCodes.Ldloc, target.Exception!);
            IL.Emit(OpCodes.Throw);
        }

        SetUnreachable();
    }

    private void Select(WasmValueType? declared)
    {
        var emit = Emitting;
        var height = _stack.Count;
        Pop(I32);
        WasmValueType? type;
        if (declared is { } t)
        {
            Pop(t);
            Pop(t);
            type = t;
        }
        else
        {
            var second = PopAny();
            var first = PopAny();
            if (first is { IsReference: true } || second is { IsReference: true })
            {
                throw Invalid("type mismatch");
            }

            if (first is { } a && second is { } b && a != b)
            {
                throw Invalid("type mismatch");
            }

            type = first ?? second;
        }

        Push(type);
        if (emit)
        {
            var keep = IL.DefineLabel();
            Load(height - 1, I32);
            IL.Emit(OpCodes.Brtrue, keep);
            Load(height - 2, type!.Value);
            Store(height - 3, type.Value);
            IL.MarkLabel(keep);
        }
    }

    private void MemoryAccess(byte op)
    {
        var (type, size, name, store) = op switch
        {
            0x28 => (I32, 4, "I32Load", false),
            0x29 => (I64, 8, "I64Load", false),
            0x2A => (F32, 4, "F32Load", false),
            0x2B => (F64, 8, "F64Load", false),
            0x2C => (I32, 1, "I32Load8S", false),
            0x2D => (I32, 1, "I32Load8U", false),
            0x2E => (I32, 2, "I32Load16S", false),
            0x2F => (I32, 2, "I32Load16U", false),
            0x30 => (I64, 1, "I64Load8S", false),
            0x31 => (I64, 1, "I64Load8U", false),
            0x32 => (I64, 2, "I64Load16S", false),
            0x33 => (I64, 2, "I64Load16U", false),
            0x34 => (I64, 4, "I64Load32S", false),
            0x35 => (I64, 4, "I64Load32U", false),
            0x36 => (I32, 4, "I32Store", true),
            0x37 => (I64, 8, "I64Store", true),
            0x38 => (F32, 4, "F32Store", true),
            0x39 => (F64, 8, "F64Store", true),
            0x3A => (I32, 1, "I32Store8", true),
            0x3B => (I32, 2, "I32Store16", true),
            0x3C => (I64, 1, "I64Store8", true),
            0x3D => (I64, 2, "I64Store16", true),
            _ => (I64, 4, "I64Store32", true),
        };
        var (align, offset) = MemArgument();
        if (1UL << align > (ulong)size)
        {
            throw Invalid("alignment must not be larger than natural");
        }

        if (store)
        {
            Op([I32, type], null, LoadMemory, () =>
            {
                IL.Emit(OpCodes.Ldc_I8, offset);
                Call(name);
            });
        }
        else
        {
            Op([I32], type, LoadMemory, () =>
            {
                IL.Emit(OpCodes.Ldc_I8, offset);
                Call(name);
            });
        }
    }

    /// <summary>The atomic instructions of the threads proposal (prefix 0xFE): alignment must be exactly the natural one.</summary>
    private void Atomic()
    {
        var sub = _reader.U32();
        if (sub == 0x03)
        {
            ZeroByte();
            Op([], null, null, () => Call(nameof(Ops.AtomicFence)));
            return;
        }

        var (type, size) = sub switch
        {
            0x00 or 0x01 => (I32, 4),
            0x02 => (I64, 8),
            0x10 or 0x17 => (I32, 4),
            0x11 or 0x18 => (I64, 8),
            0x12 or 0x19 => (I32, 1),
            0x13 or 0x1A => (I32, 2),
            0x14 or 0x1B => (I64, 1),
            0x15 or 0x1C => (I64, 2),
            0x16 or 0x1D => (I64, 4),
            >= 0x1E and <= 0x4E => ((sub - 0x1E) % 7) switch
            {
                0 => (I32, 4),
                1 => (I64, 8),
                2 => (I32, 1),
                3 => (I32, 2),
                4 => (I64, 1),
                5 => (I64, 2),
                _ => (I64, 4),
            },
            _ => throw WasmReader.Malformed("illegal opcode", _offset),
        };
        var (align, offset) = MemArgument();
        if (1UL << align != (ulong)size)
        {
            throw Invalid("alignment must be equal to natural");
        }

        switch (sub)
        {
            case 0x00:
                Op([I32, I32], I32, LoadMemory, () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    Call(nameof(Ops.AtomicNotify));
                });
                break;
            case 0x01 or 0x02:
                Op([I32, type, I64], I32, () => IL.Emit(OpCodes.Ldarg_0), () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    Call(sub == 0x01 ? nameof(Ops.AtomicWait32) : nameof(Ops.AtomicWait64));
                });
                break;
            case <= 0x16:
                Op([I32], type, LoadMemory, () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    IL.Emit(OpCodes.Ldc_I4, size);
                    Call(type == I32 ? nameof(Ops.I32AtomicLoad) : nameof(Ops.I64AtomicLoad));
                });
                break;
            case <= 0x1D:
                Op([I32, type], null, LoadMemory, () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    IL.Emit(OpCodes.Ldc_I4, size);
                    Call(type == I32 ? nameof(Ops.I32AtomicStore) : nameof(Ops.I64AtomicStore));
                });
                break;
            case < 0x48:
                // add, sub, and, or, xor, xchg: the operation numbers of Ops.AtomicReadModifyWrite.
                var operation = (int)(sub - 0x1E) / 7;
                Op([I32, type], type, LoadMemory, () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    IL.Emit(OpCodes.Ldc_I4, size);
                    IL.Emit(OpCodes.Ldc_I4, operation);
                    Call(type == I32 ? nameof(Ops.I32AtomicRmw) : nameof(Ops.I64AtomicRmw));
                });
                break;
            default:
                Op([I32, type, type], type, LoadMemory, () =>
                {
                    IL.Emit(OpCodes.Ldc_I8, offset);
                    IL.Emit(OpCodes.Ldc_I4, size);
                    Call(type == I32 ? nameof(Ops.I32AtomicCmpxchg) : nameof(Ops.I64AtomicCmpxchg));
                });
                break;
        }
    }

    private void Numeric(byte op)
    {
        var zero = OpCodes.Ldc_I4_0;
        switch (op)
        {
            case 0x45: Op([I32], I32, null, () => { Emit(OpCodes.Ldc_I4_0); Emit(OpCodes.Ceq); }); break;
            case 0x46: Compare(I32, OpCodes.Ceq); break;
            case 0x47: Compare(I32, OpCodes.Ceq, zero); break;
            case 0x48: Compare(I32, OpCodes.Clt); break;
            case 0x49: Compare(I32, OpCodes.Clt_Un); break;
            case 0x4A: Compare(I32, OpCodes.Cgt); break;
            case 0x4B: Compare(I32, OpCodes.Cgt_Un); break;
            case 0x4C: Compare(I32, OpCodes.Cgt, zero); break;
            case 0x4D: Compare(I32, OpCodes.Cgt_Un, zero); break;
            case 0x4E: Compare(I32, OpCodes.Clt, zero); break;
            case 0x4F: Compare(I32, OpCodes.Clt_Un, zero); break;
            case 0x50: Op([I64], I32, null, () => { IL.Emit(OpCodes.Ldc_I8, 0L); Emit(OpCodes.Ceq); }); break;
            case 0x51: Compare(I64, OpCodes.Ceq); break;
            case 0x52: Compare(I64, OpCodes.Ceq, zero); break;
            case 0x53: Compare(I64, OpCodes.Clt); break;
            case 0x54: Compare(I64, OpCodes.Clt_Un); break;
            case 0x55: Compare(I64, OpCodes.Cgt); break;
            case 0x56: Compare(I64, OpCodes.Cgt_Un); break;
            case 0x57: Compare(I64, OpCodes.Cgt, zero); break;
            case 0x58: Compare(I64, OpCodes.Cgt_Un, zero); break;
            case 0x59: Compare(I64, OpCodes.Clt, zero); break;
            case 0x5A: Compare(I64, OpCodes.Clt_Un, zero); break;
            case 0x5B: Compare(F32, OpCodes.Ceq); break;
            case 0x5C: Compare(F32, OpCodes.Ceq, zero); break;
            case 0x5D: Compare(F32, OpCodes.Clt); break;
            case 0x5E: Compare(F32, OpCodes.Cgt); break;
            case 0x5F: Compare(F32, OpCodes.Cgt_Un, zero); break;
            case 0x60: Compare(F32, OpCodes.Clt_Un, zero); break;
            case 0x61: Compare(F64, OpCodes.Ceq); break;
            case 0x62: Compare(F64, OpCodes.Ceq, zero); break;
            case 0x63: Compare(F64, OpCodes.Clt); break;
            case 0x64: Compare(F64, OpCodes.Cgt); break;
            case 0x65: Compare(F64, OpCodes.Cgt_Un, zero); break;
            case 0x66: Compare(F64, OpCodes.Clt_Un, zero); break;
            case 0x67: UnaryCall(I32, "I32Clz"); break;
            case 0x68: UnaryCall(I32, "I32Ctz"); break;
            case 0x69: UnaryCall(I32, "I32Popcnt"); break;
            case 0x6A: Binary(I32, OpCodes.Add); break;
            case 0x6B: Binary(I32, OpCodes.Sub); break;
            case 0x6C: Binary(I32, OpCodes.Mul); break;
            case 0x6D: BinaryCall(I32, "I32DivS"); break;
            case 0x6E: BinaryCall(I32, "I32DivU"); break;
            case 0x6F: BinaryCall(I32, "I32RemS"); break;
            case 0x70: BinaryCall(I32, "I32RemU"); break;
            case 0x71: Binary(I32, OpCodes.And); break;
            case 0x72: Binary(I32, OpCodes.Or); break;
            case 0x73: Binary(I32, OpCodes.Xor); break;
            case 0x74: BinaryCall(I32, "I32Shl"); break;
            case 0x75: BinaryCall(I32, "I32ShrS"); break;
            case 0x76: BinaryCall(I32, "I32ShrU"); break;
            case 0x77: BinaryCall(I32, "I32Rotl"); break;
            case 0x78: BinaryCall(I32, "I32Rotr"); break;
            case 0x79: UnaryCall(I64, "I64Clz"); break;
            case 0x7A: UnaryCall(I64, "I64Ctz"); break;
            case 0x7B: UnaryCall(I64, "I64Popcnt"); break;
            case 0x7C: Binary(I64, OpCodes.Add); break;
            case 0x7D: Binary(I64, OpCodes.Sub); break;
            case 0x7E: Binary(I64, OpCodes.Mul); break;
            case 0x7F: BinaryCall(I64, "I64DivS"); break;
            case 0x80: BinaryCall(I64, "I64DivU"); break;
            case 0x81: BinaryCall(I64, "I64RemS"); break;
            case 0x82: BinaryCall(I64, "I64RemU"); break;
            case 0x83: Binary(I64, OpCodes.And); break;
            case 0x84: Binary(I64, OpCodes.Or); break;
            case 0x85: Binary(I64, OpCodes.Xor); break;
            case 0x86: BinaryCall(I64, "I64Shl"); break;
            case 0x87: BinaryCall(I64, "I64ShrS"); break;
            case 0x88: BinaryCall(I64, "I64ShrU"); break;
            case 0x89: BinaryCall(I64, "I64Rotl"); break;
            case 0x8A: BinaryCall(I64, "I64Rotr"); break;
            case 0x8B: UnaryCall(F32, "F32Abs"); break;
            case 0x8C: UnaryCall(F32, "F32Neg"); break;
            case 0x8D: UnaryCall(F32, "F32Ceil"); break;
            case 0x8E: UnaryCall(F32, "F32Floor"); break;
            case 0x8F: UnaryCall(F32, "F32Trunc"); break;
            case 0x90: UnaryCall(F32, "F32Nearest"); break;
            case 0x91: UnaryCall(F32, "F32Sqrt"); break;
            case 0x92: Binary(F32, OpCodes.Add); break;
            case 0x93: Binary(F32, OpCodes.Sub); break;
            case 0x94: Binary(F32, OpCodes.Mul); break;
            case 0x95: Binary(F32, OpCodes.Div); break;
            case 0x96: BinaryCall(F32, "F32Min"); break;
            case 0x97: BinaryCall(F32, "F32Max"); break;
            case 0x98: BinaryCall(F32, "F32Copysign"); break;
            case 0x99: UnaryCall(F64, "F64Abs"); break;
            case 0x9A: UnaryCall(F64, "F64Neg"); break;
            case 0x9B: UnaryCall(F64, "F64Ceil"); break;
            case 0x9C: UnaryCall(F64, "F64Floor"); break;
            case 0x9D: UnaryCall(F64, "F64Trunc"); break;
            case 0x9E: UnaryCall(F64, "F64Nearest"); break;
            case 0x9F: UnaryCall(F64, "F64Sqrt"); break;
            case 0xA0: Binary(F64, OpCodes.Add); break;
            case 0xA1: Binary(F64, OpCodes.Sub); break;
            case 0xA2: Binary(F64, OpCodes.Mul); break;
            case 0xA3: Binary(F64, OpCodes.Div); break;
            case 0xA4: BinaryCall(F64, "F64Min"); break;
            case 0xA5: BinaryCall(F64, "F64Max"); break;
            case 0xA6: BinaryCall(F64, "F64Copysign"); break;
            case 0xA7: Convert(I64, I32, OpCodes.Conv_I4); break;
            case 0xA8: ConvertCall(F32, I32, "I32TruncF32S"); break;
            case 0xA9: ConvertCall(F32, I32, "I32TruncF32U"); break;
            case 0xAA: ConvertCall(F64, I32, "I32TruncF64S"); break;
            case 0xAB: ConvertCall(F64, I32, "I32TruncF64U"); break;
            case 0xAC: Convert(I32, I64, OpCodes.Conv_I8); break;
            case 0xAD: Convert(I32, I64, OpCodes.Conv_U8); break;
            case 0xAE: ConvertCall(F32, I64, "I64TruncF32S"); break;
            case 0xAF: ConvertCall(F32, I64, "I64TruncF32U"); break;
            case 0xB0: ConvertCall(F64, I64, "I64TruncF64S"); break;
            case 0xB1: ConvertCall(F64, I64, "I64TruncF64U"); break;
            case 0xB2: Convert(I32, F32, OpCodes.Conv_R4); break;
            case 0xB3: ConvertCall(I32, F32, "F32ConvertI32U"); break;
            case 0xB4: Convert(I64, F32, OpCodes.Conv_R4); break;
            case 0xB5: ConvertCall(I64, F32, "F32ConvertI64U"); break;
            case 0xB6: ConvertCall(F64, F32, nameof(Ops.F32DemoteF64)); break;
            case 0xB7: Convert(I32, F64, OpCodes.Conv_R8); break;
            case 0xB8: ConvertCall(I32, F64, "F64ConvertI32U"); break;
            case 0xB9: Convert(I64, F64, OpCodes.Conv_R8); break;
            case 0xBA: ConvertCall(I64, F64, "F64ConvertI64U"); break;
            case 0xBB: Convert(F32, F64, OpCodes.Conv_R8); break;
            case 0xBC: ConvertCall(F32, I32, "I32ReinterpretF32"); break;
            case 0xBD: ConvertCall(F64, I64, "I64ReinterpretF64"); break;
            case 0xBE: ConvertCall(I32, F32, "F32ReinterpretI32"); break;
            case 0xBF: ConvertCall(I64, F64, "F64ReinterpretI64"); break;
            case 0xC0: Convert(I32, I32, OpCodes.Conv_I1); break;
            case 0xC1: Convert(I32, I32, OpCodes.Conv_I2); break;
            case 0xC2: Convert(I64, I64, OpCodes.Conv_I1, OpCodes.Conv_I8); break;
            case 0xC3: Convert(I64, I64, OpCodes.Conv_I2, OpCodes.Conv_I8); break;
            default: Convert(I64, I64, OpCodes.Conv_I4, OpCodes.Conv_I8); break;
        }
    }

    private void Prefixed()
    {
        var sub = _reader.U32();
        switch (sub)
        {
            case 0: ConvertCall(F32, I32, "I32TruncSatF32S"); break;
            case 1: ConvertCall(F32, I32, "I32TruncSatF32U"); break;
            case 2: ConvertCall(F64, I32, "I32TruncSatF64S"); break;
            case 3: ConvertCall(F64, I32, "I32TruncSatF64U"); break;
            case 4: ConvertCall(F32, I64, "I64TruncSatF32S"); break;
            case 5: ConvertCall(F32, I64, "I64TruncSatF32U"); break;
            case 6: ConvertCall(F64, I64, "I64TruncSatF64S"); break;
            case 7: ConvertCall(F64, I64, "I64TruncSatF64U"); break;
            case 8:
            {
                var segment = DataSegment(_reader.U32());
                ZeroByte();
                RequireMemory();
                Op([I32, I32, I32], null, () => LoadInstanceAnd(segment), () => Call(nameof(Ops.MemoryInit)));
                break;
            }

            case 9:
            {
                var segment = DataSegment(_reader.U32());
                Op([], null, () => LoadInstanceAnd(segment), () => Call(nameof(Ops.DataDrop)));
                break;
            }

            case 10:
                ZeroByte();
                ZeroByte();
                RequireMemory();
                Op([I32, I32, I32], null, LoadMemory, () => Call(nameof(Ops.MemoryCopy)));
                break;
            case 11:
                ZeroByte();
                RequireMemory();
                Op([I32, I32, I32], null, LoadMemory, () => Call(nameof(Ops.MemoryFill)));
                break;
            case 12:
            {
                var segment = ElementSegment(_reader.U32());
                var tableIndex = _reader.U32();
                var table = TableType(tableIndex);
                if (!ModuleTypes.Matches(_module, _module.Elements[(int)segment].Type, table.ElementType))
                {
                    throw Invalid("type mismatch");
                }

                Op([I32, I32, I32], null, () =>
                {
                    LoadInstanceAnd(tableIndex);
                    IL.Emit(OpCodes.Ldc_I4, (int)segment);
                }, () => Call(nameof(Ops.TableInit)));
                break;
            }

            case 13:
            {
                var segment = ElementSegment(_reader.U32());
                Op([], null, () => LoadInstanceAnd(segment), () => Call(nameof(Ops.ElemDrop)));
                break;
            }

            case 14:
            {
                var destination = _reader.U32();
                var source = _reader.U32();
                if (!ModuleTypes.Matches(_module, TableType(source).ElementType, TableType(destination).ElementType))
                {
                    throw Invalid("type mismatch");
                }

                Op([I32, I32, I32], null, () =>
                {
                    LoadElement(TablesField, destination);
                    LoadElement(TablesField, source);
                }, () => Call(nameof(Ops.TableCopy)));
                break;
            }

            case 15:
            {
                var index = _reader.U32();
                var table = TableType(index);
                Op([table.ElementType, I32], I32, () => LoadElement(TablesField, index), () => Call(nameof(Ops.TableGrow)));
                break;
            }

            case 16:
            {
                var index = _reader.U32();
                TableType(index);
                Op([], I32, () => LoadElement(TablesField, index), () => Call(nameof(Ops.TableSize)));
                break;
            }

            case 17:
            {
                var index = _reader.U32();
                var table = TableType(index);
                Op([I32, table.ElementType, I32], null, () => LoadElement(TablesField, index), () => Call(nameof(Ops.TableFill)));
                break;
            }

            default:
                throw WasmReader.Malformed("illegal opcode", _offset);
        }
    }
}
