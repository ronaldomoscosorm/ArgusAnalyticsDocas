using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class NotificationChannelConfiguration : IEntityTypeConfiguration<NotificationChannel>
{
    public void Configure(EntityTypeBuilder<NotificationChannel> builder)
    {
        builder.Property(x => x.SenderAddress).HasMaxLength(320).IsRequired();
        builder.Property(x => x.EndpointHost).HasMaxLength(255);
    }
}

public class NotificationRecipientConfiguration : IEntityTypeConfiguration<NotificationRecipient>
{
    public void Configure(EntityTypeBuilder<NotificationRecipient> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50);
        builder.Property(x => x.Address).HasMaxLength(320).IsRequired();
        builder.HasIndex(x => new { x.DockCode, x.Address }).IsUnique();
    }
}

public class DockNotificationConfiguration : IEntityTypeConfiguration<DockNotification>
{
    public void Configure(EntityTypeBuilder<DockNotification> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Level).HasMaxLength(50).IsRequired();
        builder.Property(x => x.ReachedLevel).HasMaxLength(50);
        builder.Property(x => x.LastError).HasMaxLength(2000);
        
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CameraId, x.DockCode, x.StayStartUtc, x.Level }).IsUnique();
        builder.HasIndex(x => new { x.Status, x.NextAttemptAtUtc });
        builder.HasIndex(x => x.CreatedAtUtc);
    }
}

public class ReplicationTargetConfiguration : IEntityTypeConfiguration<ReplicationTarget>
{
    public void Configure(EntityTypeBuilder<ReplicationTarget> builder)
    {
        builder.Property(x => x.DisplayTarget).HasMaxLength(500);
        builder.Property(x => x.LastError).HasMaxLength(2000);
    }
}

public class DockConfiguration : IEntityTypeConfiguration<Dock>
{
    public void Configure(EntityTypeBuilder<Dock> builder)
    {
        builder.HasKey(x => x.Code);
        builder.Property(x => x.Code).HasMaxLength(50);
    }
}
