namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// WebAuthn in JavaScript, shared by both script engines (contracts.md 9.102, #1575): <c>navigator.credentials</c>, Credential,
/// PublicKeyCredential and the authenticator responses. The engine calls it with its native operation
/// request(operation, optionsJson, done): its abort function, or null without WebAuthn; done(null, result) or
/// done([name, message]) once the host has the outcome, bytes as binary strings.
/// </summary>
public static class CredentialScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:credential-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const fail = (name, message) => new DOMException(message, name);
          const KEY = {};
          const illegal = (key) => { if (key !== KEY) throw new TypeError('Illegal constructor'); };
          const S = new WeakMap();   // object -> its internal slots

          const ABC = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
          function b64u(bytes) {
            let out = '';
            let i = 0;
            for (; i + 2 < bytes.length; i += 3) {
              const n = (bytes[i] << 16) | (bytes[i + 1] << 8) | bytes[i + 2];
              out += ABC[n >> 18] + ABC[(n >> 12) & 63] + ABC[(n >> 6) & 63] + ABC[n & 63];
            }
            if (i + 1 === bytes.length) {
              const n = bytes[i] << 16;
              out += ABC[n >> 18] + ABC[(n >> 12) & 63];
            } else if (i + 2 === bytes.length) {
              const n = (bytes[i] << 16) | (bytes[i + 1] << 8);
              out += ABC[n >> 18] + ABC[(n >> 12) & 63] + ABC[(n >> 6) & 63];
            }
            return out;
          }
          function unb64u(text, what) {
            text = String(text).replace(/=+$/, '');
            if (!/^[A-Za-z0-9_-]*$/.test(text) || text.length % 4 === 1) throw fail('EncodingError', `${what} is no base64url text.`);
            const bytes = new Uint8Array(Math.floor(text.length * 3 / 4));
            let bits = 0, value = 0, j = 0;
            for (const c of text) {
              value = (value << 6) | ABC.indexOf(c);
              bits += 6;
              if (bits >= 8) { bits -= 8; bytes[j++] = (value >> bits) & 255; }
            }
            return bytes.buffer;
          }
          function bytesOf(value, what) {
            if (value instanceof ArrayBuffer) return new Uint8Array(value.slice(0));
            if (ArrayBuffer.isView(value)) return new Uint8Array(value.buffer.slice(value.byteOffset, value.byteOffset + value.byteLength));
            throw new TypeError(`${what} is not a BufferSource.`);
          }
          function buffer(bin) {
            const bytes = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
            return bytes.buffer;
          }
          const encode = (bin) => b64u(new Uint8Array(buffer(bin)));
          const required = (object, name, what) => {
            if (object[name] === undefined) throw new TypeError(`${what}.${name} is required.`);
            return object[name];
          };
          const dictionary = (value, what) => {
            if (value === undefined || value === null) return {};
            if (typeof value !== 'object' && typeof value !== 'function') throw new TypeError(`${what} is not an object.`);
            return value;
          };
          const descriptors = (list, what) => list === undefined ? [] : Array.from(list, (d) => ({
            type: String(required(d, 'type', what)),
            id: b64u(bytesOf(required(d, 'id', what), what + '.id')),
            transports: d.transports === undefined ? [] : Array.from(d.transports, String),
          }));
          const opt = (value) => value === undefined ? undefined : String(value);

          // The publicKey options as JSON for the host, BufferSources as base64url.
          function creationJson(o) {
            o = dictionary(o, 'publicKey');
            const rp = dictionary(required(o, 'rp', 'publicKey'), 'rp');
            const user = dictionary(required(o, 'user', 'publicKey'), 'user');
            const selection = dictionary(o.authenticatorSelection, 'authenticatorSelection');
            const extensions = dictionary(o.extensions, 'extensions');
            return JSON.stringify({
              rp: { id: opt(rp.id), name: String(required(rp, 'name', 'rp')) },
              user: {
                id: b64u(bytesOf(required(user, 'id', 'user'), 'user.id')),
                name: String(required(user, 'name', 'user')),
                displayName: String(required(user, 'displayName', 'user')),
              },
              challenge: b64u(bytesOf(required(o, 'challenge', 'publicKey'), 'challenge')),
              pubKeyCredParams: Array.from(required(o, 'pubKeyCredParams', 'publicKey'), (p) => ({
                type: String(required(p, 'type', 'pubKeyCredParams')),
                alg: Number(required(p, 'alg', 'pubKeyCredParams')),
              })),
              timeout: o.timeout === undefined ? undefined : Number(o.timeout),
              excludeCredentials: descriptors(o.excludeCredentials, 'excludeCredentials'),
              authenticatorSelection: {
                authenticatorAttachment: opt(selection.authenticatorAttachment),
                residentKey: opt(selection.residentKey),
                requireResidentKey: !!selection.requireResidentKey,
                userVerification: opt(selection.userVerification),
              },
              attestation: opt(o.attestation),
              extensions: { credProps: !!extensions.credProps },
            });
          }
          function requestJson(o) {
            o = dictionary(o, 'publicKey');
            return JSON.stringify({
              challenge: b64u(bytesOf(required(o, 'challenge', 'publicKey'), 'challenge')),
              timeout: o.timeout === undefined ? undefined : Number(o.timeout),
              rpId: opt(o.rpId),
              allowCredentials: descriptors(o.allowCredentials, 'allowCredentials'),
              userVerification: opt(o.userVerification),
            });
          }

          // --- Credential, PublicKeyCredential ---
          class Credential {
            constructor(key) { illegal(key); }
            get id() { return S.get(this).id; }
            get type() { return 'public-key'; }
          }
          tag(Credential, 'Credential');

          class AuthenticatorResponse {
            constructor(key) { illegal(key); }
            get clientDataJSON() { return S.get(this).clientDataJSON; }
          }
          tag(AuthenticatorResponse, 'AuthenticatorResponse');

          class AuthenticatorAttestationResponse extends AuthenticatorResponse {
            constructor(key) { super(key); }
            get attestationObject() { return S.get(this).attestationObject; }
            getTransports() { return S.get(this).transports.slice(); }
            getAuthenticatorData() { return S.get(this).authenticatorData.slice(0); }
            getPublicKey() { const k = S.get(this).publicKey; return k === null ? null : k.slice(0); }
            getPublicKeyAlgorithm() { return S.get(this).alg; }
          }
          tag(AuthenticatorAttestationResponse, 'AuthenticatorAttestationResponse');

          class AuthenticatorAssertionResponse extends AuthenticatorResponse {
            constructor(key) { super(key); }
            get authenticatorData() { return S.get(this).authenticatorData; }
            get signature() { return S.get(this).signature; }
            get userHandle() { return S.get(this).userHandle; }
          }
          tag(AuthenticatorAssertionResponse, 'AuthenticatorAssertionResponse');

          const b = (value) => value === null ? null : b64u(new Uint8Array(value));
          class PublicKeyCredential extends Credential {
            constructor(key) { super(key); }
            get rawId() { return S.get(this).rawId; }
            get response() { return S.get(this).response; }
            get authenticatorAttachment() { return S.get(this).attachment; }
            getClientExtensionResults() {
              const rk = S.get(this).rk;
              return rk === undefined ? {} : { credProps: { rk } };
            }
            toJSON() {
              const slots = S.get(this);
              const r = S.get(slots.response);
              const response = slots.created
                ? {
                  clientDataJSON: b(r.clientDataJSON), attestationObject: b(r.attestationObject), authenticatorData: b(r.authenticatorData),
                  transports: r.transports.slice(), publicKey: r.publicKey === null ? undefined : b(r.publicKey), publicKeyAlgorithm: r.alg,
                }
                : {
                  clientDataJSON: b(r.clientDataJSON), authenticatorData: b(r.authenticatorData), signature: b(r.signature),
                  userHandle: r.userHandle === null ? undefined : b(r.userHandle),
                };
              return {
                id: slots.id, rawId: slots.id, response, authenticatorAttachment: slots.attachment,
                clientExtensionResults: this.getClientExtensionResults(), type: 'public-key',
              };
            }
            static isUserVerifyingPlatformAuthenticatorAvailable() {
              return new Promise((resolve) => {
                const abort = native.request('uvpaa', '', (error, result) => resolve(!error && result.available));
                if (abort === null) resolve(false);
              });
            }
            static isConditionalMediationAvailable() {
              return new Promise((resolve) => {
                const abort = native.request('cma', '', (error, result) => resolve(!error && result.available));
                if (abort === null) resolve(false);
              });
            }
            static parseCreationOptionsFromJSON(json) {
              json = dictionary(json, 'options');
              const user = dictionary(required(json, 'user', 'options'), 'user');
              const options = { ...json, user: { ...user, id: unb64u(required(user, 'id', 'user'), 'user.id') },
                challenge: unb64u(required(json, 'challenge', 'options'), 'challenge') };
              required(json, 'rp', 'options');
              required(json, 'pubKeyCredParams', 'options');
              if (json.excludeCredentials !== undefined) {
                options.excludeCredentials = Array.from(json.excludeCredentials, (d) => ({ ...d, id: unb64u(required(d, 'id', 'excludeCredentials'), 'id') }));
              }
              return options;
            }
            static parseRequestOptionsFromJSON(json) {
              json = dictionary(json, 'options');
              const options = { ...json, challenge: unb64u(required(json, 'challenge', 'options'), 'challenge') };
              if (json.allowCredentials !== undefined) {
                options.allowCredentials = Array.from(json.allowCredentials, (d) => ({ ...d, id: unb64u(required(d, 'id', 'allowCredentials'), 'id') }));
              }
              return options;
            }
          }
          tag(PublicKeyCredential, 'PublicKeyCredential');

          function credential(result, created) {
            const response = Object.create((created ? AuthenticatorAttestationResponse : AuthenticatorAssertionResponse).prototype);
            S.set(response, {
              clientDataJSON: buffer(result.clientDataJSON),
              attestationObject: result.attestationObject === null ? null : buffer(result.attestationObject),
              authenticatorData: buffer(result.authenticatorData),
              signature: result.signature === null ? null : buffer(result.signature),
              userHandle: result.userHandle === null ? null : buffer(result.userHandle),
              transports: Array.from(result.transports),
              publicKey: result.publicKey === null ? null : buffer(result.publicKey),
              alg: result.alg,
            });
            const object = Object.create(PublicKeyCredential.prototype);
            S.set(object, { id: encode(result.rawId), rawId: buffer(result.rawId), response, attachment: result.attachment, rk: result.rk, created });
            return object;
          }

          // --- CredentialsContainer ---
          function operation(kind, options) {
            return new Promise((resolve, reject) => {
              options = dictionary(options, 'options');
              const signal = options.signal;
              if (signal !== undefined && signal !== null && signal.aborted) { reject(signal.reason); return; }
              if (options.publicKey === undefined) { reject(fail('NotSupportedError', 'Only public key credentials are supported.')); return; }
              const conditional = options.mediation === 'conditional';
              if (conditional && kind !== 'get') { reject(fail('NotSupportedError', 'Conditional mediation is only supported for get.')); return; }
              let json;
              try {
                json = kind === 'create' ? creationJson(options.publicKey) : requestJson(options.publicKey);
              } catch (e) { reject(e); return; }
              let done = false;
              const onAbort = () => {
                if (done) return;
                done = true;
                if (abort) abort();
                reject(signal.reason);
              };
              const abort = native.request(conditional ? 'conditional-get' : kind, json, (error, result) => {
                if (signal) signal.removeEventListener('abort', onAbort);
                if (done) return;
                done = true;
                if (error) reject(error[0] === 'TypeError' ? new TypeError(error[1]) : fail(error[0], error[1]));
                else resolve(credential(result, kind === 'create'));
              });
              if (abort === null) { done = true; reject(fail('NotAllowedError', 'No authenticator is available.')); return; }
              if (signal) signal.addEventListener('abort', onAbort);
            });
          }
          class CredentialsContainer {
            constructor(key) { illegal(key); }
            create(options) { return operation('create', options); }
            get(options) { return operation('get', options); }
            store() { return Promise.reject(fail('NotSupportedError', 'Storing credentials is not supported.')); }
            preventSilentAccess() { return Promise.resolve(undefined); }
          }
          tag(CredentialsContainer, 'CredentialsContainer');

          define('Credential', Credential);
          define('PublicKeyCredential', PublicKeyCredential);
          define('AuthenticatorResponse', AuthenticatorResponse);
          define('AuthenticatorAttestationResponse', AuthenticatorAttestationResponse);
          define('AuthenticatorAssertionResponse', AuthenticatorAssertionResponse);
          define('CredentialsContainer', CredentialsContainer);
          const credentials = new CredentialsContainer(KEY);
          Object.defineProperty(Navigator.prototype, 'credentials', { get() { return credentials; }, enumerable: true, configurable: true });
        })
        """;
}
