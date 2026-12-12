using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class ImportedFileConfiguration : IEntityTypeConfiguration<ImportedFile>
{
    public void Configure(EntityTypeBuilder<ImportedFile> builder)
    {
        builder.Property(x => x.FileName).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        builder.HasOne(x => x.Camera).WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.Sha256).IsUnique();
    }
}

public class RawMessageConfiguration : IEntityTypeConfiguration<RawMessage>
{
    public void Configure(EntityTypeBuilder<RawMessage> builder)
    {
        builder.Property(x => x.Format).HasMaxLength(50).IsRequired();
        builder.Property(x => x.PayloadSha256).HasMaxLength(64).IsRequired();
        builder.Property(x => x.ParserVersion).HasMaxLength(20);

        builder.HasOne(x => x.Camera).WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.CaptureSession).WithMany().HasForeignKey(x => x.CaptureSessionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ConnectionSegment).WithMany().HasForeignKey(x => x.ConnectionSegmentId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.ImportedFile).WithMany().HasForeignKey(x => x.ImportedFileId).OnDelete(DeleteBehavior.Restrict);
        builder.HasMany(x => x.Events).WithOne(x => x.RawMessage).HasForeignKey(x => x.RawMessageId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => x.CaptureSessionId);
        builder.HasIndex(x => new { x.CameraId, x.ReceivedAtUtc });
        builder.HasIndex(x => x.ReceivedAtUtc);
        builder.HasIndex(x => x.ParseStatus);
    }
}

public class MetadataEventConfiguration : IEntityTypeConfiguration<MetadataEvent>
{
    public void Configure(EntityTypeBuilder<MetadataEvent> builder)
    {
        builder.Property(x => x.CameraTimeRaw).HasMaxLength(64);
        builder.Property(x => x.TopicRaw).HasMaxLength(1000);
        builder.Property(x => x.Topic).HasMaxLength(1000);
        builder.Property(x => x.TopicDialect).HasMaxLength(500);
        builder.Property(x => x.ProducerReference).HasMaxLength(1000);
        builder.Property(x => x.OperationRaw).HasMaxLength(50);
        builder.Property(x => x.ScenarioKey).HasMaxLength(20);
        builder.Property(x => x.AnalyticsEventType).HasMaxLength(100);

        builder.HasMany(x => x.Items).WithOne(x => x.MetadataEvent).HasForeignKey(x => x.MetadataEventId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(x => new { x.RawMessageId, x.NotificationIndex }).IsUnique();
        builder.HasIndex(x => x.CaptureSessionId);
        builder.HasIndex(x => new { x.CameraId, x.ReceivedAtUtc });
        builder.HasIndex(x => x.Topic);
        builder.HasIndex(x => new { x.ScenarioKey, x.CameraTimeUtc });
        builder.HasIndex(x => x.ReceivedAtUtc);
    }
}

public class MetadataEventItemConfiguration : IEntityTypeConfiguration<MetadataEventItem>
{
    public void Configure(EntityTypeBuilder<MetadataEventItem> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.HasIndex(x => new { x.MetadataEventId, x.Group, x.Ordinal }).IsUnique();
        builder.HasIndex(x => x.Name);
    }
}
