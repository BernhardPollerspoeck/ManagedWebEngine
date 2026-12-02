using System.Text.Json;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The import map of a document (HTML "import maps"): the <c>imports</c> and <c>scopes</c> of its
/// <c>&lt;script type=importmap&gt;</c> elements, merged in document order (a specifier keeps its first mapping), and the
/// module specifier resolution on top of it.
/// </summary>
internal sealed class ImportMap
{
    private readonly Dictionary<string, Url?> _imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Dictionary<string, Url?>> _scopes = new(StringComparer.Ordinal);

    /// <summary>Merges the JSON of an import map, whose URLs resolve against <paramref name="baseUrl"/>; the error text if it is not one.</summary>
    public string? Add(string json, Url baseUrl)
    {
        JsonElement root;
        try
        {
            using var document = JsonDocument.Parse(json);
            root = document.RootElement.Clone();
        }
        catch (JsonException exception)
        {
            return $"The import map is not valid JSON: {exception.Message}";
        }

        if (root.ValueKind != JsonValueKind.Object)
        {
            return "The import map is not a JSON object.";
        }

        if (root.TryGetProperty("imports", out var imports))
        {
            if (imports.ValueKind != JsonValueKind.Object)
            {
                return "The \"imports\" of the import map is not a JSON object.";
            }

            AddMappings(_imports, imports, baseUrl);
        }

        if (root.TryGetProperty("scopes", out var scopes))
        {
            if (scopes.ValueKind != JsonValueKind.Object)
            {
                return "The \"scopes\" of the import map is not a JSON object.";
            }

            foreach (var scope in scopes.EnumerateObject())
            {
                if (scope.Value.ValueKind != JsonValueKind.Object || !Url.TryParse(scope.Name, baseUrl, out var prefix))
                {
                    continue;
                }

                if (!_scopes.TryGetValue(prefix!.Href, out var mappings))
                {
                    mappings = new Dictionary<string, Url?>(StringComparer.Ordinal);
                    _scopes[prefix.Href] = mappings;
                }

                AddMappings(mappings, scope.Value, baseUrl);
            }
        }

        return null;
    }

    /// <summary>
    /// The URL a module specifier names, from a module or script at <paramref name="referrer"/> (HTML "resolve a module
    /// specifier"); null if it names none: a bare specifier without a mapping, or a mapping that is null or invalid.
    /// </summary>
    public Url? Resolve(string specifier, Url referrer)
    {
        var asUrl = UrlLike(specifier, referrer);
        var normalized = asUrl?.Href ?? specifier;
        foreach (var (prefix, mappings) in _scopes.OrderByDescending(scope => scope.Key, StringComparer.Ordinal))
        {
            var inScope = prefix == referrer.Href || (prefix.EndsWith('/') && referrer.Href.StartsWith(prefix, StringComparison.Ordinal));
            if (inScope && Match(mappings, normalized, asUrl) is { } scoped)
            {
                return scoped.Url;
            }
        }

        if (Match(_imports, normalized, asUrl) is { } top)
        {
            return top.Url;
        }

        return asUrl;
    }

    private static void AddMappings(Dictionary<string, Url?> target, JsonElement mappings, Url baseUrl)
    {
        foreach (var mapping in mappings.EnumerateObject())
        {
            if (mapping.Name.Length == 0)
            {
                continue;
            }

            var key = UrlLike(mapping.Name, baseUrl)?.Href ?? mapping.Name;
            if (target.ContainsKey(key))
            {
                continue;
            }

            // A value that is not a string or no URL blocks the specifier (it resolves to nothing).
            Url? address = null;
            if (mapping.Value.ValueKind == JsonValueKind.String && UrlLike(mapping.Value.GetString()!, baseUrl) is { } url
                && (!key.EndsWith('/') || url.Href.EndsWith('/')))
            {
                address = url;
            }

            target[key] = address;
        }
    }

    /// <summary>The match of the specifier in one mapping table, longest key first; Url is null for a blocked specifier.</summary>
    private static (Url? Url, bool Found)? Match(Dictionary<string, Url?> mappings, string normalized, Url? asUrl)
    {
        foreach (var (key, address) in mappings.OrderByDescending(mapping => mapping.Key, StringComparer.Ordinal))
        {
            if (key == normalized)
            {
                return (address, true);
            }

            if (key.EndsWith('/') && normalized.StartsWith(key, StringComparison.Ordinal)
                && (asUrl is null || asUrl.Scheme is "http" or "https" or "file"))
            {
                if (address is null || !Url.TryParse(normalized[key.Length..], address, out var url)
                    || !url!.Href.StartsWith(address.Href, StringComparison.Ordinal))
                {
                    return (null, true);
                }

                return (url, true);
            }
        }

        return null;
    }

    /// <summary>The specifier as a URL if it is one: an absolute URL, or a relative one starting with /, ./ or ../.</summary>
    private static Url? UrlLike(string specifier, Url baseUrl)
    {
        if (specifier.StartsWith('/') || specifier.StartsWith("./", StringComparison.Ordinal) || specifier.StartsWith("../", StringComparison.Ordinal))
        {
            return Url.TryParse(specifier, baseUrl, out var relative) ? relative : null;
        }

        return specifier.Contains(':', StringComparison.Ordinal) && Url.TryParse(specifier, null, out var absolute) ? absolute : null;
    }
}
