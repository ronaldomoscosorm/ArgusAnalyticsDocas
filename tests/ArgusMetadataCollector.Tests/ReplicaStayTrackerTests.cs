using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
using RMTecnologia.ArgusMetadataCollector.Core.Models;
using RMTecnologia.ArgusMetadataCollector.Core.Models.Entities;
using RMTecnologia.ArgusMetadataCollector.Core.Replication;
using RMTecnologia.ArgusMetadataCollector.Core.Services;
using Xunit;

namespace RMTecnologia.ArgusMetadataCollector.Tests;

public class ReplicaStayTrackerTests
{
    /// <summary>Réplica em memória com a mesma regra de substituição do Postgres.</summary>
    private sealed class Replica(LongStayYard yard)
    {
        private readonly Dictionary<(int, string, DateTime), DockStay> _rows = new();
        private DateTime? _lastSuccess;

        public ReplicaStayTracker Tracker { get; set; } = new();
        public IEnumerable<DockStay> Rows => _rows.Values.OrderBy(x => x.DockCode).ThenBy(x => x.StartUtc);
        public string[] Summary => Rows.Select(x => $"{x.DockCode} {x.DurationSeconds:0} {x.End} {x.DropsMerged}").ToArray();

        public async Task RunAsync(int minutes, bool fail = false)
        {
            var now = yard.T0.AddMinutes(minutes);
            await using var scope = yard.Db.Scope();
            var mappings = await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().DockMappings.AsNoTracking().ToListAsync();
            var batch = await Tracker.ComputeAsync(scope.ServiceProvider.GetRequiredService<IDockStayService>(), mappings, new DockStaySettings(),
                TimeSpan.FromHours(12), _lastSuccess, now, CancellationToken.None);
            if (fail)
                return;
            foreach (var key in _rows.Keys.Where(k => k.Item3 >= (batch.Docks.FirstOrDefault(d => (d.CameraId, d.DockCode) == (k.Item1, k.Item2))?.FromUtc ?? batch.FromUtc)).ToList())
                _rows.Remove(key);
            foreach (var s in batch.Stays)
                _rows[(s.CameraId, s.DockCode, s.StartUtc)] = s;
            Tracker.Commit(batch, mappings);
            _lastSuccess = now;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stay_crossing_the_window_keeps_one_row_until_it_closes(bool restartEveryCycle)
    {
        await using var yard = await LongStayYard.CreateAsync();
        var replica = new Replica(yard);
        for (var minutes = 60; minutes <= 30 * 60; minutes += 15)
        {
            if (restartEveryCycle)
                replica.Tracker = new ReplicaStayTracker();
            await replica.RunAsync(minutes);
            Assert.All(replica.Rows.GroupBy(x => x.DockCode), g => Assert.True(g.Count() <= (minutes >= 20 * 60 ? 2 : 1)));
            if (minutes == 13 * 60)
                Assert.All(replica.Rows, x => Assert.Equal((yard.T0.AddMinutes(10), DockStayEnd.Open, 46200), (x.StartUtc, x.End, (int)x.DurationSeconds)));
        }
        Assert.Equal(LongStayYard.Expected, replica.Summary);
        Assert.All(replica.Rows, x => Assert.False(x.StartUncertain));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stay_open_before_a_long_outage_is_closed_afterwards(bool restarted)
    {
        await using var yard = await LongStayYard.CreateAsync();
        var replica = new Replica(yard);
        await replica.RunAsync(60);
        await replica.RunAsync(90, fail: true);
        if (restarted)
            replica.Tracker = new ReplicaStayTracker();
        await replica.RunAsync(30 * 60);
        Assert.Equal(LongStayYard.Expected, replica.Summary);
    }

    [Fact]
    public async Task Changed_mapping_recalculates_from_the_events()
    {
        await using var yard = await LongStayYard.CreateAsync();
        var replica = new Replica(yard);
        for (var minutes = 60; minutes <= 13 * 60; minutes += 30)
            await replica.RunAsync(minutes);
        await using (var scope = yard.Db.Scope())
            await scope.ServiceProvider.GetRequiredService<IDockMappingService>().CreateAsync(yard.CameraId, "3", "D03", yard.T0, null);
        for (var minutes = 13 * 60 + 30; minutes <= 30 * 60; minutes += 30)
            await replica.RunAsync(minutes);
        Assert.Equal(LongStayYard.Expected, replica.Summary);
    }

    [Fact]
    public async Task Entry_removed_by_retention_keeps_the_stored_row()
    {
        await using var yard = await LongStayYard.CreateAsync();
        var replica = new Replica(yard);
        await replica.RunAsync(12 * 60);
        await using (var scope = yard.Db.Scope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CollectorDbContext>();
            var cutoff = yard.T0.AddHours(1);
            await db.MetadataEventItems.Where(x => x.MetadataEvent!.ReceivedAtUtc < cutoff).ExecuteDeleteAsync();
            await db.MetadataEvents.Where(x => x.ReceivedAtUtc < cutoff).ExecuteDeleteAsync();
        }
        await replica.RunAsync(12 * 60 + 30);
        Assert.Contains(replica.Rows, x => x.DockCode == "D01" && x.StartUtc == yard.T0.AddMinutes(10));
        Assert.Contains(replica.Rows, x => x.DockCode == "D02" && x.StartUtc == yard.T0.AddMinutes(10));
    }

    /// <summary>
    /// Relance de 2 s antes da entrada e caminhão parado por mais que a janela do tempo real (1 h). Com todos os eventos o relance é isolado; só com a
    /// janela, não. Até a 1.0.37, quando o relance saía da janela, a permanência sumia por alguns segundos (doca em Verde com o caminhão) e voltava
    /// com outra entrada (D05 em 27/12/2026: relance às 13:51:13, entrada às 13:51:32, Verde às 14:49:19 e "permanência" desde 13:58:42 às 14:53).
    /// </summary>
    [Fact]
    public async Task A_glance_before_the_entry_leaving_the_live_window_does_not_free_the_dock()
    {
        var t0 = new DateTime(2026, 12, 27, 16, 47, 0, DateTimeKind.Utc);
        await using var db = await TestDatabase.CreateAsync();
        int camera;
        await using (var scope = db.Scope())
        {
            var sp = scope.ServiceProvider;
            camera = (await sp.GetRequiredService<ICameraService>().CreateAsync("Doca", "127.0.0.1", 554, 443)).Id;
            await sp.GetRequiredService<IDockMappingService>().CreateAsync(camera, "1", "D05", t0.AddHours(-1), null);
            var ctx = sp.GetRequiredService<CollectorDbContext>();
            void Add(double seconds, string? total)
            {
                var at = t0.AddSeconds(seconds);
                var e = new MetadataEvent
                {
                    CameraId = camera, ReceivedAtUtc = at, CameraTimeUtc = at, ScenarioKey = "1", AnalyticsEventType = total is null ? "EventInterval" : "",
                    RawMessage = new RawMessage
                    {
                        CameraId = camera, ReceivedAtUtc = at, Format = "xml", Payload = Encoding.UTF8.GetBytes("<x/>"),
                        PayloadSha256 = Guid.NewGuid().ToString("N"), ParseStatus = ParseStatus.Parsed
                    }
                };
                if (total is not null)
                    e.Items.Add(new MetadataEventItem { Group = MessageItemGroup.Data, Name = "total", Value = total });
                ctx.MetadataEvents.Add(e);
            }
            for (var minute = 0; minute <= 180; minute++)
                Add(minute * 60 + 59, null);
            Add(4, "0");                                                          // vaga vazia (13:47:04)
            Add(253, "1");                                                        // relance de 2 s (13:51:13)
            Add(255, "0");
            Add(272, "1");                                                        // o caminhão (13:51:32), parado até 14:57
            Add(4222, "0");
            await ctx.SaveChangesAsync();
        }

        var tracker = new ReplicaStayTracker();
        DateTime? lastSuccess = null;
        var entry = t0.AddSeconds(272);
        for (var now = t0.AddMinutes(50); now <= t0.AddMinutes(70); now = now.AddSeconds(10))
        {
            await using var scope = db.Scope();
            var mappings = await scope.ServiceProvider.GetRequiredService<CollectorDbContext>().DockMappings.AsNoTracking().ToListAsync();
            var batch = await tracker.ComputeAsync(scope.ServiceProvider.GetRequiredService<IDockStayService>(), mappings, new DockStaySettings(),
                TimeSpan.FromHours(1), lastSuccess, now, CancellationToken.None);
            var open = batch.Stays.Where(x => x.End == DockStayEnd.Open).ToList();
            Assert.True(open.Count == 1 && open[0].StartUtc == entry, $"às {now:HH:mm:ss}: {string.Join(", ", batch.Stays.Select(x => $"{x.StartUtc:HH:mm:ss} {x.End}"))}");
            tracker.Commit(batch, mappings);
            lastSuccess = now;
        }
    }
}
