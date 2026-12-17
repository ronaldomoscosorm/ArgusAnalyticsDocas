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
}
