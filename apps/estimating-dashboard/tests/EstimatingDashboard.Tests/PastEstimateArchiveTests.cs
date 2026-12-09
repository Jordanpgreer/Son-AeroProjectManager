using System.Net;
using System.Text;
using System.Text.Json;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace EstimatingDashboard.Tests;

public sealed class PastEstimateArchiveTests
{
    [Fact]
    public async Task Closed_quote_keeps_prior_capture_after_changes_and_failed_reads()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new EstimatingAccessDbContext(new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection).Options);
        await PastEstimateSchema.InitializeAsync(db);
        await PastEstimateSchema.InitializeAsync(db);
        var handler = new Handler();
        using var http = new HttpClient(handler);
        var settings = new FulcrumQuoteSyncOptions();
        var client = new FulcrumQuoteGenerationClient(http, Options.Create(settings), new Credentials());
        var clock = new TestClock();
        var archive = new PastEstimateArchive(db, client, clock, NullLogger<PastEstimateArchive>.Instance);
        var modified = new DateTimeOffset(2026, 11, 23, 0, 0, 0, TimeSpan.Zero);
        var quote = new FulcrumQuoteDto("q", 4820, "c", "won", 13856.20m,
            new() { ["RFQ Receive Date (From Customer)"] = Element("\"2026-11-17\""),
                ["Date to Estimating"] = Element("\"2026-11-17\""), ["Estimating Completion Date"] = Element("\"2026-11-20\"") },
            null, ModifiedUtc: modified, NotesToCustomer: "Per drawing with deviation",
            Contact: Element("""{"firstName":"Sales","lastName":"Contact","email":"sales@example.invalid","phone":"555-0100"}"""),
            CurrencyInfo: Element("""{"primaryCurrencyCode":"USD","documentCurrencyCode":"USD"}"""),
            BillingAddress: Element("""{"name":"Accounts","address1":"123 Example Road","city":"Denver","stateProvince":"CO"}"""),
            ShippingAddresses: Element("""[{"name":"Receiving","address1":"13 Dock"},{"name":"Warehouse","address1":"27 Dock"}]"""),
            PaymentTerms: Element("""{"name":"Net 30"}"""));
        var report = new FulcrumQuoteReportDto("q", 4820, "Customer", "Sales", "Won", 13856.20m,
            QuotedDate: modified, ClosedDate: modified, Discount: 40m);
        var snapshot = new FulcrumQuoteSnapshot(quote, report);
        var row = Assert.Single(FulcrumQuoteMapper.Map([snapshot], new Dictionary<int, EstimatingQuoteHistoryRecord>(), settings).Rows);

        await archive.RefreshAsync([snapshot], [row], default);
        var stored = await db.PastEstimateVersions.AsNoTracking().SingleAsync();
        var doc = JsonSerializer.Deserialize<PastEstimateDocument>(stored.DocumentJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal("Won", doc.Outcome);
        Assert.Equal(new DateTime(2026, 11, 17), doc.ReceivedDate);
        Assert.Equal(new DateTime(2026, 11, 20), doc.CompletedDate);
        Assert.Equal(new DateTime(2026, 11, 23), doc.ClosedDate);
        Assert.Equal("Sales Contact", doc.Contact);
        Assert.Equal("Per drawing with deviation", doc.CustomerNotes);
        Assert.Equal("sales@example.invalid", doc.Presentation!.CustomerEmail);
        Assert.Equal("Net 30", doc.Presentation.PaymentTerms);
        Assert.Contains("Accounts\n123 Example Road", doc.Presentation.BillingAddress);
        Assert.Equal("Receiving\n13 Dock\n\nWarehouse\n27 Dock", doc.Presentation.ShippingAddress);
        Assert.Equal(40m, doc.Presentation.Discount);
        Assert.Null(PastEstimateMapping.Header(snapshot with { Quote = quote with
            { CurrencyInfo = Element("""{"primaryCurrencyCode":"USD","documentCurrencyCode":"EUR"}""") } }, row).Presentation!.Discount);
        var part = Assert.Single(doc.Parts);
        Assert.Equal("00012", part.Number);
        Assert.Equal("B", part.Revision);
        Assert.Equal("18-20 Weeks", part.LeadTime);
        Assert.Equal(210m, part.Tiers.Last().UnitPrice);
        Assert.Equal(700m, Assert.Single(doc.Fees).Total);
        Assert.Contains("00012", stored.SearchText);
        Assert.Null(stored.SourceRevision);

        await archive.RefreshAsync([snapshot], [row], default);
        Assert.Equal(3, handler.Requests);
        var changed = snapshot with { Quote = quote with { ModifiedUtc = modified.AddDays(1), NotesToCustomer = "Amended" } };
        handler.FailFees = true;
        await Assert.ThrowsAsync<FulcrumReadFailureException>(() => archive.RefreshAsync([changed], [row], default));
        Assert.Equal(stored.Id, (await db.PastEstimateVersions.AsNoTracking().SingleAsync(v => v.IsCurrent)).Id);
        handler.FailFees = false;
        await archive.RefreshAsync([changed], [row], default);
        Assert.Equal(2, await db.PastEstimateVersions.CountAsync());
        Assert.Contains("Amended", (await db.PastEstimateVersions.SingleAsync(v => v.IsCurrent)).DocumentJson);
        Assert.Equal(stored.DocumentJson, (await db.PastEstimateVersions.SingleAsync(v => !v.IsCurrent)).DocumentJson);

        clock.Now = clock.Now.AddDays(8);
        handler.FeeName = "Tooling";
        await archive.RefreshAsync([changed], [row], default);
        Assert.Equal(3, await db.PastEstimateVersions.CountAsync());
        Assert.Contains("Tooling", (await db.PastEstimateVersions.SingleAsync(v => v.IsCurrent)).DocumentJson);
    }

    [Fact]
    public void Customer_item_preserves_customer_number_description_and_tier_visibility()
    {
        var line = Element("""
            {"id":"line","isCustomerItem":true,"customerPartNumber":"000A","customerPartDescription":"Customer drawing",
             "description":"Internal description","priceBreaks":[{"quantity":25,"price":40,"showOnPdf":false}]}
            """);
        var part = PastEstimateMapping.Part(line, Element("""{"number":"Internal number"}"""));
        Assert.Equal("000A", part.Number);
        Assert.Equal("Customer drawing", part.Description);
        Assert.False(Assert.Single(part.Tiers).ShowOnPdf);
    }

    private static JsonElement Element(string json) => JsonSerializer.Deserialize<JsonElement>(json);

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Credentials : IIntegrationCredentialReader
    {
        public Task<string?> GetSecretAsync(string credentialKey, CancellationToken cancellationToken) =>
            Task.FromResult<string?>("synthetic");
    }

    private sealed class Handler : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public bool FailFees { get; set; }
        public string FeeName { get; set; } = "FAI";

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath;
            if (FailFees && path.EndsWith("/fee-line-items/list"))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
            var body = path switch
            {
                "/api/quotes/q/part-line-items/list" => """
                    [{"id":"p","itemId":"i","quantity":30,"price":219.27,"subTotal":6578.1,
                    "leadTime":{"name":"18-20 Weeks"},"priceBreaks":[{"quantity":30,"price":219.27},{"quantity":50,"price":210}]}]
                    """,
                "/api/items/i" => """{"number":"00012","revision":{"revision":"B"},"unitOfMeasureName":"Piece"}""",
                "/api/quotes/q/fee-line-items/list" => JsonSerializer.Serialize(new[] { new { id = "f", name = FeeName, quantity = 2, price = 350 } }),
                _ => throw new InvalidOperationException(path)
            };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }
}
