using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class ContextManagerSubsystemTests
{
    [Fact]
    public void WithOpen_UsesContextManagerProtocolAndCleansUpHandle()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
with open("/out.txt", "w") as handle:
    handle.write("hello")
return "ok"
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("hello", host.ReadText("/out.txt"));
        Assert.Equal("ok", result.ReturnValue);
    }

    [Fact]
    public void WithOpen_InvokesExitOnExceptionPath()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
try:
    with open("/out.txt", "w") as handle:
        handle.write("hello")
        raise ValueError("boom")
except ValueError:
    pass
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("hello", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MissingProtocolsFailBeforeEntryOrBody(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            class EnterOnly:
                def __enter__(self):
                    print('entered')
                    return self
            class ExitOnly:
                def __exit__(self, *args):
                    print('exited')
            for manager in (EnterOnly, ExitOnly):
                try:
                    with manager():
                        print('body')
                except TypeError as error:
                    print(error)
            """);
        Assert.True(script.IsValid);
        using var result = asynchronous ? await script.RunAsync(new MockLythonHost()) : script.Run(new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("'EnterOnly' object does not support the context manager protocol (missed __exit__ method)\n" +
            "'ExitOnly' object does not support the context manager protocol\n", result.StandardOutput);
    }
}
