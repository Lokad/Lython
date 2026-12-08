# Embedding and host contract

Lython runs a Python 3.13 subset in managed C# on .NET 10 and .NET 11. Guest code accesses
files, processes, clocks and streams through trusted host capabilities. The application
remains responsible for OS isolation. See [Python compatibility](COMPATIBILITY.md) and
[builtin modules](MODULES.md).

## Execution API

- Call `LythonEngine.Compile(source, memoryBudget, cancellationToken)` to check source and
  create a reusable `LythonCompiledScript`. Check `IsValid` and `Diagnostics`. Compilation
  calls no `ILythonHost` operations. Cancellation returns an invalid script with diagnostic
  `LA2011`. Dispose the script even when it is invalid.
- Call `Run` or `RunAsync` on the compiled script with an `ILythonHost`. The engine also
  offers single-call compile-and-run overloads. Concurrent runs share the compiled program
  and use separate execution state.
- Use `Run` with capabilities that advertise synchronous completion through
  `ILythonSynchronousHostCapability`. If such a capability returns pending work, Lython
  waits for its users and cleanup before reporting the contract failure. A memory refusal
  from that work keeps its original attribution.
- Use `RunAsync` for pending host I/O and supported guest callbacks. Both APIs execute the
  same synchronous Python language. Host callbacks may run on reusable runtime workers or
  continuation threads, so avoid thread affinity.

The executable engine runs statement suites in both APIs and in local modules. Lazy
metadata and expressions that need general evaluation keep their lowered representation.

Await all runs and release any borrowed diagnostic data before disposing their compiled
script. [Engine API](../src/Lokad.Lython/Public/LythonEngine.cs) ·
[Compiled script API](../src/Lokad.Lython/Public/LythonCompiledScript.cs) ·
[Embedding example](../README.md).

| `LythonRunOptions` | Meaning |
| --- | --- |
| `Globals` | Initial guest bindings. Lython normalizes supported CLR values and containers. Cyclic or unsupported inputs are rejected. |
| `Args`, `Environment` | Complete `sys.argv` and explicit guest environment. No program name is prepended to `Args`. |
| `SourcePath` | Logical filename for diagnostics, stack frames and local imports. |
| `AllowedBuiltinModules` | Null allows the catalog. An empty set denies builtin imports. Use case-sensitive canonical names and include registered dotted ancestors. |
| `AllowedLocalModules`, `DisableLocalModuleImports` | Allowlist host-local module names or paths. Local imports require a grant and can be disabled independently of builtin imports. |
| `CancellationToken` | Cooperative execution cancellation. Supply a token with a deadline for finite runs. |
| `MaxRecursionDepth` | Python call depth, default 1,000. Zero rejects guest calls. Managed stack admission still applies. |
| `MemoryBudget`, `ResultMemoryBudget` | Borrowed parents for execution and retained results. |

[Run options](../src/Lokad.Lython/Public/LythonRunOptions.cs).

### Imports

Lython checks grants and capabilities when the operation is reached. Builtin grants do not
supply host capabilities. Local modules resolve in the contained namespace and share the
invoking run's provider, cancellation and allowance. The live, per-run `sys.modules`
registry supports cached values, `None` blockers and circular imports. Builtin grants still
apply to cached entries.

Initialized packages take precedence over same-name `.py` files. Authorized absolute child
lookup uses the loaded package's `__path__` list or tuple of strings. Relative import
syntax, namespace packages and arbitrary loaders are unsupported.
[Import helpers](MODULES.md#runtime-and-processes).

## Results and lifetimes

`LythonExecutionResult` distinguishes success, compilation failure and runtime failure. Use
`Success`, `ReturnValue`, `Diagnostics`, `Failure`, `FailureAttribution` and `ExitCode` to
inspect the outcome. `StandardOutput` and `StandardError` expose captured text.
`Consumption` reports accepted UTF-8 capture sizes.

A top-level `return` projects supported Python values to CLR values. Bytes project as
`byte[]` and sequence projections use CLR arrays where applicable. Projection admits
substantial storage and detects cycles. CLR representation failures, such as a `None`
dictionary key or distinct Python keys that compare equal in the CLR, report
`ProjectionRejected`. Temporal values must fit the corresponding CLR type.

Consume projected values, output and diagnostic aliases before disposing their owner. Result
disposal refunds its allowance and invalidates payload access. Disposal does not cancel
work, and CLR collection does not refund forgotten owners.
[Result API](../src/Lokad.Lython/Public/LythonExecutionResult.cs).

## Shared memory ownership

Supply one `ILythonMemoryBudget` to share an allowance across runs and cooperating host
work. `LythonMemoryBudget` is the standalone implementation. With no supplied limit,
execution uses an unbounded allowance. A compiled script borrows its compile-time parent for
later runs unless `MemoryBudget` overrides it.

### Admission

- Reserve conservative estimates for substantial storage before allocation and before any
  effects that depend on that admission. Include retained capacity and overlap while old and
  replacement storage coexist.
- `TryReserve` and `TryResize` return immediately. A false result leaves the existing
  accounting intact. When refused admission reaches a Lython command, Lython preserves
  the first structured refusal and terminates the command after cleanup. Guest exception
  handlers, suppression and `finally` returns cannot resume it. Explicit guest-raised
  `MemoryError` is catchable.
- A host reporting refused admission finishes its work and uses `LythonHostException` with
  `MemoryAdmission` and the first requested size when known. A provider uses
  `LythonRegexException` with `MemoryAdmission`. Cleanup can still return allowance.
  Completed external effects remain visible.
- `PeakExecutionMemoryBytes` and `PeakProjectionMemoryBytes` report estimates. Leave host
  headroom for minor temporaries, CLR collection lag and other process memory.

### Ownership lifetimes

`CreateScope` creates an empty child under the same allowance. The creator disposes the
scope after all its storage users and cleanup have finished. Scope disposal invalidates
descendants and returns their allowance independently of CLR collection. Serialize disposal
with subtree operations and a reservation's resizing with its disposal. Lython disposes the
scopes it creates and borrows the supplied parent.

Compiled programs, caches and live aliases stay funded by their owners. When a result must
survive its invocation's parent, supply a longer-lived `ResultMemoryBudget` **before**
running. Projection uses that parent from the start. Host callbacks that retain data after
returning need a surviving owner of their own.
[Budget contract](../src/Lokad.Lython/Public/ILythonMemoryBudget.cs) ·
[Standalone budget](../src/Lokad.Lython/Public/LythonMemoryBudget.cs).

### Streaming and approximation

Use bounded host-driven commands for long CSV, text or JSON streams. Complete and dispose
one batch before reusing its allowance. Data carried across batches needs an owner that
survives them. Managed iteration and bounded I/O keep temporary work small, but an execution
can conservatively retain guest allocations until its owner ends. For example, a short text
view can keep an entire read buffer funded after file close. Exact tiny-budget thresholds
are implementation-dependent.

## Regex providers

Construct `LythonEngine` with an `ILythonRegexProvider` to enable Python `re` string-pattern
operations. The same provider serves frontend validation and constant analysis, runtime
calls and local imports. A reached operation requiring an absent provider reports a
capability error. Native `fnmatch` and `glob` work without a provider. The core NuGet
package has no Utf8Regex dependency.

| Provider contract | Requirement |
| --- | --- |
| Compile | Return an owned, immutable pattern with effective Python flags and capture metadata. The same handle can serve concurrent callers. `ILythonRegexStagedProvider` supports guest flag callbacks at Python's parsing and compilation decision points. |
| Match | `TryMatch` handles search, match and fullmatch. It borrows the original valid UTF-8 subject and receives independently clamped byte and scalar bounds. Preserve the prefix for lookbehind and anchors and limit forward matching to the end bound. A reversed anchored window can still produce an empty match at its start. |
| Iterate | `Prepare` and `Find` create a subject and cursor. `TryNext` follows Python finditer progression, including empty matches. The subject borrow lasts through disposal of its cursors and the subject. |
| Return captures | Fill caller-owned slots with absolute byte ranges. Slot zero contains the whole match. A null slot is unmatched, and an empty range is a participating empty capture. Return the last-closed capture separately. Lython projects scalar offsets and builds Python find, split and replacement results. |
| Fund and cancel | Use the supplied allowance for program and working storage. Observe the current token during actual compilation, preparation, matching and iteration. Cached handles never keep an earlier caller's token. Finish users and cleanup before disposing cursors, subjects and patterns in that order. |

Compile and runtime caches keep programs funded for as long as they are retained. Removing a
cache entry does not invalidate an escaped pattern or an active cursor. Providers can supply
a stable program key for compiled equality beyond identical requests. Errors use
`LythonRegexException` with a typed failure and optional scalar pattern position.
[Provider interfaces](../src/Lokad.Lython/Host/ILythonRegexProvider.cs) ·
[Staged flags](../src/Lokad.Lython/Host/ILythonRegexStagedProvider.cs).

### Optional Utf8Regex adapter

Reference the non-packable `Lokad.Lython.Utf8Regex` project and pass
`Utf8RegexProvider.Instance` to the engine. The adapter uses PythonRe 0.6.0 and forwards the
active token to backend operations. Reversed anchored `match` and flag objects that require
staged parser/compiler callbacks report a capability error with this adapter. Reversed
search, fullmatch and iteration return no matches. Complete program-equality metadata is
unavailable. [Adapter setup and boundaries](../src/Lokad.Lython.Utf8Regex/README.md).

## Host authority and I/O

`ILythonHost` controls filesystem operations, working directory and wall clocks. Optional
capabilities supply standard streams, process execution and monotonic timing. Return safe,
contained diagnostics through `LythonHostException`. Unknown CLR failures are redacted. A
returned subprocess result carries the actual process exit status.
[Host API](../src/Lokad.Lython/Host/ILythonHost.cs).

The subprocess runner receives the active token and a request carrying arguments,
environment, directory, stream modes, timeout and the borrowed memory budget. The runner
authorizes execution, enforces the timeout and awaits all child work and cleanup before
returning. Request buffers are borrowed through completion. Copies retained afterward
need a surviving owner. Fund capture capacity and replacement overlap before allocation,
then transfer the capture owner in a fresh disposable `LythonSubprocessResult`. Its
consumer finishes reading borrowed output bytes before disposing the result.
[Subprocess request](../src/Lokad.Lython/Host/LythonSubprocessRequest.cs) ·
[Runner contract](../src/Lokad.Lython/Host/ILythonSubprocessRunner.cs) ·
[Result owner](../src/Lokad.Lython/Host/LythonSubprocessResult.cs).

- **Paths.** Resolve the original text and explicit contained `Cwd` in each
  `LythonPathRequest`. Check actual intermediate components before applying dot segments.
  Preserve trailing-slash and empty-path intent. The host enforces containment, symlink
  policy and entry kind at the operation.
- **Mutations.** Implement file unlink, empty-directory removal and replacement with their
  explicit host methods. Copy validates both operands and determines alias identity on the
  resolved paths. Hosts report `LythonHostFailureKind.SameFile` for `shutil.SameFileError`
  and admit replacement storage before effects. Copy refusal or an invalid source preserves
  the destination. Replacement is one host operation.
- **Rename and move.** `RenameAsync` lets the host apply its rename collision policy.
  Direct `shutil.move` permits replacing an existing file. Moves into a destination
  directory use the non-overwriting `MoveAsync` hook. Hosts can reject cross-device
  moves. The default `RenameAsync` uses the existing no-overwrite hook.
- **Opened files.** `OpenFileAsync` returns one owned `ILythonByteFile`. Path rename or
  replacement does not redirect it. Reads fill admitted caller buffers. Short reads are
  allowed and zero means EOF. Hosts reserve acquisition scratch through the supplied
  allowance before publishing a handle or performing create/truncate effects.
- **Writes and cleanup.** Report the accepted prefix with `LythonFileWriteResult`. An
  ordinary failure reporting zero accepted bytes permits an explicit retry. Partial or unknown acceptance
  prevents replay. Consume or copy borrowed buffers before completing the operation. Cleanup
  waits for pending users, then awaits uncancelled disposal.
- **Optional positional reads.** Read-only ZIP access calls
  `ILythonPositionalByteFile.GetReadableLengthAsync` on the opened handle. Hosts may await
  metadata to confirm support and establish a fixed readable extent. A file without the
  interface or one returning `null` uses admitted whole-archive buffering. Discovery and
  absolute reads preserve the sequential cursor and lookahead, use the active token and
  finish before the handle is retired. Synchronous runs require synchronous completion.
  Ordinary guest file reads use the sequential cursor.
- **Text and archives.** Lython handles codecs, newline translation and bounded write
  batches. Writable text `tell()` publishes pending text before querying the opened
  cursor. Writes can publish before flush. Abandoned or failed operations may leave an
  accepted prefix. Modified ZIP append preserves leading bytes and admits output
  before rewriting the same opened identity through `RewindAndTruncateAsync`.

[File capability interfaces](../src/Lokad.Lython/Host/ILythonByteFile.cs) ·
[File and stream modules](MODULES.md#files-and-streams).

## Cancellation and protection

The host token controls execution time. Lython checks it in instruction execution,
iteration, long builtin loops, compilation and host/provider calls. Individual CLR
operations and non-cooperating callbacks can delay a checkpoint. Cancellation and refused
admission unwind the command through guest handlers and wait for native users before
releasing their allowance.

Managed stack admission, Python call depth and parser nesting protect stack use
independently. Tokenization permits up to 512 nested delimiters and 256 nested unary
operators. Increasing the call-depth setting preserves the managed stack check. The core
uses managed C# without unsafe compilation, P/Invoke or native stack probing.
