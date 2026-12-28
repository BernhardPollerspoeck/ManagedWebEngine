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
/// key usages and the DOMExceptions are written in JavaScript (<see cref="Source"/>); this class gives them the
/// operations of the runtime's <see cref="System.Security.Cryptography"/>. Bytes cross between the two sides as binary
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
        native.Set("random", Function("random", (_, a) => Binary(CryptoOperations.Random(Int(a, 0)))));
        native.Set("uuid", Function("uuid", (_, _) => CryptoOperations.Uuid()));
        native.Set("b64u", Function("b64u", (_, a) => CryptoOperations.Base64Url(Bytes(a, 0))));
        native.Set("unb64u", Function("unb64u", (_, a) => Binary(CryptoOperations.FromBase64Url(Text(a, 0)))));
        native.Set("digest", Function("digest", (_, a) => Binary(CryptoOperations.Digest(Text(a, 0), Bytes(a, 1)))));
        native.Set("hmac", Function("hmac", (_, a) => Binary(CryptoOperations.Hmac(Text(a, 0), Bytes(a, 1), Bytes(a, 2)))));
        // aes(mode, encrypt, key, data, iv, additionalData, tagLength, counterLength)
        native.Set("aes", Function("aes", (_, a) => Binary(CryptoOperations.Aes(
            Text(a, 0), TypeConverter.ToBoolean(a[1]), Bytes(a, 2), Bytes(a, 3), Bytes(a, 4), Bytes(a, 5), Int(a, 6), Int(a, 7)))));
        native.Set("aesKw", Function("aesKw", (_, a) => Binary(CryptoOperations.AesKw(TypeConverter.ToBoolean(a[0]), Bytes(a, 1), Bytes(a, 2)))));
        native.Set("pbkdf2", Function("pbkdf2", (_, a) => Binary(CryptoOperations.Pbkdf2(Text(a, 0), Bytes(a, 1), Bytes(a, 2), Int(a, 3), Int(a, 4)))));
        native.Set("hkdf", Function("hkdf", (_, a) => Binary(CryptoOperations.Hkdf(Text(a, 0), Bytes(a, 1), Bytes(a, 2), Bytes(a, 3), Int(a, 4)))));
        // ecGenerate(namedCurve): [PKCS #8, SubjectPublicKeyInfo]
        native.Set("ecGenerate", Function("ecGenerate", (_, a) =>
        {
            var (privateKey, publicKey) = CryptoOperations.EcGenerate(Text(a, 0));
            return new JsArray(_engine, [Binary(privateKey), Binary(publicKey)]);
        }));
        // ecImport(format, namedCurve, data, x, y, d): ["public" or "private", SPKI or PKCS #8]
        native.Set("ecImport", Function("ecImport", (_, a) =>
        {
            var format = Text(a, 0);
            var jwk = format == "jwk";
            var (type, der) = CryptoOperations.EcImport(format, Text(a, 1), jwk ? [] : Bytes(a, 2), jwk ? Bytes(a, 3) : [],
                jwk ? Bytes(a, 4) : [], jwk && a[5].IsString() ? Bytes(a, 5) : null);
            return new JsArray(_engine, [type, Binary(der)]);
        }));
        // ecJwk(der, private): [x, y, d] (d null for a public key)
        native.Set("ecJwk", Function("ecJwk", (_, a) =>
        {
            var (x, y, d) = CryptoOperations.EcJwk(Bytes(a, 0), TypeConverter.ToBoolean(a[1]));
            return new JsArray(_engine, [Binary(x), Binary(y), d is null ? JsValue.Null : Binary(d)]);
        }));
        native.Set("ecdsaSign", Function("ecdsaSign", (_, a) => Binary(CryptoOperations.EcdsaSign(Text(a, 0), Bytes(a, 1), Bytes(a, 2)))));
        native.Set("ecdsaVerify", Function("ecdsaVerify", (_, a) => CryptoOperations.EcdsaVerify(Text(a, 0), Bytes(a, 1), Bytes(a, 2), Bytes(a, 3))));
        native.Set("ecdh", Function("ecdh", (_, a) => Binary(CryptoOperations.Ecdh(Bytes(a, 0), Bytes(a, 1)))));
        // rsaGenerate(modulusLength, publicExponent): [PKCS #8, SubjectPublicKeyInfo]
        native.Set("rsaGenerate", Function("rsaGenerate", (_, a) =>
        {
            var (privateKey, publicKey) = CryptoOperations.RsaGenerate(Int(a, 0), Bytes(a, 1));
            return new JsArray(_engine, [Binary(privateKey), Binary(publicKey)]);
        }));
        // rsaImport(format, data, jwkParts): ["public" or "private", SPKI or PKCS #8, modulusLength, publicExponent]
        native.Set("rsaImport", Function("rsaImport", (_, a) =>
        {
            var format = Text(a, 0);
            var parts = new byte[]?[8];
            if (format == "jwk")
            {
                var list = (ObjectInstance)a[2];
                for (var i = 0; i < parts.Length; i++)
                {
                    parts[i] = list.Get(i).IsString() ? FromBinary(TypeConverter.ToString(list.Get(i))) : null;
                }
            }

            var (type, der, bits, exponent) = CryptoOperations.RsaImport(format, format == "jwk" ? [] : Bytes(a, 1), parts);
            return new JsArray(_engine, [type, Binary(der), bits, Binary(exponent)]);
        }));
        // rsaJwk(der, private): [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key)
        native.Set("rsaJwk", Function("rsaJwk", (_, a) => new JsArray(_engine,
            [.. CryptoOperations.RsaJwk(Bytes(a, 0), TypeConverter.ToBoolean(a[1])).Select(part => part is null ? JsValue.Null : (JsValue)Binary(part))])));
        // rsaSign(pss, hash, saltLength, der, data) and rsaVerify(pss, hash, saltLength, der, data, signature)
        native.Set("rsaSign", Function("rsaSign", (_, a) =>
            Binary(CryptoOperations.RsaSign(TypeConverter.ToBoolean(a[0]), Text(a, 1), Int(a, 2), Bytes(a, 3), Bytes(a, 4)))));
        native.Set("rsaVerify", Function("rsaVerify", (_, a) =>
            CryptoOperations.RsaVerify(TypeConverter.ToBoolean(a[0]), Text(a, 1), Int(a, 2), Bytes(a, 3), Bytes(a, 4), Bytes(a, 5))));
        // rsaOaep(encrypt, hash, label, der, data)
        native.Set("rsaOaep", Function("rsaOaep", (_, a) =>
            Binary(CryptoOperations.RsaOaep(TypeConverter.ToBoolean(a[0]), Text(a, 1), Bytes(a, 2), Bytes(a, 3), Bytes(a, 4)))));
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

    private ClrFunction Function(string name, Func<JsValue, JsValue[], JsValue> body) => new(_engine, name, (thisValue, args) =>
    {
        try
        {
            return body(thisValue, args);
        }
        catch (Exception exception) when (CryptoOperations.FailureText(exception) is { } text)
        {
            throw new JavaScriptException(_engine.Intrinsics.Error, text);
        }
    });

    private static int Int(JsValue[] args, int index) => (int)TypeConverter.ToNumber(args[index]);

    private static string Text(JsValue[] args, int index) => TypeConverter.ToString(args[index]);

    private static byte[] Bytes(JsValue[] args, int index) => FromBinary(TypeConverter.ToString(args[index]));

    private static string Binary(byte[] bytes) => CryptoOperations.Binary(bytes);

    private static byte[] FromBinary(string text) => CryptoOperations.FromBinary(text);

    // Parsed once per process: every realm (each document, each worker) evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = CryptoScript.Source;
}
