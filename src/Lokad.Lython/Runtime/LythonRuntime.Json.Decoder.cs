using System.Numerics;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    // Ordinary JSONDecoder instances (N37): reusable and independent, each
    // carrying constructor-captured scanner options plus writable public
    // attributes, matching CPython when those attributes are later replaced.
    internal sealed class JsonDecoderObject : IPyTruthyValue, IPyRenderableValue, IPyMutableDynamicAttributes
    {
        private static readonly LythonCallableSignature ParseConstantSignature = LythonCallableSignature.Create("json.parse_constant", ["s"]);

        internal JsonDecoderObject(JsonLoadOptions options, JsonLoadOptions scannerOptions, ExecutionContext context)
        {
            Options = scannerOptions;
            context.TryGetBuiltin("int", out var integer);
            context.TryGetBuiltin("float", out var floating);
            Attributes = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["strict"] = options.Strict,
                ["object_hook"] = (object?)options.ObjectHook ?? PyNone.Instance,
                ["object_pairs_hook"] = (object?)options.ObjectPairsHook ?? PyNone.Instance,
                ["parse_int"] = scannerOptions.ParseInt ?? integer!,
                ["parse_float"] = scannerOptions.ParseFloat ?? floating!,
                ["parse_constant"] = scannerOptions.ParseConstant ?? BoundCallable.Create(ParseDefaultConstant, ParseConstantSignature)
            };
        }

        private static object ParseDefaultConstant(object[] arguments, LythonSourceSpan span, ExecutionContext _)
        {
            if (arguments[0] is not PyString text)
                throw new LythonRuntimeException("TypeError", "JSON constant must be a string", span);
            var token = text.Utf8Span;
            if (token.SequenceEqual("NaN"u8)) return PythonNaN;
            if (token.SequenceEqual("Infinity"u8)) return double.PositiveInfinity;
            if (token.SequenceEqual("-Infinity"u8)) return double.NegativeInfinity;
            throw new LythonRuntimeException("KeyError", "Unknown JSON constant", span);
        }

        internal JsonLoadOptions Options { get; }

        internal Dictionary<string, object> Attributes { get; }

        public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value) => JsonDecoderMembers.TryGetMember(this, name, out value);

        public bool TrySetMember(string name, object value)
        {
            if (!Attributes.ContainsKey(name)) return false;
            Attributes[name] = value;
            return true;
        }

        public bool IsTruthy() => true;

        public PyString RenderPython(PyRenderingContext context)
        {
            _ = context;
            return PyString.FromString("<json.decoder.JSONDecoder object>");
        }

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);

        public object Decode(object[] arguments, LythonSourceSpan span, ExecutionContext context)
            => DecodeCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

        public ValueTask<object> DecodeAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
            => DecodeCoreAsync(arguments, span, context, true);

        private async ValueTask<object> DecodeCoreAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
        {
            if (arguments.Length != 1)
            {
                throw new LythonRuntimeException("TypeError", "JSONDecoder.decode() takes exactly one argument (" + arguments.Length + " given).", span);
            }

            if (!PyStringOps.TryAsString(arguments[0], out var text))
            {
                throw new LythonRuntimeException("TypeError", "expected string or bytes-like object, got '" + UnboundTypeMethod.PythonTypeName(arguments[0], context) + "'", span);
            }

            context.CheckExecution(span);
            return asynchronous
                ? await JsonModule.Instance.ParseJsonTextAsync(text, Options, context, span).ConfigureAwait(false)
                : JsonModule.Instance.ParseJsonText(text, Options, context, span);
        }

        public object RawDecode(object[] arguments, LythonSourceSpan span, ExecutionContext context)
            => RawDecodeCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

        public ValueTask<object> RawDecodeAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context)
            => RawDecodeCoreAsync(arguments, span, context, true);

        private async ValueTask<object> RawDecodeCoreAsync(object[] arguments, LythonSourceSpan span, ExecutionContext context, bool asynchronous)
        {
            if (arguments.Length is < 1 or > 2)
            {
                throw new LythonRuntimeException("TypeError", "JSONDecoder.raw_decode() takes from 1 to 2 arguments (" + arguments.Length + " given).", span);
            }

            var index = 0L;
            if (arguments.Length == 2)
            {
                var argument = arguments[1];
                var coerced = argument is PyInstance
                    ? await CoerceTypeIndexAsync(argument, context, span, asynchronous).ConfigureAwait(false)
                    : argument;
                index = NormalizeJsonRawIndex(coerced ?? PyNone.Instance, context, span);
            }

            if (!PyStringOps.TryAsString(arguments[0], out var text))
            {
                throw new LythonRuntimeException("TypeError", "first argument must be a string, not " + UnboundTypeMethod.PythonTypeName(arguments[0], context), span);
            }

            if (index < 0)
            {
                throw new LythonRuntimeException("ValueError", "idx cannot be negative", span);
            }
            context.CheckExecution(span);
            var (value, end) = asynchronous
                ? await JsonModule.Instance.DecodeJsonRawValueAsync(text, index, Options, context, span).ConfigureAwait(false)
                : JsonModule.Instance.DecodeJsonRawValue(text, index, Options, context, span);
            return new PyTuple(new object[] { value, new BigInteger(end) }, context.MemoryGovernor, span);
        }

        // idx follows the __index__ protocol like CPython sequence indexing:
        // ssize_t conversion precedes text validation; negativity is checked
        // afterwards. Past-the-end indices are reported by the prefix reader.
        private static long NormalizeJsonRawIndex(object value, ExecutionContext context, LythonSourceSpan span)
        {
            BigInteger integer = value switch
            {
                _ when Numbers.PyNumberOps.TryAsInteger(value, out var integerValue) => integerValue,
                _ => throw new LythonRuntimeException("TypeError", "'" + RuntimeErrors.DatetimeQualifiedTypeName(value, context) + "' object cannot be interpreted as an integer", span),
            };

            if (integer > long.MaxValue || integer < long.MinValue)
            {
                throw new LythonRuntimeException("OverflowError", "Python int too large to convert to C ssize_t", span);
            }

            return (long)integer;
        }
    }

    // The stable json.JSONDecoder class identity: construction binds the
    // keyword-only load options (matching the loads() bundle plus strict)
    // while module-function layouts stay positional-first on their own
    // signatures. Cached by the module, so identity and isinstance agree
    // across direct, imported and aliased references.
    internal sealed class JsonDecoderClass : ICallable, INamedRuntimeCallable, IPyRenderableValue, IPyDynamicAttributes, IPyContextualDynamicAttributes
    {
        public static readonly JsonDecoderClass Instance = new();

        private JsonDecoderClass()
        {
        }

        public string Name => "json.JSONDecoder";

        public bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            if (name == "__name__" || name == "__qualname__")
            {
                value = PyString.FromString("JSONDecoder");
                return true;
            }

            if (name == "__module__")
            {
                value = PyString.FromString("json.decoder");
                return true;
            }

            value = PyNone.Instance;
            return false;
        }

        public bool TryGetMember(string memberName, ExecutionContext context, LythonSourceSpan span, [MaybeNullWhen(false)] out object value)
        {
            _ = context;
            _ = span;
            return TryGetMember(memberName, out value);
        }

        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            return BindDecoderOptions(arguments, span, context);
        }

        public ValueTask<object> InvokeAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            context.CheckExecution(span);
            return CreateDecoderAsync(arguments, span, context);
        }

        private static async ValueTask<object> CreateDecoderAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => await BindDecoderOptionsAsync(arguments, span, context).ConfigureAwait(false);

        internal static JsonDecoderObject BindDecoderOptions(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => BindDecoderOptionsCoreAsync(arguments, span, context, false).GetAwaiter().GetResult();

        internal static ValueTask<JsonDecoderObject> BindDecoderOptionsAsync(CallArgumentValue[] arguments, LythonSourceSpan span, ExecutionContext context)
            => BindDecoderOptionsCoreAsync(arguments, span, context, true);

        private static async ValueTask<JsonDecoderObject> BindDecoderOptionsCoreAsync(CallArgumentValue[] arguments,
            LythonSourceSpan span, ExecutionContext context, bool asynchronous)
        {
            var options = BindLoadOptions(arguments, span);
            var scanner = await options.PrepareAsync(context, span, asynchronous).ConfigureAwait(false);
            return new(options, scanner, context);
        }

        // json.load/loads already bind these named slots. Validate in the same
        // order as constructor forwarding, without rebuilding keyword arguments.
        internal static JsonLoadOptions BindModuleLoadOptions(
            BoundBuiltinArguments bound,
            IReadOnlyList<KeyValuePair<string, object>> extras,
            LythonSourceSpan span)
        {
            var values = bound.Values;
            var objectHook = JsonModule.OptionalJsonValue(values[2]);
            var parseFloat = JsonModule.OptionalJsonValue(values[3]);
            var parseInt = JsonModule.OptionalJsonValue(values[4]);
            var parseConstant = JsonModule.OptionalJsonValue(values[5]);
            var objectPairsHook = JsonModule.OptionalJsonValue(values[6]);
            if (extras.Count > 0)
            {
                throw UnexpectedKeyword(extras[0].Key, span);
            }

            return JsonLoadOptions.Create(objectHook, parseFloat, parseInt, parseConstant, objectPairsHook,
                bound.Assigned[7] ? values[7] : JsonLoadOptions.Default.Strict);
        }

        internal static JsonLoadOptions BindLoadOptions(CallArgumentValue[] arguments, LythonSourceSpan span)
        {
            object? objectHook = null;
            object? parseFloat = null;
            object? parseInt = null;
            object? parseConstant = null;
            object? objectPairsHook = null;
            object strict = JsonLoadOptions.Default.Strict;
            var positional = 0;
            foreach (var argument in arguments)
            {
                if (argument.IsPositional)
                {
                    positional++;
                    continue;
                }

                switch (argument.KeywordName)
                {
                    case "object_hook":
                        objectHook = JsonModule.OptionalJsonValue(argument.Value);
                        break;
                    case "parse_float":
                        parseFloat = JsonModule.OptionalJsonValue(argument.Value);
                        break;
                    case "parse_int":
                        parseInt = JsonModule.OptionalJsonValue(argument.Value);
                        break;
                    case "parse_constant":
                        parseConstant = JsonModule.OptionalJsonValue(argument.Value);
                        break;
                    case "strict":
                        strict = argument.Value;
                        break;
                    case "object_pairs_hook":
                        objectPairsHook = JsonModule.OptionalJsonValue(argument.Value);
                        break;
                    default:
                        throw UnexpectedKeyword(argument.KeywordName, span);
                }
            }

            if (positional > 0)
            {
                throw new LythonRuntimeException("TypeError", "JSONDecoder.__init__() takes 1 positional argument but " + (positional + 1) + " were given.", span);
            }

            return JsonLoadOptions.Create(objectHook, parseFloat, parseInt, parseConstant, objectPairsHook, strict);
        }

        private static LythonRuntimeException UnexpectedKeyword(string keyword, LythonSourceSpan span)
            => new("TypeError", "JSONDecoder.__init__() got an unexpected keyword argument '" + keyword + "'", span);

        public PyString RenderPython(PyRenderingContext context)
        {
            _ = context;
            return PyString.FromString("<class 'json.JSONDecoder'>");
        }

        public PyString RenderInterpolated(PyRenderingContext context) => RenderPython(context);
    }

    internal static class JsonDecoderMembers
    {
        public static bool TryGetMember(JsonDecoderObject decoder, string name, [MaybeNullWhen(false)] out object value)
        {
            if (decoder.Attributes.TryGetValue(name, out value!)) return true;
            value = name switch
            {
                "decode" => BoundCallable.Create((arguments, span, context) => decoder.Decode(arguments, span, context), LythonKnownCallableSignatures.Json.DecoderDecode, (arguments, span, context) => decoder.DecodeAsync(arguments, span, context)),
                "raw_decode" => BoundCallable.Create((arguments, span, context) => decoder.RawDecode(arguments, span, context), LythonKnownCallableSignatures.Json.DecoderRawDecode, (arguments, span, context) => decoder.RawDecodeAsync(arguments, span, context)),
                _ => MissingMemberValue.Instance,
            };

            return !ReferenceEquals(value, MissingMemberValue.Instance);
        }
    }
}
