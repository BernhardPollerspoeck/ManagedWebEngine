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

    /// <summary>A value type; the types of the later features (SIMD, GC) are decoded and rejected as unsupported.</summary>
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
            // (ref null ht) and (ref ht): only the exception heap type; the others belong to function references and GC.
            0x63 or 0x64 when Position < End && Bytes[Position] == 0x69 && Byte() == 0x69 =>
                WasmValueType.Ref(new WasmHeapType(WasmHeapKind.Exn), b == 0x63),
            0x63 or 0x64 or 0x6E or 0x6D or 0x6C or 0x6B or 0x6A or 0x71 or 0x72 or 0x73 => throw Unsupported("GC", offset),
            _ => throw Malformed("malformed value type", offset),
        };
    }

    /// <summary>A reference type (tables, ref.null's heap type, element segments).</summary>
    public WasmValueType ReferenceType()
    {
        var offset = Position;
        var type = ValueType();
        return type.IsReference ? type : throw Malformed("malformed reference type", offset);
    }

    /// <summary>The heap type of ref.null.</summary>
    public WasmValueType HeapType()
    {
        var offset = Position;
        var b = Byte();
        return b switch
        {
            0x70 => WasmValueType.FuncRef,
            0x6F => WasmValueType.ExternRef,
            0x69 => WasmValueType.ExnRef,
            0x6E or 0x6D or 0x6C or 0x6B or 0x6A or 0x71 or 0x72 or 0x73 or 0x74 => throw Unsupported("GC", offset),
            _ when b < 0x40 || b >= 0x80 => throw Unsupported("GC", offset),
            _ => throw Malformed("malformed reference type", offset),
        };
    }
}
