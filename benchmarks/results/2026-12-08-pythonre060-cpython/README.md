# PythonRe 0.6.0 log search on the quiet VM

Lython `9fcce5c7b` with signed PythonRe 0.6.0 ran against `887d83dbb` with
signed PythonRe 0.5.0 and stock CPython 3.13.16 on December 8, 2026 UTC.
The four-vCPU Azure F4as_v7 ran Ubuntu 24.04.4 LTS and .NET 11 RC3.
The catalog and CPython executable match the November 28 comparison.
[November 28 evidence](../2026-11-28-landed-runtime-cpython/README.md).

| Workload | Input | Lython with PythonRe 0.5.0 | Lython with PythonRe 0.6.0 | CPython | Lython change | Candidate / CPython |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Compiled-pattern regex log search | 86,954 B | 2.70299 ms | 2.50641 ms | 0.98622 ms | -7.27% | 2.541× |
| Module-level regex log search | 86,954 B | 2.99563 ms | 2.61893 ms | 1.54562 ms | -12.57% | 1.694× |
| Configuration edit control | 181 B | 0.06627 ms | 0.06635 ms | 0.06259 ms | +0.12% | 1.060× |

The two log workloads each scan 3,072 lines. All catalog cases passed output and file
verification with both frozen Lython images before timing. Each figure is the median of
seven rotated warm batches from one worker per engine. The highest IQR divided by median
was 2.2% in the measured lanes.

Timing covers public synchronous execution with compiled scripts in running processes,
including RAM-backed file I/O, output verification and previous-result disposal.
Fixture reset, compilation and process startup are outside the elapsed clock.
CPython uses `-I -S -X utf8` and native file I/O. Lython uses mediated I/O with shared admission.
The comparisons are diagnostic.

[Summary](summary.json) · [Raw receipts, verified catalog and image hashes](observations.tar.xz).
