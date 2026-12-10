using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Endpoints;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace EstimatingDashboard.Tests;

public sealed class PastEstimateRevisionImportTests
{
    [Fact]
    public async Task Earlier_revision_replays_preserve_its_document_and_leave_latest_immutable()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new EstimatingAccessDbContext(new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection).Options);
        await PastEstimateSchema.InitializeAsync(db);
        await PastEstimateSchema.InitializeAsync(db);
        var example = PastEstimateRevisionImportEndpoints.Example();
        var earlier = Assert.Single(example.Revisions);
        var currentDoc = earlier.Document with { CustomerNotes = "Latest-only note", Total = 200, Revision = "Rev A" };
        var timestamp = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        const string source = "original-quote";
        db.PastEstimateVersions.Add(new PastEstimateVersion { SourceId = source, QuoteNumber = currentDoc.QuoteNumber,
            IsCurrent = true, Outcome = currentDoc.Outcome, CapturedUtc = timestamp, SourceStamp = "latest", SearchText = "", VersionLabel = "latest",
            DocumentJson = JsonSerializer.Serialize(currentDoc, PastEstimateRevisionImport.Json) });
        await db.SaveChangesAsync();
        Assert.Equal(new PastRevisionImportResult(1, 0), await PastEstimateRevisionImport.ImportAsync(db, example, timestamp, default));
        Assert.Equal(new PastRevisionImportResult(0, 1), await PastEstimateRevisionImport.ImportAsync(db, example, timestamp, default));
        var current = await PastEstimateQueries.DetailAsync(db, source, null, default);
        Assert.Equal("Latest-only note", current!.Document.CustomerNotes);
        var old = Assert.Single(current.Versions, v => !v.IsCurrent);
        var detail = await PastEstimateQueries.DetailAsync(db, source, old.Id, default);
        Assert.Equal(earlier.Document.CustomerNotes, detail!.Document.CustomerNotes);
        Assert.Equal(earlier.RevisionDate, detail.RevisionDate);
        Assert.Equal(earlier.Document.Presentation, detail.Document.Presentation);
        Assert.Equal(110m, detail.Document.Total);
        Assert.Equal("00012", Assert.Single(detail.Document.Parts).Number);

        var additional = earlier with { RevisionLabel = "Rev X", Document = earlier.Document with { Revision = null } };
        var conflict = earlier with { Document = earlier.Document with { CustomerNotes = "Altered historical note" } };
        var ex = await Assert.ThrowsAsync<RevisionImportException>(() => PastEstimateRevisionImport.ImportAsync(
            db, new(1, [additional, conflict]), timestamp, default));
        Assert.Equal(409, ex.Status);
        Assert.Equal(2, await db.PastEstimateVersions.CountAsync());
        var badSource = earlier with { SourceId = "wrong-source" };
        await Assert.ThrowsAsync<RevisionImportException>(() => PastEstimateRevisionImport.ImportAsync(db,
            new(1, [badSource]), timestamp, default));
        db.PastEstimateVersions.Add(new() { SourceId = "other-source", QuoteNumber = currentDoc.QuoteNumber,
            IsCurrent = true, Outcome = currentDoc.Outcome, CapturedUtc = timestamp, SourceStamp = "other", SearchText = "", VersionLabel = "other",
            DocumentJson = JsonSerializer.Serialize(currentDoc, PastEstimateRevisionImport.Json) });
        await db.SaveChangesAsync();
        var ambiguous = await Assert.ThrowsAsync<RevisionImportException>(() =>
            PastEstimateRevisionImport.ImportAsync(db, example, timestamp, default));
        Assert.Contains("multiple archived quotes", ambiguous.Message);
        Assert.Equal(new PastRevisionImportResult(0, 1), await PastEstimateRevisionImport.ImportAsync(db,
            new(1, [earlier with { SourceId = source }]), timestamp, default));

        var wrongNumber = earlier with { Document = earlier.Document with { QuoteNumber = 999 } };
        await Assert.ThrowsAsync<RevisionImportException>(() => PastEstimateRevisionImport.ImportAsync(db,
            new(1, [wrongNumber]), timestamp, default));
        Assert.Equal(3, await db.PastEstimateVersions.CountAsync());
    }

    [Fact]
    public void Sample_and_upload_require_archive_admin_authorization_and_bind_strictly()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddAuthorization();
        builder.Services.AddDbContext<EstimatingAccessDbContext>();
        builder.Services.AddSingleton(TimeProvider.System);
        var app = builder.Build();
        app.MapGroup("/api").MapPastEstimateRevisionImport();
        var routes = ((IEndpointRouteBuilder)app).DataSources.SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().ToList();
        Assert.Equal(2, routes.Count);
        Assert.All(routes, r => Assert.Contains(r.Metadata.GetOrderedMetadata<IAuthorizeData>(),
            p => p.Policy == EstimatingPolicies.ExportPastEstimates));
        var template = JsonSerializer.Serialize(PastEstimateRevisionImportEndpoints.Example(), PastEstimateRevisionImport.Json);
        var read = JsonSerializer.Deserialize<PastRevisionBatch>(template, PastEstimateRevisionImport.Json);
        Assert.True(Assert.Single(read!.Revisions).Document.Presentation!.ShowTotal);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PastRevisionBatch>(
            template.Replace("\"subtotal\"", "\"unknownAmount\""), PastEstimateRevisionImport.Json));
    }
}
