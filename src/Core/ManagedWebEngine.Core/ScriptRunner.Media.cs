using ManagedWebEngine.Dom;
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

    private MediaElement? Media(Element element) =>
        _context is { } context && element.IsHtml && element.LocalName is HtmlNames.Video or HtmlNames.Audio
            ? context.Page.Media.Get(element, context)
            : null;
}
