using System.Security.Cryptography;
using ManagedWebEngine.Drm;

namespace ManagedWebEngine.Contracts.Tests.Drm;

/// <summary>
/// The key system contract (#1206): what every key system of Encrypted Media Extensions must do, so the next one (PlayReady)
/// runs against the same expectations as Clear Key. A derived class names its key system, initialization data naming
/// <see cref="KeyId"/>, and the license response for a session's request that grants <see cref="ContentKey"/> (for a real
/// license server, a local test server). The samples are encrypted here with the content key (CENC is AES-128 for every
/// key system), so the derived class needs no fixture.
/// </summary>
public abstract class KeySystemContract
{
    protected abstract IKeySystem CreateKeySystem();

    /// <summary>Initialization data of a type the key system takes, naming <see cref="KeyId"/>.</summary>
    protected abstract (string Type, byte[] Data) InitData();

    /// <summary>The 16-byte key id of the initialization data.</summary>
    protected abstract byte[] KeyId { get; }

    /// <summary>The 128-bit content key the license grants for <see cref="KeyId"/>.</summary>
    protected abstract byte[] ContentKey { get; }

    /// <summary>The license response to the session's license request, granting <see cref="ContentKey"/>.</summary>
    protected abstract byte[] License(KeyMessage request);

    /// <summary>A session type the key system does not have, or null if it has every type of the contract.</summary>
    protected virtual KeySessionType? UnsupportedSessionType => null;

    private static readonly byte[] Plain = [.. Enumerable.Range(0, 200).Select(i => (byte)(i * 13 + 7))];

    [Fact]
    public void The_key_system_names_itself_and_answers_its_initialization_data_types()
    {
        var system = CreateKeySystem();

        Assert.False(string.IsNullOrEmpty(system.Name));
        Assert.True(system.SupportsInitDataType(InitData().Type));
        Assert.False(system.SupportsInitDataType("application/x-no-such-init-data"));
        Assert.True(system.SupportsSessionType(KeySessionType.Temporary));
        if (UnsupportedSessionType is { } unsupported)
        {
            Assert.False(system.SupportsSessionType(unsupported));
            Assert.Throws<NotSupportedException>(() => system.CreateSession(unsupported));
        }
    }

    [Fact]
    public void A_new_session_has_an_id_of_its_own_and_no_keys()
    {
        var system = CreateKeySystem();
        var first = system.CreateSession(KeySessionType.Temporary);
        var second = system.CreateSession(KeySessionType.Temporary);

        Assert.False(string.IsNullOrEmpty(first.SessionId));
        Assert.NotEqual(first.SessionId, second.SessionId);
        Assert.Empty(first.KeyStatuses);
    }

    [Fact]
    public void Generate_request_gives_a_license_request_and_refuses_bad_or_unknown_initialization_data()
    {
        var system = CreateKeySystem();
        var (type, data) = InitData();

        var message = system.CreateSession(KeySessionType.Temporary).GenerateRequest(type, data);

        Assert.Equal(KeyMessageType.LicenseRequest, message.Type);
        Assert.NotEmpty(message.Message);
        Assert.Throws<ArgumentException>(() => system.CreateSession(KeySessionType.Temporary).GenerateRequest(type, [1, 2, 3]));
        Assert.Throws<NotSupportedException>(() =>
            system.CreateSession(KeySessionType.Temporary).GenerateRequest("application/x-no-such-init-data", data));
    }

    [Fact]
    public void A_response_that_does_not_parse_is_refused_and_grants_nothing()
    {
        var session = RequestedSession();

        Assert.Throws<ArgumentException>(() => session.Update("not a license"u8));
        Assert.Empty(session.KeyStatuses);
    }

    [Fact]
    public void Without_the_key_a_sample_stays_as_it_is()
    {
        var session = RequestedSession();
        var (sample, data) = Cenc();
        var before = data.ToArray();

        Assert.False(session.TryDecrypt(sample, data));
        Assert.Equal(before, data);
    }

    [Fact]
    public void The_license_makes_the_key_usable_and_cenc_and_cbcs_samples_decrypt_in_place()
    {
        var session = LicensedSession();

        var status = Assert.Single(session.KeyStatuses);
        Assert.Equal(KeyId, status.KeyId);
        Assert.Equal(KeyStatusKind.Usable, status.Status);

        var (cenc, cencData) = Cenc();
        Assert.True(session.TryDecrypt(cenc, cencData));
        Assert.Equal(Plain, cencData);

        var (cbcs, cbcsData) = Cbcs();
        Assert.True(session.TryDecrypt(cbcs, cbcsData));
        Assert.Equal(Plain, cbcsData);
    }

    [Fact]
    public void Remove_and_close_drop_the_keys()
    {
        var removed = LicensedSession();
        removed.Remove();
        var closed = LicensedSession();
        closed.Close();

        foreach (var session in new[] { removed, closed })
        {
            Assert.Empty(session.KeyStatuses);
            var (sample, data) = Cenc();
            Assert.False(session.TryDecrypt(sample, data));
        }
    }

    private IKeySession RequestedSession()
    {
        var session = CreateKeySystem().CreateSession(KeySessionType.Temporary);
        var (type, data) = InitData();
        session.GenerateRequest(type, data);
        return session;
    }

    private IKeySession LicensedSession()
    {
        var session = CreateKeySystem().CreateSession(KeySessionType.Temporary);
        var (type, data) = InitData();
        session.Update(License(session.GenerateRequest(type, data)));
        return session;
    }

    // cenc: AES-128 CTR over the protected parts of two subsamples as one key stream, 8-byte IV.
    private (EncryptedSample Sample, byte[] Data) Cenc()
    {
        byte[] iv = [1, 2, 3, 4, 5, 6, 7, 8];
        Subsample[] subsamples = [new(10, 90), new(20, 80)];
        using var aes = Aes.Create();
        aes.Key = ContentKey;
        var data = Plain.ToArray();
        var counter = new byte[16];
        iv.CopyTo(counter, 0);
        var stream = new byte[16];
        var used = 16;
        var position = 0;
        foreach (var subsample in subsamples)
        {
            position += subsample.ClearBytes;
            for (var end = position + subsample.ProtectedBytes; position < end; position++)
            {
                if (used == 16)
                {
                    aes.EncryptEcb(counter, stream, PaddingMode.None);
                    for (var j = 15; j >= 0 && ++counter[j] == 0; j--)
                    {
                    }

                    used = 0;
                }

                data[position] ^= stream[used++];
            }
        }

        return (new EncryptedSample(EncryptionScheme.Cenc, KeyId, iv, subsamples), data);
    }

    // cbcs: AES-128 CBC with the 1:9 pattern over one protected part of 160 bytes (block 0 encrypted, blocks 1-9 clear), constant IV.
    private (EncryptedSample Sample, byte[] Data) Cbcs()
    {
        var iv = Enumerable.Range(0, 16).Select(i => (byte)(0xA0 + i)).ToArray();
        using var aes = Aes.Create();
        aes.Key = ContentKey;
        var data = Plain.ToArray();
        aes.EncryptCbc(Plain.AsSpan(20, 16), iv, data.AsSpan(20, 16), PaddingMode.None);
        return (new EncryptedSample(EncryptionScheme.Cbcs, KeyId, iv, [new Subsample(20, 160), new Subsample(20, 0)], 1, 9), data);
    }
}
