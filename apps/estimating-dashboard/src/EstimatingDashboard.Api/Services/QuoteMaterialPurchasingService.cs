using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed partial class QuoteMaterialPurchasingService(EstimatingAccessDbContext db, VendorQuoteService vendors,
    IFulcrumMaterialRequirementsReader requirements, TimeProvider clock)
{
    public Task<MaterialRequirementsDto> ReadAsync(int id, EstimatingAccessProfile access, CancellationToken ct) =>
        InspectWithTrackingAsync(id, access, ct, discover: false);

    public Task<MaterialRequirementsDto> DiscoverAsync(int id, EstimatingAccessProfile access, CancellationToken ct) =>
        InspectWithTrackingAsync(id, access, ct, discover: true);

    private async Task<MaterialRequirementsDto> InspectWithTrackingAsync(int id, EstimatingAccessProfile access, CancellationToken ct,
        bool discover)
    {
        // Quote authorization precedes state access and all provider requests.
        var quote = await vendors.QuoteAsync(id, access, discover, ct);
        var inspectedState = await StateSnapshotAsync(id, ct);
        var result = await InspectAsync(quote, Selections(inspectedState), ct);
        if (access.IsPreview || !VendorQuoteService.Has(access, EstimatingPermissions.ManageQuotes))
            return await WithRequestsAsync(result, inspectedState, access, ct);

        using var tracking = await PurchasingTrackingLock.AcquireAsync(id, ct);
        var state = await StateAsync(id, ct);
        GuardInspectionQuantities(inspectedState, state);
        state = await SynchronizeTrackingAsync(quote, result, state, discover, access, ct);
        return await WithRequestsAsync(result, state, access, ct);
    }

    public async Task<MaterialRequirementsDto> SaveQuantitiesAsync(int id, SaveMaterialQuantitiesDto dto,
        EstimatingAccessProfile access, CancellationToken ct)
    {
        var quote = await vendors.QuoteAsync(id, access, true, ct);
        var selections = Validate(dto.Quantities);
        var inspectedState = await StateSnapshotAsync(id, ct);
        VendorQuoteService.Version(inspectedState?.Version ?? 0, dto.ExpectedVersion);
        // Check current Fulcrum parts and compute successfully before saving corrections.
        var result = await InspectAsync(quote, selections, ct);
        if (selections.Any(selection => !result.Parts.Any(part => part.ItemId == selection.ItemId)))
            throw new VendorQuoteException(400, "A selected part is no longer on this Fulcrum quote. Refresh and confirm its current parts.");
        using var tracking = await PurchasingTrackingLock.AcquireAsync(id, ct);
        var state = await StateAsync(id, ct);
        VendorQuoteService.Version(state?.Version ?? 0, dto.ExpectedVersion);
        state ??= NewState(quote);
        state.QuantitiesJson = JsonSerializer.Serialize(selections);
        Touch(state, access);
        var audit = string.Join("; ", result.Parts.Where(p => p.QuantitiesOverridden)
            .Select(p => $"{p.PartNumber}: {string.Join(" / ", p.Quantities)}"));
        db.Add(new QuoteStatusActivity { QuoteHistoryId = id, Kind = "details",
            Text = selections.Count == 0 ? "Material quantities reset to Fulcrum" : "Material quote quantities confirmed in Arda",
            NewValue = audit[..Math.Min(4000, audit.Length)], OccurredAt = clock.GetUtcNow(),
            AccountName = access.AccountName, DisplayName = access.DisplayName });
        await vendors.SaveAsync(ct);
        return await WithRequestsAsync(result, state, access, ct);
    }

    public async Task<MaterialRfqDraftFile> DraftAsync(int id, string itemId, EstimatingAccessProfile access, CancellationToken ct)
    {
        var quote = await vendors.QuoteAsync(id, access, true, ct);
        if (string.IsNullOrWhiteSpace(itemId) || itemId.Length > 100 || itemId.Any(char.IsControl))
            throw new VendorQuoteException(400, "Choose a valid material from this quote.");
        var inspectedState = await StateSnapshotAsync(id, ct);
        // Fresh data prevents obsolete browser quantities, stock decisions, and recipients.
        var review = await InspectAsync(quote, Selections(inspectedState), ct);
        var material = review.Materials.SingleOrDefault(x => x.ItemId == itemId)
            ?? throw new VendorQuoteException(404, "This material is not on the quote's current production BOM.");
        using var tracking = await PurchasingTrackingLock.AcquireAsync(id, ct);
        var state = await StateAsync(id, ct);
        GuardInspectionQuantities(inspectedState, state);
        var fingerprint = Fingerprint(material);
        var links = Drafts(state).ToList();
        var previous = links.SingleOrDefault(x => x.Kind == "material" && x.ItemId == itemId);
        var requests = await db.Set<VendorQuoteRequest>().Where(x => x.QuoteHistoryId == id).ToListAsync(ct);
        // Only this material's saved link may be reused. Another material or an OP
        // can share the same part and vendor without sharing its RFQ history.
        var existing = requests.FirstOrDefault(x => x.Id == previous?.RequestId && MatchesMaterialRequest(material, x));
        var sameRequirements = existing is not null && previous is { IsCurrent: true } && previous.Fingerprint == fingerprint
            && previous.QuantitiesFingerprint == MaterialDraftTracking.QuantitiesFingerprint(state);
        var sameDraft = sameRequirements && MaterialDraftTracking.ValidToken(previous!.Token);
        var token = sameDraft ? previous!.Token! : Guid.NewGuid().ToString("N");
        var draft = MaterialRfqDraft.Create(review.QuoteNumber, material, token);
        if (sameDraft) return draft;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        int requestId;
        if (existing is null)
            requestId = (await vendors.CreateAsync(new(id, material.VendorName ?? "", material.VendorEmails[0],
                MaterialRequestTitle(material), PartNumber: material.PartNumber), access, ct)).Request.Id;
        else
        {
            requestId = existing.Id;
            if (!sameRequirements)
                await vendors.UpdateAsync(existing.Id, new(existing.Version, existing.VendorName, existing.Title,
                    VendorQuoteStatuses.Untouched, existing.FollowUpDate,
                    "A new material draft was prepared for the current full requirements. Confirm sending before marking Waiting on vendor."), access, ct);
        }
        links.RemoveAll(x => x.Kind == "material" && x.ItemId == itemId);
        var link = sameRequirements ? previous! : new MaterialDraftLink(itemId, requestId, fingerprint,
            PartNumber: material.PartNumber, RecipientEmails: VendorEmails(material),
            QuantitiesFingerprint: MaterialDraftTracking.QuantitiesFingerprint(state), AutoMatch: previous?.AutoMatch == true);
        links.Add(link with { Token = token, PreparedAt = clock.GetUtcNow(), Subject = $"Quote {review.QuoteNumber} - {material.PartNumber}",
            TemplateText = draft.PlainText });
        state ??= NewState(quote);
        state.DraftsJson = JsonSerializer.Serialize(links);
        Touch(state, access);
        await vendors.SaveAsync(ct);
        await transaction.CommitAsync(ct);
        // Preparing a draft never labels a message sent or advances its RFQ to Waiting on vendor.
        return draft;
    }

    private static string MaterialRequestTitle(MaterialRequirementDto material)
    {
        const string prefix = "Material pricing: ";
        var suffix = $" [{material.ItemId}]";
        var numberLength = Math.Max(0, 240 - prefix.Length - suffix.Length);
        return prefix + material.PartNumber[..Math.Min(material.PartNumber.Length, numberLength)] + suffix;
    }

    private Task<MaterialRequirementsDto> InspectAsync(EstimatingQuoteHistoryRecord quote,
        IReadOnlyList<MaterialQuantitySelectionDto> selections, CancellationToken ct) =>
        requirements.InspectAsync(quote.Id, quote.QuoteNumber, quote.SourceId, ct,
            MaterialQuantitySelections.ToOverrides(selections));

    private async Task<MaterialRequirementsDto> WithRequestsAsync(MaterialRequirementsDto result, MaterialPurchasingState? state,
        EstimatingAccessProfile access, CancellationToken ct)
    {
        var links = Drafts(state);
        var requests = await db.Set<VendorQuoteRequest>().AsNoTracking().Where(x => x.QuoteHistoryId == result.QuoteHistoryId).ToListAsync(ct);
        var sentRequestIds = links.Where(link => link.Kind == "material" && link.IsCurrent && link.SentAt.HasValue)
            .Select(link => link.RequestId).Distinct().ToArray();
        var messages = (await FollowUpMessagesAsync(result.QuoteHistoryId, sentRequestIds, ct)).ToLookup(message => message.RequestId);
        var now = clock.GetUtcNow();
        return result with { QuantityVersion = state?.Version ?? 0, Materials = result.Materials.Select(material =>
        {
            var link = links.SingleOrDefault(x => x.Kind == "material" && x.IsCurrent && x.ItemId == material.ItemId && x.Fingerprint == Fingerprint(material)
                && ((!x.AutoMatch && x.Token is null) || x.QuantitiesFingerprint == MaterialDraftTracking.QuantitiesFingerprint(state)));
            var request = requests.SingleOrDefault(x => x.Id == link?.RequestId && MatchesMaterialRequest(material, x));
            return material with { RequestId = request?.Id, RequestStatus = request is null ? null : VendorQuoteStatuses.Normalize(request.Status),
                SentAt = request is null ? null : link?.SentAt,
                FollowUp = request is null || link is null ? null : MaterialFollowUpTracking.Project(link, messages[request.Id], access, now) };
        }).ToList() };
    }

    internal static string Fingerprint(MaterialRequirementDto material) => VendorQuoteService.Hash(JsonSerializer.Serialize(new
    {
        material.ItemId, material.PartNumber, material.Description, material.UnitOfMeasure,
        material.RequiredMinimum, material.RequiredMaximum, material.QuoteQuantities, material.VendorId,
        Emails = material.VendorEmails.Order(StringComparer.OrdinalIgnoreCase).Select(x => x.ToLowerInvariant()).ToArray()
    }));
    private Task<MaterialPurchasingState?> StateAsync(int id, CancellationToken ct) =>
        db.Set<MaterialPurchasingState>().SingleOrDefaultAsync(x => x.QuoteHistoryId == id, ct);
    private Task<MaterialPurchasingState?> StateSnapshotAsync(int id, CancellationToken ct) =>
        db.Set<MaterialPurchasingState>().AsNoTracking().SingleOrDefaultAsync(x => x.QuoteHistoryId == id, ct);
    private MaterialPurchasingState NewState(EstimatingQuoteHistoryRecord quote)
    { var state = new MaterialPurchasingState { QuoteHistory = quote, QuoteHistoryId = quote.Id }; db.Add(state); return state; }
    private void Touch(MaterialPurchasingState state, EstimatingAccessProfile access)
    { state.Version++; state.UpdatedAt = clock.GetUtcNow(); state.UpdatedBy = access.AccountName; }
    private static IReadOnlyList<MaterialQuantitySelectionDto> Selections(MaterialPurchasingState? state) =>
        MaterialQuantitySelections.Read(state?.QuantitiesJson);
    private static IReadOnlyList<MaterialDraftLink> Drafts(MaterialPurchasingState? state) => MaterialDraftTracking.Read(state);

    private static IReadOnlyList<MaterialQuantitySelectionDto> Validate(IReadOnlyList<MaterialQuantitySelectionDto>? selections)
    {
        if (selections is null || selections.Count > 200
            || selections.Any(x => x is null || string.IsNullOrWhiteSpace(x.ItemId) || x.ItemId.Length > 100
                || x.ItemId.Any(char.IsControl) || x.Minimum is <= 0 or > MaterialQuantitySelections.MaxQuantity
                || x.Maximum is { } maximum && (maximum < x.Minimum || maximum > MaterialQuantitySelections.MaxQuantity))
            || selections.Select(x => x.ItemId).Distinct(StringComparer.Ordinal).Count() != selections.Count)
            throw InvalidQuantities();

        var normalized = new List<MaterialQuantitySelectionDto>(selections.Count);
        foreach (var selection in selections)
        {
            if (selection.Tiers is null)
            {
                normalized.Add(selection);
                continue;
            }

            if (selection.Tiers.Count is < 1 or > FulcrumQuoteQuantityTiers.MaximumCount
                || selection.Tiers.Any(quantity => quantity is <= 0 or > MaterialQuantitySelections.MaxQuantity))
                throw InvalidQuantities();
            var tiers = selection.Tiers.Distinct().Order().ToArray();
            if (tiers[0] != selection.Minimum || tiers[^1] != (selection.Maximum ?? selection.Minimum))
                throw new VendorQuoteException(400, "The lowest and highest values must match the quoted quantity tiers.");
            normalized.Add(selection with { Tiers = tiers.Length > 2 ? tiers : null });
        }
        return normalized;
    }

    private static VendorQuoteException InvalidQuantities() =>
        new(400, "Enter up to 200 positive quoted quantity tiers per part. The maximum quantity is 1,000,000,000.");
}
