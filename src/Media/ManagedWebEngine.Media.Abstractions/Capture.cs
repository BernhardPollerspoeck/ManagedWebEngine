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

    /// <summary>
    /// Opens a screen, a window or the test source (#1514), chosen by the host, and starts it: its frames go to
    /// <paramref name="frames"/> (BGRA, the source's size scaled down to fit into the settings' largest size with the aspect
    /// ratio kept, never scaled up; at most the settings' frame rate, frames above it are dropped, none repeated). A size
    /// change of the source (a window resized) shows in the size of the frames that follow. When the source goes away (the
    /// window closed, the portal's session ended) the stream ends with <see cref="ICaptureStream.Ended"/>. Its
    /// <see cref="ICaptureStream.DeviceId"/> is the source's <see cref="ScreenSource.Id"/>. <see cref="ArgumentException"/>
    /// for settings out of range or a source kind this backend does not open; <see cref="IOException"/> when it cannot open.
    /// </summary>
    ICaptureStream OpenScreen(ScreenSource source, ScreenCaptureSettings settings, IVideoFrameSink frames);

    /// <summary>
    /// Opens the system's sound for a screen share (#1516), as the host's choice allowed it, and starts it: what the system
    /// plays goes to <paramref name="samples"/> in blocks of PCM (the rate and the channels of <paramref name="settings"/>),
    /// never the sound the engine plays itself (its media elements, Web Audio, its PCM outputs), so a meeting does not hear
    /// itself as an echo. Its <see cref="ICaptureStream.DeviceId"/> is the source's <see cref="SystemAudioSource.Id"/>.
    /// <see cref="ArgumentException"/> for settings out of range or a source this backend does not open;
    /// <see cref="IOException"/> when the system's sound cannot be had without the engine's own (no PipeWire).
    /// </summary>
    ICaptureStream OpenSystemAudio(SystemAudioSource source, AudioCaptureSettings settings, IAudioSampleSink samples);
}

/// <summary>A source of the system's sound for a screen share (#1516).</summary>
public abstract record SystemAudioSource
{
    /// <summary>An id of the source for the stream's <see cref="ICaptureStream.DeviceId"/>.</summary>
    public abstract string Id { get; }
}

/// <summary>
/// What the system plays (#1516): the sound of every other program's playback stream, without the engine's own streams
/// (those of this process).
/// </summary>
public sealed record OutputSystemAudioSource : SystemAudioSource
{
    public override string Id => "system-audio";
}

/// <summary>
/// The test source of the system's sound (#1516), for tests without a sound server: a test tone of <paramref name="Frequency"/>
/// hertz in place of what the system plays.
/// </summary>
public sealed record TestSystemAudioSource(double Frequency) : SystemAudioSource
{
    public override string Id => "test-system-audio";
}

/// <summary>A source of screen capture (#1514), as the host chose it.</summary>
public abstract record ScreenSource
{
    /// <summary>An id of the source for the stream's <see cref="ICaptureStream.DeviceId"/>.</summary>
    public abstract string Id { get; }
}

/// <summary>
/// A PipeWire stream of the screen cast portal (Wayland, also X11 desktops with the portal): the descriptor of the PipeWire
/// remote from <c>OpenPipeWireRemote</c> and the stream's node id from <c>Start</c>. The caller keeps the descriptor and may
/// close it once <see cref="ICaptureBackend.OpenScreen"/> returned (the backend takes its own duplicate). Whether the pointer
/// shows is chosen in the portal (its cursor mode), not by <see cref="ScreenCaptureSettings.ShowCursor"/>.
/// </summary>
public sealed record PipeWireScreenSource(int Descriptor, uint NodeId) : ScreenSource
{
    public override string Id => $"pipewire:{NodeId}";
}

/// <summary>
/// An X11 screen (<paramref name="WindowId"/> 0: the whole screen, the root window) or a window (its XID), on the display
/// <paramref name="Display"/> (null: the DISPLAY of the process). With a <see cref="Width"/> above 0 only the area of the
/// screen at <see cref="X"/>, <see cref="Y"/> of <see cref="Width"/> × <see cref="Height"/> is recorded (#1515: one monitor).
/// </summary>
public sealed record X11ScreenSource(string? Display, ulong WindowId) : ScreenSource
{
    public int X { get; init; }

    public int Y { get; init; }

    public int Width { get; init; }

    public int Height { get; init; }

    public override string Id => Width > 0 ? $"x11:{Display}:{WindowId}:{X},{Y},{Width}x{Height}" : $"x11:{Display}:{WindowId}";
}

/// <summary>
/// The test source (#1514), for tests without a screen: a moving test picture of <paramref name="Width"/> by
/// <paramref name="Height"/> at <paramref name="FrameRate"/>; after <see cref="ResizeAfterFrames"/> frames (0: never) it
/// changes to <see cref="ResizedWidth"/> by <see cref="ResizedHeight"/>, as a resized window; after <see cref="EndAfterFrames"/>
/// frames (0: never) it ends, as a closed window.
/// </summary>
public sealed record TestScreenSource(int Width, int Height, double FrameRate) : ScreenSource
{
    public int ResizeAfterFrames { get; init; }

    public int ResizedWidth { get; init; }

    public int ResizedHeight { get; init; }

    public int EndAfterFrames { get; init; }

    public override string Id => "test-screen";
}

/// <summary>
/// What a screen is captured with (the constraints of <c>getDisplayMedia</c>): the largest frame size, the highest frame rate,
/// and whether the mouse pointer is drawn into the frames.
/// </summary>
public sealed record ScreenCaptureSettings(int MaxWidth, int MaxHeight, double MaxFrameRate, bool ShowCursor);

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
    /// <summary>The device's id; for a screen the source's <see cref="ScreenSource.Id"/>.</summary>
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
