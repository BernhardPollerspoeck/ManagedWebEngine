using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The native operations of Web Crypto (<see cref="CryptoScript"/>), shared by both script engines (contracts.md 9.102,
/// #1494): random bytes and UUIDs, digests, HMAC, AES-GCM, -CBC, -CTR and -KW, PBKDF2, HKDF, ECDSA, ECDH, RSASSA-PKCS1-v1_5,
/// RSA-PSS and RSA-OAEP on the runtime's <see cref="System.Security.Cryptography"/>. The engine hands each operation its
/// arguments as .NET values (string, double, bool, null, and object?[] for an array) and returns its result as a value of
/// its realm (a string, a bool, null or an array of those). Bytes are binary strings (one character per byte). A key's
/// material is raw bytes (secret keys), SubjectPublicKeyInfo (public keys) or PKCS #8 (private keys). An operation fails
/// with an exception whose <see cref="FailureMessage"/> the engine throws as an Error, which the script turns into that
/// DOMException.
/// </summary>
public static class CryptoOperations
{
    /// <summary>The operations by the name the script calls them (native.name(...)).</summary>
    public static IReadOnlyDictionary<string, Func<object?[], object?>> Natives { get; } = new Dictionary<string, Func<object?[], object?>>(StringComparer.Ordinal)
    {
        ["random"] = a => Binary(RandomNumberGenerator.GetBytes(Int(a, 0))),
        ["uuid"] = _ => Guid.NewGuid().ToString("D"),
        ["b64u"] = a => Base64Url(Bytes(a, 0)),
        ["unb64u"] = a => Binary(FromBase64Url(Text(a, 0))),
        ["digest"] = a => Binary(Digest(Text(a, 0), Bytes(a, 1))),
        ["hmac"] = a => Binary(Hmac(Text(a, 0), Bytes(a, 1), Bytes(a, 2))),
        ["aes"] = Aes,
        ["aesKw"] = a => Binary(Bool(a, 0) ? KeyWrap(Bytes(a, 1), Bytes(a, 2)) : KeyUnwrap(Bytes(a, 1), Bytes(a, 2))),
        ["pbkdf2"] = a => Binary(Rfc2898DeriveBytes.Pbkdf2(Bytes(a, 1), Bytes(a, 2), Int(a, 3), Hash(Text(a, 0)), Int(a, 4))),
        ["hkdf"] = a => Binary(HKDF.DeriveKey(Hash(Text(a, 0)), Bytes(a, 1), Int(a, 4), Bytes(a, 2), Bytes(a, 3))),
        ["ecGenerate"] = EcGenerate,
        ["ecImport"] = EcImport,
        ["ecJwk"] = EcJwk,
        ["ecdsaSign"] = a =>
        {
            using var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(Bytes(a, 1), out int _);
            return Binary(key.SignData(Bytes(a, 2), Hash(Text(a, 0))));
        },
        ["ecdsaVerify"] = a =>
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Bytes(a, 1), out int _);
            var signature = Bytes(a, 3);
            return signature.Length == 2 * CoordinateSize(key.KeySize) && key.VerifyData(Bytes(a, 2), signature, Hash(Text(a, 0)));
        },
        ["ecdh"] = a =>
        {
            using var own = ECDiffieHellman.Create();
            own.ImportPkcs8PrivateKey(Bytes(a, 0), out int _);
            using var peer = ECDiffieHellman.Create();
            peer.ImportSubjectPublicKeyInfo(Bytes(a, 1), out int _);
            return Binary(own.DeriveRawSecretAgreement(peer.PublicKey));
        },
        ["rsaGenerate"] = RsaGenerate,
        ["rsaImport"] = RsaImport,
        ["rsaJwk"] = RsaJwk,
        ["rsaSign"] = a =>
        {
            using var key = RSA.Create();
            key.ImportPkcs8PrivateKey(Bytes(a, 3), out int _);
            return Binary(key.SignData(Bytes(a, 4), Hash(Text(a, 1)), SignaturePadding(a)));
        },
        ["rsaVerify"] = a =>
        {
            using var key = RSA.Create();
            key.ImportSubjectPublicKeyInfo(Bytes(a, 3), out int _);
            return key.VerifyData(Bytes(a, 4), Bytes(a, 5), Hash(Text(a, 1)), SignaturePadding(a));
        },
        ["rsaOaep"] = RsaOaep,
    };

    /// <summary>
    /// The message of the Error an engine throws for a failed operation, "<c>DOMException name|message</c>"; null for an
    /// exception that is no failure of the operation (the engine lets it through).
    /// </summary>
    public static string? FailureMessage(Exception exception) => exception switch
    {
        CryptoFailure failure => $"{failure.Name}|{failure.Message}",
        // The runtime refuses what it does not support (an AES-GCM iv other than 12 bytes) with an argument exception.
        CryptographicException or ArgumentException => $"OperationError|{exception.Message}",
        _ => null,
    };

    /// <summary>aes(mode, encrypt, key, data, iv, additionalData, tagLength, counterLength): AES-GCM, AES-CBC or AES-CTR.</summary>
    private static object? Aes(object?[] a)
    {
        var mode = Text(a, 0);
        var encrypt = Bool(a, 1);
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
    private static object? EcGenerate(object?[] a)
    {
        using var key = ECDsa.Create(Curve(Text(a, 0)));
        return (object?[])[Binary(key.ExportPkcs8PrivateKey()), Binary(key.ExportSubjectPublicKeyInfo())];
    }

    /// <summary>
    /// ecImport(format, namedCurve, data, x, y, d): ["public" or "private", SubjectPublicKeyInfo or PKCS #8], the key
    /// checked against the curve; data is the raw point, the SPKI or the PKCS #8, x, y and d the JWK's coordinates.
    /// </summary>
    private static object? EcImport(object?[] a)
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
                    var d = Arg(a, 5) is string ? Bytes(a, 5) : null;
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

        var isPrivate = format == "pkcs8" || format == "jwk" && Arg(a, 5) is string;
        return isPrivate
            ? (object?[])["private", Binary(key.ExportPkcs8PrivateKey())]
            : (object?[])["public", Binary(key.ExportSubjectPublicKeyInfo())];
    }

    /// <summary>ecJwk(der, private): [x, y, d] of the key (d null for a public key).</summary>
    private static object? EcJwk(object?[] a)
    {
        using var key = ECDsa.Create();
        var isPrivate = Bool(a, 1);
        if (isPrivate)
        {
            key.ImportPkcs8PrivateKey(Bytes(a, 0), out int _);
        }
        else
        {
            key.ImportSubjectPublicKeyInfo(Bytes(a, 0), out int _);
        }

        var parameters = key.ExportParameters(isPrivate);
        return (object?[])[Binary(parameters.Q.X!), Binary(parameters.Q.Y!), isPrivate ? Binary(parameters.D!) : null];
    }

    /// <summary>rsaGenerate(modulusLength, publicExponent): [PKCS #8, SubjectPublicKeyInfo]; the runtime makes only 65537.</summary>
    private static object? RsaGenerate(object?[] a)
    {
        var bits = Int(a, 0);
        if (new BigInteger(Bytes(a, 1), isUnsigned: true, isBigEndian: true) != 65537 || bits < 256 || bits % 8 != 0)
        {
            throw new CryptoFailure("OperationError", "Only RSA keys with the public exponent 65537 and a whole number of bytes are supported.");
        }

        using var key = RSA.Create(bits);
        return (object?[])[Binary(key.ExportPkcs8PrivateKey()), Binary(key.ExportSubjectPublicKeyInfo())];
    }

    /// <summary>
    /// rsaImport(format, data, jwkParts): ["public" or "private", SPKI or PKCS #8, modulusLength, publicExponent]; jwkParts
    /// is [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key).
    /// </summary>
    private static object? RsaImport(object?[] a)
    {
        var format = Text(a, 0);
        using var key = RSA.Create();
        bool isPrivate;
        try
        {
            if (format == "jwk")
            {
                var parts = Arg(a, 2) as object?[] ?? [];
                var n = TrimZeros(FromBinary(Part(parts, 0)));
                var e = TrimZeros(FromBinary(Part(parts, 1)));
                isPrivate = parts.Length > 2 && parts[2] is string;
                var parameters = new RSAParameters { Modulus = n, Exponent = e };
                if (isPrivate)
                {
                    var half = (n.Length + 1) / 2;
                    string Needed(int i) => parts.Length > i && parts[i] is string part
                        ? part
                        : throw new CryptoFailure("DataError", "A private RSA JWK needs p, q, dp, dq and qi.");
                    parameters.D = Pad(FromBinary(Part(parts, 2)), n.Length);
                    parameters.P = Pad(FromBinary(Needed(3)), half);
                    parameters.Q = Pad(FromBinary(Needed(4)), half);
                    parameters.DP = Pad(FromBinary(Needed(5)), half);
                    parameters.DQ = Pad(FromBinary(Needed(6)), half);
                    parameters.InverseQ = Pad(FromBinary(Needed(7)), half);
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
        return (object?[])[
            isPrivate ? "private" : "public",
            Binary(isPrivate ? key.ExportPkcs8PrivateKey() : key.ExportSubjectPublicKeyInfo()),
            (double)key.KeySize,
            Binary(exponent)];
    }

    /// <summary>rsaJwk(der, private): [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key).</summary>
    private static object? RsaJwk(object?[] a)
    {
        using var key = RSA.Create();
        var isPrivate = Bool(a, 1);
        if (isPrivate)
        {
            key.ImportPkcs8PrivateKey(Bytes(a, 0), out int _);
        }
        else
        {
            key.ImportSubjectPublicKeyInfo(Bytes(a, 0), out int _);
        }

        var p = key.ExportParameters(isPrivate);
        string? Part(byte[]? value) => value is null ? null : Binary(TrimZeros(value));
        return (object?[])[Part(p.Modulus), Part(p.Exponent), Part(p.D), Part(p.P), Part(p.Q), Part(p.DP), Part(p.DQ), Part(p.InverseQ)];
    }

    /// <summary>rsaOaep(encrypt, hash, label, der, data): RSA-OAEP with MGF1 over the same hash.</summary>
    private static object? RsaOaep(object?[] a)
    {
        if (Bytes(a, 2).Length > 0)
        {
            throw new CryptoFailure("OperationError", "RSA-OAEP with a label is not supported.");
        }

        var encrypt = Bool(a, 0);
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
    private static RSASignaturePadding SignaturePadding(object?[] a)
    {
        if (!Bool(a, 0))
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

    private static object? Arg(object?[] args, int index) => index < args.Length ? args[index] : null;

    private static int Int(object?[] args, int index) => Arg(args, index) switch
    {
        double number => (int)number,
        int number => number,
        bool flag => flag ? 1 : 0,
        string text when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) => (int)number,
        _ => 0,
    };

    private static bool Bool(object?[] args, int index) => Arg(args, index) switch
    {
        bool flag => flag,
        double number => number != 0 && !double.IsNaN(number),
        int number => number != 0,
        string text => text.Length > 0,
        null => false,
        _ => true,
    };

    private static string Text(object?[] args, int index) => Arg(args, index) switch
    {
        string text => text,
        null => string.Empty,
        IFormattable value => value.ToString(null, CultureInfo.InvariantCulture),
        var value => value.ToString() ?? string.Empty,
    };

    private static byte[] Bytes(object?[] args, int index) => FromBinary(Text(args, index));

    private static string Part(object?[] parts, int index) => parts.Length > index && parts[index] is string part ? part : string.Empty;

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
}
