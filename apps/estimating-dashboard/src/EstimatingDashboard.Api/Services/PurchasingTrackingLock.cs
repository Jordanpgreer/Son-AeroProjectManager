namespace EstimatingDashboard.Api.Services;

internal static class PurchasingTrackingLock
{
    // Material and OP tracking share one versioned database row per quote. A bounded
    // set of gates also covers concurrent first writes before that row exists.
    private static readonly SemaphoreSlim[] Gates = Enumerable.Range(0, 256)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public static async ValueTask<IDisposable> AcquireAsync(int quoteId, CancellationToken ct)
    {
        var gate = Gates[(uint)quoteId % Gates.Length];
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
