using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

public sealed partial class VendorQuoteService
{
    private async Task<MaterialMessageMatch> MatchDiscoveredRfqMailAsync(int quoteId, string subjectItem, ImportVendorQuoteMessageDto dto,
        string vendor, string direction, string body, IReadOnlyList<string> recipients, IReadOnlyList<MaterialDraftLink> links,
        MaterialPurchasingState state, MaterialMessageMatch noMatch, CancellationToken ct)
    {
        var participants = (direction == "outgoing" ? recipients : [vendor]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fingerprint = MaterialDraftTracking.QuantitiesFingerprint(state);
        var current = links.Where(link => link.IsCurrent && link.QuantitiesFingerprint == fingerprint
            && link.Kind is "material" or "op" && link.RecipientEmails?.Any(participants.Contains) == true).ToArray();
        if (!current.Any(link => link.AutoMatch)) return noMatch;
        var unassigned = noMatch with { SuppressLegacy = true };

        // An old or altered tracking token must not gain a match from weaker evidence.
        if (dto.MaterialDraftToken is not null) return unassigned;
        if (direction == "outgoing" && !string.Equals(dto.Mailbox.Trim(), dto.FromAddress.Trim(), StringComparison.OrdinalIgnoreCase))
            return unassigned;

        var known = await ConversationLinksAsync(quoteId, dto.ConversationId, current, ct);
        if (known.Length > 0)
            return await ResolveDiscoveredMatchAsync(quoteId, vendor, known, unassigned, ct);

        var materials = current.Where(link => link.Kind == "material").ToArray();
        var parts = materials.Where(link => NamesMaterial(link, subjectItem, body)).ToArray();
        if (parts.Length > 0)
            return await ResolveDiscoveredMatchAsync(quoteId, vendor, parts, unassigned, ct);

        // The same vendor can quote materials and outside processing. A top-level
        // part number cannot distinguish those requests or two OPs for that vendor.
        if (materials.Length > 0) return unassigned;
        return await ResolveDiscoveredMatchAsync(quoteId, vendor, current, unassigned, ct);
    }

    private async Task<MaterialDraftLink[]> ConversationLinksAsync(int quoteId, string? conversation,
        MaterialDraftLink[] candidates, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(conversation)) return [];
        var ids = candidates.Select(link => link.RequestId).Distinct().ToArray();
        var matches = await db.Set<VendorQuoteMessage>().AsNoTracking()
            .Where(message => message.QuoteHistoryId == quoteId && message.ConversationId == conversation
                && message.RequestId.HasValue && ids.Contains(message.RequestId.Value)
                && message.RemovedAt == null && message.MovedAt == null)
            .Select(message => message.RequestId!.Value).Distinct().ToListAsync(ct);
        return candidates.Where(link => MaterialDraftTracking.MatchesConversation(link, conversation)
            || matches.Contains(link.RequestId)).ToArray();
    }

    private async Task<MaterialMessageMatch> ResolveDiscoveredMatchAsync(int quoteId, string vendor,
        MaterialDraftLink[] links, MaterialMessageMatch unassigned, CancellationToken ct)
    {
        if (links.Length != 1 || !links[0].AutoMatch
            || links[0].RecipientEmails?.Contains(vendor, StringComparer.OrdinalIgnoreCase) != true) return unassigned;
        var link = links[0];
        var request = await db.Set<VendorQuoteRequest>().SingleOrDefaultAsync(row => row.Id == link.RequestId
            && row.QuoteHistoryId == quoteId, ct);
        return request is null || !RequestMatchesPurchasingLink(request, link) ? unassigned
            : unassigned with { Request = request, Link = link };
    }

    private static bool RequestMatchesPurchasingLink(VendorQuoteRequest request, MaterialDraftLink link) =>
        string.Equals(request.PartNumber, link.PartNumber, StringComparison.OrdinalIgnoreCase)
        && link.RecipientEmails?.Contains(request.VendorEmail, StringComparer.OrdinalIgnoreCase) == true;

    private static bool NamesMaterial(MaterialDraftLink link, string subjectItem, string body)
    {
        var part = link.PartNumber;
        if (string.IsNullOrWhiteSpace(part)) return false;
        return string.Equals(part, subjectItem, StringComparison.OrdinalIgnoreCase)
            || part.Length >= 3 && (ContainsPartReference(subjectItem, part) || ContainsPartReference(body, part));
    }

    private static bool ContainsPartReference(string text, string part)
    {
        for (var index = text.IndexOf(part, StringComparison.OrdinalIgnoreCase); index >= 0;
            index = text.IndexOf(part, index + part.Length, StringComparison.OrdinalIgnoreCase))
        {
            var end = index + part.Length;
            var hasPrefix = index > 0 && (IsPartCharacter(text[index - 1])
                || index > 1 && text[index - 1] == '.' && IsPartCharacter(text[index - 2]));
            var hasSuffix = end < text.Length && (IsPartCharacter(text[end])
                || end + 1 < text.Length && text[end] == '.' && IsPartCharacter(text[end + 1]));
            if (!hasPrefix && !hasSuffix) return true;
        }
        return false;
    }

    private static bool IsPartCharacter(char character) => char.IsLetterOrDigit(character) || character is '-' or '_' or '/';

    // Called in the discovery transaction after the complete set of links has
    // been persisted. Previously assigned or manually attached mail stays in place.
    internal async Task ReconcileDiscoveredRfqMailAsync(int quoteId, string kind, EstimatingAccessProfile access, CancellationToken ct)
    {
        Guard(access, true);
        var state = await db.Set<MaterialPurchasingState>().SingleOrDefaultAsync(row => row.QuoteHistoryId == quoteId, ct);
        if (state is null) return;
        var links = MaterialDraftTracking.Read(state);
        var unmatched = new MaterialMessageMatch(null, state, null, false, new HashSet<int>());
        var activeContacts = links.Where(link => link.IsCurrent && link.AutoMatch && link.Kind == kind)
            .SelectMany(link => link.RecipientEmails ?? []).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if (activeContacts.Length == 0) return;
        var pending = await db.Set<VendorQuoteMessage>()
            .Where(message => message.QuoteHistoryId == quoteId && message.RequestId == null && message.Mailbox != ""
                && activeContacts.Contains(message.VendorEmail) && message.MaterialDraftToken == null
                && message.RemovedAt == null && message.MovedAt == null)
            .OrderByDescending(message => message.Id).Take(100).ToListAsync(ct);
        foreach (var message in pending)
        {
            if (db.Entry(message).State == EntityState.Deleted || IsInternalMailCorrespondent(message.VendorEmail, message.Mailbox)
                || MatchQuoteNumber(message.Subject) is null) continue;
            var subjectItem = QuoteSubject.Match(message.Subject).Groups["item"].Value.Trim();
            var recipients = JsonSerializer.Deserialize<string[]>(message.ToAddressesJson) ?? [];
            var dto = new ImportVendorQuoteMessageDto(message.SourceMessageId, message.Mailbox, message.Direction,
                message.Subject, message.FromAddress, message.FromName, recipients, message.VendorEmail, null, message.SentAt,
                message.ReceivedAt, message.BodyText, [], message.ConversationId);
            var match = await MatchDiscoveredRfqMailAsync(quoteId, subjectItem, dto, message.VendorEmail, message.Direction,
                message.BodyText, recipients, links, state, unmatched, ct);
            if (match.Request is not { } request || match.Link is not { } link || link.Kind != kind) continue;
            // Several recipient copies may exist for mail synced before discovery.
            if (message.Direction == "outgoing")
            {
                var key = MaterialDraftTracking.SentDeduplicationKey(message.SourceMessageId);
                if (pending.Any(other => other.Id != message.Id && other.DeduplicationKey == key)
                    || await db.Set<VendorQuoteMessage>().AnyAsync(other => other.Id != message.Id && other.DeduplicationKey == key, ct))
                    continue;
                await CollapseMaterialFanoutAsync(link, message, ct);
                message.DeduplicationKey = key;
            }
            message.Request = request;
            message.RequestId = request.Id;
            var when = message.ReceivedAt ?? message.SentAt;
            if (request.LastMessageAt is null || request.LastMessageAt < when) request.LastMessageAt = when;
            request.UpdatedAt = clock.GetUtcNow();
            request.Version++;
            AddActivity(request, "email", $"Email matched to {request.VendorName} after RFQ discovery", access, null, message.Subject);
        }
        await SaveAsync(ct);
    }
}
