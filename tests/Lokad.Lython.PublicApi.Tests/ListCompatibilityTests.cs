using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class ListCompatibilityTests
{
    [Fact]
    public void SortingIsStableAndUsesSubquadraticComparisons()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from functools import cmp_to_key

comparisons = 0
def compare(left, right):
    global comparisons
    comparisons += 1
    return left - right

values = list(range(256))
values.reverse()
ordered = sorted(values, key=cmp_to_key(compare))
rows = [("first", 1), ("second", 1), ("third", 0)]
copy = sorted(rows, key=lambda row: row[1], reverse=True)
rows.sort(key=lambda row: row[1], reverse=True)

assert comparisons < 4096
return str(ordered[:3]) + "|" + str(copy) + "|" + str(rows)
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("[0, 1, 2]|[('first', 1), ('second', 1), ('third', 0)]|[('first', 1), ('second', 1), ('third', 0)]", result.ReturnValue);
    }

    [Fact]
    public void ReverseSortIsStableAndExtendSelfSnapshotsSource()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
rows = [("a", 1), ("b", 1), ("c", 2)]
ordered = sorted(rows, key=lambda row: row[1], reverse=True)
items = [1, 2]
items.extend(items)
return "".join(row[0] for row in ordered) + "|" + str(items)
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("cab|[1, 2, 1, 2]", result.ReturnValue);
    }

    [Fact]
    public void ListMethods_FollowCommonPythonSemantics()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
items = ["a", "b", "a", "c"]
values = []
values.append(str(items.index("a")))
values.append(str(items.index("a", 1)))
values.append(str(items.index("a", -4, -1)))
values.append(str(items.count("a")))
items.insert(1, "x")
removed = items.pop(2)
tail = items.pop(-1)
items.remove("a")
reverse_result = items.reverse()
values.append(str(items))
values.append(removed + tail + str(reverse_result))

rows = [(2, "b"), (1, "a"), (2, "a")]
sort_result = rows.sort()
values.append(str(rows))
values.append(str(sort_result))

words = ["bbb", "a", "cc"]
words.sort(key=len, reverse=True)
values.append(str(words))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(values))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("0|2|0|2|['a', 'x']|bcNone|[(1, 'a'), (2, 'a'), (2, 'b')]|None|['bbb', 'cc', 'a']", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ListMethods_ReportPythonShapedMissingValueAndIndexFailures()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
values = []
try:
    [1].index(2)
except ValueError as err:
    values.append(err.message)
try:
    [1].remove(2)
except ValueError as err:
    values.append(err.message)
try:
    [].pop()
except IndexError as err:
    values.append(err.message)
try:
    [1].pop(3)
except IndexError as err:
    values.append(err.message)
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(values))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("2 is not in list|list.remove(x): x not in list|pop from empty list|pop index out of range", host.ReadText("/out.txt"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PopConvertsBeforeCheckingLengthAndDistinguishesOversizedIndices(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            class Index:
                def __index__(self):
                    print('index')
                    return 0
            for value in (Index(), (), 2**40, 2**100):
                try: [].pop(value)
                except Exception as error: print(type(error).__name__, str(error))
            for value in (2**40, -2**40, 2**100):
                try: [1].pop(value)
                except Exception as error: print(type(error).__name__, str(error))
            """);
        Assert.True(script.IsValid);
        using var result = asynchronous ? await script.RunAsync(new MockLythonHost()) : script.Run(new MockLythonHost());
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("index\nIndexError pop from empty list\nTypeError 'tuple' object cannot be interpreted as an integer\n" +
            "IndexError pop from empty list\nOverflowError Python int too large to convert to C ssize_t\n" +
            "IndexError pop index out of range\nIndexError pop index out of range\nOverflowError Python int too large to convert to C ssize_t\n",
            result.StandardOutput);
    }

    [Fact]
    public void SequenceIndexTypes_ReportPythonShapedTexts()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from collections import deque, namedtuple

vals = []
try:
    [1]["a"]
except TypeError as err:
    vals.append(err.message)
try:
    [1][1.5]
except TypeError as err:
    vals.append(err.message)
try:
    (1,)["a"]
except TypeError as err:
    vals.append(err.message)
try:
    "ab"["a"]
except TypeError as err:
    vals.append(err.message)
try:
    deque(["a"])["x"]
except TypeError as err:
    vals.append(err.message)
try:
    [1].pop("x")
except TypeError as err:
    vals.append(err.message)
try:
    items = [1]
    del items["x"]
except TypeError as err:
    vals.append(err.message)
try:
    items = [1]
    items["x"] = 2
except TypeError as err:
    vals.append(err.message)
Point = namedtuple("Point", ["x", "y"])
try:
    Point(1, 2)["x"]
except TypeError as err:
    vals.append(err.message)
vals.append(str([1, 2][True]))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("list indices must be integers or slices, not str|list indices must be integers or slices, not float|tuple indices must be integers or slices, not str|string indices must be integers, not 'str'|sequence index must be integer, not 'str'|'str' object cannot be interpreted as an integer|list indices must be integers or slices, not str|list indices must be integers or slices, not str|tuple indices must be integers or slices, not str|2", host.ReadText("/out.txt"));
    }

    [Fact]
    public void SequenceIndexOutOfRange_ReportPythonShapedTexts()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
from collections import deque

vals = []
try:
    [1][5]
except IndexError as err:
    vals.append(err.message)
try:
    (1,)[5]
except IndexError as err:
    vals.append(err.message)
try:
    "ab"[5]
except IndexError as err:
    vals.append(err.message)
try:
    [1].pop(5)
except IndexError as err:
    vals.append(err.message)
try:
    items = [1]
    del items[5]
except IndexError as err:
    vals.append(err.message)
try:
    items = [1]
    items[5] = 2
except IndexError as err:
    vals.append(err.message)
try:
    [1][10**30]
except IndexError as err:
    vals.append(err.message)
try:
    [1].pop(10**30)
except OverflowError as err:
    vals.append(err.message)
try:
    deque([1])[5]
except IndexError as err:
    vals.append(err.message)
try:
    queue = deque([1])
    del queue[5]
except IndexError as err:
    vals.append(err.message)
try:
    queue = deque([1])
    queue[5] = 2
except IndexError as err:
    vals.append(err.message)
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("list index out of range|tuple index out of range|string index out of range|pop index out of range|list assignment index out of range|list assignment index out of range|cannot fit 'int' into an index-sized integer|Python int too large to convert to C ssize_t|deque index out of range|deque index out of range|deque index out of range", host.ReadText("/out.txt"));
    }

    [Fact]
    public void BytesIndexFailures_ReportPythonShapedTexts()
    {
        var host = new MockLythonHost();
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
vals = []
try:
    b"ab"["x"]
except TypeError as err:
    vals.append(err.message)
try:
    b"ab"[5]
except IndexError as err:
    vals.append(err.message)
try:
    b"ab"[10**30]
except IndexError as err:
    vals.append(err.message)
try:
    data = b"ab"
    del data[0]
except TypeError as err:
    vals.append(err.message)
try:
    data = b"ab"
    data[0] = 65
except TypeError as err:
    vals.append(err.message)
vals.append(str(b"ab"[0]))
vals.append(str(b"ab"[-1]))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(vals))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("byte indices must be integers or slices, not str|index out of range|cannot fit 'int' into an index-sized integer|'bytes' object doesn't support item deletion|'bytes' object does not support item assignment|97|98", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ListRepetitionAndAugmentedRepetition_ArePythonShaped()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
items = [0] * 3
left = 2 * [1, 2]
empty = [9] * 0
negative = [9] * -2
alias = ["x"]
same = alias
alias *= 3
__lython_file = open("/out.txt", "w")
__lython_file.write(str(items) + "|" + str(left) + "|" + str(empty) + "|" + str(negative) + "|" + str(alias) + "|" + str(same is alias))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("[0, 0, 0]|[1, 2, 1, 2]|[]|[]|['x', 'x', 'x']|True", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ListSliceAssignmentAndDeletion_MatchOrdinaryPythonCases()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
items = [0, 1, 2, 3, 4]
items[1:3] = ["a", "b", "c"]
items[:1] = []
items[4:4] = ["x"]
first = str(items)

items = [0, 1, 2, 3, 4, 5]
items[1:5:2] = [10, 30]
del items[::2]
second = str(items)

items = [1, 2, 3]
items[10:1] = [9]
third = str(items)

__lython_file = open("/out.txt", "w")
__lython_file.write(first + "|" + second + "|" + third)
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("['a', 'b', 'c', 3, 'x', 4]|[10, 30, 5]|[1, 2, 3, 9]", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ListSliceAssignment_RejectsMismatchedExtendedSliceLength()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
replacement = []
replacement.append(9)
items = [0, 1, 2, 3]
items[::2] = replacement
""",
            new MockLythonHost());

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Equal("ValueError", result.Failure?.ExceptionType);
        Assert.Contains("extended slice", result.Failure?.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ListAndTupleOrdering_AreLexicographic()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
rows = [(2, "b"), (1, "a"), (2, "a")]
values = []
values.append(str([1, 2] < [1, 3]))
values.append(str([1, 2, 0] > [1, 2]))
values.append(str((1, "a") < (2, "a")))
values.append(str(sorted(rows)))
__lython_file = open("/out.txt", "w")
__lython_file.write("|".join(values))
__lython_file.close()
""",
            host);

        Assert.True(result.Success, DescribeFailure(result));
        Assert.Equal("True|True|True|[(1, 'a'), (2, 'a'), (2, 'b')]", host.ReadText("/out.txt"));
    }

    [Fact]
    public void ListStaticDiagnostics_CoverNewMemberContracts()
    {
        var host = new MockLythonHost();

        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
a = [3, 1, 2]
a.insert("0", 1)
b = [3, 1, 2]
b.pop("0")
c = [3, 1, 2]
c.index(1, "0")
d = [3, 1, 2]
d.sort(key=None)
e = [3, 1, 2]
e.sort(reverse="yes")
f = [3, 1, 2]
f.sort(1)
g = [0, 1, 2, 3]
g[::2] = [9]
__lython_file = open("/out.txt", "w")
__lython_file.write("side effect")
__lython_file.close()
""",
            host);

        Assert.False(result.Success);
        Assert.Null(result.Failure);
        Assert.Contains(result.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("insert", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("pop", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("index", StringComparison.Ordinal));
        // R13: invalid sort keys fail only at runtime when actually called, so no LA3034 here.
        Assert.Contains(result.Diagnostics, d => d.Code == "LA3123" && d.Message.Contains("keyword-only", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == "LA3158" && d.Message.Contains("Extended slice assignment", StringComparison.Ordinal));
        Assert.False(host.Exists("/out.txt"));
    }

    private static string DescribeFailure(LythonExecutionResult result)
        => result.Failure?.Message ??
           string.Join(Environment.NewLine, result.Diagnostics.Select(d => $"{d.Code}: {d.Message}"));
    [Fact]
    public void RepetitionAcceptsBooleansAsCounts()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
results = [str([1, 2] * False), str([1, 2] * True), str(2 * True), str("ab" * True), str([1, 2] * 2)]
return "|".join(results)
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("[]|[1, 2]|2|ab|[1, 2, 1, 2]", result.ReturnValue);
    }
    [Fact]
    public void ElementIndexingAcceptsBooleans()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
items = [10, 20, 30]
first = items[False]
second = items[True]
popped = items.pop(True)
return str(first) + "|" + str(second) + "|" + str(popped) + "|" + str(items)
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("10|20|20|[10, 30]", result.ReturnValue);
    }
    [Fact]
    public void OversizedIntegersWorkLazilyButRepetitionFailsExplicitly()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            """
big = 10**10000
digits = len(str(big))
r = range(10**30)
indexed = r[10**29]
try:
    [0] * 10**12
    outcome = "no-error"
except Exception:
    outcome = "caught"
return "|".join([str(digits), str(indexed), outcome])
""",
            new MockLythonHost());

        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("10001|100000000000000000000000000000|caught", result.ReturnValue);
    }
    [Fact]
    public async Task SequenceComparisonDundersAdvanceLikeCpython()
    {
        // list slots take lists only and tuple slots take tuple-likes (namedtuples included), computing through the shared recursive cores and declining everything else with NotImplemented on every dunder, ordering included, exactly like CPython.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
def call2(f, a, b):
    return f(a, b)
results = []
results.append(str([1, 2].__eq__([1, 2])))
results.append(str([1, 2].__ne__([1])))
results.append(str([1, 2].__lt__([1, 3])))
results.append(str([1, 2].__le__([1, 2])))
results.append(str([1, 2].__gt__([1])))
results.append(str([1, 2].__ge__([2, 0])))
results.append(str([1, 2].__eq__((1, 2))))
results.append(str([1, 2].__lt__((1, 3))))
results.append(str([1, 2].__eq__("12")))
results.append(str([1, 2].__eq__(None)))
results.append(str([[1], [2]].__eq__([[1], [2]])))
results.append(str([1, [2, 3]].__lt__([1, [2, 4]])))
results.append(str((1, 2).__eq__((1, 2))))
results.append(str((1, 2).__ne__((1,))))
results.append(str((1, 2).__lt__((1, 3))))
results.append(str((1,).__ge__((1,))))
results.append(str((1, 2).__eq__([1, 2])))
results.append(str((1, 2).__lt__([1, 3])))
from collections import namedtuple
P = namedtuple("P", ["x", "y"])
results.append(str((1, 2).__eq__(P(1, 2))))
results.append(str(P(1, 2).__eq__((1, 2))))
results.append(str(P(1, 2).__lt__(P(1, 3))))
try:
    (1,).__lt__(("a",))
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
try:
    [1].__lt__([None])
except TypeError as e:
    results.append(type(e).__name__)
    results.append(str(e))
results.append(str([].__eq__([])))
results.append(str(().__eq__(())))
for (f, a, b) in [([1].__eq__, 1, 2), ([1].__ne__, 1, 2), ([1].__lt__, 1, 2), ([1].__le__, 1, 2), ([1].__gt__, 1, 2), ([1].__ge__, 1, 2), ((1,).__eq__, 1, 2), ((1,).__ne__, 1, 2), ((1,).__lt__, 1, 2), ((1,).__le__, 1, 2), ((1,).__gt__, 1, 2), ((1,).__ge__, 1, 2)]:
    try:
        call2(f, a, b)
    except TypeError as e:
        results.append(type(e).__name__)
        results.append(str(e))
results.append(str(hasattr([1], "__eq__")))
results.append(str(hasattr((1,), "__lt__")))
results.append(str(hasattr([1], "__rlt__")))
results.append(str(hasattr((1,), "__req__")))
results.append(str(callable([1].__eq__)))
return results
""");
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "True",
            "True",
            "True",
            "True",
            "True",
            "False",
            "NotImplemented",
            "NotImplemented",
            "NotImplemented",
            "NotImplemented",
            "True",
            "True",
            "True",
            "True",
            "True",
            "True",
            "NotImplemented",
            "NotImplemented",
            "True",
            "True",
            "True",
            "TypeError",
            "'<' not supported between instances of 'int' and 'str'",
            "TypeError",
            "'<' not supported between instances of 'int' and 'NoneType'",
            "True",
            "True",
            "TypeError",
            "Method 'list.__eq__' received too many positional arguments.",
            "TypeError",
            "Method 'list.__ne__' received too many positional arguments.",
            "TypeError",
            "Method 'list.__lt__' received too many positional arguments.",
            "TypeError",
            "Method 'list.__le__' received too many positional arguments.",
            "TypeError",
            "Method 'list.__gt__' received too many positional arguments.",
            "TypeError",
            "Method 'list.__ge__' received too many positional arguments.",
            "TypeError",
            "Method 'tuple.__eq__' received too many positional arguments.",
            "TypeError",
            "Method 'tuple.__ne__' received too many positional arguments.",
            "TypeError",
            "Method 'tuple.__lt__' received too many positional arguments.",
            "TypeError",
            "Method 'tuple.__le__' received too many positional arguments.",
            "TypeError",
            "Method 'tuple.__gt__' received too many positional arguments.",
            "TypeError",
            "Method 'tuple.__ge__' received too many positional arguments.",
            "True",
            "True",
            "False",
            "False",
            "True",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
    [Fact]
    public async Task SequenceReversedDundersAdvanceLikeCpython()
    {
        // list, deque and range __reversed__ members build the same iterators as the reversed builtin, exactly like CPython.
        var script = new LythonEngine(Utf8RegexProvider.Instance).Compile("""
def call1(f, a):
    return f(a)
results = []
l = [1, 2, 3]
results.append(str(list(l.__reversed__())))
results.append(str(list([].__reversed__())))
results.append(str(next([1, 2].__reversed__())))
from collections import deque
dq = deque([1, 2, 3])
results.append(str(list(dq.__reversed__())))
results.append(str(list(deque().__reversed__())))
results.append(str(list(range(5).__reversed__())))
results.append(str(list(range(0).__reversed__())))
results.append(str(list(range(0, 10, 3).__reversed__())))
results.append(str(list([1, 2].__reversed__()) == list(reversed([1, 2]))))
results.append(str(list(range(4).__reversed__()) == list(reversed(range(4)))))
for f in [[1].__reversed__, deque([1]).__reversed__, range(3).__reversed__]:
    try:
        call1(f, 1)
    except TypeError as e:
        results.append(type(e).__name__)
        results.append(str(e))
results.append(str(hasattr([1], "__reversed__")))
results.append(str(hasattr(range(3), "__reversed__")))
results.append(str(hasattr((1,), "__reversed__")))
results.append(str(hasattr("ab", "__reversed__")))
results.append(str(hasattr(deque([1]), "__reversed__")))
return results
""");
        Assert.True(script.IsValid);
        var expected = new List<object?>
        {
            "[3, 2, 1]",
            "[]",
            "2",
            "[3, 2, 1]",
            "[]",
            "[4, 3, 2, 1, 0]",
            "[]",
            "[9, 6, 3, 0]",
            "True",
            "True",
            "TypeError",
            "list.__reversed__() expects no arguments.",
            "TypeError",
            "deque.__reversed__() expects no arguments.",
            "TypeError",
            "range.__reversed__() expects no arguments.",
            "True",
            "True",
            "False",
            "False",
            "True",
        };
        var sync = script.Run(new MockLythonHost());
        Assert.True(sync.Success, sync.Failure?.Message);
        Assert.Equal(expected, sync.ReturnValue);

        var asyncResult = await script.RunAsync(new MockLythonHost());
        Assert.True(asyncResult.Success, asyncResult.Failure?.Message);
        Assert.Equal(expected, asyncResult.ReturnValue);
    }
}
