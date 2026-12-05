namespace ManagedWebEngine.Drm.ClearKey;

/// <summary>The Clear Key key system (<c>org.w3.clearkey</c>): temporary sessions with keys in the clear (EME section 9.1).</summary>
public sealed class ClearKeySystem : IKeySystem
{
    private int _sessions;

    public string Name => "org.w3.clearkey";

    public bool SupportsInitDataType(string initDataType) => initDataType is "cenc" or "keyids" or "webm";

    public bool SupportsSessionType(KeySessionType type) => type == KeySessionType.Temporary;

    public IKeySession CreateSession(KeySessionType type) =>
        type == KeySessionType.Temporary
            ? new ClearKeySession(Interlocked.Increment(ref _sessions).ToString(System.Globalization.CultureInfo.InvariantCulture))
            : throw new NotSupportedException("Clear Key has only temporary sessions.");
}

/// <summary>A Clear Key session: its keys by id, usable once a license brought them.</summary>
internal sealed class ClearKeySession(string id) : IKeySession
{
    private readonly Lock _lock = new();
    private readonly List<(byte[] KeyId, byte[] Key)> _keys = [];
    private bool _closed;

    public string SessionId => id;

    public IReadOnlyList<KeyStatus> KeyStatuses
    {
        get
        {
            lock (_lock)
            {
                return [.. _keys.Select(k => new KeyStatus(k.KeyId, KeyStatusKind.Usable))];
            }
        }
    }

    public KeyMessage GenerateRequest(string initDataType, ReadOnlySpan<byte> initData) =>
        new(KeyMessageType.LicenseRequest, ClearKeyLicense.Request(ClearKeyLicense.KeyIds(initDataType, initData)));

    public void Update(ReadOnlySpan<byte> response)
    {
        var keys = ClearKeyLicense.ParseResponse(response);
        lock (_lock)
        {
            if (_closed)
            {
                return;
            }

            foreach (var (keyId, key) in keys)
            {
                _keys.RemoveAll(k => k.KeyId.AsSpan().SequenceEqual(keyId));
                _keys.Add((keyId, key));
            }
        }
    }

    public void Remove()
    {
        lock (_lock)
        {
            _keys.Clear();
        }
    }

    public void Close()
    {
        lock (_lock)
        {
            _closed = true;
            _keys.Clear();
        }
    }

    public bool TryDecrypt(EncryptedSample sample, Span<byte> data)
    {
        byte[]? key;
        lock (_lock)
        {
            key = _keys.Find(k => k.KeyId.AsSpan().SequenceEqual(sample.KeyId)).Key;
        }

        if (key is null)
        {
            return false;
        }

        CencDecryptor.Decrypt(key, sample, data);
        return true;
    }
}
