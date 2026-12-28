using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using System.Runtime.Versioning;

namespace ManagedWebEngine.Media.MediaFoundation;

/// <summary>
/// The media backend on Windows (#1204): the Media Foundation Media Engine (IMFMediaEngineEx), which brings hardware decoding
/// and A/V sync; plain playback (no MSE, no EME). Each player reads only from the engine's byte source and runs in frame-server
/// mode: decoded frames go as BGRA buffers to the frame sink, audio goes straight to the default audio device. Media Foundation
/// starts on first use, so constructing the backend never fails; where it is missing (Windows N without the Media Feature
/// Pack) <see cref="CanPlayType"/> answers no and players report an error.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MediaFoundationBackend : IMediaBackend
{
    private static readonly Lazy<int> Started = new(Start);

    public MediaSupport CanPlayType(string mimeType)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        try
        {
            // A media engine without a source answers canPlayType as HTMLMediaElement does. It lives only for this call and
            // is shut down before its last release, as the Media Engine expects, so the backend holds nothing between calls.
            var probe = CreateEngine(new MediaEngineNotify((_, _, _) => { }), dxgiManager: 0);
            try
            {
                return probe.CanPlayType(mimeType) switch
                {
                    2 => MediaSupport.Probably,
                    1 => MediaSupport.Maybe,
                    _ => MediaSupport.No,
                };
            }
            finally
            {
                probe.Shutdown();
            }
        }
        catch (Exception exception) when (exception is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            return MediaSupport.No;
        }
    }

    public IMediaPlayer CreatePlayer(IMediaByteSource source, IVideoFrameSink frames)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(frames);
        return new MediaFoundationPlayer(source, frames);
    }

    /// <summary>
    /// The segment mode (#1205) takes fragmented MP4 (video/mp4, audio/mp4) whose codecs the Media Engine plays: the appended
    /// segments are played as one fragmented MP4 through the Media Engine's byte stream source (SegmentedPlayer).
    /// </summary>
    public MediaSupport CanPlaySegments(string mimeType)
    {
        ArgumentNullException.ThrowIfNull(mimeType);
        return mimeType.Split(';')[0].Trim().ToLowerInvariant() is "video/mp4" or "audio/mp4" ? CanPlayType(mimeType) : MediaSupport.No;
    }

    /// <summary>
    /// No audio output on Windows yet (#1509): the Media Engine renders its own sound only; the engine's PCM would need WASAPI
    /// (an IAudioClient in shared mode), a follow-up.
    /// </summary>
    public IAudioOutput? CreateAudioOutput() => null;

    /// <summary>No decoding of whole files yet (#1510), as no audio output: decodeAudioData takes WAV only on Windows.</summary>
    public DecodedAudio? DecodeAudio(byte[] file, int sampleRate) => null;

    public IMediaSegmentPlayer CreateSegmentPlayer(IVideoFrameSink frames)
    {
        ArgumentNullException.ThrowIfNull(frames);
        return new Segments.SegmentedPlayer(CreatePlayer, CanPlaySegments, frames);
    }

    /// <summary>
    /// A media engine in frame-server mode (BGRA output) reporting to <paramref name="notify"/>, decoding on the Direct3D 11
    /// device behind <paramref name="dxgiManager"/> when one is given. Starts Media Foundation on first use.
    /// </summary>
    internal static unsafe IMFMediaEngineEx CreateEngine(MediaEngineNotify notify, nint dxgiManager)
    {
        MF.Check(Started.Value, "MFStartup");
        MF.Check(MF.MFCreateAttributes(out var attributes, 3), "MFCreateAttributes");
        var callback = MF.Unknown(notify);
        try
        {
            attributes.SetUnknown(in MF.MediaEngineCallback, callback);
        }
        finally
        {
            Marshal.Release(callback);
        }

        attributes.SetUINT32(in MF.MediaEngineVideoOutputFormat, MF.DxgiFormatB8G8R8A8Unorm);
        if (dxgiManager != 0)
        {
            attributes.SetUnknown(in MF.MediaEngineDxgiManager, dxgiManager);
        }

        var iid = typeof(IMFMediaEngineClassFactory).GUID;
        MF.Check(MF.CoCreateInstance(in MF.ClsidMediaEngineClassFactory, 0, MF.ClsctxInprocServer, in iid, out var instance),
            "CoCreateInstance(MFMediaEngineClassFactory)");
        IMFMediaEngineClassFactory factory;
        try
        {
            factory = MF.Wrap<IMFMediaEngineClassFactory>(instance);
        }
        finally
        {
            Marshal.Release(instance);
        }

        return (IMFMediaEngineEx)factory.CreateInstance(0, attributes);
    }

    private static int Start()
    {
        // Keeps the process's multithreaded apartment alive, so threads that never initialized COM (the engine's own threads)
        // can call the media engine, whose objects are free-threaded.
        var hresult = MF.CoIncrementMTAUsage(out _);
        return hresult < 0 ? hresult : MF.MFStartup(MF.Version, 0);
    }
}

/// <summary>IMFMediaEngineNotify: hands every event of a media engine to a delegate (on Media Foundation's threads).</summary>
[GeneratedComClass]
[SupportedOSPlatform("windows")]
internal sealed partial class MediaEngineNotify(Action<uint, nuint, uint> notify) : IMFMediaEngineNotify
{
    public void EventNotify(uint mediaEvent, nuint param1, uint param2) => notify(mediaEvent, param1, param2);
}
