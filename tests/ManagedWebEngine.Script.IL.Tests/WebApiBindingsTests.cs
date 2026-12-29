using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Web Crypto, the Permissions API, the async Clipboard API, the Fullscreen API and WebAuthn of a realm with a document in a
/// secure context (#1575): the JavaScript Jint runs (Script.Bindings) on the own engine's native operations.
/// </summary>
public sealed class WebApiBindingsTests
{
    private readonly TestHost _host = new();

    private string Run(string script, bool secure = true)
    {
        var href = secure ? "https://example.test/page.html" : "http://example.test/page.html";
        var url = Url.TryParse(href, null, out var parsed) ? parsed! : throw new InvalidOperationException();
        var realm = new ILScriptEngine().CreateRealm(new ScriptRealmOptions(url.Href, _host) { Document = new Document(url), SecureContext = secure });
        _host.Lines.Clear();
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        _host.RunEventLoop(realm);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void GetRandomValuesAndRandomUuid()
    {
        Assert.Equal("16|true|true|TypeMismatchError|[object Crypto]", Run("""
            const bytes = crypto.getRandomValues(new Uint8Array(16));
            const out = [bytes.length];
            out.push(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(crypto.randomUUID()));
            out.push(crypto.getRandomValues(new Uint32Array(4)) instanceof Uint32Array);
            try { crypto.getRandomValues(new Float32Array(2)); } catch (e) { out.push(e.name); }
            out.push(Object.prototype.toString.call(crypto));
            console.log(out.join('|'));
            """));
    }

    [Fact]
    public void SubtleDigestHmacAndAesGcm()
    {
        Assert.Equal("ba7816bf|true|hello|OperationError", Run("""
            (async () => {
              const hex = (buffer) => Array.from(new Uint8Array(buffer), (b) => b.toString(16).padStart(2, '0')).join('');
              const out = [hex(await crypto.subtle.digest('SHA-256', new TextEncoder().encode('abc'))).slice(0, 8)];
              const hmac = await crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256' }, false, ['sign', 'verify']);
              const data = new TextEncoder().encode('data');
              const signature = await crypto.subtle.sign('HMAC', hmac, data);
              out.push(await crypto.subtle.verify('HMAC', hmac, signature, data));
              const aes = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 256 }, true, ['encrypt', 'decrypt']);
              const iv = crypto.getRandomValues(new Uint8Array(12));
              const sealed = await crypto.subtle.encrypt({ name: 'AES-GCM', iv }, aes, new TextEncoder().encode('hello'));
              out.push(new TextDecoder().decode(await crypto.subtle.decrypt({ name: 'AES-GCM', iv }, aes, sealed)));
              const broken = new Uint8Array(sealed);
              broken[0] ^= 1;
              try { await crypto.subtle.decrypt({ name: 'AES-GCM', iv }, aes, broken); } catch (e) { out.push(e.name); }
              console.log(out.join('|'));
            })();
            """));
    }

    [Fact]
    public void SubtleEcdsaKeysSignVerifyAndExportAsJwk()
    {
        Assert.Equal("true|EC P-256 43|true|false", Run("""
            (async () => {
              const pair = await crypto.subtle.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
              const data = new TextEncoder().encode('data');
              const signature = await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, pair.privateKey, data);
              const out = [await crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, pair.publicKey, signature, data)];
              const jwk = await crypto.subtle.exportKey('jwk', pair.publicKey);
              out.push(jwk.kty + ' ' + jwk.crv + ' ' + jwk.x.length);
              const imported = await crypto.subtle.importKey('jwk', jwk, { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
              out.push(await crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, imported, signature, data));
              out.push(await crypto.subtle.verify({ name: 'ECDSA', hash: 'SHA-256' }, imported, signature, new Uint8Array(1)));
              console.log(out.join('|'));
            })();
            """));
    }

    [Fact]
    public void CryptoKeyIsStructuredCloned()
    {
        Assert.Equal("secret AES-GCM 128 false encrypt|true", Run("""
            (async () => {
              const key = await crypto.subtle.generateKey({ name: 'AES-GCM', length: 128 }, false, ['encrypt']);
              const copy = structuredClone(key);
              console.log([copy.type, copy.algorithm.name, copy.algorithm.length, copy.extractable, copy.usages.join()].join(' ') + '|' + (copy instanceof CryptoKey));
            })();
            """));
    }

    [Fact]
    public void SubtleOnlyInASecureContext()
    {
        Assert.Equal("undefined|undefined|undefined|function", Run(
            "console.log([typeof crypto.subtle, typeof SubtleCrypto, typeof navigator.credentials, typeof crypto.randomUUID].join('|'));",
            secure: false));
    }

    [Fact]
    public void PermissionsQueryResolvesToAPermissionStatus()
    {
        Assert.Equal("granted|prompt|true|TypeError", Run("""
            (async () => {
              const camera = await navigator.permissions.query({ name: 'camera' });
              const microphone = await navigator.permissions.query({ name: 'microphone' });
              const out = [camera.state, microphone.state, camera instanceof PermissionStatus];
              try { await navigator.permissions.query({ name: 'no-such-permission' }); } catch (e) { out.push(e.name); }
              console.log(out.join('|'));
            })();
            """));
        Assert.Contains("permission camera", _host.Calls);
    }

    [Fact]
    public void ClipboardWritesAndReadsText()
    {
        Assert.Equal("copied|text/plain", Run("""
            (async () => {
              await navigator.clipboard.writeText('copied');
              const items = await navigator.clipboard.read();
              console.log(await navigator.clipboard.readText() + '|' + items[0].types.join());
            })();
            """));
        Assert.Equal("copied", _host.Clipboard.Text);
    }

    [Fact]
    public void RequestFullscreenAndExitGoToTheHost()
    {
        Assert.Equal("true|true|true|function", Run("""
            (async () => {
              const div = document.createElement('div');
              document.appendChild(div);
              const out = [document.fullscreenEnabled];
              out.push(await div.requestFullscreen() === undefined);
              out.push(await document.exitFullscreen() === undefined);
              out.push(typeof Element.prototype.requestFullscreen);
              console.log(out.join('|'));
            })();
            """));
        Assert.Equal(["fullscreen div", "exit fullscreen"], _host.Calls);
    }

    [Fact]
    public void CredentialsCreateResolvesToAPublicKeyCredential()
    {
        _host.WebAuthnAnswer = _ => new ScriptCredential([1, 2, 3], "{}"u8.ToArray(), [0xA0], [9, 9], null, null, ["internal"], "platform", [4], -7, true);
        Assert.Equal("public-key|AQID|3|true|internal", Run("""
            (async () => {
              const options = { publicKey: {
                rp: { name: 'Example' }, user: { id: new Uint8Array([7]), name: 'a', displayName: 'A' },
                challenge: new Uint8Array(16), pubKeyCredParams: [{ type: 'public-key', alg: -7 }] } };
              const credential = await navigator.credentials.create(options);
              const out = [credential.type, credential.id, credential.rawId.byteLength];
              out.push(credential.response instanceof AuthenticatorAttestationResponse);
              out.push(credential.response.getTransports().join());
              console.log(out.join('|'));
            })();
            """));
        Assert.Equal(ScriptCredentialOperation.Create, _host.CredentialRequests.Single().Operation);
    }
}
