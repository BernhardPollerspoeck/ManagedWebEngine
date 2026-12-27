namespace ManagedWebEngine.Media;

/// <summary>
/// The capture backend (#1505): the system's cameras and microphones (PipeWire, V4L2 and PulseAudio through GStreamer on
/// Linux), listed with their formats, their changes reported, and single devices opened with the wanted format. Video comes as
/// BGRA frames into an <see cref="IVideoFrameSink"/>, audio as blocks of PCM into an <see cref="IAudioSampleSink"/>. With the
/// test device on, the backend lists a test camera (a test picture) and a test microphone (a test tone) instead of the
/// system's devices, as Chrome's fake devices. Own types only. Thread-safe.
/// </summary>
public interface ICaptureBackend
{
    /// <summary>The devices now, cameras first; empty when the backend has none (see <see cref="UnavailableReason"/>).</summary>
    IReadOnlyList<CaptureDevice> Devices { get; }

    /// <summary>
    /// Why the backend has no devices at all (a missing GStreamer element, no capture backend on this system); null when it
    /// works, even with no device plugged in.
    /// </summary>
    string? UnavailableReason { get; }

    /// <summary>A device was plugged in or out: <see cref="Devices"/> changed. Raised on any thread.</summary>
    event EventHandler? DevicesChanged;

    /// <summary>
    /// Opens the camera <paramref name="deviceId"/> and starts it: its frames go to <paramref name="frames"/> (BGRA, the size
    /// and the frame rate of <paramref name="settings"/>, scaled and converted where the camera has no such format).
    /// <see cref="ArgumentException"/> for an id that is no camera of <see cref="Devices"/>.
    /// </summary>
    ICaptureStream OpenVideo(string deviceId, VideoCaptureSettings settings, IVideoFrameSink frames);

    /// <summary>
    /// Opens the microphone <paramref name="deviceId"/> and starts it: its sound goes to <paramref name="samples"/> in blocks
    /// of PCM (the rate and the channels of <paramref name="settings"/>, resampled and mixed where the microphone differs).
    /// <see cref="ArgumentException"/> for an id that is no microphone of <see cref="Devices"/>.
    /// </summary>
    ICaptureStream OpenAudio(string deviceId, AudioCaptureSettings settings, IAudioSampleSink samples);
}

/// <summary>The kinds of capture devices, as MediaDeviceInfo.kind ("videoinput", "audioinput").</summary>
public enum CaptureDeviceKind : byte { VideoInput, AudioInput }

/// <summary>
/// A camera or a microphone: its kind, an id that stays the same while it is plugged in, its name, the group of the devices
/// of one physical device (a webcam's camera and microphone), and the formats it delivers natively.
/// </summary>
public sealed record CaptureDevice(CaptureDeviceKind Kind, string Id, string Name, string GroupId, IReadOnlyList<CaptureFormat> Formats);

/// <summary>
/// A format a device delivers: for a camera its size and frame rate (frames per second), for a microphone its sample rate
/// and channels; the fields of the other kind are 0.
/// </summary>
public readonly record struct CaptureFormat(int Width, int Height, double FrameRate, int SampleRate, int Channels);

/// <summary>What a camera is opened with: the frame size in pixels and the frames per second.</summary>
public sealed record VideoCaptureSettings(int Width, int Height, double FrameRate);

/// <summary>What a microphone is opened with: the samples per second and the channels.</summary>
public sealed record AudioCaptureSettings(int SampleRate, int Channels);

/// <summary>Where a microphone's sound goes. Called on the backend's thread, one block after the other.</summary>
public interface IAudioSampleSink
{
    /// <summary>A block of PCM; the sink copies what it keeps, the buffer may be reused after the call.</summary>
    void Write(AudioSamples samples);
}

/// <summary>
/// A block of PCM: 32-bit float samples between -1 and 1, the channels interleaved (<paramref name="Samples"/> holds frames
/// times <paramref name="Channels"/> values), <paramref name="Time"/> the time of its first sample in seconds since the start.
/// </summary>
public sealed record AudioSamples(int SampleRate, int Channels, ReadOnlyMemory<float> Samples, double Time)
{
    /// <summary>The sample frames of the block (one sample per channel each).</summary>
    public int Frames => Channels == 0 ? 0 : Samples.Length / Channels;
}

/// <summary>
/// An opened device that delivers until <see cref="Stop"/> (or <see cref="IDisposable.Dispose"/>), which frees the device.
/// When the device goes away (unplugged, taken by the system) or fails, the stream ends by itself: <see cref="Ended"/> is
/// raised once with the reason, and nothing more is delivered.
/// </summary>
public interface ICaptureStream : IDisposable
{
    /// <summary>The device's id.</summary>
    string DeviceId { get; }

    /// <summary>Stops the device and frees it; returns once nothing more is delivered. Raises no <see cref="Ended"/>.</summary>
    void Stop();

    /// <summary>The stream ended by itself, with the reason (the device is gone, or failed). Raised on any thread, at most once.</summary>
    event EventHandler<CaptureEndedEventArgs>? Ended;
}

/// <summary>Why a capture stream ended by itself.</summary>
public sealed class CaptureEndedEventArgs(string message) : EventArgs
{
    /// <summary>The reason, for example "The device was removed.".</summary>
    public string Message { get; } = message;
}
