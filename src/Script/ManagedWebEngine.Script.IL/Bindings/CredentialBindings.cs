using System.Text;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// WebAuthn of a document in a secure context (#1575): <c>navigator.credentials</c>, Credential, PublicKeyCredential and the
/// authenticator responses, the JavaScript Jint runs (<see cref="CredentialScript"/>, contracts.md 9.102); the operation goes
/// to <see cref="IScriptHost.WebAuthn"/>, which checks the RP ID, builds the client data and asks the host's authenticator.
/// Bytes cross as binary strings. Engine thread only.
/// </summary>
internal sealed class CredentialBindings
{
    private readonly Realm _realm;

    public CredentialBindings(Realm realm)
    {
        _realm = realm;
        var native = new JsObject(realm.ObjectPrototype);
        native.DefineOwn("request", new PropertySlot(new NativeFunction(realm, "request", 0, (_, args) => Request(args)), PropertyFlags.All));
        realm.RunBindingScript(CredentialScript.Source, CredentialScript.SourceUrl, [native]);
    }

    // request(operation, optionsJson, done): starts the operation; returns its abort function, or null without WebAuthn.
    // done(null, result) or done([name, message]) runs as a task of its own once the host has the outcome.
    private object Request(object[] args)
    {
        var operation = Operations.ToString(WebIdl.Arg(args, 0)) switch
        {
            "create" => ScriptCredentialOperation.Create,
            "get" => ScriptCredentialOperation.Get,
            "conditional-get" => ScriptCredentialOperation.ConditionalGet,
            "cma" => ScriptCredentialOperation.IsConditionalMediationAvailable,
            _ => ScriptCredentialOperation.IsUserVerifyingPlatformAuthenticatorAvailable,
        };
        var json = Operations.ToString(WebIdl.Arg(args, 1));
        var done = WebIdl.Arg(args, 2);
        var abort = new CancellationTokenSource();
        Task<ScriptCredential>? task = null;
        var completion = _realm.CallbackOf(new NativeFunction(_realm, "complete", 0, (_, _) =>
        {
            abort.Dispose();
            return Complete(task!, done);
        }));
        task = _realm.Host.WebAuthn(new ScriptCredentialRequest(operation, json), completion, abort.Token);
        if (task is null)
        {
            abort.Dispose();
            return null!;
        }

        return new NativeFunction(_realm, "abort", 0, (_, _) =>
        {
            try
            {
                abort.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already complete: nothing to abort.
            }

            return Undefined.Value;
        });
    }

    private object Complete(Task<ScriptCredential> task, object done)
    {
        if (task.IsCanceled)
        {
            return Operations.Call(done, Undefined.Value, [Runtime.CreateArray(["AbortError", "The operation was aborted."])], "done");
        }

        if (task.IsFaulted)
        {
            var failure = task.Exception.InnerException as ScriptCredentialException;
            return Operations.Call(done, Undefined.Value, [Runtime.CreateArray([failure?.Name ?? "NotAllowedError",
                failure?.Message ?? "The operation either timed out or was not allowed."])], "done");
        }

        var credential = task.Result;
        var result = new JsObject(_realm.ObjectPrototype);
        void Field(string name, object value) => result.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));
        Field("available", credential.Available);
        Field("rawId", Binary(credential.RawId));
        Field("clientDataJSON", Binary(credential.ClientDataJson));
        Field("attestationObject", credential.AttestationObject is { } attestation ? Binary(attestation) : null!);
        Field("authenticatorData", Binary(credential.AuthenticatorData));
        Field("signature", credential.Signature is { } signature ? Binary(signature) : null!);
        Field("userHandle", credential.UserHandle is { } user ? Binary(user) : null!);
        Field("transports", Runtime.CreateArray([.. credential.Transports.Select(t => (object)t)]));
        Field("attachment", credential.Attachment is { } attachment ? attachment : null!);
        Field("publicKey", credential.PublicKey is { } key ? Binary(key) : null!);
        Field("alg", (double)credential.PublicKeyAlgorithm);
        Field("rk", credential.ResidentKey is { } rk ? rk : Undefined.Value);
        return Operations.Call(done, Undefined.Value, [null!, result], "done");
    }

    private static string Binary(byte[] bytes) => Encoding.Latin1.GetString(bytes);
}
