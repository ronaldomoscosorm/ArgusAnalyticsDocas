using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Quality;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class DetectionQualityTests
{
    private static readonly DateTime T0 = new(2026, 12, 17, 4, 0, 0, DateTimeKind.Utc);
    private static readonly DockStayParameters Parameters = new(60, 60, 120, "total", DockStaySettings.DefaultLevels);

    /// <summary>Leituras a cada 20 s, como a câmera envia: cada trecho (início, fim, contagem) em segundos a partir de T0.</summary>
    private static List<(double At, int Count)> Feed(params (double From, double To, int Count)[] spans)
    {
        var counts = new List<(double, int)>();
        foreach (var (from, to, count) in spans)
            for (var t = from; t < to; t += 20)
                counts.Add((t, count));
        return counts;
    }

    private static DockQuality Analyze(IEnumerable<(double At, int Count)> counts, DetectionQualitySettings? settings = null)
    {
        var samples = counts.Select(c => new DockSample(T0.AddSeconds(c.At), "1", c.Count)).ToList();
        var result = DockStayCalculator.Compute(1, "D01", samples, Parameters);
        return DetectionQualityAnalyzer.Analyze(new DockSamples(1, "D01", new[] { "1" }, samples, 0), result.Stays, result.Discarded, Parameters,
            settings ?? new DetectionQualitySettings());
    }

    [Fact]
    public void Clean_stay_has_no_findings()
    {
        var q = Analyze(Feed((0, 10, 0), (10, 1000, 1), (1000, 1200, 0)));
        Assert.Equal(QualitySeverity.Ok, q.Severity);
        Assert.Equal("ok", Assert.Single(q.Findings).Code);
        Assert.Equal((1, 0, 1), (q.Stays, q.Drops, q.MaxCount));
    }

    [Fact]
    public void Neighbours_counted_in_the_bay_raise_over_count()
    {
        // 1000 s ocupada, 300 s deles contando 3 veículos.
        var q = Analyze(Feed((0, 10, 0), (10, 200, 1), (200, 500, 3), (500, 1010, 1), (1010, 1200, 0)));
        var finding = Assert.Single(q.Findings, f => f.Code == "over-count");
        Assert.Equal(QualitySeverity.Alert, finding.Severity);
        Assert.Equal(300, q.OverCountSeconds, 3);
        Assert.Equal(3, q.MaxCount);
        Assert.Contains("até 3 veículos", finding.Message);
    }

    [Fact]
    public void Drop_close_to_the_tolerance_and_flicker_are_reported()
    {
        // Queda de 50 s (tolerância 60) e 30 quedas de 2 s.
        var counts = Feed((0, 100, 1), (100, 150, 0), (150, 200, 1));
        for (var t = 200; t < 800; t += 20) { counts.Add((t, 0)); counts.Add((t + 2, 1)); }
        counts.AddRange(Feed((800, 900, 1), (900, 1100, 0)));
        var q = Analyze(counts);
        Assert.Contains(q.Findings, f => f.Code == "near-limit" && f.Message.Contains("50 s"));
        Assert.Contains(q.Findings, f => f.Code == "flicker");
        Assert.Equal(31, q.Drops);
        Assert.Equal(50, q.LongestDropSeconds, 3);
        Assert.Equal(110, q.ZeroSecondsInStays, 3);
        Assert.Equal(QualitySeverity.Warning, q.Severity);
    }

    [Fact]
    public void Stay_restarting_right_after_the_previous_is_a_suspect_split()
    {
        // 70 s de vaga vazia: passa da tolerância de 60 s e vira duas permanências.
        var q = Analyze(Feed((0, 600, 1), (600, 670, 0), (670, 1500, 1), (1500, 1700, 0)));
        Assert.Equal(2, q.Stays);
        var split = Assert.Single(q.Splits);
        Assert.Equal(70, split.GapSeconds, 3);
        Assert.Equal(QualitySeverity.Alert, Assert.Single(q.Findings, f => f.Code == "split").Severity);
    }

    [Fact]
    public void Short_occupancies_interruptions_and_missing_data()
    {
        // Seis veículos cruzando a vaga por 10 s cada.
        var spans = new List<(double, double, int)>();
        for (var i = 0; i < 6; i++) { spans.Add((i * 300, i * 300 + 10, 1)); spans.Add((i * 300 + 10, (i + 1) * 300, 0)); }
        var crossing = Analyze(Feed(spans.ToArray()));
        Assert.Equal(6, crossing.ShortOccupancies);
        Assert.Contains(crossing.Findings, f => f.Code == "short");

        // Ocupada e depois 10 min sem nenhum dado: interrompida.
        var silent = Analyze(Feed((0, 200, 1), (800, 900, 1), (900, 1100, 0)));
        Assert.Contains(silent.Findings, f => f.Code == "interrupted" && f.Severity == QualitySeverity.Alert);

        var empty = Analyze(Array.Empty<(double, int)>());
        Assert.Equal("no-data", Assert.Single(empty.Findings).Code);
    }

    [Fact]
    public async Task Service_analyzes_recorded_events_of_each_dock()
    {
        await using var database = await TestDatabase.CreateAsync();
        await using var scope = database.Scope();
        var services = scope.ServiceProvider;
        var camera = await services.GetRequiredService<ICameraService>().CreateAsync("Doca", "127.0.0.1", 554, 443);
        await services.GetRequiredService<IDockMappingService>().CreateAsync(camera.Id, "1", "D01", T0.AddDays(-1), null);
        var db = services.GetRequiredService<CollectorDbContext>();
        foreach (var (at, count) in Feed((0, 10, 0), (10, 300, 1), (300, 700, 2), (700, 1010, 1), (1010, 1300, 0)))
        {
            var time = T0.AddSeconds(at);
            var raw = new RawMessage { CameraId = camera.Id, ReceivedAtUtc = time, Format = "xml", Payload = new byte[] { 1 }, PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed };
            var e = new MetadataEvent { RawMessage = raw, CameraId = camera.Id, ReceivedAtUtc = time, CameraTimeUtc = time, ScenarioKey = "1", AnalyticsEventType = "" };
            e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = count.ToString() });
            db.MetadataEvents.Add(e);
        }
        await db.SaveChangesAsync();

        var report = await services.GetRequiredService<IDetectionQualityService>().AnalyzeAsync(T0.AddMinutes(-5), T0.AddHours(1), null);

        var dock = Assert.Single(report.Docks);
        Assert.Equal(("D01", 1, 2), (dock.DockCode, dock.Stays, dock.MaxCount));
        Assert.Equal(400, dock.OverCountSeconds, 3);
        Assert.Equal(QualitySeverity.Alert, report.Severity);
        Assert.Equal(60, report.GapToleranceSeconds);
        await Assert.ThrowsAsync<ArgumentException>(() => services.GetRequiredService<IDetectionQualityService>().AnalyzeAsync(T0, T0, null));
    }
}
