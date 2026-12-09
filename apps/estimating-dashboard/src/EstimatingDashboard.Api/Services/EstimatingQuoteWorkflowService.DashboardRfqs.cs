using System.Text.Json;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

public sealed partial class EstimatingQuoteWorkflowService
{
    private async Task<Dictionary<int, EstimatingVendorRfqsOutstandingDto>> DashboardRfqCountsAsync(
        int[] quoteIds, CancellationToken ct)
    {
        var counts = quoteIds.ToDictionary(id => id, _ => new EstimatingVendorRfqsOutstandingDto(0, 0));
        if (quoteIds.Length == 0) return counts;

        var requests = await db.Set<VendorQuoteRequest>().AsNoTracking()
            .Where(request => quoteIds.Contains(request.QuoteHistoryId)).ToListAsync(ct);
        if (requests.Count == 0) return counts;

        var states = await db.Set<MaterialPurchasingState>().AsNoTracking()
            .Where(state => quoteIds.Contains(state.QuoteHistoryId)).ToListAsync(ct);
        var links = states.SelectMany(DashboardTrackingLinks)
            .ToLookup(entry => (entry.QuoteId, entry.Link.RequestId));

        var openRequests = new List<(VendorQuoteRequest Request, MaterialDraftLink? Link, bool Waiting)>();
        foreach (var request in requests)
        {
            var status = VendorQuoteStatuses.Normalize(request.Status);
            if (status == VendorQuoteStatuses.QuoteReceived
                || request.Status.Trim().ToLowerInvariant() is "reply received" or "declined" or "cancelled")
                continue;

            var saved = links[(request.QuoteHistoryId, request.Id)];
            var current = saved.FirstOrDefault(entry => entry.Current && MatchesDashboardTrackingLink(request, entry.Link));
            if (current is null && (saved.Any() || LooksLikeManagedRfq(request.Title) || string.IsNullOrWhiteSpace(request.VendorEmail)))
                continue;
            openRequests.Add((request, current?.Link, status == VendorQuoteStatuses.WaitingOnVendor));
        }

        var correspondenceCandidates = openRequests.Where(entry => entry.Link is null
                && VendorQuoteService.IsCorrespondenceCandidate(entry.Request))
            .Select(entry => entry.Request.Id).ToArray();
        var correspondenceIds = new HashSet<int>();
        if (correspondenceCandidates.Length > 0)
        {
            var activity = await db.Set<VendorQuoteActivity>().AsNoTracking()
                .Where(item => correspondenceCandidates.Contains(item.RequestId) && item.RemovedAt == null)
                .Select(item => new VendorQuoteActivity { RequestId = item.RequestId, Kind = item.Kind, Text = item.Text })
                .ToListAsync(ct);
            correspondenceIds = activity.GroupBy(item => item.RequestId)
                .Where(VendorQuoteService.HasAutomaticCorrespondenceActivity).Select(group => group.Key).ToHashSet();
        }

        // Batch only fields needed to recognize vendor responses and deliberately tracked sends.
        // A dashboard read does not fetch attachment bodies or trigger Fulcrum or Outlook.
        var evidenceIds = openRequests.Where(entry => entry.Waiting || correspondenceIds.Contains(entry.Request.Id))
            .Select(entry => entry.Request.Id).ToArray();
        var evidence = evidenceIds.Length == 0 ? [] : await db.Set<VendorQuoteMessage>().AsNoTracking()
            .Where(message => message.RequestId.HasValue && evidenceIds.Contains(message.RequestId.Value)
                && quoteIds.Contains(message.QuoteHistoryId) && message.RemovedAt == null && message.MovedAt == null
                && (message.Direction == "incoming" || message.Direction == "outgoing" && message.IsRateRequest))
            .Select(message => new DashboardRfqEvidence(message.QuoteHistoryId, message.RequestId!.Value, message.Direction,
                message.SourceMessageId, message.SentAt, message.FromAddress, message.VendorEmail, message.IsRateRequest))
            .ToListAsync(ct);
        var byRequest = evidence.ToLookup(message => (message.QuoteId, message.RequestId));

        foreach (var (request, link, waiting) in openRequests)
        {
            var mail = byRequest[(request.QuoteHistoryId, request.Id)];
            if (correspondenceIds.Contains(request.Id) && !mail.Any(message => IsTrackedRfqSend(message, request, link)))
                continue;

            var count = counts[request.QuoteHistoryId];
            if (!waiting)
            {
                counts[request.QuoteHistoryId] = count with { ToSend = count.ToSend + 1 };
                continue;
            }

            // Use the synchronized send time when available. A manually selected Waiting on
            // vendor provides the reply boundary for RFQs sent outside the connector.
            var sentAt = mail.Where(message => IsTrackedRfqSend(message, request, link))
                .Select(message => (DateTimeOffset?)(link?.SentAt ?? message.SentAt)).Max()
                ?? request.StatusChangedAt;
            if (!mail.Any(message => message.Direction == "incoming" && message.SentAt >= sentAt
                    && string.Equals(message.FromAddress, message.VendorEmail, StringComparison.OrdinalIgnoreCase)
                    && IsRfqVendor(request, link, message.FromAddress)))
                counts[request.QuoteHistoryId] = count with { AwaitingReply = count.AwaitingReply + 1 };
        }

        return counts;
    }

    private static IEnumerable<DashboardTrackingLink> DashboardTrackingLinks(MaterialPurchasingState state)
    {
        IReadOnlyList<MaterialDraftLink> saved;
        try { saved = MaterialDraftTracking.Read(state); }
        catch (JsonException) { return []; }
        var fingerprint = MaterialDraftTracking.QuantitiesFingerprint(state);
        return saved.Where(link => link.Kind is "material" or "op").Select(link => new DashboardTrackingLink(
            state.QuoteHistoryId, link, link.IsCurrent && (link.QuantitiesFingerprint == fingerprint
                || link.Kind == "material" && !link.AutoMatch && link.Token is null && link.QuantitiesFingerprint is null)));
    }

    // A prior request can remain in the audit history after a changed vendor creates a replacement link.
    private static bool LooksLikeManagedRfq(string title) =>
        title.EndsWith(']') && title.LastIndexOf(" [", StringComparison.Ordinal) >= 0
        && (title.StartsWith("Material pricing: ", StringComparison.Ordinal)
            || title.StartsWith("Outside processing: ", StringComparison.Ordinal));

    private static bool MatchesDashboardTrackingLink(VendorQuoteRequest request, MaterialDraftLink link) =>
        string.Equals(request.PartNumber, link.PartNumber, StringComparison.OrdinalIgnoreCase)
        && (IsRfqVendor(request, link, request.VendorEmail)
            || string.IsNullOrWhiteSpace(request.VendorEmail) && (link.RecipientEmails is null or { Count: 0 }));

    private static bool IsRfqVendor(VendorQuoteRequest request, MaterialDraftLink? link, string vendor) =>
        link?.RecipientEmails is { Count: > 0 } contacts
            ? contacts.Contains(vendor, StringComparer.OrdinalIgnoreCase)
            : string.Equals(request.VendorEmail, vendor, StringComparison.OrdinalIgnoreCase);

    private static bool IsTrackedRfqSend(DashboardRfqEvidence message, VendorQuoteRequest request, MaterialDraftLink? link) =>
        message.Direction == "outgoing" && message.IsRateRequest && IsRfqVendor(request, link, message.VendorEmail)
        && (link is null || !string.IsNullOrWhiteSpace(link.SentSourceId) && message.SourceMessageId == link.SentSourceId);

    private sealed record DashboardTrackingLink(int QuoteId, MaterialDraftLink Link, bool Current);

    private sealed record DashboardRfqEvidence(int QuoteId, int RequestId, string Direction, string SourceMessageId,
        DateTimeOffset SentAt, string FromAddress, string VendorEmail, bool IsRateRequest);
}
