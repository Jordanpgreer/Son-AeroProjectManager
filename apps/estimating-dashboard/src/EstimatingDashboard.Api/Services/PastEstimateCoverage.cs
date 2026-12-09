using EstimatingDashboard.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed record PastEstimateCoverage(int StoredQuotes, int? LastFullPullQuotes, DateTime? LastFullPullUtc)
{
    internal static async Task<PastEstimateCoverage> ReadAsync(EstimatingAccessDbContext db, CancellationToken ct,
        int? storedCount = null)
    {
        var stored = storedCount ?? await db.PastEstimateVersions.CountAsync(version => version.IsCurrent, ct);
        // SQLite's EF provider cannot order DateTimeOffset. The persisted completion stamps are always UTC.
        const string predicate = """
            FROM FulcrumQuoteSyncRuns
            WHERE ProviderName = 'Fulcrum' AND Status = 'Completed'
                AND FullArchiveSourceCount IS NOT NULL AND CompletedAt IS NOT NULL
            ORDER BY CompletedAt DESC
            """;
        var query = db.Database.IsSqlServer()
            ? "SELECT TOP (1) FullArchiveSourceCount, CompletedAt " + predicate
            : "SELECT FullArchiveSourceCount, CompletedAt " + predicate + " LIMIT 1";
        var pulls = await db.Database.SqlQueryRaw<FullPull>(query).ToListAsync(ct);
        var pull = pulls.SingleOrDefault();
        return new(stored, pull?.FullArchiveSourceCount, pull?.CompletedAt.UtcDateTime);
    }

    private sealed record FullPull(int FullArchiveSourceCount, DateTimeOffset CompletedAt);
}
