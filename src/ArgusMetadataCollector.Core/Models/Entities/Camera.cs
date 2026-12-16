using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Câmera Axis cadastrada.</summary>
/// <remarks>Credenciais ficam em <see cref="CameraCredential"/>, protegidas.</remarks>
public class Camera
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Host { get; set; } = string.Empty;
    public int RtspPort { get; set; } = 554;
    public int HttpsPort { get; set; } = 443;

    /// <summary>Câmera (coleta) ou sinalizador (só recebe a cor das docas).</summary>
    public DeviceKind Kind { get; set; }

    /// <summary>Certificado/CA confiável em PEM, quando cadastrado.</summary>
    public string? TrustedCertificatePem { get; set; }

    /// <summary>Ignora validação TLS somente para esta câmera (diagnóstico). Exibido na interface.</summary>
    public bool IgnoreCertificateValidation { get; set; }

    public DateTime CreatedAtUtc { get; set; }
    public DateTime? LastConfirmedContactUtc { get; set; }
}
