using System.Text;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// Web Crypto of a realm (windows and workers): <c>crypto</c> with getRandomValues and randomUUID everywhere, and in a
/// secure context <c>crypto.subtle</c> with SubtleCrypto and CryptoKey. The interfaces, the algorithm normalization, the
/// key usages and the DOMExceptions are written in JavaScript (<see cref="CryptoScript"/>); this class gives them the
/// operations of <see cref="CryptoOperations"/> (both shared with the own engine, #1494). Bytes cross between the two sides as binary
/// strings (one character per byte), as in the network bindings. A key's material is kept as raw bytes (secret keys),
/// SubjectPublicKeyInfo (public keys) or PKCS #8 (private keys); a native operation fails with an Error whose message is
/// "<c>DOMException name|message</c>", which the JavaScript side turns into that DOMException.
/// </summary>
internal sealed class CryptoBindings
{
    /// <summary>The script URL of the crypto interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = CryptoScript.SourceUrl;

    private readonly Engine _engine;
    private readonly JsValue _inspect;
    private readonly JsValue _create;

    public CryptoBindings(Engine engine, bool secureContext)
    {
        _engine = engine;
        var native = new JsObject(engine);
        native.Set("secure", secureContext);
        foreach (var (name, operation) in CryptoOperations.Natives)
        {
            native.Set(name, Function(name, operation));
        }

        var install = engine.Evaluate(Prepared);
        var hooks = (ObjectInstance)engine.Call(install, native);
        _inspect = hooks.Get("inspect");
        _create = hooks.Get("create");
    }

    /// <summary>
    /// The structured clone of <paramref name="value"/> if it is a CryptoKey of this realm (its algorithm written with
    /// <paramref name="write"/>), else null.
    /// </summary>
    public ClonedCryptoKey? Serialize(ObjectInstance value, Func<JsValue, object?> write)
    {
        if (_engine.Call(_inspect, value) is not ObjectInstance parts)
        {
            return null;
        }

        var usages = (ObjectInstance)parts.Get(3);
        var list = new string[(int)TypeConverter.ToNumber(usages.Get("length"))];
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = TypeConverter.ToString(usages.Get(i));
        }

        return new ClonedCryptoKey(
            TypeConverter.ToString(parts.Get(0)), TypeConverter.ToBoolean(parts.Get(1)), write(parts.Get(2)), list,
            FromBinary(TypeConverter.ToString(parts.Get(4))));
    }

    /// <summary>A new CryptoKey of this realm from <paramref name="key"/> (its algorithm read with <paramref name="read"/>).</summary>
    public JsValue Deserialize(ClonedCryptoKey key, Func<object?, JsValue> read)
    {
        var usages = new JsArray(_engine, key.Usages.Select(u => (JsValue)new JsString(u)).ToArray());
        return _engine.Call(_create, key.Type, key.Extractable, read(key.Algorithm), usages, Binary(key.Data));
    }

    private ClrFunction Function(string name, Func<object?[], object?> operation) => new(_engine, name, (_, args) =>
    {
        try
        {
            return FromNative(operation([.. args.Select(ToNative)]));
        }
        catch (Exception exception) when (CryptoOperations.FailureMessage(exception) is { } message)
        {
            throw new JavaScriptException(_engine.Intrinsics.Error, message);
        }
    });

    // The operations' arguments as .NET values: strings, numbers, booleans, null and arrays (the RSA JWK's parts).
    private static object? ToNative(JsValue value) => value switch
    {
        JsString => value.AsString(),
        JsNumber => TypeConverter.ToNumber(value),
        JsBoolean => TypeConverter.ToBoolean(value),
        JsArray array => array.Select(ToNative).ToArray(),
        _ when value.IsNull() || value.IsUndefined() => null,
        _ => TypeConverter.ToString(value),
    };

    private JsValue FromNative(object? value) => value switch
    {
        null => JsValue.Null,
        string text => text,
        bool flag => flag,
        double number => number,
        object?[] items => new JsArray(_engine, [.. items.Select(FromNative)]),
        _ => throw new InvalidOperationException($"A crypto operation returned a {value.GetType().Name}."),
    };

    private static string Binary(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    private static byte[] FromBinary(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            bytes[i] = (byte)text[i];
        }

        return bytes;
    }

    // Parsed once per process: every realm (each document, each worker) evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = CryptoScript.Source;
}
