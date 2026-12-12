using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core;
using RMTecnologia.ArgusMetadataCollector.Core.Analytics;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class AnalyticsReportTests
{
    private const string Aoa = "tnsaxis:CameraApplicationPlatform/ObjectAnalytics/";
    private static readonly DateTime T0 = new(2026, 12, 12, 14, 0, 0, DateTimeKind.Utc);

    private static KeyValuePair<string, string?>[] Items(params string[] pairs) =>
        pairs.Select(p => p.Split('=', 2)).Select(p => KeyValuePair.Create(p[0], (string?)p[1])).ToArray();

    private static AnalyticsSample Scenario(double seconds, string suffix, string[] data, string scenario = "1",
        PropertyOperation op = PropertyOperation.Absent, int session = 1) =>
        new(1, session, T0.AddSeconds(seconds), $"{Aoa}Device1Scenario{scenario}{suffix}", op, 1, scenario, suffix, Items(), Items(data));

    private static AnalyticsSample Generic(double seconds, string topic, string source, string[] data, PropertyOperation op = PropertyOperation.Changed) =>
        new(2, 1, T0.AddSeconds(seconds), topic, op, null, null, null, Items(source), Items(data));

    private static string[] Crossing(int total, string reset, string name = "Porta") =>
        new[] { "scenarioType=CrosslineCounting", $"scenario={name}", $"total={total}", $"totalHuman={total}", "reason=human", $"resetTime={reset}" };

    private static AnalyticsReport Compute(params AnalyticsSample[] samples)
    {
        var calculator = new AnalyticsCalculator(T0, T0.AddHours(24), 120);
        foreach (var s in samples)
            calculator.Add(s);
        return calculator.Build();
    }

    internal static IEnumerable<MetadataEvent> CrosslineSample(int cameraId)
    {
        foreach (var line in File.ReadLines(Samples.PathOf("crossline-in-out.jsonl")))
        {
            var e = JsonDocument.Parse(line).RootElement;
            DateTime Utc(string name) => DateTime.Parse(e.GetProperty(name).GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal);
            yield return new MetadataEvent
            {
                RawMessage = new RawMessage
                {
                    CameraId = cameraId, ReceivedAtUtc = Utc("receivedAtUtc"), Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                    PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
                },
                Kind = MetadataEventKind.Notification, CameraId = cameraId, ReceivedAtUtc = Utc("receivedAtUtc"), CameraTimeUtc = Utc("cameraTimeUtc"),
                Topic = e.GetProperty("topic").GetString(), Operation = PropertyOperation.Absent, AnalyticsDevice = 1,
                ScenarioKey = e.GetProperty("scenarioKey").GetString(), AnalyticsEventType = e.GetProperty("analyticsEventType").GetString(),
                Items = e.GetProperty("data").EnumerateArray().Select((i, n) => new MetadataEventItem
                {
                    Group = MessageItemGroup.Data, Ordinal = n, Name = i.GetProperty("name").GetString()!, Value = i.GetProperty("value").GetString()
                }).ToList()
            };
        }
    }

    /// <summary>Coleta real de 12/12/2026: regras IN e OUT, com uma entrada antes de a coleta recomeçar.</summary>
    [Fact]
    public async Task Real_in_out_collection_is_counted_and_never_becomes_a_dock_stay()
    {
        await using var db = await TestDatabase.CreateAsync();
        await using var scope = db.Scope();
        var sp = scope.ServiceProvider;
        var camera = await sp.GetRequiredService<ICameraService>().CreateAsync("Portaria", "127.0.0.1", 554, 443);
        var docks = sp.GetRequiredService<IDockMappingService>();
        await docks.CreateAsync(camera.Id, "1", "D01", T0.AddDays(-1), null);
        var ctx = sp.GetRequiredService<CollectorDbContext>();
        ctx.MetadataEvents.AddRange(CrosslineSample(camera.Id));
        await ctx.SaveChangesAsync();
        var analytics = sp.GetRequiredService<IAnalyticsReportService>();

        // O reset de OUT (meia-noite) é anterior ao período: só os 3 recebidos. O de IN (11:31:56) é posterior: o primeiro entra pelo acumulado.
        var report = await analytics.ComputeAsync(new AnalyticsQuery(camera.Id, T0, T0.AddHours(1)));
        Assert.Equal(new AnalyticsFlow(4, 3, 1), report.Flow);
        Assert.Equal(2, report.Rules.Count);
        var entry = report.Rules[0];
        Assert.Equal(("IN", AnalyticsRuleKind.Counting, CountingDirection.In, 4L), (entry.Name, entry.Kind, entry.Direction, entry.Value));
        Assert.Equal(4, entry.Classes["Human"]);
        Assert.Equal(new CountingDetails(new DateTime(2026, 12, 12, 14, 31, 56, DateTimeKind.Utc), false, 1, 0, 3, 0), entry.Counting);
        Assert.Equal(new AnalyticsBucket(T0, 4), Assert.Single(entry.Buckets));
        Assert.Equal(new CountingDetails(report.Rules[1].FirstEventUtc, false, 0, 0, 3, 0), report.Rules[1].Counting);
        Assert.Equal(3, report.Rules[1].Classes["Human"]);

        // Com o período desde antes da meia-noite, o acumulado de OUT pertence inteiro a ele, mas 8 ficam sem hora.
        var day = await analytics.ComputeAsync(new AnalyticsQuery(null, T0.AddHours(-12), T0.AddHours(1)));
        Assert.Equal(new AnalyticsFlow(4, 11, -7), day.Flow);
        Assert.Equal(T0.AddHours(-11), day.Rules[1].Counting!.SinceUtc);
        Assert.Equal(8, day.Rules[1].Counting!.Unplaced);
        Assert.Equal(3, Assert.Single(day.Rules[1].Buckets).Value);

        var stays = await sp.GetRequiredService<IDockStayService>().ComputeAsync(new DockStayQuery(camera.Id, null, T0, T0.AddHours(1)));
        Assert.Empty(stays.Stays);
        await Assert.ThrowsAsync<BusinessRuleException>(() => docks.CreateAsync(camera.Id, "2", "D02", T0, null));
        var known = (await docks.ListScenariosAsync(camera.Id)).Single(s => s.ScenarioKey == "2");
        Assert.False(known.Mappable);
        Assert.Equal("CrosslineCounting", known.ScenarioType);
    }

    [Fact]
    public void Counting_handles_resets_duplicates_and_renamed_rules()
    {
        const string r1 = "2026-12-12T00:00:00.000-0300", r2 = "2026-12-12T11:30:00.000-0300";
        var report = Compute(
            Scenario(0, "", Crossing(50, r1)), Scenario(0, "Passthrough", new[] { "triggerTime=x" }), Scenario(10, "", Crossing(51, r1)),
            Scenario(10, "", Crossing(51, r1), session: 2), Scenario(20, "", Crossing(54, r1)), Scenario(1900, "", Crossing(1, r2)),
            Scenario(2000, "", Crossing(1, r2, "Outra")));

        Assert.Equal(2, report.Rules.Count);
        var rule = report.Rules.Single(r => r.Name == "Porta");
        Assert.Equal(6, rule.Value);
        Assert.Equal(6, rule.Classes["Human"]);
        Assert.Equal(2, rule.Counting!.WithoutEvent);
        Assert.Equal(CountingDirection.None, rule.Direction);
        Assert.Null(report.Flow);
    }

    [Fact]
    public void Counting_uses_minute_summaries_when_crossings_were_not_collected()
    {
        string[] Interval(int minute, int total) => new[]
        {
            "scenarioType=CrosslineCounting", "scenario=IN", $"total={total}", $"totalCar={total}",
            $"start=2026-12-12T11:{minute:00}:00.000-0300", $"end=2026-12-12T11:{minute + 1:00}:00.000-0300"
        };
        var rule = Assert.Single(Compute(Scenario(60, "EventInterval", Interval(0, 2)), Scenario(60, "EventInterval", Interval(0, 2), session: 2),
            Scenario(120, "EventInterval", Interval(1, 3))).Rules);

        Assert.Equal(5, rule.Value);
        Assert.Equal(5, rule.Classes["Car"]);
        Assert.True(rule.Counting!.FromIntervals);
    }

    [Fact]
    public void Occupancy_reports_peak_and_time_and_stops_at_silence()
    {
        string[] Count(int n) => new[] { "scenarioType=OccupancyInArea", "scenario=Fila", $"total={n}", $"totalHuman={n}" };
        var rule = Assert.Single(Compute(
            Scenario(-5, "Threshold", new[] { "active=1" }), Scenario(0, "", Count(1)), Scenario(60, "", Count(3)), Scenario(90, "", Count(0)),
            Scenario(500, "", Count(1)), Scenario(1000, "", Count(0))).Rules);

        Assert.Equal(AnalyticsRuleKind.Occupancy, rule.Kind);
        Assert.Equal(3, rule.Value);
        Assert.Equal(90, rule.ActiveSeconds!.Value, 3);
        Assert.Equal(1, rule.Interrupted);
        Assert.Equal(0, rule.CurrentOccupancy);
        Assert.Equal(1, rule.Alerts);
    }

    [Fact]
    public void Other_analytics_are_measured_by_state_or_occurrence()
    {
        const string vmd = "tnsaxis:CameraApplicationPlatform/VMD/Camera1Profile1", plate = "tnsaxis:CameraApplicationPlatform/ALPV.Update";
        var report = Compute(
            Generic(-1000, vmd, "Profile=1", new[] { "active=1" }, PropertyOperation.Initialized),
            Generic(0, vmd, "Profile=1", new[] { "active=0" }),
            Generic(10, vmd, "Profile=1", new[] { "active=1" }), Generic(40, vmd, "Profile=1", new[] { "active=0" }),
            Generic(100, vmd, "Profile=1", new[] { "active=1" }),
            Generic(5, plate, "Lane=1", new[] { "text=X" }), Generic(6, plate, "Lane=1", new[] { "text=Y" }), Generic(6, plate, "Lane=2", new[] { "text=Z" }));

        var state = report.Rules.Single(r => r.Kind == AnalyticsRuleKind.State);
        Assert.Equal(2, state.Value);
        Assert.Equal(30, state.ActiveSeconds!.Value, 3);
        Assert.Equal(T0.AddSeconds(100), state.ActiveSinceUtc);
        Assert.Equal(new long[] { 2, 1 }, report.Rules.Where(r => r.Kind == AnalyticsRuleKind.Event).Select(r => r.Value));
    }

    [Theory]
    [InlineData("IN", CountingDirection.In)]
    [InlineData("Portaria - out", CountingDirection.Out)]
    [InlineData("Saída 2", CountingDirection.Out)]
    [InlineData("Interno", CountingDirection.None)]
    [InlineData("IN/OUT", CountingDirection.None)]
    [InlineData(null, CountingDirection.None)]
    public void Direction_comes_from_a_whole_word(string? name, CountingDirection expected) =>
        Assert.Equal(expected, AnalyticsCalculator.DirectionOf(name));

    [Fact]
    public async Task Api_validates_period_and_returns_report()
    {
        await using var host = await ApiHost.StartAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/analytics?from=xx")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client.GetAsync("/api/analytics?from=01/01/2026&to=01/03/2026")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/api/analytics?includeSystemEvents=true")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await host.Client.GetAsync("/swagger/analytics/swagger.json")).StatusCode);
    }
}
