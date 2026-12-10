using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Endpoints;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PdfSharp.Pdf.IO;

namespace EstimatingDashboard.Tests;

public sealed class PastEstimatePdfTests
{
    private static readonly PastEstimatePart Part = new("p", "007-281", "B", "Pressure gasket\nConfiguration two",
        "18–20 weeks", "Piece", 30, 219.27m, 6578.10m, [new(100, 207.48m, true), new(200, 180.12m, false)]);
    private static readonly PastEstimateDocument Quote = new(4820, "Fixture Manufacturing", "A. Seller", "Private Estimator", "Won",
        "RFQ-932", null, null, null, null, 13856.2m, "USD", "USD", "Sample Buyer",
        "Split delivery available on request.", new(2026, 11, 20), null, new(2026, 12, 19), "Initial",
        [Part, Part with { Id = "p2", Number = "007-282" }], [new("f", "FAI", "First article inspection", 2, 350, 700, null)],
        new(SellerName: "Example Seller", CustomerEmail: "buyer@example.test", BillingAddress: "Accounts Payable\n1 Example Road",
            ShippingAddress: "Receiving\n8 Example Avenue", PaymentTerms: "NET 30", TermsAndConditions: "Prices valid for 30 days."));

    private static PastEstimateVersion Version(string revision, bool current) => new()
    {
        SourceId = "fixture", QuoteNumber = Quote.QuoteNumber, IsCurrent = current, VersionLabel = revision, Outcome = Quote.Outcome,
        SourceRevision = revision, RevisionDate = new(2026, 11, 20), SearchText = "fixture", SourceStamp = revision,
        DocumentJson = JsonSerializer.Serialize(Quote with { Revision = revision }),
    };

    [Fact]
    public async Task Route_scopes_exact_revision_and_returns_inline_or_download_without_writes()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new EstimatingAccessDbContext(new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var prior = Version("Initial", false);
        var current = Version("Rev B", true);
        current.RevisionDate = null;
        var raw = Quote with { Revision = "Rev B", Parts = [
            Part with { Tiers = [new(1, 219.27m, true)] },
            Part with { Id = "p2", Tiers = [new(1, 235m, false), new(30, 219.27m, true)] }] };
        current.DocumentJson = JsonSerializer.Serialize(raw);
        db.AddRange(prior, current);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(db);
        await using var app = builder.Build();
        app.MapGroup("/api").MapPastEstimatePdfEndpoints();
        var route = Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>());
        Assert.Contains(route.Metadata.GetOrderedMetadata<IAuthorizeData>(), auth => auth.Policy == EstimatingPolicies.ViewPastEstimates);

        async Task<HttpResponse> Get(string id, string query)
        {
            var ctx = new DefaultHttpContext { RequestServices = app.Services };
            ctx.Request.RouteValues["id"] = id;
            ctx.Request.Method = "GET";
            ctx.Request.QueryString = new(query);
            ctx.Response.Body = new MemoryStream();
            await route.RequestDelegate!(ctx);
            ctx.Response.Body.Position = 0;
            return ctx.Response;
        }
        Assert.Equal(404, (await Get("other-quote", $"?versionId={prior.Id}")).StatusCode);
        Assert.Equal(404, (await Get("fixture", "?versionId=9999")).StatusCode);
        var inline = await Get("fixture", $"?versionId={prior.Id}");
        Assert.StartsWith("inline;", inline.Headers.ContentDisposition.ToString());
        Assert.Equal("application/pdf", inline.ContentType);
        using var first = PdfReader.Open(inline.Body, PdfDocumentOpenMode.Import);
        Assert.Equal("Quote 4820 · Initial", first.Info.Title);
        Assert.Single(first.Pages);
        var attachment = await Get("fixture", "?download=true");
        Assert.StartsWith("attachment;", attachment.Headers.ContentDisposition.ToString());
        using var latest = PdfReader.Open(attachment.Body, PdfDocumentOpenMode.Modify);
        Assert.Equal("Quote 4820 · Rev B", latest.Info.Title);
        var expected = raw with { Parts = [raw.Parts[0],
            raw.Parts[1] with { Tiers = [new(30, 219.27m, true)] }] };
        using var expectedPdf = PdfReader.Open(new MemoryStream(PastEstimatePdf.Build(current, expected)), PdfDocumentOpenMode.Modify);
        Assert.Equal(expectedPdf.Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue,
            latest.Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue);
        Assert.Empty(db.ChangeTracker.Entries());
        Assert.Empty(await db.PastEstimateRevisionFiles.ToListAsync());
    }

    [Fact]
    public void Long_sections_and_table_descriptions_continue_on_new_pages()
    {
        var quote = Quote with { Parts = [Part with { Description = string.Join('\n', Enumerable.Repeat("wrap " + new string('X', 95), 120)) }] };
        var bytes = PastEstimatePdf.Build(Version("Initial", true), quote);
        using var pdf = PdfReader.Open(new MemoryStream(bytes), PdfDocumentOpenMode.Import);
        Assert.True(pdf.PageCount > 4);
        foreach (PdfSharp.Pdf.PdfPage page in pdf.Pages) Assert.Equal(612, page.Width.Point);
    }

    [Fact]
    public void Hidden_prices_and_internal_fields_do_not_change_printed_content()
    {
        var hidden = Quote with { Presentation = new(ShowItemPrices: false, ShowTotal: false) };
        var altered = hidden with { Estimator = "Private employee", Outcome = "Private outcome", Total = 987654m,
            Fees = [Quote.Fees[0] with { UnitPrice = 1, Total = 2 }],
            Parts = Quote.Parts.Select(p => p with { UnitPrice = 333, Total = 555, Tiers = [] }).ToArray() };
        static byte[] Content(PastEstimateDocument quote)
        {
            using var file = PdfReader.Open(new MemoryStream(PastEstimatePdf.Build(Version("test", true), quote)), PdfDocumentOpenMode.Modify);
            return file.Pages[0].Contents.CreateSingleContent().Stream.UnfilteredValue;
        }
        Assert.Equal(Content(hidden), Content(altered));
        Assert.NotEqual(Content(hidden), Content(Quote));
    }

    [Fact]
    public void Parts_fees_and_final_total_remain_in_order_across_pages()
    {
        var parts = Enumerable.Range(1, 45).Select(i => Part with
        {
            Id = $"p{i}", Number = $"Sample-{i:000}", Description = $"Description for part {i:000}", Tiers = []
        }).ToArray();
        var fees = Enumerable.Range(1, 36).Select(i => Quote.Fees[0] with
        {
            Id = $"fee{i}", Name = $"Fee-{i:000}", Description = $"Service for fee {i:000}"
        }).ToArray();
        var quote = Quote with { Parts = parts, Fees = fees };
        var original = PageContents(quote);
        Assert.True(original.Length > 2);

        // Change one digit at a time to preserve the text dimensions. The page stream carrying
        // that value must change, and every other page must still have identical content.
        int ChangedPage(PastEstimateDocument changed)
        {
            var updated = PageContents(changed);
            Assert.Equal(original.Length, updated.Length);
            return Assert.Single(Enumerable.Range(0, original.Length),
                index => !original[index].AsSpan().SequenceEqual(updated[index]));
        }
        var firstPart = ChangedPage(quote with { Parts = [parts[0] with { Number = "Sample-901" }, .. parts[1..]] });
        var lastPart = ChangedPage(quote with { Parts = [.. parts[..^1], parts[^1] with { Number = "Sample-945" }] });
        var firstFee = ChangedPage(quote with { Fees = [fees[0] with { Name = "Fee-901" }, .. fees[1..]] });
        var lastFee = ChangedPage(quote with { Fees = [.. fees[..^1], fees[^1] with { Name = "Fee-936" }] });
        var total = ChangedPage(quote with { Total = quote.Total + 1 });
        Assert.True(firstPart < lastPart && lastPart <= firstFee && firstFee < lastFee && lastFee <= total);
    }

    private static byte[][] PageContents(PastEstimateDocument quote)
    {
        using var buffer = new MemoryStream(PastEstimatePdf.Build(Version("Initial", true), quote));
        using var pdf = PdfReader.Open(buffer, PdfDocumentOpenMode.Modify);
        return pdf.Pages.Cast<PdfSharp.Pdf.PdfPage>()
            .Select(page => page.Contents.CreateSingleContent().Stream.UnfilteredValue).ToArray();
    }
}
