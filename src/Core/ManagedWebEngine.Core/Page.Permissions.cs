using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;

namespace ManagedWebEngine.Core;

/// <summary>
/// Permissions per site (#1504): a document that wants the camera, the microphone or the screen asks the host
/// (<see cref="PermissionRequested"/>) with its own origin, a frame's too; the engine asks only for a secure context whose
/// Permissions Policy enables every kind (an iframe needs its allow attribute, e.g. allow="camera") and refuses without
/// asking otherwise. <c>navigator.permissions.query</c> asks the host for the state without a question. Every answer says
/// what the origin's state is from now on; a changed state fires <c>change</c> at the PermissionStatus objects of the
/// documents of that origin in this page.
/// </summary>
internal sealed partial class Page
{
    private readonly Lock _permissionLock = new();
    private readonly Dictionary<long, TaskCompletionSource<PermissionAnswered>> _permissionAnswers = [];
    private long _lastPermissionRequest;

    /// <summary>The Permissions Policy feature of a kind (Permissions Policy, #1425): camera, microphone, display-capture.</summary>
    internal static string FeatureOf(PermissionKind kind) => kind switch
    {
        PermissionKind.Camera => "camera",
        PermissionKind.Microphone => "microphone",
        _ => "display-capture",
    };

    /// <summary>
    /// Whether <paramref name="document"/> of <paramref name="context"/> may ask for <paramref name="kinds"/> at all: a secure
    /// context whose Permissions Policy enables each kind's feature.
    /// </summary>
    internal static bool MayAskForPermission(BrowsingContext context, Document document, IEnumerable<PermissionKind> kinds) =>
        ScriptRunner.SecureContextOf(document.Url, context, ownerIsSecure: true)
        && kinds.All(kind => BrowsingContext.FeatureEnabled(document, FeatureOf(kind)));

    /// <summary>
    /// <paramref name="document"/> of <paramref name="context"/> wants <paramref name="kinds"/>: true when the host allowed all
    /// of them (by its stored decision or the person's answer); false without asking when the document may not ask
    /// (<see cref="MayAskForPermission"/>).
    /// </summary>
    internal async Task<bool> RequestPermissionAsync(BrowsingContext context, Document document, IReadOnlyList<PermissionKind> kinds)
    {
        if (kinds.Count == 0 || !MayAskForPermission(context, document, kinds))
        {
            return false;
        }

        var origin = document.Origin.Serialize();
        var answer = await AskPermissionAsync(origin, [.. kinds.Distinct()], query: false);
        PermissionStateKnown(origin, kinds, answer.State);
        return answer.Allowed;
    }

    /// <summary><c>navigator.permissions.query</c> of a document of <paramref name="origin"/> that may ask: the host's state.</summary>
    internal async Task<PermissionState> QueryPermissionAsync(string origin, PermissionKind kind)
    {
        var answer = await AskPermissionAsync(origin, [kind], query: true);
        return answer.State;
    }

    private Task<PermissionAnswered> AskPermissionAsync(string origin, PermissionKind[] kinds, bool query)
    {
        var answer = new TaskCompletionSource<PermissionAnswered>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_permissionLock)
        {
            id = ++_lastPermissionRequest;
            _permissionAnswers[id] = answer;
        }

        Publish(new PermissionRequested(_id, id, origin, kinds, query));
        return answer.Task;
    }

    /// <summary>The host's answer to a permission request or query; an answer to an unknown request is dropped.</summary>
    public void AnswerPermission(PermissionAnswered answer)
    {
        TaskCompletionSource<PermissionAnswered>? waiting;
        lock (_permissionLock)
        {
            if (!_permissionAnswers.Remove(answer.RequestId, out waiting))
            {
                return;
            }
        }

        waiting.TrySetResult(answer);
    }

    // A request's answer says the origin's state from now on: the documents of that origin hear of it (their PermissionStatus
    // objects fire change where the state differs from theirs).
    private void PermissionStateKnown(string origin, IEnumerable<PermissionKind> kinds, PermissionState state)
    {
        foreach (var context in Top.Descendants())
        {
            if (context.Scripts is { } runner)
            {
                foreach (var kind in kinds)
                {
                    runner.PermissionChanged(origin, kind, state);
                }
            }
        }
    }
}
