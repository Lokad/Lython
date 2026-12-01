using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed partial class PostponedAnnotationTests : LifetimeScenario
{
    [Fact]
    public async Task PostponedParameterLambdaRetainsItsBodyAsText()
    {
        using var compiled = new LythonEngine().Compile("""
            from __future__ import annotations
            def shown(value: lambda: (local, (local := 1))): pass
            print(shown.__annotations__["value"])
            """);
        Assert.True(compiled.IsValid, string.Join(" | ", compiled.Diagnostics.Select(d => d.Message)));
        using var sync = compiled.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("lambda: (local, (local := 1))\n", sync.StandardOutput);
        using var asyncResult = await compiled.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);
    }

    [Theory]
    [InlineData("def shown(value: lambda: (local, (local := 1))): pass")]
    [InlineData("from __future__ import annotations\ndef shown(value=lambda: (local, (local := 1))): pass")]
    public void ExecutableHeaderLambdasStillCheckLocalReads(string source)
    {
        using var compiled = new LythonEngine().Compile(source);
        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, d => d.Code == "LA3146" &&
            d.Message.Contains("Local variable 'local'", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DefaultsAndDecoratorsAwaitWhileAnnotationsRemainUnevaluated(bool imported)
    {
        var source = """
            from __future__ import annotations
            def bad():
             raise ValueError('annotation was evaluated')
            def default():
             with open('/value.txt') as f:value=int(f.read())
             print('default')
             return value
            def decorate(f):
             with open('/value.txt') as stream:stream.read()
             print(f.__annotations__)
             return f
            @decorate
            def identity[T](x:bad()=default())->bad():return x
            value:bad()=7
            class C:child:bad()=8
            print(identity(),__annotations__,C.__annotations__)
            """;
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(imported ? "import helper" : source);
        Assert.True(compiled.IsValid, string.Join("; ", compiled.Diagnostics.Select(d => d.Message)));
        var options = new LythonRunOptions
        {
            SourcePath = "/main.py",
            AllowedLocalModules = new HashSet<string>(StringComparer.Ordinal) { "helper", "/helper.py" }
        };
        foreach (var asynchronous in new[] { false, true })
        {
            ILythonHost host = asynchronous ? new DelayedLythonHost() : new MockLythonHost();
            Action<string, string> seed = host is DelayedLythonHost delayedHost
                ? delayedHost.SeedFile : ((MockLythonHost)host).SeedFile;
            seed("/value.txt", "9");
            seed("/helper.py", source);
            var result = asynchronous ? await compiled.RunAsync(host, options) : compiled.Run(host, options);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("default\n{'x': 'bad()', 'return': 'bad()'}\n9 {'value': 'bad()'} {'child': 'bad()'}\n", result.StandardOutput);
            if (host is DelayedLythonHost delayed) Assert.True(delayed.CompletedAsynchronously >= 3);
        }
    }

    [Fact]
    public async Task ModuleFlagsDoNotLeakIntoImportedModules()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from __future__ import annotations
            import eager
            import postponed
            print(eager.f.__annotations__['x'] is int,postponed.f.__annotations__['x'])
            """);
        Assert.True(compiled.IsValid);
        var options = new LythonRunOptions
        {
            SourcePath = "/main.py",
            AllowedLocalModules = new HashSet<string>(StringComparer.Ordinal) { "eager", "/eager.py", "postponed", "/postponed.py" }
        };
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            host.SeedFile("/eager.py", "def f(x:int):pass\n");
            host.SeedFile("/postponed.py", "from __future__ import annotations\ndef f(x:Missing):pass\n");
            var result = asynchronous ? await compiled.RunAsync(host, options) : compiled.Run(host, options);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("True Missing\n", result.StandardOutput);
        }
    }

    [Fact]
    public async Task ReplacedClassMappingAwaitsItsItemProtocol()
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            from __future__ import annotations
            class Registry:
             def __setitem__(self,key,value):
              with open('/annotation.txt','w') as f:f.write(value)
              print(key,value)
            class C:
             __annotations__=Registry()
             item:Missing=7
            """);
        Assert.True(compiled.IsValid);
        var sync = compiled.Run(new MockLythonHost());
        var host = new DelayedLythonHost();
        var result = await compiled.RunAsync(host);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("item Missing\n", result.StandardOutput);
        Assert.Equal(sync.StandardOutput, result.StandardOutput);
        Assert.True(host.CompletedAsynchronously > 0);
    }

    [Theory]
    [InlineData("def f(x:Missing)->Other:pass")]
    [InlineData("def f[T](x:T)->Other:pass")]
    [InlineData("def f():pass\n unused=f.__annotations__")]
    [InlineData("f=lambda:7\n unused=f.__annotations__")]
    public async Task FunctionMetadataIsReleasedAfterEachBatch(string definition)
    {
        var source = "from __future__ import annotations\nfor i in range(8):\n " + definition + "\nprint('done')";
        await AssertBatchCompletes(source, null, 524288, standardOutput: "done\n");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EscapedMetadataRetainsItsGovernedStorage(bool retainFunction)
    {
        var source = "from __future__ import annotations\nvalues=[]\nfor i in range(1000):\n def f(x:Missing)->Other:pass\n values.append(" +
            (retainFunction ? "f" : "f.__annotations__") + ")\n";
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(compiled.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(32768) };
        foreach (var result in new[] { compiled.Run(new MockLythonHost(), options), await compiled.RunAsync(new MockLythonHost(), options) })
        {
            Assert.False(result.Success);
            Assert.Equal("MemoryError", result.Failure?.ExceptionType);
        }
    }

    [Fact]
    public async Task MetadataAdmissionPrecedesDecoratorPublication()
    {
        var declaration = "def f(" + string.Join(',', Enumerable.Range(0, 1000).Select(i => $"x{i}:T")) + "):pass";
        var source = "from __future__ import annotations\ndef deco(f):print('decorator');return f\n@deco\n" + declaration;
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(compiled.IsValid);
        var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(65536) };
        foreach (var result in new[] { compiled.Run(new MockLythonHost(), options), await compiled.RunAsync(new MockLythonHost(), options) })
        {
            Assert.False(result.Success);
            Assert.Equal("MemoryError", result.Failure?.ExceptionType);
            Assert.Empty(result.StandardOutput);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RepeatedPostponedTextUsesTheCompilationOwner(bool asynchronous)
    {
        const int length = 32_768;
        var spelling = new string('λ', length);
        var source = "from __future__ import annotations\n" +
            "def factory():\n def f(x:" + spelling + "):pass\n return f\n" +
            "a=factory().__annotations__['x']\nb=factory().__annotations__['x']\n" +
            "print(len(a), a is b, a[-1])\nreturn a[-2:]";
        var compilation = new LythonMemoryBudget(16 * 1024 * 1024);
        var execution = new LythonMemoryBudget(65_536);
        var projection = new LythonMemoryBudget(65_536);
        using var script = new LythonEngine().Compile(source, compilation);
        Assert.True(script.IsValid, string.Join("; ", script.Diagnostics));
        var baseline = compilation.ReservedBytes;
        var options = new LythonRunOptions { MemoryBudget = execution, ResultMemoryBudget = projection };
        using var result = asynchronous ? await script.RunAsync(new MockLythonHost(), options)
            : script.Run(new MockLythonHost(), options);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("32768 True λ\n", result.StandardOutput);
        Assert.Equal(0, execution.ReservedBytes);
        Assert.Equal(baseline, compilation.ReservedBytes);

        script.Dispose();
        Assert.Equal(0, compilation.ReservedBytes);
        Assert.True(projection.ReservedBytes > 0);
        Assert.Equal("λλ", result.ReturnValue);
        result.Dispose();
        Assert.Equal(0, projection.ReservedBytes);
    }

    [Theory]
    [InlineData("print('effect')\nfrom __future__ import annotations\ndef f(x:Missing):pass")]
    [InlineData("def f():\n from __future__ import annotations")]
    [InlineData("if False:\n from __future__ import annotations")]
    [InlineData("from __future__ import annotations\nx:(value:=int)")]
    [InlineData("from __future__ import annotations\ndef f(x:(value:=int)):pass")]
    [InlineData("from __future__ import annotations\nx:(lambda a=(value:=int):a)")]
    public void InvalidPostponedScopesFailBeforeEffects(string source)
    {
        var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Code == "LA1100");
    }

    [Fact]
    public void NestedFormattedAnnotationsBorrowCompilationAllowance()
    {
        var expression = "Missing";
        for (var i = 0; i < 28; i++) expression = "f\"{" + expression + "}\"";
        var budget = new LythonMemoryBudget(1024 * 1024);
        using var compiled = new LythonEngine(Utf8RegexProvider.Instance).Compile("from __future__ import annotations\nx:" + expression, budget);
        Assert.False(compiled.IsValid);
        Assert.Contains(compiled.Diagnostics, diagnostic => diagnostic.Code == "LA0008");
    }
}
