using ManagedWebEngine.Dom;
using ManagedWebEngine.Drm;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// Encrypted Media Extensions in the script host (#1206): the key systems of the engine's services behind
/// requestMediaKeySystemAccess, MediaKeys and MediaKeySession, and the MediaKeys a media element's SourceBuffers decrypt with.
/// </summary>
internal sealed partial class ScriptRunner
{
    ScriptKeySystemConfiguration? IScriptHost.RequestMediaKeySystemAccess(string keySystem, IReadOnlyList<ScriptKeySystemConfiguration> configurations)
    {
        if (KeySystem(keySystem) is not { } system)
        {
            return null;
        }

        foreach (var configuration in configurations)
        {
            if (SupportedConfiguration(system, configuration) is { } accepted)
            {
                return accepted;
            }
        }

        return null;
    }

    IScriptMediaKeys? IScriptHost.CreateMediaKeys(string keySystem) => KeySystem(keySystem) is { } system ? new ScriptMediaKeys(this, system) : null;

    void IScriptHost.SetMediaKeys(Element media, IScriptMediaKeys? keys)
    {
        if (Media(media) is not { } element)
        {
            return;
        }

        var own = keys as ScriptMediaKeys;
        if (own?.Element is { } user && user != element)
        {
            throw new InvalidOperationException("The MediaKeys object is already in use by another media element.");
        }

        if (element.MediaKeys is { } old && old != own)
        {
            old.Element = null;
        }

        element.MediaKeys = own;
        if (own is not null)
        {
            own.Element = element;
        }

        element.SignalKeys();
    }

    private IKeySystem? KeySystem(string name) =>
        _context is null || _worker is not null ? null : _context.Page.Services.KeySystems.FirstOrDefault(k => k.Name == name);

    /// <summary>EME's "get supported configuration" for a key system without persistent state or distinctive identifiers.</summary>
    private ScriptKeySystemConfiguration? SupportedConfiguration(IKeySystem system, ScriptKeySystemConfiguration candidate)
    {
        var initDataTypes = candidate.InitDataTypes.Where(system.SupportsInitDataType).ToList();
        if (candidate.InitDataTypes.Count > 0 && initDataTypes.Count == 0)
        {
            return null;
        }

        if (candidate.DistinctiveIdentifier == "required" || candidate.PersistentState == "required")
        {
            return null;
        }

        var sessionTypes = candidate.SessionTypes ?? ["temporary"];
        foreach (var type in sessionTypes)
        {
            if (SessionType(type) is not { } sessionType || !system.SupportsSessionType(sessionType))
            {
                return null;
            }
        }

        if (candidate.AudioCapabilities.Count == 0 && candidate.VideoCapabilities.Count == 0)
        {
            return null;
        }

        var video = candidate.VideoCapabilities.Where(Playable).ToList();
        var audio = candidate.AudioCapabilities.Where(Playable).ToList();
        if ((candidate.VideoCapabilities.Count > 0 && video.Count == 0) || (candidate.AudioCapabilities.Count > 0 && audio.Count == 0))
        {
            return null;
        }

        return new ScriptKeySystemConfiguration(candidate.Label, initDataTypes, audio, video, "not-allowed", "not-allowed", sessionTypes);

        bool Playable(ScriptMediaCapability capability) =>
            capability.ContentType.Length > 0 && capability.Robustness.Length == 0 && _context?.Page.Media.Backend is { } backend
            && (backend.CanPlaySegments(capability.ContentType) != MediaSupport.No || backend.CanPlayType(capability.ContentType) != MediaSupport.No);
    }

    private static KeySessionType? SessionType(string type) => type switch
    {
        "temporary" => KeySessionType.Temporary,
        "persistent-license" => KeySessionType.PersistentLicense,
        _ => null,
    };

    /// <summary>MediaKeys of a key system: its sessions, and the one media element that decrypts with them.</summary>
    internal sealed class ScriptMediaKeys(ScriptRunner runner, IKeySystem system) : IScriptMediaKeys
    {
        private readonly List<ScriptKeySession> _sessions = [];

        public MediaElement? Element { get; set; }

        public IScriptKeySession CreateSession(string sessionType, ScriptCallback onEvent)
        {
            if (SessionType(sessionType) is not { } type || !system.SupportsSessionType(type))
            {
                throw new NotSupportedException($"The session type '{sessionType}' is not supported.");
            }

            var session = new ScriptKeySession(runner, this, system.CreateSession(type), onEvent);
            _sessions.Add(session);
            return session;
        }

        public bool SetServerCertificate(byte[] certificate) => false;

        /// <summary>Decrypts with the first session that has the sample's key.</summary>
        public bool TryDecrypt(EncryptedSample sample, Span<byte> data)
        {
            foreach (var session in _sessions)
            {
                if (session.Session.TryDecrypt(sample, data))
                {
                    return true;
                }
            }

            return false;
        }

        internal void KeysChanged() => Element?.SignalKeys();

        internal void Forget(ScriptKeySession session) => _sessions.Remove(session);
    }

    /// <summary>A MediaKeySession over a key system's session; its events are tasks of the engine thread.</summary>
    internal sealed class ScriptKeySession(ScriptRunner runner, ScriptMediaKeys keys, IKeySession session, ScriptCallback onEvent) : IScriptKeySession
    {
        public IKeySession Session => session;

        public string SessionId => session.SessionId;

        public IReadOnlyList<ScriptKeyStatus> KeyStatuses => [.. session.KeyStatuses.Select(k => new ScriptKeyStatus(k.KeyId, Status(k.Status)))];

        public void GenerateRequest(string initDataType, byte[] initData)
        {
            var message = session.GenerateRequest(initDataType, initData);
            var type = message.Type switch
            {
                KeyMessageType.LicenseRenewal => "license-renewal",
                KeyMessageType.LicenseRelease => "license-release",
                KeyMessageType.IndividualizationRequest => "individualization-request",
                _ => "license-request",
            };
            Queue("message", type, System.Text.Encoding.Latin1.GetString(message.Message));
        }

        public void Update(byte[] response)
        {
            session.Update(response);
            keys.KeysChanged();
            Queue("keystatuseschange", null, null);
        }

        public void Close()
        {
            session.Close();
            keys.Forget(this);
        }

        public void Remove()
        {
            session.Remove();
            Queue("keystatuseschange", null, null);
        }

        private void Queue(string type, string? messageType, string? message) => ScriptMediaSource.Post(() =>
        {
            if (runner._disposed)
            {
                return;
            }

            runner.Report(runner.Timed(() => runner._realm.Invoke(onEvent, [type, messageType, message])));
            runner.PerformMicrotaskCheckpoint();
        });

        private static string Status(KeyStatusKind status) => status switch
        {
            KeyStatusKind.Usable => "usable",
            KeyStatusKind.Expired => "expired",
            KeyStatusKind.Released => "released",
            KeyStatusKind.OutputRestricted => "output-restricted",
            KeyStatusKind.OutputDownscaled => "output-downscaled",
            KeyStatusKind.UsableInFuture => "usable-in-future",
            KeyStatusKind.StatusPending => "status-pending",
            _ => "internal-error",
        };
    }
}
