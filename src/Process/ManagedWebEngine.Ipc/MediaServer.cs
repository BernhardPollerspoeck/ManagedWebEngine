using System.Collections.Concurrent;
using System.Net.Sockets;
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
        var connections = new List<Task>();
        return IpcTransport.AcceptManyAsync(endpoint, listening, stream =>
        {
            lock (connections)
            {
                connections.RemoveAll(t => t.IsCompleted);
                connections.Add(Task.Run(() => ServeConnectionAsync(backend, stream, cancellationToken)));
            }
        }, cancellationToken, allowedIdentity).ContinueWith(_ => { }, TaskScheduler.Default);
    }

    /// <summary>Serves one renderer's connection until it closes; its players are disposed then.</summary>
    public static async Task ServeConnectionAsync(IMediaBackend? backend, Stream stream, CancellationToken cancellationToken)
    {
        var connection = new Connection(backend, stream);
        try
        {
            await using (stream)
            {
                while (await MediaWire.ReadAsync(stream, cancellationToken).ConfigureAwait(false) is { } message)
                {
                    using var payload = message.Payload;
                    connection.Handle(message.Kind, message.Id, payload);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or SocketException or ObjectDisposedException or OperationCanceledException
            or InvalidDataException or EndOfStreamException or KeyNotFoundException)
        {
            // The renderer is gone, or it sent nonsense: its connection ends.
        }
        finally
        {
            connection.Dispose();
        }
    }

    private sealed class Connection(IMediaBackend? backend, Stream stream) : IDisposable
    {
        private readonly Lock _write = new();
        private readonly ConcurrentDictionary<int, ServedPlayer> _players = new();
        private readonly ConcurrentDictionary<int, (IMediaTrackBuffer Track, ServedPlayer Owner)> _tracks = new();
        private readonly ConcurrentDictionary<int, TaskCompletionSource<(long? Length, byte[]? Bytes, string? Error)>> _reads = new();
        private readonly ConcurrentDictionary<int, CancellationTokenSource> _operations = new();
        private int _nextRead;
        private volatile bool _closed;

        public void Handle(MediaMessageKind kind, int id, BinaryReader reader)
        {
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
                    var timed = _players.GetValueOrDefault(reader.ReadInt32()) ?? new ServedPlayer(this, 0);
                    (timed.Player as IMediaSegmentPlayer)?.SetDuration(reader.ReadDouble());
                    Send(MediaMessageKind.Reply, id, timed.WriteSnapshot);
                    break;
                case MediaMessageKind.EndOfStream:
                    var ended = _players.GetValueOrDefault(reader.ReadInt32()) ?? new ServedPlayer(this, 0);
                    (ended.Player as IMediaSegmentPlayer)?.EndOfStream();
                    Send(MediaMessageKind.Reply, id, ended.WriteSnapshot);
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
                case MediaMessageKind.Cancel:
                    if (_operations.TryGetValue(id, out var operation))
                    {
                        operation.Cancel();
                    }

                    break;
                case MediaMessageKind.ResetParser:
                    _tracks[id].Track.ResetParser();
                    break;
                case MediaMessageKind.SetTimestampOffset:
                    _tracks[id].Track.TimestampOffset = reader.ReadDouble();
                    break;
                case MediaMessageKind.ReadReply:
                    var known = reader.ReadInt64();
                    var answer = reader.ReadBoolean() ? (known < 0 ? (long?)null : known, reader.ReadBytes(reader.ReadInt32()), (string?)null)
                        : (known < 0 ? null : known, null, reader.ReadString());
                    if (_reads.TryRemove(id, out var read))
                    {
                        read.TrySetResult(answer);
                    }

                    break;
                case MediaMessageKind.Segment:
                    if (_players.TryGetValue(id, out var framed))
                    {
                        framed.NewSegment(stream, reader);
                    }
                    else
                    {
                        // A player disposed meanwhile: its descriptor is taken off the socket all the same, and closed.
                        using var gone = new ServedPlayer(this, id);
                        gone.NewSegment(stream, reader);
                    }

                    break;
                case MediaMessageKind.FrameDone:
                    if (_players.TryGetValue(id, out var shown))
                    {
                        shown.FrameDone();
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

        // An append or a remove, answered with its outcome, the track's buffered ranges and the player's properties once it finished.
        private void Run(int request, IMediaTrackBuffer track, ServedPlayer owner, Func<CancellationToken, Task> operation)
        {
            var cancellation = new CancellationTokenSource();
            _operations[request] = cancellation;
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

        public void Dispose()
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

            foreach (var player in _players.Values)
            {
                player.Dispose();
            }

            _players.Clear();
            _tracks.Clear();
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
        private bool _busy;
        private VideoFrame? _waiting;
        private readonly List<byte[]> _held = [];
        private bool _disposed;

        public IMediaPlayer? Player { get; private set; }

        public void WriteSnapshot(BinaryWriter writer)
        {
            if (Player is { } player)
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

                if (!_busy && _segment is { } segment && segment.Capacity >= size)
                {
                    Write(frame, segment, size);
                    return;
                }

                // Kept until the renderer copied the last frame out or gave a segment large enough.
                _waiting = frame with { Pixels = frame.Pixels[..(int)size].ToArray() };
                if ((_segment?.Capacity ?? 0) < size && _asked < size)
                {
                    _asked = size;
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

        public void NewSegment(Stream stream, BinaryReader reader)
        {
            MappedSegment segment;
            var path = reader.ReadString();
            if (path.Length > 0)
            {
                segment = MappedSegment.Open(path, writable: true);
            }
            else
            {
                var socket = (stream as NetworkStream)?.Socket ?? throw new InvalidDataException("A shared memory descriptor needs a Unix domain socket.");
                var (descriptor, _) = DescriptorPassing.Receive(socket);
                if (descriptor < 0)
                {
                    throw new InvalidDataException("No shared memory descriptor.");
                }

                segment = MappedSegment.FromDescriptor(descriptor, writable: true);
            }

            lock (_lock)
            {
                if (_disposed)
                {
                    segment.Dispose();
                    return;
                }

                _segment?.Dispose();
                _segment = segment;
                // The renderer copies a frame out before it handles the next message: none is in the new segment yet.
                _busy = false;
                WriteWaiting();
            }
        }

        // Under the lock.
        private void WriteWaiting()
        {
            if (_waiting is { } waiting && _segment is { } segment && (long)waiting.Stride * waiting.Height <= segment.Capacity)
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
