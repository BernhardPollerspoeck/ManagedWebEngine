using System.Collections.Concurrent;
using System.Net.Sockets;
using ManagedWebEngine.Media;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The renderer's media backend when media plays in the engine's media process (#1486): the media contract as proxies over a
/// connection to it, which <paramref name="connect"/> opens (through the host's broker) on the first use. The bytes still come
/// from the engine's byte sources, read here when the media process asks; the frames come back through shared memory. When
/// the media process ended (a crash, or someone killed it), every player of the broken connection reports an error, as
/// Chrome's media elements do when their media process is gone (MEDIA_ERR_DECODE); the next player connects again, which
/// starts the media process again. The codecs of WebCodecs (#1512) are proxies over the same connection: a decoder's video
/// frames come back through a shared memory segment of their own, chunks, audio and the frames an encoder takes travel inline.
/// </summary>
public sealed class MediaClient : IMediaBackend, IDisposable
{
    private readonly Func<Stream> _connect;
    private readonly string _segmentDirectory;
    private readonly Lock _lock = new();
    private Channel? _channel;
    private bool _disposed;

    public MediaClient(Func<Stream> connect, string segmentDirectory)
    {
        _connect = connect;
        _segmentDirectory = segmentDirectory;
        Codecs = new RemoteCodecs(this);
    }

    /// <summary>The media process's codecs (#1512); none is supported while it cannot be reached.</summary>
    public IMediaCodecs? Codecs { get; }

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
                _channel = new Channel(_connect(), _segmentDirectory);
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
        private readonly ConcurrentDictionary<int, TaskCompletionSource<BinaryReader?>> _replies = new();
        private readonly Task _reading;
        private int _nextId;
        private int _segments;
        private int _broken;

        public Channel(Stream stream, string segmentDirectory)
        {
            _stream = stream;
            _segmentDirectory = segmentDirectory;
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

        public void Remove(int id) => _players.TryRemove(id, out _);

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

        /// <summary>Sends a request and waits for its answer; null when the connection broke.</summary>
        public BinaryReader? Call(MediaMessageKind kind, Action<BinaryWriter> payload) =>
            CallAsync(kind, payload, CancellationToken.None).AsTask().GetAwaiter().GetResult();

        public async ValueTask<BinaryReader?> CallAsync(MediaMessageKind kind, Action<BinaryWriter> payload, CancellationToken cancellationToken)
        {
            var id = NewId();
            var reply = new TaskCompletionSource<BinaryReader?>(TaskCreationOptions.RunContinuationsAsynchronously);
            _replies[id] = reply;
            if (IsBroken)
            {
                _replies.TryRemove(id, out _);
                return null;
            }

            Send(MediaWire.Message(kind, id, payload));
            await using var registration = cancellationToken.Register(() => Send(MediaWire.Message(MediaMessageKind.Cancel, id)));
            return await reply.Task.ConfigureAwait(false);
        }

        public void Send(byte[] message)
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
        public MappedSegment? CreateSegment(int player, long capacity)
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
                            _stream.Write(MediaWire.Message(MediaMessageKind.Segment, player, w => w.Write("")));
                            _stream.Flush();
                            DescriptorPassing.Send(network.Socket, descriptor);
                            mapped = MappedSegment.FromDescriptor(descriptor, writable: false);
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
                        _stream.Write(MediaWire.Message(MediaMessageKind.Segment, player, w => w.Write(path)));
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
            foreach (var codec in _codecs.Values)
            {
                codec.Lost();
            }

            _codecs.Clear();
        }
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
}
