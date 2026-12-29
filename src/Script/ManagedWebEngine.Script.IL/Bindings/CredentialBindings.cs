using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// WebAuthn of a document in a secure context (#1494): <c>navigator.credentials</c>, Credential, PublicKeyCredential and the
/// authenticator responses, the JavaScript Jint runs (<see cref="CredentialScript"/>, contracts.md 9.102). The operation goes
/// to <see cref="IScriptHost.WebAuthn"/>, which checks the Permissions Policy and the RP ID, builds the client data and asks
/// the host's authenticator (conditional mediation included). Bytes cross as binary strings. Engine thread only.
/// </summary>
internal sealed class CredentialBindings
{
    private readonly Realm _realm;

    public CredentialBindings(Realm realm)
    {
        _realm = realm;
        var native = new JsObject(realm.ObjectPrototype);
        native.DefineOwn("request", new PropertySlot(new NativeFunction(realm, "request", 3, (_, args) => Request(args)), PropertyFlags.All));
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
            Complete(task!, done);
            return Undefined.Value;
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

    private static void Complete(Task<ScriptCredential> task, object done)
    {
        if (task.IsCanceled)
        {
            Operations.Call(done, Undefined.Value, [Runtime.CreateArray(["AbortError", "The operation was aborted."])], "done");
            return;
        }

        if (task.IsFaulted)
        {
            var failure = task.Exception.InnerException as ScriptCredentialException;
            Operations.Call(done, Undefined.Value, [Runtime.CreateArray([failure?.Name ?? "NotAllowedError",
                failure?.Message ?? "The operation either timed out or was not allowed."])], "done");
            return;
        }

        var credential = task.Result;
        var result = Runtime.CreateObject();
        Put(result, "available", credential.Available);
        Put(result, "rawId", Binary(credential.RawId));
        Put(result, "clientDataJSON", Binary(credential.ClientDataJson));
        Put(result, "attestationObject", credential.AttestationObject is { } attestation ? Binary(attestation) : null!);
        Put(result, "authenticatorData", Binary(credential.AuthenticatorData));
        Put(result, "signature", credential.Signature is { } signature ? Binary(signature) : null!);
        Put(result, "userHandle", credential.UserHandle is { } user ? Binary(user) : null!);
        Put(result, "transports", Runtime.CreateArray([.. credential.Transports]));
        Put(result, "attachment", credential.Attachment ?? null!);
        Put(result, "publicKey", credential.PublicKey is { } key ? Binary(key) : null!);
        Put(result, "alg", (double)credential.PublicKeyAlgorithm);
        Put(result, "rk", credential.ResidentKey is { } rk ? rk : Undefined.Value);
        Operations.Call(done, Undefined.Value, [null!, result], "done");
    }

    private static void Put(JsObject target, string name, object value) => target.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));

    private static string Binary(byte[] bytes) => System.Text.Encoding.Latin1.GetString(bytes);
}
