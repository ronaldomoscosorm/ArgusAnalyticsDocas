using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class CameraOverlayConfiguration : IEntityTypeConfiguration<CameraOverlay>
{
    public void Configure(EntityTypeBuilder<CameraOverlay> builder)
    {
        builder.Property(x => x.Template).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Position).HasMaxLength(20).IsRequired();
        builder.Property(x => x.TextColor).HasMaxLength(20).IsRequired();
        builder.Property(x => x.BackgroundColor).HasMaxLength(20).IsRequired();
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.CameraId, x.Kind }).IsUnique();
    }
}

public class PeopleCounterConfiguration : IEntityTypeConfiguration<PeopleCounter>
{
    public void Configure(EntityTypeBuilder<PeopleCounter> builder)
    {
        builder.Property(x => x.ScenarioKey).HasMaxLength(20).IsRequired();
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => new { x.CameraId, x.Device, x.ScenarioKey }).IsUnique();
    }
}
