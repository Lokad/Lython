# First embedded call against CPython

This archived experiment timed both workers' embedded calls. The current
deployment comparison uses this experiment's Lython embedded times and the
existing CPython command-line baseline. [Benchmark guide](../../../docs/BENCHMARKS.md#first-embedded-call).

Lython runtime `91376e90c` and stock CPython 3.13.16 ran on November 30, 2026 UTC
on a four-vCPU Azure F4as_v7 with Ubuntu 24.04.4 and .NET 11 RC3. The frozen
comparison workers include the archived timing patch. The workloads and goldens
match the previous standalone launch comparison.

## First embedded call

| Workload | Input | Lython median | CPython median | Ratio of medians | Paired ratio range |
| --- | --- | ---: | ---: | ---: | ---: |
| First-line file search | 42,010 B | 151.42 ms | 0.713 ms | 212.3× | 200.8–219.9× |
| Configuration edit | 181 B | 168.08 ms | 1.307 ms | 128.6× | 122.8–133.3× |

Each worker starts its own monotonic clock after runtime startup, catalog loading
and fixture staging. It runs one script without a previous guest invocation in
that process. The clock includes first-use initialization and JIT, compilation,
guest I/O, output and file checks, and code and result cleanup. It stops before
provenance hashing, reply serialization and process exit. The CPython worker clears
cached `json` modules used by the harness so the configuration script performs its
own first import. Other harness dependencies and OS caches stay resident.

## Process startup

| Workload | Lython median | CPython median | Ratio of medians | Paired ratio range |
| --- | ---: | ---: | ---: | ---: |
| First-line file search | 236.68 ms | 32.82 ms | 7.21× | 6.95–7.50× |
| Configuration edit | 249.82 ms | 32.87 ms | 7.60× | 7.50–7.85× |

The parent clock runs from process launch through exit and pipe drain on the same
invocations. Ratios divide Lython elapsed by CPython elapsed. Each workload has
12 pairs with Lython first, using RAM-backed fixtures. The shorter embedded clock
leaves a larger relative gap and places 151–168 ms within Lython's first compile
and run boundary. The clocks give aggregate latency across the measured stages.
[Previous startup snapshot](../2026-11-28-current-fresh-command-cpython/README.md).

Both quiet gates, all 48 timed launches and both independent goldens verify.
Workers joined and RAM fixtures were removed before persistent archival. The
frozen image contains 32 verified files. The focused Release suite passed 126
checks on Windows and Ubuntu WSL with .NET 11.

[Timing summary](summary.json) · [Worker identity](identity.json) ·
[Raw observations](observations.tar.xz) · [Patch and procedures](procedures.tar.xz) ·
[Terminal status](terminal-status.json).
