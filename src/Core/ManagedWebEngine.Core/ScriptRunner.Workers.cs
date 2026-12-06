using ManagedWebEngine.Dom;
using ManagedWebEngine.Host;
using ManagedWebEngine.Primitives;
using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// Dedicated workers and message channels (#1197). A worker runs on a thread of its own; what it needs of the page goes
/// through the page's engine thread: its scripts and requests start there (the page's loader with its proxy, cookies and
/// cache; the cookie store and the HTTP cache are safe for concurrent use, the loader's state is the engine thread's), and
/// its console lines and errors are posted there. Messages are delivered as tasks on the receiving thread.
/// </summary>
internal sealed partial class ScriptRunner
{
    IScriptWorker IScriptHost.StartWorker(string url, ScriptWorkerOptions options, ScriptCallback onError)
    {
        var page = SynchronizationContext.Current ?? throw new InvalidOperationException("Workers start on an engine thread.");
        var (pagePort, workerPort) = ScriptMessagePort.CreatePair();
        DedicatedWorker? worker = null;
        // The creator's navigator values as of now, read on the page's thread (the worker's own thread must not touch the page).
        var navigator = ((IScriptHost)this).Navigator;
        worker = new DedicatedWorker(url, options, pagePort, workerPort,
            created => CreateWorkerRunner(created, url, page, navigator),
            href => OnPageThread(page, () => _loadScript(href)),
            error => page.Post(_ =>
            {
                if (!_disposed && !worker!.Ended)
                {
                    Deliver(onError, [error.Message, error.Url, error.Line, error.Column]);
                }
            }, null),
            fault => page.Post(_ => _console(ConsoleLevel.Error, $"The worker {url} failed: {fault.Message}", url, 0), null));
        // Workers that ended (terminate, close) are let go, so a page that starts many short-lived ones does not keep them.
        _workers.RemoveAll(started => started.Ended);
        _workers.Add(worker);
        return worker;
    }

    /// <summary>The dedicated workers of the document that have not ended.</summary>
    internal int WorkerCount => _workers.Count(worker => !worker.Ended);

    (IScriptMessagePort Port1, IScriptMessagePort Port2) IScriptHost.CreateMessageChannel() => ScriptMessagePort.CreatePair();

    void IScriptHost.StartPort(IScriptMessagePort port, ScriptCallback? onMessage) =>
        ((ScriptMessagePort)port).Start(SynchronizationContext.Current, onMessage is null ? null : data =>
        {
            if (!_disposed)
            {
                Deliver(onMessage, [data]);
            }
        });

    ScriptSource? IScriptHost.ImportScript(string url) => _disposed ? null : _loadModule(url, TimeLeft);

    void IScriptHost.CloseWorker() => _worker?.Close();

    void IScriptHost.ReportError(ScriptError error) => Report(new ScriptResult(error));

    /// <summary>A message or a worker's error as a task of its own: the callback under the limits, then a microtask checkpoint.</summary>
    private void Deliver(ScriptCallback callback, IReadOnlyList<object?> arguments)
    {
        Report(Timed(() => _realm.Invoke(callback, arguments)));
        PerformMicrotaskCheckpoint();
    }

    /// <summary>
    /// The runner of a worker's global scope, on the worker's thread: its document is only the worker's URL (the realm gets
    /// no DOM); modules resolve as URLs (a worker has no import map); scripts, modules and requests go through this page.
    /// </summary>
    private ScriptRunner CreateWorkerRunner(DedicatedWorker worker, string url, SynchronizationContext page, ScriptNavigator navigator)
    {
        var document = new Document(Url.TryParse(url, null, out var parsed) ? parsed! : _document.Url);
        var runner = new ScriptRunner(_engine, document, _htmlParser, _cssParser, _styleEngine, _limits,
            (level, text, source, line) => page.Post(_ =>
            {
                if (!_disposed && !worker.Ended)
                {
                    _console(level, text, source, line);
                }
            }, null),
            ResolveWorkerModule,
            (href, timeLeft) => WaitForScript(OnPageThread(page, () => _loadScript(href)), timeLeft, worker.Cancellation),
            (request, abort) => OnPageThread(page, () => _fetch(request, abort)),
            href => OnPageThread(page, () => _loadScript(href)),
            worker: worker, ownerIsSecure: IsSecureContext,
            fetchStream: (request, stream, abort) => OnPageThread(page, async () =>
            {
                await (_fetchStream ?? throw new NotSupportedException("This page cannot stream responses."))(request, stream, abort);
                return true;
            }), wasm: _wasm, crossOriginIsolated: IsCrossOriginIsolated,
            workerNavigator: navigator);
        runner._workerBroadcasts = Broadcasts;
        runner._workerBlobUrls = _blobUrls;
        return runner;
    }

    /// <summary>A module specifier in a worker: a URL, or a path relative to the referrer; a bare specifier names nothing.</summary>
    internal static string? ResolveWorkerModule(string specifier, string referrerUrl)
    {
        if (specifier.StartsWith('/') || specifier.StartsWith("./", StringComparison.Ordinal)
            || specifier.StartsWith("../", StringComparison.Ordinal))
        {
            return Url.TryParse(referrerUrl, null, out var referrer) && Url.TryParse(specifier, referrer, out var relative)
                ? relative!.Href
                : null;
        }

        return Url.TryParse(specifier, null, out var absolute) ? absolute!.Href : null;
    }

    /// <summary>Waits on the worker's thread for a script the page loads, at most the time left; null if it did not arrive.</summary>
    private static ScriptSource? WaitForScript(Task<ScriptSource?> load, TimeSpan? timeLeft, CancellationToken terminated)
    {
        try
        {
            return load.Wait(timeLeft ?? Timeout.InfiniteTimeSpan, terminated) ? load.Result : null;
        }
        catch (Exception exception) when (exception is AggregateException or OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>
    /// Starts <paramref name="start"/> on the page's engine thread and hands its outcome to the caller's thread; canceled if
    /// the page's document is gone by then.
    /// </summary>
    private Task<T> OnPageThread<T>(SynchronizationContext page, Func<Task<T>> start)
    {
        var outcome = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        page.Post(_ =>
        {
            Task<T> task;
            try
            {
                task = _disposed ? Task.FromCanceled<T>(new CancellationToken(true)) : start();
            }
            catch (Exception exception)
            {
                task = Task.FromException<T>(exception);
            }

            task.ContinueWith(done =>
            {
                if (done.IsCanceled)
                {
                    outcome.TrySetCanceled();
                }
                else if (done.Exception is { } failure)
                {
                    outcome.TrySetException(failure.InnerExceptions);
                }
                else
                {
                    outcome.TrySetResult(done.Result);
                }
            }, TaskContinuationOptions.ExecuteSynchronously);
        }, null);
        return outcome.Task;
    }
}
