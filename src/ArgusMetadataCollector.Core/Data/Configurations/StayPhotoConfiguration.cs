using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class DockPhotoSettingConfiguration : IEntityTypeConfiguration<DockPhotoSetting>
{
    public void Configure(EntityTypeBuilder<DockPhotoSetting> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.HasOne<Camera>().WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
        builder.HasIndex(x => x.DockCode).IsUnique();
    }
}

public class StayPhotoSetConfiguration : IEntityTypeConfiguration<StayPhotoSet>
{
    public void Configure(EntityTypeBuilder<StayPhotoSet> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.Property(x => x.Level).HasMaxLength(30);
        builder.Property(x => x.Reasons).HasMaxLength(2000);
        builder.Property(x => x.Decision).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.DecisionError).HasMaxLength(500);
        builder.Property(x => x.AiVerdict).HasMaxLength(20);
        builder.Property(x => x.AiReason).HasMaxLength(300);
        builder.HasIndex(x => x.DecisionPending);
        builder.HasIndex(x => x.UploadPending);
        // A câmera pode ser removida depois: as fotos continuam até o prazo de guarda.
        builder.HasIndex(x => new { x.DockCode, x.StayStartUtc });
        builder.HasIndex(x => x.FinalizedAtUtc);
        builder.HasMany(x => x.Swaps).WithOne(x => x.Set).HasForeignKey(x => x.StayPhotoSetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(x => x.Photos).WithOne(x => x.Set).HasForeignKey(x => x.StayPhotoSetId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class StaySwapConfiguration : IEntityTypeConfiguration<StaySwap>
{
    public void Configure(EntityTypeBuilder<StaySwap> builder)
    {
        builder.Property(x => x.Reason).HasMaxLength(300);
        builder.Property(x => x.State).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Error).HasMaxLength(500);
        builder.Property(x => x.AiVerdict).HasMaxLength(20);
        builder.Property(x => x.AiReason).HasMaxLength(300);
        builder.HasIndex(x => x.Pending);
    }
}

public class StayPhotoConfiguration : IEntityTypeConfiguration<StayPhoto>
{
    public void Configure(EntityTypeBuilder<StayPhoto> builder)
    {
        builder.Property(x => x.FileName).HasMaxLength(300).IsRequired();
        builder.Property(x => x.Note).HasMaxLength(300);
        builder.Property(x => x.Kind).HasConversion<string>().HasMaxLength(20);
        builder.HasIndex(x => new { x.StayPhotoSetId, x.CapturedAtUtc });
    }
}

public class DockVacancyProofConfiguration : IEntityTypeConfiguration<DockVacancyProof>
{
    public void Configure(EntityTypeBuilder<DockVacancyProof> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.HasIndex(x => new { x.DockCode, x.AtUtc });
    }
}

public class DockPresenceProofConfiguration : IEntityTypeConfiguration<DockPresenceProof>
{
    public void Configure(EntityTypeBuilder<DockPresenceProof> builder)
    {
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.HasIndex(x => new { x.DockCode, x.AtUtc });
        builder.HasIndex(x => x.AtUtc);
    }
}
