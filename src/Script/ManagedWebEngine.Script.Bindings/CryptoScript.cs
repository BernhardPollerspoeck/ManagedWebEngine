namespace ManagedWebEngine.Script.Bindings;

/// <summary>
/// Web Crypto in JavaScript, shared by both script engines (contracts.md 9.102, #1494): Crypto with getRandomValues and
/// randomUUID, and in a secure context SubtleCrypto and CryptoKey with the algorithm normalization, the key usages and the
/// DOMExceptions. The engine calls it with its native operations (<see cref="CryptoOperations"/> and <c>secure</c>); bytes
/// cross as binary strings (one character per byte). It returns the hooks <c>inspect</c> and <c>create</c> of the
/// structured clone of a CryptoKey.
/// </summary>
public static class CryptoScript
{
    /// <summary>The script URL of this JavaScript; never a page position.</summary>
    public const string SourceUrl = "managedwebengine:crypto-bindings";

    /// <summary>The script: a function expression the engine evaluates once per realm and calls with its native operations.</summary>
    public const string Source = """
        (function (native) {
          'use strict';
          const g = globalThis;
          const define = (name, value) => Object.defineProperty(g, name, { value, writable: true, enumerable: false, configurable: true });
          const tag = (C, name) => Object.defineProperty(C.prototype, Symbol.toStringTag, { value: name, configurable: true });
          const later = g.queueMicrotask;
          const encoder = new TextEncoder();
          const decoder = new TextDecoder();
          const fail = (name, message) => new DOMException(message, name);
          const illegal = () => { throw new TypeError('Illegal constructor'); };

          function call(f) {
            try { return f(); } catch (e) {
              const m = e instanceof Error && /^(\w+Error)\|([\s\S]*)$/.exec(e.message);
              if (m) throw fail(m[1], m[2]);
              throw e;
            }
          }
          const N = new Proxy(native, { get: (t, name) => (...args) => call(() => t[name](...args)) });
          function toBin(bytes) {
            let text = '';
            for (let i = 0; i < bytes.length; i += 8192) text += String.fromCharCode.apply(null, bytes.subarray(i, i + 8192));
            return text;
          }
          function toBytes(bin) {
            const bytes = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
            return bytes;
          }
          const toBuffer = (bin) => toBytes(bin).buffer;
          // A copy of a BufferSource's bytes as a binary string, taken when the method is called.
          function source(value, what) {
            if (value instanceof ArrayBuffer) return toBin(new Uint8Array(value));
            if (ArrayBuffer.isView(value)) return toBin(new Uint8Array(value.buffer, value.byteOffset, value.byteLength));
            throw new TypeError((what || 'The data') + ' is not a BufferSource.');
          }

          // --- Crypto ---
          const integerArrays = [Int8Array, Uint8Array, Uint8ClampedArray, Int16Array, Uint16Array, Int32Array, Uint32Array, BigInt64Array, BigUint64Array];
          class Crypto {
            constructor() { illegal(); }
            getRandomValues(array) {
              if (arguments.length < 1) throw new TypeError('getRandomValues needs an argument.');
              if (!integerArrays.some((T) => array instanceof T)) throw fail('TypeMismatchError', 'The array is no integer typed array.');
              if (array.byteLength > 65536) throw fail('QuotaExceededError', 'getRandomValues fills at most 65536 bytes.');
              new Uint8Array(array.buffer, array.byteOffset, array.byteLength).set(toBytes(native.random(array.byteLength)));
              return array;
            }
            randomUUID() { return native.uuid(); }
          }
          tag(Crypto, 'Crypto');
          const crypto = Object.create(Crypto.prototype);
          define('Crypto', Crypto);
          Object.defineProperty(g, 'crypto', { get: () => crypto, enumerable: true, configurable: true });
          Object.defineProperty(g, 'isSecureContext', { get: () => native.secure, enumerable: true, configurable: true });

          // --- CryptoKey ---
          const keys = new WeakMap();
          const K = (key) => {
            const record = keys.get(key);
            if (!record) throw new TypeError('Not a CryptoKey.');
            return record;
          };
          class CryptoKey {
            constructor() { illegal(); }
            get type() { return K(this).type; }
            get extractable() { return K(this).extractable; }
            get algorithm() { return K(this).algorithmView; }
            get usages() { return K(this).usagesView; }
          }
          tag(CryptoKey, 'CryptoKey');
          // A deep copy of a key algorithm dictionary (hash as { name }, publicExponent as a Uint8Array of its own).
          function copyAlgorithm(algorithm) {
            const copy = {};
            for (const name of Object.keys(algorithm)) {
              const value = algorithm[name];
              copy[name] = value instanceof Uint8Array ? new Uint8Array(value) : value !== null && typeof value === 'object' ? copyAlgorithm(value) : value;
            }
            return copy;
          }
          // The record holds the key's internal slots ([[algorithm]], [[usages]]) as copies of its own, which the operations
          // and the structured clone read; script sees only the cached views, so changing them changes nothing.
          function makeKey(type, extractable, algorithm, usages, data) {
            const key = Object.create(CryptoKey.prototype);
            keys.set(key, {
              type, extractable, data,
              algorithm: copyAlgorithm(algorithm),
              usages: Array.from(usages, String),
              algorithmView: copyAlgorithm(algorithm),
              usagesView: Object.freeze(Array.from(usages, String)),
            });
            return key;
          }

          // --- Algorithms ---
          const hashes = ['SHA-1', 'SHA-256', 'SHA-384', 'SHA-512'];
          const blockBits = { 'SHA-1': 512, 'SHA-256': 512, 'SHA-384': 1024, 'SHA-512': 1024 };
          const curves = ['P-256', 'P-384', 'P-521'];
          const kinds = {
            'AES-GCM': { kind: 'aes', secret: ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey'], jwk: 'GCM', use: 'enc' },
            'AES-CBC': { kind: 'aes', secret: ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey'], jwk: 'CBC', use: 'enc' },
            'AES-CTR': { kind: 'aes', secret: ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey'], jwk: 'CTR', use: 'enc' },
            'AES-KW': { kind: 'aes', secret: ['wrapKey', 'unwrapKey'], jwk: 'KW', use: 'enc' },
            'HMAC': { kind: 'hmac', secret: ['sign', 'verify'], use: 'sig' },
            'PBKDF2': { kind: 'kdf', secret: ['deriveKey', 'deriveBits'] },
            'HKDF': { kind: 'kdf', secret: ['deriveKey', 'deriveBits'] },
            'ECDSA': { kind: 'ec', public: ['verify'], private: ['sign'], use: 'sig' },
            'ECDH': { kind: 'ec', public: [], private: ['deriveKey', 'deriveBits'], use: 'enc' },
            'RSASSA-PKCS1-v1_5': { kind: 'rsa', public: ['verify'], private: ['sign'], jwk: 'RS', use: 'sig' },
            'RSA-PSS': { kind: 'rsa', public: ['verify'], private: ['sign'], jwk: 'PS', use: 'sig' },
            'RSA-OAEP': { kind: 'rsa', public: ['encrypt', 'wrapKey'], private: ['decrypt', 'unwrapKey'], jwk: 'RSA-OAEP', use: 'enc' },
          };
          const operations = {
            digest: hashes,
            generateKey: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'AES-KW', 'HMAC', 'ECDSA', 'ECDH', 'RSASSA-PKCS1-v1_5', 'RSA-PSS', 'RSA-OAEP'],
            importKey: Object.keys(kinds),
            sign: ['HMAC', 'ECDSA', 'RSASSA-PKCS1-v1_5', 'RSA-PSS'],
            encrypt: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'RSA-OAEP'],
            wrapKey: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'AES-KW', 'RSA-OAEP'],
            deriveBits: ['PBKDF2', 'HKDF', 'ECDH'],
            getKeyLength: ['AES-GCM', 'AES-CBC', 'AES-CTR', 'AES-KW', 'HMAC', 'PBKDF2', 'HKDF'],
          };
          operations.verify = operations.sign;
          operations.decrypt = operations.encrypt;
          operations.unwrapKey = operations.wrapKey;
          operations.exportKey = operations.importKey;

          // WebCrypto's "normalize an algorithm": the registered name, case-insensitively, and the members the operation reads.
          function normalize(op, algorithm) {
            if (typeof algorithm === 'string') algorithm = { name: algorithm };
            if (algorithm === null || typeof algorithm !== 'object') throw new TypeError('The algorithm is neither an object nor a name.');
            if (algorithm.name === undefined) throw new TypeError('The algorithm has no name.');
            const wanted = String(algorithm.name).toUpperCase();
            const name = operations[op].find((n) => n.toUpperCase() === wanted);
            if (!name) throw fail('NotSupportedError', 'The algorithm ' + algorithm.name + ' is not supported for ' + op + '.');
            const result = { name };
            const need = (member) => {
              const value = algorithm[member];
              if (value === undefined) throw new TypeError('The algorithm ' + name + ' needs ' + member + '.');
              return value;
            };
            // A WebIDL [EnforceRange] integer member (octet, unsigned short or unsigned long, up to max): a value out of its
            // range is a TypeError (#1639), not a key of 2^32 + 128 bits that would take the page's time and memory.
            const octet = 0xff, unsignedShort = 0xffff, unsignedLong = 0xffffffff;
            const number = (member, optional, max) => {
              const value = optional ? algorithm[member] : need(member);
              if (value === undefined) return undefined;
              const n = Number(value);
              if (!Number.isFinite(n)) throw new TypeError(member + ' is not a number.');
              const integer = Math.trunc(n);
              if (integer < 0 || integer > max) throw new TypeError(member + ' is out of range (0 to ' + max + ').');
              return integer;
            };
            const hash = () => normalize('digest', need('hash'));
            switch (op + ':' + name) {
              case 'encrypt:AES-GCM': case 'decrypt:AES-GCM': case 'wrapKey:AES-GCM': case 'unwrapKey:AES-GCM':
                result.iv = source(need('iv'), 'iv');
                result.additionalData = algorithm.additionalData === undefined ? '' : source(algorithm.additionalData, 'additionalData');
                result.tagLength = algorithm.tagLength === undefined ? 128 : number('tagLength', false, octet);
                break;
              case 'encrypt:AES-CBC': case 'decrypt:AES-CBC': case 'wrapKey:AES-CBC': case 'unwrapKey:AES-CBC':
                result.iv = source(need('iv'), 'iv');
                break;
              case 'encrypt:AES-CTR': case 'decrypt:AES-CTR': case 'wrapKey:AES-CTR': case 'unwrapKey:AES-CTR':
                result.counter = source(need('counter'), 'counter');
                result.length = number('length', false, octet);
                break;
              case 'encrypt:RSA-OAEP': case 'decrypt:RSA-OAEP': case 'wrapKey:RSA-OAEP': case 'unwrapKey:RSA-OAEP':
                result.label = algorithm.label === undefined ? '' : source(algorithm.label, 'label');
                break;
              case 'sign:ECDSA': case 'verify:ECDSA':
                result.hash = hash();
                break;
              case 'sign:RSA-PSS': case 'verify:RSA-PSS':
                result.saltLength = number('saltLength', false, unsignedLong);
                break;
              case 'generateKey:AES-GCM': case 'generateKey:AES-CBC': case 'generateKey:AES-CTR': case 'generateKey:AES-KW':
              case 'getKeyLength:AES-GCM': case 'getKeyLength:AES-CBC': case 'getKeyLength:AES-CTR': case 'getKeyLength:AES-KW':
                result.length = number('length', false, unsignedShort);
                break;
              case 'generateKey:HMAC': case 'importKey:HMAC': case 'getKeyLength:HMAC':
                result.hash = hash();
                result.length = number('length', true, unsignedLong);
                break;
              case 'generateKey:ECDSA': case 'generateKey:ECDH': case 'importKey:ECDSA': case 'importKey:ECDH':
                result.namedCurve = String(need('namedCurve'));
                break;
              case 'generateKey:RSASSA-PKCS1-v1_5': case 'generateKey:RSA-PSS': case 'generateKey:RSA-OAEP':
                result.modulusLength = number('modulusLength', false, unsignedLong);
                if (!(algorithm.publicExponent instanceof Uint8Array)) throw new TypeError('publicExponent is not a Uint8Array.');
                result.publicExponent = new Uint8Array(algorithm.publicExponent);
                result.hash = hash();
                break;
              case 'importKey:RSASSA-PKCS1-v1_5': case 'importKey:RSA-PSS': case 'importKey:RSA-OAEP':
                result.hash = hash();
                break;
              case 'deriveBits:PBKDF2':
                result.salt = source(need('salt'), 'salt');
                result.iterations = number('iterations', false, unsignedLong);
                result.hash = hash();
                break;
              case 'deriveBits:HKDF':
                result.salt = source(need('salt'), 'salt');
                result.info = source(need('info'), 'info');
                result.hash = hash();
                break;
              case 'deriveBits:ECDH': {
                const peer = need('public');
                if (!keys.has(peer)) throw new TypeError('public is not a CryptoKey.');
                result.public = peer;
                break;
              }
            }
            return result;
          }

          // The key's algorithm as script sees it: a fresh dictionary, hash as { name }.
          function keyAlgorithm(alg, extra) {
            const result = Object.assign({ name: alg.name }, extra);
            return result;
          }

          function usagesOf(list) {
            if (list === null || typeof list !== 'object' || typeof list[Symbol.iterator] !== 'function') throw new TypeError('The key usages are not a sequence.');
            const all = ['encrypt', 'decrypt', 'sign', 'verify', 'deriveKey', 'deriveBits', 'wrapKey', 'unwrapKey'];
            const result = [];
            for (const item of list) {
              const usage = String(item);
              if (!all.includes(usage)) throw new TypeError('Unknown key usage ' + usage + '.');
              if (!result.includes(usage)) result.push(usage);
            }
            return result;
          }
          function checkUsages(usages, allowed) {
            for (const usage of usages) {
              if (!allowed.includes(usage)) throw fail('SyntaxError', 'The key usage ' + usage + ' is not allowed here.');
            }
          }
          const only = (usages, allowed) => usages.filter((u) => allowed.includes(u));

          function aesLength(length) {
            if (length !== 128 && length !== 192 && length !== 256) throw fail('OperationError', 'AES keys are 128, 192 or 256 bits long.');
            return length;
          }

          function generate(alg, extractable, usages) {
            const info = kinds[alg.name];
            if (info.kind === 'aes' || info.kind === 'hmac') {
              checkUsages(usages, info.secret);
              let length;
              if (info.kind === 'aes') length = aesLength(alg.length);
              else {
                length = alg.length === undefined ? blockBits[alg.hash.name] : alg.length;
                if (length === 0) throw fail('OperationError', 'An HMAC key cannot be empty.');
              }
              if (usages.length === 0) throw fail('SyntaxError', 'A secret key needs a usage.');
              const extra = info.kind === 'aes' ? { length } : { hash: { name: alg.hash.name }, length };
              return makeKey('secret', extractable, keyAlgorithm(alg, extra), usages, native.random(Math.ceil(length / 8)));
            }
            checkUsages(usages, info.public.concat(info.private));
            let parts, extra;
            if (info.kind === 'ec') {
              if (!curves.includes(alg.namedCurve)) throw fail('NotSupportedError', 'The curve ' + alg.namedCurve + ' is not supported.');
              parts = N.ecGenerate(alg.namedCurve);
              extra = { namedCurve: alg.namedCurve };
            } else {
              parts = N.rsaGenerate(alg.modulusLength, toBin(alg.publicExponent));
              extra = { modulusLength: alg.modulusLength, publicExponent: new Uint8Array(alg.publicExponent), hash: { name: alg.hash.name } };
            }
            const privateUsages = only(usages, info.private);
            if (privateUsages.length === 0) throw fail('SyntaxError', 'A private key needs a usage.');
            const privateExtra = Object.assign({}, extra, extra.publicExponent ? { publicExponent: new Uint8Array(extra.publicExponent), hash: { name: extra.hash.name } } : {});
            return {
              publicKey: makeKey('public', true, keyAlgorithm(alg, extra), only(usages, info.public), parts[1]),
              privateKey: makeKey('private', extractable, keyAlgorithm(alg, privateExtra), privateUsages, parts[0]),
            };
          }

          const jwkName = (hash) => hash.slice(4);
          function jwkCommon(jwk, info, extractable, usages, kty) {
            if (jwk.kty !== kty) throw fail('DataError', 'The JWK is no ' + kty + ' key.');
            if (usages.length > 0 && jwk.use !== undefined && info.use && jwk.use !== info.use) throw fail('DataError', 'The JWK use does not fit.');
            if (jwk.key_ops !== undefined) {
              if (!Array.isArray(jwk.key_ops)) throw new TypeError('key_ops is not a sequence.');
              for (const usage of usages) if (!jwk.key_ops.includes(usage)) throw fail('DataError', 'The JWK key_ops do not allow ' + usage + '.');
            }
            if (jwk.ext === false && extractable) throw fail('DataError', 'The JWK is not extractable.');
          }
          const member = (jwk, name) => {
            if (typeof jwk[name] !== 'string') throw fail('DataError', 'The JWK has no ' + name + '.');
            return N.unb64u(jwk[name]);
          };

          function importKey(format, data, alg, extractable, usages) {
            const info = kinds[alg.name];
            if (info.kind === 'aes' || info.kind === 'hmac' || info.kind === 'kdf') {
              checkUsages(usages, info.secret);
              let bytes;
              if (format === 'raw') bytes = data;
              else if (format === 'jwk' && info.kind !== 'kdf') {
                jwkCommon(data, info, extractable, usages, 'oct');
                bytes = member(data, 'k');
                if (data.alg !== undefined) {
                  const expected = info.kind === 'aes' ? 'A' + bytes.length * 8 + info.jwk : 'HS' + jwkName(alg.hash.name);
                  if (data.alg !== expected) throw fail('DataError', 'The JWK alg ' + data.alg + ' does not fit.');
                }
              } else throw fail('NotSupportedError', 'The format ' + format + ' is not supported for ' + alg.name + '.');
              let extra;
              if (info.kind === 'aes') {
                if (![16, 24, 32].includes(bytes.length)) throw fail('DataError', 'AES keys are 128, 192 or 256 bits long.');
                extra = { length: bytes.length * 8 };
              } else if (info.kind === 'hmac') {
                if (bytes.length === 0) throw fail('DataError', 'An HMAC key cannot be empty.');
                let length = bytes.length * 8;
                if (alg.length !== undefined) {
                  if (alg.length > length || alg.length <= length - 8) throw fail('DataError', 'The HMAC length does not fit the key.');
                  length = alg.length;
                }
                extra = { hash: { name: alg.hash.name }, length };
              } else {
                if (extractable) throw fail('SyntaxError', alg.name + ' keys cannot be extractable.');
                extra = {};
              }
              if (usages.length === 0) throw fail('SyntaxError', 'A secret key needs a usage.');
              return makeKey('secret', extractable, keyAlgorithm(alg, extra), usages, bytes);
            }
            let parts, extra;
            if (info.kind === 'ec') {
              if (!curves.includes(alg.namedCurve)) throw fail('NotSupportedError', 'The curve ' + alg.namedCurve + ' is not supported.');
              if (format === 'jwk') {
                jwkCommon(data, info, extractable, usages, 'EC');
                if (data.crv !== alg.namedCurve) throw fail('DataError', 'The JWK curve does not fit.');
                if (data.alg !== undefined && alg.name === 'ECDSA') {
                  const expected = { 'P-256': 'ES256', 'P-384': 'ES384', 'P-521': 'ES512' }[alg.namedCurve];
                  if (data.alg !== expected) throw fail('DataError', 'The JWK alg ' + data.alg + ' does not fit.');
                }
                parts = N.ecImport('jwk', alg.namedCurve, '', member(data, 'x'), member(data, 'y'), data.d === undefined ? null : member(data, 'd'));
              } else parts = N.ecImport(format, alg.namedCurve, data, '', '', null);
              extra = { namedCurve: alg.namedCurve };
            } else {
              if (format === 'raw') throw fail('NotSupportedError', 'RSA keys have no raw format.');
              if (format === 'jwk') {
                jwkCommon(data, info, extractable, usages, 'RSA');
                if (data.alg !== undefined) {
                  const expected = info.jwk === 'RSA-OAEP'
                    ? (alg.hash.name === 'SHA-1' ? 'RSA-OAEP' : 'RSA-OAEP-' + jwkName(alg.hash.name))
                    : info.jwk + jwkName(alg.hash.name);
                  if (data.alg !== expected) throw fail('DataError', 'The JWK alg ' + data.alg + ' does not fit.');
                }
                const opt = (name) => data[name] === undefined ? null : member(data, name);
                parts = N.rsaImport('jwk', '', [member(data, 'n'), member(data, 'e'), opt('d'), opt('p'), opt('q'), opt('dp'), opt('dq'), opt('qi')]);
              } else parts = N.rsaImport(format, data, null);
              extra = { modulusLength: parts[2], publicExponent: toBytes(parts[3]), hash: { name: alg.hash.name } };
            }
            const type = parts[0];
            if (format === 'spki' && type !== 'public' || format === 'pkcs8' && type !== 'private' || format === 'raw' && type !== 'public') {
              throw fail('DataError', 'The key data has the wrong type.');
            }
            checkUsages(usages, info[type]);
            if (type === 'private' && usages.length === 0) throw fail('SyntaxError', 'A private key needs a usage.');
            return makeKey(type, extractable, keyAlgorithm(alg, extra), usages, parts[1]);
          }

          function exportKey(format, key) {
            const k = K(key);
            if (!k.extractable) throw fail('InvalidAccessError', 'The key is not extractable.');
            const info = kinds[k.algorithm.name];
            if (k.type === 'secret') {
              if (format === 'raw') return toBuffer(k.data);
              if (format !== 'jwk' || info.kind === 'kdf') throw fail('NotSupportedError', 'The format ' + format + ' is not supported for this key.');
              const jwk = { kty: 'oct', k: native.b64u(k.data) };
              jwk.alg = info.kind === 'aes' ? 'A' + k.data.length * 8 + info.jwk : 'HS' + jwkName(k.algorithm.hash.name);
              jwk.key_ops = k.usages.slice();
              jwk.ext = k.extractable;
              return jwk;
            }
            const isPrivate = k.type === 'private';
            if (format === 'spki' || format === 'pkcs8') {
              if (isPrivate !== (format === 'pkcs8')) throw fail('InvalidAccessError', 'The key has the wrong type for ' + format + '.');
              return toBuffer(k.data);
            }
            if (info.kind === 'ec') {
              const p = N.ecJwk(k.data, isPrivate);
              if (format === 'raw') {
                if (isPrivate) throw fail('InvalidAccessError', 'Only public keys have a raw format.');
                return toBuffer('\x04' + p[0] + p[1]);
              }
              if (format !== 'jwk') throw fail('NotSupportedError', 'The format ' + format + ' is not supported.');
              const jwk = { kty: 'EC', crv: k.algorithm.namedCurve, x: native.b64u(p[0]), y: native.b64u(p[1]) };
              if (isPrivate) jwk.d = native.b64u(p[2]);
              jwk.key_ops = k.usages.slice();
              jwk.ext = k.extractable;
              return jwk;
            }
            if (format !== 'jwk') throw fail('NotSupportedError', 'The format ' + format + ' is not supported.');
            const p = N.rsaJwk(k.data, isPrivate);
            const jwk = { kty: 'RSA', n: native.b64u(p[0]), e: native.b64u(p[1]) };
            if (isPrivate) ['d', 'p', 'q', 'dp', 'dq', 'qi'].forEach((name, i) => { jwk[name] = native.b64u(p[i + 2]); });
            const hash = k.algorithm.hash.name;
            jwk.alg = info.jwk === 'RSA-OAEP' ? (hash === 'SHA-1' ? 'RSA-OAEP' : 'RSA-OAEP-' + jwkName(hash)) : info.jwk + jwkName(hash);
            jwk.key_ops = k.usages.slice();
            jwk.ext = k.extractable;
            return jwk;
          }

          function useKey(key, alg, usage) {
            const k = K(key);
            if (k.algorithm.name !== alg.name) throw fail('InvalidAccessError', 'The key is no ' + alg.name + ' key.');
            if (!k.usages.includes(usage)) throw fail('InvalidAccessError', 'The key may not ' + usage + '.');
            return k;
          }

          function cipher(alg, k, encrypt, data) {
            if (alg.name === 'RSA-OAEP') {
              if (k.type !== (encrypt ? 'public' : 'private')) throw fail('InvalidAccessError', 'The key has the wrong type.');
              return N.rsaOaep(encrypt, k.algorithm.hash.name, alg.label, k.data, data);
            }
            if (alg.name === 'AES-GCM') {
              if (![32, 64, 96, 104, 112, 120, 128].includes(alg.tagLength)) throw fail('OperationError', 'The tag length is not allowed.');
              return N.aes('AES-GCM', encrypt, k.data, data, alg.iv, alg.additionalData, alg.tagLength, 0);
            }
            if (alg.name === 'AES-CBC') {
              if (alg.iv.length !== 16) throw fail('OperationError', 'The AES-CBC iv is 16 bytes long.');
              return N.aes('AES-CBC', encrypt, k.data, data, alg.iv, '', 0, 0);
            }
            if (alg.name === 'AES-CTR') {
              if (alg.counter.length !== 16) throw fail('OperationError', 'The AES-CTR counter is 16 bytes long.');
              if (alg.length <= 0 || alg.length > 128) throw fail('OperationError', 'The AES-CTR length is 1 to 128 bits.');
              return N.aes('AES-CTR', encrypt, k.data, data, alg.counter, '', 0, alg.length);
            }
            return N.aesKw(encrypt, k.data, data);
          }

          function sign(alg, k, data, signature) {
            const verifying = signature !== undefined;
            if (alg.name === 'HMAC') {
              const mac = N.hmac(k.algorithm.hash.name, k.data, data);
              if (!verifying) return mac;
              let diff = mac.length ^ signature.length;
              for (let i = 0; i < mac.length; i++) diff |= mac.charCodeAt(i) ^ signature.charCodeAt(i % Math.max(signature.length, 1));
              return diff === 0;
            }
            if (k.type !== (verifying ? 'public' : 'private')) throw fail('InvalidAccessError', 'The key has the wrong type.');
            if (alg.name === 'ECDSA') return verifying ? N.ecdsaVerify(alg.hash.name, k.data, data, signature) : N.ecdsaSign(alg.hash.name, k.data, data);
            const pss = alg.name === 'RSA-PSS';
            const salt = pss ? alg.saltLength : 0;
            return verifying ? N.rsaVerify(pss, k.algorithm.hash.name, salt, k.data, data, signature) : N.rsaSign(pss, k.algorithm.hash.name, salt, k.data, data);
          }

          function deriveBits(alg, k, length) {
            if (alg.name === 'ECDH') {
              if (k.type !== 'private') throw fail('InvalidAccessError', 'The base key is no private key.');
              const peer = K(alg.public);
              if (peer.type !== 'public' || peer.algorithm.name !== 'ECDH' || peer.algorithm.namedCurve !== k.algorithm.namedCurve) {
                throw fail('InvalidAccessError', 'The public key is no ECDH public key of the same curve.');
              }
              const secret = N.ecdh(k.data, peer.data);
              if (length === null || length === undefined) return secret;
              if (length > secret.length * 8) throw fail('OperationError', 'The length is longer than the shared secret.');
              const bytes = Math.ceil(length / 8);
              let result = secret.slice(0, bytes);
              if (length % 8) result = result.slice(0, bytes - 1) + String.fromCharCode(result.charCodeAt(bytes - 1) & (0xff << (8 - length % 8)) & 0xff);
              return result;
            }
            if (length === null || length === undefined || length % 8 !== 0) throw fail('OperationError', 'The length is not a multiple of 8.');
            if (length === 0) return '';
            if (alg.name === 'PBKDF2') {
              if (alg.iterations === 0) throw fail('OperationError', 'PBKDF2 needs at least one iteration.');
              return N.pbkdf2(alg.hash.name, k.data, alg.salt, alg.iterations, length / 8);
            }
            if (length > 255 * (parseInt(alg.hash.name.slice(4), 10) === 1 ? 160 : parseInt(alg.hash.name.slice(4), 10))) {
              throw fail('OperationError', 'The length is too long for HKDF.');
            }
            return N.hkdf(alg.hash.name, k.data, alg.salt, alg.info, length / 8);
          }

          function keyLength(alg) {
            if (kinds[alg.name].kind === 'aes') return aesLength(alg.length);
            if (alg.name === 'HMAC') {
              const length = alg.length === undefined ? blockBits[alg.hash.name] : alg.length;
              if (length === 0) throw new TypeError('An HMAC key cannot be empty.');
              return length;
            }
            return null;
          }

          function formatOf(format) {
            format = String(format);
            if (!['raw', 'spki', 'pkcs8', 'jwk'].includes(format)) throw new TypeError('Unknown key format ' + format + '.');
            return format;
          }
          function keyData(format, data) {
            if (format === 'jwk') {
              if (data === null || typeof data !== 'object' || ArrayBuffer.isView(data) || data instanceof ArrayBuffer) throw new TypeError('The JWK is no object.');
              return Object.assign({}, data);
            }
            return source(data, 'The key data');
          }
          function args(list, count) {
            if (list.length < count) throw new TypeError('The method needs ' + count + ' arguments.');
          }
          function needKey(key, what) {
            if (!keys.has(key)) throw new TypeError(what + ' is not a CryptoKey.');
            return key;
          }

          // Every method returns a promise; its work runs on the engine's event loop (a microtask, as the GPU bindings' promises)
          // after the arguments were taken, so a page's whole chain of operations settles before its next frame.
          function run(prepare, list, count) {
            return new Promise((resolve, reject) => {
              let task;
              try { args(list, count); task = prepare(); } catch (e) { reject(e); return; }
              later(() => { try { resolve(call(task)); } catch (e) { reject(e); } });
            });
          }

          class SubtleCrypto {
            constructor() { illegal(); }
            digest(algorithm, data) {
              return run(() => { const alg = normalize('digest', algorithm); const bytes = source(data); return () => toBuffer(N.digest(alg.name, bytes)); }, arguments, 2);
            }
            generateKey(algorithm, extractable, keyUsages) {
              return run(() => {
                const alg = normalize('generateKey', algorithm); const usages = usagesOf(keyUsages);
                return () => generate(alg, Boolean(extractable), usages);
              }, arguments, 3);
            }
            importKey(format, keyData_, algorithm, extractable, keyUsages) {
              return run(() => {
                const f = formatOf(format); const data = keyData(f, keyData_);
                const alg = normalize('importKey', algorithm); const usages = usagesOf(keyUsages);
                return () => importKey(f, data, alg, Boolean(extractable), usages);
              }, arguments, 5);
            }
            exportKey(format, key) {
              return run(() => { const f = formatOf(format); needKey(key, 'key'); return () => exportKey(f, key); }, arguments, 2);
            }
            encrypt(algorithm, key, data) {
              return run(() => {
                const alg = normalize('encrypt', algorithm); needKey(key, 'key'); const bytes = source(data);
                return () => toBuffer(cipher(alg, useKey(key, alg, 'encrypt'), true, bytes));
              }, arguments, 3);
            }
            decrypt(algorithm, key, data) {
              return run(() => {
                const alg = normalize('decrypt', algorithm); needKey(key, 'key'); const bytes = source(data);
                return () => toBuffer(cipher(alg, useKey(key, alg, 'decrypt'), false, bytes));
              }, arguments, 3);
            }
            sign(algorithm, key, data) {
              return run(() => {
                const alg = normalize('sign', algorithm); needKey(key, 'key'); const bytes = source(data);
                return () => toBuffer(sign(alg, useKey(key, alg, 'sign'), bytes));
              }, arguments, 3);
            }
            verify(algorithm, key, signature, data) {
              return run(() => {
                const alg = normalize('verify', algorithm); needKey(key, 'key'); const sig = source(signature, 'The signature'); const bytes = source(data);
                return () => sign(alg, useKey(key, alg, 'verify'), bytes, sig);
              }, arguments, 4);
            }
            deriveBits(algorithm, baseKey, length) {
              const list = arguments;
              return run(() => {
                const alg = normalize('deriveBits', algorithm); needKey(baseKey, 'baseKey');
                const bits = length === undefined || length === null ? null : Math.trunc(Number(length));
                return () => toBuffer(deriveBits(alg, useKey(baseKey, alg, 'deriveBits'), bits));
              }, list, 2);
            }
            deriveKey(algorithm, baseKey, derivedKeyType, extractable, keyUsages) {
              return run(() => {
                const alg = normalize('deriveBits', algorithm); needKey(baseKey, 'baseKey');
                const importAlg = normalize('importKey', derivedKeyType);
                const lengthAlg = normalize('getKeyLength', derivedKeyType);
                const usages = usagesOf(keyUsages);
                return () => {
                  const k = useKey(baseKey, alg, 'deriveKey');
                  const bits = deriveBits(alg, k, keyLength(lengthAlg));
                  return importKey('raw', bits, importAlg, Boolean(extractable), usages);
                };
              }, arguments, 5);
            }
            wrapKey(format, key, wrappingKey, wrapAlgorithm) {
              return run(() => {
                const f = formatOf(format); needKey(key, 'key'); needKey(wrappingKey, 'wrappingKey');
                const alg = normalize('wrapKey', wrapAlgorithm);
                return () => {
                  const k = useKey(wrappingKey, alg, 'wrapKey');
                  const exported = exportKey(f, key);
                  const bytes = f === 'jwk' ? toBin(encoder.encode(JSON.stringify(exported))) : toBin(new Uint8Array(exported));
                  return toBuffer(cipher(alg, k, true, bytes));
                };
              }, arguments, 4);
            }
            unwrapKey(format, wrappedKey, unwrappingKey, unwrapAlgorithm, unwrappedKeyAlgorithm, extractable, keyUsages) {
              return run(() => {
                const f = formatOf(format); const wrapped = source(wrappedKey, 'The wrapped key'); needKey(unwrappingKey, 'unwrappingKey');
                const alg = normalize('unwrapKey', unwrapAlgorithm);
                const importAlg = normalize('importKey', unwrappedKeyAlgorithm);
                const usages = usagesOf(keyUsages);
                return () => {
                  const bytes = cipher(alg, useKey(unwrappingKey, alg, 'unwrapKey'), false, wrapped);
                  let data = bytes;
                  if (f === 'jwk') {
                    try { data = JSON.parse(decoder.decode(toBytes(bytes))); } catch (e) { throw fail('DataError', 'The unwrapped key is no JWK.'); }
                    data = keyData('jwk', data);
                  }
                  return importKey(f, data, importAlg, Boolean(extractable), usages);
                };
              }, arguments, 7);
            }
          }
          tag(SubtleCrypto, 'SubtleCrypto');

          if (native.secure) {
            const subtle = Object.create(SubtleCrypto.prototype);
            Object.defineProperty(Crypto.prototype, 'subtle', { get: () => subtle, enumerable: true, configurable: true });
            define('SubtleCrypto', SubtleCrypto);
            define('CryptoKey', CryptoKey);
          }

          return {
            inspect: (value) => {
              const k = keys.get(value);
              return k ? [k.type, k.extractable, k.algorithm, k.usages, k.data] : undefined;
            },
            create: (type, extractable, algorithm, usages, data) => makeKey(type, extractable, algorithm, usages, data),
          };
        })
        """;
}
