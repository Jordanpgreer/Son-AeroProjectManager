using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Services;
using Microsoft.Extensions.Options;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Endpoints;

internal static class PastEstimateRevisionFileEndpoints
{
    public static void MapPastEstimateRevisionFileEndpoints(this RouteGroupBuilder api)
    {
        var files = api.MapGroup("/past-estimates/{id}/revision-files")
            .RequireAuthorization(EstimatingPolicies.ViewPastEstimates);
        files.MapGet("", async (string id, EstimatingAccessDbContext db, IOptions<FulcrumQuoteSyncOptions> options,
            CancellationToken ct) =>
        {
            var quote = await PastEstimateQueries.EligibleCurrent(db).Where(v => v.SourceId == id)
                .Select(v => (int?)v.QuoteNumber).SingleOrDefaultAsync(ct);
            if (quote is null) return Results.NotFound();
            var sourceUrl = FulcrumQuoteLinkResolver.BuildRecordUrl(options.Value.QuoteUrlTemplate, id, quote.Value);
            var documents = await db.PastEstimateRevisionFiles.AsNoTracking().Where(f => f.SourceId == id)
                .OrderByDescending(f => f.Id)
                .Select(f => new { f.Id, f.RevisionLabel, f.UploadedUtc }).ToListAsync(ct);
            return Results.Ok(new { sourceUrl, documents });
        });
        files.MapGet("/{fileId:long}", async (string id, long fileId, bool? download,
            HttpContext context, EstimatingAccessDbContext db, CancellationToken ct) =>
        {
            var eligibleSources = PastEstimateQueries.EligibleCurrent(db).Select(v => v.SourceId);
            var file = await db.PastEstimateRevisionFiles.AsNoTracking()
                .FirstOrDefaultAsync(f => f.SourceId == id && f.Id == fileId && eligibleSources.Contains(f.SourceId), ct);
            if (file is null) return Results.NotFound();
            context.Response.Headers.CacheControl = "private, no-store";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers.ContentSecurityPolicy = "sandbox";
            return Results.File(file.Content, "application/pdf", download == true ? file.FileName : null);
        });
    }
}
