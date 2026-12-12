namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Resposta original de GetEventInstances de uma câmera.</summary>
/// <remarks>
/// Nova linha só quando o conteúdo muda (SHA-256); consultas repetidas sem mudança atualizam
/// <see cref="LastConfirmedAtUtc"/>. As declarações são lidas da resposta original, que nunca é alterada.
/// </remarks>
public class EventDeclarationSnapshot
{
    public int Id { get; set; }
    public int CameraId { get; set; }
    public Camera? Camera { get; set; }

    public DateTime DiscoveredAtUtc { get; set; }

    /// <summary>Última consulta que devolveu exatamente este conteúdo.</summary>
    public DateTime LastConfirmedAtUtc { get; set; }

    public string Sha256 { get; set; } = string.Empty;
    public int TopicCount { get; set; }

    /// <summary>Bytes da resposta SOAP como recebidos.</summary>
    public byte[] RawResponse { get; set; } = Array.Empty<byte>();
}
