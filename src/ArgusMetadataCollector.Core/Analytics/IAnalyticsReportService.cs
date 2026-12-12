namespace RMTecnologia.ArgusMetadataCollector.Core.Analytics;

/// <summary>Indicadores por regra de analítico, de qualquer câmera, calculados a partir dos eventos gravados.</summary>
/// <remarks>O cálculo é feito na consulta e nada é gravado. Não depende de vínculo com doca.</remarks>
public interface IAnalyticsReportService
{
    /// <summary>Calcula os indicadores do período.</summary>
    /// <exception cref="ArgumentException">Período inválido.</exception>
    Task<AnalyticsReport> ComputeAsync(AnalyticsQuery query, CancellationToken cancellationToken = default);
}

/// <summary>Filtro do relatório. O período usa o horário de recebimento.</summary>
/// <param name="CameraId">Câmera; nulo = todas.</param>
/// <param name="FromUtc">Início (inclusivo).</param>
/// <param name="ToUtc">Fim (exclusivo).</param>
/// <param name="IncludeSystemEvents">Inclui também tópicos que não são de analíticos (E/S, rede, armazenamento).</param>
public sealed record AnalyticsQuery(int? CameraId, DateTime FromUtc, DateTime ToUtc, bool IncludeSystemEvents = false);

/// <summary>Como a regra é medida, conforme os dados que ela publica.</summary>
public enum AnalyticsRuleKind
{
    /// <summary>Contagem acumulada (CrosslineCounting): soma de cruzamentos.</summary>
    Counting,

    /// <summary>Ocupação instantânea (OccupancyInArea): pico e tempo com objeto.</summary>
    Occupancy,

    /// <summary>Estado ativo/inativo: ativações e tempo ativo.</summary>
    State,

    /// <summary>Eventos sem estado: quantidade de ocorrências.</summary>
    Event
}

/// <summary>Sentido da contagem, reconhecido pelo nome dado à regra na câmera.</summary>
public enum CountingDirection
{
    None,
    In,
    Out
}

/// <summary>Resultado do cálculo.</summary>
/// <param name="FromUtc">Início do período.</param>
/// <param name="ToUtc">Fim do período.</param>
/// <param name="BucketHours">Tamanho do intervalo da série: 1 (hora) ou 24 (dia de Brasília).</param>
/// <param name="Flow">Entradas e saídas; nulo sem regras dos dois sentidos.</param>
/// <param name="Rules">Regras com eventos no período.</param>
public sealed record AnalyticsReport(DateTime FromUtc, DateTime ToUtc, int BucketHours, AnalyticsFlow? Flow, IReadOnlyList<AnalyticsRule> Rules);

/// <summary>Soma das regras de entrada e de saída do filtro.</summary>
public sealed record AnalyticsFlow(long Entries, long Exits, long Balance);

/// <summary>Valor de um intervalo: cruzamentos, pico de ocupação, ativações ou ocorrências, conforme o tipo da regra.</summary>
public sealed record AnalyticsBucket(DateTime StartUtc, long Value);

/// <summary>Uma regra de analítico. Mudança de nome ou de tipo na câmera gera outra regra.</summary>
public sealed record AnalyticsRule
{
    public required string Id { get; init; }
    public required int? CameraId { get; init; }

    /// <summary>Dispositivo do Object Analytics (DeviceN); nulo nos demais analíticos.</summary>
    public int? Device { get; init; }

    /// <summary>Cenário do Object Analytics; nulo nos demais analíticos.</summary>
    public string? ScenarioKey { get; init; }

    /// <summary>Nome dado à regra na câmera, quando publicado nos eventos.</summary>
    public string? Name { get; init; }

    /// <summary>Tipo publicado pela câmera (scenarioType).</summary>
    public string? ScenarioType { get; init; }

    /// <summary>Tópico da regra, sem o sufixo do evento.</summary>
    public required string Topic { get; init; }

    public required AnalyticsRuleKind Kind { get; init; }
    public CountingDirection Direction { get; init; }
    public long Events { get; init; }
    public DateTime FirstEventUtc { get; init; }
    public DateTime LastEventUtc { get; init; }

    /// <summary>Cruzamentos, ativações ou ocorrências no período; na ocupação, o pico.</summary>
    public long Value { get; init; }

    /// <summary>Valor por classe de objeto (Human, Car, Truck…): cruzamentos ou pico.</summary>
    public required IReadOnlyDictionary<string, long> Classes { get; init; }

    public CountingDetails? Counting { get; init; }

    /// <summary>Última ocupação conhecida (somente <see cref="AnalyticsRuleKind.Occupancy"/>).</summary>
    public long? CurrentOccupancy { get; init; }

    /// <summary>Tempo com ao menos um objeto (ocupação) ou tempo ativo (estado), em segundos.</summary>
    public double? ActiveSeconds { get; init; }

    /// <summary>Início da ativação ainda aberta no último evento.</summary>
    public DateTime? ActiveSinceUtc { get; init; }

    /// <summary>Ativações cujo fim não foi recebido: ficam fora do tempo ativo.</summary>
    public int Interrupted { get; init; }

    /// <summary>Alertas de limite (Threshold) de regras de contagem ou ocupação.</summary>
    public int Alerts { get; init; }

    public required IReadOnlyList<AnalyticsBucket> Buckets { get; init; }
}

/// <summary>Qualidade da contagem.</summary>
/// <param name="SinceUtc">Desde quando o valor está contado: reset dentro do período ou primeiro evento recebido.</param>
/// <param name="FromIntervals">Verdadeiro quando a soma veio dos resumos por minuto, por não haver evento de cruzamento.</param>
/// <param name="WithoutEvent">Cruzamentos incluídos no valor por diferença do acumulado, sem evento próprio recebido.</param>
/// <param name="Unplaced">Parte de <c>WithoutEvent</c> sem hora conhecida: entra no valor, mas não na série.</param>
/// <param name="IntervalsChecked">Resumos por minuto comparados com os cruzamentos recebidos.</param>
/// <param name="IntervalsDiverging">Resumos com quantidade diferente dos cruzamentos recebidos.</param>
public sealed record CountingDetails(DateTime SinceUtc, bool FromIntervals, long WithoutEvent, long Unplaced, int IntervalsChecked, int IntervalsDiverging);
