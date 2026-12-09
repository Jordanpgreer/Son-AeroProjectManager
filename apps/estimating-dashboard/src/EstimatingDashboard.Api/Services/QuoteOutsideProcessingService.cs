using System.Text.Json;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed class QuoteOutsideProcessingService(EstimatingAccessDbContext db, VendorQuoteService vendors,
    IFulcrumOutsideProcessingReader requirements, TimeProvider clock)
{
    public Task<OutsideProcessingRequirementsDto> ReadAsync(int id, EstimatingAccessProfile access, CancellationToken ct) =>
        InspectAndTrackAsync(id, access, discover: false, ct);

    public Task<OutsideProcessingRequirementsDto> DiscoverAsync(int id, EstimatingAccessProfile access, CancellationToken ct) =>
        InspectAndTrackAsync(id, access, discover: true, ct);

    public async Task<MaterialRfqDraftFile> DraftAsync(int id, string operationKey, EstimatingAccessProfile access, CancellationToken ct)
    {
        var quote = await vendors.QuoteAsync(id, access, true, ct);
        if (operationKey.Length != 64 || !operationKey.All(char.IsAsciiHexDigit))
            throw new VendorQuoteException(400, "Choose a valid outside processing operation.");
        var inspectedState = await SnapshotAsync(id, ct);
        var inspection = await InspectAsync(quote, inspectedState, ct);
        if (inspection.Warnings.FirstOrDefault() is { } warning)
            throw new VendorQuoteException(409, warning);
        var operation = inspection.Operations.SingleOrDefault(x => x.OperationKey == operationKey)
            ?? throw new VendorQuoteException(404, "The OP operation is no longer on the current Fulcrum quote.");
        if (operation.Status != "needs-rfq")
            throw new VendorQuoteException(409, operation.Issues.FirstOrDefault()
                ?? "Review this OP's routing, vendor, and quantities in Fulcrum before opening a draft.");
        using var tracking = await PurchasingTrackingLock.AcquireAsync(id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await StateAsync(id, ct);
        var quantityFingerprint = RequireCurrentQuantities(inspectedState, state);
        var fingerprint = Fingerprint(operation);
        var links = MaterialDraftTracking.Read(state).ToList();
        var previous = links.SingleOrDefault(x => x.Kind == "op" && x.ItemId == operationKey);
        var requests = await RequestsAsync(id, ct);
        var existing = FindRequest(operation, previous, requests);
        var sameGeneration = IsCurrent(previous, existing, fingerprint, quantityFingerprint);
        var token = sameGeneration && MaterialDraftTracking.ValidToken(previous!.Token) ? previous.Token! : Guid.NewGuid().ToString("N");
        var draft = OutsideProcessingRfqDraft.Create(inspection.QuoteNumber, operation, token);
        if (!sameGeneration || previous!.Token != token)
        {
            var requestId = await EnsureRequestAsync(id, operation, existing,
                resetStatus: !sameGeneration && previous?.RequestId == existing?.Id, access, ct);
            var link = sameGeneration ? previous! : NewLink(operation, requestId, fingerprint, quantityFingerprint,
                autoMatch: previous?.AutoMatch == true);
            ReplaceLink(links, link with { Token = token, PreparedAt = clock.GetUtcNow(),
                Subject = $"Quote {inspection.QuoteNumber} - {operation.PartNumber}", TemplateText = draft.PlainText });
            await SaveLinksAsync(quote, state, links, access, ct);
        }
        await transaction.CommitAsync(ct);
        return draft;
    }

    private async Task<OutsideProcessingRequirementsDto> InspectAsync(EstimatingQuoteHistoryRecord quote,
        MaterialPurchasingState? state, CancellationToken ct)
    {
        var quantities = MaterialQuantitySelections.ToOverrides(MaterialQuantitySelections.Read(state?.QuantitiesJson));
        return await requirements.InspectAsync(quote.Id, quote.QuoteNumber, quote.SourceId, quantities, ct);
    }

    private async Task<OutsideProcessingRequirementsDto> InspectAndTrackAsync(int id, EstimatingAccessProfile access,
        bool discover, CancellationToken ct)
    {
        var quote = await vendors.QuoteAsync(id, access, discover, ct);
        var inspectedState = await SnapshotAsync(id, ct);
        var result = await InspectAsync(quote, inspectedState, ct);
        var snapshotLinks = MaterialDraftTracking.Read(inspectedState);
        var canDiscover = discover && result.Warnings.Count == 0
            && result.PlanningSource is PurchasingPlanningSources.Fulcrum or PurchasingPlanningSources.Mixed;
        var quantityWarnings = result.QuantityWarnings ?? [];
        var required = canDiscover
            ? result.Operations.Where(op => IsTrackable(op, quantityWarnings)).ToArray()
            : [];
        var fingerprints = result.Operations.ToDictionary(op => op.OperationKey, Fingerprint, StringComparer.Ordinal);
        var complete = result.PlanningSource == PurchasingPlanningSources.Fulcrum;
        var canEdit = !access.IsPreview && VendorQuoteService.Has(access, EstimatingPermissions.ManageQuotes);
        if (required.Length == 0 && (!canEdit || !complete || !snapshotLinks.Any(link => Stale(link, fingerprints))))
            return await WithRequestsAsync(result with { PurchasingVersion = inspectedState?.Version ?? 0 },
                snapshotLinks, fingerprints, MaterialDraftTracking.QuantitiesFingerprint(inspectedState), ct);

        using var tracking = await PurchasingTrackingLock.AcquireAsync(id, ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var state = await StateAsync(id, ct);
        var quantityFingerprint = RequireCurrentQuantities(inspectedState, state);
        var savedLinks = MaterialDraftTracking.Read(state);
        var links = savedLinks.Select(link => complete && Stale(link, fingerprints)
            ? link with { IsCurrent = false } : link).ToList();
        var requests = await RequestsAsync(id, ct);
        foreach (var operation in required)
        {
            var fingerprint = fingerprints[operation.OperationKey];
            var previous = links.SingleOrDefault(link => link.Kind == "op" && link.ItemId == operation.OperationKey);
            var existing = FindRequest(operation, previous, requests);
            if (IsCurrent(previous, existing, fingerprint, quantityFingerprint))
            {
                if (!previous!.AutoMatch) ReplaceLink(links, previous with { AutoMatch = true });
                continue;
            }
            var requestId = await EnsureRequestAsync(id, operation, existing,
                resetStatus: previous?.RequestId == existing?.Id, access, ct);
            ReplaceLink(links, NewLink(operation, requestId, fingerprint, quantityFingerprint, autoMatch: true));
        }
        if (!links.SequenceEqual(savedLinks))
        {
            state = await SaveLinksAsync(quote, state, links, access, ct);
            if (required.Length > 0)
                await vendors.ReconcileDiscoveredRfqMailAsync(id, "op", access, ct);
        }
        var projection = await WithRequestsAsync(result, links, fingerprints, quantityFingerprint, ct);
        await transaction.CommitAsync(ct);
        return projection with { PurchasingVersion = state?.Version ?? 0 };
    }

    private async Task<OutsideProcessingRequirementsDto> WithRequestsAsync(OutsideProcessingRequirementsDto result,
        IReadOnlyList<MaterialDraftLink> links, IReadOnlyDictionary<string, string> fingerprints, string quantityFingerprint, CancellationToken ct)
    {
        var requests = await RequestsAsync(result.QuoteHistoryId, ct);
        return result with { Operations = result.Operations.Select(op =>
        {
            var link = links.SingleOrDefault(x => x.Kind == "op" && x.IsCurrent && x.ItemId == op.OperationKey
                && x.Fingerprint == fingerprints[op.OperationKey] && x.QuantitiesFingerprint == quantityFingerprint);
            var request = requests.SingleOrDefault(x => x.Id == link?.RequestId && MatchesRequest(op, x));
            return op with { RequestId = request?.Id, RequestStatus = request is null ? null : VendorQuoteStatuses.Normalize(request.Status),
                SentAt = request is null ? null : link?.SentAt };
        }).ToArray() };
    }

    private async Task<int> EnsureRequestAsync(int id, OutsideProcessingOperationDto operation, VendorQuoteRequest? request,
        bool resetStatus, EstimatingAccessProfile access, CancellationToken ct)
    {
        if (request is null)
            return (await vendors.CreateAsync(new(id, operation.VendorName ?? "", operation.VendorEmails[0],
                RequestTitle(operation), PartNumber: operation.PartNumber), access, ct)).Request.Id;
        if (resetStatus && VendorQuoteStatuses.Normalize(request.Status) != VendorQuoteStatuses.Untouched)
            await vendors.UpdateAsync(request.Id, new(request.Version, request.VendorName, request.Title,
                VendorQuoteStatuses.Untouched, request.FollowUpDate,
                "Fulcrum routing or quantities changed. Confirm a new OP request before marking Waiting on vendor."), access, ct);
        return request.Id;
    }

    private static VendorQuoteRequest? FindRequest(OutsideProcessingOperationDto operation, MaterialDraftLink? previous,
        IReadOnlyList<VendorQuoteRequest> requests) =>
        requests.FirstOrDefault(request => request.Id == previous?.RequestId && MatchesRequest(operation, request))
        ?? requests.FirstOrDefault(request => MatchesRequest(operation, request)
            && string.Equals(request.Title, RequestTitle(operation), StringComparison.OrdinalIgnoreCase));

    private static bool MatchesRequest(OutsideProcessingOperationDto operation, VendorQuoteRequest request) =>
        string.Equals(request.PartNumber, operation.PartNumber, StringComparison.OrdinalIgnoreCase)
        && operation.VendorEmails.Contains(request.VendorEmail, StringComparer.OrdinalIgnoreCase);

    private static bool IsTrackable(OutsideProcessingOperationDto operation, IReadOnlyList<string> quantityWarnings) =>
        (operation.Status == "needs-rfq" || operation.Status == "review-required" && operation.Issues.Count > 0
            && operation.Issues.All(quantityWarnings.Contains)) && operation.OperationKey.Length == 64
        && operation.OperationKey.All(char.IsAsciiHexDigit) && operation.OperationId.Length is > 0 and <= 200
        && operation.PartNumber.Length is > 0 and <= 160 && !operation.PartNumber.Any(char.IsControl)
        && operation.VendorName is { Length: > 0 and <= 200 } vendor && !string.IsNullOrWhiteSpace(vendor)
        && !vendor.Any(char.IsControl) && operation.VendorEmails.Count > 0;

    private static bool IsCurrent(MaterialDraftLink? link, VendorQuoteRequest? request, string fingerprint, string quantities) =>
        link is { IsCurrent: true } && link.RequestId == request?.Id
        && link.Fingerprint == fingerprint && link.QuantitiesFingerprint == quantities;

    private static bool Stale(MaterialDraftLink link, IReadOnlyDictionary<string, string> fingerprints) =>
        link.Kind == "op" && link.IsCurrent && fingerprints.GetValueOrDefault(link.ItemId) != link.Fingerprint;

    private static MaterialDraftLink NewLink(OutsideProcessingOperationDto operation, int requestId, string fingerprint,
        string quantities, bool autoMatch) => new(operation.OperationKey, requestId, fingerprint,
        PartNumber: operation.PartNumber, RecipientEmails: operation.VendorEmails.Select(email => email.ToLowerInvariant()).Distinct().ToArray(),
        QuantitiesFingerprint: quantities, Kind: "op", AutoMatch: autoMatch);

    private static void ReplaceLink(List<MaterialDraftLink> links, MaterialDraftLink link)
    {
        links.RemoveAll(previous => previous.Kind == "op" && previous.ItemId == link.ItemId);
        links.Add(link);
    }

    private async Task<MaterialPurchasingState> SaveLinksAsync(EstimatingQuoteHistoryRecord quote, MaterialPurchasingState? state,
        IReadOnlyList<MaterialDraftLink> links, EstimatingAccessProfile access, CancellationToken ct)
    {
        state ??= new MaterialPurchasingState { QuoteHistory = quote, QuoteHistoryId = quote.Id };
        if (db.Entry(state).State == EntityState.Detached) db.Add(state);
        state.DraftsJson = JsonSerializer.Serialize(links);
        state.Version++;
        state.UpdatedAt = clock.GetUtcNow();
        state.UpdatedBy = access.AccountName;
        await vendors.SaveAsync(ct);
        return state;
    }

    private static string RequireCurrentQuantities(MaterialPurchasingState? inspected, MaterialPurchasingState? current)
    {
        var fingerprint = MaterialDraftTracking.QuantitiesFingerprint(current);
        if (MaterialDraftTracking.QuantitiesFingerprint(inspected) != fingerprint)
            throw new VendorQuoteException(409, "The quoted quantities changed while reviewing outside processing. Refresh and retry.");
        return fingerprint;
    }

    internal static string Fingerprint(OutsideProcessingOperationDto op) => VendorQuoteService.Hash(JsonSerializer.Serialize(new
    {
        op.OperationKey, op.ItemId, op.OperationId, op.PartNumber, op.Name, op.Instructions,
        op.RequiredMinimum, op.RequiredMaximum, op.QuoteQuantities, op.VendorId,
        Emails = op.VendorEmails.Order(StringComparer.OrdinalIgnoreCase).Select(x => x.ToLowerInvariant()).ToArray()
    }));
    private static string RequestTitle(OutsideProcessingOperationDto op)
    {
        var suffix = $" [{op.OperationId}]";
        const string prefix = "Outside processing: ";
        var limit = Math.Max(0, 240 - prefix.Length - suffix.Length);
        return prefix + op.Name[..Math.Min(limit, op.Name.Length)] + suffix;
    }
    private Task<MaterialPurchasingState?> StateAsync(int id, CancellationToken ct) =>
        db.Set<MaterialPurchasingState>().SingleOrDefaultAsync(x => x.QuoteHistoryId == id, ct);
    private Task<MaterialPurchasingState?> SnapshotAsync(int id, CancellationToken ct) =>
        db.Set<MaterialPurchasingState>().AsNoTracking().SingleOrDefaultAsync(x => x.QuoteHistoryId == id, ct);
    private Task<List<VendorQuoteRequest>> RequestsAsync(int id, CancellationToken ct) =>
        db.Set<VendorQuoteRequest>().AsNoTracking().Where(x => x.QuoteHistoryId == id).ToListAsync(ct);
}
