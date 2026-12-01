using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class MathModuleFunctionTests
{
    [Fact]
    public void MathModule_DispatchesRoundingAndIndexProtocols()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import math

class Rounded:
    def __ceil__(self): return 7
    def __floor__(self): return 6
    def __trunc__(self): return 5

class Indexed:
    def __index__(self): return 5

rounded = Rounded()
indexed = Indexed()
print(math.ceil(rounded), math.floor(rounded), math.trunc(rounded))
print(math.factorial(indexed), math.isqrt(indexed))
print(math.comb(indexed, 2), math.perm(indexed, 2))
print(math.gcd(indexed, 10), math.lcm(indexed, 10))
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("7 6 5\n120 2\n10 20\n5 10\n", result.StandardOutput);
    }

    [Fact]
    public void SensitiveMathFunctionsPreserveSmallInputsAndSpecialValues()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import math
return str(math.expm1(1e-16) != 0.0) + "|" + str(math.log1p(1e-16) != 0.0) + "|" + str(math.erf(0.0) == 0.0) + "|" + str(math.erfc(0.0) == 1.0) + "|" + str(math.erf(math.inf) == 1.0) + "|" + str(math.erfc(-math.inf) == 2.0)
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("True|True|True|True|True|True", result.ReturnValue);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CopySignPreservesPayloadAndCopiesTheExactSignBit(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("import math\nreturn math.copysign(x, y)");
        (ulong X, ulong Y, ulong Expected)[] cases =
        [
            (0x7ff8000000000042, 0x8000000000000000, 0xfff8000000000042),
            (0xfff8000000000043, 0x3ff0000000000000, 0x7ff8000000000043),
            (0x4008000000000000, 0xfff8000000000043, 0xc008000000000000),
            (0x0000000000000000, 0x8000000000000000, 0x8000000000000000),
        ];
        foreach (var (x, y, expected) in cases)
        {
            var options = new LythonRunOptions
            {
                Globals = new Dictionary<string, object?>
                {
                    ["x"] = BitConverter.UInt64BitsToDouble(x),
                    ["y"] = BitConverter.UInt64BitsToDouble(y),
                },
            };
            using var result = asynchronous ? await script.RunAsync(new MockLythonHost(), options)
                : script.Run(new MockLythonHost(), options);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(expected, BitConverter.DoubleToUInt64Bits(Assert.IsType<double>(result.ReturnValue)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DistancePreservesScalingAndSpecialValuesAcrossBufferGrowth(bool asynchronous)
    {
        using var script = new LythonEngine().Compile(
            """
import math
print(math.dist((i for i in [-3, 0, 0, 0, 0]), (i for i in [0, 0, 0, 0, 4])))
print(math.dist([], []))
print(math.dist([math.inf, math.nan], [0, 0]))
print(math.dist([math.nan, -math.inf], [0, 0]))
print(math.isnan(math.dist([math.nan], [0])))
print(math.dist([1e-300, -1e-300], [0, 0]) > 1e-300)
try:
    math.dist([math.inf, "bad"], [0, 0])
except TypeError:
    print("checked later coordinate")
""");
        var host = new MockLythonHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("5.0\n0.0\ninf\ninf\nTrue\nTrue\nchecked later coordinate\n", result.StandardOutput);
    }

    [Fact]
    public void GreatestCommonDivisorStillCoercesArgumentsAfterReachingOne()
    {
        using var result = new LythonEngine().Run(
            """
import math
class Indexed:
    def __index__(self):
        print("coerced")
        return -10

print(math.gcd(-30, -18))
print(math.gcd(-1, Indexed()))
try:
    math.gcd(1, "bad")
except TypeError:
    print("checked later operand")
""",
            new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("6\ncoerced\n1\nchecked later operand\n", result.StandardOutput);
    }

    [Theory]
    [InlineData("math.sqrt(9)", "3.0")]
    [InlineData("math.exp(1)", "2.718281828459045")]
    [InlineData("math.exp(math.inf)", "inf")]
    [InlineData("math.log(8, 2)", "3.0")]
    [InlineData("math.log10(1000)", "3.0")]
    [InlineData("math.log2(8)", "3.0")]
    [InlineData("math.sin(0)", "0.0")]
    [InlineData("math.cos(0)", "1.0")]
    [InlineData("math.tan(0)", "0.0")]
    [InlineData("math.asin(1)", "1.5707963267948966")]
    [InlineData("math.acos(1)", "0.0")]
    [InlineData("math.atan(1)", "0.7853981633974483")]
    [InlineData("math.atan2(1, 1)", "0.7853981633974483")]
    [InlineData("math.sinh(0)", "0.0")]
    [InlineData("math.cosh(0)", "1.0")]
    [InlineData("math.tanh(0)", "0.0")]
    [InlineData("math.floor(1.9)", "1")]
    [InlineData("math.ceil(1.1)", "2")]
    [InlineData("math.fabs(-1.5)", "1.5")]
    [InlineData("math.trunc(1.9)", "1")]
    [InlineData("math.degrees(math.pi)", "180.0")]
    [InlineData("math.radians(180)", "3.141592653589793")]
    [InlineData("math.isfinite(math.inf)", "False")]
    [InlineData("math.isinf(math.inf)", "True")]
    [InlineData("math.isnan(math.nan)", "True")]
    [InlineData("math.pow(2, 3)", "8.0")]
    [InlineData("math.pow(math.inf, 2)", "inf")]
    [InlineData("math.hypot(3, 4)", "5.0")]
    [InlineData("math.hypot(2, 3, 6)", "7.0")]
    [InlineData("math.hypot()", "0.0")]
    [InlineData("math.hypot(math.inf, math.nan)", "inf")]
    [InlineData("math.hypot(math.nan, -math.inf)", "inf")]
    [InlineData("math.fmod(7, 4)", "3.0")]
    [InlineData("math.isnan(math.fmod(math.nan, 0.0))", "True")]
    [InlineData("math.isnan(math.fmod(math.inf, math.nan))", "True")]
    [InlineData("math.copysign(2, -1)", "-2.0")]
    [InlineData("math.isclose(1, 1.0000000001)", "True")]
    [InlineData("math.prod([2, 3], start = 4)", "24")]
    [InlineData("math.fsum([0.1, 0.2, 0.3])", "0.6")]
    [InlineData("math.fsum([1e100, 1.0, -1e100])", "1.0")]
    [InlineData("math.isnan(math.fsum([math.nan]))", "True")]
    [InlineData("math.factorial(6)", "720")]
    [InlineData("math.factorial(True)", "1")]
    [InlineData("math.gcd(48, 18, -30)", "6")]
    [InlineData("math.gcd()", "0")]
    [InlineData("math.lcm(4, 6, 10)", "60")]
    [InlineData("math.lcm()", "1")]
    [InlineData("math.lcm(False, 3)", "0")]
    [InlineData("math.comb(5, 2)", "10")]
    [InlineData("math.comb(3, 5)", "0")]
    [InlineData("math.perm(5, 2)", "20")]
    [InlineData("math.perm(5)", "120")]
    [InlineData("math.perm(3, 5)", "0")]
    [InlineData("math.isqrt(10)", "3")]
    [InlineData("math.isqrt(10 ** 40)", "100000000000000000000")]
    [InlineData("math.dist([0, 0], [3, 4])", "5.0")]
    [InlineData("math.frexp(8)", "(0.5, 4)")]
    [InlineData("math.frexp(math.inf)", "(inf, 0)")]
    [InlineData("math.frexp(-0.0)", "(-0.0, 0)")]
    [InlineData("math.frexp(5e-324)", "(0.5, -1073)")]
    [InlineData("math.frexp(-5e-324)", "(-0.5, -1073)")]
    [InlineData("math.frexp(1.7976931348623157e308)", "(0.9999999999999999, 1024)")]
    [InlineData("math.ldexp(0.5, 4)", "8.0")]
    [InlineData("math.modf(-1.25)", "(-0.25, -1.0)")]
    [InlineData("math.remainder(7, 4)", "-1.0")]
    [InlineData("math.isnan(math.remainder(math.nan, 0.0))", "True")]
    [InlineData("math.isnan(math.remainder(math.inf, math.nan))", "True")]
    [InlineData("math.nextafter(1, 2) > 1", "True")]
    [InlineData("math.nextafter(1, 2, steps = 0) == 1", "True")]
    [InlineData("math.nextafter(1, 2, steps = 2) > math.nextafter(1, 2)", "True")]
    [InlineData("math.nextafter(0, -1) < 0", "True")]
    [InlineData("math.ulp(1) > 0 and math.ulp(1) < 0.000000000000001", "True")]
    [InlineData("math.ulp(math.inf)", "inf")]
    [InlineData("math.exp2(3)", "8.0")]
    [InlineData("math.expm1(1) > 1.718 and math.expm1(1) < 1.719", "True")]
    [InlineData("math.log1p(math.e - 1) > 0.999 and math.log1p(math.e - 1) < 1.001", "True")]
    [InlineData("math.cbrt(-8)", "-2.0")]
    [InlineData("math.erf(1) > 0.842 and math.erf(1) < 0.843", "True")]
    [InlineData("math.erfc(1) > 0.157 and math.erfc(1) < 0.158", "True")]
    [InlineData("math.gamma(5) > 23.999 and math.gamma(5) < 24.001", "True")]
    [InlineData("math.lgamma(5) > 3.17 and math.lgamma(5) < 3.18", "True")]
    [InlineData("math.fma(2, 3, 4)", "10.0")]
    [InlineData("math.sumprod([1, 2, 3], [4, 5, 6])", "32")]
    [InlineData("math.sumprod([1.0, 2.0], [3, 4])", "11.0")]
    public void MathModule_Functions_HaveDirectCoverage(string expression, string expected)
    {
        Assert.Equal(expected, EvaluateToString(expression));
    }

    [Theory]
    [InlineData("math.pi > 3 and math.pi < 4", "True")]
    [InlineData("math.e > 2 and math.e < 3", "True")]
    [InlineData("math.tau > 6 and math.tau < 7", "True")]
    [InlineData("math.isinf(math.inf)", "True")]
    [InlineData("math.isnan(math.nan)", "True")]
    public void MathModule_Constants_HaveDirectCoverage(string expression, string expected)
    {
        Assert.Equal(expected, EvaluateToString(expression));
    }

    [Theory]
    [InlineData("math.factorial(-1)", "ValueError", "factorial() not defined for negative values")]
    [InlineData("math.factorial(3.0)", "compile", "expects an integer argument")]
    [InlineData("math.comb(5, -1)", "ValueError", "k must be a non-negative integer")]
    [InlineData("math.isqrt(-1)", "ValueError", "isqrt() argument must be nonnegative")]
    [InlineData("math.comb(-1, 2)", "ValueError", "n must be a non-negative integer")]
    [InlineData("math.perm(-1, 2)", "ValueError", "n must be a non-negative integer")]
    [InlineData("math.perm(2, -1)", "ValueError", "k must be a non-negative integer")]
    [InlineData("math.perm(-1)", "ValueError", "n must be a non-negative integer")]
    [InlineData("import math\ngetattr(math, 'factorial')('x')\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'comb')(1, 'x')\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'isqrt')(1.5)\n", "TypeError", "'float' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'gcd')(1, 'x')\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'perm')('x', 1)\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'lcm')(1, 'x')\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'ldexp')(1.0, 'x')\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("import math\ngetattr(math, 'nextafter')(1.0, 2.0, steps='x')\n", "TypeError", "'str' object cannot be interpreted as an integer")]
    [InlineData("math.dist([1, 2], [1])", "ValueError", "same number of dimensions")]
    [InlineData("math.remainder(1, 0)", "ValueError", "math domain error")]
    [InlineData("math.log1p(-1)", "ValueError", "math domain error")]
    [InlineData("math.gamma(0)", "ValueError", "math domain error")]
    [InlineData("getattr(math, 'hypot')(math.inf, 'bad')", "TypeError", "must be real number, not str")]
    [InlineData("math.hypot(math.inf, 10 ** 400)", "OverflowError", "int too large to convert to float")]
    [InlineData("math.fmod(math.inf, 1)", "ValueError", "math domain error")]
    [InlineData("math.exp(1000)", "OverflowError", "math range error")]
    [InlineData("math.pow(1e308, 2)", "OverflowError", "math range error")]
    [InlineData("math.fma(math.inf, 0, 1)", "ValueError", "invalid operation in fma")]
    [InlineData("math.sumprod([1, 2], [3])", "ValueError", "same length")]
    [InlineData("math.prod([1], 2)", "compile", "start=1")]
    [InlineData("math.nextafter(1, 2, -1)", "compile", "steps")]
    [InlineData("math.nextafter(1, 2, steps = -1)", "ValueError", "non-negative")]
    [InlineData("math.floor(math.nan)", "ValueError", "NaN")]
    [InlineData("math.floor('a')", "compile", "expects a real number")]
    [InlineData("math.floor(math.inf)", "OverflowError", "infinity")]
    [InlineData("math.ceil(math.nan)", "ValueError", "NaN")]
    [InlineData("math.trunc(-math.inf)", "OverflowError", "infinity")]
    [InlineData("math.fsum([math.inf, -math.inf])", "ValueError", "-inf + inf")]
    [InlineData("math.fsum([1e308, 1e308])", "OverflowError", "intermediate overflow")]
    public void MathModule_Failures_ArePythonShaped(string expression, string exceptionType, string messageFragment)
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            $$"""
import math
{{expression}}
""",
            new MockLythonHost());

        Assert.False(result.Success);
        if (exceptionType == "compile")
        {
            Assert.Null(result.Failure);
            Assert.Contains(result.Diagnostics, d => d.Message.Contains(messageFragment, StringComparison.Ordinal));
        }
        else
        {
            Assert.NotNull(result.Failure);
            Assert.Equal(exceptionType, result.Failure?.ExceptionType);
            Assert.Contains(messageFragment, result.Failure?.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MathModule_StaticContracts_CoverNewCallShapes()
    {
        var valid = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import math
m, e = math.frexp(8)
frac, whole = math.modf(1.25)
total = math.prod([2, 3], start = 4)
distance = math.dist([0, 0], [3, 4])
step = math.nextafter(1, 2, steps = 2)
return str((m, e, frac, whole, total, distance, step > 1))
""",
            new MockLythonHost());

        Assert.True(valid.Success, valid.Failure?.Message);
        Assert.Equal("(0.5, 4, 0.25, 1.0, 24, 5.0, True)", Assert.IsType<string>(valid.ReturnValue));

        var invalid = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import math
math.factorial()
math.factorial(3.0)
math.prod([1], 2)
math.nextafter(1, 2, 3)
math.ldexp(1, 2.5)
math.fma(1, 2)
math.sumprod([1])
""",
            new MockLythonHost());

        Assert.False(invalid.Success);
        Assert.Null(invalid.Failure);
        Assert.True(invalid.Diagnostics.Count(d => d.Code is "LA3151" or "LA3158") >= 7);
    }

    [Fact]
    public async Task MathFloorLikeAcceptsDecimalsLikeCpython()
    {
        // math.floor/ceil/trunc accept Decimals exactly like CPython,
        // delegating to the Decimal __floor__/__ceil__/__trunc__ cores;
        // other math functions still reject Decimals statically.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
import math
from decimal import Decimal
def call_floor(x):
    return math.floor(x)
def call_ceil(x):
    return math.ceil(x)
def call_trunc(x):
    return math.trunc(x)
results = []
results.append(str(math.floor(Decimal("1.5"))))
results.append(str(math.floor(Decimal("-1.5"))))
results.append(str(math.ceil(Decimal("1.5"))))
results.append(str(math.ceil(Decimal("-1.5"))))
results.append(str(math.trunc(Decimal("1.9"))))
results.append(str(math.trunc(Decimal("-1.9"))))
results.append(str(math.floor(Decimal("2.0"))))
results.append(str(math.floor(Decimal("1E+5"))))
results.append(str(math.ceil(Decimal("0.1"))))
results.append(str(math.floor(Decimal("-0.5"))))
results.append(str(call_floor(Decimal("1.5"))))
results.append(str(call_ceil(Decimal("-1.5"))))
results.append(str(call_trunc(Decimal("1.9"))))
results.append(str(type(math.floor(Decimal("1.5"))).__name__))
results.append(str(math.floor(Decimal("1.5")) == Decimal("1.5").__floor__()))
results.append(str(math.ceil(Decimal("1.5")) == Decimal("1.5").__ceil__()))
results.append(str(math.trunc(Decimal("1.5")) == Decimal("1.5").__trunc__()))
results.append(str(math.floor(3.7)))
results.append(str(math.ceil(2)))
results.append(str(math.trunc(-2.9)))
return results
""");
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "1",
            "-2",
            "2",
            "-1",
            "1",
            "-1",
            "2",
            "100000",
            "1",
            "-1",
            "1",
            "-1",
            "1",
            "int",
            "True",
            "True",
            "True",
            "3",
            "2",
            "-2",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }

    private static string EvaluateToString(string expression)
    {
        var source = $$"""
import math
return str({{expression}})
""";

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, new MockLythonHost());

        var diagnostics = string.Join(" | ", result.Diagnostics.Select(d => $"{d.Code}:{d.Message}"));
        Assert.True(result.Success, result.Failure?.Message ?? diagnostics);
        return Assert.IsType<string>(result.ReturnValue);
    }
}
