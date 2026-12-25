# Stage 1 performance

## Method

Before and after runs used isolated profiles and Release builds on Windows build 26300, an Intel Core i5-12500H with 16 logical processors exposed, SDK 11.0.101 and Windows Desktop Runtime 10.0.16. No debugger was attached to these runs. The historical 403.4 MiB working set and 4026 ms startup came from an unknown debugger and Hot Reload configuration and are separate observations.

An external stopwatch ran from process launch until the launcher reported a loaded window and Windows exposed its handle. This is a reproducible window-readiness approximation, separate from the app's first-render event. Both runs took one first sample using missing settings, ten warm runs with existing settings, and two 60-second idle samples. OS caches were not flushed. CPU is process CPU time divided by elapsed wall time and the number of logical processors. Memory and object counts are point samples. These are single-machine comparisons, and some background activity overlapped the test sessions.

| Metric | Before | After | Difference | Conditions |
| --- | ---: | ---: | ---: | --- |
| Controlled cold startup | Not measured | Not measured | — | Cache state uncontrolled |
| First launch | 3,239 ms | 3,023 ms | −216 ms | Missing settings, one sample each |
| Warm launch | 1,339 ms | 1,235 ms | −104 ms | Median of ten; ranges 1,138–3,198 ms and 1,189–1,547 ms |
| Immediate working set | 221.5 MiB | 220.7 MiB | −0.8 MiB | First loaded window |
| Dashboard idle working set | 313.8 MiB | 306.1 MiB | −7.7 MiB | After 60 seconds |
| Dashboard idle private bytes | 221.0 MiB | 224.9 MiB | +3.9 MiB | After 60 seconds |
| Tray idle working set | 223.7 MiB | 219.5 MiB | −4.2 MiB | After 60 seconds |
| Tray idle private bytes | 146.6 MiB | 145.0 MiB | −1.6 MiB | After 60 seconds |
| Dashboard idle CPU | 1.4661% | 0.9322% | −0.5339 percentage points | Machine-normalized, 60 seconds |
| Tray idle CPU | 0.3336% | 0.0033% | −0.3303 percentage points | Machine-normalized, 60 seconds |
| Graceful shutdown | 206.5 ms | 167 ms | −39.5 ms | Median of 12; ranges 149–261 ms and 160–193 ms |
| Dashboard idle threads / handles | 25 / 679 | 21 / 656 | −4 / −23 | After 60 seconds |
| Tray idle threads / handles | 23 / 663 | 23 / 660 | 0 / −3 | After 60 seconds |
| Dashboard idle GDI / USER objects | 36 / 42 | 32 / 37 | −4 / −5 | After 60 seconds |
| Managed heap, GC counts and allocation rate | Not measured | Not measured | — | No managed profiler trace collected |
| Navigation latency | Not measured | Not measured | — | UI commands were exercised without a per-route first-render measurement |

The after run issued 50 Chat/Dashboard round trips after visiting all six modules. Working set and private bytes at the resulting checkpoint were 320.1 MiB and 233.7 MiB, with 23 threads, 662 handles, 32 GDI objects and 38 USER objects. The before run visited each module once, so its 317.6 MiB checkpoint is not a matched navigation endurance sample. These points cannot establish a retained-object path or an absence of leaks.

## Findings and changes

- The orb's original animation started on Loaded and stopped on Unloaded. Minimizing could leave its clocks scheduled. The updated orb removes the clocks while hidden or minimized and caps its visible pulse at 24 frames per second.
- Chat previously placed an ordinary ItemsControl inside a ScrollViewer. Its template now uses a recycling VirtualizingStackPanel with pixel scrolling. Long-history allocation savings were not measured.
- A first-launch after profile logged cumulative milestones of 1,217 ms through Host build, 1,258 ms through Host start, 1,396 ms through settings, 1,556 ms through logging, and 1,561 ms through theme application. The app reported first content rendered at 2,246 ms from its internal monotonic origin. The separate external launch clock includes time before that origin. Archive maintenance was observed after readiness and took 20 ms on that sample; the startup difference cannot be assigned entirely to that scan.
- Diagnostics uses integer elapsed hours and seconds, gives small non-empty logs byte units, and requires observed file bytes for Active logging health. The original 0.0 KiB reading could have been numeric rounding. Its exact cause was not reproduced.

The Dashboard still exceeds the 200 MiB working-set target, and the first-launch approximation was 23 ms above the 3-second engineering target. The data does not show whether the remaining cost is primarily managed, graphics-related, or runtime caching. A managed and graphics trace under controlled conditions, debugger/Hot Reload comparisons, controlled cache runs, startup recovery and startup-mode timings, and a 15-minute visible and hidden endurance run remain pending. No forced GC or working-set manipulation was used.
