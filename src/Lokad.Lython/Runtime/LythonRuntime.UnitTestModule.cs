using System.Text;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    // Ordinary guest functions and classes give assertions the same rich
    // comparison, exception, suspension and cleanup paths as the tests.
    private sealed class UnitTestModule : PyModule
    {
        private static readonly LythonSourceSpan Definition = new(0, 0, 1, 1);
        internal static readonly ExceptionTypeValue SkipTest = new(ModuleException("unittest", "SkipTest"));
        private readonly ExecutionContext _scope;

        internal UnitTestModule(ExecutionContext context) : base("unittest")
        {
            var governor = context.MemoryGovernor;
            var token = context.State.CancellationToken;
            context.CheckExecution(Definition);
            using var stream = typeof(UnitTestModule).Assembly.GetManifestResourceStream("Lokad.Lython.unittest.py")
                ?? throw new InvalidOperationException("Missing unittest library.");
            var estimate = RuntimeMemoryEstimates.EstimateCompilationBytes(checked((int)stream.Length));
            using var code = governor.ReserveTemporary(estimate, Definition);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var parsed = LythonFrontend.Compile(reader.ReadToEnd(), governor, cancellationToken: token);
            if (parsed.Script is null || parsed.Diagnostics.Count != 0)
                throw RuntimeErrors.CannotImportModule(Name, string.Join(" | ", parsed.Diagnostics), Definition);
            var executable = ExecutableScript.Compile(parsed.Script, token, governor);
            code.Commit(estimate);

            _scope = ExecutionContext.CreateModule(context, null, Name);
            _scope.MirrorLocalStores = true;
            _scope.Variables["SkipTest"] = SkipTest;
            _scope.Variables["_argv"] = context.State.Argv;
            _scope.Variables["_stderr"] = context.State.Stderr;
            _scope.Variables["_main_namespace"] = BuiltinCallable.Create("unittest._main_namespace",
                static (_, span, caller) => BuildGlobalsDictionary(caller.State.MainContext.RequireNotNull(), span), []);
            _scope.Variables["_load"] = BuiltinCallable.Create("unittest._load",
                static (args, span, caller) => Load(args, span, caller, false).GetAwaiter().GetResult(),
                static (args, span, caller) => Load(args, span, caller, true), ["name"]);
            _scope.Variables["_discover"] = BuiltinCallable.Create("unittest._discover",
                static (_, span, caller) => Discover(span, caller, false).GetAwaiter().GetResult(),
                static (_, span, caller) => Discover(span, caller, true), []);
            // Top-level code only defines the library. Host and user callbacks
            // run later in the caller's synchronous or asynchronous execution.
            ExecuteExecutableCodeObject(executable.EntryPoint, _scope);
        }

        private static async ValueTask<object> Load(object[] args, LythonSourceSpan span, ExecutionContext caller, bool asynchronous)
        {
            var main = caller.State.MainContext.RequireNotNull();
            if (args[0] is not PyString text || !PyStringOps.IsIdentifier(text, main, span))
                throw new LythonRuntimeException("ImportError", "Expected a simple test module name.", span);
            using var work = main.MemoryGovernor.ReserveTemporary(checked(512L + 32L * (text.ByteLength +
                (long)(main.SourcePath ?? main.Host.Cwd).Length)), span);
            var name = ResolveImportlibName(args, "unittest", span, main);
            return asynchronous ? await ResolveImportedModuleAsync(name, main, span).ConfigureAwait(false)
                : ResolveImportedModule(name, main, span);
        }

        private static async ValueTask<object> Discover(LythonSourceSpan span, ExecutionContext caller, bool asynchronous)
        {
            var main = caller.State.MainContext.RequireNotNull();
            var files = new PyDict(main.MemoryGovernor, span);
            if (main.State.DisableLocalModuleImports || main.State.AllowedLocalModules is not { Count: > 0 })
                return files;
            var directory = main.SourcePath is null ? main.Host.Cwd : PathOps.Parent(main.SourcePath);
            var entries = asynchronous ? await main.HostListDirAsync(directory, span).ConfigureAwait(false)
                : main.HostListDir(directory, span);
            foreach (var entry in entries)
            {
                main.CheckExecution(span);
                if (!entry.StartsWith("test", StringComparison.Ordinal) || !entry.EndsWith(".py", StringComparison.Ordinal))
                    continue;
                using var work = main.MemoryGovernor.ReserveTemporary(checked(512L + 32L * (entry.Length + (long)directory.Length)), span);
                var leaf = entry[..^3];
                var name = PyString.FromString(leaf);
                if (!PyStringOps.IsIdentifier(name, main, span)) continue;
                var path = PathOps.Combine(directory, entry);
                if (!IsLocalModuleImportAllowed(leaf, path, entry, main)) continue;
                var stat = asynchronous ? await main.HostStatAsync(path, span).ConfigureAwait(false) : main.HostStat(path, span);
                if (stat.IsFile)
                    files.SetStringItem(leaf, PyString.FromString(path, main.MemoryGovernor, span), main.MemoryGovernor, span);
            }
            return files;
        }

        public override bool TryGetMember(string name, [MaybeNullWhen(false)] out object value)
        {
            value = null;
            return !name.StartsWith('_') && _scope.Variables.TryGetValue(name, out value);
        }
    }
}
