using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Endpoints;

internal static class PastEstimateRevisionImportEndpoints
{
    private const int MaxBytes = 20 * 1024 * 1024;

    public static void MapPastEstimateRevisionImport(this RouteGroupBuilder api)
    {
        var group = api.MapGroup("/past-estimates/revision-import").RequireAuthorization(EstimatingPolicies.ExportPastEstimates);
        group.MapGet("/template.json", () => Results.File(
            JsonSerializer.SerializeToUtf8Bytes(Example(), new JsonSerializerOptions(PastEstimateRevisionImport.Json)
                { WriteIndented = true }), "application/json", "past-estimate-revisions-template.json"));
        group.MapPost("", ImportAsync);
    }

    private static async Task<IResult> ImportAsync(HttpRequest request, EstimatingAccessDbContext db,
        TimeProvider clock, CancellationToken ct)
    {
        if (!request.HasJsonContentType())
            return Error(415, "Upload the revision data as application/json.");
        if (request.ContentLength > MaxBytes) return Error(413, "The revision data file exceeds 20 MiB.");
        using var data = new MemoryStream();
        var buffer = new byte[81920];
        int count;
        while ((count = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (data.Length + count > MaxBytes) return Error(413, "The revision data file exceeds 20 MiB.");
            await data.WriteAsync(buffer.AsMemory(0, count), ct);
        }
        try
        {
            data.Position = 0;
            var batch = await JsonSerializer.DeserializeAsync<PastRevisionBatch>(data, PastEstimateRevisionImport.Json, ct);
            var result = await PastEstimateRevisionImport.ImportAsync(db, batch, clock.GetUtcNow().UtcDateTime, ct);
            return Results.Ok(result);
        }
        catch (JsonException e)
        {
            return Error(400, $"Invalid revision JSON at {e.Path ?? "$"}, line {(e.LineNumber ?? 0) + 1}. Use the downloadable template.");
        }
        catch (RevisionImportException e) { return Error(e.Status, e.Message); }
        catch (Exception e) when (ConcurrentWrite(e))
        {
            return Error(409, "Another write overlapped this import. Retry the same file.");
        }
    }

    private static bool ConcurrentWrite(Exception error) => error.GetBaseException() switch
    {
        SqlException { Number: 1205 or 2601 or 2627 } => true,
        SqliteException { SqliteErrorCode: 5 or 6 } => true,
        SqliteException { SqliteExtendedErrorCode: 2067 } => true,
        _ => false
    };

    private static IResult Error(int status, string message) => Results.Json(new { message }, statusCode: status);

    internal static PastRevisionBatch Example()
    {
        var quotedDate = new DateTime(2026, 11, 20);
        var doc = new PastEstimateDocument(12345, "Example Customer", "Example Salesperson", "Example Estimator",
            "Sent", "RFQ-0001", null, null, null, null, 110, "USD", "USD", "Example Contact",
            "Customer-facing note from this revision.", quotedDate, null, null, "Initial",
            [new("part-1", "00012", "B", "Example part", "4–6 weeks", "Each", 10, 10, 100, [new(10, 10, true)])],
            [new("fee-1", "FAI", "First article inspection", 1, 10, 10, null)],
            new(SellerName: "Example Supplier", BillingAddress: "Example billing address", ShippingAddress: "Example shipping address",
                PaymentTerms: "Net 30", TermsAndConditions: "Original terms for this revision.", Subtotal: 110,
                ShowItemPrices: true, ShowTotal: true));
        return new(1, [new(null, "Initial", DateOnly.FromDateTime(quotedDate), doc)],
            "Replace the example with data from each original revision. Match quoteNumber to the Arda quote. "
            + "A unique quote number is sufficient. If more than one current record has that number, supply the exact sourceId from Arda. "
            + "Use revisionDate for the date the revision was saved. Use null for unavailable fields and [] for absent lines or tiers. "
            + "Line amounts use document.currency. Quote total and presentation subtotal, discount and tax use document.totalCurrency. "
            + "Set showItemPrices, showTotal and tier showOnPdf to the original print settings when known. "
            + "The import is atomic. An identical file can be replayed.");
    }
}
