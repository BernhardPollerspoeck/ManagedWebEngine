using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;

namespace ManagedWebEngine.Core;

/// <summary>
/// The host's inline resources (#1458): a cid: URL (an embedded part of a mail, RFC 2392) of an image, a CSS background, a style
/// sheet or a font is asked from the host (<see cref="InlineResourceRequested"/>) and waits for its answer
/// (<see cref="InlineResourceAnswered"/>); never the network. Only the top-level document of the host's HTML (LoadHtml) asks,
/// and only for images, style sheets and fonts (<see cref="BrowsingContext"/>, <see cref="ResourceLoader"/>). An answer without
/// bytes fails the load, so an image stays empty.
/// </summary>
internal sealed partial class Page
{
    private readonly Lock _inlineLock = new();
    private readonly Dictionary<long, TaskCompletionSource<InlineResourceAnswered>> _inlineRequests = [];
    private long _lastInlineRequest;

    /// <summary>Asks the host for the bytes of <paramref name="url"/>; null when it has none or the load is cancelled first.</summary>
    internal async Task<LoadedResource?> RequestInlineResourceAsync(Url url, CancellationToken cancellationToken)
    {
        var answer = new TaskCompletionSource<InlineResourceAnswered>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_inlineLock)
        {
            id = ++_lastInlineRequest;
            _inlineRequests[id] = answer;
        }

        await using var cancel = cancellationToken.Register(() =>
        {
            lock (_inlineLock)
            {
                _inlineRequests.Remove(id);
            }

            answer.TrySetCanceled(cancellationToken);
        });
        Publish(new InlineResourceRequested(_id, id, url.Href));
        var answered = await answer.Task;
        if (answered.Data is not { } data)
        {
            return null;
        }

        var (mimeType, charset) = ResourceLoader.ParseContentType(answered.MimeType);
        return new LoadedResource(url, 200, mimeType, charset, data);
    }

    /// <summary>The host's answer to an inline resource request; an answer to an unknown or cancelled request is dropped.</summary>
    public void AnswerInlineResource(InlineResourceAnswered answer)
    {
        TaskCompletionSource<InlineResourceAnswered>? waiting;
        lock (_inlineLock)
        {
            if (!_inlineRequests.Remove(answer.RequestId, out waiting))
            {
                return;
            }
        }

        waiting.TrySetResult(answer);
    }
}
