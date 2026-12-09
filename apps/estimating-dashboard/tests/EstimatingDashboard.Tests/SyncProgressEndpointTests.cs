using System.Security.Claims;
using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Endpoints;
using EstimatingDashboard.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Tests;

public sealed class SyncProgressEndpointTests
{
    [Theory]
    [InlineData(EstimatingPermissions.ViewPastEstimates, true)]
    [InlineData(EstimatingPermissions.AdministerSettings, true)]
    [InlineData(EstimatingPermissions.ViewHistory, false)]
    [InlineData(EstimatingPermissions.View, false)]
    public async Task Aggregate_status_policy_allows_archive_readers_or_integration_admins_only(string grant, bool allowed)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAuthorization(EstimatingPolicies.ConfigureSyncProgress);
        await using var provider = services.BuildServiceProvider();
        var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(EstimatingPolicies.PermissionClaim, grant)], "test"));
        var decision = await provider.GetRequiredService<IAuthorizationService>()
            .AuthorizeAsync(user, null, EstimatingPolicies.ViewSyncProgress);
        Assert.Equal(allowed, decision.Succeeded);
    }

    [Fact]
    public async Task Both_status_endpoints_share_status_policy_without_broadening_archive_content_and_get_never_writes()
    {
        await using var fixture = await PastEstimateProgressTests.ProgressFixture.CreateAsync();
        var id = Guid.NewGuid();
        await fixture.Tracker.BeginAsync(id, "manual", default);
        fixture.Clock.Now += TimeSpan.FromMinutes(6);
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization(EstimatingPolicies.ConfigureSyncProgress);
        builder.Services.AddScoped(_ => fixture.Db());
        builder.Services.AddSingleton<TimeProvider>(fixture.Clock);
        builder.Services.AddSingleton<IOptions<UniversalFulcrumSyncOptions>>(Options.Create(new UniversalFulcrumSyncOptions()));
        await using var app = builder.Build();
        app.MapGroup("/api").MapPastEstimateEndpoints().MapFulcrumSyncProgressEndpoints();
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().ToArray();
        var statusRoutes = routes.Where(route => route.RoutePattern.RawText!.EndsWith("/progress")).ToArray();
        Assert.Equal(2, statusRoutes.Length);
        Assert.All(statusRoutes, route =>
        {
            Assert.Equal("GET", Assert.Single(route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
            Assert.Equal(EstimatingPolicies.ViewSyncProgress, Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy);
        });
        Assert.All(routes.Except(statusRoutes), route => Assert.Equal(
            route.RoutePattern.RawText!.EndsWith("backup.xlsx") ? EstimatingPolicies.ExportPastEstimates : EstimatingPolicies.ViewPastEstimates,
            Assert.Single(route.Metadata.GetOrderedMetadata<IAuthorizeData>()).Policy));
        var endpoint = Assert.Single(statusRoutes, route => route.RoutePattern.RawText == "/api/past-estimates/progress");
        await using var scope = app.Services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        context.Request.Method = "GET";
        context.Response.Body = new MemoryStream();
        await endpoint.RequestDelegate!(context);
        Assert.Equal("private, no-store", context.Response.Headers.CacheControl);
        context.Response.Body.Position = 0;
        using var json = await JsonDocument.ParseAsync(context.Response.Body);
        Assert.Equal("interrupted", json.RootElement.GetProperty("run").GetProperty("state").GetString());
        Assert.Equal("2026-12-09T17:20:00Z", json.RootElement.GetProperty("nextScheduledAt").GetString());
        Assert.Equal(0, json.RootElement.GetProperty("storedQuotes").GetInt32());
        await using var db = fixture.Db();
        Assert.Equal("pulling", (await db.Set<PastEstimateSyncProgress>().SingleAsync()).State);
        Assert.Equal(0, fixture.HttpHandler.Requests);
    }
}
