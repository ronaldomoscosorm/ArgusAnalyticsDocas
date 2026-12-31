using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Events;
using RMTecnologia.ArgusMetadataCollector.Core.Export;
using RMTecnologia.ArgusMetadataCollector.Core.Notifications;
using RMTecnologia.ArgusMetadataCollector.Core.Overlay;
using RMTecnologia.ArgusMetadataCollector.Core.Plates;
using RMTecnologia.ArgusMetadataCollector.Core.Signals;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;
using RMTecnologia.ArgusMetadataCollector.Core.Parsing;
using RMTecnologia.ArgusMetadataCollector.Core.Query;
using RMTecnologia.ArgusMetadataCollector.Core.Retention;
using RMTecnologia.ArgusMetadataCollector.Core.Rtsp;
using RMTecnologia.ArgusMetadataCollector.Core.Security;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Core;

/// <summary>Registro dos componentes do Core no DI.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra banco SQLite, parser, importação, câmeras e sessões de coleta.
    /// O host deve registrar um <see cref="ISecretProtector"/> e, no serviço, <c>CaptureSupervisor</c>, <c>RetentionWorker</c>, <c>DockAlertWorker</c>, <c>ReplicationWorker</c>, <c>OverlayWorker</c>, <c>SignalWorker</c>, <c>RecordingTriggerWorker</c>, <c>StayPhotoWorker</c>, <c>StayPhotoUploadWorker</c> e <c>PlateCaptureWorker</c> como hosted services.
    /// <c>baseDirectory</c> resolve <see cref="StorageSettings.DatabasePath"/> relativo.
    /// </summary>
    public static IServiceCollection AddCollectorCore(this IServiceCollection services, IConfiguration configuration, string baseDirectory)
    {
        services.Configure<ParserSettings>(configuration.GetSection("Parser"));
        services.Configure<StorageSettings>(configuration.GetSection("Storage"));
        services.Configure<CaptureSettings>(configuration.GetSection("Capture"));
        services.Configure<RetentionSettings>(configuration.GetSection("Retention"));
        services.Configure<DockStaySettings>(configuration.GetSection("DockStays"));
        services.Configure<NotificationSettings>(configuration.GetSection("Notifications"));
        services.Configure<ReplicationSettings>(configuration.GetSection("Replication"));
        services.Configure<OverlaySettings>(configuration.GetSection("Overlay"));
        services.Configure<SignalSettings>(configuration.GetSection("Signals"));
        services.Configure<RecordingTriggerSettings>(configuration.GetSection("Recording"));
        services.Configure<StayPhotoSettings>(configuration.GetSection("Photos"));
        services.Configure<PlateSettings>(configuration.GetSection("Plates"));
        services.Configure<DetectionQualitySettings>(configuration.GetSection("DetectionQuality"));
        services.TryAddSingleton(TimeProvider.System);

        var storage = configuration.GetSection("Storage").Get<StorageSettings>() ?? new StorageSettings();
        var dbPath = Path.IsPathRooted(storage.DatabasePath)
            ? storage.DatabasePath
            : Path.Combine(baseDirectory, storage.DatabasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        var connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            DefaultTimeout = Math.Max(1, storage.BusyTimeoutMs / 1000),
            Pooling = true
        }.ToString();

        var photos = configuration.GetSection("Photos").Get<StayPhotoSettings>() ?? new StayPhotoSettings();
        services.AddSingleton(new Photos.StayPhotoStore(Path.IsPathRooted(photos.Directory) ? photos.Directory : Path.Combine(baseDirectory, photos.Directory)));

        services.AddDbContext<CollectorDbContext>(o => o.UseSqlite(connectionString));
        services.AddSingleton<IOnvifMetadataParser, OnvifMetadataParser>();
        services.AddScoped<IMessageProcessingService, MessageProcessingService>();
        services.AddScoped<IMetadataImportService, MetadataImportService>();
        services.AddScoped<ICredentialStore, CredentialStore>();
        services.AddScoped<ICameraService, CameraService>();
        services.AddScoped<ICaptureSessionService, CaptureSessionService>();
        services.AddSingleton<IRtspClientFactory, RtspClientFactory>();
        services.AddSingleton<ICaptureMonitor, CaptureMonitor>();
        services.AddSingleton<ICaptureRunnerFactory, CaptureRunnerFactory>();
        services.AddSingleton<RetentionState>();
        services.AddScoped<IRetentionService, RetentionService>();
        services.AddScoped<IEventQueryService, EventQueryService>();
        services.AddScoped<IExportService, ExportService>();
        services.AddSingleton<IVapixProbe, VapixProbe>();
        services.AddScoped<IEventDiscoveryService, EventDiscoveryService>();
        services.AddScoped<IDockMappingService, DockMappingService>();
        services.AddScoped<IDockStayService, DockStayService>();
        services.AddSingleton<ThresholdPolarityCache>();
        services.AddScoped<IAnalyticsReportService, AnalyticsReportService>();
        services.TryAddSingleton<IEmailSender, AzureCommunicationEmailSender>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IDockAlertService, DockAlertService>();
        services.AddSingleton<ReplicaStayTracker>();
        services.AddSingleton<LiveStayState>();
        services.AddScoped<IReplicationService, ReplicationService>();
        services.AddSingleton<PeopleCountingCursor>();
        services.AddSingleton<OverlayRuntime>();
        services.AddScoped<IPeopleCountingService, PeopleCountingService>();
        services.AddSingleton<DockStatusCache>();
        services.AddScoped<IDockStatusService, DockStatusService>();
        services.AddScoped<IOverlayService, OverlayService>();
        services.AddSingleton<SignalRuntime>();
        services.AddScoped<ISignalService, SignalService>();
        services.AddSingleton<Recording.RecordingTriggerRuntime>();
        services.AddScoped<Recording.IRecordingTriggerService, Recording.RecordingTriggerService>();
        services.AddSingleton<Photos.StayPhotoRuntime>();
        services.AddScoped<Photos.StayPhotoUploader>();
        services.AddSingleton<Photos.IPhotoAi, Photos.ClaudePhotoAi>();
        services.AddScoped<Photos.IStayPhotoService, Photos.StayPhotoService>();
        services.AddSingleton<PlateTriggerState>();
        services.AddScoped<IPlateService, PlateService>();
        services.AddScoped<Quality.IDetectionQualityService, Quality.DetectionQualityService>();
        services.AddScoped<Shifts.IShiftConfigService, Shifts.ShiftConfigService>();

        return services;
    }
}
