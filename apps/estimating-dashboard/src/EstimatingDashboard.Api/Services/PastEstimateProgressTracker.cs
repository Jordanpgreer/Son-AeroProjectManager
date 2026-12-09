using System.Collections.Concurrent;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

// Dedicated contexts keep status/heartbeats independent of quote import and archive transactions.
internal sealed class PastEstimateProgressTracker(IServiceScopeFactory scopes, TimeProvider clock)
{
    internal static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);
    internal static readonly string[] ActiveStates = ["pulling", "queued", "loading"];
    private readonly string owner = Guid.NewGuid().ToString("N");
    private readonly ConcurrentDictionary<Guid, byte> active = new();

    internal async Task BeginAsync(Guid id, string trigger, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EstimatingAccessDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        db.Add(new PastEstimateSyncProgress { Id = id, Trigger = trigger, State = "pulling", Stage = "quotes",
            Owner = owner, StartedAt = now, UpdatedAt = now });
        await db.SaveChangesAsync(ct);
        active.TryAdd(id, 0);
    }

    internal Task QueueAsync(Guid id, int total, CancellationToken ct) => UpdateAsync(id,
        query => query.ExecuteUpdateAsync(set => set.SetProperty(row => row.State, "queued")
            .SetProperty(row => row.Stage, "archive").SetProperty(row => row.TotalQuotes, total)
            .SetProperty(row => row.UpdatedAt, clock.GetUtcNow().UtcDateTime), ct));

    internal Task LoadingAsync(Guid id, CancellationToken ct) => UpdateAsync(id,
        query => query.ExecuteUpdateAsync(set => set.SetProperty(row => row.State, "loading")
            .SetProperty(row => row.UpdatedAt, clock.GetUtcNow().UtcDateTime), ct));

    internal Task RecordAsync(Guid id, bool succeeded, CancellationToken ct) => UpdateAsync(id,
        query => query.Where(row => row.State == "loading" && row.ProcessedQuotes < row.TotalQuotes)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.ProcessedQuotes, row => row.ProcessedQuotes + 1)
                .SetProperty(row => row.SucceededQuotes, row => row.SucceededQuotes + (succeeded ? 1 : 0))
                .SetProperty(row => row.FailedQuotes, row => row.FailedQuotes + (succeeded ? 0 : 1))
                .SetProperty(row => row.UpdatedAt, clock.GetUtcNow().UtcDateTime), ct));

    internal async Task FinishAsync(Guid id, string state, string? code = null, CancellationToken ct = default)
    {
        try { await FinishCoreAsync(id, state, code, ct); }
        finally { active.TryRemove(id, out _); }
    }

    private async Task FinishCoreAsync(Guid id, string state, string? code, CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EstimatingAccessDbContext>();
        var query = Owned(db, id);
        var run = await query.AsNoTracking().SingleOrDefaultAsync(ct);
        if (run is null) return;
        if (state == "completed" && (run.Stage != "archive" || run.State != "loading"
            || run.TotalQuotes is null || run.ProcessedQuotes != run.TotalQuotes
            || run.FailedQuotes > 0 || run.SucceededQuotes != run.TotalQuotes))
            state = run.SucceededQuotes > 0 ? "partial" : "failed";
        if (state == "failed" && run.SucceededQuotes > 0) state = "partial";
        var now = clock.GetUtcNow().UtcDateTime;
        await query.ExecuteUpdateAsync(set => set.SetProperty(row => row.State, state)
            .SetProperty(row => row.MessageCode, code).SetProperty(row => row.CompletedAt, now)
            .SetProperty(row => row.UpdatedAt, now), ct);
    }

    internal async Task PulseAsync(CancellationToken ct)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EstimatingAccessDbContext>();
        var now = clock.GetUtcNow().UtcDateTime;
        var ids = active.Keys.ToArray();
        if (ids.Length > 0)
            await db.Set<PastEstimateSyncProgress>().Where(row => row.Owner == owner && ids.Contains(row.Id)
                && ActiveStates.Contains(row.State)).ExecuteUpdateAsync(set => set.SetProperty(row => row.UpdatedAt, now), ct);
        var cutoff = now - StaleAfter;
        await db.Set<PastEstimateSyncProgress>().Where(row => ActiveStates.Contains(row.State) && row.UpdatedAt <= cutoff)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.State, "interrupted")
                .SetProperty(row => row.CompletedAt, now).SetProperty(row => row.MessageCode, "stale"), ct);
    }

    internal async Task InterruptOwnedAsync(CancellationToken ct)
    {
        foreach (var id in active.Keys)
            await FinishAsync(id, "interrupted", "restart", ct);
    }

    private async Task UpdateAsync(Guid id, Func<IQueryable<PastEstimateSyncProgress>, Task<int>> update)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EstimatingAccessDbContext>();
        if (await update(Owned(db, id)) == 0)
            throw new OperationCanceledException("Archive progress ownership ended.");
    }

    private IQueryable<PastEstimateSyncProgress> Owned(EstimatingAccessDbContext db, Guid id) =>
        db.Set<PastEstimateSyncProgress>().Where(row => row.Id == id && row.Owner == owner && ActiveStates.Contains(row.State));
}

internal sealed class PastEstimateProgressHeartbeat(PastEstimateProgressTracker progress, TimeProvider clock,
    ILogger<PastEstimateProgressHeartbeat> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await progress.PulseAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { logger.LogWarning(error, "Past Estimates progress heartbeat could not be saved."); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), clock, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
        }
    }

    public override async Task StopAsync(CancellationToken ct)
    {
        await base.StopAsync(ct);
        try { await progress.InterruptOwnedAsync(ct); }
        catch (Exception error) { logger.LogWarning(error, "Past Estimates shutdown status could not be saved; stale detection will recover it."); }
    }
}
