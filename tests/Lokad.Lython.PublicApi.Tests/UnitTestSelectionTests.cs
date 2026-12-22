using Lokad.Lython.Tests.Harness;

namespace Lokad.Lython.PublicApi.Tests;

public sealed class UnitTestSelectionTests
{
    private const string Tests = """
        import unittest
        class Numbers(unittest.TestCase):
            def test_zero(self): print(__name__, "zero")
            def test_one(self): print(__name__, "one")
        if __name__ == "__main__":
            unittest.main()
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscoveryOnlyLoadsPermittedDirectTestFiles(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import unittest
            r = unittest.main(module=None, exit=False).result
            print(r.testsRun, r.wasSuccessful())
            """);
        foreach (var disable in new[] { false, true })
        {
            var sync = new MockLythonHost("/");
            var delayed = new DelayedLythonHost("/");
            foreach (var path in new[] { "/suite/test_z.py", "/suite/test_a.py", "/suite/test_denied.py",
                "/suite/test_bad-name.py", "/suite/helper.py", "/suite/test_dir/test_sub.py", "/test_outside.py" })
            {
                sync.SeedFile(path, Tests);
                delayed.SeedFile(path, Tests);
            }
            var options = new LythonRunOptions
            {
                SourcePath = "/suite/driver.py",
                Args = ["unittest", "-v"],
                AllowedBuiltinModules = new HashSet<string> { "unittest" },
                AllowedLocalModules = new HashSet<string> { "test_z", "test_a.py", "test_bad-name", "helper", "test_dir.test_sub", "test_outside" },
                DisableLocalModuleImports = disable
            };
            using var result = asynchronous ? await script.RunAsync(delayed, options) : script.Run(sync, options);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal(disable ? "0 True\n" : "test_a one\ntest_a zero\ntest_z one\ntest_z zero\n4 True\n", result.StandardOutput);
            Assert.Equal(disable ? 0 : 2, asynchronous ? delayed.ClosedFileCount : sync.ClosedFileCount);
            if (!disable) Assert.Contains("test_one (test_a.Numbers.test_one) ... ok", result.StandardError);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscoveryReportsShadowedFilesAndImportFailuresAlongsideIndependentCases(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import unittest
            r = unittest.main(module=None, argv=["unittest", "discover"], exit=False).result
            print(r.testsRun, len(r.errors), len(r.failures), len(r.skipped), r.wasSuccessful())
            """);
        var sync = new MockLythonHost("/");
        var delayed = new DelayedLythonHost("/");
        foreach (var seed in new Action<string, string>[] { sync.SeedFile, delayed.SeedFile })
        {
            seed("/test_a.py", "raise AssertionError('import failed')");
            seed("/test_b.py", Tests);
            seed("/test_b/__init__.py", Tests);
            seed("/test_c.py", "from unittest import SkipTest\nraise SkipTest('unavailable')");
            seed("/test_d.py", Tests);
        }
        var options = new LythonRunOptions { AllowedLocalModules = new HashSet<string> { "test_a", "test_b", "test_c", "test_d" } };
        using var result = asynchronous ? await script.RunAsync(delayed, options) : script.Run(sync, options);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("test_d one\ntest_d zero\n5 2 0 1 False\n", result.StandardOutput);
        Assert.Contains("ERROR: test_a", result.StandardError);
        Assert.Contains("AssertionError: import failed", result.StandardError);
        Assert.Contains("ERROR: test_b", result.StandardError);
        Assert.Contains("ImportError: import did not resolve to /test_b.py", result.StandardError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestedModulesClassesAndMethodsReportLoadErrorsAndContinue(bool asynchronous)
    {
        using var script = new LythonEngine().Compile("""
            import unittest
            args = ["driver", "test_ok.Numbers.test_zero", "missing", "test_ok.NoClass",
                    "test_denied", "test_error", "test_ok.Numbers", "test_ok"]
            r = unittest.main(module=None, exit=False, argv=args).result
            print(r.testsRun, len(r.errors), r.wasSuccessful())
            """);
        var sync = new MockLythonHost("/");
        var delayed = new DelayedLythonHost("/");
        foreach (var host in new Action<string, string>[] { sync.SeedFile, delayed.SeedFile })
        {
            host("/test_ok.py", Tests);
            host("/test_denied.py", Tests);
            host("/test_error.py", "raise RuntimeError('import failed')");
        }
        var options = new LythonRunOptions { AllowedLocalModules = new HashSet<string> { "test_ok", "test_error", "missing" } };
        using var result = asynchronous ? await script.RunAsync(delayed, options) : script.Run(sync, options);
        Assert.True(result.Success, result.Failure?.Message);
        Assert.Equal("test_ok zero\ntest_ok one\ntest_ok zero\ntest_ok one\ntest_ok zero\n9 4 False\n", result.StandardOutput);
        Assert.Equal(2, asynchronous ? delayed.ClosedFileCount : sync.ClosedFileCount);
        foreach (var message in new[] { "ERROR: missing", "ERROR: test_ok.NoClass", "ERROR: test_denied", "RuntimeError: import failed" })
            Assert.Contains(message, result.StandardError);
    }

    [Fact]
    public async Task MutableArgvExplicitOverrideAndInvalidOptions()
    {
        const string source = """
            import unittest, sys
            class Sample(unittest.TestCase):
                def test_a(self): print("a")
                def test_b(self): print("b")
            sys.argv.append("Sample.test_b")
            unittest.main(exit=False)
            unittest.main(argv=["x", "Sample.test_a"], exit=False)
            try:
                unittest.main(exit=False, argv=["x", "--unknown"])
            except SystemExit as error:
                print("bad option", error.code)
            try:
                unittest.main(exit=False, buffer=True)
            except TypeError:
                print("unsupported")
            """;
        using var script = new LythonEngine().Compile(source);
        foreach (var asynchronous in new[] { false, true })
        {
            var options = new LythonRunOptions { Args = ["test.py", "-v"] };
            var host = new MockLythonHost();
            using var result = asynchronous ? await script.RunAsync(host, options) : script.Run(host, options);
            Assert.True(result.Success, result.Failure?.Message);
            Assert.Equal("b\na\nbad option 2\nunsupported\n", result.StandardOutput);
            Assert.Contains("test_b (__main__.Sample.test_b) ... ok", result.StandardError);
            Assert.DoesNotContain("test_a", result.StandardError);
            Assert.Contains("--unknown", result.StandardError);
        }
    }
}
