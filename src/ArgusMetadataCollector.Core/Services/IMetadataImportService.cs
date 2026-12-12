namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

/// <summary>Importa arquivos existentes (XML do Metadata Monitor e JSON de configuração).</summary>
public interface IMetadataImportService
{
    /// <summary>
    /// Importa um XML do AXIS Metadata Monitor, preservando o arquivo íntegro como mensagem bruta.
    /// </summary>
    /// <remarks>
    /// O horário de recebimento é o horário da importação; o horário real de captura é marcado
    /// como desconhecido. Um arquivo já importado (mesmo SHA-256) não é duplicado.
    /// </remarks>
    Task<XmlImportResult> ImportXmlAsync(string fileName, Stream content, int? cameraId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Importa o JSON de configuração do Object Analytics como nova versão datada.
    /// </summary>
    /// <remarks>Se o conteúdo for idêntico à versão mais recente da mesma câmera, nenhuma versão é criada.</remarks>
    Task<ConfigurationImportResult> ImportConfigurationAsync(string fileName, Stream content, int? cameraId = null, CancellationToken cancellationToken = default);
}

/// <summary>Resultado da importação de um XML.</summary>
public sealed record XmlImportResult(
    int ImportedFileId,
    long RawMessageId,
    bool AlreadyImported,
    string Sha256,
    int Notifications,
    int SceneFrames,
    bool ParseSucceeded,
    string? ParseError);

/// <summary>Resultado da importação de uma configuração.</summary>
public sealed record ConfigurationImportResult(int SnapshotId, bool IsNewVersion, string Sha256, string? ApiVersion);
