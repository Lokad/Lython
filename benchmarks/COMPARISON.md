# Benchmark methods and comparison contract

The authoritative performance summary is [BENCHMARKS.md](../docs/BENCHMARKS.md).
This document describes the existing tools and qualification rules; it is not
an up-to-date timing baseline. Historical profiles, rejected optimizations and
candidate narratives are preserved in [EXPERIMENTS.md](EXPERIMENTS.md), with their
original evidence links and exclusions. Specification version **6** applies to
the declared milestone collections. Worker protocol **2** excludes fixture reset/
staging from persistent execution clocks. Protocol1 included it; mixed workers are
rejected. Historical results retain their original boundary. The
[component diagnostic](results/2026-11-03-comparison-boundary-diagnostic/README.md)
records why this measurement correction was needed; it is not a runtime speedup.

The governed-memory worker uses one shared unbounded allowance. Compiled caches
stay charged until worker exit. Previous results are relinquished before the next
invocation; the final result stays alive through response hashing and writing.
Per-invocation compilation disposal is inside the compile-run timer. Earlier
compile-only objects are disposed during the batch, while the final compiled
artifact remains cached outside the timer. Final response/cached-code cleanup is
outside timing. Worker identity records this ownership boundary. Historical
measurements predating this change retain their original boundary and do not
describe the current worker. Current shared admission, cancellation and managed stack protection remain active; there are no independent execution/projection caps.

CPython replaces the previous output payload after its next invocation returns;
the preceding response payload is cleared during request preparation outside the
clock. Lython relinquishes its previous public result before invoking again,
inside the clock. CPython also retains its final local code reference, while
Lython disposes each compile-run script inside timing. These existing lifetime
boundaries differ; the comparison does not establish equal live memory or cleanup
cost. The final response payload remains available through serialization. A
successful Lython worker exit also requires its shared reservation balance to
return to zero after result and cached-compilation disposal, outside timing.

File jobs perform matched fixture reset before every invocation, outside the
reported execution clock, and include complete output verification inside it. The
Lython host uses ordinary FileStream flush/close, efficient byte reads/appends,
and path authorization plus cooperative admission/cancellation. CPython uses
ordinary buffered file operations. These integration costs belong to the public
boundary; sparse guest CPU samples cannot isolate their elapsed contribution.

## Short improvement rounds

Build the old and candidate benchmark workers in Release before timing. The
short command uses one identical case in old Lython, candidate
Lython and isolated CPython, with fresh state, ordinary limits/GC, complete
golden-output checks, active warmup, stable calibration and seven rotating-order
batches. It records every response and loaded worker identity, and checks all
DLLs in both worker images before launch and after shutdown. Its table reports
per-job medians and interpolated IQR/median; no confidence interval or certified
multiplier is claimed. The default `--lane warm` reuses compiled code and excludes
compilation. `--lane compile-run` compiles a fresh code object and executes it once
per timed job in the already-running worker, including Lython's temporary
compilation disposal. Both modes include invocation setup, actual guest file I/O and complete
output-byte checks; fixture reset/staging is excluded symmetrically. Transport and response hashing remain outside
the worker timer. Record these boundaries separately; never add unrelated medians
to infer first-result latency. Compile-only and process startup remain separate.
The fresh compile-run mode does not use identical-script caching as its result.

`--lane warm-async` is a short diagnostic of Lython's public `RunAsync` API with
the comparison host's completed operations. It reuses code and includes invocation
setup, startup-worker dispatch, execution, output checks and prior-result
cleanup. CPython executes the same ordinary warm job; no guest async syntax or
artificial I/O delay is introduced. Initial verification uses the ordinary path;
every async warmup/calibration/measured invocation must also match the complete
golden result. Keep this API boundary separate from `warm` (`Run`) and from real
suspending-I/O correctness/throughput. Milestone collection lanes are unchanged.

```text
<dotnet> <candidate-benchmark.dll> --compare micro --catalog <catalog.json>
  --dotnet <absolute-dotnet> --baseline-worker <old-benchmark.dll>
  --python <absolute-python> --python-worker <cpython-worker.py>
  --out <new-micro.json> [--case <id>] [--lane warm|warm-async|compile-run|compile]
```

The default case is `loops.integer.large`. Select an existing case explicitly
when testing another hypothesis. Collection has a 28-second deadline. On the VM,
enforce the complete **45-second hard limit**, including owned-worker cleanup,
with a dedicated systemd service using `RuntimeMaxSec=45`, `TimeoutStopSec=0`
and `KillMode=control-group`.
[run-micro-linux.sh](run-micro-linux.sh) supplies the shared VM lease. Prepare
and verify the catalog before collection. Use the `representative` catalog for
`scripts.*` file jobs. Supply absolute paths for both frozen worker DLLs, the
verified catalog and the CPython worker script.
Choose a new output directory for each observation. The launcher creates it
after acquiring the lease and rejects existing directories to preserve receipts.

```text
run-micro-linux.sh <dotnet> <python> <baseline-worker.dll> <candidate-worker.dll>
  <catalog.json> <cpython-worker.py> <new-output-directory> <shared-lock-file>
  [case-id] [lane]
```

Only the selected job is timed. The supervisor disables its tiered compilation
and each worker removes that override.

Workers alternate through at least two seconds each of active timed warmup.
Calibration targets batches of at least 100 ms and requires three consecutive
fixed-count batches within a 1.15 largest-to-smallest duration ratio. Both
Lython workers use the same fixed invocation count for the seven measured
rounds. CPython uses its own fixed count. The receipt preserves all attempts.
Exit 3 marks an inconclusive diagnostic when warmup or calibration exhausts its cap,
measured IQR exceeds 15% of the median, or the early and late median rates
differ by more than a factor of 1.15. Keep these receipts and perform any
confirmation as a separate observation.

The `compile` micro lane uses the workers' existing compilation-only operation.
Untimed verification still executes the complete script and validates output
files. Timed batches compile/validate and replace prior compiled results without
executing them; their output hashes must be absent. Keep these measurements
separate from fresh compile/run and process startup.
Build, test and transfer beforehand; preserve partial/failed receipts. Never
overwrite a receipt or automatically repeat a noisy diagnostic to pick a winner.

Use one existing representative case per development command. Keep compilation,
warm execution and suspended-I/O correctness as separate questions; run semantic,
admission and lifetime regressions outside the timer. Avoid private comparison
harnesses with fixed large batches across several file workloads: setup, warmup,
verification and cleanup can dominate the complete deadline even when measured
batches look short. A partial receipt is useful evidence, not a qualified gain.

The primary run has a hard **10-minute wall budget per lane**, including
preparation, verification, noise waits, retries and worker cleanup. Build and
install toolchains beforehand; render reports offline afterward. Four lanes
therefore consume at most **40 minutes** of VM collection. Policy v1's full
131-case run was stopped because its sampling schedule took hours per lane;
its partial evidence is retained separately and is not mixed with the current profile.

The quick profile selects **12 workloads plus two controls** before timing:
integer loops at medium/large scale, keyword calls, stable sort, tuple-key
dictionaries, generator drain, supplementary Unicode scanning, ASCII text
pipeline, JSON roundtrip, retained CSV rows, XML selection and zlib. The full
catalog remains a correctness suite. Use `--compare list --profile full` to see
its current coverage. The smaller baseline cannot establish broad scaling or
coverage of every supported library.

The `core-loop` profile zooms into one basic integer reduction at 256, 2,048 and
16,384 iterations, plus the empty/tiny controls. It uses the existing identical
source and independent scalar checksum goldens, so output remains small across
sizes. Public invocation overhead remains timed. This profile is intended to
separate fixed entry cost from scaling, before profiling the implementation.

The primary question is how long the same supported Python job takes through a
warm public Lython invocation and a warm CPython invocation on the same machine.
The existing BenchmarkDotNet classes remain useful for managed allocation and
local regression diagnostics. They do not provide a CPython comparison.
The BenchmarkDotNet toolchain is pinned to 0.16.0-preview.2 for .NET 11 support.

## Reference profile

### Complete file scripts

The `representative` catalog includes the existing CSV, text, JSON-lines, file,
search, uppercase and configuration jobs, plus four single-expression `-helpers`
variants and CSV aggregation with a branching, mutating `-functions` helper.
`csv-validated-records` validates five records per input block through a keyword
call with a keyword-only default, two early exits and a tuple result/unpack. It
rejects both negative amounts and explicitly skipped positive records, aggregates
the three accepted rows and writes a complete CSV report. Its ordinary call/frame
coverage complements the closed-return helpers; adding it does not refresh older
timing tables or certify a performance gain. Each
variant adds one ordinary annotated helper to the corresponding CSV, text,
JSON-lines or file-manifest job, preserving its independent output/file goldens.
Integer/finite-float numeric reports add planned/actual JSON arrays and two
ordinary totals, with count and variance written back to JSON. These cases have
0, 64 and 4,096 values per array. `report-render` reads JSON records and uses an
ordinary helper to write Markdown rows with Unicode string truncation/alignment
and grouped integer formatting. Its three scales contain 0, 48 and 3,072 records;
all stdout and report bytes are checked. The other catalog scripts have 0, 16 and 1,024
fixture repeats. It reuses the existing
workers and verifier; it does not establish a timed baseline. Generate it with:

```text
dotnet <benchmark.dll> --compare list --profile representative --out <catalog.json>
```

File fixtures declare bounded canonical-base64 input maps and independent output
goldens. Both engines use actual disk files in a supervisor-owned temporary cwd.
Every execution resets/stages its inputs, then checks all declared output bytes
and rejects unexpected files. **Reset/staging is outside both persistent
execution clocks; actual guest I/O and byte checks remain inside**. File-digest
encoding, transport and hashing stay outside. Compilation-only batches do not execute or stage files. Fresh-process
timing additionally includes directory creation and launch. Parent-owned directory
cleanup follows pipe drain and exit, outside the sample but inside the group deadline.
The parent removes its directory after normal exit, faults or cancellation;
workers never create an unowned temporary root. Sources are unchanged and host
effects in Lython remain mediated through the fixture host, including ranged reads.

The reference is launched with `-I -S -X utf8` for catalogs containing file jobs,
matching Lython's default UTF-8 text contract on Windows and Linux. Pure catalogs
retain `-I -S`. Worker identities and receipts retain the actual flags and cwd;
qualification still requires a matching frozen machine/reference profile and
all existing eligibility checks. A local correctness/timer smoke does not qualify
comparative timings. Old workers without file-digest support cannot be used as
successful file-job baselines.

The legacy identity phrase `no forced GC` describes the benchmark adapter's
between-sample policy. The current governed runtime returns allowance when
explicit ownership ends, independently of CLR collection, and forces no collections.
Historical measurements retain the runtime and reclamation policy of their named
revisions.

Successful responses include a separate file SHA-256 alongside stdout SHA-256:
32-bit big-endian file count, then each ordinal UTF-16-sorted path's UTF-8 length
and bytes, followed by content length and bytes. Missing, wrong-length,
equal-length-but-wrong or extra output files cannot become timing samples.

### Pinned milestone toolchains

The first reference is independently built **CPython 3.13.16**, Linux x86_64,
ordinary GIL-enabled Release, with **PGO and LTO**, no debug build and no
experimental JIT. Both engines run on the same dedicated Linux VM, initially
with its normal four-core topology and ordinary GC behavior. Native library
measurements record their underlying implementations and versions separately.

The current .NET 11 profile uses **SDK 11.0.100-rc.3.26522.148 / runtime
11.0.0-rc.3.26522.148** (RC3), ordinary Release builds. `global.json` pins that
SDK exactly. Qualification schema 2 verifies the declared `dotnet.sdk`,
`runtime` (Environment.Version), `runtimeDescription`, `tfm` and
`frameworkVersion` against actual producers, workers and runtime configuration.
It accepts explicit net10.0 or net11.0 profiles; it does not certify schema-1
historical evidence as current measurements. The old **SDK 10.0.401 / runtime
10.0.12** profile remains the historical .NET 10 reference.
Record .NET GC mode, tiering/PGO, environment overrides and visible CPU
count. Do not force collections or disable CPython cyclic GC during timing.

`prepare-reference-linux.sh` is an explicit, untimed setup command. It downloads
these pinned archives, verifies their published hashes, installs under the
chosen toolchain directory and writes a receipt containing actual executable
hashes, build configuration, flags, versions and native library identities.
It does not modify shell profiles or install third-party Python packages.

```bash
bash benchmarks/prepare-reference-linux.sh --install-build-dependencies
```

The optional flag installs compiler/library prerequisites using passwordless
sudo. Omit it when dependencies are already installed. Use `--root /absolute/path`
to select a different toolchain directory. The default is
`$HOME/lython-bench-toolchains`; the pinned Python executable is
`cpython/3.13.16/bin/python3.13` and the SDK launcher is
`dotnet/11.0.100-rc.3.26522.148/dotnet` under that directory. The new receipt is
`toolchains-net11.json`; existing .NET 10 toolchains/receipts are preserved.
Installation/build logs and receipts are local artifacts.
The private Python bin directory also exposes `python` for CLI checks; put that
directory on the test PATH explicitly. System Python and shell profiles stay untouched.

- Python source archive SHA-256:
  `f4b1bfb3c79b5bb11b8d228a12504163b4c0dab4d679828d8f5f26b6cb6ab35d`.
  [Official release and checksums](https://www.python.org/downloads/release/python-31316/).
- SDK archive SHA-512:
  `77ef603622f0632ce59fc631871c9d0ec0c7402399837c659ead5b6fc7ea898f7f64a2632ecdc8d3330e608307416a36bff90a4d10179210489676167b9b80da`.
  [Microsoft release metadata](https://builds.dotnet.microsoft.com/dotnet/release-metadata/11.0/releases.json).
- Python's optimized-build guidance recommends PGO and LTO; the preparation
  script retains the ordinary interpreter configuration around those options.
  [Python build options](https://docs.python.org/3.13/using/configure.html#performance-options).

Launch the explicitly supplied Python executable with **`-I -S`**. Record its
effective isolation/no-site flags, paths and build properties. Isolated mode
ignores PYTHON environment variables, including PYTHONHASHSEED. Input generation
uses a fixed fixture seed; the primary profile does not claim a fixed runtime
hash seed. At least three independent worker sessions expose hash/layout and
startup variability. A controlled hash-seed profile would be a separate campaign.
[Python isolation](https://docs.python.org/3.13/using/cmdline.html#cmdoption-I).

## Timed lanes

| Lane | Lython | CPython | Boundary |
| --- | --- | --- | --- |
| Warm invocation, primary | Reuse `LythonCompiledScript`, public synchronous `Run` | Reuse `compile(..., 'exec')`, `exec` into a fresh namespace | Per-invocation setup, shared script, bounded capture, result extraction and cheap success/output verification |
| Compile and run, secondary | Compile and invoke on a warm worker | Compile and execute on a warm worker | Both compilation and the complete invocation boundary |
| Compilation, diagnostic | Successful `LythonEngine.Compile` | Successful `compile` | Compilation, validity check and consumption of the compiled object; execute during untimed validation |
| Embedded Lython vs. CPython command | First compilation and execution in a ready .NET worker | Launch Python worker, compile and execute once | Lython's worker clock after fixture staging. CPython's parent clock from launch through exit and pipe drain. |
| Fresh process, secondary | Launch .NET worker, load library, compile and run once | Launch Python worker, compile and execute once | Parent-observed launch through complete result/stderr drain and process exit, for both engines |

Warm lanes use persistent workers and clocks inside those workers. Source/input
transport, framing, JSON artifact serialization and the full semantic comparator
stay outside timing. Lython's public global ingress, contained execution and
public output/return projection stay inside. Its dedicated-stack execution
machinery is part of that public invocation. CPython's fresh namespace and text
capture setup stay inside too. These are different implementations of the
declared boundary, not a measurement of instruction dispatch alone.

Use the same ordinary Python source with bounded `print` output in both engines;
do not use Lython's top-level return extension. Immutable fixture templates and
compiled code may be reused. Copy mutable guest input state and create fresh globals
on every invocation inside the timer. Disk fixture reset/staging is excluded;
its full elapsed cost still counts toward wall deadlines. Do not reuse modified lists/dictionaries,
memoized results or a exhausted iterator. Import statements remain at their
shared source positions; both runtimes may retain natural module caches.
Do not purge CPython's sys.modules or impose artificial containment on it.

Full outputs are semantically validated before and after warmup, with independent
expected values where practical. Every measured invocation checks success and
complete bounded output against the validated lane-specific expected output.
Perform those cheap checks inside each timer and record completed invocations.
Compilation-only batches retain/consume their successful compiled result.
Output differences in deliberately formatting-sensitive jobs are mismatches;
do not normalize away type, precision, order or encoding errors.

Fresh-process runs naturally reuse OS file caches. They do not claim cold storage.
Keep startup, compilation and warm tables separate. Empty/tiny controls expose
overhead and are never subtracted from another result. Async execution uses the
separately declared warm-async profile; Python async syntax is outside this campaign.

## Limits and correctness

Keep the shared governed-memory ownership, allocation preflights and managed stack
protection active. Lython's execution-time authority is the supplied host token.
The persistent worker checks its token between invocations; it currently invokes
scripts with the default token, so interruption inside a script relies on the
external process supervisor. The worker uses its declared shared
unbounded allowance; the runtime has no independent projection/collection/output
ceilings, host-call quota or instruction fuel. The pure benchmark host grants no
filesystem, network, subprocess, stdin or local-import capabilities. Representative
file workloads use their separately declared mediated host profile. Benchmark
capture/protocol bounds belong to the tools and do not add ambient capabilities.

CPython has no equivalent in-process governor. Disclose that distinction; the
same external finite watchdog bounds both workers without claiming equivalent
containment. The driver must kill and reap only its own worker processes on
protocol failure or timeout, and preserve completed checkpoint rows.

Classify every case before timing as **Equivalent**, **Unsupported**, **Mismatch**,
**BudgetDenied** or **Failure**. Errors and denials never count as fast results.
Validate complete values, integer/boolean types, counts, order and materialization.
Preserve exact integer precision. Any floating tolerance must be declared in the
case specification before timing; formatted text and bytes require exact equality.

The initial catalog covers loops/arithmetic, calls/classes/closures, lists/tuples,
dictionaries/sets, comprehensions/generators/itertools, ASCII/BMP/supplementary
strings, JSON, CSV with memory streams, collections and small library pipelines.
Compression is a separate library category. Include random Unicode indexing,
retaining/discarding contrasts and controls, with family-specific geometric
small/medium/large scales that fit normal budgets. Freeze actual source/fixture
digests and size manifests after correctness checks, before viewing timing ratios.

Regex waits for the pending Utf8Regex integration qualification. Third-party
packages, OpenPyXL and real filesystem/network/subprocess jobs are excluded from
this first comparison. Later I/O work needs equivalent storage/host paths.

## Candidate catalog and correctness checks

Export the finite catalog without running a benchmark. The standalone
CPython check accepts pure stdout-golden cases and requires a new receipt
path. Use supervised `--compare verify` for file-backed cases.

```bash
dotnet run -c Release -f net11.0 --project benchmarks/Lokad.Lython.Benchmarks -- --compare list --out /absolute/path/catalog.json
/absolute/path/python3.13 -I -S benchmarks/verify-catalog.py --catalog /absolute/path/catalog.json --out /absolute/path/cpython-correctness.json
```

The default is `--profile full`, which includes both invocation controls and
the current workload candidates. Omit `--out` to list their identifiers,
categories and sizes. All sources are ordinary shared Python scripts.
Immutable `N`/`TEXT` fixtures are rendered as literals before the shared job.
Mutable containers, functions, classes, streams and generators are created anew
during each invocation. The compiled scripts may be reused in the warm lane.

| Scale family | Small / medium / large | Distribution and consumption |
| --- | --- | --- |
| Core elements | 256 / 2,048 / 16,384 | Explicit ranges/modular values, deterministic stable-sort ties and tuple-key collisions; all requested values consumed, except the named generator early-exit job (N/8) |
| Text blocks | 128 / 1,024 / 8,192 | Repeated ASCII/BMP/supplementary blocks; scans consume all code points, indexing performs 512 deterministic requests regardless of text size |
| Library records | 16 / 128 / 1,024 | Ordered JSON/CSV/XML records and struct packets; CSV retaining/discarding jobs process all rows, early exit processes N/8 |
| Compression | 128 / 1,024 / 8,192 blocks | Gzip repeats a 16-character block; zlib uses deterministic xorshift text seeded with 0x5EED1234; complete decompressed bytes are checked |

Each candidate records its exact source, fixture JSON and independently computed
expected stdout, their SHA-256 digests, source/output UTF-8 byte counts and text
fixture byte/code-point counts. Wide integer reductions exceed 2^53; floating
jobs use exact dyadic values and exact text, with no tolerance or lossy numeric
normalization. Golden values are computed by independent C# algorithms rather
than copied from either interpreter.

The public test suite executes every candidate twice synchronously and twice
asynchronously with fresh ordinary public invocations. The explicit Python
checker verifies manifest hashes, compiles once and executes twice into fresh
namespaces, checking complete stdout and empty stderr against the same goldens.
Its atomic receipt records the catalog, checker and actual interpreter hashes,
flags/build configuration and every case outcome. Both checks are untimed;
their success establishes correctness, not timing eligibility. The Python
checker runs trusted fixtures and should have an external finite watchdog.

Transport must preserve explicit UTF-8 bytes and verify received source/fixture
hashes. Agreement between interpreters alone is insufficient: if both receive
the same corrupt source, only an independent expected output catches it.

## Worker protocol

The .NET entry point `--compare worker --catalog <catalog.json>` and the maintained
`cpython-worker.py --catalog <catalog.json>` implement the same persistent protocol.
Launch Python explicitly with `-I -S`. These are internal supervised worker entry
points for trusted fixtures. Use the supervisor commands below to enforce
deadlines and collect correctness or timing evidence.

Protocol version 2 uses a four-byte big-endian byte length followed by strict
UTF-8 JSON, capped at 4 MiB per frame. Catalog files are capped at 64 MiB and
256 cases. Each source is limited to 4,194,304 UTF-16 code units and each stdout
golden to 4 MiB of UTF-8. Startup validates every source, fixture and golden
digest and emits a Ready frame with the catalog hash and actual runtime, binary
and clock identities. Requests
have increasing positive 32-bit IDs, a protocol version and an operation:

- `verify`: case ID and all three hashes; compile once and check complete output
  twice with fresh invocation state. Only an Equivalent result admits batches.
- `batch`: the same identity, lane (`warm`, `compile-run` or `compile`) and a
  positive count capped at 1,000,000. Internal monotonic clocks exclude protocol
  traffic, output hashing and response encoding. Counts and ticks/frequency are
  returned for successfully completed batches. Mismatch/denial/failure retains
  completed counts for diagnostics, invalidates the case and returns no elapsed
  sample.
- `quit`: acknowledge Closed and exit. Clean EOF differs from a truncated frame.

The internal 60-second batch ceiling is checked between jobs. The supervisor's
external watchdog also covers stuck jobs and stalled pipes. Loop/count/deadline
checks are included in batch time and visible through invocation controls.
Python's adapter bounds each captured stream at
16 MiB; this capture cap does not provide a guest memory/work governor. Neither
adapter disables GC. Worker startup provenance hashing is outside all persistent
timed lanes.

The ordinary public suite covers namespace reset/code reuse, Unicode, malformed
or truncated frames, wrong hashes, replayed IDs, count ceilings, unsupported
syntax and wrong output of equal length. These checks have no separately installed
Python or timing-performance threshold dependency. Controlled subprocess fixtures
also exercise deadlines, cancellation, stderr flooding, invalid replies, nonzero
exits, and descendants holding pipes after the worker root exits.

## Supervised correctness and timer smoke

Build Release and export the catalog first. Supply both interpreter executables
explicitly and choose a new receipt path for each smoke run. The supervisor
updates that run's receipt as it progresses and preserves existing receipts.

```text
<dotnet> <benchmark.dll> --compare verify --catalog <catalog.json> --dotnet <absolute-dotnet> --python <absolute-python> --python-worker <cpython-worker.py> --out <new-receipt.json>
```

This command checks every case twice before and after two-invocation diagnostic
batches in the warm, compile-run and compile lanes. It validates the catalog,
loaded adapter/library/runtime digests, CPython executable/helper digests, normal
GC/GIL mode, reply sequence, case/input/output hashes, counts and clocks. It checks
complete clean shutdown and writes an atomic receipt after each case and on
failure/interruption. Receipts always have `performanceQualified: false`. Use
`qualify` to collect warmup, quietness gates and qualified timing samples.

One 10-minute campaign deadline contains common 30-second startup, 65-second
request, 5-second shutdown and 5-minute case deadlines. Writes, reads and validation share each
request deadline. Stdout frames are capped at 4 MiB with at most one expected
reply queued; stderr is drained concurrently and capped at 64 KiB. Malformed,
unsolicited, truncated, inconsistent or failed timed results cannot become samples.
Cancellation and errors stop owned processes and join the I/O operations/pumps.

Windows workers enter a job atomically at creation, inherit only the three pipe
handles, and have no breakaway flag. Linux uses `/usr/bin/setsid --fork --wait`
and a fixed `/bin/sh` bootstrap: a private gate holds the session leader until
the parent checks its PID, session/group and parent relationship, then executes
the explicit worker with positional arguments. Both approaches can stop owned
descendants even after the root exits. The Windows job is checked empty; the
Linux launcher is reaped, and killed orphan descendants may briefly await PID1
reaping. Cleanup never searches process names or terminates unrelated processes.
These are lifecycle controls for trusted fixtures; they do not provide a guest
security boundary against a process deliberately escaping its Linux session.
macOS process ownership is currently unsupported.

The Windows mechanism follows Microsoft's [job object documentation](https://learn.microsoft.com/en-us/windows/win32/procthread/job-objects)
and [process attribute API](https://learn.microsoft.com/en-us/windows/win32/api/processthreadsapi/nf-processthreadsapi-updateprocthreadattribute).
The Linux launcher uses the documented [`setsid` fork/wait options](https://man7.org/linux/man-pages/man1/setsid.1.html).
Qualification and reporting apply additional raw-evidence eligibility checks.

## Exactly-once timing

The dedicated .NET `--compare once --catalog <one-case.json>` entry and Python
`-I -S cpython-worker.py --once --catalog <one-case.json>` compile and execute
exactly one job, write one framed result and exit. They reject multiple-case
payloads. They keep the same ordinary limits/capture, fresh namespace, complete
golden output check and success/return/stderr checks as the persistent lanes.
Each result carries lightweight actual runtime/build identity; full binary
hashing and heavyweight Python provenance imports stay outside fresh startup.
The .NET comparison branch does not initialize BenchmarkDotNet.

Lython's **first embedded call** uses its worker clock. It starts after the CLR,
catalog and host fixtures are ready, before the first script compilation. It
includes first-use code preparation and JIT, one execution, guest I/O, output
and file checks, and disposal of the code and result. Fixture staging, provenance
hashing, framing and process exit are outside this clock. A fresh .NET process
supplies the initial state for each sample. In the deployment comparison, CPython
uses its existing command-line launch-to-drain boundary.

```text
<dotnet> <benchmark.dll> --compare smoke-fresh --catalog <catalog.json> --dotnet <absolute-dotnet> --python <absolute-python> --python-worker <cpython-worker.py> --out <new-receipt.json>
```

This diagnostic command prepares and retains byte-identical one-case payloads
before timing. Persistent workers first provide full binary/runtime provenance
and two untimed semantic checks per case, then shut down. Each selected case
gets a new Lython process and a new CPython process, sequentially. The same
parent clock starts before the owned OS launch and stops after complete raw
stdout/stderr drain and root exit. It includes the common ownership bootstrap,
runtime/adapter startup, payload reading/parsing/hash checks, compilation, one
invocation, cheap result checks, result encoding and pipe transport. Parent
decoding, semantic/identity validation, lifecycle cleanup, full binary hashes
and receipt writes are outside that clock. Payload/executable/helper/library
identities are bound to the prepared files and rechecked outside samples.

Only one successful invocation with matching case/fixture/source/output hashes,
runtime/build identity, a single complete frame, empty stderr and zero exit
can retain timing values. The receipt's `elapsedTicks` uses its parent
`clockFrequency`. Lython's `firstCallElapsedTicks` uses `response.clockFrequency`.
Failure responses have neither sample. Malformed counts/frames, stale
identities and unexpected exits abort and checkpoint. Stdout/stderr and
owned-process cleanup use the same bounds as
the persistent supervisor. This smoke has a 65-second launch-to-drain ceiling,
5-minute case and 10-minute campaign ceilings. It records every completed row
atomically and retains the prepared payload directory beside the receipt.

OS file caches are retained. The common Windows job or Linux gated-session
envelope is included, and its relative cost is visible in the controls. There
is no overhead subtraction and no claim of cold storage. Results remain
`performanceQualified: false`: one process per engine/case is correctness/timer
smoke, not repeated-session sampling or a qualified startup ratio. Fresh,
compilation and warm results remain separate. Qualification requires the paired
collection and eligibility checks below.

The qualification **supervisor alone** is launched with
`DOTNET_TieredCompilation=0`. A bounded thread-CPU diagnostic found its background
tiered compiler using 240 ms during a failed half-second idle check; the corrected all-thread trace confirmed supervisor compiler activity and
separately found worker compiler activity after short warmup. Both persistent and exactly-once worker
launches remove this one inherited variable, so Lython retains normal tiering/PGO
and CPython retains its normal GC/GIL. Other overrides remain visible and reject
qualification. The receipt records and validates the supervisor override set,
binds it on resumption, and distinguishes it from the workers' default profiles.
Microsoft documents this [compilation setting](https://learn.microsoft.com/en-us/dotnet/core/runtime-config/compilation).

Policy v4 restored one-second/32-invocation warmup for the persistent
lanes after a corrected process/thread diagnostic observed worker background
compilation with 100 ms warmup. Fresh-process preparation remains eight once
jobs and at least 100 ms; fresh children cannot retain JIT state across jobs.
The selected jobs, seven-pair sampling, statistical thresholds and 600-second
lane budget are unchanged. Failed v2/v3 diagnostic evidence is retained separately.

A bounded all-thread diagnostic under v4 still observed a worker tiered compiler
using 60 ms CPU during a failed first idle window. Policy v5 therefore records a
fixed **two-second preparation pause after calibration and before sampling**.
That pause is inside the original case/lane deadlines and applies equally before
paired collection. It neither disables worker compilation nor retries a failed
gate. Parent-clock evidence must prove its duration. The noise, stability,
overhead and sampling thresholds remain unchanged; earlier receipts retain their
original exclusions and must be rendered with their original revision.

Policy v6 is prospective milestone preparation. Two separately bounded control
diagnostics lasted **13.28 and 13.38 seconds**. Fixed batches around 31–33 ms
kept Lython's control IQR/median at 2–4%; some shorter batches exceeded 10%.
This supports longer batches, without attributing every historical failure or
qualifying a campaign. Calibration now requires two confirming **25 ms** batches,
and measured batches must last **20 ms**. The noise and statistical thresholds,
ordinary workers, two-second pause and 45/600-second deadlines are retained.
See [the control audit](results/2026-10-09-control-batches/README.md).

The same version corrects the control floor for the declared measurement boundary.
Warm and compile-run jobs still must exceed ten times both qualified controls.
Compilation and fresh-process jobs qualify their **total boundary**, including
compiler setup or process startup. Those costs are intentional work in these
lanes. Both controls must still qualify and stay visible, with no subtraction.
All semantic, provenance, quietness and statistical requirements apply to every
lane. Existing v4/v5 receipts retain their original exclusions; they cannot be
requalified by a v6 renderer. A new milestone must freeze its producer and
manifest before collection. Ordinary improvement rounds still use seconds-long
microbenchmarks; this policy revision does not require a full lane.

The first v6 milestone exposed an implementation defect: `Task.Delay(2s)` sometimes
woke before two seconds elapsed on the monotonic evidence clock. Preparation now
rechecks that clock and waits again when necessary, without spinning. The required
two-second pause, eligibility rules and deadlines are unchanged. This affects
future collections; the original milestone keeps its frozen producer and every
exclusion. It is not rerun to seek qualification.

## Sampling and eligibility

The measurement policy is fixed before timing:

- One half-second idle CPU window: at most **3% median / 5% maximum** background
  activity. Settle and recheck between every pair. Unsupported accounting cannot
  qualify; an affected case is excluded without rerunning it. Record steal time, throttling, paging
  and memory pressure where observable. No tests, builds or other campaigns run
  on the VM during collection.
- Warm persistent workers for at least **32 successful invocations and one second**.
  Fresh-process preparation uses **8 exactly-once jobs and 100 ms**. Bind the
  recorded lane to its warmup evidence; fresh preparation cannot qualify a
  persistent session.
  Keep normal .NET tiering and CPython specialization. Calibrate the lanes
  independently, using two confirming batches of at least **25 ms**; retain only
  measured batches lasting at least **20 ms**. Record counts and ceilings.
- **7 sequential paired batches**, balanced alternating AB/BA, in at least
  **three independent worker sessions**. Balance starting order between sessions.
  Retain all samples and session identities, including slow or failed attempts.
- Record absolute per-invocation medians. Ratio is CPython time / Lython time.
  Use a fixed-seed paired-bootstrap **95% interval** for the median log ratio
  within each session. Show between-session variation rather than pooling
  correlated batches as independent workers. An interval crossing parity names
  no winner.
- Mark Unqualified when either lane's IQR/median exceeds **10%**, AB/BA order
  changes the ratio by more than **10%**, or the ratio interval spans more than
  **15%** multiplicatively. The largest/smallest independent-session median ratio
  must also be at most **1.10**.
  Do not weaken thresholds to obtain publishable results. Controls remain visible
  without a speedup claim. Execution jobs below the control floor remain excluded.

Policy/eligibility v6 freezes finite invocation/batch/case/campaign deadlines,
iteration ceilings, case order and protocol size caps in its versioned manifest
before measurements. A ceiling or interrupted campaign does not relax eligibility.
Do not force GC or inherit timeit's default cyclic-GC suppression.
[Python timeit policy](https://docs.python.org/3.13/library/timeit.html#timeit.Timer.timeit).

## Collecting and rendering a campaign

The opt-in commands require explicit absolute executables and the receipt from
`prepare-reference-linux.sh`. Run from a clean committed repository root using
the matching Release build. Initial qualification supports the four-core Linux
x86_64 profile above; correctness smokes remain available on Windows and Linux.

```text
<dotnet> <benchmark.dll> --compare check-machine --out <machine.json>
<dotnet> <benchmark.dll> --compare list --profile quick --out <catalog.json>
env DOTNET_TieredCompilation=0 <dotnet> <benchmark.dll> --compare qualify --catalog <catalog.json> --dotnet <absolute-dotnet> --python <absolute-python> --python-worker <cpython-worker.py> --toolchains <toolchains.json> --out <receipt.json> --case quick --lane warm
<dotnet> <benchmark.dll> --compare render-report --receipt <receipt.json> --out <report.md>
```

Use `--compare list` to obtain all correctness case IDs, `--profile quick`
for the fixed 14-case timing manifest, or `--profile core-loop` for the five-case
loop profile. Qualification selects it with `--case core-loop`. `--case quick` is the default;
explicit `all` or comma-separated selections retain the same ten-minute ceiling.
`--lane` accepts `warm` (default), `compile-run`, `compile` and `fresh-process`.
The empty and tiny controls always precede selected cases. Each case gets three
independent sessions, seven pairs per session, and a reversed 4/3 starting-order
split in the middle session. Each lane calibrates its own fixed iteration count.
Post-warmup verification reuses the compiled code, preserving specialization.
Fresh batches sum parent launch-to-drain times for independent exactly-once
processes; their individual identities/results remain in the receipt.

Policy/eligibility v6 uses 10,000 intact-pair bootstrap resamples with seed 1729,
explicit xorshift32/rejection-index sampling and linear `(n-1)*p` quantiles.
It retains session medians and intervals separately. No aggregate interval is
computed. The common invocation ceiling is 1,000,000; warmup is capped at twelve
batches and calibration at eight. Worker deadlines are 30 seconds at startup,
65 per request/parent batch and five at shutdown, further bounded by the remaining
case/lane time; each case has **45 seconds** and each lane has **600 seconds**.
Ten seconds are reserved for cleanup. The original start time is retained on
resumption, and over-budget evidence cannot qualify. Receipt reads are capped at 512 MiB to retain the full
catalog's gates and individual fresh-process observations within a finite bound.

To exclude execution jobs dominated by invocation overhead, warm and compile-run
per-job medians must exceed ten times the larger of that session's two control
medians for each engine. Compilation and fresh-process lanes qualify the total
declared boundary without this floor. Both controls must pass all eligibility
checks in every lane, and receive absolute times without ratio claims. No control
time is subtracted. These rules are frozen before a new milestone campaign.

The Linux gate retains aggregate CPU counters, paging counters, memory-pressure
totals and the current cgroup plus ancestor throttling counters. Any observed
steal, paging, pressure or available throttling increment stops collection.
Unavailable optional counters are explicitly null; CPU/paging accounting is
mandatory. Counter regression or changing availability cannot qualify. Kernel
references: [CPU accounting](https://docs.kernel.org/filesystems/proc.html),
[pressure totals](https://docs.kernel.org/accounting/psi.html) and
[cgroup throttling](https://docs.kernel.org/admin-guide/cgroup-v2.html).

`run-comparison-linux.sh` runs one lane with at most three attempts and a
five-second wait after initial/final noise. The original wall deadline includes
all attempts. Run it in a dedicated systemd service with `RuntimeMaxSec=600`,
`TimeoutStopSec=0` and `KillMode=control-group`; this hard limit also covers
stuck processes and descendants. Supply absolute .NET and Python executables,
the frozen Release worker DLL, the matching toolchain receipt, an output
directory, a common VM lock file and the lane, in that order. The optional
eighth argument selects `quick` (default) or `core-loop`. The worker and
toolchain receipt must use the same target framework.
Collect lanes sequentially, with no builds/tests/transfers during
timing, then render receipts offline. Do not extend the budget after a timeout.

Runtime specialization can still be in progress, and seven pairs
provide less statistical evidence. Stability and semantic thresholds are retained;
execution lanes retain their control floor. The smaller run may legitimately
produce more exclusions.

The collector checkpoints raw warmup, calibration, gates, pair order, every
completed/failed batch, correctness checks and provenance atomically. Exit 3
means initial/final noise stopped the attempt; exit 1 means failure/interruption, and exit 2
means invalid arguments. A completed collection can contain Unqualified rows.
Only fully eligible rows expose ratios. The renderer recalculates from raw
counters, responses and samples; stored eligibility/statistics flags are advisory.
Partial or changed evidence produces a clearly labeled diagnostic report without
qualified ratios or winners.

Fresh-process reporting verifies each job's parent clock, once-request ID,
output and payload identity, distinct positive process IDs within each batch,
and the exact sum of individual launch-to-drain times. Runtime identities are
compared as JSON values, so saving an indented receipt preserves equivalent
options while changed runtime options still invalidate the sample.

An existing receipt requires `--resume true`. Resumption compares policy, source,
machine, catalog/case order, toolchains and every input/build digest. It archives
the previous complete attempt beside the receipt, preserves finished
measurements and exclusions, and restarts partial sessions. An excluded row is
not rerun to improve eligibility after a later noise stop. Schema/protocol/policy
versions, requested scope and effective runtime configuration must also match.
Changed identities require a separate campaign.

## Evidence and delivery

Keep catalogs, frozen workers, snapshots and captured logs in persistent working
storage, independently of guest fixture storage. RAM-backed fixtures may use tmpfs
when recorded; keep their timing boundary unchanged. Do not keep the sole evidence
copy in `/dev/shm` across SSH/service lifetimes. Archive and verify RAM traces into
persistent storage inside the owned collection before it ends, including failures.
[Login cleanup may remove user IPC objects](https://www.freedesktop.org/software/systemd/man/latest/logind.conf.html#RemoveIPC=);
lingering sessions are not an evidence-retention guarantee.

Atomic versioned JSON checkpoints contain clean source revision; loaded assembly,
Python, adapter and dependency identities; VM/OS/CPU/storage/timer information;
effective runtime options; source/input/output digests; correctness, warmup,
calibration and CPU checks; every paired sample; session/order identities; and
failures or exclusions. Stale or partial evidence cannot produce a completed
qualification report. Resumption requires unchanged source/environment identities.

Generate concise maintained reports from those exact checkpoints. Keep raw logs,
traces, samples, toolchain installations and SSH details out of Git and NuGet.
Report each family/scale/lane with absolute times and qualified ratios/intervals,
including weaknesses and every excluded row. There is no overall "Lython is X
times faster than Python" figure from this selected catalog.

Allocation diagnostics stay separate: managed allocation, governor peaks and
tracemalloc have different coverage. A memory comparison needs the same OS
process metric and invocation count in separate diagnostic runs. Review profiles
and propose optimizations only after the first baseline is recorded.

Ordinary CI verifies harness correctness and package exclusion, with no timing
thresholds, benchmark campaigns or hidden interpreter download. Real CPython
verification remains explicit with a supplied executable; controlled test workers
cover protocol errors, timeouts, malformed evidence and cleanup.
