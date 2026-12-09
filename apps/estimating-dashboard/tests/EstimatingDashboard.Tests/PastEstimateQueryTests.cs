using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Endpoints;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace EstimatingDashboard.Tests;

public sealed class PastEstimateQueryTests
{
    [Fact]
    public async Task Coverage_uses_the_last_successful_full_Fulcrum_pull_and_counts_current_records()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        fixture.Db.PastEstimateVersions.AddRange(Version(101, true, "Won"), Version(101, false, "Sent"));
        var start = DateTimeOffset.UtcNow.AddDays(-2);
        FulcrumQuoteSyncRun Run(int hours, int? count, string status = "Completed") => new()
        {
            Id = Guid.NewGuid(), ProviderName = "Fulcrum", ScheduledForUtc = start.AddHours(hours),
            StartedAt = start.AddHours(hours), CompletedAt = start.AddHours(hours + 1), Status = status,
            FullArchiveSourceCount = count, QuotesReceived = count ?? 25
        };
        fixture.Db.FulcrumQuoteSyncRuns.Add(Run(6, null));
        await fixture.Db.SaveChangesAsync();
        Assert.Equal(new PastEstimateCoverage(1, null, null), await PastEstimateCoverage.ReadAsync(fixture.Db, default));
        fixture.Db.FulcrumQuoteSyncRuns.AddRange(Run(1, 2), Run(3, 3), Run(4, 7, "Failed"));
        await fixture.Db.SaveChangesAsync();
        var coverage = await PastEstimateCoverage.ReadAsync(fixture.Db, default);
        Assert.Equal(new PastEstimateCoverage(1, 3, start.AddHours(4).UtcDateTime), coverage);
        using var stream = await PastEstimateWorkbook.BuildAsync(fixture.Db, DateTime.UtcNow, default);
        using var book = new XLWorkbook(stream);
        Assert.DoesNotContain(book.Worksheets, sheet => sheet.Name == "Revision PDF Data" || sheet.Name == "Revision Files");
        var countRow = book.Worksheet("Backup").RowsUsed().Single(row => row.Cell(1).GetString() == "Quotes in last full Fulcrum pull");
        Assert.Equal(3, countRow.Cell(2).GetValue<int>());
    }

    [Fact]
    public async Task Search_and_filters_apply_across_the_archive_before_paging()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var versions = new[] { Version(101, false, "Old"), Version(101, true, "Won"), Version(100, true, "Lost") };
        fixture.Db.PastEstimateVersions.AddRange(versions);
        await fixture.Db.SaveChangesAsync();
        var firstPage = await PastEstimateQueries.ListAsync(fixture.Db, null, null, null, null, null, null, null, 1, 1, default);
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Equal(101, Assert.Single(firstPage.Items).QuoteNumber);
        var byPart = await PastEstimateQueries.ListAsync(fixture.Db, "p-100", "Lost", "Customer", "Estimator", "Sales",
            new(2026, 11, 24), new(2026, 11, 24), 1, 1, default);
        Assert.Equal("P-100", Assert.Single(Assert.Single(byPart.Items).PartNumbers));
        Assert.Equal(new[] { "Lost", "Won" }, (await PastEstimateQueries.FiltersAsync(fixture.Db, default)).Outcomes);
        var current = await PastEstimateQueries.DetailAsync(fixture.Db, "quote-101", null, default);
        Assert.Equal(2, current!.Versions.Count);
        Assert.Equal(DateTimeKind.Utc, current.CapturedUtc.Kind);
        Assert.Equal("Won", current.Document.Outcome);
        var old = await PastEstimateQueries.DetailAsync(fixture.Db, "quote-101", versions[0].Id, default);
        Assert.Equal("Old", old!.Document.Outcome);
        Assert.Null(await PastEstimateQueries.DetailAsync(fixture.Db, "quote-100", versions[0].Id, default));
    }

    [Fact]
    public async Task Full_workbook_retains_every_version_price_fee_long_note_and_pdf_byte()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        fixture.Db.PastEstimateVersions.AddRange(Version(4820, false, "Sent"), Version(4820, true, "Won"));
        var content = RandomNumberGenerator.GetBytes(48021);
        fixture.Db.PastEstimateRevisionFiles.Add(new() { SourceId = "quote-4820", RevisionLabel = "Initial",
            RevisionKey = "INITIAL", FileName = "initial.pdf", UploadedBy = "Admin", UploadedUtc = DateTime.UtcNow,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)), Content = content });
        await fixture.Db.SaveChangesAsync();
        using var stream = await PastEstimateWorkbook.BuildAsync(fixture.Db, DateTime.UtcNow, default);
        using var book = new XLWorkbook(stream);
        Assert.Equal(3, book.Worksheet("Quotes").LastRowUsed()!.RowNumber());
        Assert.Equal(new DateTime(2026, 11, 19), book.Worksheet("Quotes").Cell(2, 25).GetDateTime());
        Assert.Equal("Net 30", book.Worksheet("PDF Details").Cell(2, 12).GetString());
        Assert.Equal(3, book.Worksheet("Parts").LastRowUsed()!.RowNumber());
        Assert.Equal(5, book.Worksheet("Quantity Pricing").LastRowUsed()!.RowNumber());
        Assert.True(book.Worksheet("Quantity Pricing").Cell(2, 8).GetBoolean());
        Assert.False(book.Worksheet("Quantity Pricing").Cell(3, 8).GetBoolean());
        Assert.Equal(3, book.Worksheet("Charges").LastRowUsed()!.RowNumber());
        Assert.Equal("002", book.Worksheet("Quotes").Cell(2, 13).GetString());
        Assert.Equal(700m, book.Worksheet("Charges").Cell(2, 8).GetValue<decimal>());
        var chunks = book.Worksheet("Revision PDF Data").RowsUsed().Skip(1).Select(row => row.Cell(3).GetString());
        Assert.Equal(content, Convert.FromBase64String(string.Concat(chunks)));
        var raw = book.Worksheet("Quote Data").RowsUsed().Skip(1).GroupBy(row => row.Cell(2).GetValue<long>());
        foreach (var group in raw)
        {
            var json = string.Concat(group.Select(row => row.Cell(4).GetString()));
            Assert.Equal(fixture.Db.PastEstimateVersions.Find(group.Key)!.DocumentJson, json);
        }
    }

    [Fact]
    public void Viewing_and_export_routes_require_their_assigned_permissions()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddDbContext<EstimatingAccessDbContext>();
        var app = builder.Build();
        app.MapGroup("/api").MapPastEstimateEndpoints();
        var endpoints = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        Assert.Equal(6, endpoints.Length);
        Assert.Contains(endpoints, route => route.RoutePattern.RawText == "/api/past-estimates/coverage");
        foreach (var endpoint in endpoints)
        {
            var backup = endpoint.RoutePattern.RawText!.EndsWith("/backup.xlsx");
            var progress = endpoint.RoutePattern.RawText!.EndsWith("/progress");
            var policy = Assert.Single(endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy;
            Assert.Equal(progress ? EstimatingPolicies.ViewSyncProgress
                : backup ? EstimatingPolicies.ExportPastEstimates : EstimatingPolicies.ViewPastEstimates, policy);
        }
    }

    private static PastEstimateVersion Version(int number, bool current, string outcome)
    {
        var date = new DateTime(2026, 11, 24);
        var doc = new PastEstimateDocument(number, "Customer", "Sales", "Estimator", outcome, "002", date, date,
            date, date, 13856.20m, "USD", "USD", "Contact", "=" + new string('a', 34000), date, date, date, null,
            [new("line", $"P-{number}", "B", "Description", "18–20 weeks", "Piece", 30m, 219.27m, 6578.10m,
                [new(30, 219.27m, true), new(60, 205m, false)])],
            [new("fee", "FAI", "First Article Inspection", 2, 350, 700, null)],
            new(PaymentTerms: "Net 30", ShowItemPrices: true, ShowTotal: true));
        return new() { SourceId = $"quote-{number}", IsCurrent = current, QuoteNumber = number, CapturedUtc = date,
            RevisionDate = current ? null : new DateOnly(2026, 11, 19),
            SourceStamp = outcome, VersionLabel = current ? "Latest" : "Previous", Customer = doc.Customer,
            SalesPerson = doc.SalesPerson, Estimator = doc.Estimator, Outcome = doc.Outcome, DueDate = doc.DueDate,
            SearchText = $"P-{number} CUSTOMER OTHER", DocumentJson = JsonSerializer.Serialize(doc) };
    }
}
