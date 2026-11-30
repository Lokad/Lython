# Python compatibility

Lython implements a subset of Python 3.13. The [builtin module guide](MODULES.md) describes
the available library APIs. The [runtime guide](RUNTIME.md) covers host grants, cancellation
and memory ownership.

## Syntax and execution

| Area | Supported forms |
| --- | --- |
| Tokens and literals | Unicode identifiers with NFKC normalization, Python indentation and line joining, numeric separators, complex literals, raw and triple-quoted strings, bytes and adjacent literals. |
| Expressions | Python precedence, arithmetic and bitwise operators, comparison chains, short-circuit expressions, conditional and assignment expressions, attribute access, subscripts and slices. |
| Assignment and loops | Named, attribute and subscript targets, chained and augmented assignment, nested and starred unpacking, `for` and `while` with `else`, `break` and `continue`. |
| Comprehensions | List, set and dictionary comprehensions and generator expressions with multiple clauses, ordered filters and isolated iteration variables. Python's walrus restrictions apply. |
| Functions | Functions, lambdas, decorators, closures, `global` and `nonlocal`, defaults, positional-only and keyword-only parameters, variadic parameters and starred calls. |
| Classes and typing | Class decorators, computed bases, methods, descriptors, `super`, lexical private-name mangling, annotations, lazy type aliases and generic functions, classes and aliases. |
| Exceptions and context managers | Typed or bare handlers, computed handler types, `else`, `finally`, exception chaining, `assert` and grouped or multiple `with` managers. Enter and exit follow Python order. |
| Imports and suites | Authorized dotted and grouped imports, aliases, `__all__`, one-line suites and semicolon-separated statements. |
| F-strings | Conversions, nested format fields, debug text, escaped braces, multiline fields and enclosing-quote reuse within the supported grammar. |
| Pattern matching | Literal, sequence, mapping, class, OR and AS patterns, captures and guards. Mapping subjects are native dictionaries. Hooks invoked by a pattern must complete synchronously. |

Invalid syntax and explicitly excluded forms fail compilation, including in unreachable
code. Static diagnostics report provable errors. Guest dispatch and callback failures can
also be reported at runtime. Top-level `return` is an embedding extension that ends the
script and returns a CLR projection. `RunAsync` can await host effects in the synchronous
guest language.

## Values and object behavior

- Integers have arbitrary precision and floats use binary64. Booleans, complex values,
  standard collections and supported numeric operations follow Python. Decimal uses the
  finite representation described in the [module guide](MODULES.md#decimal).
- Guest classes support ordinary descriptors and type-based special methods. Class
  construction honors the type returned by `__new__`. Native collections preserve aliases,
  evaluation order and supported hash and equality callbacks. Hash values and probe counts
  are implementation details.
- Under `RunAsync`, supported calls can await host I/O from guest protocols. Some container
  mutations, cache-key operations, pattern hooks and nested rendering require synchronous
  completion.
- Module and class body namespaces are live during execution. Function locals are snapshots.
  Instance dictionaries expose live entries and class dictionaries expose read-only live
  proxies. Replacing an ordinary instance's entire `__dict__` is unsupported.
- Ordinary annotations evaluate at definition or execution time where Python requires it.
  Function-local annotation expressions stay unevaluated. Postponed annotations are strings
  and generic annotation scopes are lazy. Typing metadata adds no runtime schema checks.
- Exceptions preserve matching, chaining, suppression and cleanup. Guest-raised
  `MemoryError` can be caught. The
  [runtime contract](RUNTIME.md#cancellation-and-protection) governs actual memory refusal
  and cancellation.

## Text and bytes

Text is valid Unicode stored as UTF-8. Python indexes, lengths and slices count Unicode
scalars. Bytes use byte coordinates and expose their own ASCII-oriented methods. Text casing
uses Python 3.13's Unicode 15.1 mappings, including full expansions and contextual final
sigma.

Literal Unicode, numeric escapes, f-strings, `str.format`, `format_map` and text percent
formatting are supported. A `\x` escape requires exactly two hexadecimal digits. Raw literals
preserve escape spelling. Named Unicode escapes (`\N{...}`) in non-raw literal text and
surrogate-valued strings are unsupported.

Text codecs include UTF-8, UTF-8-SIG, ASCII, Latin-1, Windows-1252 and UTF-16 with its
endian variants. They support `strict`, `ignore`, `replace` and `backslashreplace`. Handler
names are case-sensitive. Other codecs, surrogate handlers and custom handler registration
are unsupported. Codec errors report byte offsets when decoding and scalar offsets when
encoding.

## Generators

Generators are lazy and single pass. They support `yield`, `yield from`, `send`, `throw`,
`close`, delegation and return values through `StopIteration.value`. They retain suspended
execution state for `try`, `with` and `finally`. Exhaust or close a generator to run guest
cleanup. CLR collection does not run it.

Generator expressions acquire their outer iterator at construction. Supported suspension
sites include formatted fields, guards, assignment targets and nested definition inputs.
Python's restrictions on yields in comprehension bodies and lazy annotation scopes apply.
Generator frame and code introspection are unsupported.

## Explicit boundaries

- Python `async def`, `await`, `async for`, `async with` and `except*`.
- `bytearray`, bytes percent formatting and general subclassing of native containers such as
  `dict`.
- Native extensions, CLR reflection, ambient machine access and guest finalization.
- Arbitrary Python package loading, relative import syntax and namespace packages.
- Dataclass `slots=True` and `weakref_slot=True`.

## Corpus and verification

The public syntax corpus covers supported forms, invalid programs and explicit exclusions.
Supported output goldens use isolated CPython 3.13.2. The same compiled cases exercise both
Lython APIs.
[Syntax corpus](../tests/Lokad.Lython.PublicApi.Tests/Fixtures/SyntaxCorpus/cases.json) ·
[Corpus tests](../tests/Lokad.Lython.PublicApi.Tests/SyntaxCorpusTests.cs) ·
[Testing guide](../tests/README.md).
