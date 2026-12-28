using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Replication;

/// <summary>A partir de quando as permanências de uma doca são substituídas na réplica.</summary>
public sealed record DockReplaceFrom(int CameraId, string DockCode, DateTime FromUtc);

/// <summary>Permanências a gravar em um ciclo da réplica.</summary>
/// <param name="FromUtc">Início da substituição nas docas fora de <paramref name="Docks"/>.</param>
/// <param name="Docks">Docas com permanência em andamento no início da janela: a substituição começa na entrada dela.</param>
public sealed record ReplicaStayBatch(DateTime FromUtc, IReadOnlyList<DockReplaceFrom> Docks, IReadOnlyList<DockStay> Stays, DockStayParameters Parameters);

/// <summary>Define o que recalcular das permanências a cada ciclo da réplica.</summary>
/// <remarks>
/// Calcular só a janela recente perde o estado da doca no início dela: a permanência em andamento reapareceria com outra entrada na
/// primeira queda de detecção, e a original deixaria de ser atualizada. Por isso o resultado do último ciclo é guardado e cada doca
/// ocupada no início da janela é recalculada desde a entrada. Sem resultado anterior (início do serviço ou vínculos alterados),
/// o cálculo cobre <see cref="BootstrapDays"/> dias uma vez.
/// </remarks>
public sealed class ReplicaStayTracker
{
    /// <summary>Permanência em andamento há mais tempo que isto, no início do serviço, não tem a entrada localizada.</summary>
    internal const int BootstrapDays = 7;

    private const int MaxLookbackDays = 30;

    /// <summary>Folga para diferença entre o relógio da câmera e o horário de recebimento.</summary>
    private static readonly TimeSpan ClockMargin = TimeSpan.FromHours(1);

    private static readonly TimeSpan LastRunMargin = TimeSpan.FromMinutes(10);

    private string? _mappingsKey;
    private IReadOnlyList<DockStay> _last = Array.Empty<DockStay>();

    /// <summary>Calcula o ciclo. O resultado só vira referência do próximo depois de <see cref="Commit"/>.</summary>
    /// <param name="lastSuccessUtc">Último envio concluído: depois de uma parada maior que a janela, o cálculo recua até ele.</param>
    public async Task<ReplicaStayBatch> ComputeAsync(IDockStayService stays, IReadOnlyList<DockMapping> mappings, DockStaySettings settings,
        TimeSpan window, DateTime? lastSuccessUtc, DateTime now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(stays);
        ArgumentNullException.ThrowIfNull(mappings);
        ArgumentNullException.ThrowIfNull(settings);

        var oldest = now.AddDays(-MaxLookbackDays);
        var from = now - window;
        if (lastSuccessUtc - LastRunMargin < from)
            from = lastSuccessUtc.Value - LastRunMargin;
        if (from < oldest)
            from = oldest;

        var bootstrap = _mappingsKey != KeyOf(mappings);
        var start = bootstrap && now.AddDays(-BootstrapDays) < from ? now.AddDays(-BootstrapDays) : from;
        var report = await stays.ComputeAsync(new DockStayQuery(null, null, start, now.AddMinutes(1), AsOfUtc: now), cancellationToken);
        var stableFrom = from.AddSeconds(Math.Max(settings.MaxSilenceSeconds, report.Parameters.GapToleranceSeconds));

        var computed = report.Stays.ToList();
        var docks = new List<DockReplaceFrom>();
        var tolerance = TimeSpan.FromSeconds(report.Parameters.GapToleranceSeconds);
        // Recalculadas desde a entrada: as em andamento no início da janela no ciclo anterior e, no cálculo da janela, as que começam antes do trecho
        // estável ou na primeira leitura dela (entrada incerta). Sem os eventos de antes da janela, um relance logo antes da entrada não parece isolado
        // e vira a entrada; quando ele saía da janela, a permanência sumia por alguns segundos e voltava com outra entrada (D05 em 27/12/2026, 14:49).
        var edge = bootstrap ? Enumerable.Empty<DockStay>() : report.Stays.Where(x => x.StartUncertain || x.StartUtc < stableFrom);
        foreach (var dock in (bootstrap ? report.Stays : _last.Where(x => x.StartUtc < stableFrom).Concat(edge))
                     .Where(x => x.EndUtc >= from)
                     .GroupBy(x => (x.CameraId, x.DockCode)))
        {
            var entry = dock.Min(x => x.StartUtc);
            if (!bootstrap)
            {
                var since = entry - ClockMargin < oldest ? oldest : entry - ClockMargin;
                var full = await stays.ComputeAsync(
                    new DockStayQuery(dock.Key.CameraId, dock.Key.DockCode, since, now.AddMinutes(1), AsOfUtc: now), cancellationToken);
                // A entrada verdadeira é a da permanência do cálculo completo que contém a vista (ou começa até a tolerância depois dela: o relance
                // isolado sai). Nenhuma: a entrada já foi excluída pela retenção, e a linha gravada fica em vez de ser trocada por um pedaço.
                if (full.Stays.Where(x => x.EndUtc >= entry && x.StartUtc <= entry + tolerance).MinBy(x => x.StartUtc) is not { } real)
                    continue;
                entry = real.StartUtc;
                computed.RemoveAll(x => x.CameraId == dock.Key.CameraId && x.DockCode == dock.Key.DockCode);
                computed.AddRange(full.Stays);
            }
            docks.Add(new DockReplaceFrom(dock.Key.CameraId, dock.Key.DockCode, entry));
        }

        var replaceFrom = docks.ToDictionary(x => (x.CameraId, x.DockCode), x => x.FromUtc);
        // Sem os eventos anteriores à janela, a entrada pareceria incerta; vale o que já se sabia dela.
        var certain = bootstrap ? new() : _last.Where(x => !x.StartUncertain).Select(x => (x.CameraId, x.DockCode, x.StartUtc)).ToHashSet();
        var result = computed
            .Where(x => x.StartUtc >= replaceFrom.GetValueOrDefault((x.CameraId, x.DockCode), stableFrom))
            .Select(x => x.StartUncertain && certain.Contains((x.CameraId, x.DockCode, x.StartUtc)) ? x with { StartUncertain = false } : x)
            .OrderBy(x => x.StartUtc).ThenBy(x => x.DockCode, StringComparer.Ordinal)
            .ToList();
        return new ReplicaStayBatch(stableFrom, docks, result, report.Parameters);
    }

    /// <summary>Guarda o resultado gravado como referência do próximo ciclo.</summary>
    public void Commit(ReplicaStayBatch batch, IReadOnlyList<DockMapping> mappings)
    {
        ArgumentNullException.ThrowIfNull(batch);
        _last = batch.Stays;
        _mappingsKey = KeyOf(mappings);
    }

    private static string KeyOf(IReadOnlyList<DockMapping> mappings) => string.Join('|', mappings.OrderBy(m => m.Id)
        .Select(m => $"{m.Id};{m.CameraId};{m.ScenarioKey};{m.DockCode};{m.ValidFromUtc.Ticks};{m.ValidToUtc?.Ticks}"));
}
