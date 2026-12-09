using System.Data.Common;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.Logging;

namespace SonAero.Platform.Integrations;

public sealed record FulcrumSyncActivity(string Module, string RunId, string Trigger, string State,
    DateTimeOffset StartedAt, DateTimeOffset UpdatedAt, DateTimeOffset? CompletedAt,
    DateTimeOffset? LastSuccessfulAt, string Message);

// The latest attempt for each module, not a claim that every module has finished.
public sealed class FulcrumSyncActivityTracker
{
    private static readonly HashSet<string> Modules = new(StringComparer.Ordinal)
        { "project-tracker", "quality-shipments", "estimating-quotes" };
    private static readonly TimeSpan HeartbeatInterval = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan InterruptedAfter = TimeSpan.FromMinutes(2);
    private readonly FulcrumSyncActivityStore store;
    private readonly TimeProvider clock;
    private readonly ILogger<FulcrumSyncActivityTracker> logger;

    public FulcrumSyncActivityTracker(Microsoft.Extensions.DependencyInjection.IServiceScopeFactory scopes,
        FulcrumSnapshotConnectionFactory connections, TimeProvider clock, ILogger<FulcrumSyncActivityTracker> logger)
    {
        store = new(scopes, connections);
        this.clock = clock;
        this.logger = logger;
    }

    public Task TrackAsync(string module, string trigger, Func<CancellationToken, Task> action, CancellationToken ct) =>
        TrackAsync(module, trigger, async token => { await action(token); return true; }, ct);

    public async Task<T> TrackAsync<T>(string module, string trigger, Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        if (!Modules.Contains(module)) throw new ArgumentOutOfRangeException(nameof(module));
        if (trigger is not ("manual" or "scheduled")) throw new ArgumentOutOfRangeException(nameof(trigger));
        ArgumentNullException.ThrowIfNull(action);
        var run = Guid.NewGuid().ToString("N");
        try { await store.StartAsync(module, run, trigger, clock.GetUtcNow().UtcTicks, ct); }
        catch (DbException error) { ct.ThrowIfCancellationRequested(); throw new FulcrumCoordinationUnavailableException(error); }

        using var work = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Exception? heartbeatFailure = null;
        var heartbeat = KeepAliveAsync();
        try
        {
            var result = await action(work.Token);
            ct.ThrowIfCancellationRequested();
            heartbeatStop.Cancel();
            await heartbeat;
            if (heartbeatFailure is not null) ExceptionDispatchInfo.Capture(heartbeatFailure).Throw();
            try { await store.FinishAsync(module, run, "completed", "Fulcrum pull completed.", clock.GetUtcNow().UtcTicks, ct); }
            catch (DbException error) { ct.ThrowIfCancellationRequested(); throw new FulcrumCoordinationUnavailableException(error); }
            return result;
        }
        catch (Exception error)
        {
            heartbeatStop.Cancel();
            await heartbeat;
            var failure = ct.IsCancellationRequested ? new OperationCanceledException(ct) : heartbeatFailure ?? error;
            var state = ct.IsCancellationRequested ? "cancelled" : failure is OperationCanceledException ? "interrupted" : "failed";
            var message = state == "cancelled" ? "Fulcrum pull was cancelled before completion."
                : state == "interrupted" ? "Fulcrum pull stopped before completion."
                : "Fulcrum pull could not be completed. Existing Arda records remain available.";
            // A failed status write must not mask the upstream error or caller cancellation.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await store.FinishAsync(module, run, state, message, clock.GetUtcNow().UtcTicks, cleanup.Token); }
            catch (Exception statusError) when (statusError is DbException or OperationCanceledException)
            {
                logger.LogWarning("Could not save terminal Fulcrum activity status for {Module}; its heartbeat will expire.", module);
            }
            ExceptionDispatchInfo.Capture(failure).Throw();
            throw;
        }

        async Task KeepAliveAsync()
        {
            try
            {
                while (true)
                {
                    await Task.Delay(HeartbeatInterval, clock, heartbeatStop.Token);
                    if (!await store.HeartbeatAsync(module, run, clock.GetUtcNow().UtcTicks, heartbeatStop.Token)) return;
                }
            }
            catch (OperationCanceledException) when (heartbeatStop.IsCancellationRequested) { }
            catch (DbException error)
            {
                heartbeatFailure = new FulcrumCoordinationUnavailableException(error);
                work.Cancel();
            }
        }
    }

    public async Task<IReadOnlyList<FulcrumSyncActivity>> ReadAsync(CancellationToken ct)
    {
        IReadOnlyList<FulcrumSyncActivity> activities;
        try { activities = await store.ReadAsync(ct); }
        catch (DbException error) { ct.ThrowIfCancellationRequested(); throw new FulcrumCoordinationUnavailableException(error); }
        var now = clock.GetUtcNow();
        return activities.Where(activity => Modules.Contains(activity.Module)).Select(activity =>
            activity.State == "running" && now - activity.UpdatedAt >= InterruptedAfter
                ? activity with { State = "interrupted", Message = "Fulcrum pull stopped reporting progress. Its completion could not be confirmed." }
                : activity).ToArray();
    }
}
