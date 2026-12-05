namespace ManagedWebEngine.Drm;

/// <summary>
/// A key system of Encrypted Media Extensions (for example Clear Key, <c>org.w3.clearkey</c>): creates sessions that turn
/// initialization data into license requests, take license responses and decrypt the samples with the keys they hold.
/// Used on the engine thread; <see cref="IKeySession.TryDecrypt"/> may run on any thread.
/// </summary>
public interface IKeySystem
{
    /// <summary>The key system string the page asks for, e.g. "org.w3.clearkey".</summary>
    string Name { get; }

    /// <summary>True if <see cref="IKeySession.GenerateRequest"/> takes initialization data of the type ("cenc", "keyids", "webm").</summary>
    bool SupportsInitDataType(string initDataType);

    /// <summary>True if the key system has sessions of the type.</summary>
    bool SupportsSessionType(KeySessionType type);

    /// <summary>A new session without keys; <see cref="NotSupportedException"/> for a type it does not support.</summary>
    IKeySession CreateSession(KeySessionType type);
}

/// <summary>The session types of EME: a temporary session forgets its keys when it closes.</summary>
public enum KeySessionType : byte { Temporary, PersistentLicense }

/// <summary>A key session: one license request, the keys of its responses and their statuses.</summary>
public interface IKeySession
{
    /// <summary>The session's id, unique within its key system.</summary>
    string SessionId { get; }

    /// <summary>The keys the session knows with their statuses, in the order they arrived.</summary>
    IReadOnlyList<KeyStatus> KeyStatuses { get; }

    /// <summary>
    /// The license request for the initialization data. <see cref="ArgumentException"/> if the data does not parse or
    /// names no key (a TypeError for the page), <see cref="NotSupportedException"/> for a type it does not take.
    /// </summary>
    KeyMessage GenerateRequest(string initDataType, ReadOnlySpan<byte> initData);

    /// <summary>Takes a license response; <see cref="ArgumentException"/> if it does not parse (a TypeError for the page).</summary>
    void Update(ReadOnlySpan<byte> response);

    /// <summary>Drops the session's keys (remove() of a temporary session): the key statuses are empty afterwards.</summary>
    void Remove();

    /// <summary>Closes the session: its keys are gone.</summary>
    void Close();

    /// <summary>Decrypts the sample in place with the key it names; false if the session has no usable key of that id.</summary>
    bool TryDecrypt(EncryptedSample sample, Span<byte> data);
}

/// <summary>The message types of a session's message event.</summary>
public enum KeyMessageType : byte { LicenseRequest, LicenseRenewal, LicenseRelease, IndividualizationRequest }

/// <summary>A message the page sends to its license server.</summary>
public sealed record KeyMessage(KeyMessageType Type, byte[] Message);

/// <summary>The statuses of a key (MediaKeyStatus).</summary>
public enum KeyStatusKind : byte { Usable, Expired, Released, OutputRestricted, OutputDownscaled, UsableInFuture, StatusPending, InternalError }

/// <summary>A key id (16 bytes) and its status.</summary>
public sealed record KeyStatus(byte[] KeyId, KeyStatusKind Status);

/// <summary>The protection schemes of Common Encryption (ISO/IEC 23001-7) the contract carries.</summary>
public enum EncryptionScheme : byte { Cenc, Cbcs }

/// <summary>A clear and a protected part of a sample (the subsample map of the senc box).</summary>
public readonly record struct Subsample(int ClearBytes, int ProtectedBytes);

/// <summary>
/// The encryption of one sample: its scheme, the key id, the IV (8 or 16 bytes; for cbcs the constant IV), the subsamples
/// (empty: the whole sample is protected) and, for cbcs, the pattern of encrypted and skipped 16-byte blocks (0 and 0:
/// every whole block is encrypted).
/// </summary>
public sealed record EncryptedSample(EncryptionScheme Scheme, byte[] KeyId, byte[] Iv, IReadOnlyList<Subsample> Subsamples,
    int CryptByteBlock = 0, int SkipByteBlock = 0);
