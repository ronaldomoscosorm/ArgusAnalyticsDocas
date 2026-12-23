using System.Globalization;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Helpers;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;

namespace RMTecnologia.ArgusMetadataCollector.Core.Photos;

/// <summary>Momento suspeito de troca de caminhão dentro de uma permanência.</summary>
/// <param name="FromUtc">Início do trecho suspeito; a foto de antes é a última até aqui.</param>
/// <param name="ToUtc">Fim do trecho; a foto de depois é a primeira a partir daqui.</param>
/// <param name="LongestGapSeconds">Maior vaga vazia no trecho (0 sem vazio relevante).</param>
/// <param name="Drops">Quedas a zero no trecho.</param>
/// <param name="TwoVehicles">A câmera contou 2 ou mais veículos no trecho.</param>
public sealed record StaySuspicion(DateTime FromUtc, DateTime ToUtc, double LongestGapSeconds, int Drops, bool TwoVehicles)
{
    /// <summary>Início e fim exatos do maior vazio; o trecho pode ser maior que ele. Nulos sem vazio longo.</summary>
    public DateTime? GapFromUtc { get; init; }
    public DateTime? GapToUtc { get; init; }

    /// <summary>Fotos já escolhidas para antes e depois; nulas usam as mais próximas do trecho.</summary>
    public long? BeforePhotoId { get; init; }
    public long? AfterPhotoId { get; init; }

    /// <summary>Ordem de importância: vazio longo pesa mais, depois as quedas e os 2 veículos.</summary>
    public double Score => LongestGapSeconds * 10 + Drops + (TwoVehicles ? 50 : 0);

    /// <summary>Texto em horário de Brasília, ex.: "09:30:10 · vaga vazia por 59 s, 28 quedas".</summary>
    public string Describe()
    {
        var parts = new List<string>();
        if (LongestGapSeconds >= 1)
            parts.Add($"vaga vazia por {Math.Round(LongestGapSeconds).ToString(CultureInfo.InvariantCulture)} s");
        if (Drops > 0)
            parts.Add($"{Drops} {(Drops == 1 ? "queda" : "quedas")}");
        if (TwoVehicles)
            parts.Add("2 veículos na área");
        return $"{StayPhotoAnalyzer.Clock(FromUtc)} · {string.Join(", ", parts)}";
    }
}

/// <summary>Uma foto candidata (id e horário).</summary>
public readonly record struct PhotoMoment(long Id, DateTime CapturedAtUtc);

/// <summary>Foto escolhida para ficar e por quê.</summary>
public readonly record struct PhotoChoice(long Id, StayPhotoKind Kind, string Note);

/// <summary>Regras das fotos de conferência: momentos suspeitos e escolha das fotos. Sem banco nem câmera, para testar isolado.</summary>
public static class StayPhotoAnalyzer
{
    internal static string Clock(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), BrazilTime.SaoPaulo).ToString("HH:mm:ss", CultureInfo.InvariantCulture);

    /// <summary>
    /// Momentos suspeitos entre <paramref name="startUtc"/> e <paramref name="endUtc"/>: vaga vazia por <see cref="StayPhotoSettings.SuspectGapSeconds"/>
    /// ou mais, janelas com <see cref="StayPhotoSettings.SuspectDropsPerWindow"/> quedas ou mais e contagem de 2 veículos. Trechos próximos (até 60 s)
    /// viram um só. Devolve no máximo <see cref="StayPhotoSettings.MaxSuspicions"/>, os mais fortes, em ordem de horário.
    /// </summary>
    public static IReadOnlyList<StaySuspicion> FindSuspicions(IEnumerable<DockSample> samples, DateTime startUtc, DateTime endUtc, StayPhotoSettings settings)
    {
        var counts = samples.Where(s => s.Count is not null && s.TimeUtc >= startUtc && s.TimeUtc <= endUtc)
            .OrderBy(s => s.TimeUtc).Select(s => (Time: s.TimeUtc, Count: s.Count!.Value)).ToList();
        var marks = new List<StaySuspicion>();

        // Vazios longos e quedas, a partir das mudanças de contagem.
        var drops = new List<DateTime>();
        for (var i = 0; i < counts.Count; i++)
        {
            var (time, count) = counts[i];
            var previous = i > 0 ? counts[i - 1].Count : (int?)null;
            if (count == 0 && previous is > 0)
            {
                drops.Add(time);
                var next = counts.Skip(i + 1).FirstOrDefault(c => c.Count > 0);
                var back = next.Time == default ? endUtc : next.Time;
                var gap = (back - time).TotalSeconds;
                if (gap >= Math.Max(1, settings.SuspectGapSeconds) && back < endUtc)
                    marks.Add(new StaySuspicion(time, back, gap, 1, false) { GapFromUtc = time, GapToUtc = back });
            }
            if (count >= 2)
                marks.Add(new StaySuspicion(time, time, 0, 0, true));
        }

        // Janelas com muitas quedas seguidas.
        var window = TimeSpan.FromMinutes(Math.Max(1, settings.SuspectWindowMinutes));
        var threshold = Math.Max(2, settings.SuspectDropsPerWindow);
        for (int first = 0, last = 0; first < drops.Count; first++)
        {
            while (last < drops.Count && drops[last] - drops[first] <= window)
                last++;
            if (last - first >= threshold)
                marks.Add(new StaySuspicion(drops[first], drops[last - 1], 0, last - first, false));
        }

        // Junta os trechos que se tocam ou ficam a até 60 s um do outro.
        var merged = new List<StaySuspicion>();
        foreach (var mark in marks.OrderBy(m => m.FromUtc))
        {
            if (merged.Count > 0 && mark.FromUtc <= merged[^1].ToUtc.AddSeconds(60))
            {
                var m = merged[^1];
                merged[^1] = new StaySuspicion(m.FromUtc, mark.ToUtc > m.ToUtc ? mark.ToUtc : m.ToUtc, Math.Max(m.LongestGapSeconds, mark.LongestGapSeconds),
                    0, m.TwoVehicles || mark.TwoVehicles)
                {
                    GapFromUtc = mark.LongestGapSeconds > m.LongestGapSeconds ? mark.GapFromUtc : m.GapFromUtc,
                    GapToUtc = mark.LongestGapSeconds > m.LongestGapSeconds ? mark.GapToUtc : m.GapToUtc,
                };
            }
            else
                merged.Add(mark with { Drops = 0 });
        }
        // As quedas de cada trecho são contadas de novo, sem repetir as das janelas sobrepostas.
        merged = merged.Select(m => m with { Drops = drops.Count(d => d >= m.FromUtc && d <= m.ToUtc) }).ToList();

        // Uma queda isolada curta não é suspeita: precisa de vazio longo, várias quedas ou 2 veículos.
        return merged.Where(m => m.LongestGapSeconds >= settings.SuspectGapSeconds || m.Drops >= threshold || m.TwoVehicles)
            .OrderByDescending(m => m.Score).Take(Math.Max(0, settings.MaxSuspicions)).OrderBy(m => m.FromUtc).ToList();
    }

    /// <summary>
    /// Fotos que ficam: a primeira a partir da entrada, a última até a saída e, para cada momento suspeito, a última antes e a primeira depois.
    /// As fotos tiradas depois da saída (durante a tolerância, com a vaga já vazia) nunca são a de saída.
    /// </summary>
    public static IReadOnlyList<PhotoChoice> Choose(IEnumerable<PhotoMoment> photos, DateTime startUtc, DateTime endUtc, IReadOnlyList<StaySuspicion> suspicions)
    {
        var list = photos.OrderBy(p => p.CapturedAtUtc).ThenBy(p => p.Id).ToList();
        var inside = list.Where(p => p.CapturedAtUtc <= endUtc).ToList();
        if (inside.Count == 0)
            return Array.Empty<PhotoChoice>();
        var chosen = new Dictionary<long, PhotoChoice>();
        void Keep(PhotoMoment? photo, StayPhotoKind kind, string note)
        {
            if (photo is { } p && !chosen.ContainsKey(p.Id))
                chosen[p.Id] = new PhotoChoice(p.Id, kind, note);
        }

        Keep(inside.Where(p => p.CapturedAtUtc >= startUtc).Cast<PhotoMoment?>().FirstOrDefault() ?? inside[0], StayPhotoKind.Entry, "Entrada");
        Keep(inside[^1], StayPhotoKind.Exit, "Saída");
        foreach (var s in suspicions)
        {
            Keep(s.BeforePhotoId is { } before ? inside.Where(p => p.Id == before).Cast<PhotoMoment?>().FirstOrDefault()
                : inside.Where(p => p.CapturedAtUtc <= s.FromUtc).Cast<PhotoMoment?>().LastOrDefault(), StayPhotoKind.Suspect, "Antes: " + s.Describe());
            Keep(s.AfterPhotoId is { } after ? inside.Where(p => p.Id == after).Cast<PhotoMoment?>().FirstOrDefault()
                : inside.Where(p => p.CapturedAtUtc >= s.ToUtc).Cast<PhotoMoment?>().FirstOrDefault(), StayPhotoKind.Suspect, "Depois: " + s.Describe());
        }
        return chosen.Values.OrderBy(c => list.First(p => p.Id == c.Id).CapturedAtUtc).ToList();
    }
}
