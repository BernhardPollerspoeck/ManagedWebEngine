using System.Globalization;
using ManagedWebEngine.Host;
using ManagedWebEngine.Media;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The bytes of a media resource for a backend (#1202): every read is a Range request through the page's resource loader,
/// so the page's proxy, cookies, cache and the element's CORS mode apply. A server that ignores Range (200 with the whole
/// body) is read once and served from memory (so such a resource is limited to what a byte array holds). The reads end with
/// the element's load (<paramref name="cancellationToken"/>). Thread-safe.
/// </summary>
internal sealed class MediaByteSource(ResourceLoader loader, Url url, CookieContext cookies, RequestPolicy? policy, string initiator,
    string? mimeType, CancellationToken cancellationToken) : IMediaByteSource
{
    private readonly Lock _lock = new();
    private long? _length;
    private byte[]? _whole;
    private readonly SemaphoreSlim _probe = new(1, 1);
    private volatile bool _rangesKnown;
    private volatile bool _opaque;

    public string? MimeType { get; private set; } = mimeType;

    public long? Length { get { lock (_lock) { return _length; } } }

    /// <summary>
    /// Whether an answer was cross-origin without CORS (opaque): the resource is not CORS-same-origin, so a
    /// MediaElementAudioSourceNode of the element outputs silence (Web Audio 1.21, #1511).
    /// </summary>
    public bool Opaque => _opaque;

    public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellation)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, cancellationToken);
        // Until the first answer shows whether the server honours Range, reads go one at a time: a server that ignores it
        // sends the whole resource once, not once per parallel read.
        var probing = !_rangesKnown;
        if (probing)
        {
            await _probe.WaitAsync(linked.Token);
        }

        try
        {
            if (Whole() is { } whole)
            {
                return CopyFrom(whole, offset, buffer);
            }

            lock (_lock)
            {
                if (_length is { } known && offset >= known)
                {
                    return 0;
                }
            }

            var range = string.Create(CultureInfo.InvariantCulture, $"bytes={offset}-{offset + buffer.Length - 1}");
            LoadedResource resource;
            try
            {
                resource = await loader.LoadAsync(url, RequestDestination.Other, cookies, linked.Token,
                    new DocumentRequest("GET", [], null) { Headers = [new("Range", range)] }, policy,
                    type: NetworkResourceType.Other, initiator: initiator);
            }
            catch (NetException exception)
            {
                throw new IOException(exception.Message, exception);
            }

            MimeType ??= resource.MimeType;
            if (resource.Tainting == ResponseTainting.Opaque)
            {
                _opaque = true;
            }

            switch (resource.Status)
            {
                case 206:
                    var total = TotalOf(resource.Headers.Get("Content-Range"));
                    lock (_lock)
                    {
                        _length = total ?? _length;
                    }

                    _rangesKnown = true;
                    var count = Math.Min(buffer.Length, resource.Body.Length);
                    resource.Body.AsMemory(0, count).CopyTo(buffer);
                    return count;
                case 416:
                    return 0;
                case 200:
                    // The server ignored Range (or a cached full response answered): the whole body, kept for every later read.
                    lock (_lock)
                    {
                        _whole = resource.Body;
                        _length = resource.Body.Length;
                    }

                    _rangesKnown = true;
                    return CopyFrom(resource.Body, offset, buffer);
                default:
                    throw new IOException($"The media resource {url.Href} answered {resource.Status}.");
            }
        }
        finally
        {
            if (probing)
            {
                _probe.Release();
            }
        }
    }

    private byte[]? Whole()
    {
        lock (_lock)
        {
            return _whole;
        }
    }

    private static int CopyFrom(byte[] whole, long offset, Memory<byte> buffer)
    {
        if (offset >= whole.Length)
        {
            return 0;
        }

        var length = (int)Math.Min(buffer.Length, whole.Length - offset);
        whole.AsMemory((int)offset, length).CopyTo(buffer);
        return length;
    }

    // "bytes 0-99/1234": the total after the slash; null for "*" or a header that does not parse.
    private static long? TotalOf(string? contentRange)
    {
        var slash = contentRange?.LastIndexOf('/') ?? -1;
        return slash >= 0 && long.TryParse(contentRange.AsSpan(slash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var total)
            ? total
            : null;
    }
}
