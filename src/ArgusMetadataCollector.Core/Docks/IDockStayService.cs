namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <summary>Permanência de veículos por doca, calculada a partir dos eventos gravados e dos vínculos cenário → doca.</summary>
/// <remarks>
/// O cálculo é feito na consulta e nada é gravado: mudar vínculos ou parâmetros muda o resultado.
/// Só entram cenários vinculados à doca no horário de cada evento; sem vínculo, a doca não aparece.
/// </remarks>
public interface IDockStayService
{
    /// <summary>Calcula as permanências do período.</summary>
    /// <exception cref="ArgumentException">Período ou parâmetros inválidos.</exception>
    Task<DockStayReport> ComputeAsync(DockStayQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// Leituras de contagem de cada doca no período, como entram no cálculo: só cenários vinculados à doca no horário do evento.
    /// </summary>
    Task<IReadOnlyList<DockSamples>> LoadSamplesAsync(DockStayQuery query, string? countItemName = null, CancellationToken cancellationToken = default);

    /// <summary>CSV (UTF-8 com BOM, separador ";") com uma linha por permanência e os parâmetros usados.</summary>
    Task WriteCsvAsync(DockStayReport report, Stream output, CancellationToken cancellationToken = default);
}

/// <summary>Filtro do cálculo. Tolerância e duração mínima nulas usam o appsettings.json.</summary>
/// <remarks><c>AsOfUtc</c>: instante atual para acompanhamento em tempo real (ver <see cref="DockStayCalculator.Compute"/>); nulo nos relatórios.</remarks>
public sealed record DockStayQuery(int? CameraId, string? DockCode, DateTime FromUtc, DateTime ToUtc,
    int? GapToleranceSeconds = null, int? MinimumDurationSeconds = null, DateTime? AsOfUtc = null);

/// <summary>Resultado do cálculo.</summary>
public sealed record DockStayReport(DateTime FromUtc, DateTime ToUtc, DockStayParameters Parameters,
    IReadOnlyList<DockStaySummary> Docks, IReadOnlyList<DockStay> Stays);

/// <summary>Resumo de uma doca no período.</summary>
/// <param name="CameraId">Câmera.</param>
/// <param name="DockCode">Doca.</param>
/// <param name="Scenarios">Cenários vinculados à doca em algum momento do período.</param>
/// <param name="CountSamples">Leituras de contagem usadas.</param>
/// <param name="IgnoredSamples">Eventos de contagem sem o item de quantidade ou com valor inválido.</param>
/// <param name="Stays">Permanências consideradas.</param>
/// <param name="Discarded">Ocupações mais curtas que a duração mínima.</param>
/// <param name="OccupiedSeconds">Soma das durações das permanências consideradas.</param>
/// <param name="FirstDataUtc">Primeiro evento dos cenários da doca no período.</param>
/// <param name="LastDataUtc">Último evento dos cenários da doca no período.</param>
public sealed record DockStaySummary(int CameraId, string DockCode, IReadOnlyList<string> Scenarios, int CountSamples, int IgnoredSamples,
    int Stays, int Discarded, double OccupiedSeconds, DateTime? FirstDataUtc, DateTime? LastDataUtc);

/// <summary>Leituras de uma doca no período.</summary>
/// <param name="Scenarios">Cenários vinculados à doca em algum momento do período.</param>
/// <param name="IgnoredSamples">Eventos de contagem sem o item de quantidade ou com valor inválido.</param>
public sealed record DockSamples(int CameraId, string DockCode, IReadOnlyList<string> Scenarios, IReadOnlyList<DockSample> Samples, int IgnoredSamples);
