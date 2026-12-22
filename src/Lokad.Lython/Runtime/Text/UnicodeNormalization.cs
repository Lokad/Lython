using System.Text;
using Context = Lokad.Lython.Runtime.LythonRuntime.ExecutionContext;

namespace Lokad.Lython.Runtime.Text;

// UAX #15 over scalar UTF-8. Avoid the host's version-dependent normalizer,
// which can also be disabled entirely by invariant globalization.
internal static class UnicodeNormalization
{
    private const int SBase = 0xAC00, LBase = 0x1100, VBase = 0x1161, TBase = 0x11A7;
    private const int LCount = 19, VCount = 21, TCount = 28;
    private const int NCount = VCount * TCount, SCount = LCount * NCount;

    internal static object Apply(NormalizationForm form, PyString text, bool check, Context context, LythonSourceSpan span)
    {
        context.CheckExecution(span);
        if (PyStringOps.IsAscii(text, context, span)) return check ? true : text;
        var compose = form is NormalizationForm.FormC or NormalizationForm.FormKC;
        var compatibility = form is NormalizationForm.FormKC or NormalizationForm.FormKD;
        var mask = compatibility ? (compose ? 4 : 8) : (compose ? 1 : 2);
        var source = text.Utf8Span;
        var unchanged = true;
        var previousClass = 0;
        long count = 0;
        for (var index = 0; index < source.Length;)
        {
            if ((index & 1023) < 4) context.CheckExecution(span);
            Rune.DecodeFromUtf8(source[index..], out var rune, out var width);
            index += width;
            var cp = rune.Value;
            var mapping = UnicodeData.Lookup(cp);
            var syllable = (uint)(cp - SBase) < SCount;
            count += syllable ? ((cp - SBase) % TCount == 0 ? 2 : 3)
                : Math.Max(1, mapping.Decomposition(compatibility).Length);

            // Definite changes and out-of-order marks rule out normalization.
            // Potential second components require checking the whole sequence.
            if ((mapping.Flags & mask) != 0 || (syllable && !compose) ||
                (mapping.Combining != 0 && mapping.Combining < previousClass))
            {
                if (check) return false;
                unchanged = false;
            }
            if (compose && ((mapping.Flags & 16) != 0 || (uint)(cp - VBase) < VCount || (uint)(cp - TBase - 1) < TCount - 1))
                unchanged = false;
            previousClass = mapping.Combining;
        }
        if (unchanged) return check ? true : text;
        if (count > Array.MaxLength)
            throw new LythonRuntimeException("OverflowError", "Normalized sequence is too large.", span);

        // Only short, fixed-size scratch lives on the stack. Admit longer
        // expansions exactly, keeping them funded through result construction.
        using var scratch = context.MemoryGovernor.ReserveTemporary(count > 64 ? 32 + 4 * count : 0, span);
        context.CheckExecution(span);
        Span<int> values = count <= 64 ? stackalloc int[(int)count] : new int[(int)count];
        Decompose(source, values, compatibility, context, span);
        Order(values, context, span);
        if (compose) values = values[..Compose(values, context, span)];

        long size = 0;
        var same = true;
        for (var i = 0; i < values.Length; i++)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            if (same)
            {
                Rune.DecodeFromUtf8(source[(int)size..], out var original, out _);
                same = size < source.Length && original.Value == values[i];
                if (!same && check) return false;
            }
            size += new Rune(values[i]).Utf8SequenceLength;
        }
        same &= size == source.Length;
        if (check) return same;
        if (same) return text;
        if (size > Array.MaxLength)
            throw new LythonRuntimeException("OverflowError", "Normalized string is too large.", span);

        var charge = PyString.EstimateApproximateBytes((int)size);
        using var storage = context.MemoryGovernor.ReserveTemporary(charge, span);
        context.CheckExecution(span);
        var result = PyString.CreateReservedUtf8((int)size, context.MemoryGovernor);
        var output = result.UnpublishedUtf8;
        for (var i = 0; i < values.Length; i++)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            output = output[new Rune(values[i]).EncodeToUtf8(output)..];
        }
        context.CheckExecution(span);
        result.CompleteUnpublishedUtf8((int)size);
        storage.Commit(charge);
        return result;
    }

    private static void Decompose(ReadOnlySpan<byte> source, Span<int> values, bool compatibility, Context context, LythonSourceSpan span)
    {
        var offset = 0;
        while (!source.IsEmpty)
        {
            if ((source.Length & 1023) < 4) context.CheckExecution(span);
            Rune.DecodeFromUtf8(source, out var rune, out var width);
            source = source[width..];
            var syllable = rune.Value - SBase;
            if ((uint)syllable < SCount)
            {
                values[offset++] = LBase + syllable / NCount;
                values[offset++] = VBase + syllable % NCount / TCount;
                if (syllable % TCount != 0) values[offset++] = TBase + syllable % TCount;
                continue;
            }
            var expansion = UnicodeData.Lookup(rune.Value).Decomposition(compatibility);
            if (expansion.IsEmpty) values[offset++] = rune.Value;
            else
            {
                expansion.CopyTo(values[offset..]);
                offset += expansion.Length;
            }
        }
    }

    private static void Order(Span<int> values, Context context, LythonSourceSpan span)
    {
        var start = 0;
        var previous = 0;
        var ordered = true;
        for (var i = 0; i <= values.Length; ++i)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            var current = i < values.Length ? UnicodeData.Lookup(values[i]).Combining : 0;
            if (current == 0)
            {
                if (!ordered) SortMarks(values[start..i], context, span);
                start = i + 1;
                ordered = true;
            }
            else if (current < previous) ordered = false;
            previous = current;
        }
    }

    private static void SortMarks(Span<int> marks, Context context, LythonSourceSpan span)
    {
        // Stable insertion for common short clusters. Counting sort bounds
        // work linearly even for one very long run of reversed combining marks.
        if (marks.Length <= 16)
        {
            for (var i = 1; i < marks.Length; ++i)
            {
                var value = marks[i];
                var rank = UnicodeData.Lookup(value).Combining;
                var j = i;
                while (j > 0 && UnicodeData.Lookup(marks[j - 1]).Combining > rank)
                {
                    marks[j] = marks[j - 1];
                    --j;
                }
                marks[j] = value;
            }
            return;
        }

        Span<int> positions = stackalloc int[256];
        positions.Clear();
        for (var i = 0; i < marks.Length; ++i)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            ++positions[UnicodeData.Lookup(marks[i]).Combining];
        }
        for (var i = 1; i < positions.Length; ++i) positions[i] += positions[i - 1];
        using var scratch = context.MemoryGovernor.ReserveTemporary(32 + 4L * marks.Length, span);
        var sorted = new int[marks.Length];
        for (var i = marks.Length - 1; i >= 0; --i)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            sorted[--positions[UnicodeData.Lookup(marks[i]).Combining]] = marks[i];
        }
        for (var offset = 0; offset < marks.Length;)
        {
            context.CheckExecution(span);
            var length = Math.Min(4096, marks.Length - offset);
            sorted.AsSpan(offset, length).CopyTo(marks[offset..]);
            offset += length;
        }
    }

    private static int Compose(Span<int> values, Context context, LythonSourceSpan span)
    {
        var starter = -1;
        var written = 0;
        var previous = 0;
        for (var i = 0; i < values.Length; ++i)
        {
            if ((i & 1023) == 0) context.CheckExecution(span);
            var cp = values[i];
            var mapping = UnicodeData.Lookup(cp);
            if (starter >= 0 && (previous == 0 || previous < mapping.Combining))
            {
                var first = values[starter];
                var composed = 0;
                if ((uint)(first - LBase) < LCount && (uint)(cp - VBase) < VCount)
                    composed = SBase + ((first - LBase) * VCount + cp - VBase) * TCount;
                else if ((uint)(first - SBase) < SCount && (first - SBase) % TCount == 0 && (uint)(cp - TBase - 1) < TCount - 1)
                    composed = first + cp - TBase;
                else if ((mapping.Flags & 16) != 0)
                    composed = UnicodeData.Compose(first, cp);
                if (composed != 0)
                {
                    values[starter] = composed;
                    continue;
                }
            }
            if (mapping.Combining == 0) starter = written;
            previous = mapping.Combining;
            values[written++] = cp;
        }
        return written;
    }
}
