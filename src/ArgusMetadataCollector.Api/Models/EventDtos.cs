using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Query;

namespace RMTecnologia.ArgusMetadataCollector.Api.Models;

/// <summary>Item Source/Key/Data na ordem original. Nomes repetidos são itens distintos.</summary>
public sealed record EventItemDto(MessageItemGroup Group, int Ordinal, string Name, string? Value, bool IsElementItem);

/// <summary>Evento normalizado. Os valores originais (UtcTime, tópico, operação) são preservados ao lado dos interpretados.</summary>
public sealed record EventDto
{
    public long Id { get; init; }
    public long RawMessageId { get; init; }
    public int NotificationIndex { get; init; }
    public MetadataEventKind Kind { get; init; }
    public int? CameraId { get; init; }
    public int? SessionId { get; init; }
    public DateTime ReceivedAtUtc { get; init; }
    public string? CameraTimeRaw { get; init; }
    public DateTime? CameraTimeUtc { get; init; }
    public string? TopicRaw { get; init; }
    public string? Topic { get; init; }
    public string? ProducerReference { get; init; }
    public string? OperationRaw { get; init; }

    /// <summary>Absent quando o atributo não veio na mensagem.</summary>
    public PropertyOperation Operation { get; init; }

    public int? AnalyticsDevice { get; init; }

    /// <summary>Cenário do tópico ("1".."n" ou "ANY"). Não é número de doca.</summary>
    public string? ScenarioKey { get; init; }

    public string? AnalyticsEventType { get; init; }

    /// <summary>
    /// Doca do vínculo cadastrado vigente no horário do evento (câmera; sem ele, recebimento). Nula sem vínculo e para ANY.
    /// </summary>
    public string? DockCode { get; init; }
    public IReadOnlyList<EventItemDto> Items { get; init; } = Array.Empty<EventItemDto>();

    public static EventDto From(MetadataEvent e, string? dockCode = null) => new()
    {
        Id = e.Id,
        RawMessageId = e.RawMessageId,
        NotificationIndex = e.NotificationIndex,
        Kind = e.Kind,
        CameraId = e.CameraId,
        SessionId = e.CaptureSessionId,
        ReceivedAtUtc = e.ReceivedAtUtc,
        CameraTimeRaw = e.CameraTimeRaw,
        CameraTimeUtc = e.CameraTimeUtc,
        TopicRaw = e.TopicRaw,
        Topic = e.Topic,
        ProducerReference = e.ProducerReference,
        OperationRaw = e.OperationRaw,
        Operation = e.Operation,
        AnalyticsDevice = e.AnalyticsDevice,
        ScenarioKey = e.ScenarioKey,
        AnalyticsEventType = e.AnalyticsEventType,
        DockCode = dockCode,
        Items = e.Items.Select(i => new EventItemDto(i.Group, i.Ordinal, i.Name, i.Value, i.IsElementItem)).ToList()
    };
}

/// <summary>Página de resultados.</summary>
public sealed record PageDto<T>(IReadOnlyList<T> Items, long Total, int Page, int PageSize);

/// <summary>Filtros de eventos aceitos na consulta e na exportação (query string).</summary>
public sealed class EventFilterRequest
{
    /// <summary>Sessão.</summary>
    public int? SessionId { get; set; }

    /// <summary>Câmera.</summary>
    public int? CameraId { get; set; }

    /// <summary>Chave exata do cenário (1..n ou ANY). Cenário não é doca.</summary>
    public string? Scenario { get; set; }

    /// <summary>Trecho do tópico normalizado.</summary>
    public string? Topic { get; set; }

    /// <summary>Initialized, Changed, Deleted, Absent ou Unknown.</summary>
    public PropertyOperation? Operation { get; set; }

    /// <summary>Início do período (inclusivo): dd/MM/yyyy [HH:mm[:ss]] em horário de Brasília ou ISO 8601 com offset.</summary>
    public string? From { get; set; }

    /// <summary>Fim do período (exclusivo), mesmos formatos de <see cref="From"/>.</summary>
    public string? To { get; set; }

    /// <summary>Received (recebimento no coletor, padrão) ou Camera (UtcTime da câmera).</summary>
    public EventTimeBasis TimeBasis { get; set; } = EventTimeBasis.Received;
}

/// <summary>Quantidades que cada exportação produziria com os filtros informados, no momento da consulta.</summary>
/// <param name="Events">Linhas do JSONL/CSV.</param>
/// <param name="RawMessages">Arquivos no ZIP de mensagens originais.</param>
/// <param name="RawPayloadBytes">Soma dos bytes originais (antes da compressão).</param>
/// <param name="RawSelectedByEvents">
/// Verdadeiro quando o ZIP leva as mensagens que contêm ao menos um evento filtrado (mensagem inteira);
/// falso quando leva todas as mensagens da sessão/câmera/período, inclusive as não interpretadas.
/// </param>
public sealed record ExportSummaryDto(long Events, long RawMessages, long RawPayloadBytes, bool RawSelectedByEvents);
