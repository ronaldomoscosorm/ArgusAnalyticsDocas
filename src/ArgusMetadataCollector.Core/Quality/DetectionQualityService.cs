using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;

namespace RMTecnologia.ArgusMetadataCollector.Core.Quality;

/// <summary>Checagens de qualidade da detecção das docas, a partir dos eventos gravados no banco local.</summary>
public interface IDetectionQualityService
{
    /// <summary>Analisa o período. Sem datas, as últimas <c>DetectionQuality:DefaultHours</c> horas.</summary>
    /// <exception cref="ArgumentException">Período inválido.</exception>
    Task<DetectionQualityReport> AnalyzeAsync(DateTime? fromUtc, DateTime? toUtc, string? dockCode, CancellationToken cancellationToken = default);
}

/// <inheritdoc />
public class DetectionQualityService : IDetectionQualityService
{
    private readonly IDockStayService _stays;
    private readonly DetectionQualitySettings _settings;
    private readonly TimeProvider _time;

    public DetectionQualityService(IDockStayService stays, IOptions<DetectionQualitySettings> settings, TimeProvider time)
    {
        _stays = stays ?? throw new ArgumentNullException(nameof(stays));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public async Task<DetectionQualityReport> AnalyzeAsync(DateTime? fromUtc, DateTime? toUtc, string? dockCode,
        CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var to = toUtc ?? now;
        var from = fromUtc ?? to.AddHours(-Math.Clamp(_settings.DefaultHours, 1, 24 * 31));
        // Até agora: a permanência em andamento entra com a duração até este instante.
        var query = new DockStayQuery(null, dockCode, from, to, AsOfUtc: toUtc is null || to >= now.AddMinutes(-1) ? now : null);

        var report = await _stays.ComputeAsync(query, cancellationToken);
        var samples = await _stays.LoadSamplesAsync(query, report.Parameters.CountItemName, cancellationToken);
        var docks = samples.Select(dock =>
            {
                var stays = report.Stays.Where(s => s.CameraId == dock.CameraId
                    && string.Equals(s.DockCode, dock.DockCode, StringComparison.OrdinalIgnoreCase)).ToList();
                var discarded = report.Docks.FirstOrDefault(d => d.CameraId == dock.CameraId
                    && string.Equals(d.DockCode, dock.DockCode, StringComparison.OrdinalIgnoreCase))?.Discarded ?? 0;
                return DetectionQualityAnalyzer.Analyze(dock, stays, discarded, report.Parameters, _settings);
            })
            .OrderByDescending(d => d.Severity).ThenBy(d => d.DockCode, StringComparer.OrdinalIgnoreCase).ToList();

        return new DetectionQualityReport(from, to, report.Parameters.GapToleranceSeconds, report.Parameters.MinimumDurationSeconds,
            docks.Count == 0 ? QualitySeverity.Ok : docks.Max(d => d.Severity), docks);
    }
}
