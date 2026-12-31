using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class IsolatedPresenceTests
{
    private static readonly DateTime Day = new(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DockStayParameters On = new(60, 60, 120, "total", DockStaySettings.DefaultLevels, 3, 15);
    private static readonly DockStayParameters Off = On with { IsolatedMaxSeconds = 0 };

    private static DateTime At(string clock) => Day + TimeSpan.Parse(clock);

    /// <summary>Leituras: cada trecho começa no horário dado e repete a contagem a cada 20 s até o trecho seguinte.</summary>
    private static List<DockSample> Feed(string until, params (string From, int Count)[] spans)
    {
        var samples = new List<DockSample>();
        for (var i = 0; i < spans.Length; i++)
        {
            var end = i + 1 < spans.Length ? At(spans[i + 1].From) : At(until);
            for (var t = At(spans[i].From); t < end; t = t.AddSeconds(20))
                samples.Add(new DockSample(t, "1", spans[i].Count));
        }
        return samples;
    }

    private static string Clock(DateTime time) => time.ToString("HH:mm:ss");

    /// <summary>D01 em 17/12/2026: um caminhão sai, uma empilhadeira cruza a vaga e outro caminhão entra.</summary>
    private static List<DockSample> ForkliftBetweenTrucks() => Feed("11:00:00",
        ("07:17:35", 1), ("08:58:46", 0), ("08:58:47", 1), ("08:58:48", 0),
        ("08:59:12", 1), ("08:59:13", 0),
        ("09:00:25", 1), ("09:00:26", 0),
        ("09:01:16", 1), ("09:01:17", 0),
        ("09:01:39", 1), ("10:05:07", 0));

    [Fact]
    public void Forklift_crossing_the_empty_bay_does_not_move_exit_or_entry()
    {
        var stays = DockStayCalculator.Compute(1, "D01", ForkliftBetweenTrucks(), On).Stays;
        Assert.Equal(new[] { ("07:17:35", "08:58:48"), ("09:01:39", "10:05:07") }, stays.Select(s => (Clock(s.StartUtc), Clock(s.EndUtc))));
        Assert.All(stays, s => Assert.Equal(DockStayEnd.Closed, s.End));

        // Sem o filtro, a empilhadeira adianta a entrada e atrasa a saída.
        var raw = DockStayCalculator.Compute(1, "D01", ForkliftBetweenTrucks(), Off).Stays;
        Assert.Equal(new[] { ("07:17:35", "08:59:13"), ("09:00:25", "10:05:07") }, raw.Select(s => (Clock(s.StartUtc), Clock(s.EndUtc))));
    }

    [Fact]
    public void Glimpse_of_a_parked_truck_keeps_the_stay_whole()
    {
        // A câmera perde o caminhão por 40 s, vê por 1 s e perde por mais 29 s: os dois lados dentro da tolerância.
        var samples = Feed("19:30:00", ("14:52:00", 1), ("18:30:23", 0), ("18:31:03", 1), ("18:31:04", 0), ("18:31:33", 1), ("19:20:00", 0));
        var stay = Assert.Single(DockStayCalculator.Compute(1, "D01", samples, On).Stays);
        Assert.Equal(("14:52:00", "19:20:00", 2), (Clock(stay.StartUtc), Clock(stay.EndUtc), stay.DropsMerged));
        Assert.Same(samples, IsolatedPresenceFilter.Apply(samples, On));
    }

    [Fact]
    public void Flickering_arrival_and_last_detection_before_leaving_are_kept()
    {
        // Chegada com detecção instável (1 s sim, 2 s não) e saída logo depois de uma detecção curta: nada é isolado.
        var samples = Feed("10:00:00", ("08:00:00", 0), ("08:10:00", 1), ("08:10:01", 0), ("08:10:03", 1), ("08:10:04", 0), ("08:10:06", 1),
            ("09:00:00", 0), ("09:00:02", 1), ("09:00:03", 0));
        var stay = Assert.Single(DockStayCalculator.Compute(1, "D01", samples, On).Stays);
        Assert.Equal(("08:10:00", "09:00:03"), (Clock(stay.StartUtc), Clock(stay.EndUtc)));
    }

    [Fact]
    public void Crossings_closer_than_the_tolerance_still_join_two_trucks()
    {
        // Limite conhecido: saída, empilhadeira aos 50 s, outra aos 100 s e caminhão aos 150 s. A contagem não distingue isso de um
        // caminhão parado com falhas de detecção, então continua uma permanência só.
        var samples = Feed("11:00:00", ("08:00:00", 1), ("09:00:00", 0), ("09:00:50", 1), ("09:00:51", 0), ("09:01:40", 1), ("09:01:41", 0),
            ("09:02:30", 1), ("10:00:00", 0));
        Assert.Single(DockStayCalculator.Compute(1, "D01", samples, On).Stays);
    }

    [Fact]
    public void Live_status_drops_the_crossing_once_it_is_seen_to_be_isolated()
    {
        var samples = Feed("09:00:01", ("08:00:00", 0), ("09:00:00", 1));
        samples.Add(new DockSample(At("09:00:01"), "1", 0));

        // 10 s depois ainda não dá para saber: fica como ocupação em andamento (abaixo de 30 s a doca aparece livre).
        Assert.Equal(DockStayEnd.Open, Assert.Single(DockStayCalculator.Compute(1, "D01", samples, On, At("09:00:11")).Stays).End);
        // 20 s depois a presença de 1 s está isolada numa vaga que já estava vazia: deixa de contar.
        Assert.Empty(DockStayCalculator.Compute(1, "D01", samples, On, At("09:00:21")).Stays);
        Assert.Single(DockStayCalculator.Compute(1, "D01", samples, Off, At("09:00:21")).Stays);
    }

    /// <summary>D05 em 23/12/2026: a empilhadeira foi vista duas vezes, por 1 s, com 7 s entre elas, e acendeu o Amarelo com a vaga vazia.</summary>
    [Fact]
    public void Two_glimpses_in_a_row_with_the_bay_empty_are_ignored()
    {
        var samples = Feed("05:30:00", ("04:18:48", 1), ("05:21:16", 0), ("05:27:38", 1), ("05:27:39", 0), ("05:27:46", 1), ("05:27:47", 0));
        var grouped = On with { IsolatedClusterSeconds = 15 };
        Assert.Equal("05:21:16", Clock(Assert.Single(DockStayCalculator.Compute(1, "D05", samples, grouped, At("05:28:10")).Stays).EndUtc));
        Assert.Contains(DockStayCalculator.Compute(1, "D05", samples, On, At("05:28:10")).Stays, s => s.End == DockStayEnd.Open);
    }

    /// <summary>D05 em 23/12/2026: três relances 38 s depois da última detecção eram o caminhão saindo; a saída fica no último.</summary>
    [Fact]
    public void Glimpses_right_after_a_truck_still_belong_to_it()
    {
        var samples = Feed("00:55:00", ("00:10:53", 1), ("00:46:30", 0), ("00:47:08", 1), ("00:47:09", 0), ("00:47:11", 1), ("00:47:12", 0), ("00:47:13", 1), ("00:47:14", 0));
        Assert.Equal("00:47:14", Clock(Assert.Single(DockStayCalculator.Compute(1, "D05", samples, On with { IsolatedClusterSeconds = 15 }).Stays).EndUtc));
    }

    /// <summary>
    /// D05 em 27/12/2026: o caminhão saiu às 23:28:29 e a empilhadeira foi contada como caminhão por 4, 1 e 1 s até 23:30:20 (saída gravada às 23:29:55). Com a vaga vazia
    /// confirmada pelo Claude às 23:28:44, os relances não contam e a saída fica em 23:28:29; sem a confirmação, ficam (podem ser o caminhão saindo).
    /// </summary>
    [Fact]
    public void Glimpses_after_the_bay_was_seen_empty_do_not_extend_the_stay()
    {
        var samples = Feed("23:35:00", ("23:03:39", 1), ("23:28:29", 0), ("23:28:52", 1), ("23:28:56", 0), ("23:29:54", 1), ("23:29:55", 0),
            ("23:30:19", 1), ("23:30:20", 0));
        var parameters = On with { IsolatedClusterSeconds = 15, VacantGlanceSeconds = 15 };
        var vacancy = new[] { At("23:28:44") };
        Assert.Equal("23:28:29", Clock(Assert.Single(DockStayCalculator.Compute(1, "D05", samples, parameters, vacancies: vacancy).Stays).EndUtc));
        Assert.Equal("23:29:55", Clock(Assert.Single(DockStayCalculator.Compute(1, "D05", samples, parameters).Stays).EndUtc));   // como foi gravado
        // Uma presença longa depois da vaga vazia (outro caminhão) continua valendo.
        var next = Feed("23:45:00", ("23:03:39", 1), ("23:28:29", 0), ("23:31:00", 1), ("23:39:00", 0));
        var stays = DockStayCalculator.Compute(1, "D05", next, parameters, vacancies: vacancy).Stays;
        Assert.Equal(new[] { ("23:03:39", "23:28:29"), ("23:31:00", "23:39:00") }, stays.Select(x => (Clock(x.StartUtc), Clock(x.EndUtc))).ToArray());
    }

    /// <summary>
    /// D05 em 31/12/2026: o Scania 1486 saiu às 03:41:19, o Claude viu a vaga vazia e o Scania 816 entrou às 03:42:09, 50 s depois. Com a tolerância de
    /// 60 s, os dois ficavam numa permanência só (02:54:16 a 04:36:56). Com a vaga vista vazia, são duas, e ao vivo a doca libera com a resposta.
    /// </summary>
    [Fact]
    public void Claude_seeing_the_bay_empty_ends_the_stay_before_the_next_truck()
    {
        var samples = Feed("04:40:00", ("02:54:16", 1), ("03:41:19", 0), ("03:42:09", 1), ("04:36:56", 0));
        var parameters = On with { VacantGlanceSeconds = 15, VacancyEndsStay = true };
        var vacancy = new[] { At("03:41:35") };
        var stays = DockStayCalculator.Compute(1, "D05", samples, parameters, vacancies: vacancy).Stays;
        Assert.Equal(new[] { ("02:54:16", "03:41:19"), ("03:42:09", "04:36:56") }, stays.Select(x => (Clock(x.StartUtc), Clock(x.EndUtc))).ToArray());
        // Sem a resposta do Claude, ou com a opção desligada, continua uma só (como foi gravado).
        Assert.Single(DockStayCalculator.Compute(1, "D05", samples, parameters).Stays);
        Assert.Single(DockStayCalculator.Compute(1, "D05", samples, parameters with { VacancyEndsStay = false }, vacancies: vacancy).Stays);
        // Uma foto de vaga vazia de antes da queda não corta nada.
        Assert.Single(DockStayCalculator.Compute(1, "D05", samples, parameters, vacancies: new[] { At("03:00:00") }).Stays);

        // Ao vivo: a doca libera com a resposta, sem esperar a tolerância.
        var live = Feed("03:41:40", ("02:54:16", 1), ("03:41:19", 0));
        var before = Assert.Single(DockStayCalculator.Compute(1, "D05", live, parameters, At("03:41:40")).Stays);
        Assert.Equal(DockStayEnd.Open, before.End);
        var after = Assert.Single(DockStayCalculator.Compute(1, "D05", live, parameters, At("03:41:40"), vacancies: vacancy).Stays);
        Assert.Equal((DockStayEnd.Closed, "03:41:19"), (after.End, Clock(after.EndUtc)));
    }

    /// <summary>As confirmações por foto de antes da vaga vista vazia continuam valendo: a saída é a última delas.</summary>
    [Fact]
    public void Photo_confirmations_before_the_empty_bay_still_hold_the_truck()
    {
        var samples = Feed("05:00:00", ("03:00:00", 1), ("04:00:00", 0), ("04:01:30", 1), ("04:50:00", 0));
        var parameters = On with { VacantGlanceSeconds = 15, VacancyEndsStay = true };
        var stays = DockStayCalculator.Compute(1, "D05", samples, parameters, proofs: new[] { At("04:00:20"), At("04:00:45") },
            vacancies: new[] { At("04:01:05") }).Stays;
        Assert.Equal(new[] { ("03:00:00", "04:00:45"), ("04:01:30", "04:50:00") }, stays.Select(x => (Clock(x.StartUtc), Clock(x.EndUtc))).ToArray());
    }

    /// <summary>Relances em sequência de um caminhão mal detectado continuam valendo: o conjunto é longo.</summary>
    [Fact]
    public void A_long_run_of_glimpses_is_still_a_truck()
    {
        var spans = new List<(string, int)> { ("10:00:00", 0) };
        for (var i = 0; i < 12; i++)
        {
            spans.Add((TimeSpan.FromSeconds(36120 + i * 10).ToString(), 1));
            spans.Add((TimeSpan.FromSeconds(36122 + i * 10).ToString(), 0));
        }
        var samples = Feed("10:06:00", spans.ToArray());
        Assert.Equal(("10:02:00", "10:03:52"), Assert.Single(DockStayCalculator.Compute(1, "D05", samples, On with { IsolatedClusterSeconds = 15 }).Stays) is var s
            ? (Clock(s.StartUtc), Clock(s.EndUtc)) : default);
    }
}
