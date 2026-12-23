using System.Globalization;
using System.Net;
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

public class DockStayTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 11, 0, 0, DateTimeKind.Utc);
    private static readonly DockStayParameters Defaults = Parameters(5, 60);

    private static DockStayParameters Parameters(int tolerance, int minimum) =>
        new(tolerance, minimum, 120, "total", DockStaySettings.DefaultLevels);

    private static DockSample At(double seconds, string scenario, int? count) => new(T0.AddSeconds(seconds), scenario, count);

    private static IEnumerable<DockSample> Heartbeat(double from, double to, string scenario = "1")
    {
        for (var s = from; s <= to; s += 60)
            yield return At(s, scenario, null);
    }

    [Fact]
    public void Short_drops_are_merged_and_long_empty_period_closes_the_stay()
    {
        var samples = new List<DockSample>
        {
            At(0, "1", 0), At(10, "1", 1), At(100, "1", 0), At(101.1, "1", 1), At(500, "1", 0), At(504, "1", 1),
            At(900, "1", 0), At(1000, "1", 1), At(1200, "1", 0)
        };
        samples.AddRange(Heartbeat(0, 1300));

        var result = DockStayCalculator.Compute(1, "D01", samples, Defaults);

        Assert.Equal(2, result.Stays.Count);
        var first = result.Stays[0];
        Assert.Equal(T0.AddSeconds(10), first.StartUtc);
        Assert.Equal(T0.AddSeconds(900), first.EndUtc);
        Assert.Equal(DockStayEnd.Closed, first.End);
        Assert.False(first.StartUncertain);
        Assert.Equal(2, first.DropsMerged);
        Assert.Equal(4, first.LongestDropSeconds, 3);
        Assert.Equal("Amarelo", first.Level);
        Assert.Equal(200, result.Stays[1].DurationSeconds, 3);
    }

    [Fact]
    public void Any_mapped_scenario_keeps_the_dock_occupied()
    {
        var samples = new[] { At(0, "1", 1), At(30, "2", 1), At(40, "1", 0), At(100, "2", null), At(200, "2", 0), At(201, "1", 0) };

        var stay = Assert.Single(DockStayCalculator.Compute(1, "D01", samples, Defaults).Stays);

        Assert.Equal(T0, stay.StartUtc);
        Assert.Equal(T0.AddSeconds(200), stay.EndUtc);
        Assert.Equal(0, stay.DropsMerged);
        Assert.True(stay.StartUncertain);
    }

    [Fact]
    public void Short_occupations_are_discarded_and_counted()
    {
        var samples = new[] { At(0, "1", 0), At(10, "1", 1), At(40, "1", 0), At(100, "1", 1), At(170, "1", 0) };

        var result = DockStayCalculator.Compute(1, "D01", samples, Defaults);

        Assert.Equal(1, result.Discarded);
        Assert.Equal(70, Assert.Single(result.Stays).DurationSeconds, 3);
    }

    [Fact]
    public void Silence_interrupts_the_stay_and_next_start_is_uncertain()
    {
        var samples = new List<DockSample> { At(0, "1", 0), At(10, "1", 1) };
        samples.AddRange(Heartbeat(60, 300));
        samples.Add(At(1000, "1", 1));
        samples.AddRange(Heartbeat(1060, 1200));

        var stays = DockStayCalculator.Compute(1, "D01", samples, Defaults).Stays;

        Assert.Equal(2, stays.Count);
        Assert.Equal(DockStayEnd.Interrupted, stays[0].End);
        Assert.Equal(T0.AddSeconds(300), stays[0].EndUtc);
        Assert.Equal(DockStayEnd.Open, stays[1].End);
        Assert.True(stays[1].StartUncertain);
        Assert.Equal(T0.AddSeconds(1180), stays[1].EndUtc);
    }

    [Theory]
    [InlineData(29, null)]
    [InlineData(30, "Amarelo")]
    [InlineData(2459, "Amarelo")]
    [InlineData(2460, "Laranja")]
    [InlineData(3360, "Vermelho")]
    [InlineData(4260, "Roxo")]
    public void Level_follows_the_configured_ranges(double seconds, string? expected) =>
        Assert.Equal(expected, DockStayCalculator.LevelOf(seconds, DockStaySettings.DefaultLevels));

    /// <summary>Coleta real de 2 h da D01 (cenários 1 a 5, 11/12/2026 07:56–09:56): a contagem cai a zero centenas de vezes.</summary>
    [Fact]
    public void Real_collection_yields_two_stays_with_five_second_tolerance()
    {
        var samples = File.ReadLines(Samples.PathOf("d01-2h-amostras.csv")).Skip(1)
            .Select(l => l.Split(';'))
            .Select(c => new DockSample(DateTime.Parse(c[0], CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal),
                c[1], c[2].Length == 0 ? int.Parse(c[3], CultureInfo.InvariantCulture) : null))
            .Where(s => s.TimeUtc >= new DateTime(2026, 12, 11, 10, 56, 0, DateTimeKind.Utc))
            .ToList();

        var result = DockStayCalculator.Compute(1, "D01", samples, Defaults);
        var brt = result.Stays.Select(s => (Start: s.StartUtc.AddHours(-3).ToString("HH:mm:ss"), Minutes: (int)(s.DurationSeconds / 60), s.Level, s.End)).ToList();

        Assert.Equal(2, brt.Count);
        Assert.Equal(("07:59:38", 22, "Amarelo", DockStayEnd.Closed), brt[0]);
        Assert.Equal("08:31:43", brt[1].Start);
        Assert.True(brt[1].Minutes >= 84);
        Assert.Equal("Roxo", brt[1].Level);
        Assert.Equal(DockStayEnd.Open, brt[1].End);
        Assert.True(result.Stays.All(s => s.LongestDropSeconds <= 5));

        var green = DockStayCalculator.Compute(1, "D01", samples, Parameters(30, 60)).Stays;
        Assert.Equal(new[] { ("07:59:38", "08:27:18"), ("08:28:12", "aberta") },
            green.Select(s => (s.StartUtc.AddHours(-3).ToString("HH:mm:ss"), s.End == DockStayEnd.Open ? "aberta" : s.EndUtc.AddHours(-3).ToString("HH:mm:ss"))));
    }

    [Fact]
    public async Task Service_uses_only_scenarios_mapped_to_the_dock_and_exports_csv()
    {
        await using var db = await TestDatabase.CreateAsync();
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var camera = await sp.GetRequiredService<ICameraService>().CreateAsync("Doca", "127.0.0.1", 554, 443);
        var docks = sp.GetRequiredService<IDockMappingService>();
        await docks.CreateAsync(camera.Id, "1", "D01", T0.AddHours(-1), null);
        await docks.CreateAsync(camera.Id, "2", "D01", T0.AddHours(-1), null);

        var ctx = sp.GetRequiredService<CollectorDbContext>();
        void Add(double seconds, string scenario, string? total, string? type = "", PropertyOperation op = PropertyOperation.Absent)
        {
            var time = T0.AddSeconds(seconds);
            var raw = new RawMessage
            {
                CameraId = camera.Id, ReceivedAtUtc = time.AddSeconds(1), Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
            };
            var e = new MetadataEvent
            {
                RawMessage = raw, CameraId = camera.Id, ReceivedAtUtc = raw.ReceivedAtUtc, CameraTimeUtc = time, ScenarioKey = scenario,
                AnalyticsEventType = type, Operation = op
            };
            if (total is not null)
                e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Ordinal = 0, Name = "total", Value = total });
            ctx.MetadataEvents.Add(e);
        }
        Add(0, "1", "1");
        Add(40, "1", "0");
        Add(41, "2", "1");
        Add(150, "2", "0");
        Add(10, "3", "1");
        Add(400, "3", "0");
        Add(100, "1", null);
        Add(-86400 * 5, "1", null, "Threshold", PropertyOperation.Initialized);
        await ctx.SaveChangesAsync();

        var stays = sp.GetRequiredService<IDockStayService>();
        var report = await stays.ComputeAsync(new DockStayQuery(camera.Id, "d01", T0.AddMinutes(-10), T0.AddMinutes(30)));

        var stay = Assert.Single(report.Stays);
        Assert.Equal("D01", stay.DockCode);
        Assert.Equal(150, stay.DurationSeconds, 3);
        Assert.Equal(1, stay.DropsMerged);
        var summary = Assert.Single(report.Docks);
        Assert.Equal(new[] { "1", "2" }, summary.Scenarios);
        Assert.Equal(1, summary.IgnoredSamples);
        Assert.Equal(T0, summary.FirstDataUtc);
        Assert.Equal(60, report.Parameters.GapToleranceSeconds); // Padrão do coletor desde 17/12/2026.

        using var csv = new MemoryStream();
        await stays.WriteCsvAsync(report, csv);
        var lines = Encoding.UTF8.GetString(csv.ToArray()).TrimStart('﻿').Split("\r\n", StringSplitOptions.RemoveEmptyEntries)
            .SelectMany(l => l.Split('\n', StringSplitOptions.RemoveEmptyEntries)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.StartsWith("camera_id;dock_code;start_utc", lines[0]);
        Assert.Contains(";D01;", lines[1]);
        Assert.Contains(";00:02:30;Amarelo;Closed;true;1;1.0;60;60", lines[1]);

        await Assert.ThrowsAsync<ArgumentException>(() => stays.ComputeAsync(new DockStayQuery(null, null, T0, T0)));
        await Assert.ThrowsAsync<ArgumentException>(() => stays.ComputeAsync(new DockStayQuery(null, null, T0, T0.AddHours(1), 601)));
    }

    [Fact]
    public async Task Api_validates_period_and_returns_csv()
    {
        await using var host = await ApiHost.StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/dock-stays?from=xx")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/dock-stays")).StatusCode);
        var csv = await host.Client.GetAsync("/api/dock-stays/export/csv?gapToleranceSeconds=5&minimumDurationSeconds=60");
        Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
        Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
    }

    /// <summary>
    /// Fotos que confirmam o caminhão mantêm a permanência numa queda maior que a tolerância, sem juntar o caminhão seguinte, que pode entrar
    /// 63 s depois da saída (D05, 23/12/2026 04:17).
    /// </summary>
    [Fact]
    public void Photo_proofs_bridge_a_long_drop_but_not_the_next_truck()
    {
        var start = new DateTime(2026, 12, 23, 7, 0, 0, DateTimeKind.Utc);
        DockSample S(int second, int count) => new(start.AddSeconds(second), "1", count);
        DateTime[] Proofs(params int[] seconds) => seconds.Select(x => start.AddSeconds(x)).ToArray();
        var parameters = Parameters(60, 60);
        // Uma leitura a cada 30 s, além das mudanças: sem silêncio da câmera.
        int CountAt(int t) => t < 300 || t is >= 408 and < 600 or >= 663 and < 900 ? 1 : 0;
        var samples = Enumerable.Range(0, 31).Select(i => i * 30).Concat(new[] { 408, 663 }).Order().Select(t => S(t, CountAt(t))).ToArray();

        var stays = DockStayCalculator.Compute(1, "D05", samples, parameters, null, Proofs(310, 330, 350, 370, 390, 605)).Stays;
        Assert.Equal(new[] { (0d, 605d), (663d, 900d) }, stays.Select(s => ((s.StartUtc - start).TotalSeconds, (s.EndUtc - start).TotalSeconds)));
        Assert.Equal(3, DockStayCalculator.Compute(1, "D05", samples, parameters).Stays.Count);

        // Ao vivo: a última confirmação vale por 30 s; depois, a doca libera e a saída é a última confirmação.
        var live = samples.Where(x => x.TimeUtc <= start.AddSeconds(390)).ToArray();
        var open = Assert.Single(DockStayCalculator.Compute(1, "D05", live, parameters, start.AddSeconds(400), Proofs(330, 355, 380)).Stays);
        Assert.Equal((DockStayEnd.Open, start.AddSeconds(300), start.AddSeconds(400)), (open.End, open.EmptySinceUtc, open.EndUtc));
        var closed = Assert.Single(DockStayCalculator.Compute(1, "D05", live, parameters, start.AddSeconds(411), Proofs(330, 355, 380)).Stays);
        Assert.Equal((DockStayEnd.Closed, start.AddSeconds(380)), (closed.End, closed.EndUtc));

        // Uma foto depois de a sequência se perder não reabre a permanência.
        Assert.Equal(DockStayEnd.Closed, Assert.Single(DockStayCalculator.Compute(1, "D05", live, parameters, start.AddSeconds(400), Proofs(310, 395)).Stays).End);
    }
}
