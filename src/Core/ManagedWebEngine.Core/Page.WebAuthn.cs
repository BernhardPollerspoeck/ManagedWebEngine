using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// WebAuthn of the page (#1386): one operation at a time asks the host (<see cref="WebAuthnRequested"/>) and waits, without
/// blocking the engine thread, for its <see cref="WebAuthnAnswered"/>. An abort, the timeout or the end of the calling
/// document (navigation, close) cancels it and tells the host (<see cref="WebAuthnCancelled"/>). A conditional get (#1427)
/// waits in a slot of its own, beside the availability requests, until the person chooses a passkey in a webauthn field; a
/// modal create or get cancels it with AbortError, as in Chrome.
/// </summary>
internal sealed partial class Page
{
    private readonly Lock _webAuthnLock = new();
    private (long Id, TaskCompletionSource<WebAuthnAnswered> Answer)? _webAuthn;
    private long _lastWebAuthn;

    /// <summary>The conditional get that waits (#1427): its request, the document that made it, and how to end it.</summary>
    private sealed record ConditionalWebAuthn(long Id, string RpId, Document Document, TaskCompletionSource<WebAuthnAnswered> Answer,
        Action<Action> End);

    private ConditionalWebAuthn? _conditionalWebAuthn;

    // The conditional request and field last reported with WebAuthnFieldFocused: reported again once the focus left the field,
    // and on every press into it, as Chrome shows its list on each focus and click.
    private (long Id, Element Field)? _reportedWebAuthnField;

    /// <summary>
    /// Sends the request <paramref name="create"/> makes for a new RequestId and returns the host's answer; throws
    /// NotAllowedError while another request is pending or after <paramref name="timeout"/>, and is canceled by
    /// <paramref name="abort"/>. An aborted or timed-out request frees the page at once and tells the host.
    /// </summary>
    /// <remarks>
    /// <paramref name="conditional"/> (#1427): set, the request is the conditional get of this document for
    /// <paramref name="conditionalRpId"/>, in its own slot and without timeout. A modal request (<paramref name="modal"/>: create or get) ends a waiting conditional one
    /// with AbortError first.
    /// </remarks>
    internal async Task<WebAuthnAnswered> RequestWebAuthnAsync(Func<long, WebAuthnRequested> create, TimeSpan timeout, CancellationToken abort,
        bool modal = false, Document? conditional = null, string conditionalRpId = "")
    {
        var answer = new TaskCompletionSource<WebAuthnAnswered>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        ConditionalWebAuthn? replaced = null;
        lock (_webAuthnLock)
        {
            if (conditional is not null ? _conditionalWebAuthn is not null || _webAuthn is not null : _webAuthn is not null)
            {
                throw new ScriptCredentialException("NotAllowedError", "A request is already pending.");
            }

            id = ++_lastWebAuthn;
            if (conditional is not null)
            {
                _conditionalWebAuthn = new ConditionalWebAuthn(id, conditionalRpId, conditional, answer, End);
            }
            else
            {
                _webAuthn = (id, answer);
                if (modal)
                {
                    replaced = _conditionalWebAuthn;
                }
            }
        }

        replaced?.End(() => replaced.Answer.TrySetException(new ScriptCredentialException("AbortError",
            "The conditional request was cancelled by a modal request.")));
        using var timer = new CancellationTokenSource(conditional is null ? timeout : Timeout.InfiniteTimeSpan);
        await using var aborted = abort.Register(() => End(() => answer.TrySetCanceled(abort)));
        await using var timedOut = timer.Token.Register(() => End(() =>
            answer.TrySetException(new ScriptCredentialException("NotAllowedError", "The operation either timed out or was not allowed."))));
        Publish(create(id));
        if (conditional is not null)
        {
            // A webauthn field that has the focus already is reported with the next frame.
            _needsFrame = true;
        }

        return await answer.Task;

        // Called from the abort (engine thread), the timer or a modal request: frees the page and cancels the host's
        // operation, unless answered.
        void End(Action settle)
        {
            lock (_webAuthnLock)
            {
                if (_webAuthn?.Id == id)
                {
                    _webAuthn = null;
                }
                else if (_conditionalWebAuthn?.Id == id)
                {
                    _conditionalWebAuthn = null;
                }
                else
                {
                    return;
                }
            }

            settle();
            Publish(new WebAuthnCancelled(_id, id));
        }
    }

    /// <summary>The host's answer to the pending request; an answer to any other is dropped.</summary>
    public void AnswerWebAuthn(WebAuthnAnswered answer)
    {
        TaskCompletionSource<WebAuthnAnswered> waiting;
        lock (_webAuthnLock)
        {
            if (_webAuthn is { } pending && pending.Id == answer.RequestId)
            {
                waiting = pending.Answer;
                _webAuthn = null;
            }
            else if (_conditionalWebAuthn is { } conditional && conditional.Id == answer.RequestId)
            {
                waiting = conditional.Answer;
                _conditionalWebAuthn = null;
            }
            else
            {
                return;
            }
        }

        waiting.TrySetResult(answer);
    }

    /// <summary>
    /// After a frame (#1427): while a conditional get waits, a focused field of its document with the <c>autocomplete</c> token
    /// <c>webauthn</c> is reported to the host (<see cref="WebAuthnFieldFocused"/>), so it can offer the passkeys there: once
    /// per focus of the field and once per press into it.
    /// </summary>
    private void ReportFocusedWebAuthnField()
    {
        ConditionalWebAuthn? conditional;
        lock (_webAuthnLock)
        {
            conditional = _conditionalWebAuthn;
        }

        var context = _focusedContext ?? _top;
        var focused = context.Input.Focused;
        if (_reportedWebAuthnField is { } last && last.Field != focused)
        {
            // The focus left the reported field: its next focus is reported again.
            _reportedWebAuthnField = null;
        }

        if (conditional is null || focused is null || focused.NodeDocument != conditional.Document
            || context.Document != conditional.Document || !IsWebAuthnField(focused))
        {
            return;
        }

        if (_reportedWebAuthnField is { } reported && reported.Id == conditional.Id && reported.Field == focused)
        {
            return;
        }

        _reportedWebAuthnField = (conditional.Id, focused);
        Publish(new WebAuthnFieldFocused(_id, conditional.Id, conditional.RpId, LoginFieldOf(context, focused, LoginFieldKind.Username)));
    }

    /// <summary>An input or textarea whose <c>autocomplete</c> has the token <c>webauthn</c> (HTML 4.10.18.7.1).</summary>
    private static bool IsWebAuthnField(Element element) =>
        element.IsHtml && element.LocalName is "input" or "textarea" && AutocompleteTokens(element).Contains("webauthn");

    /// <summary>A press on <paramref name="target"/> (#1427): a press into the reported webauthn field reports it again.</summary>
    private void WebAuthnFieldPressed(Node? target)
    {
        if (_reportedWebAuthnField is { } reported && target is not null && IsInclusiveAncestor(reported.Field, target))
        {
            _reportedWebAuthnField = null;
            _needsFrame = true;
        }
    }
}
