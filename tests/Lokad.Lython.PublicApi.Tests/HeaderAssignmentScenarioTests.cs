using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class HeaderAssignmentScenarioTests
{
    [Fact]
    public async Task WithTargetFactsFollowStoresInPythonOrder()
    {
        const string setup = """
            class Manager:
                def __init__(self, value): self.value = value
                def __enter__(self): return self.value
                def __exit__(self, kind, value, trace): return False
            store = {}
            """;
        var engine = new LythonEngine();
        using var valid = engine.Compile(setup + "\n" + """
            key = 1
            with Manager('item') as store[(key := 'changed')]:
                print(key + '!')
            print(store['changed'])

            index = 1
            with Manager(('first', 'stored')) as (index, store[index + '!']):
                print(store[index + '!'])

            with Manager(('another', 4)) as (store[(index := 'later')], index):
                print(index + 1)
            print(store['later'])
            """);
        Assert.True(valid.IsValid, string.Join(" | ", valid.Diagnostics.Select(d => d.Message)));
        using var sync = valid.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("changed!\nitem\nstored\n5\nanother\n", sync.StandardOutput);
        using var asyncResult = await valid.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(sync.StandardOutput, asyncResult.StandardOutput);

        using var invalid = engine.Compile(setup + "\n" + """
            key = 1
            with Manager('item') as store[key + '!']:
                pass
            """);
        Assert.False(invalid.IsValid);
        Assert.Contains(invalid.Diagnostics, d => d.Code == "LA3141");
    }

    [Theory]
    [InlineData("for receiver()[index()] in [1, 2]:\n    pass\n")]
    [InlineData("[None for receiver()[index()] in [1, 2]]\n")]
    [InlineData("list(None for receiver()[index()] in [1, 2])\n")]
    [InlineData("with Manager(1) as receiver()[index()]:\n    pass\nwith Manager(2) as receiver()[index()]:\n    pass\n")]
    public async Task SubscriptTargetsAwaitReceiversIndicesAndGuestSetters(string header)
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            events=[]
            def effect(label):
                with open('data.txt') as f:
                    events.append(label + f.read())
            class Box:
                def __setitem__(self, index, value):
                    effect('set')
                    events.append((index,value))
            box=Box()
            class Manager:
                def __init__(self, value): self.value=value
                def __enter__(self): return self.value
                def __exit__(self, a, b, c): return False
            def receiver():
                effect('receiver')
                return box
            def index():
                effect('index')
                return 0
            """ + "\n" + header + "print(events)\n");
        Assert.True(script.IsValid, string.Join(";", script.Diagnostics.Select(d => d.Message)));
        var syncHost = new MockLythonHost();
        syncHost.SeedFile("data.txt", "!");
        var sync = script.Run(syncHost);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("['receiver!', 'index!', 'set!', (0, 1), 'receiver!', 'index!', 'set!', (0, 2)]\n", sync.StandardOutput);
        var delayed = new DelayedLythonHost();
        delayed.SeedFile("data.txt", "!");
        var result = await script.RunAsync(delayed);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(sync.StandardOutput, result.StandardOutput);
        Assert.True(delayed.CompletedAsynchronously >= 6);
    }

    [Fact]
    public async Task AttributeTargetsAwaitPropertySetters()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            class Box:
                @property
                def value(self):
                    return 0
                @value.setter
                def value(self, value):
                    with open('data.txt') as f:
                        print(value, f.read())
            box=Box()
            for box.value in [1,2]:
                pass
            """);
        Assert.True(script.IsValid, string.Join(";", script.Diagnostics.Select(d => d.Message)));
        var delayed = new DelayedLythonHost();
        delayed.SeedFile("data.txt", "!");
        var result = await script.RunAsync(delayed);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("1 !\n2 !\n", result.StandardOutput);
        Assert.True(delayed.CompletedAsynchronously >= 2);
    }

    [Fact]
    public async Task FailedWithTargetAwaitsExitBeforeHandler()
    {
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
            events=[]
            class Manager:
                def __enter__(self):
                    with open('data.txt') as f:
                        events.append('enter'+f.read())
                    return (1,)
                def __exit__(self, kind, value, traceback):
                    with open('data.txt') as f:
                        events.append('exit'+f.read())
                    events.append(kind.__name__)
                    return False
            def run():
                try:
                    with (Manager() as [a,b],):
                        events.append('body')
                except ValueError:
                    events.append('caught')
            run()
            print(events)
            """);
        Assert.True(script.IsValid, string.Join(";", script.Diagnostics.Select(d => d.Message)));
        var host = new MockLythonHost();
        host.SeedFile("data.txt", "!");
        var sync = script.Run(host);
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal("['enter!', 'exit!', 'ValueError', 'caught']\n", sync.StandardOutput);
        var delayed = new DelayedLythonHost();
        delayed.SeedFile("data.txt", "!");
        var result = await script.RunAsync(delayed);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(sync.StandardOutput, result.StandardOutput);
        Assert.True(delayed.CompletedAsynchronously >= 2);
    }

    [Theory]
    [InlineData("for box[0], *rest in [repeat(None,256)]:\n    print(len(rest))", "255")]
    [InlineData("print([len(rest) for box[0], *rest in [repeat(None,256)]])", "[255]")]
    [InlineData("print(list(len(rest) for box[0], *rest in [repeat(None,256)]))", "[255]")]
    [InlineData("with Manager() as [box[0], *rest]:\n    print(len(rest))", "255")]
    public async Task UnpackingTargetAllocationsStayBoundedAcrossSuspensionAndFailure(string header, string boundCount)
    {
        var source = """
            from itertools import repeat
            class Box:
                def __setitem__(self, key, value):
                    with open('/data.txt') as f:f.read()
                    print('entered')
                    scratch=(None,)*32768
                    print('stored')
            class Manager:
                def __enter__(self):return repeat(None,256)
                def __exit__(self, kind, value, trace):return False
            box=Box()
            """ + "\ntry:\n" + string.Join("\n", header.Split('\n').Select(line => "    " + line)) +
            "\nexcept MemoryError:print('denied')\nprint(len((None,)*2048))\n";
        using var script = new LythonEngine(Utf8RegexProvider.Instance).Compile(source);
        Assert.True(script.IsValid, string.Join(";", script.Diagnostics.Select(d => d.Message)));
        // The setter's required storage alone exceeds the small budget. The
        // funded case includes overlap and a later small allocation, without
        // depending on the scratch-to-frame transfer point or exact thresholds.
        foreach (var budget in new[] { 262144L, 2097152L })
        {
            var expected = budget == 262144
                ? "entered\n"
                : "entered\nstored\n" + boundCount + "\n2048\n";
            var options = new LythonRunOptions { MemoryBudget = new LythonMemoryBudget(budget) };
            var host = new MockLythonHost();
            host.SeedFile("/data.txt", "!");
            using var sync = script.Run(host, options);
            Assert.Equal(budget != 262144, sync.Success);
            if (!sync.Success) Assert.Equal("MemoryError", sync.Failure?.ExceptionType);
            Assert.Equal(expected, sync.StandardOutput);
            Assert.True(sync.PeakExecutionMemoryBytes <= budget);
            var delayed = new DelayedLythonHost();
            delayed.SeedFile("/data.txt", "!");
            using var result = await script.RunAsync(delayed, options);
            Assert.Equal(budget != 262144, result.Success);
            if (!result.Success) Assert.Equal("MemoryError", result.Failure?.ExceptionType);
            Assert.Equal(expected, result.StandardOutput);
            Assert.True(result.PeakExecutionMemoryBytes <= budget);
            Assert.True(delayed.CompletedAsynchronously > 0);
        }
    }
}
