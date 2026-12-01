using System.Collections.Frozen;
using System.Text.Json;

namespace Lokad.Lython.Runtime.Text;

// Finite, immutable language data shared like other builtin literals. Guest
// output always copies these values into independently governed strings.
internal static partial class HtmlEntityData
{
    internal const string ResourceName = "Lokad.Lython.html5.json";
    private static readonly FrozenDictionary<string, PyString> Named = Load();
    internal static int NamedCount => Named.Count;

    internal static bool TryGetNamed(ReadOnlySpan<char> name, [MaybeNullWhen(false)] out PyString value)
        => Named.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(name, out value);

    private static FrozenDictionary<string, PyString> Load()
    {
        using var stream = typeof(HtmlEntityData).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException("Missing embedded HTML5 entity table.");
        using var document = JsonDocument.Parse(stream);
        var values = new Dictionary<string, PyString>(2231, StringComparer.Ordinal);
        foreach (var property in document.RootElement.EnumerateObject())
        {
            values.Add(property.Name, PyString.FromString(property.Value.GetString()!));
        }
        return values.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
