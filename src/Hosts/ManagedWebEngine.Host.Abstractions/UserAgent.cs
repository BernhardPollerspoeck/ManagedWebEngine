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

    private static string Arch(UserAgentArchitecture architecture) => architecture == UserAgentArchitecture.Arm64 ? "aarch64" : "x86_64";

    private static string NavigatorPlatform(UserAgentPlatform platform, UserAgentArchitecture architecture) =>
        platform == UserAgentPlatform.Windows ? "Win32" : "Linux " + Arch(architecture);
}
