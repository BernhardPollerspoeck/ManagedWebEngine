using Jint;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Interop;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Script.Bindings;

namespace ManagedWebEngine.Script.Jint.Bindings;

/// <summary>
/// HTMLMediaElement, HTMLVideoElement and HTMLAudioElement of a realm with a document (#1202): the attributes, methods and
/// constants of the standard on the host's media state (<see cref="IScriptHost.GetMediaState"/>,
/// <see cref="IScriptHost.MediaCommand"/>), with MediaError and TimeRanges. The interfaces are written in JavaScript
/// (<see cref="MediaScript"/>, shared with the own engine Script.IL, #1496); the events come from the host as tasks. Media
/// Source Extensions (#1205): MediaSource, SourceBuffer, SourceBufferList and <c>URL.createObjectURL(mediaSource)</c> over
/// the host's media source (<see cref="IScriptHost.CreateMediaSource"/>, <see cref="IScriptHost.CreateObjectUrl"/>); bytes
/// cross as binary strings.
/// </summary>
internal sealed class MediaBindings
{
    /// <summary>The script URL of the media interfaces' JavaScript; never a page position.</summary>
    public const string SourceUrl = MediaScript.SourceUrl;


    // Parsed once per process: every realm with a document evaluates the same script.
    private static readonly Prepared<Acornima.Ast.Script> Prepared = Engine.PrepareScript(MediaScript.Source, SourceUrl);

    public MediaBindings(Engine engine, IScriptHost host, DomBindings bindings)
    {
        var native = new JsObject(engine);
        native.Set("requestPictureInPicture", new ClrFunction(engine, "requestPictureInPicture", (_, args) =>
        {
            if (args[0] is not NodeWrapper { Node: Element element })
            {
                return JsValue.Null;
            }

            var state = host.GetMediaState(element);
            if (PictureInPictureSteps.Check(host.PictureInPictureSupported, host.PictureInPictureAllowed(element.NodeDocument), state?.ReadyState ?? 0,
                state is { VideoWidth: > 0, VideoHeight: > 0 }, element.HasAttribute("disablepictureinpicture")) is { } error)
            {
                return new JsArray(engine, [error.Name, error.Message]);
            }

            return host.RequestPictureInPicture(element) is { } window
                ? bindings.WrapTarget(window)
                : new JsArray(engine, ["NotAllowedError", "Must be handling a user gesture if there isn't already an element in Picture-in-Picture."]);
        }));
        native.Set("pictureInPictureEnabled", new ClrFunction(engine, "pictureInPictureEnabled", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } && host.PictureInPictureSupported && host.PictureInPictureAllowed(document)));
        native.Set("pictureInPictureElement", new ClrFunction(engine, "pictureInPictureElement", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } ? bindings.Wrap(host.PictureInPictureElement(document)) : JsValue.Null));
        native.Set("exitPictureInPicture", new ClrFunction(engine, "exitPictureInPicture", (_, args) =>
            args[0] is NodeWrapper { Node: Document document } && host.ExitPictureInPicture(document)));
        native.Set("state", new ClrFunction(engine, "state", (_, args) =>
        {
            if (args[0] is not NodeWrapper { Node: Element element } || host.GetMediaState(element) is not { } s)
            {
                return JsValue.Null;
            }

            var state = new JsObject(engine);
            state.Set("networkState", s.NetworkState);
            state.Set("readyState", s.ReadyState);
            state.Set("paused", s.Paused);
            state.Set("ended", s.Ended);
            state.Set("seeking", s.Seeking);
            state.Set("currentSrc", s.CurrentSrc);
            state.Set("currentTime", s.CurrentTime);
            state.Set("duration", s.Duration);
            state.Set("playbackRate", s.PlaybackRate);
            state.Set("defaultPlaybackRate", s.DefaultPlaybackRate);
            state.Set("volume", s.Volume);
            state.Set("muted", s.Muted);
            state.Set("errorCode", s.ErrorCode);
            state.Set("errorMessage", s.ErrorMessage);
            state.Set("videoWidth", s.VideoWidth);
            state.Set("videoHeight", s.VideoHeight);
            state.Set("buffered", new JsArray(engine, [.. s.Buffered.Select(value => (JsValue)value)]));
            return state;
        }));
        native.Set("command", new ClrFunction(engine, "command", (_, args) =>
        {
            if (args[0] is NodeWrapper { Node: Element element })
            {
                host.MediaCommand(element, (ScriptMediaCommand)(int)TypeConverter.ToNumber(args[1]), TypeConverter.ToNumber(args[2]));
            }

            return JsValue.Undefined;
        }));
        native.Set("canPlayType", new ClrFunction(engine, "canPlayType", (_, args) => host.CanPlayMediaType(TypeConverter.ToString(args[0]))));
        native.Set("isTypeSupported", new ClrFunction(engine, "isTypeSupported", (_, args) => host.IsMediaSourceTypeSupported(TypeConverter.ToString(args[0]))));
        native.Set("requestKeySystemAccess", new ClrFunction(engine, "requestKeySystemAccess", (_, args) =>
        {
            var configurations = System.Text.Json.JsonSerializer.Deserialize(TypeConverter.ToString(args[1]), KeySystemJson.Default.ListScriptKeySystemConfiguration) ?? [];
            return host.RequestMediaKeySystemAccess(TypeConverter.ToString(args[0]), configurations) is { } accepted
                ? System.Text.Json.JsonSerializer.Serialize(accepted, KeySystemJson.Default.ScriptKeySystemConfiguration)
                : JsValue.Null;
        }));
        native.Set("createMediaKeys", new ClrFunction(engine, "createMediaKeys", (_, args) =>
            host.CreateMediaKeys(TypeConverter.ToString(args[0])) is { } keys ? MediaKeysHandle(engine, keys) : JsValue.Null));
        native.Set("setMediaKeys", new ClrFunction(engine, "setMediaKeys", (_, args) =>
        {
            if (args[0] is not NodeWrapper { Node: Element element })
            {
                return JsValue.Null;
            }

            IScriptMediaKeys? keys = null;
            if (args[1] is ObjectInstance handle && !Keys.TryGetValue(handle, out keys))
            {
                return "The MediaKeys object is not usable.";
            }

            try
            {
                host.SetMediaKeys(element, keys);
                return JsValue.Null;
            }
            catch (InvalidOperationException e)
            {
                return e.Message;
            }
        }));
        native.Set("createMediaSource", new ClrFunction(engine, "createMediaSource", (_, args) =>
            host.CreateMediaSource(new JintRealm.JintCallback(args[0], [], null)) is { } source ? MediaSourceHandle(engine, source) : JsValue.Null));
        native.Set("createObjectURL", new ClrFunction(engine, "createObjectURL", (_, args) =>
        {
            if (args[0] is not ObjectInstance handle || !Sources.TryGetValue(handle, out var source))
            {
                return JsValue.Null;
            }

            try
            {
                return host.CreateObjectUrl(source);
            }
            catch (NotSupportedException)
            {
                return JsValue.Null;
            }
        }));
        native.Set("revokeObjectURL", new ClrFunction(engine, "revokeObjectURL", (_, args) =>
        {
            host.RevokeObjectUrl(TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        var install = engine.Evaluate(Prepared);
        engine.Call(install, native);
    }

    // The host's media sources by their handles (a handle is a plain object of functions, so createObjectURL finds its source).
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptMediaSource> Sources = new();

    /// <summary>{ readyState(), duration(), setDuration(v), addSourceBuffer(type, onEvent), removeSourceBuffer(h), endOfStream(error) }.</summary>
    private static JsObject MediaSourceHandle(Engine engine, IScriptMediaSource source)
    {
        var handle = new JsObject(engine);
        var buffers = new System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptSourceBuffer>();
        handle.Set("readyState", new ClrFunction(engine, "readyState", (_, _) => source.ReadyState));
        handle.Set("duration", new ClrFunction(engine, "duration", (_, _) => source.Duration));
        handle.Set("setDuration", new ClrFunction(engine, "setDuration", (_, args) =>
        {
            source.Duration = TypeConverter.ToNumber(args[0]);
            return JsValue.Undefined;
        }));
        handle.Set("addSourceBuffer", new ClrFunction(engine, "addSourceBuffer", (_, args) =>
        {
            IScriptSourceBuffer buffer;
            try
            {
                buffer = source.AddSourceBuffer(TypeConverter.ToString(args[0]), new JintRealm.JintCallback(args[1], [], null));
            }
            catch (NotSupportedException)
            {
                return "NotSupportedError";
            }
            catch (InvalidOperationException)
            {
                return "InvalidStateError";
            }

            var bufferHandle = SourceBufferHandle(engine, buffer);
            buffers.Add(bufferHandle, buffer);
            return bufferHandle;
        }));
        handle.Set("removeSourceBuffer", new ClrFunction(engine, "removeSourceBuffer", (_, args) =>
        {
            if (args[0] is ObjectInstance bufferHandle && buffers.TryGetValue(bufferHandle, out var buffer))
            {
                source.RemoveSourceBuffer(buffer);
            }

            return JsValue.Undefined;
        }));
        handle.Set("endOfStream", new ClrFunction(engine, "endOfStream", (_, args) =>
        {
            source.EndOfStream(args[0].IsNull() || args[0].IsUndefined() ? null : TypeConverter.ToString(args[0]));
            return JsValue.Undefined;
        }));
        Sources.Add(handle, source);
        return handle;
    }

    /// <summary>{ updating(), buffered(), timestampOffset(), setTimestampOffset(v), append(binary), remove(start, end), abort() }.</summary>
    private static JsObject SourceBufferHandle(Engine engine, IScriptSourceBuffer buffer)
    {
        var handle = new JsObject(engine);
        handle.Set("updating", new ClrFunction(engine, "updating", (_, _) => buffer.Updating));
        handle.Set("buffered", new ClrFunction(engine, "buffered", (_, _) => new JsArray(engine, [.. buffer.Buffered.Select(value => (JsValue)value)])));
        handle.Set("timestampOffset", new ClrFunction(engine, "timestampOffset", (_, _) => buffer.TimestampOffset));
        handle.Set("setTimestampOffset", new ClrFunction(engine, "setTimestampOffset", (_, args) =>
        {
            buffer.TimestampOffset = TypeConverter.ToNumber(args[0]);
            return JsValue.Undefined;
        }));
        handle.Set("append", new ClrFunction(engine, "append", (_, args) =>
        {
            buffer.AppendBuffer(System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[0])));
            return JsValue.Undefined;
        }));
        handle.Set("remove", new ClrFunction(engine, "remove", (_, args) =>
        {
            buffer.Remove(TypeConverter.ToNumber(args[0]), TypeConverter.ToNumber(args[1]));
            return JsValue.Undefined;
        }));
        handle.Set("abort", new ClrFunction(engine, "abort", (_, _) =>
        {
            buffer.Abort();
            return JsValue.Undefined;
        }));
        return handle;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ObjectInstance, IScriptMediaKeys> Keys = new();

    /// <summary>{ createSession(type, onEvent), setServerCertificate(bytes) }.</summary>
    private static JsObject MediaKeysHandle(Engine engine, IScriptMediaKeys keys)
    {
        var handle = new JsObject(engine);
        Keys.AddOrUpdate(handle, keys);
        handle.Set("createSession", new ClrFunction(engine, "createSession", (_, args) =>
        {
            try
            {
                return KeySessionHandle(engine, keys.CreateSession(TypeConverter.ToString(args[0]), new JintRealm.JintCallback(args[1], [], null)));
            }
            catch (NotSupportedException e)
            {
                return e.Message;
            }
        }));
        handle.Set("setServerCertificate", new ClrFunction(engine, "setServerCertificate", (_, args) =>
            keys.SetServerCertificate(System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[0])))));
        return handle;
    }

    /// <summary>{ id(), statuses() (key id, status, ...), generateRequest(type, data), update(data), close(), remove() }; errors as [name, message].</summary>
    private static JsObject KeySessionHandle(Engine engine, IScriptKeySession session)
    {
        var handle = new JsObject(engine);
        handle.Set("id", new ClrFunction(engine, "id", (_, _) => session.SessionId));
        handle.Set("statuses", new ClrFunction(engine, "statuses", (_, _) => new JsArray(engine,
            [.. session.KeyStatuses.SelectMany(k => (JsValue[])[System.Text.Encoding.Latin1.GetString(k.KeyId), k.Status])])));
        handle.Set("generateRequest", new ClrFunction(engine, "generateRequest", (_, args) => Attempt(engine, () =>
            session.GenerateRequest(TypeConverter.ToString(args[0]), System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[1]))))));
        handle.Set("update", new ClrFunction(engine, "update", (_, args) => Attempt(engine, () =>
            session.Update(System.Text.Encoding.Latin1.GetBytes(TypeConverter.ToString(args[0]))))));
        handle.Set("close", new ClrFunction(engine, "close", (_, _) =>
        {
            session.Close();
            return JsValue.Undefined;
        }));
        handle.Set("remove", new ClrFunction(engine, "remove", (_, _) =>
        {
            session.Remove();
            return JsValue.Undefined;
        }));
        return handle;
    }

    // Null, or the error name and message the realm rejects with: TypeError for data that does not parse.
    private static JsValue Attempt(Engine engine, Action action)
    {
        try
        {
            action();
            return JsValue.Null;
        }
        catch (ArgumentException e)
        {
            return new JsArray(engine, ["TypeError", e.Message]);
        }
        catch (NotSupportedException e)
        {
            return new JsArray(engine, ["NotSupportedError", e.Message]);
        }
        catch (InvalidOperationException e)
        {
            return new JsArray(engine, ["InvalidStateError", e.Message]);
        }
    }
}

/// <summary>The key system configurations as JSON between the realm's script and the host (source generated).</summary>
[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(List<ScriptKeySystemConfiguration>))]
[System.Text.Json.Serialization.JsonSerializable(typeof(ScriptKeySystemConfiguration))]
internal sealed partial class KeySystemJson : System.Text.Json.Serialization.JsonSerializerContext;
