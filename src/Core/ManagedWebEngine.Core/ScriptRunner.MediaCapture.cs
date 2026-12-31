using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// The engine's half of <c>navigator.mediaDevices</c> (#1506): getUserMedia picks the devices that meet the constraints
/// (<see cref="MediaConstraints"/>), asks the host for the permission with them (the person may choose another one), opens them
/// through the capture backend and hands the realm its tracks; enumerateDevices lists the devices (names and ids only after
/// the document was given one); the tracks' methods, srcObject and the events of the devices. A document's tracks end with it.
/// The checks of the permission come first: a document that may not ask (no secure context, the Permissions Policy) is refused
/// with NotAllowedError without asking.
/// </summary>
internal sealed partial class ScriptRunner
{
    private readonly Dictionary<string, CaptureTrack> _captureTracks = new(StringComparer.Ordinal);
    // The settings of the tracks that ended, for getSettings after stop (the last ones, as Chrome keeps them).
    private readonly Dictionary<string, string> _endedTracks = new(StringComparer.Ordinal);
    private ScriptCallback? _captureListener;
    // Whether the document may see device information (names, ids, devicechange, the failed constraint): after a grant.
    private bool _devicesExposed;

    // What the document's device ids are hashed with: the engine's secret salt and the document's origin.
    private string CaptureIdScope => (_context?.Page.Services.CaptureIdSalt ?? string.Empty) + "\n" + _document.Origin.Serialize();

    Task<string>? IScriptHost.GetUserMedia(string constraintsJson, ScriptCallback completion)
    {
        if (_worker is not null || _disposed || _context is null)
        {
            return null;
        }

        var task = GetUserMediaAsync(_context, constraintsJson);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    Task<string>? IScriptHost.GetDisplayMedia(string optionsJson, ScriptCallback completion)
    {
        if (_worker is not null || _disposed || _context is null)
        {
            return null;
        }

        var task = GetDisplayMediaAsync(_context, optionsJson);
        _ = CompleteFetchAsync(task, completion);
        return task;
    }

    string IScriptHost.EnumerateMediaDevices()
    {
        var devices = _worker is null && !_disposed ? _context?.Page.Services.Capture?.Devices ?? [] : [];
        var scope = CaptureIdScope;
        var list = new JsonArray();
        foreach (var kind in new[] { CaptureDeviceKind.AudioInput, CaptureDeviceKind.VideoInput })
        {
            var name = kind == CaptureDeviceKind.AudioInput ? "audioinput" : "videoinput";
            foreach (var device in devices.Where(d => d.Kind == kind))
            {
                // Before a device was given: one entry per kind, without ids and names (Media Capture and Streams §9.2.1).
                list.Add(_devicesExposed
                    ? new JsonObject
                    {
                        ["deviceId"] = MediaConstraints.IdFor(scope, device.Id), ["kind"] = name, ["label"] = device.Name,
                        ["groupId"] = MediaConstraints.IdFor(scope, device.GroupId),
                    }
                    : new JsonObject { ["deviceId"] = "", ["kind"] = name, ["label"] = "", ["groupId"] = "" });
                if (!_devicesExposed)
                {
                    break;
                }
            }
        }

        return list.ToJsonString();
    }

    string IScriptHost.MediaTrackCommand(string trackId, string command, string argumentJson)
    {
        if (_disposed || !_captureTracks.TryGetValue(trackId, out var track) || track.Ended)
        {
            return command == "describe" && _endedTracks.TryGetValue(trackId, out var last) ? last : """{"ended":true}""";
        }

        switch (command)
        {
            case "stop":
                EndCaptureTrack(track, fire: false);
                return "{}";
            case "enable" or "disable":
                track.Enabled = command == "enable";
                return "{}";
            case "clone":
                var clone = new CaptureTrack(Guid.NewGuid().ToString(), this, track.Origin, track.IdScope, track.Source, track.Constraints?.DeepClone() as JsonObject)
                {
                    Enabled = track.Enabled,
                };
                track.Source.Add(clone);
                Started(clone);
                return clone.Describe().ToJsonString();
            case "apply" when track.Source.FromGraph:
            case "apply" when track.IsScreen:
                // A destination node's track has no device to change to: the constraints are kept, nothing else changes.
                // A screen keeps the limits it started with (#1515); the constraints are kept for getConstraints.
                track.Constrain(MediaConstraints.Parse(argumentJson));
                return track.Describe().ToJsonString();
            case "apply":
                return Apply(track, MediaConstraints.Parse(argumentJson));
            default:
                return track.Describe().ToJsonString();
        }
    }

    void IScriptHost.SetMediaCaptureListener(ScriptCallback onEvent) => _captureListener = onEvent;

    void IScriptHost.SetMediaSourceObject(Element media, IReadOnlyList<string>? trackIds)
    {
        if (_disposed || _context is null)
        {
            return;
        }

        var element = _context.Page.Media.Get(media, _context);
        element.SetCaptureTracks(trackIds is null ? null
            : [.. trackIds.Select(id => _captureTracks.GetValueOrDefault(id)).OfType<CaptureTrack>().Where(t => !t.Ended)]);
    }

    /// <summary>
    /// Ends <paramref name="track"/> (stop(), the host's stop, the device gone, the document's end) and frees its device with
    /// the source's last track; with <paramref name="fire"/> the realm hears "ended".
    /// </summary>
    internal void EndCaptureTrack(CaptureTrack track, bool fire)
    {
        var described = track.Describe().ToJsonString();
        if (!track.Stop())
        {
            return;
        }

        _captureTracks.Remove(track.Id);
        _endedTracks[track.Id] = described;
        _context?.Page.CaptureTrackEnded(track);
        if (fire && !_disposed)
        {
            _ = QueueCaptureEvent("ended", track.Id);
        }
    }

    /// <summary>
    /// The capture backend's devices changed: the realm fires devicechange, where the document may see device information
    /// (Media Capture and Streams §9.2: after a grant), so another document of the page learns nothing of the devices.
    /// </summary>
    internal void CaptureDevicesChanged()
    {
        if (!_disposed && _worker is null && _devicesExposed)
        {
            _ = QueueCaptureEvent("devicechange", string.Empty);
        }
    }

    // The document ends: its tracks stop, without events.
    private void EndCaptureTracks()
    {
        foreach (var track in _captureTracks.Values.ToArray())
        {
            EndCaptureTrack(track, fire: false);
        }
    }

    private async Task QueueCaptureEvent(string type, string trackId)
    {
        await Task.Yield();
        if (_disposed || _captureListener is not { } listener)
        {
            return;
        }

        Report(Timed(() => _realm.Invoke(listener, [type, trackId])));
        PerformMicrotaskCheckpoint();
    }

    private async Task<string> GetUserMediaAsync(BrowsingContext context, string json)
    {
        var root = MediaConstraints.Parse(json);
        var wanted = new List<(CaptureDeviceKind Kind, PermissionKind Permission, JsonObject? Constraints)>();
        foreach (var (name, kind, permission) in new[]
        {
            ("audio", CaptureDeviceKind.AudioInput, PermissionKind.Microphone), ("video", CaptureDeviceKind.VideoInput, PermissionKind.Camera),
        })
        {
            switch (root?[name])
            {
                case JsonObject constraints:
                    wanted.Add((kind, permission, constraints));
                    break;
                case JsonValue value when value.TryGetValue<bool>(out var on) && on:
                    wanted.Add((kind, permission, null));
                    break;
            }
        }

        if (wanted.Count == 0)
        {
            return Error("TypeError", "At least one of audio and video must be requested");
        }

        if (!Page.MayAskForPermission(context, _document, wanted.Select(w => w.Permission)))
        {
            return Error("NotAllowedError", "Permission denied");
        }

        var origin = _document.Origin.Serialize();
        var scope = CaptureIdScope;
        var capture = context.Page.Services.Capture;
        var devices = capture is null ? [] : await Task.Run(() => capture.Devices);
        var candidates = new List<List<MediaConstraints.Selection>>();
        foreach (var (kind, _, constraints) in wanted)
        {
            var fitting = MediaConstraints.Select(devices, kind, constraints, scope, out var failed);
            if (fitting.Count == 0)
            {
                // The failed constraint only where device information may be seen (Media Capture and Streams, "constraint
                // failure"): before, it would tell the devices' capabilities without a grant.
                return failed is null
                    ? Error("NotFoundError", "Requested device not found")
                    : Error("OverconstrainedError", string.Empty, _devicesExposed ? failed : string.Empty);
            }

            candidates.Add(fitting);
        }

        CaptureDeviceChoice[] choices =
        [
            .. wanted.Zip(candidates).SelectMany(pair => pair.Second.Select(s => new CaptureDeviceChoice(pair.First.Permission, s.Device.Id, s.Device.Name))),
        ];
        var (allowed, chosen) = await context.Page.RequestPermissionAsync(context, _document, [.. wanted.Select(w => w.Permission)], choices);
        if (_disposed)
        {
            return Error("AbortError", "The document is gone");
        }

        if (!allowed)
        {
            return Error("NotAllowedError", "Permission denied");
        }

        var selections = candidates.Select(fitting => fitting.FirstOrDefault(s => chosen?.Any(c => c.Id == s.Device.Id) == true) ?? fitting[0]).ToList();
        var sources = new List<CaptureSource>();
        string? failure = null;
        try
        {
            foreach (var selection in selections)
            {
                sources.Add(await Task.Run(() => CaptureSource.Open(capture!, selection)));
            }
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
        {
            failure = selections[sources.Count].Video is not null ? "Could not start video source" : "Could not start audio source";
        }

        if (failure is not null || _disposed)
        {
            foreach (var source in sources)
            {
                source.Close();
            }

            return failure is not null ? Error("NotReadableError", failure) : Error("AbortError", "The document is gone");
        }

        _devicesExposed = true;
        var tracks = new JsonArray();
        for (var i = 0; i < sources.Count; i++)
        {
            var track = new CaptureTrack(Guid.NewGuid().ToString(), this, origin, scope, sources[i], wanted[i].Constraints?.DeepClone() as JsonObject);
            sources[i].Add(track);
            Started(track);
            // After the track: a device that failed while it opened ends it at once.
            Watch(sources[i]);
            tracks.Add(track.Describe());
        }

        return new JsonObject { ["tracks"] = tracks }.ToJsonString();
    }

    // getDisplayMedia (Screen Capture §5.1, #1515): the secure context and Permissions Policy display-capture
    // (NotAllowedError without asking), the user activation (InvalidStateError), the options' checks (video not false, no
    // min, exact or advanced: TypeError), then the host's choice every time (cancelled: NotAllowedError) and the capture backend's screen with the limits
    // of the constraints (max, else ideal; at most 3840 × 2160 at 30 fps by default). System sound is not shared: audio is
    // ignored.
    private async Task<string> GetDisplayMediaAsync(BrowsingContext context, string json)
    {
        // The order of Screen Capture §5.1: the policy, the user activation, then the options.
        var capture = context.Page.Services.Capture;
        if (!Page.MayAskForPermission(context, _document, [PermissionKind.DisplayCapture]))
        {
            return Error("NotAllowedError", "Permission denied");
        }

        if (!context.Page.HasTransientActivation)
        {
            return Error("InvalidStateError", "getDisplayMedia requires transient activation from a user gesture.");
        }

        var root = MediaConstraints.Parse(json);
        JsonObject? constraints = null;
        switch (root?["video"])
        {
            case JsonValue value when value.TryGetValue<bool>(out var on) && !on:
                return Error("TypeError", "video must be requested");
            case JsonObject video:
                constraints = video;
                break;
        }

        foreach (var part in new[] { root?["video"], root?["audio"] })
        {
            if (part is JsonObject asked && (asked.ContainsKey("advanced")
                || asked.Any(pair => pair.Value is JsonObject range && (range.ContainsKey("min") || range.ContainsKey("exact")))))
            {
                return Error("TypeError", "min, exact and advanced constraints are not allowed");
            }
        }

        if (capture is null)
        {
            return Error("NotAllowedError", "Permission denied");
        }

        var cursor = Text(constraints?["cursor"]) is "motion" or "never" ? Text(constraints?["cursor"])! : "always";
        var settings = new ScreenCaptureSettings((int)Limit(constraints?["width"], 3840), (int)Limit(constraints?["height"], 2160),
            Limit(constraints?["frameRate"], 30), ShowCursor: cursor != "never");
        // The system's sound (#1516): asked for with audio, unless the page excludes it (systemAudio "exclude", as in Chrome).
        var audioConstraints = root?["audio"] as JsonObject;
        var wantsAudio = root?["audio"] switch
        {
            JsonValue value when value.TryGetValue<bool>(out var on) => on,
            JsonObject => true,
            _ => false,
        } && Text(root?["systemAudio"]) != "exclude";
        var origin = _document.Origin.Serialize();
        var (requestId, answer) = context.Page.RequestDisplayCaptureAsync(origin, cursor, wantsAudio);
        var chosen = await answer;
        if (chosen is not { } picked)
        {
            return _disposed ? Error("AbortError", "The document is gone") : Error("NotAllowedError", "Permission denied by user");
        }

        // From here on the host keeps the chosen source open (the portal's session) until it hears that this share ended.
        if (_disposed)
        {
            context.Page.DisplayCaptureEnded(requestId);
            return Error("AbortError", "The document is gone");
        }

        ScreenSource screen = picked.Kind switch
        {
            DisplayCaptureSourceKind.PipeWire => new PipeWireScreenSource(picked.Descriptor, (uint)picked.NodeId),
            // A monitor (window 0) only as its area of the screen; the same source as IpcEngineConnection grants out of process.
            DisplayCaptureSourceKind.X11 => picked.Window == 0
                ? new X11ScreenSource(picked.Display, 0) { X = picked.X, Y = picked.Y, Width = picked.Width, Height = picked.Height }
                : new X11ScreenSource(picked.Display, (ulong)picked.Window),
            _ => new TestScreenSource(Math.Max(1, picked.Width), Math.Max(1, picked.Height), settings.MaxFrameRate),
        };
        var share = new ScreenShare(picked.Label, picked.Surface == DisplaySurface.Window ? "window" : "monitor", cursor, settings);
        // The share ends for the host once the screen and its sound (#1516) both stopped.
        var running = new StrongBox<int>(1);
        void Stopped()
        {
            if (Interlocked.Decrement(ref running.Value) == 0)
            {
                context.Page.DisplayCaptureEnded(requestId);
            }
        }

        CaptureSource source;
        try
        {
            source = await Task.Run(() => CaptureSource.OpenScreen(capture, screen, share, Stopped));
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
        {
            context.Page.DisplayCaptureEnded(requestId);
            return Error("NotReadableError", "Could not start video source");
        }

        // The system's sound where the person allowed it: the test tone with the test screen, else what the system plays without
        // the engine's own sound. A sound that does not open leaves the screen without it, as Chrome does.
        CaptureSource? sound = null;
        if (wantsAudio && picked.SystemAudio)
        {
            SystemAudioSource system = picked.Kind == DisplayCaptureSourceKind.Test ? new TestSystemAudioSource(440) : new OutputSystemAudioSource();
            Interlocked.Increment(ref running.Value);
            try
            {
                sound = await Task.Run(() => CaptureSource.OpenSystemAudio(capture, system, share, new AudioCaptureSettings(48_000, 2), Stopped));
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
            {
                Stopped();
            }
        }

        if (_disposed)
        {
            source.Close();
            sound?.Close();
            return Error("AbortError", "The document is gone");
        }

        var track = new CaptureTrack(Guid.NewGuid().ToString(), this, origin, CaptureIdScope, source, constraints?.DeepClone() as JsonObject);
        source.Add(track);
        Started(track);
        var tracks = new JsonArray(track.Describe());
        if (sound is not null)
        {
            var audioTrack = new CaptureTrack(Guid.NewGuid().ToString(), this, origin, CaptureIdScope, sound, audioConstraints?.DeepClone() as JsonObject);
            sound.Add(audioTrack);
            Started(audioTrack);
            tracks.Add(audioTrack.Describe());
        }

        // The screen gone (the window closed, the portal's session ended) ends its sound with it; the sound gone only itself.
        Watch(source, sound);
        if (sound is not null)
        {
            Watch(sound);
        }

        return new JsonObject { ["tracks"] = tracks }.ToJsonString();

        static string? Text(JsonNode? node) => node switch
        {
            JsonValue value when value.TryGetValue<string>(out var text) => text,
            JsonObject range => Text(range["ideal"]),
            _ => null,
        };

        // A bare number or ideal is what the page would like; max is a limit; the smaller one of both counts.
        static double Limit(JsonNode? node, double fallback)
        {
            static double? Number(JsonNode? value) => value is JsonValue v && v.TryGetValue<double>(out var d) && d > 0 ? d : null;
            var wanted = node is JsonObject range ? Math.Min(Number(range["max"]) ?? double.MaxValue, Number(range["ideal"]) ?? double.MaxValue) : Number(node) ?? double.MaxValue;
            return wanted == double.MaxValue ? fallback : Math.Max(1, wanted);
        }
    }

    // applyConstraints: the current device and settings where they still meet the constraints best; otherwise the track
    // moves to the device and settings that do (a new device: the old one is freed with its last track).
    private string Apply(CaptureTrack track, JsonObject? constraints)
    {
        var current = track.Source.Selection;
        var devices = (_context?.Page.Services.Capture?.Devices ?? []).Where(d => d.Kind == current.Device.Kind)
            .OrderBy(d => d.Id == current.Device.Id ? 0 : 1);
        var fitting = MediaConstraints.Select(devices, current.Device.Kind, constraints, track.IdScope, out var failed);
        if (fitting.Count == 0)
        {
            return new JsonObject { ["error"] = "OverconstrainedError", ["constraint"] = failed ?? "deviceId" }.ToJsonString();
        }

        var best = fitting[0];
        if (best.Device.Id == current.Device.Id && best.Video == current.Video && best.Audio == current.Audio)
        {
            track.Constrain(constraints);
            return track.Describe().ToJsonString();
        }

        // Other settings of the same camera: it is closed before it opens again where no clone shares it, since a camera
        // without PipeWire opens only once.
        var reopen = best.Device.Id == current.Device.Id && track.Source.IsOnly(track);
        if (reopen)
        {
            track.Source.Close();
        }

        CaptureSource source;
        try
        {
            source = CaptureSource.Open(_context!.Page.Services.Capture!, best);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or IOException)
        {
            if (reopen)
            {
                // Its device is closed already: the track ends.
                EndCaptureTrack(track, fire: true);
            }

            return new JsonObject { ["error"] = "NotReadableError", ["message"] = e.Message }.ToJsonString();
        }

        track.Replace(source, constraints);
        Watch(source);
        return track.Describe().ToJsonString();
    }

    private void Started(CaptureTrack track)
    {
        _captureTracks[track.Id] = track;
        if (!track.Source.FromGraph)
        {
            _context?.Page.CaptureTrackStarted(track);
        }
    }

    // The device of a source goes away or fails: its tracks end and fire ended (on the engine thread), and those of
    // <paramref name="with"/> too (a screen's sound, #1516).
    private void Watch(CaptureSource source, CaptureSource? with = null)
    {
        var sync = SynchronizationContext.Current;
        source.WhenEnded(_ => Page.PostTo(sync, () =>
        {
            foreach (var track in _captureTracks.Values.Where(t => t.Source == source || (with is not null && t.Source == with)).ToArray())
            {
                EndCaptureTrack(track, fire: true);
            }
        }));
    }

    private static string Error(string name, string message, string? constraint = null) =>
        new JsonObject { ["error"] = name, ["message"] = message, ["constraint"] = constraint }.ToJsonString();
}
