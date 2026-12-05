using System.Collections.Concurrent;
using ManagedWebEngine.Host;
using ManagedWebEngine.Net;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// HTTP authentication of the page's navigations (#1299): a 401 of a top-level or frame document with a Basic or Digest
/// challenge asks the host (<see cref="AuthenticationRequested"/>), and the load waits, without blocking the engine thread,
/// until the host answers with <see cref="AuthenticationAnswered"/> (the user name and password, or cancel).
/// </summary>
internal sealed partial class Page
{
    private readonly ConcurrentDictionary<long, TaskCompletionSource<HttpCredential?>> _authentications = new();
    private long _lastAuthentication;

    /// <summary>Asks the host for the credentials of <paramref name="challenge"/>; null: the person cancelled.</summary>
    internal async Task<HttpCredential?> AskCredentialsAsync(Url url, AuthChallenge challenge, CancellationToken cancellationToken)
    {
        var request = Interlocked.Increment(ref _lastAuthentication);
        var answer = new TaskCompletionSource<HttpCredential?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _authentications[request] = answer;
        try
        {
            await using var registration = cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken));
            Publish(new AuthenticationRequested(_id, request, url.Href, url.Origin.Serialize(), challenge.Realm,
                challenge.IsDigest ? "Digest" : "Basic", ServiceWorkers.IsSecure(url)));
            return await answer.Task;
        }
        finally
        {
            _authentications.TryRemove(request, out _);
        }
    }

    /// <summary>The host's answer to an open request; an answer to none is dropped.</summary>
    public void AnswerAuthentication(AuthenticationAnswered answer)
    {
        if (_authentications.TryRemove(answer.RequestId, out var waiting))
        {
            waiting.TrySetResult(answer.Cancelled ? null : new HttpCredential(answer.UserName, answer.Password));
        }
    }

    // The page closes: open requests end as cancelled.
    private void CancelAuthentications()
    {
        foreach (var request in _authentications.Keys)
        {
            if (_authentications.TryRemove(request, out var waiting))
            {
                waiting.TrySetResult(null);
            }
        }
    }
}
