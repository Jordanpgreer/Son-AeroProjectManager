using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Models;

public sealed class PastEstimateSyncProgress
{
    public Guid Id { get; set; }
    public required string Trigger { get; set; }
    public required string State { get; set; }
    public required string Stage { get; set; }
    public required string Owner { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int? TotalQuotes { get; set; }
    public int ProcessedQuotes { get; set; }
    public int SucceededQuotes { get; set; }
    public int FailedQuotes { get; set; }
    public string? MessageCode { get; set; }

    internal static void Configure(ModelBuilder model)
    {
        model.Entity<PastEstimateSyncProgress>(entity =>
        {
            entity.ToTable("PastEstimateSyncProgress");
            entity.Property(row => row.Trigger).HasMaxLength(16);
            entity.Property(row => row.State).HasMaxLength(16);
            entity.Property(row => row.Stage).HasMaxLength(16);
            entity.Property(row => row.Owner).HasMaxLength(32);
            entity.Property(row => row.MessageCode).HasMaxLength(40);
            entity.HasIndex(row => row.StartedAt);
        });
    }
}
