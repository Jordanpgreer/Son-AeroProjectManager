using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Net.Http.Headers;

namespace EstimatingDashboard.Api.Endpoints;

internal static class PastEstimatePdfEndpoints
{
    public static void MapPastEstimatePdfEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/past-estimates/{id}/revision.pdf", async (string id, long? versionId, bool? download,
            HttpContext context, EstimatingAccessDbContext db, CancellationToken ct) =>
        {
            var versions = PastEstimateQueries.EligibleVersions(db).Where(v => v.SourceId == id);
            var version = versionId.HasValue
                ? await versions.SingleOrDefaultAsync(v => v.Id == versionId.Value, ct)
                : await versions.SingleOrDefaultAsync(v => v.IsCurrent, ct);
            if (version is null) return Results.NotFound();

            var pdf = PastEstimatePdf.Build(version, PastEstimateQueries.ReadDocument(version), ct);
            var disposition = new ContentDispositionHeaderValue(download == true ? "attachment" : "inline");
            disposition.SetHttpFileName($"Quote-{version.QuoteNumber}-version-{version.Id}.pdf");
            context.Response.GetTypedHeaders().ContentDisposition = disposition;
            context.Response.Headers.XContentTypeOptions = "nosniff";
            return Results.File(pdf, "application/pdf");
        }).RequireAuthorization(EstimatingPolicies.ViewPastEstimates);
    }
}
