using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Data;

/// <summary>Banco local SQLite do coletor.</summary>
public class CollectorDbContext : DbContext
{
    public CollectorDbContext(DbContextOptions<CollectorDbContext> options) : base(options)
    {
    }

    public DbSet<Camera> Cameras => Set<Camera>();
    public DbSet<CameraCredential> CameraCredentials => Set<CameraCredential>();
    public DbSet<CaptureSession> CaptureSessions => Set<CaptureSession>();
    public DbSet<ConnectionSegment> ConnectionSegments => Set<ConnectionSegment>();
    public DbSet<ConfigurationSnapshot> ConfigurationSnapshots => Set<ConfigurationSnapshot>();
    public DbSet<ImportedFile> ImportedFiles => Set<ImportedFile>();
    public DbSet<RawMessage> RawMessages => Set<RawMessage>();
    public DbSet<MetadataEvent> MetadataEvents => Set<MetadataEvent>();
    public DbSet<MetadataEventItem> MetadataEventItems => Set<MetadataEventItem>();
    public DbSet<CaptureIncident> CaptureIncidents => Set<CaptureIncident>();
    public DbSet<DockMapping> DockMappings => Set<DockMapping>();
    public DbSet<EventDeclarationSnapshot> EventDeclarationSnapshots => Set<EventDeclarationSnapshot>();
    public DbSet<NotificationChannel> NotificationChannels => Set<NotificationChannel>();
    public DbSet<NotificationRecipient> NotificationRecipients => Set<NotificationRecipient>();
    public DbSet<DockNotification> DockNotifications => Set<DockNotification>();
    public DbSet<ReplicationTarget> ReplicationTargets => Set<ReplicationTarget>();
    public DbSet<Dock> Docks => Set<Dock>();
    public DbSet<OverlayConfiguration> OverlayConfigurations => Set<OverlayConfiguration>();
    public DbSet<CameraOverlay> CameraOverlays => Set<CameraOverlay>();
    public DbSet<DockSignal> DockSignals => Set<DockSignal>();
    public DbSet<DockRecordingTrigger> DockRecordingTriggers => Set<DockRecordingTrigger>();
    public DbSet<DockPhotoSetting> DockPhotoSettings => Set<DockPhotoSetting>();
    public DbSet<StayPhotoSet> StayPhotoSets => Set<StayPhotoSet>();
    public DbSet<StayPhoto> StayPhotos => Set<StayPhoto>();
    public DbSet<StaySwap> StaySwaps => Set<StaySwap>();
    public DbSet<DockPresenceProof> DockPresenceProofs => Set<DockPresenceProof>();
    public DbSet<DockVacancyProof> DockVacancyProofs => Set<DockVacancyProof>();
    public DbSet<PhotoAiKey> PhotoAiKeys => Set<PhotoAiKey>();
    public DbSet<PeopleCounter> PeopleCounters => Set<PeopleCounter>();
    public DbSet<PlateRead> PlateReads => Set<PlateRead>();
    public DbSet<PlateDockLink> PlateDockLinks => Set<PlateDockLink>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(CollectorDbContext).Assembly);
    }

    /// <remarks>
    /// SQLite não guarda DateTimeKind; todo DateTime é gravado e lido como UTC.
    /// </remarks>
    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcDateTimeConverter>();
        configurationBuilder.Properties<DateTime?>().HaveConversion<UtcDateTimeConverter>();
    }

    private sealed class UtcDateTimeConverter : ValueConverter<DateTime, DateTime>
    {
        public UtcDateTimeConverter()
            : base(
                v => v.Kind == DateTimeKind.Utc ? v : v.ToUniversalTime(),
                v => DateTime.SpecifyKind(v, DateTimeKind.Utc))
        {
        }
    }
}
