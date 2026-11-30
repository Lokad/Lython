# Performance against CPython

| Workload, warm execution | Input | Lython | CPython | Lython / CPython | Measurement |
| --- | --- | ---: | ---: | ---: | --- |
| Iterable-row CSV shipment, `RunAsync` | 2,048 records / 27,350 B | 2.04289–2.07681 ms | 1.93651–1.96239 ms | 1.041–1.072× | Diagnostic, [`8633debf8`](../benchmarks/results/2026-11-28-landed-runtime-cpython/README.md) |
| CSV helper and generator reduction, `RunAsync` | 2,048 records / 27,350 B | 1.99760–2.00408 ms | 1.99027–2.00561 ms | 0.996–1.007× | Near parity, earlier [`f231ce76a`](../benchmarks/results/2026-11-28-current-iterable-cpython/README.md) |
| Nested JSON summary, `RunAsync` | 2,048 records / 103,331 B | 0.65308–0.66108 ms | 0.67361–0.67902 ms | 0.962–0.981× | Earlier [`2ef73bd71`](../benchmarks/results/2026-11-28-current-cpython-regex-checkpoint/README.md) |
| File search, match at line one, `RunAsync` | 42,010 B | 0.06725–0.06781 ms | 0.05090–0.05093 ms | 1.320–1.332× | Earlier [`e78a95b1b`](../benchmarks/results/2026-11-28-current-mixed-cpython/README.md) |
| Compiled-pattern regex log search | 3,072 lines / 86,954 B | 2.67861–2.70232 ms | 0.95203–0.98192 ms | 2.728–2.838× | Diagnostic, [`8633debf8`](../benchmarks/results/2026-11-28-landed-runtime-cpython/README.md) |
| Module-level regex log search | 3,072 lines / 86,954 B | 2.88147–2.94182 ms | 1.58949–1.60682 ms | 1.793–1.851× | Diagnostic, [`8633debf8`](../benchmarks/results/2026-11-28-landed-runtime-cpython/README.md) |

Ratios divide Lython elapsed time by CPython elapsed time. A ratio above 1 means Lython
takes longer. Ranges pair the medians from two workers per engine. These are diagnostic
snapshots of the linked revisions. They use stock CPython 3.13.16 and .NET 11 RC3 on a quiet
four-vCPU Azure F4as_v7 running Ubuntu 24.04.4 on November 28, 2026 UTC.

Warm timing uses compiled code inside a running process. It includes applicable RAM-backed
I/O, verification and prior-result disposal. Lython uses a mediated host with shared
admission. CPython uses native file APIs with `-I -S -X utf8`. The regex rows use the
optional PythonRe 0.5.0 adapter. The linked results report process CPU separately and
include fixture reset and framing in that clock.

The explicit tuple-loop comparison is inconclusive at 22.70% spread between Lython workers.
On the measured file-search revision, an instrumented run attributes about 27 µs to the
mediated host and 16 µs to file verification.
[Tuple-loop results](../benchmarks/results/2026-11-28-post-record-comparison-cpython/README.md) ·
[File-search phases](../benchmarks/results/2026-11-28-first-line-host-boundary/README.md).

## Compilation and compile-to-result

| Workload | Input | Lython | CPython | Lython / CPython | Measurement |
| --- | --- | ---: | ---: | ---: | --- |
| Configuration edit, compile to result | 357 B source / 181 B input | 0.09458–0.09531 ms | 0.12166–0.12338 ms | 0.767–0.783× | Diagnostic, [`8633debf8`](../benchmarks/results/2026-11-28-landed-runtime-cpython/README.md) |
| Generated string and dictionary helpers, compile only | 48 definitions / 9,559 B source | 0.61425–0.61560 ms | 0.93274–0.93825 ms | 0.655–0.660× | Earlier [`83042273c`](../benchmarks/results/2026-11-28-short-frontend-cpython/README.md) |
| First-line file search, compile to result | 319 B source / 42,010 B input | 0.09550–0.09688 ms | 0.12091–0.12109 ms | 0.789–0.801× | Earlier [`83042273c`](../benchmarks/results/2026-11-28-short-frontend-cpython/README.md) |

Both boundaries use a running process and resident source. Compile-only timing includes
retirement of previous compiled storage. Compile-to-result adds execution, applicable I/O,
verification and cleanup.

## First embedded call

| Workload | Input | Lython, first embedded call | CPython, command line | Lython / CPython |
| --- | --- | ---: | ---: | ---: |
| First-line file search | 42,010 B | 151.42 ms | 32.75 ms | 4.62× |
| Configuration edit | 181 B | 168.08 ms | 32.15 ms | 5.23× |

This compares the two deployment paths. Lython runs inside a resident .NET host. Its clock
starts after the CLR and fixture are ready and includes first-use initialization and JIT,
compilation, execution, result checks and cleanup. CPython runs as a command, timed from
process launch through exit and pipe drain.

Ratios compare medians from separate quiet runs of the same workloads. The Lython medians
come from 12 calls per workload at `91376e90c` on November 30, 2026 UTC. The CPython 3.13.16
column uses the existing November 28 command-line measurements shown below.
[Lython first-call evidence](../benchmarks/results/2026-11-30-first-embedded-call-cpython/README.md) ·
[CPython command-line evidence](../benchmarks/results/2026-11-28-current-fresh-command-cpython/README.md).

<a id="fresh-process"></a>

## Process startup

| Workload | Input | Lython median | CPython median | Lython / CPython |
| --- | --- | ---: | ---: | ---: |
| First-line file search | 42,010 B | 237.20 ms | 32.75 ms | 7.24× |
| Configuration edit | 181 B | 251.91 ms | 32.15 ms | 7.83× |

The parent clock covers standalone launch through process exit and pipe drain. These seven
pairs per workload measure Lython `04159957a` and CPython 3.13.16 on November 28, 2026 UTC.
OS caches are warm. Lython runs first in each pair. Reply validation follows the timer.
[Startup results](../benchmarks/results/2026-11-28-current-fresh-command-cpython/README.md).

## Reproduction and evidence

Use the [benchmark commands](../benchmarks/README.md) and
[comparison protocol](../benchmarks/COMPARISON.md) to reproduce a run.
[Benchmark results](../benchmarks/results) preserve measured revisions, worker identities,
raw data and adverse observations. [Experiment history](../benchmarks/EXPERIMENTS.md)
records comparisons between Lython revisions and the decisions they informed.
