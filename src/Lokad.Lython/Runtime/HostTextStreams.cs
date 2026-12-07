using System.Numerics;
using System.Text;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed class HostTextInputHandle : IPyRenderableValue, IPyAsyncIteratorValue
{
    // The host capability/run-state are back-pointers; a partially consumed
    // admitted line is shared by scalar, readline and read-to-end operations.

    private readonly ILythonTextInput? _input;
    private readonly ExecutionState _state;

    internal bool IsAvailable => _input is not null;

    private PyString _pendingLine = PyString.Empty;
    private int _pendingOffset;

    internal async ValueTask<int> ReadSymbolAsync(LythonSourceSpan span, bool asynchronous)
    {
        if (_input is null) throw RuntimeErrors.Capability("standard input is not available.", span);
        _state.CheckExecution(span);
        if (_pendingOffset >= _pendingLine.ByteLength)
        {
            var line = await ReadHostLineAsync(span, asynchronous).ConfigureAwait(false);
            if (line is null || line.ByteLength == 0) return -1;
            _pendingLine = line;
        }
        Rune.DecodeFromUtf8(_pendingLine.Utf8Span[_pendingOffset..], out var rune, out var consumed);
        _pendingOffset += consumed;
        if (_pendingOffset == _pendingLine.ByteLength)
            _state.MemoryGovernor.RefundUnpublishedValue(DetachPendingLine());
        return rune.Value;
    }

    private PyString DetachPendingLine()
    {
        var line = _pendingLine;
        _pendingLine = PyString.Empty;
        _pendingOffset = 0;
        return line;
    }

    private PyString PrependPending(PyString tail, LythonSourceSpan? span)
    {
        if (_pendingOffset >= _pendingLine.ByteLength) return tail;
        if (tail.ByteLength == 0) return TakePendingLine(span);
        var builder = new GovernedByteBuilder(_state.MemoryGovernor, span);
        try
        {
            builder.Append(_pendingLine.Utf8Span[_pendingOffset..]);
            builder.Append(tail);
            var result = builder.ToPyStringAndRelease();
            _state.MemoryGovernor.RefundUnpublishedValue(DetachPendingLine());
            return result;
        }
        finally
        {
            try { builder.Release(); }
            finally { _state.MemoryGovernor.RefundUnpublishedValue(tail); }
        }
    }

    public HostTextInputHandle(ILythonTextInput? input, ExecutionState state)
    {
        _input = input;
        _state = state;
    }

    public PyString ReadAll(LythonSourceSpan? span)
    {
        if (_input is null)
        {
            throw RuntimeErrors.Capability("standard input is not available.", span);
        }

        _state.CheckExecution(span);
        var utf8 = HostOperation.Await(_input, () => _input.ReadToEndUtf8Async(_state.CancellationToken), "stdin.read", span, _state.MemoryGovernor);
        return PrependPending(LythonRuntime.DecodeUtf8Text(utf8, _state.MemoryGovernor, span, _state), span);
    }

    public async ValueTask<PyString> ReadAllAsync(LythonSourceSpan? span)
    {
        if (_input is null)
        {
            throw RuntimeErrors.Capability("standard input is not available.", span);
        }

        _state.CheckExecution(span);
        var utf8 = await HostOperation.AwaitAsync(() => _input.ReadToEndUtf8Async(_state.CancellationToken), "stdin.read", span, _state.MemoryGovernor).ConfigureAwait(false);
        return PrependPending(LythonRuntime.DecodeUtf8Text(utf8, _state.MemoryGovernor, span, _state), span);
    }

    internal async ValueTask<PyString?> ReadLineAsync(LythonSourceSpan? span, bool asynchronous)
    {
        if (_pendingOffset < _pendingLine.ByteLength) return TakePendingLine(span);
        return await ReadHostLineAsync(span, asynchronous).ConfigureAwait(false);
    }

    public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);

    public PyIterationResult TryMoveNext() => MoveNextAsync(false).GetAwaiter().GetResult();

    public ValueTask<PyIterationResult> TryMoveNextAsync() => MoveNextAsync(true);

    private async ValueTask<PyIterationResult> MoveNextAsync(bool asynchronous)
    {
        var line = await ReadLineAsync(null, asynchronous).ConfigureAwait(false);
        return line is null ? PyIterationResult.End : PyIterationResult.Yield(line);
    }

    private PyString TakePendingLine(LythonSourceSpan? span)
    {
        _state.CheckExecution(span);
        var original = _pendingLine;
        var pending = original.SliceByByteRange(_pendingOffset, original.ByteLength, span: span);
        try { _state.CheckExecution(span); }
        catch
        {
            if (!ReferenceEquals(pending, original)) _state.MemoryGovernor.RefundUnpublishedValue(pending);
            throw;
        }
        DetachPendingLine();
        // A borrowed suffix transfers backing ownership before the old shell is refunded.
        if (!ReferenceEquals(pending, original)) _state.MemoryGovernor.RefundUnpublishedValue(original);
        return pending;
    }

    private async ValueTask<PyString?> ReadHostLineAsync(LythonSourceSpan? span, bool asynchronous)
    {
        if (_input is null)
        {
            throw RuntimeErrors.Capability("standard input is not available.", span);
        }

        _state.CheckExecution(span);
        var utf8 = asynchronous
            ? await HostOperation.AwaitAsync(() => _input.ReadLineUtf8Async(_state.CancellationToken), "stdin.readline", span, _state.MemoryGovernor).ConfigureAwait(false)
            : HostOperation.Await(_input, () => _input.ReadLineUtf8Async(_state.CancellationToken), "stdin.readline", span, _state.MemoryGovernor);
        return utf8 is { } bytes ? LythonRuntime.DecodeUtf8Text(bytes, _state.MemoryGovernor, span, _state) : null;
    }

    public PyString RenderPython(PyRenderingContext context) => PyString.FromString("<stdin>");

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

}

internal sealed class HostTextOutputHandle : IPyRenderableValue
{
    // The run owns the capture, and the host owns its optional output stream.
    private readonly GovernedByteBuilder _capture;
    private readonly ILythonTextOutput? _output;
    private readonly string _name;
    private readonly ExecutionState _state;

    public HostTextOutputHandle(ILythonTextOutput? output, GovernedByteBuilder capture, string name, ExecutionState state)
    {
        _output = output;
        _capture = capture;
        _name = name;
        _state = state;
    }

    public BigInteger Write(PyString text, LythonSourceSpan? span)
    {
        if (_output is { } output)
        {
            HostOperation.RequireSynchronousCapability(output, _name + ".write", span);
            _state.CheckExecution(span);
        }

        _capture.Append(text);

        if (_output is { } hostOutput)
        {
            HostOperation.Await(hostOutput, () => hostOutput.WriteUtf8Async(text.Utf8Bytes, _state.CancellationToken), _name + ".write", span, _state.MemoryGovernor);
        }

        return new BigInteger(text.Length);
    }

    public async ValueTask<BigInteger> WriteAsync(PyString text, LythonSourceSpan? span)
    {
        _capture.Append(text);

        if (_output is { } output)
        {
            _state.CheckExecution(span);
            await HostOperation.AwaitAsync(() => output.WriteUtf8Async(text.Utf8Bytes, _state.CancellationToken), _name + ".write", span, _state.MemoryGovernor).ConfigureAwait(false);
        }

        return new BigInteger(text.Length);
    }

    public object Flush(LythonSourceSpan? span)
    {
        if (_output is not { } output)
        {
            return PyNone.Instance;
        }

        _state.CheckExecution(span);
        HostOperation.Await(output, () => output.FlushAsync(_state.CancellationToken), _name + ".flush", span, _state.MemoryGovernor);
        return PyNone.Instance;
    }

    public async ValueTask<object> FlushAsync(LythonSourceSpan? span)
    {
        if (_output is not { } output)
        {
            return PyNone.Instance;
        }

        _state.CheckExecution(span);
        await HostOperation.AwaitAsync(() => output.FlushAsync(_state.CancellationToken), _name + ".flush", span, _state.MemoryGovernor).ConfigureAwait(false);
        return PyNone.Instance;
    }

    public PyString RenderPython(PyRenderingContext context) => PyString.FromString(_name);

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
}

internal sealed class PyCompletedProcess : IPyRenderableValue
{
    public PyCompletedProcess(object args, BigInteger returnCode, object stdout, object stderr)
    {
        Args = args;
        ReturnCode = returnCode;
        Stdout = stdout;
        Stderr = stderr;
    }

    public object Args { get; }

    public BigInteger ReturnCode { get; }

    public object Stdout { get; }

    public object Stderr { get; }

    public PyString RenderPython(PyRenderingContext context) => PyString.FromString($"CompletedProcess(returncode={ReturnCode})");

    public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
}
