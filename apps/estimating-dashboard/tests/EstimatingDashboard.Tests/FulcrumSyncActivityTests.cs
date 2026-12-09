using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using SonAero.Platform.Integrations;
using SonAero.Platform.Security;

namespace EstimatingDashboard.Tests;

public sealed class FulcrumSyncActivityTests
{
    [Fact]
    public async Task Polling_an_unused_store_does_not_create_schema()
    {
        using var fixture = new Fixture();
        Assert.Empty(await fixture.Tracker().ReadAsync(default));
        Assert.Equal(0L, await fixture.ScalarAsync("SELECT COUNT(*) FROM sqlite_master WHERE type='table'"));
    }

    [Fact]
    public async Task Running_and_completed_state_are_visible_to_independent_process_graphs()
    {
        using var fixture = new Fixture();
        var tracker = fixture.Tracker();
        var entered = Signal(); var release = Signal();
        var running = tracker.TrackAsync("estimating-quotes", "manual", async ct =>
        { entered.SetResult(); await release.Task.WaitAsync(ct); return 42; }, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var active = Assert.Single(await fixture.Tracker().ReadAsync(default));
        Assert.Equal("running", active.State);
        Assert.Equal("manual", active.Trigger);
        Assert.Null(active.CompletedAt);
        Assert.Null(active.LastSuccessfulAt);
        fixture.Clock.Advance(TimeSpan.FromSeconds(2));
        release.SetResult();
        Assert.Equal(42, await running);
        var finished = Assert.Single(await fixture.Tracker().ReadAsync(default));
        Assert.Equal(active.RunId, finished.RunId);
        Assert.Equal("completed", finished.State);
        Assert.Equal(fixture.Clock.GetUtcNow(), finished.LastSuccessfulAt);
        Assert.Equal(finished.LastSuccessfulAt, finished.CompletedAt);
    }

    [Fact]
    public async Task Failure_is_sanitized_and_retains_last_success_and_original_exception()
    {
        using var fixture = new Fixture();
        var tracker = fixture.Tracker();
        await tracker.TrackAsync("quality-shipments", "scheduled", _ => Task.CompletedTask, default);
        var previous = Assert.Single(await tracker.ReadAsync(default));
        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        var failure = new HttpRequestException("private credential and customer data must never be status text");
        Assert.Same(failure, await Assert.ThrowsAsync<HttpRequestException>(() => tracker.TrackAsync(
            "quality-shipments", "manual", _ => Task.FromException(failure), default)));
        var failed = Assert.Single(await fixture.Tracker().ReadAsync(default));
        Assert.Equal("failed", failed.State);
        Assert.Equal(previous.LastSuccessfulAt, failed.LastSuccessfulAt);
        Assert.DoesNotContain("private", failed.Message);
        Assert.NotEqual(previous.RunId, failed.RunId);
    }

    [Fact]
    public async Task Cancellation_is_persisted_without_becoming_success()
    {
        using var fixture = new Fixture();
        using var stop = new CancellationTokenSource();
        var tracker = fixture.Tracker();
        var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => tracker.TrackAsync(
            "project-tracker", "manual", ct => { stop.Cancel(); ct.ThrowIfCancellationRequested(); return Task.CompletedTask; }, stop.Token));
        Assert.Equal(stop.Token, error.CancellationToken);
        var state = Assert.Single(await tracker.ReadAsync(default));
        Assert.Equal("cancelled", state.State);
        Assert.Null(state.LastSuccessfulAt);
    }

    [Fact]
    public async Task Old_completion_cannot_overwrite_a_newer_running_or_failed_attempt()
    {
        using var fixture = new Fixture();
        var oldEntered = Signal(); var oldRelease = Signal();
        var newEntered = Signal(); var newRelease = Signal();
        var old = fixture.Tracker().TrackAsync("project-tracker", "scheduled", async ct =>
        { oldEntered.SetResult(); await oldRelease.Task.WaitAsync(ct); }, default);
        await oldEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var newer = fixture.Tracker().TrackAsync("project-tracker", "manual", async ct =>
        { newEntered.SetResult(); await newRelease.Task.WaitAsync(ct); throw new InvalidOperationException("upstream failure"); }, default);
        await newEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var current = Assert.Single(await fixture.Tracker().ReadAsync(default));
        oldRelease.SetResult();
        await old;
        Assert.Equal(current, Assert.Single(await fixture.Tracker().ReadAsync(default)));
        newRelease.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => newer);
        var failed = Assert.Single(await fixture.Tracker().ReadAsync(default));
        Assert.Equal(current.RunId, failed.RunId);
        Assert.Equal("failed", failed.State);
        Assert.Null(failed.LastSuccessfulAt);
    }

    [Fact]
    public async Task Abandoned_heartbeat_is_reported_as_interrupted_without_poll_writes()
    {
        using var fixture = new Fixture();
        await fixture.Tracker().TrackAsync("project-tracker", "manual", _ => Task.CompletedTask, default);
        await fixture.ExecuteAsync("UPDATE FulcrumSyncActivities SET State='running', CompletedTicks=0");
        fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        var state = Assert.Single(await fixture.Tracker().ReadAsync(default));
        Assert.Equal("interrupted", state.State);
        Assert.Null(state.CompletedAt); // No invented completion time for a crashed process.
        Assert.Equal("running", await fixture.ScalarAsync("SELECT State FROM FulcrumSyncActivities"));
    }

    [Fact]
    public async Task Heartbeat_renews_liveness_while_the_work_is_pending()
    {
        using var fixture = new Fixture();
        var entered = Signal(); var release = Signal();
        var task = fixture.Tracker().TrackAsync("project-tracker", "manual", async ct =>
        { entered.SetResult(); await release.Task.WaitAsync(ct); }, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        await EventuallyAsync(async () => (long)(await fixture.ScalarAsync("SELECT UpdatedTicks FROM FulcrumSyncActivities"))! == fixture.Clock.GetUtcNow().UtcTicks);
        Assert.Equal("running", Assert.Single(await fixture.Tracker().ReadAsync(default)).State);
        release.SetResult();
        await task;
    }

    [Fact]
    public async Task Initial_status_failure_prevents_action_and_returns_safe_unavailability()
    {
        using var fixture = new Fixture { RejectWrites = true };
        var called = false;
        var error = await Assert.ThrowsAsync<FulcrumCoordinationUnavailableException>(() => fixture.Tracker().TrackAsync(
            "quality-shipments", "manual", _ => { called = true; return Task.CompletedTask; }, default));
        Assert.False(called);
        Assert.DoesNotContain("sqlite", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Completion_status_failure_does_not_return_success()
    {
        using var fixture = new Fixture();
        await Assert.ThrowsAsync<FulcrumCoordinationUnavailableException>(() => fixture.Tracker().TrackAsync(
            "quality-shipments", "manual", _ => { fixture.RejectWrites = true; return Task.CompletedTask; }, default));
        Assert.Equal("running", Assert.Single(await fixture.Tracker().ReadAsync(default)).State);
        fixture.Clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal("interrupted", Assert.Single(await fixture.Tracker().ReadAsync(default)).State);
    }

    [Fact]
    public async Task Heartbeat_database_failure_cancels_work_and_never_marks_complete()
    {
        using var fixture = new Fixture();
        var entered = Signal();
        var task = fixture.Tracker().TrackAsync("quality-shipments", "manual", async ct =>
        { entered.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); }, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.RejectWrites = true;
        fixture.Clock.Advance(TimeSpan.FromSeconds(16));
        await Assert.ThrowsAsync<FulcrumCoordinationUnavailableException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal("running", await fixture.ScalarAsync("SELECT State FROM FulcrumSyncActivities"));
    }

    [Fact]
    public async Task Failed_terminal_write_preserves_original_upstream_failure()
    {
        using var fixture = new Fixture();
        var original = new HttpRequestException("original");
        var actual = await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Tracker().TrackAsync(
            "quality-shipments", "manual", _ => { fixture.RejectWrites = true; return Task.FromException(original); }, default));
        Assert.Same(original, actual);
    }

    [Theory]
    [InlineData("subcontracting-vendors", "manual")]
    [InlineData("estimating-past-estimates", "scheduled")]
    [InlineData("unknown", "scheduled")]
    [InlineData("project-tracker", "untrusted trigger")]
    public async Task Fixed_keys_bound_the_status_table(string module, string trigger)
    {
        using var fixture = new Fixture();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fixture.Tracker().TrackAsync(module, trigger, _ => Task.CompletedTask, default));
        Assert.Empty(await fixture.Tracker().ReadAsync(default));
    }

    [Fact]
    public async Task Coordinator_tracks_only_acquired_supported_work_and_leaves_estimating_to_its_inner_gate()
    {
        using var fixture = new Fixture();
        await fixture.ConfigureCredentialAsync();
        var first = fixture.Graph().GetRequiredService<FulcrumScheduledRunCoordinator>();
        var second = fixture.Graph().GetRequiredService<FulcrumScheduledRunCoordinator>();
        var entered = Signal(); var release = Signal();
        var running = first.RunAsync("project-tracker", async ct => { entered.SetResult(); await release.Task.WaitAsync(ct); }, default);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var current = Assert.Single(await fixture.Tracker().ReadAsync(default));
        Assert.Equal("scheduled", current.Trigger);
        Assert.False(await second.RunAsync("project-tracker", _ => throw new Exception("must not run"), default));
        Assert.Equal(current, Assert.Single(await fixture.Tracker().ReadAsync(default)));
        release.SetResult();
        Assert.True(await running);
        Assert.True(await first.RunAsync("estimating-past-estimates", _ => Task.CompletedTask, default));
        Assert.True(await first.RunAsync("subcontracting-vendors", _ => Task.CompletedTask, default));
        Assert.True(await first.RunAsync("estimating-quotes", _ => Task.CompletedTask, default));
        Assert.Single(await fixture.Tracker().ReadAsync(default));
    }

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task EventuallyAsync(Func<Task<bool>> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!await predicate()) await Task.Delay(10, timeout.Token);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), $"arda-activity-{Guid.NewGuid():N}.db");
        private readonly List<ServiceProvider> graphs = [];
        public ManualClock Clock { get; } = new();
        public bool RejectWrites { get; set; }
        private SqliteConnection Connection()
        {
            var connection = new SqliteConnection($"Data Source={path};Pooling=False");
            connection.Open();
            if (RejectWrites) { using var command = connection.CreateCommand(); command.CommandText = "PRAGMA query_only=ON"; command.ExecuteNonQuery(); }
            return connection;
        }
        public ServiceProvider Graph()
        {
            var services = new ServiceCollection().AddLogging().AddSingleton<TimeProvider>(Clock).AddScoped(_ => Connection());
            services.AddUniversalFulcrumSync(new ConfigurationBuilder().Build(), provider => provider.GetRequiredService<SqliteConnection>());
            var graph = services.BuildServiceProvider(); graphs.Add(graph); return graph;
        }
        public FulcrumSyncActivityTracker Tracker() => Graph().GetRequiredService<FulcrumSyncActivityTracker>();
        public async Task<object?> ScalarAsync(string sql)
        {
            await using var connection = Connection(); await using var command = connection.CreateCommand();
            command.CommandText = sql; return await command.ExecuteScalarAsync();
        }
        public async Task ExecuteAsync(string sql)
        {
            await using var connection = Connection(); await using var command = connection.CreateCommand();
            command.CommandText = sql; await command.ExecuteNonQueryAsync();
        }
        public Task ConfigureCredentialAsync() => ExecuteAsync(EnterpriseIntegrationSchema.Sqlite + IntegrationCredentialSchema.Sqlite + """
            INSERT INTO IntegrationCredentials (CredentialKey, DisplayName, EncryptedSecret, CreatedAt, UpdatedAt, UpdatedBy)
            VALUES ('fulcrum-public-api', 'Test', 'test-placeholder', CURRENT_TIMESTAMP, CURRENT_TIMESTAMP, 'TEST');
            """.Replace("fulcrum-public-api", IntegrationCredentialNames.FulcrumPublicApi));
        public void Dispose() { foreach (var graph in graphs) graph.Dispose(); File.Delete(path); }
    }

    private sealed class ManualClock : TimeProvider
    {
        private DateTimeOffset now = DateTimeOffset.Parse("2026-12-09T12:01:00Z");
        private readonly List<ManualTimer> timers = [];
        public override DateTimeOffset GetUtcNow() => now;
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(callback, state, now + dueTime);
            lock (timers) timers.Add(timer);
            return timer;
        }
        public void Advance(TimeSpan duration)
        {
            now += duration;
            ManualTimer[] due;
            lock (timers) due = timers.Where(timer => !timer.Disposed && timer.Due <= now).ToArray();
            foreach (var timer in due) timer.Fire();
        }
        private sealed class ManualTimer(TimerCallback callback, object? state, DateTimeOffset due) : ITimer
        {
            public DateTimeOffset Due { get; } = due;
            public bool Disposed { get; private set; }
            public void Fire() { if (!Disposed) { Disposed = true; callback(state); } }
            public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException();
            public void Dispose() => Disposed = true;
            public ValueTask DisposeAsync() { Dispose(); return ValueTask.CompletedTask; }
        }
    }
}
