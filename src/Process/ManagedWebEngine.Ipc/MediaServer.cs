using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Threading.Channels;
using ManagedWebEngine.Media;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The media process's side (#1486): serves the renderers' connections on an endpoint, each with its own players and track
/// buffers (by the ids the renderer gave them), on <paramref name="backend"/> (null: no media backend on this system, every
/// type is answered "" and every player fails). The players read their bytes from the renderer, their frames go to the
/// renderer through shared memory, and their sound goes from this process straight to the audio device. With
/// <paramref name="capture"/> it also serves the cameras and microphones (#1505): the devices and their changes, a camera's
/// frames as a player's, a microphone's PCM inline.
/// </summary>
public static class MediaServer
{
    /// <summary>Why a connection gets no devices when the media process serves none to the renderers.</summary>
    public const string NoCapture = "The media process serves no cameras or microphones here (capture runs on Linux).";

    /// <summary>Why a renderer may not open a real device: the host did not allow its kind for the renderer (#1506).</summary>
    public const string NotGranted = "The host has not allowed this kind of device for the renderer.";

    /// <summary>
    /// Listens on <paramref name="endpoint"/> and serves every connection until <paramref name="cancellationToken"/> is cancelled.
    /// With <paramref name="grants"/> (the system's devices, #1506) a connection opens a device only when the host allowed its
    /// kind for the connection's capture token (<see cref="MediaMessageKind.Identify"/>); without, every connection may open
    /// every device of <paramref name="capture"/> (the test device).
    /// </summary>
    public static Task ServeAsync(IMediaBackend? backend, string endpoint, Action listening, CancellationToken cancellationToken,
        string? allowedIdentity = null, ICaptureBackend? capture = null, CaptureGrants? grants = null)
    {
        return IpcTransport.AcceptManyAsync(endpoint, listening,
            stream => _ = Task.Run(() => ServeConnectionAsync(backend, stream, cancellationToken, capture, grants)),
            cancellationToken, allowedIdentity).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>
    /// Serves one renderer's connection until it closes; its players are disposed then. The read loop answers what the
    /// backend's calls wait for itself (the bytes the renderer read, a freed frame, a new segment, a cancel); every call into
    /// the backend runs in order on a worker of its own, so a call that reads the resource (GStreamer's Load reads its first
    /// bytes in the call) never waits for the read loop it blocks.
    /// </summary>
    public static async Task ServeConnectionAsync(IMediaBackend? backend, Stream stream, CancellationToken cancellationToken,
        ICaptureBackend? capture = null, CaptureGrants? grants = null)
    {
        var connection = new Connection(backend, stream, capture, grants);
        var calls = Channel.CreateUnbounded<(MediaMessageKind Kind, int Id, BinaryReader Payload)>(
            new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
        var worker = Task.Run(async () =>
        {
            try
            {
                await foreach (var (kind, id, payload) in calls.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
                {
                    using (payload)
                    {
                        connection.Handle(kind, id, payload);
                    }
                }
            }
            catch (Exception)
            {
                // Nonsense from the renderer, or a backend's call failed unexpectedly (a COM error of Media Foundation): the
                // connection ends, which also ends the read loop. The renderer's players report the media process's error and
                // its next player connects again, and no call of the renderer waits for an answer that never comes.
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }, CancellationToken.None);
        try
        {
            await using (stream)
            {
                while (await MediaWire.ReadAsync(stream, cancellationToken).ConfigureAwait(false) is { } message)
                {
                    if (connection.HandleAtOnce(message.Kind, message.Id, message.Payload))
                    {
                        message.Payload.Dispose();
                        continue;
                    }

                    calls.Writer.TryWrite(message);
                }
            }
        }
        catch (Exception exception) when (IsConnectionEnd(exception))
        {
            // The renderer is gone, or it sent nonsense: its connection ends.
        }
        finally
        {
            // Pending reads fail, so a call that waits for one returns; the worker skips the calls still queued.
            connection.Close();
            calls.Writer.TryComplete();
            try
            {
                await worker.ConfigureAwait(false);
            }
            finally
            {
                connection.Dispose();
            }
        }
    }

    private static bool IsConnectionEnd(Exception exception) =>
        exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException or InvalidDataException
            or EndOfStreamException or KeyNotFoundException;

    /// <summary>
    /// The segment of a Segment message. On Linux only a memfd passed over the socket: a path from the renderer is refused.
    /// On Windows a file the renderer made in its session folder: only a file named <c>media-…</c>, no link, directly in a
    /// session folder of an engine (<c>managedwebengine-…</c> in the temporary folder). This process has no sandbox, so a
    /// compromised renderer must not make it write frames into any other file of the user.
    /// </summary>
    private static MappedSegment OpenSegment(Stream stream, string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            if (path.Length > 0)
            {
                throw new InvalidDataException("A segment comes as a descriptor here, not as a path.");
            }

            var socket = (stream as NetworkStream)?.Socket ?? throw new InvalidDataException("A shared memory descriptor needs a Unix domain socket.");
            var (descriptor, _) = DescriptorPassing.Receive(socket);
            if (descriptor < 0)
            {
                throw new InvalidDataException("No shared memory descriptor.");
            }

            // Only a memfd sealed against shrinking: a renderer that shrank a mapped segment would crash this process (SIGBUS).
            if (!DescriptorPassing.IsSealed(descriptor))
            {
                DescriptorPassing.Close(descriptor);
                throw new InvalidDataException("The shared memory descriptor is not sealed.");
            }

            return MappedSegment.FromDescriptor(descriptor, writable: true);
        }

        var file = new FileInfo(Path.GetFullPath(path));
        var folder = file.Directory;
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        if (!file.Name.StartsWith("media-", StringComparison.Ordinal) || folder is null
            || !folder.Name.StartsWith("managedwebengine-", StringComparison.Ordinal)
            || !string.Equals(Path.TrimEndingDirectorySeparator(folder.Parent?.FullName ?? ""), root, StringComparison.OrdinalIgnoreCase)
            || !file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
        {
            throw new InvalidDataException($"\"{path}\" is no media segment of a renderer's session folder.");
        }

        return MappedSegment.Open(file.FullName, writable: true);
    }

    private sealed class Connection : IDisposable
    {
        private readonly IMediaBackend? _backend;
        private readonly Stream _stream;
        private readonly ICaptureBackend? _capture;
        private readonly ConcurrentDictionary<int, ICaptureStream> _captures = new();
        // The PipeWire descriptors of OpenScreen requests the worker has not taken yet (#1514), by the request's id.
        private readonly ConcurrentDictionary<int, int> _descriptors = new();
        private readonly Lock _write = new();
        private readonly ConcurrentDictionary<int, ServedPlayer> _players = new();
        private readonly SemaphoreSlim _decodings = new(2);
        private readonly ConcurrentDictionary<int, (IMediaTrackBuffer Track, ServedPlayer Owner)> _tracks = new();
        private readonly ConcurrentDictionary<int, ServedCodec> _codecs = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<(long? Length, byte[]? Bytes, string? Error)>> _reads = new();
        private readonly ConcurrentDictionary<int, CancellationTokenSource> _operations = new();
        private readonly ConcurrentDictionary<int, ServedAudioOutput> _outputs = new();
        private readonly CaptureGrants? _grants;
        private int _nextRead;
        private volatile bool _closed;
        // The connection's capture token (#1506), from the host's first message; whether any message came before.
        private string? _token;
        private bool _started;

        public Connection(IMediaBackend? backend, Stream stream, ICaptureBackend? capture, CaptureGrants? grants)
        {
            _backend = backend;
            _stream = stream;
            _capture = capture;
            _grants = grants;
            if (capture is not null)
            {
                capture.DevicesChanged += OnDevicesChanged;
            }
        }

        private void OnDevicesChanged(object? sender, EventArgs e) => Send(MediaMessageKind.DevicesChanged, 0);

        /// <summary>
        /// The messages a backend's call may wait for, handled on the read loop: true when <paramref name="kind"/> is one. A
        /// segment's descriptor follows its message on the socket, so it is taken off right here.
        /// </summary>
        public bool HandleAtOnce(MediaMessageKind kind, int id, BinaryReader reader)
        {
            var first = !_started;
            _started = true;
            switch (kind)
            {
                case MediaMessageKind.GrantScreen:
                    // The host's own connection (#1515), only as its first message and with grants: an X11 screen's id, or a
                    // PipeWire remote whose descriptor follows.
                    var grantToken = reader.ReadString();
                    var grantKind = (ScreenSourceKind)reader.ReadByte();
                    if (grantKind == ScreenSourceKind.SystemAudio)
                    {
                        // The system's sound the person allowed with the screen (#1516), for one open.
                        if (!first || _grants is null)
                        {
                            throw new InvalidDataException("A system sound grant only from the host, first on its connection.");
                        }

                        _grants.GrantSystemAudio(grantToken);
                        Send(MediaMessageKind.Reply, id, w => w.Write(true));
                        return true;
                    }

                    if (grantKind == ScreenSourceKind.X11)
                    {
                        var screenId = reader.ReadString();
                        if (!first || _grants is null)
                        {
                            throw new InvalidDataException("A screen grant only from the host, first on its connection.");
                        }

                        _grants.GrantScreen(grantToken, screenId);
                        Send(MediaMessageKind.Reply, id, w => w.Write(true));
                        return true;
                    }

                    var node = reader.ReadUInt32();
                    if (OperatingSystem.IsWindows() || (_stream as NetworkStream)?.Socket is not { } grantSocket)
                    {
                        throw new InvalidDataException("A PipeWire remote needs a Unix domain socket.");
                    }

                    var (remote, _) = DescriptorPassing.Receive(grantSocket);
                    if (!first || _grants is null || remote < 0)
                    {
                        if (remote >= 0)
                        {
                            DescriptorPassing.Close(remote);
                        }

                        throw new InvalidDataException("A PipeWire remote only from the host, first on its connection.");
                    }

                    _grants.GrantRemote(grantToken, node, remote);
                    // The host waits for this, so the renderer it answers next finds the remote.
                    Send(MediaMessageKind.Reply, id, w => w.Write(true));
                    return true;
                case MediaMessageKind.Identify:
                    // Only the host's first message names the token; the renderer cannot name one afterwards.
                    var token = reader.ReadString();
                    _token = first ? token : _token;
                    return true;
                case MediaMessageKind.ReadReply:
                    var known = reader.ReadInt64();
                    var answer = reader.ReadBoolean() ? (known < 0 ? (long?)null : known, reader.ReadBytes(reader.ReadInt32()), (string?)null)
                        : (known < 0 ? null : known, null, reader.ReadString());
                    if (_reads.TryRemove(id, out var read))
                    {
                        read.TrySetResult(answer);
                    }

                    return true;
                case MediaMessageKind.Segment:
                    var segment = OpenSegment(_stream, reader.ReadString());
                    if (_players.TryGetValue(id, out var framed))
                    {
                        framed.NewSegment(segment);
                    }
                    else if (_codecs.TryGetValue(id, out var decoding))
                    {
                        decoding.NewSegment(segment);
                    }
                    else
                    {
                        // A player disposed meanwhile.
                        segment.Dispose();
                    }

                    return true;
                // A PipeWire screen's descriptor (#1514) follows its message on the socket: taken off here, kept by the request's
                // id for the worker, which opens the screen and closes it after.
                case MediaMessageKind.OpenScreen:
                    reader.ReadInt32();
                    if ((ScreenSourceKind)reader.ReadByte() == ScreenSourceKind.PipeWire)
                    {
                        if (OperatingSystem.IsWindows())
                        {
                            throw new InvalidDataException("A PipeWire screen opens on Linux only.");
                        }

                        var socket = (_stream as NetworkStream)?.Socket ?? throw new InvalidDataException("A PipeWire descriptor needs a Unix domain socket.");
                        var (descriptor, _) = DescriptorPassing.Receive(socket);
                        if (descriptor < 0)
                        {
                            throw new InvalidDataException("No PipeWire descriptor.");
                        }

                        if (_descriptors.TryRemove(id, out var previous))
                        {
                            DescriptorPassing.Close(previous);
                        }

                        _descriptors[id] = descriptor;
                    }

                    reader.BaseStream.Position = 0;
                    return false;
                // The audio outputs (#1509) never wait for the worker: their ring's descriptor follows on the socket, and a stop
                // must not wait behind a Load.
                case MediaMessageKind.OpenAudioOutput:
                    OpenAudio(id, reader);
                    return true;
                case MediaMessageKind.StopAudio or MediaMessageKind.DisposeAudio:
                    if (_outputs.TryRemove(id, out var stopped))
                    {
                        stopped.Dispose();
                    }

                    return true;
                case MediaMessageKind.FrameDone:
                    if (_players.TryGetValue(id, out var shown))
                    {
                        shown.FrameDone();
                    }
                    else if (_codecs.TryGetValue(id, out var decoded))
                    {
                        decoded.FrameDone();
                    }

                    return true;
                // An append or a remove gets its cancellation here, so a Cancel that comes while it still waits behind other
                // calls on the worker is not lost.
                case MediaMessageKind.Append or MediaMessageKind.Remove or MediaMessageKind.FlushCodec:
                    _operations[id] = new CancellationTokenSource();
                    return false;
                case MediaMessageKind.Cancel:
                    if (_operations.TryGetValue(id, out var operation))
                    {
                        try
                        {
                            operation.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                            // The append or remove finished meanwhile.
                        }
                    }

                    return true;
                default:
                    return false;
            }
        }

        // An audio output on the renderer's ring: its format checked (the ring must hold the frames it claims), the backend's
        // output opened, then answered; the ring's segment is taken off the socket before anything can fail.
        private void OpenAudio(int request, BinaryReader reader)
        {
            var (output, rate, channels, frames) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            var segment = OpenSegment(_stream, reader.ReadString());

            // An id the renderer uses again frees its old output first, so nothing stays behind unreachable.
            if (_outputs.TryRemove(output, out var previous))
            {
                previous.Dispose();
            }

            // At most MaxRingSeconds of frames, so the ring stays far below 2 GiB, whatever segment the renderer sent.
            string? error = null;
            if (rate is < 1 or > 768_000 || channels is < 1 or > 32 || frames < 1 || frames > rate * AudioRing.MaxRingSeconds
                || AudioRing.SizeFor(frames, channels) > segment.Capacity)
            {
                error = "The audio output's format or ring is invalid.";
            }
            else if (_backend?.CreateAudioOutput() is not { } device)
            {
                error = "The media process has no audio output on this system.";
            }
            else
            {
                var served = new ServedAudioOutput(this, output, device, new AudioRing(segment, frames, channels));
                error = served.Start(new AudioOutputFormat(rate, channels));
                if (error is null)
                {
                    _outputs[output] = served;
                }
                else
                {
                    served.Dispose();
                    segment = null;
                }
            }

            if (error is not null)
            {
                segment?.Dispose();
            }

            Send(MediaMessageKind.Reply, request, w =>
            {
                w.Write(error is null);
                if (error is not null)
                {
                    w.Write(error);
                }
            });
        }

        /// <summary>A call into the backend, on the connection's worker, in the order the renderer sent them.</summary>
        public void Handle(MediaMessageKind kind, int id, BinaryReader reader)
        {
            if (_closed)
            {
                return;
            }

            switch (kind)
            {
                case MediaMessageKind.CanPlayType:
                    var type = reader.ReadString();
                    var support = _backend?.CanPlayType(type) ?? MediaSupport.No;
                    Send(MediaMessageKind.Reply, id, w => w.Write((byte)support));
                    break;
                case MediaMessageKind.CanPlaySegments:
                    var segmentType = reader.ReadString();
                    var segmentSupport = _backend?.CanPlaySegments(segmentType) ?? MediaSupport.No;
                    Send(MediaMessageKind.Reply, id, w => w.Write((byte)segmentSupport));
                    break;
                case MediaMessageKind.CreatePlayer:
                    var mimeType = reader.ReadNullableString();
                    var length = reader.ReadInt64();
                    var served = new ServedPlayer(this, id);
                    var source = new RemoteByteSource(this, id, mimeType, length);
                    served.Attach(_backend?.CreatePlayer(source, served));
                    _players[id] = served;
                    break;
                case MediaMessageKind.CreateSegmentPlayer:
                    var segments = new ServedPlayer(this, id);
                    segments.Attach(_backend?.CreateSegmentPlayer(segments));
                    _players[id] = segments;
                    break;
                case MediaMessageKind.Load:
                    _players.GetValueOrDefault(id)?.Load();
                    break;
                case MediaMessageKind.Play:
                    _players.GetValueOrDefault(id)?.Player?.Play();
                    _players.GetValueOrDefault(id)?.SendState();
                    break;
                case MediaMessageKind.Pause:
                    _players.GetValueOrDefault(id)?.Player?.Pause();
                    _players.GetValueOrDefault(id)?.SendState();
                    break;
                case MediaMessageKind.Seek:
                    _players.GetValueOrDefault(id)?.Player?.Seek(reader.ReadDouble());
                    _players.GetValueOrDefault(id)?.SendState();
                    break;
                case MediaMessageKind.SetRate:
                    var rate = reader.ReadDouble();
                    _players.GetValueOrDefault(id)?.Player?.Rate = rate;
                    _players.GetValueOrDefault(id)?.SendState();
                    break;
                case MediaMessageKind.SetVolume:
                    var volume = reader.ReadDouble();
                    _players.GetValueOrDefault(id)?.Player?.Volume = volume;
                    break;
                case MediaMessageKind.SetMuted:
                    var muted = reader.ReadBoolean();
                    _players.GetValueOrDefault(id)?.Player?.Muted = muted;
                    break;
                case MediaMessageKind.SetAudioSink:
                    var handOver = reader.ReadBoolean();
                    _players.GetValueOrDefault(id)?.Player?.SetAudioSink(handOver ? new ServedSamples(this, id) : null);
                    break;
                case MediaMessageKind.DisposePlayer:
                    // A capture stream stops first, so no frame comes after; then its frames' segment goes with the player.
                    if (_captures.TryRemove(id, out var stopped))
                    {
                        stopped.Stop();
                    }

                    if (_players.TryRemove(id, out var disposed))
                    {
                        disposed.Dispose();
                    }

                    break;
                case MediaMessageKind.AddTrack:
                    AddTrack(id, reader.ReadInt32(), reader.ReadInt32(), reader.ReadString());
                    break;
                case MediaMessageKind.RemoveTrack:
                    var owner = reader.ReadInt32();
                    if (_tracks.TryRemove(id, out var removed) && _players.TryGetValue(owner, out var ownerPlayer))
                    {
                        (ownerPlayer.Player as IMediaSegmentPlayer)?.RemoveTrack(removed.Track);
                    }

                    break;
                // Answered with the player's properties after the call: the page reads the new duration at once.
                case MediaMessageKind.SetDuration:
                    var timed = _players.GetValueOrDefault(reader.ReadInt32());
                    var duration = reader.ReadDouble();
                    (timed?.Player as IMediaSegmentPlayer)?.SetDuration(duration);
                    Send(MediaMessageKind.Reply, id, w => ServedPlayer.WriteSnapshot(w, timed?.Player));
                    break;
                case MediaMessageKind.EndOfStream:
                    var ended = _players.GetValueOrDefault(reader.ReadInt32());
                    (ended?.Player as IMediaSegmentPlayer)?.EndOfStream();
                    Send(MediaMessageKind.Reply, id, w => ServedPlayer.WriteSnapshot(w, ended?.Player));
                    break;
                case MediaMessageKind.Append:
                    var appendTrack = _tracks[reader.ReadInt32()];
                    var bytes = reader.ReadBytes(reader.ReadInt32());
                    Run(id, appendTrack.Track, appendTrack.Owner, token => appendTrack.Track.AppendAsync(bytes, token));
                    break;
                case MediaMessageKind.Remove:
                    var removeTrack = _tracks[reader.ReadInt32()];
                    var (start, end) = (reader.ReadDouble(), reader.ReadDouble());
                    Run(id, removeTrack.Track, removeTrack.Owner, token => removeTrack.Track.RemoveAsync(start, end, token));
                    break;
                case MediaMessageKind.ResetParser:
                    _tracks[id].Track.ResetParser();
                    break;
                case MediaMessageKind.SetTimestampOffset:
                    _tracks[id].Track.TimestampOffset = reader.ReadDouble();
                    break;
                case MediaMessageKind.DecodeAudio:
                    var decodeRate = reader.ReadInt32();
                    DecodeAudio(id, decodeRate, reader.ReadBytes(reader.ReadInt32()));
                    break;
                case MediaMessageKind.CodecSupported:
                    var asked = reader.ReadConfig();
                    var supported = _backend?.Codecs?.IsSupported(asked) ?? false;
                    Send(MediaMessageKind.Reply, id, w => w.Write(supported));
                    break;
                case MediaMessageKind.CreateCodec:
                    CreateCodec(id, reader.ReadConfig());
                    break;
                case MediaMessageKind.Decode:
                    var chunk = reader.ReadChunk();
                    _codecs.GetValueOrDefault(id)?.Call(codec => codec.Decoder?.Decode(chunk));
                    break;
                case MediaMessageKind.EncodeFrame:
                    var (width, height, stride, timestamp, frameDuration, keyFrame) =
                        (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt64(), reader.ReadDuration(), reader.ReadBoolean());
                    var frame = new CodecVideoFrame(width, height, stride, reader.ReadBytes(reader.ReadInt32()), timestamp, frameDuration);
                    _codecs.GetValueOrDefault(id)?.Call(codec => codec.Encoder?.Encode(frame, keyFrame));
                    break;
                case MediaMessageKind.EncodeAudio:
                    var samples = reader.ReadAudio();
                    _codecs.GetValueOrDefault(id)?.Call(codec => codec.Encoder?.Encode(samples));
                    break;
                case MediaMessageKind.FlushCodec:
                    Flush(id, _codecs.GetValueOrDefault(reader.ReadInt32()));
                    break;
                case MediaMessageKind.ResetCodec:
                    _codecs.GetValueOrDefault(id)?.Reset();
                    break;
                case MediaMessageKind.DisposeCodec:
                    if (_codecs.TryRemove(id, out var gone))
                    {
                        gone.Dispose();
                    }

                    break;
                case MediaMessageKind.ListDevices:
                    Send(MediaMessageKind.Reply, id, w => w.WriteDevices(
                        _capture is null ? NoCapture : _capture.UnavailableReason,
                        _capture?.Devices ?? []));
                    break;
                case MediaMessageKind.OpenVideo:
                    var (videoStream, camera) = (reader.ReadInt32(), reader.ReadString());
                    var video = new VideoCaptureSettings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble());
                    var frames = new ServedPlayer(this, videoStream);
                    _players[videoStream] = frames;
                    OpenCapture(id, videoStream, camera, capture => capture.OpenVideo(camera, video, frames));
                    break;
                case MediaMessageKind.OpenScreen:
                    OpenScreen(id, reader);
                    break;
                case MediaMessageKind.OpenSystemAudio:
                    var systemStream = reader.ReadInt32();
                    var (systemKind, frequency) = (reader.ReadByte(), reader.ReadDouble());
                    var systemSettings = new AudioCaptureSettings(reader.ReadInt32(), reader.ReadInt32());
                    SystemAudioSource systemSource = systemKind switch
                    {
                        1 => new OutputSystemAudioSource(),
                        2 => new TestSystemAudioSource(frequency),
                        _ => throw new InvalidDataException($"Unknown system sound source {systemKind}."),
                    };
                    // What the system plays only by the host's grant to the renderer, used up by this open (#1516); the test
                    // tone for every renderer.
                    var systemGranted = _grants is null || systemSource is TestSystemAudioSource
                        || (_token is not null && _grants.TakeSystemAudio(_token));
                    OpenCapture(id, systemStream, systemSource.Id, capture => !systemGranted
                        ? throw new IOException(NotGranted)
                        : capture.OpenSystemAudio(systemSource, systemSettings, new ServedSamples(this, systemStream)));
                    break;
                case MediaMessageKind.OpenAudio:
                    var (audioStream, microphone) = (reader.ReadInt32(), reader.ReadString());
                    var audio = new AudioCaptureSettings(reader.ReadInt32(), reader.ReadInt32());
                    OpenCapture(id, audioStream, microphone, capture => capture.OpenAudio(microphone, audio, new ServedSamples(this, audioStream)));
                    break;
                default:
                    throw new InvalidDataException($"Unknown media message {kind}.");
            }
        }

        // The PipeWire remote the host handed over for this connection's renderer (#1515), now this call's to close; -1 for none.
        private PipeWireScreenSource TakeRemote(uint node, out int descriptor)
        {
            descriptor = _token is not null && _grants is not null ? _grants.TakeRemote(_token, node) : -1;
            return new PipeWireScreenSource(descriptor, node);
        }

        // A screen (#1514) under the renderer's stream id, its frames as a camera's; the PipeWire descriptor of the read loop is
        // closed once the backend opened it (its pipeline keeps a duplicate) or failed.
        private void OpenScreen(int request, BinaryReader reader)
        {
            var screenStream = reader.ReadInt32();
            var kind = (ScreenSourceKind)reader.ReadByte();
            var descriptor = -1;
            if (kind == ScreenSourceKind.PipeWire && !_descriptors.TryRemove(request, out descriptor))
            {
                throw new InvalidDataException("A PipeWire screen without its descriptor.");
            }

            try
            {
                ScreenSource source = kind switch
                {
                    ScreenSourceKind.PipeWire => new PipeWireScreenSource(descriptor, reader.ReadUInt32()),
                    // The remote the host handed over for this renderer (#1515); without one the grant check below refuses it.
                    ScreenSourceKind.PipeWireGranted => TakeRemote(reader.ReadUInt32(), out descriptor),
                    ScreenSourceKind.X11 => new X11ScreenSource(reader.ReadNullableString(), reader.ReadUInt64())
                    {
                        X = reader.ReadInt32(),
                        Y = reader.ReadInt32(),
                        Width = reader.ReadInt32(),
                        Height = reader.ReadInt32(),
                    },
                    ScreenSourceKind.Test => new TestScreenSource(reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble())
                    {
                        ResizeAfterFrames = reader.ReadInt32(),
                        ResizedWidth = reader.ReadInt32(),
                        ResizedHeight = reader.ReadInt32(),
                        EndAfterFrames = reader.ReadInt32(),
                    },
                    _ => throw new InvalidDataException($"Unknown screen source {kind}."),
                };
                var settings = new ScreenCaptureSettings(reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadBoolean());
                var frames = new ServedPlayer(this, screenStream);
                _players[screenStream] = frames;
                // A real screen only by the host's grant to the renderer, used up by this open (#1515): a handed-over PipeWire
                // remote, or the chosen X11 screen or window; a renderer's own PipeWire descriptor is never granted. The test
                // source for every renderer.
                var granted = _grants is null || source is TestScreenSource
                    || (kind == ScreenSourceKind.PipeWireGranted ? descriptor >= 0 : _token is not null && _grants.TakeScreen(_token, source.Id));
                OpenCapture(request, screenStream, source.Id, capture =>
                    !granted
                        ? throw new IOException(NotGranted)
                        : capture.OpenScreen(source, settings, frames));
            }
            finally
            {
                if (descriptor >= 0)
                {
                    DescriptorPassing.Close(descriptor);
                }
            }
        }

        // A camera or microphone opened under the renderer's stream id, answered with whether it opened and else why.
        private void OpenCapture(int request, int streamId, string deviceId, Func<ICaptureBackend, ICaptureStream> open)
        {
            string? error = null;
            var unknownDevice = false;
            try
            {
                // The system's devices only by the host's grant of their kind (#1506); an unknown id fails as before.
                if (_grants is not null && _capture?.Devices.FirstOrDefault(d => d.Id == deviceId) is { } device
                    && (_token is null || !_grants.IsGranted(_token, device.Kind)))
                {
                    throw new IOException(NotGranted);
                }

                var opened = open(_capture ?? throw new IOException(NoCapture));
                _captures[streamId] = opened;
                opened.Ended += (sender, e) =>
                {
                    if (_captures.TryRemove(streamId, out _))
                    {
                        var message = MediaWire.Message(MediaMessageKind.CaptureEnded, streamId, w => w.Write(e.Message));
                        if (_players.TryGetValue(streamId, out var frames))
                        {
                            // After the frame that waits, as a player's events.
                            frames.Send(message);
                        }
                        else
                        {
                            Send(message);
                        }
                    }
                };
            }
            catch (Exception exception) when (exception is ArgumentException or IOException)
            {
                (error, unknownDevice) = (exception.Message, exception is ArgumentException);
                if (_players.TryRemove(streamId, out var unused))
                {
                    unused.Dispose();
                }
            }

            Send(MediaMessageKind.Reply, request, w =>
            {
                // Opened; else whether the device is unknown (ArgumentException) or failed to open, and the message.
                w.Write(error is null);
                w.Write(unknownDevice);
                w.WriteNullableString(error);
            });
        }

        private void AddTrack(int request, int player, int track, string mimeType)
        {
            var added = false;
            if (_players.TryGetValue(player, out var served) && served.Player is IMediaSegmentPlayer segments)
            {
                try
                {
                    _tracks[track] = (segments.AddTrack(mimeType), served);
                    added = true;
                }
                catch (NotSupportedException)
                {
                }
            }

            Send(MediaMessageKind.Reply, request, w => w.Write(added));
        }

        // A file of decodeAudioData (#1510), decoded off the worker (it takes as long as the file is), answered with its samples;
        // a result too large for one message is answered as not decoded.
        // At most two decodings of one renderer at a time, so one renderer cannot fill the shared media process with them.
        private void DecodeAudio(int request, int sampleRate, byte[] file) => _ = Task.Run(async () =>
        {
            DecodedAudio? decoded = null;
            await _decodings.WaitAsync().ConfigureAwait(false);
            try
            {
                decoded = _closed ? null : _backend?.DecodeAudio(file, sampleRate);
            }
            catch (Exception)
            {
                // A failing backend is a file it cannot decode.
            }
            finally
            {
                _decodings.Release();
            }

            if (decoded is not null && (long)decoded.Samples.Length * sizeof(float) > MessageFraming.MaxMessageLength - 64)
            {
                decoded = null;
            }

            Send(MediaMessageKind.Reply, request, w =>
            {
                w.Write(decoded is not null);
                if (decoded is not null)
                {
                    w.Write(decoded.SampleRate);
                    w.Write(decoded.Channels);
                    w.Write(decoded.Samples.Length);
                    w.Write(MemoryMarshal.AsBytes(decoded.Samples.AsSpan()));
                }
            });
        });

        // A codec of the renderer's (#1512); one that cannot be made reports an error to it.
        private void CreateCodec(int id, MediaCodecConfig config)
        {
            var served = new ServedCodec(this, id);
            if (!_codecs.TryAdd(id, served))
            {
                // An id in use (a broken renderer): refused, so the codec behind it is not lost without being freed.
                throw new InvalidDataException($"The codec id {id} is in use.");
            }

            if (_backend?.Codecs is not { } codecs)
            {
                served.Error("The media process has no codecs on this system.");
                return;
            }

            served.Call(codec =>
            {
                if (config.Kind is MediaCodecKind.VideoDecoder or MediaCodecKind.AudioDecoder)
                {
                    codec.Decoder = codecs.CreateDecoder(config, codec);
                }
                else
                {
                    codec.Encoder = codecs.CreateEncoder(config, codec);
                }
            });
        }

        // A codec's flush, answered with its outcome once every output before it went out.
        private void Flush(int request, ServedCodec? codec)
        {
            var cancellation = _operations.GetOrAdd(request, _ => new CancellationTokenSource());
            Task flushing;
            try
            {
                flushing = codec?.Decoder?.FlushAsync(cancellation.Token) ?? codec?.Encoder?.FlushAsync(cancellation.Token)
                    ?? Task.FromException(new InvalidOperationException("The codec is not configured."));
            }
            catch (Exception exception)
            {
                flushing = Task.FromException(exception);
            }

            _ = flushing.ContinueWith(task =>
            {
                _operations.TryRemove(request, out _);
                cancellation.Dispose();
                var (status, message) = task.IsCanceled ? (CodecFlushStatus.Cancelled, "")
                    : task.IsFaulted ? (CodecFlushStatus.Failed, task.Exception!.InnerException?.Message ?? "The codec failed.")
                    : (CodecFlushStatus.Done, "");
                Send(MediaMessageKind.Reply, request, w =>
                {
                    w.Write((byte)status);
                    w.Write(message);
                });
            }, TaskScheduler.Default);
        }

        // An append or a remove, answered with its outcome, the track's buffered ranges and the player's properties once it finished.
        private void Run(int request, IMediaTrackBuffer track, ServedPlayer owner, Func<CancellationToken, Task> operation)
        {
            var cancellation = _operations.GetOrAdd(request, _ => new CancellationTokenSource());
            _ = Task.Run(async () =>
            {
                var status = MediaTrackStatus.Done;
                var message = "";
                try
                {
                    await operation(cancellation.Token).ConfigureAwait(false);
                }
                catch (InvalidDataException exception)
                {
                    (status, message) = (MediaTrackStatus.InvalidData, exception.Message);
                }
                catch (OperationCanceledException)
                {
                    status = MediaTrackStatus.Cancelled;
                }
                catch (Exception exception)
                {
                    (status, message) = (MediaTrackStatus.Failed, exception.Message);
                }
                finally
                {
                    _operations.TryRemove(request, out _);
                    cancellation.Dispose();
                }

                Send(MediaMessageKind.Reply, request, w =>
                {
                    w.Write((byte)status);
                    w.Write(message);
                    w.WriteRanges(track.Buffered);
                    owner.WriteSnapshot(w);
                });
            });
        }

        public async ValueTask<int> ReadAsync(int player, long offset, Memory<byte> buffer, Action<long?> length, CancellationToken cancellationToken)
        {
            var id = Interlocked.Increment(ref _nextRead);
            var pending = new TaskCompletionSource<(long? Length, byte[]? Bytes, string? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
            _reads[id] = pending;
            if (_closed)
            {
                _reads.TryRemove(id, out _);
                throw new IOException("The renderer is gone.");
            }

            var count = Math.Min(buffer.Length, MediaWire.MaxRead);
            Send(MediaMessageKind.Read, id, w =>
            {
                w.Write(player);
                w.Write(offset);
                w.Write(count);
            });
            (long? Length, byte[]? Bytes, string? Error) answer;
            try
            {
                answer = await pending.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _reads.TryRemove(id, out _);
            }

            length(answer.Length);
            if (answer.Bytes is not { } bytes)
            {
                throw new IOException(answer.Error);
            }

            bytes.CopyTo(buffer);
            return bytes.Length;
        }

        public void Send(MediaMessageKind kind, int id, Action<BinaryWriter>? payload = null) => Send(MediaWire.Message(kind, id, payload));

        public void Send(byte[] message)
        {
            if (_closed)
            {
                return;
            }

            try
            {
                lock (_write)
                {
                    _stream.Write(message);
                    _stream.Flush();
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
            {
                // The renderer is gone: the read loop ends the connection.
            }
        }

        /// <summary>The connection ended: no more messages go out, and the backend's pending reads and appends fail.</summary>
        public void Close()
        {
            _closed = true;
            foreach (var read in _reads.Values)
            {
                read.TrySetResult((null, null, "The renderer is gone."));
            }

            foreach (var operation in _operations.Values)
            {
                try
                {
                    operation.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            // A decoder's thread that waits for a free segment gives up.
            foreach (var codec in _codecs.Values)
            {
                codec.Abandon();
            }
        }

        /// <summary>After <see cref="Close"/> and the worker's end: the players go.</summary>
        public void Dispose()
        {
            if (_capture is not null)
            {
                _capture.DevicesChanged -= OnDevicesChanged;
            }

            foreach (var capture in _captures.Values)
            {
                capture.Stop();
            }

            foreach (var descriptor in _descriptors.Values)
            {
                DescriptorPassing.Close(descriptor);
            }

            _descriptors.Clear();

            _captures.Clear();
            foreach (var output in _outputs.Values)
            {
                output.Dispose();
            }

            _outputs.Clear();
            foreach (var player in _players.Values)
            {
                player.Dispose();
            }

            _players.Clear();
            _tracks.Clear();
            foreach (var codec in _codecs.Values)
            {
                codec.Dispose();
            }

            _codecs.Clear();
        }
    }

    /// <summary>
    /// A codec of the renderer's (#1512) and the output of its decoder or encoder. A decoder's video frames go through the
    /// codec's shared memory segment, one at a time: its thread waits until the renderer copied the last one out (FrameDone)
    /// or gave a segment large enough, so no frame is lost and the decoder is held back while the renderer lags. Audio,
    /// chunks and errors go inline. Every output carries the generation (the count of resets); a reset drops what waits.
    /// </summary>
    private sealed class ServedCodec(Connection connection, int id) : IMediaDecoderOutput, IMediaEncoderOutput, IDisposable
    {
        private readonly object _gate = new();
        private MappedSegment? _segment;
        private long _asked;
        private bool _busy;
        private bool _resetting;
        private bool _disposed;
        private int _generation;

        public IMediaDecoder? Decoder { get; set; }

        public IMediaEncoder? Encoder { get; set; }

        /// <summary>A call into the codec; one that fails reports an error to the renderer instead of ending the connection.</summary>
        public void Call(Action<ServedCodec> call)
        {
            try
            {
                call(this);
            }
            catch (Exception exception)
            {
                Error(exception.Message);
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                // A frame that waits for the segment is dropped, so a decoder that stops its thread in Reset is not held up.
                _resetting = true;
                Monitor.PulseAll(_gate);
            }

            try
            {
                Call(codec =>
                {
                    codec.Decoder?.Reset();
                    codec.Encoder?.Reset();
                });
            }
            finally
            {
                lock (_gate)
                {
                    _generation++;
                    _resetting = false;
                }
            }
        }

        public void Frame(CodecVideoFrame frame)
        {
            var size = (long)frame.Stride * frame.Height;
            lock (_gate)
            {
                var generation = _generation;
                while (!_disposed && !_resetting && generation == _generation)
                {
                    if (!_busy && _segment is { } segment && segment.Capacity >= size)
                    {
                        frame.Pixels.Span[..(int)size].CopyTo(segment.Bytes(size));
                        _busy = true;
                        connection.Send(MediaMessageKind.CodecFrame, id, w =>
                        {
                            w.Write(generation);
                            w.Write(frame.Width);
                            w.Write(frame.Height);
                            w.Write(frame.Stride);
                            w.Write(frame.Timestamp);
                            w.WriteDuration(frame.Duration);
                        });
                        return;
                    }

                    if ((_segment?.Capacity ?? 0) < size && _asked < size)
                    {
                        _asked = size;
                        connection.Send(MediaMessageKind.NeedSegment, id, w => w.Write(SharedFrames.CapacityFor(size)));
                    }

                    Monitor.Wait(_gate);
                }
            }
        }

        public void Audio(CodecAudioData data) => SendOutput(MediaMessageKind.CodecAudio, w => w.WriteAudio(data));

        public void Chunk(EncodedMediaChunk chunk, ReadOnlyMemory<byte> description) => SendOutput(MediaMessageKind.CodecChunk, w =>
        {
            w.WriteChunk(chunk);
            w.WriteBytes(description.Span);
        });

        public void Error(string message) => SendOutput(MediaMessageKind.CodecError, w => w.Write(message));

        public void Flushed() => SendOutput(MediaMessageKind.CodecFlushed, _ => { });

        private void SendOutput(MediaMessageKind kind, Action<BinaryWriter> payload)
        {
            lock (_gate)
            {
                if (_disposed || _resetting)
                {
                    return;
                }

                var generation = _generation;
                connection.Send(kind, id, w =>
                {
                    w.Write(generation);
                    payload(w);
                });
            }
        }

        public void FrameDone()
        {
            lock (_gate)
            {
                _busy = false;
                Monitor.PulseAll(_gate);
            }
        }

        public void NewSegment(MappedSegment segment)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    segment.Dispose();
                    return;
                }

                // The renderer copied the last frame of the old segment out before it made this one (see ServedPlayer).
                _segment?.Dispose();
                _segment = segment;
                _busy = false;
                Monitor.PulseAll(_gate);
            }
        }

        /// <summary>The connection ended: nothing waits for the renderer any more.</summary>
        public void Abandon()
        {
            lock (_gate)
            {
                _disposed = true;
                Monitor.PulseAll(_gate);
            }
        }

        public void Dispose()
        {
            Abandon();
            Decoder?.Dispose();
            Encoder?.Dispose();
            lock (_gate)
            {
                _segment?.Dispose();
                _segment = null;
            }
        }
    }

    /// <summary>A microphone's (or a player's, #1511) PCM to the renderer, inline: a block of 10 to 100 ms is a few kilobytes.</summary>
    private sealed class ServedSamples(Connection connection, int id) : IAudioSampleSink
    {
        public void Write(AudioSamples samples) =>
            connection.Send(MediaMessageKind.Samples, id, w =>
            {
                w.Write(samples.SampleRate);
                w.Write(samples.Channels);
                w.Write(samples.Time);
                w.Write(samples.Samples.Length);
                w.Write(MemoryMarshal.AsBytes(samples.Samples.Span));
            });
    }

    /// <summary>The engine's byte source of one player, read through the renderer.</summary>
    private sealed class RemoteByteSource(Connection connection, int player, string? mimeType, long length) : IMediaByteSource
    {
        private long _length = length;

        public string? MimeType => mimeType;

        public long? Length
        {
            get
            {
                var known = Interlocked.Read(ref _length);
                return known < 0 ? null : known;
            }
        }

        public ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken cancellationToken) =>
            connection.ReadAsync(player, offset, buffer, known => Interlocked.Exchange(ref _length, known ?? -1), cancellationToken);
    }

    /// <summary>
    /// One player and the sink of its frames: a frame goes into the player's shared memory segment once the renderer copied
    /// the last one out (FrameDone); meanwhile only the newest frame waits. A frame larger than the segment asks the renderer
    /// for a larger one (NeedSegment) and waits for it. The player's events wait behind a waiting frame, so the renderer sees them
    /// in the backend's order (SeekCompleted after the frame of the new position).
    /// </summary>
    private sealed class ServedPlayer(Connection connection, int id) : IVideoFrameSink, IDisposable
    {
        private readonly Lock _lock = new();
        private MappedSegment? _segment;
        private long _asked;
        // A larger segment is asked for: no frame goes into the old one any more, the renderer replaces it first.
        private bool _requested;
        private bool _busy;
        private VideoFrame? _waiting;
        private readonly List<byte[]> _held = [];
        private bool _disposed;

        public IMediaPlayer? Player { get; private set; }

        public void WriteSnapshot(BinaryWriter writer) => WriteSnapshot(writer, Player);

        /// <summary>The properties of <paramref name="player"/>; without one (no backend, a player that is gone) a failed one's.</summary>
        public static void WriteSnapshot(BinaryWriter writer, IMediaPlayer? player)
        {
            if (player is not null)
            {
                writer.WriteSnapshot(player);
                return;
            }

            writer.Write((byte)MediaPlayerState.Failed);
            writer.Write(double.NaN);
            writer.Write(0.0);
            writer.Write(0);
            writer.Write(0);
            writer.Write(0);
        }

        public void Attach(IMediaPlayer? player)
        {
            Player = player;
            if (player is not null)
            {
                player.EventRaised += OnEvent;
            }
        }

        public void Load()
        {
            if (Player is null)
            {
                connection.Send(MediaMessageKind.Event, id, w =>
                {
                    w.Write((byte)MediaPlayerEventKind.Error);
                    w.Write((byte)MediaErrorKind.SourceNotSupported);
                    w.WriteNullableString("The media process has no media backend on this system.");
                    w.Write(false);
                    WriteSnapshot(w);
                });
                return;
            }

            Player.Load();
        }

        /// <summary>The player's properties now, in order with its events and frames.</summary>
        public void SendState()
        {
            if (Player is not null)
            {
                Send(MediaWire.Message(MediaMessageKind.State, id, WriteSnapshot));
            }
        }

        // An event or a state: sent at once, or after the frame that waits.
        public void Send(byte[] message)
        {
            lock (_lock)
            {
                if (_waiting is not null)
                {
                    _held.Add(message);
                    return;
                }

                connection.Send(message);
            }
        }

        private void OnEvent(object? sender, MediaPlayerEvent e)
        {
            if (Player is not { } player)
            {
                return;
            }

            var message = MediaWire.Message(MediaMessageKind.Event, id, w =>
            {
                w.Write((byte)e.Kind);
                w.Write((byte)e.ErrorKind);
                w.WriteNullableString(e.Message);
                w.Write(e.MissingPlugin is not null);
                if (e.MissingPlugin is { } plugin)
                {
                    w.Write(plugin.Description);
                    w.Write(plugin.InstallPage);
                }

                w.WriteSnapshot(player);
            });
            Send(message);
        }

        public void Present(VideoFrame frame)
        {
            var size = (long)frame.Stride * frame.Height;
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                if (!_busy && !_requested && _segment is { } segment && segment.Capacity >= size)
                {
                    Write(frame, segment, size);
                    return;
                }

                // Kept until the renderer copied the last frame out or gave a segment large enough.
                _waiting = frame with { Pixels = frame.Pixels[..(int)size].ToArray() };
                if ((_segment?.Capacity ?? 0) < size && _asked < size)
                {
                    _asked = size;
                    _requested = true;
                    connection.Send(MediaMessageKind.NeedSegment, id, w => w.Write(SharedFrames.CapacityFor(size)));
                }
            }
        }

        public void PresentSurface(MediaSurfaceHandle surface) =>
            connection.Send(MediaMessageKind.Surface, id, w =>
            {
                w.Write((long)surface.Handle);
                w.Write(surface.Size.Width);
                w.Write(surface.Size.Height);
            });

        // Under the lock.
        private void Write(VideoFrame frame, MappedSegment segment, long size)
        {
            frame.Pixels.Span[..(int)size].CopyTo(segment.Bytes(size));
            _busy = true;
            connection.Send(MediaMessageKind.Frame, id, w =>
            {
                w.Write(frame.Width);
                w.Write(frame.Height);
                w.Write(frame.Stride);
                w.Write(frame.Time);
                if (Player is { } player)
                {
                    w.WriteSnapshot(player);
                }
            });
            foreach (var held in _held)
            {
                connection.Send(held);
            }

            _held.Clear();
        }

        public void FrameDone()
        {
            lock (_lock)
            {
                _busy = false;
                WriteWaiting();
            }
        }

        public void NewSegment(MappedSegment segment)
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    segment.Dispose();
                    return;
                }

                _segment?.Dispose();
                _segment = segment;
                _requested = false;
                // The renderer copies a frame out before it handles the next message: none is in the new segment yet, and the
                // FrameDone of the last frame in the old one came before this Segment.
                _busy = false;
                WriteWaiting();
            }
        }

        // Under the lock.
        private void WriteWaiting()
        {
            if (!_requested && _waiting is { } waiting && _segment is { } segment && (long)waiting.Stride * waiting.Height <= segment.Capacity)
            {
                _waiting = null;
                Write(waiting, segment, (long)waiting.Stride * waiting.Height);
            }
        }

        public void Dispose()
        {
            if (Player is { } player)
            {
                player.EventRaised -= OnEvent;
                player.Dispose();
            }

            lock (_lock)
            {
                _disposed = true;
                _segment?.Dispose();
                _segment = null;
                _waiting = null;
                _held.Clear();
            }
        }
    }

    /// <summary>
    /// An audio output of the backend fed from a renderer's ring (#1509): a thread empties the ring into the device as far as
    /// the device takes frames, and publishes the device's clock and latency in the ring's header; it looks every few
    /// milliseconds, far less than the ring holds. The device's events go to the renderer.
    /// </summary>
    private sealed class ServedAudioOutput(Connection connection, int id, IAudioOutput device, AudioRing ring) : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private Thread? _pump;

        /// <summary>Opens the device; null, or the reason it failed.</summary>
        public string? Start(AudioOutputFormat format)
        {
            string? error = null;
            device.EventRaised += (_, e) =>
            {
                error ??= e.Kind == AudioOutputEventKind.Error ? e.Message ?? "The audio output failed." : null;
                connection.Send(MediaMessageKind.AudioEvent, id, w =>
                {
                    w.Write((byte)e.Kind);
                    w.WriteNullableString(e.Message);
                });
            };
            device.Open(format);
            if (device.State != AudioOutputState.Playing)
            {
                return error ?? "The audio output could not open.";
            }

            _pump = new Thread(Pump) { IsBackground = true, Name = $"Audio output {id}" };
            _pump.Start();
            return null;
        }

        public void Dispose()
        {
            _stop.Cancel();
            if (_pump is { } pump && pump != Thread.CurrentThread)
            {
                pump.Join();
            }

            device.Dispose();
            ring.Segment.Dispose();
            _stop.Dispose();
        }

        // The frames taken are counted here only: the renderer can write the ring's header, so it is never read back. The pump
        // ends when the device failed; anything unexpected (a renderer's nonsense) ends this output with an Error, never the process.
        private void Pump()
        {
            long taken = 0;
            try
            {
                while (!_stop.IsCancellationRequested && device.State == AudioOutputState.Playing)
                {
                    // The renderer's counter only counts up to a full ring; anything else is nonsense and is not read.
                    var available = (int)Math.Clamp(ring.Written - taken, 0, ring.Frames);
                    var took = available == 0 ? 0 : device.Write(ring.Samples(taken, available));
                    taken += took;
                    ring.Taken = taken;
                    ring.Played = device.PlayedFrames;
                    ring.Latency = device.Latency;
                    if (took == 0 || took == available)
                    {
                        _stop.Token.WaitHandle.WaitOne(PumpInterval);
                    }
                }
            }
            catch (Exception exception)
            {
                device.Stop();
                connection.Send(MediaMessageKind.AudioEvent, id, w =>
                {
                    w.Write((byte)AudioOutputEventKind.Error);
                    w.WriteNullableString(exception.Message);
                });
            }
        }

        private static readonly TimeSpan PumpInterval = TimeSpan.FromMilliseconds(4);
    }
}
