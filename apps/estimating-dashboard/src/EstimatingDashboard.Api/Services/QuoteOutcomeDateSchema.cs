using EstimatingDashboard.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal static class QuoteOutcomeDateSchema
{
    internal static async Task InitializeAsync(EstimatingAccessDbContext db, CancellationToken ct)
    {
        var sqlite = db.Database.IsSqlite();
        if (!sqlite && !db.Database.IsSqlServer()) return;
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!sqlite)
            await db.Database.ExecuteSqlRawAsync("""
                DECLARE @lockResult int;
                EXEC @lockResult = sys.sp_getapplock @Resource = N'Arda.EstimatingQuoteHistory.OutcomeDate',
                    @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 30000;
                IF @lockResult < 0 THROW 51000, 'Could not initialize quote outcome dates.', 1;
                """, ct);
        var columnCount = await db.Database.SqlQueryRaw<int>(sqlite
            ? "SELECT COUNT(*) AS Value FROM pragma_table_info('EstimatingQuoteHistory') WHERE name = 'OutcomeDate'"
            : "SELECT COUNT(*) AS Value FROM sys.columns WHERE object_id = OBJECT_ID(N'EstimatingQuoteHistory') AND name = 'OutcomeDate'")
            .SingleAsync(ct);
        if (columnCount == 0)
        {
            await db.Database.ExecuteSqlRawAsync(sqlite
                ? "ALTER TABLE EstimatingQuoteHistory ADD OutcomeDate TEXT NULL"
                : "ALTER TABLE EstimatingQuoteHistory ADD OutcomeDate datetime2 NULL", ct);
            // Use the current archive snapshot only when the source, quote number, and decision all agree.
            // Adding the column and populating it atomically keeps retries from restoring a subsequently cleared date.
            await db.Database.ExecuteSqlRawAsync(sqlite ? SqliteBackfill : SqlServerBackfill, ct);
        }
        await tx.CommitAsync(ct);
    }

    private const string SqliteBackfill = """
        UPDATE EstimatingQuoteHistory AS h
        SET OutcomeDate = date(substr(json_extract(CASE WHEN json_valid(v.DocumentJson) THEN v.DocumentJson END, '$.closedDate'), 1, 10))
        FROM PastEstimateVersions AS v
        WHERE v.IsCurrent = 1 AND h.SourceId = v.SourceId AND h.QuoteNumber = v.QuoteNumber
            AND upper(trim(h.QuoteStatus)) IN ('WON', 'LOST') AND upper(trim(v.Outcome)) = upper(trim(h.QuoteStatus))
        """;

    private const string SqlServerBackfill = """
        UPDATE h SET OutcomeDate = TRY_CONVERT(date,
            LEFT(JSON_VALUE(CASE WHEN ISJSON(v.DocumentJson) = 1 THEN v.DocumentJson END, '$.closedDate'), 10), 23)
        FROM EstimatingQuoteHistory AS h
        INNER JOIN PastEstimateVersions AS v ON h.SourceId = v.SourceId AND h.QuoteNumber = v.QuoteNumber
        WHERE v.IsCurrent = 1 AND UPPER(LTRIM(RTRIM(h.QuoteStatus))) IN ('WON', 'LOST')
            AND UPPER(LTRIM(RTRIM(v.Outcome))) = UPPER(LTRIM(RTRIM(h.QuoteStatus)))
        """;
}
