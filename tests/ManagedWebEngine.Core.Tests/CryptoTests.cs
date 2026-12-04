using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Web Crypto (#1246) on real pages of a local (loopback, so secure) server: known answers of the RFC and NIST vectors
/// (RSA's from an independent computation), round trips of every algorithm and format, the DOMException names, and keys
/// through postMessage, IndexedDB and a worker; each page logs what it saw.
/// </summary>
public sealed class CryptoTests
{
    private const string Helpers = """
        const log = (...a) => console.log(a.join(' '));
        const hex = (b) => [...new Uint8Array(b)].map((x) => x.toString(16).padStart(2, '0')).join('');
        const unhex = (h) => new Uint8Array(h.match(/../g).map((x) => parseInt(x, 16)));
        const text = (s) => new TextEncoder().encode(s);
        const s = crypto.subtle;
        const name = (p) => p.then(() => 'resolved', (e) => e.name);
        """;

    private const string RsaJwk = """{"kty": "RSA", "n": "yushLcQXbXBJI39kYXlIuIQ9zW5k1F8ccYL_A6TL7TTzirhRNGak6qpFJCsYAE2f5HdHCvNjkupruasULDDNkJezJTis1xz-hrp5gH22l2F04qxF6MW76vwDp9ExF-ibF9ZSaLcexmxFsmaCsQA2WUV5MrQxlhSJlvhbDZt1lHu-pSvGVanE_T2POl0JEQ5R-Ni1X9kEOqbEP2WGbrkwOoKbycieR13nydfr7sHZki_cUgqM6d-qc9ql_8KhtsMMpe6TE1quDcPEh70y7SZKcU5UW0TD04Z86F_R9uSA6tkLDHdUJqHUqHLOTdr5Fg8AfG4yAWI6oP2GrQOjS-GmVw", "e": "AQAB", "d": "KBffPWCyVFBMUzQ3jD7fjH2sjGuUhpWoVBFS-9BS7rJ4sF8MxHLHgQpVkPjmzCCKSCT9J3_Bm-SvlkbkPHsEEt62adNR60ryS4KKwUWVj0GVS7hIM97l618SBdWCgrvV8RbKv5_297Oq7b3tcrWdB3R_pvINnh6-tNKrgvvFdqnGVbsBr2VlIuu8Zh7s7JdQbBtMF1PwvO4I360LEx02bK3yTS-Dr3xMIMT7Uw9Nn4-HOdhyTBUFs1b7tPyaT0v_0b_TF7SL4fRDHrcC2OyBEZPDE5NPoe4vcRM8lx8riQaaVM5wNe_Q2VucTym5b-1KXU1JdzcF3aEeVyAt_gbKeQ", "p": "81mDXTW0xYoEcCYQWM-9_4xckwn7UKuYhzvvuNuHcw4YxerpG8LfrU8ywjK98hKB25tDA8QIpKwprXBnOccIKKVgXSREktH_kSUfFUhyz1oH5Ou_-yXAT8T6Hd_jd4eUPB63f2xYXkQ0g0V7GURXGyMvtm2kigLBKr_VpkpoHm0", "q": "1XePWqAkrBgWKXYYPPeCFRvtoQcze0bNHsqGS8hemxy1dJ65N9jFuVI7v4y2nEHgSCKXS2BVKJt9-8h3ULBmqzBEabNjdElsrZVOE4XBGjeK-_kR24jT7cVMkBTz5YBoJlfMqUku20EGLEuINnUpRTNzc2b46zkNzTkGvic9TVM", "dp": "4F0_iMjjit3diakOmVOwUdUP5WHmnFIZp1XTiBSfpazxmkkj87yQjjHfEr3F81Ks99UGzIoJjgpNwuNHyTWAiDkxx66Qqu2DPEeFiRHrCNJxRNc3gk8kKGfsU28BQkt2mJeZh5pVP1STNhTxkjI4PYULkJ82fShdARUt3svrg2E", "dq": "SLyLiUrGFCnE623FBokjtwOkLdlhTmEqpZJGvm3Q5rOalNk8rW3cua_uke9ljcrYnFvFB7cUbVjGTdPZ7BGfejdhKE8q1UXrlR4p03cg_Ejuv7r3vcFazUsMMpAhJxNg6afDIe_A2o7GhrNZ_4xeeqj0bt8odCYlsMb8qDCAr-c", "qi": "7Hnt0WgTIQGHw93BoOxSPqcFJ5kpeI3rnNnVp7KIu7taNW065dZ5tCdXx3HFjnRmivwWcnOcVMsV02CcYcfRba3pMm0PjHEhUGvTB1-2emon7hZvyE_gJ7HBKASk4rnG2T-0H6QMHuEwEKYtMVVP4qTX7rNNtFxXlD3apZewmUM"}""";

    [Fact]
    public async Task Every_algorithm_matches_its_known_answer()
    {
        var log = await Run("const jwk = " + RsaJwk + ";\n" + """
            for (const h of ['SHA-1', 'SHA-256', 'SHA-384', 'SHA-512']) log(h, hex(await s.digest(h, text('abc'))));
            const hk = await s.importKey('raw', text('Jefe'), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign', 'verify']);
            log('hmac', hex(await s.sign('HMAC', hk, text('what do ya want for nothing?'))));
            const pk = await s.importKey('raw', text('password'), 'PBKDF2', false, ['deriveBits']);
            log('pbkdf2', hex(await s.deriveBits({ name: 'PBKDF2', hash: 'SHA-1', salt: text('salt'), iterations: 1 }, pk, 160)));
            const ik = await s.importKey('raw', new Uint8Array(22).fill(11), 'HKDF', false, ['deriveBits']);
            log('hkdf', hex(await s.deriveBits({ name: 'HKDF', hash: 'SHA-256', salt: unhex('000102030405060708090a0b0c'), info: unhex('f0f1f2f3f4f5f6f7f8f9') }, ik, 336)));
            const nist = unhex('2b7e151628aed2a6abf7158809cf4f3c');
            const block = unhex('6bc1bee22e409f96e93d7e117393172a');
            const cbc = await s.importKey('raw', nist, 'AES-CBC', false, ['encrypt']);
            log('cbc', hex(await s.encrypt({ name: 'AES-CBC', iv: unhex('000102030405060708090a0b0c0d0e0f') }, cbc, block)).slice(0, 32));
            const ctr = await s.importKey('raw', nist, 'AES-CTR', false, ['encrypt']);
            log('ctr', hex(await s.encrypt({ name: 'AES-CTR', counter: unhex('f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff'), length: 64 }, ctr, block)));
            const gcm = await s.importKey('raw', new Uint8Array(16), 'AES-GCM', false, ['encrypt']);
            log('gcm', hex(await s.encrypt({ name: 'AES-GCM', iv: new Uint8Array(12) }, gcm, new Uint8Array(16))));
            const kek = await s.importKey('raw', unhex('000102030405060708090a0b0c0d0e0f'), 'AES-KW', false, ['wrapKey']);
            const data = await s.importKey('raw', unhex('00112233445566778899aabbccddeeff'), 'AES-GCM', true, ['encrypt']);
            log('kw', hex(await s.wrapKey('raw', data, kek, 'AES-KW')));
            const b64 = (h) => {
              const abc = 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_';
              let bits = '';
              for (const x of unhex(h)) bits += x.toString(2).padStart(8, '0');
              return bits.match(/.{1,6}/g).map((b) => abc[parseInt(b.padEnd(6, '0'), 2)]).join('');
            };
            const ecdh = { name: 'ECDH', namedCurve: 'P-256' };
            const mine = await s.importKey('jwk', { kty: 'EC', crv: 'P-256', d: b64('c88f01f510d9ac3f70a292daa2316de544e9aab8afe84049c62a9c57862d1433'),
              x: b64('dad0b65394221cf9b051e1feca5787d098dfe637fc90b9ef945d0c3772581180'), y: b64('5271a0461cdb8252d61f1c456fa3e59ab1f45b33accf5f58389e0577b8990bb3') }, ecdh, false, ['deriveBits']);
            const peer = await s.importKey('raw', unhex('04d12dfb5289c8d4f81208b70270398c342296970a0bccb74c736fc7554494bf6356fbf3ca366cc23e8157854c13c58d6aac23f046ada30f8353e74f33039872ab'), ecdh, false, []);
            log('ecdh', hex(await s.deriveBits({ name: 'ECDH', public: peer }, mine, 256)));
            const ecdsa = await s.importKey('raw', unhex('0460fed4ba255a9d31c961eb74c6356d68c049b8923b61fa6ce669622e60f29fb67903fe1008b8bc99a41ae9e95628bc64f2f1b20c2d7e9f5177a3c294d4462299'), { name: 'ECDSA', namedCurve: 'P-256' }, false, ['verify']);
            const rfc6979 = unhex('efd48b2aacb6a8fd1140dd9cd45e81d69d2c877b56aaf991c34d0ea84eaf3716f7cb1c942d657c41d436c7a1b6e29f65f3e900dbb9aff4064dc4ab2f843acda8');
            log('ecdsa', await s.verify({ name: 'ECDSA', hash: 'SHA-256' }, ecdsa, rfc6979, text('sample')), await s.verify({ name: 'ECDSA', hash: 'SHA-256' }, ecdsa, rfc6979, text('samplE')));
            const rsa = await s.importKey('jwk', jwk, { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' }, false, ['sign']);
            log('pkcs1', hex(await s.sign('RSASSA-PKCS1-v1_5', rsa, text('hello'))) === '505a14f31f6715e53589612df6d9843cd5434909355af34f8f51cb95c2060fa9b6319edb1a73fd51ad3983770e2eeba72bde8c1491c8956fd7c39d62e1f03ac4db929a3a34ec07205d7f42feabb457765692eb4451c0b1a4cd6f86f1e7528fa850bf5b7f11f280abf6f5f8102e948a43d71ff9c3a9b0d9f7cd12d36975bb09ea38a121b83942d12222fa7d4b58ee9ae501361d177382439bdc239a8b660e5613266be4af8485ac55efbffd713694c99fa8c408bba3c71153d2e0572e53a1400a95aa0b262d5e2427ff503dfc0f3193d22764f8a5275cba29f2e2b55bf00a29fbfb6729d89ce12ed7c66fad47d7740c2e7be53d99fc5775e80251be3bc23d063d');
            const pub = { kty: 'RSA', n: jwk.n, e: jwk.e };
            const pss = await s.importKey('jwk', pub, { name: 'RSA-PSS', hash: 'SHA-256' }, false, ['verify']);
            log('pss', await s.verify({ name: 'RSA-PSS', saltLength: 32 }, pss, unhex('8b239dee977bb3fffb2d6fb3cbecbce5c58e58a8a8f229990f14c72a25d5f8f23f2efb00a135edf841ada1873a553706ea67caad67a0354af4536946e170afa2bdc08c1becaec047400e3cb2d9f003b1a7e1cc923220c451f8919570b15caf0b0765bd2e331bd214bd6e9ea894b5be8c33be934c0bd19fd21a01f23dbc63003ecc157ad32d31f35c8f2cd309133934b083d9a94f7c95f0888e83610c5523d0f4106dfa7ad7ca464004e61823524eb9546207231f6f13ab03c447c1ddfc6f1dff0bacc44a126ca7813a326864429a7ebf88d40d3132bfa8f25c4d98a15418255217c7658bdf1400d0c119b744d547cf3de84e1515560d3e4b23df10ed544bbe42'), text('hello')));
            const oaep = await s.importKey('jwk', jwk, { name: 'RSA-OAEP', hash: 'SHA-256' }, false, ['decrypt']);
            log('oaep', new TextDecoder().decode(await s.decrypt('RSA-OAEP', oaep, unhex('c92c2e1d1c12a92fb98c721fcab55b68d709d3cbd58c62eafceb5fcf43b6f5e392ea8e29185c780959063104be044ee9468cfe5058a813d72ad5626fbe77d77f9f7ba897c93a4ec3d7c317957ab86fc6a1245915a8264d7d9e3bf1297ee5f224c5c7c0ba70cefe74e0fc465365b2e4ae03e7cd93ee4134ddd9d75baf46286fdd98bd088c5be0cc666a1b2aee6ba50c3689b4ec9b2edfde46eb19cffaac10d43800fb33dd8f7873508613d9b5eb31822af588d562cabfd91a16344257e59b3cc638775b16dd92bdcd89742a7a9d7534d97d97a20a3aca27d452ed1c8e94cfc5c610ba6b31837fccb4acded820b0630e6f0fbb5ae0d685fe487292793d79d7dfc3'))));
            """);

        Assert.Equal([
            "SHA-1 a9993e364706816aba3e25717850c26c9cd0d89d",
            "SHA-256 ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad",
            "SHA-384 cb00753f45a35e8bb5a03d699ac65007272c32ab0eded1631a8b605a43ff5bed8086072ba1e7cc2358baeca134c825a7",
            "SHA-512 ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f",
            "hmac 5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843",
            "pbkdf2 0c60c80f961f0e71f3a9b524af6012062fe037a6",
            "hkdf 3cb25f25faacd57a90434f64d0362f2a2d2d0a90cf1a5a4c5db02d56ecc4c5bf34007208d5b887185865",
            "cbc 7649abac8119b246cee98e9b12e9197d",
            "ctr 874d6191b620e3261bef6864990db6ce",
            "gcm 0388dace60b6a392f328c2b971b2fe78ab6e47d42cec13bdf53a67b21257bddf",
            "kw 1fa68b0a8112b447aef34bd8fb5a7b829d3e862371d2cfe5",
            "ecdh d6840f6b42f6edafd13116e0e12565202fef8e9ece7dce03812464d04b9442de",
            "ecdsa true false",
            "pkcs1 true",
            "pss true",
            "oaep hello",
        ], log);
    }

    [Fact]
    public async Task Keys_round_trip_through_every_operation_and_format_and_errors_have_their_names()
    {
        var log = await Run("""
            const msg = text('round trip');
            for (const n of ['AES-GCM', 'AES-CBC', 'AES-CTR']) {
              const k = await s.generateKey({ name: n, length: 256 }, true, ['encrypt', 'decrypt']);
              const p = { name: n, iv: new Uint8Array(n === 'AES-GCM' ? 12 : 16), counter: new Uint8Array(16), length: 64 };
              const jwk = await s.exportKey('jwk', k);
              const back = await s.importKey('jwk', jwk, n, false, ['decrypt']);
              const sealed = await s.encrypt(p, k, msg);
              const opened = await s.decrypt(p, back, sealed);
              log(n, k.type, k.algorithm.length, new TextDecoder().decode(opened));
            }
            const hmac = await s.generateKey({ name: 'HMAC', hash: 'SHA-512' }, true, ['sign', 'verify']);
            const mac = await s.sign('HMAC', hmac, msg);
            log('HMAC', hmac.algorithm.length, hmac.algorithm.hash.name, await s.verify('HMAC', hmac, mac, msg));
            const signers = [['ECDSA', { name: 'ECDSA', hash: 'SHA-384' }], ['RSASSA-PKCS1-v1_5', 'RSASSA-PKCS1-v1_5'], ['RSA-PSS', { name: 'RSA-PSS', saltLength: 32 }]];
            for (let i = 0; i < signers.length; i++) {
              const n = signers[i][0];
              const sign = signers[i][1];
              const alg = n === 'ECDSA' ? { name: n, namedCurve: 'P-521' } : { name: n, modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: 'SHA-256' };
              const pair = await s.generateKey(alg, true, ['sign', 'verify']);
              const pkcs8 = await s.exportKey('pkcs8', pair.privateKey);
              const spki = await s.exportKey('spki', pair.publicKey);
              const jwk = await s.exportKey('jwk', pair.publicKey);
              const priv = await s.importKey('pkcs8', pkcs8, alg, false, ['sign']);
              const pub = await s.importKey('spki', spki, alg, true, ['verify']);
              const pubJwk = await s.importKey('jwk', jwk, alg, true, ['verify']);
              const sig = await s.sign(sign, priv, msg);
              log(n, pair.privateKey.type, pair.publicKey.usages.join(), await s.verify(sign, pub, sig, msg), await s.verify(sign, pubJwk, sig, text('other')));
            }
            const a = await s.generateKey({ name: 'ECDH', namedCurve: 'P-384' }, true, ['deriveKey', 'deriveBits']);
            const b = await s.generateKey({ name: 'ECDH', namedCurve: 'P-384' }, true, ['deriveKey', 'deriveBits']);
            const bPoint = await s.exportKey('raw', b.publicKey);
            const bRaw = await s.importKey('raw', bPoint, { name: 'ECDH', namedCurve: 'P-384' }, true, []);
            const ab = await s.deriveKey({ name: 'ECDH', public: bRaw }, a.privateKey, { name: 'AES-GCM', length: 128 }, true, ['encrypt']);
            const ba = await s.deriveBits({ name: 'ECDH', public: a.publicKey }, b.privateKey, 128);
            const abRaw = await s.exportKey('raw', ab);
            log('ECDH', hex(abRaw) === hex(ba));
            const oaep = await s.generateKey({ name: 'RSA-OAEP', modulusLength: 2048, publicExponent: new Uint8Array([1, 0, 1]), hash: 'SHA-1' }, true, ['encrypt', 'decrypt', 'wrapKey', 'unwrapKey']);
            const secret = await s.generateKey({ name: 'AES-CBC', length: 128 }, true, ['encrypt']);
            const wrapped = await s.wrapKey('jwk', secret, oaep.publicKey, 'RSA-OAEP');
            const unwrapped = await s.unwrapKey('jwk', wrapped, oaep.privateKey, 'RSA-OAEP', 'AES-CBC', true, ['encrypt']);
            const secretRaw = hex(await s.exportKey('raw', secret));
            const unwrappedRaw = hex(await s.exportKey('raw', unwrapped));
            log('RSA-OAEP', unwrappedRaw === secretRaw);
            const kw = await s.generateKey({ name: 'AES-KW', length: 192 }, false, ['wrapKey', 'unwrapKey']);
            const kwWrapped = await s.wrapKey('raw', secret, kw, 'AES-KW');
            const back = await s.unwrapKey('raw', kwWrapped, kw, 'AES-KW', 'AES-CBC', true, ['encrypt']);
            const backRaw = hex(await s.exportKey('raw', back));
            log('AES-KW', backRaw === secretRaw);
            const pbkdf2 = await s.importKey('raw', text('pw'), 'PBKDF2', false, ['deriveKey']);
            const derived = await s.deriveKey({ name: 'PBKDF2', salt: text('salt'), iterations: 1000, hash: 'SHA-256' }, pbkdf2, { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
            log('PBKDF2', derived.algorithm.name, derived.algorithm.length, derived.extractable);
            const gcmKey = await s.importKey('raw', new Uint8Array(16), 'AES-GCM', false, ['decrypt']);
            log('errors',
              await name(s.digest('MD5', msg)),
              await name(s.exportKey('raw', pbkdf2)),
              await name(s.decrypt({ name: 'AES-GCM', iv: new Uint8Array(12) }, gcmKey, new Uint8Array(20))),
              await name(s.importKey('raw', new Uint8Array(5), 'AES-GCM', false, ['encrypt'])),
              await name(s.generateKey({ name: 'AES-GCM', length: 128 }, false, ['sign'])),
              await name(s.digest('SHA-256')));
            log('random', crypto.getRandomValues(new Uint8Array(16)).length, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/.test(crypto.randomUUID()));
            try { crypto.getRandomValues(new Uint8Array(65537)); } catch (e) { log('quota', e.name); }
            try { crypto.getRandomValues(new Float32Array(4)); } catch (e) { log('type', e.name); }
            log('secure', isSecureContext, String(crypto.subtle), String(hmac));
            """);

        Assert.Equal([
            "AES-GCM secret 256 round trip",
            "AES-CBC secret 256 round trip",
            "AES-CTR secret 256 round trip",
            "HMAC 1024 SHA-512 true",
            "ECDSA private verify true false",
            "RSASSA-PKCS1-v1_5 private verify true false",
            "RSA-PSS private verify true false",
            "ECDH true",
            "RSA-OAEP true",
            "AES-KW true",
            "PBKDF2 HMAC 512 false",
            "errors NotSupportedError InvalidAccessError OperationError DataError SyntaxError TypeError",
            "random 16 true",
            "quota QuotaExceededError",
            "type TypeMismatchError",
            "secure true [object SubtleCrypto] [object CryptoKey]",
        ], log);
    }

    [Fact]
    public async Task Keys_survive_post_message_indexed_db_and_a_worker()
    {
        var log = await Run("""
            const key = await s.generateKey({ name: 'AES-GCM', length: 128 }, true, ['encrypt', 'decrypt']);
            const raw = hex(await s.exportKey('raw', key));
            async function check(k) {
              const exported = hex(await s.exportKey('raw', k));
              return [k instanceof CryptoKey, k.type, k.extractable, k.algorithm.name, k.algorithm.length, k.usages.join(), exported === raw].join(' ');
            }
            const channel = new MessageChannel();
            const viaPort = new Promise((ok) => { channel.port2.onmessage = (e) => ok(e.data); });
            channel.port1.postMessage({ key });
            const posted = await viaPort;
            log('port', await check(posted.key));
            const open = indexedDB.open('keys', 1);
            open.onupgradeneeded = () => open.result.createObjectStore('k');
            const db = await new Promise((ok) => { open.onsuccess = () => ok(open.result); });
            await new Promise((ok) => { const t = db.transaction('k', 'readwrite'); t.objectStore('k').put(key, 1); t.oncomplete = ok; });
            const stored = await new Promise((ok) => { const r = db.transaction('k').objectStore('k').get(1); r.onsuccess = () => ok(r.result); });
            log('idb', await check(stored));
            const pair = await s.generateKey({ name: 'ECDSA', namedCurve: 'P-256' }, false, ['sign', 'verify']);
            const worker = new Worker('/worker.js');
            const answer = new Promise((ok) => { worker.onmessage = (e) => ok(e.data); });
            worker.postMessage(pair);
            const back = await answer;
            log('worker', back.ok, back.publicKey.type, await s.verify({ name: 'ECDSA', hash: 'SHA-256' }, back.publicKey, back.sig, text('from worker')));
            """, worker: """
            onmessage = async (e) => {
              const sig = await crypto.subtle.sign({ name: 'ECDSA', hash: 'SHA-256' }, e.data.privateKey, new TextEncoder().encode('from worker'));
              postMessage({ ok: e.data.privateKey instanceof CryptoKey && !e.data.privateKey.extractable, publicKey: e.data.publicKey, sig });
            };
            """);

        Assert.Equal([
            "port true secret true AES-GCM 128 encrypt,decrypt true",
            "idb true secret true AES-GCM 128 encrypt,decrypt true",
            "worker true public true",
        ], log);
    }

    private static async Task<List<string>> Run(string script, string worker = "")
    {
        var page = "<!DOCTYPE html><script>" + Helpers + "(async () => { try {\n" + script + "\n} catch (e) { log('failed', e && e.name, e && e.message); } log('end'); })();</script>";
        await using var server = LocalHttpServer.Respond(request => request.Target == "/worker.js"
            ? LocalHttpServer.Response("HTTP/1.1 200 OK", worker, ("Content-Type", "text/javascript"))
            : LocalHttpServer.Response("HTTP/1.1 200 OK", page, ("Content-Type", "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
            IndexedDb = new MemoryIndexedDbBackend(),
        });
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), server.Url("/")), token);
        var log = new List<string>();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await foreach (var message in connection.ReadMessagesAsync(timeout.Token))
            {
                Assert.IsNotType<EngineFault>(message);
                switch (message)
                {
                    case FrameReady frame:
                        await connection.SendAsync(new FrameAck(frame.Page, frame.FrameId), token);
                        break;
                    case ConsoleMessage console when console.Text == "end":
                        return log;
                    case ConsoleMessage console:
                        log.Add(console.Text);
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
        }

        throw new TimeoutException("The page did not finish: " + string.Join(" | ", log));
    }
}
