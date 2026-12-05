using System.Runtime.InteropServices;

namespace ManagedWebEngine.Host;

/// <summary>
/// How the engine names itself to websites (#1274). The own identity carries only the host's product (if set) and the engine
/// token, e.g. <c>Vandle/2 ManagedWebEngine/0.1 (Linux; x86_64)</c>; the masked identity is Firefox's and is sent only for the
/// sites the host put on a page's mask list (<see cref="SetUserAgentMasks"/>) and on the mask test page
/// (<see cref="SetUserAgentMaskTest"/>). The composition root hands it to the engine (EngineServices.UserAgent), to the
/// renderer processes (RendererProcessOptions.UserAgent) and to the network process (the transports' fallback).
/// </summary>
public sealed record UserAgentOptions
{
    /// <summary>The engine's version in its token: one constant, not the assembly version.</summary>
    public const string EngineVersion = "0.1";

    /// <summary>The Firefox release the masked identity names by default: the current release when #1274 was built.</summary>
    public const int DefaultFirefoxVersion = 157;

    /// <summary>The host's product name (e.g. "Vandle"), put before the engine token; null sends only the engine token.</summary>
    public string? HostProduct { get; init; }

    /// <summary>The host's version: Major.Minor below 1.0, Major only from 1.0 on; null sends the product without a version.</summary>
    public Version? HostVersion { get; init; }

    /// <summary>The Firefox release of the masked identity, so a host can raise it without an engine release.</summary>
    public int FirefoxVersion { get; init; } = DefaultFirefoxVersion;

    /// <summary>The host's override of the whole masked User-Agent; null builds Firefox's from <see cref="FirefoxVersion"/>.</summary>
    public string? MaskUserAgent { get; init; }

    /// <summary>
    /// The languages of the page's users, most preferred first (#1295, e.g. <c>de-AT</c>, <c>de</c>, <c>en</c>): the
    /// <c>Accept-Language</c> header of every request and <c>navigator.languages</c> (<c>navigator.language</c> is the first
    /// one). Null or empty: the system's UI culture, its neutral language and <c>en</c> (<see cref="UserAgents.Languages(UserAgentOptions)"/>).
    /// </summary>
    public IReadOnlyList<string>? Languages { get; init; }
}

/// <summary>The operating system an identity names: the engine's own one, or Firefox's on it when masked.</summary>
public enum UserAgentPlatform : byte { Linux, Windows }

/// <summary>The processor architecture an identity names (of the operating system, not of the process).</summary>
public enum UserAgentArchitecture : byte { X64, Arm64 }

/// <summary>
/// One identity: the User-Agent header and the values <c>navigator</c> shows for it (<c>navigator.userAgent</c> is exactly
/// the header). Oscpu is null in the own identity (no <c>navigator.oscpu</c>).
/// </summary>
public sealed record UserAgentIdentity(string UserAgent, string AppVersion, string Platform, string? Oscpu);

/// <summary>Builds the own and the masked identity from <see cref="UserAgentOptions"/>.</summary>
public static class UserAgents
{
    /// <summary>The engine's operating system: Windows or Linux.</summary>
    public static UserAgentPlatform CurrentPlatform => OperatingSystem.IsWindows() ? UserAgentPlatform.Windows : UserAgentPlatform.Linux;

    /// <summary>The operating system's architecture: aarch64 for Arm64, x86_64 otherwise.</summary>
    public static UserAgentArchitecture CurrentArchitecture =>
        RuntimeInformation.OSArchitecture == Architecture.Arm64 ? UserAgentArchitecture.Arm64 : UserAgentArchitecture.X64;

    /// <summary>A version in an identity: Major.Minor below 1.0, Major only from 1.0 on.</summary>
    public static string FormatVersion(Version version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Major >= 1
            ? version.Major.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : $"{version.Major}.{Math.Max(version.Minor, 0)}";
    }

    /// <summary>The own identity on this machine.</summary>
    public static UserAgentIdentity Own(UserAgentOptions options) => Own(options, CurrentPlatform, CurrentArchitecture);

    /// <summary>The masked (Firefox) identity on this machine.</summary>
    public static UserAgentIdentity Masked(UserAgentOptions options) => Masked(options, CurrentPlatform, CurrentArchitecture);

    /// <summary>
    /// <c>&lt;HostProduct&gt;/&lt;HostVersion&gt; ManagedWebEngine/0.1 (&lt;Linux|Windows&gt;; &lt;x86_64|aarch64&gt;)</c>, with
    /// the navigator values of the HTML standard (appVersion <c>5.0 (&lt;Platform&gt;)</c>) and no oscpu.
    /// </summary>
    public static UserAgentIdentity Own(UserAgentOptions options, UserAgentPlatform platform, UserAgentArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(options);
        var host = string.IsNullOrWhiteSpace(options.HostProduct)
            ? string.Empty
            : options.HostProduct.Trim() + (options.HostVersion is { } version ? "/" + FormatVersion(version) : string.Empty) + " ";
        var system = platform == UserAgentPlatform.Windows ? "Windows" : "Linux";
        var userAgent = $"{host}ManagedWebEngine/{UserAgentOptions.EngineVersion} ({system}; {Arch(architecture)})";
        return new UserAgentIdentity(userAgent, $"5.0 ({system})", NavigatorPlatform(platform, architecture), null);
    }

    /// <summary>
    /// Firefox's identity: <c>Mozilla/5.0 (X11; Linux &lt;arch&gt;; rv:N.0) Gecko/20100101 Firefox/N.0</c> on Linux,
    /// <c>Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:N.0) Gecko/20100101 Firefox/N.0</c> on Windows, or the host's
    /// <see cref="UserAgentOptions.MaskUserAgent"/>; the navigator values as Firefox shows them.
    /// </summary>
    public static UserAgentIdentity Masked(UserAgentOptions options, UserAgentPlatform platform, UserAgentArchitecture architecture)
    {
        ArgumentNullException.ThrowIfNull(options);
        var firefox = options.FirefoxVersion.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var windows = platform == UserAgentPlatform.Windows;
        var oscpu = windows ? "Windows NT 10.0; Win64; x64" : "Linux " + Arch(architecture);
        var userAgent = string.IsNullOrWhiteSpace(options.MaskUserAgent)
            ? $"Mozilla/5.0 ({(windows ? oscpu : "X11; " + oscpu)}; rv:{firefox}.0) Gecko/20100101 Firefox/{firefox}.0"
            : options.MaskUserAgent.Trim();
        return new UserAgentIdentity(userAgent, windows ? "5.0 (Windows)" : "5.0 (X11)", NavigatorPlatform(platform, architecture), oscpu);
    }

    /// <summary>The languages of <paramref name="options"/>, or the default of the current UI culture.</summary>
    public static IReadOnlyList<string> Languages(UserAgentOptions options) => Languages(options, System.Globalization.CultureInfo.CurrentUICulture);

    /// <summary>
    /// The host's list (trimmed, empty entries dropped), or, if it has none, the UI culture (e.g. <c>de-AT</c>), its neutral
    /// language (<c>de</c>) and <c>en</c>, each once; the invariant culture gives just <c>en</c>.
    /// </summary>
    public static IReadOnlyList<string> Languages(UserAgentOptions options, System.Globalization.CultureInfo culture)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(culture);
        if (options.Languages is { } host)
        {
            var listed = host.Select(language => language?.Trim() ?? string.Empty).Where(language => language.Length > 0).ToArray();
            if (listed.Length > 0)
            {
                return listed;
            }
        }

        var languages = new List<string>();
        foreach (var language in new[] { culture.Name, culture.TwoLetterISOLanguageName, "en" })
        {
            if (language.Length > 0 && !languages.Contains(language, StringComparer.OrdinalIgnoreCase) && !string.Equals(language, "iv", StringComparison.Ordinal))
            {
                languages.Add(language);
            }
        }

        return languages;
    }

    /// <summary>
    /// The <c>Accept-Language</c> value of a language list. Unmasked as Chrome writes it: the first language alone, then q-values
    /// falling in steps of 0.1 from 0.9 and never below 0.1 (<c>de-AT,de;q=0.9,en;q=0.8</c>). Masked as Firefox writes it: the q-value
    /// of the i-th of n languages is 1 - i/n, rounded to one decimal (<c>de-AT,de;q=0.8,en;q=0.5,fr;q=0.3</c> for four).
    /// </summary>
    public static string AcceptLanguage(IReadOnlyList<string> languages, bool masked)
    {
        ArgumentNullException.ThrowIfNull(languages);
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var text = new System.Text.StringBuilder();
        var step = 1.0 / Math.Max(languages.Count, 1);
        var firefox = 1.0;
        for (var i = 0; i < languages.Count; i++)
        {
            if (i > 0)
            {
                text.Append(',');
            }

            text.Append(languages[i]);
            // Tenths: Chrome 10 - i, Firefox (q + 0.05) * 10 truncated (nsHttpHandler), both at least 1 (0.1).
            var tenths = masked ? (int)((firefox + 0.05) * 10.0) : 10 - i;
            tenths = Math.Max(tenths, 1);
            if (tenths < 10)
            {
                text.Append(";q=0.").Append(tenths.ToString(invariant));
            }

            firefox -= step;
        }

        return text.ToString();
    }

    private static string Arch(UserAgentArchitecture architecture) => architecture == UserAgentArchitecture.Arm64 ? "aarch64" : "x86_64";

    private static string NavigatorPlatform(UserAgentPlatform platform, UserAgentArchitecture architecture) =>
        platform == UserAgentPlatform.Windows ? "Win32" : "Linux " + Arch(architecture);
}
