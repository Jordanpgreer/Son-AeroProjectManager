using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Services;

internal sealed record PastRevisionBatch(int SchemaVersion, IReadOnlyList<PastRevisionEntry> Revisions,
    string? Instructions = null);
internal sealed record PastRevisionEntry(string? SourceId, string RevisionLabel, DateOnly RevisionDate, PastEstimateDocument Document);
internal sealed record PastRevisionImportResult(int Imported, int Unchanged);
internal sealed class RevisionImportException(string message, int status = 400) : Exception(message)
{
    public int Status { get; } = status;
}

internal static class PastEstimateRevisionImport
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        MaxDepth = 20
    };

    internal static async Task<PastRevisionImportResult> ImportAsync(EstimatingAccessDbContext db,
        PastRevisionBatch? batch, DateTime capturedUtc, CancellationToken ct)
    {
        if (batch?.SchemaVersion != 1 || batch.Revisions is not { Count: > 0 and <= 500 })
            throw new RevisionImportException("Supply schemaVersion 1 and between 1 and 500 revisions per file.");
        var prepared = batch.Revisions.Select((entry, index) => Prepare(entry, index + 1, capturedUtc)).ToList();
        var requestedNumbers = prepared.Select(v => v.QuoteNumber).Distinct().ToArray();
        var keys = prepared.Select(v => v.SourceStamp).Distinct().ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var sources = await db.PastEstimateVersions.AsNoTracking().Where(v => v.IsCurrent && requestedNumbers.Contains(v.QuoteNumber))
            .Select(v => new { v.SourceId, v.QuoteNumber }).ToListAsync(ct);
        var byNumber = sources.ToLookup(v => v.QuoteNumber, v => v.SourceId);
        foreach (var version in prepared)
        {
            var matches = byNumber[version.QuoteNumber].ToArray();
            if (matches.Length == 0)
                throw new RevisionImportException($"Quote {version.QuoteNumber} has no current archive record.");
            if (version.SourceId.Length == 0)
            {
                if (matches.Length > 1)
                    throw new RevisionImportException($"Quote {version.QuoteNumber} matches multiple archived quotes. Supply its exact sourceId.");
                version.SourceId = matches[0];
            }
            else if (!matches.Contains(version.SourceId, StringComparer.Ordinal))
                throw new RevisionImportException($"Quote {version.QuoteNumber} and its sourceId must match an existing archived quote.");
        }
        var sourceIds = prepared.Select(v => v.SourceId).Distinct().ToArray();
        var existing = await db.PastEstimateVersions.AsNoTracking()
            .Where(v => v.RevisionDate != null && sourceIds.Contains(v.SourceId) && keys.Contains(v.SourceStamp))
            .ToDictionaryAsync(v => (v.SourceId, v.SourceStamp), ct);
        var additions = new List<PastEstimateVersion>();
        foreach (var version in prepared)
        {
            if (existing.TryGetValue((version.SourceId, version.SourceStamp), out var prior))
            {
                if (prior.RevisionDate != version.RevisionDate || prior.DocumentJson != version.DocumentJson)
                    throw new RevisionImportException($"Quote {version.QuoteNumber} already has different data for revision '{version.VersionLabel}'.", 409);
                continue;
            }
            existing.Add((version.SourceId, version.SourceStamp), version);
            additions.Add(version);
        }
        db.PastEstimateVersions.AddRange(additions);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return new(additions.Count, prepared.Count - additions.Count);
    }

    private static PastEstimateVersion Prepare(PastRevisionEntry? entry, int number, DateTime capturedUtc)
    {
        RevisionImportException Invalid(string reason) => new($"Revision entry {number}: {reason}.");
        if (entry?.Document is not { } doc || entry.RevisionDate == default)
            throw Invalid("a document and original revisionDate are required");
        var source = entry.SourceId?.Trim();
        var label = entry.RevisionLabel?.Trim();
        if (source is not null && (source.Length is 0 or > 100 || source.Any(char.IsControl)))
            throw Invalid("provide a valid Fulcrum sourceId (up to 100 characters), or omit it to match by quote number");
        if (string.IsNullOrEmpty(label) || label.Length > 100 || label.Any(char.IsControl))
            throw Invalid("provide the original revisionLabel (up to 100 characters)");
        if (doc.QuoteNumber <= 0 || string.IsNullOrWhiteSpace(doc.Customer) || doc.Parts is null || doc.Fees is null)
            throw Invalid("quoteNumber, customer, parts and fees are required; use empty arrays for absent lines");
        if (doc.Revision is not null && !string.Equals(doc.Revision.Trim(), label, StringComparison.OrdinalIgnoreCase))
            throw Invalid("document.revision must agree with revisionLabel");
        if (doc.Parts.Count + doc.Fees.Count == 0 && doc.Total is null && string.IsNullOrWhiteSpace(doc.CustomerNotes))
            throw Invalid("the document contains no quote lines, total or customer note");
        if (doc.Total is { } total && (total is >= 100000000000000000000m or <= -100000000000000000000m
            || decimal.Round(total, 8) != total))
            throw Invalid("total exceeds the supported monetary precision");
        if (doc.Currency is { Length: > 32 } || doc.TotalCurrency is { Length: > 32 })
            throw Invalid("the currency code exceeds 32 characters");
        var partIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var part in doc.Parts)
        {
            if (part is null || string.IsNullOrWhiteSpace(part.Id) || !partIds.Add(part.Id)
                || string.IsNullOrWhiteSpace(part.Number) && string.IsNullOrWhiteSpace(part.Description))
                throw Invalid("each part requires a unique id and a number or description");
            if (part.BaseTier is { } baseTier && (baseTier.Quantity is null or <= 0 || baseTier.UnitPrice is null)
                || part.Tiers is null || part.Tiers.Any(t => t is null || t.Quantity is null or <= 0 || t.UnitPrice is null))
                throw Invalid("each part requires a tiers array with a quantity and unitPrice for each price break");
        }
        var fees = new HashSet<string>(StringComparer.Ordinal);
        foreach (var fee in doc.Fees)
            if (fee is null || string.IsNullOrWhiteSpace(fee.Id) || !fees.Add(fee.Id)
                || string.IsNullOrWhiteSpace(fee.Name) && string.IsNullOrWhiteSpace(fee.Description)
                || fee.PartLineId is not null && !partIds.Contains(fee.PartLineId))
                throw Invalid("each fee requires a unique id, a name or description and a valid partLineId if supplied");
        var imported = doc with { Revision = label };
        return new PastEstimateVersion
        {
            SourceId = source ?? string.Empty, SourceStamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(label.ToUpperInvariant()))),
            IsCurrent = false, QuoteNumber = doc.QuoteNumber, VersionLabel = label, SourceRevision = label,
            RevisionDate = entry.RevisionDate, CapturedUtc = capturedUtc, SearchText = string.Empty,
            Customer = doc.Customer, SalesPerson = doc.SalesPerson, Estimator = doc.Estimator, Outcome = doc.Outcome,
            RfqReference = doc.RfqReference, ReceivedDate = doc.ReceivedDate, AssignedDate = doc.AssignedDate,
            CompletedDate = doc.CompletedDate, DueDate = doc.DueDate, Total = doc.Total, Currency = doc.TotalCurrency,
            DocumentJson = JsonSerializer.Serialize(imported, Json)
        };
    }
}
