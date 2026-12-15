using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Capture;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Events;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Security;

namespace RMTecnologia.ArgusMetadataCollector.Core.Overlay;

/// <inheritdoc />
public partial class OverlayService : IOverlayService
{
    private const int RuleLookbackDays = 30;

    /// <summary>Resumo por minuto, enviado mesmo sem passagens.</summary>
    private const string IntervalEvent = "EventInterval";

    private readonly CollectorDbContext _db;
    private readonly IPeopleCountingService _counting;
    private readonly IDockStatusService _docks;
    private readonly ICredentialStore _credentials;
    private readonly ICaptureMonitor _monitor;
    private readonly IEventDiscoveryService _discovery;
    private readonly OverlayRuntime _runtime;
    private readonly OverlaySettings _settings;
    private readonly CaptureSettings _capture;
    private readonly TimeProvider _time;
    private readonly ILogger<OverlayService> _logger;

    public OverlayService(CollectorDbContext db, IPeopleCountingService counting, IDockStatusService docks, ICredentialStore credentials, ICaptureMonitor monitor,
        IEventDiscoveryService discovery, OverlayRuntime runtime, IOptions<OverlaySettings> settings, IOptions<CaptureSettings> capture, TimeProvider time, ILogger<OverlayService> logger)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _counting = counting ?? throw new ArgumentNullException(nameof(counting));
        _docks = docks ?? throw new ArgumentNullException(nameof(docks));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _discovery = discovery ?? throw new ArgumentNullException(nameof(discovery));
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _settings = settings?.Value ?? throw new ArgumentNullException(nameof(settings));
        _capture = capture?.Value ?? throw new ArgumentNullException(nameof(capture));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    private DateTime Now => _time.GetUtcNow().UtcDateTime;

    /// <inheritdoc />
    public async Task<OverlayOverview> GetAsync(CancellationToken cancellationToken = default)
    {
        var config = await _db.OverlayConfigurations.AsNoTracking().FirstOrDefaultAsync(cancellationToken) ?? new OverlayConfiguration();
        var cameras = await _db.Cameras.AsNoTracking().Where(c => c.Kind == DeviceKind.Camera).OrderBy(c => c.Name).ToListAsync(cancellationToken);
        var overlays = await _db.CameraOverlays.AsNoTracking().ToListAsync(cancellationToken);
        var counters = (await _db.PeopleCounters.AsNoTracking().OrderBy(c => c.Device).ThenBy(c => c.ScenarioKey).ToListAsync(cancellationToken))
            .ToLookup(c => c.CameraId);
        var online = await OnlineCamerasAsync(cancellationToken);
        var period = PeopleCounterMath.PeriodStart(Now, config.ResetMinutes, config.ManualResetUtc);

        // Com a função desligada a contagem não avança; um acumulado de outro dia não vale para hoje.
        long CountOf(PeopleCounter c) => c.PeriodStartUtc == period ? c.PeriodCount : 0;
        PeopleCount Sum(IEnumerable<PeopleCounter> list) => new(
            list.Where(c => c.Direction == CountingDirection.In).Sum(CountOf), list.Where(c => c.Direction == CountingDirection.Out).Sum(CountOf));

        OverlayView View(CameraOverlay overlay, bool hasRules)
        {
            var active = config.Enabled && overlay.Enabled && (hasRules || !OverlayText.UsesCounting(overlay.Template));
            var camera = _runtime.Cameras.GetValueOrDefault(overlay.CameraId);
            var sent = overlay.Id == 0 ? null : _runtime.Sent.GetValueOrDefault(overlay.Id);
            var relevant = active || overlay.AppliedText is not null;
            var error = relevant ? camera?.LastError : null;
            var state = error is not null ? OverlayState.Failed : !active ? OverlayState.Disabled : sent is null ? OverlayState.Pending : OverlayState.Updated;
            return new OverlayView(
                new OverlayOptions(overlay.Enabled, overlay.Template, overlay.Position, overlay.FontSize, overlay.TextColor, overlay.BackgroundColor, overlay.FirstSlot),
                state, active ? sent?.Text : null, sent?.AtUtc, error, error is null ? null : camera?.NextAttemptUtc);
        }

        var now = Now;
        var docks = (await _db.DockMappings.AsNoTracking().Where(m => m.ValidFromUtc <= now && (m.ValidToUtc == null || m.ValidToUtc > now))
                .Select(m => m.DockCode).ToListAsync(cancellationToken))
            .Select(c => c.ToUpperInvariant()).Distinct().OrderBy(c => c, StringComparer.Ordinal).ToList();
        var site = Sum(counters.SelectMany(g => g));
        var summary = overlays.FirstOrDefault(o => o.Kind == OverlayKind.Summary && o.Enabled);
        return new OverlayOverview(config.Enabled,
            TimeSpan.FromMinutes(config.ResetMinutes).ToString(@"hh\:mm", CultureInfo.InvariantCulture), period, site.Entries, site.Exits, site.Total,
            cameras.Select(c =>
            {
                var count = Sum(counters[c.Id]);
                return new OverlayCameraView(c.Id, c.Name, online.Contains(c.Id), count.Entries, count.Exits, count.Total,
                    counters[c.Id].Select(r => new CounterView(r.Device, r.ScenarioKey, r.Direction, CountOf(r), r.LastCrossingUtc)).ToList(),
                    View(overlays.FirstOrDefault(o => o.CameraId == c.Id && o.Kind == OverlayKind.Camera) ?? OverlayText.Default(c.Id, OverlayKind.Camera),
                        counters[c.Id].Any()));
            }).ToList(),
            summary?.CameraId, View(summary ?? OverlayText.Default(0, OverlayKind.Summary), counters.Count > 0), docks);
    }

    /// <inheritdoc />
    public async Task<OverlayOverview> UpdateAsync(bool enabled, string resetTime, CancellationToken cancellationToken = default)
    {
        if (!TimeOnly.TryParseExact(resetTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var reset))
            throw new ArgumentException("Informe o horário de reinício no formato HH:mm.");
        var minutes = reset.Hour * 60 + reset.Minute;
        await ChangeAsync(async () =>
        {
            var config = await _db.OverlayConfigurations.FirstOrDefaultAsync(cancellationToken);
            if (config is null)
                _db.OverlayConfigurations.Add(config = new OverlayConfiguration());
            if (config.ResetMinutes != minutes)
                foreach (var counter in await _db.PeopleCounters.ToListAsync(cancellationToken))
                    counter.PeriodStartUtc = null;
            config.Enabled = enabled;
            config.ResetMinutes = minutes;
            config.UpdatedAtUtc = Now;
        }, cancellationToken);
        _logger.LogWarning("Overlay {State}; contagem recomeça às {ResetTime}", enabled ? "ligado" : "desligado", resetTime);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<OverlayOverview> ResetAsync(CancellationToken cancellationToken = default)
    {
        await ChangeAsync(async () =>
        {
            var config = await _db.OverlayConfigurations.FirstOrDefaultAsync(cancellationToken);
            if (config is null)
                _db.OverlayConfigurations.Add(config = new OverlayConfiguration { UpdatedAtUtc = Now });
            config.ManualResetUtc = Now;
        }, cancellationToken);
        _logger.LogWarning("Contagem de pessoas do overlay zerada pelo usuário");
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<OverlayOverview> UpdateCameraAsync(int cameraId, OverlayOptions options, IReadOnlyList<CounterRule> rules,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(rules);
        foreach (var rule in rules)
        {
            if (rule.Device < 1 || !int.TryParse(rule.ScenarioKey, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                throw new ArgumentException($"Regra inválida: canal {rule.Device}, cenário '{rule.ScenarioKey}'. ANY é um agregado e não pode ser contado.");
            if (rule.Direction is not (CountingDirection.In or CountingDirection.Out))
                throw new ArgumentException($"Informe se o cenário {rule.ScenarioKey} conta entrada ou saída.");
        }
        if (rules.GroupBy(r => (r.Device, r.ScenarioKey)).Any(g => g.Count() > 1))
            throw new ArgumentException("A mesma regra foi informada mais de uma vez.");
        if (options.Enabled && rules.Count == 0 && OverlayText.UsesCounting(options.Template ?? string.Empty))
            throw new ArgumentException("O texto usa {entradas}, {saidas} ou {total}: escolha ao menos uma regra de entrada ou de saída, ou retire esses campos.");

        await RequireCameraAsync(cameraId, cancellationToken);
        await ChangeAsync(async () =>
        {
            await ApplyAsync(cameraId, OverlayKind.Camera, options, cancellationToken);
            var current = await _db.PeopleCounters.Where(c => c.CameraId == cameraId).ToListAsync(cancellationToken);
            foreach (var removed in current.Where(c => !rules.Any(r => r.Device == c.Device && r.ScenarioKey == c.ScenarioKey)))
                _db.PeopleCounters.Remove(removed);
            foreach (var rule in rules)
            {
                var counter = current.FirstOrDefault(c => c.Device == rule.Device && c.ScenarioKey == rule.ScenarioKey);
                if (counter is null)
                    _db.PeopleCounters.Add(counter = new PeopleCounter { CameraId = cameraId, Device = rule.Device, ScenarioKey = rule.ScenarioKey });
                counter.Direction = rule.Direction;
            }
        }, cancellationToken);
        _logger.LogInformation("Overlay da câmera {CameraId}: ativo={Enabled}, {Rules} regra(s) contada(s)", cameraId, options.Enabled, rules.Count);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<OverlayOverview> UpdateSummaryAsync(int? cameraId, OverlayOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (cameraId is { } id)
            await RequireCameraAsync(id, cancellationToken);
        await ChangeAsync(async () =>
        {
            foreach (var other in await _db.CameraOverlays.Where(o => o.Kind == OverlayKind.Summary && o.CameraId != cameraId).ToListAsync(cancellationToken))
                other.Enabled = false;
            if (cameraId is { } target)
                await ApplyAsync(target, OverlayKind.Summary, options with { Enabled = true }, cancellationToken);
        }, cancellationToken);
        _logger.LogInformation("Resumo do site na câmera {CameraId}", cameraId);
        return await GetAsync(cancellationToken);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CountingRuleOption>> ListRulesAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        await RequireCameraAsync(cameraId, cancellationToken);
        var since = Now.AddDays(-RuleLookbackDays);
        var published = _db.MetadataEvents.AsNoTracking().Where(e => e.CameraId == cameraId && e.ReceivedAtUtc >= since
            && e.ScenarioKey != null && e.ScenarioKey != "ANY" && (e.AnalyticsEventType == "" || e.AnalyticsEventType == IntervalEvent));
        var seen = await published.GroupBy(e => new { e.AnalyticsDevice, e.ScenarioKey })
            .Select(g => new { g.Key.AnalyticsDevice, g.Key.ScenarioKey, LastSeen = g.Max(e => e.ReceivedAtUtc) })
            .ToListAsync(cancellationToken);

        var options = new Dictionary<(int Device, string Scenario), CountingRuleOption>();
        foreach (var s in seen)
        {
            var items = await published
                .Where(e => e.AnalyticsDevice == s.AnalyticsDevice && e.ScenarioKey == s.ScenarioKey
                    && e.Items.Any(i => i.Group == MessageItemGroup.Data && i.Name == ScenarioTypes.ItemName))
                .OrderByDescending(e => e.ReceivedAtUtc).ThenByDescending(e => e.Id)
                .Select(e => e.Items.Where(i => i.Name == ScenarioTypes.ItemName || i.Name == "scenario").Select(i => new { i.Name, i.Value }).ToList())
                .FirstOrDefaultAsync(cancellationToken);
            var type = items?.FirstOrDefault(i => i.Name == ScenarioTypes.ItemName)?.Value;
            var name = items?.FirstOrDefault(i => i.Name == "scenario")?.Value;
            var device = s.AnalyticsDevice ?? 1;
            options[(device, s.ScenarioKey!)] = new CountingRuleOption(device, s.ScenarioKey!, name, s.LastSeen, type,
                type is null || ScenarioTypes.IsCounting(type), AnalyticsCalculator.DirectionOf(name));
        }

        foreach (var declaration in (await _discovery.GetLatestAsync(cameraId, cancellationToken))?.Declarations ?? Array.Empty<EventDeclaration>())
        {
            var match = DeclaredScenario().Match(declaration.Topic);
            if (!match.Success)
                continue;
            var key = (int.Parse(match.Groups["device"].Value, CultureInfo.InvariantCulture), match.Groups["scenario"].Value);
            // "Object Analytics: Entrada" → "Entrada".
            var name = declaration.NiceName?.Split(':', 2)[^1].Trim();
            if (!options.TryGetValue(key, out var known))
                options[key] = new CountingRuleOption(key.Item1, key.Item2, name, null, null, true, AnalyticsCalculator.DirectionOf(name));
            else if (string.IsNullOrEmpty(known.Name))
                options[key] = known with { Name = name, SuggestedDirection = AnalyticsCalculator.DirectionOf(name) };
        }
        return options.Values.OrderByDescending(r => r.Countable).ThenBy(r => r.Device)
            .ThenBy(r => r.ScenarioKey.Length).ThenBy(r => r.ScenarioKey, StringComparer.Ordinal)
            .ToList();
    }

    [GeneratedRegex(@"ObjectAnalytics/Device(?<device>\d+)Scenario(?<scenario>\d+)$")]
    private static partial Regex DeclaredScenario();

    /// <inheritdoc />
    public async Task<string> TestAsync(int cameraId, CancellationToken cancellationToken = default)
    {
        await RequireCameraAsync(cameraId, cancellationToken);
        int texts;
        bool active;
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var client = await ClientAsync(cameraId, cancellationToken);
            texts = (await client.ListAsync(cancellationToken)).Count;
            active = await _db.OverlayConfigurations.AnyAsync(c => c.Enabled, cancellationToken)
                && (await _db.CameraOverlays.AsNoTracking().Where(o => o.CameraId == cameraId && o.Enabled).ToListAsync(cancellationToken)) is { Count: > 0 } enabled
                && (enabled.Any(o => !OverlayText.UsesCounting(o.Template)) || await _db.PeopleCounters.AnyAsync(cancellationToken));
            _runtime.Cameras.TryRemove(cameraId, out _);
        }
        finally
        {
            _runtime.Gate.Release();
        }
        if (!active)
            return $"A câmera respondeu ({texts} texto(s) no vídeo). Nada foi escrito: o overlay está desligado para ela.";

        await RunOnceAsync(cancellationToken);
        return _runtime.Cameras.GetValueOrDefault(cameraId)?.LastError is { } error
            ? throw new OverlayException(error)
            : "A câmera aceitou a atualização do overlay. Confira o texto no vídeo.";
    }

    /// <inheritdoc />
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            var config = await _db.OverlayConfigurations.AsNoTracking().FirstOrDefaultAsync(cancellationToken);
            if (config is null)
                return;
            var overlays = await _db.CameraOverlays.Where(o => o.AppliedText != null || o.Enabled).ToListAsync(cancellationToken);
            if (!config.Enabled && overlays.All(o => o.AppliedText is null))
                return;

            var counts = config.Enabled
                ? await _counting.UpdateAsync(config.ResetMinutes, config.ManualResetUtc, cancellationToken)
                : new Dictionary<int, PeopleCount>();
            var online = await OnlineCamerasAsync(cancellationToken);
            var docks = config.Enabled && overlays.Any(o => o.Enabled && OverlayText.DocksOf(o.Template).Count > 0)
                ? await _docks.GetAsync(online, cancellationToken)
                : new Dictionary<string, DockNow>();

            var work = new List<CameraWork>();
            foreach (var group in overlays.GroupBy(o => o.CameraId))
            {
                var desired = new Dictionary<CameraOverlay, IReadOnlyDictionary<int, string>>();
                foreach (var overlay in group.Where(o => o.Enabled && config.Enabled))
                    if (ValuesOf(overlay, counts, docks, online) is { } values)
                        desired[overlay] = values;
                var state = _runtime.Cameras.GetOrAdd(group.Key, _ => new OverlayRuntime.CameraState());
                var item = new CameraWork(group.Key, group.ToList(), desired, state);
                if (!IsDue(item))
                    continue;
                try
                {
                    item.Client = await ClientAsync(group.Key, cancellationToken);
                    work.Add(item);
                }
                catch (OverlayException ex)
                {
                    Fail(item, ex);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogError(ex, "Overlay da câmera {CameraId}: credencial ou certificado inválido", group.Key);
                    Fail(item, new OverlayException("Não foi possível usar a credencial ou o certificado da câmera; cadastre-os de novo.", ex, needsAttention: true));
                }
            }
            if (work.Count == 0)
                return;

            try
            {
                await Parallel.ForEachAsync(work,
                    new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, _settings.MaxConcurrentCameras), CancellationToken = cancellationToken },
                    async (item, ct) =>
                    {
                        try
                        {
                            await SyncAsync(item, ct);
                            Succeed(item);
                        }
                        catch (OverlayException ex)
                        {
                            Fail(item, ex);
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            _logger.LogError(ex, "Falha inesperada no overlay da câmera {CameraId}", item.CameraId);
                            Fail(item, new OverlayException("Falha inesperada; veja o log do serviço.", ex));
                        }
                    });
            }
            finally
            {
                // Grava os identificadores criados mesmo ao encerrar, para não duplicar o texto depois.
                await _db.SaveChangesAsync(CancellationToken.None);
            }
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    /// <summary>Valores a enviar; nulo quando o texto usa a contagem e nenhuma regra foi escolhida.</summary>
    private IReadOnlyDictionary<int, string>? ValuesOf(CameraOverlay overlay, IReadOnlyDictionary<int, PeopleCount> counts,
        IReadOnlyDictionary<string, DockNow> docks, IReadOnlySet<int> online)
    {
        if (!OverlayText.UsesCounting(overlay.Template))
            return OverlayText.ValuesOf(overlay, null, partial: false, allowNegative: false, docks, _settings);
        if (overlay.Kind == OverlayKind.Camera)
            return counts.TryGetValue(overlay.CameraId, out var own)
                ? OverlayText.ValuesOf(overlay, online.Contains(overlay.CameraId) ? own : null, partial: false, allowNegative: counts.Count > 1, docks, _settings)
                : null;
        if (counts.Count == 0)
            return null;
        var live = counts.Keys.Count(online.Contains);
        var sum = new PeopleCount(counts.Values.Sum(c => c.Entries), counts.Values.Sum(c => c.Exits));
        return OverlayText.ValuesOf(overlay, live == 0 ? null : sum, partial: live < counts.Count, allowNegative: false, docks, _settings);
    }

    private bool IsDue(CameraWork item)
    {
        if (item.State.NextAttemptUtc > Now || (item.Desired.Count == 0 && item.Overlays.All(o => o.AppliedText is null)))
            return false;
        return item.State.Failures > 0 || NeedsVerification(item)
            || item.Overlays.Any(o => !item.Desired.ContainsKey(o) && o.AppliedText is not null)
            || item.Desired.Any(d => d.Key.AppliedLayout != OverlayText.LayoutOf(d.Key).Serialize() || Changes(d.Key, d.Value).Any());
    }

    private bool NeedsVerification(CameraWork item) => item.Desired.Count > 0
        && (item.State.VerifiedAtUtc is not { } verified || Now - verified >= TimeSpan.FromSeconds(Math.Max(5, _settings.RefreshIntervalSeconds)));

    private IEnumerable<KeyValuePair<int, string>> Changes(CameraOverlay overlay, IReadOnlyDictionary<int, string> values)
    {
        var sent = _runtime.Sent.GetValueOrDefault(overlay.Id)?.Values;
        return values.Where(v => sent is null || !sent.TryGetValue(v.Key, out var old) || old != v.Value);
    }

    private async Task SyncAsync(CameraWork item, CancellationToken cancellationToken)
    {
        var client = item.Client!;
        var verify = NeedsVerification(item) || item.State.Failures > 0
            || item.Overlays.Any(o => !item.Desired.ContainsKey(o) && o.AppliedText is not null)
            || item.Desired.Keys.Any(o => o.AppliedLayout != OverlayText.LayoutOf(o).Serialize());
        if (verify)
            await ReconcileAsync(item, client, cancellationToken);

        foreach (var (overlay, values) in item.Desired)
        {
            foreach (var (slot, value) in verify ? values.ToList() : Changes(overlay, values).ToList())
                await client.SetSlotAsync(slot, value, cancellationToken);
            _runtime.Sent[overlay.Id] = new OverlayRuntime.OverlaySent(values, OverlayText.Render(overlay, values), Now);
        }
        if (verify)
            item.State.VerifiedAtUtc = Now;
    }

    /// <summary>Cria, ajusta e remove só os textos do coletor; os demais textos da câmera não são tocados.</summary>
    private async Task ReconcileAsync(CameraWork item, AxisOverlayClient client, CancellationToken cancellationToken)
    {
        var existing = (await client.ListAsync(cancellationToken)).ToList();
        var mine = new Dictionary<CameraOverlay, AxisTextOverlay>();
        foreach (var overlay in item.Overlays)
        {
            // O identificador muda quando a câmera reinicia; o texto com os slots é o que identifica o overlay.
            var layoutText = OverlayLayout.Parse(overlay.AppliedLayout)?.Text ?? OverlayText.LayoutOf(overlay).Text;
            if (overlay.AppliedText is null && !OverlayText.IsDistinctive(layoutText))
                continue;
            var candidates = existing.Where(e => !mine.ContainsValue(e)
                && (OverlayText.Same(e.Text, overlay.AppliedText ?? layoutText) || OverlayText.IsRenderingOf(e.Text, layoutText, _settings))).ToList();
            if ((candidates.FirstOrDefault(e => e.Identity == overlay.Identity) ?? candidates.FirstOrDefault()) is { } found)
                mine[overlay] = found;
        }

        var others = existing.Where(e => !mine.ContainsValue(e)).ToList();
        foreach (var overlay in item.Overlays.Where(o => !item.Desired.ContainsKey(o)))
        {
            if (overlay.AppliedText is not null && mine.TryGetValue(overlay, out var found))
            {
                await client.RemoveAsync(found.Identity, cancellationToken);
                _logger.LogInformation("Overlay {Kind} removido da câmera {CameraId}", overlay.Kind, item.CameraId);
            }
            Forget(overlay);
        }

        foreach (var (overlay, values) in item.Desired)
        {
            if (others.FirstOrDefault(o => OverlayText.UsesAnySlot(o.Text, values.Keys)) is { } conflict)
                throw new OverlayException($"O texto {conflict.Identity} da câmera, que não é do coletor, já usa um dos slots {OverlayText.SlotRange(overlay)}. "
                    + "Escolha outro slot inicial.", needsAttention: true);

            var layout = OverlayText.LayoutOf(overlay);
            var serialized = layout.Serialize();
            mine.TryGetValue(overlay, out var found);
            if (found is not null && overlay.AppliedLayout == serialized)
            {
                overlay.Identity = found.Identity;
                continue;
            }
            // setText não volta ao tamanho de fonte padrão; nesse caso o texto é recriado.
            if (found is not null && layout.FontSize is null && OverlayLayout.Parse(overlay.AppliedLayout)?.FontSize is not null)
            {
                await client.RemoveAsync(found.Identity, cancellationToken);
                Forget(overlay);
                found = null;
            }

            var identity = found?.Identity ?? await client.AddTextAsync(layout, cancellationToken);
            overlay.Identity = identity;
            overlay.AppliedText = layout.Text;
            if (found is not null)
                await client.SetTextAsync(identity, layout, cancellationToken);
            overlay.AppliedLayout = serialized;
            if ((await client.ListAsync(cancellationToken)).FirstOrDefault(e => e.Identity == identity) is { Text.Length: > 0 } stored)
                overlay.AppliedText = stored.Text;
            _logger.LogInformation("Overlay {Kind} {Action} na câmera {CameraId} (texto {Identity})", overlay.Kind,
                found is null ? "criado" : "ajustado", item.CameraId, identity);
        }
    }

    private void Forget(CameraOverlay overlay)
    {
        overlay.Identity = null;
        overlay.AppliedText = null;
        overlay.AppliedLayout = null;
        _runtime.Sent.TryRemove(overlay.Id, out _);
    }

    private void Succeed(CameraWork item)
    {
        if (item.State.LastError is not null)
            _logger.LogInformation("Overlay da câmera {CameraId} voltou a ser atualizado", item.CameraId);
        item.State.Failures = 0;
        item.State.LastError = null;
        item.State.NextAttemptUtc = null;
    }

    private void Fail(CameraWork item, OverlayException ex)
    {
        item.State.Failures++;
        var max = Math.Max(2, _settings.MaxRetryDelaySeconds);
        var delay = ex.NeedsAttention ? max : Math.Min(max, Math.Pow(2, Math.Min(item.State.Failures, 10)));
        item.State.NextAttemptUtc = Now.AddSeconds(delay);
        if (item.State.LastError != ex.Message)
            _logger.LogWarning("Overlay da câmera {CameraId} não atualizado: {Error}", item.CameraId, ex.Message);
        item.State.LastError = ex.Message;
    }

    private async Task<AxisOverlayClient> ClientAsync(int cameraId, CancellationToken cancellationToken)
    {
        var camera = await _db.Cameras.AsNoTracking().SingleAsync(c => c.Id == cameraId, cancellationToken);
        var changedAt = await _db.CameraCredentials.AsNoTracking().Where(c => c.CameraId == cameraId).Select(c => (DateTime?)c.UpdatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken)
            ?? throw new OverlayException("Câmera sem credencial cadastrada.", needsAttention: true);
        var fingerprint = $"{camera.Host}|{camera.HttpsPort}|{camera.IgnoreCertificateValidation}|{changedAt.Ticks}|{camera.TrustedCertificatePem}";
        if (_runtime.Client(cameraId, fingerprint) is { } client)
            return client;
        var credential = await _credentials.GetAsync(cameraId, cancellationToken)
            ?? throw new OverlayException("Câmera sem credencial cadastrada.", needsAttention: true);
        return _runtime.Replace(cameraId, fingerprint,
            new AxisOverlayClient(camera, credential, _capture, TimeSpan.FromSeconds(Math.Max(1, _settings.RequestTimeoutSeconds))));
    }

    /// <summary>
    /// Câmeras com a coleta conectada, ou desconectada há menos que <see cref="OverlaySettings.StaleAfterSeconds"/>.
    /// Linha sem passagens não publica nada: a falta de eventos, com a conexão ativa, não é falta de dados.
    /// </summary>
    private async Task<IReadOnlySet<int>> OnlineCamerasAsync(CancellationToken cancellationToken)
    {
        var limit = Now.AddSeconds(-Math.Max(1, _settings.StaleAfterSeconds));
        var sessions = await _db.CaptureSessions.AsNoTracking().Where(s => s.State == CaptureSessionState.Running)
            .Select(s => new { s.Id, s.CameraId }).ToListAsync(cancellationToken);
        return sessions.Where(s => _monitor.Get(s.Id) is { } live && (live.Connected || live.LastVerifiedAtUtc > limit || live.LastDocumentAtUtc > limit))
            .Select(s => s.CameraId).ToHashSet();
    }

    private async Task RequireCameraAsync(int cameraId, CancellationToken cancellationToken)
    {
        if (!await _db.Cameras.AnyAsync(c => c.Id == cameraId, cancellationToken))
            throw new KeyNotFoundException($"Câmera {cameraId} não encontrada.");
    }

    private async Task ApplyAsync(int cameraId, OverlayKind kind, OverlayOptions options, CancellationToken cancellationToken)
    {
        var existing = await _db.CameraOverlays.Where(o => o.CameraId == cameraId).ToListAsync(cancellationToken);
        var overlay = existing.FirstOrDefault(o => o.Kind == kind);
        var isNew = overlay is null;
        overlay ??= new CameraOverlay { CameraId = cameraId, Kind = kind };
        overlay.Enabled = options.Enabled;
        overlay.Template = OverlayText.Canonical((options.Template ?? string.Empty).Replace("\r", string.Empty).Trim());
        overlay.Position = options.Position;
        overlay.FontSize = options.FontSize;
        overlay.TextColor = options.TextColor;
        overlay.BackgroundColor = options.BackgroundColor;
        overlay.FirstSlot = options.FirstSlot;
        overlay.UpdatedAtUtc = Now;
        OverlayText.Validate(overlay);
        if (overlay.Enabled && OverlayText.DocksOf(overlay.Template) is { Count: > 0 } docks)
        {
            var known = (await _db.DockMappings.AsNoTracking().Select(m => m.DockCode).Distinct().ToListAsync(cancellationToken)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (docks.FirstOrDefault(d => !known.Contains(d)) is { } unknown)
                throw new ArgumentException($"A doca {unknown} não tem cenário vinculado. Cadastre o vínculo na tela Docas.");
        }
        if (overlay.Enabled && existing.FirstOrDefault(o => o.Kind != kind && o.Enabled) is { } other)
        {
            if (OverlayText.SlotsOverlap(overlay, other))
                throw new BusinessRuleException($"A câmera já usa os slots {OverlayText.SlotRange(other)} no outro texto. Escolha outro slot inicial.");
            if (overlay.Position == other.Position)
                throw new BusinessRuleException("O texto da câmera e o resumo do site não podem ficar na mesma posição da mesma câmera.");
        }
        if (isNew)
            _db.CameraOverlays.Add(overlay);
    }

    /// <summary>Grava uma alteração sem concorrer com o ciclo e libera nova tentativa imediata.</summary>
    private async Task ChangeAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        await _runtime.Gate.WaitAsync(cancellationToken);
        try
        {
            await change();
            await _db.SaveChangesAsync(cancellationToken);
            foreach (var state in _runtime.Cameras.Values)
                state.NextAttemptUtc = null;
        }
        finally
        {
            _runtime.Gate.Release();
        }
    }

    private sealed record CameraWork(int CameraId, IReadOnlyList<CameraOverlay> Overlays,
        Dictionary<CameraOverlay, IReadOnlyDictionary<int, string>> Desired, OverlayRuntime.CameraState State)
    {
        public AxisOverlayClient? Client { get; set; }
    }
}
