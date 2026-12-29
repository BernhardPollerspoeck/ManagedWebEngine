using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using ManagedWebEngine.Media;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's media backend when media plays in the engine's media process (#1486): the media contract as proxies over a
/// connection to it, which <paramref name="connect"/> opens (through the host's broker) on the first use. The bytes still come
/// from the engine's byte sources, read here when the media process asks; the frames come back through shared memory. When
/// the media process ended (a crash, or someone killed it), every player of the broken connection reports an error, as
/// Chrome's media elements do when their media process is gone (MEDIA_ERR_DECODE); the next player connects again, which
/// starts the media process again. It is also the renderer's capture backend (#1505): the media process's cameras and
/// microphones, a camera's frames through shared memory as a player's, a microphone's PCM inline; a stream of a broken
/// connection ends with an error. The codecs of WebCodecs (#1512) are proxies over the same connection: a decoder's video
/// frames come back through a shared memory segment of their own, chunks, audio and the frames an encoder takes travel inline.
/// </summary>
public sealed class MediaClient(Func<Stream> connect, string segmentDirectory) : IMediaBackend, ICaptureBackend, IDisposable
{
    private readonly Lock _lock = new();
    private RemoteCodecs? _codecProxy;
    private Channel? _channel;
    private bool _disposed;
    private EventHandler? _devicesChanged;

    public IReadOnlyList<CaptureDevice> Devices => ListDevices().Devices;

    public string? UnavailableReason => ListDevices().UnavailableReason;

    /// <summary>Connects to the media process on the first handler, so its reports of plugged devices come.</summary>
    public event EventHandler? DevicesChanged
    {
        add
        {
            lock (_lock)
            {
                _devicesChanged += value;
            }

            Connect();
        }
        remove
        {
            lock (_lock)
            {
                _devicesChanged -= value;
            }
        }
    }

    public ICaptureStream OpenVideo(string deviceId, VideoCaptureSettings settings, IVideoFrameSink frames) =>
        OpenCapture(MediaMessageKind.OpenVideo, deviceId, frames, null, w =>
        {
            w.Write(deviceId);
            w.Write(settings.Width);
            w.Write(settings.Height);
            w.Write(settings.FrameRate);
        });

    public ICaptureStream OpenAudio(string deviceId, AudioCaptureSettings settings, IAudioSampleSink samples) =>
        OpenCapture(MediaMessageKind.OpenAudio, deviceId, null, samples, w =>
        {
            w.Write(deviceId);
            w.Write(settings.SampleRate);
            w.Write(settings.Channels);
        });

    /// <summary>
    /// A screen in the media process (#1514): a PipeWire stream's descriptor goes there over the socket (SCM_RIGHTS, Linux
    /// only); the caller keeps its own and may close it once this returned.
    /// </summary>
    public ICaptureStream OpenScreen(ScreenSource source, ScreenCaptureSettings settings, IVideoFrameSink frames)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        return OpenCapture(MediaMessageKind.OpenScreen, source.Id, frames, null, w =>
        {
            switch (source)
            {
                // Without a descriptor (#1515): the one the host handed the media process for this renderer (GrantScreen).
                case PipeWireScreenSource { Descriptor: < 0 } granted:
                    w.Write((byte)ScreenSourceKind.PipeWireGranted);
                    w.Write(granted.NodeId);
                    break;
                case PipeWireScreenSource pipeWire:
                    w.Write((byte)ScreenSourceKind.PipeWire);
                    w.Write(pipeWire.NodeId);
                    break;
                case X11ScreenSource x11:
                    w.Write((byte)ScreenSourceKind.X11);
                    w.WriteNullableString(x11.Display);
                    w.Write(x11.WindowId);
                    w.Write(x11.X);
                    w.Write(x11.Y);
                    w.Write(x11.Width);
                    w.Write(x11.Height);
                    break;
                case TestScreenSource test:
                    w.Write((byte)ScreenSourceKind.Test);
                    w.Write(test.Width);
                    w.Write(test.Height);
                    w.Write(test.FrameRate);
                    w.Write(test.ResizeAfterFrames);
                    w.Write(test.ResizedWidth);
                    w.Write(test.ResizedHeight);
                    w.Write(test.EndAfterFrames);
                    break;
                default:
                    throw new ArgumentException($"{source.GetType().Name} is no screen source the media process knows.", nameof(source));
            }

            w.Write(settings.MaxWidth);
            w.Write(settings.MaxHeight);
            w.Write(settings.MaxFrameRate);
            w.Write(settings.ShowCursor);
        }, (source as PipeWireScreenSource)?.Descriptor ?? -1);
    }

    /// <summary>The system's sound of a screen share in the media process (#1516); there only by the host's grant.</summary>
    public ICaptureStream OpenSystemAudio(SystemAudioSource source, AudioCaptureSettings settings, IAudioSampleSink samples)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(settings);
        return OpenCapture(MediaMessageKind.OpenSystemAudio, source.Id, null, samples, w =>
        {
            switch (source)
            {
                case OutputSystemAudioSource:
                    w.Write((byte)1);
                    w.Write(0.0);
                    break;
                case TestSystemAudioSource test:
                    w.Write((byte)2);
                    w.Write(test.Frequency);
                    break;
                default:
                    throw new ArgumentException($"{source.GetType().Name} is no system sound source the media process knows.", nameof(source));
            }

            w.Write(settings.SampleRate);
            w.Write(settings.Channels);
        });
    }

    private (string? UnavailableReason, CaptureDevice[] Devices) ListDevices()
    {
        using var reply = Connect()?.Call(MediaMessageKind.ListDevices, _ => { });
        return reply is null ? ("The media process cannot be reached.", []) : reply.ReadDevices();
    }

    // A stream in the media process under a new id: its frames come to a player of that id, its PCM to the samples' sink.
    // A descriptor of 0 or more follows the message on the socket (a PipeWire screen, #1514).
    private RemoteCaptureStream OpenCapture(MediaMessageKind kind, string deviceId, IVideoFrameSink? frames, IAudioSampleSink? samples,
        Action<BinaryWriter> payload, int descriptor = -1)
    {
        var channel = Connect() ?? throw new IOException("The media process cannot be reached.");
        var stream = new RemoteCaptureStream(deviceId, frames, samples);
        var transport = new RemotePlayer(channel, channel.NewId(), stream, source: null);
        stream.Attach(transport);
        channel.Register(transport, samples is null ? null : stream);
        BinaryReader? reply;
        try
        {
            reply = channel.Call(kind, w =>
            {
                w.Write(transport.Id);
                payload(w);
            }, descriptor);
        }
        catch
        {
            channel.Unregister(transport.Id);
            throw;
        }

        using var _ = reply;
        if (reply is null || !reply.ReadBoolean())
        {
            var unknown = reply?.ReadBoolean() ?? false;
            var message = reply?.ReadNullableString() ?? "The media process ended.";
            channel.Unregister(transport.Id);
            throw unknown ? new ArgumentException(message, nameof(deviceId)) : new IOException(message);
        }

        return stream;
    }

    private void OnDevicesChanged()
    {
        EventHandler? handlers;
        lock (_lock)
        {
            handlers = _devicesChanged;
        }

        handlers?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The media process's codecs (#1512); none is supported while it cannot be reached.</summary>
    public IMediaCodecs? Codecs => _codecProxy ??= new RemoteCodecs(this);

    public MediaSupport CanPlayType(string mimeType) => Ask(MediaMessageKind.CanPlayType, mimeType);

    public MediaSupport CanPlaySegments(string mimeType) => Ask(MediaMessageKind.CanPlaySegments, mimeType);

    public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames)
    {
        var channel = Connect();
        var player = new RemotePlayer(channel, channel?.NewId() ?? 0, frames, source);
        channel?.Add(player, MediaWire.Message(MediaMessageKind.CreatePlayer, player.Id, w =>
        {
            w.WriteNullableString(source.MimeType);
            w.Write(source.Length ?? -1);
        }));
        return player;
    }

    /// <summary>
    /// An audio output in the media process (#1509): the samples go through a ring in shared memory, which the media process
    /// empties into its device, so a write sends no message. It connects on <see cref="IAudioOutput.Open"/>.
    /// </summary>
    public IAudioOutput? CreateAudioOutput() => new RemoteAudioOutput(Connect);

    /// <summary>decodeAudioData's files (#1510), decoded in the media process; the samples come back in the reply.</summary>
    public DecodedAudio? DecodeAudio(byte[] file, int sampleRate)
    {
        using var reply = Connect()?.Call(MediaMessageKind.DecodeAudio, w =>
        {
            w.Write(sampleRate);
            w.Write(file.Length);
            w.Write(file);
        });
        if (reply is null || !reply.ReadBoolean())
        {
            return null;
        }

        var (rate, channels) = (reply.ReadInt32(), reply.ReadInt32());
        var samples = new float[reply.ReadInt32()];
        reply.BaseStream.ReadExactly(MemoryMarshal.AsBytes(samples.AsSpan()));
        return new DecodedAudio(rate, channels, samples);
    }

    public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames)
    {
        var channel = Connect();
        var player = new RemotePlayer(channel, channel?.NewId() ?? 0, frames, source: null);
        channel?.Add(player, MediaWire.Message(MediaMessageKind.CreateSegmentPlayer, player.Id));
        return player;
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            _channel?.Dispose();
            _channel = null;
        }
    }

    private MediaSupport Ask(MediaMessageKind kind, string mimeType)
    {
        if (Connect() is not { } channel)
        {
            return MediaSupport.No;
        }

        using var reply = channel.Call(kind, w => w.Write(mimeType));
        return reply is null ? MediaSupport.No : (MediaSupport)reply.ReadByte();
    }

    // The open connection, or a new one when there is none or it broke; null when the media process cannot be reached.
    private Channel? Connect()
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return null;
            }

            if (_channel is { IsBroken: false })
            {
                return _channel;
            }

            _channel?.Dispose();
            _channel = null;
            try
            {
                _channel = new Channel(connect(), segmentDirectory, OnDevicesChanged);
            }
            catch (Exception exception) when (exception is IOException or SocketException or OperationCanceledException or UnauthorizedAccessException)
            {
                // No media process: no player plays.
            }

            return _channel;
        }
    }

    /// <summary>One connection to the media process: its players and tracks by id, the answers awaited, and the read loop.</summary>
    internal sealed class Channel : IDisposable
    {
        private readonly Stream _stream;
        private readonly string _segmentDirectory;
        private readonly Lock _write = new();
        private readonly ConcurrentDictionary<int, RemotePlayer> _players = new();
        private readonly ConcurrentDictionary<int, RemoteCodec> _codecs = new();
        private readonly ConcurrentDictionary<int, RemoteAudioOutput> _outputs = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<BinaryReader?>> _replies = new();
        private readonly ConcurrentDictionary<int, IAudioSampleSink> _samples = new();
        private readonly Action? _devicesChanged;
        private readonly Task _reading;
        private int _nextId;
        private int _segments;
        private int _broken;

        public Channel(Stream stream, string segmentDirectory, Action? devicesChanged = null)
        {
            _stream = stream;
            _segmentDirectory = segmentDirectory;
            _devicesChanged = devicesChanged;
            _reading = Task.Run(ReadAsync);
        }

        public bool IsBroken => Volatile.Read(ref _broken) != 0;

        public int NewId() => Interlocked.Increment(ref _nextId);

        public void Add(RemotePlayer player, byte[] create)
        {
            _players[player.Id] = player;
            Send(create);
            if (IsBroken)
            {
                // Broken between the check and the add: the player hears it like the others.
                _players.TryRemove(player.Id, out _);
                player.Lost();
            }
        }

        public void Remove(int id)
        {
            _players.TryRemove(id, out _);
            _samples.TryRemove(id, out _);
        }

        /// <summary>Where a player's sound goes when it comes as Samples (#1511); null: nowhere.</summary>
        public void SetSamples(int id, IAudioSampleSink? samples)
        {
            if (samples is null)
            {
                _samples.TryRemove(id, out _);
            }
            else
            {
                _samples[id] = samples;
            }
        }

        public void Add(RemoteCodec codec, byte[] create)
        {
            _codecs[codec.Id] = codec;
            Send(create);
            if (IsBroken)
            {
                _codecs.TryRemove(codec.Id, out _);
                codec.Lost();
            }
        }

        public void RemoveCodec(int id) => _codecs.TryRemove(id, out _);

        /// <summary>A capture stream's player (its frames and end) and the sink of its PCM, before the stream is opened.</summary>
        public void Register(RemotePlayer transport, IAudioSampleSink? samples)
        {
            _players[transport.Id] = transport;
            if (samples is not null)
            {
                _samples[transport.Id] = samples;
            }
        }

        public void Unregister(int id)
        {
            _players.TryRemove(id, out _);
            _samples.TryRemove(id, out _);
        }

        /// <summary>
        /// Sends a request, with <paramref name="descriptor"/> right after it on the socket (none below 0), and waits for its
        /// answer; null when the connection broke.
        /// </summary>
        public BinaryReader? Call(MediaMessageKind kind, Action<BinaryWriter> payload, int descriptor = -1) =>
            CallAsync(kind, payload, CancellationToken.None, descriptor).AsTask().GetAwaiter().GetResult();

        public async ValueTask<BinaryReader?> CallAsync(MediaMessageKind kind, Action<BinaryWriter> payload, CancellationToken cancellationToken,
            int descriptor = -1)
        {
            if (descriptor >= 0 && (_stream is not NetworkStream { Socket.AddressFamily: AddressFamily.Unix } || !OperatingSystem.IsLinux()))
            {
                throw new ArgumentException("A descriptor goes to the media process only over a Unix domain socket (Linux).");
            }

            var id = NewId();
            // Built first, so a payload that throws leaves no answer awaited.
            var message = MediaWire.Message(kind, id, payload);
            var reply = new TaskCompletionSource<BinaryReader?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _replies[id] = reply;
            if (IsBroken)
            {
                _replies.TryRemove(id, out _);
                return null;
            }

            Send(message, descriptor);
            await using var registration = cancellationToken.Register(() => Send(MediaWire.Message(MediaMessageKind.Cancel, id)));
            return await reply.Task.ConfigureAwait(false);
        }

        /// <summary>Sends <paramref name="message"/>, and <paramref name="descriptor"/> right after it on the socket (none below 0).</summary>
        public void Send(byte[] message, int descriptor = -1)
        {
            if (IsBroken)
            {
                return;
            }

            try
            {
                lock (_write)
                {
                    _stream.Write(message);
                    _stream.Flush();
                    if (descriptor >= 0)
                    {
                        DescriptorPassing.Send(((NetworkStream)_stream).Socket, descriptor);
                    }
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException)
            {
                MarkBroken();
            }
        }

        public void Dispose()
        {
            MarkBroken();
            _stream.Dispose();
            try
            {
                _reading.Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
            }
        }

        private async Task ReadAsync()
        {
            try
            {
                while (await MediaWire.ReadAsync(_stream, CancellationToken.None).ConfigureAwait(false) is { } message)
                {
                    Handle(message.Kind, message.Id, message.Payload);
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or InvalidDataException
                or EndOfStreamException)
            {
                // The media process ended.
            }

            MarkBroken();
        }

        private void Handle(MediaMessageKind kind, int id, BinaryReader reader)
        {
            switch (kind)
            {
                case MediaMessageKind.Reply:
                    if (_replies.TryRemove(id, out var reply))
                    {
                        reply.TrySetResult(reader);
                    }

                    return;
                case MediaMessageKind.Read:
                    var player = reader.ReadInt32();
                    var (offset, count) = (reader.ReadInt64(), reader.ReadInt32());
                    if (_players.TryGetValue(player, out var reading))
                    {
                        _ = AnswerReadAsync(id, reading, offset, count);
                    }
                    else
                    {
                        Send(MediaWire.Message(MediaMessageKind.ReadReply, id, w =>
                        {
                            w.Write(-1L);
                            w.Write(false);
                            w.Write("The player is gone.");
                        }));
                    }

                    break;
                case MediaMessageKind.NeedSegment:
                    if (_players.TryGetValue(id, out var growing))
                    {
                        growing.NewSegment(this, reader.ReadInt64());
                    }
                    else if (_codecs.TryGetValue(id, out var decoding))
                    {
                        decoding.NewSegment(this, reader.ReadInt64());
                    }

                    break;
                case MediaMessageKind.Event:
                    _players.GetValueOrDefault(id)?.OnEvent(reader);
                    break;
                case MediaMessageKind.Frame:
                    if (_players.TryGetValue(id, out var showing))
                    {
                        showing.OnFrame(reader);
                    }

                    // Copied out (or the player is gone): the segment is free for the next frame.
                    Send(MediaWire.Message(MediaMessageKind.FrameDone, id));
                    break;
                case MediaMessageKind.State:
                    _players.GetValueOrDefault(id)?.Update(reader.ReadSnapshot());
                    break;
                case MediaMessageKind.Surface:
                    _players.GetValueOrDefault(id)?.OnSurface(reader);
                    break;
                case MediaMessageKind.CodecFrame:
                    _codecs.GetValueOrDefault(id)?.OnFrame(reader);

                    // Copied out (or the codec is gone): the segment is free for the next frame.
                    Send(MediaWire.Message(MediaMessageKind.FrameDone, id));
                    break;
                case MediaMessageKind.CodecAudio or MediaMessageKind.CodecChunk or MediaMessageKind.CodecError or MediaMessageKind.CodecFlushed:
                    _codecs.GetValueOrDefault(id)?.OnOutput(kind, reader);
                    break;
                // Off the read loop: a handler that reads the devices again waits for an answer only this loop reads.
                case MediaMessageKind.DevicesChanged:
                    if (_devicesChanged is { } changed)
                    {
                        ThreadPool.QueueUserWorkItem(_ => changed());
                    }

                    break;
                case MediaMessageKind.Samples:
                    var (rate, channels, time, length) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble(), reader.ReadInt32());
                    if (_samples.TryGetValue(id, out var sink))
                    {
                        var values = new float[length];
                        reader.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
                        sink.Write(new AudioSamples(rate, channels, values, time));
                    }

                    break;
                case MediaMessageKind.CaptureEnded:
                    _samples.TryRemove(id, out _);
                    _players.GetValueOrDefault(id)?.OnCaptureEnded(reader.ReadString());
                    break;
                case MediaMessageKind.AudioEvent:
                    _outputs.GetValueOrDefault(id)?.OnEvent((AudioOutputEventKind)reader.ReadByte(), reader.ReadNullableString());
                    break;
            }

            reader.Dispose();
        }

        private async Task AnswerReadAsync(int request, RemotePlayer player, long offset, int count)
        {
            var buffer = new byte[Math.Clamp(count, 0, MediaWire.MaxRead)];
            byte[] answer;
            try
            {
                var read = await player.Source!.ReadAsync(offset, buffer, CancellationToken.None).ConfigureAwait(false);
                answer = MediaWire.Message(MediaMessageKind.ReadReply, request, w =>
                {
                    w.Write(player.Source.Length ?? -1);
                    w.Write(true);
                    w.Write(read);
                    w.Write(buffer, 0, read);
                });
            }
            catch (Exception exception) when (exception is IOException or OperationCanceledException or ObjectDisposedException)
            {
                answer = MediaWire.Message(MediaMessageKind.ReadReply, request, w =>
                {
                    w.Write(player.Source!.Length ?? -1);
                    w.Write(false);
                    w.Write(exception.Message);
                });
            }

            Send(answer);
        }

        /// <summary>
        /// A new segment for a player's frames: a memfd passed over the socket on Linux (also for a sandboxed renderer, which
        /// creates no files), a file in the renderer's session folder on Windows.
        /// </summary>
        public MappedSegment? CreateSegment(int player, long capacity) =>
            CreateSegment(capacity, writable: false, path => MediaWire.Message(MediaMessageKind.Segment, player, w => w.Write(path)));

        /// <summary>
        /// A new shared memory segment announced by <paramref name="message"/> (built from the segment file's path, "" for a
        /// descriptor); <paramref name="writable"/> maps it for writing here too (the ring of an audio output, #1509).
        /// </summary>
        public MappedSegment? CreateSegment(long capacity, bool writable, Func<string, byte[]> message)
        {
            try
            {
                lock (_write)
                {
                    if (IsBroken)
                    {
                        return null;
                    }

                    if (_stream is NetworkStream { Socket.AddressFamily: AddressFamily.Unix } network && OperatingSystem.IsLinux())
                    {
                        var descriptor = DescriptorPassing.CreateSharedMemory(capacity);
                        MappedSegment mapped;
                        try
                        {
                            _stream.Write(message(""));
                            _stream.Flush();
                            DescriptorPassing.Send(network.Socket, descriptor);
                            mapped = MappedSegment.FromDescriptor(descriptor, writable);
                        }
                        catch
                        {
                            DescriptorPassing.Close(descriptor);
                            throw;
                        }

                        return mapped;
                    }

                    var path = Path.Combine(_segmentDirectory, $"media-{Environment.ProcessId}-{GetHashCode():x}-{++_segments}");
                    var segment = MappedSegment.Create(path, capacity);
                    try
                    {
                        _stream.Write(message(path));
                        _stream.Flush();
                    }
                    catch
                    {
                        segment.Dispose();
                        throw;
                    }

                    return segment;
                }
            }
            catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or UnauthorizedAccessException)
            {
                MarkBroken();
                return null;
            }
        }

        private void MarkBroken()
        {
            if (Interlocked.Exchange(ref _broken, 1) != 0)
            {
                return;
            }

            foreach (var reply in _replies.Values)
            {
                reply.TrySetResult(null);
            }

            _replies.Clear();
            foreach (var player in _players.Values)
            {
                player.Lost();
            }

            _players.Clear();
            _samples.Clear();
            foreach (var output in _outputs.Values)
            {
                output.Lost();
            }

            _outputs.Clear();
            foreach (var codec in _codecs.Values)
            {
                codec.Lost();
            }

            _codecs.Clear();
        }

        /// <summary>
        /// Opens an audio output in the media process (#1509) on a new ring of <paramref name="frames"/> frames: its shared
        /// memory goes with the request, as a frame segment does. The ring, or null with the media process's reason.
        /// </summary>
        public (AudioRing? Ring, string? Error) OpenAudio(RemoteAudioOutput output, AudioOutputFormat format, int frames)
        {
            _outputs[output.Id] = output;
            var request = NewId();
            var reply = new TaskCompletionSource<BinaryReader?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _replies[request] = reply;
            var segment = IsBroken ? null : CreateSegment(AudioRing.SizeFor(frames, format.Channels), writable: true,
                path => MediaWire.Message(MediaMessageKind.OpenAudioOutput, request, w =>
                {
                    w.Write(output.Id);
                    w.Write(format.SampleRate);
                    w.Write(format.Channels);
                    w.Write(frames);
                    w.Write(path);
                }));
            if (segment is null)
            {
                _replies.TryRemove(request, out _);
                return (null, "The media process ended.");
            }

            using var answer = reply.Task.GetAwaiter().GetResult();
            if (answer is null)
            {
                segment.Dispose();
                return (null, "The media process ended.");
            }

            if (!answer.ReadBoolean())
            {
                segment.Dispose();
                return (null, answer.ReadString());
            }

            return (new AudioRing(segment, frames, format.Channels), null);
        }

        public void RemoveOutput(int id) => _outputs.TryRemove(id, out _);
    }

    /// <summary>The codecs of the media process (#1512), over the client's connection.</summary>
    private sealed class RemoteCodecs(MediaClient client) : IMediaCodecs
    {
        public bool IsSupported(MediaCodecConfig config)
        {
            if (client.Connect() is not { } channel)
            {
                return false;
            }

            using var reply = channel.Call(MediaMessageKind.CodecSupported, w => w.WriteConfig(config));
            return reply is not null && reply.ReadBoolean();
        }

        public IMediaDecoder CreateDecoder(MediaCodecConfig config, IMediaDecoderOutput output) => Create(config, output, null);

        public IMediaEncoder CreateEncoder(MediaCodecConfig config, IMediaEncoderOutput output) => Create(config, null, output);

        // A codec the media process creates; if it cannot, the codec's output hears an error.
        private RemoteCodec Create(MediaCodecConfig config, IMediaDecoderOutput? decoded, IMediaEncoderOutput? encoded)
        {
            var channel = client.Connect() ?? throw new NotSupportedException("The media process cannot be reached.");
            var codec = new RemoteCodec(channel, channel.NewId(), decoded, encoded);
            channel.Add(codec, MediaWire.Message(MediaMessageKind.CreateCodec, codec.Id, w => w.WriteConfig(config)));
            return codec;
        }
    }

    /// <summary>
    /// A decoder or encoder in the media process, by its id. A reset starts a new generation: the outputs the media process
    /// sent before it handled the reset are dropped here.
    /// </summary>
    internal sealed class RemoteCodec(Channel channel, int id, IMediaDecoderOutput? decoded, IMediaEncoderOutput? encoded)
        : IMediaDecoder, IMediaEncoder
    {
        private readonly Lock _lock = new();
        // Taken by Reset and around every output: once Reset returned, no output of before reaches the codec's output.
        private readonly Lock _delivering = new();
        private MappedSegment? _segment;
        private int _generation;
        private int _lost;
        private bool _disposed;

        public int Id => id;

        public void Decode(EncodedMediaChunk chunk) => Send(MediaMessageKind.Decode, w => w.WriteChunk(chunk));

        public void Encode(CodecVideoFrame frame, bool keyFrame) => Send(MediaMessageKind.EncodeFrame, w =>
        {
            w.Write(frame.Width);
            w.Write(frame.Height);
            w.Write(frame.Stride);
            w.Write(frame.Timestamp);
            w.WriteDuration(frame.Duration);
            w.Write(keyFrame);
            w.WriteBytes(frame.Pixels.Span[..(frame.Stride * frame.Height)]);
        });

        public void Encode(CodecAudioData data) => Send(MediaMessageKind.EncodeAudio, w => w.WriteAudio(data));

        public async Task FlushAsync(CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var reply = await channel.CallAsync(MediaMessageKind.FlushCodec, w => w.Write(id), cancellationToken).ConfigureAwait(false)
                ?? throw new IOException("The media process ended.");
            var status = (CodecFlushStatus)reply.ReadByte();
            var message = reply.ReadString();
            switch (status)
            {
                case CodecFlushStatus.Cancelled:
                    throw new OperationCanceledException(cancellationToken);
                case CodecFlushStatus.Failed:
                    throw new IOException(message);
            }
        }

        public void Reset()
        {
            lock (_delivering)
            {
                _generation++;
            }

            Send(MediaMessageKind.ResetCodec);
        }

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _segment?.Dispose();
                _segment = null;
            }

            channel.RemoveCodec(id);
            Send(MediaMessageKind.DisposeCodec);
        }

        private void Send(MediaMessageKind kind, Action<BinaryWriter>? payload = null) => channel.Send(MediaWire.Message(kind, id, payload));

        // Under _delivering.
        private bool Current(int generation) => generation == _generation;

        // A decoded frame in the codec's segment: copied out, since the segment takes the next frame after FrameDone.
        internal void OnFrame(BinaryReader reader)
        {
            var generation = reader.ReadInt32();
            var (width, height, stride, timestamp, duration) =
                (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt64(), reader.ReadDuration());
            var size = (long)stride * height;
            byte[] pixels;
            lock (_lock)
            {
                if (_disposed || _segment is not { } segment || size > segment.Capacity || size < 0)
                {
                    return;
                }

                pixels = segment.Bytes(size).ToArray();
            }

            lock (_delivering)
            {
                if (Current(generation))
                {
                    decoded?.Frame(new CodecVideoFrame(width, height, stride, pixels, timestamp, duration));
                }
            }
        }

        internal void OnOutput(MediaMessageKind kind, BinaryReader reader)
        {
            lock (_delivering)
            {
                if (Current(reader.ReadInt32()))
                {
                    Deliver(kind, reader);
                }
            }
        }

        private void Deliver(MediaMessageKind kind, BinaryReader reader)
        {
            switch (kind)
            {
                case MediaMessageKind.CodecAudio:
                    decoded?.Audio(reader.ReadAudio());
                    break;
                case MediaMessageKind.CodecChunk:
                    var chunk = reader.ReadChunk();
                    encoded?.Chunk(chunk, reader.ReadBytes(reader.ReadInt32()));
                    break;
                case MediaMessageKind.CodecError:
                    Error(reader.ReadString());
                    break;
                case MediaMessageKind.CodecFlushed:
                    decoded?.Flushed();
                    encoded?.Flushed();
                    break;
            }
        }

        internal void NewSegment(Channel owner, long capacity)
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                var segment = owner.CreateSegment(id, capacity);
                if (segment is null)
                {
                    // No segment, so no frame can come: the codec fails instead of waiting (making it broke the connection,
                    // which also ends the media process's wait).
                    Fail("The decoder's frames cannot come back from the media process.");
                    return;
                }

                _segment?.Dispose();
                _segment = segment;
            }
        }

        /// <summary>The media process ended: the codec fails (an EncodingError for the page).</summary>
        internal void Lost() => Fail("The media process ended.");

        private void Fail(string message)
        {
            if (Interlocked.Exchange(ref _lost, 1) == 0)
            {
                Error(message);
            }
        }

        private void Error(string message)
        {
            decoded?.Error(message);
            encoded?.Error(message);
        }
    }

    /// <summary>
    /// A player in the media process, by its id; its properties are the media process's last report (with every event and
    /// frame), the rate, volume and mute what was set last.
    /// </summary>
    internal sealed class RemotePlayer(Channel? channel, int id, IVideoFrameSink frames, IMediaByteSource? source) : IMediaSegmentPlayer
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<IMediaTrackBuffer, int> _tracks = [];
        private MediaSnapshot _snapshot = MediaSnapshot.Opening;
        private MappedSegment? _segment;
        private byte[] _pixels = [];
        private double _rate = 1;
        private double _volume = 1;
        private bool _muted;
        private int _lost;
        private bool _disposed;

        public int Id => id;

        public IMediaByteSource? Source => source;

        public event EventHandler<MediaPlayerEvent>? EventRaised;

        public double Rate
        {
            get => _rate;
            set
            {
                _rate = value;
                Send(MediaMessageKind.SetRate, w => w.Write(value));
            }
        }

        public double Volume
        {
            get => _volume;
            set
            {
                _volume = value;
                Send(MediaMessageKind.SetVolume, w => w.Write(value));
            }
        }

        public bool Muted
        {
            get => _muted;
            set
            {
                _muted = value;
                Send(MediaMessageKind.SetMuted, w => w.Write(value));
            }
        }

        public void SetAudioSink(IAudioSampleSink? samples)
        {
            channel?.SetSamples(id, samples);
            Send(MediaMessageKind.SetAudioSink, w => w.Write(samples is not null));
        }

        public MediaPlayerState State => Volatile.Read(ref _snapshot).State;

        public double Duration => Volatile.Read(ref _snapshot).Duration;

        public double CurrentTime => Volatile.Read(ref _snapshot).CurrentTime;

        public IReadOnlyList<MediaTimeRange> Buffered => Volatile.Read(ref _snapshot).Buffered;

        public MediaSize VideoSize => Volatile.Read(ref _snapshot).VideoSize;

        public void Load()
        {
            if (channel is null || channel.IsBroken)
            {
                Lost();
                return;
            }

            Send(MediaMessageKind.Load);
        }

        public void Play() => Send(MediaMessageKind.Play);

        public void Pause() => Send(MediaMessageKind.Pause);

        public void Seek(double seconds) => Send(MediaMessageKind.Seek, w => w.Write(seconds));

        public IMediaTrackBuffer AddTrack(string mimeType)
        {
            var track = new RemoteTrack(this, channel?.NewId() ?? 0, mimeType);
            using var reply = channel?.Call(MediaMessageKind.AddTrack, w =>
            {
                w.Write(id);
                w.Write(track.Id);
                w.Write(mimeType);
            });
            if (reply is not null && !reply.ReadBoolean())
            {
                throw new NotSupportedException($"The media process takes no segments of \"{mimeType}\".");
            }

            lock (_lock)
            {
                _tracks[track] = track.Id;
            }

            return track;
        }

        public void RemoveTrack(IMediaTrackBuffer track)
        {
            lock (_lock)
            {
                if (!_tracks.Remove(track, out var trackId))
                {
                    return;
                }

                channel?.Send(MediaWire.Message(MediaMessageKind.RemoveTrack, trackId, w => w.Write(id)));
            }
        }

        public void SetDuration(double seconds) => CallWithSnapshot(MediaMessageKind.SetDuration, w =>
        {
            w.Write(id);
            w.Write(seconds);
        });

        public void EndOfStream() => CallWithSnapshot(MediaMessageKind.EndOfStream, w => w.Write(id));

        // A call whose answer is the player's properties after it (the new duration, which the page reads at once).
        private void CallWithSnapshot(MediaMessageKind kind, Action<BinaryWriter> payload)
        {
            using var reply = channel?.Call(kind, payload);
            if (reply is not null)
            {
                Update(reply.ReadSnapshot());
            }
        }

        internal void Update(MediaSnapshot snapshot) => Volatile.Write(ref _snapshot, snapshot);

        public void Dispose()
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _segment?.Dispose();
                _segment = null;
            }

            channel?.Remove(id);
            Send(MediaMessageKind.DisposePlayer);
        }

        internal Channel? Channel => channel;

        private void Send(MediaMessageKind kind, Action<BinaryWriter>? payload = null) => channel?.Send(MediaWire.Message(kind, id, payload));

        internal void OnEvent(BinaryReader reader)
        {
            var kind = (MediaPlayerEventKind)reader.ReadByte();
            var errorKind = (MediaErrorKind)reader.ReadByte();
            var message = reader.ReadNullableString();
            var plugin = reader.ReadBoolean() ? new MediaMissingPlugin(reader.ReadString(), reader.ReadString()) : null;
            Volatile.Write(ref _snapshot, reader.ReadSnapshot());
            EventRaised?.Invoke(this, new MediaPlayerEvent(kind) { ErrorKind = errorKind, Message = message, MissingPlugin = plugin });
        }

        internal void OnFrame(BinaryReader reader)
        {
            var (width, height, stride, time) = (reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadDouble());
            if (reader.BaseStream.Position < reader.BaseStream.Length)
            {
                Volatile.Write(ref _snapshot, reader.ReadSnapshot());
            }

            var size = stride * height;
            lock (_lock)
            {
                if (_disposed || _segment is not { } segment || size > segment.Capacity || size < 0)
                {
                    return;
                }

                if (_pixels.Length != size)
                {
                    _pixels = new byte[size];
                }

                segment.Bytes(size).CopyTo(_pixels);
            }

            // The sink copies what it keeps; the next frame comes only after FrameDone, so the buffer is not overwritten meanwhile.
            frames.Present(new VideoFrame(width, height, stride, _pixels, time));
        }

        internal void OnSurface(BinaryReader reader) =>
            frames.PresentSurface(new MediaSurfaceHandle((nint)reader.ReadInt64(), new MediaSize(reader.ReadInt32(), reader.ReadInt32())));

        internal void NewSegment(Channel owner, long capacity)
        {
            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }

                var segment = owner.CreateSegment(id, capacity);
                if (segment is null)
                {
                    return;
                }

                _segment?.Dispose();
                _segment = segment;
            }
        }

        /// <summary>The capture stream behind this player ended by itself in the media process (#1505).</summary>
        internal void OnCaptureEnded(string message)
        {
            if (Interlocked.Exchange(ref _lost, 1) != 0)
            {
                return;
            }

            EventRaised?.Invoke(this, new MediaPlayerEvent(MediaPlayerEventKind.Error) { ErrorKind = MediaErrorKind.Decode, Message = message });
        }

        /// <summary>The media process ended: the player fails, as a media element whose media process crashed.</summary>
        internal void Lost()
        {
            if (Interlocked.Exchange(ref _lost, 1) != 0)
            {
                return;
            }

            var last = Volatile.Read(ref _snapshot);
            Volatile.Write(ref _snapshot, last with { State = MediaPlayerState.Failed });
            EventRaised?.Invoke(this, new MediaPlayerEvent(MediaPlayerEventKind.Error)
            {
                ErrorKind = MediaErrorKind.Decode,
                Message = "The media process ended.",
            });
        }
    }

    /// <summary>
    /// A camera or microphone opened in the media process (#1505), on a player of the same id for its frames and its end: the
    /// end it reports, or the media process's, raises <see cref="Ended"/> once, on the thread pool (a handler may open another
    /// device, which waits for an answer of the read loop that reported the end); <see cref="Stop"/> stops it there. The
    /// frames and the PCM reach the caller's sinks through this stream, under its lock, so nothing comes after Stop returns.
    /// </summary>
    private sealed class RemoteCaptureStream(string deviceId, IVideoFrameSink? frames, IAudioSampleSink? samples) : ICaptureStream, IVideoFrameSink, IAudioSampleSink
    {
        private readonly Lock _lock = new();
        private RemotePlayer? _transport;
        private EventHandler<CaptureEndedEventArgs>? _ended;
        private CaptureEndedEventArgs? _endedWith;
        private bool _stopped;

        public string DeviceId => deviceId;

        /// <summary>The player of the stream's id, which brings its frames and its end.</summary>
        public void Attach(RemotePlayer transport)
        {
            _transport = transport;
            transport.EventRaised += (_, e) =>
            {
                if (e.Kind != MediaPlayerEventKind.Error)
                {
                    return;
                }

                EventHandler<CaptureEndedEventArgs>? handlers;
                var ended = new CaptureEndedEventArgs(e.Message ?? "The capture stream ended.");
                lock (_lock)
                {
                    if (_stopped || _endedWith is not null)
                    {
                        return;
                    }

                    _endedWith = ended;
                    handlers = _ended;
                    _ended = null;
                }

                if (handlers is not null)
                {
                    ThreadPool.QueueUserWorkItem(_ => handlers(this, ended));
                }
            };
        }

        /// <summary>A handler added after the stream ended hears it at once.</summary>
        public event EventHandler<CaptureEndedEventArgs>? Ended
        {
            add
            {
                CaptureEndedEventArgs? already;
                lock (_lock)
                {
                    already = _endedWith;
                    if (already is null)
                    {
                        _ended += value;
                    }
                }

                if (already is not null)
                {
                    value?.Invoke(this, already);
                }
            }
            remove
            {
                lock (_lock)
                {
                    _ended -= value;
                }
            }
        }

        public void Present(VideoFrame frame)
        {
            lock (_lock)
            {
                if (!_stopped && _endedWith is null)
                {
                    frames?.Present(frame);
                }
            }
        }

        public void PresentSurface(MediaSurfaceHandle surface)
        {
            lock (_lock)
            {
                if (!_stopped && _endedWith is null)
                {
                    frames?.PresentSurface(surface);
                }
            }
        }

        public void Write(AudioSamples block)
        {
            lock (_lock)
            {
                if (!_stopped && _endedWith is null)
                {
                    samples?.Write(block);
                }
            }
        }

        /// <summary>Waits for a frame or block being delivered right now; then nothing more is delivered.</summary>
        public void Stop()
        {
            lock (_lock)
            {
                if (_stopped)
                {
                    return;
                }

                _stopped = true;
                _ended = null;
            }

            if (_transport is { } transport)
            {
                transport.Channel?.Unregister(transport.Id);
                transport.Dispose();
            }
        }

        public void Dispose() => Stop();
    }

    /// <summary>A track buffer in the media process, by its id; its buffered ranges are those of its last append or remove.</summary>
    private sealed class RemoteTrack(RemotePlayer player, int id, string mimeType) : IMediaTrackBuffer
    {
        private double _timestampOffset;
        private IReadOnlyList<MediaTimeRange> _buffered = [];

        public int Id => id;

        public string MimeType => mimeType;

        public double TimestampOffset
        {
            get => _timestampOffset;
            set
            {
                _timestampOffset = value;
                player.Channel?.Send(MediaWire.Message(MediaMessageKind.SetTimestampOffset, id, w => w.Write(value)));
            }
        }

        public IReadOnlyList<MediaTimeRange> Buffered => Volatile.Read(ref _buffered);

        public Task AppendAsync(ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken) =>
            RunAsync(MediaMessageKind.Append, w =>
            {
                w.Write(id);
                w.Write(bytes.Length);
                w.Write(bytes.Span);
            }, cancellationToken);

        public Task RemoveAsync(double start, double end, CancellationToken cancellationToken) =>
            RunAsync(MediaMessageKind.Remove, w =>
            {
                w.Write(id);
                w.Write(start);
                w.Write(end);
            }, cancellationToken);

        public void ResetParser() => player.Channel?.Send(MediaWire.Message(MediaMessageKind.ResetParser, id));

        private async Task RunAsync(MediaMessageKind kind, Action<BinaryWriter> payload, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (player.Channel is not { } channel)
            {
                throw new IOException("The media process ended.");
            }

            using var reply = await channel.CallAsync(kind, payload, cancellationToken).ConfigureAwait(false)
                ?? throw new IOException("The media process ended.");
            var status = (MediaTrackStatus)reply.ReadByte();
            var message = reply.ReadString();
            Volatile.Write(ref _buffered, reply.ReadRanges());
            player.Update(reply.ReadSnapshot());
            switch (status)
            {
                case MediaTrackStatus.InvalidData:
                    throw new InvalidDataException(message);
                case MediaTrackStatus.Cancelled:
                    throw new OperationCanceledException(cancellationToken);
                case MediaTrackStatus.Failed:
                    throw new IOException(message);
            }
        }
    }

    /// <summary>
    /// An audio output in the media process (#1509), by its id: <see cref="Write"/> copies into the ring and moves its counter,
    /// the clock and the latency are read from the ring's header, which the media process keeps. When the media process ended
    /// or the device failed, the output fails with one Error event, every write returns 0 at once and the clock stays where it
    /// was; Stop and Dispose still free the output in the media process.
    /// </summary>
    internal sealed class RemoteAudioOutput(Func<Channel?> connect) : IAudioOutput
    {
        /// <summary>The ring holds this much sound, in seconds.</summary>
        public const double RingSeconds = 0.1;

        private static int _nextId;

        private readonly Lock _lock = new();
        private Channel? _channel;
        private AudioRing? _ring;
        private AudioOutputFormat _format;
        private AudioOutputState _state;
        private long _lastPlayed;
        private bool _disposed;

        public int Id { get; } = Interlocked.Increment(ref _nextId);

        public event EventHandler<AudioOutputEvent>? EventRaised;

        public AudioOutputState State
        {
            get
            {
                lock (_lock)
                {
                    return _state;
                }
            }
        }

        public long PlayedFrames
        {
            get
            {
                lock (_lock)
                {
                    return _ring?.Played ?? _lastPlayed;
                }
            }
        }

        public int WritableFrames
        {
            get
            {
                lock (_lock)
                {
                    return Writable();
                }
            }
        }

        public double Latency
        {
            get
            {
                lock (_lock)
                {
                    return _ring is { } ring ? (double)(ring.Written - ring.Taken) / _format.SampleRate + ring.Latency : 0;
                }
            }
        }

        public void Open(AudioOutputFormat format)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(format.SampleRate, 1);
            ArgumentOutOfRangeException.ThrowIfLessThan(format.Channels, 1);
            Stop();
            var channel = connect();
            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                (_format, _channel, _state, _lastPlayed) = (format, channel, AudioOutputState.Closed, 0);
            }

            // Not under the lock: an Error event may come before the answer, and the read loop that brings it takes the lock.
            var (ring, error) = channel is null ? (null, "The media process cannot be reached.")
                : channel.OpenAudio(this, format, Math.Max(128, (int)(format.SampleRate * RingSeconds)));
            lock (_lock)
            {
                if (_state == AudioOutputState.Failed)
                {
                    // Failed while it opened (its Error event came already); Stop or Dispose frees it in the media process.
                    ring?.Segment.Dispose();
                    return;
                }

                if (ring is null)
                {
                    channel?.RemoveOutput(Id);
                    _channel = null;
                }

                _ring = ring;
                _state = ring is null ? AudioOutputState.Failed : AudioOutputState.Playing;
            }

            if (error is not null)
            {
                EventRaised?.Invoke(this, new AudioOutputEvent(AudioOutputEventKind.Error) { Message = error });
            }
        }

        public int Write(ReadOnlySpan<float> samples)
        {
            lock (_lock)
            {
                if (_ring is not { } ring)
                {
                    return 0;
                }

                var frames = Math.Min(samples.Length / _format.Channels, Writable());
                var position = ring.Written;
                var copied = 0;
                while (copied < frames)
                {
                    var target = ring.Samples(position + copied, frames - copied);
                    samples.Slice(copied * _format.Channels, target.Length).CopyTo(target);
                    copied += target.Length / _format.Channels;
                }

                ring.Written = position + frames;
                return frames;
            }
        }

        public void Stop()
        {
            lock (_lock)
            {
                Close(MediaMessageKind.StopAudio);
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                Close(MediaMessageKind.DisposeAudio);
                _disposed = true;
            }
        }

        /// <summary>An event of the output in the media process; after a failure or Dispose nothing more is reported.</summary>
        internal void OnEvent(AudioOutputEventKind kind, string? message)
        {
            lock (_lock)
            {
                if (_disposed || _state == AudioOutputState.Failed)
                {
                    return;
                }

                if (kind == AudioOutputEventKind.Error)
                {
                    DropRing(AudioOutputState.Failed);
                }
            }

            EventRaised?.Invoke(this, new AudioOutputEvent(kind) { Message = message });
        }

        /// <summary>The media process ended: the output fails, and nothing waits for it.</summary>
        internal void Lost() => OnEvent(AudioOutputEventKind.Error, "The media process ended.");

        private int Writable() => _ring is { } ring ? (int)Math.Max(0, ring.Frames - (ring.Written - ring.Taken)) : 0;

        // Frees the output in the media process (also a failed one, whose device and ring it still keeps) and here.
        private void Close(MediaMessageKind kind)
        {
            if (_channel is { } channel)
            {
                channel.RemoveOutput(Id);
                channel.Send(MediaWire.Message(kind, Id));
                _channel = null;
            }

            DropRing(_state == AudioOutputState.Playing ? AudioOutputState.Closed : _state);
        }

        // The clock keeps its last value, so it never goes back after a failure or a stop.
        private void DropRing(AudioOutputState state)
        {
            if (_ring is { } ring)
            {
                _lastPlayed = ring.Played;
                ring.Segment.Dispose();
                _ring = null;
            }

            _state = state;
        }
    }
}
