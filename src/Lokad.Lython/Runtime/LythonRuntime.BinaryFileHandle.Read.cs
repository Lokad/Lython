using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    internal sealed partial class ExecutionContext
    {
        internal sealed partial class BinaryFileHandle
        {
            private static readonly PyBytes EmptyRead = new([]);

            private async ValueTask RefillAsync(LythonSourceSpan? span, bool asynchronous)
            {
                if (_windowConsumed < _windowLength || _eof) return;
                _services.CheckExecution(span);
                if (_window.Length == 0)
                {
                    _services.MemoryGovernor.Reserve(_windowBytes, span);
                    try
                    {
                        _services.CheckExecution(span);
                        _window = new byte[_windowBytes];
                    }
                    catch { _services.MemoryGovernor.ReleaseReserved(_windowBytes); throw; }
                    _services.MemoryGovernor.Commit(_windowBytes);
                }
                var count = await _file.ReadAsync(_window, span, asynchronous).ConfigureAwait(false);
                _windowLength = count;
                _windowConsumed = 0;
                _eof = count == 0;
            }

            private async ValueTask<PyBytes> ReadAsync(long size, bool line, LythonSourceSpan? span, bool asynchronous)
            {
                EnsureReadable(span);
                if (!line && size < -1)
                    throw new LythonRuntimeException("ValueError", "read length must be non-negative or -1", span);
                if (size == 0 || _eof)
                {
                    _services.CheckExecution(span);
                    return EmptyRead;
                }
                var result = new GovernedByteBuilder(_services.MemoryGovernor, span);
                try
                {
                    while (size != 0)
                    {
                        await RefillAsync(span, asynchronous).ConfigureAwait(false);
                        if (_eof) break;
                        _services.CheckExecution(span);
                        var count = _windowLength - _windowConsumed;
                        if (size > 0) count = (int)Math.Min(count, size);
                        var ended = false;
                        if (line)
                        {
                            for (var index = 0; index < count;)
                            {
                                _services.CheckExecution(span);
                                var length = Math.Min(1024, count - index);
                                var newline = _window.AsSpan(_windowConsumed + index, length).IndexOf((byte)'\n');
                                if (newline >= 0)
                                {
                                    count = index + newline + 1;
                                    ended = true;
                                    break;
                                }
                                index += length;
                            }
                        }
                        result.Append(_window.AsSpan(_windowConsumed, count));
                        _windowConsumed += count;
                        _position += count;
                        if (size > 0) size -= count;
                        if (ended) break;
                    }
                    return result.Length == 0 ? EmptyRead : result.ToPyBytesAndRelease();
                }
                finally { result.Release(); }
            }

            public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);
            public PyIterationResult TryMoveNext()
            {
                var line = ReadAsync(-1, line: true, null, asynchronous: false).GetAwaiter().GetResult();
                return line.Length == 0 ? PyIterationResult.End : PyIterationResult.Yield(line);
            }

            public async ValueTask<PyIterationResult> TryMoveNextAsync()
            {
                var line = await ReadAsync(-1, line: true, null, asynchronous: true).ConfigureAwait(false);
                return line.Length == 0 ? PyIterationResult.End : PyIterationResult.Yield(line);
            }
        }
    }
}
