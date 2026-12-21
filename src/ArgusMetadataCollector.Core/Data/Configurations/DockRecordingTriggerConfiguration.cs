using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class DockRecordingTriggerConfiguration : IEntityTypeConfiguration<DockRecordingTrigger>
{
    public void Configure(EntityTypeBuilder<DockRecordingTrigger> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.DockCode).IsUnique();
    }
}
