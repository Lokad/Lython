using Lokad.Lython.Frontend;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    internal static LythonRuntimeException GeneratorRaisedStopIteration(
        LythonRuntimeException exception, ExecutionContext context, LythonSourceSpan span)
    {
        var cause = CreatePythonExceptionInstance(exception);
        return new LythonRuntimeException("RuntimeError", "generator raised StopIteration", span, exception)
        { PythonCause = cause, PythonContext = cause, SuppressPythonContext = true };
    }

    // The starmap pull owns the admitted activation until it drains, transfers
    // it to the frame driver or materializes a Python iterator.
    internal readonly record struct StagedGeneratorYield(ExecutionContext? Frame, LythonSourceSpan? Span,
        PyGeneratorFunction? Function = null, BoundFunctionArguments Arguments = default)
    {
        internal bool HasValue => Frame is not null || Function is not null;

        internal StagedGeneratorYield EnsureFrame()
            => Function is null ? this : new(Function.CreateAdmittedFrame(Arguments, Span!), Span);

        internal PyGenerator Materialize(bool started = false) => new(Frame!, Span!, started);

        internal void Release()
        {
            if (Frame is not null) PyGenerator.CompleteFrame(Frame);
            else if (Function is not null) ReturnBoundArguments(Arguments, Function.CodeObject.ValueStorageCapacity);
        }
    }

    internal sealed class PyGenerator : IPyAsyncIteratorValue, IPyDynamicAttributes, IPyTruthyValue
    {
        private ExecutionContext? _frame;
        private readonly LythonSourceSpan _span;
        private bool _started, _completed, _running;
        public object ReturnValue { get; private set; } = PyNone.Instance;
        public MemoryGovernor? OwnerMemoryGovernor { get; }
        public LythonSourceSpan? AllocationSpan => _span;

        internal static long EstimateStorage(ExecutableCodeObject code)
            => checked(512L + 96L * (code.LocalNames.Count + code.LookupCacheCount + code.ExceptionRegions.Count));

        internal static long EstimateExpressionShell(ExecutableCodeObject code)
            => checked(EstimateStorage(code) + 256L + 96L * code.ScopeFacts.NonlocalNames.Count);

        internal static async ValueTask<object> CreateExpressionAsync(ExecutableCodeObject code,
            ExecutionContext context, object outerValue, LythonSourceSpan outerSpan, LythonSourceSpan span,
            bool asynchronous, bool privateFrame = false, PyFunctionBase? lookupOwner = null, int sharedLookupStart = -1)
        {
            // Fund the shell and its executable slots together before either
            // allocation or the effectful outer __iter__ call. Captures from
            // the parent have their own owner and admission.
            var shellBytes = EstimateExpressionShell(code);
            var totalBytes = checked(shellBytes + ExecutableSlotsBytes(code.ValueStorageCapacity) +
                ExecutableFrameExtraBytes(code, code.CapturedLocalSlots.Count));
            var governor = context.MemoryGovernor;
            governor.Reserve(totalBytes, span);
            governor.Commit(totalBytes);
            ExecutionContext? initialized = null;
            try
            {
                // A class suite's new __class__ cell belongs to its function
                // closure. Ordinary suite lookup deliberately skips that cell
                // and could otherwise select an enclosing class instead.
                var closure = context.IsClassBody ? context.FunctionClosureContext : context;
                var cells = CaptureExecutableClosures(code, closure, span);
                var frame = new ExecutionContext(context.FunctionClosureContext, code.ScopeFacts)
                { FunctionName = "<genexpr>", FirstPositionalParameterName = ".0" };
                frame.InitializeGeneratorExecution(code, default, cells, lookupOwner, sharedLookupStart, storagePrepaid: true);
                initialized = frame;
                var generator = privateFrame ? (object)frame : new PyGenerator(frame, span);
                var outer = asynchronous
                    ? await PyIteration.AcquireIteratorAsync(outerValue, outerSpan, context).ConfigureAwait(false)
                    : PyIteration.AcquireIterator(outerValue, outerSpan, context);
                // Invalid outer acquisition creates no escaping closure.
                // Admit retention before publishing the borrowed iterator.
                ChargeClosureRetention(context.FunctionClosureContext, governor, span);
                if (code.RequiresLocalVariableMirroring) EnableLexicalNamespaceMirroring(context.FunctionClosureContext);
                frame.SeedGeneratorOuter(outer);
                return generator;
            }
            catch
            {
                try { CompleteFrame(initialized); }
                // The initialized frame refunds its slots during cleanup;
                // a failed initializer leaves both charges with this factory.
                finally { governor.Release(initialized is null ? totalBytes : shellBytes); }
                throw;
            }
        }

        internal PyGenerator(ExecutableCodeObject code, ExecutionContext frame, LythonSourceSpan span,
            ExecutableCaptures closureCells, BoundFunctionArguments arguments, PyGeneratorFunction? lookupOwner = null)
            : this(frame, span)
        {
            frame.InitializeGeneratorExecution(code, arguments, closureCells, lookupOwner);
        }

        internal PyGenerator(ExecutionContext frame, LythonSourceSpan span, bool started = false)
        {
            _frame = frame;
            _span = span;
            OwnerMemoryGovernor = frame.MemoryGovernor;
            _started = started;
        }

        public bool IsTruthy() => true;
        public IEnumerable<object> Iterate() => PyIteration.EnumerateIterator(this);
        public PyIterationResult TryMoveNext() => Advance(PyNone.Instance, null);
        public ValueTask<PyIterationResult> TryMoveNextAsync() => AdvanceAsync(PyNone.Instance, null);

        // A foreign source retains its own authority. Its consumer must keep
        // checking the active command between ordinary, unbuffered pulls.
        internal bool CanBufferFor(ExecutionContext consumer)
            => ReferenceEquals(_frame?.State, consumer.State);

        // Only private drains borrow this admitted capacity. The last value
        // still crosses the ordinary advancement boundary before publication.
        internal bool AppendBatch(List<object> items, int? maximumItems)
        {
            var limit = Math.Min(items.Capacity, maximumItems ?? int.MaxValue);
            return items.Count < limit && AppendBatchCore(items, limit);
        }

        internal bool AppendBatch(PyList items)
            => items.Count < items.Capacity && AppendBatchCore(items, items.Capacity);

        private bool AppendBatchCore(object items, int limit)
        {
            var next = AdvanceBuffered(items, limit);
            if (!next.HasValue) return true;
            // Guest code may change a live PyList's capacity. Its final Add
            // can admit growth only after the frame and buffer borrow end.
            if (items is PyList list) list.Add(next.Value);
            else ((List<object>)items).Add(next.Value);
            return false;
        }

        internal ValueTask<bool> AppendBatchAsync(List<object> items, int? maximumItems)
        {
            var limit = Math.Min(items.Capacity, maximumItems ?? int.MaxValue);
            return items.Count < limit ? AppendBatchCoreAsync(items, limit) : new(false);
        }

        internal ValueTask<bool> AppendBatchAsync(PyList items)
            => items.Count < items.Capacity ? AppendBatchCoreAsync(items, items.Capacity) : new(false);

        private async ValueTask<bool> AppendBatchCoreAsync(object items, int limit)
        {
            var next = await AdvanceBufferedAsync(items, limit).ConfigureAwait(false);
            if (!next.HasValue) return true;
            if (items is PyList list) list.Add(next.Value);
            else ((List<object>)items).Add(next.Value);
            return false;
        }

        // Only same-command consumers borrow the existing yield destination.
        // Unsupported values leave the running frame before consumer protocols.
        internal PyIterationResult AdvanceBuffered(object destination, int limit, int start = 0)
            => Advance(PyNone.Instance, null, destination, limit, startOrArity: start);

        internal ValueTask<PyIterationResult> AdvanceBufferedAsync(object destination, int limit, int start = 0)
            => AdvanceAsync(PyNone.Instance, null, destination, limit, startOrArity: start);

        // Private callers must transfer a staged yield before starting the
        // callback. The ordinary result remains empty until that transfer.
        internal PyIterationResult AdvanceListYield(PyStarmapIterator consumer, int arity)
            => Advance(PyNone.Instance, null, destination: consumer, startOrArity: arity);

        internal ValueTask<PyIterationResult> AdvanceListYieldAsync(PyStarmapIterator consumer, int arity)
            => AdvanceAsync(PyNone.Instance, null, destination: consumer, startOrArity: arity);

        internal bool HasStagedListYield => _frame?.HasStagedListYield == true;

        internal void TransferStagedListYield(Span<ExecutableSlot> destination)
            => _frame!.TransferStagedListYield(destination);

        private PyIterationResult Advance(object sent, LythonRuntimeException? injected,
            object? destination = null, int limit = 0, int startOrArity = 0)
        {
            if (!CanAdvance(sent, injected)) return PyIterationResult.End;
            if (!_started && injected is not null) { Complete(); throw injected; }
            return AdvanceFrame(_frame!, _span, this, sent, injected, destination, limit, startOrArity);
        }

        internal static PyIterationResult AdvanceFrame(ExecutionContext frame, LythonSourceSpan span,
            PyGenerator? owner, object sent, LythonRuntimeException? injected, object? destination, int limit, int startOrArity)
        {
            var previousException = frame.State.CurrentException;
            var entered = false;
            try
            {
                EnterFrame(frame, span, owner, previousException, destination, limit, startOrArity);
                entered = true;
                frame.Resume(sent, injected);
                frame.Execute();
                return FinishAdvance(frame, owner);
            }
            catch (LythonRuntimeException exception)
            {
                CompleteFrame(frame, owner);
                PyFunctionBinding.AnnotateException(exception, frame, frame.FunctionName ?? "<generator>", span);
                if (exception.Identity == PythonExceptionIdentity.Builtin("StopIteration"))
                    throw GeneratorRaisedStopIteration(exception, frame, span);
                throw;
            }
            catch { CompleteFrame(frame, owner); throw; }
            finally { if (entered) LeaveFrame(frame, owner, previousException, destination is not null); }
        }

        private ValueTask<PyIterationResult> AdvanceAsync(object sent, LythonRuntimeException? injected,
            object? destination = null, int limit = 0, int startOrArity = 0)
            => AdvanceFrameAsync(_frame, _span, this, sent, injected, destination, limit, startOrArity);

        internal static async ValueTask<PyIterationResult> AdvanceFrameAsync(ExecutionContext? frame, LythonSourceSpan span,
            PyGenerator? owner, object sent, LythonRuntimeException? injected, object? destination, int limit, int startOrArity)
        {
            if (owner is not null)
            {
                if (!owner.CanAdvance(sent, injected)) return PyIterationResult.End;
                if (!owner._started && injected is not null) { owner.Complete(); throw injected; }
            }
            var previousException = frame!.State.CurrentException;
            var entered = false;
            try
            {
                EnterFrame(frame, span, owner, previousException, destination, limit, startOrArity);
                entered = true;
                frame.Resume(sent, injected);
                await frame.ExecuteAsync().ConfigureAwait(false);
                return FinishAdvance(frame, owner);
            }
            catch (LythonRuntimeException exception)
            {
                CompleteFrame(frame, owner);
                PyFunctionBinding.AnnotateException(exception, frame, frame.FunctionName ?? "<generator>", span);
                if (exception.Identity == PythonExceptionIdentity.Builtin("StopIteration"))
                    throw GeneratorRaisedStopIteration(exception, frame, span);
                throw;
            }
            catch { CompleteFrame(frame, owner); throw; }
            finally { if (entered) LeaveFrame(frame, owner, previousException, destination is not null); }
        }

        private bool CanAdvance(object sent, LythonRuntimeException? injected)
        {
            if (_running) throw new LythonRuntimeException("ValueError", "generator already executing", _span);
            if (_completed) { ReturnValue = PyNone.Instance; if (injected is not null) throw injected; return false; }
            if (!_started && sent is not PyNone)
                throw new LythonRuntimeException("TypeError", "can't send non-None value to a just-started generator", _span);
            return true;
        }

        private static void EnterFrame(ExecutionContext frame, LythonSourceSpan span, PyGenerator? owner,
            PyException? previousException, object? destination, int limit, int startOrArity)
        {
            frame.EnterFunctionCall(span);
            try { frame.EnterInterpreterFrame(span); }
            catch { frame.LeaveFunctionCall(); throw; }
            if (owner is not null) owner._running = true;
            frame.EnterExecutableSlots();
            frame.ResumeGeneratorException(previousException);
            if (owner is not null) owner._started = true;
            // Reentry and stack admission have succeeded. A rejected nested
            // pull must never overwrite the current advance's destination.
            if (destination is not null) frame.BufferYields(destination, limit, startOrArity);
        }

        private static void LeaveFrame(ExecutionContext frame, PyGenerator? owner, PyException? previousException,
            bool buffered)
        {
            if (buffered) frame.StopBufferingYields();
            if (owner is not null) owner._running = false;
            frame.State.SetCurrentException(previousException);
            frame.LeaveExecutableSlots();
            frame.LeaveInterpreterFrame();
            frame.LeaveFunctionCall();
        }

        private static PyIterationResult FinishAdvance(ExecutionContext frame, PyGenerator? owner)
        {
            if (frame.HasYield)
            {
                frame.SuspendGeneratorException();
                return PyIterationResult.Yield(frame.TakeYieldValue());
            }
            if (owner is not null)
                owner.ReturnValue = frame.HasFrameReturn ? frame.FrameReturnValue : PyNone.Instance;
            CompleteFrame(frame, owner);
            return PyIterationResult.End;
        }

        private void Complete() => CompleteFrame(_frame, this);

        internal static void CompleteFrame(ExecutionContext? frame, PyGenerator? owner = null)
        {
            try { frame?.ReleaseGeneratorTemporaries(); }
            finally
            {
                if (owner is not null)
                {
                    owner._completed = true;
                    owner._frame = null;
                }
                frame?.DetachGeneratorExecution();
            }
        }

        public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            if (name is "send" or "throw" or "close" or "__next__" or "__iter__")
            {
                value = new GeneratorMethod(this, name);
                return true;
            }
            value = PyNone.Instance;
            return false;
        }

        private sealed class GeneratorMethod(PyGenerator generator, string name) : ICallable
        {
            public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
                => InvokeCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();
            public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
                => InvokeCoreAsync(arguments, span, context, true);
            private async ValueTask<object> InvokeCoreAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
            {
                if (arguments.Any(static argument => argument.IsKeyword)) throw new LythonRuntimeException("TypeError", "generator methods accept positional arguments only", span);
                if (name == "__iter__" && arguments.Length == 0) return generator;
                if (name == "close")
                {
                    if (arguments.Length != 0) throw new LythonRuntimeException("TypeError", "close() takes no arguments", span);
                    if (!generator._started || generator._completed)
                    { generator.Complete(); return PyNone.Instance; }
                    try
                    {
                        var exit = new LythonRuntimeException("GeneratorExit", "", span);
                        var closed = asynchronous
                            ? await generator.AdvanceAsync(PyNone.Instance, exit).ConfigureAwait(false)
                            : generator.Advance(PyNone.Instance, exit);
                        if (closed.HasValue) throw new LythonRuntimeException("RuntimeError", "generator ignored GeneratorExit", span);
                        return generator.ReturnValue;
                    }
                    catch (LythonRuntimeException exception) when (exception.ExceptionType == "GeneratorExit") { return PyNone.Instance; }
                }
                LythonRuntimeException? injected = null;
                var sent = PyNone.Instance as object;
                if (name == "throw")
                {
                    if (arguments.Length is < 1 or > 3) throw new LythonRuntimeException("TypeError", "throw() takes one to three arguments", span);
                    object exception = arguments[0].Value;
                    if (exception is PyException && arguments.Length > 1 && arguments[1].Value is not PyNone)
                        throw new LythonRuntimeException("TypeError", "instance exception may not have a separate value", span);
                    if (exception is not PyException && exception is IPythonExceptionType && exception is ICallable callable)
                    {
                        var values = arguments.Length > 1 && arguments[1].Value is not PyNone
                            ? arguments[1].Value is PyTuple tuple ? tuple.Select(CallArgumentValue.Positional).ToArray()
                                : [CallArgumentValue.Positional(arguments[1].Value)] : Array.Empty<CallArgumentValue>();
                        exception = asynchronous ? await callable.InvokeAsync(values, span, context).ConfigureAwait(false) : callable.Invoke(values, span, context);
                    }
                    if (exception is not PyException raised || (arguments.Length == 3 && arguments[2].Value is not PyNone))
                        throw new LythonRuntimeException("TypeError", "exceptions must derive from BaseException; traceback must be None", span);
                    injected = new LythonRuntimeException(raised.Identity, raised.Message, span, null, raised.Value)
                    { OriginalPythonException = raised, Attribution = raised.Attribution };
                }
                else if (name == "send" && arguments.Length == 1) sent = arguments[0].Value;
                else if (name != "__next__" || arguments.Length != 0) throw new LythonRuntimeException("TypeError", "invalid generator method arguments", span);
                var result = asynchronous
                    ? await generator.AdvanceAsync(sent, injected).ConfigureAwait(false)
                    : generator.Advance(sent, injected);
                if (result.HasValue) return result.Value;
                throw new LythonRuntimeException("StopIteration", "", span, null, generator.ReturnValue);
            }
        }
    }

    private sealed class GeneratorDelegation(object iterator, ExecutionContext context, LythonSourceSpan span)
    {

        public object ReturnValue { get; private set; } = PyNone.Instance;
        public PyIterationResult Advance(object sent, LythonRuntimeException? injected)
            => AdvanceAsync(sent, injected, false).GetAwaiter().GetResult();

        private ValueTask<(bool Found, object Value)> ResolveMember(string name, bool asynchronous)
            => asynchronous ? TryResolveRuntimeMemberAsync(iterator, name, context, span)
                : new(PyMemberAccess.TryResolve(iterator, name, context, span, out var value)
                    ? (true, value) : (false, (object)PyNone.Instance));

        public async ValueTask<PyIterationResult> AdvanceAsync(object sent, LythonRuntimeException? injected, bool asynchronous)
        {
            try
            {
                object value;
                if (injected is not null)
                {
                    if (injected.ExceptionType == "GeneratorExit")
                    {
                        var close = await ResolveMember("close", asynchronous).ConfigureAwait(false);
                        if (close.Found)
                            _ = asynchronous
                                ? await CallableInvocation.InvokeAsync(close.Value, [], span, context).ConfigureAwait(false)
                                : CallableInvocation.Invoke(close.Value, [], span, context);
                        throw injected;
                    }
                    var handler = await ResolveMember("throw", asynchronous).ConfigureAwait(false);
                    if (!handler.Found) throw injected;
                    if (handler.Value is not ICallable throwing) throw NotCallableError(handler.Value, context, span);
                    var forwarded = CreatePythonExceptionInstance(injected);
                    forwarded.Adopt(context, span);
                    value = asynchronous
                        ? await CallableInvocation.InvokeUnaryAsync(throwing, forwarded, span, context).ConfigureAwait(false)
                        : CallableInvocation.InvokeUnary(throwing, forwarded, span, context);
                }
                else if (sent is PyNone)
                    value = asynchronous ? await NextAsync([iterator], span, context).ConfigureAwait(false) : Next([iterator], span, context);
                else
                {
                    var send = await ResolveMember("send", asynchronous).ConfigureAwait(false);
                    if (!send.Found)
                        throw new LythonRuntimeException("AttributeError", "iterator has no attribute 'send'", span);
                    value = asynchronous
                        ? await CallableInvocation.InvokeUnaryAsync(send.Value, sent, span, context).ConfigureAwait(false)
                        : CallableInvocation.InvokeUnary(send.Value, sent, span, context);
                }
                return PyIterationResult.Yield(value);
            }
            catch (LythonRuntimeException exception) when (exception.ExceptionType == "StopIteration" && injected?.ExceptionType != "GeneratorExit")
            {
                ReturnValue = exception.Payload ?? PyNone.Instance;
                return PyIterationResult.End;
            }
        }
    }
}
