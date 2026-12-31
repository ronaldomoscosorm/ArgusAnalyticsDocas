using System.Text;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

/// <summary>Contagem conferida com o limite (<c>Threshold</c>) do mesmo cenário (coletor 1.0.42).</summary>
public class ThresholdStateTests
{
    private static readonly DateTime T0 = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);
    private static readonly DockStayParameters Defaults = new(60, 60, 120, "total", DockStaySettings.DefaultLevels);
    private static readonly IReadOnlyDictionary<string, bool> D05 = new Dictionary<string, bool> { ["1"] = true };   // "menos de 1": ativo = vazio

    private static DockSample At(double seconds, int? count) => new(T0.AddSeconds(seconds), "1", count);

    private static ThresholdReading Limit(double changed, bool active, double? received = null, bool initialized = false) =>
        new(T0.AddSeconds(changed), T0.AddSeconds(received ?? changed), "1", active, initialized);

    private static IEnumerable<DockSample> Heartbeat(double from, double to)
    {
        for (var s = from; s <= to; s += 60)
            yield return At(s, null);
    }

    /// <summary>Pares contagem → limite como os da D05: o limite desliga ~5 s depois da contagem 1 e liga ~30 s depois da contagem 0.</summary>
    private static (List<DockSample> Counts, List<ThresholdReading> Limits) History(int pairs, bool activeMeansEmpty)
    {
        var counts = new List<DockSample>();
        var limits = new List<ThresholdReading>();
        for (var i = 0; i < pairs; i++)
        {
            var start = i * 600.0;
            counts.Add(At(start, 1));
            limits.Add(Limit(start + 5, !activeMeansEmpty));
            counts.Add(At(start + 300, 0));
            limits.Add(Limit(start + 330, activeMeansEmpty));
        }
        return (counts, limits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void The_meaning_of_the_limit_is_learned_from_the_events(bool activeMeansEmpty)
    {
        var (counts, limits) = History(6, activeMeansEmpty);
        Assert.Equal(activeMeansEmpty, ThresholdStateFilter.ActiveMeansEmpty(counts, limits));

        var (few, fewLimits) = History(4, activeMeansEmpty);                     // 8 votos: pouco para confiar
        Assert.Null(ThresholdStateFilter.ActiveMeansEmpty(few, fewLimits));

        limits.AddRange(History(6, !activeMeansEmpty).Limits.Select(l => l with { ChangedUtc = l.ChangedUtc.AddSeconds(1) }));
        Assert.Null(ThresholdStateFilter.ActiveMeansEmpty(counts, limits));     // sem acordo, não é usado
    }

    /// <summary>
    /// D05 em 31/12/2026: a contagem foi a 1 às 07:27:34 com a vaga vazia e parou ali; o limite dizia "vazio". Até a 1.0.41, a doca ficava ocupada até
    /// a câmera mandar a contagem de novo (33 min depois).
    /// </summary>
    [Fact]
    public void A_count_stuck_on_occupied_ends_when_the_limit_says_empty()
    {
        var samples = new List<DockSample> { At(0, 0), At(34, 1) };
        samples.AddRange(Heartbeat(60, 1800));
        var limits = new[] { Limit(40, false), Limit(1281, true, initialized: true, received: 1282) };

        var before = DockStayCalculator.Compute(1, "D05", samples, Defaults, T0.AddSeconds(1800));
        var after = DockStayCalculator.Compute(1, "D05",
            ThresholdStateFilter.Apply(samples, limits, D05, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), out var corrections, out _),
            Defaults, T0.AddSeconds(1800));

        Assert.Equal(DockStayEnd.Open, Assert.Single(before.Stays).End);
        var stay = Assert.Single(after.Stays);
        Assert.Equal((T0.AddSeconds(34), T0.AddSeconds(1281), DockStayEnd.Closed), (stay.StartUtc, stay.EndUtc, stay.End));
        Assert.Equal(1, corrections);
    }

    /// <summary>O limite que acompanha a contagem (normal, segundos depois dela) não muda nada.</summary>
    [Fact]
    public void A_limit_that_agrees_with_the_count_changes_nothing()
    {
        var samples = new List<DockSample> { At(0, 0), At(100, 1), At(400, 0), At(405, 1), At(900, 0) };
        samples.AddRange(Heartbeat(0, 1200));
        var limits = new[] { Limit(105, false), Limit(430, true), Limit(410, false), Limit(930, true) };

        var result = ThresholdStateFilter.Apply(samples, limits, D05, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), out var corrections, out var bridges);

        Assert.Equal((0, 0), (corrections, bridges));
        Assert.Equal(samples.Count, result.Count);
    }

    /// <summary>
    /// D05 em 31/12/2026, 08:05: o coletor parou 9 min com o caminhão na vaga. Ao voltar, a câmera repetiu o limite ("ocupado", última mudança às
    /// 08:03:39), mas não a contagem. Até a 1.0.41 a permanência ficava "Interrompida" e a doca em SEM DADOS; agora continua.
    /// </summary>
    [Fact]
    public void After_a_restart_the_repeated_limit_keeps_the_stay()
    {
        var samples = new List<DockSample> { At(0, 0), At(218, 1) };
        samples.AddRange(Heartbeat(60, 300));
        samples.AddRange(Heartbeat(900, 1500));
        var limits = new[] { Limit(219, false), Limit(219, false, received: 891, initialized: true) };

        var before = DockStayCalculator.Compute(1, "D05", samples, Defaults, T0.AddSeconds(1500)).Stays;
        var after = DockStayCalculator.Compute(1, "D05",
            ThresholdStateFilter.Apply(samples, limits, D05, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), out _, out var bridges),
            Defaults, T0.AddSeconds(1500)).Stays;

        Assert.Equal(DockStayEnd.Interrupted, before[0].End);
        var stay = Assert.Single(after);
        Assert.Equal((T0.AddSeconds(218), DockStayEnd.Open, false), (stay.StartUtc, stay.End, stay.StartUncertain));
        Assert.Equal(1, bridges);
    }

    /// <summary>Se o estado mudou enquanto o coletor esteve parado, não há como saber quando: a permanência fica "Interrompida", como antes.</summary>
    [Fact]
    public void A_change_while_the_collector_was_stopped_is_not_bridged()
    {
        var samples = new List<DockSample> { At(0, 0), At(218, 1) };
        samples.AddRange(Heartbeat(60, 300));
        samples.AddRange(Heartbeat(900, 1500));
        var limits = new[] { Limit(219, false), Limit(600, true, received: 891, initialized: true) };

        var result = ThresholdStateFilter.Apply(samples, limits, D05, TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), out var corrections, out var bridges);
        var stays = DockStayCalculator.Compute(1, "D05", result, Defaults, T0.AddSeconds(1500)).Stays;

        Assert.Equal((1, 0), (corrections, bridges));                            // vazia desde 600 s: a contagem 0 entra, sem preencher o silêncio
        Assert.Equal(DockStayEnd.Interrupted, Assert.Single(stays).End);
    }

    /// <summary>O serviço aprende o sentido nos eventos gravados e aplica as duas regras ao calcular a doca.</summary>
    [Fact]
    public async Task The_service_learns_the_limit_and_frees_a_stuck_dock()
    {
        await using var db = await TestDatabase.CreateAsync();
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var camera = await sp.GetRequiredService<ICameraService>().CreateAsync("Doca", "127.0.0.1", 554, 443);
        await sp.GetRequiredService<IDockMappingService>().CreateAsync(camera.Id, "1", "D05", T0.AddDays(-4), null);
        var ctx = sp.GetRequiredService<CollectorDbContext>();
        void Add(double seconds, string? total, string? active = null, PropertyOperation op = PropertyOperation.Absent, double? received = null)
        {
            var time = T0.AddSeconds(seconds);
            var raw = new RawMessage
            {
                CameraId = camera.Id, ReceivedAtUtc = T0.AddSeconds(received ?? seconds), Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
            };
            var e = new MetadataEvent
            {
                RawMessage = raw, CameraId = camera.Id, ReceivedAtUtc = raw.ReceivedAtUtc, CameraTimeUtc = time, ScenarioKey = "1",
                AnalyticsEventType = active is null ? "" : "Threshold", Operation = op
            };
            e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Ordinal = 0, Name = active is null ? "total" : "active", Value = active ?? total! });
            ctx.MetadataEvents.Add(e);
        }
        for (var i = 0; i < 8; i++)                                              // dia anterior: o limite liga com a vaga vazia
        {
            var start = -86400 + i * 900.0;
            Add(start, "1");
            Add(start + 5, null, "0");
            Add(start + 400, "0");
            Add(start + 430, null, "1");
        }
        Add(0, "0");
        Add(34, "1");                                                            // contado por um instante e nunca mais
        Add(39, null, "0");
        for (var s = 60; s <= 1800; s += 60)
            ctx.MetadataEvents.Add(new MetadataEvent
            {
                RawMessage = new RawMessage
                {
                    CameraId = camera.Id, ReceivedAtUtc = T0.AddSeconds(s), Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                    PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
                },
                CameraId = camera.Id, ReceivedAtUtc = T0.AddSeconds(s), CameraTimeUtc = T0.AddSeconds(s), ScenarioKey = "1", AnalyticsEventType = "EventInterval",
                Operation = PropertyOperation.Absent
            });
        Add(1281, null, "1", PropertyOperation.Initialized, received: 1282);    // o coletor reconectou: a câmera repete "vazio"
        await ctx.SaveChangesAsync();

        var report = await sp.GetRequiredService<IDockStayService>().ComputeAsync(new DockStayQuery(camera.Id, "D05", T0.AddMinutes(-5), T0.AddMinutes(31),
            AsOfUtc: T0.AddSeconds(1800)));

        var stay = Assert.Single(report.Stays, s => s.StartUtc >= T0);
        Assert.Equal((T0.AddSeconds(34), T0.AddSeconds(1281), DockStayEnd.Closed), (stay.StartUtc, stay.EndUtc, stay.End));
    }
}
