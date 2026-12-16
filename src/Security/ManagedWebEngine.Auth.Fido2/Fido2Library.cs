using System.Runtime.InteropServices;

namespace ManagedWebEngine.Auth.Fido2;

/// <summary>
/// The system's libfido2 (BSD-2-Clause, <c>libfido2.so.1</c>, the distribution's libfido2-1; loaded dynamically, never shipped)
/// behind <see cref="IFido2Library"/>: own thin P/Invoke bindings of the functions the authenticator calls.
/// </summary>
internal sealed unsafe partial class Fido2Library : IFido2Library
{
    public const string Name = "libfido2.so.1";

    // fido_opt_t
    private const int OptOmit = 0, OptTrue = 2;

    private static readonly Lazy<bool> Loaded = new(() =>
    {
        if (!OperatingSystem.IsLinux() || !NativeLibrary.TryLoad(Name, out _))
        {
            return false;
        }

        fido_init(0);
        return true;
    });

    /// <summary>True when libfido2 loads (and fido_init ran); false on other systems or without the library.</summary>
    public static bool TryLoad() => Loaded.Value;

    public IReadOnlyList<string> DevicePaths()
    {
        const int max = 16;
        var list = fido_dev_info_new(max);
        try
        {
            nuint found = 0;
            if (fido_dev_info_manifest(list, max, &found) != Fido2Error.Ok)
            {
                return [];
            }

            var paths = new List<string>();
            for (nuint i = 0; i < found; i++)
            {
                if (Marshal.PtrToStringUTF8(fido_dev_info_path(fido_dev_info_ptr(list, i))) is { } path)
                {
                    paths.Add(path);
                }
            }

            return paths;
        }
        finally
        {
            fido_dev_info_free(&list, max);
        }
    }

    public int Open(string path, out IFido2Device? device)
    {
        var handle = fido_dev_new();
        var result = fido_dev_open(handle, path);
        if (result != Fido2Error.Ok)
        {
            fido_dev_free(&handle);
            device = null;
            return result;
        }

        device = new Device(handle);
        return result;
    }

    private sealed class Device(nint handle) : IFido2Device
    {
        private nint _handle = handle;

        public bool HasPin => fido_dev_has_pin(_handle);

        public int PinRetries()
        {
            int retries;
            return fido_dev_get_retry_count(_handle, &retries) == Fido2Error.Ok ? retries : -1;
        }

        public int MakeCredential(Fido2CredentialRequest request, string? pin, out Fido2Credential? credential)
        {
            credential = null;
            var cred = fido_cred_new();
            try
            {
                int result;
                fixed (byte* hash = request.ClientDataHash)
                fixed (byte* user = request.UserId)
                {
                    if ((result = fido_cred_set_type(cred, request.Algorithm)) != Fido2Error.Ok
                        || (result = fido_cred_set_clientdata_hash(cred, hash, (nuint)request.ClientDataHash.Length)) != Fido2Error.Ok
                        || (result = fido_cred_set_rp(cred, request.RpId, request.RpName)) != Fido2Error.Ok
                        || (result = fido_cred_set_user(cred, user, (nuint)request.UserId.Length, request.UserName, request.UserDisplayName,
                            null)) != Fido2Error.Ok
                        || (result = fido_cred_set_rk(cred, request.ResidentKey ? OptTrue : OptOmit)) != Fido2Error.Ok
                        || (result = fido_cred_set_uv(cred, request.UserVerification ? OptTrue : OptOmit)) != Fido2Error.Ok)
                    {
                        return result;
                    }
                }

                foreach (var id in request.Exclude)
                {
                    fixed (byte* bytes = id)
                    {
                        if ((result = fido_cred_exclude(cred, bytes, (nuint)id.Length)) != Fido2Error.Ok)
                        {
                            return result;
                        }
                    }
                }

                result = fido_dev_make_cred(_handle, cred, pin);
                if (result != Fido2Error.Ok)
                {
                    return result;
                }

                // fido_cred_authdata_ptr is the CBOR byte string the key sent; the attestation object wants its content.
                var authData = (byte[])Cbor.Decode(Bytes(fido_cred_authdata_ptr(cred), fido_cred_authdata_len(cred)))!;
                var certificate = Bytes(fido_cred_x5c_ptr(cred), fido_cred_x5c_len(cred));
                credential = new Fido2Credential(Bytes(fido_cred_id_ptr(cred), fido_cred_id_len(cred)),
                    Marshal.PtrToStringUTF8(fido_cred_fmt(cred)) ?? "none", authData, Bytes(fido_cred_sig_ptr(cred), fido_cred_sig_len(cred)),
                    certificate.Length == 0 ? null : certificate);
                return result;
            }
            finally
            {
                fido_cred_free(&cred);
            }
        }

        public int GetAssertion(Fido2AssertionRequest request, string? pin, out IReadOnlyList<Fido2Assertion> assertions)
        {
            assertions = [];
            var assert = fido_assert_new();
            try
            {
                int result;
                fixed (byte* hash = request.ClientDataHash)
                {
                    if ((result = fido_assert_set_rp(assert, request.RpId)) != Fido2Error.Ok
                        || (result = fido_assert_set_clientdata_hash(assert, hash, (nuint)request.ClientDataHash.Length)) != Fido2Error.Ok
                        || (result = fido_assert_set_uv(assert, request.UserVerification ? OptTrue : OptOmit)) != Fido2Error.Ok)
                    {
                        return result;
                    }
                }

                foreach (var id in request.Allow)
                {
                    fixed (byte* bytes = id)
                    {
                        if ((result = fido_assert_allow_cred(assert, bytes, (nuint)id.Length)) != Fido2Error.Ok)
                        {
                            return result;
                        }
                    }
                }

                result = fido_dev_get_assert(_handle, assert, pin);
                if (result != Fido2Error.Ok)
                {
                    return result;
                }

                var list = new List<Fido2Assertion>();
                for (nuint i = 0; i < fido_assert_count(assert); i++)
                {
                    var userId = Bytes(fido_assert_user_id_ptr(assert, i), fido_assert_user_id_len(assert, i));
                    list.Add(new Fido2Assertion(Bytes(fido_assert_id_ptr(assert, i), fido_assert_id_len(assert, i)),
                        (byte[])Cbor.Decode(Bytes(fido_assert_authdata_ptr(assert, i), fido_assert_authdata_len(assert, i)))!,
                        Bytes(fido_assert_sig_ptr(assert, i), fido_assert_sig_len(assert, i)), userId.Length == 0 ? null : userId,
                        Marshal.PtrToStringUTF8(fido_assert_user_name(assert, i)),
                        Marshal.PtrToStringUTF8(fido_assert_user_display_name(assert, i))));
                }

                assertions = list;
                return result;
            }
            finally
            {
                fido_assert_free(&assert);
            }
        }

        public void Cancel() => fido_dev_cancel(_handle);

        public void Dispose()
        {
            if (_handle != 0)
            {
                var device = _handle;
                fido_dev_close(device);
                fido_dev_free(&device);
                _handle = 0;
            }
        }
    }

    private static byte[] Bytes(byte* data, nuint length) => data is null || length == 0 ? [] : new ReadOnlySpan<byte>(data, (int)length).ToArray();

    [LibraryImport(Name)] private static partial void fido_init(int flags);
    [LibraryImport(Name)] private static partial nint fido_dev_info_new(nuint n);
    [LibraryImport(Name)] private static partial void fido_dev_info_free(nint* list, nuint n);
    [LibraryImport(Name)] private static partial int fido_dev_info_manifest(nint list, nuint ilen, nuint* olen);
    [LibraryImport(Name)] private static partial nint fido_dev_info_ptr(nint list, nuint i);
    [LibraryImport(Name)] private static partial nint fido_dev_info_path(nint info);
    [LibraryImport(Name)] private static partial nint fido_dev_new();
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)] private static partial int fido_dev_open(nint dev, string path);
    [LibraryImport(Name)] private static partial int fido_dev_close(nint dev);
    [LibraryImport(Name)] private static partial void fido_dev_free(nint* dev);
    [LibraryImport(Name)] private static partial int fido_dev_cancel(nint dev);
    [LibraryImport(Name)] [return: MarshalAs(UnmanagedType.U1)] private static partial bool fido_dev_has_pin(nint dev);
    [LibraryImport(Name)] private static partial int fido_dev_get_retry_count(nint dev, int* retries);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)] private static partial int fido_dev_make_cred(nint dev, nint cred, string? pin);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)] private static partial int fido_dev_get_assert(nint dev, nint assert, string? pin);

    [LibraryImport(Name)] private static partial nint fido_cred_new();
    [LibraryImport(Name)] private static partial void fido_cred_free(nint* cred);
    [LibraryImport(Name)] private static partial int fido_cred_set_type(nint cred, int type);
    [LibraryImport(Name)] private static partial int fido_cred_set_clientdata_hash(nint cred, byte* hash, nuint length);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)] private static partial int fido_cred_set_rp(nint cred, string id, string name);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int fido_cred_set_user(nint cred, byte* id, nuint length, string name, string displayName, string? icon);
    [LibraryImport(Name)] private static partial int fido_cred_set_rk(nint cred, int option);
    [LibraryImport(Name)] private static partial int fido_cred_set_uv(nint cred, int option);
    [LibraryImport(Name)] private static partial int fido_cred_exclude(nint cred, byte* id, nuint length);
    [LibraryImport(Name)] private static partial nint fido_cred_fmt(nint cred);
    [LibraryImport(Name)] private static partial byte* fido_cred_authdata_ptr(nint cred);
    [LibraryImport(Name)] private static partial nuint fido_cred_authdata_len(nint cred);
    [LibraryImport(Name)] private static partial byte* fido_cred_sig_ptr(nint cred);
    [LibraryImport(Name)] private static partial nuint fido_cred_sig_len(nint cred);
    [LibraryImport(Name)] private static partial byte* fido_cred_x5c_ptr(nint cred);
    [LibraryImport(Name)] private static partial nuint fido_cred_x5c_len(nint cred);
    [LibraryImport(Name)] private static partial byte* fido_cred_id_ptr(nint cred);
    [LibraryImport(Name)] private static partial nuint fido_cred_id_len(nint cred);

    [LibraryImport(Name)] private static partial nint fido_assert_new();
    [LibraryImport(Name)] private static partial void fido_assert_free(nint* assert);
    [LibraryImport(Name, StringMarshalling = StringMarshalling.Utf8)] private static partial int fido_assert_set_rp(nint assert, string id);
    [LibraryImport(Name)] private static partial int fido_assert_set_clientdata_hash(nint assert, byte* hash, nuint length);
    [LibraryImport(Name)] private static partial int fido_assert_set_uv(nint assert, int option);
    [LibraryImport(Name)] private static partial int fido_assert_allow_cred(nint assert, byte* id, nuint length);
    [LibraryImport(Name)] private static partial nuint fido_assert_count(nint assert);
    [LibraryImport(Name)] private static partial byte* fido_assert_id_ptr(nint assert, nuint index);
    [LibraryImport(Name)] private static partial nuint fido_assert_id_len(nint assert, nuint index);
    [LibraryImport(Name)] private static partial byte* fido_assert_authdata_ptr(nint assert, nuint index);
    [LibraryImport(Name)] private static partial nuint fido_assert_authdata_len(nint assert, nuint index);
    [LibraryImport(Name)] private static partial byte* fido_assert_sig_ptr(nint assert, nuint index);
    [LibraryImport(Name)] private static partial nuint fido_assert_sig_len(nint assert, nuint index);
    [LibraryImport(Name)] private static partial byte* fido_assert_user_id_ptr(nint assert, nuint index);
    [LibraryImport(Name)] private static partial nuint fido_assert_user_id_len(nint assert, nuint index);
    [LibraryImport(Name)] private static partial nint fido_assert_user_name(nint assert, nuint index);
    [LibraryImport(Name)] private static partial nint fido_assert_user_display_name(nint assert, nuint index);
}
