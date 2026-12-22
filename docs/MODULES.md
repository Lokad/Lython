# Builtin modules

These modules expose contained subsets of the Python APIs. `AllowedBuiltinModules` controls
imports. File, process and clock operations also require the corresponding host capability.
[Module catalog](../src/Lokad.Lython/Runtime/LythonRuntime.BuiltinModuleCatalog.cs) ·
[Host contract](RUNTIME.md#host-authority-and-io).

## Data and text

| Module | Supported use and limits |
| --- | --- |
| `json` | `loads`, `dumps`, `load`, `dump`, decoder and encoder objects, incremental encoding, hooks and selected custom classes. `loads` accepts text or bytes with UTF-8/16/32 detection. `load` accepts text or binary readers. |
| `csv` | `reader`, `DictReader`, `writer` and `DictWriter`, dialect options and quoted or multiline fields. Readers are single pass. Dialect registration, `Sniffer` and `field_size_limit` are unsupported. |
| `base64`, `binascii` | Padded standard `b64encode` for bytes and permissive `b64decode` for bytes or ASCII text. Both return bytes. `binascii.Error` identifies malformed encoding. Alternate alphabets and strict decoding are unsupported. |
| `re` | Python string patterns, matches, iteration, splitting and replacement through an explicitly supplied [provider](RUNTIME.md#regex-providers). |
| `fnmatch`, `glob` | Native filename wildcard matching and mediated path enumeration. Both work without a regex provider. |
| `shlex` | Splitting, quoting and lazy lexing of strings and authorized text streams. Supply source streams explicitly. Automatic source inclusion is unsupported. |
| `difflib` | Sequence matching, line/context/unified and byte diffs, `Differ` and line-level `HtmlDiff`. `diff_bytes` passes non-ASCII bytes to custom diff functions as Latin-1 text. `HtmlDiff` requires `wrapcolumn=None` and `charjunk=None`. |
| `textwrap`, `html` | Text dedent/indent and HTML escaping/unescaping. Text wrapping and HTML parsing are unsupported. |
| `unicodedata` | Unicode 15.1.0 `normalize` and `is_normalized` (NFC, NFD, NFKC, NFKD), `category`, `combining`, `decimal`, `digit`, `numeric` and `unidata_version`. Character queries require one scalar. Names, lookup and historical databases are unsupported. |
| `urllib`, `urllib.parse` | URL parsing, quoting, reassembly and query helpers. No network client. |
| `xml`, `xml.etree`, `xml.etree.ElementTree` | `fromstring`, incremental `iterparse` with start/end events, element and attribute reads, `find`/`findall`/`findtext`, and tree iteration. Supports relative child and descendant paths and explicit namespace maps. |
| `struct` | Standard byte-order layouts, `pack`, `unpack`, `calcsize` and lazy `iter_unpack`. Native platform layouts are unsupported. |

- **JSON.** `RunAsync` awaits supported hooks and stream protocols. Named tuples encode as
  arrays. Decimal values need a `default` hook such as `str`. `sort_keys` supports native
  ordering and a subset of custom keys. Arbitrary rich or asynchronous key comparison is
  unsupported.
- **CSV.** `DictReader` infers headers on demand and retains supplied field-name aliases.
  Non-strict quoted EOF yields the final record. Strict mode raises `csv.Error`. An omitted
  writer destination buffers text for `getvalue()`. `RunAsync` supports awaited input, field
  and destination callbacks. Custom key hashing can require synchronous completion.
- **Unicode.** Character queries use .NET properties with Unicode 15.1 corrections.
  Normalization uses compact [mapping tables](../tools/UnicodeData/generate.py) and
  algorithmic Hangul handling, including in invariant globalization mode.
- **XML.** `iterparse` borrows a supplied reader or opens a mediated filename. Attribute
  dictionaries are mutable, and `clear()` is supported. Element construction, assignment,
  serialization, custom parsers, external entity fetching, parent axes and predicates are
  unsupported. Managed parser nesting limits apply.

## Files and streams

| Module | Supported use and limits |
| --- | --- |
| `os`, `os.path`, `pathlib` | POSIX lexical paths, mediated filesystem work including removal, stat and directory traversal. `Path` is concrete and `PurePath` is lexical. Windows path flavors are unsupported. |
| `shutil`, `filecmp` | Contained copy, move and comparison. `copyfileobj` drains text or binary streams with bounded default read requests. |
| `io` | In-memory `StringIO` and `BytesIO`, seek constants and `UnsupportedOperation`. Exported aliases retain their storage after close. |
| `zipfile` | Read, create and append with STORED or DEFLATED data, CRC checks, ordered duplicate names, one open member writer and contained extraction. Symlinks, passwords, other codecs, exclusive creation and archive imports are unsupported. |
| `zlib`, `gzip` | Zlib-wrapped compression/decompression and sequential gzip files. Gzip supports binary and text interfaces. Closing a writer finishes the compressed member. |
| `openpyxl` | Contained XLSX load/save, cells, styles, formulas as stored values and common worksheet metadata. Row and column iterators produce values on demand. Spreadsheet recalculation is outside this subset. |

`open()` uses the host's opened-file capability. It supports text and sequential binary I/O.
Write-open creates or truncates immediately after admission. Append creates a missing file.
An untouched BOM-writing stream emits no BOM. Text decoding and newline translation occur in
Lython. Use [bounded host-driven batches](RUNTIME.md#streaming-and-approximation) for long
streams.

`glob.iglob`, `Path.glob` and `Path.rglob` are lazy. `glob.glob` collects their results.
`Path.iterdir` uses a snapshot of direct children, so a large directory can require a full
listing. ZIP reads can use the host's positional capability. Modified ZIP append needs the
opened-file rewrite capability. [File protocol](RUNTIME.md#host-authority-and-io).

## Functions, collections and numbers

| Module | Supported use and limits |
| --- | --- |
| `builtins` | Core types, iteration, arithmetic, conversion, formatting, exceptions and mediated `open`, `input` and `print`. |
| `collections`, `collections.abc` | Named tuples, defaultdict, Counter, deque, ChainMap and contained collection protocols. |
| `itertools`, `functools`, `operator` | Contained iterator, higher-order and protocol helpers. Lazy iterators preserve Python demand order. Supported callbacks can await under `RunAsync`. |
| `copy` | Shallow copy, deep copy and replacement, with guest hooks and observable memo edits. Reduction and pickling protocols are unsupported. |
| `dataclasses` | Fields, defaults, inheritance, transformation and inspection helpers. Layout-changing slots options are unsupported. |
| `typing` | Annotation metadata, type parameters, common aliases, `NamedTuple`, contained `TypedDict` and `NewType`. No runtime schema checking. |
| `decimal`, `math`, `statistics` | Contained numeric and statistical helpers. Decimal uses finite CLR storage. Statistics KDE helpers are unsupported. |
| `random` | Deterministic Lython module and `Random` state, common distributions and sampling. Sequences and state format differ from CPython. `SystemRandom` and custom guest populations are unsupported. |
| `datetime`, `time` | Contained dates and times, host clocks and optional mediated timing and delay. |
| `hashlib` | MD5, SHA-1 and SHA-2 variants SHA-256, SHA-384 and SHA-512 over supplied bytes. Supports incremental update and independent copies. For file hashing, read a mediated binary stream in chunks. |

### Decimal

Decimal arithmetic follows context precision, rounding, flags and traps within the finite
CLR coefficient and scale. Contexts are isolated per execution. Unsupported representations,
including NaN and infinity, can fail even with traps disabled. Only default `Emin`, `Emax`,
`capitals` and `clamp` values are supported. `sqrt` supports finite in-range results.
Transcendentals are limited to `exp(0)`, `ln(1)` and `log10` of positive powers of ten.

### Typing and dataclasses

`NamedTuple` supports functional and contained class forms with named fields, defaults and
live annotations. `TypedDict` constructors produce ordinary dictionaries. Class syntax
supports one non-generic `TypedDict` base and Boolean `total`. Inheritance chains, per-key
`Required`/`NotRequired` and runtime type tests are unsupported.

Dataclass reflection exposes canonical field metadata. `asdict` and `astuple` recurse
through supported containers and use deepcopy hooks for mutable leaves. `RunAsync` awaits
supported factories, getters and post-init callbacks.

## Runtime and processes

| Module | Supported use and limits |
| --- | --- |
| `sys` | Explicit arguments, mediated streams and contained runtime metadata. `stdin` is its own iterator. Iteration, `input()`, `readline()` and `read()` share a cursor. Only `input()` strips the line ending. The host configures recursion depth. |
| `unittest` | [Small test suites](#test-suites) with `TestCase`, `main`, `SkipTest` and `skip`. |
| `argparse` | Contained parsing, built-in actions and formatters, namespace and help/error output. Custom action hierarchies and formatter factories are unsupported. |
| `importlib`, `importlib.util`, `pkgutil` | Contained discovery, spec and loader metadata, and lazy module/package enumeration. No unrestricted path search or arbitrary loader execution. |
| `subprocess` | Buffered command execution through the host's subprocess runner, with captures, timeouts and checking helpers. |
| `__future__` | Supported future directives, including postponed annotations. |

`argparse` uses `sys.argv[1:]` for omitted arguments and consumes every entry in an explicit
argument list. Default failures write mediated diagnostics before `SystemExit`.
[Parser contract tests](../tests/Lokad.Lython.PublicApi.Tests/ArgparseContractTests.cs).

Subprocess input and capture are binary by default. Text mode supports UTF-8 and UTF-8-SIG
with newline conversion and the supported error handlers. Numeric timeouts are forwarded to
the host. `Popen` defers execution until it is forced by an operation such as `wait` or
`communicate`. Live-process polling and incremental process control are unsupported.
[Subprocess host API](../src/Lokad.Lython/Host/ILythonSubprocessRunner.cs).

### Test suites

`unittest.main()` finds `TestCase` subclasses in `__main__` and runs callable `test*`
methods in name order, including inherited methods. If a class has no such methods,
the runner looks for `runTest`. Each method gets a fresh instance, `setUp` and,
after successful setup, `tearDown`. Cases support `fail`, positive and
negative assertions for equality, truth, identity, `None`, membership and approximate
equality, both forms of `assertRaises`, `skipTest` and `@unittest.skip`.

Reports go to guest stderr. Guest `SystemExit` sets the execution result's exit code
to 0 for success (including all skipped), 1 for failures or errors, or 5 for no tests.
Use `exit=False` to inspect `.result.testsRun`, `failures`, `errors`, `skipped` and
`wasSuccessful()` in the script. Reports omit timing and full tracebacks.

`argv` defaults to guest `sys.argv`, which may be empty. After the program name,
pass `-v`/`--verbose`, `-q`/`--quiet` and optional class or `Class.method` names.
For module-style execution use `unittest.main(module=None, argv=["unittest", "-v"])`.
This discovers authorized `test*.py` files directly beside the script (or in the
guest working directory). Explicit selectors can name a module, `module.Class` or
`module.Class.method`. Imports use the normal [grants](RUNTIME.md#host-authority-and-io).
Missing tests and imports that resolve to a different file during discovery count as
errors. Recursive discovery, module and class fixtures, mocking, plugins, custom
loaders and custom runners are unsupported.
