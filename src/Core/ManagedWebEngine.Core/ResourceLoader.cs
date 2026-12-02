using System.Text;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>A loaded resource: the URL after redirects, the HTTP status (200 for file: and data:), its MIME type and charset, the bytes.</summary>
internal sealed record LoadedResource(Url Url, int Status, string? MimeType, string? Charset, byte[] Body);

/// <summary>
/// The resource loader (design section 4.8): http and https through <see cref="IHttpTransport"/> with up to 20 redirects,
/// file: from the file system, data: decoded here, about:blank. Failures throw <see cref="NetException"/>.
/// Every http hop sends the cookies of <see cref="ICookieStore"/> and stores the response's Set-Cookie headers.
/// </summary>
internal sealed class ResourceLoader(IHttpTransport http, ICookieStore cookies)
{
    private const int MaxRedirects = 20;

    /// <param name="cookieContext">The SameSite context: a top-level navigation or a subresource of a document.</param>
    public async Task<LoadedResource> LoadAsync(Url url, RequestDestination destination, CookieContext cookieContext,
        CancellationToken cancellationToken)
    {
        switch (url.Scheme)
        {
            case "http":
            case "https":
                return await LoadHttpAsync(url, destination, cookieContext, cancellationToken);
            case "file":
                return await LoadFileAsync(url, cancellationToken);
            case "data":
                return LoadData(url);
            case "about" when url.Path == "blank":
                return new LoadedResource(url, 200, "text/html", "utf-8", []);
            default:
                throw new NetException(NetErrorKind.UnsupportedScheme, $"The scheme \"{url.Scheme}\" is not supported.");
        }
    }

    private async Task<LoadedResource> LoadHttpAsync(Url url, RequestDestination destination, CookieContext cookieContext,
        CancellationToken cancellationToken)
    {
        for (var redirects = 0; ; redirects++)
        {
            var headers = new HeaderList();
            var requestCookies = cookies.GetCookies(url, cookieContext);
            if (requestCookies.Count > 0)
            {
                headers.Add("Cookie", string.Join("; ", requestCookies.Select(c => c.Name.Length == 0 ? c.Value : c.Name + "=" + c.Value)));
            }

            var request = new HttpRequest(url, "GET", headers) { Destination = destination };
            await using var response = await http.SendAsync(request, cancellationToken);
            cookies.SetCookies(url, response.Headers, cookieContext);
            var location = response.Headers.Get("Location");
            if (response.Status is 301 or 302 or 303 or 307 or 308 && location is not null)
            {
                if (redirects == MaxRedirects)
                {
                    throw new NetException(NetErrorKind.Protocol, $"More than {MaxRedirects} redirects.");
                }

                if (!Url.TryParse(location, url, out var next))
                {
                    throw new NetException(NetErrorKind.Protocol, $"Invalid redirect location \"{location}\".");
                }

                url = next!;
                continue;
            }

            using var buffer = new MemoryStream();
            await response.Body.CopyToAsync(buffer, cancellationToken);
            var (mimeType, charset) = ParseContentType(response.Headers.Get("Content-Type"));
            return new LoadedResource(url, response.Status, mimeType, charset, buffer.ToArray());
        }
    }

    private static async Task<LoadedResource> LoadFileAsync(Url url, CancellationToken cancellationToken)
    {
        var path = new Uri(url.Href).LocalPath;
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new NetException(NetErrorKind.Other, $"The file \"{path}\" cannot be read: {exception.Message}", exception);
        }

        return new LoadedResource(url, 200, MimeTypeOfFile(path), null, bytes);
    }

    private static LoadedResource LoadData(Url url)
    {
        // data:[<mediatype>][;base64],<data>
        var href = url.Href;
        var comma = href.IndexOf(',');
        if (comma < 0)
        {
            throw new NetException(NetErrorKind.Other, "A data: URL without a comma.");
        }

        var header = href[5..comma];
        var isBase64 = header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        if (isBase64)
        {
            header = header[..^7];
        }

        var payload = Uri.UnescapeDataString(href[(comma + 1)..]);
        byte[] bytes;
        try
        {
            bytes = isBase64 ? Convert.FromBase64String(payload) : Encoding.UTF8.GetBytes(payload);
        }
        catch (FormatException exception)
        {
            throw new NetException(NetErrorKind.Other, "A data: URL with invalid base64.", exception);
        }

        var (mimeType, charset) = ParseContentType(header.Length == 0 ? "text/plain;charset=US-ASCII" : header);
        return new LoadedResource(url, 200, mimeType, charset, bytes);
    }

    /// <summary>"text/html; charset=utf-8" → ("text/html", "utf-8"); null parts if absent.</summary>
    internal static (string? MimeType, string? Charset) ParseContentType(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return (null, null);
        }

        var parts = value.Split(';');
        var mimeType = parts[0].Trim().ToLowerInvariant();
        string? charset = null;
        foreach (var part in parts.Skip(1))
        {
            var pair = part.Split('=', 2);
            if (pair.Length == 2 && pair[0].Trim().Equals("charset", StringComparison.OrdinalIgnoreCase))
            {
                charset = pair[1].Trim().Trim('"');
            }
        }

        return (mimeType.Length == 0 ? null : mimeType, charset);
    }

    private static string? MimeTypeOfFile(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html",
        ".xhtml" => "application/xhtml+xml",
        ".css" => "text/css",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        ".svg" => "image/svg+xml",
        ".txt" => "text/plain",
        _ => null,
    };
}
