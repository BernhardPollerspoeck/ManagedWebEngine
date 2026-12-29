using System.Security.Cryptography;
using System.Text.Json;
using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host.Headless;
using Microsoft.Playwright;

namespace ManagedWebEngine.Cdp.Tests;

/// <summary>
/// The CDP WebAuthn domain (#1428) through Playwright's <c>connectOverCDP</c>, as passkey tests do it with Chrome: a CDP
/// session adds a virtual authenticator, and a sign-in page on http://localhost registers a passkey and signs in with it.
/// On Jint here, and on the own JavaScript engine in <see cref="PlaywrightWebAuthnOwnEngineTests"/> (#1494).
/// </summary>
public class PlaywrightWebAuthnTests : IAsyncLifetime
{
    /// <summary>Whether the pages run on the own JavaScript engine (Script.IL) instead of Jint.</summary>
    protected virtual bool OwnScriptEngine => false;

    /// <summary>Clicks a button of the page as a person does (a trusted click with user activation).</summary>
    protected virtual Task Click(IPage page, string selector) => page.ClickAsync(selector);

    private const string LoginPage = """
        <!DOCTYPE html>
        <html><head><title>Passkey sign-in</title></head>
        <body>
        <p id="status">Waiting</p>
        <button id="register" onclick="window.done = register()">Register</button>
        <button id="signin" onclick="window.done = signIn('preferred')">Sign in</button>
        <script>
          const b64 = (b) => btoa(String.fromCharCode(...new Uint8Array(b)));
          const show = (text) => { document.getElementById('status').textContent = text; return text; };
          async function register() {
            try {
              const cred = await navigator.credentials.create({ publicKey: { rp: { id: 'localhost', name: 'Local' },
                user: { id: new Uint8Array([1, 2, 3, 4]), name: 'anna', displayName: 'Anna' }, challenge: new Uint8Array([9, 9, 9]),
                pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
                authenticatorSelection: { residentKey: 'required', userVerification: 'required' } } });
              return show('Registered ' + b64(cred.rawId));
            } catch (e) { return show('Registration failed: ' + e.name); }
          }
          async function signIn(userVerification) {
            try {
              const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([7, 7]), rpId: 'localhost', userVerification } });
              return show('Signed in ' + b64(a.rawId) + ' as ' + b64(a.response.userHandle));
            } catch (e) { return show('Sign-in failed: ' + e.name); }
          }
        </script>
        </body></html>
        """;

    private LocalHttpServer _http = null!;
    private RecordingEngineConnection _engine = null!;
    private CdpServer _server = null!;

    public async ValueTask InitializeAsync()
    {
        _http = LocalHttpServer.Respond(_ => LocalHttpServer.Response("HTTP/1.1 200 OK", LoginPage, ("Content-Type", "text/html; charset=utf-8")));
        _engine = new RecordingEngineConnection(HeadlessEngine.Start(ownScriptEngine: OwnScriptEngine));
        _server = await CdpServer.StartAsync(_engine, new CdpServerOptions { Port = 0, Width = 320, Height = 240 });
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync();
        await _engine.DisposeAsync();
        await _http.DisposeAsync();
    }

    [Fact]
    public async Task A_virtual_authenticator_registers_and_signs_in_and_without_user_verification_a_required_sign_in_fails()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var context = Assert.Single(browser.Contexts);
        var page = await context.NewPageAsync();
        var session = await context.NewCDPSessionAsync(page);
        var events = new List<(string Method, JsonElement Parameters)>();
        session.Event("WebAuthn.credentialAdded").OnEvent += (_, e) => events.Add(("added", e!.Value));
        session.Event("WebAuthn.credentialAsserted").OnEvent += (_, e) => events.Add(("asserted", e!.Value));
        await session.SendAsync("WebAuthn.enable");
        var authenticatorId = (await session.SendAsync("WebAuthn.addVirtualAuthenticator", new Dictionary<string, object>
        {
            ["options"] = new Dictionary<string, object>
            {
                ["protocol"] = "ctap2", ["transport"] = "internal", ["hasResidentKey"] = true, ["hasUserVerification"] = true,
                ["isUserVerified"] = true, ["automaticPresenceSimulation"] = true,
            },
        }))!.Value.GetProperty("authenticatorId").GetString()!;
        var byId = new Dictionary<string, object> { ["authenticatorId"] = authenticatorId };
        await page.GotoAsync($"http://localhost:{_http.Port}/login.html");

        // Register: the page gets the credential, getCredentials holds it with the user handle, credentialAdded told about it.
        await Click(page, "#register");
        var registered = await page.EvaluateAsync<string>("() => window.done");
        Assert.StartsWith("Registered ", registered, StringComparison.Ordinal);
        var credentialId = registered["Registered ".Length..];
        var credential = Assert.Single((await session.SendAsync("WebAuthn.getCredentials", byId))!.Value.GetProperty("credentials").EnumerateArray());
        Assert.Equal(credentialId, credential.GetProperty("credentialId").GetString());
        Assert.Equal("localhost", credential.GetProperty("rpId").GetString());
        Assert.True(credential.GetProperty("isResidentCredential").GetBoolean());
        Assert.Equal("AQIDBA==", credential.GetProperty("userHandle").GetString());
        Assert.Equal(0, credential.GetProperty("signCount").GetInt32());
        using (var key = ECDsa.Create())
        {
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(credential.GetProperty("privateKey").GetString()!), out _);
            Assert.Equal(256, key.KeySize);
        }

        // Sign in with the passkey (no allow list): the counter goes up, credentialAsserted names the credential.
        await Click(page, "#signin");
        Assert.Equal($"Signed in {credentialId} as AQIDBA==", await page.EvaluateAsync<string>("() => window.done"));
        var asserted = (await session.SendAsync("WebAuthn.getCredential", new Dictionary<string, object>
        {
            ["authenticatorId"] = authenticatorId, ["credentialId"] = credentialId,
        }))!.Value.GetProperty("credential");
        Assert.Equal(1, asserted.GetProperty("signCount").GetInt32());
        Assert.Equal(["added", "asserted"], events.Select(e => e.Method));
        Assert.All(events, e => Assert.Equal(authenticatorId, e.Parameters.GetProperty("authenticatorId").GetString()));
        Assert.All(events, e => Assert.Equal(credentialId, e.Parameters.GetProperty("credential").GetProperty("credentialId").GetString()));

        // Without user verification a sign-in that requires it fails; one that only prefers it still works.
        await session.SendAsync("WebAuthn.setUserVerified", new Dictionary<string, object> { ["authenticatorId"] = authenticatorId, ["isUserVerified"] = false });
        Assert.Equal("Sign-in failed: NotAllowedError", await page.EvaluateAsync<string>("() => signIn('required')"));
        Assert.StartsWith("Signed in ", await page.EvaluateAsync<string>("() => signIn('preferred')"), StringComparison.Ordinal);

        // Without the credential there is nothing to sign in with; after WebAuthn.disable the page gets NotAllowedError as before.
        await session.SendAsync("WebAuthn.clearCredentials", byId);
        Assert.Equal(0, (await session.SendAsync("WebAuthn.getCredentials", byId))!.Value.GetProperty("credentials").GetArrayLength());
        Assert.Equal("Sign-in failed: NotAllowedError", await page.EvaluateAsync<string>("() => signIn('preferred')"));
        await session.SendAsync("WebAuthn.disable");
        Assert.Equal("Registration failed: NotAllowedError", await page.EvaluateAsync<string>("() => register()"));
    }

    [Fact]
    public async Task An_added_credential_signs_in_an_unknown_authenticator_is_an_error_and_without_presence_the_operation_waits_for_its_timeout()
    {
        using var playwright = await Playwright.CreateAsync();
        await using var browser = await playwright.Chromium.ConnectOverCDPAsync($"http://127.0.0.1:{_server.Port}");
        var context = Assert.Single(browser.Contexts);
        var page = await context.NewPageAsync();
        var session = await context.NewCDPSessionAsync(page);
        var options = new Dictionary<string, object>
        {
            ["options"] = new Dictionary<string, object> { ["protocol"] = "ctap2", ["transport"] = "usb", ["hasResidentKey"] = true },
        };
        var notEnabled = await Assert.ThrowsAsync<PlaywrightException>(() => session.SendAsync("WebAuthn.addVirtualAuthenticator", options));
        Assert.Contains("has not been enabled", notEnabled.Message, StringComparison.Ordinal);
        await session.SendAsync("WebAuthn.enable");
        var authenticatorId = (await session.SendAsync("WebAuthn.addVirtualAuthenticator", options))!.Value.GetProperty("authenticatorId").GetString()!;
        var unknown = await Assert.ThrowsAsync<PlaywrightException>(() => session.SendAsync("WebAuthn.getCredentials",
            new Dictionary<string, object> { ["authenticatorId"] = "nope" }));
        Assert.Contains("Could not find a virtual authenticator", unknown.Message, StringComparison.Ordinal);

        // A resident credential added with its PKCS#8 key: the page signs in with it.
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        await session.SendAsync("WebAuthn.addCredential", new Dictionary<string, object>
        {
            ["authenticatorId"] = authenticatorId,
            ["credential"] = new Dictionary<string, object>
            {
                ["credentialId"] = "AAECAw==", ["isResidentCredential"] = true, ["rpId"] = "localhost",
                ["privateKey"] = Convert.ToBase64String(key.ExportPkcs8PrivateKey()), ["userHandle"] = "BQY=", ["signCount"] = 5,
            },
        });
        await page.GotoAsync($"http://localhost:{_http.Port}/login.html");
        Assert.Equal("Signed in AAECAw== as BQY=", await page.EvaluateAsync<string>("() => signIn('discouraged')"));

        // Nobody touches the authenticator: the sign-in ends with the page's timeout.
        await session.SendAsync("WebAuthn.setAutomaticPresenceSimulation", new Dictionary<string, object>
        {
            ["authenticatorId"] = authenticatorId, ["enabled"] = false,
        });
        Assert.Equal("NotAllowedError", await page.EvaluateAsync<string>("""
            () => navigator.credentials.get({ publicKey: { challenge: new Uint8Array([1]), rpId: 'localhost', timeout: 300 } })
              .then(() => 'resolved', e => e.name)
            """));
        await session.SendAsync("WebAuthn.removeVirtualAuthenticator", new Dictionary<string, object> { ["authenticatorId"] = authenticatorId });
    }
}

/// <summary>The virtual authenticator's tests (#1428) with the pages on the own JavaScript engine (Script.IL, #1494).</summary>
public sealed class PlaywrightWebAuthnOwnEngineTests : PlaywrightWebAuthnTests
{
    protected override bool OwnScriptEngine => true;

    /// <summary>
    /// The same trusted click, at the middle of the button's box. Playwright's ClickAsync first checks in its own isolated
    /// world that the element is visible, enabled and stable, and that check does not finish on the own engine yet (its
    /// geometry in the page's world does: getBoundingClientRect below); the mouse input is the same CDP input either way.
    /// </summary>
    protected override async Task Click(IPage page, string selector)
    {
        var box = await page.EvaluateAsync<double[]>(
            "(s) => { const r = document.querySelector(s).getBoundingClientRect(); return [r.x + r.width / 2, r.y + r.height / 2]; }", selector);
        await page.Mouse.ClickAsync((float)box[0], (float)box[1]);
    }
}
