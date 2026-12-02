using Lokad.Lython.Runtime;
using Lokad.Lython.Runtime.Text;

namespace Lokad.Lython.Frontend;

internal abstract record ExecutableOperation;
internal enum ExecutableDisplayKind { List, Tuple, Set, Dictionary }
internal sealed record ExecutableStartDisplay(ExecutableDisplayKind Kind) : ExecutableOperation;
internal sealed record ExecutableAppendDisplay(bool Unpacking, int IteratorDepth = 0) : ExecutableOperation;
internal sealed record ExecutableStoreDictionaryItem(bool Unpacking, int IteratorDepth = 0) : ExecutableOperation;
internal sealed record ExecutableStartComprehension(ExecutableDisplayKind Kind, ScopeDirectiveFacts ScopeFacts,
    bool ForwardsBinding) : ExecutableOperation;
internal sealed record ExecutableForwardComprehensionItem : ExecutableOperation;
internal sealed record ExecutableFinishComprehension : ExecutableOperation;
internal sealed record ExecutableFinishTuple : ExecutableOperation;
internal sealed record ExecutableStartCall(int ArgumentCount, bool DeferSingleStar) : ExecutableOperation;
internal sealed record ExecutableAppendCall(CallArgumentForm Form) : ExecutableOperation;
internal sealed record ExecutableFinishCall(LythonSourceSpan TargetSpan) : ExecutableOperation;
internal sealed record ExecutableCallWithKeywordMapping(int PositionalCount, LythonSourceSpan TargetSpan,
    LythonSourceSpan MappingSpan, bool FreshMapping) : ExecutableOperation;
internal sealed record ExecutableFormatField(PyString? FormatSpecifier, bool DynamicSpecifier, bool Append,
    LythonRuntime.InterpolatedFormatSpecifier? PreparedFormat);
internal sealed record ExecutableCreateGeneratorExpression(ExecutableCodeObject CodeObject, LythonSourceSpan OuterSpan,
    bool JoinedTrimmedSplit = false, int SharedLookupStart = -1) : ExecutableOperation;

internal sealed partial class ExecutableScript
{
    private sealed partial class Builder
    {
        private void EmitOperation(ExecutableOperation operation, LythonSourceSpan span, int block)
            => AddInstruction(block, ExecutableInstruction.ApplyOperation(InternConstant(operation), span));

        private int CompileExpandedCall(CallExpressionSyntax call, int block)
        {
            block = CompileExpression(call.Target, block);
            var positionalCount = call.Arguments.Count - 1;
            var mapping = call.Arguments[positionalCount];
            var soleTrailingMapping = mapping.Form.Kind == CallArgumentKind.StarredDictionary;
            for (var i = 0; soleTrailingMapping && i < positionalCount; i++)
                soleTrailingMapping = call.Arguments[i].Form.Kind == CallArgumentKind.Positional;
            if (soleTrailingMapping)
            {
                foreach (var argument in call.Arguments)
                    block = CompileExpression(argument.Expression, block);
                // A dictionary display used directly as the mapping creates a
                // private dictionary. Its keys and values can still have aliases.
                EmitOperation(new ExecutableCallWithKeywordMapping(positionalCount, call.Target.Span,
                    mapping.Expression.Span, mapping.Expression is DictLiteralExpressionSyntax), call.Span, block);
                return block;
            }

            // The parser puts positional and starred-list arguments before keywords.
            var deferSingleStar = call.Arguments[0].Kind == CallArgumentKind.StarredList &&
                (call.Arguments.Count == 1 || call.Arguments[1].Kind is CallArgumentKind.Keyword or CallArgumentKind.StarredDictionary);
            EmitOperation(new ExecutableStartCall(call.Arguments.Count, deferSingleStar), call.Span, block);
            foreach (var argument in call.Arguments)
            {
                block = CompileExpression(argument.Expression, block);
                EmitOperation(new ExecutableAppendCall(argument.Form), argument.Expression.Span, block);
            }
            EmitOperation(new ExecutableFinishCall(call.Target.Span), call.Span, block);
            return block;
        }

        private int CompileFormattedParts(IReadOnlyList<FormattedStringPartSyntax> parts, LythonSourceSpan span, int block)
        {
            if (parts.Count == 0)
            {
                AddInstruction(block, ExecutableInstruction.LoadConst(InternConstant(PyString.Empty), span));
                return block;
            }
            var append = parts.Count > 1;
            var startBlock = block;
            var startIndex = _buffers.Blocks[block].Count;
            var initialCapacity = 0;
            // Fill the construction descriptor after this existing parts walk;
            // prepared specifiers are parsed once and no old constant is kept.
            if (append) AddInstruction(block, ExecutableInstruction.StartFormattedString(0, span));
            foreach (var part in parts)
            {
                if (part is FormattedStringTextPartSyntax text)
                {
                    var literal = PyString.FromString(text.Text);
                    initialCapacity = Math.Min(256, initialCapacity + Math.Min(256, literal.ByteLength));
                    if (append) AddInstruction(block, ExecutableInstruction.AppendFormattedText(InternConstant(literal), span));
                    else AddInstruction(block, ExecutableInstruction.LoadConst(InternConstant(literal), span));
                }
                else if (part is FormattedStringExpressionPartSyntax field)
                {
                    block = CompileExpression(field.Expression, block);
                    if (field.Conversion is { } conversion)
                        AddInstruction(block, ExecutableInstruction.ConvertFormattedValue(conversion, span));
                    if (field.FormatSpecifierParts is not null)
                        block = CompileFormattedParts(field.FormatSpecifierParts, span, block);
                    var prepared = field.FormatSpecifierParts is null
                        ? LythonRuntime.PrepareConstantFormatSpecifier(
                            field.FormatSpecifier is { } specifier ? specifier.Utf8Span : default, span, _compilation.CancellationToken)
                        : null;
                    initialCapacity = Math.Min(256, initialCapacity + Math.Min(256, prepared?.Width ?? 0));
                    AddInstruction(block, ExecutableInstruction.FormatField(InternConstant(
                        new ExecutableFormatField(field.FormatSpecifier, field.FormatSpecifierParts is not null, append, prepared)), span));
                }
            }
            if (append)
            {
                // Plan only a small initial backing. Larger output continues
                // through the builder's ordinary admitted growth.
                if (initialCapacity != 0)
                    initialCapacity = (int)System.Numerics.BitOperations.RoundUpToPowerOf2((uint)Math.Max(8, initialCapacity));
                _buffers.Blocks[startBlock][startIndex] = ExecutableInstruction.StartFormattedString(initialCapacity, span);
                AddInstruction(block, ExecutableInstruction.FinishFormattedString(span));
            }
            return block;
        }

        private int CompileDictionaryDisplay(DictLiteralExpressionSyntax dict, int block)
        {
            EmitOperation(new ExecutableStartDisplay(ExecutableDisplayKind.Dictionary), dict.Span, block);
            foreach (var item in dict.Items)
            {
                block = CompileExpression(item.Key, block);
                if (!item.IsUnpacking) block = CompileExpression(item.Value, block);
                EmitOperation(new ExecutableStoreDictionaryItem(item.IsUnpacking),
                    item.IsUnpacking ? item.Span : item.Key.Span, block);
            }
            return block;
        }

        private int CompileDisplay(IReadOnlyList<CollectionDisplayItemSyntax> items, ExecutableDisplayKind kind, LythonSourceSpan span, int block)
        {
            EmitOperation(new ExecutableStartDisplay(kind), span, block);
            foreach (var item in items)
            {
                block = CompileExpression(item.Expression, block);
                EmitOperation(new ExecutableAppendDisplay(item.IsUnpacking), item.Span, block);
            }
            if (kind == ExecutableDisplayKind.Tuple) EmitOperation(new ExecutableFinishTuple(), span, block);
            return block;
        }
    }
}
