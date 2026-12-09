using System.Threading.Channels;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Api.Services;

// Each full quote pull supersedes stale pending work. Completed captures and their checkpoints
// are durable; after a restart the next full pull resumes from the persisted stamps.
internal sealed class PastEstimateBackfillQueue
{
    private readonly Channel<EnterpriseQuotePullResult> pulls = Channel.CreateBounded<EnterpriseQuotePullResult>(
        new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    public void Publish(EnterpriseQuotePullResult pull) => pulls.Writer.TryWrite(pull);
    public IAsyncEnumerable<EnterpriseQuotePullResult> ReadAsync(CancellationToken ct) => pulls.Reader.ReadAllAsync(ct);
}

internal sealed class PastEstimateBackfillWorker(PastEstimateBackfillQueue queue, IServiceScopeFactory scopes,
    FulcrumScheduledRunCoordinator coordinator, ILogger<PastEstimateBackfillWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var pull in queue.ReadAsync(stoppingToken))
        {
            if (pull.ArchiveSnapshots is not { } snapshots) continue;
            try
            {
                await coordinator.RunAsync("estimating-past-estimates", async ct =>
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var archive = scope.ServiceProvider.GetRequiredService<PastEstimateArchive>();
                    await archive.RefreshAsync(snapshots, pull.Rows, ct);
                }, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error)
            {
                logger.LogWarning(error, "Past Estimates backfill was interrupted. The next full quote sync will retry outstanding records.");
            }
        }
    }
}
