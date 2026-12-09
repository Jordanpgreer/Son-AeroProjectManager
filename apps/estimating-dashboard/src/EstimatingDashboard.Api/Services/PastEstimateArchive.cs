using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;
using static EstimatingDashboard.Api.Services.PastEstimateMapping;

namespace EstimatingDashboard.Api.Services;

internal sealed class PastEstimateArchive(EstimatingAccessDbContext db, FulcrumQuoteGenerationClient client,
    TimeProvider clock, ILogger<PastEstimateArchive> logger)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RefreshAsync(IReadOnlyList<FulcrumQuoteSnapshot> snapshots,
        IReadOnlyList<EstimatingHistoryImportRow> rows, CancellationToken ct, Func<bool, Task>? processed = null)
    {
        if (snapshots.Count == 0) return;
        var current = await db.PastEstimateVersions.AsNoTracking().Where(v => v.IsCurrent)
            .Select(v => new { v.SourceId, v.SourceStamp }).ToDictionaryAsync(v => v.SourceId, v => v.SourceStamp, ct);
        var mapped = rows.ToDictionary(r => r.SourceId, StringComparer.Ordinal);
        await client.InitializeAsync(ct, fresh: true);
        var failures = 0;
        // Rotate the starting quote between runs so a quote-specific upstream failure that
        // triggers tenant cooldown cannot indefinitely strand quotes after it.
        var ordered = snapshots.OrderByDescending(s => s.Quote.Number).ToArray();
        var start = (int)((clock.GetUtcNow().ToUnixTimeSeconds() / 60) % ordered.Length);
        var rotation = ordered.Skip(start).Concat(ordered.Take(start));
        foreach (var snapshot in rotation.OrderBy(s => current.ContainsKey(s.Quote.Id)))
        {
            ct.ThrowIfCancellationRequested();
            var succeeded = true;
            try { await CaptureAsync(snapshot); }
            catch (OperationCanceledException) { throw; }
            catch (Exception error) when (error is InvalidDataException or JsonException
                || error is FulcrumReadFailureException { StatusCode: System.Net.HttpStatusCode.NotFound })
            {
                failures++;
                succeeded = false;
                logger.LogWarning("Could not capture Past Estimate {QuoteNumber}; its stored versions were retained.", snapshot.Quote.Number);
            }
            catch
            {
                if (processed is not null) await processed(false);
                throw;
            }
            if (processed is not null) await processed(succeeded);
        }
        if (failures > 0)
            throw new InvalidDataException($"Past Estimates could not capture {failures} quotes. Successful captures were saved. The remaining quotes will be retried on the next sync.");

        async Task CaptureAsync(FulcrumQuoteSnapshot snapshot)
        {
            if (!mapped.TryGetValue(snapshot.Quote.Id, out var row))
                throw new InvalidDataException("A quote had no archive mapping.");
            var header = Header(snapshot, row);
            if (current.ContainsKey(row.SourceId) && (snapshot.Report is null
                    || snapshot.DateDefinitions is { Status: not "Succeeded" }))
            {
                // Missing optional reporting data or field definitions cannot clear previously
                // verified values. Still capture independently readable changes to prices or fees.
                var priorJson = await db.PastEstimateVersions.AsNoTracking()
                    .Where(v => v.IsCurrent && v.SourceId == row.SourceId)
                    .Select(v => v.DocumentJson).SingleAsync(ct);
                var prior = JsonSerializer.Deserialize<PastEstimateDocument>(priorJson, Json)!;
                if (snapshot.Report is null)
                    header = header with { ExpirationDate = prior.ExpirationDate, ClosedDate = prior.ClosedDate,
                        QuotedDate = header.QuotedDate ?? prior.QuotedDate, Priority = prior.Priority,
                        CreatedUtc = header.CreatedUtc ?? prior.CreatedUtc };
                if (snapshot.DateDefinitions is { Status: not "Succeeded" } &&
                    !FulcrumQuoteDateFields.Find(snapshot.Quote, null, "RFQ Receive Date (From Customer)").Found)
                    header = header with { ReceivedDate = prior.ReceivedDate };
            }
            // A line-only edit can leave the header unchanged. Reconcile weekly, staggered by quote,
            // and daily on tenants where the source does not supply a modification timestamp.
            var marker = snapshot.Quote.ModifiedUtc?.ToString("O") ?? clock.GetUtcNow().ToString("yyyy-MM-dd");
            var reconciliationWeek = (DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).DayNumber + row.QuoteNumber % 7) / 7;
            var stamp = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                reconciliationWeek + "|" + marker + JsonSerializer.Serialize(header, Json))));
            if (current.GetValueOrDefault(row.SourceId) == stamp) return;
            var document = await ReadLinesAsync(row.SourceId, header, ct);
            await StoreAsync(row.SourceId, stamp, document, ct);
        }
    }

    private async Task<PastEstimateDocument> ReadLinesAsync(string sourceId, PastEstimateDocument header, CancellationToken ct)
    {
        var prefix = $"api/quotes/{FulcrumQuoteGenerationClient.Identifier(sourceId)}";
        var lines = await client.ListAsync(prefix + "/part-line-items/list", false, ct);
        var fees = await client.ListAsync(prefix + "/fee-line-items/list", false, ct);
        var parts = new List<PastEstimatePart>();
        var items = new Dictionary<string, JsonElement>();
        foreach (var line in lines.OrderBy(line => Number(line, "number")).ThenBy(RequiredId, StringComparer.Ordinal))
        {
            var id = Text(line, "itemId");
            JsonElement item = default;
            if (!string.IsNullOrEmpty(id) && !items.TryGetValue(id, out item))
            {
                try { item = await client.GetAsync($"api/items/{FulcrumQuoteGenerationClient.Identifier(id)}", ct); }
                catch (FulcrumReadFailureException e) when (e.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // Deleted catalog items can still have a genuine historical quote line.
                    logger.LogInformation("Past Estimate {QuoteNumber} references an unavailable item.", header.QuoteNumber);
                }
                items[id] = item;
            }
            parts.Add(Part(line, item));
        }
        return header with { Parts = parts, Fees = fees.OrderBy(line => Number(line, "number"))
            .ThenBy(RequiredId, StringComparer.Ordinal).Select(Fee).ToArray() };
    }

    internal async Task StoreAsync(string sourceId, string stamp, PastEstimateDocument doc, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(doc, Json);
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        var prior = await db.PastEstimateVersions.SingleOrDefaultAsync(v => v.SourceId == sourceId && v.IsCurrent, ct);
        if (prior is not null && (prior.DocumentJson == json || OnlyAddsSourceMetadata(prior.DocumentJson, doc)))
        {
            prior.SourceStamp = stamp;
            prior.DocumentJson = json;
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            db.Entry(prior).State = EntityState.Detached;
            return;
        }
        if (prior is not null)
        {
            prior.IsCurrent = false;
            await db.SaveChangesAsync(ct);
        }
        var captured = clock.GetUtcNow().UtcDateTime;
        var search = new List<string?> { doc.QuoteNumber.ToString(), doc.Customer, doc.SalesPerson, doc.Estimator,
            doc.Contact, doc.RfqReference, doc.Outcome };
        search.AddRange(doc.Parts.SelectMany(p => new[] { p.Number, p.Revision, p.Description }));
        var next = new PastEstimateVersion
        {
            SourceId = sourceId, QuoteNumber = doc.QuoteNumber, IsCurrent = true, SourceStamp = stamp,
            VersionLabel = $"Arda capture {captured:yyyy-MM-dd HH:mm} UTC", CapturedUtc = captured,
            SourceRevision = doc.Revision, SearchText = string.Join("\n", search).ToUpperInvariant(),
            Customer = doc.Customer, SalesPerson = doc.SalesPerson, Estimator = doc.Estimator,
            Outcome = doc.Outcome, RfqReference = doc.RfqReference, ReceivedDate = doc.ReceivedDate,
            AssignedDate = doc.AssignedDate, CompletedDate = doc.CompletedDate, DueDate = doc.DueDate,
            Total = doc.Total, Currency = doc.TotalCurrency, DocumentJson = json
        };
        db.PastEstimateVersions.Add(next);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        db.Entry(next).State = EntityState.Detached;
        if (prior is not null) db.Entry(prior).State = EntityState.Detached;
    }

    // A current capture made before these fields were archived can be enriched in place.
    // Every previously recorded value, including source metadata, must still match.
    private static bool OnlyAddsSourceMetadata(string priorJson, PastEstimateDocument incoming)
    {
        var prior = JsonSerializer.Deserialize<PastEstimateDocument>(priorJson, Json)!;
        var comparable = incoming with
        {
            Priority = prior.Priority is null ? null : incoming.Priority,
            CreatedUtc = prior.CreatedUtc is null ? null : incoming.CreatedUtc,
            ModifiedUtc = prior.ModifiedUtc is null ? null : incoming.ModifiedUtc
        };
        return priorJson == JsonSerializer.Serialize(comparable, Json);
    }
}
