using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Events;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <inheritdoc />
public partial class DockMappingService : IDockMappingService
{
    [GeneratedRegex(@"Device\d+Scenario(?<scenario>\d+|ANY)")]
    private static partial Regex ScenarioInTopic();

    private readonly CollectorDbContext _db;
    private readonly IEventDiscoveryService _discovery;
    private readonly TimeProvider _time;
    private readonly ILogger<DockMappingService> _logger;

    public DockMappingService(CollectorDbContext db, IEventDiscoveryService discovery, TimeProvider time, ILogger<DockMappingService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DockMapping>> ListAsync(int? cameraId, CancellationToken cancellationToken = default)
    {
        var query = _db.DockMappings.AsNoTracking();
        if (cameraId is { } id)
            query = query.Where(x => x.CameraId == id);
        return await query.OrderBy(x => x.CameraId).ThenBy(x => x.ScenarioKey).ThenByDescending(x => x.ValidFromUtc).ToListAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<DockMapping> CreateAsync(int cameraId, string scenarioKey, string dockCode, DateTime validFromUtc, DateTime? validToUtc,
        CancellationToken cancellationToken = default)
    {
        scenarioKey = (scenarioKey ?? string.Empty).Trim();
        dockCode = (dockCode ?? string.Empty).Trim();
        if (scenarioKey.Equals("ANY", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("ScenarioANY é condição agregada de todos os cenários e não identifica uma doca.");
        if (!int.TryParse(scenarioKey, out var number) || number < 1 || scenarioKey != number.ToString())
            throw new ArgumentException($"Cenário inválido: '{scenarioKey}'. Use o número do cenário no tópico (DeviceXScenarioN).");
        if (dockCode.Length is 0 or > 50)
            throw new ArgumentException("Informe a doca (até 50 caracteres).");
        if (validToUtc is { } end && end <= validFromUtc)
            throw new ArgumentException("O fim da vigência deve ser posterior ao início.");
        var kind = await _db.Cameras.Where(x => x.Id == cameraId).Select(x => (DeviceKind?)x.Kind).FirstOrDefaultAsync(cancellationToken)
            ?? throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");
        if (kind == DeviceKind.Signal)
            throw new BusinessRuleException("Este aparelho é um sinalizador: não tem cenários. Ligue-o à doca na tela Sinalizadores.");

        if (validToUtc is null && ScenarioTypes.IsCounting(await LatestScenarioTypeAsync(cameraId, scenarioKey, cancellationToken)))
            throw new BusinessRuleException(
                $"O cenário {scenarioKey} é uma contagem de cruzamentos: o total é acumulado e não indica doca ocupada. Acompanhe-o em Analíticos.");

        var overlapping = await _db.DockMappings.AsNoTracking()
            .Where(x => x.CameraId == cameraId && x.ScenarioKey == scenarioKey)
            .Where(x => x.ValidToUtc == null || x.ValidToUtc > validFromUtc)
            .Where(x => validToUtc == null || x.ValidFromUtc < validToUtc)
            .FirstOrDefaultAsync(cancellationToken);
        if (overlapping is not null)
            throw new BusinessRuleException(
                $"O cenário {scenarioKey} já está vinculado à doca {overlapping.DockCode} nesse período (vínculo {overlapping.Id}). Encerre-o antes de criar outro.");

        var mapping = new DockMapping
        {
            CameraId = cameraId,
            ScenarioKey = scenarioKey,
            DockCode = dockCode,
            ValidFromUtc = validFromUtc,
            ValidToUtc = validToUtc
        };
        _db.DockMappings.Add(mapping);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Vínculo {MappingId}: câmera {CameraId} cenário {Scenario} → doca {Dock} a partir de {From:o} até {To:o}",
            mapping.Id, cameraId, scenarioKey, dockCode, validFromUtc, validToUtc);
        return mapping;
    }

    /// <inheritdoc />
    public async Task<DockMapping> EndAsync(int mappingId, DateTime validToUtc, CancellationToken cancellationToken = default)
    {
        var mapping = await _db.DockMappings.SingleOrDefaultAsync(x => x.Id == mappingId, cancellationToken)
            ?? throw new KeyNotFoundException($"Vínculo {mappingId} não encontrado.");
        if (mapping.ValidToUtc is not null)
            throw new BusinessRuleException($"O vínculo {mappingId} já foi encerrado.");
        if (validToUtc <= mapping.ValidFromUtc)
            throw new ArgumentException("O fim da vigência deve ser posterior ao início.");

        mapping.ValidToUtc = validToUtc;
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogInformation("Vínculo {MappingId} encerrado em {To:o}", mappingId, validToUtc);
        return mapping;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(int mappingId, CancellationToken cancellationToken = default)
    {
        var mapping = await _db.DockMappings.SingleOrDefaultAsync(x => x.Id == mappingId, cancellationToken)
            ?? throw new KeyNotFoundException($"Vínculo {mappingId} não encontrado.");
        _db.DockMappings.Remove(mapping);
        await _db.SaveChangesAsync(cancellationToken);
        _logger.LogWarning("Vínculo {MappingId} excluído: câmera {CameraId} cenário {Scenario} → doca {Dock}",
            mappingId, mapping.CameraId, mapping.ScenarioKey, mapping.DockCode);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<KnownScenario>> ListScenariosAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        if (!await _db.Cameras.AnyAsync(x => x.Id == cameraId, cancellationToken))
            throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");

        var seen = await _db.MetadataEvents.AsNoTracking()
            .Where(x => x.CameraId == cameraId && x.ScenarioKey != null)
            .GroupBy(x => x.ScenarioKey!)
            .Select(g => new { Key = g.Key, Count = g.LongCount(), Last = g.Max(x => x.ReceivedAtUtc) })
            .ToListAsync(cancellationToken);

        var declared = new Dictionary<string, List<string>>();
        var declarations = await _discovery.GetLatestAsync(cameraId, cancellationToken);
        foreach (var d in declarations?.Declarations ?? Array.Empty<EventDeclaration>())
        {
            var match = ScenarioInTopic().Match(d.Topic);
            if (!match.Success)
                continue;
            var key = match.Groups["scenario"].Value;
            if (!declared.TryGetValue(key, out var names))
                declared[key] = names = new List<string>();
            if (d.NiceName is { Length: > 0 } name && !names.Contains(name))
                names.Add(name);
        }

        var types = new Dictionary<string, string?>();
        foreach (var s in seen)
            types[s.Key] = await LatestScenarioTypeAsync(cameraId, s.Key, cancellationToken);

        var now = _time.GetUtcNow().UtcDateTime;
        var resolver = await CreateResolverAsync(new[] { cameraId }, cancellationToken);
        return seen.Select(s => s.Key).Union(declared.Keys)
            .OrderBy(k => k == "ANY" ? int.MaxValue : int.TryParse(k, out var n) ? n : int.MaxValue - 1)
            .Select(k =>
            {
                var s = seen.FirstOrDefault(x => x.Key == k);
                return new KnownScenario(k, declared.GetValueOrDefault(k) ?? new List<string>(), s?.Count ?? 0, s?.Last,
                    k != "ANY" && !ScenarioTypes.IsCounting(types.GetValueOrDefault(k)), resolver.Resolve(cameraId, k, now), types.GetValueOrDefault(k));
            })
            .ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DockInfo>> ListDocksAsync(CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var mappings = await _db.DockMappings.AsNoTracking().ToListAsync(cancellationToken);
        var docks = await _db.Docks.AsNoTracking().ToDictionaryAsync(x => x.Code, cancellationToken);
        return mappings.GroupBy(m => m.DockCode.ToUpperInvariant())
            .Select(g => Info(g.Key, g, docks.GetValueOrDefault(g.Key), now))
            .OrderBy(x => x.DockCode, StringComparer.Ordinal)
            .ToList();
    }

    /// <inheritdoc />
    public async Task<DockInfo> SetDockEnabledAsync(string dockCode, bool enabled, CancellationToken cancellationToken = default)
    {
        var code = (dockCode ?? string.Empty).Trim().ToUpperInvariant();
        var mappings = (await _db.DockMappings.AsNoTracking().ToListAsync(cancellationToken))
            .Where(m => m.DockCode.Equals(code, StringComparison.OrdinalIgnoreCase)).ToList();
        if (code.Length == 0 || mappings.Count == 0)
            throw new KeyNotFoundException($"Doca '{dockCode}' não encontrada nos vínculos.");

        var now = _time.GetUtcNow().UtcDateTime;
        var dock = await _db.Docks.SingleOrDefaultAsync(x => x.Code == code, cancellationToken);
        if (dock is null)
            _db.Docks.Add(dock = new Dock { Code = code });
        if (dock.Enabled != enabled || dock.UpdatedAtUtc == default)
        {
            dock.Enabled = enabled;
            dock.UpdatedAtUtc = now;
            await _db.SaveChangesAsync(cancellationToken);
            _logger.LogWarning("Doca {Dock} {State}", code, enabled ? "ativada" : "desativada");
        }
        return Info(code, mappings, dock, now);
    }

    /// <inheritdoc />
    public async Task<IReadOnlySet<string>> DisabledDockCodesAsync(CancellationToken cancellationToken = default) =>
        (await _db.Docks.AsNoTracking().Where(x => !x.Enabled).Select(x => x.Code).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    private Task<string?> LatestScenarioTypeAsync(int cameraId, string scenarioKey, CancellationToken cancellationToken) =>
        _db.MetadataEvents.AsNoTracking()
            .Where(e => e.CameraId == cameraId && e.ScenarioKey == scenarioKey
                && e.Items.Any(i => i.Group == MessageItemGroup.Data && i.Name == ScenarioTypes.ItemName))
            .OrderByDescending(e => e.ReceivedAtUtc).ThenByDescending(e => e.Id)
            .Select(e => e.Items.Where(i => i.Group == MessageItemGroup.Data && i.Name == ScenarioTypes.ItemName).Select(i => i.Value).FirstOrDefault())
            .FirstOrDefaultAsync(cancellationToken);

    private static DockInfo Info(string code, IEnumerable<DockMapping> mappings, Dock? dock, DateTime now)
    {
        var active = mappings.Where(m => m.ValidFromUtc <= now && (m.ValidToUtc is null || now < m.ValidToUtc)).ToList();
        return new DockInfo(code, dock?.Enabled ?? true, active.Count,
            active.OrderBy(m => m.CameraId).ThenBy(m => m.ScenarioKey).Select(m => $"{m.CameraId}:{m.ScenarioKey}").ToList(), dock?.UpdatedAtUtc);
    }

    /// <inheritdoc />
    public async Task<DockResolver> CreateResolverAsync(IEnumerable<int> cameraIds, CancellationToken cancellationToken = default)
    {
        var ids = cameraIds.Distinct().ToList();
        if (ids.Count == 0)
            return new DockResolver(Array.Empty<DockMapping>());
        var mappings = await _db.DockMappings.AsNoTracking().Where(x => ids.Contains(x.CameraId)).ToListAsync(cancellationToken);
        return new DockResolver(mappings);
    }
}
