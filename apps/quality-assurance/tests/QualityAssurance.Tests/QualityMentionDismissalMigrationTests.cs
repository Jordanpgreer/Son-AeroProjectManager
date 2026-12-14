using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using QualityAssurance.Api.Data;

namespace QualityAssurance.Tests;

public sealed class QualityMentionDismissalMigrationTests
{
    [Fact]
    public async Task Upgrade_preserves_legacy_hidden_rows_and_all_existing_read_and_delivery_timestamps()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new QualityAssuranceDbContext(new DbContextOptionsBuilder<QualityAssuranceDbContext>().UseSqlite(connection).Options);
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync("20261015130000_SeparateQualityOperationalTeams");
        await db.Database.ExecuteSqlRawAsync("""
            INSERT INTO QualityShipments
                (Id, Status, SalesOrderNumber, PartNumber, Customer, TaskType, IsShipped, Version,
                 CreatedAt, CreatedByAccountName, CreatedByDisplayName, UpdatedAt, UpdatedByAccountName, UpdatedByDisplayName,
                 IsOperationalTeamAssignment)
            VALUES (1, 'WIP', 'SO100-1', 'PART', 'Customer', 'General', 0, 1,
                '2026-10-01T10:00:00-06:00', 'TEST\one', 'One', '2026-10-01T10:00:00-06:00', 'TEST\one', 'One', 0);
            INSERT INTO QualityShipmentComments
                (Id, ShipmentId, Body, AuthorUserId, AuthorAccountName, AuthorDisplayName, CreatedAt, IsLegacyImport)
            VALUES (1, 1, 'Review shipment', 1, 'TEST\one', 'One', '2026-10-01T10:00:00-06:00', 0);
            INSERT INTO QualityMentionNotifications
                (Id, RecipientUserId, RecipientAccountName, ShipmentId, CommentId, ActorAccountName,
                 ActorDisplayName, BodyPreview, CreatedAt, ReadAt, PortalPushPublishedAt)
            VALUES
                (1, 2, 'TEST\two', 1, 1, 'TEST\one', 'One', 'Read locally', '2026-10-01T10:00:00-06:00', '2026-10-02T11:00:00-06:00', NULL),
                (2, 2, 'TEST\two', 1, 1, 'TEST\one', 'One', 'Unread locally', '2026-10-01T10:00:00-06:00', NULL, NULL),
                (3, 2, 'TEST\two', 1, 1, 'TEST\one', 'One', 'Read published', '2026-10-01T10:00:00-06:00', '2026-10-02T11:00:00-06:00', '2026-10-01T10:01:00-06:00'),
                (4, 2, 'TEST\two', 1, 1, 'TEST\one', 'One', 'Unread published', '2026-10-01T10:00:00-06:00', NULL, '2026-10-01T10:01:00-06:00');
            """);

        await migrator.MigrateAsync();
        var rows = await db.MentionNotifications.AsNoTracking().OrderBy(row => row.Id).ToListAsync();
        Assert.Equal(4, rows.Count);
        Assert.Equal(DateTimeOffset.Parse("2026-10-02T11:00:00-06:00"), rows[0].ReadAt);
        Assert.Equal(rows[0].ReadAt, rows[0].DismissedAt);
        Assert.Equal(rows[0].ReadAt, rows[2].ReadAt);
        Assert.Equal(rows[2].ReadAt, rows[2].DismissedAt);
        Assert.Null(rows[1].ReadAt);
        Assert.Null(rows[1].DismissedAt);
        Assert.Null(rows[3].ReadAt);
        Assert.Null(rows[3].DismissedAt);
        Assert.Null(rows[0].PortalPushPublishedAt);
        Assert.Null(rows[1].PortalPushPublishedAt);
        Assert.Equal(DateTimeOffset.Parse("2026-10-01T10:01:00-06:00"), rows[2].PortalPushPublishedAt);
        Assert.Equal(rows[2].PortalPushPublishedAt, rows[3].PortalPushPublishedAt);

        // Applying an already-applied migration must not hide newly read mentions.
        await db.Database.ExecuteSqlRawAsync("UPDATE QualityMentionNotifications SET ReadAt = '2026-12-14T12:00:00+00:00' WHERE Id = 2");
        await migrator.MigrateAsync();
        Assert.Null((await db.MentionNotifications.AsNoTracking().SingleAsync(row => row.Id == 2)).DismissedAt);
    }

    [Fact]
    public void Sql_server_script_adds_nullable_native_timestamp_and_only_backfills_dismissal()
    {
        using var db = new QualityAssuranceDbContext(new DbContextOptionsBuilder<QualityAssuranceDbContext>()
            .UseSqlServer("Server=(local);Database=QualityMigrationValidation;Integrated Security=True;TrustServerCertificate=True").Options);
        var script = db.Database.GetService<IMigrator>().GenerateScript(
            "20261015130000_SeparateQualityOperationalTeams", "20261214120000_AddQualityMentionDismissal",
            MigrationsSqlGenerationOptions.Idempotent);

        Assert.Contains("ALTER TABLE [QualityMentionNotifications] ADD [DismissedAt] datetimeoffset NULL;", script);
        Assert.Contains("SET \"DismissedAt\" = \"ReadAt\"", script);
        Assert.Contains("WHERE \"ReadAt\" IS NOT NULL AND \"DismissedAt\" IS NULL", script);
        Assert.DoesNotContain("SET \"ReadAt\"", script);
        Assert.DoesNotContain("PortalPushPublishedAt", script);
        Assert.DoesNotContain("DELETE", script, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("IF NOT EXISTS", script);
    }
}
