using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RMTecnologia.ArgusMetadataCollector.Core.Configuration;
using RMTecnologia.ArgusMetadataCollector.Core.Data;
using RMTecnologia.ArgusMetadataCollector.Core.Docks;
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
}
