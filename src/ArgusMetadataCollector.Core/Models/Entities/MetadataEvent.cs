namespace RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

/// <summary>Registro normalizado extraído de uma <see cref="RawMessage"/>.</summary>
/// <remarks>
/// (RawMessageId, NotificationIndex) é único: reprocessar a mesma mensagem é idempotente,
/// e mensagens com conteúdo idêntico recebidas legitimamente nunca são descartadas.
/// </remarks>
public class MetadataEvent
{
    public long Id { get; set; }
    public long RawMessageId { get; set; }
    public RawMessage? RawMessage { get; set; }

    /// <summary>Posição do registro dentro da mensagem original (base 0).</summary>
    public int NotificationIndex { get; set; }

    public MetadataEventKind Kind { get; set; }

    public int? CameraId { get; set; }
    public int? CaptureSessionId { get; set; }

    /// <summary>Cópia de <see cref="RawMessage.ReceivedAtUtc"/> para indexação e retenção.</summary>
    public DateTime ReceivedAtUtc { get; set; }

    /// <summary>Valor original do atributo UtcTime.</summary>
    public string? CameraTimeRaw { get; set; }

    /// <summary>UtcTime interpretado, quando válido.</summary>
    public DateTime? CameraTimeUtc { get; set; }

    /// <summary>Texto original do tópico, com os prefixos usados pela câmera.</summary>
    public string? TopicRaw { get; set; }

    /// <summary>Tópico com prefixos resolvidos pelo URI do namespace (tns1, tnsaxis ou {uri}).</summary>
    public string? Topic { get; set; }

    public string? TopicDialect { get; set; }
    public string? ProducerReference { get; set; }

    public string? OperationRaw { get; set; }
    public PropertyOperation Operation { get; set; }

    /// <summary>Número do dispositivo no tópico do Object Analytics (DeviceN).</summary>
    public int? AnalyticsDevice { get; set; }

    /// <summary>Identificador do cenário no tópico ("1".."n" ou "ANY"). Não é número de doca.</summary>
    public string? ScenarioKey { get; set; }

    /// <summary>Sufixo do tópico do cenário (Threshold, EventInterval ou vazio).</summary>
    public string? AnalyticsEventType { get; set; }

    public List<MetadataEventItem> Items { get; set; } = new();
}
