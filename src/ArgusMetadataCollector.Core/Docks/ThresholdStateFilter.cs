namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <summary>Evento de limite (<c>Threshold</c>) de um cenário de ocupação: <c>active</c> liga e desliga conforme a contagem passa do limite.</summary>
/// <param name="ChangedUtc">Horário da câmera da última mudança (num <c>Initialized</c>, a mudança pode ser anterior ao recebimento).</param>
/// <param name="ReceivedUtc">Recebimento pelo coletor.</param>
/// <param name="Initialized">Estado repetido pela câmera ao (re)conectar, e não uma mudança.</param>
public readonly record struct ThresholdReading(DateTime ChangedUtc, DateTime ReceivedUtc, string ScenarioKey, bool Active, bool Initialized);

/// <summary>
/// Confere a contagem do cenário com o limite do mesmo cenário. A câmera só manda a contagem quando ela muda; quando uma mudança se perde, a
/// contagem fica parada no valor antigo, enquanto o limite continua certo.
/// </summary>
/// <remarks>
/// Casos da D05:
/// <list type="bullet">
/// <item>31/12/2026: às 07:27:34 a contagem foi a 1 (algo contado como caminhão por um instante) e não voltou a 0 por 33 min, com a vaga vazia; o
/// limite dizia "vazio". A doca ficou ocupada até a câmera mandar a contagem de novo, às 08:00:54.</item>
/// <item>31/12/2026, 08:05 e 08:19: o coletor parou com o caminhão na vaga. Ao voltar, a câmera repetiu o limite (<c>Initialized</c>, "ocupado desde
/// 08:03:39"), mas não a contagem, que só vem na mudança: a permanência ficava "Interrompida" e a doca em SEM DADOS até o caminhão sair.</item>
/// </list>
/// O sentido de <c>active</c> depende da condição configurada na câmera (na D05, "menos de 1": ativo = vaga vazia). Ele é aprendido pelos eventos:
/// em cada mudança do limite logo depois de uma contagem, conta se <c>active</c> acompanhou "ocupado" ou "vazio". Sem votos suficientes ou sem
/// acordo, nada muda.
/// </remarks>
public static class ThresholdStateFilter
{
    /// <summary>Mudanças do limite pareadas com uma contagem necessárias para confiar no sentido.</summary>
    public const int MinVotes = 10;

    /// <summary>Parcela mínima de votos no mesmo sentido.</summary>
    public const double MinAgreement = 0.9;

    /// <summary>Distância máxima entre a contagem e a mudança do limite para formar um par (o limite da D05 desliga ~30 s depois da contagem 0).</summary>
    public static readonly TimeSpan PairWindow = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Sentido do limite de um cenário: verdadeiro quando <c>active</c> quer dizer vaga vazia, falso quando quer dizer ocupada, nulo sem dados
    /// suficientes ou sem acordo.
    /// </summary>
    public static bool? ActiveMeansEmpty(IEnumerable<DockSample> counts, IEnumerable<ThresholdReading> thresholds)
    {
        var ordered = counts.Where(c => c.Count is not null).OrderBy(c => c.TimeUtc).ToList();
        int inverse = 0, direct = 0;
        foreach (var t in thresholds.Where(t => !t.Initialized))
        {
            var index = LastAtOrBefore(ordered, t.ChangedUtc);
            if (index < 0 || t.ChangedUtc - ordered[index].TimeUtc > PairWindow)
                continue;
            if (t.Active == ordered[index].Count > 0)
                direct++;
            else
                inverse++;
        }
        var total = inverse + direct;
        if (total < MinVotes)
            return null;
        if (inverse >= total * MinAgreement)
            return true;
        if (direct >= total * MinAgreement)
            return false;
        return null;
    }

    /// <summary>
    /// Acrescenta às leituras de uma doca o que o limite comprova:
    /// <list type="number">
    /// <item>Contagem parada: o limite diz o contrário da última contagem do cenário, e essa contagem tem <paramref name="grace"/> ou mais: vale o
    /// limite, a partir do horário da mudança dele.</item>
    /// <item>Reconexão: um <c>Initialized</c> cuja última mudança é anterior a um silêncio maior que <paramref name="maxSilence"/> prova que o estado
    /// não mudou enquanto o coletor esteve parado; o silêncio é preenchido, e a permanência continua em vez de ficar "Interrompida".</item>
    /// </list>
    /// </summary>
    /// <param name="activeMeansEmpty">Sentido aprendido de cada cenário; cenário fora do dicionário não é conferido.</param>
    /// <param name="corrections">Leituras acrescentadas pela regra 1 (contagem parada).</param>
    /// <param name="bridges">Silêncios preenchidos pela regra 2 (reconexão).</param>
    public static IReadOnlyList<DockSample> Apply(IReadOnlyList<DockSample> samples, IEnumerable<ThresholdReading> thresholds,
        IReadOnlyDictionary<string, bool> activeMeansEmpty, TimeSpan grace, TimeSpan maxSilence, out int corrections, out int bridges)
    {
        corrections = 0;
        bridges = 0;
        var original = samples.OrderBy(s => s.TimeUtc).ToList();
        var result = original.ToList();
        var step = TimeSpan.FromSeconds(Math.Max(1, maxSilence.TotalSeconds / 2));
        foreach (var t in thresholds.OrderBy(t => t.ReceivedUtc))
        {
            if (!activeMeansEmpty.TryGetValue(t.ScenarioKey, out var inverse))
                continue;
            var occupied = t.Active != inverse;

            var lastCount = result.LastOrDefault(s => s.ScenarioKey == t.ScenarioKey && s.Count is not null && s.TimeUtc <= t.ChangedUtc);
            if (lastCount.Count is { } count && count > 0 != occupied && t.ChangedUtc - lastCount.TimeUtc >= grace)
            {
                Insert(result, new DockSample(t.ChangedUtc, t.ScenarioKey, occupied ? 1 : 0));
                corrections++;
            }

            if (!t.Initialized)
                continue;
            // Último dado recebido antes da reconexão (as leituras de logo depois dela chegam junto com o Initialized); as leituras acrescentadas aqui
            // não contam, porque não provam que os dados chegavam.
            var before = original.LastOrDefault(s => s.TimeUtc < t.ReceivedUtc.AddSeconds(-2));
            if (before == default || t.ReceivedUtc - before.TimeUtc <= maxSilence || t.ChangedUtc > before.TimeUtc)
                continue;
            for (var at = before.TimeUtc + step; at < t.ReceivedUtc; at += step)
                Insert(result, new DockSample(at, t.ScenarioKey, null));
            Insert(result, new DockSample(t.ReceivedUtc, t.ScenarioKey, null));
            bridges++;
        }
        return result;
    }

    private static void Insert(List<DockSample> list, DockSample sample)
    {
        var index = LastAtOrBefore(list, sample.TimeUtc);
        list.Insert(index + 1, sample);
    }

    private static int LastAtOrBefore(List<DockSample> ordered, DateTime time)
    {
        int lo = 0, hi = ordered.Count - 1, found = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (ordered[mid].TimeUtc <= time)
            {
                found = mid;
                lo = mid + 1;
            }
            else
                hi = mid - 1;
        }
        return found;
    }
}
