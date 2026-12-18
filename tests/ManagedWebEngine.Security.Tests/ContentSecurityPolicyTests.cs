using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Primitives;
using static ManagedWebEngine.Security.Tests.OriginTests;

namespace ManagedWebEngine.Security.Tests;

public sealed class ContentSecurityPolicyTests
{
    private static readonly Origin Self = Url("https://a.test/page.html").Origin;

    private static CspList Header(string value, bool reportOnly = false) => new(CspPolicy.ParseHeader(value, reportOnly));

    // Parsing

    [Fact]
    public void A_header_splits_into_one_policy_per_comma_and_keeps_the_first_of_a_duplicate_directive()
    {
        var warnings = new List<string>();

        var policies = CspPolicy.ParseHeader("script-src 'self'; SCRIPT-SRC *;  img-src a.test b.test , default-src 'none'; foo x", false, warnings);

        Assert.Equal(2, policies.Count);
        Assert.Equal(["'self'"], policies[0].Directives["script-src"].Values);
        Assert.Equal("img-src a.test b.test", policies[0].Directives["img-src"].Text);
        Assert.Equal(["'none'"], policies[1].Directives["default-src"].Values);
        Assert.False(policies[1].Directives.ContainsKey("foo"));
        Assert.Contains("Ignoring duplicate Content-Security-Policy directive 'script-src'.", warnings);
        Assert.Contains("Unrecognized Content-Security-Policy directive 'foo'.", warnings);
    }

    [Fact]
    public void A_report_only_header_never_blocks_but_reports()
    {
        var csp = Header("img-src 'self'", reportOnly: true);

        var result = csp.CheckFetch(CspFetch.Image, Url("https://b.test/x.png"), Self);

        Assert.False(result.Blocked);
        Assert.Equal(["[Report Only] Refused to load the image 'https://b.test/x.png' because it violates the following Content Security Policy directive: \"img-src 'self'\"."],
            result.Messages);
    }

    [Fact]
    public void A_meta_policy_drops_the_directives_a_meta_element_cannot_deliver_and_does_not_split_on_commas()
    {
        var warnings = new List<string>();

        var policy = CspPolicy.ParseMeta("frame-ancestors 'none'; report-uri /r; sandbox; script-src 'self', img-src 'none'", warnings);

        Assert.NotNull(policy);
        Assert.Equal(CspSource.Meta, policy.Source);
        Assert.False(policy.ReportOnly);
        Assert.Equal(["script-src"], policy.Directives.Keys);
        Assert.Equal(["'self',", "img-src", "'none'"], policy.Directives["script-src"].Values);
        Assert.Contains("The Content Security Policy directive 'frame-ancestors' is ignored when delivered via a <meta> element.", warnings);
        Assert.Null(CspPolicy.ParseMeta("frame-ancestors 'none'"));
    }

    [Fact]
    public void Every_policy_of_the_list_must_allow_a_request()
    {
        var csp = Header("img-src *, img-src 'self'");

        Assert.True(csp.CheckFetch(CspFetch.Image, Url("https://b.test/x.png"), Self).Blocked);
        Assert.False(csp.CheckFetch(CspFetch.Image, Url("https://a.test/x.png"), Self).Blocked);
    }

    // Matching of source expressions

    [Theory]
    [InlineData("'self'", "https://a.test/x", true)]
    [InlineData("'self'", "https://a.test:8443/x", false)]
    [InlineData("'self'", "http://a.test/x", false)]
    [InlineData("'none'", "https://a.test/x", false)]
    [InlineData("*", "https://b.test/x", true)]
    [InlineData("*", "data:image/png;base64,AA==", false)]
    [InlineData("data:", "data:image/png;base64,AA==", true)]
    [InlineData("https:", "https://b.test/x", true)]
    [InlineData("http:", "https://b.test/x", true)]
    [InlineData("https:", "http://b.test/x", false)]
    [InlineData("b.test", "https://b.test/x", true)]
    [InlineData("b.test", "http://b.test/x", false)]
    [InlineData("https://B.TEST", "https://b.test/x", true)]
    [InlineData("*.b.test", "https://cdn.b.test/x", true)]
    [InlineData("*.b.test", "https://b.test/x", false)]
    [InlineData("b.test:8080", "https://b.test:8080/x", true)]
    [InlineData("b.test", "https://b.test:8080/x", false)]
    [InlineData("b.test:*", "https://b.test:8080/x", true)]
    [InlineData("https://b.test:443", "https://b.test/x", true)]
    [InlineData("b.test/js/", "https://b.test/js/app.js", true)]
    [InlineData("b.test/js/", "https://b.test/css/app.css", false)]
    [InlineData("b.test/js/app.js", "https://b.test/js/app.js", true)]
    [InlineData("b.test/js/app.js", "https://b.test/js/other.js", false)]
    [InlineData("'nonce-abc'", "https://a.test/x", false)]
    public void Source_expressions_match_as_the_standard_says(string expression, string url, bool matches)
    {
        var csp = Header("img-src " + expression);

        Assert.Equal(!matches, csp.CheckFetch(CspFetch.Image, Url(url), Self).Blocked);
    }

    // #1404: the policy of Cloudflare's challenge page (https://www.scrapingcourse.com/cloudflare-challenge), header and meta alike.
    private const string CloudflareChallengePolicy = "default-src 'none'; script-src 'nonce-d2uDlSdFYV7onO73bmsBEi' 'unsafe-eval' https://challenges.cloudflare.com; "
        + "script-src-attr 'none'; style-src 'unsafe-inline'; img-src 'self' https://challenges.cloudflare.com; connect-src 'self' https://challenges.cloudflare.com; "
        + "frame-src 'self' https://challenges.cloudflare.com blob:; child-src 'self' https://challenges.cloudflare.com blob:; worker-src blob:; "
        + "form-action http: https:; base-uri 'self'";

    [Theory]
    [InlineData("data:image/svg+xml;base64,PHN2ZyB4bWxucz0iaHR0cDovL3d3dy53My5vcmcvMjAwMC9zdmciPjwvc3ZnPg==", true)]
    [InlineData("https://challenges.cloudflare.com/cdn-cgi/images/x.png", false)]
    [InlineData("https://www.scrapingcourse.com/x.png", false)]
    [InlineData("https://other.test/x.png", true)]
    public void The_cloudflare_challenge_policy_refuses_a_data_image_as_Chromium_does(string url, bool blocked)
    {
        // Chromium (Playwright's, a local page with this img-src and an element whose CSS background is a data: SVG) logs "Loading the
        // image 'data:image/svg+xml;base64,…' violates the following Content Security Policy directive: \"img-src 'self'
        // https://challenges.cloudflare.com\"" too: neither 'self' nor a host source matches data:.
        var self = Url("https://www.scrapingcourse.com/cloudflare-challenge").Origin;
        var header = Header(CloudflareChallengePolicy);
        var meta = new CspList([CspPolicy.ParseMeta(CloudflareChallengePolicy)!]);

        Assert.Equal(blocked, header.CheckFetch(CspFetch.Image, Url(url), self).Blocked);
        Assert.Equal(blocked, meta.CheckFetch(CspFetch.Image, Url(url), self).Blocked);
    }

    [Fact]
    public void A_data_image_is_allowed_only_by_a_data_scheme_source_never_by_self_or_a_wildcard()
    {
        var self = Url("https://www.scrapingcourse.com/cloudflare-challenge").Origin;
        var dataImage = Url("data:image/svg+xml;base64,PHN2Zz48L3N2Zz4=");

        Assert.False(Header("img-src 'self' data:").CheckFetch(CspFetch.Image, dataImage, self).Blocked);
        Assert.False(Header("default-src data:").CheckFetch(CspFetch.Image, dataImage, self).Blocked);
        Assert.True(Header("default-src 'none'; img-src * https://challenges.cloudflare.com").CheckFetch(CspFetch.Image, dataImage, self).Blocked);
        Assert.True(Header("default-src 'none'").CheckFetch(CspFetch.Image, dataImage, self).Blocked);
    }

    [Fact]
    public void Self_also_matches_a_secure_upgrade_of_the_documents_host()
    {
        var csp = Header("connect-src 'self'");
        var insecure = Url("http://a.test/").Origin;

        Assert.False(csp.CheckFetch(CspFetch.Connect, Url("https://a.test/api"), insecure).Blocked);
        Assert.False(csp.CheckFetch(CspFetch.Connect, Url("wss://a.test/socket"), insecure).Blocked);
        Assert.True(csp.CheckFetch(CspFetch.Connect, Url("https://b.test/api"), insecure).Blocked);
    }

    [Fact]
    public void Paths_are_not_compared_after_a_redirect()
    {
        var csp = Header("img-src b.test/images/");

        Assert.True(csp.CheckFetch(CspFetch.Image, Url("https://b.test/other.png"), Self).Blocked);
        Assert.False(csp.CheckFetch(CspFetch.Image, Url("https://b.test/other.png"), Self, redirected: true).Blocked);
    }

    // Directives and their fallbacks

    [Fact]
    public void A_fetch_falls_back_to_default_src_and_the_message_says_so()
    {
        var csp = Header("default-src 'self'");

        var result = csp.CheckFetch(CspFetch.Image, Url("https://b.test/x.png"), Self);

        Assert.True(result.Blocked);
        Assert.Equal("Refused to load the image 'https://b.test/x.png' because it violates the following Content Security Policy directive: "
            + "\"default-src 'self'\". Note that 'img-src' was not explicitly set, so 'default-src' is used as a fallback.", Assert.Single(result.Messages));
    }

    [Theory]
    [InlineData(CspFetch.Script, "script-src-elem 'none'; script-src *", true)]
    [InlineData(CspFetch.Script, "script-src 'none'; default-src *", true)]
    [InlineData(CspFetch.Style, "style-src 'none'", true)]
    [InlineData(CspFetch.Font, "font-src 'none'; default-src *", true)]
    [InlineData(CspFetch.Connect, "connect-src 'none'", true)]
    [InlineData(CspFetch.Media, "media-src 'none'", true)]
    [InlineData(CspFetch.Frame, "child-src 'none'", true)]
    [InlineData(CspFetch.Frame, "frame-src *; child-src 'none'", false)]
    [InlineData(CspFetch.Worker, "script-src 'none'", true)]
    [InlineData(CspFetch.Worker, "worker-src *; script-src 'none'", false)]
    [InlineData(CspFetch.Object, "object-src 'none'", true)]
    [InlineData(CspFetch.Image, "script-src 'none'", false)]
    public void Each_fetch_uses_its_directive_with_its_fallbacks(CspFetch fetch, string policy, bool blocked)
    {
        Assert.Equal(blocked, Header(policy).CheckFetch(fetch, Url("https://b.test/x"), Self).Blocked);
    }

    [Fact]
    public void A_nonce_lets_a_script_element_load_and_run()
    {
        var csp = Header("script-src 'nonce-r4nd0m'");

        Assert.False(csp.CheckFetch(CspFetch.Script, Url("https://b.test/app.js"), Self, nonce: "r4nd0m").Blocked);
        Assert.True(csp.CheckFetch(CspFetch.Script, Url("https://b.test/app.js"), Self, nonce: "other").Blocked);
        Assert.False(csp.CheckInline(CspInline.Script, "run()", "r4nd0m").Blocked);
        Assert.True(csp.CheckInline(CspInline.Script, "run()").Blocked);
    }

    [Fact]
    public void A_nonce_lets_a_linked_style_sheet_load()
    {
        var csp = Header("style-src 'nonce-n'");

        Assert.False(csp.CheckFetch(CspFetch.Style, Url("https://cdn.test/a.css"), Self, nonce: "n").Blocked);
        Assert.True(csp.CheckFetch(CspFetch.Style, Url("https://cdn.test/a.css"), Self).Blocked);
        Assert.True(Header("img-src 'nonce-n'").CheckFetch(CspFetch.Image, Url("https://cdn.test/a.png"), Self).Blocked);
    }

    [Fact]
    public void Strict_dynamic_ignores_host_sources_but_trusts_scripts_inserted_by_scripts()
    {
        var csp = Header("script-src 'nonce-n' 'strict-dynamic' https://a.test 'unsafe-inline'");

        Assert.True(csp.CheckFetch(CspFetch.Script, Url("https://a.test/app.js"), Self).Blocked);
        Assert.False(csp.CheckFetch(CspFetch.Script, Url("https://a.test/app.js"), Self, nonce: "n").Blocked);
        Assert.False(csp.CheckFetch(CspFetch.Script, Url("https://c.test/lib.js"), Self, parserInserted: false).Blocked);
        Assert.True(csp.CheckInline(CspInline.Script, "x()").Blocked);
    }

    [Theory]
    [InlineData("sha256")]
    [InlineData("sha384")]
    [InlineData("sha512")]
    public void A_hash_allows_exactly_its_inline_script(string algorithm)
    {
        const string text = "console.log('hi');";
        var bytes = Encoding.UTF8.GetBytes(text);
        var digest = Convert.ToBase64String(algorithm switch
        {
            "sha256" => SHA256.HashData(bytes),
            "sha384" => SHA384.HashData(bytes),
            _ => SHA512.HashData(bytes),
        });
        var csp = Header($"script-src '{algorithm}-{digest}'");

        Assert.False(csp.CheckInline(CspInline.Script, text).Blocked);
        Assert.True(csp.CheckInline(CspInline.Script, text + " ").Blocked);
    }

    [Fact]
    public void Unsafe_inline_counts_only_without_a_nonce_or_hash()
    {
        Assert.False(Header("script-src 'unsafe-inline'").CheckInline(CspInline.Script, "x()").Blocked);
        Assert.True(Header("script-src 'unsafe-inline' 'nonce-n'").CheckInline(CspInline.Script, "x()").Blocked);
        Assert.False(Header("style-src 'unsafe-inline'").CheckInline(CspInline.StyleAttribute, "color: red").Blocked);
    }

    [Fact]
    public void Hashes_apply_to_attributes_only_with_unsafe_hashes()
    {
        const string handler = "go()";
        var digest = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(handler)));

        Assert.True(Header($"script-src 'sha256-{digest}'").CheckInline(CspInline.ScriptAttribute, handler).Blocked);
        Assert.False(Header($"script-src 'unsafe-hashes' 'sha256-{digest}'").CheckInline(CspInline.ScriptAttribute, handler).Blocked);
        Assert.True(Header("script-src-attr 'none'; script-src 'unsafe-inline'").CheckInline(CspInline.ScriptAttribute, handler).Blocked);
    }

    [Fact]
    public void Inline_refusals_are_worded_as_in_chrome()
    {
        var script = Header("script-src 'self'").CheckInline(CspInline.Script, "x()");
        var handler = Header("default-src 'self'").CheckInline(CspInline.ScriptAttribute, "x()");
        var style = Header("style-src 'self'").CheckInline(CspInline.Style, "p{}");

        Assert.Equal("Refused to execute inline script because it violates the following Content Security Policy directive: \"script-src 'self'\". "
            + "Either the 'unsafe-inline' keyword, a hash ('sha256-...'), or a nonce ('nonce-...') is required to enable inline execution. "
            + "Note also that 'script-src-elem' was not explicitly set, so 'script-src' is used as a fallback.", Assert.Single(script.Messages));
        Assert.StartsWith("Refused to execute inline event handler because", Assert.Single(handler.Messages));
        Assert.Contains("unless the 'unsafe-hashes' keyword is present.", handler.Messages[0]);
        Assert.StartsWith("Refused to apply inline style because it violates the following Content Security Policy directive: \"style-src 'self'\".",
            Assert.Single(style.Messages));
    }

    [Fact]
    public void Eval_needs_unsafe_eval_in_script_src_or_default_src()
    {
        Assert.False(Header("img-src 'none'").CheckEval().Blocked);
        Assert.False(Header("script-src 'self' 'unsafe-eval'").CheckEval().Blocked);
        Assert.False(Header("default-src 'unsafe-eval'").CheckEval().Blocked);
        var refused = Header("script-src 'self'").CheckEval();
        Assert.True(refused.Blocked);
        Assert.Equal("Refused to evaluate a string as JavaScript because 'unsafe-eval' is not an allowed source of script in the following "
            + "Content Security Policy directive: \"script-src 'self'\".", Assert.Single(refused.Messages));
    }

    [Fact]
    public void Webassembly_compilation_needs_wasm_unsafe_eval_or_unsafe_eval_in_script_src_or_default_src()
    {
        Assert.False(CspList.Empty.CheckWasmEval().Blocked);
        Assert.False(Header("img-src 'none'").CheckWasmEval().Blocked);
        Assert.False(Header("script-src 'self' 'wasm-unsafe-eval'").CheckWasmEval().Blocked);
        Assert.False(Header("script-src 'self' 'unsafe-eval'").CheckWasmEval().Blocked);
        Assert.False(Header("default-src 'wasm-unsafe-eval'").CheckWasmEval().Blocked);
        // 'wasm-unsafe-eval' allows WebAssembly only, not eval.
        Assert.True(Header("script-src 'self' 'wasm-unsafe-eval'").CheckEval().Blocked);

        var refused = Header("default-src 'self'").CheckWasmEval();
        Assert.True(refused.Blocked);
        Assert.Equal("Refused to compile or instantiate WebAssembly module because neither 'wasm-unsafe-eval' nor 'unsafe-eval' is an "
            + "allowed source of script in the following Content Security Policy directive: \"default-src 'self'\".", Assert.Single(refused.Messages));

        var reported = Header("script-src 'self'", reportOnly: true).CheckWasmEval();
        Assert.False(reported.Blocked);
        Assert.Single(reported.Messages);
    }

    [Fact]
    public void Base_uri_and_form_action_have_no_fallback()
    {
        var csp = Header("default-src 'none'; base-uri 'self'");

        Assert.False(csp.CheckFormAction(Url("https://b.test/post"), Self).Blocked);
        Assert.False(csp.CheckBaseUri(Url("https://a.test/base/"), Self).Blocked);
        var baseRefused = csp.CheckBaseUri(Url("https://b.test/"), Self);
        Assert.Equal("Refused to set the document's base URI to 'https://b.test/' because it violates the following Content Security Policy "
            + "directive: \"base-uri 'self'\".", Assert.Single(baseRefused.Messages));
        var formRefused = Header("form-action 'self'").CheckFormAction(Url("https://b.test/post"), Self);
        Assert.True(formRefused.Blocked);
        Assert.StartsWith("Refused to send form data to 'https://b.test/post' because", formRefused.Messages[0]);
    }

    [Fact]
    public void Frame_ancestors_checks_every_ancestor()
    {
        var framed = Url("https://a.test/frame.html");
        var self = Header("frame-ancestors 'self'");

        Assert.False(self.CheckFrameAncestors(framed, [Url("https://a.test/").Origin]).Blocked);
        var refused = self.CheckFrameAncestors(framed, [Url("https://a.test/").Origin, Url("https://evil.test/").Origin]);
        Assert.True(refused.Blocked);
        Assert.Equal("Refused to frame 'https://a.test/frame.html' because an ancestor violates the following Content Security Policy directive: "
            + "\"frame-ancestors 'self'\".", Assert.Single(refused.Messages));
        Assert.True(Header("frame-ancestors 'none'").CheckFrameAncestors(framed, [Url("https://a.test/").Origin]).Blocked);
        Assert.False(Header("frame-ancestors https://b.test").CheckFrameAncestors(framed, [Url("https://b.test/").Origin]).Blocked);
    }

    [Fact]
    public void Upgrade_insecure_requests_turns_http_into_https_when_enforced()
    {
        var csp = Header("upgrade-insecure-requests");

        Assert.Equal("https://b.test/x.png", csp.Upgrade(Url("http://b.test/x.png")).Href);
        Assert.Equal("https://b.test/x.png", csp.Upgrade(Url("http://b.test:80/x.png")).Href);
        Assert.Equal("wss://b.test/s", csp.Upgrade(Url("ws://b.test/s")).Href);
        Assert.Equal("http://b.test/x.png", Header("upgrade-insecure-requests", reportOnly: true).Upgrade(Url("http://b.test/x.png")).Href);
        Assert.Equal("http://b.test/x.png", CspList.Empty.Upgrade(Url("http://b.test/x.png")).Href);
    }
}
