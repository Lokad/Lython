# Lython zipfile Fixtures (Z0)

This directory contains CPython-authored archive fixtures for the contained
`zipfile` module. They pin the trusted behavior the implementation agrees
with; only tests read them, never production code.

Layout:

- `cases/<id>/case.json`: fixture manifest, trusted CPython 3.13 observations,
  and expected metadata/failure categories.
- `cases/<id>/input.zip`: the archive payload.

Rules (same hygiene as the openpyxl catalog):

- Fixtures must be small (each `input.zip` is at most 32 KB), synthetic, and
  public. Do not commit customer archives or private files.
- Every entry carries an explicit `date_time`; generation never consults the
  ambient clock. Regeneration is byte-identical for a fixed interpreter and zlib runtime.
- Compressed bytes may vary across zlib runtimes (recorded as `producerZlib` in
  each manifest). Assert content, metadata, CRCs, and behavior — never exact
  compressed bytes.
- Corrupt fixtures derive deterministically from a valid stored archive (byte
  flip or truncation); the manifest records the trusted CPython outcome
  (`testzip`, `is_zipfile`, `openError` type and message).

Regenerate the reference fixtures with CPython 3.13 from the repository root:

```powershell
python -X utf8 tools/NewZipFixtures.py
```

The generator checks duplicate order, CP437 decoding, descriptor flags and
corrupt outcomes. Other interpreters can generate fixtures for comparison. The
generator announces a different interpreter before writing and records the actual
producer in each manifest.

Validity gate: `ZipFixtureCatalogTests` reads every fixture with the
independent BCL reader plus raw byte checks and documents where BCL behavior
diverges from the Python contract (duplicate lookup, CRC validation, CP437 and
comment decoding, error categories). Lython's implementation must agree with
the manifests, not with BCL.
