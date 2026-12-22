using ManagedWebEngine.Host;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// Script evaluation for tools (CDP's Runtime domain): expressions and function calls in the realm of the top-level
/// document, their values and remote objects, and the init scripts every new document runs first.
/// </summary>
internal sealed partial class Page
{
    /// <summary>The scripts every new top-level document runs before its own (<see cref="SetInitScripts"/>).</summary>
    public string[] InitScripts { get; set; } = [];

    public void Evaluate(EvaluateScript request) =>
        Answer(request.RequestId, scripts => scripts.EvaluateValue(request.Expression,
            new ScriptValueOptions(request.ReturnByValue, request.AwaitPromise, request.ObjectGroup)));

    public void CallFunction(CallScriptFunction request) =>
        Answer(request.RequestId, scripts => scripts.CallFunction(request.FunctionDeclaration, ToArgument(request.This),
            [.. request.Arguments.Select(ToArgument)], new ScriptValueOptions(request.ReturnByValue, request.AwaitPromise, request.ObjectGroup)));

    public void GetRemoteProperties(GetRemoteProperties request)
    {
        var properties = _top.Scripts?.GetProperties(request.ObjectId, request.OwnProperties);
        Publish(properties is null
            ? new RemoteProperties(_id, request.RequestId, [], new RemoteException("Could not find object with given id", string.Empty, 0, 0, null))
            : new RemoteProperties(_id, request.RequestId,
                [.. properties.Select(p => new RemoteProperty(p.Name, ToRemote(p.Value), p.IsOwn, p.Enumerable, p.Configurable, p.Writable))],
                null));
    }

    public void ReleaseRemoteObjects(ReleaseRemoteObjects request)
    {
        if (request.ObjectId is { } id)
        {
            _top.Scripts?.ReleaseObject(id);
        }

        if (request.ObjectGroup is { } group)
        {
            _top.Scripts?.ReleaseObjectGroup(group);
        }
    }

    private void Answer(long requestId, Func<ScriptRunner, Task<ScriptEvaluation>> evaluate)
    {
        if (_top.EnsureScripts() is not { } scripts)
        {
            Publish(new ScriptEvaluated(_id, requestId, null,
                new RemoteException("Cannot find context with specified id", string.Empty, 0, 0, null)));
            return;
        }

        // An awaited promise settles in a later task of the engine thread; the answer goes out then.
        // A faulted evaluation (an exception the realm does not turn into a script error) still gets an answer.
        Task<ScriptEvaluation> evaluation;
        try
        {
            evaluation = evaluate(scripts);
        }
        catch (Exception exception)
        {
            if (exception is OutOfMemoryException outOfMemory)
            {
                // The renderer ends here (#1466), as for a task out of memory.
                Services.OutOfMemory?.Invoke(outOfMemory);
            }

            evaluation = Task.FromException<ScriptEvaluation>(exception);
        }

        _ = evaluation.ContinueWith(task => Publish(task.IsCompletedSuccessfully
                ? ToMessage(requestId, task.Result)
                : new ScriptEvaluated(_id, requestId, null, new RemoteException(
                    $"Uncaught {task.Exception?.GetBaseException().Message ?? "The evaluation was cancelled."}", string.Empty, 0, 0, null))),
            TaskContinuationOptions.ExecuteSynchronously);
    }

    private ScriptEvaluated ToMessage(long requestId, ScriptEvaluation evaluation) =>
        evaluation.Exception is { } error
            ? new ScriptEvaluated(_id, requestId, null, new RemoteException(error.Message.StartsWith("Uncaught", StringComparison.Ordinal)
                    ? error.Message
                    : $"Uncaught {error.Message}", error.Url, Math.Max(0, error.Line - 1), Math.Max(0, error.Column - 1),
                evaluation.ExceptionValue is { } thrown ? ToRemote(thrown) : null))
            : new ScriptEvaluated(_id, requestId, ToRemote(evaluation.Value ?? new ScriptValue("undefined")), null);

    private static ScriptArgument ToArgument(RemoteArgument argument) => new(argument.Json, argument.Unserializable, argument.ObjectId);

    private static RemoteValue ToRemote(ScriptValue value) =>
        new(value.Type, value.Subtype, value.ClassName, value.Description, value.Json, value.Unserializable, value.ObjectId);
}
