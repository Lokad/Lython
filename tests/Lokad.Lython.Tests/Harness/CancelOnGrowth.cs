namespace Lokad.Lython.Tests.Harness;

internal sealed class CancelOnGrowth(ILythonMemoryBudget inner, CancellationTokenSource cancellation) : ILythonMemoryBudget
{
    internal long Threshold = long.MaxValue;
    private void OnResize(long bytes) { if (bytes >= Threshold) cancellation.Cancel(); }
    public ILythonMemoryScope CreateScope() => inner.CreateScope();
    public bool TryReserve(long bytes, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ILythonMemoryReservation? reservation)
    {
        if (!inner.TryReserve(bytes, out var value)) { reservation = null; return false; }
        reservation = new Reservation(value, this);
        return true;
    }
    private sealed class Reservation(ILythonMemoryReservation inner, CancelOnGrowth owner) : ILythonMemoryReservation
    {
        public long Bytes => inner.Bytes;
        public bool TryResize(long bytes)
        {
            if (!inner.TryResize(bytes)) return false;
            owner.OnResize(bytes);
            return true;
        }
        public void Dispose() => inner.Dispose();
    }
}
