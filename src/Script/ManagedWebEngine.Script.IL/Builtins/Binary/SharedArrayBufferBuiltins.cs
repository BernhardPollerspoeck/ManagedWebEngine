using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>
/// SharedArrayBuffer (ECMAScript 2025, 25.2, #1469): fixed-length and growable buffers over a <see cref="SharedBlock"/>,
/// byteLength, growable, maxByteLength, grow and slice. Only a cross-origin isolated realm has the constructor on its
/// global object (<see cref="ScriptRealmOptions.CrossOriginIsolated"/>, as in Chrome and the Jint realm).
/// </summary>
internal sealed partial class Realm
{
    public JsObject SharedArrayBufferPrototype { get; private set; } = null!;

    public JsFunction SharedArrayBufferConstructor { get; private set; } = null!;

    /// <summary>
    /// AllocateSharedArrayBuffer: the length check comes before the prototype lookup, as in the spec. A growable buffer
    /// takes its maximum at once, so its bytes never move while another thread works on them.
    /// </summary>
    private JsArrayBuffer AllocateSharedArrayBuffer(JsFunction? newTarget, double byteLength, double? maxByteLength)
    {
        if (maxByteLength is { } max && byteLength > max)
        {
            throw RangeError("Invalid array buffer max length");
        }

        var prototype = newTarget is null ? SharedArrayBufferPrototype : PrototypeFrom(newTarget, SharedArrayBufferPrototype);
        var allocation = maxByteLength ?? byteLength;
        if (allocation > MaxBufferLength)
        {
            throw RangeError("Array buffer allocation failed");
        }

        ChargeAllocation((long)allocation);
        return new JsArrayBuffer(prototype, new SharedBlock(new byte[(int)allocation], (int)byteLength, maxByteLength));
    }

    private static JsArrayBuffer ThisSharedBuffer(object t, string method) =>
        t is JsArrayBuffer { Shared: not null } buffer
            ? buffer
            : throw TypeError($"Method SharedArrayBuffer.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

    private void SetUpSharedArrayBuffer()
    {
        var p = SharedArrayBufferPrototype = new JsObject(ObjectPrototype);
        var ctor = SharedArrayBufferConstructor = Constructor("SharedArrayBuffer", 1, p,
            (_, _) => throw TypeError("Constructor SharedArrayBuffer requires 'new'"), (a, nt) =>
            {
                var byteLength = ToIndex(A(a, 0));
                double? max = null;
                if (A(a, 1) is JsObject options && Get(options, "maxByteLength") is var m && m is not Undefined)
                {
                    max = ToIndex(m);
                }

                return AllocateSharedArrayBuffer(nt, byteLength, max);
            });
        SpeciesGetter(ctor);

        Getter(p, "byteLength", "byteLength", t => (double)ThisSharedBuffer(t, "byteLength").ByteLength);
        Getter(p, "growable", "growable", t => ThisSharedBuffer(t, "growable").MaxByteLength is not null);
        Getter(p, "maxByteLength", "maxByteLength", t => ThisSharedBuffer(t, "maxByteLength") is var b && b.MaxByteLength is { } max ? max : b.ByteLength);
        Method(p, "grow", 1, (t, a) =>
        {
            var buffer = ThisSharedBuffer(t, "grow");
            if (buffer.MaxByteLength is not { } max)
            {
                throw TypeError("Method SharedArrayBuffer.prototype.grow called on incompatible receiver " + ToDisplay(t));
            }

            var newLength = ToIndex(A(a, 0));
            var block = buffer.Shared!;
            lock (block.Gate)
            {
                if (newLength > max)
                {
                    throw RangeError("SharedArrayBuffer.prototype.grow: Invalid length parameter");
                }

                if (newLength < block.ByteLength)
                {
                    throw RangeError("SharedArrayBuffer.prototype.grow: Invalid length parameter");
                }

                Volatile.Write(ref block.ByteLength, (int)newLength);
            }

            return Undefined.Value;
        });
        Method(p, "slice", 2, (t, a) =>
        {
            var buffer = ThisSharedBuffer(t, "slice");
            double length = buffer.ByteLength;
            var first = Clamp(A(a, 0), length, 0);
            var final = Clamp(A(a, 1), length, length);
            var newLength = Math.Max(final - first, 0);
            var constructor = SpeciesConstructor(buffer, SharedArrayBufferConstructor);
            if (constructor.Construct([newLength], constructor) is not JsArrayBuffer { Shared: not null } result)
            {
                throw TypeError("SharedArrayBuffer subclass returned a non-shared buffer from species constructor");
            }

            if (ReferenceEquals(result.Shared, buffer.Shared))
            {
                throw TypeError("SharedArrayBuffer subclass returned this from species constructor");
            }

            if (result.ByteLength < newLength)
            {
                throw TypeError("Species constructor returned a too small buffer");
            }

            if (newLength > 0)
            {
                Array.Copy(buffer.Data, (int)first, result.Data, 0, (int)newLength);
            }

            return result;
        });
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("SharedArrayBuffer", PropertyFlags.Configurable));
    }
}
