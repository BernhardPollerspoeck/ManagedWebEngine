using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ManagedWebEngine.Auth;
using ManagedWebEngine.Css.AngleSharp;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Layout.Block;
using ManagedWebEngine.Layout.Inline;
using ManagedWebEngine.Layout.Paint;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.TestDoubles;
using ManagedWebEngine.Text.HarfBuzz;
using ManagedWebEngine.Text.Unicode;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// WebAuthn (#1386) end to end: a real page on https://login.example.com calls navigator.credentials, the engine checks
/// the RP ID and builds the client data, and the host answers with the web view core's mapping onto the software
/// authenticator. The test verifies the attestation object and the signatures itself.
/// </summary>
public sealed class WebAuthnTests
{
    private const string Helpers = """
        const log = (...a) => console.log(a.join(' '));
        const b64u = (b) => { let s = ''; for (const x of new Uint8Array(b)) s += String.fromCharCode(x); return btoa(s).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, ''); };
        const name = (p) => p.then(() => 'resolved', (e) => e.name);
        const user = { id: new Uint8Array([1, 2, 3, 4]), name: 'anna', displayName: 'Anna' };
        const es256 = [{ type: 'public-key', alg: -7 }];
        const hold = () => console.log('hold');
        """;

    [Fact]
    public async Task Register_then_sign_in_with_and_without_allow_credentials_verifies_with_the_returned_public_key()
    {
        var authenticator = new SoftwareAuthenticator();
        var (log, _) = await Run("""
            const cred = await navigator.credentials.create({ publicKey: { rp: { id: 'example.com', name: 'Example' }, user,
              challenge: new Uint8Array([9, 9, 9]), pubKeyCredParams: es256, authenticatorSelection: { residentKey: 'required' },
              extensions: { credProps: true } } });
            log('created', cred.type, cred.id === b64u(cred.rawId), cred.authenticatorAttachment, JSON.stringify(cred.getClientExtensionResults()),
              cred.response.getTransports().join(','), cred.response.getPublicKeyAlgorithm(), cred instanceof PublicKeyCredential,
              cred.response instanceof AuthenticatorAttestationResponse);
            log('att', b64u(cred.rawId), b64u(cred.response.attestationObject), b64u(cred.response.getPublicKey()),
              b64u(cred.response.getAuthenticatorData()), b64u(cred.response.clientDataJSON));
            for (const allow of [[{ type: 'public-key', id: cred.rawId }], []]) {
              const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([7, allow.length]), rpId: 'example.com', allowCredentials: allow } });
              log('assert', b64u(a.rawId), b64u(a.response.authenticatorData), b64u(a.response.signature), b64u(a.response.clientDataJSON),
                a.response.userHandle === null ? 'null' : b64u(a.response.userHandle));
            }
            """, authenticator);

        Assert.Equal("created public-key true platform {\"credProps\":{\"rk\":true}} internal -7 true true", log[0]);
        var parts = log[1].Split(' ');
        var rawId = FromBase64Url(parts[1]);

        // The attestation object: fmt none, authData with the RP ID hash, the flags, the credential ID and the COSE key.
        var attestation = Assert.IsType<CborMap>(Cbor.Decode(FromBase64Url(parts[2])));
        Assert.Equal("none", attestation.Get("fmt"));
        Assert.Empty(Assert.IsType<CborMap>(attestation.Get("attStmt")));
        var authData = Assert.IsType<byte[]>(attestation.Get("authData"));
        Assert.Equal(authData, FromBase64Url(parts[4]));
        var parsed = AuthenticatorData.Parse(authData);
        Assert.Equal(SHA256.HashData("example.com"u8), parsed.RpIdHash);
        Assert.Equal(AuthenticatorData.UserPresent | AuthenticatorData.UserVerified | AuthenticatorData.AttestedCredentialData, parsed.Flags);
        Assert.Equal(rawId, parsed.CredentialId);
        Assert.Equal(-7L, parsed.CredentialPublicKey!.Get(3));
        Assert.Equal("""{"type":"webauthn.create","challenge":"CQkJ","origin":"https://login.example.com","crossOrigin":false}""",
            Encoding.UTF8.GetString(FromBase64Url(parts[5])));

        // Both assertions verify with the public key the page got (SubjectPublicKeyInfo); the user handle comes back.
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(FromBase64Url(parts[3]), out _);
        for (var i = 2; i <= 3; i++)
        {
            var assertion = log[i].Split(' ');
            Assert.Equal("assert", assertion[0]);
            Assert.Equal(rawId, FromBase64Url(assertion[1]));
            var data = FromBase64Url(assertion[2]);
            var clientData = FromBase64Url(assertion[4]);
            Assert.True(key.VerifyData((byte[])[.. data, .. SHA256.HashData(clientData)], FromBase64Url(assertion[3]), HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence));
            Assert.Equal(SHA256.HashData("example.com"u8), data[..32]);
            Assert.Contains("\"type\":\"webauthn.get\"", Encoding.UTF8.GetString(clientData), StringComparison.Ordinal);
            Assert.Equal("AQIDBA", assertion[5]);
        }

        Assert.Equal(2u, authenticator.Credentials[0].SignCount);
        var discoverable = Assert.IsType<GetAssertionRequest>(authenticator.Requests[^1]);
        Assert.Empty(discoverable.AllowCredentials);

        // The clientDataJSON itself reaches the authenticator too (#1387: webauthn.dll hashes it itself).
        Assert.Equal(FromBase64Url(parts[5]), Assert.IsType<MakeCredentialRequest>(authenticator.Requests[0]).ClientDataJson);
        Assert.Equal(FromBase64Url(log[3].Split(' ')[4]), discoverable.ClientDataJson);
    }

    [Fact]
    public async Task The_rp_id_must_be_the_host_or_a_registrable_suffix_of_it_and_http_pages_have_no_webauthn()
    {
        var authenticator = new SoftwareAuthenticator();
        var (log, requests) = await Run("""
            const create = (id) => name(navigator.credentials.create({ publicKey: { rp: { id, name: 'X' }, user, challenge: new Uint8Array(1), pubKeyCredParams: es256 } }));
            log('rp', await create(undefined), await create('example.com'), await create('login.example.com'), await create('other.com'),
              await create('com'), await create('xample.com'));
            log('get', await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1), rpId: 'other.com' } })));
            """, authenticator);

        Assert.Equal(["rp resolved resolved resolved SecurityError SecurityError SecurityError", "get SecurityError"], log);
        Assert.Equal(["login.example.com", "example.com", "login.example.com"],
            requests.OfType<WebAuthnRequested>().Select(r => r.RpId));

        var (plain, _) = await Run("""
            log(typeof navigator.credentials, typeof PublicKeyCredential, isSecureContext);
            """, authenticator, "http://login.example.com/");
        Assert.Equal(["undefined undefined false"], plain);
    }

    [Fact]
    public async Task A_permissions_policy_without_the_publickey_credentials_features_rejects_create_and_get_before_the_authenticator()
    {
        // #1425: the Permissions-Policy header disables both features in the page; the host is never asked.
        var (log, requests) = await Run("""
            log(document.featurePolicy.allowsFeature('publickey-credentials-create'), document.featurePolicy.allowsFeature('publickey-credentials-get'));
            log('create', await name(navigator.credentials.create({ publicKey: { rp: { name: 'X' }, user, challenge: new Uint8Array(1), pubKeyCredParams: es256 } })));
            log('get', await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1) } })));
            """, new SoftwareAuthenticator(), permissionsPolicy: "publickey-credentials-create=(), publickey-credentials-get=()");

        Assert.Equal(["false false", "create NotAllowedError", "get NotAllowedError"], log);
        Assert.DoesNotContain(requests, r => r is WebAuthnRequested);
    }

    [Fact]
    public async Task A_cross_site_iframe_with_the_allow_attribute_registers_and_signs_in_with_cross_origin_client_data_and_without_it_is_refused()
    {
        // #1426: https://top.example.org embeds https://login.example.com; with allow the frame registers (after a click into
        // it, the user activation create needs there; a click outside it does not count) and signs in for its own RP ID, the
        // client data names the top origin.
        const string frameScript = """
            log('policy', document.featurePolicy.allowsFeature('publickey-credentials-create'), document.featurePolicy.allowsFeature('publickey-credentials-get'));
            const options = { publicKey: { rp: { id: 'example.com', name: 'Example' }, user, challenge: new Uint8Array([9, 9, 9]), pubKeyCredParams: es256 } };
            log('no activation', await name(navigator.credentials.create(options)));
            log('top rp', await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1), rpId: 'top.example.org' } })));
            // A click in the embedding page, outside the frame, does not activate the cross-origin frame (as in Chrome).
            const pressed = new Promise((resolve) => addEventListener('message', (e) => { if (e.data === 'pressed') resolve(); }));
            console.log('click outside');
            await pressed;
            log('outside click', await name(navigator.credentials.create(options)));
            const clicked = new Promise((resolve) => { document.body.onclick = () => resolve(); });
            document.body.style.height = '100px';
            console.log('click');
            await clicked;
            const cred = await navigator.credentials.create(options);
            log('created', b64u(cred.response.clientDataJSON), b64u(cred.response.getPublicKey()));
            const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([7]), rpId: 'example.com', allowCredentials: [{ type: 'public-key', id: cred.rawId }] } });
            log('assert', b64u(a.response.authenticatorData), b64u(a.response.signature), b64u(a.response.clientDataJSON));
            """;
        var authenticator = new SoftwareAuthenticator();
        var (log, requests) = await Run(frameScript, authenticator,
            embedder: """
                <iframe src="https://login.example.com/" allow="publickey-credentials-create; publickey-credentials-get"></iframe>
                <div style="height:100px"></div>
                <script>addEventListener('mousedown', () => frames[0].postMessage('pressed', '*'));</script>
                """);

        Assert.Equal(["policy true true", "no activation NotAllowedError", "top rp SecurityError", "outside click NotAllowedError"], log[..4]);
        var created = log[4].Split(' ');
        Assert.Equal("""{"type":"webauthn.create","challenge":"CQkJ","origin":"https://login.example.com","crossOrigin":true,"topOrigin":"https://top.example.org"}""",
            Encoding.UTF8.GetString(FromBase64Url(created[1])));
        var assertion = log[5].Split(' ');
        var clientData = FromBase64Url(assertion[3]);
        Assert.Equal("""{"type":"webauthn.get","challenge":"Bw","origin":"https://login.example.com","crossOrigin":true,"topOrigin":"https://top.example.org"}""",
            Encoding.UTF8.GetString(clientData));
        var data = FromBase64Url(assertion[1]);
        Assert.Equal(SHA256.HashData("example.com"u8), data[..32]);
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(FromBase64Url(created[2]), out _);
        Assert.True(key.VerifyData((byte[])[.. data, .. SHA256.HashData(clientData)], FromBase64Url(assertion[2]), HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));
        // The host is asked for the frame's origin and RP ID (the Windows dialog names them).
        Assert.All(requests.OfType<WebAuthnRequested>(), r => Assert.Equal(("https://login.example.com", "example.com"), (r.Origin, r.RpId)));
        Assert.Equal(2, requests.OfType<WebAuthnRequested>().Count());

        // Without allow: NotAllowedError for both, and the host is never asked.
        var (plain, plainRequests) = await Run("""
            log('create', await name(navigator.credentials.create({ publicKey: { rp: { name: 'X' }, user, challenge: new Uint8Array(1), pubKeyCredParams: es256 } })));
            log('get', await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1) } })));
            """, new SoftwareAuthenticator(), embedder: """<iframe src="https://login.example.com/"></iframe>""");
        Assert.Equal(["create NotAllowedError", "get NotAllowedError"], plain);
        Assert.DoesNotContain(plainRequests, r => r is WebAuthnRequested);
    }

    [Fact]
    public async Task Exclusion_abort_timeout_a_second_request_and_a_missing_authenticator_reject_with_their_dom_exceptions()
    {
        var authenticator = new SoftwareAuthenticator();
        var (log, requests) = await Run("""
            const options = (extra) => ({ publicKey: { rp: { name: 'X' }, user, challenge: new Uint8Array(1), pubKeyCredParams: es256, ...extra } });
            const cred = await navigator.credentials.create(options({}));
            log('excluded', await name(navigator.credentials.create(options({ excludeCredentials: [{ type: 'public-key', id: cred.rawId }] }))));
            log('unsupported', await name(navigator.credentials.create(options({ pubKeyCredParams: [{ type: 'public-key', alg: -257 }] }))));
            log('other type', await name(navigator.credentials.create({ password: {} })), await name(navigator.credentials.store(cred)));
            log('uvpaa', await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable(),
              await PublicKeyCredential.isConditionalMediationAvailable());
            hold();
            const controller = new AbortController();
            const aborted = name(navigator.credentials.create({ ...options({}), signal: controller.signal }));
            const second = await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1) } }));
            controller.abort();
            log('abort', await aborted, second);
            log('timeout', await name(navigator.credentials.create(options({ timeout: 300 }))));
            const early = new AbortController();
            early.abort();
            log('aborted before', await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1) }, signal: early.signal })));
            """, authenticator, until: () => authenticator.Cancelled == 2);

        Assert.Equal([
            "excluded InvalidStateError", "unsupported NotSupportedError", "other type NotSupportedError NotSupportedError",
            "uvpaa true false", "abort AbortError NotAllowedError", "timeout NotAllowedError", "aborted before AbortError",
        ], log);
        Assert.Equal(2, authenticator.Cancelled);
        Assert.Equal(2, requests.OfType<WebAuthnCancelled>().Count());

        var (none, _) = await Run("""
            log(await name(navigator.credentials.create({ publicKey: { rp: { name: 'X' }, user, challenge: new Uint8Array(1), pubKeyCredParams: es256 } })),
              await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable());
            """, null);
        Assert.Equal(["NotAllowedError false"], none);
    }

    [Fact]
    public async Task Parse_creation_options_from_json_and_to_json_round_trip_a_simplewebauthn_server_response()
    {
        // The shape of SimpleWebAuthn's generateRegistrationOptions and generateAuthenticationOptions (server v13).
        var (log, _) = await Run("""
            const unb = (t) => PublicKeyCredential.parseRequestOptionsFromJSON({ challenge: t }).challenge;
            const json = { challenge: 'h0bX7Lz2y9kQ-_3eWq1t', rp: { name: 'Example', id: 'example.com' },
              user: { id: 'dXNlci0xMjM', name: 'anna@example.com', displayName: 'Anna' },
              pubKeyCredParams: [{ alg: -8, type: 'public-key' }, { alg: -7, type: 'public-key' }, { alg: -257, type: 'public-key' }],
              timeout: 60000, attestation: 'none', excludeCredentials: [],
              authenticatorSelection: { residentKey: 'preferred', userVerification: 'preferred', requireResidentKey: false },
              extensions: { credProps: true }, hints: [] };
            const options = PublicKeyCredential.parseCreationOptionsFromJSON(json);
            log('parsed', options.challenge instanceof ArrayBuffer, b64u(options.challenge) === json.challenge, new TextDecoder().decode(options.user.id),
              options.rp.id, options.pubKeyCredParams.length);
            const cred = await navigator.credentials.create({ publicKey: options });
            const out = JSON.parse(JSON.stringify(cred));
            log('json', Object.keys(out).sort().join(','), Object.keys(out.response).sort().join(','), out.id === out.rawId, out.type,
              out.response.publicKeyAlgorithm, JSON.stringify(out.clientExtensionResults), out.response.transports.join(','));
            log('challenge', JSON.parse(new TextDecoder().decode(unb(out.response.clientDataJSON))).challenge === json.challenge);
            const request = PublicKeyCredential.parseRequestOptionsFromJSON({ challenge: 'AAEC', rpId: 'example.com', timeout: 60000,
              allowCredentials: [{ id: out.id, type: 'public-key', transports: ['internal'] }], userVerification: 'preferred' });
            const assertion = (await navigator.credentials.get({ publicKey: request })).toJSON();
            log('assertion', Object.keys(assertion.response).sort().join(','), assertion.id === out.id, assertion.authenticatorAttachment);
            let bad = 'no error';
            try { PublicKeyCredential.parseCreationOptionsFromJSON({ ...json, challenge: 'not base64url!' }); } catch (e) { bad = e.name; }
            log('bad', bad);
            """, new SoftwareAuthenticator());

        Assert.Equal([
            "parsed true true user-123 example.com 3",
            "json authenticatorAttachment,clientExtensionResults,id,rawId,response,type "
            + "attestationObject,authenticatorData,clientDataJSON,publicKey,publicKeyAlgorithm,transports true public-key -7 {\"credProps\":{\"rk\":true}} internal",
            "challenge true",
            "assertion authenticatorData,clientDataJSON,signature,userHandle true platform",
            "bad EncodingError",
        ], log);
    }

    [Fact]
    public async Task A_conditional_get_waits_until_a_passkey_is_chosen_in_the_focused_webauthn_field_and_abort_or_a_modal_get_cancel_it()
    {
        // #1427: the host lists the passkeys when the webauthn field gets the focus and completes the get with the first one.
        var authenticator = new SoftwareAuthenticator { ListsCredentials = true };
        var (log, requests) = await Run("""
            const field = document.createElement('input');
            field.setAttribute('autocomplete', 'username webauthn');
            document.body.append(field);
            const cred = await navigator.credentials.create({ publicKey: { rp: { id: 'example.com', name: 'Example' }, user,
              challenge: new Uint8Array(1), pubKeyCredParams: es256, authenticatorSelection: { residentKey: 'required' } } });
            log('cma', await PublicKeyCredential.isConditionalMediationAvailable());
            let settled = false;
            const pending = navigator.credentials.get({ mediation: 'conditional', publicKey: { challenge: new Uint8Array([4, 2]), rpId: 'example.com' } });
            pending.then(() => settled = true, () => settled = true);
            // A round trip to the host after the request: it still waits.
            const uvpaa = await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable();
            log('pending', settled, uvpaa);
            field.focus();
            const a = await pending;
            log('assert', a.id === cred.id, b64u(a.response.authenticatorData), b64u(a.response.signature), b64u(a.response.clientDataJSON),
              b64u(a.response.userHandle), b64u(cred.response.getPublicKey()));
            field.blur();
            const controller = new AbortController();
            const aborted = name(navigator.credentials.get({ mediation: 'conditional', publicKey: { challenge: new Uint8Array(1) }, signal: controller.signal }));
            controller.abort();
            log('abort', await aborted);
            const replaced = name(navigator.credentials.get({ mediation: 'conditional', publicKey: { challenge: new Uint8Array(1) } }));
            const modal = await name(navigator.credentials.get({ publicKey: { challenge: new Uint8Array(1), rpId: 'example.com' } }));
            log('modal', await replaced, modal);
            log('create', await name(navigator.credentials.create({ mediation: 'conditional', publicKey: {} })));
            // A request no passkey matches: each new focus of the field reports it again, the host offers nothing.
            const later = new AbortController();
            const unmatched = name(navigator.credentials.get({ mediation: 'conditional', signal: later.signal,
              publicKey: { challenge: new Uint8Array(1), rpId: 'example.com', allowCredentials: [{ type: 'public-key', id: new Uint8Array([9]) }] } }));
            // Two animation frames: the frame after the focus change has run, so its field report has been sent.
            const frames = () => new Promise((r) => requestAnimationFrame(() => requestAnimationFrame(r)));
            field.focus();
            await frames();
            field.blur();
            await frames();
            field.focus();
            await frames();
            later.abort();
            log('refocus', await unmatched);
            """, authenticator);

        Assert.Equal("cma true", log[0]);
        Assert.Equal("pending false true", log[1]);
        Assert.Equal("offered anna Anna", log[2]);
        var parts = log[3].Split(' ');
        Assert.Equal("true", parts[1]);
        var data = FromBase64Url(parts[2]);
        var clientData = FromBase64Url(parts[4]);
        Assert.Equal("""{"type":"webauthn.get","challenge":"BAI","origin":"https://login.example.com","crossOrigin":false}""",
            Encoding.UTF8.GetString(clientData));
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(FromBase64Url(parts[6]), out _);
        Assert.True(key.VerifyData((byte[])[.. data, .. SHA256.HashData(clientData)], FromBase64Url(parts[3]), HashAlgorithmName.SHA256,
            DSASignatureFormat.Rfc3279DerSequence));
        Assert.Equal("AQIDBA", parts[5]);
        Assert.Equal(["abort AbortError", "modal AbortError resolved", "create NotSupportedError", "offered ", "offered ", "refocus AbortError"], log[4..]);

        // The conditional gets went to the host as such, the field with the RP ID once per focus (the unmatched one's twice); the
        // aborted, the replaced and the unmatched one were cancelled.
        var conditional = requests.OfType<WebAuthnRequested>().Where(r => r.Conditional).ToList();
        Assert.Equal(4, conditional.Count);
        Assert.All(conditional, r => Assert.Equal(WebAuthnOperation.Get, r.Operation));
        var reports = requests.OfType<WebAuthnFieldFocused>().ToList();
        Assert.Equal([conditional[0].RequestId, conditional[3].RequestId, conditional[3].RequestId], reports.Select(r => r.RequestId));
        var focused = reports[0];
        Assert.Equal("example.com", focused.RpId);
        Assert.Equal("username webauthn", focused.Field.Autocomplete);
        Assert.Equal([conditional[1].RequestId, conditional[2].RequestId, conditional[3].RequestId],
            requests.OfType<WebAuthnCancelled>().Select(c => c.RequestId));
    }

    /// <summary>
    /// Opens <paramref name="url"/> with <paramref name="script"/> in an async function and answers its WebAuthn requests with
    /// <paramref name="authenticator"/> as the web view core does, until the page logs "end" and <paramref name="until"/> holds.
    /// <c>hold()</c> makes the authenticator wait from then on (for abort and timeout). With <paramref name="embedder"/> the page
    /// opens https://top.example.org/ with that markup, which embeds the script's page (#1426); <c>console.log('click')</c>
    /// clicks at (10, 10), into the frame, <c>console.log('click outside')</c> at (10, 200), below it.
    /// </summary>
    private static async Task<(List<string> Log, List<EngineMessage> Requests)> Run(string script, SoftwareAuthenticator? authenticator,
        string url = "https://login.example.com/", Func<bool>? until = null, string? permissionsPolicy = null, string? embedder = null)
    {
        if (embedder is not null)
        {
            url = "https://top.example.org/";
        }

        var html = "<!DOCTYPE html><script>" + Helpers + "\n(async () => { try {\n" + script
            + "\n} catch (e) { log('failed', e && e.name, e && e.message); } log('end'); })();</script>";
        var services = Fakes.Services() with
        {
            Http = new OnePage(html, permissionsPolicy, embedder is null ? null : "<!DOCTYPE html><body style=\"margin:0\">" + embedder),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        };
        if (embedder is not null)
        {
            // The click into the cross-site iframe (#1426) needs its box: the real style, layout and paint phase.
            services = services with
            {
                CssParser = new AngleSharpCssParser(),
                StyleEngine = parser => new AngleSharpStyleEngine(parser),
                Fonts = new HarfBuzzFontSystem(useSystemFonts: false),
                Shaper = pageFonts => new HarfBuzzTextShaper(pageFonts),
                LineBreaker = new UnicodeLineBreaker(),
                Layout = layout => new LayoutEngine(layout),
                FormattingContexts = new FormattingContextSet(new BlockFormattingContext(), new InlineFormattingContext(),
                    new BlockFormattingContext(), new BlockFormattingContext(), new BlockFormattingContext()),
                PaintPhase = new PaintPhase(),
            };
        }

        await using var connection = InProcessEngine.Start(services);
        var token = TestContext.Current.CancellationToken;
        var page = new PageId(1);
        await connection.SendAsync(new CreatePage(page, 400, 300, 1), token);
        await connection.SendAsync(new Navigate(page, new NavigationId(1), url), token);
        var log = new List<string>();
        var requests = new List<EngineMessage>();
        var operations = new ConcurrentDictionary<long, CancellationTokenSource>();
        var waiting = new ConcurrentDictionary<long, WebAuthnRequested>();
        var ended = false;
        var (clickDue, loaded) = (false, false);
        int? clickY = null;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        await using var messages = connection.ReadMessagesAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
        Task<bool>? next = null;
        while (!ended || !(until?.Invoke() ?? true))
        {
            next ??= messages.MoveNextAsync().AsTask();
            if (ended && await Task.WhenAny(next, Task.Delay(20, timeout.Token)) != next)
            {
                continue;
            }

            try
            {
                if (!await next)
                {
                    break;
                }
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                break;
            }

            next = null;
            var message = messages.Current;
            Assert.IsNotType<EngineFault>(message);
            switch (message)
            {
                case FrameReady frame:
                    await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), token);
                    break;
                case ConsoleMessage { Text: "end" }:
                    ended = true;
                    break;
                case ConsoleMessage { Text: "click" }:
                    (clickDue, clickY) = (true, 10);
                    break;
                case ConsoleMessage { Text: "click outside" }:
                    (clickDue, clickY) = (true, 200);
                    break;
                case LoadStateChanged { State: LoadState.Complete }:
                    loaded = true;
                    break;
                case ConsoleMessage { Text: "hold" }:
                    authenticator!.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    break;
                case ConsoleMessage console:
                    log.Add(console.Text);
                    break;
                case WebAuthnRequested { Conditional: true } conditional:
                    // #1427: waits, as in the web view core, for the webauthn field.
                    requests.Add(conditional);
                    waiting[conditional.RequestId] = conditional;
                    break;
                case WebAuthnFieldFocused focused:
                    requests.Add(focused);
                    if (waiting.TryGetValue(focused.RequestId, out var pending))
                    {
                        var passkeys = await WebViewCore.ListPasskeys(authenticator, pending, token);
                        log.Add("offered " + string.Join(",", passkeys.Select(p => p.UserName + " " + p.DisplayName)));
                        if (passkeys.Count > 0)
                        {
                            waiting.TryRemove(focused.RequestId, out _);
                            await connection.SendAsync(await WebViewCore.WebAuthnAnswer(authenticator, pending with
                            {
                                Credentials = [new WebAuthnCredentialDescriptor(passkeys[0].CredentialId, WebAuthnTransports.Internal)],
                            }, token), token);
                        }
                    }

                    break;
                case WebAuthnRequested request:
                    requests.Add(request);
                    var cancel = new CancellationTokenSource();
                    operations[request.RequestId] = cancel;
                    _ = Task.Run(async () =>
                    {
                        var answer = await WebViewCore.WebAuthnAnswer(authenticator, request, cancel.Token);
                        if (!cancel.IsCancellationRequested)
                        {
                            await connection.SendAsync(answer, token);
                        }
                    }, token);
                    break;
                case WebAuthnCancelled cancelled:
                    requests.Add(cancelled);
                    waiting.TryRemove(cancelled.RequestId, out _);
                    if (operations.TryRemove(cancelled.RequestId, out var operation))
                    {
                        await operation.CancelAsync();
                    }

                    break;
            }

            if (clickDue && loaded)
            {
                // The clicks of the cross-site frame test, once the page (and so the iframe) is laid out.
                clickDue = false;
                await connection.SendAsync(new PointerInput(page, PointerAction.Down, 10, clickY!.Value, MouseButton.Left, MouseButtons.Left, Modifiers.None, 1), token);
                await connection.SendAsync(new PointerInput(page, PointerAction.Up, 10, clickY.Value, MouseButton.Left, MouseButtons.None, Modifiers.None, 2), token);
            }
        }

        Assert.True(ended && (until?.Invoke() ?? true), $"The page did not finish ({ended}, {authenticator?.Cancelled}, {string.Join(",", requests.Select(r => r.GetType().Name))}): " + string.Join(" | ", log));
        return (log, requests);
    }

    private static byte[] FromBase64Url(string text)
    {
        var base64 = text.Replace('-', '+').Replace('_', '/');
        return Convert.FromBase64String(base64.PadRight(base64.Length + (4 - base64.Length % 4) % 4, '='));
    }

    /// <summary>The page for every URL; with <paramref name="embedder"/>, that one for https://top.example.org.</summary>
    private sealed class OnePage(string html, string? permissionsPolicy = null, string? embedder = null) : Net.IHttpTransport
    {
        public Task<Net.HttpResponse> SendAsync(Net.HttpRequest request, CancellationToken cancellationToken)
        {
            var body = embedder is not null && request.Url.Host == "top.example.org" ? embedder : html;
            var headers = new Net.HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            if (permissionsPolicy is not null)
            {
                headers.Add("Permissions-Policy", permissionsPolicy);
            }

            return Task.FromResult(new Net.HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = Net.HttpProtocol.Http11,
                Body = new MemoryStream(Encoding.UTF8.GetBytes(body)),
            });
        }
    }
}
