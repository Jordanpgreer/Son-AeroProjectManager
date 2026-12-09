using System.Text.Json;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed record PastEstimateListRow(string Id, int QuoteNumber, string? Customer, string? Estimator,
    string? SalesPerson, string? Outcome, string? RfqReference, DateTime? RfqDueDate, decimal? TotalValue,
    string? Currency, string[] PartNumbers);
internal sealed record PastEstimatePage(IReadOnlyList<PastEstimateListRow> Items, int TotalCount, int Page, int PageSize);
internal sealed record PastEstimateFilters(string[] Outcomes, string[] Customers, string[] Estimators, string[] SalesPeople);
internal sealed record PastEstimateVersionSummary(long Id, string Label, string? SourceRevision, bool IsCurrent,
    DateTime CapturedUtc, DateOnly? RevisionDate);
internal sealed record PastEstimateDetail(string Id, long VersionId, string VersionLabel, string? SourceRevision,
    bool IsCurrent, DateTime CapturedUtc, IReadOnlyList<PastEstimateVersionSummary> Versions, PastEstimateDocument Document,
    DateOnly? RevisionDate);

internal static class PastEstimateQueries
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static PastEstimateDocument ReadDocument(PastEstimateVersion version) =>
        JsonSerializer.Deserialize<PastEstimateDocument>(version.DocumentJson, Json)
        ?? throw new InvalidDataException($"Archive version {version.Id} has no quote document.");

    internal static async Task<PastEstimatePage> ListAsync(EstimatingAccessDbContext db, string? search,
        string? outcome, string? customer, string? estimator, string? salesPerson, DateTime? dueFrom,
        DateTime? dueTo, int page, int pageSize, CancellationToken ct)
    {
        var query = db.PastEstimateVersions.AsNoTracking().Where(row => row.IsCurrent);
        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim().ToUpperInvariant();
            query = query.Where(row => row.SearchText.Contains(term));
        }
        if (!string.IsNullOrWhiteSpace(outcome)) query = query.Where(row => row.Outcome == outcome);
        if (!string.IsNullOrWhiteSpace(customer)) query = query.Where(row => row.Customer == customer);
        if (!string.IsNullOrWhiteSpace(estimator)) query = query.Where(row => row.Estimator == estimator);
        if (!string.IsNullOrWhiteSpace(salesPerson)) query = query.Where(row => row.SalesPerson == salesPerson);
        if (dueFrom.HasValue) query = query.Where(row => row.DueDate >= dueFrom.Value.Date);
        if (dueTo.HasValue) query = query.Where(row => row.DueDate.HasValue && row.DueDate.Value.Date <= dueTo.Value.Date);

        var total = await query.CountAsync(ct);
        var offset = (long)(page - 1) * pageSize;
        if (offset >= total) return new([], total, page, pageSize);
        var versions = await query.OrderByDescending(row => row.QuoteNumber).ThenBy(row => row.Id)
            .Skip((int)offset).Take(pageSize).ToListAsync(ct);
        var items = versions.Select(row => new PastEstimateListRow(row.SourceId, row.QuoteNumber,
            row.Customer, row.Estimator, row.SalesPerson, row.Outcome, row.RfqReference, row.DueDate,
            row.Total, row.Currency, ReadDocument(row).Parts.Select(part => part.Number)
                .OfType<string>().Where(number => number.Length > 0).Distinct().ToArray())).ToArray();
        return new(items, total, page, pageSize);
    }

    internal static async Task<PastEstimateFilters> FiltersAsync(EstimatingAccessDbContext db, CancellationToken ct)
    {
        var query = db.PastEstimateVersions.AsNoTracking().Where(row => row.IsCurrent);
        static Task<string[]> Values(IQueryable<string?> values, CancellationToken token) =>
            values.Where(value => value != null && value != "").Select(value => value!)
                .Distinct().OrderBy(value => value).ToArrayAsync(token);
        return new(await Values(query.Select(row => row.Outcome), ct), await Values(query.Select(row => row.Customer), ct),
            await Values(query.Select(row => row.Estimator), ct), await Values(query.Select(row => row.SalesPerson), ct));
    }

    internal static async Task<PastEstimateDetail?> DetailAsync(EstimatingAccessDbContext db, string id,
        long? versionId, CancellationToken ct)
    {
        var query = db.PastEstimateVersions.AsNoTracking().Where(row => row.SourceId == id);
        var versions = await query.OrderByDescending(row => row.IsCurrent).ThenByDescending(row => row.CapturedUtc)
            .ThenByDescending(row => row.Id).Select(row =>
                new PastEstimateVersionSummary(row.Id, row.VersionLabel, row.SourceRevision, row.IsCurrent,
                    DateTime.SpecifyKind(row.CapturedUtc, DateTimeKind.Utc), row.RevisionDate)).ToListAsync(ct);
        versions = versions.OrderByDescending(row => row.IsCurrent)
            .ThenByDescending(row => row.RevisionDate ?? DateOnly.FromDateTime(row.CapturedUtc))
            .ThenByDescending(row => row.CapturedUtc).ThenByDescending(row => row.Id).ToList();
        var selected = versionId.HasValue ? versions.Find(row => row.Id == versionId) : versions.Find(row => row.IsCurrent);
        if (selected is null) return null;
        var version = await query.SingleAsync(row => row.Id == selected.Id, ct);
        return new(id, selected.Id, selected.Label, selected.SourceRevision, selected.IsCurrent, selected.CapturedUtc,
            versions, ReadDocument(version), selected.RevisionDate);
    }
}
