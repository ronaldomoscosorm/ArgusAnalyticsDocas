namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Configuração do envio de e-mail (linha única), cadastrada pela interface.</summary>
public class NotificationChannel
{
    public int Id { get; set; }

    /// <summary>Liga os alertas de troca de faixa.</summary>
    public bool Enabled { get; set; }

    /// <summary>Remetente verificado no Azure Communication Services.</summary>
    public string SenderAddress { get; set; } = string.Empty;

    /// <summary>Connection string do Azure Communication Services cifrada (DPAPI). Nunca devolvida pela API.</summary>
    public byte[]? ProtectedConnectionString { get; set; }

    /// <summary>Host do endpoint, só para exibição.</summary>
    public string? EndpointHost { get; set; }

    /// <summary>Quando os alertas foram ligados; trocas anteriores não geram e-mail.</summary>
    public DateTime? EnabledSinceUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }
}
