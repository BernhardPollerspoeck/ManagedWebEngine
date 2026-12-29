using System.Runtime.CompilerServices;
using ManagedWebEngine.Dom;
using ManagedWebEngine.Images;
using ManagedWebEngine.Layout;
using ManagedWebEngine.Media;
using ManagedWebEngine.Paint;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The &lt;video&gt; and &lt;audio&gt; elements of a page (#1202): one <see cref="MediaElement"/> per element, created when the
/// document loads or a script touches it; layout reads their state (<see cref="IMediaLookup"/>), the compositor their frames
/// (<see cref="ISurfaceProvider"/>). Engine thread, except <see cref="GetSurface"/> and the frames a backend presents.
/// </summary>
internal sealed class MediaElements(Page page, IMediaBackend? backend) : IMediaLookup, ISurfaceProvider
{
    private readonly ConditionalWeakTable<Element, MediaElement> _elements = new();
    private readonly Dictionary<long, WeakReference<MediaElement>> _bySurface = [];
    private long _nextSurface;
    private volatile bool _newFrame;

    public Page Page => page;

    public IMediaBackend? Backend => backend;

    /// <summary>The object URLs of the page's MediaSources (#1205, <c>URL.createObjectURL</c>), until revoked.</summary>
    public Dictionary<string, ScriptRunner.ScriptMediaSource> ObjectUrls { get; } = new(StringComparer.Ordinal);

    /// <summary>True if a backend presented a frame since the last frame of the page.</summary>
    public bool HasNewFrame => _newFrame;

    /// <summary>The state of a media element, created on the first call.</summary>
    public MediaElement Get(Element element, BrowsingContext context)
    {
        if (!_elements.TryGetValue(element, out var media))
        {
            var id = new SurfaceId(Interlocked.Increment(ref _nextSurface));
            media = new MediaElement(this, element, context, id);
            _elements.Add(element, media);
            lock (_bySurface)
            {
                _bySurface[id.Value] = new WeakReference<MediaElement>(media);
            }
        }

        return media;
    }

    public bool TryGet(Element element, out MediaElement media) => _elements.TryGetValue(element, out media!);

    /// <summary>
    /// The document loaded: every media element in it starts its resource selection (HTML, "media element load algorithm"),
    /// unless a script already started it (by setting src, load() or play()).
    /// </summary>
    public void Discover(BrowsingContext context, Document document)
    {
        foreach (var element in Elements(document))
        {
            var media = Get(element, context);
            if (!media.LoadStarted)
            {
                media.Load();
            }
        }
    }

    /// <summary>"probably", "maybe" or "" for a MIME type, as the backend answers; "" without a backend.</summary>
    public string CanPlayType(string type) => backend?.CanPlayType(type) switch
    {
        MediaSupport.Probably => "probably",
        MediaSupport.Maybe => "maybe",
        _ => string.Empty,
    };

    /// <summary>
    /// Before a frame: an element whose document its browsing context no longer shows (a replaced iframe document) stops its
    /// player and goes; an element removed from its document pauses.
    /// </summary>
    public void Sweep()
    {
        foreach (var (element, media) in _elements.ToList())
        {
            if (!media.DocumentIsCurrent)
            {
                media.Dispose();
                _elements.Remove(element);
            }
            else
            {
                media.CheckConnected(element.IsConnected);
            }
        }

        lock (_bySurface)
        {
            foreach (var id in _bySurface.Where(entry => !entry.Value.TryGetTarget(out var media) || !_elements.TryGetValue(media.Element, out _))
                         .Select(entry => entry.Key).ToList())
            {
                _bySurface.Remove(id);
            }
        }
    }

    /// <summary>Before a frame: the frames presented so far are taken.</summary>
    public void TakeNewFrames() => _newFrame = false;

    internal void FramePresented() => _newFrame = true;

    public bool TryGetMedia(Element element, out MediaContent content)
    {
        if (!_elements.TryGetValue(element, out var media))
        {
            content = null!;
            return false;
        }

        content = media.Content();
        return true;
    }

    public Bitmap? GetSurface(SurfaceId id)
    {
        lock (_bySurface)
        {
            return _bySurface.TryGetValue(id.Value, out var weak) && weak.TryGetTarget(out var media) ? media.Frame : null;
        }
    }

    /// <summary>A new top-level document: every player of the old one stops.</summary>
    public void Clear()
    {
        foreach (var (_, media) in _elements)
        {
            media.Dispose();
        }

        _elements.Clear();
        ObjectUrls.Clear();
        lock (_bySurface)
        {
            _bySurface.Clear();
        }
    }

    private static IEnumerable<Element> Elements(Node root)
    {
        for (var child = root.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is Element element)
            {
                if (element.IsHtml && element.LocalName is HtmlNames.Video or HtmlNames.Audio)
                {
                    yield return element;
                }

                foreach (var descendant in Elements(element))
                {
                    yield return descendant;
                }
            }
        }
    }
}

/// <summary>
/// One media element (HTML, §4.8.11): its network and ready state, playback state and the player of its backend. The state
/// changes at once; the events are queued as tasks of the engine thread in the standard's order. The player's events arrive
/// on its threads and are marshalled to the engine thread; a player of an earlier load is ignored.
/// </summary>
internal sealed class MediaElement : IVideoFrameSink, IDisposable
{
    public const int NetworkEmpty = 0, NetworkIdle = 1, NetworkLoading = 2, NetworkNoSource = 3;
    public const int HaveNothing = 0, HaveMetadata = 1, HaveCurrentData = 2, HaveFutureData = 3, HaveEnoughData = 4;

    /// <summary>The notice of a media element that has a source but no backend to play it (#1203).</summary>
    public const string NotAvailable = "Media not available";

    private readonly MediaElements _owner;
    private readonly Element _element;
    private readonly BrowsingContext _context;
    private readonly SurfaceId _surface;
    private readonly SynchronizationContext? _sync = SynchronizationContext.Current;
    private readonly Lock _frameLock = new();
    private IMediaPlayer? _player;
    private int _generation;
    private Bitmap? _frame;
    private bool _protected;
    private bool _deferred;
    private bool _autoplaying = true;
    private double _seekTarget;
    private double _startTime;
    private (Url Url, string? Type)? _selected;
    private MediaNotice? _notice;
    private ScriptRunner.ScriptMediaSource? _mediaSource;

    // srcObject (#1506): the getUserMedia tracks the element shows instead of its src, and the loop of their local sound.
    private CaptureTrack[]? _captureTracks;
    private AudioRenderLoop? _captureSound;
    private readonly Queue<float> _captureSamples = new();
    private AudioOutputFormat _captureFormat;

    // A MediaElementAudioSourceNode's input (#1511): set once, from then on the element's sound goes there, not to the device.
    private IAudioSampleSink? _soundSink;

    // The bytes of the current resource (none for a MediaSource or srcObject): whether it is CORS-same-origin.
    private MediaByteSource? _bytes;

    // Cancels the reads of the current load's byte source (a new load, removal of its document, the page's end).
    private CancellationTokenSource _reads = new();

    public MediaElement(MediaElements owner, Element element, BrowsingContext context, SurfaceId surface)
    {
        _owner = owner;
        _element = element;
        _context = context;
        _surface = surface;
        Muted = element.HasAttribute("muted");
        _connected = element.IsConnected;
    }

    public int NetworkState { get; private set; }

    /// <summary>True once the load algorithm ran (src set by a script, load(), play(), or the document's load).</summary>
    public bool LoadStarted { get; private set; }

    public int ReadyState { get; private set; }

    public bool Paused { get; private set; } = true;

    public bool Ended { get; private set; }

    public bool Seeking { get; private set; }

    public string CurrentSrc { get; private set; } = string.Empty;

    /// <summary>MediaError's code (1 aborted, 2 network, 3 decode, 4 source not supported); null without an error.</summary>
    public int? ErrorCode { get; private set; }

    public string ErrorMessage { get; private set; } = string.Empty;

    /// <summary>
    /// The notice drawn over the element (#1203): "Media not available" without a backend, or the missing codec plugin and
    /// the link to its installation page; null otherwise.
    /// </summary>
    public MediaNotice? Notice => _notice;

    public double Duration { get; private set; } = double.NaN;

    public MediaSize VideoSize { get; private set; }

    public double PlaybackRate { get; private set; } = 1;

    public double DefaultPlaybackRate { get; private set; } = 1;

    public double Volume { get; private set; } = 1;

    public bool Muted { get; private set; }

    /// <summary>
    /// Whether the autoplay attribute starts the element (HTML, "eligible for autoplay"): only while muted, and only where its
    /// document may use the "autoplay" feature (Permissions Policy, #1425).
    /// </summary>
    private bool EligibleForAutoplay =>
        _element.HasAttribute("autoplay") && Muted && BrowsingContext.FeatureEnabled(_element.NodeDocument, "autoplay");

    public double CurrentTime => Seeking ? _seekTarget : _player is { } player && ReadyState >= HaveMetadata ? player.CurrentTime : _startTime;

    public IReadOnlyList<MediaTimeRange> Buffered => _player?.Buffered ?? [];

    public bool IsVideo => _element.LocalName == HtmlNames.Video;

    public Bitmap? Frame
    {
        get
        {
            lock (_frameLock)
            {
                return _frame;
            }
        }
    }

    public MediaContent Content()
    {
        var size = VideoSize;
        bool hasFrame;
        lock (_frameLock)
        {
            hasFrame = _frame is not null || _protected;
        }

        return new MediaContent(hasFrame ? _surface : null, size.Width > 0 && size.Height > 0 ? new Size(size.Width, size.Height) : null)
        {
            Protected = _protected,
            Notice = _notice,
            Controls = new MediaControlsState(Paused, CurrentTime, Duration, [.. Buffered.Select(r => (r.Start, r.End))], Muted, Volume),
        };
    }

    /// <summary>The media element load algorithm: <c>load()</c>, and the document's load for elements in it.</summary>
    public void Load()
    {
        LoadStarted = true;
        _generation++;
        _player?.Dispose();
        _player = null;
        _bytes = null;
        StopCaptureSound();
        DetachMediaSource();
        CancelReads();
        _deferred = false;
        lock (_frameLock)
        {
            _frame = null;
            _protected = false;
        }

        if (NetworkState is NetworkLoading or NetworkIdle)
        {
            Fire("abort");
        }

        if (NetworkState != NetworkEmpty)
        {
            Fire("emptied");
            NetworkState = NetworkEmpty;
            ReadyState = HaveNothing;
            Paused = true;
            Seeking = false;
            Ended = false;
            _startTime = 0;
            if (!double.IsNaN(Duration))
            {
                Duration = double.NaN;
                Fire("durationchange");
            }

            VideoSize = default;
        }

        PlaybackRate = DefaultPlaybackRate;
        ErrorCode = null;
        _notice = null;
        _autoplaying = true;
        Invalidate();
        SelectResource();
    }

    /// <summary>play(): with error 4 (no supported source) nothing changes and the promise rejects (HTML §4.8.11.8).</summary>
    public void Play()
    {
        if (ErrorCode == 4)
        {
            return;
        }

        if (NetworkState == NetworkEmpty)
        {
            Load();
            if (ErrorCode == 4)
            {
                return;
            }
        }

        if (_deferred && _selected is { } selected)
        {
            _deferred = false;
            NetworkState = NetworkLoading;
            StartPlayer(selected.Url, selected.Type);
        }

        if (Ended)
        {
            SeekTo(0);
        }

        if (Paused)
        {
            Paused = false;
            Fire("play");
            Fire(ReadyState <= HaveCurrentData ? "waiting" : "playing");
        }

        _autoplaying = false;
        _player?.Play();
        UpdateCaptureSound();
        Invalidate();
    }

    public void Pause()
    {
        if (NetworkState == NetworkEmpty)
        {
            Load();
        }

        _autoplaying = false;
        if (!Paused)
        {
            Paused = true;
            Fire("timeupdate");
            Fire("pause");
        }

        _player?.Pause();
        UpdateCaptureSound();
        Invalidate();
    }

    /// <summary>Setting currentTime: before the metadata the position waits for them; otherwise seeking, then seeked.</summary>
    public void SeekTo(double seconds)
    {
        if (ReadyState == HaveNothing || _player is null)
        {
            _startTime = Math.Max(0, seconds);
            return;
        }

        var target = Math.Clamp(seconds, 0, double.IsNaN(Duration) || double.IsInfinity(Duration) ? Math.Max(0, seconds) : Duration);
        Seeking = true;
        Ended = false;
        _seekTarget = target;
        Fire("seeking");
        _player.Seek(target);
        Invalidate();
    }

    public void SetVolume(double volume)
    {
        if (volume == Volume)
        {
            return;
        }

        Volume = volume;
        if (_player is { } player)
        {
            player.Volume = volume;
        }

        Fire("volumechange");
        Invalidate();
    }

    public void SetMuted(bool muted)
    {
        if (muted == Muted)
        {
            return;
        }

        Muted = muted;
        if (_player is { } player)
        {
            player.Muted = muted;
        }

        UpdateCaptureSound();
        Fire("volumechange");
        Invalidate();
    }

    public void SetPlaybackRate(double rate)
    {
        if (rate == PlaybackRate)
        {
            return;
        }

        PlaybackRate = rate;
        if (_player is { } player)
        {
            player.Rate = rate;
        }

        Fire("ratechange");
    }

    public void SetDefaultPlaybackRate(double rate)
    {
        if (rate == DefaultPlaybackRate)
        {
            return;
        }

        DefaultPlaybackRate = rate;
        Fire("ratechange");
    }

    public void Present(VideoFrame frame)
    {
        var stride = frame.Width * 4;
        var pixels = new byte[stride * frame.Height];
        for (var row = 0; row < frame.Height; row++)
        {
            frame.Pixels.Span.Slice(row * frame.Stride, stride).CopyTo(pixels.AsSpan(row * stride, stride));
        }

        bool first;
        lock (_frameLock)
        {
            first = _frame is null;
            _frame = new Bitmap(frame.Width, frame.Height, stride, pixels);
        }

        _owner.FramePresented();
        // The first frame replaces the poster (a new layout); later ones only need a new composition.
        Post(first ? Invalidate : static () => { });
    }

    public void PresentSurface(MediaSurfaceHandle surface)
    {
        lock (_frameLock)
        {
            _protected = true;
        }

        Post(() =>
        {
            VideoSize = surface.Size;
            Invalidate();
        });
    }

    public void Dispose()
    {
        _generation++;
        _player?.Dispose();
        _player = null;
        SetCaptureTracks(null, load: false);
        DetachMediaSource();
        CancelReads();
    }

    /// <summary>
    /// srcObject (#1506): the element shows <paramref name="tracks"/> (a MediaStream's live getUserMedia tracks) instead of
    /// its src from now on, or its src again for null, and loads again.
    /// </summary>
    public void SetCaptureTracks(IReadOnlyList<CaptureTrack>? tracks, bool load = true)
    {
        foreach (var track in _captureTracks ?? [])
        {
            track.Detach(this);
        }

        _captureTracks = tracks is null ? null : [.. tracks];
        StopCaptureSound();
        if (load)
        {
            Load();
        }
    }

    // The load algorithm for a MediaStream: no network, an infinite duration; the metadata come with the first frame (at
    // once without a video track).
    private void StartCapture(CaptureTrack[] tracks)
    {
        CurrentSrc = string.Empty;
        NetworkState = NetworkLoading;
        Fire("loadstart");
        Duration = double.PositiveInfinity;
        Fire("durationchange");
        if (!tracks.Any(t => t.IsVideo && !t.Ended))
        {
            CaptureReady();
        }

        var generation = _generation;
        foreach (var track in tracks.Where(t => !t.Ended))
        {
            track.Attach(this);
        }

        if (_generation == generation && tracks.All(t => t.Ended))
        {
            Ended = true;
        }
    }

    /// <summary>A camera frame of a srcObject track (any thread): shown while playing, the first one also while paused.</summary>
    public void PresentCapture(VideoFrame frame)
    {
        bool first;
        lock (_frameLock)
        {
            first = _frame is null;
        }

        if (!first && Paused)
        {
            return;
        }

        Present(frame);
        var generation = _generation;
        Post(() =>
        {
            if (_generation != generation || _captureTracks is null)
            {
                return;
            }

            var size = new MediaSize(frame.Width, frame.Height);
            if (VideoSize != size)
            {
                var resized = VideoSize.Width > 0;
                VideoSize = size;
                if (resized)
                {
                    Fire("resize");
                }
            }

            CaptureReady();
        });
    }

    // The stream's metadata and data are there: every ready state at once, and autoplay (a capture page may autoplay).
    private void CaptureReady()
    {
        if (ReadyState >= HaveMetadata)
        {
            return;
        }

        NetworkState = NetworkIdle;
        ReadyState = HaveEnoughData;
        Fire("loadedmetadata");
        Fire("loadeddata");
        Fire("canplay");
        Fire("canplaythrough");
        if (_autoplaying && Paused && _element.HasAttribute("autoplay"))
        {
            Paused = false;
            Fire("play");
            Fire("playing");
        }
        else if (!Paused)
        {
            Fire("playing");
        }

        UpdateCaptureSound();
        Invalidate();
    }

    /// <summary>A track of srcObject ended: with the last one the element has ended.</summary>
    public void CaptureTrackEnded(CaptureTrack track) => Post(() =>
    {
        if (_captureTracks is not { } tracks || !tracks.Contains(track))
        {
            return;
        }

        if (!track.IsVideo)
        {
            StopCaptureSound();
        }

        if (tracks.All(t => t.Ended) && !Ended)
        {
            Ended = true;
            if (!Paused)
            {
                Paused = true;
                Fire("pause");
            }

            Fire("ended");
        }
    });

    /// <summary>
    /// A block of a srcObject microphone's sound (the backend's thread): played on the media backend's audio output while the
    /// element plays and is not muted, as Chrome plays a local stream in an unmuted element; dropped otherwise.
    /// </summary>
    public void PlayCapture(AudioSamples samples)
    {
        if (_soundSink is { } sink)
        {
            // Into the graph of the element's MediaElementAudioSourceNode (#1511), while it plays and is not muted, at its volume.
            if (!Paused && !Muted)
            {
                var volume = (float)Volume;
                if (volume != 1)
                {
                    var scaled = samples.Samples.ToArray();
                    foreach (ref var sample in scaled.AsSpan())
                    {
                        sample *= volume;
                    }

                    samples = samples with { Samples = scaled };
                }

                sink.Write(samples);
            }

            return;
        }

        lock (_captureSamples)
        {
            if (_captureSound is null || samples.SampleRate != _captureFormat.SampleRate || samples.Channels != _captureFormat.Channels)
            {
                return;
            }

            foreach (var sample in samples.Samples.Span)
            {
                _captureSamples.Enqueue(sample);
            }

            // At most half a second waits; older sound is dropped, so the delay stays short.
            var limit = _captureFormat.SampleRate * _captureFormat.Channels / 2;
            while (_captureSamples.Count > limit)
            {
                _captureSamples.Dequeue();
            }
        }
    }

    /// <summary>
    /// A MediaElementAudioSourceNode (#1511): from now on the element's sound, its player's or its srcObject's, goes to
    /// <paramref name="sink"/> instead of the device; false when the element has one already (Web Audio 1.21.1: at most one).
    /// </summary>
    public bool RouteSound(IAudioSampleSink sink)
    {
        if (_soundSink is not null)
        {
            return false;
        }

        _soundSink = new GraphSound(this, sink);
        _player?.SetAudioSink(_soundSink);
        UpdateCaptureSound();
        return true;
    }

    /// <summary>
    /// The element's sound into its MediaElementAudioSourceNode's graph: silence while its resource is not CORS-same-origin
    /// (Web Audio 1.21: cross-origin without CORS), so the page cannot read another origin's sound.
    /// </summary>
    private sealed class GraphSound(MediaElement element, IAudioSampleSink sink) : IAudioSampleSink
    {
        public void Write(AudioSamples samples) =>
            sink.Write(element._bytes is { Opaque: true } ? samples with { Samples = new float[samples.Samples.Length] } : samples);
    }

    /// <summary>The microphone of a srcObject track changed (applyConstraints): its sound plays again in the new format.</summary>
    public void RestartCaptureSound() => Post(() =>
    {
        StopCaptureSound();
        UpdateCaptureSound();
    });

    private void UpdateCaptureSound()
    {
        var track = _captureTracks?.FirstOrDefault(t => !t.IsVideo && !t.Ended);
        if (track is null || Paused || Muted || ReadyState < HaveMetadata || _soundSink is not null || _owner.Backend is not { } backend
            || track.Source.Selection.Audio is not { } audio)
        {
            StopCaptureSound();
            return;
        }

        if (_captureSound is not null)
        {
            return;
        }

        var format = new AudioOutputFormat(audio.SampleRate, audio.Channels);
        var loop = AudioRenderLoop.Open(backend, format, buffer =>
        {
            lock (_captureSamples)
            {
                for (var i = 0; i < buffer.Length; i++)
                {
                    buffer[i] = _captureSamples.TryDequeue(out var sample) ? (float)(sample * Volume) : 0;
                }
            }
        });
        if (loop is null)
        {
            return;
        }

        lock (_captureSamples)
        {
            _captureFormat = format;
            _captureSound = loop;
        }

        loop.Start();
    }

    private void StopCaptureSound()
    {
        AudioRenderLoop? loop;
        lock (_captureSamples)
        {
            (loop, _captureSound) = (_captureSound, null);
            _captureSamples.Clear();
        }

        loop?.Dispose();
    }

    /// <summary><c>endOfStream('network' | 'decode')</c> of the attached MediaSource (#1205): the element fails with that error.</summary>
    public void FailMediaSource(int code, string message) => Fail(code, message);

    /// <summary>The MediaKeys the element's SourceBuffers decrypt with (EME, #1206).</summary>
    public ScriptRunner.ScriptMediaKeys? MediaKeys { get; set; }

    private TaskCompletionSource _keys = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>New MediaKeys or new keys: the appends that wait for a key try again.</summary>
    public void SignalKeys() => Interlocked.Exchange(ref _keys, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    public Task WaitForKeysAsync(CancellationToken token) => _keys.Task.WaitAsync(token);

    /// <summary>Fires "encrypted" with the pssh boxes of an initialization segment as "cenc" initialization data.</summary>
    public void FireEncrypted(byte[] initData) => Post(() => _context.FireEncryptedEvent(_element, initData));

    public void FireWaitingForKey() => Fire("waitingforkey");

    private void DetachMediaSource()
    {
        _mediaSource?.Detach();
        _mediaSource = null;
    }

    private bool _connected = true;

    /// <summary>
    /// An element that was in its document and left it pauses (HTML, "media element removal steps"); one that was never
    /// inserted (new Audio()) plays on.
    /// </summary>
    public void CheckConnected(bool connected)
    {
        if (_connected && !connected && !Paused)
        {
            Pause();
        }

        _connected = connected;
    }

    /// <summary>True while the element's browsing context still shows the element's document.</summary>
    public bool DocumentIsCurrent => _element.OwnerDocument is { } document && _context.Document == document;

    public Element Element => _element;

    private void CancelReads()
    {
        _reads.Cancel();
        _reads.Dispose();
        _reads = new CancellationTokenSource();
    }

    // The resource selection algorithm: the src attribute, else the first <source> child whose type the backend may play.
    private void SelectResource()
    {
        var baseUrl = _context.BaseUrl ?? _element.OwnerDocument?.Url;
        _selected = null;
        if (_captureTracks is { } tracks)
        {
            StartCapture(tracks);
            return;
        }

        if (_element.GetAttribute("src") is { } src)
        {
            if (src.Length > 0 && Url.TryParse(src, baseUrl, out var url))
            {
                _selected = (url!, null);
            }
        }
        else
        {
            var hasSource = false;
            for (var child = _element.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is not Element { IsHtml: true, LocalName: HtmlNames.Source } source)
                {
                    continue;
                }

                hasSource = true;
                var type = source.GetAttribute("type");
                if (source.GetAttribute("src") is { Length: > 0 } sourceSrc && Url.TryParse(sourceSrc, baseUrl, out var sourceUrl)
                    && (string.IsNullOrWhiteSpace(type) || _owner.CanPlayType(type) != string.Empty))
                {
                    _selected = (sourceUrl!, string.IsNullOrWhiteSpace(type) ? null : type);
                    break;
                }
            }

            if (!hasSource)
            {
                // Neither src nor source children: the element waits (networkState empty).
                return;
            }
        }

        NetworkState = NetworkLoading;
        Fire("loadstart");
        if (_selected is not { } selected)
        {
            if (_owner.Backend is null)
            {
                _notice = new MediaNotice(NotAvailable);
            }

            Fail(4, "MEDIA_ELEMENT_ERROR: No supported source was found.");
            return;
        }

        CurrentSrc = selected.Url.Href;
        var autoplay = EligibleForAutoplay;
        if (string.Equals(_element.GetAttribute("preload")?.Trim(), "none", StringComparison.OrdinalIgnoreCase) && !autoplay)
        {
            // preload=none: nothing is fetched until play().
            _deferred = true;
            NetworkState = NetworkIdle;
            Fire("suspend");
            return;
        }

        StartPlayer(selected.Url, selected.Type);
    }

    private void StartPlayer(Url url, string? type)
    {
        if (_owner.Backend is not { } backend || _element.OwnerDocument is not { } document)
        {
            // Without a backend (#1203: GStreamer missing) the element says so instead of staying a black box.
            _notice = new MediaNotice(NotAvailable);
            Fail(4, "MEDIA_ELEMENT_ERROR: No media backend.");
            return;
        }

        var generation = _generation;
        IMediaPlayer player;
        ScriptRunner.ScriptMediaSource? mediaSource = null;
        if (url.Scheme == "blob")
        {
            // A MediaSource's object URL (#1205): a segment player the source's buffers feed; an unknown or used one fails.
            if (!_owner.ObjectUrls.TryGetValue(url.Href, out mediaSource) || mediaSource.ReadyState != "closed")
            {
                Fail(4, "MEDIA_ELEMENT_ERROR: The object URL names no MediaSource.");
                return;
            }

            player = backend.CreateSegmentPlayer(this);
        }
        else
        {
            _bytes = _context.CreateMediaSource(document, _element, url, type, _reads.Token);
            player = backend.CreatePlayer(_bytes, this);
        }

        _player = player;
        player.Volume = Volume;
        player.Muted = Muted;
        player.Rate = PlaybackRate;
        if (_soundSink is { } sound)
        {
            player.SetAudioSink(sound);
        }

        player.EventRaised += (_, @event) => Post(() =>
        {
            if (generation == _generation)
            {
                OnPlayerEvent(player, @event);
            }
        });
        player.Load();
        if (mediaSource is not null)
        {
            _mediaSource = mediaSource;
            mediaSource.Attach(this, (IMediaSegmentPlayer)player);
        }
    }

    private void OnPlayerEvent(IMediaPlayer player, MediaPlayerEvent @event)
    {
        switch (@event.Kind)
        {
            case MediaPlayerEventKind.DurationChanged:
                if (!player.Duration.Equals(Duration))
                {
                    Duration = player.Duration;
                    Fire("durationchange");
                }

                break;
            case MediaPlayerEventKind.MetadataLoaded:
                if (!player.Duration.Equals(Duration))
                {
                    Duration = player.Duration;
                    Fire("durationchange");
                }

                VideoSize = player.VideoSize;
                ReadyState = Math.Max(ReadyState, HaveMetadata);
                Fire("loadedmetadata");
                if (_startTime > 0)
                {
                    SeekTo(_startTime);
                }

                break;
            case MediaPlayerEventKind.FirstFrameLoaded when ReadyState < HaveCurrentData:
                ReadyState = HaveCurrentData;
                Fire("loadeddata");
                break;
            case MediaPlayerEventKind.CanPlay when ReadyState < HaveFutureData:
                ReadyState = HaveFutureData;
                Fire("canplay");
                if (!Paused)
                {
                    Fire("playing");
                }

                // Autoplay only while muted.
                if (_autoplaying && Paused && EligibleForAutoplay)
                {
                    Paused = false;
                    Fire("play");
                    Fire("playing");
                    player.Play();
                }

                break;
            case MediaPlayerEventKind.CanPlayThrough when ReadyState < HaveEnoughData:
                ReadyState = HaveEnoughData;
                Fire("canplaythrough");
                break;
            case MediaPlayerEventKind.Progress:
                Fire("progress");
                break;
            case MediaPlayerEventKind.Waiting:
                Fire("waiting");
                break;
            case MediaPlayerEventKind.TimeUpdate:
                Fire("timeupdate");
                break;
            case MediaPlayerEventKind.SeekCompleted when Seeking:
                Seeking = false;
                Fire("timeupdate");
                Fire("seeked");
                break;
            case MediaPlayerEventKind.Ended when _element.HasAttribute("loop"):
                SeekTo(0);
                player.Play();
                break;
            case MediaPlayerEventKind.Ended:
                Ended = true;
                Fire("timeupdate");
                if (!Paused)
                {
                    Paused = true;
                    Fire("pause");
                }

                Fire("ended");
                break;
            case MediaPlayerEventKind.Error:
                if (@event.MissingPlugin is { } missing)
                {
                    _notice = new MediaNotice($"Missing codec plugin: {missing.Description}", missing.InstallPage);
                }

                Fail(@event.ErrorKind == MediaErrorKind.None ? 3 : (int)@event.ErrorKind, @event.Message ?? string.Empty);
                break;
        }

        Invalidate();
    }

    private void Fail(int code, string message)
    {
        ErrorCode = code;
        ErrorMessage = message;
        NetworkState = code == 4 ? NetworkNoSource : NetworkIdle;
        Fire("error");
        Invalidate();
    }

    // Queues a media element task that fires a simple event at the element.
    private void Fire(string type) => Post(() => _context.FireMediaEvent(_element, type));

    private void Post(Action action)
    {
        if (_sync is { } sync)
        {
            sync.Post(static state => ((Action)state!)(), action);
        }
        else
        {
            action();
        }
    }

    // The controls and the box depend on the state: the next frame lays out again.
    private void Invalidate()
    {
        _element.OwnerDocument?.MarkLayoutDirty();
        _owner.Page.RequestFrame();
    }
}
