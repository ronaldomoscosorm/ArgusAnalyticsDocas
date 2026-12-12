using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Query;

/// <summary>Consulta de eventos normalizados e das mensagens originais.</summary>
public interface IEventQueryService
{
    /// <summary>Retorna uma página de eventos (com itens Source/Key/Data) que atendem aos filtros.</summary>
    Task<PagedResult<MetadataEvent>> QueryAsync(EventQuery query, CancellationToken cancellationToken = default);

    /// <summary>Mensagem original, com o payload exatamente como recebido.</summary>
    Task<RawMessage?> GetRawMessageAsync(long rawMessageId, CancellationToken cancellationToken = default);
}

/// <summary>Referência de horário usada no filtro de período.</summary>
public enum EventTimeBasis
{
    /// <summary>Horário de recebimento no coletor.</summary>
    Received = 1,

    /// <summary>UtcTime informado pela câmera. Eventos sem UtcTime válido ficam fora do filtro.</summary>
    Camera = 2
}

/// <summary>Filtros de consulta de eventos.</summary>
public sealed record EventQuery
{
    public int? SessionId { get; init; }
    public int? CameraId { get; init; }

    /// <summary>Chave do cenário ("1".."n" ou "ANY"), comparação exata.</summary>
    public string? ScenarioKey { get; init; }

    /// <summary>Trecho do tópico normalizado (contém).</summary>
    public string? Topic { get; init; }

    public PropertyOperation? Operation { get; init; }
    public DateTime? FromUtc { get; init; }
    public DateTime? ToUtc { get; init; }
    public EventTimeBasis TimeBasis { get; init; } = EventTimeBasis.Received;
    public int Page { get; init; } = 1;
    public int PageSize { get; init; } = 100;
}

/// <summary>Página de resultados.</summary>
public sealed record PagedResult<T>(IReadOnlyList<T> Items, long Total, int Page, int PageSize);
