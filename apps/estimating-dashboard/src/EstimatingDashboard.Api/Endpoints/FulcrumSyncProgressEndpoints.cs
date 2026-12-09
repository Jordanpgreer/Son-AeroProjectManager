using EstimatingDashboard.Api.Auth;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Api.Endpoints;

public static class FulcrumSyncProgressEndpoints
{
    public static RouteGroupBuilder MapFulcrumSyncProgressEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/fulcrum-sync/progress", async (HttpContext context,
            [Microsoft.AspNetCore.Mvc.FromServices] FulcrumSyncActivityTracker activities,
            [Microsoft.AspNetCore.Mvc.FromServices] TimeProvider clock, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Ok(new
            {
                observedAt = clock.GetUtcNow(),
                modules = await activities.ReadAsync(ct)
            });
        }).RequireAuthorization(EstimatingPolicies.ViewSyncProgress);
        return api;
    }
}
