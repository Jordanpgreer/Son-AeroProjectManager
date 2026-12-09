using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;

namespace EstimatingDashboard.Tests;

public sealed partial class EstimatingQuoteWorkflowServiceTests
{
    [Fact]
    public async Task Dashboard_counts_current_vendor_rfqs_and_waits_only_until_a_valid_vendor_reply()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var quote = DashboardQuote(2700, new(2026, 11, 28));
        fixture.Db.Add(quote);

        const string vendor = "quotes@vendor.example";
        const string secondaryVendor = "sales@vendor.example";
        var material = AddDashboardRfq(fixture, quote, "Material pricing: MAT [m1]", VendorQuoteStatuses.Untouched, part: "MAT");
        var operation = AddDashboardRfq(fixture, quote, "Outside processing: Finish [op1]", VendorQuoteStatuses.WaitingOnVendor, part: "FINISH");
        var replied = AddDashboardRfq(fixture, quote, "Material pricing: OTHER [m2]", VendorQuoteStatuses.WaitingOnVendor, part: "OTHER");
        var old = AddDashboardRfq(fixture, quote, "Material pricing: OLD [m3]", VendorQuoteStatuses.Untouched, part: "OLD");
        var stale = AddDashboardRfq(fixture, quote, "Outside processing: Stale quantities [op2]", VendorQuoteStatuses.Untouched, part: "OP2");
        AddDashboardRfq(fixture, quote, "Outside processing: Prior vendor [op3]", VendorQuoteStatuses.Untouched, part: "OP3");
        AddDashboardRfq(fixture, quote, "Manual request", VendorQuoteStatuses.Untouched);
        var manualWaiting = AddDashboardRfq(fixture, quote, "Manual waiting", "rates requested");
        AddDashboardRfq(fixture, quote, "No vendor email", VendorQuoteStatuses.Untouched, vendor: "");
        AddDashboardRfq(fixture, quote, "Cancelled", "cancelled");
        AddDashboardRfq(fixture, quote, "Reply received", "reply received");
        AddDashboardRfq(fixture, quote, "Already priced", VendorQuoteStatuses.QuoteReceived);
        var automatic = AddDashboardRfq(fixture, quote, $"Correspondence with {vendor}", VendorQuoteStatuses.Untouched);
        automatic.Activity.Add(new VendorQuoteActivity { Request = automatic, Kind = "email", Text = "Email received from vendor" });
        await fixture.Db.SaveChangesAsync();

        var sentAt = DashboardNow.AddDays(-2);
        AddDashboardRfqMail(fixture, operation, "current-op-send", "outgoing", vendor, sentAt, rateRequest: true);
        AddDashboardRfqMail(fixture, operation, "prior-reply", "incoming", vendor, sentAt.AddDays(-1));
        AddDashboardRfqMail(fixture, operation, "removed-reply", "incoming", vendor, sentAt.AddHours(1)).RemovedAt = DashboardNow;
        AddDashboardRfqMail(fixture, operation, "moved-reply", "incoming", vendor, sentAt.AddHours(2)).MovedAt = DashboardNow;
        AddDashboardRfqMail(fixture, operation, "unknown-reply", "incoming", "unrelated@elsewhere.example", sentAt.AddHours(3));
        AddDashboardRfqMail(fixture, replied, "current-material-send", "outgoing", vendor, sentAt, rateRequest: true);
        // A valid reply from another address on the vendor record can predate the import of its send.
        AddDashboardRfqMail(fixture, replied, "secondary-contact-reply", "incoming", secondaryVendor, sentAt.AddHours(4));
        AddDashboardRfqMail(fixture, manualWaiting, "ordinary-sent-mail", "outgoing", vendor, sentAt);

        var state = new MaterialPurchasingState { QuoteHistoryId = quote.Id };
        var fingerprint = MaterialDraftTracking.QuantitiesFingerprint(state);
        state.DraftsJson = JsonSerializer.Serialize(new[]
        {
            Link(material, "m1"),
            Link(operation, "op1", "op") with { SentAt = sentAt, SentSourceId = "current-op-send" },
            Link(replied, "m2") with { SentAt = sentAt, SentSourceId = "current-material-send" },
            Link(old, "m3") with { IsCurrent = false },
            Link(stale, "op2", "op") with { QuantitiesFingerprint = "old-quantities" }
        });
        fixture.Db.Add(state);
        await fixture.Db.SaveChangesAsync();
        fixture.Db.ChangeTracker.Clear();

        var row = Assert.Single((await Dashboard(fixture)).Records);
        Assert.Equal(new EstimatingVendorRfqsOutstandingDto(2, 2), row.VendorRfqsOutstanding);
        Assert.Empty(fixture.Db.ChangeTracker.Entries());

        MaterialDraftLink Link(VendorQuoteRequest request, string itemId, string kind = "material") =>
            new(itemId, request.Id, itemId, PartNumber: request.PartNumber, RecipientEmails: [vendor, secondaryVendor],
                QuantitiesFingerprint: fingerprint, Kind: kind, AutoMatch: true);
    }

    [Fact]
    public async Task Dashboard_rfq_counts_follow_quote_status_access_and_completed_rows_keep_their_value()
    {
        await using var fixture = await Fixture.CreateAsync(DashboardNow);
        var mine = DashboardQuote(2701, new(2026, 11, 23));
        var team = DashboardQuote(2702, new(2026, 11, 24), "Morgan");
        var closed = DashboardQuote(2703, new(2026, 11, 24));
        closed.IsCompleted = true;
        closed.TotalValue = 2500m;
        var quiet = DashboardQuote(2704, new(2026, 11, 25));
        fixture.Db.AddRange(mine, team, closed, quiet);
        AddDashboardRfq(fixture, mine, "Manual RFQ", VendorQuoteStatuses.Untouched);
        AddDashboardRfq(fixture, team, "Team RFQ", VendorQuoteStatuses.WaitingOnVendor);
        AddDashboardRfq(fixture, closed, "Completed quote RFQ", VendorQuoteStatuses.Untouched);
        await fixture.Db.SaveChangesAsync();

        var editor = Editor("Casey Lee");
        var rows = (await Dashboard(fixture, editor, scope: "all")).Records.ToDictionary(row => row.QuoteNumber);
        Assert.Equal(new EstimatingVendorRfqsOutstandingDto(1, 0), rows[2701].VendorRfqsOutstanding);
        Assert.Null(rows[2702].VendorRfqsOutstanding);
        Assert.Null(rows[2703].VendorRfqsOutstanding);
        Assert.Equal(2500m, rows[2703].TotalValue);
        Assert.Equal(new EstimatingVendorRfqsOutstandingDto(0, 0), rows[2704].VendorRfqsOutstanding);

        var teamRow = Assert.Single((await Dashboard(fixture, editor with { Role = EstimatingRoles.Admin },
            scope: "all", page: 2, pageSize: 1)).Records);
        Assert.Equal(2702, teamRow.QuoteNumber);
        Assert.Equal(new EstimatingVendorRfqsOutstandingDto(0, 1), teamRow.VendorRfqsOutstanding);

        var quotesOnly = editor with { GrantedPermissions = [EstimatingPermissions.QuotesView] };
        var privateRow = Assert.Single((await Dashboard(fixture, quotesOnly, search: "2701")).Records);
        Assert.Null(privateRow.VendorRfqsOutstanding);
        Assert.DoesNotContain("VendorRfqsOutstanding", JsonSerializer.Serialize(privateRow));
    }

    private static VendorQuoteRequest AddDashboardRfq(Fixture fixture, EstimatingQuoteHistoryRecord quote,
        string title, string status, string vendor = "quotes@vendor.example", string? part = null)
    {
        var request = new VendorQuoteRequest { QuoteHistory = quote, Title = title, Status = status, PartNumber = part,
            VendorEmail = vendor, VendorName = "Vendor", ThreadKey = title, StatusChangedAt = DashboardNow };
        fixture.Db.Add(request);
        return request;
    }

    private static VendorQuoteMessage AddDashboardRfqMail(Fixture fixture, VendorQuoteRequest request,
        string source, string direction, string vendor, DateTimeOffset sentAt, bool rateRequest = false)
    {
        var mail = new VendorQuoteMessage
        {
            QuoteHistory = request.QuoteHistory, Request = request, SourceMessageId = source, DeduplicationKey = source,
            Direction = direction, VendorEmail = vendor, FromAddress = direction == "incoming" ? vendor : "estimator@shop.example",
            SentAt = sentAt, IsRateRequest = rateRequest
        };
        fixture.Db.Add(mail);
        return mail;
    }
}
