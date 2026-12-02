# Complete representative scripts

These ordinary Python jobs cover CSV conversion/filtering/aggregation, Unicode
text counting, newline-delimited JSON aggregation, and mediated directory/file
copying with a deterministic manifest. The file-search job adds a small predicate
helper and an early break inside a file context, with independently checked scan
count and retained matching line. They publish complete output files.
The uppercase-report job reads one bounded UTF-8 text file and publishes its
uppercase form, including full-case expansions. It reports the output's Python
character count; fixtures check exact report bytes independently.
The configuration-edit job loads JSON, edits a flag and retry count, appends one
path and writes the same file back. Independent goldens preserve Unicode and
untouched nested metadata at zero,16 and1,024 existing paths. Zero paths is a
metadata-only configuration, rather than an empty input file. Worker resets
restore the original input before every invocation, including in warm lanes.
The patch-generation job reads two UTF-8 source files, generates a unified diff
and writes the complete patch. Its empty,16-line and1,024-line fixtures contain
one known replacement between unique lines. Independent goldens construct the
exact context hunk from that edit; both engine workers check every output byte.
File-worker tests also cover compilation, compile-to-result and asynchronous replay.
The numeric-report job loads planned/actual JSON arrays, computes each total
once, and publishes count, totals and variance. Its integer and finite-float
fixtures contain 0, 64 or 4,096 values per array. `NumericReportTests` checks the
complete independent files through both APIs, two sequential runs sharing a
4 MiB allowance and cleanup returning that allowance to baseline.

`csv-validated-records.py` uses an ordinary keyword call to validate each CSV
record, rejecting negative amounts and explicit skips before returning a tuple.
The caller unpacks accepted records, aggregates them and writes a full CSV report.
The comparison catalog supplies empty, small and large fixtures with independent
goldens; file-worker checks cover replay and both execution APIs. This case adds
call/frame coverage without changing historical performance measurements.

Text reports explicitly use LF on Windows and Linux. Each run needs fresh input
files and a writable working directory; the file job creates its output directory.

`RepresentativeScriptTests` supplies independent fixtures and checks exact file
bytes at 0, 16 and 1,024 repetitions through synchronous and genuinely delayed
asynchronous hosts. Small cases borrow a 256 KiB shared allowance; finite 1,024-repeat
cases use 8 MiB for conservative in-execution retention. Shared-budget host batches
check reuse independently of CLR collection. Cancellation controls interrupt
real host reads. Publication controls pause each complete job's report write,
cancel it, and verify that the previous file bytes remain intact. The file job's
earlier successful binary copies remain published: atomic replacement is per
host operation, rather than a transaction over the whole job.
These tests complement retained-data, alias and preflight gates;
they do not qualify embedding latency or comparative performance.

Alias controls retain one CSV note, JSON kind or Unicode line across the complete
scan and source closure, collect before projection, and compare independent
report bytes. These alias controls share a 512 KiB allowance including compilation;
retaining all emitted values rejects under that allowance.
White-box CSV/JSON success/error controls check acquisition leases, parser storage
and funded escaped storage after abandonment. CSV source/parser storage owns its
shell and actual scratch capacities; emitted values stay charged to their execution owner. Field
growth preflights replacement overlap before allocating. A CSV body-conversion error leaves
the reader resumable and its scratch funded until private storage retirement or
batch cleanup. Caller-retained readers may resume within their execution lifetime.

Finite file controls copy four 8 KiB files when dropping buffers or retaining
the first, checking every output byte and an independent manifest. A larger
64-file retained-input case rejects before manifest publication under the same
256 KiB execution allowance. These different inputs do not isolate retention as
the cause: an uninterrupted dropped-buffer scan can also reject because its
guest storage stays conservatively batch-owned.

Sustained file controls use host-driven batches of four files under one 512 KiB
allowance including compilation: two batches ordinarily, 16 batches (64 files)
in stress coverage. Each complete manifest
and copied file is checked; disposing each result returns the balance to the
compiled-program baseline, and disposing the program returns it to zero.
These are containment controls, not additional timing lanes. Completed files
retained by the host use host-owned storage.

Protocol cancellation controls wrap CSV physical lines in a guest generator and
use a JSON `object_hook`. Cancellation occurs with a quoted CSV record pending
or a parent JSON object still parsing, through a specified mediated-output
checkpoint. Both modes report typed cancellation before a completed report is
published. These checks preserve the separate native-cleanup/ownership contract;
they do not establish a general cancellation-latency or host SLO guarantee.

Check the same source and fixtures with an installed CPython:

```powershell
python tools/verify-representative-scripts.py --output-dir <new-receipt-directory>
```

The driver preserves run files, source/fixture/output hashes and Python identity.
It checks input-only files for changes and compares all declared output bytes,
including in-place outputs. It normalizes standard-output text line endings.
This correctness check gives each child a 10-second deadline. The comparison
harness stages identical file fixtures and
validates complete output bytes in both workers; its measured boundaries and
remaining timing qualification are described in [COMPARISON.md](../COMPARISON.md).
