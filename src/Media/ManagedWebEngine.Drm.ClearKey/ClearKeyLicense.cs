using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

namespace ManagedWebEngine.Drm.ClearKey;

/// <summary>
/// The Clear Key formats of EME (section 9.1): the key ids of the initialization data types "keyids" (JSON), "cenc"
/// (pssh boxes of the common system id, version 1) and "webm" (one raw key id), the license request
/// <c>{"kids":[...],"type":"temporary"}</c> and the license response, a JSON Web Key set of symmetric keys, base64url.
/// </summary>
public static class ClearKeyLicense
{
    /// <summary>The common system id of CENC (W3C "Common PSSH box format"): 1077efec-c0b2-4d02-ace3-3c1e52e2fb4b.</summary>
    public static ReadOnlySpan<byte> CommonSystemId =>
        [0x10, 0x77, 0xEF, 0xEC, 0xC0, 0xB2, 0x4D, 0x02, 0xAC, 0xE3, 0x3C, 0x1E, 0x52, 0xE2, 0xFB, 0x4B];

    /// <summary>The key ids of the initialization data; <see cref="ArgumentException"/> if it does not parse or names none.</summary>
    public static IReadOnlyList<byte[]> KeyIds(string initDataType, ReadOnlySpan<byte> initData)
    {
        var ids = initDataType switch
        {
            "keyids" => ParseKeyIds(initData),
            "cenc" => ParsePssh(initData),
            "webm" => initData.Length is > 0 and <= 512 ? [initData.ToArray()] : throw new ArgumentException("The webm initialization data is not a key id."),
            _ => throw new NotSupportedException($"The initialization data type '{initDataType}' is not supported."),
        };
        return ids.Count == 0 ? throw new ArgumentException("The initialization data names no key id.") : ids;
    }

    /// <summary>The license request of the key ids.</summary>
    public static byte[] Request(IEnumerable<byte[]> keyIds, string type = "temporary")
    {
        using var stream = new MemoryStream();
        using (var json = new Utf8JsonWriter(stream))
        {
            json.WriteStartObject();
            json.WriteStartArray("kids");
            foreach (var id in keyIds)
            {
                json.WriteStringValue(Base64Url(id));
            }

            json.WriteEndArray();
            json.WriteString("type", type);
            json.WriteEndObject();
        }

        return stream.ToArray();
    }

    /// <summary>The keys of a license response, key id to key; <see cref="ArgumentException"/> if it is not a JWK set of "oct" keys.</summary>
    public static IReadOnlyList<(byte[] KeyId, byte[] Key)> ParseResponse(ReadOnlySpan<byte> response)
    {
        try
        {
            using var document = JsonDocument.Parse(response.ToArray());
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("keys", out var keys)
                || keys.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("The license is not a JSON Web Key set.");
            }

            var result = new List<(byte[], byte[])>();
            foreach (var jwk in keys.EnumerateArray())
            {
                if (jwk.ValueKind != JsonValueKind.Object || !jwk.TryGetProperty("kty", out var kty) || kty.GetString() != "oct"
                    || !jwk.TryGetProperty("k", out var k) || !jwk.TryGetProperty("kid", out var kid))
                {
                    throw new ArgumentException("A key of the license is not a symmetric JSON Web Key with k and kid.");
                }

                var key = FromBase64Url(k.GetString());
                if (key.Length != 16)
                {
                    throw new ArgumentException("A key of the license is not 128 bits long.");
                }

                result.Add((FromBase64Url(kid.GetString()), key));
            }

            return result.Count == 0 ? throw new ArgumentException("The license holds no key.") : result;
        }
        catch (JsonException e)
        {
            throw new ArgumentException("The license is not JSON.", e);
        }
    }

    /// <summary>Base64url without padding (RFC 4648 section 5), as JWK uses it.</summary>
    public static string Base64Url(ReadOnlySpan<byte> bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Base64url with or without padding; <see cref="ArgumentException"/> if it is not.</summary>
    public static byte[] FromBase64Url(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            throw new ArgumentException("An empty base64url value.");
        }

        var base64 = text.Replace('-', '+').Replace('_', '/');
        base64 = base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '=');
        try
        {
            return Convert.FromBase64String(base64);
        }
        catch (FormatException e)
        {
            throw new ArgumentException("A value is not base64url.", e);
        }
    }

    private static List<byte[]> ParseKeyIds(ReadOnlySpan<byte> initData)
    {
        try
        {
            using var document = JsonDocument.Parse(Encoding.UTF8.GetString(initData));
            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("kids", out var kids)
                || kids.ValueKind != JsonValueKind.Array)
            {
                throw new ArgumentException("The keyids initialization data has no kids array.");
            }

            var ids = new List<byte[]>();
            foreach (var kid in kids.EnumerateArray())
            {
                var id = FromBase64Url(kid.ValueKind == JsonValueKind.String ? kid.GetString() : null);
                if (id.Length is 0 or > 512)
                {
                    throw new ArgumentException("A key id of the keyids initialization data has a wrong length.");
                }

                ids.Add(id);
            }

            return ids;
        }
        catch (JsonException e)
        {
            throw new ArgumentException("The keyids initialization data is not JSON.", e);
        }
    }

    private static List<byte[]> ParsePssh(ReadOnlySpan<byte> initData)
    {
        var ids = new List<byte[]>();
        var offset = 0;
        while (offset < initData.Length)
        {
            if (initData.Length - offset < 32)
            {
                throw new ArgumentException("The cenc initialization data is not a list of pssh boxes.");
            }

            var size = (int)BinaryPrimitives.ReadUInt32BigEndian(initData[offset..]);
            if (size < 32 || size > initData.Length - offset || !initData.Slice(offset + 4, 4).SequenceEqual("pssh"u8))
            {
                throw new ArgumentException("The cenc initialization data is not a list of pssh boxes.");
            }

            var box = initData.Slice(offset, size);
            var version = box[8];
            if (version >= 1 && box.Slice(12, 16).SequenceEqual(CommonSystemId))
            {
                var count = (int)BinaryPrimitives.ReadUInt32BigEndian(box[28..]);
                if (count < 0 || 32 + count * 16 > size)
                {
                    throw new ArgumentException("The key id count of a pssh box is too large.");
                }

                for (var i = 0; i < count; i++)
                {
                    var id = box.Slice(32 + i * 16, 16).ToArray();
                    if (!ids.Exists(known => known.AsSpan().SequenceEqual(id)))
                    {
                        ids.Add(id);
                    }
                }
            }

            offset += size;
        }

        return ids;
    }
}
