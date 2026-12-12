using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Capture;

/// <summary>Ciclo de vida das sessões de coleta.</summary>
public interface ICaptureSessionService
{
    /// <summary>
    /// Cria e inicia uma sessão. O prazo começa agora (confirmação do início) e não muda com reconexões.
    /// </summary>
    /// <exception cref="BusinessRuleException">Já existe sessão em andamento para a câmera.</exception>
    Task<CaptureSession> StartAsync(StartCaptureRequest request, CancellationToken cancellationToken = default);

    /// <summary>Solicita o encerramento manual. Os dados coletados são mantidos.</summary>
    Task RequestStopAsync(int sessionId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CaptureSession>> ListAsync(CancellationToken cancellationToken = default);

    /// <summary>Sessão com a câmera, ou nulo se não existir.</summary>
    Task<CaptureSession?> GetAsync(int sessionId, CancellationToken cancellationToken = default);

    /// <summary>Segmentos de conexão da sessão, em ordem cronológica.</summary>
    Task<IReadOnlyList<ConnectionSegment>> ListSegmentsAsync(int sessionId, CancellationToken cancellationToken = default);

    /// <summary>Incidentes (lacunas e falhas) da sessão, em ordem cronológica.</summary>
    Task<IReadOnlyList<CaptureIncident>> ListIncidentsAsync(int sessionId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Executado na inicialização do serviço: fecha segmentos abertos, registra a lacuna e
    /// marca como interrompidas as sessões cujo prazo final já passou.
    /// </summary>
    /// <returns>Quantidade de sessões marcadas como interrompidas.</returns>
    Task<int> RecoverAfterRestartAsync(CancellationToken cancellationToken = default);
}

/// <summary>Parâmetros de uma nova coleta.</summary>
public sealed record StartCaptureRequest
{
    public required int CameraId { get; init; }
    public string Profile { get; init; } = "Operacional";
    public CaptureOptions Options { get; init; } = new();
    public required CaptureDurationMode DurationMode { get; init; }

    /// <summary>Obrigatório em <see cref="CaptureDurationMode.Duration"/>.</summary>
    public TimeSpan? Duration { get; init; }

    /// <summary>Obrigatório em <see cref="CaptureDurationMode.UntilTime"/> (UTC).</summary>
    public DateTime? UntilUtc { get; init; }

    /// <summary>Nulo = sem exclusão automática.</summary>
    public int? RetentionDays { get; init; }
}
