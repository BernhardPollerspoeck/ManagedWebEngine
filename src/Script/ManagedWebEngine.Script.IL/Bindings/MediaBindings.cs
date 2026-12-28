using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.IL.Bindings;

/// <summary>
/// The media APIs of a realm with a document (#1202, #1205, #1206, #1496): the JavaScript of <see cref="MediaScript"/>, the
/// same Jint runs (HTMLMediaElement, HTMLVideoElement, HTMLAudioElement, MediaError, TimeRanges, Media Source Extensions and
/// Encrypted Media Extensions), over the host's media state (<see cref="IScriptHost.GetMediaState"/>,
/// <see cref="IScriptHost.MediaCommand"/>), media sources (<see cref="IScriptHost.CreateMediaSource"/>) and key systems
/// (<see cref="IScriptHost.RequestMediaKeySystemAccess"/>, <see cref="IScriptHost.CreateMediaKeys"/>). This class gives the
/// script its native operations, also those of Picture-in-Picture (#1508); media sources, source buffers, media keys and key sessions cross as handles (plain objects
/// of functions), bytes as binary strings (one character per byte), key system configurations as JSON. The events come from
/// the host as tasks. Engine thread only.
/// </summary>
internal sealed class MediaBindings
{
    private readonly Realm _realm;
    private readonly DomBindings _dom;

    // The host's media sources and media keys by their handles, so createObjectURL and setMediaKeys find them.
    private readonly ConditionalWeakTable<JsObject, IScriptMediaSource> _sources = new();
    private readonly ConditionalWeakTable<JsObject, IScriptMediaKeys> _keys = new();

    public MediaBindings(Realm realm, DomBindings dom)
    {
        _realm = realm;
        _dom = dom;
        var host = realm.Host;
        var native = NewObject();
        Set(native, "state", args =>
        {
            if (ElementOf(WebIdl.Arg(args, 0)) is not { } element || host.GetMediaState(element) is not { } s)
            {
                return null!;
            }

            var state = NewObject();
            void Field(string name, object value) => state.DefineOwn(name, new PropertySlot(value, PropertyFlags.All));
            Field("networkState", (double)s.NetworkState);
            Field("readyState", (double)s.ReadyState);
            Field("paused", s.Paused);
            Field("ended", s.Ended);
            Field("seeking", s.Seeking);
            Field("currentSrc", s.CurrentSrc);
            Field("currentTime", s.CurrentTime);
            Field("duration", s.Duration);
            Field("playbackRate", s.PlaybackRate);
            Field("defaultPlaybackRate", s.DefaultPlaybackRate);
            Field("volume", s.Volume);
            Field("muted", s.Muted);
            Field("errorCode", (double)s.ErrorCode);
            Field("errorMessage", s.ErrorMessage);
            Field("videoWidth", (double)s.VideoWidth);
            Field("videoHeight", (double)s.VideoHeight);
            Field("buffered", Numbers(s.Buffered));
            return state;
        });
        Set(native, "command", args =>
        {
            if (ElementOf(WebIdl.Arg(args, 0)) is { } element)
            {
                host.MediaCommand(element, (ScriptMediaCommand)(int)Num(args, 1), Num(args, 2));
            }

            return Undefined.Value;
        });
        Set(native, "canPlayType", args => host.CanPlayMediaType(Str(args, 0)));
        Set(native, "isTypeSupported", args => host.IsMediaSourceTypeSupported(Str(args, 0)));
        Set(native, "requestKeySystemAccess", args =>
        {
            var configurations = JsonSerializer.Deserialize(Str(args, 1), KeySystemJson.Default.ListScriptKeySystemConfiguration) ?? [];
            return host.RequestMediaKeySystemAccess(Str(args, 0), configurations) is { } accepted
                ? JsonSerializer.Serialize(accepted, KeySystemJson.Default.ScriptKeySystemConfiguration)
                : null!;
        });
        Set(native, "createMediaKeys", args => host.CreateMediaKeys(Str(args, 0)) is { } keys ? MediaKeysHandle(keys) : null!);
        Set(native, "setMediaKeys", args =>
        {
            if (ElementOf(WebIdl.Arg(args, 0)) is not { } element)
            {
                return null!;
            }

            IScriptMediaKeys? keys = null;
            if (WebIdl.Arg(args, 1) is JsObject handle && !_keys.TryGetValue(handle, out keys))
            {
                return "The MediaKeys object is not usable.";
            }

            try
            {
                host.SetMediaKeys(element, keys);
                return null!;
            }
            catch (InvalidOperationException e)
            {
                return e.Message;
            }
        });
        Set(native, "createMediaSource", args =>
            host.CreateMediaSource(CallbackOf(args, 0)) is { } source ? MediaSourceHandle(source) : null!);
        Set(native, "createObjectURL", args =>
        {
            if (WebIdl.Arg(args, 0) is not JsObject handle || !_sources.TryGetValue(handle, out var source))
            {
                return null!;
            }

            try
            {
                return host.CreateObjectUrl(source);
            }
            catch (NotSupportedException)
            {
                return null!;
            }
        });
        Set(native, "revokeObjectURL", args =>
        {
            host.RevokeObjectUrl(Str(args, 0));
            return Undefined.Value;
        });
        // Picture-in-Picture (#1508): the checks of PictureInPictureSteps, then the host's window, as Jint's.
        Set(native, "requestPictureInPicture", args =>
        {
            if (ElementOf(WebIdl.Arg(args, 0)) is not { } element)
            {
                return null!;
            }

            var state = host.GetMediaState(element);
            if (PictureInPictureSteps.Check(host.PictureInPictureSupported, host.PictureInPictureAllowed(element.NodeDocument), state?.ReadyState ?? 0,
                state is { VideoWidth: > 0, VideoHeight: > 0 }, element.HasAttribute("disablepictureinpicture")) is { } error)
            {
                return Runtime.CreateArray([error.Name, error.Message]);
            }

            return host.RequestPictureInPicture(element) is { } window
                ? dom.Wrap(window)
                : Runtime.CreateArray(["NotAllowedError", "Must be handling a user gesture if there isn't already an element in Picture-in-Picture."]);
        });
        Set(native, "pictureInPictureEnabled", args =>
            DocumentOf(WebIdl.Arg(args, 0)) is { } document && host.PictureInPictureSupported && host.PictureInPictureAllowed(document));
        Set(native, "pictureInPictureElement", args =>
            DocumentOf(WebIdl.Arg(args, 0)) is { } document ? dom.Wrap(host.PictureInPictureElement(document)) : null!);
        Set(native, "exitPictureInPicture", args =>
            DocumentOf(WebIdl.Arg(args, 0)) is { } document && host.ExitPictureInPicture(document));
        realm.RunBindingScript(MediaScript.Source, MediaScript.SourceUrl, [native]);
    }

    /// <summary>{ readyState(), duration(), setDuration(v), addSourceBuffer(type, onEvent), removeSourceBuffer(h), endOfStream(error) }.</summary>
    private JsObject MediaSourceHandle(IScriptMediaSource source)
    {
        var handle = NewObject();
        var buffers = new ConditionalWeakTable<JsObject, IScriptSourceBuffer>();
        Set(handle, "readyState", _ => source.ReadyState);
        Set(handle, "duration", _ => source.Duration);
        Set(handle, "setDuration", args =>
        {
            source.Duration = Num(args, 0);
            return Undefined.Value;
        });
        Set(handle, "addSourceBuffer", args =>
        {
            IScriptSourceBuffer buffer;
            try
            {
                buffer = source.AddSourceBuffer(Str(args, 0), CallbackOf(args, 1));
            }
            catch (NotSupportedException)
            {
                return "NotSupportedError";
            }
            catch (InvalidOperationException)
            {
                return "InvalidStateError";
            }

            var bufferHandle = SourceBufferHandle(buffer);
            buffers.Add(bufferHandle, buffer);
            return bufferHandle;
        });
        Set(handle, "removeSourceBuffer", args =>
        {
            if (WebIdl.Arg(args, 0) is JsObject bufferHandle && buffers.TryGetValue(bufferHandle, out var buffer))
            {
                source.RemoveSourceBuffer(buffer);
            }

            return Undefined.Value;
        });
        Set(handle, "endOfStream", args =>
        {
            source.EndOfStream(WebIdl.Arg(args, 0) is null or Undefined ? null : Str(args, 0));
            return Undefined.Value;
        });
        _sources.Add(handle, source);
        return handle;
    }

    /// <summary>{ updating(), buffered(), timestampOffset(), setTimestampOffset(v), append(binary), remove(start, end), abort() }.</summary>
    private JsObject SourceBufferHandle(IScriptSourceBuffer buffer)
    {
        var handle = NewObject();
        Set(handle, "updating", _ => buffer.Updating);
        Set(handle, "buffered", _ => Numbers(buffer.Buffered));
        Set(handle, "timestampOffset", _ => buffer.TimestampOffset);
        Set(handle, "setTimestampOffset", args =>
        {
            buffer.TimestampOffset = Num(args, 0);
            return Undefined.Value;
        });
        Set(handle, "append", args =>
        {
            buffer.AppendBuffer(Encoding.Latin1.GetBytes(Str(args, 0)));
            return Undefined.Value;
        });
        Set(handle, "remove", args =>
        {
            buffer.Remove(Num(args, 0), Num(args, 1));
            return Undefined.Value;
        });
        Set(handle, "abort", _ =>
        {
            buffer.Abort();
            return Undefined.Value;
        });
        return handle;
    }

    /// <summary>{ createSession(type, onEvent), setServerCertificate(bytes) }.</summary>
    private JsObject MediaKeysHandle(IScriptMediaKeys keys)
    {
        var handle = NewObject();
        _keys.AddOrUpdate(handle, keys);
        Set(handle, "createSession", args =>
        {
            try
            {
                return KeySessionHandle(keys.CreateSession(Str(args, 0), CallbackOf(args, 1)));
            }
            catch (NotSupportedException e)
            {
                return e.Message;
            }
        });
        Set(handle, "setServerCertificate", args => keys.SetServerCertificate(Encoding.Latin1.GetBytes(Str(args, 0))));
        return handle;
    }

    /// <summary>{ id(), statuses() (key id, status, ...), generateRequest(type, data), update(data), close(), remove() }; errors as [name, message].</summary>
    private JsObject KeySessionHandle(IScriptKeySession session)
    {
        var handle = NewObject();
        Set(handle, "id", _ => session.SessionId);
        Set(handle, "statuses", _ => Runtime.CreateArray(
            [.. session.KeyStatuses.SelectMany(k => (object[])[Encoding.Latin1.GetString(k.KeyId), k.Status])]));
        Set(handle, "generateRequest", args => Attempt(() => session.GenerateRequest(Str(args, 0), Encoding.Latin1.GetBytes(Str(args, 1)))));
        Set(handle, "update", args => Attempt(() => session.Update(Encoding.Latin1.GetBytes(Str(args, 0)))));
        Set(handle, "close", _ =>
        {
            session.Close();
            return Undefined.Value;
        });
        Set(handle, "remove", _ =>
        {
            session.Remove();
            return Undefined.Value;
        });
        return handle;
    }

    // Null, or the error name and message the realm rejects with: TypeError for data that does not parse.
    private static object Attempt(Action action)
    {
        try
        {
            action();
            return null!;
        }
        catch (ArgumentException e)
        {
            return Runtime.CreateArray(["TypeError", e.Message]);
        }
        catch (NotSupportedException e)
        {
            return Runtime.CreateArray(["NotSupportedError", e.Message]);
        }
        catch (InvalidOperationException e)
        {
            return Runtime.CreateArray(["InvalidStateError", e.Message]);
        }
    }

    // ----- Values -----

    // The element behind an element wrapper of this realm; null for anything else.
    private Element? ElementOf(object value) =>
        value is HostObject { Target: Element element } wrapper && wrapper.Bindings == _dom ? element : null;

    // The document behind a document wrapper of this realm; null for anything else.
    private Document? DocumentOf(object value) =>
        value is HostObject { Target: Document document } wrapper && wrapper.Bindings == _dom ? document : null;

    private ScriptCallback CallbackOf(object[] args, int index) =>
        _realm.CallbackOf(WebIdl.Arg(args, index) as JsFunction ?? throw Operations.TypeError("Illegal invocation"));

    private static object Numbers(IReadOnlyList<double> values) => Runtime.CreateArray([.. values.Select(value => (object)value)]);

    private static string Str(object[] args, int index) => Operations.ToString(WebIdl.Arg(args, index));

    private static double Num(object[] args, int index) => Operations.ToNumber(WebIdl.Arg(args, index));

    private JsObject NewObject() => new(_realm.ObjectPrototype);

    private void Set(JsObject target, string name, Func<object[], object> body) =>
        target.DefineOwn(name, new PropertySlot(new NativeFunction(_realm, name, 0, (_, args) => body(args)), PropertyFlags.All));
}

/// <summary>The key system configurations as JSON between the realm's script and the host (source generated), as Jint's.</summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<ScriptKeySystemConfiguration>))]
[JsonSerializable(typeof(ScriptKeySystemConfiguration))]
internal sealed partial class KeySystemJson : JsonSerializerContext;
