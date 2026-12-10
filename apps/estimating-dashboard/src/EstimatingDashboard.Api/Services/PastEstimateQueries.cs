using System.Text.Json;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed record PastEstimateListRow(string Id, int QuoteNumber, string? Customer, string? Estimator,
    string? SalesPerson, string? Outcome, string? RfqReference, DateTime? RfqDueDate, decimal? TotalValue,
    string? Currency, string[] PartNumbers, string? Contact, string? ContactEmail, string? Priority,
    PastEstimatePartSearchMatch[] PartSearchMatches);
internal sealed record PastEstimatePartSearchMatch(string? PartNumber, string? Revision, string? Description);
internal sealed record PastEstimatePage(IReadOnlyList<PastEstimateListRow> Items, int TotalCount, int Page, int PageSize);
internal sealed record PastEstimateCurrencyTotal(string? Currency, decimal Total);
internal sealed record PastEstimateStatusTotal(string Outcome, int Count, PastEstimateCurrencyTotal[] Totals);
internal sealed record PastEstimateStatusSummary(PastEstimateStatusTotal[] Statuses);
internal sealed record PastEstimateFilters(string[] Outcomes, string[] Customers, string[] Estimators, string[] SalesPeople);
internal sealed record PastEstimateVersionSummary(long Id, string Label, string? SourceRevision, bool IsCurrent,
    DateTime CapturedUtc, DateOnly? RevisionDate, bool IsFinal);
internal sealed record PastEstimateDetail(string Id, long VersionId, string VersionLabel, string? SourceRevision,
    bool IsCurrent, DateTime CapturedUtc, IReadOnlyList<PastEstimateVersionSummary> Versions, PastEstimateDocument Document,
    DateOnly? RevisionDate);

internal static class PastEstimateQueries
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly string[] EligibleOutcomes = ["SENT", "WON", "LOST"];

    internal static IQueryable<PastEstimateVersion> EligibleCurrent(EstimatingAccessDbContext db) =>
        db.PastEstimateVersions.AsNoTracking().Where(row => row.IsCurrent && row.Outcome != null &&
            EligibleOutcomes.Contains(row.Outcome.Trim().ToUpper()));

    internal static IQueryable<PastEstimateVersion> EligibleVersions(EstimatingAccessDbContext db)
    {
        var eligibleIds = EligibleCurrent(db).Select(row => row.SourceId);
        return db.PastEstimateVersions.AsNoTracking().Where(row => eligibleIds.Contains(row.SourceId));
    }

    internal static PastEstimateDocument ReadDocument(PastEstimateVersion version) =>
        ReadDocument(version.DocumentJson, version.Id, version.RevisionDate);

    private static PastEstimateDocument ReadDocument(string json, long id, DateOnly? importedRevisionDate)
    {
        var document = JsonSerializer.Deserialize<PastEstimateDocument>(json, Json)
            ?? throw new InvalidDataException($"Archive version {id} has no quote document.");
        // Structured revision imports already contain explicit quantity breaks. Fulcrum API captures
        // retain its raw priceBreaks array, lowest quantity first, where element zero is the base price.
        if (importedRevisionDate.HasValue) return document;
        return document with
        {
            Parts = document.Parts.Select(part => part.Tiers.Count == 0 ? part :
                part with { BaseTier = part.Tiers[0], Tiers = part.Tiers.Skip(1).ToArray() }).ToArray()
        };
    }

    internal static async Task<PastEstimatePage> ListAsync(EstimatingAccessDbContext db, string? search,
        string? outcome, string? customer, string? estimator, string? salesPerson, DateTime? dueFrom,
        DateTime? dueTo, int page, int pageSize, CancellationToken ct)
    {
        var query = CurrentQuotes(db, search, customer, estimator, salesPerson, dueFrom, dueTo);
        if (!string.IsNullOrWhiteSpace(outcome))
        {
            var requested = OutcomeLabel(outcome).ToUpperInvariant();
            query = query.Where(row => row.Outcome != null && row.Outcome.Trim().ToUpper() == requested);
        }
        var total = await query.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new([], total, page, pageSize);
        var versions = await query.OrderByDescending(row => row.QuoteNumber).ThenBy(row => row.Id)
            .Skip((int)offset).Take(pageSize).ToListAsync(ct);
        var term = search?.Trim();
        var items = versions.Select(row =>
        {
            var doc = ReadDocument(row);
            var partNumbers = doc.Parts.Select(part => part.Number).OfType<string>()
                .Where(number => number.Length > 0).Distinct().ToArray();
            return new PastEstimateListRow(row.SourceId, row.QuoteNumber, row.Customer, row.Estimator,
                row.SalesPerson, OutcomeLabel(row.Outcome), row.RfqReference, row.DueDate, row.Total, row.Currency,
                partNumbers, doc.Contact, doc.Presentation?.CustomerEmail, doc.Priority, MatchingParts(doc.Parts, term));
        }).ToArray();
        return new(items, total, page, pageSize);
    }

    private static PastEstimatePartSearchMatch[] MatchingParts(IReadOnlyList<PastEstimatePart> parts, string? term)
    {
        if (string.IsNullOrEmpty(term)) return [];
        string? Matched(string? field) => field?.Contains(term, StringComparison.OrdinalIgnoreCase) == true ? field : null;
        return parts.Select(part => new PastEstimatePartSearchMatch(part.Number, Matched(part.Revision), Matched(part.Description)))
            .Where(match => match.Revision is not null || match.Description is not null).Distinct().ToArray();
    }

    private static IQueryable<PastEstimateVersion> CurrentQuotes(EstimatingAccessDbContext db, string? search,
        string? customer, string? estimator, string? salesPerson, DateTime? dueFrom, DateTime? dueTo)
    {
        var query = EligibleCurrent(db);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(row => row.SearchText.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(customer)) query = query.Where(row => row.Customer == customer);
        if (!string.IsNullOrWhiteSpace(estimator)) query = query.Where(row => row.Estimator == estimator);
        if (!string.IsNullOrWhiteSpace(salesPerson)) query = query.Where(row => row.SalesPerson == salesPerson);
        if (dueFrom.HasValue) query = query.Where(row => row.DueDate >= dueFrom.Value.Date);
        if (dueTo.HasValue) query = query.Where(row => row.DueDate.HasValue && row.DueDate.Value.Date <= dueTo.Value.Date);

        return query;
    }

    private static string OutcomeLabel(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "Unspecified" : FulcrumQuoteStatuses.Normalize(value);

    internal static async Task<PastEstimateStatusSummary> SummaryAsync(EstimatingAccessDbContext db, string? search,
        string? customer, string? estimator, string? salesPerson, DateTime? dueFrom, DateTime? dueTo, CancellationToken ct)
    {
        // SQLite cannot sum decimal columns exactly in SQL. Read only the three scalar fields used here.
        var quotes = await CurrentQuotes(db, search, customer, estimator, salesPerson, dueFrom, dueTo)
            .Select(row => new { row.Outcome, row.Currency, row.Total }).ToListAsync(ct);
        var statuses = quotes.GroupBy(row => OutcomeLabel(row.Outcome), StringComparer.OrdinalIgnoreCase)
            .OrderBy(group => group.Key, StringComparer.OrdinalIgnoreCase)
            .Select(group => new PastEstimateStatusTotal(group.Key, group.Count(),
                group.Where(row => row.Total.HasValue)
                    .GroupBy(row => string.IsNullOrWhiteSpace(row.Currency) ? null : row.Currency.Trim().ToUpperInvariant())
                    .OrderBy(currency => currency.Key, StringComparer.Ordinal)
                    .Select(currency => new PastEstimateCurrencyTotal(currency.Key, currency.Sum(row => row.Total!.Value)))
                    .ToArray())).ToArray();
        return new(statuses);
    }

    internal static async Task<PastEstimateFilters> FiltersAsync(EstimatingAccessDbContext db, CancellationToken ct)
    {
        var query = EligibleCurrent(db);
        static Task<string[]> Values(IQueryable<string?> values, CancellationToken token) =>
            values.Where(value => value != null && value != "").Select(value => value!)
                .Distinct().OrderBy(value => value).ToArrayAsync(token);
        var stored = await query.Select(row => row.Outcome).Distinct().ToArrayAsync(ct);
        var outcomes = stored.Select(OutcomeLabel).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase).ToArray();
        return new(outcomes, await Values(query.Select(row => row.Customer), ct),
            await Values(query.Select(row => row.Estimator), ct), await Values(query.Select(row => row.SalesPerson), ct));
    }

    internal static async Task<PastEstimateDetail?> DetailAsync(EstimatingAccessDbContext db, string id,
        long? versionId, CancellationToken ct)
    {
        var query = EligibleVersions(db).Where(row => row.SourceId == id);
        var versions = new List<PastEstimateVersionSummary>();
        PastEstimateDocument? selectedDocument = null;
        PastEstimateVersionSummary? selected = null;
        var records = query.Select(row => new { row.Id, row.VersionLabel, row.SourceRevision, row.IsCurrent,
            row.CapturedUtc, row.RevisionDate, row.Outcome, row.DocumentJson });
        await foreach (var row in records.AsAsyncEnumerable().WithCancellation(ct))
        {
            // Older captures store source dates and quote revision names in the document only.
            var metadata = JsonSerializer.Deserialize<RevisionMetadata>(row.DocumentJson, Json)
                ?? throw new InvalidDataException($"Archive version {row.Id} has no quote document.");
            var revision = string.IsNullOrWhiteSpace(row.SourceRevision) ? metadata.Revision?.Trim() : row.SourceRevision.Trim();
            var date = row.RevisionDate ?? (metadata.QuotedDate is { } quoted ? DateOnly.FromDateTime(quoted) : (DateOnly?)null);
            var final = row.IsCurrent && (metadata.ClosedDate.HasValue || FulcrumQuoteStatuses.IsTerminal(row.Outcome ?? metadata.Outcome));
            var summary = new PastEstimateVersionSummary(row.Id, row.VersionLabel, revision, row.IsCurrent,
                DateTime.SpecifyKind(row.CapturedUtc, DateTimeKind.Utc), date, final);
            versions.Add(summary);
            if (versionId.HasValue ? row.Id == versionId.Value : row.IsCurrent)
            {
                selected = summary;
                selectedDocument = ReadDocument(row.DocumentJson, row.Id, row.RevisionDate);
            }
        }
        if (selected is null || selectedDocument is null) return null;
        versions = versions.OrderByDescending(row => row.IsCurrent).ThenByDescending(row => row.RevisionDate)
            .ThenByDescending(row => row.CapturedUtc).ThenByDescending(row => row.Id).ToList();
        return new(id, selected.Id, selected.Label, selected.SourceRevision, selected.IsCurrent, selected.CapturedUtc,
            versions, selectedDocument, selected.RevisionDate);
    }

    private sealed record RevisionMetadata(string? Revision, DateTime? QuotedDate, DateTime? ClosedDate, string? Outcome);
}
