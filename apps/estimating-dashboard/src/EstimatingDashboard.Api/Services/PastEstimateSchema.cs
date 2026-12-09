using EstimatingDashboard.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal static class PastEstimateSchema
{
    public static async Task InitializeAsync(EstimatingAccessDbContext db, CancellationToken ct = default)
    {
        if (db.Database.IsSqlite())
        {
            await db.Database.ExecuteSqlRawAsync(Sqlite, ct);
            var columns = await db.Database.SqlQueryRaw<string>(
                "SELECT name AS Value FROM pragma_table_info('PastEstimateVersions')").ToListAsync(ct);
            if (!columns.Contains("RevisionDate", StringComparer.OrdinalIgnoreCase))
                await db.Database.ExecuteSqlRawAsync("ALTER TABLE PastEstimateVersions ADD RevisionDate TEXT NULL", ct);
            await db.Database.ExecuteSqlRawAsync("""
                CREATE UNIQUE INDEX IF NOT EXISTS IX_PastEstimateVersions_SourceId_SourceStamp
                ON PastEstimateVersions(SourceId, SourceStamp) WHERE RevisionDate IS NOT NULL;
                """, ct);
            return;
        }
        await db.Database.ExecuteSqlRawAsync(SqlServer, ct);
    }

    private const string Sqlite = """
        CREATE TABLE IF NOT EXISTS PastEstimateVersions (
            Id INTEGER PRIMARY KEY AUTOINCREMENT, SourceId TEXT NOT NULL, QuoteNumber INTEGER NOT NULL,
            IsCurrent INTEGER NOT NULL, VersionLabel TEXT NOT NULL, SourceRevision TEXT NULL, CapturedUtc TEXT NOT NULL,
            SourceStamp TEXT NOT NULL, SearchText TEXT NOT NULL, Customer TEXT, SalesPerson TEXT, Estimator TEXT,
            Outcome TEXT, RfqReference TEXT, ReceivedDate TEXT, AssignedDate TEXT, CompletedDate TEXT, DueDate TEXT,
            Total TEXT, Currency TEXT, DocumentJson TEXT NOT NULL
        );
        CREATE UNIQUE INDEX IF NOT EXISTS IX_PastEstimateVersions_SourceId ON PastEstimateVersions(SourceId) WHERE IsCurrent = 1;
        CREATE INDEX IF NOT EXISTS IX_PastEstimateVersions_QuoteNumber_IsCurrent ON PastEstimateVersions(QuoteNumber, IsCurrent);
        """;

    private const string SqlServer = """
        IF OBJECT_ID(N'PastEstimateVersions', N'U') IS NULL
        BEGIN
            CREATE TABLE PastEstimateVersions (
                Id bigint IDENTITY PRIMARY KEY, SourceId nvarchar(100) NOT NULL, QuoteNumber int NOT NULL,
                IsCurrent bit NOT NULL, VersionLabel nvarchar(200) NOT NULL, SourceRevision nvarchar(200) NULL,
                CapturedUtc datetime2 NOT NULL, SourceStamp nvarchar(64) NOT NULL, SearchText nvarchar(max) NOT NULL,
                Customer nvarchar(max), SalesPerson nvarchar(max), Estimator nvarchar(max), Outcome nvarchar(max),
                RfqReference nvarchar(max), ReceivedDate datetime2, AssignedDate datetime2, CompletedDate datetime2,
                DueDate datetime2, Total decimal(28,8), Currency nvarchar(32), DocumentJson nvarchar(max) NOT NULL
            );
            CREATE UNIQUE INDEX IX_PastEstimateVersions_SourceId ON PastEstimateVersions(SourceId) WHERE IsCurrent = 1;
            CREATE INDEX IX_PastEstimateVersions_QuoteNumber_IsCurrent ON PastEstimateVersions(QuoteNumber, IsCurrent);
        END
        IF COL_LENGTH(N'PastEstimateVersions', N'RevisionDate') IS NULL
            ALTER TABLE PastEstimateVersions ADD RevisionDate date NULL;
        IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE object_id = OBJECT_ID(N'PastEstimateVersions')
            AND name = N'IX_PastEstimateVersions_SourceId_SourceStamp')
            EXEC(N'CREATE UNIQUE INDEX IX_PastEstimateVersions_SourceId_SourceStamp
                ON PastEstimateVersions(SourceId, SourceStamp) WHERE RevisionDate IS NOT NULL');
        """;
}
