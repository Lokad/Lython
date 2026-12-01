using System.Runtime.CompilerServices;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    private sealed partial class JsonModule
    {
        private struct JsonDecodeFrame(object result, (PyDict.RecordKeys? Keys, bool PlainNames) expected,
            int position, bool isObject)
        {
            internal object Result = result;
            internal (PyDict.RecordKeys? Keys, bool PlainNames) Expected = expected;
            internal PyString? Key;
            internal int Position = position;
            internal bool IsObject = isObject;
            internal bool PlainNames = true;
        }

        // Shallow documents need no frame allocation. Deeper construction owns
        // admitted backing, transferred together with actual suspended callbacks.
        [InlineArray(4)]
        private struct JsonInlineFrames { private JsonDecodeFrame _first; }

        private struct JsonDecodeState(PyString input, JsonLoadOptions options,
            ExecutionContext context, LythonSourceSpan span, bool asynchronous)
        {
            internal readonly PyString Input = input;
            internal readonly JsonLoadOptions Options = options;
            internal readonly ExecutionContext Context = context;
            internal readonly LythonSourceSpan Span = span;
            internal readonly bool Asynchronous = asynchronous;
            internal JsonInlineFrames InlineFrames;
            internal JsonDecodeFrame[]? HeapFrames;
            internal MemoryGovernor.TemporaryMemoryReservation? Working;
            internal int Depth;
            internal bool AwaitingContainer;
        }

        private static Span<JsonDecodeFrame> JsonFrames(ref JsonDecodeState state)
            => state.HeapFrames is { } frames ? frames : state.InlineFrames;

        private static void ReleaseJsonFrames(ref JsonDecodeState state)
        {
            state.InlineFrames = default;
            state.HeapFrames = null;
            state.Depth = 0;
            state.Working?.Dispose();
            state.Working = null;
        }

        private static void PushJsonContainer(ref JsonDecodeState state, int opening, bool isObject)
        {
            var context = state.Context;
            context.CheckExecution(state.Span);
            if (state.Depth == JsonFrames(ref state).Length)
            {
                var old = state.HeapFrames;
                var frameCapacity = JsonFrames(ref state).Length;
                var next = (int)Math.Min(Array.MaxLength, 2L * frameCapacity);
                if (next == frameCapacity)
                    throw RuntimeErrors.Memory("JSON decoder frame storage exceeds supported capacity", state.Span);
                var bytes = checked(32L + 48L * next);
                if (state.Working is null)
                    state.Working = context.MemoryGovernor.ReserveTemporary(bytes, state.Span);
                else state.Working.Grow(bytes, state.Span);
                context.CheckExecution(state.Span);
                var replacement = new JsonDecodeFrame[next];
                var previous = JsonFrames(ref state);
                for (var offset = 0; offset < state.Depth;)
                {
                    context.CheckExecution(state.Span);
                    var count = Math.Min(256, state.Depth - offset);
                    previous.Slice(offset, count).CopyTo(replacement.AsSpan(offset, count));
                    offset += count;
                }
                state.HeapFrames = replacement;
                if (old is null) state.InlineFrames = default;
                else state.Working!.Shrink(checked(32L + 48L * old.Length));
            }

            var expected = isObject ? context.State.JsonRecordLayoutAtDepth(state.Depth) : default;
            var bytesView = state.Input.Utf8Span;
            var position = SkipJsonWhitespace(bytesView, opening + 1, context, state.Span);
            var hasContent = position < bytesView.Length && (isObject ? bytesView[position] == (byte)'"' : bytesView[position] != (byte)']');
            object result;
            if (isObject && state.Options.ObjectPairsHook is null)
                result = hasContent && expected.Keys is { } keys ? keys.CreateJsonRecord(context, state.Span)
                    : new PyDict(hasContent ? 4 : 0, context.MemoryGovernor, state.Span);
            else
                result = new PyList(hasContent ? PyList.InitialCapacity : 0, context.MemoryGovernor, state.Span);
            JsonFrames(ref state)[state.Depth++] = new(result, expected, position, isObject);
        }

        private static void AcceptJsonValue(ref JsonDecodeFrame frame, PyString? key, object value, int end,
            ref JsonDecodeState state)
        {
            AppendJsonContainerValue(frame.Result, key, value, state.Context, state.Span);
            frame.Position = NextJsonContainerToken(state.Input, end, frame.IsObject, state.Context, state.Span);
        }

        private static void AcceptPendingJsonValue(ref JsonDecodeState state, object value, int end)
        {
            ref var parent = ref JsonFrames(ref state)[state.Depth - 1];
            var key = parent.Key;
            parent.Key = null;
            AcceptJsonValue(ref parent, key, value, end, ref state);
        }

        private static bool FinishJsonContainer(ref JsonDecodeState state, object value, int end,
            out (object Value, int End) result)
        {
            JsonFrames(ref state)[--state.Depth] = default;
            if (state.Depth == 0) { result = (value, end); return true; }
            AcceptPendingJsonValue(ref state, value, end);
            result = default;
            return false;
        }

        private ValueTask<(object Value, int End)> ReadJsonContainerAsync(
            PyString input, JsonLoadOptions options, ExecutionContext context, LythonSourceSpan span,
            int opening, bool isObject, bool asynchronous)
        {
            var state = new JsonDecodeState(input, options, context, span, asynchronous);
            var transferred = false;
            try
            {
                PushJsonContainer(ref state, opening, isObject);
                if (ContinueJsonConstruction(ref state, out var result, out var pending)) return new(result);
                transferred = true;
                return CompleteJsonConstructionAsync(state, pending);
            }
            finally { if (!transferred) ReleaseJsonFrames(ref state); }
        }

        // One construction loop owns both parent and child containers. Default
        // scalars arrive directly; only real callbacks transfer this work.
        private bool ContinueJsonConstruction(ref JsonDecodeState state,
            out (object Value, int End) result, out (ValueTask<object> Callback, int End) pending)
        {
            var input = state.Input;
            var options = state.Options;
            var context = state.Context;
            var span = state.Span;
            var bytes = input.Utf8Span;
            while (true)
            {
                context.CheckExecution(span);
                ref var frame = ref JsonFrames(ref state)[state.Depth - 1];
                var position = frame.Position;
                if (position < bytes.Length && bytes[position] == (frame.IsObject ? (byte)'}' : (byte)']'))
                {
                    if (frame.IsObject)
                    {
                        ref var layout = ref context.State.JsonRecordLayoutAtDepth(state.Depth - 1);
                        if (frame.Result is not PyDict dictionary)
                            layout = frame.Expected;
                        else if ((dictionary.SharedRecordKeys ?? dictionary.ShareRecordKeys(context, span)) is { } keys)
                        {
                            // Unseen tail keys keep their previous syntax proof.
                            // Their empty value slots remain absent in this row.
                            layout = (keys, frame.PlainNames && (keys.Count == dictionary.Count || frame.Expected.PlainNames));
                        }
                    }
                    var value = frame.Result;
                    var end = position + 1;
                    var hook = frame.IsObject ? options.ObjectPairsHook ?? options.ObjectHook : null;
                    if (hook is not null)
                    {
                        var converted = InvokeJsonCallbackCoreAsync(hook, value, context, span, state.Asynchronous);
                        if (!converted.IsCompleted)
                        {
                            state.AwaitingContainer = true;
                            result = default;
                            pending = (converted, end);
                            return false;
                        }
                        value = converted.GetAwaiter().GetResult();
                    }
                    if (FinishJsonContainer(ref state, value, end, out result)) { pending = default; return true; }
                    continue;
                }

                if (position >= bytes.Length || frame.IsObject && bytes[position] != (byte)'"')
                    throw CreateJsonExpectingError(input, Math.Min(position, bytes.Length),
                        frame.IsObject ? JsonIncompleteExpectation.PropertyName : JsonIncompleteExpectation.Value, span, context);
                PyString? key = null;
                if (frame.IsObject)
                {
                    var property = ReadJsonObjectKey(input, options, position, context, span, frame.Expected,
                        frame.Result is PyDict dictionary ? dictionary.Count : ((PyList)frame.Result).Count,
                        ref frame.PlainNames);
                    key = property.Value;
                    position = SkipJsonWhitespace(bytes, EnsureJsonColon(bytes, property.End, input, span, context) + 1,
                        context, span);
                }
                // Array frames already point past whitespace after '[' or ','.
                if (position < bytes.Length && bytes[position] is (byte)'{' or (byte)'[')
                {
                    frame.Key = key;
                    PushJsonContainer(ref state, position, bytes[position] == (byte)'{');
                    continue;
                }
                if (!TryReadJsonScalar(input, options, context, span, position, state.Asynchronous,
                    out var scalar, out var scalarEnd, out var conversion))
                {
                    frame.Key = key;
                    state.AwaitingContainer = false;
                    result = default;
                    pending = (conversion, scalarEnd);
                    return false;
                }
                AcceptJsonValue(ref frame, key, scalar, scalarEnd, ref state);
            }
        }

        private async ValueTask<(object Value, int End)> CompleteJsonConstructionAsync(
            JsonDecodeState state, (ValueTask<object> Callback, int End) pending)
        {
            try
            {
                while (true)
                {
                    var value = await pending.Callback.ConfigureAwait(false);
                    // Resume on the current managed stack before descending into
                    // construction; the operation's existing admission stays live.
                    state.Context.CheckExecution(state.Span);
                    ExecutionState.EnsureInterpreterStack(state.Span);
                    if (state.AwaitingContainer)
                    {
                        if (FinishJsonContainer(ref state, value, pending.End, out var completed)) return completed;
                    }
                    else AcceptPendingJsonValue(ref state, value, pending.End);
                    if (ContinueJsonConstruction(ref state, out var result, out pending)) return result;
                }
            }
            finally { ReleaseJsonFrames(ref state); }
        }
    }
}
