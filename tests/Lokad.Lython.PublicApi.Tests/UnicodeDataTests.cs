using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class UnicodeDataTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Python313CharacterAndNormalizationContracts(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import unicodedata as u
            from unicodedata import normalize
            assert u.unidata_version == '15.1.0'
            assert normalize('NFC', 'e\u0301') == 'é'
            assert not u.is_normalized('NFC', 'e\u0301')
            assert normalize('NFKC', 'ﬁ') == 'fi'
            assert normalize('NFD', '각') == '\u1100\u1161\u11a8'
            assert normalize('NFKD', 'Å\0ﬁ') == 'A\u030a\0fi'
            assert normalize('NFD', 'x' + '\u0315\u0301\u0302' * 2000) == 'x' + '\u0301\u0302' * 2000 + '\u0315' * 2000
            barriers = '\ufffe\U0001ccd6\0'
            for form in ('NFC', 'NFD', 'NFKC', 'NFKD'):
                assert normalize(form, barriers) == barriers and u.is_normalized(form, barriers)
            assert normalize('NFC', 'e' + barriers + '\u0301') == 'e' + barriers + '\u0301'
            assert u.category('🍎') == 'So' and u.category('\U0001171e') == 'Mn'
            assert u.category('\U0001ccd6') == 'Cn'
            assert u.combining('\u0301') == 230 and u.combining('\ufe0f') == 0
            assert u.decimal('²', None) is None and u.digit('²') == 2
            assert u.decimal('𝟡') == 9 and type(u.decimal('𝟡')) is int
            assert u.numeric('½') == 0.5 and u.numeric('\u3405') == 5.0
            assert type(u.numeric('3')) is float and type(u.digit('²')) is int
            marker = []
            for fn in (u.decimal, u.digit, u.numeric):
                assert fn('x', marker) is marker
                try:
                    fn('x')
                    assert False
                except ValueError:
                    pass
            for fn in (u.decimal, u.digit, u.numeric, u.category, u.combining):
                for invalid in (None, 42, b'x', '', 'xy', 'e\u0301', '🍎a'):
                    try:
                        fn(invalid)
                        assert False
                    except TypeError:
                        pass
                try:
                    fn(chr='a')
                    assert False
                except TypeError:
                    pass
            assert normalize('bad', '') == '' and u.is_normalized('bad', '')
            for fn in (normalize, u.is_normalized):
                for form, text in ((None, ''), ('NFC', b''), ('bad', None)):
                    try:
                        fn(form, text)
                        assert False
                    except TypeError:
                        pass
                for form in ('bad', 'nfc', 'NFC\0', ''):
                    try:
                        fn(form, 'x')
                        assert False
                    except ValueError:
                        pass
            assert not hasattr(u, 'name') and not hasattr(u, 'lookup')
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var host = new MockLythonHost();
        var options = new LythonRunOptions { AllowedBuiltinModules = new HashSet<string> { "unicodedata" } };
        using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
        Assert.True(result.Success, $"{result.Failure?.Message} at {result.Failure?.Span}");
        options = new LythonRunOptions { AllowedBuiltinModules = new HashSet<string>() };
        using var denied = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
        Assert.Equal(LythonFailureReason.ModulePolicyDenied, denied.FailureAttribution?.Reason);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExpansionIsPreflightedAndRefusalIsTerminal(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import unicodedata
            text = '\ufdfa' * 4096
            try:
                result = unicodedata.normalize('NFKD', text)
            except MemoryError:
                print('resumed')
            return len(result)
            """);
        var host = new MockLythonHost();
        foreach (var roomy in new[] { false, true })
        {
            var budget = new LythonMemoryBudget(roomy ? 1024 * 1024 : 128 * 1024);
            var options = new LythonRunOptions { MemoryBudget = budget };
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                if (roomy)
                {
                    Assert.True(result.Success, result.Failure?.Message);
                    Assert.Equal("73728", result.ReturnValue?.ToString());
                }
                else
                {
                    Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
                    Assert.True(result.FailureAttribution?.Requested >= 18 * 4096);
                    Assert.Empty(result.StandardOutput);
                }
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }
}
