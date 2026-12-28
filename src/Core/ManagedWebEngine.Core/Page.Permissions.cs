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

    /// <summary>
    /// Whether <paramref name="document"/> of <paramref name="context"/> may ask for <paramref name="kinds"/> at all: a secure
    /// context of a tuple origin (an opaque one, a sandboxed or data: frame, would share the key "null" with every other) whose
    /// Permissions Policy enables each kind's feature (its name, <see cref="PermissionNames"/>).
    /// </summary>
    internal static bool MayAskForPermission(BrowsingContext context, Document document, IEnumerable<PermissionKind> kinds) =>
        !document.Origin.IsOpaque && ScriptRunner.SecureContextOf(document.Url, context, ownerIsSecure: true)
        && kinds.All(kind => PermissionNames.Of(kind) is { } feature && BrowsingContext.FeatureEnabled(document, feature));

    /// <summary>
    /// <paramref name="document"/> of <paramref name="context"/> wants <paramref name="kinds"/>: true when the host allowed all
    /// of them (by its stored decision or the person's answer); false without asking when the document may not ask
    /// (<see cref="MayAskForPermission"/>).
    /// </summary>
    internal async Task<bool> RequestPermissionAsync(BrowsingContext context, Document document, IReadOnlyList<PermissionKind> kinds) =>
        (await RequestPermissionAsync(context, document, kinds, null)).Allowed;

    /// <summary>
    /// As <see cref="RequestPermissionAsync(BrowsingContext, Document, IReadOnlyList{PermissionKind})"/>, with the devices the
    /// person may choose from (getUserMedia, #1506): the answer names the chosen ones (null: the engine's pick).
    /// </summary>
    internal async Task<(bool Allowed, CaptureDeviceChoice[]? Devices)> RequestPermissionAsync(BrowsingContext context, Document document,
        IReadOnlyList<PermissionKind> kinds, CaptureDeviceChoice[]? devices)
    {
        if (kinds.Count == 0 || !MayAskForPermission(context, document, kinds))
        {
            return (false, null);
        }

        var origin = document.Origin.Serialize();
        PermissionKind[] asked = [.. kinds.Distinct()];
        var answer = await AskPermissionAsync(origin, asked, query: false, devices);
        for (var i = 0; i < asked.Length; i++)
        {
            PermissionStateKnown(origin, asked[i], answer.StateAt(i));
        }

        return (answer.Allowed, answer.Devices);
    }

    /// <summary><c>navigator.permissions.query</c> of a document of <paramref name="origin"/> that may ask: the host's state.</summary>
    internal async Task<PermissionState> QueryPermissionAsync(string origin, PermissionKind kind)
    {
        var answer = await AskPermissionAsync(origin, [kind], query: true);
        return answer.StateAt(0);
    }

    private Task<PermissionAnswered> AskPermissionAsync(string origin, PermissionKind[] kinds, bool query, CaptureDeviceChoice[]? devices = null)
    {
        var answer = new TaskCompletionSource<PermissionAnswered>(TaskCreationOptions.RunContinuationsAsynchronously);
        long id;
        lock (_permissionLock)
        {
            id = ++_lastPermissionRequest;
            _permissionAnswers[id] = answer;
        }

        Publish(new PermissionRequested(_id, id, origin, kinds, query, devices));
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

    // A request's answer says the origin's state of each kind from now on: the documents of that origin hear of it (their
    // PermissionStatus objects fire change where the state differs from theirs).
    private void PermissionStateKnown(string origin, PermissionKind kind, PermissionState state)
    {
        foreach (var context in Top.Descendants())
        {
            context.Scripts?.PermissionChanged(origin, kind, state);
        }
    }
}
