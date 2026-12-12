using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data.Configurations;

public class CameraConfiguration : IEntityTypeConfiguration<Camera>
{
    public void Configure(EntityTypeBuilder<Camera> builder)
    {
        builder.Property(x => x.Name).HasMaxLength(200).IsRequired();
        builder.Property(x => x.Host).HasMaxLength(255).IsRequired();
        builder.HasIndex(x => x.Name).IsUnique();
    }
}

public class CameraCredentialConfiguration : IEntityTypeConfiguration<CameraCredential>
{
    public void Configure(EntityTypeBuilder<CameraCredential> builder)
    {
        builder.HasKey(x => x.CameraId);
        builder.Property(x => x.UserName).HasMaxLength(200).IsRequired();
        builder.HasOne(x => x.Camera).WithOne().HasForeignKey<CameraCredential>(x => x.CameraId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class CaptureSessionConfiguration : IEntityTypeConfiguration<CaptureSession>
{
    public void Configure(EntityTypeBuilder<CaptureSession> builder)
    {
        builder.Property(x => x.Profile).HasMaxLength(50).IsRequired();
        builder.Property(x => x.HealthMessage).HasMaxLength(1000);
        builder.Property(x => x.StateReason).HasMaxLength(1000);
        builder.HasOne(x => x.Camera).WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CameraId, x.State });
    }
}

public class ConnectionSegmentConfiguration : IEntityTypeConfiguration<ConnectionSegment>
{
    public void Configure(EntityTypeBuilder<ConnectionSegment> builder)
    {
        builder.HasOne(x => x.CaptureSession).WithMany().HasForeignKey(x => x.CaptureSessionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CaptureSessionId, x.ConnectedAtUtc });
    }
}

public class CaptureIncidentConfiguration : IEntityTypeConfiguration<CaptureIncident>
{
    public void Configure(EntityTypeBuilder<CaptureIncident> builder)
    {
        builder.HasOne(x => x.CaptureSession).WithMany().HasForeignKey(x => x.CaptureSessionId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CaptureSessionId, x.StartedAtUtc });
    }
}

public class ConfigurationSnapshotConfiguration : IEntityTypeConfiguration<ConfigurationSnapshot>
{
    public void Configure(EntityTypeBuilder<ConfigurationSnapshot> builder)
    {
        builder.Property(x => x.ApiVersion).HasMaxLength(20);
        builder.Property(x => x.Source).HasMaxLength(500).IsRequired();
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        builder.HasOne(x => x.Camera).WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CameraId, x.CapturedAtUtc });
        builder.HasIndex(x => x.Sha256);
    }
}

public class DockMappingConfiguration : IEntityTypeConfiguration<DockMapping>
{
    public void Configure(EntityTypeBuilder<DockMapping> builder)
    {
        builder.Property(x => x.ScenarioKey).HasMaxLength(20).IsRequired();
        builder.Property(x => x.DockCode).HasMaxLength(50).IsRequired();
        builder.HasOne(x => x.Camera).WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CameraId, x.ScenarioKey, x.ValidFromUtc });
    }
}

public class EventDeclarationSnapshotConfiguration : IEntityTypeConfiguration<EventDeclarationSnapshot>
{
    public void Configure(EntityTypeBuilder<EventDeclarationSnapshot> builder)
    {
        builder.Property(x => x.Sha256).HasMaxLength(64).IsRequired();
        builder.Property(x => x.RawResponse).IsRequired();
        builder.HasOne(x => x.Camera).WithMany().HasForeignKey(x => x.CameraId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.CameraId, x.DiscoveredAtUtc });
    }
}
