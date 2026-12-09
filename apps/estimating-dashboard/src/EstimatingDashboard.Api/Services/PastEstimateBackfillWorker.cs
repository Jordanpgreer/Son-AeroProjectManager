using System.Threading.Channels;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Api.Services;

// Each full quote pull supersedes stale pending work. Completed captures and their checkpoints
// are durable; after a restart the next full pull resumes from the persisted stamps.
internal sealed class PastEstimateBackfillQueue
{
    internal sealed record Work(Guid RunId, EnterpriseQuotePullResult Pull);
    private readonly object gate = new();
    private readonly Channel<Work> pulls = Channel.CreateBounded<Work>(new BoundedChannelOptions(1)
        { FullMode = BoundedChannelFullMode.Wait });
    public Work? Publish(Work work)
    {
        lock (gate)
        {
            Work? replaced = null;
            while (!pulls.Writer.TryWrite(work))
                if (pulls.Reader.TryRead(out var pending)) replaced = pending;
            return replaced;
        }
    }
    public IAsyncEnumerable<Work> ReadAsync(CancellationToken ct) => pulls.Reader.ReadAllAsync(ct);
}

internal sealed class PastEstimateBackfillWorker(PastEstimateBackfillQueue queue, IServiceScopeFactory scopes,
    FulcrumScheduledRunCoordinator coordinator, PastEstimateProgressTracker progress,
    ILogger<PastEstimateBackfillWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var work in queue.ReadAsync(stoppingToken))
        {
            await ProcessAsync(work, (action, ct) => coordinator.RunAsync("estimating-past-estimates", action, ct), stoppingToken);
        }
    }

    // The injectable admission boundary permits testing skipped leases without any credential or upstream access.
    internal async Task ProcessAsync(PastEstimateBackfillQueue.Work work,
        Func<Func<CancellationToken, Task>, CancellationToken, Task<bool>> admit, CancellationToken stoppingToken)
    {
        try
        {
            if (work.Pull.ArchiveSnapshots is not { } snapshots)
            {
                await progress.FinishAsync(work.RunId, "failed", "archive-unavailable", stoppingToken);
                return;
            }
            var ran = await admit(async ct =>
            {
                await progress.LoadingAsync(work.RunId, ct);
                await using var scope = scopes.CreateAsyncScope();
                var archive = scope.ServiceProvider.GetRequiredService<PastEstimateArchive>();
                await archive.RefreshAsync(snapshots, work.Pull.Rows, ct,
                    succeeded => progress.RecordAsync(work.RunId, succeeded, ct));
                // Successful traversal, including unchanged checkpoints, is the completion proof.
                await progress.FinishAsync(work.RunId, "completed", ct: ct);
            }, stoppingToken);
            if (!ran) await progress.FinishAsync(work.RunId, "interrupted", "coordinator-skipped", stoppingToken);
        }
        catch (OperationCanceledException)
        {
            await FinishSafelyAsync(work.RunId, "interrupted", "cancelled");
        }
        catch (Exception error)
        {
            await FinishSafelyAsync(work.RunId, "failed", null);
            logger.LogWarning(error, "Past Estimates backfill was interrupted. The next full quote sync will retry outstanding records.");
        }
    }

    private async Task FinishSafelyAsync(Guid id, string state, string? code)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await progress.FinishAsync(id, state, code, deadline.Token); }
        catch (Exception error)
        {
            logger.LogWarning(error, "Past Estimates terminal status could not be saved; stale detection will recover it.");
        }
    }
}
