using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Images;

namespace ManagedWebEngine.Core;

/// <summary>
/// Picture-in-Picture (#1508): at most one video of the page is in it, shown by the host in an always-on-top window. The
/// page tells the host when it enters, leaves or pauses (<see cref="PictureInPictureChanged"/>) and sends the video's frames as
/// the window's own frame stream (<see cref="PictureInPictureFrame"/>, one out at a time); the host's controls, its close
/// button and its resizing come back as messages.
/// </summary>
internal sealed partial class Page
{
    /// <summary>The width of a new Picture-in-Picture window in CSS px, at most; its height follows the video's aspect ratio.</summary>
    internal const int PictureInPictureWidth = 400;

    private PictureInPictureState? _pictureInPicture;
    private long _pictureInPictureFrameId;
    private FrameBufferHandle? _unackedPictureInPictureFrame;

    /// <summary>The video in Picture-in-Picture, if any.</summary>
    internal Element? PictureInPictureElement => _pictureInPicture?.Element;

    /// <summary>
    /// Enters Picture-in-Picture with <paramref name="video"/> of <paramref name="context"/>, called from its script. Transient
    /// activation is needed (and taken) only while no video is in it, as the standard and Chrome have it (null without it); the
    /// video already in it gets its window back. A video of the page in it before leaves it first; enterpictureinpicture fires
    /// at the video before the call returns.
    /// </summary>
    internal PictureInPictureWindow? EnterPictureInPicture(Element video, MediaElement media, BrowsingContext context)
    {
        if (_pictureInPicture is { } current && current.Element == video)
        {
            return current.Window;
        }

        if (_pictureInPicture is null && !ConsumeActivation(context))
        {
            return null;
        }

        if (_pictureInPicture is not null)
        {
            LeavePictureInPicture(PictureInPictureAction.BackToTab, runMicrotasks: false);
        }

        var size = media.VideoSize;
        var width = Math.Min(size.Width, PictureInPictureWidth);
        var height = Math.Max(1, (int)Math.Round((double)size.Height * width / size.Width));
        var window = new PictureInPictureWindow { Width = width, Height = height };
        _pictureInPicture = new PictureInPictureState(video, media, context, window) { Paused = media.Paused, WasConnected = video.IsConnected };
        Publish(new PictureInPictureChanged(_id, true, width, height, media.Paused));
        video.DispatchEvent(new PictureInPictureEvent("enterpictureinpicture")
        {
            IsTrusted = true, Bubbles = true, PictureInPictureWindow = window,
        });
        return window;
    }

    /// <summary>
    /// Leaves Picture-in-Picture: the window's size becomes 0 × 0, the host closes its window and leavepictureinpicture fires
    /// at the video while its document is still shown. <paramref name="action"/> Close pauses the video (the window's close
    /// button, as in Chrome); the others keep it playing.
    /// </summary>
    internal void LeavePictureInPicture(PictureInPictureAction action, bool runMicrotasks)
    {
        if (_pictureInPicture is not { } state)
        {
            return;
        }

        _pictureInPicture = null;
        if (action == PictureInPictureAction.Close)
        {
            state.Media.Pause();
        }

        state.Window.Width = 0;
        state.Window.Height = 0;
        Publish(new PictureInPictureChanged(_id, false, 0, 0, state.Media.Paused));
        if (state.Element.OwnerDocument == state.Context.Document)
        {
            state.Context.FirePictureInPictureEvent(state.Element, new PictureInPictureEvent("leavepictureinpicture")
            {
                IsTrusted = true, Bubbles = true, PictureInPictureWindow = state.Window,
            }, runMicrotasks);
        }
    }

    /// <summary>A control of the host's window: play, pause, back to the tab or close.</summary>
    internal void ControlPictureInPicture(PictureInPictureAction action)
    {
        if (_pictureInPicture is not { } state)
        {
            return;
        }

        switch (action)
        {
            case PictureInPictureAction.Play:
                state.Media.Play();
                break;
            case PictureInPictureAction.Pause:
                state.Media.Pause();
                break;
            default:
                LeavePictureInPicture(action, runMicrotasks: true);
                break;
        }
    }

    /// <summary>The person resized the host's window: the PictureInPictureWindow takes the size and fires resize.</summary>
    internal void ResizePictureInPicture(int width, int height)
    {
        if (_pictureInPicture is not { } state || (state.Window.Width == width && state.Window.Height == height))
        {
            return;
        }

        state.Window.Width = width;
        state.Window.Height = height;
        state.Context.FirePictureInPictureEvent(state.Window, new Event("resize") { IsTrusted = true }, runMicrotasks: true);
    }

    internal void AcknowledgePictureInPicture(long frameId)
    {
        if (frameId == _pictureInPictureFrameId && _unackedPictureInPictureFrame is { } buffer)
        {
            _connection.FrameBuffers.Release(buffer);
            _unackedPictureInPictureFrame = null;
        }
    }

    /// <summary>
    /// After every task of the engine thread, beside the rendering update: a video that was removed from its document (one that
    /// was never in it may stay, as in Chrome), whose document was replaced, or that got the disablepictureinpicture attribute
    /// leaves Picture-in-Picture; a changed paused state goes to the host; a new frame of the video goes out once the host
    /// acknowledged the previous one. The video's frames arrive whether it is visible in the page or not.
    /// </summary>
    internal void UpdatePictureInPicture()
    {
        if (_pictureInPicture is not { } state)
        {
            return;
        }

        state.WasConnected |= state.Element.IsConnected;
        if ((state.WasConnected && !state.Element.IsConnected) || state.Element.OwnerDocument != state.Context.Document
            || !_top.Descendants().Contains(state.Context) || state.Element.HasAttribute("disablepictureinpicture"))
        {
            LeavePictureInPicture(PictureInPictureAction.BackToTab, runMicrotasks: true);
            return;
        }

        if (state.Media.Paused != state.Paused)
        {
            state.Paused = state.Media.Paused;
            Publish(new PictureInPictureChanged(_id, true, state.Window.Width, state.Window.Height, state.Paused));
        }

        if (_unackedPictureInPictureFrame is not null || state.Media.Frame is not { } frame || ReferenceEquals(frame, state.SentFrame))
        {
            return;
        }

        state.SentFrame = frame;
        var stride = frame.Width * 4;
        var handle = _connection.FrameBuffers.Allocate(stride, frame.Height);
        var target = _connection.FrameBuffers.GetBuffer(handle);
        var pixels = frame.Pixels.Span;
        for (var y = 0; y < frame.Height; y++)
        {
            pixels.Slice(y * frame.Stride, stride).CopyTo(target.AsSpan(y * stride, stride));
        }

        _pictureInPictureFrameId++;
        _unackedPictureInPictureFrame = handle;
        Publish(new PictureInPictureFrame(_id, _pictureInPictureFrameId, frame.Width, frame.Height, handle));
    }

    private sealed class PictureInPictureState(Element element, MediaElement media, BrowsingContext context, PictureInPictureWindow window)
    {
        public Element Element { get; } = element;

        public MediaElement Media { get; } = media;

        public BrowsingContext Context { get; } = context;

        public PictureInPictureWindow Window { get; } = window;

        public bool Paused { get; set; }

        /// <summary>Whether the video was in its document since it entered: only then does its removal end Picture-in-Picture.</summary>
        public bool WasConnected { get; set; }

        public Bitmap? SentFrame { get; set; }
    }
}
