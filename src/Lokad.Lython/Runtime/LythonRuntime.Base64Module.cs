using System.Buffers;
using System.Buffers.Text;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private sealed class BinasciiModule : PyModule
    {
        internal static readonly BinasciiModule Instance = new();
        internal static readonly ExceptionTypeValue ErrorType = new(ModuleException("binascii", "Error"));

        private BinasciiModule() : base("binascii") { }

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name == "Error" ? ErrorType : null;
            return value is not null;
        }
    }

    private sealed class Base64Module : PyModule
    {
        internal static readonly Base64Module Instance = new();
        private const int ChunkSize = 3 * 4096;
        private static readonly BuiltinCallable EncodeCallable = BuiltinCallable.Create(
            LythonCallableSignature.Create("base64.b64encode", ["s", "altchars"], requiredCount: 1), Encode);
        private static readonly BuiltinCallable DecodeCallable = BuiltinCallable.Create(
            LythonCallableSignature.Create("base64.b64decode", ["s", "altchars", "validate"], requiredCount: 1), Decode);

        private Base64Module() : base("base64") { }

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "b64encode" => EncodeCallable,
                "b64decode" => DecodeCallable,
                _ => null,
            };
            return value is not null;
        }

        private static object Encode(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            RequireStandardAlphabet(arguments, span);
            if (arguments[0] is not PyBytes input)
                throw RuntimeErrors.Type("base64.b64encode() requires bytes.", span);

            var size = ((input.Length + 2L) / 3) * 4;
            if (size > Array.MaxLength)
                throw new LythonRuntimeException("OverflowError", "Base64 output is too large to represent as bytes.", span);
            var governor = context.MemoryGovernor;
            using var storage = governor.ReserveTemporary(PyBytes.EstimateApproximateBytes((int)size), span);
            context.CheckExecution(span);
            var result = new byte[(int)size];
            var remaining = input.Bytes;
            var destination = result.AsSpan();
            while (!remaining.IsEmpty)
            {
                context.CheckExecution(span);
                var chunk = remaining[..Math.Min(remaining.Length, ChunkSize)];
                var status = Base64.EncodeToUtf8(chunk, destination, out var consumed, out var written);
                if (status != OperationStatus.Done || consumed != chunk.Length)
                    throw new InvalidOperationException("The computed Base64 capacity must fit the input.");
                remaining = remaining[consumed..];
                destination = destination[written..];
            }
            context.CheckExecution(span);
            return new PyBytes(result, governor, span, storage);
        }

        private static object Decode(object[] arguments, LythonSourceSpan span, ExecutionContext context)
        {
            RequireStandardAlphabet(arguments, span);
            if (arguments.Length > 2 && arguments[2] is not (false or PyNone))
                throw new LythonRuntimeException("NotImplementedError", "base64.b64decode() supports validate=False.", span);

            var data = DecodeInput(arguments[0], context, span);
            var (end, digits) = Inspect(data, context, span);
            var length = (int)(digits * 6L / 8);
            var governor = context.MemoryGovernor;
            using var storage = governor.ReserveTemporary(PyBytes.EstimateApproximateBytes(length), span);
            context.CheckExecution(span);
            var result = new byte[length];
            var bits = 0;
            var available = 0;
            var written = 0;
            for (var index = 0; index < end; index++)
            {
                if ((index & 4095) == 0) context.CheckExecution(span);
                var digit = Digit(data[index]);
                if (digit < 0) continue;
                bits = (bits << 6) | digit;
                available += 6;
                if (available < 8) continue;
                available -= 8;
                result[written++] = unchecked((byte)(bits >> available));
            }
            context.CheckExecution(span);
            return new PyBytes(result, governor, span, storage);
        }

        private static void RequireStandardAlphabet(object[] arguments, LythonSourceSpan span)
        {
            if (arguments.Length > 1 && arguments[1] is not PyNone)
                throw new LythonRuntimeException("NotImplementedError", "Base64 alternate alphabets are not supported.", span);
        }

        private static ReadOnlySpan<byte> DecodeInput(object value, ExecutionContext context, LythonSourceSpan span)
        {
            if (value is PyBytes bytes) return bytes.Bytes;
            if (!PyStringOps.TryAsString(value, out var text))
                throw RuntimeErrors.Type("base64.b64decode() requires bytes or an ASCII string.", span);

            // CPython validates the whole string before processing any padding.
            var source = text.Utf8Span;
            for (var rest = source; !rest.IsEmpty;)
            {
                context.CheckExecution(span);
                var chunk = Math.Min(ChunkSize, rest.Length);
                if (!System.Text.Ascii.IsValid(rest[..chunk]))
                    throw RuntimeErrors.Value("string argument should contain only ASCII characters", span);
                rest = rest[chunk..];
            }
            return source;
        }

        private static (int End, int Digits) Inspect(ReadOnlySpan<byte> data, ExecutionContext context, LythonSourceSpan span)
        {
            // A permissive decode ignores noise and stops at the first complete
            // padded quantum. Count admitted output without a normalized copy.
            var digits = 0;
            var padding = 0;
            for (var index = 0; index < data.Length; index++)
            {
                if ((index & 4095) == 0) context.CheckExecution(span);
                var value = data[index];
                if (value == (byte)'=')
                {
                    var tail = digits & 3;
                    if (tail >= 2 && ++padding == 4 - tail) return (index, digits);
                }
                else if (Digit(value) >= 0)
                {
                    digits++;
                    padding = 0;
                }
            }

            return (digits & 3) switch
            {
                0 => (data.Length, digits),
                1 => throw Error($"Invalid base64-encoded string: number of data characters ({digits}) cannot be 1 more than a multiple of 4", span),
                _ => throw Error("Incorrect padding", span),
            };
        }

        private static int Digit(byte value) => value switch
        {
            >= (byte)'A' and <= (byte)'Z' => value - 'A',
            >= (byte)'a' and <= (byte)'z' => value - 'a' + 26,
            >= (byte)'0' and <= (byte)'9' => value - '0' + 52,
            (byte)'+' => 62,
            (byte)'/' => 63,
            _ => -1,
        };

        private static LythonRuntimeException Error(string message, LythonSourceSpan span)
            => new(BinasciiModule.ErrorType.ExceptionIdentity, message, span);
    }
}
