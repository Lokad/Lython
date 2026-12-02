using System.Numerics;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime.Numbers;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private sealed class OperatorModule : PyModule
    {
        public static readonly OperatorModule Instance = new();

        private OperatorModule() : base("operator")
        {
        }

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "truth" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Truth,
                    (a, span, context) => IsTruthy(a[0], context, span),
                    async (a, span, context) => await IsTruthyAsync(a[0], context, span).ConfigureAwait(false)),
                "not_" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Not,
                    (a, span, context) => EvaluateUnaryOperator(UnaryOperatorSyntax.Not, a[0], context, span),
                    (a, span, context) => EvaluateUnaryOperatorAsync(UnaryOperatorSyntax.Not, a[0], context, span)),
                "is_" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Is, (arguments, span, _) => CompareBool(arguments, span, static (left, right, _) => AreIdentical(left, right))),
                "is_not" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IsNot, (arguments, span, _) => CompareBool(arguments, span, static (left, right, _) => !AreIdentical(left, right))),
                "abs" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Abs,
                    (arguments, span, context) => Unary(arguments, span, (value, innerSpan) => AbsValue(value, context, innerSpan)),
                    EvaluateAbsoluteAsync),
                "neg" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Neg,
                    (arguments, span, context) => EvaluateUnaryOperator(UnaryOperatorSyntax.Minus, arguments[0], context, span),
                    (arguments, span, context) => EvaluateUnaryOperatorAsync(UnaryOperatorSyntax.Minus, arguments[0], context, span)),
                "pos" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Pos,
                    (arguments, span, context) => EvaluateUnaryOperator(UnaryOperatorSyntax.Plus, arguments[0], context, span),
                    (arguments, span, context) => EvaluateUnaryOperatorAsync(UnaryOperatorSyntax.Plus, arguments[0], context, span)),
                "invert" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Invert,
                    (arguments, span, context) => EvaluateUnaryOperator(UnaryOperatorSyntax.BitwiseNot, arguments[0], context, span),
                    (arguments, span, context) => EvaluateUnaryOperatorAsync(UnaryOperatorSyntax.BitwiseNot, arguments[0], context, span)),
                "index" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Index,
                    (arguments, span, context) => EvaluateIndex(arguments[0], context, span),
                    (arguments, span, context) => EvaluateIndexAsync(arguments[0], context, span)),
                "add" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Add, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateAdd(left, right, context, innerSpan))),
                "sub" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Sub, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateSubtract(left, right, context, innerSpan))),
                "mul" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Mul,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.Multiply, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.Multiply, a[0], a[1], context, span)),
                "truediv" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.TrueDiv, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateDivide(left, right, context, innerSpan))),
                "floordiv" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.FloorDiv, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateFloorDivide(left, right, context, innerSpan))),
                "mod" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Mod, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateModulo(left, right, context, innerSpan))),
                "pow" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Pow,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.Power, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.Power, a[0], a[1], context, span)),
                "matmul" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.MatMul, (arguments, span, context) => EvaluateMatrixMultiplyAsync(arguments[0], arguments[1], context, span, false).GetAwaiter().GetResult(), (arguments, span, context) => EvaluateMatrixMultiplyAsync(arguments[0], arguments[1], context, span, true)),
                "imatmul" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IMatMul, (arguments, span, context) => EvaluateMatrixInPlaceAsync(arguments[0], arguments[1], context, span, false).GetAwaiter().GetResult(), (arguments, span, context) => EvaluateMatrixInPlaceAsync(arguments[0], arguments[1], context, span, true)),
                "lshift" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.LShift, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateLeftShift(left, right, context, innerSpan))),
                "rshift" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.RShift, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateRightShift(left, right, context, innerSpan))),
                "and_" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.And, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateBitwiseAnd(left, right, context, innerSpan))),
                "or_" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Or, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateBitwiseOr(left, right, context, innerSpan))),
                "xor" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Xor, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateBitwiseXor(left, right, context, innerSpan))),
                "concat" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Concat, (arguments, span, context) => Binary(arguments, span, (left, right, innerSpan) => EvaluateConcat(left, right, context, innerSpan))),
                "eq" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Eq,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.Equal, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.Equal, a[0], a[1], context, span)),
                "ne" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Ne,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.NotEqual, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.NotEqual, a[0], a[1], context, span)),
                "lt" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Lt,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.Less, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.Less, a[0], a[1], context, span)),
                "le" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Le,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.LessEqual, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.LessEqual, a[0], a[1], context, span)),
                "gt" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Gt,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.Greater, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.Greater, a[0], a[1], context, span)),
                "ge" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Ge,
                    (a, span, context) => EvaluateBinaryOperator(BinaryOperatorSyntax.GreaterEqual, a[0], a[1], context, span),
                    (a, span, context) => EvaluateBinaryOperatorAsync(BinaryOperatorSyntax.GreaterEqual, a[0], a[1], context, span)),
                "getitem" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.GetItem, GetItem, GetItemAsync),
                "setitem" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.SetItem, SetItem),
                "delitem" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.DelItem, DelItem),
                "contains" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.Contains,
                    (a, span, context) => Contains(a[0], a[1], context, span),
                    async (a, span, context) => await ContainsAsync(a[0], a[1], context, span).ConfigureAwait(false)),
                "length_hint" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.LengthHint, LengthHint, LengthHintAsync),
                "countOf" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.CountOf, CountOf, CountOfAsync),
                "indexOf" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IndexOf, IndexOf, IndexOfAsync),
                "iadd" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IAdd, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.Add)),
                "isub" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.ISub, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.Subtract)),
                "imul" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IMul, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.Multiply)),
                "itruediv" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.ITrueDiv, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.Divide)),
                "ifloordiv" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IFloorDiv, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.FloorDivide)),
                "imod" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IMod, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.Modulo)),
                "ipow" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IPow, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.Power)),
                "ilshift" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.ILShift, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.LeftShift)),
                "irshift" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IRShift, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.RightShift)),
                "iand" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IAnd, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.BitwiseAnd)),
                "ior" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IOr, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.BitwiseOr)),
                "ixor" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IXor, (arguments, span, context) => InPlaceBinary(arguments, span, context, AugmentedAssignmentOperatorSyntax.BitwiseXor)),
                "iconcat" => BuiltinCallable.Create(LythonKnownCallableSignatures.Operator.IConcat, InPlaceConcat),
                "call" => new OperatorFactoryCallable("operator.call",
                    static (arguments, span, context) => CallTarget(arguments, span, context, false).GetAwaiter().GetResult(),
                    static (arguments, span, context) => CallTarget(arguments, span, context, true)),
                "itemgetter" => new OperatorFactoryCallable("operator.itemgetter", CreateItemGetter),
                "attrgetter" => new OperatorFactoryCallable("operator.attrgetter", CreateAttrGetter),
                "methodcaller" => new OperatorFactoryCallable("operator.methodcaller", CreateMethodCaller),
                _ => MissingMemberValue.Instance,
            };

            return !ReferenceEquals(value, MissingMemberValue.Instance);
        }
    }

    private sealed class OperatorFactoryCallable(
        string name,
        Func<CallArgumentValue[], LythonSourceSpan, ExecutionContext, object> implementation,
        Func<CallArgumentValue[], LythonSourceSpan, ExecutionContext, ValueTask<object>>? asyncImplementation = null)
        : ICallable, INamedRuntimeCallable, IPyRenderableValue
    {
        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            return implementation(arguments, span, context);
        }

        public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            return asyncImplementation is null ? new(implementation(arguments, span, context))
                : asyncImplementation(arguments, span, context);
        }

        public string Name => name;

        public PyString RenderPython(PyRenderingContext context)
        {
            _ = context;
            // operator factories denote types like CPython, except call (a
            // plain builtin function).
            return PyString.FromString(BuiltinCallable.ShortCallableName(name) switch
            {
                "call" => "<built-in function call>",
                _ => $"<class '{name}'>",
            });
        }

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

        public override string ToString() => name;
    }

    private sealed class PyItemGetter : ICallable, IPyRenderableValue
    {
        private readonly object[] _items;

        public PyItemGetter(object[] items)
        {
            _items = items;
        }

        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            if (arguments.Length != 1 || arguments[0].IsKeyword)
            {
                throw new LythonRuntimeException("TypeError", "operator.itemgetter(...)(obj) expects one positional argument.", span);
            }

            var target = arguments[0].Value;
            if (_items.Length == 1)
            {
                return ReadSubscriptValue(target, _items[0], span, context);
            }

            return CreateTuple(_items.Length, i => ReadSubscriptValue(target, _items[i], span, context), context, span);
        }

        public async ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            if (arguments.Length != 1 || arguments[0].IsKeyword)
            {
                throw new LythonRuntimeException("TypeError", "operator.itemgetter(...)(obj) expects one positional argument.", span);
            }
            var target = arguments[0].Value;
            if (_items.Length == 1)
            {
                return await ReadSubscriptValueAsync(target, _items[0], span, context).ConfigureAwait(false);
            }
            return await CreateTupleAsync(_items.Length, i =>
            {
                context.CheckExecution(span);
                return ReadSubscriptValueAsync(target, _items[i], span, context);
            }, context, span).ConfigureAwait(false);
        }

        public PyString RenderPython(PyRenderingContext context)
            => PyRendering.JoinRenderedSequence(
                "operator.itemgetter(",
                _items.Select(item => PyRendering.ToReprPyString(item, context)),
                ")",
                context);

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
    }

    private sealed class PyAttrGetter : ICallable, IPyRenderableValue
    {
        private readonly string[][] _paths;

        public PyAttrGetter(string[][] paths)
        {
            _paths = paths;
        }

        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => InvokeCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

        public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => InvokeCoreAsync(arguments, span, context, true);

        private async ValueTask<object> InvokeCoreAsync(CallArgumentValue[] arguments, LythonSourceSpan span,
            ExecutionContext context, bool asynchronous)
        {
            if (arguments.Length != 1 || arguments[0].IsKeyword)
            {
                throw new LythonRuntimeException("TypeError", "operator.attrgetter(...)(obj) expects one positional argument.", span);
            }

            var target = arguments[0].Value;
            if (_paths.Length == 1)
            {
                return await ReadPathAsync(target, _paths[0], span, context, asynchronous).ConfigureAwait(false);
            }

            return asynchronous
                ? await CreateTupleAsync(_paths.Length, i => ReadPathAsync(target, _paths[i], span, context, true), context, span).ConfigureAwait(false)
                : CreateTuple(_paths.Length, i => ReadPathAsync(target, _paths[i], span, context, false).GetAwaiter().GetResult(), context, span);
        }

        public PyString RenderPython(PyRenderingContext context)
            => PyRendering.JoinRenderedSequence(
                "operator.attrgetter(",
                _paths.Select(path => PyRendering.ToReprPyString(PyString.FromString(string.Join(".", path)), context)),
                ")",
                context);

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

        private static async ValueTask<object> ReadPathAsync(object target, string[] path, LythonSourceSpan span,
            ExecutionContext context, bool asynchronous)
        {
            var current = target;
            foreach (var part in path)
            {
                context.CheckExecution(span);
                var (found, member) = asynchronous
                    ? await TryResolveRuntimeMemberAsync(current, part, context, span).ConfigureAwait(false)
                    : PyMemberAccess.TryResolve(current, part, context, span, out var value) ? (true, value) : (false, PyNone.Instance);
                if (!found)
                {
                    throw PyMemberAccess.CreateMissingMemberError(current, part, span, context);
                }
                current = member;
            }

            return current;
        }
    }

    private sealed class PyMethodCaller : ICallable, IPyRenderableValue
    {
        private readonly string _name;
        private readonly CallArgumentValue[] _arguments;

        public PyMethodCaller(string name, CallArgumentValue[] arguments)
        {
            _name = name;
            _arguments = arguments;
        }

        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => InvokeCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

        public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => InvokeCoreAsync(arguments, span, context, true);

        private async ValueTask<object> InvokeCoreAsync(CallArgumentValue[] arguments, LythonSourceSpan span,
            ExecutionContext context, bool asynchronous)
        {
            if (arguments.Length != 1 || arguments[0].IsKeyword)
            {
                throw new LythonRuntimeException("TypeError", "operator.methodcaller(...)(obj) expects one positional argument.", span);
            }

            var target = arguments[0].Value;
            var (found, member) = asynchronous ? await TryResolveRuntimeMemberAsync(target, _name, context, span).ConfigureAwait(false)
                : PyMemberAccess.TryResolve(target, _name, context, span, out var value) ? (true, value) : (false, PyNone.Instance);
            if (!found)
            {
                throw PyMemberAccess.CreateMissingMemberError(target, _name, span, context);
            }

            return asynchronous ? await InvokeCallableTargetAsync(member, span, span, context, _arguments).ConfigureAwait(false)
                : InvokeCallableTarget(member, span, span, context, () => _arguments);
        }

        public PyString RenderPython(PyRenderingContext context)
        {
            var rendered = new List<PyString> { PyRendering.ToReprPyString(PyString.FromString(_name), context) };
            foreach (var argument in _arguments)
            {
                if (argument.IsPositional)
                {
                    rendered.Add(PyRendering.ToReprPyString(argument.Value, context));
                    continue;
                }

                rendered.Add(PyString.FromString(argument.KeywordName + "=" + PyRendering.ToReprPyString(argument.Value, context).AsString()));
            }

            return PyRendering.JoinRenderedSequence("operator.methodcaller(", rendered, ")", context);
        }

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
    }

    private static object Unary(object[] arguments, LythonSourceSpan span, Func<object, LythonSourceSpan, object> operation)
    {
        if (arguments.Length != 1)
        {
            throw new LythonRuntimeException("TypeError", "operator unary function expects one argument.", span);
        }

        return operation(arguments[0], span);
    }

    private static object Binary(object[] arguments, LythonSourceSpan span, Func<object, object, LythonSourceSpan, object> operation)
    {
        if (arguments.Length != 2)
        {
            throw new LythonRuntimeException("TypeError", "operator function expects two arguments.", span);
        }

        return operation(arguments[0], arguments[1], span);
    }

    private static ValueTask<object> EvaluateAbsoluteAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => arguments.Length == 1 ? AbsValueAsync(arguments[0], context, span)
            : ValueTask.FromResult(Unary(arguments, span, (value, innerSpan) => AbsValue(value, context, innerSpan)));

    private static object EvaluateIndex(object value, ExecutionContext context, LythonSourceSpan span)
    {
        var converted = value is PyInstance
            ? CoerceTypeIndexAsync(value, context, span, false).GetAwaiter().GetResult() ?? PyNone.Instance
            : value;
        return NormalizeOperatorIndex(converted, context, span);
    }

    private static async ValueTask<object> EvaluateIndexAsync(object value, ExecutionContext context, LythonSourceSpan span)
        => NormalizeOperatorIndex(await CoerceTypeIndexAsync(value, context, span, true).ConfigureAwait(false)
            ?? PyNone.Instance, context, span);

    private static object NormalizeOperatorIndex(object value, ExecutionContext context, LythonSourceSpan span)
    {
        if (!PyNumberOps.TryAsInteger(value, out var integer))
        {
            throw new LythonRuntimeException("TypeError", "'" + RuntimeErrors.DatetimeQualifiedTypeName(value, context) + "' object cannot be interpreted as an integer", span);
        }

        return value is BigInteger ? value : integer;
    }

    private static object EvaluateConcat(object left, object right, ExecutionContext context, LythonSourceSpan span)
    {
        if (PyStringOps.TryAsString(left, out _) && PyStringOps.TryAsString(right, out _) ||
            left is PyList && right is PyList ||
            left is PyBytes && right is PyBytes ||
            PyTupleLike.TryGetItems(left, out _) && PyTupleLike.TryGetItems(right, out _) ||
            left is PyDeque && right is PyDeque)
        {
            return EvaluateAdd(left, right, context, span);
        }

        throw ConcatMismatch(left, right, span);
    }

    // Concatenation mismatch errors mirror the + operator arms for sequence
    // left operands; anything else is not concatenable at all.
    private static LythonRuntimeException ConcatMismatch(object left, object right, LythonSourceSpan span)
    {
        if (left is PyString)
        {
            return RuntimeErrors.ConcatError("str", right, span);
        }

        if (left is PyBytes)
        {
            return RuntimeErrors.CantConcatToBytes(right, span);
        }

        if (left is PyList)
        {
            return RuntimeErrors.ConcatError("list", right, span);
        }

        if (PyTupleLike.TryGetItems(left, out _))
        {
            return RuntimeErrors.ConcatError("tuple", right, span);
        }

        if (left is PyDeque)
        {
            return RuntimeErrors.ConcatError("deque", right, span);
        }

        return RuntimeErrors.Type($"'{RuntimeErrors.OperandTypeName(left)}' object can't be concatenated", span);
    }

    private static object CompareBool(object[] arguments, LythonSourceSpan span, Func<object, object, LythonSourceSpan, bool> operation)
    {
        if (arguments.Length != 2)
        {
            throw new LythonRuntimeException("TypeError", "operator comparison expects two arguments.", span);
        }

        return operation(arguments[0], arguments[1], span);
    }

    private static object GetItem(object[] arguments, LythonSourceSpan span, ExecutionContext context)
    {
        if (arguments.Length != 2)
        {
            throw new LythonRuntimeException("TypeError", "operator.getitem(obj, key) expects two arguments.", span);
        }

        return ReadSubscriptValue(arguments[0], arguments[1], span, context);
    }

    private static ValueTask<object> GetItemAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => ReadSubscriptValueAsync(arguments[0], arguments[1], span, context);

    private static object DelItem(object[] arguments, LythonSourceSpan span, ExecutionContext context)
    {
        using var _ambientScope = PyStructuralGuard.PushAmbient(context, span);
        if (arguments.Length != 2)
        {
            throw new LythonRuntimeException("TypeError", "operator.delitem(obj, key) expects two arguments.", span);
        }

        var target = arguments[0];
        var index = arguments[1];
        // Slice objects delete through the shared slice path on lists like
        // CPython; every other receiver keeps its existing behaviour.
        if (index is PySlice slice && target is PyList)
        {
            ExecuteSliceDeletion(target, slice.StartBound, slice.StopBound, slice.StepBound, span, context);
            return PyNone.Instance;
        }

        switch (target)
        {
            case IDeletablePySubscriptableValue subscriptable:
                subscriptable.DeleteSubscript(index, span);
                return PyNone.Instance;
            case IMutablePySequenceValue sequence:
                sequence.RemoveAt(PyIndexing.NormalizeIndex(index, sequence.Count, span, PyIndexing.TargetKind(sequence), PyIndexing.IndexOperation.Delete));
                return PyNone.Instance;
            case PyDict dict:
                if (!dict.Remove(ValidateDictionaryKey(index, span)))
                {
                    throw RuntimeErrors.MissingKey(index, span);
                }

                return PyNone.Instance;
            case PyDefaultDict defaultDict:
                if (!defaultDict.Remove(ValidateDictionaryKey(index, span)))
                {
                    throw RuntimeErrors.MissingKey(index, span);
                }

                return PyNone.Instance;
            case PyCounter counter:
                _ = counter.Remove(ValidateDictionaryKey(index, span));
                return PyNone.Instance;
            case PyTuple:
                throw new LythonRuntimeException("TypeError", "'tuple' object doesn't support item deletion", span);
            case PyBytes:
                throw new LythonRuntimeException("TypeError", "'bytes' object doesn't support item deletion", span);
            default:
                if (PyStringOps.TryAsString(target, out _))
                {
                    throw new LythonRuntimeException("TypeError", "'str' object doesn't support item deletion", span);
                }

                throw DeletionNotSupported(target, context, span);
        }
    }

    private static object SetItem(object[] arguments, LythonSourceSpan span, ExecutionContext context)
    {
        if (arguments.Length != 3)
        {
            throw new LythonRuntimeException("TypeError", "operator.setitem(obj, key, value) expects three arguments.", span);
        }

        SetSubscriptValue(arguments[0], arguments[1], arguments[2], span, context);
        return PyNone.Instance;
    }

    private static object LengthHint(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => LengthHintCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

    private static ValueTask<object> LengthHintAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => LengthHintCoreAsync(arguments, span, context, true);

    private static async ValueTask<object> LengthHintCoreAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
    {
        // Python validates the default first, even when len() will succeed.
        var fallback = arguments.Length < 2 ? BigInteger.Zero : (BigInteger)(asynchronous
            ? await EvaluateIndexAsync(arguments[1], context, span).ConfigureAwait(false)
            : EvaluateIndex(arguments[1], context, span));
        if (fallback < long.MinValue || fallback > long.MaxValue)
            throw new LythonRuntimeException("OverflowError", "length hint default does not fit the supported index representation", span);
        try
        {
            return asynchronous
                ? await LenAsync([arguments[0]], span, context).ConfigureAwait(false)
                : GetLength(arguments[0], span, context);
        }
        catch (LythonRuntimeException error) when (MatchesExceptionType(BuiltinException("TypeError"), error.Identity))
        {
            context.CheckExecution(span);
        }
        if (arguments[0] is not PyInstance instance ||
            !instance.Type.TryLookupInMro("__length_hint__", 0, out var raw, out _)) return NativeHint();
        // Lookup/descriptor errors propagate. Only TypeError from the call itself
        // asks Python to use the supplied default.
        var member = asynchronous
            ? await PyAttributeLookup.BindForInstanceAsync(instance, raw, context, span).ConfigureAwait(false)
            : PyAttributeLookup.BindForInstance(instance, raw, context, span);
        object hinted;
        try
        {
            hinted = asynchronous
                ? await InvokeCallableTargetAsync(member, span, span, context, static () => ValueTask.FromResult<CallArgumentValue[]>([])).ConfigureAwait(false)
                : InvokeCallableTarget(member, span, span, context, static () => []);
        }
        catch (LythonRuntimeException error) when (MatchesExceptionType(BuiltinException("TypeError"), error.Identity))
        {
            context.CheckExecution(span);
            return fallback;
        }
        if (hinted is PyNotImplemented) return fallback;
        if (!PyNumberOps.TryAsInteger(hinted, out var length))
            throw new LythonRuntimeException("TypeError", "__length_hint__ must be an integer", span);
        if (length < 0) throw new LythonRuntimeException("ValueError", "__length_hint__() should return >= 0", span);
        if (length > long.MaxValue) throw new LythonRuntimeException("OverflowError", "length hint exceeds the supported index representation", span);
        return length;

        object NativeHint() => arguments[0] switch
        {
            PyEnumerableIterator iterator when iterator.RemainingHint is { } remaining => new BigInteger(remaining),
            PyReversedIterator iterator => new BigInteger(iterator.RemainingHint),
            StructModule.RecordIterator records => new BigInteger(records.Remaining),
            PyRepeatIterator repeat when repeat.RemainingHint is { } remaining => new BigInteger(remaining),
            _ => fallback,
        };
    }

    private static object CountOf(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => SequenceSearchAsync(arguments, span, context, false, count: true).GetAwaiter().GetResult();

    private static ValueTask<object> CountOfAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => SequenceSearchAsync(arguments, span, context, true, count: true);

    private static object IndexOf(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => SequenceSearchAsync(arguments, span, context, false, count: false).GetAwaiter().GetResult();

    private static ValueTask<object> IndexOfAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => SequenceSearchAsync(arguments, span, context, true, count: false);

    private static async ValueTask<object> SequenceSearchAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous, bool count)
    {
        var matches = BigInteger.Zero;
        var index = BigInteger.Zero;
        if (asynchronous)
        {
            await foreach (var item in PyIteration.Cursor.ForAsyncEnumeration(arguments[0], span, context).ConfigureAwait(false))
            {
                context.CheckExecution(span);
                if (await ElementEqualsAsync(item, arguments[1], context, span).ConfigureAwait(false))
                {
                    if (!count)
                        return index;
                    matches++;
                }

                if (!count)
                    index++;
            }
        }
        else
        {
            foreach (var item in PyIteration.Cursor.Create(arguments[0], span, context))
            {
                context.CheckExecution(span);
                if (ElementEquals(item, arguments[1], context, span))
                {
                    if (!count)
                        return index;
                    matches++;
                }

                if (!count)
                    index++;
            }
        }
        if (count) return matches;
        throw new LythonRuntimeException("ValueError", "sequence.index(x): x not in sequence", span);
    }

    private static object InPlaceBinary(
        object[] arguments,
        LythonSourceSpan span,
        ExecutionContext context,
        AugmentedAssignmentOperatorSyntax op)
        => Binary(arguments, span, (left, right, innerSpan) => EvaluateAugmentedAssignment(left, right, op, context, innerSpan));

    private static object InPlaceConcat(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        => Binary(arguments, span, (left, right, innerSpan) =>
        {
            if (left is PyList || PyStringOps.TryAsString(left, out _) && PyStringOps.TryAsString(right, out _) || PyTupleLike.TryGetItems(left, out _) && PyTupleLike.TryGetItems(right, out _) || left is PyBytes && right is PyBytes || left is PyDeque && right is PyDeque)
            {
                return EvaluateAugmentedAssignment(left, right, AugmentedAssignmentOperatorSyntax.Add, context, innerSpan);
            }

            throw ConcatMismatch(left, right, innerSpan);
        });

    private static ValueTask<object> CallTarget(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
    {
        if (arguments.Length == 0 || arguments[0].IsKeyword)
        {
            throw new LythonRuntimeException("TypeError", "operator.call(obj, /, *args, **kwargs) expects a callable first positional argument.", span);
        }

        var target = arguments[0].Value;
        var forwarded = arguments.AsSpan(1);
        return asynchronous ? InvokeBorrowedCallableTargetAsync(target, span, span, forwarded, context)
            : new(InvokeBorrowedCallableTarget(target, span, span, forwarded, context));
    }

    private static object CreateItemGetter(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
    {
        if (arguments.Length == 0)
        {
            throw new LythonRuntimeException("TypeError", "operator.itemgetter(item[, ...]) expects one or more positional arguments.", span);
        }

        for (var i = 0; i < arguments.Length; i++)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            if (arguments[i].IsKeyword)
            {
                throw new LythonRuntimeException("TypeError", "operator.itemgetter(item[, ...]) expects one or more positional arguments.", span);
            }
        }

        var ownedItems = checked(160L + 16L * arguments.Length);
        using var storage = context.MemoryGovernor.ReserveTemporary(ownedItems, span);
        context.CheckExecution(span);
        var items = new object[arguments.Length];
        for (var i = 0; i < arguments.Length; i++)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            items[i] = RuntimeValue(arguments[i].Value);
        }
        var getter = new PyItemGetter(items);
        storage.Commit(ownedItems);
        return getter;
    }

    private static object CreateAttrGetter(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
    {
        if (arguments.Length == 0)
        {
            throw new LythonRuntimeException("TypeError", "operator.attrgetter(attr[, ...]) expects one or more positional string arguments.", span);
        }

        var ownedPaths = checked(160L + 48L * arguments.Length);
        using var storage = context.MemoryGovernor.ReserveTemporary(ownedPaths, span);
        context.CheckExecution(span);
        var paths = new string[arguments.Length][];
        for (var i = 0; i < arguments.Length; i++)
        {
            context.CheckExecution(span);
            var argument = arguments[i];
            if (argument.IsKeyword)
            {
                throw new LythonRuntimeException("TypeError", "operator.attrgetter(attr[, ...]) expects one or more positional string arguments.", span);
            }

            if (!PyStringOps.TryAsString(argument.Value, out var text))
            {
                throw new LythonRuntimeException("TypeError", "operator.attrgetter(attr[, ...]) expects string arguments.", span);
            }

            var partCount = CountAttributePathParts(text, context, span);
            var pathBytes = checked(48L * partCount + 2L * text.ByteLength);
            // Decoding and separator staging can overlap the retained path.
            var scratchBytes = checked(64L + 16L * partCount + 2L * text.ByteLength);
            storage.Grow(pathBytes + scratchBytes, span);
            context.CheckExecution(span);
            paths[i] = text.AsString().Split('.');
            storage.Shrink(scratchBytes);
            ownedPaths = checked(ownedPaths + pathBytes);
        }

        context.CheckExecution(span);
        var getter = new PyAttrGetter(paths);
        storage.Commit(ownedPaths);
        return getter;
    }

    private static int CountAttributePathParts(PyString path, ExecutionContext context, LythonSourceSpan span)
    {
        var bytes = path.Utf8Span;
        var partCount = 1;
        var afterSeparator = true;
        for (var i = 0; i < bytes.Length; i++)
        {
            if ((i & 4095) == 0) context.CheckExecution(span);
            if (bytes[i] == (byte)'.')
            {
                if (afterSeparator) break;
                partCount++;
                afterSeparator = true;
            }
            else
            {
                afterSeparator = false;
            }
        }
        if (afterSeparator)
            throw new LythonRuntimeException("TypeError", "operator.attrgetter(attr[, ...]) expects non-empty dotted attribute names.", span);
        return partCount;
    }

    private static object CreateMethodCaller(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
    {
        if (arguments.Length == 0 || arguments[0].IsKeyword || !PyStringOps.TryAsString(arguments[0].Value, out var name))
        {
            throw new LythonRuntimeException("TypeError", "operator.methodcaller(name, ...) expects the first argument to be a method name string.", span);
        }

        var ownedCall = checked(160L + 32L * (arguments.Length - 1) + 2L * name.ByteLength);
        using var storage = context.MemoryGovernor.ReserveTemporary(ownedCall, span);
        context.CheckExecution(span);
        var caller = new PyMethodCaller(name.AsString(), arguments[1..]);
        storage.Commit(ownedCall);
        return caller;
    }
}
