using System.Numerics;

namespace ManagedWebEngine.Script.Jint;

/// <summary>
/// The bytes of a <see cref="StructuredData"/> graph without message ports, so a structured clone can be stored (IndexedDB
/// values, #1196) and read back in another realm. An object that occurs twice (or in a cycle) is written once and referred
/// to by its number afterwards, so it comes back as one object.
/// </summary>
internal static class StructuredDataCodec
{
    private enum Tag : byte
    {
        Null, Undefined, False, True, Number, String, BigInt, Reference, Object, Array, Date, RegExp, Map, Set, ArrayBuffer, TypedArray, CryptoKey,
    }

    public static byte[] Encode(StructuredData data)
    {
        if (data.Ports.Count > 0)
        {
            throw new Dom.DomException("DataCloneError", "A message port could not be stored.");
        }

        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            Write(writer, data.Value, new Dictionary<object, int>(ReferenceEqualityComparer.Instance));
        }

        return stream.ToArray();
    }

    public static StructuredData Decode(byte[] bytes)
    {
        using var reader = new BinaryReader(new MemoryStream(bytes));
        return new StructuredData(Read(reader, []), []);
    }

    private static void Write(BinaryWriter writer, object? value, Dictionary<object, int> seen)
    {
        switch (value)
        {
            case null:
                writer.Write((byte)Tag.Null);
                return;
            case ClonedUndefined:
                writer.Write((byte)Tag.Undefined);
                return;
            case bool b:
                writer.Write((byte)(b ? Tag.True : Tag.False));
                return;
            case double d:
                writer.Write((byte)Tag.Number);
                writer.Write(d);
                return;
            case string s:
                writer.Write((byte)Tag.String);
                writer.Write(s);
                return;
            case BigInteger big:
                writer.Write((byte)Tag.BigInt);
                var bytes = big.ToByteArray();
                writer.Write(bytes.Length);
                writer.Write(bytes);
                return;
        }

        if (seen.TryGetValue(value, out var number))
        {
            writer.Write((byte)Tag.Reference);
            writer.Write(number);
            return;
        }

        seen[value] = seen.Count;
        switch (value)
        {
            case ClonedObject o:
                writer.Write((byte)Tag.Object);
                WriteProperties(writer, o.Properties, seen);
                break;
            case ClonedArray a:
                writer.Write((byte)Tag.Array);
                writer.Write(a.Length);
                WriteProperties(writer, a.Properties, seen);
                break;
            case ClonedDate date:
                writer.Write((byte)Tag.Date);
                writer.Write(date.Time);
                break;
            case ClonedRegExp regExp:
                writer.Write((byte)Tag.RegExp);
                writer.Write(regExp.Source);
                writer.Write(regExp.Flags);
                break;
            case ClonedMap map:
                writer.Write((byte)Tag.Map);
                writer.Write(map.Entries.Count);
                foreach (var (key, entry) in map.Entries)
                {
                    Write(writer, key, seen);
                    Write(writer, entry, seen);
                }

                break;
            case ClonedSet set:
                writer.Write((byte)Tag.Set);
                writer.Write(set.Values.Count);
                foreach (var item in set.Values)
                {
                    Write(writer, item, seen);
                }

                break;
            case ClonedArrayBuffer { Shared: true }:
                throw new Dom.DomException("DataCloneError", "A SharedArrayBuffer could not be stored.");
            case ClonedArrayBuffer buffer:
                writer.Write((byte)Tag.ArrayBuffer);
                writer.Write(buffer.Data.Length);
                writer.Write(buffer.Data);
                break;
            case ClonedTypedArray view:
                writer.Write((byte)Tag.TypedArray);
                writer.Write(view.Type);
                Write(writer, view.Buffer, seen);
                writer.Write(view.ByteOffset);
                writer.Write(view.Length);
                break;
            case ClonedCryptoKey key:
                // The key's number comes before its algorithm's, as for a typed array and its buffer.
                writer.Write((byte)Tag.CryptoKey);
                writer.Write(key.Type);
                writer.Write(key.Extractable);
                writer.Write(key.Usages.Count);
                foreach (var usage in key.Usages)
                {
                    writer.Write(usage);
                }

                writer.Write(key.Data.Length);
                writer.Write(key.Data);
                Write(writer, key.Algorithm, seen);
                break;
            default:
                throw new Dom.DomException("DataCloneError", "The value could not be stored.");
        }
    }

    private static void WriteProperties(BinaryWriter writer, List<KeyValuePair<string, object?>> properties, Dictionary<object, int> seen)
    {
        writer.Write(properties.Count);
        foreach (var (key, item) in properties)
        {
            writer.Write(key);
            Write(writer, item, seen);
        }
    }

    private static object? Read(BinaryReader reader, List<object> seen)
    {
        var tag = (Tag)reader.ReadByte();
        switch (tag)
        {
            case Tag.Null: return null;
            case Tag.Undefined: return ClonedUndefined.Value;
            case Tag.False: return false;
            case Tag.True: return true;
            case Tag.Number: return reader.ReadDouble();
            case Tag.String: return reader.ReadString();
            case Tag.BigInt: return new BigInteger(reader.ReadBytes(reader.ReadInt32()));
            case Tag.Reference: return seen[reader.ReadInt32()];
            case Tag.Object:
                var o = new ClonedObject();
                seen.Add(o);
                ReadProperties(reader, o.Properties, seen);
                return o;
            case Tag.Array:
                var a = new ClonedArray(reader.ReadInt64());
                seen.Add(a);
                ReadProperties(reader, a.Properties, seen);
                return a;
            case Tag.Date:
                return Add(seen, new ClonedDate(reader.ReadDouble()));
            case Tag.RegExp:
                return Add(seen, new ClonedRegExp(reader.ReadString(), reader.ReadString()));
            case Tag.Map:
                var map = Add(seen, new ClonedMap());
                for (int i = 0, count = reader.ReadInt32(); i < count; i++)
                {
                    var key = Read(reader, seen);
                    map.Entries.Add(new(key, Read(reader, seen)));
                }

                return map;
            case Tag.Set:
                var set = Add(seen, new ClonedSet());
                for (int i = 0, count = reader.ReadInt32(); i < count; i++)
                {
                    set.Values.Add(Read(reader, seen));
                }

                return set;
            case Tag.ArrayBuffer:
                return Add(seen, new ClonedArrayBuffer(reader.ReadBytes(reader.ReadInt32())));
            case Tag.TypedArray:
                // The view's number comes before its buffer's, as when it was written.
                var index = seen.Count;
                seen.Add(null!);
                var type = reader.ReadString();
                var buffer = (ClonedArrayBuffer)Read(reader, seen)!;
                var view = new ClonedTypedArray(type, buffer, reader.ReadInt64(), reader.ReadInt64());
                seen[index] = view;
                return view;
            case Tag.CryptoKey:
            {
                var keyIndex = seen.Count;
                seen.Add(null!);
                var keyType = reader.ReadString();
                var extractable = reader.ReadBoolean();
                var usages = new string[reader.ReadInt32()];
                for (var i = 0; i < usages.Length; i++)
                {
                    usages[i] = reader.ReadString();
                }

                var data = reader.ReadBytes(reader.ReadInt32());
                var key = new ClonedCryptoKey(keyType, extractable, Read(reader, seen), usages, data);
                seen[keyIndex] = key;
                return key;
            }
            default:
                throw new InvalidDataException($"Unknown structured data tag {tag}.");
        }
    }

    private static void ReadProperties(BinaryReader reader, List<KeyValuePair<string, object?>> properties, List<object> seen)
    {
        for (int i = 0, count = reader.ReadInt32(); i < count; i++)
        {
            var key = reader.ReadString();
            properties.Add(new(key, Read(reader, seen)));
        }
    }

    private static T Add<T>(List<object> seen, T value)
        where T : class
    {
        seen.Add(value);
        return value;
    }
}
