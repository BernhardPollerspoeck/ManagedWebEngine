using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// The native operations of <see cref="CryptoScript"/> on the runtime's <see cref="System.Security.Cryptography"/>, shared by
/// both script engines (#1575): each engine converts its arguments (bytes are binary strings in the script, one character per
/// byte, see <see cref="Binary"/> and <see cref="FromBinary"/>) and calls these. A key's material is raw bytes (secret keys),
/// SubjectPublicKeyInfo (public keys) or PKCS #8 (private keys). A failure is a <see cref="CryptoFailure"/> or an exception
/// <see cref="FailureText"/> turns into the "<c>DOMException name|message</c>" the script turns into that DOMException.
/// </summary>
public static class CryptoOperations
{
    /// <summary>
    /// The message of the Error a native operation fails with for <paramref name="exception"/>: "name|message"; null for an
    /// exception that is no failure of an operation.
    /// </summary>
    public static string? FailureText(Exception exception) => exception switch
    {
        CryptoFailure failure => $"{failure.Name}|{failure.Message}",
        // The runtime refuses what it does not support (an AES-GCM iv other than 12 bytes) with an argument exception.
        CryptographicException or ArgumentException => $"OperationError|{exception.Message}",
        _ => null,
    };

    public static byte[] Random(int length) => RandomNumberGenerator.GetBytes(length);

    public static string Uuid() => Guid.NewGuid().ToString("D");

    public static byte[] Pbkdf2(string hash, byte[] password, byte[] salt, int iterations, int length) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, Hash(hash), length);

    public static byte[] Hkdf(string hash, byte[] key, byte[] salt, byte[] info, int length) =>
        HKDF.DeriveKey(Hash(hash), key, length, salt, info);

    /// <summary>AES-KW: wraps or unwraps <paramref name="data"/>.</summary>
    public static byte[] AesKw(bool wrap, byte[] key, byte[] data) => wrap ? KeyWrap(key, data) : KeyUnwrap(key, data);

    /// <summary>AES-GCM, AES-CBC or AES-CTR (<paramref name="mode"/>).</summary>
    public static byte[] Aes(string mode, bool encrypt, byte[] key, byte[] data, byte[] iv, byte[] additionalData, int tagLength, int counterLength)
    {
        switch (mode)
        {
            case "AES-GCM":
            {
                var tagBytes = tagLength / 8;
                if (tagBytes is < 12 or > 16)
                {
                    throw new CryptoFailure("OperationError", "This AES-GCM tag length is not supported.");
                }

                using var gcm = new AesGcm(key, tagBytes);
                if (encrypt)
                {
                    var output = new byte[data.Length + tagBytes];
                    gcm.Encrypt(iv, data, output.AsSpan(0, data.Length), output.AsSpan(data.Length), additionalData);
                    return output;
                }

                if (data.Length < tagBytes)
                {
                    throw new CryptoFailure("OperationError", "The data is shorter than the tag.");
                }

                var plain = new byte[data.Length - tagBytes];
                gcm.Decrypt(iv, data.AsSpan(0, plain.Length), data.AsSpan(plain.Length), plain, additionalData);
                return plain;
            }

            case "AES-CBC":
            {
                using var aes = System.Security.Cryptography.Aes.Create();
                aes.Key = key;
                return encrypt ? aes.EncryptCbc(data, iv, PaddingMode.PKCS7) : aes.DecryptCbc(data, iv, PaddingMode.PKCS7);
            }

            default:
                return Ctr(key, iv, counterLength, data);
        }
    }

    /// <summary>A new EC key pair on <paramref name="curve"/>: (PKCS #8, SubjectPublicKeyInfo).</summary>
    public static (byte[] Private, byte[] Public) EcGenerate(string curve)
    {
        using var key = ECDsa.Create(Curve(curve));
        return (key.ExportPkcs8PrivateKey(), key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>
    /// An EC key checked against the curve: ("public" or "private", SubjectPublicKeyInfo or PKCS #8); data is the raw point,
    /// the SPKI or the PKCS #8, x, y and d the JWK's coordinates (d null for a public JWK).
    /// </summary>
    public static (string Type, byte[] Der) EcImport(string format, string curve, byte[] data, byte[] x, byte[] y, byte[]? d)
    {
        var size = CoordinateSize(curve);
        using var key = ECDsa.Create();
        try
        {
            switch (format)
            {
                case "raw":
                {
                    if (data.Length != 1 + 2 * size || data[0] != 4)
                    {
                        throw new CryptoFailure("DataError", "The raw key is no uncompressed point of the curve.");
                    }

                    key.ImportParameters(new ECParameters { Curve = Curve(curve), Q = new ECPoint { X = data[1..(1 + size)], Y = data[(1 + size)..] } });
                    break;
                }

                case "spki":
                case "pkcs8":
                {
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

        var isPrivate = format == "pkcs8" || format == "jwk" && d is not null;
        return isPrivate ? ("private", key.ExportPkcs8PrivateKey()) : ("public", key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>The JWK coordinates of an EC key: (x, y, d), d null for a public key.</summary>
    public static (byte[] X, byte[] Y, byte[]? D) EcJwk(byte[] der, bool isPrivate)
    {
        using var key = ECDsa.Create();
        if (isPrivate)
        {
            key.ImportPkcs8PrivateKey(der, out int _);
        }
        else
        {
            key.ImportSubjectPublicKeyInfo(der, out int _);
        }

        var parameters = key.ExportParameters(isPrivate);
        return (parameters.Q.X!, parameters.Q.Y!, isPrivate ? parameters.D! : null);
    }

    public static byte[] EcdsaSign(string hash, byte[] privateKey, byte[] data)
    {
        using var key = ECDsa.Create();
        key.ImportPkcs8PrivateKey(privateKey, out int _);
        return key.SignData(data, Hash(hash));
    }

    public static bool EcdsaVerify(string hash, byte[] publicKey, byte[] data, byte[] signature)
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out int _);
        return signature.Length == 2 * CoordinateSize(key.KeySize) && key.VerifyData(data, signature, Hash(hash));
    }

    public static byte[] Ecdh(byte[] privateKey, byte[] publicKey)
    {
        using var own = ECDiffieHellman.Create();
        own.ImportPkcs8PrivateKey(privateKey, out int _);
        using var peer = ECDiffieHellman.Create();
        peer.ImportSubjectPublicKeyInfo(publicKey, out int _);
        return own.DeriveRawSecretAgreement(peer.PublicKey);
    }

    /// <summary>A new RSA key pair: (PKCS #8, SubjectPublicKeyInfo); the runtime makes only the exponent 65537.</summary>
    public static (byte[] Private, byte[] Public) RsaGenerate(int bits, byte[] publicExponent)
    {
        if (new BigInteger(publicExponent, isUnsigned: true, isBigEndian: true) != 65537 || bits < 256 || bits % 8 != 0)
        {
            throw new CryptoFailure("OperationError", "Only RSA keys with the public exponent 65537 and a whole number of bytes are supported.");
        }

        using var key = RSA.Create(bits);
        return (key.ExportPkcs8PrivateKey(), key.ExportSubjectPublicKeyInfo());
    }

    /// <summary>
    /// An RSA key: ("public" or "private", SPKI or PKCS #8, modulusLength, publicExponent); <paramref name="jwkParts"/> is
    /// [n, e, d, p, q, dp, dq, qi] of a JWK (d and the rest null for a public key), else data is the SPKI or PKCS #8.
    /// </summary>
    public static (string Type, byte[] Der, int ModulusLength, byte[] PublicExponent) RsaImport(string format, byte[] data, IReadOnlyList<byte[]?> jwkParts)
    {
        using var key = RSA.Create();
        bool isPrivate;
        try
        {
            if (format == "jwk")
            {
                var n = TrimZeros(jwkParts[0] ?? []);
                var e = TrimZeros(jwkParts[1] ?? []);
                isPrivate = jwkParts[2] is not null;
                var parameters = new RSAParameters { Modulus = n, Exponent = e };
                if (isPrivate)
                {
                    var half = (n.Length + 1) / 2;
                    byte[] Part(int i) => jwkParts[i] ?? throw new CryptoFailure("DataError", "A private RSA JWK needs p, q, dp, dq and qi.");
                    parameters.D = Pad(jwkParts[2]!, n.Length);
                    parameters.P = Pad(Part(3), half);
                    parameters.Q = Pad(Part(4), half);
                    parameters.DP = Pad(Part(5), half);
                    parameters.DQ = Pad(Part(6), half);
                    parameters.InverseQ = Pad(Part(7), half);
                }

                key.ImportParameters(parameters);
            }
            else
            {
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

        return (isPrivate ? "private" : "public",
            isPrivate ? key.ExportPkcs8PrivateKey() : key.ExportSubjectPublicKeyInfo(),
            key.KeySize,
            key.ExportParameters(false).Exponent!);
    }

    /// <summary>The JWK members of an RSA key: [n, e, d, p, q, dp, dq, qi] (d and the rest null for a public key).</summary>
    public static byte[]?[] RsaJwk(byte[] der, bool isPrivate)
    {
        using var key = RSA.Create();
        if (isPrivate)
        {
            key.ImportPkcs8PrivateKey(der, out int _);
        }
        else
        {
            key.ImportSubjectPublicKeyInfo(der, out int _);
        }

        var p = key.ExportParameters(isPrivate);
        static byte[]? Part(byte[]? value) => value is null ? null : TrimZeros(value);
        return [Part(p.Modulus), Part(p.Exponent), Part(p.D), Part(p.P), Part(p.Q), Part(p.DP), Part(p.DQ), Part(p.InverseQ)];
    }

    /// <summary>RSASSA-PKCS1-v1_5 or (<paramref name="pss"/>) RSA-PSS.</summary>
    public static byte[] RsaSign(bool pss, string hash, int saltLength, byte[] privateKey, byte[] data)
    {
        using var key = RSA.Create();
        key.ImportPkcs8PrivateKey(privateKey, out int _);
        return key.SignData(data, Hash(hash), SignaturePadding(pss, hash, saltLength));
    }

    public static bool RsaVerify(bool pss, string hash, int saltLength, byte[] publicKey, byte[] data, byte[] signature)
    {
        using var key = RSA.Create();
        key.ImportSubjectPublicKeyInfo(publicKey, out int _);
        return key.VerifyData(data, signature, Hash(hash), SignaturePadding(pss, hash, saltLength));
    }

    /// <summary>RSA-OAEP with MGF1 over the same hash.</summary>
    public static byte[] RsaOaep(bool encrypt, string hash, byte[] label, byte[] der, byte[] data)
    {
        if (label.Length > 0)
        {
            throw new CryptoFailure("OperationError", "RSA-OAEP with a label is not supported.");
        }

        var padding = RSAEncryptionPadding.CreateOaep(Hash(hash));
        using var key = RSA.Create();
        if (encrypt)
        {
            key.ImportSubjectPublicKeyInfo(der, out int _);
            return key.Encrypt(data, padding);
        }

        key.ImportPkcs8PrivateKey(der, out int _);
        return key.Decrypt(data, padding);
    }

    private static RSASignaturePadding SignaturePadding(bool pss, string hash, int saltLength)
    {
        if (!pss)
        {
            return RSASignaturePadding.Pkcs1;
        }

        // The runtime's PSS uses a salt as long as the hash; other salt lengths have no runtime support.
        if (saltLength != HashLength(hash))
        {
            throw new CryptoFailure("NotSupportedError", "RSA-PSS supports only a salt as long as the hash.");
        }

        return RSASignaturePadding.Pss;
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

    private static int HashLength(string hash) => hash switch
    {
        "SHA-1" => 20,
        "SHA-256" => 32,
        "SHA-384" => 48,
        _ => 64,
    };

    public static byte[] Digest(string hash, byte[] data) => hash switch
    {
        "SHA-1" => SHA1.HashData(data),
        "SHA-256" => SHA256.HashData(data),
        "SHA-384" => SHA384.HashData(data),
        _ => SHA512.HashData(data),
    };

    public static byte[] Hmac(string hash, byte[] key, byte[] data) => hash switch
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

    public static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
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

    /// <summary>Bytes as a binary string, one character per byte.</summary>
    public static string Binary(byte[] bytes) => Encoding.Latin1.GetString(bytes);

    /// <summary>A binary string's bytes (the low byte of each character).</summary>
    public static byte[] FromBinary(string text)
    {
        var bytes = new byte[text.Length];
        for (var i = 0; i < text.Length; i++)
        {
            bytes[i] = (byte)text[i];
        }

        return bytes;
    }

    /// <summary>A failed operation with the name of the DOMException the promise rejects with.</summary>
    public sealed class CryptoFailure(string name, string message) : Exception(message)
    {
        public string Name { get; } = name;
    }
}
