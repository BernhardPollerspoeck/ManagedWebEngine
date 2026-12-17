using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Security.Tests;

/// <summary>
/// Permissions Policy (#1425): the Permissions-Policy header as a structured field dictionary, the iframe's allow and
/// allowfullscreen attributes, the default allowlists and the inherited policy of a frame, also through its text form.
/// </summary>
public sealed class PermissionsPolicyTests
{
    private static readonly Origin Self = Of("https://page.example");
    private static readonly Origin Other = Of("https://other.example");
    private static readonly Origin Third = Of("https://third.example:8443");

    private static Origin Of(string url) => Url.TryParse(url, null, out var parsed) ? parsed!.Origin : throw new ArgumentException(url);

    [Fact]
    public void The_header_declares_allowlists_of_star_self_origins_and_empty_lists_and_ignores_unknown_features_and_parameters()
    {
        var policy = PermissionsPolicy.Create(Self, null,
            "fullscreen=(), geolocation=(self \"https://other.example\");report-to=x, camera=*, midi=self, unknown-feature=*, payment=\"https://third.example:8443\"");

        Assert.False(policy.IsEnabled("fullscreen"));
        Assert.True(policy.IsEnabled("geolocation"));
        Assert.True(policy.IsEnabled("geolocation", Other));
        Assert.False(policy.IsEnabled("geolocation", Third));
        Assert.True(policy.IsEnabled("camera", Third));
        Assert.True(policy.IsEnabled("midi"));
        Assert.False(policy.IsEnabled("midi", Other));
        Assert.False(policy.IsEnabled("payment"));
        Assert.True(policy.IsEnabled("payment", Third));
        Assert.False(policy.IsEnabled("unknown-feature"));
    }

    [Fact]
    public void Without_a_header_the_defaults_apply_and_a_malformed_header_declares_nothing()
    {
        foreach (var header in (string?[])[null, "fullscreen=(", "fullscreen=()),", "Fullscreen=()", "fullscreen=() camera=()"])
        {
            var policy = PermissionsPolicy.Create(Self, null, header);
            Assert.True(policy.IsEnabled("fullscreen"), header);
            Assert.False(policy.IsEnabled("fullscreen", Other), header);
            Assert.True(policy.IsEnabled("sync-xhr", Other), header);
            Assert.True(policy.IsEnabled("picture-in-picture", Other), header);
        }

        // A later member of the same feature replaces the earlier one.
        Assert.True(PermissionsPolicy.Create(Self, null, "fullscreen=(), fullscreen=self").IsEnabled("fullscreen"));
    }

    [Fact]
    public void The_allow_attribute_and_allowfullscreen_make_the_container_policy()
    {
        var container = PermissionsPolicy.ParseContainerPolicy(
            "fullscreen; camera 'self' https://third.example:8443; geolocation *; midi 'none'; fullscreen 'none'; bogus; payment 'src'",
            allowFullscreen: true, Self, Other);

        Assert.True(container["fullscreen"].Matches(Other));
        Assert.False(container["fullscreen"].Matches(Self));
        Assert.True(container["camera"].Matches(Self) && container["camera"].Matches(Third) && !container["camera"].Matches(Other));
        Assert.True(container["geolocation"].All);
        Assert.False(container["midi"].Matches(Self));
        Assert.True(container["payment"].Matches(Other));
        Assert.False(container.ContainsKey("bogus"));

        Assert.True(PermissionsPolicy.ParseContainerPolicy(null, allowFullscreen: true, Self, Other)["fullscreen"].All);
    }

    [Fact]
    public void A_frame_inherits_what_its_parent_allows_for_itself_and_its_container_or_the_default_allowlist_allows_for_it()
    {
        var parent = PermissionsPolicy.Create(Self, null, "camera=(), geolocation=(self \"https://other.example\")");
        var allow = PermissionsPolicy.ParseContainerPolicy("fullscreen; camera; geolocation; midi https://third.example:8443", false, Self, Other);
        var inherited = parent.ForFrame(allow);

        var child = PermissionsPolicy.Create(Other, inherited, null);
        Assert.True(child.IsEnabled("fullscreen"));
        Assert.False(child.IsEnabled("camera"));
        Assert.True(child.IsEnabled("geolocation"));
        Assert.False(child.IsEnabled("midi"));
        Assert.False(child.IsEnabled("publickey-credentials-get"));
        Assert.True(child.IsEnabled("sync-xhr"));

        // Without allow a cross-origin frame has no 'self' feature; a same-origin one has them all (camera stays off).
        var plain = PermissionsPolicy.Create(Other, parent.ForFrame(new Dictionary<string, PermissionsAllowlist>()), null);
        Assert.False(plain.IsEnabled("fullscreen"));
        var same = PermissionsPolicy.Create(Self, parent.ForFrame(new Dictionary<string, PermissionsAllowlist>()), null);
        Assert.True(same.IsEnabled("fullscreen") && same.IsEnabled("publickey-credentials-get") && !same.IsEnabled("camera"));

        // A frame's own header cannot enable what it inherits disabled.
        Assert.False(PermissionsPolicy.Create(Other, inherited, "camera=*").IsEnabled("camera"));

        // The text form for a frame in another process reads back to the same inherited policy.
        var text = PermissionsPolicy.Serialize(inherited);
        var read = PermissionsPolicy.ParseHeader(text, Origin.CreateOpaque());
        foreach (var feature in PermissionsPolicy.Features.Keys)
        {
            foreach (var origin in (Origin[])[Self, Other, Third])
            {
                Assert.Equal(inherited[feature].Matches(origin), read[feature].Matches(origin));
            }
        }
    }
}
