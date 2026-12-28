using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// The script dialogs of the page (#1271): <c>alert</c>, <c>confirm</c>, <c>prompt</c> and the question of <c>beforeunload</c>.
/// The engine asks the host with <see cref="JavaScriptDialogRequested"/> and the engine thread stays inside
/// <see cref="ScriptDialogHost.Show"/> until the host answers: like a paused debugger it runs no other task (no timers, input,
/// rendering or navigation; HTML "pause"), so the last frame stays. <see cref="Engine.Enqueue"/> hands the answer
/// (<see cref="JavaScriptDialogClosed"/>) to <see cref="ScriptDialogHost.TryDeliver"/> on the host's thread; every other message
/// waits in the engine thread's queue. The renderer's heartbeat is answered outside the engine thread, so a page waiting for
/// a dialog does not count as hung.
/// </summary>
internal sealed partial class Page
{
    private const string StayMessage = "The page asked to stay (beforeunload) and the person chose to stay.";

    /// <summary>The dialogs of the page.</summary>
    public ScriptDialogHost ScriptDialogs { get; }

    /// <summary>The person pressed a mouse button or a key: the shown documents get sticky activation (HTML 6.4.1).</summary>
    private void NoteUserActivation()
    {
        foreach (var context in _top.Descendants())
        {
            if (context.Document is { } document)
            {
                document.HasStickyUserActivation = true;
            }
        }

        RevealFilledPasswords();
        UserActivated?.Invoke();
    }

    /// <summary>The person activated the page (a key or a mouse button): AudioContexts waiting for it may start (#1510).</summary>
    internal event Action? UserActivated;

    /// <summary>
    /// HTML "checking if unloading is canceled" for the top-level document: fires <c>beforeunload</c> at its window; when the
    /// event was canceled (or got a returnValue) and the document has sticky activation, the host asks the person. False: the
    /// person chose to stay. A document without scripts, or one the person never used, is left at once (as Chrome does).
    /// </summary>
    public bool MayLeave()
    {
        if (_top.Document is not { } document || _top.Scripts is not { } scripts)
        {
            return true;
        }

        var @event = scripts.FireBeforeUnload();
        if (@event is null || (!@event.DefaultPrevented && @event.ReturnValue.Length == 0) || !document.HasStickyUserActivation)
        {
            return true;
        }

        return ScriptDialogs.Show(JavaScriptDialogKind.BeforeUnload, string.Empty, null, document.Origin.Serialize()).Accepted;
    }

    internal sealed class ScriptDialogHost(Page page)
    {
        private readonly object _lock = new();
        private long _lastRequest;
        private long _waiting;
        private (bool Accepted, string? Text)? _answer;
        private bool _aborted;

        /// <summary>True while a dialog waits for the host's answer; for tests.</summary>
        public bool IsOpen
        {
            get
            {
                lock (_lock)
                {
                    return _waiting != 0;
                }
            }
        }

        /// <summary>
        /// Called on the host's thread: the answer to the open dialog ends the wait; any other answer is dropped.
        /// <see cref="ClosePage"/> ends the wait with the defaults and still closes the page.
        /// </summary>
        public bool TryDeliver(HostMessage message)
        {
            lock (_lock)
            {
                switch (message)
                {
                    case ClosePage:
                        _aborted = true;
                        Monitor.PulseAll(_lock);
                        return false;
                    case JavaScriptDialogClosed closed:
                        if (_waiting != 0 && closed.RequestId == _waiting)
                        {
                            _answer = (closed.Accepted, closed.Text);
                            Monitor.PulseAll(_lock);
                        }

                        return true;
                    default:
                        return false;
                }
            }
        }

        /// <summary>The engine (or the page) ends: an open dialog ends with the defaults.</summary>
        public void Abort()
        {
            lock (_lock)
            {
                _aborted = true;
                Monitor.PulseAll(_lock);
            }
        }

        /// <summary>
        /// Asks the host and blocks the engine thread until it answers. Without an answer (the page or the engine closed) the
        /// defaults apply: alert OK, confirm and prompt cancelled, beforeunload leave.
        /// </summary>
        public (bool Accepted, string? Text) Show(JavaScriptDialogKind kind, string message, string? defaultText, string origin)
        {
            var fallback = (kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload, (string?)null);
            long request;
            lock (_lock)
            {
                if (_aborted)
                {
                    return fallback;
                }

                request = _waiting = ++_lastRequest;
                _answer = null;
            }

            page.Publish(new JavaScriptDialogRequested(page._id, request, kind, message, defaultText, origin));
            lock (_lock)
            {
                while (_answer is null && !_aborted)
                {
                    Monitor.Wait(_lock);
                }

                _waiting = 0;
                var answer = _answer ?? fallback;
                _answer = null;
                return answer;
            }
        }
    }
}
