using System.ComponentModel.DataAnnotations;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using RMTecnologia.ArgusMetadataCollector.Core.Vapix;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Câmera cadastrada. A senha nunca é devolvida.</summary>
public sealed record CameraDto
{
    public int Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Host { get; init; } = string.Empty;
    public int RtspPort { get; init; }
    public int HttpsPort { get; init; }

    /// <summary>Camera (coleta) ou Signal (sinalizador, só recebe a cor das docas).</summary>
    public DeviceKind Kind { get; init; }

    /// <summary>Verdadeiro quando há certificado/CA confiável cadastrado.</summary>
    public bool HasTrustedCertificate { get; init; }

    /// <summary>SHA-256 do primeiro certificado cadastrado como confiável, para conferência.</summary>
    public string? TrustedCertificateFingerprint { get; init; }

    /// <summary>Validação TLS ignorada para esta câmera (somente diagnóstico).</summary>
    public bool IgnoreCertificateValidation { get; init; }

    /// <summary>Usuário cadastrado; nulo se não há credencial.</summary>
    public string? CredentialUserName { get; init; }

    public DateTime CreatedAtUtc { get; init; }

    /// <summary>Última comunicação confirmada (sessão RTSP verificada).</summary>
    public DateTime? LastConfirmedContactUtc { get; init; }

    public static CameraDto From(Camera camera, string? userName) => new()
    {
        Id = camera.Id,
        Name = camera.Name,
        Host = camera.Host,
        RtspPort = camera.RtspPort,
        HttpsPort = camera.HttpsPort,
        Kind = camera.Kind,
        HasTrustedCertificate = !string.IsNullOrWhiteSpace(camera.TrustedCertificatePem),
        TrustedCertificateFingerprint = Fingerprint(camera.TrustedCertificatePem),
        IgnoreCertificateValidation = camera.IgnoreCertificateValidation,
        CredentialUserName = userName,
        CreatedAtUtc = camera.CreatedAtUtc,
        LastConfirmedContactUtc = camera.LastConfirmedContactUtc
    };

    private static string? Fingerprint(string? pem)
    {
        if (string.IsNullOrWhiteSpace(pem))
            return null;
        try
        {
            using var certificate = X509Certificate2.CreateFromPem(pem);
            return Convert.ToHexString(SHA256.HashData(certificate.RawData));
        }
        catch (CryptographicException)
        {
            return null;
        }
    }
}

/// <summary>Cadastro de câmera.</summary>
public sealed record CreateCameraRequest
{
    [Required, StringLength(100)]
    public string Name { get; init; } = string.Empty;

    /// <summary>Host ou IP, sem esquema nem porta.</summary>
    [Required, StringLength(255)]
    public string Host { get; init; } = string.Empty;

    [Range(1, 65535)]
    public int RtspPort { get; init; } = 554;

    [Range(1, 65535)]
    public int HttpsPort { get; init; } = 443;

    /// <summary>Camera (padrão) ou Signal (sinalizador, ex.: Axis D4200-VE).</summary>
    public DeviceKind Kind { get; init; } = DeviceKind.Camera;
}

/// <summary>Tipo do aparelho.</summary>
public sealed record SetCameraKindRequest
{
    /// <summary>Camera ou Signal.</summary>
    public DeviceKind Kind { get; init; }
}

/// <summary>Credencial da câmera. A senha é cifrada antes de gravar e nunca é devolvida nem logada.</summary>
public sealed record SetCredentialRequest
{
    [Required, StringLength(100)]
    public string UserName { get; init; } = string.Empty;

    [Required]
    public string Password { get; init; } = string.Empty;

    public override string ToString() => $"{UserName} (senha oculta)";
}

/// <summary>Resultado do teste de conexão: RTSP (transporte da coleta) e HTTPS/VAPIX (API e certificado), etapa por etapa.</summary>
public sealed record CameraTestDto(RtspTestDto Rtsp, HttpsTestDto Https)
{
    public static CameraTestDto From(CameraTestResult rtsp, HttpsTestResult https) => new(
        new RtspTestDto(rtsp.RtspUri, rtsp.Network, rtsp.Authentication, rtsp.MetadataTrack, rtsp.Message, rtsp.Tracks),
        new HttpsTestDto(https.Url, https.Network, https.Certificate, https.Authentication, https.Api, https.Message,
            https.PresentedCertificate, https.Model, https.Firmware, https.Apis));
}

/// <summary>Teste RTSP. URL sem credenciais.</summary>
public sealed record RtspTestDto(string Uri, TestStepStatus Network, TestStepStatus Authentication, TestStepStatus MetadataTrack,
    string Message, IReadOnlyList<string> Tracks);

/// <summary>
/// Teste HTTPS/VAPIX. <c>Certificate = Ignored</c> indica validação desativada por opção desta câmera; os erros que
/// a validação apontaria continuam em <c>PresentedCertificate.ValidationErrors</c>.
/// </summary>
public sealed record HttpsTestDto(string Url, TestStepStatus Network, TestStepStatus Certificate, TestStepStatus Authentication,
    TestStepStatus Api, string Message, PresentedCertificate? PresentedCertificate, string? Model, string? Firmware,
    IReadOnlyList<string> Apis);

/// <summary>Opções TLS da câmera.</summary>
public sealed record ConfigureTlsRequest
{
    /// <summary>
    /// Novo certificado da câmera (fixação) ou da autoridade emissora, em PEM. Somente certificado público.
    /// Nulo ou vazio mantém o atual.
    /// </summary>
    [StringLength(65536)]
    public string? TrustedCertificatePem { get; init; }

    /// <summary>Remove o certificado cadastrado, voltando à validação pelas autoridades do Windows.</summary>
    public bool RemoveTrustedCertificate { get; init; }

    /// <summary>Ignora a validação do certificado só para esta câmera, para diagnóstico. Fica visível na interface.</summary>
    public bool IgnoreCertificateValidation { get; init; }
}

/// <summary>Filtros de tópico a conferir.</summary>
public sealed record CheckTopicsRequest
{
    /// <summary>Um filtro por item, como seria informado na coleta.</summary>
    public IReadOnlyList<string>? Filters { get; init; }
}

/// <summary>Vínculo cenário → doca.</summary>
public sealed record DockMappingDto(int Id, int CameraId, string ScenarioKey, string DockCode, DateTime ValidFromUtc, DateTime? ValidToUtc, bool Active)
{
    public static DockMappingDto From(Core.Models.Entities.DockMapping m, DateTime nowUtc) =>
        new(m.Id, m.CameraId, m.ScenarioKey, m.DockCode, m.ValidFromUtc, m.ValidToUtc,
            m.ValidFromUtc <= nowUtc && (m.ValidToUtc is null || nowUtc < m.ValidToUtc));
}

/// <summary>Cadastro de vínculo cenário → doca.</summary>
public sealed record CreateDockMappingRequest
{
    [Range(1, int.MaxValue)]
    public int CameraId { get; init; }

    /// <summary>Número do cenário no tópico (Device1Scenario<b>N</b>). ANY não é aceito.</summary>
    [Required, StringLength(20)]
    public string ScenarioKey { get; init; } = string.Empty;

    /// <summary>Código da doca, como usado na operação (ex.: D03).</summary>
    [Required, StringLength(50)]
    public string DockCode { get; init; } = string.Empty;

    /// <summary>Início da vigência: dd/MM/yyyy HH:mm (Brasília) ou ISO 8601 com offset. Vazio = agora.</summary>
    public string? ValidFrom { get; init; }

    /// <summary>Fim da vigência (exclusivo). Vazio = vigente até ser encerrado.</summary>
    public string? ValidTo { get; init; }
}

/// <summary>Encerramento de vínculo.</summary>
public sealed record EndDockMappingRequest
{
    /// <summary>Fim da vigência (exclusivo). Vazio = agora.</summary>
    public string? ValidTo { get; init; }
}

/// <summary>Ativação/desativação de uma doca.</summary>
public sealed record SetDockEnabledRequest
{
    /// <summary>Falso desativa: a doca deixa de gerar alertas e aparece como desativada nos painéis.</summary>
    public bool Enabled { get; init; }
}

/// <summary>Filtro do cálculo de permanência por doca.</summary>
public class DockStayRequest
{
    /// <summary>Câmera; vazio = todas.</summary>
    public int? CameraId { get; set; }

    /// <summary>Doca (ex.: D01); vazio = todas as docas vinculadas.</summary>
    public string? DockCode { get; set; }

    /// <summary>Início do período (recebimento). Vazio = 24 h antes do fim.</summary>
    public string? From { get; set; }

    /// <summary>Fim do período (recebimento). Vazio = agora.</summary>
    public string? To { get; set; }

    /// <summary>Queda máxima a zero que não encerra a permanência, em segundos. Vazio = configuração (5).</summary>
    public int? GapToleranceSeconds { get; set; }

    /// <summary>Duração mínima da permanência, em segundos. Vazio = configuração (60).</summary>
    public int? MinimumDurationSeconds { get; set; }
}

/// <summary>Filtro do relatório de analíticos.</summary>
public class AnalyticsRequest
{
    /// <summary>Câmera; vazio = todas.</summary>
    public int? CameraId { get; set; }

    /// <summary>Início do período (recebimento). Vazio = 24 h antes do fim.</summary>
    public string? From { get; set; }

    /// <summary>Fim do período (recebimento). Vazio = agora.</summary>
    public string? To { get; set; }

    /// <summary>Inclui tópicos que não são de analíticos (E/S, rede, armazenamento).</summary>
    public bool IncludeSystemEvents { get; set; }
}

/// <summary>Atualização da configuração de envio dos alertas.</summary>
public class UpdateNotificationChannelRequest
{
    /// <summary>Liga os alertas de troca de faixa.</summary>
    public bool Enabled { get; set; }

    /// <summary>Remetente verificado no Azure Communication Services.</summary>
    public string SenderAddress { get; set; } = string.Empty;

    /// <summary>Nova connection string (endpoint=https://...;accesskey=...). Vazio mantém a atual. Nunca é devolvida.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Apaga a connection string gravada.</summary>
    public bool RemoveConnectionString { get; set; }
}

/// <summary>Envio de e-mail de teste.</summary>
public class SendTestEmailRequest
{
    /// <summary>Destinatário do teste.</summary>
    public string To { get; set; } = string.Empty;
}

/// <summary>Novo destinatário de alertas.</summary>
public class AddNotificationRecipientRequest
{
    /// <summary>Doca; vazio = lista geral, usada pelas docas sem lista própria.</summary>
    public string? DockCode { get; set; }

    /// <summary>Endereço de e-mail.</summary>
    public string Address { get; set; } = string.Empty;
}

/// <summary>Destinatário cadastrado.</summary>
public sealed record NotificationRecipientDto(int Id, string? DockCode, string Address)
{
    public static NotificationRecipientDto From(Core.Models.Entities.NotificationRecipient r) => new(r.Id, r.DockCode, r.Address);
}

/// <summary>Alerta registrado e situação do envio.</summary>
public sealed record DockNotificationDto(long Id, int CameraId, string DockCode, DateTime StayStartUtc, string Level, string? ReachedLevel,
    DateTime TriggeredAtUtc, double DurationSeconds, string Status, int Attempts, DateTime? SentAtUtc, string? Recipients, string? LastError)
{
    public static DockNotificationDto From(Core.Models.Entities.DockNotification n) => new(n.Id, n.CameraId, n.DockCode, n.StayStartUtc, n.Level,
        n.ReachedLevel, n.TriggeredAtUtc, n.DurationSeconds, n.Status.ToString(), n.Attempts, n.SentAtUtc, n.Recipients, n.LastError);
}

/// <summary>Configuração da réplica no Postgres do Supabase.</summary>
public class UpdateReplicationRequest
{
    /// <summary>Liga o envio periódico.</summary>
    public bool Enabled { get; set; }

    /// <summary>Nova connection string do Postgres (URI do Session pooler ou Host=…;Password=…). Vazio mantém a atual. Nunca é devolvida.</summary>
    public string? ConnectionString { get; set; }

    /// <summary>Certificado raiz em PEM para validar o servidor. Nulo mantém o atual; vazio remove.</summary>
    public string? RootCertificatePem { get; set; }

    /// <summary>Apaga a connection string gravada.</summary>
    public bool RemoveConnectionString { get; set; }
}
