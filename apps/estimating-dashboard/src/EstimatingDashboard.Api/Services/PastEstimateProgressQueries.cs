using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Api.Services;

internal sealed record PastEstimateProgressDto(DateTime ObservedAt, int StoredQuotes, bool ScheduleEnabled,
    DateTime? NextScheduledAt, DateTime? LastSuccessfulAt, PastEstimateRunDto? Run);
internal sealed record PastEstimateRunDto(Guid Id, string Trigger, string State, string Stage,
    DateTime StartedAt, DateTime UpdatedAt, DateTime? CompletedAt, int? TotalQuotes,
    int ProcessedQuotes, int SucceededQuotes, int FailedQuotes, string Message);

internal static class PastEstimateProgressQueries
{
    internal static async Task<PastEstimateProgressDto> ReadAsync(EstimatingAccessDbContext db,
        UniversalFulcrumSyncOptions options, TimeProvider clock, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var stored = await db.PastEstimateVersions.CountAsync(row => row.IsCurrent, ct);
        var runs = db.Set<PastEstimateSyncProgress>().AsNoTracking();
        var successful = await runs.Where(row => row.State == "completed")
            .OrderByDescending(row => row.CompletedAt).Select(row => row.CompletedAt).FirstOrDefaultAsync(ct);
        var latest = await runs.OrderByDescending(row => row.StartedAt).ThenByDescending(row => row.Id).FirstOrDefaultAsync(ct);
        PastEstimateRunDto? run = null;
        if (latest is not null)
        {
            var stale = PastEstimateProgressTracker.ActiveStates.Contains(latest.State)
                && latest.UpdatedAt <= now.UtcDateTime - PastEstimateProgressTracker.StaleAfter;
            run = new(latest.Id, latest.Trigger, stale ? "interrupted" : latest.State, latest.Stage,
                Utc(latest.StartedAt), Utc(latest.UpdatedAt), Utc(stale ? latest.UpdatedAt + PastEstimateProgressTracker.StaleAfter : latest.CompletedAt),
                latest.TotalQuotes, latest.ProcessedQuotes, latest.SucceededQuotes, latest.FailedQuotes,
                Message(stale ? "interrupted" : latest.State, stale ? "stale" : latest.MessageCode));
        }
        return new(now.UtcDateTime, stored, options.Enabled, options.Enabled ? options.NextBoundary(now).UtcDateTime : null,
            Utc(successful), run);
    }

    private static DateTime Utc(DateTime value) => DateTime.SpecifyKind(value, DateTimeKind.Utc);
    private static DateTime? Utc(DateTime? value) => value.HasValue ? Utc(value.Value) : null;
    private static string Message(string state, string? code) => (state, code) switch
    {
        ("pulling", _) => "Pulling the full quote list from Fulcrum.",
        ("queued", _) => "Quote data was saved. Archive loading is queued.",
        ("loading", _) => "Loading quote details into the archive.",
        ("completed", _) => "This run finished checking and saving all archive quotes.",
        ("partial", _) => "Some quotes were saved, but this run could not finish successfully. The next full sync will retry.",
        ("superseded", _) => "A newer full quote pull replaced this queued archive run.",
        ("interrupted", "coordinator-skipped") => "Archive loading was deferred because another run owns this cycle or Fulcrum is unavailable. The next full sync will retry.",
        ("interrupted", _) => "This run stopped before completion. The next full sync will retry.",
        _ => "This run could not finish. Existing archive records were retained; the next full sync will retry."
    };
}
