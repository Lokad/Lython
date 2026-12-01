using Lokad.Lython.Runtime;
using Lokad.Lython.Frontend;
using Lokad.Lython.Tests.Harness;
using System.Reflection;
using Context = Lokad.Lython.Runtime.LythonRuntime.ExecutionContext;

namespace Lokad.Lython.Tests;

public sealed class ExecutionContextNamespaceTests
{
    [Fact]
    public void LexicalReadsDoNotMaterializeAnUnusedNamespace()
    {
        var parent = new Context(new MockLythonHost(), options: null);
        var child = new Context(parent, ScopeDirectiveFacts.Empty);
        var span = new LythonSourceSpan(0, 0, 1, 1);
        Assert.True(parent.TryGetBuiltin("int", out var expected));
        Assert.Same(expected, LythonRuntime.ResolveName("int", span, child));
        Assert.Throws<LythonRuntimeException>(() => LythonRuntime.ResolveName("missing", span, child));
        Assert.Null(typeof(Context).GetField("_variables", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(child));
        var actualNamespace = child.Variables;
        actualNamespace["value"] = expected;
        Assert.Same(expected, LythonRuntime.ResolveName("value", span, child));
        Assert.Same(actualNamespace, child.Variables);
    }

    [Fact]
    public void NamespaceAliasesRemainStableAcrossConcurrentFirstReads()
    {
        var parent = new Context(new MockLythonHost(), options: null);
        var child = new Context(parent, ScopeDirectiveFacts.Empty);
        var aliases = new Dictionary<string, object>[64];
        Parallel.For(0, aliases.Length, i => aliases[i] = child.Variables);
        aliases[0]["sentinel"] = 42;
        aliases[0]["Sentinel"] = 43;
        Assert.All(aliases, alias =>
        {
            Assert.Same(child.Variables, alias);
            Assert.Equal(42, alias["sentinel"]);
            Assert.Equal(43, alias["Sentinel"]);
        });
        Assert.False(parent.Variables.ContainsKey("sentinel"));
    }

    [Fact]
    public void ChildNamespacesRemainIndependentAndOrdinal()
    {
        var parent = new Context(new MockLythonHost(), options: null);
        parent.Variables["value"] = 1;
        var first = new Context(parent, ScopeDirectiveFacts.Empty);
        var second = new Context(parent, ScopeDirectiveFacts.Empty);
        first.Variables["value"] = 2;
        first.Variables["Value"] = 3;
        Assert.Equal(2, first.Variables.Count);
        Assert.Equal(1, parent.Variables["value"]);
        Assert.Empty(second.Variables);
    }
}
