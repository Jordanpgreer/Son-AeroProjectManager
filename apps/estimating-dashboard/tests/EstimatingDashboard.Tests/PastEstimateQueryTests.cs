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
    public async Task Fulcrum_capture_excludes_only_the_base_tier_and_imported_revision_keeps_all_explicit_breaks()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var current = Version(4894, true, "Sent");
        var imported = Version(4894, false, "Won");
        var original = JsonSerializer.Deserialize<PastEstimateDocument>(current.DocumentJson)!;
        var item = original.Parts[0] with { Number = "31031-506-1", Quantity = 4, UnitPrice = 675.26m, Total = 2701.04m,
            Tiers = [new(1, 675.26m, true)] };
        var doc = original with { Parts = [item, item with { Id = "multi", Tiers = [new(1, 700m, true),
            new(10, 675.26m, true), new(25, 601m, false)] }] };
        current.DocumentJson = imported.DocumentJson = JsonSerializer.Serialize(doc);
        fixture.Db.AddRange(current, imported);
        await fixture.Db.SaveChangesAsync();
        var currentDetail = await PastEstimateQueries.DetailAsync(fixture.Db, current.SourceId, null, default);
        Assert.NotNull(currentDetail);
        Assert.Equal((4m, 675.26m, 2701.04m), (currentDetail.Document.Parts[0].Quantity,
            currentDetail.Document.Parts[0].UnitPrice, currentDetail.Document.Parts[0].Total));
        Assert.Equal(item.Tiers[0], currentDetail.Document.Parts[0].BaseTier);
        Assert.Empty(currentDetail.Document.Parts[0].Tiers);
        Assert.Equal(doc.Parts[1].Tiers[0], currentDetail.Document.Parts[1].BaseTier);
        Assert.Equal(doc.Parts[1].Tiers.Skip(1), currentDetail.Document.Parts[1].Tiers);
        var prior = await PastEstimateQueries.DetailAsync(fixture.Db, current.SourceId, imported.Id, default);
        Assert.Equal(item.Tiers, prior!.Document.Parts[0].Tiers);
        using var stream = await PastEstimateWorkbook.BuildAsync(fixture.Db, DateTime.UtcNow, default);
        using var book = new XLWorkbook(stream);
        var rows = book.Worksheet("Quantity Pricing").RowsUsed().Skip(1).ToArray();
        var single = book.Worksheet("Parts").RowsUsed().Skip(1).Single(row =>
            row.Cell(2).GetValue<long>() == current.Id && row.Cell(3).GetString() == item.Id);
        Assert.Equal(1m, single.Cell(13).GetValue<decimal>());
        Assert.Equal(675.26m, single.Cell(14).GetValue<decimal>());
        Assert.True(single.Cell(15).GetBoolean());
        var multi = book.Worksheet("Parts").RowsUsed().Skip(1).Single(row =>
            row.Cell(2).GetValue<long>() == current.Id && row.Cell(3).GetString() == "multi");
        Assert.Equal(1m, multi.Cell(13).GetValue<decimal>());
        Assert.Equal(700m, multi.Cell(14).GetValue<decimal>());
        Assert.True(multi.Cell(15).GetBoolean());
        Assert.Equal(new[] { 10m, 25m }, rows.Where(row => row.Cell(2).GetValue<long>() == current.Id)
            .Select(row => row.Cell(5).GetValue<decimal>()));
        Assert.Equal(4, rows.Count(row => row.Cell(2).GetValue<long>() == imported.Id));
    }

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
    public async Task Search_results_identify_only_matching_part_descriptions_and_revisions()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var row = Version(100, true, "Sent");
        var doc = JsonSerializer.Deserialize<PastEstimateDocument>(row.DocumentJson)!;
        var part = doc.Parts[0] with { Description = "Test gasket", Revision = "R1" };
        var other = part with { Number = null, Revision = "Test-2", Description = "Adapter" };
        row.DocumentJson = JsonSerializer.Serialize(doc with { Parts = [part, part with { Id = "duplicate" }, other] });
        row.SearchText = "P-100\nTEST GASKET\nR1\nTEST-2\nADAPTER";
        fixture.Db.Add(row);
        await fixture.Db.SaveChangesAsync();

        async Task<PastEstimatePartSearchMatch[]> Matches(string search)
        {
            var result = await PastEstimateQueries.ListAsync(fixture.Db, search, null, null, null, null, null, null, 1, 1, default);
            return Assert.Single(result.Items).PartSearchMatches;
        }
        Assert.Equal(new PastEstimatePartSearchMatch[] { new("P-100", null, "Test gasket"), new(null, "Test-2", null) },
            await Matches("  tEsT  "));
        Assert.Empty(await Matches("p-100"));
        Assert.Empty(await Matches("   "));
    }

    [Fact]
    public async Task Search_and_filters_apply_across_the_archive_before_paging()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var versions = new[] { Version(101, false, "Old"), Version(101, true, "Won"), Version(100, true, "Lost"),
            Version(102, true, "Approved"), Version(102, false, "Sent") };
        versions[3].Customer = "Draft customer";
        versions[3].Estimator = "Draft estimator";
        versions[3].SalesPerson = "Draft salesperson";
        fixture.Db.PastEstimateVersions.AddRange(versions);
        await fixture.Db.SaveChangesAsync();
        var firstPage = await PastEstimateQueries.ListAsync(fixture.Db, null, null, null, null, null, null, null, 1, 1, default);
        Assert.Equal(2, firstPage.TotalCount);
        Assert.Equal(101, Assert.Single(firstPage.Items).QuoteNumber);
        var byPart = await PastEstimateQueries.ListAsync(fixture.Db, "p-100", "Lost", "Customer", "Estimator", "Sales",
            new(2026, 11, 24), new(2026, 11, 24), 1, 1, default);
        var partRow = Assert.Single(byPart.Items);
        Assert.Equal("P-100", Assert.Single(partRow.PartNumbers));
        Assert.Equal("Contact", partRow.Contact);
        Assert.Equal("contact@example.com", partRow.ContactEmail);
        Assert.Equal("Moderate", partRow.Priority);
        var filters = await PastEstimateQueries.FiltersAsync(fixture.Db, default);
        Assert.Equal(new[] { "Lost", "Won" }, filters.Outcomes);
        Assert.Equal("Customer", Assert.Single(filters.Customers));
        Assert.Equal("Estimator", Assert.Single(filters.Estimators));
        Assert.Equal("Sales", Assert.Single(filters.SalesPeople));
        var excluded = await PastEstimateQueries.ListAsync(fixture.Db, "P-102", "Approved", null, null, null, null, null, 1, 10, default);
        Assert.Equal(0, excluded.TotalCount);
        Assert.Null(await PastEstimateQueries.DetailAsync(fixture.Db, "quote-102", null, default));
        Assert.Null(await PastEstimateQueries.DetailAsync(fixture.Db, "quote-102", versions[4].Id, default));
        var current = await PastEstimateQueries.DetailAsync(fixture.Db, "quote-101", null, default);
        Assert.Equal(2, current!.Versions.Count);
        Assert.Equal(DateTimeKind.Utc, current.CapturedUtc.Kind);
        Assert.Equal("Won", current.Document.Outcome);
        var old = await PastEstimateQueries.DetailAsync(fixture.Db, "quote-101", versions[0].Id, default);
        Assert.Equal("Old", old!.Document.Outcome);
        Assert.Null(await PastEstimateQueries.DetailAsync(fixture.Db, "quote-100", versions[0].Id, default));
    }

    [Fact]
    public async Task Revision_metadata_uses_original_quote_dates_and_marks_only_the_current_final_version()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var current = Version(70, true, "WON");
        var capture = Version(70, false, "Sent");
        var imported = Version(70, false, "Draft");
        var undated = Version(70, false, "Lost");
        capture.RevisionDate = null;
        undated.RevisionDate = null;
        imported.SourceRevision = "Initial";
        imported.RevisionDate = new DateOnly(2015, 4, 10);
        var sourceDate = new DateTime(2015, 4, 13);
        void Update(PastEstimateVersion row, string? revision, DateTime? quoted, DateTime? closed)
        {
            var doc = JsonSerializer.Deserialize<PastEstimateDocument>(row.DocumentJson)! with
                { Revision = revision, QuotedDate = quoted, ClosedDate = closed };
            row.DocumentJson = JsonSerializer.Serialize(doc);
        }
        Update(current, null, sourceDate.AddDays(4), null);
        Update(capture, "A", sourceDate, null);
        Update(undated, null, null, null);
        fixture.Db.PastEstimateVersions.AddRange(current, capture, imported, undated);
        await fixture.Db.SaveChangesAsync();
        var detail = await PastEstimateQueries.DetailAsync(fixture.Db, current.SourceId, capture.Id, default);
        Assert.NotNull(detail);
        Assert.Equal("A", detail.SourceRevision);
        Assert.Equal(DateOnly.FromDateTime(sourceDate), detail.RevisionDate);
        Assert.Equal(new[] { current.Id, capture.Id, imported.Id, undated.Id }, detail.Versions.Select(row => row.Id));
        Assert.Equal(current.Id, Assert.Single(detail.Versions, row => row.IsFinal).Id);
        Assert.Null(detail.Versions[0].SourceRevision);
        Assert.Equal(imported.RevisionDate, detail.Versions[2].RevisionDate);
        Assert.Equal("Initial", detail.Versions[2].SourceRevision);
        Assert.Null(detail.Versions[3].RevisionDate);
        current.Outcome = "Sent";
        Update(current, null, sourceDate, null);
        await fixture.Db.SaveChangesAsync();
        var active = await PastEstimateQueries.DetailAsync(fixture.Db, current.SourceId, null, default);
        Assert.DoesNotContain(active!.Versions, row => row.IsFinal);
        Update(current, null, sourceDate, sourceDate.AddDays(1));
        await fixture.Db.SaveChangesAsync();
        var closed = await PastEstimateQueries.DetailAsync(fixture.Db, current.SourceId, imported.Id, default);
        Assert.Equal(current.Id, Assert.Single(closed!.Versions, row => row.IsFinal).Id);
    }

    [Fact]
    public async Task Status_cards_count_all_matching_current_quotes_and_keep_currencies_separate()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var quotes = new[] { Version(100, true, "Sent"), Version(101, true, " sent "),
            Version(102, true, "SENT"), Version(103, true, "Sent"), Version(104, true, "Won"),
            Version(105, true, "Lost"), Version(100, false, "Won"), Version(106, true, "Lost"),
            Version(107, true, "Draft"), Version(108, true, "Needs Approval"), Version(109, true, "Approved"),
            Version(110, true, "Other status"), Version(111, true, "Unknown") };
        quotes[0].Currency = "usd";
        quotes[0].Total = 0.12m;
        quotes[1].Currency = "USD";
        quotes[1].Total = 0.14m;
        quotes[2].Currency = "CAD";
        quotes[2].Total = 3m;
        quotes[3].Total = null;
        quotes[4].Currency = null;
        quotes[4].Total = 0m;
        quotes[^1].Outcome = null;
        quotes[7].SalesPerson = "Other";
        fixture.Db.PastEstimateVersions.AddRange(quotes);
        await fixture.Db.SaveChangesAsync();
        var due = new DateTime(2026, 11, 24);
        var summary = await PastEstimateQueries.SummaryAsync(fixture.Db, "other", "Customer", "Estimator", "Sales",
            due, due, default);
        Assert.Equal(3, summary.Statuses.Length);
        var sent = Assert.Single(summary.Statuses, card => card.Outcome == "Sent");
        Assert.Equal(4, sent.Count);
        Assert.Equal(new PastEstimateCurrencyTotal[] { new("CAD", 3m), new("USD", 0.26m) }, sent.Totals);
        Assert.Empty(Assert.Single(summary.Statuses, card => card.Outcome == "Lost").Totals);
        Assert.Equal(new PastEstimateCurrencyTotal(null, 0m),
            Assert.Single(Assert.Single(summary.Statuses, card => card.Outcome == "Won").Totals));
        foreach (var card in summary.Statuses)
        {
            var page = await PastEstimateQueries.ListAsync(fixture.Db, "other", card.Outcome, "Customer", "Estimator",
                "Sales", due, due, 1, 1, default);
            Assert.Equal(card.Count, page.TotalCount);
            Assert.Equal(card.Outcome, Assert.Single(page.Items).Outcome);
        }
        var missed = await PastEstimateQueries.SummaryAsync(fixture.Db, "absent text", null, null, null, null, null, default);
        Assert.Empty(missed.Statuses);
    }

    [Fact]
    public async Task Full_workbook_retains_every_version_price_fee_long_note_and_pdf_byte()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        fixture.Db.PastEstimateVersions.AddRange(Version(4820, false, "Draft"), Version(4820, true, "Won"),
            Version(4821, false, "Sent"), Version(4821, true, "Approved"));
        var content = RandomNumberGenerator.GetBytes(48021);
        PastEstimateRevisionFile FileFor(string id) => new() { SourceId = id, RevisionLabel = "Initial",
            RevisionKey = "INITIAL", FileName = "initial.pdf", UploadedBy = "Admin", UploadedUtc = DateTime.UtcNow,
            Sha256 = Convert.ToHexString(SHA256.HashData(content)), Content = content };
        fixture.Db.PastEstimateRevisionFiles.AddRange(FileFor("quote-4820"), FileFor("quote-4821"));
        await fixture.Db.SaveChangesAsync();
        using var stream = await PastEstimateWorkbook.BuildAsync(fixture.Db, DateTime.UtcNow, default);
        using var book = new XLWorkbook(stream);
        Assert.Equal(3, book.Worksheet("Quotes").LastRowUsed()!.RowNumber());
        Assert.Equal(new[] { "Draft", "Won" }, book.Worksheet("Quotes").RowsUsed().Skip(1)
            .Select(row => row.Cell(12).GetString()));
        foreach (var sheet in book.Worksheets.Where(sheet => sheet.Cell(1, 1).GetString() == "Source ID"))
            Assert.All(sheet.RowsUsed().Skip(1), row => Assert.Equal("quote-4820", row.Cell(1).GetString()));
        Assert.Equal(new DateTime(2026, 11, 19), book.Worksheet("Quotes").Cell(2, 25).GetDateTime());
        Assert.Equal("Net 30", book.Worksheet("PDF Details").Cell(2, 12).GetString());
        Assert.Equal(3, book.Worksheet("Parts").LastRowUsed()!.RowNumber());
        Assert.Equal(4, book.Worksheet("Quantity Pricing").LastRowUsed()!.RowNumber());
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
        Assert.Equal(7, endpoints.Length);
        Assert.Contains(endpoints, route => route.RoutePattern.RawText == "/api/past-estimates/summary");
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
            new(PaymentTerms: "Net 30", ShowItemPrices: true, ShowTotal: true, CustomerEmail: "contact@example.com"),
            Priority: "Moderate");
        return new() { SourceId = $"quote-{number}", IsCurrent = current, QuoteNumber = number, CapturedUtc = date,
            RevisionDate = current ? null : new DateOnly(2026, 11, 19),
            SourceStamp = outcome, VersionLabel = current ? "Latest" : "Previous", Customer = doc.Customer,
            SalesPerson = doc.SalesPerson, Estimator = doc.Estimator, Outcome = doc.Outcome, DueDate = doc.DueDate,
            SearchText = $"P-{number} CUSTOMER OTHER", DocumentJson = JsonSerializer.Serialize(doc) };
    }
}
