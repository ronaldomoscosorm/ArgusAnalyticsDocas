using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class PlateReadConfiguration : IEntityTypeConfiguration<PlateRead>
{
    public void Configure(EntityTypeBuilder<PlateRead> builder)
    {
        builder.Property(x => x.Topic).HasMaxLength(500);
        builder.Property(x => x.Plate).HasMaxLength(50).IsRequired();
        builder.Property(x => x.PlateNormalized).HasMaxLength(50).IsRequired();
        builder.Property(x => x.EventType).HasMaxLength(50);
        builder.Property(x => x.Country).HasMaxLength(50);
        builder.Property(x => x.Region).HasMaxLength(50);
        builder.Property(x => x.Area).HasMaxLength(50);
        builder.Property(x => x.Direction).HasMaxLength(50);
        builder.Property(x => x.ListName).HasMaxLength(100);
        builder.Property(x => x.VehicleId).HasMaxLength(100);
        builder.Property(x => x.DockCode).HasMaxLength(50);
        builder.HasIndex(x => new { x.RawMessageId, x.NotificationIndex }).IsUnique();
        builder.HasIndex(x => x.TimeUtc);
        builder.HasIndex(x => x.PlateNormalized);
        builder.HasIndex(x => new { x.DockCode, x.TimeUtc });
    }
}

public class PlateDockLinkConfiguration : IEntityTypeConfiguration<PlateDockLink>
{
    public void Configure(EntityTypeBuilder<PlateDockLink> builder)
    {
        builder.Property(x => x.Area).HasMaxLength(50);
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.CameraId, x.ValidFromUtc });
    }
}
