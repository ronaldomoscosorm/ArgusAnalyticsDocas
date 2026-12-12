using RMTecnologia.ArgusMetadataCollector.Core.Retention;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Situação geral do serviço.</summary>
public sealed record HealthDto(string Version, DateTime UtcNow, bool DatabaseOk, int RunningSessions, int ConnectedSessions, int DegradedSessions);

/// <summary>Última execução da limpeza por retenção.</summary>
public sealed record RetentionRunDto(DateTime StartedAtUtc, DateTime FinishedAtUtc, int SessionsEvaluated, long MessagesDeleted, long EventsDeleted, long BytesDeleted, string? Error)
{
    public static RetentionRunDto From(RetentionRunResult r) =>
        new(r.StartedAtUtc, r.FinishedAtUtc, r.SessionsEvaluated, r.MessagesDeleted, r.EventsDeleted, r.BytesDeleted, r.Error);
}

/// <summary>Tamanho do banco e espaço livre.</summary>
/// <remarks>Exclusões não reduzem o arquivo imediatamente: o SQLite reutiliza as páginas liberadas.</remarks>
public sealed record StorageDto(
    string DatabasePath,
    long DatabaseBytes,
    long WalBytes,
    long? FreeDiskBytes,
    long RawMessages,
    long PayloadBytes,
    long MetadataEvents,
    RetentionRunDto? LastRetentionRun)
{
    public static StorageDto From(StorageStatus s) =>
        new(s.DatabasePath, s.DatabaseBytes, s.WalBytes, s.FreeDiskBytes, s.RawMessages, s.PayloadBytes, s.MetadataEvents,
            s.LastRetentionRun is null ? null : RetentionRunDto.From(s.LastRetentionRun));
}

/// <summary>Resultado da importação de um XML do Metadata Monitor.</summary>
public sealed record XmlImportDto(int ImportedFileId, long RawMessageId, bool AlreadyImported, string Sha256, int Notifications, int SceneFrames, bool ParseSucceeded, string? ParseError)
{
    public static XmlImportDto From(XmlImportResult r) =>
        new(r.ImportedFileId, r.RawMessageId, r.AlreadyImported, r.Sha256, r.Notifications, r.SceneFrames, r.ParseSucceeded, r.ParseError);
}

/// <summary>Resultado da importação do JSON de configuração.</summary>
public sealed record ConfigurationImportDto(int SnapshotId, bool IsNewVersion, string Sha256, string? ApiVersion)
{
    public static ConfigurationImportDto From(ConfigurationImportResult r) => new(r.SnapshotId, r.IsNewVersion, r.Sha256, r.ApiVersion);
}
