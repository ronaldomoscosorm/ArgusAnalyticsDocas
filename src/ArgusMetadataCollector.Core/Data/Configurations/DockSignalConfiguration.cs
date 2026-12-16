using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class DockSignalConfiguration : IEntityTypeConfiguration<DockSignal>
{
    public void Configure(EntityTypeBuilder<DockSignal> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.FreeProfile).HasMaxLength(100).IsRequired();
        builder.Property(x => x.NoDataProfile).HasMaxLength(100);
        builder.Property(x => x.LevelProfiles).HasMaxLength(2000).IsRequired();
        builder.Property(x => x.AppliedProfile).HasMaxLength(100);
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.DockCode).IsUnique();
    }
}
