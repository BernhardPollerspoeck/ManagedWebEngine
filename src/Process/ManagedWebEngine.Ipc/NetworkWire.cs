using System.Buffers.Binary;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Ipc;

/// <summary>The kinds of the network process's messages (see <see cref="NetworkWire"/>).</summary>
internal enum NetworkMessageKind : byte
{
    // Renderer to network process.
    Send = 1,
    Cancel = 2,
    GetCookies = 3,
    SetCookies = 4,
    ClearCookies = 5,
    CacheLookup = 6,
    CacheStore = 7,
    CacheConditionalHeaders = 8,
    CacheFreshen = 9,
    // Clears the HTTP cache (#1431): all of it, or one site's entries.
    CacheClear = 28,

    // Access to local files (#1217). Bind: the host's first message on a connection it hands to a sandboxed renderer, with the
    // renderer's token. Control: the host's first message on its own connection, with the secret it gave the network program on
    // standard input. Grant: on a control connection only, a folder (and its subfolders) the token's renderer may read files from.
    Bind = 10,
    Control = 11,
    Grant = 12,

    // WebSockets (#1198): Connect opens one (its id names it from then on), Send and Close travel in order to the open
    // connection, Cancel aborts it.
    WebSocketConnect = 13,
    WebSocketSend = 14,
    WebSocketClose = 15,

    // The engine's known HTTP credentials (#1299), kept here for every renderer: IHttpCredentialStore's four calls.
    CredentialsFind = 16,
    CredentialsRemember = 17,
    CredentialsPreemptive = 18,
    CredentialsNonceCount = 19,

    // A certificate exception (#1300), on a control connection only: host and SHA-256 fingerprint, answered with Reply once
    // the transports accept it.
    AllowCertificate = 27,

    // Network process to host, on the host's file socket only (#1464): the control secret, the renderer's token and a local
    // path; the host answers with the opened file as a descriptor (SCM_RIGHTS), or none when it is not granted.
    OpenFile = 29,

    // localStorage and IndexedDB of every renderer (#1565), kept here and answered with Reply, whose first byte is a
    // StorageStatus: IStorageArea's calls by origin, IIndexedDbOrigin's and IIndexedDbDatabase's by origin and name, and a
    // transaction's operations by the id IndexedDbBegin answered (an IndexedDbOperation). StorageChanged has no reply: the
    // renderer's change of an origin's items (key, old and new value, the document's URL), which goes to every other renderer,
    // with id 0, for their storage events.
    StorageKeys = 30,
    StorageGet = 31,
    StorageSet = 32,
    StorageRemove = 33,
    StorageClear = 34,
    StorageUsage = 35,
    StorageChanged = 36,
    IndexedDbDatabases = 37,
    IndexedDbDelete = 38,
    IndexedDbInfo = 39,
    IndexedDbBegin = 40,
    IndexedDbOperation = 41,

    // Network process to renderer.
    ResponseHead = 20,
    BodyChunk = 21,
    BodyEnd = 22,
    Failed = 23,
    Reply = 24,
    WebSocketOpened = 25,
    WebSocketMessage = 26,
}

/// <summary>
/// The wire format between a renderer and the network process: binary messages on the stream, a 4-byte little-endian length,
/// then the kind (1 byte), the request id (4 bytes) and the payload. Several requests share one stream, told apart by their id;
/// response bodies travel as chunks of up to <see cref="ChunkSize"/> bytes, so a large download never waits for its last byte.
/// </summary>
internal static class NetworkWire
{
    /// <summary>The largest body chunk: 64 KiB.</summary>
    public const int ChunkSize = 64 * 1024;

    /// <summary>The kind byte of <see cref="NetException"/>'s kinds is the enum's value; this one marks a cancelled request.</summary>
    public const byte Cancelled = 255;

    public static byte[] Message(NetworkMessageKind kind, int id, Action<BinaryWriter>? payload = null)
    {
        using var buffer = new MemoryStream();
        using (var writer = new BinaryWriter(buffer, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(0);
            writer.Write((byte)kind);
            writer.Write(id);
            payload?.Invoke(writer);
        }

        var bytes = buffer.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 4);
        return bytes;
    }

    /// <summary>A body chunk without copying it through a writer.</summary>
    public static byte[] Chunk(int id, ReadOnlySpan<byte> data)
    {
        var bytes = new byte[9 + data.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, bytes.Length - 4);
        bytes[4] = (byte)NetworkMessageKind.BodyChunk;
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(5), id);
        data.CopyTo(bytes.AsSpan(9));
        return bytes;
    }

    /// <summary>The next message (its kind, id and payload), or null at the end of the stream.</summary>
    public static async ValueTask<(NetworkMessageKind Kind, int Id, ArraySegment<byte> Payload)?> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var message = await MessageFraming.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
        if (message is null)
        {
            return null;
        }

        if (message.Length < 5)
        {
            throw new InvalidDataException("A network message without kind and id.");
        }

        // The payload stays in the message's array: a body chunk is not copied again.
        return ((NetworkMessageKind)message[0], BinaryPrimitives.ReadInt32LittleEndian(message.AsSpan(1)), new ArraySegment<byte>(message, 5, message.Length - 5));
    }

    public static BinaryReader Reader(ArraySegment<byte> payload) =>
        new(new MemoryStream(payload.Array!, payload.Offset, payload.Count, writable: false), System.Text.Encoding.UTF8);

    public static void WriteUrl(this BinaryWriter writer, Url url) => writer.Write(url.Href);

    public static Url ReadUrl(this BinaryReader reader)
    {
        var href = reader.ReadString();
        return Url.TryParse(href, null, out var url) ? url! : throw new InvalidDataException($"Invalid URL \"{href}\".");
    }

    public static void WriteNullableString(this BinaryWriter writer, string? value)
    {
        writer.Write(value is not null);
        if (value is not null)
        {
            writer.Write(value);
        }
    }

    public static string? ReadNullableString(this BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    public static void WriteBytes(this BinaryWriter writer, ReadOnlySpan<byte> bytes)
    {
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }

    public static byte[] ReadBytes(this BinaryReader reader) => reader.ReadBytes(reader.ReadInt32());

    public static void WriteHeaders(this BinaryWriter writer, HeaderList headers)
    {
        writer.Write(headers.All.Count);
        foreach (var (name, value) in headers.All)
        {
            writer.Write(name);
            writer.Write(value);
        }
    }

    public static HeaderList ReadHeaders(this BinaryReader reader)
    {
        var headers = new HeaderList();
        for (var count = reader.ReadInt32(); count > 0; count--)
        {
            headers.Add(reader.ReadString(), reader.ReadString());
        }

        return headers;
    }

    public static void WriteRequest(this BinaryWriter writer, HttpRequest request)
    {
        writer.WriteUrl(request.Url);
        writer.Write(request.Method);
        writer.WriteHeaders(request.Headers);
        writer.WriteBytes(request.Body.Span);
        writer.Write(request.Timeout is not null);
        if (request.Timeout is { } timeout)
        {
            writer.Write(timeout.Ticks);
        }

        writer.Write((byte)request.Destination);
        writer.WriteProxy(request.Proxy);
        writer.Write((byte)request.Mode);
        writer.Write((byte)request.Credentials);
        writer.WriteNullableString(request.Origin);
        writer.WriteNullableString(request.Referrer);
        writer.WriteNullableString(request.TopLevelSite);
        writer.WriteNullableString(request.FrameSite);
    }

    private static void WriteProxy(this BinaryWriter writer, ProxyRoute? route)
    {
        writer.Write(route is not null);
        if (route is { } proxy)
        {
            writer.Write((byte)proxy.Scheme);
            writer.Write(proxy.Host);
            writer.Write(proxy.Port);
            writer.WriteNullableString(proxy.User);
            writer.WriteNullableString(proxy.Password);
            writer.Write(proxy.Bypass.Count);
            foreach (var pattern in proxy.Bypass)
            {
                writer.Write(pattern);
            }
        }
    }

    public static HttpRequest ReadRequest(this BinaryReader reader)
    {
        var url = reader.ReadUrl();
        var method = reader.ReadString();
        var headers = reader.ReadHeaders();
        var body = reader.ReadBytes();
        TimeSpan? timeout = reader.ReadBoolean() ? TimeSpan.FromTicks(reader.ReadInt64()) : null;
        var destination = (RequestDestination)reader.ReadByte();
        var proxy = reader.ReadProxy();
        var mode = (RequestMode)reader.ReadByte();
        var credentials = (RequestCredentials)reader.ReadByte();
        var origin = reader.ReadNullableString();
        var referrer = reader.ReadNullableString();
        var topLevelSite = reader.ReadNullableString();
        var frameSite = reader.ReadNullableString();
        return new HttpRequest(url, method, headers)
        {
            Body = body, Timeout = timeout, Destination = destination, Proxy = proxy, Mode = mode, Credentials = credentials,
            Origin = origin, Referrer = referrer, TopLevelSite = topLevelSite, FrameSite = frameSite,
        };
    }

    private static ProxyRoute? ReadProxy(this BinaryReader reader)
    {
        ProxyRoute? proxy = null;
        if (reader.ReadBoolean())
        {
            var scheme = (ProxyProtocol)reader.ReadByte();
            var host = reader.ReadString();
            var port = reader.ReadInt32();
            var user = reader.ReadNullableString();
            var password = reader.ReadNullableString();
            var bypass = new string[reader.ReadInt32()];
            for (var i = 0; i < bypass.Length; i++)
            {
                bypass[i] = reader.ReadString();
            }

            proxy = new ProxyRoute(scheme, host, port) { User = user, Password = password, Bypass = bypass };
        }

        return proxy;
    }

    public static void WriteWebSocketRequest(this BinaryWriter writer, WebSocketRequest request)
    {
        writer.WriteUrl(request.Url);
        writer.Write(request.Subprotocols.Count);
        foreach (var protocol in request.Subprotocols)
        {
            writer.Write(protocol);
        }

        writer.WriteHeaders(request.Headers);
        writer.WriteProxy(request.Proxy);
    }

    public static WebSocketRequest ReadWebSocketRequest(this BinaryReader reader)
    {
        var url = reader.ReadUrl();
        var protocols = new string[reader.ReadInt32()];
        for (var i = 0; i < protocols.Length; i++)
        {
            protocols[i] = reader.ReadString();
        }

        return new WebSocketRequest(url) { Subprotocols = protocols, Headers = reader.ReadHeaders(), Proxy = reader.ReadProxy() };
    }

    public static void WriteWebSocketMessage(this BinaryWriter writer, WebSocketMessage message)
    {
        writer.Write((byte)message.Type);
        writer.WriteBytes(message.Data.Span);
        writer.Write(message.CloseCode is not null);
        if (message.CloseCode is { } code)
        {
            writer.Write(code);
        }

        writer.Write(message.CloseReason);
    }

    public static WebSocketMessage ReadWebSocketMessage(this BinaryReader reader)
    {
        var type = (WebSocketMessageType)reader.ReadByte();
        var data = reader.ReadBytes();
        int? code = reader.ReadBoolean() ? reader.ReadInt32() : null;
        return new WebSocketMessage(type, data) { CloseCode = code, CloseReason = reader.ReadString() };
    }

    /// <summary>A response without its body (the head that travels before the body chunks, and the cache's responses).</summary>
    public static void WriteResponseHead(this BinaryWriter writer, HttpResponse response)
    {
        writer.WriteUrl(response.Url);
        writer.Write(response.Status);
        writer.Write(response.StatusText);
        writer.WriteHeaders(response.Headers);
        writer.Write((byte)response.Protocol);
        writer.Write(response.CertificateErrorAllowed);
    }

    /// <summary>The refused certificate of a failure (#1300), or a false byte for none.</summary>
    public static void WriteCertificateError(this BinaryWriter writer, CertificateError? certificate)
    {
        writer.Write(certificate is not null);
        if (certificate is not null)
        {
            writer.Write(certificate.Host);
            writer.Write((byte)certificate.Reason);
            writer.Write(certificate.Issuer);
            writer.Write(certificate.Subject);
            writer.Write(certificate.NotBefore.UtcTicks);
            writer.Write(certificate.NotAfter.UtcTicks);
            writer.Write(certificate.Sha256Fingerprint);
        }
    }

    public static CertificateError? ReadCertificateError(this BinaryReader reader) => reader.ReadBoolean()
        ? new CertificateError(reader.ReadString(), (CertificateErrorReason)reader.ReadByte(), reader.ReadString(), reader.ReadString(),
            new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero), new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero), reader.ReadString())
        : null;

    public static HttpResponse ReadResponseHead(this BinaryReader reader, Stream body) => new()
    {
        Url = reader.ReadUrl(),
        Status = reader.ReadInt32(),
        StatusText = reader.ReadString(),
        Headers = reader.ReadHeaders(),
        Protocol = (HttpProtocol)reader.ReadByte(),
        CertificateErrorAllowed = reader.ReadBoolean(),
        Body = body,
    };

    public static void WriteCachedResponse(this BinaryWriter writer, CachedResponse cached)
    {
        writer.WriteUrl(cached.Url);
        writer.Write(cached.Status);
        writer.Write(cached.StatusText);
        writer.WriteHeaders(cached.Headers);
        writer.WriteBytes(cached.Body);
        writer.Write(cached.IsFresh);
    }

    public static CachedResponse ReadCachedResponse(this BinaryReader reader) =>
        new(reader.ReadUrl(), reader.ReadInt32(), reader.ReadString(), reader.ReadHeaders(), reader.ReadBytes())
        {
            IsFresh = reader.ReadBoolean(),
        };

    public static void WriteCredential(this BinaryWriter writer, HttpCredential? credential)
    {
        writer.Write(credential is not null);
        if (credential is not null)
        {
            writer.Write(credential.UserName);
            writer.Write(credential.Password);
        }
    }

    public static HttpCredential? ReadCredential(this BinaryReader reader) =>
        reader.ReadBoolean() ? new HttpCredential(reader.ReadString(), reader.ReadString()) : null;

    public static void WriteCookieContext(this BinaryWriter writer, CookieContext context)
    {
        writer.Write(context.SiteForCookies is not null);
        if (context.SiteForCookies is { } site)
        {
            writer.WriteUrl(site);
        }

        writer.Write(context.IsTopLevelNavigation);
        writer.Write(context.FromScript);
    }

    public static CookieContext ReadCookieContext(this BinaryReader reader)
    {
        var site = reader.ReadBoolean() ? reader.ReadUrl() : null;
        return new CookieContext(site, reader.ReadBoolean()) { FromScript = reader.ReadBoolean() };
    }

    public static void WriteCookie(this BinaryWriter writer, Cookie cookie)
    {
        writer.Write(cookie.Name);
        writer.Write(cookie.Value);
        writer.Write(cookie.Domain);
        writer.Write(cookie.Path);
        writer.Write(cookie.HostOnly);
        writer.Write(cookie.Expires is not null);
        if (cookie.Expires is { } expires)
        {
            writer.Write(expires.UtcTicks);
        }

        writer.Write(cookie.Secure);
        writer.Write(cookie.HttpOnly);
        writer.Write((byte)cookie.SameSite);
        writer.Write(cookie.Created.UtcTicks);
    }

    public static Cookie ReadCookie(this BinaryReader reader) => new(reader.ReadString(), reader.ReadString(), reader.ReadString(), reader.ReadString())
    {
        HostOnly = reader.ReadBoolean(),
        Expires = reader.ReadBoolean() ? new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero) : null,
        Secure = reader.ReadBoolean(),
        HttpOnly = reader.ReadBoolean(),
        SameSite = (CookieSameSite)reader.ReadByte(),
        Created = new DateTimeOffset(reader.ReadInt64(), TimeSpan.Zero),
    };
}
