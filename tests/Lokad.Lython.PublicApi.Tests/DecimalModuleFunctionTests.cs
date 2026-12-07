using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class DecimalModuleFunctionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SignAndQuantumAcceptIntegersWithoutConvertingTheirMagnitude(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            from decimal import Decimal
            huge = 10 ** 100
            value = Decimal('1.0')
            print(value.copy_sign(-huge), Decimal('-0.00').copy_sign(huge), value.copy_sign(Decimal('-0.00')))
            print(value.same_quantum(huge), Decimal('1').same_quantum(huge), Decimal('1').same_quantum(True))
            for name in ('copy_sign', 'same_quantum'):
                try: getattr(value, name)(2.0)
                except TypeError: print(name, 'rejected float')
            """);
        using var result = asynchronous ? await script.RunAsync(new MockLythonHost()) : script.Run(new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("-1.0 0.00 -1.0\nFalse True True\ncopy_sign rejected float\nsame_quantum rejected float\n", result.StandardOutput);
    }

    [Fact]
    public void DecimalModule_Functions_HaveDirectCoverage()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from decimal import Decimal, ROUND_DOWN

x = Decimal("2.5000")
vals = []
vals.append(f"{x + 2}")
vals.append(f"{x * 2}")
vals.append(f"{x / 2}")
vals.append(f"{Decimal('2.59').quantize(Decimal('0.1'), ROUND_DOWN)}")
vals.append(f"{x.normalize()}")
vals.append(f"{Decimal('4').sqrt()}")
vals.append(str(int(Decimal("0").exp() * 1000)))
vals.append(str(int(Decimal("1").ln() * 1000)))
vals.append(f"{Decimal('1000').log10()}")
vals.append(f"{Decimal('-2').copy_abs()}")
vals.append(f"{Decimal('2').copy_negate()}")
vals.append(f"{Decimal('2').copy_sign(Decimal('-1'))}")
vals.append(f"{Decimal('2.9').to_integral_value()}")
vals.append(str(Decimal("1.0") == 1))
vals.append(str(Decimal("3.0") > 2))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("4.5000|5.0000|1.2500|2.5|2.5|2|1000|0|3|2|-2|-2|3|True|True", host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_ConstantsAndRoundingModes_HaveDirectCoverage()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from decimal import Decimal, ROUND_HALF_EVEN, ROUND_UP, InvalidOperation, DivisionByZero

vals = []
vals.append(f"{Decimal('2.55').quantize(Decimal('0.1'), ROUND_HALF_EVEN)}")
vals.append(f"{Decimal('2.51').quantize(Decimal('0.1'), ROUND_UP)}")
try:
    raise InvalidOperation("bad")
except InvalidOperation as ex:
    vals.append(ex.type)
    vals.append(ex.message)
try:
    raise DivisionByZero("zero")
except DivisionByZero as ex:
    vals.append(ex.type)
    vals.append(ex.message)
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("2.6|2.6|InvalidOperation|bad|DivisionByZero|zero", host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_ContextsAndTuples_HaveDirectCoverage()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from decimal import Decimal, DecimalTuple, Context, getcontext, setcontext, localcontext, ROUND_DOWN, ROUND_HALF_UP

vals = []
ctx = getcontext()
vals.append(str(ctx.prec))
ctx.rounding = ROUND_DOWN
vals.append(f"{Decimal('2.9').to_integral_value()}")
setcontext(Context(prec=9, rounding=ROUND_HALF_UP))
vals.append(str(getcontext().prec))
vals.append(f"{Decimal('2.5').to_integral_value()}")
with localcontext(Context(rounding=ROUND_DOWN)) as local:
    vals.append(str(local.prec))
    vals.append(f"{Decimal('2.9').to_integral_value()}")
vals.append(f"{Decimal('2.5').to_integral_value()}")
t = Decimal('12.30').as_tuple()
vals.append(str(t.sign))
vals.append(f"{t.digits}")
vals.append(str(t.exponent))
vals.append(f"{Decimal(DecimalTuple(0, (1, 2, 3), -2))}")
vals.append(f"{getcontext().copy().create_decimal('4.50')}")
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("28|2|9|3|28|2|3|0|(1, 2, 3, 0)|-2|1.23|4.50", host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_OutOfRangeValuesStayShaped()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from decimal import Decimal, InvalidOperation
vals = []
vals.append(str(Decimal("1E-29")))
vals.append(str(Decimal("1E-29").as_tuple()))
vals.append(str(Decimal("0E+29")))
vals.append(str(Decimal("0E+29").as_tuple()))
vals.append(str(Decimal("0.12345678901234567890123456789")))
vals.append(str(Decimal("1E+20")))
vals.append(str(Decimal("1.50")))
vals.append(str(Decimal("0.1")))
try:
    Decimal("1.5").quantize(Decimal("1E-28"))
except InvalidOperation:
    vals.append('InvalidOperation')
vals.append(str(Decimal("0.5").quantize(Decimal("1E-28"))))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(
            "0E-29|DecimalTuple(sign=0, digits=(0,), exponent=-29)|0E+29|DecimalTuple(sign=0, digits=(0,), exponent=29)|0.1234567890123456789012345679|1E+20|1.50|0.1|InvalidOperation|0.5000000000000000000000000000",
            host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_ActiveContextControlsRoundingOperations()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from decimal import Decimal, ROUND_DOWN, ROUND_UP, getcontext

context = getcontext()
context.rounding = ROUND_DOWN
values = [
    str(round(Decimal("1.29"), 1)),
    str(round(Decimal("129"), -1)),
    str(round(Decimal("1.9"))),
    str(Decimal("1.29").quantize(Decimal("0.1"))),
    str(Decimal("1.9").to_integral_value(context=None)),
    str(Decimal("1.21").to_integral_value(ROUND_UP)),
]
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(values))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("1.2|1.2E+2|2|1.2|1|2", host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_ExpandedMethodsAndRoundingModes_HaveDirectCoverage()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from decimal import Decimal, ROUND_CEILING, ROUND_FLOOR, ROUND_HALF_UP, ROUND_HALF_DOWN, ROUND_05UP

vals = []
vals.append(f"{Decimal('2.55').quantize(Decimal('0.1'), ROUND_HALF_UP)}")
vals.append(f"{Decimal('2.55').quantize(Decimal('0.1'), ROUND_HALF_DOWN)}")
vals.append(f"{Decimal('-2.51').quantize(Decimal('0.1'), ROUND_FLOOR)}")
vals.append(f"{Decimal('2.51').quantize(Decimal('0.1'), ROUND_CEILING)}")
vals.append(f"{Decimal('1.51').quantize(Decimal('0.1'), ROUND_05UP)}")
vals.append(str(Decimal('123.45').adjusted()))
vals.append(f"{Decimal('2').compare(Decimal('3'))}")
vals.append(f"{Decimal('1.0').compare_total(Decimal('1.00'))}")
vals.append(str(Decimal('1').is_nan()))
vals.append(str(Decimal('1').is_infinite()))
vals.append(str(Decimal('1').is_finite()))
vals.append(str(Decimal('0').is_zero()))
vals.append(str(Decimal('-2').is_signed()))
vals.append(f"{Decimal('123.45').to_eng_string()}")
vals.append(f"{Decimal('12.3').scaleb(2)}")
vals.append(f"{Decimal('12.3').shift(2)}")
vals.append(f"{Decimal('12.3').rotate(1)}")
vals.append(str(Decimal('1.2').same_quantum(Decimal('3.4'))))
vals.append(str(Decimal('1.2').same_quantum(Decimal('3.45'))))
vals.append(f"{Decimal('10').remainder_near(Decimal('6'))}")
vals.append(f"{Decimal('-2').min(Decimal('3'))}")
vals.append(f"{Decimal('-2').max(Decimal('3'))}")
vals.append(f"{Decimal('-2').min_mag(Decimal('3'))}")
vals.append(f"{Decimal('-2').max_mag(Decimal('3'))}")
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("2.6|2.5|-2.6|2.6|1.6|2|-1|1|False|False|True|True|True|123.45|1.23E+3|1230.0|123.0|True|False|-2|-2|3|-2|3", host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_RetainsRepresentableExponentAndQuantumMetadata()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import copy
from decimal import Decimal, DecimalTuple

x = Decimal("1E+3")
values = [
    str(x),
    repr(x),
    str(x.as_tuple()),
    str(copy.copy(x)),
    str(x.copy_abs()),
    str(x + Decimal("0E+2")),
    str(x * Decimal("1.0")),
    str(Decimal(DecimalTuple(0, (1, 2, 3, 0), -2))),
]
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(values))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("1E+3|Decimal('1E+3')|DecimalTuple(sign=0, digits=(1,), exponent=3)|1E+3|1E+3|1.0E+3|1.0E+3|12.30", host.ReadText("/out.txt"));
    }

    [Fact]
    public void DecimalModule_StaticDiagnosticsCoverExpandedSurface()
    {
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from decimal import Decimal, DecimalTuple, Context, getcontext, setcontext, localcontext, ROUND_DOWN

ctx = getcontext()
ctx.prec
ctx.rounding = ROUND_DOWN
setcontext(Context(prec=9, rounding=ROUND_DOWN))
with localcontext(Context()) as local:
    local.copy()
d = Decimal("1.25")
d.quantize(Decimal("0.1"), ROUND_DOWN)
d.as_tuple().digits
d.adjusted()
d.compare(Decimal("2"))
d.is_finite()
d.scaleb(2)
d.fma(Decimal("2"), Decimal("3"))
d.fma(Decimal("2"), Decimal("3")).as_tuple()
d.fma(Decimal("2"), Decimal("3")).as_tuple()
d.logb().as_tuple()
d.compare_signal(Decimal("1"))
d.radix()
d.canonical()
d.conjugate()
d.as_integer_ratio()
d.is_qnan()
d.is_canonical()
Decimal(DecimalTuple(0, (1, 2), -1))
""");

        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Code + ":" + d.Message)));

        var invalid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from decimal import Decimal, Context

Decimal(1, 2, 3)
Decimal("1").as_tuple(1)
Decimal("1").fma(Decimal("1"))
Decimal("1").logb(1, 2)
Decimal("1").radix(1)
Decimal("1").copy_abs(1)
Decimal("1").copy_negate(1)
Decimal("1").bogus()
Context().copy(1)
""");

        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3151" && d.Message.Contains("decimal.Decimal", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Decimal.as_tuple", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3113" && d.Message.Contains("bogus", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Context.copy", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Decimal.fma", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Decimal.logb", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Decimal.radix", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Decimal.copy_abs", StringComparison.Ordinal));
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3156" && d.Message.Contains("Decimal.copy_negate", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(
        """
from decimal import Decimal
Decimal("1") / 0
""",
        "DivisionByZero",
        "division by zero")]
    [InlineData(
        """
from decimal import Decimal
Decimal("1") + 1.5
""",
        "TypeError",
        "unsupported operand type(s) for +: 'decimal.Decimal' and 'float'")]
    [InlineData(
        """
from decimal import Decimal
Decimal("2.5").quantize(Decimal("0.1"), "ROUND_SIDEWAYS")
""",
        "ValueError",
        "Unsupported decimal rounding mode")]
    [InlineData(
        """
from decimal import Decimal
Decimal("NaN")
""",
        "InvalidOperation",
        "NaN, sNaN, and Infinity")]
    [InlineData(
        """
from decimal import Context
Context(prec=100)
""",
        "ValueError",
        "prec")]
    [InlineData(
        """
from decimal import DecimalTuple
DecimalTuple(0, (1, 12), -1)
""",
        "ValueError",
        "digits")]
    [InlineData(
        """
from decimal import Decimal
Decimal(10 ** 30)
""",
        "InvalidOperation",
        "outside Lython\'s fixed-precision Decimal range")]
    [InlineData(
        """
from decimal import Decimal
Decimal(-(10 ** 30))
""",
        "InvalidOperation",
        "outside Lython\'s fixed-precision Decimal range")]
    [InlineData(
        """
from decimal import Decimal
Decimal(1e30)
""",
        "InvalidOperation",
        "outside Lython\'s fixed-precision Decimal range")]
    [InlineData(
        """
from decimal import Decimal
Decimal(float("inf"))
""",
        "InvalidOperation",
        "not supported by Lython")]
    [InlineData(
        """
from decimal import Decimal
Decimal("1E+30")
""",
        "InvalidOperation",
        "outside Lython\'s fixed-precision Decimal range")]
    [InlineData(
        """
from decimal import Decimal
Decimal("0E+9999999999")
""",
        "InvalidOperation",
        "fixed-precision scale")]
    [InlineData(
        """
from decimal import Decimal
Decimal("abc")
""",
        "InvalidOperation",
        "ConversionSyntax")]
    [InlineData(
        """
from decimal import Decimal
Decimal("7.9e28") * 10
""",
        "Overflow",
        "overflowed")]
    [InlineData(
        """
from decimal import Decimal
Decimal("7.9e28") + Decimal("7.9e28")
""",
        "Overflow",
        "overflowed")]
    [InlineData(
        """
from decimal import Decimal
Decimal("7.9e28") / Decimal("0.01")
""",
        "Overflow",
        "overflowed")]
    [InlineData(
        """
from decimal import Decimal
Decimal("1E+10") ** 3
""",
        "Overflow",
        "overflowed")]
    [InlineData(
        """
from decimal import Decimal
Decimal("1.5").quantize(Decimal("1E-29"))
""",
        "InvalidOperation",
        "fixed-precision scale")]
    [InlineData(
        """
from decimal import Decimal
Decimal("7e28").exp()
""",
        "NotImplementedError",
        "transcendental")]
    [InlineData(
        """
from decimal import Decimal
Decimal("0.5") ** -1000000
""",
        "Overflow",
        "overflowed")]
    [InlineData(
        """
from decimal import Decimal
Decimal("150").quantize(Decimal("1E-28"))
""",
        "InvalidOperation",
        "InvalidOperation")]
    [InlineData(
        """
from decimal import Decimal
Decimal("150").quantize(Decimal("1E-28"), "ROUND_DOWN")
""",
        "InvalidOperation",
        "InvalidOperation")]
    [InlineData(
        """
from decimal import Decimal
pow(Decimal('10'), Decimal('30'), 10 ** 100)
""",
        "InvalidOperation",
        "InvalidOperation")]
    public void DecimalModule_NearMissContracts_FailPrecisely(string source, string exceptionType, string messageFragment)
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, new MockLythonHost());

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal(exceptionType, result.Failure?.ExceptionType);
        Assert.Contains(messageFragment, result.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DecimalFloatComparisonsCompareExactly()
    {
        // Decimal compares exactly against floats and huge integers like
        // CPython instead of refusing mixed domains, in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from decimal import Decimal
            results = []
            results.append(str(Decimal('1.5') == 1.5))
            results.append(str(Decimal('1.5') < 2.0))
            results.append(str(2.0 > Decimal('1.5')))
            results.append(str(Decimal('1') == 1))
            results.append(str(Decimal('1') == 1.0))
            results.append(str(Decimal('1') < 10**100))
            results.append(str(sorted([Decimal('1.5'), 2.0])))
            results.append(str(Decimal('0.1') < 0.1))
            results.append(str(Decimal('1') < float('inf')))
            results.append(str(Decimal('1') > float('-inf')))
            results.append(str(Decimal('1') == float('inf')))
            results.append(str(Decimal('1') == float('nan')))
            results.append(str(Decimal('1.5') != 1.5))
            results.append(str(Decimal('1.5') <= 1.5))
            results.append(str(Decimal('2') >= 2.0))
            results.append(str(1.5 in [Decimal('1.5')]))
            results.append(str((min(Decimal('0.5'), 1), max(Decimal('0.5'), 0))))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "True",
            "True",
            "True",
            "True",
            "True",
            "True",
            "[Decimal('1.5'), 2.0]",
            "True",
            "True",
            "True",
            "False",
            "False",
            "False",
            "True",
            "True",
            "True",
            "(Decimal('0.5'), Decimal('0.5'))",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalOperatorTextsNameOperands()
    {
        // Decimal operator failures name the operation and both operand
        // types like CPython instead of the shared house text, in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from decimal import Decimal
            results = []
            def add_s(s):
                return Decimal('1') + s
            def pow_s(s):
                return Decimal('2') ** s
            def mod_s(s):
                return Decimal('1') % s
            def iaug(d):
                q = Decimal('1')
                q += d
                return q
            try:
                Decimal('1.5') + 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                Decimal('1.5') - 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                Decimal('1.5') * 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                Decimal('1.5') / 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                Decimal('1.5') % 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                Decimal('2') ** 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                2.0 + Decimal('1.5')
            except TypeError as e:
                results.append(str(e))
            try:
                add_s('x')
            except TypeError as e:
                results.append(str(e))
            try:
                pow_s('x')
            except TypeError as e:
                results.append(str(e))
            try:
                mod_s('x')
            except TypeError as e:
                results.append(str(e))
            try:
                Decimal('1') // 2.0
            except TypeError as e:
                results.append(str(e))
            try:
                iaug(2.0)
            except TypeError as e:
                results.append(str(e))
            try:
                pow(Decimal('2'), 2.0)
            except TypeError as e:
                results.append(str(e))
            try:
                divmod(Decimal('1'), 2.0)
            except TypeError as e:
                results.append(str(e))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "unsupported operand type(s) for +: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for -: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for *: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for /: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for %: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for ** or pow(): 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for +: 'float' and 'decimal.Decimal'",
            "unsupported operand type(s) for +: 'decimal.Decimal' and 'str'",
            "unsupported operand type(s) for ** or pow(): 'decimal.Decimal' and 'str'",
            "unsupported operand type(s) for %: 'decimal.Decimal' and 'str'",
            "unsupported operand type(s) for //: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for +=: 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for ** or pow(): 'decimal.Decimal' and 'float'",
            "unsupported operand type(s) for divmod(): 'decimal.Decimal' and 'float'",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalNanOrderingSignalsInvalidOperation()
    {
        // NaN against a decimal signals decimal.InvalidOperation like CPython
        // (catchable, with the class-carrying argument shape), in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import decimal
            from decimal import Decimal
            from collections import Counter
            results = []
            try:
                Decimal('1') < float('nan')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
                results.append(repr(e))
                results.append(str(e.args))
            try:
                float('nan') > Decimal('1')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            c = Counter()
            c['a'] = Decimal('1')
            c['b'] = float('nan')
            try:
                c.most_common()
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                repr(c)
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                sorted([Decimal('1'), float('nan')])
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            results.append(str(Decimal('1') == float('nan')))
            results.append(str(Decimal('1') != float('nan')))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation([<class 'decimal.InvalidOperation'>])",
            "([<class 'decimal.InvalidOperation'>],)",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "False",
            "True",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalFloorDivisionTruncatesAndPowersAcceptIntegralDecimals()
    {
        // Decimal // truncates toward zero (with signed-zero quotients) and
        // divmod, //= and operator.floordiv follow it, while integral-valued
        // decimals count as integer exponents and zero to the zeroth power
        // signals InvalidOperation, all like CPython in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import decimal
            import operator
            from decimal import Decimal
            results = []
            results.append(str(Decimal('7') // 3))
            results.append(str(7 // Decimal('2')))
            results.append(str(Decimal('-7') // 3))
            results.append(str(Decimal('7') // -3))
            results.append(str(Decimal('-7') // Decimal('-3')))
            results.append(str(Decimal('-1') // Decimal('2')))
            results.append(str(Decimal('1') // Decimal('3')))
            results.append(str(Decimal('7') // True))
            results.append(str(Decimal('1') // Decimal('0.5')))
            results.append(str(Decimal('7.5') // Decimal('2')))
            results.append(repr(Decimal('7') // 3))
            results.append(type(Decimal('7') // 3).__name__)
            results.append(str(divmod(Decimal('7'), 3)))
            results.append(str(divmod(7, Decimal('2'))))
            results.append(str(divmod(Decimal('-7'), 3)))
            results.append(str(divmod(Decimal('-1'), Decimal('2'))))
            def floordiv_assign():
                q = Decimal('7')
                q //= 3
                return q
            results.append(str(floordiv_assign()))
            results.append(str(operator.floordiv(Decimal('7'), 3)))
            results.append(str(Decimal('2') ** Decimal('3')))
            results.append(str(2 ** Decimal('3')))
            results.append(str(Decimal('2') ** Decimal('-1')))
            results.append(str(2 ** Decimal('-1')))
            results.append(str(Decimal('2') ** Decimal('3.0')))
            results.append(str(Decimal('2') ** True))
            results.append(str(Decimal('5') ** Decimal('0')))
            results.append(str(2 ** Decimal('0')))
            results.append(type(2 ** Decimal('-1')).__name__)
            results.append(repr(2 ** Decimal('-1')))
            try:
                Decimal('1') // 0
            except decimal.DivisionByZero as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('7.9e28') // Decimal('0.01')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('4') ** Decimal('0.5')
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            results.append(str(pow(Decimal('2'), Decimal('3'), 5)))
            results.append(type(pow(Decimal('2'), Decimal('3'), 5)).__name__)
            try:
                Decimal('0') ** 0
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
                results.append(str(e.args))
            try:
                Decimal('0') ** Decimal('0')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "2",
            "3",
            "-2",
            "-2",
            "2",
            "-0",
            "0",
            "7",
            "2",
            "3",
            "Decimal('2')",
            "Decimal",
            "(Decimal('2'), Decimal('1'))",
            "(Decimal('3'), Decimal('1'))",
            "(Decimal('-2'), Decimal('-1'))",
            "(Decimal('-0'), Decimal('-1'))",
            "2",
            "2",
            "8",
            "8",
            "0.5",
            "0.5",
            "8",
            "2",
            "1",
            "1",
            "Decimal",
            "Decimal('0.5')",
            "DivisionByZero",
            "decimal floor division by zero",
            "InvalidOperation",
            "[<class 'decimal.DivisionImpossible'>]",
            "TypeError",
            "unsupported operand type(s) for ** or pow(): 'decimal.Decimal' and 'decimal.Decimal'",
            "3",
            "Decimal",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "([<class 'decimal.InvalidOperation'>],)",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalZeroDivisorSignalsMatchCpython()
    {
        // Zero-divisor decimal signals match CPython in both modes: nonzero
        // dividends keep the established shapes (house DivisionByZero for /
        // and //, single-class InvalidOperation for %), divmod carries both
        // classes, and zero dividends are DivisionUndefined throughout.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import decimal
            from decimal import Decimal
            results = []
            try:
                Decimal('1') % 0
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
                results.append(str(e.args))
            try:
                Decimal('1').remainder_near(Decimal('0'))
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                divmod(Decimal('1'), 0)
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
                results.append(str(e.args))
            try:
                divmod(Decimal('0'), Decimal('0'))
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
                results.append(str(e.args))
            try:
                Decimal('0') / Decimal('0')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('0') // Decimal('0')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('0') % Decimal('0')
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('0').remainder_near(Decimal('0'))
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            results.append(str(decimal.DivisionUndefined))
            try:
                Decimal('1') / 0
            except decimal.DivisionByZero as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('1') // 0
            except decimal.DivisionByZero as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                divmod(Decimal('1'), 0)
            except decimal.DivisionByZero:
                results.append('caught-as-divisionbyzero')
            except decimal.InvalidOperation as e:
                results.append('caught-as-invalidoperation')
                results.append(str(e.args))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "([<class 'decimal.InvalidOperation'>],)",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>, <class 'decimal.DivisionByZero'>]",
            "([<class 'decimal.InvalidOperation'>, <class 'decimal.DivisionByZero'>],)",
            "InvalidOperation",
            "[<class 'decimal.DivisionUndefined'>]",
            "([<class 'decimal.DivisionUndefined'>],)",
            "InvalidOperation",
            "[<class 'decimal.DivisionUndefined'>]",
            "InvalidOperation",
            "[<class 'decimal.DivisionUndefined'>]",
            "InvalidOperation",
            "[<class 'decimal.DivisionUndefined'>]",
            "InvalidOperation",
            "[<class 'decimal.DivisionUndefined'>]",
            "<class 'decimal.DivisionUndefined'>",
            "DivisionByZero",
            "decimal division by zero",
            "DivisionByZero",
            "decimal floor division by zero",
            "caught-as-invalidoperation",
            "([<class 'decimal.InvalidOperation'>, <class 'decimal.DivisionByZero'>],)",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalUnaryPlusMinusYieldPositiveZero()
    {
        // Unary minus and plus yield positive zero for zero operands like
        // CPython (unlike the pure sign flip of copy_negate), at any
        // exponent, in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import operator
            from decimal import Decimal
            results = []
            results.append(str(-Decimal('0')))
            results.append(repr(-Decimal('0')))
            results.append(str(-Decimal('-0')))
            results.append(str(-Decimal('0.00')))
            results.append(repr(-Decimal('0.00')))
            results.append(str(+Decimal('-0')))
            results.append(str(+Decimal('-0.00')))
            results.append(str(-Decimal('1.5')))
            results.append(str(Decimal('0').copy_negate()))
            results.append(str((-Decimal('0')).as_tuple()))
            results.append(str(operator.neg(Decimal('0'))))
            results.append(str(operator.pos(Decimal('-0'))))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "0",
            "Decimal('0')",
            "0",
            "0.00",
            "Decimal('0.00')",
            "0",
            "0.00",
            "-1.5",
            "-0",
            "DecimalTuple(sign=0, digits=(0,), exponent=0)",
            "0",
            "0",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalModularPowerMatchesCpython()
    {
        // Three-argument pow with integral decimal operands computes the
        // truncated-remainder modular power like CPython (always Decimal
        // when a decimal is involved), while negative exponents, zero
        // moduli and fractional operands signal InvalidOperation, in both
        // modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import decimal
            from decimal import Decimal
            results = []
            results.append(str(pow(Decimal('2'), Decimal('3'), 5)))
            results.append(repr(pow(Decimal('2'), Decimal('3'), 5)))
            results.append(type(pow(Decimal('2'), Decimal('3'), 5)).__name__)
            results.append(str(pow(Decimal('2'), 3, 5)))
            results.append(str(pow(2, Decimal('3'), 5)))
            results.append(type(pow(2, Decimal('3'), 5)).__name__)
            results.append(str(pow(Decimal('2'), Decimal('3'), Decimal('5'))))
            results.append(str(pow(Decimal('2'), Decimal('0'), 5)))
            results.append(str(pow(Decimal('2'), Decimal('3'), 1)))
            results.append(str(pow(Decimal('2'), Decimal('3'), -5)))
            results.append(str(pow(Decimal('-2'), Decimal('3'), Decimal('-5'))))
            results.append(str(pow(Decimal('-2'), Decimal('3'), 5)))
            results.append(str(pow(Decimal('2'), True, 5)))
            results.append(str(pow(Decimal('2'), Decimal('100'), 1000)))
            results.append(str(pow(Decimal('2.0'), Decimal('3'), 5)))
            try:
                pow(Decimal('2'), Decimal('-1'), 5)
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
                results.append(str(e.args))
            try:
                pow(Decimal('2'), Decimal('3'), 0)
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                pow(Decimal('2.5'), Decimal('3'), 5)
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                pow(Decimal('2'), Decimal('0.5'), 5)
            except decimal.InvalidOperation as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                pow(Decimal('2'), 2.0, 5)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                pow(Decimal('2'), 'x', 5)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "3",
            "Decimal('3')",
            "Decimal",
            "3",
            "3",
            "Decimal",
            "3",
            "1",
            "0",
            "3",
            "-3",
            "-3",
            "2",
            "376",
            "3",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "([<class 'decimal.InvalidOperation'>],)",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "TypeError",
            "pow() 3rd argument not allowed unless all arguments are integers",
            "TypeError",
            "unsupported operand type(s) for ** or pow(): 'decimal.Decimal', 'str', 'int'",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalZeroSumDifferenceSignsMatchCpython()
    {
        // Zero sums and differences take their sign from the operands like
        // CPython (opposite-signed zeros add to +0, only -0 + -0 and
        // -0 - +0 stay negative), at any exponent, in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from decimal import Decimal
            results = []
            results.append(str(Decimal('-0') + Decimal('0')))
            results.append(str(Decimal('0') + Decimal('-0')))
            results.append(str(Decimal('-0') + Decimal('-0')))
            results.append(str(Decimal('-0') - Decimal('0')))
            results.append(str(Decimal('-0') - Decimal('-0')))
            results.append(str(Decimal('-1') + Decimal('1')))
            results.append(str(Decimal('-1.5') - Decimal('-1.5')))
            results.append(str(Decimal('-0.00') + Decimal('0.00')))
            results.append(repr(Decimal('-1') + Decimal('1')))
            results.append(str(Decimal('-0') * Decimal('-0')))
            def add_assign():
                q = Decimal('-1')
                q += Decimal('1')
                return q
            results.append(str(add_assign()))
            def sub_assign():
                r = Decimal('-0')
                r -= Decimal('-0')
                return r
            results.append(str(sub_assign()))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "0",
            "0",
            "-0",
            "-0",
            "0",
            "0",
            "0.0",
            "0.00",
            "Decimal('0')",
            "0",
            "0",
            "0",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public void DecimalModule_ArithmeticResultsResolveDecimal()
    {
        // Decimal arithmetic over decimals and integers resolves decimal
        // statically (not float), so member chains compile and unknown
        // members name decimal.Decimal.
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from decimal import Decimal
(Decimal('1') + Decimal('2')).as_tuple()
(Decimal('1') - 2).as_tuple()
(2 * Decimal('1')).as_tuple()
d = Decimal('1') / Decimal('2')
d.as_tuple()
e = Decimal('4') // Decimal('2')
e.as_tuple()
f = Decimal('5') % Decimal('2')
f.as_tuple()
g = Decimal('2') ** 2
g.as_tuple()
h = -Decimal('1')
h.as_tuple()
j = +Decimal('1')
j.as_tuple()
k = 2 ** Decimal('3')
k.as_tuple()
""");

        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Code + ":" + d.Message)));

        var invalid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from decimal import Decimal
(Decimal('1') + Decimal('2')).bogus()
""");

        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3113" && d.Message.Contains("decimal.Decimal", StringComparison.Ordinal) && d.Message.Contains("bogus", StringComparison.Ordinal));
    }

    [Fact]
    public void DecimalModule_FloatMixesResolveUnknown()
    {
        // Decimal-float mixes fail at runtime instead of producing a float,
        // so they resolve unknown statically: member chains compile
        // instead of misreporting float members.
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Compile(
            """
from decimal import Decimal
(Decimal('1') + 2.0).as_tuple()
(Decimal('1') + 2.0).bogus()
(2.0 + Decimal('1')).as_tuple()
x = Decimal('1') * 2.0
x.as_tuple()
""");

        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Code + ":" + d.Message)));
    }

    [Fact]
    public async Task DecimalFusedMultiplyAddMatchesCpython()
    {
        // Decimal.fma computes the BCL multiply-add like CPython wherever
        // no double-rounding occurs (always Decimal), with house validation
        // for arity and operand kinds, in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from decimal import Decimal
            results = []
            results.append(str(Decimal('2').fma(3, 4)))
            results.append(repr(Decimal('2').fma(3, 4)))
            results.append(type(Decimal('2').fma(3, 4)).__name__)
            results.append(str(Decimal('2.5').fma(Decimal('4'), Decimal('0.5'))))
            results.append(str(Decimal('-2').fma(3, -7)))
            results.append(str(Decimal('0').fma(Decimal('0'), Decimal('0'))))
            results.append(str(Decimal('-0').fma(Decimal('-0'), Decimal('-0'))))
            results.append(str(Decimal('1.5').fma(Decimal('1.5'), Decimal('0.25'))))
            results.append(str(Decimal('2').fma(True, 1)))
            results.append(str(Decimal('2').fma(3, 4).as_tuple()))
            def fma_s(s):
                return Decimal('2').fma(s, 4)
            try:
                fma_s('x')
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            def fma_1(d, a):
                return d.fma(a)
            try:
                fma_1(Decimal('2'), 3)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            def fma_4(d, a, b, c, e):
                return d.fma(a, b, c, e)
            try:
                fma_4(Decimal('2'), 1, 2, 3, 4)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "10",
            "Decimal('10')",
            "Decimal",
            "10.5",
            "-13",
            "0",
            "0",
            "2.50",
            "3",
            "DecimalTuple(sign=0, digits=(1, 0), exponent=0)",
            "TypeError",
            "Decimal.fma(other, third[, context]) expects two Decimal-compatible arguments.",
            "TypeError",
            "Method 'Decimal.fma' is missing argument 'third'.",
            "TypeError",
            "Method 'Decimal.fma' received too many positional arguments.",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalExactMissingMethodsMatchCpython()
    {
        // The exact missing Decimal methods (logb, compare_signal, radix,
        // canonical, conjugate, as_integer_ratio and the always-settled
        // predicates) match CPython like the runtime, with house validation
        // for arity and operand kinds, in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            import decimal
            from decimal import Decimal
            results = []
            results.append(str(Decimal('120').logb()))
            results.append(repr(Decimal('120').logb()))
            results.append(type(Decimal('120').logb()).__name__)
            results.append(str(Decimal('0.007').logb()))
            results.append(str(Decimal('-5').logb()))
            try:
                Decimal('0').logb()
            except decimal.DivisionByZero as e:
                results.append(type(e).__name__)
                results.append(str(e))
            results.append(str(Decimal('1').compare_signal(Decimal('2'))))
            results.append(str(Decimal('1.0').compare_signal(1)))
            results.append(str(Decimal('1').radix()))
            results.append(repr(Decimal('1').radix()))
            results.append(str(Decimal('1.50').canonical()))
            results.append(str(Decimal('-2.5').conjugate()))
            results.append(str(Decimal('0.5').as_integer_ratio()))
            results.append(str(Decimal('-2.5').as_integer_ratio()))
            results.append(str(Decimal('0.00').as_integer_ratio()))
            results.append(str(Decimal('2.50').as_integer_ratio()))
            results.append(str(Decimal('1').is_qnan()))
            results.append(str(Decimal('1').is_snan()))
            results.append(str(Decimal('1').is_canonical()))
            results.append(str(Decimal('120').logb().as_tuple()))
            def cs_s(s):
                return Decimal('1').compare_signal(s)
            try:
                cs_s('x')
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            def canon_1(d, x):
                return d.canonical(x)
            try:
                canon_1(Decimal('1'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            def air_1(d, x):
                return d.as_integer_ratio(x)
            try:
                air_1(Decimal('1'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "2",
            "Decimal('2')",
            "Decimal",
            "-3",
            "0",
            "DivisionByZero",
            "decimal division by zero",
            "-1",
            "0",
            "10",
            "Decimal('10')",
            "1.50",
            "-2.5",
            "(1, 2)",
            "(-5, 2)",
            "(0, 1)",
            "(5, 2)",
            "False",
            "False",
            "True",
            "DecimalTuple(sign=0, digits=(2,), exponent=0)",
            "TypeError",
            "Decimal.compare_signal(other[, context]) expects one Decimal-compatible argument.",
            "TypeError",
            "Method 'Decimal.canonical' received too many positional arguments.",
            "TypeError",
            "Method 'Decimal.as_integer_ratio' received too many positional arguments.",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    [Fact]
    public async Task DecimalMethodContextsValidateUniformly()
    {
        // Optional decimal-method context arguments accept a Context or
        // None like CPython and fail uniformly otherwise (copy_abs and
        // copy_negate take no context at all), in both modes.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from decimal import Decimal, Context
            results = []
            results.append(str(Decimal('4').sqrt(None)))
            results.append(str(Decimal('4').sqrt(Context())))
            try:
                Decimal('4').sqrt(1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('2').ln(1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('2.50').normalize(1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('10').logb(1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('1').exp(1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            def copy_abs_1(d, x):
                return d.copy_abs(x)
            try:
                copy_abs_1(Decimal('-2'), None)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                copy_abs_1(Decimal('-2'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            def copy_negate_1(d, x):
                return d.copy_negate(x)
            try:
                copy_negate_1(Decimal('-2'), None)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                copy_negate_1(Decimal('-2'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('1').compare(Decimal('2'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('1').compare_signal(Decimal('2'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('7').remainder_near(Decimal('2'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('1').min(Decimal('2'), 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('2').scaleb(3, 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('2').fma(3, 4, 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            try:
                Decimal('1.5').to_integral_value('ROUND_DOWN', 1)
            except TypeError as e:
                results.append(type(e).__name__)
                results.append(str(e))
            results.append(str(Decimal('-2').copy_abs()))
            results.append(str(Decimal('-2').copy_negate()))
            return results
            """);
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "2",
            "2",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal.copy_abs() expects no arguments.",
            "TypeError",
            "Decimal.copy_abs() expects no arguments.",
            "TypeError",
            "Decimal.copy_negate() expects no arguments.",
            "TypeError",
            "Decimal.copy_negate() expects no arguments.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "TypeError",
            "Decimal method context argument expects a Context or None.",
            "2",
            "2",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
    [Fact]
    public async Task DecimalComparisonDundersAdvanceLikeCpython()
    {
        // Decimal slots compute exactly across Decimal/int/float/bool through the shared exact core (including float-nan InvalidOperation signaling) and decline everything else with NotImplemented, exactly like CPython.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
from decimal import Decimal
def call2(f, a, b):
    return f(a, b)
results = []
results.append(str(Decimal("1.1").__eq__(1.1)))
results.append(str(Decimal("1.0").__eq__(1.0)))
results.append(str(Decimal("1.0").__eq__(1)))
results.append(str(Decimal("1").__eq__("1")))
results.append(str(Decimal("1.5").__lt__(2)))
results.append(str(Decimal("1.5").__lt__(2.0)))
results.append(str(Decimal("1.5").__lt__("2")))
results.append(str(Decimal("1").__eq__(True)))
results.append(str(Decimal("2").__gt__(1)))
results.append(str(Decimal("1").__ne__([1])))
results.append(str(Decimal("1").__ge__(None)))
results.append(str(Decimal("1.0").__eq__(Decimal("1"))))
results.append(str(Decimal("1").__eq__(float("nan"))))
try:
    Decimal("1").__lt__(float("nan"))
except Exception as e:
    results.append(type(e).__name__)
    results.append(str(e))
for (f, a, b) in [(Decimal("1").__eq__, 1, 2), (Decimal("1").__ne__, 1, 2), (Decimal("1").__lt__, 1, 2), (Decimal("1").__le__, 1, 2), (Decimal("1").__gt__, 1, 2), (Decimal("1").__ge__, 1, 2)]:
    try:
        call2(f, a, b)
    except TypeError as e:
        results.append(type(e).__name__)
        results.append(str(e))
results.append(str(hasattr(Decimal("1"), "__eq__")))
results.append(str(hasattr(Decimal("1"), "__lt__")))
results.append(str(hasattr(Decimal("1"), "__rlt__")))
results.append(str(hasattr(Decimal("1"), "__req__")))
return results
""");
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "False",
            "True",
            "True",
            "NotImplemented",
            "True",
            "True",
            "NotImplemented",
            "True",
            "True",
            "NotImplemented",
            "NotImplemented",
            "True",
            "False",
            "InvalidOperation",
            "[<class 'decimal.InvalidOperation'>]",
            "TypeError",
            "Method 'Decimal.__eq__' received too many positional arguments.",
            "TypeError",
            "Method 'Decimal.__ne__' received too many positional arguments.",
            "TypeError",
            "Method 'Decimal.__lt__' received too many positional arguments.",
            "TypeError",
            "Method 'Decimal.__le__' received too many positional arguments.",
            "TypeError",
            "Method 'Decimal.__gt__' received too many positional arguments.",
            "TypeError",
            "Method 'Decimal.__ge__' received too many positional arguments.",
            "True",
            "True",
            "False",
            "False",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
    [Fact]
    public async Task DecimalConversionDundersAdvanceLikeCpython()
    {
        // Decimal conversion dunders delegate to the same cores as the
        // int/float/round builtins (exact semantics, int-only ndigits with
        // the slot message), exactly like CPython; there is no __index__.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
from decimal import Decimal
def call1(f, a):
    return f(a)
def call2(f, a, b):
    return f(a, b)
results = []
results.append(str(Decimal("1.9").__int__()))
results.append(str(Decimal("-1.9").__int__()))
results.append(str(Decimal("1.1").__float__()))
results.append(str(Decimal("1.9").__trunc__()))
results.append(str(Decimal("1.1").__floor__()))
results.append(str(Decimal("1.9").__ceil__()))
results.append(str(Decimal("2.5").__round__()))
results.append(str(Decimal("1.55").__round__(1)))
results.append(str(Decimal("1E+5").__int__()))
results.append(str(Decimal("1E+5").__float__()))
results.append(str(Decimal("1E+5").__floor__()))
results.append(str(Decimal("0").__int__()))
results.append(str(Decimal("-0.0").__int__()))
results.append(str(Decimal("1").__eq__(1)))
results.append(str(Decimal("1").__int__() == int(Decimal("1"))))
results.append(str(Decimal("1.5").__float__() == float(Decimal("1.5"))))
results.append(str(Decimal("2.5").__round__() == round(Decimal("2.5"))))
try:
    Decimal("1").__int__("x")
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    Decimal("1").__round__(None)
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    Decimal("1").__round__("a")
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    Decimal("1").__round__(1, 2)
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
results.append(str(hasattr(Decimal("1"), "__int__")))
results.append(str(hasattr(Decimal("1"), "__float__")))
results.append(str(hasattr(Decimal("1"), "__trunc__")))
results.append(str(hasattr(Decimal("1"), "__floor__")))
results.append(str(hasattr(Decimal("1"), "__ceil__")))
results.append(str(hasattr(Decimal("1"), "__round__")))
results.append(str(hasattr(Decimal("1"), "__index__")))
results.append(str(hasattr(Decimal("1"), "__rindex__")))
results.append(str((5.0).__round__(None)))
results.append(str((5.0).__round__(True)))
results.append(str((5).__round__(True)))
results.append(str(Decimal("1.55").__round__(True)))
try:
    Decimal("1.55").__round__(2.0)
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    (5).__round__(None)
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    (5).__round__("a")
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    (5.0).__round__("a")
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
for f in [Decimal("1").__int__, Decimal("1").__float__, Decimal("1").__trunc__, Decimal("1").__floor__, Decimal("1").__ceil__]:
    try:
        call1(f, 1)
    except TypeError as e:
        results.append(type(e).__name__)
        results.append(str(e))
try:
    call2(Decimal("1").__round__, 1, 2)
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
return results
""");
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "1",
            "-1",
            "1.1",
            "1",
            "1",
            "2",
            "2",
            "1.6",
            "100000",
            "100000.0",
            "100000",
            "0",
            "0",
            "True",
            "True",
            "True",
            "True",
            "TypeError",
            "Decimal.__int__() expects no arguments.",
            "TypeError",
            "optional arg must be an integer",
            "TypeError",
            "optional arg must be an integer",
            "TypeError",
            "Decimal.__round__([ndigits]) expects zero or one argument.",
            "True",
            "True",
            "True",
            "True",
            "True",
            "True",
            "False",
            "False",
            "5",
            "5.0",
            "5",
            "1.6",
            "TypeError",
            "optional arg must be an integer",
            "TypeError",
            "'NoneType' object cannot be interpreted as an integer",
            "TypeError",
            "'str' object cannot be interpreted as an integer",
            "TypeError",
            "'str' object cannot be interpreted as an integer",
            "TypeError",
            "Decimal.__int__() expects no arguments.",
            "TypeError",
            "Decimal.__float__() expects no arguments.",
            "TypeError",
            "Decimal.__trunc__() expects no arguments.",
            "TypeError",
            "Decimal.__floor__() expects no arguments.",
            "TypeError",
            "Decimal.__ceil__() expects no arguments.",
            "TypeError",
            "Decimal.__round__([ndigits]) expects zero or one argument.",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
}
