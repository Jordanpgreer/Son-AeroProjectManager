using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed partial class QuoteMaterialPurchasingService
{
    private async Task<MaterialPurchasingState?> SynchronizeTrackingAsync(EstimatingQuoteHistoryRecord quote,
        MaterialRequirementsDto inspection, MaterialPurchasingState? state, bool discover, EstimatingAccessProfile access,
        CancellationToken ct)
    {
        if (inspection.PlanningSource is not (PurchasingPlanningSources.Fulcrum or PurchasingPlanningSources.Mixed))
            return state;

        var completeInspection = inspection.PlanningSource == PurchasingPlanningSources.Fulcrum;
        var original = Drafts(state);
        var fingerprints = inspection.Materials.ToDictionary(material => material.ItemId, Fingerprint, StringComparer.Ordinal);
        var quantityFingerprint = MaterialDraftTracking.QuantitiesFingerprint(state);
        var links = original.Select(link => completeInspection && link.Kind == "material" && link.IsCurrent
                && (!fingerprints.TryGetValue(link.ItemId, out var fingerprint) || fingerprint != link.Fingerprint)
            ? link with { IsCurrent = false } : link).ToList();
        var eligible = discover ? inspection.Materials.Where(IsTrackable).ToArray() : [];
        if (eligible.Length == 0)
        {
            if (state is not null && !links.SequenceEqual(original))
            {
                state.DraftsJson = JsonSerializer.Serialize(links);
                Touch(state, access);
                await vendors.SaveAsync(ct);
            }
            return state;
        }

        var requests = await db.Set<VendorQuoteRequest>().Where(request => request.QuoteHistoryId == quote.Id)
            .ToListAsync(ct);
        var pending = eligible.Select(material =>
        {
            var previous = links.SingleOrDefault(link => link.Kind == "material" && link.ItemId == material.ItemId);
            var title = MaterialRequestTitle(material);
            var request = requests.FirstOrDefault(request => request.Id == previous?.RequestId && MatchesMaterialRequest(material, request))
                ?? requests.FirstOrDefault(request => request.Title == title && MatchesMaterialRequest(material, request));
            var keepEvidence = previous is { IsCurrent: true } && request?.Id == previous.RequestId
                && previous.Fingerprint == fingerprints[material.ItemId]
                && previous.QuantitiesFingerprint == quantityFingerprint;
            return (Material: material, Previous: previous, Request: request, Title: title, KeepEvidence: keepEvidence);
        }).Where(change => (completeInspection || change.Previous is null || change.KeepEvidence)
            && (!change.KeepEvidence || change.Previous!.AutoMatch == false)).ToArray();

        if (pending.Length == 0 && links.SequenceEqual(original)) return state;
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        foreach (var (material, previous, request, title, keepEvidence) in pending)
        {
            var emails = VendorEmails(material);
            int requestId;
            if (request is null)
            {
                requestId = (await vendors.CreateAsync(new(quote.Id, material.VendorName!, emails.FirstOrDefault() ?? "",
                    title, PartNumber: material.PartNumber), access, ct)).Request.Id;
            }
            else
            {
                requestId = request.Id;
                if (!keepEvidence && previous?.RequestId == requestId && request.Status != VendorQuoteStatuses.Untouched)
                    await vendors.UpdateAsync(requestId, new(request.Version, request.VendorName, request.Title,
                        VendorQuoteStatuses.Untouched, request.FollowUpDate,
                        "Material requirements changed. Confirm sending before marking Waiting on vendor."), access, ct);
            }

            links.RemoveAll(link => link.Kind == "material" && link.ItemId == material.ItemId);
            links.Add(keepEvidence ? previous! with { AutoMatch = true }
                : new(material.ItemId, requestId, fingerprints[material.ItemId], PartNumber: material.PartNumber,
                    RecipientEmails: emails, QuantitiesFingerprint: quantityFingerprint, AutoMatch: true));
        }
        state ??= NewState(quote);
        state.DraftsJson = JsonSerializer.Serialize(links);
        Touch(state, access);
        await vendors.SaveAsync(ct);
        if (pending.Length > 0)
            await vendors.ReconcileDiscoveredRfqMailAsync(quote.Id, "material", access, ct);
        await transaction.CommitAsync(ct);
        return state;
    }

    private static bool MatchesMaterialRequest(MaterialRequirementDto material, VendorQuoteRequest request) =>
        string.Equals(request.PartNumber, material.PartNumber, StringComparison.OrdinalIgnoreCase)
        && (material.VendorEmails.Contains(request.VendorEmail, StringComparer.OrdinalIgnoreCase)
            || (material.VendorEmails.Count == 0 && request.VendorEmail.Length == 0
                && string.Equals(request.VendorName, material.VendorName, StringComparison.OrdinalIgnoreCase)));

    private static bool IsTrackable(MaterialRequirementDto material) => material.Status == "needs-rfq"
        && material.ItemId is { Length: > 0 and <= 100 } && !material.ItemId.Any(char.IsControl)
        && material.PartNumber is { Length: > 0 and <= 160 } && !string.IsNullOrWhiteSpace(material.PartNumber)
        && !material.PartNumber.Any(char.IsControl)
        && material.VendorName is { Length: > 0 and <= 200 } vendor && !string.IsNullOrWhiteSpace(vendor)
        && !vendor.Any(char.IsControl);

    private static IReadOnlyList<string> VendorEmails(MaterialRequirementDto material) =>
        material.VendorEmails.Select(email => email.ToLowerInvariant()).Distinct().ToArray();

    private static void GuardInspectionQuantities(MaterialPurchasingState? inspected, MaterialPurchasingState? current)
    {
        if (MaterialDraftTracking.QuantitiesFingerprint(inspected) != MaterialDraftTracking.QuantitiesFingerprint(current))
            throw new VendorQuoteException(409, "The quoted quantities changed during material inspection. Refresh and try again.");
    }
}
