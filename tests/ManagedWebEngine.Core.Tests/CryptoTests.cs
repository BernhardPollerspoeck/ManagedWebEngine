using ManagedWebEngine.Contracts.Tests.Net;
using ManagedWebEngine.Host;
using ManagedWebEngine.Html.AngleSharp;
using ManagedWebEngine.Net.HttpClient;
using ManagedWebEngine.Script;
using ManagedWebEngine.Script.IL;
using ManagedWebEngine.Script.Jint;
using ManagedWebEngine.WebApi.Storage;

namespace ManagedWebEngine.Core.Tests;

/// <summary>
/// Web Crypto (#1246) on real pages of a local (loopback, so secure) server: known answers of the RFC and NIST vectors
/// (RSA's from Wycheproof), round trips of every algorithm and format, the DOMException names, and keys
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

    // Wycheproof (github.com/C2SP/wycheproof, testvectors_v1): one RSA 2048 key of rsa_signature_2048_sha256_test.json,
    // rsa_pss_2048_sha256_mgf1_32_test.json and rsa_oaep_2048_sha256_mgf1sha256_test.json, as its private JWK and its SPKI.
    private const string RsaJwk = """{"kty": "RSA", "n": "orRRoH0KpfluRVZxUTVQUUqKW0YuvvcXCU-h_ugiJOY3-XRtP3yv0xh42AMltu9aFwD2WQO0aUKeidbqyIRQl7WrOTGJ25JRLtincRoSU_rNIPecFegkfz0-QuRuSMmOJUov6XZTE6A-_48X4aApOXofomqNzib0kO2BKZYV2YFMItphBCjgnH2WWFlCZvXAIdD87KCNlFoSvoLeTR7Oa0wDFFtdNJXU7VQR64eNrwX9evw-Ca2g8RJkIvWQl1oZaYFvSGmLy7obTZyuedRg2Pn4Xnl1AF2bwixOWsD3waRdElaaYoB9O5oC5aUw53MGb0U9H1tMLpz3ggKD90K51Q", "e": "AQAB", "d": "JM3GIxf11ypva6bMljKJmwHR_yiGfXL2FoiZW8hVpOQgqEBSUAib2xPPjglUOCe3SLnSf7srTZ4gr4xaaoYnltGkzBitFupni8G9SoO7vpxeV0U7XOc4jkGjukzit3tEOKIp6VT3INrgNT3AiKyKdrJtwnb44beFHd1jmK0W_y54GVEjubA26UXDjJ0SQ09t92_iI1nrPhrJwBFnj8km-tOuR1pP__9V_rLRR-nIlPTA4ppZnnYkYkgtlov0J4CUX8DSwxxXPEQxuPT-i4xnvsgVq9RPeobtyhwjCHNzWNLCrl4uDi2t9zCYAmI3flixO32ZkgYKC8hwzP20qTGe4Q", "p": "3EMQUPeC6JT7UkgkfZjLfVi40eJPO1XQQcVuTeCGsNW7AovaQu610jTVaB5YCdQV5qKJrUz794-Xj2w1gU9Q7r_xxbgKafeI6B5rq13ap4Np1lnRQ-xvF-eYE6V1z62cVpFWuQET4ukRCtnntIock0im5lMyEZEpDqNs-zpbGPE", "q": "vRqB55d_mJgSInOuMiK1mOpfsZ606rw4MIpeMhlmA7LlAP-3n1uIaBZhHevEcvrEVUQHC-sFfJQTeKaGivO3oD0_mIDsR9XgiblPveVCq6mujXLFcIjXq_WxMfOQmPe8Fg-QU2q8lJL9Tgbz7XKZ1Ll7sDZ3IH2VZp8UDPvCDyU", "dp": "qUtSiyjykVmRIdkZUv_Rx_IdfBR52Z1HiIX7Fhhw7hIYvwhHJhLb5Ul-jZxlBojgnHhpYa4-LDVNxIrjRRR1nEwjxFiEiJYdwGtBTmHA4ef7vSkj0xUy_iifltoiBxHljBQBmAjgBBQnaTO7B-TvubSps3ZWkXIFIJ8z8JUV18E", "dq": "OvDnKpM67wn_JQPfeLr-1THAL_GivEN8VAzcvUrTVDXPURdjWWVDSAYpsRTKf3gP9--jLqDLbgANbZ6h8u9x_Zz5lIQioWVVfjfnVe3-cNkLkgUC60eLyYpj94jOOg-FbW7eclGjg7-o-kgKgaklr3s8xTjEurjJ91l_-2gBHY0", "qi": "JkD7-8_vsWPueoe2SDpm7kH5VtkPqKeTm_wELuCSSxt5k9BEX3WNUZM-hRecAyCwyWi0ipHDi1vpI-EJfAxWL4jUIpS2onWbr6VCinTxJwh05F9vzGDyFgLeXszRQ88xJB9ZIbWtOYP7VO8XvjsoU2flDJmcZyR7VS_kv86UX3s"}""";

    private const string RsaSpki = "30820122300d06092a864886f70d01010105000382010f003082010a0282010100a2b451a07d0aa5f96e455671513550514a8a5b462ebef717094fa1fee82224e637f9746d3f7cafd31878d80325b6ef5a1700f65903b469429e89d6eac8845097b5ab393189db92512ed8a7711a1253facd20f79c15e8247f3d3e42e46e48c98e254a2fe9765313a03eff8f17e1a029397a1fa26a8dce26f490ed81299615d9814c22da610428e09c7d9658594266f5c021d0fceca08d945a12be82de4d1ece6b4c03145b5d3495d4ed5411eb878daf05fd7afc3e09ada0f1126422f590975a1969816f48698bcbba1b4d9cae79d460d8f9f85e7975005d9bc22c4e5ac0f7c1a45d12569a62807d3b9a02e5a530e773066f453d1f5b4c2e9cf7820283f742b9d50203010001";

    [Fact]
    public async Task Every_algorithm_matches_its_known_answer()
    {
        var log = await Run("const jwk = " + RsaJwk + ";\nconst spki = '" + RsaSpki + "';\n" + """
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
            // RSA: Wycheproof vectors (tcId in brackets); PKCS #1 v1.5 signatures are deterministic, so signing must give the vector.
            const rsa = await s.importKey('jwk', jwk, { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' }, false, ['sign']);
            const pkcs1Sig = await s.sign('RSASSA-PKCS1-v1_5', rsa, unhex('0000000000000000000000000000000000000000'));
            const rsaPub = await s.importKey('spki', unhex(spki), { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' }, false, ['verify']);
            const pkcs1Good = await s.verify('RSASSA-PKCS1-v1_5', rsaPub, unhex('8a1b220cb2ab415dc760eb7f5bb10335a3cca269d7dbbf7d0962ba79f9cf7b43a5fc09c99a1584f07403473d6c189a836897a5b6f8ea9fa22d601e6ba5f7411fe27c638b81b1a22363583a80fce8c7df3e40fb51bd0e60d0a6653f79f3bcb7ec3e9dc14cfb5b31ab1735bca692d50ac03f979dda92747c6430f8045efa3513ba6e0ce3e9e35570e1c30c8ebe589b44192e1344ca83dfa576fc6fdc7bf1cd7cee875b001c8c02ce8d602769e4bd9d241c4857182a0089a8b67644e73eef105c550efa47a40874289395ac0c4e02fd4ba98e130a4c2d1b95521c6af4a002ac3bdc6e52122ae4c08cc3da1c896e059acbddec574ac0432f6103dd97273d8803c102'), unhex('0000000000000000000000000000000000000000'));
            const pkcs1Bad = await s.verify('RSASSA-PKCS1-v1_5', rsaPub, unhex('8a0e82d4f334aca72a718b6f8f643f69c6048d619d5eba71263a5d2d3ac7a7af133b780c7595ca2c982c006e861948f543cd0210c758691f9626842c25de2843ea314ca8eff285d47e0cffa54180af416004017034962a80a5959c3d3f1bfc154a4824462a93c014f6dfe920824f414a6e30e0e5944d480b99949ec7bf64c4a7461575933b17d7d6b0178b5192392ace3ed8469e8ac1dacae51ad5d3ad73dcb213e056d04596e64d8c0703def3110c7cecc93ba8ac8059f0f3d66b89d8712c62b41d407e4b4a104f4569558b0290c213cad6d0653898b9df8f4a453ab07d13bfb7598d505abbd0c4987e4f1ac66e1a523e113e370ab7cf990f0cc63f50f4f0a4'), unhex('313233343030'));
            log('pkcs1 [2, 9]', hex(pkcs1Sig) === '8a1b220cb2ab415dc760eb7f5bb10335a3cca269d7dbbf7d0962ba79f9cf7b43a5fc09c99a1584f07403473d6c189a836897a5b6f8ea9fa22d601e6ba5f7411fe27c638b81b1a22363583a80fce8c7df3e40fb51bd0e60d0a6653f79f3bcb7ec3e9dc14cfb5b31ab1735bca692d50ac03f979dda92747c6430f8045efa3513ba6e0ce3e9e35570e1c30c8ebe589b44192e1344ca83dfa576fc6fdc7bf1cd7cee875b001c8c02ce8d602769e4bd9d241c4857182a0089a8b67644e73eef105c550efa47a40874289395ac0c4e02fd4ba98e130a4c2d1b95521c6af4a002ac3bdc6e52122ae4c08cc3da1c896e059acbddec574ac0432f6103dd97273d8803c102', pkcs1Good, pkcs1Bad);
            const pss = await s.importKey('spki', unhex(spki), { name: 'RSA-PSS', hash: 'SHA-256' }, false, ['verify']);
            const pssGood = await s.verify({ name: 'RSA-PSS', saltLength: 32 }, pss, unhex('0658c68fe0895646056d9bca422a64fe48813b4e14f0c8c4122e56d345b6813dc6286ffde014617e351c7af0a0d2c0f285def79cb734e1e055a25fa6fddc1c07da17b4b235c637413b1849c24311fa72331f4c0458c364a4916de8619b884d7e37288fad12926fc091f4851686a04fd0a504dbce3db370663a6ea6128fea86c2ca94c63e0d34d7f2c845b5d71d9a5e544451f524a451acb85c49bba7864e0a34a48613a819caf3dfd0d510c940f1df21c3373915be1f3509a557fa4d5a4e9f273e85467961133e2482c0907386454228fb0246638616fc31bbb6fa7c2361b8035994eec69a923f4c0bb0ba8696dfe8b1400c2398d7b343fdf498b1116c8de602'), unhex('0000000000000000000000000000000000000000'));
            const pssBad = await s.verify({ name: 'RSA-PSS', saltLength: 32 }, pss, unhex('67d1d1c0a398148625317c3f5e44b738bdf461c27a59594b39ebb2aebef233c7809379e54411411b82d2e7ac88f989b58373d532c758baea121878ce9759441738d121881c1fa2d04421f02dd565b12770d844611ed1873a0b64d822709a6b78d6d3892b294404bce6711001d6c3a54546c76a1d17819674b0be904497a233b466fe4becc832dee740f9ab79e5b9f5db0b0f9aac0084ba05cebf42303b5ca2ad95e3d61b29ed6475545c02e93e7b0e118af92f5cddb1faeb2cbc23c9e69c120e29df7fe31991e887b3b29e77688c60e80be65cccf3d7861a7a14c39e6a6e5645568e2cc5e4a17b75db1dd415aadb45e112a9b582b2ff6e82a43d7a7347b7b56d'), unhex('313233343030'));
            log('pss [2, 62]', pssGood, pssBad);
            const oaep = await s.importKey('jwk', jwk, { name: 'RSA-OAEP', hash: 'SHA-256' }, false, ['decrypt']);
            const oaepPlain = await s.decrypt('RSA-OAEP', oaep, unhex('207180c340658b5154ae45d2e4e7326a0997c683a26b595e536a29333c4b66149af85e029d5419a39e3a147b221516ffd86b6b4b66c3e0c4c49fe8c57a2f5c37b8704b9b592b80db9cd788a4ed51ab4f0a1cbed63bd18d1f06a22f225866b0c2c417cb23473b7ba4250b1353bd2e5b4f0f937cd2efe5fa38db3c295f7748b970088657db4aa9a76e1ee6fbff166ec1861d00d085326c7384bdd1bc2f400d4f74dbdfadaf3fdc46073e668573e02030b9eb5af58eb540c66677a771194479ec0098d858a2ea45d0ba1e6b32440dfbac745000554d51a17684ca964b02a74d479f1d432ef763ef4059715a4348cfe36a215359712f25b6977903be4adb92febbf6'));
            log('oaep [2]', hex(oaepPlain) === '0000000000000000000000000000000000000000');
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
            "pkcs1 [2, 9] true true false",
            "pss [2, 62] true false",
            "oaep [2] true",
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
            const verifyOnly = await s.importKey('raw', text('mac key'), { name: 'HMAC', hash: 'SHA-256' }, true, ['verify']);
            try { verifyOnly.usages.push('sign'); } catch (e) { log('usages frozen', e.name); }
            verifyOnly.algorithm.name = 'AES-GCM';
            verifyOnly.algorithm.hash.name = 'SHA-1';
            const cachedSlots = verifyOnly.usages === verifyOnly.usages && verifyOnly.algorithm === verifyOnly.algorithm;
            const tamperedJwk = await s.exportKey('jwk', verifyOnly);
            const tamperedPort = new MessageChannel();
            const tamperedClone = new Promise((ok) => { tamperedPort.port2.onmessage = (e) => ok(e.data); });
            tamperedPort.port1.postMessage(verifyOnly);
            const clonedKey = await tamperedClone;
            log('tampered', cachedSlots, await name(s.sign('HMAC', verifyOnly, msg)), tamperedJwk.alg, tamperedJwk.key_ops.join(),
              clonedKey.algorithm.name, clonedKey.algorithm.hash.name, clonedKey.usages.join());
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
            "usages frozen TypeError",
            "tampered true InvalidAccessError HS256 verify HMAC SHA-256 verify",
            "random 16 true",
            "quota QuotaExceededError",
            "type TypeMismatchError",
            "secure true [object SubtleCrypto] [object CryptoKey]",
        ], log);
    }

    // On Jint and on the own engine (#1494): a CryptoKey goes through the structured clone of both.
    [Theory]
    [InlineData("jint")]
    [InlineData("il")]
    public async Task Keys_survive_post_message_indexed_db_and_a_worker(string engine)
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
            """, engine == "il" ? new ILScriptEngine() : null);

        Assert.Equal([
            "port true secret true AES-GCM 128 encrypt,decrypt true",
            "idb true secret true AES-GCM 128 encrypt,decrypt true",
            "worker true public true",
        ], log);
    }

    [Fact]
    public async Task A_page_over_plain_http_and_its_srcdoc_frame_have_crypto_without_subtle()
    {
        var page = """
            <!DOCTYPE html><script>
            console.log('page', isSecureContext, typeof crypto.getRandomValues, typeof crypto.randomUUID, typeof crypto.subtle, typeof CryptoKey);
            </script>
            <iframe srcdoc="<script>console.log('frame', isSecureContext, typeof crypto.subtle); console.log('end');</script>"></iframe>
            """;
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new OnePage(page),
            Html = new AngleSharpHtmlParser(),
            Script = new JintScriptEngine(),
        });

        var log = await Collect(connection, "http://example.test/");

        Assert.Equal(["page false function function undefined undefined", "frame false undefined"], log);
    }

    private static async Task<List<string>> Run(string script, string worker = "", IScriptEngine? engine = null)
    {
        var page = "<!DOCTYPE html><script>" + Helpers + "(async () => { try {\n" + script + "\n} catch (e) { log('failed', e && e.name, e && e.message); } log('end'); })();</script>";
        await using var server = LocalHttpServer.Respond(request => request.Target == "/worker.js"
            ? LocalHttpServer.Response("HTTP/1.1 200 OK", worker, ("Content-Type", "text/javascript"))
            : LocalHttpServer.Response("HTTP/1.1 200 OK", page, ("Content-Type", "text/html; charset=utf-8")));
        await using var connection = InProcessEngine.Start(Fakes.Services() with
        {
            Http = new HttpClientTransport(),
            Html = new AngleSharpHtmlParser(),
            Script = engine ?? new JintScriptEngine(),
            IndexedDb = new MemoryIndexedDbBackend(),
        });
        return await Collect(connection, server.Url("/"));
    }

    /// <summary>Opens <paramref name="url"/> and collects the page's console lines until it logs "end".</summary>
    private static async Task<List<string>> Collect(IEngineConnection connection, string url)
    {
        var token = TestContext.Current.CancellationToken;
        await connection.SendAsync(new CreatePage(new PageId(1), 400, 300, 1), token);
        await connection.SendAsync(new Navigate(new PageId(1), new NavigationId(1), url), token);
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

    private sealed class OnePage(string html) : Net.IHttpTransport
    {
        public Task<Net.HttpResponse> SendAsync(Net.HttpRequest request, CancellationToken cancellationToken)
        {
            var headers = new Net.HeaderList();
            headers.Add("Content-Type", "text/html; charset=utf-8");
            return Task.FromResult(new Net.HttpResponse
            {
                Url = request.Url,
                Status = 200,
                StatusText = "OK",
                Headers = headers,
                Protocol = Net.HttpProtocol.Http11,
                Body = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(html)),
            });
        }
    }
}
