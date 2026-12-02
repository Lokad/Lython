using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class ShlexSplitOwnershipTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SplitKeepsOnlyPublishedTokenStorage(bool asynchronous, bool malformed)
    {
        var frontend = LythonFrontend.Compile("import shlex\nreturn shlex.split");
        var code = ExecutableScript.Compile(frontend.Script!).EntryPoint;
        var budget = new LythonMemoryBudget(256 * 1024);
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = owner });
            var split = Assert.IsAssignableFrom<LythonRuntime.ICallable>(
                LythonRuntime.ExecuteExecutableCodeObject(code, context, default, null));
            var span = new LythonSourceSpan(0, 0, 0, 0);
            var first = new string('x', 8192);
            var input = PyString.FromString(malformed ? first + " 'unfinished" : first, context.MemoryGovernor, span);
            CallArgumentValue[] arguments = [CallArgumentValue.Positional(input)];
            var baseline = budget.ReservedBytes;

            if (malformed)
            {
                var failure = await Assert.ThrowsAsync<LythonRuntimeException>(InvokeSplitAsync);
                Assert.Equal("ValueError", failure.ExceptionType);
                Assert.Equal("No closing quotation", failure.Message);
                Assert.Equal(baseline, budget.ReservedBytes);
            }
            else
            {
                var result = Assert.IsType<PyList>(await InvokeSplitAsync());
                var token = Assert.IsType<PyString>(Assert.Single(result));
                Assert.Equal(first, token.AsString());
                Assert.Equal(baseline + result.CommittedStorageBytes + token.CommittedOwnedBytes, budget.ReservedBytes);
            }
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);

            async Task<object> InvokeSplitAsync() => asynchronous
                ? await split.InvokeAsync(arguments, span, context)
                : split.Invoke(arguments, span, context);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
