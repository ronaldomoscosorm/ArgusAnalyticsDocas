namespace RMTecnologia.ArgusMetadataCollector.Core.Docks;

/// <summary>Tira do cálculo as presenças de relance com a vaga vazia: uma empilhadeira ou outro veículo cruzando a área.</summary>
/// <remarks>
/// Uma presença é ignorada quando dura menos que <see cref="DockStayParameters.IsolatedMaxSeconds"/>, está isolada (vaga vazia por ao menos
/// <see cref="DockStayParameters.IsolatedGapSeconds"/> antes e depois) e, além disso, a vaga já estava vazia além da tolerância antes dela
/// ou continua vazia além da tolerância depois dela. Assim ela não abre uma permanência antes da hora nem empurra o fim da anterior.
/// <para>
/// Não basta estar isolada: um caminhão parado que a câmera perde por 40 s, vê por 1 s e perde por mais 29 s tem uma presença de relance
/// igual, e ignorá-la cortaria a permanência (medido na D01 em 16 e 17/12/2026: 3 cortes em 28 h). Essas ficam, porque os dois lados
/// estão dentro da tolerância. Pelo mesmo motivo o filtro não separa uma troca de veículos em que todas as pausas são menores que a
/// tolerância: a contagem sozinha não distingue os dois casos.
/// </para>
/// <para>
/// Relances seguidos, com menos de <see cref="DockStayParameters.IsolatedGapSeconds"/> entre um e outro, são avaliados juntos quando o
/// conjunto dura até <see cref="DockStayParameters.IsolatedClusterSeconds"/>: uma empilhadeira pode ser vista duas vezes ao passar
/// (D05, 23/12/2026 05:27: dois relances de 1 s em 9 s acenderam o Amarelo com a vaga vazia) Só vale com a vaga vazia
/// há mais que a tolerância: no mesmo dia, às 00:47:08, três relances seguidos eram o caminhão saindo.
/// </para>
/// </remarks>
public static class IsolatedPresenceFilter
{
    /// <summary>As mesmas leituras, com a contagem zerada nas presenças ignoradas. Devolve a lista original quando o filtro está desligado.</summary>
    /// <param name="vacancies">Fotos de vaga vazia confirmadas pelo Claude: depois de cada uma, presenças até
    /// <see cref="DockStayParameters.VacantGlanceSeconds"/> não contam até voltar uma presença longa.</param>
    public static IReadOnlyList<DockSample> Apply(IReadOnlyList<DockSample> samples, DockStayParameters parameters, DateTime? asOfUtc = null,
        IReadOnlyList<DateTime>? vacancies = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(parameters);
        var vacant = parameters.VacantGlanceSeconds > 0 && vacancies is { Count: > 0 };
        if ((parameters.IsolatedMaxSeconds <= 0 && !vacant) || samples.Count == 0)
            return samples;

        var ordered = samples.OrderBy(s => s.TimeUtc).ToList();
        // Trechos de presença: a doca conta ao menos um veículo em algum cenário.
        var runs = new List<(DateTime Start, DateTime? End)>();
        var counts = new Dictionary<string, int>();
        var present = false;
        DateTime? firstEmpty = null;
        foreach (var sample in ordered)
        {
            if (sample.Count is not { } count)
                continue;
            counts[sample.ScenarioKey] = count;
            var now = counts.Values.Any(c => c > 0);
            if (now && !present)
                runs.Add((sample.TimeUtc, null));
            else if (!now && present)
                runs[^1] = (runs[^1].Start, sample.TimeUtc);
            if (!now && runs.Count == 0)
                firstEmpty ??= sample.TimeUtc;
            present = now;
        }

        var shortest = TimeSpan.FromSeconds(Math.Max(0, parameters.IsolatedMaxSeconds));
        var isolation = TimeSpan.FromSeconds(Math.Max(0, parameters.IsolatedGapSeconds));
        var tolerance = TimeSpan.FromSeconds(parameters.GapToleranceSeconds);
        var end = asOfUtc ?? ordered[^1].TimeUtc;
        var ignored = new List<(DateTime Start, DateTime End)>();
        // Fim da última presença válida; antes dela, desde quando a vaga está vazia nos dados (desconhecido se os dados começam ocupados).
        DateTime? lastValidEnd = firstEmpty;
        var known = firstEmpty is not null;
        var cluster = TimeSpan.FromSeconds(Math.Max(0, parameters.IsolatedClusterSeconds));
        for (var i = 0; i < runs.Count && parameters.IsolatedMaxSeconds > 0; i++)
        {
            var (start, stop) = runs[i];
            if (stop is not { } runEnd)
                break; // presença em andamento
            // Último relance do conjunto que começa neste. Só com a vaga já livre: os relances logo depois de um caminhão podem ser ele saindo.
            var tail = i;
            while (runEnd - start < shortest && known && start - lastValidEnd!.Value >= tolerance && tail + 1 < runs.Count && runs[tail + 1].End is { } nextEnd
                   && nextEnd - runs[tail + 1].Start < shortest && runs[tail + 1].Start - runs[tail].End!.Value < isolation
                   && nextEnd - start <= cluster)
                tail++;
            var tailEnd = runs[tail].End!.Value;
            var before = known ? start - lastValidEnd!.Value : TimeSpan.Zero;
            var after = (tail + 1 < runs.Count ? runs[tail + 1].Start : end) - tailEnd;
            var isolated = runEnd - start < shortest && before >= isolation && after >= isolation;
            if (isolated && (before >= tolerance || after >= tolerance))
            {
                for (; i < tail; i++)
                    ignored.Add((runs[i].Start, runs[i].End!.Value));
                ignored.Add((runs[tail].Start, tailEnd));
                continue;
            }
            lastValidEnd = runEnd;
            known = true;
        }
        // Vaga vazia confirmada pelo Claude numa queda: as presenças curtas seguintes, até voltar uma longa, eram a empilhadeira na vaga, não o
        // caminhão (D05 em 27/12/2026: saída às 23:28:29 e relances de 4, 1 e 1 s até 23:30:20 esticavam a saída). Sem a confirmação, os relances
        // continuam valendo: logo depois da saída eles podem ser o próprio caminhão saindo (23/12/2026, 00:47:08).
        if (vacant)
        {
            var glance = TimeSpan.FromSeconds(parameters.VacantGlanceSeconds);
            var proofs = vacancies!.Order().ToList();
            DateTime? keptEnd = null;
            foreach (var (start, stop) in runs)
            {
                if (ignored.Any(x => x.Start == start))
                    continue;
                if (stop is { } runEnd && runEnd - start <= glance && keptEnd is { } after && proofs.Any(v => v > after && v <= start))
                {
                    ignored.Add((start, runEnd));
                    continue;
                }
                keptEnd = stop ?? DateTime.MaxValue;
            }
            ignored.Sort((a, b) => a.Start.CompareTo(b.Start));
        }
        if (ignored.Count == 0)
            return samples;

        var result = new List<DockSample>(ordered.Count);
        var index = 0;
        foreach (var sample in ordered)
        {
            while (index < ignored.Count && sample.TimeUtc >= ignored[index].End)
                index++;
            var inside = index < ignored.Count && sample.TimeUtc >= ignored[index].Start && sample.Count is > 0;
            result.Add(inside ? sample with { Count = 0 } : sample);
        }
        return result;
    }
}
