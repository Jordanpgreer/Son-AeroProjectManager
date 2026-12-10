namespace EstimatingDashboard.Api.Models;

public sealed class EstimatingQuoteHistoryRecord
{
    public int Id { get; set; }
    public string SourceId { get; set; } = string.Empty;
    public int QuoteNumber { get; set; }
    public string Customer { get; set; } = string.Empty;
    public string? CustomerContact { get; set; }
    public string SalesPerson { get; set; } = string.Empty;
    public string QuoteStatus { get; set; } = string.Empty;
    public DateTime? OutcomeDate { get; set; }
    public string? RfqReferenceNumber { get; set; }
    public string EstimatingRep { get; set; } = string.Empty;
    public decimal TotalValue { get; set; }
    public DateTime? RfqDueDate { get; set; }
    public DateTime? DateToEstimating { get; set; }
    public string? Issues { get; set; }
    public string? QuoteOnTrack { get; set; }
    public string? QuoteComplexity { get; set; }
    public int NumberOfParts { get; set; }
    public string? EstimatingStatus { get; set; }
    public string? QuoteFolderPath { get; set; }
    public string? FulcrumFilePathsJson { get; set; }
    public string? ArdaFilePathOverridesJson { get; set; }
    public string? ArdaSuppressedFilePathsJson { get; set; }
    public string? FulcrumQuoteItemsJson { get; set; }
    public string? FulcrumOpWarningsJson { get; set; }
    public int FulcrumBuyItemCount { get; set; }
    public int FulcrumMakeItemCount { get; set; }
    public DateTimeOffset? FulcrumInspectionUpdatedAt { get; set; }
    public string? ArdaStatus { get; set; }
    public string? ArdaStatusNotes { get; set; }
    public DateTimeOffset? ArdaStatusChangedAt { get; set; }
    public string? ArdaStatusChangedBy { get; set; }
    public DateTime? EstimatingDueDateOverride { get; set; }
    public DateTime? EstimatingCompletionDate { get; set; }
    public string OnTimeStatus { get; set; } = EstimatingOnTimeStatuses.NoData;
    public int DaysLate { get; set; }
    public int? Workdays { get; set; }
    public string? CompletedMonth { get; set; }
    public int? CompletedYear { get; set; }
    public int? CompletedWeekOfMonth { get; set; }
    public string? CompletedMonthAndWeek { get; set; }
    public bool IsCompleted { get; set; }
    public int? CompletedWeekOfYear { get; set; }
    public bool IsOnTime { get; set; }
    public decimal? OnTimeRatio { get; set; }
    public Guid LastImportBatchId { get; set; }
    public DateTimeOffset FirstImportedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public string UpdatedBy { get; set; } = string.Empty;
    public int Version { get; set; }
    public ICollection<EstimatingQuoteHistoryAuditRecord> AuditHistory { get; set; } = [];
}

public sealed class EstimatingQuoteHistoryAuditRecord
{
    public long Id { get; set; }
    public int QuoteHistoryId { get; set; }
    public EstimatingQuoteHistoryRecord QuoteHistory { get; set; } = null!;
    public int QuoteNumber { get; set; }
    public Guid ImportBatchId { get; set; }
    public string Action { get; set; } = string.Empty;
    public string FieldName { get; set; } = string.Empty;
    public string? OldValue { get; set; }
    public string? NewValue { get; set; }
    public string ChangedBy { get; set; } = string.Empty;
    public DateTimeOffset ChangedAt { get; set; }
}

public sealed class EstimatingHistoryImportBatch
{
    public Guid Id { get; set; }
    public string FileName { get; set; } = string.Empty;
    public string FileHash { get; set; } = string.Empty;
    public string ImportedBy { get; set; } = string.Empty;
    public DateTimeOffset ImportedAt { get; set; }
    public int TotalRows { get; set; }
    public int NewRecords { get; set; }
    public int UpdatedRecords { get; set; }
    public int UnchangedRecords { get; set; }
    public int SkippedRows { get; set; }
    public int ErrorRows { get; set; }
}

public sealed class FulcrumQuoteSyncRun
{
    public Guid Id { get; set; }
    public DateTimeOffset ScheduledForUtc { get; set; }
    public DateTimeOffset StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string ProviderName { get; set; } = string.Empty;
    public string Status { get; set; } = FulcrumQuoteSyncStatuses.Running;
    public int QuotesReceived { get; set; }
    public int? FullArchiveSourceCount { get; set; }
    public int NewRecords { get; set; }
    public int UpdatedRecords { get; set; }
    public int UnchangedRecords { get; set; }
    public string? ErrorMessage { get; set; }
}

public static class FulcrumQuoteSyncStatuses
{
    public const string Running = "Running";
    public const string Completed = "Completed";
    public const string Failed = "Failed";
}

public static class EstimatingOnTimeStatuses
{
    public const string OnTime = "OnTime";
    public const string Late = "Late";
    public const string NoData = "NoData";
}

public static class EstimatingQuoteAuditActions
{
    public const string Created = "Created";
    public const string Updated = "Updated";
    public const string WorkflowUpdated = "WorkflowUpdated";
}

internal static class EstimatingQuoteAuditFields
{
    public const string AssignmentDate = "Date to estimating";
    public const string CompletionDate = "Estimating completion date";
}

public static class EstimatingArdaStatuses
{
    public const string Untouched = "Untouched";
    public const string InProgress = "In progress";
    public const string RfqSent = "RFQ Sent";
    public const string ReadyForReview = "Ready for Review";
    public const string Complete = "Complete";
    public const string OnHold = "On Hold";

    public static readonly IReadOnlyList<string> All =
    [
        Untouched,
        InProgress,
        RfqSent,
        ReadyForReview,
        Complete,
        OnHold
    ];

    public static string? Normalize(string? value)
    {
        var clean = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        return clean is null
            ? null
            : All.FirstOrDefault(status => string.Equals(status, clean, StringComparison.OrdinalIgnoreCase));
    }
}

public static class FulcrumQuoteStatuses
{
    public const string Draft = "Draft";
    public const string Open = "Open";
    public const string NeedsApproval = "Needs Approval";
    public const string Approved = "Approved";
    public const string WithSales = "With Sales";
    public const string Sent = "Sent";
    public const string Won = "Won";
    public const string Lost = "Lost";

    public static readonly IReadOnlyList<string> All =
    [
        Draft,
        Open,
        NeedsApproval,
        Approved,
        WithSales,
        Sent,
        Won,
        Lost
    ];

    public static readonly IReadOnlyList<string> FilterOptions =
    [
        Draft,
        Open,
        NeedsApproval,
        Approved,
        Sent,
        Won,
        Lost
    ];

    public static string Normalize(string? value)
    {
        var clean = string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim();
        return string.Concat(clean.ToLowerInvariant().Where(char.IsLetterOrDigit)) switch
        {
            "draft" => Draft,
            "open" => Open,
            "needsapproval" => NeedsApproval,
            "approved" => Approved,
            "withsales" => WithSales,
            "sent" => Sent,
            "won" => Won,
            "lost" => Lost,
            _ => clean
        };
    }

    public static bool IsPostEstimating(string? value) => Normalize(value) is
        Approved or WithSales or Sent or Won or Lost;

    public static bool IsTerminal(string? value) => value?.Trim().ToLowerInvariant() is
        "won" or "lost" or "cancelled" or "canceled";

    public static bool MatchesFilter(string? value, string? filter)
    {
        var normalizedValue = Normalize(value);
        var normalizedFilter = Normalize(filter);
        return normalizedFilter is Approved or WithSales
            ? normalizedValue is Approved or WithSales
            : normalizedValue.Equals(normalizedFilter, StringComparison.OrdinalIgnoreCase);
    }
}

public static class EstimatingDueDates
{
    public static DateTime? AutomaticFromRfq(DateTime? rfqDueDate)
    {
        if (!rfqDueDate.HasValue) return null;
        var candidate = rfqDueDate.Value.Date.AddDays(-1);
        while (candidate.DayOfWeek is DayOfWeek.Friday
            or DayOfWeek.Saturday
            or DayOfWeek.Sunday)
            candidate = candidate.AddDays(-1);
        return candidate;
    }
}
