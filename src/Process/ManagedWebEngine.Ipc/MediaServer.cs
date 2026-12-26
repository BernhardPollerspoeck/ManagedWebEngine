using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Threading.Channels;
using ManagedWebEngine.Media;
using ManagedWebEngine.Sandbox.Linux;

namespace ManagedWebEngine.Ipc;

/// <summary>
/// The media process's side (#1486): serves the renderers' connections on an endpoint, each with its own players and track
/// buffers (by the ids the renderer gave them), on <paramref name="backend"/> (null: no media backend on this system, every
/// type is answered "" and every player fails). The players read their bytes from the renderer, their frames go to the
/// renderer through shared memory, and their sound goes from this process straight to the audio device.
/// </summary>
public static class MediaServer
{
    /// <summary>Listens on <paramref name="endpoint"/> and serves every connection until <paramref name="cancellationToken"/> is cancelled.</summary>
    public static Task ServeAsync(IMediaBackend? backend, string endpoint, Action listening, CancellationToken cancellationToken,
        string? allowedIdentity = null)
    {
        return IpcTransport.AcceptManyAsync(endpoint, listening, stream => _ = Task.Run(() => ServeConnectionAsync(backend, stream, cancellationToken)),
            cancellationToken, allowedIdentity).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>
    /// Serves one renderer's connection until it closes; its players are disposed then. The read loop answers what the
    /// backend's calls wait for itself (the bytes the renderer read, a freed frame, a new segment, a cancel); every call into
    /// the backend runs in order on a worker of its own, so a call that reads the resource (GStreamer's Load reads its first
    /// bytes in the call) never waits for the read loop it blocks.
    /// </summary>
    public static async Task ServeConnectionAsync(IMediaBackend? backend, Stream stream, CancellationToken cancellationToken)
    {
        var connection = new Connection(backend, stream);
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

    private sealed class Connection(IMediaBackend? backend, Stream stream) : IDisposable
    {
        private readonly Lock _write = new();
        private readonly ConcurrentDictionary<int, ServedPlayer> _players = new();
        private readonly ConcurrentDictionary<int, (IMediaTrackBuffer Track, ServedPlayer Owner)> _tracks = new();
        private readonly ConcurrentDictionary<int, ServedCodec> _codecs = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<(long? Length, byte[]? Bytes, string? Error)>> _reads = new();
        private readonly ConcurrentDictionary<int, CancellationTokenSource> _operations = new();
        private int _nextRead;
        private volatile bool _closed;

        /// <summary>
        /// The messages a backend's call may wait for, handled on the read loop: true when <paramref name="kind"/> is one. A
        /// segment's descriptor follows its message on the socket, so it is taken off right here.
        /// </summary>
        public bool HandleAtOnce(MediaMessageKind kind, int id, BinaryReader reader)
        {
            switch (kind)
            {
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
                    var segment = OpenSegment(stream, reader.ReadString());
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
                    var support = backend?.CanPlayType(type) ?? MediaSupport.No;
                    Send(MediaMessageKind.Reply, id, w => w.Write((byte)support));
                    break;
                case MediaMessageKind.CanPlaySegments:
                    var segmentType = reader.ReadString();
                    var segmentSupport = backend?.CanPlaySegments(segmentType) ?? MediaSupport.No;
                    Send(MediaMessageKind.Reply, id, w => w.Write((byte)segmentSupport));
                    break;
                case MediaMessageKind.CreatePlayer:
                    var mimeType = reader.ReadNullableString();
                    var length = reader.ReadInt64();
                    var served = new ServedPlayer(this, id);
                    var source = new RemoteByteSource(this, id, mimeType, length);
                    served.Attach(backend?.CreatePlayer(source, served));
                    _players[id] = served;
                    break;
                case MediaMessageKind.CreateSegmentPlayer:
                    var segments = new ServedPlayer(this, id);
                    segments.Attach(backend?.CreateSegmentPlayer(segments));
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
                case MediaMessageKind.DisposePlayer:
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
                case MediaMessageKind.CodecSupported:
                    var asked = reader.ReadConfig();
                    var supported = backend?.Codecs?.IsSupported(asked) ?? false;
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
                    var audio = reader.ReadAudio();
                    _codecs.GetValueOrDefault(id)?.Call(codec => codec.Encoder?.Encode(audio));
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
                default:
                    throw new InvalidDataException($"Unknown media message {kind}.");
            }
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

        // A codec of the renderer's (#1512); one that cannot be made reports an error to it.
        private void CreateCodec(int id, MediaCodecConfig config)
        {
            var served = new ServedCodec(this, id);
            if (!_codecs.TryAdd(id, served))
            {
                // An id in use (a broken renderer): refused, so the codec behind it is not lost without being freed.
                throw new InvalidDataException($"The codec id {id} is in use.");
            }

            if (backend?.Codecs is not { } codecs)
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
                    stream.Write(message);
                    stream.Flush();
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
        private void Send(byte[] message)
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
}
