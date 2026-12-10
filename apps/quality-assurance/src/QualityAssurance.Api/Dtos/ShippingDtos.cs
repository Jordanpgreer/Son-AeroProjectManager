using System.Text.Json;

namespace QualityAssurance.Api.Dtos;

public sealed record QualityFieldAccessDto(
    string Key,
    string Label,
    bool CanView,
    bool CanEdit);

public sealed record QualityShipmentDto(
    int Id,
    long Version,
    string? Status,
    string? SalesOrderNumber,
    string? ShipperNumber,
    DateOnly? QaArrivalDate,
    string? PartNumber,
    IReadOnlyList<QualityShipmentPartDto> Parts,
    string? PurchaseOrderNumber,
    string? Customer,
    string? TaskType,
    decimal? Quantity,
    decimal? DollarValue,
    DateOnly? ShipDate,
    string? HoldReason,
    DateOnly? SourceRequestedDate,
    string? NextAction,
    DateTimeOffset? LastWorkedAt,
    string? Comments,
    int? AssignedGroupId,
    string? AssignedGroupName,
    int? AssignedUserId,
    string? AssignedDisplayName,
    bool IsShipped,
    string DueState,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ShippedAt,
    string? ExternalShipmentUrl,
    string? ExternalShipmentStatus,
    string? ExternalSyncProvider,
    string? ExternalSyncError,
    DateTimeOffset? ExternalSyncedAt,
    double? CompletionDays,
    bool CanClaim = false);

public sealed record QualityShipmentPartDto(
    int Id,
    string PartNumber,
    int? Quantity,
    decimal? UnitPrice,
    decimal? TotalValue,
    string? LineItemNumber,
    int DisplayOrder);

public sealed record QualityShipmentPartInputDto(
    string? PartNumber,
    int? Quantity,
    decimal? UnitPrice,
    int? Id = null,
    string? LineItemNumber = null);

public sealed record QualityShipmentLookupRequestDto(string? ShipperNumber);

public sealed record QualityShipmentLookupDto(
    string ShipperNumber,
    string? ExternalStatus,
    DateOnly? ShipByDate,
    string? Customer,
    string? PurchaseOrderNumber,
    IReadOnlyList<QualityShipmentPartInputDto> Parts,
    bool IsShipped = false,
    DateTimeOffset? ShippedAt = null);

public sealed record QualityShipmentRefreshResultDto(int UpdatedRecords);

public sealed record QualityShipmentListDto(
    IReadOnlyList<QualityShipmentDto> Items,
    int Total,
    string Status,
    string Scope,
    string Sort,
    string Direction,
    IReadOnlyList<QualityFieldAccessDto> Fields);

public sealed record QualityShipmentCreateDto(
    string? Status,
    string? SalesOrderNumber,
    DateOnly? QaArrivalDate,
    string? PartNumber,
    string? PurchaseOrderNumber,
    string? Customer,
    string? TaskType,
    decimal? Quantity,
    decimal? DollarValue,
    DateOnly? ShipDate,
    string? HoldReason,
    DateOnly? SourceRequestedDate,
    string? NextAction,
    string? Comments,
    IReadOnlyList<QualityShipmentPartInputDto>? Parts = null,
    string? ShipperNumber = null,
    Guid? CreationRequestId = null,
    int? AssignedGroupId = null,
    int? AssignedUserId = null);

public sealed record QualityShipmentPatchDto(
    long Version,
    IReadOnlyDictionary<string, JsonElement> Changes);

public sealed record QualityShipmentAssignmentDto(
    long Version,
    int? GroupId,
    int? UserId,
    bool ClaimForSelf = false);

public sealed record QualityShipmentVersionDto(long Version);

public sealed record QualityShippingImportResultDto(
    int RowsRead,
    int CreatedRecords,
    int SkippedDuplicates,
    int ReconciledAssignments,
    string Worksheet,
    int SkippedWithoutShipmentSuffix = 0);

public sealed record QualityShipmentAuditDto(
    long Id,
    string EventType,
    string? FieldName,
    string? OldValue,
    string? NewValue,
    string AccountName,
    string DisplayName,
    DateTimeOffset OccurredAt);

public sealed record QualityQueueMetricsDto(
    int Open,
    int Overdue,
    int Completed,
    double? AverageCompletionHours,
    decimal? OpenDollarValue,
    decimal? CompletedDollarValue,
    decimal? CompletedDollarValueYtd,
    decimal? CompletedDollarValueCurrentQuarter);

public sealed record QualityPersonQueueDto(
    int UserId,
    string DisplayName,
    string AccountName,
    QualityQueueMetricsDto Metrics,
    IReadOnlyList<QualityShipmentDto> OpenShipments);

public sealed record QualityDashboardDto(
    QualityQueueMetricsDto MyQueue,
    IReadOnlyList<QualityShipmentDto> Queue,
    IReadOnlyList<QualityShipmentDto> CompletedShipments,
    IReadOnlyList<QualityPersonQueueDto> TeamQueues,
    QualityQueueMetricsDto GroupQueue,
    IReadOnlyList<QualityShipmentDto> GroupShipments,
    QualityQueueMetricsDto UnassignedQueue,
    IReadOnlyList<QualityShipmentDto> UnassignedShipments,
    bool CanReviewUnassigned,
    bool CanViewTeam,
    bool CanViewAssignment,
    bool CanAssign,
    bool CanAssignGroup,
    bool CanAssignUser,
    bool CanViewDollarValue,
    IReadOnlyList<QualityFieldAccessDto> Fields,
    string SelectedQueue,
    int QueuePage,
    int QueuePageSize,
    int QueueTotal);

public sealed record QualityDirectoryGroupDto(
    int Id,
    string Name,
    string? Description,
    int ActiveUserCount);

public sealed record QualityDirectoryUserDto(
    int Id,
    string AccountName,
    string DisplayName,
    IReadOnlyList<int> GroupIds);

public sealed record QualityAssignmentOptionsDto(
    IReadOnlyList<QualityDirectoryGroupDto> Groups,
    IReadOnlyList<QualityDirectoryUserDto> Users,
    IReadOnlyList<QualityDirectoryGroupDto>? PermissionGroups = null,
    bool CanViewAssignments = true,
    bool CanAssignGroup = true,
    bool CanAssignUser = true,
    IReadOnlyList<int>? AssignableGroupIds = null,
    IReadOnlyList<int>? CreationGroupIds = null,
    IReadOnlyList<int>? UserAssignableGroupIds = null,
    int? CurrentUserId = null);

public sealed record QualityAssignmentRuleDto(
    int Id,
    string Name,
    bool IsEnabled,
    int Priority,
    string MatchField,
    string MatchOperator,
    string MatchValue,
    int TargetGroupId,
    string TargetGroupName,
    string AssignmentMode,
    int? TargetUserId,
    string? TargetDisplayName,
    long Version,
    DateTimeOffset UpdatedAt,
    string UpdatedBy);

public sealed record QualityAssignmentRuleUpsertDto(
    string Name,
    bool IsEnabled,
    int Priority,
    string MatchField,
    string MatchOperator,
    string MatchValue,
    int TargetGroupId,
    string AssignmentMode,
    int? TargetUserId,
    long? Version);

public sealed record QualityShippingColumnDto(
    string Key,
    int Width,
    bool IsVisible);

public sealed record QualityShippingLayoutDto(
    IReadOnlyList<QualityShippingColumnDto> Columns,
    long Version,
    DateTimeOffset? UpdatedAt);

public sealed record QualityShippingLayoutUpdateDto(
    IReadOnlyList<QualityShippingColumnDto> Columns,
    long Version);
