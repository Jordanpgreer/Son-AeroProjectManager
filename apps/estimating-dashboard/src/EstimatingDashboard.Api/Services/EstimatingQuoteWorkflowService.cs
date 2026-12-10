using System.Globalization;
using EstimatingDashboard.Api.Auth;
using EstimatingDashboard.Api.Data;
using EstimatingDashboard.Api.Dtos;
using EstimatingDashboard.Api.Models;
using Microsoft.EntityFrameworkCore;
using SonAero.Platform.Security;

namespace EstimatingDashboard.Api.Services;

public sealed partial class EstimatingQuoteWorkflowService(
    EstimatingAccessDbContext db,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<EstimatingPersonalQuoteDto>> GetMineAsync(
        EstimatingAccessProfile access,
        CancellationToken cancellationToken,
        bool includeCompleted = false)
    {
        var query = db.QuoteHistory.AsNoTracking();
        if (!includeCompleted)
            query = query.Where(record => !record.IsCompleted);

        var assigned = await query.ToListAsync(cancellationToken);
        var knownEstimators = await db.QuoteHistory
            .AsNoTracking()
            .Select(record => record.EstimatingRep)
            .Distinct()
            .ToListAsync(cancellationToken);
        var displayNames = await DisplayNamesAsync(cancellationToken);
        var today = timeProvider.GetLocalNow().Date;
        var matched = assigned
            .Where(record => EstimatingEstimatorIdentity.MatchesUnambiguously(
                record.EstimatingRep,
                knownEstimators,
                access))
            .ToList();
        var active = matched
            .Where(record => !record.IsCompleted)
            .OrderBy(record => record.EstimatingDueDateOverride
                ?? EstimatingDueDates.AutomaticFromRfq(record.RfqDueDate)
                ?? DateTime.MaxValue)
            .ThenByDescending(record => record.QuoteNumber)
            .Select(record => ToDto(
                record,
                DisplayNameFor(record.ArdaStatusChangedBy, displayNames),
                today));
        IEnumerable<EstimatingPersonalQuoteDto> completed = includeCompleted
            ? matched
                .Where(record => record.IsCompleted)
                .OrderByDescending(record => record.EstimatingCompletionDate
                    ?? record.UpdatedAt.LocalDateTime)
                .ThenByDescending(record => record.QuoteNumber)
                .Select(record => ToDto(
                    record,
                    DisplayNameFor(record.ArdaStatusChangedBy, displayNames),
                    today))
            : [];

        return active
            .Concat(completed)
            .ToList();
    }

    public async Task<EstimatingQuoteWorkflowStatsDto> GetStatsAsync(
        EstimatingAccessProfile access,
        CancellationToken cancellationToken)
    {
        var records = await db.QuoteHistory.AsNoTracking().Select(record => new WorkflowStatsRecord(
            record.Id, record.EstimatingRep, record.IsCompleted, record.QuoteStatus, record.TotalValue,
            record.DateToEstimating, record.EstimatingCompletionDate, record.Workdays)).ToListAsync(cancellationToken);
        var knownEstimators = records.Select(record => record.EstimatingRep).Distinct().ToList();
        var mine = records.Where(record => EstimatingEstimatorIdentity.MatchesUnambiguously(
            record.EstimatingRep,
            knownEstimators,
            access)).ToList();
        return await StatsForRecordsAsync(mine, cancellationToken);
    }

    private sealed record WorkflowStatsRecord(int Id, string EstimatingRep, bool IsCompleted,
        string QuoteStatus, decimal TotalValue, DateTime? DateToEstimating, DateTime? EstimatingCompletionDate,
        int? Workdays);

    private async Task<ILookup<int, EstimatingQuoteHistoryAuditRecord>> TimingHistoryAsync(
        int[] missingTiming, CancellationToken cancellationToken)
    {
        List<EstimatingQuoteHistoryAuditRecord> dateHistory = missingTiming.Length == 0
            ? []
            : await db.QuoteHistoryAudits.AsNoTracking()
                .Where(audit => missingTiming.Contains(audit.QuoteHistoryId)
                    && audit.Action == EstimatingQuoteAuditActions.Updated && audit.ImportBatchId != Guid.Empty
                    && (audit.FieldName == EstimatingQuoteAuditFields.AssignmentDate
                        || audit.FieldName == EstimatingQuoteAuditFields.CompletionDate))
                .ToListAsync(cancellationToken);
        return dateHistory.OrderByDescending(audit => audit.ChangedAt).ThenByDescending(audit => audit.Id)
            .ToLookup(audit => audit.QuoteHistoryId);
    }

    private async Task<EstimatingQuoteWorkflowStatsDto> StatsForRecordsAsync(
        IReadOnlyList<WorkflowStatsRecord> records, CancellationToken cancellationToken)
    {
        var completed = records.Where(record => record.IsCompleted).ToList();
        var missingTiming = completed
            .Where(record => !record.DateToEstimating.HasValue || !record.EstimatingCompletionDate.HasValue)
            .Select(record => record.Id).ToArray();
        var auditsByQuote = await TimingHistoryAsync(missingTiming, cancellationToken);
        var today = timeProvider.GetLocalNow().Date;
        var completionWorkdays = completed
            .Select(record => CompletionWorkdays(record.DateToEstimating, record.EstimatingCompletionDate,
                record.Workdays, auditsByQuote[record.Id], today))
            .Where(days => days.HasValue)
            .Select(days => (decimal)days!.Value)
            .ToList();
        var outcomes = records.ToLookup(record => FulcrumQuoteStatuses.Normalize(record.QuoteStatus), StringComparer.Ordinal);
        var won = outcomes[FulcrumQuoteStatuses.Won];
        var lost = outcomes[FulcrumQuoteStatuses.Lost];

        return new EstimatingQuoteWorkflowStatsDto(
            completionWorkdays.Count > 0 && completionWorkdays.Count == completed.Count
                ? Math.Round(completionWorkdays.Average(), 1)
                : null,
            completionWorkdays.Count,
            won.Count(),
            lost.Count(),
            completed.Count,
            won.Sum(record => record.TotalValue),
            lost.Sum(record => record.TotalValue));
    }

    private static int? CompletionWorkdays(DateTime? assignment, DateTime? completion, int? recordedWorkdays,
        IEnumerable<EstimatingQuoteHistoryAuditRecord> dateHistory, DateTime today)
    {
        var assignmentAudit = assignment.HasValue ? null
            : dateHistory.FirstOrDefault(audit => audit.FieldName == EstimatingQuoteAuditFields.AssignmentDate);
        var completionAudit = completion.HasValue ? null
            : dateHistory.FirstOrDefault(audit => audit.FieldName == EstimatingQuoteAuditFields.CompletionDate);
        assignment = assignment?.Date ?? AuditedDate(assignmentAudit?.NewValue);
        completion = completion?.Date ?? AuditedDate(completionAudit?.NewValue);
        if (assignment == DateTime.MinValue || completion == DateTime.MinValue
            || assignment > today || completion > today || assignment > completion)
            return null;
        if (assignment.HasValue && completion.HasValue)
            return EstimatingWorkdays.Inclusive(assignment.Value, completion.Value);

        // An explicit clear or invalid source correction supersedes a previously recorded duration.
        if ((assignmentAudit is not null && !assignment.HasValue)
            || (completionAudit is not null && !completion.HasValue))
            return null;
        return recordedWorkdays is >= 0 ? recordedWorkdays : null;
    }

    private static DateTime? AuditedDate(string? value) =>
        DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date : null;

    public async Task<EstimatingPersonalQuoteDto> UpdateAsync(
        int quoteHistoryId,
        UpdateEstimatingQuoteWorkflowDto request,
        EstimatingAccessProfile access,
        CancellationToken cancellationToken)
    {
        var record = await db.QuoteHistory.SingleOrDefaultAsync(
            quote => quote.Id == quoteHistoryId,
            cancellationToken)
            ?? throw new EstimatingQuoteWorkflowNotFoundException();

        var canManageTeam = access.Permissions.Contains(
            EstimatingPermissions.ManageHistory,
            StringComparer.OrdinalIgnoreCase);
        if (!canManageTeam)
        {
            var knownEstimators = await db.QuoteHistory
                .AsNoTracking()
                .Select(candidate => candidate.EstimatingRep)
                .Distinct()
                .ToListAsync(cancellationToken);
            if (!EstimatingEstimatorIdentity.MatchesUnambiguously(
                record.EstimatingRep,
                knownEstimators,
                access))
                throw new EstimatingQuoteWorkflowForbiddenException();
        }

        if (request.ExpectedVersion != record.Version)
            throw new EstimatingQuoteWorkflowConflictException();

        var requestedStatus = Clean(request.ArdaStatus) ?? EstimatingArdaStatuses.Untouched;
        var normalizedStatus = EstimatingArdaStatuses.Normalize(requestedStatus);
        if (requestedStatus is not null && normalizedStatus is null)
            throw new EstimatingQuoteWorkflowValidationException(
                "Choose one of the available Arda statuses.");

        var notes = Clean(request.Notes);
        if (notes?.Length > 2000)
            throw new EstimatingQuoteWorkflowValidationException(
                "Arda status notes cannot exceed 2,000 characters.");

        var dueDateOverride = request.EstimatingDueDateOverride?.Date;
        if (dueDateOverride is not null
            && (dueDateOverride.Value.Year < 2000 || dueDateOverride.Value.Year > 2200))
            throw new EstimatingQuoteWorkflowValidationException(
                "Choose an estimating due date between 2000 and 2200.");

        var now = timeProvider.GetUtcNow();
        var statusChanged = !string.Equals(
            record.ArdaStatus,
            normalizedStatus,
            StringComparison.OrdinalIgnoreCase);
        var changes = new List<(string Field, string? OldValue, string? NewValue)>();
        AddChange(changes, "Arda status", record.ArdaStatus, normalizedStatus);
        AddChange(changes, "Arda status notes", record.ArdaStatusNotes, notes);
        AddChange(
            changes,
            "Estimating due date override",
            AuditDate(record.EstimatingDueDateOverride),
            AuditDate(dueDateOverride));

        if (changes.Count == 0)
            return ToDto(
                record,
                DisplayNameFor(record.ArdaStatusChangedBy, await DisplayNamesAsync(cancellationToken)),
                timeProvider.GetLocalNow().Date);

        record.ArdaStatus = normalizedStatus;
        record.ArdaStatusNotes = notes;
        record.EstimatingDueDateOverride = dueDateOverride;
        if (statusChanged)
        {
            record.ArdaStatusChangedAt = normalizedStatus is null ? null : now;
            record.ArdaStatusChangedBy = normalizedStatus is null ? null : access.AccountName;
        }
        record.Version++;

        foreach (var change in changes)
        {
            record.AuditHistory.Add(new EstimatingQuoteHistoryAuditRecord
            {
                QuoteHistory = record,
                QuoteNumber = record.QuoteNumber,
                ImportBatchId = Guid.Empty,
                Action = EstimatingQuoteAuditActions.WorkflowUpdated,
                FieldName = change.Field,
                OldValue = change.OldValue,
                NewValue = change.NewValue,
                ChangedBy = access.AccountName,
                ChangedAt = now
            });
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new EstimatingQuoteWorkflowConflictException();
        }

        return ToDto(
            record,
            statusChanged ? access.DisplayName : DisplayNameFor(
                record.ArdaStatusChangedBy,
                await DisplayNamesAsync(cancellationToken)),
            timeProvider.GetLocalNow().Date);
    }

    private async Task<IReadOnlyDictionary<string, string>> DisplayNamesAsync(
        CancellationToken cancellationToken) => (await db.Users
            .AsNoTracking()
            .Where(user => user.DisplayName != "")
            .Select(user => new { user.AccountName, user.DisplayName })
            .ToListAsync(cancellationToken))
            .SelectMany(user => WindowsAccountNames.LookupKeys(user.AccountName)
                .Select(key => new { Key = key, user.DisplayName }))
            .GroupBy(user => user.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().DisplayName, StringComparer.OrdinalIgnoreCase);

    private static string? DisplayNameFor(
        string? accountName,
        IReadOnlyDictionary<string, string> displayNames)
    {
        if (string.IsNullOrWhiteSpace(accountName)) return null;
        foreach (var key in WindowsAccountNames.LookupKeys(accountName))
            if (displayNames.TryGetValue(key, out var displayName))
                return displayName;
        return WindowsAccountNames.DisplayName(accountName);
    }

    internal async Task<EstimatingPersonalQuoteDto> DescribeAsync(
        EstimatingQuoteHistoryRecord record,
        CancellationToken cancellationToken) => ToDto(
            record,
            DisplayNameFor(record.ArdaStatusChangedBy, await DisplayNamesAsync(cancellationToken)),
            timeProvider.GetLocalNow().Date);

    private static EstimatingPersonalQuoteDto ToDto(
        EstimatingQuoteHistoryRecord record,
        string? changedByDisplayName,
        DateTime today)
    {
        var automaticDueDate = EstimatingDueDates.AutomaticFromRfq(record.RfqDueDate);
        var effectiveDueDate = record.EstimatingDueDateOverride ?? automaticDueDate;
        var ardaStatus = DisplayStatus(record.ArdaStatus);
        return new EstimatingPersonalQuoteDto(
            record.Id,
            record.QuoteNumber,
            record.Customer,
            record.QuoteStatus,
            record.EstimatingRep,
            record.TotalValue,
            record.RfqDueDate,
            automaticDueDate,
            effectiveDueDate,
            record.EstimatingDueDateOverride.HasValue,
            ardaStatus,
            record.ArdaStatusNotes,
            record.ArdaStatusChangedAt ?? (ardaStatus == EstimatingArdaStatuses.Untouched
                ? record.FirstImportedAt
                : null),
            changedByDisplayName,
            record.Version,
            record.IsCompleted,
            !record.IsCompleted && effectiveDueDate.HasValue && effectiveDueDate.Value.Date < today,
            record.EstimatingCompletionDate,
            record.FulcrumBuyItemCount > 0
                || record.FulcrumMakeItemCount > 0
                || QuoteStatusService.JsonListCount(record.FulcrumOpWarningsJson) > 0);
    }

    internal static string DisplayStatus(string? status)
    {
        var normalized = EstimatingArdaStatuses.Normalize(status);
        if (normalized is not null) return normalized;
        if (string.Equals(status?.Trim(), "Waiting on information", StringComparison.OrdinalIgnoreCase))
            return EstimatingArdaStatuses.OnHold;
        return EstimatingArdaStatuses.Untouched;
    }

    private static string? Clean(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? AuditDate(DateTime? value) =>
        value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static void AddChange(
        ICollection<(string Field, string? OldValue, string? NewValue)> changes,
        string field,
        string? oldValue,
        string? newValue)
    {
        if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            changes.Add((field, oldValue, newValue));
    }
}

public static class EstimatingEstimatorIdentity
{
    public static bool Matches(string estimator, EstimatingAccessProfile access)
    {
        var normalizedEstimator = estimator.Trim();
        var displayName = access.DisplayName.Trim();
        var accountName = access.AccountName.Split('\\').Last().Split('@').First();
        if (string.Equals(normalizedEstimator, displayName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedEstimator, accountName, StringComparison.OrdinalIgnoreCase))
            return true;

        var displayFirstName = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var estimatorFirstName = normalizedEstimator.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return displayFirstName is not null
            && string.Equals(estimatorFirstName, displayFirstName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool MatchesUnambiguously(
        string estimator,
        IEnumerable<string> knownEstimators,
        EstimatingAccessProfile access)
    {
        var normalizedEstimator = estimator.Trim();
        var displayName = access.DisplayName.Trim();
        var accountName = access.AccountName.Split('\\').Last().Split('@').First();
        if (string.Equals(normalizedEstimator, displayName, StringComparison.OrdinalIgnoreCase)
            || string.Equals(normalizedEstimator, accountName, StringComparison.OrdinalIgnoreCase))
            return true;

        var displayFirstName = displayName.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        var estimatorFirstName = normalizedEstimator.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        if (displayFirstName is null
            || !string.Equals(estimatorFirstName, displayFirstName, StringComparison.OrdinalIgnoreCase))
            return false;

        var matchingNames = knownEstimators
            .Select(value => value.Trim())
            .Where(value => string.Equals(
                value.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(),
                displayFirstName,
                StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        return matchingNames.Count == 1
            && string.Equals(matchingNames[0], normalizedEstimator, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class EstimatingQuoteWorkflowNotFoundException : Exception;
public sealed class EstimatingQuoteWorkflowForbiddenException : Exception;
public sealed class EstimatingQuoteWorkflowConflictException : Exception;

public sealed class EstimatingQuoteWorkflowValidationException(string message)
    : Exception(message);
