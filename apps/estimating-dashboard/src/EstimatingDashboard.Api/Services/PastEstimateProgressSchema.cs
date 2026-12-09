using EstimatingDashboard.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal static class PastEstimateProgressSchema
{
    internal static Task InitializeAsync(EstimatingAccessDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer() ? SqlServer : Sqlite, ct);

    private const string SqlServer = """
        DECLARE @lockResult int;
        EXEC @lockResult = sys.sp_getapplock @Resource = N'Arda.PastEstimateSyncProgress.Schema',
            @LockMode = 'Exclusive', @LockOwner = 'Session', @LockTimeout = 30000;
        IF @lockResult < 0 THROW 51000, 'Could not initialize archive progress.', 1;
        BEGIN TRY
        IF OBJECT_ID(N'PastEstimateSyncProgress', N'U') IS NULL
        BEGIN
            CREATE TABLE PastEstimateSyncProgress (
                Id uniqueidentifier NOT NULL PRIMARY KEY, [Trigger] nvarchar(16) NOT NULL,
                State nvarchar(16) NOT NULL, Stage nvarchar(16) NOT NULL, Owner nvarchar(32) NOT NULL,
                StartedAt datetime2 NOT NULL, UpdatedAt datetime2 NOT NULL, CompletedAt datetime2 NULL,
                TotalQuotes int NULL, ProcessedQuotes int NOT NULL, SucceededQuotes int NOT NULL,
                FailedQuotes int NOT NULL, MessageCode nvarchar(40) NULL);
            CREATE INDEX IX_PastEstimateSyncProgress_StartedAt ON PastEstimateSyncProgress(StartedAt);
        END
        EXEC sys.sp_releaseapplock @Resource = N'Arda.PastEstimateSyncProgress.Schema', @LockOwner = 'Session';
        END TRY
        BEGIN CATCH
            EXEC sys.sp_releaseapplock @Resource = N'Arda.PastEstimateSyncProgress.Schema', @LockOwner = 'Session';
            THROW;
        END CATCH;
        """;
    private const string Sqlite = """
        CREATE TABLE IF NOT EXISTS PastEstimateSyncProgress (
            Id TEXT NOT NULL PRIMARY KEY, "Trigger" TEXT NOT NULL, State TEXT NOT NULL, Stage TEXT NOT NULL,
            Owner TEXT NOT NULL, StartedAt TEXT NOT NULL, UpdatedAt TEXT NOT NULL, CompletedAt TEXT NULL,
            TotalQuotes INTEGER NULL, ProcessedQuotes INTEGER NOT NULL, SucceededQuotes INTEGER NOT NULL,
            FailedQuotes INTEGER NOT NULL, MessageCode TEXT NULL);
        CREATE INDEX IF NOT EXISTS IX_PastEstimateSyncProgress_StartedAt ON PastEstimateSyncProgress(StartedAt);
        """;
}
