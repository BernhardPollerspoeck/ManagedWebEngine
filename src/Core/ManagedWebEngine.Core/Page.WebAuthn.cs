using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// WebAuthn of the page (#1386): one operation at a time asks the host (<see cref="WebAuthnRequested"/>) and waits, without
/// blocking the engine thread, for its <see cref="WebAuthnAnswered"/>. An abort, the timeout or the end of the calling
/// document (navigation, close) cancels it and tells the host (<see cref="WebAuthnCancelled"/>).
/// </summary>
internal sealed partial class Page
{
    private readonly Lock _webAuthnLock = new();
    private (long Id, TaskCompletionSource<WebAuthnAnswered> Answer)? _webAuthn;
    private long _lastWebAuthn;

    /// <summary>
    /// Sends the request <paramref name="create"/> makes for a new RequestId and returns the host's answer; throws
    /// NotAllowedError while another request is pending or after <paramref name="timeout"/>, and is canceled by
    /// <paramref name="abort"/>. An aborted or timed-out request frees the page at once and tells the host.
    /// </summary>
    internal async Task<WebAuthnAnswered> RequestWebAuthnAsync(Func<long, WebAuthnRequested> create, TimeSpan timeout, CancellationToken abort)
    {
        var answer = new TaskCompletionSource<WebAuthnAnswered>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_webAuthnLock)
        {
            if (_webAuthn is not null)
            {
                throw new ScriptCredentialException("NotAllowedError", "A request is already pending.");
            }

            id = ++_lastWebAuthn;
            _webAuthn = (id, answer);
        }

        using var timer = new CancellationTokenSource(timeout);
        await using var aborted = abort.Register(() => End(() => answer.TrySetCanceled(abort)));
        await using var timedOut = timer.Token.Register(() => End(() =>
            answer.TrySetException(new ScriptCredentialException("NotAllowedError", "The operation either timed out or was not allowed."))));
        Publish(create(id));
        return await answer.Task;

        // Called from the abort (engine thread) or the timer: frees the page and cancels the host's operation, unless answered.
        void End(Action settle)
        {
            lock (_webAuthnLock)
            {
                if (_webAuthn?.Id != id)
                {
                    return;
                }

                _webAuthn = null;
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
            if (_webAuthn is not { } pending || pending.Id != answer.RequestId)
            {
                return;
            }

            waiting = pending.Answer;
            _webAuthn = null;
        }

        waiting.TrySetResult(answer);
    }
}
