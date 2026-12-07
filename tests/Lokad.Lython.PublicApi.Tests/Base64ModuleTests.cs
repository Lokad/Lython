using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class Base64ModuleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandardAlphabetPreservesPaddingAndPermissiveDecoding(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            from base64 import b64encode, b64decode
            from binascii import Error
            for raw, encoded in [(b'',b''),(b'f',b'Zg=='),(b'fo',b'Zm8='),(b'foo',b'Zm9v'),
                                 (b'\x00\xfb\xff\x01',b'APv/AQ==')]:
                assert b64encode(s=raw, altchars=None) == encoded
                assert b64decode(encoded) == raw
                assert b64decode(encoded.decode('ascii'), validate=False) == raw
            assert b64decode(b'Z !g=\xff=ignored') == b'f'
            assert b64decode(b'AAAA=AAAA') == b'\x00' * 6
            payload = bytes(range(256)) * 100
            assert b64decode(b64encode(payload)) == payload
            for invalid in [b'Zg=', b'Z', b'abcdZ']:
                try: b64decode(invalid)
                except ValueError as error:
                    assert type(error) is Error
                    print(str(error))
            try: b64decode('Zg==é')
            except ValueError: print('ASCII only')
            try: b64encode('text')
            except TypeError: print('bytes only')
            try: b64decode(123)
            except TypeError: print('bytes or text')
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var host = new MockLythonHost();
        using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
        Assert.True(result.Success, $"{result.Failure?.ExceptionType}: {result.Failure?.Message} at {result.Failure?.Span}.");
        Assert.Equal("Incorrect padding\n" +
            "Invalid base64-encoded string: number of data characters (1) cannot be 1 more than a multiple of 4\n" +
            "Invalid base64-encoded string: number of data characters (5) cannot be 1 more than a multiple of 4\n" +
            "ASCII only\nbytes only\nbytes or text\n", result.StandardOutput);
    }

    [Theory]
    [InlineData("b64encode(b'a', altchars=b'-_')")]
    [InlineData("b64decode(b'YQ==', validate=True)")]
    public void UnsupportedAlphabetAndValidationAreExplicit(string call)
    {
        using var result = new LythonEngine().Run($"from base64 import b64encode, b64decode\n{call}", new MockLythonHost());
        Assert.Equal("NotImplementedError", result.Failure?.ExceptionType);
    }

    [Theory]
    [InlineData("b64encode(b'x' * 65536)", 128 * 1024, 87416)]
    [InlineData("b64decode(b'eHh4' * 16384)", 96 * 1024, 49184)]
    public async Task OutputAdmissionIsTerminalAndRefunded(string call, long allowance, long charge)
    {
        using var script = new LythonEngine().Compile($"""
            from base64 import b64encode, b64decode
            try:
                {call}
            except MemoryError:
                print('suppressed')
            print('continued')
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var budget = new LythonMemoryBudget(allowance);
        var options = new LythonRunOptions { MemoryBudget = budget };
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.False(result.Success);
                Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
                Assert.Equal(charge, result.FailureAttribution?.Requested);
                Assert.Equal("", result.StandardOutput);
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }
}
