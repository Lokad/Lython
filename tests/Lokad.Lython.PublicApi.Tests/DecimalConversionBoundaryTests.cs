using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class DecimalConversionBoundaryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConstructorHasDecimalTypeIdentityAndSignalsMalformedText(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import decimal as d
            from decimal import Decimal as D
            value = D(' 1.25 ')
            assert type(value) is D is d.Decimal
            assert isinstance(value, D)
            assert isinstance(value, (str, D))
            assert not isinstance('1.25', D)

            def ordinary(): pass
            try: isinstance(value, ordinary)
            except TypeError: print('not a type')

            current = d.getcontext()
            explicit = d.Context(prec=2)
            assert str(D('1.250', context=explicit)) == '1.250'
            try: D('bad')
            except d.InvalidOperation as error:
                assert error.args[0][0].__name__ == 'ConversionSyntax'
                print('invalid')
            assert current.flags[d.InvalidOperation] and not explicit.flags[d.InvalidOperation]
            try: D('bad', context=explicit)
            except d.InvalidOperation: print('explicit invalid')
            assert explicit.flags[d.InvalidOperation]
            try: D(object())
            except TypeError: print('not a number')
            explicit.clear_flags()
            explicit.traps[d.InvalidOperation] = False
            try: D('bad', context=explicit)
            except NotImplementedError: print('nonfinite result')
            assert explicit.flags[d.InvalidOperation]
            """);
        var host = new MockLythonHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, $"{result.Failure?.ExceptionType}: {result.Failure?.Message} at {result.Failure?.Span}. {string.Join(" | ", result.Diagnostics)}");
        Assert.Equal("not a type\ninvalid\nexplicit invalid\nnot a number\nnonfinite result\n", result.StandardOutput);
    }

    [Theory]
    [InlineData("c.create_decimal('1E-29')")]
    [InlineData("c.create_decimal('1.234567890123456789012345678901')")]
    [InlineData("c.create_decimal_from_float(0.0001)")]
    public async Task UnrepresentableConversionFailsInsteadOfRoundingTwice(string expression)
    {
        using var script = new LythonEngine().Compile($$"""
            import decimal as d
            c=d.Context(prec=28)
            original=d.Decimal('1.25')
            value=original
            try:
                value={{expression}}
            except d.InvalidOperation:
                pass
            else:
                raise AssertionError('unrepresentable Decimal conversion accepted')
            assert value is original and str(original)=='1.25'
            assert str(c.create_decimal('0.125'))=='0.125'
            """);
        await Verify(script);
    }

    [Fact]
    public async Task QuietInvalidConversionReportsItsUnsupportedNonfiniteResult()
    {
        using var script = new LythonEngine().Compile("""
            import decimal as d
            c=d.Context()
            c.traps[d.InvalidOperation]=False
            try:
                c.create_decimal('broken')
            except NotImplementedError:
                pass
            else:
                raise AssertionError('untrapped invalid conversion accepted')
            assert c.flags[d.InvalidOperation] is True
            """);
        await Verify(script);
    }

    private static async Task Verify(LythonCompiledScript script)
    {
        Assert.True(script.IsValid, string.Join("; ", script.Diagnostics.Select(d => d.Message)));
        var budget = new LythonMemoryBudget(2 * 1024 * 1024);
        foreach (var asynchronous in new[] { false, true })
        {
            using (var result = asynchronous ? await script.RunAsync(new MockLythonHost(), new LythonRunOptions { MemoryBudget = budget })
                       : script.Run(new MockLythonHost(), new LythonRunOptions { MemoryBudget = budget }))
                Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(0, budget.ReservedBytes);
        }
    }
}
