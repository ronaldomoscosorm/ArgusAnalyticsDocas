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
/// </remarks>
public static class IsolatedPresenceFilter
{
    /// <summary>As mesmas leituras, com a contagem zerada nas presenças ignoradas. Devolve a lista original quando o filtro está desligado.</summary>
    public static IReadOnlyList<DockSample> Apply(IReadOnlyList<DockSample> samples, DockStayParameters parameters, DateTime? asOfUtc = null)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(parameters);
        if (parameters.IsolatedMaxSeconds <= 0 || samples.Count == 0)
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

        var shortest = TimeSpan.FromSeconds(parameters.IsolatedMaxSeconds);
        var isolation = TimeSpan.FromSeconds(Math.Max(0, parameters.IsolatedGapSeconds));
        var tolerance = TimeSpan.FromSeconds(parameters.GapToleranceSeconds);
        var end = asOfUtc ?? ordered[^1].TimeUtc;
        var ignored = new List<(DateTime Start, DateTime End)>();
        // Fim da última presença válida; antes dela, desde quando a vaga está vazia nos dados (desconhecido se os dados começam ocupados).
        DateTime? lastValidEnd = firstEmpty;
        var known = firstEmpty is not null;
        for (var i = 0; i < runs.Count; i++)
        {
            var (start, stop) = runs[i];
            if (stop is not { } runEnd)
                break; // presença em andamento
            var before = known ? start - lastValidEnd!.Value : TimeSpan.Zero;
            var after = (i + 1 < runs.Count ? runs[i + 1].Start : end) - runEnd;
            var isolated = runEnd - start < shortest && before >= isolation && after >= isolation;
            if (isolated && (before >= tolerance || after >= tolerance))
            {
                ignored.Add((start, runEnd));
                continue;
            }
            lastValidEnd = runEnd;
            known = true;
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
