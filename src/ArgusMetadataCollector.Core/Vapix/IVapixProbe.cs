using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;

namespace RMTecnologia.ArgusMetadataCollector.Core.Vapix;

/// <summary>Teste da API HTTPS (VAPIX) da câmera: rede, certificado, autenticação e suporte à API, separadamente.</summary>
public interface IVapixProbe
{
    /// <summary>
    /// Conecta em <c>https://host:HttpsPort</c>, valida o certificado conforme as opções TLS da câmera e consulta
    /// <c>/axis-cgi/basicdeviceinfo.cgi</c> (sem credencial) e <c>/axis-cgi/apidiscovery.cgi</c> (com credencial).
    /// </summary>
    /// <param name="camera">Câmera com host, porta e opções TLS.</param>
    /// <param name="userName">Usuário; nulo quando não há credencial cadastrada (autenticação fica "não testada").</param>
    /// <param name="password">Senha. Nunca registrada em log nem devolvida.</param>
    /// <param name="cancellationToken">Cancelamento.</param>
    Task<HttpsTestResult> ProbeAsync(Camera camera, string? userName, string? password, CancellationToken cancellationToken = default);
}

/// <summary>Resultado do teste HTTPS. A senha não faz parte do resultado.</summary>
public sealed record HttpsTestResult(
    string Url,
    TestStepStatus Network,
    TestStepStatus Certificate,
    TestStepStatus Authentication,
    TestStepStatus Api,
    string Message,
    PresentedCertificate? PresentedCertificate,
    string? Model,
    string? Firmware,
    IReadOnlyList<string> Apis);

/// <summary>Certificado apresentado pela câmera durante o teste.</summary>
/// <param name="Subject">Titular.</param>
/// <param name="Issuer">Emissor.</param>
/// <param name="NotBeforeUtc">Início da validade (UTC).</param>
/// <param name="NotAfterUtc">Fim da validade (UTC).</param>
/// <param name="Sha256Fingerprint">Impressão digital SHA-256, para conferir com a exibida na câmera.</param>
/// <param name="SubjectAlternativeNames">Nomes DNS e IPs para os quais o certificado vale.</param>
/// <param name="ValidationErrors">Motivos pelos quais a validação padrão rejeitaria o certificado; vazio quando é aceito.</param>
/// <param name="Pem">Certificado público em PEM, para cadastrar como confiável após conferir a impressão digital.</param>
public sealed record PresentedCertificate(
    string Subject,
    string Issuer,
    DateTime NotBeforeUtc,
    DateTime NotAfterUtc,
    string Sha256Fingerprint,
    IReadOnlyList<string> SubjectAlternativeNames,
    IReadOnlyList<string> ValidationErrors,
    string Pem);
