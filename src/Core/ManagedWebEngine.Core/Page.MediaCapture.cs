using ManagedWebEngine.Host;
using ManagedWebEngine.Media;

namespace ManagedWebEngine.Core;

/// <summary>
/// The page's cameras and microphones (#1506): the running getUserMedia tracks of all its documents. While one runs the host
/// hears of it (<see cref="MediaCaptureStateChanged"/>, the first track on, each change of the kinds, and off after the last),
/// and <see cref="StopMediaCapture"/> of the host ends them all. A change of the capture backend's devices reaches every
/// document of the page (devicechange). Engine thread.
/// </summary>
internal sealed partial class Page
{
    private readonly List<CaptureTrack> _captureTracks = [];
    private MediaCaptureStateChanged? _captureState;
    private bool _listensToDevices;

    /// <summary>A track started (getUserMedia, clone).</summary>
    internal void CaptureTrackStarted(CaptureTrack track)
    {
        if (!_listensToDevices && Services.Capture is { } capture)
        {
            _listensToDevices = true;
            var sync = SynchronizationContext.Current;
            capture.DevicesChanged += (_, _) =>
            {
                if (sync is null)
                {
                    DevicesChanged();
                }
                else
                {
                    sync.Post(static state => ((Page)state!).DevicesChanged(), this);
                }
            };
        }

        _captureTracks.Add(track);
        CaptureStateChanged();
    }

    /// <summary>A track ended (stop, the host, the document's end, the device gone).</summary>
    internal void CaptureTrackEnded(CaptureTrack track)
    {
        if (_captureTracks.Remove(track))
        {
            CaptureStateChanged();
        }
    }

    /// <summary>The host's <see cref="StopMediaCapture"/>: every track of the page ends and fires ended in its document.</summary>
    public void StopMediaCapture()
    {
        foreach (var track in _captureTracks.ToArray())
        {
            track.Owner.EndCaptureTrack(track, fire: true);
        }
    }

    private void DevicesChanged()
    {
        if (_disposedCapture)
        {
            return;
        }

        foreach (var context in Top.Descendants())
        {
            context.Scripts?.CaptureDevicesChanged();
        }
    }

    private bool _disposedCapture;

    // The page ends: its tracks stop and free their devices (without events, the documents are gone).
    private void EndMediaCapture()
    {
        _disposedCapture = true;
        foreach (var track in _captureTracks.ToArray())
        {
            track.Owner.EndCaptureTrack(track, fire: false);
        }
    }

    private void CaptureStateChanged()
    {
        var camera = _captureTracks.Any(t => t.IsVideo);
        var microphone = _captureTracks.Any(t => !t.IsVideo);
        var origin = _captureTracks.Count > 0 ? _captureTracks[^1].Origin : string.Empty;
        var state = new MediaCaptureStateChanged(_id, origin, camera, microphone);
        if (state == _captureState || (_captureState is null && !camera && !microphone))
        {
            return;
        }

        _captureState = state;
        Publish(state);
    }
}
