using System.Reflection.Emit;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>
/// The GC instructions (0xFB): structs, arrays, i31, casts and the extern conversions. They validate with the type system
/// of <see cref="ModuleTypes"/> and call the helpers of <see cref="Ops"/>, which trap on null and outside an array.
/// </summary>
internal sealed partial class FunctionCompiler
{
    private LocalBuilder? _gcTemp;

    private LocalBuilder GcTemp => _gcTemp ??= IL.DeclareLocal(typeof(object));

    private WasmFunctionType FunctionTypeAt(long index) => _module.Definition(index) is { } definition
        ? definition.Kind == CompositeKind.Func ? _module.Types[(int)index] : throw Invalid("type mismatch")
        : throw Invalid("unknown type");

    private TypeDefinition DefinitionOf(uint index, CompositeKind kind) => _module.Definition(index) is { } definition
        ? definition.Kind == kind ? definition : throw Invalid("type mismatch")
        : throw Invalid("unknown type");

    private static WasmValueType RefTo(uint index, bool nullable) => WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Concrete, index), nullable);

    private static WasmValueType Abstract(WasmHeapKind kind, bool nullable) => WasmValueType.Ref(new WasmHeapType(kind), nullable);

    /// <summary>The helper suffix of a field's storage: I8, I16, I32, I64, F32, F64 or Ref.</summary>
    private static string Storage(FieldType field) => field.Packed switch
    {
        8 => "I8",
        16 => "I16",
        _ => Kind(field.Type),
    };

    private void LoadRtt(uint index) => LoadElement(RttsField, index);

    private FieldType MutableElement(uint index)
    {
        var element = DefinitionOf(index, CompositeKind.Array).Fields[0];
        return element.Mutable ? element : throw Invalid("array is immutable");
    }

    /// <summary>A reference type of a cast: its heap type must exist; the operand must be in the same hierarchy.</summary>
    private WasmValueType CastType(WasmHeapType heap, bool nullable)
    {
        var type = WasmValueType.Ref(heap, nullable);
        ModuleTypes.Check(_module, type, _offset);
        return type;
    }

    /// <summary>Pushes what <see cref="Ops.RefTest"/> needs after the reference: the heap kind, the run-time type, the nullability.</summary>
    private void EmitTestArguments(WasmValueType type)
    {
        IL.Emit(OpCodes.Ldc_I4, (int)type.Heap.Kind);
        if (type.Heap.Kind == WasmHeapKind.Concrete)
        {
            LoadRtt(type.Heap.TypeIndex);
        }
        else
        {
            IL.Emit(OpCodes.Ldnull);
        }

        IL.Emit(type.Nullable ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0);
    }

    private void Gc()
    {
        var sub = _reader.U32();
        switch (sub)
        {
            case 0:
            {
                var index = _reader.U32();
                var fields = DefinitionOf(index, CompositeKind.Struct).Fields;
                var emit = Emitting;
                var baseHeight = _stack.Count - fields.Length;
                for (var i = fields.Length - 1; i >= 0; i--)
                {
                    Pop(fields[i].Unpacked);
                }

                Push(RefTo(index, false));
                if (emit)
                {
                    // The new struct waits in a temporary: the result's slot may still hold a field's value.
                    var offsets = _module.Rtts[index].Offsets;
                    LoadRtt(index);
                    Call(nameof(Ops.StructNew));
                    IL.Emit(OpCodes.Stloc, GcTemp);
                    for (var i = 0; i < fields.Length; i++)
                    {
                        IL.Emit(OpCodes.Ldloc, GcTemp);
                        Load(baseHeight + i, fields[i].Unpacked);
                        IL.Emit(OpCodes.Ldc_I4, offsets[i]);
                        Call("StructSet" + Storage(fields[i]));
                    }

                    IL.Emit(OpCodes.Ldloc, GcTemp);
                    Store(baseHeight, RefTo(index, false));
                }

                break;
            }

            case 1:
            {
                var index = _reader.U32();
                if (!DefinitionOf(index, CompositeKind.Struct).Fields.All(f => ModuleTypes.IsDefaultable(f.Type)))
                {
                    throw Invalid("field type is not defaultable");
                }

                Op([], RefTo(index, false), null, () =>
                {
                    LoadRtt(index);
                    Call(nameof(Ops.StructNew));
                });
                break;
            }

            case 2 or 3 or 4:
            {
                var index = _reader.U32();
                var fieldIndex = _reader.U32();
                var fields = DefinitionOf(index, CompositeKind.Struct).Fields;
                if (fieldIndex >= fields.Length)
                {
                    throw Invalid("unknown field");
                }

                var field = fields[fieldIndex];
                if (sub == 2 && field.Packed != 0)
                {
                    throw Invalid("field is packed");
                }

                if (sub != 2 && field.Packed == 0)
                {
                    throw Invalid("field is unpacked");
                }

                var name = "StructGet" + Storage(field) + (sub == 3 ? "S" : sub == 4 ? "U" : string.Empty);
                var offset = _module.Rtts[index].Offsets[fieldIndex];
                Op([RefTo(index, true)], field.Unpacked, null, () =>
                {
                    IL.Emit(OpCodes.Ldc_I4, offset);
                    Call(name);
                });
                break;
            }

            case 5:
            {
                var index = _reader.U32();
                var fieldIndex = _reader.U32();
                var fields = DefinitionOf(index, CompositeKind.Struct).Fields;
                if (fieldIndex >= fields.Length)
                {
                    throw Invalid("unknown field");
                }

                var field = fields[fieldIndex];
                if (!field.Mutable)
                {
                    throw Invalid("field is immutable");
                }

                var offset = _module.Rtts[index].Offsets[fieldIndex];
                Op([RefTo(index, true), field.Unpacked], null, null, () =>
                {
                    IL.Emit(OpCodes.Ldc_I4, offset);
                    Call("StructSet" + Storage(field));
                });
                break;
            }

            case 6:
            {
                var index = _reader.U32();
                var element = DefinitionOf(index, CompositeKind.Array).Fields[0];
                Op([element.Unpacked, I32], RefTo(index, false), () => LoadRtt(index), () => Call("ArrayNew" + Storage(element)));
                break;
            }

            case 7:
            {
                var index = _reader.U32();
                if (!ModuleTypes.IsDefaultable(DefinitionOf(index, CompositeKind.Array).Fields[0].Type))
                {
                    throw Invalid("array type is not defaultable");
                }

                Op([I32], RefTo(index, false), () => LoadRtt(index), () => Call(nameof(Ops.ArrayNewDefault)));
                break;
            }

            case 8:
            {
                var index = _reader.U32();
                var count = _reader.U32();
                var element = DefinitionOf(index, CompositeKind.Array).Fields[0];
                if (count > 10_000)
                {
                    // An implementation limit, as the operand stack of a body must hold every element.
                    throw Invalid("array.new_fixed has too many elements");
                }

                var emit = Emitting;
                var baseHeight = _stack.Count - (int)count;
                for (var i = 0; i < count; i++)
                {
                    Pop(element.Unpacked);
                }

                Push(RefTo(index, false));
                if (emit)
                {
                    LoadRtt(index);
                    IL.Emit(OpCodes.Ldc_I4, (int)count);
                    Call(nameof(Ops.ArrayNewDefault));
                    IL.Emit(OpCodes.Stloc, GcTemp);
                    for (var i = 0; i < count; i++)
                    {
                        IL.Emit(OpCodes.Ldloc, GcTemp);
                        IL.Emit(OpCodes.Ldc_I4, i);
                        Load(baseHeight + i, element.Unpacked);
                        Call("ArraySet" + Storage(element));
                    }

                    IL.Emit(OpCodes.Ldloc, GcTemp);
                    Store(baseHeight, RefTo(index, false));
                }

                break;
            }

            case 9:
            {
                var index = _reader.U32();
                var segment = DataSegment(_reader.U32());
                if (DefinitionOf(index, CompositeKind.Array).Fields[0].Size == 0)
                {
                    throw Invalid("array type is not numeric or vector");
                }

                Op([I32, I32], RefTo(index, false), () =>
                {
                    LoadInstanceAnd(segment);
                    LoadRtt(index);
                }, () => Call(nameof(Ops.ArrayNewData)));
                break;
            }

            case 10:
            {
                var index = _reader.U32();
                var segment = ElementSegment(_reader.U32());
                var element = DefinitionOf(index, CompositeKind.Array).Fields[0];
                if (!element.Type.IsReference || element.Packed != 0
                    || !ModuleTypes.Matches(_module, _module.Elements[(int)segment].Type, element.Type))
                {
                    throw Invalid("type mismatch");
                }

                Op([I32, I32], RefTo(index, false), () =>
                {
                    LoadInstanceAnd(segment);
                    LoadRtt(index);
                }, () => Call(nameof(Ops.ArrayNewElem)));
                break;
            }

            case 11 or 12 or 13:
            {
                var index = _reader.U32();
                var element = DefinitionOf(index, CompositeKind.Array).Fields[0];
                if (sub == 11 && element.Packed != 0)
                {
                    throw Invalid("array is packed");
                }

                if (sub != 11 && element.Packed == 0)
                {
                    throw Invalid("array is unpacked");
                }

                var name = "ArrayGet" + Storage(element) + (sub == 12 ? "S" : sub == 13 ? "U" : string.Empty);
                Op([RefTo(index, true), I32], element.Unpacked, null, () => Call(name));
                break;
            }

            case 14:
            {
                var index = _reader.U32();
                var element = MutableElement(index);
                Op([RefTo(index, true), I32, element.Unpacked], null, null, () => Call("ArraySet" + Storage(element)));
                break;
            }

            case 15:
                Op([Abstract(WasmHeapKind.Array, true)], I32, null, () => Call(nameof(Ops.ArrayLen)));
                break;
            case 16:
            {
                var index = _reader.U32();
                var element = MutableElement(index);
                Op([RefTo(index, true), I32, element.Unpacked, I32], null, null, () => Call("ArrayFill" + Storage(element)));
                break;
            }

            case 17:
            {
                var destination = _reader.U32();
                var source = _reader.U32();
                var to = MutableElement(destination);
                var from = DefinitionOf(source, CompositeKind.Array).Fields[0];
                if (from.Packed != to.Packed || (to.Packed == 0 && !ModuleTypes.Matches(_module, from.Type, to.Type)))
                {
                    throw Invalid("type mismatch");
                }

                Op([RefTo(destination, true), I32, RefTo(source, true), I32, I32], null, null, () => Call(nameof(Ops.ArrayCopy)));
                break;
            }

            case 18:
            {
                var index = _reader.U32();
                var segment = DataSegment(_reader.U32());
                if (MutableElement(index).Size == 0)
                {
                    throw Invalid("array type is not numeric or vector");
                }

                Op([RefTo(index, true), I32, I32, I32], null, () => LoadInstanceAnd(segment), () => Call(nameof(Ops.ArrayInitData)));
                break;
            }

            case 19:
            {
                var index = _reader.U32();
                var segment = ElementSegment(_reader.U32());
                var element = MutableElement(index);
                if (!element.Type.IsReference || element.Packed != 0
                    || !ModuleTypes.Matches(_module, _module.Elements[(int)segment].Type, element.Type))
                {
                    throw Invalid("type mismatch");
                }

                Op([RefTo(index, true), I32, I32, I32], null, () => LoadInstanceAnd(segment), () => Call(nameof(Ops.ArrayInitElem)));
                break;
            }

            case 20 or 21 or 22 or 23:
            {
                var type = CastType(_reader.Heap(), sub is 21 or 23);
                var operand = Abstract(ModuleTypes.Top(_module, type.Heap), true);
                if (sub <= 21)
                {
                    Op([operand], I32, null, () =>
                    {
                        EmitTestArguments(type);
                        Call(nameof(Ops.RefTest));
                    });
                }
                else
                {
                    Op([operand], type, null, () =>
                    {
                        EmitTestArguments(type);
                        Call(nameof(Ops.RefCast));
                    });
                }

                break;
            }

            case 24 or 25:
                BranchOnCast(fail: sub == 25);
                break;
            case 26 or 27:
            {
                // any.convert_extern and extern.convert_any keep the object (and its nullability): only the type changes.
                var from = sub == 26 ? WasmHeapKind.Extern : WasmHeapKind.Any;
                var to = sub == 26 ? WasmHeapKind.Any : WasmHeapKind.Extern;
                var actual = PopAny();
                if (actual is { } known && !ModuleTypes.Matches(_module, known, Abstract(from, true)))
                {
                    throw Invalid("type mismatch");
                }

                // Unreachable code: the bottom type stays in its hierarchy (non-null, so it matches either nullability).
                Push(Abstract(to, actual is { } value && value.Nullable));
                break;
            }

            case 28:
                Op([I32], Abstract(WasmHeapKind.I31, false), null, () => Call(nameof(Ops.RefI31)));
                break;
            case 29 or 30:
                Op([Abstract(WasmHeapKind.I31, true)], I32, null, () => Call(sub == 29 ? nameof(Ops.I31GetS) : nameof(Ops.I31GetU)));
                break;
            default:
                throw WasmReader.Malformed("illegal opcode", _offset);
        }
    }

    /// <summary>
    /// br_on_cast (branches when the reference has the target type) and br_on_cast_fail (when it has not). The target type
    /// must be a subtype of the source type; the label gets the target type (or the difference), the fall-through the other.
    /// </summary>
    private void BranchOnCast(bool fail)
    {
        var flagsOffset = _reader.Position;
        var flags = _reader.Byte();
        if (flags > 3)
        {
            throw WasmReader.Malformed("malformed br_on_cast flags", flagsOffset);
        }

        var target = Target(_reader.U32());
        var source = CastType(_reader.Heap(), (flags & 1) != 0);
        var cast = CastType(_reader.Heap(), (flags & 2) != 0);
        if (!ModuleTypes.Matches(_module, cast, source))
        {
            throw Invalid("type mismatch");
        }

        // The source type without the target type: non-null when the cast lets null through.
        var difference = cast.Nullable ? WasmValueType.Ref(source.Heap, false) : source;
        var (branchType, fallType) = fail ? (difference, cast) : (cast, difference);
        var labelTypes = target.LabelTypes;
        if (labelTypes.Length == 0 || !ModuleTypes.Matches(_module, branchType, labelTypes[^1]))
        {
            throw Invalid("type mismatch");
        }

        var emit = Emitting;
        var height = _stack.Count - 1;
        Pop(source);
        for (var i = labelTypes.Length - 2; i >= 0; i--)
        {
            Pop(labelTypes[i]);
        }

        for (var i = 0; i < labelTypes.Length - 1; i++)
        {
            Push(labelTypes[i]);
        }

        Push(fallType);
        if (emit)
        {
            var skip = IL.DefineLabel();
            Load(height, source);
            EmitTestArguments(cast);
            Call(nameof(Ops.RefTest));
            IL.Emit(fail ? OpCodes.Brtrue : OpCodes.Brfalse, skip);
            CopyToLabel(target, height + 1);
            IL.Emit(OpCodes.Br, target.Label);
            IL.MarkLabel(skip);
        }
    }
}
