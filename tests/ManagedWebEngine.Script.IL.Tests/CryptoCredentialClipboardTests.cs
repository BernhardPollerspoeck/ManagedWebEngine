using ManagedWebEngine.Dom;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Script.IL.Tests;

/// <summary>
/// Web Crypto, WebAuthn and the async Clipboard API of a realm with a document (#1494): the JavaScript shared with Jint on the
/// own engine's native operations, crypto.subtle, navigator.credentials and navigator.clipboard only in a secure context,
/// a CryptoKey through the structured clone, and ClipboardEvent with its DataTransfer.
/// </summary>
public sealed class CryptoCredentialClipboardTests
{
    private readonly TestHost _host = new();

    private IScriptRealm Realm(string href, bool secure)
    {
        var url = Url.TryParse(href, null, out var parsed) ? parsed! : throw new InvalidOperationException();
        return new ILScriptEngine().CreateRealm(new ScriptRealmOptions(url.Href, _host) { Document = new Document(url), SecureContext = secure });
    }

    private string Run(IScriptRealm realm, string script)
    {
        _host.Lines.Clear();
        var result = realm.Evaluate(new ScriptSource(script, "test.js"));
        Assert.True(result.Succeeded, result.Error?.Message);
        _host.RunEventLoop(realm);
        return string.Join("\n", _host.Lines);
    }

    [Fact]
    public void Crypto_has_random_values_uuids_and_in_a_secure_context_subtle()
    {
        var realm = Realm("https://example.test/", secure: true);
        Assert.Equal("true|16|true|TypeMismatchError|QuotaExceededError|[object Crypto]|ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Run(realm, """
            const out = [isSecureContext, crypto.getRandomValues(new Uint8Array(16)).length];
            out.push(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(crypto.randomUUID()));
            try { crypto.getRandomValues(new Float32Array(2)); } catch (e) { out.push(e.name); }
            try { crypto.getRandomValues(new Uint8Array(65537)); } catch (e) { out.push(e.name); }
            out.push(Object.prototype.toString.call(crypto));
            crypto.subtle.digest('SHA-256', new TextEncoder().encode('abc')).then((d) => {
              out.push(Array.from(new Uint8Array(d), (b) => b.toString(16).padStart(2, '0')).join(''));
              console.log(out.join('|'));
            });
            """));
    }

    [Fact]
    public void Subtle_signs_encrypts_derives_and_exports_keys()
    {
        var realm = Realm("https://example.test/", secure: true);
        Assert.Equal("hmac true|aes-gcm hello|ecdsa true false|jwk EC P-256 43|ecdh 32|rsa true 2048|DataError|InvalidAccessError", Run(realm, """
            const s = crypto.subtle, enc = new TextEncoder(), out = [];
            (async () => {
              const hk = await s.generateKey({ name: 'HMAC', hash: 'SHA-256' }, true, ['sign', 'verify']);
              const mac = await s.sign('HMAC', hk, enc.encode('m'));
              out.push('hmac ' + await s.verify('HMAC', hk, mac, enc.encode('m')));
              const ak = await s.generateKey({ name: 'AES-GCM', length: 256 }, false, ['encrypt', 'decrypt']);
              const iv = crypto.getRandomValues(new Uint8Array(12));
              const ct = await s.encrypt({ name: 'AES-GCM', iv }, ak, enc.encode('hello'));
              out.push('aes-gcm ' + new TextDecoder().decode(await s.decrypt({ name: 'AES-GCM', iv }, ak, ct)));
              const ek = await s.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, true, ['sign', 'verify']);
              const sig = await s.sign({ name: 'ECDSA', hash: 'SHA-256' }, ek.privateKey, enc.encode('d'));
              out.push('ecdsa ' + await s.verify({ name: 'ECDSA', hash: 'SHA-256' }, ek.publicKey, sig, enc.encode('d'))
                + ' ' + await s.verify({ name: 'ECDSA', hash: 'SHA-256' }, ek.publicKey, sig, enc.encode('x')));
              const jwk = await s.exportKey('jwk', ek.publicKey);
              out.push('jwk ' + jwk.kty + ' ' + jwk.crv + ' ' + jwk.x.length);
              const a = await s.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, false, ['deriveBits']);
              const b = await s.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, false, ['deriveBits']);
              out.push('ecdh ' + (await s.deriveBits({ name: 'ECDH', public: b.publicKey }, a.privateKey, 256)).byteLength);
              const rk = await s.generateKey({ name: 'RSASSA-PKCS1-v1_5', modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: 'SHA-256' }, true, ['sign', 'verify']);
              const rs = await s.sign('RSASSA-PKCS1-v1_5', rk.privateKey, enc.encode('r'));
              out.push('rsa ' + await s.verify('RSASSA-PKCS1-v1_5', rk.publicKey, rs, enc.encode('r')) + ' ' + rk.publicKey.algorithm.modulusLength);
              try { await s.importKey('raw', new Uint8Array(3), { name: 'ECDSA', namedCurve: 'P-256' }, true, ['verify']); } catch (e) { out.push(e.name); }
              try { await s.exportKey('raw', ak); } catch (e) { out.push(e.name); }
              console.log(out.join('|'));
            })();
            """));
    }

    [Fact]
    public void Integer_members_out_of_their_webidl_range_are_a_type_error()
    {
        // [EnforceRange] (#1639): an HMAC length of 2^32 + 128 once made a key of half a gigabyte and took the page's time.
        var realm = Realm("https://example.test/", secure: true);
        Assert.Equal("TypeError|TypeError|TypeError|TypeError|TypeError|DataError", Run(realm, """
            const s = crypto.subtle, out = [];
            (async () => {
              for (const alg of [
                { name: 'HMAC', hash: 'SHA-256', length: 128 + 2 ** 32 },
                { name: 'HMAC', hash: 'SHA-256', length: 128 - 2 ** 32 },
                { name: 'AES-CTR', length: 128 + 2 ** 32 },
                { name: 'AES-GCM', length: 65536 },
                { name: 'RSA-PSS', hash: 'SHA-256', modulusLength: 1024 + 2 ** 32, publicExponent: new Uint8Array([1, 0, 1]) },
              ]) {
                try { await s.generateKey(alg, false, ['sign', 'encrypt']); out.push('resolved'); } catch (e) { out.push(e.name); }
              }
              // The largest unsigned long is in range: the length is then checked against the key, a DataError.
              try { await s.importKey('raw', new Uint8Array(1), { name: 'HMAC', hash: 'SHA-256', length: 2 ** 32 - 1 }, false, ['sign']); } catch (e) { out.push(e.name); }
              console.log(out.join('|'));
            })();
            """));
    }

    [Fact]
    public async Task A_crypto_key_survives_the_structured_clone()
    {
        var realm = Realm("https://example.test/", secure: true);
        Run(realm, """
            crypto.subtle.generateKey({ name: 'HMAC', hash: 'SHA-256', length: 256 }, true, ['sign']).then((k) => { globalThis.key = k; });
            """);
        var key = await realm.EvaluateValue("key", new ScriptValueOptions());
        Assert.Null(key.Exception);
        var data = realm.Serialize(new ScriptArgument(ObjectId: key.Value!.ObjectId));
        var other = Realm("https://example.test/", secure: true);
        var copy = other.Deserialize(data, new ScriptValueOptions());
        var check = await other.CallFunction(
            "function () { return [Object.prototype.toString.call(this), this.type, this.extractable, this.algorithm.name, this.algorithm.hash.name, this.usages.join()].join(' '); }",
            new ScriptArgument(ObjectId: copy.ObjectId), [], new ScriptValueOptions(ReturnByValue: true));
        Assert.Null(check.Exception);
        Assert.Equal("\"[object CryptoKey] secret true HMAC SHA-256 sign\"", check.Value!.Json);
        // structuredClone (#1493) in the page takes the same path.
        Assert.Equal("true CryptoKey HMAC sign", Run(realm, """
            const clone = structuredClone(key);
            console.log(clone !== key, clone.constructor.name, clone.algorithm.name, clone.usages.join());
            """));
    }

    [Fact]
    public void An_insecure_context_has_crypto_but_no_subtle_credentials_or_clipboard()
    {
        var realm = Realm("http://example.test/", secure: false);
        Assert.Equal("false|true|undefined|false|false|false", Run(realm, """
            console.log([isSecureContext, typeof crypto.randomUUID() === 'string', typeof crypto.subtle, 'credentials' in navigator,
              'clipboard' in navigator, typeof PublicKeyCredential !== 'undefined'].join('|'));
            """));
    }

    [Fact]
    public void Navigator_credentials_create_and_get_go_to_the_host()
    {
        var realm = Realm("https://example.test/", secure: true);
        _host.WebAuthnAnswer = request => request.Operation switch
        {
            ScriptCredentialOperation.Create => new ScriptCredential([1, 2, 3], "{}"u8.ToArray(), [0xA0], [5, 5], null, null, ["internal"],
                "platform", [0x30], -7, true),
            ScriptCredentialOperation.Get => new ScriptCredential([1, 2, 3], "{}"u8.ToArray(), null, [5, 5], [9], [4], [], "platform", null, -7, null),
            ScriptCredentialOperation.IsConditionalMediationAvailable => new ScriptCredential([], [], null, [], null, null, [], null, null, 0, null, Available: true),
            _ => throw new ScriptCredentialException("NotAllowedError", "No."),
        };
        var output = Run(realm, """
            (async () => {
              const out = [];
              const c = await navigator.credentials.create({ publicKey: { rp: { name: 'E' }, user: { id: new Uint8Array([4]), name: 'a', displayName: 'A' },
                challenge: new Uint8Array([1]), pubKeyCredParams: [{ type: 'public-key', alg: -7 }] } });
              out.push([c.type, c.id, c.authenticatorAttachment, c.response.constructor.name, c.response.getTransports().join()].join(' '));
              const a = await navigator.credentials.get({ publicKey: { challenge: new Uint8Array([2]) } });
              out.push(new Uint8Array(a.response.signature)[0] + ' ' + new Uint8Array(a.response.userHandle)[0]);
              out.push(await PublicKeyCredential.isConditionalMediationAvailable());
              out.push(await PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable());
              console.log(out.join('|'));
            })();
            """);
        Assert.Equal("public-key AQID platform AuthenticatorAttestationResponse internal|9 4|true|false", output);
        Assert.Equal(ScriptCredentialOperation.Create, _host.CredentialRequests[0].Operation);
    }

    [Fact]
    public void Navigator_clipboard_and_clipboard_events_with_their_data_transfer()
    {
        var realm = Realm("https://example.test/", secure: true);
        Assert.Equal("copied|ClipboardEvent copy x/y|true|null", Run(realm, """
            (async () => {
              const out = [];
              await navigator.clipboard.writeText('copied');
              out.push(await navigator.clipboard.readText());
              const data = new DataTransfer();
              data.setData('text/plain', 'x/y');
              const e = new ClipboardEvent('copy', { clipboardData: data });
              out.push(e.constructor.name + ' ' + e.type + ' ' + e.clipboardData.getData('text/plain'));
              out.push(e.clipboardData === data);
              out.push(String(new ClipboardEvent('paste').clipboardData));
              console.log(out.join('|'));
            })();
            """));
        Assert.Equal("copied", _host.Clipboard.Text);
    }
}
