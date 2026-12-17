using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;

namespace RMTecnologia.ArgusMetadataCollector.Core.Quality;

/// <summary>Gravidade de um achado.</summary>
public enum QualitySeverity
{
    Ok = 0,
    Warning = 1,
    Alert = 2
}

/// <summary>Um achado sobre a detecção de uma doca, em linguagem simples.</summary>
/// <param name="Code">Identificador estável da regra (ex.: <c>over-count</c>).</param>
/// <param name="Message">O que foi encontrado, com os números.</param>
/// <param name="Suggestion">O que verificar ou ajustar.</param>
public sealed record QualityFinding(string Code, QualitySeverity Severity, string Message, string Suggestion);

/// <summary>Duas permanências seguidas da mesma doca com pouco tempo de vaga vazia entre elas.</summary>
public sealed record SuspectSplit(DateTime EndUtc, DateTime NextStartUtc, double GapSeconds);

/// <summary>Medidas da detecção de uma doca no período.</summary>
/// <param name="Drops">Quedas da contagem a zero absorvidas pela tolerância.</param>
/// <param name="DropsPerHour">Quedas por hora de ocupação.</param>
/// <param name="ZeroSecondsInStays">Tempo, dentro das permanências, em que a câmera não contou nenhum veículo.</param>
/// <param name="OverCountSeconds">Tempo com mais de um veículo contado na vaga.</param>
/// <param name="ShortOccupancies">Ocupações menores que a duração mínima, descartadas.</param>
public sealed record DockQuality(int CameraId, string DockCode, int Stays, double OccupiedSeconds, int Drops, double DropsPerHour,
    double LongestDropSeconds, double ZeroSecondsInStays, double OverCountSeconds, int MaxCount, int ShortOccupancies, int Interrupted,
    IReadOnlyList<SuspectSplit> Splits, int CountSamples, DateTime? LastDataUtc, QualitySeverity Severity, IReadOnlyList<QualityFinding> Findings);

/// <summary>Resultado da análise.</summary>
public sealed record DetectionQualityReport(DateTime FromUtc, DateTime ToUtc, int GapToleranceSeconds, int MinimumDurationSeconds,
    QualitySeverity Severity, IReadOnlyList<DockQuality> Docks);

/// <summary>Regras fixas que apontam problemas na detecção a partir das contagens e das permanências calculadas.</summary>
/// <remarks>Nada aqui muda o cálculo das permanências: é só leitura, para orientar o ajuste da regra da câmera e da tolerância.</remarks>
public static class DetectionQualityAnalyzer
{
    public static DockQuality Analyze(DockSamples dock, IReadOnlyList<DockStay> stays, int discarded, DockStayParameters parameters,
        DetectionQualitySettings settings)
    {
        ArgumentNullException.ThrowIfNull(dock);
        ArgumentNullException.ThrowIfNull(stays);
        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(settings);

        // Linha do tempo da contagem da doca: o maior valor entre os cenários vinculados.
        var counts = new Dictionary<string, int>();
        var timeline = new List<(DateTime Time, int Count)>();
        foreach (var sample in dock.Samples.Where(s => s.Count is not null).OrderBy(s => s.TimeUtc))
        {
            counts[sample.ScenarioKey] = sample.Count!.Value;
            var value = counts.Values.Max();
            if (timeline.Count > 0 && timeline[^1].Time == sample.TimeUtc)
                timeline[^1] = (sample.TimeUtc, value);
            else
                timeline.Add((sample.TimeUtc, value));
        }

        var ordered = stays.OrderBy(s => s.StartUtc).ToList();
        double over = 0, zeroInStays = 0;
        var maxCount = 0;
        for (var i = 0; i < timeline.Count; i++)
        {
            var (time, count) = timeline[i];
            maxCount = Math.Max(maxCount, count);
            if (i + 1 >= timeline.Count)
                break;
            // Sem dados por mais que o silêncio máximo, o estado é desconhecido: conta só até esse limite.
            var until = timeline[i + 1].Time;
            var limit = time.AddSeconds(parameters.MaxSilenceSeconds);
            if (until > limit)
                until = limit;
            if (count >= 2)
                over += (until - time).TotalSeconds;
            else if (count == 0)
                zeroInStays += ordered.Sum(s => Overlap(time, until, s.StartUtc, s.EndUtc));
        }

        var occupied = ordered.Sum(s => s.DurationSeconds);
        var drops = ordered.Sum(s => s.DropsMerged);
        var longest = ordered.Count == 0 ? 0 : ordered.Max(s => s.LongestDropSeconds);
        var perHour = occupied > 0 ? drops / (occupied / 3600) : 0;
        var interrupted = ordered.Count(s => s.End == DockStayEnd.Interrupted);
        var splits = new List<SuspectSplit>();
        for (var i = 1; i < ordered.Count; i++)
        {
            var gap = (ordered[i].StartUtc - ordered[i - 1].EndUtc).TotalSeconds;
            if (ordered[i - 1].End == DockStayEnd.Closed && gap >= 0 && gap <= settings.SplitGapSeconds)
                splits.Add(new SuspectSplit(ordered[i - 1].EndUtc, ordered[i].StartUtc, gap));
        }

        var findings = new List<QualityFinding>();
        var tolerance = parameters.GapToleranceSeconds;
        if (timeline.Count == 0)
        {
            findings.Add(new("no-data", QualitySeverity.Alert, "Nenhuma contagem recebida dos cenários desta doca no período.",
                "Confira se a coleta da câmera está em andamento e se o cenário continua vinculado à doca."));
        }
        else
        {
            var overShare = occupied > 0 ? over / occupied * 100 : 0;
            if (maxCount >= 2 && overShare >= settings.OverCountWarnPercent)
            {
                findings.Add(new("over-count", overShare >= settings.OverCountAlertPercent ? QualitySeverity.Alert : QualitySeverity.Warning,
                    $"A câmera contou até {maxCount} veículos na vaga, durante {Span(over)} ({overShare:0.#}% do tempo ocupado).",
                    "A área de inclusão pode estar alcançando veículos vizinhos. Deixe-a só sobre a vaga: o que conta é o centro do veículo. " +
                    "Áreas de exclusão fora da área de inclusão não têm efeito."));
            }
            if (longest >= tolerance * settings.NearLimitRatio && tolerance > 0)
            {
                findings.Add(new("near-limit", QualitySeverity.Warning,
                    $"A câmera ficou {longest:0} s sem ver o veículo parado, perto do limite de {tolerance} s.",
                    "Uma queda um pouco maior corta a permanência em duas. Avalie a imagem da câmera ou a tolerância (DockStays:GapToleranceSeconds)."));
            }
            if (splits.Count > 0)
            {
                var shortest = splits.Min(s => s.GapSeconds);
                findings.Add(new("split", QualitySeverity.Alert,
                    $"{Plural(splits.Count, "permanência recomeçou", "permanências recomeçaram")} menos de {settings.SplitGapSeconds} s depois da anterior (menor intervalo: {shortest:0} s).",
                    "Pode ser o mesmo caminhão cortado por uma falha de detecção, ou uma troca rápida de veículos. Confira a gravação nesses horários."));
            }
            if (perHour >= settings.FlickerPerHourWarn)
            {
                var share = occupied > 0 ? zeroInStays / occupied * 100 : 0;
                findings.Add(new("flicker", QualitySeverity.Warning,
                    $"A câmera perdeu o veículo parado {drops} vezes ({perHour:0} por hora), somando {share:0.#}% do tempo ocupado.",
                    "A tolerância absorve essas quedas. Se aumentarem, revise iluminação, obstruções e o ângulo da câmera."));
            }
            if (discarded >= settings.ShortBlipsWarn)
            {
                findings.Add(new("short", QualitySeverity.Warning,
                    $"{Plural(discarded, "ocupação curta foi descartada", "ocupações curtas foram descartadas")} (menos de {parameters.MinimumDurationSeconds} s).",
                    "São veículos cruzando a vaga. Logo depois de uma saída, eles atrasam a liberação da doca. Avalie tirar carros e empilhadeiras da regra."));
            }
            if (interrupted > 0)
            {
                findings.Add(new("interrupted", QualitySeverity.Alert,
                    $"{Plural(interrupted, "permanência terminou", "permanências terminaram")} porque os dados pararam de chegar por mais de {parameters.MaxSilenceSeconds} s.",
                    "O fim real é desconhecido. Confira a rede e a coleta da câmera nesses horários."));
            }
        }
        if (findings.Count == 0)
            findings.Add(new("ok", QualitySeverity.Ok, "Nenhuma inconsistência encontrada no período.", "Nada a fazer."));

        return new DockQuality(dock.CameraId, dock.DockCode, ordered.Count, occupied, drops, perHour, longest, zeroInStays, over, maxCount,
            discarded, interrupted, splits, timeline.Count, timeline.Count == 0 ? null : timeline[^1].Time,
            findings.Max(f => f.Severity), findings.OrderByDescending(f => f.Severity).ToList());
    }

    private static double Overlap(DateTime a0, DateTime a1, DateTime b0, DateTime b1)
    {
        var from = a0 > b0 ? a0 : b0;
        var to = a1 < b1 ? a1 : b1;
        return to > from ? (to - from).TotalSeconds : 0;
    }

    private static string Plural(int count, string one, string many) => count == 1 ? $"1 {one}" : $"{count} {many}";

    private static string Span(double seconds) => seconds < 90 ? $"{seconds:0} s" : seconds < 5400 ? $"{seconds / 60:0} min" : $"{seconds / 3600:0.#} h";
}
