namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Leitura de placa do AXIS License Plate Verifier, separada de um evento ONVIF gravado.</summary>
/// <remarks>
/// (RawMessageId, NotificationIndex) é único: reprocessar a mensagem refaz a leitura. A leitura não depende do evento: a limpeza de
/// eventos antigos não apaga as placas. Cada evento do LPV (nova leitura, correção, saída) vira uma linha; o mesmo veículo pode aparecer
/// mais de uma vez, com o mesmo <see cref="VehicleId"/> quando a câmera informa.
/// </remarks>
public class PlateRead
{
    public long Id { get; set; }
    public long RawMessageId { get; set; }
    public int NotificationIndex { get; set; }
    public int? CameraId { get; set; }
    public int? CaptureSessionId { get; set; }

    /// <summary>Horário da câmera; sem ele, o de recebimento.</summary>
    public DateTime TimeUtc { get; set; }

    public DateTime ReceivedAtUtc { get; set; }
    public string? Topic { get; set; }

    /// <summary>Placa como veio da câmera.</summary>
    public string Plate { get; set; } = string.Empty;

    /// <summary>Placa em maiúsculas, só letras e números (para busca e comparação).</summary>
    public string PlateNormalized { get; set; } = string.Empty;

    /// <summary>Tipo do evento do LPV (New, Update, Lost...), do campo do evento ou do fim do tópico.</summary>
    public string? EventType { get; set; }

    public string? Country { get; set; }
    public string? Region { get; set; }

    /// <summary>Área de interesse do LPV.</summary>
    public string? Area { get; set; }

    public string? Direction { get; set; }

    /// <summary>Lista em que a placa foi encontrada (permitida, bloqueada...), como a câmera informa.</summary>
    public string? ListName { get; set; }

    public double? Confidence { get; set; }
    public string? VehicleId { get; set; }

    /// <summary>Doca do vínculo vigente da câmera e área no horário da leitura; nula para leitura avulsa.</summary>
    public string? DockCode { get; set; }

    /// <summary>Vínculo usado; nulo para leitura avulsa.</summary>
    public int? PlateDockLinkId { get; set; }
}

/// <summary>Vínculo de uma câmera com LPV (e opcionalmente uma área dela) com uma doca, com vigência [início, fim).</summary>
public class PlateDockLink
{
    public int Id { get; set; }
    public int CameraId { get; set; }

    /// <summary>Área de interesse do LPV; nula vale para qualquer área.</summary>
    public string? Area { get; set; }

    public string DockCode { get; set; } = string.Empty;

    /// <summary>Inicia a coleta das câmeras da doca quando a placa é lida e elas estão sem coleta em andamento.</summary>
    public bool StartCapture { get; set; } = true;

    public DateTime ValidFromUtc { get; set; }
    public DateTime? ValidToUtc { get; set; }
}
