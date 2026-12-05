using System.Text;

namespace ManagedWebEngine.Wasm.Compiler;

/// <summary>Reads the primitives of the binary format (bytes, LEB128 integers, floats, names) from a byte range.</summary>
internal sealed class WasmReader(byte[] bytes, int position, int end)
{
    public byte[] Bytes { get; } = bytes;

    public int Position { get; set; } = position;

    public int End { get; set; } = end;

    public bool AtEnd => Position >= End;

    public static WasmCompileError Malformed(string message, long offset) => new(WasmCompileErrorKind.Malformed, message, offset);

    public static WasmCompileError Invalid(string message, long offset) => new(WasmCompileErrorKind.Invalid, message, offset);

    public static WasmCompileError Unsupported(string feature, long offset) =>
        new(WasmCompileErrorKind.Unsupported, $"{feature} is not supported yet", offset, feature);

    public byte Byte()
    {
        if (Position >= End)
        {
            throw Malformed("unexpected end", Position);
        }

        return Bytes[Position++];
    }

    public byte Peek() => Position < End ? Bytes[Position] : throw Malformed("unexpected end", Position);

    public uint U32()
    {
        uint result = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = Byte();
            if (shift == 28)
            {
                if ((b & 0x80) != 0)
                {
                    throw Malformed("integer representation too long", Position - 1);
                }

                if ((b & 0x70) != 0)
                {
                    throw Malformed("integer too large", Position - 1);
                }
            }

            result |= (uint)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }
        }
    }

    /// <summary>An unsigned 64-bit LEB128 number (the offset of a memory argument).</summary>
    public ulong U64()
    {
        ulong result = 0;
        for (var shift = 0; ; shift += 7)
        {
            var b = Byte();
            if (shift == 63)
            {
                if ((b & 0x80) != 0)
                {
                    throw Malformed("integer representation too long", Position - 1);
                }

                if ((b & 0x7E) != 0)
                {
                    throw Malformed("integer too large", Position - 1);
                }
            }

            result |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
            {
                return result;
            }
        }
    }

    public int S32() => (int)Signed(32);

    public long S33() => Signed(33);

    public long S64() => Signed(64);

    private long Signed(int bits)
    {
        long result = 0;
        var shift = 0;
        var maxBytes = (bits + 6) / 7;
        for (var count = 1; ; count++)
        {
            var b = Byte();
            if (count == maxBytes)
            {
                if ((b & 0x80) != 0)
                {
                    throw Malformed("integer representation too long", Position - 1);
                }

                // The unused bits of the last byte must be the sign extension of the last used bit.
                var used = bits - shift;
                var mask = (0x7F >> (used - 1)) << (used - 1) & 0x7F;
                if ((b & mask) != 0 && (b & mask) != mask)
                {
                    throw Malformed("integer too large", Position - 1);
                }
            }

            result |= (long)(b & 0x7F) << shift;
            shift += 7;
            if ((b & 0x80) == 0)
            {
                if (shift < 64 && (b & 0x40) != 0)
                {
                    result |= -1L << shift;
                }

                return result;
            }
        }
    }

    public int F32Bits()
    {
        if (End - Position < 4)
        {
            throw Malformed("unexpected end", Position);
        }

        var value = BitConverter.ToInt32(Bytes, Position);
        Position += 4;
        return value;
    }

    public long F64Bits()
    {
        if (End - Position < 8)
        {
            throw Malformed("unexpected end", Position);
        }

        var value = BitConverter.ToInt64(Bytes, Position);
        Position += 8;
        return value;
    }

    public ReadOnlyMemory<byte> Slice(uint length)
    {
        if (length > (uint)(End - Position))
        {
            throw Malformed("unexpected end", Position);
        }

        var slice = new ReadOnlyMemory<byte>(Bytes, Position, (int)length);
        Position += (int)length;
        return slice;
    }

    public string Name()
    {
        var start = Position;
        var bytes = Slice(U32());
        try
        {
            return new UTF8Encoding(false, true).GetString(bytes.Span);
        }
        catch (DecoderFallbackException)
        {
            throw Malformed("malformed UTF-8 encoding", start);
        }
    }

    /// <summary>
    /// A value type: numbers, v128, the reference type shorthands (funcref, externref, exnref and those of GC: anyref,
    /// eqref, i31ref, structref, arrayref, nullref, nullfuncref, nullexternref) and (ref ht)/(ref null ht). A type index
    /// is checked against the module by the validator.
    /// </summary>
    public WasmValueType ValueType()
    {
        var offset = Position;
        var b = Byte();
        return b switch
        {
            0x7F => WasmValueType.I32,
            0x7E => WasmValueType.I64,
            0x7D => WasmValueType.F32,
            0x7C => WasmValueType.F64,
            0x7B => WasmValueType.V128,
            0x70 => WasmValueType.FuncRef,
            0x6F => WasmValueType.ExternRef,
            0x69 => WasmValueType.ExnRef,
            0x63 => WasmValueType.Ref(Heap(), true),
            0x64 => WasmValueType.Ref(Heap(), false),
            0x6E or 0x6D or 0x6C or 0x6B or 0x6A or 0x71 or 0x72 or 0x73 => WasmValueType.Ref(new WasmHeapType(AbstractHeap(b)), true),
            _ => throw Malformed("malformed value type", offset),
        };
    }

    /// <summary>A reference type (tables, element segments).</summary>
    public WasmValueType ReferenceType()
    {
        var offset = Position;
        var type = ValueType();
        return type.IsReference ? type : throw Malformed("malformed reference type", offset);
    }

    /// <summary>The heap type of ref.null, as the nullable reference type over it.</summary>
    public WasmValueType HeapType() => WasmValueType.Ref(Heap(), true);

    /// <summary>The abstract heap type of its byte (0x6A to 0x73).</summary>
    private static WasmHeapKind AbstractHeap(byte b) => b switch
    {
        0x6E => WasmHeapKind.Any,
        0x6D => WasmHeapKind.Eq,
        0x6C => WasmHeapKind.I31,
        0x6B => WasmHeapKind.Struct,
        0x6A => WasmHeapKind.Array,
        0x71 => WasmHeapKind.None,
        0x72 => WasmHeapKind.NoExtern,
        _ => WasmHeapKind.NoFunc,
    };

    /// <summary>A heap type: an abstract one or a type index (s33).</summary>
    public WasmHeapType Heap()
    {
        var offset = Position;
        var b = Peek();
        switch (b)
        {
            case 0x70:
                Byte();
                return WasmHeapType.Func;
            case 0x6F:
                Byte();
                return WasmHeapType.Extern;
            case 0x69:
                Byte();
                return new WasmHeapType(WasmHeapKind.Exn);
            case 0x74:
                // noexn, the bottom of the exception hierarchy, has no heap kind in the contract yet.
                throw Unsupported("exception handling (noexn)", offset);
            case 0x6E or 0x6D or 0x6C or 0x6B or 0x6A or 0x71 or 0x72 or 0x73:
                Byte();
                return new WasmHeapType(AbstractHeap(b));
        }

        var index = S33();
        return index >= 0 && index <= uint.MaxValue
            ? new WasmHeapType(WasmHeapKind.Concrete, (uint)index)
            : throw Malformed("malformed reference type", offset);
    }
}
