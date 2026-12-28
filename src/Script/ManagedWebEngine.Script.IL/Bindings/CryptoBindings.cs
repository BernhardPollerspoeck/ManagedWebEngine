using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// Web Crypto of a realm, window or worker (#1575): <c>crypto</c> with getRandomValues and randomUUID, and in a secure context
/// <c>crypto.subtle</c> with SubtleCrypto and CryptoKey, the JavaScript Jint runs (<see cref="CryptoScript"/>, contracts.md
/// 9.102). This class gives it the native operations of <see cref="CryptoOperations"/>, shared with Jint; bytes cross as
/// binary strings (one character per byte), a failed operation throws an Error "<c>DOMException name|message</c>", which the
/// script turns into that DOMException. Engine thread only.
/// </summary>
internal sealed class CryptoBindings
{
    private readonly Realm _realm;
    private readonly JsFunction _inspect;
    private readonly JsFunction _create;

    public CryptoBindings(Realm realm, bool secureContext)
    {
        _realm = realm;
        var native = NewObject();
        native.DefineOwn("secure", new PropertySlot(secureContext, PropertyFlags.All));
        Set(native, "random", a => Binary(CryptoOperations.Random(Int(a, 0))));
        Set(native, "uuid", _ => CryptoOperations.Uuid());
        Set(native, "b64u", a => CryptoOperations.Base64Url(Bytes(a, 0)));
        Set(native, "unb64u", a => Binary(CryptoOperations.FromBase64Url(Text(a, 0))));
        Set(native, "digest", a => Binary(CryptoOperations.Digest(Text(a, 0), Bytes(a, 1))));
        Set(native, "hmac", a => Binary(CryptoOperations.Hmac(Text(a, 0), Bytes(a, 1), Bytes(a, 2))));
        // aes(mode, encrypt, key, data, iv, additionalData, tagLength, counterLength)
        Set(native, "aes", a => Binary(CryptoOperations.Aes(
            Text(a, 0), Bool(a, 1), Bytes(a, 2), Bytes(a, 3), Bytes(a, 4), Bytes(a, 5), Int(a, 6), Int(a, 7))));
        Set(native, "aesKw", a => Binary(CryptoOperations.AesKw(Bool(a, 0), Bytes(a, 1), Bytes(a, 2))));
        Set(native, "pbkdf2", a => Binary(CryptoOperations.Pbkdf2(Text(a, 0), Bytes(a, 1), Bytes(a, 2), Int(a, 3), Int(a, 4))));
        Set(native, "hkdf", a => Binary(CryptoOperations.Hkdf(Text(a, 0), Bytes(a, 1), Bytes(a, 2), Bytes(a, 3), Int(a, 4))));
        // ecGenerate(namedCurve): [PKCS #8, SubjectPublicKeyInfo]
        Set(native, "ecGenerate", a =>
        {
            var (privateKey, publicKey) = CryptoOperations.EcGenerate(Text(a, 0));
            return Runtime.CreateArray([Binary(privateKey), Binary(publicKey)]);
        });
        // ecImport(format, namedCurve, data, x, y, d): ["public" or "private", SPKI or PKCS #8]
        Set(native, "ecImport", a =>
        {
            var format = Text(a, 0);
            var jwk = format == "jwk";
            var (type, der) = CryptoOperations.EcImport(format, Text(a, 1), jwk ? [] : Bytes(a, 2), jwk ? Bytes(a, 3) : [],
                jwk ? Bytes(a, 4) : [], jwk && IsString(WebIdl.Arg(a, 5)) ? Bytes(a, 5) : null);
            return Runtime.CreateArray([type, Binary(der)]);
        });
        // ecJwk(der, private): [x, y, d] (d null for a public key)
        Set(native, "ecJwk", a =>
        {
            var (x, y, d) = CryptoOperations.EcJwk(Bytes(a, 0), Bool(a, 1));
            return Runtime.CreateArray([Binary(x), Binary(y), d is null ? null! : Binary(d)]);
        });
        Set(native, "ecdsaSign", a => Binary(CryptoOperations.EcdsaSign(Text(a, 0), Bytes(a, 1), Bytes(a, 2))));
        Set(native, "ecdsaVerify", a => CryptoOperations.EcdsaVerify(Text(a, 0), Bytes(a, 1), Bytes(a, 2), Bytes(a, 3)));
        Set(native, "ecdh", a => Binary(CryptoOperations.Ecdh(Bytes(a, 0), Bytes(a, 1))));
        // rsaGenerate(modulusLength, publicExponent): [PKCS #8, SubjectPublicKeyInfo]
        Set(native, "rsaGenerate", a =>
        {
            var (privateKey, publicKey) = CryptoOperations.RsaGenerate(Int(a, 0), Bytes(a, 1));
            return Runtime.CreateArray([Binary(privateKey), Binary(publicKey)]);
        });
        // rsaImport(format, data, jwkParts): ["public" or "private", SPKI or PKCS #8, modulusLength, publicExponent]
        Set(native, "rsaImport", a =>
        {
            var format = Text(a, 0);
            var parts = new byte[]?[8];
            if (format == "jwk")
            {
                var list = WebIdl.Arg(a, 2);
                for (var i = 0; i < parts.Length; i++)
                {
                    var part = Operations.Get(list, i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    parts[i] = IsString(part) ? CryptoOperations.FromBinary(Operations.ToString(part)) : null;
                }
            }

            var (type, der, bits, exponent) = CryptoOperations.RsaImport(format, format == "jwk" ? [] : Bytes(a, 1), parts);
            return Runtime.CreateArray([type, Binary(der), (double)bits, Binary(exponent)]);
        });
        // rsaJwk(der, private): [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key)
        Set(native, "rsaJwk", a => Runtime.CreateArray(
            [.. CryptoOperations.RsaJwk(Bytes(a, 0), Bool(a, 1)).Select(part => part is null ? null! : (object)Binary(part))]));
        // rsaSign(pss, hash, saltLength, der, data) and rsaVerify(pss, hash, saltLength, der, data, signature)
        Set(native, "rsaSign", a => Binary(CryptoOperations.RsaSign(Bool(a, 0), Text(a, 1), Int(a, 2), Bytes(a, 3), Bytes(a, 4))));
        Set(native, "rsaVerify", a => CryptoOperations.RsaVerify(Bool(a, 0), Text(a, 1), Int(a, 2), Bytes(a, 3), Bytes(a, 4), Bytes(a, 5)));
        // rsaOaep(encrypt, hash, label, der, data)
        Set(native, "rsaOaep", a => Binary(CryptoOperations.RsaOaep(Bool(a, 0), Text(a, 1), Bytes(a, 2), Bytes(a, 3), Bytes(a, 4))));
        var hooks = realm.RunBindingScript(CryptoScript.Source, CryptoScript.SourceUrl, [native]);
        _inspect = (JsFunction)Operations.Get(hooks, "inspect");
        _create = (JsFunction)Operations.Get(hooks, "create");
    }

    /// <summary>
    /// The structured clone of <paramref name="value"/> if it is a CryptoKey of this realm (its algorithm written with
    /// <paramref name="write"/>), else null.
    /// </summary>
    public ClonedCryptoKey? Serialize(object value, Func<object, object?> write)
    {
        if (_inspect.Call(Undefined.Value, [value]) is not JsObject parts)
        {
            return null;
        }

        var usages = Operations.Get(parts, "3");
        var list = new string[(int)Operations.ToNumber(Operations.Get(usages, "length"))];
        for (var i = 0; i < list.Length; i++)
        {
            list[i] = Operations.ToString(Operations.Get(usages, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        return new ClonedCryptoKey(
            Operations.ToString(Operations.Get(parts, "0")), Operations.ToBoolean(Operations.Get(parts, "1")), write(Operations.Get(parts, "2")),
            list, CryptoOperations.FromBinary(Operations.ToString(Operations.Get(parts, "4"))));
    }

    /// <summary>A new CryptoKey of this realm from <paramref name="key"/> (its algorithm read with <paramref name="read"/>).</summary>
    public object Deserialize(ClonedCryptoKey key, Func<object?, object> read) =>
        _create.Call(Undefined.Value, [key.Type, key.Extractable, read(key.Algorithm),
            Runtime.CreateArray([.. key.Usages.Select(usage => (object)usage)]), Binary(key.Data)]);

    private static bool IsString(object value) => Operations.TypeOf(value) == "string";

    private static int Int(object[] args, int index) => (int)Operations.ToNumber(WebIdl.Arg(args, index));

    private static bool Bool(object[] args, int index) => Operations.ToBoolean(WebIdl.Arg(args, index));

    private static string Text(object[] args, int index) => Operations.ToString(WebIdl.Arg(args, index));

    private static byte[] Bytes(object[] args, int index) => CryptoOperations.FromBinary(Text(args, index));

    private static string Binary(byte[] bytes) => CryptoOperations.Binary(bytes);

    private JsObject NewObject() => new(_realm.ObjectPrototype);

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) =>
        {
            try
            {
                return body(args);
            }
            catch (Exception exception) when (CryptoOperations.FailureText(exception) is { } text)
            {
                throw new JsThrow(_realm.MakeError("Error", text));
            }
        }), PropertyFlags.All));
}
