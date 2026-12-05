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

    // Accept-Language and navigator.languages (#1295).

    [Theory]
    [InlineData("de-AT", "de-AT")]
    [InlineData("de-AT,de", "de-AT,de;q=0.9")]
    [InlineData("de-AT,de,en", "de-AT,de;q=0.9,en;q=0.8")]
    public void Accept_language_is_written_like_chrome_unmasked(string languages, string expected) =>
        Assert.Equal(expected, UserAgents.AcceptLanguage(languages.Split(','), masked: false));

    [Fact]
    public void Accept_language_unmasked_falls_in_steps_of_a_tenth_and_never_below_a_tenth()
    {
        var languages = Enumerable.Range(1, 12).Select(i => "l" + i).ToArray();

        Assert.Equal("l1,l2;q=0.9,l3;q=0.8,l4;q=0.7,l5;q=0.6,l6;q=0.5,l7;q=0.4,l8;q=0.3,l9;q=0.2,l10;q=0.1,l11;q=0.1,l12;q=0.1",
            UserAgents.AcceptLanguage(languages, masked: false));
    }

    [Theory]
    [InlineData("en", "en")]
    [InlineData("de,en", "de,en;q=0.5")]
    [InlineData("de,en,fr", "de,en;q=0.7,fr;q=0.3")]
    [InlineData("de-AT,de,en,fr", "de-AT,de;q=0.8,en;q=0.5,fr;q=0.3")]
    public void Accept_language_is_written_like_firefox_when_masked(string languages, string expected) =>
        Assert.Equal(expected, UserAgents.AcceptLanguage(languages.Split(','), masked: true));

    [Fact]
    public void Accept_language_masked_never_goes_below_a_tenth()
    {
        var value = UserAgents.AcceptLanguage(Enumerable.Range(1, 40).Select(i => "l" + i).ToArray(), masked: true);

        Assert.DoesNotContain("q=0.0", value, StringComparison.Ordinal);
        Assert.EndsWith("l40;q=0.1", value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("de-AT", new[] { "de-AT", "de", "en" })]
    [InlineData("de-DE", new[] { "de-DE", "de", "en" })]
    [InlineData("en-US", new[] { "en-US", "en" })]
    [InlineData("en", new[] { "en" })]
    [InlineData("fr", new[] { "fr", "en" })]
    [InlineData("", new[] { "en" })]
    public void Default_languages_are_the_ui_culture_its_neutral_language_and_english(string culture, string[] expected) =>
        Assert.Equal(expected, UserAgents.Languages(new UserAgentOptions(), new System.Globalization.CultureInfo(culture)));

    [Fact]
    public void The_hosts_own_list_replaces_the_default_and_is_kept_in_order()
    {
        var options = new UserAgentOptions { Languages = [" fr-CH ", "", "fr", "de"] };

        Assert.Equal(["fr-CH", "fr", "de"], UserAgents.Languages(options, new System.Globalization.CultureInfo("de-AT")));
        Assert.Equal("fr-CH,fr;q=0.9,de;q=0.8", UserAgents.AcceptLanguage(UserAgents.Languages(options), masked: false));
        // An empty list is no list: the default stands.
        Assert.Equal(["de-AT", "de", "en"],
            UserAgents.Languages(new UserAgentOptions { Languages = [] }, new System.Globalization.CultureInfo("de-AT")));
    }

    [Fact]
    public void The_languages_survive_the_option_serialization_of_the_process_boundary()
    {
        var options = new UserAgentOptions { HostProduct = "Vandle", Languages = ["de-AT", "de", "en"] };

        var read = IpcSerializer.DeserializeUserAgent(IpcSerializer.SerializeUserAgent(options));

        Assert.Equal(["de-AT", "de", "en"], read.Languages);
    }
}
