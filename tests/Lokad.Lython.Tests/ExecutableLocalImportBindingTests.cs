using System.Numerics;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class ExecutableLocalImportBindingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuiltinImportAdmissionFailureKeepsTheImportSourceSpan(bool asynchronous)
    {
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var owner = budget.CreateScope();
        var observed = new AdmissionHookMemoryBudget(owner);
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = observed });
        var syntax = LythonFrontend.Compile("pass\nimport math").Script.RequireNotNull();
        var code = ExecutableScript.Compile(syntax).EntryPoint;
        // Target first builtin module registration after startup and lookup.
        observed.RefuseGrowth = bytes => bytes == 512;

        var failure = await Assert.ThrowsAsync<LythonRuntimeException>(async () =>
        {
            if (asynchronous) await LythonRuntime.ExecuteExecutableCodeObjectAsync(code, context);
            else LythonRuntime.ExecuteExecutableCodeObject(code, context);
        });

        Assert.Same(context.MemoryGovernor.AdmissionFailure, failure);
        Assert.Equal(LythonFailureReason.SharedMemoryAllowance, failure.Attribution?.Reason);
        Assert.Equal(512L, failure.Attribution?.Requested);
        Assert.Equal(2, failure.Span?.Line);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NestedImportFailureKeepsTheInnerSourceAndRemovesFailedRegistryEntries(bool asynchronous)
    {
        var budget = new LythonMemoryBudget(4 * 1024 * 1024);
        using var owner = budget.CreateScope();
        var host = new MockLythonHost();
        host.SeedFile("/outer.py", "import inner");
        host.SeedFile("/inner.py", "raise ValueError('boom')");
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions
        {
            MemoryBudget = owner,
            AllowedLocalModules = new HashSet<string>(StringComparer.Ordinal) { "outer", "inner" }
        },regexProvider:Utf8RegexProvider.Instance);
        var syntax = LythonFrontend.Compile("import outer",regexProvider:Utf8RegexProvider.Instance).Script.RequireNotNull();
        var code = ExecutableScript.Compile(syntax).EntryPoint;
        async Task Run()
        {
            if (asynchronous) await LythonRuntime.ExecuteExecutableCodeObjectAsync(code, context);
            else LythonRuntime.ExecuteExecutableCodeObject(code, context);
        }
        var failure = await Assert.ThrowsAsync<LythonRuntimeException>(Run);
        Assert.Equal("ValueError", failure.ExceptionType);
        Assert.Equal("/inner.py", failure.SourcePath);
        Assert.False(context.State.ImportedModules.ContainsKey(Lokad.Lython.Runtime.Text.PyString.FromString("outer")));
        Assert.False(context.State.ImportedModules.ContainsKey(Lokad.Lython.Runtime.Text.PyString.FromString("inner")));
        Assert.Null(context.CurrentExecutableFrame);
        Assert.Equal(0, context.State.CurrentInterpreterDepth);
        host.SeedFile("/inner.py", "value=7");
        await Run();
        Assert.True(Assert.IsAssignableFrom<PyModule>(context.State.ImportedModules.GetItem(Lokad.Lython.Runtime.Text.PyString.FromString("inner"))).TryGetMember("value", out var value));
        Assert.Equal(new BigInteger(7), value);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void RefusedNamespaceGrowthLeavesBothViewsUnchangedAndRefundsPrivateAdmission()
    {
        const long capacity = 65536;
        var budget = new LythonMemoryBudget(capacity);
        using var owner = budget.CreateScope();
        var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = owner },regexProvider:Utf8RegexProvider.Instance);
        context.MirrorLocalStores = true;
        var syntax = LythonFrontend.Compile("scope=globals()",regexProvider:Utf8RegexProvider.Instance).Script.RequireNotNull();
        LythonRuntime.ExecuteExecutableCodeObject(ExecutableScript.Compile(syntax).EntryPoint, context);
        var module = new ScriptPyModule("selected", context, new(1, 1, 1, 1));
        var held = budget.ReservedBytes;
        // The wrapper's private entry estimate fits, but the canonical namespace's
        // new name/key does not. Failure must release that private estimate.
        Assert.True(budget.TryReserve(capacity - held - 32, out var blocker));
        using (blocker)
        {
            var failure = Assert.Throws<LythonRuntimeException>(() => module.TrySetMember("new_name", PyNone.Instance));
            Assert.Same(context.MemoryGovernor.AdmissionFailure, failure);
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, failure.Attribution?.Reason);
            Assert.False(module.TryGetMember("new_name", out _));
            Assert.False(context.Variables.ContainsKey("new_name"));
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
            Assert.Equal(capacity - 32, budget.ReservedBytes);
        }
        Assert.Equal(held, budget.ReservedBytes);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportedOrdinaryFunctionsAndLambdasKeepExecutableCodeAndModuleGlobals(bool asynchronous)
    {
        var budget = new LythonMemoryBudget(4 * 1024 * 1024);
        using var owner = budget.CreateScope();
        var host = new MockLythonHost();
        host.SeedFile("/selected.py",
            "seed=4\ndef ordinary(value=2):return value+seed\nlambda_value=lambda:seed\nseed=9");
        var context = new LythonRuntime.ExecutionContext(host, new LythonRunOptions
        {
            MemoryBudget = owner,
            AllowedLocalModules = new HashSet<string>(StringComparer.Ordinal) { "selected" }
        },regexProvider:Utf8RegexProvider.Instance);
        var syntax = LythonFrontend.Compile("import selected",regexProvider:Utf8RegexProvider.Instance).Script.RequireNotNull();
        var code = ExecutableScript.Compile(syntax).EntryPoint;
        if (asynchronous) await LythonRuntime.ExecuteExecutableCodeObjectAsync(code, context);
        else LythonRuntime.ExecuteExecutableCodeObject(code, context, default, null);

        var module = Assert.IsAssignableFrom<PyModule>(context.State.ImportedModules.GetItem(Lokad.Lython.Runtime.Text.PyString.FromString("selected")));
        foreach (var (name, expected) in new[] { ("ordinary", 11), ("lambda_value", 9) })
        {
            Assert.True(module.TryGetMember(name, out var value));
            var function = Assert.IsType<PyExecutableFunction>(value);
            var result = asynchronous ? await function.InvokeAsync([], new(1, 1, 1, 1), context)
                : function.Invoke([], new(1, 1, 1, 1), context);
            Assert.Equal(new BigInteger(expected), result);
        }
        Assert.Null(context.CurrentExecutableFrame);
        Assert.Equal(0, context.State.CurrentInterpreterDepth);
        Assert.Equal(0, context.State.CurrentRecursionDepth);
        Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        Assert.True(budget.ReservedBytes > 0);
        owner.Dispose();
        Assert.Equal(0, budget.ReservedBytes);
    }
}
