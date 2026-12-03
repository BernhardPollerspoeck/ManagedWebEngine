using ManagedWebEngine.Script;

namespace ManagedWebEngine.Core;

/// <summary>
/// A dedicated worker (HTML "Workers"): its own engine thread without rendering, and on it a <see cref="ScriptRunner"/> with
/// a realm of its own from the page's script engine (no DOM), its timers and its microtasks. The page's end of the implicit
/// message channel is <see cref="Port"/>. Its scripts, requests and console lines go through the page's engine thread
/// (see <see cref="ScriptRunner.StartWorker"/>). <see cref="Terminate"/> cancels a running script at once.
/// </summary>
internal sealed class DedicatedWorker : IScriptWorker
{
    private readonly string _url;
    private readonly bool _module;
    private readonly ScriptMessagePort _workerPort;
    private readonly Func<DedicatedWorker, ScriptRunner> _createRunner;
    private readonly Func<string, Task<ScriptSource?>> _loadScript;
    private readonly Action<ScriptError> _onError;
    private readonly CancellationTokenSource _terminate = new();
    private readonly EngineThread _thread;
    private ScriptRunner? _runner;
    private int _ended;

    /// <param name="createRunner">The worker's script runner; called on the worker's thread.</param>
    /// <param name="loadScript">The worker's main script, fetched on the page's engine thread.</param>
    /// <param name="onError">An uncaught error of the worker, or its script that failed to load; called on the worker's thread.</param>
    public DedicatedWorker(string url, ScriptWorkerOptions options, ScriptMessagePort pagePort, ScriptMessagePort workerPort,
        Func<DedicatedWorker, ScriptRunner> createRunner, Func<string, Task<ScriptSource?>> loadScript, Action<ScriptError> onError,
        Action<Exception> onFault)
    {
        _url = url;
        _module = options.Module;
        Name = options.Name;
        Port = pagePort;
        _workerPort = workerPort;
        _createRunner = createRunner;
        _loadScript = loadScript;
        _onError = onError;
        _thread = new EngineThread($"ManagedWebEngine worker {url}", afterTask: null, onError: onFault);
        _thread.Post(Run);
    }

    public IScriptMessagePort Port { get; }

    /// <summary>The worker's name (<c>self.name</c>).</summary>
    public string Name { get; }

    /// <summary>An uncaught error of the worker's scripts, for the error event at the Worker object.</summary>
    public void ReportError(ScriptError error) => _onError(error);

    /// <summary>The worker's end of its implicit channel (its global scope's port).</summary>
    public ScriptMessagePort WorkerPort => _workerPort;

    /// <summary>Canceled when the worker is terminated: stops a running script (<see cref="ScriptRealmOptions.Cancellation"/>).</summary>
    public CancellationToken Cancellation => _terminate.Token;

    /// <summary>Terminated, or closed itself: nothing it does reaches the page any more.</summary>
    public bool Ended => Volatile.Read(ref _ended) == 1;

    public void Terminate()
    {
        if (!End())
        {
            return;
        }

        _terminate.Cancel();
    }

    /// <summary><c>close()</c> in the worker: it ends after the running task, without stopping it.</summary>
    public void Close() => End();

    /// <summary>
    /// Runs <paramref name="action"/> with the worker's script runner as a task on the worker's thread, after the tasks before
    /// it (the main script first); dropped once the worker ended. Service workers dispatch their events this way.
    /// </summary>
    public void Post(Action<ScriptRunner> action) => _thread.Post(() =>
    {
        if (!Ended && _runner is { } runner)
        {
            action(runner);
        }
    });

    /// <summary>Waits until the worker's thread ended (after <see cref="Terminate"/> or <see cref="Close"/>).</summary>
    public bool Join(TimeSpan timeout) => _thread.Join(timeout);

    private bool End()
    {
        if (Interlocked.Exchange(ref _ended, 1) == 1)
        {
            return false;
        }

        Port.Close();
        _thread.Post(() =>
        {
            _runner?.Dispose();
            _runner = null;
        });
        _thread.Dispose();
        return true;
    }

    private void Run()
    {
        if (Ended)
        {
            return;
        }

        _runner = _createRunner(this);
        ScriptSource? source = null;
        try
        {
            source = _loadScript(_url).WaitAsync(_terminate.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Reported as the failed load below.
        }

        if (Ended)
        {
            return;
        }

        if (source is null)
        {
            _onError(new ScriptError(ScriptErrorKind.Runtime, $"Failed to load the worker script {_url}.", null, _url, 0, 0));
            return;
        }

        if (_module)
        {
            _runner.RunModule(source, inline: false);
        }
        else
        {
            _runner.Run(source);
        }
    }
}
