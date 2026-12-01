# Testing Lython

## Focused development

Use the SDK pinned by `global.json`. Both suites target `net11.0` and `net10.0`.
Use .NET 11 for ordinary development and .NET 10 at delivery checkpoints.
The public suite's live differential tests use CPython 3.13 in CI. Install it
locally as `python` or `python3`, or set `LYTHON_DIFFTEST_PYTHON` to its executable
path.

```powershell
dotnet test tests/Lokad.Lython.PublicApi.Tests -c Release -f net11.0 --filter 'Category!=Stress&FullyQualifiedName~GovernedMemoryContractTests'
```

Ordinary runs exclude `Category=Stress`. An explicit filter replaces the default,
so include `Category!=Stress` in broader focused selections as needed. Keep
short ordinary fixtures and the original stress cases. Add `--artifacts-path`
for an isolated build and reuse that path for `--no-build` runs.

The public suite builds its framework-matched worker fixture. The solution
build includes the [probe](../tools/LythonProbe/README.md), which a test-project
build leaves out. Build it explicitly in the matching configuration before
probe-dependent checks. Use an isolated checkout's standard build layout for
these checks. The probe locator searches for `tools/LythonProbe/bin/` from
the test assembly's ancestor directories.

```powershell
dotnet build tools/LythonProbe/LythonProbe.csproj -c Release
```

After restoring source timestamps, rebuild nonincrementally before any
`--no-build` check or benchmark freeze. Copy the full frozen worker image,
including the adapter, provider and runtime configuration, and verify all
recorded hashes before reuse. See the [benchmark protocol](../benchmarks/COMPARISON.md).

## Suite boundaries

- [Public API](Lokad.Lython.PublicApi.Tests/) tests run the built core through
  the embedding surface. Use them for Python semantics, host callbacks and
  ownership visible to callers.
- [White box](Lokad.Lython.Tests/) tests use internal access granted to
  `Lokad.Lython.WhiteBox.Tests` for invariants beneath the public surface.
- [Worker fixture](Lokad.Lython.WorkerFixture/) runs controlled subprocess
  faults without an external Python installation. The public test build stages
  it beside the test assembly using the same core and adapter binaries.

Keep Python goldens independent of checkout line endings and compare output
exactly. Test provider forwarding with cooperating providers and qualify real
backend capabilities separately. Preserve independent CPython goldens and
honest capability exclusions.

## Containment and concurrency

Hold actual asynchronous work pending to verify cancellation and awaited
cleanup. For falsely synchronous hosts, release the producer after observing
the pending task status. For ownership checks, verify admission before effects,
terminal refusal, funded live aliases and return to the expected shared
allowance after normal or exceptional cleanup. Build before running tests
whose timing or suspension is the subject of the check.

Process-wide GC and finalizer tests use the existing nonparallel collections
`AllocationSensitive` (white box) and `RuntimeStress` (public API). Keep lifetime
assertions, deadlines and stress coverage. Measure allocation changes in
Release and ensure per-thread counters cover the work on the same thread.
Process counters also include unrelated test-host work.

## Delivery checks

At a coherent runtime, dependency or packaging checkpoint, use Windows and
Ubuntu and exercise both frameworks.

```powershell
dotnet build Lokad.Lython.slnx -c Release
dotnet test Lokad.Lython.slnx -c Release -f net11.0 --no-build
dotnet test Lokad.Lython.slnx -c Release -f net10.0 --no-build
dotnet test Lokad.Lython.slnx -c Release -f net11.0 --no-build --filter 'Category=Stress'
dotnet test Lokad.Lython.slnx -c Release -f net10.0 --no-build --filter 'Category=Stress'
./tools/PackageSmokeTest/verify-package.ps1
```

CI runs the .NET 11 ordinary suite on Windows and Ubuntu. Dispatch `ci` for
the .NET 10 ordinary suite and set `stress=true` for the original stress
scales on both frameworks. Space GitHub status checks minutes apart.

The [package gate](../tools/PackageSmokeTest/README.md) creates core Release
packages in `artifacts/nuget/` and restores isolated consumers for each
framework. Run it in an isolated checkout when earlier release artifacts
must be preserved. The optional Utf8Regex adapter is tested through a
project reference and remains non-packable.
