using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;

namespace RMTecnologia.ArgusMetadataCollector.Core.Events;

/// <summary>Descoberta das declarações de eventos da câmera e conferência de filtros de tópico.</summary>
public interface IEventDiscoveryService
{
    /// <summary>
    /// Consulta GetEventInstances em <c>/vapix/services</c> (HTTPS, validação TLS da câmera, Digest) e grava a resposta
    /// original quando ela muda. Falhas voltam classificadas, sem exceção.
    /// </summary>
    /// <exception cref="KeyNotFoundException">Câmera inexistente.</exception>
    Task<EventDiscoveryResult> DiscoverAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Última descoberta gravada da câmera, com as declarações lidas; nula se nunca houve.</summary>
    Task<EventDeclarationSet?> GetLatestAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Resposta original de uma descoberta.</summary>
    Task<EventDeclarationSnapshot?> GetSnapshotAsync(int snapshotId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Valida a sintaxe de cada filtro e confere quais tópicos declarados na última descoberta ele seleciona.
    /// Filtro que não seleciona nada é informado, nunca descartado.
    /// </summary>
    Task<TopicFilterCheck> CheckFiltersAsync(int cameraId, IReadOnlyList<string> filters, CancellationToken cancellationToken = default);
}

/// <summary>Resultado da consulta à câmera.</summary>
public enum DiscoveryOutcome
{
    Ok,
    NetworkFailure,
    CertificateRejected,
    AuthenticationFailure,
    ApiNotSupported,
    InvalidResponse
}

/// <summary>Resultado de <see cref="IEventDiscoveryService.DiscoverAsync"/>.</summary>
/// <param name="Outcome">Resultado classificado.</param>
/// <param name="Message">Mensagem em português, sem senha.</param>
/// <param name="IsNewVersion">Verdadeiro quando a resposta difere da última gravada.</param>
/// <param name="Declarations">Declarações atuais; nulo em falha.</param>
/// <param name="PresentedCertificate">Certificado apresentado, quando a conexão TLS chegou a ser feita.</param>
public sealed record EventDiscoveryResult(
    DiscoveryOutcome Outcome,
    string Message,
    bool IsNewVersion,
    EventDeclarationSet? Declarations,
    PresentedCertificate? PresentedCertificate);

/// <summary>Declarações de uma descoberta gravada.</summary>
public sealed record EventDeclarationSet(int SnapshotId, int CameraId, DateTime DiscoveredAtUtc, DateTime LastConfirmedAtUtc,
    string Sha256, IReadOnlyList<EventDeclaration> Declarations);

/// <summary>Conferência de filtros contra a última descoberta.</summary>
/// <param name="SnapshotId">Descoberta usada; nulo quando a câmera nunca foi consultada (nada pôde ser conferido).</param>
/// <param name="DiscoveredAtUtc">Data da descoberta usada.</param>
/// <param name="Filters">Um item por filtro informado, na mesma ordem.</param>
public sealed record TopicFilterCheck(int? SnapshotId, DateTime? DiscoveredAtUtc, IReadOnlyList<TopicFilterResult> Filters);

/// <summary>Conferência de um filtro.</summary>
/// <param name="Input">Como informado.</param>
/// <param name="Normalized">Como será enviado no eventtopic; nulo se a sintaxe é inválida.</param>
/// <param name="Error">Motivo da sintaxe inválida.</param>
/// <param name="MatchedTopics">Tópicos declarados selecionados; vazio = a câmera não declara nada que o filtro selecione.</param>
public sealed record TopicFilterResult(string Input, string? Normalized, string? Error, IReadOnlyList<string> MatchedTopics);
