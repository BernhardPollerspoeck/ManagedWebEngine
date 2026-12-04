using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;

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
    public const string SourceUrl = "managedwebengine:crypto-bindings";

    private readonly Engine _engine;
    private readonly JsValue _inspect;
    private readonly JsValue _create;

    public CryptoBindings(Engine engine, bool secureContext)
    {
        _engine = engine;
        var native = new JsObject(engine);
        native.Set("secure", secureContext);
        native.Set("random", Function("random", (_, a) => Binary(RandomNumberGenerator.GetBytes(Int(a, 0)))));
        native.Set("uuid", Function("uuid", (_, _) => Guid.NewGuid().ToString("D")));
        native.Set("b64u", Function("b64u", (_, a) => Base64Url(Bytes(a, 0))));
        native.Set("unb64u", Function("unb64u", (_, a) => Binary(FromBase64Url(Text(a, 0)))));
        native.Set("digest", Function("digest", (_, a) => Binary(Digest(Text(a, 0), Bytes(a, 1)))));
        native.Set("hmac", Function("hmac", (_, a) => Binary(Hmac(Text(a, 0), Bytes(a, 1), Bytes(a, 2)))));
        native.Set("aes", Function("aes", Aes));
        native.Set("aesKw", Function("aesKw", (_, a) =>
            Binary(TypeConverter.ToBoolean(a[0]) ? KeyWrap(Bytes(a, 1), Bytes(a, 2)) : KeyUnwrap(Bytes(a, 1), Bytes(a, 2)))));
        native.Set("pbkdf2", Function("pbkdf2", (_, a) =>
            Binary(Rfc2898DeriveBytes.Pbkdf2(Bytes(a, 1), Bytes(a, 2), Int(a, 3), Hash(Text(a, 0)), Int(a, 4)))));
        native.Set("hkdf", Function("hkdf", (_, a) =>
            Binary(HKDF.DeriveKey(Hash(Text(a, 0)), Bytes(a, 1), Int(a, 4), Bytes(a, 2), Bytes(a, 3)))));
        native.Set("ecGenerate", Function("ecGenerate", EcGenerate));
        native.Set("ecImport", Function("ecImport", EcImport));
        native.Set("ecJwk", Function("ecJwk", EcJwk));
        native.Set("ecdsaSign", Function("ecdsaSign", (_, a) =>
        {
            using var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(Bytes(a, 1), out int _);
            return Binary(key.SignData(Bytes(a, 2), Hash(Text(a, 0))));
        }));
        native.Set("ecdsaVerify", Function("ecdsaVerify", (_, a) =>
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Bytes(a, 1), out int _);
            var signature = Bytes(a, 3);
            return signature.Length == 2 * CoordinateSize(key.KeySize) && key.VerifyData(Bytes(a, 2), signature, Hash(Text(a, 0)));
        }));
        native.Set("ecdh", Function("ecdh", (_, a) =>
        {
            using var own = ECDiffieHellman.Create();
            own.ImportPkcs8PrivateKey(Bytes(a, 0), out int _);
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(Bytes(a, 1), out int _);
            return Binary(own.DeriveRawSecretAgreement(peer.PublicKey));
        }));
        native.Set("rsaGenerate", Function("rsaGenerate", RsaGenerate));
        native.Set("rsaImport", Function("rsaImport", RsaImport));
        native.Set("rsaJwk", Function("rsaJwk", RsaJwk));
        native.Set("rsaSign", Function("rsaSign", (_, a) =>
        {
            using var key = RSA.Create();
            key.ImportPkcs8PrivateKey(Bytes(a, 3), out int _);
            return Binary(key.SignData(Bytes(a, 4), Hash(Text(a, 1)), SignaturePadding(a)));
        }));
        native.Set("rsaVerify", Function("rsaVerify", (_, a) =>
        {
            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(Bytes(a, 3), out int _);
            return key.VerifyData(Bytes(a, 4), Bytes(a, 5), Hash(Text(a, 1)), SignaturePadding(a));
        }));
        native.Set("rsaOaep", Function("rsaOaep", RsaOaep));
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
        catch (CryptoFailure failure)
        {
            throw new JavaScriptException(_engine.Intrinsics.Error, $"{failure.Name}|{failure.Message}");
        }
        catch (Exception exception) when (exception is CryptographicException or ArgumentException)
        {
            // The runtime refuses what it does not support (an AES-GCM iv other than 12 bytes) with an argument exception.
            throw new JavaScriptException(_engine.Intrinsics.Error, $"OperationError|{exception.Message}");
        }
    });

    /// <summary>aes(mode, encrypt, key, data, iv, additionalData, tagLength, counterLength): AES-GCM, AES-CBC or AES-CTR.</summary>
    private JsValue Aes(JsValue thisValue, JsValue[] a)
    {
        var mode = Text(a, 0);
        var encrypt = TypeConverter.ToBoolean(a[1]);
        var key = Bytes(a, 2);
        var data = Bytes(a, 3);
        var iv = Bytes(a, 4);
        switch (mode)
        {
            case "AES-GCM":
            {
                var tagBytes = Int(a, 6) / 8;
                if (tagBytes is < 12 or > 16)
                {
                    throw new CryptoFailure("OperationError", "This AES-GCM tag length is not supported.");
                }

                using var gcm = new AesGcm(key, tagBytes);
                var aad = Bytes(a, 5);
                if (encrypt)
                {
                    var output = new byte[data.Length + tagBytes];
                    gcm.Encrypt(iv, data, output.AsSpan(0, data.Length), output.AsSpan(data.Length), aad);
                    return Binary(output);
                }

                if (data.Length < tagBytes)
                {
                    throw new CryptoFailure("OperationError", "The data is shorter than the tag.");
                }

                var plain = new byte[data.Length - tagBytes];
                gcm.Decrypt(iv, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length), plain, aad);
                return Binary(plain);
            }

            case "AES-CBC":
            {
                using var aes = System.Security.Cryptography.Aes.Create();
                aes.Key = key;
                return Binary(encrypt ? aes.EncryptCbc(data, iv, PaddingMode.PKCS7) : aes.DecryptCbc(data, iv, PaddingMode.PKCS7));
            }

            default:
                return Binary(Ctr(key, iv, Int(a, 7), data));
        }
    }

    /// <summary>AES-CTR: the rightmost <paramref name="length"/> bits of the counter block count up, wrapping around.</summary>
    private static byte[] Ctr(byte[] key, byte[] counter, int length, byte[] data)
    {
        var blocks = (data.Length + 15) / 16;
        if (length < 128 && (BigInteger)blocks > BigInteger.One << length)
        {
            throw new CryptoFailure("OperationError", "The counter would repeat.");
        }

        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        var mask = (BigInteger.One << length) - 1;
        var start = new BigInteger(counter, isUnsigned: true, isBigEndian: true);
        var fixedPart = start & ~mask & ((BigInteger.One << 128) - 1);
        var stream = new byte[blocks * 16];
        for (var i = 0; i < blocks; i++)
        {
            var value = fixedPart | ((start + i) & mask);
            var block = value.ToByteArray(isUnsigned: true, isBigEndian: true);
            block.CopyTo(stream, i * 16 + 16 - block.Length);
        }

        var keyStream = aes.EncryptEcb(stream, PaddingMode.None);
        var output = new byte[data.Length];
        for (var i = 0; i < data.Length; i++)
        {
            output[i] = (byte)(data[i] ^ keyStream[i]);
        }

        return output;
    }

    private static readonly byte[] KeyWrapIv = [0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6];

    /// <summary>AES-KW, RFC 3394 section 2.2.1.</summary>
    private static byte[] KeyWrap(byte[] key, byte[] data)
    {
        if (data.Length < 16 || data.Length % 8 != 0)
        {
            throw new CryptoFailure("OperationError", "AES-KW wraps a multiple of 8 bytes, at least 16.");
        }

        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        var n = data.Length / 8;
        var a = (byte[])KeyWrapIv.Clone();
        var r = (byte[])data.Clone();
        var block = new byte[16];
        for (var j = 0; j < 6; j++)
        {
            for (var i = 1; i <= n; i++)
            {
                a.CopyTo(block, 0);
                Array.Copy(r, (i - 1) * 8, block, 8, 8);
                var b = aes.EncryptEcb(block, PaddingMode.None);
                var t = (ulong)(n * j + i);
                BinaryPrimitives.WriteUInt64BigEndian(a, BinaryPrimitives.ReadUInt64BigEndian(b) ^ t);
                Array.Copy(b, 8, r, (i - 1) * 8, 8);
            }
        }

        return [.. a, .. r];
    }

    /// <summary>AES-KW unwrapping, RFC 3394 section 2.2.2, with the integrity check.</summary>
    private static byte[] KeyUnwrap(byte[] key, byte[] data)
    {
        if (data.Length < 24 || data.Length % 8 != 0)
        {
            throw new CryptoFailure("OperationError", "The wrapped key has a wrong length.");
        }

        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = key;
        var n = data.Length / 8 - 1;
        var a = data[..8];
        var r = data[8..];
        var block = new byte[16];
        for (var j = 5; j >= 0; j--)
        {
            for (var i = n; i >= 1; i--)
            {
                var t = (ulong)(n * j + i);
                BinaryPrimitives.WriteUInt64BigEndian(block, BinaryPrimitives.ReadUInt64BigEndian(a) ^ t);
                Array.Copy(r, (i - 1) * 8, block, 8, 8);
                var b = aes.DecryptEcb(block, PaddingMode.None);
                Array.Copy(b, 0, a, 0, 8);
                Array.Copy(b, 8, r, (i - 1) * 8, 8);
            }
        }

        if (!CryptographicOperations.FixedTimeEquals(a, KeyWrapIv))
        {
            throw new CryptoFailure("OperationError", "The wrapped key failed the integrity check.");
        }

        return r;
    }

    /// <summary>ecGenerate(namedCurve): [PKCS #8, SubjectPublicKeyInfo].</summary>
    private JsValue EcGenerate(JsValue thisValue, JsValue[] a)
    {
        using var key = ECDsa.Create(Curve(Text(a, 0)));
        return new JsArray(_engine, [Binary(key.ExportPkcs8PrivateKey()), Binary(key.ExportSubjectPublicKeyInfo())]);
    }

    /// <summary>
    /// ecImport(format, namedCurve, data, x, y, d): ["public" or "private", SubjectPublicKeyInfo or PKCS #8], the key
    /// checked against the curve; data is the raw point, the SPKI or the PKCS #8, x, y and d the JWK's coordinates.
    /// </summary>
    private JsValue EcImport(JsValue thisValue, JsValue[] a)
    {
        var format = Text(a, 0);
        var curve = Text(a, 1);
        var size = CoordinateSize(curve);
        using var key = ECDsa.Create();
        try
        {
            switch (format)
            {
                case "raw":
                {
                    var point = Bytes(a, 2);
                    if (point.Length != 1 + 2 * size || point[0] != 4)
                    {
                        throw new CryptoFailure("DataError", "The raw key is no uncompressed point of the curve.");
                    }

                    key.ImportParameters(new ECParameters { Curve = Curve(curve), Q = new ECPoint { X = point[1..(1 + size)], Y = point[(1 + size)..] } });
                    break;
                }

                case "spki":
                case "pkcs8":
                {
                    var data = Bytes(a, 2);
                    var read = 0;
                    if (format == "spki")
                    {
                        key.ImportSubjectPublicKeyInfo(data, out read);
                    }
                    else
                    {
                        key.ImportPkcs8PrivateKey(data, out read);
                    }

                    if (read != data.Length || CurveName(key.ExportParameters(false).Curve) != curve)
                    {
                        throw new CryptoFailure("DataError", "The key is not a key of the named curve.");
                    }

                    break;
                }

                default:
                {
                    var x = Bytes(a, 3);
                    var y = Bytes(a, 4);
                    var d = a[5].IsString() ? Bytes(a, 5) : null;
                    if (x.Length != size || y.Length != size || d is not null && d.Length != size)
                    {
                        throw new CryptoFailure("DataError", "The JWK's coordinates do not fit the curve.");
                    }

                    key.ImportParameters(new ECParameters { Curve = Curve(curve), Q = new ECPoint { X = x, Y = y }, D = d });
                    break;
                }
            }
        }
        catch (CryptographicException exception)
        {
            throw new CryptoFailure("DataError", exception.Message);
        }

        var isPrivate = format == "pkcs8" || format == "jwk" && a[5].IsString();
        return new JsArray(_engine, isPrivate
            ? ["private", Binary(key.ExportPkcs8PrivateKey())]
            : ["public", Binary(key.ExportSubjectPublicKeyInfo())]);
    }

    /// <summary>ecJwk(der, private): [x, y, d] of the key (d null for a public key).</summary>
    private JsValue EcJwk(JsValue thisValue, JsValue[] a)
    {
        using var key = ECDsa.Create();
        var isPrivate = TypeConverter.ToBoolean(a[1]);
        if (isPrivate)
        {
            key.ImportPkcs8PrivateKey(Bytes(a, 0), out int _);
        }
        else
        {
            key.ImportSubjectPublicKeyInfo(Bytes(a, 0), out int _);
        }

        var parameters = key.ExportParameters(isPrivate);
        return new JsArray(_engine, [Binary(parameters.Q.X!), Binary(parameters.Q.Y!), isPrivate ? Binary(parameters.D!) : JsValue.Null]);
    }

    /// <summary>rsaGenerate(modulusLength, publicExponent): [PKCS #8, SubjectPublicKeyInfo]; the runtime makes only 65537.</summary>
    private JsValue RsaGenerate(JsValue thisValue, JsValue[] a)
    {
        var bits = Int(a, 0);
        if (new BigInteger(Bytes(a, 1), isUnsigned: true, isBigEndian: true) != 65537 || bits < 256 || bits % 8 != 0)
        {
            throw new CryptoFailure("OperationError", "Only RSA keys with the public exponent 65537 and a whole number of bytes are supported.");
        }

        using var key = RSA.Create(bits);
        return new JsArray(_engine, [Binary(key.ExportPkcs8PrivateKey()), Binary(key.ExportSubjectPublicKeyInfo())]);
    }

    /// <summary>
    /// rsaImport(format, data, jwkParts): ["public" or "private", SPKI or PKCS #8, modulusLength, publicExponent]; jwkParts
    /// is [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key).
    /// </summary>
    private JsValue RsaImport(JsValue thisValue, JsValue[] a)
    {
        var format = Text(a, 0);
        using var key = RSA.Create();
        bool isPrivate;
        try
        {
            if (format == "jwk")
            {
                var parts = (ObjectInstance)a[2];
                var n = TrimZeros(FromBinary(TypeConverter.ToString(parts.Get(0))));
                var e = TrimZeros(FromBinary(TypeConverter.ToString(parts.Get(1))));
                isPrivate = parts.Get(2).IsString();
                var parameters = new RSAParameters { Modulus = n, Exponent = e };
                if (isPrivate)
                {
                    var half = (n.Length + 1) / 2;
                    JsValue Part(int i) => parts.Get(i).IsString()
                        ? parts.Get(i)
                        : throw new CryptoFailure("DataError", "A private RSA JWK needs p, q, dp, dq and qi.");
                    parameters.D = Pad(FromBinary(TypeConverter.ToString(parts.Get(2))), n.Length);
                    parameters.P = Pad(FromBinary(TypeConverter.ToString(Part(3))), half);
                    parameters.Q = Pad(FromBinary(TypeConverter.ToString(Part(4))), half);
                    parameters.DP = Pad(FromBinary(TypeConverter.ToString(Part(5))), half);
                    parameters.DQ = Pad(FromBinary(TypeConverter.ToString(Part(6))), half);
                    parameters.InverseQ = Pad(FromBinary(TypeConverter.ToString(Part(7))), half);
                }

                key.ImportParameters(parameters);
            }
            else
            {
                var data = Bytes(a, 1);
                int read;
                isPrivate = format == "pkcs8";
                if (isPrivate)
                {
                    key.ImportPkcs8PrivateKey(data, out read);
                }
                else
                {
                    key.ImportSubjectPublicKeyInfo(data, out read);
                }

                if (read != data.Length)
                {
                    throw new CryptoFailure("DataError", "The key data has trailing bytes.");
                }
            }
        }
        catch (CryptographicException exception)
        {
            throw new CryptoFailure("DataError", exception.Message);
        }

        var exponent = key.ExportParameters(false).Exponent!;
        return new JsArray(_engine, [
            isPrivate ? "private" : "public",
            Binary(isPrivate ? key.ExportPkcs8PrivateKey() : key.ExportSubjectPublicKeyInfo()),
            key.KeySize,
            Binary(exponent)]);
    }

    /// <summary>rsaJwk(der, private): [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key).</summary>
    private JsValue RsaJwk(JsValue thisValue, JsValue[] a)
    {
        using var key = RSA.Create();
        var isPrivate = TypeConverter.ToBoolean(a[1]);
        if (isPrivate)
        {
            key.ImportPkcs8PrivateKey(Bytes(a, 0), out int _);
        }
        else
        {
            key.ImportSubjectPublicKeyInfo(Bytes(a, 0), out int _);
        }

        var p = key.ExportParameters(isPrivate);
        JsValue Part(byte[]? value) => value is null ? JsValue.Null : Binary(TrimZeros(value));
        return new JsArray(_engine, [Part(p.Modulus), Part(p.Exponent), Part(p.D), Part(p.P), Part(p.Q), Part(p.DP), Part(p.DQ), Part(p.InverseQ)]);
    }

    /// <summary>rsaOaep(encrypt, hash, label, der, data): RSA-OAEP with MGF1 over the same hash.</summary>
    private JsValue RsaOaep(JsValue thisValue, JsValue[] a)
    {
        if (Bytes(a, 2).Length > 0)
        {
            throw new CryptoFailure("OperationError", "RSA-OAEP with a label is not supported.");
        }

        var encrypt = TypeConverter.ToBoolean(a[0]);
        var padding = RSAEncryptionPadding.CreateOaep(Hash(Text(a, 1)));
        using var key = RSA.Create();
        if (encrypt)
        {
            key.ImportSubjectPublicKeyInfo(Bytes(a, 3), out int _);
            return Binary(key.Encrypt(Bytes(a, 4), padding));
        }

        key.ImportPkcs8PrivateKey(Bytes(a, 3), out int _);
        return Binary(key.Decrypt(Bytes(a, 4), padding));
    }

    /// <summary>The signature padding of rsaSign and rsaVerify: (pss, hash, saltLength, ...).</summary>
    private static RSASignaturePadding SignaturePadding(JsValue[] a)
    {
        if (!TypeConverter.ToBoolean(a[0]))
        {
            return RSASignaturePadding.Pkcs1;
        }

        // The runtime's PSS uses a salt as long as the hash; other salt lengths have no runtime support.
        if (Int(a, 2) != HashLength(Text(a, 1)))
        {
            throw new CryptoFailure("NotSupportedError", "RSA-PSS supports only a salt as long as the hash.");
        }

        return RSASignaturePadding.Pss;
    }

    private static int HashLength(string hash) => hash switch
    {
        "SHA-1" => 20,
        "SHA-256" => 32,
        "SHA-384" => 48,
        _ => 64,
    };

    private static byte[] Digest(string hash, byte[] data) => hash switch
    {
        "SHA-1" => SHA1.HashData(data),
        "SHA-256" => SHA256.HashData(data),
        "SHA-384" => SHA384.HashData(data),
        _ => SHA512.HashData(data),
    };

    private static byte[] Hmac(string hash, byte[] key, byte[] data) => hash switch
    {
        "SHA-1" => HMACSHA1.HashData(key, data),
        "SHA-256" => HMACSHA256.HashData(key, data),
        "SHA-384" => HMACSHA384.HashData(key, data),
        _ => HMACSHA512.HashData(key, data),
    };

    private static HashAlgorithmName Hash(string name) => name switch
    {
        "SHA-1" => HashAlgorithmName.SHA1,
        "SHA-256" => HashAlgorithmName.SHA256,
        "SHA-384" => HashAlgorithmName.SHA384,
        _ => HashAlgorithmName.SHA512,
    };

    private static ECCurve Curve(string name) => name switch
    {
        "P-256" => ECCurve.NamedCurves.nistP256,
        "P-384" => ECCurve.NamedCurves.nistP384,
        _ => ECCurve.NamedCurves.nistP521,
    };

    private static string? CurveName(ECCurve curve) => curve.Oid.Value switch
    {
        "1.2.840.10045.3.1.7" => "P-256",
        "1.3.132.0.34" => "P-384",
        "1.3.132.0.35" => "P-521",
        _ => curve.Oid.FriendlyName switch
        {
            "nistP256" or "ECDSA_P256" or "secp256r1" => "P-256",
            "nistP384" or "ECDSA_P384" or "secp384r1" => "P-384",
            "nistP521" or "ECDSA_P521" or "secp521r1" => "P-521",
            _ => null,
        },
    };

    private static int CoordinateSize(string curve) => curve switch
    {
        "P-256" => 32,
        "P-384" => 48,
        _ => 66,
    };

    private static int CoordinateSize(int keySize) => (keySize + 7) / 8;

    private static byte[] TrimZeros(byte[] value)
    {
        var start = 0;
        while (start < value.Length - 1 && value[start] == 0)
        {
            start++;
        }

        return value[start..];
    }

    private static byte[] Pad(byte[] value, int length)
    {
        value = TrimZeros(value);
        if (value.Length > length)
        {
            throw new CryptoFailure("DataError", "A JWK member is too long for the modulus.");
        }

        var padded = new byte[length];
        value.CopyTo(padded, length - value.Length);
        return padded;
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        base64 += new string('=', (4 - base64.Length % 4) % 4);
        try
        {
            return text.Contains('=') || text.Contains('+') || text.Contains('/') ? throw new FormatException() : Convert.FromBase64String(base64);
        }
        catch (FormatException)
        {
            throw new CryptoFailure("DataError", "A JWK member is not base64url.");
        }
    }

    private static int Int(JsValue[] args, int index) => (int)TypeConverter.ToNumber(args[index]);

    private static string Text(JsValue[] args, int index) => TypeConverter.ToString(args[index]);

    private static byte[] Bytes(JsValue[] args, int index) => FromBinary(TypeConverter.ToString(args[index]));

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

    /// <summary>A failed operation with the name of the DOMException the promise rejects with.</summary>
    private sealed class CryptoFailure(string name, string message) : Exception(message)
    {
        public string Name { get; } = name;
    }

    // Parsed once per process: every realm (each document, each worker) evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const later = g.queueMicrotask;
          const encoder = new TextEncoder();
          const decoder = new TextDecoder();
          const fail = (name, message) => new DOMException(message, name);
          const illegal = () => { throw new TypeError('Illegal constructor'); };

          function call(f) {
            try { return f(); } catch (e) {
              const m = e instanceof Error && /^(\w+Error)\|([\s\S]*)$/.exec(e.message);
              if (m) throw fail(m[1], m[2]);
              throw e;
            }
          }
          const N = new Proxy(native, { get: (t, name) => (...args) => call(() => t[name](...args)) });
          function toBin(bytes) {
            let text = '';
            for (let i = 0; i < bytes.length; i += 8192) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
            return text;
          }
          function toBytes(bin) {
            const bytes = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
            return bytes;
          }
          const toBuffer = (bin) => toBytes(bin).buffer;
          // A copy of a BufferSource's bytes as a binary string, taken when the method is called.
          function source(value, what) {
            if (value instanceof ArrayBuffer) return toBin(new Uint8Array(value));
            if (ArrayBuffer.isView(value)) return toBin(new Uint8Array(value.buffer, value.byteOffset, value.byteLength));
            throw new TypeError((what || 'The data') + ' is not a BufferSource.');
          }

          // --- Crypto ---
          const integerArrays = [Int8Array, Uint8Array, Uint8ClampedArray, Int16Array, Uint16Array, Int32Array, Uint32Array, BigInt64Array, BigUint64Array];
          class Crypto {
            constructor() { illegal(); }
            getRandomValues(array) {
              if (arguments.length < 1) throw new TypeError('getRandomValues needs an argument.');
              if (!integerArrays.some((T) => array instanceof T)) throw fail('TypeMismatchError', 'The array is no integer typed array.');
              if (array.byteLength > 65536) throw fail('QuotaExceededError', 'getRandomValues fills at most 65536 bytes.');
              new Uint8Array(array.buffer, array.byteOffset, array.byteLength).set(toBytes(native.random(array.byteLength)));
              return array;
            }
            randomUUID() { return native.uuid(); }
          }
          tag(Crypto, 'Crypto');
          const crypto = Object.create(Crypto.prototype);
          define('Crypto', Crypto);
          Object.defineProperty(g, 'crypto', { get: () => crypto, enumerable: true, configurable: true });
          Object.defineProperty(g, 'isSecureContext', { get: () => native.secure, enumerable: true, configurable: true });

          // --- CryptoKey ---
          const keys = new WeakMap();
          const K = (key) => {
            const record = keys.get(key);
            if (!record) throw new TypeError('Not a CryptoKey.');
            return record;
          };
          class CryptoKey {
            constructor() { illegal(); }
            get type() { return K(this).type; }
            get extractable() { return K(this).extractable; }
            get algorithm() { return K(this).algorithmView; }
            get usages() { return K(this).usagesView; }
          }
          tag(CryptoKey, 'CryptoKey');
          // A deep copy of a key algorithm dictionary (hash as { name }, publicExponent as a Uint8Array of its own).
          function copyAlgorithm(algorithm) {
            const copy = {};
            for (const name of Object.keys(algorithm)) {
              const value = algorithm[name];
              copy[name] = value instanceof Uint8Array ? new Uint8Array(value) : value !== null && typeof value === 'object' ? copyAlgorithm(value) : value;
            }
            return copy;
          }
          // The record holds the key's internal slots ([[algorithm]], [[usages]]) as copies of its own, which the operations
          // and the structured clone read; script sees only the cached views, so changing them changes nothing.
          function makeKey(type, extractable, algorithm, usages, data) {
            const key = Object.create(CryptoKey.prototype);
            keys.set(key, {
              type, extractable, data,
              algorithm: copyAlgorithm(algorithm),
              usages: Array.from(usages, String),
              algorithmView: copyAlgorithm(algorithm),
              usagesView: Object.freeze(Array.from(usages, String)),
            });
            return key;
          }

          // --- Algorithms ---
          const hashes = ['SHA-1', 'SHA-256', 'SHA-384', 'SHA-512'];
          const blockBits = { 'SHA-1': 512, 'SHA-256': 512, 'SHA-384': 1024, 'SHA-512': 1024 };
          const curves = ['P-256', 'P-384', 'P-521'];
          const kinds = {
            'AES-GCM': { kind: 'aes', secret: ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey'], jwk: 'GCM', use: 'enc' },
            'AES-CBC': { kind: 'aes', secret: ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey'], jwk: 'CBC', use: 'enc' },
            'AES-CTR': { kind: 'aes', secret: ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey'], jwk: 'CTR', use: 'enc' },
            'AES-KW': { kind: 'aes', secret: ['wrapKey', 'unwrapKey'], jwk: 'KW', use: 'enc' },
            'HMAC': { kind: 'hmac', secret: ['sign', 'verify'], use: 'sig' },
            'PBKDF2': { kind: 'kdf', secret: ['deriveKey', 'deriveBits'] },
            'HKDF': { kind: 'kdf', secret: ['deriveKey', 'deriveBits'] },
            'ECDSA': { kind: 'ec', public: ['verify'], private: ['sign'], use: 'sig' },
            'ECDH': { kind: 'ec', public: [], private: ['deriveKey', 'deriveBits'], use: 'enc' },
            'RSASSA-PKCS1-v1_5': { kind: 'rsa', public: ['verify'], private: ['sign'], jwk: 'RS', use: 'sig' },
            'RSA-PSS': { kind: 'rsa', public: ['verify'], private: ['sign'], jwk: 'PS', use: 'sig' },
            'RSA-OAEP': { kind: 'rsa', public: ['encrypt', 'wrapKey'], private: ['decrypt', 'unwrapKey'], jwk: 'RSA-OAEP', use: 'enc' },
          };
          const operations = {
            digest: hashes,
            generateKey: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'AES-KW', 'HMAC', 'ECDSA', 'ECDH', 'RSASSA-PKCS1-v1_5', 'RSA-PSS', 'RSA-OAEP'],
            importKey: Object.keys(kinds),
            sign: ['HMAC', 'ECDSA', 'RSASSA-PKCS1-v1_5', 'RSA-PSS'],
            encrypt: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'RSA-OAEP'],
            wrapKey: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'AES-KW', 'RSA-OAEP'],
            deriveBits: ['PBKDF2', 'HKDF', 'ECDH'],
            getKeyLength: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'AES-KW', 'HMAC', 'PBKDF2', 'HKDF'],
          };
          operations.verify = operations.sign;
          operations.decrypt = operations.encrypt;
          operations.unwrapKey = operations.wrapKey;
          operations.exportKey = operations.importKey;

          // WebCrypto's "normalize an algorithm": the registered name, case-insensitively, and the members the operation reads.
          function normalize(op, algorithm) {
            if (typeof algorithm === 'string') algorithm = { name: algorithm };
            if (algorithm === null || typeof algorithm !== 'object') throw new TypeError('The algorithm is neither an object nor a name.');
            if (algorithm.name === undefined) throw new TypeError('The algorithm has no name.');
            const wanted = String(algorithm.name).toUpperCase();
            const name = operations[op].find((n) => n.toUpperCase() === wanted);
            if (!name) throw fail('NotSupportedError', 'The algorithm ' + algorithm.name + ' is not supported for ' + op + '.');
            const result = { name };
            const need = (member) => {
              const value = algorithm[member];
              if (value === undefined) throw new TypeError('The algorithm ' + name + ' needs ' + member + '.');
              return value;
            };
            const number = (member, optional) => {
              const value = optional ? algorithm[member] : need(member);
              if (value === undefined) return undefined;
              const n = Number(value);
              if (!Number.isFinite(n)) throw new TypeError(member + ' is not a number.');
              return Math.trunc(n);
            };
            const hash = () => normalize('digest', need('hash'));
            switch (op + ':' + name) {
              case 'encrypt:AES-GCM': case 'decrypt:AES-GCM': case 'wrapKey:AES-GCM': case 'unwrapKey:AES-GCM':
                result.iv = source(need('iv'), 'iv');
                result.additionalData = algorithm.additionalData === undefined ? '' : source(algorithm.additionalData, 'additionalData');
                result.tagLength = algorithm.tagLength === undefined ? 128 : number('tagLength');
                break;
              case 'encrypt:AES-CBC': case 'decrypt:AES-CBC': case 'wrapKey:AES-CBC': case 'unwrapKey:AES-CBC':
                result.iv = source(need('iv'), 'iv');
                break;
              case 'encrypt:AES-CTR': case 'decrypt:AES-CTR': case 'wrapKey:AES-CTR': case 'unwrapKey:AES-CTR':
                result.counter = source(need('counter'), 'counter');
                result.length = number('length');
                break;
              case 'encrypt:RSA-OAEP': case 'decrypt:RSA-OAEP': case 'wrapKey:RSA-OAEP': case 'unwrapKey:RSA-OAEP':
                result.label = algorithm.label === undefined ? '' : source(algorithm.label, 'label');
                break;
              case 'sign:ECDSA': case 'verify:ECDSA':
                result.hash = hash();
                break;
              case 'sign:RSA-PSS': case 'verify:RSA-PSS':
                result.saltLength = number('saltLength');
                break;
              case 'generateKey:AES-GCM': case 'generateKey:AES-CBC': case 'generateKey:AES-CTR': case 'generateKey:AES-KW':
              case 'getKeyLength:AES-GCM': case 'getKeyLength:AES-CBC': case 'getKeyLength:AES-CTR': case 'getKeyLength:AES-KW':
                result.length = number('length');
                break;
              case 'generateKey:HMAC': case 'importKey:HMAC': case 'getKeyLength:HMAC':
                result.hash = hash();
                result.length = number('length', true);
                break;
              case 'generateKey:ECDSA': case 'generateKey:ECDH': case 'importKey:ECDSA': case 'importKey:ECDH':
                result.namedCurve = String(need('namedCurve'));
                break;
              case 'generateKey:RSASSA-PKCS1-v1_5': case 'generateKey:RSA-PSS': case 'generateKey:RSA-OAEP':
                result.modulusLength = number('modulusLength');
                if (!(algorithm.publicExponent instanceof Uint8Array)) throw new TypeError('publicExponent is not a Uint8Array.');
                result.publicExponent = new Uint8Array(algorithm.publicExponent);
                result.hash = hash();
                break;
              case 'importKey:RSASSA-PKCS1-v1_5': case 'importKey:RSA-PSS': case 'importKey:RSA-OAEP':
                result.hash = hash();
                break;
              case 'deriveBits:PBKDF2':
                result.salt = source(need('salt'), 'salt');
                result.iterations = number('iterations');
                result.hash = hash();
                break;
              case 'deriveBits:HKDF':
                result.salt = source(need('salt'), 'salt');
                result.info = source(need('info'), 'info');
                result.hash = hash();
                break;
              case 'deriveBits:ECDH': {
                const peer = need('public');
                if (!keys.has(peer)) throw new TypeError('public is not a CryptoKey.');
                result.public = peer;
                break;
              }
            }
            return result;
          }

          // The key's algorithm as script sees it: a fresh dictionary, hash as { name }.
          function keyAlgorithm(alg, extra) {
            const result = Object.assign({ name: alg.name }, extra);
            return result;
          }

          function usagesOf(list) {
            if (list === null || typeof list !== 'object' || typeof list[Symbol.iterator] !== 'function') throw new TypeError('The key usages are not a sequence.');
            const all = ['encrypt', 'decrypt', 'sign', 'verify', 'deriveKey', 'deriveBits', 'wrapKey', 'unwrapKey'];
            const result = [];
            for (const item of list) {
              const usage = String(item);
              if (!all.includes(usage)) throw new TypeError('Unknown key usage ' + usage + '.');
              if (!result.includes(usage)) result.push(usage);
            }
            return result;
          }
          function checkUsages(usages, allowed) {
            for (const usage of usages) {
              if (!allowed.includes(usage)) throw fail('SyntaxError', 'The key usage ' + usage + ' is not allowed here.');
            }
          }
          const only = (usages, allowed) => usages.filter((u) => allowed.includes(u));

          function aesLength(length) {
            if (length !== 128 && length !== 192 && length !== 256) throw fail('OperationError', 'AES keys are 128, 192 or 256 bits long.');
            return length;
          }

          function generate(alg, extractable, usages) {
            const info = kinds[alg.name];
            if (info.kind === 'aes' || info.kind === 'hmac') {
              checkUsages(usages, info.secret);
              let length;
              if (info.kind === 'aes') length = aesLength(alg.length);
              else {
                length = alg.length === undefined ? blockBits[alg.hash.name] : alg.length;
                if (length === 0) throw fail('OperationError', 'An HMAC key cannot be empty.');
              }
              if (usages.length === 0) throw fail('SyntaxError', 'A secret key needs a usage.');
              const extra = info.kind === 'aes' ? { length } : { hash: { name: alg.hash.name }, length };
              return makeKey('secret', extractable, keyAlgorithm(alg, extra), usages, native.random(Math.ceil(length / 8)));
            }
            checkUsages(usages, info.public.concat(info.private));
            let parts, extra;
            if (info.kind === 'ec') {
              if (!curves.includes(alg.namedCurve)) throw fail('NotSupportedError', 'The curve ' + alg.namedCurve + ' is not supported.');
              parts = N.ecGenerate(alg.namedCurve);
              extra = { namedCurve: alg.namedCurve };
            } else {
              parts = N.rsaGenerate(alg.modulusLength, toBin(alg.publicExponent));
              extra = { modulusLength: alg.modulusLength, publicExponent: new Uint8Array(alg.publicExponent), hash: { name: alg.hash.name } };
            }
            const privateUsages = only(usages, info.private);
            if (privateUsages.length === 0) throw fail('SyntaxError', 'A private key needs a usage.');
            const privateExtra = Object.assign({}, extra, extra.publicExponent ? { publicExponent: new Uint8Array(extra.publicExponent), hash: { name: extra.hash.name } } : {});
            return {
              publicKey: makeKey('public', true, keyAlgorithm(alg, extra), only(usages, info.public), parts[1]),
              privateKey: makeKey('private', extractable, keyAlgorithm(alg, privateExtra), privateUsages, parts[0]),
            };
          }

          const jwkName = (hash) => hash.slice(4);
          function jwkCommon(jwk, info, extractable, usages, kty) {
            if (jwk.kty !== kty) throw fail('DataError', 'The JWK is no ' + kty + ' key.');
            if (usages.length > 0 && jwk.use !== undefined && info.use && jwk.use !== info.use) throw fail('DataError', 'The JWK use does not fit.');
            if (jwk.key_ops !== undefined) {
              if (!Array.isArray(jwk.key_ops)) throw new TypeError('key_ops is not a sequence.');
              for (const usage of usages) if (!jwk.key_ops.includes(usage)) throw fail('DataError', 'The JWK key_ops do not allow ' + usage + '.');
            }
            if (jwk.ext === false && extractable) throw fail('DataError', 'The JWK is not extractable.');
          }
          const member = (jwk, name) => {
            if (typeof jwk[name] !== 'string') throw fail('DataError', 'The JWK has no ' + name + '.');
            return N.unb64u(jwk[name]);
          };

          function importKey(format, data, alg, extractable, usages) {
            const info = kinds[alg.name];
            if (info.kind === 'aes' || info.kind === 'hmac' || info.kind === 'kdf') {
              checkUsages(usages, info.secret);
              let bytes;
              if (format === 'raw') bytes = data;
              else if (format === 'jwk' && info.kind !== 'kdf') {
                jwkCommon(data, info, extractable, usages, 'oct');
                bytes = member(data, 'k');
                if (data.alg !== undefined) {
                  const expected = info.kind === 'aes' ? 'A' + bytes.length * 8 + info.jwk : 'HS' + jwkName(alg.hash.name);
                  if (data.alg !== expected) throw fail('DataError', 'The JWK alg ' + data.alg + ' does not fit.');
                }
              } else throw fail('NotSupportedError', 'The format ' + format + ' is not supported for ' + alg.name + '.');
              let extra;
              if (info.kind === 'aes') {
                if (![16, 24, 32].includes(bytes.length)) throw fail('DataError', 'AES keys are 128, 192 or 256 bits long.');
                extra = { length: bytes.length * 8 };
              } else if (info.kind === 'hmac') {
                if (bytes.length === 0) throw fail('DataError', 'An HMAC key cannot be empty.');
                let length = bytes.length * 8;
                if (alg.length !== undefined) {
                  if (alg.length > length || alg.length <= length - 8) throw fail('DataError', 'The HMAC length does not fit the key.');
                  length = alg.length;
                }
                extra = { hash: { name: alg.hash.name }, length };
              } else {
                if (extractable) throw fail('SyntaxError', alg.name + ' keys cannot be extractable.');
                extra = {};
              }
              if (usages.length === 0) throw fail('SyntaxError', 'A secret key needs a usage.');
              return makeKey('secret', extractable, keyAlgorithm(alg, extra), usages, bytes);
            }
            let parts, extra;
            if (info.kind === 'ec') {
              if (!curves.includes(alg.namedCurve)) throw fail('NotSupportedError', 'The curve ' + alg.namedCurve + ' is not supported.');
              if (format === 'jwk') {
                jwkCommon(data, info, extractable, usages, 'EC');
                if (data.crv !== alg.namedCurve) throw fail('DataError', 'The JWK curve does not fit.');
                if (data.alg !== undefined && alg.name === 'ECDSA') {
                  const expected = { 'P-256': 'ES256', 'P-384': 'ES384', 'P-521': 'ES512' }[alg.namedCurve];
                  if (data.alg !== expected) throw fail('DataError', 'The JWK alg ' + data.alg + ' does not fit.');
                }
                parts = N.ecImport('jwk', alg.namedCurve, '', member(data, 'x'), member(data, 'y'), data.d === undefined ? null : member(data, 'd'));
              } else parts = N.ecImport(format, alg.namedCurve, data, '', '', null);
              extra = { namedCurve: alg.namedCurve };
            } else {
              if (format === 'raw') throw fail('NotSupportedError', 'RSA keys have no raw format.');
              if (format === 'jwk') {
                jwkCommon(data, info, extractable, usages, 'RSA');
                if (data.alg !== undefined) {
                  const expected = info.jwk === 'RSA-OAEP'
                    ? (alg.hash.name === 'SHA-1' ? 'RSA-OAEP' : 'RSA-OAEP-' + jwkName(alg.hash.name))
                    : info.jwk + jwkName(alg.hash.name);
                  if (data.alg !== expected) throw fail('DataError', 'The JWK alg ' + data.alg + ' does not fit.');
                }
                const opt = (name) => data[name] === undefined ? null : member(data, name);
                parts = N.rsaImport('jwk', '', [member(data, 'n'), member(data, 'e'), opt('d'), opt('p'), opt('q'), opt('dp'), opt('dq'), opt('qi')]);
              } else parts = N.rsaImport(format, data, null);
              extra = { modulusLength: parts[2], publicExponent: toBytes(parts[3]), hash: { name: alg.hash.name } };
            }
            const type = parts[0];
            if (format === 'spki' && type !== 'public' || format === 'pkcs8' && type !== 'private' || format === 'raw' && type !== 'public') {
              throw fail('DataError', 'The key data has the wrong type.');
            }
            checkUsages(usages, info[type]);
            if (type === 'private' && usages.length === 0) throw fail('SyntaxError', 'A private key needs a usage.');
            return makeKey(type, extractable, keyAlgorithm(alg, extra), usages, parts[1]);
          }

          function exportKey(format, key) {
            const k = K(key);
            if (!k.extractable) throw fail('InvalidAccessError', 'The key is not extractable.');
            const info = kinds[k.algorithm.name];
            if (k.type === 'secret') {
              if (format === 'raw') return toBuffer(k.data);
              if (format !== 'jwk' || info.kind === 'kdf') throw fail('NotSupportedError', 'The format ' + format + ' is not supported for this key.');
              const jwk = { kty: 'oct', k: native.b64u(k.data) };
              jwk.alg = info.kind === 'aes' ? 'A' + k.data.length * 8 + info.jwk : 'HS' + jwkName(k.algorithm.hash.name);
              jwk.key_ops = k.usages.slice();
              jwk.ext = k.extractable;
              return jwk;
            }
            const isPrivate = k.type === 'private';
            if (format === 'spki' || format === 'pkcs8') {
              if (isPrivate !== (format === 'pkcs8')) throw fail('InvalidAccessError', 'The key has the wrong type for ' + format + '.');
              return toBuffer(k.data);
            }
            if (info.kind === 'ec') {
              const p = N.ecJwk(k.data, isPrivate);
              if (format === 'raw') {
                if (isPrivate) throw fail('InvalidAccessError', 'Only public keys have a raw format.');
                return toBuffer('\x04' + p[0] + p[1]);
              }
              if (format !== 'jwk') throw fail('NotSupportedError', 'The format ' + format + ' is not supported.');
              const jwk = { kty: 'EC', crv: k.algorithm.namedCurve, x: native.b64u(p[0]), y: native.b64u(p[1]) };
              if (isPrivate) jwk.d = native.b64u(p[2]);
              jwk.key_ops = k.usages.slice();
              jwk.ext = k.extractable;
              return jwk;
            }
            if (format !== 'jwk') throw fail('NotSupportedError', 'The format ' + format + ' is not supported.');
            const p = N.rsaJwk(k.data, isPrivate);
            const jwk = { kty: 'RSA', n: native.b64u(p[0]), e: native.b64u(p[1]) };
            if (isPrivate) ['d', 'p', 'q', 'dp', 'dq', 'qi'].forEach((name, i) => { jwk[name] = native.b64u(p[i + 2]); });
            const hash = k.algorithm.hash.name;
            jwk.alg = info.jwk === 'RSA-OAEP' ? (hash === 'SHA-1' ? 'RSA-OAEP' : 'RSA-OAEP-' + jwkName(hash)) : info.jwk + jwkName(hash);
            jwk.key_ops = k.usages.slice();
            jwk.ext = k.extractable;
            return jwk;
          }

          function useKey(key, alg, usage) {
            const k = K(key);
            if (k.algorithm.name !== alg.name) throw fail('InvalidAccessError', 'The key is no ' + alg.name + ' key.');
            if (!k.usages.includes(usage)) throw fail('InvalidAccessError', 'The key may not ' + usage + '.');
            return k;
          }

          function cipher(alg, k, encrypt, data) {
            if (alg.name === 'RSA-OAEP') {
              if (k.type !== (encrypt ? 'public' : 'private')) throw fail('InvalidAccessError', 'The key has the wrong type.');
              return N.rsaOaep(encrypt, k.algorithm.hash.name, alg.label, k.data, data);
            }
            if (alg.name === 'AES-GCM') {
              if (![32, 64, 96, 104, 112, 120, 128].includes(alg.tagLength)) throw fail('OperationError', 'The tag length is not allowed.');
              return N.aes('AES-GCM', encrypt, k.data, data, alg.iv, alg.additionalData, alg.tagLength, 0);
            }
            if (alg.name === 'AES-CBC') {
              if (alg.iv.length !== 16) throw fail('OperationError', 'The AES-CBC iv is 16 bytes long.');
              return N.aes('AES-CBC', encrypt, k.data, data, alg.iv, '', 0, 0);
            }
            if (alg.name === 'AES-CTR') {
              if (alg.counter.length !== 16) throw fail('OperationError', 'The AES-CTR counter is 16 bytes long.');
              if (alg.length <= 0 || alg.length > 128) throw fail('OperationError', 'The AES-CTR length is 1 to 128 bits.');
              return N.aes('AES-CTR', encrypt, k.data, data, alg.counter, '', 0, alg.length);
            }
            return N.aesKw(encrypt, k.data, data);
          }

          function sign(alg, k, data, signature) {
            const verifying = signature !== undefined;
            if (alg.name === 'HMAC') {
              const mac = N.hmac(k.algorithm.hash.name, k.data, data);
              if (!verifying) return mac;
              let diff = mac.length ^ signature.length;
              for (let i = 0; i < mac.length; i++) diff |= mac.charCodeAt(i) ^ signature.charCodeAt(i % Math.max(signature.length, 1));
              return diff === 0;
            }
            if (k.type !== (verifying ? 'public' : 'private')) throw fail('InvalidAccessError', 'The key has the wrong type.');
            if (alg.name === 'ECDSA') return verifying ? N.ecdsaVerify(alg.hash.name, k.data, data, signature) : N.ecdsaSign(alg.hash.name, k.data, data);
            const pss = alg.name === 'RSA-PSS';
            const salt = pss ? alg.saltLength : 0;
            return verifying ? N.rsaVerify(pss, k.algorithm.hash.name, salt, k.data, data, signature) : N.rsaSign(pss, k.algorithm.hash.name, salt, k.data, data);
          }

          function deriveBits(alg, k, length) {
            if (alg.name === 'ECDH') {
              if (k.type !== 'private') throw fail('InvalidAccessError', 'The base key is no private key.');
              const peer = K(alg.public);
              if (peer.type !== 'public' || peer.algorithm.name !== 'ECDH' || peer.algorithm.namedCurve !== k.algorithm.namedCurve) {
                throw fail('InvalidAccessError', 'The public key is no ECDH public key of the same curve.');
              }
              const secret = N.ecdh(k.data, peer.data);
              if (length === null || length === undefined) return secret;
              if (length > secret.length * 8) throw fail('OperationError', 'The length is longer than the shared secret.');
              const bytes = Math.ceil(length / 8);
              let result = secret.slice(0, bytes);
              if (length % 8) result = result.slice(0, bytes - 1) + String.fromCharCode(result.charCodeAt(bytes - 1) & (0xff << (8 - length % 8)) & 0xff);
              return result;
            }
            if (length === null || length === undefined || length % 8 !== 0) throw fail('OperationError', 'The length is not a multiple of 8.');
            if (length === 0) return '';
            if (alg.name === 'PBKDF2') {
              if (alg.iterations === 0) throw fail('OperationError', 'PBKDF2 needs at least one iteration.');
              return N.pbkdf2(alg.hash.name, k.data, alg.salt, alg.iterations, length / 8);
            }
            if (length > 255 * (parseInt(alg.hash.name.slice(4), 10) === 1 ? 160 : parseInt(alg.hash.name.slice(4), 10))) {
              throw fail('OperationError', 'The length is too long for HKDF.');
            }
            return N.hkdf(alg.hash.name, k.data, alg.salt, alg.info, length / 8);
          }

          function keyLength(alg) {
            if (kinds[alg.name].kind === 'aes') return aesLength(alg.length);
            if (alg.name === 'HMAC') {
              const length = alg.length === undefined ? blockBits[alg.hash.name] : alg.length;
              if (length === 0) throw new TypeError('An HMAC key cannot be empty.');
              return length;
            }
            return null;
          }

          function formatOf(format) {
            format = String(format);
            if (!['raw', 'spki', 'pkcs8', 'jwk'].includes(format)) throw new TypeError('Unknown key format ' + format + '.');
            return format;
          }
          function keyData(format, data) {
            if (format === 'jwk') {
              if (data === null || typeof data !== 'object' || ArrayBuffer.isView(data) || data instanceof ArrayBuffer) throw new TypeError('The JWK is no object.');
              return Object.assign({}, data);
            }
            return source(data, 'The key data');
          }
          function args(list, count) {
            if (list.length < count) throw new TypeError('The method needs ' + count + ' arguments.');
          }
          function needKey(key, what) {
            if (!keys.has(key)) throw new TypeError(what + ' is not a CryptoKey.');
            return key;
          }

          // Every method returns a promise; its work runs on the engine's event loop (a microtask, as the GPU bindings' promises)
          // after the arguments were taken, so a page's whole chain of operations settles before its next frame.
          function run(prepare, list, count) {
            return new Promise((resolve, reject) => {
              let task;
              try { args(list, count); task = prepare(); } catch (e) { reject(e); return; }
              later(() => { try { resolve(call(task)); } catch (e) { reject(e); } });
            });
          }

          class SubtleCrypto {
            constructor() { illegal(); }
            digest(algorithm, data) {
              return run(() => { const alg = normalize('digest', algorithm); const bytes = source(data); return () => toBuffer(N.digest(alg.name, bytes)); }, arguments, 2);
            }
            generateKey(algorithm, extractable, keyUsages) {
              return run(() => {
                const alg = normalize('generateKey', algorithm); const usages = usagesOf(keyUsages);
                return () => generate(alg, Boolean(extractable), usages);
              }, arguments, 3);
            }
            importKey(format, keyData_, algorithm, extractable, keyUsages) {
              return run(() => {
                const f = formatOf(format); const data = keyData(f, keyData_);
                const alg = normalize('importKey', algorithm); const usages = usagesOf(keyUsages);
                return () => importKey(f, data, alg, Boolean(extractable), usages);
              }, arguments, 5);
            }
            exportKey(format, key) {
              return run(() => { const f = formatOf(format); needKey(key, 'key'); return () => exportKey(f, key); }, arguments, 2);
            }
            encrypt(algorithm, key, data) {
              return run(() => {
                const alg = normalize('encrypt', algorithm); needKey(key, 'key'); const bytes = source(data);
                return () => toBuffer(cipher(alg, useKey(key, alg, 'encrypt'), true, bytes));
              }, arguments, 3);
            }
            decrypt(algorithm, key, data) {
              return run(() => {
                const alg = normalize('decrypt', algorithm); needKey(key, 'key'); const bytes = source(data);
                return () => toBuffer(cipher(alg, useKey(key, alg, 'decrypt'), false, bytes));
              }, arguments, 3);
            }
            sign(algorithm, key, data) {
              return run(() => {
                const alg = normalize('sign', algorithm); needKey(key, 'key'); const bytes = source(data);
                return () => toBuffer(sign(alg, useKey(key, alg, 'sign'), bytes));
              }, arguments, 3);
            }
            verify(algorithm, key, signature, data) {
              return run(() => {
                const alg = normalize('verify', algorithm); needKey(key, 'key'); const sig = source(signature, 'The signature'); const bytes = source(data);
                return () => sign(alg, useKey(key, alg, 'verify'), bytes, sig);
              }, arguments, 4);
            }
            deriveBits(algorithm, baseKey, length) {
              const list = arguments;
              return run(() => {
                const alg = normalize('deriveBits', algorithm); needKey(baseKey, 'baseKey');
                const bits = length === undefined || length === null ? null : Math.trunc(Number(length));
                return () => toBuffer(deriveBits(alg, useKey(baseKey, alg, 'deriveBits'), bits));
              }, list, 2);
            }
            deriveKey(algorithm, baseKey, derivedKeyType, extractable, keyUsages) {
              return run(() => {
                const alg = normalize('deriveBits', algorithm); needKey(baseKey, 'baseKey');
                const importAlg = normalize('importKey', derivedKeyType);
                const lengthAlg = normalize('getKeyLength', derivedKeyType);
                const usages = usagesOf(keyUsages);
                return () => {
                  const k = useKey(baseKey, alg, 'deriveKey');
                  const bits = deriveBits(alg, k, keyLength(lengthAlg));
                  return importKey('raw', bits, importAlg, Boolean(extractable), usages);
                };
              }, arguments, 5);
            }
            wrapKey(format, key, wrappingKey, wrapAlgorithm) {
              return run(() => {
                const f = formatOf(format); needKey(key, 'key'); needKey(wrappingKey, 'wrappingKey');
                const alg = normalize('wrapKey', wrapAlgorithm);
                return () => {
                  const k = useKey(wrappingKey, alg, 'wrapKey');
                  const exported = exportKey(f, key);
                  const bytes = f === 'jwk' ? toBin(encoder.encode(JSON.stringify(exported))) : toBin(new Uint8Array(exported));
                  return toBuffer(cipher(alg, k, true, bytes));
                };
              }, arguments, 4);
            }
            unwrapKey(format, wrappedKey, unwrappingKey, unwrapAlgorithm, unwrappedKeyAlgorithm, extractable, keyUsages) {
              return run(() => {
                const f = formatOf(format); const wrapped = source(wrappedKey, 'The wrapped key'); needKey(unwrappingKey, 'unwrappingKey');
                const alg = normalize('unwrapKey', unwrapAlgorithm);
                const importAlg = normalize('importKey', unwrappedKeyAlgorithm);
                const usages = usagesOf(keyUsages);
                return () => {
                  const bytes = cipher(alg, useKey(unwrappingKey, alg, 'unwrapKey'), false, wrapped);
                  let data = bytes;
                  if (f === 'jwk') {
                    try { data = JSON.parse(decoder.decode(toBytes(bytes))); } catch (e) { throw fail('DataError', 'The unwrapped key is no JWK.'); }
                    data = keyData('jwk', data);
                  }
                  return importKey(f, data, importAlg, Boolean(extractable), usages);
                };
              }, arguments, 7);
            }
          }
          tag(SubtleCrypto, 'SubtleCrypto');

          if (native.secure) {
            const subtle = Object.create(SubtleCrypto.prototype);
            Object.defineProperty(Crypto.prototype, 'subtle', { get: () => subtle, enumerable: true, configurable: true });
            define('SubtleCrypto', SubtleCrypto);
            define('CryptoKey', CryptoKey);
          }

          return {
            inspect: (value) => {
              const k = keys.get(value);
              return k ? [k.type, k.extractable, k.algorithm, k.usages, k.data] : undefined;
            },
            create: (type, extractable, algorithm, usages, data) => makeKey(type, extractable, algorithm, usages, data),
          };
        })
        """;
}
