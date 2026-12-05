using ManagedWebEngine.Dom;
using ManagedWebEngine.Media;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>The media part of the script host (#1202): HTMLMediaElement's state and methods on the page's media elements.</summary>
internal sealed partial class ScriptRunner
{
    ScriptMediaState? IScriptHost.GetMediaState(Element media)
    {
        if (Media(media) is not { } state)
        {
            return null;
        }

        var size = state.VideoSize;
        return new ScriptMediaState(state.NetworkState, state.ReadyState, state.Paused, state.Ended, state.Seeking, state.CurrentSrc,
            state.CurrentTime, state.Duration, state.PlaybackRate, state.DefaultPlaybackRate, state.Volume, state.Muted,
            state.ErrorCode ?? 0, state.ErrorMessage, size.Width, size.Height, [.. state.Buffered.SelectMany(r => (double[])[r.Start, r.End])]);
    }

    void IScriptHost.MediaCommand(Element media, ScriptMediaCommand command, double value)
    {
        if (Media(media) is not { } state)
        {
            return;
        }

        switch (command)
        {
            case ScriptMediaCommand.Load:
                state.Load();
                break;
            case ScriptMediaCommand.Play:
                state.Play();
                break;
            case ScriptMediaCommand.Pause:
                state.Pause();
                break;
            case ScriptMediaCommand.Seek:
                state.SeekTo(value);
                break;
            case ScriptMediaCommand.Volume:
                state.SetVolume(value);
                break;
            case ScriptMediaCommand.Muted:
                state.SetMuted(value != 0);
                break;
            case ScriptMediaCommand.PlaybackRate:
                state.SetPlaybackRate(value);
                break;
            case ScriptMediaCommand.DefaultPlaybackRate:
                state.SetDefaultPlaybackRate(value);
                break;
        }
    }

    string IScriptHost.CanPlayMediaType(string type) => _context?.Page.Media.CanPlayType(type) ?? string.Empty;

    bool IScriptHost.IsMediaSourceTypeSupported(string type) =>
        _context?.Page.Media.Backend is { } backend && backend.CanPlaySegments(type) != MediaSupport.No;

    IScriptMediaSource? IScriptHost.CreateMediaSource(ScriptCallback onEvent) =>
        _context is null || _worker is not null ? null : new ScriptMediaSource(this, onEvent);

    string IScriptHost.CreateObjectUrl(IScriptMediaSource source)
    {
        if (_context is null || source is not ScriptMediaSource mediaSource)
        {
            throw new NotSupportedException("Object URLs are not available.");
        }

        var origin = _document.Url.Origin;
        var url = $"blob:{(origin.IsOpaque ? "null" : origin.Serialize())}/{Guid.NewGuid()}";
        _context.Page.Media.ObjectUrls[url] = mediaSource;
        return url;
    }

    void IScriptHost.RevokeObjectUrl(string url)
    {
        _context?.Page.Media.ObjectUrls.Remove(url);
        _blobUrls?.Revoke(url);
    }

    /// <summary>
    /// The blob URL store of the runner's page (#1272). A dedicated worker has its own entries there, owned by its runner and
    /// gone when it ends; a service worker has none.
    /// </summary>
    private BlobUrls? _blobUrls => _context?.Page.BlobUrls ?? _workerBlobUrls;

    private BlobUrls? _workerBlobUrls;

    string IScriptHost.CreateBlobUrl(byte[] bytes, string type)
    {
        if (_blobUrls is not { } store)
        {
            throw new NotSupportedException("Object URLs are not available.");
        }

        return store.Add(_document.Url.Origin, bytes, type, this);
    }

    private MediaElement? Media(Element element) =>
        _context is { } context && element.IsHtml && element.LocalName is HtmlNames.Video or HtmlNames.Audio
            ? context.Page.Media.Get(element, context)
            : null;

    /// <summary>
    /// A MediaSource of the document's scripts (#1205): closed until a media element whose src is one of its object URLs
    /// attaches it (<see cref="Attach"/>) with a segment player of the backend; its source buffers are the player's tracks.
    /// Events are tasks of the engine thread, each followed by a microtask checkpoint.
    /// </summary>
    internal sealed class ScriptMediaSource(ScriptRunner runner, ScriptCallback onEvent) : IScriptMediaSource
    {
        private readonly List<ScriptSourceBuffer> _buffers = [];
        private double _duration = double.NaN;

        public string ReadyState { get; private set; } = "closed";

        public IMediaSegmentPlayer? Player { get; private set; }

        public MediaElement? Element { get; private set; }

        public double Duration
        {
            get => ReadyState == "closed" ? double.NaN : Player is { } player && !double.IsNaN(player.Duration) ? player.Duration : _duration;
            set
            {
                _duration = value;
                Player?.SetDuration(value);
            }
        }

        /// <summary>A media element attached the source: "open", then sourceopen.</summary>
        public void Attach(MediaElement element, IMediaSegmentPlayer player)
        {
            Element = element;
            Player = player;
            ReadyState = "open";
            Post(() => Emit(onEvent, "sourceopen"));
        }

        /// <summary>The element loads something else or goes: "closed", the buffers go, then sourceclose.</summary>
        public void Detach()
        {
            if (ReadyState == "closed")
            {
                return;
            }

            ReadyState = "closed";
            Element = null;
            Player = null;
            _duration = double.NaN;
            foreach (var buffer in _buffers)
            {
                buffer.Detach();
            }

            _buffers.Clear();
            Post(() => Emit(onEvent, "sourceclose"));
        }

        public IScriptSourceBuffer AddSourceBuffer(string type, ScriptCallback onBufferEvent)
        {
            if (ReadyState != "open" || Player is not { } player)
            {
                throw new InvalidOperationException("The MediaSource's readyState is not 'open'.");
            }

            var buffer = new ScriptSourceBuffer(this, player.AddTrack(type), onBufferEvent);
            _buffers.Add(buffer);
            return buffer;
        }

        public void RemoveSourceBuffer(IScriptSourceBuffer buffer)
        {
            if (buffer is ScriptSourceBuffer own && _buffers.Remove(own))
            {
                own.Abort();
                Player?.RemoveTrack(own.Track);
                own.Detach();
            }
        }

        public void EndOfStream(string? error)
        {
            if (ReadyState != "open")
            {
                throw new InvalidOperationException("The MediaSource's readyState is not 'open'.");
            }

            ReadyState = "ended";
            Post(() => Emit(onEvent, "sourceended"));
            if (error is null)
            {
                Player?.EndOfStream();
            }
            else
            {
                Element?.FailMediaSource(error == "network" ? 2 : 3, $"MEDIA_ELEMENT_ERROR: MediaSource endOfStream('{error}').");
            }
        }

        /// <summary>An append to an ended source opens it again (sourceopen).</summary>
        internal void Reopen()
        {
            if (ReadyState == "ended")
            {
                ReadyState = "open";
                Post(() => Emit(onEvent, "sourceopen"));
            }
        }

        internal void Emit(ScriptCallback callback, string type)
        {
            if (runner._disposed)
            {
                return;
            }

            runner.Report(runner.Timed(() => runner._realm.Invoke(callback, [type])));
            runner.PerformMicrotaskCheckpoint();
        }

        internal static void Post(Action action)
        {
            if (SynchronizationContext.Current is { } sync)
            {
                sync.Post(static state => ((Action)state!)(), action);
            }
            else
            {
                action();
            }
        }
    }

    /// <summary>A SourceBuffer (#1205): appends and removes run on its track one after another, each ending with its events.</summary>
    internal sealed class ScriptSourceBuffer(ScriptMediaSource source, IMediaTrackBuffer track, ScriptCallback onEvent) : IScriptSourceBuffer
    {
        // EME (#1206): appends go through the CENC decryption of fragmented MP4 before they reach the track; other bytes pass.
        private readonly Mp4Decryption _decryption = new();
        private CancellationTokenSource? _running;
        private bool _detached;

        public IMediaTrackBuffer Track => track;

        public bool Updating => _running is not null;

        public double TimestampOffset
        {
            get => track.TimestampOffset;
            set => track.TimestampOffset = value;
        }

        public IReadOnlyList<double> Buffered => _detached ? [] : [.. track.Buffered.SelectMany(r => (double[])[r.Start, r.End])];

        public void AppendBuffer(byte[] data)
        {
            source.Reopen();
            Run(token => AppendDecryptedAsync(_decryption, data, token));
        }

        /// <summary>
        /// Decrypts the appended bytes with the element's MediaKeys and appends the clear ones; an initialization segment with
        /// pssh boxes fires "encrypted". A fragment whose key is missing fires "waitingforkey", and the append waits for the key.
        /// </summary>
        private async Task AppendDecryptedAsync(Mp4Decryption decryption, byte[] data, CancellationToken token)
        {
            var step = Decrypt(decryption, data);
            while (true)
            {
                if (step.InitData is { } initData)
                {
                    source.Element?.FireEncrypted(initData);
                }

                if (step.Output.Length > 0)
                {
                    await track.AppendAsync(step.Output, token);
                }

                if (!step.WaitingForKey)
                {
                    return;
                }

                if (source.Element is not { } element)
                {
                    throw new OperationCanceledException(token);
                }

                element.FireWaitingForKey();
                await element.WaitForKeysAsync(token);
                step = Decrypt(decryption, []);
            }
        }

        private Mp4Decryption.Step Decrypt(Mp4Decryption decryption, byte[] data) =>
            decryption.Process(data, (sample, bytes) => source.Element?.MediaKeys?.TryDecrypt(sample, bytes) ?? false);

        public void Remove(double start, double end)
        {
            source.Reopen();
            Run(token => track.RemoveAsync(start, end, token));
        }

        /// <summary><c>abort()</c>: a running append stops, and the parser starts over at the next append.</summary>
        public void Abort()
        {
            _running?.Cancel();
            _running = null;
            _decryption.Reset();
            if (!_detached)
            {
                track.ResetParser();
            }
        }

        public void Detach()
        {
            Abort();
            _detached = true;
        }

        private void Run(Func<CancellationToken, Task> work)
        {
            var running = new CancellationTokenSource();
            _running = running;
            ScriptMediaSource.Post(() =>
            {
                if (_running == running && !_detached)
                {
                    source.Emit(onEvent, "updatestart");
                }
            });
            var task = work(running.Token);
            // The events are a task of their own on the engine thread, also when the work completed at once.
            var scheduler = SynchronizationContext.Current is null ? TaskScheduler.Default : TaskScheduler.FromCurrentSynchronizationContext();
            _ = task.ContinueWith(done =>
            {
                if (_running != running || _detached)
                {
                    return;
                }

                _running = null;
                if (done.IsFaulted)
                {
                    source.Emit(onEvent, "error");
                    source.Emit(onEvent, "updateend");
                    if (source.ReadyState == "open")
                    {
                        source.EndOfStream("decode");
                    }

                    return;
                }

                source.Emit(onEvent, "update");
                source.Emit(onEvent, "updateend");
            }, CancellationToken.None, TaskContinuationOptions.None, scheduler);
        }
    }
}
