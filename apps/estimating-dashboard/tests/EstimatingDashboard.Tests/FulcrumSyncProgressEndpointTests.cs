using System.Security.Claims;
using System.Text.Encodings.Web;
using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Endpoints;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Tests;

public sealed class FulcrumSyncProgressEndpointTests
{
    [Theory]
    [InlineData("/api/past-estimates/progress", null, 401)]
    [InlineData("/api/fulcrum-sync/progress", null, 401)]
    [InlineData("/api/past-estimates/progress", "authenticated-no-permissions", 403)]
    [InlineData("/api/fulcrum-sync/progress", "authenticated-no-permissions", 403)]
    [InlineData("/api/past-estimates/progress", EstimatingPermissions.View, 403)]
    [InlineData("/api/fulcrum-sync/progress", EstimatingPermissions.View, 403)]
    [InlineData("/api/past-estimates/progress", EstimatingPermissions.ViewHistory, 403)]
    [InlineData("/api/fulcrum-sync/progress", EstimatingPermissions.ViewHistory, 403)]
    [InlineData("/api/past-estimates/progress", EstimatingPermissions.ViewPastEstimates, 200)]
    [InlineData("/api/fulcrum-sync/progress", EstimatingPermissions.ViewPastEstimates, 200)]
    [InlineData("/api/past-estimates/progress", EstimatingPermissions.AdministerSettings, 200)]
    [InlineData("/api/fulcrum-sync/progress", EstimatingPermissions.AdministerSettings, 200)]
    public async Task Real_authorization_middleware_enforces_both_readonly_status_routes(string path, string? grant, int expected)
    {
        await using var fixture = await PastEstimateProgressTests.ProgressFixture.CreateAsync();
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization(EstimatingPolicies.ConfigureSyncProgress);
        builder.Services.AddAuthentication("test").AddScheme<AuthenticationSchemeOptions, TestAuthentication>("test", _ => { });
        var dbResolutions = 0;
        builder.Services.AddScoped(_ => { dbResolutions++; return fixture.Db(); });
        builder.Services.AddSingleton<TimeProvider>(fixture.Clock);
        builder.Services.AddSingleton<IOptions<UniversalFulcrumSyncOptions>>(Options.Create(new UniversalFulcrumSyncOptions()));
        builder.Services.AddSingleton<FulcrumSnapshotConnectionFactory>(services => services.GetRequiredService<EstimatingAccessDbContext>().Database.GetDbConnection());
        builder.Services.AddSingleton<FulcrumSyncActivityTracker>();
        await using var app = builder.Build();
        app.MapGroup("/api").MapPastEstimateEndpoints().MapFulcrumSyncProgressEndpoints();
        var endpoint = ((IEndpointRouteBuilder)app).DataSources.SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>().Single(route => route.RoutePattern.RawText == path);
        await using var scope = app.Services.CreateAsyncScope();
        var context = new DefaultHttpContext { RequestServices = scope.ServiceProvider };
        if (grant is not null)
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.Name, "TEST\\reader"), new Claim(EstimatingPolicies.PermissionClaim, grant)], "test"));
        context.Request.Method = "GET";
        context.Request.Path = path;
        context.Response.Body = new MemoryStream();
        context.SetEndpoint(endpoint);
        var middleware = new AuthorizationMiddleware(endpoint.RequestDelegate!, app.Services.GetRequiredService<IAuthorizationPolicyProvider>());
        await middleware.Invoke(context);
        Assert.Equal(expected, context.Response.StatusCode);
        if (expected != 200)
        {
            Assert.Equal(0, dbResolutions); // Rejected requests never reach either DB-backed reader.
            Assert.Equal(0, context.Response.Body.Length);
        }
        else
        {
            Assert.Equal("private, no-store", context.Response.Headers.CacheControl);
            context.Response.Body.Position = 0;
            using var json = await JsonDocument.ParseAsync(context.Response.Body);
            Assert.True(json.RootElement.TryGetProperty("observedAt", out _));
            if (path.Contains("past-estimates"))
            {
                Assert.Equal(0, json.RootElement.GetProperty("storedQuotes").GetInt32());
                Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("run").ValueKind);
            }
            else Assert.Empty(json.RootElement.GetProperty("modules").EnumerateArray());
        }
        await using var db = fixture.Db();
        Assert.Empty(await db.Set<EstimatingDashboard.Api.Models.PastEstimateSyncProgress>().ToListAsync());
        await db.Database.OpenConnectionAsync();
        await using var command = db.Database.GetDbConnection().CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE name='FulcrumSyncActivities'";
        Assert.Equal(0L, await command.ExecuteScalarAsync());
        Assert.Equal(0, fixture.HttpHandler.Requests);
    }

    private sealed class TestAuthentication(IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        protected override Task<AuthenticateResult> HandleAuthenticateAsync() => Task.FromResult(AuthenticateResult.NoResult());
    }
}
