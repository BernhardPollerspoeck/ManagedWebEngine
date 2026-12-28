using System.Globalization;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Web Crypto of a realm with a document (#1494): <c>crypto</c> with getRandomValues and randomUUID, and in a secure context
/// <c>crypto.subtle</c> with SubtleCrypto and CryptoKey, the JavaScript Jint runs (<see cref="CryptoScript"/>, contracts.md
/// 9.102) on the shared operations of <see cref="CryptoOperations"/>. A failed operation throws an Error with the message
/// "<c>DOMException name|message</c>", which the script turns into that DOMException. The script's hooks give the structured
/// clone a CryptoKey's parts and make a CryptoKey from them. Engine thread only.
/// </summary>
internal sealed class CryptoBindings
{
    private readonly Realm _realm;
    private readonly object _inspect;
    private readonly object _create;

    public CryptoBindings(Realm realm, bool secureContext)
    {
        _realm = realm;
        var native = new JsObject(realm.ObjectPrototype);
        native.DefineOwn("secure", new PropertySlot(secureContext, PropertyFlags.All));
        foreach (var (name, operation) in CryptoOperations.Natives)
        {
            native.DefineOwn(name, new PropertySlot(new NativeFunction(realm, name, 0, (_, args) => Call(operation, args)), PropertyFlags.All));
        }

        var hooks = realm.RunBindingScript(CryptoScript.Source, CryptoScript.SourceUrl, [native]);
        _inspect = Operations.Get(hooks, "inspect");
        _create = Operations.Get(hooks, "create");
    }

    /// <summary>The structured clone of <paramref name="value"/> if it is a CryptoKey of this realm (its algorithm written with
    /// <paramref name="write"/>), else null.</summary>
    public ClonedCryptoKey? Serialize(JsObject value, Func<object, object?> write)
    {
        if (Operations.Call(_inspect, Undefined.Value, [value], "inspect") is not JsObject parts)
        {
            return null;
        }

        var usages = Operations.Get(parts, "3");
        var list = new string[(int)Operations.ToNumber(Operations.Get(usages, "length"))];
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = Operations.ToString(Operations.Get(usages, i.ToString(CultureInfo.InvariantCulture)));
        }

        return new ClonedCryptoKey(Operations.ToString(Operations.Get(parts, "0")), Operations.ToBoolean(Operations.Get(parts, "1")),
            write(Operations.Get(parts, "2")), list, FromBinary(Operations.ToString(Operations.Get(parts, "4"))));
    }

    /// <summary>A new CryptoKey of this realm from <paramref name="key"/> (its algorithm read with <paramref name="read"/>).</summary>
    public object Deserialize(ClonedCryptoKey key, Func<object?, object> read) =>
        Operations.Call(_create, Undefined.Value,
            [key.Type, key.Extractable, read(key.Algorithm), Runtime.CreateArray([.. key.Usages]), Binary(key.Data)], "create");

    private object Call(Func<object?[], object?> operation, object[] args)
    {
        object? result;
        try
        {
            result = operation([.. args.Select(ToNative)]);
        }
        catch (Exception exception) when (CryptoOperations.FailureMessage(exception) is { } message)
        {
            throw new JsThrow(_realm.MakeError("Error", message));
        }

        return FromNative(result);
    }

    // The operations' arguments as .NET values: strings, numbers, booleans, null and arrays (the RSA JWK's parts).
    private static object? ToNative(object value) => value switch
    {
        string or double or bool => value,
        Undefined or null => null,
        JsArray array => Enumerable.Range(0, (int)Operations.ToNumber(Operations.Get(array, "length")))
            .Select(i => ToNative(Operations.Get(array, i.ToString(CultureInfo.InvariantCulture)))).ToArray(),
        _ => Operations.ToString(value),
    };

    private static object FromNative(object? value) => value switch
    {
        null => null!,
        string or bool or double => value,
        object?[] items => Runtime.CreateArray([.. items.Select(FromNative)]),
        _ => throw new InvalidOperationException($"A crypto operation returned a {value.GetType().Name}."),
    };

    private static string Binary(byte[] bytes) => System.Text.Encoding.Latin1.GetString(bytes);

    private static byte[] FromBinary(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            bytes[i] = (byte)text[i];
        }

        return bytes;
    }
}
