using Microsoft.EntityFrameworkCore;

namespace EstimatingDashboard.Api.Models;

public sealed class PastEstimateRevisionFile
{
    public long Id { get; set; }
    public required string SourceId { get; set; }
    public required string RevisionLabel { get; set; }
    public required string RevisionKey { get; set; }
    public required string FileName { get; set; }
    public required string Sha256 { get; set; }
    public required byte[] Content { get; set; }
    public DateTime UploadedUtc { get; set; }
    public required string UploadedBy { get; set; }

    internal static void Configure(ModelBuilder builder)
    {
        var entity = builder.Entity<PastEstimateRevisionFile>();
        entity.ToTable("PastEstimateRevisionFiles");
        entity.Property(f => f.SourceId).HasMaxLength(100);
        entity.Property(f => f.RevisionLabel).HasMaxLength(80);
        entity.Property(f => f.RevisionKey).HasMaxLength(80);
        entity.Property(f => f.FileName).HasMaxLength(160);
        entity.Property(f => f.Sha256).HasMaxLength(64);
        entity.Property(f => f.UploadedBy).HasMaxLength(160);
        entity.HasIndex(f => new { f.SourceId, f.RevisionKey }).IsUnique();
    }
}
