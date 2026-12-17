using static ManagedWebEngine.Script.IL.Operations;

namespace ManagedWebEngine.Script.IL;

/// <summary>DataView (ECMAScript 2025, 25.3): the get and set methods of every element type, Float16 included.</summary>
internal sealed partial class Realm
{
    private void SetUpDataView()
    {
        var p = new JsObject(ObjectPrototype);
        Constructor("DataView", 1, p, (_, _) => throw TypeError("Constructor DataView requires 'new'"), (a, nt) =>
        {
            if (A(a, 0) is not JsArrayBuffer buffer)
            {
                throw TypeError("First argument to DataView constructor must be an ArrayBuffer");
            }

            var offset = ToIndex(A(a, 1));
            if (buffer.Detached)
            {
                throw TypeError("Cannot perform DataView constructor on a detached ArrayBuffer");
            }

            double bufferLength = buffer.ByteLength;
            if (offset > bufferLength)
            {
                throw RangeError($"Start offset {NumberToString(offset)} is outside the bounds of the buffer");
            }

            var tracking = A(a, 2) is Undefined && buffer.MaxByteLength is not null;
            double viewLength = 0;
            if (!tracking)
            {
                if (A(a, 2) is Undefined)
                {
                    viewLength = bufferLength - offset;
                }
                else
                {
                    viewLength = ToIndex(A(a, 2));
                    if (offset + viewLength > bufferLength)
                    {
                        throw RangeError($"Invalid DataView length {NumberToString(viewLength)}");
                    }
                }
            }

            var prototype = PrototypeFrom(nt, p);
            if (buffer.Detached)
            {
                throw TypeError("Cannot perform DataView constructor on a detached ArrayBuffer");
            }

            // The prototype lookup can run script that shrinks the buffer.
            bufferLength = buffer.ByteLength;
            if (offset > bufferLength || (!tracking && offset + viewLength > bufferLength))
            {
                throw RangeError("Invalid DataView length");
            }

            return new JsDataView(prototype, buffer, (int)offset, tracking ? null : (int)viewLength);
        });

        JsDataView ThisView(object t, string method) =>
            t as JsDataView ?? throw TypeError($"Method DataView.prototype.{method} called on incompatible receiver {ToDisplay(t)}");

        Getter(p, "buffer", "buffer", t => ThisView(t, "buffer").Buffer);
        Getter(p, "byteLength", "byteLength", t =>
        {
            var view = ThisView(t, "byteLength");
            return view.IsOutOfBounds ? throw TypeError("Cannot perform DataView.prototype.byteLength on a detached or out-of-bounds view") : (double)view.ViewByteLength;
        });
        Getter(p, "byteOffset", "byteOffset", t =>
        {
            var view = ThisView(t, "byteOffset");
            return view.IsOutOfBounds ? throw TypeError("Cannot perform DataView.prototype.byteOffset on a detached or out-of-bounds view") : (double)view.ByteOffset;
        });
        p.DefineOwnKey(JsSymbol.ToStringTag, new PropertySlot("DataView", PropertyFlags.Configurable));

        foreach (var kind in Enum.GetValues<ElementKind>())
        {
            if (kind == ElementKind.Uint8Clamped)
            {
                continue;
            }

            var name = kind.ToString();
            var size = Elements.Size(kind);
            Method(p, "get" + name, 1, (t, a) =>
            {
                var view = ThisView(t, "get" + name);
                var index = ToIndex(A(a, 0));
                var littleEndian = ToBoolean(A(a, 1));
                if (view.IsOutOfBounds)
                {
                    throw TypeError($"Cannot perform DataView.prototype.get{name} on a detached or out-of-bounds view");
                }

                if (index + size > view.ViewByteLength)
                {
                    throw RangeError("Offset is outside the bounds of the DataView");
                }

                return Elements.Read(view.Buffer.Data, view.ByteOffset + (int)index, kind, littleEndian);
            });
            Method(p, "set" + name, 2, (t, a) =>
            {
                var view = ThisView(t, "set" + name);
                var index = ToIndex(A(a, 0));
                var value = Elements.Convert(kind, A(a, 1));
                var littleEndian = ToBoolean(A(a, 2));
                if (view.IsOutOfBounds)
                {
                    throw TypeError($"Cannot perform DataView.prototype.set{name} on a detached or out-of-bounds view");
                }

                if (index + size > view.ViewByteLength)
                {
                    throw RangeError("Offset is outside the bounds of the DataView");
                }

                Elements.Write(view.Buffer.Data, view.ByteOffset + (int)index, kind, value, littleEndian);
                return Undefined.Value;
            });
        }
    }
}
