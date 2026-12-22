using System.Collections.Frozen;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private enum BuiltinModuleCapability
    {
        None,
        Subprocess,
    }

    private sealed record BuiltinModuleRegistration(
        Func<ExecutionContext, PyModule> Resolve,
        BuiltinModuleCapability RequiredCapability);

    private static class BuiltinModuleCatalog
    {
        private static readonly FrozenDictionary<string, BuiltinModuleRegistration> Registrations =
            new Dictionary<string, BuiltinModuleRegistration>(StringComparer.Ordinal)
            {
                ["__future__"] = Module(static _ => FutureModule.Instance),
                ["builtins"] = Module(static context => new BuiltinsModule(context)),
                ["base64"] = Module(static _ => Base64Module.Instance),
                ["binascii"] = Module(static _ => BinasciiModule.Instance),
                ["sys"] = Module(static context => new SysModule(context)),
                ["argparse"] = Module(static _ => ArgparseModule.Instance),
                ["dataclasses"] = Module(static _ => DataclassesModule.Instance),
                ["typing"] = Module(static _ => TypingModule.Instance),
                ["pathlib"] = Module(static _ => PathlibModule.Instance),
                ["pkgutil"] = Module(static _ => PkgutilModule.Instance),
                ["collections"] = Module(static _ => CollectionsModule.Instance),
                ["collections.abc"] = Module(static _ => CollectionsAbcModule.Instance),
                ["itertools"] = Module(static _ => ItertoolsModule.Instance),
                ["os"] = Module(static _ => OsModule.Instance),
                ["os.path"] = Module(static _ => OsPathModule.Instance),
                ["glob"] = Module(static _ => GlobModule.Instance),
                ["gzip"] = Module(static _ => GzipModule.Instance),
                ["zlib"] = Module(static _ => ZlibModule.Instance),
                ["struct"] = Module(static _ => StructModule.Instance),
                ["xml"] = Module(static _ => XmlModule.Instance),
                ["xml.etree"] = Module(static _ => XmlModule.Etree),
                ["xml.etree.ElementTree"] = Module(static _ => ElementTreeModule.Instance),
                ["hashlib"] = Module(static _ => new HashlibModule()),
                ["importlib"] = Module(static _ => ImportlibModule.Instance),
                ["importlib.util"] = Module(static _ => ImportlibUtilModule.Instance),
                ["decimal"] = Module(static context => context.State.DecimalModule ??= new DecimalModule(context)),
                ["math"] = Module(static _ => MathModule.Instance),
                ["datetime"] = Module(static _ => DatetimeModule.Instance),
                ["statistics"] = Module(static context => new StatisticsModule(context)),
                ["time"] = Module(static _ => TimeModule.Instance),
                ["random"] = Module(static context => new RandomModule(context.State.RandomState)),
                ["copy"] = Module(static _ => new CopyModule()),
                ["operator"] = Module(static _ => OperatorModule.Instance),
                ["openpyxl"] = Module(static _ => OpenPyxlModule.Instance),
                ["openpyxl.reader"] = Module(static _ => OpenPyxlReaderModule.Instance),
                ["openpyxl.reader.excel"] = Module(static _ => OpenPyxlReaderExcelModule.Instance),
                ["openpyxl.utils"] = Module(static _ => OpenPyxlUtilsModule.Instance),
                ["openpyxl.utils.cell"] = Module(static _ => OpenPyxlUtilsCellModule.Instance),
                ["openpyxl.utils.exceptions"] = Module(static _ => OpenPyxlUtilsExceptionsModule.Instance),
                ["openpyxl.workbook"] = Module(static _ => OpenPyxlWorkbookModule.Instance),
                ["openpyxl.cell"] = Module(static _ => OpenPyxlCellModule.Instance),
                ["openpyxl.cell.cell"] = Module(static _ => OpenPyxlCellCellModule.Instance),
                ["openpyxl.styles"] = Module(static _ => OpenPyxlStylesModule.Instance),
                ["openpyxl.styles.colors"] = Module(static _ => OpenPyxlStylesColorsModule.Instance),
                ["openpyxl.comments"] = Module(static _ => OpenPyxlCommentsModule.Instance),
                ["openpyxl.chart"] = Module(static _ => OpenPyxlChartModule.Instance),
                ["openpyxl.worksheet"] = Module(static _ => OpenPyxlWorksheetModule.Instance),
                ["openpyxl.worksheet.worksheet"] = Module(static _ => OpenPyxlWorksheetWorksheetModule.Instance),
                ["openpyxl.worksheet.table"] = Module(static _ => OpenPyxlWorksheetTableModule.Instance),
                ["openpyxl.worksheet.datavalidation"] = Module(static _ => OpenPyxlWorksheetDataValidationModule.Instance),
                ["openpyxl.drawing"] = Module(static _ => OpenPyxlDrawingModule.Instance),
                ["openpyxl.drawing.image"] = Module(static _ => OpenPyxlDrawingImageModule.Instance),
                ["functools"] = Module(static _ => FunctoolsModule.Instance),
                ["re"] = Module(static _ => ReModule.Instance),
                ["shlex"] = Module(static _ => ShlexModule.Instance),
                ["shutil"] = Module(static _ => ShutilModule.Instance),
                ["filecmp"] = Module(static _ => FilecmpModule.Instance),
                ["fnmatch"] = Module(static _ => FnMatchModule.Instance),
                ["difflib"] = Module(static context => new DifflibModule(context)),
                ["io"] = Module(static _ => IoModule.Instance),
                ["textwrap"] = Module(static _ => TextwrapModule.Instance),
                ["html"] = Module(static _ => HtmlModule.Instance),
                ["unicodedata"] = Module(static _ => UnicodeDataModule.Instance),
                ["unittest"] = Module(static context => new UnitTestModule(context)),
                ["urllib"] = Module(static _ => UrllibModule.Instance),
                ["urllib.parse"] = Module(static _ => UrllibParseModule.Instance),
                ["json"] = Module(static _ => JsonModule.Instance),
                ["csv"] = Module(static _ => CsvModule.Instance),
                ["subprocess"] = Module(static _ => SubprocessModule.Instance, BuiltinModuleCapability.Subprocess),
                ["zipfile"] = Module(static _ => ZipModule.Instance),
            }.ToFrozenDictionary(StringComparer.Ordinal);

        private static readonly string[] KnownNames = Registrations.Keys.Order(StringComparer.Ordinal).ToArray();
        private static readonly string[] CapabilityFreeNames = KnownNames
            .Where(static name => Registrations[name].RequiredCapability == BuiltinModuleCapability.None)
            .ToArray();

        public static IReadOnlyList<string> Names => KnownNames;

        public static IReadOnlyList<string> GetDiscoverableNames(ExecutionContext context)
            => context.State.AllowedBuiltinModules is null
                ? context.Host.SubprocessRunner is null ? CapabilityFreeNames : KnownNames
                : KnownNames.Where(name => IsDiscoverable(name, context)).ToArray();

        public static bool IsPackage(string moduleName, IReadOnlyList<string> discoverableNames)
        {
            foreach (var candidate in discoverableNames)
            {
                if (candidate.Length > moduleName.Length && candidate[moduleName.Length] == '.' &&
                    candidate.AsSpan(0, moduleName.Length).SequenceEqual(moduleName))
                    return true;
            }
            return false;
        }

        public static bool IsKnown(string moduleName) => Registrations.ContainsKey(moduleName);

        public static bool HasUnavailableCapability(string moduleName, ExecutionContext context)
            => Registrations.TryGetValue(moduleName, out var registration) &&
                registration.RequiredCapability == BuiltinModuleCapability.Subprocess && context.Host.SubprocessRunner is null;

        public static bool IsDenied(string moduleName, ExecutionContext context)
            => GetDeniedName(moduleName, context) is not null;

        public static string? GetDeniedName(string moduleName, ExecutionContext context)
        {
            if (context.State.AllowedBuiltinModules is not { } grants) return null;
            if (IsKnown(moduleName) && !grants.Contains(moduleName)) return moduleName;
            for (var dot = moduleName.IndexOf('.'); dot >= 0; dot = moduleName.IndexOf('.', dot + 1))
            {
                var parent = moduleName[..dot];
                if (IsKnown(parent) && !grants.Contains(parent)) return parent;
            }
            return null;
        }

        public static bool IsDiscoverable(string moduleName, ExecutionContext context)
            => Registrations.TryGetValue(moduleName, out var registration) &&
                !IsDenied(moduleName, context) &&
                (registration.RequiredCapability == BuiltinModuleCapability.None || context.Host.SubprocessRunner is not null);

        public static PyModule? Resolve(string moduleName, ExecutionContext context)
            => IsDiscoverable(moduleName, context) ? Registrations[moduleName].Resolve(context) : null;

        // Type metadata is not import execution. Existing native values retain
        // their defining classes even if sys.modules is edited or a grant ends.
        internal static object? ResolveType(string moduleName, string memberName, ExecutionContext context)
        {
            if (moduleName == "random" && memberName == "Random") return RandomModule.RandomType;
            if (moduleName == "unittest" && memberName == "SkipTest") return UnitTestModule.SkipTest;
            return Registrations.TryGetValue(moduleName, out var registration) &&
                registration.Resolve(context).TryGetCachedMember(memberName, out var value) ? value : null;
        }

        private static BuiltinModuleRegistration Module(
            Func<ExecutionContext, PyModule> resolve,
            BuiltinModuleCapability requiredCapability)
            => new(resolve, requiredCapability);

        private static BuiltinModuleRegistration Module(Func<ExecutionContext, PyModule> resolve)
            => Module(resolve, BuiltinModuleCapability.None);
    }

    internal static IReadOnlyList<string> GetKnownBuiltinModuleNames()
        => BuiltinModuleCatalog.Names;

    internal static IReadOnlySet<string>? SnapshotBuiltinModuleGrants(IReadOnlySet<string>? grants)
    {
        if (grants is null) return null;
        var snapshot = grants.ToFrozenSet(StringComparer.Ordinal);
        foreach (var name in snapshot)
        {
            if (name is null || !BuiltinModuleCatalog.IsKnown(name))
                throw new ArgumentException("AllowedBuiltinModules must contain supported canonical module names.", nameof(LythonRunOptions.AllowedBuiltinModules));
            for (var dot = name.IndexOf('.'); dot >= 0; dot = name.IndexOf('.', dot + 1))
            {
                var parent = name[..dot];
                if (BuiltinModuleCatalog.IsKnown(parent) && !snapshot.Contains(parent))
                    throw new ArgumentException("AllowedBuiltinModules must explicitly include registered dotted ancestors.", nameof(LythonRunOptions.AllowedBuiltinModules));
            }
        }
        return snapshot;
    }

    internal static void CheckBuiltinModuleGrant(string name, ExecutionContext context, LythonSourceSpan? span)
    {
        if (BuiltinModuleCatalog.GetDeniedName(name, context) is { } denied)
            throw RuntimeErrors.Attributed("ImportError", $"Built-in module '{denied}' is disabled by AllowedBuiltinModules.", span,
                LythonFailureReason.ModulePolicyDenied);
    }

    internal static bool IsDeniedBuiltinModule(string name, ExecutionContext context)
        => BuiltinModuleCatalog.IsDenied(name, context);
}
