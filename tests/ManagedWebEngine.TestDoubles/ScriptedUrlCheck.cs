using System.Collections.Concurrent;
using ManagedWebEngine.UrlCheck;

namespace ManagedWebEngine.TestDoubles;

/// <summary>
/// The URL check of the tests (the repository has no real one; a host such as Vandle brings its own): answers the verdicts
/// the test flagged, <see cref="UrlVerdict.Unknown"/> for every other URL, and records every URL it was asked about. With
/// <see cref="Hang"/> it never answers, until it is cancelled.
/// </summary>
public sealed class ScriptedUrlCheck : IUrlCheck
{
    private readonly ConcurrentDictionary<string, UrlVerdict> _verdicts = new();
    private readonly ConcurrentQueue<string> _checked = new();

    /// <summary>True: every check waits until its token is cancelled (a check that does not answer in time).</summary>
    public bool Hang { get; set; }

    /// <summary>The URLs checked so far, in order.</summary>
    public IReadOnlyCollection<string> Checked => _checked.ToArray();

    /// <summary>Answers <paramref name="verdict"/> for <paramref name="url"/> from now on.</summary>
    public ScriptedUrlCheck Flag(string url, UrlVerdict verdict)
    {
        _verdicts[url] = verdict;
        return this;
    }

    public async ValueTask<UrlVerdict> CheckAsync(string url, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        _checked.Enqueue(url);
        if (Hang)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        return _verdicts.TryGetValue(url, out var verdict) ? verdict : UrlVerdict.Unknown;
    }
}
