using System.Text.Json;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using EstimatingDashboard.Api.Services;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Tests;

public sealed class DiscoveredRfqMailTests
{
    private static readonly DateTimeOffset Now = VendorQuoteTestFixture.Now;
    private const string Vendor = "quotes@vendor.example";
    private const string OtherVendorContact = "service@vendor.example";

    [Fact]
    public async Task Material_email_uses_exact_part_and_approved_contact_within_resolved_quote()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var assigned = await TrackAsync(fixture, "material", "mat-1", "AL-100", Vendor, OtherVendorContact);
        await TrackAsync(fixture, "material", "mat-2", "AL-100-200", Vendor);
        var result = await ImportAsync(fixture, VendorQuoteTestFixture.Message(subject: "RE: Quote 4445") with
        {
            FromAddress = OtherVendorContact, VendorEmail = OtherVendorContact, BodyText = "Pricing for AL-100. Please see the attachment."
        });
        Assert.Equal(assigned, result.RequestId);
        var unrelated = VendorQuoteTestFixture.Message("different-part", "Quote 4445 - AL-100.7") with { ConversationId = "other" };
        Assert.Equal("unassigned", (await ImportAsync(fixture, unrelated)).Outcome);
        var internalCopy = VendorQuoteTestFixture.Message("internal", "Quote 4445 - AL-100") with
        {
            FromAddress = "casey-team@company.example", VendorEmail = "casey-team@company.example"
        };
        Assert.Equal("duplicate", (await ImportAsync(fixture, internalCopy)).Outcome);
        Assert.Equal(2, await fixture.Db.Set<VendorQuoteMessage>().CountAsync());
    }

    [Theory]
    [InlineData("op")]
    [InlineData("material")]
    public async Task Op_vendor_match_requires_a_single_plausible_request(string competingKind)
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var op = await TrackAsync(fixture, "op", "op-1", "SUB-100", Vendor);
        var mail = VendorQuoteTestFixture.Message("op-quote", "Quote 4445 - TOP-500");
        Assert.Equal(op, (await ImportAsync(fixture, mail)).RequestId);
        await TrackAsync(fixture, competingKind, "other-1", "OTHER-10", Vendor);
        Assert.Equal(op, (await ImportAsync(fixture, mail with { SourceMessageId = "op-reply", Subject = "RE: Quote 4445" })).RequestId);
        var ambiguous = mail with { SourceMessageId = "ambiguous", ConversationId = "other-conversation" };
        Assert.Equal("unassigned", (await ImportAsync(fixture, ambiguous)).Outcome);
        Assert.Equal(2, await fixture.Db.Set<VendorQuoteRequest>().CountAsync());
    }

    [Fact]
    public async Task Outgoing_fanout_never_guesses_between_multiple_eligible_vendor_requests()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        await TrackAsync(fixture, "op", "op-1", "SUB-100", Vendor);
        await TrackAsync(fixture, "op", "op-2", "SUB-200", "second@vendor-two.example");
        var mail = Outgoing("outgoing-shared", "Quote 4445 - TOP-500", Vendor) with
        {
            ToAddresses = [Vendor, "second@vendor-two.example"]
        };
        Assert.Equal("unassigned", (await ImportAsync(fixture, mail)).Outcome);
        Assert.Equal("unassigned", (await ImportAsync(fixture, mail with { VendorEmail = "second@vendor-two.example" })).Outcome);
        Assert.All(await fixture.Db.Set<VendorQuoteRequest>().ToListAsync(), request => Assert.Equal("Untouched", request.Status));
    }

    [Fact]
    public async Task Ordinary_sent_email_is_attached_and_only_explicit_confirmation_starts_follow_up_tracking()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var requestId = await TrackAsync(fixture, "material", "mat-1", "AL-100", Vendor, OtherVendorContact);
        var mail = Outgoing("ordinary-send", "RE: Quote 4445 - AL-100", OtherVendorContact);
        Assert.Equal(requestId, (await ImportAsync(fixture, mail)).RequestId);
        var message = await fixture.Db.Set<VendorQuoteMessage>().SingleAsync();
        Assert.False(message.IsRateRequest);
        var state = await fixture.Db.Set<MaterialPurchasingState>().SingleAsync();
        Assert.Null(MaterialDraftTracking.Read(state).Single().SentAt);
        var version = (await fixture.Quotes.DetailAsync(fixture.QuoteId(), VendorQuoteTestFixture.Editor, default)).Quote.Version;
        await fixture.Quotes.SetEmailRateRequestAsync(fixture.QuoteId(), message.Id,
            new(version, true), VendorQuoteTestFixture.Editor, default);
        var confirmed = MaterialDraftTracking.Read(state).Single();
        Assert.Equal(message.SentAt, confirmed.SentAt);
        Assert.Equal(VendorQuoteStatuses.WaitingOnVendor, (await fixture.Db.Set<VendorQuoteRequest>().SingleAsync()).Status);
        Assert.Equal([OtherVendorContact], MaterialFollowUpTracking.OriginalVendorRecipients(confirmed, message));

        var followUp = mail with { SourceMessageId = "followup-send", SentAt = Now.AddHours(26), BodyText = MaterialFollowUpTracking.Body };
        // The fixture's import clock is frozen, so use a later test clock for this sent evidence.
        var laterVendors = new VendorQuoteService(fixture.Db, new LaterClock());
        Assert.Equal(requestId, (await laterVendors.ImportAsync(followUp, VendorQuoteTestFixture.Editor, default)).RequestId);
        var items = await fixture.Db.Set<VendorQuoteMessage>().ToListAsync();
        Assert.Equal("follow-up-sent", MaterialFollowUpTracking.Project(confirmed, items, VendorQuoteTestFixture.Editor, Now.AddHours(27))!.State);
    }

    [Fact]
    public async Task Discovery_recovers_untouched_unassigned_mail_and_respects_user_history()
    {
        await using var fixture = await VendorQuoteTestFixture.CreateAsync();
        var original = VendorQuoteTestFixture.Message("to-match", "Quote 4445 - AL-100");
        Assert.Equal("unassigned", (await ImportAsync(fixture, original)).Outcome);
        await ImportAsync(fixture, original with { SourceMessageId = "removed" });
        await ImportAsync(fixture, original with { SourceMessageId = "moved" });
        await ImportAsync(fixture, original with { SourceMessageId = "manual" });
        var messages = await fixture.Db.Set<VendorQuoteMessage>().ToDictionaryAsync(message => message.SourceMessageId);
        messages["removed"].RemovedAt = Now;
        messages["moved"].MovedAt = Now;
        messages["manual"].Mailbox = "";
        await fixture.Db.SaveChangesAsync();
        var requestId = await TrackAsync(fixture, "material", "mat-1", "AL-100", Vendor);
        await fixture.Vendors.ReconcileDiscoveredRfqMailAsync(fixture.QuoteId(), "material", VendorQuoteTestFixture.Editor, default);
        Assert.Equal(requestId, messages["to-match"].RequestId);
        Assert.All(messages.Where(pair => pair.Key != "to-match"), pair => Assert.Null(pair.Value.RequestId));
    }

    private static Task<VendorQuoteImportResultDto> ImportAsync(VendorQuoteTestFixture fixture, ImportVendorQuoteMessageDto mail) =>
        fixture.Vendors.ImportAsync(mail, VendorQuoteTestFixture.Editor, default);

    private static ImportVendorQuoteMessageDto Outgoing(string id, string subject, string vendor) =>
        new(id, "casey@company.example", "outgoing", subject, "casey@company.example", "Casey", [vendor],
            vendor, null, Now, null, "Could you send current pricing?", [], "rfq-conversation");

    private static async Task<int> TrackAsync(VendorQuoteTestFixture fixture, string kind, string item, string part, params string[] contacts)
    {
        var quoteId = fixture.QuoteId();
        var request = await fixture.Vendors.CreateAsync(new(quoteId, "Vendor", contacts[0], $"RFQ {item}", PartNumber: part),
            VendorQuoteTestFixture.Editor, default);
        var state = await fixture.Db.Set<MaterialPurchasingState>().SingleOrDefaultAsync();
        if (state is null)
        {
            state = new MaterialPurchasingState { QuoteHistoryId = quoteId };
            fixture.Db.Add(state);
        }
        var link = new MaterialDraftLink(item, request.Request.Id, "test-fingerprint", PartNumber: part,
            RecipientEmails: contacts, Kind: kind, QuantitiesFingerprint: MaterialDraftTracking.QuantitiesFingerprint(state), AutoMatch: true);
        state.DraftsJson = JsonSerializer.Serialize(MaterialDraftTracking.Read(state).Append(link));
        await fixture.Db.SaveChangesAsync();
        return request.Request.Id;
    }

    private sealed class LaterClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.AddHours(27);
    }
}
