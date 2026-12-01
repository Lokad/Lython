using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class OperatorModuleFunctionTests
{
    [Fact]
    public void OperatorModule_IndexAndLengthHint_DispatchUserProtocols()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import operator

class Indexed:
    def __index__(self):
        return 7

class Hinted:
    def __length_hint__(self):
        return 9

class SizedAndHinted:
    def __len__(self):
        return 3
    def __length_hint__(self):
        return 99

print(operator.index(Indexed()))
print(operator.length_hint(Hinted()))
print(operator.length_hint(SizedAndHinted()))
print(operator.length_hint(object(), 5))
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("7\n9\n3\n5\n", result.StandardOutput);
    }

    [Fact]
    public void OperatorModule_IndexFailure_NamesTypeLikeCpython()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import operator

class I: pass

for v in ["a", 1.5, None, [1], I()]:
    try:
        operator.index(v)
        print("no-error")
    except TypeError as e:
        print(str(e))
print(operator.index(True))
print(operator.index(7))
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("'str' object cannot be interpreted as an integer\n'float' object cannot be interpreted as an integer\n'NoneType' object cannot be interpreted as an integer\n'list' object cannot be interpreted as an integer\n'I' object cannot be interpreted as an integer\n1\n7\n", result.StandardOutput);
    }

    [Fact]
    public void OperatorModule_IndexReturnType_NamesTypeLikeCpython()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import operator

class StrIndex:
    def __index__(self):
        return "x"

class FloatIndex:
    def __index__(self):
        return 1.5

class NoneIndex:
    def __index__(self):
        return None

for v in [StrIndex(), FloatIndex(), NoneIndex()]:
    try:
        operator.index(v)
        print("no-error")
    except TypeError as e:
        print(str(e))
try:
    print([10, 20][StrIndex()])
except TypeError as e:
    print(str(e))
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("__index__ returned non-int (type str)\n__index__ returned non-int (type float)\n__index__ returned non-int (type NoneType)\n__index__ returned non-int (type str)\n", result.StandardOutput);
    }



    [Fact]
    public void OperatorModule_Functions_HaveDirectCoverage()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import operator

class Inner:
    def __init__(self, value):
        self.value = value

class Box:
    def __init__(self, value):
        self.inner = Inner(value)
    def bump(self, delta):
        return self.inner.value + delta

box = Box(7)
vals = []
vals.append(str(operator.add(2, 3)))
vals.append(str(operator.sub(5, 2)))
vals.append(str(operator.mul(4, 3)))
vals.append(str(operator.truediv(8, 2)))
vals.append(str(operator.eq(1, 1)))
vals.append(str(operator.ne(1, 2)))
vals.append(str(operator.lt(1, 2)))
vals.append(str(operator.le(2, 2)))
vals.append(str(operator.gt(3, 2)))
vals.append(str(operator.ge(3, 3)))
vals.append(str(operator.getitem([10, 20], 1)))
data = {"a": 1}
operator.setitem(data, "b", 2)
vals.append(str(data["b"]))
vals.append(str(operator.contains([1, 2, 3], 2)))
vals.append(str(operator.itemgetter(1, 0)(["x", "y"])))
vals.append(str(operator.attrgetter("inner.value")(box)))
vals.append(str(operator.methodcaller("bump", 5)(box)))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("5|3|12|4.0|True|True|True|True|True|True|20|2|True|('y', 'x')|7|12", host.ReadText("/out.txt"));
    }

    [Fact]
    public void OperatorModule_AbsAndAdd_MatchDirectDatetimeSemantics()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import datetime
import operator
vals = []
vals.append(str(operator.abs(datetime.timedelta(days=-1))))
vals.append(str(operator.abs(datetime.timedelta(days=2))))
vals.append(str(operator.neg(datetime.timedelta(days=1))))
vals.append(str(operator.pos(datetime.timedelta(days=-1))))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("1 day, 0:00:00|2 days, 0:00:00|-1 day, 0:00:00|-1 day, 0:00:00", host.ReadText("/out.txt"));
    }

    [Fact]
    public void OperatorModule_ConcatTupleLikes_MatchDirectSemantics()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from collections import namedtuple
import operator
import time
P = namedtuple('P', ['x', 'y'])
vals = []
vals.append(str(operator.concat(P(1, 2), P(3, 4))))
vals.append(str(operator.concat((1,), P(2, 3))))
vals.append(str(operator.iconcat(P(1, 2), P(3, 4))))
t = time.struct_time((2024, 1, 2, 3, 4, 5, 6, 7, 8))
vals.append(str(operator.concat(t, t)))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("(1, 2, 3, 4)|(1, 2, 3)|(1, 2, 3, 4)|(2024, 1, 2, 3, 4, 5, 6, 7, 8, 2024, 1, 2, 3, 4, 5, 6, 7, 8)", host.ReadText("/out.txt"));
    }

    [Fact]
    public void OperatorModule_ExpandedHelpers_MatchDirectSyntax()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
import operator

class Inner:
    def __init__(self, value):
        self.value = value

class Box:
    def __init__(self, value):
        self.inner = Inner(value)
    def bump(self, delta=0):
        return self.inner.value + delta

def combine(a, b=0, scale=1):
    return (a + b) * scale

box = Box(7)
items = [1, 2, 2]
vals = []
vals.append(str(operator.truth([1])))
vals.append(str(operator.not_([])))
vals.append(str(operator.is_(box, box)))
vals.append(str(operator.is_not(box, Box(7))))
vals.append(str(operator.abs(-5)))
vals.append(str(operator.neg(4)))
vals.append(str(operator.pos(-4)))
vals.append(str(operator.invert(2)))
vals.append(str(operator.index(True)))
vals.append(str(operator.floordiv(7, 2)))
vals.append(str(operator.mod(7, 2)))
vals.append(str(operator.pow(2, 5)))
vals.append(str(operator.lshift(3, 2)))
vals.append(str(operator.rshift(8, 1)))
vals.append(str(operator.and_(6, 3)))
vals.append(str(operator.or_(4, 1)))
vals.append(str(operator.xor(6, 3)))
vals.append(str(operator.concat([1], [2])))
vals.append(operator.concat("a", "b"))
vals.append(str(operator.length_hint(items)))
vals.append(str(operator.length_hint(99, 5)))
vals.append(str(operator.countOf(items, 2)))
vals.append(str(operator.indexOf(items, 2)))
operator.delitem(items, 0)
operator.setitem(items, 1, 5)
same = operator.iadd(items, [9])
vals.append(str(same is items) + ":" + str(items))
vals.append(str(operator.imul([1], 3)))
vals.append(str(operator.ifloordiv(7, 2)))
vals.append(str(operator.iand(6, 3)))
vals.append(str(operator.iconcat([1], [2, 3])))
vals.append(str(operator.call(combine, 2, scale=4, b=3)))
vals.append(str(operator.call(operator.add, 4, 5)))
vals.append(str(operator.itemgetter("a", "b")({"a": 1, "b": 2})))
vals.append(str(operator.attrgetter("inner.value", "inner.value")(box)))
vals.append(str(operator.methodcaller("bump", delta=6)(box)))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal(
            "True|True|True|True|5|-4|-4|-3|1|3|1|32|12|4|2|5|5|[1, 2]|ab|3|5|2|1|True:[2, 5, 9]|[1, 1, 1]|3|2|[1, 2, 3]|20|9|(1, 2)|(7, 7)|13",
            host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(
        """
import operator
operator.attrgetter(1)
""",
        "TypeError",
        "string")]
    [InlineData(
        """
import operator
operator.methodcaller(1)
""",
        "TypeError",
        "method name string")]
    [InlineData(
        """
import operator
operator.setitem((1, 2), 0, 9)
""",
        "TypeError",
        "'tuple' object does not support item assignment")]
    [InlineData(
        """
import operator
operator.delitem((1, 2), 0)
""",
        "TypeError",
        "'tuple' object doesn't support item deletion")]
    [InlineData(
        """
import operator
operator.matmul(1, 2)
""",
        "TypeError",
        "unsupported operand type(s) for @")]
    [InlineData(
        """
import operator
class Bad:
    def __length_hint__(self): return -1
operator.length_hint(Bad())
""",
        "ValueError",
        "should return >= 0")]
    [InlineData(
        """
import operator
operator.indexOf([1], 2)
""",
        "ValueError",
        "not in sequence")]
    [InlineData(
        """
import operator
operator.call(1)
""",
        "TypeError",
        "callable")]
    [InlineData(
        """
import operator
operator.attrgetter("a..b")
""",
        "TypeError",
        "non-empty")]
    [InlineData(
        """
import datetime
import operator
operator.abs(datetime.date(2024, 1, 2))
""",
        "TypeError",
        "bad operand type for abs(): 'datetime.date'")]
    [InlineData(
        """
import datetime
import operator
operator.abs(datetime.timezone.utc)
""",
        "TypeError",
        "bad operand type for abs(): 'datetime.timezone'")]
    [InlineData(
        """
import datetime
import operator
operator.add('d', datetime.timedelta(1))
""",
        "TypeError",
        "can only concatenate str (not \"datetime.timedelta\") to str")]
    [InlineData(
        """
import datetime
import operator
operator.add('d', datetime.date(2024, 1, 2))
""",
        "TypeError",
        "can only concatenate str (not \"datetime.date\") to str")]
    [InlineData(
        """
import datetime
import operator
operator.add('d', datetime.datetime(2024, 1, 2))
""",
        "TypeError",
        "can only concatenate str (not \"datetime.datetime\") to str")]
    [InlineData(
        """
import operator
operator.concat('d', 1)
""",
        "TypeError",
        "can only concatenate str (not \"int\") to str")]
    [InlineData(
        """
import operator
operator.concat(1, 2)
""",
        "TypeError",
        "'int' object can't be concatenated")]
    [InlineData(
        """
import operator
operator.concat([1], 2)
""",
        "TypeError",
        "can only concatenate list (not \"int\") to list")]
    [InlineData(
        """
import operator
operator.concat((1,), 2)
""",
        "TypeError",
        "can only concatenate tuple (not \"int\") to tuple")]
    [InlineData(
        """
import operator
operator.concat(b'd', 1)
""",
        "TypeError",
        "can't concat int to bytes")]
    [InlineData(
        """
import operator
operator.concat(None, None)
""",
        "TypeError",
        "'NoneType' object can't be concatenated")]
    [InlineData(
        """
from collections import deque
import operator
operator.concat(deque([1]), 2)
""",
        "TypeError",
        "can only concatenate deque (not \"int\") to deque")]
    [InlineData(
        """
import operator
operator.iconcat('d', 1)
""",
        "TypeError",
        "can only concatenate str (not \"int\") to str")]
    public void OperatorModule_NearMissContracts_FailPrecisely(string source, string exceptionType, string messageFragment)
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(source, new MockLythonHost());

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal(exceptionType, result.Failure?.ExceptionType);
        Assert.Contains(messageFragment, result.Failure?.Message, StringComparison.Ordinal);
    }
    [Fact]
    public void OperatorModule_MethodcallerKeepsConstructionArgumentsAcrossLaterCalls()
    {
        // The caller keeps its construction array and re-passes it on every
        // later invocation, while its factory slices a copy at construction and
        // call-site boxes are pooled, scrubbed and reused after return. The
        // two-slot box the construction call used. Sync only: async calls
        // build their boxes on a separate path.
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
            import operator
            lst = []
            mc = operator.methodcaller("append", 5)
            for i in range(1000):
                x = operator.add(i, i)
            mc(lst)
            mc(lst)
            print(lst)
            """,
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("[5, 5]\n", result.StandardOutput);
    }

    [Fact]
    public async Task MethodcallerAwaitsDescriptorAndTargetWithoutChangingStoredArguments()
    {
        using var script = new LythonEngine().Compile("""
            import operator
            class Target:
                @property
                def render(self):
                    with open('prefix') as source:
                        prefix = source.read()
                    def combine(word, *, ending):
                        with open('suffix') as source:
                            suffix = source.read()
                        return prefix + word + suffix + ending
                    return combine
            render = operator.methodcaller('render', 'body', ending='!')
            return render(Target())
            """);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));

        var synchronous = new MockLythonHost();
        synchronous.SeedFile("/prefix", "[");
        synchronous.SeedFile("/suffix", "]");
        using (var result = script.Run(synchronous))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("[body]!", result.ReturnValue);
        }

        var asynchronous = new DelayedLythonHost();
        asynchronous.SeedFile("/prefix", "[");
        asynchronous.SeedFile("/suffix", "]");
        using (var result = await script.RunAsync(asynchronous))
        {
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("[body]!", result.ReturnValue);
        }
        Assert.Equal(2, asynchronous.ClosedFileCount);
        Assert.True(asynchronous.CompletedAsynchronously > 0);
    }
}
