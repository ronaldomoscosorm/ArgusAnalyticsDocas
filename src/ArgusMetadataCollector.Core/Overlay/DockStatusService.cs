using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <summary>Situação de uma doca agora.</summary>
/// <param name="HasData">Falso sem vínculo vigente, sem coleta ou com os dados interrompidos.</param>
/// <param name="Enabled">Falso quando desativada pelo usuário.</param>
/// <param name="Level">Faixa atingida; nula = livre.</param>
/// <param name="Elapsed">Tempo desde a entrada; nulo = livre.</param>
/// <param name="OpenSinceUtc">Desde quando há veículo na área, mesmo abaixo da primeira faixa, quando a doca ainda aparece livre.</param>
/// <param name="EmptySinceUtc">Com a doca ocupada, desde quando a câmera não detecta o veículo; nulo com ele detectado.</param>
public sealed record DockNow(bool HasData, bool Enabled, string? Level, TimeSpan? Elapsed, DateTime? EmptySinceUtc = null, DateTime? OpenSinceUtc = null)
{
    public static readonly DockNow NoData = new(false, true, null, null);
}

/// <summary>Situação atual das docas para o overlay, com o mesmo cálculo das permanências.</summary>
public interface IDockStatusService
{
    /// <summary>Situação por código de doca (maiúsculas). Chamadas simultâneas esperam a anterior terminar.</summary>
    /// <param name="onlineCameras">Câmeras com a coleta ativa.</param>
    Task<IReadOnlyDictionary<string, DockNow>> GetAsync(IReadOnlySet<int> onlineCameras, CancellationToken cancellationToken = default);
}

/// <summary>Último cálculo das docas. O tempo decorrido avança entre um cálculo e outro.</summary>
public sealed class DockStatusCache
{
    /// <summary>Instância própria: localiza a entrada de permanências mais longas que a janela.</summary>
    internal ReplicaStayTracker Tracker { get; set; } = new();

    internal DateTime? ComputedAtUtc { get; set; }

    /// <summary>Depois de uma pausa maior que a janela, o cálculo recua até aqui.</summary>
    internal DateTime? LastSuccessUtc { get; set; }
    internal IReadOnlyList<DockMapping> Mappings { get; set; } = Array.Empty<DockMapping>();
    internal IReadOnlySet<string> Disabled { get; set; } = new HashSet<string>();
    internal IReadOnlySet<(int CameraId, string Scenario)> Recent { get; set; } = new HashSet<(int, string)>();
    internal IReadOnlyList<DockStay> Stays { get; set; } = Array.Empty<DockStay>();

    /// <summary>Permanências interrompidas depois das quais a doca já foi lida de novo, vazia.</summary>
    internal IReadOnlySet<DockStay> Resolved { get; set; } = new HashSet<DockStay>();
    internal bool Failing { get; set; }

    /// <summary>Overlay e sinalizadores consultam em ciclos independentes; um cálculo por vez.</summary>
    internal SemaphoreSlim Gate { get; } = new(1, 1);
}

/// <inheritdoc />
public class DockStatusService : IDockStatusService
{
    private static readonly TimeSpan RecomputeInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly CollectorDbContext _db;
    private readonly IDockStayService _stays;
    private readonly IDockMappingService _docks;
    private readonly DockStatusCache _cache;
    private readonly DockStaySettings _settings;
    private readonly TimeProvider _time;
    private readonly ILogger<DockStatusService> _logger;

    public DockStatusService(CollectorDbContext db, IDockStayService stays, IDockMappingService docks, DockStatusCache cache,
        IOptions<DockStaySettings> settings, TimeProvider time, ILogger<DockStatusService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _stays = stays ?? throw new ArgumentNullException(nameof(stays));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyDictionary<string, DockNow>> GetAsync(IReadOnlySet<int> onlineCameras, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onlineCameras);
        await _cache.Gate.WaitAsync(cancellationToken);
        try
        {
            var now = _time.GetUtcNow().UtcDateTime;
            if (_cache.ComputedAtUtc is not { } computed || now - computed >= RecomputeInterval || now < computed)
                await RecomputeAsync(now, cancellationToken);

            var levels = _settings.Levels.Length > 0 ? _settings.Levels : DockStaySettings.DefaultLevels;
            return _cache.Mappings
                .Where(m => m.ValidFromUtc <= now && (m.ValidToUtc is null || now < m.ValidToUtc))
                .GroupBy(m => m.DockCode.ToUpperInvariant())
                .ToDictionary(g => g.Key, g => StatusOf(g.Key, g.ToList(), onlineCameras, levels, now));
        }
        finally
        {
            _cache.Gate.Release();
        }
    }

    private DockNow StatusOf(string code, List<DockMapping> mappings, IReadOnlySet<int> online, IEnumerable<DockStayLevel> levels, DateTime now)
    {
        if (_cache.Disabled.Contains(code))
            return DockNow.NoData with { Enabled = false };
        var live = mappings.Where(m => online.Contains(m.CameraId) && _cache.Recent.Contains((m.CameraId, m.ScenarioKey)))
            .Select(m => m.CameraId).ToHashSet();
        var last = _cache.Stays
            .Where(s => live.Contains(s.CameraId) && string.Equals(s.DockCode, code, StringComparison.OrdinalIgnoreCase))
            .GroupBy(s => s.CameraId).Select(g => g.MaxBy(s => s.StartUtc)!).ToList();

        if (last.Where(s => s.End == DockStayEnd.Open).MinBy(s => s.StartUtc) is { } open)
        {
            var elapsed = now - open.StartUtc;
            // Abaixo da primeira faixa a doca ainda é livre, como no painel.
            return DockStayCalculator.LevelOf(elapsed.TotalSeconds, levels) is { } level
                ? new DockNow(true, true, level, elapsed, open.EmptySinceUtc, open.StartUtc)
                : new DockNow(true, true, null, null, null, open.StartUtc);
        }
        // Depois de uma interrupção com a doca ocupada, só uma nova leitura diz se o veículo saiu.
        var known = live.Any(id => last.All(s => s.CameraId != id || s.End != DockStayEnd.Interrupted || _cache.Resolved.Contains(s)));
        return known ? new DockNow(true, true, null, null) : DockNow.NoData;
    }

    private async Task RecomputeAsync(DateTime now, CancellationToken cancellationToken)
    {
        _cache.ComputedAtUtc = now;
        try
        {
            var mappings = await _docks.ListAsync(null, cancellationToken);
            var stays = Array.Empty<DockStay>() as IReadOnlyList<DockStay>;
            if (mappings.Count > 0)
            {
                var batch = await _cache.Tracker.ComputeAsync(_stays, mappings, _settings, Window, _cache.LastSuccessUtc, now, cancellationToken);
                _cache.Tracker.Commit(batch, mappings);
                stays = batch.Stays;
            }
            var resolved = new HashSet<DockStay>();
            foreach (var stay in stays.GroupBy(s => (s.CameraId, s.DockCode)).Select(g => g.MaxBy(s => s.StartUtc)!).Where(s => s.End == DockStayEnd.Interrupted))
            {
                var keys = mappings.Where(m => m.CameraId == stay.CameraId && m.DockCode.Equals(stay.DockCode, StringComparison.OrdinalIgnoreCase)
                    && (m.ValidToUtc is null || m.ValidToUtc > now)).Select(m => m.ScenarioKey).ToList();
                if (await _db.MetadataEvents.AsNoTracking().AnyAsync(e => e.CameraId == stay.CameraId && e.ScenarioKey != null && keys.Contains(e.ScenarioKey)
                        && e.CameraTimeUtc > stay.EndUtc && e.AnalyticsEventType == "" && e.Operation != PropertyOperation.Initialized, cancellationToken))
                    resolved.Add(stay);
            }

            var since = now.AddSeconds(-_settings.MaxSilenceSeconds);
            var recent = await _db.MetadataEvents.AsNoTracking()
                .Where(e => e.ReceivedAtUtc >= since && e.CameraId != null && e.ScenarioKey != null && e.CaptureSessionId != null)
                .Select(e => new { e.CameraId, e.ScenarioKey }).Distinct().ToListAsync(cancellationToken);

            _cache.Mappings = mappings;
            _cache.Stays = stays;
            _cache.Recent = recent.Select(r => (r.CameraId!.Value, r.ScenarioKey!)).ToHashSet();
            _cache.Disabled = await _docks.DisabledDockCodesAsync(cancellationToken);
            _cache.Resolved = resolved;
            _cache.LastSuccessUtc = now;
            _cache.Failing = false;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            if (!_cache.Failing)
                _logger.LogError(ex, "Falha ao calcular a situação das docas para o overlay; as docas aparecem sem dados até normalizar");
            _cache.Failing = true;
            _cache.Recent = new HashSet<(int, string)>();
        }
        catch (OperationCanceledException)
        {
            _cache.ComputedAtUtc = null;
            throw;
        }
    }
}
