# Soak run

8 pages out of process, 20.0 min of 20 min, a sample every 20 s, 60 s per site, warm-up 5 min per process, threshold 50 MB/h.

## Verdict

4 leak suspect(s): host (241.2 MB/h), tab-4 (6431.3 MB/h), tab-4 (3284.8 MB/h), tab-8 (26796.4 MB/h).

Crash check: FAILED: renderer 10638 killed: the renderer of page 3 changed.

## Growth per process after its warm-up

A leak suspect grows faster than the threshold with R² of at least 0.5 (steady growth).

| Process | PID | Samples | First MB | Last MB | MB/h | R² | Leak suspect |
|---|---:|---:|---:|---:|---:|---:|---|
| host | 9597 | 45 | 95.6 | 150.1 | 241.2 | 0.66 | **yes** |
| frames | - | 24 | 31.6 | 157.6 | 243.1 | 0.11 | no |
| network | 9625 | 45 | 87.7 | 102.9 | 10.5 | 0.00 | no |
| tab-1 | 9650 | 14 | 489.4 | 736.1 | -76.4 | 0.00 | no |
| tab-3 | 9648 | 12 | 390.9 | 198.1 | -5281.3 | 0.30 | no |
| tab-4 | 9658 | 6 | 119.2 | 205.9 | 6431.3 | 0.55 | **yes** |
| tab-5 | 9673 | 35 | 373.7 | 310.4 | 1213.9 | 0.24 | no |
| tab-6 | 9681 | 27 | 329.7 | 392.4 | 984.2 | 0.26 | no |
| tab-7 | 9690 | 37 | 217.0 | 183.3 | 344.1 | 0.02 | no |
| tab-8 | 9701 | 25 | 168.6 | 288.2 | 2281.2 | 0.36 | no |
| tab-4 | 10477 | 18 | 227.6 | 415.1 | 3284.8 | 0.63 | **yes** |
| tab-3 | 10644 | 15 | 392.3 | 451.6 | 1250.6 | 0.16 | no |
| tab-2 | 10844 | 9 | 172.3 | 204.8 | -277.4 | 0.03 | no |
| tab-8 | 11040 | 3 | 98.3 | 398.1 | 26796.4 | 0.93 | **yes** |

## Crashes and hangs

| Time | Kind | Page | Site | Detail |
|---|---|---:|---|---|
| 00:01:00 | hang | 3 | wikipedia | no load event within 60 s |
| 00:01:00 | hang | 4 | microsoft-learn | no load event within 60 s |
| 00:01:00 | hang | 5 | wordpress-news | no load event within 60 s |
| 00:01:00 | hang | 3 | wikipedia | no answer to GetPerformanceMetrics within 40 s |
| 00:01:20 | hang | 3 | wikipedia | no answer to GetPerformanceMetrics within 40 s |
| 00:01:40 | hang | 3 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:02:00 | hang | 3 | github | no load event within 60 s |
| 00:02:00 | hang | 4 | heise | no load event within 60 s |
| 00:02:00 | hang | 3 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:03:00 | hang | 2 | wikipedia | no load event within 60 s |
| 00:03:00 | hang | 4 | orf | no load event within 60 s |
| 00:04:00 | hang | 2 | github | no load event within 60 s |
| 00:05:00 | hang | 1 | wikipedia | no load event within 60 s |
| 00:05:09 | hang | 2 | heise | Unresponsive: The renderer process did not respond for 10 s and was ended. |
| 00:06:00 | hang | 1 | github | no load event within 60 s |
| 00:07:16 | hang | 4 | proxypass | Unresponsive: The renderer process did not respond for 10 s and was ended. |
| 00:09:01 | hang | 8 | github | no load event within 60 s |
| 00:09:02 | hang | 8 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:09:14 | hang | 3 | proxypass | Unresponsive: The renderer process did not respond for 10 s and was ended. |
| 00:09:22 | hang | 8 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:09:56 | crash | 1 | wordpress-news | Exited: The renderer process ended unexpectedly (exit code 137). |
| 00:10:01 | hang | 8 | microsoft-learn | no load event within 60 s |
| 00:10:01 | kill | 1 | hacker-news | Exited: The renderer process ended unexpectedly (exit code 137). |
| 00:11:01 | hang | 7 | github | no load event within 60 s |
| 00:11:01 | hang | 8 | heise | no load event within 60 s |
| 00:11:02 | hang | 8 | heise | no answer to GetPerformanceMetrics within 40 s |
| 00:11:02 | hang | 7 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:11:10 | kill-check | 1 | reddit | FAILED: renderer 10638 killed: the renderer of page 3 changed |
| 00:11:19 | hang | 2 | proxypass | Unresponsive: The renderer process did not respond for 10 s and was ended. |
| 00:12:43 | hang | 6 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:13:01 | hang | 6 | github | no load event within 60 s |
| 00:13:01 | hang | 7 | heise | no load event within 60 s |
| 00:13:03 | hang | 7 | heise | no answer to GetPerformanceMetrics within 40 s |
| 00:13:03 | hang | 6 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:13:23 | hang | 6 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:13:23 | hang | 7 | heise | no answer to GetPerformanceMetrics within 40 s |
| 00:13:35 | crash | 8 | hacker-news | Exited: The renderer process ended unexpectedly (exit code 137). |
| 00:13:43 | hang | 6 | microsoft-learn | no answer to GetPerformanceMetrics within 40 s |
| 00:14:01 | hang | 5 | wikipedia | no load event within 60 s |
| 00:14:01 | hang | 6 | microsoft-learn | no load event within 60 s |
| 00:14:01 | hang | 7 | orf | no load event within 60 s |
| 00:14:15 | crash | 1 | nodus | Exited: The renderer process ended unexpectedly (exit code 137). |
| 00:14:20 | crash | 6 | heise | Exited: The renderer process ended unexpectedly (exit code 137). |
| 00:15:01 | hang | 5 | github | no load event within 60 s |
| 00:15:23 | hang | 5 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:16:01 | hang | 5 | microsoft-learn | no load event within 60 s |
| 00:16:49 | crash | 5 | heise | Exited: The renderer process ended unexpectedly (exit code 137). |
| 00:17:01 | hang | 4 | wikipedia | no load event within 60 s |
| 00:17:24 | hang | 5 | heise | no answer to GetPerformanceMetrics within 40 s |
| 00:17:26 | hang | 7 | timelane | Unresponsive: The renderer process did not respond for 10 s and was ended. |
| 00:18:01 | hang | 4 | github | no load event within 60 s |
| 00:18:04 | hang | 7 | timelane | no answer to GetPerformanceMetrics within 40 s |
| 00:18:24 | hang | 4 | github | no answer to GetPerformanceMetrics within 40 s |
| 00:19:01 | hang | 4 | microsoft-learn | no load event within 60 s |
| 00:19:18 | hang | 4 | heise | Unresponsive: The renderer process did not respond for 10 s and was ended. |

## Memory

![Resident set per process](memory.svg)

Every sample: `samples.csv`; the events: `events.csv`.
