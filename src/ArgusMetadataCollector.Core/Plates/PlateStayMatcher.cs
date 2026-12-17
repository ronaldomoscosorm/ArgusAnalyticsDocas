using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Plates;

/// <summary>Liga placas lidas numa doca às permanências da doca.</summary>
/// <remarks>
/// Regra (a mesma da view <c>v_dock_stay_plates</c> do Supabase). O início da busca é a entrada menos a janela, mas nunca antes da saída da
/// permanência anterior da mesma doca. Vale a leitura mais recente da doca entre o início da busca e a entrada; sem ela, a primeira leitura
/// depois da entrada, até a janela e até a saída. As docas são comparadas sem diferenciar maiúsculas.
/// </remarks>
public static class PlateStayMatcher
{
    public static IReadOnlyDictionary<StayKey, StayPlate> Match(IReadOnlyList<DockStay> stays, IReadOnlyList<PlateRead> reads, int windowSeconds)
    {
        ArgumentNullException.ThrowIfNull(stays);
        ArgumentNullException.ThrowIfNull(reads);
        var window = TimeSpan.FromSeconds(Math.Max(0, windowSeconds));
        var result = new Dictionary<StayKey, StayPlate>();
        var byDock = reads.Where(r => r.DockCode is not null)
            .GroupBy(r => r.DockCode!.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.OrderBy(r => r.TimeUtc).ThenBy(r => r.Id).ToList());

        foreach (var dock in stays.GroupBy(s => s.DockCode.ToUpperInvariant()))
        {
            if (!byDock.TryGetValue(dock.Key, out var dockReads))
                continue;
            DateTime? previousEnd = null;
            foreach (var stay in dock.OrderBy(s => s.StartUtc))
            {
                var windowStart = stay.StartUtc - window;
                var afterPrevious = previousEnd;
                previousEnd = stay.EndUtc;

                bool After(PlateRead r) => r.TimeUtc >= windowStart && (afterPrevious is null || r.TimeUtc > afterPrevious);
                var chosen = dockReads.LastOrDefault(r => After(r) && r.TimeUtc <= stay.StartUtc)
                    ?? dockReads.FirstOrDefault(r => r.TimeUtc > stay.StartUtc && r.TimeUtc <= stay.StartUtc + window && r.TimeUtc <= stay.EndUtc);
                if (chosen is null)
                    continue;
                var distinct = dockReads.Where(r => After(r) && r.TimeUtc <= stay.EndUtc).Select(r => r.PlateNormalized).Distinct().Count();
                result[new StayKey(stay.CameraId, stay.DockCode, stay.StartUtc)] = new StayPlate(chosen.Plate, chosen.TimeUtc, chosen.Id, Math.Max(1, distinct));
            }
        }
        return result;
    }
}
