using System.Text;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Endpoints;
using EstimatingDashboard.Api.Models;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SonAero.Platform.Security;

namespace EstimatingDashboard.Tests;

public sealed class PastEstimateRevisionFileTests
{
    [Fact]
    public async Task Existing_pdf_attachments_remain_readable_with_no_upload_route()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new EstimatingAccessDbContext(new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.7\nlegacy document\n%%EOF");
        var file = new PastEstimateRevisionFile
        {
            SourceId = "quote-id", RevisionLabel = "Initial", RevisionKey = "INITIAL", UploadedBy = "admin",
            UploadedUtc = DateTime.UtcNow, Content = bytes, FileName = "initial.pdf",
            Sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))
        };
        db.PastEstimateRevisionFiles.Add(file);
        var quote = new PastEstimateVersion { SourceId = file.SourceId, IsCurrent = true, QuoteNumber = 42,
            Outcome = "Sent", CapturedUtc = DateTime.UtcNow, SourceStamp = "latest", SearchText = "",
            VersionLabel = "latest", DocumentJson = "{}" };
        db.PastEstimateVersions.Add(quote);
        await db.SaveChangesAsync();
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton(db);
        await using var app = builder.Build();
        app.MapGroup("/api").MapPastEstimateRevisionFileEndpoints();
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.All(routes, route =>
        {
            Assert.Equal(new[] { "GET" }, route.Metadata.GetMetadata<HttpMethodMetadata>()!.HttpMethods);
            Assert.Contains(route.Metadata.GetOrderedMetadata<IAuthorizeData>(), a => a.Policy == EstimatingPolicies.ViewPastEstimates);
        });
        var get = routes.Single(r => r.RoutePattern.RawText!.EndsWith("{fileId:long}"));
        var ctx = new DefaultHttpContext { RequestServices = app.Services };
        ctx.Request.RouteValues["id"] = file.SourceId;
        ctx.Request.RouteValues["fileId"] = file.Id.ToString();
        ctx.Request.Method = "GET";
        ctx.Response.Body = new MemoryStream();
        await get.RequestDelegate!(ctx);
        Assert.Equal(200, ctx.Response.StatusCode);
        Assert.Equal(bytes, ((MemoryStream)ctx.Response.Body).ToArray());
        quote.Outcome = "Draft";
        await db.SaveChangesAsync();
        ctx.Response.Body = new MemoryStream();
        await get.RequestDelegate!(ctx);
        Assert.Equal(404, ctx.Response.StatusCode);
    }

    [Fact]
    public void Past_estimates_access_is_independently_selectable_in_admin()
    {
        Assert.Contains(ApplicationModuleCatalog.PermissionsForModule(ApplicationModules.Estimating),
            p => p.Key == EstimatingPermissions.ViewPastEstimates && p.Label == "View Past Estimates");
        Assert.DoesNotContain(EstimatingPermissions.ViewPastEstimates, EstimatingPermissions.ForRole("Viewer"));
    }
}
