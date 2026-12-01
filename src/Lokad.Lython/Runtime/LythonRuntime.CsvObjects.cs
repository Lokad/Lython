using System.Buffers;
using System.Globalization;
using System.Numerics;
using System.Text.Encodings.Web;
using System.Text;
using System.Text.Json;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime.Numbers;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    // Readers are Python iterators: every access drives the same record source,
    // and a caught pull error does not permanently fault the reader object.
    internal sealed class CsvReaderObject : IPyTruthyValue, IPyAsyncIteratorValue, IPyRenderableValue, IEnumerable<object>
    {
        public CsvReaderObject(CsvRecordSource records) => Records = records;

        public CsvRecordSource Records { get; }

        public int LineNum => Records.PhysicalLineCount;

        // Readers stream single-pass: materialize with list(reader) for
        // indexing, slicing or a length. Truth testing and rendering never
        // pull input.
        public bool IsTruthy() => true;

        public PyIterationResult TryMoveNext()
        {
            if (Records.TryMoveNext(out var row))
            {
                return PyIterationResult.Yield(Records.AdoptRecord(row));
            }

            return PyIterationResult.End;
        }

        public async ValueTask<PyIterationResult> TryMoveNextAsync()
        {
            var row = (object[]?)await Records.TryMoveNextAsync().ConfigureAwait(false);
            return row is null ? PyIterationResult.End : PyIterationResult.Yield(Records.AdoptRecord(row));
        }

        public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);

        public PyString RenderPython(PyRenderingContext context) => PyString.FromString("<csv.reader object>");

        public PyString RenderInterpolated(PyRenderingContext context) => PyString.FromString("<csv.reader object>");

        public IEnumerator<object> GetEnumerator() => Iterate().GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class CsvDictReaderObject : IPyTruthyValue, IPyAsyncIteratorValue, IPyRenderableValue,
        IPyMutableDynamicAttributes, IPyAsyncDynamicAttributes, IEnumerable<object>
    {
        private object _fieldNames;
        private object _restKey;
        private object _restValue;
        private readonly ExecutionContext _context;
        private readonly LythonSourceSpan _span;
        public CsvRecordSource Rows { get; }
        private readonly CsvReaderObject _reader;
        private PyDict.RecordKeys? _recordKeys;
        private PyDict.RecordKeys? _privateRecordKeys;
        private bool _fieldNamesExposed;
        private ExecutableSlot _lineNumber = ExecutableSlot.FromInteger(0);

        public CsvDictReaderObject(CsvRecordSource rows, object fieldNames, object restKey, object restValue,
            ExecutionContext context, LythonSourceSpan span)
        {
            Rows = rows; _fieldNames = fieldNames; _restKey = restKey; _restValue = restValue;
            _context = context; _span = span; _reader = new CsvReaderObject(rows);
            _fieldNamesExposed = fieldNames is not PyNone;
        }
        public bool IsTruthy() => true;
        public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "fieldnames" => ExposeFieldNamesAsync(false).GetAwaiter().GetResult(),
                "restkey" => _restKey, "restval" => _restValue,
                "line_num" => _lineNumber.Object.RequireNotNull(), "reader" => _reader,
                _ => MissingMemberValue.Instance,
            };
            return !ReferenceEquals(value, MissingMemberValue.Instance) || IteratorMembers.TryGetMember(this, name, out value);
        }
        public async ValueTask<(bool Found, object Value)> TryGetMemberAsync(string name, ExecutionContext context, LythonSourceSpan span)
            => name == "fieldnames" ? (true, await ExposeFieldNamesAsync(true).ConfigureAwait(false))
                : TryGetMember(name, out var value) ? (true, value) : (false, PyNone.Instance);
        public bool TrySetMember(string name, object value)
        {
            switch (name)
            {
                case "fieldnames":
                    _fieldNamesExposed = true;
                    _privateRecordKeys = null;
                    _fieldNames = value;
                    return true;
                case "restkey": _restKey = value; return true;
                case "restval": _restValue = value; return true;
                case "line_num": _lineNumber.Object = value; return true;
                default: return false;
            }
        }
        private ValueTask<object> ExposeFieldNamesAsync(bool asynchronous)
        {
            _fieldNamesExposed = true;
            _privateRecordKeys = null;
            return GetFieldNamesAsync(asynchronous);
        }

        internal PyDict.RecordKeys? PrivateLayout(int width)
            => _privateRecordKeys is { } layout && layout.Count == width ? layout : null;

        private async ValueTask<object> GetFieldNamesAsync(bool asynchronous)
        {
            if (_fieldNames is PyNone)
            {
                var row = (object[]?)(asynchronous
                    ? await Rows.TryMoveNextAsync().ConfigureAwait(false) : Rows.ReadNext(null));
                if (row is not null) _fieldNames = Rows.AdoptRecord(row);
            }
            _lineNumber.SetInteger(Rows.PhysicalLineCount);
            return _fieldNames;
        }
        public PyIterationResult TryMoveNext() => Next(false).GetAwaiter().GetResult();
        public ValueTask<PyIterationResult> TryMoveNextAsync() => Next(true);

        private ValueTask<PyIterationResult> Next(bool asynchronous)
        {
            _context.CheckExecution(_span);
            var hasInteger = _lineNumber.TryGetInteger(out var count);
            return hasInteger && count != 0 ? ReadFirstRow(asynchronous)
                : ReadWithHeaderAsync(hasInteger, asynchronous);
        }

        private async ValueTask<PyIterationResult> ReadWithHeaderAsync(bool lineNumberIsIntegerZero, bool asynchronous)
        {
            var needsHeader = lineNumberIsIntegerZero;
            if (!lineNumberIsIntegerZero)
            {
                // DictReader allows guest-assigned values and honors their protocols.
                var lineNumber = _lineNumber.Object.RequireNotNull();
                var zero = asynchronous
                    ? await EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.Equal, lineNumber, BigInteger.Zero, _context, _span).ConfigureAwait(false)
                    : EvaluateBinaryOperator(BinaryOperatorSyntax.Equal, lineNumber, BigInteger.Zero, _context, _span);
                needsHeader = asynchronous ? await IsTruthyAsync(zero, _context, _span).ConfigureAwait(false)
                    : LythonRuntime.IsTruthy(zero, _context, _span);
            }
            if (needsHeader)
                _ = await GetFieldNamesAsync(asynchronous).ConfigureAwait(false);
            return await ReadFirstRow(asynchronous).ConfigureAwait(false);
        }

        private ValueTask<object?> ReadRow(bool asynchronous)
            => asynchronous ? Rows.TryMoveNextAsync(this) : new(Rows.ReadNext(this));

        private ValueTask<PyIterationResult> ReadFirstRow(bool asynchronous)
        {
            var next = ReadRow(asynchronous);
            if (!next.IsCompleted) return CompleteRowsAsync(next, asynchronous);
            var row = next.GetAwaiter().GetResult();
            if (row is null) return new(PyIterationResult.End);
            return row is PyDict completed ? new(PublishParserRecord(completed))
                : CompleteRowsAsync(new(row), asynchronous);
        }

        private PyIterationResult PublishParserRecord(PyDict record)
        {
            _lineNumber.SetInteger(Rows.PhysicalLineCount);
            return PyIterationResult.Yield(record);
        }

        private async ValueTask<PyIterationResult> CompleteRowsAsync(ValueTask<object?> first, bool asynchronous)
        {
            var firstRow = await first.ConfigureAwait(false);
            if (firstRow is null) return PyIterationResult.End;
            if (firstRow is PyDict published) return PublishParserRecord(published);
            _lineNumber.SetInteger(Rows.PhysicalLineCount);
            object[]? row = (object[])firstRow;
            try
            {
                // A skipped blank updates line_num only if it was the first
                // pull. Publication of a finished dictionary updates it again.
                while (row.Length == 0)
                {
                    var blank = row;
                    row = null;
                    Rows.ReleaseRecord(blank);
                    var next = await ReadRow(asynchronous).ConfigureAwait(false);
                    if (next is null) return PyIterationResult.End;
                    if (next is PyDict completed) return PublishParserRecord(completed);
                    row = (object[])next;
                }
                var fields = await GetFieldNamesAsync(asynchronous).ConfigureAwait(false);
                var recordKeys = _recordKeys;
                if (fields is PyList unchanged &&
                    recordKeys?.TryAdoptRecord(unchanged, row, _context, _span) is { } adopted)
                {
                    row = null; // The dictionary now owns this funded capacity.
                    return PyIterationResult.Yield(adopted);
                }
                if (fields is PyList names && HasStringFieldNames(names))
                {
                    // Native string headers cannot run guest callbacks. Construct
                    // the whole record at its admitted capacity, preserving first
                    // insertion order and the last value for duplicate names.
                    var capacity = checked(names.Count + (row.Length > names.Count ? 1 : 0));
                    var record = _recordKeys?.CreateRecord(_context, _span, capacity)
                        ?? new PyDict(capacity, _context.MemoryGovernor, _span);
                    for (var i = 0; i < names.Count; i++)
                    {
                        _context.CheckExecution(_span);
                        record.SetRecordItem((PyString)names[i], i < row.Length ? row[i] : _restValue, _context, _span);
                    }
                    if (row.Length > names.Count)
                    {
                        using var ambient = PyStructuralGuard.PushAmbient(_context, _span);
                        record.SetItem(ValidateDictionaryKey(_restKey, _span),
                            RestFields(row, new BigInteger(names.Count)));
                    }
                    _recordKeys = record.ShareRecordKeys(_context, _span);
                    if (!_fieldNamesExposed && ReferenceEquals(_fieldNames, names) &&
                        _recordKeys is { } layout && layout.MatchesCsvFields(names, row.Length, _context, _span))
                        _privateRecordKeys = layout;
                    else _privateRecordKeys = null;
                    return PyIterationResult.Yield(record);
                }
                var result = new PyDict(_context.MemoryGovernor, _span);
                await using (var keys = asynchronous ? await PyIteration.Cursor.CreateAsync(fields, _span, _context).ConfigureAwait(false)
                    : PyIteration.Cursor.Create(fields, _span, _context))
                {
                    for (var i = 0; ; i++)
                    {
                        var key = asynchronous ? await keys.TryMoveNextAsync().ConfigureAwait(false)
                            : keys.TryMoveNext();
                        if (!key.HasValue || i >= row.Length) break;
                        Store(key.Value, row[i]);
                    }
                }
                fields = await GetFieldNamesAsync(asynchronous).ConfigureAwait(false);
                var length = (BigInteger)(asynchronous ? await LenAsync([fields], _span, _context).ConfigureAwait(false) : Len([fields], _span, _context));
                if (length < row.Length) Store(_restKey, RestFields(row, length));
                else if (length > row.Length)
                {
                    var tail = asynchronous ? await ReadSliceValueAsync(fields, new BigInteger(row.Length), null, null, _span, _context).ConfigureAwait(false)
                        : ReadSliceValue(fields, new BigInteger(row.Length), null, null, _span, _context);
                    if (asynchronous)
                        await foreach (var key in PyIteration.Cursor.ForAsyncEnumeration(tail, _span, _context).ConfigureAwait(false))
                            Store(key, _restValue);
                    else foreach (var key in PyIteration.Cursor.Create(tail, _span, _context))
                             Store(key, _restValue);
                }
                return PyIterationResult.Yield(result);
                void Store(object key, object value)
                {
                    using var ambient = PyStructuralGuard.PushAmbient(_context, _span);
                    result.SetItem(ValidateDictionaryKey(key, _span), value);
                }
            }
            finally
            {
                if (row is not null) Rows.ReleaseRecord(row);
            }
        }

        private PyList RestFields(object[] row, BigInteger start)
        {
            var bounds = PyIndexing.NormalizeSliceBounds(row.Length, start, null, null, _span);
            var tail = new PyList(bounds.End - bounds.Start, _context.MemoryGovernor, _span);
            try
            {
                for (var i = bounds.Start; i < bounds.End; i++)
                {
                    _context.CheckExecution(_span);
                    tail.Add(row[i]);
                }
                return tail;
            }
            catch { tail.DiscardUnpublishedStorage(); throw; }
        }

        private bool HasStringFieldNames(PyList names)
        {
            for (var i = 0; i < names.Count; i++)
            {
                _context.CheckExecution(_span);
                if (names[i] is not PyString) return false;
            }
            return true;
        }

        public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);
        public IEnumerator<object> GetEnumerator() => Iterate().GetEnumerator();
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
        public PyString RenderPython(PyRenderingContext context) => PyString.FromString("<csv.DictReader object>");
        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
    }

    internal sealed class CsvWriterObject
    {
        public CsvWriterObject(CsvOptions options, object? writeTarget, ExecutionContext context, LythonSourceSpan span)
        {
            // Custom search data has at most 256 distinct lead bytes.
            var standard = CsvWriterMembers.UsesStandardFieldSearch(options);
            var bytes = standard ? 128L : 640L;
            var governor = context.MemoryGovernor;
            governor.Reserve(bytes, span);
            try
            {
                context.CheckExecution(span);
                FieldSearch = CsvWriterMembers.PrepareFieldSearch(options, standard, context, span);
                context.CheckExecution(span);
                MemoryGovernor = governor;
                Options = options;
                WriteTarget = writeTarget;
                governor.Commit(bytes);
            }
            catch { governor.ReleaseReserved(bytes); throw; }
        }

        internal readonly SearchValues<byte> FieldSearch;
        public readonly CsvOptions Options;
        // Native immutable handle or a callable captured once from a guest stream.
        public readonly object? WriteTarget;
        public readonly List<PyString> Rows = new();
        internal MemoryGovernor MemoryGovernor { get; }

        internal void AppendHistory(PyString row, LythonSourceSpan span)
        {
            if (Rows.Count == Rows.Capacity)
            {
                var previous = Rows.Capacity;
                var capacity = previous == 0 ? 4 : checked(previous * 2);
                using var replacement = MemoryGovernor.ReserveTemporary(checked(8L * capacity), span);
                Rows.Capacity = capacity;
                replacement.Commit(8L * capacity);
                MemoryGovernor.Release(8L * previous);
            }
            Rows.Add(row);
        }
    }

    internal sealed class CsvDictWriterObject : IPyMutableDynamicAttributes
    {
        public CsvDictWriterObject(CsvWriterObject writer, object fieldNames, object restValue, object extrasAction, LythonSourceSpan? span = null)
        {
            writer.MemoryGovernor.Reserve(64L, span); writer.MemoryGovernor.Commit(64L);
            Writer = writer; FieldNames = fieldNames; RestValue = restValue; ExtrasAction = extrasAction;
        }
        public CsvWriterObject Writer { get; }
        public object FieldNames { get; private set; }
        public object RestValue { get; private set; }
        public object ExtrasAction { get; private set; }
        public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "fieldnames" => FieldNames, "restval" => RestValue, "extrasaction" => ExtrasAction, "writer" => Writer,
                _ => MissingMemberValue.Instance,
            };
            return !ReferenceEquals(value, MissingMemberValue.Instance) || CsvDictWriterMembers.TryGetMember(this, name, out value);
        }
        public bool TrySetMember(string name, object value)
        {
            switch(name)
            {
                case "fieldnames": FieldNames = value; return true;
                case "restval": RestValue = value; return true;
                case "extrasaction": ExtrasAction = value; return true;
                default: return false;
            }
        }
    }

    internal static class CsvReaderMembers
    {
        public static bool TryGetMember(CsvReaderObject reader, string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "line_num" => new BigInteger(reader.LineNum),
                _ => MissingMemberValue.Instance
            };

            return !ReferenceEquals(value, MissingMemberValue.Instance) || IteratorMembers.TryGetMember(reader, name, out value);
        }
    }

    internal sealed class DictKeysView : IReadOnlyCollection<object>
    {
        private readonly PyDict _dict;

        public DictKeysView(PyDict dict)
        {
            _dict = dict;
        }

        internal PyDict Source => _dict;

        public int Count => _dict.Count;

        public IEnumerator<object> GetEnumerator() => _dict.Keys.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class DictValuesView : IReadOnlyCollection<object>
    {
        private readonly PyDict _dict;

        public DictValuesView(PyDict dict)
        {
            _dict = dict;
        }

        internal PyDict Source => _dict;

        public int Count => _dict.Count;

        public IEnumerator<object> GetEnumerator() => _dict.Values.GetEnumerator();

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    internal sealed class DictItemsView : IReadOnlyCollection<object>
    {
        private readonly PyDict _dict;

        public DictItemsView(PyDict dict)
        {
            _dict = dict;
        }

        internal PyDict Source => _dict;

        public int Count => _dict.Count;

        public IEnumerator<object> GetEnumerator()
            => EnumerateItems(_dict.GetEnumerator()).GetEnumerator();

        private IEnumerable<object> EnumerateItems(IEnumerator<KeyValuePair<object, object>> entries)
        {
            using (entries)
            {
                while (entries.MoveNext())
                {
                    var pair = entries.Current;
                    yield return _dict.OwnerMemoryGovernor is null
                        ? new PyTuple([pair.Key, pair.Value])
                        : new PyTuple([pair.Key, pair.Value], _dict.OwnerMemoryGovernor, _dict.AllocationSpan);
                }
            }
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static int IndexOfBytes(ReadOnlySpan<byte> haystack, ReadOnlySpan<byte> needle)
    {
        if (needle.Length == 0)
        {
            return 0;
        }

        for (var i = 0; i <= haystack.Length - needle.Length; i++)
        {
            if (haystack.Slice(i, needle.Length).SequenceEqual(needle))
            {
                return i;
            }
        }

        return -1;
    }

}
