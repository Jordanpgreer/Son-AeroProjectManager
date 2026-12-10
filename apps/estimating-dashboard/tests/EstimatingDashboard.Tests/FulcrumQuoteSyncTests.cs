using System.Net;
using System.Text;
using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using SonAero.Platform.Integrations;

namespace EstimatingDashboard.Tests;

[Collection("Enterprise quote synchronization")]
public sealed class FulcrumQuoteSyncTests
{
    [Theory]
    [InlineData("{}", "Bethany")]
    [InlineData("{\"Estimating Rep\":null}", "Unassigned")]
    [InlineData("{\"Estimating Rep\":\"  \"}", "Unassigned")]
    [InlineData("{\"Estimating Rep\":\"Jordan\"}", "Jordan")]
    public void Estimator_assignment_tracks_explicit_changes_across_pulls(string fields, string expected)
    {
        var quote = new FulcrumQuoteDto("q", 42, "customer", "Draft", 0,
            JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(fields), null);
        var existing = new Dictionary<int, EstimatingQuoteHistoryRecord> { [42] = new() { EstimatingRep = "Bethany" } };
        var mapping = FulcrumQuoteMapper.Map([new(quote, null)], existing, new());
        Assert.Equal(expected, Assert.Single(mapping.Rows).EstimatingRep);
    }

    [Theory]
    [InlineData("needsApproval", FulcrumQuoteStatuses.NeedsApproval, false)]
    [InlineData("Approved", FulcrumQuoteStatuses.Approved, true)]
    [InlineData("with_sales", FulcrumQuoteStatuses.WithSales, true)]
    [InlineData("Sent", FulcrumQuoteStatuses.Sent, true)]
    [InlineData("WON", FulcrumQuoteStatuses.Won, true)]
    [InlineData("lost", FulcrumQuoteStatuses.Lost, true)]
    public void Fulcrum_statuses_have_shared_normalization_and_terminal_semantics(
        string value,
        string expected,
        bool postEstimating)
    {
        Assert.Equal(expected, FulcrumQuoteStatuses.Normalize(value));
        Assert.Equal(postEstimating, FulcrumQuoteStatuses.IsPostEstimating(value));
    }

    [Fact]
    public async Task Acumatica_quote_slot_fails_safely_until_mapping_is_configured()
    {
        IEstimatingQuoteProvider provider = new AcumaticaEstimatingQuoteProvider();

        Assert.Equal(EnterpriseDataRoutes.EstimatingQuotes, provider.RouteName);
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            provider.PullAsync(default));

        Assert.Contains("not configured", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("2026-09-01T01:30:00+00:00", "2026-09-01T02:00:00+00:00")]
    [InlineData("2026-09-01T02:00:01+00:00", "2026-09-01T02:30:00+00:00")]
    [InlineData("2026-09-01T19:00:01+00:00", "2026-09-01T19:30:00+00:00")]
    [InlineData("2026-09-01T23:59:59+00:00", "2026-09-02T00:00:00+00:00")]
    public void Schedule_returns_the_next_thirty_minute_boundary(
        string nowValue,
        string expectedValue)
    {
        var actual = FulcrumQuoteSchedule.NextRunUtc(
            DateTimeOffset.Parse(nowValue),
            TimeSpan.FromMinutes(30));

        Assert.Equal(DateTimeOffset.Parse(expectedValue), actual);
    }

    [Fact]
    public async Task Client_combines_reporting_rows_with_quote_custom_fields_and_uses_bearer_token()
    {
        var handler = new FulcrumHandler();
        var options = Options.Create(new FulcrumQuoteSyncOptions
        {
            Enabled = true,
            PageSize = 5000
        });
        var client = new FulcrumQuoteClient(
            new HttpClient(handler),
            options,
            new StubCredentialReader("secret-token"),
            NullLogger<FulcrumQuoteClient>.Instance);

        var snapshots = await client.GetQuotesAsync(default);

        var snapshot = Assert.Single(snapshots);
        Assert.Equal("quote-id", snapshot.Quote.Id);
        Assert.Equal("Acme Aerospace", snapshot.Report?.CustomerName);
        Assert.True(snapshot.Quote.CustomFields?.ContainsKey("Estimating Rep"));
        Assert.Equal("Folder path: Estimating\\Quotes\\Acme\\Q4395", snapshot.Quote.InternalNotes.GetString());
        // Reporting + bulk quotes + one shared date-definition read; never a request per quote.
        Assert.Equal(3, handler.Requests.Count);
        Assert.All(handler.Requests, request => Assert.Equal("Bearer secret-token", request.Authorization));
        Assert.All(handler.Requests, request => Assert.Equal("api.fulcrumpro.us", request.Host));
        Assert.All(handler.Requests.Where(request => !request.Path.StartsWith("/api/custom-fields/list", StringComparison.Ordinal)),
            request => Assert.Contains("Sort.Dir=ascending", request.Path, StringComparison.Ordinal));
        Assert.Contains(handler.Requests, request => request.Path.StartsWith("/api/reporting/quote/list", StringComparison.Ordinal));
        Assert.Contains(handler.Requests, request => request.Path.StartsWith("/api/quotes/list", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Client_requires_the_named_admin_hub_credential_before_any_api_call()
    {
        var handler = new FulcrumHandler();
        var client = new FulcrumQuoteClient(
            new HttpClient(handler),
            Options.Create(new FulcrumQuoteSyncOptions { Enabled = true }),
            new StubCredentialReader(null),
            NullLogger<FulcrumQuoteClient>.Instance);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.GetQuotesAsync(default));

        Assert.Contains("Admin Hub", exception.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Reporting_contract_accepts_nullable_id_and_number_fields()
    {
        var page = JsonSerializer.Deserialize<FulcrumQuoteReportPageDto>(
            """
            {
              "data": [{ "id": null, "number": null, "customerName": "Incomplete row" }],
              "totalCount": 1,
              "hasNextPage": false
            }
            """,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));

        var row = Assert.Single(Assert.IsType<FulcrumQuoteReportPageDto>(page).Data);
        Assert.Null(row.Id);
        Assert.Null(row.Number);
    }

    [Fact]
    public async Task Credential_reader_decrypts_the_saved_value_and_records_usage()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new EstimatingAccessDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();
        var protector = new SonAero.Platform.Security.MachineIntegrationSecretProtector();
        db.IntegrationCredentials.Add(new EstimatingIntegrationCredentialRecord
        {
            CredentialKey = SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi,
            DisplayName = "Fulcrum Public API",
            EncryptedSecret = protector.Protect("saved-token"),
            CreatedAt = DateTimeOffset.UtcNow,
            UpdatedAt = DateTimeOffset.UtcNow,
            UpdatedBy = "SON4L\\administrator"
        });
        await db.SaveChangesAsync();
        var reader = new IntegrationCredentialReader(db, protector, TimeProvider.System);

        var secret = await reader.GetSecretAsync(
            SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi,
            default);

        Assert.Equal("saved-token", secret);
        Assert.NotNull((await db.IntegrationCredentials.AsNoTracking().SingleAsync()).LastUsedAt);
    }

    [Fact]
    public async Task Credential_usage_does_not_commit_pending_quote_or_rfq_changes()
    {
        if (!OperatingSystem.IsWindows()) return;
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var protector = new SonAero.Platform.Security.MachineIntegrationSecretProtector();
        fixture.Db.IntegrationCredentials.Add(new EstimatingIntegrationCredentialRecord
        {
            CredentialKey = SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi,
            DisplayName = "Fulcrum Public API", EncryptedSecret = protector.Protect("saved-token"),
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow, UpdatedBy = "TEST"
        });
        await fixture.Db.SaveChangesAsync();
        var quoteId = fixture.QuoteId();
        var quote = await fixture.Db.QuoteHistory.SingleAsync(row => row.Id == quoteId);
        quote.ArdaStatus = EstimatingArdaStatuses.RfqSent;
        fixture.Db.Add(new MaterialPurchasingState { QuoteHistoryId = quoteId, DraftsJson = "[]" });

        var reader = new IntegrationCredentialReader(fixture.Db, protector, TimeProvider.System);
        Assert.Equal("saved-token", await reader.GetSecretAsync(
            SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi, default));

        await using var persisted = fixture.AnotherContext();
        Assert.Null((await persisted.QuoteHistory.SingleAsync(row => row.Id == quoteId)).ArdaStatus);
        Assert.Empty(await persisted.Set<MaterialPurchasingState>().ToListAsync());
        Assert.NotNull((await persisted.IntegrationCredentials.SingleAsync()).LastUsedAt);
        Assert.True(fixture.Db.ChangeTracker.HasChanges());
    }

    [Fact]
    public async Task Expired_credential_is_rejected_before_decryption_or_cached_reads()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        await using var db = new EstimatingAccessDbContext(new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection).Options);
        await db.Database.EnsureCreatedAsync();
        db.IntegrationCredentials.Add(new EstimatingIntegrationCredentialRecord
        {
            CredentialKey = SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi,
            DisplayName = "Expired API", EncryptedSecret = "must-not-be-decrypted",
            CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow,
            UpdatedBy = "TEST", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        });
        await db.SaveChangesAsync();
        var reader = new IntegrationCredentialReader(db,
            new SonAero.Platform.Security.MachineIntegrationSecretProtector(), TimeProvider.System);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => reader.GetSecretAsync(
            SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi, default));
        Assert.Contains("expired", error.Message);
        Assert.Null((await db.IntegrationCredentials.SingleAsync()).LastUsedAt);
    }

    [Fact]
    public async Task Mapping_and_automated_import_populate_the_current_log_and_are_idempotent()
    {
        var customFields = JsonSerializer.Deserialize<Dictionary<string, JsonElement>>("""
            {
              "CustomerContact": "Buyer One",
              "RFQ/REF No": "RFQ-100",
              "RFQ Due Date": "2026-09-10",
              "Date to Estimating": "2026-09-01",
              "Issues?": "None",
              "Quote On Track?": "Yes",
              "Quote Complexity": "B (Medium)",
              "Number of Parts in Quote": 4,
              "Estimating Status": "Quote Assigned",
              "Estimating Rep": "Bethany",
              "Estimating Completion Date": "2026-09-04",
              "Arda Status": "Must not import",
              "Arda Notes": "Must not import",
              "Arda Changed By": "Must not import",
              "Arda Changed At": "2026-09-01T12:00:00Z",
              "Estimating Due Date": "2026-09-03"
            }
            """);
        var snapshot = new FulcrumQuoteSnapshot(
            new FulcrumQuoteDto(
                "quote-id",
                4395,
                "customer-id",
                "needsApproval",
                1200m,
                customFields,
                null,
                JsonSerializer.Deserialize<JsonElement>(
                    "\"Folder path: Estimating\\\\Quotes\\\\Acme Aerospace\\\\Quote 4395\"")),
            new FulcrumQuoteReportDto(
                "quote-id",
                4395,
                "Acme Aerospace",
                "Sales One",
                "needsApproval",
                1250m));
        var mapping = FulcrumQuoteMapper.Map(
            [snapshot],
            new Dictionary<int, EstimatingQuoteHistoryRecord>(),
            new FulcrumQuoteSyncOptions());
        var row = Assert.Single(mapping.Rows);
        Assert.Equal("Needs Approval", row.QuoteStatus);
        Assert.Equal("Acme Aerospace", row.Customer);
        Assert.Equal("Buyer One", row.CustomerContact);
        Assert.Equal("Bethany", row.EstimatingRep);
        Assert.Equal(4, row.NumberOfParts);
        Assert.Equal(1250m, row.TotalValue);
        Assert.Equal(new DateTime(2026, 9, 10), row.RfqDueDate);
        Assert.Equal(new DateTime(2026, 9, 4), row.EstimatingCompletionDate);
        Assert.Equal(@"S:\Estimating\Quotes\Acme Aerospace\Quote 4395", row.QuoteFolderPath);
        Assert.True(row.UpdateQuoteFolderPath);

        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new EstimatingAccessDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();
        var importer = new EstimatingHistoryImportService(db, new EstimatingHistoryReviewStore());

        var first = await importer.ApplyAutomatedAsync(mapping.Rows, "Fulcrum API test", "FULCRUM_API_SCHEDULE", default);
        var second = await importer.ApplyAutomatedAsync(mapping.Rows, "Fulcrum API test", "FULCRUM_API_SCHEDULE", default);

        Assert.Equal(1, first.NewRecords);
        Assert.Equal(0, first.UpdatedRecords);
        Assert.Equal(0, second.NewRecords);
        Assert.Equal(1, second.UnchangedRecords);
        var record = Assert.Single(await db.QuoteHistory.ToListAsync());
        Assert.Equal("quote-id", record.SourceId);
        Assert.Equal("Bethany", record.EstimatingRep);
        Assert.Equal(EstimatingArdaStatuses.Complete, record.ArdaStatus);
        Assert.Null(record.ArdaStatusNotes);
        Assert.Equal("FULCRUM_API_SCHEDULE", record.ArdaStatusChangedBy);
        Assert.NotNull(record.ArdaStatusChangedAt);
        Assert.Null(record.EstimatingDueDateOverride);
        Assert.Equal(@"S:\Estimating\Quotes\Acme Aerospace\Quote 4395", record.QuoteFolderPath);
        Assert.Equal(2, await db.QuoteHistoryImportBatches.CountAsync());
        Assert.Equal(2, await db.QuoteHistoryAudits.CountAsync());
        Assert.Single(await db.QuoteHistoryAudits.Where(audit =>
            audit.Action == EstimatingQuoteAuditActions.WorkflowUpdated).ToListAsync());

        var ardaChangedAt = new DateTimeOffset(2026, 9, 2, 16, 30, 0, TimeSpan.Zero);
        record.ArdaStatus = EstimatingArdaStatuses.InProgress;
        record.ArdaStatusNotes = "Internal pricing follow-up";
        record.ArdaStatusChangedAt = ardaChangedAt;
        record.ArdaStatusChangedBy = "SON4L\\bethany";
        record.EstimatingDueDateOverride = new DateTime(2026, 9, 12);
        record.Version++;
        await db.SaveChangesAsync();

        var changedFulcrumRow = mapping.Rows[0] with
        {
            QuoteStatus = "Open",
            EstimatingRep = "Bethany R.",
            RfqDueDate = new DateTime(2026, 9, 11)
        };
        var third = await importer.ApplyAutomatedAsync(
            [changedFulcrumRow],
            "Fulcrum API test",
            "FULCRUM_API_SCHEDULE",
            default);
        db.ChangeTracker.Clear();
        var refreshed = await db.QuoteHistory.SingleAsync();

        Assert.Equal(1, third.UpdatedRecords);
        Assert.Equal("Open", refreshed.QuoteStatus);
        Assert.Equal("Bethany R.", refreshed.EstimatingRep);
        Assert.Equal(new DateTime(2026, 9, 11), refreshed.RfqDueDate);
        Assert.Equal(EstimatingArdaStatuses.Complete, refreshed.ArdaStatus);
        Assert.Equal("Internal pricing follow-up", refreshed.ArdaStatusNotes);
        Assert.NotEqual(ardaChangedAt, refreshed.ArdaStatusChangedAt);
        Assert.Equal("FULCRUM_API_SCHEDULE", refreshed.ArdaStatusChangedBy);
        Assert.Equal(new DateTime(2026, 9, 12), refreshed.EstimatingDueDateOverride);

        var omittedFolderField = changedFulcrumRow with
        {
            QuoteStatus = "Approved",
            QuoteFolderPath = null,
            UpdateQuoteFolderPath = false
        };
        await importer.ApplyAutomatedAsync(
            [omittedFolderField],
            "Fulcrum API test",
            "FULCRUM_API_SCHEDULE",
            default);
        db.ChangeTracker.Clear();
        Assert.Equal(
            @"S:\Estimating\Quotes\Acme Aerospace\Quote 4395",
            (await db.QuoteHistory.SingleAsync()).QuoteFolderPath);

        var explicitlyClearedFolder = omittedFolderField with
        {
            QuoteFolderPath = null,
            UpdateQuoteFolderPath = true
        };
        await importer.ApplyAutomatedAsync(
            [explicitlyClearedFolder],
            "Fulcrum API test",
            "FULCRUM_API_SCHEDULE",
            default);
        db.ChangeTracker.Clear();
        Assert.Null((await db.QuoteHistory.SingleAsync()).QuoteFolderPath);
    }

    [Fact]
    public async Task Terminal_sync_repairs_stale_Arda_status_once_even_when_provider_fields_are_equivalent()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new EstimatingAccessDbContext(options);
        await db.Database.EnsureCreatedAsync();
        var importer = new EstimatingHistoryImportService(db, new EstimatingHistoryReviewStore());
        var row = EstimatingHistoryImportService.CreateRow(
            2, "terminal-id", 4499, "Terminal Customer", null, "Sales One", "Approved", null,
            "Bethany", 500m, null, new DateTime(2026, 9, 1), null, null, null, 1, null, null);

        await importer.ApplyAutomatedAsync([row], "Fulcrum API test", "FULCRUM_API_SCHEDULE", default);
        var record = await db.QuoteHistory.SingleAsync();
        Assert.Equal(EstimatingArdaStatuses.Complete, record.ArdaStatus);
        Assert.True(record.IsCompleted);
        Assert.Null(record.Workdays);
        Assert.Single(await db.QuoteHistoryAudits.Where(audit =>
            audit.Action == EstimatingQuoteAuditActions.WorkflowUpdated).ToListAsync());

        record.ArdaStatus = EstimatingArdaStatuses.InProgress;
        record.ArdaStatusNotes = "Preserve this note";
        record.EstimatingDueDateOverride = new DateTime(2026, 9, 5);
        record.ArdaStatusChangedAt = DateTimeOffset.Parse("2026-09-02T12:00:00Z");
        record.ArdaStatusChangedBy = "SON4L\\bethany";
        record.Version++;
        await db.SaveChangesAsync();

        var repaired = await importer.ApplyAutomatedAsync(
            [row], "Fulcrum API test", "FULCRUM_API_SCHEDULE", default);
        db.ChangeTracker.Clear();
        record = await db.QuoteHistory.SingleAsync();

        Assert.Equal(1, repaired.UpdatedRecords);
        Assert.Equal(0, repaired.UnchangedRecords);
        Assert.Equal(EstimatingArdaStatuses.Complete, record.ArdaStatus);
        Assert.Equal("Preserve this note", record.ArdaStatusNotes);
        Assert.Equal(new DateTime(2026, 9, 5), record.EstimatingDueDateOverride);
        Assert.Equal("FULCRUM_API_SCHEDULE", record.ArdaStatusChangedBy);
        Assert.Equal(2, await db.QuoteHistoryAudits.CountAsync(audit =>
            audit.Action == EstimatingQuoteAuditActions.WorkflowUpdated));

        var idempotent = await importer.ApplyAutomatedAsync(
            [row], "Fulcrum API test", "FULCRUM_API_SCHEDULE", default);
        Assert.Equal(1, idempotent.UnchangedRecords);
        Assert.Equal(2, await db.QuoteHistoryAudits.CountAsync(audit =>
            audit.Action == EstimatingQuoteAuditActions.WorkflowUpdated));

        db.ChangeTracker.Clear();
        record = await db.QuoteHistory.SingleAsync();
        record.IsCompleted = false;
        record.Version++;
        await db.SaveChangesAsync();

        var queueFlagRepair = await importer.ApplyAutomatedAsync(
            [row], "Fulcrum API test", "FULCRUM_API_SCHEDULE", default);
        db.ChangeTracker.Clear();
        Assert.Equal(1, queueFlagRepair.UpdatedRecords);
        Assert.True((await db.QuoteHistory.SingleAsync()).IsCompleted);
        Assert.Equal(2, await db.QuoteHistoryAudits.CountAsync(audit =>
            audit.Action == EstimatingQuoteAuditActions.WorkflowUpdated));
    }

    [Fact]
    public async Task Manual_sync_uses_the_active_provider_and_records_the_admin_actor()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new EstimatingAccessDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();
        var importer = new EstimatingHistoryImportService(db, new EstimatingHistoryReviewStore());
        var row = EstimatingHistoryImportService.CreateRow(
            2,
            "manual-quote-id",
            5501,
            "Manual Pull Customer",
            null,
            "Sales One",
            "Open",
            null,
            "Estimator One",
            100m,
            null,
            null,
            null,
            null,
            null,
            1,
            null,
            null);
        var service = new EnterpriseQuoteSyncService(
            db,
            importer,
            [new StubQuoteProvider(new EnterpriseQuotePullResult([row], 1, []))],
            new StubProviderSource(),
            NullLogger<EnterpriseQuoteSyncService>.Instance);

        var result = await service.RunManualAsync("SON4L\\administrator", default);

        Assert.Equal(EnterpriseProviderNames.Fulcrum, result.ProviderName);
        Assert.Equal(1, result.RecordsReceived);
        Assert.Equal(1, result.NewRecords);
        Assert.Equal(0, result.UpdatedRecords);
        Assert.Equal(0, result.UnchangedRecords);
        var run = Assert.Single(await db.FulcrumQuoteSyncRuns.ToListAsync());
        Assert.Equal(FulcrumQuoteSyncStatuses.Completed, run.Status);
        Assert.Equal(result.RunId, run.Id);
        var batch = Assert.Single(await db.QuoteHistoryImportBatches.ToListAsync());
        Assert.Equal("SON4L\\administrator", batch.ImportedBy);
        Assert.Contains("manual sync", batch.FileName, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Personal_refresh_imports_only_quotes_unambiguously_assigned_to_the_estimator()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var dbOptions = new DbContextOptionsBuilder<EstimatingAccessDbContext>()
            .UseSqlite(connection)
            .Options;
        await using var db = new EstimatingAccessDbContext(dbOptions);
        await db.Database.EnsureCreatedAsync();
        var importer = new EstimatingHistoryImportService(db, new EstimatingHistoryReviewStore());
        var assigned = EstimatingHistoryImportService.CreateRow(
            2, "assigned-id", 5601, "Assigned Customer", null, "Sales", "Open", null,
            "Casey Lee", 100m, null, null, null, null, null, 1, null, null);
        var other = EstimatingHistoryImportService.CreateRow(
            3, "other-id", 5602, "Other Customer", null, "Sales", "Open", null,
            "Jordan Greer", 200m, null, null, null, null, null, 1, null, null);
        var service = new EnterpriseQuoteSyncService(
            db,
            importer,
            [new StubQuoteProvider(new EnterpriseQuotePullResult([assigned, other], 2, []))],
            new StubProviderSource(),
            NullLogger<EnterpriseQuoteSyncService>.Instance);
        var access = new EstimatingAccessProfile(
            1, "SON4L\\casey", "Casey Lee", EstimatingRoles.Editor, true);

        var result = await service.RunPersonalAsync(access, default);

        Assert.Equal(1, result.RecordsReceived);
        Assert.Equal(1, result.NewRecords);
        var imported = Assert.Single(await db.QuoteHistory.ToListAsync());
        Assert.Equal(5601, imported.QuoteNumber);
        var batch = Assert.Single(await db.QuoteHistoryImportBatches.ToListAsync());
        Assert.Equal("SON4L\\casey", batch.ImportedBy);
        Assert.Contains("personal refresh", batch.FileName, StringComparison.OrdinalIgnoreCase);
    }

    private sealed class FulcrumHandler : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(new CapturedRequest(
                request.RequestUri?.PathAndQuery ?? string.Empty,
                request.RequestUri?.Host ?? string.Empty,
                request.Headers.Authorization?.ToString()));
            var path = request.RequestUri?.AbsolutePath;
            var json = path switch
            {
                "/api/custom-fields/list" => "[]",
                "/api/reporting/quote/list" => """
                    {
                      "data": [{
                        "id": "quote-id",
                        "number": 4395,
                        "customerName": "Acme Aerospace",
                        "salesPersonName": "Sales One",
                        "status": "needsApproval",
                        "totalInPrimaryCurrency": 1250
                      }],
                      "page": 1,
                      "pageSize": 5000,
                      "totalCount": 1,
                      "totalPages": 1,
                      "hasPreviousPage": false,
                      "hasNextPage": false
                    }
                    """,
                "/api/quotes/list" => """
                    [{
                      "id": "quote-id",
                      "number": 4395,
                      "customerId": "customer-id",
                      "status": "needsApproval",
                      "totalInPrimaryCurrency": 1250,
                      "internalNotes": "Folder path: Estimating\\Quotes\\Acme\\Q4395",
                      "customFields": { "Estimating Rep": "Bethany" },
                      "externalReferences": null
                    }]
                    """,
                _ => throw new InvalidOperationException($"Unexpected Fulcrum request: {request.RequestUri}")
            };
            await Task.Yield();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }

    private sealed class StubCredentialReader(string? secret) : IIntegrationCredentialReader
    {
        public Task<string?> GetSecretAsync(
            string credentialKey,
            CancellationToken cancellationToken)
        {
            Assert.Equal(SonAero.Platform.Security.IntegrationCredentialNames.FulcrumPublicApi, credentialKey);
            return Task.FromResult(secret);
        }
    }

    private sealed class StubQuoteProvider(EnterpriseQuotePullResult result) : IEstimatingQuoteProvider
    {
        public string ProviderName => EnterpriseProviderNames.Fulcrum;
        public string RouteName => EnterpriseDataRoutes.EstimatingQuotes;

        public Task<EnterpriseQuotePullResult> PullAsync(CancellationToken cancellationToken) =>
            Task.FromResult(result);
    }

    private sealed class StubProviderSource : IEnterpriseProviderSource
    {
        public Task<string> GetActiveProviderAsync(CancellationToken cancellationToken) =>
            Task.FromResult(EnterpriseProviderNames.Fulcrum);
    }

    private sealed record CapturedRequest(string Path, string Host, string? Authorization);
}
