using ManagedWebEngine.Media;

namespace ManagedWebEngine.Host.Demo;

/// <summary>A capture backend made on its first use (#1506), so a window that never records starts no device monitor.</summary>
internal sealed class LazyCaptureBackend : ICaptureBackend
{
    private readonly Lazy<ICaptureBackend> _backend;

    public LazyCaptureBackend(Func<ICaptureBackend> create) => _backend = new(() =>
    {
        var backend = create();
        backend.DevicesChanged += (_, e) => DevicesChanged?.Invoke(this, e);
        return backend;
    });

    public IReadOnlyList<CaptureDevice> Devices => _backend.Value.Devices;

    public string? UnavailableReason => _backend.Value.UnavailableReason;

    public event EventHandler? DevicesChanged;

    public ICaptureStream OpenVideo(string deviceId, VideoCaptureSettings settings,
        IVideoFrameSink frames) => _backend.Value.OpenVideo(deviceId, settings, frames);

    public ICaptureStream OpenAudio(string deviceId, AudioCaptureSettings settings,
        IAudioSampleSink samples) => _backend.Value.OpenAudio(deviceId, settings, samples);

    public ICaptureStream OpenScreen(ScreenSource source, ScreenCaptureSettings settings,
        IVideoFrameSink frames) => _backend.Value.OpenScreen(source, settings, frames);

    public ICaptureStream OpenSystemAudio(SystemAudioSource source, AudioCaptureSettings settings,
        IAudioSampleSink samples) => _backend.Value.OpenSystemAudio(source, settings, samples);
}
