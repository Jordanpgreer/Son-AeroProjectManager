using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Services;
using Microsoft.Extensions.Options;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Api.Endpoints;

public static class PastEstimateEndpoints
{
    public static RouteGroupBuilder MapPastEstimateEndpoints(this RouteGroupBuilder api)
    {
        var archive = api.MapGroup("/past-estimates");
        archive.MapGet("/progress", async (EstimatingAccessDbContext db,
            [Microsoft.AspNetCore.Mvc.FromServices] IOptions<UniversalFulcrumSyncOptions> options,
            [Microsoft.AspNetCore.Mvc.FromServices] TimeProvider clock, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(await PastEstimateProgressQueries.ReadAsync(db, options.Value, clock, ct));
        }).RequireAuthorization(EstimatingPolicies.ViewSyncProgress);
        archive.MapGet("", async (EstimatingAccessDbContext db, string? search, string? outcome,
            string? customer, string? estimator, string? salesPerson, DateTime? dueFrom, DateTime? dueTo,
            int? page, int? pageSize, CancellationToken ct) =>
        {
            if (page < 1 || pageSize is < 1 or > 200 || dueFrom?.Date > dueTo?.Date)
                return Results.BadRequest();
            return Results.Ok(await PastEstimateQueries.ListAsync(db, search, outcome, customer,
                estimator, salesPerson, dueFrom, dueTo, page ?? 1, pageSize ?? 50, ct));
        }).RequireAuthorization(EstimatingPolicies.ViewPastEstimates);

        archive.MapGet("/summary", async (EstimatingAccessDbContext db, string? search, string? customer,
            string? estimator, string? salesPerson, DateTime? dueFrom, DateTime? dueTo, CancellationToken ct) =>
        {
            if (dueFrom?.Date > dueTo?.Date) return Results.BadRequest();
            return Results.Ok(await PastEstimateQueries.SummaryAsync(db, search, customer, estimator, salesPerson,
                dueFrom, dueTo, ct));
        }).RequireAuthorization(EstimatingPolicies.ViewPastEstimates);

        archive.MapGet("/filters", async (EstimatingAccessDbContext db, CancellationToken ct) =>
            Results.Ok(await PastEstimateQueries.FiltersAsync(db, ct)))
            .RequireAuthorization(EstimatingPolicies.ViewPastEstimates);

        archive.MapGet("/coverage", async (EstimatingAccessDbContext db, CancellationToken ct) =>
            Results.Ok(await PastEstimateCoverage.ReadAsync(db, ct)))
            .RequireAuthorization(EstimatingPolicies.ViewPastEstimates);

        archive.MapGet("/{id}", async (string id, long? versionId, EstimatingAccessDbContext db, CancellationToken ct) =>
        {
            var detail = await PastEstimateQueries.DetailAsync(db, id, versionId, ct);
            return detail is null ? Results.NotFound() : Results.Ok(detail);
        }).RequireAuthorization(EstimatingPolicies.ViewPastEstimates);

        archive.MapGet("/backup.xlsx", async (EstimatingAccessDbContext db, CancellationToken ct) =>
        {
            var now = DateTime.UtcNow;
            return Results.File(await PastEstimateWorkbook.BuildAsync(db, now, ct),
                "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                $"Past Estimates {now:yyyy-MM-dd HHmm} UTC.xlsx");
        }).RequireAuthorization(EstimatingPolicies.ExportPastEstimates);
        return api;
    }
}
