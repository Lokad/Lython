using System.Numerics;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    internal sealed partial class ExecutionContext
    {
        internal sealed class TextFileHandle : IPyAsyncContextManager, IPyIteratorValue, IPyAsyncIteratorValue, IExecutionResource
        {
            private TextFileHandle(
                string path,
                TextFileState state,
                OpenedByteFile file,
                ExecutionContext context,
                TextEncodingMode encoding,
                TextErrorMode errors)
            {
                Path = path;
                _state = state;
                _file = file;
                _services = context.State;
                _encoding = encoding;
                _errors = errors;
            }

            private readonly TextFileState _state;
            private readonly OpenedByteFile _file;
            private bool _closed;
            // File work needs run-wide services, not the opening call's locals.
            // Reader and writer state follow the same lifetime rule.
            private readonly ExecutionState _services;
            private readonly TextEncodingMode _encoding;
            private readonly TextErrorMode _errors;

            public string Path { get; }

            public string Mode => FileOpenModeName(_state.Mode);

            public string EncodingName => TextEncodingName(_encoding);

            public string ErrorsName => TextErrorName(_errors);

            public bool IsClosed => _closed || _file.IsClosed;

            public bool IsReadable()
            {
                EnsureOpen();
                return _state is ChunkedTextFileReadState;
            }

            public bool IsWritable()
            {
                EnsureOpen();
                return _state is TextFileWriteState;
            }

            public bool IsSeekable()
            {
                EnsureOpen();
                return false;
            }

            public BigInteger Tell() => TellCoreAsync(false).GetAwaiter().GetResult();

            public ValueTask<BigInteger> TellAsync() => TellCoreAsync(true);

            private ValueTask<BigInteger> TellCoreAsync(bool asynchronous)
            {
                if (_state is TextFileWriteState) return TellWriterAsync(asynchronous);
                EnsureOpen();
                if (IsUtf16Encoding(_encoding))
                    throw new LythonRuntimeException(
                        "NotImplementedError", "file.tell() decoding-position cookies are unsupported for UTF-16 readers.", null);
                return new ValueTask<BigInteger>(RequireReader().Position);
            }

            private async ValueTask<BigInteger> TellWriterAsync(bool asynchronous)
            {
                // Publish pending text before consulting the cursor. In append
                // mode only the host knows where the accepted bytes landed.
                await FlushCoreAsync(asynchronous).ConfigureAwait(false);
                return new BigInteger(_file.Position(null));
            }

            public object Flush() => FlushCoreAsync(false).GetAwaiter().GetResult();

            public ValueTask<object> FlushAsync() => FlushCoreAsync(true);

            private async ValueTask<object> FlushCoreAsync(bool asynchronous)
            {
                EnsureOpen();
                try
                {
                    if (_state is TextFileWriteState writer)
                        await writer.FlushAsync(null, asynchronous).ConfigureAwait(false);
                    return PyNone.Instance;
                }
                finally
                {
                    if (_file.IsClosed) await CompleteCloseAsync(asynchronous).ConfigureAwait(false);
                }
            }

            public object Seek(LythonSourceSpan span)
                => throw new LythonRuntimeException("NotImplementedError", "file.seek(...) is not supported by Lython text handles.", span);

            // Open handles retain a small shell beside governed buffers; charge one table
            // slot at every construction site. Paths alias shared literals, governed
            // computed strings, or guest-owned arguments, so they need no second charge.
            private const long FileHandleValueBytes = 320;

            private static void ChargeFileHandleValue(MemoryGovernor governor, LythonSourceSpan? span)
            {
                governor.Reserve(FileHandleValueBytes, span);
                governor.Commit(FileHandleValueBytes);
            }

            internal static TextFileHandle Open(string path, FileOpenMode mode, ExecutionContext context,
                TextEncodingMode encoding = TextEncodingMode.Utf8, TextErrorMode errors = TextErrorMode.Strict,
                TextNewlineMode newline = TextNewlineMode.TranslateUniversal)
                => OpenAsync(path, mode, context, encoding, errors, newline, false).GetAwaiter().GetResult();

            internal static async ValueTask<TextFileHandle> OpenAsync(string path, FileOpenMode mode, ExecutionContext context,
                TextEncodingMode encoding = TextEncodingMode.Utf8, TextErrorMode errors = TextErrorMode.Strict,
                TextNewlineMode newline = TextNewlineMode.TranslateUniversal, bool asynchronous = true)
            {
                context.CheckExecution(null);
                ChargeFileHandleValue(context.MemoryGovernor, null);
                var file = new OpenedByteFile(context.State);
                TextFileState? state = null;
                TextFileHandle? handle = null;
                try
                {
                    state = mode == FileOpenMode.Read
                        ? new ChunkedTextFileReadState(file, context, encoding, errors, newline, ChunkedTextFileReadState.DefaultWindowBytes)
                        : new TextFileWriteState(file, mode, context, encoding, errors, newline);
                    handle = new TextFileHandle(path, state, file, context, encoding, errors);
                    context.State.TrackOpenResource(handle);
                    await file.OpenAsync(path, HostOpenOptions(mode), null, asynchronous).ConfigureAwait(false);
                    if (state is ChunkedTextFileReadState reader) reader.SetLengthHint(file.LengthHint(null));
                    else if (mode == FileOpenMode.Append) ((TextFileWriteState)state).InitializePreamble(file.Position(null));
                    context.CheckExecution(null);
                    return handle;
                }
                catch
                {
                    if (handle is not null)
                    {
                        try { await handle.CompleteCloseAsync(asynchronous).ConfigureAwait(false); }
                        catch (Exception exception) when (exception is not OutOfMemoryException) { }
                    }
                    else await file.CloseAfterFailureAsync(null, asynchronous).ConfigureAwait(false);
                    if (state is ChunkedTextFileReadState) context.MemoryGovernor.Release(ChunkedTextFileReadState.ShellBytes);
                    context.MemoryGovernor.Release(FileHandleValueBytes);
                    throw;
                }
            }

            public object Enter() { EnsureOpen(); return this; }

            ValueTask IExecutionResource.CloseForExecutionAsync(ExecutionContext context, bool asynchronous)
                => CloseAsync(asynchronous);

            object IPyContextManager.Enter() => Enter();

            ValueTask<object> IPyAsyncContextManager.EnterAsync() => ValueTask.FromResult<object>(Enter());

            bool IPyContextManager.Exit(object exceptionType, object exceptionValue, object traceback)
            {
                Exit();
                return false;
            }

            public void Exit() => CloseAsync(false).GetAwaiter().GetResult();

            public ValueTask ExitAsync() => CloseAsync(true);

            private async ValueTask CloseAsync(bool asynchronous)
            {
                if (_closed) return;
                try
                {
                    if (!_file.IsClosed && _state is TextFileWriteState writer &&
                        _services.MemoryGovernor.AdmissionFailure is null && !_services.CancellationRequested)
                        await writer.FlushAsync(null, asynchronous).ConfigureAwait(false);
                }
                catch (LythonRuntimeException failure) when (failure.Attribution?.Reason == LythonFailureReason.Cancelled)
                {
                    await _file.CloseAfterFailureAsync(null, asynchronous).ConfigureAwait(false);
                    throw;
                }
                finally { await CompleteCloseAsync(asynchronous).ConfigureAwait(false); }
            }

            private async ValueTask CompleteCloseAsync(bool asynchronous)
            {
                if (_closed) return;
                _closed = true;
                _services.UntrackOpenResource(this);
                try { await _file.CloseAsync(null, asynchronous).ConfigureAwait(false); }
                finally
                {
                    if (_state is TextFileWriteState writer) writer.Release();
                    if (_state is ChunkedTextFileReadState reader) reader.Release();
                }
            }

            async ValueTask<bool> IPyAsyncContextManager.ExitAsync(object exceptionType, object exceptionValue, object traceback)
            {
                await ExitAsync().ConfigureAwait(false);
                return false;
            }

            internal ValueTask<int> ReadSymbolAsync(bool asynchronous)
            {
                EnsureOpen();
                return RequireReader().ReadSymbolAsync(asynchronous);
            }

            public PyString Read() => Read(-1);

            public PyString Read(int size)
            {
                EnsureOpen();
                return RequireReader().Read(size);
            }

            public PyString ReadLine() => ReadLine(-1);

            internal ChunkedTextFileReadState? BufferedSearchReader(ExecutionState state)
                => !IsClosed && ReferenceEquals(_services, state) && _state is ChunkedTextFileReadState { CanBatchPrefixSearch: true } reader
                    ? reader : null;

            public PyString ReadLine(int size)
            {
                EnsureOpen();
                return RequireReader().ReadLine(size);
            }

            internal void CheckCsvReadReentry()
            {
                if (_state is ChunkedTextFileReadState reader) reader.ThrowIfReading();
            }

            internal ValueTask<int> ReadCsvLine(CsvRecordSource source, Memory<ExecutableSlot>? destination, bool asynchronous,
                CsvDictReaderObject? dictionary = null)
            {
                EnsureOpen();
                return RequireReader().ReadCsvLine(source, destination, asynchronous, dictionary);
            }

            public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);

            public PyIterationResult TryMoveNext() => LineResult(ReadLine());

            public ValueTask<PyIterationResult> TryMoveNextAsync()
            {
                var line = ReadLineAsync(-1);
                return line.IsCompletedSuccessfully ? new(LineResult(line.GetAwaiter().GetResult())) : AwaitNextLineAsync(line);
            }

            private static async ValueTask<PyIterationResult> AwaitNextLineAsync(ValueTask<PyString> line)
                => LineResult(await line.ConfigureAwait(false));

            private static PyIterationResult LineResult(PyString line)
                => line.IsTruthy() ? PyIterationResult.Yield(line) : PyIterationResult.End;

            public ValueTask<PyString> ReadAsync(int size)
            {
                EnsureOpen();
                return RequireReader().ReadAsync(size);
            }

            public ValueTask<PyString> ReadLineAsync(int size)
            {
                EnsureOpen();
                return RequireReader().ReadLineAsync(size);
            }

            public async ValueTask<PyList> ReadLinesAsync(long hint, bool asynchronous)
            {
                EnsureOpen();
                var reader = RequireReader();
                var items = new PyList([], _services.MemoryGovernor, null);
                long totalCharacters = 0;
                while (true)
                {
                    var line = asynchronous ? await reader.ReadLineAsync(-1).ConfigureAwait(false) : reader.ReadLine(-1);
                    if (!line.IsTruthy())
                    {
                        break;
                    }

                    items.Add(line);
                    if (hint > 0 && (totalCharacters += line.Length) > hint)
                    {
                        break;
                    }
                }

                return items;
            }

            public BigInteger Write(PyString text) => WriteAsync(text, false).GetAwaiter().GetResult();

            internal ValueTask<BigInteger> WriteAsync(PyString text, bool asynchronous)
            {
                EnsureOpen();
                var pending = RequireWriter().WriteAsync(text, asynchronous);
                return pending.IsCompletedSuccessfully ? pending : CompleteWriteAsync(pending, asynchronous);
            }

            internal ValueTask<BigInteger> WriteUtf8Async(ReadOnlyMemory<byte> utf8, bool asynchronous)
            {
                EnsureOpen();
                var pending = RequireWriter().WriteAsync(utf8, asynchronous);
                return pending.IsCompletedSuccessfully ? pending : CompleteWriteAsync(pending, asynchronous);
            }

            private async ValueTask<BigInteger> CompleteWriteAsync(ValueTask<BigInteger> pending, bool asynchronous)
            {
                try { return await pending.ConfigureAwait(false); }
                finally { if (_file.IsClosed) await CompleteCloseAsync(asynchronous).ConfigureAwait(false); }
            }

            public object WriteLines(object value, LythonSourceSpan span, ExecutionContext context)
            {
                EnsureOpen();
                foreach (var item in PyIteration.Cursor.Create(value, span, context))
                {
                    if (!PyStringOps.TryAsString(item, out var text))
                        throw new LythonRuntimeException("TypeError", "file.writelines(lines) expects an iterable of strings.", span);
                    _ = Write(text);
                }
                return PyNone.Instance;
            }

            internal async ValueTask<object> WriteLinesAsync(object value, LythonSourceSpan span, ExecutionContext context)
            {
                EnsureOpen();
                await foreach (var item in PyIteration.Cursor.ForAsyncEnumeration(value, span, context).ConfigureAwait(false))
                {
                    if (!PyStringOps.TryAsString(item, out var text))
                        throw new LythonRuntimeException("TypeError", "file.writelines(lines) expects an iterable of strings.", span);
                    _ = await WriteAsync(text, true).ConfigureAwait(false);
                }
                return PyNone.Instance;
            }

            private ChunkedTextFileReadState RequireReader()
                => _state as ChunkedTextFileReadState
                    ?? throw new LythonRuntimeException(ModuleException("io", "UnsupportedOperation"), "not readable", null);

            private TextFileWriteState RequireWriter()
                => _state as TextFileWriteState
                    ?? throw new LythonRuntimeException(ModuleException("io", "UnsupportedOperation"), "not writable", null);

            internal void EnsureOpen()
            {
                if (IsClosed)
                {
                    throw new LythonRuntimeException("ValueError", "I/O operation on closed file", null);
                }
            }

        }

        internal abstract class TextFileState(FileOpenMode mode)
        {
            public FileOpenMode Mode { get; } = mode;
        }
    }
}
