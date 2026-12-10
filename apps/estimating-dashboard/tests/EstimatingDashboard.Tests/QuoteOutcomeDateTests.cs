using System.Text.Json;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Tests;

public sealed class QuoteOutcomeDateTests
{
    [Fact]
    public async Task Closed_date_follows_the_report_and_cannot_be_carried_over_to_a_different_outcome()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var db = fixture.Db;
        var importer = new EstimatingHistoryImportService(db, new());
        var march = new DateTime(2026, 3, 31);
        const string dated = """{"closedDate":"2026-03-31T23:30:00-07:00"}""";
        async Task<DateTime?> Pull(string status, string? reportJson)
        {
            var report = reportJson is null ? null : JsonSerializer.Deserialize<FulcrumQuoteReportDto>(
                reportJson, new JsonSerializerOptions(JsonSerializerDefaults.Web));
            var snapshot = new FulcrumQuoteSnapshot(new("test-9000", 9000, "buyer", status, 50m, null, null), report);
            var prior = await db.QuoteHistory.AsNoTracking().Where(q => q.QuoteNumber == 9000).ToDictionaryAsync(q => q.QuoteNumber);
            var mapped = FulcrumQuoteMapper.Map([snapshot], prior, new());
            await importer.ApplyAutomatedAsync(mapped.Rows, "Fulcrum", "test", default);
            return await db.QuoteHistory.AsNoTracking().Where(q => q.QuoteNumber == 9000).Select(q => q.OutcomeDate).SingleAsync();
        }

        Assert.Null(await Pull("Sent", "{}"));
        Assert.Equal(march, await Pull("Won", dated));
        Assert.Equal(march, await Pull("Won", "{}"));
        Assert.Equal(march, await Pull("Won", null));
        Assert.Null(await Pull("Won", """{"closedDate":null}"""));
        Assert.Equal(march, await Pull("Won", dated));
        Assert.Null(await Pull("Lost", null));
        Assert.Equal(march, await Pull("Lost", dated));
        Assert.Null(await Pull("Sent", dated));
    }

    [Fact]
    public async Task Upgrade_recovers_matching_current_archived_decisions_once()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var db = fixture.Db;
        var records = await db.QuoteHistory.OrderBy(q => q.Id).ToArrayAsync();
        foreach (var row in records) row.QuoteStatus = "Won";
        void AddVersion(int index, string status, bool current, string source) =>
            db.PastEstimateVersions.Add(new()
            {
                SourceId = source, QuoteNumber = records[index].QuoteNumber, IsCurrent = current,
                VersionLabel = "Rev A", SourceStamp = "snapshot", SearchText = "", Outcome = status,
                DocumentJson = """{"closedDate":"2026-03-31T00:00:00"}"""
            });
        AddVersion(0, "Won", true, records[0].SourceId);
        AddVersion(1, "Lost", true, records[1].SourceId);
        AddVersion(1, "Won", false, records[1].SourceId);
        AddVersion(2, "Won", true, "different-source");
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE EstimatingQuoteHistory DROP COLUMN OutcomeDate");
        await QuoteOutcomeDateSchema.InitializeAsync(db, default);
        var dates = await db.QuoteHistory.OrderBy(q => q.Id).Select(q => q.OutcomeDate).ToArrayAsync();
        Assert.Equal(new DateTime?[] { new(2026, 3, 31), null, null }, dates);
        await db.QuoteHistory.ExecuteUpdateAsync(set => set.SetProperty(q => q.OutcomeDate, (DateTime?)null));
        await QuoteOutcomeDateSchema.InitializeAsync(db, default);
        Assert.False(await db.QuoteHistory.AnyAsync(q => q.OutcomeDate.HasValue));
    }
}
