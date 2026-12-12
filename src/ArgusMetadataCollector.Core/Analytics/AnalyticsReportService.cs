using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Analytics;

/// <inheritdoc />
public class AnalyticsReportService : IAnalyticsReportService
{
    private const int MaxPeriodDays = 31;

    private readonly CollectorDbContext _db;
    private readonly DockStaySettings _settings;
    private readonly ILogger<AnalyticsReportService> _logger;

    public AnalyticsReportService(CollectorDbContext db, IOptions<DockStaySettings> settings, ILogger<AnalyticsReportService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<AnalyticsReport> ComputeAsync(AnalyticsQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ToUtc <= query.FromUtc)
            throw new ArgumentException("O fim do período deve ser posterior ao início.");
        if (query.ToUtc - query.FromUtc > TimeSpan.FromDays(MaxPeriodDays))
            throw new ArgumentException($"Período máximo: {MaxPeriodDays} dias.");

        var events = _db.MetadataEvents.AsNoTracking()
            .Where(e => e.Kind == MetadataEventKind.Notification && e.Topic != null
                && e.ReceivedAtUtc >= query.FromUtc && e.ReceivedAtUtc < query.ToUtc
                // Quadros SVG internos do Object Analytics: desenho da tela, não ocorrência de regra.
                && !e.Topic.Contains("xinternal_data"));
        if (query.CameraId is { } cameraId)
            events = events.Where(e => e.CameraId == cameraId);
        if (!query.IncludeSystemEvents)
            events = events.Where(e => e.ScenarioKey != null || e.Topic!.Contains("CameraApplicationPlatform/")
                || e.Topic.Contains("RuleEngine/") || e.Topic.Contains("VideoAnalytics/"));

        var calculator = new AnalyticsCalculator(query.FromUtc, query.ToUtc, _settings.MaxSilenceSeconds);
        var rows = events.OrderBy(e => e.CameraTimeUtc ?? e.ReceivedAtUtc).ThenBy(e => e.Id)
            .Select(e => new
            {
                e.CameraId, e.CaptureSessionId, e.CameraTimeUtc, e.ReceivedAtUtc, e.Topic, e.Operation, e.AnalyticsDevice, e.ScenarioKey, e.AnalyticsEventType,
                Items = e.Items.OrderBy(i => i.Ordinal).Select(i => new { i.Group, i.Name, i.Value, i.IsElementItem }).ToList()
            })
            .AsSingleQuery().AsAsyncEnumerable();
        long count = 0;
        await foreach (var e in rows.WithCancellation(cancellationToken))
        {
            count++;
            List<KeyValuePair<string, string?>> Group(MessageItemGroup group) =>
                e.Items.Where(i => i.Group == group && !i.IsElementItem).Select(i => KeyValuePair.Create(i.Name, i.Value)).ToList();
            calculator.Add(new AnalyticsSample(e.CameraId, e.CaptureSessionId, e.CameraTimeUtc ?? e.ReceivedAtUtc, e.Topic!, e.Operation,
                e.AnalyticsDevice, e.ScenarioKey, e.AnalyticsEventType, Group(MessageItemGroup.Source), Group(MessageItemGroup.Data)));
        }

        var report = calculator.Build();
        _logger.LogInformation("Analíticos de {From:o} a {To:o} (câmera {CameraId}): {Rules} regra(s) em {Events} evento(s)",
            query.FromUtc, query.ToUtc, query.CameraId, report.Rules.Count, count);
        return report;
    }
}
