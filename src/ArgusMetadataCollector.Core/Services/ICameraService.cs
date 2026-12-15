using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Services;

/// <summary>Cadastro e diagnóstico de câmeras.</summary>
public interface ICameraService
{
    Task<Camera> CreateAsync(string name, string host, int rtspPort, int httpsPort, DeviceKind kind = DeviceKind.Camera, CancellationToken cancellationToken = default);

    /// <summary>Muda o tipo do aparelho, mantendo credencial, certificado e configurações.</summary>
    /// <exception cref="BusinessRuleException">
    /// Para sinalizador: há coleta em andamento, vínculo de doca vigente ou overlay. Para câmera: o aparelho é usado em Sinalizadores.
    /// </exception>
    /// <exception cref="KeyNotFoundException">Aparelho inexistente.</exception>
    Task<Camera> SetKindAsync(int cameraId, DeviceKind kind, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Camera>> ListAsync(CancellationToken cancellationToken = default);
    Task<Camera?> FindByNameAsync(string name, CancellationToken cancellationToken = default);
    Task<Camera?> GetAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Testa o transporte RTSP com resultados separados para rede, autenticação e track de metadados.
    /// </summary>
    Task<CameraTestResult> TestRtspAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>Testa a API HTTPS (VAPIX): rede, certificado, autenticação e suporte, separadamente.</summary>
    Task<Vapix.HttpsTestResult> TestHttpsAsync(int cameraId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Define as opções TLS da câmera: certificado/autoridade confiável em PEM e a opção explícita de ignorar
    /// a validação, só para esta câmera.
    /// </summary>
    /// <param name="cameraId">Câmera.</param>
    /// <param name="trustedCertificatePem">Novo certificado confiável; nulo mantém o atual.</param>
    /// <param name="removeTrustedCertificate">Remove o certificado cadastrado (ignorado se um novo for informado).</param>
    /// <param name="ignoreCertificateValidation">Ignora a validação só para esta câmera.</param>
    /// <param name="cancellationToken">Cancelamento.</param>
    /// <exception cref="ArgumentException">PEM sem certificado ou contendo chave privada.</exception>
    Task<Camera> ConfigureTlsAsync(int cameraId, string? trustedCertificatePem, bool removeTrustedCertificate, bool ignoreCertificateValidation,
        CancellationToken cancellationToken = default);
}

/// <summary>Estado de uma etapa do teste.</summary>
public enum TestStepStatus
{
    NotTested = 0,
    Ok = 1,
    Failed = 2,

    /// <summary>Validação do certificado desativada por opção explícita desta câmera.</summary>
    Ignored = 3
}

/// <summary>Resultado do teste de conexão RTSP, etapa por etapa.</summary>
public sealed record CameraTestResult(
    string RtspUri,
    TestStepStatus Network,
    TestStepStatus Authentication,
    TestStepStatus MetadataTrack,
    string Message,
    IReadOnlyList<string> Tracks);
