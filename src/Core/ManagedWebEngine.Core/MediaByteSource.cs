using System.Globalization;
using ManagedWebEngine.Host;
using ManagedWebEngine.Media;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The bytes of a media resource for a backend (#1202): every read is a Range request through the page's resource loader,
/// so the page's proxy, cookies, cache and the element's CORS mode apply. A server that ignores Range (200 with the whole
/// body) is read once and served from memory. Thread-safe.
/// </summary>
internal sealed class MediaByteSource(ResourceLoader loader, Url url, CookieContext cookies, RequestPolicy? policy, string initiator,
    string? mimeType, CancellationToken cancellationToken) : IMediaByteSource
{
    private readonly Lock _lock = new();
    private long? _length;
    private byte[]? _whole;

    public string? MimeType { get; private set; } = mimeType;

    public long? Length { get { lock (_lock) { return _length; } } }

    public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellation)
    {
        if (buffer.Length == 0)
        {
            return 0;
        }

        byte[]? whole;
        lock (_lock)
        {
            whole = _whole;
            if (_length is { } known && offset >= known)
            {
                return 0;
            }
        }

        if (whole is null)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, cancellationToken);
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
            switch (resource.Status)
            {
                case 206:
                    var total = TotalOf(resource.Headers.Get("Content-Range"));
                    lock (_lock)
                    {
                        _length = total ?? _length;
                    }

                    var count = Math.Min(buffer.Length, resource.Body.Length);
                    resource.Body.AsMemory(0, count).CopyTo(buffer);
                    return count;
                case 416:
                    return 0;
                case 200:
                    lock (_lock)
                    {
                        _whole = resource.Body;
                        _length = resource.Body.Length;
                    }

                    whole = resource.Body;
                    break;
                default:
                    throw new IOException($"The media resource {url.Href} answered {resource.Status}.");
            }
        }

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
