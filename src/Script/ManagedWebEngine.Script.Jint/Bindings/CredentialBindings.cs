using Jint;
using Jint.Native;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// WebAuthn of a document in a secure context (#1386): <c>navigator.credentials</c> (CredentialsContainer with create and
/// get for publicKey), Credential, PublicKeyCredential, AuthenticatorResponse, AuthenticatorAttestationResponse and
/// AuthenticatorAssertionResponse. The interfaces, the options' conversion, AbortSignal and the JSON forms are written in
/// JavaScript (<see cref="Source"/>); the operation itself goes to <see cref="IScriptHost.WebAuthn"/>, which checks the RP
/// ID, builds the client data and asks the host's authenticator. Bytes cross between the two sides as binary strings.
/// </summary>
internal sealed class CredentialBindings
{
    /// <summary>The script URL of the WebAuthn interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = CredentialScript.SourceUrl;

    private readonly Engine _engine;
    private readonly IScriptHost _host;

    public CredentialBindings(Engine engine, IScriptHost host)
    {
        _engine = engine;
        _host = host;
        var native = new JsObject(engine);
        native.Set("request", new ClrFunction(engine, "request", Request));
        engine.Call(engine.Evaluate(Prepared), native);
    }

    // request(operation, optionsJson, done): starts the operation; returns its abort function, or null without WebAuthn.
    // done(null, result) or done([name, message]) runs as a task of its own once the host has the outcome.
    private JsValue Request(JsValue thisValue, JsValue[] args)
    {
        var operation = TypeConverter.ToString(args[0]) switch
        {
            "create" => ScriptCredentialOperation.Create,
            "get" => ScriptCredentialOperation.Get,
            "conditional-get" => ScriptCredentialOperation.ConditionalGet,
            "cma" => ScriptCredentialOperation.IsConditionalMediationAvailable,
            _ => ScriptCredentialOperation.IsUserVerifyingPlatformAuthenticatorAvailable,
        };
        var json = TypeConverter.ToString(args[1]);
        var done = args[2];
        var abort = new CancellationTokenSource();
        Task<ScriptCredential>? task = null;
        var completion = new JintRealm.JintCallback(new ClrFunction(_engine, "complete", (_, _) =>
        {
            abort.Dispose();
            Complete(task!, done);
            JintRealm.RunPromiseJobs(_engine);
            return JsValue.Undefined;
        }), [], null);
        task = _host.WebAuthn(new ScriptCredentialRequest(operation, json), completion, abort.Token);
        if (task is null)
        {
            abort.Dispose();
            return JsValue.Null;
        }

        return new ClrFunction(_engine, "abort", (_, _) =>
        {
            try
            {
                abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already complete: nothing to abort.
            }

            return JsValue.Undefined;
        });
    }

    private void Complete(Task<ScriptCredential> task, JsValue done)
    {
        if (task.IsCanceled)
        {
            _engine.Call(done, Error("AbortError", "The operation was aborted."));
            return;
        }

        if (task.IsFaulted)
        {
            var failure = task.Exception.InnerException as ScriptCredentialException;
            _engine.Call(done, Error(failure?.Name ?? "NotAllowedError",
                failure?.Message ?? "The operation either timed out or was not allowed."));
            return;
        }

        var credential = task.Result;
        var result = new JsObject(_engine);
        result.Set("available", credential.Available);
        result.Set("rawId", Binary(credential.RawId));
        result.Set("clientDataJSON", Binary(credential.ClientDataJson));
        result.Set("attestationObject", credential.AttestationObject is { } attestation ? Binary(attestation) : JsValue.Null);
        result.Set("authenticatorData", Binary(credential.AuthenticatorData));
        result.Set("signature", credential.Signature is { } signature ? Binary(signature) : JsValue.Null);
        result.Set("userHandle", credential.UserHandle is { } user ? Binary(user) : JsValue.Null);
        result.Set("transports", new JsArray(_engine, [.. credential.Transports.Select(t => (JsValue)t)]));
        result.Set("attachment", credential.Attachment is { } attachment ? attachment : JsValue.Null);
        result.Set("publicKey", credential.PublicKey is { } key ? Binary(key) : JsValue.Null);
        result.Set("alg", credential.PublicKeyAlgorithm);
        result.Set("rk", credential.ResidentKey is { } rk ? rk : JsValue.Undefined);
        _engine.Call(done, JsValue.Null, result);
    }

    private JsArray Error(string name, string message) => new(_engine, [name, message]);

    private static JsString Binary(byte[] bytes)
    {
        var chars = new char[bytes.Length];
        for (var i = 0; i < bytes.Length; i++)
        {
            chars[i] = (char)bytes[i];
        }

        return new JsString(new string(chars));
    }

    // Parsed once per process: every secure document's realm evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(Source, SourceUrl);

    private const string Source = CredentialScript.Source;
}
