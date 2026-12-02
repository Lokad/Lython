using System.Numerics;
using Lokad.Lython.Frontend;
using Lokad.Lython.Runtime.Numbers;

namespace Lokad.Lython.Runtime;

internal sealed partial class LythonRuntime
{
    // Shared by exact guest operations, ingress/bool fallback and accumulators.
    // Admission covers the retained magnitude and working overlap in one grant.
    internal static object EvaluateIntegerBinary(BinaryOperatorSyntax op, BigInteger left,
        BigInteger right, ExecutionContext context, LythonSourceSpan span, MemoryGovernor? owner = null)
    {
        if (op is BinaryOperatorSyntax.FloorDivide or BinaryOperatorSyntax.Modulo && right.IsZero)
            throw new LythonRuntimeException("ZeroDivisionError", op == BinaryOperatorSyntax.Modulo
                ? "integer modulo by zero" : "integer division or modulo by zero", span);

        if (TryMachineIntegerBinary(op, left, right, out var machineResult)) return machineResult;

        var governor = owner ?? context.MemoryGovernor;
        try
        {
            using var storage = GuardIntegerBinary(op, left, right, context, governor, span);
            // Admission can synchronously call the host, including cancellation.
            if (storage is not null) context.CheckExecution(span);
            var result = op switch
            {
                BinaryOperatorSyntax.Subtract => left - right,
                BinaryOperatorSyntax.Multiply => left * right,
                BinaryOperatorSyntax.FloorDivide => PyNumberOps.FloorDivideIntegers(left, right),
                BinaryOperatorSyntax.Modulo => PyNumberOps.ModuloIntegers(left, right),
                _ => throw new System.Diagnostics.UnreachableException(),
            };
            if (storage is not null) context.CheckExecution(span);
            return OwnFreshInteger(result, governor, span, storage);
        }
        catch (OverflowException error)
        {
            throw new LythonRuntimeException("OverflowError", error.Message, span);
        }
    }

    private static (object Quotient, object Remainder) EvaluateIntegerDivMod(BigInteger left, BigInteger right,
        ExecutionContext context, LythonSourceSpan span)
    {
        if (right.IsZero)
            throw new LythonRuntimeException("ZeroDivisionError", "integer division or modulo by zero", span);

        var governor = context.MemoryGovernor;
        using var storage = GuardIntegerBinary(BinaryOperatorSyntax.FloorDivide, left, right, context, governor, span);
        if (storage is not null) context.CheckExecution(span);
        var quotient = BigInteger.DivRem(left, right, out var remainder);
        if (!remainder.IsZero && remainder.Sign != right.Sign)
        {
            quotient -= BigInteger.One;
            remainder += right;
        }
        if (storage is not null) context.CheckExecution(span);
        return (OwnFreshInteger(quotient, governor, span, storage), OwnFreshInteger(remainder, governor, span, storage));
    }

    // Exact machine-sized arithmetic shares the instruction-chain/cell kernel.
    // No value escapes and no admission occurs until the result fits. Larger
    // results continue through the existing funded BigInteger path.
    private static bool TryMachineIntegerBinary(BinaryOperatorSyntax op, BigInteger left,
        BigInteger right, out BigInteger result)
    {
        if (TryMachineInteger(left, out var a) && TryMachineInteger(right, out var b)
            && TryMachineBinary(op, a, b, out var value))
        {
            result = value;
            return true;
        }
        result = default;
        return false;
    }

    internal static bool TryMachineInteger(object? value, out long result)
    {
        if (value is BigInteger integer) return TryMachineInteger(integer, out result);
        result = 0;
        return false;
    }

    private static bool TryMachineInteger(BigInteger value, out long result)
    {
        if (value.GetByteCount() <= sizeof(long))
        {
            result = (long)value;
            return true;
        }
        result = 0;
        return false;
    }

    private static bool TryMachineBinary(BinaryOperatorSyntax op, long left, long right, out long result)
    {
        result = 0;
        // Out-of-range results decline without an exception or publication.
        // The same rule serves ordinary arithmetic, chains and captured cells.
        switch (op)
        {
            case BinaryOperatorSyntax.Add:
                var sum = unchecked(left + right);
                // Overflow changes the result's sign relative to both operands.
                if (((left ^ sum) & (right ^ sum)) < 0) return false;
                result = sum;
                return true;
            case BinaryOperatorSyntax.Subtract:
                var difference = unchecked(left - right);
                // Only opposite operand signs can overflow a subtraction.
                if (((left ^ right) & (left ^ difference)) < 0) return false;
                result = difference;
                return true;
            case BinaryOperatorSyntax.Multiply:
                var high = Math.BigMul(left, right, out var low);
                // A signed product fits when its upper word is sign extension.
                if (high != (low >> 63)) return false;
                result = low;
                return true;
            case BinaryOperatorSyntax.FloorDivide when right != 0:
                if (left == long.MinValue && right == -1) return false;
                result = Math.DivRem(left, right, out var remainder);
                if (remainder != 0 && (left < 0) != (right < 0)) result--;
                return true;
            case BinaryOperatorSyntax.Modulo when right != 0:
                if (left == long.MinValue && right == -1) return true; // Exact remainder is zero.
                result = left % right;
                if (result != 0 && (left < 0) != (right < 0)) result += right;
                return true;
            default: return false;
        }
    }

    private static MemoryGovernor.TemporaryMemoryReservation? GuardIntegerBinary(
        BinaryOperatorSyntax op, BigInteger left, BigInteger right, ExecutionContext context,
        MemoryGovernor governor, LythonSourceSpan span)
    {
        if (op == BinaryOperatorSyntax.Subtract)
            return GuardIntegerAddition(left, right, governor, span);

        // Fixed-size scalars use existing minor-storage headroom. No allowance
        // transaction per counter; major operands still fund division workspace
        // even when their remainder is small.
        if (left.GetByteCount() < 4 && right.GetByteCount() < 4) return null;
        var leftBits = RuntimeMemoryEstimates.GetMagnitudeBitLength(left);
        var rightBits = RuntimeMemoryEstimates.GetMagnitudeBitLength(right);
        var bits = op == BinaryOperatorSyntax.Multiply
            ? RuntimeMemoryEstimates.SaturatingAdd(leftBits, rightBits)
            : Math.Max(leftBits, rightBits);
        if (bits <= 64) return null;
        context.CheckExecution(span);
        var bytes = RuntimeMemoryEstimates.EstimateBigIntegerBytesFromBitCount(
            RuntimeMemoryEstimates.SaturatingAdd(bits, 1));
        // Multiplication shares math.prod's conservative result/scratch factor.
        // Division also covers quotient, remainder, normalization and correction.
        return governor.ReserveTemporary(RuntimeMemoryEstimates.SaturatingMultiply(
            op == BinaryOperatorSyntax.Multiply ? 3 : 8, bytes), span);
    }
}
