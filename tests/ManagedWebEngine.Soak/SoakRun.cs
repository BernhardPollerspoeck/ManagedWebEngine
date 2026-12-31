using System.Diagnostics;
using System.Threading.Channels;
using ManagedWebEngine.Host;
using ManagedWebEngine.Host.Headless;
using ManagedWebEngine.Ipc;
using ManagedWebEngine.RealSites;

namespace ManagedWebEngine.Soak;

/// <summary>Something that happened to a page in the run: a crash, a hang, the kill of the crash check and its verdict.</summary>
internal sealed record SoakEvent(TimeSpan Elapsed, string Kind, int Tab, string Site, string Detail);

/// <summary>The outcome of the crash check: whether the renderer was killed, and whether only its page was hit.</summary>
internal sealed record KillCheck(bool Done, bool Passed, string Detail);

/// <summary>What a run leaves: the samples, the events and the crash check.</summary>
internal sealed record SoakResult(IReadOnlyList<Sample> Samples, IReadOnlyList<SoakEvent> Events, KillCheck Kill, TimeSpan Elapsed);

/// <summary>
/// The soak run: <see cref="SoakOptions.Tabs"/> pages in one <see cref="RendererProcessManager"/> (a renderer per page, the
/// shared network process, the GPU and media processes on demand), each going through the sites in its own order and
/// staying <see cref="SoakOptions.Dwell"/> on each. Every <see cref="SoakOptions.Interval"/> it samples the resident set of
/// every process below the host and asks every page for its performance figures. A <see cref="PageCrashed"/> is a crash
/// (or a hang, when the renderer stopped answering its heartbeat), after which the page goes on at once on its next site in a
/// new renderer; a navigation without a load event within
/// <see cref="SoakOptions.LoadTimeout"/> and figures that do not come within two intervals are hangs. At
/// <see cref="SoakOptions.KillAt"/> the renderer of the first page is killed: only that page may crash, the others keep their
/// renderers, and the page loads again on its next site. An exception or a cancellation ends the run early with what it
/// measured so far, as a "stopped" event.
/// </summary>
internal sealed class SoakRun(SoakOptions options, IReadOnlyList<Site> sites)
{
    private sealed class Tab(int index)
    {
        public int Index { get; } = index;
        public PageId Page { get; } = new(index + 1);
        public int Next;
        public Site Site = new("-", "about:blank");
        public NavigationId Navigation = new(0);
        public TimeSpan NavigatedAt;
        public bool Loaded;
        public bool HangReported;
    }

    /// <summary>The time a renderer may take to start, on top of the load timeout, in the crash check's wait.</summary>
    private static readonly TimeSpan RendererStartAllowance = TimeSpan.FromSeconds(60);

    private readonly List<Sample> _samples = [];
    private readonly List<SoakEvent> _events = [];
    private readonly Dictionary<long, (Tab Tab, TimeSpan Asked, int Row)> _pendingMetrics = [];
    private readonly Stopwatch _clock = new();
    private long _nextRequest = 1;

    /// <summary>The options of the renderers: the headless host's user agent, a heartbeat every second, the script engine (#1583).</summary>
    internal static RendererProcessOptions RendererOptions(SoakOptions options) => new()
    {
        UserAgent = HeadlessEngine.UserAgent,
        HeartbeatInterval = TimeSpan.FromSeconds(1),
        OwnScriptEngine = options.OwnScriptEngine,
    };

    public async Task<SoakResult> RunAsync(CancellationToken cancellationToken = default)
    {
        await using var manager = new RendererProcessManager(HeadlessEngine.RendererPath, ["--no-caret-blink", "--system-fonts"],
            RendererOptions(options));
        var messages = Channel.CreateUnbounded<EngineMessage>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var reading = Task.Run(async () =>
        {
            try
            {
                await foreach (var message in manager.ReadMessagesAsync(stop.Token))
                {
                    await messages.Writer.WriteAsync(message, stop.Token);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, CancellationToken.None);

        _clock.Start();
        var killCheck = new KillCheck(false, false, options.KillAt is null ? "no kill asked (--no-kill)" : "the run ended before the kill");
        try
        {
            killCheck = await LoopAsync(manager, messages, killCheck, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _events.Add(new SoakEvent(_clock.Elapsed, "stopped", 0, "-", "the run was cancelled"));
        }
        catch (Exception exception)
        {
            // The samples so far still go into the report.
            _events.Add(new SoakEvent(_clock.Elapsed, "stopped", 0, "-", $"the run stopped: {exception.GetType().Name}: {exception.Message}"));
        }

        await stop.CancelAsync();
        await reading;
        return new SoakResult(_samples, _events, killCheck, _clock.Elapsed);
    }

    /// <summary>The longest wait after the kill for the killed page to load again: the load timeout and a renderer's start.</summary>
    private TimeSpan KillVerdictLimit => options.LoadTimeout + RendererStartAllowance;

    private async Task<KillCheck> LoopAsync(RendererProcessManager manager, Channel<EngineMessage> messages, KillCheck killCheck,
        CancellationToken cancellationToken)
    {
        var tabs = Enumerable.Range(0, options.Tabs).Select(i => new Tab(i) { Next = i * sites.Count / Math.Max(1, options.Tabs) }).ToList();
        foreach (var tab in tabs)
        {
            await manager.SendAsync(new CreatePage(tab.Page, SoakOptions.Width, SoakOptions.Height, 1f), cancellationToken);
            await NavigateAsync(manager, tab, cancellationToken);
        }

        var nextSample = TimeSpan.Zero;
        (TimeSpan At, Dictionary<int, int?> Others, int Victim, bool CrashSeen, bool OthersCrashed, TimeSpan? ReloadedAt)? kill = null;
        // A crash check under way holds the end of the run until its verdict (at most KillVerdictLimit after the kill).
        while ((_clock.Elapsed < options.Duration || kill is not null && !killCheck.Done) && !cancellationToken.IsCancellationRequested)
        {
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                wait.CancelAfter(TimeSpan.FromMilliseconds(250));
                try
                {
                    await messages.Reader.WaitToReadAsync(wait.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                }
            }

            while (messages.Reader.TryRead(out var message))
            {
                var tab = tabs.FirstOrDefault(t => t.Page == message.Page);
                if (tab is null)
                {
                    continue;
                }

                switch (message)
                {
                    case FrameReady frame:
                        await manager.SendAsync(new FrameAck(frame.Page, frame.FrameId), cancellationToken);
                        break;
                    case LoadStateChanged { State: LoadState.Complete } load when load.Navigation == tab.Navigation:
                        tab.Loaded = true;
                        if (kill is { } k && tab.Index == 0 && k.CrashSeen && k.ReloadedAt is null)
                        {
                            kill = k with { ReloadedAt = _clock.Elapsed };
                        }

                        break;
                    case NavigationRequested requested when !tab.Loaded:
                        // A script navigation (a redirect by script) is followed, as a browser does.
                        tab.Navigation = new NavigationId(tab.Navigation.Value + 1);
                        await manager.SendAsync(new Navigate(tab.Page, tab.Navigation, requested.Url), cancellationToken);
                        break;
                    case NavigationFailed failed when failed.Navigation == tab.Navigation:
                        // Not a crash nor a hang: a site that is not reachable; the page stays until its next site. After the
                        // kill it still shows the page's new renderer answering.
                        tab.Loaded = true;
                        if (kill is { } kf && tab.Index == 0 && kf.CrashSeen && kf.ReloadedAt is null)
                        {
                            kill = kf with { ReloadedAt = _clock.Elapsed };
                        }

                        break;
                    case PageCrashed crashed:
                        var isKill = kill is { } kk && tab.Index == 0 && !kk.CrashSeen;
                        _events.Add(new SoakEvent(_clock.Elapsed, isKill ? "kill" : crashed.Reason == PageCrashReason.Unresponsive ? "hang" : "crash",
                            tab.Index + 1, tab.Site.Name, $"{crashed.Reason}: {crashed.Message}"));
                        if (kill is { } kc)
                        {
                            kill = tab.Index == 0 ? kc with { CrashSeen = true } : kc with { OthersCrashed = kc.OthersCrashed || kc.ReloadedAt is null };
                        }

                        // The crashed renderer answers no figures; the page goes on at once on its next site (a new renderer).
                        foreach (var id in _pendingMetrics.Where(p => p.Value.Tab == tab).Select(p => p.Key).ToList())
                        {
                            _pendingMetrics.Remove(id);
                        }

                        await NavigateAsync(manager, tab, cancellationToken);
                        break;
                    case PerformanceMetricsReported metrics when _pendingMetrics.Remove(metrics.RequestId, out var pending):
                        _samples[pending.Row] = _samples[pending.Row] with
                        {
                            ManagedHeapBytes = metrics.Process.ManagedHeapBytes, Gen2Collections = metrics.Process.Gen2Collections,
                        };
                        break;
                    case NewWindowRequested window:
                        await manager.SendAsync(new DeclineNewWindow(tab.Page, window.RequestId), cancellationToken);
                        break;
                    case JavaScriptDialogRequested dialog:
                        await manager.SendAsync(new JavaScriptDialogClosed(tab.Page, dialog.RequestId,
                            dialog.Kind is JavaScriptDialogKind.Alert or JavaScriptDialogKind.BeforeUnload), cancellationToken);
                        break;
                    case DownloadStarted download:
                        await manager.SendAsync(new CancelDownload(tab.Page, download.Download), cancellationToken);
                        break;
                    case FilePickerRequested picker:
                        await manager.SendAsync(new FilesChosen(tab.Page, picker.RequestId, []), cancellationToken);
                        break;
                }
            }

            var now = _clock.Elapsed;
            foreach (var tab in tabs)
            {
                if (!tab.Loaded && !tab.HangReported && now - tab.NavigatedAt > options.LoadTimeout)
                {
                    tab.HangReported = true;
                    _events.Add(new SoakEvent(now, "hang", tab.Index + 1, tab.Site.Name, $"no load event within {options.LoadTimeout.TotalSeconds:0} s"));
                }

                if (now - tab.NavigatedAt >= options.Dwell && (tab.Loaded || tab.HangReported))
                {
                    await NavigateAsync(manager, tab, cancellationToken);
                }
            }

            foreach (var (id, pending) in _pendingMetrics.Where(p => now - p.Value.Asked > 2 * options.Interval).ToList())
            {
                _pendingMetrics.Remove(id);
                _events.Add(new SoakEvent(now, "hang", pending.Tab.Index + 1, _samples[pending.Row].Site ?? "-",
                    $"no answer to GetPerformanceMetrics within {(2 * options.Interval).TotalSeconds:0} s"));
            }

            if (now >= nextSample)
            {
                nextSample = now + options.Interval;
                await SampleAsync(manager, tabs, now, cancellationToken);
            }

            // The kill waits for the first page's renderer (it may still start, or be started again after a crash).
            if (options.KillAt is { } killAt && kill is null && now >= killAt && manager.GetProcessId(tabs[0].Page) is { } victim)
            {
                try
                {
                    using var renderer = Process.GetProcessById(victim);
                    renderer.Kill(entireProcessTree: true);
                    kill = (now, tabs.Skip(1).ToDictionary(t => t.Index, t => manager.GetProcessId(t.Page)), victim, false, false, null);
                }
                catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
                {
                    // The renderer ended on its own just before (the manager has not reported it yet): the kill waits for
                    // the page's next renderer.
                }
            }

            if (kill is { } check && !killCheck.Done && (check.ReloadedAt is not null || now - check.At > KillVerdictLimit))
            {
                killCheck = JudgeKill(manager, tabs, check.Victim, check.CrashSeen, check.OthersCrashed, check.ReloadedAt, check.Others, now);
            }
        }

        return killCheck;
    }

    private KillCheck JudgeKill(RendererProcessManager manager, List<Tab> tabs, int? victim, bool crashSeen, bool othersCrashed,
        TimeSpan? reloadedAt, Dictionary<int, int?> others, TimeSpan now)
    {
        var verdict = Judge(victim, crashSeen, othersCrashed, reloadedAt, others,
            tabs.Skip(1).ToDictionary(t => t.Index, t => manager.GetProcessId(t.Page)), KillVerdictLimit);
        _events.Add(new SoakEvent(now, "kill-check", 1, tabs[0].Site.Name, (verdict.Passed ? "passed: " : "FAILED: ") + verdict.Detail));
        return verdict;
    }

    /// <summary>
    /// The verdict of the crash check: the killed renderer's page crashed and loaded again on a new renderer, and every other
    /// page that had a renderer at the kill kept it (the same process id before and after) without a crash in between.
    /// <paramref name="limit"/>: how long the check waited for the new load.
    /// </summary>
    internal static KillCheck Judge(int? victim, bool crashSeen, bool othersCrashed, TimeSpan? reloadedAt,
        IReadOnlyDictionary<int, int?> othersBefore, IReadOnlyDictionary<int, int?> othersAfter, TimeSpan limit)
    {
        if (victim is null)
        {
            return new KillCheck(true, false, "the first page had no renderer to kill");
        }

        // A page without a renderer at the kill (crashed before, its new one not started yet) is not hit by the kill.
        var changed = othersBefore.Where(pair => pair.Value is not null && othersAfter.GetValueOrDefault(pair.Key) != pair.Value)
            .Select(pair => pair.Key + 1).ToList();
        var problems = new List<string>();
        if (!crashSeen)
        {
            problems.Add("no PageCrashed for the killed renderer's page");
        }

        if (reloadedAt is null)
        {
            problems.Add($"the page did not load again within {limit.TotalSeconds:0} s");
        }

        if (othersCrashed)
        {
            problems.Add("another page crashed as well");
        }

        if (changed.Count > 0)
        {
            problems.Add($"the renderer of page {string.Join(", ", changed)} changed");
        }

        return problems.Count == 0
            ? new KillCheck(true, true, $"renderer {victim} killed: only page 1 crashed and loaded again, the other {othersBefore.Count} pages kept their renderers")
            : new KillCheck(true, false, $"renderer {victim} killed: {string.Join("; ", problems)}");
    }

    private async Task NavigateAsync(RendererProcessManager manager, Tab tab, CancellationToken cancellationToken)
    {
        tab.Site = sites[tab.Next % sites.Count];
        tab.Next++;
        tab.Navigation = new NavigationId(tab.Navigation.Value + 1);
        tab.NavigatedAt = _clock.Elapsed;
        tab.Loaded = false;
        tab.HangReported = false;
        await manager.SendAsync(new Navigate(tab.Page, tab.Navigation, tab.Site.Url), cancellationToken);
    }

    /// <summary>
    /// One sample: the resident set of the host, of each page's renderer (with the sandbox launcher above it, when there is
    /// one, as its process tree), of the network, GPU and media programs and the sum of the frame renderers (cross-site
    /// iframes); and a <see cref="GetPerformanceMetrics"/> per page, whose answer fills in its managed heap.
    /// </summary>
    private async Task SampleAsync(RendererProcessManager manager, List<Tab> tabs, TimeSpan now, CancellationToken cancellationToken)
    {
        var host = Environment.ProcessId;
        var all = ProcessMemory.Tree(host);
        var counted = new HashSet<int>();
        foreach (var tab in tabs)
        {
            if (manager.GetProcessId(tab.Page) is not { } pid)
            {
                continue;
            }

            var tree = ProcessMemory.Below(all, pid);
            counted.UnionWith(tree.Select(process => process.Pid));
            _samples.Add(new Sample(now, $"tab-{tab.Index + 1}", pid, tree.Sum(process => process.RssBytes), Site: tab.Site.Name));
            var request = _nextRequest++;
            _pendingMetrics[request] = (tab, now, _samples.Count - 1);
            await manager.SendAsync(new GetPerformanceMetrics(tab.Page, request), cancellationToken);
        }

        if (all.FirstOrDefault(process => process.Pid == host) is { } self)
        {
            _samples.Add(new Sample(now, "host", host, self.RssBytes, GC.GetTotalMemory(false), GC.CollectionCount(2)));
        }

        var frames = all.Where(process => !counted.Contains(process.Pid) && ProcessMemory.Kind(process.CommandLine) is "renderer" or "launcher").ToList();
        if (frames.Count > 0)
        {
            _samples.Add(new Sample(now, "frames", 0, frames.Sum(process => process.RssBytes)));
        }

        foreach (var helper in all.Where(process => ProcessMemory.Kind(process.CommandLine) is "network" or "gpu" or "media"))
        {
            _samples.Add(new Sample(now, ProcessMemory.Kind(helper.CommandLine), helper.Pid, helper.RssBytes));
        }
    }
}
