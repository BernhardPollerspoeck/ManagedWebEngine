using ManagedWebEngine.Host;
using ManagedWebEngine.Ipc;

namespace ManagedWebEngine.Contracts.Tests;

/// <summary>The own and the masked identity of #1274: their format, the version rule and the host's options.</summary>
public sealed class UserAgentTests
{
    private static readonly string[] ForeignTokens = ["Mozilla", "Gecko", "AppleWebKit", "KHTML", "Chrome", "Safari"];

    [Theory]
    [InlineData(UserAgentPlatform.Linux, UserAgentArchitecture.X64, "ManagedWebEngine/0.1 (Linux; x86_64)", "5.0 (Linux)", "Linux x86_64")]
    [InlineData(UserAgentPlatform.Linux, UserAgentArchitecture.Arm64, "ManagedWebEngine/0.1 (Linux; aarch64)", "5.0 (Linux)", "Linux aarch64")]
    [InlineData(UserAgentPlatform.Windows, UserAgentArchitecture.X64, "ManagedWebEngine/0.1 (Windows; x86_64)", "5.0 (Windows)", "Win32")]
    public void Own_identity_without_a_host_product_carries_only_the_engine_token(UserAgentPlatform platform, UserAgentArchitecture architecture,
        string userAgent, string appVersion, string navigatorPlatform)
    {
        var own = UserAgents.Own(new UserAgentOptions(), platform, architecture);

        Assert.Equal(new UserAgentIdentity(userAgent, appVersion, navigatorPlatform, null), own);
        Assert.All(ForeignTokens, token => Assert.DoesNotContain(token, own.UserAgent, StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(2, 3, "Vandle/2 ManagedWebEngine/0.1 (Windows; x86_64)")]
    [InlineData(1, 0, "Vandle/1 ManagedWebEngine/0.1 (Windows; x86_64)")]
    [InlineData(0, 9, "Vandle/0.9 ManagedWebEngine/0.1 (Windows; x86_64)")]
    public void Own_identity_with_a_host_product_puts_it_first_with_its_version(int major, int minor, string expected)
    {
        var options = new UserAgentOptions { HostProduct = "Vandle", HostVersion = new Version(major, minor) };

        var own = UserAgents.Own(options, UserAgentPlatform.Windows, UserAgentArchitecture.X64);

        Assert.Equal(expected, own.UserAgent);
        Assert.All(ForeignTokens, token => Assert.DoesNotContain(token, own.UserAgent, StringComparison.Ordinal));
    }

    [Fact]
    public void Own_identity_names_a_host_product_without_a_version_alone()
    {
        var own = UserAgents.Own(new UserAgentOptions { HostProduct = "Vandle" }, UserAgentPlatform.Linux, UserAgentArchitecture.X64);

        Assert.Equal("Vandle ManagedWebEngine/0.1 (Linux; x86_64)", own.UserAgent);
    }

    [Theory]
    [InlineData("0.1", "0.1")]
    [InlineData("0.12.3", "0.12")]
    [InlineData("1.0", "1")]
    [InlineData("2.3.4", "2")]
    [InlineData("10.5", "10")]
    public void Versions_are_major_minor_below_one_and_major_only_from_one_on(string version, string expected) =>
        Assert.Equal(expected, UserAgents.FormatVersion(Version.Parse(version)));

    [Fact]
    public void Engine_version_is_its_own_constant_not_the_assembly_version()
    {
        Assert.Equal("0.1", UserAgentOptions.EngineVersion);
        Assert.Contains("ManagedWebEngine/0.1 ", UserAgents.Own(new UserAgentOptions()).UserAgent, StringComparison.Ordinal);
    }

    [Fact]
    public void Masked_identity_is_firefox_on_linux_and_windows()
    {
        var options = new UserAgentOptions { FirefoxVersion = 152 };

        Assert.Equal(new UserAgentIdentity("Mozilla/5.0 (X11; Linux x86_64; rv:152.0) Gecko/20100101 Firefox/152.0", "5.0 (X11)",
            "Linux x86_64", "Linux x86_64"), UserAgents.Masked(options, UserAgentPlatform.Linux, UserAgentArchitecture.X64));
        Assert.Equal("Mozilla/5.0 (X11; Linux aarch64; rv:152.0) Gecko/20100101 Firefox/152.0",
            UserAgents.Masked(options, UserAgentPlatform.Linux, UserAgentArchitecture.Arm64).UserAgent);
        Assert.Equal(new UserAgentIdentity("Mozilla/5.0 (Windows NT 10.0; Win64; x64; rv:152.0) Gecko/20100101 Firefox/152.0", "5.0 (Windows)",
            "Win32", "Windows NT 10.0; Win64; x64"), UserAgents.Masked(options, UserAgentPlatform.Windows, UserAgentArchitecture.X64));
    }

    [Fact]
    public void Firefox_version_and_the_hosts_mask_override_change_the_masked_identity()
    {
        Assert.Contains($"Firefox/{UserAgentOptions.DefaultFirefoxVersion}.0", UserAgents.Masked(new UserAgentOptions()).UserAgent,
            StringComparison.Ordinal);
        Assert.EndsWith("rv:160.0) Gecko/20100101 Firefox/160.0",
            UserAgents.Masked(new UserAgentOptions { FirefoxVersion = 160 }).UserAgent, StringComparison.Ordinal);
        Assert.Equal("Custom/9.9", UserAgents.Masked(new UserAgentOptions { MaskUserAgent = "Custom/9.9" }).UserAgent);
    }

    [Fact]
    public void Options_travel_as_one_process_argument()
    {
        var options = new UserAgentOptions { HostProduct = "Vandle", HostVersion = new Version(2, 3), FirefoxVersion = 160, MaskUserAgent = "Custom \"x\"" };

        Assert.Equal(options, IpcSerializer.DeserializeUserAgent(IpcSerializer.SerializeUserAgent(options)));
        Assert.Equal(new UserAgentOptions(), IpcSerializer.DeserializeUserAgent(IpcSerializer.SerializeUserAgent(new UserAgentOptions())));
    }
}
