using System.Numerics;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime;
using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.Tests;

public sealed class FunctoolsCacheBorrowTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReentrantRefundSeesClearedCacheAndKeepsNewEntry(bool throwFromRefund)
    {
        const string source = """
            import functools
            calls = 0
            @functools.lru_cache(maxsize=2)
            def f(value):
                global calls
                calls += 1
                return calls
            assert f(1) == 1
            return f
            """;
        var code = ExecutableScript.Compile(LythonFrontend.Compile(source).Script!).EntryPoint;
        var budget = new LythonMemoryBudget();
        using (var owner = budget.CreateScope())
        {
            var observed = new AdmissionHookMemoryBudget(owner);
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = observed });
            var span = new LythonSourceSpan(0, 0, 0, 0);
            var cache = Assert.IsAssignableFrom<LythonRuntime.ICallable>(
                LythonRuntime.ExecuteExecutableCodeObject(code, context, default, null));
            Assert.True(Assert.IsAssignableFrom<IPyDynamicAttributes>(cache).TryGetMember("cache_clear", out var member));
            var clear = Assert.IsAssignableFrom<LythonRuntime.ICallable>(member);
            CallArgumentValue[] arguments = [CallArgumentValue.Positional(BigInteger.One)];
            var expectedFailure = new InvalidOperationException("refund callback failed");
            object? reentered = null;
            observed.AfterShrink = _ =>
            {
                observed.AfterShrink = null;
                reentered = cache.Invoke(arguments, span, context);
                if (throwFromRefund) throw expectedFailure;
            };

            if (throwFromRefund)
                Assert.Same(expectedFailure, Assert.Throws<InvalidOperationException>(() => clear.Invoke([], span, context)));
            else
                Assert.Same(PyNone.Instance, clear.Invoke([], span, context));
            Assert.Equal(new BigInteger(2), reentered);
            Assert.Equal(new BigInteger(2), cache.Invoke(arguments, span, context));
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    [Fact]
    public void ReentrantClearRetainsFundingUntilEqualityHasFinished()
    {
        const string source = """
            import functools
            enabled=[False]
            @functools.lru_cache(maxsize=2)
            def f(x): return 7
            class E:
                def __hash__(self): return 1
                def __eq__(self,other):
                    if enabled[0]:
                        enabled[0]=False
                        # Resolve the method before observing cache-entry funding;
                        # a first generic lookup can admit frame working storage.
                        clear=f.cache_clear
                        observe()
                        clear()
                        observe()
                    return True
            f(E())
            enabled[0]=True
            f(E())
            """;
        var code = ExecutableScript.Compile(LythonFrontend.Compile(source).Script!).EntryPoint;
        var budget = new LythonMemoryBudget();
        using (var owner = budget.CreateScope())
        {
            var context = new LythonRuntime.ExecutionContext(new MockLythonHost(), new LythonRunOptions { MemoryBudget = owner });
            var observations = new List<long>();
            context.Variables["observe"] = new Observe(observations);
            _ = LythonRuntime.ExecuteExecutableCodeObject(code, context, default, null);
            Assert.Equal(2, observations.Count);
            Assert.Equal(observations[0], observations[1]);
            Assert.Equal(0, context.MemoryGovernor.CurrentReservedBytes);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }

    private sealed class Observe(List<long> observations) : LythonRuntime.ICallable
    {
        public object Invoke(CallArgumentValue[] arguments, LythonSourceSpan span, LythonRuntime.ExecutionContext context)
        {
            observations.Add(context.MemoryGovernor.CurrentCommittedBytes);
            return PyNone.Instance;
        }
    }
}
