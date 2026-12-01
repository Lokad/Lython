using System.Numerics;
using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Tests;

public sealed class PublicProjectionSubsystemTests
{
    [Fact]
    public void ByteProjectionCopiesBothStorageKindsIntoIndependentResultStorage()
    {
        var source = Enumerable.Range(0, 32771).Select(i => (byte)(i % 251)).ToArray();
        var empty = Array.Empty<byte>();
        var execution = new LythonMemoryBudget();
        using var executionOwner = execution.CreateScope();
        var governor = new MemoryGovernor(executionOwner);
        var input = new PyList([source, new PyBytes(source, governor), empty, new PyBytes(empty)]);
        var executionBytes = execution.ReservedBytes;
        var resultBudget = new LythonMemoryBudget();
        using (var resultOwner = resultBudget.CreateScope())
        {
            var projected = Assert.IsType<List<object?>>(PublicProjection.NormalizeValue(input, new ProjectionBudget(resultOwner)));
            var clrCopy = Assert.IsType<byte[]>(projected[0]);
            var runtimeCopy = Assert.IsType<byte[]>(projected[1]);
            Assert.Equal(source, clrCopy);
            Assert.Equal(source, runtimeCopy);
            Assert.NotSame(source, clrCopy);
            Assert.NotSame(clrCopy, runtimeCopy);
            clrCopy[16384] ^= 0xff;
            Assert.Equal(source[16384], runtimeCopy[16384]);
            Assert.NotSame(empty, projected[2]);
            Assert.NotSame(projected[2], projected[3]);
            Assert.Equal(executionBytes, execution.ReservedBytes);
            Assert.True(resultBudget.ReservedBytes >= 2L * source.Length);
        }
        Assert.Equal(0, resultBudget.ReservedBytes);
    }

    [Fact]
    public void ScalarAndNoneProjectionDoNotAllocateTraversalStorage()
    {
        var budget = new ProjectionBudget(owner: null);
        object input = new BigInteger(7);
        _ = PublicProjection.NormalizeValue(input, budget);
        _ = PublicProjection.NormalizeValue(PyNone.Instance, budget);

        object? number = null;
        object? none = input;
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 64; index++)
        {
            number = PublicProjection.NormalizeValue(input, budget);
            none = PublicProjection.NormalizeValue(PyNone.Instance, budget);
        }
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(input, number);
        Assert.Null(none);
        Assert.True(allocated < 1024, $"Scalar projection allocated {allocated} bytes.");
    }

    [Fact]
    public void Run_ProjectsRuntimeValuesToClrShapesAtEmbeddingBoundary()
    {
        var engine = new LythonEngine(Utf8RegexProvider.Instance);
        var host = new Harness.MockLythonHost();
        var script = engine.Compile("""
value = [1, (2, 3), {"name": "lokad", "items": [4]}]
return value
""");

        var result = script.Run(host);

        Assert.True(result.Success, result.Failure?.Message);
        var list = Assert.IsType<List<object?>>(result.ReturnValue);
        Assert.Equal(new BigInteger(1), list[0]);

        var tuple = Assert.IsType<object?[]>(list[1]);
        Assert.Equal(new BigInteger(2), tuple[0]);
        Assert.Equal(new BigInteger(3), tuple[1]);

        var dict = Assert.IsType<Dictionary<object, object?>>(list[2]);
        Assert.Equal("lokad", dict["name"]);
        var nested = Assert.IsType<List<object?>>(dict["items"]);
        Assert.Single(nested);
        Assert.Equal(new BigInteger(4), nested[0]);
    }

    [Fact]
    public void Run_ProjectsRuntimeNoneBackToClrNull()
    {
        var engine = new LythonEngine(Utf8RegexProvider.Instance);
        var host = new Harness.MockLythonHost();
        var script = engine.Compile("""
value = [None, {"x": None}]
return value
""");

        var result = script.Run(host);

        Assert.True(result.Success);
        var list = Assert.IsType<List<object?>>(result.ReturnValue);
        Assert.Null(list[0]);
        var dict = Assert.IsType<Dictionary<object, object?>>(list[1]);
        Assert.Null(dict["x"]);
    }

    [Fact]
    public void PublicProjection_NormalizesRuntimeValuesWithoutLeakingRuntimeContainers()
    {
        var runtimeDict = new PyDict();
        runtimeDict.SetItem(PyString.FromString("name"), PyString.FromString("lokad"));

        var runtime = new PyList(
        [
            new PyTuple([new BigInteger(1), PyNone.Instance]),
            new PySet([PyString.FromString("x")]),
            runtimeDict,
        ]);

        var projected = Assert.IsType<List<object?>>(PublicProjection.NormalizeValue(runtime));

        var tuple = Assert.IsType<object?[]>(projected[0]);
        Assert.Equal(new BigInteger(1), tuple[0]);
        Assert.Null(tuple[1]);

        var set = Assert.IsType<HashSet<object?>>(projected[1]);
        Assert.Contains("x", set);

        var projectedDict = Assert.IsType<Dictionary<object, object?>>(projected[2]);
        Assert.Equal("lokad", projectedDict["name"]);
    }

    [Fact]
    public void PublicProjection_RejectsDictionaryKeysThatProjectToNull()
    {
        var dict = new PyDict();
        dict.SetItem(PyNone.Instance, PyString.FromString("value"));

        var ex = Assert.Throws<ProjectionException>(() => PublicProjection.NormalizeValue(dict));

        Assert.Contains("None dictionary keys", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicProjection_RejectsUnsupportedObjectsWithoutClrTypeNames()
    {
        var ex = Assert.Throws<ProjectionException>(() => PublicProjection.NormalizeValue(new object()));

        Assert.Contains("unsupported runtime value", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Object", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("System.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Run_ReturningInternalRuntimeObjectFailsProjectionWithoutClrLeakage()
    {
        var result = new LythonEngine(Utf8RegexProvider.Instance).Run(
            "import sys\nreturn sys\n",
            new Harness.MockLythonHost());

        Assert.False(result.Success);
        Assert.Equal("ProjectionError", result.Failure?.ExceptionType);
        var message = result.Failure.RequireNotNull().Message;
        Assert.Contains("unsupported runtime value", message, StringComparison.Ordinal);
        Assert.DoesNotContain("Lokad.", message, StringComparison.Ordinal);
        Assert.DoesNotContain("System.", message, StringComparison.Ordinal);
        Assert.DoesNotContain("SysModule", message, StringComparison.Ordinal);
        Assert.Null(result.ReturnValue);
    }

    [Fact]
    public void PublicProjection_ProjectsCaptureTuplesInsideOrdinaryLists()
    {
        var matches = new PyList([new PyTuple([PyString.FromString("a"), PyString.Empty])]);

        var projected = Assert.IsType<List<object?>>(PublicProjection.NormalizeValue(matches));

        var captures = Assert.IsType<object?[]>(Assert.Single(projected));
        Assert.Equal(new object?[] { "a", "" }, captures);
    }

    [Fact]
    public void PublicProjection_ProjectsDateTimeRuntimeValuesToClrShapes()
    {
        var naiveDateTime = new PyDateTime(new DateTime(2026, 4, 28, 10, 11, 12, 130));
        Assert.IsType<DateTime>(PublicProjection.ProjectDateTime(naiveDateTime));

        var runtime = new PyList([
            new PyTimedelta(TimeSpan.FromDays(2) + TimeSpan.FromSeconds(3)),
            new PyDate(new DateOnly(2026, 4, 28)),
            new PyTime(new TimeOnly(10, 11, 12, 130)),
            new PyTime(new TimeOnly(10, 11, 12, 130), PyTimezone.Utc),
            naiveDateTime,
            new PyDateTime(new DateTime(2026, 4, 28, 10, 11, 12, 130), PyTimezone.Utc),
            PyTimezone.Utc,
        ]);

        var values = Assert.IsType<List<object?>>(PublicProjection.NormalizeValue(runtime));

        Assert.Equal(TimeSpan.FromDays(2) + TimeSpan.FromSeconds(3), Assert.IsType<TimeSpan>(values[0]));
        Assert.Equal(new DateOnly(2026, 4, 28), Assert.IsType<DateOnly>(values[1]));
        Assert.Equal(new TimeOnly(10, 11, 12, 130), Assert.IsType<TimeOnly>(values[2]));

        var awareTime = Assert.IsType<DateTimeOffset>(values[3]);
        Assert.Equal(new TimeSpan(10, 11, 12) + TimeSpan.FromMilliseconds(130), awareTime.TimeOfDay);
        Assert.Equal(1300000, awareTime.TimeOfDay.Ticks % TimeSpan.TicksPerSecond);
        Assert.Equal(TimeSpan.Zero, awareTime.Offset);

        Assert.Equal(
            new DateTime(2026, 4, 28, 10, 11, 12, 130).AddTicks(0),
            Assert.IsType<DateTime>(values[4]));

        var awareDateTime = Assert.IsType<DateTimeOffset>(values[5]);
        Assert.Equal(new DateTimeOffset(2026, 4, 28, 10, 11, 12, 130, TimeSpan.Zero).AddTicks(0), awareDateTime);
        Assert.Equal(TimeSpan.Zero, Assert.IsType<TimeSpan>(values[6]));
    }

    [Fact]
    public void PublicProjection_OptionalProjectionBudgetFailsDistinctly()
    {
        var runtime = new PyList([
            PyString.FromString(new string('a', 64)),
            PyString.FromString(new string('b', 64)),
        ]);

        var ex = Assert.Throws<ProjectionException>(() => PublicProjection.NormalizeValue(runtime, new ProjectionBudget(new LythonMemoryBudget(128))));

        Assert.Contains("shared memory budget exceeded during projection", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicProjection_ChargesAstralTextAtUtf16Width()
    {
        var emoji = char.ConvertFromUtf32(0x1F600);
        var text = PyString.FromString(emoji);

        // One astral rune decodes to a UTF-16 surrogate pair, so the CLR
        // payload needs 32 + 2 * 2 bytes; the old rune-based estimate held 34.
        Assert.Throws<ProjectionException>(() => PublicProjection.ProjectString(text, new ProjectionBudget(new LythonMemoryBudget(34))));
        Assert.Equal(emoji, PublicProjection.ProjectString(text, new ProjectionBudget(new LythonMemoryBudget(36))));

        var path = new PyPath(text);
        Assert.Throws<ProjectionException>(() => PublicProjection.NormalizeValue(path, new ProjectionBudget(new LythonMemoryBudget(34))));
        Assert.Equal(emoji, PublicProjection.NormalizeValue(path, new ProjectionBudget(new LythonMemoryBudget(36))));
    }
}
