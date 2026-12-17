namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Destino da réplica no Postgres do Supabase e progresso do envio. Registro único.</summary>
public class ReplicationTarget
{
    public int Id { get; set; }

    /// <summary>Envio ativo.</summary>
    public bool Enabled { get; set; }

    /// <summary>Identificador desta instalação no banco remoto; separa dados de coletores diferentes.</summary>
    public Guid CollectorId { get; set; }

    /// <summary>Connection string do Postgres cifrada pelo <c>ISecretProtector</c>; nunca é devolvida pela API.</summary>
    public byte[]? ProtectedConnectionString { get; set; }

    /// <summary>Servidor, porta, banco e usuário, sem senha, para exibição.</summary>
    public string? DisplayTarget { get; set; }

    /// <summary>Certificado raiz (PEM) usado para validar o servidor; vazio = repositório do Windows.</summary>
    public string? RootCertificatePem { get; set; }

    /// <summary>Último evento enviado (Id local).</summary>
    public long LastEventId { get; set; }

    /// <summary>Último alerta enviado (Id local).</summary>
    public long LastNotificationId { get; set; }

    /// <summary>Última leitura de placa enviada. Volta para trás quando a doca de leituras antigas muda (vínculo novo ou encerrado).</summary>
    public long LastPlateReadId { get; set; }

    public long EventsReplicated { get; set; }
    public DateTime? LastSuccessUtc { get; set; }
    public DateTime? LastAttemptUtc { get; set; }
    public string? LastError { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}
