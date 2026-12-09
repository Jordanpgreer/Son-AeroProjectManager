using EstimatingDashboard.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal static class PastEstimateRevisionFileSchema
{
    public static Task InitializeAsync(EstimatingAccessDbContext db, CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync(db.Database.IsSqlServer() ? SqlServer : Sqlite, ct);

    private const string Sqlite = """
        CREATE TABLE IF NOT EXISTS PastEstimateRevisionFiles (
            Id INTEGER PRIMARY KEY, SourceId TEXT NOT NULL, RevisionLabel TEXT NOT NULL,
            RevisionKey TEXT NOT NULL, FileName TEXT NOT NULL, Sha256 TEXT NOT NULL,
            Content BLOB NOT NULL, UploadedUtc TEXT NOT NULL, UploadedBy TEXT NOT NULL,
            UNIQUE(SourceId, RevisionKey));
        """;
    private const string SqlServer = """
        IF OBJECT_ID('PastEstimateRevisionFiles','U') IS NULL
        CREATE TABLE PastEstimateRevisionFiles (
            Id bigint IDENTITY PRIMARY KEY, SourceId nvarchar(100) NOT NULL, RevisionLabel nvarchar(80) NOT NULL,
            RevisionKey nvarchar(80) NOT NULL, FileName nvarchar(160) NOT NULL, Sha256 nvarchar(64) NOT NULL,
            Content varbinary(max) NOT NULL, UploadedUtc datetime2 NOT NULL, UploadedBy nvarchar(160) NOT NULL,
            UNIQUE(SourceId, RevisionKey));
        """;
}
