# Soak run: the first runs with 8 pages (#1465)

The first runs of the soak tool (`tests/ManagedWebEngine.Soak`, CLAUDE.md "Soak run"): 8 pages out of process, each going
through the four local test pages and the 14 sites of `tests/real-sites.txt`, 60 s per site, a sample every 20 s, warm-up
5 min, threshold 50 MB/h. The ticket names 8 pages for 2 h as an example; the agent session that built the tool has at most
two hours in all, so the runs here are 30 min and 20 min. The 2 h run is the same command with `--minutes 120`.

## Where it ran

- **Engine:** `main` at `20602b5e5` ("PR 49 Review 2026-12-26 11:12: 2 tickets"), the soak tool on top of it (no engine code changed).
- **Machine:** the agent container: 2 CPUs, a cgroup memory limit of **2 GiB** (`/sys/fs/cgroup/memory.max`), network on,
  no user namespaces (renderers and network process under the seccomp filter only).
- **Run 1** (30 min): `--tabs 8 --minutes 30 --interval-seconds 20 --warmup-minutes 5`. It ran beside builds and test runs
  of the same session (load average about 10 on 2 CPUs), so its hang counts are inflated; its results are below for
  comparison only.
- **Run 2** (20 min), with nothing else on the machine: `dotnet run --project tests/ManagedWebEngine.Soak -c Release --
  tests/real-sites.txt artifacts/soak --tabs 8 --minutes 20 --interval-seconds 20 --dwell-seconds 60 --warmup-minutes 5`.
  Its report, chart and CSV files: [`soak-first-run/`](soak-first-run/report.md) ([chart](soak-first-run/memory.svg)).

## Results

| | Run 1 (30 min, under load) | Run 2 (20 min) |
|---|---:|---:|
| Samples | 923 | 602 |
| Renderers killed by the container's OOM killer (`exit code 137`, `oom_kill` of `memory.events`) | 6 | 5 |
| Renderers ended by the heartbeat (`Unresponsive`, 10 s) | 9 | 6 |
| Navigations without a load event within 60 s | 67 | 24 |
| Figures (`GetPerformanceMetrics`) not answered within 40 s | 54 | 18 |
| Leak suspects (steady growth: > 50 MB/h, R² ≥ 0.5, at least 10 min after the warm-up) | host | host |
| Crash check | failed (page 8's renderer ended by the heartbeat 21 s after the kill) | failed, falsely (see below) |

Both runs are rated here with the growth rule of the final tool (warm-up per process, R² ≥ 0.5, a series rated only when it covers at least 10 min after its warm-up), computed again from their `samples.csv`. The `report.md` in `soak-first-run/` was written by an earlier version of the tool, which rated series of 3 samples and so also named tab-4 and tab-8 as suspects.

### Leak suspects

1. **The host process grows steadily in both runs**: 165 MB/h (R² 0.64) and 241 MB/h (R² 0.66); in run 2 from 59 MB to
   143 MB resident in 19 min, and its managed heap (`GC.GetTotalMemory`) from 2 MB to 71 MB along with it. The host holds
   only the `RendererProcessManager` and the soak tool, which keeps about 600 small sample records, so the growth is most
   likely in the process manager (per-page state, frames of remote frames, metrics gatherings). Next step: a heap dump
   (`dotnet-gcdump`) of the host after an hour. Follow-up ticket.
2. **Renderers that climb steeply for a few minutes**: tab-4 (6431 MB/h over 6 samples and 3285 MB/h over 18 samples,
   R² 0.55 and 0.63) and tab-8 (98 → 398 MB in 40 s while loading vandle) in run 2, tab-2 (1389 MB/h over 26 samples, R²
   0.51) in run 1. These series cover less than 10 min after their warm-up, because the renderers were ended (OOM,
   heartbeat) or started late; that is the loading of a site or two, not yet steady growth, so the tool does not rate them.
   Most renderer series go up and down by 100 to 400 MB between sites (R² below 0.3). A 2 h run on a machine with more
   memory says whether the renderers grow over hours.
3. **Frame renderers** (cross-site iframes, summed): 32 MB to 158 MB in run 2, but not steady (R² 0.11). Not a suspect yet.
4. **The network process** stays flat (10.5 MB/h, R² 0.00; 88 to 103 MB).

### Crashes and hangs

- Every renderer crash (`exit code 137`) in both runs is the container's OOM killer: 8 renderers at 150 to 500 MB each, the
  network process, the host and the frame renderers do not fit into 2 GiB (`oom_kill` went from 0 to 6 in run 1 and to 11
  after run 2). Only the killed page crashed each time; the others went on. The pages killed showed proxypass (3 times),
  wordpress-news, orf and local-animations in run 1, heise (twice), wordpress-news, hacker-news and nodus in run 2 (the OOM
  killer picks the largest process, not necessarily the one that grew last).
- The heartbeat ended 6 renderers in run 2 (heise twice, proxypass three times, timelane): the renderer thread did not answer
  for 10 s on 2 CPUs shared by 8 renderers.
- 24 navigations had no load event within 60 s (mostly wikipedia, github, heise, orf, microsoft-learn and wordpress-news on
  2 CPUs); the local pages always loaded.

### Crash check

- The kill of page 1's renderer hit only page 1 in both runs: it crashed with `PageCrashed` (`Exited`), loaded again on a
  new renderer on its next site, and no other page crashed because of it.
- Run 1 failed the check: page 8's renderer was ended by the heartbeat 21 s after the kill (hung on timelane, under the
  load of the parallel builds). The check counts every crash in its window, also unrelated ones.
- Run 2 failed falsely: page 3's renderer had been ended by the heartbeat 46 s before the kill and was started again on
  its next site after the kill, which the check counted as a changed renderer. Fixed in the tool afterwards: only pages that
  had a renderer at the kill count. Also changed afterwards: a crashed page goes on at once on its next site (before, it
  waited for the end of its dwell time), and the check waits the load timeout plus 60 s for its new load (before, a fixed
  120 s). The short whole run of `tests/ManagedWebEngine.Soak.Tests` (two pages, local pages) passes the check every time;
  the long runs were not repeated with the final tool.

## Follow-up points

- The host's growth (point 1): find what the process manager keeps per page or per message.
- A 2 h run with 8 pages on a machine with at least 4 GiB, so the OOM killer does not end the renderers and the renderer
  series get long enough to rate.
- The memory of a renderer on a real site (150 to 500 MB) against the memory limit (`RendererProcessOptions.MemoryLimitBytes`)
  the hosts set.
