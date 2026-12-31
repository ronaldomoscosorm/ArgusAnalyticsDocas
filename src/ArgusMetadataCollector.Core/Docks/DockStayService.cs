using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Export;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models;

namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <inheritdoc />
public class DockStayService : IDockStayService
{
    private const int MaxPeriodDays = 31;
    private const int MaxToleranceSeconds = 600;

    private static readonly string[] CsvHeader =
    {
        "camera_id", "dock_code", "start_utc", "start_brt", "end_utc", "end_brt", "duration_seconds", "duration", "level",
        "end_status", "start_uncertain", "drops_merged", "longest_drop_seconds", "gap_tolerance_seconds", "minimum_duration_seconds"
    };

    private readonly CollectorDbContext _db;
    private readonly IDockMappingService _docks;
    private readonly DockStaySettings _settings;
    private readonly ILogger<DockStayService> _logger;
    private readonly ThresholdPolarityCache _polarity;

    /// <summary>Evento de limite de um cenário de ocupação (<c>active</c> liga e desliga conforme a contagem).</summary>
    private const string ThresholdEvent = "Threshold";

    /// <summary>Dias de eventos usados para aprender o sentido do limite de cada cenário.</summary>
    private const int PolarityHistoryDays = 3;

    public DockStayService(CollectorDbContext db, IDockMappingService docks, IOptions<DockStaySettings> settings, ILogger<DockStayService> logger,
        ThresholdPolarityCache polarity)
    {
        _polarity = polarity ?? throw new ArgumentNullException(nameof(polarity));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<DockStayReport> ComputeAsync(DockStayQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.ToUtc <= query.FromUtc)
            throw new ArgumentException("O fim do período deve ser posterior ao início.");
        if (query.ToUtc - query.FromUtc > TimeSpan.FromDays(MaxPeriodDays))
            throw new ArgumentException($"Período máximo: {MaxPeriodDays} dias.");
        var tolerance = query.GapToleranceSeconds ?? _settings.GapToleranceSeconds;
        var minimum = query.MinimumDurationSeconds ?? _settings.MinimumDurationSeconds;
        if (tolerance is < 0 or > MaxToleranceSeconds)
            throw new ArgumentException($"Tolerância deve estar entre 0 e {MaxToleranceSeconds} segundos.");
        if (minimum is < 0 or > 86400)
            throw new ArgumentException("Duração mínima deve estar entre 0 e 86400 segundos.");

        var parameters = new DockStayParameters(tolerance, minimum, _settings.MaxSilenceSeconds, _settings.CountItemName,
            (_settings.Levels.Length > 0 ? _settings.Levels : DockStaySettings.DefaultLevels).OrderBy(l => l.FromSeconds).ToList(),
            _settings.IsolatedMaxSeconds, _settings.IsolatedGapSeconds, _settings.IsolatedClusterSeconds, _settings.ProofReachSeconds,
            _settings.VacantGlanceSeconds, _settings.VacancyEndsStay);
        var dockFilter = string.IsNullOrWhiteSpace(query.DockCode) ? null : query.DockCode.Trim();

        var summaries = new List<DockStaySummary>();
        var stays = new List<DockStay>();
        var proofs = (await _db.DockPresenceProofs.AsNoTracking().Where(p => p.AtUtc >= query.FromUtc && p.AtUtc < query.ToUtc)
                .Select(p => new { p.DockCode, p.AtUtc }).ToListAsync(cancellationToken))
            .ToLookup(p => p.DockCode, p => p.AtUtc, StringComparer.OrdinalIgnoreCase);
        var vacancies = (await _db.DockVacancyProofs.AsNoTracking().Where(p => p.AtUtc >= query.FromUtc && p.AtUtc < query.ToUtc)
                .Select(p => new { p.DockCode, p.AtUtc }).ToListAsync(cancellationToken))
            .ToLookup(p => p.DockCode, p => p.AtUtc, StringComparer.OrdinalIgnoreCase);
        foreach (var dock in await LoadSamplesAsync(query, parameters.CountItemName, cancellationToken))
        {
            var result = DockStayCalculator.Compute(dock.CameraId, dock.DockCode, dock.Samples, parameters, query.AsOfUtc, proofs[dock.DockCode].ToList(),
                vacancies[dock.DockCode].ToList());
            stays.AddRange(result.Stays);
            summaries.Add(new DockStaySummary(dock.CameraId, dock.DockCode, dock.Scenarios,
                dock.Samples.Count(s => s.Count is not null), dock.IgnoredSamples, result.Stays.Count, result.Discarded,
                result.Stays.Sum(s => s.DurationSeconds),
                dock.Samples.Count == 0 ? null : dock.Samples.Min(s => s.TimeUtc), dock.Samples.Count == 0 ? null : dock.Samples.Max(s => s.TimeUtc)));
        }

        // O acompanhamento em tempo real repete o cálculo a cada poucos segundos.
        _logger.Log(query.AsOfUtc is null ? LogLevel.Information : LogLevel.Debug, "Permanências de {From:o} a {To:o} (câmera {CameraId}, doca {Dock}, tolerância {Tolerance}s, mínimo {Minimum}s): {Stays} em {Docks} doca(s)",
            query.FromUtc, query.ToUtc, query.CameraId, query.DockCode, tolerance, minimum, stays.Count, summaries.Count);
        return new DockStayReport(query.FromUtc, query.ToUtc, parameters,
            summaries.OrderBy(s => s.CameraId).ThenBy(s => s.DockCode).ToList(),
            stays.OrderBy(s => s.StartUtc).ThenBy(s => s.DockCode).ToList());
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DockSamples>> LoadSamplesAsync(DockStayQuery query, string? countItemName = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        var countItem = countItemName ?? _settings.CountItemName;
        var dockFilter = string.IsNullOrWhiteSpace(query.DockCode) ? null : query.DockCode.Trim();
        var mappings = (await _docks.ListAsync(query.CameraId, cancellationToken))
            .Where(m => m.ValidFromUtc < query.ToUtc && (m.ValidToUtc is null || m.ValidToUtc > query.FromUtc))
            .Where(m => dockFilter is null || string.Equals(m.DockCode, dockFilter, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var resolver = new DockResolver(mappings);

        var docks = new List<DockSamples>();
        foreach (var camera in mappings.GroupBy(m => m.CameraId))
        {
            var keys = camera.Select(m => m.ScenarioKey).Distinct().ToList();
            var events = await _db.MetadataEvents.AsNoTracking()
                .Where(e => e.CameraId == camera.Key && e.ReceivedAtUtc >= query.FromUtc && e.ReceivedAtUtc < query.ToUtc
                    && e.ScenarioKey != null && keys.Contains(e.ScenarioKey)
                    // Initialized repete o estado atual com o horário da última mudança, que pode ser de dias antes: só o do limite é lido, à parte
                    // (ThresholdStateFilter), e não vira leitura.
                    && (e.Operation != PropertyOperation.Initialized || e.AnalyticsEventType == ThresholdEvent)
                    && e.AnalyticsEventType != ScenarioTypes.PassthroughEvent)
                .Select(e => new
                {
                    e.ScenarioKey,
                    Time = e.CameraTimeUtc ?? e.ReceivedAtUtc,
                    e.ReceivedAtUtc,
                    e.Operation,
                    e.AnalyticsEventType,
                    Active = e.Items.Where(i => i.Group == MessageItemGroup.Data && i.Name == "active").Select(i => i.Value).FirstOrDefault(),
                    ScenarioType = e.Items.Where(i => i.Group == MessageItemGroup.Data && i.Name == ScenarioTypes.ItemName)
                        .Select(i => i.Value).FirstOrDefault(),
                    Count = e.Items.Where(i => i.Group == MessageItemGroup.Data && i.Name == countItem)
                        .Select(i => i.Value).FirstOrDefault()
                })
                .ToListAsync(cancellationToken);

            var check = _settings.ThresholdCheckSeconds > 0;
            var polarity = new Dictionary<string, bool>();
            if (check)
                foreach (var key in keys)
                    if (await ActiveMeansEmptyAsync(camera.Key, key, query.ToUtc, cancellationToken) is { } inverse)
                        polarity[key] = inverse;

            foreach (var dock in camera.GroupBy(m => m.DockCode, StringComparer.OrdinalIgnoreCase))
            {
                var samples = new List<DockSample>();
                var thresholds = new List<ThresholdReading>();
                var ignored = 0;
                foreach (var e in events)
                {
                    if (ScenarioTypes.IsCounting(e.ScenarioType))
                        continue;
                    if (!string.Equals(resolver.Resolve(camera.Key, e.ScenarioKey, e.Time), dock.Key, StringComparison.OrdinalIgnoreCase))
                        continue;
                    var initialized = e.Operation == PropertyOperation.Initialized;
                    if (e.AnalyticsEventType == ThresholdEvent && e.Active is "0" or "1")
                        thresholds.Add(new ThresholdReading(e.Time, e.ReceivedAtUtc, e.ScenarioKey!, e.Active == "1", initialized));
                    if (initialized)
                        continue;
                    int? count = null;
                    if (string.IsNullOrEmpty(e.AnalyticsEventType))
                    {
                        if (int.TryParse(e.Count, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
                            count = parsed;
                        else
                            ignored++;
                    }
                    samples.Add(new DockSample(e.Time, e.ScenarioKey!, count));
                }
                IReadOnlyList<DockSample> checkedSamples = samples;
                if (polarity.Count > 0 && thresholds.Count > 0)
                {
                    checkedSamples = ThresholdStateFilter.Apply(samples, thresholds, polarity, TimeSpan.FromSeconds(_settings.ThresholdCheckSeconds),
                        TimeSpan.FromSeconds(_settings.MaxSilenceSeconds), out var corrections, out var bridges);
                    if (corrections + bridges > 0)
                        _logger.LogDebug("Doca {Dock}: limite do cenário corrigiu {Corrections} contagem(ns) parada(s) e manteve {Bridges} reconexão(ões)",
                            dock.Key, corrections, bridges);
                }
                docks.Add(new DockSamples(camera.Key, dock.Key, dock.Select(m => m.ScenarioKey).Distinct().OrderBy(k => k).ToList(), checkedSamples, ignored));
            }
        }
        return docks;
    }

    /// <summary>
    /// Sentido do limite do cenário (<see cref="ThresholdStateFilter.ActiveMeansEmpty"/>), aprendido nos três dias até <paramref name="untilUtc"/> e
    /// guardado por uma hora.
    /// </summary>
    private async Task<bool?> ActiveMeansEmptyAsync(int cameraId, string scenarioKey, DateTime untilUtc, CancellationToken cancellationToken)
    {
        if (_polarity.TryGet(cameraId, scenarioKey, out var cached))
            return cached;
        var from = untilUtc.AddDays(-PolarityHistoryDays);
        var countItem = _settings.CountItemName;
        var history = await _db.MetadataEvents.AsNoTracking()
            .Where(e => e.CameraId == cameraId && e.ScenarioKey == scenarioKey && e.ReceivedAtUtc >= from && e.ReceivedAtUtc < untilUtc
                && e.Operation != PropertyOperation.Initialized && (e.AnalyticsEventType == "" || e.AnalyticsEventType == null || e.AnalyticsEventType == ThresholdEvent))
            .Select(e => new
            {
                Time = e.CameraTimeUtc ?? e.ReceivedAtUtc,
                e.ReceivedAtUtc,
                e.AnalyticsEventType,
                Count = e.Items.Where(i => i.Group == MessageItemGroup.Data && i.Name == countItem).Select(i => i.Value).FirstOrDefault(),
                Active = e.Items.Where(i => i.Group == MessageItemGroup.Data && i.Name == "active").Select(i => i.Value).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        var counts = history.Where(e => e.AnalyticsEventType != ThresholdEvent)
            .Select(e => int.TryParse(e.Count, NumberStyles.None, CultureInfo.InvariantCulture, out var c) ? new DockSample(e.Time, scenarioKey, c) : default)
            .Where(s => s != default).ToList();
        var thresholds = history.Where(e => e.AnalyticsEventType == ThresholdEvent && e.Active is "0" or "1")
            .Select(e => new ThresholdReading(e.Time, e.ReceivedAtUtc, scenarioKey, e.Active == "1", false)).ToList();
        var value = ThresholdStateFilter.ActiveMeansEmpty(counts, thresholds);
        _polarity.Set(cameraId, scenarioKey, value);
        _logger.LogInformation("Câmera {Camera}, cenário {Scenario}: limite {Meaning} ({Thresholds} mudança(s) do limite em {Days} dias)", cameraId, scenarioKey,
            value switch { true => "ativo = vaga vazia", false => "ativo = vaga ocupada", null => "sem sentido definido; não é usado" },
            thresholds.Count, PolarityHistoryDays);
        return value;
    }

    /// <inheritdoc />
    public async Task WriteCsvAsync(DockStayReport report, Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(output);
        await using var writer = new StreamWriter(output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true), leaveOpen: true);
        await writer.WriteLineAsync(string.Join(';', CsvHeader));
        foreach (var s in report.Stays)
        {
            string?[] values =
            {
                s.CameraId.ToString(CultureInfo.InvariantCulture), s.DockCode, Iso(s.StartUtc), Local(s.StartUtc), Iso(s.EndUtc), Local(s.EndUtc),
                s.DurationSeconds.ToString("0.0", CultureInfo.InvariantCulture), Hms(s.DurationSeconds), s.Level, s.End.ToString(),
                s.StartUncertain ? "true" : "false", s.DropsMerged.ToString(CultureInfo.InvariantCulture),
                s.LongestDropSeconds.ToString("0.0", CultureInfo.InvariantCulture),
                report.Parameters.GapToleranceSeconds.ToString(CultureInfo.InvariantCulture),
                report.Parameters.MinimumDurationSeconds.ToString(CultureInfo.InvariantCulture)
            };
            await writer.WriteLineAsync(string.Join(';', values.Select(ExportService.CsvField)));
        }
        await writer.FlushAsync(cancellationToken);
    }

    private static string Iso(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string Local(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), BrazilTime.SaoPaulo).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Hms(double seconds)
    {
        var t = TimeSpan.FromSeconds(Math.Floor(seconds));
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }
}
