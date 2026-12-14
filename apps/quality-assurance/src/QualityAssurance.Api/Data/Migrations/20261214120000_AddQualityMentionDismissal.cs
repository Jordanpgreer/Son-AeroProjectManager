using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace QualityAssurance.Api.Data.Migrations;

[DbContext(typeof(QualityAssuranceDbContext))]
[Migration("20261214120000_AddQualityMentionDismissal")]
public sealed class AddQualityMentionDismissal : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "DismissedAt",
            table: "QualityMentionNotifications",
            type: ActiveProvider == "Microsoft.EntityFrameworkCore.Sqlite" ? "TEXT" : "datetimeoffset",
            nullable: true);

        // Before dismissal had its own state, read local mentions were hidden.
        // Preserve that history once, without changing read or delivery timestamps.
        migrationBuilder.Sql("""
            UPDATE "QualityMentionNotifications"
            SET "DismissedAt" = "ReadAt"
            WHERE "ReadAt" IS NOT NULL AND "DismissedAt" IS NULL
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        migrationBuilder.DropColumn(name: "DismissedAt", table: "QualityMentionNotifications");
}
