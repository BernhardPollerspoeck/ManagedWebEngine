using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security;

/// <summary>How a policy came to the document: a response header or a <c>&lt;meta http-equiv&gt;</c> element.</summary>
public enum CspSource : byte { Header, Meta }

/// <summary>The kinds of request a document's policies check (CSP 3, "effective directive" of a request).</summary>
public enum CspFetch : byte
{
    /// <summary>An external classic or module script, a module import (script-src-elem).</summary>
    Script,

    /// <summary>A linked or imported style sheet (style-src-elem).</summary>
    Style,

    Image,
    Font,

    /// <summary>fetch, XMLHttpRequest, WebSocket (connect-src).</summary>
    Connect,

    Media,

    /// <summary>The document of an iframe (frame-src).</summary>
    Frame,

    /// <summary>A dedicated worker's script (worker-src).</summary>
    Worker,

    /// <summary>The data of an object or embed element (object-src).</summary>
    Object,
}

/// <summary>The kinds of inline content a document's policies check.</summary>
public enum CspInline : byte
{
    /// <summary>The text of a script element without src (script-src-elem).</summary>
    Script,

    /// <summary>An inline event handler attribute (script-src-attr).</summary>
    ScriptAttribute,

    /// <summary>The text of a style element (style-src-elem).</summary>
    Style,

    /// <summary>A style attribute (style-src-attr).</summary>
    StyleAttribute,
}

/// <summary>
/// The outcome of a check against a document's policies: <see cref="Blocked"/> if an enforced policy refuses it, and one console
/// message per violated policy, worded as Chrome words them (report-only ones start with "[Report Only] ").
/// </summary>
public sealed record CspResult(bool Blocked, IReadOnlyList<string> Messages)
{
    public static CspResult Allowed { get; } = new(false, []);
}

/// <summary>One directive of a policy: its name in lower case and its values as written.</summary>
public sealed record CspDirective(string Name, IReadOnlyList<string> Values)
{
    /// <summary>The directive as the console quotes it: "script-src 'self' https://a.test".</summary>
    public string Text => Values.Count == 0 ? Name : Name + " " + string.Join(' ', Values);
}

/// <summary>
/// One Content Security Policy (CSP Level 3): its directives, whether it is enforced or report-only, and how it was delivered.
/// </summary>
public sealed class CspPolicy
{
    private static readonly HashSet<string> KnownDirectives = new(StringComparer.Ordinal)
    {
        "default-src", "script-src", "script-src-elem", "script-src-attr", "style-src", "style-src-elem", "style-src-attr",
        "img-src", "font-src", "connect-src", "media-src", "frame-src", "child-src", "worker-src", "object-src", "manifest-src",
        "base-uri", "form-action", "frame-ancestors", "upgrade-insecure-requests", "report-uri", "report-to", "sandbox",
        "trusted-types", "require-trusted-types-for", "block-all-mixed-content", "navigate-to", "prefetch-src", "fenced-frame-src",
        "webrtc", "script-src-v2",
    };

    // Directives a <meta> policy may not hold (CSP 3, section 3.3).
    private static readonly string[] HeaderOnlyDirectives = ["frame-ancestors", "report-uri", "sandbox"];

    private CspPolicy(IReadOnlyDictionary<string, CspDirective> directives, bool reportOnly, CspSource source, string text)
    {
        Directives = directives;
        ReportOnly = reportOnly;
        Source = source;
        Text = text;
    }

    /// <summary>The directives by name; a name that appears twice keeps its first directive.</summary>
    public IReadOnlyDictionary<string, CspDirective> Directives { get; }

    /// <summary>True for a Content-Security-Policy-Report-Only policy: violations are only logged.</summary>
    public bool ReportOnly { get; }

    public CspSource Source { get; }

    /// <summary>The serialized policy as delivered.</summary>
    public string Text { get; }

    /// <summary>
    /// The policies of a <c>Content-Security-Policy</c> (or, <paramref name="reportOnly"/>, <c>...-Report-Only</c>) header value:
    /// one per comma-separated part; parts without a directive are dropped. <paramref name="warnings"/> gets the console
    /// warnings Chrome gives (unknown and duplicate directives).
    /// </summary>
    public static IReadOnlyList<CspPolicy> ParseHeader(string value, bool reportOnly, ICollection<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(value);
        var policies = new List<CspPolicy>();
        foreach (var part in value.Split(','))
        {
            if (Parse(part, reportOnly, CspSource.Header, warnings) is { } policy)
            {
                policies.Add(policy);
            }
        }

        return policies;
    }

    /// <summary>
    /// The policy of a <c>&lt;meta http-equiv="Content-Security-Policy" content&gt;</c>: one policy (commas are not split),
    /// enforced, without frame-ancestors, report-uri and sandbox, which a meta element cannot deliver (Chrome's console
    /// warning for each goes to <paramref name="warnings"/>). Null if it holds no directive.
    /// </summary>
    public static CspPolicy? ParseMeta(string content, ICollection<string>? warnings = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var policy = Parse(content, false, CspSource.Meta, warnings);
        if (policy is null)
        {
            return null;
        }

        var directives = new Dictionary<string, CspDirective>(policy.Directives, StringComparer.Ordinal);
        foreach (var name in HeaderOnlyDirectives)
        {
            if (directives.Remove(name))
            {
                warnings?.Add($"The Content Security Policy directive '{name}' is ignored when delivered via a <meta> element.");
            }
        }

        return directives.Count == 0 ? null : new CspPolicy(directives, false, CspSource.Meta, policy.Text);
    }

    // CSP 3, "parse a serialized CSP".
    private static CspPolicy? Parse(string text, bool reportOnly, CspSource source, ICollection<string>? warnings)
    {
        var directives = new Dictionary<string, CspDirective>(StringComparer.Ordinal);
        foreach (var token in text.Split(';'))
        {
            var parts = token.Split(AsciiWhitespace, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0)
            {
                continue;
            }

            var name = parts[0].ToLowerInvariant();
            if (!KnownDirectives.Contains(name))
            {
                warnings?.Add($"Unrecognized Content-Security-Policy directive '{name}'.");
                continue;
            }

            if (!directives.TryAdd(name, new CspDirective(name, parts[1..])))
            {
                warnings?.Add($"Ignoring duplicate Content-Security-Policy directive '{name}'.");
            }
        }

        if (reportOnly && directives.ContainsKey("upgrade-insecure-requests"))
        {
            warnings?.Add("The Content Security Policy directive 'upgrade-insecure-requests' is ignored when delivered in a report-only policy.");
        }

        return directives.Count == 0 ? null : new CspPolicy(directives, reportOnly, source, text.Trim(AsciiWhitespace));
    }

    internal static readonly char[] AsciiWhitespace = [' ', '\t', '\n', '\f', '\r'];

    /// <summary>The first of <paramref name="names"/> the policy has (CSP 3, "get the effective directive" with its fallback list).</summary>
    internal CspDirective? First(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            if (Directives.TryGetValue(name, out var directive))
            {
                return directive;
            }
        }

        return null;
    }
}

/// <summary>
/// The policies of a document (its policy container's CSP list) and the checks of CSP Level 3 against them: fetches by their
/// effective directive with its fallbacks, inline scripts, event handlers, styles and style attributes (nonces, hashes,
/// 'unsafe-inline', 'unsafe-hashes', 'strict-dynamic'), eval ('unsafe-eval'), base-uri, form-action and frame-ancestors, and
/// upgrade-insecure-requests. A check passes only if every policy allows it; a report-only policy never blocks.
/// </summary>
public sealed class CspList
{
    public static CspList Empty { get; } = new([]);

    public CspList(IReadOnlyList<CspPolicy> policies)
    {
        ArgumentNullException.ThrowIfNull(policies);
        Policies = policies;
    }

    public IReadOnlyList<CspPolicy> Policies { get; }

    /// <summary>A list with <paramref name="more"/> policies after these.</summary>
    public CspList With(IEnumerable<CspPolicy> more) => new([.. Policies, .. more]);

    /// <summary>True if an enforced policy has upgrade-insecure-requests.</summary>
    public bool UpgradesInsecureRequests =>
        Policies.Any(policy => !policy.ReportOnly && policy.Directives.ContainsKey("upgrade-insecure-requests"));

    /// <summary>
    /// <paramref name="url"/> with http: turned into https: (and port 80 into the default) when an enforced policy has
    /// upgrade-insecure-requests; else <paramref name="url"/> itself.
    /// </summary>
    public Url Upgrade(Url url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!UpgradesInsecureRequests || url.Scheme is not ("http" or "ws"))
        {
            return url;
        }

        var scheme = url.Scheme == "http" ? "https" : "wss";
        var rest = url.Href[(url.Scheme.Length + 1)..];
        if (url.Port == 80)
        {
            rest = rest.Replace($"{url.Host}:80", url.Host, StringComparison.Ordinal);
        }

        return Url.TryParse(scheme + ":" + rest, null, out var upgraded) ? upgraded! : url;
    }

    private static string[] FallbackOf(CspFetch fetch) => fetch switch
    {
        CspFetch.Script => ["script-src-elem", "script-src", "default-src"],
        CspFetch.Style => ["style-src-elem", "style-src", "default-src"],
        CspFetch.Image => ["img-src", "default-src"],
        CspFetch.Font => ["font-src", "default-src"],
        CspFetch.Connect => ["connect-src", "default-src"],
        CspFetch.Media => ["media-src", "default-src"],
        CspFetch.Frame => ["frame-src", "child-src", "default-src"],
        CspFetch.Worker => ["worker-src", "child-src", "script-src", "default-src"],
        _ => ["object-src", "default-src"],
    };

    private static string[] FallbackOf(CspInline inline) => inline switch
    {
        CspInline.Script => ["script-src-elem", "script-src", "default-src"],
        CspInline.ScriptAttribute => ["script-src-attr", "script-src", "default-src"],
        CspInline.Style => ["style-src-elem", "style-src", "default-src"],
        _ => ["style-src-attr", "style-src", "default-src"],
    };

    /// <summary>
    /// A request for <paramref name="url"/> from a document at <paramref name="self"/>. <paramref name="nonce"/> is the nonce
    /// attribute of the element that asks (a script element or a linked style sheet); <paramref name="parserInserted"/> is false for a script
    /// a script inserted (only then 'strict-dynamic' lets it load); <paramref name="redirected"/> is true after a redirect
    /// (paths of source expressions are no longer compared).
    /// </summary>
    public CspResult CheckFetch(CspFetch fetch, Url url, Origin self, string? nonce = null, bool parserInserted = true,
        bool redirected = false)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(self);
        return Check(policy =>
        {
            var names = FallbackOf(fetch);
            if (policy.First(names) is not { } directive)
            {
                return null;
            }

            var values = directive.Values;
            // CSP 3, "does nonce match source list": a request with nonce metadata (a script or a linked style sheet) matches.
            if (!string.IsNullOrEmpty(nonce) && HasNonce(values, nonce))
            {
                return null;
            }

            var script = fetch is CspFetch.Script or CspFetch.Worker
                && directive.Name is "script-src" or "script-src-elem" or "default-src";

            if (script && fetch == CspFetch.Script && Has(values, "'strict-dynamic'"))
            {
                // 'strict-dynamic': host and scheme sources and 'self' no longer count; a script that a trusted script
                // inserted may load, a parser-inserted one needs a nonce.
                return parserInserted ? Refusal(policy, directive, names, LoadMessage(fetch, url)) : null;
            }

            return MatchesAny(values, url, self, redirected) ? null : Refusal(policy, directive, names, LoadMessage(fetch, url));
        });
    }

    /// <summary>
    /// Inline content: the <paramref name="text"/> of a script or style element (with its <paramref name="nonce"/>
    /// attribute), an event handler attribute's source or a style attribute's value.
    /// </summary>
    public CspResult CheckInline(CspInline inline, string text, string? nonce = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        return Check(policy =>
        {
            var names = FallbackOf(inline);
            if (policy.First(names) is not { } directive)
            {
                return null;
            }

            return AllowsInline(directive.Values, inline, text, nonce) ? null : InlineRefusal(policy, directive, names, inline);
        });
    }

    /// <summary>eval, new Function, setTimeout with a string: allowed by 'unsafe-eval' in script-src (or default-src).</summary>
    public CspResult CheckEval() => Check(policy =>
        policy.First(["script-src", "default-src"]) is { } directive && !Has(directive.Values, "'unsafe-eval'")
            ? Prefix(policy) + "Refused to evaluate a string as JavaScript because 'unsafe-eval' is not an allowed source of script in "
                + $"the following Content Security Policy directive: \"{directive.Text}\"."
            : null);

    /// <summary>
    /// The compilation of a WebAssembly module (#1253): allowed by 'wasm-unsafe-eval' or 'unsafe-eval' in script-src (or
    /// default-src), as in Chrome.
    /// </summary>
    public CspResult CheckWasmEval() => Check(policy =>
        policy.First(["script-src", "default-src"]) is { } directive && !Has(directive.Values, "'unsafe-eval'")
            && !Has(directive.Values, "'wasm-unsafe-eval'")
            ? Prefix(policy) + "Refused to compile or instantiate WebAssembly module because neither 'wasm-unsafe-eval' nor 'unsafe-eval' "
                + $"is an allowed source of script in the following Content Security Policy directive: \"{directive.Text}\"."
            : null);

    /// <summary>A base element's URL (base-uri, without fallback).</summary>
    public CspResult CheckBaseUri(Url url, Origin self) => CheckNoFallback("base-uri", url, self,
        $"Refused to set the document's base URI to '{url.Href}'");

    /// <summary>The action URL of a form submission (form-action, without fallback).</summary>
    public CspResult CheckFormAction(Url url, Origin self) => CheckNoFallback("form-action", url, self,
        $"Refused to send form data to '{url.Href}'");

    /// <summary>
    /// Whether the document at <paramref name="url"/> with these policies may be shown in a frame whose ancestors (the
    /// documents around it, nearest first) have <paramref name="ancestors"/> as origins (frame-ancestors, header policies only).
    /// </summary>
    public CspResult CheckFrameAncestors(Url url, IEnumerable<Origin> ancestors)
    {
        ArgumentNullException.ThrowIfNull(url);
        var origins = ancestors.ToList();
        return Check(policy =>
        {
            if (!policy.Directives.TryGetValue("frame-ancestors", out var directive))
            {
                return null;
            }

            foreach (var ancestor in origins)
            {
                if (ancestor.IsOpaque || !Url.TryParse(ancestor.Serialize() + "/", null, out var ancestorUrl)
                    || !MatchesAny(directive.Values, ancestorUrl!, url.Origin, redirected: true))
                {
                    return Prefix(policy) + $"Refused to frame '{url.Href}' because an ancestor violates the following Content "
                        + $"Security Policy directive: \"{directive.Text}\".";
                }
            }

            return null;
        });
    }

    private CspResult CheckNoFallback(string name, Url url, Origin self, string refusal)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(self);
        return Check(policy =>
            policy.Directives.TryGetValue(name, out var directive) && !MatchesAny(directive.Values, url, self, redirected: false)
                ? Prefix(policy) + $"{refusal} because it violates the following Content Security Policy directive: \"{directive.Text}\"."
                : null);
    }

    private CspResult Check(Func<CspPolicy, string?> violation)
    {
        List<string>? messages = null;
        var blocked = false;
        foreach (var policy in Policies)
        {
            if (violation(policy) is { } message)
            {
                (messages ??= []).Add(message);
                blocked |= !policy.ReportOnly;
            }
        }

        return messages is null ? CspResult.Allowed : new CspResult(blocked, messages);
    }

    private static string Prefix(CspPolicy policy) => policy.ReportOnly ? "[Report Only] " : string.Empty;

    private static string Refusal(CspPolicy policy, CspDirective directive, string[] names, string what)
    {
        var message = $"{Prefix(policy)}{what} because it violates the following Content Security Policy directive: \"{directive.Text}\".";
        if (directive.Name != names[0])
        {
            message += $" Note that '{names[0]}' was not explicitly set, so '{directive.Name}' is used as a fallback.";
        }

        return message;
    }

    private static string LoadMessage(CspFetch fetch, Url url) => fetch switch
    {
        CspFetch.Script => $"Refused to load the script '{url.Href}'",
        CspFetch.Style => $"Refused to load the stylesheet '{url.Href}'",
        CspFetch.Image => $"Refused to load the image '{url.Href}'",
        CspFetch.Font => $"Refused to load the font '{url.Href}'",
        CspFetch.Connect => $"Refused to connect to '{url.Href}'",
        CspFetch.Media => $"Refused to load media from '{url.Href}'",
        CspFetch.Frame => $"Refused to frame '{url.Href}'",
        CspFetch.Worker => $"Refused to create a worker from '{url.Href}'",
        _ => $"Refused to load plugin data from '{url.Href}'",
    };

    private static string InlineMessage(CspInline inline) => inline switch
    {
        CspInline.Script => "Refused to execute inline script",
        CspInline.ScriptAttribute => "Refused to execute inline event handler",
        _ => "Refused to apply inline style",
    };

    // The note Chrome adds to every inline refusal (and, for attributes, about 'unsafe-hashes').
    private static string InlineNote(CspInline inline) =>
        " Either the 'unsafe-inline' keyword, a hash ('sha256-...'), or a nonce ('nonce-...') is required to enable inline execution."
        + (inline is CspInline.ScriptAttribute or CspInline.StyleAttribute
            ? " Note that hashes do not apply to event handlers, style attributes and javascript: navigations unless the 'unsafe-hashes' keyword is present."
            : string.Empty);

    private static string InlineRefusal(CspPolicy policy, CspDirective directive, string[] names, CspInline inline)
    {
        var message = $"{Prefix(policy)}{InlineMessage(inline)} because it violates the following Content Security Policy directive: "
            + $"\"{directive.Text}\"." + InlineNote(inline);
        if (directive.Name != names[0])
        {
            message += $" Note also that '{names[0]}' was not explicitly set, so '{directive.Name}' is used as a fallback.";
        }

        return message;
    }

    // CSP 3, "does a source list allow all inline behavior" and the nonce and hash checks of "should element's inline type
    // behavior be blocked". Nonces apply to elements only, hashes to attributes only with 'unsafe-hashes'.
    private static bool AllowsInline(IReadOnlyList<string> values, CspInline inline, string text, string? nonce)
    {
        var attribute = inline is CspInline.ScriptAttribute or CspInline.StyleAttribute;
        var script = inline is CspInline.Script or CspInline.ScriptAttribute;
        var hasNonceOrHash = values.Any(value => IsNonce(value) || IsHash(value, out _, out _));
        var strictDynamic = script && Has(values, "'strict-dynamic'");
        if (Has(values, "'unsafe-inline'") && !hasNonceOrHash && !strictDynamic)
        {
            return true;
        }

        if (!attribute && !string.IsNullOrEmpty(nonce) && HasNonce(values, nonce))
        {
            return true;
        }

        if (attribute && !Has(values, "'unsafe-hashes'"))
        {
            return false;
        }

        foreach (var value in values)
        {
            if (IsHash(value, out var algorithm, out var expected) && Hash(algorithm, text) == expected)
            {
                return true;
            }
        }

        return false;
    }

    // CSP 3 hash sources: 'sha256-', 'sha384-' and 'sha512-' with the base64 (or base64url) digest of the UTF-8 text.
    private static bool IsHash(string value, out string algorithm, out string digest)
    {
        algorithm = digest = string.Empty;
        if (value.Length < 10 || value[0] != '\'' || value[^1] != '\'')
        {
            return false;
        }

        var inner = value[1..^1];
        var dash = inner.IndexOf('-');
        if (dash < 0)
        {
            return false;
        }

        algorithm = inner[..dash].ToLowerInvariant();
        digest = inner[(dash + 1)..].Replace('-', '+').Replace('_', '/').TrimEnd('=');
        return algorithm is "sha256" or "sha384" or "sha512";
    }

    private static string Hash(string algorithm, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = algorithm switch
        {
            "sha256" => SHA256.HashData(bytes),
            "sha384" => SHA384.HashData(bytes),
            _ => SHA512.HashData(bytes),
        };
        return Convert.ToBase64String(hash).TrimEnd('=');
    }

    private static bool IsNonce(string value) =>
        value.Length > 8 && value.StartsWith("'nonce-", StringComparison.OrdinalIgnoreCase) && value[^1] == '\'';

    private static bool HasNonce(IReadOnlyList<string> values, string nonce) =>
        values.Any(value => IsNonce(value) && string.Equals(value[7..^1], nonce, StringComparison.Ordinal));

    private static bool Has(IReadOnlyList<string> values, string keyword) =>
        values.Any(value => string.Equals(value, keyword, StringComparison.OrdinalIgnoreCase));

    private static bool MatchesAny(IReadOnlyList<string> values, Url url, Origin self, bool redirected) =>
        values.Any(value => CspSourceExpression.Matches(value, url, self, redirected));
}

/// <summary>CSP 3, "does url match expression in origin with redirect count": 'self', '*', scheme sources and host sources.</summary>
internal static class CspSourceExpression
{
    private static readonly string[] NetworkSchemes = ["ftp", "http", "https", "ws", "wss"];

    public static bool Matches(string expression, Url url, Origin self, bool redirected)
    {
        if (expression == "*")
        {
            // '*' matches every network scheme and the scheme of the document itself, never data:, blob: or filesystem: else.
            return NetworkSchemes.Contains(url.Scheme) || (!self.IsOpaque && url.Scheme == self.Scheme);
        }

        if (expression.Equals("'self'", StringComparison.OrdinalIgnoreCase))
        {
            return MatchesSelf(url, self);
        }

        if (expression.StartsWith('\''))
        {
            // Keywords, nonces and hashes match no URL.
            return false;
        }

        if (expression.Length > 1 && expression[^1] == ':' && IsScheme(expression[..^1]))
        {
            return SchemeMatches(expression[..^1].ToLowerInvariant(), url.Scheme);
        }

        return MatchesHostSource(expression, url, self, redirected);
    }

    private static bool MatchesSelf(Url url, Origin self)
    {
        if (self.IsOpaque)
        {
            return false;
        }

        var target = url.Origin;
        if (target.IsSameOrigin(self))
        {
            return true;
        }

        // A secure upgrade of the document's own host and port counts as 'self' (http to https, wss; https to wss).
        return !target.IsOpaque && target.Host == self.Host
            && (self.Scheme, target.Scheme) is ("http", "https") or ("http", "wss") or ("http", "ws") or ("https", "wss")
            && (PortOf(target.Port, target.Scheme) == PortOf(self.Port, self.Scheme)
                || (target.Port is null && self.Port is null));
    }

    // CSP 3, "scheme-part match".
    private static bool SchemeMatches(string expression, string scheme) => expression == scheme
        || (expression == "http" && scheme == "https")
        || (expression == "ws" && scheme is "wss" or "http" or "https")
        || (expression == "wss" && scheme == "https");

    private static bool MatchesHostSource(string expression, Url url, Origin self, bool redirected)
    {
        var rest = expression;
        string? scheme = null;
        var schemeEnd = rest.IndexOf("://", StringComparison.Ordinal);
        if (schemeEnd > 0)
        {
            scheme = rest[..schemeEnd].ToLowerInvariant();
            rest = rest[(schemeEnd + 3)..];
        }

        if (url.Host.Length == 0)
        {
            return false;
        }

        if (scheme is not null ? !SchemeMatches(scheme, url.Scheme) : self.IsOpaque ? !NetworkSchemes.Contains(url.Scheme)
                : !SchemeMatches(self.Scheme, url.Scheme))
        {
            return false;
        }

        var pathStart = rest.IndexOf('/');
        var path = pathStart >= 0 ? rest[pathStart..] : string.Empty;
        var hostAndPort = pathStart >= 0 ? rest[..pathStart] : rest;
        string? port = null;
        var colon = hostAndPort.LastIndexOf(':');
        if (colon >= 0 && !hostAndPort.EndsWith(']'))
        {
            port = hostAndPort[(colon + 1)..];
            hostAndPort = hostAndPort[..colon];
        }

        if (!HostMatches(hostAndPort.ToLowerInvariant(), url.Host.ToLowerInvariant()) || !PortMatches(port, url))
        {
            return false;
        }

        if (redirected || path.Length == 0)
        {
            return true;
        }

        var urlPath = Uri.UnescapeDataString(url.Path.Length == 0 ? "/" : url.Path);
        var expected = Uri.UnescapeDataString(path);
        return expected.EndsWith('/') ? urlPath.StartsWith(expected, StringComparison.Ordinal) : urlPath == expected;
    }

    private static bool HostMatches(string pattern, string host)
    {
        if (pattern == "*")
        {
            return true;
        }

        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            // "*.a.test" matches every subdomain of a.test, not a.test itself.
            return host.EndsWith(pattern[1..], StringComparison.Ordinal);
        }

        return host == pattern;
    }

    private static bool PortMatches(string? port, Url url)
    {
        var actual = PortOf(url.Port, url.Scheme);
        if (port is null)
        {
            return url.Port is null;
        }

        if (port == "*")
        {
            return true;
        }

        return int.TryParse(port, out var number) && number == actual;
    }

    private static int? PortOf(int? port, string scheme) => port ?? scheme switch
    {
        "http" or "ws" => 80,
        "https" or "wss" => 443,
        "ftp" => 21,
        _ => null,
    };

    private static bool IsScheme(string text) => text.Length > 0 && char.IsAsciiLetter(text[0])
        && text.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.');
}
