using System.Numerics;
using System.Text;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    internal sealed class UnicodeDataModule : PyModule
    {
        internal static readonly UnicodeDataModule Instance = new();
        private UnicodeDataModule() : base("unicodedata") { }

        // Indexed by System.Globalization.UnicodeCategory.
        internal static readonly PyString[] Categories = "Lu Ll Lt Lm Lo Mn Mc Me Nd Nl No Zs Zl Zp Cc Cf Cs Co Pc Pd Ps Pe Pi Pf Po Sm Sc Sk So Cn"
            .Split(' ').Select(static name => PyString.FromString(name)).ToArray();

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = name switch
            {
                "unidata_version" => PyString.FromString("15.1.0"),
                "category" or "combining" => BuiltinCallable.CreateBorrowed(
                    Signature(name, ["chr"], 1), (args, span, _) =>
                    {
                        var rune = Character(args[0], span);
                        return name == "category" ? Categories[(int)UnicodeData.Category(rune)]
                            : new BigInteger(UnicodeData.Lookup(rune.Value).Combining);
                    }),
                "decimal" or "digit" or "numeric" => BuiltinCallable.CreateBorrowed(
                    Signature(name, ["chr", "default"], 1), (args, span, _) =>
                    {
                        var rune = Character(args[0], span);
                        var number = name switch
                        {
                            "decimal" => UnicodeData.Decimal(rune),
                            "digit" => UnicodeData.Digit(rune),
                            _ => UnicodeData.Numeric(rune),
                        };
                        if (number != -1) return name == "numeric" ? number : new BigInteger(number);
                        if (args.Length == 2) return args[1];
                        throw new LythonRuntimeException("ValueError", name == "numeric" ? "not a numeric character" : $"not a {name}", span);
                    }),
                "normalize" or "is_normalized" => BuiltinCallable.CreateBorrowed(
                    Signature(name, ["form", "unistr"], 2), (args, span, context) =>
                    {
                        if (args[0] is not PyString form || args[1] is not PyString text)
                            throw RuntimeErrors.Type($"{name}() requires two strings.", span);
                        var check = name == "is_normalized";
                        if (text.ByteLength == 0) return check ? true : text;
                        var kind = form.Utf8Span switch
                        {
                            [(byte)'N', (byte)'F', (byte)'C'] => NormalizationForm.FormC,
                            [(byte)'N', (byte)'F', (byte)'D'] => NormalizationForm.FormD,
                            [(byte)'N', (byte)'F', (byte)'K', (byte)'C'] => NormalizationForm.FormKC,
                            [(byte)'N', (byte)'F', (byte)'K', (byte)'D'] => NormalizationForm.FormKD,
                            _ => throw new LythonRuntimeException("ValueError", "invalid normalization form", span),
                        };
                        return UnicodeNormalization.Apply(kind, text, check, context, span);
                    }),
                _ => null
            };
            return value is not null;
        }

        private static LythonCallableSignature Signature(string name, string[] parameters, int required)
            => LythonCallableSignature.Create("unicodedata." + name, parameters, required, parameters.Length,
                LythonVariadicParameters.None, parameters.Length);

        private static Rune Character(object value, LythonSourceSpan span)
        {
            if (value is PyString text && text.ByteLength is > 0 and <= 4)
            {
                Rune.DecodeFromUtf8(text.Utf8Span, out var rune, out var length);
                if (length == text.ByteLength) return rune;
            }
            throw RuntimeErrors.Type("Expected a unicode character.", span);
        }
    }
}
