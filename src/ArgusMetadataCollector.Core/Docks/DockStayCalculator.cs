using RMTecnologia.ArgusMetadataCollector.Core.Configuration;

namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <summary>Leitura de um cenário da doca usada no cálculo.</summary>
/// <param name="TimeUtc">Horário da câmera (sem ele, o de recebimento).</param>
/// <param name="ScenarioKey">Cenário de origem.</param>
/// <param name="Count">Quantidade de objetos na área; nulo para eventos que só comprovam que os dados estavam chegando.</param>
public readonly record struct DockSample(DateTime TimeUtc, string ScenarioKey, int? Count);

/// <summary>Parâmetros efetivamente usados no cálculo.</summary>
/// <param name="IsolatedMaxSeconds">Presença de relance: duração abaixo da qual uma presença isolada pode ser ignorada; 0 desliga (ver <see cref="IsolatedPresenceFilter"/>).</param>
/// <param name="IsolatedGapSeconds">Vaga vazia mínima, antes e depois, para a presença de relance ser considerada isolada.</param>
/// <param name="IsolatedClusterSeconds">Relances próximos cujo conjunto dura até isto contam como um só; 0 avalia cada relance sozinho.</param>
/// <param name="ProofReachSeconds">Quanto tempo uma foto que confirma o caminhão mantém a doca ocupada depois da tolerância.</param>
/// <param name="VacantGlanceSeconds">Depois de uma foto de vaga vazia confirmada pelo Claude, presenças até este tempo não contam; 0 desliga.</param>
/// <param name="VacancyEndsStay">Uma foto de vaga vazia confirmada pelo Claude numa queda encerra a permanência no começo da queda, sem esperar a
/// tolerância e sem juntar o caminhão seguinte.</param>
public sealed record DockStayParameters(int GapToleranceSeconds, int MinimumDurationSeconds, int MaxSilenceSeconds,
    string CountItemName, IReadOnlyList<DockStayLevel> Levels, int IsolatedMaxSeconds = 0, int IsolatedGapSeconds = 0,
    int IsolatedClusterSeconds = 0, int ProofReachSeconds = 30, int VacantGlanceSeconds = 0, bool VacancyEndsStay = false);

/// <summary>Como a permanência terminou.</summary>
public enum DockStayEnd
{
    /// <summary>A área ficou vazia por mais que a tolerância.</summary>
    Closed,

    /// <summary>Ainda ocupada no último dado disponível; a duração é a observada até ali.</summary>
    Open,

    /// <summary>Os dados pararam de chegar (silêncio acima do limite); fim real desconhecido.</summary>
    Interrupted
}

/// <summary>Permanência calculada de uma doca.</summary>
/// <param name="CameraId">Câmera.</param>
/// <param name="DockCode">Doca do vínculo.</param>
/// <param name="StartUtc">Primeira contagem acima de zero.</param>
/// <param name="EndUtc">Volta a zero que não foi seguida de nova ocupação dentro da tolerância; último dado quando aberta ou interrompida.</param>
/// <param name="DurationSeconds">Fim menos início.</param>
/// <param name="Level">Faixa atingida pela duração; nula abaixo da primeira.</param>
/// <param name="End">Como terminou.</param>
/// <param name="StartUncertain">Verdadeiro quando começa na primeira leitura disponível (início do período ou após interrupção): pode ter começado antes.</param>
/// <param name="DropsMerged">Quedas a zero absorvidas pela tolerância.</param>
/// <param name="LongestDropSeconds">Maior queda absorvida.</param>
/// <param name="EmptySinceUtc">Em permanência aberta, desde quando a câmera não detecta o veículo; nulo com o veículo detectado.</param>
public sealed record DockStay(int CameraId, string DockCode, DateTime StartUtc, DateTime EndUtc, double DurationSeconds, string? Level,
    DockStayEnd End, bool StartUncertain, int DropsMerged, double LongestDropSeconds, DateTime? EmptySinceUtc = null);

/// <summary>Resultado do cálculo de uma doca.</summary>
/// <param name="Stays">Permanências consideradas.</param>
/// <param name="Discarded">Ocupações mais curtas que a duração mínima, descartadas.</param>
public sealed record DockStayResult(IReadOnlyList<DockStay> Stays, int Discarded);

/// <summary>Cálculo de permanência a partir da contagem de objetos dos cenários de uma doca.</summary>
/// <remarks>
/// A doca está ocupada quando qualquer cenário vinculado conta ao menos um objeto. Quedas a zero de até
/// <see cref="DockStayParameters.GapToleranceSeconds"/> não encerram a permanência. Ocupações menores que a duração
/// mínima são descartadas. Nada é suposto sobre períodos sem dados.
/// <para>
/// Uma queda maior que a tolerância também não encerra a permanência quando fotos tiradas durante ela confirmam que o mesmo caminhão
/// continua na vaga (ver <c>proofs</c> em <see cref="Compute"/>).
/// </para>
/// </remarks>
public static class DockStayCalculator
{
    /// <remarks>
    /// <c>asOfUtc</c>: instante atual, para acompanhamento em tempo real: a permanência ainda ocupada (ou em queda dentro da tolerância) fica em aberto
    /// com duração até este instante, desde que o último dado não tenha mais que o silêncio máximo. Nulo: o fim é o último dado.
    /// <para>
    /// <c>proofs</c>: instantes em que uma foto confirmou o caminhão na vaga durante uma queda. Cada um prolonga a presença por
    /// <see cref="DockStayParameters.ProofReachSeconds"/>, e não pela tolerância inteira: assim o caminhão seguinte, que pode entrar 63 s
    /// depois da saída (D05, 23/12/2026 04:17), não é juntado ao que acabou de sair. A saída passa a ser a última confirmação.
    /// </para>
    /// <para>
    /// <c>vacancies</c>: instantes de fotos em que o Claude viu a vaga vazia (ou outro caminhão) durante uma queda. Com
    /// <see cref="DockStayParameters.VacancyEndsStay"/>, a queda que contém uma delas encerra a permanência no começo dela: o caminhão já tinha
    /// saído, e o seguinte, mesmo chegando antes da tolerância, é outra permanência (D05 em 31/12/2026: o Scania 1486 saiu às 03:41:19, o Claude
    /// viu a vaga vazia e o 816 entrou às 03:42:09; os dois ficaram numa permanência só, de 1 h 42 min). Ao vivo, a doca libera com a resposta.
    /// </para>
    /// </remarks>
    public static DockStayResult Compute(int cameraId, string dockCode, IEnumerable<DockSample> samples, DockStayParameters parameters,
        DateTime? asOfUtc = null, IReadOnlyList<DateTime>? proofs = null, IReadOnlyList<DateTime>? vacancies = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(parameters);
        // Presenças de relance com a vaga vazia não abrem nem esticam permanências.
        samples = IsolatedPresenceFilter.Apply(samples as IReadOnlyList<DockSample> ?? samples.ToList(), parameters, asOfUtc, vacancies);

        var tolerance = TimeSpan.FromSeconds(parameters.GapToleranceSeconds);
        var maxSilence = TimeSpan.FromSeconds(parameters.MaxSilenceSeconds);
        var reach = TimeSpan.FromSeconds(Math.Max(0, parameters.ProofReachSeconds));
        var confirmed = proofs is { Count: > 0 } ? proofs.Order().ToList() : new List<DateTime>();
        var seenEmpty = parameters.VacancyEndsStay && vacancies is { Count: > 0 } ? vacancies.Order().ToList() : new List<DateTime>();
        var stays = new List<DockStay>();
        var discarded = 0;
        var counts = new Dictionary<string, int>();
        Pending? current = null;
        DateTime? last = null;
        var stateUnknown = true;

        // Até quando a presença está comprovada numa queda: a volta a zero ou a última foto da sequência que confirma o caminhão.
        DateTime HeldUntil(DateTime emptySince, DateTime limit)
        {
            var held = emptySince;
            foreach (var proof in confirmed)
            {
                if (proof <= emptySince)
                    continue;
                if (proof > limit || (proof - held > reach && proof - emptySince > tolerance))
                    break;
                held = proof;
            }
            return held;
        }

        // Primeira foto de vaga vazia do Claude dentro da queda; nula se não houver.
        DateTime? SeenEmpty(DateTime emptySince, DateTime until)
        {
            foreach (var vacancy in seenEmpty)
                if (vacancy > emptySince)
                    return vacancy <= until ? vacancy : null;
            return null;
        }

        bool Bridged(DateTime emptySince, DateTime until) =>
            SeenEmpty(emptySince, until) is null
            && (until - emptySince <= tolerance || (HeldUntil(emptySince, until) is var held && held > emptySince && until - held <= reach));

        // Fim da permanência numa queda: até a vaga vista vazia, as confirmações por foto ainda valem.
        DateTime EndOf(DateTime emptySince, DateTime until) =>
            HeldUntil(emptySince, SeenEmpty(emptySince, until) is { } vacancy && vacancy < until ? vacancy : until);

        void Finish(DockStayEnd end, DateTime endUtc)
        {
            var p = current!;
            current = null;
            var duration = (endUtc - p.Start).TotalSeconds;
            if (end != DockStayEnd.Open && duration < parameters.MinimumDurationSeconds)
            {
                discarded++;
                return;
            }
            stays.Add(new DockStay(cameraId, dockCode, p.Start, endUtc, duration, LevelOf(duration, parameters.Levels), end,
                p.StartUncertain, p.Drops, p.LongestDrop, end == DockStayEnd.Open ? p.EmptySince : null));
        }

        foreach (var s in samples.OrderBy(x => x.TimeUtc))
        {
            if (last is { } previous && s.TimeUtc - previous > maxSilence)
            {
                if (current is not null)
                    Finish(current.EmptySince is null ? DockStayEnd.Interrupted : DockStayEnd.Closed,
                        current.EmptySince is { } empty ? EndOf(empty, previous) : previous);
                counts.Clear();
                stateUnknown = true;
            }
            last = s.TimeUtc;
            if (s.Count is not { } count)
                continue;

            var wasOccupied = counts.Values.Any(c => c > 0);
            counts[s.ScenarioKey] = count;
            var occupied = counts.Values.Any(c => c > 0);

            if (!wasOccupied && occupied)
            {
                if (current?.EmptySince is { } emptySince && Bridged(emptySince, s.TimeUtc))
                {
                    current.Drops++;
                    current.LongestDrop = Math.Max(current.LongestDrop, (s.TimeUtc - emptySince).TotalSeconds);
                    current.EmptySince = null;
                }
                else
                {
                    if (current?.EmptySince is { } end)
                        Finish(DockStayEnd.Closed, EndOf(end, s.TimeUtc));
                    current = new Pending(s.TimeUtc, stateUnknown);
                }
            }
            else if (wasOccupied && !occupied && current is not null)
            {
                current.EmptySince = s.TimeUtc;
            }
            stateUnknown = false;
        }

        if (current is not null && asOfUtc is { } now)
        {
            if (now - last!.Value > maxSilence)
                Finish(current.EmptySince is null ? DockStayEnd.Interrupted : DockStayEnd.Closed,
                    current.EmptySince is { } empty ? EndOf(empty, last.Value) : last.Value);
            else if (current.EmptySince is { } emptySince && !Bridged(emptySince, now))
                Finish(DockStayEnd.Closed, EndOf(emptySince, now));
            else
                Finish(DockStayEnd.Open, now);
        }
        else if (current is not null)
        {
            Finish(current.EmptySince is null ? DockStayEnd.Open : DockStayEnd.Closed,
                current.EmptySince is { } empty ? EndOf(empty, last!.Value) : last!.Value);
        }

        return new DockStayResult(stays, discarded);
    }

    /// <summary>Maior faixa cujo início foi atingido; nula abaixo da primeira.</summary>
    public static string? LevelOf(double durationSeconds, IEnumerable<DockStayLevel> levels) =>
        levels.Where(l => durationSeconds >= l.FromSeconds).OrderByDescending(l => l.FromSeconds).FirstOrDefault()?.Name;

    private sealed class Pending(DateTime start, bool startUncertain)
    {
        public DateTime Start { get; } = start;
        public bool StartUncertain { get; } = startUncertain;
        public DateTime? EmptySince { get; set; }
        public int Drops { get; set; }
        public double LongestDrop { get; set; }
    }
}
