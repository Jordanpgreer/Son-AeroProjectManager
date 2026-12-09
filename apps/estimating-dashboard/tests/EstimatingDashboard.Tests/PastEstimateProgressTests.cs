using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Data.Common;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Tests;

// These fixtures exercise the production process-wide synchronization gate.
[Collection("Enterprise quote synchronization")]
public sealed class PastEstimateProgressTests
{
    [Fact]
    public async Task Full_pull_stays_queued_until_its_own_archive_traversal_finishes_and_replay_counts_unchanged_quotes()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        var provider = new Provider(FullPull());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.Pull = async ct => { entered.SetResult(); await release.Task.WaitAsync(ct); return FullPull(); };
        var sync = fixture.Sync(db, provider);
        var pending = sync.RunManualAsync("TEST\\admin", default);
        await entered.Task;
        var pulling = await fixture.Read();
        Assert.Equal("pulling", pulling.Run!.State);
        Assert.Equal("quotes", pulling.Run.Stage);
        Assert.Null(pulling.Run.TotalQuotes);
        Assert.Null(pulling.LastSuccessfulAt);
        release.SetResult();
        var result = await pending;
        var queued = await fixture.Read();
        Assert.Equal(result.RunId, queued.Run!.Id);
        Assert.Equal("queued", queued.Run.State);
        Assert.Equal(2, queued.Run.TotalQuotes);
        Assert.Equal(0, queued.Run.ProcessedQuotes);
        Assert.Equal(FulcrumQuoteSyncStatuses.Completed, (await db.FulcrumQuoteSyncRuns.SingleAsync()).Status);

        var work = await fixture.Take();
        await fixture.Worker.ProcessAsync(work, Admit, default);
        var done = await fixture.Read();
        Assert.Equal("completed", done.Run!.State);
        Assert.Equal(2, done.Run.ProcessedQuotes);
        Assert.Equal(2, done.Run.SucceededQuotes);
        Assert.Equal(0, done.Run.FailedQuotes);
        Assert.Equal(2, done.StoredQuotes);
        Assert.Equal(done.Run.CompletedAt, done.LastSuccessfulAt);
        var requests = fixture.HttpHandler.Requests;

        fixture.Clock.Now += TimeSpan.FromMinutes(1);
        provider.Pull = null;
        await sync.RunScheduledAsync(fixture.Clock.Now, default);
        var next = await fixture.Read();
        Assert.Equal("scheduled", next.Run!.Trigger);
        Assert.Equal("queued", next.Run.State); // Global stored count already equals total: that is not proof.
        Assert.Equal(0, next.Run.ProcessedQuotes);
        Assert.Equal(done.LastSuccessfulAt, next.LastSuccessfulAt);
        await fixture.Worker.ProcessAsync(await fixture.Take(), Admit, default);
        Assert.Equal("completed", (await fixture.Read()).Run!.State);
        Assert.Equal(requests, fixture.HttpHandler.Requests); // Existing durable stamps count as checked successes.
        Assert.Equal(2, await db.PastEstimateVersions.CountAsync());
    }

    [Fact]
    public async Task Partial_archive_retains_successes_and_reports_failed_quotes_then_next_pull_recovers()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        fixture.HttpHandler.FailSource = "q2";
        await using var db = fixture.Db();
        var sync = fixture.Sync(db, new Provider(FullPull()));
        await sync.RunManualAsync("admin", default);
        await fixture.Worker.ProcessAsync(await fixture.Take(), Admit, default);
        var partial = await fixture.Read();
        Assert.Equal("partial", partial.Run!.State);
        Assert.Equal(2, partial.Run.ProcessedQuotes);
        Assert.Equal(1, partial.Run.SucceededQuotes);
        Assert.Equal(1, partial.Run.FailedQuotes);
        Assert.Equal(1, partial.StoredQuotes);
        Assert.Null(partial.LastSuccessfulAt);
        fixture.HttpHandler.FailSource = null;
        fixture.Clock.Now += TimeSpan.FromMinutes(1);
        await sync.RunManualAsync("admin", default);
        await fixture.Worker.ProcessAsync(await fixture.Take(), Admit, default);
        var recovered = await fixture.Read();
        Assert.Equal("completed", recovered.Run!.State);
        Assert.Equal(2, recovered.Run.SucceededQuotes);
        Assert.Equal(2, recovered.StoredQuotes);
        Assert.NotNull(recovered.LastSuccessfulAt);
    }

    [Fact]
    public async Task New_pending_pull_supersedes_old_queue_entry_and_skipped_admission_is_terminal()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        var sync = fixture.Sync(db, new Provider(FullPull()));
        var first = await sync.RunManualAsync("admin", default);
        fixture.Clock.Now += TimeSpan.FromSeconds(1);
        var second = await sync.RunManualAsync("admin", default);
        Assert.Equal("superseded", (await db.Set<PastEstimateSyncProgress>().AsNoTracking().SingleAsync(row => row.Id == first.RunId)).State);
        var work = await fixture.Take();
        Assert.Equal(second.RunId, work.RunId);
        await fixture.Worker.ProcessAsync(work, (_, _) => Task.FromResult(false), default);
        var skipped = await fixture.Read();
        Assert.Equal("interrupted", skipped.Run!.State);
        Assert.Equal(0, skipped.Run.ProcessedQuotes);
        Assert.NotNull(skipped.Run.CompletedAt);
        Assert.Null(skipped.LastSuccessfulAt);
        Assert.Equal(0, fixture.HttpHandler.Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Archive_failure_or_cancellation_is_safe_and_never_reports_success(bool cancel)
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        await fixture.Sync(db, new Provider(FullPull())).RunManualAsync("admin", default);
        await fixture.Worker.ProcessAsync(await fixture.Take(), (_, _) => cancel
            ? Task.FromException<bool>(new OperationCanceledException())
            : Task.FromException<bool>(new HttpRequestException("SECRET credential and raw upstream body")), default);
        var result = await fixture.Read();
        Assert.Equal(cancel ? "interrupted" : "failed", result.Run!.State);
        Assert.Null(result.LastSuccessfulAt);
        Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(result));
        Assert.NotNull(result.Run.CompletedAt);
    }

    [Fact]
    public async Task Personal_refresh_never_creates_or_replaces_full_archive_progress()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        await fixture.Sync(db, new Provider(FullPull())).RunPersonalAsync(VendorQuoteTestFixture.Editor, default);
        Assert.Empty(await db.Set<PastEstimateSyncProgress>().ToListAsync());
        Assert.Null((await fixture.Read()).Run);
        Assert.Null((await db.FulcrumQuoteSyncRuns.SingleAsync()).FullArchiveSourceCount);
    }

    [Fact]
    public async Task Stale_restart_is_projected_without_get_writes_then_persisted_and_cannot_be_revived_by_old_owner()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        var id = Guid.NewGuid();
        await fixture.Tracker.BeginAsync(id, "manual", default);
        await fixture.Tracker.QueueAsync(id, 2, default);
        fixture.Clock.Now += TimeSpan.FromMinutes(4);
        await fixture.Tracker.PulseAsync(default);
        Assert.Equal("queued", (await fixture.Read()).Run!.State);
        fixture.Clock.Now += TimeSpan.FromMinutes(6);
        Assert.Equal("interrupted", (await fixture.Read()).Run!.State);
        await using var db = fixture.Db();
        Assert.Equal("queued", (await db.Set<PastEstimateSyncProgress>().AsNoTracking().SingleAsync()).State);
        var restarted = new PastEstimateProgressTracker(fixture.Services.GetRequiredService<IServiceScopeFactory>(), fixture.Clock);
        await restarted.PulseAsync(default);
        Assert.Equal("interrupted", (await db.Set<PastEstimateSyncProgress>().AsNoTracking().SingleAsync()).State);
        await Assert.ThrowsAsync<OperationCanceledException>(() => fixture.Tracker.LoadingAsync(id, default));
        await fixture.Tracker.FinishAsync(id, "completed");
        Assert.Equal("interrupted", (await fixture.Read()).Run!.State);
        Assert.Null((await fixture.Read()).LastSuccessfulAt);
    }

    [Fact]
    public async Task Shutdown_and_incomplete_counts_cannot_be_mistaken_for_success_and_disabled_schedule_has_no_next_time()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        var first = Guid.NewGuid();
        await fixture.Tracker.BeginAsync(first, "scheduled", default);
        await fixture.Tracker.QueueAsync(first, 2, default);
        await fixture.Tracker.LoadingAsync(first, default);
        await fixture.Tracker.RecordAsync(first, true, default);
        await fixture.Tracker.FinishAsync(first, "completed");
        Assert.Equal("partial", (await fixture.Read()).Run!.State);
        fixture.Clock.Now += TimeSpan.FromSeconds(1);
        await fixture.Tracker.BeginAsync(Guid.NewGuid(), "manual", default);
        await fixture.Tracker.InterruptOwnedAsync(default);
        var result = await fixture.Read(enabled: false);
        Assert.Equal("interrupted", result.Run!.State);
        Assert.False(result.ScheduleEnabled);
        Assert.Null(result.NextScheduledAt);
        Assert.Null(result.LastSuccessfulAt);
    }

    [Fact]
    public async Task Pull_failure_is_durable_before_archive_queue_and_exposes_no_exception_details()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        var provider = new Provider(FullPull()) { Pull = _ => throw new HttpRequestException("SECRET") };
        await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Sync(db, provider).RunManualAsync("admin", default));
        var result = await fixture.Read();
        Assert.Equal("failed", result.Run!.State);
        Assert.Equal("quotes", result.Run.Stage);
        Assert.Null(result.Run.TotalQuotes);
        Assert.DoesNotContain("SECRET", JsonSerializer.Serialize(result));
        Assert.Null(result.LastSuccessfulAt);
    }

    [Fact]
    public async Task Empty_full_pull_finishes_only_after_empty_archive_callback()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        await fixture.Sync(db, new Provider(new([], 0, [], []))).RunManualAsync("admin", default);
        Assert.Equal("queued", (await fixture.Read()).Run!.State);
        await fixture.Worker.ProcessAsync(await fixture.Take(), Admit, default);
        var result = await fixture.Read();
        Assert.Equal("completed", result.Run!.State);
        Assert.Equal(0, result.Run.TotalQuotes);
        Assert.Equal(0, result.Run.ProcessedQuotes);
        Assert.NotNull(result.LastSuccessfulAt);
    }

    [Fact]
    public async Task Failed_cleanup_preserves_original_failure_and_stops_heartbeating_the_abandoned_run()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        var original = new HttpRequestException("Original upstream failure");
        var provider = new Provider(FullPull()) { Pull = _ => { fixture.Failures.Unavailable = true; throw original; } };
        var thrown = await Assert.ThrowsAsync<HttpRequestException>(() => fixture.Sync(db, provider).RunManualAsync("admin", default));
        Assert.Same(original, thrown);
        fixture.Failures.Unavailable = false;
        Assert.Equal("pulling", (await fixture.Read()).Run!.State); // Both terminal writes failed.
        fixture.Clock.Now += TimeSpan.FromMinutes(6);
        await fixture.Tracker.PulseAsync(default); // Must expire, never keep a dead action alive.
        Assert.Equal("interrupted", (await fixture.Read()).Run!.State);
        Assert.Null((await fixture.Read()).LastSuccessfulAt);
    }

    [Fact]
    public async Task Busy_scheduled_noop_does_not_replace_the_running_manual_module_activity()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        var activity = new FulcrumSyncActivityTracker(fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            sp => sp.GetRequiredService<EstimatingAccessDbContext>().Database.GetDbConnection(), fixture.Clock, NullLogger<FulcrumSyncActivityTracker>.Instance);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Provider(FullPull()) { Pull = async ct => { entered.SetResult(); await release.Task.WaitAsync(ct); return FullPull(); } };
        var sync = fixture.Sync(db, provider, activity);
        var manual = sync.RunManualAsync("admin", default);
        await entered.Task;
        try
        {
            var before = Assert.Single(await activity.ReadAsync(default));
            Assert.Equal("running", before.State);
            await sync.RunScheduledAsync(fixture.Clock.Now.AddMinutes(20), default);
            var after = Assert.Single(await activity.ReadAsync(default));
            Assert.Equal(before.RunId, after.RunId);
            Assert.Equal("running", after.State);
            Assert.Equal("manual", after.Trigger);
        }
        finally { release.SetResult(); await manual; }
    }

    [Fact]
    public async Task Duplicate_claim_inside_the_tracking_callback_is_failed_not_completed()
    {
        await using var fixture = await ProgressFixture.CreateAsync();
        await using var db = fixture.Db();
        var activity = new FulcrumSyncActivityTracker(fixture.Services.GetRequiredService<IServiceScopeFactory>(),
            sp => sp.GetRequiredService<EstimatingAccessDbContext>().Database.GetDbConnection(), fixture.Clock,
            NullLogger<FulcrumSyncActivityTracker>.Instance);
        var sync = fixture.Sync(db, new Provider(FullPull()), activity);
        await sync.RunManualAsync("admin", default);
        var original = (await fixture.Read()).Run!.Id;
        await Assert.ThrowsAsync<EnterpriseQuoteSyncAlreadyRunningException>(() => sync.RunManualAsync("admin", default));
        Assert.Equal("failed", Assert.Single(await activity.ReadAsync(default)).State);
        Assert.Equal(original, (await fixture.Read()).Run!.Id);
        Assert.Equal("queued", (await fixture.Read()).Run!.State);
    }

    private static async Task<bool> Admit(Func<CancellationToken, Task> action, CancellationToken ct)
    { await action(ct); return true; }

    private static EnterpriseQuotePullResult FullPull()
    {
        var snapshots = Enumerable.Range(1, 2).Select(number => new FulcrumQuoteSnapshot(
            new FulcrumQuoteDto("q" + number, 5000 + number, "customer", "open", 100, null, null,
                ModifiedUtc: DateTimeOffset.Parse("2026-12-01T00:00:00Z")), null)).ToArray();
        var rows = FulcrumQuoteMapper.Map(snapshots, new Dictionary<int, EstimatingQuoteHistoryRecord>(), new FulcrumQuoteSyncOptions()).Rows;
        return new(rows, 2, [], snapshots);
    }

    private sealed class Provider(EnterpriseQuotePullResult result) : IEstimatingQuoteProvider
    {
        public string ProviderName => EnterpriseProviderNames.Fulcrum;
        public string RouteName => EnterpriseDataRoutes.EstimatingQuotes;
        public Func<CancellationToken, Task<EnterpriseQuotePullResult>>? Pull { get; set; }
        public Task<EnterpriseQuotePullResult> PullAsync(CancellationToken ct) => Pull?.Invoke(ct) ?? Task.FromResult(result);
    }

    internal sealed class ProgressFixture : IAsyncDisposable
    {
        private readonly string path = Path.Combine(Path.GetTempPath(), "arda-progress-test-" + Guid.NewGuid().ToString("N") + ".db");
        internal MutableClock Clock { get; } = new();
        internal Handler HttpHandler { get; } = new();
        internal FailureInterceptor Failures { get; } = new();
        internal string ConnectionString => "Data Source=" + path + ";Pooling=False";
        internal ServiceProvider Services { get; private set; } = null!;
        internal PastEstimateProgressTracker Tracker => Services.GetRequiredService<PastEstimateProgressTracker>();
        internal PastEstimateBackfillQueue Queue => Services.GetRequiredService<PastEstimateBackfillQueue>();
        internal PastEstimateBackfillWorker Worker => new(Queue, Services.GetRequiredService<IServiceScopeFactory>(), null!, Tracker,
            NullLogger<PastEstimateBackfillWorker>.Instance);
        internal EstimatingAccessDbContext Db() => new(new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(ConnectionString).AddInterceptors(Failures).Options);

        internal static async Task<ProgressFixture> CreateAsync()
        {
            var fixture = new ProgressFixture();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddScoped(_ => fixture.Db());
            services.AddSingleton<TimeProvider>(fixture.Clock);
            services.AddSingleton<PastEstimateProgressTracker>();
            services.AddSingleton<PastEstimateBackfillQueue>();
            services.AddSingleton(new HttpClient(fixture.HttpHandler));
            services.AddScoped(sp => new FulcrumQuoteGenerationClient(sp.GetRequiredService<HttpClient>(),
                Options.Create(new FulcrumQuoteSyncOptions()), new Credentials()));
            services.AddScoped<PastEstimateArchive>();
            fixture.Services = services.BuildServiceProvider();
            await using var db = fixture.Db();
            await db.Database.EnsureCreatedAsync();
            await PastEstimateProgressSchema.InitializeAsync(db, default);
            await PastEstimateProgressSchema.InitializeAsync(db, default);
            return fixture;
        }

        internal EnterpriseQuoteSyncService Sync(EstimatingAccessDbContext db, IEstimatingQuoteProvider provider,
            FulcrumSyncActivityTracker? activity = null) =>
            new(db, new(db, new EstimatingHistoryReviewStore()), [provider], new ActiveProvider(),
                NullLogger<EnterpriseQuoteSyncService>.Instance, Queue, Tracker, Clock, activity);

        internal async Task<PastEstimateProgressDto> Read(bool enabled = true)
        {
            await using var db = Db();
            return await PastEstimateProgressQueries.ReadAsync(db, new() { Enabled = enabled }, Clock, default);
        }

        internal async Task<PastEstimateBackfillQueue.Work> Take()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await using var reader = Queue.ReadAsync(timeout.Token).GetAsyncEnumerator();
            Assert.True(await reader.MoveNextAsync());
            return reader.Current;
        }

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync();
            File.Delete(path);
        }
    }

    internal sealed class MutableClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.Parse("2026-12-09T17:01:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }
    internal sealed class FailureInterceptor : DbCommandInterceptor
    {
        internal bool Unavailable { get; set; }
        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken ct = default) =>
            Unavailable ? throw new SqliteException("Synthetic unavailable database", 5) : ValueTask.FromResult(result);
    }
    internal sealed class Handler : HttpMessageHandler
    {
        internal int Requests { get; private set; }
        internal string? FailSource { get; set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath;
            var fail = FailSource is not null && path == $"/api/quotes/{FailSource}/fee-line-items/list";
            return Task.FromResult(new HttpResponseMessage(fail ? HttpStatusCode.NotFound : HttpStatusCode.OK)
                { Content = JsonContent.Create(Array.Empty<object>()) });
        }
    }
    private sealed class Credentials : IIntegrationCredentialReader
    {
        public Task<string?> GetSecretAsync(string name, CancellationToken ct = default) => Task.FromResult<string?>("synthetic");
    }
    private sealed class ActiveProvider : IEnterpriseProviderSource
    {
        public Task<string> GetActiveProviderAsync(CancellationToken ct) => Task.FromResult(EnterpriseProviderNames.Fulcrum);
    }
}
