using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>ArrayBuffer (ECMAScript 2025, 25.1): fixed-length and resizable buffers, slice, resize, transfer and isView.</summary>
internal sealed partial class Realm
{
    public JsObject ArrayBufferPrototype { get; private set; } = null!;

    public JsFunction ArrayBufferConstructor { get; private set; } = null!;

    /// <summary>The largest buffer the engine allocates: the largest .NET byte array.</summary>
    private const double MaxBufferLength = 0x7FFFFFC7;

    /// <summary>AllocateArrayBuffer: the length check comes before the prototype lookup, as in the spec.</summary>
    private JsArrayBuffer AllocateArrayBuffer(JsFunction? newTarget, double byteLength, double? maxByteLength)
    {
        if (maxByteLength is { } max && byteLength > max)
        {
            throw RangeError("Invalid array buffer max length");
        }

        var prototype = newTarget is null ? ArrayBufferPrototype : PrototypeFrom(newTarget, ArrayBufferPrototype);
        if (byteLength > MaxBufferLength || maxByteLength > MaxBufferLength)
        {
            throw RangeError("Array buffer allocation failed");
        }

        ChargeAllocation((long)byteLength);
        return new JsArrayBuffer(prototype, (int)byteLength, maxByteLength);
    }

    private static JsArrayBuffer ThisBuffer(object t, string method) =>
        t is JsArrayBuffer { Shared: null } buffer ? buffer : throw TypeError($"Method ArrayBuffer.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

    /// <summary>SpeciesConstructor (ECMA-262 7.3.22).</summary>
    private static JsFunction SpeciesConstructor(JsObject o, JsFunction defaultConstructor)
    {
        var constructor = Get(o, "constructor");
        if (constructor is Undefined)
        {
            return defaultConstructor;
        }

        if (constructor is not JsObject c)
        {
            throw TypeError("object.constructor is not an object");
        }

        return Get(c, JsSymbol.Species) switch
        {
            null or Undefined => defaultConstructor,
            JsFunction { IsConstructor: true } species => species,
            _ => throw TypeError("object.constructor[Symbol.species] is not a constructor"),
        };
    }

    private void SetUpArrayBuffer()
    {
        var p = ArrayBufferPrototype = new JsObject(ObjectPrototype);
        var ctor = ArrayBufferConstructor = Constructor("ArrayBuffer", 1, p, (_, _) => throw TypeError("Constructor ArrayBuffer requires 'new'"), (a, nt) =>
        {
            var byteLength = ToIndex(A(a, 0));
            double? max = null;
            if (A(a, 1) is JsObject options && Get(options, "maxByteLength") is var m && m is not Undefined)
            {
                max = ToIndex(m);
            }

            return AllocateArrayBuffer(nt, byteLength, max);
        });
        Method(ctor, "isView", 1, (_, a) => A(a, 0) is JsTypedArray or JsDataView);
        SpeciesGetter(ctor);

        Getter(p, "byteLength", "byteLength", t => (double)ThisBuffer(t, "byteLength").ByteLength);
        Getter(p, "maxByteLength", "maxByteLength", t => ThisBuffer(t, "maxByteLength") is var b && b.Detached ? 0.0 : b.MaxByteLength ?? b.ByteLength);
        Getter(p, "resizable", "resizable", t => ThisBuffer(t, "resizable").MaxByteLength is not null);
        Getter(p, "detached", "detached", t => ThisBuffer(t, "detached").Detached);
        Method(p, "slice", 2, (t, a) =>
        {
            var buffer = ThisBuffer(t, "slice");
            if (buffer.Detached)
            {
                throw TypeError("Cannot perform ArrayBuffer.prototype.slice on a detached ArrayBuffer");
            }

            double length = buffer.ByteLength;
            var first = Clamp(A(a, 0), length, 0);
            var final = Clamp(A(a, 1), length, length);
            var newLength = Math.Max(final - first, 0);
            var constructor = SpeciesConstructor(buffer, ArrayBufferConstructor);
            if (constructor.Construct([newLength], constructor) is not JsArrayBuffer { Shared: null } result)
            {
                throw TypeError("ArrayBuffer subclass returned this from species constructor");
            }

            if (result.Detached)
            {
                throw TypeError("Cannot perform ArrayBuffer.prototype.slice on a detached ArrayBuffer");
            }

            if (ReferenceEquals(result, buffer))
            {
                throw TypeError("ArrayBuffer subclass returned this from species constructor");
            }

            if (result.ByteLength < newLength)
            {
                throw TypeError("Species constructor returned a too small buffer");
            }

            if (buffer.Detached)
            {
                throw TypeError("Cannot perform ArrayBuffer.prototype.slice on a detached ArrayBuffer");
            }

            var current = buffer.ByteLength;
            if (first < current)
            {
                var count = (int)Math.Min(newLength, current - first);
                Array.Copy(buffer.Data, (int)first, result.Data, 0, count);
            }

            return result;
        });
        Method(p, "resize", 1, (t, a) =>
        {
            var buffer = ThisBuffer(t, "resize");
            if (buffer.MaxByteLength is not { } max)
            {
                throw TypeError("Method ArrayBuffer.prototype.resize called on incompatible receiver " + ToDisplay(t));
            }

            var newLength = ToIndex(A(a, 0));
            if (buffer.Detached)
            {
                throw TypeError("Cannot perform ArrayBuffer.prototype.resize on a detached ArrayBuffer");
            }

            if (newLength > max)
            {
                throw RangeError("ArrayBuffer.prototype.resize: Invalid length parameter");
            }

            if (newLength > MaxBufferLength)
            {
                throw RangeError("Array buffer allocation failed");
            }

            ChargeAllocation((long)newLength - buffer.Data.Length);
            buffer.Resize((int)newLength);
            return Undefined.Value;
        });
        Method(p, "transfer", 0, (t, a) => CopyAndDetach(ThisBuffer(t, "transfer"), A(a, 0), preserveResizability: true));
        Method(p, "transferToFixedLength", 0, (t, a) => CopyAndDetach(ThisBuffer(t, "transferToFixedLength"), A(a, 0), preserveResizability: false));
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("ArrayBuffer", PropertyFlags.Configurable));
    }

    /// <summary>ArrayBufferCopyAndDetach (ES2025, 25.1.3.3).</summary>
    private JsArrayBuffer CopyAndDetach(JsArrayBuffer buffer, object newLength, bool preserveResizability)
    {
        var newByteLength = newLength is Undefined ? buffer.ByteLength : ToIndex(newLength);
        if (buffer.Detached)
        {
            throw TypeError("Cannot perform ArrayBuffer.prototype.transfer on a detached ArrayBuffer");
        }

        var max = preserveResizability ? buffer.MaxByteLength : null;
        var result = AllocateArrayBuffer(null, newByteLength, max);
        Array.Copy(buffer.Data, result.Data, Math.Min(result.ByteLength, buffer.ByteLength));
        buffer.Detach();
        return result;
    }

    private void SetUpBinaryData()
    {
        SetUpArrayBuffer();
        SetUpSharedArrayBuffer();
        SetUpTypedArrays();
        SetUpDataView();
        SetUpAtomics();
    }
}
