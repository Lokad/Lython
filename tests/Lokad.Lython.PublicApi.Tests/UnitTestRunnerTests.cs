using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class UnitTestRunnerTests
{
    private const string Reading = """
        import unittest

        class ReadingTests(unittest.TestCase):
            def test_value(self):
                self.assertEqual(int(" 42 "), 42)

            def test_invalid(self):
                with self.assertRaises(ValueError):
                    int("missing")

        if __name__ == "__main__":
            unittest.main()
        """;

    public static IEnumerable<object[]> Suites()
    {
        yield return [Reading, 0, "Ran 2 tests", "..\n", "OK"];
        yield return ["import unittest\nunittest.main()", 5, "Ran 0 tests", "NO TESTS RAN", ""];
        yield return ["""
            import unittest
            class A(unittest.TestCase):
                def setUp(self): print("never")
                @unittest.skip
                def test_skip(self): self.fail()
                def runTest(self): self.fail()
            class B(unittest.TestCase):
                def runTest(self): self.assertTrue(True)
            unittest.main()
            """, 0, "Ran 2 tests", "s.\n", "OK (skipped=1)"];
        yield return ["""
            from unittest import TestCase, main, skip
            @skip("not today")
            class AllSkipped(TestCase):
                def setUp(self): print("never")
                def test_skip(self): self.fail()
            main()
            """, 0, "Ran 1 test", "s\n", "OK (skipped=1)"];
        yield return ["""
            import unittest
            class F(unittest.TestCase):
                def test_fail(self): self.fail("details")
            unittest.main()
            """, 1, "Ran 1 test", "FAIL: test_fail", "AssertionError: details"];
        yield return ["""
            import unittest
            class BrokenDisplay:
                def __repr__(self): raise ValueError("display failed")
            class F(unittest.TestCase):
                def test_mismatch(self): self.assertEqual(BrokenDisplay(), 3, "custom message")
            unittest.main()
            """, 1, "Ran 1 test", "FAIL: test_mismatch", "!= 3 : custom message"];
        yield return ["""
            import unittest
            class E(unittest.TestCase):
                def test_error(self): raise ValueError("unexpected")
            unittest.main()
            """, 1, "Ran 1 test", "ERROR: test_error", "ValueError: unexpected"];
    }

    [Theory]
    [MemberData(nameof(Suites))]
    public async Task GuestExitMatchesCpython(string source, int status, string count, string summary, string detail)
    {
        var (python, _) = SubprocessProbeRunner.RunIsolatedCpython(source);
        Assert.Equal(status, python.ExitCode);
        using var script = new LythonEngine().Compile(source);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            using var result = asynchronous ? await script.RunAsync(host) : script.Run(host);
            Assert.Equal("SystemExit", result.Failure?.ExceptionType);
            Assert.Equal(status, result.ExitCode);
            Assert.Empty(result.StandardOutput);
            foreach (var expected in new[] { count, summary, detail })
            {
                Assert.Contains(expected, python.StandardError.ReplaceLineEndings("\n"));
                Assert.Contains(expected, result.StandardError);
            }
        }
    }

    [Fact]
    public async Task ClassAndMethodOrderFixtureLifecycleAndResultsMatchCpython()
    {
        const string source = """
            from unittest import TestCase, main, skip
            class Z(TestCase):
                def setUp(self):
                    print("setup", self.id(), hasattr(self, "ran"))
                    self.ran = True
                    if self._testMethodName == "test_setup":
                        raise RuntimeError("before")
                def tearDown(self):
                    print("cleanup", self.id())
                    if self._testMethodName == "test_teardown":
                        raise RuntimeError("after")
                def test_teardown(self): self.fail("body")
                def test_z(self): print("continued")
                def test_fail(self): self.assertEqual(4, 5, "count")
                def test_setup(self): print("unreachable")
                @skip("disabled")
                def test_decorated(self): self.fail()
                def test_skip(self): self.skipTest("later")
                test_data = "non-callable"
            class A(Z):
                def test_another(self): print("child")
            program = main(exit=False, argv=["tests.py", "-v"])
            r = program.result
            print(r.testsRun, len(r.failures), len(r.errors), len(r.skipped), r.wasSuccessful())
            for case, reason in r.skipped:
                print(case.id(), reason)
            print(r.failures[0][0].id(), "AssertionError" in r.failures[0][1])
            """;
        var (python, _) = SubprocessProbeRunner.RunIsolatedCpython(source);
        Assert.True(python.ExitCode == 0, python.StandardError);
        using var script = new LythonEngine().Compile(source);
        Assert.True(script.IsValid, string.Join(" | ", script.Diagnostics));
        var budget = new LythonMemoryBudget(4 * 1024 * 1024);
        var options = new LythonRunOptions { MemoryBudget = budget, Args = ["tests.py", "--unrecognized"] };
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost();
            using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
            {
                Assert.True(result.Success, $"{result.Failure?.Message} at {result.Failure?.Span}");
                Assert.Equal(python.StandardOutput.ReplaceLineEndings("\n"), result.StandardOutput);
                Assert.Contains("13 4 4 4 False", result.StandardOutput);
                foreach (var marker in new[] { "test_another (__main__.A.test_another) ... ok", "AssertionError: 4 != 5 : count",
                    "RuntimeError: before", "RuntimeError: after", "skipped 'disabled'", "FAILED (failures=4, errors=4, skipped=4)" })
                {
                    Assert.Contains(marker, python.StandardError);
                    Assert.Contains(marker, result.StandardError);
                }
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }

    [Fact]
    public async Task ImportedTestsWaitForMainAndUseGuestArguments()
    {
        using var script = new LythonEngine().Compile("""
            from reading import ReadingTests
            import unittest
            print("imported")
            result = unittest.main(exit=False).result
            print(result.testsRun, result.wasSuccessful())
            """);
        foreach (var asynchronous in new[] { false, true })
        {
            var host = new MockLythonHost("/");
            host.SeedFile("/reading.py", Reading);
            var options = new LythonRunOptions
            {
                AllowedLocalModules = new HashSet<string> { "reading" },
                AllowedBuiltinModules = new HashSet<string> { "unittest" },
                Args = ["driver.py", "-v"]
            };
            using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("imported\n2 True\n", result.StandardOutput);
            Assert.StartsWith("test_invalid (reading.ReadingTests.test_invalid) ... ok\ntest_value (reading.ReadingTests.test_value) ... ok\n", result.StandardError);
        }
    }

    [Fact]
    public async Task RunnerAwaitsTestAndCannotSuppressCancelledHostRead()
    {
        using var script = new LythonEngine().Compile("""
            import unittest
            class Reader(unittest.TestCase):
                def test_a(self):
                    with open('/number') as f:
                        with self.assertRaises(BaseException):
                            int(f.read())
                    print("read")
                def test_b(self):
                    print("continued")
            result = unittest.main(exit=False).result
            assert result.wasSuccessful()
            """);
        var budget = new LythonMemoryBudget(4 * 1024 * 1024);
        foreach (var cancel in new[] { false, true })
        {
            var host = new DelayedLythonHost();
            host.SeedFile("/number", "not a number");
            var started = cancel ? host.PauseReadUntilCancellation("/number") : null;
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var options = new LythonRunOptions { CancellationToken = timeout.Token, MemoryBudget = budget };
            var pending = script.RunAsync(host, options);
            if (started is not null)
            {
                try
                {
                    await started.WaitAsync(timeout.Token);
                    Assert.False(pending.IsCompleted);
                }
                finally { timeout.Cancel(); }
            }
            using (var result = await pending)
            {
                if (cancel)
                {
                    Assert.Equal(LythonFailureReason.Cancelled, result.FailureAttribution?.Reason);
                    Assert.Empty(result.StandardOutput);
                }
                else
                {
                    Assert.True(result.Success, result.Failure?.Message + result.StandardError);
                    Assert.Equal("read\ncontinued\n", result.StandardOutput);
                }
                Assert.True(host.CompletedAsynchronously > 0);
                Assert.Equal(1, host.ClosedFileCount);
            }
            Assert.Equal(0, budget.ReservedBytes);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AssertionCannotSwallowRefusedStorage(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import unittest
            class Memory(unittest.TestCase):
                def test_admission(self):
                    with self.assertRaises(MemoryError):
                        raise MemoryError("ordinary")
                    print("before")
                    with self.assertRaises(MemoryError):
                        text = "x" * 8000000
                    print("suppressed")
                def test_other(self): print("continued")
            unittest.main(exit=False)
            """);
        var budget = new LythonMemoryBudget(4 * 1024 * 1024);
        var options = new LythonRunOptions { MemoryBudget = budget };
        var host = new MockLythonHost();
        using (var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options))
        {
            Assert.Equal(LythonFailureReason.SharedMemoryAllowance, result.FailureAttribution?.Reason);
            Assert.True(result.FailureAttribution?.Requested >= 8000000);
            Assert.Equal("before\n", result.StandardOutput);
            Assert.Empty(result.StandardError);
        }
        Assert.Equal(0, budget.ReservedBytes);
    }
}
