using System.Globalization;
using System.Numerics;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    internal sealed record JsonLoadOptions(
        object? ObjectHook,
        object? ParseFloat,
        object? ParseInt,
        object? ParseConstant,
        object? ObjectPairsHook, object Strict, bool Prepared = false)
    {
        // Fixed runtime metadata: no guest callbacks, values or execution owners.
        internal static readonly JsonLoadOptions Default = new(null, null, null, null, null, true, Prepared: true);

        internal static JsonLoadOptions Create(object? objectHook, object? parseFloat,
            object? parseInt, object? parseConstant, object? objectPairsHook, object strict)
            => objectHook is null && parseFloat is null && parseInt is null
                && parseConstant is null && objectPairsHook is null && strict is true
                ? Default
                : new(objectHook, parseFloat, parseInt, parseConstant, objectPairsHook, strict);

        internal async ValueTask<JsonLoadOptions> PrepareAsync(ExecutionContext context, LythonSourceSpan span, bool asynchronous)
        {
            if (Prepared) return this;
            var floating = ParseFloat is not null && await JsonOptionTruthAsync(ParseFloat, context, span, asynchronous).ConfigureAwait(false) ? ParseFloat : null;
            var integer = ParseInt is not null && await JsonOptionTruthAsync(ParseInt, context, span, asynchronous).ConfigureAwait(false) ? ParseInt : null;
            var constant = ParseConstant is not null && await JsonOptionTruthAsync(ParseConstant, context, span, asynchronous).ConfigureAwait(false) ? ParseConstant : null;
            return this with { ParseFloat = floating, ParseInt = integer, ParseConstant = constant,
                Strict = await JsonOptionTruthAsync(Strict, context, span, asynchronous).ConfigureAwait(false), Prepared = true };
        }
    }

    internal sealed record JsonDumpOptions(
        object SkipKeys,
        bool EnsureAscii,
        bool CheckCircular,
        object AllowNan,
        PyString? IndentUnit,
        PyString ItemSeparator,
        PyString KeySeparator,
        object? DefaultCallable,
        object SortKeys)
    {
        // Immutable builtin metadata; no guest values, receiver or execution owner.
        internal static readonly JsonDumpOptions Default = new(RuntimeValue(false), true, true, RuntimeValue(true),
            null, PyString.FromString(", "), PyString.FromString(": "), BoundCallable.Create(JsonEncoderObject.Default,
                LythonKnownCallableSignatures.Json.EncoderDefault), RuntimeValue(false));
    }

    internal readonly record struct JsonSeparators(object ItemSeparator, object KeySeparator);

    private static ValueTask<bool> JsonOptionTruthAsync(object value, ExecutionContext context, LythonSourceSpan span, bool asynchronous)
        => value is bool flag ? new(flag) : asynchronous ? IsTruthyAsync(value, context, span) : new(IsTruthy(value, context, span));

    private sealed partial class JsonModule : PyModule
    {
        // Builds the catchable JSONDecodeError value (msg/doc/pos/lineno/colno)
        // for an explicit message and original-document byte position. Token scans,
        // truncation, trailing data, strict violations and index bounds all use
        // the same original UTF-8 coordinates; no backend remapping is needed.
        private static LythonRuntimeException NewJsonDecodeFailure(PyString document, string message, int bytePosition, LythonSourceSpan span, ExecutionContext context)
        {
            var prefix = document.Utf8Span[..Math.Clamp(bytePosition, 0, document.ByteLength)];
            var (position, line, lineStart) = CountJsonPrefix(prefix, context, span);
            return PublishJsonDecodeFailure(document, message, position, line, lineStart, span, context);
        }

        // Every newline in the document precedes a raw_decode index past its end.
        private static LythonRuntimeException CreateJsonExpectingErrorAtRune(PyString document, long position, LythonSourceSpan span, ExecutionContext context)
        {
            var (_, line, lineStart) = CountJsonPrefix(document.Utf8Span, context, span);
            return PublishJsonDecodeFailure(document, "Expecting value", position, line, lineStart, span, context);
        }

        private static LythonRuntimeException PublishJsonDecodeFailure(PyString document, string message,
            BigInteger position, long line, int lineStart, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            var column = position - lineStart + BigInteger.One;
            var payload = new PyDict(context.MemoryGovernor, span);
            var errorMessage = CreateString(message, context, span);
            payload.SetItem(PyString.FromString("msg"), errorMessage);
            payload.SetItem(PyString.FromString("doc"), document);
            payload.SetItem(PyString.FromString("pos"), position);
            payload.SetItem(PyString.FromString("lineno"), new BigInteger(line));
            payload.SetItem(PyString.FromString("colno"), column);
            var summary = string.Create(CultureInfo.InvariantCulture,
                $"{message}: line {line} column {column} (char {position})");
            return new LythonRuntimeException(ModuleException("json", "JSONDecodeError"), summary, span, innerException: null, payload);
        }

        private static (int Position, long Line, int LineStart) CountJsonPrefix(ReadOnlySpan<byte> prefix,
            ExecutionContext context, LythonSourceSpan span)
        {
            var position = 0;
            var line = 1L;
            var lineStart = 0;
            // Guest strings hold valid UTF-8. Each scalar contributes one leading
            // byte and newline is always a single byte.
            for (var i = 0; i < prefix.Length; i++)
            {
                if ((i & 1023) == 0) context.CheckExecution(span);
                var value = prefix[i];
                if ((value & 0xc0) == 0x80) continue;
                position++;
                if (value == (byte)'\n')
                {
                    line++;
                    lineStart = position;
                }
            }

            return (position, line, lineStart);
        }

        internal static object InvokeJsonCallback(object callable, object argument, ExecutionContext context, LythonSourceSpan span)
        {
            var result = InvokeCallableTarget(callable, span, span, context, [CallArgumentValue.Positional(argument)]);
            return result;
        }

        // The parser/encoder caller owns frame and scratch cleanup through its
        // await. This helper forwards the operation without another state machine.
        internal static ValueTask<object> InvokeJsonCallbackCoreAsync(object callable, object argument, ExecutionContext context, LythonSourceSpan span, bool asynchronous)
            => asynchronous
                ? InvokeCallableTargetAsync(callable, span, span, context,
                    () => ValueTask.FromResult(new[] { CallArgumentValue.Positional(argument) }))
                : new(InvokeJsonCallback(callable, argument, context, span));

        internal static object? OptionalJsonValue(object value) => value is PyNone ? null : value;

        internal static PyString? ParseJsonIndent(object value, LythonSourceSpan span, ExecutionContext context)
        {
            if (ReferenceEquals(value, PyNone.Instance))
            {
                return null;
            }

            if (PyStringOps.TryAsString(value, out var text)) return text;

            // R18: Python bools are integers (True == 1); accept them exactly
            // like their numeric value instead of rejecting them outright.
            if (value is bool boolean)
            {
                return boolean ? JsonIndentSpace : PyString.Empty;
            }

            if (value is BigInteger integer)
            {
                if (integer <= BigInteger.Zero)
                {
                    return PyString.Empty;
                }

                if (integer > int.MaxValue)
                {
                    throw new LythonRuntimeException("OverflowError", "json indentation exceeds string capacity.", span);
                }

                var builder = new GovernedByteBuilder(context.MemoryGovernor, span);
                try
                {
                    var remaining = (int)integer;
                    while (remaining > 0)
                    {
                        context.CheckExecution(span);
                        var count = Math.Min(remaining, 4096);
                        builder.AppendRepeated((byte)' ', count);
                        remaining -= count;
                    }
                    return builder.ToPyStringAndRelease();
                }
                finally { builder.Release(); }
            }

            throw new LythonRuntimeException("TypeError", "json.dumps(indent=...) expects an integer, string, or None.", span);
        }

        private static readonly PyString JsonIndentSpace = PyString.FromString(" ");

        internal static readonly PyString PrettyItemSeparator = PyString.FromString(",");

        internal static PyString RequireJsonSeparator(object value, LythonSourceSpan span)
            => PyStringOps.TryAsString(value, out var text) ? text : throw RuntimeErrors.Type("JSON separator must be a string", span);

        internal static async ValueTask<JsonSeparators> ParseJsonSeparatorsAsync(object value, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
        {
            using var values = value is PyTuple ? MaterializeUnpackingSequence(value, span, context, maximumItems: 3)
                : asynchronous
                ? new UnpackingValues(await PyIteration.MaterializeLeasedAsync(value, span, context, maximumItems: 3).ConfigureAwait(false))
                : MaterializeUnpackingSequence(value, span, context, maximumItems: 3);
            if (values.Items.Count != 2) throw new LythonRuntimeException("ValueError", DescribeLoopArityMismatch(2, values.Items.Count), span);
            return new(values.Items[0], values.Items[1]);
        }

        private static object GetOptional(object[] arguments, int index)
            => index < arguments.Length ? arguments[index] : PyNone.Instance;


        private enum JsonDumpCallForm
        {
            Dump,
            Dumps
        }


        private sealed class UnsupportedJsonClassFactory : ICallable, INamedRuntimeCallable, IPyRenderableValue
        {
            public UnsupportedJsonClassFactory(string name)
            {
                Name = name;
            }

            public string Name { get; }

            public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            {
                _ = arguments;
                context.CheckExecution(span);
                throw new LythonRuntimeException("NotImplementedError", $"{Name} custom classes are not supported by Lython's JSON subset.", span);
            }

            public PyString RenderPython(PyRenderingContext context)
            {
                _ = context;
                return PyString.FromString("<class '" + Name + "'>");
            }

            public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
        }

    }
}
